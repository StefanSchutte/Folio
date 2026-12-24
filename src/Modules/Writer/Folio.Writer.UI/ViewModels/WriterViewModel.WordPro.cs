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
    [ObservableProperty] private bool _isSpellPanelOpen;
    [ObservableProperty] private string _spellSummaryText = "Click Spell Check to scan document.";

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
            IsAuthorStudioMode = true;
        }
        else
        {
            AuthorStudio?.Book.SyncToWriterDocument(_session.Model);
            IsAuthorStudioMode = false;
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
            OnPropertyChanged(nameof(AuthorStudio));
        }
    }

    public ObservableCollection<WriterEndnote> Endnotes { get; } = [];
    public ObservableCollection<SpellIssue> SpellIssues { get; } = [];
    public bool HasEndnotes => Endnotes.Count > 0;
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

    private void SyncEndnotes()
    {
        Endnotes.Clear();
        foreach (var en in _session.Model.Endnotes.OrderBy(e => e.Number)) Endnotes.Add(en);
        OnPropertyChanged(nameof(HasEndnotes));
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
                b.Text = WriterWordTools.ApplySmartTypography(b.Text);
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
            block.Model.Text = WriterWordTools.ConvertCase(block.Model.Text, kind);
            block.Model.Runs.Clear();
        });
        RebuildBlocks();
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
        _session.ExecuteSnapshotCommand($"Insert Symbol {glyph}", () =>
        {
            block.Model.UpdateTextPreservingRuns(block.Model.Text + glyph, IsTrackChangesEnabled);
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void SortActiveTable()
    {
        if (ActiveBlock is not { Model.Kind: WriterBlockKind.Table } tbl) return;
        _session.ExecuteSnapshotCommand("Sort Table Rows A→Z", () =>
        {
            WriterWordTools.SortTableRows(tbl.Model, columnIndex: 0, descending: false);
        });
        RebuildBlocks();
    }

    [RelayCommand]
    public void MergeActiveTableCells()
    {
        if (ActiveBlock is not { Model.Kind: WriterBlockKind.Table } tbl || tbl.Model.TableRows.Count == 0) return;
        var targetRow = Math.Min(1, tbl.Model.TableRows.Count - 1);
        _session.ExecuteSnapshotCommand("Merge Table Cells", () =>
        {
            WriterWordTools.MergeAdjacentTableCells(tbl.Model, targetRow, 0);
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
                ActiveBlock.Model.UpdateTextPreservingRuns($"{ActiveBlock.Model.Text} ({num})", IsTrackChangesEnabled);
        });
        NewEndnoteText = string.Empty;
        SyncEndnotes();
        RebuildBlocks();
    }

    public void DeleteEndnote(string id)
    {
        var idx = _session.Model.Endnotes.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
        if (idx < 0) return;
        _session.ExecuteSnapshotCommand("Delete Endnote", () => _session.Model.Endnotes.RemoveAt(idx));
        SyncEndnotes();
    }

    [RelayCommand]
    public void MarkIndexEntry()
    {
        if (string.IsNullOrWhiteSpace(NewIndexTerm) || ActiveBlock is null) return;
        var term = NewIndexTerm.Trim();
        var blockId = ActiveBlock.Model.Id;
        _session.ExecuteSnapshotCommand($"Mark Index Entry: {term}", () =>
        {
            _session.Model.IndexEntries.Add(new WriterIndexEntry(Guid.NewGuid().ToString("N")[..8], term, blockId));
        });
        NewIndexTerm = string.Empty;
        TelemetryText = $"Marked '{term}' for Back-of-Book Index ({_session.Model.IndexEntries.Count} total)";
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
        var found = WriterSpellChecker.CheckDocument(_session.Model, maxIssues: 50);
        SpellIssues.Clear();
        foreach (var iss in found) SpellIssues.Add(iss);
        SpellSummaryText = found.Count == 0
            ? "No spelling issues detected."
            : string.Create(CultureInfo.InvariantCulture, $"{found.Count} potential spelling issue(s) found");
        IsSpellPanelOpen = true;
    }

    [RelayCommand] public void CloseSpellPanel() => IsSpellPanelOpen = false;

    public void ReplaceMisspelledWord(SpellIssue issue, string replacement)
    {
        var b = _session.Model.Blocks.FirstOrDefault(x => string.Equals(x.Id, issue.BlockId, StringComparison.Ordinal));
        if (b is null || issue.Index < 0 || issue.Index + issue.Word.Length > b.Text.Length) return;
        _session.ExecuteSnapshotCommand($"Fix Spelling '{issue.Word}' → '{replacement}'", () =>
        {
            b.Text = b.Text[..issue.Index] + replacement + b.Text[(issue.Index + issue.Word.Length)..];
            b.Runs.Clear();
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
