using Orbit.Core.Diagnostics;
using Orbit.Core.Domain;
using Orbit.UI.ViewModels;
using Xunit;

namespace Orbit.UiTests;

public sealed class DiagnosticsViewModelTests
{
    [Fact]
    public void QueuedLogIsIgnoredAfterDisposeAndSubscriptionReleased()
    {
        MemoryServices services = new();
        QueuedDispatcher dispatcher = new();
        using DiagnosticsViewModel vm = new(services, new FakeHost(), dispatcher);
        Assert.Equal(1, services.Log.Subscribers);
        services.Log.Log(AppLogLevel.Info, "test", "pending");
        vm.Dispose();
        dispatcher.Drain();
        Assert.Empty(vm.LogLines);
        Assert.Equal(0, services.Log.Subscribers);
    }

    [Fact]
    public async Task LateProbeDoesNotChangeDisposedView()
    {
        MemoryServices services = new();
        TaskCompletionSource<IReadOnlyList<ServiceCatalogProbeResult>> response = new();
        services.Probe = _ => response.Task;
        using DiagnosticsViewModel vm = new(services, new FakeHost(), new ImmediateDispatcher());
        Task check = vm.ProbeServicesCommand.ExecuteAsync();
        string summary = vm.DiagnosticsSummary;
        vm.Dispose();
        response.SetResult([Result(ServiceProbeVerdict.DirectOk)]);
        await check;
        Assert.Empty(vm.ServiceProbeTiles);
        Assert.Equal(summary, vm.DiagnosticsSummary);
    }

    [Fact]
    public async Task ProbeFailureReleasesGateAndCanBeRetried()
    {
        MemoryServices services = new();
        FakeHost host = new();
        services.Probe = _ => throw new IOException("fake failure");
        using DiagnosticsViewModel vm = new(services, host, new ImmediateDispatcher());
        await vm.ProbeServicesCommand.ExecuteAsync();
        Assert.Contains("fake failure", host.LastError, StringComparison.Ordinal);
        Assert.False(vm.IsProbingServices);
        services.Probe = _ => Task.FromResult<IReadOnlyList<ServiceCatalogProbeResult>>([Result(ServiceProbeVerdict.NeedsProxy)]);
        await vm.ProbeServicesCommand.ExecuteAsync();
        Assert.Single(vm.ServiceProbeTiles);
        Assert.False(vm.IsProbingServices);
    }

    [Fact]
    public async Task DiagnosticsReportsLatencyToHost()
    {
        MemoryServices services = new();
        FakeHost host = new();
        using DiagnosticsViewModel vm = new(services, host, new ImmediateDispatcher());
        await vm.RunDiagnosticsCommand.ExecuteAsync();
        Assert.Equal(12, host.Latency);
        Assert.Single(vm.DiagnosticTiles);
        Assert.Contains("1/1", vm.DiagnosticsSummary, StringComparison.Ordinal);
    }

    private static ServiceCatalogProbeResult Result(ServiceProbeVerdict verdict) =>
        new(new("test", "Test", "https://example.test", ["example.test"]), false, 0, true, 12, verdict, "Fake result");
}
