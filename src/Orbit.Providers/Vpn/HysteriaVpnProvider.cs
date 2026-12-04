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

public sealed class HysteriaVpnProvider : IVpnProvider, IProxyCapableVpnProvider
{
    public const int DefaultSocksPort = 1080;
    private static readonly string[] ProcessNames = ["hysteria", "hysteria-windows-amd64"];

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IPrivilegedClient _privilegedClient;
    private readonly IAppLogger _logger;

    public HysteriaVpnProvider(Func<AppSettings> settingsAccessor, IPrivilegedClient privilegedClient, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(privilegedClient);
        ArgumentNullException.ThrowIfNull(logger);
        _settingsAccessor = settingsAccessor;
        _privilegedClient = privilegedClient;
        _logger = logger;
    }

    public string Name => "Hysteria";
    public bool SupportsLocalProxy => ResolveExePath() is not null && ResolveConfigPath() is not null;

    public string? ResolveExePath() =>
        VpnProcessHelpers.ResolveExe(_settingsAccessor().HysteriaPath, () => WindowsAutoDetector.DetectHysteriaExe(AppContext.BaseDirectory), "hysteria.exe", "hysteria-windows-amd64.exe");

    public string? ResolveConfigPath()
    {
        string raw = _settingsAccessor().HysteriaPath.Trim().Trim('"');
        if (File.Exists(raw) && (raw.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || raw.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || raw.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            return raw;
        }

        string? dir = Path.GetDirectoryName(ResolveExePath());
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }

        foreach (string candidate in new[] { "config.yaml", "config.yml", "config.json", "hysteria.yaml", "hysteria.json" })
        {
            string full = Path.Combine(dir, candidate);
            if (File.Exists(full))
            {
                return full;
            }
        }

        return null;
    }

    public string GetInstalledVersion() => VpnProcessHelpers.ReadVersion(ResolveExePath());
    public bool IsConfigured() => ResolveExePath() is not null;
    public bool IsAppRunning() => VpnProcessHelpers.HasRunningProcess(ProcessNames);

    public ProxyEndpointInfo? TryGetLocalProxyEndpoint()
    {
        (int socksPort, int? httpPort) = ReadLocalPorts(ResolveConfigPath());
        return IsConfigured() ? new ProxyEndpointInfo("127.0.0.1", socksPort, httpPort, Name) : null;
    }

    public async Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        bool running = IsAppRunning();
        (int socksPort, _) = ReadLocalPorts(ResolveConfigPath());
        bool portReady = running && await VpnProcessHelpers.IsTcpPortOpenAsync("127.0.0.1", socksPort, cancellationToken);
        bool tunUp = running && VpnProcessHelpers.HasActiveAdapter("hysteria", "wintun");
        bool active = portReady || tunUp;

        ServiceRuntimeState state = active ? ServiceRuntimeState.Running : running ? ServiceRuntimeState.Stopped : ServiceRuntimeState.NotInstalled;
        string status = active ? (tunUp ? "подключён (TUN)" : $"прокси 127.0.0.1:{socksPort}") : "закрыт";
        return new ProviderHealth(configured, running, active, state, status, active ? Name : null);
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        _ = await StartProxyOnlyAsync(cancellationToken);
    }

    public async Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default)
    {
        string exe = ResolveExePath() ?? throw new FileNotFoundException("Не найден hysteria.exe. Укажите путь в настройках.");
        string cfg = ResolveConfigPath() ?? throw new FileNotFoundException("Рядом с hysteria.exe не найден config.yaml / config.json.");
        (int socksPort, int? httpPort) = ReadLocalPorts(cfg);

        if (!IsAppRunning())
        {
            _logger.Info("Hysteria", $"Starting Hysteria 2 client: {exe} -c {cfg}");
            ProcessStartInfo psi = new()
            {
                FileName = exe,
                Arguments = $"client -c \"{cfg}\"",
                WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
        }

        bool ready = await VpnProcessHelpers.WaitForTcpPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(12), cancellationToken);
        if (!ready && !VpnProcessHelpers.HasActiveAdapter("hysteria", "wintun"))
        {
            throw new TimeoutException($"Hysteria не открыла порт 127.0.0.1:{socksPort} за 12 секунд. Проверьте {Path.GetFileName(cfg)}.");
        }

        return new ProxyEndpointInfo("127.0.0.1", socksPort, httpPort, Name);
    }

    public Task StopProxyOnlyAsync(CancellationToken cancellationToken = default) =>
        DisconnectAsync(cancellationToken);

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAppRunning())
        {
            return;
        }

        _logger.Info("Hysteria", "Stopping Hysteria process...");
        if (VpnProcessHelpers.KillProcessesByName(ProcessNames))
        {
            await _privilegedClient.StopVpnProcessesAsync(cancellationToken);
        }
    }

    public Task OpenUiAsync(CancellationToken cancellationToken = default)
    {
        string? dir = Path.GetDirectoryName(ResolveExePath());
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }

        return Task.CompletedTask;
    }

    public Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default)
    {
        (string? host, int port) = ReadRemoteServer(ResolveConfigPath());
        return Task.FromResult(!string.IsNullOrWhiteSpace(host) ? VpnProcessHelpers.MeasureTcpPing(host, port) : -1);
    }

    public static (int SocksPort, int? HttpPort) ReadLocalPorts(string? configPath) => HysteriaConfiguration.ReadLocalPorts(configPath);
    public static (string? Host, int Port) ReadRemoteServer(string? configPath) => HysteriaConfiguration.ReadRemoteServer(configPath);
}
