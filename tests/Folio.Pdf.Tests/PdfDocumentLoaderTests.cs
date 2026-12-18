using Folio.Pdf.Core.Services;
using Folio.Pdf.Tests.Helpers;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfDocumentLoaderTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_tests_{Guid.NewGuid():N}");

    [Fact]
    public async Task LoadAsync_ReadsPageCountDimensionsAndMetadata()
    {
        var path = TestPdfFactory.CreateSamplePdf(_tempDir, pageCount: 4, title: "Quarterly Report");
        var loader = new PdfDocumentLoader();

        var model = await loader.LoadAsync(path);

        Assert.Equal(4, model.Pages.Count);
        Assert.Equal("Quarterly Report", model.Metadata.Title);
        Assert.Equal("Folio Tests", model.Metadata.Author);
        Assert.True(model.Metadata.FileSizeBytes > 0);
        Assert.InRange(model.Pages[0].WidthPoints, 594, 596);
        Assert.InRange(model.Pages[0].HeightPoints, 841, 843);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
