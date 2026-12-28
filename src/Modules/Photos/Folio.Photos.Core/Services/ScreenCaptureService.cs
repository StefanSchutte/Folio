using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using SkiaSharp;

namespace Folio.Photos.Core.Services;

/// <summary>
/// Serialization and preset persistence for Lightroom-style non-destructive Photo Edit Recipes (.fpreset).
/// </summary>
public static class PhotoRecipeSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Serialize(PhotoAdjustments adjustments)
        => JsonSerializer.Serialize(adjustments, JsonOptions);

    public static PhotoAdjustments? Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PhotoAdjustments>(json, JsonOptions); }
        catch { return null; }
    }

    public static string PresetsDirectory
    {
        get
        {
            var appData = OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
                appData = Path.GetTempPath();
            return Path.Combine(appData, "Folio", "presets");
        }
    }

    public static string SaveCustomPreset(string name, PhotoAdjustments adjustments)
    {
        Directory.CreateDirectory(PresetsDirectory);
        var safe = string.Concat(name.Trim().Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')).Trim();
        if (string.IsNullOrWhiteSpace(safe)) safe = "CustomPreset";
        var path = Path.Combine(PresetsDirectory, $"{safe}.fpreset");
        File.WriteAllText(path, Serialize(adjustments));
        return path;
    }
}

/// <summary>
/// Zero-dependency cross-platform 1-Click Screen Capture into SKBitmap (Win32 GDI BitBlt on Windows;
/// /usr/sbin/screencapture on macOS; gnome-screenshot / grim / ImageMagick import fallback on Linux).
/// </summary>
public static class ScreenCaptureService
{
    public static SKBitmap? CapturePrimaryScreen()
    {
        if (OperatingSystem.IsWindows())
            return CaptureWindows();

        if (OperatingSystem.IsMacOS())
            return CaptureMacOS();

        return CaptureLinuxFallback();
    }

    private static SKBitmap? CaptureMacOS()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_cap_{Guid.NewGuid():N}.png");
        try
        {
            var psi = new ProcessStartInfo("/usr/sbin/screencapture")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-x"); // silent (no shutter sound)
            psi.ArgumentList.Add(tmp);
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            if (File.Exists(tmp) && new FileInfo(tmp).Length > 0)
                return PhotoProcessor.LoadBitmap(tmp);
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }

    private static SKBitmap? CaptureWindows()
    {
        var w = GetSystemMetrics(0); // SM_CXSCREEN
        var h = GetSystemMetrics(1); // SM_CYSCREEN
        if (w <= 0 || h <= 0) return null;

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = CreateCompatibleBitmap(screenDc, w, h);
        var oldObj = SelectObject(memDc, hBitmap);
        try
        {
            const int srccopy = 0x00CC0020;
            if (!BitBlt(memDc, 0, 0, w, h, screenDc, 0, 0, srccopy))
                return null;

            var bmi = new BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0 // BI_RGB
            };

            var pixels = new byte[w * h * 4];
            var rows = GetDIBits(memDc, hBitmap, 0, (uint)h, pixels, ref bmi, 0);
            if (rows == 0) return null;

            // Ensure opaque alpha channel for GDI 32bpp DIBs
            for (var i = 3; i < pixels.Length; i += 4)
                pixels[i] = 255;

            var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque));
            Marshal.Copy(pixels, 0, bmp.GetPixels(), pixels.Length);
            return bmp;
        }
        finally
        {
            SelectObject(memDc, oldObj);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            _ = ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static SKBitmap? CaptureLinuxFallback()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_cap_{Guid.NewGuid():N}.png");
        try
        {
            (string Cmd, string Args)[] candidates =
            [
                ("gnome-screenshot", $"-f \"{tmp}\""),
                ("grim", $"\"{tmp}\""),
                ("import", $"-window root \"{tmp}\"")
            ];
            foreach (var (cmd, args) in candidates)
            {
                try
                {
                    using var p = Process.Start(new ProcessStartInfo(cmd, args) { UseShellExecute = false, CreateNoWindow = true });
                    p?.WaitForExit(4000);
                    if (File.Exists(tmp))
                        return PhotoProcessor.LoadBitmap(tmp);
                }
                catch { /* try next */ }
            }
            return null;
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, byte[] lpvBits, ref BitmapInfoHeader lpbi, uint uUsage);
}
