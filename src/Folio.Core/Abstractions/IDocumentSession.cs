namespace Folio.Core.Abstractions;

public sealed record PrintableDocument(string PdfFilePath, bool DeleteAfterPrint);

public sealed record PrintResult(bool Succeeded, string Message);

public interface IPrintService
{
    Task<PrintResult> PrintPdfAsync(string pdfFilePath, string jobTitle, CancellationToken cancellationToken = default);
}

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
    bool CanPrint => false;
    ICommandHistory CommandHistory { get; }

    event EventHandler? StateChanged;

    Task SaveAsync(CancellationToken cancellationToken = default);
    Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default);
    Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<PrintableDocument?>(null);

    /// <summary>
    /// Writes a crash-recovery snapshot of dirty in-memory state to <paramref name="snapshotPath"/>
    /// without mutating <see cref="FilePath"/>, <see cref="Title"/>, or <see cref="IsDirty"/>.
    /// </summary>
    Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    bool Undo() => CommandHistory.Undo();
    bool Redo() => CommandHistory.Redo();
}
