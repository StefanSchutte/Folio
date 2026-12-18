using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfEdgeCaseTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_pdf_edge_{Guid.NewGuid():N}");
    private readonly PdfRenderScheduler _scheduler = new(new PdfiumPageRenderer());
    private readonly PdfDocumentLoader _loader = new();
    private readonly PdfSearchService _search = new();
    private readonly PdfDocumentWriter _writer;

    public PdfEdgeCaseTests() => _writer = new PdfDocumentWriter(_scheduler);

    [Fact]
    public async Task DeletePage_RefusesToDeleteLastRemainingPage()
    {
        var path = CreatePdf("single.pdf", ["ONLY-PAGE"]);
        await using var session = await OpenSession(path);

        Assert.False(session.DeletePage(0));
        Assert.Equal(1, session.PageCount);
        Assert.False(session.IsDirty);
    }

    [Fact]
    public async Task RotatePage_Wraps360AndSwapsEffectiveDimensions()
    {
        var path = CreatePdf("rot.pdf", ["HELLO"]);
        await using var session = await OpenSession(path);

        var origW = session.Model.Pages[0].EffectiveWidthPoints;
        var origH = session.Model.Pages[0].EffectiveHeightPoints;

        session.RotatePage(0, -90);
        Assert.Equal(270, session.Model.Pages[0].RotationDegrees);
        Assert.Equal(origH, session.Model.Pages[0].EffectiveWidthPoints);
        Assert.Equal(origW, session.Model.Pages[0].EffectiveHeightPoints);

        session.RotatePage(0, 90);
        Assert.Equal(0, session.Model.Pages[0].RotationDegrees);
        Assert.Equal(origW, session.Model.Pages[0].EffectiveWidthPoints);
    }

    [Fact]
    public async Task ExtractPagesAsync_WritesOnlySelectedSubset()
    {
        var path = CreatePdf("multi.pdf", ["P1", "P2", "P3", "P4"]);
        var outPath = Path.Combine(_tempDir, "subset.pdf");
        await using var session = await OpenSession(path);

        await session.ExtractPagesAsync([1, 3], outPath);
        using var verify = PdfDocument.Open(outPath);
        Assert.Equal(2, verify.NumberOfPages);
        Assert.Contains("P2", verify.GetPage(1).Text, StringComparison.Ordinal);
        Assert.Contains("P4", verify.GetPage(2).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnnotationsAndWatermark_UndoRedoTracksDirtyAndBranching()
    {
        var path = CreatePdf("ann.pdf", ["BODY"]);
        await using var session = await OpenSession(path);
        var pageId = session.Model.Pages[0].Id;

        var hl = new HighlightAnnotation("h1", new NormalizedRect(0.1, 0.1, 0.2, 0.05));
        session.AddAnnotation(pageId, hl);
        session.SetWatermark(new PdfWatermarkOptions("DRAFT"));
        Assert.True(session.IsDirty);
        Assert.Single(session.Model.Pages[0].Annotations);
        Assert.Equal("DRAFT", session.Model.Watermark?.Text);

        session.Undo();
        Assert.Null(session.Model.Watermark);
        session.Undo();
        Assert.Empty(session.Model.Pages[0].Annotations);
        Assert.False(session.IsDirty); // back to clean state!

        session.Redo();
        Assert.True(session.IsDirty);
        session.RemoveAnnotation(pageId, hl);
        Assert.Empty(session.Model.Pages[0].Annotations);
        session.Undo();
        Assert.Single(session.Model.Pages[0].Annotations);
    }

    [Fact]
    public async Task Redaction_DoesNotLeaveTemporaryHighDpiBitmapInCache()
    {
        var path = CreatePdf("redact_cache.pdf", ["TOP-SECRET-TOKEN"]);
        var outPath = Path.Combine(_tempDir, "redact_cache_out.pdf");
        await using var session = await OpenSession(path);

        var matches = await session.SearchAsync("TOP-SECRET-TOKEN");
        session.AddAnnotation(matches[0].PageId, new RedactionAnnotation("r1", matches[0].Rects[0]));

        var beforeEntries = _scheduler.GetCacheStats().EntryCount;
        await session.SaveAsAsync(outPath);
        var afterEntries = _scheduler.GetCacheStats().EntryCount;

        Assert.Equal(beforeEntries, afterEntries);
    }

    [Fact]
    public async Task SearchService_HandlesEmptyNoMatchAndRotatedPages()
    {
        var path = CreatePdf("search.pdf", ["FINDME-NOW"]);
        await using var session = await OpenSession(path);

        Assert.Empty(await session.SearchAsync("   "));
        Assert.Empty(await session.SearchAsync("DOES-NOT-EXIST"));

        var m0 = Assert.Single(await session.SearchAsync("FINDME"));
        session.RotatePage(0, 90);
        var m90 = Assert.Single(await session.SearchAsync("FINDME"));
        // After 90 deg rotation, X becomes 1 - Bottom
        Assert.Equal(1 - m0.Rects[0].Bottom, m90.Rects[0].X, precision: 4);

        session.RotatePage(0, 90);
        var m180 = Assert.Single(await session.SearchAsync("FINDME"));
        Assert.Equal(1 - m0.Rects[0].Right, m180.Rects[0].X, precision: 4);

        session.RotatePage(0, 90);
        var m270 = Assert.Single(await session.SearchAsync("FINDME"));
        Assert.Equal(m0.Rects[0].Y, m270.Rects[0].X, precision: 4);
    }

    [Fact]
    public async Task Module_DisposeEvictsDocumentFromCache()
    {
        var path = CreatePdf("evict.pdf", ["CACHE-TEST"]);
        var module = new PdfDocumentModule(_loader, _scheduler, _writer, _search);
        Assert.True(((Folio.Core.Abstractions.IDocumentModule)module).CanOpen(path));
        Assert.False(((Folio.Core.Abstractions.IDocumentModule)module).CanOpen("notes.md"));

        var session = (PdfDocumentSession)await module.OpenAsync(path);
        await session.RenderPageAsync(0, 72, RenderPriority.VisibleViewport);
        Assert.True(_scheduler.GetCacheStats().EntryCount >= 1);

        await session.DisposeAsync();
        Assert.Equal(0, _scheduler.GetCacheStats().EntryCount);
    }

    [Fact]
    public async Task Writer_ThrowsOnEmptyPagesAndLeavesNoTempFiles()
    {
        Directory.CreateDirectory(_tempDir);
        var empty = new PdfDocumentModel("d", "x.pdf", new PdfDocumentMetadata(null, null, null, null, null, 0, 0), []);
        var dest = Path.Combine(_tempDir, "should_not_exist.pdf");

        await Assert.ThrowsAsync<InvalidOperationException>(() => _writer.SaveAsync(empty, dest));
        Assert.False(File.Exists(dest));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.folio.tmp"));
    }

    private async Task<PdfDocumentSession> OpenSession(string path)
    {
        var model = await _loader.LoadAsync(path);
        return new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);
    }

    private string CreatePdf(string fileName, string[] pageTexts)
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, fileName);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText(text, 14, new PdfPoint(72, 720), font);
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
