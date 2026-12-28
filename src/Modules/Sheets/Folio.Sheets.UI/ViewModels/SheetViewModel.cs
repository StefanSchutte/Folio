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

public sealed record SheetTabItem(int Index, string Name, bool IsActive, string? TabColorHex = null)
{
    public bool HasTabColor => !string.IsNullOrWhiteSpace(TabColorHex);
    public IBrush TabAccentBrush => !string.IsNullOrWhiteSpace(TabColorHex) && Color.TryParse(TabColorHex, out var c)
        ? new SolidColorBrush(c)
        : Brushes.Transparent;
}

public sealed partial class EmbeddedChartOverlayViewModel : ObservableObject
{
    public EmbeddedChartOverlayViewModel(EmbeddedSheetChart model, SheetChartData? data)
    {
        Model = model;
        _x = model.X;
        _y = model.Y;
        _width = model.Width;
        _height = model.Height;
        _data = data;
    }

    public EmbeddedSheetChart Model { get; }
    public string Id => Model.Id;
    public string Title => Model.Title;
    public SheetChartKind ChartKind => (SheetChartKind)(int)Model.Kind;

    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;
    [ObservableProperty] private SheetChartData? _data;

    public void CommitGeometry()
    {
        Model.X = X;
        Model.Y = Y;
        Model.Width = Width;
        Model.Height = Height;
    }
}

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

    [ObservableProperty] private CellAddress _selectionEnd = new(0, 0);
    [ObservableProperty] private string _formulaText = string.Empty;
    [ObservableProperty] private int _gridVersion;
    [ObservableProperty] private string _telemetryText = string.Empty;
    [ObservableProperty] private string _selectionStatsText = string.Empty;
    [ObservableProperty] private bool _isChartVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBarChart))]
    [NotifyPropertyChangedFor(nameof(IsStackedChart))]
    [NotifyPropertyChangedFor(nameof(IsLineChart))]
    [NotifyPropertyChangedFor(nameof(IsAreaChart))]
    [NotifyPropertyChangedFor(nameof(IsScatterChart))]
    [NotifyPropertyChangedFor(nameof(IsPieChart))]
    private SheetChartKind _chartKind = SheetChartKind.Bar;

    [ObservableProperty] private SheetChartData? _chartData;
    [ObservableProperty] private bool _isFindOpen;
    [ObservableProperty] private string _findQuery = string.Empty;
    [ObservableProperty] private string _replaceQuery = string.Empty;
    [ObservableProperty] private string _findStatus = string.Empty;
    [ObservableProperty] private int _freezeColumns;
    [ObservableProperty] private IReadOnlySet<int>? _hiddenRows;
    [ObservableProperty] private bool _isFilterActive;
    [ObservableProperty] private string _filterColumnLabel = "Column A";
    [ObservableProperty] private string _formulaHintText = string.Empty;
    [ObservableProperty] private string _validationListInput = "Under, Over, On Track, Review";
    [ObservableProperty] private string _renameSheetInput = string.Empty;
    [ObservableProperty] private string _textToColsDelimiter = ",";
    [ObservableProperty] private string _customRuleThreshold = "0";
    [ObservableProperty] private string _customRuleText = "Over";
    [ObservableProperty] private int _pivotGroupColumn;
    [ObservableProperty] private int _pivotValueColumn = 1;
    [ObservableProperty] private int _secondarySortColumn = 1;
    [ObservableProperty] private string _goalSeekTarget = "1000";
    [ObservableProperty] private string _goalSeekChangingCell = "B2";
    [ObservableProperty] private string _newRangeName = "TaxRate";
    [ObservableProperty] private string _activeCellNote = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAuditTrace))]
    private string _auditTraceText = string.Empty;

    private readonly Dictionary<int, Dictionary<int, HashSet<string>>> _sheetColumnFilters = [];
    private CellRange? _lastCopiedRange;
    private Dictionary<(int dRow, int dCol), (string Raw, string Formatted)>? _internalClipboard;
    private List<CellAddress> _findMatches = [];
    private int _findIndex = -1;

    private Dictionary<int, HashSet<string>> CurrentSheetFilters
    {
        get
        {
            var idx = _session.ActiveSheetIndex;
            if (!_sheetColumnFilters.TryGetValue(idx, out var map))
                _sheetColumnFilters[idx] = map = [];
            return map;
        }
    }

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

        _renameSheetInput = _session.Model.Name;
        RefreshSheetTabs();
        RebuildEmbeddedCharts();
        SyncFormulaBar();
        UpdateTelemetry();
    }

    public ObservableCollection<SheetTabItem> SheetTabs { get; } = [];
    public ObservableCollection<EmbeddedChartOverlayViewModel> EmbeddedCharts { get; } = [];
    public ObservableCollection<FormulaCatalogEntry> FormulaSuggestions { get; } = [];
    public ObservableCollection<SheetFilterOptionItem> FilterOptions { get; } = [];
    public ObservableCollection<string> ActiveValidationOptions { get; } = [];
    public bool ShowFormulaSuggestions => FormulaSuggestions.Count > 0;
    public bool HasFormulaHint => !string.IsNullOrEmpty(FormulaHintText);
    public bool HasActiveValidation => ActiveValidationOptions.Count > 0;
    public bool HasAuditTrace => !string.IsNullOrEmpty(AuditTraceText);
    public static IReadOnlyList<int> ColumnIndexOptions { get; } = [0, 1, 2, 3, 4, 5, 6, 7];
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
    public bool IsUnderline => Model.GetStyle(SelectedCell).Underline;
    public bool IsWrapText => Model.GetStyle(SelectedCell).WrapText;
    public bool HasSelectionStats => !string.IsNullOrEmpty(SelectionStatsText);
    public bool IsBarChart => ChartKind == SheetChartKind.Bar;
    public bool IsStackedChart => ChartKind == SheetChartKind.StackedBar;
    public bool IsLineChart => ChartKind == SheetChartKind.Line;
    public bool IsAreaChart => ChartKind == SheetChartKind.Area;
    public bool IsScatterChart => ChartKind == SheetChartKind.Scatter;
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
        ActiveCellNote = Model.GetNote(SelectedCell);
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

    public void UpdateFormulaHintsFromLiveInput(string? value)
    {
        FormulaSuggestions.Clear();
        FormulaHintText = string.Empty;
        if (!string.IsNullOrEmpty(value) && value.StartsWith('='))
        {
            var i = value.Length - 1;
            while (i >= 1 && (char.IsLetter(value[i]) || value[i] == '.')) i--;
            var token = value[(i + 1)..];
            if (token.Length >= 1 && i >= 0 && (value[i] is '=' or '(' or ',' or '+' or '-' or '*' or '/' or ' '))
            {
                foreach (var entry in FormulaCatalog.MatchPrefix(token))
                    FormulaSuggestions.Add(entry);
            }
            else
            {
                var openParen = value.LastIndexOf('(');
                if (openParen > 1)
                {
                    var j = openParen - 1;
                    while (j >= 1 && (char.IsLetter(value[j]) || value[j] == '.')) j--;
                    var fnName = value[(j + 1)..openParen];
                    if (FormulaCatalog.FindExact(fnName) is { } found)
                        FormulaHintText = $"{found.Signature}  —  {found.Summary}";
                }
            }
        }
        OnPropertyChanged(nameof(ShowFormulaSuggestions));
        OnPropertyChanged(nameof(HasFormulaHint));
    }

    partial void OnFormulaTextChanged(string value) => UpdateFormulaHintsFromLiveInput(value);

    [RelayCommand]
    public void AcceptFormulaSuggestion(string funcName)
    {
        if (string.IsNullOrWhiteSpace(funcName)) return;
        var val = FormulaText ?? "=";
        var i = val.Length - 1;
        while (i >= 1 && (char.IsLetter(val[i]) || val[i] == '.')) i--;
        FormulaText = val[..(i + 1)] + funcName + "(";
    }

    public void AppendFormulaReference(CellAddress cell)
    {
        if (string.IsNullOrEmpty(FormulaText) || !FormulaText.StartsWith('=')) return;
        FormulaText += cell.ToA1();
    }

    public void ApplyAutoFill(CellRange source, CellRange target)
    {
        var updates = SheetDataTools.ComputeAutoFill(Model, source, target);
        if (updates.Count > 0)
            _session.SetCellsBatch("AutoFill", updates);
    }

    [RelayCommand]
    public void RunFlashFill()
    {
        var (maxRow, _) = Model.GetUsedBounds();
        var updates = SheetDataTools.ComputeFlashFill(Model, SelectedCell.Column, startRow: 1, maxRow: Math.Max(maxRow, SelectedCell.Row));
        if (updates.Count > 0)
        {
            _session.SetCellsBatch("Flash Fill", updates);
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Flash Fill: {updates.Count} cells");
        }
        else
        {
            TelemetryText = "Flash Fill: type 1 example next to source data first";
        }
    }

    [RelayCommand]
    public void RemoveDuplicates()
    {
        var removed = _session.RemoveDuplicates(SelectedCell.Column, hasHeader: true);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Removed {removed} duplicate row(s)");
    }

    [RelayCommand]
    public void RunTextToColumns()
    {
        var delim = string.IsNullOrEmpty(TextToColsDelimiter) ? "," : TextToColsDelimiter;
        var (maxRow, _) = Model.GetUsedBounds();
        var updates = SheetDataTools.ComputeTextToColumns(Model, SelectedCell.Column, delim, startRow: 0, maxRow: maxRow);
        if (updates.Count > 0)
        {
            _session.SetCellsBatch("Text to Columns", updates);
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Split {updates.Count} cell(s)");
        }
    }

    [RelayCommand]
    public void CleanColumn(string mode)
    {
        var (maxRow, _) = Model.GetUsedBounds();
        var updates = SheetDataTools.ComputeColumnClean(Model, SelectedCell.Column, mode, startRow: 1, maxRow: maxRow);
        if (updates.Count > 0)
        {
            _session.SetCellsBatch($"Clean ({mode})", updates);
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Cleaned {updates.Count} cell(s)");
        }
    }

    [RelayCommand]
    public void SetBorder(string style)
    {
        if (style == "clear")
        {
            _session.UpdateStyle(_selection.Expand(), s => s with { BorderStyle = null, BorderTop = null, BorderRight = null, BorderBottom = null, BorderLeft = null });
        }
        else if (style is "top" or "right" or "left")
        {
            _session.UpdateStyle(_selection.Expand(), s => style switch
            {
                "top" => s with { BorderTop = s.BorderTop is null ? "thin" : null },
                "right" => s with { BorderRight = s.BorderRight is null ? "thin" : null },
                _ => s with { BorderLeft = s.BorderLeft is null ? "thin" : null }
            });
        }
        else if (style == "bottom")
        {
            _session.UpdateStyle(_selection.Expand(), s => s with { BorderStyle = "bottom", BorderBottom = "thin" });
        }
        else if (style == "double")
        {
            _session.UpdateStyle(_selection.Expand(), s => s with { BorderStyle = "double", BorderBottom = "double" });
        }
        else
        {
            _session.UpdateStyle(_selection.Expand(), s => s with { BorderStyle = "box", BorderTop = "thin", BorderRight = "thin", BorderBottom = "thin", BorderLeft = "thin" });
        }
    }

    [RelayCommand]
    public void SetBorderColor(string? hex)
    {
        var color = string.IsNullOrWhiteSpace(hex) || hex == "clear" ? null : hex;
        _session.UpdateStyle(_selection.Expand(), s => s with { BorderColorHex = color });
        TelemetryText = color is null ? "Reset border color" : $"Set border color {color}";
    }

    [RelayCommand]
    public void SetSheetTabColor(string? hex)
    {
        _session.SetSheetTabColor(hex);
        RefreshSheetTabs();
        TelemetryText = Model.TabColorHex is null ? "Cleared sheet tab color" : $"Set tab color {Model.TabColorHex}";
    }

    [RelayCommand]
    public void InsertSparkline(string? kindName)
    {
        var kind = Enum.TryParse<SparklineKind>(kindName, true, out var k) ? k : SparklineKind.Line;
        var norm = _selection.Normalize();
        string sourceA1;
        CellAddress target;
        if (norm.Start != norm.End)
        {
            sourceA1 = $"{norm.Start.ToA1()}:{norm.End.ToA1()}";
            target = new CellAddress(norm.Start.Row, norm.End.Column + 1);
        }
        else
        {
            var cStart = Math.Max(0, SelectedCell.Column - 4);
            var cEnd = Math.Max(cStart, SelectedCell.Column - 1);
            sourceA1 = $"{new CellAddress(SelectedCell.Row, cStart).ToA1()}:{new CellAddress(SelectedCell.Row, cEnd).ToA1()}";
            target = SelectedCell;
        }
        _session.SetSparkline(target, new CellSparkline(sourceA1, kind, "#4F8CFF"));
        TelemetryText = $"Inserted {kind} sparkline at {target.ToA1()} ({sourceA1})";
    }

    [RelayCommand]
    public void RemoveSparkline()
    {
        var count = 0;
        foreach (var addr in _selection.Expand())
        {
            if (Model.GetSparkline(addr) is not null)
            {
                _session.SetSparkline(addr, null);
                count++;
            }
        }
        TelemetryText = count > 0 ? $"Removed {count} sparkline(s)" : "No sparkline in selection";
    }

    [RelayCommand]
    public void PinChartToSheet()
    {
        var norm = _selection.Normalize();
        var rangeA1 = norm.Start == norm.End ? "A1:C5" : $"{norm.Start.ToA1()}:{norm.End.ToA1()}";
        var chart = new EmbeddedSheetChart
        {
            Title = $"{ChartKind} Chart ({rangeA1})",
            Kind = (SheetChartType)(int)ChartKind,
            SourceRangeA1 = rangeA1,
            X = 340 + (Model.EmbeddedCharts.Count % 3) * 28,
            Y = 48 + (Model.EmbeddedCharts.Count % 3) * 28,
            Width = 360,
            Height = 230
        };
        _session.AddEmbeddedChart(chart);
        TelemetryText = $"Pinned resizable {ChartKind} chart onto sheet (saved in .xlsx <c:chart>)";
    }

    public void RemoveEmbeddedChart(string chartId)
    {
        _session.RemoveEmbeddedChart(chartId);
    }

    public void CommitEmbeddedChartGeometry(EmbeddedChartOverlayViewModel overlay)
    {
        _session.UpdateEmbeddedChartGeometry(overlay.Id, overlay.X, overlay.Y, overlay.Width, overlay.Height);
    }

    public void RebuildEmbeddedCharts()
    {
        EmbeddedCharts.Clear();
        foreach (var ch in Model.EmbeddedCharts)
        {
            var data = BuildChartDataFromRange(ch.SourceRangeA1, ch.Title);
            EmbeddedCharts.Add(new EmbeddedChartOverlayViewModel(ch, data));
        }
    }

    private SheetChartData? BuildChartDataFromRange(string rangeA1, string title)
    {
        var parts = rangeA1.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !CellAddress.TryParse(parts[0], out var a) || !CellAddress.TryParse(parts[1], out var b))
            return ChartData;
        var norm = new CellRange(a, b).Normalize();
        int r0 = norm.Start.Row, r1 = norm.End.Row, c0 = norm.Start.Column, c1 = norm.End.Column;
        if (r1 <= r0 && c1 <= c0) return null;

        var firstRowIsHeader = false;
        for (var c = c0 + (c1 > c0 ? 1 : 0); c <= c1; c++)
            if (Model.GetValue(new CellAddress(r0, c)).Kind == CellValueKind.Text) { firstRowIsHeader = true; break; }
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
        return series.Count > 0 ? new SheetChartData(title, labels, series) : null;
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
        FreezeColumns = FreezeColumns > 0 ? 0 : Math.Max(1, SelectedCell.Column);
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
        CurrentSheetFilters.TryGetValue(col, out var allowed);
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
            CurrentSheetFilters.Remove(col);
        else
            CurrentSheetFilters[col] = chosen;
        RecomputeHiddenRows();
    }

    [RelayCommand]
    public void ClearAllFilters()
    {
        CurrentSheetFilters.Clear();
        RecomputeHiddenRows();
    }

    private void RecomputeHiddenRows()
    {
        var filters = CurrentSheetFilters;
        if (filters.Count == 0)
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
            foreach (var (col, allowed) in filters)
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
    public void ApplyValidatedValue(string value) => CommitCellEdit(SelectedCell, value);

    [RelayCommand]
    public void CreatePivotSummary(string aggName)
    {
        var agg = Enum.TryParse<PivotAggregation>(aggName, ignoreCase: true, out var parsed)
            ? parsed
            : PivotAggregation.Sum;
        var groupCol = Math.Max(0, PivotGroupColumn);
        var valueCol = PivotValueColumn >= 0 && PivotValueColumn != groupCol ? PivotValueColumn : (groupCol == 0 ? 1 : 0);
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
        // Enforce Data Validation list when defined on cell
        var allowed = Model.GetValidationOptions(address);
        if (allowed is { Count: > 0 } && !string.IsNullOrWhiteSpace(rawInput) && !rawInput.TrimStart().StartsWith('='))
        {
            if (!allowed.Any(opt => string.Equals(opt, rawInput.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                TelemetryText = $"Invalid value for {address.ToA1()} — allowed: {string.Join(", ", allowed)}";
                if (address == SelectedCell)
                    FormulaText = _session.Model.GetRaw(address);
                return;
            }
        }

        _session.SetCell(address, rawInput);
        if (address == SelectedCell)
            FormulaText = _session.Model.GetRaw(address);
    }

    public void ClearSelectionRange(CellRange range) => _session.ClearRange(range);

    [RelayCommand] public void ClearSelectedCells() => _session.ClearRange(_selection);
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
    public void ToggleUnderline()
    {
        var next = !Model.GetStyle(SelectedCell).Underline;
        _session.UpdateStyle(_selection.Expand(), s => s with { Underline = next });
    }

    [RelayCommand]
    public void ToggleWrapText()
    {
        var next = !Model.GetStyle(SelectedCell).WrapText;
        _session.UpdateStyle(_selection.Expand(), s => s with { WrapText = next });
    }

    [RelayCommand]
    public void AdjustDecimals(string deltaStr)
    {
        var delta = deltaStr == "+" ? 1 : -1;
        var cur = Model.GetStyle(SelectedCell).DecimalPlaces ?? 2;
        var next = Math.Clamp(cur + delta, 0, 6);
        _session.UpdateStyle(_selection.Expand(), s => s with { DecimalPlaces = next });
    }

    [RelayCommand]
    public void SetAlignment(string align) => _session.UpdateStyle(_selection.Expand(), s => s with { Alignment = align });

    [RelayCommand]
    public void SetNumberFormat(string fmt)
    {
        var current = Model.GetStyle(SelectedCell).NumberFormat;
        var next = string.Equals(current, fmt, StringComparison.Ordinal) || fmt == "general" ? null : fmt;
        _session.UpdateStyle(_selection.Expand(), s => s with { NumberFormat = next });
    }

    [RelayCommand] public void SortAsc() => _session.SortColumn(SelectedCell.Column, ascending: true);
    [RelayCommand] public void SortDesc() => _session.SortColumn(SelectedCell.Column, ascending: false);
    [RelayCommand] public void SortMultiColumn() => _session.SortMultiColumn(SelectedCell.Column, true, SecondarySortColumn, true);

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
        foreach (var (addr, raw) in Model.GetAllRawCells().OrderBy(kv => kv.Key.Row).ThenBy(kv => kv.Key.Column))
        {
            var disp = Model.GetFormattedValue(addr);
            if (disp.Contains(value, StringComparison.OrdinalIgnoreCase) || raw.Contains(value, StringComparison.OrdinalIgnoreCase))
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

    [RelayCommand]
    public void ReplaceAllInSheet()
    {
        if (string.IsNullOrEmpty(FindQuery)) return;
        var rep = ReplaceQuery ?? string.Empty;
        var updates = new Dictionary<CellAddress, string>();
        foreach (var (addr, raw) in Model.GetAllRawCells())
        {
            if (raw.Contains(FindQuery, StringComparison.OrdinalIgnoreCase))
                updates[addr] = raw.Replace(FindQuery, rep, StringComparison.OrdinalIgnoreCase);
        }
        if (updates.Count > 0)
            _session.SetCellsBatch("Replace All", updates);
        FindStatus = string.Create(CultureInfo.InvariantCulture, $"{updates.Count} replaced");
    }

    private void RebuildChartData()
    {
        if (!IsChartVisible) return;
        var r0 = Math.Min(_selection.Start.Row, _selection.End.Row);
        var r1 = Math.Max(_selection.Start.Row, _selection.End.Row);
        var c0 = Math.Min(_selection.Start.Column, _selection.End.Column);
        var c1 = Math.Max(_selection.Start.Column, _selection.End.Column);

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

    [ObservableProperty] private bool _freezeTopRow = true;

    [RelayCommand] public void ToggleFreezeTopRow() => FreezeTopRow = !FreezeTopRow;

    [RelayCommand]
    public void ApplyConditionalRule(string preset)
    {
        var range = _selection.Start == _selection.End
            ? new CellRange(new CellAddress(1, SelectedCell.Column), new CellAddress(Math.Max(1, Model.GetUsedBounds().MaxRow), SelectedCell.Column))
            : _selection;
        double.TryParse(CustomRuleThreshold, NumberStyles.Float, CultureInfo.InvariantCulture, out var th);
        switch (preset)
        {
            case "lt0":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.LessThan, 0, "#EF4444", "#F87171"));
                break;
            case "gt1000":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.GreaterThan, 1000, "#10B981", "#34D399"));
                break;
            case "customGt":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.GreaterThan, th, "#10B981", "#34D399"));
                break;
            case "customLt":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.LessThan, th, "#EF4444", "#F87171"));
                break;
            case "contains":
                if (!string.IsNullOrWhiteSpace(CustomRuleText))
                    _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.TextContains, 0, "#F59E0B", "#FBBF24", CustomRuleText.Trim()));
                break;
            case "heatmap":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.ColorScale, 0, "#10B981"));
                break;
            case "databar":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.DataBar, 0, "#4F8CFF"));
                break;
            case "iconset":
                _session.AddConditionalFormat(new ConditionalFormatRule(range, ConditionalFormatKind.IconSet, 0, "#10B981"));
                break;
            case "clear":
                _session.ClearConditionalFormats();
                break;
        }
        GridVersion++;
    }

    [RelayCommand] public void AddSheet() => _session.AddSheet();
    [RelayCommand] public void DeleteActiveSheet() => _session.DeleteActiveSheet();
    [RelayCommand] public void DuplicateActiveSheet() => _session.DuplicateActiveSheet();
    [RelayCommand] public void MoveSheetLeft() => _session.MoveActiveSheet(-1);
    [RelayCommand] public void MoveSheetRight() => _session.MoveActiveSheet(+1);
    [RelayCommand] public void RenameActiveSheet() => _session.RenameActiveSheet(RenameSheetInput);

    public void SelectSheetTab(int index)
    {
        _session.SetActiveSheet(index);
        _session.Model.RecalculateAll();
        RenameSheetInput = _session.Model.Name;
        OnPropertyChanged(nameof(Model));
        RecomputeHiddenRows();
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
        _lastCopiedRange = new CellRange(new CellAddress(r0, c0), new CellAddress(r1, c1));
        _internalClipboard = new Dictionary<(int, int), (string, string)>();
        var sb = new StringBuilder();
        for (var r = r0; r <= r1; r++)
        {
            if (r > r0) sb.AppendLine();
            for (var c = c0; c <= c1; c++)
            {
                if (c > c0) sb.Append('\t');
                var addr = new CellAddress(r, c);
                var raw = Model.GetRaw(addr);
                var fmt = Model.GetFormattedValue(addr);
                _internalClipboard[(r - r0, c - c0)] = (raw, fmt);
                sb.Append(raw.StartsWith('=') ? raw : fmt);
            }
        }
        return sb.ToString();
    }

    public void PasteTsv(string tsv)
    {
        if (string.IsNullOrEmpty(tsv)) return;
        var lines = tsv.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        var updates = new Dictionary<CellAddress, string>();
        var rowShift = _lastCopiedRange is { } cr ? SelectedCell.Row - cr.Start.Row : 0;
        var colShift = _lastCopiedRange is { } cc ? SelectedCell.Column - cc.Start.Column : 0;
        for (var dr = 0; dr < lines.Length; dr++)
        {
            var cols = lines[dr].Split('\t');
            for (var dc = 0; dc < cols.Length; dc++)
            {
                var r = SelectedCell.Row + dr;
                var c = SelectedCell.Column + dc;
                var raw = cols[dc];
                if (raw.StartsWith('=') && _lastCopiedRange.HasValue)
                    raw = SheetDataTools.ShiftFormulaForFill(raw, rowShift, colShift);
                updates[new CellAddress(r, c)] = raw;
            }
        }
        if (updates.Count > 0)
            _session.SetCellsBatch("Paste Cells", updates);
    }

    [RelayCommand]
    public void PasteSpecialValues()
    {
        if (_internalClipboard is null || _internalClipboard.Count == 0) { TelemetryText = "Copy cells first (Ctrl+C)"; return; }
        var updates = new Dictionary<CellAddress, string>();
        foreach (var ((dr, dc), (_, fmt)) in _internalClipboard)
            updates[new CellAddress(SelectedCell.Row + dr, SelectedCell.Column + dc)] = fmt;
        _session.SetCellsBatch("Paste Values", updates);
        TelemetryText = $"Pasted {updates.Count} evaluated value(s)";
    }

    [RelayCommand]
    public void PasteSpecialTranspose()
    {
        if (_internalClipboard is null || _internalClipboard.Count == 0) { TelemetryText = "Copy cells first (Ctrl+C)"; return; }
        var updates = new Dictionary<CellAddress, string>();
        foreach (var ((dr, dc), (raw, fmt)) in _internalClipboard)
            updates[new CellAddress(SelectedCell.Row + dc, SelectedCell.Column + dr)] = raw.StartsWith('=') ? fmt : raw;
        _session.SetCellsBatch("Paste Transposed", updates);
        TelemetryText = $"Transposed {updates.Count} cell(s)";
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
            RenameSheetInput = _session.Model.Name;
            NotifyStyleProps();
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanDeleteSheet));
            UpdateTelemetry();
            UpdateSelectionStats();
            if (IsChartVisible) RebuildChartData();
            RebuildEmbeddedCharts();
        });
    }

    private void RefreshSheetTabs()
    {
        SheetTabs.Clear();
        for (var i = 0; i < _session.Sheets.Count; i++)
            SheetTabs.Add(new SheetTabItem(i, _session.Sheets[i].Name, i == _session.ActiveSheetIndex, _session.Sheets[i].TabColorHex));
    }

    private void NotifyStyleProps()
    {
        OnPropertyChanged(nameof(IsBold));
        OnPropertyChanged(nameof(IsItalic));
        OnPropertyChanged(nameof(IsUnderline));
        OnPropertyChanged(nameof(IsWrapText));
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

    [RelayCommand]
    public void FormatAsTable()
    {
        var count = _session.FormatAsTable(_selection, addTotalRow: true);
        if (count == 0)
        {
            TelemetryText = "Select a multi-row range (header + data) to Format as Table";
            return;
        }
        TelemetryText = $"Formatted table with banded rows & Total Row ({count} cells)";
    }

    [RelayCommand]
    public void RunGoalSeek()
    {
        if (!double.TryParse(GoalSeekTarget, NumberStyles.Float, CultureInfo.InvariantCulture, out var target) ||
            !CellAddress.TryParse(GoalSeekChangingCell, out var changing))
        {
            TelemetryText = "Goal Seek: enter numeric target & valid changing cell (e.g. B2)";
            return;
        }
        var res = _session.RunGoalSeek(SelectedCell, target, changing);
        TelemetryText = res.Converged
            ? string.Create(CultureInfo.InvariantCulture, $"Goal Seek converged in {res.Iterations} iters: {changing.ToA1()} = {res.Solution:0.####}")
            : $"Goal Seek did not converge on {SelectedCell.ToA1()}";
    }

    [RelayCommand]
    public void AddNamedRange()
    {
        if (string.IsNullOrWhiteSpace(NewRangeName)) return;
        _session.SetNamedRange(NewRangeName.Trim(), SelectedAddressLabel);
        TelemetryText = $"Named '{NewRangeName.Trim()}' → {SelectedAddressLabel}";
    }

    [RelayCommand]
    public void SaveCellNote()
    {
        _session.SetCellNote(SelectedCell, ActiveCellNote);
        TelemetryText = string.IsNullOrWhiteSpace(ActiveCellNote)
            ? $"Cleared note on {SelectedCell.ToA1()}"
            : $"Saved note on {SelectedCell.ToA1()}";
    }

    [RelayCommand]
    public void ClearAuditTrace() => AuditTraceText = string.Empty;

    [RelayCommand]
    public void TraceFormulaAudit()
    {
        var precs = Model.GetPrecedents(SelectedCell).Select(a => a.ToA1()).ToList();
        var deps = Model.GetDependents(SelectedCell).Select(a => a.ToA1()).ToList();
        AuditTraceText = $"{SelectedCell.ToA1()}: Precedents [{(precs.Count > 0 ? string.Join(", ", precs) : "none")}] · Dependents [{(deps.Count > 0 ? string.Join(", ", deps) : "none")}]";
        TelemetryText = AuditTraceText;
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("sheets.sample", "Load Sample Q1 Budget", "Sheets", null, _ => { LoadSampleBudget(); return Task.CompletedTask; }),
        new("sheets.autosum", "Insert Auto-Sum (Σ)", "Sheets", null, _ => { AutoSum(); return Task.CompletedTask; }),
        new("sheets.flashFill", "Sheets: Flash Fill Pattern (Ctrl+E)", "Sheets", "Ctrl+E", _ => { RunFlashFill(); return Task.CompletedTask; }),
        new("sheets.removeDup", "Sheets: Remove Duplicate Rows", "Sheets", null, _ => { RemoveDuplicates(); return Task.CompletedTask; }),
        new("sheets.sortAsc", "Sort Column Ascending", "Sheets", null, _ => { SortAsc(); return Task.CompletedTask; }),
        new("sheets.sortDesc", "Sort Column Descending", "Sheets", null, _ => { SortDesc(); return Task.CompletedTask; }),
        new("sheets.merge", "Sheets: Merge / Unmerge Selected Cells", "Sheets", null, _ => { ToggleMergeCells(); return Task.CompletedTask; }),
        new("sheets.pivot", "Sheets: Generate Pivot Summary Sheet", "Sheets", null, _ => { CreatePivotSummary("Sum"); return Task.CompletedTask; }),
        new("sheets.duplicateSheet", "Sheets: Duplicate Active Sheet Tab", "Sheets", null, _ => { DuplicateActiveSheet(); return Task.CompletedTask; }),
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
