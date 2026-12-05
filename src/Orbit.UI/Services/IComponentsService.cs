using System.Diagnostics;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Core.StateMachine;
using Orbit.Core.Strategies;

namespace Orbit.UI.Services;

public interface IComponentsService
{
    AppSettings Settings { get; }
    ExecutionMode ExecutionMode { get; }
    bool IsSetupInProgress { get; }
    IDpiBypassProvider ZapretProvider { get; }
    void Save();
    bool IsConfigured(VpnClientKind kind);
    string GetInstalledVersion(VpnClientKind? kind);
    Task OpenClientAsync(VpnClientKind kind);
    Task<StrategyAutoSelectResult> AutoSelectAsync(ModeSwitchOptions options, IProgress<StrategyAutoSelectProgress> progress, CancellationToken ct);
    bool TryInstallHelperServiceElevated();
    bool TryRelaunchPortableElevated();
    Task<ExecutionMode> DetectPrivilegeModeAsync(CancellationToken ct);
    void OpenServiceBat();
}

public sealed class ComponentsService(AppController controller) : IComponentsService
{
    public AppSettings Settings => controller.Settings;
    public ExecutionMode ExecutionMode => controller.ExecutionMode;
    public bool IsSetupInProgress => controller.IsSetupInProgress;
    public IDpiBypassProvider ZapretProvider => controller.ZapretProvider;
    public void Save() => controller.SaveSettings();
    private IVpnProvider Provider(VpnClientKind kind) => kind switch
    {
        VpnClientKind.Happ => controller.HappProvider,
        VpnClientKind.V2rayN => controller.V2rayNProvider,
        VpnClientKind.AmneziaVpn => controller.AmneziaProvider,
        VpnClientKind.Warp => controller.WarpProvider,
        VpnClientKind.Nekoray => controller.NekorayProvider,
        VpnClientKind.Hysteria => controller.HysteriaProvider,
        _ => controller.VpnProvider
    };
    public bool IsConfigured(VpnClientKind kind) => Provider(kind).IsConfigured();
    public Task OpenClientAsync(VpnClientKind kind) => Provider(kind).OpenUiAsync();
    public string GetInstalledVersion(VpnClientKind? kind) => kind switch
    {
        null => controller.ZapretProvider.GetInstalledVersion(),
        VpnClientKind.Happ => controller.HappProvider.GetInstalledVersion(),
        VpnClientKind.V2rayN => controller.V2rayNProvider.GetInstalledVersion(),
        VpnClientKind.AmneziaVpn => controller.AmneziaProvider.GetInstalledVersion(),
        VpnClientKind.Warp => controller.WarpProvider.GetInstalledVersion(),
        VpnClientKind.Nekoray => controller.NekorayProvider.GetInstalledVersion(),
        VpnClientKind.Hysteria => controller.HysteriaProvider.GetInstalledVersion(),
        _ => string.Empty
    };
    public Task<StrategyAutoSelectResult> AutoSelectAsync(ModeSwitchOptions options, IProgress<StrategyAutoSelectProgress> progress, CancellationToken ct) => controller.StateMachine.AutoSelectStrategyAsync(controller.AutoSelector, options, progress: progress, cancellationToken: ct);
    public bool TryInstallHelperServiceElevated() => controller.TryInstallHelperServiceElevated();
    public bool TryRelaunchPortableElevated() => controller.TryRelaunchPortableElevated();
    public Task<ExecutionMode> DetectPrivilegeModeAsync(CancellationToken ct) => controller.DetectPrivilegeModeAsync(ct);
    public void OpenServiceBat()
    {
        string? path = controller.ZapretProvider.ServiceBatPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { throw new FileNotFoundException("Файл service.bat не найден."); }
        Process.Start(new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty, UseShellExecute = true })?.Dispose();
    }
}
