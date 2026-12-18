using Folio.Core.Abstractions;
using Folio.Sheets.Core.Engine;
using Folio.Sheets.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Sheets.Core.IO;

/// <summary>
/// Exports a spreadsheet (.csv / .fsheet / live SheetModel) to a cleanly formatted PDF table.
/// Registered in Folio.Core's ConversionRegistry with zero coupling to Folio.Pdf.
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

            var (maxRow, maxCol) = model.GetUsedBounds();
            var colCount = Math.Max(1, Math.Min(maxCol + 1, 10));
            var rowCount = Math.Max(1, maxRow + 1);

            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(colCount > 6 ? 842 : 595);
            page.Height = XUnit.FromPoint(colCount > 6 ? 595 : 842);

            const double margin = 36;
            const double rowHeight = 20;
            var usableW = page.Width.Point - margin * 2;
            var colW = usableW / colCount;
            var headerFont = new XFont("FolioSans", 13, XFontStyleEx.Bold);
            var colFont = new XFont("FolioSans", 8.5, XFontStyleEx.Bold);
            var cellFont = new XFont("FolioSans", 8.5, XFontStyleEx.Regular);
            var gridPen = new XPen(XColor.FromArgb(215, 222, 232), 0.6);
            var headerBg = new XSolidBrush(XColor.FromArgb(238, 242, 248));

            var gfx = XGraphics.FromPdfPage(page);
            double y = margin;
            gfx.DrawString(model.Name, headerFont, XBrushes.Black, new XPoint(margin, y), XStringFormats.TopLeft);
            y += 24;

            void DrawColumnHeaders()
            {
                gfx.DrawRectangle(gridPen, headerBg, margin, y, usableW, rowHeight);
                for (var c = 0; c < colCount; c++)
                {
                    var x = margin + c * colW;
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
                if (y + rowHeight > page.Height.Point - margin)
                {
                    gfx.Dispose();
                    page = doc.AddPage();
                    page.Width = XUnit.FromPoint(colCount > 6 ? 842 : 595);
                    page.Height = XUnit.FromPoint(colCount > 6 ? 595 : 842);
                    gfx = XGraphics.FromPdfPage(page);
                    y = margin;
                    DrawColumnHeaders();
                }

                for (var c = 0; c < colCount; c++)
                {
                    var x = margin + c * colW;
                    gfx.DrawRectangle(gridPen, x, y, colW, rowHeight);
                    var val = model.GetValue(new CellAddress(r, c));
                    var text = val.FormatDisplay();
                    if (!string.IsNullOrEmpty(text))
                    {
                        var fmt = val.IsNumber ? XStringFormats.CenterRight : XStringFormats.CenterLeft;
                        var brush = val.IsError ? XBrushes.Crimson : XBrushes.Black;
                        gfx.DrawString(text.Length > 28 ? text[..27] + "…" : text,
                            r == 0 ? colFont : cellFont, brush, new XRect(x + 4, y, colW - 8, rowHeight), fmt);
                    }
                }
                y += rowHeight;
            }

            gfx.Dispose();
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

    private sealed class SheetFontResolver : IFontResolver
    {
        private static readonly string[] Candidates =
        [
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf"
        ];

        private static readonly object Gate = new();
        private readonly byte[] _fontBytes;

        private SheetFontResolver()
        {
            var found = Candidates.FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException("No supported TrueType font found for PDF export.");
            _fontBytes = File.ReadAllBytes(found);
        }

        public static void EnsureRegistered()
        {
            lock (Gate)
            {
                GlobalFontSettings.FontResolver ??= new SheetFontResolver();
            }
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
            => new("FolioSans", mustSimulateBold: isBold, mustSimulateItalic: isItalic);

        public byte[]? GetFont(string faceName) => _fontBytes;
    }
}
