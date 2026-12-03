using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.Providers.Happ;
using Orbit.Providers.Vpn;
using Orbit.Providers.Windows;

namespace Orbit.Providers.V2rayN;

/// <summary>
/// Routes IVpnProvider and IProxyCapableVpnProvider calls across supported VPN clients
/// (Happ, v2rayN, AmneziaVPN, Cloudflare WARP, Nekoray/Nekobox, Hysteria) based on AppSettings.VpnClient.
/// </summary>
public sealed class SwitchableVpnProvider : IVpnProvider, IProxyCapableVpnProvider
{
    private readonly Func<AppSettings> _settingsAccessor;
    private readonly HappVpnProvider _happ;
    private readonly V2rayNVpnProvider _v2rayN;
    private readonly Dictionary<VpnClientKind, IVpnProvider> _providers;
    private readonly ManualProxyCleanup? _proxyCleanup;
    private readonly VpnClientKind[] _priorityOrder =
    [
        VpnClientKind.V2rayN,
        VpnClientKind.Happ,
        VpnClientKind.AmneziaVpn,
        VpnClientKind.Warp,
        VpnClientKind.Nekoray,
        VpnClientKind.Hysteria
    ];

    public SwitchableVpnProvider(
        Func<AppSettings> settingsAccessor,
        HappVpnProvider happ,
        V2rayNVpnProvider v2rayN,
        AmneziaVpnProvider? amnezia = null,
        WarpVpnProvider? warp = null,
        NekorayVpnProvider? nekoray = null,
        HysteriaVpnProvider? hysteria = null)
    {
        ArgumentNullException.ThrowIfNull(settingsAccessor);
        ArgumentNullException.ThrowIfNull(happ);
        ArgumentNullException.ThrowIfNull(v2rayN);
        _settingsAccessor = settingsAccessor;
        _happ = happ;
        _v2rayN = v2rayN;
        if (OperatingSystem.IsWindows()) { _proxyCleanup = new ManualProxyCleanup(new WindowsManualProxySettings()); }

        Dictionary<VpnClientKind, IVpnProvider> map = new()
        {
            [VpnClientKind.Happ] = happ,
            [VpnClientKind.V2rayN] = v2rayN
        };
        if (amnezia is not null) map[VpnClientKind.AmneziaVpn] = amnezia;
        if (warp is not null) map[VpnClientKind.Warp] = warp;
        if (nekoray is not null) map[VpnClientKind.Nekoray] = nekoray;
        if (hysteria is not null) map[VpnClientKind.Hysteria] = hysteria;
        _providers = map;
    }

    public string Name => GetProvider(GetEffectiveClientKind()).Name;

    public string ShortDisplayLabel => GetEffectiveClientKind() switch
    {
        VpnClientKind.V2rayN => "v2rayN",
        VpnClientKind.AmneziaVpn => "AMNEZIA",
        VpnClientKind.Warp => "WARP",
        VpnClientKind.Nekoray => "NEKORAY",
        VpnClientKind.Hysteria => "HYSTERIA",
        _ => "HAPP"
    };

    public VpnClientKind GetEffectiveClientKind()
    {
        VpnClientKind configured = _settingsAccessor().VpnClient;
        if (configured != VpnClientKind.Auto && _providers.ContainsKey(configured))
        {
            return configured;
        }

        // 1. Prefer whichever tunnel or client process is currently live
        if (_v2rayN.IsTunnelUp() || (_v2rayN.IsAppRunning() && !_happ.IsTunnelUp()))
        {
            return VpnClientKind.V2rayN;
        }

        if (_happ.IsTunnelUp() || _happ.IsAppRunning())
        {
            return VpnClientKind.Happ;
        }

        foreach (VpnClientKind kind in _priorityOrder)
        {
            if (kind is VpnClientKind.V2rayN or VpnClientKind.Happ)
            {
                continue;
            }

            if (_providers.TryGetValue(kind, out IVpnProvider? provider) && IsProviderTunnelOrAppActive(provider))
            {
                return kind;
            }
        }

        // 2. Fall back to the first configured client in priority order
        foreach (VpnClientKind kind in _priorityOrder)
        {
            if (_providers.TryGetValue(kind, out IVpnProvider? provider) && provider.IsConfigured())
            {
                return kind;
            }
        }

        return VpnClientKind.Happ;
    }

    public bool IsConfigured() => GetProvider(GetEffectiveClientKind()).IsConfigured();

    public async Task<ProviderHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        VpnClientKind preferred = GetEffectiveClientKind();
        ProviderHealth preferredHealth = await GetProvider(preferred).GetHealthAsync(cancellationToken);
        if (preferredHealth.IsActive)
        {
            return preferredHealth;
        }

        foreach (KeyValuePair<VpnClientKind, IVpnProvider> kv in _providers)
        {
            if (kv.Key == preferred)
            {
                continue;
            }

            ProviderHealth health = await kv.Value.GetHealthAsync(cancellationToken);
            if (health.IsActive)
            {
                return health;
            }
        }

