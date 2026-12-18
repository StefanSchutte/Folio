using System.Text;
using Folio.Sheets.Core.Models;

namespace Folio.Sheets.Core.Formula;

/// <summary>
/// Evaluates a parsed <see cref="FormulaExpr"/> AST against a cell lookup function.
/// </summary>
public static class FormulaEvaluator
{
    public static CellValue Evaluate(FormulaExpr expr, Func<CellAddress, CellValue> lookup)
    {
        return expr switch
        {
            NumberExpr n => CellValue.FromNumber(n.Value),
            StringExpr s => CellValue.FromText(s.Value),
            BoolExpr b => CellValue.FromBoolean(b.Value),
            CellRefExpr c => lookup(c.Address),
            RangeExpr => CellValue.FromError("#VALUE!"),
            UnaryExpr u => EvalUnary(u, lookup),
            BinaryExpr b => EvalBinary(b, lookup),
            CallExpr call => EvalCall(call, lookup),
            _ => CellValue.FromError("#ERROR!")
        };
    }

    private static CellValue EvalUnary(UnaryExpr u, Func<CellAddress, CellValue> lookup)
    {
        var val = Evaluate(u.Operand, lookup);
        if (val.IsError) return val;
        if (!val.TryAsNumber(out var n)) return CellValue.FromError("#VALUE!");
        return u.Operator == "-" ? CellValue.FromNumber(-n) : CellValue.FromNumber(n);
    }

    private static CellValue EvalBinary(BinaryExpr b, Func<CellAddress, CellValue> lookup)
    {
        var left = Evaluate(b.Left, lookup);
        if (left.IsError) return left;
        var right = Evaluate(b.Right, lookup);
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

            case "=": return CellValue.FromBoolean(CompareValues(left, right) == 0);
            case "<>": return CellValue.FromBoolean(CompareValues(left, right) != 0);
            case "<": return CellValue.FromBoolean(CompareValues(left, right) < 0);
            case "<=": return CellValue.FromBoolean(CompareValues(left, right) <= 0);
            case ">": return CellValue.FromBoolean(CompareValues(left, right) > 0);
            case ">=": return CellValue.FromBoolean(CompareValues(left, right) >= 0);
            default: return CellValue.FromError("#ERROR!");
        }
    }

    private static CellValue EvalCall(CallExpr call, Func<CellAddress, CellValue> lookup)
    {
        var fn = call.FunctionName.ToUpperInvariant();
        if (fn == "IF")
        {
            if (call.Arguments.Count is < 2 or > 3)
                return CellValue.FromError("#VALUE!");
            var cond = Evaluate(call.Arguments[0], lookup);
            if (cond.IsError) return cond;
            var isTrue = cond.Kind switch
            {
                CellValueKind.Boolean => cond.Boolean,
                CellValueKind.Number => Math.Abs(cond.Number) > 1e-15,
                _ => false
            };
            if (isTrue) return Evaluate(call.Arguments[1], lookup);
            return call.Arguments.Count == 3 ? Evaluate(call.Arguments[2], lookup) : CellValue.FromBoolean(false);
        }

        return fn switch
        {
            "SUM" => EvalAggregate(call.Arguments, lookup, nums => nums.Sum()),
            "AVG" or "AVERAGE" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? double.NaN : nums.Average(), emptyError: "#DIV/0!"),
            "MIN" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? 0 : nums.Min()),
            "MAX" => EvalAggregate(call.Arguments, lookup, nums => nums.Count == 0 ? 0 : nums.Max()),
            "COUNT" => EvalCount(call.Arguments, lookup, numbersOnly: true),
            "COUNTA" => EvalCount(call.Arguments, lookup, numbersOnly: false),
            "ABS" => EvalUnaryMath(call.Arguments, lookup, Math.Abs),
            "SQRT" => EvalUnaryMath(call.Arguments, lookup, Math.Sqrt),
            "ROUND" => EvalRound(call.Arguments, lookup),
            "LEN" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromNumber(s.Length)),
            "UPPER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.ToUpperInvariant())),
            "LOWER" => EvalTextFn(call.Arguments, lookup, s => CellValue.FromText(s.ToLowerInvariant())),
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
        return CellValue.FromNumber(fn(n));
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
        foreach (var arg in args)
        {
            if (arg is RangeExpr range)
            {
                foreach (var cell in range.Range.Expand())
                    yield return lookup(cell);
            }
            else
            {
                yield return Evaluate(arg, lookup);
            }
        }
    }

    private static int CompareValues(CellValue a, CellValue b)
    {
        if (a.TryAsNumber(out var an) && b.TryAsNumber(out var bn))
            return an.CompareTo(bn);
        return string.Compare(a.FormatDisplay(), b.FormatDisplay(), StringComparison.OrdinalIgnoreCase);
    }
}
