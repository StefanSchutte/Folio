using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterV5ProFeaturesTests
{
    [Fact]
    public void DocxSerializer_RoundTripsRunningHeaderAndFooter_AndExportsPdf()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_writer5_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var model = new WriterDocumentModel
            {
                Title = "Quarterly Brief",
                HeaderText = "Folio Executive Brief",
                FooterText = "Internal Distribution Only",
                ShowPageNumbers = true
            };
            model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading1, "Overview"));
            model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "Running headers and footers persist in OOXML."));

            var docxPath = Path.Combine(dir, "brief.docx");
            DocxSerializer.Save(model, docxPath);

            var loaded = DocxSerializer.Load(docxPath);
            Assert.Equal("Folio Executive Brief", loaded.HeaderText);
            Assert.Equal("Internal Distribution Only", loaded.FooterText);

            var pdfPath = Path.Combine(dir, "brief.pdf");
            WriterToPdfConverter.ExportToPdf(loaded, loaded.Title, pdfPath);
            Assert.True(File.Exists(pdfPath));
            Assert.True(new FileInfo(pdfPath).Length > 500);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
