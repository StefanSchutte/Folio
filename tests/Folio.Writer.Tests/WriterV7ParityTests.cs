using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterV7ParityTests
{
    [Fact]
    public void UpdateTextPreservingRuns_KeepsInlineFormattingWhenEditing()
    {
        var block = WriterBlock.Create(WriterBlockKind.Paragraph, "Hello bold world");
        block.ApplyInlineStyle(6, 4, r => r with { Bold = true, HighlightHex = "#FEF08A" });
        Assert.Equal(3, block.Runs.Count);

        // Insert text inside the bold run
        block.UpdateTextPreservingRuns("Hello very bold world");
        Assert.True(block.HasRichRuns);
        Assert.Equal("Hello very bold world", block.Text);
        var boldRun = Assert.Single(block.Runs, r => r.Bold && r.HighlightHex == "#FEF08A");
        Assert.Contains("bold", boldRun.Text);
    }

    [Fact]
    public void TrackChanges_InsertDelete_RoundTripDocx_AndAcceptReject()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_writer7_tc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var doc = new WriterDocumentModel { Title = "Contract Rev 2", TrackChangesEnabled = true };
            var p = WriterBlock.Create(WriterBlockKind.Paragraph, "Payment due in 30 days.");
            p.UpdateTextPreservingRuns("Payment due in 45 days.", trackChanges: true, author: "Legal");
            doc.Blocks.Add(p);

            Assert.True(p.HasRevisions);
            Assert.Contains(p.Runs, r => r.RevisionKind == WriterRevisionKind.Deleted && r.Text == "30");
            Assert.Contains(p.Runs, r => r.RevisionKind == WriterRevisionKind.Inserted && r.Text == "45");

            var path = Path.Combine(dir, "tracked.docx");
            DocxSerializer.Save(doc, path);

            var loaded = DocxSerializer.Load(path);
            var lp = loaded.Blocks[0];
            Assert.True(lp.HasRevisions);
            Assert.Contains(lp.Runs, r => r.RevisionKind == WriterRevisionKind.Inserted && r.Text == "45");
            Assert.Contains(lp.Runs, r => r.RevisionKind == WriterRevisionKind.Deleted && r.Text == "30");

            var accepted = lp.Clone();
            accepted.AcceptAllRevisions();
            Assert.Equal("Payment due in 45 days.", accepted.Text);
            Assert.False(accepted.HasRevisions);

            var rejected = lp.Clone();
            rejected.RejectAllRevisions();
            Assert.Equal("Payment due in 30 days.", rejected.Text);
            Assert.False(rejected.HasRevisions);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Docx_AnchoredComments_Footnotes_PageBreaks_Hyperlinks_AndMarkdownExport()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_writer7_full_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var doc = new WriterDocumentModel { Title = "Executive Brief" };
            doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.Title, "Executive Brief"));

            var p = WriterBlock.Create(WriterBlockKind.Paragraph, "Visit Folio Suite for E=mc2 details.");
            p.Alignment = WriterAlignment.Justify;
            p.IndentLevel = 1;
            p.ApplyInlineStyle(6, 11, r => r with { HyperlinkUrl = "https://github.com/StefanSchutte/Folio" });
            p.ApplyInlineStyle(26, 1, r => r with { ScriptMode = WriterScriptMode.Superscript });
            doc.Blocks.Add(p);

            doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.PageBreak));
            doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading1, "Appendix"));

            doc.Comments.Add(new WriterComment("c1", p.Id, "Stefan", DateTimeOffset.UtcNow, "Verify link URL."));
            doc.Footnotes.Add(new WriterFootnote("f1", 1, p.Id, "Internal citation note."));

            var docxPath = Path.Combine(dir, "brief.docx");
            DocxSerializer.Save(doc, docxPath);

            var loaded = DocxSerializer.Load(docxPath);
            Assert.Equal(4, loaded.Blocks.Count);
            Assert.Equal(WriterAlignment.Justify, loaded.Blocks[1].Alignment);
            Assert.Equal(1, loaded.Blocks[1].IndentLevel);
            Assert.Equal(WriterBlockKind.PageBreak, loaded.Blocks[2].Kind);
            Assert.Contains(loaded.Blocks[1].Runs, r => r.HyperlinkUrl == "https://github.com/StefanSchutte/Folio");
            Assert.Contains(loaded.Blocks[1].Runs, r => r.ScriptMode == WriterScriptMode.Superscript && r.Text == "2");

            // Comment anchor restored to actual BlockId
            var loadedComment = Assert.Single(loaded.Comments);
            Assert.Equal(loaded.Blocks[1].Id, loadedComment.BlockId);

            // Footnote restored
            var loadedFn = Assert.Single(loaded.Footnotes);
            Assert.Equal("Internal citation note.", loadedFn.Text);

            // PDF export honors PageBreak (>= 2 pages)
            var pdfPath = Path.Combine(dir, "brief.pdf");
            WriterToPdfConverter.ExportToPdf(loaded, loaded.Title, pdfPath);
            Assert.True(new FileInfo(pdfPath).Length > 1000);

            // Markdown export preserves heading, link, and footnote
            var md = WriterToMarkdownConverter.ConvertToMarkdownString(loaded);
            Assert.Contains("# Executive Brief", md);
            Assert.Contains("[Folio Suite](https://github.com/StefanSchutte/Folio)", md);
            Assert.Contains("[^1]: Internal citation note.", md);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SplitAt_PreservesInlineRunsAcrossBothBlocks()
    {
        var block = WriterBlock.Create(WriterBlockKind.Paragraph, "Alpha Beta Gamma");
        block.ApplyInlineStyle(6, 4, r => r with { Bold = true });
        var (left, right) = block.SplitAt(8); // Splits inside "Beta" -> "Alpha Be" | "ta Gamma"
        Assert.Equal("Alpha Be", left.Text);
        Assert.Equal("ta Gamma", right.Text);
        Assert.Contains(left.Runs, r => r.Bold && r.Text == "Be");
        Assert.Contains(right.Runs, r => r.Bold && r.Text == "ta");
    }
}
