using Orbit.Core.Configuration;

namespace Orbit.UI.Services;

public sealed class HotkeySettingsService(AppController controller, Action onSaved) : IHotkeySettingsService
{
    // Resolve the profile on every access: the setup wizard can replace its settings.
    public HotkeySettings Settings => controller.Settings.Hotkeys;

    public void Save()
    {
        controller.SaveSettings();
        onSaved();
    }

    public IReadOnlyList<string> ApplyBindings() => controller.ApplyGlobalHotkeys();
}
