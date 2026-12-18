namespace Folio.Core.Abstractions;

/// <summary>
/// Represents an open document tab inside the suite shell.
/// </summary>
public interface IDocumentSession : IAsyncDisposable
{
    string SessionId { get; }
    string ModuleId { get; }
    string? FilePath { get; }
    string Title { get; }
    bool IsDirty { get; }
    bool CanSave { get; }
    ICommandHistory CommandHistory { get; }

    event EventHandler? StateChanged;

    Task SaveAsync(CancellationToken cancellationToken = default);
    Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default);
    bool Undo() => CommandHistory.Undo();
    bool Redo() => CommandHistory.Redo();
}
