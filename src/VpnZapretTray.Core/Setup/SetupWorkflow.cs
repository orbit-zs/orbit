namespace VpnZapretTray.Core.Setup;

public sealed record SetupSelection(bool UseZapret, bool UseVpn, bool UseExistingZapret = false);
public sealed record SetupDiscovery(string ZapretPath, string HappPath, string V2rayNPath,
    bool ZapretTrusted, bool PrivilegedAccess, bool VpnAvailable);
public sealed record SetupReadiness(bool ZapretReady, bool VpnReady, string Details);

public interface ISetupActions
{
    Task<SetupDiscovery> DiscoverAsync(CancellationToken ct);
    Task PrepareAsync(SetupSelection selection, CancellationToken ct);
    Task<SetupReadiness> InspectAsync(SetupSelection selection, CancellationToken ct);
    void SaveCompleted(SetupSelection selection);
}

public sealed class SetupWorkflow(ISetupActions actions)
{
    public async Task<SetupReadiness> RunAsync(SetupSelection selection,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!selection.UseZapret && !selection.UseVpn)
        {
            throw new InvalidOperationException("Выберите Zapret, VPN или оба варианта.");
        }
        progress?.Report("Поиск компонентов…");
        SetupDiscovery discovery = await actions.DiscoverAsync(ct);
        if (selection.UseZapret && selection.UseExistingZapret && string.IsNullOrWhiteSpace(discovery.ZapretPath))
        {
            throw new InvalidOperationException("Выберите папку вашей сборки Zapret.");
        }
        if (selection.UseVpn && !discovery.VpnAvailable)
        {
            throw new InvalidOperationException("VPN-клиент не найден. Укажите v2rayN/Happ или отключите VPN. Подписку и сервер настройте в самом клиенте.");
        }
        if (!discovery.PrivilegedAccess || (selection.UseZapret && !discovery.ZapretTrusted))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(selection.UseZapret
                ? "Подготовка Zapret и службы. Подтвердите UAC; загрузка может занять несколько минут…"
                : "Установка службы. Подтвердите UAC…");
            await actions.PrepareAsync(selection, ct);
        }
        ct.ThrowIfCancellationRequested();
        progress?.Report("Проверка файлов компонентов…");
        SetupReadiness result = await actions.InspectAsync(selection, ct);
        ct.ThrowIfCancellationRequested();
        if ((selection.UseZapret && !result.ZapretReady) || (selection.UseVpn && !result.VpnReady))
        {
            throw new InvalidOperationException(result.Details);
        }
        actions.SaveCompleted(selection);
        progress?.Report(result.Details);
        return result;
    }
}
