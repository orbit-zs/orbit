using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Orbit.Core.Configuration;
using Orbit.Core.Domain;
using Orbit.UI;
using Orbit.UI.Controls;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;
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
            VerifyDock(window, outputDirectory);
            VerifyDrawers(window, outputDirectory);
            VerifyHotkeysEditor(window, outputDirectory);
        }
        finally { window.AllowRealClose(); window.Close(); }
    }

    private static void VerifyDock(MainWindow window, string outputDirectory)
    {
        window.FindControl<Grid>("CapsuleStage")!.IsVisible = false;
        StackPanel dock = window.FindControl<StackPanel>("DockIsland")!;
        dock.IsVisible = true;
        ToggleButton[] buttons = dock.Children.OfType<ToggleButton>().ToArray();
        foreach (ToggleButton button in buttons) { button.Transitions = null; }
        for (int state = 0; state < 3; state++)
        {
            buttons[^1].IsChecked = state == 2;
            using (var layout = window.CaptureRenderedFrame()) { }
            window.MouseMove(state == 0 ? default : buttons[^1].TranslatePoint(new Point(21, 21), window)!.Value);
            using var tick = window.CaptureRenderedFrame();
            using RenderTargetBitmap frame = new(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height), new Vector(96, 96));
            frame.Render(window);
            byte[] pixels = ReadPixels(frame);
            Point[] centers = buttons.Select(button => button.TranslatePoint(new Point(21, 21), window)!.Value).ToArray();
            for (int y = 0; y < frame.PixelSize.Height; y++)
            {
                for (int x = 0; x < frame.PixelSize.Width; x++)
                {
                    if (pixels[(y * frame.PixelSize.Width + x) * 4 + 3] == 0) { continue; }
                    if (!centers.Any(c => Math.Pow(x + 0.5 - c.X, 2) + Math.Pow(y + 0.5 - c.Y, 2) <= 22 * 22))
                    { throw new InvalidOperationException($"Dock state {state}: opaque pixels outside circular buttons at {x},{y}."); }
                }
            }
            frame.Save(Path.Combine(outputDirectory, $"dock-{state}.png"));
        }
        dock.IsVisible = false;
        Console.WriteLine("PASS: dock has no opaque corners or rectangular shadows in normal, hover and selected states.");
    }

    private static void VerifyDrawers(MainWindow window, string outputDirectory)
    {
        window.FindControl<Grid>("CapsuleStage")!.IsVisible = false;
        window.FindControl<Border>("DrawerCard")!.IsVisible = true;
        Grid header = window.FindControl<Grid>("DrawerHeader")!;
        Grid content = window.FindControl<Grid>("DrawerContent")!;
        ScrollViewer scroll = window.FindControl<ScrollViewer>("DrawerScroll")!;
        Button close = window.FindControl<Button>("DrawerCloseButton")!;
        Grid[] titles = ((Grid)header.Children[0]).Children.OfType<Grid>().ToArray();
        StackPanel[] pages = content.Children.OfType<StackPanel>().ToArray();
        bool clicked = false;
        // Supply a harmless command instead of constructing a live AppController.
        close.Command = new RelayCommand(() => clicked = true);
        for (int page = 0; page < pages.Length; page++)
        {
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].IsVisible = i == page;
                titles[i].IsVisible = i == page;
            }
            // Guarantee overflow even for a short page; this remains an in-memory fixture.
            pages[page].Children.Add(new Border { Height = 600 });
            scroll.Offset = default;
            using (var layout = window.CaptureRenderedFrame()) { }
            ScrollBar bar = scroll.GetVisualDescendants().OfType<ScrollBar>()
                .Single(x => x.Orientation == Avalonia.Layout.Orientation.Vertical
                    && x.GetVisualAncestors().OfType<ScrollViewer>().First() == scroll);
            Point barPoint = bar.TranslatePoint(new Point(bar.Bounds.Width / 2, bar.Bounds.Height / 2), window)!.Value;
            window.MouseMove(barPoint);
            using (var hover = window.CaptureRenderedFrame())
            { hover!.Save(Path.Combine(outputDirectory, $"drawer-{page}-scroll-hover.png")); }
            Point buttonOrigin = close.TranslatePoint(default, window)!.Value;
            Point viewportOrigin = scroll.TranslatePoint(default, window)!.Value;
            if (buttonOrigin.Y + close.Bounds.Height > viewportOrigin.Y || !bar.IsPointerOver)
            { throw new InvalidOperationException($"Drawer {page}: hovered scrollbar overlaps the header."); }
            scroll.Offset = new Vector(0, scroll.Extent.Height);
            using (var scrolled = window.CaptureRenderedFrame())
            { scrolled!.Save(Path.Combine(outputDirectory, $"drawer-{page}-scrolled.png")); }
            Point afterScroll = close.TranslatePoint(default, window)!.Value;
            if (Math.Abs(afterScroll.X - buttonOrigin.X) > 0.5 || Math.Abs(afterScroll.Y - buttonOrigin.Y) > 0.5)
            { throw new InvalidOperationException($"Drawer {page}: close button scrolled away ({buttonOrigin} -> {afterScroll})."); }
            Point center = buttonOrigin + new Vector(close.Bounds.Width / 2, close.Bounds.Height / 2);
            clicked = false;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            if (!clicked) { throw new InvalidOperationException($"Drawer {page}: close button is not clickable after scrolling."); }
        }
        Console.WriteLine("PASS: all five drawer headers stay above hovered scrollbars; close buttons remain fixed and clickable after scrolling.");
    }

    private static void VerifyHotkeysEditor(MainWindow window, string outputDirectory)
    {
        Grid content = window.FindControl<Grid>("DrawerContent")!;
        Grid header = window.FindControl<Grid>("DrawerHeader")!;
        Grid[] titles = ((Grid)header.Children[0]).Children.OfType<Grid>().ToArray();
        StackPanel[] pages = content.Children.OfType<StackPanel>().ToArray();
        for (int i = 0; i < pages.Length; i++)
        { pages[i].IsVisible = titles[i].IsVisible = i == 1; }
        window.FindControl<ScrollViewer>("DrawerScroll")!.Offset = default;
        MemoryHotkeys service = new();
        HotkeysViewModel vm = new(service);
        HotkeysView view = window.GetVisualDescendants().OfType<HotkeysView>().Single();
        view.DataContext = vm;
        TextBox box = view.FindControl<TextBox>("ZapretBox")!;
        using (var layout = window.CaptureRenderedFrame()) { }
        if (box.Text != service.Settings.SwitchZapret) { throw new InvalidOperationException("Hotkey initial binding failed."); }
        box.Focus();
        window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.Control | RawInputModifiers.Alt);
        window.KeyReleaseQwerty(PhysicalKey.J, RawInputModifiers.Control | RawInputModifiers.Alt);
        using (var input = window.CaptureRenderedFrame()) { }
        if (vm.HotkeyZapret != "Ctrl+Alt+J" || service.Settings.SwitchZapret != "Ctrl+Alt+Z")
        { throw new InvalidOperationException("Hotkey capture did not edit a separate draft."); }
        window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        using (var cleared = window.CaptureRenderedFrame()) { }
        if (vm.HotkeyZapret != string.Empty) { throw new InvalidOperationException($"Delete did not clear the hotkey draft: input={box.Text}, draft={vm.HotkeyZapret}."); }
        window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.Control | RawInputModifiers.Shift);
        window.KeyReleaseQwerty(PhysicalKey.F5, RawInputModifiers.Control | RawInputModifiers.Shift);
        if (vm.HotkeyZapret != "Ctrl+Shift+F5") { throw new InvalidOperationException("Repeated capture lost the hotkey binding."); }
        window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        if (vm.HotkeyZapret != string.Empty) { throw new InvalidOperationException("Backspace did not clear the hotkey draft."); }

        service.Settings = new HotkeySettings { Enabled = false, SwitchZapret = "Ctrl+F3", ToggleWindow = "Alt+F12" };
        vm.LoadFromSettings();
        using (var reloaded = window.CaptureRenderedFrame()) { }
        if (box.Text != "Ctrl+F3" || view.FindControl<TextBox>("ToggleWindowBox")!.Text != "Alt+F12"
            || service.Saves != 0 || service.Registrations != 0)
        { throw new InvalidOperationException("Hotkey editor did not reload the new profile without applying it."); }
        vm.HotkeyZapret = "Ctrl+F4";
        Button apply = view.FindControl<Button>("ApplyButton")!;
        apply.BringIntoView();
        using (var ready = window.CaptureRenderedFrame()) { }
        Point center = apply.TranslatePoint(new Point(apply.Bounds.Width / 2, apply.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        using var result = window.CaptureRenderedFrame();
        if (service.Settings.SwitchZapret != "Ctrl+F4" || service.Settings.Enabled || service.Saves != 1 || service.Registrations != 1)
        { throw new InvalidOperationException("Hotkey Apply button did not save/register the current profile exactly once."); }
        result!.Save(Path.Combine(outputDirectory, "hotkeys-editor.png"));
        Console.WriteLine("PASS: extracted hotkey view binds, captures/deletes chords, reloads a profile and applies once using an in-memory service.");
    }

    private sealed class MemoryHotkeys : IHotkeySettingsService
    {
        public HotkeySettings Settings { get; set; } = new();
        public int Saves { get; private set; }
        public int Registrations { get; private set; }
        public void Save() => Saves++;
        public IReadOnlyList<string> ApplyBindings() { Registrations++; return []; }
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
