using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Orbit.Core.Configuration;

namespace Orbit.UiSmoke;

/// <summary>Drives the packaged application on an ephemeral GitHub Windows desktop only.</summary>
internal static class DesktopSmoke
{
    private static readonly int[] DpiCycle = [144, 96, 192, 96, 120, 96];
    private sealed record NativeWindow(IntPtr Handle, string Title, Rectangle Bounds, bool Visible);

    public static async Task RunAsync(string executable, string workDirectory)
    {
        if (Environment.GetEnvironmentVariable("CI") != "true" || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
        { throw new InvalidOperationException("Desktop input tests are permitted only on an isolated GitHub Actions runner."); }
        string profile = Path.GetFullPath(Path.Combine(workDirectory, "profile"));
        Directory.CreateDirectory(profile);
        AppSettings settings = new()
        {
            FirstRunCompleted = true,
            SetupRevision = 1,
            StartMinimized = true,
            EnableVpnMode = false,
            EnableZapretMode = false,
            EnableHybridMode = false,
            CheckAppUpdatesAutomatically = false,
            Hotkeys = new HotkeySettings
            {
                Enabled = true,
                SwitchZapret = "",
                SwitchVpn = "",
                SwitchOff = "",
                ToggleWindow = "Ctrl+Alt+F12"
            }
        };
        File.WriteAllText(Path.Combine(profile, "settings.json"), JsonSerializer.Serialize(settings, SettingsStore.JsonOptions));
        ProcessStartInfo start = new(Path.GetFullPath(executable)) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--profile"); start.ArgumentList.Add(profile); start.ArgumentList.Add("--autostart");
        using Process process = Process.Start(start) ?? throw new IOException("Could not start packaged UI.");
        using FocusCanary canaryWindow = new();
        IntPtr canary = canaryWindow.Handle;
        try
        {
            await WaitAsync(() => Windows(process.Id).Any(IsSphere), "sphere appears at startup");
            // Single-file hosts statically link CoreCLR; they need not load a separate coreclr.dll.
            string startupLog = Path.Combine(profile, "logs", "app.log");
            await WaitAsync(() =>
            {
                try
                {
                    return File.ReadLines(startupLog).Any(line => line.Contains("Runtime=.NET 10.", StringComparison.Ordinal)
                        && line.Contains($"PID={process.Id};", StringComparison.Ordinal));
                }
                catch (IOException) { return false; }
            }, "packaged process reports its actual .NET 10 runtime");
            Console.WriteLine("PASS: actual packaged application runs with its embedded .NET 10 runtime.");
            NativeWindow sphere = Windows(process.Id).Single(IsSphere);
            Move(100, 100); Mouse(0x0002, 0x0004);
            Focus(canary);
            await WaitAsync(() => GetForegroundWindow() == canary, "focus canary becomes foreground");
            await VerifySphereLayerAsync(process.Id, canary);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                Move(sphere.Bounds.Left + sphere.Bounds.Width / 2, sphere.Bounds.Top + sphere.Bounds.Height / 3);
                await WaitAsync(() => Windows(process.Id).Any(IsPanel), "hover opens panel");
                NativeWindow panel = Windows(process.Id).Single(IsPanel);
                Require((GetWindowLongPtrW(panel.Handle, -20).ToInt64() & 8) != 0, "Hover panel is not topmost.");
                Require(GetForegroundWindow() == canary, "Hover stole keyboard focus.");
                Move(panel.Bounds.Left + panel.Bounds.Width / 2, panel.Bounds.Top + panel.Bounds.Height / 2);
                await Task.Delay(850);
                Require(Windows(process.Id).Any(IsPanel), "Panel collapsed while pointer remained inside it.");
                if (attempt == 0)
                {
                    ProcessStartInfo snapshot = new("pwsh") { UseShellExecute = false, CreateNoWindow = true };
                    foreach (string argument in new[] { "-NoProfile", "-File", Path.GetFullPath("tests/Capture-Desktop.ps1"),
                        "-Left", panel.Bounds.Left.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "-Top", panel.Bounds.Top.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "-Width", panel.Bounds.Width.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "-Height", panel.Bounds.Height.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "-OutputPath", Path.GetFullPath(Path.Combine(workDirectory, "panel-native.png")) })
                    { snapshot.ArgumentList.Add(argument); }
                    using Process capture = Process.Start(snapshot) ?? throw new IOException("Could not capture isolated desktop.");
                    await capture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    Require(capture.ExitCode == 0, "Isolated desktop screenshot failed.");
                }
                Move(5, 5);
                await WaitAsync(() => !Windows(process.Id).Any(IsPanel), "panel collapses after pointer leaves");
            }
            Console.WriteLine("PASS: real packaged UI repeatedly opens on hover, stays topmost without stealing focus, and collapses on leave.");

            using (Process duplicate = Process.Start(start) ?? throw new IOException("Could not start second instance."))
            {
                await duplicate.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Require(duplicate.ExitCode == 0, "Second instance did not exit cleanly.");
            }
            await WaitAsync(() => Windows(process.Id).Any(IsPanel), "single-instance activation opens panel");
            NativeWindow pinned = Windows(process.Id).Single(IsPanel);
            Require((GetWindowLongPtrW(pinned.Handle, -20).ToInt64() & 8) != 0, "Explicitly opened panel lost its floating layer.");
            Move(5, 5); await Task.Delay(850);
            Require(Windows(process.Id).Any(IsPanel), "Explicitly opened panel collapsed on leave.");
            await EscapeAsync(pinned.Handle);
            await WaitAsync(() => !Windows(process.Id).Any(IsPanel), "Escape collapses panel");
            Console.WriteLine("PASS: second launch activates the existing instance, panel remains pinned, Escape returns to sphere.");

            // Only a window hotkey is registered; no network mode hotkeys exist in this isolated profile.
            Focus(canary);
            Keys((0x11, false), (0x12, false), (0x7B, false), (0x7B, true), (0x12, true), (0x11, true));
            await WaitAsync(() => Windows(process.Id).Any(IsPanel), "global window hotkey opens panel");
            await EscapeAsync(Windows(process.Id).Single(IsPanel).Handle);
            await WaitAsync(() => !Windows(process.Id).Any(IsPanel), "hotkey panel closes");
            Console.WriteLine("PASS: actual Win32 global window hotkey activates the panel.");

            sphere = Windows(process.Id).Single(IsSphere);
            int grabX = sphere.Bounds.Left + sphere.Bounds.Width / 2;
            int grabY = sphere.Bounds.Top + sphere.Bounds.Height / 3;
            Console.WriteLine($"DRAG: sphere={sphere.Handle}, hit={GetAncestor(WindowFromPoint(new NativePoint(grabX, grabY)), 2)}, bounds={sphere.Bounds.Left},{sphere.Bounds.Top},{sphere.Bounds.Width},{sphere.Bounds.Height}.");
            Move(grabX, grabY); Mouse(0x0002);
            try
            {
                // Mouse input is asynchronous; wait for the UI's actual pointer capture before moving.
                await WaitAsync(() => HasPointerCapture(sphere.Handle), "sphere captures the drag pointer");
                Move(grabX - 160, grabY - 40);
                await WaitAsync(() => Windows(process.Id).Any(w => IsSphere(w) && w.Bounds.Left < sphere.Bounds.Left - 50), "sphere moves while the drag pointer is held");
            }
            finally { Mouse(0x0004); }
            await WaitAsync(() => Windows(process.Id).Any(w => IsSphere(w) && w.Bounds.Left < sphere.Bounds.Left - 50), "sphere drags");
            await WaitAsync(() => Windows(process.Id).Any(IsPanel), "hover works after dragging");
            Move(5, 5);
            await WaitAsync(() => !Windows(process.Id).Any(IsPanel), "drag hover panel closes");
            Console.WriteLine("PASS: native mouse drag moves the sphere and hover recovers after pointer capture release.");

            sphere = Windows(process.Id).Single(IsSphere);
            foreach (int dpi in Enumerable.Range(0, 8).SelectMany(_ => DpiCycle))
            {
                Rectangle suggested = sphere.Bounds;
                suggested.Right = suggested.Left + (int)Math.Round(184.0 * dpi / 96);
                suggested.Bottom = suggested.Top + (int)Math.Round(208.0 * dpi / 96);
                IntPtr rectangle = Marshal.AllocHGlobal(Marshal.SizeOf<Rectangle>());
                try
                {
                    Marshal.StructureToPtr(suggested, rectangle, false);
                    _ = SendMessageW(sphere.Handle, 0x02E0, new IntPtr((dpi << 16) | dpi), rectangle);
                }
                finally { Marshal.FreeHGlobal(rectangle); }
                await WaitAsync(() =>
                {
                    NativeWindow updated = Windows(process.Id).Single(IsSphere);
                    return Math.Abs(updated.Bounds.Width - 184.0 * dpi / 96) < 3
                        && Math.Abs(updated.Bounds.Height - 208.0 * dpi / 96) < 3;
                }, "DPI change preserves the sphere's original logical dimensions");
            }
            Require(Windows(process.Id).Single(IsSphere).Bounds.Width == sphere.Bounds.Width,
                "Sphere accumulated size after repeated DPI round trips.");
            Console.WriteLine("PASS: 48 native DPI changes between 100%, 125%, 150% and 200% preserve sphere size without cumulative growth.");

            NativeWindow tray = Windows(process.Id).Single(w => w.Title == "ORBIT Tray Host");
            _ = PostMessageW(tray.Handle, 0x0401, new IntPtr(1), new IntPtr(0x0205));
            await WaitAsync(() => Windows(process.Id).Any(w => w.Visible && w.Title == "ORBIT Tray"), "tray right-click opens menu");
            await EscapeAsync(Windows(process.Id).Single(w => w.Visible && w.Title == "ORBIT Tray").Handle);
            await WaitAsync(() => !Windows(process.Id).Any(w => w.Visible && w.Title == "ORBIT Tray"), "tray menu dismisses");
            _ = PostMessageW(tray.Handle, 0x0401, new IntPtr(1), new IntPtr(0x0202));
            await WaitAsync(() => Windows(process.Id).Any(IsPanel), "tray left-click opens panel");
            _ = PostMessageW(tray.Handle, 0x0401, new IntPtr(1), new IntPtr(0x0202));
            await WaitAsync(() => !Windows(process.Id).Any(IsPanel), "second tray left-click returns to sphere");
            Console.WriteLine("PASS: native notification callbacks open/dismiss the tray menu and toggle the main panel.");
            for (int attempt = 0; attempt < 5; attempt++)
            {
                _ = PostMessageW(tray.Handle, 0x0401, new IntPtr(1), new IntPtr(0x0202));
                await WaitAsync(() => Windows(process.Id).Any(IsPanel), "rapid toggle opens panel");
                await Task.Delay(350);
                _ = PostMessageW(tray.Handle, 0x0401, new IntPtr(1), new IntPtr(0x0202));
                await Task.Delay(70);
                Require(Windows(process.Id).Any(IsPanel), "Collapse was instant instead of animated.");
                _ = PostMessageW(tray.Handle, 0x0401, new IntPtr(1), new IntPtr(0x0202));
                await Task.Delay(750);
                Require(Windows(process.Id).Any(IsPanel), "A stale collapse hid the reopened panel.");
                await EscapeAsync(Windows(process.Id).Single(IsPanel).Handle);
                await WaitAsync(() => !Windows(process.Id).Any(IsPanel), "rapid toggle panel finishes collapsing");
            }
            Console.WriteLine("PASS: five interrupted collapse/reopen cycles remain visible during animation and ignore stale completion callbacks.");
            Require(!process.HasExited, "Application crashed during desktop tests.");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        }
    }

