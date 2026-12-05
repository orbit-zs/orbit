using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Orbit.UI.Services;

internal static class ViewFilePicker
{
    public static async Task BrowseExecutableAsync(Control owner, string title, string filterName, string[] patterns, Action<string> apply)
    {
        IStorageProvider? storage = TopLevel.GetTopLevel(owner)?.StorageProvider;
        if (storage is null) { return; }
        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(filterName) { Patterns = patterns }]
        });
        string? path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrWhiteSpace(path)) { apply(path); }
    }
}
