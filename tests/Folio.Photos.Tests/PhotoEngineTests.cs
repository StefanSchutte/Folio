using System.Buffers.Binary;
using System.Text;
using Folio.Core.Abstractions;
using Folio.Photos.Core.IO;
using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using Folio.Photos.Core.Services;
using SkiaSharp;
using UglyToad.PdfPig;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotoEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_photos_{Guid.NewGuid():N}");

    [Fact]
    public void PhotoProcessor_TransformsAdjustsCropsResizesAndEncodesAllFormats()
    {
        Directory.CreateDirectory(_tempDir);
        using var src = new SKBitmap(new SKImageInfo(200, 100, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(src))
        {
            c.Clear(new SKColor(180, 90, 40));
            using var p = new SKPaint { Color = new SKColor(20, 200, 240) };
            c.DrawRect(0, 0, 100, 50, p);
        }

        // Rotate 90 swaps width & height
        using (var rotated = PhotoProcessor.ApplyPipeline(src, 90, false, false, PhotoAdjustments.Identity))
        {
            Assert.Equal(100, rotated.Width);
            Assert.Equal(200, rotated.Height);
        }

        // Grayscale equalizes R/G/B channels
        using (var gray = PhotoProcessor.ApplyPipeline(src, 0, false, false, new PhotoAdjustments(Grayscale: true)))
        {
            var px = gray.GetPixel(150, 75);
            Assert.InRange(Math.Abs(px.Red - px.Green), 0, 2);
            Assert.InRange(Math.Abs(px.Green - px.Blue), 0, 2);
        }

        // Invert flips channel values
        using (var inv = PhotoProcessor.ApplyPipeline(src, 0, false, false, new PhotoAdjustments(Invert: true)))
        {
            var origPx = src.GetPixel(150, 75);
            var invPx = inv.GetPixel(150, 75);
            Assert.InRange(origPx.Red + invPx.Red, 252, 258);
        }

        // Crop
        using (var cropped = PhotoProcessor.Crop(src, new PhotoCropRect(0.25, 0.2, 0.5, 0.5)))
        {
            Assert.Equal(100, cropped.Width);
            Assert.Equal(50, cropped.Height);
        }

        // Resize
        using (var resized = PhotoProcessor.Resize(src, 80, 40))
        {
            Assert.Equal(80, resized.Width);
            Assert.Equal(40, resized.Height);
        }

        // Histogram
        var hist = PhotoProcessor.ComputeHistogram(src, bins: 32);
        Assert.Equal(32, hist.Red.Length);
        Assert.True(hist.Luminance.Max() > 0.5f);

        // Encode PNG, JPG, WEBP, BMP and verify signatures + reload
        foreach (var ext in new[] { ".png", ".jpg", ".webp", ".bmp" })
        {
            var path = Path.Combine(_tempDir, "out" + ext);
            PhotoProcessor.EncodeToFile(src, path);
            Assert.True(new FileInfo(path).Length > 100);
            if (ext != ".bmp")
            {
                using var reloaded = PhotoProcessor.LoadBitmap(path);
                Assert.Equal(200, reloaded.Width);
                Assert.Equal(100, reloaded.Height);
            }
            else
            {
                var bytes = File.ReadAllBytes(path);
                Assert.Equal((byte)'B', bytes[0]);
                Assert.Equal((byte)'M', bytes[1]);
            }
        }
    }

    [Fact]
    public async Task PhotoSession_UndoRedoCropResizeSavePrintAndPdfExport()
    {
        Directory.CreateDirectory(_tempDir);
        var pngPath = Path.Combine(_tempDir, "sample.png");
        var pdfPath = Path.Combine(_tempDir, "sample.pdf");

        await using var session = PhotoDocumentModule.CreateNew(withSample: true);
        Assert.Equal("folio.photos", session.ModuleId);
        Assert.True(session.CanSave);
        Assert.True(session.CanPrint);
        Assert.Equal(1280, session.Width);
        Assert.Equal(800, session.Height);
        Assert.False(session.IsDirty);

        session.Rotate(90);
        Assert.Equal(800, session.Width);
        Assert.Equal(1280, session.Height);
        Assert.True(session.IsDirty);

        session.Undo();
        Assert.Equal(1280, session.Width);
        Assert.False(session.IsDirty);

        session.ApplyResize(640, 400);
        Assert.Equal(640, session.Width);
        Assert.Equal(400, session.Height);

        session.ApplyCrop(new PhotoCropRect(0, 0, 0.5, 0.5));
        Assert.Equal(320, session.Width);
        Assert.Equal(200, session.Height);

        session.Undo();
        Assert.Equal(640, session.Width);

        session.SetAdjustments(PhotoAdjustments.Preset("vivid"));
        session.ResetAdjustmentsAndTransforms();
        Assert.True(session.Adjustments.IsIdentity);

        await session.SaveAsAsync(pngPath);
        Assert.False(session.IsDirty);
        Assert.Equal("sample.png", session.Title);

        var converter = new PhotoToPdfConverter(".png");
        await converter.ConvertAsync(new ConversionRequest(pngPath, pdfPath, ".png", ".pdf"));
        using (var pdf = PdfDocument.Open(pdfPath))
        {
            Assert.Equal(1, pdf.NumberOfPages);
        }

        var printable = await session.PrepareForPrintAsync();
        Assert.NotNull(printable);
        Assert.True(printable!.DeleteAfterPrint);
        Assert.True(File.Exists(printable.PdfFilePath));
        File.Delete(printable.PdfFilePath);
    }

    [Fact]
    public void ExifReader_ParsesSyntheticJpegExifAndIgnoresInvalidBytes()
    {
        Assert.Empty(ExifReader.ReadFromBytes([0x89, 0x50, 0x4E, 0x47, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]));

        // Build minimal JPEG with APP1 Exif\0\0 little-endian TIFF containing 1 IFD0 entry: Make (0x010F) = "FolioCam\0"
        var makeBytes = Encoding.ASCII.GetBytes("FolioCam\0");
        using var tiff = new MemoryStream();
        using (var bw = new BinaryWriter(tiff, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write((byte)'I'); bw.Write((byte)'I');
            bw.Write((ushort)42);
            bw.Write((uint)8); // IFD0 offset
            bw.Write((ushort)1); // 1 entry
            bw.Write((ushort)0x010F); // Make
            bw.Write((ushort)2); // ASCII
            bw.Write((uint)makeBytes.Length);
            bw.Write((uint)26); // 8 + 2 + 12 + 4
            bw.Write((uint)0); // next IFD
            bw.Write(makeBytes);
        }
        var tiffBytes = tiff.ToArray();
        var segPayloadLen = 2 + 6 + tiffBytes.Length;
        using var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8, 0xFF, 0xE1]);
        var lenBuf = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)segPayloadLen);
        jpeg.Write(lenBuf);
        jpeg.Write(Encoding.ASCII.GetBytes("Exif\0\0"));
        jpeg.Write(tiffBytes);
        jpeg.Write([0xFF, 0xD9]);

        var exif = ExifReader.ReadFromBytes(jpeg.ToArray());
        Assert.Equal("FolioCam", exif["Camera Make"]);
    }

    [Fact]
    public async Task PhotoSession_SliderPreviewThenCommitUndoesCleanlyToNotDirty()
    {
        await using var session = PhotoDocumentModule.CreateNew(withSample: false);
        var start = session.Adjustments;
        Assert.False(session.IsDirty);

        session.SetAdjustments(new PhotoAdjustments(Brightness: 0.2f), recordUndo: false);
        session.SetAdjustments(new PhotoAdjustments(Brightness: 0.5f), recordUndo: false);
        Assert.True(session.IsDirty);

        session.CommitAdjustmentsChange(start, session.Adjustments);
        Assert.True(session.IsDirty);
        Assert.True(session.CommandHistory.CanUndo);

        Assert.True(session.Undo());
        Assert.Equal(0f, session.Adjustments.Brightness);
        Assert.False(session.IsDirty);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
