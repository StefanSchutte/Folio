using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Models;
using Folio.Diff.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Diff.UI.ViewModels;

public enum DiffViewMode
{
    SideBySide,
    Unified,
    Edit,
    Folders
}

public static class DiffBrushes
{
    public static readonly IBrush Transparent = Brushes.Transparent;
    public static readonly IBrush AddedBg = new SolidColorBrush(Color.Parse("#2434D399"));
    public static readonly IBrush RemovedBg = new SolidColorBrush(Color.Parse("#24F87171"));
    public static readonly IBrush EmptyBg = new SolidColorBrush(Color.Parse("#12808080"));
    public static readonly IBrush AddedGutter = new SolidColorBrush(Color.Parse("#3634D399"));
    public static readonly IBrush RemovedGutter = new SolidColorBrush(Color.Parse("#36F87171"));
    public static readonly IBrush AddedSign = new SolidColorBrush(Color.Parse("#10B981"));
    public static readonly IBrush RemovedSign = new SolidColorBrush(Color.Parse("#EF4444"));
    public static readonly IBrush NeutralSign = new SolidColorBrush(Color.Parse("#64748B"));

    public static IBrush BackgroundFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => AddedBg,
        DiffLineKind.Removed => RemovedBg,
        DiffLineKind.Empty => EmptyBg,
        _ => Transparent
    };

    public static IBrush GutterFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => AddedGutter,
        DiffLineKind.Removed => RemovedGutter,
        DiffLineKind.Empty => EmptyBg,
        _ => Transparent
    };

    public static IBrush SignBrushFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => AddedSign,
        DiffLineKind.Removed => RemovedSign,
        _ => NeutralSign
    };

    public static string SignFor(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "−",
        _ => ""
    };
}

public sealed record SideBySideRowItem(
    string LeftLineLabel,
    string LeftSign,
    string LeftText,
    IBrush LeftBg,
    IBrush LeftGutterBg,
    IBrush LeftSignFg,
    IReadOnlyList<InlineDiffSpan>? LeftSpans,
    string RightLineLabel,
    string RightSign,
    string RightText,
    IBrush RightBg,
    IBrush RightGutterBg,
    IBrush RightSignFg,
    IReadOnlyList<InlineDiffSpan>? RightSpans)
{
    public static SideBySideRowItem From(SideBySideDiffRow row) => new(
        row.LeftLineLabel,
        DiffBrushes.SignFor(row.LeftKind),
        row.LeftText,
        DiffBrushes.BackgroundFor(row.LeftKind),
        DiffBrushes.GutterFor(row.LeftKind),
        DiffBrushes.SignBrushFor(row.LeftKind),
        row.LeftSpans,
        row.RightLineLabel,
        DiffBrushes.SignFor(row.RightKind),
        row.RightText,
        DiffBrushes.BackgroundFor(row.RightKind),
        DiffBrushes.GutterFor(row.RightKind),
        DiffBrushes.SignBrushFor(row.RightKind),
        row.RightSpans);
}

public sealed record UnifiedLineItem(
    string LeftLineLabel,
    string RightLineLabel,
    string Sign,
    string Text,
    IBrush RowBg,
    IBrush GutterBg,
    IBrush SignFg)
{
    public static UnifiedLineItem From(UnifiedDiffLine line) => new(
        line.LeftLineLabel,
        line.RightLineLabel,
        DiffBrushes.SignFor(line.Kind),
        line.Text,
        DiffBrushes.BackgroundFor(line.Kind),
        DiffBrushes.GutterFor(line.Kind),
        DiffBrushes.SignBrushFor(line.Kind));
}

