using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using VpnZapretTray.Core.Abstractions;

namespace VpnZapretTray.Ipc;

/// <summary>
/// Hardened Named Pipe server hosted by the privileged Windows Service.
/// Enforces explicit Windows PipeSecurity ACLs:
///   - Allow LocalSystem: FullControl
///   - Allow BuiltinAdministrators: FullControl
///   - Allow Interactive (local desktop users only): ReadWrite
///   - Deny NetworkSid: FullControl (blocks remote SMB pipe connections)
/// </summary>
public sealed class NamedPipeIpcServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly IPrivilegedCommandHandler _handler;
    private readonly IAppLogger _logger;
    private readonly int _maxConcurrentClients;
    private readonly bool _useHardenedAcl;
    private readonly SemaphoreSlim _concurrencyGate;

    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly HashSet<Task> _clients = [];
    private readonly object _clientsLock = new();
    private CancellationTokenSource? _stopCts;
    private Task? _acceptLoopTask;
    private int _disposed;

    public NamedPipeIpcServer(
        IPrivilegedCommandHandler handler,
        IAppLogger logger,
        string pipeName = IpcConstants.DefaultPipeName,
        int maxConcurrentClients = 8,
        bool useHardenedAcl = true)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        _handler = handler;
        _logger = logger;
        _pipeName = pipeName;
        _maxConcurrentClients = Math.Max(1, maxConcurrentClients);
        _useHardenedAcl = useHardenedAcl;
        _concurrencyGate = new SemaphoreSlim(_maxConcurrentClients, _maxConcurrentClients);
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        if (_acceptLoopTask is not null)
        {
            return;
        }

        _stopCts = new CancellationTokenSource();
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_stopCts.Token));
        _logger.Info("IPC", $"Named Pipe server started on '{_pipeName}'.");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _concurrencyGate.WaitAsync(ct);

            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreateServerPipe();
                await pipe.WaitForConnectionAsync(ct);

                NamedPipeServerStream connectedPipe = pipe;
                pipe = null; // Ownership transferred to client task

                Task clientTask = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(connectedPipe, ct);
                    }
                    finally
                    {
                        await connectedPipe.DisposeAsync();
                        _concurrencyGate.Release();
                    }
                }, CancellationToken.None);
                lock (_clientsLock)
                {
                    _clients.Add(clientTask);
                }
                _ = clientTask.ContinueWith(completed =>
                {
                    lock (_clientsLock)
                    {
                        _clients.Remove(completed);
                    }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                if (pipe is not null)
                {
                    await pipe.DisposeAsync();
                }

                _concurrencyGate.Release();
                break;
            }
            catch (Exception ex)
            {
                if (pipe is not null)
                {
                    await pipe.DisposeAsync();
                }

                _concurrencyGate.Release();
                _logger.Error("IPC", $"Pipe accept error: {ex.Message}", ex);

                try
                {
                    await Task.Delay(250, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            // Each client connection carries one request. Watch EOF while it executes so
            // closing/cancelling the client also cancels the command, not just its response.
            IpcRequest? request = await IpcFrameCodec.ReadFrameAsync<IpcRequest>(pipe, ct);
            if (request is null)
            {
                return;
            }
            using CancellationTokenSource commandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using CancellationTokenSource monitorCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task monitor = MonitorDisconnectAsync(pipe, commandCts, monitorCts.Token);
            try
            {
                IpcResponse response = await ProcessSingleRequestAsync(request, commandCts.Token);
                await IpcFrameCodec.WriteFrameAsync(pipe, response, commandCts.Token);
            }
            finally
            {
                await monitorCts.CancelAsync();
                await monitor;
            }
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
        catch (Exception ex)
        {
            _logger.Warn("IPC", $"Client connection terminated with error: {ex.Message}");
        }
    }

    private static async Task MonitorDisconnectAsync(NamedPipeServerStream pipe,
        CancellationTokenSource commandCts, CancellationToken ct)
    {
        try
        {
            byte[] buffer = new byte[1];
            // EOF or extra bytes both end a single-request connection.
            await pipe.ReadExactlyAsync(buffer, ct);
            await commandCts.CancelAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Response completed or service is shutting down.
        }
        catch (IOException)
        {
            await commandCts.CancelAsync();
        }
    }

    private static bool IsMutation(IpcCommand command) => command is
        IpcCommand.EnableZapret or IpcCommand.DisableZapret or IpcCommand.CleanupDrivers or
        IpcCommand.EnableTcpTimestamps or IpcCommand.StopVpnProcesses;

    private async Task<IpcResponse> ProcessSingleRequestAsync(IpcRequest request, CancellationToken ct)
    {
        if (request.ProtocolVersion != IpcConstants.ProtocolVersion)
        {
            return new IpcResponse(
                IpcConstants.ProtocolVersion,
                request.CorrelationId,
                Success: false,
                ErrorCode: "PROTOCOL_MISMATCH",
                ErrorMessage: $"Unsupported IPC protocol version {request.ProtocolVersion}; expected {IpcConstants.ProtocolVersion}.");
        }

        try
        {
            if (!IsMutation(request.Command))
            {
                return await _handler.HandleAsync(request, ct);
            }
            await _mutationGate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                return await _handler.HandleAsync(request, ct);
            }
            finally
            {
                _mutationGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return new IpcResponse(
                IpcConstants.ProtocolVersion,
                request.CorrelationId,
                Success: false,
                ErrorCode: "CANCELLED",
                ErrorMessage: "Operation cancelled.");
        }
        catch (Exception ex)
        {
            _logger.Error("IPC", $"Command {request.Command} failed: {ex.Message}", ex);
            return new IpcResponse(
                IpcConstants.ProtocolVersion,
                request.CorrelationId,
                Success: false,
                ErrorCode: "INTERNAL_ERROR",
                ErrorMessage: ex.Message);
        }
    }

    private NamedPipeServerStream CreateServerPipe()
    {
        if (OperatingSystem.IsWindows() && _useHardenedAcl)
        {
            return CreateWindowsHardenedPipe();
        }

        return new NamedPipeServerStream(
            _pipeName,
            PipeDirection.InOut,
            _maxConcurrentClients,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);
    }

    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreateWindowsHardenedPipe()
    {
        PipeSecurity security = BuildHardenedPipeSecurity();
        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            _maxConcurrentClients,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 64 * 1024,
            outBufferSize: 64 * 1024,
            security);
    }

    [SupportedOSPlatform("windows")]
    public static PipeSecurity BuildHardenedPipeSecurity()
    {
        PipeSecurity security = new();

        // Deny remote SMB/network access explicitly
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        // Service account (LocalSystem)
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        // Administrators
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        // Interactive desktop users (non-elevated UI sessions)
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        return security;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_stopCts is not null)
        {
            await _stopCts.CancelAsync();
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Ignore timeout on shutdown
            }
        }

        Task[] clients;
        lock (_clientsLock)
        {
            clients = [.. _clients];
        }
        // A handler may still be cleaning up after cancellation. Do not dispose its gates.
        await Task.WhenAll(clients);
        _stopCts?.Dispose();
        _stopCts = null;
        _concurrencyGate.Dispose();
        _mutationGate.Dispose();
    }
}
