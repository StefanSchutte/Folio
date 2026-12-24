using Folio.Slides.Core.Models;
using Xunit;

namespace Folio.Slides.Tests;

public sealed class SlidesV8ParityTests
{
    [Fact]
    public void SlideMaster_SmartArt_And_MorphInterpolation_Work()
    {
        var theme = SlideThemePalette.Get("Midnight");
        var deck = new SlideDeckModel
        {
            Title = "Q4 Executive Review",
            Transition = SlideTransitionKind.Morph,
            Master = new SlideMasterSettings("Georgia", "FOLIO CORP", "Confidential 2026", theme.AccentHex)
        };

        var s1 = new SlidePage { BackgroundHex = theme.BackgroundHex };
        s1.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.10, Y = 0.20, Width = 0.20, Height = 0.20, Text = "Hero" });
        s1.Comments.Add(new SlideComment("c1", "Alex", "Tighten subtitle", DateTimeOffset.UtcNow));

        var s2 = new SlidePage { BackgroundHex = theme.BackgroundHex };
        s2.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.50, Y = 0.40, Width = 0.40, Height = 0.30, Text = "Hero", RotationDegrees = 20 });

        deck.Slides.Add(s1);
        deck.Slides.Add(s2);

        // Apply Slide Master across all slides
        var updated = deck.ApplyMasterToAllSlides();
        Assert.Equal(2, updated);
        Assert.Equal("Georgia", s1.Elements[0].FontFamily);
        Assert.Equal("Georgia", s2.Elements[0].FontFamily);
        Assert.Contains(s1.Elements, e => e.Text == "FOLIO CORP");
        Assert.Equal("Confidential 2026", deck.FooterText);

        // Morph smooth interpolation at t = 0.5
        var mid = SlideMorphInterpolator.Interpolate(s1, s2, 0.5);
        var heroMid = Assert.Single(mid.Elements, e => e.Text == "Hero");
        Assert.Equal(0.30, heroMid.X, precision: 3);
        Assert.Equal(0.30, heroMid.Y, precision: 3);
        Assert.Equal(0.30, heroMid.Width, precision: 3);
        Assert.Equal(10.0, heroMid.RotationDegrees, precision: 3);

        // SmartArt generators
        Assert.Equal(7, SlideSmartArtFactory.Create("Process", theme).Count);
        Assert.Equal(9, SlideSmartArtFactory.Create("Timeline", theme).Count);
        Assert.Equal(4, SlideSmartArtFactory.Create("Funnel", theme).Count);
        Assert.Equal(4, SlideSmartArtFactory.Create("OrgChart", theme).Count);
    }
}
