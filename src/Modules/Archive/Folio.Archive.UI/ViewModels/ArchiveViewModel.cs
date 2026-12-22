using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Archive.Core.Models;
using Folio.Archive.Core.Services;
using Folio.Core.Abstractions;
using Folio.UI.Abstractions;

namespace Folio.Archive.UI.ViewModels;

public sealed record BreadcrumbSegment(string Label, string FolderPath);

public sealed partial class ArchiveViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly ArchiveDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;

    [ObservableProperty]
    private string _currentFolder = string.Empty;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ArchiveEntryInfo? _selectedEntry;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private string _statusNote = "Select any file for instant quick-preview, or double-click to open it in Folio.";

    [ObservableProperty]
    private bool _isPreviewOpen = true;

    [ObservableProperty]
    private string _previewTitle = "Quick Preview";

    [ObservableProperty]
    private string _previewText = "Select a text, code, CSV, Markdown, JSON, or image file to preview it inline.";

    [ObservableProperty]
    private Bitmap? _previewImage;

    [ObservableProperty]
    private bool _hasPreviewImage;

    private CancellationTokenSource? _previewCts;

    public ArchiveViewModel(
        ArchiveDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _session.EntriesChanged += OnEntriesChanged;
        RefreshView();
    }

    public ObservableCollection<ArchiveEntryInfo> VisibleEntries { get; } = [];
    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = [];
    public bool CanModify => _session.CanModify;
    public bool CanGoUp => !string.IsNullOrEmpty(CurrentFolder);
    public bool HasSelection => SelectedEntry is not null;
    public bool HasSelectedFile => SelectedEntry is { IsDirectory: false };

    partial void OnCurrentFolderChanged(string value)
    {
        OnPropertyChanged(nameof(CanGoUp));
        RefreshView();
    }

    partial void OnSearchQueryChanged(string value) => RefreshView();

    partial void OnSelectedEntryChanged(ArchiveEntryInfo? value)
    {
        if (IsPreviewOpen)
            _ = LoadInlinePreviewAsync(value);
    }

    partial void OnIsPreviewOpenChanged(bool value)
    {
        if (value)
            _ = LoadInlinePreviewAsync(SelectedEntry);
    }

    [RelayCommand]
    private void TogglePreview() => IsPreviewOpen = !IsPreviewOpen;

    private async Task LoadInlinePreviewAsync(ArchiveEntryInfo? entry)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        void ClearImage()
        {
            var old = PreviewImage;
            PreviewImage = null;
            HasPreviewImage = false;
            old?.Dispose();
        }

        if (entry is null)
        {
            ClearImage();
            PreviewTitle = "Quick Preview";
            PreviewText = "Select any file in the archive to inspect its contents inline.";
            return;
        }

        PreviewTitle = entry.Name;
        if (entry.IsDirectory)
        {
            ClearImage();
            var children = _session.Entries.Count(e => !e.IsDirectory && e.FullName.StartsWith(entry.FullName, StringComparison.Ordinal));
            PreviewText = string.Create(CultureInfo.InvariantCulture, $"Folder: {entry.FullName}\nContains {children} file(s).\nDouble-click to open folder.");
            return;
        }

        try
        {
            var ext = entry.Extension;
            var isImage = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";
            var maxBytes = isImage ? 4 * 1024 * 1024 : 32768;
            var bytes = await _session.ReadEntryPreviewAsync(entry, maxBytes, ct);
            if (ct.IsCancellationRequested) return;

            if (isImage)
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new Bitmap(ms);
                var old = PreviewImage;
                PreviewImage = bmp;
                HasPreviewImage = true;
                PreviewText = string.Create(CultureInfo.InvariantCulture, $"{bmp.PixelSize.Width} × {bmp.PixelSize.Height} px · {entry.SizeLabel}");
                old?.Dispose();
                return;
            }

            ClearImage();
            if (Array.IndexOf(bytes, (byte)0) >= 0)
            {
                PreviewText = $"Binary file ({entry.TypeLabel}, {entry.SizeLabel}).\nDouble-click to open in Folio or click Extract File.";
                return;
            }

            var text = Encoding.UTF8.GetString(bytes);
            PreviewText = entry.SizeBytes > maxBytes
                ? text + "\n\n— Preview truncated at 32 KB —"
                : text;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ClearImage();
            PreviewText = $"Preview unavailable: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task VerifyIntegrityAsync()
    {
        StatusNote = "Verifying archive integrity (CRC32 & stream check)...";
        try
        {
            var res = await _session.VerifyIntegrityAsync();
            StatusNote = res.IsValid
                ? string.Create(CultureInfo.InvariantCulture, $"Integrity OK — {res.VerifiedEntries}/{res.TotalEntries} files verified cleanly.")
                : string.Create(CultureInfo.InvariantCulture, $"Integrity WARNING — {res.FailedEntries.Count} corrupted entry(s): {string.Join(", ", res.FailedEntries.Take(3))}");
        }
        catch (Exception ex)
        {
            StatusNote = $"Verification failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task PackFolderAsync()
    {
        var folder = await _fileDialogService.ShowOpenFolderAsync("Select Folder to Compress");
        if (string.IsNullOrWhiteSpace(folder)) return;
        var defaultName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + ".zip";
        var dest = await _fileDialogService.ShowSaveFileAsync(defaultName, ".zip");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            StatusNote = $"Packing {Path.GetFileName(dest)}...";
            await Task.Run(() => ArchiveService.CreateArchiveFromFolder(folder, dest));
            StatusNote = $"Created {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch (Exception ex)
        {
            StatusNote = $"Pack failed: {ex.Message}";
        }
    }

    private void RefreshView()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        var prefix = CurrentFolder;

        VisibleEntries.Clear();
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var e in _session.Entries)
            {
                if (e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    e.FullName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    VisibleEntries.Add(e);
            }
        }
        else
        {
            foreach (var e in _session.Entries)
            {
                var trimmed = e.FullName.TrimEnd('/');
                var parentSlash = trimmed.LastIndexOf('/');
                var parent = parentSlash < 0 ? string.Empty : trimmed[..(parentSlash + 1)];
                if (string.Equals(parent, prefix, StringComparison.Ordinal))
                    VisibleEntries.Add(e);
            }
        }

        Breadcrumbs.Clear();
        Breadcrumbs.Add(new(_session.Title, string.Empty));
        if (!string.IsNullOrEmpty(prefix))
        {
            var parts = prefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var acc = string.Empty;
            foreach (var p in parts)
            {
                acc += p + "/";
                Breadcrumbs.Add(new(p, acc));
            }
        }

        var st = _session.Stats;
        TelemetryText = string.Create(CultureInfo.InvariantCulture,
            $"{st.FileCount} files · {ArchiveEntryInfo.FormatBytes(st.TotalCompressedBytes)} / {ArchiveEntryInfo.FormatBytes(st.TotalSizeBytes)} ({st.SavedPercent:0}% saved)");
    }

    [RelayCommand]
    public void NavigateTo(string folderPath)
    {
        SearchQuery = string.Empty;
        CurrentFolder = folderPath ?? string.Empty;
        SelectedEntry = null;
    }

    [RelayCommand]
    public void GoUp()
    {
        if (string.IsNullOrEmpty(CurrentFolder)) return;
        var trimmed = CurrentFolder.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        CurrentFolder = slash < 0 ? string.Empty : trimmed[..(slash + 1)];
        SelectedEntry = null;
    }

    [RelayCommand]
    public async Task OpenSelectedAsync()
    {
        var entry = SelectedEntry;
        if (entry is null) return;
        if (entry.IsDirectory)
        {
            NavigateTo(entry.FullName);
            return;
        }
        try
        {
            var extracted = await _session.ExtractEntryForPreviewAsync(entry);
            if (_openFileInShell is not null)
                await _openFileInShell(extracted);
            StatusNote = $"Opened {entry.Name}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Could not open {entry.Name}: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ExtractAllAsync()
    {
        var folder = await _fileDialogService.ShowOpenFolderAsync($"Extract {_session.Title}");
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            var count = await _session.ExtractAllAsync(folder);
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Extracted {count} files to {folder}");
        }
        catch (Exception ex)
        {
            StatusNote = $"Extract failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ExtractSelectedAsync()
    {
        if (SelectedEntry is not { IsDirectory: false } entry) return;
        var dest = await _fileDialogService.ShowSaveFileAsync(entry.Name, string.IsNullOrEmpty(entry.Extension) ? ".bin" : entry.Extension);
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            await _session.ExtractEntryAsync(entry, dest);
            StatusNote = $"Extracted {entry.Name}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Extract failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AddFileAsync()
    {
        if (!CanModify) return;
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            await _session.AddFileAsync(path, CurrentFolder);
            StatusNote = $"Added {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Add failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        if (!CanModify || SelectedEntry is null) return;
        var target = SelectedEntry;
        SelectedEntry = null;
        try
        {
            await _session.DeleteEntryAsync(target);
            StatusNote = $"Deleted {target.Name}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Delete failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void Refresh()
    {
        try { _session.Reload(); }
        catch (Exception ex) { StatusNote = $"Reload failed: {ex.Message}"; }
    }

    private void OnEntriesChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshView);

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("archive.extractAll", "Archive: Extract All...", "Archive", null, _ => ExtractAllAsync()),
        new("archive.verify", "Archive: Verify Integrity (CRC Check)", "Archive", null, _ => VerifyIntegrityAsync()),
        new("archive.pack", "Archive: Compress Folder to .zip / .tar.gz...", "Archive", null, _ => PackFolderAsync()),
        new("archive.add", "Archive: Add File to ZIP...", "Archive", null, _ => AddFileAsync(), () => CanModify)
    ];

    public void Dispose()
    {
        _session.EntriesChanged -= OnEntriesChanged;
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var old = PreviewImage;
        PreviewImage = null;
        old?.Dispose();
    }
}
