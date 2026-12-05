using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Orbit.Core.Domain;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;

namespace Orbit.UI.Views;

public sealed partial class OrbitalSphereWindow : Window
{
    public const double LogicalWidth = 184;
    public const double LogicalHeight = 208;
    private readonly MainViewModel? _viewModel;
    private readonly DispatcherTimer _hoverExpandTimer;
    private readonly HoverActivation _hoverActivation = new();
    private readonly Stopwatch _hoverClock = Stopwatch.StartNew();
    private readonly ScaleTransform _rippleScale;
    private Bitmap? _bmpOff;
    private Bitmap? _bmpZapret;
    private Bitmap? _bmpVpn;

    private PixelPoint _pointerDownScreen;
    private PixelPoint _windowStartPos;
    private bool _isDragging;
    private bool _movedDuringPress;
    private DateTimeOffset _lastClickUtc = DateTimeOffset.MinValue;
    private bool _allowClose;
    private bool _hasPositioned;
    private (OperationMode Mode, bool Busy, string VpnLabel, string PingText, bool Spin)? _lastAppearanceState;

    public event Action? ExpandRequested;
    public event Action? HoverExpandRequested;

    public OrbitalSphereWindow()
    {
        InitializeComponent();
        FloatingWindowLayer.Attach(this);
        LoadPortraits();

        _rippleScale = new ScaleTransform(1, 1);
        RippleRing.RenderTransform = _rippleScale;
        _rippleScale.Transitions =
        [
            new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(420), Easing = new CubicEaseOut() },
            new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(420), Easing = new CubicEaseOut() }
        ];

        _hoverExpandTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _hoverExpandTimer.Tick += (_, _) => CheckHover();

        Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows())
            {
                DisableWin11Border();
            }
        };

        ScalingChanged += (_, _) =>
        {
            // Never reuse a physical size supplied for a different monitor's DPI.
            Width = LogicalWidth;
            Height = LogicalHeight;
            if (_isDragging && TryGetPhysicalCursor(out PixelPoint cursor))
            { _windowStartPos = Position; _pointerDownScreen = cursor; }
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
            {
                _hoverActivation.Reset();
                if (IsVisible) { _hoverExpandTimer.Start(); }
                else { _hoverExpandTimer.Stop(); _isDragging = false; }
            }
        };

        PointerCaptureLost += (_, _) => { _isDragging = false; _hoverActivation.Reset(); };
        PointerPressed += OnSpherePointerPressed;
        PointerMoved += OnSpherePointerMoved;
        PointerReleased += OnSpherePointerReleased;

        BuildContextMenu();
    }

    private void CheckHover()
    {
        bool inside = IsPointerOver;
        if (OperatingSystem.IsWindows())
        {
            inside = GetCursorPos(out NativePoint cursor)
                && GetScreenBounds(extraMarginDip: 0).Contains(new PixelPoint(cursor.X, cursor.Y));
        }
        bool suppressed = _isDragging || ContextMenu?.IsOpen == true
            || (_viewModel is not null && (_viewModel.IsBusy || _viewModel.IsAutoSelecting || _viewModel.IsUpdatingApp));
        if (_hoverActivation.Update(IsVisible && inside, suppressed, _hoverClock.Elapsed))
        { HoverExpandRequested?.Invoke(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [SupportedOSPlatform("windows")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint position);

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

    public OrbitalSphereWindow(MainViewModel viewModel)
        : this()
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.TrayStateChanged += UpdateAppearance;
        UpdateAppearance();
    }

    public void AllowRealClose() => _allowClose = true;

    public void PositionDefaultIfUnset()
    {
        if (_hasPositioned)
        {
            return;
        }

        Screen? screen = Screens.Primary;
        if (screen is null)
        {
            return;
        }

        Position = CalculateDefaultPosition(screen.WorkingArea, Width, Height, screen.Scaling);
        _hasPositioned = true;
    }

    public static PixelPoint CalculateDefaultPosition(PixelRect workingArea, double width, double height, double scaling)
    {
        double scale = scaling > 0 ? scaling : 1.0;
        int wPx = (int)Math.Round(width * scale);
        int hPx = (int)Math.Round(height * scale);
        int margin = (int)Math.Round(18 * scale);

        int x = Math.Max(workingArea.X + margin, workingArea.Right - wPx - margin);
        int y = Math.Max(workingArea.Y + margin, workingArea.Bottom - hPx - margin);
        return new PixelPoint(x, y);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void LoadPortraits()
    {
        _bmpOff = MascotAssetLoader.LoadSprite(OperationMode.Off);
        _bmpZapret = MascotAssetLoader.LoadSprite(OperationMode.Zapret);
        _bmpVpn = MascotAssetLoader.LoadSprite(OperationMode.Vpn);
        SpherePortrait.Source = _bmpOff;
    }

    private void BuildContextMenu()
    {
        ContextMenu menu = new();
        MenuItem expandItem = new() { Header = "Развернуть ORBIT" };
        expandItem.Click += (_, _) => ExpandRequested?.Invoke();

        MenuItem cycleItem = new() { Header = "Переключить режим" };
        cycleItem.Click += (_, _) => _viewModel?.CycleModeCommand.Execute(null);

        MenuItem hideItem = new() { Header = "Скрыть в системный трей" };
        hideItem.Click += (_, _) => Hide();

        MenuItem exitItem = new() { Header = "Выход" };
        exitItem.Click += (_, _) => _viewModel?.ExitApplicationCommand.Execute(null);

        menu.Items.Add(expandItem);
        menu.Items.Add(cycleItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(hideItem);
        menu.Items.Add(exitItem);
        ContextMenu = menu;
    }

    private void UpdateAppearance()
    {
        if (_viewModel is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            OperationMode mode = _viewModel.CurrentMode;
            bool spin = _viewModel.AnimateOrbitalSphere;
            var key = (mode, _viewModel.IsBusy, _viewModel.VpnSwitchLabel, _viewModel.PingText, spin);
            if (_lastAppearanceState == key)
            {
                return;
            }

            _lastAppearanceState = key;
            OrbitArc1.Classes.Set("spinning", spin);
            OrbitArc2.Classes.Set("spinning", spin);
            SpherePortrait.Source = mode switch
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

            Color glowCenter = Color.FromArgb(84, accent.R, accent.G, accent.B);
            Color glowEdge = Color.FromArgb(0, accent.R, accent.G, accent.B);
            SphereGlow.Fill = new RadialGradientBrush
            {
                GradientStops = [new GradientStop(glowCenter, 0.52), new GradientStop(glowEdge, 1.0)]
            };

            OrbitArc1.Stroke = new SolidColorBrush(Color.FromArgb(210, accent.R, accent.G, accent.B));
            OrbitArc2.Stroke = new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B));
            MedallionBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(190, accent.R, accent.G, accent.B));
            RippleRing.Stroke = new SolidColorBrush(Color.FromArgb(195, accent.R, accent.G, accent.B));
            StatusDot.Fill = new SolidColorBrush(accent);
            StatusLabel.Text = _viewModel.IsBusy
                ? "…"
                : mode switch
                {
                    OperationMode.Zapret => "ZAPRET",
                    OperationMode.Hybrid => "ГИБРИД",
                    OperationMode.Vpn => string.IsNullOrEmpty(_viewModel.PingText)
                        ? _viewModel.VpnSwitchLabel
                        : $"{_viewModel.VpnSwitchLabel} · {_viewModel.PingText}",
                    _ => "ВЫКЛ"
                };
        });
    }

    private void TriggerClickRipple()
    {
        RippleRing.Opacity = 0.95;
        _rippleScale.ScaleX = 1.0;
        _rippleScale.ScaleY = 1.0;

        Dispatcher.UIThread.Post(() =>
        {
            RippleRing.Opacity = 0.0;
            _rippleScale.ScaleX = 1.38;
            _rippleScale.ScaleY = 1.38;
        }, DispatcherPriority.Render);
    }

    private void OnSpherePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _hoverActivation.Reset();
        _isDragging = true;
        _movedDuringPress = false;
        _windowStartPos = Position;
        _pointerDownScreen = TryGetPhysicalCursor(out PixelPoint cursor) ? cursor : this.PointToScreen(e.GetPosition(this));
        e.Pointer.Capture(this);
    }

    private void OnSpherePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        PixelPoint currentScreen = TryGetPhysicalCursor(out PixelPoint cursor) ? cursor : this.PointToScreen(e.GetPosition(this));
        int dx = currentScreen.X - _pointerDownScreen.X;
        int dy = currentScreen.Y - _pointerDownScreen.Y;
        if (Math.Abs(dx) > 5 || Math.Abs(dy) > 5)
        {
            _movedDuringPress = true;
            _hasPositioned = true;
            Position = new PixelPoint(_windowStartPos.X + dx, _windowStartPos.Y + dy);
        }
    }

    private void OnSpherePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        e.Pointer.Capture(null);

        if (_movedDuringPress)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        if ((now - _lastClickUtc).TotalMilliseconds < 450)
        {
            _lastClickUtc = DateTimeOffset.MinValue;
            ExpandRequested?.Invoke();
            return;
        }

        _lastClickUtc = now;
        TriggerClickRipple();

        if (_viewModel is not null && _viewModel.Components.ShowPrivilegeWarning && _viewModel.CurrentMode == OperationMode.Off)
        {
            // If service isn't installed yet, single-click expands the capsule so user sees controls & service setup
            ExpandRequested?.Invoke();
            return;
        }

        _viewModel?.CycleModeCommand.Execute(null);
    }

    public PixelRect GetScreenBounds(double extraMarginDip = 12)
    {
        double scale = RenderScaling;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        int pad = (int)Math.Round(extraMarginDip * scale);
        int wPx = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : Width) * scale);
        int hPx = (int)Math.Round((Bounds.Height > 0 ? Bounds.Height : Height) * scale);
        return new PixelRect(Position.X - pad, Position.Y - pad, wPx + (pad * 2), hPx + (pad * 2));
    }

    private static bool TryGetPhysicalCursor(out PixelPoint position)
    {
        if (OperatingSystem.IsWindows() && GetCursorPos(out NativePoint cursor))
        { position = new PixelPoint(cursor.X, cursor.Y); return true; }
        position = default;
        return false;
    }
}
