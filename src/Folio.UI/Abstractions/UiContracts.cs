using Avalonia.Controls;
using Folio.Core.Abstractions;

namespace Folio.UI.Abstractions;

/// <summary>
/// Implemented by each module's *.UI assembly to supply the Avalonia view
/// for a given <see cref="IDocumentSession"/>.
/// </summary>
public interface IDocumentViewFactory
{
    bool CanCreate(IDocumentSession session);
    Control CreateView(IDocumentSession session);
}

public enum UnsavedChangesChoice
{
    Save,
    DontSave,
    Cancel
}

public interface IFileDialogService
{
    Task<string?> ShowOpenFileAsync(IReadOnlyList<string> extensions);
    Task<string?> ShowSaveFileAsync(string defaultFileName, string extension);
    Task<string?> ShowOpenFolderAsync(string title = "Select Folder");
    Task<UnsavedChangesChoice> ShowConfirmUnsavedAsync(string documentTitle)
        => Task.FromResult(UnsavedChangesChoice.DontSave);
}
