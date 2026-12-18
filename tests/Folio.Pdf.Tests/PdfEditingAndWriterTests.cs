using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using Folio.Pdf.Tests.Helpers;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfEditingAndWriterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_edit_{Guid.NewGuid():N}");
    private readonly PdfRenderScheduler _scheduler = new(new PdfiumPageRenderer());
    private readonly PdfDocumentLoader _loader = new();
    private readonly PdfSearchService _search = new();
    private readonly PdfDocumentWriter _writer;

    public PdfEditingAndWriterTests()
    {
        _writer = new PdfDocumentWriter(_scheduler);
    }

    [Fact]
    public async Task Reorder_Rotate_Delete_And_UndoRedo_WorkEndToEnd()
    {
        var path = CreateNumberedPdf("edit_ops.pdf", ["ALPHA-ONE", "BETA-TWO", "GAMMA-THREE"]);
        var model = await _loader.LoadAsync(path);
        await using var session = new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);

        Assert.False(session.IsDirty);

        // Move page 1 ("ALPHA-ONE") to the end -> [BETA, GAMMA, ALPHA]
        session.ReorderPage(0, 2);
        // Rotate first page ("BETA-TWO") 90 CW
        session.RotatePage(0, 90);
        // Delete last page ("ALPHA-ONE") -> [BETA, GAMMA]
        Assert.True(session.DeletePage(2));
        Assert.True(session.IsDirty);
        Assert.Equal(2, session.PageCount);

        // Undo delete -> back to 3 pages
        Assert.True(session.Undo());
        Assert.Equal(3, session.PageCount);

        // Redo delete -> back to 2 pages
        Assert.True(session.Redo());
        Assert.Equal(2, session.PageCount);

        // Atomic in-place Save (overwrite open source file)
        await session.SaveAsync();
        Assert.False(session.IsDirty);
        Assert.Equal(2, session.PageCount);

        // Verify saved bytes via PdfPig
        using var verify = PdfDocument.Open(path);
        Assert.Equal(2, verify.NumberOfPages);
        Assert.Contains("BETA-TWO", verify.GetPage(1).Text, StringComparison.Ordinal);
        Assert.Equal(90, verify.GetPage(1).Rotation.Value);
        Assert.Contains("GAMMA-THREE", verify.GetPage(2).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InsertPdf_MergesExternalPagesAndSavesCleanly()
    {
        var pathA = CreateNumberedPdf("doc_a.pdf", ["FIRST-A"]);
        var pathB = CreateNumberedPdf("doc_b.pdf", ["SECOND-B", "THIRD-B"]);
        var outPath = Path.Combine(_tempDir, "merged.pdf");

        var model = await _loader.LoadAsync(pathA);
        await using var session = new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);

        var inserted = await session.InsertPdfAsync(pathB, 1);
        Assert.Equal(2, inserted);
        Assert.Equal(3, session.PageCount);

        await session.SaveAsAsync(outPath);

        using var verify = PdfDocument.Open(outPath);
        Assert.Equal(3, verify.NumberOfPages);
        Assert.Contains("FIRST-A", verify.GetPage(1).Text, StringComparison.Ordinal);
        Assert.Contains("SECOND-B", verify.GetPage(2).Text, StringComparison.Ordinal);
        Assert.Contains("THIRD-B", verify.GetPage(3).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrueRedaction_PermanentlyRemovesTextOnRedactedPageOnly()
    {
        var path = CreateNumberedPdf("secret.pdf", ["PUBLIC-HEADER SECRET-SSN-9981", "SAFE-PAGE-TWO-TEXT"]);
        var outPath = Path.Combine(_tempDir, "redacted.pdf");

        var model = await _loader.LoadAsync(path);
        await using var session = new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);

        // Locate the secret word using PdfSearchService
        var matches = await session.SearchAsync("SECRET-SSN-9981");
        var match = Assert.Single(matches);
        Assert.Equal(0, match.LogicalPageIndex);

        // Mark redaction covering the secret bounding box
        session.AddAnnotation(match.PageId, new RedactionAnnotation("r1", match.Rects[0]));
        Assert.True(session.HasPendingRedactions);

        await session.SaveAsAsync(outPath);
        Assert.False(session.HasPendingRedactions);

        // Reopen with PdfPig: page 1 was burned to pixels -> secret string MUST NOT exist!
        // Page 2 had no redactions -> MUST stay vector with extractable text!
        using var verify = PdfDocument.Open(outPath);
        Assert.Equal(2, verify.NumberOfPages);
        Assert.DoesNotContain("SECRET-SSN-9981", verify.GetPage(1).Text, StringComparison.Ordinal);
        Assert.Contains("SAFE-PAGE-TWO-TEXT", verify.GetPage(2).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnnotationsAndWatermark_SaveWithoutErrorAndPreserveText()
    {
        var path = CreateNumberedPdf("annotated.pdf", ["REPORT-BODY"]);
        var outPath = Path.Combine(_tempDir, "annotated_out.pdf");

        var model = await _loader.LoadAsync(path);
        await using var session = new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);
        var pageId = model.Pages[0].Id;

        session.SetWatermark(new PdfWatermarkOptions("CONFIDENTIAL"));
        session.AddAnnotation(pageId, new HighlightAnnotation("h1", new NormalizedRect(0.1, 0.1, 0.3, 0.04)));
        session.AddAnnotation(pageId, new RectAnnotation("b1", new NormalizedRect(0.1, 0.2, 0.4, 0.1)));
        session.AddAnnotation(pageId, new TextAnnotation("t1", 0.1, 0.35, "Reviewed by QA"));
        session.AddAnnotation(pageId, new InkAnnotation("i1", [new(0.2, 0.5), new(0.3, 0.52), new(0.4, 0.48)]));

        await session.SaveAsAsync(outPath);

        Assert.True(File.Exists(outPath));
        using var verify = PdfDocument.Open(outPath);
        Assert.Single(verify.GetPages());
        Assert.Contains("REPORT-BODY", verify.GetPage(1).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchService_FindsMultiWordPhrasesAcrossPages()
    {
        var path = TestPdfFactory.CreateRichSamplePdf(_tempDir, pageCount: 3);
        var model = await _loader.LoadAsync(path);

        var matches = await _search.SearchAsync(model, "LRU cache");
        Assert.Equal(3, matches.Count);
        Assert.All(matches, m => Assert.NotEmpty(m.Rects));
    }

    private string CreateNumberedPdf(string fileName, string[] pageTexts)
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, fileName);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.HelveticaBold);

        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText(text, 16, new PdfPoint(72, 720), font);
        }

        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
