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

public sealed class NekorayVpnProvider : IVpnProvider, IProxyCapableVpnProvider
{
    public const int DefaultSocksPort = 2080;
    private static readonly string[] ProcessNames = ["nekobox", "nekoray", "nekobox_core", "sing-box", "xray"];
    private static readonly string[] TunAdapterHints = ["nekobox", "nekoray", "sing-box", "singbox", "wintun", "tun"];

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IPrivilegedClient _privilegedClient;
    private readonly IAppLogger _logger;

    public NekorayVpnProvider(Func<AppSettings> settingsAccessor, IPrivilegedClient privilegedClient, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(privilegedClient);
        ArgumentNullException.ThrowIfNull(logger);
        _settingsAccessor = settingsAccessor;
        _privilegedClient = privilegedClient;
        _logger = logger;
    }

    public string Name => "Nekoray";

    public string? ResolveExePath() =>
        VpnProcessHelpers.ResolveExe(_settingsAccessor().NekorayPath, () => WindowsAutoDetector.DetectNekorayExe(AppContext.BaseDirectory), "nekobox.exe", "nekoray.exe");

    public string GetInstalledVersion() => VpnProcessHelpers.ReadVersion(ResolveExePath());
    public bool IsConfigured() => ResolveExePath() is not null;
    public bool SupportsLocalProxy => IsConfigured();
    public bool IsAppRunning() => VpnProcessHelpers.HasRunningProcess("nekobox", "nekoray");
    public bool IsTunnelUp() => IsAppRunning() && VpnProcessHelpers.HasActiveAdapter(TunAdapterHints);

    public ProxyEndpointInfo? TryGetLocalProxyEndpoint()
    {
        if (!IsConfigured())
        {
            return null;
        }

        int port = ReadSocksPort();
        return new ProxyEndpointInfo("127.0.0.1", port, port, Name);
    }

    public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        bool running = IsAppRunning();
        bool tunUp = IsTunnelUp();
        ServiceRuntimeState state = tunUp ? ServiceRuntimeState.Running : running ? ServiceRuntimeState.Stopped : ServiceRuntimeState.NotInstalled;
        string status = tunUp ? "подключён (TUN)" : running ? "запущен (прокси/ожидание)" : "закрыт";
        return Task.FromResult(new ProviderHealth(configured, running, tunUp, state, status, tunUp ? Name : null));
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        if (IsTunnelUp())
        {
            return;
        }

        string? exe = ResolveExePath()
            ?? throw new FileNotFoundException("Не найден nekobox.exe / nekoray.exe. Укажите путь в настройках.");

        _logger.Info("Nekoray", $"Starting Nekoray/Nekobox: {exe}");
        if (!IsAppRunning())
        {
            VpnProcessHelpers.LaunchGui(exe, hideWindow, preferAdmin: true);
        }

        if (!autoConnect)
        {
            return;
        }

        for (int i = 0; i < 40; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsTunnelUp())
            {
                return;
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new TimeoutException("Nekoray/Nekobox не поднял TUN за 20 секунд. Включите режим TUN и профиль в окне программы.");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAppRunning() && !VpnProcessHelpers.HasRunningProcess("nekobox_core"))
        {
            return;
        }

        _logger.Info("Nekoray", "Stopping Nekoray/Nekobox...");
        bool accessDenied = VpnProcessHelpers.KillProcessesByName(ProcessNames);
        if (accessDenied)
        {
            await _privilegedClient.StopVpnProcessesAsync(cancellationToken);
        }
    }

    public Task OpenUiAsync(CancellationToken cancellationToken = default)
    {
        string? exe = ResolveExePath() ?? throw new FileNotFoundException("Не найден nekobox.exe / nekoray.exe.");
        VpnProcessHelpers.LaunchGui(exe, minimized: false, preferAdmin: false);
        return Task.CompletedTask;
    }

    public async Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default)
    {
        string? exe = ResolveExePath() ?? throw new FileNotFoundException("Не найден nekobox.exe / nekoray.exe.");
        if (!IsAppRunning())
        {
            VpnProcessHelpers.LaunchGui(exe, minimized: true, preferAdmin: false);
        }

        int port = ReadSocksPort();
        bool ready = await VpnProcessHelpers.WaitForTcpPortAsync("127.0.0.1", port, TimeSpan.FromSeconds(15), cancellationToken);
        if (!ready)
        {
            throw new TimeoutException($"Локальный прокси {Name} (127.0.0.1:{port}) не открылся. Проверьте запущенный профиль в {Name}.");
        }

        return new ProxyEndpointInfo("127.0.0.1", port, port, Name);
    }

    public Task StopProxyOnlyAsync(CancellationToken cancellationToken = default) =>
        DisconnectAsync(cancellationToken);

    public Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(-1);

    private int ReadSocksPort()
    {
        try
        {
            string? exe = ResolveExePath();
            string? dir = string.IsNullOrWhiteSpace(exe) ? null : Path.GetDirectoryName(exe);
            if (dir is null)
            {
                return DefaultSocksPort;
            }

            string cfg = Path.Combine(dir, "config", "groups", "nekoray.json");
            if (File.Exists(cfg))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(cfg, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("inbound_socks_port", out JsonElement portEl) &&
                    portEl.TryGetInt32(out int port) && port is > 0 and <= 65535)
                {
                    return port;
                }
            }
        }
        catch
        {
            // Fallback to default port
        }

        return DefaultSocksPort;
    }
}
