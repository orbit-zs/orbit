using System.Windows.Input;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.UI.Controls;

public sealed partial class ModeSegmentedSwitch : UserControl
{
    public static readonly StyledProperty<OperationMode> SelectedModeProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, OperationMode>(nameof(SelectedMode), OperationMode.Off);

    public static readonly StyledProperty<bool> ZapretRunningProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, bool>(nameof(ZapretRunning));

    public static readonly StyledProperty<bool> HappRunningProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, bool>(nameof(HappRunning));

    public static readonly StyledProperty<string> ZapretSubtitleProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, string>(nameof(ZapretSubtitle), string.Empty);

    public static readonly StyledProperty<string> VpnSubtitleProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, string>(nameof(VpnSubtitle), string.Empty);

    public static readonly StyledProperty<string> VpnLabelProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, string>(nameof(VpnLabel), "HAPP");

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, bool>(nameof(IsCompact));

    public static readonly StyledProperty<ICommand?> ZapretCommandProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, ICommand?>(nameof(ZapretCommand));

    public static readonly StyledProperty<ICommand?> OffCommandProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, ICommand?>(nameof(OffCommand));

    public static readonly StyledProperty<ICommand?> VpnCommandProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, ICommand?>(nameof(VpnCommand));

    public static readonly StyledProperty<ICommand?> HybridCommandProperty =
        AvaloniaProperty.Register<ModeSegmentedSwitch, ICommand?>(nameof(HybridCommand));

