using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using VpnZapretTray.UI.ViewModels;

namespace VpnZapretTray.UI.Views;

public sealed partial class SetupWindow : Window
{
    public SetupWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows()) { DisableWindowBorder(); }
        };
    }

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { BeginMoveDrag(args); }
    }

    [SupportedOSPlatform("windows")]
    private void DisableWindowBorder()
    {
        if (TryGetPlatformHandle()?.Handle is not { } handle || handle == IntPtr.Zero) { return; }
        int noRound = 1;
        _ = DwmSetWindowAttribute(handle, 33, ref noRound, sizeof(int));
        int noBorder = unchecked((int)0xFFFFFFFE);
        _ = DwmSetWindowAttribute(handle, 34, ref noBorder, sizeof(int));
    }

    [SupportedOSPlatform("windows")]
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    public SetupWindow(SetupViewModel model) : this()
    {
        DataContext = model;
        model.CloseRequested += Close;
        Closing += (_, args) =>
        {
            if (model.IsBusy)
            {
                args.Cancel = true;
                model.CancelCommand.Execute(null);
            }
        };
    }

    private async void BrowseZapret(object? sender, RoutedEventArgs args)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Папка Zapret", AllowMultiple = false });
            if (DataContext is SetupViewModel model && folders.Count > 0 && folders[0].TryGetLocalPath() is string path)
            {
                model.ZapretPath = path;
            }
        }
        catch (Exception ex) { (DataContext as SetupViewModel)?.ShowError(ex); }
    }

    private async void BrowseV2rayN(object? sender, RoutedEventArgs args) => await BrowseVpnAsync(isHapp: false);
    private async void BrowseHapp(object? sender, RoutedEventArgs args) => await BrowseVpnAsync(isHapp: true);

    private async Task BrowseVpnAsync(bool isHapp)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = isHapp ? "Happ.exe" : "v2rayN.exe",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Приложение Windows") { Patterns = ["*.exe"] }]
            });
            if (DataContext is SetupViewModel model && files.Count > 0 && files[0].TryGetLocalPath() is string path)
            {
                if (isHapp) { model.HappPath = path; } else { model.V2rayNPath = path; }
            }
        }
        catch (Exception ex) { (DataContext as SetupViewModel)?.ShowError(ex); }
    }
}
