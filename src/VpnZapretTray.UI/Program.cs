using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using VpnZapretTray.Core.Versioning;
using VpnZapretTray.Ipc;
using VpnZapretTray.UI.Services;
using VpnZapretTray.UI.Views;

namespace VpnZapretTray.UI;

internal static class Program
{
    public static bool StartHidden { get; private set; }
    public static bool PortableElevated { get; private set; }
    public static string? ProfileDirectory { get; private set; }
    private static string InstanceSuffix => ProfileDirectory is null ? "" : "." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ProfileDirectory.ToUpperInvariant())))[..12];
    public static string ShowEventName => "Local\\VpnZapretTray.Show.v2" + InstanceSuffix;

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

        using Mutex singleInstance = new(initiallyOwned: true, "Local\\VpnZapretTray.SingleInstance.v2" + InstanceSuffix, out bool createdNew);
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

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
