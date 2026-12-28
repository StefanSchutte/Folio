using System.Globalization;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Docs.Core.IO;

/// <summary>
/// Converts Markdown / plain text documents into formatted A4 PDF files.
/// Registered in Folio.Core's ConversionRegistry with zero coupling to Folio.Pdf.
/// </summary>
public sealed class DocToPdfConverter(string sourceExtension) : IDocumentConverter
{
    public string SourceExtension { get; } = sourceExtension;
    public string TargetExtension => ".pdf";
    public string DisplayName => $"Document ({SourceExtension}) to PDF";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var markdown = File.ReadAllText(request.SourcePath);
            ExportMarkdownToPdf(
                markdown,
                Path.GetFileNameWithoutExtension(request.SourcePath),
                request.DestinationPath,
                Path.GetDirectoryName(request.SourcePath),
                cancellationToken);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportMarkdownToPdf(
        string markdown,
        string title,
        string destinationPath,
        CancellationToken cancellationToken)
        => ExportMarkdownToPdf(markdown, title, destinationPath, baseDirectory: null, cancellationToken);

    public static void ExportMarkdownToPdf(
        string markdown,
        string title,
        string destinationPath,
        string? baseDirectory = null,
        CancellationToken cancellationToken = default)
    {
        DocFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = title;
            doc.Info.Creator = "Folio Docs";

            const double pageW = 595;
            const double pageH = 842;
            const double margin = 52;
            var contentW = pageW - margin * 2;

            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            var gfx = XGraphics.FromPdfPage(page);
            var y = margin;

            void EnsureSpace(double needed)
            {
                if (y + needed <= pageH - margin) return;
                gfx.Dispose();
                page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);
                gfx = XGraphics.FromPdfPage(page);
                y = margin;
            }

            void DrawWrappedText(string text, XFont font, XBrush brush, double x, double maxW, double lineHeight)
            {
                var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var current = string.Empty;
                foreach (var word in words)
                {
                    var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                    if (gfx.MeasureString(candidate, font).Width > maxW && !string.IsNullOrEmpty(current))
                    {
                        EnsureSpace(lineHeight);
                        gfx.DrawString(current, font, brush, new XPoint(x, y), XStringFormats.TopLeft);
                        y += lineHeight;
                        current = word;
                    }
                    else
                    {
                        current = candidate;
                    }
                }
                if (!string.IsNullOrEmpty(current))
                {
                    EnsureSpace(lineHeight);
                    gfx.DrawString(current, font, brush, new XPoint(x, y), XStringFormats.TopLeft);
                    y += lineHeight;
                }
            }

            var blocks = MarkdownParser.Parse(markdown);
            var bodyFont = new XFont("FolioSans", 10.5, XFontStyleEx.Regular);
            var codeFont = new XFont("FolioMono", 9.0, XFontStyleEx.Regular);
            var primaryBrush = new XSolidBrush(XColor.FromArgb(17, 24, 39));
            var mutedBrush = new XSolidBrush(XColor.FromArgb(75, 85, 99));
            var linkBrush = new XSolidBrush(XColor.FromArgb(37, 99, 235));
            var codeBgBrush = new XSolidBrush(XColor.FromArgb(241, 245, 249));
            var highlightBgBrush = new XSolidBrush(XColor.FromArgb(254, 240, 138));

