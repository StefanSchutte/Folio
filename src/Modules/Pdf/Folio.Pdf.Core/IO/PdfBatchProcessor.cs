using System.Globalization;
using Folio.Pdf.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Folio.Pdf.Core.IO;

public sealed record PdfBatchPipelineResult(int ProcessedCount, long TotalBeforeBytes, long TotalAfterBytes);

/// <summary>
/// Stirling-style 100% offline batch PDF pipeline: chains compression, watermarking,
/// sequential Bates numbering, and password encryption across a folder of PDFs atomically.
/// </summary>
public static class PdfBatchProcessor
{
    public static Task<PdfBatchPipelineResult> ProcessFolderAsync(
        string sourceFolder,
        string destFolder,
        PdfBatchPipelineOptions options,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (!Directory.Exists(sourceFolder))
                throw new DirectoryNotFoundException($"Source folder not found: {sourceFolder}");

            Directory.CreateDirectory(destFolder);
            SystemFontResolver.EnsureRegistered();

            var pdfFiles = Directory.EnumerateFiles(sourceFolder, "*.pdf", SearchOption.TopDirectoryOnly)
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();

            long totalBefore = 0;
            long totalAfter = 0;
            var processed = 0;
            var batesCounter = 1;

            for (var fIdx = 0; fIdx < pdfFiles.Count; fIdx++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var src = pdfFiles[fIdx];
                var beforeBytes = new FileInfo(src).Length;
                totalBefore += beforeBytes;

                var dest = Path.Combine(destFolder, Path.GetFileName(src));
                var tempPath = Path.Combine(destFolder, $".{Path.GetFileName(dest)}.{Guid.NewGuid():N}.folio.tmp");

                try
                {
                    using (var srcDoc = PdfReader.Open(src, PdfDocumentOpenMode.Import))
                    using (var output = new PdfDocument())
                    {
                        if (options.Optimize)
                        {
                            output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                            output.Options.CompressContentStreams = true;
                        }
                        output.Info.Title = srcDoc.Info.Title;
                        output.Info.Author = srcDoc.Info.Author;
                        output.Info.Creator = "Folio Batch Pipeline";

                        for (var i = 0; i < srcDoc.PageCount; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var page = output.AddPage(srcDoc.Pages[i]);
                            var hasWm = !string.IsNullOrWhiteSpace(options.WatermarkText);
                            var hasBates = !string.IsNullOrWhiteSpace(options.BatesPrefix);
                            if (hasWm || hasBates)
                            {
                                using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                                var w = page.Width.Point;
                                var h = page.Height.Point;

                                if (hasWm)
                                {
                                    var st = gfx.Save();
                                    var font = new XFont("FolioSans", 48, XFontStyleEx.Bold);
                                    var brush = new XSolidBrush(XColor.FromArgb(56, 100, 116, 139));
                                    gfx.TranslateTransform(w / 2.0, h / 2.0);
                                    gfx.RotateTransform(-35);
                                    gfx.DrawString(options.WatermarkText!, font, brush, new XPoint(0, 0), XStringFormats.Center);
                                    gfx.Restore(st);
                                }

                                if (hasBates)
                                {
                                    var batesFont = new XFont("FolioMono", 9, XFontStyleEx.Regular);
                                    var batesBrush = new XSolidBrush(XColor.FromArgb(220, 30, 41, 59));
                                    var label = string.Create(CultureInfo.InvariantCulture, $"{options.BatesPrefix!.Trim()}-{batesCounter:D6}");
                                    gfx.DrawString(label, batesFont, batesBrush, new XRect(24, h - 28, w - 48, 16), XStringFormats.CenterRight);
                                    batesCounter++;
                                }
                            }
                        }

                        if (!string.IsNullOrEmpty(options.UserPassword))
                        {
                            output.SecuritySettings.UserPassword = options.UserPassword;
                            output.SecuritySettings.OwnerPassword = options.UserPassword;
                            output.SecuritySettings.PermitPrint = true;
                        }

                        output.Save(tempPath);
                    }

                    File.Move(tempPath, dest, overwrite: true);
                    totalAfter += new FileInfo(dest).Length;
                    processed++;
                }
                catch
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { /* ignore */ }
                    }
                    throw;
                }

                progress?.Report((fIdx + 1) / (double)Math.Max(1, pdfFiles.Count));
            }

            return new PdfBatchPipelineResult(processed, totalBefore, totalAfter);
        }, cancellationToken);
    }
}
