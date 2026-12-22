using Folio.Docs.Core.IO;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsV5ProFeaturesTests
{
    [Fact]
    public void MarkdownParser_ParsesStandaloneImageBlock_AndExportsHtml()
    {
        var md = "# Title\n\n![System Architecture](diagram.png)\n\nParagraph text.";
        var blocks = MarkdownParser.Parse(md);

        var img = Assert.Single(blocks.OfType<ImageBlock>());
        Assert.Equal("System Architecture", img.AltText);
        Assert.Equal("diagram.png", img.Source);

        var htmlPath = Path.Combine(Path.GetTempPath(), $"folio_doc5_{Guid.NewGuid():N}.html");
        try
        {
            DocToHtmlExporter.Export(md, "Test", htmlPath);
            var html = File.ReadAllText(htmlPath);
            Assert.Contains("<img src=\"diagram.png\" alt=\"System Architecture\"", html, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(htmlPath)) File.Delete(htmlPath);
        }
    }
}
