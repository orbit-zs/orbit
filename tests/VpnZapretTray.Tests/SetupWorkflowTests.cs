using VpnZapretTray.Core.Setup;
using Xunit;

namespace VpnZapretTray.Tests;

public sealed class SetupWorkflowTests
{
    private sealed class Actions : ISetupActions
    {
        public SetupDiscovery Discovery { get; set; } = new("", "", "", false, false, false);
        public SetupReadiness Readiness { get; set; } = new(true, true, "Ready");
        public bool Prepared { get; private set; }
        public SetupSelection? PreparedSelection { get; private set; }
        public bool Saved { get; private set; }
        public bool Inspected { get; private set; }
        public Func<CancellationToken, Task>? OnPrepare { get; set; }
        public Func<CancellationToken, Task>? OnInspect { get; set; }
        public Task<SetupDiscovery> DiscoverAsync(CancellationToken ct) => Task.FromResult(Discovery);
        public async Task PrepareAsync(SetupSelection selection, CancellationToken ct)
        {
            Prepared = true;
            PreparedSelection = selection;
            if (OnPrepare is not null) { await OnPrepare(ct); }
        }
        public async Task<SetupReadiness> InspectAsync(SetupSelection selection, CancellationToken ct)
        {
            Inspected = true;
            if (OnInspect is not null) { await OnInspect(ct); }
            return Readiness;
        }
        public void SaveCompleted(SetupSelection selection) => Saved = true;
    }

    [Fact]
    public async Task SelectedOldFolderIsPassedToPreparationWithoutChangingSourceChoice()
    {
        Actions actions = new() { Discovery = new("old-custom-zapret", "", "", false, true, false) };
        await new SetupWorkflow(actions).RunAsync(new(true, false, UseExistingZapret: true));
        Assert.True(actions.PreparedSelection!.UseExistingZapret);
        Assert.True(actions.Saved);
    }

    [Fact]
    public async Task MissingSelectedFolderDoesNotFallBackToOfficialDownload()
    {
        Actions actions = new();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SetupWorkflow(actions).RunAsync(new(true, false, UseExistingZapret: true)));
        Assert.False(actions.Prepared);
    }

    [Fact]
    public async Task ZapretOnlyDoesNotRequireVpnAndPreparesMissingRuntime()
    {
        Actions actions = new();
        await new SetupWorkflow(actions).RunAsync(new(true, false));
        Assert.True(actions.Prepared);
        Assert.True(actions.Saved);
    }

    [Fact]
    public async Task ExistingTrustedInstallationSkipsElevatedPreparation()
    {
        Actions actions = new() { Discovery = new("zapret", "", "", true, true, false) };
        await new SetupWorkflow(actions).RunAsync(new(true, false));
        Assert.False(actions.Prepared);
        Assert.True(actions.Saved);
    }

    [Fact]
    public async Task VpnOnlyDoesNotRequireZapret()
    {
        Actions actions = new() { Discovery = new("", "happ.exe", "", false, true, true) };
        await new SetupWorkflow(actions).RunAsync(new(false, true));
        Assert.False(actions.Prepared);
        Assert.True(actions.Saved);
    }

    [Fact]
    public async Task MissingSelectedVpnFailsBeforeInstallation()
    {
        Actions actions = new();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SetupWorkflow(actions).RunAsync(new(true, true)));
        Assert.False(actions.Prepared);
        Assert.False(actions.Saved);
    }

    [Fact]
    public async Task EmptySelectionFailsWithoutChangingMachine()
    {
        Actions actions = new();
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SetupWorkflow(actions).RunAsync(new(false, false)));
        Assert.False(actions.Prepared);
        Assert.False(actions.Inspected);
        Assert.False(actions.Saved);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task BothSelectedComponentsMustBePrepared(bool zapret, bool vpn)
    {
        Actions actions = new()
        {
            Discovery = new("zapret", "happ", "", true, true, true),
            Readiness = new(zapret, vpn, "Component missing")
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SetupWorkflow(actions).RunAsync(new(true, true)));
        Assert.False(actions.Saved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationDuringPreparationOrInspectionNeverMarksCompleted(bool duringPreparation)
    {
        using CancellationTokenSource cts = new();
        Actions actions = new();
        Func<CancellationToken, Task> cancel = _ => { cts.Cancel(); return Task.CompletedTask; };
        if (duringPreparation) { actions.OnPrepare = cancel; } else { actions.OnInspect = cancel; }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SetupWorkflow(actions).RunAsync(new(true, false), ct: cts.Token));
        Assert.False(actions.Saved);
        Assert.Equal(!duringPreparation, actions.Inspected);
    }

    [Fact]
    public async Task FailedPreparationNeverInspectsOrSaves()
    {
        Actions actions = new() { OnPrepare = _ => throw new IOException("Checksum mismatch") };
        await Assert.ThrowsAsync<IOException>(() => new SetupWorkflow(actions).RunAsync(new(true, false)));
        Assert.False(actions.Inspected);
        Assert.False(actions.Saved);
    }
}
