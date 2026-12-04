using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;

namespace Orbit.UI.Views;

public sealed partial class HybridView : UserControl
{
    public HybridView() => InitializeComponent();
    private HybridViewModel? ViewModel => DataContext as HybridViewModel;

    private async void OnBrowseProxiFyreClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Выберите ProxiFyre.exe", "ProxiFyre.exe", ["ProxiFyre.exe", "*.exe"], p => ViewModel!.HybridProxiFyrePath = p);

    private async void OnLaunchAppWithProxyClick(object? sender, RoutedEventArgs e) =>
        await BrowseExecutableAsync("Запустить приложение через SOCKS5 прокси", "Приложения", ["*.exe"], p => ViewModel!.LaunchAppWithHybridProxy(p));

    private Task BrowseExecutableAsync(string title, string name, string[] patterns, Action<string> apply) =>
        ViewModel is null ? Task.CompletedTask : ViewFilePicker.BrowseExecutableAsync(this, title, name, patterns, apply);
}
