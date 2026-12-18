using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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

    public async Task<UnsavedChangesChoice> ShowConfirmUnsavedAsync(string documentTitle)
    {
        if (_window is null)
            return UnsavedChangesChoice.DontSave;

        var choice = UnsavedChangesChoice.Cancel;
        var dialog = new Window
        {
            Title = "Unsaved Changes",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = _window.Background
        };

        var titleBlock = new TextBlock
        {
            Text = $"Save changes to \"{documentTitle}\" before closing?",
            FontSize = 14.5,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        var bodyBlock = new TextBlock
        {
            Text = "Your changes will be lost if you close this tab without saving.",
            FontSize = 12,
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap
        };

        var btnDontSave = new Button { Content = "Don't Save", Padding = new Thickness(12, 6), FontSize = 12 };
        var btnCancel = new Button { Content = "Cancel", Padding = new Thickness(12, 6), FontSize = 12 };
        var btnSave = new Button { Content = "Save", Padding = new Thickness(14, 6), FontSize = 12, FontWeight = FontWeight.SemiBold };
        btnSave.Classes.Add("primary");

        btnDontSave.Click += (_, _) => { choice = UnsavedChangesChoice.DontSave; dialog.Close(); };
        btnCancel.Click += (_, _) => { choice = UnsavedChangesChoice.Cancel; dialog.Close(); };
        btnSave.Click += (_, _) => { choice = UnsavedChangesChoice.Save; dialog.Close(); };

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Children = { btnDontSave, btnCancel, btnSave }
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22, 18),
            Spacing = 12,
            Children = { titleBlock, bodyBlock, btnRow }
        };

        await dialog.ShowDialog(_window);
        return choice;
    }
}
