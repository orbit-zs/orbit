using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Orbit.Core.Branding;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.UI.Services;
using Orbit.UI.Views;

namespace Orbit.UI;

internal static class Program
{
    public static bool StartHidden { get; private set; }
    public static bool PortableElevated { get; private set; }
    public static string? ProfileDirectory { get; private set; }
    private static string InstanceSuffix => ProfileDirectory is null ? "" : "." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProfileDirectory.ToUpperInvariant())))[..12];
    public static string ShowEventName => LegacyCompatibility.ShowEventId + InstanceSuffix;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--check-install")
        {
            try
            {
                PingResponsePayload ping = Task.Run(() => new NamedPipeIpcClient().PingAsync())
                    .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
                if (SemanticVersion.CompareStrings(ping.ServiceVersion, AppVersionInfo.CurrentVersion) != 0) { return 1; }
                BuildAvaloniaApp().SetupWithoutStarting();
                _ = new MainWindow();
                return 0;
            }
            catch { return 1; }
        }
        // A 2.0 updater relaunches the old file name once; immediately hand off to ORBIT.exe.
        if (string.Equals(Path.GetFileName(Environment.ProcessPath), LegacyCompatibility.ExecutableName, StringComparison.OrdinalIgnoreCase))
        {
            string canonical = Path.Combine(AppContext.BaseDirectory, "ORBIT.exe");
            if (File.Exists(canonical))
            {
                ProcessStartInfo forward = new(canonical) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string argument in args) { forward.ArgumentList.Add(argument); }
                Process.Start(forward)?.Dispose();
                return 0;
            }
        }
        StartHidden = args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        PortableElevated = args.Any(a => a.Equals("--portable-elevated", StringComparison.OrdinalIgnoreCase));
        int profileIndex = Array.FindIndex(args, a => a.Equals("--profile", StringComparison.OrdinalIgnoreCase));
        if (profileIndex >= 0)
        {
            if (profileIndex + 1 >= args.Length || string.IsNullOrWhiteSpace(args[profileIndex + 1])) { return 1; }
            ProfileDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[profileIndex + 1]));
        }
        int waitIndex = Array.FindIndex(args, a => a.Equals("--wait-for-exit", StringComparison.OrdinalIgnoreCase));
        if (PortableElevated && waitIndex >= 0 && waitIndex + 1 < args.Length &&
            int.TryParse(args[waitIndex + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int parentPid))
        {
            try
            {
                using Process parent = Process.GetProcessById(parentPid);
                if (!parent.WaitForExit(15000))
                {
                    return 1;
                }
            }
            catch (ArgumentException)
            {
                // The original instance has already exited.
            }
        }

        using Mutex singleInstance = new(initiallyOwned: true, LegacyCompatibility.InstanceId + InstanceSuffix, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using EventWaitHandle showEv = EventWaitHandle.OpenExisting(ShowEventName);
                    showEv.Set();
                }
            }
            catch
            {
                // Ignore if primary instance is shutting down
            }

            return 0;
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporarily unreadable profile must not be replaced with defaults.
            if (OperatingSystem.IsWindows())
            {
                _ = MessageBoxW(IntPtr.Zero, "Не удалось прочитать или сохранить файлы ORBIT. " +
                    "Закройте программы, блокирующие папку профиля, и запустите ORBIT снова.\n\n" + ex.Message,
                    "ORBIT: ошибка доступа к файлам", 0x10);
            }
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseWin32()
            .UseSkia()
            .WithInterFont()
            .LogToTrace();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint flags);
}
