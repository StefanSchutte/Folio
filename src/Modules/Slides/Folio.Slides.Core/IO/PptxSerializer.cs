using System.Globalization;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Folio.Slides.Core.Models;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using P = DocumentFormat.OpenXml.Presentation;

namespace Folio.Slides.Core.IO;

/// <summary>
/// Reads and writes standard 16:9 OpenXML (.pptx) presentations via DocumentFormat.OpenXml (MIT).
/// </summary>
public static class PptxSerializer
{
    private const long SlideWidthEmu = 12192000L;  // 13.333 in (16:9 widescreen)
    private const long SlideHeightEmu = 6858000L;  // 7.5 in

    public static SlideDeckModel Load(string filePath)
    {
        var deck = new SlideDeckModel { Title = Path.GetFileNameWithoutExtension(filePath) };
        using var doc = PresentationDocument.Open(filePath, isEditable: false);
        var presPart = doc.PresentationPart;
        var pres = presPart?.Presentation;
        if (presPart is null || pres is null)
        {
            deck.Slides.Add(new SlidePage());
            return deck;
        }

        if (!string.IsNullOrWhiteSpace(doc.PackageProperties.Title))
            deck.Title = doc.PackageProperties.Title;
        var masterFont = deck.Master.BrandFontFamily;
        var masterBrand = deck.Master.HeaderBrandText;
        var masterAccent = deck.Master.AccentHex;
        var transitionExplicit = false;
        if (!string.IsNullOrWhiteSpace(doc.PackageProperties.Keywords))
        {
            foreach (var token in doc.PackageProperties.Keywords.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (token.StartsWith("theme=", StringComparison.OrdinalIgnoreCase))
                    deck.ThemeName = token[6..];
                else if (token.StartsWith("numbers=", StringComparison.OrdinalIgnoreCase))
                    deck.ShowSlideNumbers = string.Equals(token[8..], "true", StringComparison.OrdinalIgnoreCase);
                else if (token.StartsWith("footer=", StringComparison.OrdinalIgnoreCase))
                    deck.FooterText = Uri.UnescapeDataString(token[7..]);
                else if (token.StartsWith("transition=", StringComparison.OrdinalIgnoreCase) &&
                         Enum.TryParse<SlideTransitionKind>(token[11..], ignoreCase: true, out var parsedTr))
                {
                    deck.Transition = parsedTr;
                    transitionExplicit = true;
                }
                else if (token.StartsWith("masterFont=", StringComparison.OrdinalIgnoreCase))
                    masterFont = Uri.UnescapeDataString(token[11..]);
                else if (token.StartsWith("masterBrand=", StringComparison.OrdinalIgnoreCase))
                    masterBrand = Uri.UnescapeDataString(token[12..]);
                else if (token.StartsWith("masterAccent=", StringComparison.OrdinalIgnoreCase))
                    masterAccent = Uri.UnescapeDataString(token[13..]);
            }
        }
        deck.Master = new SlideMasterSettings(masterFont, masterBrand, deck.FooterText, masterAccent);

        var schemeColors = BuildThemeColorMap(presPart);

        long sldW = pres.SlideSize?.Cx?.Value ?? SlideWidthEmu;
        long sldH = pres.SlideSize?.Cy?.Value ?? SlideHeightEmu;
        if (sldW <= 0) sldW = SlideWidthEmu;
        if (sldH <= 0) sldH = SlideHeightEmu;

        var slideIds = pres.SlideIdList?.Elements<P.SlideId>() ?? [];
        var transitionDetected = false;
        foreach (var sid in slideIds)
        {
            if (sid.RelationshipId?.Value is not { } rId) continue;
            if (!presPart.TryGetPartById(rId, out var part) || part is not SlidePart slidePart) continue;

            if (!transitionExplicit && !transitionDetected && slidePart.Slide?.GetFirstChild<P.Transition>() is { } tr)
            {
                if (tr.GetFirstChild<P.PushTransition>() is not null) deck.Transition = SlideTransitionKind.Slide;
                else if (tr.GetFirstChild<P.ZoomTransition>() is not null) deck.Transition = SlideTransitionKind.Zoom;
                else if (tr.GetFirstChild<P.FadeTransition>() is not null) deck.Transition = SlideTransitionKind.Fade;
                transitionDetected = true;
            }

            var page = new SlidePage();
            var bgFill = slidePart.Slide?.CommonSlideData?.Background?.BackgroundProperties?.GetFirstChild<A.SolidFill>();
            var bgHex = ResolveSolidFillHex(bgFill, schemeColors);
            page.BackgroundHex = !string.IsNullOrWhiteSpace(bgHex) ? bgHex : "#FFFFFF";

            var spTree = slidePart.Slide?.CommonSlideData?.ShapeTree;
            if (spTree is not null)
            {
                ApplySlideMeta(spTree.NonVisualGroupShapeProperties?.NonVisualDrawingProperties?.Description?.Value, page);
                foreach (var child in spTree.ChildElements)
                {
                    switch (child)
                    {
                        case P.Shape sp:
                            if (ReadShape(sp, slidePart, sldW, sldH, schemeColors) is { } el) page.Elements.Add(el);
                            break;
                        case P.Picture pic:
                            if (ReadPicture(pic, slidePart, sldW, sldH) is { } imgEl) page.Elements.Add(imgEl);
                            break;
                        case P.GraphicFrame gf:
                            if (ReadChartFrame(gf, slidePart, sldW, sldH) is { } chartEl) page.Elements.Add(chartEl);
                            else if (ReadTableFrame(gf, sldW, sldH) is { } tblEl) page.Elements.Add(tblEl);
                            break;
                    }
                }
            }

            // Speaker notes
            var notesPart = slidePart.NotesSlidePart;
            if (notesPart?.NotesSlide is not null)
            {
                var notesTexts = notesPart.NotesSlide.Descendants<P.Shape>()
                    .Where(s => s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value == P.PlaceholderValues.Body)
                    .SelectMany(s => s.TextBody?.Elements<A.Paragraph>() ?? [])
                    .Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text)))
                    .ToList();
                page.Notes = string.Join("\n", notesTexts).Trim();
            }

            deck.Slides.Add(page);
        }

        if (deck.Slides.Count == 0)
            deck.Slides.Add(new SlidePage());

        return deck;
    }

    private static SlideElement? ReadTableFrame(P.GraphicFrame gf, long sldW, long sldH)
    {
        var tbl = gf.Graphic?.GraphicData?.GetFirstChild<A.Table>();
        if (tbl is null) return null;

        var xfrm = gf.Transform;
        var x = (xfrm?.Offset?.X?.Value ?? 0L) / (double)sldW;
        var y = (xfrm?.Offset?.Y?.Value ?? 0L) / (double)sldH;
        var w = (xfrm?.Extents?.Cx?.Value ?? (long)(sldW * 0.7)) / (double)sldW;
        var h = (xfrm?.Extents?.Cy?.Value ?? (long)(sldH * 0.4)) / (double)sldH;

        var rows = new List<List<string>>();
        foreach (var tr in tbl.Elements<A.TableRow>())
        {
            var cells = new List<string>();
            foreach (var tc in tr.Elements<A.TableCell>())
            {
                var txt = string.Join("\n", tc.TextBody?.Elements<A.Paragraph>().Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))) ?? []);
                cells.Add(txt);
            }
            if (cells.Count > 0) rows.Add(cells);
        }

        if (rows.Count == 0) return null;

        // Detect Folio native chart round-trip marker
        var descr = gf.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties?.Description?.Value;
        var (metaOp, metaAnim) = ParseElementMeta(descr);
        if (!string.IsNullOrWhiteSpace(descr) && descr.StartsWith("FolioChart|", StringComparison.Ordinal))
        {
            var rawPayload = descr["FolioChart|".Length..];
            var metaIdx = rawPayload.IndexOf("|FolioMeta|", StringComparison.Ordinal);
            var chartTitle = metaIdx >= 0 ? rawPayload[..metaIdx] : rawPayload;
            var items = new List<SlideChartItem>();
            for (var r = 1; r < rows.Count; r++)
            {
                var label = rows[r].Count > 0 ? rows[r][0] : $"Item {r}";
                var val = rows[r].Count > 1 && double.TryParse(rows[r][1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                var hex = rows[r].Count > 2 && rows[r][2].StartsWith('#') ? rows[r][2] : "#2DD4BF";
                items.Add(new SlideChartItem(label, val, hex));
            }
            return new SlideElement
            {
                Kind = SlideElementKind.Chart,
                X = Math.Clamp(x, 0, 0.95),
                Y = Math.Clamp(y, 0, 0.95),
                Width = Math.Clamp(w, 0.1, 1.0),
                Height = Math.Clamp(h, 0.08, 1.0),
                Text = chartTitle,
                FontSize = 13,
                Opacity = metaOp,
                AnimationOrder = metaAnim,
                TextColorHex = "#F8FAFC",
                FillColorHex = "#1E293B",
                StrokeColorHex = "#334155",
                ChartData = items
            };
        }

        return new SlideElement
        {
            Kind = SlideElementKind.Table,
            X = Math.Clamp(x, 0, 0.95),
            Y = Math.Clamp(y, 0, 0.95),
            Width = Math.Clamp(w, 0.1, 1.0),
            Height = Math.Clamp(h, 0.08, 1.0),
            FontSize = 14,
            Opacity = metaOp,
            AnimationOrder = metaAnim,
            TextColorHex = "#F8FAFC",
            FillColorHex = "#1E293B",
            StrokeColorHex = "#475569",
            TableRows = rows
        };
    }

    private static P.GraphicFrame BuildTableFrame(SlideElement el, uint id)
    {
        var x = (long)Math.Round(el.X * SlideWidthEmu);
        var y = (long)Math.Round(el.Y * SlideHeightEmu);
        var cx = Math.Max(400000L, (long)Math.Round(el.Width * SlideWidthEmu));
        var cy = Math.Max(300000L, (long)Math.Round(el.Height * SlideHeightEmu));

        var cols = Math.Max(1, el.TableRows.Max(r => r.Count));
        var colW = cx / cols;
        var rowH = cy / Math.Max(1, el.TableRows.Count);

        var grid = new A.TableGrid();
        for (var c = 0; c < cols; c++)
            grid.AppendChild(new A.GridColumn { Width = colW });

        var tbl = new A.Table(new A.TableProperties { FirstRow = true, BandRow = true }, grid);
        var textHex = (el.TextColorHex ?? "F8FAFC").TrimStart('#');
        var fillHex = (el.FillColorHex ?? "1E293B").TrimStart('#');

        for (var r = 0; r < el.TableRows.Count; r++)
        {
            var tr = new A.TableRow { Height = rowH };
            for (var c = 0; c < cols; c++)
            {
                var cellText = c < el.TableRows[r].Count ? el.TableRows[r][c] : string.Empty;
                var rp = new A.RunProperties(new A.SolidFill(new A.RgbColorModelHex { Val = textHex }))
                {
                    Language = "en-US",
                    FontSize = (int)Math.Round(Math.Clamp(el.FontSize, 9, 32) * 100),
                    Bold = r == 0
                };
                var tc = new A.TableCell(
                    new A.TextBody(
                        new A.BodyProperties(),
                        new A.ListStyle(),
                        new A.Paragraph(new A.Run(rp, new A.Text(cellText)))),
                    new A.TableCellProperties(new A.SolidFill(new A.RgbColorModelHex { Val = fillHex })));
                tr.AppendChild(tc);
            }
            tbl.AppendChild(tr);
        }

        return new P.GraphicFrame(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"Table {id}", Description = BuildElementMeta(el) },
                new P.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(new A.Offset { X = x, Y = y }, new A.Extents { Cx = cx, Cy = cy }),
            new A.Graphic(new A.GraphicData(tbl) { Uri = "http://schemas.openxmlformats.org/drawingml/2006/table" }));
    }

    public static void Save(SlideDeckModel deck, string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using (var doc = PresentationDocument.Create(tempPath, PresentationDocumentType.Presentation))
            {
                doc.PackageProperties.Title = deck.Title;
                doc.PackageProperties.Creator = "Folio Slides";
                doc.PackageProperties.Keywords = string.Create(
                    CultureInfo.InvariantCulture,
                    $"theme={deck.ThemeName};numbers={deck.ShowSlideNumbers};transition={deck.Transition};footer={Uri.EscapeDataString(deck.FooterText ?? string.Empty)};masterFont={Uri.EscapeDataString(deck.Master.BrandFontFamily ?? "Segoe UI")};masterBrand={Uri.EscapeDataString(deck.Master.HeaderBrandText ?? string.Empty)};masterAccent={Uri.EscapeDataString(deck.Master.AccentHex ?? "#2DD4BF")}");

                var presPart = doc.AddPresentationPart();
                var slideMasterPart = presPart.AddNewPart<SlideMasterPart>("rIdMaster1");
                var slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>("rIdLayout1");

                slideLayoutPart.SlideLayout = new P.SlideLayout(
                    new P.CommonSlideData(new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1U, Name = "" },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(new A.TransformGroup()))),
                    new P.ColorMapOverride(new A.MasterColorMapping()))
                { Type = P.SlideLayoutValues.Blank, Preserve = true };
                slideLayoutPart.SlideLayout.Save();
                slideLayoutPart.AddPart(slideMasterPart, "rIdMasterRef");

                var themePart = slideMasterPart.AddNewPart<ThemePart>("rIdTheme1");
                themePart.Theme = BuildMinimalTheme();
                themePart.Theme.Save();

                slideMasterPart.SlideMaster = new P.SlideMaster(
                    new P.CommonSlideData(new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1U, Name = "" },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(new A.TransformGroup()))),
                    new P.ColorMap
                    {
                        Background1 = A.ColorSchemeIndexValues.Light1,
                        Text1 = A.ColorSchemeIndexValues.Dark1,
                        Background2 = A.ColorSchemeIndexValues.Light2,
                        Text2 = A.ColorSchemeIndexValues.Dark2,
                        Accent1 = A.ColorSchemeIndexValues.Accent1,
                        Accent2 = A.ColorSchemeIndexValues.Accent2,
                        Accent3 = A.ColorSchemeIndexValues.Accent3,
                        Accent4 = A.ColorSchemeIndexValues.Accent4,
                        Accent5 = A.ColorSchemeIndexValues.Accent5,
                        Accent6 = A.ColorSchemeIndexValues.Accent6,
                        Hyperlink = A.ColorSchemeIndexValues.Hyperlink,
                        FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink
                    },
                    new P.SlideLayoutIdList(new P.SlideLayoutId { Id = 2147483649U, RelationshipId = "rIdLayout1" }));
                slideMasterPart.SlideMaster.Save();

                var slideIdList = new P.SlideIdList();
                uint slideId = 256U;

                for (var i = 0; i < deck.Slides.Count; i++)
                {
                    var page = deck.Slides[i];
                    var sldPart = presPart.AddNewPart<SlidePart>($"rIdSlide{i + 1}");
                    sldPart.AddPart(slideLayoutPart, "rIdLayout");

                    var spTree = new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1U, Name = "", Description = BuildSlideMeta(page) },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(new A.TransformGroup()));

                    uint shapeId = 2U;
                    foreach (var el in page.Elements)
                    {
                        if (el.Kind == SlideElementKind.Image)
                        {
                            if (el.ImageBytes is { Length: > 0 })
                                spTree.AppendChild(BuildPicture(sldPart, el, shapeId++));
                        }
                        else if (el.Kind == SlideElementKind.Table && el.TableRows.Count > 0)
                        {
                            spTree.AppendChild(BuildTableFrame(el, shapeId++));
                        }
                        else if (el.Kind == SlideElementKind.Chart && (el.ChartData.Count > 0 || el.ChartSeries.Count > 0))
                        {
                            spTree.AppendChild(BuildOpenXmlChartFrame(sldPart, el, shapeId++));
                        }
                        else
                        {
                            spTree.AppendChild(BuildShape(sldPart, el, shapeId++));
                        }
                    }

                    var cSld = new P.CommonSlideData(
                        new P.Background(new P.BackgroundProperties(
                            new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(page.BackgroundHex) }))),
                        spTree);

                    var slideXml = new P.Slide(cSld, new P.ColorMapOverride(new A.MasterColorMapping()));
                    if (deck.Transition != SlideTransitionKind.None)
                    {
                        var tr = new P.Transition();
                        if (deck.Transition == SlideTransitionKind.Slide) tr.AppendChild(new P.PushTransition());
                        else if (deck.Transition == SlideTransitionKind.Zoom) tr.AppendChild(new P.ZoomTransition());
                        else tr.AppendChild(new P.FadeTransition());
                        slideXml.AppendChild(tr);
                    }
                    sldPart.Slide = slideXml;
                    sldPart.Slide.Save();

                    if (!string.IsNullOrWhiteSpace(page.Notes))
                    {
                        var notesPart = sldPart.AddNewPart<NotesSlidePart>("rIdNotes");
                        notesPart.AddPart(sldPart, "rIdSlide");
                        var notesBody = new P.TextBody(new A.BodyProperties(), new A.ListStyle());
                        foreach (var noteLine in page.Notes.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                        {
                            notesBody.AppendChild(new A.Paragraph(
                                new A.Run(new A.Text(noteLine))));
                        }
                        notesPart.NotesSlide = new P.NotesSlide(
                            new P.CommonSlideData(new P.ShapeTree(
                                new P.NonVisualGroupShapeProperties(
                                    new P.NonVisualDrawingProperties { Id = 1U, Name = "" },
                                    new P.NonVisualGroupShapeDrawingProperties(),
                                    new P.ApplicationNonVisualDrawingProperties()),
                                new P.GroupShapeProperties(new A.TransformGroup()),
                                new P.Shape(
                                    new P.NonVisualShapeProperties(
                                        new P.NonVisualDrawingProperties { Id = 2U, Name = "Notes" },
                                        new P.NonVisualShapeDrawingProperties(),
                                        new P.ApplicationNonVisualDrawingProperties(new P.PlaceholderShape { Type = P.PlaceholderValues.Body, Index = 1U })),
                                    new P.ShapeProperties(),
                                    notesBody))));
                        notesPart.NotesSlide.Save();
                    }

                    slideIdList.AppendChild(new P.SlideId { Id = slideId++, RelationshipId = $"rIdSlide{i + 1}" });
                }

                presPart.Presentation = new P.Presentation(
                    new P.SlideMasterIdList(new P.SlideMasterId { Id = 2147483648U, RelationshipId = "rIdMaster1" }),
                    slideIdList,
                    new P.SlideSize { Cx = (int)SlideWidthEmu, Cy = (int)SlideHeightEmu, Type = P.SlideSizeValues.Screen16x9 },
                    new P.NotesSize { Cx = 6858000, Cy = 9144000 });
                presPart.Presentation.Save();
            }

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort */ }
            }
            throw;
        }
    }

    private static P.Shape BuildShape(SlidePart slidePart, SlideElement el, uint id)
    {
        var x = (long)Math.Round(el.X * SlideWidthEmu);
        var y = (long)Math.Round(el.Y * SlideHeightEmu);
        var cx = Math.Max(12700L, (long)Math.Round(el.Width * SlideWidthEmu));
        var cy = Math.Max(12700L, (long)Math.Round(el.Height * SlideHeightEmu));

        var preset = el.Kind switch
        {
            SlideElementKind.Ellipse => A.ShapeTypeValues.Ellipse,
            SlideElementKind.Line => A.ShapeTypeValues.Line,
            SlideElementKind.Arrow => A.ShapeTypeValues.RightArrow,
            SlideElementKind.Triangle => A.ShapeTypeValues.Triangle,
            SlideElementKind.Callout => A.ShapeTypeValues.WedgeRoundRectangleCallout,
            SlideElementKind.Rectangle when el.CornerRadius > 2 => A.ShapeTypeValues.RoundRectangle,
            _ => A.ShapeTypeValues.Rectangle
        };

        var xfrm = new A.Transform2D(
            new A.Offset { X = x, Y = y },
            new A.Extents { Cx = cx, Cy = cy });
        if (Math.Abs(el.RotationDegrees) > 0.01)
            xfrm.Rotation = (int)Math.Round(el.RotationDegrees * 60000.0);

        var spPr = new P.ShapeProperties(
            xfrm,
            new A.PresetGeometry(new A.AdjustValueList()) { Preset = preset });

        if (!string.IsNullOrWhiteSpace(el.FillColorHex))
            spPr.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(el.FillColorHex) }));
        else
            spPr.AppendChild(new A.NoFill());

        if (!string.IsNullOrWhiteSpace(el.StrokeColorHex))
            spPr.AppendChild(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(el.StrokeColorHex) })) { Width = 15875 });

        var textBody = new P.TextBody(
            new A.BodyProperties { Wrap = A.TextWrappingValues.Square, Anchor = el.Kind == SlideElementKind.Text ? A.TextAnchoringTypeValues.Top : A.TextAnchoringTypeValues.Center },
            new A.ListStyle());

        var align = el.Alignment switch
        {
            SlideAlignment.Center => A.TextAlignmentTypeValues.Center,
            SlideAlignment.Right => A.TextAlignmentTypeValues.Right,
            _ => A.TextAlignmentTypeValues.Left
        };
        var fontSz = (int)Math.Round(Math.Clamp(el.FontSize, 8, 96) * 100);
        var paragraphs = SlideRichTextParser.GetParagraphs(el);
        foreach (var paraRuns in paragraphs)
        {
            var pPr = new A.ParagraphProperties { Alignment = align };
            var workingRuns = paraRuns.Select(r => r with { }).ToList();
            if (workingRuns.Count > 0 && workingRuns[0].Text.StartsWith("• ", StringComparison.Ordinal))
            {
                pPr.AppendChild(new A.CharacterBullet { Char = "•" });
                workingRuns[0] = workingRuns[0] with { Text = workingRuns[0].Text[2..] };
            }
            var para = new A.Paragraph(pPr);
            foreach (var run in workingRuns)
            {
                var rPr = new A.RunProperties
                {
                    Language = "en-US",
                    FontSize = fontSz,
                    Bold = run.Bold,
                    Italic = run.Italic,
                    Underline = run.Underline ? A.TextUnderlineValues.Single : A.TextUnderlineValues.None
                };
                rPr.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(run.ColorHex ?? el.TextColorHex) }));
                if (!string.IsNullOrWhiteSpace(el.FontFamily))
                    rPr.AppendChild(new A.LatinFont { Typeface = el.FontFamily });
                if (!string.IsNullOrWhiteSpace(run.HyperlinkUrl) && Uri.TryCreate(run.HyperlinkUrl, UriKind.Absolute, out var linkUri))
                {
                    var hRel = slidePart.AddHyperlinkRelationship(linkUri, true);
                    rPr.AppendChild(new A.HyperlinkOnClick { Id = hRel.Id });
                }
                para.AppendChild(new A.Run(rPr, new A.Text(run.Text)));
            }
            textBody.AppendChild(para);
        }

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"{el.Kind}_{id}", Description = BuildElementMeta(el) },
                new P.NonVisualShapeDrawingProperties { TextBox = el.Kind == SlideElementKind.Text },
                new P.ApplicationNonVisualDrawingProperties()),
            spPr,
            textBody);
    }

    private static P.GraphicFrame BuildOpenXmlChartFrame(SlidePart slidePart, SlideElement el, uint id)
    {
        var x = (long)Math.Round(el.X * SlideWidthEmu);
        var y = (long)Math.Round(el.Y * SlideHeightEmu);
        var cx = Math.Max(400000L, (long)Math.Round(el.Width * SlideWidthEmu));
        var cy = Math.Max(300000L, (long)Math.Round(el.Height * SlideHeightEmu));

        var chartPart = slidePart.AddNewPart<ChartPart>();
        var rId = slidePart.GetIdOfPart(chartPart);

        var categories = el.ChartData.Count > 0
            ? el.ChartData.Select(d => d.Label).ToList()
            : Enumerable.Range(1, el.ChartSeries.FirstOrDefault()?.Values.Count ?? 1).Select(i => $"C{i}").ToList();

        var seriesList = el.ChartSeries.Count > 0
            ? el.ChartSeries
            : [new SlideChartSeries(string.IsNullOrWhiteSpace(el.Text) ? "Series 1" : el.Text, el.ChartData.FirstOrDefault()?.ColorHex ?? "#2DD4BF", el.ChartData.Select(d => d.Value).ToList())];

        static C.StringCache BuildCatCache(List<string> cats)
        {
            var sc = new C.StringCache(new C.PointCount { Val = (uint)cats.Count });
            for (uint i = 0; i < cats.Count; i++)
                sc.AppendChild(new C.StringPoint(new C.NumericValue(cats[(int)i])) { Index = i });
            return sc;
        }

        static C.NumberingCache BuildNumCache(List<double> vals)
        {
            var nc = new C.NumberingCache(new C.FormatCode("General"), new C.PointCount { Val = (uint)vals.Count });
            for (uint i = 0; i < vals.Count; i++)
                nc.AppendChild(new C.NumericPoint(new C.NumericValue(vals[(int)i].ToString("G15", CultureInfo.InvariantCulture))) { Index = i });
            return nc;
        }

        var plotArea = new C.PlotArea(new C.Layout());
        uint ax1 = 48650112U, ax2 = 48672768U;

        if (el.ChartKind == SlideChartKind.Pie || el.ChartKind == SlideChartKind.Donut)
        {
            var first = seriesList[0];
            var ser = new C.PieChartSeries(
                new C.Index { Val = 0U },
                new C.Order { Val = 0U },
                new C.SeriesText(new C.NumericValue(first.Name)));
            // ISO/IEC 29500 CT_PieSer requires <c:dPt> BEFORE <c:cat> and <c:val>
            for (uint i = 0; i < el.ChartData.Count; i++)
            {
                ser.AppendChild(new C.DataPoint(
                    new C.Index { Val = i },
                    new C.ChartShapeProperties(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(el.ChartData[(int)i].ColorHex) }))));
            }
            ser.AppendChild(new C.CategoryAxisData(new C.StringLiteral(BuildCatCache(categories).ChildElements.Select(c => c.CloneNode(true)))));
            ser.AppendChild(new C.Values(new C.NumberLiteral(BuildNumCache(first.Values).ChildElements.Select(c => c.CloneNode(true)))));
            if (el.ChartKind == SlideChartKind.Donut)
                plotArea.AppendChild(new C.DoughnutChart(new C.VaryColors { Val = true }, ser, new C.HoleSize { Val = 55 }));
            else
                plotArea.AppendChild(new C.PieChart(new C.VaryColors { Val = true }, ser));
        }
        else if (el.ChartKind == SlideChartKind.Line)
        {
            var lc = new C.LineChart(new C.Grouping { Val = C.GroupingValues.Standard });
            for (uint s = 0; s < seriesList.Count; s++)
            {
                var ser = seriesList[(int)s];
                lc.AppendChild(new C.LineChartSeries(
                    new C.Index { Val = s },
                    new C.Order { Val = s },
                    new C.SeriesText(new C.NumericValue(ser.Name)),
                    new C.ChartShapeProperties(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(ser.ColorHex) })) { Width = 28575 }),
                    new C.CategoryAxisData(new C.StringLiteral(BuildCatCache(categories).ChildElements.Select(c => c.CloneNode(true)))),
                    new C.Values(new C.NumberLiteral(BuildNumCache(ser.Values).ChildElements.Select(c => c.CloneNode(true))))));
            }
            lc.AppendChild(new C.AxisId { Val = ax1 });
            lc.AppendChild(new C.AxisId { Val = ax2 });
            plotArea.AppendChild(lc);
        }
        else
        {
            var bc = new C.BarChart(
                new C.BarDirection { Val = C.BarDirectionValues.Column },
                new C.BarGrouping { Val = el.ChartKind == SlideChartKind.StackedBar ? C.BarGroupingValues.Stacked : C.BarGroupingValues.Clustered });
            for (uint s = 0; s < seriesList.Count; s++)
            {
                var ser = seriesList[(int)s];
                var bSer = new C.BarChartSeries(
                    new C.Index { Val = s },
                    new C.Order { Val = s },
                    new C.SeriesText(new C.NumericValue(ser.Name)),
                    new C.ChartShapeProperties(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(ser.ColorHex) })));
                // ISO/IEC 29500 CT_BarSer requires <c:dPt> BEFORE <c:cat> and <c:val>
                if (seriesList.Count == 1 && el.ChartData.Count > 0)
                {
                    for (uint i = 0; i < el.ChartData.Count; i++)
                    {
                        bSer.AppendChild(new C.DataPoint(
                            new C.Index { Val = i },
                            new C.ChartShapeProperties(new A.SolidFill(new A.RgbColorModelHex { Val = Hex6(el.ChartData[(int)i].ColorHex) }))));
                    }
                }
                bSer.AppendChild(new C.CategoryAxisData(new C.StringLiteral(BuildCatCache(categories).ChildElements.Select(c => c.CloneNode(true)))));
                bSer.AppendChild(new C.Values(new C.NumberLiteral(BuildNumCache(ser.Values).ChildElements.Select(c => c.CloneNode(true)))));
                bc.AppendChild(bSer);
            }
            bc.AppendChild(new C.AxisId { Val = ax1 });
            bc.AppendChild(new C.AxisId { Val = ax2 });
            plotArea.AppendChild(bc);
        }

        if (el.ChartKind is not (SlideChartKind.Pie or SlideChartKind.Donut))
        {
            plotArea.AppendChild(new C.CategoryAxis(
                new C.AxisId { Val = ax1 },
                new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
                new C.Delete { Val = false },
                new C.AxisPosition { Val = C.AxisPositionValues.Bottom },
                new C.CrossingAxis { Val = ax2 }));
            plotArea.AppendChild(new C.ValueAxis(
                new C.AxisId { Val = ax2 },
                new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
                new C.Delete { Val = false },
                new C.AxisPosition { Val = C.AxisPositionValues.Left },
                new C.CrossingAxis { Val = ax1 }));
        }

        var title = new C.Title(
            new C.ChartText(
                new C.RichText(
                    new A.BodyProperties(),
                    new A.ListStyle(),
                    new A.Paragraph(new A.Run(new A.Text(el.Text ?? "Chart"))))));

        chartPart.ChartSpace = new C.ChartSpace(
            new C.Chart(
                title,
                plotArea,
                new C.Legend(new C.LegendPosition { Val = C.LegendPositionValues.Bottom })));
        chartPart.ChartSpace.Save();

        return new P.GraphicFrame(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"Chart {id}", Description = BuildElementMeta(el) },
                new P.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(new A.Offset { X = x, Y = y }, new A.Extents { Cx = cx, Cy = cy }),
            new A.Graphic(new A.GraphicData(new C.ChartReference { Id = rId })
            {
                Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart"
            }));
    }

    private static SlideElement? ReadChartFrame(P.GraphicFrame gf, SlidePart slidePart, long sldW, long sldH)
    {
        var chartRef = gf.Graphic?.GraphicData?.GetFirstChild<C.ChartReference>();
        var rId = chartRef?.Id?.Value;
        if (string.IsNullOrEmpty(rId)) return null;
        if (!slidePart.TryGetPartById(rId, out var part) || part is not ChartPart chartPart) return null;

        var chart = chartPart.ChartSpace?.GetFirstChild<C.Chart>();
        var plotArea = chart?.PlotArea;
        if (plotArea is null) return null;

        var kind = SlideChartKind.Bar;
        if (plotArea.GetFirstChild<C.DoughnutChart>() is not null) kind = SlideChartKind.Donut;
        else if (plotArea.GetFirstChild<C.PieChart>() is not null) kind = SlideChartKind.Pie;
        else if (plotArea.GetFirstChild<C.LineChart>() is not null) kind = SlideChartKind.Line;
        else if (plotArea.GetFirstChild<C.BarChart>() is { } bc &&
                 bc.GetFirstChild<C.BarGrouping>()?.Val?.Value == C.BarGroupingValues.Stacked)
            kind = SlideChartKind.StackedBar;

        var title = chart?.Title?.InnerText?.Trim() ?? "Chart";
        string[] palette = ["#2DD4BF", "#4F8CFF", "#A78BFA", "#F59E0B", "#34D399", "#F87171"];

        var categories = new List<string>();
        var seriesList = new List<SlideChartSeries>();
        var pointColors = new Dictionary<int, string>();

        IEnumerable<OpenXmlElement> rawSeries = plotArea.ChildElements.SelectMany(c => c.ChildElements)
            .Where(e => e is C.BarChartSeries or C.LineChartSeries or C.PieChartSeries);

        var sIdx = 0;
        foreach (var ser in rawSeries)
        {
            var name = ser.GetFirstChild<C.SeriesText>()?.InnerText?.Trim();
            if (string.IsNullOrWhiteSpace(name)) name = $"Series {sIdx + 1}";

            var sColor = ser.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value
                ?? ser.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.Outline>()?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
            var hex = !string.IsNullOrWhiteSpace(sColor) && sColor.Length == 6 ? "#" + sColor.ToUpperInvariant() : palette[sIdx % palette.Length];

            if (categories.Count == 0)
            {
                var catPts = ser.GetFirstChild<C.CategoryAxisData>()?.Descendants<C.StringPoint>()
                    .OrderBy(p => p.Index?.Value ?? 0U)
                    .Select(p => p.NumericValue?.Text ?? string.Empty)
                    .ToList();
                if (catPts is { Count: > 0 }) categories.AddRange(catPts);
            }

            var vals = ser.GetFirstChild<C.Values>()?.Descendants<C.NumericPoint>()
                .OrderBy(p => p.Index?.Value ?? 0U)
                .Select(p => double.TryParse(p.NumericValue?.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0.0)
                .ToList() ?? [];

            foreach (var dp in ser.Elements<C.DataPoint>())
            {
                var idx = (int)(dp.Index?.Val?.Value ?? 0U);
                var dpRgb = dp.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
                if (!string.IsNullOrWhiteSpace(dpRgb) && dpRgb.Length == 6)
                    pointColors[idx] = "#" + dpRgb.ToUpperInvariant();
            }

            seriesList.Add(new SlideChartSeries(name, hex, vals));
            sIdx++;
        }

        var maxPts = Math.Max(categories.Count, seriesList.FirstOrDefault()?.Values.Count ?? 0);
        var items = new List<SlideChartItem>();
        for (var i = 0; i < maxPts; i++)
        {
            var lbl = i < categories.Count ? categories[i] : $"Item {i + 1}";
            var val = seriesList.Count > 0 && i < seriesList[0].Values.Count ? seriesList[0].Values[i] : 0;
            var col = pointColors.TryGetValue(i, out var pc) ? pc : palette[i % palette.Length];
            items.Add(new SlideChartItem(lbl, val, col));
        }

        var xfrm = gf.Transform;
        var x = (xfrm?.Offset?.X?.Value ?? 0L) / (double)sldW;
        var y = (xfrm?.Offset?.Y?.Value ?? 0L) / (double)sldH;
        var w = (xfrm?.Extents?.Cx?.Value ?? (long)(sldW * 0.7)) / (double)sldW;
        var h = (xfrm?.Extents?.Cy?.Value ?? (long)(sldH * 0.5)) / (double)sldH;
        var (metaOp, metaAnim) = ParseElementMeta(gf.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties?.Description?.Value);

        return new SlideElement
        {
            Kind = SlideElementKind.Chart,
            ChartKind = kind,
            X = Math.Clamp(x, 0, 0.95),
            Y = Math.Clamp(y, 0, 0.95),
            Width = Math.Clamp(w, 0.1, 1.0),
            Height = Math.Clamp(h, 0.08, 1.0),
            Text = title,
            FontSize = 13,
            Opacity = metaOp,
            AnimationOrder = metaAnim,
            TextColorHex = "#F8FAFC",
            FillColorHex = "#1E293B",
            StrokeColorHex = "#334155",
            ChartData = items,
            ChartSeries = seriesList.Count > 1 ? seriesList : []
        };
    }

    private static P.Picture BuildPicture(SlidePart slidePart, SlideElement el, uint id)
    {
        var bytes = el.ImageBytes!;
        var partType = bytes is [0xFF, 0xD8, ..] ? ImagePartType.Jpeg
            : bytes is [0x47, 0x49, 0x46, ..] ? ImagePartType.Gif
            : bytes is [0x42, 0x4D, ..] ? ImagePartType.Bmp
            : ImagePartType.Png;
        var imgPart = slidePart.AddImagePart(partType);
        using (var ms = new MemoryStream(el.ImageBytes!))
            imgPart.FeedData(ms);
        var rId = slidePart.GetIdOfPart(imgPart);

        var x = (long)Math.Round(el.X * SlideWidthEmu);
        var y = (long)Math.Round(el.Y * SlideHeightEmu);
        var cx = Math.Max(12700L, (long)Math.Round(el.Width * SlideWidthEmu));
        var cy = Math.Max(12700L, (long)Math.Round(el.Height * SlideHeightEmu));

        var picXfrm = new A.Transform2D(new A.Offset { X = x, Y = y }, new A.Extents { Cx = cx, Cy = cy });
        if (Math.Abs(el.RotationDegrees) > 0.01)
            picXfrm.Rotation = (int)Math.Round(el.RotationDegrees * 60000.0);

        return new P.Picture(
            new P.NonVisualPictureProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = $"Image_{id}", Description = BuildElementMeta(el) },
                new P.NonVisualPictureDrawingProperties(new A.PictureLocks { NoChangeAspect = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.BlipFill(new A.Blip { Embed = rId }, new A.Stretch(new A.FillRectangle())),
            new P.ShapeProperties(
                picXfrm,
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }));
    }

    private static SlideElement? ReadShape(P.Shape sp, SlidePart slidePart, long sldW, long sldH, Dictionary<string, string> schemeColors)
    {
        var xfrm = sp.ShapeProperties?.Transform2D;
        var phType = sp.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value;

        double normX, normY, normW, normH;
        if (xfrm?.Offset is not null && xfrm.Extents is not null)
        {
            normX = (xfrm.Offset.X?.Value ?? 0) / (double)sldW;
            normY = (xfrm.Offset.Y?.Value ?? 0) / (double)sldH;
            normW = (xfrm.Extents.Cx?.Value ?? sldW / 4) / (double)sldW;
            normH = (xfrm.Extents.Cy?.Value ?? sldH / 6) / (double)sldH;
        }
        else if (phType is not null && sp.TextBody is not null)
        {
            // Real PowerPoint/Google Slides decks inherit placeholder bounds from SlideLayout.
            if (phType == P.PlaceholderValues.CenteredTitle)
                (normX, normY, normW, normH) = (0.08, 0.28, 0.84, 0.22);
            else if (phType == P.PlaceholderValues.Title)
                (normX, normY, normW, normH) = (0.06, 0.06, 0.88, 0.14);
            else if (phType == P.PlaceholderValues.SubTitle)
                (normX, normY, normW, normH) = (0.10, 0.54, 0.80, 0.16);
            else
                (normX, normY, normW, normH) = (0.06, 0.24, 0.88, 0.64);
        }
        else
        {
            return null;
        }

        var isTextBox = sp.NonVisualShapeProperties?.NonVisualShapeDrawingProperties?.TextBox?.Value == true;
        var preset = sp.ShapeProperties?.GetFirstChild<A.PresetGeometry>()?.Preset?.Value;
        var fillHex = ResolveSolidFillHex(sp.ShapeProperties?.GetFirstChild<A.SolidFill>(), schemeColors);
        var strokeHex = ResolveSolidFillHex(sp.ShapeProperties?.GetFirstChild<A.Outline>()?.GetFirstChild<A.SolidFill>(), schemeColors);
        var (metaOp, metaAnim) = ParseElementMeta(sp.NonVisualShapeProperties?.NonVisualDrawingProperties?.Description?.Value);

        var kind = preset == A.ShapeTypeValues.Ellipse ? SlideElementKind.Ellipse
            : preset == A.ShapeTypeValues.Line ? SlideElementKind.Line
            : preset == A.ShapeTypeValues.RightArrow ? SlideElementKind.Arrow
            : preset == A.ShapeTypeValues.Triangle ? SlideElementKind.Triangle
            : preset == A.ShapeTypeValues.WedgeRoundRectangleCallout ? SlideElementKind.Callout
            : (!isTextBox && (!string.IsNullOrWhiteSpace(fillHex) || !string.IsNullOrWhiteSpace(strokeHex))) ? SlideElementKind.Rectangle
            : SlideElementKind.Text;

        var sb = new StringBuilder();
        double fontSize = 20;
        var bold = false;
        var italic = false;
        var underline = false;
        var fontFamily = "Segoe UI";
        var textHex = "#0F172A";
        var align = SlideAlignment.Left;
        var rotation = xfrm?.Rotation?.Value is { } rot ? rot / 60000.0 : 0.0;

        var parsedRichRuns = new List<SlideTextRun>();
        var hasRichVariance = false;
        var paras = sp.TextBody?.Elements<A.Paragraph>().ToList();
        if (paras is { Count: > 0 })
        {
            var firstAlign = paras[0].ParagraphProperties?.Alignment?.Value;
            if (firstAlign == A.TextAlignmentTypeValues.Center) align = SlideAlignment.Center;
            else if (firstAlign == A.TextAlignmentTypeValues.Right) align = SlideAlignment.Right;

            var firstRpr = paras.SelectMany(p => p.Elements<A.Run>()).FirstOrDefault()?.RunProperties;
            if (firstRpr is not null)
            {
                if (firstRpr.FontSize?.Value is { } sz && sz > 0) fontSize = sz / 100.0;
                bold = firstRpr.Bold?.Value == true;
                italic = firstRpr.Italic?.Value == true;
                underline = firstRpr.Underline?.Value is { } u && u != A.TextUnderlineValues.None;
                if (firstRpr.GetFirstChild<A.LatinFont>()?.Typeface?.Value is { } tf && !string.IsNullOrWhiteSpace(tf))
                    fontFamily = tf;
                var tc = ResolveSolidFillHex(firstRpr.GetFirstChild<A.SolidFill>(), schemeColors);
                if (!string.IsNullOrWhiteSpace(tc)) textHex = tc;
            }

            var hyperlinkMap = slidePart.HyperlinkRelationships.ToDictionary(h => h.Id, h => h.Uri.ToString(), StringComparer.Ordinal);
            for (var i = 0; i < paras.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('\n');
                    parsedRichRuns.Add(new SlideTextRun("\n", bold, italic, underline, textHex));
                }
                var hasBullet = paras[i].ParagraphProperties?.GetFirstChild<A.CharacterBullet>() is not null
                    || paras[i].ParagraphProperties?.GetFirstChild<A.AutoNumberedBullet>() is not null;
                var bulletPrefix = hasBullet ? "• " : string.Empty;
                var paraRuns = paras[i].Elements<A.Run>().ToList();
                if (paraRuns.Count == 0)
                {
                    var plain = bulletPrefix + string.Concat(paras[i].Descendants<A.Text>().Select(t => t.Text));
                    sb.Append(plain);
                    if (plain.Length > 0) parsedRichRuns.Add(new SlideTextRun(plain, bold, italic, underline, textHex));
                }
                else
                {
                    for (var rIdx = 0; rIdx < paraRuns.Count; rIdx++)
                    {
                        var r = paraRuns[rIdx];
                        var rText = (rIdx == 0 ? bulletPrefix : string.Empty) + (r.Text?.Text ?? string.Empty);
                        var rPr = r.RunProperties;
                        var rBold = rPr?.Bold?.Value ?? bold;
                        var rItalic = rPr?.Italic?.Value ?? italic;
                        var rUnder = rPr?.Underline?.Value is { } ru ? ru != A.TextUnderlineValues.None : underline;
                        var rCol = ResolveSolidFillHex(rPr?.GetFirstChild<A.SolidFill>(), schemeColors) ?? textHex;
                        var hId = rPr?.GetFirstChild<A.HyperlinkOnClick>()?.Id?.Value;
                        var hUrl = !string.IsNullOrEmpty(hId) && hyperlinkMap.TryGetValue(hId, out var uStr) ? uStr : null;

                        if (rBold != bold || rItalic != italic || rUnder != underline ||
                            !string.Equals(rCol, textHex, StringComparison.OrdinalIgnoreCase) || hUrl is not null)
                        {
                            hasRichVariance = true;
                        }

                        sb.Append(rText);
                        parsedRichRuns.Add(new SlideTextRun(rText, rBold, rItalic, rUnder, rCol, hUrl));
                    }
                }
            }
        }

        return new SlideElement
        {
            Kind = kind,
            X = normX,
            Y = normY,
            Width = normW,
            Height = normH,
            Text = sb.ToString(),
            FontFamily = fontFamily,
            FontSize = fontSize,
            Bold = bold,
            Italic = italic,
            Underline = underline,
            Opacity = metaOp,
            AnimationOrder = metaAnim,
            RotationDegrees = rotation,
            TextColorHex = textHex,
            FillColorHex = fillHex,
            StrokeColorHex = strokeHex,
            CornerRadius = preset == A.ShapeTypeValues.RoundRectangle ? 10 : 0,
            Alignment = align,
            RichRuns = hasRichVariance ? parsedRichRuns : []
        };
    }

    private static SlideElement? ReadPicture(P.Picture pic, SlidePart slidePart, long sldW, long sldH)
    {
        var xfrm = pic.ShapeProperties?.Transform2D;
        var rId = pic.BlipFill?.Blip?.Embed?.Value;
        if (xfrm?.Offset is null || xfrm.Extents is null || rId is null) return null;
        if (!slidePart.TryGetPartById(rId, out var part) || part is not ImagePart imgPart) return null;
        using var s = imgPart.GetStream();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var (metaOp, metaAnim) = ParseElementMeta(pic.NonVisualPictureProperties?.NonVisualDrawingProperties?.Description?.Value);
        var rotation = xfrm.Rotation?.Value is { } rot ? rot / 60000.0 : 0.0;
        return new SlideElement
        {
            Kind = SlideElementKind.Image,
            X = (xfrm.Offset.X?.Value ?? 0) / (double)sldW,
            Y = (xfrm.Offset.Y?.Value ?? 0) / (double)sldH,
            Width = (xfrm.Extents.Cx?.Value ?? sldW / 3) / (double)sldW,
            Height = (xfrm.Extents.Cy?.Value ?? sldH / 3) / (double)sldH,
            RotationDegrees = rotation,
            Opacity = metaOp,
            AnimationOrder = metaAnim,
            ImageBytes = ms.ToArray()
        };
    }

    private static Dictionary<string, string> BuildThemeColorMap(PresentationPart presPart)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["dk1"] = "#000000",
            ["lt1"] = "#FFFFFF",
            ["dk2"] = "#1E293B",
            ["lt2"] = "#F1F5F9",
            ["accent1"] = "#2DD4BF",
            ["accent2"] = "#4F8CFF",
            ["accent3"] = "#A78BFA",
            ["accent4"] = "#F59E0B",
            ["accent5"] = "#34D399",
            ["accent6"] = "#F87171",
            ["hlink"] = "#38BDF8",
            ["folHlink"] = "#818CF8"
        };

        var masterPart = presPart.SlideMasterParts.FirstOrDefault();
        var cs = masterPart?.ThemePart?.Theme?.ThemeElements?.ColorScheme
            ?? presPart.ThemePart?.Theme?.ThemeElements?.ColorScheme;
        if (cs is not null)
        {
            TryReadThemeSlot(map, "dk1", cs.Dark1Color);
            TryReadThemeSlot(map, "lt1", cs.Light1Color);
            TryReadThemeSlot(map, "dk2", cs.Dark2Color);
            TryReadThemeSlot(map, "lt2", cs.Light2Color);
            TryReadThemeSlot(map, "accent1", cs.Accent1Color);
            TryReadThemeSlot(map, "accent2", cs.Accent2Color);
            TryReadThemeSlot(map, "accent3", cs.Accent3Color);
            TryReadThemeSlot(map, "accent4", cs.Accent4Color);
            TryReadThemeSlot(map, "accent5", cs.Accent5Color);
            TryReadThemeSlot(map, "accent6", cs.Accent6Color);
            TryReadThemeSlot(map, "hlink", cs.Hyperlink);
            TryReadThemeSlot(map, "folHlink", cs.FollowedHyperlinkColor);
        }

        // Standard ColorMap aliases (bg1/tx1/bg2/tx2)
        var cm = masterPart?.SlideMaster?.ColorMap;
        map["bg1"] = MapColorIndex(cm?.Background1?.Value, map, "lt1");
        map["tx1"] = MapColorIndex(cm?.Text1?.Value, map, "dk1");
        map["bg2"] = MapColorIndex(cm?.Background2?.Value, map, "lt2");
        map["tx2"] = MapColorIndex(cm?.Text2?.Value, map, "dk2");
        return map;
    }

    private static void TryReadThemeSlot(Dictionary<string, string> map, string key, A.Color2Type? slot)
    {
        if (slot is null) return;
        var val = slot.RgbColorModelHex?.Val?.Value ?? slot.SystemColor?.LastColor?.Value;
        if (!string.IsNullOrWhiteSpace(val) && val.Length == 6)
            map[key] = "#" + val.ToUpperInvariant();
    }

    private static string MapColorIndex(A.ColorSchemeIndexValues? idx, Dictionary<string, string> map, string fallbackKey)
    {
        if (idx is not { } v) return map[fallbackKey];
        var key = v == A.ColorSchemeIndexValues.Dark1 ? "dk1"
            : v == A.ColorSchemeIndexValues.Light1 ? "lt1"
            : v == A.ColorSchemeIndexValues.Dark2 ? "dk2"
            : v == A.ColorSchemeIndexValues.Light2 ? "lt2"
            : v == A.ColorSchemeIndexValues.Accent1 ? "accent1"
            : v == A.ColorSchemeIndexValues.Accent2 ? "accent2"
            : v == A.ColorSchemeIndexValues.Accent3 ? "accent3"
            : v == A.ColorSchemeIndexValues.Accent4 ? "accent4"
            : v == A.ColorSchemeIndexValues.Accent5 ? "accent5"
            : v == A.ColorSchemeIndexValues.Accent6 ? "accent6"
            : fallbackKey;
        return map.TryGetValue(key, out var hex) ? hex : map[fallbackKey];
    }

    private static string? ResolveSolidFillHex(A.SolidFill? fill, Dictionary<string, string> schemeColors)
    {
        if (fill is null) return null;
        var rgb = fill.RgbColorModelHex?.Val?.Value;
        if (!string.IsNullOrWhiteSpace(rgb) && rgb.Length == 6)
            return "#" + rgb.ToUpperInvariant();
        var sys = fill.SystemColor?.LastColor?.Value;
        if (!string.IsNullOrWhiteSpace(sys) && sys.Length == 6)
            return "#" + sys.ToUpperInvariant();
        if (fill.SchemeColor?.Val is { } schVal)
        {
            var raw = schVal.InnerText;
            if (!string.IsNullOrWhiteSpace(raw) && schemeColors.TryGetValue(raw, out var mapped))
                return mapped;
            if (schVal.HasValue)
            {
                var v = schVal.Value;
                var key = v == A.SchemeColorValues.Dark1 ? "dk1"
                    : v == A.SchemeColorValues.Light1 ? "lt1"
                    : v == A.SchemeColorValues.Dark2 ? "dk2"
                    : v == A.SchemeColorValues.Light2 ? "lt2"
                    : v == A.SchemeColorValues.Background1 ? "bg1"
                    : v == A.SchemeColorValues.Text1 ? "tx1"
                    : v == A.SchemeColorValues.Background2 ? "bg2"
                    : v == A.SchemeColorValues.Text2 ? "tx2"
                    : v == A.SchemeColorValues.Accent1 ? "accent1"
                    : v == A.SchemeColorValues.Accent2 ? "accent2"
                    : v == A.SchemeColorValues.Accent3 ? "accent3"
                    : v == A.SchemeColorValues.Accent4 ? "accent4"
                    : v == A.SchemeColorValues.Accent5 ? "accent5"
                    : v == A.SchemeColorValues.Accent6 ? "accent6"
                    : v == A.SchemeColorValues.Hyperlink ? "hlink"
                    : v == A.SchemeColorValues.FollowedHyperlink ? "folHlink"
                    : null;
                if (key is not null && schemeColors.TryGetValue(key, out var mapped2))
                    return mapped2;
            }
        }
        return null;
    }

    private static string? BuildElementMeta(SlideElement el)
    {
        if (Math.Abs(el.Opacity - 1.0) < 0.001 && el.AnimationOrder == 0)
            return null;
        return string.Create(CultureInfo.InvariantCulture, $"FolioMeta|op={el.Opacity:0.###};anim={el.AnimationOrder}");
    }

    private static (double Opacity, int AnimationOrder) ParseElementMeta(string? description)
    {
        double op = 1.0;
        int anim = 0;
        if (string.IsNullOrWhiteSpace(description)) return (op, anim);
        var idx = description.IndexOf("FolioMeta|", StringComparison.Ordinal);
        if (idx < 0) return (op, anim);
        var payload = description[(idx + "FolioMeta|".Length)..];
        foreach (var part in payload.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("op=", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(part[3..], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedOp))
                op = Math.Clamp(parsedOp, 0.05, 1.0);
            else if (part.StartsWith("anim=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(part[5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedAnim))
                anim = Math.Clamp(parsedAnim, 0, 50);
        }
        return (op, anim);
    }

    private sealed record SlideMetaDto(double RehearsedSeconds, List<SlideComment> Comments);

    private static string? BuildSlideMeta(SlidePage page)
    {
        if (page.RehearsedSeconds <= 0.01 && page.Comments.Count == 0)
            return null;
        return "FolioSlideMeta:" + JsonSerializer.Serialize(new SlideMetaDto(page.RehearsedSeconds, page.Comments));
    }

    private static void ApplySlideMeta(string? description, SlidePage page)
    {
        if (string.IsNullOrWhiteSpace(description) || !description.StartsWith("FolioSlideMeta:", StringComparison.Ordinal))
            return;
        try
        {
            var dto = JsonSerializer.Deserialize<SlideMetaDto>(description["FolioSlideMeta:".Length..]);
            if (dto is null) return;
            page.RehearsedSeconds = Math.Max(0, dto.RehearsedSeconds);
            if (dto.Comments is { Count: > 0 })
            {
                page.Comments.Clear();
                page.Comments.AddRange(dto.Comments);
            }
        }
        catch { /* ignore malformed metadata */ }
    }

    private static A.Theme BuildMinimalTheme() => new(
        new A.ThemeElements(
            new A.ColorScheme(
                new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
                new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
                new A.Dark2Color(new A.RgbColorModelHex { Val = "1E293B" }),
                new A.Light2Color(new A.RgbColorModelHex { Val = "F1F5F9" }),
                new A.Accent1Color(new A.RgbColorModelHex { Val = "2DD4BF" }),
                new A.Accent2Color(new A.RgbColorModelHex { Val = "4F8CFF" }),
                new A.Accent3Color(new A.RgbColorModelHex { Val = "A78BFA" }),
                new A.Accent4Color(new A.RgbColorModelHex { Val = "F59E0B" }),
                new A.Accent5Color(new A.RgbColorModelHex { Val = "34D399" }),
                new A.Accent6Color(new A.RgbColorModelHex { Val = "F87171" }),
                new A.Hyperlink(new A.RgbColorModelHex { Val = "38BDF8" }),
                new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "818CF8" }))
            { Name = "Folio" },
            new A.FontScheme(
                new A.MajorFont(new A.LatinFont { Typeface = "Segoe UI" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }),
                new A.MinorFont(new A.LatinFont { Typeface = "Segoe UI" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }))
            { Name = "Folio" },
            new A.FormatScheme(
                new A.FillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })),
                new A.LineStyleList(new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })) { Width = 12700 }),
                new A.EffectStyleList(new A.EffectStyle(new A.EffectList())),
                new A.BackgroundFillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })))
            { Name = "Folio" }))
    { Name = "Folio Theme" };

    private static string Hex6(string? hex)
    {
        var clean = (hex ?? "0F172A").Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        return clean.Length == 6 ? clean.ToUpperInvariant() : "0F172A";
    }
}
