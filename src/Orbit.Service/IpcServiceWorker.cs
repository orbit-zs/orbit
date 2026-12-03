using Microsoft.Extensions.Hosting;
using Orbit.Core.Abstractions;
using Orbit.Ipc;

namespace Orbit.Service;

public sealed class IpcServiceWorker : BackgroundService
{
    private readonly NamedPipeIpcServer _server;
    private readonly IAppLogger _logger;

    public IpcServiceWorker(NamedPipeIpcServer server, IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(logger);
        _server = server;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.Info("Service", "OrbitSvc starting Named Pipe IPC host...");
        _server.Start();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal Windows Service stop
        }

        _logger.Info("Service", "OrbitSvc shutting down IPC server...");
        await _server.DisposeAsync();
    }
}
