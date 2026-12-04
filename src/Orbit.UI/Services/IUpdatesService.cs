using System.Diagnostics;
using System.Text.Json;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Updates;

namespace Orbit.UI.Services;

public interface IUpdatesService
{
    AppSettings Settings { get; }
    bool IsSetupInProgress { get; }
    IAppLogger Logger { get; }
    void Save();
    string ZapretVersion { get; }
    string HappVersion { get; }
    string V2rayNVersion { get; }
    Task<ReleaseCheckResult> CheckZapretAsync(UpdateCacheEntry? cache, CancellationToken ct);
    Task<ReleaseCheckResult> CheckHappAsync(UpdateCacheEntry? cache, CancellationToken ct);
    Task<ReleaseCheckResult> CheckV2rayNAsync(UpdateCacheEntry? cache, CancellationToken ct);
    Task<ReleaseCheckResult> CheckApplicationAsync(UpdateCacheEntry? cache, bool preview, CancellationToken ct);
    UpdateCacheEntry ToCacheEntry(ReleaseCheckResult result);
    Task<SelfUpdateStageResult> DownloadAndStageAsync(ReleaseCheckResult release, CancellationToken ct);
    Task<string?> RunInstallerAsync(SelfUpdateStageResult stage, Action onHandoff, CancellationToken ct);
    Task<AppUpdateResult?> TakeLastResultAsync(CancellationToken ct);
}

public sealed class UpdatesService(AppController controller) : IUpdatesService
{
    public AppSettings Settings => controller.Settings;
    public bool IsSetupInProgress => controller.IsSetupInProgress;
    public IAppLogger Logger => controller.Logger;
    public void Save() => controller.SaveSettings();
    public string ZapretVersion => controller.ZapretProvider.GetInstalledVersion();
    public string HappVersion => controller.HappProvider.GetInstalledVersion();
    public string V2rayNVersion => controller.V2rayNProvider.GetInstalledVersion();
    public Task<ReleaseCheckResult> CheckZapretAsync(UpdateCacheEntry? cache, CancellationToken ct) => controller.UpdateService.CheckZapretAsync(cache, ct);
    public Task<ReleaseCheckResult> CheckHappAsync(UpdateCacheEntry? cache, CancellationToken ct) => controller.UpdateService.CheckHappAsync(cache, ct);
    public Task<ReleaseCheckResult> CheckV2rayNAsync(UpdateCacheEntry? cache, CancellationToken ct) => controller.UpdateService.CheckV2rayNAsync(cache, ct);
    public Task<ReleaseCheckResult> CheckApplicationAsync(UpdateCacheEntry? cache, bool preview, CancellationToken ct) => controller.UpdateService.CheckAppSelfUpdateAsync(AppController.DefaultAppRepoOwner, AppController.DefaultAppRepoName, cache, preview, ct);
    public UpdateCacheEntry ToCacheEntry(ReleaseCheckResult result) => controller.UpdateService.ToCacheEntry(result);
    public Task<SelfUpdateStageResult> DownloadAndStageAsync(ReleaseCheckResult release, CancellationToken ct) => controller.SelfUpdater.DownloadAndStageAsync(release, Path.Combine(controller.DataDir, "updates", "downloads"), ct);

    public async Task<AppUpdateResult?> TakeLastResultAsync(CancellationToken ct)
    {
        string path = Path.Combine(controller.DataDir, "updates", "last-result.json");
        if (!File.Exists(path)) { return null; }
        AppUpdateResult? result = JsonSerializer.Deserialize<AppUpdateResult>(await File.ReadAllTextAsync(path, ct));
        File.Delete(path);
        return result;
    }

    public async Task<string?> RunInstallerAsync(SelfUpdateStageResult stage, Action onHandoff, CancellationToken ct)
    {
        controller.SaveSettings();
        string folder = Path.GetDirectoryName(stage.InstallerPath)!;
        string worker = Path.Combine(folder, "ORBIT-UpdateWorker.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ORBIT.Service.exe"), worker, overwrite: false);
        AppUpdatePlan plan = new(stage.InstallerPath!, stage.ExpectedSha256!, AppContext.BaseDirectory,
            controller.DataDir, Environment.ProcessId, !IsInstalledApplication(), Program.ProfileDirectory, Program.PortableElevated);
        string planPath = Path.Combine(folder, "update-plan.json");
        await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan, AppUpdateCoordinator.JsonOptions), ct);
        ct.ThrowIfCancellationRequested();
        ProcessStartInfo start = new(worker) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--coordinate-update"); start.ArgumentList.Add(planPath);
        onHandoff();
        using Process process = Process.Start(start) ?? throw new IOException("Не удалось запустить обновление.");
        // The separate coordinator owns installation/rollback once handoff has occurred.
        await process.WaitForExitAsync(CancellationToken.None);
        string resultPath = Path.Combine(folder, "update-result.json");
        AppUpdateResult? result = File.Exists(resultPath)
            ? JsonSerializer.Deserialize<AppUpdateResult>(await File.ReadAllTextAsync(resultPath, CancellationToken.None)) : null;
        return result?.Message;
    }

    private static bool IsInstalledApplication()
    {
        if (!OperatingSystem.IsWindows()) { return false; }
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}_is1");
        return key?.GetValue("InstallLocation") is string path &&
            Path.TrimEndingDirectorySeparator(path).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
    }
}
