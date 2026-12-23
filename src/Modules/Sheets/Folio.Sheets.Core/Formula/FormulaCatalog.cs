namespace Folio.Sheets.Core.Formula;

public sealed record FormulaCatalogEntry(string Name, string Signature, string Summary);

/// <summary>
/// Authoritative catalog of 65+ built-in Sheets functions for Formula Bar & inline autocomplete and live syntax hints.
/// </summary>
public static class FormulaCatalog
{
    public static IReadOnlyList<FormulaCatalogEntry> All { get; } =
    [
        // Aggregation & Statistics
        new("SUM", "SUM(range_or_values...)", "Adds all numbers in the specified cells or ranges."),
        new("AVERAGE", "AVERAGE(range_or_values...)", "Calculates the arithmetic mean of numeric cells."),
        new("MIN", "MIN(range_or_values...)", "Returns the smallest numeric value."),
        new("MAX", "MAX(range_or_values...)", "Returns the largest numeric value."),
        new("MEDIAN", "MEDIAN(range_or_values...)", "Returns the median of numeric values."),
        new("STDEV", "STDEV(range_or_values...)", "Estimates sample standard deviation of numbers."),
        new("VAR", "VAR(range_or_values...)", "Estimates sample variance of numeric values."),
        new("RANK", "RANK(number, range, [order])", "Returns rank of number in a range (0=desc, 1=asc)."),
        new("PERCENTILE", "PERCENTILE(range, k)", "Returns the k-th percentile (0..1) of values."),
        new("LARGE", "LARGE(range, k)", "Returns the k-th largest value in a range."),
        new("SMALL", "SMALL(range, k)", "Returns the k-th smallest value in a range."),
        new("COUNT", "COUNT(range_or_values...)", "Counts cells containing numbers."),
        new("COUNTA", "COUNTA(range_or_values...)", "Counts all non-empty cells."),
        new("COUNTIF", "COUNTIF(range, criteria)", "Counts cells matching criteria (e.g. \">100\")."),
        new("COUNTIFS", "COUNTIFS(range1, crit1, [range2, crit2...])", "Counts rows matching all criteria pairs."),
        new("SUMIF", "SUMIF(range, criteria, [sum_range])", "Sums cells matching criteria."),
        new("SUMIFS", "SUMIFS(sum_range, range1, crit1, ...)", "Sums cells matching multiple criteria pairs."),
        new("AVERAGEIF", "AVERAGEIF(range, criteria, [avg_range])", "Averages cells matching criteria."),
        new("AVERAGEIFS", "AVERAGEIFS(avg_range, range1, crit1, ...)", "Averages cells matching multiple criteria pairs."),

        // Lookup & Dynamic
        new("XLOOKUP", "XLOOKUP(lookup, lookup_range, return_range, [if_not_found])", "Modern lookup across any column or sheet."),
        new("VLOOKUP", "VLOOKUP(lookup, table_range, col_idx, [exact])", "Looks up a value in the first column of a range."),
        new("INDEX", "INDEX(range, row_num, [col_num])", "Returns the cell at the given row and column offset."),
        new("MATCH", "MATCH(lookup, range, [match_type])", "Returns the 1-based position of a value in a range."),
        new("UNIQUE", "UNIQUE(range)", "Returns distinct non-empty values from a range."),
        new("FILTER", "FILTER(range, criteria_range, [if_empty])", "Filters values where criteria_range is truthy."),

        // Logical
        new("IF", "IF(condition, value_if_true, value_if_false)", "Evaluates a condition and returns one of two values."),
        new("IFS", "IFS(cond1, val1, cond2, val2, ...)", "Checks multiple conditions in order and returns the first match."),
        new("SWITCH", "SWITCH(expr, val1, res1, ..., [default])", "Matches expression against values and returns corresponding result."),
        new("IFERROR", "IFERROR(expr, fallback)", "Returns fallback if expr evaluates to an error."),
        new("AND", "AND(cond1, cond2, ...)", "Returns TRUE if every argument is TRUE."),
        new("OR", "OR(cond1, cond2, ...)", "Returns TRUE if any argument is TRUE."),
        new("NOT", "NOT(condition)", "Inverts a boolean value."),

        // Math
        new("ROUND", "ROUND(number, digits)", "Rounds a number to a specified number of decimals."),
        new("ROUNDUP", "ROUNDUP(number, digits)", "Rounds a number up away from zero."),
        new("ROUNDDOWN", "ROUNDDOWN(number, digits)", "Rounds a number down toward zero."),
        new("INT", "INT(number)", "Rounds a number down to the nearest integer."),
        new("FLOOR", "FLOOR(number, [significance])", "Rounds a number down to the nearest multiple."),
        new("CEILING", "CEILING(number, [significance])", "Rounds a number up to the nearest multiple."),
        new("ABS", "ABS(number)", "Returns the absolute value of a number."),
        new("SIGN", "SIGN(number)", "Returns -1, 0, or 1 for negative, zero, or positive."),
        new("SQRT", "SQRT(number)", "Returns the positive square root."),
        new("POWER", "POWER(base, exponent)", "Raises base to exponent."),
        new("MOD", "MOD(number, divisor)", "Returns the remainder after division."),
        new("EXP", "EXP(number)", "Returns e raised to the power of number."),
        new("LN", "LN(number)", "Returns the natural logarithm of number."),
        new("LOG10", "LOG10(number)", "Returns the base-10 logarithm of number."),
        new("PI", "PI()", "Returns the mathematical constant pi (3.14159…)."),

        // Date & Time
        new("TODAY", "TODAY()", "Returns today's local date (YYYY-MM-DD)."),
        new("NOW", "NOW()", "Returns the current date and time."),
        new("DATE", "DATE(year, month, day)", "Creates an ISO date string."),
        new("YEAR", "YEAR(date)", "Extracts the 4-digit year from a date."),
        new("MONTH", "MONTH(date)", "Extracts the month (1-12) from a date."),
        new("DAY", "DAY(date)", "Extracts the day of month (1-31) from a date."),
        new("EOMONTH", "EOMONTH(start_date, months)", "Returns the last day of the month N months away."),
        new("DATEDIF", "DATEDIF(start_date, end_date, unit)", "Difference between dates in \"D\", \"M\", or \"Y\"."),

        // Text
        new("LEN", "LEN(text)", "Returns the number of characters in text."),
        new("UPPER", "UPPER(text)", "Converts text to uppercase."),
        new("LOWER", "LOWER(text)", "Converts text to lowercase."),
        new("TRIM", "TRIM(text)", "Removes leading, trailing, and extra spaces."),
        new("PROPER", "PROPER(text)", "Capitalizes the first letter of each word."),
        new("LEFT", "LEFT(text, [count])", "Extracts leading characters from text."),
        new("RIGHT", "RIGHT(text, [count])", "Extracts trailing characters from text."),
        new("MID", "MID(text, start, count)", "Extracts a substring starting at 1-based position."),
        new("SUBSTITUTE", "SUBSTITUTE(text, old_text, new_text)", "Replaces occurrences of old_text with new_text."),
        new("FIND", "FIND(needle, haystack, [start])", "Finds 1-based index of needle inside haystack."),
        new("CONCAT", "CONCAT(text1, text2, ...)", "Joins multiple text values together."),
        new("TEXTJOIN", "TEXTJOIN(delim, ignore_empty, values...)", "Joins text values using a delimiter."),
        new("TEXT", "TEXT(value, format)", "Formats a number or date using a format string."),
        new("VALUE", "VALUE(text)", "Converts numeric text into a number."),
        new("REPT", "REPT(text, count)", "Repeats text a specified number of times.")
    ];

    public static IReadOnlyList<FormulaCatalogEntry> MatchPrefix(string prefix, int maxResults = 6)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return [];
        return All
            .Where(e => e.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(maxResults)
            .ToList();
    }

    public static FormulaCatalogEntry? FindExact(string name)
        => All.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
}
