using System.Globalization;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Writer.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Writer.Core.IO;

/// <summary>
/// Converts Word (.docx) documents into styled A4 PDFs using PDFsharp (MIT).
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
            var contentW = pageW - marginX * 2;

            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            var gfx = XGraphics.FromPdfPage(page);
            try
            {
            var y = marginTop;

            void EnsureSpace(double needed)
            {
                if (y + needed <= pageH - marginBottom) return;
                gfx.Dispose();
                page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);
                gfx = XGraphics.FromPdfPage(page);
                y = marginTop;
            }

            void DrawAlignedLine(string line, XFont font, XBrush brush, double x, double maxW, WriterAlignment align, bool underline, bool strike)
            {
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

            void DrawWrapped(string text, XFont font, XBrush brush, double x, double maxW, double lineH, WriterAlignment align, bool underline, bool strike)
            {
                var paragraphs = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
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
                    foreach (var word in words)
                    {
                        var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                        if (gfx.MeasureString(candidate, font).Width > maxW && !string.IsNullOrEmpty(current))
                        {
                            EnsureSpace(lineH);
                            DrawAlignedLine(current, font, brush, x, maxW, align, underline, strike);
                            y += lineH;
                            current = word;
                        }
                        else
                        {
                            current = candidate;
                        }
                    }

                    if (!string.IsNullOrEmpty(current))
                    {
                        EnsureSpace(lineH);
                        DrawAlignedLine(current, font, brush, x, maxW, align, underline, strike);
                        y += lineH;
                    }
                }
            }

            var numberedIndex = 0;
            foreach (var block in model.Blocks)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (block.Kind != WriterBlockKind.NumberedItem)
                    numberedIndex = 0;

                if (block.Kind == WriterBlockKind.Image && block.ImageBytes is { Length: > 0 })
                {
                    try
                    {
                        using var ms = new MemoryStream(block.ImageBytes);
                        using var xImg = XImage.FromStream(ms);
                        var aspect = xImg.PixelHeight > 0 ? xImg.PixelWidth / (double)xImg.PixelHeight : 1.6;
                        var drawW = Math.Min(contentW, 420.0);
                        var drawH = Math.Min(drawW / aspect, 360.0);
                        drawW = drawH * aspect;
                        EnsureSpace(drawH + 14);
                        gfx.DrawImage(xImg, marginX + (contentW - drawW) / 2.0, y + 4, drawW, drawH);
                        y += drawH + 14;
                    }
                    catch { /* ignore corrupt image bytes */ }
                    continue;
                }

                if (block.Kind == WriterBlockKind.Divider)
                {
                    EnsureSpace(18);
                    y += 8;
                    gfx.DrawLine(new XPen(XColor.FromArgb(203, 213, 225), 0.9), marginX, y, pageW - marginX, y);
                    y += 12;
                    continue;
                }

                if (block.Kind == WriterBlockKind.Table)
                {
                    if (block.TableRows.Count == 0) continue;
                    var cols = Math.Max(1, block.TableRows.Max(r => r.Count));
                    var colW = contentW / cols;
                    const double rowH = 22;
                    var pen = new XPen(XColor.FromArgb(203, 213, 225), 0.6);
                    var headerBrush = new XSolidBrush(XColor.FromArgb(241, 245, 249));
                    var textBrush = new XSolidBrush(ParseColor(block.TextColorHex));
                    var fontFamily = MapFamily(block.FontFamily);
                    var headerFont = new XFont(fontFamily, Math.Clamp(block.FontSize - 0.5, 8, 16), XFontStyleEx.Bold);
                    var cellFont = new XFont(fontFamily, Math.Clamp(block.FontSize - 0.5, 8, 16), XFontStyleEx.Regular);

                    y += 4;
                    for (var r = 0; r < block.TableRows.Count; r++)
                    {
                        EnsureSpace(rowH);
                        if (r == 0)
                            gfx.DrawRectangle(headerBrush, marginX, y, contentW, rowH);
                        for (var c = 0; c < cols; c++)
                        {
                            var cellRect = new XRect(marginX + c * colW, y, colW, rowH);
                            gfx.DrawRectangle(pen, cellRect);
                            var cell = c < block.TableRows[r].Count ? block.TableRows[r][c] : string.Empty;
                            var st = gfx.Save();
                            gfx.IntersectClip(new XRect(cellRect.X + 4, cellRect.Y, Math.Max(4, colW - 8), rowH));
                            gfx.DrawString(cell, r == 0 ? headerFont : cellFont, textBrush,
                                new XRect(marginX + c * colW + 6, y, Math.Max(4, colW - 12), rowH), XStringFormats.CenterLeft);
                            gfx.Restore(st);
                        }
                        y += rowH;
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

                y += block.Kind switch
                {
                    WriterBlockKind.Heading1 => 14,
                    WriterBlockKind.Heading2 => 11,
                    WriterBlockKind.Heading3 => 8,
                    _ => 0
                };

                switch (block.Kind)
                {
                    case WriterBlockKind.BulletItem:
                        EnsureSpace(lineH);
                        gfx.DrawString("•", font, brush, new XPoint(marginX + 10, y), XStringFormats.TopLeft);
                        DrawWrapped(block.Text, font, brush, marginX + 24, contentW - 24, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        y += 3;
                        break;

                    case WriterBlockKind.NumberedItem:
                        numberedIndex++;
                        EnsureSpace(lineH);
                        var marker = string.Create(CultureInfo.InvariantCulture, $"{numberedIndex}.");
                        gfx.DrawString(marker, font, brush, new XPoint(marginX + 6, y), XStringFormats.TopLeft);
                        DrawWrapped(block.Text, font, brush, marginX + 26, contentW - 26, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        y += 3;
                        break;

                    case WriterBlockKind.Quote:
                        EnsureSpace(lineH);
                        var quotePage = page;
                        var startY = y;
                        DrawWrapped(block.Text, font, brush, marginX + 18, contentW - 18, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        var barTop = ReferenceEquals(page, quotePage) ? startY : marginTop;
                        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(99, 102, 241)), marginX + 4, barTop, 2.8, Math.Max(lineH, y - barTop));
                        y += 8;
                        break;

                    default:
                        if (block.HasRichRuns)
                        {
                            // Render mixed inline-styled runs on shared wrapped lines
                            var curX = marginX;
                            var fam = MapFamily(block.FontFamily);
                            var fSize = Math.Clamp(block.FontSize, 7, 64);
                            EnsureSpace(lineH);
                            foreach (var ir in block.Runs)
                            {
                                var rStyle = (ir.Bold, ir.Italic) switch
                                {
                                    (true, true) => XFontStyleEx.BoldItalic,
                                    (true, false) => XFontStyleEx.Bold,
                                    (false, true) => XFontStyleEx.Italic,
                                    _ => XFontStyleEx.Regular
                                };
                                var rFont = new XFont(fam, fSize, rStyle);
                                var rColor = ParseColor(ir.TextColorHex ?? block.TextColorHex);
                                var rBrush = new XSolidBrush(rColor);
                                var hlBrush = !string.IsNullOrWhiteSpace(ir.HighlightHex) ? new XSolidBrush(ParseColor(ir.HighlightHex)) : null;

                                var parts = ir.Text.Split(' ');
                                for (var pi = 0; pi < parts.Length; pi++)
                                {
                                    var token = pi < parts.Length - 1 ? parts[pi] + " " : parts[pi];
                                    if (token.Length == 0) continue;
                                    var sz = gfx.MeasureString(token, rFont);
                                    if (curX > marginX && curX + sz.Width > marginX + contentW)
                                    {
                                        y += lineH;
                                        EnsureSpace(lineH);
                                        curX = marginX;
                                    }
                                    if (hlBrush is not null)
                                        gfx.DrawRectangle(hlBrush, curX, y, sz.Width, sz.Height);
                                    gfx.DrawString(token, rFont, rBrush, new XPoint(curX, y), XStringFormats.TopLeft);
                                    if (ir.Underline)
                                        gfx.DrawLine(new XPen(rColor, Math.Max(0.6, fSize * 0.06)), curX, y + sz.Height * 0.88, curX + sz.Width, y + sz.Height * 0.88);
                                    if (ir.Strikethrough)
                                        gfx.DrawLine(new XPen(rColor, Math.Max(0.6, fSize * 0.06)), curX, y + sz.Height * 0.50, curX + sz.Width, y + sz.Height * 0.50);
                                    curX += sz.Width;
                                }
                            }
                            y += lineH;
                        }
                        else
                        {
                            DrawWrapped(block.Text, font, brush, marginX, contentW, lineH, block.Alignment, block.Underline, block.Strikethrough);
                        }
                        y += block.Kind switch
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

            }
            finally
            {
                gfx.Dispose();
            }

            // Running header, footer, and page numbering
            var hasHeader = !string.IsNullOrWhiteSpace(model.HeaderText);
            var hasFooterText = !string.IsNullOrWhiteSpace(model.FooterText);
            var showNums = model.ShowPageNumbers && (doc.PageCount > 1 || hasFooterText || hasHeader);
            if (hasHeader || hasFooterText || showNums)
            {
                var metaFont = new XFont("FolioSans", 8.5, XFontStyleEx.Regular);
                var metaBrush = new XSolidBrush(XColor.FromArgb(148, 163, 184));
                var rulePen = new XPen(XColor.FromArgb(226, 232, 240), 0.5);
                for (var i = 0; i < doc.PageCount; i++)
                {
                    using var fg = XGraphics.FromPdfPage(doc.Pages[i], XGraphicsPdfPageOptions.Append);
                    if (hasHeader)
                    {
                        fg.DrawString(model.HeaderText, metaFont, metaBrush, new XRect(marginX, 22, contentW, 16), XStringFormats.CenterRight);
                        fg.DrawLine(rulePen, marginX, 40, pageW - marginX, 40);
                    }
                    if (hasFooterText || showNums)
                    {
                        fg.DrawLine(rulePen, marginX, pageH - 42, pageW - marginX, pageH - 42);
                        if (hasFooterText)
                            fg.DrawString(model.FooterText, metaFont, metaBrush, new XRect(marginX, pageH - 36, contentW, 18), showNums ? XStringFormats.CenterLeft : XStringFormats.Center);
                        if (showNums)
                        {
                            var label = string.Create(CultureInfo.InvariantCulture, $"Page {i + 1} of {doc.PageCount}");
                            fg.DrawString(label, metaFont, metaBrush, new XRect(marginX, pageH - 36, contentW, 18), hasFooterText ? XStringFormats.CenterRight : XStringFormats.Center);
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
