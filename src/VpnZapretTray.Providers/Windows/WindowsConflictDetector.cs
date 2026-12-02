using System.Diagnostics;
using System.Net.NetworkInformation;
using VpnZapretTray.Core.Abstractions;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.Providers.Windows;

/// <summary>
/// Detects kernel/network conflicts between WinDivert drivers, competing DPI bypass tools (GoodbyeDPI),
/// and active TUN virtual adapters (Wintun / sing-box / xray / WireGuard).
/// </summary>
public sealed class WindowsConflictDetector : IConflictDetector
{
    private static readonly string[] ConflictingDpiServices = ["GoodbyeDPI", "GoodbyeDPI Service"];
    private static readonly string[] WinDivertServices = ["WinDivert", "WinDivert14"];
    private static readonly string[] TunAdapterHints =
        ["wintun", "sing-box", "singbox", "happ", "xray", "amnezia", "amneziawg", "cloudflarewarp", "nekobox", "nekoray", "hysteria", "tun"];

    private readonly IClock _clock;

    public WindowsConflictDetector(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public Task<ConflictReport> DetectAsync(OperationMode targetMode, CancellationToken cancellationToken = default)
    {
        List<ConflictItem> items = [];

        if (OperatingSystem.IsWindows())
        {
            // 1. Check competing DPI bypass services (e.g. GoodbyeDPI)
            foreach (string svc in ConflictingDpiServices)
            {
                if (WindowsServiceApi.IsRunning(svc))
                {
                    items.Add(new ConflictItem(
                        "COMPETING_DPI_SERVICE",
                        svc,
                        $"Обнаружена конфликтующая служба DPI-обхода '{svc}'. Остановите её перед переключением.",
                        targetMode == OperationMode.Zapret ? ConflictSeverity.Blocking : ConflictSeverity.Warning,
                        CanAutoResolve: false));
                }
            }

            // 2. Check lingering WinDivert kernel drivers when switching to VPN
            if (targetMode == OperationMode.Vpn)
            {
                foreach (string drv in WinDivertServices)
                {
                    if (WindowsServiceApi.IsRunning(drv))
                    {
                        items.Add(new ConflictItem(
                            "WINDIVERT_ACTIVE",
                            drv,
                            $"Драйвер ядра {drv} всё ещё активен и может конфликтовать с TUN-интерфейсом VPN.",
                            ConflictSeverity.Blocking,
                            CanAutoResolve: true));
                    }
                }
            }

            // 3. Check orphaned winws.exe / winws2.exe processes without zapret service
            if (targetMode is OperationMode.Vpn or OperationMode.Zapret or OperationMode.Hybrid)
            {
                bool winwsRunning = HasRunningProcess("winws") || HasRunningProcess("winws2");
                bool zapretSvcRunning = WindowsServiceApi.IsRunning(PrivilegedZapretExecutor.ZapretServiceName);
                if (winwsRunning && !zapretSvcRunning)
                {
                    items.Add(new ConflictItem(
                        "ORPHAN_WINWS",
                        "winws.exe",
                        "Обнаружен осиротевший процесс winws.exe / winws2.exe вне службы zapret.",
                        ConflictSeverity.Blocking,
                        CanAutoResolve: true));
                }
            }
        }

        // 4. Check active TUN network adapters when switching to Zapret or Hybrid (TUN intercepts traffic around Zapret)
        if (targetMode is OperationMode.Zapret or OperationMode.Hybrid)
        {
            foreach (NetworkInterface nic in SafeGetNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                string combined = $"{nic.Name} {nic.Description}";
                bool isTun = TunAdapterHints.Any(hint => combined.Contains(hint, StringComparison.OrdinalIgnoreCase));
                if (isTun)
                {
                    bool looksLikeKnownVpn = combined.Contains("happ", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("sing-box", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("singbox", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("sing-tun", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("xray", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("amnezia", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("cloudflarewarp", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("nekobox", StringComparison.OrdinalIgnoreCase) ||
                                             combined.Contains("wintun", StringComparison.OrdinalIgnoreCase);

                    items.Add(new ConflictItem(
                        "ACTIVE_TUN_ADAPTER",
                        nic.Name,
                        $"Активен TUN-адаптер '{nic.Name}' ({nic.Description}), который может перехватывать трафик zapret.",
                        looksLikeKnownVpn ? ConflictSeverity.Warning : ConflictSeverity.Info,
                        CanAutoResolve: looksLikeKnownVpn));
                }
            }
        }

        return Task.FromResult(new ConflictReport(_clock.UtcNow, items));
    }

    private static bool HasRunningProcess(string name)
    {
        try
        {
            Process[] procs = Process.GetProcessesByName(name);
            bool any = procs.Length > 0;
            foreach (Process p in procs)
            {
                p.Dispose();
            }

            return any;
        }
        catch
        {
            return false;
        }
    }

    private static NetworkInterface[] SafeGetNetworkInterfaces()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return Array.Empty<NetworkInterface>();
        }
    }
}
