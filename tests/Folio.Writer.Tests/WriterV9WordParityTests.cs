using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterV9WordParityTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_writer_v9_word_{Guid.NewGuid():N}");

    [Fact]
    public void Themes_GlobalStyleModify_SmartTypography_Case_And_TableSortMerge_Work()
    {
        var doc = new WriterDocumentModel { Title = "Report" };
        doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading1, "Intro"));
        doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "She said \"hello--world...\" (c) 2026 -> 1/2 done."));
        doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "second paragraph"));

        WriterWordTools.ApplyTheme(doc, "Classic Book");
        Assert.Equal("Georgia", doc.Blocks[0].FontFamily);
        Assert.Equal("Georgia", doc.Blocks[1].FontFamily);

        var updated = WriterWordTools.ModifyStyleGlobally(doc, WriterBlockKind.Paragraph, "Times New Roman", 12, "#000000", false, false);
        Assert.Equal(2, updated);
        Assert.All(doc.Blocks.Where(b => b.Kind == WriterBlockKind.Paragraph), b => Assert.Equal("Times New Roman", b.FontFamily));

        var smart = WriterWordTools.ApplySmartTypography(doc.Blocks[1].Text);
        Assert.Contains("“hello—world…”", smart);
        Assert.Contains("©", smart);
        Assert.Contains("→", smart);
        Assert.Contains("½", smart);

        Assert.Equal("HELLO WORLD", WriterWordTools.ConvertCase("hello world", TextCaseKind.Upper));
        Assert.Equal("Hello World", WriterWordTools.ConvertCase("hello world", TextCaseKind.Title));

        var tbl = WriterBlock.Create(WriterBlockKind.Table);
        tbl.TableRows = [["Name", "Score"], ["Zoe", "95"], ["Alice", "88"], ["Bob", "92"]];
        WriterWordTools.SortTableRows(tbl, 0, descending: false);
        Assert.Equal("Alice", tbl.TableRows[1][0]);
        Assert.Equal("Zoe", tbl.TableRows[3][0]);

        Assert.True(WriterWordTools.MergeAdjacentTableCells(tbl, 1, 0));
        Assert.Equal("Alice 88", tbl.TableRows[1][0]);
        Assert.Equal("", tbl.TableRows[1][1]);
    }

    [Fact]
    public void Endnotes_CrossRefs_Index_CoverPage_DocxCompare_And_SpellChecker_Work()
    {
        Directory.CreateDirectory(_tempDir);
        var doc = new WriterDocumentModel { Title = "Handbook" };
        var h1 = WriterBlock.Create(WriterBlockKind.Heading1, "Architecture");
        var p1 = WriterBlock.Create(WriterBlockKind.Paragraph, "As shown in {{ref:Section 1}} and {{ref:Table 1}}, teh system scales cleanly.");
        p1.DropCap = true;
        var tbl = WriterBlock.Create(WriterBlockKind.Table);
        tbl.TableRows = [["Metric", "Value"], ["Latency", "12ms"]];
        var callout = WriterBlock.Create(WriterBlockKind.Callout, "Key takeaway for reviewers.");
        callout.CalloutTone = "Tip";
        doc.Blocks.AddRange([h1, p1, tbl, callout]);
        doc.Endnotes.Add(new WriterEndnote("e1", 1, p1.Id, "Verified under 10,000 concurrent users."));
        doc.IndexEntries.Add(new WriterIndexEntry("i1", "Scalability", p1.Id));
        doc.IndexEntries.Add(new WriterIndexEntry("i2", "Architecture", h1.Id));

        // Cross-references & captions
        var resolved = WriterWordTools.RefreshCrossReferencesAndCaptions(doc);
        Assert.Equal(2, resolved);
        Assert.Contains("Section 1: Architecture", p1.Text);
        Assert.Contains("Table 1", p1.Text);

        // Alphabetical Index & List of Figures
        var indexBlocks = WriterWordTools.BuildAlphabeticalIndex(doc);
        Assert.Contains(indexBlocks, b => b.Text.StartsWith("Architecture", StringComparison.Ordinal));
        Assert.Contains(indexBlocks, b => b.Text.StartsWith("Scalability", StringComparison.Ordinal));

        var lof = WriterWordTools.BuildListOfFiguresAndTables(doc);
        Assert.Contains(lof, b => b.Text.Contains("Table 1", StringComparison.Ordinal));

        // Offline Spell Checker + Custom Dictionary
        var issues = WriterSpellChecker.CheckDocument(doc);
        Assert.Contains(issues, i => i.Word == "teh" && i.Suggestions.Contains("the"));
        doc.CustomDictionary.Add("teh");
        Assert.DoesNotContain(WriterSpellChecker.CheckDocument(doc), i => i.Word == "teh");

        // Cover Page + DOCX Endnotes round-trip + PDF export
        WriterWordTools.InsertCoverPage(doc, "Academic", "Stefan Schutte");
        Assert.True(doc.DifferentFirstPageHeader);

        var docxPath = Path.Combine(_tempDir, "v9_word.docx");
        DocxSerializer.Save(doc, docxPath);
        var loaded = DocxSerializer.Load(docxPath);
        Assert.Single(loaded.Endnotes);
        Assert.Contains("10,000 concurrent users", loaded.Endnotes[0].Text);

        var pdfPath = Path.Combine(_tempDir, "v9_word.pdf");
        WriterToPdfConverter.ExportToPdf(doc, doc.Title, pdfPath);
        Assert.True(File.Exists(pdfPath));
        Assert.True(new FileInfo(pdfPath).Length > 1500);

        // Document Compare -> native Track Changes
        var rev = new WriterDocumentModel { Title = "Handbook v2" };
        rev.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "The quick red fox jumps cleanly."));
        var orig = new WriterDocumentModel { Title = "Handbook v1" };
        orig.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "The quick brown fox jumps cleanly."));
        var compared = WriterWordTools.CompareDocumentsAsTrackChanges(orig, rev, "Editor");
        Assert.True(compared.Blocks[0].HasRevisions);
        Assert.Contains(compared.Blocks[0].Runs, r => r.RevisionKind == WriterRevisionKind.Deleted && r.Text.Contains("brown"));
        Assert.Contains(compared.Blocks[0].Runs, r => r.RevisionKind == WriterRevisionKind.Inserted && r.Text.Contains("red"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }
}
