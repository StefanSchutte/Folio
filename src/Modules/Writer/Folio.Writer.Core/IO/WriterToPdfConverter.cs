using System.Globalization;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Writer.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Writer.Core.IO;

/// <summary>
/// Converts Word (.docx) documents into styled PDFs using PDFsharp (MIT).
/// Supports page setup, manual page breaks, rich inline runs across all text blocks,
/// indentation & multi-level lists, hyperlinks, track changes, footnotes, images with captions, and tables.
/// </summary>
public sealed class WriterToPdfConverter : IDocumentConverter
{
    public string SourceExtension => ".docx";
    public string TargetExtension => ".pdf";
    public string DisplayName => "Word Document (.docx) to PDF";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var model = DocxSerializer.Load(request.SourcePath);
            ExportToPdf(model, model.Title, request.DestinationPath, cancellationToken);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportToPdf(
        WriterDocumentModel model,
        string title,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        WriterFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = title;
            doc.Info.Creator = "Folio Writer";
            doc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;

            var pageW = model.PageSetup.WidthPoints;
            var pageH = model.PageSetup.HeightPoints;
            var marginX = model.PageSetup.MarginPoints;
            var marginTop = model.PageSetup.MarginPoints;
            var marginBottom = model.PageSetup.MarginPoints + 4;
            var columnCount = Math.Clamp(model.PageSetup.ColumnCount, 1, 2);
            const double columnGap = 24.0;
            var fullContentW = pageW - marginX * 2;
            var colW = columnCount == 2 ? (fullContentW - columnGap) / 2.0 : fullContentW;
            var contentW = colW;
            var activeCol = 0;

            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            var gfx = XGraphics.FromPdfPage(page);
            try
            {
            var y = marginTop;
            double CurrentOriginX() => marginX + activeCol * (colW + columnGap);

            void StartNewPage()
            {
                gfx.Dispose();
                page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);
                gfx = XGraphics.FromPdfPage(page);
                activeCol = 0;
                y = marginTop;
            }

            void EnsureSpace(double needed)
            {
                if (y + needed <= pageH - marginBottom) return;
                if (columnCount == 2 && activeCol == 0)
                {
                    activeCol = 1;
                    y = marginTop;
                    return;
                }
                StartNewPage();
            }

            void DrawAlignedLine(string line, XFont font, XBrush brush, double x, double maxW, WriterAlignment align, bool underline, bool strike, bool isLastLineOfParagraph)
            {
                if (align == WriterAlignment.Justify && !isLastLineOfParagraph && line.Contains(' '))
                {
                    var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length > 1)
                    {
                        var totalWordsW = words.Sum(w => gfx.MeasureString(w, font).Width);
                        var gap = Math.Max(2.5, (maxW - totalWordsW) / (words.Length - 1));
                        var cx = x;
                        foreach (var w in words)
                        {
                            var sz = gfx.MeasureString(w, font);
                            gfx.DrawString(w, font, brush, new XPoint(cx, y), XStringFormats.TopLeft);
                            if (underline)
                                gfx.DrawLine(new XPen(((XSolidBrush)brush).Color, Math.Max(0.6, font.Size * 0.06)), cx, y + sz.Height * 0.88, cx + sz.Width, y + sz.Height * 0.88);
                            if (strike)
                                gfx.DrawLine(new XPen(((XSolidBrush)brush).Color, Math.Max(0.6, font.Size * 0.06)), cx, y + sz.Height * 0.50, cx + sz.Width, y + sz.Height * 0.50);
                            cx += sz.Width + gap;
                        }
                        return;
                    }
                }

                var size = gfx.MeasureString(line, font);
                var drawX = align switch
                {
                    WriterAlignment.Center => x + Math.Max(0, (maxW - size.Width) / 2.0),
                    WriterAlignment.Right => x + Math.Max(0, maxW - size.Width),
                    _ => x
                };
                gfx.DrawString(line, font, brush, new XPoint(drawX, y), XStringFormats.TopLeft);
                if (underline)
                    gfx.DrawLine(new XPen(((XSolidBrush)brush).Color, Math.Max(0.6, font.Size * 0.06)), drawX, y + size.Height * 0.88, drawX + size.Width, y + size.Height * 0.88);
                if (strike)
                    gfx.DrawLine(new XPen(((XSolidBrush)brush).Color, Math.Max(0.6, font.Size * 0.06)), drawX, y + size.Height * 0.50, drawX + size.Width, y + size.Height * 0.50);
            }

