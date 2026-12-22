using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using Folio.Writer.Core.Models;

namespace Folio.Writer.Core.IO;

/// <summary>
/// Reads and writes standard OpenXML (.docx) Word documents via DocumentFormat.OpenXml (MIT).
/// Preserves block styles, typography, colors, alignment, lists, dividers, and tables.
/// </summary>
public static class DocxSerializer
{
    public static WriterDocumentModel Load(string filePath)
    {
        var model = new WriterDocumentModel
        {
            Title = Path.GetFileNameWithoutExtension(filePath)
        };

        using var doc = WordprocessingDocument.Open(filePath, isEditable: false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null)
        {
            model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph));
            return model;
        }

        if (!string.IsNullOrWhiteSpace(doc.PackageProperties.Title))
            model.Title = doc.PackageProperties.Title;

        var headerText = doc.MainDocumentPart?.HeaderParts
            .Select(hp => string.Join(" ", hp.Header?.Descendants<Paragraph>().Select(ExtractParagraphText) ?? []))
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (!string.IsNullOrWhiteSpace(headerText))
            model.HeaderText = headerText.Trim();

        var footerText = doc.MainDocumentPart?.FooterParts
            .Select(fp => string.Join(" ", fp.Footer?.Descendants<Paragraph>().Select(ExtractParagraphText) ?? []))
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (!string.IsNullOrWhiteSpace(footerText))
            model.FooterText = footerText.Trim();

        foreach (var child in body.ChildElements)
        {
            switch (child)
            {
                case Paragraph p:
                    var blip = p.Descendants<A.Blip>().FirstOrDefault();
                    if (blip?.Embed?.Value is { } relId &&
                        doc.MainDocumentPart?.TryGetPartById(relId, out var part) == true &&
                        part is ImagePart imgPart)
                    {
                        using var s = imgPart.GetStream();
                        using var ms = new MemoryStream();
                        s.CopyTo(ms);
                        var imgBlock = WriterBlock.Create(WriterBlockKind.Image, ExtractParagraphText(p));
                        imgBlock.ImageBytes = ms.ToArray();
                        model.Blocks.Add(imgBlock);
                    }
                    else
                    {
                        model.Blocks.Add(ReadParagraph(p));
                    }
                    break;
                case Table t:
                    model.Blocks.Add(ReadTable(t));
                    break;
            }
        }

        if (model.Blocks.Count == 0)
            model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph));

        return model;
    }

    public static void Save(WriterDocumentModel model, string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using (var doc = WordprocessingDocument.Create(tempPath, WordprocessingDocumentType.Document))
            {
                doc.PackageProperties.Title = model.Title;
                doc.PackageProperties.Creator = "Folio Writer";

                var mainPart = doc.AddMainDocumentPart();
                AddMinimalStyles(mainPart);
                AddMinimalNumbering(mainPart);

                var body = new Body();
                uint nextDocPrId = 1;
                foreach (var block in model.Blocks)
                {
                    if (block.Kind == WriterBlockKind.Table)
                        body.AppendChild(BuildTable(block));
                    else if (block.Kind == WriterBlockKind.Image && block.ImageBytes is { Length: > 0 })
                        body.AppendChild(BuildImageParagraph(mainPart, block, nextDocPrId++));
                    else
                        body.AppendChild(BuildParagraph(block, model.LineSpacing));
                }

                // A4 page dimensions in twips (1 pt = 20 twips; 595 x 842 pt)
                var sectPr = new SectionProperties(
                    new PageSize { Width = 11906U, Height = 16838U },
                    new PageMargin { Top = 1134, Bottom = 1134, Left = 1134U, Right = 1134U });

                if (!string.IsNullOrWhiteSpace(model.HeaderText))
                {
                    var headerPart = mainPart.AddNewPart<HeaderPart>();
                    headerPart.Header = new Header(
                        new Paragraph(
                            new ParagraphProperties(new Justification { Val = JustificationValues.Right }),
                            new Run(
                                new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                                new Text(model.HeaderText) { Space = SpaceProcessingModeValues.Preserve })));
                    headerPart.Header.Save();
                    sectPr.PrependChild(new HeaderReference { Type = HeaderFooterValues.Default, Id = mainPart.GetIdOfPart(headerPart) });
                }

                if (!string.IsNullOrWhiteSpace(model.FooterText))
                {
                    var footerPart = mainPart.AddNewPart<FooterPart>();
                    footerPart.Footer = new Footer(
                        new Paragraph(
                            new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
                            new Run(
                                new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                                new Text(model.FooterText) { Space = SpaceProcessingModeValues.Preserve })));
                    footerPart.Footer.Save();
                    sectPr.PrependChild(new FooterReference { Type = HeaderFooterValues.Default, Id = mainPart.GetIdOfPart(footerPart) });
                }

                body.AppendChild(sectPr);

                mainPart.Document = new Document(body);
                mainPart.Document.Save();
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

    private static WriterBlock ReadParagraph(Paragraph p)
    {
        var pPr = p.ParagraphProperties;
        var styleId = pPr?.ParagraphStyleId?.Val?.Value;
        var numId = pPr?.NumberingProperties?.NumberingId?.Val?.Value;
        var hasBottomBorder = pPr?.ParagraphBorders?.BottomBorder?.Val?.Value is BorderValues border &&
                              border != BorderValues.None && border != BorderValues.Nil;

        var text = ExtractParagraphText(p);

        WriterBlockKind kind;
        if (hasBottomBorder && string.IsNullOrWhiteSpace(text))
        {
            kind = WriterBlockKind.Divider;
        }
        else if (numId == 1 || string.Equals(styleId, "ListBullet", StringComparison.OrdinalIgnoreCase))
        {
            kind = WriterBlockKind.BulletItem;
        }
        else if (numId == 2 || string.Equals(styleId, "ListNumber", StringComparison.OrdinalIgnoreCase))
        {
            kind = WriterBlockKind.NumberedItem;
        }
        else
        {
            kind = styleId switch
            {
                "Title" => WriterBlockKind.Title,
                "Subtitle" => WriterBlockKind.Subtitle,
                "Heading1" or "1" => WriterBlockKind.Heading1,
                "Heading2" or "2" => WriterBlockKind.Heading2,
                "Heading3" or "3" => WriterBlockKind.Heading3,
                "Quote" or "IntenseQuote" => WriterBlockKind.Quote,
                _ => WriterBlockKind.Paragraph
            };
        }

        var block = WriterBlock.Create(kind, text);

        var jc = pPr?.Justification?.Val?.Value;
        if (jc == JustificationValues.Center) block.Alignment = WriterAlignment.Center;
        else if (jc == JustificationValues.Right) block.Alignment = WriterAlignment.Right;

        var rPr = p.Elements<Run>().FirstOrDefault(r => !string.IsNullOrEmpty(r.InnerText))?.RunProperties
                  ?? p.Elements<Run>().FirstOrDefault()?.RunProperties;
        if (rPr is not null)
        {
            var font = rPr.RunFonts?.Ascii?.Value ?? rPr.RunFonts?.HighAnsi?.Value;
            if (!string.IsNullOrWhiteSpace(font)) block.FontFamily = font;

            var sz = rPr.FontSize?.Val?.Value;
            if (double.TryParse(sz, NumberStyles.Any, CultureInfo.InvariantCulture, out var halfPts) && halfPts > 0)
                block.FontSize = Math.Clamp(halfPts / 2.0, 7.0, 72.0);

            if (rPr.Bold is not null) block.Bold = rPr.Bold.Val is null || rPr.Bold.Val.Value;
            if (rPr.Italic is not null) block.Italic = rPr.Italic.Val is null || rPr.Italic.Val.Value;
            if (rPr.Underline is not null)
                block.Underline = rPr.Underline.Val is null || rPr.Underline.Val.Value != UnderlineValues.None;
            if (rPr.Strike is not null) block.Strikethrough = rPr.Strike.Val is null || rPr.Strike.Val.Value;

            var color = rPr.Color?.Val?.Value;
            if (!string.IsNullOrWhiteSpace(color) && !string.Equals(color, "auto", StringComparison.OrdinalIgnoreCase))
            {
                var clean = color.TrimStart('#');
                if (clean.Length == 6) block.TextColorHex = "#" + clean.ToUpperInvariant();
            }
        }

        return block;
    }

    private static string ExtractParagraphText(Paragraph p)
    {
        var sb = new StringBuilder();
        foreach (var run in p.Descendants<Run>())
        {
            foreach (var el in run.ChildElements)
            {
                switch (el)
                {
                    case Text t:
                        sb.Append(t.Text);
                        break;
                    case TabChar:
                        sb.Append('\t');
                        break;
                    case Break:
                        sb.Append('\n');
                        break;
                }
            }
        }
        return sb.ToString();
    }

    private static WriterBlock ReadTable(Table table)
    {
        var block = WriterBlock.Create(WriterBlockKind.Table);
        block.TableRows.Clear();

        foreach (var row in table.Elements<TableRow>())
        {
            var cells = new List<string>();
            foreach (var cell in row.Elements<TableCell>())
            {
                var cellText = string.Join("\n", cell.Elements<Paragraph>().Select(ExtractParagraphText));
                cells.Add(cellText);
            }
            if (cells.Count > 0)
                block.TableRows.Add(cells);
        }

        if (block.TableRows.Count == 0)
        {
            block.TableRows.Add(["Column 1", "Column 2"]);
            block.TableRows.Add(["", ""]);
        }

        return block;
    }

    private static Paragraph BuildParagraph(WriterBlock block, double lineSpacing)
    {
        var pPr = new ParagraphProperties();

        var styleId = block.Kind switch
        {
            WriterBlockKind.Title => "Title",
            WriterBlockKind.Subtitle => "Subtitle",
            WriterBlockKind.Heading1 => "Heading1",
            WriterBlockKind.Heading2 => "Heading2",
            WriterBlockKind.Heading3 => "Heading3",
            WriterBlockKind.Quote => "Quote",
            WriterBlockKind.BulletItem => "ListBullet",
            WriterBlockKind.NumberedItem => "ListNumber",
            _ => null
        };
        if (styleId is not null)
            pPr.AppendChild(new ParagraphStyleId { Val = styleId });

        if (block.Kind == WriterBlockKind.BulletItem)
        {
            pPr.AppendChild(new NumberingProperties(
                new NumberingLevelReference { Val = 0 },
                new NumberingId { Val = 1 }));
        }
        else if (block.Kind == WriterBlockKind.NumberedItem)
        {
            pPr.AppendChild(new NumberingProperties(
                new NumberingLevelReference { Val = 0 },
                new NumberingId { Val = 2 }));
        }
        else if (block.Kind == WriterBlockKind.Quote)
        {
            pPr.AppendChild(new Indentation { Left = "420" });
            pPr.AppendChild(new ParagraphBorders(
                new LeftBorder { Val = BorderValues.Single, Color = "6366F1", Size = 18U, Space = 10U }));
        }
        else if (block.Kind == WriterBlockKind.Divider)
        {
            pPr.AppendChild(new ParagraphBorders(
                new BottomBorder { Val = BorderValues.Single, Color = "CBD5E1", Size = 6U, Space = 4U }));
            pPr.AppendChild(new SpacingBetweenLines { Before = "120", After = "120" });
            return new Paragraph(pPr);
        }

        if (block.Alignment != WriterAlignment.Left)
        {
            pPr.AppendChild(new Justification
            {
                Val = block.Alignment == WriterAlignment.Center ? JustificationValues.Center : JustificationValues.Right
            });
        }

        var lineVal = Math.Max(200, (int)Math.Round(lineSpacing * 240.0)).ToString(CultureInfo.InvariantCulture);
        var (before, after) = block.Kind switch
        {
            WriterBlockKind.Title => ("0", "80"),
            WriterBlockKind.Subtitle => ("0", "180"),
            WriterBlockKind.Heading1 => ("240", "100"),
            WriterBlockKind.Heading2 => ("200", "80"),
            WriterBlockKind.Heading3 => ("140", "60"),
            WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem => ("0", "60"),
            _ => ("0", "140")
        };
        pPr.AppendChild(new SpacingBetweenLines { Before = before, After = after, Line = lineVal, LineRule = LineSpacingRuleValues.Auto });

        var rPr = new RunProperties(
            new RunFonts { Ascii = block.FontFamily, HighAnsi = block.FontFamily },
            new FontSize { Val = ((int)Math.Round(block.FontSize * 2.0)).ToString(CultureInfo.InvariantCulture) },
            new Color { Val = NormalizeHex6(block.TextColorHex) });

        rPr.AppendChild(new Bold { Val = block.Bold });
        rPr.AppendChild(new Italic { Val = block.Italic });
        if (block.Underline) rPr.AppendChild(new Underline { Val = UnderlineValues.Single });
        if (block.Strikethrough) rPr.AppendChild(new Strike());

        var run = new Run(rPr);
        var lines = (block.Text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) run.AppendChild(new Break());
            run.AppendChild(new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve });
        }

        return new Paragraph(pPr, run);
    }

    private static Table BuildTable(WriterBlock block)
    {
        var table = new Table();
        table.AppendChild(new TableProperties(
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Color = "CBD5E1", Size = 4U },
                new BottomBorder { Val = BorderValues.Single, Color = "CBD5E1", Size = 4U },
                new LeftBorder { Val = BorderValues.Single, Color = "CBD5E1", Size = 4U },
                new RightBorder { Val = BorderValues.Single, Color = "CBD5E1", Size = 4U },
                new InsideHorizontalBorder { Val = BorderValues.Single, Color = "E2E8F0", Size = 4U },
                new InsideVerticalBorder { Val = BorderValues.Single, Color = "E2E8F0", Size = 4U })));

        for (var r = 0; r < block.TableRows.Count; r++)
        {
            var isHeader = r == 0;
            var tr = new TableRow();
            foreach (var cellText in block.TableRows[r])
            {
                var tcPr = new TableCellProperties(
                    new TableCellMargin(
                        new TopMargin { Width = "80", Type = TableWidthUnitValues.Dxa },
                        new BottomMargin { Width = "80", Type = TableWidthUnitValues.Dxa },
                        new LeftMargin { Width = "120", Type = TableWidthUnitValues.Dxa },
                        new RightMargin { Width = "120", Type = TableWidthUnitValues.Dxa }));
                if (isHeader)
                    tcPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Fill = "F1F5F9" });

                var rPr = new RunProperties(
                    new RunFonts { Ascii = block.FontFamily, HighAnsi = block.FontFamily },
                    new FontSize { Val = ((int)Math.Round(block.FontSize * 2.0)).ToString(CultureInfo.InvariantCulture) },
                    new Color { Val = NormalizeHex6(block.TextColorHex) });
                if (isHeader) rPr.AppendChild(new Bold());

                var p = new Paragraph(
                    new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" }),
                    new Run(rPr, new Text(cellText ?? string.Empty) { Space = SpaceProcessingModeValues.Preserve }));

                tr.AppendChild(new TableCell(tcPr, p));
            }
            table.AppendChild(tr);
        }

        return table;
    }

    private static void AddMinimalStyles(MainDocumentPart mainPart)
    {
        var part = mainPart.AddNewPart<StyleDefinitionsPart>();
        part.Styles = new Styles(
            MakeStyle("Title", "Title"),
            MakeStyle("Subtitle", "Subtitle"),
            MakeStyle("Heading1", "heading 1"),
            MakeStyle("Heading2", "heading 2"),
            MakeStyle("Heading3", "heading 3"),
            MakeStyle("Quote", "Quote"),
            MakeStyle("ListBullet", "List Bullet"),
            MakeStyle("ListNumber", "List Number"));
        part.Styles.Save();
    }

    private static Style MakeStyle(string id, string name)
        => new(new StyleName { Val = name }) { Type = StyleValues.Paragraph, StyleId = id };

    private static void AddMinimalNumbering(MainDocumentPart mainPart)
    {
        var part = mainPart.AddNewPart<NumberingDefinitionsPart>();
        part.Numbering = new Numbering(
            new AbstractNum(
                new Level(
                    new StartNumberingValue { Val = 1 },
                    new NumberingFormat { Val = NumberFormatValues.Bullet },
                    new LevelText { Val = "•" },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = "540", Hanging = "260" }))
                { LevelIndex = 0 })
            { AbstractNumberId = 1 },
            new AbstractNum(
                new Level(
                    new StartNumberingValue { Val = 1 },
                    new NumberingFormat { Val = NumberFormatValues.Decimal },
                    new LevelText { Val = "%1." },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = "540", Hanging = "260" }))
                { LevelIndex = 0 })
            { AbstractNumberId = 2 },
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 },
            new NumberingInstance(new AbstractNumId { Val = 2 }) { NumberID = 2 });
        part.Numbering.Save();
    }

    private static Paragraph BuildImageParagraph(MainDocumentPart mainPart, WriterBlock block, uint id)
    {
        var partType = block.ImageBytes is { Length: >= 2 } && block.ImageBytes[0] == 0xFF && block.ImageBytes[1] == 0xD8
            ? ImagePartType.Jpeg
            : ImagePartType.Png;
        var imgPart = mainPart.AddImagePart(partType);
        using (var ms = new MemoryStream(block.ImageBytes!))
            imgPart.FeedData(ms);
        var relId = mainPart.GetIdOfPart(imgPart);

        const long cx = 5029200L; // ~5.5 in
        const long cy = 2828925L; // 16:9 default box
        var drawing = new Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent(),
                new DW.DocProperties { Id = id, Name = $"Image{id}" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = id, Name = $"Image{id}" },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });

        var pPr = new ParagraphProperties(
            new Justification { Val = JustificationValues.Center },
            new SpacingBetweenLines { Before = "120", After = "140" });
        return new Paragraph(pPr, new Run(drawing));
    }

    private static string NormalizeHex6(string? hex)
    {
        var clean = (hex ?? "111827").Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..]; // strip alpha
        return clean.Length == 6 ? clean.ToUpperInvariant() : "111827";
    }
}