    private static async Task VerifySphereLayerAsync(int pid, IntPtr foreground)
    {
        Move(5, 5);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            NativeWindow sphere = Windows(pid).Single(IsSphere);
            _ = SetWindowPos(sphere.Handle, new IntPtr(-2), 0, 0, 0, 0, 0x0013 | 0x0200);
            _ = SetWindowPos(foreground, IntPtr.Zero, sphere.Bounds.Left - 20, sphere.Bounds.Top - 20,
                sphere.Bounds.Width + 40, sphere.Bounds.Height + 40, 0x0010);
            Focus(foreground);
            await WaitAsync(() => (GetWindowLongPtrW(sphere.Handle, -20).ToInt64() & 8) != 0
                && GetAncestor(WindowFromPoint(new NativePoint(sphere.Bounds.Left + sphere.Bounds.Width / 2,
                    sphere.Bounds.Top + sphere.Bounds.Height / 3)), 2) == sphere.Handle,
                "sphere recovers its actual Z-order above a foreground window after demotion");
            Require(GetForegroundWindow() == foreground, "Recovering the sphere stole keyboard focus.");
            _ = ShowWindow(sphere.Handle, 6);
            Focus(foreground);
            await WaitAsync(() => !IsIconic(sphere.Handle), "floating sphere recovers from native minimization");
            Require(GetForegroundWindow() == foreground, "Restoring the minimized sphere stole keyboard focus.");
            _ = ShowWindow(foreground, 6);
            _ = ShowWindow(foreground, 9);
            Focus(foreground);
        }
        _ = SetWindowPos(foreground, IntPtr.Zero, 40, 40, 320, 180, 0x0010);
        Console.WriteLine("PASS: sphere repairs native layer demotion, remains above an overlapping foreground window, and preserves focus across minimize/restore.");
    }

    private static void Focus(IntPtr window)
    {
        uint current = GetCurrentThreadId();
        uint target = GetWindowThreadProcessId(window, out _);
        uint foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool targetAttached = current != target && AttachThreadInput(current, target, true);
        bool foregroundAttached = foreground != 0 && current != foreground && foreground != target && AttachThreadInput(current, foreground, true);
        try { _ = BringWindowToTop(window); _ = SetForegroundWindow(window); }
        finally
        {
            if (foregroundAttached) { _ = AttachThreadInput(current, foreground, false); }
            if (targetAttached) { _ = AttachThreadInput(current, target, false); }
        }
    }

    private sealed class FocusCanary : IDisposable
    {
        private readonly Thread _thread;
        private readonly uint _threadId;
        public IntPtr Handle { get; }
        public FocusCanary()
        {
            TaskCompletionSource<(IntPtr Window, uint Thread)> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _thread = new Thread(() =>
            {
                string className = "ORBIT_FocusCanary_" + Environment.ProcessId;
                IntPtr instance = GetModuleHandleW(null);
                WindowClass windowClass = new()
                {
                    Size = (uint)Marshal.SizeOf<WindowClass>(),
                    Procedure = Marshal.GetFunctionPointerForDelegate(CanaryProcedure),
                    Instance = instance,
                    Name = className
                };
                _ = RegisterClassExW(ref windowClass);
                IntPtr window = CreateWindowExW(0, className, "ORBIT focus canary", 0x10CF0000, 40, 40, 320, 180,
                    IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                ready.SetResult((window, GetCurrentThreadId()));
                try
                {
                    while (GetMessageW(out Message message, IntPtr.Zero, 0, 0) > 0)
                    { _ = TranslateMessage(ref message); _ = DispatchMessageW(ref message); }
                }
                finally { if (window != IntPtr.Zero) { _ = DestroyWindow(window); } }
            })
            { IsBackground = true, Name = "OrbitFocusCanary" };
            _thread.Start();
            (Handle, _threadId) = ready.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Require(Handle != IntPtr.Zero, "Cannot create foreground canary.");
        }
        public void Dispose()
        { _ = PostThreadMessageW(_threadId, 0x0012, IntPtr.Zero, IntPtr.Zero); _thread.Join(TimeSpan.FromSeconds(2)); }
    }

    private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    private static readonly WindowProcedure CanaryProcedure = DefWindowProcW;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size; public uint Style; public IntPtr Procedure; public int ClassExtra; public int WindowExtra;
        public IntPtr Instance; public IntPtr Icon; public IntPtr Cursor; public IntPtr Background;
        public string? Menu; public string Name; public IntPtr SmallIcon;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WindowClass windowClass);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool AttachThreadInput(uint first, uint second, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool BringWindowToTop(IntPtr window);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    { public IntPtr Window; public uint Id; public IntPtr WParam; public IntPtr LParam; public uint Time; public int X; public int Y; public uint Private; }

    private static bool IsSphere(NativeWindow window) => window.Visible && window.Title == "ORBIT" && window.Bounds.Width < 450;
    private static bool IsPanel(NativeWindow window) => window.Visible && window.Title == "ORBIT" && window.Bounds.Width >= 450;

    private static async Task WaitAsync(Func<bool> condition, string description)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(12))
        {
            if (condition()) { return; }
            await Task.Delay(60);
        }
        throw new TimeoutException(description);
    }

    private static async Task EscapeAsync(IntPtr window)
    {
        Focus(window); await Task.Delay(100);
        _ = PostMessageW(window, 0x0100, new IntPtr(0x1B), IntPtr.Zero);
        _ = PostMessageW(window, 0x0101, new IntPtr(0x1B), IntPtr.Zero);
    }

    private static List<NativeWindow> Windows(int pid)
    {
        List<NativeWindow> windows = [];
        _ = EnumWindows((window, state) =>
        {
            _ = GetWindowThreadProcessId(window, out uint owner);
            if (owner == pid)
            {
                char[] title = new char[256]; int length = GetWindowTextW(window, title, title.Length);
                _ = GetWindowRect(window, out Rectangle bounds);
                windows.Add(new(window, new string(title, 0, length), bounds, IsWindowVisible(window)));
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    private static void Move(int x, int y) => Require(SetCursorPos(x, y), "Cursor move failed.");
    private static bool HasPointerCapture(IntPtr window)
    {
        uint thread = GetWindowThreadProcessId(window, out _);
        GuiThreadInfo info = new() { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref info) && info.Capture == window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size; public uint Flags;
        public IntPtr Active; public IntPtr Focus; public IntPtr Capture;
        public IntPtr MenuOwner; public IntPtr MoveSize; public IntPtr Caret;
        public Rectangle CaretBounds;
    }

    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    private static void Mouse(params uint[] flags) => Send(flags.Select(flag => new Input { Type = 0, Data = new InputData { Mouse = new MouseInput { Flags = flag } } }).ToArray());
    private static void Keys(params (ushort Key, bool Up)[] keys) => Send(keys.Select(key => new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key.Key, Flags = key.Up ? 2u : 0u } } }).ToArray());
    private static void Send(Input[] inputs) => Require(SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length, "Synthetic input failed.");
    private static void Require(bool condition, string message) { if (!condition) { throw new InvalidOperationException(message); } }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle
    {
        public int Left; public int Top; public int Right; public int Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct NativePoint(int X, int Y);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint position);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(IntPtr window);

    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    { public int X; public int Y; public uint Data; public uint Flags; public uint Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    { public ushort Key; public ushort Scan; public uint Flags; public uint Time; public UIntPtr Extra; }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, IntPtr window, uint minimum, uint maximum);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref Message message);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostThreadMessageW(uint thread, uint message, IntPtr wparam, IntPtr lparam);
    private delegate bool EnumCallback(IntPtr window, IntPtr state);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EnumCallback callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr window, [Out] char[] title, int maximum);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr window, out Rectangle rectangle);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint extended, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
