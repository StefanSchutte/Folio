using System.Globalization;
using System.Text;

namespace Folio.Sheets.Core.Models;

/// <summary>
/// Zero-based spreadsheet cell coordinate with A1 notation parsing and formatting.
/// </summary>
public readonly record struct CellAddress(int Row, int Column)
{
    public string ToA1() => $"{ColumnToLetters(Column)}{Row + 1}";

    public override string ToString() => ToA1();

    public static string ColumnToLetters(int column)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        var sb = new StringBuilder();
        var n = column + 1;
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + (n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    public static bool TryParse(string text, out CellAddress address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var span = text.AsSpan().Trim();
        var i = 0;
        while (i < span.Length && char.IsAsciiLetter(span[i]))
            i++;

        if (i == 0 || i == span.Length)
            return false;

        var col = 0;
        for (var c = 0; c < i; c++)
        {
            col = col * 26 + (char.ToUpperInvariant(span[c]) - 'A' + 1);
        }

        if (!int.TryParse(span[i..], NumberStyles.None, CultureInfo.InvariantCulture, out var rowOneBased) || rowOneBased <= 0)
            return false;

        address = new CellAddress(rowOneBased - 1, col - 1);
        return true;
    }
}

public readonly record struct CellRange(CellAddress Start, CellAddress End)
{
    public CellRange Normalize() => new(
        new CellAddress(Math.Min(Start.Row, End.Row), Math.Min(Start.Column, End.Column)),
        new CellAddress(Math.Max(Start.Row, End.Row), Math.Max(Start.Column, End.Column)));

    public IEnumerable<CellAddress> Expand()
    {
        var r0 = Math.Min(Start.Row, End.Row);
        var r1 = Math.Max(Start.Row, End.Row);
        var c0 = Math.Min(Start.Column, End.Column);
        var c1 = Math.Max(Start.Column, End.Column);

        for (var r = r0; r <= r1; r++)
        {
            for (var c = c0; c <= c1; c++)
            {
                yield return new CellAddress(r, c);
            }
        }
    }
}

public enum CellValueKind
{
    Empty,
    Number,
    Text,
    Boolean,
    Error
}

/// <summary>
/// Evaluated spreadsheet value.
/// </summary>
public readonly record struct CellValue
{
    public static readonly CellValue Empty = new(CellValueKind.Empty, 0, null, false);

    private CellValue(CellValueKind kind, double number, string? text, bool boolean)
    {
        Kind = kind;
        Number = number;
        Text = text;
        Boolean = boolean;
    }

    public CellValueKind Kind { get; }
    public double Number { get; }
    public string? Text { get; }
    public bool Boolean { get; }
    public bool IsError => Kind == CellValueKind.Error;
    public bool IsNumber => Kind == CellValueKind.Number;

    public static CellValue FromNumber(double value)
        => double.IsNaN(value) || double.IsInfinity(value)
            ? FromError("#NUM!")
            : new(CellValueKind.Number, value == 0 ? 0 : value, null, false);

    public static CellValue FromText(string? value)
        => value is null ? Empty : new(CellValueKind.Text, 0, value, false);

    public static CellValue FromBoolean(bool value)
        => new(CellValueKind.Boolean, 0, null, value);

    public static CellValue FromError(string code)
        => new(CellValueKind.Error, 0, code, false);

    public bool TryAsNumber(out double value)
    {
        switch (Kind)
        {
            case CellValueKind.Number:
                value = Number;
                return true;
            case CellValueKind.Empty:
                value = 0;
                return true;
            case CellValueKind.Boolean:
                value = Boolean ? 1 : 0;
                return true;
            case CellValueKind.Text when double.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    public string FormatDisplay(string? numberFormat = null, int? decimalPlaces = null) => Kind switch
    {
        CellValueKind.Empty => string.Empty,
        CellValueKind.Number => FormatNumber(Number, numberFormat, decimalPlaces),
        CellValueKind.Text => Text ?? string.Empty,
        CellValueKind.Boolean => Boolean ? "TRUE" : "FALSE",
        CellValueKind.Error => Text ?? "#ERROR!",
        _ => string.Empty
    };

    private static string FormatNumber(double n, string? fmt, int? decimalPlaces)
    {
        var dp = decimalPlaces.HasValue ? Math.Clamp(decimalPlaces.Value, 0, 8) : (int?)null;
        return fmt switch
        {
            "currency" => "$" + n.ToString(dp.HasValue ? "#,##0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "#,##0.00", CultureInfo.InvariantCulture),
            "currency_eur" => "€" + n.ToString(dp.HasValue ? "#,##0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "#,##0.00", CultureInfo.InvariantCulture),
            "currency_gbp" => "£" + n.ToString(dp.HasValue ? "#,##0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "#,##0.00", CultureInfo.InvariantCulture),
            "currency_jpy" => "¥" + n.ToString(dp.HasValue ? "#,##0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "#,##0", CultureInfo.InvariantCulture),
            "percent" => (n * 100.0).ToString(dp.HasValue ? "0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "0.0", CultureInfo.InvariantCulture) + "%",
            "decimal" => n.ToString(dp.HasValue ? "0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "0.00", CultureInfo.InvariantCulture),
            "comma" => n.ToString(dp.HasValue ? "#,##0" + (dp > 0 ? "." + new string('0', dp.Value) : "") : "#,##0", CultureInfo.InvariantCulture),
            "date" => FormatExcelSerialOrNumber(n),
            _ => dp.HasValue
                ? n.ToString("0" + (dp > 0 ? "." + new string('0', dp.Value) : ""), CultureInfo.InvariantCulture)
                : n.ToString("G12", CultureInfo.InvariantCulture)
        };
    }

    private static string FormatExcelSerialOrNumber(double n)
    {
        if (n is >= 1 and <= 2958465)
        {
            try
            {
                return new DateTime(1899, 12, 30).AddDays(n).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            catch { /* fall through */ }
        }
        return n.ToString("G12", CultureInfo.InvariantCulture);
    }
}

public enum ConditionalFormatKind
{
    LessThan,
    GreaterThan,
    ColorScale,
    Equal,
    TextContains,
    DataBar,
    IconSet
}

public enum SparklineKind
{
    Line,
    Column,
    WinLoss
}

public sealed record CellSparkline(
    string SourceRangeA1,
    SparklineKind Kind = SparklineKind.Line,
    string ColorHex = "#4F8CFF");

public enum SheetChartType
{
    Bar,
    StackedBar,
    Line,
    Area,
    Scatter,
    Pie
}

public sealed class EmbeddedSheetChart
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Title { get; set; } = "Chart";
    public SheetChartType Kind { get; set; } = SheetChartType.Bar;
    public string SourceRangeA1 { get; set; } = "A1:C5";
    public double X { get; set; } = 360;
    public double Y { get; set; } = 48;
    public double Width { get; set; } = 360;
    public double Height { get; set; } = 240;

    public EmbeddedSheetChart Clone() => new()
    {
        Id = Id,
        Title = Title,
        Kind = Kind,
        SourceRangeA1 = SourceRangeA1,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height
    };
}

public sealed record ConditionalFormatRule(
    CellRange Range,
    ConditionalFormatKind Kind,
    double Threshold,
    string FillHex,
    string? TextHex = null,
    string? TextCriteria = null)
{
    public bool Contains(CellAddress addr)
    {
        var r0 = Math.Min(Range.Start.Row, Range.End.Row);
        var r1 = Math.Max(Range.Start.Row, Range.End.Row);
        var c0 = Math.Min(Range.Start.Column, Range.End.Column);
        var c1 = Math.Max(Range.Start.Column, Range.End.Column);
        return addr.Row >= r0 && addr.Row <= r1 && addr.Column >= c0 && addr.Column <= c1;
    }
}

public sealed record CellStyle(
    bool Bold = false,
    bool Italic = false,
    string? TextColorHex = null,
    string? FillColorHex = null,
    string? Alignment = null, // "left", "center", "right"
    string? NumberFormat = null, // "currency", "percent", "decimal", "comma", "date"
    string? BorderStyle = null, // "box", "bottom", "double"
    bool Underline = false,
    bool WrapText = false,
    int? DecimalPlaces = null,
    string? BorderTop = null,    // "thin", "medium", "double"
    string? BorderRight = null,
    string? BorderBottom = null,
    string? BorderLeft = null,
    string? BorderColorHex = null)
{
    public bool HasAnyBorder =>
        BorderStyle is not null || BorderTop is not null || BorderRight is not null || BorderBottom is not null || BorderLeft is not null;

    public bool IsDefault => !Bold && !Italic && !Underline && !WrapText &&
                             TextColorHex is null && FillColorHex is null &&
                             Alignment is null && NumberFormat is null &&
                             !HasAnyBorder && BorderColorHex is null && DecimalPlaces is null;
}
