using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Folio.UI.Abstractions;

namespace Folio.Desktop.Services;

public sealed class AvaloniaFileDialogService : IFileDialogService
{
    private Window? _window;

    public void AttachWindow(Window window) => _window = window;

    public async Task<string?> ShowOpenFileAsync(IReadOnlyList<string> extensions)
    {
        if (_window is null)
            return null;

        var patterns = extensions.Select(e => e.StartsWith('.') ? "*" + e : "*." + e).ToList();
        var files = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Document",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Supported Documents") { Patterns = patterns },
                FilePickerFileTypes.All
            ]
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> ShowSaveFileAsync(string defaultFileName, string extension)
    {
        if (_window is null)
            return null;

        var cleanExt = extension.TrimStart('.');
        var file = await _window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Document As",
            SuggestedFileName = defaultFileName,
            DefaultExtension = cleanExt,
            FileTypeChoices =
            [
                new FilePickerFileType($"{cleanExt.ToUpperInvariant()} Document") { Patterns = [$"*.{cleanExt}"] }
            ]
        });

        return file?.TryGetLocalPath();
    }

    public async Task<string?> ShowOpenFolderAsync(string title = "Select Folder")
    {
        if (_window is null)
            return null;

        var folders = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
