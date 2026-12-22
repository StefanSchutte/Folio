using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using Folio.Pdf.Tests.Helpers;
using UglyToad.PdfPig;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfV6PowerPackTests
{
    [Fact]
    public async Task WhiteoutBatesFlatten_PdfToDocx_AndBatchPipeline_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_pdf6_{Guid.NewGuid():N}");
        var batchIn = Path.Combine(dir, "in");
        var batchOut = Path.Combine(dir, "out");
        Directory.CreateDirectory(batchIn);

        try
        {
            var srcPdf = TestPdfFactory.CreateRichSamplePdf(batchIn, pageCount: 2, fileName: "contract.pdf");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(srcPdf);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);

            // Whiteout + Bates numbering + CropAll
            session.AddAnnotation(session.Model.Pages[0].Id, new WhiteoutAnnotation("wo1", new NormalizedRect(0.1, 0.1, 0.2, 0.05)));
            session.SetBates(new PdfBatesOptions("LEGAL", StartNumber: 10, Digits: 6));
            session.SetCropAllPages(new NormalizedRect(0.05, 0.05, 0.90, 0.90));

            var savedPath = Path.Combine(dir, "stamped.pdf");
            await session.SaveAsAsync(savedPath);
            using (var pig = PdfDocument.Open(savedPath))
            {
                Assert.Contains("LEGAL-000010", pig.GetPage(1).Text, StringComparison.Ordinal);
                Assert.Contains("LEGAL-000011", pig.GetPage(2).Text, StringComparison.Ordinal);
            }

            // Flatten copy
            var flatPath = Path.Combine(dir, "flattened.pdf");
            await session.FlattenCopyAsync(flatPath, dpi: 120);
            Assert.True(File.Exists(flatPath));

            // PDF -> Editable Word (.docx)
            var docxPath = Path.Combine(dir, "converted.docx");
            await session.ExportToDocxAsync(docxPath);
            Assert.True(File.Exists(docxPath));
            Assert.True(new FileInfo(docxPath).Length > 1000);

            // Offline Batch Pipeline
            var batchRes = await PdfBatchProcessor.ProcessFolderAsync(
                batchIn,
                batchOut,
                new PdfBatchPipelineOptions(Optimize: true, WatermarkText: "INTERNAL", BatesPrefix: "CASE"));
            Assert.Equal(1, batchRes.ProcessedCount);
            Assert.True(File.Exists(Path.Combine(batchOut, "contract.pdf")));
            using (var batchPig = PdfDocument.Open(Path.Combine(batchOut, "contract.pdf")))
            {
                Assert.Contains("CASE-000001", batchPig.GetPage(1).Text, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
