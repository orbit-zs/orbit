using Orbit.Core.Abstractions;
using Orbit.Core.Domain;
using Orbit.Core.Strategies;

namespace Orbit.Core.StateMachine;

public sealed record ModeSwitchOptions(
    string? StrategyName,
    bool AutoConnectHapp,
    bool HideHappWindow,
    bool AutoResolveConflicts,
    bool VerifyConnectivity,
    IReadOnlyList<string> ConnectivityEndpoints,
    TimeSpan? ConnectivityTimeout = null);

/// <summary>
/// Thread-safe finite state machine managing mutually exclusive transitions between Off, Zapret, and VPN.
/// Guarantees serialization (no races), cooperative cancellation, conflict detection (WinDivert/TUN),
/// post-switch health verification, and automatic rollback to the prior mode on failure.
/// </summary>
public sealed class ModeSwitchStateMachine : IDisposable
{
    private readonly IDpiBypassProvider _dpiProvider;
    private readonly IVpnProvider _vpnProvider;
    private readonly IHybridRoutingProvider? _hybridProvider;
    private readonly IConflictDetector _conflictDetector;
    private readonly IConnectivityProbe _connectivityProbe;
    private readonly IAppLogger _logger;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _ctsLock = new();
    private CancellationTokenSource? _activeSwitchCts;

    private SwitchStateSnapshot _snapshot = new(
        OperationMode.Off,
        TargetMode: null,
        SwitchPhase.Idle,
        IsBusy: false,
        StatusMessage: "Idle",
        LastError: null,
        LastConflictReport: null,
        LastConnectivity: null);

    public ModeSwitchStateMachine(
        IDpiBypassProvider dpiProvider,
        IVpnProvider vpnProvider,
        IConflictDetector conflictDetector,
        IConnectivityProbe connectivityProbe,
        IAppLogger logger,
        IHybridRoutingProvider? hybridProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dpiProvider);
        ArgumentNullException.ThrowIfNull(vpnProvider);
        ArgumentNullException.ThrowIfNull(conflictDetector);
        ArgumentNullException.ThrowIfNull(connectivityProbe);
        ArgumentNullException.ThrowIfNull(logger);

