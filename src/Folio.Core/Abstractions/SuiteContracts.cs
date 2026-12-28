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
    DateTimeOffset LastOpenedUtc,
    bool IsPinned = false)
{
    public string Extension => Path.GetExtension(FilePath).ToLowerInvariant();
    public bool IsPdf => Extension == ".pdf";
    public bool IsSheets => Extension is ".csv" or ".fsheet" or ".xlsx";
    public bool IsMarkdown => Extension is ".md" or ".txt";
    public bool IsWriter => Extension is ".docx" or ".fbook";
    public bool IsPhoto => Extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif";
    public bool IsSlides => Extension == ".pptx";
    public bool IsArchive => Extension is ".zip" or ".tar" or ".tgz" or ".gz" or ".fvault" or ".7z" or ".rar" or ".zst" or ".tzst";
    public bool IsDiff => Extension is ".diff" or ".patch";
    public bool IsDesign => Extension is ".fdesign" or ".svg";

    public string TypeBadge => Extension.TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "FILE";

    public string FolderPath
    {
        get
        {
            var dir = Path.GetDirectoryName(FilePath) ?? string.Empty;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && dir.StartsWith(home, StringComparison.OrdinalIgnoreCase))
                return "~" + dir[home.Length..];
            return dir;
        }
    }

    public string RelativeTimeLabel
    {
        get
        {
            var age = DateTimeOffset.UtcNow - LastOpenedUtc;
            if (age.TotalMinutes < 2) return "Just now";
            if (age.TotalHours < 1) return $"{(int)age.TotalMinutes}m ago";
            if (age.TotalHours < 24) return $"{(int)age.TotalHours}h ago";
            if (age.TotalDays < 7) return $"{(int)age.TotalDays}d ago";
            return LastOpenedUtc.ToLocalTime().ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}

public interface IRecentFilesService
{
    IReadOnlyList<RecentFileEntry> GetRecentFiles();
    void RecordOpened(string filePath);
    void TogglePin(string filePath);
    void Remove(string filePath);
    void Clear();
}

public sealed record UserSettings(
    bool IsDarkTheme = true,
    bool RestoreSessionOnStartup = true,
    bool AutosaveEnabled = true,
    int AutosaveIntervalSeconds = 60,
    int MaxRecentFiles = 15,
    IReadOnlyList<string>? OpenFilePaths = null,
    IReadOnlyList<string>? RecentCommandIds = null);

public sealed record UserTemplateEntry(
    string FilePath,
    string Name,
    string Extension)
{
    public string TypeBadge => Extension.TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "FILE";
}

public sealed record RecoverySnapshotEntry(
    string SnapshotPath,
    string? OriginalFilePath,
    string DisplayTitle,
    string ModuleId);

public interface IUserSettingsService
{
    string SettingsPath { get; }
    string TemplatesDirectory { get; }
    string RecoveryDirectory { get; }

    UserSettings Load();
    void Save(UserSettings settings);
    UserSettings Update(Func<UserSettings, UserSettings> updater);
    IReadOnlyList<UserTemplateEntry> GetUserTemplates();
    string SaveAsTemplate(string sourceFilePath, string? templateName = null);
    void DeleteTemplate(string templatePath);
    void WriteRecoveryManifest(IReadOnlyList<string> openFiles);
    IReadOnlyList<string> ReadRecoveryManifest();
    void WriteRecoverySnapshots(IReadOnlyList<RecoverySnapshotEntry> snapshots) { }
    IReadOnlyList<RecoverySnapshotEntry> ReadRecoverySnapshots() => [];
    void ClearRecoveryManifest();
}
