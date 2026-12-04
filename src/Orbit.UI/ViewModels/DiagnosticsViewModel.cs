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

public sealed class DiagnosticsViewModel : DrawerViewModel
{
    private readonly IDiagnosticsService _services;
    public DiagnosticsViewModel(IDiagnosticsService services, IDrawerHost host, IUiDispatcher dispatcher, CancellationToken lifetime = default)
        : base(host, dispatcher, lifetime)
    {
        _services = services;
        LogLines = new(); FormattedLogs = new(); DiagnosticTiles = new(); ServiceProbeTiles = new();
        RunDiagnosticsCommand = CreateAsyncCommand(RunFullDiagnosticsAsync);
        ProbeServicesCommand = CreateAsyncCommand(RunServiceCatalogProbeAsync, () => !IsProbingServices);
        RefreshServiceLogsCommand = CreateAsyncCommand(LoadServiceLogsAsync);
        ClearLogsCommand = CreateCommand(ClearAllLogs);
        SeedRecentLogs();
        _services.Logger.EntryLogged += OnLogEntryLogged;
    }

    private static readonly IBrush InfoBrush = Brush.Parse("#8B95AA");

    private static readonly IBrush WarnBrush = Brush.Parse("#F5A524");

    private static readonly IBrush ErrorBrush = Brush.Parse("#F06565");

    private static readonly IBrush DebugBrush = Brush.Parse("#666E84");

    private bool _isProbingServices;

    private string _diagnosticsSummary = "Нажмите «Повторить», чтобы проверить YouTube, Discord и драйверы.";

    private bool _diagZapretRunning;

    private bool _diagWinDivert;

    private bool _diagWinDivert14;

    private bool _diagServiceConnected;

    public ObservableCollection<string> LogLines { get; }

    public ObservableCollection<LogEntryView> FormattedLogs { get; }

    public ObservableCollection<DiagnosticEndpointTile> DiagnosticTiles { get; }

    public ObservableCollection<ServiceProbeTileView> ServiceProbeTiles { get; }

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

    public string DiagnosticsSummary { get => _diagnosticsSummary; set => SetProperty(ref _diagnosticsSummary, value); }

    public bool DiagZapretRunning { get => _diagZapretRunning; private set => SetProperty(ref _diagZapretRunning, value); }

    public bool DiagWinDivert { get => _diagWinDivert; private set => SetProperty(ref _diagWinDivert, value); }

    public bool DiagWinDivert14 { get => _diagWinDivert14; private set => SetProperty(ref _diagWinDivert14, value); }

    public bool DiagServiceConnected { get => _diagServiceConnected; private set => SetProperty(ref _diagServiceConnected, value); }

    public string WinDivertStatusText => (DiagWinDivert || DiagWinDivert14) ? "Активен" : "Не установлен";

    public AsyncRelayCommand RunDiagnosticsCommand { get; }

    public AsyncRelayCommand ProbeServicesCommand { get; }

    public AsyncRelayCommand RefreshServiceLogsCommand { get; }

    public RelayCommand ClearLogsCommand { get; }

    public async Task ExportDiagnosticsToPathAsync(string zipPath)
    {
        try
        {
            await _services.ExportDiagnosticBundleAsync(zipPath, LifetimeToken);
            if (IsDisposed || LifetimeToken.IsCancellationRequested) { return; }
            DiagnosticsSummary = $"Архив сохранён: {Path.GetFileName(zipPath)}";
        }
        catch (Exception ex)
        {
            if (IsDisposed || LifetimeToken.IsCancellationRequested) { return; }
            Host.LastError = $"Не удалось экспортировать диагностику: {ex.Message}";
        }
    }

    private async Task RunFullDiagnosticsAsync()
    {
        DiagnosticsSummary = "Проверка доступности и драйверов…";
        ConflictReport conflicts = await _services.LocalConflictDetector.DetectAsync(Host.CurrentMode, LifetimeToken);
        LifetimeToken.ThrowIfCancellationRequested();
        ConnectivityCheckResult conn = await _services.ConnectivityProbe.CheckAsync(
            _services.Settings.ConnectivityEndpoints,
            TimeSpan.FromSeconds(4), LifetimeToken);

        LifetimeToken.ThrowIfCancellationRequested();
        if (IsDisposed) { return; }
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
            Host.ReportLatency(minMs.Value);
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
            ProxyEndpointInfo? ep = _services.PreviewEndpoint;
            IReadOnlyList<ServiceCatalogProbeResult> results = await _services.ProbeServicesAsync(
                ep,
                TimeSpan.FromSeconds(4),
                LifetimeToken);

            LifetimeToken.ThrowIfCancellationRequested();
            if (IsDisposed) { return; }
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
            if (IsDisposed) { return; }
            Host.LastError = $"Ошибка проверки сервисов: {ex.Message}";
        }
        finally
        {
            IsProbingServices = false;
        }
    }

    private async Task LoadServiceLogsAsync()
    {
        ServiceDiagnosticsPayload? diag = await _services.TryGetServiceDiagnosticsAsync(LifetimeToken);
        if (IsDisposed || LifetimeToken.IsCancellationRequested) { return; }
        if (diag is null)
        {
            Host.LastError = "Служба ORBIT не запущена.";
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

    private void SeedRecentLogs()
    {
        foreach (AppLogEntry entry in _services.Logger.GetRecentEntries())
        {
            LogLines.Add(entry.FormattedLine);
            FormattedLogs.Add(ToLogView(entry));
        }
    }

    private void OnLogEntryLogged(AppLogEntry entry)
    {
        Ui.Post(() =>
        {
            if (IsDisposed) { return; }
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

    public OperationMode CurrentMode => Host.CurrentMode;
    public void NotifyModeChanged() => OnPropertyChanged(nameof(CurrentMode));
    public Task AddServiceDomainsToHybridAsync(IReadOnlyList<string> domains, string serviceName) => Host.AddHybridDomainsAsync(domains, serviceName);
    public void SetServiceConnected(bool value) => DiagServiceConnected = value;
    public void UpdateObservation(bool running, bool winDivert, bool winDivert14)
    {
        DiagZapretRunning = running; DiagWinDivert = winDivert; DiagWinDivert14 = winDivert14;
        OnPropertyChanged(nameof(WinDivertStatusText));
    }
    public override void Dispose()
    {
        _services.Logger.EntryLogged -= OnLogEntryLogged;
        base.Dispose();
    }
}
