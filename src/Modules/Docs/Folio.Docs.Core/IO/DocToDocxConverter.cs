using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Folio.Core.Abstractions;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;

namespace Folio.Docs.Core.IO;

/// <summary>
/// Converts Markdown (.md) documents into clean, structured Word (.docx) files via OpenXML (MIT).
/// Registered in Folio.Core's ConversionRegistry with zero coupling to Folio.Writer.
/// </summary>
public sealed class DocToDocxConverter : IDocumentConverter
{
    public string SourceExtension => ".md";
    public string TargetExtension => ".docx";
    public string DisplayName => "Markdown (.md) to Word (.docx)";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var md = File.ReadAllText(request.SourcePath);
            ExportMarkdownToDocx(md, Path.GetFileNameWithoutExtension(request.SourcePath), request.DestinationPath, cancellationToken);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportMarkdownToDocx(string markdown, string title, string destinationPath, CancellationToken cancellationToken = default)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using (var doc = WordprocessingDocument.Create(tempPath, WordprocessingDocumentType.Document))
            {
                doc.PackageProperties.Title = title;
                doc.PackageProperties.Creator = "Folio Markdown";

                var main = doc.AddMainDocumentPart();
                var body = new Body();
                var blocks = MarkdownParser.Parse(markdown);

                foreach (var block in blocks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    switch (block)
                    {
                        case FrontmatterBlock fm:
                        {
                            var p = new Paragraph(new ParagraphProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = "F1F5F9" }));
                            p.AppendChild(new Run(new RunProperties(new Bold(), new FontSize { Val = "18" }), new Text(string.Join("  ·  ", fm.Fields.Select(f => $"{f.Key}: {f.Value}")))));
                            body.AppendChild(p);
                            break;
                        }
                        case HeadingBlock h:
                        {
                            var sz = h.Level switch { 1 => "40", 2 => "30", 3 => "24", _ => "22" };
                            var p = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { Before = "200", After = "80" }));
                            AppendInlines(p, h.Inlines, sz, forceBold: true);
                            body.AppendChild(p);
                            break;
                        }
                        case ParagraphBlock pb:
                        {
                            var p = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "120" }));
                            AppendInlines(p, pb.Inlines, "22");
                            body.AppendChild(p);
                            break;
                        }
                        case BulletListBlock bl:
                        {
                            for (var idx = 0; idx < bl.Items.Count; idx++)
                            {
                                var indent = bl.IndentLevels is not null && idx < bl.IndentLevels.Count ? bl.IndentLevels[idx] : 0;
                                var p = new Paragraph(new ParagraphProperties(new Indentation { Left = ((indent + 1) * 360).ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                                p.AppendChild(new Run(new Text("• ") { Space = SpaceProcessingModeValues.Preserve }));
                                AppendInlines(p, bl.Items[idx], "22");
                                body.AppendChild(p);
                            }
                            break;
                        }
                        case OrderedListBlock ol:
                        {
                            for (var idx = 0; idx < ol.Items.Count; idx++)
                            {
                                var indent = ol.IndentLevels is not null && idx < ol.IndentLevels.Count ? ol.IndentLevels[idx] : 0;
                                var p = new Paragraph(new ParagraphProperties(new Indentation { Left = ((indent + 1) * 360).ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                                p.AppendChild(new Run(new Text($"{idx + 1}. ") { Space = SpaceProcessingModeValues.Preserve }));
                                AppendInlines(p, ol.Items[idx], "22");
                                body.AppendChild(p);
                            }
                            break;
                        }
                        case TaskListBlock tl:
                        {
                            foreach (var it in tl.Items)
                            {
                                var p = new Paragraph(new ParagraphProperties(new Indentation { Left = "360" }));
                                p.AppendChild(new Run(new Text(it.IsChecked ? "☑ " : "☐ ") { Space = SpaceProcessingModeValues.Preserve }));
                                AppendInlines(p, it.Inlines, "22");
                                body.AppendChild(p);
                            }
                            break;
                        }
                        case QuoteBlock qb:
                        {
                            var p = new Paragraph(new ParagraphProperties(
                                new Indentation { Left = "420" },
                                new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 18, Color = "2563EB" })));
                            AppendInlines(p, qb.Inlines, "22", forceItalic: true);
                            body.AppendChild(p);
                            break;
                        }
                        case CalloutBlock cb:
                        {
                            var color = cb.Kind switch
                            {
                                "TIP" => "10B981",
                                "WARNING" => "D97706",
                                "CAUTION" => "DC2626",
                                "IMPORTANT" => "7C3AED",
                                _ => "2563EB"
                            };
                            var p = new Paragraph(new ParagraphProperties(
                                new Indentation { Left = "360" },
                                new Shading { Val = ShadingPatternValues.Clear, Fill = "F8FAFC" },
                                new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 24, Color = color })));
                            p.AppendChild(new Run(new RunProperties(new Bold(), new Color { Val = color }), new Text($"{cb.Kind}: ") { Space = SpaceProcessingModeValues.Preserve }));
                            AppendInlines(p, cb.Inlines, "22");
                            body.AppendChild(p);
                            break;
                        }
                        case CodeBlock code:
                        {
                            foreach (var line in code.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                            {
                                var p = new Paragraph(new ParagraphProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = "F3F4F6" }));
                                p.AppendChild(new Run(
                                    new RunProperties(new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" }, new FontSize { Val = "19" }),
                                    new Text(line) { Space = SpaceProcessingModeValues.Preserve }));
                                body.AppendChild(p);
                            }
                            break;
                        }
                        case TableBlock tb:
                        {
                            var table = new Table(new TableProperties(new TableBorders(
                                new TopBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                                new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                                new RightBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" })));

                            var hdrRow = new TableRow();
                            for (var c = 0; c < tb.Headers.Count; c++)
                            {
                                var hp = new Paragraph();
                                if (c < (tb.Alignments?.Count ?? 0) && tb.Alignments![c] != TableColumnAlignment.Left)
                                {
                                    hp.AppendChild(new ParagraphProperties(new Justification
                                    {
                                        Val = tb.Alignments[c] == TableColumnAlignment.Center ? JustificationValues.Center : JustificationValues.Right
                                    }));
                                }
                                AppendInlines(hp, MarkdownParser.ParseInlines(tb.Headers[c]), "20", forceBold: true);
                                hdrRow.AppendChild(new TableCell(new TableCellProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = "E2E8F0" }), hp));
                            }
                            table.AppendChild(hdrRow);

                            foreach (var row in tb.Rows)
                            {
                                var tr = new TableRow();
                                for (var c = 0; c < tb.Headers.Count; c++)
                                {
                                    var cp = new Paragraph();
                                    if (c < (tb.Alignments?.Count ?? 0) && tb.Alignments![c] != TableColumnAlignment.Left)
                                    {
                                        cp.AppendChild(new ParagraphProperties(new Justification
                                        {
                                            Val = tb.Alignments[c] == TableColumnAlignment.Center ? JustificationValues.Center : JustificationValues.Right
                                        }));
                                    }
                                    var cellText = c < row.Count ? row[c] : string.Empty;
                                    AppendInlines(cp, MarkdownParser.ParseInlines(cellText), "20");
                                    tr.AppendChild(new TableCell(cp));
                                }
                                table.AppendChild(tr);
                            }
                            body.AppendChild(table);
                            break;
                        }
                        case FootnoteDefinitionBlock fn:
                        {
                            var p = new Paragraph();
                            p.AppendChild(new Run(new RunProperties(new Bold(), new FontSize { Val = "18" }), new Text($"[{fn.Id}] ") { Space = SpaceProcessingModeValues.Preserve }));
                            AppendInlines(p, fn.Inlines, "18");
                            body.AppendChild(p);
                            break;
                        }
                        case MathBlock mb:
                        {
                            var p = new Paragraph(new ParagraphProperties(
                                new Justification { Val = JustificationValues.Center },
                                new Shading { Val = ShadingPatternValues.Clear, Fill = "F8FAFC" },
                                new SpacingBetweenLines { Before = "100", After = "100" }));
                            p.AppendChild(new Run(
                                new RunProperties(new RunFonts { Ascii = "Cambria Math", HighAnsi = "Cambria Math" }, new Italic(), new FontSize { Val = "24" }),
                                new Text(mb.Expression) { Space = SpaceProcessingModeValues.Preserve }));
                            body.AppendChild(p);
                            break;
                        }
                        case TransclusionBlock tr:
                        {
                            var label = tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target;
                            var p = new Paragraph(new ParagraphProperties(
                                new Shading { Val = ShadingPatternValues.Clear, Fill = "F5F3FF" },
                                new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 18, Color = "7C3AED" })));
                            p.AppendChild(new Run(
                                new RunProperties(new Bold(), new Color { Val = "6D28D9" }, new FontSize { Val = "20" }),
                                new Text($"Embedded Note: {label}") { Space = SpaceProcessingModeValues.Preserve }));
                            body.AppendChild(p);
                            break;
                        }
                        case ImageBlock img:
                        {
                            var caption = string.IsNullOrWhiteSpace(img.AltText) ? img.Source : $"{img.AltText} ({img.Source})";
                            var p = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { Before = "80", After = "80" }));
                            p.AppendChild(new Run(
                                new RunProperties(new Italic(), new Color { Val = "475569" }, new FontSize { Val = "20" }),
                                new Text($"[Image: {caption}]") { Space = SpaceProcessingModeValues.Preserve }));
                            body.AppendChild(p);
                            break;
                        }
                        case HorizontalRuleBlock:
                        {
                            var p = new Paragraph(new ParagraphProperties(
                                new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 6, Color = "CBD5E1" }),
                                new SpacingBetweenLines { Before = "120", After = "120" }));
                            body.AppendChild(p);
                            break;
                        }
                    }
                }

                main.Document = new Document(body);
                main.Document.Save();
            }

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
            throw;
        }
    }

    private static void AppendInlines(
        Paragraph p,
        IReadOnlyList<MarkdownInline> inlines,
        string fontSizeHalfPt,
        bool forceBold = false,
        bool forceItalic = false,
        bool forceStrike = false,
        bool forceHighlight = false)
    {
        foreach (var inline in inlines)
        {
            var rPr = new RunProperties(new FontSize { Val = fontSizeHalfPt });
            if (forceBold) rPr.AppendChild(new Bold());
            if (forceItalic) rPr.AppendChild(new Italic());
            if (forceStrike) rPr.AppendChild(new Strike());
            if (forceHighlight) rPr.AppendChild(new Highlight { Val = HighlightColorValues.Yellow });

            string text;
            switch (inline)
            {
                case TextInline t: text = t.Text; break;
                case BoldInline b:
                    if (b.Children is { Count: > 0 }) { AppendInlines(p, b.Children, fontSizeHalfPt, true, forceItalic, forceStrike, forceHighlight); continue; }
                    if (!forceBold) rPr.AppendChild(new Bold());
                    text = b.Text;
                    break;
                case ItalicInline it:
                    if (it.Children is { Count: > 0 }) { AppendInlines(p, it.Children, fontSizeHalfPt, forceBold, true, forceStrike, forceHighlight); continue; }
                    if (!forceItalic) rPr.AppendChild(new Italic());
                    text = it.Text;
                    break;
                case BoldItalicInline bi:
                    if (bi.Children is { Count: > 0 }) { AppendInlines(p, bi.Children, fontSizeHalfPt, true, true, forceStrike, forceHighlight); continue; }
                    if (!forceBold) rPr.AppendChild(new Bold());
                    if (!forceItalic) rPr.AppendChild(new Italic());
                    text = bi.Text;
                    break;
                case StrikethroughInline st:
                    if (st.Children is { Count: > 0 }) { AppendInlines(p, st.Children, fontSizeHalfPt, forceBold, forceItalic, true, forceHighlight); continue; }
                    if (!forceStrike) rPr.AppendChild(new Strike());
                    text = st.Text;
                    break;
                case HighlightInline hl:
                    if (hl.Children is { Count: > 0 }) { AppendInlines(p, hl.Children, fontSizeHalfPt, forceBold, forceItalic, forceStrike, true); continue; }
                    if (!forceHighlight) rPr.AppendChild(new Highlight { Val = HighlightColorValues.Yellow });
                    text = hl.Text;
                    break;
                case CodeInline c:
                    rPr.AppendChild(new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" });
                    rPr.AppendChild(new Color { Val = "1D4ED8" });
                    text = c.Text;
                    break;
                case LinkInline lk:
                    rPr.AppendChild(new Color { Val = "2563EB" });
                    rPr.AppendChild(new Underline { Val = UnderlineValues.Single });
                    text = lk.Text;
                    break;
                case WikiLinkInline wl:
                    rPr.AppendChild(new Color { Val = "7C3AED" });
                    rPr.AppendChild(new Underline { Val = UnderlineValues.Single });
                    text = wl.Display;
                    break;
                case FootnoteRefInline fn:
                    rPr.AppendChild(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript });
                    text = $"[{fn.Id}]";
                    break;
                case SuperscriptInline sup:
                    rPr.AppendChild(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript });
                    text = sup.Text;
                    break;
                case SubscriptInline sub:
                    rPr.AppendChild(new VerticalTextAlignment { Val = VerticalPositionValues.Subscript });
                    text = sub.Text;
                    break;
                case MathInline mi:
                    rPr.AppendChild(new RunFonts { Ascii = "Cambria Math", HighAnsi = "Cambria Math" });
                    if (!forceItalic) rPr.AppendChild(new Italic());
                    text = mi.Expression;
                    break;
                case ImageInline img:
                    rPr.AppendChild(new Color { Val = "475569" });
                    text = $"[{img.AltText}]";
                    break;
                case TransclusionInline tr:
                    rPr.AppendChild(new Color { Val = "7C3AED" });
                    text = $"![[{(tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target)}]]";
                    break;
                default:
                    continue;
            }

            p.AppendChild(new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
        }
    }
}
