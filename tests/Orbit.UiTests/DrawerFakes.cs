using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Diagnostics;
using Orbit.Core.Domain;
using Orbit.Core.StateMachine;
using Orbit.Core.Strategies;
using Orbit.Core.Updates;
using Orbit.Ipc;
using Orbit.UI.Services;

namespace Orbit.UiTests;

internal sealed class FakeHost : IDrawerHost
{
    public OperationMode CurrentMode { get; set; }
    public bool IsBusy { get; set; }
    public bool IsAutoSelecting { get; set; }
    public bool IsUpdatingApp { get; set; }
    public bool ShowSavedBadge { get; set; }
    public string LastError { get; set; } = "";
    public string StatusMessage { get; set; } = "";
    public int Saved { get; private set; }
    public int ActivityNotifications { get; private set; }
    public int ConfigurationNotifications { get; private set; }
    public int StrategyNotifications { get; private set; }
    public int Latency { get; private set; } = -1;
    public List<OperationMode> Switches { get; } = [];
    public Action? OnActivity { get; set; }
    public void SettingsSaved() => Saved++;
    public void ReportCommandError(Exception exception) => LastError = exception.Message;
    public void ActivityChanged() { ActivityNotifications++; OnActivity?.Invoke(); }
    public void ConfigurationChanged(bool reloadStrategies = false) => ConfigurationNotifications++;
    public void StrategyChanged() => StrategyNotifications++;
    public void ComponentsRefreshed() { }
    public void ReportLatency(int latency) => Latency = latency;
    public void ServiceModeChanged(ExecutionMode mode) { }
    public void RequestSetup() { }
    public void RequestExit() { }
    public Task RefreshHealthAsync() => Task.CompletedTask;
    public Task SwitchModeAsync(OperationMode mode) { Switches.Add(mode); return Task.CompletedTask; }
    public Task AddHybridDomainsAsync(IReadOnlyList<string> domains, string serviceName) => Task.CompletedTask;
}

internal sealed class ImmediateDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
    public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
}

internal sealed class QueuedDispatcher : IUiDispatcher
{
    private readonly Queue<Action> _queue = new();
    public void Post(Action action) => _queue.Enqueue(action);
    public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
    public void Drain() { while (_queue.TryDequeue(out Action? action)) { action(); } }
}

internal sealed class MemoryLogger : IAppLogger
{
    private Action<AppLogEntry>? _entries;
    public int Subscribers => _entries?.GetInvocationList().Length ?? 0;
    public event Action<AppLogEntry>? EntryLogged { add => _entries += value; remove => _entries -= value; }
    public IReadOnlyList<AppLogEntry> GetRecentEntries() => [];
    public void Log(AppLogLevel level, string category, string message, Exception? exception = null) =>
        _entries?.Invoke(new AppLogEntry(DateTimeOffset.UtcNow, level, category, message));
}

