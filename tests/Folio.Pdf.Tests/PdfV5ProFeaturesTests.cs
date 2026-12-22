using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using Folio.Pdf.Tests.Helpers;
using PdfSharp.Pdf.IO;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfV5ProFeaturesTests
{
    [Fact]
    public async Task CropPageBox_AndOptimizePdf_PersistCorrectly()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_pdf5_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var srcPdf = TestPdfFactory.CreateRichSamplePdf(dir, pageCount: 2);
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(srcPdf);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);

            session.SetPageCrop(0, new NormalizedRect(0.10, 0.10, 0.80, 0.80));
            Assert.NotNull(session.Model.Pages[0].CropBox);
            Assert.True(session.Undo());
            Assert.Null(session.Model.Pages[0].CropBox);
            Assert.True(session.Redo());
            Assert.NotNull(session.Model.Pages[0].CropBox);

            var croppedPath = Path.Combine(dir, "cropped.pdf");
            await session.SaveAsAsync(croppedPath);

            using (var verify = PdfReader.Open(croppedPath, PdfDocumentOpenMode.Import))
            {
                var box = verify.Pages[0].CropBox;
                Assert.True(box.Width < 595 * 0.85, $"Expected cropped width < 505pt, got {box.Width}");
            }

            var optPath = Path.Combine(dir, "optimized.pdf");
            var (before, after) = await session.OptimizeToAsync(optPath);
            Assert.True(before > 0);
            Assert.True(after > 0);
            Assert.True(File.Exists(optPath));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
