using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.UI.Abstractions;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;

namespace Folio.Writer.UI.ViewModels;

public sealed record WriterOutlineItem(string BlockId, string Text, int Level)
{
    public Thickness Indent => new(Level * 12, 0, 0, 0);
}

public sealed partial class WriterViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly WriterDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private bool _syncingRibbon;
    private WriterBlock? _copiedFormatTemplate;

    public static IReadOnlyList<string> StyleOptions { get; } =
    [
        "Paragraph",
        "Title",
        "Subtitle",
        "Heading 1",
        "Heading 2",
        "Heading 3",
        "Quote",
        "Bullet List",
        "Numbered List"
    ];

    public static IReadOnlyList<string> FontOptions { get; } =
    [
        "Segoe UI",
        "Inter",
        "Georgia",
        "Times New Roman",
        "Consolas"
    ];

    public static IReadOnlyList<double> FontSizeOptions { get; } =
    [
        9, 10, 10.5, 11.5, 12, 13.5, 14.5, 16, 18, 22, 26, 32
    ];

    public static IReadOnlyList<double> LineSpacingOptions { get; } =
    [
        1.15, 1.45, 1.75, 2.0
    ];

    public static IReadOnlyList<string> PaperSizeOptions { get; } = ["A4", "Letter", "Legal"];
    public static IReadOnlyList<string> MarginOptions { get; } = ["Normal", "Narrow", "Wide"];
    public static IReadOnlyList<string> MarkupModeOptions { get; } = ["All Markup", "Final"];
    public static IReadOnlyList<string> TableBorderOptions { get; } = ["All", "Outer", "HeaderOnly", "None"];

    [ObservableProperty] private double _selectedLineSpacing = 1.45;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaperCanvasWidth))]
    private string _selectedPaperSize = "A4";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaperCanvasWidth))]
    private bool _isLandscape;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaperCanvasPadding))]
    private string _selectedMargins = "Normal";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomScale))]
    [NotifyPropertyChangedFor(nameof(ZoomLabel))]
    private double _zoomPercent = 100.0;

    [ObservableProperty] private bool _isOutlineOpen;
    [ObservableProperty] private bool _isCommentsOpen;
    [ObservableProperty] private string _newCommentText = string.Empty;
    [ObservableProperty] private string _newFootnoteText = string.Empty;
    [ObservableProperty] private string _hyperlinkUrlInput = "https://";
    [ObservableProperty] private bool _isTrackChangesEnabled;
    [ObservableProperty] private bool _isReadOnlyProtected;
    [ObservableProperty] private string _watermarkText = string.Empty;
    [ObservableProperty] private bool _isTwoColumnLayout;
    [ObservableProperty] private string _selectedMarkupMode = "All Markup";
    [ObservableProperty] private string _selectedTableBorderPreset = "All";
    private int _revisionCursor = -1;
    [ObservableProperty] private string _citationAuthor = string.Empty;
    [ObservableProperty] private string _citationTitle = string.Empty;
    [ObservableProperty] private string _citationYear = "2026";
    [ObservableProperty] private string _citationUrl = string.Empty;
    [ObservableProperty] private string _readabilitySummary = string.Empty;
    [ObservableProperty] private string _repeatedWordsText = "No repeated words detected.";
    [ObservableProperty] private bool _isFormatPainterActive;

    private (int Start, int Length) _pendingSelection;
    private int _activeTableRow;
    private int _activeTableCol;
    private bool _documentEditedSinceAuthorSync;

    [ObservableProperty] private string _headerText = string.Empty;
    [ObservableProperty] private string _footerText = string.Empty;
    [ObservableProperty] private bool _showPageNumbers = true;

    [ObservableProperty] private bool _isFindOpen;
    [ObservableProperty] private string _findQuery = string.Empty;
    [ObservableProperty] private string _replaceQuery = string.Empty;
    [ObservableProperty] private bool _findMatchCase;
    [ObservableProperty] private bool _findWholeWord;
    [ObservableProperty] private bool _findUseRegex;
    [ObservableProperty] private string _findStatus = string.Empty;
    private int _findMatchCursor = -1;

    [ObservableProperty] private WriterBlockViewModel? _activeBlock;
    [ObservableProperty] private string _selectedStyle = "Paragraph";
    [ObservableProperty] private string _selectedFont = "Segoe UI";
    [ObservableProperty] private double _selectedFontSize = 11.5;
    [ObservableProperty] private bool _isBold;
    [ObservableProperty] private bool _isItalic;
    [ObservableProperty] private bool _isUnderline;
    [ObservableProperty] private bool _isStrikethrough;
    [ObservableProperty] private bool _isAlignLeft = true;
    [ObservableProperty] private bool _isAlignCenter;
    [ObservableProperty] private bool _isAlignRight;
    [ObservableProperty] private bool _isAlignJustify;
    [ObservableProperty] private string _activeColorHex = "#111827";
    [ObservableProperty] private bool _isActiveTable;
    [ObservableProperty] private bool _isActiveImage;
    [ObservableProperty] private string _telemetryText = string.Empty;
    [ObservableProperty] private string? _loadedMergeFilePath;

    public WriterViewModel(
        WriterDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _session.StateChanged += OnSessionStateChanged;
        _session.BlocksReplaced += OnSessionBlocksReplaced;
        _selectedLineSpacing = session.Model.LineSpacing;
        _headerText = session.Model.HeaderText;
        _footerText = session.Model.FooterText;
        _showPageNumbers = session.Model.ShowPageNumbers;
        _selectedPaperSize = session.Model.PageSetup.PaperSize.ToString();
        _isLandscape = session.Model.PageSetup.Landscape;
        _selectedMargins = session.Model.PageSetup.Margins.ToString();
        _isTwoColumnLayout = session.Model.PageSetup.ColumnCount >= 2;
        _isTrackChangesEnabled = session.Model.TrackChangesEnabled;
        _isReadOnlyProtected = session.Model.IsReadOnlyProtected;
        _watermarkText = session.Model.WatermarkText;
        _differentFirstPageHeader = session.Model.DifferentFirstPageHeader;
        _showLineNumbers = session.Model.ShowLineNumbers;
        _showPageBorder = session.Model.ShowPageBorder;
        _smartTypographyEnabled = session.Model.SmartTypographyEnabled;
        _selectedTheme = session.Model.ThemeName;
        _selectedPaperTint = session.Model.PaperTint switch
        {
            WriterPaperTint.WarmCream => "Warm Cream",
            WriterPaperTint.Sepia => "Sepia",
            WriterPaperTint.DarkPaper => "Dark Paper",
            _ => "White"
        };

        RebuildBlocks();
        SyncComments();
        SyncFootnotes();
        SyncEndnotes();
        SyncIndexEntries();
        RebuildOutline();
        if (Blocks.Count > 0)
            SelectBlock(Blocks[0]);
        if (session.StartInAuthorStudio)
        {
            EnsureAuthorStudio();
            _session.IsInAuthorStudioMode = true;
            _isAuthorStudioMode = true;
        }
        UpdateTelemetry();
    }

    public ObservableCollection<WriterBlockViewModel> Blocks { get; } = [];
    public ObservableCollection<WriterBlockViewModel> LeftColumnBlocks { get; } = [];
    public ObservableCollection<WriterBlockViewModel> RightColumnBlocks { get; } = [];
    public ObservableCollection<WriterComment> Comments { get; } = [];
    public ObservableCollection<WriterFootnote> Footnotes { get; } = [];
    public ObservableCollection<WriterOutlineItem> OutlineItems { get; } = [];
    public ObservableCollection<string> MergeFields { get; } = ["Name", "Company", "Date"];

    public bool HasComments => Comments.Count > 0;
    public bool HasFootnotes => Footnotes.Count > 0;
    public bool HasOutline => OutlineItems.Count > 0;
    public bool HasPendingRevisions => _session.Model.Blocks.Any(b => b.HasRevisions);

    public double ZoomScale => Math.Clamp(ZoomPercent, 75.0, 200.0) / 100.0;
    public string ZoomLabel => string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(ZoomPercent)}%");
    public double PaperCanvasWidth => Math.Round(_session.Model.PageSetup.WidthPoints * (96.0 / 72.0));
    public Thickness PaperCanvasPadding
    {
        get
        {
            var m = Math.Round(_session.Model.PageSetup.MarginPoints * (96.0 / 72.0));
            return new Thickness(m, Math.Max(32, m * 0.65), m, Math.Max(32, m * 0.65));
        }
    }

    public void UpdateActiveSelection(int start, int length) => _pendingSelection = (Math.Max(0, start), Math.Max(0, length));
    public bool IsDirty => _session.IsDirty;
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;

    public event EventHandler<WriterBlockViewModel>? FocusBlockRequested;
    public event EventHandler<(WriterBlockViewModel Block, int Start, int Length)>? SelectRangeRequested;
    public event EventHandler? FocusFindRequested;
    public event EventHandler? FocusReplaceRequested;

    public void UpdateActiveTableCell(int row, int col)
    {
        _activeTableRow = Math.Max(0, row);
        _activeTableCol = Math.Max(0, col);
    }

    public double ActiveFirstLineIndentPixels => ActiveBlock is not null ? ActiveBlock.FirstLineIndentPixels : 0.0;
    public IReadOnlyList<double> ActiveTabStopsPoints => ActiveBlock?.Model.TabStopsPt ?? [];

    public void ApplyCustomMarginPoints(double marginPoints)
    {
        var clamped = Math.Clamp(marginPoints, 24.0, 144.0);
        _session.ExecuteSnapshotCommand("Resize Page Margins", () =>
        {
            _session.Model.PageSetup = _session.Model.PageSetup with { CustomMarginPoints = clamped };
        });
        OnPropertyChanged(nameof(PaperCanvasPadding));
        OnPropertyChanged(nameof(PaperMarginPixels));
    }

    public void ApplyFirstLineIndentPoints(double indentPoints)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var clamped = Math.Clamp(indentPoints, 0.0, 144.0);
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Adjust First-Line Indent", () =>
        {
            target.Model.FirstLineIndentPt = clamped;
        });
        target.RefreshVisuals();
        OnPropertyChanged(nameof(ActiveFirstLineIndentPixels));
    }

    public void ApplyTabStopsPoints(IReadOnlyList<double> stopsPt)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var target = ActiveBlock;
        var copy = stopsPt.OrderBy(x => x).ToList();
        _session.ExecuteSnapshotCommand("Edit Paragraph Tab Stops", () =>
        {
            target.Model.TabStopsPt = copy.ToList();
        });
        target.RefreshVisuals();
        OnPropertyChanged(nameof(ActiveTabStopsPoints));
    }

    partial void OnIsTrackChangesEnabledChanged(bool value) => _session.Model.TrackChangesEnabled = value;

    [RelayCommand] public void ZoomIn() => ZoomPercent = Math.Min(200, ZoomPercent + 15);
    [RelayCommand] public void ZoomOut() => ZoomPercent = Math.Max(75, ZoomPercent - 15);
    [RelayCommand] public void ZoomReset() => ZoomPercent = 100;
    [RelayCommand] public void ToggleOutline() => IsOutlineOpen = !IsOutlineOpen;
    [RelayCommand] public void ToggleComments() => IsCommentsOpen = !IsCommentsOpen;
    [RelayCommand] public void ToggleTrackChanges() => IsTrackChangesEnabled = !IsTrackChangesEnabled;
    [RelayCommand] public void ToggleProtectDocument()
    {
        IsReadOnlyProtected = !IsReadOnlyProtected;
        _session.Model.IsReadOnlyProtected = IsReadOnlyProtected;
        if (IsReadOnlyProtected) IsTrackChangesEnabled = true;
        OnDocumentMutated();
    }

    partial void OnWatermarkTextChanged(string value)
    {
        if (_syncingRibbon) return;
        _session.Model.WatermarkText = value ?? string.Empty;
        OnPropertyChanged(nameof(HasWatermark));
        OnDocumentMutated();
    }

    partial void OnIsTwoColumnLayoutChanged(bool value)
    {
        ApplyPageSetupFromUi();
        SyncTwoColumnSplit();
    }

    partial void OnSelectedMarkupModeChanged(string value)
    {
        var hide = string.Equals(value, "Final", StringComparison.OrdinalIgnoreCase);
        foreach (var b in Blocks)
        {
            b.HideRevisionMarkup = hide;
            b.RefreshVisuals();
        }
    }

    partial void OnSelectedTableBorderPresetChanged(string value)
    {
        if (_syncingRibbon || ActiveBlock is not { IsTable: true } tbl) return;
        if (!Enum.TryParse<WriterTableBorderPreset>(value, true, out var preset)) return;
        _session.ExecuteSnapshotCommand($"Table Borders: {preset}", () => tbl.Model.TableBorderPreset = preset);
        tbl.RebuildTableCells();
    }

    private void SyncTwoColumnSplit()
    {
        LeftColumnBlocks.Clear();
        RightColumnBlocks.Clear();
        if (!IsTwoColumnLayout) return;
        var mid = (Blocks.Count + 1) / 2;
        for (var i = 0; i < Blocks.Count; i++)
        {
            if (i < mid) LeftColumnBlocks.Add(Blocks[i]);
            else RightColumnBlocks.Add(Blocks[i]);
        }
    }

    partial void OnSelectedLineSpacingChanged(double value)
    {
        if (_syncingRibbon || value < 1.0) return;
        _session.ExecuteSnapshotCommand("Change Line Spacing", () =>
        {
            _session.Model.LineSpacing = value;
            foreach (var b in Blocks) b.LineSpacing = value;
        });
    }

    partial void OnHeaderTextChanged(string value)
    {
        if (_syncingRibbon) return;
        _session.Model.HeaderText = value ?? string.Empty;
        OnDocumentMutated();
    }

    partial void OnFooterTextChanged(string value)
    {
        if (_syncingRibbon) return;
        _session.Model.FooterText = value ?? string.Empty;
        OnDocumentMutated();
    }

    partial void OnShowPageNumbersChanged(bool value)
    {
        if (_syncingRibbon) return;
        _session.Model.ShowPageNumbers = value;
        OnDocumentMutated();
    }

    partial void OnSelectedPaperSizeChanged(string value) => ApplyPageSetupFromUi();
    partial void OnIsLandscapeChanged(bool value) => ApplyPageSetupFromUi();
    partial void OnSelectedMarginsChanged(string value) => ApplyPageSetupFromUi();

    private void ApplyPageSetupFromUi()
    {
        if (_syncingRibbon) return;
        var paper = Enum.TryParse<WriterPaperSize>(SelectedPaperSize, out var p) ? p : WriterPaperSize.A4;
        var margins = Enum.TryParse<WriterMarginPreset>(SelectedMargins, out var m) ? m : WriterMarginPreset.Normal;
        _session.ExecuteSnapshotCommand("Update Page Setup", () =>
        {
            _session.Model.PageSetup = new WriterPageSetup(paper, IsLandscape, margins, IsTwoColumnLayout ? 2 : 1);
        });
        OnPropertyChanged(nameof(PaperCanvasWidth));
        OnPropertyChanged(nameof(PaperCanvasPadding));
        OnPropertyChanged(nameof(PaperMarginPixels));
    }

    private void SyncComments()
    {
        Comments.Clear();
        foreach (var c in _session.Model.Comments) Comments.Add(c);
        OnPropertyChanged(nameof(HasComments));
    }

    private void SyncFootnotes()
    {
        Footnotes.Clear();
        foreach (var fn in _session.Model.Footnotes.OrderBy(f => f.Number)) Footnotes.Add(fn);
        OnPropertyChanged(nameof(HasFootnotes));
    }

    private void RebuildOutline()
    {
        OutlineItems.Clear();
        foreach (var b in _session.Model.Blocks)
        {
            if (b.Kind is WriterBlockKind.Title or WriterBlockKind.Heading1 or WriterBlockKind.Heading2 or WriterBlockKind.Heading3
                && !string.IsNullOrWhiteSpace(b.Text))
            {
                var level = b.Kind switch
                {
                    WriterBlockKind.Title => 0,
                    WriterBlockKind.Heading1 => 0,
                    WriterBlockKind.Heading2 => 1,
                    _ => 2
                };
                OutlineItems.Add(new WriterOutlineItem(b.Id, b.Text.Trim(), level));
            }
        }
        OnPropertyChanged(nameof(HasOutline));
    }

    [RelayCommand]
    public void AddComment()
    {
        if (string.IsNullOrWhiteSpace(NewCommentText)) return;
        var comment = new WriterComment(
            Guid.NewGuid().ToString("N"),
            ActiveBlock?.Model.Id ?? string.Empty,
            Environment.UserName,
            DateTimeOffset.UtcNow,
            NewCommentText.Trim());
        _session.ExecuteSnapshotCommand("Add Comment", () => _session.Model.Comments.Add(comment));
        NewCommentText = string.Empty;
        SyncComments();
    }

    [RelayCommand]
    public void ToggleResolveComment(string commentId)
    {
        var idx = _session.Model.Comments.FindIndex(c => c.Id == commentId);
        if (idx < 0) return;
        _session.ExecuteSnapshotCommand("Toggle Resolve Comment", () =>
        {
            _session.Model.Comments[idx] = _session.Model.Comments[idx] with { Resolved = !_session.Model.Comments[idx].Resolved };
        });
        SyncComments();
    }

    [RelayCommand]
    public void DeleteComment(string commentId)
    {
        _session.ExecuteSnapshotCommand("Delete Comment", () => _session.Model.Comments.RemoveAll(c => c.Id == commentId));
        SyncComments();
    }

    [RelayCommand]
    public void AddFootnote()
    {
        if (string.IsNullOrWhiteSpace(NewFootnoteText)) return;
        var nextNum = _session.Model.Footnotes.Count == 0 ? 1 : _session.Model.Footnotes.Max(f => f.Number) + 1;
        var fn = new WriterFootnote(Guid.NewGuid().ToString("N"), nextNum, ActiveBlock?.Model.Id ?? string.Empty, NewFootnoteText.Trim());
        _session.ExecuteSnapshotCommand("Insert Footnote", () => _session.Model.Footnotes.Add(fn));
        NewFootnoteText = string.Empty;
        SyncFootnotes();
    }

    [RelayCommand]
    public void DeleteFootnote(string footnoteId)
    {
        _session.ExecuteSnapshotCommand("Delete Footnote", () =>
        {
            _session.Model.Footnotes.RemoveAll(f => f.Id == footnoteId);
            for (var i = 0; i < _session.Model.Footnotes.Count; i++)
                _session.Model.Footnotes[i] = _session.Model.Footnotes[i] with { Number = i + 1 };
        });
        SyncFootnotes();
    }

    [RelayCommand]
    public void JumpToBlock(string blockId)
    {
        var target = Blocks.FirstOrDefault(b => b.Model.Id == blockId);
        if (target is not null)
        {
            SelectBlock(target);
            FocusBlockRequested?.Invoke(this, target);
        }
    }

    [RelayCommand]
    public void JumpToCommentBlock(string blockId) => JumpToBlock(blockId);

    [RelayCommand]
    public void AcceptAllRevisions()
    {
        if (!HasPendingRevisions) return;
        _session.ExecuteSnapshotCommand("Accept All Revisions", () => _session.Model.AcceptAllRevisions());
        foreach (var b in Blocks) b.RefreshVisuals();
        OnPropertyChanged(nameof(HasPendingRevisions));
        UpdateTelemetry();
    }

    [RelayCommand]
    public void RejectAllRevisions()
    {
        if (!HasPendingRevisions) return;
        _session.ExecuteSnapshotCommand("Reject All Revisions", () => _session.Model.RejectAllRevisions());
        foreach (var b in Blocks) b.RefreshVisuals();
        OnPropertyChanged(nameof(HasPendingRevisions));
        UpdateTelemetry();
    }

    [RelayCommand]
    public void JumpToNextRevision()
    {
        var revBlocks = Blocks.Where(b => b.Model.HasRevisions).ToList();
        if (revBlocks.Count == 0) { TelemetryText = "No pending tracked revisions"; return; }
        _revisionCursor = (_revisionCursor + 1) % revBlocks.Count;
        var target = revBlocks[_revisionCursor];
        SelectBlock(target);
        FocusBlockRequested?.Invoke(this, target);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Revision block {_revisionCursor + 1} of {revBlocks.Count}");
    }

    [RelayCommand]
    public void AcceptCurrentRevision()
    {
        var target = (ActiveBlock is not null && ActiveBlock.Model.HasRevisions)
            ? ActiveBlock
            : Blocks.FirstOrDefault(b => b.Model.HasRevisions);
        if (target is null) return;
        _session.ExecuteSnapshotCommand("Accept Revision", () => target.Model.AcceptFirstRevision());
        target.RefreshVisuals();
        OnPropertyChanged(nameof(HasPendingRevisions));
        UpdateTelemetry();
    }

    [RelayCommand]
    public void RejectCurrentRevision()
    {
        var target = (ActiveBlock is not null && ActiveBlock.Model.HasRevisions)
            ? ActiveBlock
            : Blocks.FirstOrDefault(b => b.Model.HasRevisions);
        if (target is null) return;
        _session.ExecuteSnapshotCommand("Reject Revision", () => target.Model.RejectFirstRevision());
        target.RefreshVisuals();
        OnPropertyChanged(nameof(HasPendingRevisions));
        UpdateTelemetry();
    }

    [RelayCommand]
    public void SetTableHeaderFill(string? hex)
    {
        if (ActiveBlock is not { IsTable: true } tbl || string.IsNullOrWhiteSpace(hex)) return;
        _session.ExecuteSnapshotCommand("Table Header Shading", () => tbl.Model.TableHeaderFillHex = hex);
        tbl.RebuildTableCells();
    }

    [RelayCommand]
    public void ToggleFormatPainter()
    {
        if (IsFormatPainterActive)
        {
            IsFormatPainterActive = false;
            _copiedFormatTemplate = null;
            return;
        }
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        _copiedFormatTemplate = ActiveBlock.Model.Clone();
        IsFormatPainterActive = true;
    }

    [RelayCommand]
    public void ClearFormatting()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Clear Formatting", () => target.Model.ClearFormatting());
        target.RefreshVisuals();
        SyncRibbonFromActive();
        RebuildOutline();
    }

    [RelayCommand]
    public void IndentIncrease()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock || ActiveBlock.Model.IndentLevel >= 3) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Increase Indent", () => target.Model.IndentLevel = Math.Min(3, target.Model.IndentLevel + 1));
        target.RefreshVisuals();
        RefreshListMarkers();
    }

    [RelayCommand]
    public void IndentDecrease()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock || ActiveBlock.Model.IndentLevel <= 0) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Decrease Indent", () => target.Model.IndentLevel = Math.Max(0, target.Model.IndentLevel - 1));
        target.RefreshVisuals();
        RefreshListMarkers();
    }

    [RelayCommand]
    public void ApplyHyperlink()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock || string.IsNullOrWhiteSpace(HyperlinkUrlInput)) return;
        var url = HyperlinkUrlInput.Trim();
        var (start, len) = _pendingSelection;
        if (len <= 0)
        {
            start = 0;
            len = ActiveBlock.Text?.Length ?? 0;
        }
        if (len <= 0) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Insert Hyperlink", () =>
            target.Model.ApplyInlineStyle(start, len, r => r with { HyperlinkUrl = url, Underline = true, TextColorHex = "#2563EB" }));
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void ToggleSuperscript() => ToggleScriptMode(WriterScriptMode.Superscript);

    [RelayCommand]
    public void ToggleSubscript() => ToggleScriptMode(WriterScriptMode.Subscript);

    private void ToggleScriptMode(WriterScriptMode mode)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var (start, len) = _pendingSelection;
        if (len <= 0) { start = 0; len = ActiveBlock.Text?.Length ?? 0; }
        if (len <= 0) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Toggle {mode}", () =>
            target.Model.ApplyInlineStyle(start, len, r => r with { ScriptMode = r.ScriptMode == mode ? WriterScriptMode.Normal : mode }));
        target.RefreshVisuals();
    }

    [RelayCommand]
    public async Task LoadMergeDataSourceAsync()
    {
        var dataFile = await _fileDialogService.ShowOpenFileAsync([".csv", ".xlsx"]);
        if (string.IsNullOrWhiteSpace(dataFile) || !File.Exists(dataFile)) return;
        var ds = await Task.Run(() => MailMergeService.LoadData(dataFile));
        LoadedMergeFilePath = dataFile;
        MergeFields.Clear();
        foreach (var h in ds.Headers) MergeFields.Add(h);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Merge data: {ds.Records.Count} rows ({ds.Headers.Count} fields)");
    }

    [RelayCommand]
    public void InsertMergeField(string? fieldName)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var key = string.IsNullOrWhiteSpace(fieldName) ? "Name" : fieldName.Trim();
        ActiveBlock.Text = (ActiveBlock.Text ?? string.Empty) + $"{{{{{key}}}}}";
    }

    [RelayCommand]
    public async Task RunMailMergeAsync(string format)
    {
        var dataFile = LoadedMergeFilePath;
        if (string.IsNullOrWhiteSpace(dataFile) || !File.Exists(dataFile))
        {
            dataFile = await _fileDialogService.ShowOpenFileAsync([".csv", ".xlsx"]);
            if (string.IsNullOrWhiteSpace(dataFile) || !File.Exists(dataFile)) return;
            LoadedMergeFilePath = dataFile;
        }
        var outFolder = await _fileDialogService.ShowOpenFolderAsync("Select Mail Merge Output Folder");
        if (string.IsNullOrWhiteSpace(outFolder)) return;

        var asPdf = string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase);
        var count = await MailMergeService.RunBatchMergeAsync(_session.Model, dataFile, outFolder, exportPdf: asPdf);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Merged {count} {(asPdf ? "PDF" : "DOCX")} files");
    }

    [RelayCommand]
    public void HighlightSelection(string hex)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var (start, len) = _pendingSelection;
        if (len <= 0)
        {
            start = 0;
            len = ActiveBlock.Text?.Length ?? 0;
        }
        if (len <= 0) return;
        var hl = hex == "none" ? null : hex;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Highlight Text", () =>
        {
            target.Model.ApplyInlineStyle(start, len, r => r with { HighlightHex = hl });
        });
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void InsertToc()
    {
        var headings = _session.Model.Blocks
            .Where(b => b.Kind is WriterBlockKind.Heading1 or WriterBlockKind.Heading2 or WriterBlockKind.Heading3
                        && !string.IsNullOrWhiteSpace(b.Text)
                        && !string.Equals(b.Text.Trim(), "Table of Contents", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (headings.Count == 0) return;

        var insertAt = 0;
        while (insertAt < _session.Model.Blocks.Count &&
               _session.Model.Blocks[insertAt].Kind is WriterBlockKind.Title or WriterBlockKind.Subtitle or WriterBlockKind.Divider)
        {
            insertAt++;
        }

        var tocBlocks = new List<WriterBlock>
        {
            WriterBlock.Create(WriterBlockKind.Heading2, "Table of Contents")
        };
        var h1 = 0;
        var h2 = 0;
        foreach (var h in headings)
        {
            string entryText;
            if (h.Kind == WriterBlockKind.Heading1)
            {
                h1++;
                h2 = 0;
                entryText = string.Create(CultureInfo.InvariantCulture, $"{h1}. {h.Text.Trim()}");
            }
            else if (h.Kind == WriterBlockKind.Heading2)
            {
                h2++;
                var prefix = h1 > 0 ? $"{h1}.{h2}" : $"{h2}";
                entryText = string.Create(CultureInfo.InvariantCulture, $"    {prefix}  {h.Text.Trim()}");
            }
            else
            {
                entryText = $"        · {h.Text.Trim()}";
            }

            var line = WriterBlock.Create(WriterBlockKind.Paragraph, entryText);
            line.FontSize = 10.5;
            line.TextColorHex = "#334155";
            tocBlocks.Add(line);
        }
        tocBlocks.Add(WriterBlock.Create(WriterBlockKind.Divider));

        _session.ExecuteSnapshotCommand("Insert Table of Contents", () =>
        {
            for (var i = 0; i < tocBlocks.Count; i++)
                _session.Model.Blocks.Insert(insertAt + i, tocBlocks[i]);
        });
        RebuildBlocks();
        RebuildOutline();
        if (insertAt < Blocks.Count) SelectBlock(Blocks[insertAt]);
        UpdateTelemetry();
    }

    [RelayCommand] public void Undo() => _session.Undo();
    [RelayCommand] public void Redo() => _session.Redo();

    [RelayCommand]
    public async Task InsertImageAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".png", ".jpg", ".jpeg"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var bytes = await File.ReadAllBytesAsync(path);
        var idx = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) : Blocks.Count - 1;
        if (idx < 0) idx = Blocks.Count - 1;
        var insertAt = idx + 1;
        var model = WriterBlock.Create(WriterBlockKind.Image);
        model.ImageBytes = bytes;
        _session.ExecuteSnapshotCommand("Insert Image", () => _session.Model.Blocks.Insert(insertAt, model));
        var vm = new WriterBlockViewModel(model, _session.Model.LineSpacing, OnDocumentMutated, () => IsTrackChangesEnabled);
        Blocks.Insert(insertAt, vm);
        SelectBlock(vm);
        UpdateTelemetry();
    }

    [RelayCommand]
    public void SetImageWidth(string pctText)
    {
        if (ActiveBlock is null || !ActiveBlock.IsImage) return;
        if (!double.TryParse(pctText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pct)) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Resize Image", () => target.Model.ImageWidthPercent = Math.Clamp(pct, 25, 100));
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void OpenFind()
    {
        IsFindOpen = true;
        FocusFindRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void OpenReplace()
    {
        IsFindOpen = true;
        FocusReplaceRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CloseFind() { IsFindOpen = false; FindStatus = string.Empty; _findMatchCursor = -1; }

    private Regex? BuildFindRegex()
    {
        if (string.IsNullOrEmpty(FindQuery)) return null;
        try
        {
            var pattern = FindUseRegex ? FindQuery : Regex.Escape(FindQuery);
            if (FindWholeWord) pattern = $@"\b(?:{pattern})\b";
            var opts = FindMatchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
            return new Regex(pattern, opts, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException)
        {
            FindStatus = "Invalid regex";
            return null;
        }
    }

    private List<(int BlockIndex, int Start, int Length, int? Row, int? Col)> CollectFindMatches(Regex rx)
    {
        var matches = new List<(int, int, int, int?, int?)>();
        for (var bi = 0; bi < Blocks.Count; bi++)
        {
            var b = Blocks[bi];
            if (b.IsTextBlock && !string.IsNullOrEmpty(b.Text))
            {
                foreach (Match m in rx.Matches(b.Text))
                    if (m.Length > 0) matches.Add((bi, m.Index, m.Length, null, null));
            }
            else if (b.IsTable)
            {
                for (var r = 0; r < b.Model.TableRows.Count; r++)
                {
                    for (var c = 0; c < b.Model.TableRows[r].Count; c++)
                    {
                        var cell = b.Model.TableRows[r][c];
                        if (string.IsNullOrEmpty(cell)) continue;
                        foreach (Match m in rx.Matches(cell))
                            if (m.Length > 0) matches.Add((bi, m.Index, m.Length, r, c));
                    }
                }
            }
        }
        return matches;
    }

    [RelayCommand]
    public void FindNext() => FindStep(+1);

    [RelayCommand]
    public void FindPrev() => FindStep(-1);

    private void FindStep(int delta)
    {
        var rx = BuildFindRegex();
        if (rx is null || Blocks.Count == 0) { if (string.IsNullOrEmpty(FindQuery)) FindStatus = string.Empty; return; }
        var matches = CollectFindMatches(rx);
        if (matches.Count == 0)
        {
            _findMatchCursor = -1;
            FindStatus = "0 of 0";
            return;
        }
        _findMatchCursor = _findMatchCursor < 0
            ? (delta > 0 ? 0 : matches.Count - 1)
            : (_findMatchCursor + delta + matches.Count) % matches.Count;

        var hit = matches[_findMatchCursor];
        var block = Blocks[hit.BlockIndex];
        SelectBlock(block);
        if (hit.Row is null)
            SelectRangeRequested?.Invoke(this, (block, hit.Start, hit.Length));
        else
            FocusBlockRequested?.Invoke(this, block);
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"{_findMatchCursor + 1} of {matches.Count}");
    }

    [RelayCommand]
    public void ReplaceCurrent()
    {
        if (IsReadOnlyProtected) { TelemetryText = "Document is Review-Locked — disable Protect to edit."; return; }
        var rx = BuildFindRegex();
        if (rx is null) return;
        var matches = CollectFindMatches(rx);
        if (matches.Count == 0) { FindStatus = "0 of 0"; return; }
        if (_findMatchCursor < 0 || _findMatchCursor >= matches.Count) _findMatchCursor = 0;

        var hit = matches[_findMatchCursor];
        var target = Blocks[hit.BlockIndex];
        var replacement = ReplaceQuery ?? string.Empty;
        _session.ExecuteSnapshotCommand("Replace", () =>
        {
            if (hit.Row is { } r && hit.Col is { } c && target.IsTable)
            {
                var cell = target.Model.TableRows[r][c];
                target.Model.TableRows[r][c] = string.Concat(cell.AsSpan(0, hit.Start), replacement, cell.AsSpan(hit.Start + hit.Length));
                target.RebuildTableCells();
            }
            else if (target.IsTextBlock)
            {
                var updated = string.Concat(target.Text.AsSpan(0, hit.Start), replacement, target.Text.AsSpan(hit.Start + hit.Length));
                target.Model.UpdateTextPreservingRuns(updated, IsTrackChangesEnabled);
                target.SetTextSilently(target.Model.Text);
                target.RefreshVisuals();
            }
        });
        UpdateTelemetry();
        _findMatchCursor = Math.Max(-1, _findMatchCursor - 1);
        FindNext();
    }

    [RelayCommand]
    public void ReplaceAll()
    {
        if (IsReadOnlyProtected) { TelemetryText = "Document is Review-Locked — disable Protect to edit."; return; }
        var rx = BuildFindRegex();
        if (rx is null) return;
        var count = 0;
        var replacement = ReplaceQuery ?? string.Empty;
        _session.ExecuteSnapshotCommand("Replace All", () =>
        {
            foreach (var b in Blocks)
            {
                if (b.IsTextBlock && rx.IsMatch(b.Text))
                {
                    count += rx.Count(b.Text);
                    var updated = rx.Replace(b.Text, replacement);
                    b.Model.UpdateTextPreservingRuns(updated, IsTrackChangesEnabled);
                    b.SetTextSilently(b.Model.Text);
                    b.RefreshVisuals();
                }
                else if (b.IsTable)
                {
                    var tableChanged = false;
                    for (var r = 0; r < b.Model.TableRows.Count; r++)
                    {
                        for (var c = 0; c < b.Model.TableRows[r].Count; c++)
                        {
                            if (rx.IsMatch(b.Model.TableRows[r][c]))
                            {
                                count += rx.Count(b.Model.TableRows[r][c]);
                                b.Model.TableRows[r][c] = rx.Replace(b.Model.TableRows[r][c], replacement);
                                tableChanged = true;
                            }
                        }
                    }
                    if (tableChanged) b.RebuildTableCells();
                }
            }
        });
        UpdateTelemetry();
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"{count} replaced");
    }

    private void OnSessionBlocksReplaced(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _syncingRibbon = true;
            SelectedLineSpacing = _session.Model.LineSpacing;
            SelectedPaperSize = _session.Model.PageSetup.PaperSize.ToString();
            IsLandscape = _session.Model.PageSetup.Landscape;
            SelectedMargins = _session.Model.PageSetup.Margins.ToString();
            IsTwoColumnLayout = _session.Model.PageSetup.ColumnCount >= 2;
            WatermarkText = _session.Model.WatermarkText;
            SelectedTheme = _session.Model.ThemeName;
            SelectedPaperTint = _session.Model.PaperTint switch
            {
                WriterPaperTint.WarmCream => "Warm Cream",
                WriterPaperTint.Sepia => "Sepia",
                WriterPaperTint.DarkPaper => "Dark Paper",
                _ => "White"
            };
            ShowLineNumbers = _session.Model.ShowLineNumbers;
            ShowPageBorder = _session.Model.ShowPageBorder;
            DifferentFirstPageHeader = _session.Model.DifferentFirstPageHeader;
            HeaderText = _session.Model.HeaderText;
            FooterText = _session.Model.FooterText;
            ShowPageNumbers = _session.Model.ShowPageNumbers;
            IsTrackChangesEnabled = _session.Model.TrackChangesEnabled;
            IsReadOnlyProtected = _session.Model.IsReadOnlyProtected;
            _syncingRibbon = false;
            OnPropertyChanged(nameof(PaperCanvasWidth));
            OnPropertyChanged(nameof(PaperCanvasPadding));
            OnPropertyChanged(nameof(PaperMarginPixels));
            OnPropertyChanged(nameof(HasWatermark));
            RebuildBlocks();
            SyncComments();
            SyncFootnotes();
            SyncEndnotes();
            SyncIndexEntries();
            RebuildOutline();
            if (Blocks.Count > 0) SelectBlock(Blocks[0]);
            OnPropertyChanged(nameof(HasPendingRevisions));
            UpdateTelemetry();
        });
    }

    private void RebuildBlocks()
    {
        foreach (var old in Blocks) old.Dispose();
        Blocks.Clear();
        if (_session.Model.Blocks.Count == 0)
            _session.Model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph));

        foreach (var block in _session.Model.Blocks)
        {
            var vm = new WriterBlockViewModel(block, _session.Model.LineSpacing, OnDocumentMutated, () => IsTrackChangesEnabled)
            {
                HideRevisionMarkup = string.Equals(SelectedMarkupMode, "Final", StringComparison.OrdinalIgnoreCase)
            };
            Blocks.Add(vm);
        }

        RefreshListMarkers();
        SyncTwoColumnSplit();
    }

    public void SelectBlock(WriterBlockViewModel? block)
    {
        if (ReferenceEquals(ActiveBlock, block)) return;
        if (ActiveBlock is not null) ActiveBlock.IsActive = false;
        ActiveBlock = block;
        OnPropertyChanged(nameof(ActiveFirstLineIndentPixels));
        OnPropertyChanged(nameof(ActiveTabStopsPoints));
        if (ActiveBlock is not null)
        {
            if (IsFormatPainterActive && _copiedFormatTemplate is not null && ActiveBlock.IsTextBlock)
            {
                var target = ActiveBlock;
                var tpl = _copiedFormatTemplate;
                _session.ExecuteSnapshotCommand("Apply Format Painter", () =>
                {
                    target.Model.FontFamily = tpl.FontFamily;
                    target.Model.FontSize = tpl.FontSize;
                    target.Model.Bold = tpl.Bold;
                    target.Model.Italic = tpl.Italic;
                    target.Model.Underline = tpl.Underline;
                    target.Model.Strikethrough = tpl.Strikethrough;
                    target.Model.TextColorHex = tpl.TextColorHex;
                    target.Model.Alignment = tpl.Alignment;
                });
                target.RefreshVisuals();
                IsFormatPainterActive = false;
                _copiedFormatTemplate = null;
            }
            ActiveBlock.IsActive = true;
        }
        SyncRibbonFromActive();
    }

    private void SyncRibbonFromActive()
    {
        _syncingRibbon = true;
        try
        {
            var m = ActiveBlock?.Model;
            if (m is null)
            {
                IsActiveTable = false;
                IsActiveImage = false;
                return;
            }

            SelectedStyle = m.Kind switch
            {
                WriterBlockKind.Title => "Title",
                WriterBlockKind.Subtitle => "Subtitle",
                WriterBlockKind.Heading1 => "Heading 1",
                WriterBlockKind.Heading2 => "Heading 2",
                WriterBlockKind.Heading3 => "Heading 3",
                WriterBlockKind.Quote => "Quote",
                WriterBlockKind.BulletItem => "Bullet List",
                WriterBlockKind.NumberedItem => "Numbered List",
                _ => "Paragraph"
            };
            SelectedFont = FontOptions.Contains(m.FontFamily) ? m.FontFamily : "Segoe UI";
            SelectedFontSize = FontSizeOptions.OrderBy(o => Math.Abs(o - m.FontSize)).First();
            IsBold = m.Bold;
            IsItalic = m.Italic;
            IsUnderline = m.Underline;
            IsStrikethrough = m.Strikethrough;
            IsAlignLeft = m.Alignment == WriterAlignment.Left;
            IsAlignCenter = m.Alignment == WriterAlignment.Center;
            IsAlignRight = m.Alignment == WriterAlignment.Right;
            IsAlignJustify = m.Alignment == WriterAlignment.Justify;
            ActiveColorHex = m.TextColorHex;
            IsActiveTable = m.Kind == WriterBlockKind.Table;
            if (IsActiveTable) SelectedTableBorderPreset = m.TableBorderPreset.ToString();
            IsActiveImage = m.Kind == WriterBlockKind.Image;
        }
        finally
        {
            _syncingRibbon = false;
        }
    }

    partial void OnSelectedStyleChanged(string value)
    {
        if (_syncingRibbon || ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var kind = value switch
        {
            "Title" => WriterBlockKind.Title,
            "Subtitle" => WriterBlockKind.Subtitle,
            "Heading 1" => WriterBlockKind.Heading1,
            "Heading 2" => WriterBlockKind.Heading2,
            "Heading 3" => WriterBlockKind.Heading3,
            "Quote" => WriterBlockKind.Quote,
            "Bullet List" => WriterBlockKind.BulletItem,
            "Numbered List" => WriterBlockKind.NumberedItem,
            _ => WriterBlockKind.Paragraph
        };
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Style: {value}", () => WriterBlock.ApplyKindDefaults(target.Model, kind));
        target.RefreshVisuals();
        RefreshListMarkers();
        SyncRibbonFromActive();
        RebuildOutline();
    }

    partial void OnSelectedFontChanged(string value)
    {
        if (_syncingRibbon || ActiveBlock is null || string.IsNullOrWhiteSpace(value)) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Font: {value}", () => target.Model.FontFamily = value);
        target.RefreshVisuals();
    }

    partial void OnSelectedFontSizeChanged(double value)
    {
        if (_syncingRibbon || ActiveBlock is null || value < 7) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Font Size: {value}", () => target.Model.FontSize = value);
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void ToggleBold()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var target = ActiveBlock;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (target.Text?.Length ?? 0))
        {
            var (s, l) = _pendingSelection;
            _session.ExecuteSnapshotCommand("Bold Selection", () => target.Model.ApplyInlineStyle(s, l, r => r with { Bold = !r.Bold }));
            target.RefreshVisuals();
            return;
        }
        _session.ExecuteSnapshotCommand("Toggle Bold", () =>
        {
            target.Model.Bold = !target.Model.Bold;
            if (target.Model.HasRichRuns)
                target.Model.Runs = target.Model.Runs.Select(r => r with { Bold = target.Model.Bold }).ToList();
        });
        IsBold = target.Model.Bold;
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void ToggleItalic()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var target = ActiveBlock;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (target.Text?.Length ?? 0))
        {
            var (s, l) = _pendingSelection;
            _session.ExecuteSnapshotCommand("Italic Selection", () => target.Model.ApplyInlineStyle(s, l, r => r with { Italic = !r.Italic }));
            target.RefreshVisuals();
            return;
        }
        _session.ExecuteSnapshotCommand("Toggle Italic", () =>
        {
            target.Model.Italic = !target.Model.Italic;
            if (target.Model.HasRichRuns)
                target.Model.Runs = target.Model.Runs.Select(r => r with { Italic = target.Model.Italic }).ToList();
        });
        IsItalic = target.Model.Italic;
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void ToggleUnderline()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var target = ActiveBlock;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (target.Text?.Length ?? 0))
        {
            var (s, l) = _pendingSelection;
            _session.ExecuteSnapshotCommand("Underline Selection", () => target.Model.ApplyInlineStyle(s, l, r => r with { Underline = !r.Underline }));
            target.RefreshVisuals();
            return;
        }
        _session.ExecuteSnapshotCommand("Toggle Underline", () =>
        {
            target.Model.Underline = !target.Model.Underline;
            if (target.Model.HasRichRuns)
                target.Model.Runs = target.Model.Runs.Select(r => r with { Underline = target.Model.Underline }).ToList();
        });
        IsUnderline = target.Model.Underline;
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void ToggleStrikethrough()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var target = ActiveBlock;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (target.Text?.Length ?? 0))
        {
            var (s, l) = _pendingSelection;
            _session.ExecuteSnapshotCommand("Strikethrough Selection", () => target.Model.ApplyInlineStyle(s, l, r => r with { Strikethrough = !r.Strikethrough }));
            target.RefreshVisuals();
            return;
        }
        _session.ExecuteSnapshotCommand("Toggle Strikethrough", () =>
        {
            target.Model.Strikethrough = !target.Model.Strikethrough;
            if (target.Model.HasRichRuns)
                target.Model.Runs = target.Model.Runs.Select(r => r with { Strikethrough = target.Model.Strikethrough }).ToList();
        });
        IsStrikethrough = target.Model.Strikethrough;
        target.RefreshVisuals();
    }

    [RelayCommand]
    public void SetAlignment(string align)
    {
        if (ActiveBlock is null || (!ActiveBlock.IsTextBlock && !ActiveBlock.IsImage)) return;
        var parsed = align switch
        {
            "Center" => WriterAlignment.Center,
            "Right" => WriterAlignment.Right,
            "Justify" => WriterAlignment.Justify,
            _ => WriterAlignment.Left
        };
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Align {parsed}", () => target.Model.Alignment = parsed);
        target.RefreshVisuals();
        SyncRibbonFromActive();
    }

    [RelayCommand]
    public void SetColor(string hex)
    {
        if (ActiveBlock is null || string.IsNullOrWhiteSpace(hex)) return;
        var target = ActiveBlock;
        if (target.IsTextBlock && _pendingSelection.Length > 0 && _pendingSelection.Length < (target.Text?.Length ?? 0))
        {
            var (s, l) = _pendingSelection;
            _session.ExecuteSnapshotCommand("Color Selection", () => target.Model.ApplyInlineStyle(s, l, r => r with { TextColorHex = hex }));
            ActiveColorHex = hex;
            target.RefreshVisuals();
            return;
        }
        _session.ExecuteSnapshotCommand("Set Text Color", () =>
        {
            target.Model.TextColorHex = hex;
            if (target.Model.HasRichRuns)
                target.Model.Runs = target.Model.Runs.Select(r => r with { TextColorHex = hex }).ToList();
        });
        ActiveColorHex = hex;
        target.RefreshVisuals();
    }

    [RelayCommand] public void InsertParagraph() => InsertBlockAfterActive(WriterBlockKind.Paragraph);
    [RelayCommand] public void InsertHeading() => InsertBlockAfterActive(WriterBlockKind.Heading2);
    [RelayCommand] public void InsertBullet() => InsertBlockAfterActive(WriterBlockKind.BulletItem);
    [RelayCommand] public void InsertNumbered() => InsertBlockAfterActive(WriterBlockKind.NumberedItem);
    [RelayCommand] public void InsertQuote() => InsertBlockAfterActive(WriterBlockKind.Quote);
    [RelayCommand] public void InsertTable() => InsertBlockAfterActive(WriterBlockKind.Table);
    [RelayCommand] public void InsertDivider() => InsertBlockAfterActive(WriterBlockKind.Divider);
    [RelayCommand] public void InsertPageBreak() => InsertBlockAfterActive(WriterBlockKind.PageBreak);

    public void InsertBlockAfterActive(WriterBlockKind kind, string initialText = "")
    {
        var idx = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) : Blocks.Count - 1;
        if (idx < 0) idx = Blocks.Count - 1;

        var model = WriterBlock.Create(kind, initialText);
        if (ActiveBlock is not null)
            model.FontFamily = ActiveBlock.Model.FontFamily;

        var insertAt = idx + 1;
        _session.ExecuteSnapshotCommand($"Insert {kind}", () => _session.Model.Blocks.Insert(insertAt, model));
        var vm = new WriterBlockViewModel(model, _session.Model.LineSpacing, OnDocumentMutated, () => IsTrackChangesEnabled);
        Blocks.Insert(insertAt, vm);
        RefreshListMarkers();
        SelectBlock(vm);
        RebuildOutline();
        UpdateTelemetry();
        FocusBlockRequested?.Invoke(this, vm);
    }

    public void SplitBlockAtCaret(WriterBlockViewModel block, int caretIndex)
    {
        var idx = Blocks.IndexOf(block);
        if (idx < 0 || !block.IsTextBlock) return;
        var (left, right) = block.Model.SplitAt(caretIndex);
        _session.ExecuteSnapshotCommand("Split Paragraph", () =>
        {
            _session.Model.Blocks[idx] = left;
            _session.Model.Blocks.Insert(idx + 1, right);
        });
        var leftVm = new WriterBlockViewModel(left, _session.Model.LineSpacing, OnDocumentMutated, () => IsTrackChangesEnabled);
        var rightVm = new WriterBlockViewModel(right, _session.Model.LineSpacing, OnDocumentMutated, () => IsTrackChangesEnabled);
        Blocks[idx].Dispose();
        Blocks[idx] = leftVm;
        Blocks.Insert(idx + 1, rightVm);
        RefreshListMarkers();
        SelectBlock(rightVm);
        RebuildOutline();
        UpdateTelemetry();
        FocusBlockRequested?.Invoke(this, rightVm);
    }

    public void MergeBlockWithPrevious(WriterBlockViewModel block)
    {
        var idx = Blocks.IndexOf(block);
        if (idx <= 0 || !block.IsTextBlock) return;
        var prev = Blocks[idx - 1];
        if (!prev.IsTextBlock)
        {
            if (string.IsNullOrEmpty(block.Text)) DeleteBlock();
            return;
        }
        var mergedText = (prev.Model.Text ?? string.Empty) + (block.Model.Text ?? string.Empty);
        _session.ExecuteSnapshotCommand("Merge Paragraph", () =>
        {
            if (prev.Model.HasRichRuns || block.Model.HasRichRuns)
            {
                var pRuns = prev.Model.HasRichRuns ? prev.Model.Runs : [new WriterInlineRun(prev.Model.Text ?? string.Empty, prev.Model.Bold, prev.Model.Italic, prev.Model.Underline, prev.Model.Strikethrough, prev.Model.TextColorHex)];
                var bRuns = block.Model.HasRichRuns ? block.Model.Runs : [new WriterInlineRun(block.Model.Text ?? string.Empty, block.Model.Bold, block.Model.Italic, block.Model.Underline, block.Model.Strikethrough, block.Model.TextColorHex)];
                prev.Model.Runs = WriterBlock.CoalesceRuns(pRuns.Concat(bRuns));
                prev.Model.Text = string.Concat(prev.Model.Runs.Select(r => r.Text));
            }
            else
            {
                prev.Model.Text = mergedText;
            }
            _session.Model.Blocks.RemoveAt(idx);
        });
        prev.RefreshVisuals();
        var removed = Blocks[idx];
        Blocks.RemoveAt(idx);
        removed.Dispose();
        RefreshListMarkers();
        SelectBlock(prev);
        RebuildOutline();
        UpdateTelemetry();
        FocusBlockRequested?.Invoke(this, prev);
    }

    [RelayCommand]
    public void AddTableRow()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable) return;
        var target = ActiveBlock;
        var cols = target.ColumnCount;
        _session.ExecuteSnapshotCommand("Add Table Row", () => target.Model.TableRows.Add(Enumerable.Repeat(string.Empty, cols).ToList()));
        target.RebuildTableCells();
        UpdateTelemetry();
    }

    [RelayCommand]
    public void DeleteTableRow()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable || ActiveBlock.Model.TableRows.Count <= 1) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Delete Table Row", () => target.Model.TableRows.RemoveAt(target.Model.TableRows.Count - 1));
        target.RebuildTableCells();
        UpdateTelemetry();
    }

    [RelayCommand]
    public void AddTableColumn()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Add Table Column", () =>
        {
            for (var r = 0; r < target.Model.TableRows.Count; r++)
                target.Model.TableRows[r].Add(r == 0 ? string.Create(CultureInfo.InvariantCulture, $"Column {target.ColumnCount + 1}") : string.Empty);
        });
        target.RebuildTableCells();
        UpdateTelemetry();
    }

    [RelayCommand]
    public void DeleteTableColumn()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable || ActiveBlock.ColumnCount <= 1) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Delete Table Column", () =>
        {
            foreach (var row in target.Model.TableRows)
                if (row.Count > 1) row.RemoveAt(row.Count - 1);
        });
        target.RebuildTableCells();
        UpdateTelemetry();
    }

    [RelayCommand]
    public void ToggleTableHeaderRow()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable) return;
        var target = ActiveBlock;
        _session.ExecuteSnapshotCommand("Toggle Table Header Row", () => target.Model.TableHasHeaderRow = !target.Model.TableHasHeaderRow);
        target.RebuildTableCells();
    }

    [RelayCommand]
    public void MoveBlockUp()
    {
        if (ActiveBlock is null) return;
        var idx = Blocks.IndexOf(ActiveBlock);
        if (idx <= 0) return;
        var vm = ActiveBlock;
        _session.ExecuteSnapshotCommand("Move Block Up", () =>
        {
            var model = _session.Model.Blocks[idx];
            _session.Model.Blocks.RemoveAt(idx);
            _session.Model.Blocks.Insert(idx - 1, model);
        });
        Blocks.Move(idx, idx - 1);
        RefreshListMarkers();
        RebuildOutline();
        FocusBlockRequested?.Invoke(this, vm);
    }

    [RelayCommand]
    public void MoveBlockDown()
    {
        if (ActiveBlock is null) return;
        var idx = Blocks.IndexOf(ActiveBlock);
        if (idx < 0 || idx >= Blocks.Count - 1) return;
        var vm = ActiveBlock;
        _session.ExecuteSnapshotCommand("Move Block Down", () =>
        {
            var model = _session.Model.Blocks[idx];
            _session.Model.Blocks.RemoveAt(idx);
            _session.Model.Blocks.Insert(idx + 1, model);
        });
        Blocks.Move(idx, idx + 1);
        RefreshListMarkers();
        RebuildOutline();
        FocusBlockRequested?.Invoke(this, vm);
    }

    [RelayCommand]
    public void DeleteBlock()
    {
        if (ActiveBlock is null || Blocks.Count <= 1) return;
        var idx = Blocks.IndexOf(ActiveBlock);
        if (idx < 0) return;
        var removed = Blocks[idx];
        _session.ExecuteSnapshotCommand("Delete Block", () => _session.Model.Blocks.RemoveAt(idx));
        Blocks.RemoveAt(idx);
        removed.Dispose();
        var next = Blocks[Math.Max(0, idx - 1)];
        SelectBlock(next);
        RefreshListMarkers();
        RebuildOutline();
        UpdateTelemetry();
        FocusBlockRequested?.Invoke(this, next);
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
        var isBook = IsAuthorStudioMode || _session.Book is not null ||
                     string.Equals(Path.GetExtension(_session.Title), ".fbook", StringComparison.OrdinalIgnoreCase);
        var defaultExt = isBook ? ".fbook" : ".docx";
        var suggested = Path.HasExtension(_session.Title) ? _session.Title : $"{_session.Title}{defaultExt}";
        var dest = await _fileDialogService.ShowSaveFileAsync(suggested, defaultExt);
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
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
    public async Task ExportMarkdownAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.md", ".md");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportMarkdownAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    private void RefreshListMarkers()
    {
        var num = 0;
        foreach (var b in Blocks)
        {
            if (b.Model.Kind == WriterBlockKind.NumberedItem)
            {
                num++;
                b.ListMarker = string.Create(CultureInfo.InvariantCulture, $"{num}.");
            }
            else
            {
                num = 0;
                b.ListMarker = b.Model.Kind == WriterBlockKind.BulletItem
                    ? (b.Model.IndentLevel switch { 1 => "◦", 2 => "▪", _ => "•" })
                    : string.Empty;
            }
        }
        RefreshBlockDisplayDecorations();
    }

    private void OnDocumentMutated()
    {
        if (!IsAuthorStudioMode)
            _documentEditedSinceAuthorSync = true;
        _session.MarkDirty();
        RebuildOutline();
        OnPropertyChanged(nameof(HasPendingRevisions));
        UpdateTelemetry();
    }

    [RelayCommand]
    public void EvaluateActiveTableFormulas()
    {
        if (ActiveBlock is not { Model.Kind: WriterBlockKind.Table } tbl) return;
        var count = 0;
        _session.ExecuteSnapshotCommand("Evaluate Table Formulas", () =>
        {
            count = WriterDocumentModel.EvaluateTableFormulas(tbl.Model);
        });
        RebuildBlocks();
        TelemetryText = count > 0
            ? $"Evaluated {count} table formula{(count == 1 ? "" : "s")}"
            : "No table formulas found (try =SUM(ABOVE) or =AVERAGE(ABOVE))";
    }

    [RelayCommand]
    public void ToggleTableStriping()
    {
        if (ActiveBlock is not { Model.Kind: WriterBlockKind.Table } tbl) return;
        _session.ExecuteSnapshotCommand("Toggle Table Striping", () =>
        {
            tbl.Model.TableStripedRows = !tbl.Model.TableStripedRows;
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void AddCitation()
    {
        if (string.IsNullOrWhiteSpace(CitationTitle)) return;
        var num = _session.Model.Citations.Count + 1;
        var author = string.IsNullOrWhiteSpace(CitationAuthor) ? "Anonymous" : CitationAuthor.Trim();
        var year = string.IsNullOrWhiteSpace(CitationYear) ? "2026" : CitationYear.Trim();
        var url = string.IsNullOrWhiteSpace(CitationUrl) ? null : CitationUrl.Trim();
        var cit = new WriterCitation(Guid.NewGuid().ToString("N")[..8], num, author, CitationTitle.Trim(), year, url);
        _session.ExecuteSnapshotCommand("Insert Citation", () =>
        {
            _session.Model.Citations.Add(cit);
            if (ActiveBlock is not null && ActiveBlock.Model.Kind is not (WriterBlockKind.Table or WriterBlockKind.Image or WriterBlockKind.Divider or WriterBlockKind.PageBreak))
            {
                ActiveBlock.Model.UpdateTextPreservingRuns($"{ActiveBlock.Model.Text} [{num}]", IsTrackChangesEnabled);
            }
        });
        CitationTitle = string.Empty;
        CitationUrl = string.Empty;
        RebuildBlocks();
    }

    [RelayCommand]
    public void InsertBibliography()
    {
        if (_session.Model.Citations.Count == 0) return;
        _session.ExecuteSnapshotCommand("Insert Bibliography", () =>
        {
            _session.Model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading2, "References"));
            foreach (var c in _session.Model.Citations.OrderBy(x => x.Number))
                _session.Model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, c.Formatted));
        });
        RebuildBlocks();
    }

    public void MoveOutlineSection(string blockId, bool moveUp)
    {
        _session.ExecuteSnapshotCommand(moveUp ? "Move Section Up" : "Move Section Down", () =>
        {
            _session.Model.MoveHeadingSection(blockId, moveUp);
        });
        RebuildBlocks();
        RebuildOutline();
    }

    private void UpdateTelemetry()
    {
        if (IsAuthorStudioMode && AuthorStudio is not null)
        {
            var words = AuthorStudio.Book.TotalManuscriptWords;
            var mins = Math.Max(1, (int)Math.Ceiling(words / 225.0));
            var pages = Math.Max(1, (int)Math.Ceiling(words / 275.0));
            var pgLbl = pages == 1 ? "1 page" : string.Create(CultureInfo.InvariantCulture, $"{pages} pages");
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{words:N0} words · ~{mins} min · {pgLbl}");
            return;
        }
        var stats = _session.Model.ComputeStats();
        var pageLabel = stats.EstimatedPages == 1 ? "1 page" : string.Create(CultureInfo.InvariantCulture, $"{stats.EstimatedPages} pages");
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{stats.Words} words · ~{stats.ReadingMinutes} min · {pageLabel}");
        var r = _session.Model.ComputeReadability();
        ReadabilitySummary = string.Create(CultureInfo.InvariantCulture, $"Flesch {r.FleschReadingEase:0.0} ({r.GradeLabel}) · {r.Sentences} sentences · {r.AvgWordsPerSentence:0.0} words/sent");
        RepeatedWordsText = r.RepeatedWords.Count > 0
            ? $"Repeated words: {string.Join(", ", r.RepeatedWords)}"
            : "No consecutive repeated words detected.";
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(HasPendingRevisions));
        });
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("writer.outline", "Writer: Toggle Document Outline Sidebar", "Writer", null, _ => { ToggleOutline(); return Task.CompletedTask; }),
        new("writer.pageBreak", "Writer: Insert Page Break", "Writer", "Ctrl+Enter", _ => { InsertPageBreak(); return Task.CompletedTask; }),
        new("writer.trackChanges", "Writer: Toggle Track Changes Mode", "Writer", null, _ => { ToggleTrackChanges(); return Task.CompletedTask; }),
        new("writer.acceptRevisions", "Writer: Accept All Tracked Revisions", "Writer", null, _ => { AcceptAllRevisions(); return Task.CompletedTask; }),
        new("writer.rejectRevisions", "Writer: Reject All Tracked Revisions", "Writer", null, _ => { RejectAllRevisions(); return Task.CompletedTask; }),
        new("writer.formatPainter", "Writer: Format Painter", "Writer", null, _ => { ToggleFormatPainter(); return Task.CompletedTask; }),
        new("writer.clearFormat", "Writer: Clear Formatting", "Writer", null, _ => { ClearFormatting(); return Task.CompletedTask; }),
        new("writer.heading", "Writer: Insert Heading", "Writer", null, _ => { InsertHeading(); return Task.CompletedTask; }),
        new("writer.toc", "Writer: Insert Table of Contents", "Writer", null, _ => { InsertToc(); return Task.CompletedTask; }),
        new("writer.comments", "Writer: Toggle Review Comments Sidebar", "Writer", null, _ => { ToggleComments(); return Task.CompletedTask; }),
        new("writer.mailMergeDocx", "Writer: Mail Merge from CSV/XLSX to DOCX...", "Writer", null, _ => RunMailMergeAsync("docx")),
        new("writer.mailMergePdf", "Writer: Mail Merge from CSV/XLSX to PDF...", "Writer", null, _ => RunMailMergeAsync("pdf")),
        new("writer.table", "Writer: Insert Table", "Writer", null, _ => { InsertTable(); return Task.CompletedTask; }),
        new("writer.divider", "Writer: Insert Divider", "Writer", null, _ => { InsertDivider(); return Task.CompletedTask; }),
        new("writer.quote", "Writer: Insert Quote", "Writer", null, _ => { InsertQuote(); return Task.CompletedTask; }),
        new("writer.callout", "Writer: Insert Callout Card", "Writer", null, _ => { InsertCallout("Note"); return Task.CompletedTask; }),
        new("writer.spell", "Writer: Offline Spell Check", "Writer", "F7", _ => { RunSpellCheck(); return Task.CompletedTask; }),
        new("writer.compareDocx", "Writer: Compare & Redline Two .docx Files...", "Writer", null, _ => CompareWithDocxAsync()),
        new("writer.smartTypo", "Writer: Apply Smart Typography (Quotes & Em-Dashes)", "Writer", null, _ => { ApplySmartTypography(); return Task.CompletedTask; }),
        new("writer.refreshRefs", "Writer: Refresh Captions & Cross-References (F9)", "Writer", "F9", _ => { RefreshCrossRefs(); return Task.CompletedTask; }),
        new("writer.insertIndex", "Writer: Generate Alphabetical Index", "Writer", null, _ => { InsertIndex(); return Task.CompletedTask; }),
        new("writer.authorStudio", "Writer: Toggle Author Studio (Book / Novel Mode)", "Writer", null, _ => { SetWriterMode(IsAuthorStudioMode ? "Document" : "Author"); return Task.CompletedTask; }),
        new("writer.exportPdf", "Export Word Document to PDF...", "Writer", null, _ => ExportPdfAsync()),
        new("writer.exportMd", "Export Word Document to Markdown (.md)...", "Writer", null, _ => ExportMarkdownAsync())
    ];

    public void Dispose()
    {
        _session.StateChanged -= OnSessionStateChanged;
        _session.BlocksReplaced -= OnSessionBlocksReplaced;
        AuthorStudio?.Dispose();
        foreach (var b in Blocks) b.Dispose();
        Blocks.Clear();
    }
}
