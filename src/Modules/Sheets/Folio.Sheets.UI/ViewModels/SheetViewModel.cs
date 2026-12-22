using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Formula;
using Folio.Sheets.Core.Models;
using Folio.Sheets.Core.Services;
using Folio.Sheets.UI.Controls;
using Folio.UI.Abstractions;

namespace Folio.Sheets.UI.ViewModels;

public sealed record SheetTabItem(int Index, string Name, bool IsActive);

public sealed partial class SheetFilterOptionItem : ObservableObject
{
    [ObservableProperty]
    private bool _isChecked = true;

    public SheetFilterOptionItem(string value, bool isChecked = true)
    {
        Value = value;
        _isChecked = isChecked;
    }

    public string Value { get; }
}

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

    [ObservableProperty]
    private bool _isChartVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarChart))]
    [NotifyPropertyChangedFor(nameof(IsLineChart))]
    [NotifyPropertyChangedFor(nameof(IsPieChart))]
    private SheetChartKind _chartKind = SheetChartKind.Bar;

    [ObservableProperty]
    private SheetChartData? _chartData;

    [ObservableProperty]
    private bool _isFindOpen;

    [ObservableProperty]
    private string _findQuery = string.Empty;

    [ObservableProperty]
    private string _findStatus = string.Empty;

    [ObservableProperty]
    private int _freezeColumns;

    [ObservableProperty]
    private IReadOnlySet<int>? _hiddenRows;

    [ObservableProperty]
    private bool _isFilterActive;

    [ObservableProperty]
    private string _filterColumnLabel = "Column A";

    [ObservableProperty]
    private string _formulaHintText = string.Empty;

    [ObservableProperty]
    private string _validationListInput = "Under, Over, On Track, Review";

    private readonly Dictionary<int, HashSet<string>> _columnFilters = [];

    private List<CellAddress> _findMatches = [];
    private int _findIndex = -1;

    private static readonly Color[] SeriesColors =
    [
        Color.Parse("#4F8CFF"), Color.Parse("#34D399"), Color.Parse("#F59E0B"),
        Color.Parse("#A78BFA"), Color.Parse("#F87171"), Color.Parse("#2DD4BF")
    ];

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
    public ObservableCollection<FormulaCatalogEntry> FormulaSuggestions { get; } = [];
    public ObservableCollection<SheetFilterOptionItem> FilterOptions { get; } = [];
    public ObservableCollection<string> ActiveValidationOptions { get; } = [];
    public bool ShowFormulaSuggestions => FormulaSuggestions.Count > 0;
    public bool HasFormulaHint => !string.IsNullOrEmpty(FormulaHintText);
    public bool HasActiveValidation => ActiveValidationOptions.Count > 0;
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
    public bool IsBarChart => ChartKind == SheetChartKind.Bar;
    public bool IsLineChart => ChartKind == SheetChartKind.Line;
    public bool IsPieChart => ChartKind == SheetChartKind.Pie;

    public event EventHandler? FocusFindRequested;

    public void SelectCell(CellAddress address)
    {
        SelectedCell = address;
        SelectionEnd = address;
        _selection = new CellRange(address, address);
        SyncFormulaBar();
        NotifyStyleProps();
        UpdateSelectionStats();
        SyncValidationOptions();
    }

    private void SyncValidationOptions()
    {
        ActiveValidationOptions.Clear();
        var opts = Model.GetValidationOptions(SelectedCell);
        if (opts is not null)
        {
            foreach (var o in opts) ActiveValidationOptions.Add(o);
        }
        OnPropertyChanged(nameof(HasActiveValidation));
    }

    partial void OnFormulaTextChanged(string value)
    {
        FormulaSuggestions.Clear();
        FormulaHintText = string.Empty;
        if (!string.IsNullOrEmpty(value) && value.StartsWith('='))
        {
            // Find trailing identifier being typed
            var i = value.Length - 1;
            while (i >= 1 && char.IsLetter(value[i])) i--;
            var token = value[(i + 1)..];
            if (token.Length >= 1 && i >= 0 && (value[i] is '=' or '(' or ',' or '+' or '-' or '*' or '/' or ' '))
            {
                foreach (var entry in FormulaCatalog.MatchPrefix(token))
                    FormulaSuggestions.Add(entry);
            }
            else
            {
                // Check if cursor is inside an open function call like =VLOOKUP(
                var openParen = value.LastIndexOf('(');
                if (openParen > 1)
                {
                    var j = openParen - 1;
                    while (j >= 1 && char.IsLetter(value[j])) j--;
                    var fnName = value[(j + 1)..openParen];
                    if (FormulaCatalog.FindExact(fnName) is { } found)
                        FormulaHintText = $"{found.Signature}  —  {found.Summary}";
                }
            }
        }
        OnPropertyChanged(nameof(ShowFormulaSuggestions));
        OnPropertyChanged(nameof(HasFormulaHint));
    }

    [RelayCommand]
    public void AcceptFormulaSuggestion(string funcName)
    {
        if (string.IsNullOrWhiteSpace(funcName)) return;
        var val = FormulaText ?? "=";
        var i = val.Length - 1;
        while (i >= 1 && char.IsLetter(val[i])) i--;
        FormulaText = val[..(i + 1)] + funcName + "(";
    }

    [RelayCommand]
    public void SetBorder(string style)
    {
        var border = style == "clear" ? null : style;
        _session.UpdateStyle(_selection.Expand(), s => s with { BorderStyle = border });
    }

    [RelayCommand]
    public void ToggleMergeCells()
    {
        if (Model.TryGetMergedRange(SelectedCell, out var existing))
            _session.UnmergeRange(existing);
        else if (_selection.Start != _selection.End)
            _session.MergeRange(_selection);
        GridVersion++;
    }

    [RelayCommand]
    public void ToggleFreezePanes()
    {
        if (FreezeColumns > 0)
        {
            FreezeColumns = 0;
        }
        else
        {
            FreezeColumns = Math.Max(1, SelectedCell.Column);
        }
        GridVersion++;
    }

    [RelayCommand]
    public void PrepareColumnFilter()
    {
        var col = SelectedCell.Column;
        var hdr = Model.GetFormattedValue(new CellAddress(0, col));
        FilterColumnLabel = string.IsNullOrWhiteSpace(hdr) ? $"Column {CellAddress.ColumnToLetters(col)}" : hdr;
        var (maxRow, _) = Model.GetUsedBounds();
        var seen = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var r = 1; r <= maxRow; r++)
        {
            var txt = Model.GetFormattedValue(new CellAddress(r, col)).Trim();
            if (!string.IsNullOrEmpty(txt)) seen.Add(txt);
        }
        _columnFilters.TryGetValue(col, out var allowed);
        FilterOptions.Clear();
        foreach (var v in seen)
            FilterOptions.Add(new SheetFilterOptionItem(v, allowed is null || allowed.Contains(v)));
    }

    [RelayCommand]
    public void ApplyColumnFilter()
    {
        var col = SelectedCell.Column;
        var chosen = FilterOptions.Where(o => o.IsChecked).Select(o => o.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (chosen.Count == FilterOptions.Count)
            _columnFilters.Remove(col);
        else
            _columnFilters[col] = chosen;
        RecomputeHiddenRows();
    }

    [RelayCommand]
    public void ClearAllFilters()
    {
        _columnFilters.Clear();
        RecomputeHiddenRows();
    }

    private void RecomputeHiddenRows()
    {
        if (_columnFilters.Count == 0)
        {
            HiddenRows = null;
            IsFilterActive = false;
            GridVersion++;
            return;
        }
        var hidden = new HashSet<int>();
        var (maxRow, _) = Model.GetUsedBounds();
        for (var r = 1; r <= maxRow; r++)
        {
            foreach (var (col, allowed) in _columnFilters)
            {
                var txt = Model.GetFormattedValue(new CellAddress(r, col)).Trim();
                if (!string.IsNullOrEmpty(txt) && !allowed.Contains(txt))
                {
                    hidden.Add(r);
                    break;
                }
            }
        }
        HiddenRows = hidden;
        IsFilterActive = true;
        GridVersion++;
    }

    [RelayCommand]
    public void ApplyValidationList()
    {
        var items = (ValidationListInput ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _session.SetDataValidation(_selection, items);
        SyncValidationOptions();
    }

    [RelayCommand]
    public void ClearValidationList()
    {
        _session.SetDataValidation(_selection, []);
        SyncValidationOptions();
    }

    [RelayCommand]
    public void ApplyValidatedValue(string value)
    {
        CommitCellEdit(SelectedCell, value);
    }

    [RelayCommand]
    public void CreatePivotSummary(string aggName)
    {
        var agg = Enum.TryParse<PivotAggregation>(aggName, ignoreCase: true, out var parsed)
            ? parsed
            : PivotAggregation.Sum;
        var groupCol = 0;
        var valueCol = SelectedCell.Column > 0 ? SelectedCell.Column : 1;
        var pivot = PivotSummaryEngine.BuildPivot(Model, groupCol, valueCol, agg);
        _session.AddSheetModel(pivot);
        OnPropertyChanged(nameof(Model));
        SelectCell(new CellAddress(0, 0));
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

    [RelayCommand] public void InsertRow() => _session.InsertRow(SelectedCell.Row);
    [RelayCommand] public void DeleteRow() => _session.DeleteRow(SelectedCell.Row);
    [RelayCommand] public void InsertColumn() => _session.InsertColumn(SelectedCell.Column);
    [RelayCommand] public void DeleteColumn() => _session.DeleteColumn(SelectedCell.Column);

    [RelayCommand]
    public void SetTextColor(string? hex)
    {
        var next = string.IsNullOrWhiteSpace(hex) || hex == "clear" ? null : hex;
        _session.UpdateStyle(_selection.Expand(), s => s with { TextColorHex = next });
    }

    [RelayCommand]
    public void SetFillColor(string? hex)
    {
        var next = string.IsNullOrWhiteSpace(hex) || hex == "clear" ? null : hex;
        _session.UpdateStyle(_selection.Expand(), s => s with { FillColorHex = next });
    }

    [RelayCommand]
    public void ToggleChart()
    {
        IsChartVisible = !IsChartVisible;
        if (IsChartVisible) RebuildChartData();
    }

    [RelayCommand]
    public void SetChartKind(string kind)
    {
        if (Enum.TryParse<SheetChartKind>(kind, true, out var parsed))
            ChartKind = parsed;
    }

    [RelayCommand]
    public void OpenFind()
    {
        IsFindOpen = true;
        FocusFindRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CloseFind()
    {
        IsFindOpen = false;
        _findMatches.Clear();
        _findIndex = -1;
        FindStatus = string.Empty;
    }

    partial void OnFindQueryChanged(string value)
    {
        _findMatches.Clear();
        _findIndex = -1;
        if (string.IsNullOrWhiteSpace(value)) { FindStatus = string.Empty; return; }
        foreach (var (addr, _) in Model.GetAllRawCells().OrderBy(kv => kv.Key.Row).ThenBy(kv => kv.Key.Column))
        {
            var disp = Model.GetValue(addr).FormatDisplay();
            if (disp.Contains(value, StringComparison.OrdinalIgnoreCase))
                _findMatches.Add(addr);
        }
        if (_findMatches.Count == 0) { FindStatus = "0 matches"; return; }
        _findIndex = 0;
        SelectCell(_findMatches[0]);
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"1 / {_findMatches.Count}");
    }

    [RelayCommand]
    public void FindNext()
    {
        if (_findMatches.Count == 0) return;
        _findIndex = (_findIndex + 1) % _findMatches.Count;
        SelectCell(_findMatches[_findIndex]);
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"{_findIndex + 1} / {_findMatches.Count}");
    }

    private void RebuildChartData()
    {
        if (!IsChartVisible) return;
        var r0 = Math.Min(_selection.Start.Row, _selection.End.Row);
        var r1 = Math.Max(_selection.Start.Row, _selection.End.Row);
        var c0 = Math.Min(_selection.Start.Column, _selection.End.Column);
        var c1 = Math.Max(_selection.Start.Column, _selection.End.Column);

        // If only a single cell is selected, auto-detect contiguous header + data table at top-left
        if (r0 == r1 && c0 == c1)
        {
            var (maxR, maxC) = Model.GetUsedBounds();
            r0 = 0; c0 = 0;
            c1 = Math.Min(maxC, 2);
            r1 = 0;
            for (var r = 1; r <= Math.Min(maxR, 12); r++)
            {
                if (Model.GetValue(new CellAddress(r, 0)).Kind == CellValueKind.Empty) break;
                r1 = r;
            }
        }

        if (r1 <= r0 && c1 <= c0) { ChartData = null; return; }

        var firstRowIsHeader = false;
        for (var c = c0 + (c1 > c0 ? 1 : 0); c <= c1; c++)
        {
            if (Model.GetValue(new CellAddress(r0, c)).Kind == CellValueKind.Text) { firstRowIsHeader = true; break; }
        }
        var dataStartRow = firstRowIsHeader && r1 > r0 ? r0 + 1 : r0;
        var hasLabelCol = c1 > c0 && Model.GetValue(new CellAddress(dataStartRow, c0)).Kind == CellValueKind.Text;
        var seriesStartCol = hasLabelCol ? c0 + 1 : c0;

        var labels = new List<string>();
        for (var r = dataStartRow; r <= r1; r++)
            labels.Add(hasLabelCol ? Model.GetValue(new CellAddress(r, c0)).FormatDisplay() : string.Create(CultureInfo.InvariantCulture, $"R{r + 1}"));

        var series = new List<SheetChartSeries>();
        var colorIdx = 0;
        for (var c = seriesStartCol; c <= c1; c++)
        {
            var vals = new List<double>();
            var hasNumeric = false;
            for (var r = dataStartRow; r <= r1; r++)
            {
                var v = Model.GetValue(new CellAddress(r, c));
                if (v.IsNumber) { vals.Add(v.Number); hasNumeric = true; }
                else vals.Add(0);
            }
            if (!hasNumeric) continue;
            var name = firstRowIsHeader ? Model.GetValue(new CellAddress(r0, c)).FormatDisplay() : CellAddress.ColumnToLetters(c);
            series.Add(new SheetChartSeries(string.IsNullOrWhiteSpace(name) ? $"S{c + 1}" : name, vals, SeriesColors[colorIdx++ % SeriesColors.Length]));
        }

        ChartData = series.Count > 0 ? new SheetChartData("Chart", labels, series) : null;
    }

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

    [ObservableProperty]
    private bool _freezeTopRow = true;

    [RelayCommand]
    public void ToggleFreezeTopRow() => FreezeTopRow = !FreezeTopRow;

    [RelayCommand]
    public void ApplyConditionalRule(string preset)
    {
        var range = _selection.Start == _selection.End
            ? new CellRange(new CellAddress(1, SelectedCell.Column), new CellAddress(Math.Max(1, Model.GetUsedBounds().MaxRow), SelectedCell.Column))
            : _selection;
        switch (preset)
        {
            case "lt0":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.LessThan, 0, "#EF4444", "#F87171"));
                break;
            case "gt1000":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.GreaterThan, 1000, "#10B981", "#34D399"));
                break;
            case "heatmap":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.ColorScale, 0, "#10B981"));
                break;
            case "clear":
                _session.ClearConditionalFormats();
                break;
        }
        GridVersion++;
    }

    [RelayCommand] public void AddSheet() => _session.AddSheet();
    [RelayCommand] public void DeleteActiveSheet() => _session.DeleteActiveSheet();

    public void SelectSheetTab(int index)
    {
        _session.SetActiveSheet(index);
        _session.Model.RecalculateAll();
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
            if (IsChartVisible) RebuildChartData();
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
        if (IsChartVisible) RebuildChartData();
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
        new("sheets.merge", "Sheets: Merge / Unmerge Selected Cells", "Sheets", null, _ => { ToggleMergeCells(); return Task.CompletedTask; }),
        new("sheets.pivot", "Sheets: Generate Pivot Summary Sheet", "Sheets", null, _ => { CreatePivotSummary("Sum"); return Task.CompletedTask; }),
        new("sheets.clearFilter", "Sheets: Clear All AutoFilters", "Sheets", null, _ => { ClearAllFilters(); return Task.CompletedTask; }),
        new("sheets.exportXlsx", "Export Workbook to Excel (.xlsx)...", "Sheets", null, _ => ExportXlsxAsync()),
        new("sheets.exportPdf", "Export Sheet to PDF...", "Sheets", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.CellsChanged -= OnSessionChanged;
        _session.StateChanged -= OnSessionChanged;
    }
}
