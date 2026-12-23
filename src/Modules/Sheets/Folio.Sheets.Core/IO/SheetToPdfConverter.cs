using System.Globalization;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Sheets.Core.IO;

/// <summary>
/// Exports a spreadsheet (.xlsx / .csv / .fsheet / live SheetModel) to a styled, multi-page PDF table
/// preserving cell fills, text colors, bold/italic, alignments, number formats, borders, merged cells,
/// and horizontal column pagination (no 10-column cutoff).
/// </summary>
public sealed class SheetToPdfConverter(string sourceExtension) : IDocumentConverter
{
    public string SourceExtension { get; } = sourceExtension;
    public string TargetExtension => ".pdf";
    public string DisplayName => $"Spreadsheet ({SourceExtension}) to PDF";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var model = SheetSerializer.Load(request.SourcePath);
            ExportModelToPdf(model, request.DestinationPath, cancellationToken);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportModelToPdf(SheetModel model, string destinationPath, CancellationToken cancellationToken = default)
    {
        SheetFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        var tempPath = Path.Combine(Path.GetDirectoryName(fullDest) ?? ".", $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = model.Name;
            doc.Info.Creator = "Folio Sheets";
            doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

            var (maxRow, maxCol) = model.GetUsedBounds();
            var totalCols = Math.Max(1, maxCol + 1);
            var rowCount = Math.Max(1, maxRow + 1);
            var landscape = totalCols > 5;
            var pageW = landscape ? 842.0 : 595.0;
            var pageH = landscape ? 595.0 : 842.0;

            const double margin = 34;
            const double rowHeight = 20;
            var usableW = pageW - margin * 2;
            const int maxColsPerStrip = 10;

            var headerFont = new XFont("FolioSans", 12.5, XFontStyleEx.Bold);
            var colFont = new XFont("FolioSans", 8.5, XFontStyleEx.Bold);
            var gridPen = new XPen(XColor.FromArgb(215, 222, 232), 0.5);
            var borderPen = new XPen(XColor.FromArgb(51, 65, 85), 1.0);
            var headerBg = new XSolidBrush(XColor.FromArgb(238, 242, 248));

            for (var colStart = 0; colStart < totalCols; colStart += maxColsPerStrip)
            {
                var colEnd = Math.Min(totalCols - 1, colStart + maxColsPerStrip - 1);
                var stripCols = colEnd - colStart + 1;
                var colW = usableW / stripCols;

                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);
                var gfx = XGraphics.FromPdfPage(page);
                try
                {
                    double y = margin;
                    var titleLabel = totalCols > maxColsPerStrip
                        ? $"{model.Name} (Cols {CellAddress.ColumnToLetters(colStart)}–{CellAddress.ColumnToLetters(colEnd)})"
                        : model.Name;
                    gfx.DrawString(titleLabel, headerFont, XBrushes.Black, new XPoint(margin, y), XStringFormats.TopLeft);
                    y += 22;

                    void DrawColumnHeaders()
                    {
                        gfx.DrawRectangle(gridPen, headerBg, margin, y, usableW, rowHeight);
                        for (var c = colStart; c <= colEnd; c++)
                        {
                            var x = margin + (c - colStart) * colW;
                            gfx.DrawLine(gridPen, x, y, x, y + rowHeight);
                            gfx.DrawString(CellAddress.ColumnToLetters(c), colFont, XBrushes.Black,
                                new XRect(x + 4, y, colW - 8, rowHeight), XStringFormats.Center);
                        }
                        y += rowHeight;
                    }

                    DrawColumnHeaders();

                    for (var r = 0; r < rowCount; r++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (y + rowHeight > pageH - margin)
                        {
                            gfx.Dispose();
                            page = doc.AddPage();
                            page.Width = XUnit.FromPoint(pageW);
                            page.Height = XUnit.FromPoint(pageH);
                            gfx = XGraphics.FromPdfPage(page);
                            y = margin;
                            DrawColumnHeaders();
                        }

                        for (var c = colStart; c <= colEnd; c++)
                        {
                            var addr = new CellAddress(r, c);
                            double cellW = colW;
                            double cellH = rowHeight;
                            if (model.TryGetMergedRange(addr, out var mr))
                            {
                                if (mr.Start != addr) continue;
                                var spanCols = Math.Min(mr.End.Column, colEnd) - c + 1;
                                cellW = spanCols * colW;
                                cellH = (mr.End.Row - mr.Start.Row + 1) * rowHeight;
                            }

                            var x = margin + (c - colStart) * colW;
                            var st = model.GetStyle(addr);
                            var val = model.GetValue(addr);

                            if (!string.IsNullOrWhiteSpace(st.FillColorHex) && TryParseColor(st.FillColorHex, out var fillCol))
                            {
                                gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(60, fillCol.R, fillCol.G, fillCol.B)), x, y, cellW, cellH);
                            }
                            gfx.DrawRectangle(gridPen, x, y, cellW, cellH);

                            if (st.BorderStyle == "box")
                                gfx.DrawRectangle(borderPen, x, y, cellW, cellH);
                            else if (st.BorderStyle == "bottom")
                                gfx.DrawLine(borderPen, x, y + cellH, x + cellW, y + cellH);
                            else if (st.BorderStyle == "double")
                            {
                                gfx.DrawLine(borderPen, x, y + cellH - 2, x + cellW, y + cellH - 2);
                                gfx.DrawLine(borderPen, x, y + cellH, x + cellW, y + cellH);
                            }

                            var text = val.FormatDisplay(st.NumberFormat, st.DecimalPlaces);
                            if (!string.IsNullOrEmpty(text))
                            {
                                var fontStyle = (st.Bold || r == 0, st.Italic) switch
                                {
                                    (true, true) => XFontStyleEx.BoldItalic,
                                    (true, false) => XFontStyleEx.Bold,
                                    (false, true) => XFontStyleEx.Italic,
                                    _ => XFontStyleEx.Regular
                                };
                                var cellFont = new XFont("FolioSans", 8.5, fontStyle);
                                var align = st.Alignment ?? (val.IsNumber ? "right" : val.Kind == CellValueKind.Boolean ? "center" : "left");
                                var fmt = align switch
                                {
                                    "right" => XStringFormats.CenterRight,
                                    "center" => XStringFormats.Center,
                                    _ => XStringFormats.CenterLeft
                                };
                                XBrush brush = val.IsError
                                    ? XBrushes.Crimson
                                    : (!string.IsNullOrWhiteSpace(st.TextColorHex) && TryParseColor(st.TextColorHex, out var tc)
                                        ? new XSolidBrush(tc)
                                        : XBrushes.Black);

                                var state = gfx.Save();
                                gfx.IntersectClip(new XRect(x + 2, y, Math.Max(4, cellW - 4), cellH));
                                gfx.DrawString(text, cellFont, brush, new XRect(x + 4, y, Math.Max(4, cellW - 8), cellH), fmt);
                                gfx.Restore(state);
                            }
                        }
                        y += rowHeight;
                    }
                }
                finally
                {
                    gfx.Dispose();
                }
            }

            doc.Save(tempPath);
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

    private static bool TryParseColor(string hex, out XColor color)
    {
        color = XColors.Black;
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            color = XColor.FromArgb(r, g, b);
            return true;
        }
        return false;
    }

    private sealed class SheetFontResolver : IFontResolver
    {
        public static void EnsureRegistered()
        {
            lock (SystemFontLocator.GlobalResolverLock)
            {
                GlobalFontSettings.FontResolver ??= new SheetFontResolver();
            }
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var (faceKey, simBold, simItalic) = SystemFontLocator.ResolveTypeface(familyName, isBold, isItalic);
            return new FontResolverInfo(faceKey, mustSimulateBold: simBold, mustSimulateItalic: simItalic);
        }

        public byte[]? GetFont(string faceName) => SystemFontLocator.GetFontBytes(faceName);
    }
}
