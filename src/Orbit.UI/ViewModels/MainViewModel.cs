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

public sealed record StrategyOption(string FileName, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record VpnClientOption(VpnClientKind Kind, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record DiagnosticEndpointTile(string Host, string LatencyText, bool IsReachable, string DetailText);

public sealed record ServiceProbeTileView(
    string ServiceId,
    string DisplayName,
    string Summary,
    bool IsOk,
    bool CanAddToHybrid,
    IBrush StatusBrush,
    IReadOnlyList<string> Domains);

public sealed record LogEntryView(string Timestamp, string Level, string Category, string Message, IBrush LevelBrush);

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private static readonly IBrush InfoBrush = Brush.Parse("#8B95AA");
    private static readonly IBrush WarnBrush = Brush.Parse("#F5A524");
    private static readonly IBrush ErrorBrush = Brush.Parse("#F06565");
    private static readonly IBrush DebugBrush = Brush.Parse("#666E84");

    private readonly AppController _controller;
    private readonly CancellationTokenSource _pollCts = new();
    private CancellationTokenSource? _autoSelectCts;

    private int _activeDrawer = -1; // -1=closed, 0=Components, 1=Hotkeys, 2=Diagnostics, 3=Settings
    private OperationMode _currentMode = OperationMode.Off;
    private bool _isBusy;
    private bool _zapretRunning;
    private bool _happRunning;
    private string _statusMessage = "Готово";
    private string _lastError = string.Empty;
    private string _zapretVersionText = "—";
    private string _happVersionText = "—";
    private string _v2rayNVersionText = "—";
    private string _amneziaVersionText = "—";
    private string _warpVersionText = "—";
    private string _nekorayVersionText = "—";
    private string _hysteriaVersionText = "—";
    private string _pingText = string.Empty;
    private string _happServerName = string.Empty;
    private VpnClientOption _selectedVpnClientOption = null!;
    private string _telemetryLine = "Соединение выключено";
    private string _hybridStatusSummary = "Гибрид: отключён";
    private bool _isProbingServices;
    private string _privilegeBannerText = "Проверка режима привилегий…";
    private string _privilegeShortBadge = "…";
    private bool _showPrivilegeWarning;
    private StrategyOption? _selectedStrategyOption;
    private string _selectedStrategy = string.Empty;
    private string _strategyHint = string.Empty;
    private bool _isStrategyValid = true;
    private string _strategyValidationBadge = "Проверена";
    private bool _isAutoSelecting;
    private string _autoSelectProgressText = string.Empty;
    private double _autoSelectPercent;
    private bool _showSavedBadge;
    private int _refreshInFlight;

    // Settings bound properties
    private bool _autoConnectHapp;
    private bool _v2rayNEnableTun;
    private bool _hideHappWindow;
    private bool _autoStart;
    private bool _startMinimized;
    private bool _animateOrbitalSphere = true;
    private bool _autoResolveConflicts;
    private bool _verifyConnectivityAfterSwitch;
    private string _zapretPath = string.Empty;
    private string _happPath = string.Empty;
    private string _v2rayNPath = string.Empty;
    private string _amneziaVpnPath = string.Empty;
    private string _warpPath = string.Empty;
    private string _nekorayPath = string.Empty;
    private string _hysteriaPath = string.Empty;

    // Hybrid & per-features properties
    private bool _hybridEnableSystemPac;
    private bool _hybridRouteAi;
    private bool _hybridRouteSocial;
    private bool _hybridRouteMediaAndDev;
    private bool _hybridUseCustomProxy;
    private string _hybridCustomProxyHost = "127.0.0.1";
    private string _hybridCustomProxyPort = "10808";
    private string _hybridCustomDomainsText = string.Empty;
    private string _hybridAppsText = string.Empty;
    private string _hybridProxiFyrePath = string.Empty;
    private bool _hybridEnableTgWsProxy;
    private string _hybridTgWsProxyPath = string.Empty;
    private string _zapretUpdateStatus = "Не проверялось";
    private string _happUpdateStatus = "Не проверялось";
    private string _v2rayNUpdateStatus = "Не проверялось";
    private string _appUpdateStatus = "Не проверялось";
    private ReleaseCheckResult? _pendingAppUpdate;
    private bool _isUpdatingApp;
    private bool _isDownloadingAppUpdate;
    private CancellationTokenSource? _updateCts;

    // Hotkeys
    private bool _hotkeysEnabled;
    private string _hotkeyZapret = string.Empty;
    private string _hotkeyHybrid = string.Empty;
    private string _hotkeyVpn = string.Empty;
    private string _hotkeyOff = string.Empty;
    private string _hotkeyToggleWindow = string.Empty;
    private string _hotkeyStatusText = string.Empty;

    // Diagnostics
    private string _diagnosticsSummary = "Нажмите «Повторить», чтобы проверить YouTube, Discord и драйверы.";
    private bool _diagZapretRunning;
    private bool _diagWinDivert;
    private bool _diagWinDivert14;
    private bool _diagServiceConnected;
    private int _lastConnectivityLatencyMs = -1;
    private bool _loading;

    public MainViewModel(AppController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _controller = controller;

        Strategies = new ObservableCollection<string>();
        StrategyOptions = new ObservableCollection<StrategyOption>();
        VpnClientOptions = new ObservableCollection<VpnClientOption>
        {
            new(VpnClientKind.Auto, "Авто (активный / найденный)"),
            new(VpnClientKind.Happ, "Happ VPN"),
            new(VpnClientKind.V2rayN, "v2rayN"),
            new(VpnClientKind.AmneziaVpn, "AmneziaVPN"),
            new(VpnClientKind.Warp, "Cloudflare WARP"),
            new(VpnClientKind.Nekoray, "Nekoray / Nekobox"),
            new(VpnClientKind.Hysteria, "Hysteria 2")
        };
        _selectedVpnClientOption = VpnClientOptions[0];
        LogLines = new ObservableCollection<string>();
        FormattedLogs = new ObservableCollection<LogEntryView>();
        DiagnosticTiles = new ObservableCollection<DiagnosticEndpointTile>();
        ServiceProbeTiles = new ObservableCollection<ServiceProbeTileView>();

        SwitchToZapretCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Zapret), () => !IsBusy && !IsAutoSelecting && _controller.Settings.EnableZapretMode);
        SwitchToHybridCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Hybrid), () => !IsBusy && !IsAutoSelecting && _controller.Settings.EnableZapretMode && _controller.Settings.EnableHybridMode);
        SwitchToVpnCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Vpn), () => !IsBusy && !IsAutoSelecting && _controller.Settings.EnableVpnMode);
        SwitchToOffCommand = CreateAsyncCommand(() => SwitchModeAsync(OperationMode.Off), () => !IsBusy && !IsAutoSelecting);
        CycleModeCommand = CreateAsyncCommand(CycleNextModeAsync, () => !IsBusy && !IsAutoSelecting);
        CancelSwitchCommand = new RelayCommand(CancelSwitch, () => IsBusy);
        ValidateStrategyCommand = CreateAsyncCommand(ValidateSelectedStrategyAsync, () => !IsBusy && !IsAutoSelecting);
        AutoSelectStrategyCommand = CreateAsyncCommand(RunAutoSelectStrategyAsync, () => !IsBusy && !IsAutoSelecting);
        CancelAutoSelectCommand = new RelayCommand(CancelAutoSelect, () => IsAutoSelecting);
        CheckAllUpdatesCommand = CreateAsyncCommand(CheckAllUpdatesAsync);
        ApplySelfUpdateCommand = CreateAsyncCommand(ApplySelfUpdateAsync, () => CanApplySelfUpdate);
        CheckAppUpdatesCommand = CreateAsyncCommand(() => CheckAppUpdatesAsync(true), () => !IsUpdatingApp);
        CancelAppUpdateCommand = new RelayCommand(() => _updateCts?.Cancel(), () => IsDownloadingAppUpdate);
        ApplyHotkeysCommand = new RelayCommand(SaveAndApplyHotkeys);
        ResetHotkeysCommand = new RelayCommand(ResetDefaultHotkeys);
        RunDiagnosticsCommand = CreateAsyncCommand(RunFullDiagnosticsAsync);
        ProbeServicesCommand = CreateAsyncCommand(RunServiceCatalogProbeAsync, () => !IsProbingServices);
        RefreshServiceLogsCommand = CreateAsyncCommand(LoadServiceLogsAsync);
        ClearLogsCommand = new RelayCommand(ClearAllLogs);
        ApplyHybridSettingsCommand = CreateAsyncCommand(ApplyHybridSettingsAsync);
        OpenTelegramWithProxyCommand = new RelayCommand(OpenTelegramWithProxy);
        OpenHappCommand = CreateAsyncCommand(() => _controller.HappProvider.OpenUiAsync());
        OpenV2rayNCommand = CreateAsyncCommand(() => _controller.V2rayNProvider.OpenUiAsync());
        OpenAmneziaCommand = CreateAsyncCommand(() => _controller.AmneziaProvider.OpenUiAsync());
        OpenWarpCommand = CreateAsyncCommand(() => _controller.WarpProvider.OpenUiAsync());
        OpenNekorayCommand = CreateAsyncCommand(() => _controller.NekorayProvider.OpenUiAsync());
        OpenHysteriaCommand = CreateAsyncCommand(() => _controller.HysteriaProvider.OpenUiAsync());
        OpenServiceBatCommand = new RelayCommand(OpenServiceBat);
        InstallServiceCommand = CreateAsyncCommand(InstallHelperServiceAsync);
        RelaunchElevatedCommand = new RelayCommand(RelaunchPortableElevated);
        CleanupDriversCommand = CreateAsyncCommand(CleanupDriversAsync);
        AutoDetectWizardCommand = new RelayCommand(RunWizardAutoDetect);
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

        LoadFromSettings();
        SeedRecentLogs();

        _controller.StateMachine.StateChanged += OnStateMachineChanged;
        _controller.Logger.EntryLogged += OnLogEntryLogged;
        _controller.HotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;

        Initialization = InitializeAsync();
    }

    public Task Initialization { get; }
    public RelayCommand OpenSetupCommand { get; }
    public event Action? RequestSetup;

    public string AppVersionDisplay => $"v{AppVersionInfo.CurrentVersion}";
    public ObservableCollection<string> Strategies { get; }
    public ObservableCollection<StrategyOption> StrategyOptions { get; }
    public ObservableCollection<VpnClientOption> VpnClientOptions { get; }
    public ObservableCollection<string> LogLines { get; }
    public ObservableCollection<LogEntryView> FormattedLogs { get; }
    public ObservableCollection<DiagnosticEndpointTile> DiagnosticTiles { get; }
    public ObservableCollection<ServiceProbeTileView> ServiceProbeTiles { get; }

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
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SwitchToZapretCommand.NotifyCanExecuteChanged();
                SwitchToHybridCommand.NotifyCanExecuteChanged();
                SwitchToVpnCommand.NotifyCanExecuteChanged();
                SwitchToOffCommand.NotifyCanExecuteChanged();
                CycleModeCommand.NotifyCanExecuteChanged();
                CancelSwitchCommand.NotifyCanExecuteChanged();
                OpenSetupCommand.NotifyCanExecuteChanged();
                ValidateStrategyCommand.NotifyCanExecuteChanged();
                AutoSelectStrategyCommand.NotifyCanExecuteChanged();
                UpdateTelemetryLine();
                TrayStateChanged?.Invoke();
            }
        }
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
    public string ZapretVersionText { get => _zapretVersionText; private set => SetProperty(ref _zapretVersionText, value); }
    public string HappVersionText { get => _happVersionText; private set => SetProperty(ref _happVersionText, value); }
    public string V2rayNVersionText { get => _v2rayNVersionText; private set => SetProperty(ref _v2rayNVersionText, value); }
    public string AmneziaVersionText { get => _amneziaVersionText; private set => SetProperty(ref _amneziaVersionText, value); }
    public string WarpVersionText { get => _warpVersionText; private set => SetProperty(ref _warpVersionText, value); }
    public string NekorayVersionText { get => _nekorayVersionText; private set => SetProperty(ref _nekorayVersionText, value); }
    public string HysteriaVersionText { get => _hysteriaVersionText; private set => SetProperty(ref _hysteriaVersionText, value); }
    public string HybridStatusSummary { get => _hybridStatusSummary; private set => SetProperty(ref _hybridStatusSummary, value); }
    public bool IsProbingServices
    {
        get => _isProbingServices;
        private set
        {
            if (SetProperty(ref _isProbingServices, value))
            {
                ProbeServicesCommand.NotifyCanExecuteChanged();
            }
        }
    }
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
    public string PrivilegeBannerText { get => _privilegeBannerText; private set => SetProperty(ref _privilegeBannerText, value); }
    public string PrivilegeShortBadge { get => _privilegeShortBadge; private set => SetProperty(ref _privilegeShortBadge, value); }
    public bool ShowPrivilegeWarning { get => _showPrivilegeWarning; private set => SetProperty(ref _showPrivilegeWarning, value); }
    public string StrategyHint { get => _strategyHint; private set => SetProperty(ref _strategyHint, value); }
    public bool IsStrategyValid { get => _isStrategyValid; private set => SetProperty(ref _isStrategyValid, value); }
    public string StrategyValidationBadge { get => _strategyValidationBadge; private set => SetProperty(ref _strategyValidationBadge, value); }
    public string AutoSelectProgressText { get => _autoSelectProgressText; private set => SetProperty(ref _autoSelectProgressText, value); }
    public bool HasAutoSelectText => !string.IsNullOrWhiteSpace(AutoSelectProgressText);
    public double AutoSelectPercent { get => _autoSelectPercent; private set => SetProperty(ref _autoSelectPercent, value); }
    public bool ShowSavedBadge { get => _showSavedBadge; private set => SetProperty(ref _showSavedBadge, value); }
    public string DiagnosticsSummary { get => _diagnosticsSummary; private set => SetProperty(ref _diagnosticsSummary, value); }
    public bool DiagZapretRunning { get => _diagZapretRunning; private set => SetProperty(ref _diagZapretRunning, value); }
    public bool DiagWinDivert { get => _diagWinDivert; private set => SetProperty(ref _diagWinDivert, value); }
    public bool DiagWinDivert14 { get => _diagWinDivert14; private set => SetProperty(ref _diagWinDivert14, value); }
    public bool DiagServiceConnected { get => _diagServiceConnected; private set => SetProperty(ref _diagServiceConnected, value); }
    public string WinDivertStatusText => (DiagWinDivert || DiagWinDivert14) ? "Активен" : "Не установлен";
    public string ZapretComponentStatus => IsZapretConfigured ? "Готов" : "Не найден";
    public string HappComponentStatus => IsHappConfigured ? "Готов" : "Не найден";
    public string V2rayNComponentStatus => IsV2rayNConfigured ? "Готов" : "Не найден";
    public string ZapretUpdateStatus { get => _zapretUpdateStatus; private set => SetProperty(ref _zapretUpdateStatus, value); }
    public string HappUpdateStatus { get => _happUpdateStatus; private set => SetProperty(ref _happUpdateStatus, value); }
    public string V2rayNUpdateStatus { get => _v2rayNUpdateStatus; private set => SetProperty(ref _v2rayNUpdateStatus, value); }
    public string AppUpdateStatus { get => _appUpdateStatus; private set => SetProperty(ref _appUpdateStatus, value); }
    public bool CanApplySelfUpdate => _pendingAppUpdate is not null && !IsUpdatingApp && !IsBusy && !IsAutoSelecting;
    public bool HasAppUpdate => _pendingAppUpdate is not null;
    public bool IsDownloadingAppUpdate
    {
        get => _isDownloadingAppUpdate;
        private set { if (SetProperty(ref _isDownloadingAppUpdate, value)) { CancelAppUpdateCommand.NotifyCanExecuteChanged(); } }
    }
    public bool IsUpdatingApp
    {
        get => _isUpdatingApp;
        private set
        {
            if (!SetProperty(ref _isUpdatingApp, value)) { return; }
            OnPropertyChanged(nameof(CanApplySelfUpdate));
            ApplySelfUpdateCommand.NotifyCanExecuteChanged();
            CheckAppUpdatesCommand.NotifyCanExecuteChanged();
            OpenSetupCommand.NotifyCanExecuteChanged();
            CancelAppUpdateCommand.NotifyCanExecuteChanged();
        }
    }
    public bool IncludePrereleaseUpdates
    {
        get => _controller.Settings.IncludePrereleaseUpdates ?? (SemanticVersion.TryParse(AppVersionInfo.CurrentVersion, out var version) && version.IsPreRelease);
        set
        {
            _controller.Settings.IncludePrereleaseUpdates = value;
            _controller.SaveSettings();
            OnPropertyChanged();
            SetPendingAppUpdate(null);
            AppUpdateStatus = "Канал изменён. Нажмите «Проверить».";
        }
    }
    public bool CheckAppUpdatesAutomatically
    {
        get => _controller.Settings.CheckAppUpdatesAutomatically;
        set { _controller.Settings.CheckAppUpdatesAutomatically = value; _controller.SaveSettings(); OnPropertyChanged(); }
    }
    private string AppUpdateCacheKey => IncludePrereleaseUpdates ? "app-preview" : "app-stable";
    public string HotkeyStatusText { get => _hotkeyStatusText; private set => SetProperty(ref _hotkeyStatusText, value); }

    public bool IsZapretConfigured => _controller.ZapretProvider.IsConfigured();
    public bool IsHappConfigured => _controller.HappProvider.IsConfigured();
    public bool IsV2rayNConfigured => _controller.V2rayNProvider.IsConfigured();
    public bool IsAmneziaConfigured => _controller.AmneziaProvider.IsConfigured();
    public bool IsWarpConfigured => _controller.WarpProvider.IsConfigured();
    public bool IsNekorayConfigured => _controller.NekorayProvider.IsConfigured();
    public bool IsHysteriaConfigured => _controller.HysteriaProvider.IsConfigured();
    public bool IsServiceReady => _controller.ExecutionMode == ExecutionMode.ServiceIpc;

    public IReadOnlyList<string> HotkeyZapretParts => SplitChord(HotkeyZapret);
    public IReadOnlyList<string> HotkeyHybridParts => SplitChord(HotkeyHybrid);
    public IReadOnlyList<string> HotkeyVpnParts => SplitChord(HotkeyVpn);
    public IReadOnlyList<string> HotkeyOffParts => SplitChord(HotkeyOff);
    public IReadOnlyList<string> HotkeyToggleParts => SplitChord(HotkeyToggleWindow);

    public bool IsAutoSelecting
    {
        get => _isAutoSelecting;
        private set
        {
            if (SetProperty(ref _isAutoSelecting, value))
            {
                ValidateStrategyCommand.NotifyCanExecuteChanged();
                AutoSelectStrategyCommand.NotifyCanExecuteChanged();
                CancelAutoSelectCommand.NotifyCanExecuteChanged();
                SwitchToZapretCommand.NotifyCanExecuteChanged();
                SwitchToHybridCommand.NotifyCanExecuteChanged();
                SwitchToVpnCommand.NotifyCanExecuteChanged();
                SwitchToOffCommand.NotifyCanExecuteChanged();
                CycleModeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public StrategyOption? SelectedStrategyOption
    {
        get => _selectedStrategyOption;
        set
        {
            if (SetProperty(ref _selectedStrategyOption, value) && value is not null)
            {
                SelectedStrategy = value.FileName;
            }
        }
    }

    public string SelectedStrategy
    {
        get => _selectedStrategy;
        set
        {
            if (SetProperty(ref _selectedStrategy, value))
            {
                StrategyOption? opt = StrategyOptions.FirstOrDefault(o =>
                    o.FileName.Equals(value, StringComparison.OrdinalIgnoreCase));
                if (opt is not null && !Equals(_selectedStrategyOption, opt))
                {
                    _selectedStrategyOption = opt;
                    OnPropertyChanged(nameof(SelectedStrategyOption));
                }

                UpdateTelemetryLine();

                if (!_loading && !string.IsNullOrWhiteSpace(value))
                {
                    _controller.Settings.Strategy = value;
                    SaveSettingsWithNotice();
                    UpdateStrategyHint();
                    _ = ValidateSelectedStrategySilentAsync();
                    TrayStateChanged?.Invoke();

                    if (CurrentMode == OperationMode.Zapret && !IsBusy && !IsAutoSelecting)
                    {
                        _ = SwitchModeAsync(OperationMode.Zapret);
                    }
                }
            }
        }
    }

    public string ZapretPath
    {
        get => _zapretPath;
        set
        {
            if (SetProperty(ref _zapretPath, value) && !_loading)
            {
                _controller.Settings.ZapretPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsZapretConfigured));
                OnPropertyChanged(nameof(ZapretComponentStatus));
                ReloadStrategies();
                _ = RefreshVersionsAsync();
            }
        }
    }

    public string HappPath
    {
        get => _happPath;
        set
        {
            if (SetProperty(ref _happPath, value) && !_loading)
            {
                _controller.Settings.HappPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsHappConfigured));
                OnPropertyChanged(nameof(HappComponentStatus));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                _ = RefreshVersionsAsync();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public string V2rayNPath
    {
        get => _v2rayNPath;
        set
        {
            if (SetProperty(ref _v2rayNPath, value) && !_loading)
            {
                _controller.Settings.V2rayNPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsV2rayNConfigured));
                OnPropertyChanged(nameof(V2rayNComponentStatus));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                _ = RefreshVersionsAsync();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public string AmneziaVpnPath
    {
        get => _amneziaVpnPath;
        set
        {
            if (SetProperty(ref _amneziaVpnPath, value) && !_loading)
            {
                _controller.Settings.AmneziaVpnPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsAmneziaConfigured));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                _ = RefreshVersionsAsync();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public string WarpPath
    {
        get => _warpPath;
        set
        {
            if (SetProperty(ref _warpPath, value) && !_loading)
            {
                _controller.Settings.WarpPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsWarpConfigured));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                _ = RefreshVersionsAsync();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public string NekorayPath
    {
        get => _nekorayPath;
        set
        {
            if (SetProperty(ref _nekorayPath, value) && !_loading)
            {
                _controller.Settings.NekorayPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsNekorayConfigured));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                _ = RefreshVersionsAsync();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public string HysteriaPath
    {
        get => _hysteriaPath;
        set
        {
            if (SetProperty(ref _hysteriaPath, value) && !_loading)
            {
                _controller.Settings.HysteriaPath = value.Trim();
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(IsHysteriaConfigured));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                _ = RefreshVersionsAsync();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public bool HybridEnableSystemPac
    {
        get => _hybridEnableSystemPac;
        set { if (SetProperty(ref _hybridEnableSystemPac, value) && !_loading) { _controller.Settings.Hybrid.EnableSystemPac = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridRouteAi
    {
        get => _hybridRouteAi;
        set { if (SetProperty(ref _hybridRouteAi, value) && !_loading) { _controller.Settings.Hybrid.RouteAiThroughProxy = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridRouteSocial
    {
        get => _hybridRouteSocial;
        set { if (SetProperty(ref _hybridRouteSocial, value) && !_loading) { _controller.Settings.Hybrid.RouteSocialThroughProxy = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridRouteMediaAndDev
    {
        get => _hybridRouteMediaAndDev;
        set { if (SetProperty(ref _hybridRouteMediaAndDev, value) && !_loading) { _controller.Settings.Hybrid.RouteMediaAndDevThroughProxy = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridUseCustomProxy
    {
        get => _hybridUseCustomProxy;
        set { if (SetProperty(ref _hybridUseCustomProxy, value) && !_loading) { _controller.Settings.Hybrid.UseCustomProxyEndpoint = value; SaveHybridSettingsSilent(); } }
    }

    public string HybridCustomProxyHost
    {
        get => _hybridCustomProxyHost;
        set => SetProperty(ref _hybridCustomProxyHost, value);
    }

    public string HybridCustomProxyPort
    {
        get => _hybridCustomProxyPort;
        set => SetProperty(ref _hybridCustomProxyPort, value);
    }

    public string HybridCustomDomainsText
    {
        get => _hybridCustomDomainsText;
        set => SetProperty(ref _hybridCustomDomainsText, value);
    }

    public string HybridAppsText
    {
        get => _hybridAppsText;
        set => SetProperty(ref _hybridAppsText, value);
    }

    public string HybridProxiFyrePath
    {
        get => _hybridProxiFyrePath;
        set => SetProperty(ref _hybridProxiFyrePath, value);
    }

    public bool HybridEnableTgWsProxy
    {
        get => _hybridEnableTgWsProxy;
        set { if (SetProperty(ref _hybridEnableTgWsProxy, value) && !_loading) { _controller.Settings.Hybrid.EnableTelegramWsProxy = value; SaveHybridSettingsSilent(); } }
    }

    public string HybridTgWsProxyPath
    {
        get => _hybridTgWsProxyPath;
        set => SetProperty(ref _hybridTgWsProxyPath, value);
    }

    public VpnClientOption SelectedVpnClientOption
    {
        get => _selectedVpnClientOption;
        set
        {
            if (value is null)
            {
                return;
            }

            if (SetProperty(ref _selectedVpnClientOption, value) && !_loading)
            {
                _controller.Settings.VpnClient = value.Kind;
                SaveSettingsWithNotice();
                OnPropertyChanged(nameof(VpnSwitchLabel));
                UpdateTelemetryLine();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public bool AutoConnectHapp
    {
        get => _autoConnectHapp;
        set
        {
            if (SetProperty(ref _autoConnectHapp, value) && !_loading)
            {
                _controller.Settings.AutoConnectHapp = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool V2rayNEnableTun
    {
        get => _v2rayNEnableTun;
        set
        {
            if (SetProperty(ref _v2rayNEnableTun, value) && !_loading)
            {
                _controller.Settings.V2rayNEnableTun = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool HideHappWindow
    {
        get => _hideHappWindow;
        set
        {
            if (SetProperty(ref _hideHappWindow, value) && !_loading)
            {
                _controller.Settings.HideHappWindow = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (SetProperty(ref _startMinimized, value) && !_loading)
            {
                _controller.Settings.StartMinimized = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool AnimateOrbitalSphere
    {
        get => _animateOrbitalSphere;
        set
        {
            if (SetProperty(ref _animateOrbitalSphere, value) && !_loading)
            {
                _controller.Settings.AnimateOrbitalSphere = value;
                SaveSettingsWithNotice();
                TrayStateChanged?.Invoke();
            }
        }
    }

    public bool AutoResolveConflicts
    {
        get => _autoResolveConflicts;
        set
        {
            if (SetProperty(ref _autoResolveConflicts, value) && !_loading)
            {
                _controller.Settings.AutoResolveConflicts = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool VerifyConnectivityAfterSwitch
    {
        get => _verifyConnectivityAfterSwitch;
        set
        {
            if (SetProperty(ref _verifyConnectivityAfterSwitch, value) && !_loading)
            {
                _controller.Settings.VerifyConnectivityAfterSwitch = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool AutoStart
    {
        get => _autoStart;
        set
        {
            if (SetProperty(ref _autoStart, value) && !_loading)
            {
                try
                {
                    bool elevatedTask = _controller.ExecutionMode == ExecutionMode.PortableElevated;
                    string exe = Environment.ProcessPath ?? string.Empty;
                    _controller.AutostartManager.SetEnabled(value, exe, elevatedTask);
                    LastError = string.Empty;
                    PulseSavedBadge();
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    _loading = true;
                    _autoStart = _controller.AutostartManager.IsEnabled();
                    OnPropertyChanged(nameof(AutoStart));
                    _loading = false;
                }
            }
        }
    }

    public bool HotkeysEnabled
    {
        get => _hotkeysEnabled;
        set
        {
            if (SetProperty(ref _hotkeysEnabled, value) && !_loading)
            {
                SaveAndApplyHotkeys();
            }
        }
    }

    public string HotkeyZapret
    {
        get => _hotkeyZapret;
        set { if (SetProperty(ref _hotkeyZapret, value)) OnPropertyChanged(nameof(HotkeyZapretParts)); }
    }

    public string HotkeyHybrid
    {
        get => _hotkeyHybrid;
        set { if (SetProperty(ref _hotkeyHybrid, value)) OnPropertyChanged(nameof(HotkeyHybridParts)); }
    }

    public string HotkeyVpn
    {
        get => _hotkeyVpn;
        set { if (SetProperty(ref _hotkeyVpn, value)) OnPropertyChanged(nameof(HotkeyVpnParts)); }
    }

    public string HotkeyOff
    {
        get => _hotkeyOff;
        set { if (SetProperty(ref _hotkeyOff, value)) OnPropertyChanged(nameof(HotkeyOffParts)); }
    }

    public string HotkeyToggleWindow
    {
        get => _hotkeyToggleWindow;
        set { if (SetProperty(ref _hotkeyToggleWindow, value)) OnPropertyChanged(nameof(HotkeyToggleParts)); }
    }

    public AsyncRelayCommand SwitchToZapretCommand { get; }
    public AsyncRelayCommand SwitchToHybridCommand { get; }
    public AsyncRelayCommand SwitchToVpnCommand { get; }
    public AsyncRelayCommand SwitchToOffCommand { get; }
    public AsyncRelayCommand CycleModeCommand { get; }
    public RelayCommand CancelSwitchCommand { get; }
    public AsyncRelayCommand ValidateStrategyCommand { get; }
    public AsyncRelayCommand AutoSelectStrategyCommand { get; }
    public RelayCommand CancelAutoSelectCommand { get; }
    public AsyncRelayCommand CheckAllUpdatesCommand { get; }
    public AsyncRelayCommand ApplySelfUpdateCommand { get; }
    public AsyncRelayCommand CheckAppUpdatesCommand { get; }
    public RelayCommand CancelAppUpdateCommand { get; }
    public RelayCommand ApplyHotkeysCommand { get; }
    public RelayCommand ResetHotkeysCommand { get; }
    public AsyncRelayCommand RunDiagnosticsCommand { get; }
    public AsyncRelayCommand ProbeServicesCommand { get; }
    public AsyncRelayCommand RefreshServiceLogsCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public AsyncRelayCommand ApplyHybridSettingsCommand { get; }
    public RelayCommand OpenTelegramWithProxyCommand { get; }
    public AsyncRelayCommand OpenHappCommand { get; }
    public AsyncRelayCommand OpenV2rayNCommand { get; }
    public AsyncRelayCommand OpenAmneziaCommand { get; }
    public AsyncRelayCommand OpenWarpCommand { get; }
    public AsyncRelayCommand OpenNekorayCommand { get; }
    public AsyncRelayCommand OpenHysteriaCommand { get; }
    public RelayCommand OpenServiceBatCommand { get; }
    public AsyncRelayCommand InstallServiceCommand { get; }
    public RelayCommand RelaunchElevatedCommand { get; }
    public AsyncRelayCommand CleanupDriversCommand { get; }
    public RelayCommand AutoDetectWizardCommand { get; }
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
            SelectedStrategy,
            AutoConnectHapp,
            HideHappWindow,
            AutoResolveConflicts,
            VerifyConnectivityAfterSwitch,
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

    public void SelectStrategyFromTray(string strategyFile) => SelectedStrategy = strategyFile;

    public async Task ExportDiagnosticsToPathAsync(string zipPath)
    {
        try
        {
            await _controller.ExportDiagnosticBundleAsync(zipPath);
            DiagnosticsSummary = $"Архив сохранён: {Path.GetFileName(zipPath)}";
        }
        catch (Exception ex)
        {
            LastError = $"Не удалось экспортировать диагностику: {ex.Message}";
        }
    }

    private void SaveSettingsWithNotice()
    {
        _controller.SaveSettings();
        PulseSavedBadge();
    }

    private void PulseSavedBadge()
    {
        ShowSavedBadge = true;
        _ = Task.Run(async () =>
        {
            await Task.Delay(1800);
            Dispatcher.UIThread.Post(() => ShowSavedBadge = false);
        });
    }

    private static string[] SplitChord(string chord)
    {
        if (string.IsNullOrWhiteSpace(chord))
        {
            return ["Не задано"];
        }

        return chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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
                string strat = string.IsNullOrWhiteSpace(SelectedStrategy)
                    ? "активен"
                    : Path.GetFileNameWithoutExtension(SelectedStrategy);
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
        string updateResultPath = Path.Combine(_controller.DataDir, "updates", "last-result.json");
        try
        {
            if (File.Exists(updateResultPath))
            {
                AppUpdateResult? result = JsonSerializer.Deserialize<AppUpdateResult>(await File.ReadAllTextAsync(updateResultPath, _pollCts.Token));
                if (result is not null)
                {
                    AppUpdateStatus = result.Message;
                    if (!result.Succeeded && !result.Cancelled) { LastError = result.Message; }
                }
                File.Delete(updateResultPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { _controller.Logger.Warn("Updates", "Не удалось прочитать результат обновления: " + ex.Message); }
        ExecutionMode mode = await _controller.DetectPrivilegeModeAsync(_pollCts.Token);
        UpdatePrivilegeBanner(mode);

        IReadOnlyList<string> hkWarnings = _controller.ApplyGlobalHotkeys();
        if (hkWarnings.Count > 0)
        {
            HotkeyStatusText = string.Join("; ", hkWarnings);
        }

        await ValidateSelectedStrategySilentAsync();
        await RefreshHealthOnceAsync();

        _ = PollLoopAsync(_pollCts.Token);
        if (CheckAppUpdatesAutomatically) { _ = CheckAppUpdatesInBackgroundAsync(); }
    }

    public void ReportSetupError(Exception ex) => LastError = "Не удалось открыть мастер: " + ex.Message;

    public async Task RefreshAfterSetupAsync()
    {
        LoadFromSettings();
        OnPropertyChanged(nameof(ZapretPath));
        OnPropertyChanged(nameof(HappPath));
        OnPropertyChanged(nameof(V2rayNPath));
        OnPropertyChanged(nameof(AmneziaVpnPath));
        OnPropertyChanged(nameof(WarpPath));
        OnPropertyChanged(nameof(NekorayPath));
        OnPropertyChanged(nameof(HysteriaPath));
        OnPropertyChanged(nameof(SelectedVpnClientOption));
        SwitchToZapretCommand.NotifyCanExecuteChanged();
        SwitchToHybridCommand.NotifyCanExecuteChanged();
        SwitchToVpnCommand.NotifyCanExecuteChanged();
        UpdatePrivilegeBanner(await _controller.DetectPrivilegeModeAsync());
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
                DiagZapretRunning = zapretHealth.IsActive;

                if (DiagWinDivert != winDivert || DiagWinDivert14 != winDivert14)
                {
                    DiagWinDivert = winDivert;
                    DiagWinDivert14 = winDivert14;
                    OnPropertyChanged(nameof(WinDivertStatusText));
                }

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
        _loading = true;
        _zapretPath = _controller.Settings.ZapretPath;
        _happPath = _controller.Settings.HappPath;
        _v2rayNPath = _controller.Settings.V2rayNPath;
        _amneziaVpnPath = _controller.Settings.AmneziaVpnPath;
        _warpPath = _controller.Settings.WarpPath;
        _nekorayPath = _controller.Settings.NekorayPath;
        _hysteriaPath = _controller.Settings.HysteriaPath;
        _selectedVpnClientOption = VpnClientOptions.FirstOrDefault(o => o.Kind == _controller.Settings.VpnClient)
                                   ?? VpnClientOptions[0];
        _autoConnectHapp = _controller.Settings.AutoConnectHapp;
        _v2rayNEnableTun = _controller.Settings.V2rayNEnableTun;
        _hideHappWindow = _controller.Settings.HideHappWindow;
        _startMinimized = _controller.Settings.StartMinimized;
        _animateOrbitalSphere = _controller.Settings.AnimateOrbitalSphere;
        _autoResolveConflicts = _controller.Settings.AutoResolveConflicts;
        _verifyConnectivityAfterSwitch = _controller.Settings.VerifyConnectivityAfterSwitch;
        _autoStart = _controller.AutostartManager.IsEnabled();

        HybridSettings h = _controller.Settings.Hybrid;
        _hybridEnableSystemPac = h.EnableSystemPac;
        _hybridRouteAi = h.RouteAiThroughProxy;
        _hybridRouteSocial = h.RouteSocialThroughProxy;
        _hybridRouteMediaAndDev = h.RouteMediaAndDevThroughProxy;
        _hybridUseCustomProxy = h.UseCustomProxyEndpoint;
        _hybridCustomProxyHost = h.CustomProxyHost;
        _hybridCustomProxyPort = h.CustomProxySocksPort.ToString(CultureInfo.InvariantCulture);
        _hybridCustomDomainsText = string.Join(", ", h.CustomProxyDomains);
        _hybridAppsText = string.Join(", ", h.ProxyAppExecutables);
        _hybridProxiFyrePath = h.ProxiFyreExePath;
        _hybridEnableTgWsProxy = h.EnableTelegramWsProxy;
        _hybridTgWsProxyPath = h.TelegramWsProxyPath;

        _hotkeysEnabled = _controller.Settings.Hotkeys.Enabled;
        _hotkeyZapret = _controller.Settings.Hotkeys.SwitchZapret;
        _hotkeyHybrid = _controller.Settings.Hotkeys.SwitchHybrid;
        _hotkeyVpn = _controller.Settings.Hotkeys.SwitchVpn;
        _hotkeyOff = _controller.Settings.Hotkeys.SwitchOff;
        _hotkeyToggleWindow = _controller.Settings.Hotkeys.ToggleWindow;

        if (!string.IsNullOrWhiteSpace(_controller.SettingsWarning))
        {
            _lastError = _controller.SettingsWarning;
        }

        _loading = false;

        ReloadStrategies();
        UpdateHybridStatusSummary();
        _ = RefreshVersionsAsync();
    }

    private void ReloadStrategies()
    {
        _loading = true;
        Strategies.Clear();
        StrategyOptions.Clear();

        foreach (string s in _controller.ZapretProvider.ListStrategies())
        {
            Strategies.Add(s);
            StrategyOptions.Add(new StrategyOption(s, Path.GetFileNameWithoutExtension(s)));
        }

        string current = _controller.Settings.Strategy;
        StrategyOption? match = StrategyOptions.FirstOrDefault(s =>
            s.FileName.Equals(current, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            _selectedStrategy = match.FileName;
            _selectedStrategyOption = match;
        }
        else if (StrategyOptions.Count > 0)
        {
            _selectedStrategy = StrategyOptions[0].FileName;
            _selectedStrategyOption = StrategyOptions[0];
            _controller.Settings.Strategy = _selectedStrategy;
            _controller.SaveSettings();
        }
        else
        {
            _selectedStrategy = string.Empty;
            _selectedStrategyOption = null;
        }

        OnPropertyChanged(nameof(SelectedStrategy));
        OnPropertyChanged(nameof(SelectedStrategyOption));
        _loading = false;
        UpdateStrategyHint();
        _ = ValidateSelectedStrategySilentAsync();
        TrayStateChanged?.Invoke();
    }

    private void UpdateStrategyHint()
    {
        if (!_controller.ZapretProvider.IsConfigured())
        {
            StrategyHint = "Укажите папку zapret в настройках.";
            return;
        }

        StrategyHint = "При смене стратегии активный zapret перезапустится.";
    }

    private async Task RefreshVersionsAsync()
    {
        try
        {
            (string zVer, string hVer, string v2Ver, string amVer, string wVer, string nkVer, string hyVer) = await Task.Run(() => (
                _controller.ZapretProvider.GetInstalledVersion(),
                _controller.HappProvider.GetInstalledVersion(),
                _controller.V2rayNProvider.GetInstalledVersion(),
                _controller.AmneziaProvider.GetInstalledVersion(),
                _controller.WarpProvider.GetInstalledVersion(),
                _controller.NekorayProvider.GetInstalledVersion(),
                _controller.HysteriaProvider.GetInstalledVersion()));

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ZapretVersionText = string.IsNullOrEmpty(zVer) ? "не найден" : $"v{zVer}";
                HappVersionText = string.IsNullOrEmpty(hVer) ? "не найден" : $"v{hVer}";
                V2rayNVersionText = string.IsNullOrEmpty(v2Ver) ? "не найден" : $"v{v2Ver}";
                AmneziaVersionText = string.IsNullOrEmpty(amVer) ? (IsAmneziaConfigured ? "готов" : "не найден") : $"v{amVer}";
                WarpVersionText = string.IsNullOrEmpty(wVer) ? (IsWarpConfigured ? "готов" : "не найден") : $"v{wVer}";
                NekorayVersionText = string.IsNullOrEmpty(nkVer) ? (IsNekorayConfigured ? "готов" : "не найден") : $"v{nkVer}";
                HysteriaVersionText = string.IsNullOrEmpty(hyVer) ? (IsHysteriaConfigured ? "готов" : "не найден") : $"v{hyVer}";
                OnPropertyChanged(nameof(IsZapretConfigured));
                OnPropertyChanged(nameof(IsHappConfigured));
                OnPropertyChanged(nameof(IsV2rayNConfigured));
                OnPropertyChanged(nameof(IsAmneziaConfigured));
                OnPropertyChanged(nameof(IsWarpConfigured));
                OnPropertyChanged(nameof(IsNekorayConfigured));
                OnPropertyChanged(nameof(IsHysteriaConfigured));
                OnPropertyChanged(nameof(ZapretComponentStatus));
                OnPropertyChanged(nameof(HappComponentStatus));
                OnPropertyChanged(nameof(V2rayNComponentStatus));
                OnPropertyChanged(nameof(VpnSwitchLabel));
                UpdateHybridStatusSummary();
            });
        }
        catch
        {
            // Non-fatal
        }
    }

    private void UpdatePrivilegeBanner(ExecutionMode mode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            DiagServiceConnected = mode == ExecutionMode.ServiceIpc;
            OnPropertyChanged(nameof(IsServiceReady));

            switch (mode)
            {
                case ExecutionMode.ServiceIpc:
                    PrivilegeBannerText = "Служба активна (без UAC)";
                    PrivilegeShortBadge = "SVC";
                    ShowPrivilegeWarning = false;
                    break;
                case ExecutionMode.PortableElevated:
                    PrivilegeBannerText = "Portable с правами администратора";
                    PrivilegeShortBadge = "ADMIN";
                    ShowPrivilegeWarning = false;
                    break;
                default:
                    PrivilegeBannerText = "Служба не установлена";
                    PrivilegeShortBadge = "RO";
                    ShowPrivilegeWarning = true;
                    break;
            }
        });
    }

    private void CancelSwitch() => _controller.StateMachine.CancelCurrentSwitch();

    private async Task ValidateSelectedStrategySilentAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedStrategy) || !_controller.ZapretProvider.IsConfigured())
        {
            IsStrategyValid = false;
            StrategyValidationBadge = "Не настроено";
            return;
        }

        try
        {
            StrategyValidationResult result = await _controller.ZapretProvider.ValidateStrategyAsync(SelectedStrategy);
            IsStrategyValid = result.IsValid;
            StrategyValidationBadge = result.IsValid
                ? $"Готово ({result.ReferencedFiles.Count})"
                : $"Ошибка: {(result.Errors.Count > 0 ? result.Errors[0] : "невалидна")}";
        }
        catch
        {
            IsStrategyValid = false;
            StrategyValidationBadge = "Ошибка проверки";
        }
    }

    private async Task ValidateSelectedStrategyAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedStrategy))
        {
            StrategyHint = "Стратегия не выбрана.";
            return;
        }

        StrategyValidationResult result = await _controller.ZapretProvider.ValidateStrategyAsync(SelectedStrategy);
        IsStrategyValid = result.IsValid;
        if (result.IsValid)
        {
            StrategyValidationBadge = $"Готово ({result.ReferencedFiles.Count})";
            StrategyHint = $"Стратегия валидна: {result.ReferencedFiles.Count} файл(ов).";
            LastError = string.Empty;
        }
        else
        {
            StrategyValidationBadge = "Ошибка";
            StrategyHint = $"Ошибка стратегии: {string.Join("; ", result.Errors)}";
            LastError = StrategyHint;
        }
    }

    private async Task RunAutoSelectStrategyAsync()
    {
        if (_controller.IsSetupInProgress || IsUpdatingApp) { return; }
        if (_controller.ExecutionMode == ExecutionMode.PortableUnprivileged)
        {
            LastError = "Автоподбор требует установленной службы или прав администратора.";
            return;
        }

        IsAutoSelecting = true;
        AutoSelectPercent = 0;
        AutoSelectProgressText = "Поиск лучшей стратегии…";
        OnPropertyChanged(nameof(HasAutoSelectText));
        _autoSelectCts = new CancellationTokenSource();

        try
        {
            Progress<StrategyAutoSelectProgress> progress = new(p =>
            {
                double pct = p.TotalCount > 0 ? (double)p.CurrentIndex / p.TotalCount * 100.0 : 0;
                AutoSelectPercent = pct;
                AutoSelectProgressText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{p.CurrentIndex}/{p.TotalCount}] {Path.GetFileNameWithoutExtension(p.StrategyName)} — {p.Stage}");
                OnPropertyChanged(nameof(HasAutoSelectText));
            });

            ModeSwitchOptions options = new(SelectedStrategy, AutoConnectHapp, HideHappWindow,
                AutoResolveConflicts, false, _controller.Settings.ConnectivityEndpoints);
            StrategyAutoSelectResult result = await _controller.StateMachine.AutoSelectStrategyAsync(
                _controller.AutoSelector,
                options,
                progress: progress,
                cancellationToken: _autoSelectCts.Token);

            if (result.FoundWorkingStrategy && !string.IsNullOrWhiteSpace(result.BestStrategyName))
            {
                _loading = true;
                SelectedStrategy = result.BestStrategyName;
                _loading = false;
                _controller.Settings.Strategy = result.BestStrategyName;
                SaveSettingsWithNotice();
                AutoSelectProgressText = $"Выбрана: {Path.GetFileNameWithoutExtension(result.BestStrategyName)}";
                LastError = string.Empty;
                await ValidateSelectedStrategySilentAsync();
            }
            else if (result.WasCancelled)
            {
                AutoSelectProgressText = "Автоподбор отменён.";
            }
            else
            {
                AutoSelectProgressText = "Рабочая стратегия не найдена.";
            }
        }
        catch (Exception ex)
        {
            LastError = $"Ошибка автоподбора: {ex.Message}";
            AutoSelectProgressText = string.Empty;
        }
        finally
        {
            OnPropertyChanged(nameof(HasAutoSelectText));
            _autoSelectCts?.Dispose();
            _autoSelectCts = null;
            IsAutoSelecting = false;
            await RefreshHealthOnceAsync();
        }
    }

    private void CancelAutoSelect() => _autoSelectCts?.Cancel();

    private async Task CheckAllUpdatesAsync()
    {
        ZapretUpdateStatus = "Проверяю…";
        HappUpdateStatus = "Проверяю…";
        V2rayNUpdateStatus = "Проверяю…";
        AppUpdateStatus = "Проверяю…";

        _controller.Settings.UpdateCache.TryGetValue("zapret", out var zCache);
        _controller.Settings.UpdateCache.TryGetValue("happ", out var hCache);
        _controller.Settings.UpdateCache.TryGetValue("v2rayn", out var v2Cache);
        _controller.Settings.UpdateCache.TryGetValue(AppUpdateCacheKey, out var aCache);

        Task<ReleaseCheckResult> zTask = _controller.UpdateService.CheckZapretAsync(zCache);
        Task<ReleaseCheckResult> hTask = _controller.UpdateService.CheckHappAsync(hCache);
        Task<ReleaseCheckResult> v2Task = _controller.UpdateService.CheckV2rayNAsync(v2Cache);
        Task<ReleaseCheckResult> aTask = _controller.UpdateService.CheckAppSelfUpdateAsync(
            AppController.DefaultAppRepoOwner, AppController.DefaultAppRepoName, aCache, includePrereleases: IncludePrereleaseUpdates);

        await Task.WhenAll(zTask, hTask, v2Task, aTask);

        ReleaseCheckResult zRes = await zTask;
        ReleaseCheckResult hRes = await hTask;
        ReleaseCheckResult v2Res = await v2Task;
        ReleaseCheckResult aRes = await aTask;

        if (!string.IsNullOrEmpty(zRes.LatestVersion))
        {
            _controller.Settings.UpdateCache["zapret"] = _controller.UpdateService.ToCacheEntry(zRes);
        }

        if (!string.IsNullOrEmpty(hRes.LatestVersion))
        {
            _controller.Settings.UpdateCache["happ"] = _controller.UpdateService.ToCacheEntry(hRes);
        }

        if (!string.IsNullOrEmpty(v2Res.LatestVersion))
        {
            _controller.Settings.UpdateCache["v2rayn"] = _controller.UpdateService.ToCacheEntry(v2Res);
        }

        if (!string.IsNullOrEmpty(aRes.LatestVersion))
        {
            _controller.Settings.UpdateCache[aRes.ComponentKey] = _controller.UpdateService.ToCacheEntry(aRes);
        }

        _controller.SaveSettings();

        ZapretUpdateStatus = FormatUpdateStatus(_controller.ZapretProvider.GetInstalledVersion(), zRes);
        HappUpdateStatus = FormatUpdateStatus(_controller.HappProvider.GetInstalledVersion(), hRes);
        V2rayNUpdateStatus = FormatUpdateStatus(_controller.V2rayNProvider.GetInstalledVersion(), v2Res);
        AppUpdateStatus = FormatUpdateStatus(AppVersionInfo.CurrentVersion, aRes);

        bool appHasNewer = SemanticVersion.IsNewer(aRes.LatestVersion, AppVersionInfo.CurrentVersion) &&
                           !string.IsNullOrWhiteSpace(aRes.AssetDownloadUrl) &&
                           !string.IsNullOrWhiteSpace(aRes.ChecksumsUrl);

        SetPendingAppUpdate(appHasNewer ? aRes : null);
    }

    private void SetPendingAppUpdate(ReleaseCheckResult? update)
    {
        _pendingAppUpdate = update;
        OnPropertyChanged(nameof(CanApplySelfUpdate));
        OnPropertyChanged(nameof(HasAppUpdate));
        ApplySelfUpdateCommand.NotifyCanExecuteChanged();
    }

    private async Task CheckAppUpdatesInBackgroundAsync()
    {
        try { await CheckAppUpdatesAsync(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _controller.Logger.Warn("Updates", ex.Message); }
    }

    private async Task CheckAppUpdatesAsync(bool force)
    {
        if (IsUpdatingApp) { return; }
        string key = AppUpdateCacheKey;
        _controller.Settings.UpdateCache.TryGetValue(key, out var cache);
        if (!force && cache is not null && DateTimeOffset.UtcNow - cache.CheckedAtUtc < TimeSpan.FromDays(1)) { return; }
        AppUpdateStatus = "Проверяю обновления ORBIT…";
        ReleaseCheckResult release = await _controller.UpdateService.CheckAppSelfUpdateAsync(
            AppController.DefaultAppRepoOwner, AppController.DefaultAppRepoName, cache, IncludePrereleaseUpdates, _pollCts.Token);
        if (key != AppUpdateCacheKey) { return; }
        _controller.Settings.UpdateCache[key] = _controller.UpdateService.ToCacheEntry(release);
        _controller.SaveSettings();
        AppUpdateStatus = release.Error ?? FormatUpdateStatus(AppVersionInfo.CurrentVersion, release);
        SetPendingAppUpdate(release.Error is null && SelfUpdater.IsOfficialInstaller(release) &&
            SemanticVersion.IsNewer(release.LatestVersion, AppVersionInfo.CurrentVersion) ? release : null);
    }

    private async Task ApplySelfUpdateAsync()
    {
        if (!CanApplySelfUpdate || _controller.IsSetupInProgress) { return; }
        ReleaseCheckResult update = _pendingAppUpdate!;
        IsUpdatingApp = true;
        using CancellationTokenSource cts = new();
        _updateCts = cts;
        IsDownloadingAppUpdate = true;
        try
        {
            AppUpdateStatus = "Загрузка установщика и проверка SHA-256…";
            SelfUpdateStageResult stage = await _controller.SelfUpdater.DownloadAndStageAsync(update,
                Path.Combine(_controller.DataDir, "updates", "downloads"), cts.Token);
            if (!stage.Succeeded) { AppUpdateStatus = stage.Error ?? "Не удалось загрузить обновление."; return; }
            if (IsBusy || IsAutoSelecting || _controller.IsSetupInProgress)
            { AppUpdateStatus = "Завершите переключение или настройку, затем повторите обновление."; return; }
            _controller.SaveSettings();
            string folder = Path.GetDirectoryName(stage.InstallerPath)!;
            string worker = Path.Combine(folder, "ORBIT-UpdateWorker.exe");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "ORBIT.Service.exe"), worker, overwrite: false);
            AppUpdatePlan plan = new(stage.InstallerPath!, stage.ExpectedSha256!, AppContext.BaseDirectory,
                _controller.DataDir, Environment.ProcessId, !IsInstalledApplication(), Program.ProfileDirectory, Program.PortableElevated);
            string planPath = Path.Combine(folder, "update-plan.json");
            await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan, AppUpdateCoordinator.JsonOptions), cts.Token);
            ProcessStartInfo start = new(worker) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--coordinate-update");
            start.ArgumentList.Add(planPath);
            AppUpdateStatus = "Подтвердите UAC. Настройки и ваша сборка Zapret сохранятся.";
            _updateCts = null;
            IsDownloadingAppUpdate = false;
            using Process process = Process.Start(start) ?? throw new IOException("Не удалось запустить обновление.");
            await process.WaitForExitAsync(CancellationToken.None);
            string resultPath = Path.Combine(folder, "update-result.json");
            AppUpdateResult? result = File.Exists(resultPath)
                ? JsonSerializer.Deserialize<AppUpdateResult>(await File.ReadAllTextAsync(resultPath)) : null;
            AppUpdateStatus = result?.Message ?? "Обновление прервано. Текущая версия продолжает работать.";
        }
        catch (OperationCanceledException) { AppUpdateStatus = "Загрузка отменена. Текущая версия и настройки сохранены."; }
        finally { _updateCts = null; IsDownloadingAppUpdate = false; IsUpdatingApp = false; }
    }

    private static bool IsInstalledApplication()
    {
        if (!OperatingSystem.IsWindows()) { return false; }
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}_is1");
        return key?.GetValue("InstallLocation") is string path &&
            Path.TrimEndingDirectorySeparator(path).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatUpdateStatus(string installed, ReleaseCheckResult result)
    {
        if (string.IsNullOrWhiteSpace(result.LatestVersion))
        {
            return result.Error ?? "Ошибка проверки";
        }

        string tag = result.FromCache ? " · кэш" : result.UsedRateLimitFallback ? " · web" : string.Empty;
        if (string.IsNullOrWhiteSpace(installed))
        {
            return $"{result.LatestVersion}{tag}";
        }

        return SemanticVersion.IsNewer(result.LatestVersion, installed)
            ? $"Доступна {result.LatestVersion}{tag}"
            : $"Актуально ({installed}){tag}";
    }

    private void SaveAndApplyHotkeys()
    {
        _controller.Settings.Hotkeys.Enabled = HotkeysEnabled;
        _controller.Settings.Hotkeys.SwitchZapret = HotkeyZapret.Trim();
        _controller.Settings.Hotkeys.SwitchHybrid = HotkeyHybrid.Trim();
        _controller.Settings.Hotkeys.SwitchVpn = HotkeyVpn.Trim();
        _controller.Settings.Hotkeys.SwitchOff = HotkeyOff.Trim();
        _controller.Settings.Hotkeys.ToggleWindow = HotkeyToggleWindow.Trim();
        SaveSettingsWithNotice();

        IReadOnlyList<string> warnings = _controller.ApplyGlobalHotkeys();
        HotkeyStatusText = warnings.Count == 0
            ? (HotkeysEnabled ? "Хоткеи активны" : "Хоткеи выключены")
            : string.Join("; ", warnings);
    }

    private void ResetDefaultHotkeys()
    {
        HotkeyZapret = "Ctrl+Alt+Z";
        HotkeyHybrid = "Ctrl+Alt+H";
        HotkeyVpn = "Ctrl+Alt+V";
        HotkeyOff = "Ctrl+Alt+X";
        HotkeyToggleWindow = "Ctrl+Alt+T";
        SaveAndApplyHotkeys();
    }

    private async Task RunFullDiagnosticsAsync()
    {
        DiagnosticsSummary = "Проверка доступности и драйверов…";
        ConflictReport conflicts = await _controller.LocalConflictDetector.DetectAsync(CurrentMode);
        ConnectivityCheckResult conn = await _controller.ConnectivityProbe.CheckAsync(
            _controller.Settings.ConnectivityEndpoints,
            TimeSpan.FromSeconds(4));

        DiagWinDivert = conflicts.Items.Any(c => c.Code.Contains("WinDivert", StringComparison.OrdinalIgnoreCase) && !c.Code.Contains("14", StringComparison.OrdinalIgnoreCase));
        DiagWinDivert14 = conflicts.Items.Any(c => c.Code.Contains("WinDivert14", StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(WinDivertStatusText));

        DiagnosticTiles.Clear();
        int? minMs = null;
        foreach (EndpointProbeResult ep in conn.Endpoints)
        {
            string host = Uri.TryCreate(ep.Endpoint, UriKind.Absolute, out Uri? u) ? u.Host : ep.Endpoint;
            string latency = ep.IsReachable ? $"{ep.LatencyMs} ms" : "Ошибка";
            string detail = ep.IsReachable ? "Доступно" : (ep.Error ?? "Нет ответа");
            if (ep.IsReachable && ep.LatencyMs > 0 && (!minMs.HasValue || ep.LatencyMs < minMs.Value))
            {
                minMs = ep.LatencyMs;
            }

            DiagnosticTiles.Add(new DiagnosticEndpointTile(host, latency, ep.IsReachable, detail));
        }

        if (minMs.HasValue)
        {
            _lastConnectivityLatencyMs = minMs.Value;
            UpdateTelemetryLine();
        }

        string conflictLine = conflicts.HasAnyConflicts
            ? $"Конфликты ({conflicts.Items.Count}): " + string.Join("; ", conflicts.Items.Select(c => c.Description))
            : "Конфликты драйверов не найдены.";

        DiagnosticsSummary = $"{conflictLine} Связность: {conn.ReachableCount}/{conn.Endpoints.Count}.";
    }

    private async Task RunServiceCatalogProbeAsync()
    {
        IsProbingServices = true;
        DiagnosticsSummary = "Проверка популярных сервисов (напрямую / Zapret и через Proxy)…";
        try
        {
            ProxyEndpointInfo? ep = _controller.HybridProvider.ResolvePreviewEndpoint();
            IReadOnlyList<ServiceCatalogProbeResult> results = await _controller.ServiceCatalogProbe.ProbeAllAsync(
                ep,
                TimeSpan.FromSeconds(4),
                _pollCts.Token);

            ServiceProbeTiles.Clear();
            foreach (ServiceCatalogProbeResult r in results)
            {
                IBrush brush = r.Verdict switch
                {
                    ServiceProbeVerdict.DirectOk => Brush.Parse("#2EE8A5"),
                    ServiceProbeVerdict.NeedsProxy => Brush.Parse("#FFB020"),
                    _ => ErrorBrush
                };
                ServiceProbeTiles.Add(new ServiceProbeTileView(
                    r.Entry.Id,
                    r.Entry.DisplayName,
                    r.Summary,
                    r.Verdict == ServiceProbeVerdict.DirectOk,
                    r.Verdict != ServiceProbeVerdict.DirectOk,
                    brush,
                    r.Entry.Domains));
            }

            int directCount = results.Count(r => r.Verdict == ServiceProbeVerdict.DirectOk);
            int proxyCount = results.Count(r => r.Verdict == ServiceProbeVerdict.NeedsProxy);
            DiagnosticsSummary = $"Сервисы: {directCount}/{results.Count} напрямую/Zapret, через Proxy: {proxyCount}.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = $"Ошибка проверки сервисов: {ex.Message}";
        }
        finally
        {
            IsProbingServices = false;
        }
    }

    public async Task AddServiceDomainsToHybridAsync(IReadOnlyList<string> domains, string serviceName)
    {
        if (domains.Count == 0)
        {
            return;
        }

        List<string> merged = _controller.Settings.Hybrid.CustomProxyDomains
            .Concat(domains)
            .Select(HybridDomainCatalog.NormalizeDomainPattern)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _controller.Settings.Hybrid.CustomProxyDomains = merged;
        HybridCustomDomainsText = string.Join(", ", merged);
        SaveHybridSettingsSilent();
        await _controller.HybridProvider.RefreshRulesAsync();
        DiagnosticsSummary = $"Домены «{serviceName}» добавлены в Гибрид ({merged.Count} всего).";
    }

    private async Task ApplyHybridSettingsAsync()
    {
        HybridSettings h = _controller.Settings.Hybrid;
        h.CustomProxyHost = string.IsNullOrWhiteSpace(HybridCustomProxyHost) ? "127.0.0.1" : HybridCustomProxyHost.Trim();
        if (int.TryParse(HybridCustomProxyPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535)
        {
            h.CustomProxySocksPort = port;
        }
        else
        {
            HybridCustomProxyPort = h.CustomProxySocksPort.ToString(CultureInfo.InvariantCulture);
        }

        h.CustomProxyDomains = HybridCustomDomainsText
            .Split([',', ';', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(HybridDomainCatalog.NormalizeDomainPattern)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        h.ProxyAppExecutables = HybridAppsText
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        h.ProxiFyreExePath = HybridProxiFyrePath.Trim();
        h.TelegramWsProxyPath = HybridTgWsProxyPath.Trim();

        SaveHybridSettingsSilent();
        await _controller.HybridProvider.RefreshRulesAsync();
    }

    private void SaveHybridSettingsSilent()
    {
        SaveSettingsWithNotice();
        UpdateHybridStatusSummary();
        SwitchToHybridCommand.NotifyCanExecuteChanged();
        UpdateTelemetryLine();
    }

    private void UpdateHybridStatusSummary()
    {
        int domainCount = HybridDomainCatalog.BuildEffectiveProxyDomains(_controller.Settings.Hybrid).Count;
        ProxyEndpointInfo? ep = _controller.HybridProvider.ResolvePreviewEndpoint();
        if (ep is null)
        {
            HybridStatusSummary = $"Прокси не настроен · доменов: {domainCount}";
            return;
        }
        string state = _controller.HybridProvider.IsActive ? "Гибрид включён" : "Прокси выбран";
        HybridStatusSummary = $"{state} · {ep.SourceName} · {ep.Host}:{ep.SocksPort} · доменов: {domainCount}";
    }

    private void OpenTelegramWithProxy()
    {
        ProxyEndpointInfo? ep = _controller.HybridProvider.ResolvePreviewEndpoint();
        if (ep is null)
        {
            LastError = "Сначала укажите прокси-клиент или свой SOCKS5 адрес в разделе Гибрид.";
            return;
        }

        try
        {
            string uri = $"tg://socks?server={ep.Host}&port={ep.SocksPort}";
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LastError = $"Не удалось открыть ссылку для Telegram Desktop: {ex.Message}";
        }
    }

    public void LaunchAppWithHybridProxy(string executablePath)
    {
        if (!_controller.HybridProvider.LaunchApplicationWithProxy(executablePath))
        {
            LastError = "Укажите существующий .exe и рабочий SOCKS5 прокси (например v2rayN, WARP, Nekoray или свой порт).";
            return;
        }

        PulseSavedBadge();
    }

    private async Task LoadServiceLogsAsync()
    {
        ServiceDiagnosticsPayload? diag = await _controller.TryGetServiceDiagnosticsAsync();
        if (diag is null)
        {
            LastError = "Служба ORBIT не запущена.";
            return;
        }

        DiagWinDivert = diag.WinDivertPresent;
        DiagWinDivert14 = diag.WinDivert14Present;
        DiagZapretRunning = diag.ZapretServiceRunning;
        OnPropertyChanged(nameof(WinDivertStatusText));

        FormattedLogs.Add(new LogEntryView(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), "SVC", "Pipe", $"Логи службы v{diag.ServiceVersion}", InfoBrush));
        foreach (string line in diag.RecentLogLines.TakeLast(40))
        {
            LogLines.Add(line);
            FormattedLogs.Add(new LogEntryView(string.Empty, "SVC", "Pipe", line, InfoBrush));
        }
    }

    private void ClearAllLogs()
    {
        LogLines.Clear();
        FormattedLogs.Clear();
    }

    private void OpenServiceBat()
    {
        string? bat = _controller.ZapretProvider.ServiceBatPath;
        if (string.IsNullOrWhiteSpace(bat) || !File.Exists(bat))
        {
            LastError = "Файл service.bat не найден.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(bat)
            {
                WorkingDirectory = Path.GetDirectoryName(bat) ?? string.Empty,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private async Task InstallHelperServiceAsync()
    {
        if (!_controller.TryInstallHelperServiceElevated())
        {
            LastError = "Установка службы отменена или ORBIT.Service.exe не найден.";
            return;
        }

        await Task.Delay(2200);
        ExecutionMode mode = await _controller.DetectPrivilegeModeAsync();
        UpdatePrivilegeBanner(mode);
        await RefreshHealthOnceAsync();
    }

    private void RelaunchPortableElevated()
    {
        if (_controller.TryRelaunchPortableElevated())
        {
            RequestExitApplication?.Invoke();
        }
        else
        {
            LastError = "Запрос UAC отменён.";
        }
    }

    private async Task CleanupDriversAsync()
    {
        if (_controller.IsSetupInProgress || IsUpdatingApp) { return; }
        if (_controller.ExecutionMode == ExecutionMode.PortableUnprivileged)
        {
            LastError = "Для очистки драйверов установите службу или запустите с UAC.";
            return;
        }

        try
        {
            await _controller.ZapretProvider.CleanupDriversAsync();
            LastError = string.Empty;
            await RefreshHealthOnceAsync();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private void RunWizardAutoDetect()
    {
        _ = Task.Run(() =>
        {
            string z = WindowsAutoDetector.DetectZapretDir(AppContext.BaseDirectory);
            string h = WindowsAutoDetector.DetectHappExe();
            string v2 = WindowsAutoDetector.DetectV2rayNExe(AppContext.BaseDirectory);
            string am = WindowsAutoDetector.DetectAmneziaVpnExe(AppContext.BaseDirectory);
            string wp = WindowsAutoDetector.DetectWarpExe(AppContext.BaseDirectory);
            string nk = WindowsAutoDetector.DetectNekorayExe(AppContext.BaseDirectory);
            string hy = WindowsAutoDetector.DetectHysteriaExe(AppContext.BaseDirectory);
            string pf = WindowsAutoDetector.DetectProxiFyreExe(AppContext.BaseDirectory);
            string tg = WindowsAutoDetector.DetectTelegramWsProxyExe(AppContext.BaseDirectory);

            Dispatcher.UIThread.Post(() =>
            {
                if (!string.IsNullOrWhiteSpace(z)) ZapretPath = z;
                if (!string.IsNullOrWhiteSpace(h)) HappPath = h;
                if (!string.IsNullOrWhiteSpace(v2)) V2rayNPath = v2;
                if (!string.IsNullOrWhiteSpace(am)) AmneziaVpnPath = am;
                if (!string.IsNullOrWhiteSpace(wp)) WarpPath = wp;
                if (!string.IsNullOrWhiteSpace(nk)) NekorayPath = nk;
                if (!string.IsNullOrWhiteSpace(hy)) HysteriaPath = hy;
                if (!string.IsNullOrWhiteSpace(pf)) HybridProxiFyrePath = pf;
                if (!string.IsNullOrWhiteSpace(tg)) HybridTgWsProxyPath = tg;
            });
        });
    }

    private void SeedRecentLogs()
    {
        foreach (AppLogEntry entry in _controller.Logger.GetRecentEntries())
        {
            LogLines.Add(entry.FormattedLine);
            FormattedLogs.Add(ToLogView(entry));
        }
    }

    private void OnLogEntryLogged(AppLogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LogLines.Add(entry.FormattedLine);
            FormattedLogs.Add(ToLogView(entry));
            while (LogLines.Count > 500)
            {
                LogLines.RemoveAt(0);
            }

            while (FormattedLogs.Count > 500)
            {
                FormattedLogs.RemoveAt(0);
            }
        });
    }

    private static LogEntryView ToLogView(AppLogEntry entry)
    {
        (string lvl, IBrush brush) = entry.Level switch
        {
            AppLogLevel.Warn => ("WARN", WarnBrush),
            AppLogLevel.Error => ("ERR", ErrorBrush),
            AppLogLevel.Debug => ("DBG", DebugBrush),
            _ => ("INFO", InfoBrush)
        };

        return new LogEntryView(
            entry.TimestampUtc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            lvl,
            entry.Category,
            entry.Message,
            brush);
    }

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
        _updateCts?.Cancel();
        _pollCts.Cancel();
        _pollCts.Dispose();
        _autoSelectCts?.Cancel();
        _autoSelectCts?.Dispose();
        _controller.StateMachine.StateChanged -= OnStateMachineChanged;
        _controller.Logger.EntryLogged -= OnLogEntryLogged;
        _controller.HotkeyService.HotkeyPressed -= OnGlobalHotkeyPressed;
    }
}
