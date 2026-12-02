using System.Diagnostics;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Configuration;
using VpnZapretTray.Core.Diagnostics;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.StateMachine;
using VpnZapretTray.Core.Strategies;
using VpnZapretTray.Core.Updates;
using VpnZapretTray.Ipc;
using VpnZapretTray.Providers.Happ;
using VpnZapretTray.Providers.Hybrid;
using VpnZapretTray.Providers.V2rayN;
using VpnZapretTray.Providers.Vpn;
using VpnZapretTray.Providers.Windows;
using VpnZapretTray.Providers.Zapret;

namespace VpnZapretTray.UI.Services;

public sealed class AppController : IDisposable
{
    public const string DefaultAppRepoOwner = "orbit-zs";
    public const string DefaultAppRepoName = "orbit";

    private readonly NamedPipeIpcClient _pipeClient;
    private readonly InProcessPrivilegedClient _inProcessClient;
    private readonly ReadOnlyLocalPrivilegedClient _readOnlyClient;
    private readonly SwitchablePrivilegedClient _privilegedClient;

    public string DataDir { get; }
    public RollingFileLogger Logger { get; }
    public SettingsStore SettingsStore { get; }
    public AppSettings Settings { get; private set; }
    public bool IsSetupInProgress { get; set; }
    public bool MigratedFromLegacyIni { get; }
    public string? SettingsWarning { get; }

    public ExecutionMode ExecutionMode { get; private set; } = ExecutionMode.Unknown;
    public ZapretDpiBypassProvider ZapretProvider { get; }
    public HappVpnProvider HappProvider { get; }
    public V2rayNVpnProvider V2rayNProvider { get; }
    public AmneziaVpnProvider AmneziaProvider { get; }
    public WarpVpnProvider WarpProvider { get; }
    public NekorayVpnProvider NekorayProvider { get; }
    public HysteriaVpnProvider HysteriaProvider { get; }
    public SwitchableVpnProvider VpnProvider { get; }
    public HybridRoutingService HybridProvider { get; }
    public ServiceCatalogProbe ServiceCatalogProbe { get; }
    public WindowsConflictDetector LocalConflictDetector { get; }
    public HttpConnectivityProbe ConnectivityProbe { get; }
    public ModeSwitchStateMachine StateMachine { get; }
    public StrategyAutoSelector AutoSelector { get; }
    public GitHubUpdateService UpdateService { get; }
    public SelfUpdater SelfUpdater { get; }
    public WindowsAutostartManager AutostartManager { get; }
    public Win32GlobalHotkeyService HotkeyService { get; }

    public AppController(string? dataDirectory = null)
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        DataDir = dataDirectory is not null ? Path.GetFullPath(dataDirectory)
            : string.IsNullOrWhiteSpace(appData) ? Path.Combine(AppContext.BaseDirectory, "data")
            : Path.Combine(appData, "VpnZapretTray");

        Logger = new RollingFileLogger(
            Path.Combine(DataDir, "logs"),
            "app.log",
            maxFileSizeBytes: 2 * 1024 * 1024,
            maxRetainedFiles: 5,
            ringBufferCapacity: 500);

        SettingsStore = new SettingsStore(DataDir, Logger);
        SettingsLoadResult loaded = SettingsStore.Load();
        Settings = loaded.Settings;
        MigratedFromLegacyIni = loaded.MigratedFromLegacyIni;
        SettingsWarning = loaded.WarningMessage;

