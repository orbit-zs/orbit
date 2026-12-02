using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Versioning;
using VpnZapretTray.Ipc;
using VpnZapretTray.Providers.Windows;

namespace VpnZapretTray.Providers.Vpn;

internal static class VpnProcessHelpers
{
    public static string? ResolveExe(string configuredPath, Func<string> autoDetect, params string[] fallbackExeNames)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            string trimmed = configuredPath.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                return trimmed;
            }

            if (Directory.Exists(trimmed))
            {
                foreach (string name in fallbackExeNames)
                {
                    string candidate = Path.Combine(trimmed, name);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        string detected = autoDetect();
        return string.IsNullOrWhiteSpace(detected) ? null : detected;
    }

    public static string ReadVersion(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return string.Empty;
        }

        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
            string? ver = string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.FileVersion : fvi.ProductVersion;
            return SemanticVersion.Normalize(ver);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static bool HasRunningProcess(params string[] processNames)
    {
        foreach (string name in processNames)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName(name);
                bool any = procs.Length > 0;
                foreach (Process p in procs)
                {
                    p.Dispose();
                }

                if (any)
                {
                    return true;
                }
            }
            catch
            {
                // Ignore process enumeration error
            }
        }

        return false;
    }

    public static bool HasActiveAdapter(params string[] hints)
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                string combined = $"{nic.Name} {nic.Description}";
                if (hints.Any(h => combined.Contains(h, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore adapter enumeration error
        }

        return false;
    }

    public static bool KillProcessesByName(params string[] names)
    {
        bool accessDenied = false;
        foreach (string name in names)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.Kill(entireProcessTree: true);
                            p.WaitForExit(3000);
                        }
                    }
                    catch
                    {
                        accessDenied = true;
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                // Ignore
            }
        }

        return accessDenied;
    }

    public static async Task<bool> WaitForTcpPortAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            if (await IsTcpPortOpenAsync(host, port, ct))
            {
                return true;
            }

            await Task.Delay(300, ct);
        }

        return false;
    }

    public static async Task<bool> IsTcpPortOpenAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using TcpClient client = new();
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(350);
            await client.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public static int MeasureTcpPing(string host, int port)
    {
        try
        {
            Stopwatch sw = Stopwatch.StartNew();
            using TcpClient tcp = new();
            IAsyncResult ar = tcp.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(2)))
            {
                return -1;
            }

            tcp.EndConnect(ar);
            sw.Stop();
            return (int)Math.Max(1, sw.ElapsedMilliseconds);
        }
        catch
        {
            return -1;
        }
    }

    public static void LaunchGui(string exePath, bool minimized, bool preferAdmin)
    {
        string? dir = Path.GetDirectoryName(exePath);
        ProcessStartInfo psi = new()
        {
            FileName = exePath,
            UseShellExecute = true,
            WorkingDirectory = dir ?? string.Empty,
            WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
        };
        if (preferAdmin && !WindowsPrivilegeHelper.IsCurrentProcessElevated())
        {
            psi.Verb = "runas";
        }

        try
        {
            Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException($"Запуск {Path.GetFileName(exePath)} от имени администратора отменён пользователем.");
        }
    }
}

public sealed class AmneziaVpnProvider : IVpnProvider
{
    private static readonly string[] AdapterHints = ["amnezia", "amneziawg"];
    private static readonly string[] ProcessNames = ["AmneziaVPN", "amneziawg"];

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IPrivilegedClient _privilegedClient;
    private readonly IAppLogger _logger;

    public AmneziaVpnProvider(Func<AppSettings> settingsAccessor, IPrivilegedClient privilegedClient, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(privilegedClient);
        ArgumentNullException.ThrowIfNull(logger);
        _settingsAccessor = settingsAccessor;
        _privilegedClient = privilegedClient;
        _logger = logger;
    }

    public string Name => "AmneziaVPN";

    public string? ResolveExePath() =>
        VpnProcessHelpers.ResolveExe(_settingsAccessor().AmneziaVpnPath, () => WindowsAutoDetector.DetectAmneziaVpnExe(AppContext.BaseDirectory), "AmneziaVPN.exe");

    public string GetInstalledVersion() => VpnProcessHelpers.ReadVersion(ResolveExePath());
    public bool IsConfigured() => ResolveExePath() is not null;
    public bool IsAppRunning() => VpnProcessHelpers.HasRunningProcess(ProcessNames);
    public bool IsTunnelUp() => VpnProcessHelpers.HasActiveAdapter(AdapterHints);

    public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        bool running = IsAppRunning();
        bool tunnelUp = IsTunnelUp();

        ServiceRuntimeState state = tunnelUp
            ? ServiceRuntimeState.Running
            : running ? ServiceRuntimeState.Stopped : ServiceRuntimeState.NotInstalled;

