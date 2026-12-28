using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Diff.Core.Engine;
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
    ThreeWay,
    Folders,
    Spreadsheet,
    VisualImage,
    BinaryHex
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

    public static readonly IBrush CollapseBg = new SolidColorBrush(Color.Parse("#1F4F8CFF"));
    public static readonly IBrush CollapseFg = new SolidColorBrush(Color.Parse("#60A5FA"));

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
    IReadOnlyList<InlineDiffSpan>? RightSpans,
    int? HunkIndex = null,
    bool IsCollapseDivider = false,
    int? LeftLineNumber = null,
    int? RightLineNumber = null)
{
    public bool IsHunkStart => HunkIndex.HasValue;
    public bool CanEditLeft => !IsCollapseDivider && LeftLineNumber.HasValue;
    public bool CanEditRight => !IsCollapseDivider && RightLineNumber.HasValue;

    public static SideBySideRowItem CollapseDivider(int hiddenCount)
    {
        var label = string.Create(CultureInfo.InvariantCulture, $"··· {hiddenCount} unchanged line{(hiddenCount == 1 ? "" : "s")} hidden ···");
        return new("···", "", label, DiffBrushes.CollapseBg, DiffBrushes.CollapseBg, DiffBrushes.CollapseFg, null,
            "···", "", label, DiffBrushes.CollapseBg, DiffBrushes.CollapseBg, DiffBrushes.CollapseFg, null,
            HunkIndex: null, IsCollapseDivider: true);
    }

    public static SideBySideRowItem From(SideBySideDiffRow row, int? hunkIndex = null) => new(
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
        row.RightSpans,
        hunkIndex,
        IsCollapseDivider: false,
        LeftLineNumber: row.LeftLine,
        RightLineNumber: row.RightLine);
}

public sealed record UnifiedLineItem(
    string LeftLineLabel,
    string RightLineLabel,
    string Sign,
    string Text,
    IBrush RowBg,
    IBrush GutterBg,
    IBrush SignFg,
    bool IsAddedSide,
    IReadOnlyList<InlineDiffSpan>? Spans = null,
    int? HunkIndex = null)
{
    public static UnifiedLineItem CollapseDivider(int hiddenCount)
    {
        var label = string.Create(CultureInfo.InvariantCulture, $"··· {hiddenCount} unchanged line{(hiddenCount == 1 ? "" : "s")} hidden ···");
        return new("···", "···", "", label, DiffBrushes.CollapseBg, DiffBrushes.CollapseBg, DiffBrushes.CollapseFg, false);
    }

    public static UnifiedLineItem From(UnifiedDiffLine line, IReadOnlyList<InlineDiffSpan>? spans = null, int? hunkIndex = null) => new(
        line.LeftLineLabel,
        line.RightLineLabel,
        DiffBrushes.SignFor(line.Kind),
        line.Text,
        DiffBrushes.BackgroundFor(line.Kind),
        DiffBrushes.GutterFor(line.Kind),
        DiffBrushes.SignBrushFor(line.Kind),
        line.Kind == DiffLineKind.Added,
        spans,
        hunkIndex);
}