            var lineCounter = 0;
            var lineNumFont = new XFont("FolioSans", 7.5, XFontStyleEx.Regular);
            var lineNumBrush = new XSolidBrush(XColor.FromArgb(148, 163, 184));

            void DrawLineNumberIfEnabled(double lineY)
            {
                if (!model.ShowLineNumbers) return;
                lineCounter++;
                var gx = Math.Max(12, CurrentOriginX() - 26);
                gfx.DrawString(lineCounter.ToString(CultureInfo.InvariantCulture), lineNumFont, lineNumBrush, new XRect(gx, lineY, 20, 12), XStringFormats.TopRight);
            }

            List<string> WrapPlainLines(string text, XFont font, double maxW)
            {
                var result = new List<string>();
                var paragraphs = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                foreach (var para in paragraphs)
                {
                    if (string.IsNullOrEmpty(para)) { result.Add(string.Empty); continue; }
                    var words = para.Split(' ');
                    var current = string.Empty;
                    foreach (var word in words)
                    {
                        var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                        if (gfx.MeasureString(candidate, font).Width > maxW && !string.IsNullOrEmpty(current))
                        {
                            result.Add(current);
                            current = word;
                        }
                        else
                        {
                            current = candidate;
                        }
                    }
                    if (!string.IsNullOrEmpty(current))
                        result.Add(current);
                }
                return result;
            }

            string ExpandTabs(string s, IReadOnlyList<double>? tabStops)
            {
                if (string.IsNullOrEmpty(s) || !s.Contains('\t')) return s;
                var stops = tabStops is { Count: > 0 } ? tabStops.OrderBy(t => t).ToList() : null;
                var sb = new System.Text.StringBuilder(s.Length + 16);
                var colPt = 0.0;
                foreach (var ch in s)
                {
                    if (ch == '\t')
                    {
                        var nextStop = (Math.Floor(colPt / 36.0) + 1) * 36.0;
                        if (stops is { Count: > 0 })
                        {
                            foreach (var st in stops)
                            {
                                if (st > colPt + 4) { nextStop = st; break; }
                            }
                        }
                        if (nextStop <= colPt) nextStop = colPt + 36.0;
                        var spaces = Math.Clamp((int)Math.Round((nextStop - colPt) / 4.2), 2, 24);
                        sb.Append(' ', spaces);
                        colPt = nextStop;
                    }
                    else
                    {
                        sb.Append(ch);
                        colPt += 5.2;
                    }
                }
                return sb.ToString();
            }

            void DrawWrapped(string text, XFont font, XBrush brush, double x, double maxW, double lineH, WriterAlignment align, bool underline, bool strike, double firstLineIndent = 0, bool countLineNumbers = true, IReadOnlyList<double>? tabStops = null)
            {
                var paragraphs = ExpandTabs(text ?? string.Empty, tabStops).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                foreach (var para in paragraphs)
                {
                    if (string.IsNullOrEmpty(para))
                    {
                        EnsureSpace(lineH);
                        y += lineH;
                        continue;
                    }

                    var words = para.Split(' ');
                    var current = string.Empty;
                    var isFirstLine = true;
                    foreach (var word in words)
                    {
                        var effW = isFirstLine ? Math.Max(40, maxW - firstLineIndent) : maxW;
                        var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                        if (gfx.MeasureString(candidate, font).Width > effW && !string.IsNullOrEmpty(current))
                        {
                            EnsureSpace(lineH);
                            if (countLineNumbers) DrawLineNumberIfEnabled(y);
                            var lx = isFirstLine ? x + firstLineIndent : x;
                            DrawAlignedLine(current, font, brush, lx, effW, align, underline, strike, isLastLineOfParagraph: false);
                            y += lineH;
                            current = word;
                            isFirstLine = false;
                        }
                        else
                        {
                            current = candidate;
                        }
                    }

                    if (!string.IsNullOrEmpty(current))
                    {
                        EnsureSpace(lineH);
                        if (countLineNumbers) DrawLineNumberIfEnabled(y);
                        var lx = isFirstLine ? x + firstLineIndent : x;
                        var effW = isFirstLine ? Math.Max(40, maxW - firstLineIndent) : maxW;
                        DrawAlignedLine(current, font, brush, lx, effW, align, underline, strike, isLastLineOfParagraph: true);
                        y += lineH;
                    }
                }
            }

