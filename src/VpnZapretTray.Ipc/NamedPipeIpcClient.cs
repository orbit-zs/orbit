using System.IO.Pipes;
using System.Text.Json;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Ipc;

public sealed class IpcException : Exception
{
    public string ErrorCode { get; }

    public IpcException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }
}

/// <summary>
/// Named Pipe IPC client used by the unprivileged User-Space UI to invoke
/// narrowly scoped privileged commands on VpnZapretTraySvc.
/// </summary>
public sealed class NamedPipeIpcClient : IPrivilegedClient
{
    private readonly string _pipeName;
    private readonly int _connectTimeoutMs;

    public NamedPipeIpcClient(
        string pipeName = IpcConstants.DefaultPipeName,
        int connectTimeoutMs = 2500)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _connectTimeoutMs = Math.Max(200, connectTimeoutMs);
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await SendAsync(IpcCommand.Ping, payload: null, cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> IsAvailableAsync(int timeoutMs, CancellationToken cancellationToken = default)
    {
        try
        {
            await SendAsync(IpcCommand.Ping, payload: null, cancellationToken, timeoutMs);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<PingResponsePayload> PingAsync(CancellationToken cancellationToken = default)
    {
        IpcResponse resp = await SendAsync(IpcCommand.Ping, payload: null, cancellationToken);
        return IpcFrameCodec.DeserializePayload<PingResponsePayload>(resp.Payload)
            ?? throw new IpcException("EMPTY_PAYLOAD", "Ping response missing payload.");
    }

    public async Task<ZapretStatusPayload> GetZapretStatusAsync(string? zapretDir, CancellationToken cancellationToken = default)
    {
        IpcResponse resp = await SendAsync(
            IpcCommand.GetZapretStatus,
            IpcFrameCodec.SerializeToElement(new ZapretStatusRequestPayload(zapretDir)),
            cancellationToken);

        return IpcFrameCodec.DeserializePayload<ZapretStatusPayload>(resp.Payload)
            ?? throw new IpcException("EMPTY_PAYLOAD", "Status response missing payload.");
    }

    public async Task<StrategyValidationResult> ValidateStrategyAsync(
        string zapretDir,
        string strategyFileName,
        CancellationToken cancellationToken = default)
    {
        IpcResponse resp = await SendAsync(
            IpcCommand.ValidateStrategy,
            IpcFrameCodec.SerializeToElement(new ValidateStrategyRequestPayload(zapretDir, strategyFileName)),
            cancellationToken);

        return IpcFrameCodec.DeserializePayload<StrategyValidationResult>(resp.Payload)
            ?? throw new IpcException("EMPTY_PAYLOAD", "ValidateStrategy response missing payload.");
    }

    public async Task EnableZapretAsync(
        string zapretDir,
        string strategyFileName,
        CancellationToken cancellationToken = default)
    {
        await SendAsync(
            IpcCommand.EnableZapret,
            IpcFrameCodec.SerializeToElement(new EnableZapretRequestPayload(zapretDir, strategyFileName)),
            cancellationToken);
    }

    public Task DisableZapretAsync(CancellationToken cancellationToken = default) =>
        SendAsync(IpcCommand.DisableZapret, payload: null, cancellationToken);

    public Task CleanupDriversAsync(CancellationToken cancellationToken = default) =>
        SendAsync(IpcCommand.CleanupDrivers, payload: null, cancellationToken);

    public Task EnableTcpTimestampsAsync(CancellationToken cancellationToken = default) =>
        SendAsync(IpcCommand.EnableTcpTimestamps, payload: null, cancellationToken);

    public async Task<ConflictReport> DetectConflictsAsync(
        OperationMode targetMode,
        CancellationToken cancellationToken = default)
    {
        IpcResponse resp = await SendAsync(
            IpcCommand.DetectConflicts,
            IpcFrameCodec.SerializeToElement(new DetectConflictsRequestPayload(targetMode)),
            cancellationToken);

        return IpcFrameCodec.DeserializePayload<ConflictReport>(resp.Payload)
            ?? ConflictReport.Empty(DateTimeOffset.UtcNow);
    }

    public async Task<ServiceDiagnosticsPayload> GetServiceDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        IpcResponse resp = await SendAsync(IpcCommand.GetServiceDiagnostics, payload: null, cancellationToken);
        return IpcFrameCodec.DeserializePayload<ServiceDiagnosticsPayload>(resp.Payload)
            ?? throw new IpcException("EMPTY_PAYLOAD", "ServiceDiagnostics response missing payload.");
    }

    public Task StopVpnProcessesAsync(CancellationToken cancellationToken = default) =>
        SendAsync(IpcCommand.StopVpnProcesses, payload: null, cancellationToken);

    private async Task<IpcResponse> SendAsync(
        IpcCommand command,
        JsonElement? payload,
        CancellationToken cancellationToken,
        int? connectTimeoutOverrideMs = null)
    {
        string correlationId = Guid.NewGuid().ToString("N");
        IpcRequest request = new(IpcConstants.ProtocolVersion, correlationId, command, payload);

        await using NamedPipeClientStream pipe = new(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        await pipe.ConnectAsync(connectTimeoutOverrideMs ?? _connectTimeoutMs, cancellationToken);

        await IpcFrameCodec.WriteFrameAsync(pipe, request, cancellationToken);
        IpcResponse? response = await IpcFrameCodec.ReadFrameAsync<IpcResponse>(pipe, cancellationToken);

        if (response is null)
        {
            throw new IpcException("EOF", "Service closed the IPC pipe before sending a response.");
        }

        if (!string.Equals(response.CorrelationId, correlationId, StringComparison.Ordinal))
        {
            throw new IpcException("CORRELATION_MISMATCH", "IPC response correlation ID mismatch.");
        }

        if (!response.Success)
        {
            throw new IpcException(
                response.ErrorCode ?? "COMMAND_FAILED",
                response.ErrorMessage ?? $"Service command {command} failed.");
        }

        return response;
    }
}

/// <summary>
/// Direct in-process implementation of IPrivilegedClient used in Portable Elevated fallback mode
/// when VpnZapretTraySvc is not installed and the user chose UAC elevation.
/// </summary>
public sealed class InProcessPrivilegedClient : IPrivilegedClient
{
    private readonly IPrivilegedCommandHandler _handler;

    public InProcessPrivilegedClient(IPrivilegedCommandHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handler = handler;
    }

    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    public async Task<PingResponsePayload> PingAsync(CancellationToken cancellationToken = default) =>
        IpcFrameCodec.DeserializePayload<PingResponsePayload>((await InvokeAsync(IpcCommand.Ping, null, cancellationToken)).Payload)!;

    public async Task<ZapretStatusPayload> GetZapretStatusAsync(string? zapretDir, CancellationToken cancellationToken = default) =>
        IpcFrameCodec.DeserializePayload<ZapretStatusPayload>(
            (await InvokeAsync(IpcCommand.GetZapretStatus, IpcFrameCodec.SerializeToElement(new ZapretStatusRequestPayload(zapretDir)), cancellationToken)).Payload)!;

    public async Task<StrategyValidationResult> ValidateStrategyAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default) =>
        IpcFrameCodec.DeserializePayload<StrategyValidationResult>(
            (await InvokeAsync(IpcCommand.ValidateStrategy, IpcFrameCodec.SerializeToElement(new ValidateStrategyRequestPayload(zapretDir, strategyFileName)), cancellationToken)).Payload)!;

    public Task EnableZapretAsync(string zapretDir, string strategyFileName, CancellationToken cancellationToken = default) =>
        InvokeAsync(IpcCommand.EnableZapret, IpcFrameCodec.SerializeToElement(new EnableZapretRequestPayload(zapretDir, strategyFileName)), cancellationToken);

    public Task DisableZapretAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(IpcCommand.DisableZapret, null, cancellationToken);

    public Task CleanupDriversAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(IpcCommand.CleanupDrivers, null, cancellationToken);

    public Task EnableTcpTimestampsAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(IpcCommand.EnableTcpTimestamps, null, cancellationToken);

    public async Task<ConflictReport> DetectConflictsAsync(OperationMode targetMode, CancellationToken cancellationToken = default) =>
        IpcFrameCodec.DeserializePayload<ConflictReport>(
            (await InvokeAsync(IpcCommand.DetectConflicts, IpcFrameCodec.SerializeToElement(new DetectConflictsRequestPayload(targetMode)), cancellationToken)).Payload)
        ?? ConflictReport.Empty(DateTimeOffset.UtcNow);

    public async Task<ServiceDiagnosticsPayload> GetServiceDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        IpcFrameCodec.DeserializePayload<ServiceDiagnosticsPayload>(
            (await InvokeAsync(IpcCommand.GetServiceDiagnostics, null, cancellationToken)).Payload)!;

    public Task StopVpnProcessesAsync(CancellationToken cancellationToken = default) =>
        InvokeAsync(IpcCommand.StopVpnProcesses, null, cancellationToken);

    private async Task<IpcResponse> InvokeAsync(IpcCommand command, JsonElement? payload, CancellationToken ct)
    {
        IpcRequest req = new(IpcConstants.ProtocolVersion, Guid.NewGuid().ToString("N"), command, payload);
        IpcResponse resp = await _handler.HandleAsync(req, ct);
        if (!resp.Success)
        {
            throw new IpcException(resp.ErrorCode ?? "COMMAND_FAILED", resp.ErrorMessage ?? "Privileged command failed.");
        }

        return resp;
    }
}
