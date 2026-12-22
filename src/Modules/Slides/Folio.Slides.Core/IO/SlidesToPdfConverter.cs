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

            foreach (var slide in deck.Slides)
            {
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

                    if (el.Kind == SlideElementKind.Image && el.ImageBytes is { Length: > 0 })
                    {
                        try
                        {
                            using var ms = new MemoryStream(el.ImageBytes);
                            using var xImg = XImage.FromStream(ms);
                            gfx.DrawImage(xImg, rect);
                        }
                        catch { /* ignore corrupt bytes */ }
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
                        continue;
                    }

                    var fill = !string.IsNullOrWhiteSpace(el.FillColorHex) ? new XSolidBrush(ParseColor(el.FillColorHex)) : null;
                    var pen = !string.IsNullOrWhiteSpace(el.StrokeColorHex) ? new XPen(ParseColor(el.StrokeColorHex), 1.4) : null;

                    if (el.Kind == SlideElementKind.Ellipse)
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
                        var font = new XFont("FolioSans", Math.Clamp(el.FontSize, 8, 96), style);
                        var brush = new XSolidBrush(ParseColor(el.TextColorHex));
                        DrawWrapped(gfx, el.Text, font, brush, new XRect(rx + 8, ry + 6, Math.Max(10, rw - 16), Math.Max(10, rh - 12)), el.Alignment, el.Kind != SlideElementKind.Text);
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

    private static XColor ParseColor(string? hex)
    {
        var clean = (hex ?? "0F172A").Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            return XColor.FromArgb(r, g, b);
        return XColor.FromArgb(15, 23, 42);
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