            void DrawRichRuns(WriterBlock block, double x, double maxW, double lineH)
            {
                var fam = MapFamily(block.FontFamily);
                var baseSize = Math.Clamp(block.FontSize, 7, 64);

                var lines = new List<List<(string Token, XFont Font, XColor Color, XColor? Highlight, bool Underline, bool Strike, double YOffset, double Width, double Height, string? Url)>>();
                var curLine = new List<(string Token, XFont Font, XColor Color, XColor? Highlight, bool Underline, bool Strike, double YOffset, double Width, double Height, string? Url)>();
                double curW = 0;

                foreach (var ir in block.Runs)
                {
                    var rStyle = (ir.Bold, ir.Italic) switch
                    {
                        (true, true) => XFontStyleEx.BoldItalic,
                        (true, false) => XFontStyleEx.Bold,
                        (false, true) => XFontStyleEx.Italic,
                        _ => XFontStyleEx.Regular
                    };
                    var fSize = ir.ScriptMode == WriterScriptMode.Normal ? baseSize : Math.Max(6.5, baseSize * 0.72);
                    var rFont = new XFont(fam, fSize, rStyle);
                    var rColor = ir.RevisionKind == WriterRevisionKind.Inserted ? XColor.FromArgb(4, 120, 87)
                               : ir.RevisionKind == WriterRevisionKind.Deleted ? XColor.FromArgb(220, 38, 38)
                               : !string.IsNullOrWhiteSpace(ir.HyperlinkUrl) ? XColor.FromArgb(37, 99, 235)
                               : ParseColor(ir.TextColorHex ?? block.TextColorHex);
                    XColor? hlColor = !string.IsNullOrWhiteSpace(ir.HighlightHex) ? ParseColor(ir.HighlightHex) : null;
                    var u = ir.Underline || !string.IsNullOrWhiteSpace(ir.HyperlinkUrl) || ir.RevisionKind == WriterRevisionKind.Inserted;
                    var st = ir.Strikethrough || ir.RevisionKind == WriterRevisionKind.Deleted;
                    var yOff = ir.ScriptMode == WriterScriptMode.Superscript ? -baseSize * 0.22
                             : ir.ScriptMode == WriterScriptMode.Subscript ? baseSize * 0.25
                             : 0.0;

                    var paraParts = ExpandTabs(ir.Text, block.TabStopsPt).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                    for (var pIdx = 0; pIdx < paraParts.Length; pIdx++)
                    {
                        if (pIdx > 0)
                        {
                            lines.Add(curLine);
                            curLine = [];
                            curW = 0;
                        }
                        var words = paraParts[pIdx].Split(' ');
                        for (var wi = 0; wi < words.Length; wi++)
                        {
                            var token = wi < words.Length - 1 ? words[wi] + " " : words[wi];
                            if (token.Length == 0) continue;
                            var sz = gfx.MeasureString(token, rFont);
                            if (curW > 0 && curW + sz.Width > maxW)
                            {
                                lines.Add(curLine);
                                curLine = [];
                                curW = 0;
                            }
                            curLine.Add((token, rFont, rColor, hlColor, u, st, yOff, sz.Width, sz.Height, ir.HyperlinkUrl));
                            curW += sz.Width;
                        }
                    }
                }
                if (curLine.Count > 0 || lines.Count == 0)
                    lines.Add(curLine);

                for (var li = 0; li < lines.Count; li++)
                {
                    var ln = lines[li];
                    EnsureSpace(lineH);
                    DrawLineNumberIfEnabled(y);
                    var lineWidth = ln.Sum(t => t.Width);
                    var isLastLine = li == lines.Count - 1;
                    var extraSpace = block.Alignment == WriterAlignment.Justify && !isLastLine && ln.Count > 1 && lineWidth < maxW
                        ? Math.Min(12.0, (maxW - lineWidth) / (ln.Count - 1))
                        : 0.0;
                    var flIndent = li == 0 ? Math.Max(0, block.FirstLineIndentPt) : 0.0;
                    var curX = block.Alignment switch
                    {
                        WriterAlignment.Center => x + Math.Max(0, (maxW - lineWidth) / 2.0),
                        WriterAlignment.Right => x + Math.Max(0, maxW - lineWidth),
                        _ => x + flIndent
                    };
                    foreach (var t in ln)
                    {
                        var ty = y + t.YOffset;
                        if (t.Highlight.HasValue)
                            gfx.DrawRectangle(new XSolidBrush(t.Highlight.Value), curX, ty, t.Width, t.Height);
                        gfx.DrawString(t.Token, t.Font, new XSolidBrush(t.Color), new XPoint(curX, ty), XStringFormats.TopLeft);
                        if (t.Underline)
                            gfx.DrawLine(new XPen(t.Color, Math.Max(0.6, t.Font.Size * 0.06)), curX, ty + t.Height * 0.88, curX + t.Width, ty + t.Height * 0.88);
                        if (t.Strike)
                            gfx.DrawLine(new XPen(t.Color, Math.Max(0.6, t.Font.Size * 0.06)), curX, ty + t.Height * 0.50, curX + t.Width, ty + t.Height * 0.50);
                        if (!string.IsNullOrWhiteSpace(t.Url))
                        {
                            try
                            {
                                var rect = gfx.Transformer.WorldToDefaultPage(new XRect(curX, ty, t.Width, t.Height));
                                page.AddWebLink(new PdfRectangle(rect), t.Url);
                            }
                            catch { /* invalid URI ignored */ }
                        }
                        curX += t.Width + extraSpace;
                    }
                    y += lineH;
                }
            }

