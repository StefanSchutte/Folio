using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;

namespace Folio.Writer.UI.ViewModels;

public sealed record SymbolChoice(string Glyph, string Label);

public sealed partial class WriterViewModel
{
    public static IReadOnlyList<string> ThemeOptions { get; } =
        WriterWordTools.BuiltInThemes.Select(t => t.Name).ToList();

    public static IReadOnlyList<string> PaperTintOptions { get; } =
        ["White", "Warm Cream", "Sepia", "Dark Paper"];

    public static IReadOnlyList<SymbolChoice> SymbolChoices { get; } =
        WriterWordTools.CommonSymbols.Select(s => new SymbolChoice(s.Glyph, s.Label)).ToList();

    [ObservableProperty] private string _selectedTheme = "Modern";
    [ObservableProperty] private bool _showRuler = true;
    [ObservableProperty] private bool _showFormattingMarks;
    [ObservableProperty] private bool _showLineNumbers;
    [ObservableProperty] private bool _showPageBorder;
    [ObservableProperty] private bool _differentFirstPageHeader;
    [ObservableProperty] private bool _smartTypographyEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PaperBackgroundBrush))]
    [NotifyPropertyChangedFor(nameof(PaperForegroundBrush))]
    private string _selectedPaperTint = "White";

    [ObservableProperty] private string _newEndnoteText = string.Empty;
    [ObservableProperty] private string _newIndexTerm = string.Empty;
    [ObservableProperty] private string _newIndexSubTerm = string.Empty;
    [ObservableProperty] private string _activeBookmarkInput = string.Empty;
    [ObservableProperty] private string _crossRefTargetInput = "Section 1";
    [ObservableProperty] private bool _isSpellPanelOpen;
    [ObservableProperty] private string _spellSummaryText = "Click Spell Check to scan document.";

    private readonly HashSet<string> _sessionIgnoredSpellWords = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDocumentMode))]
    private bool _isAuthorStudioMode;

    public bool IsDocumentMode => !IsAuthorStudioMode;
    public AuthorStudioViewModel? AuthorStudio { get; private set; }

    [RelayCommand]
    public void SetWriterMode(string? mode)
    {
        var wantAuthor = string.Equals(mode, "Author", StringComparison.OrdinalIgnoreCase);
        if (wantAuthor == IsAuthorStudioMode) return;
        if (wantAuthor)
        {
            EnsureAuthorStudio();
            if (_documentEditedSinceAuthorSync && AuthorStudio is not null)
            {
                AuthorStudio.Book.SyncFromWriterDocument(_session.Model);
                AuthorStudio.RefreshAll();
                _documentEditedSinceAuthorSync = false;
            }
            _session.IsInAuthorStudioMode = true;
            IsAuthorStudioMode = true;
            UpdateTelemetry();
        }
        else
        {
            AuthorStudio?.FlushPendingEditsToBook();
            AuthorStudio?.Book.SyncToWriterDocument(_session.Model);
            _session.IsInAuthorStudioMode = false;
            IsAuthorStudioMode = false;
            _documentEditedSinceAuthorSync = false;
            RebuildBlocks();
            RebuildOutline();
            UpdateTelemetry();
        }
    }

    private void EnsureAuthorStudio()
    {
        if (AuthorStudio is null)
        {
            AuthorStudio = new AuthorStudioViewModel(_session, _fileDialogService, _openFileInShell, OnDocumentMutated);
            _session.BeforePersistSync = () => AuthorStudio?.FlushPendingEditsToBook();
            OnPropertyChanged(nameof(AuthorStudio));
        }
    }

    public ObservableCollection<WriterEndnote> Endnotes { get; } = [];
    public ObservableCollection<WriterIndexEntry> IndexEntries { get; } = [];
    public ObservableCollection<SpellIssue> SpellIssues { get; } = [];
    public bool HasEndnotes => Endnotes.Count > 0;
    public bool HasIndexEntries => IndexEntries.Count > 0;
    public bool HasWatermark => !string.IsNullOrWhiteSpace(WatermarkText);
    public double PaperMarginPixels => Math.Round(_session.Model.PageSetup.MarginPoints * (96.0 / 72.0));

    public IBrush PaperBackgroundBrush => SelectedPaperTint switch
    {
        "Warm Cream" => new SolidColorBrush(Color.Parse("#FBF7EE")),
        "Sepia" => new SolidColorBrush(Color.Parse("#F4ECD8")),
        "Dark Paper" => new SolidColorBrush(Color.Parse("#181C24")),
        _ => new SolidColorBrush(Color.Parse("#FFFFFF"))
    };

    public IBrush PaperForegroundBrush => SelectedPaperTint == "Dark Paper"
        ? new SolidColorBrush(Color.Parse("#E2E8F0"))
        : new SolidColorBrush(Color.Parse("#111827"));

    public IBrush PaperBorderBrush => ShowPageBorder
        ? new SolidColorBrush(Color.Parse("#94A3B8"))
        : Brushes.Transparent;

    public Thickness PaperBorderThickness => ShowPageBorder ? new Thickness(1.5) : new Thickness(0);

    partial void OnShowPageBorderChanged(bool value)
    {
        _session.Model.ShowPageBorder = value;
        OnPropertyChanged(nameof(PaperBorderBrush));
        OnPropertyChanged(nameof(PaperBorderThickness));
        OnDocumentMutated();
    }

    partial void OnDifferentFirstPageHeaderChanged(bool value)
    {
        _session.Model.DifferentFirstPageHeader = value;
        OnDocumentMutated();
    }

    partial void OnShowLineNumbersChanged(bool value)
    {
        _session.Model.ShowLineNumbers = value;
        RefreshBlockDisplayDecorations();
        OnDocumentMutated();
    }

    partial void OnShowFormattingMarksChanged(bool value) => RefreshBlockDisplayDecorations();

    partial void OnSelectedPaperTintChanged(string value)
    {
        _session.Model.PaperTint = value switch
        {
            "Warm Cream" => WriterPaperTint.WarmCream,
            "Sepia" => WriterPaperTint.Sepia,
            "Dark Paper" => WriterPaperTint.DarkPaper,
            _ => WriterPaperTint.White
        };
        RefreshBlockDisplayDecorations();
        OnDocumentMutated();
    }

    partial void OnSelectedThemeChanged(string value)
    {
        if (_syncingRibbon || string.IsNullOrWhiteSpace(value)) return;
        _session.ExecuteSnapshotCommand($"Apply Theme: {value}", () =>
        {
            WriterWordTools.ApplyTheme(_session.Model, value);
        });
        _syncingRibbon = true;
        SelectedLineSpacing = _session.Model.LineSpacing;
        _syncingRibbon = false;
        RebuildBlocks();
    }

    partial void OnSmartTypographyEnabledChanged(bool value)
    {
        _session.Model.SmartTypographyEnabled = value;
        OnDocumentMutated();
    }

    private void SyncEndnotes()
    {
        Endnotes.Clear();
        foreach (var en in _session.Model.Endnotes.OrderBy(e => e.Number)) Endnotes.Add(en);
        OnPropertyChanged(nameof(HasEndnotes));
    }

    private void SyncIndexEntries()
    {
        IndexEntries.Clear();
        foreach (var ix in _session.Model.IndexEntries) IndexEntries.Add(ix);
        OnPropertyChanged(nameof(HasIndexEntries));
    }

    private void RefreshBlockDisplayDecorations()
    {
        var dark = SelectedPaperTint == "Dark Paper";
        var line = 1;
        foreach (var b in Blocks)
        {
            b.IsDarkPaper = dark;
            b.ShowFormattingMarks = ShowFormattingMarks;
            b.LineNumberLabel = ShowLineNumbers && b.IsTextBlock
                ? (line++).ToString(CultureInfo.InvariantCulture)
                : string.Empty;
        }
    }

    [RelayCommand] public void ToggleRuler() => ShowRuler = !ShowRuler;
    [RelayCommand] public void ToggleFormattingMarks() => ShowFormattingMarks = !ShowFormattingMarks;

    [RelayCommand]
    public void UpdateStyleGlobally()
    {
        if (ActiveBlock is null) return;
        var m = ActiveBlock.Model;
        var count = 0;
        _session.ExecuteSnapshotCommand($"Update All {m.Kind} Blocks", () =>
        {
            count = WriterWordTools.ModifyStyleGlobally(_session.Model, m.Kind, m.FontFamily, m.FontSize, m.TextColorHex, m.Bold, m.Italic);
        });
        RebuildBlocks();
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Updated {count} '{m.Kind}' block(s) globally");
    }

    [RelayCommand]
    public void ApplySmartTypography()
    {
        _session.ExecuteSnapshotCommand("Apply Smart Typography", () =>
        {
            foreach (var b in _session.Model.Blocks)
            {
                if (b.Kind is WriterBlockKind.Table or WriterBlockKind.Image or WriterBlockKind.Divider or WriterBlockKind.PageBreak) continue;
                b.TransformTextPreservingRuns(t => WriterWordTools.ApplySmartTypography(t));
            }
        });
        RebuildBlocks();
        TelemetryText = "Applied Smart Quotes, Em-Dashes & Typographic Symbols";
    }

    [RelayCommand]
    public void ConvertCase(string? mode)
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock || string.IsNullOrWhiteSpace(mode)) return;
        if (!Enum.TryParse<TextCaseKind>(mode, ignoreCase: true, out var kind)) return;
        var block = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Convert Case ({kind})", () =>
        {
            if (_pendingSelection.Length > 0 && _pendingSelection.Start + _pendingSelection.Length <= block.Model.Text.Length)
            {
                var sub = block.Model.Text.Substring(_pendingSelection.Start, _pendingSelection.Length);
                block.Model.ReplaceSpanPreservingRuns(_pendingSelection.Start, _pendingSelection.Length, WriterWordTools.ConvertCase(sub, kind));
            }
            else
            {
                block.Model.TransformTextPreservingRuns(t => WriterWordTools.ConvertCase(t, kind));
            }
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void SortParagraphs(string? direction)
    {
        var desc = string.Equals(direction, "Desc", StringComparison.OrdinalIgnoreCase);
        var count = 0;
        _session.ExecuteSnapshotCommand(desc ? "Sort Paragraphs Z→A" : "Sort Paragraphs A→Z", () =>
        {
            count = WriterWordTools.SortParagraphs(_session.Model, 0, _session.Model.Blocks.Count, desc);
        });
        RebuildBlocks();
        RebuildOutline();
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Sorted {count} paragraph(s)");
    }

    [RelayCommand]
    public void SetActiveBookmark()
    {
        if (ActiveBlock is null || string.IsNullOrWhiteSpace(ActiveBookmarkInput)) return;
        var name = ActiveBookmarkInput.Trim();
        var block = ActiveBlock;
        _session.ExecuteSnapshotCommand($"Set Bookmark '{name}'", () => block.Model.BookmarkName = name);
        CrossRefTargetInput = name;
        TelemetryText = $"Bookmarked block as '{name}' — reference via {{{{ref:{name}}}}}";
    }

    [RelayCommand]
    public void InsertCrossRefToken()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock || string.IsNullOrWhiteSpace(CrossRefTargetInput)) return;
        var token = $"{{{{ref:{CrossRefTargetInput.Trim()}}}}}";
        var block = ActiveBlock;
        var insertAt = Math.Clamp(_pendingSelection.Start, 0, block.Model.Text.Length);
        _session.ExecuteSnapshotCommand($"Insert Cross-Reference {token}", () =>
        {
            block.Model.ReplaceSpanPreservingRuns(insertAt, 0, token);
        });
        RebuildBlocks();
        TelemetryText = $"Inserted {token} — press F9 to resolve";
    }

    [RelayCommand]
    public void ToggleDropCap()
    {
        if (ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var block = ActiveBlock;
        _session.ExecuteSnapshotCommand("Toggle Drop Cap", () =>
        {
            block.Model.DropCap = !block.Model.DropCap;
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void InsertCallout(string? tone)
    {
        var chosenTone = string.IsNullOrWhiteSpace(tone) ? "Note" : tone;
        var block = WriterBlock.Create(WriterBlockKind.Callout, $"{chosenTone}: Highlight key takeaways, sidebars, or editorial notes here.");
        block.CalloutTone = chosenTone;
        InsertBlockModel(block, $"Insert {chosenTone} Callout");
    }

    [RelayCommand]
    public void InsertSymbol(string? glyph)
    {
        if (string.IsNullOrEmpty(glyph) || ActiveBlock is null || !ActiveBlock.IsTextBlock) return;
        var block = ActiveBlock;
        var insertAt = Math.Clamp(_pendingSelection.Start, 0, block.Model.Text.Length);
        _session.ExecuteSnapshotCommand($"Insert Symbol {glyph}", () =>
        {
            block.Model.ReplaceSpanPreservingRuns(insertAt, 0, glyph);
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void SortActiveTable(string? dir = null)
    {
        if (ActiveBlock is not { Model.Kind: WriterBlockKind.Table } tbl) return;
        var desc = string.Equals(dir, "Desc", StringComparison.OrdinalIgnoreCase);
        var col = Math.Clamp(_activeTableCol, 0, Math.Max(0, tbl.ColumnCount - 1));
        _session.ExecuteSnapshotCommand(desc ? $"Sort Table Col {col + 1} Z→A" : $"Sort Table Col {col + 1} A→Z", () =>
        {
            WriterWordTools.SortTableRows(tbl.Model, columnIndex: col, descending: desc);
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void MergeActiveTableCells()
    {
        if (ActiveBlock is not { Model.Kind: WriterBlockKind.Table } tbl || tbl.Model.TableRows.Count == 0) return;
        var targetRow = Math.Clamp(_activeTableRow, 0, tbl.Model.TableRows.Count - 1);
        var maxCol = Math.Max(0, tbl.Model.TableRows[targetRow].Count - 2);
        var targetCol = Math.Clamp(_activeTableCol, 0, maxCol);
        _session.ExecuteSnapshotCommand("Merge Adjacent Table Cells", () =>
        {
            WriterWordTools.MergeAdjacentTableCells(tbl.Model, targetRow, targetCol);
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void AddEndnote()
    {
        if (string.IsNullOrWhiteSpace(NewEndnoteText)) return;
        var num = _session.Model.Endnotes.Count + 1;
        var blockId = ActiveBlock?.Model.Id ?? string.Empty;
        var en = new WriterEndnote(Guid.NewGuid().ToString("N")[..8], num, blockId, NewEndnoteText.Trim());
        _session.ExecuteSnapshotCommand("Insert Endnote", () =>
        {
            _session.Model.Endnotes.Add(en);
            if (ActiveBlock is not null && ActiveBlock.IsTextBlock)
            {
                var pos = Math.Clamp(_pendingSelection.Start, 0, ActiveBlock.Model.Text.Length);
                ActiveBlock.Model.ReplaceSpanPreservingRuns(pos, 0, $" ({num})");
            }
        });
        NewEndnoteText = string.Empty;
        SyncEndnotes();
        RebuildBlocks();
    }

    public void DeleteEndnote(string id)
    {
        var idx = _session.Model.Endnotes.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (idx < 0) return;
        _session.ExecuteSnapshotCommand("Delete Endnote", () =>
        {
            _session.Model.Endnotes.RemoveAt(idx);
            for (var i = 0; i < _session.Model.Endnotes.Count; i++)
                _session.Model.Endnotes[i] = _session.Model.Endnotes[i] with { Number = i + 1 };
        });
        SyncEndnotes();
    }

    [RelayCommand]
    public void MarkIndexEntry()
    {
        if (string.IsNullOrWhiteSpace(NewIndexTerm) || ActiveBlock is null) return;
        var term = NewIndexTerm.Trim();
        var sub = string.IsNullOrWhiteSpace(NewIndexSubTerm) ? null : NewIndexSubTerm.Trim();
        var blockId = ActiveBlock.Model.Id;
        _session.ExecuteSnapshotCommand($"Mark Index Entry: {term}", () =>
        {
            _session.Model.IndexEntries.Add(new WriterIndexEntry(Guid.NewGuid().ToString("N")[..8], term, blockId, sub));
        });
        NewIndexTerm = string.Empty;
        NewIndexSubTerm = string.Empty;
        SyncIndexEntries();
        TelemetryText = $"Marked '{term}' for Back-of-Book Index ({_session.Model.IndexEntries.Count} total)";
    }

    public void DeleteIndexEntry(string id)
    {
        var idx = _session.Model.IndexEntries.FindIndex(x => string.Equals(x.Id, id, StringComparison.Ordinal));
        if (idx < 0) return;
        _session.ExecuteSnapshotCommand("Delete Index Entry", () => _session.Model.IndexEntries.RemoveAt(idx));
        SyncIndexEntries();
    }

    [RelayCommand]
    public void InsertIndex()
    {
        _session.ExecuteSnapshotCommand("Insert Alphabetical Index", () =>
        {
            var idxBlocks = WriterWordTools.BuildAlphabeticalIndex(_session.Model);
            _session.Model.Blocks.AddRange(idxBlocks);
        });
        RebuildBlocks();
        RebuildOutline();
    }

    [RelayCommand]
    public void InsertListOfFigures()
    {
        _session.ExecuteSnapshotCommand("Insert List of Figures & Tables", () =>
        {
            var listBlocks = WriterWordTools.BuildListOfFiguresAndTables(_session.Model);
            _session.Model.Blocks.AddRange(listBlocks);
        });
        RebuildBlocks();
        RebuildOutline();
    }

    [RelayCommand]
    public void RefreshCrossRefs()
    {
        var count = 0;
        _session.ExecuteSnapshotCommand("Update Captions & Cross-References", () =>
        {
            count = WriterWordTools.RefreshCrossReferencesAndCaptions(_session.Model);
        });
        RebuildBlocks();
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Refreshed captions & resolved {count} cross-reference(s)");
    }

    [RelayCommand]
    public void InsertCoverPage(string? templateName)
    {
        var tpl = string.IsNullOrWhiteSpace(templateName) ? "Executive" : templateName;
        _session.ExecuteSnapshotCommand($"Insert {tpl} Cover Page", () =>
        {
            WriterWordTools.InsertCoverPage(_session.Model, tpl);
        });
        DifferentFirstPageHeader = _session.Model.DifferentFirstPageHeader;
        RebuildBlocks();
        RebuildOutline();
    }

    [RelayCommand]
    public async Task CompareWithDocxAsync()
    {
        var otherPath = await _fileDialogService.ShowOpenFileAsync([".docx"]);
        if (string.IsNullOrWhiteSpace(otherPath) || !File.Exists(otherPath)) return;
        try
        {
            var revised = await Task.Run(() => DocxSerializer.Load(otherPath));
            var compared = WriterWordTools.CompareDocumentsAsTrackChanges(_session.Model, revised, Path.GetFileNameWithoutExtension(otherPath));
            _session.ExecuteSnapshotCommand("Compare & Redline DOCX", () =>
            {
                _session.Model.Blocks.Clear();
                _session.Model.Blocks.AddRange(compared.Blocks);
                _session.Model.TrackChangesEnabled = true;
            });
            IsTrackChangesEnabled = true;
            RebuildBlocks();
            RebuildOutline();
            OnPropertyChanged(nameof(HasPendingRevisions));
            TelemetryText = $"Redlined against {Path.GetFileName(otherPath)} — use Accept/Reject to finalize";
        }
        catch (Exception ex)
        {
            TelemetryText = $"Compare failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void RunSpellCheck()
    {
        var found = WriterSpellChecker.CheckDocument(_session.Model, maxIssues: 60, _sessionIgnoredSpellWords);
        SpellIssues.Clear();
        foreach (var iss in found) SpellIssues.Add(iss);
        SpellSummaryText = found.Count == 0
            ? "No spelling issues detected."
            : string.Create(CultureInfo.InvariantCulture, $"{found.Count} potential spelling issue(s) found");
        IsSpellPanelOpen = true;
    }

    [RelayCommand] public void CloseSpellPanel() => IsSpellPanelOpen = false;

    public void JumpToSpellIssue(SpellIssue issue)
    {
        var target = Blocks.FirstOrDefault(b => string.Equals(b.Model.Id, issue.BlockId, StringComparison.Ordinal));
        if (target is null) return;
        SelectBlock(target);
        if (issue.TableRow is null)
            SelectRangeRequested?.Invoke(this, (target, issue.Index, issue.Word.Length));
        else
            FocusBlockRequested?.Invoke(this, target);
    }

    public void IgnoreSpellWord(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        _sessionIgnoredSpellWords.Add(word.Trim());
        RunSpellCheck();
    }

    public void ReplaceMisspelledWord(SpellIssue issue, string replacement)
    {
        var b = _session.Model.Blocks.FirstOrDefault(x => string.Equals(x.Id, issue.BlockId, StringComparison.Ordinal));
        if (b is null) return;
        if (issue.TableRow is { } r && issue.TableCol is { } c && b.Kind == WriterBlockKind.Table)
        {
            if (r < b.TableRows.Count && c < b.TableRows[r].Count)
            {
                var cell = b.TableRows[r][c];
                if (issue.Index >= 0 && issue.Index + issue.Word.Length <= cell.Length)
                {
                    _session.ExecuteSnapshotCommand($"Fix Spelling '{issue.Word}' → '{replacement}'", () =>
                    {
                        b.TableRows[r][c] = cell[..issue.Index] + replacement + cell[(issue.Index + issue.Word.Length)..];
                    });
                    RebuildBlocks();
                    RunSpellCheck();
                }
            }
            return;
        }
        if (issue.Index < 0 || issue.Index + issue.Word.Length > b.Text.Length) return;
        _session.ExecuteSnapshotCommand($"Fix Spelling '{issue.Word}' → '{replacement}'", () =>
        {
            b.ReplaceSpanPreservingRuns(issue.Index, issue.Word.Length, replacement);
        });
        RebuildBlocks();
        RunSpellCheck();
    }

    public void AddToCustomDictionary(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        _session.Model.CustomDictionary.Add(word.Trim());
        RunSpellCheck();
    }

    private void InsertBlockModel(WriterBlock block, string description)
    {
        var insertIdx = ActiveBlock is not null ? Blocks.IndexOf(ActiveBlock) + 1 : Blocks.Count;
        insertIdx = Math.Clamp(insertIdx, 0, _session.Model.Blocks.Count);
        _session.ExecuteSnapshotCommand(description, () => _session.Model.Blocks.Insert(insertIdx, block));
        RebuildBlocks();
        if (insertIdx < Blocks.Count)
        {
            SelectBlock(Blocks[insertIdx]);
            FocusBlockRequested?.Invoke(this, Blocks[insertIdx]);
        }
    }
}
