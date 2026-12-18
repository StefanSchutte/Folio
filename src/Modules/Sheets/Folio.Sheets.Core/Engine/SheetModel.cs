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

    public IEnumerable<KeyValuePair<CellAddress, string>> GetAllRawCells() => _raw;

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

    public void LoadBulk(IEnumerable<KeyValuePair<CellAddress, string>> cells)
    {
        var sw = Stopwatch.StartNew();
        _raw.Clear();
        _asts.Clear();
        _parseErrors.Clear();
        _values.Clear();
        _graph.Clear();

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
