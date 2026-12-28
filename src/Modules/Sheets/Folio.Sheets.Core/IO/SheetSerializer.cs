using System.Globalization;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using Xdr = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace Folio.Sheets.Core.IO;

/// <summary>
/// Reads and atomically writes spreadsheets in Excel (.xlsx via ClosedXML),
/// RFC-4180 CSV, or formula-preserving .fsheet JSON (including styles, merges, validations, and conditional rules).
/// </summary>
public static class SheetSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed record ValidationDto(string Range, List<string> Values);
    private sealed record CondRuleDto(string Range, ConditionalFormatKind Kind, double Threshold, string FillHex, string? TextHex = null, string? TextCriteria = null);
    private sealed record SheetDto(
        string Name,
        Dictionary<string, string> Cells,
        Dictionary<string, CellStyle>? Styles = null,
        List<string>? MergedRanges = null,
        List<ValidationDto>? Validations = null,
        List<CondRuleDto>? ConditionalFormats = null,
        Dictionary<string, string>? Notes = null,
        Dictionary<string, string>? NamedRanges = null,
        string? TabColorHex = null,
        Dictionary<string, CellSparkline>? Sparklines = null,
        List<EmbeddedSheetChart>? EmbeddedCharts = null);
    private sealed record WorkbookDto(List<SheetDto> Sheets);

    public static SheetModel Load(string filePath) => LoadWorkbook(filePath)[0];

    public static List<SheetModel> LoadWorkbook(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase))
            return LoadXlsx(filePath);
        if (string.Equals(ext, ".fsheet", StringComparison.OrdinalIgnoreCase))
            return LoadJsonWorkbook(filePath);

        return [LoadCsv(filePath)];
    }

    public static void Save(SheetModel model, string destinationPath) => SaveWorkbook([model], destinationPath);

    public static void SaveWorkbook(IReadOnlyList<SheetModel> sheets, string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            var ext = Path.GetExtension(fullDest);
            if (string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase))
                WriteXlsx(sheets, tempPath);
            else if (string.Equals(ext, ".fsheet", StringComparison.OrdinalIgnoreCase))
                WriteJsonWorkbook(sheets, tempPath);
            else
                WriteCsv(sheets[0], tempPath);

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort */ }
            }
            throw;
        }
    }

    private static List<SheetModel> LoadXlsx(string filePath)
    {
        var result = new List<SheetModel>();
        using var wb = new XLWorkbook(filePath);
        foreach (var ws in wb.Worksheets)
        {
            var model = new SheetModel { Name = ws.Name };
            if (ws.TabColor.ColorType == XLColorType.Color)
            {
                var tc = ws.TabColor.Color;
                if (tc.A > 0) model.TabColorHex = $"#{tc.R:X2}{tc.G:X2}{tc.B:X2}";
            }
            var cells = new List<KeyValuePair<CellAddress, string>>();
            var styles = new Dictionary<CellAddress, CellStyle>();

            foreach (var cell in ws.CellsUsed())
            {
                var addr = new CellAddress(cell.Address.RowNumber - 1, cell.Address.ColumnNumber - 1);
                string raw;
                if (cell.HasFormula)
                    raw = cell.FormulaA1.StartsWith('=') ? cell.FormulaA1 : "=" + cell.FormulaA1;
                else if (cell.DataType == XLDataType.Number)
                    raw = cell.GetDouble().ToString("G15", CultureInfo.InvariantCulture);
                else if (cell.DataType == XLDataType.Boolean)
                    raw = cell.GetBoolean() ? "TRUE" : "FALSE";
                else if (cell.DataType == XLDataType.DateTime)
                    raw = cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                else
                    raw = cell.GetString();

                if (!string.IsNullOrEmpty(raw))
                    cells.Add(new(addr, raw));

                var rawFmt = cell.Style.NumberFormat.Format;
                var numFmt = rawFmt switch
                {
                    var f when f.Contains('€', StringComparison.Ordinal) => "currency_eur",
                    var f when f.Contains('£', StringComparison.Ordinal) => "currency_gbp",
                    var f when f.Contains('¥', StringComparison.Ordinal) => "currency_jpy",
                    var f when f.Contains('$', StringComparison.Ordinal) => "currency",
                    var f when f.Contains('%', StringComparison.Ordinal) => "percent",
                    var f when f.Contains("yyyy", StringComparison.OrdinalIgnoreCase) => "date",
                    var f when f.Contains("0.0", StringComparison.Ordinal) => "decimal",
                    var f when f.Contains("#,##0", StringComparison.Ordinal) => "comma",
                    _ => null
                };
                int? decPlaces = null;
                var dotIdx = rawFmt.IndexOf('.');
                if (dotIdx >= 0)
                {
                    var zeros = 0;
                    for (var zi = dotIdx + 1; zi < rawFmt.Length && rawFmt[zi] == '0'; zi++) zeros++;
                    if (zeros > 0 && zeros <= 8) decPlaces = zeros;
                }
                var align = cell.Style.Alignment.Horizontal switch
                {
                    XLAlignmentHorizontalValues.Left => "left",
                    XLAlignmentHorizontalValues.Center => "center",
                    XLAlignmentHorizontalValues.Right => "right",
                    _ => null
                };
                string? textHex = null;
                if (cell.Style.Font.FontColor.ColorType == XLColorType.Color)
                {
                    var fc = cell.Style.Font.FontColor.Color;
                    if (!(fc.R == 0 && fc.G == 0 && fc.B == 0))
                        textHex = $"#{fc.R:X2}{fc.G:X2}{fc.B:X2}";
                }
                string? fillHex = null;
                if (cell.Style.Fill.PatternType == XLFillPatternValues.Solid && cell.Style.Fill.BackgroundColor.ColorType == XLColorType.Color)
                {
                    var bc = cell.Style.Fill.BackgroundColor.Color;
                    if (bc.A > 0)
                        fillHex = $"#{bc.R:X2}{bc.G:X2}{bc.B:X2}";
                }
                string? MapEdge(XLBorderStyleValues v) => v switch
                {
                    XLBorderStyleValues.Double => "double",
                    XLBorderStyleValues.Medium or XLBorderStyleValues.Thick => "medium",
                    XLBorderStyleValues.None => null,
                    _ => "thin"
                };
                var bTop = MapEdge(cell.Style.Border.TopBorder);
                var bRight = MapEdge(cell.Style.Border.RightBorder);
                var bBottom = MapEdge(cell.Style.Border.BottomBorder);
                var bLeft = MapEdge(cell.Style.Border.LeftBorder);

                string? borderStyle = null;
                if (bBottom == "double" && bTop is null && bLeft is null && bRight is null) borderStyle = "double";
                else if (bTop is not null && bBottom is not null && bLeft is not null && bRight is not null) borderStyle = "box";
                else if (bBottom is not null && bTop is null && bLeft is null && bRight is null) borderStyle = "bottom";

                string? borderColorHex = null;
                void TryPickBorderColor(XLBorderStyleValues styleVal, XLColor col)
                {
                    if (borderColorHex is not null || styleVal == XLBorderStyleValues.None) return;
                    if (col.ColorType == XLColorType.Color)
                    {
                        var c = col.Color;
                        if (c.A > 0 && !(c.R == 0 && c.G == 0 && c.B == 0))
                            borderColorHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                    }
                }
                TryPickBorderColor(cell.Style.Border.TopBorder, cell.Style.Border.TopBorderColor);
                TryPickBorderColor(cell.Style.Border.BottomBorder, cell.Style.Border.BottomBorderColor);
                TryPickBorderColor(cell.Style.Border.LeftBorder, cell.Style.Border.LeftBorderColor);
                TryPickBorderColor(cell.Style.Border.RightBorder, cell.Style.Border.RightBorderColor);

                var underline = cell.Style.Font.Underline != XLFontUnderlineValues.None;
                var wrap = cell.Style.Alignment.WrapText;

                var st = new CellStyle(
                    Bold: cell.Style.Font.Bold,
                    Italic: cell.Style.Font.Italic,
                    TextColorHex: textHex,
                    FillColorHex: fillHex,
                    Alignment: align,
                    NumberFormat: numFmt,
                    BorderStyle: borderStyle,
                    Underline: underline,
                    WrapText: wrap,
                    DecimalPlaces: decPlaces,
                    BorderTop: bTop,
                    BorderRight: bRight,
                    BorderBottom: bBottom,
                    BorderLeft: bLeft,
                    BorderColorHex: borderColorHex);
                if (!st.IsDefault)
                    styles[addr] = st;

                if (cell.HasComment)
                {
                    var commentText = cell.GetComment().Text;
                    if (!string.IsNullOrWhiteSpace(commentText))
                        model.SetNote(addr, commentText);
                }
            }

            model.LoadBulk(cells, styles);

            foreach (var dn in wb.DefinedNames)
            {
                if (!string.IsNullOrWhiteSpace(dn.Name) && !string.IsNullOrWhiteSpace(dn.RefersTo))
                {
                    var refClean = dn.RefersTo.TrimStart('=').Replace("$", "", StringComparison.Ordinal);
                    var bang = refClean.IndexOf('!');
                    if (bang >= 0) refClean = refClean[(bang + 1)..];
                    model.SetNamedRange(dn.Name, refClean);
                }
            }

            foreach (var mr in ws.MergedRanges)
            {
                var fa = mr.FirstCell().Address;
                var la = mr.LastCell().Address;
                model.MergeRange(new CellRange(
                    new CellAddress(fa.RowNumber - 1, fa.ColumnNumber - 1),
                    new CellAddress(la.RowNumber - 1, la.ColumnNumber - 1)));
            }

            foreach (var dv in ws.DataValidations)
            {
                if (dv.AllowedValues != XLAllowedValues.List || string.IsNullOrWhiteSpace(dv.Value)) continue;
                var listVals = dv.Value.Trim('"').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (listVals.Length == 0) continue;
                foreach (var rng in dv.Ranges)
                {
                    var fa = rng.FirstCell().Address;
                    var la = rng.LastCell().Address;
                    model.SetDataValidation(
                        new CellRange(new CellAddress(fa.RowNumber - 1, fa.ColumnNumber - 1), new CellAddress(la.RowNumber - 1, la.ColumnNumber - 1)),
                        listVals);
                }
            }

            foreach (var cf in ws.ConditionalFormats)
            {
                if (cf.Ranges.Count == 0) continue;
                var firstRange = cf.Ranges.First();
                var fa = firstRange.FirstCell().Address;
                var la = firstRange.LastCell().Address;
                var cRange = new CellRange(new CellAddress(fa.RowNumber - 1, fa.ColumnNumber - 1), new CellAddress(la.RowNumber - 1, la.ColumnNumber - 1));

                if (cf.ConditionalFormatType == XLConditionalFormatType.ColorScale)
                {
                    model.ConditionalFormats.Add(new ConditionalFormatRule(cRange, ConditionalFormatKind.ColorScale, 0, "#10B981"));
                }
                else if (cf.ConditionalFormatType == XLConditionalFormatType.DataBar)
                {
                    model.ConditionalFormats.Add(new ConditionalFormatRule(cRange, ConditionalFormatKind.DataBar, 0, "#4F8CFF"));
                }
                else if (cf.ConditionalFormatType == XLConditionalFormatType.IconSet)
                {
                    model.ConditionalFormats.Add(new ConditionalFormatRule(cRange, ConditionalFormatKind.IconSet, 0, "#10B981"));
                }
                else if (cf.ConditionalFormatType == XLConditionalFormatType.CellIs)
                {
                    var fill = cf.Style.Fill.BackgroundColor.ColorType == XLColorType.Color
                        ? $"#{cf.Style.Fill.BackgroundColor.Color.R:X2}{cf.Style.Fill.BackgroundColor.Color.G:X2}{cf.Style.Fill.BackgroundColor.Color.B:X2}"
                        : "#EF4444";
                    var valStr = cf.Values.Values.FirstOrDefault()?.Value ?? "0";
                    double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var th);
                    var kind = cf.Operator switch
                    {
                        XLCFOperator.LessThan => ConditionalFormatKind.LessThan,
                        XLCFOperator.GreaterThan => ConditionalFormatKind.GreaterThan,
                        XLCFOperator.Equal => ConditionalFormatKind.Equal,
                        _ => ConditionalFormatKind.GreaterThan
                    };
                    model.ConditionalFormats.Add(new ConditionalFormatRule(cRange, kind, th, fill));
                }
            }

            result.Add(model);
        }

        TryReadOpenXmlCharts(filePath, result);

        return result.Count > 0 ? result : [new SheetModel { Name = "Sheet1" }];
    }

    private static void TryReadOpenXmlCharts(string filePath, List<SheetModel> sheets)
    {
        try
        {
            using var doc = SpreadsheetDocument.Open(filePath, false);
            var wbPart = doc.WorkbookPart;
            if (wbPart?.Workbook?.Sheets is null) return;

            var xmlSheets = wbPart.Workbook.Sheets.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>().ToList();
            for (var i = 0; i < Math.Min(xmlSheets.Count, sheets.Count); i++)
            {
                var relId = xmlSheets[i].Id?.Value;
                if (string.IsNullOrEmpty(relId) || wbPart.GetPartById(relId) is not WorksheetPart wsPart) continue;

                // Read Excel x14:sparklineGroups if present
                TryReadOpenXmlSparklines(wsPart, sheets[i]);

                var drawPart = wsPart.DrawingsPart;
                if (drawPart is null) continue;

                // Map chart relationship ID -> TwoCellAnchor coordinates so reloaded charts preserve position & size
                var anchorBoundsByRelId = new Dictionary<string, (double X, double Y, double W, double H)>(StringComparer.Ordinal);
                if (drawPart.WorksheetDrawing is { } wsDrawing)
                {
                    foreach (var anchor in wsDrawing.Elements<Xdr.TwoCellAnchor>())
                    {
                        var cRef = anchor.Descendants<C.ChartReference>().FirstOrDefault()?.Id?.Value;
                        if (string.IsNullOrEmpty(cRef)) continue;
                        var fc = int.TryParse(anchor.FromMarker?.ColumnId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fcv) ? fcv : 3;
                        var fr = int.TryParse(anchor.FromMarker?.RowId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var frv) ? frv : 2;
                        var tc = int.TryParse(anchor.ToMarker?.ColumnId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tcv) ? tcv : fc + 4;
                        var tr = int.TryParse(anchor.ToMarker?.RowId?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var trv) ? trv : fr + 10;
                        anchorBoundsByRelId[cRef] = (
                            Math.Max(8, fc * 120.0),
                            Math.Max(8, fr * 28.0),
                            Math.Max(220, Math.Max(3, tc - fc) * 100.0),
                            Math.Max(150, Math.Max(6, tr - fr) * 24.0));
                    }
                }

                foreach (var chartPart in drawPart.ChartParts)
                {
                    var plotArea = chartPart.ChartSpace?.GetFirstChild<C.Chart>()?.PlotArea;
                    if (plotArea is null) continue;

                    SheetChartType kind = SheetChartType.Bar;
                    if (plotArea.GetFirstChild<C.LineChart>() is not null) kind = SheetChartType.Line;
                    else if (plotArea.GetFirstChild<C.AreaChart>() is not null) kind = SheetChartType.Area;
                    else if (plotArea.GetFirstChild<C.ScatterChart>() is not null) kind = SheetChartType.Scatter;
                    else if (plotArea.GetFirstChild<C.PieChart>() is not null) kind = SheetChartType.Pie;
                    else if (plotArea.GetFirstChild<C.BarChart>() is { } bc &&
                             bc.GetFirstChild<C.BarGrouping>()?.Val?.Value == C.BarGroupingValues.Stacked)
                        kind = SheetChartType.StackedBar;

                    var title = chartPart.ChartSpace?.GetFirstChild<C.Chart>()?.Title?.InnerText;
                    if (string.IsNullOrWhiteSpace(title)) title = $"{kind} Chart";

                    // Reconstruct bounding A1 range from chart formulas
                    var formulas = plotArea.Descendants<C.Formula>().Select(f => f.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                    var sourceRange = "A1:C5";
                    int minR = int.MaxValue, minC = int.MaxValue, maxR = -1, maxC = -1;
                    foreach (var f in formulas)
                    {
                        var bang = f.IndexOf('!');
                        var clean = (bang >= 0 ? f[(bang + 1)..] : f).Replace("$", "", StringComparison.Ordinal);
                        var parts = clean.Split(':');
                        foreach (var p in parts)
                        {
                            if (CellAddress.TryParse(p, out var addr))
                            {
                                minR = Math.Min(minR, addr.Row);
                                minC = Math.Min(minC, addr.Column);
                                maxR = Math.Max(maxR, addr.Row);
                                maxC = Math.Max(maxC, addr.Column);
                            }
                        }
                    }
                    if (maxR >= minR && maxC >= minC)
                    {
                        var hasSeriesHeader = plotArea.Descendants<C.SeriesText>().Any(st => st.Descendants<C.Formula>().Any());
                        var topRow = hasSeriesHeader ? minR : Math.Max(0, minR - 1);
                        sourceRange = $"{new CellAddress(topRow, Math.Max(0, minC)).ToA1()}:{new CellAddress(maxR, maxC).ToA1()}";
                    }

                    var cId = drawPart.GetIdOfPart(chartPart);
                    var hasBounds = anchorBoundsByRelId.TryGetValue(cId, out var b);
                    sheets[i].EmbeddedCharts.Add(new EmbeddedSheetChart
                    {
                        Title = title.Trim(),
                        Kind = kind,
                        SourceRangeA1 = sourceRange,
                        X = hasBounds ? b.X : 360,
                        Y = hasBounds ? b.Y : 48,
                        Width = hasBounds ? b.W : 360,
                        Height = hasBounds ? b.H : 240
                    });
                }
            }
        }
        catch
        {
            // Non-fatal: external chart XML variants won't block opening the workbook.
        }
    }

    private static void WriteXlsx(IReadOnlyList<SheetModel> sheets, string path)
    {
        using var wb = new XLWorkbook();
        for (var i = 0; i < sheets.Count; i++)
        {
            var sheet = sheets[i];
            var baseName = SanitizeExcelSheetName(sheet.Name, i + 1);
            var safeName = baseName;
            var dupCounter = 2;
            while (wb.Worksheets.Contains(safeName))
            {
                var suffix = string.Create(CultureInfo.InvariantCulture, $"_{dupCounter++}");
                safeName = baseName[..Math.Min(baseName.Length, 31 - suffix.Length)] + suffix;
            }
            var ws = wb.Worksheets.Add(safeName);
            if (!string.IsNullOrWhiteSpace(sheet.TabColorHex))
            {
                try { ws.TabColor = XLColor.FromHtml(sheet.TabColorHex); } catch { /* ignore */ }
            }

            foreach (var (addr, raw) in sheet.GetAllRawCells())
            {
                var cell = ws.Cell(addr.Row + 1, addr.Column + 1);
                if (raw.StartsWith('='))
                    cell.FormulaA1 = raw[1..];
                else
                {
                    var val = sheet.GetValue(addr);
                    if (val.IsNumber) cell.Value = val.Number;
                    else if (val.Kind == CellValueKind.Boolean) cell.Value = val.Boolean;
                    else cell.Value = raw;
                }
            }

            foreach (var (addr, noteText) in sheet.GetAllNotes())
            {
                if (!string.IsNullOrWhiteSpace(noteText))
                    ws.Cell(addr.Row + 1, addr.Column + 1).CreateComment().AddText(noteText);
            }

            foreach (var (name, refA1) in sheet.NamedRanges)
            {
                try { wb.DefinedNames.Add(name, $"'{safeName}'!{refA1}"); } catch { /* skip invalid excel name */ }
            }

            foreach (var (addr, st) in sheet.GetAllStyles())
            {
                var cell = ws.Cell(addr.Row + 1, addr.Column + 1);
                cell.Style.Font.Bold = st.Bold;
                cell.Style.Font.Italic = st.Italic;
                if (st.Underline) cell.Style.Font.Underline = XLFontUnderlineValues.Single;
                if (st.WrapText) cell.Style.Alignment.WrapText = true;
                if (!string.IsNullOrWhiteSpace(st.TextColorHex))
                {
                    try { cell.Style.Font.FontColor = XLColor.FromHtml(st.TextColorHex); } catch { /* ignore */ }
                }
                if (!string.IsNullOrWhiteSpace(st.FillColorHex))
                {
                    try { cell.Style.Fill.BackgroundColor = XLColor.FromHtml(st.FillColorHex); } catch { /* ignore */ }
                }
                if (st.Alignment == "left") cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
                else if (st.Alignment == "center") cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                else if (st.Alignment == "right") cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                var decSuffix = st.DecimalPlaces is > 0 ? "." + new string('0', Math.Clamp(st.DecimalPlaces.Value, 1, 6)) : "";
                if (st.NumberFormat == "currency") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"$#,##0{decSuffix}" : "$#,##0.00";
                else if (st.NumberFormat == "currency_eur") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"€#,##0{decSuffix}" : "€#,##0.00";
                else if (st.NumberFormat == "currency_gbp") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"£#,##0{decSuffix}" : "£#,##0.00";
                else if (st.NumberFormat == "currency_jpy") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"¥#,##0{decSuffix}" : "¥#,##0";
                else if (st.NumberFormat == "percent") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"0{decSuffix}%" : "0.0%";
                else if (st.NumberFormat == "decimal") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"0{decSuffix}" : "0.00";
                else if (st.NumberFormat == "comma") cell.Style.NumberFormat.Format = st.DecimalPlaces.HasValue ? $"#,##0{decSuffix}" : "#,##0";
                else if (st.NumberFormat == "date") cell.Style.NumberFormat.Format = "yyyy-mm-dd";
                else if (st.DecimalPlaces.HasValue) cell.Style.NumberFormat.Format = $"0{decSuffix}";

                XLBorderStyleValues ParseEdge(string? edge) => edge switch
                {
                    "double" => XLBorderStyleValues.Double,
                    "medium" => XLBorderStyleValues.Medium,
                    "thin" => XLBorderStyleValues.Thin,
                    _ => XLBorderStyleValues.None
                };
                if (st.BorderTop is not null || st.BorderRight is not null || st.BorderBottom is not null || st.BorderLeft is not null)
                {
                    if (st.BorderTop is not null) cell.Style.Border.TopBorder = ParseEdge(st.BorderTop);
                    if (st.BorderRight is not null) cell.Style.Border.RightBorder = ParseEdge(st.BorderRight);
                    if (st.BorderBottom is not null) cell.Style.Border.BottomBorder = ParseEdge(st.BorderBottom);
                    if (st.BorderLeft is not null) cell.Style.Border.LeftBorder = ParseEdge(st.BorderLeft);
                }
                else if (st.BorderStyle == "box") cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                else if (st.BorderStyle == "bottom") cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
                else if (st.BorderStyle == "double") cell.Style.Border.BottomBorder = XLBorderStyleValues.Double;

                if (!string.IsNullOrWhiteSpace(st.BorderColorHex) && st.HasAnyBorder)
                {
                    var bc = XLColor.FromHtml(st.BorderColorHex);
                    if (cell.Style.Border.TopBorder != XLBorderStyleValues.None) cell.Style.Border.TopBorderColor = bc;
                    if (cell.Style.Border.RightBorder != XLBorderStyleValues.None) cell.Style.Border.RightBorderColor = bc;
                    if (cell.Style.Border.BottomBorder != XLBorderStyleValues.None) cell.Style.Border.BottomBorderColor = bc;
                    if (cell.Style.Border.LeftBorder != XLBorderStyleValues.None) cell.Style.Border.LeftBorderColor = bc;
                }
            }

            foreach (var mr in sheet.MergedRanges)
            {
                ws.Range(mr.Start.Row + 1, mr.Start.Column + 1, mr.End.Row + 1, mr.End.Column + 1).Merge();
            }

            foreach (var (dvRange, allowed) in sheet.DataValidations)
            {
                if (allowed.Count == 0) continue;
                var csvList = "\"" + string.Join(",", allowed) + "\"";
                ws.Range(dvRange.Start.Row + 1, dvRange.Start.Column + 1, dvRange.End.Row + 1, dvRange.End.Column + 1)
                    .CreateDataValidation()
                    .List(csvList, true);
            }

            foreach (var cf in sheet.ConditionalFormats)
            {
                var nr = cf.Range.Normalize();
                var xlRange = ws.Range(nr.Start.Row + 1, nr.Start.Column + 1, nr.End.Row + 1, nr.End.Column + 1);
                if (cf.Kind == ConditionalFormatKind.ColorScale)
                {
                    xlRange.AddConditionalFormat().ColorScale()
                        .LowestValue(XLColor.FromHtml("#EF4444"))
                        .HighestValue(XLColor.FromHtml("#10B981"));
                }
                else if (cf.Kind == ConditionalFormatKind.LessThan)
                {
                    xlRange.AddConditionalFormat().WhenLessThan(cf.Threshold).Fill.SetBackgroundColor(XLColor.FromHtml(cf.FillHex));
                }
                else if (cf.Kind == ConditionalFormatKind.GreaterThan)
                {
                    xlRange.AddConditionalFormat().WhenGreaterThan(cf.Threshold).Fill.SetBackgroundColor(XLColor.FromHtml(cf.FillHex));
                }
                else if (cf.Kind == ConditionalFormatKind.Equal)
                {
                    xlRange.AddConditionalFormat().WhenEquals(cf.Threshold).Fill.SetBackgroundColor(XLColor.FromHtml(cf.FillHex));
                }
                else if (cf.Kind == ConditionalFormatKind.DataBar)
                {
                    xlRange.AddConditionalFormat().DataBar(XLColor.FromHtml(cf.FillHex)).LowestValue().HighestValue();
                }
                else if (cf.Kind == ConditionalFormatKind.IconSet)
                {
                    xlRange.AddConditionalFormat().IconSet(XLIconSetStyle.ThreeArrows)
                        .AddValue(XLCFIconSetOperator.EqualOrGreaterThan, 0, XLCFContentType.Percent)
                        .AddValue(XLCFIconSetOperator.EqualOrGreaterThan, 33, XLCFContentType.Percent)
                        .AddValue(XLCFIconSetOperator.EqualOrGreaterThan, 67, XLCFContentType.Percent);
                }
                else if (cf.Kind == ConditionalFormatKind.TextContains && !string.IsNullOrEmpty(cf.TextCriteria))
                {
                    xlRange.AddConditionalFormat().WhenContains(cf.TextCriteria).Fill.SetBackgroundColor(XLColor.FromHtml(cf.FillHex));
                }
            }

            try { ws.Columns().AdjustToContents(1, 200, 10, 40); }
            catch { ws.Columns().Width = 18; }
        }

        using (var fs = File.Create(path))
        {
            wb.SaveAs(fs);
        }

        if (sheets.Any(s => s.EmbeddedCharts.Count > 0 || s.Sparklines.Count > 0))
            EmbedOpenXmlCharts(path, sheets);
    }

    private static void EmbedOpenXmlCharts(string xlsxPath, IReadOnlyList<SheetModel> sheets)
    {
        using var doc = SpreadsheetDocument.Open(xlsxPath, true);
        var wbPart = doc.WorkbookPart;
        if (wbPart?.Workbook?.Sheets is null) return;
        var xmlSheets = wbPart.Workbook.Sheets.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>().ToList();

        for (var sIdx = 0; sIdx < Math.Min(xmlSheets.Count, sheets.Count); sIdx++)
        {
            var sheet = sheets[sIdx];
            var relId = xmlSheets[sIdx].Id?.Value;
            if (string.IsNullOrEmpty(relId) || wbPart.GetPartById(relId) is not WorksheetPart wsPart) continue;
            var safeSheetName = xmlSheets[sIdx].Name?.Value ?? $"Sheet{sIdx + 1}";

            if (sheet.Sparklines.Count > 0)
                EmbedOpenXmlSparklines(wsPart, sheet, safeSheetName);

            if (sheet.EmbeddedCharts.Count == 0)
            {
                wsPart.Worksheet?.Save();
                continue;
            }

            var drawingsPart = wsPart.DrawingsPart ?? wsPart.AddNewPart<DrawingsPart>();
            if (drawingsPart.WorksheetDrawing is null)
                drawingsPart.WorksheetDrawing = new Xdr.WorksheetDrawing();

            var drawingRelId = wsPart.GetIdOfPart(drawingsPart);
            var worksheet = wsPart.Worksheet;
            if (worksheet is not null && !worksheet.Elements<DocumentFormat.OpenXml.Spreadsheet.Drawing>().Any())
                worksheet.Append(new DocumentFormat.OpenXml.Spreadsheet.Drawing { Id = drawingRelId });

            uint chartObjId = 100;
            foreach (var ch in sheet.EmbeddedCharts)
            {
                var chartPart = drawingsPart.AddNewPart<ChartPart>();
                var cRelId = drawingsPart.GetIdOfPart(chartPart);

                var rangeParts = ch.SourceRangeA1.Split(':', StringSplitOptions.TrimEntries);
                var startAddr = rangeParts.Length == 2 && CellAddress.TryParse(rangeParts[0], out var sa) ? sa : new CellAddress(0, 0);
                var endAddr = rangeParts.Length == 2 && CellAddress.TryParse(rangeParts[1], out var ea) ? ea : new CellAddress(4, 2);
                var norm = new CellRange(startAddr, endAddr).Normalize();
                var catRef = $"'{safeSheetName}'!${CellAddress.ColumnToLetters(norm.Start.Column)}${norm.Start.Row + 2}:${CellAddress.ColumnToLetters(norm.Start.Column)}${Math.Max(norm.Start.Row + 2, norm.End.Row + 1)}";
                var firstValCol = Math.Min(norm.End.Column, norm.Start.Column + 1);
                var lastValCol = Math.Max(firstValCol, norm.End.Column);
                var seriesCols = Enumerable.Range(firstValCol, lastValCol - firstValCol + 1).ToList();
                string ValRefFor(int col) => $"'{safeSheetName}'!${CellAddress.ColumnToLetters(col)}${norm.Start.Row + 2}:${CellAddress.ColumnToLetters(col)}${Math.Max(norm.Start.Row + 2, norm.End.Row + 1)}";
                string SeriesNameRefFor(int col) => $"'{safeSheetName}'!${CellAddress.ColumnToLetters(col)}${norm.Start.Row + 1}";

                var plotArea = new C.PlotArea(new C.Layout());
                uint axId1 = 48650112U, axId2 = 48672768U;

                if (ch.Kind == SheetChartType.Pie)
                {
                    var pieChart = new C.PieChart(new C.VaryColors { Val = true });
                    for (uint s = 0; s < seriesCols.Count; s++)
                    {
                        var col = seriesCols[(int)s];
                        pieChart.Append(new C.PieChartSeries(
                            new C.Index { Val = s },
                            new C.Order { Val = s },
                            new C.SeriesText(new C.StringReference(new C.Formula(SeriesNameRefFor(col)))),
                            new C.CategoryAxisData(new C.StringReference(new C.Formula(catRef))),
                            new C.Values(new C.NumberReference(new C.Formula(ValRefFor(col))))));
                    }
                    plotArea.Append(pieChart);
                }
                else if (ch.Kind == SheetChartType.Line)
                {
                    var lineChart = new C.LineChart(new C.Grouping { Val = C.GroupingValues.Standard });
                    for (uint s = 0; s < seriesCols.Count; s++)
                    {
                        var col = seriesCols[(int)s];
                        lineChart.Append(new C.LineChartSeries(
                            new C.Index { Val = s },
                            new C.Order { Val = s },
                            new C.SeriesText(new C.StringReference(new C.Formula(SeriesNameRefFor(col)))),
                            new C.CategoryAxisData(new C.StringReference(new C.Formula(catRef))),
                            new C.Values(new C.NumberReference(new C.Formula(ValRefFor(col))))));
                    }
                    lineChart.Append(new C.AxisId { Val = axId1 }, new C.AxisId { Val = axId2 });
                    plotArea.Append(lineChart);
                }
                else if (ch.Kind == SheetChartType.Area)
                {
                    var areaChart = new C.AreaChart(new C.Grouping { Val = C.GroupingValues.Standard });
                    for (uint s = 0; s < seriesCols.Count; s++)
                    {
                        var col = seriesCols[(int)s];
                        areaChart.Append(new C.AreaChartSeries(
                            new C.Index { Val = s },
                            new C.Order { Val = s },
                            new C.SeriesText(new C.StringReference(new C.Formula(SeriesNameRefFor(col)))),
                            new C.CategoryAxisData(new C.StringReference(new C.Formula(catRef))),
                            new C.Values(new C.NumberReference(new C.Formula(ValRefFor(col))))));
                    }
                    areaChart.Append(new C.AxisId { Val = axId1 }, new C.AxisId { Val = axId2 });
                    plotArea.Append(areaChart);
                }
                else if (ch.Kind == SheetChartType.Scatter)
                {
                    var scatterChart = new C.ScatterChart(new C.ScatterStyle { Val = C.ScatterStyleValues.LineMarker });
                    for (uint s = 0; s < seriesCols.Count; s++)
                    {
                        var col = seriesCols[(int)s];
                        scatterChart.Append(new C.ScatterChartSeries(
                            new C.Index { Val = s },
                            new C.Order { Val = s },
                            new C.SeriesText(new C.StringReference(new C.Formula(SeriesNameRefFor(col)))),
                            new C.XValues(new C.NumberReference(new C.Formula(catRef))),
                            new C.YValues(new C.NumberReference(new C.Formula(ValRefFor(col))))));
                    }
                    scatterChart.Append(new C.AxisId { Val = axId1 }, new C.AxisId { Val = axId2 });
                    plotArea.Append(scatterChart);
                }
                else
                {
                    var barChart = new C.BarChart(
                        new C.BarDirection { Val = C.BarDirectionValues.Column },
                        new C.BarGrouping { Val = ch.Kind == SheetChartType.StackedBar ? C.BarGroupingValues.Stacked : C.BarGroupingValues.Clustered });
                    for (uint s = 0; s < seriesCols.Count; s++)
                    {
                        var col = seriesCols[(int)s];
                        barChart.Append(new C.BarChartSeries(
                            new C.Index { Val = s },
                            new C.Order { Val = s },
                            new C.SeriesText(new C.StringReference(new C.Formula(SeriesNameRefFor(col)))),
                            new C.CategoryAxisData(new C.StringReference(new C.Formula(catRef))),
                            new C.Values(new C.NumberReference(new C.Formula(ValRefFor(col))))));
                    }
                    barChart.Append(new C.AxisId { Val = axId1 }, new C.AxisId { Val = axId2 });
                    plotArea.Append(barChart);
                }

                if (ch.Kind == SheetChartType.Scatter)
                {
                    // ISO/IEC 29500 requires TWO ValueAxis elements for <c:scatterChart> (X and Y)
                    plotArea.Append(new C.ValueAxis(
                        new C.AxisId { Val = axId1 },
                        new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
                        new C.Delete { Val = false },
                        new C.AxisPosition { Val = C.AxisPositionValues.Bottom },
                        new C.CrossingAxis { Val = axId2 }));
                    plotArea.Append(new C.ValueAxis(
                        new C.AxisId { Val = axId2 },
                        new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
                        new C.Delete { Val = false },
                        new C.AxisPosition { Val = C.AxisPositionValues.Left },
                        new C.CrossingAxis { Val = axId1 }));
                }
                else if (ch.Kind != SheetChartType.Pie)
                {
                    plotArea.Append(new C.CategoryAxis(
                        new C.AxisId { Val = axId1 },
                        new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
                        new C.Delete { Val = false },
                        new C.AxisPosition { Val = C.AxisPositionValues.Bottom },
                        new C.CrossingAxis { Val = axId2 }));
                    plotArea.Append(new C.ValueAxis(
                        new C.AxisId { Val = axId2 },
                        new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
                        new C.Delete { Val = false },
                        new C.AxisPosition { Val = C.AxisPositionValues.Left },
                        new C.CrossingAxis { Val = axId1 }));
                }

                var chartTitle = new C.Title(
                    new C.ChartText(
                        new C.RichText(
                            new A.BodyProperties(),
                            new A.ListStyle(),
                            new A.Paragraph(new A.Run(new A.Text(ch.Title))))));

                chartPart.ChartSpace = new C.ChartSpace(
                    new C.Chart(
                        chartTitle,
                        plotArea,
                        new C.Legend(new C.LegendPosition { Val = C.LegendPositionValues.Top })));
                chartPart.ChartSpace.Save();

                var fromCol = Math.Max(0, (int)Math.Round(ch.X / 120.0));
                var fromRow = Math.Max(0, (int)Math.Round(ch.Y / 28.0));
                var toCol = fromCol + Math.Max(3, (int)Math.Round(ch.Width / 100.0));
                var toRow = fromRow + Math.Max(8, (int)Math.Round(ch.Height / 24.0));

                var anchor = new Xdr.TwoCellAnchor(
                    new Xdr.FromMarker(new Xdr.ColumnId(fromCol.ToString(CultureInfo.InvariantCulture)), new Xdr.ColumnOffset("0"), new Xdr.RowId(fromRow.ToString(CultureInfo.InvariantCulture)), new Xdr.RowOffset("0")),
                    new Xdr.ToMarker(new Xdr.ColumnId(toCol.ToString(CultureInfo.InvariantCulture)), new Xdr.ColumnOffset("0"), new Xdr.RowId(toRow.ToString(CultureInfo.InvariantCulture)), new Xdr.RowOffset("0")),
                    new Xdr.GraphicFrame(
                        new Xdr.NonVisualGraphicFrameProperties(
                            new Xdr.NonVisualDrawingProperties { Id = chartObjId++, Name = ch.Title },
                            new Xdr.NonVisualGraphicFrameDrawingProperties()),
                        new Xdr.Transform(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = 0, Cy = 0 }),
                        new A.Graphic(
                            new A.GraphicData(new C.ChartReference { Id = cRelId })
                            {
                                Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart"
                            })),
                    new Xdr.ClientData());

                drawingsPart.WorksheetDrawing.Append(anchor);
            }

            drawingsPart.WorksheetDrawing.Save();
            wsPart.Worksheet?.Save();
        }
    }

    private const string SparklineExtUri = "{05C60535-1F16-4fd2-B633-F4F36F0B64E0}";

    private static void EmbedOpenXmlSparklines(WorksheetPart wsPart, SheetModel sheet, string safeSheetName)
    {
        var worksheet = wsPart.Worksheet;
        if (worksheet is null) return;
        var sparklines = sheet.Sparklines;
        if (sparklines.Count == 0) return;

        var extList = worksheet.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.WorksheetExtensionList>();
        if (extList is null)
        {
            extList = new DocumentFormat.OpenXml.Spreadsheet.WorksheetExtensionList();
            worksheet.Append(extList);
        }

        var groups = new DocumentFormat.OpenXml.Office2010.Excel.SparklineGroups();
        foreach (var (addr, sp) in sparklines)
        {
            var typeVal = sp.Kind switch
            {
                SparklineKind.Column => DocumentFormat.OpenXml.Office2010.Excel.SparklineTypeValues.Column,
                SparklineKind.WinLoss => DocumentFormat.OpenXml.Office2010.Excel.SparklineTypeValues.Stacked,
                _ => DocumentFormat.OpenXml.Office2010.Excel.SparklineTypeValues.Line
            };
            var rgbHex = "FF" + (sp.ColorHex ?? "#4F8CFF").TrimStart('#').PadLeft(6, '0')[..6].ToUpperInvariant();
            var formulaRef = sp.SourceRangeA1.Contains('!', StringComparison.Ordinal)
                ? sp.SourceRangeA1
                : $"'{safeSheetName}'!{sp.SourceRangeA1}";

            var grp = new DocumentFormat.OpenXml.Office2010.Excel.SparklineGroup
            {
                Type = typeVal,
                SeriesColor = new DocumentFormat.OpenXml.Office2010.Excel.SeriesColor { Rgb = rgbHex }
            };
            var list = new DocumentFormat.OpenXml.Office2010.Excel.Sparklines(
                new DocumentFormat.OpenXml.Office2010.Excel.Sparkline(
                    new DocumentFormat.OpenXml.Office.Excel.Formula(formulaRef),
                    new DocumentFormat.OpenXml.Office.Excel.ReferenceSequence(addr.ToA1())));
            grp.Append(list);
            groups.Append(grp);
        }

        extList.Append(new DocumentFormat.OpenXml.Spreadsheet.WorksheetExtension(groups) { Uri = SparklineExtUri });
    }

    private static void TryReadOpenXmlSparklines(WorksheetPart wsPart, SheetModel sheet)
    {
        try
        {
            var extList = wsPart.Worksheet?.GetFirstChild<DocumentFormat.OpenXml.Spreadsheet.WorksheetExtensionList>();
            if (extList is null) return;
            foreach (var grp in extList.Descendants<DocumentFormat.OpenXml.Office2010.Excel.SparklineGroup>())
            {
                var tv = grp.Type?.Value;
                var kind = tv == DocumentFormat.OpenXml.Office2010.Excel.SparklineTypeValues.Column
                    ? SparklineKind.Column
                    : tv == DocumentFormat.OpenXml.Office2010.Excel.SparklineTypeValues.Stacked
                        ? SparklineKind.WinLoss
                        : SparklineKind.Line;
                var rgb = grp.SeriesColor?.Rgb?.Value;
                var hex = rgb is { Length: >= 6 } ? "#" + rgb[^6..] : "#4F8CFF";
                foreach (var sp in grp.Descendants<DocumentFormat.OpenXml.Office2010.Excel.Sparkline>())
                {
                    var sq = sp.ReferenceSequence?.Text;
                    var formula = sp.Formula?.Text;
                    if (string.IsNullOrWhiteSpace(sq) || string.IsNullOrWhiteSpace(formula)) continue;
                    var bang = formula.IndexOf('!');
                    var cleanRange = (bang >= 0 ? formula[(bang + 1)..] : formula).Replace("$", "", StringComparison.Ordinal);
                    if (CellAddress.TryParse(sq.Trim(), out var target))
                        sheet.SetSparkline(target, new CellSparkline(cleanRange, kind, hex));
                }
            }
        }
        catch { /* ignore malformed external sparkline extensions */ }
    }

    private static string SanitizeExcelSheetName(string? name, int fallbackIndex)
    {
        var raw = string.IsNullOrWhiteSpace(name)
            ? string.Create(CultureInfo.InvariantCulture, $"Sheet{fallbackIndex}")
            : name.Trim();
        var cleaned = new string(raw.Where(c => c is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')).ToArray()).Trim('\'');
        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = string.Create(CultureInfo.InvariantCulture, $"Sheet{fallbackIndex}");
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    public static SheetModel LoadCsv(string filePath)
    {
        var content = File.ReadAllText(filePath, Encoding.UTF8);
        var model = new SheetModel { Name = Path.GetFileNameWithoutExtension(filePath) };
        var cells = new List<KeyValuePair<CellAddress, string>>();
        var rows = ParseCsv(content);
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                if (!string.IsNullOrEmpty(row[c]))
                    cells.Add(new(new CellAddress(r, c), row[c]));
            }
        }
        model.LoadBulk(cells);
        return model;
    }

    public static List<List<string>> ParseCsv(string content)
    {
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
            }
            else
            {
                if (ch == '"') inQuotes = true;
                else if (ch == ',') { currentRow.Add(field.ToString()); field.Clear(); }
                else if (ch == '\r')
                {
                    if (i + 1 < content.Length && content[i + 1] == '\n') i++;
                    currentRow.Add(field.ToString()); field.Clear(); rows.Add(currentRow); currentRow = [];
                }
                else if (ch == '\n')
                {
                    currentRow.Add(field.ToString()); field.Clear(); rows.Add(currentRow); currentRow = [];
                }
                else field.Append(ch);
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static void WriteCsv(SheetModel model, string path)
    {
        var (maxRow, maxCol) = model.GetUsedBounds();
        var sb = new StringBuilder();
        for (var r = 0; r <= maxRow; r++)
        {
            for (var c = 0; c <= maxCol; c++)
            {
                if (c > 0) sb.Append(',');
                var val = model.GetFormattedValue(new CellAddress(r, c));
                sb.Append(EscapeCsvField(val));
            }
            sb.AppendLine();
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string EscapeCsvField(string value)
    {
        if (value.Contains(',', StringComparison.Ordinal) ||
            value.Contains('"', StringComparison.Ordinal) ||
            value.Contains('\n', StringComparison.Ordinal) ||
            value.Contains('\r', StringComparison.Ordinal))
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return value;
    }

    private static List<SheetModel> LoadJsonWorkbook(string filePath)
    {
        var json = File.ReadAllText(filePath, Encoding.UTF8);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("Sheets", out _))
        {
            var wb = JsonSerializer.Deserialize<WorkbookDto>(json, JsonOptions);
            if (wb is { Sheets.Count: > 0 })
                return wb.Sheets.Select(DtoToModel).ToList();
        }
        var single = JsonSerializer.Deserialize<SheetDto>(json, JsonOptions)
            ?? new SheetDto(Path.GetFileNameWithoutExtension(filePath), []);
        return [DtoToModel(single)];
    }

    private static bool TryParseRangeString(string s, out CellRange range)
    {
        range = default;
        var parts = s.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && CellAddress.TryParse(parts[0], out var a) && CellAddress.TryParse(parts[1], out var b))
        {
            range = new CellRange(a, b).Normalize();
            return true;
        }
        return false;
    }

    private static SheetModel DtoToModel(SheetDto dto)
    {
        var model = new SheetModel { Name = string.IsNullOrWhiteSpace(dto.Name) ? "Sheet1" : dto.Name };
        var cells = new List<KeyValuePair<CellAddress, string>>();
        if (dto.Cells is not null)
        {
            foreach (var (key, raw) in dto.Cells)
                if (CellAddress.TryParse(key, out var addr))
                    cells.Add(new(addr, raw));
        }
        var styles = new Dictionary<CellAddress, CellStyle>();
        if (dto.Styles is not null)
        {
            foreach (var (key, st) in dto.Styles)
                if (CellAddress.TryParse(key, out var addr))
                    styles[addr] = st;
        }
        model.LoadBulk(cells, styles);

        if (dto.MergedRanges is not null)
        {
            foreach (var mr in dto.MergedRanges)
                if (TryParseRangeString(mr, out var r)) model.MergeRange(r);
        }
        if (dto.Validations is not null)
        {
            foreach (var dv in dto.Validations)
                if (TryParseRangeString(dv.Range, out var r) && dv.Values.Count > 0)
                    model.SetDataValidation(r, dv.Values);
        }
        if (dto.ConditionalFormats is not null)
        {
            foreach (var cf in dto.ConditionalFormats)
                if (TryParseRangeString(cf.Range, out var r))
                    model.ConditionalFormats.Add(new ConditionalFormatRule(r, cf.Kind, cf.Threshold, cf.FillHex, cf.TextHex, cf.TextCriteria));
        }
        if (dto.Notes is not null)
        {
            foreach (var (key, note) in dto.Notes)
                if (CellAddress.TryParse(key, out var addr)) model.SetNote(addr, note);
        }
        if (dto.NamedRanges is not null)
        {
            foreach (var (name, refA1) in dto.NamedRanges)
                model.SetNamedRange(name, refA1);
        }
        model.TabColorHex = dto.TabColorHex;
        if (dto.Sparklines is not null)
        {
            foreach (var (key, sp) in dto.Sparklines)
                if (CellAddress.TryParse(key, out var addr)) model.SetSparkline(addr, sp);
        }
        if (dto.EmbeddedCharts is not null)
        {
            foreach (var ch in dto.EmbeddedCharts)
                model.EmbeddedCharts.Add(ch.Clone());
        }
        return model;
    }

    private static void WriteJsonWorkbook(IReadOnlyList<SheetModel> sheets, string path)
    {
        var dtos = sheets.Select(s =>
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (addr, raw) in s.GetAllRawCells()) dict[addr.ToA1()] = raw;
            var styles = new Dictionary<string, CellStyle>(StringComparer.Ordinal);
            foreach (var (addr, st) in s.GetAllStyles()) styles[addr.ToA1()] = st;
            var merges = s.MergedRanges.Select(r => $"{r.Start.ToA1()}:{r.End.ToA1()}").ToList();
            var validations = s.DataValidations.Select(v => new ValidationDto($"{v.Range.Start.ToA1()}:{v.Range.End.ToA1()}", v.AllowedValues.ToList())).ToList();
            var conds = s.ConditionalFormats.Select(c => new CondRuleDto($"{c.Range.Start.ToA1()}:{c.Range.End.ToA1()}", c.Kind, c.Threshold, c.FillHex, c.TextHex, c.TextCriteria)).ToList();
            var notes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (addr, note) in s.GetAllNotes()) notes[addr.ToA1()] = note;
            var named = new Dictionary<string, string>(s.NamedRanges, StringComparer.OrdinalIgnoreCase);
            var sparklines = new Dictionary<string, CellSparkline>(StringComparer.Ordinal);
            foreach (var (addr, sp) in s.Sparklines) sparklines[addr.ToA1()] = sp;
            return new SheetDto(
                s.Name,
                dict,
                styles.Count > 0 ? styles : null,
                merges.Count > 0 ? merges : null,
                validations.Count > 0 ? validations : null,
                conds.Count > 0 ? conds : null,
                notes.Count > 0 ? notes : null,
                named.Count > 0 ? named : null,
                s.TabColorHex,
                sparklines.Count > 0 ? sparklines : null,
                s.EmbeddedCharts.Count > 0 ? s.EmbeddedCharts.Select(c => c.Clone()).ToList() : null);
        }).ToList();

        if (dtos.Count == 1)
            File.WriteAllText(path, JsonSerializer.Serialize(dtos[0], JsonOptions), Encoding.UTF8);
        else
            File.WriteAllText(path, JsonSerializer.Serialize(new WorkbookDto(dtos), JsonOptions), Encoding.UTF8);
    }
}
