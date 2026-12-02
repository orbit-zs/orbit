using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;
using VpnZapretTray.Core.StateMachine;

namespace VpnZapretTray.Core.Setup;

public sealed record SingleStrategyCheckResult(string Strategy, ConnectivityCheckResult? Connectivity)
{
    public string Summary => Connectivity is not { Endpoints.Count: > 0 } check
        ? "Стратегия запущена. Тестовые адреса не заданы; доступность сайтов не проверялась."
        : $"Стратегия запущена. Ответили адреса: {check.ReachableCount}/{check.Endpoints.Count}. " +
            (check.ReachableCount == check.Endpoints.Count ? "Проверьте нужные приложения в обычной работе." :
                "Часть адресов не ответила — это не доказывает, что стратегия не работает. Проверьте нужные сайты и приложения вручную.");
}

/// <summary>Optional test of one selected strategy; never searches strategies or saves setup state.</summary>
public sealed class SingleStrategyCheck(IDpiBypassProvider zapret, IVpnProvider vpn, ModeSwitchStateMachine machine,
    IHybridRoutingProvider? hybrid = null)
{
    public async Task<SingleStrategyCheckResult> RunAsync(string strategy, ModeSwitchOptions options, CancellationToken ct = default)
    {
        StrategyValidationResult validation = await zapret.ValidateStrategyAsync(strategy, ct);
        if (!validation.IsValid) { throw new InvalidOperationException(string.Join("; ", validation.Errors)); }
        ProviderHealth originalZapret = await zapret.GetHealthAsync(ct);
        ProviderHealth originalVpn = await vpn.GetHealthAsync(ct);
        bool originalHybrid = hybrid?.IsActive ?? machine.Snapshot.CurrentMode == OperationMode.Hybrid;
        OperationMode originalMode = originalZapret.IsActive
            ? (originalHybrid ? OperationMode.Hybrid : OperationMode.Zapret)
            : originalVpn.IsActive ? OperationMode.Vpn : OperationMode.Off;
        machine.SyncObservedMode(originalMode);
        SingleStrategyCheckResult? check = null;
        Exception? failure = null;
        try
        {
            SwitchResult result = await machine.SwitchAsync(OperationMode.Zapret,
                options with { StrategyName = strategy, VerifyConnectivity = true }, ct);
            if (result.WasCancelled) { throw new OperationCanceledException(ct); }
            if (!result.Succeeded) { throw new InvalidOperationException(result.ErrorMessage ?? "Не удалось запустить выбранную стратегию."); }
            check = new SingleStrategyCheckResult(strategy, result.Connectivity);
        }
        catch (Exception ex) { failure = ex; }
        SwitchResult restored = await machine.SwitchAsync(originalMode,
            options with { StrategyName = originalZapret.ActiveProfile ?? options.StrategyName, VerifyConnectivity = false }, CancellationToken.None);
        if (!restored.Succeeded)
        {
            throw new InvalidOperationException($"Не удалось восстановить исходный режим: {restored.ErrorMessage}. Проверьте состояние в главном окне.");
        }
        if (failure is not null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); }
        return check!;
    }
}
