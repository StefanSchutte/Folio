using Folio.Core.Abstractions;
using Folio.Slides.Core.IO;
using Folio.Slides.Core.Models;
using Folio.Slides.Core.Services;
using UglyToad.PdfPig;
using Xunit;

namespace Folio.Slides.Tests;

public sealed class SlidesEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_slides_{Guid.NewGuid():N}");

    [Fact]
    public async Task PptxSerializer_RoundTripsSlidesShapesTextNotesAndPdfExport()
    {
        Directory.CreateDirectory(_tempDir);
        var pptxPath = Path.Combine(_tempDir, "pitch.pptx");
        var pdfPath = Path.Combine(_tempDir, "pitch.pdf");

        await using var session = SlideDocumentModule.CreateNew(withSample: true);
        Assert.Equal("folio.slides", session.ModuleId);
        Assert.True(session.CanSave);
        Assert.True(session.CanPrint);
        Assert.Equal(4, session.Model.Slides.Count);
        Assert.False(session.IsDirty);

        // Undoable slide add
        session.ExecuteEdit("Add Slide", () => session.Model.Slides.Add(new SlidePage { Notes = "Extra" }));
        Assert.Equal(5, session.Model.Slides.Count);
        Assert.True(session.IsDirty);
        Assert.True(session.Undo());
        Assert.Equal(4, session.Model.Slides.Count);
        Assert.False(session.IsDirty);

        await session.SaveAsAsync(pptxPath);
        Assert.True(File.Exists(pptxPath));
        Assert.Equal("pitch.pptx", session.Title);

        var loaded = PptxSerializer.Load(pptxPath);
        Assert.Equal("pitch", loaded.Title);
        Assert.Equal(4, loaded.Slides.Count);
        Assert.Contains("Folio Document Suite", loaded.Slides[0].Elements.Select(e => e.Text));
        Assert.Contains("Avalonia", loaded.Slides[0].Notes, StringComparison.Ordinal);
        Assert.Contains(loaded.Slides[3].Elements, e => e.Kind == SlideElementKind.Ellipse);

        var converter = new SlidesToPdfConverter();
        await converter.ConvertAsync(new ConversionRequest(pptxPath, pdfPath, ".pptx", ".pdf"));
        using (var pdf = PdfDocument.Open(pdfPath))
        {
            Assert.Equal(4, pdf.NumberOfPages);
            var words = string.Join(' ', pdf.GetPage(1).GetWords().Select(w => w.Text));
            Assert.Contains("Folio", words, StringComparison.Ordinal);
            Assert.Contains("Suite", words, StringComparison.Ordinal);
        }

        var printable = await session.PrepareForPrintAsync();
        Assert.NotNull(printable);
        Assert.True(printable!.DeleteAfterPrint);
        Assert.True(File.Exists(printable.PdfFilePath));
        File.Delete(printable.PdfFilePath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
