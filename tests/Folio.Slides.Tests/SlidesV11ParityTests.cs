using DocumentFormat.OpenXml.Packaging;
using Folio.Slides.Core.IO;
using Folio.Slides.Core.Models;
using Xunit;

namespace Folio.Slides.Tests;

public sealed class SlidesV11ParityTests
{
    [Fact]
    public void RichInlineTextRuns_Hyperlinks_AndBullets_RoundTripPptx()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_slides_rich_{Guid.NewGuid():N}.pptx");
        try
        {
            var deck = new SlideDeckModel { Title = "Rich Text Deck" };
            var page = new SlidePage { BackgroundHex = "#0F172A" };
            page.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Text,
                X = 0.08, Y = 0.12, Width = 0.84, Height = 0.40,
                FontSize = 20,
                TextColorHex = "#F8FAFC",
                Text = "• Ship **bold** and *italic* with [#2DD4BF]accent[/] and [Folio](https://example.com/folio)"
            });
            deck.Slides.Add(page);

            PptxSerializer.Save(deck, tmp);
            var loaded = PptxSerializer.Load(tmp);

            Assert.Single(loaded.Slides);
            var el = Assert.Single(loaded.Slides[0].Elements);
            Assert.NotEmpty(el.RichRuns);
            Assert.Contains(el.RichRuns, r => r.Bold && r.Text.Contains("bold", StringComparison.Ordinal));
            Assert.Contains(el.RichRuns, r => r.Italic && r.Text.Contains("italic", StringComparison.Ordinal));
            Assert.Contains(el.RichRuns, r => string.Equals(r.ColorHex, "#2DD4BF", StringComparison.OrdinalIgnoreCase) && r.Text.Contains("accent", StringComparison.Ordinal));
            Assert.Contains(el.RichRuns, r => r.HyperlinkUrl == "https://example.com/folio" && r.Text.Contains("Folio", StringComparison.Ordinal));
            Assert.Contains("• ", el.Text, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Theory]
    [InlineData(SlideChartKind.Bar)]
    [InlineData(SlideChartKind.StackedBar)]
    [InlineData(SlideChartKind.Line)]
    [InlineData(SlideChartKind.Pie)]
    [InlineData(SlideChartKind.Donut)]
    public void NativeOoxmlChartPart_RoundTripsAllFiveChartKindsAndMultiSeries(SlideChartKind kind)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_slides_chart_{kind}_{Guid.NewGuid():N}.pptx");
        try
        {
            var deck = new SlideDeckModel { Title = "Charts Deck" };
            var page = new SlidePage { BackgroundHex = "#0F172A" };
            var chart = new SlideElement
            {
                Kind = SlideElementKind.Chart,
                ChartKind = kind,
                X = 0.1, Y = 0.2, Width = 0.8, Height = 0.6,
                Text = $"{kind} Metrics",
                ChartData =
                [
                    new("Q1", 40, "#2DD4BF"),
                    new("Q2", 75, "#4F8CFF"),
                    new("Q3", 95, "#A78BFA")
                ]
            };
            if (kind is SlideChartKind.Bar or SlideChartKind.StackedBar or SlideChartKind.Line)
            {
                chart.ChartSeries =
                [
                    new("Revenue", "#2DD4BF", [40, 75, 95]),
                    new("Expenses", "#F59E0B", [25, 42, 51])
                ];
            }
            page.Elements.Add(chart);
            deck.Slides.Add(page);

            PptxSerializer.Save(deck, tmp);

            // Verify real OOXML ChartPart exists in the .pptx package!
            using (var pkg = PresentationDocument.Open(tmp, false))
            {
                var slidePart = pkg.PresentationPart!.SlideParts.First();
                Assert.NotEmpty(slidePart.ChartParts);
            }

            var loaded = PptxSerializer.Load(tmp);
            var el = Assert.Single(loaded.Slides[0].Elements);
            Assert.Equal(SlideElementKind.Chart, el.Kind);
            Assert.Equal(kind, el.ChartKind);
            Assert.Equal($"{kind} Metrics", el.Text);
            Assert.Equal(3, el.ChartData.Count);
            if (kind is SlideChartKind.Bar or SlideChartKind.StackedBar or SlideChartKind.Line)
            {
                Assert.Equal(2, el.ChartSeries.Count);
                Assert.Equal("Revenue", el.ChartSeries[0].Name);
                Assert.Equal("Expenses", el.ChartSeries[1].Name);
            }
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void SlidesToPdf_RendersRichRunsAndAllChartKindsWithoutError()
    {
        var tmpPdf = Path.Combine(Path.GetTempPath(), $"folio_slides_v11_{Guid.NewGuid():N}.pdf");
        try
        {
            var deck = new SlideDeckModel { Title = "V11 Visual Deck", ShowSlideNumbers = true };
            foreach (SlideChartKind kind in Enum.GetValues<SlideChartKind>())
            {
                var page = new SlidePage { BackgroundHex = "#0F172A" };
                page.Elements.Add(new SlideElement
                {
                    Kind = SlideElementKind.Text,
                    X = 0.06, Y = 0.06, Width = 0.88, Height = 0.12,
                    Text = $"**{kind}** *Report* [#2DD4BF]Q4[/] [Docs](https://example.com)",
                    FontSize = 24,
                    TextColorHex = "#F8FAFC"
                });
                page.Elements.Add(new SlideElement
                {
                    Kind = SlideElementKind.Chart,
                    ChartKind = kind,
                    X = 0.10, Y = 0.22, Width = 0.80, Height = 0.65,
                    Text = $"{kind} Chart",
                    ChartData = [new("Q1", 30, "#2DD4BF"), new("Q2", 65, "#4F8CFF"), new("Q3", 90, "#A78BFA")],
                    ChartSeries = [new("2025", "#2DD4BF", [30, 65, 90]), new("2026", "#F59E0B", [45, 80, 110])]
                });
                deck.Slides.Add(page);
            }

            SlidesToPdfConverter.ExportToPdf(deck, deck.Title, tmpPdf);
            Assert.True(File.Exists(tmpPdf));
            Assert.True(new FileInfo(tmpPdf).Length > 2000);
        }
        finally
        {
            if (File.Exists(tmpPdf)) File.Delete(tmpPdf);
        }
    }

    [Fact]
    public void V12Fixes_ChartDataPointsPrecedeCatAndVal_AndReplaceUpdatesRichRuns()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"folio_slides_v12_dpt_{Guid.NewGuid():N}.pptx");
        try
        {
            var deck = new SlideDeckModel { Title = "Schema Order Deck" };
            var page = new SlidePage { BackgroundHex = "#0F172A" };
            page.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Chart,
                ChartKind = SlideChartKind.Pie,
                X = 0.1, Y = 0.1, Width = 0.4, Height = 0.4,
                Text = "Pie",
                ChartData = [new("A", 10, "#2DD4BF"), new("B", 20, "#4F8CFF")]
            });
            page.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Chart,
                ChartKind = SlideChartKind.Bar,
                X = 0.5, Y = 0.1, Width = 0.4, Height = 0.4,
                Text = "SingleBar",
                ChartData = [new("A", 10, "#2DD4BF"), new("B", 20, "#4F8CFF")]
            });
            page.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Text,
                X = 0.1, Y = 0.6, Width = 0.8, Height = 0.2,
                Text = "Hello OldWord",
                RichRuns = [new("Hello ", Bold: true), new("OldWord", Italic: true)]
            });
            deck.Slides.Add(page);

            // ReplaceAllText updates RichRuns too
            var session = new Folio.Slides.Core.Services.SlideDocumentSession(deck);
            Assert.Equal(1, session.ReplaceAllText("OldWord", "NewWord"));
            Assert.Equal("Hello NewWord", session.Model.Slides[0].Elements[2].Text);
            Assert.Contains(session.Model.Slides[0].Elements[2].RichRuns, r => r.Italic && r.Text == "NewWord");

            PptxSerializer.Save(session.Model, tmp);
            using var pkg = PresentationDocument.Open(tmp, false);
            var chartParts = pkg.PresentationPart!.SlideParts.First().ChartParts.ToList();
            Assert.Equal(2, chartParts.Count);
            foreach (var cp in chartParts)
            {
                var ser = cp.ChartSpace!.Descendants<DocumentFormat.OpenXml.Drawing.Charts.PieChartSeries>().FirstOrDefault() as DocumentFormat.OpenXml.OpenXmlElement
                    ?? cp.ChartSpace!.Descendants<DocumentFormat.OpenXml.Drawing.Charts.BarChartSeries>().First();
                var children = ser.ChildElements.ToList();
                var lastDptIdx = children.FindLastIndex(c => c is DocumentFormat.OpenXml.Drawing.Charts.DataPoint);
                var catIdx = children.FindIndex(c => c is DocumentFormat.OpenXml.Drawing.Charts.CategoryAxisData);
                var valIdx = children.FindIndex(c => c is DocumentFormat.OpenXml.Drawing.Charts.Values);
                Assert.True(lastDptIdx >= 0 && lastDptIdx < catIdx && catIdx < valIdx,
                    $"Expected dPt({lastDptIdx}) < cat({catIdx}) < val({valIdx}) per ISO/IEC 29500");
            }
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