            void DrawRichInlines(IReadOnlyList<MarkdownInline> inlines, double baseSize, XBrush defaultBrush, double x, double maxW, double lineHeight, bool forceBold = false, bool forceItalic = false)
            {
                var curX = x;
                EnsureSpace(lineHeight);

                void EmitInlines(IReadOnlyList<MarkdownInline> nodes, bool boldAcc, bool italicAcc, bool strikeAcc, bool highlightAcc)
                {
                    foreach (var inline in nodes)
                    {
                        if (inline is BoldInline { Children.Count: > 0 } bKids) { EmitInlines(bKids.Children, true, italicAcc, strikeAcc, highlightAcc); continue; }
                        if (inline is ItalicInline { Children.Count: > 0 } iKids) { EmitInlines(iKids.Children, boldAcc, true, strikeAcc, highlightAcc); continue; }
                        if (inline is BoldItalicInline { Children.Count: > 0 } biKids) { EmitInlines(biKids.Children, true, true, strikeAcc, highlightAcc); continue; }
                        if (inline is StrikethroughInline { Children.Count: > 0 } sKids) { EmitInlines(sKids.Children, boldAcc, italicAcc, true, highlightAcc); continue; }
                        if (inline is HighlightInline { Children.Count: > 0 } hKids) { EmitInlines(hKids.Children, boldAcc, italicAcc, strikeAcc, true); continue; }

                        var isBold = boldAcc || inline is BoldInline or BoldItalicInline;
                        var isItalic = italicAcc || inline is ItalicInline or BoldItalicInline or MathInline;
                        var isCode = inline is CodeInline;
                        var isStrike = strikeAcc || inline is StrikethroughInline;
                        var isHighlight = highlightAcc || inline is HighlightInline;
                        var isLink = inline is LinkInline or WikiLinkInline;
                        var isSup = inline is FootnoteRefInline or SuperscriptInline;
                        var isSub = inline is SubscriptInline;

                        var style = (isBold, isItalic) switch
                        {
                            (true, true) => XFontStyleEx.BoldItalic,
                            (true, false) => XFontStyleEx.Bold,
                            (false, true) => XFontStyleEx.Italic,
                            _ => XFontStyleEx.Regular
                        };
                        if (isStrike) style |= XFontStyleEx.Strikeout;
                        if (isLink) style |= XFontStyleEx.Underline;

                        var font = isCode
                            ? new XFont("FolioMono", Math.Max(8, baseSize - 1.0), XFontStyleEx.Regular)
                            : new XFont("FolioSans", (isSup || isSub) ? Math.Max(7, baseSize * 0.72) : baseSize, style);
                        var brush = isLink ? linkBrush : defaultBrush;

                        var rawText = inline switch
                        {
                            TextInline t => t.Text,
                            BoldInline b => b.Text,
                            ItalicInline it => it.Text,
                            BoldItalicInline bi => bi.Text,
                            StrikethroughInline st => st.Text,
                            HighlightInline hl => hl.Text,
                            CodeInline c => c.Text,
                            LinkInline lk => lk.Text,
                            WikiLinkInline wl => wl.Display,
                            ImageInline img => $"[{img.AltText}]",
                            TransclusionInline tr => $"![[{(tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target)}]]",
                            FootnoteRefInline fn => $"[{fn.Id}]",
                            SuperscriptInline sup => sup.Text,
                            SubscriptInline sub => sub.Text,
                            MathInline mi => mi.Expression,
                            _ => string.Empty
                        };
                        if (string.IsNullOrEmpty(rawText)) continue;

                        var tokens = rawText.Split(' ');
                        for (var ti = 0; ti < tokens.Length; ti++)
                        {
                            var piece = ti < tokens.Length - 1 ? tokens[ti] + " " : tokens[ti];
                            if (piece.Length == 0) continue;
                            var sz = gfx.MeasureString(piece, font);
                            if (curX > x && curX + sz.Width > x + maxW)
                            {
                                y += lineHeight;
                                EnsureSpace(lineHeight);
                                curX = x;
                            }
                            if (isHighlight)
                                gfx.DrawRectangle(highlightBgBrush, curX - 1, y, sz.Width + 2, lineHeight - 2);
                            else if (isCode)
                                gfx.DrawRectangle(codeBgBrush, curX - 1, y, sz.Width + 2, lineHeight - 2);
                            var drawY = isSup ? y - 2 : (isSub ? y + 3 : y);
                            gfx.DrawString(piece, font, brush, new XPoint(curX, drawY), XStringFormats.TopLeft);
                            curX += sz.Width;
                        }
                    }
                }

                EmitInlines(inlines, forceBold, forceItalic, strikeAcc: false, highlightAcc: false);
                y += lineHeight;
            }

