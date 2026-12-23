using Folio.Slides.Core.IO;
using Folio.Slides.Core.Models;
using Folio.Slides.Core.Services;
using Xunit;

namespace Folio.Slides.Tests;

public sealed class SlidesV7ParityTests
{
    [Fact]
    public async Task PptxRoundTrip_PreservesThemeTransitionFooterNumbersRotationShapesAndChart()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_slides7_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var deck = new SlideDeckModel
            {
                Title = "Q4 Board Deck",
                ThemeName = "Ocean",
                Transition = SlideTransitionKind.Zoom,
                ShowSlideNumbers = true,
                FooterText = "Confidential · Q4"
            };
            var slide = new SlidePage { BackgroundHex = "#0B192C", Notes = "Highlight Q4 surge." };
            slide.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Text,
                X = 0.08, Y = 0.08, Width = 0.84, Height = 0.14,
                Text = "Revenue Overview",
                FontFamily = "Georgia",
                FontSize = 36,
                Bold = true,
                Underline = true,
                RotationDegrees = 15,
                TextColorHex = "#F0F9FF"
            });
            slide.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Arrow,
                X = 0.10, Y = 0.25, Width = 0.25, Height = 0.08,
                StrokeColorHex = "#38BDF8", FillColorHex = "#38BDF8"
            });
            slide.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Triangle,
                X = 0.40, Y = 0.25, Width = 0.16, Height = 0.20,
                FillColorHex = "#132A4A", StrokeColorHex = "#38BDF8"
            });
            slide.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Chart,
                X = 0.10, Y = 0.48, Width = 0.80, Height = 0.42,
                Text = "Quarterly ARR",
                ChartData =
                [
                    new("Q1", 40, "#2DD4BF"),
                    new("Q2", 65, "#4F8CFF"),
                    new("Q3", 95, "#A78BFA")
                ]
            });
            deck.Slides.Add(slide);

            var session = new SlideDocumentSession(deck);
            var pptxPath = Path.Combine(dir, "board.pptx");
            await session.SaveAsAsync(pptxPath);

            var reloaded = PptxSerializer.Load(pptxPath);
            Assert.Equal("Ocean", reloaded.ThemeName);
            Assert.Equal(SlideTransitionKind.Zoom, reloaded.Transition);
            Assert.True(reloaded.ShowSlideNumbers);
            Assert.Equal("Confidential · Q4", reloaded.FooterText);

            var s0 = Assert.Single(reloaded.Slides);
            var titleEl = Assert.Single(s0.Elements, e => e.Kind == SlideElementKind.Text);
            Assert.Equal("Georgia", titleEl.FontFamily);
            Assert.True(titleEl.Underline);
            Assert.Equal(15, titleEl.RotationDegrees, 1);

            Assert.Contains(s0.Elements, e => e.Kind == SlideElementKind.Arrow);
            Assert.Contains(s0.Elements, e => e.Kind == SlideElementKind.Triangle);
            var chartEl = Assert.Single(s0.Elements, e => e.Kind == SlideElementKind.Chart);
            Assert.Equal("Quarterly ARR", chartEl.Text);
            Assert.Equal(3, chartEl.ChartData.Count);
            Assert.Equal(95, chartEl.ChartData[2].Value);

            // Also verify PDF export with shapes, chart, footer & numbers
            var pdfPath = Path.Combine(dir, "board.pdf");
            await session.ExportPdfAsync(pdfPath);
            Assert.True(File.Exists(pdfPath));
            Assert.True(new FileInfo(pdfPath).Length > 1500);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MarkdownToSlidesImporter_And_ReplaceAll_WorkCleanlyWithUndo()
    {
        const string md = """
            # Product Launch 2026
            Building local-first software at scale.
            Notes: Open with vision.

            ---
            ## Key Milestones
            - Shipped v7.0 parity
            - Zero cloud lock-in

            ---
            ## Metrics
            | Quarter | Users |
            | --- | --- |
            | Q1 | 1200 |
            | Q2 | 3500 |
            """;

        var session = SlideDocumentModule.CreateNew();
        var count = session.ImportFromMarkdown(md);
        Assert.Equal(3, count);
        Assert.Equal(3, session.Model.Slides.Count);
        Assert.Contains("Open with vision", session.Model.Slides[0].Notes, StringComparison.Ordinal);
        Assert.Contains(session.Model.Slides[2].Elements, e => e.Kind == SlideElementKind.Table && e.TableRows.Count == 3);

        var replaced = session.ReplaceAllText("2026", "2027");
        Assert.Equal(1, replaced);
        Assert.Contains(session.Model.Slides[0].Elements, e => e.Text.Contains("2027", StringComparison.Ordinal));

        Assert.True(session.Undo());
        Assert.Contains(session.Model.Slides[0].Elements, e => e.Text.Contains("2026", StringComparison.Ordinal));
        Assert.True(session.Undo()); // undo import
        Assert.Single(session.Model.Slides);
    }
}
