using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Orbit.Core.Domain;
using Orbit.UI;
using Orbit.UI.Controls;
using Orbit.UI.Views;

namespace Orbit.UiSmoke;

/// <summary>Renders only in memory: no desktop windows, profiles, services or network operations.</summary>
internal static class VisualSmoke
{
    public static void Run(string outputDirectory)
    {
        AppBuilder.Configure<App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont().SetupWithoutStarting();
        Directory.CreateDirectory(outputDirectory);
        MainWindow window = new();
        window.FindControl<Border>("GlassCapsule")!.IsVisible = false;
        window.FindControl<StackPanel>("DockIsland")!.IsVisible = false;
        window.FindControl<Border>("DrawerCard")!.IsVisible = false;
        window.Show();
        try
        {
            using (var firstFrame = window.CaptureRenderedFrame()) { }
            MascotStageControl mascot = window.GetVisualDescendants().OfType<MascotStageControl>().Single();
            // Inspect the exact extremes of idle/reveal animations without waiting on wall-clock timing.
            mascot.Styles.Clear();
            foreach (Image image in mascot.GetVisualDescendants().OfType<Image>()) { image.Transitions = null; }
            Grid host = window.FindControl<Grid>("MascotHost")!;
            Grid stage = window.FindControl<Grid>("CapsuleStage")!;
            Point stageOrigin = stage.TranslatePoint(default, window)!.Value;
            int floor = (int)Math.Round(stageOrigin.Y + stage.Bounds.Height);
            int jacketX = (int)Math.Round(stageOrigin.X + stage.Bounds.Width - 100);
            foreach (OperationMode mode in Enum.GetValues<OperationMode>())
            {
                mascot.Mode = mode;
                for (int pose = 0; pose < 4; pose++)
                {
                    host.RenderTransform = new TranslateTransform(0, pose >= 2 ? 30 : 0);
                    mascot.FindControl<Grid>("FloatHost")!.RenderTransform = new TranslateTransform(0, pose % 2 == 0 ? 0 : -4);
                    using var tick = window.CaptureRenderedFrame();
                    using RenderTargetBitmap frame = new(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
                    frame.Render(window);
                    byte[] pixels = ReadPixels(frame);
                    int width = frame.PixelSize.Width;
                    if (pixels[((floor - 1) * width + jacketX) * 4 + 3] < 240)
                    { throw new InvalidOperationException($"{mode}/{pose}: levitation exposed the bottom of the sprite."); }
                    for (int y = floor; y < frame.PixelSize.Height; y++)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            if (pixels[(y * width + x) * 4 + 3] != 0)
                            { throw new InvalidOperationException($"{mode}/{pose}: mascot escaped the fixed capsule crop."); }
                        }
                    }
                    frame.Save(Path.Combine(outputDirectory, $"{mode}-{pose}.png"));
                }
            }
            Console.WriteLine("PASS: all four mascot modes stay flush with the capsule floor and inside its crop during idle and reveal (16 rendered poses).");
        }
        finally { window.AllowRealClose(); window.Close(); }
    }

    private static byte[] ReadPixels(Bitmap bitmap)
    {
        int stride = bitmap.PixelSize.Width * 4;
        int length = stride * bitmap.PixelSize.Height;
        IntPtr buffer = Marshal.AllocHGlobal(length);
        try
        {
            bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), buffer, length, stride);
            byte[] pixels = new byte[length];
            Marshal.Copy(buffer, pixels, 0, length);
            return pixels;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
