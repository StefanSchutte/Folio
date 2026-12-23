using System.Globalization;
using Folio.Core.Services;
using Folio.Diff.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Folio.Diff.Core.IO;

/// <summary>
/// Exports a color-coded A4 PDF Redline Report from a <see cref="DiffResult"/>.
/// </summary>
public static class DiffToPdfRedlineExporter
{
    public static void Export(
        string leftTitle,
        string rightTitle,
        DiffResult result,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        DiffFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var doc = new PdfDocument();
            doc.Info.Title = $"Diff Redline: {leftTitle} vs {rightTitle}";
            doc.Info.Creator = "Folio Diff";

            const double pageW = 595;
            const double pageH = 842;
            const double margin = 36;
            var contentW = pageW - margin * 2;
            const double lineH = 12.5;

            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(pageW);
            page.Height = XUnit.FromPoint(pageH);
            var gfx = XGraphics.FromPdfPage(page);

            var titleFont = new XFont("FolioSans", 13, XFontStyleEx.Bold);
            var subFont = new XFont("FolioSans", 9, XFontStyleEx.Regular);
            var monoFont = new XFont("FolioMono", 8, XFontStyleEx.Regular);
            var primaryBrush = new XSolidBrush(XColor.FromArgb(15, 23, 42));
            var mutedBrush = new XSolidBrush(XColor.FromArgb(100, 116, 139));
            var addBg = new XSolidBrush(XColor.FromArgb(220, 252, 231));
            var addFg = new XSolidBrush(XColor.FromArgb(21, 128, 61));
            var remBg = new XSolidBrush(XColor.FromArgb(254, 226, 226));
            var remFg = new XSolidBrush(XColor.FromArgb(185, 28, 28));

            var y = margin;
            gfx.DrawString($"Redline Comparison: {leftTitle}  ↔  {rightTitle}", titleFont, primaryBrush, new XPoint(margin, y), XStringFormats.TopLeft);
            y += 18;
            var summary = string.Create(CultureInfo.InvariantCulture,
                $"+{result.AddedCount} added  ·  −{result.RemovedCount} removed  ·  {result.HunkRowIndices.Count} hunk(s)  ·  {result.UnchangedCount} unchanged");
            gfx.DrawString(summary, subFont, mutedBrush, new XPoint(margin, y), XStringFormats.TopLeft);
            y += 16;
            gfx.DrawLine(new XPen(XColor.FromArgb(203, 213, 225), 0.7), margin, y, pageW - margin, y);
            y += 10;

            void EnsureSpace()
            {
                if (y + lineH <= pageH - margin) return;
                gfx.Dispose();
                page = doc.AddPage();
                page.Width = XUnit.FromPoint(pageW);
                page.Height = XUnit.FromPoint(pageH);
                gfx = XGraphics.FromPdfPage(page);
                y = margin;
            }

            foreach (var line in result.Unified)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureSpace();

                if (line.Kind == DiffLineKind.Added)
                    gfx.DrawRectangle(addBg, margin, y, contentW, lineH);
                else if (line.Kind == DiffLineKind.Removed)
                    gfx.DrawRectangle(remBg, margin, y, contentW, lineH);

                var fg = line.Kind == DiffLineKind.Added ? addFg : line.Kind == DiffLineKind.Removed ? remFg : primaryBrush;
                var lno = line.LeftLineLabel.PadLeft(4);
                var rno = line.RightLineLabel.PadLeft(4);
                var safeText = line.Text.Length > 92 ? line.Text[..92] + "…" : line.Text;
                var rowStr = $"{lno} {rno} {line.Prefix} {safeText}";
                gfx.DrawString(rowStr, monoFont, fg, new XPoint(margin + 3, y + 1.5), XStringFormats.TopLeft);
                y += lineH;
            }

            gfx.Dispose();
            doc.Save(tempPath);
            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { /* ignore */ } }
            throw;
        }
    }

    private sealed class DiffFontResolver : IFontResolver
    {
        public static void EnsureRegistered()
        {
            lock (SystemFontLocator.GlobalResolverLock)
            {
                GlobalFontSettings.FontResolver ??= new DiffFontResolver();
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
