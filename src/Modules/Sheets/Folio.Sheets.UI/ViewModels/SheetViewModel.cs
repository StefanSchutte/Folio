using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Sheets.UI.ViewModels;

public sealed record SheetTabItem(int Index, string Name, bool IsActive);

public sealed partial class SheetViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly SheetDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private CellRange _selection = new(new CellAddress(0, 0), new CellAddress(0, 0));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedAddressLabel))]
    private CellAddress _selectedCell = new(0, 0);

    [ObservableProperty]
    private CellAddress _selectionEnd = new(0, 0);

    [ObservableProperty]
    private string _formulaText = string.Empty;

    [ObservableProperty]
    private int _gridVersion;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private string _selectionStatsText = string.Empty;

    public SheetViewModel(
        SheetDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;

        _session.CellsChanged += OnSessionChanged;
        _session.StateChanged += OnSessionChanged;

        if (_session.Model.GetRaw(new CellAddress(7, 1)).StartsWith('='))
        {
            _selectedCell = new CellAddress(7, 1);
            _selectionEnd = _selectedCell;
            _selection = new CellRange(_selectedCell, _selectedCell);
        }

        RefreshSheetTabs();
        SyncFormulaBar();
        UpdateTelemetry();
    }

    public ObservableCollection<SheetTabItem> SheetTabs { get; } = [];
    public SheetModel Model => _session.Model;
    public string SelectedAddressLabel => _selection.Start == _selection.End
        ? SelectedCell.ToA1()
        : $"{SelectedCell.ToA1()}:{SelectionEnd.ToA1()}";
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public bool IsDirty => _session.IsDirty;
    public bool CanDeleteSheet => _session.Sheets.Count > 1;
    public bool IsBold => Model.GetStyle(SelectedCell).Bold;
    public bool IsItalic => Model.GetStyle(SelectedCell).Italic;
    public bool HasSelectionStats => !string.IsNullOrEmpty(SelectionStatsText);

    public void SelectCell(CellAddress address)
    {
        SelectedCell = address;
        SelectionEnd = address;
        _selection = new CellRange(address, address);
        SyncFormulaBar();
        NotifyStyleProps();
        UpdateSelectionStats();
    }

    public void UpdateSelection(CellRange range)
    {
        _selection = range;
        SelectionEnd = range.End;
        OnPropertyChanged(nameof(SelectedAddressLabel));
        UpdateSelectionStats();
    }

    public void CommitCellEdit(CellAddress address, string rawInput)
    {
        _session.SetCell(address, rawInput);
        if (address == SelectedCell)
            FormulaText = _session.Model.GetRaw(address);
    }

    [RelayCommand] public void CommitFormulaBar() => CommitCellEdit(SelectedCell, FormulaText);
    [RelayCommand] public void CancelFormulaBar() => SyncFormulaBar();
    [RelayCommand] public void Undo() => _session.Undo();
    [RelayCommand] public void Redo() => _session.Redo();

    [RelayCommand]
    public void ToggleBold()
    {
        var next = !Model.GetStyle(SelectedCell).Bold;
        _session.UpdateStyle(_selection.Expand(), s => s with { Bold = next });
    }

    [RelayCommand]
    public void ToggleItalic()
    {
        var next = !Model.GetStyle(SelectedCell).Italic;
        _session.UpdateStyle(_selection.Expand(), s => s with { Italic = next });
    }

    [RelayCommand]
    public void SetAlignment(string align)
    {
        _session.UpdateStyle(_selection.Expand(), s => s with { Alignment = align });
    }

    [RelayCommand]
    public void SetNumberFormat(string fmt)
    {
        var current = Model.GetStyle(SelectedCell).NumberFormat;
        var next = string.Equals(current, fmt, StringComparison.Ordinal) || fmt == "general" ? null : fmt;
        _session.UpdateStyle(_selection.Expand(), s => s with { NumberFormat = next });
    }

    [RelayCommand] public void SortAsc() => _session.SortColumn(SelectedCell.Column, ascending: true);
    [RelayCommand] public void SortDesc() => _session.SortColumn(SelectedCell.Column, ascending: false);

    [RelayCommand]
    public void AutoSum()
    {
        var col = SelectedCell.Column;
        var endRow = SelectedCell.Row - 1;
        if (endRow < 0) return;
        var startRow = endRow;
        while (startRow > 0 && Model.GetValue(new CellAddress(startRow - 1, col)).IsNumber)
            startRow--;
        if (!Model.GetValue(new CellAddress(endRow, col)).IsNumber) return;
        var colLetter = CellAddress.ColumnToLetters(col);
        CommitCellEdit(SelectedCell, $"=SUM({colLetter}{startRow + 1}:{colLetter}{endRow + 1})");
    }

    [RelayCommand] public void AddSheet() => _session.AddSheet();
    [RelayCommand] public void DeleteActiveSheet() => _session.DeleteActiveSheet();

    public void SelectSheetTab(int index)
    {
        _session.SetActiveSheet(index);
        OnPropertyChanged(nameof(Model));
        SelectCell(new CellAddress(0, 0));
    }

    [RelayCommand]
    public void LoadSampleBudget()
    {
        _session.LoadSampleBudget();
        SelectCell(new CellAddress(7, 1));
    }

    public string BuildCopyTsv()
    {
        var r0 = Math.Min(_selection.Start.Row, _selection.End.Row);
        var r1 = Math.Max(_selection.Start.Row, _selection.End.Row);
        var c0 = Math.Min(_selection.Start.Column, _selection.End.Column);
        var c1 = Math.Max(_selection.Start.Column, _selection.End.Column);
        var sb = new StringBuilder();
        for (var r = r0; r <= r1; r++)
        {
            if (r > r0) sb.AppendLine();
            for (var c = c0; c <= c1; c++)
            {
                if (c > c0) sb.Append('\t');
                sb.Append(Model.GetValue(new CellAddress(r, c)).FormatDisplay());
            }
        }
        return sb.ToString();
    }

    public void PasteTsv(string tsv)
    {
        if (string.IsNullOrEmpty(tsv)) return;
        var lines = tsv.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        for (var dr = 0; dr < lines.Length; dr++)
        {
            var cols = lines[dr].Split('\t');
            for (var dc = 0; dc < cols.Length; dc++)
            {
                var r = SelectedCell.Row + dr;
                var c = SelectedCell.Column + dc;
                if (r < 500 && c < 26)
                    _session.SetCell(new CellAddress(r, c), cols[dc]);
            }
        }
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
        var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".fsheet");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
    }

    [RelayCommand]
    public async Task ExportXlsxAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.xlsx", ".xlsx");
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

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(Model));
            GridVersion++;
            SyncFormulaBar();
            RefreshSheetTabs();
            NotifyStyleProps();
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanDeleteSheet));
            UpdateTelemetry();
            UpdateSelectionStats();
        });
    }

    private void RefreshSheetTabs()
    {
        SheetTabs.Clear();
        for (var i = 0; i < _session.Sheets.Count; i++)
            SheetTabs.Add(new SheetTabItem(i, _session.Sheets[i].Name, i == _session.ActiveSheetIndex));
    }

    private void NotifyStyleProps()
    {
        OnPropertyChanged(nameof(IsBold));
        OnPropertyChanged(nameof(IsItalic));
    }

    private void SyncFormulaBar() => FormulaText = _session.Model.GetRaw(SelectedCell);

    private void UpdateSelectionStats()
    {
        if (_selection.Start == _selection.End)
        {
            SelectionStatsText = string.Empty;
            OnPropertyChanged(nameof(HasSelectionStats));
            return;
        }

        var nums = new List<double>();
        var count = 0;
        foreach (var addr in _selection.Expand())
        {
            var v = Model.GetValue(addr);
            if (v.Kind != CellValueKind.Empty) count++;
            if (v.IsNumber) nums.Add(v.Number);
        }

        SelectionStatsText = nums.Count > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Sum: {nums.Sum():#,##0.##}  ·  Avg: {nums.Average():#,##0.##}  ·  Min: {nums.Min():#,##0.##}  ·  Max: {nums.Max():#,##0.##}  ·  Count: {count}")
            : string.Create(CultureInfo.InvariantCulture, $"Count: {count}");
        OnPropertyChanged(nameof(HasSelectionStats));
    }

    private void UpdateTelemetry()
    {
        var ms = _session.Model.LastRecalcMilliseconds;
        var msText = ms < 0.01 ? "<0.01" : ms.ToString("0.00", CultureInfo.InvariantCulture);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{_session.Model.PopulatedCellCount} cells · {msText} ms");
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("sheets.sample", "Load Sample Q1 Budget", "Sheets", null, _ => { LoadSampleBudget(); return Task.CompletedTask; }),
        new("sheets.autosum", "Insert Auto-Sum (Σ)", "Sheets", null, _ => { AutoSum(); return Task.CompletedTask; }),
        new("sheets.sortAsc", "Sort Column Ascending", "Sheets", null, _ => { SortAsc(); return Task.CompletedTask; }),
        new("sheets.sortDesc", "Sort Column Descending", "Sheets", null, _ => { SortDesc(); return Task.CompletedTask; }),
        new("sheets.exportXlsx", "Export Workbook to Excel (.xlsx)...", "Sheets", null, _ => ExportXlsxAsync()),
        new("sheets.exportPdf", "Export Sheet to PDF...", "Sheets", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.CellsChanged -= OnSessionChanged;
        _session.StateChanged -= OnSessionChanged;
    }
}
