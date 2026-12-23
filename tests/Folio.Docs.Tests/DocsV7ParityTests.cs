using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsV7ParityTests
{
    [Fact]
    public void MarkdownParser_ParsesFrontmatterCalloutsFootnotesWikiLinksAndNestedLists()
    {
        const string md = """
            ---
            title: Spec v7
            author: Stefan
            ---

            # Overview

            See [[Architecture|Arch Guide]] and ***critical*** note[^1].

            > [!TIP]
            > Local-first editing with zero cloud lag.

            - Parent bullet
              - Nested bullet

            [^1]: Verified offline footnote.
            """;

        var blocks = MarkdownParser.Parse(md);
        var fm = Assert.Single(blocks.OfType<FrontmatterBlock>());
        Assert.Equal(2, fm.Fields.Count);
        Assert.Equal("Spec v7", fm.Fields[0].Value);

        var para = Assert.Single(blocks.OfType<ParagraphBlock>());
        Assert.Contains(para.Inlines, i => i is WikiLinkInline { Target: "Architecture", Display: "Arch Guide" });
        Assert.Contains(para.Inlines, i => i is BoldItalicInline { Text: "critical" });
        Assert.Contains(para.Inlines, i => i is FootnoteRefInline { Id: "1" });

        var callout = Assert.Single(blocks.OfType<CalloutBlock>());
        Assert.Equal("TIP", callout.Kind);

        var list = Assert.Single(blocks.OfType<BulletListBlock>());
        Assert.NotNull(list.IndentLevels);
        Assert.Equal(0, list.IndentLevels![0]);
        Assert.Equal(1, list.IndentLevels[1]);

        var fnDef = Assert.Single(blocks.OfType<FootnoteDefinitionBlock>());
        Assert.Equal("1", fnDef.Id);
    }

    [Fact]
    public async Task DocDocumentSession_UndoRedo_And_DocxHtmlRichPdfExport_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_docs7_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var session = new DocDocumentSession("# Initial\n\nHello **world**.");
            session.UpdateContent("# Updated\n\n> [!WARNING]\n> Watch out for `bugs`.\n\n| A | B |\n| --- | --- |\n| 1 | 2 |");
            Assert.True(session.CommandHistory.CanUndo);
            Assert.Contains("Updated", session.Content, StringComparison.Ordinal);

            Assert.True(session.Undo());
            Assert.Contains("Initial", session.Content, StringComparison.Ordinal);
            Assert.True(session.Redo());
            Assert.Contains("Updated", session.Content, StringComparison.Ordinal);

            var pdfPath = Path.Combine(dir, "out.pdf");
            await session.ExportPdfAsync(pdfPath);
            Assert.True(File.Exists(pdfPath));
            Assert.True(new FileInfo(pdfPath).Length > 1000);

            var docxPath = Path.Combine(dir, "out.docx");
            await session.ExportDocxAsync(docxPath);
            Assert.True(File.Exists(docxPath));
            Assert.True(new FileInfo(docxPath).Length > 1000);

            var htmlPath = Path.Combine(dir, "out.html");
            await session.ExportHtmlAsync(htmlPath);
            var html = await File.ReadAllTextAsync(htmlPath);
            Assert.Contains("WARNING", html, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
