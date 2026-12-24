using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using Folio.Photos.Core.Services;
using SkiaSharp;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotosV10ParityTests
{
    [Fact]
    public void HslHueShift_RunsBeforeMarkups_SoAnnotationsStayUntinted()
    {
        using var bmp = new SKBitmap(new SKImageInfo(80, 80, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(bmp)) c.Clear(new SKColor(220, 40, 40)); // bright red background

        var adj = new PhotoAdjustments(
            SplitToneStrength: 1.0f,
            HighlightTintHex: "#0000FF",
            ShadowTintHex: "#0000FF",
            HslMixer: new PhotoHslMixer(Red: new PhotoHslChannel(Saturation: 0f, Luminance: 0f, Hue: 30f)));

        var markups = new List<PhotoMarkupItem>
        {
            new("m1", PhotoMarkupKind.Rectangle, 0.1, 0.1, 0.9, 0.9, ColorHex: "#00FF00", StrokeWidth: 4f),
            new("m2", PhotoMarkupKind.Ellipse, 0.25, 0.25, 0.75, 0.75, ColorHex: "#FFFF00", StrokeWidth: 3f),
            new("m3", PhotoMarkupKind.Highlighter, 0.1, 0.5, 0.9, 0.5, ColorHex: "#F59E0B", StrokeWidth: 3f),
            new("m4", PhotoMarkupKind.BlurBox, 0.3, 0.3, 0.6, 0.6)
        };

        using var outBmp = PhotoProcessor.ApplyPipeline(bmp, 0, false, false, adj, markups);

        // Background corner shifted hue toward orange (green increased significantly from 40)
        var bgPx = outBmp.GetPixel(2, 2);
        Assert.True(bgPx.Green > 70, $"Expected red background to shift toward orange; got R={bgPx.Red}, G={bgPx.Green}, B={bgPx.Blue}");

        // Markup border pixel at top edge (x=40, y=8) must remain pure green (#00FF00) untinted by SplitTone blue!
        var borderPx = outBmp.GetPixel(40, 8);
        Assert.True(borderPx.Green > 220 && borderPx.Blue < 40,
            $"Expected markup border to remain untinted green; got R={borderPx.Red}, G={borderPx.Green}, B={borderPx.Blue}");
    }

    [Fact]
    public void Session_RemoveMarkupById_And_PngRoundTrip_Work()
    {
        using var bmp = PhotoProcessor.GenerateSampleLandscape(160, 120);
        var session = new PhotoDocumentSession(PhotoProcessor.CloneBitmap(bmp));
        var m1 = new PhotoMarkupItem("id-1", PhotoMarkupKind.Arrow, 0.1, 0.1, 0.5, 0.5);
        var m2 = new PhotoMarkupItem("id-2", PhotoMarkupKind.Ellipse, 0.2, 0.2, 0.8, 0.8);
        session.AddMarkup(m1);
        session.AddMarkup(m2);
        Assert.Equal(2, session.Markups.Count);

        session.RemoveMarkupById("id-1");
        Assert.Single(session.Markups);
        Assert.Equal("id-2", session.Markups[0].Id);

        Assert.True(session.Undo());
        Assert.Equal(2, session.Markups.Count);

        var png = session.ExportRenderedPngBytes();
        using var decoded = PhotoProcessor.LoadBitmapFromBytes(png);
        Assert.NotNull(decoded);
        Assert.Equal(160, decoded.Width);
        Assert.Equal(120, decoded.Height);
    }
}
