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

public sealed class ComponentsViewModel : DrawerViewModel
{
    private readonly IComponentsService _services;
    private bool _loading;
    private int _validationRevision;
    public DiagnosticsViewModel Diagnostics { get; }
    public ComponentsViewModel(IComponentsService services, DiagnosticsViewModel diagnostics, IDrawerHost host, IUiDispatcher dispatcher, CancellationToken lifetime = default)
        : base(host, dispatcher, lifetime)
    {
        _services = services; Diagnostics = diagnostics;
        Strategies = new(); StrategyOptions = new();
        ValidateStrategyCommand = CreateAsyncCommand(ValidateSelectedStrategyAsync, () => !Host.IsBusy && !IsAutoSelecting);
        AutoSelectStrategyCommand = CreateAsyncCommand(RunAutoSelectStrategyAsync, () => !Host.IsBusy && !IsAutoSelecting);
        CancelAutoSelectCommand = CreateCommand(CancelAutoSelect, () => IsAutoSelecting);
        OpenHappCommand = CreateAsyncCommand(() => _services.OpenClientAsync(VpnClientKind.Happ));
        OpenV2rayNCommand = CreateAsyncCommand(() => _services.OpenClientAsync(VpnClientKind.V2rayN));
        OpenAmneziaCommand = CreateAsyncCommand(() => _services.OpenClientAsync(VpnClientKind.AmneziaVpn));
        OpenWarpCommand = CreateAsyncCommand(() => _services.OpenClientAsync(VpnClientKind.Warp));
        OpenNekorayCommand = CreateAsyncCommand(() => _services.OpenClientAsync(VpnClientKind.Nekoray));
        OpenHysteriaCommand = CreateAsyncCommand(() => _services.OpenClientAsync(VpnClientKind.Hysteria));
        OpenServiceBatCommand = CreateCommand(OpenServiceBat);
        InstallServiceCommand = CreateAsyncCommand(InstallHelperServiceAsync);
        RelaunchElevatedCommand = CreateCommand(RelaunchPortableElevated);
        CleanupDriversCommand = CreateAsyncCommand(CleanupDriversAsync);
    }

    private string _zapretVersionText = "—";

    private string _happVersionText = "—";

    private string _v2rayNVersionText = "—";

    private string _amneziaVersionText = "—";

    private string _warpVersionText = "—";

    private string _nekorayVersionText = "—";

    private string _hysteriaVersionText = "—";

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

    private CancellationTokenSource? _autoSelectCts;

    public ObservableCollection<string> Strategies { get; }

    public ObservableCollection<StrategyOption> StrategyOptions { get; }

    public string ZapretVersionText { get => _zapretVersionText; private set => SetProperty(ref _zapretVersionText, value); }

    public string HappVersionText { get => _happVersionText; private set => SetProperty(ref _happVersionText, value); }

    public string V2rayNVersionText { get => _v2rayNVersionText; private set => SetProperty(ref _v2rayNVersionText, value); }

    public string AmneziaVersionText { get => _amneziaVersionText; private set => SetProperty(ref _amneziaVersionText, value); }

    public string WarpVersionText { get => _warpVersionText; private set => SetProperty(ref _warpVersionText, value); }

    public string NekorayVersionText { get => _nekorayVersionText; private set => SetProperty(ref _nekorayVersionText, value); }

    public string HysteriaVersionText { get => _hysteriaVersionText; private set => SetProperty(ref _hysteriaVersionText, value); }

    public string PrivilegeBannerText { get => _privilegeBannerText; private set => SetProperty(ref _privilegeBannerText, value); }

    public string PrivilegeShortBadge { get => _privilegeShortBadge; private set => SetProperty(ref _privilegeShortBadge, value); }

    public bool ShowPrivilegeWarning { get => _showPrivilegeWarning; private set => SetProperty(ref _showPrivilegeWarning, value); }

    public string StrategyHint { get => _strategyHint; private set => SetProperty(ref _strategyHint, value); }

    public bool IsStrategyValid { get => _isStrategyValid; private set => SetProperty(ref _isStrategyValid, value); }

    public string StrategyValidationBadge { get => _strategyValidationBadge; private set => SetProperty(ref _strategyValidationBadge, value); }

    public string AutoSelectProgressText { get => _autoSelectProgressText; private set => SetProperty(ref _autoSelectProgressText, value); }

    public bool HasAutoSelectText => !string.IsNullOrWhiteSpace(AutoSelectProgressText);

    public double AutoSelectPercent { get => _autoSelectPercent; private set => SetProperty(ref _autoSelectPercent, value); }

    public bool IsZapretConfigured => _services.ZapretProvider.IsConfigured();

    public bool IsHappConfigured => _services.IsConfigured(VpnClientKind.Happ);

    public bool IsV2rayNConfigured => _services.IsConfigured(VpnClientKind.V2rayN);

    public bool IsAmneziaConfigured => _services.IsConfigured(VpnClientKind.AmneziaVpn);

    public bool IsWarpConfigured => _services.IsConfigured(VpnClientKind.Warp);

