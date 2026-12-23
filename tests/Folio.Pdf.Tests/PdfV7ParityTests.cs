using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using Folio.Pdf.Tests.Helpers;
using UglyToad.PdfPig;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfV7ParityTests
{
    [Fact]
    public async Task ResizeAnnotation_And_UpdateTextAnnotation_UndoRedoCleanly()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_pdf7_ann_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var srcPdf = TestPdfFactory.CreateRichSamplePdf(dir, pageCount: 1, fileName: "ann.pdf");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(srcPdf);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);
            var pageId = session.Model.Pages[0].Id;

            var rectAnn = new RectAnnotation("r1", new NormalizedRect(0.1, 0.1, 0.2, 0.2), "#EF4444", 3.5);
            session.AddAnnotation(pageId, rectAnn);
            session.ResizeAnnotation(pageId, "r1", new NormalizedRect(0.15, 0.15, 0.4, 0.3));
            var resized = Assert.IsType<RectAnnotation>(session.Model.Pages[0].Annotations[0]);
            Assert.Equal(0.4, resized.Rect.Width, 3);
            Assert.Equal(3.5, resized.StrokeWidth, 3);

            Assert.True(session.Undo());
            var restored = Assert.IsType<RectAnnotation>(session.Model.Pages[0].Annotations[0]);
            Assert.Equal(0.2, restored.Rect.Width, 3);
            Assert.True(session.Redo());

            var txtAnn = new TextAnnotation("t1", 0.2, 0.2, "Initial", 14, "#111827");
            session.AddAnnotation(pageId, txtAnn);
            session.UpdateTextAnnotation(pageId, "t1", "Updated Note", 18, "#2563EB");
            var updated = Assert.IsType<TextAnnotation>(session.Model.Pages[0].Annotations[1]);
            Assert.Equal("Updated Note", updated.Text);
            Assert.Equal(18, updated.FontSize);
            Assert.Equal("#2563EB", updated.ColorHex);

            Assert.True(session.Undo());
            var reverted = Assert.IsType<TextAnnotation>(session.Model.Pages[0].Annotations[1]);
            Assert.Equal("Initial", reverted.Text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task RegexSearch_ExtractTextInRegion_And_BatchRedaction_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_pdf7_regex_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var srcPdf = TestPdfFactory.CreateRichSamplePdf(dir, pageCount: 2, fileName: "regex.pdf");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(srcPdf);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);

            // Regex search for "Page \d"
            var matches = await session.SearchAsync(@"Page\s+\d", useRegex: true);
            Assert.NotEmpty(matches);

            // Interactive text selection over the whole first page
            var selection = await session.ExtractTextInRegionAsync(session.Model.Pages[0].Id, new NormalizedRect(0, 0, 1, 1));
            Assert.NotNull(selection);
            Assert.False(string.IsNullOrWhiteSpace(selection.Text));
            Assert.NotEmpty(selection.Rects);

            // Mark all regex matches for redaction (undoable)
            var marked = session.MarkMatchesForRedaction(matches);
            Assert.True(marked > 0);
            Assert.True(session.HasPendingRedactions);

            Assert.True(session.Undo());
            Assert.False(session.HasPendingRedactions);
            Assert.True(session.Redo());
            Assert.True(session.HasPendingRedactions);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task PageOrganizer_HeadersFooters_SplitEveryN_And_SanitizePrivacy_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_pdf7_org_{Guid.NewGuid():N}");
        var splitDir = Path.Combine(dir, "split");
        Directory.CreateDirectory(dir);
        try
        {
            var srcPdf = TestPdfFactory.CreateRichSamplePdf(dir, pageCount: 3, fileName: "doc.pdf");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(srcPdf);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);

            // Insert blank page, duplicate page 0, reverse order
            session.InsertBlankPage(1);
            Assert.Equal(4, session.PageCount);
            Assert.True(session.Model.Pages[1].IsBlankPage);

            // Render blank page cleanly without touching PDFium
            var blankRender = await session.RenderPageAsync(1, 72, RenderPriority.VisibleViewport);
            Assert.True(blankRender.Width > 100 && blankRender.Height > 100);

            session.DuplicatePage(0);
            Assert.Equal(5, session.PageCount);

            session.ReverseAllPages();
            Assert.Equal(5, session.PageCount);

            // Custom headers & footers
            session.SetHeaderFooter(new PdfHeaderFooterOptions(
                LeftHeader: "ACME CORP",
                CenterFooter: "Page {page} of {pages}"));

            var savedPath = Path.Combine(dir, "organized.pdf");
            await session.SaveAsAsync(savedPath);
            using (var pig = PdfDocument.Open(savedPath))
            {
                Assert.Equal(5, pig.NumberOfPages);
                Assert.Contains("ACME CORP", pig.GetPage(1).Text, StringComparison.Ordinal);
                Assert.Contains("Page 1 of 5", pig.GetPage(1).Text, StringComparison.Ordinal);
            }

            // Split every 2 pages -> 3 chunks (2, 2, 1)
            var chunks = await session.SplitEveryNPagesAsync(2, splitDir);
            Assert.Equal(3, chunks);
            Assert.Equal(3, Directory.GetFiles(splitDir, "*.pdf").Length);

            // Privacy Sanitize Copy -> verified 0 leaked extractable characters & stripped metadata
            var sanitizedPath = Path.Combine(dir, "sanitized.pdf");
            var zeroLeaks = await session.SanitizePrivacyAsync(sanitizedPath, dpi: 110);
            Assert.True(zeroLeaks);
            Assert.True(File.Exists(sanitizedPath));
            using (var sanPig = PdfDocument.Open(sanitizedPath))
            {
                Assert.Equal(5, sanPig.NumberOfPages);
                Assert.True(string.IsNullOrWhiteSpace(sanPig.GetPage(1).Text));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
