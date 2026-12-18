using Folio.Docs.Core.IO;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_docs_{Guid.NewGuid():N}");

    [Fact]
    public void Parser_ParsesBlocksAndInlinesAccurately()
    {
        var md = """
            # Title

            Hello **bold**, *italic*, and `code`.

            > A quoted line

            - First
            - Second

            1. One
            2. Two

            ```csharp
            var x = 1;
            ```

            ---
            """;

        var blocks = MarkdownParser.Parse(md);
        Assert.Equal(7, blocks.Count);
        var h1 = Assert.IsType<HeadingBlock>(blocks[0]);
        Assert.Equal(1, h1.Level);
        Assert.Equal("Title", MarkdownParser.ToPlainText(h1.Inlines));

        var p = Assert.IsType<ParagraphBlock>(blocks[1]);
        Assert.Contains(p.Inlines, i => i is BoldInline { Text: "bold" });
        Assert.Contains(p.Inlines, i => i is ItalicInline { Text: "italic" });
        Assert.Contains(p.Inlines, i => i is CodeInline { Text: "code" });

        Assert.IsType<QuoteBlock>(blocks[2]);
        Assert.Equal(2, Assert.IsType<BulletListBlock>(blocks[3]).Items.Count);
        Assert.Equal(2, Assert.IsType<OrderedListBlock>(blocks[4]).Items.Count);
        var code = Assert.IsType<CodeBlock>(blocks[5]);
        Assert.Equal("csharp", code.Language);
        Assert.Contains("var x = 1;", code.Code, StringComparison.Ordinal);
        Assert.IsType<HorizontalRuleBlock>(blocks[6]);
    }

    [Fact]
    public void ComputeStats_CountsWordsLinesAndReadingTime()
    {
        var stats = MarkdownParser.ComputeStats("Hello world\nThis is a test.");
        Assert.Equal(6, stats.Words);
        Assert.Equal(2, stats.Lines);
        Assert.Equal(1, stats.ReadingMinutes);
    }

    [Fact]
    public async Task Session_TracksDirtyAndSavesAtomically()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "notes.md");

        var session = DocDocumentModule.CreateNew();
        Assert.False(session.IsDirty);

        session.UpdateContent("# Saved\n\nUpdated body.");
        Assert.True(session.IsDirty);

        await session.SaveAsAsync(path);
        Assert.False(session.IsDirty);
        Assert.Equal("notes.md", session.Title);

        var loaded = await new DocDocumentModule().OpenAsync(path);
        var docSession = Assert.IsType<DocDocumentSession>(loaded);
        Assert.Contains("Updated body.", docSession.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void DocToPdfConverter_ProducesValidPdf()
    {
        Directory.CreateDirectory(_tempDir);
        var pdfPath = Path.Combine(_tempDir, "brief.pdf");

        DocToPdfConverter.ExportMarkdownToPdf(SampleDocFactory.SampleMarkdown, "Architecture Brief", pdfPath);
        Assert.True(File.Exists(pdfPath));
        var header = File.ReadAllBytes(pdfPath)[..4];
        Assert.Equal("%PDF"u8.ToArray(), header);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
