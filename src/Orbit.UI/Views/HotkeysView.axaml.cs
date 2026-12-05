using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Orbit.UI.Views;

public sealed partial class HotkeysView : UserControl
{
    public HotkeysView()
    {
        InitializeComponent();
        // Capture before TextBox consumes Delete/Backspace as ordinary text editing.
        AddHandler(KeyDownEvent, OnHotkeyBoxKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnHotkeyBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox tb)
        {
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        if (e.Key is Key.Back or Key.Delete)
        {
            tb.SetCurrentValue(TextBox.TextProperty, string.Empty);
            e.Handled = true;
            return;
        }

        List<string> parts = [];
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Win");
        }

        string? keyName = MapKeyToken(e.Key);
        if (parts.Count == 0 || string.IsNullOrEmpty(keyName))
        {
            return;
        }

        parts.Add(keyName);
        tb.SetCurrentValue(TextBox.TextProperty, string.Join("+", parts));
        e.Handled = true;
    }

    private static string? MapKeyToken(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return key.ToString();
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }

        if (key is >= Key.F1 and <= Key.F24)
        {
            return key.ToString();
        }

        return key switch
        {
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Escape => "Esc",
            Key.Tab => "Tab",
            Key.Home => "Home",
            Key.End => "End",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            _ => null
        };
    }

}
