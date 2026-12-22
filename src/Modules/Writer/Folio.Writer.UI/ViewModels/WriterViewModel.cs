using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.UI.Abstractions;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;

namespace Folio.Writer.UI.ViewModels;

public sealed partial class WriterViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly WriterDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private bool _syncingRibbon;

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

    [ObservableProperty]
    private double _selectedLineSpacing = 1.45;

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
    private bool _isCommentsOpen;

    [ObservableProperty]
    private string _newCommentText = string.Empty;

    private (int Start, int Length) _pendingSelection;

    [ObservableProperty]
    private string _headerText = string.Empty;

    [ObservableProperty]
    private string _footerText = string.Empty;

    [ObservableProperty]
    private bool _showPageNumbers = true;

    [ObservableProperty]
    private bool _isFindOpen;

    [ObservableProperty]
    private string _findQuery = string.Empty;

    [ObservableProperty]
    private string _replaceQuery = string.Empty;

    [ObservableProperty]
    private string _findStatus = string.Empty;

    private int _findBlockIndex = -1;

    [ObservableProperty]
    private WriterBlockViewModel? _activeBlock;

    [ObservableProperty]
    private string _selectedStyle = "Paragraph";

    [ObservableProperty]
    private string _selectedFont = "Segoe UI";

    [ObservableProperty]
    private double _selectedFontSize = 11.5;

    [ObservableProperty]
    private bool _isBold;

    [ObservableProperty]
    private bool _isItalic;

    [ObservableProperty]
    private bool _isUnderline;

    [ObservableProperty]
    private bool _isStrikethrough;

    [ObservableProperty]
    private bool _isAlignLeft = true;

    [ObservableProperty]
    private bool _isAlignCenter;

    [ObservableProperty]
    private bool _isAlignRight;

    [ObservableProperty]
    private string _activeColorHex = "#111827";

    [ObservableProperty]
    private bool _isActiveTable;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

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

        RebuildBlocks();
        SyncComments();
        if (Blocks.Count > 0)
            SelectBlock(Blocks[0]);
        UpdateTelemetry();
    }

    public ObservableCollection<WriterBlockViewModel> Blocks { get; } = [];
    public ObservableCollection<WriterComment> Comments { get; } = [];
    public bool HasComments => Comments.Count > 0;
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
    public event EventHandler? FocusFindRequested;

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
            _session.Model.PageSetup = new WriterPageSetup(paper, IsLandscape, margins);
        });
        OnPropertyChanged(nameof(PaperCanvasWidth));
        OnPropertyChanged(nameof(PaperCanvasPadding));
    }

    private void SyncComments()
    {
        Comments.Clear();
        foreach (var c in _session.Model.Comments) Comments.Add(c);
        OnPropertyChanged(nameof(HasComments));
    }

    [RelayCommand]
    public void ToggleComments() => IsCommentsOpen = !IsCommentsOpen;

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
        _session.Model.Comments.Add(comment);
        NewCommentText = string.Empty;
        SyncComments();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void ToggleResolveComment(string commentId)
    {
        var idx = _session.Model.Comments.FindIndex(c => c.Id == commentId);
        if (idx < 0) return;
        _session.Model.Comments[idx] = _session.Model.Comments[idx] with { Resolved = !_session.Model.Comments[idx].Resolved };
        SyncComments();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void DeleteComment(string commentId)
    {
        if (_session.Model.Comments.RemoveAll(c => c.Id == commentId) > 0)
        {
            SyncComments();
            OnDocumentMutated();
        }
    }

    [RelayCommand]
    public void JumpToCommentBlock(string blockId)
    {
        var target = Blocks.FirstOrDefault(b => b.Model.Id == blockId);
        if (target is not null)
        {
            SelectBlock(target);
            FocusBlockRequested?.Invoke(this, target);
        }
    }

    [RelayCommand]
    public void InsertMergeField()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        ActiveBlock.Text = (ActiveBlock.Text ?? string.Empty) + "{{Name}}";
    }

    [RelayCommand]
    public async Task RunMailMergeAsync(string format)
    {
        var dataFile = await _fileDialogService.ShowOpenFileAsync([".csv", ".xlsx"]);
        if (string.IsNullOrWhiteSpace(dataFile) || !File.Exists(dataFile)) return;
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
        _session.ExecuteSnapshotCommand("Highlight Text", () =>
        {
            ActiveBlock.Model.ApplyInlineStyle(start, len, r => r with { HighlightHex = hl });
        });
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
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
        _session.ExecuteSnapshotCommand("Insert Image", () =>
        {
            _session.Model.Blocks.Insert(insertAt, model);
        });
        var vm = new WriterBlockViewModel(model, _session.Model.LineSpacing, OnDocumentMutated);
        Blocks.Insert(insertAt, vm);
        SelectBlock(vm);
        UpdateTelemetry();
    }

    [RelayCommand]
    public void OpenFind()
    {
        IsFindOpen = true;
        FocusFindRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CloseFind() { IsFindOpen = false; FindStatus = string.Empty; }

    [RelayCommand]
    public void FindNext()
    {
        if (string.IsNullOrEmpty(FindQuery) || Blocks.Count == 0) { FindStatus = string.Empty; return; }
        for (var step = 1; step <= Blocks.Count; step++)
        {
            var i = (_findBlockIndex + step) % Blocks.Count;
            var block = Blocks[i];
            var matched = (block.IsTextBlock && block.Text.Contains(FindQuery, StringComparison.OrdinalIgnoreCase)) ||
                          (block.IsTable && block.Model.TableRows.Any(r => r.Any(c => c.Contains(FindQuery, StringComparison.OrdinalIgnoreCase))));
            if (matched)
            {
                _findBlockIndex = i;
                SelectBlock(block);
                FocusBlockRequested?.Invoke(this, block);
                FindStatus = block.IsTable
                    ? string.Create(CultureInfo.InvariantCulture, $"Table #{i + 1}")
                    : string.Create(CultureInfo.InvariantCulture, $"Block {i + 1}");
                return;
            }
        }
        FindStatus = "0";
    }

    [RelayCommand]
    public void ReplaceAll()
    {
        if (string.IsNullOrEmpty(FindQuery)) return;
        var count = 0;
        var replacement = ReplaceQuery ?? string.Empty;
        _session.ExecuteSnapshotCommand("Replace All", () =>
        {
            foreach (var b in Blocks)
            {
                if (b.IsTextBlock && b.Text.Contains(FindQuery, StringComparison.OrdinalIgnoreCase))
                {
                    b.SetTextSilently(b.Text.Replace(FindQuery, replacement, StringComparison.OrdinalIgnoreCase));
                    count++;
                }
                else if (b.IsTable)
                {
                    var tableChanged = false;
                    for (var r = 0; r < b.Model.TableRows.Count; r++)
                    {
                        for (var c = 0; c < b.Model.TableRows[r].Count; c++)
                        {
                            if (b.Model.TableRows[r][c].Contains(FindQuery, StringComparison.OrdinalIgnoreCase))
                            {
                                b.Model.TableRows[r][c] = b.Model.TableRows[r][c].Replace(FindQuery, replacement, StringComparison.OrdinalIgnoreCase);
                                tableChanged = true;
                                count++;
                            }
                        }
                    }
                    if (tableChanged) b.RebuildTableCells();
                }
            }
        });
        UpdateTelemetry();
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"{count} matches");
    }

    private void OnSessionBlocksReplaced(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _syncingRibbon = true;
            SelectedLineSpacing = _session.Model.LineSpacing;
            _syncingRibbon = false;
            RebuildBlocks();
            if (Blocks.Count > 0) SelectBlock(Blocks[0]);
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
            Blocks.Add(new WriterBlockViewModel(block, _session.Model.LineSpacing, OnDocumentMutated));

        RefreshListMarkers();
    }

    public void SelectBlock(WriterBlockViewModel? block)
    {
        if (ReferenceEquals(ActiveBlock, block)) return;
        if (ActiveBlock is not null) ActiveBlock.IsActive = false;
        ActiveBlock = block;
        if (ActiveBlock is not null) ActiveBlock.IsActive = true;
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
            ActiveColorHex = m.TextColorHex;
            IsActiveTable = m.Kind == WriterBlockKind.Table;
        }
        finally
        {
            _syncingRibbon = false;
        }
    }

    partial void OnSelectedStyleChanged(string value)
    {
        if (_syncingRibbon || ActiveBlock is null || ActiveBlock.IsTable || ActiveBlock.IsDivider || ActiveBlock.IsImage) return;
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
        WriterBlock.ApplyKindDefaults(ActiveBlock.Model, kind);
        ActiveBlock.RefreshVisuals();
        RefreshListMarkers();
        SyncRibbonFromActive();
        OnDocumentMutated();
    }

    partial void OnSelectedFontChanged(string value)
    {
        if (_syncingRibbon || ActiveBlock is null || string.IsNullOrWhiteSpace(value)) return;
        ActiveBlock.Model.FontFamily = value;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    partial void OnSelectedFontSizeChanged(double value)
    {
        if (_syncingRibbon || ActiveBlock is null || value < 7) return;
        ActiveBlock.Model.FontSize = value;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void ToggleBold()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (ActiveBlock.Text?.Length ?? 0))
        {
            ActiveBlock.Model.ApplyInlineStyle(_pendingSelection.Start, _pendingSelection.Length, r => r with { Bold = !r.Bold });
            ActiveBlock.RefreshVisuals();
            OnDocumentMutated();
            return;
        }
        ActiveBlock.Model.Bold = !ActiveBlock.Model.Bold;
        IsBold = ActiveBlock.Model.Bold;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void ToggleItalic()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (ActiveBlock.Text?.Length ?? 0))
        {
            ActiveBlock.Model.ApplyInlineStyle(_pendingSelection.Start, _pendingSelection.Length, r => r with { Italic = !r.Italic });
            ActiveBlock.RefreshVisuals();
            OnDocumentMutated();
            return;
        }
        ActiveBlock.Model.Italic = !ActiveBlock.Model.Italic;
        IsItalic = ActiveBlock.Model.Italic;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void ToggleUnderline()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (ActiveBlock.Text?.Length ?? 0))
        {
            ActiveBlock.Model.ApplyInlineStyle(_pendingSelection.Start, _pendingSelection.Length, r => r with { Underline = !r.Underline });
            ActiveBlock.RefreshVisuals();
            OnDocumentMutated();
            return;
        }
        ActiveBlock.Model.Underline = !ActiveBlock.Model.Underline;
        IsUnderline = ActiveBlock.Model.Underline;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void ToggleStrikethrough()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        if (_pendingSelection.Length > 0 && _pendingSelection.Length < (ActiveBlock.Text?.Length ?? 0))
        {
            ActiveBlock.Model.ApplyInlineStyle(_pendingSelection.Start, _pendingSelection.Length, r => r with { Strikethrough = !r.Strikethrough });
            ActiveBlock.RefreshVisuals();
            OnDocumentMutated();
            return;
        }
        ActiveBlock.Model.Strikethrough = !ActiveBlock.Model.Strikethrough;
        IsStrikethrough = ActiveBlock.Model.Strikethrough;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void SetAlignment(string align)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var parsed = align switch
        {
            "Center" => WriterAlignment.Center,
            "Right" => WriterAlignment.Right,
            _ => WriterAlignment.Left
        };
        ActiveBlock.Model.Alignment = parsed;
        ActiveBlock.RefreshVisuals();
        SyncRibbonFromActive();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void SetColor(string hex)
    {
        if (ActiveBlock is null || string.IsNullOrWhiteSpace(hex)) return;
        if (ActiveBlock.IsTextBlock && _pendingSelection.Length > 0 && _pendingSelection.Length < (ActiveBlock.Text?.Length ?? 0))
        {
            ActiveBlock.Model.ApplyInlineStyle(_pendingSelection.Start, _pendingSelection.Length, r => r with { TextColorHex = hex });
            ActiveColorHex = hex;
            ActiveBlock.RefreshVisuals();
            OnDocumentMutated();
            return;
        }
        ActiveBlock.Model.TextColorHex = hex;
        ActiveColorHex = hex;
        ActiveBlock.RefreshVisuals();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void InsertParagraph() => InsertBlockAfterActive(WriterBlockKind.Paragraph);

    [RelayCommand]
    public void InsertHeading() => InsertBlockAfterActive(WriterBlockKind.Heading2);

    [RelayCommand]
    public void InsertBullet() => InsertBlockAfterActive(WriterBlockKind.BulletItem);

    [RelayCommand]
    public void InsertNumbered() => InsertBlockAfterActive(WriterBlockKind.NumberedItem);

    [RelayCommand]
    public void InsertQuote() => InsertBlockAfterActive(WriterBlockKind.Quote);

    [RelayCommand]
    public void InsertTable() => InsertBlockAfterActive(WriterBlockKind.Table);

    [RelayCommand]
    public void InsertDivider() => InsertBlockAfterActive(WriterBlockKind.Divider);

    public void InsertBlockAfterActive(WriterBlockKind kind, string initialText = "")
    {
        var idx = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) : Blocks.Count - 1;
        if (idx < 0) idx = Blocks.Count - 1;

        var model = WriterBlock.Create(kind, initialText);
        if (ActiveBlock is not null)
            model.FontFamily = ActiveBlock.Model.FontFamily;

        var insertAt = idx + 1;
        _session.ExecuteSnapshotCommand($"Insert {kind}", () => _session.Model.Blocks.Insert(insertAt, model));
        var vm = new WriterBlockViewModel(model, _session.Model.LineSpacing, OnDocumentMutated);
        Blocks.Insert(insertAt, vm);
        RefreshListMarkers();
        SelectBlock(vm);
        UpdateTelemetry();
        FocusBlockRequested?.Invoke(this, vm);
    }

    [RelayCommand]
    public void AddTableRow()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable) return;
        var cols = ActiveBlock.ColumnCount;
        ActiveBlock.Model.TableRows.Add(Enumerable.Repeat(string.Empty, cols).ToList());
        ActiveBlock.RebuildTableCells();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void AddTableColumn()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTable) return;
        for (var r = 0; r < ActiveBlock.Model.TableRows.Count; r++)
            ActiveBlock.Model.TableRows[r].Add(r == 0 ? string.Create(CultureInfo.InvariantCulture, $"Column {ActiveBlock.ColumnCount + 1}") : string.Empty);
        ActiveBlock.RebuildTableCells();
        OnDocumentMutated();
    }

    [RelayCommand]
    public void MoveBlockUp()
    {
        if (ActiveBlock is null) return;
        var idx = Blocks.IndexOf(ActiveBlock);
        if (idx <= 0) return;
        var vm = ActiveBlock;
        var model = _session.Model.Blocks[idx];
        _session.Model.Blocks.RemoveAt(idx);
        _session.Model.Blocks.Insert(idx - 1, model);
        Blocks.Move(idx, idx - 1);
        RefreshListMarkers();
        OnDocumentMutated();
        FocusBlockRequested?.Invoke(this, vm);
    }

    [RelayCommand]
    public void MoveBlockDown()
    {
        if (ActiveBlock is null) return;
        var idx = Blocks.IndexOf(ActiveBlock);
        if (idx < 0 || idx >= Blocks.Count - 1) return;
        var vm = ActiveBlock;
        var model = _session.Model.Blocks[idx];
        _session.Model.Blocks.RemoveAt(idx);
        _session.Model.Blocks.Insert(idx + 1, model);
        Blocks.Move(idx, idx + 1);
        RefreshListMarkers();
        OnDocumentMutated();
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
        var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".docx");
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
                b.ListMarker = b.Model.Kind == WriterBlockKind.BulletItem ? "•" : string.Empty;
            }
        }
    }

    private void OnDocumentMutated()
    {
        _session.MarkDirty();
        UpdateTelemetry();
    }

    private void UpdateTelemetry()
    {
        var stats = _session.Model.ComputeStats();
        var pageLabel = stats.EstimatedPages == 1 ? "1 page" : string.Create(CultureInfo.InvariantCulture, $"{stats.EstimatedPages} pages");
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{stats.Words} words · ~{stats.ReadingMinutes} min · {pageLabel}");
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        });
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("writer.heading", "Writer: Insert Heading", "Writer", null, _ => { InsertHeading(); return Task.CompletedTask; }),
        new("writer.toc", "Writer: Insert Table of Contents", "Writer", null, _ => { InsertToc(); return Task.CompletedTask; }),
        new("writer.comments", "Writer: Toggle Review Comments Sidebar", "Writer", null, _ => { ToggleComments(); return Task.CompletedTask; }),
        new("writer.mailMergeDocx", "Writer: Mail Merge from CSV/XLSX to DOCX...", "Writer", null, _ => RunMailMergeAsync("docx")),
        new("writer.mailMergePdf", "Writer: Mail Merge from CSV/XLSX to PDF...", "Writer", null, _ => RunMailMergeAsync("pdf")),
        new("writer.table", "Writer: Insert Table", "Writer", null, _ => { InsertTable(); return Task.CompletedTask; }),
        new("writer.divider", "Writer: Insert Divider", "Writer", null, _ => { InsertDivider(); return Task.CompletedTask; }),
        new("writer.quote", "Writer: Insert Quote", "Writer", null, _ => { InsertQuote(); return Task.CompletedTask; }),
        new("writer.exportPdf", "Export Word Document to PDF...", "Writer", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.StateChanged -= OnSessionStateChanged;
        _session.BlocksReplaced -= OnSessionBlocksReplaced;
        foreach (var b in Blocks) b.Dispose();
        Blocks.Clear();
    }
}
