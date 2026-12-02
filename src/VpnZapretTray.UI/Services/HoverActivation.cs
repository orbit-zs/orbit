namespace VpnZapretTray.UI.Services;

/// <summary>Tracks a continuous hover and fires once until the pointer leaves.</summary>
public sealed class HoverActivation
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(420);
    private TimeSpan? _enteredAt;
    private bool _fired;

    public bool Update(bool inside, bool suppressed, TimeSpan elapsed)
    {
        if (!inside || suppressed) { Reset(); return false; }
        _enteredAt ??= elapsed;
        if (_fired || elapsed - _enteredAt.Value < Delay) { return false; }
        _fired = true;
        return true;
    }

    public void Reset() { _enteredAt = null; _fired = false; }
}
