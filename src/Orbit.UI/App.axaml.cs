using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Orbit.Core.Domain;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;
using Orbit.UI.Views;

namespace Orbit.UI;

public sealed partial class App : Application, IDisposable
{
    private AppController? _controller;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private SetupWindow? _setupWindow;
    private OrbitalSphereWindow? _sphereWindow;
    private TrayMenuWindow? _trayMenuWindow;
    private Win32TrayIconService? _win32Tray;
    private TrayIcon? _fallbackTrayIcon;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _showEventCts;
    private (OperationMode Mode, bool Busy, bool Error)? _lastIconState;
    private string? _lastTooltipText;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _controller = new AppController(Program.ProfileDirectory);
            _viewModel = new MainViewModel(_controller);
            _mainWindow = new MainWindow(_viewModel);
            _sphereWindow = new OrbitalSphereWindow(_viewModel);

            _sphereWindow.HoverExpandRequested += () =>
            {
                if (_setupWindow is null && (_mainWindow?.IsVisible != true || _mainWindow.IsCollapsing))
                { ExpandFromSphereToCapsule(autoCollapseOnLeave: true); }
            };
            _sphereWindow.ExpandRequested += () => ExpandFromSphereToCapsule(autoCollapseOnLeave: false);
            _mainWindow.HideToTrayRequested += HideAllToTray;
            _viewModel.RequestShowWindow += () => ExpandFromSphereToCapsule(autoCollapseOnLeave: false);
            _viewModel.RequestSetup += async () => await ShowSetupAsync();
            _viewModel.RequestCollapseToSphere += CollapseToOrbitalSphere;
            _viewModel.RequestExitApplication += () => ShutdownCleanly(desktop);
            _viewModel.TrayStateChanged += UpdateTrayPresentation;

            InitializeTrayIcon(desktop);
            StartSingleInstanceListener();

            desktop.MainWindow = _sphereWindow;
            desktop.ShutdownRequested += (_, _) =>
            {
                _hoverWatchTimer?.Stop();
                CleanupResources();
            };

            // Phase 2 ORBIT launch: appear centered as orbital sphere, then auto-morph into capsule unless started minimized
            _sphereWindow.PositionDefaultIfUnset();
            _sphereWindow.Show();
            _sphereWindow.Activate();

