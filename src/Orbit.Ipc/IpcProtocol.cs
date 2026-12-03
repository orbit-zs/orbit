using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Core.Domain;

namespace Orbit.Ipc;

public static class IpcConstants
{
    public const string DefaultPipeName = Orbit.Core.Branding.LegacyCompatibility.PipeId;
    public const int ProtocolVersion = 1;
    public const int MaxMessageBytes = 256 * 1024;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IpcCommand
{
    Ping = 0,
    GetZapretStatus = 1,
    ValidateStrategy = 2,
    EnableZapret = 3,
    DisableZapret = 4,
    CleanupDrivers = 5,
    EnableTcpTimestamps = 6,
    DetectConflicts = 7,
    GetServiceDiagnostics = 8,
    StopVpnProcesses = 9
}

public sealed record IpcRequest(
    int ProtocolVersion,
    string CorrelationId,
    IpcCommand Command,
    JsonElement? Payload = null);

public sealed record IpcResponse(
    int ProtocolVersion,
    string CorrelationId,
    bool Success,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    JsonElement? Payload = null);

public sealed record PingResponsePayload(
    string ServiceVersion,
    int ServicePid,
    bool IsElevated,
    DateTimeOffset ServerTimeUtc);

public sealed record EnableZapretRequestPayload(
    string ZapretDir,
    string StrategyFileName);

public sealed record ValidateStrategyRequestPayload(
    string ZapretDir,
    string StrategyFileName);

public sealed record ZapretStatusRequestPayload(
    string? ZapretDir);

public sealed record ZapretStatusPayload(
    bool IsInstalled,
    bool IsRunning,
    ServiceRuntimeState State,
    string? ActiveStrategy,
    string StatusText);

public sealed record DetectConflictsRequestPayload(
    OperationMode TargetMode);

public sealed record ServiceDiagnosticsPayload(
    string ServiceVersion,
    string ServiceLogPath,
    IReadOnlyList<string> RecentLogLines,
    bool WinDivertPresent,
    bool WinDivert14Present,
    bool ZapretServiceInstalled,
    bool ZapretServiceRunning);

public interface IPrivilegedCommandHandler
{
    Task<IpcResponse> HandleAsync(IpcRequest request, CancellationToken cancellationToken = default);
}

public interface IPrivilegedClient
{
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
    Task<PingResponsePayload> PingAsync(CancellationToken cancellationToken = default);
    Task<ZapretStatusPayload> GetZapretStatusAsync(string? zapretDir, CancellationToken cancellationToken = default);
    Task<StrategyValidationResult> ValidateStrategyAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default);
    Task EnableZapretAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default);
    Task DisableZapretAsync(CancellationToken cancellationToken = default);
    Task CleanupDriversAsync(CancellationToken cancellationToken = default);
    Task EnableTcpTimestampsAsync(CancellationToken cancellationToken = default);
    Task<ConflictReport> DetectConflictsAsync(OperationMode targetMode, CancellationToken cancellationToken = default);
    Task<ServiceDiagnosticsPayload> GetServiceDiagnosticsAsync(CancellationToken cancellationToken = default);
    Task StopVpnProcessesAsync(CancellationToken cancellationToken = default);
}
