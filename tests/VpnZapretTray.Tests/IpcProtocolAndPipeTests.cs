using System.Buffers.Binary;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Ipc;
using VpnZapretTray.Providers.Windows;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class IpcProtocolAndPipeTests
{
    private sealed class NullLogger : IAppLogger
    {
        public event Action<AppLogEntry>? EntryLogged;
        public void Log(AppLogLevel level, string category, string message, Exception? exception = null) =>
            EntryLogged?.Invoke(new AppLogEntry(DateTimeOffset.UtcNow, level, category, message));
        public IReadOnlyList<AppLogEntry> GetRecentEntries() => Array.Empty<AppLogEntry>();
    }

    [Fact]
    public async Task FrameCodec_RoundTripsRequestAndResponse()
    {
        using MemoryStream ms = new();
        IpcRequest req = new(
            IpcConstants.ProtocolVersion,
            "corr-123",
            IpcCommand.EnableZapret,
            IpcFrameCodec.SerializeToElement(new EnableZapretRequestPayload(@"C:\zapret", "general.bat")));

        await IpcFrameCodec.WriteFrameAsync(ms, req);
        ms.Position = 0;

        IpcRequest? decoded = await IpcFrameCodec.ReadFrameAsync<IpcRequest>(ms);
        Assert.NotNull(decoded);
        Assert.Equal("corr-123", decoded.CorrelationId);
        Assert.Equal(IpcCommand.EnableZapret, decoded.Command);

        EnableZapretRequestPayload? payload = IpcFrameCodec.DeserializePayload<EnableZapretRequestPayload>(decoded.Payload);
        Assert.NotNull(payload);
        Assert.Equal(@"C:\zapret", payload.ZapretDir);
        Assert.Equal("general.bat", payload.StrategyFileName);
    }

    [Fact]
    public async Task FrameCodec_RejectsOversizedLengthHeader()
    {
        byte[] maliciousHeader = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(maliciousHeader, IpcConstants.MaxMessageBytes + 1);
        using MemoryStream ms = new(maliciousHeader);

        await Assert.ThrowsAsync<InvalidDataException>(() => IpcFrameCodec.ReadFrameAsync<IpcRequest>(ms));
    }

    [Fact]
    public async Task FrameCodec_RejectsTruncatedHeader()
    {
        using MemoryStream ms = new([0x01, 0x02]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => IpcFrameCodec.ReadFrameAsync<IpcRequest>(ms));
    }

    [Fact]
    public async Task NamedPipe_ClientServer_EndToEnd_PingAndValidateStrategy()
    {
        string pipeName = $"VpnZapretTray.Test.{Guid.NewGuid():N}";
        NullLogger logger = new();
        PrivilegedZapretExecutor handler = new(logger);

        await using NamedPipeIpcServer server = new(handler, logger, pipeName, maxConcurrentClients: 4, useHardenedAcl: false);
        server.Start();

        NamedPipeIpcClient client = new(pipeName, connectTimeoutMs: 3000);

        Assert.True(await client.IsAvailableAsync());
        PingResponsePayload ping = await client.PingAsync();
        Assert.Equal(Environment.ProcessId, ping.ServicePid);
        Assert.False(string.IsNullOrWhiteSpace(ping.ServiceVersion));

        // Test path traversal defense on the IPC server side
        IpcException ex = await Assert.ThrowsAsync<IpcException>(() =>
            client.ValidateStrategyAsync("/tmp", "../etc/passwd"));
        Assert.Equal("INVALID_ARGUMENT", ex.ErrorCode);
    }

    private sealed class ControlledMutationHandler : IPrivilegedCommandHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Active { get; private set; }
        public bool CleanupFinished { get; private set; }
        public bool DisableBeforeCleanup { get; private set; }
        public bool CancelEnable { get; init; }
        private int _running;
        public int MaxRunning { get; private set; }

        public async Task<IpcResponse> HandleAsync(IpcRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Command == IpcCommand.Ping)
            {
                return new IpcResponse(IpcConstants.ProtocolVersion, request.CorrelationId, true,
                    Payload: IpcFrameCodec.SerializeToElement(new PingResponsePayload("test", 0, false, DateTimeOffset.UtcNow)));
            }
            int running = Interlocked.Increment(ref _running);
            MaxRunning = Math.Max(MaxRunning, running);
            try
            {
                if (request.Command == IpcCommand.EnableZapret)
                {
                    Started.TrySetResult();
                    if (CancelEnable)
                    {
                        try
                        {
                            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            CancellationObserved.TrySetResult();
                            // Simulate non-cancellable service/driver cleanup.
                            await Release.Task;
                            Active = false;
                            CleanupFinished = true;
                            throw;
                        }
                    }
                    await Release.Task;
                    Active = true;
                    CleanupFinished = true;
                }
                else if (request.Command == IpcCommand.DisableZapret)
                {
                    DisableBeforeCleanup = !CleanupFinished;
                    Active = false;
                }
                return new IpcResponse(IpcConstants.ProtocolVersion, request.CorrelationId, true);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NamedPipe_SerializesMutationsIncludingCleanupAfterClientCancellation(bool cancel)
    {
        string pipeName = $"VpnZapretTray.Test.{Guid.NewGuid():N}";
        ControlledMutationHandler handler = new() { CancelEnable = cancel };
        await using NamedPipeIpcServer server = new(handler, new NullLogger(), pipeName, useHardenedAcl: false);
        server.Start();
        NamedPipeIpcClient client = new(pipeName, connectTimeoutMs: 3000);
        using CancellationTokenSource cts = new();
        Task enable = client.EnableZapretAsync("unused", "unused.bat", cts.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            if (cancel)
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => enable);
                await handler.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            Task disable = client.DisableZapretAsync();
            // Read-only requests must stay responsive while mutations/cleanup are blocked.
            await client.PingAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.False(disable.IsCompleted);
            handler.Release.TrySetResult();
            if (!cancel)
            {
                await enable.WaitAsync(TimeSpan.FromSeconds(5));
            }
            await disable.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(handler.CleanupFinished);
            Assert.False(handler.DisableBeforeCleanup);
            Assert.Equal(1, handler.MaxRunning);
            Assert.False(handler.Active);
        }
        finally
        {
            handler.Release.TrySetResult();
        }
    }

    [Fact]
    public async Task NamedPipe_Server_DisposeAsync_IsIdempotent()
    {
        string pipeName = $"VpnZapretTray.Test.{Guid.NewGuid():N}";
        NullLogger logger = new();
        ControlledMutationHandler handler = new();
        NamedPipeIpcServer server = new(handler, logger, pipeName, useHardenedAcl: false);
        server.Start();

        NamedPipeIpcClient client = new(pipeName, connectTimeoutMs: 2000);
        await client.PingAsync();

        await server.DisposeAsync();
        await server.DisposeAsync();
    }
}