    private static readonly IBrush OffPillBg = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse("#D08E6CFF"), 0), new GradientStop(Color.Parse("#D06142D6"), 1)]
    };

    private static readonly IBrush ZapretPillBg = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse("#E63AE4FF"), 0), new GradientStop(Color.Parse("#E60BA7CC"), 1)]
    };

    private static readonly IBrush HybridPillBg = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse("#E6FFC53D"), 0), new GradientStop(Color.Parse("#E6E08200"), 1)]
    };

    private static readonly IBrush VpnPillBg = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse("#E632EDA9"), 0), new GradientStop(Color.Parse("#E60FA372"), 1)]
    };

    private static readonly IBrush OffPillBorder = Brush.Parse("#99C4B5FD");
    private static readonly IBrush ZapretPillBorder = Brush.Parse("#B099F6FF");
    private static readonly IBrush HybridPillBorder = Brush.Parse("#B0FFE08A");
    private static readonly IBrush VpnPillBorder = Brush.Parse("#B099F6D8");

    private static readonly BoxShadows OffShadow = BoxShadows.Parse("0 0 18 1 #667C5CFF");
    private static readonly BoxShadows ZapretShadow = BoxShadows.Parse("0 0 22 2 #7722D3EE");
    private static readonly BoxShadows HybridShadow = BoxShadows.Parse("0 0 22 2 #77FFB020");
    private static readonly BoxShadows VpnShadow = BoxShadows.Parse("0 0 22 2 #7710B981");

    private static readonly IBrush TextOnLightPill = Brush.Parse("#081018");
    private static readonly IBrush TextOnVioletPill = Brush.Parse("#F7F5FF");
    private static readonly IBrush TextMuted = Brush.Parse("#8E97AD");

    private readonly TranslateTransform _pillTransform;

    public ModeSegmentedSwitch()
    {
        InitializeComponent();

        _pillTransform = new TranslateTransform();
        SlidingPill.RenderTransform = _pillTransform;
        _pillTransform.Transitions =
        [
            new DoubleTransition
            {
                Property = TranslateTransform.XProperty,
                Duration = TimeSpan.FromMilliseconds(280),
                Easing = new BackEaseOut()
            }
        ];

        SegmentsGrid.SizeChanged += (_, _) => UpdateVisualState();
        UpdateVisualState();
    }

    public OperationMode SelectedMode
    {
        get => GetValue(SelectedModeProperty);
        set => SetValue(SelectedModeProperty, value);
    }

    public bool ZapretRunning
    {
        get => GetValue(ZapretRunningProperty);
        set => SetValue(ZapretRunningProperty, value);
    }

    public bool HappRunning
    {
        get => GetValue(HappRunningProperty);
        set => SetValue(HappRunningProperty, value);
    }

    public string ZapretSubtitle
    {
        get => GetValue(ZapretSubtitleProperty);
        set => SetValue(ZapretSubtitleProperty, value);
    }

    public string VpnSubtitle
    {
        get => GetValue(VpnSubtitleProperty);
        set => SetValue(VpnSubtitleProperty, value);
    }

    public string VpnLabel
    {
        get => GetValue(VpnLabelProperty);
        set => SetValue(VpnLabelProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public ICommand? ZapretCommand
    {
        get => GetValue(ZapretCommandProperty);
        set => SetValue(ZapretCommandProperty, value);
    }

    public ICommand? OffCommand
    {
        get => GetValue(OffCommandProperty);
        set => SetValue(OffCommandProperty, value);
    }

    public ICommand? VpnCommand
    {
        get => GetValue(VpnCommandProperty);
        set => SetValue(VpnCommandProperty, value);
    }

    public ICommand? HybridCommand
    {
        get => GetValue(HybridCommandProperty);
        set => SetValue(HybridCommandProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SelectedModeProperty || change.Property == VpnLabelProperty)
        {
            UpdateVisualState();
        }
    }

    private void UpdateVisualState()
    {
        VpnTitle.Text = string.IsNullOrWhiteSpace(VpnLabel) ? "VPN" : VpnLabel;

        double totalWidth = SegmentsGrid.Bounds.Width;
        if (totalWidth > 16)
        {
            const double gap = 4.0;
            double segWidth = (totalWidth - (gap * 3)) / 4.0;
            // Order: [0: ВЫКЛ] [1: ZAPRET] [2: ГИБРИД] [3: VPN]
            _pillTransform.X = SelectedMode switch
            {
                OperationMode.Off => 0,
                OperationMode.Zapret => segWidth + gap,
                OperationMode.Hybrid => (segWidth + gap) * 2,
                OperationMode.Vpn => (segWidth + gap) * 3,
                _ => 0
            };
        }

        switch (SelectedMode)
        {
            case OperationMode.Zapret:
                SlidingPill.Background = ZapretPillBg;
                SlidingPill.BorderBrush = ZapretPillBorder;
                SlidingPill.BoxShadow = ZapretShadow;
                OffTitle.Foreground = TextMuted;
                ZapretTitle.Foreground = TextOnLightPill;
                HybridTitle.Foreground = TextMuted;
                VpnTitle.Foreground = TextMuted;
                break;

            case OperationMode.Hybrid:
                SlidingPill.Background = HybridPillBg;
                SlidingPill.BorderBrush = HybridPillBorder;
                SlidingPill.BoxShadow = HybridShadow;
                OffTitle.Foreground = TextMuted;
                ZapretTitle.Foreground = TextMuted;
                HybridTitle.Foreground = TextOnLightPill;
                VpnTitle.Foreground = TextMuted;
                break;

            case OperationMode.Vpn:
                SlidingPill.Background = VpnPillBg;
                SlidingPill.BorderBrush = VpnPillBorder;
                SlidingPill.BoxShadow = VpnShadow;
                OffTitle.Foreground = TextMuted;
                ZapretTitle.Foreground = TextMuted;
                HybridTitle.Foreground = TextMuted;
                VpnTitle.Foreground = TextOnLightPill;
                break;

            default:
                SlidingPill.Background = OffPillBg;
                SlidingPill.BorderBrush = OffPillBorder;
                SlidingPill.BoxShadow = OffShadow;
                OffTitle.Foreground = TextOnVioletPill;
                ZapretTitle.Foreground = TextMuted;
                HybridTitle.Foreground = TextMuted;
                VpnTitle.Foreground = TextMuted;
                break;
        }
    }

    private void OnOffClick(object? sender, RoutedEventArgs e)
    {
        if (OffCommand?.CanExecute(null) == true)
        {
            OffCommand.Execute(null);
        }
    }

    private void OnZapretClick(object? sender, RoutedEventArgs e)
    {
        if (ZapretCommand?.CanExecute(null) == true)
        {
            ZapretCommand.Execute(null);
        }
    }

    private void OnHybridClick(object? sender, RoutedEventArgs e)
    {
        if (HybridCommand?.CanExecute(null) == true)
        {
            HybridCommand.Execute(null);
        }
    }

    private void OnVpnClick(object? sender, RoutedEventArgs e)
    {
        if (VpnCommand?.CanExecute(null) == true)
        {
            VpnCommand.Execute(null);
        }
    }
}
