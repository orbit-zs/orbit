using System.Text.Json;
using Orbit.Core.Configuration;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;
using Xunit;

namespace Orbit.Tests;

public sealed class HotkeysViewModelTests
{
    [Fact]
    public void ConstructionAndDraftEditingDoNotPersistOrRegister()
    {
        FakeHotkeys service = new();
        HotkeysViewModel vm = new(service);
        vm.HotkeyZapret = "Ctrl+Shift+Z";
        vm.HotkeyVpn = string.Empty;
        Assert.Equal("Ctrl+Alt+Z", service.Settings.SwitchZapret);
        Assert.Equal("Ctrl+Alt+V", service.Settings.SwitchVpn);
        Assert.Equal(0, service.Saves);
        Assert.Equal(0, service.Registrations);
    }

    [Fact]
    public void ApplyTrimsAllBindingsAndKeepsUnknownSettings()
    {
        using JsonDocument document = JsonDocument.Parse("42");
        FakeHotkeys service = new();
        service.Settings.AdditionalSettings = new() { ["future"] = document.RootElement.Clone() };
        HotkeySettings original = service.Settings;
        HotkeysViewModel vm = new(service)
        {
            HotkeyZapret = " Ctrl+Shift+Z ",
            HotkeyHybrid = " Alt+H ",
            HotkeyVpn = " Ctrl+V ",
            HotkeyOff = " ",
            HotkeyToggleWindow = " Alt+F12 "
        };
        vm.ApplyHotkeysCommand.Execute(null);
        Assert.Same(original, service.Settings);
        Assert.Equal("Ctrl+Shift+Z", original.SwitchZapret);
        Assert.Equal("Alt+H", original.SwitchHybrid);
        Assert.Equal("Ctrl+V", original.SwitchVpn);
        Assert.Equal(string.Empty, original.SwitchOff);
        Assert.Equal("Alt+F12", original.ToggleWindow);
        Assert.Equal(42, original.AdditionalSettings["future"].GetInt32());
        Assert.Equal(["save", "register"], service.Operations);
        Assert.Equal("Хоткеи активны", vm.HotkeyStatusText);
    }

    [Fact]
    public void EnableToggleAppliesDraftOnceAndIgnoresUnchangedValue()
    {
        FakeHotkeys service = new();
        HotkeysViewModel vm = new(service) { HotkeyToggleWindow = "Ctrl+F12" };
        vm.HotkeysEnabled = false;
        vm.HotkeysEnabled = false;
        Assert.False(service.Settings.Enabled);
        Assert.Equal("Ctrl+F12", service.Settings.ToggleWindow);
        Assert.Equal(1, service.Saves);
        Assert.Equal(1, service.Registrations);
        Assert.Equal("Хоткеи выключены", vm.HotkeyStatusText);
    }

    [Fact]
    public void ReloadUsesCurrentProfileAndNotifiesWithoutSideEffects()
    {
        FakeHotkeys service = new();
        HotkeysViewModel vm = new(service);
        vm.HotkeyZapret = "Unapplied draft";
        service.Settings = new HotkeySettings { Enabled = false, SwitchZapret = "Alt+Z", ToggleWindow = "" };
        List<string?> changes = [];
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.LoadFromSettings();
        Assert.False(vm.HotkeysEnabled);
        Assert.Equal("Alt+Z", vm.HotkeyZapret);
        Assert.Equal(["Не задано"], vm.HotkeyToggleParts);
        Assert.Contains(nameof(vm.HotkeysEnabled), changes);
        Assert.Contains(nameof(vm.HotkeyZapret), changes);
        Assert.Contains(nameof(vm.HotkeyZapretParts), changes);
        Assert.Contains(nameof(vm.HotkeyToggleWindow), changes);
        Assert.Equal(0, service.Saves);
        Assert.Equal(0, service.Registrations);
    }

    [Fact]
    public void ApplyResolvesProfileReplacedSinceEditorWasCreated()
    {
        FakeHotkeys service = new();
        HotkeySettings old = service.Settings;
        HotkeysViewModel vm = new(service) { HotkeyZapret = "Alt+F1" };
        service.Settings = new HotkeySettings { SwitchZapret = "Alt+F2" };
        vm.ApplyHotkeysCommand.Execute(null);
        Assert.Equal("Alt+F1", service.Settings.SwitchZapret);
        Assert.Equal("Ctrl+Alt+Z", old.SwitchZapret);
    }

    [Fact]
    public void ResetRestoresDefaultChordsWithoutEnablingDisabledBindings()
    {
        FakeHotkeys service = new() { Settings = new HotkeySettings { Enabled = false, SwitchHybrid = "" } };
        HotkeysViewModel vm = new(service) { HotkeyVpn = "Alt+F3", HotkeyToggleWindow = "" };
        vm.ResetHotkeysCommand.Execute(null);
        HotkeySettings defaults = new();
        Assert.False(service.Settings.Enabled);
        Assert.Equal(defaults.SwitchZapret, service.Settings.SwitchZapret);
        Assert.Equal(defaults.SwitchHybrid, service.Settings.SwitchHybrid);
        Assert.Equal(defaults.SwitchVpn, service.Settings.SwitchVpn);
        Assert.Equal(defaults.SwitchOff, service.Settings.SwitchOff);
        Assert.Equal(defaults.ToggleWindow, service.Settings.ToggleWindow);
        Assert.Equal(1, service.Saves);
        Assert.Equal(1, service.Registrations);
    }

    [Fact]
    public void InitialRegistrationDoesNotSaveAndReportsConflicts()
    {
        FakeHotkeys service = new() { Warnings = ["Ctrl+Alt+Z занят", "Alt+H занят"] };
        HotkeysViewModel vm = new(service);
        vm.ApplyBindings();
        Assert.Equal(0, service.Saves);
        Assert.Equal(1, service.Registrations);
        Assert.Equal("Ctrl+Alt+Z занят; Alt+H занят", vm.HotkeyStatusText);
    }

    [Fact]
    public void FailedSaveDoesNotChangeRegisteredBindings()
    {
        FakeHotkeys service = new() { SaveError = new IOException("blocked") };
        HotkeysViewModel vm = new(service);
        Assert.Throws<IOException>(() => vm.ApplyHotkeysCommand.Execute(null));
        Assert.Equal(0, service.Registrations);
    }

    [Fact]
    public void ChordEditingNotifiesTrayDependentProperties()
    {
        HotkeysViewModel vm = new(new FakeHotkeys());
        List<string?> changes = [];
        vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        vm.HotkeyHybrid = " Ctrl + Shift + H ";
        Assert.Equal(["Ctrl", "Shift", "H"], vm.HotkeyHybridParts);
        Assert.Contains(nameof(vm.HotkeyHybrid), changes);
        Assert.Contains(nameof(vm.HotkeyHybridParts), changes);
    }

    private sealed class FakeHotkeys : IHotkeySettingsService
    {
        public HotkeySettings Settings { get; set; } = new();
        public int Saves { get; private set; }
        public int Registrations { get; private set; }
        public List<string> Operations { get; } = [];
        public IReadOnlyList<string> Warnings { get; init; } = [];
        public Exception? SaveError { get; init; }
        public void Save()
        {
            if (SaveError is not null) { throw SaveError; }
            Saves++; Operations.Add("save");
        }
        public IReadOnlyList<string> ApplyBindings()
        {
            Registrations++; Operations.Add("register");
            return Warnings;
        }
    }
}