            var numberedIndex = 0;
            foreach (var block in model.Blocks)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (block.Kind != WriterBlockKind.NumberedItem)
                    numberedIndex = 0;

                if (block.Kind == WriterBlockKind.PageBreak)
                {
                    StartNewPage();
                    continue;
                }

                if (block.Kind == WriterBlockKind.Image && block.ImageBytes is { Length: > 0 })
                {
                    try
                    {
                        using var ms = new MemoryStream(block.ImageBytes);
                        using var xImg = XImage.FromStream(ms);
                        var aspect = xImg.PixelHeight > 0 ? xImg.PixelWidth / (double)xImg.PixelHeight : 1.6;
                        var maxImgW = contentW * (Math.Clamp(block.ImageWidthPercent, 20, 100) / 100.0);
                        var drawW = maxImgW;
                        var drawH = Math.Min(drawW / aspect, 420.0);
                        drawW = drawH * aspect;
                        var capExtra = string.IsNullOrWhiteSpace(block.ImageCaption) ? 0 : 18;
                        EnsureSpace(drawH + 14 + capExtra);
                        var oxImg = CurrentOriginX();
                        var imgX = block.Alignment switch
                        {
                            WriterAlignment.Left => oxImg,
                            WriterAlignment.Right => oxImg + (contentW - drawW),
                            _ => oxImg + (contentW - drawW) / 2.0
                        };
                        gfx.DrawImage(xImg, imgX, y + 4, drawW, drawH);
                        y += drawH + 8;
                        if (!string.IsNullOrWhiteSpace(block.ImageCaption))
                        {
                            var capFont = new XFont("FolioSans", 9.5, XFontStyleEx.Italic);
                            var capBrush = new XSolidBrush(XColor.FromArgb(100, 116, 139));
                            var capText = string.IsNullOrWhiteSpace(block.CaptionLabel) ? block.ImageCaption : $"{block.CaptionLabel}: {block.ImageCaption}";
                            DrawWrapped(capText, capFont, capBrush, oxImg, contentW, 13, block.Alignment, false, false, countLineNumbers: false);
                        }
                        y += 6;
                    }
                    catch { /* ignore corrupt image bytes */ }
                    continue;
                }

                if (block.Kind == WriterBlockKind.Divider)
                {
                    EnsureSpace(18);
                    var oxDiv = CurrentOriginX();
                    y += 8;
                    gfx.DrawLine(new XPen(XColor.FromArgb(203, 213, 225), 0.9), oxDiv, y, oxDiv + contentW, y);
                    y += 12;
                    continue;
                }

