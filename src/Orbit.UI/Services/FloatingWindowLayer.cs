using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orbit.UI.Services;

/// <summary>Restores a floating window's native layer without activating it or changing its bounds.</summary>
internal static class FloatingWindowLayer
{
    public static void Attach(Window window)
    {
        window.Topmost = true;
        if (!OperatingSystem.IsWindows()) { return; }
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(400) };
        IntPtr previousForeground = IntPtr.Zero;
        void Repair(bool force)
        {
            if (!window.IsVisible) { return; }
            window.Topmost = true;
            IntPtr handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero) { return; }
            if (window.WindowState == WindowState.Minimized) { _ = ShowWindow(handle, 4); }
            IntPtr foreground = GetForegroundWindow();
            bool missingLayer = (GetWindowLongPtrW(handle, -20).ToInt64() & 8) == 0;
            if (force || missingLayer || foreground != previousForeground)
            {
                // HWND_TOPMOST; SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER.
                _ = SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013 | 0x0200);
            }
            previousForeground = foreground;
        }
        timer.Tick += (_, _) => Repair(false);
        window.Opened += (_, _) => { Repair(true); timer.Start(); };
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property != Window.IsVisibleProperty) { return; }
            if (window.IsVisible) { Repair(true); timer.Start(); }
            else { timer.Stop(); previousForeground = IntPtr.Zero; }
        };
        window.Closed += (_, _) => timer.Stop();
    }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