        _dpiProvider = dpiProvider;
        _vpnProvider = vpnProvider;
        _hybridProvider = hybridProvider;
        _conflictDetector = conflictDetector;
        _connectivityProbe = connectivityProbe;
        _logger = logger;
    }

    public SwitchStateSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public event Action<SwitchStateSnapshot>? StateChanged;

    public void SyncObservedMode(OperationMode observedMode)
    {
        _ = TrySyncObservedMode(observedMode, Snapshot);
    }

    public bool TrySyncObservedMode(OperationMode observedMode, SwitchStateSnapshot expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (expected.IsBusy || !_gate.Wait(0)) { return false; }
        try
        {
            if (!ReferenceEquals(expected, Snapshot)) { return false; }
            if (expected.CurrentMode != observedMode)
            {
                UpdateSnapshot(expected with { CurrentMode = observedMode, Phase = SwitchPhase.Idle });
            }
            return true;
        }
        finally { _gate.Release(); }
    }

    public void CancelCurrentSwitch()
    {
        lock (_ctsLock)
        {
            try
            {
                _activeSwitchCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished
            }
        }
    }

    public async Task<SwitchResult> SwitchAsync(
        OperationMode targetMode,
        ModeSwitchOptions options,
        CancellationToken externalCancellation = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        using CancellationTokenSource linkedCts = BeginOperation(externalCancellation);
        CancellationToken ct = linkedCts.Token;
        await _gate.WaitAsync(CancellationToken.None);
        OperationMode previousMode = _snapshot.CurrentMode;
        string? previousStrategy = null;
        bool providersMayHaveChanged = false;
        bool targetAttempted = false;
        ConflictReport? conflicts = null;

        try
        {
            ct.ThrowIfCancellationRequested();
            UpdateSnapshot(_snapshot with
            {
                TargetMode = targetMode,
                Phase = SwitchPhase.CheckingConflicts,
                IsBusy = true,
                StatusMessage = "Checking conflicts...",
                LastError = null,
                LastConflictReport = null
            });

            previousStrategy = await ReadPreviousStrategyAsync(previousMode, ct);
            conflicts = targetMode == OperationMode.Off
                ? ConflictReport.Empty(DateTimeOffset.UtcNow)
                : await _conflictDetector.DetectAsync(targetMode, ct);
            if (conflicts.HasBlockingConflicts && options.AutoResolveConflicts &&
                conflicts.Items.Where(c => c.Severity == ConflictSeverity.Blocking).All(c => c.CanAutoResolve))
            {
                providersMayHaveChanged = true;
                await ResolveConflictsAsync(targetMode, ct);
                conflicts = await _conflictDetector.DetectAsync(targetMode, ct);
            }

            if (conflicts.HasBlockingConflicts)
            {
                throw new InvalidOperationException(string.Join("; ", conflicts.Items
                    .Where(c => c.Severity == ConflictSeverity.Blocking).Select(c => c.Description)));
            }

            UpdateSnapshot(_snapshot with
            {
                Phase = SwitchPhase.DisablingPrevious,
                StatusMessage = "Stopping previous mode...",
                LastConflictReport = conflicts
            });
            // Mark before awaiting: stopping a provider can change it and then throw.
            providersMayHaveChanged = true;
            if (targetMode != OperationMode.Hybrid && _hybridProvider is not null)
            {
                await _hybridProvider.DisableAsync(ct);
            }
            if (targetMode != OperationMode.Vpn)
            {
                await _vpnProvider.DisconnectAsync(ct);
            }
            if (targetMode is not OperationMode.Zapret and not OperationMode.Hybrid)
            {
                await _dpiProvider.DisableAsync(ct);
            }

            UpdateSnapshot(_snapshot with
            {
                Phase = SwitchPhase.EnablingTarget,
                StatusMessage = $"Starting {targetMode}..."
            });
            ct.ThrowIfCancellationRequested();
            targetAttempted = targetMode != OperationMode.Off;
            if (targetMode == OperationMode.Zapret)
            {
                if (string.IsNullOrWhiteSpace(options.StrategyName))
                {
                    throw new InvalidOperationException("No zapret strategy selected.");
                }
                await _dpiProvider.EnableAsync(options.StrategyName, ct);
            }
            else if (targetMode == OperationMode.Vpn)
            {
                await _vpnProvider.ConnectAsync(options.AutoConnectHapp, options.HideHappWindow, ct);
            }
            else if (targetMode == OperationMode.Hybrid)
            {
                if (string.IsNullOrWhiteSpace(options.StrategyName))
                {
                    throw new InvalidOperationException("No zapret strategy selected.");
                }
                if (_hybridProvider is null)
                {
                    throw new InvalidOperationException("Hybrid routing provider is not configured.");
                }
                await _dpiProvider.EnableAsync(options.StrategyName, ct);
                await _hybridProvider.EnableAsync(ct);
            }

            ConnectivityCheckResult? connectivity = null;
            if (options.VerifyConnectivity && targetMode != OperationMode.Off && options.ConnectivityEndpoints.Count > 0)
            {
                UpdateSnapshot(_snapshot with { Phase = SwitchPhase.VerifyingHealth, StatusMessage = "Verifying network connectivity..." });
                connectivity = await _connectivityProbe.CheckAsync(options.ConnectivityEndpoints,
                    options.ConnectivityTimeout ?? TimeSpan.FromSeconds(4), ct);
            }
            ct.ThrowIfCancellationRequested();
            Complete(targetMode, SwitchPhase.Completed, $"{targetMode} active", null, conflicts, connectivity);
            return new SwitchResult(true, false, false, targetMode, null, conflicts, connectivity);
        }
        catch (Exception ex)
        {
            bool cancelled = ex is OperationCanceledException;
            bool restored = providersMayHaveChanged && await TryRollbackAsync(previousMode,
                targetAttempted ? targetMode : OperationMode.Off, previousStrategy, options);
            OperationMode finalMode = !providersMayHaveChanged || restored
                ? previousMode : await ObserveModeAsync();
            if (!cancelled)
            {
                _logger.Error("StateMachine", $"Switch to {targetMode} failed: {ex.Message}", ex);
            }
            Complete(finalMode, cancelled ? SwitchPhase.Cancelled : SwitchPhase.Faulted,
                cancelled ? "Cancelled" : "Switch failed", cancelled ? null : ex.Message, conflicts);
            return new SwitchResult(false, cancelled, restored, finalMode, ex.Message, conflicts);
        }
        finally
        {
            EndOperation(linkedCts);
        }
    }

    public async Task<StrategyAutoSelectResult> AutoSelectStrategyAsync(
        StrategyAutoSelector selector,
        ModeSwitchOptions options,
        IProgress<StrategyAutoSelectProgress>? progress = null,
        TimeSpan? stabilizeDelay = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentNullException.ThrowIfNull(options);
        using CancellationTokenSource linkedCts = BeginOperation(cancellationToken);
        CancellationToken ct = linkedCts.Token;
        await _gate.WaitAsync(CancellationToken.None);
        OperationMode previousMode = _snapshot.CurrentMode;
        string? previousStrategy = null;
        bool providersMayHaveChanged = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            UpdateSnapshot(_snapshot with
            {
                TargetMode = OperationMode.Zapret,
                Phase = SwitchPhase.DisablingPrevious,
                IsBusy = true,
                StatusMessage = "Preparing strategy selection...",
                LastError = null
            });
            previousStrategy = await ReadPreviousStrategyAsync(previousMode, ct);
            providersMayHaveChanged = true;
            await _vpnProvider.DisconnectAsync(ct);
            ConflictReport conflicts = await _conflictDetector.DetectAsync(OperationMode.Zapret, ct);
            if (conflicts.HasBlockingConflicts)
            {
                throw new InvalidOperationException(string.Join("; ", conflicts.Items
                    .Where(c => c.Severity == ConflictSeverity.Blocking).Select(c => c.Description)));
            }
            UpdateSnapshot(_snapshot with { Phase = SwitchPhase.EnablingTarget, StatusMessage = "Selecting strategy..." });
            StrategyAutoSelectResult result = await selector.SelectBestAsync(options.ConnectivityEndpoints,
                originalStrategy: null, restoreOriginalOnFailure: false, stabilizeDelay: stabilizeDelay,
                progress: progress, cancellationToken: ct);
            if (result.FoundWorkingStrategy && !ct.IsCancellationRequested)
            {
                Complete(OperationMode.Zapret, SwitchPhase.Completed, "Strategy selected", null, conflicts);
                return result;
            }
            bool restored = await TryRollbackAsync(previousMode, OperationMode.Zapret, previousStrategy, options);
            OperationMode finalMode = restored ? previousMode : await ObserveModeAsync();
            bool cancelled = result.WasCancelled || ct.IsCancellationRequested;
            Complete(finalMode, cancelled ? SwitchPhase.Cancelled : SwitchPhase.Faulted,
                cancelled ? "Cancelled" : "No working strategy found", null, conflicts);
            return result with { WasCancelled = cancelled, FoundWorkingStrategy = false, BestStrategyName = null };
        }
        catch (Exception ex)
        {
            bool restored = providersMayHaveChanged &&
                await TryRollbackAsync(previousMode, OperationMode.Zapret, previousStrategy, options);
            OperationMode finalMode = !providersMayHaveChanged || restored ? previousMode : await ObserveModeAsync();
            bool cancelled = ex is OperationCanceledException;
            Complete(finalMode, cancelled ? SwitchPhase.Cancelled : SwitchPhase.Faulted,
                cancelled ? "Cancelled" : "Strategy selection failed", cancelled ? null : ex.Message, null);
            if (cancelled)
            {
                return new StrategyAutoSelectResult(false, null, [], WasCancelled: true);
            }
            throw;
        }
        finally
        {
            EndOperation(linkedCts);
        }
    }

    private CancellationTokenSource BeginOperation(CancellationToken externalCancellation)
    {
        lock (_ctsLock)
        {
            _activeSwitchCts?.Cancel();
            _activeSwitchCts = CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
            return _activeSwitchCts;
        }
    }

    private void EndOperation(CancellationTokenSource cts)
    {
        lock (_ctsLock)
        {
            if (ReferenceEquals(_activeSwitchCts, cts))
            {
                _activeSwitchCts = null;
            }
        }
        _gate.Release();
    }

    private async Task<string?> ReadPreviousStrategyAsync(OperationMode previousMode, CancellationToken ct) =>
        previousMode is OperationMode.Zapret or OperationMode.Hybrid
            ? (await _dpiProvider.GetHealthAsync(ct)).ActiveProfile
            : null;

    private void Complete(OperationMode mode, SwitchPhase phase, string status, string? error,
        ConflictReport? conflicts, ConnectivityCheckResult? connectivity = null) =>
        UpdateSnapshot(new SwitchStateSnapshot(mode, null, phase, false, status, error, conflicts, connectivity));

    private async Task<OperationMode> ObserveModeAsync()
    {
        try
        {
            if ((await _dpiProvider.GetHealthAsync(CancellationToken.None)).IsActive)
            {
                return _hybridProvider is { IsActive: true }
                    ? OperationMode.Hybrid
                    : OperationMode.Zapret;
            }
            if ((await _vpnProvider.GetHealthAsync(CancellationToken.None)).IsActive)
            {
                return OperationMode.Vpn;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("StateMachine", $"Unable to observe providers after failure: {ex.Message}");
        }
        return OperationMode.Off;
    }

    private async Task ResolveConflictsAsync(OperationMode targetMode, CancellationToken ct)
    {
        if (targetMode == OperationMode.Vpn)
        {
            await _dpiProvider.CleanupDriversAsync(ct);
        }
        else if (targetMode is OperationMode.Zapret or OperationMode.Hybrid)
        {
            await _vpnProvider.DisconnectAsync(ct);
            await _dpiProvider.CleanupDriversAsync(ct);
        }
    }

    private async Task<bool> TryRollbackAsync(
        OperationMode previousMode,
        OperationMode failedTarget,
        string? previousStrategy,
        ModeSwitchOptions options)
    {
        // Always ensure failed target doesn't leave stray services/drivers
        try
        {
            if (failedTarget == OperationMode.Zapret)
            {
                await _dpiProvider.DisableAsync(CancellationToken.None);
            }
            else if (failedTarget == OperationMode.Vpn)
            {
                await _vpnProvider.DisconnectAsync(CancellationToken.None);
            }
            else if (failedTarget == OperationMode.Hybrid)
            {
                if (_hybridProvider is not null)
                {
                    await _hybridProvider.DisableAsync(CancellationToken.None);
                }
                await _dpiProvider.DisableAsync(CancellationToken.None);
            }
            else
            {
                if (_hybridProvider is not null)
                {
                    await _hybridProvider.DisableAsync(CancellationToken.None);
                }
                await _dpiProvider.DisableAsync(CancellationToken.None);
                await _vpnProvider.DisconnectAsync(CancellationToken.None);
            }
        }
        catch (Exception cleanupEx)
        {
            _logger.Warn("StateMachine", $"Cleanup after failed switch threw: {cleanupEx.Message}", cleanupEx);
            return false;
        }

        if (previousMode == OperationMode.Off)
        {
            return false;
        }

        UpdateSnapshot(_snapshot with
        {
            Phase = SwitchPhase.RollingBack,
            StatusMessage = $"Rolling back to {previousMode}..."
        });

        try
        {
            _logger.Warn("StateMachine", $"Attempting rollback to {previousMode}.");
            if (previousMode == OperationMode.Zapret && !string.IsNullOrWhiteSpace(previousStrategy))
            {
                await _dpiProvider.EnableAsync(previousStrategy, CancellationToken.None);
                return true;
            }

            if (previousMode == OperationMode.Hybrid && !string.IsNullOrWhiteSpace(previousStrategy) && _hybridProvider is not null)
            {
                await _dpiProvider.EnableAsync(previousStrategy, CancellationToken.None);
                await _hybridProvider.EnableAsync(CancellationToken.None);
                return true;
            }

            if (previousMode == OperationMode.Vpn)
            {
                await _vpnProvider.ConnectAsync(options.AutoConnectHapp, options.HideHappWindow, CancellationToken.None);
                return true;
            }
        }
        catch (Exception rollbackEx)
        {
            _logger.Error("StateMachine", $"Rollback to {previousMode} failed: {rollbackEx.Message}", rollbackEx);
        }

        return false;
    }

    private void UpdateSnapshot(SwitchStateSnapshot next)
    {
        _snapshot = next;
        StateChanged?.Invoke(next);
    }

    public void Dispose()
    {
        CancelCurrentSwitch();
        // In-flight operations still own the managed semaphore and release it on completion.
    }
}