        // Auto-detect paths if empty
        bool changed = false;
        if (string.IsNullOrWhiteSpace(Settings.ZapretPath))
        {
            string detectedZapret = WindowsAutoDetector.DetectZapretDir(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(detectedZapret))
            {
                Settings.ZapretPath = detectedZapret;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.HappPath))
        {
            string detectedHapp = WindowsAutoDetector.DetectHappExe();
            if (!string.IsNullOrWhiteSpace(detectedHapp))
            {
                Settings.HappPath = detectedHapp;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.V2rayNPath))
        {
            string detectedV2rayN = WindowsAutoDetector.DetectV2rayNExe(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(detectedV2rayN))
            {
                Settings.V2rayNPath = detectedV2rayN;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.AmneziaVpnPath))
        {
            string detected = WindowsAutoDetector.DetectAmneziaVpnExe(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                Settings.AmneziaVpnPath = detected;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.WarpPath))
        {
            string detected = WindowsAutoDetector.DetectWarpExe(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                Settings.WarpPath = detected;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.NekorayPath))
        {
            string detected = WindowsAutoDetector.DetectNekorayExe(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                Settings.NekorayPath = detected;
                changed = true;
            }
        }

        if (string.IsNullOrWhiteSpace(Settings.HysteriaPath))
        {
            string detected = WindowsAutoDetector.DetectHysteriaExe(AppContext.BaseDirectory);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                Settings.HysteriaPath = detected;
                changed = true;
            }
        }

        LocalConflictDetector = new WindowsConflictDetector();
        _pipeClient = new NamedPipeIpcClient(IpcConstants.DefaultPipeName, connectTimeoutMs: 1500);
        _inProcessClient = new InProcessPrivilegedClient(new PrivilegedZapretExecutor(Logger, LocalConflictDetector, requireTrustedDirectory: false));
        _readOnlyClient = new ReadOnlyLocalPrivilegedClient(LocalConflictDetector);
        _privilegedClient = new SwitchablePrivilegedClient(_readOnlyClient);

        ZapretProvider = new ZapretDpiBypassProvider(() => Settings, _privilegedClient, Logger);
        HappProvider = new HappVpnProvider(() => Settings, Logger);
        V2rayNProvider = new V2rayNVpnProvider(() => Settings, _privilegedClient, Logger);
        AmneziaProvider = new AmneziaVpnProvider(() => Settings, _privilegedClient, Logger);
        WarpProvider = new WarpVpnProvider(() => Settings, Logger);
        NekorayProvider = new NekorayVpnProvider(() => Settings, _privilegedClient, Logger);
        HysteriaProvider = new HysteriaVpnProvider(() => Settings, _privilegedClient, Logger);
        VpnProvider = new SwitchableVpnProvider(
            () => Settings,
            HappProvider,
            V2rayNProvider,
            AmneziaProvider,
            WarpProvider,
            NekorayProvider,
            HysteriaProvider);
        HybridProvider = new HybridRoutingService(() => Settings, VpnProvider, DataDir, Logger);
        ServiceCatalogProbe = new ServiceCatalogProbe();
        ConnectivityProbe = new HttpConnectivityProbe();
        StateMachine = new ModeSwitchStateMachine(
            ZapretProvider,
            VpnProvider,
            new PrivilegedAwareConflictDetector(_privilegedClient, LocalConflictDetector),
            ConnectivityProbe,
            Logger,
            HybridProvider);
        AutoSelector = new StrategyAutoSelector(ZapretProvider, ConnectivityProbe, Logger);
        UpdateService = new GitHubUpdateService(AppVersionInfo.CurrentVersion, logger: Logger);
        SelfUpdater = new SelfUpdater(logger: Logger);
        AutostartManager = new WindowsAutostartManager(Logger);
        HotkeyService = new Win32GlobalHotkeyService(Logger);

        if (string.IsNullOrWhiteSpace(Settings.Strategy) || ZapretProvider.ResolveStrategyPath(Settings.Strategy) is null)
        {
            string def = ZapretProvider.GetDefaultStrategy();
            if (!string.IsNullOrWhiteSpace(def))
            {
                Settings.Strategy = def;
                changed = true;
            }
        }

        if (changed)
        {
            SettingsStore.Save(Settings);
        }

        Logger.Info("App", $"VpnZapretTray v{AppVersionInfo.CurrentVersion} initialized. DataDir={DataDir}");
    }

    public async Task<ExecutionMode> DetectPrivilegeModeAsync(CancellationToken ct = default)
    {
        // An explicitly requested UAC session is allowed to manage a user-owned portable runtime.
        // The flag alone never grants privileges and is never sent to the service.
        if (Program.PortableElevated && WindowsPrivilegeHelper.IsCurrentProcessElevated())
        {
            _privilegedClient.SwitchTo(_inProcessClient);
            ExecutionMode = ExecutionMode.PortableElevated;
            return ExecutionMode;
        }

        if (await _pipeClient.IsAvailableAsync(500, ct))
        {
            _privilegedClient.SwitchTo(_pipeClient);
            ExecutionMode = ExecutionMode.ServiceIpc;
            Logger.Info("Privilege", "Connected to VpnZapretTraySvc over Named Pipe IPC (User-space UI, zero UAC).");
            return ExecutionMode;
        }

        if (WindowsPrivilegeHelper.IsCurrentProcessElevated())
        {
            _privilegedClient.SwitchTo(_inProcessClient);
            ExecutionMode = ExecutionMode.PortableElevated;
            Logger.Warn("Privilege", "Helper service not running; using Portable Elevated (in-process) fallback.");
            return ExecutionMode;
        }

        _privilegedClient.SwitchTo(_readOnlyClient);
        ExecutionMode = ExecutionMode.PortableUnprivileged;
        Logger.Warn("Privilege", "Helper service not running and UI is not elevated (read-only portable mode).");
        return ExecutionMode;
    }

    public bool NeedsFirstRunWizard() => !Settings.FirstRunCompleted || Settings.SetupRevision < 1;

    public void SaveSettings() => SettingsStore.Save(Settings);

    public IReadOnlyList<string> ApplyGlobalHotkeys()
    {
        Dictionary<HotkeyAction, string> map = new()
        {
            [HotkeyAction.SwitchZapret] = Settings.Hotkeys.SwitchZapret,
            [HotkeyAction.SwitchHybrid] = Settings.Hotkeys.SwitchHybrid,
            [HotkeyAction.SwitchVpn] = Settings.Hotkeys.SwitchVpn,
            [HotkeyAction.SwitchOff] = Settings.Hotkeys.SwitchOff,
            [HotkeyAction.ToggleWindow] = Settings.Hotkeys.ToggleWindow
        };
        return HotkeyService.ApplyBindings(Settings.Hotkeys.Enabled, map);
    }

    public bool TryInstallHelperServiceElevated()
    {
        string serviceExe = Path.Combine(AppContext.BaseDirectory, "VpnZapretTray.Service.exe");
        if (!File.Exists(serviceExe))
        {
            Logger.Error("Privilege", $"Service executable not found next to UI: {serviceExe}");
            return false;
        }

        return WindowsPrivilegeHelper.TryLaunchElevated(serviceExe, "--install");
    }

    public bool TryRelaunchPortableElevated()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return false;
        }

        List<string> arguments = ["--portable-elevated", "--wait-for-exit", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        if (Program.ProfileDirectory is not null) { arguments.Add("--profile"); arguments.Add(Program.ProfileDirectory); }
        return WindowsPrivilegeHelper.TryLaunchElevated(exe, arguments);
    }

    public Task<ServiceDiagnosticsPayload?> TryGetServiceDiagnosticsAsync(CancellationToken ct = default)
    {
        return FetchServiceDiagnosticsInternalAsync(ct);
    }

    private async Task<ServiceDiagnosticsPayload?> FetchServiceDiagnosticsInternalAsync(CancellationToken ct)
    {
        try
        {
            if (ExecutionMode is ExecutionMode.ServiceIpc or ExecutionMode.PortableElevated)
            {
                return await _privilegedClient.GetServiceDiagnosticsAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn("Diagnostics", $"Unable to query service diagnostics: {ex.Message}");
        }

        return null;
    }

    public async Task<string> ExportDiagnosticBundleAsync(string outputZipPath, CancellationToken ct = default)
    {
        List<string> logFiles = [.. Logger.GetAllLogFilePaths()];
        ServiceDiagnosticsPayload? svcDiag = await TryGetServiceDiagnosticsAsync(ct);
        if (svcDiag is not null && !string.IsNullOrWhiteSpace(svcDiag.ServiceLogPath) && File.Exists(svcDiag.ServiceLogPath))
        {
            logFiles.Add(svcDiag.ServiceLogPath);
        }

        ConflictReport conflicts = await LocalConflictDetector.DetectAsync(StateMachine.Snapshot.CurrentMode, ct);
        ConnectivityCheckResult connectivity = await ConnectivityProbe.CheckAsync(
            Settings.ConnectivityEndpoints,
            TimeSpan.FromSeconds(4),
            ct);

        DiagnosticBundleExporter.Export(
            outputZipPath,
            AppVersionInfo.CurrentVersion,
            ExecutionMode,
            Settings,
            logFiles,
            conflicts,
            connectivity,
            ZapretProvider.ListStrategies());

        Logger.Info("Diagnostics", $"Diagnostic bundle exported to {outputZipPath}");
        return outputZipPath;
    }

    public static void OpenExternalUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
             !uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch error
        }
    }

    public void Dispose()
    {
        HotkeyService.Dispose();
        HybridProvider.Dispose();
        StateMachine.Dispose();
        ConnectivityProbe.Dispose();
        UpdateService.Dispose();
        SelfUpdater.Dispose();
    }

    private sealed class PrivilegedAwareConflictDetector : IConflictDetector
    {
        private readonly IPrivilegedClient _client;
        private readonly IConflictDetector _fallback;

        public PrivilegedAwareConflictDetector(IPrivilegedClient client, IConflictDetector fallback)
        {
            _client = client;
            _fallback = fallback;
        }

        public async Task<ConflictReport> DetectAsync(OperationMode targetMode, CancellationToken cancellationToken = default)
        {
            try
            {
                return await _client.DetectConflictsAsync(targetMode, cancellationToken);
            }
            catch
            {
                return await _fallback.DetectAsync(targetMode, cancellationToken);
            }
        }
    }

    private sealed class ReadOnlyLocalPrivilegedClient : IPrivilegedClient
    {
        private readonly IConflictDetector _conflictDetector;
        private readonly StrategyValidator _validator = new();

        public ReadOnlyLocalPrivilegedClient(IConflictDetector conflictDetector)
        {
            _conflictDetector = conflictDetector;
        }

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<PingResponsePayload> PingAsync(CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        public Task<ZapretStatusPayload> GetZapretStatusAsync(string? zapretDir, CancellationToken cancellationToken = default) =>
            Task.FromResult(PrivilegedZapretExecutor.ReadZapretStatus());

        public Task<StrategyValidationResult> ValidateStrategyAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(zapretDir) || !StrategyValidator.IsSafeStrategyFileName(strategyFileName))
            {
                throw new InvalidOperationException("Некорректный путь к папке zapret или имени стратегии.");
            }

            string strategyPath = Path.Combine(zapretDir, strategyFileName);
            return Task.FromResult(_validator.Validate(strategyPath, zapretDir));
        }

        public Task EnableZapretAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        public Task DisableZapretAsync(CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        public Task CleanupDriversAsync(CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        public Task EnableTcpTimestampsAsync(CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        public Task<ConflictReport> DetectConflictsAsync(OperationMode targetMode, CancellationToken cancellationToken = default) =>
            _conflictDetector.DetectAsync(targetMode, cancellationToken);

        public Task<ServiceDiagnosticsPayload> GetServiceDiagnosticsAsync(CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        public Task StopVpnProcessesAsync(CancellationToken cancellationToken = default) =>
            throw CreateUnavailableException();

        private static InvalidOperationException CreateUnavailableException() =>
            new("Служба VpnZapretTraySvc не запущена. Установите службу или перезапустите приложение с правами администратора.");
    }
}
