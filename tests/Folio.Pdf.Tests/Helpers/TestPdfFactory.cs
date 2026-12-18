using PdfSharp.Pdf;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Folio.Pdf.Tests.Helpers;

internal static class TestPdfFactory
{
    public static string CreateSamplePdf(string directory, int pageCount = 5, string? title = "Folio Test Document")
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"sample_{Guid.NewGuid():N}.pdf");

        using var doc = new PdfDocument();
        if (title is not null)
            doc.Info.Title = title;
        doc.Info.Author = "Folio Tests";

        for (var i = 0; i < pageCount; i++)
        {
            var page = doc.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(595);  // A4 width
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(842); // A4 height
        }

        doc.Save(path);
        return path;
    }

    public static string CreateRichSamplePdf(string directory, int pageCount = 4, string? fileName = null)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName ?? $"rich_{Guid.NewGuid():N}.pdf");

        var builder = new PdfDocumentBuilder();
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        var regular = builder.AddStandard14Font(Standard14Font.Helvetica);
        var mono = builder.AddStandard14Font(Standard14Font.Courier);

        for (var i = 1; i <= pageCount; i++)
        {
            var page = builder.AddPage(PageSize.A4);

            // Dark accent header banner
            page.SetTextAndFillColor(27, 30, 36);
            page.DrawRectangle(new PdfPoint(0, 742), 595, 100, fill: true);

            page.SetTextAndFillColor(255, 255, 255);
            page.AddText($"FOLIO DOCUMENT SUITE  |  PAGE {i} OF {pageCount}", 18, new PdfPoint(48, 795), bold);
            page.SetTextAndFillColor(180, 196, 220);
            page.AddText("Architecture Overview & Sample Rendered Specification", 11, new PdfPoint(48, 768), regular);

            // Body section
            page.SetTextAndFillColor(25, 30, 40);
            page.AddText($"Section {i}. Modular PDF Rendering Pipeline", 15, new PdfPoint(48, 690), bold);

            page.SetTextAndFillColor(60, 68, 82);
            var lines = new[]
            {
                "This document is generated programmatically to verify end-to-end PDFium rasterization,",
                "font crispness, zoom scaling, thumbnail generation, and LRU bitmap caching in Folio.",
                "",
                "Key properties tested on this page:",
                "  1. Priority-queued single-consumer rendering (VisibleViewport > Prefetch > Thumbnail).",
                "  2. Byte-bounded LRU cache eviction (192 MB default budget) with live hit-rate telemetry.",
                "  3. Quantized DPI selection so minor zoom changes reuse cached raster buffers.",
                "  4. Clean BGRA8888 pixel transfer into Avalonia WriteableBitmap with zero PNG round-trip."
            };

            var y = 656.0;
            foreach (var line in lines)
            {
                if (!string.IsNullOrEmpty(line))
                    page.AddText(line, 11, new PdfPoint(48, y), regular);
                y -= 18;
            }

            // Callout box (no harsh black border)
            page.SetStrokeColor(210, 224, 248);
            page.SetTextAndFillColor(235, 243, 255);
            page.DrawRectangle(new PdfPoint(48, 410), 499, 74, lineWidth: 1.0, fill: true);
            page.SetStrokeColor(37, 99, 235);
            page.SetTextAndFillColor(37, 99, 235);
            page.DrawRectangle(new PdfPoint(48, 410), 4, 74, lineWidth: 0.0, fill: true);
            page.SetTextAndFillColor(20, 40, 80);
            page.AddText($"// Benchmark Note — Page {i}", 11, new PdfPoint(68, 456), mono);
            page.SetTextAndFillColor(45, 58, 80);
            page.AddText("All non-redacted pages remain 100% vector; only redacted pages are burned at 300 DPI.", 10.5, new PdfPoint(68, 432), regular);

            // Footer
            page.SetTextAndFillColor(130, 140, 155);
            page.AddText($"Confidential Draft  •  Folio v0.1  •  Page {i}", 9, new PdfPoint(48, 36), regular);
        }

        File.WriteAllBytes(path, builder.Build());
        return path;
    }
}