            foreach (var block in blocks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (block)
                {
                    case FrontmatterBlock fm:
                    {
                        var text = string.Join("  ·  ", fm.Fields.Select(f => $"{f.Key}: {f.Value}"));
                        EnsureSpace(26);
                        var boxStart = y;
                        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(241, 245, 249)), margin, y, contentW, 22);
                        gfx.DrawString(text, new XFont("FolioSans", 8.5, XFontStyleEx.Bold), mutedBrush, new XRect(margin + 8, boxStart, contentW - 16, 22), XStringFormats.CenterLeft);
                        y += 30;
                        break;
                    }

                    case HeadingBlock h:
                        var size = h.Level switch { 1 => 20.0, 2 => 15.0, 3 => 12.5, _ => 11.0 };
                        y += h.Level == 1 ? 4 : 10;
                        DrawRichInlines(h.Inlines, size, primaryBrush, margin, contentW, size * 1.35, forceBold: true);
                        y += 6;
                        break;

                    case ParagraphBlock p:
                        DrawRichInlines(p.Inlines, 10.5, primaryBrush, margin, contentW, 16);
                        y += 8;
                        break;

                    case BulletListBlock bl:
                        for (var idx = 0; idx < bl.Items.Count; idx++)
                        {
                            var indentPx = (bl.IndentLevels is not null && idx < bl.IndentLevels.Count ? bl.IndentLevels[idx] : 0) * 14;
                            EnsureSpace(16);
                            gfx.DrawString("•", bodyFont, primaryBrush, new XPoint(margin + 6 + indentPx, y), XStringFormats.TopLeft);
                            DrawRichInlines(bl.Items[idx], 10.5, primaryBrush, margin + 18 + indentPx, contentW - 18 - indentPx, 16);
                            y += 2;
                        }
                        y += 6;
                        break;

                    case OrderedListBlock ol:
                        for (var idx = 0; idx < ol.Items.Count; idx++)
                        {
                            var indentPx = (ol.IndentLevels is not null && idx < ol.IndentLevels.Count ? ol.IndentLevels[idx] : 0) * 14;
                            EnsureSpace(16);
                            var label = string.Create(CultureInfo.InvariantCulture, $"{idx + 1}.");
                            gfx.DrawString(label, bodyFont, primaryBrush, new XPoint(margin + 4 + indentPx, y), XStringFormats.TopLeft);
                            DrawRichInlines(ol.Items[idx], 10.5, primaryBrush, margin + 22 + indentPx, contentW - 22 - indentPx, 16);
                            y += 2;
                        }
                        y += 6;
                        break;