    public bool IsNekorayConfigured => _services.IsConfigured(VpnClientKind.Nekoray);

    public bool IsHysteriaConfigured => _services.IsConfigured(VpnClientKind.Hysteria);

    public bool IsServiceReady => _services.ExecutionMode == ExecutionMode.ServiceIpc;

    public string ZapretComponentStatus => IsZapretConfigured ? "Готов" : "Не найден";

    public string HappComponentStatus => IsHappConfigured ? "Готов" : "Не найден";

    public string V2rayNComponentStatus => IsV2rayNConfigured ? "Готов" : "Не найден";

    public bool IsAutoSelecting
    {
        get => _isAutoSelecting;
        private set { if (SetProperty(ref _isAutoSelecting, value)) { RefreshCommandStates(); if (!IsDisposed) { Host.ActivityChanged(); } } }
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

                Host.StrategyChanged();

                if (!_loading && !string.IsNullOrWhiteSpace(value))
                {
                    _services.Settings.Strategy = value;
                    SaveSettingsWithNotice();
                    UpdateStrategyHint();
                    _ = ValidateSelectedStrategySilentAsync();
                    Host.StrategyChanged();

                    if (Host.CurrentMode == OperationMode.Zapret && !Host.IsBusy && !IsAutoSelecting)
                    {
                        _ = Host.SwitchModeAsync(OperationMode.Zapret);
                    }
                }
            }
        }
    }

    public AsyncRelayCommand ValidateStrategyCommand { get; }

    public AsyncRelayCommand AutoSelectStrategyCommand { get; }

    public RelayCommand CancelAutoSelectCommand { get; }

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

    public void ReloadStrategies()
    {
        _loading = true;
        Strategies.Clear();
        StrategyOptions.Clear();

        foreach (string s in _services.ZapretProvider.ListStrategies())
        {
            Strategies.Add(s);
            StrategyOptions.Add(new StrategyOption(s, Path.GetFileNameWithoutExtension(s)));
        }

        string current = _services.Settings.Strategy;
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
            _services.Settings.Strategy = _selectedStrategy;
            _services.Save();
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
        Host.StrategyChanged();
    }

    private void UpdateStrategyHint()
    {
        if (!_services.ZapretProvider.IsConfigured())
        {
            StrategyHint = "Укажите папку zapret в настройках.";
            return;
        }

        StrategyHint = "При смене стратегии активный zapret перезапустится.";
    }

    public async Task RefreshVersionsAsync()
    {
        try
        {
            (string zVer, string hVer, string v2Ver, string amVer, string wVer, string nkVer, string hyVer) = await Task.Run(() => (
                _services.GetInstalledVersion(null),
                _services.GetInstalledVersion(VpnClientKind.Happ),
                _services.GetInstalledVersion(VpnClientKind.V2rayN),
                _services.GetInstalledVersion(VpnClientKind.AmneziaVpn),
                _services.GetInstalledVersion(VpnClientKind.Warp),
                _services.GetInstalledVersion(VpnClientKind.Nekoray),
                _services.GetInstalledVersion(VpnClientKind.Hysteria)));

            await Ui.InvokeAsync(() =>
            {
                if (IsDisposed) { return; }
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
                Host.ComponentsRefreshed();
            });
        }
        catch
        {
            // Non-fatal
        }
    }

    public void UpdatePrivilegeBanner(ExecutionMode mode)
    {
        Ui.Post(() =>
        {
            if (IsDisposed) { return; }
            Host.ServiceModeChanged(mode);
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

    public Task ValidateSelectedStrategySilentAsync() => ValidateSelectedStrategyAsync(false);

    private Task ValidateSelectedStrategyAsync() => ValidateSelectedStrategyAsync(true);

    private async Task ValidateSelectedStrategyAsync(bool showDetails)
    {
        if (IsDisposed) { return; }
        int revision = ++_validationRevision;
        string strategy = SelectedStrategy;
        if (string.IsNullOrWhiteSpace(strategy) || !_services.ZapretProvider.IsConfigured())
        {
            IsStrategyValid = false;
            StrategyValidationBadge = "Не настроено";
            if (showDetails) { StrategyHint = "Стратегия не выбрана."; }
            return;
        }

        try
        {
            StrategyValidationResult result = await _services.ZapretProvider.ValidateStrategyAsync(strategy, LifetimeToken);
            if (IsDisposed || LifetimeToken.IsCancellationRequested || revision != _validationRevision) { return; }
            IsStrategyValid = result.IsValid;
            StrategyValidationBadge = result.IsValid
                ? $"Готово ({result.ReferencedFiles.Count})"
                : $"Ошибка: {(result.Errors.Count > 0 ? result.Errors[0] : "невалидна")}";
            if (showDetails)
            {
                StrategyHint = result.IsValid
                    ? $"Стратегия валидна: {result.ReferencedFiles.Count} файл(ов)."
                    : $"Ошибка стратегии: {string.Join("; ", result.Errors)}";
                Host.LastError = result.IsValid ? string.Empty : StrategyHint;
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (IsDisposed || revision != _validationRevision) { return; }
            IsStrategyValid = false;
            StrategyValidationBadge = "Ошибка проверки";
        }
    }

    private async Task RunAutoSelectStrategyAsync()
    {
        if (_services.IsSetupInProgress || Host.IsUpdatingApp) { return; }
        if (_services.ExecutionMode == ExecutionMode.PortableUnprivileged)
        {
            Host.LastError = "Автоподбор требует установленной службы или прав администратора.";
            return;
        }

        IsAutoSelecting = true;
        AutoSelectPercent = 0;
        AutoSelectProgressText = "Поиск лучшей стратегии…";
        OnPropertyChanged(nameof(HasAutoSelectText));
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(LifetimeToken);
        _autoSelectCts = cts;
        CancellationToken token = cts.Token;

        try
        {
            DispatcherProgress<StrategyAutoSelectProgress> progress = new(Ui, p =>
            {
                if (IsDisposed || token.IsCancellationRequested || !ReferenceEquals(_autoSelectCts, cts)) { return; }
                double pct = p.TotalCount > 0 ? (double)p.CurrentIndex / p.TotalCount * 100.0 : 0;
                AutoSelectPercent = pct;
                AutoSelectProgressText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{p.CurrentIndex}/{p.TotalCount}] {Path.GetFileNameWithoutExtension(p.StrategyName)} — {p.Stage}");
                OnPropertyChanged(nameof(HasAutoSelectText));
            });

            ModeSwitchOptions options = new(SelectedStrategy, _services.Settings.AutoConnectHapp, _services.Settings.HideHappWindow,
                _services.Settings.AutoResolveConflicts, false, _services.Settings.ConnectivityEndpoints);
            StrategyAutoSelectResult result = await _services.AutoSelectAsync(options, progress, token);
            token.ThrowIfCancellationRequested();

            if (result.FoundWorkingStrategy && !string.IsNullOrWhiteSpace(result.BestStrategyName))
            {
                _loading = true;
                SelectedStrategy = result.BestStrategyName;
                _loading = false;
                _services.Settings.Strategy = result.BestStrategyName;
                SaveSettingsWithNotice();
                AutoSelectProgressText = $"Выбрана: {Path.GetFileNameWithoutExtension(result.BestStrategyName)}";
                Host.LastError = string.Empty;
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
        catch (OperationCanceledException)
        {
            if (!IsDisposed) { AutoSelectProgressText = "Автоподбор отменён."; }
        }
        catch (Exception ex)
        {
            if (IsDisposed) { return; }
            Host.LastError = $"Ошибка автоподбора: {ex.Message}";
            AutoSelectProgressText = string.Empty;
        }
        finally
        {
            OnPropertyChanged(nameof(HasAutoSelectText));
            _autoSelectCts = null;
            IsAutoSelecting = false;
            if (!IsDisposed) { await Host.RefreshHealthAsync(); }
        }
    }

    private void CancelAutoSelect() => _autoSelectCts?.Cancel();

    private void OpenServiceBat()
    {
        try { _services.OpenServiceBat(); }
        catch (Exception ex) { Host.LastError = ex.Message; }
    }

    private async Task InstallHelperServiceAsync()
    {
        if (!_services.TryInstallHelperServiceElevated())
        {
            Host.LastError = "Установка службы отменена или ORBIT.Service.exe не найден.";
            return;
        }

        await Task.Delay(2200, LifetimeToken);
        ExecutionMode mode = await _services.DetectPrivilegeModeAsync(LifetimeToken);
        UpdatePrivilegeBanner(mode);
        await Host.RefreshHealthAsync();
    }

    private void RelaunchPortableElevated()
    {
        if (_services.TryRelaunchPortableElevated())
        {
            Host.RequestExit();
        }
        else
        {
            Host.LastError = "Запрос UAC отменён.";
        }
    }

    private async Task CleanupDriversAsync()
    {
        if (_services.IsSetupInProgress || Host.IsUpdatingApp) { return; }
        if (_services.ExecutionMode == ExecutionMode.PortableUnprivileged)
        {
            Host.LastError = "Для очистки драйверов установите службу или запустите с UAC.";
            return;
        }

        try
        {
            await _services.ZapretProvider.CleanupDriversAsync(LifetimeToken);
            Host.LastError = string.Empty;
            await Host.RefreshHealthAsync();
        }
        catch (Exception ex)
        {
            Host.LastError = ex.Message;
        }
    }

    private void SaveSettingsWithNotice() { _services.Save(); Host.SettingsSaved(); }
    public void LoadFromSettings() { ReloadStrategies(); _ = RefreshVersionsAsync(); }
    public override void RefreshCommandStates()
    {
        ValidateStrategyCommand.NotifyCanExecuteChanged(); AutoSelectStrategyCommand.NotifyCanExecuteChanged(); CancelAutoSelectCommand.NotifyCanExecuteChanged();
    }
    public override void Dispose() { _autoSelectCts?.Cancel(); base.Dispose(); }
}
