using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Docs.UI.ViewModels;

public enum DocViewMode
{
    Editor,
    Split,
    Preview
}

public sealed record VaultFileItem(string Name, string RelativePath, string FullPath);
public sealed record TocOutlineItem(string Title, int Level, int LineIndex)
{
    public Thickness IndentPadding => new(8 + Math.Max(0, Level - 1) * 12, 4, 8, 4);
    public double FontSize => Level <= 1 ? 12.0 : Level == 2 ? 11.2 : 10.5;
}

public sealed partial class DocViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly DocDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private bool _syncingContent;

    [ObservableProperty]
    private string _content;

    [ObservableProperty]
    private string _previewMarkdown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOnly))]
    [NotifyPropertyChangedFor(nameof(IsSplitMode))]
    [NotifyPropertyChangedFor(nameof(IsPreviewOnly))]
    [NotifyPropertyChangedFor(nameof(ShowEditor))]
    [NotifyPropertyChangedFor(nameof(ShowPreview))]
    private DocViewMode _viewMode = DocViewMode.Split;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private bool _isTocVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOutlineTab))]
    [NotifyPropertyChangedFor(nameof(ShowVaultTab))]
    private int _sidebarTabIndex;

    [ObservableProperty]
    private bool _isFocusMode;

    [ObservableProperty]
    private bool _showLineNumbers = true;

    [ObservableProperty]
    private string _lineNumbersText = "1";

    [ObservableProperty]
    private string _vaultFolderLabel = "No vault folder";

    [ObservableProperty]
    private VaultKnowledgeGraph? _vaultGraph;

    [ObservableProperty]
    private bool _isGraphOpen;

    [ObservableProperty]
    private bool _isTypewriterMode;

    [ObservableProperty]
    private int _wordGoal = 500;

    [ObservableProperty]
    private string _wordGoalText = string.Empty;

    [ObservableProperty]
    private string _newNoteName = string.Empty;

    [ObservableProperty]
    private string? _activeTagFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingDeleteFile))]
    [NotifyPropertyChangedFor(nameof(PendingDeleteLabel))]
    private VaultFileItem? _pendingDeleteFile;

    public bool HasPendingDeleteFile => PendingDeleteFile is not null;
    public string PendingDeleteLabel => PendingDeleteFile is not null ? $"Delete \"{PendingDeleteFile.Name}\"?" : string.Empty;

    private string? _vaultFolderPath;
    private List<VaultFileItem> _allVaultFiles = [];

    public ObservableCollection<TocOutlineItem> TocHeadings { get; } = [];
    public ObservableCollection<VaultFileItem> VaultFiles { get; } = [];
    public ObservableCollection<VaultBacklink> Backlinks { get; } = [];
    public ObservableCollection<VaultTagSummary> VaultTags { get; } = [];

    public bool HasVaultTags => VaultTags.Count > 0;
    public bool HasActiveTagFilter => !string.IsNullOrWhiteSpace(ActiveTagFilter);

    public DocViewModel(
        DocDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _content = session.Content;
        _previewMarkdown = session.Content;

        _session.StateChanged += OnSessionStateChanged;
        _session.ContentChanged += OnSessionContentChanged;

        if (!string.IsNullOrWhiteSpace(session.FilePath))
            LoadVaultFolder(Path.GetDirectoryName(session.FilePath)!);

        UpdateTelemetry();
    }

    public bool IsDirty => _session.IsDirty;
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public string? BaseDirectory => string.IsNullOrWhiteSpace(_session.FilePath) ? _vaultFolderPath : Path.GetDirectoryName(_session.FilePath);
    public bool IsEditorOnly => ViewMode == DocViewMode.Editor;
    public bool IsSplitMode => ViewMode == DocViewMode.Split;
    public bool IsPreviewOnly => ViewMode == DocViewMode.Preview;
    public bool ShowEditor => ViewMode is DocViewMode.Editor or DocViewMode.Split;
    public bool ShowPreview => ViewMode is DocViewMode.Split or DocViewMode.Preview;
    public bool ShowOutlineTab => SidebarTabIndex == 0;
    public bool ShowVaultTab => SidebarTabIndex == 1;
    public bool HasVaultFiles => VaultFiles.Count > 0;
    public bool NoVaultFiles => VaultFiles.Count == 0;
    public bool HasBacklinks => Backlinks.Count > 0;

    partial void OnContentChanged(string value)
    {
        if (_syncingContent) return;
        var safe = value ?? string.Empty;
        _session.UpdateContent(safe, recordUndo: true);
        PreviewMarkdown = safe;
        UpdateTelemetry();
    }

    [RelayCommand]
    public void Undo() => _session.Undo();

    [RelayCommand]
    public void Redo() => _session.Redo();

    [RelayCommand]
    public void SetViewMode(string mode)
    {
        if (Enum.TryParse<DocViewMode>(mode, ignoreCase: true, out var parsed))
            ViewMode = parsed;
    }

    [RelayCommand]
    public void ToggleFocusMode()
    {
        IsFocusMode = !IsFocusMode;
        if (IsFocusMode)
        {
            IsTocVisible = false;
            ViewMode = DocViewMode.Editor;
        }
        else
        {
            ViewMode = DocViewMode.Split;
        }
    }

    [RelayCommand]
    public void ToggleLineNumbers() => ShowLineNumbers = !ShowLineNumbers;

    [RelayCommand]
    public void ToggleTypewriterMode() => IsTypewriterMode = !IsTypewriterMode;

    [RelayCommand]
    public void OpenGraph()
    {
        var dir = _vaultFolderPath ?? BaseDirectory;
        VaultGraph = string.IsNullOrWhiteSpace(dir) ? new VaultKnowledgeGraph([], []) : VaultGraphService.BuildGraph(dir);
        IsGraphOpen = true;
    }

    [RelayCommand]
    public void CloseGraph() => IsGraphOpen = false;

    public async Task OpenGraphNodeAsync(string filePath)
    {
        IsGraphOpen = false;
        if (_openFileInShell is not null && !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            await _openFileInShell(filePath);
    }

    [RelayCommand]
    public async Task OpenBacklinkAsync(VaultBacklink? link)
    {
        if (link is null || _openFileInShell is null || !File.Exists(link.SourcePath)) return;
        await _openFileInShell(link.SourcePath);
    }

    private void RefreshBacklinks()
    {
        Backlinks.Clear();
        var dir = _vaultFolderPath ?? BaseDirectory;
        if (!string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(_session.FilePath))
        {
            foreach (var bl in VaultGraphService.FindBacklinks(dir, _session.FilePath))
                Backlinks.Add(bl);
        }
        OnPropertyChanged(nameof(HasBacklinks));
    }

    [RelayCommand]
    public void ShowOutline()
    {
        SidebarTabIndex = 0;
        IsTocVisible = true;
    }

    [RelayCommand]
    public void ShowVault()
    {
        SidebarTabIndex = 1;
        IsTocVisible = true;
    }

    [RelayCommand]
    public async Task OpenVaultFolderAsync()
    {
        var folder = await _fileDialogService.ShowOpenFolderAsync("Open Markdown Vault Folder");
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        LoadVaultFolder(folder);
        SidebarTabIndex = 1;
        IsTocVisible = true;
    }

    partial void OnWordGoalChanged(int value)
    {
        UpdateTelemetry();
    }

    public void LoadVaultFolder(string folderPath)
    {
        _vaultFolderPath = folderPath;
        VaultFolderLabel = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        _allVaultFiles.Clear();
        VaultTags.Clear();
        ActiveTagFilter = null;
        try
        {
            var files = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                            !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .Take(200)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var f in files)
                _allVaultFiles.Add(new VaultFileItem(Path.GetFileName(f), Path.GetRelativePath(folderPath, f), f));

            foreach (var tag in VaultGraphService.ScanTags(folderPath).Take(30))
                VaultTags.Add(tag);
        }
        catch { /* ignore inaccessible subdirs */ }
        ApplyVaultFilter();
        OnPropertyChanged(nameof(HasVaultTags));
        OnPropertyChanged(nameof(HasActiveTagFilter));
        OnPropertyChanged(nameof(BaseDirectory));
        RefreshBacklinks();
        if (IsGraphOpen)
            VaultGraph = VaultGraphService.BuildGraph(folderPath);
    }

    private void ApplyVaultFilter()
    {
        VaultFiles.Clear();
        HashSet<string>? allowed = null;
        if (!string.IsNullOrWhiteSpace(ActiveTagFilter))
        {
            var tagObj = VaultTags.FirstOrDefault(t => string.Equals(t.Tag, ActiveTagFilter, StringComparison.OrdinalIgnoreCase));
            allowed = tagObj is not null
                ? new HashSet<string>(tagObj.FilePaths, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
        foreach (var item in _allVaultFiles)
        {
            if (allowed is null || allowed.Contains(item.FullPath))
                VaultFiles.Add(item);
        }
        OnPropertyChanged(nameof(HasVaultFiles));
        OnPropertyChanged(nameof(NoVaultFiles));
    }

    [RelayCommand]
    public void FilterByTag(VaultTagSummary? tag)
    {
        if (tag is null) return;
        ActiveTagFilter = string.Equals(ActiveTagFilter, tag.Tag, StringComparison.OrdinalIgnoreCase) ? null : tag.Tag;
        ApplyVaultFilter();
        OnPropertyChanged(nameof(HasActiveTagFilter));
    }

    [RelayCommand]
    public void ClearTagFilter()
    {
        ActiveTagFilter = null;
        ApplyVaultFilter();
        OnPropertyChanged(nameof(HasActiveTagFilter));
    }

    [RelayCommand]
    public async Task CreateVaultNoteAsync()
    {
        var dir = _vaultFolderPath ?? BaseDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        var clean = (NewNoteName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean)) clean = string.Create(CultureInfo.InvariantCulture, $"Note-{DateTime.Now:HHmmss}");
        foreach (var invalid in Path.GetInvalidFileNameChars()) clean = clean.Replace(invalid, '-');
        var fileName = clean.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".md";
        var full = Path.Combine(dir, fileName);
        if (!File.Exists(full))
            await File.WriteAllTextAsync(full, $"# {Path.GetFileNameWithoutExtension(fileName)}\n\n", Encoding.UTF8);
        NewNoteName = string.Empty;
        LoadVaultFolder(dir);
        if (_openFileInShell is not null) await _openFileInShell(full);
    }

    [RelayCommand]
    public async Task CreateDailyNoteAsync()
    {
        var dir = _vaultFolderPath ?? BaseDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var full = Path.Combine(dir, $"{today}.md");
        if (!File.Exists(full))
        {
            await File.WriteAllTextAsync(full, $"# Daily Note — {today}\n\n#daily\n\n## Priorities\n\n- [ ] \n\n## Notes\n\n", Encoding.UTF8);
        }
        LoadVaultFolder(dir);
        if (_openFileInShell is not null) await _openFileInShell(full);
    }

    [RelayCommand]
    public void RequestDeleteVaultFile(VaultFileItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.FullPath) || !File.Exists(item.FullPath)) return;
        PendingDeleteFile = item;
    }

    [RelayCommand]
    public void ConfirmDeleteVaultFile()
    {
        var item = PendingDeleteFile;
        PendingDeleteFile = null;
        if (item is null || string.IsNullOrWhiteSpace(item.FullPath) || !File.Exists(item.FullPath)) return;
        try
        {
            File.Delete(item.FullPath);
            if (!string.IsNullOrWhiteSpace(_vaultFolderPath))
                LoadVaultFolder(_vaultFolderPath);
        }
        catch { /* ignore locked file */ }
    }

    [RelayCommand]
    public void CancelDeleteVaultFile() => PendingDeleteFile = null;

    [RelayCommand]
    public void DeleteVaultFile(VaultFileItem? item) => RequestDeleteVaultFile(item);

    [RelayCommand]
    public async Task OpenVaultFileAsync(VaultFileItem? item)
    {
        if (item is null || _openFileInShell is null || !File.Exists(item.FullPath)) return;
        await _openFileInShell(item.FullPath);
    }

    public async Task OpenWikiLinkAsync(string target)
    {
        if (string.IsNullOrWhiteSpace(target) || _openFileInShell is null) return;
        var clean = target.Trim();
        var fileName = clean.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".md";

        // Search vault files first, then base directory
        var match = VaultFiles.FirstOrDefault(f =>
            string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(f.Name), clean, StringComparison.OrdinalIgnoreCase));

        if (match is not null && File.Exists(match.FullPath))
        {
            await _openFileInShell(match.FullPath);
            return;
        }

        if (!string.IsNullOrWhiteSpace(BaseDirectory))
        {
            var candidate = Path.Combine(BaseDirectory, fileName);
            if (!File.Exists(candidate))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(candidate) ?? BaseDirectory);
                await File.WriteAllTextAsync(candidate, $"# {clean}\n\n", Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(_vaultFolderPath))
                    LoadVaultFolder(_vaultFolderPath);
            }
            await _openFileInShell(candidate);
        }
    }

    public async Task<string?> ImportImageAssetAsync(string sourceImagePath)
    {
        if (string.IsNullOrWhiteSpace(sourceImagePath) || !File.Exists(sourceImagePath)) return null;
        if (!string.IsNullOrWhiteSpace(BaseDirectory))
        {
            try
            {
                var assetsDir = Path.Combine(BaseDirectory, "assets");
                Directory.CreateDirectory(assetsDir);
                var name = Path.GetFileName(sourceImagePath);
                var dest = Path.Combine(assetsDir, name);
                if (!string.Equals(Path.GetFullPath(sourceImagePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    await Task.Run(() => File.Copy(sourceImagePath, dest, overwrite: true));
                return $"assets/{name}";
            }
            catch { /* fall back to absolute path */ }
        }
        return sourceImagePath;
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.FilePath))
        {
            await SaveAsAsync();
            return;
        }
        await _session.SaveAsync();
    }

    [RelayCommand]
    public async Task SaveAsAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".md");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
        if (string.IsNullOrWhiteSpace(_vaultFolderPath) && Path.GetDirectoryName(dest) is { } dir)
            LoadVaultFolder(dir);
    }

    [RelayCommand]
    public void ToggleToc() => IsTocVisible = !IsTocVisible;

    [RelayCommand]
    public async Task ExportHtmlAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.html", ".html");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportHtmlAsync(dest);
    }

    [RelayCommand]
    public async Task ExportDocxAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.docx", ".docx");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportDocxAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task ExportPdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportPdfAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public void LoadSample()
    {
        Content = SampleDocFactory.SampleMarkdown;
    }

    private void OnSessionContentChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (string.Equals(Content, _session.Content, StringComparison.Ordinal)) return;
            _syncingContent = true;
            try
            {
                Content = _session.Content;
                PreviewMarkdown = _session.Content;
                UpdateTelemetry();
            }
            finally
            {
                _syncingContent = false;
            }
        });
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(BaseDirectory));
        });
    }

    private void UpdateTelemetry()
    {
        var text = Content ?? string.Empty;
        var stats = MarkdownParser.ComputeStats(text);
        var minLabel = stats.ReadingMinutes <= 1 ? "1 min read" : string.Create(CultureInfo.InvariantCulture, $"{stats.ReadingMinutes} min read");
        var goalPct = WordGoal > 0 ? Math.Min(100, (int)Math.Round(stats.Words * 100.0 / WordGoal)) : 0;
        WordGoalText = string.Create(CultureInfo.InvariantCulture, $"Goal: {stats.Words}/{WordGoal} ({goalPct}%)");
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{stats.Words} words · {minLabel} · {goalPct}%");

        var sb = new StringBuilder(stats.Lines * 4);
        for (var i = 1; i <= stats.Lines; i++)
        {
            if (i > 1) sb.Append('\n');
            sb.Append(i.ToString(CultureInfo.InvariantCulture));
        }
        LineNumbersText = sb.ToString();

        TocHeadings.Clear();
        foreach (var h in MarkdownParser.ExtractToc(text))
            TocHeadings.Add(new TocOutlineItem(h.Title, h.Level, h.LineIndex));
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("docs.split", "Markdown: Split View", "Markdown", null, _ => { ViewMode = DocViewMode.Split; return Task.CompletedTask; }),
        new("docs.editor", "Markdown: Editor Only", "Markdown", null, _ => { ViewMode = DocViewMode.Editor; return Task.CompletedTask; }),
        new("docs.preview", "Markdown: Preview Only", "Markdown", null, _ => { ViewMode = DocViewMode.Preview; return Task.CompletedTask; }),
        new("docs.focus", "Markdown: Toggle Focus Mode", "Markdown", "F11", _ => { ToggleFocusMode(); return Task.CompletedTask; }),
        new("docs.typewriter", "Markdown: Toggle Typewriter Scrolling", "Markdown", null, _ => { ToggleTypewriterMode(); return Task.CompletedTask; }),
        new("docs.graph", "Markdown: Open Vault Knowledge Graph", "Markdown", null, _ => { OpenGraph(); return Task.CompletedTask; }),
        new("docs.toc", "Markdown: Toggle Outline & Vault", "Markdown", null, _ => { ToggleToc(); return Task.CompletedTask; }),
        new("docs.vault", "Markdown: Open Vault Folder...", "Markdown", null, _ => OpenVaultFolderAsync()),
        new("docs.exportDocx", "Export Markdown to Word (.docx)...", "Markdown", null, _ => ExportDocxAsync()),
        new("docs.exportHtml", "Export Markdown to HTML...", "Markdown", null, _ => ExportHtmlAsync()),
        new("docs.exportPdf", "Export Markdown to PDF...", "Markdown", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.StateChanged -= OnSessionStateChanged;
        _session.ContentChanged -= OnSessionContentChanged;
    }
}