            bool startMinimized = (Program.StartHidden || _controller.Settings.StartMinimized) && !_controller.NeedsFirstRunWizard();
            if (!startMinimized)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1150);
                    Dispatcher.UIThread.Post(async () =>
                    {
                        ExpandFromSphereToCapsule(autoCollapseOnLeave: false);
                        if (_controller?.NeedsFirstRunWizard() == true) { await ShowSetupAsync(); }
                    });
                });
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task ShowSetupAsync()
    {
        AppController? controller = _controller;
        MainViewModel? viewModel = _viewModel;
        MainWindow? owner = _mainWindow;
        if (controller is null || viewModel is null || owner is null) { return; }
        if (_setupWindow is not null) { _setupWindow.Activate(); return; }
        if (viewModel.IsBusy || viewModel.IsAutoSelecting) { return; }
        controller.IsSetupInProgress = true;
        try
        {
            await viewModel.Initialization;
            ExpandFromSphereToCapsule();
            _setupWindow = new SetupWindow(new SetupViewModel(controller));
            owner.Opacity = 0;
            await _setupWindow.ShowDialog(owner);
            await viewModel.RefreshAfterSetupAsync();
        }
        catch (Exception ex)
        {
            viewModel.ReportSetupError(ex);
        }
        finally
        {
            owner.Opacity = 1;
            _setupWindow = null;
            controller.IsSetupInProgress = false;
        }
    }

    private void InitializeTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            _trayMenuWindow = new TrayMenuWindow(_viewModel);
            _trayMenuWindow.OpenPanelRequested += ExpandFromSphereToCapsule;
            _trayMenuWindow.ShowSphereRequested += CollapseToOrbitalSphere;
            _trayMenuWindow.ExitRequested += () => ShutdownCleanly(desktop);

            _win32Tray = new Win32TrayIconService(_controller?.Logger);
            _win32Tray.LeftClicked += () => Dispatcher.UIThread.Post(() =>
            {
                _trayMenuWindow?.HideMenu();
                TogglePrimaryUi();
            });
            _win32Tray.RightClicked += cursorPx => Dispatcher.UIThread.Post(() =>
            {
                if (_trayMenuWindow is null)
                {
                    return;
                }

                if (_trayMenuWindow.IsVisible)
                {
                    _trayMenuWindow.HideMenu();
                    return;
                }

                _trayMenuWindow.ShowAtCursor(cursorPx);
            });

            UpdateTrayPresentation();
            return;
        }

        _fallbackTrayIcon = new TrayIcon
        {
            ToolTipText = "ORBIT",
            IsVisible = true
        };
        _fallbackTrayIcon.Clicked += (_, _) => TogglePrimaryUi();
        UpdateTrayPresentation();
        TrayIcon.SetIcons(this, [_fallbackTrayIcon]);
        _ = desktop;
    }

    private void UpdateTrayPresentation()
    {
        if (_viewModel is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel is null)
            {
                return;
            }

            string vpnLabel = _viewModel.VpnSwitchLabel;
            string modeShort = _viewModel.CurrentMode switch
            {
                OperationMode.Zapret => "ZAPRET",
                OperationMode.Hybrid => "ГИБРИД",
                OperationMode.Vpn => string.IsNullOrEmpty(_viewModel.PingText) ? vpnLabel : $"{vpnLabel} · {_viewModel.PingText}",
                _ => "ВЫКЛ"
            };
            string nextTooltip = _viewModel.IsBusy ? "ORBIT: Переключаю…" : $"ORBIT: {modeShort}";

            if (_win32Tray is not null)
            {
                _win32Tray.UpdateState(_viewModel.CurrentMode, _viewModel.IsBusy, _viewModel.HasError, nextTooltip);
                return;
            }

            if (_fallbackTrayIcon is null)
            {
                return;
            }

            (OperationMode, bool, bool) iconState = (_viewModel.CurrentMode, _viewModel.IsBusy, _viewModel.HasError);
            if (_lastIconState != iconState)
            {
                _lastIconState = iconState;
                WindowIcon? rendered = TrayIconRenderer.Render(iconState.Item1, iconState.Item2, iconState.Item3);
                if (rendered is not null)
                {
                    _fallbackTrayIcon.Icon = rendered;
                }
            }

            if (!string.Equals(_lastTooltipText, nextTooltip, StringComparison.Ordinal))
            {
                _lastTooltipText = nextTooltip;
                _fallbackTrayIcon.ToolTipText = nextTooltip;
            }
        });
    }

    private DispatcherTimer? _hoverWatchTimer;
    private bool _autoCollapseOnLeave;
    private DateTime? _outsideSinceUtc;

    private void TogglePrimaryUi()
    {
        if (_mainWindow is not null && _mainWindow.IsVisible && !_mainWindow.IsCollapsing)
        {
            CollapseToOrbitalSphere();
            return;
        }

        ExpandFromSphereToCapsule(autoCollapseOnLeave: false);
    }

    private void ExpandFromSphereToCapsule() => ExpandFromSphereToCapsule(autoCollapseOnLeave: false);

    private void ExpandFromSphereToCapsule(bool autoCollapseOnLeave)
    {
        if (_mainWindow is null)
        {
            return;
        }

        _autoCollapseOnLeave = autoCollapseOnLeave;
        _outsideSinceUtc = null;

        if (_sphereWindow is not null)
        {
            _sphereWindow.PositionDefaultIfUnset();
            if (!_sphereWindow.IsVisible)
            {
                _sphereWindow.Show();
            }
        }

        PixelPoint? anchor = _sphereWindow is not null && _sphereWindow.IsVisible
            ? _sphereWindow.Position
            : null;

        _mainWindow.ShowWithMorphReveal(anchor, activate: !autoCollapseOnLeave);

        if (_autoCollapseOnLeave)
        {
            EnsureHoverWatchTimer();
            _hoverWatchTimer?.Start();
        }
        else
        {
            _hoverWatchTimer?.Stop();
        }
    }

    private void CollapseToOrbitalSphere()
    {
        _autoCollapseOnLeave = false;
        _outsideSinceUtc = null;
        _hoverWatchTimer?.Stop();

        if (_sphereWindow is null)
        {
            return;
        }

        if (_mainWindow is not null) { _ = _mainWindow.HideWithMorphAsync(); }
        _sphereWindow.PositionDefaultIfUnset();
        if (!_sphereWindow.IsVisible)
        {
            _sphereWindow.Show();
        }
    }

    private void HideAllToTray()
    {
        _autoCollapseOnLeave = false;
        _outsideSinceUtc = null;
        _hoverWatchTimer?.Stop();

        if (_mainWindow is not null) { _ = _mainWindow.HideWithMorphAsync(); }
        _sphereWindow?.Hide();
    }

    private void EnsureHoverWatchTimer()
    {
        if (_hoverWatchTimer is not null)
        {
            return;
        }

        _hoverWatchTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150)
        };
        _hoverWatchTimer.Tick += (_, _) => OnHoverWatchTick();
    }

    private void OnHoverWatchTick()
    {
        if (!_autoCollapseOnLeave || _mainWindow is null || !_mainWindow.IsVisible)
        {
            _hoverWatchTimer?.Stop();
            _outsideSinceUtc = null;
            return;
        }

        if (!OperatingSystem.IsWindows() || !TryGetCursorScreenPosition(out PixelPoint cursor))
        {
            return;
        }

        bool insideMain = _mainWindow.GetScreenBounds(16).Contains(cursor);
        bool insideSphere = _sphereWindow is not null
            && _sphereWindow.IsVisible
            && _sphereWindow.GetScreenBounds(16).Contains(cursor);
        bool busyOrEditing = (_viewModel is not null && (
                _viewModel.IsBusy
                || _viewModel.IsAutoSelecting
                || _viewModel.IsUpdatingApp))
            || _controller?.IsSetupInProgress == true
            || (_mainWindow.IsActive && _mainWindow.FocusManager?.GetFocusedElement() is Avalonia.Controls.TextBox or Avalonia.Controls.ComboBox)
            || _sphereWindow?.ContextMenu?.IsOpen == true
            || IsLeftMouseButtonPressed();

        if (insideMain || insideSphere || busyOrEditing)
        {
            _outsideSinceUtc = null;
            return;
        }

        DateTime now = DateTime.UtcNow;
        _outsideSinceUtc ??= now;
        if ((now - _outsideSinceUtc.Value).TotalMilliseconds >= 550)
        {
            _outsideSinceUtc = null;
            CollapseToOrbitalSphere();
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool TryGetCursorScreenPosition(out PixelPoint position)
    {
        if (GetCursorPos(out NativePoint pt))
        {
            position = new PixelPoint(pt.X, pt.Y);
            return true;
        }

        position = default;
        return false;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool IsLeftMouseButtonPressed()
    {
        return (GetAsyncKeyState(0x01) & 0x8000) != 0;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private void StartSingleInstanceListener()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
            _showEventCts = new CancellationTokenSource();
            CancellationToken ct = _showEventCts.Token;

            Thread listener = new(() =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        if (_showEvent.WaitOne(500))
                        {
                            Dispatcher.UIThread.Post(ExpandFromSphereToCapsule);
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            })
            {
                IsBackground = true,
                Name = "SingleInstanceActivation"
            };
            listener.Start();
        }
        catch
        {
            // Non-fatal
        }
    }

    private void ShutdownCleanly(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_controller?.IsSetupInProgress == true)
        {
            _setupWindow?.Activate();
            return;
        }
        _trayMenuWindow?.AllowRealClose();
        _sphereWindow?.AllowRealClose();
        _mainWindow?.AllowRealClose();
        CleanupResources();
        desktop.Shutdown();
    }

    public void Dispose() => CleanupResources();

    private void CleanupResources()
    {
        _showEventCts?.Cancel();
        _showEventCts?.Dispose();
        _showEventCts = null;
        _showEvent?.Dispose();
        _showEvent = null;
        _trayMenuWindow?.Close();
        _trayMenuWindow = null;
        _sphereWindow?.Close();
        _sphereWindow = null;
        _win32Tray?.Dispose();
        _win32Tray = null;
        _fallbackTrayIcon?.Dispose();
        _fallbackTrayIcon = null;
        _viewModel?.Dispose();
        _viewModel = null;
        _controller?.Dispose();
        _controller = null;
    }
}
