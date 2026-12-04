using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Providers.Windows;

namespace Orbit.UI.Services;

public sealed record DetectedComponentPaths(string Zapret, string Happ, string V2rayN, string Amnezia, string Warp, string Nekoray, string Hysteria, string ProxiFyre, string TelegramWsProxy);

public interface ISettingsService
{
    AppSettings Settings { get; }
    IAutostartManager AutostartManager { get; }
    ExecutionMode ExecutionMode { get; }
    void Save();
    Task<DetectedComponentPaths> DiscoverPathsAsync(CancellationToken ct);
}

public sealed class SettingsService(AppController controller) : ISettingsService
{
    public AppSettings Settings => controller.Settings;
    public IAutostartManager AutostartManager => controller.AutostartManager;
    public ExecutionMode ExecutionMode => controller.ExecutionMode;
    public void Save() => controller.SaveSettings();
    public Task<DetectedComponentPaths> DiscoverPathsAsync(CancellationToken ct) => Task.Run(() => new DetectedComponentPaths(
        WindowsAutoDetector.DetectZapretDir(AppContext.BaseDirectory), WindowsAutoDetector.DetectHappExe(),
        WindowsAutoDetector.DetectV2rayNExe(AppContext.BaseDirectory), WindowsAutoDetector.DetectAmneziaVpnExe(AppContext.BaseDirectory),
        WindowsAutoDetector.DetectWarpExe(AppContext.BaseDirectory), WindowsAutoDetector.DetectNekorayExe(AppContext.BaseDirectory),
        WindowsAutoDetector.DetectHysteriaExe(AppContext.BaseDirectory), WindowsAutoDetector.DetectProxiFyreExe(AppContext.BaseDirectory),
        WindowsAutoDetector.DetectTelegramWsProxyExe(AppContext.BaseDirectory)), ct);
}
