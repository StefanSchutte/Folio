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
/// Preserves block styles, inline rich runs, hyperlinks, superscript/subscript, track changes
/// (&lt;w:ins&gt;/&lt;w:del&gt;), anchored comments, footnotes, page breaks, multi-level lists,
/// page setup, headers/footers, aspect-preserving images with captions, and styled tables.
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
        var mainPart = doc.MainDocumentPart;
        var body = mainPart?.Document?.Body;
        if (body is null || mainPart is null)
        {
            model.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph));
            return model;
        }

        if (!string.IsNullOrWhiteSpace(doc.PackageProperties.Title))
            model.Title = doc.PackageProperties.Title;

        var headerText = mainPart.HeaderParts
            .Select(hp => string.Join(" ", hp.Header?.Descendants<Paragraph>().Select(ExtractParagraphText) ?? []))
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (!string.IsNullOrWhiteSpace(headerText))
            model.HeaderText = headerText.Trim();

        var hasPageField = mainPart.FooterParts
            .Any(fp => fp.Footer?.Descendants<SimpleField>().Any(sf => sf.Instruction?.Value?.Contains("PAGE", StringComparison.OrdinalIgnoreCase) == true) == true);
        var footerText = mainPart.FooterParts
            .Select(fp => string.Join(" ", fp.Footer?.Descendants<Paragraph>().Select(ExtractParagraphText) ?? []))
            .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (!string.IsNullOrWhiteSpace(footerText))
        {
            var cleanedFooter = footerText.Trim();
            if (hasPageField)
            {
                if (cleanedFooter.EndsWith("·  Page", StringComparison.OrdinalIgnoreCase))
                    cleanedFooter = cleanedFooter[..^7].Trim();
                else if (string.Equals(cleanedFooter, "Page", StringComparison.OrdinalIgnoreCase))
                    cleanedFooter = string.Empty;
            }
            if (!string.IsNullOrWhiteSpace(cleanedFooter))
                model.FooterText = cleanedFooter;
        }
        if (hasPageField)
            model.ShowPageNumbers = true;

        // Read PageSetup & section properties
        var sect = body.Elements<SectionProperties>().FirstOrDefault();
        if (sect is not null)
        {
            var pgSz = sect.GetFirstChild<PageSize>();
            var pgMar = sect.GetFirstChild<PageMargin>();
            var wTwips = pgSz?.Width?.Value ?? 11906U;
            var hTwips = pgSz?.Height?.Value ?? 16838U;
            var landscape = pgSz?.Orient?.Value == PageOrientationValues.Landscape || wTwips > hTwips;
            var minDim = Math.Min(wTwips, hTwips);
            var maxDim = Math.Max(wTwips, hTwips);
            var paper = maxDim >= 19000 ? WriterPaperSize.Legal
                      : Math.Abs((int)minDim - 12240) < 250 ? WriterPaperSize.Letter
                      : WriterPaperSize.A4;
            var leftMar = pgMar?.Left?.Value ?? 1134U;
            var marginPreset = leftMar <= 820 ? WriterMarginPreset.Narrow
                             : leftMar >= 1500 ? WriterMarginPreset.Wide
                             : WriterMarginPreset.Normal;
            var colsEl = sect.GetFirstChild<Columns>();
            var colCount = colsEl?.ColumnCount?.HasValue == true ? Math.Clamp((int)colsEl.ColumnCount.Value, 1, 2) : 1;
            double? customMargin = null;
            var marginPts = leftMar / 20.0;
            if (Math.Abs(marginPts - 36.0) > 4.0 && Math.Abs(marginPts - 56.0) > 4.0 && Math.Abs(marginPts - 84.0) > 4.0)
                customMargin = Math.Clamp(marginPts, 24.0, 144.0);
            model.PageSetup = new WriterPageSetup(paper, landscape, marginPreset, colCount, customMargin);

            model.DifferentFirstPageHeader = sect.GetFirstChild<TitlePage>() is not null;
            model.ShowPageBorder = sect.GetFirstChild<PageBorders>() is not null;
            model.ShowLineNumbers = sect.GetFirstChild<LineNumberType>() is not null;
        }

        // Read DocumentSettingsPart (TrackChanges, ReadOnlyProtection)
        if (mainPart.DocumentSettingsPart?.Settings is { } docSettings)
        {
            model.TrackChangesEnabled = docSettings.GetFirstChild<TrackRevisions>() is not null;
            var prot = docSettings.GetFirstChild<DocumentProtection>();
            if (prot?.Enforcement?.Value == true)
                model.IsReadOnlyProtected = true;
        }

        // Build lookup from NumberingId -> isBullet from NumberingDefinitionsPart so external .docx lists import faithfully
        var numberingBulletMap = BuildNumberingBulletMap(mainPart);

        // Map commentId / footnoteId / endnoteId -> blockId while reading body paragraphs
        var commentToBlock = new Dictionary<string, string>(StringComparer.Ordinal);
        var footnoteToBlock = new Dictionary<long, string>();
        var endnoteToBlock = new Dictionary<long, string>();
        var printableWidthPtsLoad = Math.Max(200.0, model.PageSetup.WidthPoints - model.PageSetup.MarginPoints * 2);

        foreach (var child in body.ChildElements)
        {
            switch (child)
            {
                case Paragraph p:
                {
                    var blip = p.Descendants<A.Blip>().FirstOrDefault();
                    if (blip?.Embed?.Value is { } relId &&
                        mainPart.TryGetPartById(relId, out var part) == true &&
                        part is ImagePart imgPart)
                    {
                        using var s = imgPart.GetStream();
                        using var ms = new MemoryStream();
                        s.CopyTo(ms);
                        var imgBlock = WriterBlock.Create(WriterBlockKind.Image, string.Empty);
                        imgBlock.ImageBytes = ms.ToArray();
                        imgBlock.ImageCaption = ExtractParagraphText(p).Trim();
                        var extent = p.Descendants<DW.Extent>().FirstOrDefault();
                        if (extent?.Cx?.HasValue == true && extent.Cx.Value > 0)
                        {
                            var imgPts = extent.Cx.Value / 12700.0;
                            imgBlock.ImageWidthPercent = Math.Clamp(Math.Round((imgPts / printableWidthPtsLoad) * 100.0), 20.0, 100.0);
                        }
                        var jc = p.ParagraphProperties?.Justification?.Val?.Value;
                        if (jc == JustificationValues.Left) imgBlock.Alignment = WriterAlignment.Left;
                        else if (jc == JustificationValues.Right) imgBlock.Alignment = WriterAlignment.Right;
                        else imgBlock.Alignment = WriterAlignment.Center;
                        model.Blocks.Add(imgBlock);
                        RecordAnchors(p, imgBlock.Id, commentToBlock, footnoteToBlock, endnoteToBlock);
                    }
                    else if (IsPageBreakParagraph(p))
                    {
                        var pb = WriterBlock.Create(WriterBlockKind.PageBreak);
                        model.Blocks.Add(pb);
                    }
                    else
                    {
                        var block = ReadParagraph(p, mainPart, numberingBulletMap, out var parsedLineSpacing);
                        if (parsedLineSpacing.HasValue)
                            model.LineSpacing = parsedLineSpacing.Value;
                        model.Blocks.Add(block);
                        RecordAnchors(p, block.Id, commentToBlock, footnoteToBlock, endnoteToBlock);
                    }
                    break;
                }
                case Table t:
                    model.Blocks.Add(ReadTable(t));
                    break;
            }
        }

        // Read WordprocessingCommentsPart with restored BlockId anchors
        var commentsPart = mainPart.WordprocessingCommentsPart;
        if (commentsPart?.Comments is { } docxComments)
        {
            foreach (var c in docxComments.Elements<Comment>())
            {
                var cText = string.Join(" ", c.Elements<Paragraph>().Select(ExtractParagraphText)).Trim();
                if (string.IsNullOrWhiteSpace(cText)) continue;
                var cid = c.Id?.Value ?? Guid.NewGuid().ToString("N");
                var author = c.Author?.Value ?? "Reviewer";
                var created = c.Date?.HasValue == true ? new DateTimeOffset(c.Date.Value, TimeSpan.Zero) : DateTimeOffset.UtcNow;
                var blockId = commentToBlock.TryGetValue(cid, out var mapped) ? mapped : string.Empty;
                model.Comments.Add(new WriterComment(cid, blockId, author, created, cText));
            }
        }

        // Read FootnotesPart
        var footnotesPart = mainPart.FootnotesPart;
        if (footnotesPart?.Footnotes is { } docxFootnotes)
        {
            var num = 1;
            foreach (var fn in docxFootnotes.Elements<Footnote>())
            {
                var fnId = fn.Id?.Value ?? 0;
                var fnType = fn.Type?.Value;
                if (fnId <= 0 || fnType == FootnoteEndnoteValues.Separator || fnType == FootnoteEndnoteValues.ContinuationSeparator)
                    continue;
                var fnText = string.Join(" ", fn.Elements<Paragraph>().Select(ExtractParagraphText)).Trim();
                if (string.IsNullOrWhiteSpace(fnText)) continue;
                var blockId = footnoteToBlock.TryGetValue(fnId, out var bId) ? bId : string.Empty;
                model.Footnotes.Add(new WriterFootnote(fnId.ToString(CultureInfo.InvariantCulture), num++, blockId, fnText));
            }
        }

        // Read EndnotesPart with restored BlockId anchors
        var endnotesPart = mainPart.EndnotesPart;
        if (endnotesPart?.Endnotes is { } docxEndnotes)
        {
            var eNum = 1;
            foreach (var en in docxEndnotes.Elements<Endnote>())
            {
                var enId = en.Id?.Value ?? 0;
                var enType = en.Type?.Value;
                if (enId <= 0 || enType == FootnoteEndnoteValues.Separator || enType == FootnoteEndnoteValues.ContinuationSeparator)
                    continue;
                var enText = string.Join(" ", en.Elements<Paragraph>().Select(ExtractParagraphText)).Trim();
                if (string.IsNullOrWhiteSpace(enText)) continue;
                var blockId = endnoteToBlock.TryGetValue(enId, out var bId) ? bId : string.Empty;
                model.Endnotes.Add(new WriterEndnote(enId.ToString(CultureInfo.InvariantCulture), eNum++, blockId, enText));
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

                // Assign sequential numeric IDs for OOXML comments & footnotes
                var commentIdByItem = new Dictionary<WriterComment, string>();
                var commentsByBlock = new Dictionary<string, List<(string OoxmlId, WriterComment Item)>>(StringComparer.Ordinal);
                for (var ci = 0; ci < model.Comments.Count; ci++)
                {
                    var cm = model.Comments[ci];
                    var cid = ci.ToString(CultureInfo.InvariantCulture);
                    commentIdByItem[cm] = cid;
                    if (!string.IsNullOrEmpty(cm.BlockId))
                    {
                        if (!commentsByBlock.TryGetValue(cm.BlockId, out var list))
                            commentsByBlock[cm.BlockId] = list = [];
                        list.Add((cid, cm));
                    }
                }

                var footnotesByBlock = new Dictionary<string, List<(long OoxmlId, WriterFootnote Item)>>(StringComparer.Ordinal);
                for (var fi = 0; fi < model.Footnotes.Count; fi++)
                {
                    var fn = model.Footnotes[fi];
                    var fid = (long)(fi + 1);
                    if (!string.IsNullOrEmpty(fn.BlockId))
                    {
                        if (!footnotesByBlock.TryGetValue(fn.BlockId, out var list))
                            footnotesByBlock[fn.BlockId] = list = [];
                        list.Add((fid, fn));
                    }
                }

                var endnotesByBlock = new Dictionary<string, List<(long OoxmlId, WriterEndnote Item)>>(StringComparer.Ordinal);
                for (var ei = 0; ei < model.Endnotes.Count; ei++)
                {
                    var en = model.Endnotes[ei];
                    var eid = (long)(ei + 1);
                    if (!string.IsNullOrEmpty(en.BlockId))
                    {
                        if (!endnotesByBlock.TryGetValue(en.BlockId, out var list))
                            endnotesByBlock[en.BlockId] = list = [];
                        list.Add((eid, en));
                    }
                }

                var body = new Body();
                uint nextDocPrId = 1;
                int nextRevId = 1;
                var printableWidthPts = Math.Max(200.0, model.PageSetup.WidthPoints - model.PageSetup.MarginPoints * 2);

                foreach (var block in model.Blocks)
                {
                    if (block.Kind == WriterBlockKind.PageBreak)
                    {
                        body.AppendChild(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                    }
                    else if (block.Kind == WriterBlockKind.Table)
                    {
                        body.AppendChild(BuildTable(block));
                    }
                    else if (block.Kind == WriterBlockKind.Image && block.ImageBytes is { Length: > 0 })
                    {
                        body.AppendChild(BuildImageParagraph(mainPart, block, nextDocPrId++, printableWidthPts));
                    }
                    else
                    {
                        commentsByBlock.TryGetValue(block.Id, out var blockComments);
                        footnotesByBlock.TryGetValue(block.Id, out var blockFootnotes);
                        endnotesByBlock.TryGetValue(block.Id, out var blockEndnotes);
                        body.AppendChild(BuildParagraph(mainPart, block, model.LineSpacing, blockComments, blockFootnotes, blockEndnotes, ref nextRevId));
                    }
                }

                // Page setup dimensions, margins, columns, borders, line numbers in twips (1 pt = 20 twips)
                var wTwips = (uint)Math.Round(model.PageSetup.WidthPoints * 20.0);
                var hTwips = (uint)Math.Round(model.PageSetup.HeightPoints * 20.0);
                var mTwips = (int)Math.Round(model.PageSetup.MarginPoints * 20.0);
                var pageSize = new PageSize { Width = wTwips, Height = hTwips };
                if (model.PageSetup.Landscape) pageSize.Orient = PageOrientationValues.Landscape;
                var sectPr = new SectionProperties(
                    pageSize,
                    new PageMargin { Top = mTwips, Bottom = mTwips, Left = (uint)mTwips, Right = (uint)mTwips });
                if (model.PageSetup.ColumnCount >= 2)
                    sectPr.AppendChild(new Columns { ColumnCount = (short)Math.Clamp(model.PageSetup.ColumnCount, 1, 2), Space = "720" });
                if (model.DifferentFirstPageHeader)
                    sectPr.AppendChild(new TitlePage());
                if (model.ShowPageBorder)
                {
                    sectPr.AppendChild(new PageBorders(
                        new TopBorder { Val = BorderValues.Single, Color = "94A3B8", Size = 8U, Space = 24U },
                        new BottomBorder { Val = BorderValues.Single, Color = "94A3B8", Size = 8U, Space = 24U },
                        new LeftBorder { Val = BorderValues.Single, Color = "94A3B8", Size = 8U, Space = 24U },
                        new RightBorder { Val = BorderValues.Single, Color = "94A3B8", Size = 8U, Space = 24U }));
                }
                if (model.ShowLineNumbers)
                    sectPr.AppendChild(new LineNumberType { CountBy = 1 });

                // Persist DocumentSettingsPart for TrackChanges & Review Protection
                if (model.TrackChangesEnabled || model.IsReadOnlyProtected)
                {
                    var settingsPart = mainPart.AddNewPart<DocumentSettingsPart>();
                    var settings = new Settings();
                    if (model.TrackChangesEnabled)
                        settings.AppendChild(new TrackRevisions());
                    if (model.IsReadOnlyProtected)
                        settings.AppendChild(new DocumentProtection { Edit = DocumentProtectionValues.TrackedChanges, Enforcement = true });
                    settingsPart.Settings = settings;
                    settingsPart.Settings.Save();
                }

                if (model.Comments.Count > 0)
                {
                    var commentsPart = mainPart.AddNewPart<WordprocessingCommentsPart>();
                    var commentsRoot = new Comments();
                    for (var ci = 0; ci < model.Comments.Count; ci++)
                    {
                        var cm = model.Comments[ci];
                        commentsRoot.AppendChild(new Comment(
                            new Paragraph(new Run(new Text(cm.Text) { Space = SpaceProcessingModeValues.Preserve })))
                        {
                            Id = commentIdByItem[cm],
                            Author = string.IsNullOrWhiteSpace(cm.Author) ? "Folio User" : cm.Author,
                            Date = cm.CreatedUtc.UtcDateTime
                        });
                    }
                    commentsPart.Comments = commentsRoot;
                    commentsPart.Comments.Save();
                }

                if (model.Footnotes.Count > 0)
                {
                    var fnPart = mainPart.AddNewPart<FootnotesPart>();
                    var fnRoot = new Footnotes(
                        new Footnote(new Paragraph(new Run(new SeparatorMark()))) { Type = FootnoteEndnoteValues.Separator, Id = -1 },
                        new Footnote(new Paragraph(new Run(new ContinuationSeparatorMark()))) { Type = FootnoteEndnoteValues.ContinuationSeparator, Id = 0 });
                    for (var fi = 0; fi < model.Footnotes.Count; fi++)
                    {
                        var fn = model.Footnotes[fi];
                        fnRoot.AppendChild(new Footnote(
                            new Paragraph(
                                new Run(new RunProperties(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript }), new FootnoteReferenceMark()),
                                new Run(new Text(" " + fn.Text) { Space = SpaceProcessingModeValues.Preserve })))
                        {
                            Id = fi + 1
                        });
                    }
                    fnPart.Footnotes = fnRoot;
                    fnPart.Footnotes.Save();
                }

                if (model.Endnotes.Count > 0)
                {
                    var enPart = mainPart.AddNewPart<EndnotesPart>();
                    var enRoot = new Endnotes(
                        new Endnote(new Paragraph(new Run(new SeparatorMark()))) { Type = FootnoteEndnoteValues.Separator, Id = -1 },
                        new Endnote(new Paragraph(new Run(new ContinuationSeparatorMark()))) { Type = FootnoteEndnoteValues.ContinuationSeparator, Id = 0 });
                    for (var ei = 0; ei < model.Endnotes.Count; ei++)
                    {
                        var en = model.Endnotes[ei];
                        enRoot.AppendChild(new Endnote(
                            new Paragraph(
                                new Run(new RunProperties(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript }), new EndnoteReferenceMark()),
                                new Run(new Text(" " + en.Text) { Space = SpaceProcessingModeValues.Preserve })))
                        {
                            Id = ei + 1
                        });
                    }
                    enPart.Endnotes = enRoot;
                    enPart.Endnotes.Save();
                }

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

                if (!string.IsNullOrWhiteSpace(model.FooterText) || model.ShowPageNumbers)
                {
                    var footerPart = mainPart.AddNewPart<FooterPart>();
                    var fPara = new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }));
                    if (!string.IsNullOrWhiteSpace(model.FooterText))
                    {
                        fPara.AppendChild(new Run(
                            new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                            new Text(model.FooterText) { Space = SpaceProcessingModeValues.Preserve }));
                    }
                    if (model.ShowPageNumbers)
                    {
                        if (!string.IsNullOrWhiteSpace(model.FooterText))
                        {
                            fPara.AppendChild(new Run(
                                new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                                new Text("  ·  Page ") { Space = SpaceProcessingModeValues.Preserve }));
                        }
                        else
                        {
                            fPara.AppendChild(new Run(
                                new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                                new Text("Page ") { Space = SpaceProcessingModeValues.Preserve }));
                        }
                        fPara.AppendChild(new SimpleField { Instruction = " PAGE " });
                    }
                    footerPart.Footer = new Footer(fPara);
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

    private static void RecordAnchors(
        Paragraph p,
        string blockId,
        Dictionary<string, string> commentToBlock,
        Dictionary<long, string> footnoteToBlock,
        Dictionary<long, string> endnoteToBlock)
    {
        foreach (var crs in p.Descendants<CommentRangeStart>())
        {
            if (!string.IsNullOrEmpty(crs.Id?.Value))
                commentToBlock[crs.Id.Value] = blockId;
        }
        foreach (var cr in p.Descendants<CommentReference>())
        {
            if (!string.IsNullOrEmpty(cr.Id?.Value))
                commentToBlock.TryAdd(cr.Id.Value, blockId);
        }
        foreach (var fnRef in p.Descendants<FootnoteReference>())
        {
            if (fnRef.Id?.HasValue == true)
                footnoteToBlock[fnRef.Id.Value] = blockId;
        }
        foreach (var enRef in p.Descendants<EndnoteReference>())
        {
            if (enRef.Id?.HasValue == true)
                endnoteToBlock[enRef.Id.Value] = blockId;
        }
    }

    private static Dictionary<int, bool> BuildNumberingBulletMap(MainDocumentPart mainPart)
    {
        var result = new Dictionary<int, bool>();
        var numbering = mainPart.NumberingDefinitionsPart?.Numbering;
        if (numbering is null) return result;

        var abstractIsBullet = new Dictionary<int, bool>();
        foreach (var abs in numbering.Elements<AbstractNum>())
        {
            if (abs.AbstractNumberId?.HasValue != true) continue;
            var lvl0 = abs.Elements<Level>().FirstOrDefault(l => (l.LevelIndex?.Value ?? 0) == 0)
                       ?? abs.Elements<Level>().FirstOrDefault();
            var fmt = lvl0?.NumberingFormat?.Val?.Value;
            abstractIsBullet[abs.AbstractNumberId.Value] = fmt == NumberFormatValues.Bullet;
        }
        foreach (var inst in numbering.Elements<NumberingInstance>())
        {
            if (inst.NumberID?.HasValue != true) continue;
            var absId = inst.AbstractNumId?.Val?.Value;
            if (absId.HasValue && abstractIsBullet.TryGetValue(absId.Value, out var isBullet))
                result[inst.NumberID.Value] = isBullet;
        }
        return result;
    }

    private static bool IsPageBreakParagraph(Paragraph p)
    {
        var hasPageBreak = p.Descendants<Break>().Any(b => b.Type?.Value == BreakValues.Page);
        return hasPageBreak && string.IsNullOrWhiteSpace(ExtractParagraphText(p));
    }

    private static WriterBlock ReadParagraph(
        Paragraph p,
        MainDocumentPart mainPart,
        Dictionary<int, bool> numberingBulletMap,
        out double? parsedLineSpacing)
    {
        parsedLineSpacing = null;
        var pPr = p.ParagraphProperties;
        var styleId = pPr?.ParagraphStyleId?.Val?.Value;
        var numId = pPr?.NumberingProperties?.NumberingId?.Val?.Value;
        var numLevel = pPr?.NumberingProperties?.NumberingLevelReference?.Val?.Value ?? 0;
        var hasBottomBorder = pPr?.ParagraphBorders?.BottomBorder?.Val?.Value is BorderValues border &&
                              border != BorderValues.None && border != BorderValues.Nil;
        var shadingFill = pPr?.Shading?.Fill?.Value;
        var hasLeftBorder = pPr?.ParagraphBorders?.LeftBorder?.Val?.Value is BorderValues lb &&
                            lb != BorderValues.None && lb != BorderValues.Nil;

        var text = ExtractParagraphText(p);

        WriterBlockKind kind;
        string? detectedCalloutTone = null;
        if (hasBottomBorder && string.IsNullOrWhiteSpace(text))
        {
            kind = WriterBlockKind.Divider;
        }
        else if (numId.HasValue && numberingBulletMap.TryGetValue(numId.Value, out var isBullet))
        {
            kind = isBullet ? WriterBlockKind.BulletItem : WriterBlockKind.NumberedItem;
        }
        else if (numId == 1 || string.Equals(styleId, "ListBullet", StringComparison.OrdinalIgnoreCase))
        {
            kind = WriterBlockKind.BulletItem;
        }
        else if (numId == 2 || string.Equals(styleId, "ListNumber", StringComparison.OrdinalIgnoreCase))
        {
            kind = WriterBlockKind.NumberedItem;
        }
        else if (string.Equals(styleId, "Callout", StringComparison.OrdinalIgnoreCase) ||
                 (hasLeftBorder && !string.IsNullOrWhiteSpace(shadingFill) && !string.Equals(shadingFill, "auto", StringComparison.OrdinalIgnoreCase)))
        {
            kind = WriterBlockKind.Callout;
            detectedCalloutTone = shadingFill?.ToUpperInvariant() switch
            {
                "ECFDF5" => "Tip",
                "FEF3C7" => "Warning",
                "F1F5F9" => "Sidebar",
                _ => "Note"
            };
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
        if (detectedCalloutTone is not null)
            block.CalloutTone = detectedCalloutTone;
        if (pPr?.FrameProperties?.DropCap?.Value is DropCapLocationValues dc && dc != DropCapLocationValues.None)
            block.DropCap = true;

        // Read paragraph spacing & line spacing
        if (pPr?.SpacingBetweenLines is { } sbl)
        {
            if (int.TryParse(sbl.Before?.Value, out var befTw) && befTw >= 0)
                block.SpacingBeforePt = Math.Round(befTw / 20.0, 1);
            if (int.TryParse(sbl.After?.Value, out var aftTw) && aftTw >= 0)
                block.SpacingAfterPt = Math.Round(aftTw / 20.0, 1);
            if (int.TryParse(sbl.Line?.Value, out var lnTw) && lnTw >= 200)
                parsedLineSpacing = Math.Clamp(Math.Round(lnTw / 240.0, 2), 1.0, 2.5);
        }

        // Indentation
        if (kind is WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem)
        {
            block.IndentLevel = Math.Clamp(numLevel, 0, 3);
        }
        else if (kind != WriterBlockKind.Quote && int.TryParse(pPr?.Indentation?.Left?.Value, out var leftTwips) && leftTwips > 0)
        {
            block.IndentLevel = Math.Clamp((int)Math.Round(leftTwips / 540.0), 0, 3);
        }
        if (int.TryParse(pPr?.Indentation?.FirstLine?.Value, out var flTwips) && flTwips > 0)
            block.FirstLineIndentPt = Math.Round(flTwips / 20.0, 1);

        if (pPr?.Tabs is { } tabsElem)
        {
            foreach (var tab in tabsElem.Elements<TabStop>())
            {
                if (tab.Position?.HasValue == true && tab.Position.Value > 0)
                    block.TabStopsPt.Add(Math.Round(tab.Position.Value / 20.0, 1));
            }
            block.TabStopsPt.Sort();
        }

        var jc = pPr?.Justification?.Val?.Value;
        if (jc == JustificationValues.Center) block.Alignment = WriterAlignment.Center;
        else if (jc == JustificationValues.Right) block.Alignment = WriterAlignment.Right;
        else if (jc == JustificationValues.Both) block.Alignment = WriterAlignment.Justify;

        var runElements = p.Descendants<Run>().ToList();
        var rPr = runElements.FirstOrDefault(r => !string.IsNullOrEmpty(r.InnerText))?.RunProperties
                  ?? runElements.FirstOrDefault()?.RunProperties;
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

        // Parse rich runs including Hyperlinks, Superscript/Subscript, and Track Changes (<w:ins>/<w:del>)
        var parsedRuns = new List<WriterInlineRun>();
        foreach (var child in p.ChildElements)
        {
            switch (child)
            {
                case Run r:
                    AddInlineRun(parsedRuns, r, block, hyperlinkUrl: null, WriterRevisionKind.None, null, null);
                    break;
                case Hyperlink hl:
                {
                    string? url = null;
                    if (!string.IsNullOrEmpty(hl.Id?.Value))
                    {
                        var rel = mainPart.HyperlinkRelationships.FirstOrDefault(x => x.Id == hl.Id.Value);
                        url = rel?.Uri.ToString();
                    }
                    foreach (var hr in hl.Elements<Run>())
                        AddInlineRun(parsedRuns, hr, block, url, WriterRevisionKind.None, null, null);
                    break;
                }
                case InsertedRun ins:
                {
                    var author = ins.Author?.Value;
                    DateTimeOffset? dt = ins.Date?.HasValue == true ? new DateTimeOffset(ins.Date.Value, TimeSpan.Zero) : null;
                    foreach (var ir in ins.Elements<Run>())
                        AddInlineRun(parsedRuns, ir, block, null, WriterRevisionKind.Inserted, author, dt);
                    break;
                }
                case DeletedRun del:
                {
                    var author = del.Author?.Value;
                    DateTimeOffset? dt = del.Date?.HasValue == true ? new DateTimeOffset(del.Date.Value, TimeSpan.Zero) : null;
                    foreach (var dr in del.Elements<Run>())
                        AddInlineRun(parsedRuns, dr, block, null, WriterRevisionKind.Deleted, author, dt);
                    break;
                }
            }
        }

        var hasSpecial = parsedRuns.Any(r =>
            r.Bold != block.Bold || r.Italic != block.Italic || r.Underline != block.Underline ||
            r.Strikethrough != block.Strikethrough || !string.IsNullOrEmpty(r.HighlightHex) ||
            r.ScriptMode != WriterScriptMode.Normal || !string.IsNullOrEmpty(r.HyperlinkUrl) ||
            r.RevisionKind != WriterRevisionKind.None ||
            !string.Equals(r.TextColorHex, block.TextColorHex, StringComparison.OrdinalIgnoreCase));

        if (hasSpecial && parsedRuns.Count > 0)
        {
            block.Runs = WriterBlock.CoalesceRuns(parsedRuns);
            block.Text = string.Concat(block.Runs.Select(r => r.Text));
        }

        return block;
    }

    private static void AddInlineRun(
        List<WriterInlineRun> target,
        Run r,
        WriterBlock block,
        string? hyperlinkUrl,
        WriterRevisionKind revKind,
        string? revAuthor,
        DateTimeOffset? revUtc)
    {
        var rText = ExtractRunText(r);
        if (string.IsNullOrEmpty(rText)) return;
        var rp = r.RunProperties;
        var b = rp?.Bold is not null ? (rp.Bold.Val is null || rp.Bold.Val.Value) : block.Bold;
        var it = rp?.Italic is not null ? (rp.Italic.Val is null || rp.Italic.Val.Value) : block.Italic;
        var u = rp?.Underline is not null ? (rp.Underline.Val is null || rp.Underline.Val.Value != UnderlineValues.None) : block.Underline;
        var st = rp?.Strike is not null ? (rp.Strike.Val is null || rp.Strike.Val.Value) : block.Strikethrough;
        string? cHex = block.TextColorHex;
        var colVal = rp?.Color?.Val?.Value;
        if (!string.IsNullOrWhiteSpace(colVal) && !string.Equals(colVal, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var cl = colVal.TrimStart('#');
            if (cl.Length == 6) cHex = "#" + cl.ToUpperInvariant();
        }
        string? hlHex = rp?.Highlight?.Val?.Value is { } hlVal ? MapFromDocxHighlight(hlVal) : null;
        var script = rp?.VerticalTextAlignment?.Val?.Value is { } vAlign
            ? (vAlign == VerticalPositionValues.Superscript ? WriterScriptMode.Superscript
              : vAlign == VerticalPositionValues.Subscript ? WriterScriptMode.Subscript
              : WriterScriptMode.Normal)
            : WriterScriptMode.Normal;

        target.Add(new WriterInlineRun(rText, b, it, u, st, cHex, hlHex, script, hyperlinkUrl, revKind, revAuthor, revUtc));
    }

    private static string ExtractRunText(Run run)
    {
        var sb = new StringBuilder();
        foreach (var el in run.ChildElements)
        {
            switch (el)
            {
                case Text t: sb.Append(t.Text); break;
                case DeletedText dt: sb.Append(dt.Text); break;
                case TabChar: sb.Append('\t'); break;
                case Break b when b.Type?.Value != BreakValues.Page: sb.Append('\n'); break;
            }
        }
        return sb.ToString();
    }

    private static string? MapFromDocxHighlight(HighlightColorValues v)
    {
        if (v == HighlightColorValues.Yellow) return "#FEF08A";
        if (v == HighlightColorValues.Green) return "#BBF7D0";
        if (v == HighlightColorValues.Cyan) return "#BAE6FD";
        if (v == HighlightColorValues.Magenta) return "#FBCFE8";
        return null;
    }

    private static HighlightColorValues? MapToDocxHighlight(string? hex) => hex?.ToUpperInvariant() switch
    {
        "#FEF08A" or "#FDE047" or "#FACC15" => HighlightColorValues.Yellow,
        "#BBF7D0" or "#86EFAC" => HighlightColorValues.Green,
        "#BAE6FD" or "#93C5FD" => HighlightColorValues.Cyan,
        "#FBCFE8" or "#F9A8D4" => HighlightColorValues.Magenta,
        _ => null
    };

    private static string ExtractParagraphText(Paragraph p)
    {
        var sb = new StringBuilder();
        foreach (var run in p.Descendants<Run>())
        {
            foreach (var el in run.ChildElements)
            {
                switch (el)
                {
                    case Text t: sb.Append(t.Text); break;
                    case DeletedText dt: sb.Append(dt.Text); break;
                    case TabChar: sb.Append('\t'); break;
                    case Break b when b.Type?.Value != BreakValues.Page: sb.Append('\n'); break;
                }
            }
        }
        return sb.ToString();
    }

    private static WriterBlock ReadTable(Table table)
    {
        var block = WriterBlock.Create(WriterBlockKind.Table);
        block.TableRows.Clear();

        var rowsList = table.Elements<TableRow>().ToList();
        var firstRowShading = rowsList.FirstOrDefault()?
            .Elements<TableCell>().FirstOrDefault()?
            .TableCellProperties?.Shading?.Fill?.Value;
        if (!string.IsNullOrWhiteSpace(firstRowShading) && !string.Equals(firstRowShading, "auto", StringComparison.OrdinalIgnoreCase))
        {
            block.TableHasHeaderRow = true;
            var cl = firstRowShading.TrimStart('#');
            if (cl.Length == 6) block.TableHeaderFillHex = "#" + cl.ToUpperInvariant();
        }
        else
        {
            block.TableHasHeaderRow = false;
        }

        if (rowsList.Count >= 3)
        {
            var r2Shading = rowsList[2].Elements<TableCell>().FirstOrDefault()?.TableCellProperties?.Shading?.Fill?.Value;
            block.TableStripedRows = !string.IsNullOrWhiteSpace(r2Shading) && !string.Equals(r2Shading, "auto", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var row in rowsList)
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

    private static Paragraph BuildParagraph(
        MainDocumentPart mainPart,
        WriterBlock block,
        double lineSpacing,
        List<(string OoxmlId, WriterComment Item)>? blockComments,
        List<(long OoxmlId, WriterFootnote Item)>? blockFootnotes,
        List<(long OoxmlId, WriterEndnote Item)>? blockEndnotes,
        ref int nextRevId)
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
            WriterBlockKind.Callout => "Callout",
            WriterBlockKind.BulletItem => "ListBullet",
            WriterBlockKind.NumberedItem => "ListNumber",
            _ => null
        };
        if (styleId is not null)
            pPr.AppendChild(new ParagraphStyleId { Val = styleId });

        var clampedIndent = Math.Clamp(block.IndentLevel, 0, 3);
        if (block.Kind == WriterBlockKind.BulletItem)
        {
            pPr.AppendChild(new NumberingProperties(
                new NumberingLevelReference { Val = clampedIndent },
                new NumberingId { Val = 1 }));
        }
        else if (block.Kind == WriterBlockKind.NumberedItem)
        {
            pPr.AppendChild(new NumberingProperties(
                new NumberingLevelReference { Val = clampedIndent },
                new NumberingId { Val = 2 }));
        }
        else if (block.Kind == WriterBlockKind.Quote)
        {
            pPr.AppendChild(new Indentation { Left = (420 + clampedIndent * 360).ToString(CultureInfo.InvariantCulture) });
            pPr.AppendChild(new ParagraphBorders(
                new LeftBorder { Val = BorderValues.Single, Color = "6366F1", Size = 18U, Space = 10U }));
        }
        else if (block.Kind == WriterBlockKind.Callout)
        {
            var (fillHex, borderHex) = block.CalloutTone switch
            {
                "Tip" => ("ECFDF5", "10B981"),
                "Warning" => ("FEF3C7", "F59E0B"),
                "Sidebar" => ("F1F5F9", "64748B"),
                _ => ("EFF6FF", "3B82F6")
            };
            pPr.AppendChild(new Indentation { Left = (240 + clampedIndent * 360).ToString(CultureInfo.InvariantCulture), Right = "180" });
            pPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Fill = fillHex });
            pPr.AppendChild(new ParagraphBorders(
                new LeftBorder { Val = BorderValues.Single, Color = borderHex, Size = 24U, Space = 10U }));
        }
        else if (block.Kind == WriterBlockKind.Divider)
        {
            pPr.AppendChild(new ParagraphBorders(
                new BottomBorder { Val = BorderValues.Single, Color = "CBD5E1", Size = 6U, Space = 4U }));
            pPr.AppendChild(new SpacingBetweenLines { Before = "120", After = "120" });
            return new Paragraph(pPr);
        }
        else if (clampedIndent > 0 || block.FirstLineIndentPt > 0.5)
        {
            var ind = new Indentation();
            if (clampedIndent > 0) ind.Left = (clampedIndent * 540).ToString(CultureInfo.InvariantCulture);
            if (block.FirstLineIndentPt > 0.5) ind.FirstLine = ((int)Math.Round(block.FirstLineIndentPt * 20)).ToString(CultureInfo.InvariantCulture);
            pPr.AppendChild(ind);
        }

        if (block.TabStopsPt.Count > 0)
        {
            var tabs = new Tabs();
            foreach (var stopPt in block.TabStopsPt.OrderBy(t => t).Where(t => t > 0))
            {
                tabs.AppendChild(new TabStop
                {
                    Val = TabStopValues.Left,
                    Position = (int)Math.Round(stopPt * 20.0)
                });
            }
            if (tabs.HasChildren)
                pPr.AppendChild(tabs);
        }

        if (block.DropCap)
            pPr.AppendChild(new FrameProperties { DropCap = DropCapLocationValues.Drop, Lines = 2 });

        if (block.Alignment != WriterAlignment.Left)
        {
            pPr.AppendChild(new Justification
            {
                Val = block.Alignment switch
                {
                    WriterAlignment.Center => JustificationValues.Center,
                    WriterAlignment.Right => JustificationValues.Right,
                    WriterAlignment.Justify => JustificationValues.Both,
                    _ => JustificationValues.Left
                }
            });
        }

        var lineVal = Math.Max(200, (int)Math.Round(lineSpacing * 240.0)).ToString(CultureInfo.InvariantCulture);
        var (defaultBefore, defaultAfter) = block.Kind switch
        {
            WriterBlockKind.Title => ("0", "80"),
            WriterBlockKind.Subtitle => ("0", "180"),
            WriterBlockKind.Heading1 => ("240", "100"),
            WriterBlockKind.Heading2 => ("200", "80"),
            WriterBlockKind.Heading3 => ("140", "60"),
            WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem => ("0", "60"),
            _ => ("0", "140")
        };
        var before = block.SpacingBeforePt.HasValue ? ((int)Math.Round(block.SpacingBeforePt.Value * 20)).ToString(CultureInfo.InvariantCulture) : defaultBefore;
        var after = block.SpacingAfterPt.HasValue ? ((int)Math.Round(block.SpacingAfterPt.Value * 20)).ToString(CultureInfo.InvariantCulture) : defaultAfter;
        pPr.AppendChild(new SpacingBetweenLines { Before = before, After = after, Line = lineVal, LineRule = LineSpacingRuleValues.Auto });

        var para = new Paragraph(pPr);

        if (blockComments is { Count: > 0 })
        {
            foreach (var (cid, _) in blockComments)
                para.AppendChild(new CommentRangeStart { Id = cid });
        }

        if (block.HasRichRuns)
        {
            foreach (var ir in block.Runs)
            {
                var irPr = BuildRunProperties(block, ir);
                var runEl = new Run(irPr);
                var isDel = ir.RevisionKind == WriterRevisionKind.Deleted;
                var runLines = ir.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var li = 0; li < runLines.Length; li++)
                {
                    if (li > 0) runEl.AppendChild(new Break());
                    if (isDel)
                        runEl.AppendChild(new DeletedText(runLines[li]) { Space = SpaceProcessingModeValues.Preserve });
                    else
                        runEl.AppendChild(new Text(runLines[li]) { Space = SpaceProcessingModeValues.Preserve });
                }

                if (ir.RevisionKind == WriterRevisionKind.Inserted)
                {
                    para.AppendChild(new InsertedRun(runEl)
                    {
                        Id = (nextRevId++).ToString(CultureInfo.InvariantCulture),
                        Author = ir.RevisionAuthor ?? "Folio User",
                        Date = (ir.RevisionUtc ?? DateTimeOffset.UtcNow).UtcDateTime
                    });
                }
                else if (isDel)
                {
                    para.AppendChild(new DeletedRun(runEl)
                    {
                        Id = (nextRevId++).ToString(CultureInfo.InvariantCulture),
                        Author = ir.RevisionAuthor ?? "Folio User",
                        Date = (ir.RevisionUtc ?? DateTimeOffset.UtcNow).UtcDateTime
                    });
                }
                else if (!string.IsNullOrWhiteSpace(ir.HyperlinkUrl) && Uri.TryCreate(ir.HyperlinkUrl, UriKind.Absolute, out var uri))
                {
                    var rel = mainPart.AddHyperlinkRelationship(uri, isExternal: true);
                    para.AppendChild(new Hyperlink(runEl) { Id = rel.Id });
                }
                else
                {
                    para.AppendChild(runEl);
                }
            }
        }
        else
        {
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
            para.AppendChild(run);
        }

        if (blockFootnotes is { Count: > 0 })
        {
            foreach (var (fid, _) in blockFootnotes)
            {
                para.AppendChild(new Run(
                    new RunProperties(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript }),
                    new FootnoteReference { Id = fid }));
            }
        }

        if (blockEndnotes is { Count: > 0 })
        {
            foreach (var (eid, _) in blockEndnotes)
            {
                para.AppendChild(new Run(
                    new RunProperties(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript }),
                    new EndnoteReference { Id = eid }));
            }
        }

        if (blockComments is { Count: > 0 })
        {
            foreach (var (cid, _) in blockComments)
            {
                para.AppendChild(new CommentRangeEnd { Id = cid });
                para.AppendChild(new Run(new CommentReference { Id = cid }));
            }
        }

        return para;
    }

    private static RunProperties BuildRunProperties(WriterBlock block, WriterInlineRun ir)
    {
        var colorHex = !string.IsNullOrWhiteSpace(ir.HyperlinkUrl)
            ? "2563EB"
            : NormalizeHex6(ir.TextColorHex ?? block.TextColorHex);
        var irPr = new RunProperties(
            new RunFonts { Ascii = block.FontFamily, HighAnsi = block.FontFamily },
            new FontSize { Val = ((int)Math.Round(block.FontSize * 2.0)).ToString(CultureInfo.InvariantCulture) },
            new Color { Val = colorHex });
        irPr.AppendChild(new Bold { Val = ir.Bold });
        irPr.AppendChild(new Italic { Val = ir.Italic });
        if (ir.Underline || !string.IsNullOrWhiteSpace(ir.HyperlinkUrl))
            irPr.AppendChild(new Underline { Val = UnderlineValues.Single });
        if (ir.Strikethrough)
            irPr.AppendChild(new Strike());
        if (MapToDocxHighlight(ir.HighlightHex) is { } hlVal)
            irPr.AppendChild(new Highlight { Val = hlVal });
        if (ir.ScriptMode == WriterScriptMode.Superscript)
            irPr.AppendChild(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript });
        else if (ir.ScriptMode == WriterScriptMode.Subscript)
            irPr.AppendChild(new VerticalTextAlignment { Val = VerticalPositionValues.Subscript });
        return irPr;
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

        var headerFill = NormalizeHex6(block.TableHeaderFillHex);
        for (var r = 0; r < block.TableRows.Count; r++)
        {
            var isHeader = block.TableHasHeaderRow && r == 0;
            var isStriped = block.TableStripedRows && !isHeader && (r % 2 == 0);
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
                    tcPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Fill = headerFill });
                else if (isStriped)
                    tcPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Fill = "F8FAFC" });

                var rPr = new RunProperties(
                    new RunFonts { Ascii = block.FontFamily, HighAnsi = block.FontFamily },
                    new FontSize { Val = ((int)Math.Round(block.FontSize * 2.0)).ToString(CultureInfo.InvariantCulture) },
                    new Color { Val = NormalizeHex6(block.TextColorHex) });
                if (isHeader) rPr.AppendChild(new Bold());

                var cellRun = new Run(rPr);
                var cellLines = (cellText ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var li = 0; li < cellLines.Length; li++)
                {
                    if (li > 0) cellRun.AppendChild(new Break());
                    cellRun.AppendChild(new Text(cellLines[li]) { Space = SpaceProcessingModeValues.Preserve });
                }

                var p = new Paragraph(
                    new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0" }),
                    cellRun);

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
            MakeStyle("Callout", "Callout"),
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
                MakeBulletLevel(0, "•", 540),
                MakeBulletLevel(1, "◦", 900),
                MakeBulletLevel(2, "▪", 1260),
                MakeBulletLevel(3, "•", 1620))
            { AbstractNumberId = 1 },
            new AbstractNum(
                MakeNumberLevel(0, "%1.", 540),
                MakeNumberLevel(1, "%2)", 900),
                MakeNumberLevel(2, "%3.", 1260),
                MakeNumberLevel(3, "%4.", 1620))
            { AbstractNumberId = 2 },
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 },
            new NumberingInstance(new AbstractNumId { Val = 2 }) { NumberID = 2 });
        part.Numbering.Save();
    }

    private static Level MakeBulletLevel(int idx, string glyph, int leftTwips) =>
        new(
            new StartNumberingValue { Val = 1 },
            new NumberingFormat { Val = NumberFormatValues.Bullet },
            new LevelText { Val = glyph },
            new LevelJustification { Val = LevelJustificationValues.Left },
            new PreviousParagraphProperties(new Indentation { Left = leftTwips.ToString(CultureInfo.InvariantCulture), Hanging = "260" }))
        { LevelIndex = idx };

    private static Level MakeNumberLevel(int idx, string fmt, int leftTwips) =>
        new(
            new StartNumberingValue { Val = 1 },
            new NumberingFormat { Val = NumberFormatValues.Decimal },
            new LevelText { Val = fmt },
            new LevelJustification { Val = LevelJustificationValues.Left },
            new PreviousParagraphProperties(new Indentation { Left = leftTwips.ToString(CultureInfo.InvariantCulture), Hanging = "260" }))
        { LevelIndex = idx };

    private static Paragraph BuildImageParagraph(MainDocumentPart mainPart, WriterBlock block, uint id, double printableWidthPts)
    {
        var bytes = block.ImageBytes!;
        var partType = bytes is { Length: >= 2 } && bytes[0] == 0xFF && bytes[1] == 0xD8
            ? ImagePartType.Jpeg
            : ImagePartType.Png;
        var imgPart = mainPart.AddImagePart(partType);
        using (var ms = new MemoryStream(bytes))
            imgPart.FeedData(ms);
        var relId = mainPart.GetIdOfPart(imgPart);

        var (pxW, pxH) = TryReadImageDimensions(bytes);
        var aspect = pxW > 0 && pxH > 0 ? pxW / (double)pxH : 16.0 / 9.0;
        var pct = Math.Clamp(block.ImageWidthPercent, 20.0, 100.0) / 100.0;
        var widthPts = printableWidthPts * pct;
        var heightPts = Math.Min(widthPts / aspect, 480.0);
        widthPts = heightPts * aspect;

        // 1 pt = 12700 EMUs
        var cx = (long)Math.Round(widthPts * 12700.0);
        var cy = (long)Math.Round(heightPts * 12700.0);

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

        var align = block.Alignment switch
        {
            WriterAlignment.Left => JustificationValues.Left,
            WriterAlignment.Right => JustificationValues.Right,
            _ => JustificationValues.Center
        };
        var pPr = new ParagraphProperties(
            new Justification { Val = align },
            new SpacingBetweenLines { Before = "120", After = "140" });
        var para = new Paragraph(pPr, new Run(drawing));

        if (!string.IsNullOrWhiteSpace(block.ImageCaption))
        {
            var capRun = new Run(
                new RunProperties(new Italic(), new FontSize { Val = "19" }, new Color { Val = "64748B" }),
                new Break(),
                new Text(block.ImageCaption.Trim()) { Space = SpaceProcessingModeValues.Preserve });
            para.AppendChild(capRun);
        }
        return para;
    }

    private static (int Width, int Height) TryReadImageDimensions(byte[] data)
    {
        // PNG header: signature (8) + length (4) + "IHDR" (4) + width (4 BE) + height (4 BE)
        if (data.Length >= 24 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            var w = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
            var h = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
            return (w, h);
        }
        // JPEG SOF0/SOF2 markers
        if (data.Length >= 10 && data[0] == 0xFF && data[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < data.Length)
            {
                if (data[i] != 0xFF) break;
                var marker = data[i + 1];
                if (marker is 0xC0 or 0xC1 or 0xC2)
                {
                    var h = (data[i + 5] << 8) | data[i + 6];
                    var w = (data[i + 7] << 8) | data[i + 8];
                    return (w, h);
                }
                var segLen = (data[i + 2] << 8) | data[i + 3];
                if (segLen < 2) break;
                i += 2 + segLen;
            }
        }
        return (0, 0);
    }

    private static string NormalizeHex6(string? hex)
    {
        var clean = (hex ?? "111827").Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..]; // strip alpha
        return clean.Length == 6 ? clean.ToUpperInvariant() : "111827";
    }
}
