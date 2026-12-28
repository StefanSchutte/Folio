using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using Folio.Photos.Core.Models;
using SkiaSharp;

namespace Folio.Photos.Core.Processing;

/// <summary>
/// SkiaSharp-backed non-destructive image processing pipeline:
/// transforms, 5x4 color matrices, Gaussian blur, crop, resize, histogram, and atomic export.
/// </summary>
public static class PhotoProcessor
{
    public static SKBitmap LoadBitmap(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        using var codec = SKCodec.Create(fs) ?? throw new InvalidDataException($"Unsupported or corrupt image: {Path.GetFileName(filePath)}");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(info);
        var result = codec.GetPixels(info, bmp.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bmp.Dispose();
            throw new InvalidDataException($"Failed to decode image ({result}): {Path.GetFileName(filePath)}");
        }
        return bmp;
    }

    public static SKBitmap CloneBitmap(SKBitmap source)
    {
        var copy = new SKBitmap(source.Info);
        source.CopyTo(copy);
        return copy;
    }

    public static SKBitmap ApplyPipeline(
        SKBitmap source,
        int rotationDegrees,
        bool flipHorizontal,
        bool flipVertical,
        PhotoAdjustments adjustments,
        IReadOnlyList<PhotoMarkupItem>? markups = null)
    {
        var normRot = NormalizeRotation(rotationDegrees);
        var swap = normRot is 90 or 270;
        var outW = swap ? source.Height : source.Width;
        var outH = swap ? source.Width : source.Height;

        var info = new SKImageInfo(Math.Max(1, outW), Math.Max(1, outH), SKColorType.Bgra8888, SKAlphaType.Premul);
        var result = new SKBitmap(info);
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.Transparent);

            canvas.Translate(outW / 2f, outH / 2f);
            // Apply flip in output/screen space (before rotation in pre-multiplied matrix order)
            // so Flip Horizontal/Vertical always matches screen axes even after 90/270 rotation.
            canvas.Scale(flipHorizontal ? -1f : 1f, flipVertical ? -1f : 1f);
            if (MathF.Abs(adjustments.StraightenDegrees) >= 0.05f)
            {
                var deg = Math.Clamp(adjustments.StraightenDegrees, -45f, 45f);
                var rad = MathF.Abs(deg) * MathF.PI / 180f;
                var aspect = outW > 0 && outH > 0 ? MathF.Max(outW / (float)outH, outH / (float)outW) : 1f;
                var zoomCover = MathF.Cos(rad) + MathF.Sin(rad) * aspect;
                canvas.Scale(zoomCover, zoomCover);
                canvas.RotateDegrees(deg);
            }
            if (normRot != 0) canvas.RotateDegrees(normRot);
            canvas.Translate(-source.Width / 2f, -source.Height / 2f);