                    case QuoteBlock q:
                        var qStartY = y;
                        DrawRichInlines(q.Inlines, 10.5, mutedBrush, margin + 16, contentW - 16, 16, forceItalic: true);
                        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(37, 99, 235)), margin + 4, qStartY, 2.5, Math.Max(14, y - qStartY));
                        y += 8;
                        break;

                    case CalloutBlock cb:
                    {
                        var barColor = cb.Kind switch
                        {
                            "TIP" => XColor.FromArgb(16, 185, 129),
                            "WARNING" => XColor.FromArgb(217, 119, 6),
                            "CAUTION" => XColor.FromArgb(220, 38, 38),
                            "IMPORTANT" => XColor.FromArgb(124, 58, 237),
                            _ => XColor.FromArgb(37, 99, 235)
                        };
                        var cStartY = y;
                        EnsureSpace(32);
                        var cTitle = string.IsNullOrWhiteSpace(cb.Title) ? cb.Kind : $"{cb.Kind}: {cb.Title}";
                        gfx.DrawString(cTitle, new XFont("FolioSans", 9.0, XFontStyleEx.Bold), new XSolidBrush(barColor), new XPoint(margin + 14, y), XStringFormats.TopLeft);
                        y += 14;
                        DrawRichInlines(cb.Inlines, 10.0, primaryBrush, margin + 14, contentW - 18, 15);
                        gfx.DrawRectangle(new XSolidBrush(barColor), margin + 4, cStartY, 3.0, Math.Max(22, y - cStartY));
                        y += 8;
                        break;
                    }

                    case FootnoteDefinitionBlock fn:
                    {
                        EnsureSpace(16);
                        gfx.DrawString($"[{fn.Id}]", new XFont("FolioSans", 8.5, XFontStyleEx.Bold), mutedBrush, new XPoint(margin, y), XStringFormats.TopLeft);
                        DrawRichInlines(fn.Inlines, 9.0, mutedBrush, margin + 24, contentW - 24, 14);
                        y += 3;
                        break;
                    }

                    case CodeBlock cb:
                    {
                        var codeLines = cb.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                        const double lineH = 13.0;
                        const double padY = 8.0;
                        var idx = 0;
                        while (idx < codeLines.Length)
                        {
                            EnsureSpace(lineH + padY * 2);
                            var available = (pageH - margin) - y;
                            var maxLinesHere = Math.Max(1, (int)Math.Floor((available - padY * 2) / lineH));
                            var take = Math.Min(maxLinesHere, codeLines.Length - idx);
                            var sliceH = take * lineH + padY * 2;
                            gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(243, 244, 246)), margin, y, contentW, sliceH);
                            var cy = y + padY;
                            for (var k = 0; k < take; k++)
                            {
                                gfx.DrawString(codeLines[idx + k], codeFont, primaryBrush, new XPoint(margin + 10, cy), XStringFormats.TopLeft);
                                cy += lineH;
                            }
                            y += sliceH + 6;
                            idx += take;
                        }
                        y += 4;
                        break;
                    }

                    case HorizontalRuleBlock:
                        EnsureSpace(16);
                        y += 6;
                        gfx.DrawLine(new XPen(XColor.FromArgb(209, 213, 219), 0.8), margin, y, pageW - margin, y);
                        y += 10;
                        break;

                    case TaskListBlock tl:
                        foreach (var item in tl.Items)
                        {
                            EnsureSpace(16);
                            gfx.DrawString(item.IsChecked ? "[x]" : "[ ]", codeFont, primaryBrush, new XPoint(margin + 2, y + 1), XStringFormats.TopLeft);
                            DrawRichInlines(item.Inlines, 10.5, item.IsChecked ? mutedBrush : primaryBrush, margin + 22, contentW - 22, 16);
                            y += 2;
                        }
                        y += 6;
                        break;

                    case ImageBlock img:
                    {
                        var resolved = Path.IsPathRooted(img.Source)
                            ? img.Source
                            : (!string.IsNullOrEmpty(baseDirectory) ? Path.Combine(baseDirectory, img.Source) : img.Source);
                        var embedded = false;
                        if (File.Exists(resolved))
                        {
                            try
                            {
                                using var xImg = XImage.FromFile(resolved);
                                var aspect = xImg.PixelHeight > 0 ? xImg.PixelWidth / (double)xImg.PixelHeight : 1.6;
                                var drawW = Math.Min(contentW, 420);
                                var drawH = Math.Min(drawW / aspect, 300);
                                drawW = drawH * aspect;
                                EnsureSpace(drawH + 14);
                                gfx.DrawImage(xImg, margin, y, drawW, drawH);
                                y += drawH + 10;
                                embedded = true;
                            }
                            catch { /* fall back to caption */ }
                        }
                        if (!embedded)
                        {
                            EnsureSpace(20);
                            var caption = string.IsNullOrWhiteSpace(img.AltText) ? img.Source : $"{img.AltText} ({img.Source})";
                            DrawWrappedText($"[Image: {caption}]", new XFont("FolioSans", 9.5, XFontStyleEx.Italic), mutedBrush, margin, contentW, 14);
                            y += 6;
                        }
                        break;
                    }

                    case MathBlock mb:
                    {
                        var mathFont = new XFont("FolioSans", 11.5, XFontStyleEx.Italic);
                        EnsureSpace(34);
                        gfx.DrawRectangle(new XPen(XColor.FromArgb(203, 213, 225), 0.7), new XSolidBrush(XColor.FromArgb(248, 250, 252)), margin, y, contentW, 28);
                        gfx.DrawString(mb.Expression, mathFont, primaryBrush, new XRect(margin + 10, y, contentW - 20, 28), XStringFormats.Center);
                        y += 36;
                        break;
                    }

                    case TransclusionBlock tr:
                    {
                        var trLabel = tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target;
                        EnsureSpace(28);
                        gfx.DrawRectangle(new XPen(XColor.FromArgb(124, 58, 237), 0.8), new XSolidBrush(XColor.FromArgb(245, 243, 255)), margin, y, contentW, 24);
                        gfx.DrawString($"Embedded Note: {trLabel}", new XFont("FolioSans", 9.5, XFontStyleEx.Bold), new XSolidBrush(XColor.FromArgb(109, 40, 217)), new XRect(margin + 10, y, contentW - 20, 24), XStringFormats.CenterLeft);
                        y += 32;
                        break;
                    }

                    case TableBlock tb:
                    {
                        var cols = Math.Max(1, tb.Headers.Count);
                        var colW = contentW / cols;
                        const double rowH = 19;
                        var gridPen = new XPen(XColor.FromArgb(209, 213, 219), 0.6);
                        var boldCell = new XFont("FolioSans", 9, XFontStyleEx.Bold);
                        var regCell = new XFont("FolioSans", 9, XFontStyleEx.Regular);
                        XStringFormat AlignFormat(int colIdx) =>
                            tb.Alignments is not null && colIdx < tb.Alignments.Count
                                ? tb.Alignments[colIdx] switch
                                {
                                    TableColumnAlignment.Center => XStringFormats.Center,
                                    TableColumnAlignment.Right => XStringFormats.CenterRight,
                                    _ => XStringFormats.CenterLeft
                                }
                                : XStringFormats.CenterLeft;
                        EnsureSpace(rowH * 2);
                        gfx.DrawRectangle(gridPen, new XSolidBrush(XColor.FromArgb(243, 244, 246)), margin, y, contentW, rowH);
                        for (var c = 0; c < cols; c++)
                        {
                            gfx.DrawRectangle(gridPen, margin + c * colW, y, colW, rowH);
                            gfx.DrawString(MarkdownParser.ToPlainText(MarkdownParser.ParseInlines(tb.Headers[c])), boldCell, primaryBrush, new XRect(margin + c * colW + 4, y, colW - 8, rowH), AlignFormat(c));
                        }
                        y += rowH;
                        foreach (var row in tb.Rows)
                        {
                            EnsureSpace(rowH);
                            for (var c = 0; c < cols; c++)
                            {
                                gfx.DrawRectangle(gridPen, margin + c * colW, y, colW, rowH);
                                var txt = c < row.Count ? MarkdownParser.ToPlainText(MarkdownParser.ParseInlines(row[c])) : string.Empty;
                                gfx.DrawString(txt, regCell, primaryBrush, new XRect(margin + c * colW + 4, y, colW - 8, rowH), AlignFormat(c));
                            }
                            y += rowH;
                        }
                        y += 10;
                        break;
                    }
                }
            }

            gfx.Dispose();
            doc.Save(tempPath);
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

    private sealed class DocFontResolver : IFontResolver
    {
        public static void EnsureRegistered()
        {
            lock (SystemFontLocator.GlobalResolverLock)
            {
                GlobalFontSettings.FontResolver ??= new DocFontResolver();
            }
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var (faceKey, simBold, simItalic) = SystemFontLocator.ResolveTypeface(familyName, isBold, isItalic);
            return new FontResolverInfo(faceKey, mustSimulateBold: simBold, mustSimulateItalic: simItalic);
        }

        public byte[]? GetFont(string faceName) => SystemFontLocator.GetFontBytes(faceName);
    }
}
