using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using Folio.Photos.Core.Services;
using SkiaSharp;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotosV11ParityTests
{
    [Fact]
    public async Task NonDestructiveCrop_CropsRenderedOutput_AndUncropRestoresFullDimensions()
    {
        using var bmp = PhotoProcessor.GenerateSampleLandscape(200, 100);
        await using var session = new PhotoDocumentSession(PhotoProcessor.CloneBitmap(bmp));

        Assert.Equal(200, session.Width);
        Assert.Equal(100, session.Height);

        session.ApplyCrop(new PhotoCropRect(0.25, 0.25, 0.5, 0.5));
        Assert.Equal(100, session.Width);
        Assert.Equal(50, session.Height);
        Assert.NotNull(session.Adjustments.NonDestructiveCrop);

        session.ClearNonDestructiveCrop();
        Assert.Equal(200, session.Width);
        Assert.Equal(100, session.Height);
        Assert.Null(session.Adjustments.NonDestructiveCrop);

        Assert.True(session.Undo());
        Assert.Equal(100, session.Width);
        Assert.Equal(50, session.Height);
    }

    [Fact]
    public void Vibrance_Whites_Blacks_NoiseReduction_AndFilmGrain_ModifyPixelsCleanly()
    {
        using var src = new SKBitmap(new SKImageInfo(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(src))
        {
            c.Clear(new SKColor(110, 130, 155));
        }

        using var toned = PhotoProcessor.ApplyPipeline(src, 0, false, false, new PhotoAdjustments(
            Vibrance: 0.7f,
            Whites: 0.5f,
            Blacks: -0.4f,
            NoiseReduction: 0.4f,
            FilmGrain: 0.5f));

        Assert.Equal(64, toned.Width);
        Assert.Equal(64, toned.Height);
        var distinct = new HashSet<uint>();
        for (var y = 8; y < 56; y += 4)
            for (var x = 8; x < 56; x += 4)
                distinct.Add((uint)toned.GetPixel(x, y));
        // Deterministic film grain guarantees texture variance on flat input
        Assert.True(distinct.Count > 5);
    }

    [Fact]
    public void SpotHeal_BlendsBlemishTowardCleanSourcePatch()
    {
        using var src = new SKBitmap(new SKImageInfo(100, 100, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(src))
        {
            c.Clear(new SKColor(200, 200, 200)); // clean light gray background
            using var dark = new SKPaint { Color = new SKColor(20, 20, 20) };
            c.DrawCircle(25, 50, 6, dark); // dark blemish at (0.25, 0.50)
        }

        var beforeCenter = src.GetPixel(25, 50);
        Assert.True(beforeCenter.Red < 40);

        using var healed = PhotoProcessor.ApplyPipeline(src, 0, false, false, new PhotoAdjustments(
            SpotHeals: [new PhotoSpotHeal("h1", TargetX: 0.25, TargetY: 0.50, SourceX: 0.75, SourceY: 0.50, RadiusNormalized: 0.08)]));

        var afterCenter = healed.GetPixel(25, 50);
        Assert.True(afterCenter.Red > 170, $"Expected blemish center to heal toward ~200, got R={afterCenter.Red}");
    }

    [Fact]
    public void RadialMask_BrightensCenterOrOutsideWhenInverted()
    {
        using var src = new SKBitmap(new SKImageInfo(100, 100, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(src))
            c.Clear(new SKColor(100, 100, 100));

        using var innerBright = PhotoProcessor.ApplyPipeline(src, 0, false, false, new PhotoAdjustments(
            RadialMasks: [new PhotoRadialMask("m1", 0.5, 0.5, 0.25, 0.25, ExposureDelta: 1.0f, Invert: false)]));
        Assert.True(innerBright.GetPixel(50, 50).Red > innerBright.GetPixel(5, 5).Red + 30);

        using var outerBright = PhotoProcessor.ApplyPipeline(src, 0, false, false, new PhotoAdjustments(
            RadialMasks: [new PhotoRadialMask("m2", 0.5, 0.5, 0.25, 0.25, ExposureDelta: 1.0f, Invert: true)]));
        Assert.True(outerBright.GetPixel(5, 5).Red > outerBright.GetPixel(50, 50).Red + 30);
    }

    [Fact]
    public void FolderRatings_PersistAndRemoveInSidecarJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_ratings_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var imgA = Path.Combine(dir, "sunset.jpg");
            var imgB = Path.Combine(dir, "portrait.png");
            PhotoDocumentSession.SaveFolderRating(imgA, 5);
            PhotoDocumentSession.SaveFolderRating(imgB, 3);

            var loaded = PhotoDocumentSession.LoadFolderRatings(dir);
            Assert.Equal(5, loaded["sunset.jpg"]);
            Assert.Equal(3, loaded["portrait.png"]);

            PhotoDocumentSession.SaveFolderRating(imgB, 0);
            loaded = PhotoDocumentSession.LoadFolderRatings(dir);
            Assert.False(loaded.ContainsKey("portrait.png"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task V12Fixes_PostCropLocalEditsMapToCroppedViewport_AndAutoEnhanceAndPresetsPreserveSpatialEdits()
    {
        // Build a 200x200 image with a dark blemish at pixel (125, 125) -> full-space (0.625, 0.625)
        // After cropping to bottom-right quadrant (0.5, 0.5, 0.5, 0.5), that blemish appears at viewport (0.25, 0.25)!
        using var bmp = new SKBitmap(new SKImageInfo(200, 200, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor(210, 210, 210));
            using var dark = new SKPaint { Color = new SKColor(15, 15, 15) };
            c.DrawCircle(125, 125, 6, dark);
        }

        await using var session = new PhotoDocumentSession(PhotoProcessor.CloneBitmap(bmp));
        session.ApplyCrop(new PhotoCropRect(0.5, 0.5, 0.5, 0.5));
        Assert.Equal(100, session.Width);
        Assert.Equal(100, session.Height);

        // User heals viewport (0.25, 0.25) from clean viewport (0.75, 0.75)
        session.AddSpotHealFromViewport(0.25, 0.25, 0.75, 0.75, 0.08);
        var (frame, _) = session.GetCurrentPreview();
        // Pixel (25, 25) in 100x100 cropped frame should now be healed to light gray (~210)
        var off = 25 * frame.Stride + 25 * 4;
        var healedRed = frame.BgraPixels[off + 2];
        Assert.True(healedRed > 170, $"Expected post-crop spot heal to hit (25,25), got R={healedRed}");

        // Add radial mask + straighten, then run AutoEnhance & Preset — spatial edits MUST survive!
        session.AddRadialMaskFromViewport(0.5, 0.5, 0.3, 0.3, 0.6f, 0.2f, 0.1f, false);
        session.SetAdjustments(session.Adjustments with { StraightenDegrees = 2.5f }, recordUndo: true);

        session.AutoEnhance();
        Assert.NotNull(session.Adjustments.NonDestructiveCrop);
        Assert.Single(session.Adjustments.SpotHeals!);
        Assert.Single(session.Adjustments.RadialMasks!);
        Assert.Equal(2.5f, session.Adjustments.StraightenDegrees);

        var preset = PhotoAdjustments.Preset("cinematic").PreservingSpatialFrom(session.Adjustments);
        session.SetAdjustments(preset, recordUndo: true);
        Assert.NotNull(session.Adjustments.NonDestructiveCrop);
        Assert.Single(session.Adjustments.SpotHeals!);
        Assert.Single(session.Adjustments.RadialMasks!);
        Assert.Equal(2.5f, session.Adjustments.StraightenDegrees);
    }
}
