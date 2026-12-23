using System.Globalization;
using System.Text;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Formula;

/// <summary>
/// Evaluates a parsed <see cref="FormulaExpr"/> AST against a cell lookup function.
/// Supports 65+ Excel-compatible functions including XLOOKUP, SUMIFS/COUNTIFS/AVERAGEIFS,
/// IFS/SWITCH, STDEV/RANK/PERCENTILE, date math (YEAR/MONTH/DAY/EOMONTH/DATEDIF), TEXTJOIN, and cross-sheet ranges.
/// </summary>
public static class FormulaEvaluator
{
    public static CellValue Evaluate(
        FormulaExpr expr,
        Func<CellAddress, CellValue> lookup,
        Func<string, CellAddress, CellValue>? sheetLookup = null)
    {
        return expr switch
        {
            NumberExpr n => CellValue.FromNumber(n.Value),
            StringExpr s => CellValue.FromText(s.Value),
            BoolExpr b => CellValue.FromBoolean(b.Value),
            CellRefExpr c => lookup(c.Address),
            SheetCellRefExpr sc => sheetLookup is not null ? sheetLookup(sc.SheetName, sc.Address) : CellValue.FromError("#REF!"),
            RangeExpr or SheetRangeExpr => CellValue.FromError("#VALUE!"),
            UnaryExpr u => EvalUnary(u, lookup, sheetLookup),
            BinaryExpr b => EvalBinary(b, lookup, sheetLookup),
            CallExpr call => EvalCall(call, lookup, sheetLookup),
            _ => CellValue.FromError("#ERROR!")
        };
    }

    private static CellValue EvalUnary(UnaryExpr u, Func<CellAddress, CellValue> lookup, Func<string, CellAddress, CellValue>? sheetLookup)
    {
        var val = Evaluate(u.Operand, lookup, sheetLookup);
        if (val.IsError) return val;
        if (!val.TryAsNumber(out var n)) return CellValue.FromError("#VALUE!");
        return u.Operator == "-" ? CellValue.FromNumber(-n) : CellValue.FromNumber(n);
    }

    private static CellValue EvalBinary(BinaryExpr b, Func<CellAddress, CellValue> lookup, Func<string, CellAddress, CellValue>? sheetLookup)
    {
        var left = Evaluate(b.Left, lookup, sheetLookup);
        if (left.IsError) return left;
        var right = Evaluate(b.Right, lookup, sheetLookup);
        if (right.IsError) return right;

        switch (b.Operator)
        {
            case "+":
            case "-":
            case "*":
            case "/":
            case "^":
                if (!left.TryAsNumber(out var ln) || !right.TryAsNumber(out var rn))
                    return CellValue.FromError("#VALUE!");
                return b.Operator switch
                {
                    "+" => CellValue.FromNumber(ln + rn),
                    "-" => CellValue.FromNumber(ln - rn),
                    "*" => CellValue.FromNumber(ln * rn),
                    "/" => Math.Abs(rn) < 1e-15 ? CellValue.FromError("#DIV/0!") : CellValue.FromNumber(ln / rn),
                    "^" => CellValue.FromNumber(Math.Pow(ln, rn)),
                    _ => CellValue.FromError("#ERROR!")
                };

            case "&":
                return CellValue.FromText(left.FormatDisplay() + right.FormatDisplay());

            case "=": return CellValue.FromBoolean(CompareValues(left, right) == 0);
            case "<>": return CellValue.FromBoolean(CompareValues(left, right) != 0);
            case "<": return CellValue.FromBoolean(CompareValues(left, right) < 0);
            case "<=": return CellValue.FromBoolean(CompareValues(left, right) <= 0);
            case ">": return CellValue.FromBoolean(CompareValues(left, right) > 0);
            case ">=": return CellValue.FromBoolean(CompareValues(left, right) >= 0);
            default: return CellValue.FromError("#ERROR!");
        }
    }

    private static CellValue EvalCall(CallExpr call, Func<CellAddress, CellValue> lookup, Func<string, CellAddress, CellValue>? sheetLookup)
    {
        var fn = call.FunctionName.ToUpperInvariant();
        if (fn == "IF")
        {
            if (call.Arguments.Count is < 2 or > 3)
                return CellValue.FromError("#VALUE!");
            var cond = Evaluate(call.Arguments[0], lookup, sheetLookup);
            if (cond.IsError) return cond;
            if (IsTruthy(cond)) return Evaluate(call.Arguments[1], lookup, sheetLookup);
            return call.Arguments.Count == 3 ? Evaluate(call.Arguments[2], lookup, sheetLookup) : CellValue.FromBoolean(false);
        }

        if (fn == "IFS")
        {
            if (call.Arguments.Count < 2 || call.Arguments.Count % 2 != 0)
                return CellValue.FromError("#VALUE!");
            for (var i = 0; i < call.Arguments.Count; i += 2)
            {
                var cond = Evaluate(call.Arguments[i], lookup, sheetLookup);
                if (cond.IsError) return cond;
                if (IsTruthy(cond))
                    return Evaluate(call.Arguments[i + 1], lookup, sheetLookup);
            }
            return CellValue.FromError("#N/A");
        }

        if (fn == "SWITCH")
        {
            if (call.Arguments.Count < 3) return CellValue.FromError("#VALUE!");
            var target = Evaluate(call.Arguments[0], lookup, sheetLookup);
            if (target.IsError) return target;
            var i = 1;
            while (i + 1 < call.Arguments.Count)
            {
                var cand = Evaluate(call.Arguments[i], lookup, sheetLookup);
                if (cand.IsError) return cand;
                if (CompareValues(target, cand) == 0)
                    return Evaluate(call.Arguments[i + 1], lookup, sheetLookup);
                i += 2;
            }
            return i < call.Arguments.Count ? Evaluate(call.Arguments[i], lookup, sheetLookup) : CellValue.FromError("#N/A");
        }

        if (fn == "IFERROR")
        {
            if (call.Arguments.Count != 2) return CellValue.FromError("#VALUE!");
            var primary = Evaluate(call.Arguments[0], lookup, sheetLookup);
            return primary.IsError ? Evaluate(call.Arguments[1], lookup, sheetLookup) : primary;
        }

        var prev = _activeSheetLookup;
        _activeSheetLookup = sheetLookup;
        try
        {
            return EvalCallCore(fn, call, lookup);
        }
        finally
        {
            _activeSheetLookup = prev;
        }
    }

