using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using SkiaSharp;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotosAuditRegressionTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_photo_reg_{Guid.NewGuid():N}");

    public PhotosAuditRegressionTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void EncodeToFile_RejectsDirectGifOverwrite()
    {
        using var bmp = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Bgra8888, SKAlphaType.Premul));
        var gifPath = Path.Combine(_tempDir, "anim.gif");
        Assert.Throws<NotSupportedException>(() => PhotoProcessor.EncodeToFile(bmp, gifPath));
        Assert.False(File.Exists(gifPath));
    }

    [Fact]
    public void ApplyPipeline_FlipHorizontalAfter90Rotation_FlipsScreenHorizontalAxis()
    {
        // 4x2 image with red pixel at top-left (0,0)
        using var src = new SKBitmap(new SKImageInfo(4, 2, SKColorType.Bgra8888, SKAlphaType.Premul));
        src.Erase(SKColors.Black);
        src.SetPixel(0, 0, SKColors.Red);

        // Rotate 90 CW -> 2x4 image: red moves from top-left (0,0) to top-right (1,0)
        using var rotOnly = PhotoProcessor.ApplyPipeline(src, 90, false, false, PhotoAdjustments.Identity);
        Assert.Equal(2, rotOnly.Width);
        Assert.Equal(4, rotOnly.Height);
        Assert.Equal(SKColors.Red, rotOnly.GetPixel(1, 0));

        // Rotate 90 CW + Flip Horizontal -> red should mirror horizontally to top-left (0,0)
        using var rotFlip = PhotoProcessor.ApplyPipeline(src, 90, flipHorizontal: true, flipVertical: false, PhotoAdjustments.Identity);
        Assert.Equal(SKColors.Red, rotFlip.GetPixel(0, 0));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
