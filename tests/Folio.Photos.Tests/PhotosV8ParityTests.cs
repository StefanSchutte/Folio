using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using Folio.Photos.Core.Services;
using SkiaSharp;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotosV8ParityTests
{
    [Fact]
    public void ToneCurve_Clarity_And_SplitToning_TransformPixelsCleanly()
    {
        using var bmp = new SKBitmap(new SKImageInfo(32, 32, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(bmp)) c.Clear(new SKColor(120, 120, 120));

        var adj = new PhotoAdjustments(CurveMidtones: 0.25f, Clarity: 0.4f, SplitToneStrength: 0.5f);
        using var outBmp = PhotoProcessor.ApplyPipeline(bmp, 0, false, false, adj);

        var px = outBmp.GetPixel(16, 16);
        Assert.True(px.Red > 120, $"Expected curve midtone lift, got R={px.Red}");
    }

    [Fact]
    public void HslColorMixer_RedChannelDesaturation_TargetsRedsOnly()
    {
        using var bmp = new SKBitmap(new SKImageInfo(16, 16, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var c = new SKCanvas(bmp))
        {
            using var red = new SKPaint { Color = new SKColor(220, 30, 30) };
            using var blue = new SKPaint { Color = new SKColor(30, 30, 220) };
            c.DrawRect(0, 0, 8, 16, red);
            c.DrawRect(8, 0, 8, 16, blue);
        }

        var mixer = PhotoHslMixer.Identity.WithChannel(0, new PhotoHslChannel(Saturation: -0.9f, Luminance: 0f));
        using var outBmp = PhotoProcessor.ApplyPipeline(bmp, 0, false, false, new PhotoAdjustments(HslMixer: mixer));

        var redPx = outBmp.GetPixel(4, 8);
        var bluePx = outBmp.GetPixel(12, 8);
        Assert.True(redPx.Red - redPx.Green < 40, $"Expected red pixel desaturated, got RGB({redPx.Red},{redPx.Green},{redPx.Blue})");
        Assert.True(bluePx.Blue - bluePx.Red > 150, $"Expected blue pixel untouched, got RGB({bluePx.Red},{bluePx.Green},{bluePx.Blue})");
    }

    [Fact]
    public void PhotoRecipeSerializer_RoundTripsFullAdjustmentsWithHsl()
    {
        var orig = new PhotoAdjustments(
            Exposure: 0.5f,
            CurveShadows: -0.15f,
            CurveMidtones: 0.20f,
            Clarity: 0.35f,
            SplitToneStrength: 0.4f,
            HslMixer: PhotoHslMixer.Identity.WithChannel(5, new PhotoHslChannel(0.45f, -0.1f)));

        var json = PhotoRecipeSerializer.Serialize(orig);
        var restored = PhotoRecipeSerializer.Deserialize(json);

        Assert.NotNull(restored);
        Assert.Equal(orig.Exposure, restored!.Exposure);
        Assert.Equal(orig.CurveMidtones, restored.CurveMidtones);
        Assert.Equal(orig.Clarity, restored.Clarity);
        Assert.Equal(0.45f, restored.HslMixer!.GetChannel(5).Saturation);
    }
}
