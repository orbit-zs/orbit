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

public sealed class SettingsViewModel : DrawerViewModel
{
    private readonly ISettingsService _services;
    private bool _loading;
    public UpdatesViewModel Updates { get; }
    public SettingsViewModel(ISettingsService services, UpdatesViewModel updates, IDrawerHost host, IUiDispatcher dispatcher, CancellationToken lifetime = default)
        : base(host, dispatcher, lifetime)
    {
        _services = services; Updates = updates;
        VpnClientOptions = new ObservableCollection<VpnClientOption>
        {
            new(VpnClientKind.Auto, "Авто (активный / найденный)"),
            new(VpnClientKind.Happ, "Happ VPN"),
            new(VpnClientKind.V2rayN, "v2rayN"),
            new(VpnClientKind.AmneziaVpn, "AmneziaVPN"),
            new(VpnClientKind.Warp, "Cloudflare WARP"),
            new(VpnClientKind.Nekoray, "Nekoray / Nekobox"),
            new(VpnClientKind.Hysteria, "Hysteria 2")
        };
        AutoDetectWizardCommand = CreateAsyncCommand(DiscoverAsync);
        OpenSetupCommand = CreateCommand(Host.RequestSetup, () => !Host.IsBusy && !Host.IsAutoSelecting && !Host.IsUpdatingApp);
        ExitApplicationCommand = CreateCommand(Host.RequestExit);
        LoadFromSettings();
    }

    private VpnClientOption _selectedVpnClientOption = null!;

    private bool _autoConnectHapp;

    private bool _v2rayNEnableTun;

    private bool _hideHappWindow;

    private bool _autoStart;

    private bool _startMinimized;

    private bool _animateOrbitalSphere = true;

    private bool _autoResolveConflicts;

    private bool _verifyConnectivityAfterSwitch;

    private string _zapretPath = string.Empty;

    private string _happPath = string.Empty;

    private string _v2rayNPath = string.Empty;

    private string _amneziaVpnPath = string.Empty;

    private string _warpPath = string.Empty;

    private string _nekorayPath = string.Empty;

    private string _hysteriaPath = string.Empty;

    // Hybrid & per-features properties

    public ObservableCollection<VpnClientOption> VpnClientOptions { get; }

    public VpnClientOption SelectedVpnClientOption
    {
        get => _selectedVpnClientOption;
        set
        {
            if (value is null)
            {
                return;
            }

            if (SetProperty(ref _selectedVpnClientOption, value) && !_loading)
            {
                _services.Settings.VpnClient = value.Kind;
                SaveSettingsWithNotice();
                Host.ConfigurationChanged();
            }
        }
    }

    public string ZapretPath
    {
        get => _zapretPath;
        set
        {
            if (SetProperty(ref _zapretPath, value) && !_loading)
            {
                _services.Settings.ZapretPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(true);
            }
        }
    }

    public string HappPath
    {
        get => _happPath;
        set
        {
            if (SetProperty(ref _happPath, value) && !_loading)
            {
                _services.Settings.HappPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(false);
            }
        }
    }

    public string V2rayNPath
    {
        get => _v2rayNPath;
        set
        {
            if (SetProperty(ref _v2rayNPath, value) && !_loading)
            {
                _services.Settings.V2rayNPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(false);
            }
        }
    }

    public string AmneziaVpnPath
    {
        get => _amneziaVpnPath;
        set
        {
            if (SetProperty(ref _amneziaVpnPath, value) && !_loading)
            {
                _services.Settings.AmneziaVpnPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(false);
            }
        }
    }

    public string WarpPath
    {
        get => _warpPath;
        set
        {
            if (SetProperty(ref _warpPath, value) && !_loading)
            {
                _services.Settings.WarpPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(false);
            }
        }
    }

    public string NekorayPath
    {
        get => _nekorayPath;
        set
        {
            if (SetProperty(ref _nekorayPath, value) && !_loading)
            {
                _services.Settings.NekorayPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(false);
            }
        }
    }

    public string HysteriaPath
    {
        get => _hysteriaPath;
        set
        {
            if (SetProperty(ref _hysteriaPath, value) && !_loading)
            {
                _services.Settings.HysteriaPath = value.Trim();
                SaveSettingsWithNotice();
                Host.ConfigurationChanged(false);
            }
        }
    }

