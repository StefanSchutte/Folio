using Folio.Core.Abstractions;
using Folio.Photos.Core.Processing;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;

namespace Folio.Photos.Core.IO;

/// <summary>
/// Converts raster images (.png, .jpg, .jpeg, .webp, .bmp) into fit-to-page A4 PDFs.
/// </summary>
public sealed class PhotoToPdfConverter(string sourceExtension) : IDocumentConverter
{
    public string SourceExtension { get; } = sourceExtension;
    public string TargetExtension => ".pdf";
    public string DisplayName => $"Image ({SourceExtension}) to PDF";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            using var bmp = PhotoProcessor.LoadBitmap(request.SourcePath);
            ExportBitmapToPdf(bmp, Path.GetFileNameWithoutExtension(request.SourcePath), request.DestinationPath);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportBitmapToPdf(SKBitmap bitmap, string title, string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var img = SKImage.FromBitmap(bitmap);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new InvalidOperationException("Failed to encode image for PDF export.");
            var pngBytes = data.ToArray();

            using var doc = new PdfDocument();
            doc.Info.Title = title;
            doc.Info.Creator = "Folio Photos";

            var landscape = bitmap.Width > bitmap.Height;
            var pageW = landscape ? 842.0 : 595.0;
            var pageH = landscape ? 595.0 : 842.0;
            const double margin = 32.0;

            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);

            var availW = pageW - margin * 2;
            var availH = pageH - margin * 2;
            var scale = Math.Min(availW / bitmap.Width, availH / bitmap.Height);
            var drawW = bitmap.Width * scale;
            var drawH = bitmap.Height * scale;
            var drawX = (pageW - drawW) / 2.0;
            var drawY = (pageH - drawH) / 2.0;

            using var ms = new MemoryStream(pngBytes);
            using var xImg = XImage.FromStream(ms);
            using (var gfx = XGraphics.FromPdfPage(page))
            {
                gfx.DrawImage(xImg, drawX, drawY, drawW, drawH);
            }

            doc.Save(tempPath);
            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort */ }
            }
            throw;
        }
    }
}
