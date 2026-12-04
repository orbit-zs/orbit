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