    public bool AutoConnectHapp
    {
        get => _autoConnectHapp;
        set
        {
            if (SetProperty(ref _autoConnectHapp, value) && !_loading)
            {
                _services.Settings.AutoConnectHapp = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool V2rayNEnableTun
    {
        get => _v2rayNEnableTun;
        set
        {
            if (SetProperty(ref _v2rayNEnableTun, value) && !_loading)
            {
                _services.Settings.V2rayNEnableTun = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool HideHappWindow
    {
        get => _hideHappWindow;
        set
        {
            if (SetProperty(ref _hideHappWindow, value) && !_loading)
            {
                _services.Settings.HideHappWindow = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool AutoStart
    {
        get => _autoStart;
        set
        {
            if (SetProperty(ref _autoStart, value) && !_loading)
            {
                try
                {
                    bool elevatedTask = _services.ExecutionMode == ExecutionMode.PortableElevated;
                    string exe = Environment.ProcessPath ?? string.Empty;
                    _services.AutostartManager.SetEnabled(value, exe, elevatedTask);
                    Host.LastError = string.Empty;
                    Host.SettingsSaved();
                }
                catch (Exception ex)
                {
                    Host.LastError = ex.Message;
                    _loading = true;
                    _autoStart = _services.AutostartManager.IsEnabled();
                    OnPropertyChanged(nameof(AutoStart));
                    _loading = false;
                }
            }
        }
    }

    public bool StartMinimized
    {
        get => _startMinimized;
        set
        {
            if (SetProperty(ref _startMinimized, value) && !_loading)
            {
                _services.Settings.StartMinimized = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool AnimateOrbitalSphere
    {
        get => _animateOrbitalSphere;
        set
        {
            if (SetProperty(ref _animateOrbitalSphere, value) && !_loading)
            {
                _services.Settings.AnimateOrbitalSphere = value;
                SaveSettingsWithNotice();
                Host.ConfigurationChanged();
            }
        }
    }

    public bool AutoResolveConflicts
    {
        get => _autoResolveConflicts;
        set
        {
            if (SetProperty(ref _autoResolveConflicts, value) && !_loading)
            {
                _services.Settings.AutoResolveConflicts = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public bool VerifyConnectivityAfterSwitch
    {
        get => _verifyConnectivityAfterSwitch;
        set
        {
            if (SetProperty(ref _verifyConnectivityAfterSwitch, value) && !_loading)
            {
                _services.Settings.VerifyConnectivityAfterSwitch = value;
                SaveSettingsWithNotice();
            }
        }
    }

    public AsyncRelayCommand AutoDetectWizardCommand { get; }
    public RelayCommand OpenSetupCommand { get; }
    public RelayCommand ExitApplicationCommand { get; }
    public bool ShowSavedBadge => Host.ShowSavedBadge;
    public void RefreshSavedBadge() => OnPropertyChanged(nameof(ShowSavedBadge));
    public override void RefreshCommandStates() => OpenSetupCommand.NotifyCanExecuteChanged();
    public void LoadFromSettings()
    {
        _loading = true;
        _zapretPath = _services.Settings.ZapretPath;
        _happPath = _services.Settings.HappPath;
        _v2rayNPath = _services.Settings.V2rayNPath;
        _amneziaVpnPath = _services.Settings.AmneziaVpnPath;
        _warpPath = _services.Settings.WarpPath;
        _nekorayPath = _services.Settings.NekorayPath;
        _hysteriaPath = _services.Settings.HysteriaPath;
        _selectedVpnClientOption = VpnClientOptions.FirstOrDefault(o => o.Kind == _services.Settings.VpnClient)
                                   ?? VpnClientOptions[0];
        _autoConnectHapp = _services.Settings.AutoConnectHapp;
        _v2rayNEnableTun = _services.Settings.V2rayNEnableTun;
        _hideHappWindow = _services.Settings.HideHappWindow;
        _startMinimized = _services.Settings.StartMinimized;
        _animateOrbitalSphere = _services.Settings.AnimateOrbitalSphere;
        _autoResolveConflicts = _services.Settings.AutoResolveConflicts;
        _verifyConnectivityAfterSwitch = _services.Settings.VerifyConnectivityAfterSwitch;
        _autoStart = _services.AutostartManager.IsEnabled();

        _loading = false;
        OnPropertyChanged(nameof(SelectedVpnClientOption));
        OnPropertyChanged(nameof(ZapretPath));
        OnPropertyChanged(nameof(HappPath));
        OnPropertyChanged(nameof(V2rayNPath));
        OnPropertyChanged(nameof(AmneziaVpnPath));
        OnPropertyChanged(nameof(WarpPath));
        OnPropertyChanged(nameof(NekorayPath));
        OnPropertyChanged(nameof(HysteriaPath));
        OnPropertyChanged(nameof(AutoConnectHapp));
        OnPropertyChanged(nameof(V2rayNEnableTun));
        OnPropertyChanged(nameof(HideHappWindow));
        OnPropertyChanged(nameof(AutoStart));
        OnPropertyChanged(nameof(StartMinimized));
        OnPropertyChanged(nameof(AnimateOrbitalSphere));
        OnPropertyChanged(nameof(AutoResolveConflicts));
        OnPropertyChanged(nameof(VerifyConnectivityAfterSwitch));
    }
    private void SaveSettingsWithNotice() { _services.Save(); Host.SettingsSaved(); }
    public event Action<string, string>? ProxyToolDiscovered;
    private async Task DiscoverAsync()
    {
        DetectedComponentPaths paths = await _services.DiscoverPathsAsync(LifetimeToken);
        if (IsDisposed) { return; }
        await Ui.InvokeAsync(() =>
        {
            if (IsDisposed) { return; }
            if (!string.IsNullOrWhiteSpace(paths.Zapret)) { ZapretPath = paths.Zapret; }
            if (!string.IsNullOrWhiteSpace(paths.Happ)) { HappPath = paths.Happ; }
            if (!string.IsNullOrWhiteSpace(paths.V2rayN)) { V2rayNPath = paths.V2rayN; }
            if (!string.IsNullOrWhiteSpace(paths.Amnezia)) { AmneziaVpnPath = paths.Amnezia; }
            if (!string.IsNullOrWhiteSpace(paths.Warp)) { WarpPath = paths.Warp; }
            if (!string.IsNullOrWhiteSpace(paths.Nekoray)) { NekorayPath = paths.Nekoray; }
            if (!string.IsNullOrWhiteSpace(paths.Hysteria)) { HysteriaPath = paths.Hysteria; }
            ProxyToolDiscovered?.Invoke(paths.ProxiFyre, paths.TelegramWsProxy);
        });
    }
}
