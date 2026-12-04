using Orbit.Core.Updates;
using Orbit.UI.ViewModels;
using Xunit;

namespace Orbit.UiTests;

public sealed class UpdatesViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedChannelDiscardsInflightCheck(bool checkAll)
    {
        MemoryServices services = new();
        services.Settings.IncludePrereleaseUpdates = false;
        TaskCompletionSource<ReleaseCheckResult> response = new();
        services.CheckApp = (_, _) => response.Task;
        using UpdatesViewModel vm = new(services, new FakeHost(), new ImmediateDispatcher());
        Task check = checkAll ? vm.CheckAllUpdatesCommand.ExecuteAsync() : vm.CheckAppUpdatesAsync(true);
        vm.IncludePrereleaseUpdates = true;
        string status = vm.AppUpdateStatus;
        response.SetResult(MemoryServices.Release(false));
        await check;
        Assert.False(vm.HasAppUpdate);
        Assert.Equal(status, vm.AppUpdateStatus);
        Assert.DoesNotContain("app-stable", services.Settings.UpdateCache.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationPreventsInstallerEvenWhenDownloadIgnoresToken(bool dispose)
    {
        MemoryServices services = new();
        FakeHost host = new();
        using UpdatesViewModel vm = new(services, host, new ImmediateDispatcher());
        await vm.CheckAppUpdatesAsync(true);
        Assert.True(vm.HasAppUpdate);
        TaskCompletionSource<SelfUpdateStageResult> response = new();
        services.Stage = _ => response.Task;
        Task install = vm.ApplySelfUpdateCommand.ExecuteAsync();
        Assert.True(vm.IsDownloadingAppUpdate);
        if (dispose) { vm.Dispose(); } else { vm.CancelAppUpdateCommand.Execute(null); }
        response.SetResult(new(true, "fake.exe", new string('a', 64), null));
        await install;
        Assert.Equal(0, services.Installs);
        Assert.False(vm.IsUpdatingApp);
        Assert.False(vm.IsDownloadingAppUpdate);
        Assert.Empty(host.LastError);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task ActivityStartingDuringDownloadPreventsHandoff(bool busy, bool autoSelect, bool setup)
    {
        MemoryServices services = new();
        FakeHost host = new();
        using UpdatesViewModel vm = new(services, host, new ImmediateDispatcher());
        await vm.CheckAppUpdatesAsync(true);
        TaskCompletionSource<SelfUpdateStageResult> response = new();
        services.Stage = _ => response.Task;
        Task install = vm.ApplySelfUpdateCommand.ExecuteAsync();
        host.IsBusy = busy; host.IsAutoSelecting = autoSelect; services.IsSetupInProgress = setup;
        response.SetResult(new(true, "fake.exe", new string('a', 64), null));
        await install;
        Assert.Equal(0, services.Installs);
        Assert.False(vm.IsUpdatingApp);
    }

    [Fact]
    public async Task HandoffRestoresFlagsAndRetainsProfile()
    {
        MemoryServices services = new();
        services.Settings.ZapretPath = "custom-build";
        FakeHost host = new();
        using UpdatesViewModel vm = new(services, host, new ImmediateDispatcher());
        await vm.CheckAppUpdatesAsync(true);
        host.IsBusy = true;
        Assert.False(vm.ApplySelfUpdateCommand.CanExecute(null));
        host.IsBusy = false;
        await vm.ApplySelfUpdateCommand.ExecuteAsync();
        Assert.Equal(1, services.Installs);
        Assert.Equal("custom-build", services.Settings.ZapretPath);
        Assert.False(vm.IsUpdatingApp);
        Assert.False(vm.IsDownloadingAppUpdate);
        Assert.Equal("Fake install finished", vm.AppUpdateStatus);
    }
}
