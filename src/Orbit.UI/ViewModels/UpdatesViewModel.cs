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

public sealed class UpdatesViewModel : DrawerViewModel
{
    private readonly IUpdatesService _services;
    public UpdatesViewModel(IUpdatesService services, IDrawerHost host, IUiDispatcher dispatcher, CancellationToken lifetime = default)
        : base(host, dispatcher, lifetime)
    {
        _services = services;
        CheckAllUpdatesCommand = CreateAsyncCommand(CheckAllUpdatesAsync);
        ApplySelfUpdateCommand = CreateAsyncCommand(ApplySelfUpdateAsync, () => CanApplySelfUpdate);
        CheckAppUpdatesCommand = CreateAsyncCommand(() => CheckAppUpdatesAsync(true), () => !IsUpdatingApp);
        CancelAppUpdateCommand = CreateCommand(() => _updateCts?.Cancel(), () => IsDownloadingAppUpdate);
    }

    private string _zapretUpdateStatus = "Не проверялось";

    private string _happUpdateStatus = "Не проверялось";

    private string _v2rayNUpdateStatus = "Не проверялось";

    private string _appUpdateStatus = "Не проверялось";

    private ReleaseCheckResult? _pendingAppUpdate;

    private bool _isUpdatingApp;

    private bool _isDownloadingAppUpdate;

    private CancellationTokenSource? _updateCts;

    private int _appCheckRevision;

    public string ZapretUpdateStatus { get => _zapretUpdateStatus; private set => SetProperty(ref _zapretUpdateStatus, value); }

    public string HappUpdateStatus { get => _happUpdateStatus; private set => SetProperty(ref _happUpdateStatus, value); }

    public string V2rayNUpdateStatus { get => _v2rayNUpdateStatus; private set => SetProperty(ref _v2rayNUpdateStatus, value); }

    public string AppUpdateStatus { get => _appUpdateStatus; private set => SetProperty(ref _appUpdateStatus, value); }

    public bool CanApplySelfUpdate => _pendingAppUpdate is not null && !IsUpdatingApp && !Host.IsBusy && !Host.IsAutoSelecting;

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
            if (!IsDisposed) { Host.ActivityChanged(); }
            CancelAppUpdateCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IncludePrereleaseUpdates
    {
        get => _services.Settings.IncludePrereleaseUpdates ?? (SemanticVersion.TryParse(AppVersionInfo.CurrentVersion, out var version) && version.IsPreRelease);
        set
        {
            _appCheckRevision++;
            _services.Settings.IncludePrereleaseUpdates = value;
            _services.Save();
            OnPropertyChanged();
            SetPendingAppUpdate(null);
            AppUpdateStatus = "Канал изменён. Нажмите «Проверить».";
        }
    }

    public bool CheckAppUpdatesAutomatically
    {
        get => _services.Settings.CheckAppUpdatesAutomatically;
        set { _services.Settings.CheckAppUpdatesAutomatically = value; _services.Save(); OnPropertyChanged(); }
    }

    private string AppUpdateCacheKey => IncludePrereleaseUpdates ? "app-preview" : "app-stable";

    public AsyncRelayCommand CheckAllUpdatesCommand { get; }

    public AsyncRelayCommand ApplySelfUpdateCommand { get; }

    public AsyncRelayCommand CheckAppUpdatesCommand { get; }

    public RelayCommand CancelAppUpdateCommand { get; }

    private async Task CheckAllUpdatesAsync()
    {
        int revision = ++_appCheckRevision;
        string key = AppUpdateCacheKey;
        AppSettings settings = _services.Settings;
        ZapretUpdateStatus = "Проверяю…";
        HappUpdateStatus = "Проверяю…";
        V2rayNUpdateStatus = "Проверяю…";
        AppUpdateStatus = "Проверяю…";

        _services.Settings.UpdateCache.TryGetValue("zapret", out var zCache);
        _services.Settings.UpdateCache.TryGetValue("happ", out var hCache);
        _services.Settings.UpdateCache.TryGetValue("v2rayn", out var v2Cache);
        _services.Settings.UpdateCache.TryGetValue(AppUpdateCacheKey, out var aCache);

        Task<ReleaseCheckResult> zTask = _services.CheckZapretAsync(zCache, LifetimeToken);
        Task<ReleaseCheckResult> hTask = _services.CheckHappAsync(hCache, LifetimeToken);
        Task<ReleaseCheckResult> v2Task = _services.CheckV2rayNAsync(v2Cache, LifetimeToken);
        Task<ReleaseCheckResult> aTask = _services.CheckApplicationAsync(aCache, IncludePrereleaseUpdates, LifetimeToken);

        await Task.WhenAll(zTask, hTask, v2Task, aTask);
        LifetimeToken.ThrowIfCancellationRequested();
        if (IsDisposed || !ReferenceEquals(settings, _services.Settings)) { return; }
        bool acceptApp = revision == _appCheckRevision && key == AppUpdateCacheKey;

        ReleaseCheckResult zRes = await zTask;
        ReleaseCheckResult hRes = await hTask;
        ReleaseCheckResult v2Res = await v2Task;
        ReleaseCheckResult aRes = await aTask;

        if (!string.IsNullOrEmpty(zRes.LatestVersion))
        {
            _services.Settings.UpdateCache["zapret"] = _services.ToCacheEntry(zRes);
        }

        if (!string.IsNullOrEmpty(hRes.LatestVersion))
        {
            _services.Settings.UpdateCache["happ"] = _services.ToCacheEntry(hRes);
        }

        if (!string.IsNullOrEmpty(v2Res.LatestVersion))
        {
            _services.Settings.UpdateCache["v2rayn"] = _services.ToCacheEntry(v2Res);
        }

        if (acceptApp && !string.IsNullOrEmpty(aRes.LatestVersion))
        {
            _services.Settings.UpdateCache[aRes.ComponentKey] = _services.ToCacheEntry(aRes);
        }

        _services.Save();

        ZapretUpdateStatus = FormatUpdateStatus(_services.ZapretVersion, zRes);
        HappUpdateStatus = FormatUpdateStatus(_services.HappVersion, hRes);
        V2rayNUpdateStatus = FormatUpdateStatus(_services.V2rayNVersion, v2Res);
        if (!acceptApp) { return; }
        AppUpdateStatus = aRes.Error ?? FormatUpdateStatus(AppVersionInfo.CurrentVersion, aRes);

        bool appHasNewer = aRes.Error is null && SelfUpdater.IsOfficialInstaller(aRes) &&
                           SemanticVersion.IsNewer(aRes.LatestVersion, AppVersionInfo.CurrentVersion) &&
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
        catch (Exception ex) { _services.Logger.Warn("Updates", ex.Message); }
    }

