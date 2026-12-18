namespace Folio.Core.Abstractions;

public sealed record JobProgress(
    string JobId,
    string Title,
    double? Fraction,
    bool IsCompleted,
    bool IsCancelled,
    string? ErrorMessage = null);

public interface IBackgroundJobService
{
    event EventHandler<JobProgress>? ProgressChanged;

    Task<T> RunAsync<T>(
        string title,
        Func<IProgress<double?>, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default);

    Task RunAsync(
        string title,
        Func<IProgress<double?>, CancellationToken, Task> work,
        CancellationToken cancellationToken = default);
}

public sealed record SuiteCommand(
    string Id,
    string Title,
    string Category,
    string? Shortcut,
    Func<CancellationToken, Task> ExecuteAsync,
    Func<bool>? CanExecute = null);

/// <summary>
/// Implemented by active document view models to surface contextual actions
/// inside the suite-wide Ctrl+K command palette.
/// </summary>
public interface ISessionCommandContributor
{
    IReadOnlyList<SuiteCommand> GetContextualCommands();
}

public sealed record RecentFileEntry(
    string FilePath,
    string FileName,
    DateTimeOffset LastOpenedUtc)
{
    public string Extension => Path.GetExtension(FilePath).ToLowerInvariant();
    public bool IsPdf => Extension == ".pdf";
    public bool IsSheets => Extension is ".csv" or ".fsheet" or ".xlsx";
    public bool IsMarkdown => Extension is ".md" or ".txt";
    public bool IsWriter => Extension == ".docx";
    public bool IsPhoto => Extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif";
    public bool IsSlides => Extension == ".pptx";
    public bool IsArchive => Extension is ".zip" or ".tar" or ".tgz" or ".gz";
    public bool IsDiff => Extension is ".diff" or ".patch";
}

public interface IRecentFilesService
{
    IReadOnlyList<RecentFileEntry> GetRecentFiles();
    void RecordOpened(string filePath);
    void Remove(string filePath);
    void Clear();
}
