using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Providers.Windows;

[SupportedOSPlatform("windows")]
internal sealed class SafeServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeServiceHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle() => WindowsServiceApi.CloseServiceHandle(handle);
}

public static class WindowsPrivilegeHelper
{
    public static bool TryLaunchElevated(string executablePath, IReadOnlyList<string> arguments)
    {
        if (!OperatingSystem.IsWindows()) { return false; }
        try
        {
            ProcessStartInfo start = new(executablePath) { UseShellExecute = true, Verb = "runas" };
            foreach (string argument in arguments) { start.ArgumentList.Add(argument); }
            Process.Start(start);
            return true;
        }
        catch (Win32Exception) { return false; }
    }

    public static bool IsCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            WindowsPrincipal principal = new(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryLaunchElevated(string executablePath, string arguments)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = executablePath,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED (User declined UAC)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsProcessElevated(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(process.Handle, 0x0008 /* TOKEN_QUERY */, out token))
            {
                // Access denied from an unprivileged caller indicates the target process runs elevated.
                return Marshal.GetLastWin32Error() == 5;
            }

            if (GetTokenInformation(token, 20 /* TokenElevation */, out uint isElevated, sizeof(uint), out _))
            {
                return isElevated != 0;
            }

            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (token != IntPtr.Zero)
            {
                _ = CloseHandle(token);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [SupportedOSPlatform("windows")]
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        out uint tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

/// <summary>
/// SafeHandle-backed Win32 Service Control Manager (advapi32.dll) wrapper.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsServiceApi
{
    private const uint ScManagerAllAccess = 0xF003F;
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceAllAccess = 0xF01FF;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint StandardDelete = 0x00010000;

    private const uint ServiceWin32OwnProcess = 0x00000010;
    private const uint ServiceAutoStart = 0x00000002;
    private const uint ServiceErrorNormal = 0x00000001;
    private const uint ServiceControlStop = 0x00000001;
    private const uint ServiceConfigDescription = 1;

    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceStopPending = 3;
    private const uint ServiceRunning = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint DwServiceType;
        public uint DwCurrentState;
        public uint DwControlsAccepted;
        public uint DwWin32ExitCode;
        public uint DwServiceSpecificExitCode;
        public uint DwCheckPoint;
        public uint DwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceDescription
    {
        public IntPtr LpDescription;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeServiceHandle OpenSCManager(string? machineName, string? databaseName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeServiceHandle OpenService(SafeServiceHandle hScManager, string serviceName, uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeServiceHandle CreateService(
        SafeServiceHandle hScManager,
        string serviceName,
        string displayName,
        uint desiredAccess,
        uint serviceType,
        uint startType,
        uint errorControl,
        string binaryPathName,
        string? loadOrderGroup,
        uint tagId,
        string? dependencies,
        string? serviceStartName,
        string? password);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StartService(SafeServiceHandle hService, int numServiceArgs, string[]? serviceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ControlService(SafeServiceHandle hService, uint control, ref ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(SafeServiceHandle hService, ref ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteService(SafeServiceHandle hService);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2(SafeServiceHandle hService, uint infoLevel, ref ServiceDescription info);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseServiceHandle(IntPtr hScObject);

    public static bool Exists(string serviceName)
    {
        using SafeServiceHandle scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm.IsInvalid)
        {
            return false;
        }

        using SafeServiceHandle svc = OpenService(scm, serviceName, ServiceQueryStatus);
        return !svc.IsInvalid;
    }

    public static ServiceRuntimeState GetRuntimeState(string serviceName)
    {
        using SafeServiceHandle scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm.IsInvalid)
        {
            return ServiceRuntimeState.NotInstalled;
        }

        using SafeServiceHandle svc = OpenService(scm, serviceName, ServiceQueryStatus);
        if (svc.IsInvalid)
        {
            return ServiceRuntimeState.NotInstalled;
        }

        ServiceStatus st = default;
        if (!QueryServiceStatus(svc, ref st))
        {
            return ServiceRuntimeState.Faulted;
        }

        return st.DwCurrentState switch
        {
            ServiceRunning => ServiceRuntimeState.Running,
            ServiceStopped => ServiceRuntimeState.Stopped,
            ServiceStartPending => ServiceRuntimeState.StartPending,
            ServiceStopPending => ServiceRuntimeState.StopPending,
            _ => ServiceRuntimeState.Stopped
        };
    }

    public static bool IsRunning(string serviceName) =>
        GetRuntimeState(serviceName) == ServiceRuntimeState.Running;

    public static void Create(string serviceName, string displayName, string binaryPathName, string? description)
    {
        using SafeServiceHandle scm = OpenSCManager(null, null, ScManagerAllAccess);
        if (scm.IsInvalid)
        {
            throw CreateWin32Exception("OpenSCManager");
        }

        using SafeServiceHandle svc = CreateService(
            scm,
            serviceName,
            displayName,
            ServiceAllAccess,
            ServiceWin32OwnProcess,
            ServiceAutoStart,
            ServiceErrorNormal,
            binaryPathName,
            null,
            0,
            null,
            null,
            null);

        if (svc.IsInvalid)
        {
            throw CreateWin32Exception($"CreateService({serviceName})");
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            IntPtr descPtr = Marshal.StringToHGlobalUni(description);
            try
            {
                ServiceDescription sd = new() { LpDescription = descPtr };
                ChangeServiceConfig2(svc, ServiceConfigDescription, ref sd);
            }
            finally
            {
                Marshal.FreeHGlobal(descPtr);
            }
        }
    }

    public static async Task StartAsync(string serviceName, int timeoutMs, CancellationToken ct)
    {
        using (SafeServiceHandle scm = OpenSCManager(null, null, ScManagerConnect))
        {
            if (scm.IsInvalid)
            {
                throw CreateWin32Exception("OpenSCManager");
            }

            using SafeServiceHandle svc = OpenService(scm, serviceName, ServiceStart | ServiceQueryStatus);
            if (svc.IsInvalid)
            {
                throw CreateWin32Exception($"OpenService({serviceName})");
            }

            if (!StartService(svc, 0, null))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 1056) // ERROR_SERVICE_ALREADY_RUNNING
                {
                    throw CreateWin32Exception($"StartService({serviceName})", err);
                }
            }
        }

        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            if (IsRunning(serviceName))
            {
                return;
            }

            await Task.Delay(200, ct);
        }

        if (!IsRunning(serviceName))
        {
            throw new TimeoutException($"Service '{serviceName}' did not reach Running state within {timeoutMs} ms.");
        }
    }

    public static async Task StopAsync(string serviceName, int timeoutMs, CancellationToken ct)
    {
        using (SafeServiceHandle scm = OpenSCManager(null, null, ScManagerConnect))
        {
            if (scm.IsInvalid)
            {
                return;
            }

            using SafeServiceHandle svc = OpenService(scm, serviceName, ServiceStop | ServiceQueryStatus);
            if (svc.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 1060) // ERROR_SERVICE_DOES_NOT_EXIST
                {
                    return;
                }

                throw CreateWin32Exception($"OpenService(STOP, {serviceName})", err);
            }

            ServiceStatus st = default;
            if (!ControlService(svc, ServiceControlStop, ref st))
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 1062 && err != 1060) // ERROR_SERVICE_NOT_ACTIVE / DOES_NOT_EXIST
                {
                    throw CreateWin32Exception($"ControlService(STOP, {serviceName})", err);
                }
            }
        }

        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            ServiceRuntimeState state = GetRuntimeState(serviceName);
            if (state is ServiceRuntimeState.Stopped or ServiceRuntimeState.NotInstalled)
            {
                return;
            }

            await Task.Delay(200, ct);
        }
    }