            using var paint = new SKPaint { IsAntialias = true };
            SKColorFilter? colorFilter = null;
            SKColorFilter? lutFilter = null;
            SKColorFilter? composedColor = null;
            SKImageFilter? blurFilter = null;
            SKImageFilter? sharpenFilter = null;
            SKImageFilter? composedFilter = null;
            try
            {
                if (!adjustments.IsIdentity)
                {
                    var matrix = BuildColorMatrix(adjustments);
                    colorFilter = SKColorFilter.CreateColorMatrix(matrix);
                    if (adjustments.HasToneCurve)
                    {
                        var lut = BuildToneCurveLut(adjustments);
                        lutFilter = SKColorFilter.CreateTable(IdentityAlphaLut, lut, lut, lut);
                        composedColor = SKColorFilter.CreateCompose(lutFilter, colorFilter);
                        paint.ColorFilter = composedColor;
                    }
                    else
                    {
                        paint.ColorFilter = colorFilter;
                    }

                    if (adjustments.Sharpen >= 0.01f)
                    {
                        var s = adjustments.Sharpen * 1.25f;
                        float[] kernel =
                        [
                            0f, -s, 0f,
                            -s, 1f + 4f * s, -s,
                            0f, -s, 0f
                        ];
                        sharpenFilter = SKImageFilter.CreateMatrixConvolution(
                            new SKSizeI(3, 3), kernel, 1f, 0f, new SKPointI(1, 1), SKShaderTileMode.Clamp, false);
                    }
                    if (adjustments.BlurSigma >= 0.05f || adjustments.NoiseReduction >= 0.01f)
                    {
                        var sigma = MathF.Max(adjustments.BlurSigma, adjustments.NoiseReduction * 1.45f);
                        blurFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
                    }

                    if (blurFilter is not null && sharpenFilter is not null)
                    {
                        composedFilter = SKImageFilter.CreateCompose(blurFilter, sharpenFilter);
                        paint.ImageFilter = composedFilter;
                    }
                    else
                    {
                        paint.ImageFilter = blurFilter ?? sharpenFilter;
                    }
                }

                using var img = SKImage.FromBitmap(source);
                canvas.DrawImage(img, 0, 0, new SKSamplingOptions(SKFilterMode.Linear), paint);

                if (adjustments.Vignette >= 0.01f)
                {
                    canvas.ResetMatrix();
                    var cx = outW / 2f;
                    var cy = outH / 2f;
                    var radius = MathF.Sqrt(cx * cx + cy * cy);
                    var alpha = (byte)Math.Clamp((int)MathF.Round(adjustments.Vignette * 215f), 0, 235);
                    using var vigShader = SKShader.CreateRadialGradient(
                        new SKPoint(cx, cy),
                        MathF.Max(1f, radius),
                        [SKColors.Transparent, new SKColor(0, 0, 0, alpha)],
                        [0.42f, 1.0f],
                        SKShaderTileMode.Clamp);
                    using var vigPaint = new SKPaint { Shader = vigShader, IsAntialias = true };
                    canvas.DrawRect(0, 0, outW, outH, vigPaint);
                }

                canvas.Flush();

                // Apply color grading (HSL + Split Tone + Vibrance + Grain + Spot Heals + Radial Masks) BEFORE markups
                if (adjustments.HasPixelPass)
                    ApplyPixelPasses(result, adjustments);

                if (markups is { Count: > 0 })
                {
                    canvas.ResetMatrix();
                    DrawMarkups(canvas, result, outW, outH, markups);
                    canvas.Flush();
                }

                if (adjustments.NonDestructiveCrop is { IsValid: true } ndCrop &&
                    (ndCrop.X > 0.001 || ndCrop.Y > 0.001 || ndCrop.Width < 0.999 || ndCrop.Height < 0.999))
                {
                    var cropped = Crop(result, ndCrop);
                    result.Dispose();
                    return cropped;
                }
            }
            finally
            {
                composedColor?.Dispose();
                lutFilter?.Dispose();
                colorFilter?.Dispose();
                composedFilter?.Dispose();
                blurFilter?.Dispose();
                sharpenFilter?.Dispose();
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static readonly byte[] IdentityAlphaLut = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

    private static byte[] BuildToneCurveLut(PhotoAdjustments adj)
    {
        var lut = new byte[256];
        var black = Math.Clamp(adj.LevelsBlack, 0f, 0.45f);
        var white = Math.Clamp(adj.LevelsWhite, MathF.Max(black + 0.05f, 0.55f), 1.0f);
        var gamma = Math.Clamp(adj.LevelsGamma, 0.3f, 3.0f);
        var invGamma = 1f / gamma;

        for (var i = 0; i < 256; i++)
        {
            var x = i / 255f;
            // 3-point Levels
            x = Math.Clamp((x - black) / (white - black), 0f, 1f);
            if (MathF.Abs(gamma - 1f) >= 0.005f)
                x = MathF.Pow(x, invGamma);

            // Shadows lift/crush (peaks in dark tones)
            if (MathF.Abs(adj.Shadows) >= 0.005f)
            {
                var wShadow = (1f - x) * (1f - x);
                x += adj.Shadows * 0.28f * wShadow;
            }
            // Blacks deep-shadow toe
            if (MathF.Abs(adj.Blacks) >= 0.005f)
            {
                var wBlack = MathF.Pow(1f - x, 4f);
                x += adj.Blacks * 0.24f * wBlack;
            }
            // Highlights recover/boost (peaks in bright tones)
            if (MathF.Abs(adj.Highlights) >= 0.005f)
            {
                var wHigh = x * x;
                x += adj.Highlights * 0.28f * wHigh;
            }
            // Whites upper-shoulder highlight roll
            if (MathF.Abs(adj.Whites) >= 0.005f)
            {
                var wWhite = MathF.Pow(x, 4f);
                x += adj.Whites * 0.24f * wWhite;
            }
            // 5-Point Tone Curve spline offsets (Shadows@0.25, Midtones@0.5, Highlights@0.75)
            if (MathF.Abs(adj.CurveShadows) >= 0.005f || MathF.Abs(adj.CurveMidtones) >= 0.005f || MathF.Abs(adj.CurveHighlights) >= 0.005f)
            {
                var b1 = 4f * x * MathF.Pow(1f - x, 3f);
                var b2 = 6f * x * x * (1f - x) * (1f - x);
                var b3 = 4f * x * x * x * (1f - x);
                x += adj.CurveShadows * b1 * 1.4f + adj.CurveMidtones * b2 * 1.4f + adj.CurveHighlights * b3 * 1.4f;
            }
            // Clarity / Dehaze S-curve midtone micro-contrast
            if (MathF.Abs(adj.Clarity) >= 0.005f)
            {
                var sCurve = MathF.Sin((x - 0.5f) * MathF.PI) * 0.5f + 0.5f;
                x += (sCurve - x) * adj.Clarity * 0.55f;
            }
            lut[i] = (byte)Math.Clamp((int)MathF.Round(x * 255f), 0, 255);
        }
        return lut;
    }

    private static void ApplyPixelPasses(SKBitmap bitmap, PhotoAdjustments adj)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var stride = bitmap.RowBytes;
        var ptr = bitmap.GetPixels();

        // 1) Spot Healing (feathered patch copy in normalized image space)
        if (adj.SpotHeals is { Count: > 0 })
        {
            using var snapshot = CloneBitmap(bitmap);
            var srcPtr = snapshot.GetPixels();
            var srcStride = snapshot.RowBytes;
            foreach (var heal in adj.SpotHeals)
            {
                var radPx = Math.Max(4, (int)Math.Round(heal.RadiusNormalized * Math.Min(w, h)));
                var tx = (int)Math.Round(heal.TargetX * w);
                var ty = (int)Math.Round(heal.TargetY * h);
                var sx = (int)Math.Round(heal.SourceX * w);
                var sy = (int)Math.Round(heal.SourceY * h);
                var dx = sx - tx;
                var dy = sy - ty;

                var y0 = Math.Max(0, ty - radPx);
                var y1 = Math.Min(h - 1, ty + radPx);
                var x0 = Math.Max(0, tx - radPx);
                var x1 = Math.Min(w - 1, tx + radPx);
                var dstRow = new byte[w * 4];
                var srcRow = new byte[w * 4];

                for (var y = y0; y <= y1; y++)
                {
                    var sampleY = Math.Clamp(y + dy, 0, h - 1);
                    Marshal.Copy(ptr + y * stride, dstRow, 0, dstRow.Length);
                    Marshal.Copy(srcPtr + sampleY * srcStride, srcRow, 0, srcRow.Length);
                    for (var x = x0; x <= x1; x++)
                    {
                        var dist = MathF.Sqrt((x - tx) * (x - tx) + (y - ty) * (y - ty)) / radPx;
                        if (dist >= 1f) continue;
                        var feather = MathF.Pow(1f - dist, 1.4f);
                        var sampleX = Math.Clamp(x + dx, 0, w - 1);
                        var dOff = x * 4;
                        var sOff = sampleX * 4;
                        for (var ch = 0; ch < 3; ch++)
                            dstRow[dOff + ch] = (byte)Math.Clamp((int)MathF.Round(dstRow[dOff + ch] * (1f - feather) + srcRow[sOff + ch] * feather), 0, 255);
                    }
                    Marshal.Copy(dstRow, 0, ptr + y * stride, dstRow.Length);
                }
            }
        }

        var rowBuf = new byte[w * 4];
        var doHsl = adj.HslMixer is not null && !adj.HslMixer.IsIdentity;
        var doSplit = adj.SplitToneStrength >= 0.01f;
        var doVibrance = MathF.Abs(adj.Vibrance) >= 0.01f;
        var doGrain = adj.FilmGrain >= 0.01f;
        var doMasks = adj.RadialMasks is { Count: > 0 };
        if (!doHsl && !doSplit && !doVibrance && !doGrain && !doMasks) return;

        var hiColor = SKColor.TryParse(adj.HighlightTintHex, out var hc) ? hc : SKColor.Parse("#F59E0B");
        var shColor = SKColor.TryParse(adj.ShadowTintHex, out var sc) ? sc : SKColor.Parse("#3B82F6");
        var splitAmt = Math.Clamp(adj.SplitToneStrength, 0f, 1f) * 0.35f;
        var grainAmp = Math.Clamp(adj.FilmGrain, 0f, 1f) * 0.14f;

        // 8 Hue centers: R=0, O=30, Y=60, G=120, A=180, B=225, P=275, M=320
        ReadOnlySpan<float> centers = [0f, 30f, 60f, 120f, 180f, 225f, 275f, 320f];

        for (var y = 0; y < h; y++)
        {
            var ny = (y + 0.5f) / Math.Max(1, h);
            Marshal.Copy(ptr + y * stride, rowBuf, 0, rowBuf.Length);
            for (var x = 0; x < w; x++)
            {
                var off = x * 4;
                var a = rowBuf[off + 3];
                if (a == 0) continue;

                var r = rowBuf[off + 2] / 255f;
                var g = rowBuf[off + 1] / 255f;
                var b = rowBuf[off] / 255f;

                if (doVibrance)
                {
                    var maxC = MathF.Max(r, MathF.Max(g, b));
                    var minC = MathF.Min(r, MathF.Min(g, b));
                    var avg = (r + g + b) / 3f;
                    var sat = maxC - minC;
                    var skinProtect = (r > g && g > b && (r - g) > 0.04f) ? 0.45f : 1.0f;
                    var amt = adj.Vibrance * (1f - sat) * skinProtect * 0.85f;
                    r = Math.Clamp(r + (r - avg) * amt, 0f, 1f);
                    g = Math.Clamp(g + (g - avg) * amt, 0f, 1f);
                    b = Math.Clamp(b + (b - avg) * amt, 0f, 1f);
                }

                if (doHsl && adj.HslMixer is { } mixer)
                {
                    RgbToHsl(r, g, b, out var hue, out var sat, out var lum);
                    if (sat > 0.03f)
                    {
                        float dSat = 0f, dLum = 0f, dHue = 0f;
                        for (var c = 0; c < 8; c++)
                        {
                            var ch = mixer.GetChannel(c);
                            if (ch.IsNeutral) continue;
                            var dist = MathF.Abs(hue - centers[c]);
                            if (dist > 180f) dist = 360f - dist;
                            var weight = MathF.Max(0f, 1f - dist / 42f);
                            if (weight > 0f)
                            {
                                dSat += ch.Saturation * weight;
                                dLum += ch.Luminance * weight;
                                dHue += ch.Hue * weight;
                            }
                        }
                        if (MathF.Abs(dSat) > 0.001f || MathF.Abs(dLum) > 0.001f || MathF.Abs(dHue) > 0.05f)
                        {
                            hue = (hue + dHue + 360f) % 360f;
                            sat = Math.Clamp(sat * (1f + dSat), 0f, 1f);
                            lum = Math.Clamp(lum + dLum * 0.25f, 0f, 1f);
                            HslToRgb(hue, sat, lum, out r, out g, out b);
                        }
                    }
                }

                if (doSplit)
                {
                    var lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    var wHi = MathF.Max(0f, (lum - 0.5f) * 2f) * splitAmt;
                    var wSh = MathF.Max(0f, (0.5f - lum) * 2f) * splitAmt;
                    r = Math.Clamp(r + (hiColor.Red / 255f - 0.5f) * wHi + (shColor.Red / 255f - 0.5f) * wSh, 0f, 1f);
                    g = Math.Clamp(g + (hiColor.Green / 255f - 0.5f) * wHi + (shColor.Green / 255f - 0.5f) * wSh, 0f, 1f);
                    b = Math.Clamp(b + (hiColor.Blue / 255f - 0.5f) * wHi + (shColor.Blue / 255f - 0.5f) * wSh, 0f, 1f);
                }

                if (doMasks)
                {
                    var nx = (x + 0.5f) / Math.Max(1, w);
                    foreach (var mask in adj.RadialMasks!)
                    {
                        var rx = MathF.Max(0.01f, (float)mask.RadiusX);
                        var ry = MathF.Max(0.01f, (float)mask.RadiusY);
                        var dx = (nx - (float)mask.CenterX) / rx;
                        var dy = (ny - (float)mask.CenterY) / ry;
                        var d = MathF.Sqrt(dx * dx + dy * dy);
                        var inner = Math.Clamp(1f - d, 0f, 1f);
                        var weight = mask.Invert ? (1f - inner * inner * (3f - 2f * inner)) : (inner * inner * (3f - 2f * inner));
                        if (weight <= 0.002f) continue;

                        if (MathF.Abs(mask.ExposureDelta) >= 0.01f)
                        {
                            var gain = MathF.Pow(2f, mask.ExposureDelta * weight * 0.85f);
                            r = Math.Clamp(r * gain, 0f, 1f);
                            g = Math.Clamp(g * gain, 0f, 1f);
                            b = Math.Clamp(b * gain, 0f, 1f);
                        }
                        if (MathF.Abs(mask.SaturationDelta) >= 0.01f)
                        {
                            var lum = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                            var sFactor = 1f + mask.SaturationDelta * weight;
                            r = Math.Clamp(lum + (r - lum) * sFactor, 0f, 1f);
                            g = Math.Clamp(lum + (g - lum) * sFactor, 0f, 1f);
                            b = Math.Clamp(lum + (b - lum) * sFactor, 0f, 1f);
                        }
                        if (MathF.Abs(mask.WarmthDelta) >= 0.01f)
                        {
                            var wm = mask.WarmthDelta * weight * 0.14f;
                            r = Math.Clamp(r + wm, 0f, 1f);
                            b = Math.Clamp(b - wm, 0f, 1f);
                        }
                    }
                }

                if (doGrain)
                {
                    unchecked
                    {
                        uint hash = (uint)(x * 374761393 + y * 668265263);
                        hash = (hash ^ (hash >> 13)) * 1274126177u;
                        var noise = ((hash ^ (hash >> 16)) & 0xFFFF) / 32767.5f - 1.0f;
                        var delta = noise * grainAmp;
                        r = Math.Clamp(r + delta, 0f, 1f);
                        g = Math.Clamp(g + delta, 0f, 1f);
                        b = Math.Clamp(b + delta, 0f, 1f);
                    }
                }

                rowBuf[off + 2] = (byte)Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
                rowBuf[off + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
                rowBuf[off] = (byte)Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
            }
            Marshal.Copy(rowBuf, 0, ptr + y * stride, rowBuf.Length);
        }
    }

    private static void RgbToHsl(float r, float g, float b, out float h, out float s, out float l)
    {
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        l = (max + min) * 0.5f;
        var d = max - min;
        if (d < 1e-5f) { h = 0f; s = 0f; return; }
        s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6f : 0f)) * 60f;
        else if (max == g) h = ((b - r) / d + 2f) * 60f;
        else h = ((r - g) / d + 4f) * 60f;
    }

    private static void HslToRgb(float h, float s, float l, out float r, out float g, out float b)
    {
        if (s < 1e-5f) { r = g = b = l; return; }
        var q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        var p = 2f * l - q;
        var hk = h / 360f;
        r = HueToChannel(p, q, hk + 1f / 3f);
        g = HueToChannel(p, q, hk);
        b = HueToChannel(p, q, hk - 1f / 3f);
    }

    private static float HueToChannel(float p, float q, float t)
    {
        if (t < 0f) t += 1f;
        if (t > 1f) t -= 1f;
        if (t < 1f / 6f) return p + (q - p) * 6f * t;
        if (t < 0.5f) return q;
        if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
        return p;
    }

    private static void DrawMarkups(SKCanvas canvas, SKBitmap surfaceBitmap, int w, int h, IReadOnlyList<PhotoMarkupItem> markups)
    {
        var scale = MathF.Max(1f, MathF.Min(w, h) / 720f);
        using var font = new SKFont(SKTypeface.Default, 18f * scale);

        foreach (var item in markups)
        {
            var color = SKColor.TryParse(item.ColorHex, out var parsed) ? parsed : SKColor.Parse("#EF4444");
            var p1 = new SKPoint((float)(item.X1 * w), (float)(item.Y1 * h));
            var p2 = new SKPoint((float)(item.X2 * w), (float)(item.Y2 * h));

            switch (item.Kind)
            {
                case PhotoMarkupKind.BlurBox:
                {
                    canvas.Flush();
                    var normRect = PhotoCropRect.FromPoints(item.X1, item.Y1, item.X2, item.Y2);
                    if (normRect.IsValid)
                    {
                        var rx = Math.Clamp((int)Math.Round(normRect.X * w), 0, Math.Max(0, w - 1));
                        var ry = Math.Clamp((int)Math.Round(normRect.Y * h), 0, Math.Max(0, h - 1));
                        var rw = Math.Clamp((int)Math.Round(normRect.Width * w), 1, Math.Max(1, w - rx));
                        var rh = Math.Clamp((int)Math.Round(normRect.Height * h), 1, Math.Max(1, h - ry));
                        var blockSize = Math.Max(10, Math.Min(rw, rh) / 10);
                        using var region = Crop(surfaceBitmap, normRect);
                        using var tiny = Resize(region, Math.Max(2, rw / blockSize), Math.Max(2, rh / blockSize));
                        using var tinyImg = SKImage.FromBitmap(tiny);
                        canvas.DrawImage(tinyImg, new SKRect(rx, ry, rx + rw, ry + rh), new SKSamplingOptions(SKFilterMode.Nearest));
                    }
                    break;
                }
                case PhotoMarkupKind.Highlighter:
                {
                    var sw = MathF.Max(12f, item.StrokeWidth * 4.5f * scale);
                    using var paint = new SKPaint
                    {
                        Color = color.WithAlpha(110),
                        StrokeWidth = sw,
                        Style = SKPaintStyle.Stroke,
                        StrokeCap = SKStrokeCap.Round,
                        IsAntialias = true
                    };
                    canvas.DrawLine(p1, p2, paint);
                    break;
                }
                case PhotoMarkupKind.Ellipse:
                {
                    var rect = SKRect.Create(MathF.Min(p1.X, p2.X), MathF.Min(p1.Y, p2.Y), MathF.Abs(p2.X - p1.X), MathF.Abs(p2.Y - p1.Y));
                    using var paint = new SKPaint { Color = color, StrokeWidth = MathF.Max(2f, item.StrokeWidth * scale), Style = SKPaintStyle.Stroke, IsAntialias = true };
                    canvas.DrawOval(rect, paint);
                    break;
                }
                case PhotoMarkupKind.Arrow:
                {
                    var sw = MathF.Max(2f, item.StrokeWidth * scale);
                    using var paint = new SKPaint { Color = color, StrokeWidth = sw, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
                    canvas.DrawLine(p1, p2, paint);
                    var angle = MathF.Atan2(p2.Y - p1.Y, p2.X - p1.X);
                    var headLen = MathF.Max(12f * scale, sw * 4.2f);
                    const float spread = 0.52f;
                    using var builder = new SKPathBuilder();
                    builder.MoveTo(p2);
                    builder.LineTo(p2.X - headLen * MathF.Cos(angle - spread), p2.Y - headLen * MathF.Sin(angle - spread));
                    builder.LineTo(p2.X - headLen * MathF.Cos(angle + spread), p2.Y - headLen * MathF.Sin(angle + spread));
                    builder.Close();
                    using var head = builder.Detach();
                    using var fill = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawPath(head, fill);
                    break;
                }
                case PhotoMarkupKind.Rectangle:
                {
                    var rect = SKRect.Create(MathF.Min(p1.X, p2.X), MathF.Min(p1.Y, p2.Y), MathF.Abs(p2.X - p1.X), MathF.Abs(p2.Y - p1.Y));
                    using var paint = new SKPaint { Color = color, StrokeWidth = MathF.Max(2f, item.StrokeWidth * scale), Style = SKPaintStyle.Stroke, IsAntialias = true };
                    canvas.DrawRoundRect(rect, 6f * scale, 6f * scale, paint);
                    break;
                }
                case PhotoMarkupKind.StepBadge:
                {
                    var rad = 16f * scale;
                    using var bg = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
                    using var rim = new SKPaint { Color = SKColors.White, StrokeWidth = 2.2f * scale, Style = SKPaintStyle.Stroke, IsAntialias = true };
                    canvas.DrawCircle(p1, rad, bg);
                    canvas.DrawCircle(p1, rad, rim);
                    using var badgeFont = new SKFont(SKTypeface.Default, 17f * scale) { Embolden = true };
                    using var fg = new SKPaint { Color = SKColors.White, IsAntialias = true };
                    var label = item.StepNumber.ToString(CultureInfo.InvariantCulture);
                    canvas.DrawText(label, p1.X, p1.Y + 6f * scale, SKTextAlign.Center, badgeFont, fg);
                    break;
                }
                case PhotoMarkupKind.Text when !string.IsNullOrWhiteSpace(item.Text):
                {
                    var tw = font.MeasureText(item.Text);
                    var padX = 10f * scale;
                    var padY = 6f * scale;
                    var box = new SKRect(p1.X, p1.Y, p1.X + tw + padX * 2, p1.Y + font.Size + padY * 2);
                    using var bg = new SKPaint { Color = new SKColor(15, 23, 42, 220), IsAntialias = true };
                    using var border = new SKPaint { Color = color, StrokeWidth = 1.6f * scale, Style = SKPaintStyle.Stroke, IsAntialias = true };
                    using var fg = new SKPaint { Color = SKColors.White, IsAntialias = true };
                    canvas.DrawRoundRect(box, 6f * scale, 6f * scale, bg);
                    canvas.DrawRoundRect(box, 6f * scale, 6f * scale, border);
                    canvas.DrawText(item.Text, box.Left + padX, box.Top + padY + font.Size * 0.82f, SKTextAlign.Left, font, fg);
                    break;
                }
                case PhotoMarkupKind.Watermark when !string.IsNullOrWhiteSpace(item.Text):
                {
                    using var wmFont = new SKFont(SKTypeface.Default, MathF.Max(22f, w * 0.045f));
                    using var wmPaint = new SKPaint { Color = new SKColor(255, 255, 255, 115), IsAntialias = true };
                    canvas.Save();
                    canvas.Translate(w * 0.5f, h * 0.5f);
                    canvas.RotateDegrees(-24f);
                    canvas.DrawText(item.Text, 0, 0, SKTextAlign.Center, wmFont, wmPaint);
                    canvas.Restore();
                    break;
                }
            }
        }
    }

    public static SKBitmap Crop(SKBitmap source, PhotoCropRect rect)
    {
        var x = Math.Clamp((int)Math.Round(rect.X * source.Width), 0, source.Width - 1);
        var y = Math.Clamp((int)Math.Round(rect.Y * source.Height), 0, source.Height - 1);
        var w = Math.Clamp((int)Math.Round(rect.Width * source.Width), 1, source.Width - x);
        var h = Math.Clamp((int)Math.Round(rect.Height * source.Height), 1, source.Height - y);

        var cropped = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(cropped);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, new SKRect(x, y, x + w, y + h), new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear));
        return cropped;
    }

    public static SKBitmap Resize(SKBitmap source, int targetWidth, int targetHeight)
    {
        var w = Math.Clamp(targetWidth, 1, 16384);
        var h = Math.Clamp(targetHeight, 1, 16384);
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        var resized = new SKBitmap(info);
        using var canvas = new SKCanvas(resized);
        canvas.Clear(SKColors.Transparent);
        using var img = SKImage.FromBitmap(source);
        canvas.DrawImage(img, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return resized;
    }

    public static PhotoAdjustments AutoEnhance(SKBitmap bitmap)
    {
        var hist = new int[256];
        var w = bitmap.Width;
        var h = bitmap.Height;
        var step = Math.Max(1, (int)Math.Sqrt((w * (double)h) / 30000.0));
        var ptr = bitmap.GetPixels();
        var stride = bitmap.RowBytes;
        var rowBuf = new byte[w * 4];
        var total = 0;

        for (var y = 0; y < h; y += step)
        {
            Marshal.Copy(ptr + y * stride, rowBuf, 0, rowBuf.Length);
            for (var x = 0; x < w; x += step)
            {
                var off = x * 4;
                if (rowBuf[off + 3] < 16) continue;
                var lum = Math.Clamp((int)(0.2126 * rowBuf[off + 2] + 0.7152 * rowBuf[off + 1] + 0.0722 * rowBuf[off]), 0, 255);
                hist[lum]++;
                total++;
            }
        }

        if (total == 0) return PhotoAdjustments.Identity;

        var lowCut = (int)(total * 0.02);
        var highCut = (int)(total * 0.98);
        int acc = 0, pLow = 0, pHigh = 255;
        for (var i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= lowCut) { pLow = i; break; }
        }
        acc = 0;
        for (var i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc >= highCut) { pHigh = i; break; }
        }

        var span = Math.Max(20, pHigh - pLow);
        var mid = (pLow + pHigh) / 2.0f;
        var brightness = Math.Clamp((128f - mid) / 255f * 0.55f, -0.35f, 0.35f);
        var contrast = Math.Clamp((220f - span) / 255f * 0.65f, 0.06f, 0.42f);
        return new PhotoAdjustments(
            Brightness: MathF.Round(brightness, 2),
            Contrast: MathF.Round(contrast, 2),
            Saturation: 0.12f,
            Sharpen: 0.18f);
    }

    public static SKBitmap ApplyPrivacyBlurRect(SKBitmap source, PhotoCropRect rect)
    {
        var copy = CloneBitmap(source);
        var x = Math.Clamp((int)Math.Round(rect.X * source.Width), 0, source.Width - 1);
        var y = Math.Clamp((int)Math.Round(rect.Y * source.Height), 0, source.Height - 1);
        var w = Math.Clamp((int)Math.Round(rect.Width * source.Width), 1, source.Width - x);
        var h = Math.Clamp((int)Math.Round(rect.Height * source.Height), 1, source.Height - y);

        var blockSize = Math.Max(10, Math.Min(w, h) / 10);
        var tinyW = Math.Max(2, w / blockSize);
        var tinyH = Math.Max(2, h / blockSize);

        using var region = Crop(source, rect);
        using var tiny = Resize(region, tinyW, tinyH);
        using var canvas = new SKCanvas(copy);
        using var tinyImg = SKImage.FromBitmap(tiny);
        canvas.DrawImage(tinyImg, new SKRect(x, y, x + w, y + h), new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();
        return copy;
    }

    public static int BatchConvertFolder(string sourceFolder, string destFolder, string targetExt, int? maxWidth = null, CancellationToken cancellationToken = default)
        => BatchProcessFolder(sourceFolder, destFolder, new PhotoBatchOptions(targetExt, 92, maxWidth), cancellationToken);

    public static int BatchProcessFolder(string sourceFolder, string destFolder, PhotoBatchOptions options, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(sourceFolder))
            throw new DirectoryNotFoundException($"Source folder not found: {sourceFolder}");

        Directory.CreateDirectory(destFolder);
        var ext = "." + options.TargetExt.TrimStart('.').ToLowerInvariant();
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
        var count = 0;
        var markups = !string.IsNullOrWhiteSpace(options.WatermarkText)
            ? new List<PhotoMarkupItem> { new("wm", PhotoMarkupKind.Watermark, 0.5, 0.5, 0.5, 0.5, options.WatermarkText.Trim()) }
            : null;
        var adj = options.Adjustments ?? PhotoAdjustments.Identity;

        foreach (var file in Directory.EnumerateFiles(sourceFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!supported.Contains(Path.GetExtension(file))) continue;

            using var bmp = LoadBitmap(file);
            SKBitmap working = bmp;
            var disposeWorking = false;
            if (!adj.IsIdentity || markups is not null)
            {
                working = ApplyPipeline(bmp, 0, false, false, adj, markups);
                disposeWorking = true;
            }
            SKBitmap output = working;
            var disposeOutput = false;
            if (options.MaxWidth is > 0 && working.Width > options.MaxWidth.Value)
            {
                var targetH = Math.Max(1, (int)Math.Round(working.Height * (options.MaxWidth.Value / (double)working.Width)));
                output = Resize(working, options.MaxWidth.Value, targetH);
                disposeOutput = true;
            }
            try
            {
                var outPath = Path.Combine(destFolder, Path.GetFileNameWithoutExtension(file) + ext);
                EncodeToFile(output, outPath, options.Quality);
                count++;
            }
            finally
            {
                if (disposeOutput) output.Dispose();
                if (disposeWorking) working.Dispose();
            }
        }

        return count;
    }

    public static long EstimateEncodedByteSize(SKBitmap bitmap, string ext, int quality = 90)
    {
        var cleanExt = "." + ext.TrimStart('.').ToLowerInvariant();
        if (cleanExt == ".bmp") return 54L + bitmap.Width * (long)bitmap.Height * 4L;
        var fmt = cleanExt switch
        {
            ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
            ".webp" => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png
        };
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(fmt, Math.Clamp(quality, 10, 100));
        return data?.Size ?? 0;
    }

    public static PhotoFrame ToFrame(SKBitmap bitmap)
    {
        SKBitmap src = bitmap;
        var mustDispose = false;
        if (bitmap.ColorType != SKColorType.Bgra8888)
        {
            src = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            bitmap.CopyTo(src, SKColorType.Bgra8888);
            mustDispose = true;
        }

        try
        {
            var stride = src.RowBytes;
            var pixels = new byte[stride * src.Height];
            Marshal.Copy(src.GetPixels(), pixels, 0, pixels.Length);
            return new PhotoFrame(pixels, src.Width, src.Height, stride);
        }
        finally
        {
            if (mustDispose) src.Dispose();
        }
    }

    public static PhotoHistogram ComputeHistogram(SKBitmap bitmap, int bins = 64)
    {
        var rBins = new int[bins];
        var gBins = new int[bins];
        var bBins = new int[bins];
        var lBins = new int[bins];

        var w = bitmap.Width;
        var h = bitmap.Height;
        var step = Math.Max(1, (int)Math.Sqrt((w * (double)h) / 40000.0));
        var ptr = bitmap.GetPixels();
        var stride = bitmap.RowBytes;
        var rowBuf = new byte[w * 4];
        var scale = (bins - 1) / 255.0;

        for (var y = 0; y < h; y += step)
        {
            Marshal.Copy(ptr + y * stride, rowBuf, 0, rowBuf.Length);
            for (var x = 0; x < w; x += step)
            {
                var off = x * 4;
                var b = rowBuf[off];
                var g = rowBuf[off + 1];
                var r = rowBuf[off + 2];
                var a = rowBuf[off + 3];
                if (a < 16) continue;
                if (bitmap.AlphaType == SKAlphaType.Premul && a < 255)
                {
                    b = (byte)Math.Min(255, b * 255 / a);
                    g = (byte)Math.Min(255, g * 255 / a);
                    r = (byte)Math.Min(255, r * 255 / a);
                }

                var l = (int)(0.2126 * r + 0.7152 * g + 0.0722 * b);
                rBins[(int)(r * scale)]++;
                gBins[(int)(g * scale)]++;
                bBins[(int)(b * scale)]++;
                lBins[Math.Clamp((int)(l * scale), 0, bins - 1)]++;
            }
        }

        var max = Math.Max(1, Math.Max(Math.Max(rBins.Max(), gBins.Max()), Math.Max(bBins.Max(), lBins.Max())));
        float[] Norm(int[] arr) => arr.Select(v => (float)v / max).ToArray();
        return new PhotoHistogram(Norm(rBins), Norm(gBins), Norm(bBins), Norm(lBins));
    }

    public static byte[] EncodeToPngBytes(SKBitmap bitmap)
    {
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Failed to encode PNG bytes.");
        return data.ToArray();
    }

    public static SKBitmap? LoadBitmapFromBytes(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 8) return null;
        using var ms = new MemoryStream(bytes);
        using var codec = SKCodec.Create(ms);
        if (codec is null) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(info);
        var res = codec.GetPixels(info, bmp.GetPixels());
        if (res is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bmp.Dispose();
            return null;
        }
        return bmp;
    }

    public static void EncodeToFile(SKBitmap bitmap, string destinationPath, int quality = 92, bool stripExif = true, string? sourceExifFilePath = null)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var ext = Path.GetExtension(fullDest).ToLowerInvariant();
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            if (ext == ".gif")
            {
                throw new NotSupportedException("Direct .gif encoding is not supported; export as PNG, JPEG, WebP, or BMP instead.");
            }
            if (ext == ".bmp")
            {
                WriteBmp32(bitmap, tempPath);
            }
            else
            {
                var fmt = ext switch
                {
                    ".jpg" or ".jpeg" => SKEncodedImageFormat.Jpeg,
                    ".webp" => SKEncodedImageFormat.Webp,
                    _ => SKEncodedImageFormat.Png
                };

                // Composite onto white background when saving JPEG (no alpha channel)
                SKBitmap toEncode = bitmap;
                var disposeTemp = false;
                if (fmt == SKEncodedImageFormat.Jpeg && bitmap.AlphaType != SKAlphaType.Opaque)
                {
                    toEncode = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
                    using var c = new SKCanvas(toEncode);
                    c.Clear(SKColors.White);
                    using var srcImg = SKImage.FromBitmap(bitmap);
                    c.DrawImage(srcImg, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
                    disposeTemp = true;
                }

                try
                {
                    using var img = SKImage.FromBitmap(toEncode);
                    using var data = img.Encode(fmt, Math.Clamp(quality, 10, 100))
                        ?? throw new InvalidOperationException($"Failed to encode image as {fmt}.");
                    if (!stripExif && fmt == SKEncodedImageFormat.Jpeg &&
                        !string.IsNullOrWhiteSpace(sourceExifFilePath) && File.Exists(sourceExifFilePath))
                    {
                        var app1 = ExtractJpegExifApp1Segment(sourceExifFilePath);
                        if (app1 is { Length: > 4 })
                        {
                            var encoded = data.ToArray();
                            if (encoded.Length > 2 && encoded[0] == 0xFF && encoded[1] == 0xD8)
                            {
                                using var fs = File.Create(tempPath);
                                fs.Write(encoded, 0, 2);
                                fs.Write(app1, 0, app1.Length);
                                fs.Write(encoded, 2, encoded.Length - 2);
                            }
                            else
                            {
                                File.WriteAllBytes(tempPath, encoded);
                            }
                        }
                        else
                        {
                            using var fs = File.Create(tempPath);
                            data.SaveTo(fs);
                        }
                    }
                    else
                    {
                        using var fs = File.Create(tempPath);
                        data.SaveTo(fs);
                    }
                }
                finally
                {
                    if (disposeTemp) toEncode.Dispose();
                }
            }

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

    private static byte[]? ExtractJpegExifApp1Segment(string jpegPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(jpegPath);
            if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8) return null;
            var pos = 2;
            while (pos + 4 < bytes.Length && bytes[pos] == 0xFF)
            {
                var marker = bytes[pos + 1];
                if (marker == 0xDA) break; // SOS
                var segLen = (bytes[pos + 2] << 8) | bytes[pos + 3];
                if (segLen < 2 || pos + 2 + segLen > bytes.Length) break;
                if (marker == 0xE1 && segLen >= 8 &&
                    bytes[pos + 4] == (byte)'E' && bytes[pos + 5] == (byte)'x' &&
                    bytes[pos + 6] == (byte)'i' && bytes[pos + 7] == (byte)'f')
                {
                    var seg = new byte[2 + segLen];
                    Buffer.BlockCopy(bytes, pos, seg, 0, seg.Length);
                    return seg;
                }
                pos += 2 + segLen;
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static void WriteBmp32(SKBitmap bitmap, string path)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var pixelBytes = w * h * 4;
        var header = new byte[54];
        header[0] = (byte)'B';
        header[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(2), 54 + pixelBytes);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(10), 54);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(18), w);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(22), -h); // top-down
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(28), 32);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(34), pixelBytes);

        var frame = ToFrame(bitmap);
        var rowOut = new byte[w * 4];
        using var fs = File.Create(path);
        fs.Write(header);
        for (var y = 0; y < h; y++)
        {
            Buffer.BlockCopy(frame.BgraPixels, y * frame.Stride, rowOut, 0, w * 4);
            if (bitmap.AlphaType == SKAlphaType.Premul)
            {
                for (var x = 0; x < w * 4; x += 4)
                {
                    var a = rowOut[x + 3];
                    if (a > 0 && a < 255)
                    {
                        rowOut[x] = (byte)Math.Min(255, rowOut[x] * 255 / a);
                        rowOut[x + 1] = (byte)Math.Min(255, rowOut[x + 1] * 255 / a);
                        rowOut[x + 2] = (byte)Math.Min(255, rowOut[x + 2] * 255 / a);
                    }
                }
            }
            fs.Write(rowOut, 0, rowOut.Length);
        }
    }

    public static string ComputeAspectRatioLabel(int width, int height)
    {
        if (width <= 0 || height <= 0) return "—";
        var a = width;
        var b = height;
        while (b != 0) { var t = a % b; a = b; b = t; }
        var rw = width / a;
        var rh = height / a;
        if (rw <= 32 && rh <= 32)
            return string.Create(CultureInfo.InvariantCulture, $"{rw}:{rh}");
        return string.Create(CultureInfo.InvariantCulture, $"{width / (double)height:0.##}:1");
    }

    public static int NormalizeRotation(int degrees)
    {
        var n = degrees % 360;
        return n < 0 ? n + 360 : n;
    }

    private static float[] BuildColorMatrix(PhotoAdjustments adj)
    {
        // Identity 5x4 matrix (row-major)
        var m = IdentityMatrix();

        // Exposure (EV stops: 2^ev)
        if (MathF.Abs(adj.Exposure) > 0.001f)
        {
            var gain = MathF.Pow(2f, Math.Clamp(adj.Exposure, -2f, 2f));
            m = Multiply(new[]
            {
                gain, 0, 0, 0, 0,
                0, gain, 0, 0, 0,
                0, 0, gain, 0, 0,
                0, 0, 0, 1, 0
            }, m);
        }

        // Saturation
        if (MathF.Abs(adj.Saturation) > 0.001f)
        {
            var s = 1f + adj.Saturation;
            const float lr = 0.2126f, lg = 0.7152f, lb = 0.0722f;
            var sr = (1f - s) * lr;
            var sg = (1f - s) * lg;
            var sb = (1f - s) * lb;
            m = Multiply(new[]
            {
                sr + s, sg,     sb,     0, 0,
                sr,     sg + s, sb,     0, 0,
                sr,     sg,     sb + s, 0, 0,
                0,      0,      0,      1, 0
            }, m);
        }

        // Temperature (warm / cool) & Tint (green / magenta)
        if (MathF.Abs(adj.Temperature) > 0.001f || MathF.Abs(adj.Tint) > 0.001f)
        {
            var t = adj.Temperature * 0.14f;
            var tn = adj.Tint * 0.12f;
            m = Multiply(new[]
            {
                1 + t + tn * 0.4f, 0, 0, 0, t * 0.25f,
                0, 1 + t * 0.15f - tn, 0, 0, -tn * 0.15f,
                0, 0, 1 - t + tn * 0.4f, 0, -t * 0.25f,
                0, 0, 0, 1, 0
            }, m);
        }

        // Contrast & Brightness
        if (MathF.Abs(adj.Contrast) > 0.001f || MathF.Abs(adj.Brightness) > 0.001f)
        {
            var c = adj.Contrast >= 0 ? 1f + adj.Contrast * 1.4f : 1f + adj.Contrast * 0.75f;
            var offset = 0.5f * (1f - c) + adj.Brightness * 0.45f;
            m = Multiply(new[]
            {
                c, 0, 0, 0, offset,
                0, c, 0, 0, offset,
                0, 0, c, 0, offset,
                0, 0, 0, 1, 0
            }, m);
        }

        if (adj.Grayscale)
        {
            m = Multiply(new[]
            {
                0.2126f, 0.7152f, 0.0722f, 0, 0,
                0.2126f, 0.7152f, 0.0722f, 0, 0,
                0.2126f, 0.7152f, 0.0722f, 0, 0,
                0,       0,       0,       1, 0
            }, m);
        }

        if (adj.Sepia)
        {
            m = Multiply(new[]
            {
                0.393f, 0.769f, 0.189f, 0, 0,
                0.349f, 0.686f, 0.168f, 0, 0,
                0.272f, 0.534f, 0.131f, 0, 0,
                0,      0,      0,      1, 0
            }, m);
        }

        if (adj.Invert)
        {
            m = Multiply(new[]
            {
                -1f, 0, 0, 0, 1f,
                0, -1f, 0, 0, 1f,
                0, 0, -1f, 0, 1f,
                0, 0, 0, 1f, 0
            }, m);
        }

        return m;
    }

    private static float[] IdentityMatrix() =>
    [
        1, 0, 0, 0, 0,
        0, 1, 0, 0, 0,
        0, 0, 1, 0, 0,
        0, 0, 0, 1, 0
    ];

    private static float[] Multiply(float[] a, float[] b)
    {
        var r = new float[20];
        for (var row = 0; row < 4; row++)
        {
            for (var col = 0; col < 5; col++)
            {
                float sum = 0;
                for (var k = 0; k < 4; k++)
                    sum += a[row * 5 + k] * b[k * 5 + col];
                if (col == 4) sum += a[row * 5 + 4];
                r[row * 5 + col] = sum;
            }
        }
        return r;
    }

    /// <summary>
    /// Generates a rich procedural sunset-ridge landscape (1280x800) so users can test
    /// Folio Photos adjustments, presets, crop, resize, and histogram immediately.
    /// </summary>
    public static SKBitmap GenerateSampleLandscape(int width = 1280, int height = 800)
    {
        var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bmp);

        // Sky gradient
        using (var skyPaint = new SKPaint())
        {
            skyPaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0), new SKPoint(0, height * 0.68f),
                [SKColor.Parse("#0F172A"), SKColor.Parse("#1E1B4B"), SKColor.Parse("#6D28D9"), SKColor.Parse("#EA580C"), SKColor.Parse("#FBBF24")],
                [0f, 0.28f, 0.56f, 0.80f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, height * 0.68f, skyPaint);
        }

        // Subtle stars in upper sky
        var rng = new Random(42);
        using (var starPaint = new SKPaint { IsAntialias = true })
        {
            for (var i = 0; i < 90; i++)
            {
                var sx = (float)(rng.NextDouble() * width);
                var sy = (float)(rng.NextDouble() * height * 0.38);
                var alpha = (byte)rng.Next(60, 210);
                var rad = (float)(0.7 + rng.NextDouble() * 1.4);
                starPaint.Color = new SKColor(255, 250, 240, alpha);
                canvas.DrawCircle(sx, sy, rad, starPaint);
            }
        }

        // Glowing sun & halo
        var sunCenter = new SKPoint(width * 0.62f, height * 0.48f);
        using (var halo = new SKPaint { IsAntialias = true })
        {
            halo.Shader = SKShader.CreateRadialGradient(
                sunCenter, width * 0.22f,
                [new SKColor(254, 243, 199, 140), new SKColor(251, 146, 60, 50), SKColors.Transparent],
                [0f, 0.4f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawCircle(sunCenter, width * 0.22f, halo);
        }
        using (var sunPaint = new SKPaint { Color = SKColor.Parse("#FEF3C7"), IsAntialias = true })
        {
            canvas.DrawCircle(sunCenter, width * 0.055f, sunPaint);
        }

        // Mountain ridges
        void DrawRidge(float baseY, float amp, float freq, float phase, string colorHex)
        {
            using var builder = new SKPathBuilder();
            builder.MoveTo(0, height * 0.72f);
            for (var rawX = 0; rawX < width + 12; rawX += 12)
            {
                var x = Math.Min(rawX, width);
                var t = x / (float)width;
                var y = baseY
                    - MathF.Sin(t * freq + phase) * amp
                    - MathF.Sin(t * freq * 2.3f + phase * 1.7f) * (amp * 0.38f)
                    - MathF.Cos(t * freq * 5.1f + phase * 0.4f) * (amp * 0.12f);
                builder.LineTo(x, y);
                if (x == width) break;
            }
            builder.LineTo(width, height * 0.72f);
            builder.Close();
            using var path = builder.Detach();
            using var p = new SKPaint { Color = SKColor.Parse(colorHex), IsAntialias = true };
            canvas.DrawPath(path, p);
        }

        DrawRidge(height * 0.56f, 68, 5.2f, 0.8f, "#4C1D95");
        DrawRidge(height * 0.61f, 56, 6.4f, 2.4f, "#2E1065");
        DrawRidge(height * 0.66f, 40, 4.8f, 4.1f, "#1E1B4B");

        // Lake water gradient
        var lakeTop = height * 0.68f;
        using (var lakePaint = new SKPaint())
        {
            lakePaint.Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, lakeTop), new SKPoint(0, height),
                [SKColor.Parse("#312E81"), SKColor.Parse("#1E1B4B"), SKColor.Parse("#0B1120")],
                [0f, 0.45f, 1f],
                SKShaderTileMode.Clamp);
            canvas.DrawRect(0, lakeTop, width, height - lakeTop, lakePaint);
        }

        // Shimmering sun reflection ripples
        using (var ripplePaint = new SKPaint { IsAntialias = true })
        {
            for (var i = 0; i < 28; i++)
            {
                var frac = i / 28f;
                var ry = lakeTop + 10 + frac * (height - lakeTop - 24);
                var rw = (1f - frac * 0.65f) * 140 + (float)rng.Next(-22, 22);
                var rx = sunCenter.X - rw / 2f + (float)rng.Next(-14, 14);
                ripplePaint.Color = new SKColor(253, 224, 71, (byte)(150 - frac * 115));
                canvas.DrawRoundRect(new SKRoundRect(new SKRect(rx, ry, rx + rw, ry + 3.2f), 2, 2), ripplePaint);
            }
        }

        // Foreground silhouette pines on left & right
        using var pinePaint = new SKPaint { Color = SKColor.Parse("#090D16"), IsAntialias = true };
        void DrawPine(float cx, float baseY, float h)
        {
            using var builder = new SKPathBuilder();
            builder.MoveTo(cx, baseY - h);
            builder.LineTo(cx - h * 0.22f, baseY - h * 0.35f);
            builder.LineTo(cx - h * 0.12f, baseY - h * 0.35f);
            builder.LineTo(cx - h * 0.28f, baseY);
            builder.LineTo(cx + h * 0.28f, baseY);
            builder.LineTo(cx + h * 0.12f, baseY - h * 0.35f);
            builder.LineTo(cx + h * 0.22f, baseY - h * 0.35f);
            builder.Close();
            using var p = builder.Detach();
            canvas.DrawPath(p, pinePaint);
        }

        canvas.DrawRect(0, height * 0.88f, width * 0.22f, height * 0.12f, pinePaint);
        DrawPine(58, height * 0.90f, 165);
        DrawPine(122, height * 0.91f, 128);
        DrawPine(184, height * 0.92f, 96);

        canvas.DrawRect(width * 0.82f, height * 0.89f, width * 0.18f, height * 0.11f, pinePaint);
        DrawPine(width - 68, height * 0.91f, 152);
        DrawPine(width - 134, height * 0.92f, 112);

        return bmp;
    }
}
