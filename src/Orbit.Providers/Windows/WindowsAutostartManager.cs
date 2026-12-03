using System.Diagnostics;
using Microsoft.Win32;
using Orbit.Core.Abstractions;
using Orbit.Core.Branding;

namespace Orbit.Providers.Windows;

/// <summary>
/// Manages Windows logon autostart.
/// - Preferred (Service IPC mode): Standard HKCU\Software\Microsoft\Windows\CurrentVersion\Run
///   (zero UAC prompts, no Task Scheduler elevation needed!).
/// - Fallback (Portable Elevated mode): Task Scheduler task with /RL HIGHEST.
/// </summary>
public sealed class WindowsAutostartManager : IAutostartManager
{
    public const string ValueName = "ORBIT";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly IAppLogger _logger;

    public WindowsAutostartManager(IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (IsRunKeyEnabled())
        {
            return true;
        }

        return IsScheduledTaskEnabled(ValueName) || IsScheduledTaskEnabled(LegacyCompatibility.ProductName);
    }

    public void SetEnabled(bool enabled, string executablePath, bool useElevatedTask)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        if (!enabled)
        {
            RemoveRunKey();
            TryRemoveScheduledTask();
            _logger.Info("Autostart", "Autostart disabled.");
            return;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        if (useElevatedTask)
        {
            RemoveRunKey();
            CreateElevatedScheduledTask(executablePath);
            RemoveScheduledTask(LegacyCompatibility.ProductName);
            _logger.Info("Autostart", "Autostart enabled via elevated Task Scheduler (Portable mode).");
        }
        else
        {
            TryRemoveScheduledTask();
            SetRunKey(executablePath);
            _logger.Info("Autostart", "Autostart enabled via HKCU Run (User-space Service IPC mode).");
        }
    }

    private static bool IsRunKeyEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            string? val = key?.GetValue(ValueName) as string ?? key?.GetValue(LegacyCompatibility.ProductName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    private static void SetRunKey(string exePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using RegistryKey? key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (key is null)
        {
            throw new InvalidOperationException("Failed to open HKCU Run registry key.");
        }

        key.SetValue(ValueName, $"\"{exePath}\" --autostart", RegistryValueKind.String);
        key.DeleteValue(LegacyCompatibility.ProductName, throwOnMissingValue: false);
    }

    private static void RemoveRunKey()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            key?.DeleteValue(LegacyCompatibility.ProductName, throwOnMissingValue: false);
        }
        catch
        {
            // Ignore
        }
    }

    private static bool IsScheduledTaskEnabled(string taskName)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "schtasks.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/Query");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(taskName);

            using Process? p = Process.Start(psi);
            if (p is null)
            {
                return false;
            }

            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void CreateElevatedScheduledTask(string exePath)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "schtasks.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("/Create");
        psi.ArgumentList.Add("/TN");
        psi.ArgumentList.Add(ValueName);
        psi.ArgumentList.Add("/TR");
        psi.ArgumentList.Add($"\"{exePath}\" --autostart --portable-elevated");
        psi.ArgumentList.Add("/SC");
        psi.ArgumentList.Add("ONLOGON");
        psi.ArgumentList.Add("/RL");
        psi.ArgumentList.Add("HIGHEST");
        psi.ArgumentList.Add("/F");

        using Process? p = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start schtasks.exe.");

        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(10000);

        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"Не удалось создать задачу автозапуска: {stdout} {stderr}".Trim());
        }
    }

    private static void TryRemoveScheduledTask()
    {
        RemoveScheduledTask(ValueName);
        RemoveScheduledTask(LegacyCompatibility.ProductName);
    }

    private static void RemoveScheduledTask(string taskName)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "schtasks.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/Delete");
            psi.ArgumentList.Add("/TN");
            psi.ArgumentList.Add(taskName);
            psi.ArgumentList.Add("/F");

            using Process? p = Process.Start(psi);
            if (p is not null)
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(8000);
            }
        }
        catch
        {
            // Ignore
        }
    }
}
