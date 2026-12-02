using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VpnZapretTray.Core.Abstractions;

namespace VpnZapretTray.UI.Services;

public enum HotkeyAction
{
    SwitchZapret = 1,
    SwitchVpn = 2,
    SwitchOff = 3,
    ToggleWindow = 4,
    SwitchHybrid = 5
}

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
    NoRepeat = 0x4000
}

public readonly record struct ParsedHotkey(HotkeyModifiers Modifiers, uint VirtualKey)
{
    public static bool TryParse(string? chord, out ParsedHotkey hotkey)
    {
        hotkey = default;
        if (string.IsNullOrWhiteSpace(chord))
        {
            return false;
        }

        string[] parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        HotkeyModifiers mods = HotkeyModifiers.NoRepeat;
        uint vk = 0;

        foreach (string part in parts)
        {
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Control;
            }
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Alt;
            }
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Shift;
            }
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("Meta", StringComparison.OrdinalIgnoreCase))
            {
                mods |= HotkeyModifiers.Win;
            }
            else if (TryMapVirtualKey(part, out uint mapped))
            {
                vk = mapped;
            }
            else
            {
                return false;
            }
        }

        if (vk == 0)
        {
            return false;
        }

        hotkey = new ParsedHotkey(mods, vk);
        return true;
    }

    private static bool TryMapVirtualKey(string token, out uint vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char ch = char.ToUpperInvariant(token[0]);
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                vk = ch;
                return true;
            }
        }

        if (token.Length is 2 or 3 && (token[0] == 'F' || token[0] == 'f') &&
            int.TryParse(token[1..], out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + (fNum - 1)); // VK_F1 .. VK_F24
            return true;
        }

        return token.ToUpperInvariant() switch
        {
            "SPACE" => Set(0x20, out vk),
            "ENTER" or "RETURN" => Set(0x0D, out vk),
            "ESC" or "ESCAPE" => Set(0x1B, out vk),
            "TAB" => Set(0x09, out vk),
            "HOME" => Set(0x24, out vk),
            "END" => Set(0x23, out vk),
            "INS" or "INSERT" => Set(0x2D, out vk),
            "DEL" or "DELETE" => Set(0x2E, out vk),
            _ => false
        };
    }

    private static bool Set(uint value, out uint target)
    {
        target = value;
        return true;
    }
}

/// <summary>
/// Registers system-wide Windows hotkeys via user32.dll RegisterHotKey on a dedicated
/// background Win32 message-only window thread (no WinForms dependency).
/// </summary>
public sealed class Win32GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int WmUserRebind = 0x0401;
    private const int WmQuit = 0x0012;

    private readonly IAppLogger _logger;
    private readonly object _sync = new();
    private Dictionary<HotkeyAction, ParsedHotkey> _desiredBindings = [];
    private Thread? _pumpThread;
    private uint _pumpThreadId;
    private IntPtr _hwnd;
    private bool _disposed;

    public event Action<HotkeyAction>? HotkeyPressed;

    public Win32GlobalHotkeyService(IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    public IReadOnlyList<string> ApplyBindings(bool enabled, IReadOnlyDictionary<HotkeyAction, string> chords)
    {
        List<string> warnings = [];
        Dictionary<HotkeyAction, ParsedHotkey> parsed = [];

        if (enabled)
        {
            foreach (KeyValuePair<HotkeyAction, string> kv in chords)
            {
                if (string.IsNullOrWhiteSpace(kv.Value))
                {
                    continue;
                }

                if (ParsedHotkey.TryParse(kv.Value, out ParsedHotkey hk))
                {
                    parsed[kv.Key] = hk;
                }
                else
                {
                    warnings.Add($"Некорректная комбинация для {kv.Key}: '{kv.Value}'");
                }
            }
        }

        lock (_sync)
        {
            _desiredBindings = parsed;
        }

        if (!OperatingSystem.IsWindows())
        {
            return warnings;
        }

        EnsurePumpStarted();
        if (_pumpThreadId != 0)
        {
            PostThreadMessage(_pumpThreadId, WmUserRebind, IntPtr.Zero, IntPtr.Zero);
        }

        return warnings;
    }

    [SupportedOSPlatform("windows")]
    private void EnsurePumpStarted()
    {
        if (_pumpThread is not null || _disposed)
        {
            return;
        }

        using ManualResetEventSlim ready = new(false);
        _pumpThread = new Thread(() => MessageLoop(ready))
        {
            IsBackground = true,
            Name = "Win32GlobalHotkeys"
        };
        _pumpThread.Start();
        ready.Wait(TimeSpan.FromSeconds(2));
    }

    [SupportedOSPlatform("windows")]
    private void MessageLoop(ManualResetEventSlim ready)
    {
        _pumpThreadId = GetCurrentThreadId();
        // Force creation of thread message queue
        PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
        _hwnd = IntPtr.Zero; // Thread-bound hotkeys use hwnd == NULL with GetMessage
        RebindOnPumpThread();
        ready.Set();

        while (GetMessage(out NativeMsg msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.Message == WmHotkey)
            {
                int id = msg.WParam.ToInt32();
                if (Enum.IsDefined(typeof(HotkeyAction), id))
                {
                    HotkeyAction action = (HotkeyAction)id;
                    _logger.Debug("Hotkeys", $"Global hotkey triggered: {action}");
                    HotkeyPressed?.Invoke(action);
                }
            }
            else if (msg.Message == WmUserRebind)
            {
                RebindOnPumpThread();
            }
        }

        UnregisterAllOnPumpThread();
    }

    [SupportedOSPlatform("windows")]
    private void RebindOnPumpThread()
    {
        UnregisterAllOnPumpThread();

        Dictionary<HotkeyAction, ParsedHotkey> snapshot;
        lock (_sync)
        {
            snapshot = new Dictionary<HotkeyAction, ParsedHotkey>(_desiredBindings);
        }

        foreach (KeyValuePair<HotkeyAction, ParsedHotkey> kv in snapshot)
        {
            bool ok = RegisterHotKey(_hwnd, (int)kv.Key, (uint)kv.Value.Modifiers, kv.Value.VirtualKey);
            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                _logger.Warn("Hotkeys", $"Failed to register hotkey {kv.Key} (Win32 error {err} — possibly already in use).");
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private void UnregisterAllOnPumpThread()
    {
        foreach (HotkeyAction action in Enum.GetValues<HotkeyAction>())
        {
            UnregisterHotKey(_hwnd, (int)action);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (OperatingSystem.IsWindows() && _pumpThreadId != 0)
        {
            PostThreadMessage(_pumpThreadId, WmQuit, IntPtr.Zero, IntPtr.Zero);
            _pumpThread?.Join(TimeSpan.FromSeconds(1));
        }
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

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    private static extern int GetMessage(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out NativeMsg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
