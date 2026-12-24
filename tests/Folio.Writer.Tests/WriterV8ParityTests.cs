using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterV8ParityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_writer_v8_{Guid.NewGuid():N}");

    [Fact]
    public void TableFormulas_SectionMove_Readability_And_WatermarkTwoColumnPdf_Work()
    {
        Directory.CreateDirectory(_tempDir);

        // Table formulas (=SUM(ABOVE), =AVERAGE(ABOVE), =SUM(LEFT))
        var table = WriterBlock.Create(WriterBlockKind.Table);
        table.TableRows =
        [
            ["Item", "Q1", "Q2", "Total"],
            ["Servers", "100", "200", "=SUM(LEFT)"],
            ["Licenses", "50", "150", "=SUM(LEFT)"],
            ["Sum", "=SUM(ABOVE)", "=AVERAGE(ABOVE)", "=SUM(ABOVE)"]
        ];
        var evalCount = WriterDocumentModel.EvaluateTableFormulas(table);
        Assert.Equal(5, evalCount);
        Assert.Equal("300", table.TableRows[1][3]);
        Assert.Equal("200", table.TableRows[2][3]);
        Assert.Equal("150", table.TableRows[3][1]);
        Assert.Equal("175", table.TableRows[3][2]);
        Assert.Equal("500", table.TableRows[3][3]);

        // Outline section move
        var doc = new WriterDocumentModel
        {
            Title = "V8 Spec",
            WatermarkText = "CONFIDENTIAL",
            PageSetup = new WriterPageSetup(WriterPaperSize.A4, false, WriterMarginPreset.Normal, ColumnCount: 2)
        };
        var h1 = WriterBlock.Create(WriterBlockKind.Heading1, "First Section");
        var p1 = WriterBlock.Create(WriterBlockKind.Paragraph, "The quick brown fox jumps over the the lazy dog.");
        var h2 = WriterBlock.Create(WriterBlockKind.Heading1, "Second Section");
        var p2 = WriterBlock.Create(WriterBlockKind.Paragraph, "Clear and concise prose for readability scoring.");
        doc.Blocks.AddRange([h1, p1, h2, p2, table]);
        doc.Citations.Add(new WriterCitation("c1", 1, "Knuth", "The Art of Computer Programming", "1997"));

        Assert.True(doc.MoveHeadingSection(h2.Id, moveUp: true));
        Assert.Equal("Second Section", doc.Blocks[0].Text);
        Assert.Equal(WriterBlockKind.Table, doc.Blocks[2].Kind);
        Assert.Equal("First Section", doc.Blocks[3].Text);

        // Readability & repeated words
        var report = doc.ComputeReadability();
        Assert.InRange(report.FleschReadingEase, 0, 100);
        Assert.Contains(report.RepeatedWords, w => w.Equals("the the", StringComparison.OrdinalIgnoreCase));

        // 2-column + Watermark PDF export
        var pdfPath = Path.Combine(_tempDir, "v8_two_col.pdf");
        WriterToPdfConverter.ExportToPdf(doc, doc.Title, pdfPath);
        Assert.True(File.Exists(pdfPath));
        Assert.True(new FileInfo(pdfPath).Length > 1500);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
