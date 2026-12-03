using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Orbit.Core.Branding;
using Orbit.Core.Setup;
using Orbit.Core.Strategies;
using Orbit.Core.Updates;

namespace Orbit.Providers.Windows;

public static class ManagedInstallation
{
    public static string Root { get; } = ResolveRoot();
    public static string HelperPath => Path.Combine(Root, "helper", "ORBIT.Service.exe");
    private static string[] ManagedRoots => [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ORBIT.Managed"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), LegacyCompatibility.ProductName + ".Managed")];

    private static string? ReadServiceImage()
    {
        if (!OperatingSystem.IsWindows()) { return null; }
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + LegacyCompatibility.ServiceId);
            return (key?.GetValue("ImagePath") as string)?.Trim().Trim('"');
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return null; }
    }

    private static bool IsHelperPath(string? image, string root) => image is not null &&
        new[] { "ORBIT.Service.exe", LegacyCompatibility.HelperExecutableName }.Any(name =>
            image.Equals(Path.Combine(root, "helper", name), StringComparison.OrdinalIgnoreCase));

    private static string ResolveRoot()
    {
        string? active = ReadServiceImage();
        foreach (string candidate in ManagedRoots)
        { if (IsHelperPath(active, candidate)) { return candidate; } }
        return ManagedRoots.FirstOrDefault(Directory.Exists) ?? ManagedRoots[0];
    }

    private static string InstalledHelperPath => IsHelperPath(ReadServiceImage(), Root)
        ? ReadServiceImage()! : File.Exists(HelperPath) ? HelperPath : Path.Combine(Root, "helper", LegacyCompatibility.HelperExecutableName);

    public static bool IsHelperInstalledSecurely() => OperatingSystem.IsWindows()
        && IsHelperPath(ReadServiceImage(), Root) && File.Exists(InstalledHelperPath)
        && IsTrusted(Path.GetDirectoryName(InstalledHelperPath));

    [SupportedOSPlatform("windows")]
    public static void RecordSetupError(string? error)
    {
        try
        {
            EnsureRoot();
            string path = Path.Combine(Root, "setup-last-error.txt");
            File.WriteAllText(path, error ?? string.Empty);
            ProtectFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
        }
    }

    public static string? FindZapretDirectory()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            string name = File.ReadAllText(Path.Combine(Root, "active-zapret.txt")).Trim();
            if (name != Path.GetFileName(name) || !name.StartsWith("zapret-", StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal))
            {
                return null;
            }
            string directory = Path.Combine(Root, name);
            return File.Exists(Path.Combine(directory, "service.bat")) && ZapretEngineLocator.HasEngineBinary(directory)
                ? directory : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static bool IsTrusted(string? directory)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }
        try
        {
            TrustedZapretDirectory.EnsureTrusted(directory);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    public static bool IsOfficialInstallation(string? directory)
    {
        if (directory is null || !directory.Equals(FindZapretDirectory(), StringComparison.OrdinalIgnoreCase)) { return false; }
        string origin = Path.Combine(Root, $"source-{Path.GetFileName(directory)}.txt");
        return !File.Exists(origin) || File.ReadAllText(origin).Trim() == "official";
    }

    [SupportedOSPlatform("windows")]
    public static void EnsureRoot()
    {
        if (!WindowsPrivilegeHelper.IsCurrentProcessElevated())
        {
            throw new UnauthorizedAccessException("Р”Р»СЏ СѓСЃС‚Р°РЅРѕРІРєРё С‚СЂРµР±СѓРµС‚СЃСЏ РїРѕРґС‚РІРµСЂР¶РґРµРЅРёРµ UAC.");
        }
        TrustedZapretDirectory.EnsureProtectedParent(Root);
        if (!Directory.Exists(Root))
        {
            Directory.CreateDirectory(Root);
            ProtectTree(Root);
        }
        TrustedZapretDirectory.EnsureTrusted(Root);
    }

    [SupportedOSPlatform("windows")]
    public static async Task<string> ImportZapretAsync(Stream snapshot, string expectedDigest, CancellationToken ct = default)
    {
        EnsureRoot();
        string stage = Path.Combine(Root, $"stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        ProtectTree(stage);
        try
        {
            await LocalZapretPackage.ExtractSnapshotAsync(snapshot, expectedDigest, stage, ct);
            ProtectTree(stage);
            TrustedZapretDirectory.EnsureTrusted(stage);
            return Activate(stage, "local");
        }
        finally
        {
            if (Directory.Exists(stage)) { Directory.Delete(stage, recursive: true); }
        }
    }

    [SupportedOSPlatform("windows")]
    public static async Task<string> PrepareZapretAsync(CancellationToken ct = default)
    {
        EnsureRoot();
        string? existing = FindZapretDirectory();
        if (existing is not null && IsTrusted(existing) && IsOfficialInstallation(existing))
        {
            return existing;
        }
        string stage = Path.Combine(Root, $"stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stage);
        ProtectTree(stage);
        try
        {
            ZapretPackage package;
            try
            {
                using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
                package = await new OfficialZapretDownloader(http, TimeSpan.FromSeconds(20)).DownloadAsync(stage, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                // A stale local/system proxy must not prevent a verified official download.
                // Integrity/validation failures are deliberately never retried this way.
                using HttpClient direct = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(3) };
                package = await new OfficialZapretDownloader(direct).DownloadAsync(stage, ct);
            }
            ProtectTree(stage);
            TrustedZapretDirectory.EnsureTrusted(stage);
            return Activate(package.Directory, "official");
        }
        finally
        {
            // Only our freshly-created staging directory under the protected root is removed.
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, recursive: true);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static string Activate(string preparedDirectory, string origin)
    {
        string directoryName = $"zapret-{Guid.NewGuid():N}";
        string target = Path.Combine(Root, directoryName);
        Directory.Move(preparedDirectory, target);
        ProtectTree(target);
        TrustedZapretDirectory.EnsureTrusted(target);
        string source = Path.Combine(Root, $"source-{directoryName}.txt");
        File.WriteAllText(source, origin);
        ProtectFile(source);
        string pointer = Path.Combine(Root, $"active-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(pointer, directoryName);
        ProtectFile(pointer);
        File.Move(pointer, Path.Combine(Root, "active-zapret.txt"), overwrite: true);
        return target;
    }

    [SupportedOSPlatform("windows")]
    public static void BackupInstalledHelper()
    {
        EnsureRoot();
        string previous = string.Empty;
        if (File.Exists(InstalledHelperPath) && IsTrusted(Path.GetDirectoryName(InstalledHelperPath)))
        {
            previous = $"helper-backup-{Guid.NewGuid():N}.exe";
            string target = Path.Combine(Root, previous);
            File.Copy(InstalledHelperPath, target);
            ProtectFile(target);
        }
        string pointer = Path.Combine(Root, "update-previous-helper.txt");
        File.WriteAllText(pointer, previous);
        ProtectFile(pointer);
    }

    private sealed record ApplicationBackup(string Directory, string Backup);

    [SupportedOSPlatform("windows")]
    public static bool BackupInstalledApplication(string directory)
    {
        EnsureRoot();
        string pointer = Path.Combine(Root, "update-previous-app.json");
        File.WriteAllText(pointer, "null");
        ProtectFile(pointer);
        string target = Path.GetFullPath(directory);
        // Never read user-controlled executables with administrator privileges.
        // The unelevated update worker handles backups of portable installations.
        try
        {
            foreach (string name in AppUpdateCoordinator.ApplicationFiles)
            {
                string path = Path.Combine(target, name);
                TrustedZapretDirectory.EnsureProtectedParent(path);
                if (File.Exists(path)) { TrustedZapretDirectory.EnsureTrustedFile(path); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return false; }
        string leaf = $"app-backup-{Guid.NewGuid():N}";
        string backup = Path.Combine(Root, leaf);
        Directory.CreateDirectory(backup);
        ProtectTree(backup);
        foreach (string name in AppUpdateCoordinator.ApplicationFiles)
        {
            string source = Path.Combine(target, name);
            if (File.Exists(source)) { File.Copy(source, Path.Combine(backup, name)); }
        }
        ProtectTree(backup);
        File.WriteAllText(pointer, JsonSerializer.Serialize(new ApplicationBackup(target, leaf)));
        return true;
    }

    [SupportedOSPlatform("windows")]
    public static async Task RestoreInstalledApplicationAsync(string? installationRoot = null)
    {
        EnsureRoot();
        string restoreRoot = installationRoot is null ? Root : Path.GetFullPath(installationRoot);
        if (!ManagedRoots.Contains(restoreRoot, StringComparer.OrdinalIgnoreCase)) { throw new IOException("Некорректная папка резервной копии."); }
        TrustedZapretDirectory.EnsureTrusted(restoreRoot);
        string pointer = Path.Combine(restoreRoot, "update-previous-app.json");
        if (!File.Exists(pointer)) { return; }
        ApplicationBackup? saved = JsonSerializer.Deserialize<ApplicationBackup>(File.ReadAllText(pointer));
        if (saved is null) { return; }
        if (Path.GetFileName(saved.Backup) != saved.Backup || !saved.Backup.StartsWith("app-backup-", StringComparison.Ordinal))
        { throw new IOException("РќРµРєРѕСЂСЂРµРєС‚РЅР°СЏ СЂРµР·РµСЂРІРЅР°СЏ РєРѕРїРёСЏ РїСЂРёР»РѕР¶РµРЅРёСЏ."); }
        string backup = Path.Combine(restoreRoot, saved.Backup);
        TrustedZapretDirectory.EnsureTrusted(backup);
        foreach (string name in AppUpdateCoordinator.ApplicationFiles)
        {
            string source = Path.Combine(backup, name);
            if (!File.Exists(source)) { continue; }
            string target = Path.Combine(saved.Directory, name);
            TrustedZapretDirectory.EnsureProtectedParent(target);
            if (File.Exists(target)) { TrustedZapretDirectory.EnsureTrustedFile(target); }
            for (int attempt = 0; ; attempt++)
            {
                try { File.Copy(source, target, overwrite: true); break; }
                catch (Exception ex) when (attempt < 119 && ex is IOException or UnauthorizedAccessException)
                { await Task.Delay(250); }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    public static async Task InstallHelperBinaryAsync(string source)
    {
        EnsureRoot();
        Directory.CreateDirectory(Path.GetDirectoryName(HelperPath)!);
        ProtectTree(Path.GetDirectoryName(HelperPath)!);
        if (!Path.GetFullPath(source).Equals(HelperPath, StringComparison.OrdinalIgnoreCase))
        {
            string stagedHelper = Path.Combine(Path.GetDirectoryName(HelperPath)!, $"helper-{Guid.NewGuid():N}.tmp");
            try
            {
                using (FileStream input = new(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileStream output = new(stagedHelper, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                ProtectFile(stagedHelper);
                // SCM can report Stopped while the old process or Windows Error Reporting still holds its image mapped.
                // Keep the protected staged file and allow the executable to be released.
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(stagedHelper, HelperPath, overwrite: true);
                        break;
                    }
                    catch (Exception ex) when (attempt < 159 && ex is IOException or UnauthorizedAccessException)
                    {
                        await Task.Delay(250);
                    }
                }
            }
            finally
            {
                if (File.Exists(stagedHelper)) { File.Delete(stagedHelper); }
            }
        }
        ProtectFile(HelperPath);
        TrustedZapretDirectory.EnsureTrusted(Path.GetDirectoryName(HelperPath)!);
    }

    [SupportedOSPlatform("windows")]
    private static void ProtectTree(string path)
    {
        DirectoryInfo directory = new(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("РЎСЃС‹Р»РєРё РІ СѓРїСЂР°РІР»СЏРµРјРѕР№ СѓСЃС‚Р°РЅРѕРІРєРµ РЅРµРґРѕРїСѓСЃС‚РёРјС‹.");
        }
        DirectorySecurity security = new();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        AddRules(security);
        directory.SetAccessControl(security);
        foreach (FileSystemInfo item in directory.EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("РЎСЃС‹Р»РєРё РІ СѓРїСЂР°РІР»СЏРµРјРѕР№ СѓСЃС‚Р°РЅРѕРІРєРµ РЅРµРґРѕРїСѓСЃС‚РёРјС‹.");
            }
            if (item is DirectoryInfo child)
            {
                ProtectTree(child.FullName);
            }
            else
            {
                ProtectFile(item.FullName);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AddRules(DirectorySecurity security)
    {
        foreach (WellKnownSidType sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.BuiltinUsersSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                sid == WellKnownSidType.BuiltinUsersSid ? FileSystemRights.ReadAndExecute : FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ProtectFile(string path)
    {
        FileInfo file = new(path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("РЎСЃС‹Р»РєРё РІ СѓРїСЂР°РІР»СЏРµРјРѕР№ СѓСЃС‚Р°РЅРѕРІРєРµ РЅРµРґРѕРїСѓСЃС‚РёРјС‹.");
        }
        FileSecurity security = new();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (WellKnownSidType sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.BuiltinUsersSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null),
                sid == WellKnownSidType.BuiltinUsersSid ? FileSystemRights.ReadAndExecute : FileSystemRights.FullControl, AccessControlType.Allow));
        }
        file.SetAccessControl(security);
    }
}
