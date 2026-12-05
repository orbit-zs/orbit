using System.Diagnostics;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;

namespace Orbit.UI.Services;

public interface IHybridEditorService
{
    AppSettings Settings { get; }
    void Save();
    bool IsActive { get; }
    ProxyEndpointInfo? PreviewEndpoint { get; }
    Task RefreshRulesAsync(CancellationToken ct);
    bool LaunchApplicationWithProxy(string path);
    void OpenTelegram(ProxyEndpointInfo endpoint);
}

public sealed class HybridEditorService(AppController controller) : IHybridEditorService
{
    public AppSettings Settings => controller.Settings;
    public void Save() => controller.SaveSettings();
    public bool IsActive => controller.HybridProvider.IsActive;
    public ProxyEndpointInfo? PreviewEndpoint => controller.HybridProvider.ResolvePreviewEndpoint();
    public Task RefreshRulesAsync(CancellationToken ct) => controller.HybridProvider.RefreshRulesAsync(ct);
    public bool LaunchApplicationWithProxy(string path) => controller.HybridProvider.LaunchApplicationWithProxy(path);
    public void OpenTelegram(ProxyEndpointInfo endpoint) => Process.Start(new ProcessStartInfo($"tg://socks?server={endpoint.Host}&port={endpoint.SocksPort}") { UseShellExecute = true })?.Dispose();
}
