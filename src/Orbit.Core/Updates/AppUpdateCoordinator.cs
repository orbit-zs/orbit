using System.Text.Json;

namespace Orbit.Core.Updates;

public sealed record AppUpdatePlan(string InstallerPath, string ExpectedSha256, string InstallDirectory,
    string DataDirectory, int OriginalProcessId, bool Portable, string? ProfileDirectory = null, bool PortableElevated = false);
public sealed record AppUpdateResult(bool Succeeded, bool Cancelled, string Message, string? BackupDirectory);

public interface IAppUpdatePlatform
{
    Task<int> InstallAsync(AppUpdatePlan plan, string logPath, CancellationToken ct);
    bool IsProcessRunning(int pid);
    void Relaunch(AppUpdatePlan plan);
}

/// <summary>Runs outside the UI so the installer can replace it. User files are never installation payloads.</summary>
public static class AppUpdateCoordinator
{
    public static readonly string[] ApplicationFiles = ["ORBIT.exe", "ORBIT.Service.exe", Branding.LegacyCompatibility.ExecutableName, Branding.LegacyCompatibility.HelperExecutableName];
    public static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static IReadOnlyList<string> InstallerArguments(AppUpdatePlan plan, string logPath) =>
    ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/ORBITUPDATE=1",
        plan.Portable ? "/PORTABLEUPDATE=1" : "/PORTABLEUPDATE=0", "/NOICONS", "/TASKS=",
        "/DIR=" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.InstallDirectory)), "/LOG=" + logPath];

    public static async Task<AppUpdateResult> RunAsync(AppUpdatePlan plan, IAppUpdatePlatform platform, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string? backup = null;
        AppUpdateResult result;
        try
        {
            string target = Path.GetFullPath(plan.InstallDirectory);
            if (Path.GetPathRoot(target) == target || !(File.Exists(Path.Combine(target, ApplicationFiles[0])) || File.Exists(Path.Combine(target, Branding.LegacyCompatibility.ExecutableName))))
            { throw new IOException("Не найдена папка установленного ORBIT."); }
            string actual = await SelfUpdater.ComputeFileSha256HexAsync(plan.InstallerPath, ct);
            if (!SelfUpdater.VerifySha256Hex(plan.ExpectedSha256, actual)) { throw new IOException("Установщик изменился после загрузки. Обновление отменено."); }
            backup = Path.Combine(plan.DataDirectory, "updates", "backups", $"backup-{Guid.NewGuid():N}");
            Directory.CreateDirectory(backup);
            foreach (string name in ApplicationFiles)
            {
                string source = Path.Combine(target, name);
                if (File.Exists(source)) { File.Copy(source, Path.Combine(backup, name)); }
            }
            foreach (string name in new[] { "settings.json", "settings.ini" })
            {
                string source = Path.Combine(plan.DataDirectory, name);
                if (File.Exists(source)) { File.Copy(source, Path.Combine(backup, name)); }
            }
            await File.WriteAllTextAsync(Path.Combine(backup, "update-plan.json"), JsonSerializer.Serialize(plan, JsonOptions), ct);
            int code = await platform.InstallAsync(plan, Path.Combine(Path.GetDirectoryName(plan.InstallerPath)!, "setup.log"), ct);
            if (code == 0) { result = new(true, false, "ORBIT обновлён. Настройки и выбранная сборка Zapret сохранены.", backup); }
            else
            {
                bool previousFilesPresent = true;
                foreach (string name in ApplicationFiles)
                {
                    string saved = Path.Combine(backup, name);
                    string installed = Path.Combine(target, name);
                    if (!File.Exists(saved)) { continue; }
                    bool matches = File.Exists(installed) && SelfUpdater.VerifySha256Hex(
                        await SelfUpdater.ComputeFileSha256HexAsync(saved, CancellationToken.None), await SelfUpdater.ComputeFileSha256HexAsync(installed, CancellationToken.None));
                    if (!matches)
                    {
                        try { await RestoreFileAsync(saved, installed); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { previousFilesPresent = false; }
                    }
                }
                string state = previousFilesPresent ? "Предыдущие файлы программы сохранены или восстановлены." : "Проверьте установку; резервная копия: " + backup;
                result = new(false, false, $"Обновление не завершено (код {code}). {state} Настройки сохранены. Журнал: {Path.Combine(Path.GetDirectoryName(plan.InstallerPath)!, "setup.log")}", backup);
            }
        }
        catch (OperationCanceledException) { result = new(false, true, "Обновление отменено. Текущая версия и настройки сохранены.", backup); }
        catch (Exception ex) { result = new(false, false, "Не удалось обновить ORBIT: " + ex.Message, backup); }
        string resultPath = Path.Combine(Path.GetDirectoryName(plan.InstallerPath)!, "update-result.json");
        try
        {
            string json = JsonSerializer.Serialize(result, JsonOptions);
            await File.WriteAllTextAsync(resultPath, json, CancellationToken.None);
            string results = Path.Combine(plan.DataDirectory, "updates");
            Directory.CreateDirectory(results);
            await File.WriteAllTextAsync(Path.Combine(results, "last-result.json"), json, CancellationToken.None);
        }
        finally
        {
            if (!platform.IsProcessRunning(plan.OriginalProcessId)) { platform.Relaunch(plan); }
        }
        return result;
    }

    private static async Task RestoreFileAsync(string source, string destination)
    {
        string temporary = destination + ".restore-" + Guid.NewGuid().ToString("N");
        try
        {
            // This worker runs as the original user, including for a portable folder.
            File.Copy(source, temporary);
            for (int attempt = 0; ; attempt++)
            {
                try { File.Move(temporary, destination, overwrite: true); return; }
                catch (Exception ex) when (attempt < 19 && ex is IOException or UnauthorizedAccessException)
                { await Task.Delay(250); }
            }
        }
        finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
    }
}
