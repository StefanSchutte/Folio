using Folio.Core.Abstractions;
using Folio.Writer.Core.IO;
using Folio.Writer.Core.Models;
using Folio.Writer.Core.Services;
using UglyToad.PdfPig;
using Xunit;

namespace Folio.Writer.Tests;

public sealed class WriterEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_writer_{Guid.NewGuid():N}");

    [Fact]
    public void DocxSerializer_RoundTripsStylesListsQuoteDividerAndTable()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "roundtrip.docx");

        var model = new WriterDocumentModel { Title = "Quarterly Brief" };
        var title = WriterBlock.Create(WriterBlockKind.Title, "Hello Writer");
        title.Alignment = WriterAlignment.Center;
        title.TextColorHex = "#1D4ED8";
        model.Blocks.Add(title);

        var para = WriterBlock.Create(WriterBlockKind.Paragraph, "Line one\nLine two");
        para.FontFamily = "Georgia";
        para.FontSize = 13.5;
        para.Bold = true;
        para.Italic = true;
        para.Underline = true;
        para.Strikethrough = true;
        model.Blocks.Add(para);

        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading2, "Section Two"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Quote, "Keep things simple."));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.BulletItem, "Bullet A"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.NumberedItem, "Step 1"));
        model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Divider));

        var table = WriterBlock.Create(WriterBlockKind.Table);
        table.TableRows =
        [
            ["Item", "Cost"],
            ["Hosting", "$120"]
        ];
        model.Blocks.Add(table);

        DocxSerializer.Save(model, path);
        Assert.True(File.Exists(path));

        var loaded = DocxSerializer.Load(path);
        Assert.Equal("Quarterly Brief", loaded.Title);
        Assert.Equal(8, loaded.Blocks.Count);

        Assert.Equal(WriterBlockKind.Title, loaded.Blocks[0].Kind);
        Assert.Equal("Hello Writer", loaded.Blocks[0].Text);
        Assert.Equal(WriterAlignment.Center, loaded.Blocks[0].Alignment);
        Assert.Equal("#1D4ED8", loaded.Blocks[0].TextColorHex);

        var lp = loaded.Blocks[1];
        Assert.Equal("Line one\nLine two", lp.Text);
        Assert.Equal("Georgia", lp.FontFamily);
        Assert.Equal(13.5, lp.FontSize);
        Assert.True(lp.Bold);
        Assert.True(lp.Italic);
        Assert.True(lp.Underline);
        Assert.True(lp.Strikethrough);

        Assert.Equal(WriterBlockKind.Heading2, loaded.Blocks[2].Kind);
        Assert.Equal(WriterBlockKind.Quote, loaded.Blocks[3].Kind);
        Assert.Equal(WriterBlockKind.BulletItem, loaded.Blocks[4].Kind);
        Assert.Equal(WriterBlockKind.NumberedItem, loaded.Blocks[5].Kind);
        Assert.Equal(WriterBlockKind.Divider, loaded.Blocks[6].Kind);

        var lt = loaded.Blocks[7];
        Assert.Equal(WriterBlockKind.Table, lt.Kind);
        Assert.Equal(2, lt.TableRows.Count);
        Assert.Equal(["Hosting", "$120"], lt.TableRows[1]);
    }

    [Fact]
    public async Task WriterSession_SaveDirtyPrintAndPdfConverterWork()
    {
        Directory.CreateDirectory(_tempDir);
        var docxPath = Path.Combine(_tempDir, "proposal.docx");
        var pdfPath = Path.Combine(_tempDir, "proposal.pdf");

        await using var session = WriterDocumentModule.CreateNew(withSample: true);
        Assert.True(session.CanSave);
        Assert.True(session.CanPrint);
        Assert.Equal("folio.writer", session.ModuleId);
        Assert.False(session.IsDirty);

        var stats = session.Model.ComputeStats();
        Assert.True(stats.Words > 60);
        Assert.True(stats.EstimatedPages >= 1);

        session.MarkDirty();
        Assert.True(session.IsDirty);

        await session.SaveAsAsync(docxPath);
        Assert.False(session.IsDirty);
        Assert.Equal("proposal.docx", session.Title);

        var converter = new WriterToPdfConverter();
        await converter.ConvertAsync(new ConversionRequest(docxPath, pdfPath, ".docx", ".pdf"));
        Assert.True(File.Exists(pdfPath));
        using (var pdf = PdfDocument.Open(pdfPath))
        {
            Assert.True(pdf.NumberOfPages >= 1);
            var text = string.Join(' ', pdf.GetPage(1).GetWords().Select(w => w.Text));
            Assert.Contains("Modernization", text, StringComparison.Ordinal);
            Assert.Contains("Proposal", text, StringComparison.Ordinal);
        }

        var printable = await session.PrepareForPrintAsync();
        Assert.NotNull(printable);
        Assert.True(printable!.DeleteAfterPrint);
        Assert.True(File.Exists(printable.PdfFilePath));
        File.Delete(printable.PdfFilePath);
    }

    [Fact]
    public void WriterBlock_ApplyKindDefaultsSetsExpectedTypography()
    {
        var block = WriterBlock.Create(WriterBlockKind.Paragraph, "text");
        WriterBlock.ApplyKindDefaults(block, WriterBlockKind.Heading1);
        Assert.Equal(18, block.FontSize);
        Assert.True(block.Bold);
        Assert.False(block.Italic);

        WriterBlock.ApplyKindDefaults(block, WriterBlockKind.Quote);
        Assert.True(block.Italic);
        Assert.False(block.Bold);
    }

    [Fact]
    public async Task WriterSession_UndoRedoAndImageRoundTripWork()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "with_image.docx");

        // Minimal valid 1x1 PNG
        var tinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        await using var session = WriterDocumentModule.CreateNew(withSample: false);
        var initialCount = session.Model.Blocks.Count;
        session.ExecuteSnapshotCommand("Add Image", () =>
        {
            var img = WriterBlock.Create(WriterBlockKind.Image);
            img.ImageBytes = tinyPng;
            session.Model.Blocks.Add(img);
        });
        Assert.Equal(initialCount + 1, session.Model.Blocks.Count);
        Assert.True(session.Undo());
        Assert.Equal(initialCount, session.Model.Blocks.Count);
        Assert.True(session.Redo());
        Assert.Equal(initialCount + 1, session.Model.Blocks.Count);

        await session.SaveAsAsync(path);
        var loaded = DocxSerializer.Load(path);
        Assert.Contains(loaded.Blocks, b => b.Kind == WriterBlockKind.Image && b.ImageBytes is { Length: > 20 });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
