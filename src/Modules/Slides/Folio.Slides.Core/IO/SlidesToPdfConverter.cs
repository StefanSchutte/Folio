using System.Globalization;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Slides.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Slides.Core.IO;

/// <summary>
/// Converts 16:9 PowerPoint (.pptx) decks into crisp widescreen PDF handouts via PDFsharp (MIT).
/// </summary>
public sealed class SlidesToPdfConverter : IDocumentConverter
{
    public string SourceExtension => ".pptx";
    public string TargetExtension => ".pdf";
    public string DisplayName => "Presentation (.pptx) to PDF";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var deck = PptxSerializer.Load(request.SourcePath);
            ExportToPdf(deck, deck.Title, request.DestinationPath, cancellationToken);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportToPdf(SlideDeckModel deck, string title, string destinationPath, CancellationToken cancellationToken = default)
    {
        SlidesFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = title;
            doc.Info.Creator = "Folio Slides";

            const double pageW = 960;
            const double pageH = 540;

            for (var sIdx = 0; sIdx < deck.Slides.Count; sIdx++)
            {
                var slide = deck.Slides[sIdx];
                cancellationToken.ThrowIfCancellationRequested();
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);

                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(new XSolidBrush(ParseColor(slide.BackgroundHex)), 0, 0, pageW, pageH);

                foreach (var el in slide.Elements)
                {
                    var rx = el.X * pageW;
                    var ry = el.Y * pageH;
                    var rw = el.Width * pageW;
                    var rh = el.Height * pageH;
                    var rect = new XRect(rx, ry, rw, rh);
                    var rotState = Math.Abs(el.RotationDegrees) > 0.01 ? gfx.Save() : null;
                    if (rotState is not null)
                        gfx.RotateAtTransform(el.RotationDegrees, new XPoint(rx + rw / 2, ry + rh / 2));

                    if (el.Kind == SlideElementKind.Image && el.ImageBytes is { Length: > 0 })
                    {
                        try
                        {
                            using var ms = new MemoryStream(el.ImageBytes);
                            using var xImg = XImage.FromStream(ms);
                            gfx.DrawImage(xImg, rect);
                        }
                        catch { /* ignore corrupt bytes */ }
                        if (rotState is not null) gfx.Restore(rotState);
                        continue;
                    }

                    if (el.Kind == SlideElementKind.Chart && el.ChartData.Count > 0)
                    {
                        DrawChart(gfx, el, rect);
                        if (rotState is not null) gfx.Restore(rotState);
                        continue;
                    }

                    if (el.Kind == SlideElementKind.Table && el.TableRows.Count > 0)
                    {
                        var cols = Math.Max(1, el.TableRows.Max(r => r.Count));
                        var cw = rw / cols;
                        var ch = rh / el.TableRows.Count;
                        var hdrBrush = new XSolidBrush(ParseColor(el.StrokeColorHex ?? "#334155"));
                        var bodyBrush = new XSolidBrush(ParseColor(el.FillColorHex ?? "#1E293B"));
                        var borderPen = new XPen(ParseColor(el.StrokeColorHex ?? "#475569"), 0.8);
                        var txtBrush = new XSolidBrush(ParseColor(el.TextColorHex ?? "#F8FAFC"));
                        var hdrFont = new XFont("FolioSans", Math.Clamp(el.FontSize, 9, 24), XFontStyleEx.Bold);
                        var cellFont = new XFont("FolioSans", Math.Clamp(el.FontSize, 9, 24), XFontStyleEx.Regular);
                        for (var r = 0; r < el.TableRows.Count; r++)
                        {
                            for (var c = 0; c < cols; c++)
                            {
                                var cellRect = new XRect(rx + c * cw, ry + r * ch, cw, ch);
                                gfx.DrawRectangle(borderPen, r == 0 ? hdrBrush : bodyBrush, cellRect);
                                var txt = c < el.TableRows[r].Count ? el.TableRows[r][c] : string.Empty;
                                gfx.DrawString(txt, r == 0 ? hdrFont : cellFont, txtBrush, new XRect(cellRect.X + 6, cellRect.Y, Math.Max(4, cw - 12), ch), XStringFormats.CenterLeft);
                            }
                        }
                        if (rotState is not null) gfx.Restore(rotState);
                        continue;
                    }

                    var alpha = Math.Clamp(el.Opacity, 0.05, 1.0);
                    var fill = !string.IsNullOrWhiteSpace(el.FillColorHex) ? new XSolidBrush(ParseColor(el.FillColorHex, alpha)) : null;
                    var pen = !string.IsNullOrWhiteSpace(el.StrokeColorHex) ? new XPen(ParseColor(el.StrokeColorHex, alpha), 1.6) : null;

                    if (el.Kind == SlideElementKind.Line)
                    {
                        var lpen = pen ?? new XPen(ParseColor(el.FillColorHex ?? "#2DD4BF", alpha), 2.4);
                        gfx.DrawLine(lpen, new XPoint(rx, ry + rh / 2), new XPoint(rx + rw, ry + rh / 2));
                    }
                    else if (el.Kind == SlideElementKind.Arrow)
                    {
                        var apen = pen ?? new XPen(ParseColor(el.FillColorHex ?? "#2DD4BF", alpha), 2.4);
                        var ab = new XSolidBrush(apen.Color);
                        var cy = ry + rh / 2;
                        gfx.DrawLine(apen, new XPoint(rx, cy), new XPoint(rx + rw - 10, cy));
                        gfx.DrawPolygon(ab, [new XPoint(rx + rw, cy), new XPoint(rx + rw - 14, cy - 7), new XPoint(rx + rw - 14, cy + 7)], XFillMode.Winding);
                    }
                    else if (el.Kind == SlideElementKind.Triangle)
                    {
                        XPoint[] pts = [new(rx + rw / 2, ry), new(rx + rw, ry + rh), new(rx, ry + rh)];
                        if (fill is not null && pen is not null) gfx.DrawPolygon(pen, fill, pts, XFillMode.Winding);
                        else if (fill is not null) gfx.DrawPolygon(fill, pts, XFillMode.Winding);
                        else if (pen is not null) gfx.DrawPolygon(pen, pts);
                    }
                    else if (el.Kind == SlideElementKind.Ellipse)
                    {
                        if (fill is not null && pen is not null) gfx.DrawEllipse(pen, fill, rect);
                        else if (fill is not null) gfx.DrawEllipse(fill, rect);
                        else if (pen is not null) gfx.DrawEllipse(pen, rect);
                    }
                    else if (fill is not null || pen is not null)
                    {
                        var d = Math.Min(el.CornerRadius * 2, Math.Min(rw, rh));
                        if (fill is not null && pen is not null) gfx.DrawRoundedRectangle(pen, fill, rx, ry, rw, rh, d, d);
                        else if (fill is not null) gfx.DrawRoundedRectangle(fill, rx, ry, rw, rh, d, d);
                        else if (pen is not null) gfx.DrawRoundedRectangle(pen, rx, ry, rw, rh, d, d);
                    }

                    if (!string.IsNullOrWhiteSpace(el.Text))
                    {
                        var style = (el.Bold, el.Italic) switch
                        {
                            (true, true) => XFontStyleEx.BoldItalic,
                            (true, false) => XFontStyleEx.Bold,
                            (false, true) => XFontStyleEx.Italic,
                            _ => XFontStyleEx.Regular
                        };
                        if (el.Underline) style |= XFontStyleEx.Underline;
                        var font = new XFont("FolioSans", Math.Clamp(el.FontSize, 8, 96), style);
                        var brush = new XSolidBrush(ParseColor(el.TextColorHex, alpha));
                        DrawWrapped(gfx, el.Text, font, brush, new XRect(rx + 8, ry + 6, Math.Max(10, rw - 16), Math.Max(10, rh - 12)), el.Alignment, el.Kind != SlideElementKind.Text);
                    }

                    if (rotState is not null) gfx.Restore(rotState);
                }

                // Slide footer & slide numbers
                if (deck.ShowSlideNumbers || !string.IsNullOrWhiteSpace(deck.FooterText))
                {
                    var fFont = new XFont("FolioSans", 10, XFontStyleEx.Regular);
                    var fBrush = new XSolidBrush(XColor.FromArgb(165, 148, 163, 184));
                    if (!string.IsNullOrWhiteSpace(deck.FooterText))
                        gfx.DrawString(deck.FooterText, fFont, fBrush, new XRect(24, pageH - 26, pageW - 100, 18), XStringFormats.CenterLeft);
                    if (deck.ShowSlideNumbers)
                        gfx.DrawString(string.Create(CultureInfo.InvariantCulture, $"{sIdx + 1} / {deck.Slides.Count}"), fFont, fBrush, new XRect(pageW - 90, pageH - 26, 66, 18), XStringFormats.CenterRight);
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

    private static void DrawWrapped(XGraphics gfx, string text, XFont font, XBrush brush, XRect box, SlideAlignment align, bool centerVertically)
    {
        var lines = new List<string>();
        foreach (var para in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var words = para.Split(' ');
            var cur = string.Empty;
            foreach (var w in words)
            {
                var cand = string.IsNullOrEmpty(cur) ? w : $"{cur} {w}";
                if (gfx.MeasureString(cand, font).Width > box.Width && !string.IsNullOrEmpty(cur))
                {
                    lines.Add(cur);
                    cur = w;
                }
                else cur = cand;
            }
            lines.Add(cur);
        }

        var lineH = font.Size * 1.28;
        var totalH = lines.Count * lineH;
        var y = centerVertically ? box.Y + Math.Max(0, (box.Height - totalH) / 2) : box.Y;
        var clipState = gfx.Save();
        gfx.IntersectClip(box);
        foreach (var line in lines)
        {
            var sz = gfx.MeasureString(line, font);
            var x = align switch
            {
                SlideAlignment.Center => box.X + Math.Max(0, (box.Width - sz.Width) / 2),
                SlideAlignment.Right => box.X + Math.Max(0, box.Width - sz.Width),
                _ => box.X
            };
            gfx.DrawString(line, font, brush, new XPoint(x, y), XStringFormats.TopLeft);
            y += lineH;
        }
        gfx.Restore(clipState);
    }

    private static void DrawChart(XGraphics gfx, SlideElement el, XRect rect)
    {
        gfx.DrawRoundedRectangle(
            new XPen(ParseColor(el.StrokeColorHex ?? "#334155"), 1.0),
            new XSolidBrush(ParseColor(el.FillColorHex ?? "#1E293B")),
            rect.X, rect.Y, rect.Width, rect.Height, 12, 12);

        var titleFont = new XFont("FolioSans", 13, XFontStyleEx.Bold);
        var labelFont = new XFont("FolioSans", 10, XFontStyleEx.Regular);
        var txtBrush = new XSolidBrush(ParseColor(el.TextColorHex ?? "#F8FAFC"));

        var topOffset = 14.0;
        if (!string.IsNullOrWhiteSpace(el.Text))
        {
            gfx.DrawString(el.Text, titleFont, txtBrush, new XRect(rect.X + 14, rect.Y + 10, rect.Width - 28, 22), XStringFormats.TopLeft);
            topOffset = 36.0;
        }

        var plot = new XRect(rect.X + 20, rect.Y + topOffset, Math.Max(20, rect.Width - 40), Math.Max(20, rect.Height - topOffset - 32));
        var maxVal = Math.Max(1.0, el.ChartData.Max(d => Math.Abs(d.Value)));
        var slotW = plot.Width / el.ChartData.Count;
        var barW = Math.Max(12, slotW * 0.56);

        for (var i = 0; i < el.ChartData.Count; i++)
        {
            var item = el.ChartData[i];
            var barH = Math.Max(4, (Math.Max(0, item.Value) / maxVal) * (plot.Height - 16));
            var bx = plot.X + i * slotW + (slotW - barW) / 2;
            var by = plot.Bottom - barH;
            gfx.DrawRoundedRectangle(new XSolidBrush(ParseColor(item.ColorHex)), bx, by, barW, barH, 6, 6);
            gfx.DrawString(item.Value.ToString("0.#", CultureInfo.InvariantCulture), labelFont, txtBrush, new XRect(bx - 10, by - 16, barW + 20, 14), XStringFormats.Center);
            gfx.DrawString(item.Label, labelFont, txtBrush, new XRect(plot.X + i * slotW, plot.Bottom + 4, slotW, 18), XStringFormats.Center);
        }
    }

    private static XColor ParseColor(string? hex, double opacity = 1.0)
    {
        var a = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        var clean = (hex ?? "0F172A").Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return XColor.FromArgb(a, r, g, b);
        return XColor.FromArgb(a, 15, 23, 42);
    }

    private sealed class SlidesFontResolver : IFontResolver
    {
        public static void EnsureRegistered()
        {
            lock (SystemFontLocator.GlobalResolverLock)
            {
                GlobalFontSettings.FontResolver ??= new SlidesFontResolver();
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
