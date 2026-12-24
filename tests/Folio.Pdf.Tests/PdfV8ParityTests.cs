using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfV8ParityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_pdf_v8_{Guid.NewGuid():N}");

    [Fact]
    public async Task Preflight_PiiPresets_FormCreator_And_IntegritySeal_WorkEndToEnd()
    {
        PdfProTools.EnsureFontsRegistered();
        Directory.CreateDirectory(_tempDir);
        var srcPdf = Path.Combine(_tempDir, "contract.pdf");
        using (var doc = new PdfDocument())
        {
            doc.Info.Author = "Jane Reviewer";
            doc.Info.Title = "Master Service Agreement";
            var page = doc.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            var font = new XFont("Helvetica", 12, XFontStyleEx.Regular);
            gfx.DrawString("Contact: legal@acme.com | SSN: 123-45-6789 | Date: 2026-12-24", font, XBrushes.Black, new XPoint(40, 80));
            doc.Save(srcPdf);
        }

        // 1. Preflight Inspector
        var preflight = PdfProTools.RunPreflight(srcPdf);
        Assert.Equal(1, preflight.PageCount);
        Assert.True(preflight.HasConsistentPageSizes);
        Assert.True(preflight.HasMetadataLeaks);
        Assert.Contains(preflight.Checks, c => c.Category == "Privacy" && c.Status == "WARN");

        // 2. PII Regex Auto-Detection
        var search = new PdfSearchService();
        var model = new PdfDocumentModel(
            "test-doc",
            srcPdf,
            new PdfDocumentMetadata("Master Service Agreement", "Jane Reviewer", null, null, null, 1, 0),
            [new PdfPageInfo(0, 595, 842)]);
        var emails = await search.SearchAsync(model, PdfProTools.PiiPresets["Emails"], useRegex: true);
        var ssns = await search.SearchAsync(model, PdfProTools.PiiPresets["SSNs / IDs"], useRegex: true);
        Assert.NotEmpty(emails);
        Assert.NotEmpty(ssns);

        // 3. Interactive Form Creator
        var formPdf = Path.Combine(_tempDir, "fillable.pdf");
        PdfProTools.AddInteractiveFormFields(srcPdf, formPdf,
        [
            new PdfNewFormFieldSpec(0, "FullName", IsCheckBox: false, new NormalizedRect(0.1, 0.25, 0.4, 0.05), "Alice"),
            new PdfNewFormFieldSpec(0, "AgreeTerms", IsCheckBox: true, new NormalizedRect(0.1, 0.35, 0.04, 0.04), "Yes")
        ]);
        var preflightForm = PdfProTools.RunPreflight(formPdf);
        Assert.Equal(2, preflightForm.FormFieldCount);

        // 4. Cryptographic Integrity Seal Certificate
        var sealedPdf = Path.Combine(_tempDir, "sealed.pdf");
        var sha = PdfProTools.ExportWithIntegritySeal(srcPdf, sealedPdf, "Stefan Schutte");
        Assert.Equal(64, sha.Length);
        var preflightSealed = PdfProTools.RunPreflight(sealedPdf);
        Assert.Equal(2, preflightSealed.PageCount);
    }

    [Fact]
    public async Task V10_DuplicatePageUniqueId_BookmarkOutlinesRoundTrip_And_BatchAnnotationSingleUndo()
    {
        Directory.CreateDirectory(_tempDir);
        var srcPdf = Path.Combine(_tempDir, "src.pdf");
        using (var doc = new PdfDocument())
        {
            doc.AddPage();
            doc.AddPage();
            doc.Save(srcPdf);
        }

        var loader = new PdfDocumentLoader();
        var model = await loader.LoadAsync(srcPdf);
        var dupCmd = new Folio.Pdf.Core.Commands.DuplicatePageCommand(model, 0);
        dupCmd.Execute();
        Assert.Equal(3, model.Pages.Count);
        Assert.NotEqual(model.Pages[0].Id, model.Pages[1].Id);

        // Batch annotations single undo
        var batch = new Folio.Pdf.Core.Commands.AddBatchAnnotationsCommand(
            "Batch HL",
            model,
            [
                (model.Pages[0].Id, new HighlightAnnotation("h1", new NormalizedRect(0.1, 0.1, 0.2, 0.05))),
                (model.Pages[0].Id, new HighlightAnnotation("h2", new NormalizedRect(0.1, 0.2, 0.2, 0.05)))
            ]);
        batch.Execute();
        Assert.Equal(2, model.Pages[0].Annotations.Count);
        batch.Undo();
        Assert.Empty(model.Pages[0].Annotations);

        // Bookmark persistence through save
        model.Bookmarks.Add(new PdfBookmarkItem("Executive Summary", 1, 0));
        model.Bookmarks.Add(new PdfBookmarkItem("Appendix A", 3, 1));
        var outPdf = Path.Combine(_tempDir, "bookmarked.pdf");
        var writer = new Folio.Pdf.Core.IO.PdfDocumentWriter(new Folio.Pdf.Core.Rendering.PdfRenderScheduler(new Folio.Pdf.Core.Rendering.PdfiumPageRenderer()));
        await writer.SaveAsync(model, outPdf);

        var reloaded = await loader.LoadAsync(outPdf);
        Assert.Contains(reloaded.Bookmarks, b => b.Title == "Executive Summary" && b.PageNumber == 1);
        Assert.Contains(reloaded.Bookmarks, b => b.Title == "Appendix A" && b.PageNumber == 3);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
