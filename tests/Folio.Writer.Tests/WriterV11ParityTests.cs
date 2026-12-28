using Folio.Writer.Core.AuthorStudio;
using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterV11ParityTests
{
    [Fact]
    public void FirstLineIndent_AndTabStops_RoundTripDocx_AndExportPdf()
    {
        var model = new WriterDocumentModel { Title = "Ruler Layout Test" };
        var para = WriterBlock.Create(WriterBlockKind.Paragraph, "Item\tValue\tTotal");
        para.FirstLineIndentPt = 24.0;
        para.TabStopsPt = [72.0, 180.0];
        para.ApplyInlineStyle(0, 4, r => r with { Bold = true, TextColorHex = "#2563EB" });
        model.Blocks.Add(para);

        var tempDir = Path.Combine(Path.GetTempPath(), "folio_writer_v11_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var docx = Path.Combine(tempDir, "tabs.docx");
            var pdf = Path.Combine(tempDir, "tabs.pdf");

            DocxSerializer.Save(model, docx);
            var loaded = DocxSerializer.Load(docx);
            var loadedPara = Assert.Single(loaded.Blocks);
            Assert.Equal(24.0, loadedPara.FirstLineIndentPt, 1);
            Assert.Equal(2, loadedPara.TabStopsPt.Count);
            Assert.Equal(72.0, loadedPara.TabStopsPt[0], 1);
            Assert.Equal(180.0, loadedPara.TabStopsPt[1], 1);

            WriterToPdfConverter.ExportToPdf(loaded, "tabs", pdf);
            Assert.True(new FileInfo(pdf).Length > 1000);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void WysiwygActiveTyping_PreservesMixedRichRuns()
    {
        var block = WriterBlock.Create(WriterBlockKind.Paragraph, "Hello world");
        block.ApplyInlineStyle(0, 5, r => r with { Bold = true, TextColorHex = "#EF4444" });
        block.ApplyInlineStyle(6, 5, r => r with { Italic = true });

        // Simulate user typing inside the bold span while block is active
        block.UpdateTextPreservingRuns("Hello! world");
        Assert.True(block.HasRichRuns);
        Assert.Contains(block.Runs, r => r.Bold && r.Text.Contains("Hello!", StringComparison.Ordinal));
        Assert.Contains(block.Runs, r => r.Italic && r.Text.Contains("world", StringComparison.Ordinal));
    }

    [Fact]
    public void AuthorStudio_CommandHistory_UndoesAndRedoesStructuralMutations()
    {
        var session = WriterDocumentModule.CreateNewBook();
        session.IsInAuthorStudioMode = true;
        var initialCount = session.Book!.Nodes.Count;

        session.ExecuteBookSnapshotCommand("Add Chapter", () =>
        {
            session.Book.Nodes.Add(new BookSceneNode { Kind = BookNodeKind.Chapter, Title = "Chapter 2" });
        });
        Assert.Equal(initialCount + 1, session.Book.Nodes.Count);
        Assert.True(session.CommandHistory.CanUndo);

        var bookReplacedCount = 0;
        session.BookReplaced += (_, _) => bookReplacedCount++;

        Assert.True(session.Undo());
        Assert.Equal(initialCount, session.Book.Nodes.Count);
        Assert.Equal(1, bookReplacedCount);
        Assert.True(session.CommandHistory.CanRedo);

        Assert.True(session.Redo());
        Assert.Equal(initialCount + 1, session.Book.Nodes.Count);
        Assert.Equal(2, bookReplacedCount);
    }

    [Fact]
    public void V12Fixes_DocumentAndAuthorStudioUndoStacksAreIsolated_AndProseSnapshotsUndoCleanly()
    {
        var session = WriterDocumentModule.CreateNewBook();
        session.IsInAuthorStudioMode = false;
        var origBlocks = session.Model.Blocks.Count;
        session.ExecuteSnapshotCommand("Add Doc Paragraph", () =>
            session.Model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "Doc mode edit")));
        Assert.Equal(origBlocks + 1, session.Model.Blocks.Count);

        // Switch to Author Studio — Document Undo stack must NOT bleed into Author Studio!
        session.IsInAuthorStudioMode = true;
        Assert.False(session.CommandHistory.CanUndo);
        Assert.False(session.Undo());
        Assert.Equal(origBlocks + 1, session.Model.Blocks.Count);

        // Record a coalesced prose edit snapshot + structural edit, verify Undo reverses only one step at a time
        var beforeProse = System.Text.Json.JsonSerializer.Serialize(session.Book);
        var scene = session.Book!.Nodes.First(n => n.Kind == BookNodeKind.Scene);
        scene.Content = "Typed brand-new prose sentence.";
        var afterProse = System.Text.Json.JsonSerializer.Serialize(session.Book);
        session.RecordBookSnapshotCommand("Edit Scene Prose", beforeProse, afterProse);

        session.ExecuteBookSnapshotCommand("Add Chapter", () =>
            session.Book.Nodes.Add(new BookSceneNode { Kind = BookNodeKind.Chapter, Title = "Ch X" }));

        // Undoing "Add Chapter" MUST preserve the newly typed prose!
        Assert.True(session.Undo());
        Assert.Equal("Typed brand-new prose sentence.", session.Book.Nodes.First(n => n.Kind == BookNodeKind.Scene).Content);

        // Second Undo reverts the prose edit
        Assert.True(session.Undo());
        Assert.NotEqual("Typed brand-new prose sentence.", session.Book.Nodes.First(n => n.Kind == BookNodeKind.Scene).Content);

        // Switching back to Document mode restores Document Undo stack cleanly
        session.IsInAuthorStudioMode = false;
        Assert.True(session.CommandHistory.CanUndo);
        Assert.True(session.Undo());
        Assert.Equal(origBlocks, session.Model.Blocks.Count);
    }
}
