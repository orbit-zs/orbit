using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Diagnostics;
using Orbit.Core.Domain;
using Orbit.Core.Hybrid;
using Orbit.Core.StateMachine;
using Orbit.Core.Strategies;
using Orbit.Core.Updates;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;
using Orbit.UI.Services;

namespace Orbit.UI.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable, IDrawerHost
{
    private readonly AppController _controller;
    private readonly CancellationTokenSource _pollCts = new();
    private int _activeDrawer = -1; // -1=closed, 0=Components, 1=Hotkeys, 2=Diagnostics, 3=Settings
    private OperationMode _currentMode = OperationMode.Off;
    private bool _isBusy;
    private bool _zapretRunning;
    private bool _happRunning;
    private string _statusMessage = "Готово";
    private string _lastError = string.Empty;
    private string _pingText = string.Empty;
    private string _happServerName = string.Empty;
    private string _telemetryLine = "Соединение выключено";
    private bool _showSavedBadge;
    private int _refreshInFlight;

    // Settings bound properties
    private int _lastConnectivityLatencyMs = -1;
    public MainViewModel(AppController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;


        SwitchToZapretCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Zapret), () => !IsBusy && !IsAutoSelecting && _controller.Settings.EnableZapretMode);
        SwitchToHybridCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Hybrid), () => !IsBusy && !IsAutoSelecting && _controller.Settings.EnableZapretMode && _controller.Settings.EnableHybridMode);
        SwitchToVpnCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Vpn), () => !IsBusy && !IsAutoSelecting && _controller.Settings.EnableVpnMode);
        SwitchToOffCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Off), () => !IsBusy && !IsAutoSelecting);
        CycleModeCommand = CreateAsyncCommand(CycleNextModeAsync, () => !IsBusy && !IsAutoSelecting);
        CancelSwitchCommand = new RelayCommand(CancelSwitch, () => IsBusy);
        OpenSetupCommand = new RelayCommand(() => RequestSetup?.Invoke(), () => !IsBusy && !IsAutoSelecting && !IsUpdatingApp);
        CollapseToSphereCommand = new RelayCommand(() => RequestCollapseToSphere?.Invoke());
        OpenMainWindowCommand = new RelayCommand(() => RequestShowWindow?.Invoke());
        ExitApplicationCommand = new RelayCommand(() => RequestExitApplication?.Invoke());
        OpenZapretReleasesCommand = new RelayCommand(() => AppController.OpenExternalUrl("https://github.com/Flowseal/zapret-discord-youtube/releases"));
        OpenHappReleasesCommand = new RelayCommand(() => AppController.OpenExternalUrl("https://github.com/Happ-proxy/happ-desktop/releases"));
        OpenV2rayNReleasesCommand = new RelayCommand(() => AppController.OpenExternalUrl("https://github.com/2dust/v2rayN/releases"));

        ToggleComponentsDrawerCommand = new RelayCommand(() => ToggleDrawer(0));
        ToggleHotkeysDrawerCommand = new RelayCommand(() => ToggleDrawer(1));
        ToggleDiagnosticsDrawerCommand = new RelayCommand(() => ToggleDrawer(2));
        ToggleSettingsDrawerCommand = new RelayCommand(() => ToggleDrawer(3));
        ToggleHybridDrawerCommand = new RelayCommand(() => ToggleDrawer(4));
        CloseDrawerCommand = new RelayCommand(() => ActiveDrawer = -1);

        Hotkeys = new HotkeysViewModel(new HotkeySettingsService(controller, PulseSavedBadge));
        Diagnostics = new DiagnosticsViewModel(new DiagnosticsService(controller), this, AvaloniaUiDispatcher.Instance, _pollCts.Token);
        Hybrid = new HybridViewModel(new HybridEditorService(controller), this, AvaloniaUiDispatcher.Instance, _pollCts.Token);
        Updates = new UpdatesViewModel(new UpdatesService(controller), this, AvaloniaUiDispatcher.Instance, _pollCts.Token);
        Settings = new SettingsViewModel(new SettingsService(controller), Updates, this, AvaloniaUiDispatcher.Instance, _pollCts.Token);
        Settings.ProxyToolDiscovered += OnProxyToolsDiscovered;
        Components = new ComponentsViewModel(new ComponentsService(controller), Diagnostics, this, AvaloniaUiDispatcher.Instance, _pollCts.Token);
        LoadFromSettings();

        _controller.StateMachine.StateChanged += OnStateMachineChanged;
        _controller.HotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;

        Initialization = InitializeAsync();
    }

    public ComponentsViewModel Components { get; }
    public bool IsAutoSelecting => Components.IsAutoSelecting;
    public SettingsViewModel Settings { get; }
    public bool AnimateOrbitalSphere => Settings.AnimateOrbitalSphere;
    public UpdatesViewModel Updates { get; }
    public bool IsUpdatingApp => Updates.IsUpdatingApp;
    public HybridViewModel Hybrid { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public HotkeysViewModel Hotkeys { get; }
    public Task Initialization { get; }
    public RelayCommand OpenSetupCommand { get; }
    public event Action? RequestSetup;

    public string AppVersionDisplay => $"v{AppVersionInfo.CurrentVersion}";
    public event Action? RequestShowWindow;
    public event Action? RequestCollapseToSphere;
    public event Action? RequestExitApplication;
    public event Action? TrayStateChanged;
    public event Action<int>? DrawerChanged;

    public int ActiveDrawer
    {
        get => _activeDrawer;
        set
        {
            if (SetProperty(ref _activeDrawer, value))
            {
                OnPropertyChanged(nameof(IsAnyDrawerOpen));
                OnPropertyChanged(nameof(IsDrawerComponents));
                OnPropertyChanged(nameof(IsDrawerHotkeys));
                OnPropertyChanged(nameof(IsDrawerDiagnostics));
                OnPropertyChanged(nameof(IsDrawerSettings));
                OnPropertyChanged(nameof(IsDrawerHybrid));
                DrawerChanged?.Invoke(value);
            }
        }
    }

    public bool IsAnyDrawerOpen => ActiveDrawer >= 0;

    public bool IsDrawerComponents
    {
        get => ActiveDrawer == 0;
        set => ActiveDrawer = value ? 0 : (ActiveDrawer == 0 ? -1 : ActiveDrawer);
    }

    public bool IsDrawerHotkeys
    {
        get => ActiveDrawer == 1;
        set => ActiveDrawer = value ? 1 : (ActiveDrawer == 1 ? -1 : ActiveDrawer);
    }

    public bool IsDrawerDiagnostics
    {
        get => ActiveDrawer == 2;
        set => ActiveDrawer = value ? 2 : (ActiveDrawer == 2 ? -1 : ActiveDrawer);
    }

    public bool IsDrawerSettings
    {
        get => ActiveDrawer == 3;
        set => ActiveDrawer = value ? 3 : (ActiveDrawer == 3 ? -1 : ActiveDrawer);
    }

    public bool IsDrawerHybrid
    {
        get => ActiveDrawer == 4;
        set => ActiveDrawer = value ? 4 : (ActiveDrawer == 4 ? -1 : ActiveDrawer);
    }

    public OperationMode CurrentMode
    {
        get => _currentMode;
        private set
        {
            if (SetProperty(ref _currentMode, value))
            {
                Diagnostics?.NotifyModeChanged();
                OnPropertyChanged(nameof(IsZapretMode));
                OnPropertyChanged(nameof(IsHybridMode));
                OnPropertyChanged(nameof(IsVpnMode));
                OnPropertyChanged(nameof(IsOffMode));
                UpdateTelemetryLine();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public bool IsZapretMode => CurrentMode == OperationMode.Zapret;
    public bool IsHybridMode => CurrentMode == OperationMode.Hybrid;
    public bool IsVpnMode => CurrentMode == OperationMode.Vpn;
    public bool IsOffMode => CurrentMode == OperationMode.Off;

    public string TelemetryLine
    {
        get => _telemetryLine;
        private set => SetProperty(ref _telemetryLine, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) { RefreshActivity(); } }
    }

    public bool ZapretRunning { get => _zapretRunning; private set => SetProperty(ref _zapretRunning, value); }
    public bool HappRunning { get => _happRunning; private set => SetProperty(ref _happRunning, value); }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                UpdateTelemetryLine();
            }
        }
    }

    public string LastError
    {
        get => _lastError;
        private set
        {
            if (SetProperty(ref _lastError, value))
            {
                OnPropertyChanged(nameof(HasError));
                TrayStateChanged?.Invoke();
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(LastError);
    public string VpnSwitchLabel => _controller.VpnProvider.ShortDisplayLabel;

    public string PingText
    {
        get => _pingText;
        private set
        {
            if (SetProperty(ref _pingText, value))
            {
                OnPropertyChanged(nameof(HasPing));
                UpdateTelemetryLine();
            }
        }
    }

    public bool HasPing => !string.IsNullOrWhiteSpace(PingText);
    public bool ShowSavedBadge { get => _showSavedBadge; private set { if (SetProperty(ref _showSavedBadge, value)) { Settings?.RefreshSavedBadge(); } } }
    public AsyncRelayCommand SwitchToZapretCommand { get; }
    public AsyncRelayCommand SwitchToHybridCommand { get; }
    public AsyncRelayCommand SwitchToVpnCommand { get; }
    public AsyncRelayCommand SwitchToOffCommand { get; }
    public AsyncRelayCommand CycleModeCommand { get; }
    public RelayCommand CancelSwitchCommand { get; }
    public RelayCommand CollapseToSphereCommand { get; }
    public RelayCommand OpenMainWindowCommand { get; }
    public RelayCommand ExitApplicationCommand { get; }
    public RelayCommand OpenZapretReleasesCommand { get; }
    public RelayCommand OpenHappReleasesCommand { get; }
    public RelayCommand OpenV2rayNReleasesCommand { get; }
    public RelayCommand ToggleComponentsDrawerCommand { get; }
    public RelayCommand ToggleHotkeysDrawerCommand { get; }
    public RelayCommand ToggleDiagnosticsDrawerCommand { get; }
    public RelayCommand ToggleSettingsDrawerCommand { get; }
    public RelayCommand ToggleHybridDrawerCommand { get; }
    public RelayCommand CloseDrawerCommand { get; }

    private AsyncRelayCommand CreateAsyncCommand(Func<Task> execute, Func<bool>? canExecute = null) =>
        new(execute, canExecute, ex =>
        {
            LastError = ex.Message;
            _controller.Logger.Error("UI", $"Command failed: {ex.Message}", ex);
        });

    private void ToggleDrawer(int index) => ActiveDrawer = ActiveDrawer == index ? -1 : index;

    private async Task CycleNextModeAsync()
    {
        List<OperationMode> modes = [OperationMode.Off];
        if (_controller.Settings.EnableZapretMode) { modes.Add(OperationMode.Zapret); }
        if (_controller.Settings.EnableZapretMode && _controller.Settings.EnableHybridMode &&
            (_controller.VpnProvider.SupportsLocalProxy || _controller.Settings.Hybrid.UseCustomProxyEndpoint))
        {
            modes.Add(OperationMode.Hybrid);
        }
        if (_controller.Settings.EnableVpnMode) { modes.Add(OperationMode.Vpn); }
        int current = modes.IndexOf(CurrentMode);
        OperationMode next = modes[(current + 1) % modes.Count];

        await SwitchModeAsync(next);
    }

    public async Task SwitchModeAsync(OperationMode mode)
    {
        if (IsUpdatingApp) { LastError = "Дождитесь завершения обновления ORBIT или отмените загрузку."; return; }
        if (_controller.IsSetupInProgress)
        {
            LastError = "Дождитесь завершения мастера настройки.";
            return;
        }
        if ((mode == OperationMode.Zapret && !_controller.Settings.EnableZapretMode) ||
            (mode == OperationMode.Hybrid && (!_controller.Settings.EnableZapretMode || !_controller.Settings.EnableHybridMode)) ||
            (mode == OperationMode.Vpn && !_controller.Settings.EnableVpnMode))
        {
            LastError = "Этот режим отключён. Добавьте компонент через мастер настройки.";
            return;
        }
        if (IsAutoSelecting)
        {
            LastError = "Дождитесь завершения автоподбора или отмените его.";
            return;
        }
        if (mode is OperationMode.Zapret or OperationMode.Hybrid && _controller.ExecutionMode == ExecutionMode.PortableUnprivileged)
        {
            LastError = "Служба ORBIT не запущена. Установите службу в «Компонентах» или запустите с UAC.";
            return;
        }

        if (mode is OperationMode.Zapret or OperationMode.Hybrid && _controller.ExecutionMode == ExecutionMode.ServiceIpc &&
            !ManagedInstallation.IsTrusted(_controller.ZapretProvider.ResolveDirectory()))
        {
            LastError = "Подготовьте выбранную сборку в мастере: «Моя папка Zapret». Версия и настройки сохранятся.";
            RequestSetup?.Invoke();
            return;
        }

        ModeSwitchOptions options = new(
            Components.SelectedStrategy,
            Settings.AutoConnectHapp,
            Settings.HideHappWindow,
            Settings.AutoResolveConflicts,
            Settings.VerifyConnectivityAfterSwitch,
            _controller.Settings.ConnectivityEndpoints);

        SwitchResult result = await Task.Run(() => _controller.StateMachine.SwitchAsync(mode, options));
        if (result.Connectivity is { IsHealthy: true } && result.Connectivity.MedianLatencyMs > 0)
        {
            _lastConnectivityLatencyMs = result.Connectivity.MedianLatencyMs;
        }

        await RefreshHealthOnceAsync();

        if (!result.Succeeded && !result.WasCancelled && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            LastError = result.RolledBack
                ? $"{result.ErrorMessage} (выполнен откат на {result.ResultingMode})"
                : result.ErrorMessage;
        }
        else if (result.Succeeded)
        {
            LastError = string.Empty;
        }
    }

    public void SelectStrategyFromTray(string strategyFile) => Components.SelectedStrategy = strategyFile;

    private void PulseSavedBadge()
    {
        ShowSavedBadge = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(1800);
            Dispatcher.UIThread.Post(() => ShowSavedBadge = false);
        });
    }

    private void UpdateTelemetryLine()
    {
        if (IsBusy)
        {
            TelemetryLine = StatusMessage;
            return;
        }

        switch (CurrentMode)
        {
            case OperationMode.Zapret:
                string strat = string.IsNullOrWhiteSpace(Components.SelectedStrategy)
                    ? "активен"
                    : Path.GetFileNameWithoutExtension(Components.SelectedStrategy);
                TelemetryLine = _lastConnectivityLatencyMs > 0
                    ? $"YouTube / Discord: доступно · {_lastConnectivityLatencyMs} ms"
                    : $"Zapret: {strat}";
                break;

            case OperationMode.Hybrid:
                ProxyEndpointInfo? ep = _controller.HybridProvider.ActiveEndpoint;
                TelemetryLine = ep is not null
                    ? $"Гибрид: Zapret + {ep.SourceName} (:{ep.SocksPort})"
                    : "Гибрид: Zapret + локальный прокси";
                break;

            case OperationMode.Vpn:
                string server = string.IsNullOrEmpty(_happServerName) ? $"{VpnSwitchLabel} подключён" : _happServerName;
                if (!string.IsNullOrEmpty(PingText))
                {
                    TelemetryLine = $"{server} · {PingText}";
                }
                else if (_lastConnectivityLatencyMs > 0)
                {
                    TelemetryLine = $"{server} · {_lastConnectivityLatencyMs} ms";
                }
                else
                {
                    TelemetryLine = server;
                }
                break;

            default:
                TelemetryLine = "Соединение выключено";
                break;
        }
    }

    private async Task InitializeAsync()
    {
        await Updates.LoadLastResultAsync();
        ExecutionMode mode = await _controller.DetectPrivilegeModeAsync(_pollCts.Token);
        Components.UpdatePrivilegeBanner(mode);

        Hotkeys.ApplyBindings();

        await Components.ValidateSelectedStrategySilentAsync();
        await RefreshHealthOnceAsync();

        _ = PollLoopAsync(_pollCts.Token);
        Updates.StartAutomaticCheck();
    }

    public void ReportSetupError(Exception ex) => LastError = "Не удалось открыть мастер: " + ex.Message;

    public async Task RefreshAfterSetupAsync()
    {
        LoadFromSettings();
        SwitchToZapretCommand.NotifyCanExecuteChanged();
        SwitchToHybridCommand.NotifyCanExecuteChanged();
        SwitchToVpnCommand.NotifyCanExecuteChanged();
        Components.UpdatePrivilegeBanner(await _controller.DetectPrivilegeModeAsync());
        await RefreshHealthOnceAsync();
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await RefreshHealthOnceAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    private async Task RefreshHealthOnceAsync()
    {
        if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            SwitchStateSnapshot beforePoll = _controller.StateMachine.Snapshot;
            if (beforePoll.IsBusy) { return; }
            (ProviderHealth zapretHealth,
             ProviderHealth vpnHealth,
             int ping,
             string serverName,
             bool winDivert,
             bool winDivert14,
             string vpnLabel) = await Task.Run(async () =>
            {
                ProviderHealth zh = await _controller.ZapretProvider.GetHealthAsync(_pollCts.Token);
                ProviderHealth vh = await _controller.VpnProvider.GetHealthAsync(_pollCts.Token);

                int latency = vh.IsActive
                    ? await _controller.VpnProvider.MeasureServerLatencyAsync(_pollCts.Token)
                    : -1;

                string srv = vh.IsActive
                    ? (!string.IsNullOrWhiteSpace(vh.ActiveProfile)
                        ? vh.ActiveProfile
                        : _controller.HappProvider.GetLastServerName())
                    : string.Empty;

                bool wd = OperatingSystem.IsWindows() && WindowsServiceApi.Exists("WinDivert");
                bool wd14 = OperatingSystem.IsWindows() && WindowsServiceApi.Exists("WinDivert14");
                string label = _controller.VpnProvider.ShortDisplayLabel;

                return (zh, vh, latency, srv, wd, wd14, label);
            }, _pollCts.Token);

            OperationMode observed = zapretHealth.IsActive
                ? (_controller.HybridProvider.IsActive ? OperationMode.Hybrid : OperationMode.Zapret)
                : vpnHealth.IsActive ? OperationMode.Vpn : OperationMode.Off;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_controller.StateMachine.TrySyncObservedMode(observed, beforePoll)) { return; }
                bool trayDirty = false;
                string newPingText = ping > 0 ? $"{ping} ms" : string.Empty;
                OperationMode snapshotMode = _controller.StateMachine.Snapshot.CurrentMode;

                if (_happServerName != serverName)
                {
                    _happServerName = serverName;
                    trayDirty = true;
                }

                ZapretRunning = zapretHealth.IsActive;
                HappRunning = vpnHealth.IsActive;
                Diagnostics.UpdateObservation(zapretHealth.IsActive, winDivert, winDivert14);

                if (CurrentMode != snapshotMode)
                {
                    CurrentMode = snapshotMode;
                    trayDirty = true;
                }

                if (PingText != newPingText)
                {
                    PingText = newPingText;
                    trayDirty = true;
                }

                OnPropertyChanged(nameof(VpnSwitchLabel));
                UpdateTelemetryLine();

                if (trayDirty)
                {
                    TrayStateChanged?.Invoke();
                }
            });
        }
        catch
        {
            // Keep polling resilient
        }
        finally
        {
            Interlocked.Exchange(ref _refreshInFlight, 0);
        }
    }

    private void LoadFromSettings()
    {
        Settings.LoadFromSettings();
        Updates.LoadFromSettings();

        Hybrid.LoadFromSettings();

        Hotkeys.LoadFromSettings();

        if (!string.IsNullOrWhiteSpace(_controller.SettingsWarning))
        {
            _lastError = _controller.SettingsWarning;
        }


        Components.ReloadStrategies();
        Hybrid.UpdateHybridStatusSummary();
        _ = Components.RefreshVersionsAsync();
    }

    private void CancelSwitch() => _controller.StateMachine.CancelCurrentSwitch();

    private void OnStateMachineChanged(SwitchStateSnapshot snap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            CurrentMode = snap.CurrentMode;
            IsBusy = snap.IsBusy;
            StatusMessage = snap.StatusMessage;
            if (!string.IsNullOrWhiteSpace(snap.LastError))
            {
                LastError = snap.LastError;
            }
        });
    }

    private void OnGlobalHotkeyPressed(HotkeyAction action)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (action)
            {
                case HotkeyAction.SwitchZapret:
                    _ = SwitchModeAsync(OperationMode.Zapret);
                    break;
                case HotkeyAction.SwitchHybrid:
                    _ = SwitchModeAsync(OperationMode.Hybrid);
                    break;
                case HotkeyAction.SwitchVpn:
                    _ = SwitchModeAsync(OperationMode.Vpn);
                    break;
                case HotkeyAction.SwitchOff:
                    _ = SwitchModeAsync(OperationMode.Off);
                    break;
                case HotkeyAction.ToggleWindow:
                    RequestShowWindow?.Invoke();
                    break;
            }
        });
    }

    public void Dispose()
    {
        Components.Dispose();
        Settings.ProxyToolDiscovered -= OnProxyToolsDiscovered;
        Settings.Dispose();
        Updates.Dispose();
        Hybrid.Dispose();
        Diagnostics.Dispose();
        _pollCts.Cancel();
        _pollCts.Dispose();
        _controller.StateMachine.StateChanged -= OnStateMachineChanged;
        _controller.HotkeyService.HotkeyPressed -= OnGlobalHotkeyPressed;
    }
    string IDrawerHost.LastError { get => LastError; set => LastError = value; }
    string IDrawerHost.StatusMessage { get => StatusMessage; set => StatusMessage = value; }
    void IDrawerHost.SettingsSaved() => PulseSavedBadge();
    void IDrawerHost.ReportCommandError(Exception ex)
    { LastError = ex.Message; _controller.Logger.Error("UI", $"Command failed: {ex.Message}", ex); }
    void IDrawerHost.ReportLatency(int value) { _lastConnectivityLatencyMs = value; UpdateTelemetryLine(); }
    void IDrawerHost.ActivityChanged() => RefreshActivity();
    void IDrawerHost.ConfigurationChanged(bool reloadStrategies) { if (reloadStrategies) { Components.ReloadStrategies(); } _ = Components.RefreshVersionsAsync(); Hybrid.UpdateHybridStatusSummary(); OnPropertyChanged(nameof(VpnSwitchLabel)); OnPropertyChanged(nameof(AnimateOrbitalSphere)); UpdateTelemetryLine(); TrayStateChanged?.Invoke(); }
    void IDrawerHost.ServiceModeChanged(ExecutionMode mode) => Diagnostics.SetServiceConnected(mode == ExecutionMode.ServiceIpc);
    void IDrawerHost.RequestSetup() => RequestSetup?.Invoke();
    void IDrawerHost.RequestExit() => RequestExitApplication?.Invoke();
    Task IDrawerHost.RefreshHealthAsync() => RefreshHealthOnceAsync();
    Task IDrawerHost.AddHybridDomainsAsync(IReadOnlyList<string> domains, string name) => AddServiceDomainsToHybridAsync(domains, name);
    public async Task AddServiceDomainsToHybridAsync(IReadOnlyList<string> domains, string name)
    {
        if (domains.Count == 0) { return; }
        await Hybrid.AddServiceDomainsToHybridAsync(domains, name);
        Diagnostics.DiagnosticsSummary = $"Домены «{name}» добавлены в Гибрид ({_controller.Settings.Hybrid.CustomProxyDomains.Count} всего).";
    }
    private void OnProxyToolsDiscovered(string proxiFyre, string telegram)
    {
        if (!string.IsNullOrWhiteSpace(proxiFyre)) { Hybrid.HybridProxiFyrePath = proxiFyre; }
        if (!string.IsNullOrWhiteSpace(telegram)) { Hybrid.HybridTgWsProxyPath = telegram; }
    }
    void IDrawerHost.StrategyChanged() { UpdateTelemetryLine(); TrayStateChanged?.Invoke(); }
    void IDrawerHost.ComponentsRefreshed() { Hybrid.UpdateHybridStatusSummary(); OnPropertyChanged(nameof(VpnSwitchLabel)); TrayStateChanged?.Invoke(); }
    private void RefreshActivity()
    {
        OnPropertyChanged(nameof(IsAutoSelecting)); OnPropertyChanged(nameof(IsUpdatingApp));
        SwitchToZapretCommand.NotifyCanExecuteChanged(); SwitchToHybridCommand.NotifyCanExecuteChanged();
        SwitchToVpnCommand.NotifyCanExecuteChanged(); SwitchToOffCommand.NotifyCanExecuteChanged();
        CycleModeCommand.NotifyCanExecuteChanged(); CancelSwitchCommand.NotifyCanExecuteChanged(); OpenSetupCommand.NotifyCanExecuteChanged();
        Components?.RefreshCommandStates(); Updates?.RefreshCommandStates(); Settings?.RefreshCommandStates();
        UpdateTelemetryLine(); TrayStateChanged?.Invoke();
    }
}