        string status = tunnelUp ? "подключён" : running ? "открыт (отключён)" : "закрыт";
        return Task.FromResult(new ProviderHealth(configured, running, tunnelUp, state, status, tunnelUp ? Name : null));
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        if (IsTunnelUp())
        {
            return;
        }

        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            throw new FileNotFoundException("Не найден AmneziaVPN.exe. Укажите путь в настройках.");
        }

        _logger.Info("AmneziaVPN", $"Starting AmneziaVPN: {exe}");
        if (!IsAppRunning())
        {
            VpnProcessHelpers.LaunchGui(exe, hideWindow, preferAdmin: false);
        }
        else if (!hideWindow)
        {
            await OpenUiAsync(cancellationToken);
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

        throw new TimeoutException("AmneziaVPN запущен, но туннель не поднялся за 20 секунд. Подключите сервер в окне AmneziaVPN.");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAppRunning() && !IsTunnelUp())
        {
            return;
        }

        _logger.Info("AmneziaVPN", "Stopping AmneziaVPN processes...");
        bool accessDenied = VpnProcessHelpers.KillProcessesByName(ProcessNames);
        if (accessDenied || IsTunnelUp())
        {
            await _privilegedClient.StopVpnProcessesAsync(cancellationToken);
        }
    }

    public Task OpenUiAsync(CancellationToken cancellationToken = default)
    {
        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            throw new FileNotFoundException("Не найден AmneziaVPN.exe.");
        }

        VpnProcessHelpers.LaunchGui(exe, minimized: false, preferAdmin: false);
        return Task.CompletedTask;
    }

    public Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(-1);
}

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
            string status = RunCliQuick(cli, "status");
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
            await RunCliAsync(cli, "mode warp", cancellationToken);
            if (autoConnect)
            {
                await RunCliAsync(cli, "connect", cancellationToken);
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
            await RunCliAsync(cli, "disconnect", cancellationToken);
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
        await RunCliAsync(cli, "mode proxy", cancellationToken);
        await RunCliAsync(cli, $"proxy port {DefaultProxyPort}", cancellationToken);
        await RunCliAsync(cli, "connect", cancellationToken);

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

    private static string RunCliQuick(string cliPath, string args)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = cliPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? p = Process.Start(psi);
            if (p is null)
            {
                return string.Empty;
            }

            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(2000);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<string> RunCliAsync(string cliPath, string args, CancellationToken ct)
    {
        ProcessStartInfo psi = new()
        {
            FileName = cliPath,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using Process? p = Process.Start(psi);
        if (p is null)
        {
            return string.Empty;
        }

        string stdout = await p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return stdout;
    }
}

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

public sealed partial class HysteriaVpnProvider : IVpnProvider, IProxyCapableVpnProvider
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

    public static (int SocksPort, int? HttpPort) ReadLocalPorts(string? configPath)
    {
        int socks = DefaultSocksPort;
        int? http = null;
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return (socks, http);
        }

        try
        {
            string text = File.ReadAllText(configPath, Encoding.UTF8);
            Match socksMatch = SocksListenRegex().Match(text);
            if (socksMatch.Success && int.TryParse(socksMatch.Groups["port"].Value, out int parsedSocks) && parsedSocks is > 0 and <= 65535)
            {
                socks = parsedSocks;
            }

            Match httpMatch = HttpListenRegex().Match(text);
            if (httpMatch.Success && int.TryParse(httpMatch.Groups["port"].Value, out int parsedHttp) && parsedHttp is > 0 and <= 65535)
            {
                http = parsedHttp;
            }
        }
        catch
        {
            // Keep defaults
        }

        return (socks, http);
    }

    public static (string? Host, int Port) ReadRemoteServer(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return (null, 443);
        }

        try
        {
            string text = File.ReadAllText(configPath, Encoding.UTF8);
            Match m = ServerLineRegex().Match(text);
            if (m.Success)
            {
                string raw = m.Groups["val"].Value.Trim().Trim('"', '\'');
                int colon = raw.LastIndexOf(':');
                if (colon > 0 && int.TryParse(raw[(colon + 1)..], out int p))
                {
                    return (raw[..colon].Trim('[', ']'), p);
                }

                return (raw, 443);
            }
        }
        catch
        {
            // Non-fatal
        }

        return (null, 443);
    }

    [GeneratedRegex(@"socks5\s*:\s*(?:\{[^}]*?listen\s*:\s*|[""']?(?:127\.0\.0\.1|0\.0\.0\.0|localhost)?\s*[:]|listen\s*:\s*[""']?(?:127\.0\.0\.1|0\.0\.0\.0|localhost)?\s*:)\s*(?<port>\d{2,5})", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex SocksListenRegex();

    [GeneratedRegex(@"http\s*:\s*(?:\{[^}]*?listen\s*:\s*|listen\s*:\s*[""']?(?:127\.0\.0\.1|0\.0\.0\.0|localhost)?\s*:)\s*(?<port>\d{2,5})", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HttpListenRegex();

    [GeneratedRegex(@"server\s*:\s*(?<val>[^\r\n,}]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ServerLineRegex();
}
