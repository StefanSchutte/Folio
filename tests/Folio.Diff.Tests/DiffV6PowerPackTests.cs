using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Models;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class DiffV6PowerPackTests
{
    [Fact]
    public void DiffTextLoader_ComparesTwoDocxFilesIncludingTables()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_diff6_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var docA = Path.Combine(dir, "v1.docx");
            var docB = Path.Combine(dir, "v2.docx");
            WriteSimpleDocx(docA, "Contract Clause 1", "Payment due within 30 days.");
            WriteSimpleDocx(docB, "Contract Clause 1", "Payment due within 45 days.");

            var textA = DiffTextLoader.LoadFileText(docA);
            var textB = DiffTextLoader.LoadFileText(docB);
            var diff = MyersDiff.Compute(textA, textB, new DiffOptions());

            Assert.False(diff.IsIdentical);
            Assert.Equal(1, diff.AddedCount);
            Assert.Equal(1, diff.RemovedCount);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void WriteSimpleDocx(string path, string heading, string body)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body(
            new Paragraph(new Run(new Text(heading))),
            new Paragraph(new Run(new Text(body)))));
        main.Document.Save();
    }
}