public sealed partial class DiffViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly DiffDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private readonly List<FolderDiffEntry> _allFolderEntries = [];
    private readonly List<BinaryHexDiffRow> _allHexRows = [];
    private string? _lastLeftFolder;
    private string? _lastRightFolder;
    private string? _lastLeftImagePath;
    private string? _lastRightImagePath;
    private string? _lastLeftHexPath;
    private string? _lastRightHexPath;
    private long _hexWindowOffset;
    private long _hexActualFileBytes;
    private const int HexWindowBytes = 1024 * 1024;
    private CancellationTokenSource? _imageDiffCts;
    private readonly DispatcherTimer _imageToleranceTimer;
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
    private string _baseText = string.Empty;

    [ObservableProperty]
    private string _mergedOutputText = string.Empty;

    [ObservableProperty]
    private string _threeWayStatusText = "Paste or load Base, Left, and Right text, then click Auto-Merge.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSideBySide))]
    [NotifyPropertyChangedFor(nameof(IsUnified))]
    [NotifyPropertyChangedFor(nameof(IsEditMode))]
    [NotifyPropertyChangedFor(nameof(IsThreeWayMode))]
    [NotifyPropertyChangedFor(nameof(IsFoldersMode))]
    [NotifyPropertyChangedFor(nameof(IsSpreadsheetMode))]
    [NotifyPropertyChangedFor(nameof(IsVisualImageMode))]
    [NotifyPropertyChangedFor(nameof(IsBinaryHexMode))]
    [NotifyPropertyChangedFor(nameof(ShowTextHeaderStrip))]
    private DiffViewMode _viewMode = DiffViewMode.SideBySide;

    [ObservableProperty]
    private DiffAlgorithm _selectedAlgorithm = DiffAlgorithm.Auto;

    public IReadOnlyList<DiffAlgorithm> AvailableAlgorithms { get; } =
    [
        DiffAlgorithm.Auto,
        DiffAlgorithm.Patience,
        DiffAlgorithm.Myers
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotInlineEditing))]
    private bool _isInlineEditing;

    [ObservableProperty]
    private string _hexDiffSummary = "Compare two binary files byte-by-byte at fixed 16-byte offsets.";

    [ObservableProperty]
    private bool _hexDiffsOnly;

    [ObservableProperty]
    private string _hexOffsetQuery = string.Empty;

    [ObservableProperty]
    private int _selectedHexRowIndex = -1;

    [ObservableProperty]
    private bool _isHexTruncated;

    [ObservableProperty]
    private string _hexTruncationNotice = string.Empty;

    [ObservableProperty]
    private bool _canLoadPrevHexWindow;

    [ObservableProperty]
    private bool _canLoadNextHexWindow;

    [ObservableProperty]
    private int _selectedSheetRowIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImageSideBySideMode))]
    private bool _isImageWipeMode;

    [ObservableProperty]
    private double _imageWipePercent = 50.0;

    [ObservableProperty]
    private int _imageColorTolerance = 6;

    [ObservableProperty]
    private FolderDiffEntry? _selectedFolderEntry;

    [ObservableProperty]
    private bool _folderDiffsOnly = true;

    [ObservableProperty]
    private string _folderSummaryText = "Pick two folders to compare files recursively.";

    [ObservableProperty]
    private bool _ignoreWhitespace;

    [ObservableProperty]
    private bool _ignoreCase;

    [ObservableProperty]
    private bool _ignoreBlankLines;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIgnoreRegex))]
    private string _ignoreRegexPattern = string.Empty;

    public bool HasIgnoreRegex => !string.IsNullOrWhiteSpace(IgnoreRegexPattern);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CodeWrapMode))]
    private bool _wordWrap;

    [ObservableProperty]
    private bool _collapseUnchanged;

    [ObservableProperty]
    private bool _showWhitespace;

    [ObservableProperty]
    private string _folderExcludePattern = "bin;obj;node_modules;*.tmp";

    [ObservableProperty]
    private IReadOnlyList<int> _minimapMarkers = [];

    public ObservableCollection<ThreeWayMerger.MergeConflictBlock> MergeConflicts { get; } = [];
    public bool HasMergeConflicts => MergeConflicts.Count > 0;

    [ObservableProperty]
    private bool _isFindOpen;

    [ObservableProperty]
    private string _findQuery = string.Empty;

    [ObservableProperty]
    private string _findStatus = string.Empty;

    [ObservableProperty]
    private string _sheetDiffSummary = "Compare two .xlsx or .csv files cell-by-cell with formula diffing.";

    [ObservableProperty]
    private string _imageDiffSummary = "Compare two images pixel-by-pixel with a red delta heatmap.";

    [ObservableProperty]
    private Bitmap? _leftDiffBitmap;

    [ObservableProperty]
    private Bitmap? _rightDiffBitmap;

    [ObservableProperty]
    private Bitmap? _heatmapDiffBitmap;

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
    private string _statusNote = "Compare text, code, Word, PDF, Excel, images, archives, or folders — F7/F8 jump hunks.";

    public DiffViewModel(
        DiffDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _imageToleranceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _imageToleranceTimer.Tick += (_, _) =>
        {
            _imageToleranceTimer.Stop();
            _ = RecomputeImageDiffAsync();
        };
        _session.DiffChanged += OnSessionDiffChanged;
        _baseText = _session.LeftText;
        if (string.IsNullOrEmpty(_session.LeftText) && string.IsNullOrEmpty(_session.RightText))
            _viewMode = DiffViewMode.Edit;
        RefreshFromSession();
    }

    public ObservableCollection<SideBySideRowItem> SideBySideRows { get; } = [];
    public ObservableCollection<UnifiedLineItem> UnifiedLines { get; } = [];
    public ObservableCollection<FolderDiffEntry> FolderEntries { get; } = [];
    public ObservableCollection<SpreadsheetCellDiff> SheetDiffRows { get; } = [];
    public ObservableCollection<BinaryHexDiffRow> BinaryHexRows { get; } = [];

    public bool IsSideBySide => ViewMode == DiffViewMode.SideBySide;
    public bool IsUnified => ViewMode == DiffViewMode.Unified;
    public bool IsEditMode => ViewMode == DiffViewMode.Edit;
    public bool IsThreeWayMode => ViewMode == DiffViewMode.ThreeWay;
    public bool IsFoldersMode => ViewMode == DiffViewMode.Folders;
    public bool IsSpreadsheetMode => ViewMode == DiffViewMode.Spreadsheet;
    public bool IsVisualImageMode => ViewMode == DiffViewMode.VisualImage;
    public bool IsBinaryHexMode => ViewMode == DiffViewMode.BinaryHex;
    public bool ShowTextHeaderStrip => ViewMode is DiffViewMode.SideBySide or DiffViewMode.Unified or DiffViewMode.Edit;
    public bool IsNotInlineEditing => !IsInlineEditing;
    public bool IsImageSideBySideMode => !IsImageWipeMode;
    public bool HasHunks => _session.Result.HunkRowIndices.Count > 0;
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public TextWrapping CodeWrapMode => WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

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

    partial void OnIgnoreBlankLinesChanged(bool value)
    {
        if (_syncing) return;
        _session.SetOptions(_session.Options with { IgnoreBlankLines = value });
    }

    partial void OnIgnoreRegexPatternChanged(string value)
    {
        if (_syncing) return;
        _session.SetOptions(_session.Options with { IgnoreRegexPattern = string.IsNullOrWhiteSpace(value) ? null : value });
    }

    partial void OnSelectedAlgorithmChanged(DiffAlgorithm value)
    {
        if (_syncing) return;
        _session.SetOptions(_session.Options with { Algorithm = value });
        StatusNote = $"Diff algorithm set to {value}.";
    }

    partial void OnHexDiffsOnlyChanged(bool value) => RebuildHexRows();

    partial void OnImageColorToleranceChanged(int value)
    {
        if (_syncing || _lastLeftImagePath is null || _lastRightImagePath is null) return;
        _imageToleranceTimer.Stop();
        _imageToleranceTimer.Start();
    }

    partial void OnCollapseUnchangedChanged(bool value) => RebuildVisibleRows();
    partial void OnFolderDiffsOnlyChanged(bool value) => RebuildFolderEntries();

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
            IgnoreBlankLines = _session.Options.IgnoreBlankLines;
            IgnoreRegexPattern = _session.Options.IgnoreRegexPattern ?? string.Empty;
            SelectedAlgorithm = _session.Options.Algorithm;
        }
        finally
        {
            _syncing = false;
        }

        RebuildVisibleRows();

        var res = _session.Result;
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
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    private void RebuildVisibleRows()
    {
        var res = _session.Result;
        var hunkStartMap = new Dictionary<int, int>();
        for (var h = 0; h < res.HunkRowIndices.Count; h++)
            hunkStartMap[res.HunkRowIndices[h]] = h;

        var keepSide = ComputeContextMask(res.SideBySide.Count, i => res.SideBySide[i].IsChange, radius: 3);
        SideBySideRows.Clear();
        var markers = new List<int>(res.SideBySide.Count);
        var hiddenSide = 0;
        for (var i = 0; i < res.SideBySide.Count; i++)
        {
            if (CollapseUnchanged && !keepSide[i])
            {
                hiddenSide++;
                continue;
            }
            if (hiddenSide > 0)
            {
                SideBySideRows.Add(SideBySideRowItem.CollapseDivider(hiddenSide));
                markers.Add(0);
                hiddenSide = 0;
            }
            var row = res.SideBySide[i];
            hunkStartMap.TryGetValue(i, out var hIdx);
            SideBySideRows.Add(SideBySideRowItem.From(row, hunkStartMap.ContainsKey(i) ? hIdx : null));
            markers.Add(row.LeftKind == DiffLineKind.Removed && row.RightKind == DiffLineKind.Added ? 3
                : row.RightKind == DiffLineKind.Added ? 1
                : row.LeftKind == DiffLineKind.Removed ? 2 : 0);
        }
        if (hiddenSide > 0)
        {
            SideBySideRows.Add(SideBySideRowItem.CollapseDivider(hiddenSide));
            markers.Add(0);
        }

        // Map inline spans from SideBySide rows to Unified lines by LeftLineLabel / RightLineLabel
        var leftSpanByLine = new Dictionary<string, IReadOnlyList<InlineDiffSpan>>(StringComparer.Ordinal);
        var rightSpanByLine = new Dictionary<string, IReadOnlyList<InlineDiffSpan>>(StringComparer.Ordinal);
        foreach (var sr in res.SideBySide)
        {
            if (!string.IsNullOrEmpty(sr.LeftLineLabel) && sr.LeftSpans is { Count: > 0 }) leftSpanByLine[sr.LeftLineLabel] = sr.LeftSpans;
            if (!string.IsNullOrEmpty(sr.RightLineLabel) && sr.RightSpans is { Count: > 0 }) rightSpanByLine[sr.RightLineLabel] = sr.RightSpans;
        }

        var keepUni = ComputeContextMask(res.Unified.Count, i => res.Unified[i].Kind != DiffLineKind.Unchanged, radius: 3);
        UnifiedLines.Clear();
        var hiddenUni = 0;
        var uniHunkCounter = 0;
        for (var i = 0; i < res.Unified.Count; i++)
        {
            var u = res.Unified[i];
            var isChange = u.Kind != DiffLineKind.Unchanged;
            var prevChange = i > 0 && res.Unified[i - 1].Kind != DiffLineKind.Unchanged;
            int? uHunkIdx = null;
            if (isChange && !prevChange) uHunkIdx = uniHunkCounter++;

            if (CollapseUnchanged && !keepUni[i])
            {
                hiddenUni++;
                continue;
            }
            if (hiddenUni > 0)
            {
                UnifiedLines.Add(UnifiedLineItem.CollapseDivider(hiddenUni));
                hiddenUni = 0;
            }
            IReadOnlyList<InlineDiffSpan>? spans = null;
            if (u.Kind == DiffLineKind.Removed && !string.IsNullOrEmpty(u.LeftLineLabel)) leftSpanByLine.TryGetValue(u.LeftLineLabel, out spans);
            else if (u.Kind == DiffLineKind.Added && !string.IsNullOrEmpty(u.RightLineLabel)) rightSpanByLine.TryGetValue(u.RightLineLabel, out spans);
            UnifiedLines.Add(UnifiedLineItem.From(u, spans, uHunkIdx));
        }
        if (hiddenUni > 0)
            UnifiedLines.Add(UnifiedLineItem.CollapseDivider(hiddenUni));

        MinimapMarkers = markers;
    }

    private static bool[] ComputeContextMask(int count, Func<int, bool> isChange, int radius)
    {
        var mask = new bool[count];
        for (var i = 0; i < count; i++)
        {
            if (!isChange(i)) continue;
            var lo = Math.Max(0, i - radius);
            var hi = Math.Min(count - 1, i + radius);
            for (var k = lo; k <= hi; k++) mask[k] = true;
        }
        return mask;
    }

    [RelayCommand] private void SetSideBySide() => ViewMode = DiffViewMode.SideBySide;
    [RelayCommand] private void SetUnified() => ViewMode = DiffViewMode.Unified;
    [RelayCommand] private void SetEditMode() => ViewMode = DiffViewMode.Edit;
    [RelayCommand] private void SetThreeWayMode() => ViewMode = DiffViewMode.ThreeWay;
    [RelayCommand] private void ToggleWordWrap() => WordWrap = !WordWrap;
    [RelayCommand] private void ToggleShowWhitespace() => ShowWhitespace = !ShowWhitespace;
    [RelayCommand] private void ToggleCollapseUnchanged() => CollapseUnchanged = !CollapseUnchanged;
    [RelayCommand] private void ToggleInlineEditing()
    {
        IsInlineEditing = !IsInlineEditing;
        if (IsInlineEditing && !IsSideBySide) ViewMode = DiffViewMode.SideBySide;
        StatusNote = IsInlineEditing
            ? "Inline Side-by-Side Editing ON — click any line to edit live (Enter/blur commits with Ctrl+Z undo)."
            : "Inline Side-by-Side Editing OFF.";
    }
    [RelayCommand] private void ToggleImageWipeMode() => IsImageWipeMode = !IsImageWipeMode;
    [RelayCommand] public void Undo() => _session.Undo();
    [RelayCommand] public void Redo() => _session.Redo();

    public void CommitInlineLineEdit(bool isLeft, int? lineNumber, string newText)
    {
        if (!lineNumber.HasValue) return;
        if (_session.EditSideLine(isLeft, lineNumber.Value, newText))
        {
            StatusNote = string.Create(CultureInfo.InvariantCulture,
                $"Edited {(isLeft ? "Left" : "Right")} line {lineNumber.Value} (Ctrl+Z to undo).");
        }
    }

    [RelayCommand]
    public void MergeAllLeftToRight()
    {
        if (_session.MergeAll(leftToRight: true))
            StatusNote = "Merged ALL changes Left → Right (Ctrl+Z to undo).";
    }

    [RelayCommand]
    public void MergeAllRightToLeft()
    {
        if (_session.MergeAll(leftToRight: false))
            StatusNote = "Merged ALL changes Right → Left (Ctrl+Z to undo).";
    }

    [RelayCommand]
    public void OpenFind() => IsFindOpen = true;

    [RelayCommand]
    public void CloseFind() { IsFindOpen = false; FindStatus = string.Empty; }

    [RelayCommand]
    public void FindNext() => FindInActiveView(forward: true);

    [RelayCommand]
    public void FindPrev() => FindInActiveView(forward: false);

    private void FindInActiveView(bool forward)
    {
        if (string.IsNullOrWhiteSpace(FindQuery)) { FindStatus = string.Empty; return; }

        if (IsUnified)
        {
            var matches = new List<int>();
            for (var i = 0; i < UnifiedLines.Count; i++)
                if (UnifiedLines[i].Text.Contains(FindQuery, StringComparison.OrdinalIgnoreCase)) matches.Add(i);
            if (matches.Count == 0) { FindStatus = "0 matches"; return; }
            var cur = SelectedUnifiedRowIndex;
            var idx = forward
                ? (matches.FindIndex(m => m > cur) is >= 0 and var f ? f : 0)
                : (matches.FindLastIndex(m => m < cur) is >= 0 and var b ? b : matches.Count - 1);
            SelectedUnifiedRowIndex = matches[idx];
            ScrollToRowRequested?.Invoke(this, matches[idx]);
            FindStatus = string.Create(CultureInfo.InvariantCulture, $"Match {idx + 1}/{matches.Count}");
            return;
        }

        if (IsFoldersMode)
        {
            var matches = new List<int>();
            for (var i = 0; i < FolderEntries.Count; i++)
                if (FolderEntries[i].RelativePath.Contains(FindQuery, StringComparison.OrdinalIgnoreCase)) matches.Add(i);
            if (matches.Count == 0) { FindStatus = "0 matches"; return; }
            var cur = SelectedFolderEntry is not null ? FolderEntries.IndexOf(SelectedFolderEntry) : -1;
            var idx = forward
                ? (matches.FindIndex(m => m > cur) is >= 0 and var f ? f : 0)
                : (matches.FindLastIndex(m => m < cur) is >= 0 and var b ? b : matches.Count - 1);
            SelectedFolderEntry = FolderEntries[matches[idx]];
            FindStatus = string.Create(CultureInfo.InvariantCulture, $"File {idx + 1}/{matches.Count}");
            return;
        }

        if (IsBinaryHexMode)
        {
            var matches = new List<int>();
            for (var i = 0; i < BinaryHexRows.Count; i++)
            {
                var r = BinaryHexRows[i];
                if (r.OffsetHex.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    r.LeftHex.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    r.RightHex.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    r.LeftAscii.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    r.RightAscii.Contains(FindQuery, StringComparison.OrdinalIgnoreCase))
                    matches.Add(i);
            }
            if (matches.Count == 0) { FindStatus = "0 matches"; return; }
            var cur = SelectedHexRowIndex;
            var idx = forward
                ? (matches.FindIndex(m => m > cur) is >= 0 and var f ? f : 0)
                : (matches.FindLastIndex(m => m < cur) is >= 0 and var b ? b : matches.Count - 1);
            SelectedHexRowIndex = matches[idx];
            ScrollToRowRequested?.Invoke(this, matches[idx]);
            FindStatus = string.Create(CultureInfo.InvariantCulture, $"Hex {idx + 1}/{matches.Count} (0x{BinaryHexRows[matches[idx]].OffsetHex})");
            return;
        }

        if (IsSpreadsheetMode)
        {
            var matches = new List<int>();
            for (var i = 0; i < SheetDiffRows.Count; i++)
            {
                var d = SheetDiffRows[i];
                if (d.SheetName.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    d.Address.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    d.LeftDisplay.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    d.RightDisplay.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    d.LeftFormula.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                    d.RightFormula.Contains(FindQuery, StringComparison.OrdinalIgnoreCase))
                    matches.Add(i);
            }
            if (matches.Count == 0) { FindStatus = "0 matches"; return; }
            var cur = SelectedSheetRowIndex;
            var idx = forward
                ? (matches.FindIndex(m => m > cur) is >= 0 and var f ? f : 0)
                : (matches.FindLastIndex(m => m < cur) is >= 0 and var b ? b : matches.Count - 1);
            SelectedSheetRowIndex = matches[idx];
            ScrollToRowRequested?.Invoke(this, matches[idx]);
            FindStatus = string.Create(CultureInfo.InvariantCulture, $"Cell {idx + 1}/{matches.Count} ({SheetDiffRows[matches[idx]].Address})");
            return;
        }

        var sideMatches = new List<int>();
        for (var i = 0; i < SideBySideRows.Count; i++)
        {
            var r = SideBySideRows[i];
            if (!r.IsCollapseDivider &&
                (r.LeftText.Contains(FindQuery, StringComparison.OrdinalIgnoreCase) ||
                 r.RightText.Contains(FindQuery, StringComparison.OrdinalIgnoreCase)))
                sideMatches.Add(i);
        }
        if (sideMatches.Count == 0) { FindStatus = "0 matches"; return; }
        var curSide = SelectedSideRowIndex;
        var sIdx = forward
            ? (sideMatches.FindIndex(m => m > curSide) is >= 0 and var sf ? sf : 0)
            : (sideMatches.FindLastIndex(m => m < curSide) is >= 0 and var sb ? sb : sideMatches.Count - 1);
        SelectedSideRowIndex = sideMatches[sIdx];
        ScrollToRowRequested?.Invoke(this, sideMatches[sIdx]);
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"Match {sIdx + 1}/{sideMatches.Count} (Row {sideMatches[sIdx] + 1})");
    }

    public void JumpToMinimapRow(int sideRowIdx)
    {
        if (sideRowIdx < 0) return;
        if (IsSideBySide && sideRowIdx < SideBySideRows.Count)
        {
            SelectedSideRowIndex = sideRowIdx;
            ScrollToRowRequested?.Invoke(this, sideRowIdx);
        }
        else if (IsUnified && UnifiedLines.Count > 0)
        {
            var mapped = Math.Clamp((int)Math.Round(sideRowIdx * (UnifiedLines.Count / (double)Math.Max(1, SideBySideRows.Count))), 0, UnifiedLines.Count - 1);
            SelectedUnifiedRowIndex = mapped;
            ScrollToRowRequested?.Invoke(this, mapped);
        }
    }

    public void MergeSpecificHunk(int hunkIndex, bool leftToRight)
    {
        if (_session.MergeHunk(hunkIndex, leftToRight))
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Merged hunk {hunkIndex + 1} {(leftToRight ? "Left → Right" : "Right → Left")} (Ctrl+Z to undo).");
    }

    [RelayCommand]
    private void TakeLeftHunk()
    {
        if (!HasHunks) return;
        var idx = _currentHunkIndex < 0 ? 0 : _currentHunkIndex;
        MergeSpecificHunk(idx, leftToRight: true);
    }

    [RelayCommand]
    private void TakeRightHunk()
    {
        if (!HasHunks) return;
        var idx = _currentHunkIndex < 0 ? 0 : _currentHunkIndex;
        MergeSpecificHunk(idx, leftToRight: false);
    }

    [RelayCommand]
    public async Task SaveLeftFileAsync()
    {
        var dest = _session.LeftSourcePath ?? await _fileDialogService.ShowSaveFileAsync(_session.LeftTitle, Path.GetExtension(_session.LeftTitle) is { Length: > 0 } e ? e : ".txt");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveLeftFileAsync(dest);
        StatusNote = $"Saved merged Left file → {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task SaveRightFileAsync()
    {
        var dest = _session.RightSourcePath ?? await _fileDialogService.ShowSaveFileAsync(_session.RightTitle, Path.GetExtension(_session.RightTitle) is { Length: > 0 } e ? e : ".txt");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveRightFileAsync(dest);
        StatusNote = $"Saved merged Right file → {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task LoadBaseFileAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            BaseText = await Task.Run(() => DiffTextLoader.LoadFileText(path));
            ThreeWayStatusText = $"Loaded Base: {Path.GetFileName(path)}";
        }
        catch (Exception ex) { ThreeWayStatusText = $"Load Base failed: {ex.Message}"; }
    }

    [RelayCommand]
    public void RunThreeWayMerge()
    {
        var res = ThreeWayMerger.Merge(BaseText ?? string.Empty, LeftText ?? string.Empty, RightText ?? string.Empty);
        MergedOutputText = res.MergedText;
        RefreshMergeConflicts();
        ThreeWayStatusText = res.ConflictCount == 0
            ? string.Create(CultureInfo.InvariantCulture, $"Clean 3-way merge — {res.AutoMergedCount} change(s) auto-merged, 0 conflicts.")
            : string.Create(CultureInfo.InvariantCulture, $"{res.AutoMergedCount} auto-merged · {res.ConflictCount} conflict(s) — click Accept Left / Right / Both below");
    }

    private void RefreshMergeConflicts()
    {
        MergeConflicts.Clear();
        foreach (var c in ThreeWayMerger.ParseConflicts(MergedOutputText ?? string.Empty))
            MergeConflicts.Add(c);
        OnPropertyChanged(nameof(HasMergeConflicts));
    }

    public void ResolveSingleConflict(int conflictIndex, string choice)
    {
        MergedOutputText = ThreeWayMerger.ResolveConflict(MergedOutputText ?? string.Empty, conflictIndex, choice);
        RefreshMergeConflicts();
        ThreeWayStatusText = MergeConflicts.Count == 0
            ? "All merge conflicts resolved! Ready to Save Merged."
            : string.Create(CultureInfo.InvariantCulture, $"Resolved conflict ({choice}) · {MergeConflicts.Count} remaining.");
    }

    [RelayCommand]
    public void ResolveAllConflicts(string choice)
    {
        if (MergeConflicts.Count == 0) return;
        MergedOutputText = ThreeWayMerger.ResolveConflict(MergedOutputText ?? string.Empty, -1, choice);
        RefreshMergeConflicts();
        ThreeWayStatusText = $"Resolved all conflicts using '{choice}'. Ready to Save Merged.";
    }

    [RelayCommand]
    public async Task SaveMergedOutputAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync("merged.txt", ".txt");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await File.WriteAllTextAsync(dest, MergedOutputText ?? string.Empty, new UTF8Encoding(false));
        StatusNote = $"Saved 3-way merged file → {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task ExportPdfRedlineAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync("Diff_Redline_Report.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportPdfRedlineAsync(dest);
        StatusNote = $"Exported PDF Redline Report → {Path.GetFileName(dest)}";
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public async Task ExportHtmlReportAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync("Diff_Report.html", ".html");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await Task.Run(() => DiffProExporter.ExportHtmlReport(_session.LeftTitle, _session.RightTitle, _session.Result, dest));
        StatusNote = $"Exported standalone HTML5 Diff Report → {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task CompareBinaryHexAsync()
    {
        var left = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(left)) return;
        var right = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(right)) return;
        _lastLeftHexPath = left;
        _lastRightHexPath = right;
        _hexWindowOffset = 0;
        await LoadHexWindowAsync(0);
    }

    [RelayCommand]
    public async Task LoadPrevHexWindowAsync()
    {
        if (!CanLoadPrevHexWindow) return;
        await LoadHexWindowAsync(Math.Max(0, _hexWindowOffset - HexWindowBytes));
    }

    [RelayCommand]
    public async Task LoadNextHexWindowAsync()
    {
        if (!CanLoadNextHexWindow) return;
        await LoadHexWindowAsync(_hexWindowOffset + HexWindowBytes);
    }

    private async Task LoadHexWindowAsync(long startOffset)
    {
        if (string.IsNullOrWhiteSpace(_lastLeftHexPath) || string.IsNullOrWhiteSpace(_lastRightHexPath)) return;
        var left = _lastLeftHexPath;
        var right = _lastRightHexPath;
        try
        {
            var grid = await Task.Run(() => DiffProExporter.CompareBinaryHexGrid(left, right, HexWindowBytes, startOffset));
            _hexWindowOffset = grid.WindowOffset;
            _hexActualFileBytes = grid.ActualFileBytes;
            _allHexRows.Clear();
            _allHexRows.AddRange(grid.Rows);
            RebuildHexRows();

            IsHexTruncated = grid.IsTruncated;
            CanLoadPrevHexWindow = grid.WindowOffset > 0;
            CanLoadNextHexWindow = grid.WindowOffset + grid.TotalBytes < grid.ActualFileBytes;
            HexTruncationNotice = grid.IsTruncated
                ? string.Create(CultureInfo.InvariantCulture,
                    $"Large binary window: showing 0x{grid.WindowOffset:X8}–0x{grid.WindowOffset + grid.TotalBytes:X8} of {grid.ActualFileBytes / (1024.0 * 1024.0):0.00} MB total")
                : string.Empty;

            HexDiffSummary = string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(left)} ↔ {Path.GetFileName(right)}  ·  {grid.ChangedBytes:N0} / {grid.TotalBytes:N0} byte(s) differ  ·  {grid.Rows.Count:N0} rows (16 B/row)");
            ViewMode = DiffViewMode.BinaryHex;
            StatusNote = grid.IsTruncated ? $"{HexDiffSummary}  ·  {HexTruncationNotice}" : HexDiffSummary;
        }
        catch (Exception ex) { StatusNote = $"Hex diff failed: {ex.Message}"; }
    }

    private void RebuildHexRows()
    {
        BinaryHexRows.Clear();
        foreach (var row in _allHexRows)
        {
            if (HexDiffsOnly && !row.HasDiff) continue;
            BinaryHexRows.Add(row);
        }
        SelectedHexRowIndex = BinaryHexRows.Count > 0 ? 0 : -1;
    }

    [RelayCommand]
    public void JumpToHexOffset()
    {
        if (BinaryHexRows.Count == 0 || string.IsNullOrWhiteSpace(HexOffsetQuery)) return;
        var raw = HexOffsetQuery.Trim();
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) raw = raw[2..];
        if (!long.TryParse(raw, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var targetOffset))
        {
            StatusNote = $"Invalid hex offset '{HexOffsetQuery}' (example: 0x0010 or 1A0).";
            return;
        }
        var aligned = targetOffset - (targetOffset % 16);
        var idx = -1;
        for (var i = 0; i < BinaryHexRows.Count; i++)
        {
            if (BinaryHexRows[i].Offset >= aligned) { idx = i; break; }
        }
        if (idx < 0) idx = BinaryHexRows.Count - 1;
        SelectedHexRowIndex = idx;
        ScrollToRowRequested?.Invoke(this, idx);
        StatusNote = string.Create(CultureInfo.InvariantCulture, $"Jumped to offset 0x{BinaryHexRows[idx].Offset:X8}");
    }

    [RelayCommand]
    public void NextHexDiff() => JumpHexDiff(forward: true);

    [RelayCommand]
    public void PrevHexDiff() => JumpHexDiff(forward: false);

    private void JumpHexDiff(bool forward)
    {
        if (BinaryHexRows.Count == 0) return;
        var diffIndices = new List<int>();
        for (var i = 0; i < BinaryHexRows.Count; i++)
            if (BinaryHexRows[i].HasDiff) diffIndices.Add(i);
        if (diffIndices.Count == 0) { StatusNote = "Binary files are identical in displayed range."; return; }
        var cur = SelectedHexRowIndex;
        var next = forward
            ? (diffIndices.FindIndex(x => x > cur) is >= 0 and var f ? diffIndices[f] : diffIndices[0])
            : (diffIndices.FindLastIndex(x => x < cur) is >= 0 and var b ? diffIndices[b] : diffIndices[^1]);
        SelectedHexRowIndex = next;
        ScrollToRowRequested?.Invoke(this, next);
        StatusNote = string.Create(CultureInfo.InvariantCulture,
            $"Hex diff at 0x{BinaryHexRows[next].Offset:X8} ({BinaryHexRows[next].DiffByteCount} changed byte(s) in row)");
    }

    [RelayCommand] private void ToggleIgnoreBlankLines() => IgnoreBlankLines = !IgnoreBlankLines;

    [RelayCommand]
    public async Task CompareSpreadsheetsAsync()
    {
        var left = await _fileDialogService.ShowOpenFileAsync([".xlsx", ".csv"]);
        if (string.IsNullOrWhiteSpace(left)) return;
        var right = await _fileDialogService.ShowOpenFileAsync([".xlsx", ".csv"]);
        if (string.IsNullOrWhiteSpace(right)) return;
        try
        {
            var diffs = await Task.Run(() => DiffTextLoader.CompareSpreadsheets(left, right));
            SheetDiffRows.Clear();
            foreach (var d in diffs) SheetDiffRows.Add(d);
            SheetDiffSummary = string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(left)} ↔ {Path.GetFileName(right)}  ·  {diffs.Count} cell/formula difference(s)");
            ViewMode = DiffViewMode.Spreadsheet;
            StatusNote = SheetDiffSummary;
        }
        catch (Exception ex) { StatusNote = $"Spreadsheet diff failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task CompareImagesAsync()
    {
        var left = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg", ".webp", ".bmp"]);
        if (string.IsNullOrWhiteSpace(left)) return;
        var right = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg", ".webp", ".bmp"]);
        if (string.IsNullOrWhiteSpace(right)) return;
        _lastLeftImagePath = left;
        _lastRightImagePath = right;
        await RecomputeImageDiffAsync();
    }

    private async Task RecomputeImageDiffAsync()
    {
        if (string.IsNullOrWhiteSpace(_lastLeftImagePath) || string.IsNullOrWhiteSpace(_lastRightImagePath)) return;
        _imageDiffCts?.Cancel();
        _imageDiffCts?.Dispose();
        var cts = new CancellationTokenSource();
        _imageDiffCts = cts;
        var token = cts.Token;

        var left = _lastLeftImagePath;
        var right = _lastRightImagePath;
        var tol = Math.Clamp(ImageColorTolerance, 0, 255);
        try
        {
            var report = await Task.Run(() => DiffTextLoader.CompareImages(left, right, tol), token);
            if (token.IsCancellationRequested) return;
            DisposeImageBitmaps();
            using (var msL = new MemoryStream(report.LeftPngBytes)) LeftDiffBitmap = new Bitmap(msL);
            using (var msR = new MemoryStream(report.RightPngBytes)) RightDiffBitmap = new Bitmap(msR);
            using (var msH = new MemoryStream(report.HeatmapPngBytes)) HeatmapDiffBitmap = new Bitmap(msH);
            ImageDiffSummary = string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(left)} ↔ {Path.GetFileName(right)}  ·  {report.Width}×{report.Height} px  ·  ΔRGB>{report.Tolerance}: {report.ChangedPixels:N0} px ({report.ChangedPercent:0.##}%)");
            ViewMode = DiffViewMode.VisualImage;
            StatusNote = ImageDiffSummary;
        }
        catch (OperationCanceledException) { /* superseded by newer slider value */ }
        catch (Exception ex) { StatusNote = $"Image diff failed: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task CompareFoldersAsync()
    {
        var leftDir = await _fileDialogService.ShowOpenFolderAsync("Select Left (Original) Folder");
        if (string.IsNullOrWhiteSpace(leftDir)) return;
        var rightDir = await _fileDialogService.ShowOpenFolderAsync("Select Right (Modified) Folder");
        if (string.IsNullOrWhiteSpace(rightDir)) return;

        _lastLeftFolder = leftDir;
        _lastRightFolder = rightDir;
        await RefreshFolderComparisonAsync();
    }

    [RelayCommand]
    private async Task RefreshFolderComparisonAsync()
    {
        if (string.IsNullOrWhiteSpace(_lastLeftFolder) || string.IsNullOrWhiteSpace(_lastRightFolder)) return;
        try
        {
            StatusNote = "Comparing folders...";
            var excludes = (FolderExcludePattern ?? string.Empty)
                .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var items = await Task.Run(() => FolderDiffService.Compare(_lastLeftFolder, _lastRightFolder, excludes));
            _allFolderEntries.Clear();
            _allFolderEntries.AddRange(items);
            RebuildFolderEntries();

            var mod = items.Count(i => i.Status == FolderDiffStatus.Modified);
            var add = items.Count(i => i.Status == FolderDiffStatus.Added);
            var rem = items.Count(i => i.Status == FolderDiffStatus.Removed);
            FolderSummaryText = string.Create(CultureInfo.InvariantCulture,
                $"{Path.GetFileName(_lastLeftFolder)} ↔ {Path.GetFileName(_lastRightFolder)}  ·  {mod} modified · +{add} added · −{rem} removed ({items.Count} total)");
            ViewMode = DiffViewMode.Folders;
            StatusNote = "Double-click any file row to diff, or use Mirror L→R / Update Newer for batch sync.";
        }
        catch (Exception ex)
        {
            StatusNote = $"Folder diff failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task MirrorFoldersLeftToRightAsync()
    {
        if (_lastLeftFolder is null || _lastRightFolder is null || _allFolderEntries.Count == 0) return;
        try
        {
            var count = await Task.Run(() => FolderDiffService.MirrorLeftToRight(_allFolderEntries, _lastLeftFolder, _lastRightFolder, deleteExtraRight: false));
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Batch synced {count} file(s) Left → Right");
            await RefreshFolderComparisonAsync();
        }
        catch (Exception ex) { StatusNote = $"Batch mirror failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task SyncNewerFoldersAsync()
    {
        if (_lastLeftFolder is null || _lastRightFolder is null || _allFolderEntries.Count == 0) return;
        try
        {
            var count = await Task.Run(() => FolderDiffService.SyncNewerFiles(_allFolderEntries, _lastLeftFolder, _lastRightFolder));
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Updated {count} newer file(s) across both folders");
            await RefreshFolderComparisonAsync();
        }
        catch (Exception ex) { StatusNote = $"Sync newer failed: {ex.Message}"; }
    }

    private void RebuildFolderEntries()
    {
        FolderEntries.Clear();
        foreach (var it in _allFolderEntries)
        {
            if (FolderDiffsOnly && it.Status == FolderDiffStatus.Identical) continue;
            FolderEntries.Add(it);
        }
    }

    [RelayCommand]
    public async Task SyncFolderEntryLeftToRightAsync()
    {
        if (SelectedFolderEntry is null || _lastLeftFolder is null || _lastRightFolder is null) return;
        try
        {
            await Task.Run(() => FolderDiffService.SyncCopy(SelectedFolderEntry, leftToRight: true, _lastLeftFolder, _lastRightFolder));
            StatusNote = $"Synced {SelectedFolderEntry.RelativePath} Left → Right";
            await RefreshFolderComparisonAsync();
        }
        catch (Exception ex) { StatusNote = $"Sync failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task SyncFolderEntryRightToLeftAsync()
    {
        if (SelectedFolderEntry is null || _lastLeftFolder is null || _lastRightFolder is null) return;
        try
        {
            await Task.Run(() => FolderDiffService.SyncCopy(SelectedFolderEntry, leftToRight: false, _lastLeftFolder, _lastRightFolder));
            StatusNote = $"Synced {SelectedFolderEntry.RelativePath} Right → Left";
            await RefreshFolderComparisonAsync();
        }
        catch (Exception ex) { StatusNote = $"Sync failed: {ex.Message}"; }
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
            _session.SetLeft(entry.RelativePath + " (Left)", leftText, markDirty: false, sourcePath: entry.LeftFullPath);
            _session.SetRight(entry.RelativePath + " (Right)", rightText, markDirty: false, sourcePath: entry.RightFullPath);
            ViewMode = DiffViewMode.SideBySide;
            StatusNote = $"Comparing {entry.RelativePath}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Could not compare {entry.RelativePath}: {ex.Message}";
        }
    }

    [RelayCommand] private void ToggleIgnoreWhitespace() => IgnoreWhitespace = !IgnoreWhitespace;
    [RelayCommand] private void ToggleIgnoreCase() => IgnoreCase = !IgnoreCase;

    [RelayCommand]
    private async Task OpenLeftFileAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var text = await Task.Run(() => DiffTextLoader.LoadFileText(path));
            _session.SetLeft(Path.GetFileName(path), text, sourcePath: path);
            StatusNote = $"Loaded left: {Path.GetFileName(path)}";
            if (IsEditMode) ViewMode = DiffViewMode.SideBySide;
        }
        catch (Exception ex) { StatusNote = $"Could not read file: {ex.Message}"; }
    }

    [RelayCommand]
    private async Task OpenRightFileAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var text = await Task.Run(() => DiffTextLoader.LoadFileText(path));
            _session.SetRight(Path.GetFileName(path), text, sourcePath: path);
            StatusNote = $"Loaded right: {Path.GetFileName(path)}";
            if (IsEditMode) ViewMode = DiffViewMode.SideBySide;
        }
        catch (Exception ex) { StatusNote = $"Could not read file: {ex.Message}"; }
    }

    [RelayCommand]
    private void SwapSides()
    {
        _session.Swap();
        StatusNote = "Swapped left and right sides.";
    }

    [RelayCommand]
    public void NextHunk()
    {
        if (IsBinaryHexMode) { NextHexDiff(); return; }
        if (IsSpreadsheetMode && SheetDiffRows.Count > 0)
        {
            SelectedSheetRowIndex = (SelectedSheetRowIndex + 1) % SheetDiffRows.Count;
            ScrollToRowRequested?.Invoke(this, SelectedSheetRowIndex);
            return;
        }
        var hunks = _session.Result.HunkRowIndices;
        if (hunks.Count == 0) return;
        _currentHunkIndex = (_currentHunkIndex + 1) % hunks.Count;
        JumpToHunk(_currentHunkIndex);
    }

    [RelayCommand]
    public void PrevHunk()
    {
        if (IsBinaryHexMode) { PrevHexDiff(); return; }
        if (IsSpreadsheetMode && SheetDiffRows.Count > 0)
        {
            SelectedSheetRowIndex = SelectedSheetRowIndex <= 0 ? SheetDiffRows.Count - 1 : SelectedSheetRowIndex - 1;
            ScrollToRowRequested?.Invoke(this, SelectedSheetRowIndex);
            return;
        }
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
            var visibleIdx = SideBySideRows.ToList().FindIndex(r => r.HunkIndex == hunkIdx);
            if (visibleIdx < 0 && !CollapseUnchanged) visibleIdx = sideRow;
            if (visibleIdx >= 0 && visibleIdx < SideBySideRows.Count)
            {
                SelectedSideRowIndex = visibleIdx;
                ScrollToRowRequested?.Invoke(this, visibleIdx);
            }
        }
        else
        {
            var visibleUniIdx = UnifiedLines.ToList().FindIndex(u => u.HunkIndex == hunkIdx);
            if (visibleUniIdx < 0) visibleUniIdx = FindUnifiedHunkIndex(hunkIdx);
            if (visibleUniIdx >= 0 && visibleUniIdx < UnifiedLines.Count)
            {
                SelectedUnifiedRowIndex = visibleUniIdx;
                ScrollToRowRequested?.Invoke(this, visibleUniIdx);
            }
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
        catch (Exception ex) { StatusNote = $"Save failed: {ex.Message}"; }
    }

    private void OnSessionDiffChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            RefreshFromSession();
        else
            Dispatcher.UIThread.Post(RefreshFromSession);
    }

    private void DisposeImageBitmaps()
    {
        LeftDiffBitmap?.Dispose(); LeftDiffBitmap = null;
        RightDiffBitmap?.Dispose(); RightDiffBitmap = null;
        HeatmapDiffBitmap?.Dispose(); HeatmapDiffBitmap = null;
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("diff.openLeft", "Diff: Open Left File...", "Diff", null, _ => OpenLeftFileAsync()),
        new("diff.openRight", "Diff: Open Right File...", "Diff", null, _ => OpenRightFileAsync()),
        new("diff.saveLeft", "Diff: Save Merged Left File...", "Diff", null, _ => SaveLeftFileAsync()),
        new("diff.saveRight", "Diff: Save Merged Right File...", "Diff", null, _ => SaveRightFileAsync()),
        new("diff.folders", "Diff: Compare Two Folders...", "Diff", null, _ => CompareFoldersAsync()),
        new("diff.sheets", "Diff: Compare Two Spreadsheets (.xlsx/.csv)...", "Diff", null, _ => CompareSpreadsheetsAsync()),
        new("diff.images", "Diff: Visual Image Pixel Diff...", "Diff", null, _ => CompareImagesAsync()),
        new("diff.hex", "Diff: Binary Hex Diff (Byte-Level)...", "Diff", null, _ => CompareBinaryHexAsync()),
        new("diff.threeWay", "Diff: 3-Way Merge Studio", "Diff", null, _ => { SetThreeWayMode(); return Task.CompletedTask; }),
        new("diff.htmlReport", "Diff: Export Standalone HTML5 Report...", "Diff", null, _ => ExportHtmlReportAsync()),
        new("diff.pdfRedline", "Diff: Export PDF Redline Report...", "Diff", null, _ => ExportPdfRedlineAsync()),
        new("diff.mergeRight", "Diff: Merge Current Hunk Left → Right", "Diff", null, _ => { TakeLeftHunk(); return Task.CompletedTask; }, () => HasHunks),
        new("diff.mergeLeft", "Diff: Merge Current Hunk Right → Left", "Diff", null, _ => { TakeRightHunk(); return Task.CompletedTask; }, () => HasHunks),
        new("diff.swap", "Diff: Swap Left and Right", "Diff", null, _ => { SwapSides(); return Task.CompletedTask; }),
        new("diff.savePatch", "Diff: Export Unified .patch...", "Diff", null, _ => SavePatchAsync())
    ];

    public void Dispose()
    {
        _imageToleranceTimer.Stop();
        _imageDiffCts?.Cancel();
        _imageDiffCts?.Dispose();
        _session.DiffChanged -= OnSessionDiffChanged;
        DisposeImageBitmaps();
    }
}