                if (block.Kind == WriterBlockKind.Table)
                {
                    if (block.TableRows.Count == 0) continue;
                    var cols = Math.Max(1, block.TableRows.Max(r => r.Count));
                    var tableColW = contentW / cols;
                    var pen = new XPen(XColor.FromArgb(203, 213, 225), 0.6);
                    var headerBrush = new XSolidBrush(ParseColor(block.TableHeaderFillHex));
                    var stripeBrush = new XSolidBrush(XColor.FromArgb(248, 250, 252));
                    var textBrush = new XSolidBrush(ParseColor(block.TextColorHex));
                    var fontFamily = MapFamily(block.FontFamily);
                    var cellFontSize = Math.Clamp(block.FontSize - 0.5, 8, 16);
                    var headerFont = new XFont(fontFamily, cellFontSize, XFontStyleEx.Bold);
                    var cellFont = new XFont(fontFamily, cellFontSize, XFontStyleEx.Regular);
                    var cellLineH = cellFontSize * 1.32;

                    void DrawTableRow(int rowIdx, bool isHdr)
                    {
                        var row = block.TableRows[rowIdx];
                        var wrappedCells = new List<string>[cols];
                        var maxLines = 1;
                        for (var c = 0; c < cols; c++)
                        {
                            var txt = c < row.Count ? row[c] : string.Empty;
                            wrappedCells[c] = WrapPlainLines(txt, isHdr ? headerFont : cellFont, Math.Max(16, tableColW - 12));
                            if (wrappedCells[c].Count > maxLines) maxLines = wrappedCells[c].Count;
                        }
                        var rowH = Math.Max(22.0, maxLines * cellLineH + 10.0);
                        var oxTbl = CurrentOriginX();
                        if (isHdr)
                            gfx.DrawRectangle(headerBrush, oxTbl, y, contentW, rowH);
                        else if (block.TableStripedRows && rowIdx % 2 == 0)
                            gfx.DrawRectangle(stripeBrush, oxTbl, y, contentW, rowH);

                        for (var c = 0; c < cols; c++)
                        {
                            var cellRect = new XRect(oxTbl + c * tableColW, y, tableColW, rowH);
                            if (block.TableBorderPreset == WriterTableBorderPreset.All)
                                gfx.DrawRectangle(pen, cellRect);
                            else if (block.TableBorderPreset == WriterTableBorderPreset.HeaderOnly && isHdr)
                                gfx.DrawLine(pen, cellRect.Left, cellRect.Bottom, cellRect.Right, cellRect.Bottom);
                            var cy = y + 5;
                            foreach (var ln in wrappedCells[c])
                            {
                                gfx.DrawString(ln, isHdr ? headerFont : cellFont, textBrush, new XPoint(cellRect.X + 6, cy), XStringFormats.TopLeft);
                                cy += cellLineH;
                            }
                        }
                        y += rowH;
                    }

                    y += 4;
                    for (var r = 0; r < block.TableRows.Count; r++)
                    {
                        var isHdr = block.TableHasHeaderRow && r == 0;
                        var prevPage = page;
                        EnsureSpace(28);
                        if (!ReferenceEquals(page, prevPage) && block.TableHasHeaderRow && r > 0)
                            DrawTableRow(0, isHdr: true);
                        DrawTableRow(r, isHdr);
                    }
                    y += 12;
                    continue;
                }

                var style = (block.Bold, block.Italic) switch
                {
                    (true, true) => XFontStyleEx.BoldItalic,
                    (true, false) => XFontStyleEx.Bold,
                    (false, true) => XFontStyleEx.Italic,
                    _ => XFontStyleEx.Regular
                };
                var font = new XFont(MapFamily(block.FontFamily), Math.Clamp(block.FontSize, 7, 64), style);
                var brush = new XSolidBrush(ParseColor(block.TextColorHex));
                var lineH = block.FontSize * Math.Clamp(model.LineSpacing, 1.1, 2.2);
                var indentPx = Math.Clamp(block.IndentLevel, 0, 3) * 18.0;

                y += block.SpacingBeforePt ?? block.Kind switch
                {
                    WriterBlockKind.Heading1 => 14,
                    WriterBlockKind.Heading2 => 11,
                    WriterBlockKind.Heading3 => 8,
                    _ => 0
                };