    public async Task CheckAppUpdatesAsync(bool force)
    {
        if (IsDisposed || IsUpdatingApp) { return; }
        int revision = ++_appCheckRevision;
        AppSettings settings = _services.Settings;
        string key = AppUpdateCacheKey;
        _services.Settings.UpdateCache.TryGetValue(key, out var cache);
        if (!force && cache is not null && DateTimeOffset.UtcNow - cache.CheckedAtUtc < TimeSpan.FromDays(1)) { return; }
        AppUpdateStatus = "Проверяю обновления ORBIT…";
        ReleaseCheckResult release = await _services.CheckApplicationAsync(cache, IncludePrereleaseUpdates, LifetimeToken);
        if (IsDisposed || LifetimeToken.IsCancellationRequested || revision != _appCheckRevision ||
            key != AppUpdateCacheKey || !ReferenceEquals(settings, _services.Settings)) { return; }
        _services.Settings.UpdateCache[key] = _services.ToCacheEntry(release);
        _services.Save();
        AppUpdateStatus = release.Error ?? FormatUpdateStatus(AppVersionInfo.CurrentVersion, release);
        SetPendingAppUpdate(release.Error is null && SelfUpdater.IsOfficialInstaller(release) &&
            SemanticVersion.IsNewer(release.LatestVersion, AppVersionInfo.CurrentVersion) ? release : null);
    }

    private async Task ApplySelfUpdateAsync()
    {
        if (!CanApplySelfUpdate || _services.IsSetupInProgress) { return; }
        ReleaseCheckResult update = _pendingAppUpdate!;
        IsUpdatingApp = true;
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(LifetimeToken);
        _updateCts = cts;
        IsDownloadingAppUpdate = true;
        try
        {
            AppUpdateStatus = "Загрузка установщика и проверка SHA-256…";
            SelfUpdateStageResult stage = await _services.DownloadAndStageAsync(update, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (!stage.Succeeded) { AppUpdateStatus = stage.Error ?? "Не удалось загрузить обновление."; return; }
            if (Host.IsBusy || Host.IsAutoSelecting || _services.IsSetupInProgress)
            { AppUpdateStatus = "Завершите переключение или настройку, затем повторите обновление."; return; }
            LifetimeToken.ThrowIfCancellationRequested();
            string? message = await _services.RunInstallerAsync(stage, () =>
            {
                AppUpdateStatus = "Подтвердите UAC. Настройки и ваша сборка Zapret сохранятся.";
                _updateCts = null;
                IsDownloadingAppUpdate = false;
            }, cts.Token);
            if (!IsDisposed) { AppUpdateStatus = message ?? "Обновление прервано. Текущая версия продолжает работать."; }
        }
        catch (OperationCanceledException) { if (!IsDisposed) { AppUpdateStatus = "Загрузка отменена. Текущая версия и настройки сохранены."; } }
        finally { _updateCts = null; IsDownloadingAppUpdate = false; IsUpdatingApp = false; }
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

    public void LoadFromSettings()
    {
        _appCheckRevision++;
        SetPendingAppUpdate(null);
        OnPropertyChanged(nameof(IncludePrereleaseUpdates));
        OnPropertyChanged(nameof(CheckAppUpdatesAutomatically));
    }

    public async Task LoadLastResultAsync()
    {
        try
        {
            AppUpdateResult? result = await _services.TakeLastResultAsync(LifetimeToken);
            if (IsDisposed || result is null) { return; }
            AppUpdateStatus = result.Message;
            if (!result.Succeeded && !result.Cancelled) { Host.LastError = result.Message; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { _services.Logger.Warn("Updates", "Не удалось прочитать результат обновления: " + ex.Message); }
    }
    public void StartAutomaticCheck() { if (CheckAppUpdatesAutomatically) { _ = CheckAppUpdatesInBackgroundAsync(); } }
    public override void RefreshCommandStates()
    {
        OnPropertyChanged(nameof(CanApplySelfUpdate));
        ApplySelfUpdateCommand.NotifyCanExecuteChanged();
        CheckAppUpdatesCommand.NotifyCanExecuteChanged();
        CancelAppUpdateCommand.NotifyCanExecuteChanged();
    }
    public override void Dispose() { _updateCts?.Cancel(); base.Dispose(); }
}
