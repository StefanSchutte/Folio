using System.Globalization;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Folio.Pdf.Core.IO;

public interface IPdfDocumentWriter
{
    Task SaveAsync(
        PdfDocumentModel model,
        string destinationPath,
        int redactionDpi = 240,
        CancellationToken cancellationToken = default);

    Task ExtractPagesAsync(
        PdfDocumentModel model,
        IReadOnlyList<int> logicalPageIndices,
        string destinationPath,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Writes a <see cref="PdfDocumentModel"/> atomically via a sibling temporary file.
/// Supports reordering, rotating, deleting, merging multiple source PDFs, watermarks,
/// vector annotations, and verified high-DPI burn-in redaction for redacted pages only.
/// </summary>
public sealed class PdfDocumentWriter(IPdfRenderScheduler renderScheduler) : IPdfDocumentWriter
{
    public Task SaveAsync(
        PdfDocumentModel model,
        string destinationPath,
        int redactionDpi = 240,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => WritePages(model, model.Pages, destinationPath, redactionDpi, cancellationToken), cancellationToken);
    }

    public Task ExtractPagesAsync(
        PdfDocumentModel model,
        IReadOnlyList<int> logicalPageIndices,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var selected = logicalPageIndices
                .Where(i => i >= 0 && i < model.Pages.Count)
                .Select(i => model.Pages[i])
                .ToList();

            if (selected.Count == 0)
                throw new ArgumentException("At least one valid page index must be selected.", nameof(logicalPageIndices));

            WritePages(model, selected, destinationPath, redactionDpi: 240, cancellationToken);
        }, cancellationToken);
    }

    private void WritePages(
        PdfDocumentModel model,
        List<PdfPageInfo> pages,
        string destinationPath,
        int redactionDpi,
        CancellationToken cancellationToken)
    {
        if (pages.Count == 0)
            throw new InvalidOperationException("Cannot save a PDF with zero pages.");

        SystemFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var destDir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(destDir);
        var tempPath = Path.Combine(destDir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        var importedDocs = new Dictionary<string, PdfDocument>(StringComparer.OrdinalIgnoreCase);
        var disposables = new List<IDisposable>();

        try
        {
            using (var output = new PdfDocument())
            {
                output.Info.Title = model.Metadata.Title ?? string.Empty;
                output.Info.Author = model.Metadata.Author ?? string.Empty;
                output.Info.Subject = model.Metadata.Subject ?? string.Empty;
                output.Info.Creator = "Folio Document Suite";

                foreach (var pageInfo in pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sourcePath = pageInfo.SourceFilePath ?? model.FilePath;

                    if (pageInfo.HasRedactions)
                    {
                        var outPage = BuildRedactedPage(output, sourcePath, pageInfo, redactionDpi, disposables);
                        DrawOverlays(outPage, pageInfo, model.Watermark, includeRedactions: false, pageRotation: 0);
                    }
                    else
                    {
                        if (!importedDocs.TryGetValue(sourcePath, out var srcDoc))
                        {
                            srcDoc = PdfReader.Open(sourcePath, PdfDocumentOpenMode.Import);
                            importedDocs[sourcePath] = srcDoc;
                        }

                        var outPage = output.AddPage(srcDoc.Pages[pageInfo.SourcePageIndex]);
                        if (pageInfo.RotationDegrees != 0)
                        {
                            outPage.Rotate = PdfPageInfo.NormalizeRotation(outPage.Rotate + pageInfo.RotationDegrees);
                        }

                        if (model.Watermark is not null || pageInfo.Annotations.Count > 0)
                        {
                            DrawOverlays(outPage, pageInfo, model.Watermark, includeRedactions: false, pageRotation: outPage.Rotate);
                        }
                    }
                }

                output.Save(tempPath);
            }

            // Release all imported source handles before atomically replacing destination (required on Windows).
            foreach (var doc in importedDocs.Values)
                doc.Dispose();
            importedDocs.Clear();

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
            throw;
        }
        finally
        {
            foreach (var doc in importedDocs.Values)
                doc.Dispose();
            foreach (var d in disposables)
                d.Dispose();
        }
    }

    private PdfPage BuildRedactedPage(
        PdfDocument output,
        string sourcePath,
        PdfPageInfo pageInfo,
        int dpi,
        List<IDisposable> disposables)
    {
        // Route through IPdfRenderScheduler so non-thread-safe PDFium is never called concurrently,
        // then immediately evict the temporary high-DPI bitmap so it doesn't pollute the viewer cache.
        var redactDocId = $"__redact_{Guid.NewGuid():N}";
        RenderedPage rendered;
        try
        {
            rendered = renderScheduler.RenderAsync(
                redactDocId,
                sourcePath,
                pageInfo.SourcePageIndex,
                dpi,
                pageInfo.RotationDegrees,
                RenderPriority.VisibleViewport).GetAwaiter().GetResult();
        }
        finally
        {
            renderScheduler.EvictDocument(redactDocId);
        }
        var pixels = (byte[])rendered.BgraPixels.Clone();

        foreach (var redaction in pageInfo.Annotations.OfType<RedactionAnnotation>())
        {
            var x0 = Math.Clamp((int)Math.Floor(redaction.Rect.X * rendered.Width), 0, rendered.Width);
            var y0 = Math.Clamp((int)Math.Floor(redaction.Rect.Y * rendered.Height), 0, rendered.Height);
            var x1 = Math.Clamp((int)Math.Ceiling(redaction.Rect.Right * rendered.Width), 0, rendered.Width);
            var y1 = Math.Clamp((int)Math.Ceiling(redaction.Rect.Bottom * rendered.Height), 0, rendered.Height);

            for (var y = y0; y < y1; y++)
            {
                var rowStart = y * rendered.Stride;
                for (var x = x0; x < x1; x++)
                {
                    var idx = rowStart + x * 4;
                    pixels[idx] = 0;     // B
                    pixels[idx + 1] = 0; // G
                    pixels[idx + 2] = 0; // R
                    pixels[idx + 3] = 255; // A
                }
            }
        }

        var pngStream = EncodeBgraToPng(pixels, rendered.Width, rendered.Height, rendered.Stride);
        disposables.Add(pngStream);

        var xImage = XImage.FromStream(pngStream);
        disposables.Add(xImage);

        var outPage = output.AddPage();
        outPage.Width = XUnit.FromPoint(pageInfo.EffectiveWidthPoints);
        outPage.Height = XUnit.FromPoint(pageInfo.EffectiveHeightPoints);

        using var gfx = XGraphics.FromPdfPage(outPage);
        gfx.DrawImage(xImage, 0, 0, outPage.Width.Point, outPage.Height.Point);
        return outPage;
    }

    private static MemoryStream EncodeBgraToPng(byte[] bgraPixels, int width, int height, int stride)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        var dstSpan = bitmap.GetPixelSpan();
        var rowBytes = Math.Min(bitmap.RowBytes, stride);
        for (var y = 0; y < height; y++)
        {
            bgraPixels.AsSpan(y * stride, rowBytes).CopyTo(dstSpan.Slice(y * bitmap.RowBytes, rowBytes));
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var ms = new MemoryStream(encoded.ToArray());
        ms.Position = 0;
        return ms;
    }

    private static void DrawOverlays(
        PdfPage outPage,
        PdfPageInfo pageInfo,
        PdfWatermarkOptions? watermark,
        bool includeRedactions,
        int pageRotation)
    {
        using var gfx = XGraphics.FromPdfPage(outPage, XGraphicsPdfPageOptions.Append);
        var rawW = outPage.Width.Point;
        var rawH = outPage.Height.Point;

        // Align graphics canvas with visual display orientation when page is rotated.
        var rot = PdfPageInfo.NormalizeRotation(pageRotation);
        var (dispW, dispH) = rot is 90 or 270 ? (rawH, rawW) : (rawW, rawH);

        var state = gfx.Save();
        switch (rot)
        {
            case 90:
                gfx.TranslateTransform(rawW, 0);
                gfx.RotateTransform(90);
                break;
            case 180:
                gfx.TranslateTransform(rawW, rawH);
                gfx.RotateTransform(180);
                break;
            case 270:
                gfx.TranslateTransform(0, rawH);
                gfx.RotateTransform(270);
                break;
        }

        if (watermark is not null && !string.IsNullOrWhiteSpace(watermark.Text))
        {
            var wmState = gfx.Save();
            var color = ParseColor(watermark.ColorHex, watermark.Opacity);
            var font = new XFont("FolioSans", watermark.FontSize, XFontStyleEx.Bold);
            var brush = new XSolidBrush(color);
            gfx.TranslateTransform(dispW / 2.0, dispH / 2.0);
            gfx.RotateTransform(watermark.AngleDegrees);
            gfx.DrawString(watermark.Text, font, brush, new XPoint(0, 0), XStringFormats.Center);
            gfx.Restore(wmState);
        }

        foreach (var annotation in pageInfo.Annotations)
        {
            switch (annotation)
            {
                case HighlightAnnotation h:
                {
                    var brush = new XSolidBrush(ParseColor(h.ColorHex, h.Opacity));
                    gfx.DrawRectangle(brush, h.Rect.X * dispW, h.Rect.Y * dispH, h.Rect.Width * dispW, h.Rect.Height * dispH);
                    break;
                }
                case RectAnnotation r:
                {
                    var pen = new XPen(ParseColor(r.StrokeHex, 1.0), r.StrokeWidth);
                    gfx.DrawRectangle(pen, r.Rect.X * dispW, r.Rect.Y * dispH, r.Rect.Width * dispW, r.Rect.Height * dispH);
                    break;
                }
                case TextAnnotation t when !string.IsNullOrWhiteSpace(t.Text):
                {
                    var font = new XFont("FolioSans", t.FontSize, XFontStyleEx.Regular);
                    var brush = new XSolidBrush(ParseColor(t.ColorHex, 1.0));
                    gfx.DrawString(t.Text, font, brush, new XPoint(t.X * dispW, t.Y * dispH), XStringFormats.TopLeft);
                    break;
                }
                case InkAnnotation ink when ink.Points.Count >= 2:
                {
                    var pen = new XPen(ParseColor(ink.StrokeHex, 1.0), ink.StrokeWidth)
                    {
                        LineCap = XLineCap.Round,
                        LineJoin = XLineJoin.Round
                    };
                    var pts = ink.Points.Select(p => new XPoint(p.X * dispW, p.Y * dispH)).ToArray();
                    gfx.DrawLines(pen, pts);
                    break;
                }
                case RedactionAnnotation red when includeRedactions:
                {
                    gfx.DrawRectangle(XBrushes.Black, red.Rect.X * dispW, red.Rect.Y * dispH, red.Rect.Width * dispW, red.Rect.Height * dispH);
                    break;
                }
            }
        }

        gfx.Restore(state);
    }

    private static XColor ParseColor(string hex, double opacity)
    {
        var clean = hex.Trim().TrimStart('#');
        byte r = 0, g = 0, b = 0;
        if (clean.Length == 6)
        {
            r = byte.Parse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            g = byte.Parse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            b = byte.Parse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        var a = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        return XColor.FromArgb(a, r, g, b);
    }
}
