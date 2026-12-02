using Microsoft.Extensions.Hosting;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Ipc;

namespace VpnZapretTray.Service;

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
        _logger.Info("Service", "VpnZapretTraySvc starting Named Pipe IPC host...");
        _server.Start();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal Windows Service stop
        }

        _logger.Info("Service", "VpnZapretTraySvc shutting down IPC server...");
        await _server.DisposeAsync();
    }
}
