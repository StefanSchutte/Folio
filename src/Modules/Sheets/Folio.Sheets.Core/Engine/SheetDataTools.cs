using System.Globalization;
using System.Text.RegularExpressions;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Engine;

/// <summary>
/// High-value Excel-class data utilities: AutoFill (series &amp; formula shifting),
/// Flash Fill (pattern inference from user examples), Remove Duplicates, Text-to-Columns,
/// and repeatable Data Cleaner transforms.
/// </summary>
public static class SheetDataTools
{
    private static readonly string[] MonthsShort = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] MonthsLong = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly string[] DaysShort = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private static readonly string[] DaysLong = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    private static readonly Regex TrailingIntRegex = new(@"^(.*?)(\d+)$", RegexOptions.Compiled);
    private static readonly Regex AutoFillRefRegex = new(
        "\"(?:[^\"]|\"\")*\"|(?<![A-Za-z0-9_])(\\$?)([A-Za-z]{1,3})(\\$?)([1-9][0-9]*)(?!\\s*\\()(?![A-Za-z0-9_])",
        RegexOptions.Compiled);

    /// <summary>
    /// Computes cell updates for dragging the fill handle from <paramref name="sourceRange"/> across <paramref name="targetRange"/>.
    /// Automatically shifts relative formulas (preserving $ locks), extends numeric progressions, month/day cycles, and trailing-number labels.
    /// </summary>
    public static Dictionary<CellAddress, string> ComputeAutoFill(SheetModel model, CellRange sourceRange, CellRange targetRange)
    {
        var src = sourceRange.Normalize();
        var dst = targetRange.Normalize();
        var updates = new Dictionary<CellAddress, string>();

        var srcRows = src.End.Row - src.Start.Row + 1;
        var srcCols = src.End.Column - src.Start.Column + 1;

        var fillVertical = dst.End.Row > src.End.Row || dst.Start.Row < src.Start.Row;
        if (fillVertical)
        {
            for (var c = src.Start.Column; c <= src.End.Column; c++)
            {
                var colSrcRaw = new List<string>(srcRows);
                for (var r = src.Start.Row; r <= src.End.Row; r++)
                    colSrcRaw.Add(model.GetRaw(new CellAddress(r, c)));

                for (var r = dst.Start.Row; r <= dst.End.Row; r++)
                {
                    if (r >= src.Start.Row && r <= src.End.Row) continue;
                    var step = r > src.End.Row ? r - src.Start.Row : r - src.Start.Row;
                    var val = ComputeFilledValue(colSrcRaw, step, rowDelta: r - src.Start.Row, colDelta: 0);
                    updates[new CellAddress(r, c)] = val;
                }
            }
        }
        else
        {
            for (var r = src.Start.Row; r <= src.End.Row; r++)
            {
                var rowSrcRaw = new List<string>(srcCols);
                for (var c = src.Start.Column; c <= src.End.Column; c++)
                    rowSrcRaw.Add(model.GetRaw(new CellAddress(r, c)));

                for (var c = dst.Start.Column; c <= dst.End.Column; c++)
                {
                    if (c >= src.Start.Column && c <= src.End.Column) continue;
                    var step = c - src.Start.Column;
                    var val = ComputeFilledValue(rowSrcRaw, step, rowDelta: 0, colDelta: c - src.Start.Column);
                    updates[new CellAddress(r, c)] = val;
                }
            }
        }

        return updates;
    }

    private static string ComputeFilledValue(List<string> srcRaw, int targetOffsetFromStart, int rowDelta, int colDelta)
    {
        if (srcRaw.Count == 0) return string.Empty;
        var baseIdx = ((targetOffsetFromStart % srcRaw.Count) + srcRaw.Count) % srcRaw.Count;
        var template = srcRaw[baseIdx];

        // 1. Formulas: shift relative refs from base cell
        if (template.StartsWith('='))
        {
            var dr = rowDelta != 0 ? targetOffsetFromStart - baseIdx : 0;
            var dc = colDelta != 0 ? targetOffsetFromStart - baseIdx : 0;
            return ShiftFormulaForFill(template, dr, dc);
        }

        // 2. Numeric linear progression (when 2+ source numbers, or single number incremented by 1 if dragging)
        var nums = new List<double>();
        var allNums = true;
        foreach (var s in srcRaw)
        {
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
                nums.Add(n);
            else { allNums = false; break; }
        }
        if (allNums && nums.Count >= 2)
        {
            var diff = (nums[^1] - nums[0]) / (nums.Count - 1);
            var projected = nums[0] + diff * targetOffsetFromStart;
            return projected.ToString("G15", CultureInfo.InvariantCulture);
        }

        // 3. Built-in cyclical lists (Months / Weekdays)
        foreach (var cycle in new[] { MonthsShort, MonthsLong, DaysShort, DaysLong })
        {
            var idx0 = Array.FindIndex(cycle, m => string.Equals(m, srcRaw[0].Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx0 >= 0)
            {
                var stepSize = 1;
                if (srcRaw.Count >= 2)
                {
                    var idx1 = Array.FindIndex(cycle, m => string.Equals(m, srcRaw[1].Trim(), StringComparison.OrdinalIgnoreCase));
                    if (idx1 >= 0) stepSize = ((idx1 - idx0) % cycle.Length + cycle.Length) % cycle.Length;
                }
                var targetIdx = ((idx0 + stepSize * targetOffsetFromStart) % cycle.Length + cycle.Length) % cycle.Length;
                return cycle[targetIdx];
            }
        }

        // 4. Trailing integer pattern (e.g., "Q1" -> "Q2", "Item 10" -> "Item 11")
        var m0 = TrailingIntRegex.Match(srcRaw[0]);
        if (m0.Success && int.TryParse(m0.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var startInt))
        {
            var prefix = m0.Groups[1].Value;
            var stepInt = 1;
            if (srcRaw.Count >= 2)
            {
                var m1 = TrailingIntRegex.Match(srcRaw[1]);
                if (m1.Success && m1.Groups[1].Value == prefix &&
                    int.TryParse(m1.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var secondInt))
                {
                    stepInt = secondInt - startInt;
                }
            }
            var val = startInt + stepInt * targetOffsetFromStart;
            return string.Create(CultureInfo.InvariantCulture, $"{prefix}{val}");
        }

        return template;
    }

    public static string ShiftFormulaForFill(string raw, int rowDelta, int colDelta)
    {
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith('=')) return raw;
        return AutoFillRefRegex.Replace(raw, match =>
        {
            if (!match.Groups[2].Success) return match.Value; // inside string literal
            var colAbs = match.Groups[1].Value;
            var colLetters = match.Groups[2].Value.ToUpperInvariant();
            var rowAbs = match.Groups[3].Value;
            var rowDigits = match.Groups[4].Value;
            if (!CellAddress.TryParse(colLetters + rowDigits, out var addr)) return match.Value;

            var newCol = colAbs == "$" ? addr.Column : Math.Max(0, addr.Column + colDelta);
            var newRow = rowAbs == "$" ? addr.Row : Math.Max(0, addr.Row + rowDelta);
            return string.Create(CultureInfo.InvariantCulture,
                $"{colAbs}{CellAddress.ColumnToLetters(newCol)}{rowAbs}{newRow + 1}");
        });
    }

    /// <summary>
    /// Infers a text transformation from the user's first example in <paramref name="targetCol"/>
    /// relative to the left adjacent column(s) and fills remaining empty rows down to <paramref name="maxRow"/>.
    /// </summary>
    public static Dictionary<CellAddress, string> ComputeFlashFill(SheetModel model, int targetCol, int startRow, int maxRow)
    {
        var updates = new Dictionary<CellAddress, string>();
        if (targetCol <= 0 || maxRow < startRow) return updates;

        var srcCol = targetCol - 1;
        var prevCol = targetCol >= 2 ? targetCol - 2 : -1;

        // Find the first row with a non-empty example in targetCol
        var exRow = -1;
        string exOut = string.Empty;
        string exSrc = string.Empty;
        string exPrev = string.Empty;
        for (var r = startRow; r <= maxRow; r++)
        {
            var o = model.GetValue(new CellAddress(r, targetCol)).FormatDisplay();
            var s = model.GetValue(new CellAddress(r, srcCol)).FormatDisplay();
            if (!string.IsNullOrWhiteSpace(o) && !string.IsNullOrWhiteSpace(s))
            {
                exRow = r;
                exOut = o;
                exSrc = s;
                exPrev = prevCol >= 0 ? model.GetValue(new CellAddress(r, prevCol)).FormatDisplay() : string.Empty;
                break;
            }
        }
        if (exRow < 0) return updates;

        Func<string, string, string?>? rule = InferTransform(exPrev, exSrc, exOut);
        if (rule is null) return updates;

        for (var r = startRow; r <= maxRow; r++)
        {
            if (r == exRow) continue;
            if (!string.IsNullOrWhiteSpace(model.GetRaw(new CellAddress(r, targetCol)))) continue;
            var s = model.GetValue(new CellAddress(r, srcCol)).FormatDisplay();
            var p = prevCol >= 0 ? model.GetValue(new CellAddress(r, prevCol)).FormatDisplay() : string.Empty;
            if (string.IsNullOrWhiteSpace(s) && string.IsNullOrWhiteSpace(p)) continue;
            var projected = rule(p, s);
            if (!string.IsNullOrEmpty(projected))
                updates[new CellAddress(r, targetCol)] = projected;
        }
        return updates;
    }

    private static Func<string, string, string?>? InferTransform(string prev, string src, string output)
    {
        var sTrim = src.Trim();
        var oTrim = output.Trim();

        // Case transforms
        if (string.Equals(oTrim, sTrim.ToUpperInvariant(), StringComparison.Ordinal) && oTrim != sTrim)
            return (_, s) => s.Trim().ToUpperInvariant();
        if (string.Equals(oTrim, sTrim.ToLowerInvariant(), StringComparison.Ordinal) && oTrim != sTrim)
            return (_, s) => s.Trim().ToLowerInvariant();
        var title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(sTrim.ToLowerInvariant());
        if (string.Equals(oTrim, title, StringComparison.Ordinal) && oTrim != sTrim)
            return (_, s) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Trim().ToLowerInvariant());

        // Delimiter token extraction (space, comma, @, -, /, _)
        foreach (var sep in new[] { ' ', '@', '-', '_', '/', ',' })
        {
            var parts = sTrim.Split(sep, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                if (string.Equals(oTrim, parts[0], StringComparison.Ordinal))
                    return (_, s) => s.Trim().Split(sep, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (string.Equals(oTrim, parts[^1], StringComparison.Ordinal))
                    return (_, s) => s.Trim().Split(sep, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            }
        }

        // Two-column join (prev + delim + src)
        if (!string.IsNullOrWhiteSpace(prev))
        {
            var pTrim = prev.Trim();
            foreach (var join in new[] { " ", ", ", "-", "_", " / " })
            {
                if (string.Equals(oTrim, pTrim + join + sTrim, StringComparison.Ordinal))
                    return (p, s) => p.Trim() + join + s.Trim();
                if (string.Equals(oTrim, sTrim + join + pTrim, StringComparison.Ordinal))
                    return (p, s) => s.Trim() + join + p.Trim();
            }
        }

        // Prefix / Suffix wrap around src
        var idx = output.IndexOf(sTrim, StringComparison.Ordinal);
        if (idx >= 0 && sTrim.Length > 0)
        {
            var pre = output[..idx];
            var suf = output[(idx + sTrim.Length)..];
            return (_, s) => pre + s.Trim() + suf;
        }

        return null;
    }

    public static int RemoveDuplicates(SheetModel model, int keyColumn, bool hasHeader = true)
    {
        var (maxRow, maxCol) = model.GetUsedBounds();
        var startRow = hasHeader ? 1 : 0;
        if (maxRow < startRow) return 0;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keptRows = new List<int>();
        var removed = 0;

        for (var r = 0; r < startRow; r++) keptRows.Add(r);
        for (var r = startRow; r <= maxRow; r++)
        {
            var key = model.GetValue(new CellAddress(r, keyColumn)).FormatDisplay().Trim();
            var anyInRow = false;
            for (var c = 0; c <= maxCol; c++)
            {
                if (!string.IsNullOrEmpty(model.GetRaw(new CellAddress(r, c)))) { anyInRow = true; break; }
            }
            if (!anyInRow) continue;
            if (seen.Add(key))
                keptRows.Add(r);
            else
                removed++;
        }

        if (removed == 0) return 0;

        var newCells = new List<KeyValuePair<CellAddress, string>>();
        var newStyles = new Dictionary<CellAddress, CellStyle>();
        for (var i = 0; i < keptRows.Count; i++)
        {
            var origR = keptRows[i];
            for (var c = 0; c <= maxCol; c++)
            {
                var origAddr = new CellAddress(origR, c);
                var destAddr = new CellAddress(i, c);
                var raw = model.GetRaw(origAddr);
                if (!string.IsNullOrEmpty(raw)) newCells.Add(new(destAddr, raw));
                var st = model.GetStyle(origAddr);
                if (!st.IsDefault) newStyles[destAddr] = st;
            }
        }
        model.LoadBulk(newCells, newStyles);
        return removed;
    }

    public static Dictionary<CellAddress, string> ComputeTextToColumns(SheetModel model, int sourceColumn, string delimiter, int startRow, int maxRow)
    {
        var updates = new Dictionary<CellAddress, string>();
        if (string.IsNullOrEmpty(delimiter)) return updates;
        for (var r = startRow; r <= maxRow; r++)
        {
            var text = model.GetValue(new CellAddress(r, sourceColumn)).FormatDisplay();
            if (string.IsNullOrEmpty(text) || !text.Contains(delimiter, StringComparison.Ordinal)) continue;
            var parts = text.Split(delimiter, StringSplitOptions.TrimEntries);
            for (var i = 0; i < parts.Length; i++)
                updates[new CellAddress(r, sourceColumn + i)] = parts[i];
        }
        return updates;
    }

    public static Dictionary<CellAddress, string> ComputeColumnClean(SheetModel model, int column, string mode, int startRow, int maxRow)
    {
        var updates = new Dictionary<CellAddress, string>();
        var lastNonEmpty = string.Empty;
        for (var r = startRow; r <= maxRow; r++)
        {
            var addr = new CellAddress(r, column);
            var raw = model.GetRaw(addr);
            if (mode == "filldown")
            {
                if (!string.IsNullOrWhiteSpace(raw)) lastNonEmpty = raw;
                else if (!string.IsNullOrEmpty(lastNonEmpty)) updates[addr] = lastNonEmpty;
                continue;
            }
            if (string.IsNullOrEmpty(raw) || raw.StartsWith('=')) continue;
            var cleaned = mode switch
            {
                "trim" => Regex.Replace(raw.Trim(), @"\s+", " "),
                "upper" => raw.Trim().ToUpperInvariant(),
                "lower" => raw.Trim().ToLowerInvariant(),
                "proper" => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(raw.Trim().ToLowerInvariant()),
                _ => raw
            };
            if (!string.Equals(cleaned, raw, StringComparison.Ordinal))
                updates[addr] = cleaned;
        }
        return updates;
    }

    /// <summary>
    /// What-If Goal Seek (Excel solver): finds the input value for <paramref name="changingCell"/>
    /// such that <paramref name="formulaCell"/> evaluates to <paramref name="targetValue"/>.
    /// </summary>
    public static (bool Converged, double Solution, double FinalValue, int Iterations) GoalSeek(
        SheetModel model,
        CellAddress formulaCell,
        double targetValue,
        CellAddress changingCell,
        int maxIterations = 80)
    {
        var origRaw = model.GetRaw(changingCell);
        double EvalAt(double x)
        {
            model.SetCellsBatch(new Dictionary<CellAddress, string>
            {
                [changingCell] = x.ToString("G15", CultureInfo.InvariantCulture)
            });
            return model.GetValue(formulaCell).TryAsNumber(out var v) ? v : double.NaN;
        }

        var x0 = model.GetValue(changingCell).TryAsNumber(out var init) ? init : 1.0;
        var f0 = EvalAt(x0) - targetValue;
        if (Math.Abs(f0) < 1e-6) return (true, x0, f0 + targetValue, 0);

        var x1 = Math.Abs(x0) > 1e-6 ? x0 * 1.1 + 1.0 : 1.0;
        var f1 = EvalAt(x1) - targetValue;

        for (var iter = 1; iter <= maxIterations; iter++)
        {
            if (double.IsNaN(f1)) break;
            if (Math.Abs(f1) < 1e-5)
                return (true, Math.Round(x1, 6), f1 + targetValue, iter);

            var denom = f1 - f0;
            double x2;
            if (Math.Abs(denom) < 1e-12)
            {
                x2 = x1 + (f1 > 0 ? -1.0 : 1.0);
            }
            else
            {
                var step = f1 * (x1 - x0) / denom;
                if (double.IsNaN(step) || double.IsInfinity(step)) break;
                x2 = x1 - Math.Clamp(step, -1e9, 1e9);
            }

            x0 = x1;
            f0 = f1;
            x1 = x2;
            f1 = EvalAt(x1) - targetValue;
        }

        if (!double.IsNaN(f1) && Math.Abs(f1) < 1e-3)
            return (true, Math.Round(x1, 6), f1 + targetValue, maxIterations);

        model.SetCellsBatch(new Dictionary<CellAddress, string> { [changingCell] = origRaw });
        return (false, init, model.GetValue(formulaCell).Number, maxIterations);
    }

    /// <summary>
    /// Formats the selected range as an Excel-style banded table with header fill, borders, and optional Total Row.
    /// </summary>
    public static int FormatAsTable(SheetModel model, CellRange range, bool addTotalRow = true)
    {
        var norm = range.Normalize();
        if (norm.End.Row <= norm.Start.Row) return 0;

        var styled = 0;
        for (var c = norm.Start.Column; c <= norm.End.Column; c++)
        {
            var hdr = new CellAddress(norm.Start.Row, c);
            var st = model.GetStyle(hdr);
            model.SetStyle(hdr, st with { Bold = true, FillColorHex = "#2563EB", TextColorHex = "#FFFFFF", BorderStyle = "bottom" });
            styled++;

            for (var r = norm.Start.Row + 1; r <= norm.End.Row; r++)
            {
                var addr = new CellAddress(r, c);
                var cellSt = model.GetStyle(addr);
                var banded = ((r - norm.Start.Row) % 2 == 0) ? "#1A2233" : null;
                model.SetStyle(addr, cellSt with { FillColorHex = banded ?? cellSt.FillColorHex, BorderStyle = "box" });
                styled++;
            }
        }

        if (addTotalRow)
        {
            var totalRow = norm.End.Row + 1;
            var updates = new Dictionary<CellAddress, string>();
            for (var c = norm.Start.Column; c <= norm.End.Column; c++)
            {
                var addr = new CellAddress(totalRow, c);
                if (c == norm.Start.Column)
                {
                    updates[addr] = "Total";
                }
                else
                {
                    var hasNums = false;
                    for (var r = norm.Start.Row + 1; r <= norm.End.Row; r++)
                    {
                        if (model.GetValue(new CellAddress(r, c)).IsNumber) { hasNums = true; break; }
                    }
                    if (hasNums)
                    {
                        var colL = CellAddress.ColumnToLetters(c);
                        updates[addr] = string.Create(CultureInfo.InvariantCulture, $"=SUM({colL}{norm.Start.Row + 2}:{colL}{norm.End.Row + 1})");
                    }
                }
                model.SetStyle(addr, model.GetStyle(addr) with { Bold = true, BorderStyle = "double" });
            }
            if (updates.Count > 0)
                model.SetCellsBatch(updates);
        }

        return styled;
    }
}
