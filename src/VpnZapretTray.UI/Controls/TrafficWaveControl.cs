using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using VpnZapretTray.Core.Domain;

namespace VpnZapretTray.UI.Controls;

/// <summary>
/// Renders a smooth animated dual-layer sine telemetry wave at the bottom of the ORBIT capsule
/// and inside the Diagnostics drawer, tinted by the active operation mode.
/// </summary>
public sealed class TrafficWaveControl : Control
{
    public static readonly StyledProperty<OperationMode> ModeProperty =
        AvaloniaProperty.Register<TrafficWaveControl, OperationMode>(nameof(Mode), OperationMode.Off);

    public static readonly StyledProperty<bool> ShowNodesProperty =
        AvaloniaProperty.Register<TrafficWaveControl, bool>(nameof(ShowNodes), false);

    private static readonly ModePalette OffPalette = CreatePalette("#9D7BFF", 55, 150, 65);
    private static readonly ModePalette ZapretPalette = CreatePalette("#38E1FF", 110, 230, 100);
    private static readonly ModePalette HybridPalette = CreatePalette("#FFB020", 110, 230, 100);
    private static readonly ModePalette VpnPalette = CreatePalette("#2EE8A5", 110, 230, 100);

    private readonly DispatcherTimer _timer;
    private double _phase;

    private sealed record ModePalette(IBrush GlowBrush, IBrush MainBrush, Pen GlowPen, Pen SubPen, Pen MainPen);

    private static ModePalette CreatePalette(string hex, byte glowA, byte mainA, byte subA)
    {
        Color primary = Color.Parse(hex);
        IBrush glowBrush = new SolidColorBrush(Color.FromArgb(glowA, primary.R, primary.G, primary.B));
        IBrush mainBrush = new SolidColorBrush(Color.FromArgb(mainA, primary.R, primary.G, primary.B));
        IBrush subBrush = new SolidColorBrush(Color.FromArgb(subA, primary.R, primary.G, primary.B));
        return new ModePalette(
            glowBrush,
            mainBrush,
            new Pen(glowBrush, 4.2),
            new Pen(subBrush, 1.1),
            new Pen(mainBrush, 1.6));
    }

    public TrafficWaveControl()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, (_, _) =>
        {
            if (!IsVisible || (TopLevel.GetTopLevel(this) is Window hostWindow && !hostWindow.IsVisible))
            {
                return;
            }

            double speed = Mode == OperationMode.Off ? 0.045 : 0.11;
            _phase += speed;
            if (_phase > Math.PI * 200)
            {
                _phase -= Math.PI * 200;
            }

            InvalidateVisual();
        });
    }

    public OperationMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public bool ShowNodes
    {
        get => GetValue(ShowNodesProperty);
        set => SetValue(ShowNodesProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w < 8 || h < 8)
        {
            return;
        }

        ModePalette palette = Mode switch
        {
            OperationMode.Zapret => ZapretPalette,
            OperationMode.Hybrid => HybridPalette,
            OperationMode.Vpn => VpnPalette,
            _ => OffPalette
        };

        double amp1 = Mode == OperationMode.Off ? h * 0.16 : h * 0.28;
        double amp2 = Mode == OperationMode.Off ? h * 0.10 : h * 0.18;
        double midY = h * 0.56;

        StreamGeometry wave1 = BuildWaveGeometry(w, midY, amp1, 2.3, _phase, 0.0);
        StreamGeometry wave2 = BuildWaveGeometry(w, midY + 2, amp2, 3.1, -_phase * 0.72, 1.4);

        // Soft outer glow pass
        context.DrawGeometry(null, palette.GlowPen, wave1);
        // Secondary harmonic wave
        context.DrawGeometry(null, palette.SubPen, wave2);
        // Primary crisp telemetry line
        context.DrawGeometry(null, palette.MainPen, wave1);

        if (ShowNodes || Mode != OperationMode.Off)
        {
            int count = ShowNodes ? 5 : 3;
            for (int i = 1; i <= count; i++)
            {
                double t = (double)i / (count + 1);
                double x = t * w;
                double y = EvaluateWave(t, w, midY, amp1, 2.3, _phase);
                context.DrawEllipse(palette.GlowBrush, null, new Point(x, y), 4.2, 4.2);
                context.DrawEllipse(palette.MainBrush, null, new Point(x, y), 2.1, 2.1);
            }
        }
    }

    private static StreamGeometry BuildWaveGeometry(
        double width,
        double midY,
        double amplitude,
        double cycles,
        double phase,
        double phaseOffset)
    {
        StreamGeometry geom = new();
        using StreamGeometryContext ctx = geom.Open();
        const int steps = 48;

        for (int i = 0; i <= steps; i++)
        {
            double t = (double)i / steps;
            double x = t * width;
            double y = EvaluateWave(t, width, midY, amplitude, cycles, phase + phaseOffset);
            if (i == 0)
            {
                ctx.BeginFigure(new Point(x, y), false);
            }
            else
            {
                ctx.LineTo(new Point(x, y));
            }
        }

        ctx.EndFigure(false);
        return geom;
    }

    private static double EvaluateWave(double t, double width, double midY, double amplitude, double cycles, double phase)
    {
        _ = width;
        // Fade amplitude smoothly near left and right capsule edges
        double envelope = Math.Sin(t * Math.PI);
        double primary = Math.Sin((t * cycles * Math.PI * 2.0) + phase);
        double secondary = 0.35 * Math.Cos((t * cycles * 1.7 * Math.PI * 2.0) - (phase * 0.6));
        return midY + ((primary + secondary) * amplitude * envelope);
    }
}
