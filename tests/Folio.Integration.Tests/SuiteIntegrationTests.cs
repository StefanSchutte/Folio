using Folio.Archive.Core;
using Folio.Archive.Core.Services;
using Folio.Core;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Diff.Core;
using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Docs.Core;
using Folio.Docs.Core.Services;
using Folio.Pdf.Core;
using Folio.Pdf.Core.Services;
using Folio.Photos.Core;
using Folio.Photos.Core.Services;
using Folio.Sheets.Core;
using Folio.Sheets.Core.Services;
using Folio.Slides.Core;
using Folio.Slides.Core.Services;
using Folio.Writer.Core;
using Folio.Writer.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;
using Xunit;

namespace Folio.Integration.Tests;

public sealed class SuiteIntegrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_int_{Guid.NewGuid():N}");

    [Fact]
    public async Task FullDiContainer_RegistersAllModulesConvertersAndCrossSuiteExports()
    {
        Directory.CreateDirectory(_tempDir);

        var services = new ServiceCollection();
        services.AddFolioCore();
        services.AddFolioPdfCore();
        services.AddFolioSheetsCore();
        services.AddFolioDocsCore();
        services.AddFolioWriterCore();
        services.AddFolioPhotosCore();
        services.AddFolioSlidesCore();
        services.AddFolioArchiveCore();
        services.AddFolioDiffCore();
        await using var sp = services.BuildServiceProvider();

        // 1. Module registry has all 8 decoupled modules and all 25 extensions (including v11 .7z, .rar, .zst)
        var modules = sp.GetRequiredService<IModuleRegistry>();
        Assert.Equal(8, modules.Modules.Count);
        Assert.Equal(
            [".7z", ".bmp", ".csv", ".diff", ".docx", ".fbook", ".fsheet", ".fvault", ".gif", ".gz", ".jpeg", ".jpg", ".md", ".patch", ".pdf", ".png", ".pptx", ".rar", ".tar", ".tgz", ".txt", ".webp", ".xlsx", ".zip", ".zst"],
            modules.GetAllSupportedExtensions());
        Assert.Equal("PDF", modules.FindById("folio.pdf")!.DisplayName);
        Assert.Equal("Sheets", modules.FindById("folio.sheets")!.DisplayName);
        Assert.Equal("Markdown", modules.FindById("folio.docs")!.DisplayName);
        Assert.Equal("Writer", modules.FindById("folio.writer")!.DisplayName);
        Assert.Equal("Photos", modules.FindById("folio.photos")!.DisplayName);
        Assert.Equal("Slides", modules.FindById("folio.slides")!.DisplayName);
        Assert.Equal("Archive", modules.FindById("folio.archive")!.DisplayName);
        Assert.Equal("Diff", modules.FindById("folio.diff")!.DisplayName);

        // 2. Conversion registry has all 12 cross-suite PDF converters
        var converters = sp.GetRequiredService<IConversionRegistry>();
        Assert.NotNull(converters.Find(".csv", ".pdf"));
        Assert.NotNull(converters.Find(".fsheet", ".pdf"));
        Assert.NotNull(converters.Find(".xlsx", ".pdf"));
        Assert.NotNull(converters.Find(".md", ".pdf"));
        Assert.NotNull(converters.Find(".txt", ".pdf"));
        Assert.NotNull(converters.Find(".docx", ".pdf"));
        Assert.NotNull(converters.Find(".pptx", ".pdf"));
        Assert.NotNull(converters.Find(".png", ".pdf"));
        Assert.NotNull(converters.Find(".jpg", ".pdf"));
        Assert.NotNull(converters.Find(".jpeg", ".pdf"));
        Assert.NotNull(converters.Find(".webp", ".pdf"));
        Assert.NotNull(converters.Find(".bmp", ".pdf"));

        // 3. Cross-suite pipeline: Sheets -> .fsheet -> PDF -> open in PDF Studio -> verify text
        var sheetPath = Path.Combine(_tempDir, "budget.fsheet");
        var sheetPdfPath = Path.Combine(_tempDir, "budget.pdf");
        await using (var sheetSession = SheetDocumentModule.CreateNew(withSampleBudget: true))
        {
            await sheetSession.SaveAsAsync(sheetPath);
        }

        await converters.Find(".fsheet", ".pdf")!.ConvertAsync(
            new ConversionRequest(sheetPath, sheetPdfPath, ".fsheet", ".pdf"));

        await using (var pdfSession = (PdfDocumentSession)await modules.FindForFile(sheetPdfPath)!.OpenAsync(sheetPdfPath))
        {
            Assert.True(pdfSession.PageCount >= 1);
            var matches = await pdfSession.SearchAsync("2320");
            Assert.NotEmpty(matches);
        }

        // 4. Cross-suite pipeline: Docs -> .md -> PDF -> open in PDF Studio -> verify text
        var docPath = Path.Combine(_tempDir, "brief.md");
        var docPdfPath = Path.Combine(_tempDir, "brief.pdf");
        await using (var docSession = DocDocumentModule.CreateNew(withSample: true))
        {
            await docSession.SaveAsAsync(docPath);
        }

        await converters.Find(".md", ".pdf")!.ConvertAsync(
            new ConversionRequest(docPath, docPdfPath, ".md", ".pdf"));

        await using (var pdfSession = (PdfDocumentSession)await modules.FindForFile(docPdfPath)!.OpenAsync(docPdfPath))
        {
            Assert.True(pdfSession.PageCount >= 1);
            using var pig = PdfDocument.Open(docPdfPath);
            Assert.Contains("Folio Architecture Brief", pig.GetPage(1).Text, StringComparison.Ordinal);
        }

        // 5. Cross-suite pipeline: Sheets -> .xlsx -> PDF -> open in PDF Studio
        var xlsxPath = Path.Combine(_tempDir, "budget.xlsx");
        var xlsxPdfPath = Path.Combine(_tempDir, "budget_xlsx.pdf");
        await using (var sheetSession = SheetDocumentModule.CreateNew(withSampleBudget: true))
        {
            await sheetSession.SaveAsAsync(xlsxPath);
        }
        await converters.Find(".xlsx", ".pdf")!.ConvertAsync(
            new ConversionRequest(xlsxPath, xlsxPdfPath, ".xlsx", ".pdf"));
        await using (var pdfSession = (PdfDocumentSession)await modules.FindForFile(xlsxPdfPath)!.OpenAsync(xlsxPdfPath))
        {
            Assert.True(pdfSession.PageCount >= 1);
            Assert.NotEmpty(await pdfSession.SearchAsync("2320"));
        }

        // 6. Cross-suite pipeline: Writer -> .docx -> PDF -> open in PDF Studio
        var docxPath = Path.Combine(_tempDir, "proposal.docx");
        var docxPdfPath = Path.Combine(_tempDir, "proposal.pdf");
        await using (var writerSession = WriterDocumentModule.CreateNew(withSample: true))
        {
            await writerSession.SaveAsAsync(docxPath);
        }
        await converters.Find(".docx", ".pdf")!.ConvertAsync(
            new ConversionRequest(docxPath, docxPdfPath, ".docx", ".pdf"));
        await using (var pdfSession = (PdfDocumentSession)await modules.FindForFile(docxPdfPath)!.OpenAsync(docxPdfPath))
        {
            Assert.True(pdfSession.PageCount >= 1);
            using var pig = PdfDocument.Open(docxPdfPath);
            var writerText = string.Join(' ', pig.GetPage(1).GetWords().Select(w => w.Text));
            Assert.Contains("Modernization", writerText, StringComparison.Ordinal);
            Assert.Contains("Proposal", writerText, StringComparison.Ordinal);
        }

        // 7. Cross-suite pipeline: Photos -> .png -> PDF -> open in PDF Studio
        var pngPath = Path.Combine(_tempDir, "photo.png");
        var pngPdfPath = Path.Combine(_tempDir, "photo.pdf");
        await using (var photoSession = PhotoDocumentModule.CreateNew(withSample: true))
        {
            await photoSession.SaveAsAsync(pngPath);
        }
        await converters.Find(".png", ".pdf")!.ConvertAsync(
            new ConversionRequest(pngPath, pngPdfPath, ".png", ".pdf"));
        await using (var pdfSession = (PdfDocumentSession)await modules.FindForFile(pngPdfPath)!.OpenAsync(pngPdfPath))
        {
            Assert.Equal(1, pdfSession.PageCount);
        }

        // 8. Cross-suite pipeline: Slides -> .pptx -> PDF -> open in PDF Studio
        var pptxPath = Path.Combine(_tempDir, "pitch.pptx");
        var pptxPdfPath = Path.Combine(_tempDir, "pitch.pdf");
        await using (var slideSession = SlideDocumentModule.CreateNew(withSample: true))
        {
            await slideSession.SaveAsAsync(pptxPath);
        }
        await converters.Find(".pptx", ".pdf")!.ConvertAsync(
            new ConversionRequest(pptxPath, pptxPdfPath, ".pptx", ".pdf"));
        await using (var pdfSession = (PdfDocumentSession)await modules.FindForFile(pptxPdfPath)!.OpenAsync(pptxPdfPath))
        {
            Assert.Equal(4, pdfSession.PageCount);
        }

        // 9. Cross-suite pipeline: Archive -> open .zip -> extract CSV -> open in Folio Sheets
        var zipPath = Path.Combine(_tempDir, "bundle.zip");
        ArchiveService.CreateSampleZip(zipPath);
        await using (var arcSession = (ArchiveDocumentSession)await modules.FindForFile(zipPath)!.OpenAsync(zipPath))
        {
            var csvEntry = arcSession.Entries.First(e => e.FullName == "data/benchmarks.csv");
            var previewCsv = await arcSession.ExtractEntryForPreviewAsync(csvEntry);
            await using var csvSession = (SheetDocumentSession)await modules.FindForFile(previewCsv)!.OpenAsync(previewCsv);
            Assert.Equal("Operation", csvSession.Model.GetRaw(new(0, 0)));
        }

        // 10. Cross-suite pipeline: Diff compares two generated PDFs via PdfPig text extraction
        var pdfTextA = DiffTextLoader.LoadFileText(docPdfPath);
        var pdfTextB = DiffTextLoader.LoadFileText(pptxPdfPath);
        var pdfDiff = MyersDiff.Compute(pdfTextA, pdfTextB);
        Assert.False(pdfDiff.IsIdentical);
        Assert.Contains("--- Page 1 ---", pdfTextA, StringComparison.Ordinal);
        Assert.Contains("Folio", pdfTextA, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
