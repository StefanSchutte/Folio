using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterV6PowerPackTests
{
    [Fact]
    public void InlineRuns_PageSetup_AndComments_RoundTripInDocxAndExportPdf()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_writer6_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var model = new WriterDocumentModel
            {
                Title = "Executive Contract",
                PageSetup = new WriterPageSetup(WriterPaperSize.Letter, Landscape: true, WriterMarginPreset.Narrow)
            };
            var para = WriterBlock.Create(WriterBlockKind.Paragraph, "Hello bold and yellow highlighted world.");
            para.ApplyInlineStyle(6, 4, r => r with { Bold = true, TextColorHex = "#1D4ED8" });
            para.ApplyInlineStyle(15, 18, r => r with { HighlightHex = "#FEF08A" });
            Assert.True(para.HasRichRuns);
            model.Blocks.Add(para);
            model.Comments.Add(new WriterComment("c1", para.Id, "Alice", DateTimeOffset.UtcNow, "Verify clause 2."));

            var docxPath = Path.Combine(dir, "rich.docx");
            DocxSerializer.Save(model, docxPath);

            var loaded = DocxSerializer.Load(docxPath);
            Assert.Equal(WriterPaperSize.Letter, loaded.PageSetup.PaperSize);
            Assert.True(loaded.PageSetup.Landscape);
            Assert.Equal(WriterMarginPreset.Narrow, loaded.PageSetup.Margins);
            Assert.Single(loaded.Comments);
            Assert.Equal("Verify clause 2.", loaded.Comments[0].Text);
            Assert.True(loaded.Blocks[0].HasRichRuns);
            Assert.Contains(loaded.Blocks[0].Runs, r => r.Bold && r.Text == "bold");
            Assert.Contains(loaded.Blocks[0].Runs, r => r.HighlightHex == "#FEF08A");

            var pdfPath = Path.Combine(dir, "rich.pdf");
            WriterToPdfConverter.ExportToPdf(loaded, loaded.Title, pdfPath);
            Assert.True(new FileInfo(pdfPath).Length > 500);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MailMergeService_GeneratesPersonalizedDocxFilesFromCsv()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_merge6_{Guid.NewGuid():N}");
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(dir);
        try
        {
            var csvPath = Path.Combine(dir, "recipients.csv");
            File.WriteAllText(csvPath, "Name,Amount\nAlice,$1200\nBob,$850\n");

            var template = new WriterDocumentModel { Title = "Invoice" };
            template.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "Dear {{Name}}, balance due: {{Amount}}."));

            var count = await MailMergeService.RunBatchMergeAsync(template, csvPath, outDir, exportPdf: false);
            Assert.Equal(2, count);

            var alice = DocxSerializer.Load(Path.Combine(outDir, "Invoice_Alice.docx"));
            Assert.Contains("Dear Alice, balance due: $1200.", alice.Blocks[0].Text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
