using Folio.Docs.Core.IO;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class MarkdownProFeaturesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_mdpro_{Guid.NewGuid():N}");

    [Fact]
    public void Parser_HandlesGfmTablesTaskListsStrikethroughLinksAndToc()
    {
        const string md = """
            # Main Title
            Intro paragraph with ~~old~~ and [Folio](https://example.com).
            | A | B |
            | --- | --- |
            | 1 | 2 |

            ## Tasks
            - [x] Done item
            - [ ] Todo item

            ```md
            # Ignored Heading Inside Code
            ```
            """;

        var blocks = MarkdownParser.Parse(md);
        Assert.IsType<HeadingBlock>(blocks[0]);
        var para = Assert.IsType<ParagraphBlock>(blocks[1]);
        Assert.Contains(para.Inlines, i => i is StrikethroughInline { Text: "old" });
        Assert.Contains(para.Inlines, i => i is LinkInline { Text: "Folio", Url: "https://example.com" });

        var table = Assert.IsType<TableBlock>(blocks[2]);
        Assert.Equal(["A", "B"], table.Headers);
        Assert.Single(table.Rows);
        Assert.Equal(["1", "2"], table.Rows[0]);

        Assert.IsType<HeadingBlock>(blocks[3]);
        var tasks = Assert.IsType<TaskListBlock>(blocks[4]);
        Assert.Equal(2, tasks.Items.Count);
        Assert.True(tasks.Items[0].IsChecked);
        Assert.False(tasks.Items[1].IsChecked);

        var toc = MarkdownParser.ExtractToc(md);
        Assert.Equal(2, toc.Count);
        Assert.Equal("Main Title", toc[0].Title);
        Assert.Equal("Tasks", toc[1].Title);
    }

    [Fact]
    public async Task HtmlExporterAndPdfAndPrint_WorkForGfmSample()
    {
        Directory.CreateDirectory(_tempDir);
        var htmlPath = Path.Combine(_tempDir, "brief.html");
        var pdfPath = Path.Combine(_tempDir, "brief.pdf");

        await using var session = DocDocumentModule.CreateNew(withSample: true);
        Assert.True(session.CanPrint);

        await session.ExportHtmlAsync(htmlPath);
        var html = await File.ReadAllTextAsync(htmlPath);
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<table>", html, StringComparison.Ordinal);
        Assert.Contains("type=\"checkbox\"", html, StringComparison.Ordinal);

        await session.ExportPdfAsync(pdfPath);
        Assert.True(new FileInfo(pdfPath).Length > 500);

        var printable = await session.PrepareForPrintAsync();
        Assert.NotNull(printable);
        Assert.True(printable!.DeleteAfterPrint);
        File.Delete(printable.PdfFilePath);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
