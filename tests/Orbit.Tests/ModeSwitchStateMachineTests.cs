using Orbit.Core.Abstractions;
using Orbit.Core.Domain;
using Orbit.Core.Setup;
using Orbit.Core.StateMachine;
using Orbit.Core.Strategies;
using Xunit;

namespace Orbit.Tests;

public sealed class ModeSwitchStateMachineTests
{
    private sealed class NullLogger : IAppLogger
    {
        public event Action<AppLogEntry>? EntryLogged;
        public void Log(AppLogLevel level, string category, string message, Exception? exception = null) =>
            EntryLogged?.Invoke(new AppLogEntry(DateTimeOffset.UtcNow, level, category, message, exception?.ToString()));
        public IReadOnlyList<AppLogEntry> GetRecentEntries() => Array.Empty<AppLogEntry>();
    }

    private sealed class FakeDpiProvider : IDpiBypassProvider
    {
        public bool IsEnabled { get; private set; }
        public string? ActiveStrategy { get; private set; }
        public int CleanupCalls { get; private set; }
        public Func<string, CancellationToken, Task>? OnEnable { get; set; }
        public Func<CancellationToken, Task>? OnDisable { get; set; }
        public Func<CancellationToken, Task>? OnValidate { get; set; }

        public string Name => "Zapret";
        public bool IsConfigured() => true;
        public IReadOnlyList<string> ListStrategies() => ["general.bat"];
        public string? ResolveStrategyPath(string? strategyName) => strategyName;

        public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderHealth(true, IsEnabled, IsEnabled, IsEnabled ? ServiceRuntimeState.Running : ServiceRuntimeState.Stopped, "", ActiveStrategy));

        public async Task<StrategyValidationResult> ValidateStrategyAsync(string strategyName, CancellationToken cancellationToken = default)
        {
            if (OnValidate is not null)
            {
                await OnValidate(cancellationToken);
            }
            return new StrategyValidationResult(strategyName, strategyName, true, "--wf-tcp=443", [], [], []);
        }

        public async Task EnableAsync(string strategyName, CancellationToken cancellationToken = default)
        {
            if (OnEnable is not null)
            {
                await OnEnable(strategyName, cancellationToken);
            }

            IsEnabled = true;
            ActiveStrategy = strategyName;
        }

        public async Task DisableAsync(CancellationToken cancellationToken = default)
        {
            if (OnDisable is not null)
            {
                await OnDisable(cancellationToken);
            }

            IsEnabled = false;
            ActiveStrategy = null;
        }

        public Task CleanupDriversAsync(CancellationToken cancellationToken = default)
        {
            CleanupCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeVpnProvider : IVpnProvider
    {
        public bool IsConnected { get; private set; }
        public Func<CancellationToken, Task>? OnConnect { get; set; }

        public string Name => "Happ";
        public bool IsConfigured() => true;

        public Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderHealth(true, IsConnected, IsConnected, IsConnected ? ServiceRuntimeState.Running : ServiceRuntimeState.Stopped, "", "NL-1"));

        public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
        {
            if (OnConnect is not null)
            {
                await OnConnect(cancellationToken);
            }

            IsConnected = true;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task OpenUiAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default) => Task.FromResult(IsConnected ? 42 : -1);
    }

    public static IEnumerable<object[]> ModeTransitions =>
        from previous in Enum.GetValues<OperationMode>()
        from target in Enum.GetValues<OperationMode>()
        select new object[] { previous, target };

    [Fact]
    public async Task HealthReadStartedBeforeASwitchCannotOverwriteTheCompletedMode()
    {
        using ModeSwitchStateMachine machine = new(new FakeDpiProvider(), new FakeVpnProvider(), new FakeConflictDetector(), new FakeProbe(), new NullLogger());
        SwitchStateSnapshot beforePoll = machine.Snapshot;
        Assert.True((await machine.SwitchAsync(OperationMode.Vpn, DefaultOptions())).Succeeded);
        Assert.False(machine.TrySyncObservedMode(OperationMode.Off, beforePoll));
        Assert.Equal(OperationMode.Vpn, machine.Snapshot.CurrentMode);
    }

