using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Folio.Slides.Core.IO;
using Folio.Slides.Core.Models;
using PdfSharp.Pdf.IO;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Folio.Slides.Tests;

public sealed class SlidesV10ParityTests
{
    [Fact]
    public void Pptx_RoundTrips_Morph_Master_Opacity_Animation_Comments_Rehearsed_And_PictureRotation()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_slides_v10_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var path = Path.Combine(tmpDir, "v10_deck.pptx");
            // 1x1 PNG
            byte[] tinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

            var deck = new SlideDeckModel
            {
                Title = "V10 Morph Deck",
                ThemeName = "Ocean",
                Transition = SlideTransitionKind.Morph,
                ShowSlideNumbers = true,
                FooterText = "Confidential v10",
                Master = new SlideMasterSettings("Georgia", "ACME CORP", "Confidential v10", "#38BDF8")
            };

            var s1 = new SlidePage { BackgroundHex = "#0B192C", Notes = "Opening slide notes", RehearsedSeconds = 18.5 };
            s1.Comments.Add(new SlideComment("cmt1", "Reviewer", "Make KPI bolder", DateTimeOffset.UtcNow, Resolved: false));
            s1.Comments.Add(new SlideComment("cmt2", "Lead", "Fixed typography", DateTimeOffset.UtcNow, Resolved: true));
            s1.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Callout,
                X = 0.1, Y = 0.2, Width = 0.4, Height = 0.25,
                Text = "Callout Insight",
                FontFamily = "Georgia",
                Opacity = 0.75,
                AnimationOrder = 2,
                FillColorHex = "#132A4A",
                StrokeColorHex = "#38BDF8",
                TextColorHex = "#F0F9FF"
            });
            s1.Elements.Add(new SlideElement
            {
                Kind = SlideElementKind.Image,
                X = 0.55, Y = 0.2, Width = 0.3, Height = 0.4,
                RotationDegrees = 15.0,
                Opacity = 0.85,
                AnimationOrder = 3,
                ImageBytes = tinyPng
            });
            deck.Slides.Add(s1);

            PptxSerializer.Save(deck, path);
            var loaded = PptxSerializer.Load(path);

            Assert.Equal(SlideTransitionKind.Morph, loaded.Transition);
            Assert.Equal("Georgia", loaded.Master.BrandFontFamily);
            Assert.Equal("ACME CORP", loaded.Master.HeaderBrandText);
            Assert.Equal("#38BDF8", loaded.Master.AccentHex);

            var ls1 = Assert.Single(loaded.Slides);
            Assert.Equal(18.5, ls1.RehearsedSeconds, precision: 2);
            Assert.Equal(2, ls1.Comments.Count);
            Assert.Equal("Make KPI bolder", ls1.Comments[0].Text);
            Assert.True(ls1.Comments[1].Resolved);

            var callout = Assert.Single(ls1.Elements, e => e.Kind == SlideElementKind.Callout);
            Assert.Equal(0.75, callout.Opacity, precision: 2);
            Assert.Equal(2, callout.AnimationOrder);

            var pic = Assert.Single(ls1.Elements, e => e.Kind == SlideElementKind.Image);
            Assert.Equal(15.0, pic.RotationDegrees, precision: 1);
            Assert.Equal(0.85, pic.Opacity, precision: 2);
            Assert.Equal(3, pic.AnimationOrder);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void Pptx_Resolves_External_Theme_SchemeColors()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_slides_scheme_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var path = Path.Combine(tmpDir, "scheme.pptx");
            // Create a valid deck first, then inject a <a:schemeClr val="accent1"/> shape into Slide1
            var seed = new SlideDeckModel { Title = "Scheme Test" };
            seed.Slides.Add(new SlidePage { BackgroundHex = "#0F172A" });
            PptxSerializer.Save(seed, path);

            using (var doc = PresentationDocument.Open(path, isEditable: true))
            {
                var slidePart = doc.PresentationPart!.SlideParts.First();
                var spTree = slidePart.Slide!.CommonSlideData!.ShapeTree!;
                var schemeShape = new P.Shape(
                    new P.NonVisualShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 99U, Name = "SchemeBox" },
                        new P.NonVisualShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.ShapeProperties(
                        new A.Transform2D(new A.Offset { X = 1000000L, Y = 1000000L }, new A.Extents { Cx = 3000000L, Cy = 1500000L }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.Accent2 })),
                    new P.TextBody(
                        new A.BodyProperties(),
                        new A.ListStyle(),
                        new A.Paragraph(
                            new A.Run(
                                new A.RunProperties(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.Accent4 })) { FontSize = 2400 },
                                new A.Text("Themed Text")))));
                spTree.AppendChild(schemeShape);
                slidePart.Slide.Save();
            }

            var loaded = PptxSerializer.Load(path);
            var el = Assert.Single(loaded.Slides[0].Elements, e => e.Text == "Themed Text");
            Assert.Equal("#4F8CFF", el.FillColorHex);
            Assert.Equal("#F59E0B", el.TextColorHex);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void SlidesToPdf_Exports_Handouts_4PerPage_And_Handles_NegativeCharts_And_Callouts()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_slides_handout_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var deck = new SlideDeckModel { Title = "Handout Deck", ShowSlideNumbers = true };
            for (var i = 0; i < 5; i++)
            {
                var p = new SlidePage { BackgroundHex = "#0F172A", Notes = i == 0 ? "Explain variance chart." : string.Empty, RehearsedSeconds = 12 };
                p.Elements.Add(new SlideElement
                {
                    Kind = SlideElementKind.Callout,
                    X = 0.08, Y = 0.1, Width = 0.35, Height = 0.22,
                    Text = $"Callout {i + 1}", FontFamily = "Georgia", FillColorHex = "#1E293B", StrokeColorHex = "#2DD4BF", TextColorHex = "#F8FAFC"
                });
                p.Elements.Add(new SlideElement
                {
                    Kind = SlideElementKind.Chart,
                    X = 0.48, Y = 0.12, Width = 0.44, Height = 0.65,
                    Text = "Profit / Loss",
                    FontFamily = "Consolas",
                    ChartData = [new("Q1", 40, "#2DD4BF"), new("Q2", -18, "#F87171"), new("Q3", 65, "#4F8CFF")]
                });
                deck.Slides.Add(p);
            }

            var fullPdf = Path.Combine(tmpDir, "full.pdf");
            var handoutPdf = Path.Combine(tmpDir, "handouts.pdf");
            SlidesToPdfConverter.ExportToPdf(deck, deck.Title, fullPdf);
            SlidesToPdfConverter.ExportHandoutsToPdf(deck, deck.Title, handoutPdf);

            using var fullDoc = PdfReader.Open(fullPdf, PdfDocumentOpenMode.Import);
            using var handoutDoc = PdfReader.Open(handoutPdf, PdfDocumentOpenMode.Import);
            Assert.Equal(5, fullDoc.PageCount);
            Assert.Equal(2, handoutDoc.PageCount); // 5 slides -> 2 pages at 4 slides/page
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }
}
