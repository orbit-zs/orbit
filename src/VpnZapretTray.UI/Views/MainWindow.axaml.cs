using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using VpnZapretTray.UI.ViewModels;

namespace VpnZapretTray.UI.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel? _viewModel;
    private readonly ScaleTransform _capsuleScale;
    private readonly TranslateTransform _capsuleTranslate;
    private readonly TranslateTransform _mascotTranslate;
    private readonly TranslateTransform _dockTranslate;
    private readonly TranslateTransform _drawerTranslate;
    private bool _allowRealClose;

    public event Action? HideToTrayRequested;

    public MainWindow()
    {
        InitializeComponent();

        _capsuleScale = new ScaleTransform(1, 1);
        _capsuleTranslate = new TranslateTransform(0, 0);
        GlassCapsule.RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative);
        GlassCapsule.RenderTransform = new TransformGroup
        {
            Children = [_capsuleScale, _capsuleTranslate]
        };

        _capsuleScale.Transitions =
        [
            new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(400), Easing = new BackEaseOut() }
        ];
        _capsuleTranslate.Transitions =
        [
            new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(380), Easing = new CubicEaseOut() }
        ];
        GlassCapsule.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(280), Easing = new CubicEaseOut() }
        ];

        _mascotTranslate = new TranslateTransform(0, 0);
        MascotHost.RenderTransform = _mascotTranslate;
        _mascotTranslate.Transitions =
        [
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(420), Easing = new CubicEaseOut() }
        ];
        MascotHost.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(340), Easing = new CubicEaseOut() }
        ];

        _dockTranslate = new TranslateTransform(0, 0);
        DockIsland.RenderTransform = _dockTranslate;
        _dockTranslate.Transitions =
        [
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(360), Easing = new CubicEaseOut() }
        ];
        DockIsland.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(300), Easing = new CubicEaseOut() }
        ];

        _drawerTranslate = new TranslateTransform(0, 0);
        DrawerCard.RenderTransform = _drawerTranslate;
        _drawerTranslate.Transitions =
        [
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(240), Easing = new CubicEaseOut() }
        ];
        DrawerCard.Transitions =
        [
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() }
        ];

        Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows())
            {
                DisableWin11Border();
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _viewModel?.CollapseToSphereCommand.Execute(null);
            }
        };
    }

    [SupportedOSPlatform("windows")]
    private void DisableWin11Border()
    {
        try
        {
            IntPtr? hwnd = TryGetPlatformHandle()?.Handle;
            if (!hwnd.HasValue || hwnd.Value == IntPtr.Zero)
            {
                return;
            }

            int noRound = 1; // DWMWCP_DONOTROUND
            _ = DwmSetWindowAttribute(hwnd.Value, 33, ref noRound, sizeof(int));
            int borderNone = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
            _ = DwmSetWindowAttribute(hwnd.Value, 34, ref borderNone, sizeof(int));
        }
        catch
        {
            // Non-fatal
        }
    }

    [SupportedOSPlatform("windows")]
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow(MainViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.DrawerChanged += OnDrawerChanged;
    }

    public void AllowRealClose() => _allowRealClose = true;

    public void ShowWithMorphReveal(PixelPoint? anchorSpherePos = null, bool activate = true)
    {
        // Hover previews must be visible above the foreground app without taking keyboard focus.
        ShowActivated = activate;
        Topmost = !activate;
        // Prepare 3-step cascading morph start state
        GlassCapsule.Opacity = 0;
        _capsuleScale.ScaleX = 0.42;
        _capsuleTranslate.X = -48;

        MascotHost.Opacity = 0;
        _mascotTranslate.Y = 30;

        DockIsland.Opacity = 0;
        _dockTranslate.Y = -14;

        if (!IsVisible)
        {
            Show();
        }

        if (anchorSpherePos.HasValue)
        {
            PositionNearSphere(anchorSpherePos.Value);
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (activate) { Activate(); }

        // Step 1: Capsule springs open
        Dispatcher.UIThread.Post(() =>
        {
            GlassCapsule.Opacity = 1;
            _capsuleScale.ScaleX = 1;
            _capsuleTranslate.X = 0;
        }, DispatcherPriority.Render);

        // Step 2: Pop-out mascot rises out of right side (+120ms)
        _ = Task.Run(async () =>
        {
            await Task.Delay(120);
            Dispatcher.UIThread.Post(() =>
            {
                MascotHost.Opacity = 1;
                _mascotTranslate.Y = 0;
            });

            // Step 3: Floating dock drops in below capsule (+120ms)
            await Task.Delay(120);
            Dispatcher.UIThread.Post(() =>
            {
                DockIsland.Opacity = 1;
                _dockTranslate.Y = 0;
            });
        });
    }

    private void PositionNearSphere(PixelPoint sphereTopLeft)
    {
        Screen? screen = Screens.ScreenFromPoint(sphereTopLeft) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        PixelRect wa = screen.WorkingArea;
        double scale = screen.Scaling > 0 ? screen.Scaling : 1.0;
        int wPx = (int)Math.Round(Width * scale);
        int hPx = (int)Math.Round((Bounds.Height > 120 ? Bounds.Height : 370) * scale);
        int sphereW = (int)Math.Round(184 * scale);
        int sphereH = (int)Math.Round(208 * scale);
        int margin = (int)Math.Round(14 * scale);
        int gap = (int)Math.Round(10 * scale);

        // Place capsule beside the sphere (prefer left of bottom-right sphere) so the sphere stays visible and spinning
        int x = sphereTopLeft.X - wPx - gap;
        if (x < wa.X + margin)
        {
            int rightCandidate = sphereTopLeft.X + sphereW + gap;
            x = rightCandidate + wPx <= wa.Right - margin
                ? rightCandidate
                : wa.Right - wPx - margin;
        }

        int y = sphereTopLeft.Y + sphereH - hPx;
        if (y < wa.Y + margin)
        {
            y = wa.Y + margin;
        }

        if (y + hPx > wa.Bottom - margin)
        {
            y = wa.Bottom - hPx - margin;
        }

        Position = new PixelPoint(x, y);
    }

    public PixelRect GetScreenBounds(double extraMarginDip = 14)
    {
        double scale = Screens.ScreenFromWindow(this)?.Scaling ?? 1.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        int pad = (int)Math.Round(extraMarginDip * scale);
        int wPx = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        int hPx = (int)Math.Round((Bounds.Height > 120 ? Bounds.Height : 370) * scale);
        return new PixelRect(Position.X - pad, Position.Y - pad, wPx + (pad * 2), hPx + (pad * 2));
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowRealClose && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnDrawerChanged(int drawerIndex)
    {
        if (drawerIndex < 0)
        {
            return;
        }

        DrawerCard.Opacity = 0;
        _drawerTranslate.Y = -12;
        Dispatcher.UIThread.Post(() =>
        {
            DrawerCard.Opacity = 1;
            _drawerTranslate.Y = 0;
        }, DispatcherPriority.Loaded);
    }

    private void OnCapsulePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnHideToTrayClick(object? sender, RoutedEventArgs e)
    {
        if (HideToTrayRequested is not null)
        {
            HideToTrayRequested.Invoke();
            return;
        }

        Hide();
    }

    private void OnHotkeyBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb)
        {
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        if (e.Key is Key.Back or Key.Delete)
        {
            tb.Text = string.Empty;
            e.Handled = true;
            return;
        }

        List<string> parts = [];
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Win");
        }

        string? keyName = MapKeyToken(e.Key);
        if (parts.Count == 0 || string.IsNullOrEmpty(keyName))
        {
            return;
        }

        parts.Add(keyName);
        tb.Text = string.Join("+", parts);
        e.Handled = true;
    }

    private static string? MapKeyToken(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return key.ToString();
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }

        if (key is >= Key.F1 and <= Key.F24)
        {
            return key.ToString();
        }

        return key switch
        {
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Escape => "Esc",
            Key.Tab => "Tab",
            Key.Home => "Home",
            Key.End => "End",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            _ => null
        };
    }

    private async void OnBrowseZapretClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Выберите папку zapret (где лежит service.bat)",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            string? path = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                _viewModel.ZapretPath = path;
            }
        }
    }

    private async void OnBrowseHappClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите Happ.exe", "Happ.exe", ["Happ.exe", "*.exe"], p => _viewModel!.HappPath = p);

    private async void OnBrowseV2rayNClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите v2rayN.exe", "v2rayN.exe", ["v2rayN.exe", "*.exe"], p => _viewModel!.V2rayNPath = p);

    private async void OnBrowseAmneziaClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите AmneziaVPN.exe", "AmneziaVPN.exe", ["AmneziaVPN.exe", "*.exe"], p => _viewModel!.AmneziaVpnPath = p);

    private async void OnBrowseWarpClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите Cloudflare WARP.exe", "WARP", ["Cloudflare WARP.exe", "warp-cli.exe", "*.exe"], p => _viewModel!.WarpPath = p);

    private async void OnBrowseNekorayClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите nekobox.exe / nekoray.exe", "Nekoray", ["nekobox.exe", "nekoray.exe", "*.exe"], p => _viewModel!.NekorayPath = p);

    private async void OnBrowseHysteriaClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите hysteria.exe или конфиг", "Hysteria", ["hysteria*.exe", "*.yaml", "*.json", "*.*"], p => _viewModel!.HysteriaPath = p);

    private async void OnBrowseProxiFyreClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите ProxiFyre.exe", "ProxiFyre.exe", ["ProxiFyre.exe", "*.exe"], p => _viewModel!.HybridProxiFyrePath = p);

    private async void OnLaunchAppWithProxyClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Запустить приложение через SOCKS5 прокси", "Приложения", ["*.exe"], p => _viewModel!.LaunchAppWithHybridProxy(p));

    private async void OnAddServiceToHybridClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not Control { DataContext: ServiceProbeTileView tile })
        {
            return;
        }

        await _viewModel.AddServiceDomainsToHybridAsync(tile.Domains, tile.DisplayName);
    }

    private async Task BrowseExecutableAsync(string title, string filterName, string[] patterns, Action<string> apply)
    {
        if (_viewModel is null)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName) { Patterns = patterns }
            ]
        });

        if (files.Count > 0)
        {
            string? path = files[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                apply(path);
            }
        }
    }

    private async void OnExportDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить диагностический пакет",
            SuggestedFileName = $"vpnzaprettray-diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
            FileTypeChoices =
            [
                new FilePickerFileType("ZIP Archive") { Patterns = ["*.zip"] }
            ]
        });

        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await _viewModel.ExportDiagnosticsToPathAsync(path);
        }
    }
}
