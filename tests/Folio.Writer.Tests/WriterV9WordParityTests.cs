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

    [Fact]
    public void Docx_And_Pdf_RoundTrip_EndnoteAnchors_Callouts_DropCaps_2Col_Borders_LineNums_And_TableCells()
    {
        Directory.CreateDirectory(_tempDir);
        var doc = new WriterDocumentModel
        {
            Title = "Full RoundTrip",
            ShowPageNumbers = true,
            ShowPageBorder = true,
            ShowLineNumbers = true,
            DifferentFirstPageHeader = true,
            TrackChangesEnabled = true,
            IsReadOnlyProtected = true,
            WatermarkText = "DRAFT",
            PaperTint = WriterPaperTint.Sepia,
            PageSetup = new WriterPageSetup(WriterPaperSize.Letter, false, WriterMarginPreset.Normal, ColumnCount: 2, CustomMarginPoints: 64.0)
        };
        var pDrop = WriterBlock.Create(WriterBlockKind.Paragraph, "Once upon a time in a distributed system with rich text.");
        pDrop.DropCap = true;
        pDrop.ApplyInlineStyle(0, 4, r => r with { Bold = true });
        pDrop.TransformTextPreservingRuns(t => WriterWordTools.ApplySmartTypography(t));
        Assert.True(pDrop.HasRichRuns);

        var callout = WriterBlock.Create(WriterBlockKind.Callout, "Watch out for clock skew across replicas.");
        callout.CalloutTone = "Warning";

        var tbl = WriterBlock.Create(WriterBlockKind.Table);
        tbl.TableStripedRows = true;
        tbl.TableRows = [["Metric", "Notes"], ["P99", "Line 1\nLine 2"], ["P50", "Teh fast path"]];

        var b1 = WriterBlock.Create(WriterBlockKind.BulletItem, "Bullet one");
        var n1 = WriterBlock.Create(WriterBlockKind.NumberedItem, "Number one");

        doc.Blocks.AddRange([pDrop, callout, tbl, b1, n1]);
        doc.Endnotes.Add(new WriterEndnote("en1", 1, pDrop.Id, "Anchored endnote reference."));
        doc.IndexEntries.Add(new WriterIndexEntry("ix1", "Systems", pDrop.Id, "Distributed"));

        // Table spell check detects misspelled word inside table cell
        var spellIssues = WriterSpellChecker.CheckDocument(doc);
        Assert.Contains(spellIssues, i => i.Word == "Teh" && i.TableRow == 2 && i.TableCol == 1);

        // Index includes sub-term
        var idx = WriterWordTools.BuildAlphabeticalIndex(doc);
        Assert.Contains(idx, b => b.Text.StartsWith("Distributed", StringComparison.Ordinal) && b.IndentLevel == 1);

        // Save & reload .docx verifying full OOXML fidelity
        var docxPath = Path.Combine(_tempDir, "full_v91.docx");
        DocxSerializer.Save(doc, docxPath);
        var loaded = DocxSerializer.Load(docxPath);

        Assert.Equal(2, loaded.PageSetup.ColumnCount);
        Assert.True(loaded.DifferentFirstPageHeader);
        Assert.True(loaded.ShowPageBorder);
        Assert.True(loaded.ShowLineNumbers);
        Assert.True(loaded.TrackChangesEnabled);
        Assert.True(loaded.IsReadOnlyProtected);
        Assert.Contains(loaded.Blocks, b => b.DropCap);
        Assert.Contains(loaded.Blocks, b => b.Kind == WriterBlockKind.Callout && b.CalloutTone == "Warning");
        Assert.Contains(loaded.Blocks, b => b.Kind == WriterBlockKind.BulletItem);
        Assert.Contains(loaded.Blocks, b => b.Kind == WriterBlockKind.NumberedItem);
        var loadedTable = loaded.Blocks.First(b => b.Kind == WriterBlockKind.Table);
        Assert.True(loadedTable.TableStripedRows);
        Assert.Contains("\n", loadedTable.TableRows[1][1]);
        Assert.Single(loaded.Endnotes);
        Assert.False(string.IsNullOrEmpty(loaded.Endnotes[0].BlockId));

        // 2-column + Callout + DropCap + Sepia + Watermark + LineNumbers + Wrapped Table PDF export
        var pdfPath = Path.Combine(_tempDir, "full_v91.pdf");
        WriterToPdfConverter.ExportToPdf(doc, doc.Title, pdfPath);
        Assert.True(File.Exists(pdfPath));
        Assert.True(new FileInfo(pdfPath).Length > 2000);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }
}