public sealed partial class DiffViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly DiffDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private bool _syncing;
    private int _currentHunkIndex = -1;

    [ObservableProperty]
    private string _leftTitle = string.Empty;

    [ObservableProperty]
    private string _rightTitle = string.Empty;

    [ObservableProperty]
    private string _leftText = string.Empty;

    [ObservableProperty]
    private string _rightText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSideBySide))]
    [NotifyPropertyChangedFor(nameof(IsUnified))]
    [NotifyPropertyChangedFor(nameof(IsEditMode))]
    [NotifyPropertyChangedFor(nameof(IsFoldersMode))]
    private DiffViewMode _viewMode = DiffViewMode.SideBySide;

    [ObservableProperty]
    private FolderDiffEntry? _selectedFolderEntry;

    [ObservableProperty]
    private string _folderSummaryText = "Pick two folders to compare files recursively.";

    [ObservableProperty]
    private bool _ignoreWhitespace;

    [ObservableProperty]
    private bool _ignoreCase;

    [ObservableProperty]
    private string _addedText = "+0";

    [ObservableProperty]
    private string _removedText = "−0";

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private string _hunkCounterText = "0 / 0";

    [ObservableProperty]
    private int _selectedSideRowIndex = -1;

    [ObservableProperty]
    private int _selectedUnifiedRowIndex = -1;

    [ObservableProperty]
    private string _statusNote = "Compare any two text, code, Word (.docx), or PDF files — or switch to Edit to paste directly.";

    public DiffViewModel(DiffDocumentSession session, IFileDialogService fileDialogService)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _session.DiffChanged += OnSessionDiffChanged;
        if (string.IsNullOrEmpty(_session.LeftText) && string.IsNullOrEmpty(_session.RightText))
            _viewMode = DiffViewMode.Edit;
        RefreshFromSession();
    }

    public ObservableCollection<SideBySideRowItem> SideBySideRows { get; } = [];
    public ObservableCollection<UnifiedLineItem> UnifiedLines { get; } = [];
    public ObservableCollection<FolderDiffEntry> FolderEntries { get; } = [];

    public bool IsSideBySide => ViewMode == DiffViewMode.SideBySide;
    public bool IsUnified => ViewMode == DiffViewMode.Unified;
    public bool IsEditMode => ViewMode == DiffViewMode.Edit;
    public bool IsFoldersMode => ViewMode == DiffViewMode.Folders;
    public bool HasHunks => _session.Result.HunkRowIndices.Count > 0;

    public event EventHandler<int>? ScrollToRowRequested;

    partial void OnLeftTextChanged(string value)
    {
        if (_syncing) return;
        _session.SetLeft(_session.LeftTitle, value ?? string.Empty);
    }

    partial void OnRightTextChanged(string value)
    {
        if (_syncing) return;
        _session.SetRight(_session.RightTitle, value ?? string.Empty);
    }

    partial void OnIgnoreWhitespaceChanged(bool value)
    {
        if (_syncing) return;
        _session.SetOptions(_session.Options with { IgnoreWhitespace = value });
    }

    partial void OnIgnoreCaseChanged(bool value)
    {
        if (_syncing) return;
        _session.SetOptions(_session.Options with { IgnoreCase = value });
    }

    private void RefreshFromSession()
    {
        _syncing = true;
        try
        {
            LeftTitle = _session.LeftTitle;
            RightTitle = _session.RightTitle;
            LeftText = _session.LeftText;
            RightText = _session.RightText;
            IgnoreWhitespace = _session.Options.IgnoreWhitespace;
            IgnoreCase = _session.Options.IgnoreCase;
        }
        finally
        {
            _syncing = false;
        }

        var res = _session.Result;
        SideBySideRows.Clear();
        foreach (var row in res.SideBySide)
            SideBySideRows.Add(SideBySideRowItem.From(row));

        UnifiedLines.Clear();
        foreach (var line in res.Unified)
            UnifiedLines.Add(UnifiedLineItem.From(line));

        AddedText = string.Create(CultureInfo.InvariantCulture, $"+{res.AddedCount}");
        RemovedText = string.Create(CultureInfo.InvariantCulture, $"−{res.RemovedCount}");
        TelemetryText = res.IsIdentical
            ? string.Create(CultureInfo.InvariantCulture, $"Identical · {res.UnchangedCount} lines")
            : string.Create(CultureInfo.InvariantCulture, $"{res.HunkRowIndices.Count} {(res.HunkRowIndices.Count == 1 ? "hunk" : "hunks")} · {res.UnchangedCount} unchanged");

        var hunkCount = res.HunkRowIndices.Count;
        if (hunkCount == 0)
        {
            _currentHunkIndex = -1;
            HunkCounterText = "0 / 0";
        }
        else
        {
            if (_currentHunkIndex >= hunkCount)
                _currentHunkIndex = -1;
            HunkCounterText = _currentHunkIndex < 0
                ? string.Create(CultureInfo.InvariantCulture, $"1 / {hunkCount}")
                : string.Create(CultureInfo.InvariantCulture, $"{_currentHunkIndex + 1} / {hunkCount}");
        }

        OnPropertyChanged(nameof(HasHunks));
    }

    [RelayCommand]
    private void SetSideBySide() => ViewMode = DiffViewMode.SideBySide;

    [RelayCommand]
    private void SetUnified() => ViewMode = DiffViewMode.Unified;

    [RelayCommand]
    private void SetEditMode() => ViewMode = DiffViewMode.Edit;

    [RelayCommand]
    private void TakeLeftHunk()
    {
        if (!HasHunks) return;
        var idx = _currentHunkIndex < 0 ? 0 : _currentHunkIndex;
        if (_session.MergeHunk(idx, leftToRight: true))
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Merged hunk {idx + 1} Left → Right (Ctrl+Z to undo).");
    }

    [RelayCommand]
    private void TakeRightHunk()
    {
        if (!HasHunks) return;
        var idx = _currentHunkIndex < 0 ? 0 : _currentHunkIndex;
        if (_session.MergeHunk(idx, leftToRight: false))
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Merged hunk {idx + 1} Right → Left (Ctrl+Z to undo).");
    }

    [RelayCommand]
    private async Task CompareFoldersAsync()
    {
        var leftDir = await _fileDialogService.ShowOpenFolderAsync("Select Left (Original) Folder");
        if (string.IsNullOrWhiteSpace(leftDir)) return;
        var rightDir = await _fileDialogService.ShowOpenFolderAsync("Select Right (Modified) Folder");
        if (string.IsNullOrWhiteSpace(rightDir)) return;

        try
        {
            StatusNote = "Comparing folders...";
            var items = await Task.Run(() => FolderDiffService.Compare(leftDir, rightDir));
            FolderEntries.Clear();
            foreach (var it in items)
                FolderEntries.Add(it);

            var mod = items.Count(i => i.Status == FolderDiffStatus.Modified);
            var add = items.Count(i => i.Status == FolderDiffStatus.Added);
            var rem = items.Count(i => i.Status == FolderDiffStatus.Removed);
            FolderSummaryText = string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(leftDir)} ↔ {Path.GetFileName(rightDir)}  ·  {mod} modified · +{add} added · −{rem} removed ({items.Count} total)");
            ViewMode = DiffViewMode.Folders;
            StatusNote = "Double-click any file row to inspect its side-by-side diff.";
        }
        catch (Exception ex)
        {
            StatusNote = $"Folder diff failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task OpenSelectedFolderEntryAsync()
    {
        var entry = SelectedFolderEntry;
        if (entry is null) return;
        try
        {
            var leftText = entry.LeftFullPath is not null ? await Task.Run(() => DiffTextLoader.LoadFileText(entry.LeftFullPath)) : string.Empty;
            var rightText = entry.RightFullPath is not null ? await Task.Run(() => DiffTextLoader.LoadFileText(entry.RightFullPath)) : string.Empty;
            _session.SetLeft(entry.RelativePath + " (Left)", leftText, markDirty: false);
            _session.SetRight(entry.RelativePath + " (Right)", rightText, markDirty: false);
            ViewMode = DiffViewMode.SideBySide;
            StatusNote = $"Comparing {entry.RelativePath}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Could not compare {entry.RelativePath}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ToggleIgnoreWhitespace() => IgnoreWhitespace = !IgnoreWhitespace;

    [RelayCommand]
    private void ToggleIgnoreCase() => IgnoreCase = !IgnoreCase;

    [RelayCommand]
    private async Task OpenLeftFileAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var text = await Task.Run(() => DiffTextLoader.LoadFileText(path));
            _session.SetLeft(Path.GetFileName(path), text);
            StatusNote = $"Loaded left: {Path.GetFileName(path)}";
            if (IsEditMode) ViewMode = DiffViewMode.SideBySide;
        }
        catch (Exception ex)
        {
            StatusNote = $"Could not read file: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task OpenRightFileAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var text = await Task.Run(() => DiffTextLoader.LoadFileText(path));
            _session.SetRight(Path.GetFileName(path), text);
            StatusNote = $"Loaded right: {Path.GetFileName(path)}";
            if (IsEditMode) ViewMode = DiffViewMode.SideBySide;
        }
        catch (Exception ex)
        {
            StatusNote = $"Could not read file: {ex.Message}";
        }
    }

    [RelayCommand]
    private void SwapSides()
    {
        _session.Swap();
        StatusNote = "Swapped left and right sides.";
    }

    [RelayCommand]
    private void NextHunk()
    {
        var hunks = _session.Result.HunkRowIndices;
        if (hunks.Count == 0) return;
        _currentHunkIndex = (_currentHunkIndex + 1) % hunks.Count;
        JumpToHunk(_currentHunkIndex);
    }

    [RelayCommand]
    private void PrevHunk()
    {
        var hunks = _session.Result.HunkRowIndices;
        if (hunks.Count == 0) return;
        _currentHunkIndex = _currentHunkIndex <= 0 ? hunks.Count - 1 : _currentHunkIndex - 1;
        JumpToHunk(_currentHunkIndex);
    }

    private void JumpToHunk(int hunkIdx)
    {
        var hunks = _session.Result.HunkRowIndices;
        var sideRow = hunks[hunkIdx];
        HunkCounterText = string.Create(CultureInfo.InvariantCulture, $"{hunkIdx + 1} / {hunks.Count}");
        if (IsEditMode) ViewMode = DiffViewMode.SideBySide;

        if (IsSideBySide)
        {
            SelectedSideRowIndex = sideRow;
            ScrollToRowRequested?.Invoke(this, sideRow);
        }
        else
        {
            // Map hunk index to the corresponding change run in the unified list.
            var unifiedIdx = FindUnifiedHunkIndex(hunkIdx);
            SelectedUnifiedRowIndex = unifiedIdx;
            ScrollToRowRequested?.Invoke(this, unifiedIdx);
        }
    }

    private int FindUnifiedHunkIndex(int targetHunk)
    {
        var lines = _session.Result.Unified;
        var seen = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var isChange = lines[i].Kind != DiffLineKind.Unchanged;
            var prevChange = i > 0 && lines[i - 1].Kind != DiffLineKind.Unchanged;
            if (isChange && !prevChange)
            {
                if (seen == targetHunk) return i;
                seen++;
            }
        }
        return 0;
    }

    [RelayCommand]
    private async Task SavePatchAsync()
    {
        var defaultName = _session.Title.EndsWith(".patch", StringComparison.OrdinalIgnoreCase)
            ? _session.Title
            : "changes.patch";
        var dest = await _fileDialogService.ShowSaveFileAsync(defaultName, ".patch");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            await _session.SaveAsAsync(dest);
            StatusNote = $"Saved patch to {Path.GetFileName(dest)}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Save failed: {ex.Message}";
        }
    }

    private void OnSessionDiffChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            RefreshFromSession();
        else
            Dispatcher.UIThread.Post(RefreshFromSession);
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("diff.openLeft", "Diff: Open Left File...", "Diff", null, _ => OpenLeftFileAsync()),
        new("diff.openRight", "Diff: Open Right File...", "Diff", null, _ => OpenRightFileAsync()),
        new("diff.folders", "Diff: Compare Two Folders...", "Diff", null, _ => CompareFoldersAsync()),
        new("diff.mergeRight", "Diff: Merge Current Hunk Left → Right", "Diff", null, _ => { TakeLeftHunk(); return Task.CompletedTask; }, () => HasHunks),
        new("diff.mergeLeft", "Diff: Merge Current Hunk Right → Left", "Diff", null, _ => { TakeRightHunk(); return Task.CompletedTask; }, () => HasHunks),
        new("diff.swap", "Diff: Swap Left and Right", "Diff", null, _ => { SwapSides(); return Task.CompletedTask; }),
        new("diff.savePatch", "Diff: Export Unified .patch...", "Diff", null, _ => SavePatchAsync())
    ];

    public void Dispose() => _session.DiffChanged -= OnSessionDiffChanged;
}