        return preferredHealth;
    }

    public async Task ConnectAsync(bool autoConnect, bool hideWindow, CancellationToken cancellationToken = default)
    {
        VpnClientKind target = GetEffectiveClientKind();
        await DisconnectOthersAsync(target, cancellationToken);
        await GetProvider(target).ConnectAsync(autoConnect, hideWindow, cancellationToken);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        DisconnectProvidersAsync(_providers.Values, proxyOnly: false, cancellationToken);

    public Task OpenUiAsync(CancellationToken cancellationToken = default) =>
        GetProvider(GetEffectiveClientKind()).OpenUiAsync(cancellationToken);

    public async Task<int> MeasureServerLatencyAsync(CancellationToken cancellationToken = default)
    {
        foreach (KeyValuePair<VpnClientKind, IVpnProvider> kv in _providers)
        {
            ProviderHealth health = await kv.Value.GetHealthAsync(cancellationToken);
            if (health.IsActive)
            {
                return await kv.Value.MeasureServerLatencyAsync(cancellationToken);
            }
        }

        return await GetProvider(GetEffectiveClientKind()).MeasureServerLatencyAsync(cancellationToken);
    }

    public bool SupportsLocalProxy => ResolveProxyCapableProvider() is not null;

    public ProxyEndpointInfo? TryGetLocalProxyEndpoint() =>
        ResolveProxyCapableProvider()?.TryGetLocalProxyEndpoint();

    public async Task<ProxyEndpointInfo?> StartProxyOnlyAsync(CancellationToken cancellationToken = default)
    {
        IProxyCapableVpnProvider proxyProvider = ResolveProxyCapableProvider()
            ?? throw new InvalidOperationException(
                "Ни один клиент с поддержкой локального прокси (v2rayN, Nekoray, WARP, Hysteria) не настроен. Укажите клиент или включите «Свой SOCKS5 прокси» в настройках Гибрида.");

        if (proxyProvider is IVpnProvider selected)
        {
            VpnClientKind targetKind = _providers.FirstOrDefault(kv => ReferenceEquals(kv.Value, selected)).Key;
            if (targetKind != default)
            {
                await DisconnectOthersAsync(targetKind, cancellationToken);
            }
        }

        return await proxyProvider.StartProxyOnlyAsync(cancellationToken);
    }

    public Task StopProxyOnlyAsync(CancellationToken cancellationToken = default) =>
        DisconnectProvidersAsync(_providers.Values, proxyOnly: true, cancellationToken);

    private IProxyCapableVpnProvider? ResolveProxyCapableProvider()
    {
        VpnClientKind effective = GetEffectiveClientKind();
        if (_providers.TryGetValue(effective, out IVpnProvider? current) &&
            current is IProxyCapableVpnProvider currentProxy &&
            currentProxy.SupportsLocalProxy)
        {
            return currentProxy;
        }

        foreach (VpnClientKind kind in _priorityOrder)
        {
            if (_providers.TryGetValue(kind, out IVpnProvider? candidate) &&
                candidate is IProxyCapableVpnProvider proxy &&
                proxy.SupportsLocalProxy)
            {
                return proxy;
            }
        }

        return null;
    }

    private IVpnProvider GetProvider(VpnClientKind kind) =>
        _providers.TryGetValue(kind, out IVpnProvider? p) ? p : _happ;

    private Task DisconnectOthersAsync(VpnClientKind target, CancellationToken ct) =>
        DisconnectProvidersAsync(_providers.Where(kv => kv.Key != target).Select(kv => kv.Value), proxyOnly: false, ct);

    private Task DisconnectProvidersAsync(IEnumerable<IVpnProvider> providers, bool proxyOnly, CancellationToken ct)
    {
        IVpnProvider[] stopping = providers.ToArray();
        ProxyEndpointInfo[] endpoints = stopping.OfType<IProxyCapableVpnProvider>()
            .Where(p => p.SupportsLocalProxy).Select(p => p.TryGetLocalProxyEndpoint())
            .OfType<ProxyEndpointInfo>().ToArray();
        async Task StopAsync(CancellationToken token)
        {
            foreach (IVpnProvider provider in stopping)
            {
                if (proxyOnly)
                {
                    if (provider is IProxyCapableVpnProvider proxy) { await proxy.StopProxyOnlyAsync(token); }
                }
                else { await DisconnectIfNeededAsync(provider, token); }
            }
        }
        return _proxyCleanup is null ? StopAsync(ct) : _proxyCleanup.RunAsync(endpoints, StopAsync, ct);
    }

    private static bool IsProviderTunnelOrAppActive(IVpnProvider provider) => provider switch
    {
        AmneziaVpnProvider am => am.IsTunnelUp() || am.IsAppRunning(),
        WarpVpnProvider wp => wp.IsTunnelUp(),
        NekorayVpnProvider nk => nk.IsTunnelUp() || nk.IsAppRunning(),
        HysteriaVpnProvider hy => hy.IsAppRunning(),
        _ => false
    };

    private async Task DisconnectIfNeededAsync(IVpnProvider provider, CancellationToken ct)
    {
        if (ReferenceEquals(provider, _happ))
        {
            if (_happ.IsTunnelUp())
            {
                await _happ.DisconnectAsync(ct);
            }

            return;
        }

        if (ReferenceEquals(provider, _v2rayN))
        {
            if (_v2rayN.IsTunnelUp() || _v2rayN.IsAppRunning())
            {
                await _v2rayN.DisconnectAsync(ct);
            }

            return;
        }

        if (IsProviderTunnelOrAppActive(provider))
        {
            await provider.DisconnectAsync(ct);
        }
    }
}
