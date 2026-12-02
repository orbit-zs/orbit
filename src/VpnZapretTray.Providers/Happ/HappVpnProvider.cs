using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using Microsoft.Win32;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Versioning;

namespace VpnZapretTray.Providers.Happ;

/// <summary>
/// User-space VPN provider for Happ desktop client.
/// Because VpnZapretTray UI runs in normal User-space (asInvoker), Happ deep links
/// and launches inherit the user's standard token directly without fragile explorer.exe
/// token duplication hacks.
/// </summary>
public sealed class HappVpnProvider : IVpnProvider
{
    private const string ConnectUri = "happ://connect_without_ui";
    private const string DisconnectUri = "happ://disconnect_without_ui";
    private const string OpenUri = "happ://open";

    private const string HappPreferencesKey = @"Software\Happ\OrganizationDefaults\Preferences";
    private const string HappAdvancedSettingsKey = @"Software\Happ\OrganizationDefaults\Preferences\AdvancedSettings";

    private static readonly string[] CoreProcessNames = ["xray", "sing-box", "sing-box-tun"];

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IAppLogger _logger;

    public HappVpnProvider(Func<AppSettings> settingsAccessor, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(logger);
        _settingsAccessor = settingsAccessor;
        _logger = logger;
    }

    public string Name => "Happ";

    public string? ResolveExePath()
    {
        string raw = _settingsAccessor().HappPath;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string p = raw.Trim().Trim('"');
        if (Directory.Exists(p))
        {
            string exe = Path.Combine(p, "Happ.exe");
            if (File.Exists(exe))
            {
                return exe;
            }
        }

        return p;
    }

    public string? ResolveDirectory()
    {
        string? exe = ResolveExePath();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return null;
        }