    [Fact]
    public async Task HealthReadDuringASwitchDoesNotChangeTheTargetOrBusyState()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeVpnProvider vpn = new() { OnConnect = _ => release.Task };
        using ModeSwitchStateMachine machine = new(new FakeDpiProvider(), vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger());
        Task<SwitchResult> switching = machine.SwitchAsync(OperationMode.Vpn, DefaultOptions());
        try
        {
            SwitchStateSnapshot inFlight = machine.Snapshot;
            Assert.True(inFlight.IsBusy);
            Assert.False(machine.TrySyncObservedMode(OperationMode.Off, inFlight));
            Assert.Equal(OperationMode.Vpn, machine.Snapshot.TargetMode);
            Assert.True(machine.Snapshot.IsBusy);
        }
        finally { release.SetResult(); }
        Assert.True((await switching).Succeeded);
    }

    [Fact]
    public void FreshIdleHealthReadCanDiscoverAnExternallyStartedMode()
    {
        using ModeSwitchStateMachine machine = new(new FakeDpiProvider(), new FakeVpnProvider(), new FakeConflictDetector(), new FakeProbe(), new NullLogger());
        Assert.True(machine.TrySyncObservedMode(OperationMode.Vpn, machine.Snapshot));
        Assert.Equal(OperationMode.Vpn, machine.Snapshot.CurrentMode);
    }

    [Theory]
    [MemberData(nameof(ModeTransitions))]
    public async Task AllFourModesTransitionWithoutLeavingUnwantedProvidersActive(OperationMode previous, OperationMode target)
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);
        Assert.True((await sm.SwitchAsync(previous, DefaultOptions())).Succeeded);
        SwitchResult result = await sm.SwitchAsync(target, DefaultOptions());
        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(target, result.ResultingMode);
        Assert.Equal(target is OperationMode.Hybrid or OperationMode.Zapret, dpi.IsEnabled);
        Assert.Equal(target == OperationMode.Vpn, vpn.IsConnected);
        Assert.Equal(target == OperationMode.Hybrid, hybrid.IsActive);
    }

    [Fact]
    public async Task FailedVpnTransitionRestoresHybridRoutingAndSelectedStrategy()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);
        Assert.True((await sm.SwitchAsync(OperationMode.Hybrid, DefaultOptions() with { StrategyName = "custom.bat" })).Succeeded);
        vpn.OnConnect = _ => throw new IOException("VPN unavailable");
        SwitchResult result = await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions());
        Assert.True(result.RolledBack);
        Assert.Equal(OperationMode.Hybrid, result.ResultingMode);
        Assert.True(hybrid.IsActive);
        Assert.Equal("custom.bat", dpi.ActiveStrategy);
        Assert.False(vpn.IsConnected);
    }

    [Fact]
    public async Task FailedHybridStartRestoresPreviousVpn()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);
        Assert.True((await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions())).Succeeded);
        hybrid.OnEnable = _ => throw new IOException("Proxy unavailable");
        SwitchResult result = await sm.SwitchAsync(OperationMode.Hybrid, DefaultOptions());
        Assert.True(result.RolledBack);
        Assert.Equal(OperationMode.Vpn, result.ResultingMode);
        Assert.True(vpn.IsConnected);
        Assert.False(dpi.IsEnabled);
        Assert.False(hybrid.IsActive);
    }

    [Fact]
    public async Task SingleStrategyCheckRestoresHybridRatherThanLeavingOnlyZapret()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);
        Assert.True((await sm.SwitchAsync(OperationMode.Hybrid, DefaultOptions() with { StrategyName = "custom.bat" })).Succeeded);
        await new SingleStrategyCheck(dpi, vpn, sm).RunAsync("chosen.bat", DefaultOptions());
        Assert.Equal(OperationMode.Hybrid, sm.Snapshot.CurrentMode);
        Assert.True(hybrid.IsActive);
        Assert.Equal("custom.bat", dpi.ActiveStrategy);
    }

    private sealed class FakeConflictDetector : IConflictDetector
    {
        public Func<OperationMode, ConflictReport> Handler { get; set; } =
            _ => ConflictReport.Empty(DateTimeOffset.UtcNow);

        public Task<ConflictReport> DetectAsync(OperationMode targetMode, CancellationToken cancellationToken = default) =>
            Task.FromResult(Handler(targetMode));
    }

    private sealed class FakeProbe : IConnectivityProbe
    {
        public bool Reachable { get; set; } = true;
        public Func<CancellationToken, Task>? OnCheck { get; set; }
        public async Task<ConnectivityCheckResult> CheckAsync(IReadOnlyList<string> endpoints, TimeSpan perEndpointTimeout, CancellationToken cancellationToken = default)
        {
            if (OnCheck is not null)
            {
                await OnCheck(cancellationToken);
            }
            return new ConnectivityCheckResult(DateTimeOffset.UtcNow,
                endpoints.Select(e => new EndpointProbeResult(e, Reachable, 35, Reachable ? 204 : null, null)).ToArray());
        }
    }

    private static ModeSwitchOptions DefaultOptions(bool autoResolve = true) =>
        new("general.bat", true, true, autoResolve, true, ["https://1.1.1.1/cdn-cgi/trace"]);

    [Fact]
    public async Task SingleStrategyCheckTestsOnlySelectedStrategyAndRestoresOriginalStrategy()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        int probes = 0;
        FakeProbe probe = new() { OnCheck = _ => { probes++; return Task.CompletedTask; } };
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, new NullLogger());
        await dpi.EnableAsync("original.bat");
        List<string> enabled = [];
        dpi.OnEnable = (strategy, _) => { enabled.Add(strategy); return Task.CompletedTask; };
        SingleStrategyCheckResult result = await new SingleStrategyCheck(dpi, vpn, sm).RunAsync("chosen.bat", DefaultOptions());
        Assert.Equal("chosen.bat", result.Strategy);
        Assert.Collection(enabled, strategy => Assert.Equal("chosen.bat", strategy), strategy => Assert.Equal("original.bat", strategy));
        Assert.Equal(1, probes);
        Assert.Equal("original.bat", dpi.ActiveStrategy);
    }

    [Fact]
    public async Task SingleStrategyCheckReportsUnreachableAddressesWithoutFailingOrTryingOtherStrategies()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        List<string> enabled = [];
        dpi.OnEnable = (strategy, _) => { enabled.Add(strategy); return Task.CompletedTask; };
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe { Reachable = false }, new NullLogger());
        SingleStrategyCheckResult result = await new SingleStrategyCheck(dpi, vpn, sm).RunAsync("chosen.bat", DefaultOptions());
        Assert.Equal(0, result.Connectivity!.ReachableCount);
        Assert.Contains("не доказывает", result.Summary, StringComparison.Ordinal);
        Assert.Equal("chosen.bat", Assert.Single(enabled));
        Assert.False(dpi.IsEnabled);
        Assert.Equal(OperationMode.Off, sm.Snapshot.CurrentMode);
    }

    [Fact]
    public async Task CancellingSingleStrategyCheckRestoresPreviouslyActiveVpn()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        using CancellationTokenSource cts = new();
        FakeProbe probe = new() { OnCheck = _ => { cts.Cancel(); return Task.CompletedTask; } };
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, new NullLogger());
        await vpn.ConnectAsync(true, true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new SingleStrategyCheck(dpi, vpn, sm).RunAsync("chosen.bat", DefaultOptions(), cts.Token));
        Assert.True(vpn.IsConnected);
        Assert.False(dpi.IsEnabled);
        Assert.Equal(OperationMode.Vpn, sm.Snapshot.CurrentMode);
    }

    [Fact]
    public async Task SwitchAsync_RollsBackToPreviousMode_WhenTargetEnableFails()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger());

        // First switch to Zapret successfully
        SwitchResult r1 = await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());
        Assert.True(r1.Succeeded);
        Assert.True(dpi.IsEnabled);

        // Now make VPN Connect fail -> should disable Zapret, fail VPN, and ROLL BACK to Zapret!
        vpn.OnConnect = _ => throw new TimeoutException("Happ timeout");

        SwitchResult r2 = await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions());
        Assert.False(r2.Succeeded);
        Assert.True(r2.RolledBack);
        Assert.Equal(OperationMode.Zapret, r2.ResultingMode);
        Assert.True(dpi.IsEnabled);
        Assert.False(vpn.IsConnected);
    }

    [Fact]
    public async Task SwitchAsync_CancelsInFlightSwitch_WhenNewRequestArrives_PreventingRaces()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        TaskCompletionSource vpnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        vpn.OnConnect = async ct =>
        {
            vpnStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        };

        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger());

        // Kick off slow VPN switch
        Task<SwitchResult> firstSwitch = sm.SwitchAsync(OperationMode.Vpn, DefaultOptions());
        await vpnStarted.Task;

        // While VPN is stuck connecting, user clicks Zapret -> cancels VPN switch and activates Zapret cleanly!
        SwitchResult secondSwitch = await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());
        SwitchResult firstResult = await firstSwitch;

        Assert.True(firstResult.WasCancelled);
        Assert.True(secondSwitch.Succeeded);
        Assert.Equal(OperationMode.Zapret, sm.Snapshot.CurrentMode);
        Assert.True(dpi.IsEnabled);
        Assert.False(vpn.IsConnected);
    }

    [Fact]
    public async Task SwitchAsync_AutoResolvesWinDivertConflict_WhenEnabled()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        int detectCalls = 0;

        FakeConflictDetector detector = new()
        {
            Handler = mode =>
            {
                detectCalls++;
                if (mode == OperationMode.Vpn && detectCalls == 1)
                {
                    return new ConflictReport(DateTimeOffset.UtcNow,
                    [
                        new ConflictItem("WINDIVERT_ACTIVE", "WinDivert", "WinDivert driver active", ConflictSeverity.Blocking, CanAutoResolve: true)
                    ]);
                }

                return ConflictReport.Empty(DateTimeOffset.UtcNow);
            }
        };

        using ModeSwitchStateMachine sm = new(dpi, vpn, detector, new FakeProbe(), new NullLogger());
        SwitchResult res = await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions(autoResolve: true));

        Assert.True(res.Succeeded);
        Assert.Equal(1, dpi.CleanupCalls);
        Assert.Equal(2, detectCalls);
        Assert.True(vpn.IsConnected);
    }

    [Fact]
    public async Task SwitchAsync_BlocksWhenNonResolvableConflictExists()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeConflictDetector detector = new()
        {
            Handler = _ => new ConflictReport(DateTimeOffset.UtcNow,
            [
                new ConflictItem("COMPETING_DPI_SERVICE", "GoodbyeDPI", "GoodbyeDPI is running", ConflictSeverity.Blocking, CanAutoResolve: false)
            ])
        };

        using ModeSwitchStateMachine sm = new(dpi, vpn, detector, new FakeProbe(), new NullLogger());
        SwitchResult res = await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions(autoResolve: true));

        Assert.False(res.Succeeded);
        Assert.False(dpi.IsEnabled);
        Assert.Contains("GoodbyeDPI", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SwitchAsync_RestoresStrategy_WhenReplacementStopsOldServiceAndFails()
    {
        FakeDpiProvider dpi = new();
        using ModeSwitchStateMachine sm = new(dpi, new FakeVpnProvider(), new FakeConflictDetector(), new FakeProbe(), new NullLogger());
        await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());
        dpi.OnEnable = async (strategy, ct) =>
        {
            if (strategy == "bad.bat")
            {
                await dpi.DisableAsync(ct);
                throw new IOException("New service exited");
            }
        };

        SwitchResult result = await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions() with { StrategyName = "bad.bat" });

        Assert.False(result.Succeeded);
        Assert.True(result.RolledBack);
        Assert.Equal(OperationMode.Zapret, result.ResultingMode);
        Assert.Equal("general.bat", dpi.ActiveStrategy);
        Assert.False(sm.Snapshot.IsBusy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchAsync_RecoversFromPartiallyCompletedStop(bool cancel)
    {
        FakeDpiProvider dpi = new();
        using ModeSwitchStateMachine sm = new(dpi, new FakeVpnProvider(), new FakeConflictDetector(), new FakeProbe(), new NullLogger());
        await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());
        using CancellationTokenSource cts = new();
        dpi.OnDisable = async ct =>
        {
            dpi.OnDisable = null;
            await dpi.DisableAsync(ct);
            if (cancel)
            {
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            throw new IOException("Connection lost after stopping");
        };

        SwitchResult result = await sm.SwitchAsync(OperationMode.Off, DefaultOptions(), cts.Token);

        Assert.False(result.Succeeded);
        Assert.Equal(cancel, result.WasCancelled);
        Assert.True(result.RolledBack);
        Assert.True(dpi.IsEnabled);
        Assert.False(sm.Snapshot.IsBusy);
        Assert.True((await sm.SwitchAsync(OperationMode.Off, DefaultOptions())).Succeeded);
    }

    [Fact]
    public async Task SwitchAsync_CompletesFaulted_WhenConflictDetectionThrows()
    {
        FakeConflictDetector detector = new() { Handler = _ => throw new IOException("SCM unavailable") };
        using ModeSwitchStateMachine sm = new(new FakeDpiProvider(), new FakeVpnProvider(), detector, new FakeProbe(), new NullLogger());

        SwitchResult result = await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());

        Assert.False(result.Succeeded);
        Assert.False(sm.Snapshot.IsBusy);
        Assert.Equal(SwitchPhase.Faulted, sm.Snapshot.Phase);
        detector.Handler = _ => ConflictReport.Empty(DateTimeOffset.UtcNow);
        Assert.True((await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions())).Succeeded);
    }

    [Fact]
    public async Task SwitchAsync_RollsBack_WhenHealthProbeThrowsAfterActivation()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeProbe probe = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, new NullLogger());
        await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());
        probe.OnCheck = _ => throw new IOException("Probe failed");

        SwitchResult result = await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions());

        Assert.True(result.RolledBack);
        Assert.True(dpi.IsEnabled);
        Assert.False(vpn.IsConnected);
        Assert.False(sm.Snapshot.IsBusy);
    }

    [Fact]
    public async Task AutoSelect_DisconnectsVpnBeforeTesting_AndUpdatesMode()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeProbe probe = new();
        NullLogger logger = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, logger);
        await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions());
        dpi.OnEnable = (_, _) =>
        {
            Assert.False(vpn.IsConnected);
            return Task.CompletedTask;
        };

        StrategyAutoSelectResult result = await sm.AutoSelectStrategyAsync(new StrategyAutoSelector(dpi, probe, logger),
            DefaultOptions(), stabilizeDelay: TimeSpan.Zero);

        Assert.True(result.FoundWorkingStrategy);
        Assert.Equal(OperationMode.Zapret, sm.Snapshot.CurrentMode);
        Assert.False(sm.Snapshot.IsBusy);
        Assert.False(vpn.IsConnected);
        Assert.True(dpi.IsEnabled);
    }

    [Theory]
    [InlineData(OperationMode.Off)]
    [InlineData(OperationMode.Vpn)]
    [InlineData(OperationMode.Zapret)]
    public async Task AutoSelect_CancelDuringValidation_RestoresActualOriginalMode(OperationMode originalMode)
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeProbe probe = new();
        NullLogger logger = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, logger);
        await sm.SwitchAsync(originalMode, DefaultOptions());
        using CancellationTokenSource cts = new();
        dpi.OnValidate = ct =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        StrategyAutoSelectResult result = await sm.AutoSelectStrategyAsync(new StrategyAutoSelector(dpi, probe, logger),
            DefaultOptions(), stabilizeDelay: TimeSpan.Zero, cancellationToken: cts.Token);

        Assert.True(result.WasCancelled);
        Assert.Equal(originalMode, sm.Snapshot.CurrentMode);
        Assert.Equal(originalMode == OperationMode.Vpn, vpn.IsConnected);
        Assert.Equal(originalMode == OperationMode.Zapret, dpi.IsEnabled);
        Assert.False(sm.Snapshot.IsBusy);
    }

    [Fact]
    public async Task SwitchAsync_WaitsForCancelledAutoSelectBeforeApplyingLatestMode()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeProbe probe = new();
        NullLogger logger = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, logger);
        TaskCompletionSource probing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.OnCheck = async ct =>
        {
            probing.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        Task<StrategyAutoSelectResult> selection = sm.AutoSelectStrategyAsync(new StrategyAutoSelector(dpi, probe, logger),
            DefaultOptions(), stabilizeDelay: TimeSpan.Zero);
        await probing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        SwitchResult result = await sm.SwitchAsync(OperationMode.Off, DefaultOptions());
        StrategyAutoSelectResult selected = await selection;

        Assert.True(selected.WasCancelled);
        Assert.True(result.Succeeded);
        Assert.False(dpi.IsEnabled);
        Assert.False(vpn.IsConnected);
        Assert.Equal(OperationMode.Off, sm.Snapshot.CurrentMode);
    }

    [Theory]
    [InlineData(OperationMode.Off)]
    [InlineData(OperationMode.Vpn)]
    public async Task AutoSelect_NoWorkingCandidate_RestoresOriginalMode(OperationMode originalMode)
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeProbe probe = new();
        NullLogger logger = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), probe, logger);
        await sm.SwitchAsync(originalMode, DefaultOptions());
        probe.Reachable = false;

        StrategyAutoSelectResult result = await sm.AutoSelectStrategyAsync(new StrategyAutoSelector(dpi, probe, logger),
            DefaultOptions(), stabilizeDelay: TimeSpan.Zero);

        Assert.False(result.FoundWorkingStrategy);
        Assert.False(result.WasCancelled);
        Assert.Equal(originalMode, sm.Snapshot.CurrentMode);
        Assert.False(dpi.IsEnabled);
        Assert.Equal(originalMode == OperationMode.Vpn, vpn.IsConnected);
        Assert.False(sm.Snapshot.IsBusy);
    }

    private sealed class FakeHybridProvider : IHybridRoutingProvider
    {
        public bool IsActive { get; private set; }
        public string StatusText => IsActive ? "active" : "off";
        public ProxyEndpointInfo? ActiveEndpoint { get; private set; }
        public Func<CancellationToken, Task>? OnEnable { get; set; }

        public async Task EnableAsync(CancellationToken cancellationToken = default)
        {
            if (OnEnable is not null)
            {
                await OnEnable(cancellationToken);
            }

            IsActive = true;
            ActiveEndpoint = new ProxyEndpointInfo("127.0.0.1", 10808, 10808, "FakeProxy");
        }

        public Task DisableAsync(CancellationToken cancellationToken = default)
        {
            IsActive = false;
            ActiveEndpoint = null;
            return Task.CompletedTask;
        }

        public Task RefreshRulesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task Switch_ToHybrid_FromVpn_DisconnectsVpnAndEnablesZapretPlusHybrid()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);

        await sm.SwitchAsync(OperationMode.Vpn, DefaultOptions());
        Assert.True(vpn.IsConnected);

        SwitchResult res = await sm.SwitchAsync(OperationMode.Hybrid, DefaultOptions());

        Assert.True(res.Succeeded);
        Assert.Equal(OperationMode.Hybrid, sm.Snapshot.CurrentMode);
        Assert.False(vpn.IsConnected);
        Assert.True(dpi.IsEnabled);
        Assert.True(hybrid.IsActive);
    }

    [Fact]
    public async Task Switch_FromHybridToZapret_DisablesHybridWhileKeepingZapret()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new();
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);

        await sm.SwitchAsync(OperationMode.Hybrid, DefaultOptions());
        Assert.True(hybrid.IsActive);

        SwitchResult res = await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions());

        Assert.True(res.Succeeded);
        Assert.Equal(OperationMode.Zapret, sm.Snapshot.CurrentMode);
        Assert.False(hybrid.IsActive);
        Assert.True(dpi.IsEnabled);
    }

    [Fact]
    public async Task Switch_ToHybrid_RollsBackToZapretWhenHybridFails()
    {
        FakeDpiProvider dpi = new();
        FakeVpnProvider vpn = new();
        FakeHybridProvider hybrid = new()
        {
            OnEnable = _ => throw new InvalidOperationException("Proxy port unreachable")
        };
        using ModeSwitchStateMachine sm = new(dpi, vpn, new FakeConflictDetector(), new FakeProbe(), new NullLogger(), hybrid);

        await sm.SwitchAsync(OperationMode.Zapret, DefaultOptions() with { StrategyName = "alt.bat" });

        SwitchResult res = await sm.SwitchAsync(OperationMode.Hybrid, DefaultOptions());

        Assert.False(res.Succeeded);
        Assert.True(res.RolledBack);
        Assert.Equal(OperationMode.Zapret, res.ResultingMode);
        Assert.True(dpi.IsEnabled);
        Assert.Equal("alt.bat", dpi.ActiveStrategy);
        Assert.False(hybrid.IsActive);
    }
}
