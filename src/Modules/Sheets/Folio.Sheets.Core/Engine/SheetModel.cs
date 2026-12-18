using System.Diagnostics;
using System.Globalization;
using Folio.Sheets.Core.Formula;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Engine;

/// <summary>
/// Sparse in-memory spreadsheet model with AST caching and incremental DAG recalculation.
/// </summary>
public sealed class SheetModel
{
    private readonly Dictionary<CellAddress, string> _raw = new();
    private readonly Dictionary<CellAddress, CellStyle> _styles = new();
    private readonly Dictionary<CellAddress, FormulaExpr?> _asts = new();
    private readonly Dictionary<CellAddress, string?> _parseErrors = new();
    private readonly Dictionary<CellAddress, CellValue> _values = new();
    private readonly DependencyGraph _graph = new();

    public string Name { get; set; } = "Sheet1";
    public int PopulatedCellCount => _raw.Count;
    public double LastRecalcMilliseconds { get; private set; }
    public int LastRecalcCellCount { get; private set; }

    public string GetRaw(CellAddress address)
        => _raw.TryGetValue(address, out var raw) ? raw : string.Empty;

    public CellValue GetValue(CellAddress address)
        => _values.TryGetValue(address, out var val) ? val : CellValue.Empty;

    public CellStyle GetStyle(CellAddress address)
        => _styles.TryGetValue(address, out var style) ? style : new CellStyle();

    public void SetStyle(CellAddress address, CellStyle style)
    {
        if (style.IsDefault) _styles.Remove(address);
        else _styles[address] = style;
    }

    public IEnumerable<KeyValuePair<CellAddress, CellStyle>> GetAllStyles() => _styles;

    public string GetFormattedValue(CellAddress address)
        => GetValue(address).FormatDisplay(GetStyle(address).NumberFormat);

    public IEnumerable<KeyValuePair<CellAddress, string>> GetAllRawCells() => _raw;

    public void SortByColumn(int column, bool ascending, bool skipHeaderRow = true)
    {
        var (maxRow, maxCol) = GetUsedBounds();
        var startRow = skipHeaderRow ? 1 : 0;
        if (maxRow <= startRow) return;

        var rows = new List<(int OrigRow, CellValue Key, List<(int Col, string Raw, CellStyle Style)> Cells)>();
        for (var r = startRow; r <= maxRow; r++)
        {
            var cells = new List<(int, string, CellStyle)>();
            for (var c = 0; c <= maxCol; c++)
            {
                var addr = new CellAddress(r, c);
                var raw = GetRaw(addr);
                var style = GetStyle(addr);
                if (!string.IsNullOrEmpty(raw) || !style.IsDefault)
                    cells.Add((c, raw, style));
            }
            if (cells.Count > 0)
                rows.Add((r, GetValue(new CellAddress(r, column)), cells));
        }

        rows.Sort((a, b) =>
        {
            var cmp = a.Key.TryAsNumber(out var an) && b.Key.TryAsNumber(out var bn) && a.Key.IsNumber && b.Key.IsNumber
                ? an.CompareTo(bn)
                : string.Compare(a.Key.FormatDisplay(), b.Key.FormatDisplay(), StringComparison.OrdinalIgnoreCase);
            return ascending ? cmp : -cmp;
        });

        var rebuilt = new List<KeyValuePair<CellAddress, string>>();
        var rebuiltStyles = new Dictionary<CellAddress, CellStyle>();
        for (var r = 0; r < startRow; r++)
        {
            for (var c = 0; c <= maxCol; c++)
            {
                var addr = new CellAddress(r, c);
                var raw = GetRaw(addr);
                if (!string.IsNullOrEmpty(raw)) rebuilt.Add(new(addr, raw));
                var st = GetStyle(addr);
                if (!st.IsDefault) rebuiltStyles[addr] = st;
            }
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var targetRow = startRow + i;
            foreach (var (c, raw, style) in rows[i].Cells)
            {
                var addr = new CellAddress(targetRow, c);
                if (!string.IsNullOrEmpty(raw)) rebuilt.Add(new(addr, raw));
                if (!style.IsDefault) rebuiltStyles[addr] = style;
            }
        }

        LoadBulk(rebuilt, rebuiltStyles);
    }

    public (Dictionary<CellAddress, string> Cells, Dictionary<CellAddress, CellStyle> Styles) CreateSnapshot()
        => (new Dictionary<CellAddress, string>(_raw), new Dictionary<CellAddress, CellStyle>(_styles));

