using Folio.Core;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Docs.Core;
using Folio.Docs.Core.Services;
using Folio.Pdf.Core;
using Folio.Pdf.Core.Services;
using Folio.Sheets.Core;
using Folio.Sheets.Core.Services;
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
        await using var sp = services.BuildServiceProvider();

        // 1. Module registry has all 3 decoupled modules and all 5 extensions
        var modules = sp.GetRequiredService<IModuleRegistry>();
        Assert.Equal(3, modules.Modules.Count);
        Assert.Equal([".csv", ".fsheet", ".md", ".pdf", ".txt"], modules.GetAllSupportedExtensions());
        Assert.NotNull(modules.FindById("folio.pdf"));
        Assert.NotNull(modules.FindById("folio.sheets"));
        Assert.NotNull(modules.FindById("folio.docs"));

        // 2. Conversion registry has all 4 cross-suite PDF converters
        var converters = sp.GetRequiredService<IConversionRegistry>();
        Assert.NotNull(converters.Find(".csv", ".pdf"));
        Assert.NotNull(converters.Find(".fsheet", ".pdf"));
        Assert.NotNull(converters.Find(".md", ".pdf"));
        Assert.NotNull(converters.Find(".txt", ".pdf"));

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
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
