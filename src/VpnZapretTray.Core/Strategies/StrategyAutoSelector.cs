using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Core.Strategies;

public sealed record StrategyAutoSelectProgress(
    int CurrentIndex,
    int TotalCount,
    string StrategyName,
    string Stage,
    StrategyCandidateScore? LastScore = null);

public sealed record StrategyAutoSelectResult(
    bool FoundWorkingStrategy,
    string? BestStrategyName,
    IReadOnlyList<StrategyCandidateScore> Scores,
    bool WasCancelled);

/// <summary>
/// Automatically benchmarks candidate zapret .bat strategies using dry-run validation
/// followed by live multi-endpoint HTTP/TLS connectivity probing.
/// </summary>
public sealed class StrategyAutoSelector
{
    private readonly IDpiBypassProvider _dpiProvider;
    private readonly IConnectivityProbe _connectivityProbe;
    private readonly IAppLogger _logger;

    public StrategyAutoSelector(
        IDpiBypassProvider dpiProvider,
        IConnectivityProbe connectivityProbe,
        IAppLogger logger)
    {
        ArgumentNullException.ThrowIfNull(dpiProvider);
        ArgumentNullException.ThrowIfNull(connectivityProbe);
        ArgumentNullException.ThrowIfNull(logger);

        _dpiProvider = dpiProvider;
        _connectivityProbe = connectivityProbe;
        _logger = logger;
    }

    public async Task<StrategyAutoSelectResult> SelectBestAsync(
        IReadOnlyList<string> endpoints,
        string? originalStrategy,
        bool restoreOriginalOnFailure = true,
        TimeSpan? stabilizeDelay = null,
        TimeSpan? perEndpointTimeout = null,
        IProgress<StrategyAutoSelectProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> strategies = _dpiProvider.ListStrategies();
        List<StrategyCandidateScore> scores = new(strategies.Count);
        TimeSpan waitAfterEnable = stabilizeDelay ?? TimeSpan.FromMilliseconds(1500);
        TimeSpan probeTimeout = perEndpointTimeout ?? TimeSpan.FromSeconds(4);

        _logger.Info("AutoSelect", $"Starting auto-selection across {strategies.Count} strategies.");

        bool cancelled = false;
        for (int i = 0; i < strategies.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            string strategy = strategies[i];
            progress?.Report(new StrategyAutoSelectProgress(i + 1, strategies.Count, strategy, "Validating..."));

            StrategyValidationResult validation = await _dpiProvider.ValidateStrategyAsync(strategy, cancellationToken);
            if (!validation.IsValid)
            {
                StrategyCandidateScore invalidScore = new(
                    strategy,
                    ValidationPassed: false,
                    ActivationPassed: false,
                    ReachableEndpoints: 0,
                    TotalEndpoints: endpoints.Count,
                    MedianLatencyMs: -1,
                    Summary: $"Dry-run failed: {string.Join("; ", validation.Errors)}");
                scores.Add(invalidScore);
                progress?.Report(new StrategyAutoSelectProgress(i + 1, strategies.Count, strategy, "Skipped (invalid)", invalidScore));
                continue;
            }

            progress?.Report(new StrategyAutoSelectProgress(i + 1, strategies.Count, strategy, "Testing connectivity..."));
            try
            {
                await _dpiProvider.EnableAsync(strategy, cancellationToken);
                if (waitAfterEnable > TimeSpan.Zero)
                {
                    await Task.Delay(waitAfterEnable, cancellationToken);
                }

                ConnectivityCheckResult probe = await _connectivityProbe.CheckAsync(endpoints, probeTimeout, cancellationToken);
                StrategyCandidateScore score = new(
                    strategy,
                    ValidationPassed: true,
                    ActivationPassed: true,
                    ReachableEndpoints: probe.ReachableCount,
                    TotalEndpoints: probe.Endpoints.Count,
                    MedianLatencyMs: probe.MedianLatencyMs,
                    Summary: $"{probe.ReachableCount}/{probe.Endpoints.Count} reachable" +
                             (probe.MedianLatencyMs >= 0 ? $" ({probe.MedianLatencyMs} ms)" : string.Empty));
                scores.Add(score);
                progress?.Report(new StrategyAutoSelectProgress(i + 1, strategies.Count, strategy, "Evaluated", score));
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                StrategyCandidateScore failedScore = new(
                    strategy,
                    ValidationPassed: true,
                    ActivationPassed: false,
                    ReachableEndpoints: 0,
                    TotalEndpoints: endpoints.Count,
                    MedianLatencyMs: -1,
                    Summary: $"Start failed: {ex.Message}");
                scores.Add(failedScore);
                progress?.Report(new StrategyAutoSelectProgress(i + 1, strategies.Count, strategy, "Failed", failedScore));
            }
        }

        StrategyCandidateScore? best = scores
            .Where(s => s.ValidationPassed && s.ActivationPassed && s.ReachableEndpoints > 0)
            .OrderByDescending(s => s.ReachableEndpoints)
            .ThenBy(s => s.MedianLatencyMs < 0 ? int.MaxValue : s.MedianLatencyMs)
            .FirstOrDefault();

        if (best is not null && !cancelled)
        {
            _logger.Info("AutoSelect", $"Best strategy selected: {best.StrategyName} ({best.Summary}).");
            await _dpiProvider.EnableAsync(best.StrategyName, CancellationToken.None);
            return new StrategyAutoSelectResult(true, best.StrategyName, scores, WasCancelled: false);
        }

        // Restore or cleanly disable
        if (restoreOriginalOnFailure && !string.IsNullOrWhiteSpace(originalStrategy))
        {
            try
            {
                await _dpiProvider.EnableAsync(originalStrategy, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.Warn("AutoSelect", $"Failed to restore original strategy '{originalStrategy}': {ex.Message}", ex);
            }
        }
        else
        {
            try
            {
                await _dpiProvider.DisableAsync(CancellationToken.None);
            }
            catch
            {
                // Best effort
            }
        }

        return new StrategyAutoSelectResult(false, null, scores, WasCancelled: cancelled);
    }
}
