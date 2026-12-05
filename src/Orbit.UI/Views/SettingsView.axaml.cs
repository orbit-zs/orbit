using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;

namespace Orbit.UI.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();
    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    private async void OnBrowseZapretClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null) { return; }
        IReadOnlyList<IStorageFolder> folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Выберите папку zapret (где лежит service.bat)",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            string? path = folders[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                ViewModel.ZapretPath = path;
            }
        }
    }

    private async void OnBrowseHappClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите Happ.exe", "Happ.exe", ["Happ.exe", "*.exe"], p => ViewModel!.HappPath = p);

    private async void OnBrowseV2rayNClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите v2rayN.exe", "v2rayN.exe", ["v2rayN.exe", "*.exe"], p => ViewModel!.V2rayNPath = p);

    private async void OnBrowseAmneziaClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите AmneziaVPN.exe", "AmneziaVPN.exe", ["AmneziaVPN.exe", "*.exe"], p => ViewModel!.AmneziaVpnPath = p);

    private async void OnBrowseWarpClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите Cloudflare WARP.exe", "WARP", ["Cloudflare WARP.exe", "warp-cli.exe", "*.exe"], p => ViewModel!.WarpPath = p);

    private async void OnBrowseNekorayClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите nekobox.exe / nekoray.exe", "Nekoray", ["nekobox.exe", "nekoray.exe", "*.exe"], p => ViewModel!.NekorayPath = p);

    private async void OnBrowseHysteriaClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите hysteria.exe или конфиг", "Hysteria", ["hysteria*.exe", "*.yaml", "*.json", "*.*"], p => ViewModel!.HysteriaPath = p);

    private Task BrowseExecutableAsync(string title, string name, string[] patterns, Action<string> apply) =>
        ViewModel is null ? Task.CompletedTask : ViewFilePicker.BrowseExecutableAsync(this, title, name, patterns, apply);
}
