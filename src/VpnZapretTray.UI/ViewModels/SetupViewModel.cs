using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.Setup;
using VpnZapretTray.UI.Services;

namespace VpnZapretTray.UI.ViewModels;

public sealed class SetupViewModel : ObservableObject
{
    private readonly AppController _controller;
    private readonly FirstRunSetupActions _actions;
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private bool _completed;
    private int _step;
    private bool _hasError;
    private bool _showAdvanced;
    private bool _useZapret = true;
    private bool _useVpn;
    private bool _useExistingZapret;
    private string _selectedTestStrategy = "";
    private string _status = "Готово к настройке. Подготовим файлы и сохраним выбранные компоненты.";
    private string _zapretPath = "";
    private string _happPath = "";
    private string _v2rayNPath = "";
    private VpnClientOption _vpnClient;

    public SetupViewModel(AppController controller)
    {
        _controller = controller;
        _actions = new FirstRunSetupActions(controller);
        VpnClients =
        [
            new(VpnClientKind.Auto, "Автоматически"),
            new(VpnClientKind.V2rayN, "v2rayN"),
            new(VpnClientKind.Happ, "Happ"),
            new(VpnClientKind.AmneziaVpn, "AmneziaVPN"),
            new(VpnClientKind.Warp, "Cloudflare WARP"),
            new(VpnClientKind.Nekoray, "Nekoray / Nekobox"),
            new(VpnClientKind.Hysteria, "Hysteria 2")
        ];
        _vpnClient = VpnClients.FirstOrDefault(v => v.Kind == controller.Settings.VpnClient) ?? VpnClients[0];
        CopyPaths();
        _useExistingZapret = LocalZapretPackage.IsInstallation(ZapretPath);
        _useZapret = controller.Settings.EnableZapretMode;
        _useVpn = controller.Settings.FirstRunCompleted && controller.Settings.EnableVpnMode;
        DetectCommand = new AsyncRelayCommand(DetectAsync, () => !IsBusy, ShowError);
        RunCommand = new AsyncRelayCommand(RunAsync, () => !IsBusy && !Completed, ShowError);
        NextCommand = new RelayCommand(Next, () => CanEdit);
        BackCommand = new RelayCommand(() => { _step = 0; HasError = false; NotifyPage(); }, () => CanEdit);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        DownloadV2rayNCommand = new RelayCommand(() => AppController.OpenExternalUrl("https://github.com/2dust/v2rayN/releases/latest"));
        DownloadHappCommand = new RelayCommand(() => AppController.OpenExternalUrl("https://github.com/Happ-proxy/happ-desktop/releases/latest"));
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(), () => !IsBusy);
        ToggleAdvancedCommand = new RelayCommand(() => ShowAdvanced = !ShowAdvanced);
        TestStrategyCommand = new AsyncRelayCommand(TestStrategyAsync, () => CanTestStrategy, ShowError);
    }

    public event Action? CloseRequested;
    public IReadOnlyList<VpnClientOption> VpnClients { get; }
    public VpnClientOption VpnClient
    {
        get => _vpnClient;
        set { if (SetProperty(ref _vpnClient, value)) { NotifySelection(); } }
    }
    public bool UseZapret
    {
        get => _useZapret;
        set { if (SetProperty(ref _useZapret, value)) { NotifySelection(); } }
    }
    public bool UseVpn
    {
        get => _useVpn;
        set { if (SetProperty(ref _useVpn, value)) { NotifySelection(); } }
    }
    public IReadOnlyList<string> TestStrategies { get; private set; } = Array.Empty<string>();
    public string SelectedTestStrategy
    {
        get => _selectedTestStrategy;
        set
        {
            if (SetProperty(ref _selectedTestStrategy, value))
            {
                OnPropertyChanged(nameof(CanTestStrategy));
                TestStrategyCommand.NotifyCanExecuteChanged();
            }
        }
    }
    public bool CanTestStrategy => Completed && UseZapret && !IsBusy && !string.IsNullOrWhiteSpace(SelectedTestStrategy);
    public bool ShowStrategyTest => Completed && UseZapret;
    public bool ShowSourceNotice => UseZapret && !Completed;
    public IReadOnlyList<string> ZapretSources { get; } = ["Моя папка Zapret", "Официальная сборка"];
    public int ZapretSourceIndex { get => UseExistingZapret ? 0 : 1; set => UseExistingZapret = value == 0; }
    public bool UseExistingZapret
    {
        get => _useExistingZapret;
        set
        {
            if (!SetProperty(ref _useExistingZapret, value)) { return; }
            OnPropertyChanged(nameof(ZapretSourceIndex));
            OnPropertyChanged(nameof(SourceNotice));
        }
    }
    public string SourceNotice => UseExistingZapret
        ? "Сохраним выбранную версию, стратегии и списки в отдельной защищённой копии. Исходная папка останется на месте. После изменений в ней повторите импорт. Используйте сборку, которой доверяете."
        : "Загрузим официальную сборку с проверкой SHA-256. Свою версию и настройки можно сохранить, выбрав «Моя папка Zapret».";
    public string ZapretPath
    {
        get => _zapretPath;
        set { if (SetProperty(ref _zapretPath, value)) { NotifySelection(); } }
    }
    public string HappPath
    {
        get => _happPath;
        set { if (SetProperty(ref _happPath, value)) { NotifySelection(); } }
    }
    public string V2rayNPath
    {
        get => _v2rayNPath;
        set { if (SetProperty(ref _v2rayNPath, value)) { NotifySelection(); } }
    }
    public bool IsComponentStep => _step == 0;
    public bool IsCheckStep => _step == 1;
    public bool ShowNext => IsComponentStep && !Completed;
    public bool ShowRun => IsCheckStep && !Completed;
    public bool ShowBack => IsCheckStep && !IsBusy && !Completed;
    public bool ShowLater => !Completed && !IsBusy;
    public bool HasError { get => _hasError; private set => SetProperty(ref _hasError, value); }
    public bool ShowAdvanced { get => _showAdvanced; private set => SetProperty(ref _showAdvanced, value); }
    public string HeaderTitle => Completed ? "Всё готово" : IsComponentStep ? "Настроим ORBIT" : "Подготовим компоненты";
    public string HeaderDescription => Completed ? "Настройки сохранены. Можно начинать." :
        IsComponentStep ? "Выберите инструменты для вашего соединения." : "Подготовим файлы и сохраним ваш выбор.";
    public string StepLabel => IsComponentStep ? "01 / 02" : "02 / 02";
    public OperationMode MascotMode => Completed ? (UseZapret ? OperationMode.Zapret : OperationMode.Vpn) : OperationMode.Off;
    public string ZapretStatus => Directory.Exists(ZapretPath) ? "Найден" : "Загрузим";
    public string VpnStatus => File.Exists(V2rayNPath) || File.Exists(HappPath) ? "Найден" : "Необязательно";
    public string SelectedVpnName => VpnClient.Kind == VpnClientKind.Happ ? "Happ" :
        VpnClient.Kind == VpnClientKind.V2rayN ? "v2rayN" : File.Exists(V2rayNPath) ? "v2rayN" : File.Exists(HappPath) ? "Happ" : "VPN";
    public string SelectionSummary => UseZapret && UseVpn ? $"Zapret + {SelectedVpnName}" : UseZapret ? "Zapret" : UseVpn ? SelectedVpnName : "Выберите компоненты";
    public string VpnDescription => File.Exists(V2rayNPath) || File.Exists(HappPath)
        ? $"Найден {SelectedVpnName}. Нужен ваш сервер или подписка." : "Подключите уже настроенный v2rayN или Happ.";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool Completed
    {
        get => _completed;
        private set
        {
            if (SetProperty(ref _completed, value))
            {
                RunCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(CanEdit));
                NotifyPage();
            }
        }
    }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEdit));
                DetectCommand.NotifyCanExecuteChanged(); RunCommand.NotifyCanExecuteChanged();
                CancelCommand.NotifyCanExecuteChanged(); CloseCommand.NotifyCanExecuteChanged();
                NextCommand.NotifyCanExecuteChanged(); BackCommand.NotifyCanExecuteChanged();
                NotifyPage();
            }
        }
    }
    public bool CanEdit => !IsBusy && !Completed;
    public AsyncRelayCommand DetectCommand { get; }
    public AsyncRelayCommand RunCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand CloseCommand { get; }
    public RelayCommand ToggleAdvancedCommand { get; }
    public AsyncRelayCommand TestStrategyCommand { get; }
    public RelayCommand DownloadV2rayNCommand { get; }
    public RelayCommand DownloadHappCommand { get; }

    private async Task DetectAsync()
    {
        IsBusy = true;
        try
        {
            _actions.UseExistingZapret = UseExistingZapret;
            await _actions.DiscoverAsync(CancellationToken.None);
            CopyPaths();
            HasError = false;
            Status = "Поиск завершён. Проверьте найденные компоненты.";
        }
        finally { IsBusy = false; }
    }

    private async Task RunAsync()
    {
        _step = 1;
        HasError = false;
        NotifyPage();
        IsBusy = true;
        using CancellationTokenSource cts = new();
        _cts = cts;
        try
        {
            _controller.Settings.ZapretPath = ZapretPath.Trim().Trim('"');
            _controller.Settings.HappPath = HappPath.Trim().Trim('"');
            _controller.Settings.V2rayNPath = V2rayNPath.Trim().Trim('"');
            _controller.Settings.VpnClient = VpnClient.Kind;
            _controller.Settings.FirstRunCompleted = false;
            _controller.SaveSettings();
            Progress<string> progress = new(message =>
            {
                if (ReferenceEquals(_cts, cts) && !Completed && !cts.IsCancellationRequested) { Status = message; }
            });
            _actions.UseExistingZapret = UseExistingZapret;
            SetupReadiness result = await new SetupWorkflow(_actions).RunAsync(new SetupSelection(UseZapret, UseVpn, UseExistingZapret), progress, cts.Token);
            Completed = true;
            OnPropertyChanged(nameof(CanEdit));
            TestStrategies = _controller.ZapretProvider.ListStrategies();
            OnPropertyChanged(nameof(TestStrategies));
            SelectedTestStrategy = TestStrategies.FirstOrDefault(s => s.Equals(_controller.Settings.Strategy, StringComparison.OrdinalIgnoreCase))
                ?? (TestStrategies.Count > 0 ? TestStrategies[0] : "");
            Status = result.Details + "\nСетевые режимы не переключались. Проверка стратегии необязательна.";
        }
        catch (OperationCanceledException ex)
        {
            Status = "Настройка отменена. Можно повторить подготовку. " + ex.Message;
        }
        finally
        {
            CopyPaths();
            _cts = null;
            IsBusy = false;
        }
    }

    private async Task TestStrategyAsync()
    {
        IsBusy = true;
        HasError = false;
        using CancellationTokenSource cts = new();
        _cts = cts;
        Status = "Проверяем только выбранную стратегию. Затем вернём исходный режим…";
        try
        {
            SingleStrategyCheckResult result = await _actions.TestStrategyAsync(SelectedTestStrategy, cts.Token);
            Status = result.Summary + "\nИсходный режим восстановлен. Настройки уже сохранены.";
        }
        catch (OperationCanceledException)
        {
            Status = "Проверка отменена. Исходный режим восстановлен; настройка завершена.";
        }
        finally
        {
            _cts = null;
            IsBusy = false;
        }
    }

    private void Cancel()
    {
        _cts?.Cancel();
        Status = "Отменяем… Дождитесь завершения установки и восстановления соединения.";
    }
    public void ShowError(Exception ex)
    {
        HasError = true;
        Status = ex.Message;
        _controller.Logger.Error("Setup", ex.Message, ex);
    }
    private void Next()
    {
        if (!UseZapret && !UseVpn)
        {
            HasError = true;
            Status = "Выберите Zapret, VPN или оба варианта.";
            return;
        }
        if (UseZapret && UseExistingZapret && !LocalZapretPackage.IsInstallation(ZapretPath.Trim().Trim('"')))
        {
            HasError = true;
            Status = "Выберите папку вашей сборки с service.bat и bin/winws.exe (или bin/winws2.exe). Для загрузки новой версии выберите «Официальная сборка».";
            return;
        }
        _step = 1;
        HasError = false;
        Status = "Подготовим выбранные компоненты и сохраним настройки. Проверять VPN и перебирать стратегии не будем.";
        NotifyPage();
    }

    private void NotifySelection()
    {
        if (UseZapret || UseVpn) { HasError = false; }
        OnPropertyChanged(nameof(ZapretStatus));
        OnPropertyChanged(nameof(VpnStatus));
        if (_vpnClient is null) { return; }
        OnPropertyChanged(nameof(SelectedVpnName));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(VpnDescription));
    }

    private void NotifyPage()
    {
        TestStrategyCommand?.NotifyCanExecuteChanged();
        foreach (string property in new[] { nameof(IsComponentStep), nameof(IsCheckStep), nameof(ShowNext), nameof(ShowRun),
            nameof(ShowBack), nameof(ShowLater), nameof(HeaderTitle), nameof(HeaderDescription), nameof(StepLabel), nameof(MascotMode), nameof(CanTestStrategy), nameof(ShowStrategyTest), nameof(ShowSourceNotice) })
        {
            OnPropertyChanged(property);
        }
    }

    private void CopyPaths()
    {
        ZapretPath = _controller.Settings.ZapretPath;
        HappPath = _controller.Settings.HappPath;
        V2rayNPath = _controller.Settings.V2rayNPath;
    }
}
