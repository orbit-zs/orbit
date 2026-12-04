using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;

namespace Orbit.Providers.Vpn;

public sealed class WarpVpnProvider : IVpnProvider, IProxyCapableVpnProvider
{
    public const int DefaultProxyPort = 40000;
    private static readonly string[] AdapterHints = ["CloudflareWARP", "Cloudflare WARP"];

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IAppLogger _logger;

    public WarpVpnProvider(Func<AppSettings> settingsAccessor, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(logger);
        _settingsAccessor = settingsAccessor;
        _logger = logger;
    }

    public string Name => "WARP";

    public string? ResolveExePath() =>
        VpnProcessHelpers.ResolveExe(
            _settingsAccessor().WarpPath,
            () => WindowsAutoDetector.DetectWarpExe(AppContext.BaseDirectory),
            "Cloudflare WARP.exe",
            "warp-cli.exe");

    public string? ResolveCliPath()
    {
        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return null;
        }

        if (Path.GetFileName(exe).Equals("warp-cli.exe", StringComparison.OrdinalIgnoreCase))
        {
            return exe;
        }

        string? dir = Path.GetDirectoryName(exe);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            string sibling = Path.Combine(dir, "warp-cli.exe");
            if (File.Exists(sibling))
            {
                return sibling;
            }
        }

        return null;
    }

    public string GetInstalledVersion() => VpnProcessHelpers.ReadVersion(ResolveExePath());
    public bool IsConfigured() => ResolveExePath() is not null;
    public bool SupportsLocalProxy => ResolveCliPath() is not null;

    public bool IsTunnelUp()
    {
        string? cli = ResolveCliPath();
        if (!string.IsNullOrWhiteSpace(cli))
        {
            string status = WarpCliRunner.RunCliQuick(cli, "status");
            if (status.Contains("Connected", StringComparison.OrdinalIgnoreCase) &&
                !status.Contains("Disconnected", StringComparison.OrdinalIgnoreCase))
            {
                return !IsProxyModeStatus(status);
            }
        }

        return VpnProcessHelpers.HasActiveAdapter(AdapterHints);
    }

    public ProxyEndpointInfo? TryGetLocalProxyEndpoint() =>
        SupportsLocalProxy ? new ProxyEndpointInfo("127.0.0.1", DefaultProxyPort, null, "WARP Proxy") : null;

    public async Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        bool running = VpnProcessHelpers.HasRunningProcess("Cloudflare WARP", "warp-svc");
        bool tunnelUp = IsTunnelUp();

        ServiceRuntimeState state = tunnelUp
            ? ServiceRuntimeState.Running
            : running ? ServiceRuntimeState.Stopped : ServiceRuntimeState.NotInstalled;

        string statusText = tunnelUp ? "подключён" : running ? "ожидает подключения" : "закрыт";
        return await Task.FromResult(new ProviderHealth(configured, running, tunnelUp, state, statusText, tunnelUp ? "Cloudflare WARP" : null));
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        if (IsTunnelUp())
        {
            return;
        }

        string? cli = ResolveCliPath();
        if (!string.IsNullOrWhiteSpace(cli))
        {
            _logger.Info("WARP", "Connecting via warp-cli (mode warp)...");
            await WarpCliRunner.RunCliAsync(cli, "mode warp", cancellationToken);
            if (autoConnect)
            {
                await WarpCliRunner.RunCliAsync(cli, "connect", cancellationToken);
                for (int i = 0; i < 30; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsTunnelUp())
                    {
                        return;
                    }

                    await Task.Delay(500, cancellationToken);
                }

                throw new TimeoutException("Cloudflare WARP не подключился за 15 секунд.");
            }
        }

        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            throw new FileNotFoundException("Не найден Cloudflare WARP. Укажите путь к Cloudflare WARP.exe.");
        }

        if (!VpnProcessHelpers.HasRunningProcess("Cloudflare WARP"))
        {
            VpnProcessHelpers.LaunchGui(exe, hideWindow, preferAdmin: false);
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        string? cli = ResolveCliPath();
        if (!string.IsNullOrWhiteSpace(cli))
        {
            _logger.Info("WARP", "Disconnecting via warp-cli...");
            await WarpCliRunner.RunCliAsync(cli, "disconnect", cancellationToken);
            return;
        }

        VpnProcessHelpers.KillProcessesByName("Cloudflare WARP");
    }

    public Task OpenUiAsync(CancellationToken cancellationToken = default)
    {
        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            throw new FileNotFoundException("Не найден Cloudflare WARP.");
        }

        VpnProcessHelpers.LaunchGui(exe, minimized: false, preferAdmin: false);
        return Task.CompletedTask;
    }

    public async Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default)
    {
        string? cli = ResolveCliPath()
            ?? throw new InvalidOperationException("Для прокси-режима WARP требуется warp-cli.exe рядом с Cloudflare WARP.exe.");

        _logger.Info("WARP", $"Starting WARP in local SOCKS5 proxy mode on 127.0.0.1:{DefaultProxyPort}...");
        await WarpCliRunner.RunCliAsync(cli, "mode proxy", cancellationToken);
        await WarpCliRunner.RunCliAsync(cli, $"proxy port {DefaultProxyPort}", cancellationToken);
        await WarpCliRunner.RunCliAsync(cli, "connect", cancellationToken);

        bool ready = await VpnProcessHelpers.WaitForTcpPortAsync("127.0.0.1", DefaultProxyPort, TimeSpan.FromSeconds(15), cancellationToken);
        if (!ready)
        {
            throw new TimeoutException($"WARP SOCKS5 (127.0.0.1:{DefaultProxyPort}) не открылся за 15 секунд.");
        }

        return new ProxyEndpointInfo("127.0.0.1", DefaultProxyPort, null, "WARP Proxy");
    }

    public Task StopProxyOnlyAsync(CancellationToken cancellationToken = default) =>
        DisconnectAsync(cancellationToken);

    public Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(IsTunnelUp() ? VpnProcessHelpers.MeasureTcpPing("1.1.1.1", 443) : -1);

    private static bool IsProxyModeStatus(string statusOutput) =>
        statusOutput.Contains("Proxy", StringComparison.OrdinalIgnoreCase);


}
