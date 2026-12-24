using System.IO.Compression;
using Folio.Writer.Core.AuthorStudio;
using Folio.Writer.Core.Models;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class AuthorStudioV9Tests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_author_v9_{Guid.NewGuid():N}");

    [Fact]
    public void BookProject_Binder_Snapshots_StoryBible_PlotGrid_Timeline_And_DocSync_Work()
    {
        var book = BookProject.CreateSampleNovel();
        Assert.True(book.TotalManuscriptWords > 150);
        Assert.True(book.Goals.ComputeStreakDays() >= 3);

        // Snapshots & Restore
        var scene = book.ActiveScenes.First();
        var originalText = scene.Content;
        var snap = book.TakeSnapshot(scene.Id, "Pre-Rewrite");
        Assert.NotNull(snap);
        scene.Content = "Completely rewritten draft text.";
        Assert.True(book.RestoreSnapshot(scene.Id, snap!.Id));
        Assert.Equal(originalText, scene.Content);

        // Story Bible Mention Tracking
        var mara = book.Entities.First(e => e.Name == "Mara Lin");
        var mentions = book.FindEntityMentions(mara);
        Assert.True(mentions.Count >= 2);

        // Timeline Conflict Detection
        var scenesList = book.ActiveScenes.ToList();
        scenesList[1].StoryDate = "2089-10-01"; // earlier than scenesList[0] (2089-10-14)
        var warnings = book.DetectTimelineConflicts();
        Assert.Single(warnings);

        // Beat Sheet Templates
        book.ApplyBeatTemplate("Non-Fiction Book Blueprint");
        Assert.Contains(book.PlotBeats, b => b.Plotline == "Thesis");

        // Bidirectional sync with WriterDocumentModel
        var doc = new WriterDocumentModel();
        book.SyncToWriterDocument(doc);
        Assert.Contains(doc.Blocks, b => b.Kind == WriterBlockKind.Heading1 && b.Text.Contains("Clockwork Harbor"));
    }

    [Fact]
    public void ProseDiagnosticsEngine_DetectsStickyPassiveAdverbsEchoesAndDialogue()
    {
        const string sample = """
            The lantern was quickly carried by the guard across the dark stone bridge, and it was very suddenly noticed by everyone that the dark stone bridge was really quite slippery in the cold mist.
            "Wait here," Mara whispered softly. "I just felt that something seemed wrong."
            The corridor echoed. Shadows shifted. Silence fell.
            """;

        var report = ProseDiagnosticsEngine.Analyze([("Test Scene", sample)]);
        Assert.True(report.TotalWords > 40);
        Assert.True(report.PassiveVoiceCount >= 2);
        Assert.True(report.AdverbCount >= 2);
        Assert.True(report.FilterWordCount >= 2);
        Assert.True(report.EchoCount >= 1);
        Assert.True(report.DialoguePercent > 5);
        Assert.True(report.DialogueTagCount >= 1);
        Assert.NotEmpty(report.PacingPoints);
    }

    [Fact]
    public void BookCompileEngine_GeneratesValidEpub3_PrintPdf_ShunnDocx_And_FbookRoundTrip()
    {
        Directory.CreateDirectory(_tempDir);
        var book = BookProject.CreateSampleNovel();

        // 1. .fbook round-trip
        var fbookPath = Path.Combine(_tempDir, "meridian.fbook");
        BookCompileEngine.SaveFbook(book, fbookPath);
        var loaded = BookCompileEngine.LoadFbook(fbookPath);
        Assert.Equal("The Glass Meridian", loaded.Title);
        Assert.Equal(book.Entities.Count, loaded.Entities.Count);

        // 2. Spec-compliant EPUB 3.0 (mimetype first & uncompressed + OPF + NAV + chapters)
        var epubPath = Path.Combine(_tempDir, "meridian.epub");
        BookCompileEngine.CompileToEpub(book, epubPath);
        Assert.True(File.Exists(epubPath));
        using (var zip = ZipFile.OpenRead(epubPath))
        {
            Assert.Equal("mimetype", zip.Entries[0].FullName);
            Assert.Equal(zip.Entries[0].Length, zip.Entries[0].CompressedLength); // uncompressed per spec!
            Assert.Contains(zip.Entries, e => e.FullName == "META-INF/container.xml");
            Assert.Contains(zip.Entries, e => e.FullName == "OEBPS/content.opf");
            Assert.Contains(zip.Entries, e => e.FullName == "OEBPS/nav.xhtml");
            Assert.Contains(zip.Entries, e => e.FullName == "OEBPS/ch01.xhtml");
        }

        // 3. KDP Print Paperback PDF (6x9)
        var printPdf = Path.Combine(_tempDir, "meridian_6x9.pdf");
        BookCompileEngine.CompileToPrintPdf(book, printPdf);
        Assert.True(File.Exists(printPdf));
        Assert.True(new FileInfo(printPdf).Length > 2000);

        // 4. Literary Agent Shunn Manuscript .docx
        var shunnDocx = Path.Combine(_tempDir, "meridian_agent.docx");
        BookCompileEngine.CompileToShunnDocx(book, shunnDocx);
        Assert.True(File.Exists(shunnDocx));
        Assert.True(new FileInfo(shunnDocx).Length > 1500);
    }

    [Fact]
    public void AuthorStudio_V91_SearchReplace_FullBeats_CascadeDeletes_BackMatter_And_MdTxtCompile_Work()
    {
        Directory.CreateDirectory(_tempDir);
        var book = BookProject.CreateSampleNovel();

        // Full 15 Save-the-Cat beats & 12 Hero's Journey stages
        book.ApplyBeatTemplate("Save the Cat (15 Beats)");
        Assert.Equal(15, book.PlotBeats.Count);
        book.ApplyBeatTemplate("Hero's Journey (12 Stages)");
        Assert.Equal(12, book.PlotBeats.Count);

        // Chapter aggregate word counts
        var ch1 = book.Nodes.First(n => n.Kind == BookNodeKind.Chapter);
        Assert.True(book.GetNodeDisplayWords(ch1) > 100);

        // Global Manuscript Search & Replace
        var hits = book.SearchManuscript("Mara");
        Assert.True(hits.Count >= 4);
        var replaced = book.ReplaceAllInManuscript("astrolabe", "sextant");
        Assert.True(replaced >= 1);
        Assert.Contains(book.ActiveScenes, s => s.Content.Contains("sextant", StringComparison.OrdinalIgnoreCase));

        // Cascade Trash & Restore chapter + children
        Assert.True(book.TrashNode(ch1.Id));
        Assert.All(book.Nodes.Where(n => n.ParentId == ch1.Id), s => Assert.True(s.IsTrashed));
        Assert.True(book.RestoreFromTrash(ch1.Id));
        Assert.All(book.Nodes.Where(n => n.ParentId == ch1.Id), s => Assert.False(s.IsTrashed));

        // Cascade Entity delete cleans up dangling relations
        var orlov = book.Entities.First(e => e.Name == "Professor Orlov");
        Assert.True(book.DeleteEntity(orlov.Id));
        Assert.DoesNotContain(book.Relations, r => r.SourceEntityId == orlov.Id || r.TargetEntityId == orlov.Id);

        // Prose Diagnostics with SceneId on issues & pacing points
        var prose = ProseDiagnosticsEngine.AnalyzeBook(book);
        Assert.NotEmpty(prose.PacingPoints);
        Assert.All(prose.PacingPoints, p => Assert.False(string.IsNullOrEmpty(p.SceneId)));

        // Back matter, Epigraph, Acknowledgements, About Author in EPUB 3.0, Print PDF, MD & TXT
        book.Compile.Epigraph = "Every map is a wager against the unknown.";
        book.Compile.Acknowledgements = "Thanks to the Meridian beta readers.";
        book.Compile.AboutAuthor = "Elena Vance writes maritime speculative fiction.";
        book.Nodes.Add(new BookSceneNode { Kind = BookNodeKind.BackMatter, Title = "Glossary", Content = "Meridian: a line of longitude." });

        var epubPath = Path.Combine(_tempDir, "meridian_full.epub");
        BookCompileEngine.CompileToEpub(book, epubPath);
        using (var zip = ZipFile.OpenRead(epubPath))
        {
            Assert.Contains(zip.Entries, e => e.FullName == "OEBPS/acknowledgements.xhtml");
            Assert.Contains(zip.Entries, e => e.FullName == "OEBPS/about.xhtml");
            Assert.Contains(zip.Entries, e => e.FullName == "OEBPS/ch03.xhtml"); // Glossary BackMatter not swallowed by Ch2!
        }

        var printPdf = Path.Combine(_tempDir, "meridian_full.pdf");
        BookCompileEngine.CompileToPrintPdf(book, printPdf);
        Assert.True(File.Exists(printPdf) && new FileInfo(printPdf).Length > 2500);

        var mdPath = Path.Combine(_tempDir, "meridian.md");
        BookCompileEngine.CompileToMarkdown(book, mdPath);
        Assert.Contains("## Acknowledgements", File.ReadAllText(mdPath));

        var txtPath = Path.Combine(_tempDir, "meridian.txt");
        BookCompileEngine.CompileToPlainText(book, txtPath);
        Assert.Contains("THE GLASS MERIDIAN", File.ReadAllText(txtPath));

        // Bidirectional SyncFromWriterDocument preserves Story Bible & metadata
        var doc = new WriterDocumentModel();
        book.SyncToWriterDocument(doc);
        doc.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "New closing paragraph edited in Document mode."));
        book.SyncFromWriterDocument(doc);
        Assert.Contains(book.ActiveScenes, s => s.Content.Contains("New closing paragraph", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }
}
