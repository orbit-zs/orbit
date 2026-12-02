using System.Text.Json.Serialization;

namespace VpnZapretTray.Core.Domain;

public enum OperationMode
{
    Off = 0,
    Zapret = 1,
    Vpn = 2,
    Hybrid = 3
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum VpnClientKind
{
    Auto = 0,
    Happ = 1,
    V2rayN = 2,
    AmneziaVpn = 3,
    Warp = 4,
    Nekoray = 5,
    Hysteria = 6
}

public enum SwitchPhase
{
    Idle = 0,
    CheckingConflicts = 1,
    DisablingPrevious = 2,
    EnablingTarget = 3,
    VerifyingHealth = 4,
    RollingBack = 5,
    Completed = 6,
    Cancelled = 7,
    Faulted = 8
}

public enum ExecutionMode
{
    Unknown = 0,
    ServiceIpc = 1,
    PortableElevated = 2,
    PortableUnprivileged = 3
}

public enum ServiceRuntimeState
{
    NotInstalled = 0,
    Stopped = 1,
    Running = 2,
    StartPending = 3,
    StopPending = 4,
    Faulted = 5
}

public enum ConflictSeverity
{
    Info = 0,
    Warning = 1,
    Blocking = 2
}

public enum AppLogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}

public sealed record ConflictItem(
    string Code,
    string Source,
    string Description,
    ConflictSeverity Severity,
    bool CanAutoResolve);

public sealed record ConflictReport(
    DateTimeOffset CheckedAtUtc,
    IReadOnlyList<ConflictItem> Items)
{
    public bool HasBlockingConflicts => Items.Any(i => i.Severity == ConflictSeverity.Blocking);
    public bool HasAnyConflicts => Items.Count > 0;
    public static ConflictReport Empty(DateTimeOffset now) => new(now, Array.Empty<ConflictItem>());
}

public sealed record EndpointProbeResult(
    string Endpoint,
    bool IsReachable,
    int LatencyMs,
    int? StatusCode,
    string? Error);

public sealed record ConnectivityCheckResult(
    DateTimeOffset CheckedAtUtc,
    IReadOnlyList<EndpointProbeResult> Endpoints)
{
    public int ReachableCount => Endpoints.Count(e => e.IsReachable);
    public bool IsHealthy => Endpoints.Count > 0 && ReachableCount > 0;
    public int MedianLatencyMs
    {
        get
        {
            int[] latencies = Endpoints
                .Where(e => e.IsReachable && e.LatencyMs >= 0)
                .Select(e => e.LatencyMs)
                .OrderBy(x => x)
                .ToArray();

            if (latencies.Length == 0)
            {
                return -1;
            }

            return latencies[latencies.Length / 2];
        }
    }
}

public sealed record ProviderHealth(
    bool IsConfigured,
    bool IsRunning,
    bool IsActive,
    ServiceRuntimeState State,
    string StatusText,
    string? ActiveProfile,
    int LatencyMs = -1);

public sealed record SwitchStateSnapshot(
    OperationMode CurrentMode,
    OperationMode? TargetMode,
    SwitchPhase Phase,
    bool IsBusy,
    string StatusMessage,
    string? LastError,
    ConflictReport? LastConflictReport,
    ConnectivityCheckResult? LastConnectivity);

public sealed record SwitchResult(
    bool Succeeded,
    bool WasCancelled,
    bool RolledBack,
    OperationMode ResultingMode,
    string? ErrorMessage,
    ConflictReport? Conflicts = null,
    ConnectivityCheckResult? Connectivity = null);

public sealed record StrategyValidationResult(
    string StrategyName,
    string StrategyPath,
    bool IsValid,
    string? ParsedArguments,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> ReferencedFiles,
    string EngineExecutable = "winws.exe");

public sealed record StrategyCandidateScore(
    string StrategyName,
    bool ValidationPassed,
    bool ActivationPassed,
    int ReachableEndpoints,
    int TotalEndpoints,
    int MedianLatencyMs,
    string Summary);

public sealed record AppLogEntry(
    DateTimeOffset TimestampUtc,
    AppLogLevel Level,
    string Category,
    string Message,
    string? ExceptionText = null)
{
    public string FormattedLine =>
        $"{TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff} [{Level.ToString().ToUpperInvariant()}] [{Category}] {Message}" +
        (string.IsNullOrEmpty(ExceptionText) ? string.Empty : Environment.NewLine + ExceptionText);
}
