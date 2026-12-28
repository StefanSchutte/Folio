using Folio.Docs.Core.IO;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using Xunit;

namespace Folio.Docs.Tests;

public sealed class DocsV11ParityTests
{
    [Fact]
    public void RecursiveInlineAst_ParsesBoldWithNestedItalicAndCode()
    {
        var inlines = MarkdownParser.ParseInlines("See **bold with *italic* and `code`** plus ~~strike **hard**~~!");

        var bold = Assert.IsType<BoldInline>(inlines.First(i => i is BoldInline));
        Assert.NotNull(bold.Children);
        Assert.Contains(bold.Children, c => c is ItalicInline { Text: "italic" });
        Assert.Contains(bold.Children, c => c is CodeInline { Text: "code" });

        var strike = Assert.IsType<StrikethroughInline>(inlines.First(i => i is StrikethroughInline));
        Assert.NotNull(strike.Children);
        Assert.Contains(strike.Children, c => c is BoldInline { Text: "hard" });

        var plain = MarkdownParser.ToPlainText(inlines);
        Assert.Equal("See bold with italic and code plus strike hard!", plain);
    }

    [Fact]
    public void InlineImages_AndTransclusions_ParseAndResolveWithCycleGuard()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_vault_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "NoteA.md"), "# Intro\nHello from NoteA!\n\n## Details\nDeep section text.\n\n![[NoteB]]");
            File.WriteAllText(Path.Combine(tempDir, "NoteB.md"), "Backlink loop:\n\n![[NoteA]]");

            var blocks = MarkdownParser.Parse("Inline ![badge](badge.png) and ![[NoteA#Details]]\n\n![[NoteA]]");
            var para = Assert.IsType<ParagraphBlock>(blocks[0]);
            Assert.Contains(para.Inlines, i => i is ImageInline { AltText: "badge", Source: "badge.png" });
            Assert.Contains(para.Inlines, i => i is TransclusionInline { Target: "NoteA", Heading: "Details" });

            var trBlock = Assert.IsType<TransclusionBlock>(blocks[1]);
            Assert.Equal("NoteA", trBlock.Target);

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var section = MarkdownParser.ResolveTransclusion("NoteA", "Details", tempDir, visited);
            Assert.NotNull(section);
            Assert.Contains("Deep section text.", section, StringComparison.Ordinal);
            Assert.DoesNotContain("Hello from NoteA!", section, StringComparison.Ordinal);

            // Second resolution of same file must be blocked by cycle guard
            var cycleBlocked = MarkdownParser.ResolveTransclusion("NoteA", null, tempDir, visited);
            Assert.Null(cycleBlocked);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CollapsibleCallouts_AndTableColumnAlignments_ParseAndExportHtml()
    {
        var md = """
                 > [!NOTE]- Click to reveal details
                 > Secret body with **nested *emphasis***.

                 > [!TIP]+ Expanded tip
                 > Always visible first.

                 | LeftCol | CenterCol | RightCol |
                 | :--- | :---: | ---: |
                 | A | B | 42 |
                 """;

        var blocks = MarkdownParser.Parse(md);
        var collapsed = Assert.IsType<CalloutBlock>(blocks[0]);
        Assert.Equal("NOTE", collapsed.Kind);
        Assert.Equal("Click to reveal details", collapsed.Title);
        Assert.True(collapsed.IsCollapsible);
        Assert.False(collapsed.DefaultExpanded);

        var expanded = Assert.IsType<CalloutBlock>(blocks[1]);
        Assert.Equal("TIP", expanded.Kind);
        Assert.True(expanded.IsCollapsible);
        Assert.True(expanded.DefaultExpanded);

        var table = Assert.IsType<TableBlock>(blocks[2]);
        Assert.NotNull(table.Alignments);
        Assert.Equal([TableColumnAlignment.Left, TableColumnAlignment.Center, TableColumnAlignment.Right], table.Alignments);

        var htmlPath = Path.Combine(Path.GetTempPath(), $"folio_docs_v11_{Guid.NewGuid():N}.html");
        try
        {
            DocToHtmlExporter.Export(md, "V11 Test", htmlPath);
            var html = File.ReadAllText(htmlPath);
            Assert.Contains("<details", html, StringComparison.Ordinal);
            Assert.Contains("<details open", html, StringComparison.Ordinal);
            Assert.Contains("text-align:center", html, StringComparison.Ordinal);
            Assert.Contains("text-align:right", html, StringComparison.Ordinal);
            Assert.Contains("<strong>nested <em>emphasis</em></strong>", html, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(htmlPath)) File.Delete(htmlPath);
        }
    }

    [Fact]
    public void V12Fixes_AllExportersPreserveMathTransclusionImageHrHighlightSubSupAndStrikeChildren()
    {
        var md = """
                 # Full AST Export Test

                 Paragraph with ==highlighted text==, ~~strike **bold**~~, H~2~O, E=mc^2^, inline $a^2+b^2=c^2$, and ![icon](icon.png).

                 $$
                 \int_0^1 x^2\,dx = \frac{1}{3}
                 $$

                 ![[EmbeddedRef#Section]]

                 ![Diagram](diagram.png)

                 ---

                 - Outer bullet
                   - Indented bullet

                 | Left | Center | Right |
                 | :--- | :---: | ---: |
                 | L | C | R |
                 """;

        var baseDir = Path.Combine(Path.GetTempPath(), $"folio_docs_v12_{Guid.NewGuid():N}");
        Directory.CreateDirectory(baseDir);
        var htmlPath = Path.Combine(baseDir, "out.html");
        var pdfPath = Path.Combine(baseDir, "out.pdf");
        var docxPath = Path.Combine(baseDir, "out.docx");
        try
        {
            DocToHtmlExporter.Export(md, "V12", htmlPath);
            var html = File.ReadAllText(htmlPath);
            Assert.Contains("math-block", html, StringComparison.Ordinal);
            Assert.Contains("margin-left:20px", html, StringComparison.Ordinal);
            Assert.Contains("<mark>highlighted text</mark>", html, StringComparison.Ordinal);

            DocToPdfConverter.ExportMarkdownToPdf(md, "V12", pdfPath, baseDir);
            Assert.True(new FileInfo(pdfPath).Length > 1000);

            DocToDocxConverter.ExportMarkdownToDocx(md, "V12", docxPath);
            using var zip = System.IO.Compression.ZipFile.OpenRead(docxPath);
            using var docXmlStream = zip.GetEntry("word/document.xml")!.Open();
            using var reader = new StreamReader(docXmlStream);
            var xml = reader.ReadToEnd();
            Assert.Contains("w:highlight", xml, StringComparison.Ordinal);
            Assert.Contains("w:strike", xml, StringComparison.Ordinal);
            Assert.Contains("superscript", xml, StringComparison.Ordinal);
            Assert.Contains("subscript", xml, StringComparison.Ordinal);
            Assert.Contains("Embedded Note: EmbeddedRef#Section", xml, StringComparison.Ordinal);
            Assert.Contains("[Image: Diagram (diagram.png)]", xml, StringComparison.Ordinal);
            Assert.Contains("Cambria Math", xml, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
        }
    }
}
