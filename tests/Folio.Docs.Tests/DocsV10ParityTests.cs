using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsV10ParityTests
{
    [Fact]
    public void MarkdownParser_Parses_DisplayMath_InlineMath_Highlight_Sup_Sub()
    {
        const string md = """
            Energy is $E = mc^2$ and ==highlighted== with H~2~O and 2^10^.

            $$
            \sum_{i=1}^n x_i = \mu
            $$
            """;

        var blocks = MarkdownParser.Parse(md);
        Assert.Equal(2, blocks.Count);
        var para = Assert.IsType<ParagraphBlock>(blocks[0]);
        Assert.Contains(para.Inlines, i => i is MathInline { Expression: "E = mc^2" });
        Assert.Contains(para.Inlines, i => i is HighlightInline { Text: "highlighted" });
        Assert.Contains(para.Inlines, i => i is SubscriptInline { Text: "2" });
        Assert.Contains(para.Inlines, i => i is SuperscriptInline { Text: "10" });

        var mathBlock = Assert.IsType<MathBlock>(blocks[1]);
        Assert.Contains(@"\sum", mathBlock.Expression);
    }

    [Fact]
    public void DocDocumentSession_Coalesces_Rapid_Typing_Undo()
    {
        var session = new DocDocumentSession("Hello");
        session.UpdateContent("Hello ");
        session.UpdateContent("Hello W");
        session.UpdateContent("Hello Wo");
        session.UpdateContent("Hello World");

        Assert.True(session.Undo());
        Assert.Equal("Hello", session.Content);
    }

    [Fact]
    public void VaultGraphService_Scans_Tags_And_Ignores_Headings()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_vault_tags_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            File.WriteAllText(Path.Combine(tmpDir, "a.md"), "# Heading\n\nWorking on #architecture and #release/v10.\n");
            File.WriteAllText(Path.Combine(tmpDir, "b.md"), "## Sub\n\nNotes about #architecture.\n");

            var tags = VaultGraphService.ScanTags(tmpDir);
            Assert.Equal(2, tags.Count);
            Assert.Equal("#architecture", tags[0].Tag);
            Assert.Equal(2, tags[0].Count);
            Assert.Equal("#release/v10", tags[1].Tag);
            Assert.Equal(1, tags[1].Count);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }
}
