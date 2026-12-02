using System.Diagnostics;
using Microsoft.Win32;
using VpnZapretTray.Core.Strategies;
using VpnZapretTray.Core.Versioning;

namespace VpnZapretTray.Providers.Windows;

public static class WindowsAutoDetector
{
    public static string DetectZapretDir(string? appBaseDir = null)
    {
        List<string> roots = [];

        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAddDir(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        TryAddDir(roots, appBaseDir ?? AppContext.BaseDirectory);
        TryAddDir(roots, @"C:\zapret");
        if (OperatingSystem.IsWindows())
        {
            string? managed = ManagedInstallation.FindZapretDirectory();
            if (managed is not null)
            {
                return managed;
            }
            TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        }

        return DetectZapretDirInRoots(roots);
    }

    public static string DetectZapretDirInRoots(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        List<string> candidates = [];

        foreach (string root in roots)
        {
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                if (IsZapretDir(root))
                {
                    candidates.Add(root);
                }

                foreach (string sub in Directory.GetDirectories(root))
                {
                    string subName = Path.GetFileName(sub);
                    bool subLooksZapret = subName.Contains("zapret", StringComparison.OrdinalIgnoreCase);

                    if (subLooksZapret && IsZapretDir(sub))
                    {
                        candidates.Add(sub);
                    }

                    // Scan 2nd level (e.g. Downloads\zapret-discord-youtube-1.10.3\zapret-discord-youtube-1.10.3)
                    try
                    {
                        foreach (string grandchild in Directory.GetDirectories(sub))
                        {
                            string grandName = Path.GetFileName(grandchild);
                            if ((subLooksZapret || grandName.Contains("zapret", StringComparison.OrdinalIgnoreCase)) &&
                                IsZapretDir(grandchild))
                            {
                                candidates.Add(grandchild);
                            }
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible nested directories
                    }
                }
            }
            catch
            {
                // Ignore inaccessible paths
            }
        }

        string? best = null;
        string? bestVersionHint = null;
        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string versionHint = ReadZapretVersionHint(candidate);
            if (best is null || SemanticVersion.CompareStrings(versionHint, bestVersionHint) > 0)
            {
                best = candidate;
                bestVersionHint = versionHint;
            }
        }

        return best ?? string.Empty;
    }

    private static string ReadZapretVersionHint(string zapretDir)
    {
        try
        {
            string versionFile = Path.Combine(zapretDir, ".service", "version.txt");
            if (File.Exists(versionFile))
            {
                string raw = File.ReadAllText(versionFile).Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    return raw;
                }
            }
        }
        catch
        {
            // Fallback to directory name
        }

