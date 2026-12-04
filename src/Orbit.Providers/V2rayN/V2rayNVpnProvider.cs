using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;

namespace Orbit.Providers.V2rayN;

public sealed class V2rayNVpnProvider : IVpnProvider, IProxyCapableVpnProvider
{
    private static readonly string[] CoreProcessNames = ["sing-box", "xray", "mihomo", "v2ray", "clash"];
    private static readonly string[] TunAdapterHints = ["singbox_tun", "sing-tun", "sing-box", "wintun", "tun"];
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IPrivilegedClient _privilegedClient;
    private readonly IAppLogger _logger;

    public V2rayNVpnProvider(
        Func<AppSettings> settingsAccessor,
        IPrivilegedClient privilegedClient,
        IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(privilegedClient);
        ArgumentNullException.ThrowIfNull(logger);
        _settingsAccessor = settingsAccessor;
        _privilegedClient = privilegedClient;
        _logger = logger;
    }

    public string Name => "v2rayN";

    public string? ResolveExePath()
    {
        string configured = _settingsAccessor().V2rayNPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        string detected = WindowsAutoDetector.DetectV2rayNExe(AppContext.BaseDirectory);
        return string.IsNullOrWhiteSpace(detected) ? null : detected;
    }

    public string? ResolveDirectory()
    {
        string? exe = ResolveExePath();
        return string.IsNullOrWhiteSpace(exe) ? null : Path.GetDirectoryName(exe);
    }

    public bool IsConfigured() => ResolveExePath() is not null;

