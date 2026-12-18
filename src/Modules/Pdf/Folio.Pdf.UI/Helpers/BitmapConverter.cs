using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Folio.Pdf.Core.Models;

namespace Folio.Pdf.UI.Helpers;

internal static class BitmapConverter
{
    public static WriteableBitmap ToAvaloniaBitmap(RenderedPage page, bool invertColors = false)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(page.Width, page.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        byte[] source = page.BgraPixels;
        if (invertColors)
        {
            source = new byte[page.BgraPixels.Length];
            for (var i = 0; i + 3 < source.Length; i += 4)
            {
                var a = page.BgraPixels[i + 3];
                source[i] = (byte)(a - page.BgraPixels[i]);
                source[i + 1] = (byte)(a - page.BgraPixels[i + 1]);
                source[i + 2] = (byte)(a - page.BgraPixels[i + 2]);
                source[i + 3] = a;
            }
        }

        using var fb = bitmap.Lock();
        var rowBytesToCopy = Math.Min(fb.RowBytes, page.Stride);

        if (fb.RowBytes == page.Stride)
        {
            Marshal.Copy(source, 0, fb.Address, source.Length);
        }
        else
        {
            for (var y = 0; y < page.Height; y++)
            {
                var srcOffset = y * page.Stride;
                var dstPtr = IntPtr.Add(fb.Address, y * fb.RowBytes);
                Marshal.Copy(source, srcOffset, dstPtr, rowBytesToCopy);
            }
        }

        return bitmap;
    }
}
