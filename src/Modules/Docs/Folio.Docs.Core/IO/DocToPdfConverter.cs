using System.Globalization;
using Folio.Core.Abstractions;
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
            ExportMarkdownToPdf(markdown, Path.GetFileNameWithoutExtension(request.SourcePath), request.DestinationPath, cancellationToken);
            progress?.Report(1.0);
        }, cancellationToken);
    }

    public static void ExportMarkdownToPdf(string markdown, string title, string destinationPath, CancellationToken cancellationToken = default)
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

            foreach (var block in blocks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (block)
                {
                    case HeadingBlock h:
                        var size = h.Level switch { 1 => 20.0, 2 => 15.0, 3 => 12.5, _ => 11.0 };
                        y += h.Level == 1 ? 4 : 10;
                        DrawWrappedText(MarkdownParser.ToPlainText(h.Inlines), new XFont("FolioSans", size, XFontStyleEx.Bold), primaryBrush, margin, contentW, size * 1.35);
                        y += 6;
                        break;

                    case ParagraphBlock p:
                        DrawWrappedText(MarkdownParser.ToPlainText(p.Inlines), bodyFont, primaryBrush, margin, contentW, 16);
                        y += 8;
                        break;

                    case BulletListBlock bl:
                        foreach (var item in bl.Items)
                        {
                            EnsureSpace(16);
                            gfx.DrawString("•", bodyFont, primaryBrush, new XPoint(margin + 6, y), XStringFormats.TopLeft);
                            DrawWrappedText(MarkdownParser.ToPlainText(item), bodyFont, primaryBrush, margin + 18, contentW - 18, 16);
                            y += 2;
                        }
                        y += 6;
                        break;

                    case OrderedListBlock ol:
                        for (var idx = 0; idx < ol.Items.Count; idx++)
                        {
                            EnsureSpace(16);
                            var label = string.Create(CultureInfo.InvariantCulture, $"{idx + 1}.");
                            gfx.DrawString(label, bodyFont, primaryBrush, new XPoint(margin + 4, y), XStringFormats.TopLeft);
                            DrawWrappedText(MarkdownParser.ToPlainText(ol.Items[idx]), bodyFont, primaryBrush, margin + 22, contentW - 22, 16);
                            y += 2;
                        }
                        y += 6;
                        break;

                    case QuoteBlock q:
                        var qStartY = y;
                        DrawWrappedText(MarkdownParser.ToPlainText(q.Inlines), new XFont("FolioSans", 10.5, XFontStyleEx.Italic), mutedBrush, margin + 16, contentW - 16, 16);
                        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(37, 99, 235)), margin + 4, qStartY, 2.5, Math.Max(14, y - qStartY));
                        y += 8;
                        break;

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
                            DrawWrappedText(MarkdownParser.ToPlainText(item.Inlines), bodyFont, item.IsChecked ? mutedBrush : primaryBrush, margin + 22, contentW - 22, 16);
                            y += 2;
                        }
                        y += 6;
                        break;

                    case TableBlock tb:
                    {
                        var cols = Math.Max(1, tb.Headers.Count);
                        var colW = contentW / cols;
                        const double rowH = 19;
                        var gridPen = new XPen(XColor.FromArgb(209, 213, 219), 0.6);
                        var boldCell = new XFont("FolioSans", 9, XFontStyleEx.Bold);
                        var regCell = new XFont("FolioSans", 9, XFontStyleEx.Regular);
                        EnsureSpace(rowH * 2);
                        gfx.DrawRectangle(gridPen, new XSolidBrush(XColor.FromArgb(243, 244, 246)), margin, y, contentW, rowH);
                        for (var c = 0; c < cols; c++)
                        {
                            gfx.DrawRectangle(gridPen, margin + c * colW, y, colW, rowH);
                            gfx.DrawString(MarkdownParser.ToPlainText(MarkdownParser.ParseInlines(tb.Headers[c])), boldCell, primaryBrush, new XRect(margin + c * colW + 4, y, colW - 8, rowH), XStringFormats.CenterLeft);
                        }
                        y += rowH;
                        foreach (var row in tb.Rows)
                        {
                            EnsureSpace(rowH);
                            for (var c = 0; c < cols; c++)
                            {
                                gfx.DrawRectangle(gridPen, margin + c * colW, y, colW, rowH);
                                var txt = c < row.Count ? MarkdownParser.ToPlainText(MarkdownParser.ParseInlines(row[c])) : string.Empty;
                                gfx.DrawString(txt, regCell, primaryBrush, new XRect(margin + c * colW + 4, y, colW - 8, rowH), XStringFormats.CenterLeft);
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
        private static readonly string[] SansCandidates =
        [
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf"
        ];

        private static readonly string[] MonoCandidates =
        [
            @"C:\Windows\Fonts\consola.ttf",
            @"C:\Windows\Fonts\cour.ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf"
        ];

        private static readonly object Gate = new();
        private readonly byte[] _sans;
        private readonly byte[] _mono;

        private DocFontResolver()
        {
            var sansPath = SansCandidates.FirstOrDefault(File.Exists)
                ?? throw new FileNotFoundException("No supported sans-serif TrueType font found.");
            _sans = File.ReadAllBytes(sansPath);
            var monoPath = MonoCandidates.FirstOrDefault(File.Exists);
            _mono = monoPath is not null ? File.ReadAllBytes(monoPath) : _sans;
        }

        public static void EnsureRegistered()
        {
            lock (Gate)
            {
                GlobalFontSettings.FontResolver ??= new DocFontResolver();
            }
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            var face = familyName.Contains("Mono", StringComparison.OrdinalIgnoreCase) ? "FolioMono" : "FolioSans";
            return new FontResolverInfo(face, mustSimulateBold: isBold, mustSimulateItalic: isItalic);
        }

        public byte[]? GetFont(string faceName) => faceName == "FolioMono" ? _mono : _sans;
    }
}
