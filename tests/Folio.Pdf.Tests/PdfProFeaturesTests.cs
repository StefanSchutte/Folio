using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfProFeaturesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_pdfpro_{Guid.NewGuid():N}");
    private readonly PdfRenderScheduler _scheduler = new(new PdfiumPageRenderer());
    private readonly PdfDocumentLoader _loader = new();
    private readonly PdfSearchService _search = new();
    private readonly PdfDocumentWriter _writer;

    public PdfProFeaturesTests()
    {
        _writer = new PdfDocumentWriter(_scheduler);
    }

    [Theory]
    [InlineData("1-3, 5", 6, new[] { 0, 1, 2, 4 })]
    [InlineData("4-2, 2, 99", 5, new[] { 1, 2, 3 })]
    [InlineData("", 5, new int[0])]
    [InlineData("abc, 0, -2", 5, new int[0])]
    public void PageRangeParser_HandlesRangesDuplicatesAndBounds(string spec, int count, int[] expected)
    {
        var parsed = PdfPageRangeParser.Parse(spec, count);
        Assert.Equal(expected, parsed);
    }

    [Fact]
    public async Task AnnotationsMoveMetadataPageNumbersPngTextAndPrint_WorkEndToEnd()
    {
        Directory.CreateDirectory(_tempDir);
        var srcPath = CreateSamplePdf("pro.pdf", ["PAGE-ONE-HELLO", "PAGE-TWO-WORLD"]);
        var outPath = Path.Combine(_tempDir, "pro_saved.pdf");
        var pngPath = Path.Combine(_tempDir, "page1.png");
        var txtPath = Path.Combine(_tempDir, "extracted.txt");

        var model = await _loader.LoadAsync(srcPath);
        await using var session = new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);

        // Clean print returns original file without DeleteAfterPrint
        var cleanPrint = await session.PrepareForPrintAsync();
        Assert.NotNull(cleanPrint);
        Assert.False(cleanPrint!.DeleteAfterPrint);
        Assert.Equal(Path.GetFullPath(srcPath), Path.GetFullPath(cleanPrint.PdfFilePath));

        var pageId = session.Model.Pages[0].Id;
        var ellipse = new EllipseAnnotation("e1", new NormalizedRect(0.1, 0.1, 0.2, 0.15), "#2563EB", 2.0);
        var arrow = new ArrowAnnotation("a1", new NormalizedPoint(0.2, 0.4), new NormalizedPoint(0.5, 0.6), "#EF4444", 2.0);
        var stamp = new StampAnnotation("s1", 0.5, 0.2, "APPROVED", "#16A34A");
        session.AddAnnotation(pageId, ellipse);
        session.AddAnnotation(pageId, arrow);
        session.AddAnnotation(pageId, stamp);

        // Move ellipse and verify + undo
        session.MoveAnnotation(pageId, "e1", 0.1, 0.05);
        var moved = Assert.IsType<EllipseAnnotation>(session.Model.Pages[0].Annotations.Single(a => a.Id == "e1"));
        Assert.Equal(0.2, moved.Rect.X, 4);
        Assert.Equal(0.15, moved.Rect.Y, 4);

        session.Undo();
        var undone = Assert.IsType<EllipseAnnotation>(session.Model.Pages[0].Annotations.Single(a => a.Id == "e1"));
        Assert.Equal(0.1, undone.Rect.X, 4);

        // Metadata update
        session.UpdateMetadata("Folio Spec", "Stefan", "Testing");
        Assert.Equal("Folio Spec", session.Model.Metadata.Title);
        Assert.Equal("Stefan", session.Model.Metadata.Author);

        // Page numbers
        session.SetAddPageNumbers(true);
        Assert.True(session.IsDirty);

        // Dirty print creates temporary PDF
        var dirtyPrint = await session.PrepareForPrintAsync();
        Assert.NotNull(dirtyPrint);
        Assert.True(dirtyPrint!.DeleteAfterPrint);
        Assert.True(File.Exists(dirtyPrint.PdfFilePath));
        File.Delete(dirtyPrint.PdfFilePath);

        // Save and verify metadata + stamp + page number text persisted
        await session.SaveAsAsync(outPath);
        Assert.False(session.IsDirty);
        Assert.Equal("Folio Spec", session.Model.Metadata.Title);

        using (var verify = PdfDocument.Open(outPath))
        {
            var p1Text = verify.GetPage(1).Text;
            Assert.Contains("APPROVED", p1Text, StringComparison.Ordinal);
            Assert.Contains("Page 1 of 2", p1Text, StringComparison.Ordinal);
            Assert.Contains("Page 2 of 2", verify.GetPage(2).Text, StringComparison.Ordinal);
        }

        // Export PNG (verify PNG signature)
        await session.ExportPageAsPngAsync(0, pngPath, dpi: 96);
        var pngBytes = await File.ReadAllBytesAsync(pngPath);
        Assert.True(pngBytes.Length > 100);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, pngBytes[..4]);

        // Extract all text
        await session.ExtractAllTextAsync(txtPath);
        var extracted = await File.ReadAllTextAsync(txtPath);
        Assert.Contains("PAGE-ONE-HELLO", extracted, StringComparison.Ordinal);
        Assert.Contains("PAGE-TWO-WORLD", extracted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PasswordProtectionAndBatchPngExport_Work()
    {
        Directory.CreateDirectory(_tempDir);
        var srcPath = CreateSamplePdf("enc_src.pdf", ["SECRET-ONE", "SECRET-TWO"]);
        var encPath = Path.Combine(_tempDir, "encrypted.pdf");
        var pngDir = Path.Combine(_tempDir, "pngs");

        var model = await _loader.LoadAsync(srcPath);
        await using var session = new PdfDocumentSession(model, _scheduler, _loader, _writer, _search);

        await session.ExportAllPagesAsPngAsync(pngDir, dpi: 72);
        Assert.Equal(2, Directory.GetFiles(pngDir, "*.png").Length);

        // Save encrypted PDF via writer directly (session.SaveAsAsync reloads via PdfPig without password)
        session.SetPassword("folio123");
        await _writer.SaveAsync(session.Model, encPath);
        Assert.True(File.Exists(encPath));
        Assert.ThrowsAny<Exception>(() => PdfDocument.Open(encPath));
        using var unlocked = PdfDocument.Open(encPath, new ParsingOptions { Password = "folio123" });
        Assert.Equal(2, unlocked.NumberOfPages);
    }

    private string CreateSamplePdf(string name, string[] pages)
    {
        var path = Path.Combine(_tempDir, name);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            var page = builder.AddPage(595, 842);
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
