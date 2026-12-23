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

    public static void ExportContactSheetToPdf(
        IReadOnlyList<string> imagePaths,
        string title,
        string destinationPath,
        int columns = 3,
        CancellationToken cancellationToken = default)
    {
        if (imagePaths.Count == 0)
            throw new InvalidOperationException("No images provided for contact sheet.");

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = title;
            doc.Info.Creator = "Folio Photos";

            const double pageW = 595.0;
            const double pageH = 842.0;
            const double margin = 32.0;
            const double gap = 14.0;
            var cols = Math.Clamp(columns, 2, 4);
            var rows = cols + 1;
            var perPage = cols * rows;
            var cellW = (pageW - margin * 2 - gap * (cols - 1)) / cols;
            var cellH = (pageH - margin * 2 - gap * (rows - 1)) / rows;

            for (var start = 0; start < imagePaths.Count; start += perPage)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);
                using var gfx = XGraphics.FromPdfPage(page);
                var borderPen = new XPen(XColor.FromArgb(203, 213, 225), 0.7);

                for (var slot = 0; slot < perPage && start + slot < imagePaths.Count; slot++)
                {
                    var path = imagePaths[start + slot];
                    if (!File.Exists(path)) continue;
                    var r = slot / cols;
                    var c = slot % cols;
                    var cx = margin + c * (cellW + gap);
                    var cy = margin + r * (cellH + gap);

                    try
                    {
                        using var bmp = PhotoProcessor.LoadBitmap(path);
                        using var thumb = bmp.Width > 480 ? PhotoProcessor.Resize(bmp, 480, Math.Max(1, (int)Math.Round(bmp.Height * 480.0 / bmp.Width))) : PhotoProcessor.CloneBitmap(bmp);
                        using var img = SKImage.FromBitmap(thumb);
                        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
                        if (data is null) continue;
                        using var ms = new MemoryStream(data.ToArray());
                        using var xImg = XImage.FromStream(ms);

                        var scale = Math.Min((cellW - 8) / thumb.Width, (cellH - 8) / thumb.Height);
                        var dw = thumb.Width * scale;
                        var dh = thumb.Height * scale;
                        gfx.DrawRectangle(borderPen, new XSolidBrush(XColor.FromArgb(248, 250, 252)), cx, cy, cellW, cellH);
                        gfx.DrawImage(xImg, cx + (cellW - dw) / 2, cy + (cellH - dh) / 2, dw, dh);
                    }
                    catch { /* skip corrupt image */ }
                }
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
