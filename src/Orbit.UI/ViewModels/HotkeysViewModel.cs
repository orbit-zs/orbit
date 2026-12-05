using Orbit.Core.Configuration;
using Orbit.UI.Services;

namespace Orbit.UI.ViewModels;

/// <summary>Owns the hotkey editor; constructing or reloading it never registers global shortcuts.</summary>
public sealed class HotkeysViewModel : ObservableObject
{
    private readonly IHotkeySettingsService _service;
    private bool _hotkeysEnabled;
    private string _hotkeyZapret = string.Empty;
    private string _hotkeyHybrid = string.Empty;
    private string _hotkeyVpn = string.Empty;
    private string _hotkeyOff = string.Empty;
    private string _hotkeyToggleWindow = string.Empty;
    private string _hotkeyStatusText = string.Empty;

    public HotkeysViewModel(IHotkeySettingsService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        ApplyHotkeysCommand = new RelayCommand(SaveAndApply);
        ResetHotkeysCommand = new RelayCommand(ResetDefaults);
        LoadFromSettings();
    }

    public RelayCommand ApplyHotkeysCommand { get; }
    public RelayCommand ResetHotkeysCommand { get; }

    public bool HotkeysEnabled
    {
        get => _hotkeysEnabled;
        set
        {
            if (SetProperty(ref _hotkeysEnabled, value)) { SaveAndApply(); }
        }
    }

    public string HotkeyZapret
    {
        get => _hotkeyZapret;
        set { if (SetProperty(ref _hotkeyZapret, value)) { OnPropertyChanged(nameof(HotkeyZapretParts)); } }
    }

    public string HotkeyHybrid
    {
        get => _hotkeyHybrid;
        set { if (SetProperty(ref _hotkeyHybrid, value)) { OnPropertyChanged(nameof(HotkeyHybridParts)); } }
    }

    public string HotkeyVpn
    {
        get => _hotkeyVpn;
        set { if (SetProperty(ref _hotkeyVpn, value)) { OnPropertyChanged(nameof(HotkeyVpnParts)); } }
    }

    public string HotkeyOff
    {
        get => _hotkeyOff;
        set { if (SetProperty(ref _hotkeyOff, value)) { OnPropertyChanged(nameof(HotkeyOffParts)); } }
    }

    public string HotkeyToggleWindow
    {
        get => _hotkeyToggleWindow;
        set { if (SetProperty(ref _hotkeyToggleWindow, value)) { OnPropertyChanged(nameof(HotkeyToggleParts)); } }
    }

    public string HotkeyStatusText { get => _hotkeyStatusText; private set => SetProperty(ref _hotkeyStatusText, value); }
    public IReadOnlyList<string> HotkeyZapretParts => SplitChord(HotkeyZapret);
    public IReadOnlyList<string> HotkeyHybridParts => SplitChord(HotkeyHybrid);
    public IReadOnlyList<string> HotkeyVpnParts => SplitChord(HotkeyVpn);
    public IReadOnlyList<string> HotkeyOffParts => SplitChord(HotkeyOff);
    public IReadOnlyList<string> HotkeyToggleParts => SplitChord(HotkeyToggleWindow);

    public void LoadFromSettings()
    {
        HotkeySettings settings = _service.Settings;
        _hotkeysEnabled = settings.Enabled;
        _hotkeyZapret = settings.SwitchZapret;
        _hotkeyHybrid = settings.SwitchHybrid;
        _hotkeyVpn = settings.SwitchVpn;
        _hotkeyOff = settings.SwitchOff;
        _hotkeyToggleWindow = settings.ToggleWindow;
        foreach (string property in new[]
        {
            nameof(HotkeysEnabled), nameof(HotkeyZapret), nameof(HotkeyHybrid), nameof(HotkeyVpn),
            nameof(HotkeyOff), nameof(HotkeyToggleWindow), nameof(HotkeyZapretParts), nameof(HotkeyHybridParts),
            nameof(HotkeyVpnParts), nameof(HotkeyOffParts), nameof(HotkeyToggleParts)
        })
        { OnPropertyChanged(property); }
    }

    public void ApplyBindings()
    {
        IReadOnlyList<string> warnings = _service.ApplyBindings();
        HotkeyStatusText = warnings.Count == 0
            ? (HotkeysEnabled ? "Хоткеи активны" : "Хоткеи выключены")
            : string.Join("; ", warnings);
    }

    private void SaveAndApply()
    {
        HotkeySettings settings = _service.Settings;
        settings.Enabled = HotkeysEnabled;
        settings.SwitchZapret = HotkeyZapret.Trim();
        settings.SwitchHybrid = HotkeyHybrid.Trim();
        settings.SwitchVpn = HotkeyVpn.Trim();
        settings.SwitchOff = HotkeyOff.Trim();
        settings.ToggleWindow = HotkeyToggleWindow.Trim();
        _service.Save();
        ApplyBindings();
    }

    private void ResetDefaults()
    {
        HotkeySettings defaults = new();
        HotkeyZapret = defaults.SwitchZapret;
        HotkeyHybrid = defaults.SwitchHybrid;
        HotkeyVpn = defaults.SwitchVpn;
        HotkeyOff = defaults.SwitchOff;
        HotkeyToggleWindow = defaults.ToggleWindow;
        SaveAndApply();
    }

    private static string[] SplitChord(string chord) => string.IsNullOrWhiteSpace(chord)
        ? ["Не задано"]
        : chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
