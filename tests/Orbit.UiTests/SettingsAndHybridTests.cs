using System.Text.Json;
using Orbit.Core.Configuration;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;
using Xunit;

namespace Orbit.UiTests;

public sealed class SettingsAndHybridTests
{
    [Fact]
    public void LoadAndReloadHaveNoWriteOrLaunchSideEffects()
    {
        MemoryServices services = new();
        FakeHost host = new();
        ImmediateDispatcher ui = new();
        using UpdatesViewModel updates = new(services, host, ui);
        using SettingsViewModel settings = new(services, updates, host, ui);
        using HybridViewModel hybrid = new(services, host, ui);
        settings.LoadFromSettings(); hybrid.LoadFromSettings();
        Assert.Equal(0, services.Saves);
        Assert.Equal(0, services.AutostartWrites);
        Assert.Equal(0, services.RuleRefreshes);
        Assert.Equal(0, services.Launches);
    }

    [Fact]
    public async Task EditorsUseCurrentProfileAndPreserveUnknownFields()
    {
        MemoryServices services = new();
        AppSettings previous = services.Settings;
        FakeHost host = new();
        ImmediateDispatcher ui = new();
        using UpdatesViewModel updates = new(services, host, ui);
        using SettingsViewModel settings = new(services, updates, host, ui);
        using HybridViewModel hybrid = new(services, host, ui);
        JsonElement unknown = JsonSerializer.SerializeToElement(new { custom = "preserved" });
        services.Settings = new() { AdditionalSettings = new() { ["future"] = unknown }, Hybrid = new() { AdditionalSettings = new() { ["future"] = unknown } } };
        settings.LoadFromSettings(); hybrid.LoadFromSettings();
        settings.ZapretPath = @"C:\custom-zapret";
        hybrid.HybridCustomDomainsText = "EXAMPLE.COM; example.com; test.net";
        hybrid.HybridAppsText = "browser.exe; BROWSER.EXE; tool.exe";
        await hybrid.ApplyHybridSettingsCommand.ExecuteAsync();
        Assert.Equal(@"C:\custom-zapret", services.Settings.ZapretPath);
        Assert.Equal(["example.com", "test.net"], services.Settings.Hybrid.CustomProxyDomains);
        Assert.Equal(["browser.exe", "tool.exe"], services.Settings.Hybrid.ProxyAppExecutables);
        Assert.Equal(unknown, services.Settings.AdditionalSettings!["future"]);
        Assert.Equal(unknown, services.Settings.Hybrid.AdditionalSettings!["future"]);
        Assert.Empty(previous.ZapretPath);
        Assert.Empty(previous.Hybrid.CustomProxyDomains);
        Assert.Equal(1, services.RuleRefreshes);
        Assert.Equal(0, services.Launches);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("invalid")]
    public async Task InvalidPortRetainsExistingEndpoint(string invalid)
    {
        MemoryServices services = new();
        services.Settings.Hybrid.CustomProxySocksPort = 12345;
        using HybridViewModel vm = new(services, new FakeHost(), new ImmediateDispatcher());
        vm.HybridCustomProxyPort = invalid;
        Assert.Equal(0, services.Saves);
        await vm.ApplyHybridSettingsCommand.ExecuteAsync();
        Assert.Equal(12345, services.Settings.Hybrid.CustomProxySocksPort);
        Assert.Equal("12345", vm.HybridCustomProxyPort);
    }

    [Fact]
    public void AutostartFailureRestoresDisplayedState()
    {
        MemoryServices services = new() { AutostartError = new IOException("fake autostart error") };
        FakeHost host = new();
        ImmediateDispatcher ui = new();
        using UpdatesViewModel updates = new(services, host, ui);
        using SettingsViewModel vm = new(services, updates, host, ui);
        vm.AutoStart = true;
        Assert.False(vm.AutoStart);
        Assert.Contains("fake autostart error", host.LastError, StringComparison.Ordinal);
        Assert.Equal(1, services.AutostartWrites);
        Assert.Equal(0, services.Saves);
        Assert.Equal(0, host.Saved);
    }

    [Fact]
    public async Task DiscoveryAfterDisposeCannotChangeProfileOrRaiseEvents()
    {
        MemoryServices services = new();
        TaskCompletionSource<DetectedComponentPaths> response = new();
        services.Discover = _ => response.Task;
        FakeHost host = new();
        ImmediateDispatcher ui = new();
        using UpdatesViewModel updates = new(services, host, ui);
        using SettingsViewModel vm = new(services, updates, host, ui);
        int events = 0;
        vm.ProxyToolDiscovered += (_, _) => events++;
        Task discover = vm.AutoDetectWizardCommand.ExecuteAsync();
        vm.Dispose();
        response.SetResult(new("found", "found", "found", "found", "found", "found", "found", "found", "found"));
        await discover;
        Assert.Equal(0, services.Saves);
        Assert.Equal(0, events);
        Assert.Empty(services.Settings.ZapretPath);
    }

    [Fact]
    public async Task SharedHostBlocksSetupWhileUpdateIsStaged()
    {
        MemoryServices services = new();
        FakeHost host = new();
        ImmediateDispatcher ui = new();
        using UpdatesViewModel updates = new(services, host, ui);
        using SettingsViewModel settings = new(services, updates, host, ui);
        int notifications = 0;
        settings.OpenSetupCommand.CanExecuteChanged += (_, _) => notifications++;
        host.OnActivity = () => { host.IsUpdatingApp = updates.IsUpdatingApp; settings.RefreshCommandStates(); };
        await updates.CheckAppUpdatesAsync(true);
        TaskCompletionSource<Orbit.Core.Updates.SelfUpdateStageResult> response = new();
        services.Stage = _ => response.Task;
        Task update = updates.ApplySelfUpdateCommand.ExecuteAsync();
        Assert.False(settings.OpenSetupCommand.CanExecute(null));
        updates.CancelAppUpdateCommand.Execute(null);
        response.SetResult(new(true, "fake.exe", new string('a', 64), null));
        await update;
        Assert.True(settings.OpenSetupCommand.CanExecute(null));
        Assert.True(notifications >= 2);
        Assert.Same(updates, settings.Updates);
    }

    [Fact]
    public void TelegramWithoutEndpointDoesNotLaunchAnything()
    {
        MemoryServices services = new() { PreviewEndpoint = null };
        FakeHost host = new();
        using HybridViewModel vm = new(services, host, new ImmediateDispatcher());
        vm.OpenTelegramWithProxyCommand.Execute(null);
        Assert.Equal(0, services.Launches);
        Assert.NotEmpty(host.LastError);
    }
}