    public string GetInstalledVersion()
    {
        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return string.Empty;
        }

        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exe);
            string? ver = string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.FileVersion : fvi.ProductVersion;
            return SemanticVersion.Normalize(ver);
        }
        catch
        {
            return string.Empty;
        }
    }

    public bool IsAppRunning() => HasRunningProcess("v2rayN");

    public bool IsAnyV2rayNElevated()
    {
        try
        {
            foreach (Process p in Process.GetProcessesByName("v2rayN"))
            {
                try
                {
                    if (!p.HasExited && WindowsPrivilegeHelper.IsProcessElevated(p))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Ignore exited processes
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration failure
        }

        return false;
    }

    public bool HasActiveTunAdapter()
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
                if (TunAdapterHints.Any(hint => combined.Contains(hint, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore adapter enumeration failure
        }

        return false;
    }

    public bool IsTunnelUp()
    {
        bool appRunning = IsAppRunning();
        bool tunAdapterUp = HasActiveTunAdapter();
        if (appRunning && tunAdapterUp)
        {
            return true;
        }

        // If full VPN (TUN) mode is desired and guiNConfig exists, don't treat proxy-only xray.exe without TUN as full VPN
        bool requireTun = _settingsAccessor().V2rayNEnableTun;
        string? dir = ResolveDirectory();
        bool hasGuiConfig = !string.IsNullOrWhiteSpace(dir) &&
                            File.Exists(Path.Combine(dir, "guiConfigs", "guiNConfig.json"));

        if (requireTun && hasGuiConfig)
        {
            // Accept sing-box even right before the TUN interface finishes coming up only if tun adapter is up
            return tunAdapterUp && HasRunningProcess("sing-box");
        }

        foreach (string name in CoreProcessNames)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        string? path = null;
                        bool accessDenied = false;
                        try
                        {
                            path = p.MainModule?.FileName;
                        }
                        catch
                        {
                            accessDenied = true;
                        }

                        if (path is not null)
                        {
                            if (dir is not null && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }

                            if (path.Contains("v2rayN", StringComparison.OrdinalIgnoreCase))
                            {
                                return true;
                            }
                        }
                        else if (accessDenied && appRunning)
                        {
                            return true;
                        }
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                // Ignore enumeration errors
            }
        }

        return false;
    }

    public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        bool appRunning = IsAppRunning();
        bool tunUp = HasActiveTunAdapter();
        bool tunnelUp = IsTunnelUp();

        ServiceRuntimeState state = tunnelUp
            ? ServiceRuntimeState.Running
            : appRunning ? ServiceRuntimeState.Stopped : ServiceRuntimeState.NotInstalled;

        string statusText;
        if (tunnelUp)
        {
            statusText = tunUp ? "подключён (TUN)" : "подключён (прокси)";
        }
        else if (appRunning)
        {
            statusText = _settingsAccessor().V2rayNEnableTun && !tunUp
                ? "запущен без TUN"
                : "запущен, ядро не активно";
        }
        else
        {
            statusText = "закрыт";
        }

        string? profile = tunnelUp
            ? (tunUp ? "v2rayN · TUN" : "v2rayN · Прокси")
            : null;

        return Task.FromResult(new ProviderHealth(
            configured,
            appRunning,
            tunnelUp,
            state,
            statusText,
            profile));
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        if (IsTunnelUp())
        {
            return;
        }

        string? exePath = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            throw new FileNotFoundException("Не найден v2rayN.exe. Укажите путь в настройках.");
        }

        bool requireTun = _settingsAccessor().V2rayNEnableTun;
        string? exeDir = Path.GetDirectoryName(exePath);
        string guiConfigPath = string.IsNullOrWhiteSpace(exeDir)
            ? string.Empty
            : Path.Combine(exeDir, "guiConfigs", "guiNConfig.json");

        // If v2rayN is already running WITHOUT TUN (e.g., launched unprivileged as in proxy-only state),
        // restart it elevated with EnableTun=true so TUN starts on the very first run without manual clicks.
        if (IsAppRunning())
        {
            bool elevated = IsAnyV2rayNElevated();
            if (requireTun && !elevated)
            {
                _logger.Info("v2rayN", "v2rayN is running without administrator rights; restarting elevated for TUN...");
                await DisconnectAsync(cancellationToken);
            }
            else if (requireTun && elevated)
            {
                // Give already-elevated v2rayN a short window to finish bringing up singbox_tun
                for (int i = 0; i < 6; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsTunnelUp())
                    {
                        return;
                    }

                    await Task.Delay(500, cancellationToken);
                }

                // If TUN is still disabled in its config, restart elevated cleanly with EnableTun=true
                if (!IsTunFlagEnabledInConfig(guiConfigPath))
                {
                    _logger.Info("v2rayN", "v2rayN elevated without EnableTun=true; updating config and restarting...");
                    await DisconnectAsync(cancellationToken);
                }
                else
                {
                    await OpenUiAsync(cancellationToken);
                    if (!autoConnect)
                    {
                        return;
                    }
                }
            }
            else if (!autoConnect)
            {
                await OpenUiAsync(cancellationToken);
                return;
            }
        }

        if (!IsAppRunning())
        {
            if (requireTun)
            {
                EnsureTunEnabledInConfig(guiConfigPath, _logger);
            }

            bool needRunAs = requireTun && !WindowsPrivilegeHelper.IsCurrentProcessElevated();
            _logger.Info("v2rayN", $"Starting v2rayN: {exePath} (elevated={needRunAs || WindowsPrivilegeHelper.IsCurrentProcessElevated()}, minimized={hideWindow})");

            ProcessStartInfo psi = new()
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = exeDir ?? string.Empty,
                WindowStyle = hideWindow ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal
            };
            if (needRunAs)
            {
                psi.Verb = "runas";
            }

            try
            {
                Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException(
                    "Запуск v2rayN от имени администратора отменён пользователем (нужен для включения TUN).");
            }

            if (!autoConnect)
            {
                return;
            }
        }

        for (int i = 0; i < 50; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsTunnelUp())
            {
                return;
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new TimeoutException(
            requireTun
                ? "v2rayN не поднял TUN-адаптер за 25 секунд. Проверьте активный профиль в окне v2rayN."
                : "v2rayN не активировал ядро за 25 секунд. Проверьте выбранный профиль в окне v2rayN.");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAppRunning() && !IsTunnelUp())
        {
            return;
        }

        _logger.Info("v2rayN", "Disconnecting v2rayN and stopping core processes...");
        bool accessDenied = false;

        try
        {
            foreach (Process p in Process.GetProcessesByName("v2rayN"))
            {
                try
                {
                    if (!p.HasExited && p.CloseMainWindow())
                    {
                        await Task.Delay(500, cancellationToken);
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
            // Ignore enumeration failure
        }

        accessDenied |= TryKillProcessesLocal("v2rayN");
        accessDenied |= TryKillProcessesLocal("sing-box");
        accessDenied |= TryKillProcessesLocal("xray");
        accessDenied |= TryKillProcessesLocal("mihomo");

        if (accessDenied || IsAppRunning() || IsTunnelUp())
        {
            if (await _privilegedClient.IsAvailableAsync(cancellationToken))
            {
                await _privilegedClient.StopVpnProcessesAsync(cancellationToken);
            }
            else if (accessDenied)
            {
                throw new InvalidOperationException(
                    "v2rayN запущен от имени администратора — закройте его вручную или установите службу Orbit.");
            }
        }

        for (int i = 0; i < 20; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsAppRunning() && !IsTunnelUp())
            {
                return;
            }

            await Task.Delay(400, cancellationToken);
        }

        if (IsTunnelUp())
        {
            throw new TimeoutException("Не удалось дождаться остановки TUN/ядра v2rayN.");
        }
    }

    public Task OpenUiAsync(CancellationToken cancellationToken = default)
    {
        string? exePath = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            throw new FileNotFoundException("Не найден v2rayN.exe. Укажите путь в настройках.");
        }

        bool requireTun = _settingsAccessor().V2rayNEnableTun;
        bool alreadyRunning = IsAppRunning();
        string? exeDir = Path.GetDirectoryName(exePath);

        if (!alreadyRunning && requireTun && !string.IsNullOrWhiteSpace(exeDir))
        {
            EnsureTunEnabledInConfig(Path.Combine(exeDir, "guiConfigs", "guiNConfig.json"), _logger);
        }

        bool useRunAs = !alreadyRunning && requireTun && !WindowsPrivilegeHelper.IsCurrentProcessElevated();
        _logger.Info("v2rayN", $"Opening v2rayN UI: {exePath} (runas={useRunAs})");

        ProcessStartInfo psi = new()
        {
            FileName = exePath,
            UseShellExecute = true,
            WorkingDirectory = exeDir ?? string.Empty
        };
        if (useRunAs)
        {
            psi.Verb = "runas";
        }

        try
        {
            Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new InvalidOperationException("Запуск v2rayN от имени администратора отменён пользователем.");
        }

        return Task.CompletedTask;
    }

    public Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(-1);

    public bool SupportsLocalProxy => IsConfigured();

    public ProxyEndpointInfo? TryGetLocalProxyEndpoint()
    {
        string? exeDir = ResolveDirectory();
        if (string.IsNullOrWhiteSpace(exeDir))
        {
            return null;
        }

        int port = ReadLocalSocksPortFromConfig(Path.Combine(exeDir, "guiConfigs", "guiNConfig.json"));
        return new ProxyEndpointInfo("127.0.0.1", port, port, Name);
    }

    public async Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default)
    {
        string? exePath = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            throw new FileNotFoundException("Не найден v2rayN.exe для гибридного прокси. Укажите путь в настройках.");
        }

        string? exeDir = Path.GetDirectoryName(exePath);
        string guiConfigPath = string.IsNullOrWhiteSpace(exeDir)
            ? string.Empty
            : Path.Combine(exeDir, "guiConfigs", "guiNConfig.json");

        // Ensure TUN stays disabled so v2rayN runs cleanly as a local proxy without conflicting with Zapret WinDivert.
        if (IsAppRunning() && HasActiveTunAdapter())
        {
            _logger.Info("v2rayN", "Stopping v2rayN TUN before starting proxy-only mode for Hybrid...");
            await DisconnectAsync(cancellationToken);
        }

        SetTunEnabledInConfig(guiConfigPath, enabled: false, _logger);

        if (!IsAppRunning())
        {
            _logger.Info("v2rayN", $"Starting v2rayN in local proxy mode (no TUN): {exePath}");
            ProcessStartInfo psi = new()
            {
                FileName = exePath,
                UseShellExecute = true,
                WorkingDirectory = exeDir ?? string.Empty,
                WindowStyle = ProcessWindowStyle.Minimized
            };
            Process.Start(psi);
        }

        int socksPort = ReadLocalSocksPortFromConfig(guiConfigPath);
        bool ready = await WaitForLocalTcpPortAsync("127.0.0.1", socksPort, TimeSpan.FromSeconds(15), cancellationToken);
        if (!ready)
        {
            throw new TimeoutException($"Локальный прокси v2rayN (127.0.0.1:{socksPort}) не открылся за 15 секунд.");
        }

        return new ProxyEndpointInfo("127.0.0.1", socksPort, socksPort, Name);
    }

    public Task StopProxyOnlyAsync(CancellationToken cancellationToken = default) =>
        DisconnectAsync(cancellationToken);

    public static int ReadLocalSocksPortFromConfig(string guiConfigPath)
    {
        if (!string.IsNullOrWhiteSpace(guiConfigPath) && File.Exists(guiConfigPath))
        {
            try
            {
                JsonNode? root = JsonNode.Parse(File.ReadAllText(guiConfigPath, Encoding.UTF8));
                JsonArray? inbounds = root?.AsObject().FirstOrDefault(p => p.Key.Equals("Inbound", StringComparison.OrdinalIgnoreCase)).Value as JsonArray;
                if (inbounds is not null && inbounds.Count > 0)
                {
                    int? port = inbounds[0]?.AsObject().FirstOrDefault(p => p.Key.Equals("LocalPort", StringComparison.OrdinalIgnoreCase)).Value?.GetValue<int>();
                    if (port is > 0 and <= 65535)
                    {
                        return port.Value;
                    }
                }
            }
            catch
            {
                // Default v2rayN mixed inbound port
            }
        }

        return 10808;
    }

    private static async Task<bool> WaitForLocalTcpPortAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using System.Net.Sockets.TcpClient client = new();
                using CancellationTokenSource attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(400);
                await client.ConnectAsync(host, port, attemptCts.Token);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                await Task.Delay(350, ct);
            }
        }

        return false;
    }

    public static bool IsTunFlagEnabledInConfig(string guiConfigPath)
    {
        if (string.IsNullOrWhiteSpace(guiConfigPath) || !File.Exists(guiConfigPath))
        {
            return false;
        }

        try
        {
            JsonNode? root = JsonNode.Parse(File.ReadAllText(guiConfigPath, Encoding.UTF8));
            if (root is not JsonObject obj || obj[FindProperty(obj, "TunModeItem")] is not JsonObject tun) { return false; }
            return tun[FindProperty(tun, "EnableTun")]?.GetValue<bool>() == true;
        }
        catch
        {
            return false;
        }
    }

    public static bool EnsureTunEnabledInConfig(string guiConfigPath, IAppLogger? logger = null) =>
        SetTunEnabledInConfig(guiConfigPath, enabled: true, logger);

    public static bool SetTunEnabledInConfig(string guiConfigPath, bool enabled, IAppLogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(guiConfigPath) || !File.Exists(guiConfigPath))
        {
            return false;
        }

        try
        {
            string raw = File.ReadAllText(guiConfigPath, Encoding.UTF8);
            JsonNode? root = JsonNode.Parse(raw);
            if (root is not JsonObject rootObj)
            {
                return false;
            }

            string section = FindProperty(rootObj, "TunModeItem");
            if (rootObj[section] is not JsonObject tunObj)
            {
                tunObj = new JsonObject();
                rootObj[section] = tunObj;
            }

            string flag = FindProperty(tunObj, "EnableTun");
            bool current = tunObj[flag]?.GetValue<bool>() == true;
            if (current == enabled)
            {
                return false;
            }

            tunObj[flag] = enabled;
            string updated = rootObj.ToJsonString(IndentedJsonOptions);
            string temporary = guiConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(temporary, guiConfigPath, overwrite: true);
            }
            finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
            logger?.Info("v2rayN", $"Updated guiNConfig.json TunModeItem.EnableTun = {enabled.ToString().ToLowerInvariant()}.");
            return true;
        }
        catch (Exception ex)
        {
            logger?.Warn("v2rayN", $"Could not update guiNConfig.json EnableTun: {ex.Message}");
            return false;
        }
    }

    private static string FindProperty(JsonObject obj, string name) =>
        obj.Select(p => p.Key).LastOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

    private static bool HasRunningProcess(string name)
    {
        try
        {
            Process[] procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            foreach (Process p in procs)
            {
                p.Dispose();
            }

            return any;
        }
        catch
        {
            return false;
        }
    }

    private bool TryKillProcessesLocal(string processName)
    {
        bool accessDenied = false;
        string? dir = ResolveDirectory();

        try
        {
            foreach (Process p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (p.HasExited)
                    {
                        continue;
                    }

                    if (!string.Equals(processName, "v2rayN", StringComparison.OrdinalIgnoreCase))
                    {
                        string? path = null;
                        try
                        {
                            path = p.MainModule?.FileName;
                        }
                        catch
                        {
                            accessDenied = true;
                            continue;
                        }

                        bool isOurs = (dir is not null && path is not null && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) ||
                                      (path is not null && path.Contains("v2rayN", StringComparison.OrdinalIgnoreCase));
                        if (!isOurs)
                        {
                            continue;
                        }
                    }

                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(3000);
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
            // Ignore enumeration failure
        }

        return accessDenied;
    }
}
