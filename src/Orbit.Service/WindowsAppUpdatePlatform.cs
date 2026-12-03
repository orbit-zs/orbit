using System.ComponentModel;
using System.Diagnostics;
using Orbit.Core.Updates;

namespace Orbit.Service;

internal sealed class WindowsAppUpdatePlatform : IAppUpdatePlatform
{
    public async Task<int> InstallAsync(AppUpdatePlan plan, string logPath, CancellationToken ct)
    {
        ProcessStartInfo start = new(plan.InstallerPath) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (string argument in AppUpdateCoordinator.InstallerArguments(plan, logPath)) { start.ArgumentList.Add(argument); }
        try
        {
            using Process process = Process.Start(start) ?? throw new IOException("Не удалось запустить установщик.");
            await process.WaitForExitAsync(CancellationToken.None);
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new OperationCanceledException("Подтверждение UAC отменено.", ex, ct); }
    }

    public bool IsProcessRunning(int pid)
    {
        try { using Process process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public void Relaunch(AppUpdatePlan plan)
    {
        string executable = Path.Combine(plan.InstallDirectory, "ORBIT.exe");
        if (!File.Exists(executable)) { executable = Path.Combine(plan.InstallDirectory, Orbit.Core.Branding.LegacyCompatibility.ExecutableName); }
        ProcessStartInfo start = new(executable) { UseShellExecute = false, CreateNoWindow = true };
        if (plan.ProfileDirectory is not null) { start.ArgumentList.Add("--profile"); start.ArgumentList.Add(plan.ProfileDirectory); }
        if (plan.PortableElevated) { start.ArgumentList.Add("--portable-elevated"); }
        Process.Start(start)?.Dispose();
    }
}
