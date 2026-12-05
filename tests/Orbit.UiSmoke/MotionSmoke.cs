using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Orbit.UI;
using Orbit.UI.Views;

namespace Orbit.UiSmoke;

/// <summary>Runs real Avalonia transitions in memory, without creating an AppController or native windows.</summary>
internal static class MotionSmoke
{
    public static void Run(string output)
    {
        AppBuilder.Configure<App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont().SetupWithoutStarting();
        Directory.CreateDirectory(output);
        MainWindow window = new();
        window.FindControl<Border>("DrawerCard")!.IsVisible = false;
        // Warm up Skia, fonts, and initial layout so the first measured 200 ms transition is not absorbed by cold-start JIT.
        window.Show();
        using (var warmup = window.CaptureRenderedFrame()) { }
        window.Hide();
        Dispatcher.UIThread.RunJobs();
        StackPanel root = window.FindControl<StackPanel>("PanelRoot")!;
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(10));
        Exception? error = null;
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(10) };
        int stage = 0;
        bool intermediateOpen = false;
        bool intermediateClose = false;
        window.ShowWithMorphReveal(activate: false);
        Stopwatch clock = Stopwatch.StartNew();
        timer.Tick += (_, _) =>
        {
            try
            {
                using var frame = window.CaptureRenderedFrame();
                double opacity = root.Opacity;
                if (stage == 0)
                {
                    intermediateOpen |= opacity is > 0.02 and < 0.98;
                    if (clock.ElapsedMilliseconds < 850) { return; }
                    Require(intermediateOpen && opacity > 0.99, "Opening did not render intermediate opacity values.");
                    frame?.Save(Path.Combine(output, "open.png"));
                    _ = window.HideWithMorphAsync();
                    clock.Restart(); stage = 1;
                }
                else if (stage == 1)
                {
                    intermediateClose |= opacity is > 0.02 and < 0.98;
                    if (clock.ElapsedMilliseconds < 90) { return; }
                    Require(window.IsVisible && window.IsCollapsing && intermediateClose, "Collapse disappeared immediately or did not animate.");
                    frame?.Save(Path.Combine(output, "collapsing.png"));
                    window.ShowWithMorphReveal(activate: false);
                    clock.Restart(); stage = 2;
                }
                else if (stage == 2)
                {
                    if (clock.ElapsedMilliseconds < 700) { return; }
                    Require(window.IsVisible && !window.IsCollapsing && opacity > 0.99, "Old collapse completed after reopening.");
                    Require(window.FindControl<Border>("GlassCapsule")!.Opacity > 0.99
                        && window.FindControl<Grid>("MascotHost")!.Opacity > 0.99
                        && window.FindControl<StackPanel>("DockIsland")!.Opacity > 0.99, "Reopened panel contains stale invisible elements.");
                    frame?.Save(Path.Combine(output, "reopened.png"));
                    _ = window.HideWithMorphAsync();
                    clock.Restart(); stage = 3;
                }
                else if (stage == 3 && clock.ElapsedMilliseconds >= 350)
                {
                    Require(!window.IsVisible, "Completed collapse did not hide the window.");
                    window.ShowWithMorphReveal(activate: false);
                    _ = window.HideWithMorphAsync();
                    window.ShowWithMorphReveal(activate: false);
                    clock.Restart(); stage = 4;
                }
                else if (stage == 4 && clock.ElapsedMilliseconds >= 850)
                {
                    Require(window.IsVisible && !window.IsCollapsing && opacity > 0.99, "Rapid reveal/collapse/reveal left the panel hidden.");
                    Console.WriteLine("PASS: rendered opening and closing have intermediate frames; interrupted/rapid transitions keep the final requested panel visible.");
                    stage = 5; stop.Cancel();
                }
            }
            catch (Exception ex) { error = ex; stop.Cancel(); }
        };
        timer.Start();
        try { Dispatcher.UIThread.MainLoop(stop.Token); }
        finally { timer.Stop(); window.AllowRealClose(); window.Close(); }
        if (error is not null) { throw new InvalidOperationException("Animation smoke failed.", error); }
        Require(stage == 5, "Animation smoke timed out.");
    }

    private static void Require(bool condition, string message)
    { if (!condition) { throw new InvalidOperationException(message); } }
}
