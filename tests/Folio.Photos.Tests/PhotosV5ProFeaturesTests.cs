using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using SkiaSharp;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotosV5ProFeaturesTests
{
    [Fact]
    public void SharpenVignetteAutoEnhance_AndPrivacyBlur_ProduceValidBitmaps()
    {
        using var bmp = PhotoProcessor.GenerateSampleLandscape(240, 160);
        var auto = PhotoProcessor.AutoEnhance(bmp);
        Assert.False(auto.IsIdentity);

        using var filtered = PhotoProcessor.ApplyPipeline(bmp, 0, false, false, new PhotoAdjustments(Vignette: 0.6f, Sharpen: 0.5f));
        Assert.Equal(240, filtered.Width);
        Assert.Equal(160, filtered.Height);

        using var censored = PhotoProcessor.ApplyPrivacyBlurRect(bmp, new PhotoCropRect(0.25, 0.25, 0.5, 0.5));
        Assert.Equal(240, censored.Width);
        Assert.Equal(160, censored.Height);
    }

    [Fact]
    public void BatchConvertFolder_ConvertsAndResizesAllSupportedImages()
    {
        var root = Path.Combine(Path.GetTempPath(), $"folio_batch5_{Guid.NewGuid():N}");
        var src = Path.Combine(root, "in");
        var dst = Path.Combine(root, "out");
        Directory.CreateDirectory(src);
        try
        {
            using var img1 = PhotoProcessor.GenerateSampleLandscape(320, 200);
            PhotoProcessor.EncodeToFile(img1, Path.Combine(src, "a.png"));
            PhotoProcessor.EncodeToFile(img1, Path.Combine(src, "b.jpg"));

            var count = PhotoProcessor.BatchConvertFolder(src, dst, "webp", maxWidth: 160);
            Assert.Equal(2, count);
            Assert.True(File.Exists(Path.Combine(dst, "a.webp")));
            Assert.True(File.Exists(Path.Combine(dst, "b.webp")));

            using var converted = PhotoProcessor.LoadBitmap(Path.Combine(dst, "a.webp"));
            Assert.Equal(160, converted.Width);
            Assert.Equal(100, converted.Height);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