                var ox = CurrentOriginX();
                switch (block.Kind)
                {
                    case WriterBlockKind.BulletItem:
                        EnsureSpace(lineH);
                        ox = CurrentOriginX();
                        var bulletGlyph = block.IndentLevel switch { 1 => "◦", 2 => "▪", _ => "•" };
                        gfx.DrawString(bulletGlyph, font, brush, new XPoint(ox + indentPx + 10, y), XStringFormats.TopLeft);
                        if (block.HasRichRuns)
                            DrawRichRuns(block, ox + indentPx + 24, contentW - indentPx - 24, lineH);
                        else
                            DrawWrapped(block.Text, font, brush, ox + indentPx + 24, contentW - indentPx - 24, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        y += block.SpacingAfterPt ?? 3;
                        break;

                    case WriterBlockKind.NumberedItem:
                        numberedIndex++;
                        EnsureSpace(lineH);
                        ox = CurrentOriginX();
                        var marker = string.Create(CultureInfo.InvariantCulture, $"{numberedIndex}.");
                        gfx.DrawString(marker, font, brush, new XPoint(ox + indentPx + 6, y), XStringFormats.TopLeft);
                        if (block.HasRichRuns)
                            DrawRichRuns(block, ox + indentPx + 26, contentW - indentPx - 26, lineH);
                        else
                            DrawWrapped(block.Text, font, brush, ox + indentPx + 26, contentW - indentPx - 26, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        y += block.SpacingAfterPt ?? 3;
                        break;

                    case WriterBlockKind.Quote:
                        EnsureSpace(lineH);
                        ox = CurrentOriginX();
                        var quotePage = page;
                        var startY = y;
                        if (block.HasRichRuns)
                            DrawRichRuns(block, ox + indentPx + 18, contentW - indentPx - 18, lineH);
                        else
                            DrawWrapped(block.Text, font, brush, ox + indentPx + 18, contentW - indentPx - 18, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        var barTop = ReferenceEquals(page, quotePage) ? startY : marginTop;
                        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(99, 102, 241)), ox + indentPx + 4, barTop, 2.8, Math.Max(lineH, y - barTop));
                        y += block.SpacingAfterPt ?? 8;
                        break;

                    case WriterBlockKind.Callout:
                        var coFill = block.CalloutTone switch
                        {
                            "Tip" => XColor.FromArgb(236, 253, 245),
                            "Warning" => XColor.FromArgb(254, 243, 199),
                            "Sidebar" => XColor.FromArgb(241, 245, 249),
                            _ => XColor.FromArgb(239, 246, 255)
                        };
                        var coAccent = block.CalloutTone switch
                        {
                            "Tip" => XColor.FromArgb(16, 185, 129),
                            "Warning" => XColor.FromArgb(245, 158, 11),
                            "Sidebar" => XColor.FromArgb(100, 116, 139),
                            _ => XColor.FromArgb(59, 130, 246)
                        };
                        var coInnerW = Math.Max(60, contentW - indentPx - 24);
                        var coLines = WrapPlainLines(block.Text, font, coInnerW);
                        var coBoxH = Math.Max(lineH + 14, coLines.Count * lineH + 14);
                        EnsureSpace(coBoxH);
                        ox = CurrentOriginX();
                        // Draw background & accent bar BEHIND text (never overdrawing text!)
                        gfx.DrawRectangle(new XSolidBrush(coFill), ox + indentPx, y, contentW - indentPx, coBoxH);
                        gfx.DrawRectangle(new XSolidBrush(coAccent), ox + indentPx, y, 3.2, coBoxH);
                        var coSavedY = y;
                        y += 7;
                        if (block.HasRichRuns)
                            DrawRichRuns(block, ox + indentPx + 14, coInnerW, lineH);
                        else
                            DrawWrapped(block.Text, font, brush, ox + indentPx + 14, coInnerW, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        y = Math.Max(y + 7, coSavedY + coBoxH);
                        y += block.SpacingAfterPt ?? 8;
                        break;

                    default:
                        if (block.DropCap && !string.IsNullOrWhiteSpace(block.Text) && block.Text.Length > 1)
                        {
                            EnsureSpace(lineH * 2.5);
                            ox = CurrentOriginX();
                            var trimmed = block.Text.TrimStart();
                            var dcFont = new XFont(MapFamily(block.FontFamily), Math.Clamp(block.FontSize * 2.6, 22, 46), XFontStyleEx.Bold);
                            var dcLetter = trimmed[..1].ToUpperInvariant();
                            var dcW = gfx.MeasureString(dcLetter, dcFont).Width + 6;
                            gfx.DrawString(dcLetter, dcFont, brush, new XPoint(ox + indentPx, y - 2), XStringFormats.TopLeft);

                            // Indent only the first 2 lines around the Drop Cap, then flow full width!
                            var words = trimmed[1..].Split(' ');
                            var cur = string.Empty;
                            var lineIdx = 0;
                            foreach (var w in words)
                            {
                                var lineW = lineIdx < 2 ? Math.Max(40, contentW - indentPx - dcW) : contentW - indentPx;
                                var cand = string.IsNullOrEmpty(cur) ? w : $"{cur} {w}";
                                if (gfx.MeasureString(cand, font).Width > lineW && !string.IsNullOrEmpty(cur))
                                {
                                    EnsureSpace(lineH);
                                    DrawLineNumberIfEnabled(y);
                                    var lx = lineIdx < 2 ? ox + indentPx + dcW : ox + indentPx;
                                    DrawAlignedLine(cur, font, brush, lx, lineW, block.Alignment, block.Underline, block.Strikethrough, false);
                                    y += lineH;
                                    cur = w;
                                    lineIdx++;
                                }
                                else cur = cand;
                            }
                            if (!string.IsNullOrEmpty(cur))
                            {
                                EnsureSpace(lineH);
                                DrawLineNumberIfEnabled(y);
                                var lineW = lineIdx < 2 ? Math.Max(40, contentW - indentPx - dcW) : contentW - indentPx;
                                var lx = lineIdx < 2 ? ox + indentPx + dcW : ox + indentPx;
                                DrawAlignedLine(cur, font, brush, lx, lineW, block.Alignment, block.Underline, block.Strikethrough, true);
                                y += lineH;
                                lineIdx++;
                            }
                            if (lineIdx < 2) y += lineH * (2 - lineIdx);
                        }
                        else if (block.HasRichRuns)
                            DrawRichRuns(block, ox + indentPx, contentW - indentPx, lineH);
                        else
                            DrawWrapped(block.Text, font, brush, ox + indentPx, contentW - indentPx, lineH, block.Alignment, block.Underline, block.Strikethrough, block.FirstLineIndentPt, tabStops: block.TabStopsPt);
                        y += block.SpacingAfterPt ?? block.Kind switch
                        {
                            WriterBlockKind.Title => 4,
                            WriterBlockKind.Subtitle => 10,
                            WriterBlockKind.Heading1 => 6,
                            WriterBlockKind.Heading2 => 4,
                            _ => 8
                        };
                        break;
                }
            }

            // Force single-column flow for Footnotes & Endnotes
            if ((model.Footnotes.Count > 0 || model.Endnotes.Count > 0) && activeCol > 0)
                StartNewPage();
            columnCount = 1;
            activeCol = 0;
            contentW = fullContentW;

            // Footnotes block at end of document
            if (model.Footnotes.Count > 0)
            {
                EnsureSpace(28);
                y += 12;
                gfx.DrawLine(new XPen(XColor.FromArgb(203, 213, 225), 0.7), marginX, y, marginX + fullContentW * 0.35, y);
                y += 8;
                var fnFont = new XFont("FolioSans", 9.0, XFontStyleEx.Regular);
                var fnBrush = new XSolidBrush(XColor.FromArgb(71, 85, 105));
                foreach (var fn in model.Footnotes.OrderBy(f => f.Number))
                {
                    DrawWrapped(string.Create(CultureInfo.InvariantCulture, $"[{fn.Number}] {fn.Text}"), fnFont, fnBrush, marginX, fullContentW, 13, WriterAlignment.Left, false, false, countLineNumbers: false);
                }
            }

            // Endnotes section
            if (model.Endnotes.Count > 0)
            {
                EnsureSpace(42);
                y += 18;
                var enHdrFont = new XFont("FolioSans", 12.0, XFontStyleEx.Bold);
                gfx.DrawString("Endnotes", enHdrFont, new XSolidBrush(XColor.FromArgb(15, 23, 42)), new XPoint(marginX, y), XStringFormats.TopLeft);
                y += 18;
                var enFont = new XFont("FolioSans", 9.5, XFontStyleEx.Regular);
                var enBrush = new XSolidBrush(XColor.FromArgb(51, 65, 85));
                foreach (var en in model.Endnotes.OrderBy(e => e.Number))
                {
                    DrawWrapped(string.Create(CultureInfo.InvariantCulture, $"({ToRomanLower(en.Number)}) {en.Text}"), enFont, enBrush, marginX, fullContentW, 14, WriterAlignment.Left, false, false, countLineNumbers: false);
                }
            }

            }
            finally
            {
                gfx.Dispose();
            }

