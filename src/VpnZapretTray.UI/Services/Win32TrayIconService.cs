using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Threading;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.UI.Services;

/// <summary>
/// Native Win32 Shell_NotifyIcon host providing full left-click and right-click
/// cursor coordinates so ORBIT can render a custom glass tray popup instead of a
/// legacy Win32 system menu.
/// </summary>
public sealed class Win32TrayIconService : IDisposable
{
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmTimer = 0x0113;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;
    private const uint WmTrayCallback = 0x0401;
    private const uint WmUpdateTray = 0x0402;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;

    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint TrayIconId = 1;

    private readonly object _sync = new();
    private Thread? _thread;
    private IntPtr _hwnd;
    private IntPtr _currentOwnedIcon;
    private IntPtr _pendingOwnedIcon;
    private readonly IAppLogger? _logger;
    private uint _wmTaskbarCreated;
    private WndProcDelegate? _wndProcDelegate;
    private string _className = string.Empty;
    private OperationMode _pendingMode = OperationMode.Off;
    private bool _pendingBusy;
    private bool _pendingError;
    private bool _iconDirty = true;
    private string _pendingTooltip = "ORBIT";
    private bool _tooltipDirty = true;
    private long _lastRightClickTick;
    private bool _disposed;

    public event Action? LeftClicked;
    public event Action<PixelPoint>? RightClicked;