/// <summary>All operations remain in memory: no AppController, processes, registry, network or global hotkeys.</summary>
internal sealed class MemoryServices : ISettingsService, IHybridEditorService, IDiagnosticsService, IUpdatesService, IComponentsService,
    IAutostartManager, IConflictDetector, IConnectivityProbe, IDpiBypassProvider
{
    public AppSettings Settings { get; set; } = new();
    public int Saves { get; private set; }
    public int RuleRefreshes { get; private set; }
    public int Launches { get; private set; }
    public int Installs { get; private set; }
    public int AutostartWrites { get; private set; }
    public bool AutostartEnabled { get; set; }
    public Exception? AutostartError { get; set; }
    public bool IsSetupInProgress { get; set; }
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.ServiceIpc;
    public bool IsActive { get; set; }
    public ProxyEndpointInfo? PreviewEndpoint { get; set; } = new("127.0.0.1", 10808, null, "Fake");
    public MemoryLogger Log { get; } = new();
    public IAppLogger Logger => Log;
    public IAutostartManager AutostartManager => this;
    public IConflictDetector LocalConflictDetector => this;
    public IConnectivityProbe ConnectivityProbe => this;
    public IDpiBypassProvider ZapretProvider => this;
    public string Name => "Fake";
    public string ZapretVersion => "1.0";
    public string HappVersion => "1.0";
    public string V2rayNVersion => "1.0";
    public List<string> Strategies { get; set; } = ["a.bat", "b.bat"];
    public Func<CancellationToken, Task<DetectedComponentPaths>> Discover { get; set; } = _ => Task.FromResult(new DetectedComponentPaths("", "", "", "", "", "", "", "", ""));
    public Func<CancellationToken, Task<IReadOnlyList<ServiceCatalogProbeResult>>> Probe { get; set; } = _ => Task.FromResult<IReadOnlyList<ServiceCatalogProbeResult>>([]);
    public Func<string, CancellationToken, Task<StrategyValidationResult>> Validate { get; set; } = (name, _) => Task.FromResult(Validation(name, true));
    public Func<ModeSwitchOptions, IProgress<StrategyAutoSelectProgress>, CancellationToken, Task<StrategyAutoSelectResult>> Select { get; set; } = (_, _, _) => Task.FromResult(new StrategyAutoSelectResult(false, null, [], false));
    public Func<bool, CancellationToken, Task<ReleaseCheckResult>> CheckApp { get; set; } = (preview, _) => Task.FromResult(Release(preview));
    public Func<CancellationToken, Task<SelfUpdateStageResult>> Stage { get; set; } = _ => Task.FromResult(new SelfUpdateStageResult(true, "fake-installer.exe", new string('a', 64), null));
    public void Save() => Saves++;
    public bool IsEnabled() => AutostartEnabled;
    public void SetEnabled(bool enabled, string path, bool elevated) { AutostartWrites++; if (AutostartError is not null) { throw AutostartError; } AutostartEnabled = enabled; }
    public Task<DetectedComponentPaths> DiscoverPathsAsync(CancellationToken ct) => Discover(ct);
    public Task RefreshRulesAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); RuleRefreshes++; return Task.CompletedTask; }
    public bool LaunchApplicationWithProxy(string path) { Launches++; return true; }
    public void OpenTelegram(ProxyEndpointInfo endpoint) => Launches++;
    public Task<ConflictReport> DetectAsync(OperationMode mode, CancellationToken cancellationToken = default) => Task.FromResult(ConflictReport.Empty(DateTimeOffset.UtcNow));
    public Task<ConnectivityCheckResult> CheckAsync(IReadOnlyList<string> endpoints, TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult(new ConnectivityCheckResult(DateTimeOffset.UtcNow, [new("https://example.test/", true, 12, 200, null)]));
    public Task<IReadOnlyList<ServiceCatalogProbeResult>> ProbeServicesAsync(ProxyEndpointInfo? endpoint, TimeSpan timeout, CancellationToken ct) => Probe(ct);
    public Task<ServiceDiagnosticsPayload?> TryGetServiceDiagnosticsAsync(CancellationToken ct) => Task.FromResult<ServiceDiagnosticsPayload?>(null);
    public Task ExportDiagnosticBundleAsync(string path, CancellationToken ct) => Task.CompletedTask;
    public Task<ReleaseCheckResult> CheckZapretAsync(UpdateCacheEntry? cache, CancellationToken ct) => Task.FromResult(Release(false) with { ComponentKey = "zapret" });
    public Task<ReleaseCheckResult> CheckHappAsync(UpdateCacheEntry? cache, CancellationToken ct) => Task.FromResult(Release(false) with { ComponentKey = "happ" });
    public Task<ReleaseCheckResult> CheckV2rayNAsync(UpdateCacheEntry? cache, CancellationToken ct) => Task.FromResult(Release(false) with { ComponentKey = "v2rayn" });
    public Task<ReleaseCheckResult> CheckApplicationAsync(UpdateCacheEntry? cache, bool preview, CancellationToken ct) => CheckApp(preview, ct);
    public UpdateCacheEntry ToCacheEntry(ReleaseCheckResult result) => new() { LatestVersion = result.LatestVersion, CheckedAtUtc = DateTimeOffset.UtcNow };
    public Task<SelfUpdateStageResult> DownloadAndStageAsync(ReleaseCheckResult release, CancellationToken ct) => Stage(ct);
    public Task<string?> RunInstallerAsync(SelfUpdateStageResult stage, Action onHandoff, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Installs++; onHandoff(); return Task.FromResult<string?>("Fake install finished"); }
    public Task<AppUpdateResult?> TakeLastResultAsync(CancellationToken ct) => Task.FromResult<AppUpdateResult?>(null);
    public bool IsConfigured() => true;
    public bool IsConfigured(VpnClientKind kind) => true;
    public string GetInstalledVersion(VpnClientKind? kind) => "1.0";
    public Task OpenClientAsync(VpnClientKind kind) => Task.CompletedTask;
    public IReadOnlyList<string> ListStrategies() => Strategies;
    public string? ResolveStrategyPath(string? name) => name;
    public Task<StrategyValidationResult> ValidateStrategyAsync(string name, CancellationToken cancellationToken = default) => Validate(name, cancellationToken);
    public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(new ProviderHealth(true, false, false, ServiceRuntimeState.Stopped, "Fake", null));
    public Task EnableAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task DisableAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task CleanupDriversAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task<StrategyAutoSelectResult> AutoSelectAsync(ModeSwitchOptions options, IProgress<StrategyAutoSelectProgress> progress, CancellationToken ct) => Select(options, progress, ct);
    public bool TryInstallHelperServiceElevated() => false;
    public bool TryRelaunchPortableElevated() => false;
    public Task<ExecutionMode> DetectPrivilegeModeAsync(CancellationToken ct) => Task.FromResult(ExecutionMode);
    public void OpenServiceBat() => Launches++;
    public static StrategyValidationResult Validation(string name, bool valid) => new(name, name, valid, null, valid ? [] : ["invalid"], [], []);
    public static ReleaseCheckResult Release(bool preview) => new(preview ? "app-preview" : "app-stable", "9.0.0", false, false,
        "https://github.com/orbit-zs/orbit/releases/tag/v9.0.0", "https://github.com/orbit-zs/orbit/releases/download/v9.0.0/ORBIT-Setup-9.0.0-win-x64.exe",
        "ORBIT-Setup-9.0.0-win-x64.exe", "https://github.com/orbit-zs/orbit/releases/download/v9.0.0/SHA256SUMS.txt", null, null);
}