            // Background pass (PaperTint + Diagonal Watermark BEHIND content via Prepend)
            var hasWatermark = !string.IsNullOrWhiteSpace(model.WatermarkText);
            var hasTint = model.PaperTint != WriterPaperTint.White;
            if (hasTint || hasWatermark)
            {
                var wmFont = new XFont("FolioSans", 52, XFontStyleEx.Bold);
                var wmBrush = new XSolidBrush(XColor.FromArgb(26, 100, 116, 139));
                var tintColor = model.PaperTint switch
                {
                    WriterPaperTint.WarmCream => XColor.FromArgb(253, 251, 244),
                    WriterPaperTint.Sepia => XColor.FromArgb(245, 236, 217),
                    WriterPaperTint.DarkPaper => XColor.FromArgb(24, 28, 36),
                    _ => XColor.FromArgb(255, 255, 255)
                };
                for (var i = 0; i < doc.PageCount; i++)
                {
                    using var bg = XGraphics.FromPdfPage(doc.Pages[i], XGraphicsPdfPageOptions.Prepend);
                    if (hasTint)
                        bg.DrawRectangle(new XSolidBrush(tintColor), 0, 0, pageW, pageH);
                    if (hasWatermark)
                    {
                        var st = bg.Save();
                        bg.TranslateTransform(pageW / 2.0, pageH / 2.0);
                        bg.RotateTransform(-38);
                        bg.DrawString(model.WatermarkText.Trim(), wmFont, wmBrush, new XRect(-pageW / 2.0, -40, pageW, 80), XStringFormats.Center);
                        bg.Restore(st);
                    }
                }
            }

