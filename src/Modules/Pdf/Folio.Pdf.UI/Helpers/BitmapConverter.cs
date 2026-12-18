using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Folio.Pdf.Core.Models;

namespace Folio.Pdf.UI.Helpers;

internal static class BitmapConverter
{
    public static WriteableBitmap ToAvaloniaBitmap(RenderedPage page)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(page.Width, page.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var fb = bitmap.Lock();
        var rowBytesToCopy = Math.Min(fb.RowBytes, page.Stride);

        if (fb.RowBytes == page.Stride)
        {
            Marshal.Copy(page.BgraPixels, 0, fb.Address, page.BgraPixels.Length);
        }
        else
        {
            for (var y = 0; y < page.Height; y++)
            {
                var srcOffset = y * page.Stride;
                var dstPtr = IntPtr.Add(fb.Address, y * fb.RowBytes);
                Marshal.Copy(page.BgraPixels, srcOffset, dstPtr, rowBytesToCopy);
            }
        }

        return bitmap;
    }
}
