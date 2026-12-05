using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Orbit.Core.Domain;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;

namespace Orbit.UI.Views;

public sealed partial class TrayMenuWindow : Window
{
    private readonly MainViewModel? _viewModel;
    private Bitmap? _bmpOff;
    private Bitmap? _bmpZapret;
    private Bitmap? _bmpVpn;
    private PixelPoint _lastAnchorCursor;
    private bool _strategiesExpanded;
    private bool _allowClose;
    private bool _suppressDeactivate;
    private string? _lastStrategySignature;

    public event Action? OpenPanelRequested;
    public event Action? ShowSphereRequested;
    public event Action? ExitRequested;

    public TrayMenuWindow()
    {
        InitializeComponent();
        LoadPortraits();

        Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows())
            {
                DisableWin11Border();
            }
        };

        Deactivated += (_, _) =>
        {
            if (!_suppressDeactivate && IsVisible)
            {
                HideMenu();
            }
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                HideMenu();
                e.Handled = true;
            }
        };
    }

    public TrayMenuWindow(MainViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.TrayStateChanged += OnViewModelStateChanged;
        UpdatePresentation();
    }

    public void AllowRealClose() => _allowClose = true;

    public void ShowAtCursor(PixelPoint cursorScreenPx)
    {
        _lastAnchorCursor = cursorScreenPx;
        SetStrategiesExpanded(false);
        UpdatePresentation();

        _suppressDeactivate = true;
        MenuCard.Opacity = 0;

        if (!IsVisible)
        {
            Show();
        }

        RepositionNearAnchor();
        Activate();

        Dispatcher.UIThread.Post(() =>
        {
            RepositionNearAnchor();
            MenuCard.Opacity = 1;
            _suppressDeactivate = false;
        }, DispatcherPriority.Loaded);
    }

    public void HideMenu()
    {
        SetStrategiesExpanded(false);
        Hide();
    }

    public static PixelPoint CalculatePopupPosition(
        PixelRect workingArea,
        PixelPoint cursorScreenPx,
        double widthDip,
        double heightDip,
        double scaling)
    {
        double scale = scaling > 0 ? scaling : 1.0;
        int wPx = (int)Math.Round(widthDip * scale);
        int hPx = (int)Math.Round(heightDip * scale);
        int margin = (int)Math.Round(10 * scale);
        int gap = (int)Math.Round(8 * scale);

        // Place menu above and slightly left of cursor when invoked from bottom-right tray area,
        // otherwise keep cleanly clamped inside the target monitor's working area.
        int x = cursorScreenPx.X - wPx + (int)Math.Round(24 * scale);
        if (x < workingArea.X + margin)
        {
            x = cursorScreenPx.X - (int)Math.Round(16 * scale);
        }

        int y = cursorScreenPx.Y - hPx - gap;
        if (y < workingArea.Y + margin)
        {
            y = cursorScreenPx.Y + gap;
        }

        x = Math.Clamp(x, workingArea.X + margin, Math.Max(workingArea.X + margin, workingArea.Right - wPx - margin));
        y = Math.Clamp(y, workingArea.Y + margin, Math.Max(workingArea.Y + margin, workingArea.Bottom - hPx - margin));
        return new PixelPoint(x, y);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            HideMenu();
            return;
        }

        base.OnClosing(e);
    }

    private void OnViewModelStateChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            UpdatePresentation();
            if (IsVisible)
            {
                RepositionNearAnchor();
            }
        });
    }

    private void LoadPortraits()
    {
        _bmpOff = MascotAssetLoader.LoadSprite(OperationMode.Off);
        _bmpZapret = MascotAssetLoader.LoadSprite(OperationMode.Zapret);
        _bmpVpn = MascotAssetLoader.LoadSprite(OperationMode.Vpn);
        HeaderPortrait.Source = _bmpOff;
    }

    private void RepositionNearAnchor()
    {
        Screen? screen = Screens.ScreenFromPoint(_lastAnchorCursor) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        double widthDip = Width > 0 ? Width : 312;
        double heightDip = Bounds.Height > 80 ? Bounds.Height : 370;
        Position = CalculatePopupPosition(screen.WorkingArea, _lastAnchorCursor, widthDip, heightDip, screen.Scaling);
    }

    private void UpdatePresentation()
    {
        if (_viewModel is null)
        {
            return;
        }

        OperationMode mode = _viewModel.CurrentMode;
        HeaderPortrait.Source = mode switch
        {
            OperationMode.Zapret => _bmpZapret ?? _bmpOff,
            OperationMode.Hybrid => _bmpZapret ?? _bmpVpn ?? _bmpOff,
            OperationMode.Vpn => _bmpVpn ?? _bmpOff,
            _ => _bmpOff
        };

        Color accent = mode switch
        {
            OperationMode.Zapret => Color.Parse("#38E1FF"),
            OperationMode.Hybrid => Color.Parse("#FFB020"),
            OperationMode.Vpn => Color.Parse("#2EE8A5"),
            _ => Color.Parse("#9D7BFF")
        };

        HeaderMedallionBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(190, accent.R, accent.G, accent.B));
        HeaderStatusDot.Fill = new SolidColorBrush(_viewModel.HasError
            ? Color.Parse("#F06565")
            : _viewModel.IsBusy
                ? Color.Parse("#F5A524")
                : accent);

        TopGlowBackdrop.Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.20, 0.0, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.20, 0.0, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.55, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(52, accent.R, accent.G, accent.B), 0.0),
                new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0)
            ]
        };

        string vpnPing = string.IsNullOrEmpty(_viewModel.PingText) ? string.Empty : $" · {_viewModel.PingText}";
        VpnModeTitle.Text = $"{_viewModel.VpnSwitchLabel} VPN{vpnPing}";

        HeaderStatusText.Text = _viewModel.IsBusy
            ? "Переключение режима…"
            : mode switch
            {
                OperationMode.Zapret => "ZAPRET активен",
                OperationMode.Hybrid => "ГИБРИД · Zapret + Proxy",
                OperationMode.Vpn => $"{_viewModel.VpnSwitchLabel}{vpnPing}",
                _ => "Соединение выключено"
            };

        SetModeClass(ZapretModeButton, "active-zapret", mode == OperationMode.Zapret);
        SetModeClass(HybridModeButton, "active-hybrid", mode == OperationMode.Hybrid);
        SetModeClass(VpnModeButton, "active-vpn", mode == OperationMode.Vpn);
        SetModeClass(OffModeButton, "active-off", mode == OperationMode.Off);

        CurrentStrategyText.Text = string.IsNullOrWhiteSpace(_viewModel.Components.SelectedStrategy)
            ? "Не выбрана"
            : System.IO.Path.GetFileNameWithoutExtension(_viewModel.Components.SelectedStrategy);

        RebuildStrategyListIfChanged();
    }

    private void RebuildStrategyListIfChanged()
    {
        if (_viewModel is null)
        {
            return;
        }

        string sig = $"{_viewModel.Components.SelectedStrategy}|{string.Join(";", _viewModel.Components.Strategies)}";
        if (string.Equals(_lastStrategySignature, sig, StringComparison.Ordinal))
        {
            return;
        }

        _lastStrategySignature = sig;
        StrategyListPanel.Children.Clear();

        if (_viewModel.Components.Strategies.Count == 0)
        {
            StrategyListPanel.Children.Add(new TextBlock
            {
                Text = "Стратегии не найдены",
                FontSize = 11.5,
                Foreground = Brush.Parse("#666E84"),
                Margin = new Thickness(8, 6)
            });
            return;
        }

        foreach (string strategy in _viewModel.Components.Strategies)
        {
            bool selected = string.Equals(strategy, _viewModel.Components.SelectedStrategy, StringComparison.OrdinalIgnoreCase);
            string label = System.IO.Path.GetFileNameWithoutExtension(strategy);

            Grid rowGrid = new() { ColumnDefinitions = new ColumnDefinitions("14,*,Auto") };
            Ellipse dot = new()
            {
                Width = 6,
                Height = 6,
                Fill = Brush.Parse(selected ? "#38E1FF" : "#3A4154"),
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock text = new()
            {
                Text = label,
                FontSize = 11.5,
                FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = Brush.Parse(selected ? "#BDF4FF" : "#D6DCF0"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(text, 1);

            rowGrid.Children.Add(dot);
            rowGrid.Children.Add(text);

            Button btn = new()
            {
                Content = rowGrid
            };
            btn.Classes.Add("tray-strategy-item");
            if (selected)
            {
                btn.Classes.Add("selected");
            }

            string captured = strategy;
            btn.Click += (_, _) =>
            {
                _viewModel.SelectStrategyFromTray(captured);
                HideMenu();
            };

            StrategyListPanel.Children.Add(btn);
        }
    }

    private void SetStrategiesExpanded(bool expanded)
    {
        _strategiesExpanded = expanded;
        StrategyScrollViewer.IsVisible = expanded;
        StrategyChevron.Text = expanded ? "▾" : "▸";
    }

    private static void SetModeClass(Button button, string className, bool enabled)
    {
        if (enabled)
        {
            if (!button.Classes.Contains(className))
            {
                button.Classes.Add(className);
            }
        }
        else
        {
            button.Classes.Remove(className);
        }
    }

    private void OnZapretClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        _ = _viewModel?.SwitchModeAsync(OperationMode.Zapret);
    }

    private void OnHybridClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        _ = _viewModel?.SwitchModeAsync(OperationMode.Hybrid);
    }

    private void OnVpnClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        _ = _viewModel?.SwitchModeAsync(OperationMode.Vpn);
    }

    private void OnOffClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        _ = _viewModel?.SwitchModeAsync(OperationMode.Off);
    }

    private void OnToggleStrategiesClick(object? sender, RoutedEventArgs e)
    {
        SetStrategiesExpanded(!_strategiesExpanded);
        Dispatcher.UIThread.Post(RepositionNearAnchor, DispatcherPriority.Loaded);
    }

    private void OnOpenPanelClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        OpenPanelRequested?.Invoke();
    }

    private void OnShowSphereClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        ShowSphereRequested?.Invoke();
    }

    private void OnExitClick(object? sender, RoutedEventArgs e)
    {
        HideMenu();
        ExitRequested?.Invoke();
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
}