    public Win32TrayIconService(IAppLogger? logger = null)
    {
        _logger = logger;
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Dispatcher.UIThread.VerifyAccess();
        _pendingOwnedIcon = RenderIcon(OperationMode.Off, false, false);
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() => RunMessageLoop(ready))
        {
            IsBackground = true,
            Name = "OrbitWin32Tray"
        };
        _thread.Start();
        if (!ready.Task.Wait(TimeSpan.FromSeconds(3)))
        { _logger?.Warn("Tray", "Истекло время создания значка в системном трее."); }
    }

    public void UpdateState(OperationMode mode, bool isBusy, bool hasError, string tooltip)
    {
        if (_disposed || !OperatingSystem.IsWindows())
        {
            return;
        }

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => UpdateState(mode, isBusy, hasError, tooltip));
            return;
        }

        string safeTooltip = string.IsNullOrWhiteSpace(tooltip) ? "ORBIT" : tooltip.Trim();
        if (safeTooltip.Length > 127)
        {
            safeTooltip = safeTooltip[..127];
        }

        IntPtr hwnd;
        lock (_sync)
        {
            if (_pendingMode != mode || _pendingBusy != isBusy || _pendingError != hasError)
            {
                _pendingMode = mode;
                _pendingBusy = isBusy;
                _pendingError = hasError;
                // Avalonia rendering belongs to the UI thread; the Win32 thread only owns handles.
                IntPtr nextIcon = RenderIcon(mode, isBusy, hasError);
                if (nextIcon != IntPtr.Zero)
                {
                    if (_pendingOwnedIcon != IntPtr.Zero) { _ = DestroyIcon(_pendingOwnedIcon); }
                    _pendingOwnedIcon = nextIcon;
                    _iconDirty = true;
                }
            }

            if (!string.Equals(_pendingTooltip, safeTooltip, StringComparison.Ordinal))
            {
                _pendingTooltip = safeTooltip;
                _tooltipDirty = true;
            }

            if (!_iconDirty && !_tooltipDirty)
            {
                return;
            }

            hwnd = _hwnd;
        }

        if (hwnd != IntPtr.Zero)
        {
            _ = PostMessageW(hwnd, WmUpdateTray, IntPtr.Zero, IntPtr.Zero);
        }
    }

    [SupportedOSPlatform("windows")]
    private void RunMessageLoop(TaskCompletionSource ready)
    {
        try
        {
            IntPtr hInstance = GetModuleHandleW(null);
            _className = $"ORBIT_TrayHost_{Environment.ProcessId}_{Environment.TickCount64}";
            _wndProcDelegate = WndProc;

            WNDCLASSEXW wc = new()
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
                hInstance = hInstance,
                lpszClassName = _className
            };

            if (RegisterClassExW(ref wc) == 0) { throw new Win32Exception(Marshal.GetLastWin32Error()); }

            _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

            // Top-level hidden window (not HWND_MESSAGE) so it receives TaskbarCreated broadcasts.
            IntPtr hwnd = CreateWindowExW(
                0,
                _className,
                "ORBIT Tray Host",
                0,
                0,
                0,
                0,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
            lock (_sync)
            {
                _hwnd = hwnd;
                if (_disposed) { _ = PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero); }
            }

            if (hwnd != IntPtr.Zero)
            {
                AddOrRefreshTrayIcon(isInitialAdd: true);
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("Tray", "Не удалось создать системный значок ORBIT: " + ex.Message);
        }
        finally
        {
            ready.TrySetResult();
        }

        if (_hwnd == IntPtr.Zero) { CleanupOnLoopThread(); return; }

        while (GetMessageW(out NativeMsg msg, IntPtr.Zero, 0, 0) > 0)
        {
            _ = TranslateMessage(ref msg);
            _ = DispatchMessageW(ref msg);
        }

        if (OperatingSystem.IsWindows())
        {
            CleanupOnLoopThread();
        }
    }

    [SupportedOSPlatform("windows")]
    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmTrayCallback)
        {
            uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WmLButtonUp)
            {
                LeftClicked?.Invoke();
            }
            else if (mouseMsg == WmRButtonUp || mouseMsg == WmContextMenu)
            {
                long now = Environment.TickCount64;
                if (now - _lastRightClickTick >= 120)
                {
                    _lastRightClickTick = now;
                    _ = SetForegroundWindow(hWnd);
                    PixelPoint cursor = GetCursorPos(out NativePoint pt)
                        ? new PixelPoint(pt.X, pt.Y)
                        : default;
                    RightClicked?.Invoke(cursor);
                }
            }

            return IntPtr.Zero;
        }

        if (msg == WmTimer && wParam == new IntPtr(1))
        {
            AddOrRefreshTrayIcon(isInitialAdd: true);
            return IntPtr.Zero;
        }

        if (msg == WmUpdateTray)
        {
            AddOrRefreshTrayIcon(isInitialAdd: false);
            return IntPtr.Zero;
        }

        if (_wmTaskbarCreated != 0 && msg == _wmTaskbarCreated)
        {
            AddOrRefreshTrayIcon(isInitialAdd: true);
            return IntPtr.Zero;
        }

        if (msg == WmClose)
        {
            _ = DestroyWindow(hWnd);
            return IntPtr.Zero;
        }

        if (msg == WmDestroy)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    [SupportedOSPlatform("windows")]
    private void AddOrRefreshTrayIcon(bool isInitialAdd)
    {
        IntPtr hwnd;
        IntPtr nextIcon;
        string tooltip;

        lock (_sync)
        {
            hwnd = _hwnd;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            tooltip = _pendingTooltip;
            nextIcon = _pendingOwnedIcon;
            _pendingOwnedIcon = IntPtr.Zero;
            _iconDirty = false;
            _tooltipDirty = false;
        }

        IntPtr previousIcon = IntPtr.Zero;
        if (nextIcon != IntPtr.Zero)
        {
            previousIcon = _currentOwnedIcon;
            _currentOwnedIcon = nextIcon;
        }

        NOTIFYICONDATAW nid = new()
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = hwnd,
            uID = TrayIconId,
            uFlags = NifMessage | NifTip | (_currentOwnedIcon != IntPtr.Zero ? NifIcon : 0u),
            uCallbackMessage = WmTrayCallback,
            hIcon = _currentOwnedIcon,
            szTip = tooltip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty
        };

        bool updated = Shell_NotifyIconW(isInitialAdd ? NimAdd : NimModify, ref nid)
            || Shell_NotifyIconW(isInitialAdd ? NimModify : NimAdd, ref nid);
        if (previousIcon != IntPtr.Zero) { _ = DestroyIcon(previousIcon); }
        if (updated) { _ = KillTimer(hwnd, new UIntPtr(1)); }
        else
        {
            _logger?.Warn("Tray", "Проводник пока не принял значок ORBIT; повторная попытка через секунду.");
            _ = SetTimer(hwnd, new UIntPtr(1), 1000, IntPtr.Zero);
        }
    }

    [SupportedOSPlatform("windows")]
    private IntPtr RenderIcon(OperationMode mode, bool busy, bool error)
    {
        IntPtr icon = TrayIconRenderer.CreateWin32Icon(mode, busy, error, Math.Max(32, GetSystemMetrics(49)));
        if (icon != IntPtr.Zero) { return icon; }
        _logger?.Warn("Tray", "Не удалось нарисовать значок состояния; используется значок приложения.");
        if (Environment.ProcessPath is string executable)
        {
            _ = ExtractIconExW(executable, 0, out IntPtr large, out IntPtr small, 1);
            if (small != IntPtr.Zero)
            {
                if (large != IntPtr.Zero) { _ = DestroyIcon(large); }
                return small;
            }
            return large;
        }
        return IntPtr.Zero;
    }

    [SupportedOSPlatform("windows")]
    private void CleanupOnLoopThread()
    {
        IntPtr hwnd;
        lock (_sync)
        {
            hwnd = _hwnd;
            _hwnd = IntPtr.Zero;
            if (_pendingOwnedIcon != IntPtr.Zero) { _ = DestroyIcon(_pendingOwnedIcon); _pendingOwnedIcon = IntPtr.Zero; }
        }

        if (hwnd != IntPtr.Zero)
        {
            NOTIFYICONDATAW nid = new()
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = hwnd,
                uID = TrayIconId,
                szTip = string.Empty,
                szInfo = string.Empty,
                szInfoTitle = string.Empty
            };
            _ = Shell_NotifyIconW(NimDelete, ref nid);
        }

        if (_currentOwnedIcon != IntPtr.Zero)
        {
            _ = DestroyIcon(_currentOwnedIcon);
            _currentOwnedIcon = IntPtr.Zero;
        }

        if (!string.IsNullOrEmpty(_className))
        {
            _ = UnregisterClassW(_className, GetModuleHandleW(null));
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IntPtr hwnd;
        lock (_sync)
        {
            hwnd = _hwnd;
        }

        if (OperatingSystem.IsWindows() && hwnd != IntPtr.Zero)
        {
            _ = PostMessageW(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(TimeSpan.FromSeconds(1.5));
        }
    }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hwnd, UIntPtr id, uint milliseconds, IntPtr callback);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr hwnd, UIntPtr id);

    [SupportedOSPlatform("windows")]
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, out IntPtr large, out IntPtr small, uint count);

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMsg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern int GetMessageW(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref NativeMsg lpMsg);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref NativeMsg lpMsg);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [SupportedOSPlatform("windows")]
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);
}
