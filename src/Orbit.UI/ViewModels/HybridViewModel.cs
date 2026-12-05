using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using Orbit.Core.Abstractions;
using Orbit.Core.Configuration;
using Orbit.Core.Diagnostics;
using Orbit.Core.Domain;
using Orbit.Core.Hybrid;
using Orbit.Core.StateMachine;
using Orbit.Core.Strategies;
using Orbit.Core.Updates;
using Orbit.Core.Versioning;
using Orbit.Ipc;
using Orbit.Providers.Windows;
using Orbit.UI.Services;

namespace Orbit.UI.ViewModels;

public sealed class HybridViewModel : DrawerViewModel
{
    private readonly IHybridEditorService _services;
    private bool _loading;
    public HybridViewModel(IHybridEditorService services, IDrawerHost host, IUiDispatcher dispatcher, CancellationToken lifetime = default)
        : base(host, dispatcher, lifetime)
    {
        _services = services;
        ApplyHybridSettingsCommand = CreateAsyncCommand(ApplyHybridSettingsAsync);
        OpenTelegramWithProxyCommand = CreateCommand(OpenTelegramWithProxy);
        LoadFromSettings();
    }

    private string _hybridStatusSummary = "Гибрид: отключён";

    private bool _hybridEnableSystemPac;

    private bool _hybridRouteAi;

    private bool _hybridRouteSocial;

    private bool _hybridRouteMediaAndDev;

    private bool _hybridUseCustomProxy;

    private string _hybridCustomProxyHost = "127.0.0.1";

    private string _hybridCustomProxyPort = "10808";

    private string _hybridCustomDomainsText = string.Empty;

    private string _hybridAppsText = string.Empty;

    private string _hybridProxiFyrePath = string.Empty;

    private bool _hybridEnableTgWsProxy;

    private string _hybridTgWsProxyPath = string.Empty;

    public string HybridStatusSummary { get => _hybridStatusSummary; private set => SetProperty(ref _hybridStatusSummary, value); }