    public static void Delete(string serviceName)
    {
        using SafeServiceHandle scm = OpenSCManager(null, null, ScManagerConnect);
        if (scm.IsInvalid)
        {
            return;
        }

        using SafeServiceHandle svc = OpenService(scm, serviceName, StandardDelete);
        if (svc.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 1060) // ERROR_SERVICE_DOES_NOT_EXIST
            {
                return;
            }

            throw CreateWin32Exception($"OpenService(DELETE, {serviceName})", err);
        }

        if (!DeleteService(svc))
        {
            int err = Marshal.GetLastWin32Error();
            if (err != 1072 && err != 1060) // ERROR_SERVICE_MARKED_FOR_DELETE / DOES_NOT_EXIST
            {
                throw CreateWin32Exception($"DeleteService({serviceName})", err);
            }
        }
    }

    public static async Task StopAndDeleteAsync(string serviceName, int timeoutMs, CancellationToken ct)
    {
        try
        {
            await StopAsync(serviceName, timeoutMs, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Continue with delete attempt
        }

        Delete(serviceName);
    }

    private static InvalidOperationException CreateWin32Exception(string operation, int? explicitError = null)
    {
        int err = explicitError ?? Marshal.GetLastWin32Error();
        string msg = new Win32Exception(err).Message;
        return new InvalidOperationException($"{operation} failed: {msg} (Win32 error {err}). Administrator or Service privileges required.");
    }
}