    public void InsertRow(int atRow)
    {
        var cells = _raw.Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Row >= atRow ? new CellAddress(kv.Key.Row + 1, kv.Key.Column) : kv.Key, kv.Value)).ToList();
        var styles = _styles.ToDictionary(
            kv => kv.Key.Row >= atRow ? new CellAddress(kv.Key.Row + 1, kv.Key.Column) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public void DeleteRow(int atRow)
    {
        var cells = _raw.Where(kv => kv.Key.Row != atRow).Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Row > atRow ? new CellAddress(kv.Key.Row - 1, kv.Key.Column) : kv.Key, kv.Value)).ToList();
        var styles = _styles.Where(kv => kv.Key.Row != atRow).ToDictionary(
            kv => kv.Key.Row > atRow ? new CellAddress(kv.Key.Row - 1, kv.Key.Column) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public void InsertColumn(int atCol)
    {
        var cells = _raw.Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Column >= atCol ? new CellAddress(kv.Key.Row, kv.Key.Column + 1) : kv.Key, kv.Value)).ToList();
        var styles = _styles.ToDictionary(
            kv => kv.Key.Column >= atCol ? new CellAddress(kv.Key.Row, kv.Key.Column + 1) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public void DeleteColumn(int atCol)
    {
        var cells = _raw.Where(kv => kv.Key.Column != atCol).Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Column > atCol ? new CellAddress(kv.Key.Row, kv.Key.Column - 1) : kv.Key, kv.Value)).ToList();
        var styles = _styles.Where(kv => kv.Key.Column != atCol).ToDictionary(
            kv => kv.Key.Column > atCol ? new CellAddress(kv.Key.Row, kv.Key.Column - 1) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public IReadOnlySet<CellAddress> SetCell(CellAddress address, string? rawInput)
    {
        var sw = Stopwatch.StartNew();
        var oldPrecedents = _graph.GetPrecedents(address).ToList();
        var trimmed = rawInput ?? string.Empty;

        if (string.IsNullOrEmpty(trimmed))
        {
            _raw.Remove(address);
            _asts.Remove(address);
            _parseErrors.Remove(address);
            _values.Remove(address);
            _graph.SetPrecedents(address, Array.Empty<CellAddress>());
        }
        else
        {
            _raw[address] = trimmed;
            if (trimmed.StartsWith('='))
            {
                try
                {
                    var ast = FormulaParser.Parse(trimmed);
                    _asts[address] = ast;
                    _parseErrors.Remove(address);
                    _graph.SetPrecedents(address, FormulaParser.CollectReferences(ast));
                }
                catch
                {
                    _asts.Remove(address);
                    _parseErrors[address] = "#ERROR!";
                    _graph.SetPrecedents(address, Array.Empty<CellAddress>());
                }
            }
            else
            {
                _asts.Remove(address);
                _parseErrors.Remove(address);
                _graph.SetPrecedents(address, Array.Empty<CellAddress>());
            }
        }

        // Recalculate from `address` plus any previously referenced cells that might now exit a cycle.
        var roots = new List<CellAddress> { address };
        roots.AddRange(oldPrecedents);
        var plan = _graph.BuildRecalcPlan(roots);

        foreach (var cell in plan.OrderedCells)
        {
            EvaluateSingle(cell);
        }

        foreach (var cyclicCell in plan.CyclicCells)
        {
            _values[cyclicCell] = CellValue.FromError("#CYCLE!");
        }

        sw.Stop();
        LastRecalcMilliseconds = sw.Elapsed.TotalMilliseconds;
        LastRecalcCellCount = plan.OrderedCells.Count + plan.CyclicCells.Count;

        var changed = new HashSet<CellAddress>(plan.OrderedCells);
        foreach (var c in plan.CyclicCells)
            changed.Add(c);
        return changed;
    }

    public void LoadBulk(IEnumerable<KeyValuePair<CellAddress, string>> cells, IDictionary<CellAddress, CellStyle>? styles = null)
    {
        var sw = Stopwatch.StartNew();
        _raw.Clear();
        _styles.Clear();
        _asts.Clear();
        _parseErrors.Clear();
        _values.Clear();
        _graph.Clear();

        if (styles is not null)
        {
            foreach (var (addr, st) in styles)
            {
                if (!st.IsDefault) _styles[addr] = st;
            }
        }

        foreach (var (addr, raw) in cells)
        {
            if (string.IsNullOrEmpty(raw)) continue;
            _raw[addr] = raw;
            if (raw.StartsWith('='))
            {
                try
                {
                    var ast = FormulaParser.Parse(raw);
                    _asts[addr] = ast;
                    _graph.SetPrecedents(addr, FormulaParser.CollectReferences(ast));
                }
                catch
                {
                    _parseErrors[addr] = "#ERROR!";
                }
            }
        }

        var plan = _graph.BuildRecalcPlan(_raw.Keys);
        foreach (var cell in plan.OrderedCells)
            EvaluateSingle(cell);
        foreach (var cyclicCell in plan.CyclicCells)
            _values[cyclicCell] = CellValue.FromError("#CYCLE!");

        sw.Stop();
        LastRecalcMilliseconds = sw.Elapsed.TotalMilliseconds;
        LastRecalcCellCount = plan.OrderedCells.Count + plan.CyclicCells.Count;
    }

    public (int MaxRow, int MaxCol) GetUsedBounds()
    {
        var maxR = -1;
        var maxC = -1;
        foreach (var addr in _raw.Keys)
        {
            if (addr.Row > maxR) maxR = addr.Row;
            if (addr.Column > maxC) maxC = addr.Column;
        }
        return (maxR, maxC);
    }

    private void EvaluateSingle(CellAddress address)
    {
        if (!_raw.TryGetValue(address, out var raw))
        {
            _values.Remove(address);
            return;
        }

        if (_parseErrors.TryGetValue(address, out var err) && err is not null)
        {
            _values[address] = CellValue.FromError(err);
            return;
        }

        if (_asts.TryGetValue(address, out var ast) && ast is not null)
        {
            _values[address] = FormulaEvaluator.Evaluate(ast, GetValue);
            return;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
        {
            _values[address] = CellValue.FromNumber(num);
        }
        else if (bool.TryParse(raw, out var b))
        {
            _values[address] = CellValue.FromBoolean(b);
        }
        else
        {
            _values[address] = CellValue.FromText(raw);
        }
    }
}
