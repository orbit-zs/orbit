using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Orbit.UI.Services;
using Orbit.UI.ViewModels;

namespace Orbit.UI.Views;

public sealed partial class DiagnosticsView : UserControl
{
    public DiagnosticsView() => InitializeComponent();
    private DiagnosticsViewModel? ViewModel => DataContext as DiagnosticsViewModel;

    private async void OnAddServiceToHybridClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Control { DataContext: ServiceProbeTileView tile })
        {
            return;
        }

        await ViewModel.AddServiceDomainsToHybridAsync(tile.Domains, tile.DisplayName);
    }

    private async void OnExportDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        IStorageProvider? storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null) { return; }
        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить диагностический пакет",
            SuggestedFileName = $"orbit-diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
            FileTypeChoices =
            [
                new FilePickerFileType("ZIP Archive") { Patterns = ["*.zip"] }
            ]
        });

        string? path = file?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await ViewModel.ExportDiagnosticsToPathAsync(path);
        }
    }

}
