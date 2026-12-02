using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Hybrid;
using VpnZapretTray.Providers.Windows;

namespace VpnZapretTray.Providers.Hybrid;

/// <summary>
/// Manages ORBIT Hybrid mode (Zapret DPI bypass + selective local SOCKS5/HTTP proxy):
/// - Brings up the configured local proxy endpoint without TUN (or connects to a user-provided SOCKS5 endpoint)
/// - Serves an in-process PAC file over loopback TcpListener (zero UAC / zero urlacl required)
/// - Applies and atomically restores Windows WinINET AutoConfigURL with crash-recovery backup
/// - Optionally drives ProxiFyre (per-app NDISAPI TCP/UDP) and tg-ws-proxy when present
/// </summary>
public sealed class HybridRoutingService : IHybridRoutingProvider, IDisposable
{
    private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const int InternetOptionRefresh = 37;
    private const int InternetOptionSettingsChanged = 39;

    private readonly Func<AppSettings> _settingsAccessor;
    private readonly IProxyCapableVpnProvider _proxyProvider;
    private readonly string _dataDir;
    private readonly IAppLogger _logger;
    private readonly string _backupFilePath;

    private TcpListener? _pacListener;
    private CancellationTokenSource? _pacCts;
    private Task? _pacLoopTask;
    private int _pacPort;
    private volatile string _currentPacScript = string.Empty;
    private bool _startedProxyProvider;
    private Process? _proxifyreProcess;
    private Process? _tgProxyProcess;

