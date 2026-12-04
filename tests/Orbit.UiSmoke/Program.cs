using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using Orbit.Core.Abstractions;
using Orbit.Core.Domain;
using Orbit.UI;
using Orbit.UI.Services;
using Orbit.UI.Views;

namespace Orbit.UiSmoke;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--motion")
        {
            MotionSmoke.Run(args[1]);
            return;
        }
        if (args.Length == 1 && args[0] == "--proxy-cleanup")
        {
            ProxyCleanupSmoke.RunAsync().GetAwaiter().GetResult();
            return;
        }
        if (args.Length == 2 && args[0] == "--visual")
        {
            VisualSmoke.Run(args[1]);
            return;
        }
        if (args.Length == 3 && args[0] == "--desktop")
        {
            DesktopSmoke.RunAsync(args[1], args[2]).GetAwaiter().GetResult();
            return;
        }
        AppBuilder.Configure<App>().UseWin32().UseSkia().WithInterFont().SetupWithoutStarting();
        foreach (OperationMode mode in Enum.GetValues<OperationMode>())
        {
            foreach (int size in new[] { 16, 24, 32, 48 })
            {
                foreach ((bool busy, bool error) in new[] { (false, false), (true, false), (false, true) })
                {
                    IntPtr icon = TrayIconRenderer.CreateWin32Icon(mode, busy, error, size);
                    Require(icon != IntPtr.Zero, "Tray icon rendering failed.");
                    try { VerifyIconPixels(icon, size); }
                    finally { _ = DestroyIcon(icon); }
                }
            }
        }
        Console.WriteLine("PASS: native tray pixels are visible for four modes, busy/error states and four DPI sizes.");

        SmokeLogger logger = new();
        using (Win32TrayIconService tray = new(logger))
        {
            Task.Run(() => tray.UpdateState(OperationMode.Hybrid, false, false, "ORBIT: ГИБРИД")).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Require(!logger.Messages.Any(message => message.Contains("нарисовать", StringComparison.Ordinal)
                || message.Contains("создать системный", StringComparison.Ordinal)), "Tray rendered outside the UI thread or could not start.");
        }
        Console.WriteLine("PASS: tray creates icons on the UI thread, accepts background updates, and shuts down.");

        MainWindow panel = new();
        OrbitalSphereWindow sphere = new();
        Require(panel.Content is not null && sphere.Content is not null, "UI resources did not load.");
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
        {
            PixelRect screen = new(-1920, -200, 1920, 1080);
            PixelPoint position = OrbitalSphereWindow.CalculateDefaultPosition(screen, 184, 208, scale);
            Require(screen.Contains(position) && position.X + 184 * scale <= screen.Right
                && position.Y + 208 * scale <= screen.Bottom, "Sphere is outside the working area.");
        }
        panel.AllowRealClose(); panel.Close();
        sphere.AllowRealClose(); sphere.Close();
        Console.WriteLine("PASS: panel/sphere resources and placement on scaled secondary monitors.");
    }

    private static void VerifyIconPixels(IntPtr icon, int size)
    {
        Require(GetIconInfo(icon, out IconInfo info), "Cannot read native icon.");
        try
        {
            BitmapInfo bitmap = new() { Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32 };
            byte[] pixels = new byte[size * size * 4];
            IntPtr dc = GetDC(IntPtr.Zero);
            try { Require(GetDIBits(dc, info.Color, 0, (uint)size, pixels, ref bitmap, 0) == size, "Cannot read native pixels."); }
            finally { _ = ReleaseDC(IntPtr.Zero, dc); }
            int visible = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] > 64 && (pixels[i] > 16 || pixels[i + 1] > 16 || pixels[i + 2] > 16)) { visible++; }
            }
            Require(visible > size * size / 8, "Native icon is transparent or empty.");
        }
        finally { _ = DeleteObject(info.Color); _ = DeleteObject(info.Mask); }
    }

    private static void Require(bool condition, string message)
    { if (!condition) { throw new InvalidOperationException(message); } }

    private sealed class SmokeLogger : IAppLogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public event Action<AppLogEntry>? EntryLogged;
        public void Log(AppLogLevel level, string category, string message, Exception? exception = null)
        {
            Messages.Enqueue(message);
            EntryLogged?.Invoke(new AppLogEntry(DateTimeOffset.UtcNow, level, category, message, exception?.ToString()));
        }
        public IReadOnlyList<AppLogEntry> GetRecentEntries() => [];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public uint X;
        public uint Y;
        public IntPtr Mask;
        public IntPtr Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint ImageSize;
        public int XPels;
        public int YPels;
        public uint ColorsUsed;
        public uint ColorsImportant;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BitmapInfo info, uint usage);
}
