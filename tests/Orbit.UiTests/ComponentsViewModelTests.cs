using Orbit.Core.Domain;
using Orbit.Core.Strategies;
using Orbit.UI.ViewModels;
using Xunit;

namespace Orbit.UiTests;

public sealed class ComponentsViewModelTests
{
    [Fact]
    public async Task OlderValidationCannotOverwriteNewSelection()
    {
        MemoryServices services = new();
        TaskCompletionSource<StrategyValidationResult> old = new();
        services.Validate = (name, _) => name == "a.bat" ? old.Task : Task.FromResult(MemoryServices.Validation(name, true));
        FakeHost host = new();
        using DiagnosticsViewModel diagnostics = new(services, host, new ImmediateDispatcher());
        using ComponentsViewModel vm = new(services, diagnostics, host, new ImmediateDispatcher());
        vm.SelectedStrategy = "a.bat";
        Task first = vm.ValidateSelectedStrategySilentAsync();
        vm.SelectedStrategy = "b.bat";
        await vm.ValidateSelectedStrategySilentAsync();
        old.SetResult(MemoryServices.Validation("a.bat", false));
        await first;
        Assert.True(vm.IsStrategyValid);
        Assert.Equal("b.bat", services.Settings.Strategy);
    }

    [Theory]
    [InlineData(OperationMode.Zapret, false, 1)]
    [InlineData(OperationMode.Zapret, true, 0)]
    [InlineData(OperationMode.Vpn, false, 0)]
    public void SelectionRestartsOnlyIdleZapret(OperationMode mode, bool busy, int switches)
    {
        MemoryServices services = new();
        FakeHost host = new() { CurrentMode = mode, IsBusy = busy };
        using DiagnosticsViewModel diagnostics = new(services, host, new ImmediateDispatcher());
        using ComponentsViewModel vm = new(services, diagnostics, host, new ImmediateDispatcher());
        vm.SelectedStrategy = "b.bat";
        Assert.Equal(switches, host.Switches.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledAutoSelectCannotSaveLateWinningStrategy(bool dispose)
    {
        MemoryServices services = new();
        services.Settings.Strategy = "a.bat";
        TaskCompletionSource<StrategyAutoSelectResult> response = new();
        services.Select = (_, _, _) => response.Task;
        FakeHost host = new();
        using DiagnosticsViewModel diagnostics = new(services, host, new ImmediateDispatcher());
        using ComponentsViewModel vm = new(services, diagnostics, host, new ImmediateDispatcher());
        Task select = vm.AutoSelectStrategyCommand.ExecuteAsync();
        Assert.True(vm.IsAutoSelecting);
        if (dispose) { vm.Dispose(); } else { vm.CancelAutoSelectCommand.Execute(null); }
        response.SetResult(new(true, "b.bat", [], false));
        await select;
        Assert.Equal("a.bat", services.Settings.Strategy);
        Assert.Equal(0, services.Saves);
        Assert.False(vm.IsAutoSelecting);
        Assert.Empty(host.LastError);
    }
}
