using Folio.Pdf.Core.Models;
using PDFtoImage;
using SkiaSharp;

namespace Folio.Pdf.Core.Rendering;

/// <summary>
/// Low-level synchronous page rasterizer seam.
/// Implementations (such as PDFium) are NOT required to be thread-safe;
/// <see cref="PdfRenderScheduler"/> serializes all calls onto a single worker thread.
/// </summary>
public interface IPdfPageRenderer
{
    RenderedPage RenderPage(string filePath, int sourcePageIndex, int dpi, int rotationDegrees, string? password = null);
}

public sealed class PdfiumPageRenderer : IPdfPageRenderer
{
    public RenderedPage RenderPage(string filePath, int sourcePageIndex, int dpi, int rotationDegrees, string? password = null)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("PDFium rendering is only supported on Windows, Linux, and macOS.");

        using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var options = new RenderOptions(
            Dpi: dpi,
            Rotation: ToPdfRotation(rotationDegrees),
            WithAnnotations: true,
            WithFormFill: true);

        // Guarded above for Windows/Linux/macOS; PDFtoImage's SupportedOSPlatform attributes target desktop + mobile runtimes.
#pragma warning disable CA1416
        using var bitmap = Conversion.ToImage(stream, page: (Index)sourcePageIndex, leaveOpen: true, password: password, options: options);
#pragma warning restore CA1416

        if (bitmap.ColorType == SKColorType.Bgra8888)
        {
            return CopyBitmap(bitmap);
        }

        using var converted = bitmap.Copy(SKColorType.Bgra8888)
            ?? throw new InvalidOperationException("Failed to convert rendered PDF bitmap to BGRA8888.");
        return CopyBitmap(converted);
    }

    private static RenderedPage CopyBitmap(SKBitmap bitmap)
    {
        var pixels = bitmap.GetPixelSpan().ToArray();
        return new RenderedPage(bitmap.Width, bitmap.Height, bitmap.RowBytes, pixels);
    }

    private static PdfRotation ToPdfRotation(int degrees) => PdfPageInfo.NormalizeRotation(degrees) switch
    {
        90 => PdfRotation.Rotate90,
        180 => PdfRotation.Rotate180,
        270 => PdfRotation.Rotate270,
        _ => PdfRotation.Rotate0
    };
}
