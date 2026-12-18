using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Tests.Helpers;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfiumPageRendererTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_render_{Guid.NewGuid():N}");

    [Fact]
    public void RenderPage_ProducesNonEmptyBgraBitmapWithContent()
    {
        var path = TestPdfFactory.CreateRichSamplePdf(_tempDir, pageCount: 2);
        var exportPath = Environment.GetEnvironmentVariable("FOLIO_EXPORT_SAMPLE_PDF");
        if (!string.IsNullOrWhiteSpace(exportPath))
        {
            var exportDir = Path.GetDirectoryName(exportPath)!;
            TestPdfFactory.CreateRichSamplePdf(exportDir, pageCount: 5, fileName: Path.GetFileName(exportPath));
        }
        var renderer = new PdfiumPageRenderer();

        var rendered = renderer.RenderPage(path, sourcePageIndex: 0, dpi: 96, rotationDegrees: 0);

        Assert.True(rendered.Width > 500, $"Expected width > 500 at 96 DPI, got {rendered.Width}");
        Assert.True(rendered.Height > 700, $"Expected height > 700 at 96 DPI, got {rendered.Height}");
        Assert.Equal(rendered.Height * rendered.Stride, rendered.BgraPixels.Length);

        // Verify the rendered image is not completely blank/white (at least some dark pixels exist).
        var darkPixels = 0;
        for (var i = 0; i < rendered.BgraPixels.Length; i += 4)
        {
            if (rendered.BgraPixels[i] < 120 && rendered.BgraPixels[i + 1] < 120 && rendered.BgraPixels[i + 2] < 120)
                darkPixels++;
        }

        Assert.True(darkPixels > 500, $"Expected visible rendered content (>500 dark pixels), got {darkPixels}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