        return zapretDir;
    }

    public static string DetectV2rayNExe(string? appBaseDir = null)
    {
        try
        {
            foreach (Process p in Process.GetProcessesByName("v2rayN"))
            {
                try
                {
                    string? procPath = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(procPath) && File.Exists(procPath))
                    {
                        return procPath;
                    }
                }
                catch
                {
                    // Access denied when v2rayN runs elevated
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration failure
        }

        List<string> roots = [];
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAddDir(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        TryAddDir(roots, appBaseDir ?? AppContext.BaseDirectory);

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        TryAddDir(roots, localAppData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            TryAddDir(roots, Path.Combine(localAppData, "Programs"));
        }

        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        TryAddDir(roots, @"C:\v2rayN");
        TryAddDir(roots, @"C:\Tools");

        return DetectV2rayNExeInRoots(roots);
    }

    public static string DetectV2rayNExeInRoots(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        List<string> candidates = [];

        foreach (string root in roots)
        {
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                string direct = Path.Combine(root, "v2rayN.exe");
                if (File.Exists(direct))
                {
                    candidates.Add(direct);
                }

                foreach (string sub in Directory.GetDirectories(root))
                {
                    string subExe = Path.Combine(sub, "v2rayN.exe");
                    if (File.Exists(subExe))
                    {
                        candidates.Add(subExe);
                    }

                    string subName = Path.GetFileName(sub);
                    bool subLooksV2ray = subName.Contains("v2ray", StringComparison.OrdinalIgnoreCase);

                    try
                    {
                        foreach (string grandchild in Directory.GetDirectories(sub))
                        {
                            string grandName = Path.GetFileName(grandchild);
                            if (subLooksV2ray || grandName.Contains("v2ray", StringComparison.OrdinalIgnoreCase))
                            {
                                string nestedExe = Path.Combine(grandchild, "v2rayN.exe");
                                if (File.Exists(nestedExe))
                                {
                                    candidates.Add(nestedExe);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible nested directories
                    }
                }
            }
            catch
            {
                // Ignore inaccessible paths
            }
        }

        string? best = null;
        string? bestVersionHint = null;
        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string versionHint = ReadExecutableVersionHint(candidate);
            if (best is null || SemanticVersion.CompareStrings(versionHint, bestVersionHint) > 0)
            {
                best = candidate;
                bestVersionHint = versionHint;
            }
        }

        return best ?? string.Empty;
    }

    private static string ReadExecutableVersionHint(string exePath)
    {
        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
            string? ver = string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.FileVersion : fvi.ProductVersion;
            string normalized = SemanticVersion.Normalize(ver);
            if (!string.IsNullOrEmpty(normalized))
            {
                return normalized;
            }
        }
        catch
        {
            // Fallback to file path
        }

        return exePath;
    }

    public static string DetectAmneziaVpnExe(string? appBaseDir = null)
    {
        List<string> explicitPaths =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AmneziaVPN", "AmneziaVPN.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "AmneziaVPN", "AmneziaVPN.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "AmneziaVPN", "AmneziaVPN.exe")
        ];
        return DetectClientExecutable(["AmneziaVPN"], ["AmneziaVPN.exe"], explicitPaths, ["amnezia"], appBaseDir);
    }

    public static string DetectWarpExe(string? appBaseDir = null)
    {
        List<string> explicitPaths =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cloudflare", "Cloudflare WARP", "Cloudflare WARP.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Cloudflare", "Cloudflare WARP", "Cloudflare WARP.exe")
        ];
        return DetectClientExecutable(["Cloudflare WARP"], ["Cloudflare WARP.exe", "warp-cli.exe"], explicitPaths, ["cloudflare", "warp"], appBaseDir);
    }

    public static string DetectNekorayExe(string? appBaseDir = null)
    {
        List<string> explicitPaths =
        [
            @"C:\nekobox\nekobox.exe",
            @"C:\nekoray\nekoray.exe"
        ];
        return DetectClientExecutable(["nekobox", "nekoray"], ["nekobox.exe", "nekoray.exe"], explicitPaths, ["neko"], appBaseDir);
    }

    public static string DetectHysteriaExe(string? appBaseDir = null)
    {
        List<string> explicitPaths =
        [
            @"C:\hysteria\hysteria.exe",
            @"C:\hysteria\hysteria-windows-amd64.exe"
        ];
        return DetectClientExecutable(["hysteria", "hysteria-windows-amd64"], ["hysteria.exe", "hysteria-windows-amd64.exe"], explicitPaths, ["hysteria"], appBaseDir);
    }

    public static string DetectProxiFyreExe(string? appBaseDir = null)
    {
        return DetectClientExecutable(["ProxiFyre"], ["ProxiFyre.exe"], [], ["proxifyre"], appBaseDir);
    }

    public static string DetectTelegramWsProxyExe(string? appBaseDir = null)
    {
        return DetectClientExecutable(["tg-ws-proxy", "tg-ws-proxy-rs"], ["tg-ws-proxy-rs.exe", "tg-ws-proxy.exe"], [], ["tg-ws-proxy"], appBaseDir);
    }

    public static string DetectClientExecutable(
        IReadOnlyList<string> processNames,
        IReadOnlyList<string> exeFileNames,
        IReadOnlyList<string> explicitPaths,
        IReadOnlyList<string> folderHints,
        string? appBaseDir = null)
    {
        foreach (string procName in processNames)
        {
            string? running = TryFindRunningProcessPath(procName);
            if (!string.IsNullOrWhiteSpace(running))
            {
                return running;
            }
        }

        foreach (string guess in explicitPaths)
        {
            if (!string.IsNullOrWhiteSpace(guess) && File.Exists(guess))
            {
                return guess;
            }
        }

        List<string> roots = BuildStandardSearchRoots(appBaseDir);
        List<string> candidates = [];

        foreach (string root in roots)
        {
            try
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                AddMatchingExecutables(root, exeFileNames, candidates);

                foreach (string sub in Directory.GetDirectories(root))
                {
                    AddMatchingExecutables(sub, exeFileNames, candidates);
                    string subName = Path.GetFileName(sub);
                    bool subMatches = folderHints.Any(h => subName.Contains(h, StringComparison.OrdinalIgnoreCase));
                    if (!subMatches)
                    {
                        continue;
                    }

                    try
                    {
                        foreach (string grandchild in Directory.GetDirectories(sub))
                        {
                            AddMatchingExecutables(grandchild, exeFileNames, candidates);
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible nested directories
                    }
                }
            }
            catch
            {
                // Ignore inaccessible paths
            }
        }

        string? best = null;
        string? bestVersionHint = null;
        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string versionHint = ReadExecutableVersionHint(candidate);
            if (best is null || SemanticVersion.CompareStrings(versionHint, bestVersionHint) > 0)
            {
                best = candidate;
                bestVersionHint = versionHint;
            }
        }

        return best ?? string.Empty;
    }

    private static List<string> BuildStandardSearchRoots(string? appBaseDir)
    {
        List<string> roots = [];
        TryAddDir(roots, appBaseDir ?? AppContext.BaseDirectory);
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        TryAddDir(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        TryAddDir(roots, localAppData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            TryAddDir(roots, Path.Combine(localAppData, "Programs"));
        }

        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        TryAddDir(roots, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        TryAddDir(roots, @"C:\Tools");
        return roots;
    }

    private static void AddMatchingExecutables(string directory, IReadOnlyList<string> exeFileNames, List<string> candidates)
    {
        foreach (string exeName in exeFileNames)
        {
            string path = Path.Combine(directory, exeName);
            if (File.Exists(path))
            {
                candidates.Add(path);
            }
        }
    }

    private static string? TryFindRunningProcessPath(string processName)
    {
        try
        {
            foreach (Process p in Process.GetProcessesByName(processName))
            {
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        return path;
                    }
                }
                catch
                {
                    // Ignore protected processes
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration failure
        }

        return null;
    }

    public static string DetectHappExe()
    {
        if (OperatingSystem.IsWindows())
        {
            string? fromReg = FindHappInUninstallRegistry();
            if (!string.IsNullOrWhiteSpace(fromReg) && File.Exists(fromReg))
            {
                return fromReg;
            }
        }

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] guesses =
        [
            Path.Combine(pf, "FlyFrogLLC", "Happ", "Happ.exe"),
            Path.Combine(pf, "Happ", "Happ.exe"),
            Path.Combine(pf86, "FlyFrogLLC", "Happ", "Happ.exe"),
            Path.Combine(localAppData, "Programs", "Happ", "Happ.exe")
        ];

        foreach (string guess in guesses)
        {
            if (!string.IsNullOrWhiteSpace(guess) && File.Exists(guess))
            {
                return guess;
            }
        }

        try
        {
            foreach (Process p in Process.GetProcessesByName("Happ"))
            {
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        return path;
                    }
                }
                catch
                {
                    // Ignore protected processes
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore
        }

        return string.Empty;
    }

    private static bool IsZapretDir(string dir) =>
        File.Exists(Path.Combine(dir, "service.bat")) &&
        ZapretEngineLocator.HasEngineBinary(dir);

    private static void TryAddDir(List<string> list, string? dir)
    {
        if (!string.IsNullOrWhiteSpace(dir) && !list.Contains(dir, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(dir);
        }
    }

    private static string? FindHappInUninstallRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        string[] subKeys =
        [
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        ];

        RegistryKey[] roots = [Registry.LocalMachine, Registry.CurrentUser];

        foreach (RegistryKey hive in roots)
        {
            foreach (string keyPath in subKeys)
            {
                try
                {
                    using RegistryKey? uninstall = hive.OpenSubKey(keyPath);
                    if (uninstall is null)
                    {
                        continue;
                    }

                    foreach (string sub in uninstall.GetSubKeyNames())
                    {
                        using RegistryKey? entry = uninstall.OpenSubKey(sub);
                        if (entry is null)
                        {
                            continue;
                        }

                        string? displayName = entry.GetValue("DisplayName") as string;
                        if (displayName is null || !displayName.StartsWith("Happ", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string? loc = entry.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(loc))
                        {
                            string exe = Path.Combine(loc.Trim('"'), "Happ.exe");
                            if (File.Exists(exe))
                            {
                                return exe;
                            }
                        }

                        string? icon = entry.GetValue("DisplayIcon") as string;
                        if (!string.IsNullOrWhiteSpace(icon))
                        {
                            icon = icon.Trim('"');
                            int comma = icon.LastIndexOf(',');
                            if (comma > 0)
                            {
                                icon = icon[..comma];
                            }

                            if (File.Exists(icon))
                            {
                                return icon;
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore registry read error
                }
            }
        }

        return null;
    }
}
