using Orbit.Core.Configuration;

namespace Orbit.UI.Services;

/// <summary>Accesses the current profile without exposing the application controller to the editor.</summary>
public interface IHotkeySettingsService
{
    HotkeySettings Settings { get; }
    void Save();
    IReadOnlyList<string> ApplyBindings();
}
