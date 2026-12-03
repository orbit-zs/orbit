using System.Diagnostics;
using System.Runtime.Versioning;
using Orbit.Providers.Windows;

namespace Orbit.Service;

/// <summary>
/// Self-installer / uninstaller for OrbitSvc, used by both Inno Setup and one-click UI installation.
/// Configures Windows SCM automatic failure recovery so the helper service restarts automatically if faulted.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ServiceInstaller
{
    public const string ServiceName = Orbit.Core.Branding.LegacyCompatibility.ServiceId;
    public const string DisplayName = "ORBIT Privilege Helper Service";
    public const string Description =
        "Provides least-privilege IPC bridge for Orbit UI to manage zapret DPI bypass service, WinDivert drivers, and TCP timestamps without UAC prompts.";

    public static async Task<int> InstallAndStartAsync(string? explicitExePath = null)
    {
        string exePath = explicitExePath ?? Environment.ProcessPath
            ?? throw new InvalidOperationException("Unable to determine service executable path.");

        if (!File.Exists(exePath))
        {
            throw new FileNotFoundException("Service executable not found.", exePath);
        }

        string installedHelper = ManagedInstallation.HelperPath;
        if (WindowsServiceApi.Exists(ServiceName))
        {
            await WindowsServiceApi.StopAndDeleteAsync(ServiceName, 10000, CancellationToken.None);
            await WaitForServiceProcessesToExitAsync(TimeSpan.FromSeconds(15));
        }

        await ManagedInstallation.InstallHelperBinaryAsync(exePath);
        string binPath = $"\"{installedHelper}\"";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                WindowsServiceApi.Create(ServiceName, DisplayName, binPath, Description);
                break;
            }
            catch (InvalidOperationException ex) when (attempt < 20 && ex.Message.Contains("1072", StringComparison.Ordinal))
            {
                await Task.Delay(250);
            }
        }
        ConfigureFailureRecovery();
        await WindowsServiceApi.StartAsync(ServiceName, 15000, CancellationToken.None);
        return 0;
    }

    private static async Task WaitForServiceProcessesToExitAsync(TimeSpan timeout)
    {
        Stopwatch sw = Stopwatch.StartNew();
        int currentPid = Environment.ProcessId;
        while (sw.Elapsed < timeout)
        {
            bool otherRunning = false;
            try
            {
                foreach (Process p in new[] { "ORBIT.Service", Orbit.Core.Branding.LegacyCompatibility.ProductName + ".Service" }.SelectMany(Process.GetProcessesByName))
                {
                    try
                    {
                        if (p.Id != currentPid && !p.HasExited)
                        {
                            otherRunning = true;
                        }
                    }
                    catch
                    {
                        // Ignore already-exited processes
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                return;
            }

            if (!otherRunning)
            {
                return;
            }

            await Task.Delay(200);
        }
    }

    public static async Task<int> UninstallAsync()
    {
        if (!WindowsServiceApi.Exists(ServiceName))
        {
            return 0;
        }

        await WindowsServiceApi.StopAndDeleteAsync(ServiceName, 10000, CancellationToken.None);
        return 0;
    }

    private static void ConfigureFailureRecovery()
    {
        try
        {
            string scPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe");
            ProcessStartInfo psi = new()
            {
                FileName = File.Exists(scPath) ? scPath : "sc.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("failure");
            psi.ArgumentList.Add(ServiceName);
            psi.ArgumentList.Add("reset=");
            psi.ArgumentList.Add("86400");
            psi.ArgumentList.Add("actions=");
            psi.ArgumentList.Add("restart/5000/restart/15000/restart/30000");

            using Process? proc = Process.Start(psi);
            proc?.WaitForExit(5000);
        }
        catch
        {
            // Non-fatal if recovery config could not be set
        }
    }
}
