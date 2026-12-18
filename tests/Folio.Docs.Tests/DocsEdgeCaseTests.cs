using Folio.Core.Abstractions;
using Folio.Docs.Core.IO;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsEdgeCaseTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_docs_edge_{Guid.NewGuid():N}");

    [Fact]
    public void Parser_HandlesEmptyUnclosedSyntaxAndAllHeadingLevels()
    {
        Assert.Empty(MarkdownParser.Parse(""));
        Assert.Empty(MarkdownParser.Parse("   \r\n  \n  "));

        var stats = MarkdownParser.ComputeStats("");
        Assert.Equal(0, stats.Words);
        Assert.Equal(0, stats.ReadingMinutes);

        // Truly unclosed inline markers must not throw and stay literal
        var unclosed = MarkdownParser.Parse("Hello **bold and `code and _italic");
        var p = Assert.IsType<ParagraphBlock>(Assert.Single(unclosed));
        var plain = MarkdownParser.ToPlainText(p.Inlines);
        Assert.Contains("**bold", plain, StringComparison.Ordinal);
        Assert.Contains("`code", plain, StringComparison.Ordinal);
        Assert.Contains("_italic", plain, StringComparison.Ordinal);

        // Unclosed fenced code block
        var unclosedFence = MarkdownParser.Parse("```json\n{\"a\": 1}");
        var cb = Assert.IsType<CodeBlock>(Assert.Single(unclosedFence));
        Assert.Equal("json", cb.Language);
        Assert.Contains("\"a\"", cb.Code, StringComparison.Ordinal);

        // #NoSpace is a paragraph, H1..H6 are headings, *** is HR, __bold__ and _italic_ work
        var md = """
            #NoSpace
            ### H3
            ###### H6
            __strong__ and _em_
            ***
            > Line A
            > Line B
            """;
        var blocks = MarkdownParser.Parse(md);
        Assert.IsType<ParagraphBlock>(blocks[0]);
        Assert.Equal(3, Assert.IsType<HeadingBlock>(blocks[1]).Level);
        Assert.Equal(6, Assert.IsType<HeadingBlock>(blocks[2]).Level);
        var fmt = Assert.IsType<ParagraphBlock>(blocks[3]);
        Assert.Contains(fmt.Inlines, i => i is BoldInline { Text: "strong" });
        Assert.Contains(fmt.Inlines, i => i is ItalicInline { Text: "em" });
        Assert.IsType<HorizontalRuleBlock>(blocks[4]);
        var q = Assert.IsType<QuoteBlock>(blocks[5]);
        Assert.Equal("Line A Line B", MarkdownParser.ToPlainText(q.Inlines));
    }

    [Fact]
    public async Task Session_SaveWithoutPathThrowsAndOverwriteWorks()
    {
        Directory.CreateDirectory(_tempDir);
        var session = DocDocumentModule.CreateNew();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsync());

        var path = Path.Combine(_tempDir, "doc.md");
        session.UpdateContent("# V1");
        await session.SaveAsAsync(path);
        Assert.False(session.IsDirty);

        session.UpdateContent("# V2");
        await session.SaveAsync();
        Assert.Equal("# V2", File.ReadAllText(path));
    }

    [Fact]
    public async Task DocToPdfConverter_PaginatesLong120LineCodeBlock()
    {
        Directory.CreateDirectory(_tempDir);
        var mdPath = Path.Combine(_tempDir, "long.md");
        var pdfPath = Path.Combine(_tempDir, "long.pdf");

        var codeLines = string.Join('\n', Enumerable.Range(1, 120).Select(i => $"Console.WriteLine(\"Line {i}\");"));
        File.WriteAllText(mdPath, $"# Long Code\n\n```csharp\n{codeLines}\n```\n\nEnd of doc.");

        var converter = new DocToPdfConverter(".md");
        await converter.ConvertAsync(new ConversionRequest(mdPath, pdfPath, ".md", ".pdf"));

        Assert.True(File.Exists(pdfPath));
        Assert.Equal("%PDF"u8.ToArray(), File.ReadAllBytes(pdfPath)[..4]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