    private static bool IsTruthy(CellValue v) => v.Kind switch
    {
        CellValueKind.Boolean => v.Boolean,
        CellValueKind.Number => Math.Abs(v.Number) > 1e-15,
        _ => false
    };

    [ThreadStatic]
    private static Func<string, CellAddress, CellValue>? _activeSheetLookup;

    private static CellValue EvalCallCore(string fn, CallExpr call, Func<CellAddress, CellValue> lookup)
    {
        return fn switch
        {
            "SUM" => EvalAggregate(call.Arguments, lookup, nums => nums.Sum()),
            "AVG" or "AVERAGE" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? double.NaN : nums.Average(), emptyError: "#DIV/0!"),
            "MEDIAN" => EvalMedian(call.Arguments, lookup),
            "STDEV" or "STDEV.S" => EvalStdev(call.Arguments, lookup, isVariance: false),
            "VAR" or "VAR.S" => EvalStdev(call.Arguments, lookup, isVariance: true),
            "RANK" => EvalRank(call.Arguments, lookup),
            "PERCENTILE" or "PERCENTILE.INC" => EvalPercentile(call.Arguments, lookup),
            "MIN" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? 0 : nums.Min()),
            "MAX" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? 0 : nums.Max()),
            "LARGE" => EvalRankK(call.Arguments, lookup, largest: true),
            "SMALL" => EvalRankK(call.Arguments, lookup, largest: false),
            "COUNT" => EvalCount(call.Arguments, lookup, numbersOnly: true),
            "COUNTA" => EvalCount(call.Arguments, lookup, numbersOnly: false),
            "COUNTIF" => EvalCountIf(call.Arguments, lookup),
            "COUNTIFS" => EvalCountIfs(call.Arguments, lookup),
            "SUMIF" => EvalSumIf(call.Arguments, lookup, average: false),
            "SUMIFS" => EvalSumIfs(call.Arguments, lookup, average: false),
            "AVERAGEIF" => EvalSumIf(call.Arguments, lookup, average: true),
            "AVERAGEIFS" => EvalSumIfs(call.Arguments, lookup, average: true),
            "AND" => EvalLogical(call.Arguments, lookup, requireAll: true),
            "OR" => EvalLogical(call.Arguments, lookup, requireAll: false),
            "NOT" => EvalNot(call.Arguments, lookup),
            "ABS" => EvalUnaryMath(call.Arguments, lookup, Math.Abs),
            "SIGN" => EvalUnaryMath(call.Arguments, lookup, x => Math.Sign(x)),
            "SQRT" => EvalUnaryMath(call.Arguments, lookup, Math.Sqrt),
            "INT" => EvalUnaryMath(call.Arguments, lookup, Math.Floor),
            "EXP" => EvalUnaryMath(call.Arguments, lookup, Math.Exp),
            "LN" => EvalUnaryMath(call.Arguments, lookup, x => x <= 0 ? double.NaN : Math.Log(x)),
            "LOG10" => EvalUnaryMath(call.Arguments, lookup, x => x <= 0 ? double.NaN : Math.Log10(x)),
            "FLOOR" => EvalFloorCeil(call.Arguments, lookup, Math.Floor),
            "CEILING" => EvalFloorCeil(call.Arguments, lookup, Math.Ceiling),
            "PI" => CellValue.FromNumber(Math.PI),
            "TODAY" => CellValue.FromText(DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            "NOW" => CellValue.FromText(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            "DATE" => EvalDate(call.Arguments, lookup),
            "YEAR" => EvalDatePart(call.Arguments, lookup, d => d.Year),
            "MONTH" => EvalDatePart(call.Arguments, lookup, d => d.Month),
            "DAY" => EvalDatePart(call.Arguments, lookup, d => d.Day),
            "EOMONTH" => EvalEoMonth(call.Arguments, lookup),
            "DATEDIF" => EvalDateDif(call.Arguments, lookup),
            "XLOOKUP" => EvalXLookup(call.Arguments, lookup),
            "VLOOKUP" => EvalVLookup(call.Arguments, lookup),
            "INDEX" => EvalIndex(call.Arguments, lookup),
            "MATCH" => EvalMatch(call.Arguments, lookup),
            "UNIQUE" => EvalUnique(call.Arguments, lookup),
            "FILTER" => EvalFilter(call.Arguments, lookup),
            "POWER" => EvalBinaryMath(call.Arguments, lookup, Math.Pow, nanError: "#NUM!"),
            "MOD" => EvalBinaryMath(call.Arguments, lookup, (a, b) => Math.Abs(b) < 1e-15 ? double.NaN : a - b * Math.Floor(a / b), nanError: "#DIV/0!"),
            "ROUND" => EvalRound(call.Arguments, lookup, mode: 0),
            "ROUNDUP" => EvalRound(call.Arguments, lookup, mode: 1),
            "ROUNDDOWN" => EvalRound(call.Arguments, lookup, mode: -1),
            "LEN" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromNumber(s.Length)),
            "UPPER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.ToUpperInvariant())),
            "LOWER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.ToLowerInvariant())),
            "TRIM" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.Trim())),
            "PROPER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant()))),
            "LEFT" => EvalLeftRight(call.Arguments, lookup, fromLeft: true),
            "RIGHT" => EvalLeftRight(call.Arguments, lookup, fromLeft: false),
            "MID" => EvalMid(call.Arguments, lookup),
            "SUBSTITUTE" => EvalSubstitute(call.Arguments, lookup),
            "FIND" => EvalFind(call.Arguments, lookup),
            "CONCAT" => EvalConcat(call.Arguments, lookup),
            "TEXTJOIN" => EvalTextJoin(call.Arguments, lookup),
            "TEXT" => EvalTextFormat(call.Arguments, lookup),
            "VALUE" => EvalValue(call.Arguments, lookup),
            "REPT" => EvalRept(call.Arguments, lookup),
            _ => CellValue.FromError("#NAME?")
        };
    }

    private static CellValue EvalAggregate(
        IReadOnlyList<FormulaExpr> args,
        Func<CellAddress, CellValue> lookup,
        Func<List<double>, double> reducer,
        string? emptyError = null)
    {
        var nums = new List<double>();
        foreach (var val in FlattenArgs(args, lookup))
        {
            if (val.IsError) return val;
            if (val.IsNumber) nums.Add(val.Number);
        }

        if (nums.Count == 0 && emptyError is not null)
            return CellValue.FromError(emptyError);

        return CellValue.FromNumber(reducer(nums));
    }

    private static CellValue EvalStdev(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool isVariance)
    {
        var nums = new List<double>();
        foreach (var v in FlattenArgs(args, lookup))
        {
            if (v.IsError) return v;
            if (v.IsNumber) nums.Add(v.Number);
        }
        if (nums.Count < 2) return CellValue.FromError("#DIV/0!");
        var mean = nums.Average();
        var sumSq = nums.Sum(x => (x - mean) * (x - mean));
        var variance = sumSq / (nums.Count - 1);
        return CellValue.FromNumber(isVariance ? variance : Math.Sqrt(variance));
    }

    private static CellValue EvalRank(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3) return CellValue.FromError("#VALUE!");
        var target = Evaluate(args[0], lookup, _activeSheetLookup); if (target.IsError) return target;
        if (!target.TryAsNumber(out var num)) return CellValue.FromError("#VALUE!");
        var asc = false;
        if (args.Count == 3)
        {
            var o = Evaluate(args[2], lookup, _activeSheetLookup); if (o.IsError) return o;
            if (o.TryAsNumber(out var on)) asc = Math.Abs(on) > 1e-12;
        }
        var nums = new List<double>();
        foreach (var v in FlattenArgs([args[1]], lookup))
        {
            if (v.IsError) return v;
            if (v.IsNumber) nums.Add(v.Number);
        }
        nums.Sort();
        if (!asc) nums.Reverse();
        var idx = nums.FindIndex(x => Math.Abs(x - num) < 1e-12);
        return idx < 0 ? CellValue.FromError("#N/A") : CellValue.FromNumber(idx + 1);
    }

    private static CellValue EvalPercentile(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var kv = Evaluate(args[1], lookup, _activeSheetLookup); if (kv.IsError) return kv;
        if (!kv.TryAsNumber(out var k) || k < 0 || k > 1) return CellValue.FromError("#NUM!");
        var nums = new List<double>();
        foreach (var v in FlattenArgs([args[0]], lookup))
        {
            if (v.IsError) return v;
            if (v.IsNumber) nums.Add(v.Number);
        }
        if (nums.Count == 0) return CellValue.FromError("#NUM!");
        nums.Sort();
        var pos = k * (nums.Count - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        var frac = pos - lo;
        return CellValue.FromNumber(nums[lo] + (nums[hi] - nums[lo]) * frac);
    }

    private static CellValue EvalCount(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool numbersOnly)
    {
        var count = 0;
        foreach (var val in FlattenArgs(args, lookup))
        {
            if (numbersOnly ? val.IsNumber : val.Kind != CellValueKind.Empty)
                count++;
        }
        return CellValue.FromNumber(count);
    }

    private static CellValue EvalUnaryMath(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, Func<double, double> fn)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var val = Evaluate(args[0], lookup, _activeSheetLookup);
        if (val.IsError) return val;
        if (!val.TryAsNumber(out var n)) return CellValue.FromError("#VALUE!");
        var res = fn(n);
        return double.IsNaN(res) || double.IsInfinity(res) ? CellValue.FromError("#NUM!") : CellValue.FromNumber(res);
    }

    private static CellValue EvalRound(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, int mode)
    {
        if (args.Count is < 1 or > 2) return CellValue.FromError("#VALUE!");
        var val = Evaluate(args[0], lookup, _activeSheetLookup);
        if (val.IsError) return val;
        if (!val.TryAsNumber(out var n)) return CellValue.FromError("#VALUE!");
        var digits = 0;
        if (args.Count == 2)
        {
            var d = Evaluate(args[1], lookup, _activeSheetLookup);
            if (d.IsError) return d;
            if (!d.TryAsNumber(out var dn)) return CellValue.FromError("#VALUE!");
            digits = Math.Clamp((int)Math.Round(dn), -10, 15);
        }
        var factor = Math.Pow(10, digits);
        var scaled = n * factor;
        var rounded = mode switch
        {
            1 => scaled >= 0 ? Math.Ceiling(scaled) : Math.Floor(scaled),
            -1 => Math.Truncate(scaled),
            _ => Math.Round(scaled, MidpointRounding.AwayFromZero)
        };
        return CellValue.FromNumber(rounded / factor);
    }

    private static CellValue EvalTextFn(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, Func<string, CellValue> fn)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var val = Evaluate(args[0], lookup, _activeSheetLookup);
        if (val.IsError) return val;
        return fn(val.FormatDisplay());
    }

    private static CellValue EvalConcat(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        var sb = new StringBuilder();
        foreach (var val in FlattenArgs(args, lookup))
        {
            if (val.IsError) return val;
            sb.Append(val.FormatDisplay());
        }
        return CellValue.FromText(sb.ToString());
    }

    private static CellValue EvalTextJoin(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count < 3) return CellValue.FromError("#VALUE!");
        var delimVal = Evaluate(args[0], lookup, _activeSheetLookup); if (delimVal.IsError) return delimVal;
        var ignoreVal = Evaluate(args[1], lookup, _activeSheetLookup); if (ignoreVal.IsError) return ignoreVal;
        var delim = delimVal.FormatDisplay();
        var ignoreEmpty = IsTruthy(ignoreVal);
        var parts = new List<string>();
        foreach (var v in FlattenArgs(args.Skip(2).ToList(), lookup))
        {
            if (v.IsError) return v;
            var s = v.FormatDisplay();
            if (ignoreEmpty && string.IsNullOrEmpty(s)) continue;
            parts.Add(s);
        }
        return CellValue.FromText(string.Join(delim, parts));
    }

    private static CellValue EvalTextFormat(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup, _activeSheetLookup); if (v.IsError) return v;
        var fmtVal = Evaluate(args[1], lookup, _activeSheetLookup); if (fmtVal.IsError) return fmtVal;
        var fmt = fmtVal.FormatDisplay();
        if (v.IsNumber)
        {
            try { return CellValue.FromText(v.Number.ToString(fmt, CultureInfo.InvariantCulture)); }
            catch { return CellValue.FromText(v.FormatDisplay()); }
        }
        if (TryParseDate(v, out var dt))
        {
            try { return CellValue.FromText(dt.ToString(fmt, CultureInfo.InvariantCulture)); }
            catch { return CellValue.FromText(v.FormatDisplay()); }
        }
        return CellValue.FromText(v.FormatDisplay());
    }

    private static CellValue EvalValue(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup, _activeSheetLookup); if (v.IsError) return v;
        if (v.IsNumber) return v;
        var clean = v.FormatDisplay().Trim().Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal);
        if (clean.EndsWith('%') && double.TryParse(clean[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var pct))
            return CellValue.FromNumber(pct / 100.0);
        return double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            ? CellValue.FromNumber(num)
            : CellValue.FromError("#VALUE!");
    }

    private static CellValue EvalRept(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var t = Evaluate(args[0], lookup, _activeSheetLookup); if (t.IsError) return t;
        var n = Evaluate(args[1], lookup, _activeSheetLookup); if (n.IsError) return n;
        if (!n.TryAsNumber(out var cnt) || cnt < 0) return CellValue.FromError("#VALUE!");
        var times = Math.Min(1000, (int)Math.Floor(cnt));
        var sb = new StringBuilder();
        var s = t.FormatDisplay();
        for (var i = 0; i < times; i++) sb.Append(s);
        return CellValue.FromText(sb.ToString());
    }

    private static IEnumerable<CellValue> FlattenArgs(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        var ext = _activeSheetLookup;
        foreach (var arg in args)
        {
            if (arg is RangeExpr range)
            {
                foreach (var cell in range.Range.Expand())
                    yield return lookup(cell);
            }
            else if (arg is SheetRangeExpr sr)
            {
                if (ext is null)
                {
                    yield return CellValue.FromError("#REF!");
                }
                else
                {
                    foreach (var cell in sr.Range.Expand())
                        yield return ext(sr.SheetName, cell);
                }
            }
            else
            {
                yield return Evaluate(arg, lookup, ext);
            }
        }
    }

    private static bool TryResolveRange(
        FormulaExpr expr,
        Func<CellAddress, CellValue> localLookup,
        out CellRange range,
        out Func<CellAddress, CellValue> resolvedLookup)
    {
        if (expr is RangeExpr r)
        {
            range = r.Range.Normalize();
            resolvedLookup = localLookup;
            return true;
        }
        if (expr is SheetRangeExpr sr && _activeSheetLookup is { } ext)
        {
            range = sr.Range.Normalize();
            var sheet = sr.SheetName;
            resolvedLookup = a => ext(sheet, a);
            return true;
        }
        range = default;
        resolvedLookup = localLookup;
        return false;
    }

    private static int CompareValues(CellValue a, CellValue b)
    {
        if (a.Kind == CellValueKind.Empty && b.Kind == CellValueKind.Empty)
            return 0;

        if (a.Kind == CellValueKind.Empty)
        {
            return b.Kind switch
            {
                CellValueKind.Number => 0.0.CompareTo(b.Number),
                CellValueKind.Boolean => false.CompareTo(b.Boolean),
                CellValueKind.Text => string.Compare(string.Empty, b.Text, StringComparison.OrdinalIgnoreCase),
                _ => -1
            };
        }

        if (b.Kind == CellValueKind.Empty)
            return -CompareValues(b, a);

        if (a.Kind == b.Kind)
        {
            return a.Kind switch
            {
                CellValueKind.Number => a.Number.CompareTo(b.Number),
                CellValueKind.Boolean => a.Boolean.CompareTo(b.Boolean),
                _ => string.Compare(a.FormatDisplay(), b.FormatDisplay(), StringComparison.OrdinalIgnoreCase)
            };
        }

        static int TypeRank(CellValueKind k) => k switch
        {
            CellValueKind.Number => 0,
            CellValueKind.Text => 1,
            CellValueKind.Boolean => 2,
            _ => 3
        };
        return TypeRank(a.Kind).CompareTo(TypeRank(b.Kind));
    }

    private static CellValue EvalBinaryMath(
        IReadOnlyList<FormulaExpr> args,
        Func<CellAddress, CellValue> lookup,
        Func<double, double, double> fn,
        string nanError = "#DIV/0!")
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var a = Evaluate(args[0], lookup, _activeSheetLookup); if (a.IsError) return a;
        var b = Evaluate(args[1], lookup, _activeSheetLookup); if (b.IsError) return b;
        if (!a.TryAsNumber(out var an) || !b.TryAsNumber(out var bn)) return CellValue.FromError("#VALUE!");
        var res = fn(an, bn);
        return double.IsNaN(res) || double.IsInfinity(res) ? CellValue.FromError(nanError) : CellValue.FromNumber(res);
    }

    private static CellValue EvalMedian(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        var nums = new List<double>();
        foreach (var v in FlattenArgs(args, lookup))
        {
            if (v.IsError) return v;
            if (v.IsNumber) nums.Add(v.Number);
        }
        nums.Sort();
        if (nums.Count == 0) return CellValue.FromError("#NUM!");
        var mid = nums.Count / 2;
        return CellValue.FromNumber(nums.Count % 2 == 1 ? nums[mid] : (nums[mid - 1] + nums[mid]) / 2.0);
    }

    private static CellValue EvalRankK(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool largest)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var kVal = Evaluate(args[1], lookup, _activeSheetLookup); if (kVal.IsError) return kVal;
        if (!kVal.TryAsNumber(out var kd)) return CellValue.FromError("#VALUE!");
        var k = (int)Math.Round(kd);
        var nums = new List<double>();
        foreach (var v in FlattenArgs([args[0]], lookup))
        {
            if (v.IsError) return v;
            if (v.IsNumber) nums.Add(v.Number);
        }
        nums.Sort();
        if (largest) nums.Reverse();
        return k >= 1 && k <= nums.Count ? CellValue.FromNumber(nums[k - 1]) : CellValue.FromError("#NUM!");
    }

    private static CellValue EvalLogical(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool requireAll)
    {
        if (args.Count == 0) return CellValue.FromError("#VALUE!");
        foreach (var v in FlattenArgs(args, lookup))
        {
            if (v.IsError) return v;
            var truthy = IsTruthy(v);
            if (requireAll && !truthy) return CellValue.FromBoolean(false);
            if (!requireAll && truthy) return CellValue.FromBoolean(true);
        }
        return CellValue.FromBoolean(requireAll);
    }

    private static CellValue EvalFloorCeil(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, Func<double, double> op)
    {
        if (args.Count == 1) return EvalUnaryMath(args, lookup, op);
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup, _activeSheetLookup); if (v.IsError) return v;
        var s = Evaluate(args[1], lookup, _activeSheetLookup); if (s.IsError) return s;
        if (!v.TryAsNumber(out var num) || !s.TryAsNumber(out var sig)) return CellValue.FromError("#VALUE!");
        if (Math.Abs(sig) < 1e-15) return CellValue.FromNumber(0);
        return CellValue.FromNumber(op(num / sig) * sig);
    }

    private static CellValue EvalNot(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup, _activeSheetLookup); if (v.IsError) return v;
        return CellValue.FromBoolean(!IsTruthy(v));
    }

    private static bool MatchesCriteria(CellValue candidate, string criteria)
    {
        if (criteria.StartsWith(">=", StringComparison.Ordinal) && double.TryParse(criteria[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out var gte))
            return candidate.IsNumber && candidate.Number >= gte;
        if (criteria.StartsWith("<=", StringComparison.Ordinal) && double.TryParse(criteria[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out var lte))
            return candidate.IsNumber && candidate.Number <= lte;
        if (criteria.StartsWith("<>", StringComparison.Ordinal))
            return !string.Equals(candidate.FormatDisplay(), criteria[2..], StringComparison.OrdinalIgnoreCase);
        if (criteria.StartsWith('>') && double.TryParse(criteria[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var gt))
            return candidate.IsNumber && candidate.Number > gt;
        if (criteria.StartsWith('<') && double.TryParse(criteria[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out var lt))
            return candidate.IsNumber && candidate.Number < lt;
        var eqTarget = criteria.StartsWith('=') ? criteria[1..] : criteria;
        if (double.TryParse(eqTarget, NumberStyles.Float, CultureInfo.InvariantCulture, out var eqNum))
            return candidate.IsNumber && Math.Abs(candidate.Number - eqNum) < 1e-12;
        return string.Equals(candidate.FormatDisplay(), eqTarget, StringComparison.OrdinalIgnoreCase);
    }

    private static CellValue EvalCountIf(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var crit = Evaluate(args[1], lookup, _activeSheetLookup); if (crit.IsError) return crit;
        var critStr = crit.FormatDisplay();
        var count = FlattenArgs([args[0]], lookup).Count(v => MatchesCriteria(v, critStr));
        return CellValue.FromNumber(count);
    }

    private static CellValue EvalCountIfs(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count < 2 || args.Count % 2 != 0) return CellValue.FromError("#VALUE!");
        var pairs = new List<(List<CellValue> Values, string Criteria)>();
        for (var i = 0; i < args.Count; i += 2)
        {
            var crit = Evaluate(args[i + 1], lookup, _activeSheetLookup); if (crit.IsError) return crit;
            pairs.Add((FlattenArgs([args[i]], lookup).ToList(), crit.FormatDisplay()));
        }
        var len = pairs.Min(p => p.Values.Count);
        var count = 0;
        for (var idx = 0; idx < len; idx++)
        {
            if (pairs.All(p => MatchesCriteria(p.Values[idx], p.Criteria)))
                count++;
        }
        return CellValue.FromNumber(count);
    }

    private static CellValue EvalSumIf(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool average)
    {
        if (args.Count is < 2 or > 3) return CellValue.FromError("#VALUE!");
        var crit = Evaluate(args[1], lookup, _activeSheetLookup); if (crit.IsError) return crit;
        var critStr = crit.FormatDisplay();
        var rangeVals = FlattenArgs([args[0]], lookup).ToList();
        var sumVals = args.Count == 3 ? FlattenArgs([args[2]], lookup).ToList() : rangeVals;
        double sum = 0; int count = 0;
        for (var i = 0; i < Math.Min(rangeVals.Count, sumVals.Count); i++)
        {
            if (MatchesCriteria(rangeVals[i], critStr) && sumVals[i].IsNumber)
            {
                sum += sumVals[i].Number;
                count++;
            }
        }
        return average ? (count == 0 ? CellValue.FromError("#DIV/0!") : CellValue.FromNumber(sum / count)) : CellValue.FromNumber(sum);
    }

    private static CellValue EvalSumIfs(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool average)
    {
        if (args.Count < 3 || (args.Count - 1) % 2 != 0) return CellValue.FromError("#VALUE!");
        var targetVals = FlattenArgs([args[0]], lookup).ToList();
        var pairs = new List<(List<CellValue> Values, string Criteria)>();
        for (var i = 1; i < args.Count; i += 2)
        {
            var crit = Evaluate(args[i + 1], lookup, _activeSheetLookup); if (crit.IsError) return crit;
            pairs.Add((FlattenArgs([args[i]], lookup).ToList(), crit.FormatDisplay()));
        }
        var len = Math.Min(targetVals.Count, pairs.Min(p => p.Values.Count));
        double sum = 0; int count = 0;
        for (var idx = 0; idx < len; idx++)
        {
            if (targetVals[idx].IsNumber && pairs.All(p => MatchesCriteria(p.Values[idx], p.Criteria)))
            {
                sum += targetVals[idx].Number;
                count++;
            }
        }
        return average ? (count == 0 ? CellValue.FromError("#DIV/0!") : CellValue.FromNumber(sum / count)) : CellValue.FromNumber(sum);
    }

    private static CellValue EvalLeftRight(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool fromLeft)
    {
        if (args.Count is < 1 or > 2) return CellValue.FromError("#VALUE!");
        var s = Evaluate(args[0], lookup, _activeSheetLookup); if (s.IsError) return s;
        var text = s.FormatDisplay();
        var count = 1;
        if (args.Count == 2)
        {
            var n = Evaluate(args[1], lookup, _activeSheetLookup); if (n.IsError) return n;
            if (!n.TryAsNumber(out var nd)) return CellValue.FromError("#VALUE!");
            count = Math.Max(0, (int)Math.Round(nd));
        }
        if (count >= text.Length) return CellValue.FromText(text);
        return CellValue.FromText(fromLeft ? text[..count] : text[^count..]);
    }

    private static CellValue EvalMid(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 3) return CellValue.FromError("#VALUE!");
        var s = Evaluate(args[0], lookup, _activeSheetLookup); if (s.IsError) return s;
        var st = Evaluate(args[1], lookup, _activeSheetLookup); if (st.IsError) return st;
        var ln = Evaluate(args[2], lookup, _activeSheetLookup); if (ln.IsError) return ln;
        if (!st.TryAsNumber(out var sd) || !ln.TryAsNumber(out var ld)) return CellValue.FromError("#VALUE!");
        var text = s.FormatDisplay();
        var startIdx = Math.Max(0, (int)Math.Round(sd) - 1);
        var length = Math.Max(0, (int)Math.Round(ld));
        if (startIdx >= text.Length || length == 0) return CellValue.Empty;
        return CellValue.FromText(text.Substring(startIdx, Math.Min(length, text.Length - startIdx)));
    }

    private static CellValue EvalSubstitute(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 3) return CellValue.FromError("#VALUE!");
        var s = Evaluate(args[0], lookup, _activeSheetLookup); if (s.IsError) return s;
        var o = Evaluate(args[1], lookup, _activeSheetLookup); if (o.IsError) return o;
        var n = Evaluate(args[2], lookup, _activeSheetLookup); if (n.IsError) return n;
        var oldStr = o.FormatDisplay();
        return string.IsNullOrEmpty(oldStr) ? s : CellValue.FromText(s.FormatDisplay().Replace(oldStr, n.FormatDisplay(), StringComparison.Ordinal));
    }

    private static CellValue EvalFind(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3) return CellValue.FromError("#VALUE!");
        var needle = Evaluate(args[0], lookup, _activeSheetLookup); if (needle.IsError) return needle;
        var hay = Evaluate(args[1], lookup, _activeSheetLookup); if (hay.IsError) return hay;
        var startIdx = 0;
        if (args.Count == 3)
        {
            var st = Evaluate(args[2], lookup, _activeSheetLookup); if (st.IsError) return st;
            if (!st.TryAsNumber(out var sd)) return CellValue.FromError("#VALUE!");
            startIdx = Math.Max(0, (int)Math.Round(sd) - 1);
        }
        var hayStr = hay.FormatDisplay();
        if (startIdx > hayStr.Length) return CellValue.FromError("#VALUE!");
        var idx = hayStr.IndexOf(needle.FormatDisplay(), startIdx, StringComparison.Ordinal);
        return idx < 0 ? CellValue.FromError("#VALUE!") : CellValue.FromNumber(idx + 1);
    }

    private static bool TryParseDate(CellValue v, out DateTime dt)
    {
        if (v.IsNumber && v.Number is >= 1 and <= 2958465)
        {
            try { dt = new DateTime(1899, 12, 30).AddDays(v.Number); return true; }
            catch { /* ignore */ }
        }
        return DateTime.TryParse(v.FormatDisplay(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt);
    }

    private static CellValue EvalDate(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 3) return CellValue.FromError("#VALUE!");
        var y = Evaluate(args[0], lookup, _activeSheetLookup); var m = Evaluate(args[1], lookup, _activeSheetLookup); var d = Evaluate(args[2], lookup, _activeSheetLookup);
        if (y.IsError) return y; if (m.IsError) return m; if (d.IsError) return d;
        if (!y.TryAsNumber(out var yn) || !m.TryAsNumber(out var mn) || !d.TryAsNumber(out var dn)) return CellValue.FromError("#VALUE!");
        try
        {
            var dt = new DateTime((int)yn, 1, 1).AddMonths((int)mn - 1).AddDays((int)dn - 1);
            return CellValue.FromText(dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        catch { return CellValue.FromError("#NUM!"); }
    }

    private static CellValue EvalDatePart(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, Func<DateTime, int> selector)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup, _activeSheetLookup); if (v.IsError) return v;
        return TryParseDate(v, out var dt) ? CellValue.FromNumber(selector(dt)) : CellValue.FromError("#VALUE!");
    }

    private static CellValue EvalEoMonth(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup, _activeSheetLookup); if (v.IsError) return v;
        var m = Evaluate(args[1], lookup, _activeSheetLookup); if (m.IsError) return m;
        if (!TryParseDate(v, out var dt) || !m.TryAsNumber(out var months)) return CellValue.FromError("#VALUE!");
        var target = dt.AddMonths((int)Math.Truncate(months));
        var lastDay = new DateTime(target.Year, target.Month, DateTime.DaysInMonth(target.Year, target.Month));
        return CellValue.FromText(lastDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static CellValue EvalDateDif(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 3) return CellValue.FromError("#VALUE!");
        var s = Evaluate(args[0], lookup, _activeSheetLookup); if (s.IsError) return s;
        var e = Evaluate(args[1], lookup, _activeSheetLookup); if (e.IsError) return e;
        var u = Evaluate(args[2], lookup, _activeSheetLookup); if (u.IsError) return u;
        if (!TryParseDate(s, out var d1) || !TryParseDate(e, out var d2)) return CellValue.FromError("#VALUE!");
        if (d2 < d1) return CellValue.FromError("#NUM!");
        var unit = u.FormatDisplay().Trim().ToUpperInvariant();
        return unit switch
        {
            "D" => CellValue.FromNumber((d2 - d1).Days),
            "M" => CellValue.FromNumber((d2.Year - d1.Year) * 12 + d2.Month - d1.Month - (d2.Day < d1.Day ? 1 : 0)),
            "Y" => CellValue.FromNumber(d2.Year - d1.Year - (d2.Month < d1.Month || (d2.Month == d1.Month && d2.Day < d1.Day) ? 1 : 0)),
            _ => CellValue.FromError("#NUM!")
        };
    }

    private static CellValue EvalXLookup(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 3 or > 4) return CellValue.FromError("#VALUE!");
        var key = Evaluate(args[0], lookup, _activeSheetLookup); if (key.IsError) return key;
        var lookupVals = FlattenArgs([args[1]], lookup).ToList();
        var returnVals = FlattenArgs([args[2]], lookup).ToList();
        var keyStr = key.FormatDisplay();
        var len = Math.Min(lookupVals.Count, returnVals.Count);
        for (var i = 0; i < len; i++)
        {
            var cand = lookupVals[i];
            var match = key.IsNumber && cand.IsNumber
                ? Math.Abs(key.Number - cand.Number) < 1e-12
                : string.Equals(cand.FormatDisplay(), keyStr, StringComparison.OrdinalIgnoreCase);
            if (match) return returnVals[i];
        }
        return args.Count == 4 ? Evaluate(args[3], lookup, _activeSheetLookup) : CellValue.FromError("#N/A");
    }

    private static CellValue EvalVLookup(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 3 or > 4 || !TryResolveRange(args[1], lookup, out var range, out var rLookup))
            return CellValue.FromError("#VALUE!");
        var key = Evaluate(args[0], lookup, _activeSheetLookup); if (key.IsError) return key;
        var colIdxVal = Evaluate(args[2], lookup, _activeSheetLookup); if (colIdxVal.IsError) return colIdxVal;
        if (!colIdxVal.TryAsNumber(out var colIdxD)) return CellValue.FromError("#VALUE!");
        var colIdx = (int)Math.Round(colIdxD);
        if (colIdx < 1 || range.Start.Column + colIdx - 1 > range.End.Column) return CellValue.FromError("#REF!");

        var keyStr = key.FormatDisplay();
        for (var r = range.Start.Row; r <= range.End.Row; r++)
        {
            var cand = rLookup(new CellAddress(r, range.Start.Column));
            var match = key.IsNumber && cand.IsNumber
                ? Math.Abs(key.Number - cand.Number) < 1e-12
                : string.Equals(cand.FormatDisplay(), keyStr, StringComparison.OrdinalIgnoreCase);
            if (match)
                return rLookup(new CellAddress(r, range.Start.Column + colIdx - 1));
        }
        return CellValue.FromError("#N/A");
    }

    private static CellValue EvalIndex(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3 || !TryResolveRange(args[0], lookup, out var range, out var rLookup))
            return CellValue.FromError("#VALUE!");
        var rowVal = Evaluate(args[1], lookup, _activeSheetLookup); if (rowVal.IsError) return rowVal;
        if (!rowVal.TryAsNumber(out var rd)) return CellValue.FromError("#VALUE!");
        var cd = 1.0;
        if (args.Count == 3)
        {
            var colVal = Evaluate(args[2], lookup, _activeSheetLookup); if (colVal.IsError) return colVal;
            if (!colVal.TryAsNumber(out cd)) return CellValue.FromError("#VALUE!");
        }
        var tr = range.Start.Row + (int)Math.Round(rd) - 1;
        var tc = range.Start.Column + (int)Math.Round(cd) - 1;
        if (tr < range.Start.Row || tr > range.End.Row || tc < range.Start.Column || tc > range.End.Column)
            return CellValue.FromError("#REF!");
        return rLookup(new CellAddress(tr, tc));
    }

    private static CellValue EvalMatch(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3 || !TryResolveRange(args[1], lookup, out var range, out var rLookup))
            return CellValue.FromError("#VALUE!");
        var key = Evaluate(args[0], lookup, _activeSheetLookup); if (key.IsError) return key;
        var keyStr = key.FormatDisplay();
        var pos = 1;
        foreach (var addr in range.Expand())
        {
            var cand = rLookup(addr);
            var match = key.IsNumber && cand.IsNumber
                ? Math.Abs(key.Number - cand.Number) < 1e-12
                : string.Equals(cand.FormatDisplay(), keyStr, StringComparison.OrdinalIgnoreCase);
            if (match) return CellValue.FromNumber(pos);
            pos++;
        }
        return CellValue.FromError("#N/A");
    }

    private static CellValue EvalUnique(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var v in FlattenArgs(args, lookup))
        {
            if (v.IsError) return v;
            var s = v.FormatDisplay();
            if (!string.IsNullOrWhiteSpace(s) && seen.Add(s))
                list.Add(s);
        }
        return CellValue.FromText(string.Join(", ", list));
    }

    private static CellValue EvalFilter(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3) return CellValue.FromError("#VALUE!");
        var vals = FlattenArgs([args[0]], lookup).ToList();
        var inc = FlattenArgs([args[1]], lookup).ToList();
        var kept = new List<string>();
        for (var i = 0; i < Math.Min(vals.Count, inc.Count); i++)
        {
            if (IsTruthy(inc[i]))
                kept.Add(vals[i].FormatDisplay());
        }
        if (kept.Count == 0)
            return args.Count == 3 ? Evaluate(args[2], lookup, _activeSheetLookup) : CellValue.FromError("#CALC!");
        return CellValue.FromText(string.Join(", ", kept));
    }
}