        try
        {
            return Path.GetDirectoryName(exe);
        }
        catch
        {
            return null;
        }
    }

    public bool IsConfigured()
    {
        string? exe = ResolveExePath();
        return !string.IsNullOrWhiteSpace(exe) && File.Exists(exe);
    }

    public string GetInstalledVersion()
    {
        try
        {
            string? exe = ResolveExePath();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                return string.Empty;
            }

            FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
            string? raw = !string.IsNullOrWhiteSpace(info.FileVersion) ? info.FileVersion : info.ProductVersion;
            return SemanticVersion.Normalize(raw);
        }
        catch
        {
            return string.Empty;
        }
    }

    public string GetLastServerName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(HappPreferencesKey);
            return key?.GetValue("lastServerName") as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public bool IsAppRunning()
    {
        try
        {
            Process[] procs = Process.GetProcessesByName("Happ");
            bool running = procs.Length > 0;
            foreach (Process p in procs)
            {
                p.Dispose();
            }

            return running;
        }
        catch
        {
            return false;
        }
    }

    public bool IsTunnelUp()
    {
        string? dir = ResolveDirectory();
        foreach (string name in CoreProcessNames)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        string? path = null;
                        try
                        {
                            path = p.MainModule?.FileName;
                        }
                        catch
                        {
                            // Access denied for elevated core
                        }

                        if (path is null)
                        {
                            continue;
                        }

                        if (dir is not null && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        if (path.Contains("FlyFrogLLC", StringComparison.OrdinalIgnoreCase) ||
                            path.Contains("Happ", StringComparison.OrdinalIgnoreCase))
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
                // Ignore enumeration issues
            }
        }

        return false;
    }

    public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        bool configured = IsConfigured();
        bool appRunning = IsAppRunning();
        bool tunnelUp = IsTunnelUp();
        string server = GetLastServerName();

        ServiceRuntimeState state = tunnelUp
            ? ServiceRuntimeState.Running
            : appRunning ? ServiceRuntimeState.Stopped : ServiceRuntimeState.NotInstalled;

        string statusText = tunnelUp
            ? "подключён"
            : appRunning ? "запущен, подключения нет" : "закрыт";

        return Task.FromResult(new ProviderHealth(
            configured,
            appRunning,
            tunnelUp,
            state,
            statusText,
            string.IsNullOrWhiteSpace(server) ? null : server));
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        if (IsTunnelUp())
        {
            return;
        }

        if (!autoConnect)
        {
            if (!IsAppRunning())
            {
                LaunchVisible();
            }

            return;
        }

        bool sent = IsAppRunning()
            ? SendDeepLink(ConnectUri)
            : await StartAndSendUriAsync(ConnectUri, hideWindow, cancellationToken);

        if (!sent)
        {
            throw new InvalidOperationException("Не удалось отправить команду подключения в Happ. Проверьте путь к Happ.exe в настройках.");
        }

        for (int i = 0; i < 60; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsTunnelUp())
            {
                return;
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new TimeoutException(
            "Happ не подключился за 30 секунд. Подтвердите подключение в окне Happ и повторите попытку.");
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAppRunning())
        {
            if (IsTunnelUp())
            {
                KillOrphanCores();
            }

            return;
        }

        if (!IsTunnelUp())
        {
            return;
        }

        if (!SendDeepLink(DisconnectUri))
        {
            throw new InvalidOperationException("Не удалось отправить команду отключения в Happ.");
        }

        for (int i = 0; i < 40; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsTunnelUp())
            {
                return;
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new TimeoutException("Happ не отключился за 20 секунд. Подтвердите отключение в окне Happ.");
    }

    public Task OpenUiAsync(CancellationToken cancellationToken = default)
    {
        if (IsAppRunning())
        {
            SendDeepLink(OpenUri);
        }
        else
        {
            LaunchVisible();
        }

        return Task.CompletedTask;
    }

    public async Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default)
    {
        if (!IsTunnelUp() || !TryReadServerEndpoint(out string host, out int port))
        {
            return -1;
        }

        // Try native happ-tcping.exe first if available
        string? dir = ResolveDirectory();
        if (!string.IsNullOrWhiteSpace(dir))
        {
            string tool = Path.Combine(dir, "happ-tcping.exe");
            if (File.Exists(tool))
            {
                int toolPing = await RunTcpingToolAsync(tool, host, port, cancellationToken);
                if (toolPing > 0)
                {
                    return toolPing;
                }
            }
        }

        return await MeasureTcpConnectAsync(host, port, cancellationToken);
    }

    private void LaunchVisible()
    {
        string? path = ResolveExePath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException("Не найден Happ.exe. Укажите путь в настройках.");
        }

        _logger.Info("Happ", $"Launching Happ UI: {path}");
        ProcessStartInfo psi = new()
        {
            FileName = path,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty
        };
        Process.Start(psi);
    }

    private async Task<bool> StartAndSendUriAsync(string uri, bool hidden, CancellationToken ct)
    {
        try
        {
            string? path = ResolveExePath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return false;
            }

            if (hidden)
            {
                EnsureStartMinimized();
                _logger.Info("Happ", "Starting Happ minimized (--autostart).");
                ProcessStartInfo startInfo = new()
                {
                    FileName = path,
                    Arguments = "--autostart",
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty
                };
                Process.Start(startInfo);

                for (int i = 0; i < 40; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsAppRunning())
                    {
                        break;
                    }

                    await Task.Delay(250, ct);
                }

                await Task.Delay(1500, ct);
                return SendDeepLink(uri);
            }

            ProcessStartInfo visibleInfo = new()
            {
                FileName = path,
                Arguments = $"\"{uri}\"",
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty
            };
            Process.Start(visibleInfo);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("Happ", $"Failed to start Happ with URI {uri}: {ex.Message}", ex);
            return false;
        }
    }

    private bool SendDeepLink(string uri)
    {
        // Strict scheme validation — only allow happ:// deep links
        if (!uri.StartsWith("happ://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            ProcessStartInfo psi = new(uri) { UseShellExecute = true };
            Process.Start(psi);
            _logger.Info("Happ", $"Sent deep link: {uri}");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warn("Happ", $"Shell failed to dispatch {uri}: {ex.Message}");
        }

        try
        {
            string? path = ResolveExePath();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return false;
            }

            ProcessStartInfo psi = new()
            {
                FileName = path,
                Arguments = $"\"{uri}\"",
                UseShellExecute = false
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Happ", $"Fallback deep link dispatch failed for {uri}: {ex.Message}", ex);
            return false;
        }
    }

    private void EnsureStartMinimized()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.CreateSubKey(HappAdvancedSettingsKey);
            key?.SetValue("startMinimized", "true", RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            _logger.Warn("Happ", $"Could not set startMinimized in Happ preferences: {ex.Message}");
        }
    }

    private void KillOrphanCores()
    {
        string? dir = ResolveDirectory();
        if (string.IsNullOrWhiteSpace(dir))
        {
            return;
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
                        try
                        {
                            path = p.MainModule?.FileName;
                        }
                        catch
                        {
                            // Ignore
                        }

                        if (path is null || !path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (!p.HasExited)
                        {
                            _logger.Info("Happ", $"Terminating orphan VPN core process: {path}");
                            p.Kill(entireProcessTree: true);
                            p.WaitForExit(3000);
                        }
                    }
                    catch
                    {
                        // Ignore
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
    }

    private static bool TryReadServerEndpoint(out string host, out int port)
    {
        host = string.Empty;
        port = 443;

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(HappPreferencesKey);
            if (key is null)
            {
                return false;
            }

            host = key.GetValue("lastServerHost") as string ?? string.Empty;
            object? portObj = key.GetValue("lastServerPort");
            if (portObj is not null)
            {
                _ = int.TryParse(Convert.ToString(portObj, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out port);
            }
        }
        catch
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(host) && port is > 0 and <= 65535;
    }

    private static async Task<int> RunTcpingToolAsync(string toolPath, string host, int port, CancellationToken ct)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = toolPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add(host);
            psi.ArgumentList.Add(port.ToString(CultureInfo.InvariantCulture));

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return -1;
            }

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));

            string stdout = await proc.StandardOutput.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);

            return int.TryParse(stdout.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ms) && ms > 0
                ? ms
                : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static async Task<int> MeasureTcpConnectAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using TcpClient client = new();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            Stopwatch sw = Stopwatch.StartNew();
            await client.ConnectAsync(host, port, timeout.Token);
            sw.Stop();
            return (int)sw.ElapsedMilliseconds;
        }
        catch
        {
            return -1;
        }
    }
}