    public bool HybridEnableSystemPac
    {
        get => _hybridEnableSystemPac;
        set { if (SetProperty(ref _hybridEnableSystemPac, value) && !_loading) { _services.Settings.Hybrid.EnableSystemPac = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridRouteAi
    {
        get => _hybridRouteAi;
        set { if (SetProperty(ref _hybridRouteAi, value) && !_loading) { _services.Settings.Hybrid.RouteAiThroughProxy = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridRouteSocial
    {
        get => _hybridRouteSocial;
        set { if (SetProperty(ref _hybridRouteSocial, value) && !_loading) { _services.Settings.Hybrid.RouteSocialThroughProxy = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridRouteMediaAndDev
    {
        get => _hybridRouteMediaAndDev;
        set { if (SetProperty(ref _hybridRouteMediaAndDev, value) && !_loading) { _services.Settings.Hybrid.RouteMediaAndDevThroughProxy = value; SaveHybridSettingsSilent(); } }
    }

    public bool HybridUseCustomProxy
    {
        get => _hybridUseCustomProxy;
        set { if (SetProperty(ref _hybridUseCustomProxy, value) && !_loading) { _services.Settings.Hybrid.UseCustomProxyEndpoint = value; SaveHybridSettingsSilent(); } }
    }

    public string HybridCustomProxyHost
    {
        get => _hybridCustomProxyHost;
        set => SetProperty(ref _hybridCustomProxyHost, value);
    }

    public string HybridCustomProxyPort
    {
        get => _hybridCustomProxyPort;
        set => SetProperty(ref _hybridCustomProxyPort, value);
    }

    public string HybridCustomDomainsText
    {
        get => _hybridCustomDomainsText;
        set => SetProperty(ref _hybridCustomDomainsText, value);
    }

    public string HybridAppsText
    {
        get => _hybridAppsText;
        set => SetProperty(ref _hybridAppsText, value);
    }

    public string HybridProxiFyrePath
    {
        get => _hybridProxiFyrePath;
        set => SetProperty(ref _hybridProxiFyrePath, value);
    }

    public bool HybridEnableTgWsProxy
    {
        get => _hybridEnableTgWsProxy;
        set { if (SetProperty(ref _hybridEnableTgWsProxy, value) && !_loading) { _services.Settings.Hybrid.EnableTelegramWsProxy = value; SaveHybridSettingsSilent(); } }
    }

    public string HybridTgWsProxyPath
    {
        get => _hybridTgWsProxyPath;
        set => SetProperty(ref _hybridTgWsProxyPath, value);
    }

    public AsyncRelayCommand ApplyHybridSettingsCommand { get; }

    public RelayCommand OpenTelegramWithProxyCommand { get; }

    public async Task AddServiceDomainsToHybridAsync(IReadOnlyList<string> domains, string serviceName)
    {
        if (domains.Count == 0)
        {
            return;
        }

        List<string> merged = _services.Settings.Hybrid.CustomProxyDomains
            .Concat(domains)
            .Select(HybridDomainCatalog.NormalizeDomainPattern)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _services.Settings.Hybrid.CustomProxyDomains = merged;
        HybridCustomDomainsText = string.Join(", ", merged);
        SaveHybridSettingsSilent();
        await _services.RefreshRulesAsync(LifetimeToken);
    }

    private async Task ApplyHybridSettingsAsync()
    {
        HybridSettings h = _services.Settings.Hybrid;
        h.CustomProxyHost = string.IsNullOrWhiteSpace(HybridCustomProxyHost) ? "127.0.0.1" : HybridCustomProxyHost.Trim();
        if (int.TryParse(HybridCustomProxyPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535)
        {
            h.CustomProxySocksPort = port;
        }
        else
        {
            HybridCustomProxyPort = h.CustomProxySocksPort.ToString(CultureInfo.InvariantCulture);
        }

        h.CustomProxyDomains = HybridCustomDomainsText
            .Split([',', ';', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(HybridDomainCatalog.NormalizeDomainPattern)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        h.ProxyAppExecutables = HybridAppsText
            .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        h.ProxiFyreExePath = HybridProxiFyrePath.Trim();
        h.TelegramWsProxyPath = HybridTgWsProxyPath.Trim();

        SaveHybridSettingsSilent();
        await _services.RefreshRulesAsync(LifetimeToken);
    }

    private void SaveHybridSettingsSilent()
    {
        _services.Save();
        Host.SettingsSaved();
        UpdateHybridStatusSummary();
        Host.ActivityChanged();
    }

    public void UpdateHybridStatusSummary()
    {
        int domainCount = HybridDomainCatalog.BuildEffectiveProxyDomains(_services.Settings.Hybrid).Count;
        ProxyEndpointInfo? ep = _services.PreviewEndpoint;
        if (ep is null)
        {
            HybridStatusSummary = $"Прокси не настроен · доменов: {domainCount}";
            return;
        }
        string state = _services.IsActive ? "Гибрид включён" : "Прокси выбран";
        HybridStatusSummary = $"{state} · {ep.SourceName} · {ep.Host}:{ep.SocksPort} · доменов: {domainCount}";
    }

    private void OpenTelegramWithProxy()
    {
        ProxyEndpointInfo? ep = _services.PreviewEndpoint;
        if (ep is null)
        {
            Host.LastError = "Сначала укажите прокси-клиент или свой SOCKS5 адрес в разделе Гибрид.";
            return;
        }

        try
        {
            _services.OpenTelegram(ep);
        }
        catch (Exception ex)
        {
            Host.LastError = $"Не удалось открыть ссылку для Telegram Desktop: {ex.Message}";
        }
    }

    public void LaunchAppWithHybridProxy(string executablePath)
    {
        if (!_services.LaunchApplicationWithProxy(executablePath))
        {
            Host.LastError = "Укажите существующий .exe и рабочий SOCKS5 прокси (например v2rayN, WARP, Nekoray или свой порт).";
            return;
        }

        Host.SettingsSaved();
    }

    public void LoadFromSettings()
    {
        _loading = true;
        HybridSettings h = _services.Settings.Hybrid;
        _hybridEnableSystemPac = h.EnableSystemPac;
        _hybridRouteAi = h.RouteAiThroughProxy;
        _hybridRouteSocial = h.RouteSocialThroughProxy;
        _hybridRouteMediaAndDev = h.RouteMediaAndDevThroughProxy;
        _hybridUseCustomProxy = h.UseCustomProxyEndpoint;
        _hybridCustomProxyHost = h.CustomProxyHost;
        _hybridCustomProxyPort = h.CustomProxySocksPort.ToString(CultureInfo.InvariantCulture);
        _hybridCustomDomainsText = string.Join(", ", h.CustomProxyDomains);
        _hybridAppsText = string.Join(", ", h.ProxyAppExecutables);
        _hybridProxiFyrePath = h.ProxiFyreExePath;
        _hybridEnableTgWsProxy = h.EnableTelegramWsProxy;
        _hybridTgWsProxyPath = h.TelegramWsProxyPath;

        _loading = false;
        foreach (string property in new[] { "HybridEnableSystemPac", "HybridRouteAi", "HybridRouteSocial", "HybridRouteMediaAndDev", "HybridUseCustomProxy", "HybridCustomProxyHost", "HybridCustomProxyPort", "HybridCustomDomainsText", "HybridAppsText", "HybridProxiFyrePath", "HybridEnableTgWsProxy", "HybridTgWsProxyPath" }) { OnPropertyChanged(property); }
        UpdateHybridStatusSummary();
    }
}
