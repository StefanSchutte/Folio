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
    private readonly Dictionary<CellAddress, string> _notes = new();
    private readonly Dictionary<string, string> _namedRanges = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<CellAddress, FormulaExpr?> _asts = new();
    private readonly Dictionary<CellAddress, string?> _parseErrors = new();
    private readonly Dictionary<CellAddress, CellValue> _values = new();
    private readonly DependencyGraph _graph = new();

    private static readonly System.Text.RegularExpressions.Regex NameTokenRegex = new(
        "\"(?:[^\"]|\"\")*\"|(?<![A-Za-z0-9_!.])([A-Za-z_][A-Za-z0-9_]*)(?!\\s*\\()(?![A-Za-z0-9_!])",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    public IReadOnlyDictionary<string, string> NamedRanges => _namedRanges;

    public void SetNamedRange(string name, string referenceA1)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(referenceA1)) return;
        _namedRanges[name.Trim()] = referenceA1.Trim().ToUpperInvariant();
        RebindAllFormulas();
    }

    public bool RemoveNamedRange(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !_namedRanges.Remove(name.Trim())) return false;
        RebindAllFormulas();
        return true;
    }

    public string GetNote(CellAddress address) => _notes.TryGetValue(address, out var note) ? note : string.Empty;

    public void SetNote(CellAddress address, string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) _notes.Remove(address);
        else _notes[address] = note.Trim();
    }

    public IEnumerable<KeyValuePair<CellAddress, string>> GetAllNotes() => _notes;

    public IReadOnlyCollection<CellAddress> GetPrecedents(CellAddress address) => _graph.GetPrecedents(address);
    public IReadOnlyCollection<CellAddress> GetDependents(CellAddress address) => _graph.GetDependents(address);

    private string ExpandNamedRanges(string rawFormula)
    {
        if (_namedRanges.Count == 0 || string.IsNullOrEmpty(rawFormula) || !rawFormula.StartsWith('='))
            return rawFormula;
        return NameTokenRegex.Replace(rawFormula, m =>
            m.Groups[1].Success && _namedRanges.TryGetValue(m.Groups[1].Value, out var target)
                ? target
                : m.Value);
    }

    private void RebindAllFormulas()
    {
        foreach (var (addr, raw) in _raw)
        {
            if (!raw.StartsWith('=')) continue;
            try
            {
                var ast = FormulaParser.Parse(ExpandNamedRanges(raw));
                _asts[addr] = ast;
                _parseErrors.Remove(addr);
                _graph.SetPrecedents(addr, FormulaParser.CollectReferences(ast));
            }
            catch
            {
                _asts.Remove(addr);
                _parseErrors[addr] = "#ERROR!";
                _graph.SetPrecedents(addr, Array.Empty<CellAddress>());
            }
        }
        RecalculateAll();
    }

    public string Name { get; set; } = "Sheet1";
    public string? TabColorHex { get; set; }
    public Func<string, CellAddress, CellValue>? ExternalSheetLookup { get; set; }
    public List<ConditionalFormatRule> ConditionalFormats { get; } = [];
    public List<CellRange> MergedRanges { get; } = [];
    public List<(CellRange Range, IReadOnlyList<string> AllowedValues)> DataValidations { get; } = [];
    public Dictionary<CellAddress, CellSparkline> Sparklines { get; } = new();
    public List<EmbeddedSheetChart> EmbeddedCharts { get; } = [];

    public CellSparkline? GetSparkline(CellAddress addr) => Sparklines.TryGetValue(addr, out var s) ? s : null;

    public void SetSparkline(CellAddress addr, CellSparkline? sparkline)
    {
        if (sparkline is null || string.IsNullOrWhiteSpace(sparkline.SourceRangeA1))
            Sparklines.Remove(addr);
        else
            Sparklines[addr] = sparkline;
    }

    public List<double> EvaluateSparklineValues(CellSparkline sparkline)
    {
        var vals = new List<double>();
        var parts = sparkline.SourceRangeA1.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !CellAddress.TryParse(parts[0], out var a) || !CellAddress.TryParse(parts[1], out var b))
            return vals;
        foreach (var addr in new CellRange(a, b).Normalize().Expand())
        {
            if (GetValue(addr).TryAsNumber(out var n))
                vals.Add(n);
        }
        return vals;
    }
    public int PopulatedCellCount => _raw.Count;
    public double LastRecalcMilliseconds { get; private set; }
    public int LastRecalcCellCount { get; private set; }

    public void MergeRange(CellRange range)
    {
        var norm = NormalizeRange(range);
        if (norm.Start == norm.End) return;
        MergedRanges.RemoveAll(r => RangesOverlap(r, norm));
        MergedRanges.Add(norm);
    }

    public void UnmergeRange(CellRange range)
    {
        var norm = NormalizeRange(range);
        MergedRanges.RemoveAll(r => RangesOverlap(r, norm));
    }

    public bool TryGetMergedRange(CellAddress addr, out CellRange merged)
    {
        foreach (var r in MergedRanges)
        {
            if (addr.Row >= r.Start.Row && addr.Row <= r.End.Row &&
                addr.Column >= r.Start.Column && addr.Column <= r.End.Column)
            {
                merged = r;
                return true;
            }
        }
        merged = default;
        return false;
    }

    public void SetDataValidation(CellRange range, IReadOnlyList<string> allowedValues)
    {
        var norm = NormalizeRange(range);
        DataValidations.RemoveAll(v => RangesOverlap(v.Range, norm));
        if (allowedValues.Count > 0)
            DataValidations.Add((norm, allowedValues));
    }

    public IReadOnlyList<string>? GetValidationOptions(CellAddress addr)
    {
        foreach (var (r, vals) in DataValidations)
        {
            if (addr.Row >= r.Start.Row && addr.Row <= r.End.Row &&
                addr.Column >= r.Start.Column && addr.Column <= r.End.Column)
                return vals;
        }
        return null;
    }

    private static CellRange NormalizeRange(CellRange r) => new(
        new CellAddress(Math.Min(r.Start.Row, r.End.Row), Math.Min(r.Start.Column, r.End.Column)),
        new CellAddress(Math.Max(r.Start.Row, r.End.Row), Math.Max(r.Start.Column, r.End.Column)));

    private static bool RangesOverlap(CellRange a, CellRange b)
        => a.Start.Row <= b.End.Row && a.End.Row >= b.Start.Row &&
           a.Start.Column <= b.End.Column && a.End.Column >= b.Start.Column;

    public void RecalculateAll()
    {
        var sw = Stopwatch.StartNew();
        var plan = _graph.BuildRecalcPlan(_raw.Keys);
        foreach (var cell in plan.OrderedCells)
            EvaluateSingle(cell);
        foreach (var cyclicCell in plan.CyclicCells)
            _values[cyclicCell] = CellValue.FromError("#CYCLE!");
        sw.Stop();
        LastRecalcMilliseconds = sw.Elapsed.TotalMilliseconds;
        LastRecalcCellCount = plan.OrderedCells.Count + plan.CyclicCells.Count;
    }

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
    {
        var st = GetStyle(address);
        return GetValue(address).FormatDisplay(st.NumberFormat, st.DecimalPlaces);
    }

    public void SetCellsBatch(IReadOnlyDictionary<CellAddress, string> updates)
    {
        if (updates.Count == 0) return;
        var sw = Stopwatch.StartNew();
        var roots = new HashSet<CellAddress>();
        foreach (var (address, rawInput) in updates)
        {
            foreach (var oldP in _graph.GetPrecedents(address)) roots.Add(oldP);
            roots.Add(address);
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
                        var ast = FormulaParser.Parse(ExpandNamedRanges(trimmed));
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
        }
        var plan = _graph.BuildRecalcPlan(roots);
        foreach (var cell in plan.OrderedCells) EvaluateSingle(cell);
        foreach (var cyclicCell in plan.CyclicCells) _values[cyclicCell] = CellValue.FromError("#CYCLE!");
        sw.Stop();
        LastRecalcMilliseconds = sw.Elapsed.TotalMilliseconds;
        LastRecalcCellCount = plan.OrderedCells.Count + plan.CyclicCells.Count;
    }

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
            var cmp = CompareSortKeys(a.Key, b.Key);
            if (cmp == 0) cmp = a.OrigRow.CompareTo(b.OrigRow);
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

    private static int CompareSortKeys(CellValue a, CellValue b)
    {
        static int Rank(CellValue v) => v.Kind switch
        {
            CellValueKind.Number => 0,
            CellValueKind.Text => 1,
            CellValueKind.Boolean => 2,
            CellValueKind.Error => 3,
            _ => 4
        };

        var ra = Rank(a);
        var rb = Rank(b);
        if (ra != rb) return ra.CompareTo(rb);

        return a.Kind switch
        {
            CellValueKind.Number => a.Number.CompareTo(b.Number),
            CellValueKind.Boolean => a.Boolean.CompareTo(b.Boolean),
            CellValueKind.Empty => 0,
            _ => string.Compare(a.FormatDisplay(), b.FormatDisplay(), StringComparison.OrdinalIgnoreCase)
        };
    }

    public (Dictionary<CellAddress, string> Cells, Dictionary<CellAddress, CellStyle> Styles) CreateSnapshot()
        => (new Dictionary<CellAddress, string>(_raw), new Dictionary<CellAddress, CellStyle>(_styles));

    public void InsertRow(int atRow)
    {
        var cells = _raw.Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Row >= atRow ? new CellAddress(kv.Key.Row + 1, kv.Key.Column) : kv.Key,
            ShiftFormulaReferences(kv.Value, rowDelta: 1, atRow: atRow, colDelta: 0, atCol: -1))).ToList();
        var styles = _styles.ToDictionary(
            kv => kv.Key.Row >= atRow ? new CellAddress(kv.Key.Row + 1, kv.Key.Column) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public void DeleteRow(int atRow)
    {
        var cells = _raw.Where(kv => kv.Key.Row != atRow).Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Row > atRow ? new CellAddress(kv.Key.Row - 1, kv.Key.Column) : kv.Key,
            ShiftFormulaReferences(kv.Value, rowDelta: -1, atRow: atRow, colDelta: 0, atCol: -1))).ToList();
        var styles = _styles.Where(kv => kv.Key.Row != atRow).ToDictionary(
            kv => kv.Key.Row > atRow ? new CellAddress(kv.Key.Row - 1, kv.Key.Column) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public void InsertColumn(int atCol)
    {
        var cells = _raw.Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Column >= atCol ? new CellAddress(kv.Key.Row, kv.Key.Column + 1) : kv.Key,
            ShiftFormulaReferences(kv.Value, rowDelta: 0, atRow: -1, colDelta: 1, atCol: atCol))).ToList();
        var styles = _styles.ToDictionary(
            kv => kv.Key.Column >= atCol ? new CellAddress(kv.Key.Row, kv.Key.Column + 1) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    public void DeleteColumn(int atCol)
    {
        var cells = _raw.Where(kv => kv.Key.Column != atCol).Select(kv => new KeyValuePair<CellAddress, string>(
            kv.Key.Column > atCol ? new CellAddress(kv.Key.Row, kv.Key.Column - 1) : kv.Key,
            ShiftFormulaReferences(kv.Value, rowDelta: 0, atRow: -1, colDelta: -1, atCol: atCol))).ToList();
        var styles = _styles.Where(kv => kv.Key.Column != atCol).ToDictionary(
            kv => kv.Key.Column > atCol ? new CellAddress(kv.Key.Row, kv.Key.Column - 1) : kv.Key,
            kv => kv.Value);
        LoadBulk(cells, styles);
    }

    private static readonly System.Text.RegularExpressions.Regex FormulaRefRegex = new(
        "\"(?:[^\"]|\"\")*\"|(?<![A-Za-z0-9_])(\\$?)([A-Za-z]{1,3})(\\$?)([1-9][0-9]*)(?!\\s*\\()(?![A-Za-z0-9_])",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string ShiftFormulaReferences(string raw, int rowDelta, int atRow, int colDelta, int atCol)
    {
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith('='))
            return raw;

        return FormulaRefRegex.Replace(raw, match =>
        {
            if (!match.Groups[2].Success)
                return match.Value; // Quoted string literal

            var colAbs = match.Groups[1].Value;
            var colLetters = match.Groups[2].Value.ToUpperInvariant();
            var rowAbs = match.Groups[3].Value;
            var rowDigits = match.Groups[4].Value;
            if (!CellAddress.TryParse(colLetters + rowDigits, out var addr))
                return match.Value;

            var newRow = addr.Row;
            var newCol = addr.Column;

            if (rowDelta < 0 && addr.Row == atRow) return "#REF!";
            if (colDelta < 0 && addr.Column == atCol) return "#REF!";

            if (rowDelta > 0 && addr.Row >= atRow) newRow += rowDelta;
            else if (rowDelta < 0 && addr.Row > atRow) newRow = Math.Max(0, addr.Row + rowDelta);

            if (colDelta > 0 && addr.Column >= atCol) newCol += colDelta;
            else if (colDelta < 0 && addr.Column > atCol) newCol = Math.Max(0, addr.Column + colDelta);

            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{colAbs}{CellAddress.ColumnToLetters(newCol)}{rowAbs}{newRow + 1}");
        });
    }

    public void SortByColumns(int primaryColumn, bool primaryAscending, int? secondaryColumn, bool secondaryAscending, bool hasHeader = true)
    {
        var (maxRow, maxCol) = GetUsedBounds();
        var startRow = hasHeader ? 1 : 0;
        if (maxRow <= startRow) return;

        var rows = new List<int>();
        for (var r = startRow; r <= maxRow; r++)
        {
            var hasData = false;
            for (var c = 0; c <= maxCol; c++)
                if (!string.IsNullOrEmpty(GetRaw(new CellAddress(r, c)))) { hasData = true; break; }
            if (hasData) rows.Add(r);
        }

        int CompareVals(int rA, int rB, int col, bool asc)
        {
            var a = GetValue(new CellAddress(rA, col));
            var b = GetValue(new CellAddress(rB, col));
            int cmp = (a.IsNumber && b.IsNumber)
                ? a.Number.CompareTo(b.Number)
                : string.Compare(a.FormatDisplay(), b.FormatDisplay(), StringComparison.OrdinalIgnoreCase);
            return asc ? cmp : -cmp;
        }

        rows.Sort((a, b) =>
        {
            var primary = CompareVals(a, b, primaryColumn, primaryAscending);
            if (primary != 0 || secondaryColumn is null) return primary;
            return CompareVals(a, b, secondaryColumn.Value, secondaryAscending);
        });

        var newCells = new List<KeyValuePair<CellAddress, string>>();
        var newStyles = new Dictionary<CellAddress, CellStyle>();
        for (var r = 0; r < startRow; r++)
        {
            for (var c = 0; c <= maxCol; c++)
            {
                var orig = new CellAddress(r, c);
                var raw = GetRaw(orig);
                if (!string.IsNullOrEmpty(raw)) newCells.Add(new(orig, raw));
                var st = GetStyle(orig);
                if (!st.IsDefault) newStyles[orig] = st;
            }
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var srcR = rows[i];
            var dstR = startRow + i;
            for (var c = 0; c <= maxCol; c++)
            {
                var src = new CellAddress(srcR, c);
                var dst = new CellAddress(dstR, c);
                var raw = GetRaw(src);
                if (!string.IsNullOrEmpty(raw)) newCells.Add(new(dst, raw));
                var st = GetStyle(src);
                if (!st.IsDefault) newStyles[dst] = st;
            }
        }
        LoadBulk(newCells, newStyles);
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
                    var ast = FormulaParser.Parse(ExpandNamedRanges(trimmed));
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
                    var ast = FormulaParser.Parse(ExpandNamedRanges(raw));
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
            _values[address] = FormulaEvaluator.Evaluate(ast, GetValue, ExternalSheetLookup);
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
