using System.Text;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Formula;

/// <summary>
/// Evaluates a parsed <see cref="FormulaExpr"/> AST against a cell lookup function.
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
            var isTrue = cond.Kind switch
            {
                CellValueKind.Boolean => cond.Boolean,
                CellValueKind.Number => Math.Abs(cond.Number) > 1e-15,
                _ => false
            };
            if (isTrue) return Evaluate(call.Arguments[1], lookup, sheetLookup);
            return call.Arguments.Count == 3 ? Evaluate(call.Arguments[2], lookup, sheetLookup) : CellValue.FromBoolean(false);
        }

        if (fn == "IFERROR")
        {
            if (call.Arguments.Count != 2) return CellValue.FromError("#VALUE!");
            var primary = Evaluate(call.Arguments[0], lookup, sheetLookup);
            return primary.IsError ? Evaluate(call.Arguments[1], lookup, sheetLookup) : primary;
        }

        // Bind sheetLookup into a scoped evaluator for aggregate/scalar helpers
        _activeSheetLookup = sheetLookup;
        try
        {
            return EvalCallCore(fn, call, lookup);
        }
        finally
        {
            _activeSheetLookup = null;
        }
    }

    [ThreadStatic]
    private static Func<string, CellAddress, CellValue>? _activeSheetLookup;

    private static CellValue EvalCallCore(string fn, CallExpr call, Func<CellAddress, CellValue> lookup)
    {
        return fn switch
        {
            "SUM" => EvalAggregate(call.Arguments, lookup, nums => nums.Sum()),
            "AVG" or "AVERAGE" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? double.NaN : nums.Average(), emptyError: "#DIV/0!"),
            "MEDIAN" => EvalMedian(call.Arguments, lookup),
            "MIN" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? 0 : nums.Min()),
            "MAX" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? 0 : nums.Max()),
            "LARGE" => EvalRankK(call.Arguments, lookup, largest: true),
            "SMALL" => EvalRankK(call.Arguments, lookup, largest: false),
            "COUNT" => EvalCount(call.Arguments, lookup, numbersOnly: true),
            "COUNTA" => EvalCount(call.Arguments, lookup, numbersOnly: false),
            "COUNTIF" => EvalCountIf(call.Arguments, lookup),
            "SUMIF" => EvalSumIf(call.Arguments, lookup, average: false),
            "AVERAGEIF" => EvalSumIf(call.Arguments, lookup, average: true),
            "AND" => EvalLogical(call.Arguments, lookup, requireAll: true),
            "OR" => EvalLogical(call.Arguments, lookup, requireAll: false),
            "NOT" => EvalNot(call.Arguments, lookup),
            "ABS" => EvalUnaryMath(call.Arguments, lookup, Math.Abs),
            "SQRT" => EvalUnaryMath(call.Arguments, lookup, Math.Sqrt),
            "FLOOR" => EvalFloorCeil(call.Arguments, lookup, Math.Floor),
            "CEILING" => EvalFloorCeil(call.Arguments, lookup, Math.Ceiling),
            "PI" => CellValue.FromNumber(Math.PI),
            "TODAY" => CellValue.FromText(DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
            "NOW" => CellValue.FromText(DateTime.Now.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)),
            "DATE" => EvalDate(call.Arguments, lookup),
            "VLOOKUP" => EvalVLookup(call.Arguments, lookup),
            "INDEX" => EvalIndex(call.Arguments, lookup),
            "MATCH" => EvalMatch(call.Arguments, lookup),
            "POWER" => EvalBinaryMath(call.Arguments, lookup, Math.Pow, nanError: "#NUM!"),
            "MOD" => EvalBinaryMath(call.Arguments, lookup, (a, b) => Math.Abs(b) < 1e-15 ? double.NaN : a - b * Math.Floor(a / b), nanError: "#DIV/0!"),
            "ROUND" => EvalRound(call.Arguments, lookup),
            "LEN" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromNumber(s.Length)),
            "UPPER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.ToUpperInvariant())),
            "LOWER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.ToLowerInvariant())),
            "TRIM" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.Trim())),
            "PROPER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant()))),
            "LEFT" => EvalLeftRight(call.Arguments, lookup, fromLeft: true),
            "RIGHT" => EvalLeftRight(call.Arguments, lookup, fromLeft: false),
            "MID" => EvalMid(call.Arguments, lookup),
            "SUBSTITUTE" => EvalSubstitute(call.Arguments, lookup),
            "FIND" => EvalFind(call.Arguments, lookup),
            "CONCAT" => EvalConcat(call.Arguments, lookup),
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
        var val = Evaluate(args[0], lookup);
        if (val.IsError) return val;
        if (!val.TryAsNumber(out var n)) return CellValue.FromError("#VALUE!");
        var res = fn(n);
        return double.IsNaN(res) || double.IsInfinity(res) ? CellValue.FromError("#NUM!") : CellValue.FromNumber(res);
    }

    private static CellValue EvalRound(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 1 or > 2) return CellValue.FromError("#VALUE!");
        var val = Evaluate(args[0], lookup);
        if (val.IsError) return val;
        if (!val.TryAsNumber(out var n)) return CellValue.FromError("#VALUE!");
        var digits = 0;
        if (args.Count == 2)
        {
            var d = Evaluate(args[1], lookup);
            if (d.IsError) return d;
            if (!d.TryAsNumber(out var dn)) return CellValue.FromError("#VALUE!");
            digits = Math.Clamp((int)Math.Round(dn), 0, 15);
        }
        return CellValue.FromNumber(Math.Round(n, digits, MidpointRounding.AwayFromZero));
    }

    private static CellValue EvalTextFn(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, Func<string, CellValue> fn)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var val = Evaluate(args[0], lookup);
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
        var a = Evaluate(args[0], lookup); if (a.IsError) return a;
        var b = Evaluate(args[1], lookup); if (b.IsError) return b;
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
        var kVal = Evaluate(args[1], lookup); if (kVal.IsError) return kVal;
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
            var truthy = v.Kind == CellValueKind.Boolean ? v.Boolean : v.Kind == CellValueKind.Number && Math.Abs(v.Number) > 1e-15;
            if (requireAll && !truthy) return CellValue.FromBoolean(false);
            if (!requireAll && truthy) return CellValue.FromBoolean(true);
        }
        return CellValue.FromBoolean(requireAll);
    }

    private static CellValue EvalFloorCeil(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, Func<double, double> op)
    {
        if (args.Count == 1) return EvalUnaryMath(args, lookup, op);
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup); if (v.IsError) return v;
        var s = Evaluate(args[1], lookup); if (s.IsError) return s;
        if (!v.TryAsNumber(out var num) || !s.TryAsNumber(out var sig)) return CellValue.FromError("#VALUE!");
        if (Math.Abs(sig) < 1e-15) return CellValue.FromNumber(0);
        return CellValue.FromNumber(op(num / sig) * sig);
    }

    private static CellValue EvalNot(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 1) return CellValue.FromError("#VALUE!");
        var v = Evaluate(args[0], lookup); if (v.IsError) return v;
        var truthy = v.Kind == CellValueKind.Boolean ? v.Boolean : v.Kind == CellValueKind.Number && Math.Abs(v.Number) > 1e-15;
        return CellValue.FromBoolean(!truthy);
    }

    private static bool MatchesCriteria(CellValue candidate, string criteria)
    {
        if (criteria.StartsWith(">=", StringComparison.Ordinal) && double.TryParse(criteria[2..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gte))
            return candidate.IsNumber && candidate.Number >= gte;
        if (criteria.StartsWith("<=", StringComparison.Ordinal) && double.TryParse(criteria[2..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lte))
            return candidate.IsNumber && candidate.Number <= lte;
        if (criteria.StartsWith("<>", StringComparison.Ordinal))
            return !string.Equals(candidate.FormatDisplay(), criteria[2..], StringComparison.OrdinalIgnoreCase);
        if (criteria.StartsWith('>') && double.TryParse(criteria[1..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gt))
            return candidate.IsNumber && candidate.Number > gt;
        if (criteria.StartsWith('<') && double.TryParse(criteria[1..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lt))
            return candidate.IsNumber && candidate.Number < lt;
        var eqTarget = criteria.StartsWith('=') ? criteria[1..] : criteria;
        if (double.TryParse(eqTarget, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var eqNum))
            return candidate.IsNumber && Math.Abs(candidate.Number - eqNum) < 1e-12;
        return string.Equals(candidate.FormatDisplay(), eqTarget, StringComparison.OrdinalIgnoreCase);
    }

    private static CellValue EvalCountIf(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var crit = Evaluate(args[1], lookup); if (crit.IsError) return crit;
        var critStr = crit.FormatDisplay();
        var count = FlattenArgs([args[0]], lookup).Count(v => MatchesCriteria(v, critStr));
        return CellValue.FromNumber(count);
    }

    private static CellValue EvalSumIf(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool average)
    {
        if (args.Count is < 2 or > 3) return CellValue.FromError("#VALUE!");
        var crit = Evaluate(args[1], lookup); if (crit.IsError) return crit;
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

    private static CellValue EvalLeftRight(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup, bool fromLeft)
    {
        if (args.Count is < 1 or > 2) return CellValue.FromError("#VALUE!");
        var s = Evaluate(args[0], lookup); if (s.IsError) return s;
        var text = s.FormatDisplay();
        var count = 1;
        if (args.Count == 2)
        {
            var n = Evaluate(args[1], lookup); if (n.IsError) return n;
            if (!n.TryAsNumber(out var nd)) return CellValue.FromError("#VALUE!");
            count = Math.Max(0, (int)Math.Round(nd));
        }
        if (count >= text.Length) return CellValue.FromText(text);
        return CellValue.FromText(fromLeft ? text[..count] : text[^count..]);
    }

    private static CellValue EvalMid(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 3) return CellValue.FromError("#VALUE!");
        var s = Evaluate(args[0], lookup); if (s.IsError) return s;
        var st = Evaluate(args[1], lookup); if (st.IsError) return st;
        var ln = Evaluate(args[2], lookup); if (ln.IsError) return ln;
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
        var s = Evaluate(args[0], lookup); if (s.IsError) return s;
        var o = Evaluate(args[1], lookup); if (o.IsError) return o;
        var n = Evaluate(args[2], lookup); if (n.IsError) return n;
        var oldStr = o.FormatDisplay();
        return string.IsNullOrEmpty(oldStr) ? s : CellValue.FromText(s.FormatDisplay().Replace(oldStr, n.FormatDisplay(), StringComparison.Ordinal));
    }

    private static CellValue EvalFind(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 2) return CellValue.FromError("#VALUE!");
        var needle = Evaluate(args[0], lookup); if (needle.IsError) return needle;
        var hay = Evaluate(args[1], lookup); if (hay.IsError) return hay;
        var idx = hay.FormatDisplay().IndexOf(needle.FormatDisplay(), StringComparison.Ordinal);
        return idx < 0 ? CellValue.FromError("#VALUE!") : CellValue.FromNumber(idx + 1);
    }

    private static CellValue EvalDate(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count != 3) return CellValue.FromError("#VALUE!");
        var y = Evaluate(args[0], lookup); var m = Evaluate(args[1], lookup); var d = Evaluate(args[2], lookup);
        if (y.IsError) return y; if (m.IsError) return m; if (d.IsError) return d;
        if (!y.TryAsNumber(out var yn) || !m.TryAsNumber(out var mn) || !d.TryAsNumber(out var dn)) return CellValue.FromError("#VALUE!");
        try
        {
            var dt = new DateTime((int)yn, 1, 1).AddMonths((int)mn - 1).AddDays((int)dn - 1);
            return CellValue.FromText(dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }
        catch { return CellValue.FromError("#NUM!"); }
    }

    private static CellValue EvalVLookup(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 3 or > 4 || args[1] is not RangeExpr range) return CellValue.FromError("#VALUE!");
        var key = Evaluate(args[0], lookup); if (key.IsError) return key;
        var colIdxVal = Evaluate(args[2], lookup); if (colIdxVal.IsError) return colIdxVal;
        if (!colIdxVal.TryAsNumber(out var colIdxD)) return CellValue.FromError("#VALUE!");
        var colIdx = (int)Math.Round(colIdxD);
        var r0 = Math.Min(range.Range.Start.Row, range.Range.End.Row);
        var r1 = Math.Max(range.Range.Start.Row, range.Range.End.Row);
        var c0 = Math.Min(range.Range.Start.Column, range.Range.End.Column);
        var c1 = Math.Max(range.Range.Start.Column, range.Range.End.Column);
        if (colIdx < 1 || c0 + colIdx - 1 > c1) return CellValue.FromError("#REF!");

        var keyStr = key.FormatDisplay();
        for (var r = r0; r <= r1; r++)
        {
            var cand = lookup(new CellAddress(r, c0));
            var match = key.IsNumber && cand.IsNumber
                ? Math.Abs(key.Number - cand.Number) < 1e-12
                : string.Equals(cand.FormatDisplay(), keyStr, StringComparison.OrdinalIgnoreCase);
            if (match)
                return lookup(new CellAddress(r, c0 + colIdx - 1));
        }
        return CellValue.FromError("#N/A");
    }

    private static CellValue EvalIndex(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3 || args[0] is not RangeExpr range) return CellValue.FromError("#VALUE!");
        var rowVal = Evaluate(args[1], lookup); if (rowVal.IsError) return rowVal;
        if (!rowVal.TryAsNumber(out var rd)) return CellValue.FromError("#VALUE!");
        var cd = 1.0;
        if (args.Count == 3)
        {
            var colVal = Evaluate(args[2], lookup); if (colVal.IsError) return colVal;
            if (!colVal.TryAsNumber(out cd)) return CellValue.FromError("#VALUE!");
        }
        var r0 = Math.Min(range.Range.Start.Row, range.Range.End.Row);
        var r1 = Math.Max(range.Range.Start.Row, range.Range.End.Row);
        var c0 = Math.Min(range.Range.Start.Column, range.Range.End.Column);
        var c1 = Math.Max(range.Range.Start.Column, range.Range.End.Column);
        var tr = r0 + (int)Math.Round(rd) - 1;
        var tc = c0 + (int)Math.Round(cd) - 1;
        if (tr < r0 || tr > r1 || tc < c0 || tc > c1) return CellValue.FromError("#REF!");
        return lookup(new CellAddress(tr, tc));
    }

    private static CellValue EvalMatch(IReadOnlyList<FormulaExpr> args, Func<CellAddress, CellValue> lookup)
    {
        if (args.Count is < 2 or > 3 || args[1] is not RangeExpr range) return CellValue.FromError("#VALUE!");
        var key = Evaluate(args[0], lookup); if (key.IsError) return key;
        var keyStr = key.FormatDisplay();
        var pos = 1;
        foreach (var addr in range.Range.Expand())
        {
            var cand = lookup(addr);
            var match = key.IsNumber && cand.IsNumber
                ? Math.Abs(key.Number - cand.Number) < 1e-12
                : string.Equals(cand.FormatDisplay(), keyStr, StringComparison.OrdinalIgnoreCase);
            if (match) return CellValue.FromNumber(pos);
            pos++;
        }
        return CellValue.FromError("#N/A");
    }
}