    public HybridRoutingService(
        Func<AppSettings> settingsAccessor,
        IProxyCapableVpnProvider proxyProvider,
        string dataDir,
        IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(proxyProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        ArgumentNullException.ThrowIfNull(logger);

        _settingsAccessor = settingsAccessor;
        _proxyProvider = proxyProvider;
        _dataDir = dataDir;
        _logger = logger;
        _backupFilePath = Path.Combine(_dataDir, "hybrid-pac-backup.json");

        RestoreLingeringPacBackupIfNeeded();
    }

    public bool IsActive { get; private set; }
    public ProxyEndpointInfo? ActiveEndpoint { get; private set; }
    public string StatusText { get; private set; } = "выключен";
    public string? ActivePacUrl => IsActive && _pacPort > 0 ? $"http://127.0.0.1:{_pacPort}/orbit.pac" : null;

    public async Task EnableAsync(CancellationToken cancellationToken = default)
    {
        AppSettings settings = _settingsAccessor();
        HybridSettings hybrid = settings.Hybrid ?? new HybridSettings();

        _logger.Info("Hybrid", "Starting ORBIT Hybrid mode (Zapret + selective Proxy)...");

        ProxyEndpointInfo endpoint;
        if (hybrid.UseCustomProxyEndpoint)
        {
            endpoint = new ProxyEndpointInfo(
                hybrid.CustomProxyHost,
                hybrid.CustomProxySocksPort,
                hybrid.CustomProxyHttpPort,
                "Custom SOCKS5");

            bool reachable = await IsTcpPortReachableAsync(endpoint.Host, endpoint.SocksPort, TimeSpan.FromSeconds(3), cancellationToken);
            if (!reachable)
            {
                throw new InvalidOperationException(
                    $"Пользовательский прокси {endpoint.Host}:{endpoint.SocksPort} не отвечает. Запустите прокси-клиент или отключите режим «Свой SOCKS5 прокси».");
            }

            _startedProxyProvider = false;
        }
        else
        {
            endpoint = await _proxyProvider.StartProxyOnlyAsync(cancellationToken)
                ?? throw new InvalidOperationException("Не удалось получить локальный адрес прокси.");
            _startedProxyProvider = true;
        }

        try
        {
            ActiveEndpoint = endpoint;
            _currentPacScript = HybridDomainCatalog.GeneratePacScript(hybrid, endpoint);

            if (hybrid.EnableSystemPac)
            {
                EnsurePacServerRunning();
                ApplySystemPacUrl($"http://127.0.0.1:{_pacPort}/orbit.pac");
            }
            else
            {
                StopPacServer();
                RestoreSystemPacUrl();
            }

            StartPerAppHelpersIfConfigured(hybrid, endpoint);

            IsActive = true;
            StatusText = hybrid.EnableSystemPac
                ? $"активен ({endpoint.SourceName} · {endpoint.Host}:{endpoint.SocksPort})"
                : $"прокси готов ({endpoint.Host}:{endpoint.SocksPort})";

            _logger.Info("Hybrid", $"Hybrid routing active: {StatusText}, domains={HybridDomainCatalog.BuildEffectiveProxyDomains(hybrid).Count}");
        }
        catch
        {
            await DisableAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task DisableAsync(CancellationToken cancellationToken = default)
    {
        if (!IsActive && _pacListener is null && !_startedProxyProvider && _proxifyreProcess is null && _tgProxyProcess is null)
        {
            return;
        }

        _logger.Info("Hybrid", "Stopping ORBIT Hybrid routing...");
        IsActive = false;
        StatusText = "выключен";

        StopHelperProcess(ref _proxifyreProcess, "ProxiFyre");
        StopHelperProcess(ref _tgProxyProcess, "tg-ws-proxy");

        if (OperatingSystem.IsWindows())
        {
            RestoreSystemPacUrl();
        }

        StopPacServer();

        if (_startedProxyProvider)
        {
            _startedProxyProvider = false;
            try
            {
                await _proxyProvider.StopProxyOnlyAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.Warn("Hybrid", $"Error stopping proxy provider cleanly: {ex.Message}");
            }
        }

        ActiveEndpoint = null;
        _ = cancellationToken;
    }

    public Task RefreshRulesAsync(CancellationToken cancellationToken = default)
    {
        if (!IsActive || ActiveEndpoint is null)
        {
            return Task.CompletedTask;
        }

        HybridSettings hybrid = _settingsAccessor().Hybrid ?? new HybridSettings();
        _currentPacScript = HybridDomainCatalog.GeneratePacScript(hybrid, ActiveEndpoint);

        if (OperatingSystem.IsWindows())
        {
            if (hybrid.EnableSystemPac)
            {
                EnsurePacServerRunning();
                ApplySystemPacUrl($"http://127.0.0.1:{_pacPort}/orbit.pac");
            }
            else
            {
                RestoreSystemPacUrl();
                StopPacServer();
            }
        }

        StopHelperProcess(ref _proxifyreProcess, "ProxiFyre");
        StopHelperProcess(ref _tgProxyProcess, "tg-ws-proxy");
        StartPerAppHelpersIfConfigured(hybrid, ActiveEndpoint);
        return Task.CompletedTask;
    }

    public ProxyEndpointInfo? ResolvePreviewEndpoint()
    {
        if (ActiveEndpoint is not null)
        {
            return ActiveEndpoint;
        }

        HybridSettings hybrid = _settingsAccessor().Hybrid ?? new HybridSettings();
        if (hybrid.UseCustomProxyEndpoint)
        {
            return new ProxyEndpointInfo(hybrid.CustomProxyHost, hybrid.CustomProxySocksPort, hybrid.CustomProxyHttpPort, "Custom SOCKS5");
        }

        return _proxyProvider.TryGetLocalProxyEndpoint();
    }

    public bool LaunchApplicationWithProxy(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return false;
        }

        ProxyEndpointInfo? ep = ResolvePreviewEndpoint();
        if (ep is null)
        {
            return false;
        }

        string proxyUri = $"socks5://{ep.Host}:{ep.SocksPort}";
        ProcessStartInfo psi = new()
        {
            FileName = executablePath,
            Arguments = $"--proxy-server=\"{proxyUri}\"",
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
            UseShellExecute = false
        };
        psi.Environment["ALL_PROXY"] = proxyUri;
        psi.Environment["HTTP_PROXY"] = ep.HttpPort is int hp ? $"http://{ep.Host}:{hp}" : proxyUri;
        psi.Environment["HTTPS_PROXY"] = ep.HttpPort is int hp2 ? $"http://{ep.Host}:{hp2}" : proxyUri;
        Process.Start(psi);
        return true;
    }

    private void EnsurePacServerRunning()
    {
        if (_pacListener is not null && _pacPort > 0)
        {
            return;
        }

        _pacListener = new TcpListener(IPAddress.Loopback, 0);
        _pacListener.Start();
        _pacPort = ((IPEndPoint)_pacListener.LocalEndpoint).Port;
        _pacCts = new CancellationTokenSource();
        CancellationToken ct = _pacCts.Token;
        _pacLoopTask = Task.Run(() => ServePacLoopAsync(_pacListener, ct), ct);
        _logger.Debug("Hybrid", $"Local PAC server listening on http://127.0.0.1:{_pacPort}/orbit.pac");
    }

    private async Task ServePacLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch
            {
                break;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    await using (NetworkStream stream = client.GetStream())
                    {
                        byte[] reqBuf = new byte[1024];
                        _ = await stream.ReadAsync(reqBuf, ct);

                        byte[] body = Encoding.UTF8.GetBytes(_currentPacScript);
                        string header =
                            "HTTP/1.1 200 OK\r\n" +
                            "Content-Type: application/x-ns-proxy-autoconfig; charset=utf-8\r\n" +
                            $"Content-Length: {body.Length}\r\n" +
                            "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                            "Connection: close\r\n\r\n";

                        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                        await stream.WriteAsync(headerBytes, ct);
                        await stream.WriteAsync(body, ct);
                        await stream.FlushAsync(ct);
                    }
                }
                catch
                {
                    // Ignore aborted client connections
                }
            }, ct);
        }
    }

    private void StopPacServer()
    {
        try
        {
            _pacCts?.Cancel();
        }
        catch
        {
            // Ignore
        }

        try
        {
            _pacListener?.Stop();
        }
        catch
        {
            // Ignore
        }

        _pacListener = null;
        _pacPort = 0;
        _pacCts?.Dispose();
        _pacCts = null;
        _pacLoopTask = null;
    }

    private void StartPerAppHelpersIfConfigured(HybridSettings hybrid, ProxyEndpointInfo endpoint)
    {
        if (hybrid.ProxyAppExecutables.Count > 0)
        {
            string? proxifyre = !string.IsNullOrWhiteSpace(hybrid.ProxiFyreExePath) && File.Exists(hybrid.ProxiFyreExePath)
                ? hybrid.ProxiFyreExePath
                : WindowsAutoDetector.DetectProxiFyreExe(AppContext.BaseDirectory);

            if (!string.IsNullOrWhiteSpace(proxifyre) && File.Exists(proxifyre))
            {
                try
                {
                    string dir = Path.GetDirectoryName(proxifyre)!;
                    string cfgPath = Path.Combine(dir, "app-config.json");
                    File.WriteAllText(cfgPath, HybridDomainCatalog.BuildProxiFyreConfigJson(hybrid, endpoint), new UTF8Encoding(false));
                    _proxifyreProcess = Process.Start(new ProcessStartInfo
                    {
                        FileName = proxifyre,
                        WorkingDirectory = dir,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    _logger.Info("Hybrid", $"Started ProxiFyre per-app proxifier for {hybrid.ProxyAppExecutables.Count} app(s).");
                }
                catch (Exception ex)
                {
                    _logger.Warn("Hybrid", $"Failed to start ProxiFyre: {ex.Message}");
                }
            }
        }

        if (hybrid.EnableTelegramWsProxy)
        {
            string? tgExe = !string.IsNullOrWhiteSpace(hybrid.TelegramWsProxyPath) && File.Exists(hybrid.TelegramWsProxyPath)
                ? hybrid.TelegramWsProxyPath
                : WindowsAutoDetector.DetectTelegramWsProxyExe(AppContext.BaseDirectory);

            if (!string.IsNullOrWhiteSpace(tgExe) && File.Exists(tgExe))
            {
                try
                {
                    _tgProxyProcess = Process.Start(new ProcessStartInfo
                    {
                        FileName = tgExe,
                        WorkingDirectory = Path.GetDirectoryName(tgExe) ?? string.Empty,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    _logger.Info("Hybrid", $"Started tg-ws-proxy: {tgExe}");
                }
                catch (Exception ex)
                {
                    _logger.Warn("Hybrid", $"Failed to start tg-ws-proxy: {ex.Message}");
                }
            }
        }
    }

    private static void StopHelperProcess(ref Process? process, string label)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch
        {
            _ = label;
        }
        finally
        {
            process.Dispose();
            process = null;
        }
    }

    private void ApplySystemPacUrl(string pacUrl)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
            if (key is null)
            {
                return;
            }

            if (!File.Exists(_backupFilePath))
            {
                string? existing = key.GetValue("AutoConfigURL") as string;
                if (existing is null || !IsOrbitPacUrl(existing))
                {
                    PacBackup backup = new(existing);
                    Directory.CreateDirectory(_dataDir);
                    File.WriteAllText(_backupFilePath, JsonSerializer.Serialize(backup), Encoding.UTF8);
                }
            }

            key.SetValue("AutoConfigURL", pacUrl, RegistryValueKind.String);
            NotifyWinInetProxyChanged();
        }
        catch (Exception ex)
        {
            _logger.Warn("Hybrid", $"Could not apply system AutoConfigURL: {ex.Message}");
        }
    }

    private void RestoreSystemPacUrl()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            string? previousAutoConfig = null;
            bool hadBackup = false;
            if (File.Exists(_backupFilePath))
            {
                hadBackup = true;
                try
                {
                    PacBackup? b = JsonSerializer.Deserialize<PacBackup>(File.ReadAllText(_backupFilePath, Encoding.UTF8));
                    previousAutoConfig = b?.PreviousAutoConfigUrl;
                }
                catch
                {
                    // Ignore malformed backup
                }

                try
                {
                    File.Delete(_backupFilePath);
                }
                catch
                {
                    // Ignore delete failure
                }
            }

            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: true);
            if (key is null)
            {
                return;
            }

            string? current = key.GetValue("AutoConfigURL") as string;
            if (hadBackup || IsOrbitPacUrl(current))
            {
                if (!string.IsNullOrWhiteSpace(previousAutoConfig) && !IsOrbitPacUrl(previousAutoConfig))
                {
                    key.SetValue("AutoConfigURL", previousAutoConfig, RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue("AutoConfigURL", throwOnMissingValue: false);
                }

                NotifyWinInetProxyChanged();
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Hybrid", $"Could not restore system AutoConfigURL: {ex.Message}");
        }
    }

    private void RestoreLingeringPacBackupIfNeeded()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (File.Exists(_backupFilePath))
        {
            RestoreSystemPacUrl();
            return;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey, writable: false);
            string? current = key?.GetValue("AutoConfigURL") as string;
            if (IsOrbitPacUrl(current))
            {
                RestoreSystemPacUrl();
            }
        }
        catch
        {
            // Non-fatal
        }
    }

    private static bool IsOrbitPacUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase) &&
        url.EndsWith("/orbit.pac", StringComparison.OrdinalIgnoreCase);

    private static async Task<bool> IsTcpPortReachableAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using TcpClient client = new();
                using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(400);
                await client.ConnectAsync(host, port, attempt.Token);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                await Task.Delay(250, ct);
            }
        }

        return false;
    }

    [SupportedOSPlatform("windows")]
    private static void NotifyWinInetProxyChanged()
    {
        _ = InternetSetOptionW(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
        _ = InternetSetOptionW(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
    }

    [SupportedOSPlatform("windows")]
    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

    public void Dispose()
    {
        StopHelperProcess(ref _proxifyreProcess, "ProxiFyre");
        StopHelperProcess(ref _tgProxyProcess, "tg-ws-proxy");
        if (OperatingSystem.IsWindows())
        {
            RestoreSystemPacUrl();
        }
        StopPacServer();
    }

    private sealed record PacBackup(string? PreviousAutoConfigUrl);
}
