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
                RenderSlideToCanvas(gfx, deck, slide, sIdx, pageW, pageH);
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

    /// <summary>
    /// Exports 4 slides per A4 landscape page with speaker notes lines for printable handouts.
    /// </summary>
    public static void ExportHandoutsToPdf(SlideDeckModel deck, string title, string destinationPath, CancellationToken cancellationToken = default)
    {
        SlidesFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = $"{title} — Handouts";
            doc.Info.Creator = "Folio Slides";

            const double pageW = 842; // A4 landscape pt
            const double pageH = 595;
            const double margin = 32;
            const double headerH = 26;
            const double colGap = 24;
            const double rowGap = 20;
            var cellW = (pageW - margin * 2 - colGap) / 2.0;
            var cellH = (pageH - margin * 2 - headerH - rowGap) / 2.0;
            var slideW = cellW;
            var slideH = slideW * 9.0 / 16.0;
            if (slideH > cellH * 0.72)
            {
                slideH = cellH * 0.72;
                slideW = slideH * 16.0 / 9.0;
            }

            var hdrFont = new XFont("FolioSans", 11, XFontStyleEx.Bold);
            var subFont = new XFont("FolioSans", 8.5, XFontStyleEx.Regular);
            var noteFont = new XFont("FolioSans", 8, XFontStyleEx.Regular);
            var darkBrush = new XSolidBrush(XColor.FromArgb(15, 23, 42));
            var mutedBrush = new XSolidBrush(XColor.FromArgb(100, 116, 139));
            var borderPen = new XPen(XColor.FromArgb(203, 213, 225), 0.75);
            var linePen = new XPen(XColor.FromArgb(226, 232, 240), 0.5);

            var totalPages = Math.Max(1, (int)Math.Ceiling(deck.Slides.Count / 4.0));
            for (var p = 0; p < totalPages; p++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);

                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(XBrushes.White, 0, 0, pageW, pageH);
                gfx.DrawString(title, hdrFont, darkBrush, new XRect(margin, margin - 6, pageW - 140, 18), XStringFormats.CenterLeft);
                gfx.DrawString(string.Create(CultureInfo.InvariantCulture, $"Handout {p + 1} / {totalPages}"), subFont, mutedBrush, new XRect(pageW - margin - 120, margin - 6, 120, 18), XStringFormats.CenterRight);

                for (var slot = 0; slot < 4; slot++)
                {
                    var sIdx = p * 4 + slot;
                    if (sIdx >= deck.Slides.Count) break;
                    var slide = deck.Slides[sIdx];
                    var col = slot % 2;
                    var row = slot / 2;
                    var cx = margin + col * (cellW + colGap);
                    var cy = margin + headerH + row * (cellH + rowGap);

                    // Render slide miniature scaled from 960x540
                    var state = gfx.Save();
                    gfx.IntersectClip(new XRect(cx, cy, slideW, slideH));
                    gfx.TranslateTransform(cx, cy);
                    gfx.ScaleTransform(slideW / 960.0, slideH / 540.0);
                    RenderSlideToCanvas(gfx, deck, slide, sIdx, 960, 540);
                    gfx.Restore(state);
                    gfx.DrawRectangle(borderPen, new XRect(cx, cy, slideW, slideH));

                    // Slide caption + notes area below miniature
                    var captionY = cy + slideH + 4;
                    var timing = slide.RehearsedSeconds >= 0.5
                        ? string.Create(CultureInfo.InvariantCulture, $"  ·  {TimeSpan.FromSeconds(slide.RehearsedSeconds):m\\:ss}")
                        : string.Empty;
                    gfx.DrawString(string.Create(CultureInfo.InvariantCulture, $"Slide {sIdx + 1}{timing}"), subFont, darkBrush, new XRect(cx, captionY, cellW, 12), XStringFormats.TopLeft);

                    var notesY = captionY + 14;
                    var notesH = Math.Max(14, cy + cellH - notesY);
                    if (!string.IsNullOrWhiteSpace(slide.Notes))
                    {
                        DrawWrapped(gfx, slide.Notes, noteFont, mutedBrush, new XRect(cx, notesY, cellW, notesH), SlideAlignment.Left, centerVertically: false);
                    }
                    else
                    {
                        for (var ly = notesY + 10; ly < cy + cellH - 2; ly += 13)
                            gfx.DrawLine(linePen, cx, ly, cx + cellW, ly);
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

    private static string ResolvePdfFontFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return "FolioSans";
        if (family.Contains("Georgia", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Times", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Garamond", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Palatino", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Serif", StringComparison.OrdinalIgnoreCase))
            return "FolioSerif";
        if (family.Contains("Consolas", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Cascadia", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Courier", StringComparison.OrdinalIgnoreCase) ||
            family.Contains("Mono", StringComparison.OrdinalIgnoreCase))
            return "FolioMono";
        return "FolioSans";
    }

    private static void RenderSlideToCanvas(XGraphics gfx, SlideDeckModel deck, SlidePage slide, int sIdx, double pageW, double pageH)
    {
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

            if (el.Kind == SlideElementKind.Chart && (el.ChartData.Count > 0 || el.ChartSeries.Count > 0))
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
                var tblFam = ResolvePdfFontFamily(el.FontFamily);
                var hdrFont = new XFont(tblFam, Math.Clamp(el.FontSize, 9, 24), XFontStyleEx.Bold);
                var cellFont = new XFont(tblFam, Math.Clamp(el.FontSize, 9, 24), XFontStyleEx.Regular);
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
            else if (el.Kind == SlideElementKind.Callout)
            {
                var bodyH = rh * 0.80;
                var d = Math.Min(el.CornerRadius * 2, Math.Min(rw, bodyH));
                if (fill is not null && pen is not null) gfx.DrawRoundedRectangle(pen, fill, rx, ry, rw, bodyH, d, d);
                else if (fill is not null) gfx.DrawRoundedRectangle(fill, rx, ry, rw, bodyH, d, d);
                else if (pen is not null) gfx.DrawRoundedRectangle(pen, rx, ry, rw, bodyH, d, d);

                XPoint[] tail = [new(rx + rw * 0.22, ry + bodyH - 1), new(rx + rw * 0.14, ry + rh), new(rx + rw * 0.36, ry + bodyH - 1)];
                if (fill is not null && pen is not null) gfx.DrawPolygon(pen, fill, tail, XFillMode.Winding);
                else if (fill is not null) gfx.DrawPolygon(fill, tail, XFillMode.Winding);
                else if (pen is not null) gfx.DrawPolygon(pen, tail);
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

            if (!string.IsNullOrWhiteSpace(el.Text) || el.RichRuns.Count > 0)
            {
                var textH = el.Kind == SlideElementKind.Callout ? rh * 0.80 : rh;
                var box = new XRect(rx + 8, ry + 6, Math.Max(10, rw - 16), Math.Max(10, textH - 12));
                var fam = ResolvePdfFontFamily(el.FontFamily);
                var size = Math.Clamp(el.FontSize, 8, 96);
                DrawRichParagraphs(gfx, el, fam, size, alpha, box, el.Kind != SlideElementKind.Text);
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

    private static void DrawRichParagraphs(XGraphics gfx, SlideElement el, string fam, double fontSize, double alpha, XRect box, bool centerVertically)
    {
        var paragraphs = SlideRichTextParser.GetParagraphs(el);
        var wrappedLines = new List<List<(string Word, XFont Font, XBrush Brush, double Width)>>();
        var lineH = fontSize * 1.28;

        foreach (var para in paragraphs)
        {
            var curLine = new List<(string Word, XFont Font, XBrush Brush, double Width)>();
            double curW = 0;
            foreach (var run in para)
            {
                var st = (run.Bold, run.Italic) switch
                {
                    (true, true) => XFontStyleEx.BoldItalic,
                    (true, false) => XFontStyleEx.Bold,
                    (false, true) => XFontStyleEx.Italic,
                    _ => XFontStyleEx.Regular
                };
                if (run.Underline || !string.IsNullOrEmpty(run.HyperlinkUrl)) st |= XFontStyleEx.Underline;
                var font = new XFont(fam, fontSize, st);
                var hex = !string.IsNullOrEmpty(run.HyperlinkUrl) ? (run.ColorHex ?? "#38BDF8") : (run.ColorHex ?? el.TextColorHex);
                var brush = new XSolidBrush(ParseColor(hex, alpha));

                var tokens = run.Text.Split(' ');
                for (var t = 0; t < tokens.Length; t++)
                {
                    var piece = t < tokens.Length - 1 ? tokens[t] + " " : tokens[t];
                    if (piece.Length == 0) continue;
                    var w = gfx.MeasureString(piece, font).Width;
                    if (curW + w > box.Width && curLine.Count > 0)
                    {
                        wrappedLines.Add(curLine);
                        curLine = [];
                        curW = 0;
                    }
                    curLine.Add((piece, font, brush, w));
                    curW += w;
                }
            }
            wrappedLines.Add(curLine);
        }

        var totalH = wrappedLines.Count * lineH;
        var y = centerVertically ? box.Y + Math.Max(0, (box.Height - totalH) / 2) : box.Y;
        var clipState = gfx.Save();
        gfx.IntersectClip(box);
        foreach (var line in wrappedLines)
        {
            var lineW = line.Sum(s => s.Width);
            var x = el.Alignment switch
            {
                SlideAlignment.Center => box.X + Math.Max(0, (box.Width - lineW) / 2),
                SlideAlignment.Right => box.X + Math.Max(0, box.Width - lineW),
                _ => box.X
            };
            foreach (var seg in line)
            {
                gfx.DrawString(seg.Word, seg.Font, seg.Brush, new XPoint(x, y), XStringFormats.TopLeft);
                x += seg.Width;
            }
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

        var fam = ResolvePdfFontFamily(el.FontFamily);
        var titleFont = new XFont(fam, 13, XFontStyleEx.Bold);
        var labelFont = new XFont(fam, 10, XFontStyleEx.Regular);
        var txtBrush = new XSolidBrush(ParseColor(el.TextColorHex ?? "#F8FAFC"));

        var topOffset = 14.0;
        if (!string.IsNullOrWhiteSpace(el.Text))
        {
            gfx.DrawString(el.Text, titleFont, txtBrush, new XRect(rect.X + 14, rect.Y + 10, rect.Width - 28, 22), XStringFormats.TopLeft);
            topOffset = 36.0;
        }

        string[] palette = ["#2DD4BF", "#4F8CFF", "#A78BFA", "#F59E0B", "#34D399", "#F87171"];
        var categories = el.ChartData.Count > 0
            ? el.ChartData.Select(d => d.Label).ToList()
            : Enumerable.Range(1, el.ChartSeries.FirstOrDefault()?.Values.Count ?? 1).Select(i => $"C{i}").ToList();
        var seriesList = el.ChartSeries.Count > 0
            ? el.ChartSeries
            : [new SlideChartSeries("Series 1", el.ChartData.FirstOrDefault()?.ColorHex ?? "#2DD4BF", el.ChartData.Select(d => d.Value).ToList())];
        var catCount = Math.Max(1, categories.Count);

        var plot = new XRect(rect.X + 20, rect.Y + topOffset, Math.Max(20, rect.Width - 40), Math.Max(20, rect.Height - topOffset - 32));

        if (el.ChartKind is SlideChartKind.Pie or SlideChartKind.Donut)
        {
            var vals = seriesList[0].Values.Select(v => Math.Max(0, v)).ToList();
            var total = vals.Sum();
            if (total <= 0) return;
            var radius = Math.Min(plot.Width * 0.40, plot.Height * 0.45);
            var cx = plot.X + radius + 12;
            var cy = plot.Y + plot.Height / 2;
            var startDeg = -90.0;
            for (var i = 0; i < vals.Count; i++)
            {
                var sweepDeg = vals[i] / total * 360.0;
                if (sweepDeg <= 0.01) continue;
                var colHex = i < el.ChartData.Count ? el.ChartData[i].ColorHex : palette[i % palette.Length];
                gfx.DrawPie(new XSolidBrush(ParseColor(colHex)), cx - radius, cy - radius, radius * 2, radius * 2, startDeg, sweepDeg);
                startDeg += sweepDeg;
            }
            if (el.ChartKind == SlideChartKind.Donut)
            {
                var ir = radius * 0.54;
                gfx.DrawEllipse(new XSolidBrush(ParseColor(el.FillColorHex ?? "#1E293B")), cx - ir, cy - ir, ir * 2, ir * 2);
            }
            var legX = cx + radius + 18;
            var legY = plot.Y + 6;
            for (var i = 0; i < vals.Count && i < categories.Count; i++)
            {
                var colHex = i < el.ChartData.Count ? el.ChartData[i].ColorHex : palette[i % palette.Length];
                gfx.DrawRectangle(new XSolidBrush(ParseColor(colHex)), legX, legY + 2, 9, 9);
                gfx.DrawString(string.Create(CultureInfo.InvariantCulture, $"{categories[i]} ({vals[i] / total * 100:0}%)"), labelFont, txtBrush, new XRect(legX + 14, legY, 180, 14), XStringFormats.TopLeft);
                legY += 16;
            }
            return;
        }

        double maxPos = 0, minNeg = 0;
        if (el.ChartKind == SlideChartKind.StackedBar)
        {
            for (var c = 0; c < catCount; c++)
            {
                double ps = 0, ns = 0;
                foreach (var ser in seriesList)
                {
                    var v = c < ser.Values.Count ? ser.Values[c] : 0;
                    if (v >= 0) ps += v; else ns += v;
                }
                maxPos = Math.Max(maxPos, ps);
                minNeg = Math.Min(minNeg, ns);
            }
        }
        else
        {
            foreach (var ser in seriesList)
                foreach (var v in ser.Values) { maxPos = Math.Max(maxPos, v); minNeg = Math.Min(minNeg, v); }
        }

        var range = Math.Max(1.0, maxPos - minNeg);
        var usableH = Math.Max(10, plot.Height - 18);
        var zeroY = plot.Y + 14 + (maxPos / range) * usableH;

        gfx.DrawLine(new XPen(XColor.FromArgb(100, 148, 163, 184), 0.9), plot.X, zeroY, plot.Right, zeroY);
        var slotW = plot.Width / catCount;

        if (el.ChartKind == SlideChartKind.Line)
        {
            for (var s = 0; s < seriesList.Count; s++)
            {
                var ser = seriesList[s];
                var col = ParseColor(ser.ColorHex);
                var pen = new XPen(col, 2.2);
                var brush = new XSolidBrush(col);
                XPoint? prev = null;
                for (var i = 0; i < catCount; i++)
                {
                    var v = i < ser.Values.Count ? ser.Values[i] : 0;
                    var pt = new XPoint(plot.X + i * slotW + slotW / 2, zeroY - (v / range) * usableH);
                    if (prev is { } p0) gfx.DrawLine(pen, p0, pt);
                    prev = pt;
                    gfx.DrawEllipse(brush, pt.X - 3.5, pt.Y - 3.5, 7, 7);
                }
            }
        }
        else if (el.ChartKind == SlideChartKind.StackedBar)
        {
            var barW = Math.Max(12, slotW * 0.56);
            for (var i = 0; i < catCount; i++)
            {
                var bx = plot.X + i * slotW + (slotW - barW) / 2;
                var posTop = zeroY;
                var negBot = zeroY;
                for (var s = 0; s < seriesList.Count; s++)
                {
                    var v = i < seriesList[s].Values.Count ? seriesList[s].Values[i] : 0;
                    var segH = Math.Max(2, (Math.Abs(v) / range) * usableH);
                    var col = seriesList.Count == 1 && i < el.ChartData.Count ? el.ChartData[i].ColorHex : seriesList[s].ColorHex;
                    if (v >= 0) { posTop -= segH; gfx.DrawRoundedRectangle(new XSolidBrush(ParseColor(col)), bx, posTop, barW, segH, 3, 3); }
                    else { gfx.DrawRoundedRectangle(new XSolidBrush(ParseColor(col)), bx, negBot, barW, segH, 3, 3); negBot += segH; }
                }
            }
        }
        else
        {
            var groupW = Math.Max(12, slotW * 0.66);
            var barW = Math.Max(6, groupW / seriesList.Count - (seriesList.Count > 1 ? 2 : 0));
            for (var i = 0; i < catCount; i++)
            {
                var startX = plot.X + i * slotW + (slotW - groupW) / 2;
                for (var s = 0; s < seriesList.Count; s++)
                {
                    var v = i < seriesList[s].Values.Count ? seriesList[s].Values[i] : 0;
                    var barH = Math.Max(3, (Math.Abs(v) / range) * usableH);
                    var bx = startX + s * (barW + 2);
                    var by = v >= 0 ? zeroY - barH : zeroY;
                    var col = seriesList.Count == 1 && i < el.ChartData.Count ? el.ChartData[i].ColorHex : seriesList[s].ColorHex;
                    gfx.DrawRoundedRectangle(new XSolidBrush(ParseColor(col)), bx, by, barW, barH, 4, 4);
                    if (seriesList.Count == 1)
                    {
                        var valY = v >= 0 ? by - 15 : by + barH + 2;
                        gfx.DrawString(v.ToString("0.#", CultureInfo.InvariantCulture), labelFont, txtBrush, new XRect(bx - 10, valY, barW + 20, 14), XStringFormats.Center);
                    }
                }
            }
        }

        for (var i = 0; i < catCount; i++)
            gfx.DrawString(categories[i], labelFont, txtBrush, new XRect(plot.X + i * slotW, plot.Bottom + 4, slotW, 18), XStringFormats.Center);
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