            // Running header, footer, page numbering & page border
            var hasHeader = !string.IsNullOrWhiteSpace(model.HeaderText);
            var hasFooterText = !string.IsNullOrWhiteSpace(model.FooterText);
            var showNums = model.ShowPageNumbers;
            if (hasHeader || hasFooterText || showNums || model.ShowPageBorder)
            {
                var metaFont = new XFont("FolioSans", 8.5, XFontStyleEx.Regular);
                var metaBrush = new XSolidBrush(XColor.FromArgb(148, 163, 184));
                var rulePen = new XPen(XColor.FromArgb(226, 232, 240), 0.5);
                var borderPen = new XPen(XColor.FromArgb(148, 163, 184), 0.9);
                for (var i = 0; i < doc.PageCount; i++)
                {
                    using var fg = XGraphics.FromPdfPage(doc.Pages[i], XGraphicsPdfPageOptions.Append);
                    var suppressChrome = model.DifferentFirstPageHeader && i == 0;
                    if (model.ShowPageBorder)
                        fg.DrawRectangle(borderPen, 24, 24, pageW - 48, pageH - 48);
                    if (hasHeader && !suppressChrome)
                    {
                        fg.DrawString(model.HeaderText, metaFont, metaBrush, new XRect(marginX, 22, fullContentW, 16), XStringFormats.CenterRight);
                        fg.DrawLine(rulePen, marginX, 40, pageW - marginX, 40);
                    }
                    if ((hasFooterText || showNums) && !suppressChrome)
                    {
                        fg.DrawLine(rulePen, marginX, pageH - 42, pageW - marginX, pageH - 42);
                        if (hasFooterText)
                            fg.DrawString(model.FooterText, metaFont, metaBrush, new XRect(marginX, pageH - 36, fullContentW, 18), showNums ? XStringFormats.CenterLeft : XStringFormats.Center);
                        if (showNums)
                        {
                            var label = string.Create(CultureInfo.InvariantCulture, $"Page {i + 1} of {doc.PageCount}");
                            fg.DrawString(label, metaFont, metaBrush, new XRect(marginX, pageH - 36, fullContentW, 18), hasFooterText ? XStringFormats.CenterRight : XStringFormats.Center);
                        }
                    }
                }
            }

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

    private static string ToRomanLower(int n)
    {
        (int Val, string Sym)[] map = [(100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")];
        var sb = new System.Text.StringBuilder();
        foreach (var (v, s) in map) { while (n >= v) { sb.Append(s); n -= v; } }
        return sb.Length > 0 ? sb.ToString() : n.ToString(CultureInfo.InvariantCulture);
    }

    private static string MapFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return "FolioSans";
        if (family.Contains("Consola", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Mono", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Courier", StringComparison.OrdinalIgnoreCase))
            return "FolioMono";
        if (family.Contains("Georgia", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Times", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Serif", StringComparison.OrdinalIgnoreCase))
            return "FolioSerif";
        return "FolioSans";
    }

    private static XColor ParseColor(string? hex)
    {
        var clean = (hex ?? "111827").Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return XColor.FromArgb(r, g, b);
        }
        return XColor.FromArgb(17, 24, 39);
    }

    private sealed class WriterFontResolver : IFontResolver
    {
        public static void EnsureRegistered()
        {
            lock (SystemFontLocator.GlobalResolverLock)
            {
                GlobalFontSettings.FontResolver ??= new WriterFontResolver();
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
