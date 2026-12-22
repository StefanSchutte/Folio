using Folio.Docs.Core.IO;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsAuditRegressionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_docs_reg_{Guid.NewGuid():N}");

    public DocsAuditRegressionTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void MarkdownParser_PreservesSnakeCaseAndStopsBulletListBeforeHr()
    {
        var inlines = MarkdownParser.ParseInlines("Call my_snake_case_fn and _italic_ text.");
        Assert.DoesNotContain(inlines, i => i is ItalicInline it && it.Text == "snake");
        Assert.Contains(inlines, i => i is ItalicInline it && it.Text == "italic");

        var blocks = MarkdownParser.Parse("- item one\n- - -\n- [x] done");
        Assert.Equal(3, blocks.Count);
        Assert.IsType<BulletListBlock>(blocks[0]);
        Assert.IsType<HorizontalRuleBlock>(blocks[1]);
        Assert.IsType<TaskListBlock>(blocks[2]);
    }

    [Fact]
    public void DocToHtmlExporter_SanitizesJavascriptLinks()
    {
        var htmlPath = Path.Combine(_tempDir, "out.html");
        DocToHtmlExporter.Export("[click](javascript:alert(1)) and [ok](https://example.com)", "Test", htmlPath);
        var html = File.ReadAllText(htmlPath);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("href=\"https://example.com\"", html, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
