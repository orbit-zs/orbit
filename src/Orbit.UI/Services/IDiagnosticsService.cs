using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Diagnostics;
using Orbit.Core.Domain;
using Orbit.Ipc;

namespace Orbit.UI.Services;

public interface IDiagnosticsService
{
    AppSettings Settings { get; }
    IAppLogger Logger { get; }
    IConflictDetector LocalConflictDetector { get; }
    IConnectivityProbe ConnectivityProbe { get; }
    ProxyEndpointInfo? PreviewEndpoint { get; }
    Task<IReadOnlyList<ServiceCatalogProbeResult>> ProbeServicesAsync(ProxyEndpointInfo? endpoint, TimeSpan timeout, CancellationToken ct);
    Task<ServiceDiagnosticsPayload?> TryGetServiceDiagnosticsAsync(CancellationToken ct);
    Task ExportDiagnosticBundleAsync(string path, CancellationToken ct);
}

public sealed class DiagnosticsService(AppController controller) : IDiagnosticsService
{
    public AppSettings Settings => controller.Settings;
    public IAppLogger Logger => controller.Logger;
    public IConflictDetector LocalConflictDetector => controller.LocalConflictDetector;
    public IConnectivityProbe ConnectivityProbe => controller.ConnectivityProbe;
    public ProxyEndpointInfo? PreviewEndpoint => controller.HybridProvider.ResolvePreviewEndpoint();
    public Task<IReadOnlyList<ServiceCatalogProbeResult>> ProbeServicesAsync(ProxyEndpointInfo? endpoint, TimeSpan timeout, CancellationToken ct) => controller.ServiceCatalogProbe.ProbeAllAsync(endpoint, timeout, ct);
    public Task<ServiceDiagnosticsPayload?> TryGetServiceDiagnosticsAsync(CancellationToken ct) => controller.TryGetServiceDiagnosticsAsync(ct);
    public Task ExportDiagnosticBundleAsync(string path, CancellationToken ct) => controller.ExportDiagnosticBundleAsync(path, ct);
}
