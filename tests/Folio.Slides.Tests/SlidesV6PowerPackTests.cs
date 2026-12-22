using Folio.Slides.Core.IO;
using Folio.Slides.Core.Models;
using Xunit;

namespace Folio.Slides.Tests;

public sealed class SlidesV6PowerPackTests
{
    [Fact]
    public void SlideLayoutFactory_AndNativeTableElement_RoundTripInPptxAndExportPdf()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_slides6_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var theme = SlideThemePalette.Get("Midnight");
            var deck = new SlideDeckModel { Title = "V6 Deck", ThemeName = theme.Name, Transition = SlideTransitionKind.Fade };
            deck.Slides.Add(SlideLayoutFactory.Create("Title", theme));
            deck.Slides.Add(SlideLayoutFactory.Create("TwoColumn", theme));
            deck.Slides.Add(SlideLayoutFactory.Create("Comparison", theme));
            deck.Slides.Add(SlideLayoutFactory.Create("Quote", theme));

            var tableSlide = SlideLayoutFactory.Create("Blank", theme);
            tableSlide.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Table,
                X = 0.1, Y = 0.2, Width = 0.8, Height = 0.4,
                TableRows = [["Team", "Score"], ["Core", "98"], ["UI", "96"]]
            });
            deck.Slides.Add(tableSlide);

            var pptxPath = Path.Combine(dir, "v6.pptx");
            PptxSerializer.Save(deck, pptxPath);

            var loaded = PptxSerializer.Load(pptxPath);
            Assert.Equal(5, loaded.Slides.Count);
            var tbl = Assert.Single(loaded.Slides[4].Elements, e => e.Kind == SlideElementKind.Table);
            Assert.Equal("Core", tbl.TableRows[1][0]);
            Assert.Equal("98", tbl.TableRows[1][1]);

            var pdfPath = Path.Combine(dir, "v6.pdf");
            SlidesToPdfConverter.ExportToPdf(loaded, loaded.Title, pdfPath);
            Assert.True(new FileInfo(pdfPath).Length > 1000);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
