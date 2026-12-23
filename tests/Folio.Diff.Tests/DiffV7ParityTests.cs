using System.IO.Compression;
using ClosedXML.Excel;
using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Services;
using SkiaSharp;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class DiffV7ParityTests
{
    [Fact]
    public void ThreeWayMerger_AutoMergesNonOverlappingAndFlagsConflicts()
    {
        const string baseTxt = "line1\nline2\nline3\nline4";
        const string leftTxt = "line1-left\nline2\nline3\nline4";
        const string rightTxt = "line1\nline2\nline3\nline4-right";

        var clean = ThreeWayMerger.Merge(baseTxt, leftTxt, rightTxt);
        Assert.Equal(0, clean.ConflictCount);
        Assert.Equal(2, clean.AutoMergedCount);
        Assert.Contains("line1-left", clean.MergedText, StringComparison.Ordinal);
        Assert.Contains("line4-right", clean.MergedText, StringComparison.Ordinal);

        var conflict = ThreeWayMerger.Merge(baseTxt, "left-edit\nline2\nline3\nline4", "right-edit\nline2\nline3\nline4");
        Assert.Equal(1, conflict.ConflictCount);
        Assert.Contains("<<<<<<< LEFT", conflict.MergedText, StringComparison.Ordinal);
        Assert.Contains(">>>>>>> RIGHT", conflict.MergedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SpreadsheetDiff_VisualImageDiff_ArchiveManifest_FolderSync_And_PdfRedline_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_diff7_{Guid.NewGuid():N}");
        var leftDir = Path.Combine(dir, "left");
        var rightDir = Path.Combine(dir, "right");
        Directory.CreateDirectory(leftDir);
        Directory.CreateDirectory(rightDir);
        try
        {
            // 1. Spreadsheet Cell & Formula Diff
            var xl1 = Path.Combine(dir, "v1.xlsx");
            var xl2 = Path.Combine(dir, "v2.xlsx");
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("Budget");
                ws.Cell("A1").Value = 100;
                ws.Cell("A2").FormulaA1 = "A1*2";
                wb.SaveAs(xl1);
            }
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("Budget");
                ws.Cell("A1").Value = 150;
                ws.Cell("A2").FormulaA1 = "A1*3";
                ws.Cell("B1").Value = "New";
                wb.SaveAs(xl2);
            }
            var cellDiffs = DiffTextLoader.CompareSpreadsheets(xl1, xl2);
            Assert.Contains(cellDiffs, d => d.Address == "A1" && d.Kind == "Modified");
            Assert.Contains(cellDiffs, d => d.Address == "A2" && d.RightFormula == "=A1*3");
            Assert.Contains(cellDiffs, d => d.Address == "B1" && d.Kind == "Added");

            // 2. Visual Image Pixel Diff
            var img1 = Path.Combine(dir, "a.png");
            var img2 = Path.Combine(dir, "b.png");
            SaveSolidPng(img1, 40, 30, SKColors.Navy);
            SaveSolidPng(img2, 40, 30, SKColors.Navy, patchRect: new SKRectI(10, 10, 20, 20), patchColor: SKColors.Crimson);
            var imgReport = DiffTextLoader.CompareImages(img1, img2);
            Assert.Equal(100, imgReport.ChangedPixels);
            Assert.True(imgReport.HeatmapPngBytes.Length > 100);

            // 3. Archive Manifest Diff
            var z1 = Path.Combine(dir, "a.zip");
            using (var zip = ZipFile.Open(z1, ZipArchiveMode.Create))
            {
                var e = zip.CreateEntry("readme.txt");
                using var sw = new StreamWriter(e.Open());
                sw.Write("v1");
            }
            var manifest = DiffTextLoader.LoadFileText(z1);
            Assert.Contains("readme.txt", manifest, StringComparison.Ordinal);

            // 4. Folder Sync Copy
            await File.WriteAllTextAsync(Path.Combine(leftDir, "only_left.txt"), "hello");
            var fDiff = FolderDiffService.Compare(leftDir, rightDir);
            var entry = Assert.Single(fDiff);
            FolderDiffService.SyncCopy(entry, leftToRight: true, leftDir, rightDir);
            Assert.True(File.Exists(Path.Combine(rightDir, "only_left.txt")));

            // 5. Save Merged Files & PDF Redline Report
            var session = new DiffDocumentSession("old.cs", "new.cs", "int x = 1;\nint y = 2;", "int x = 1;\nint y = 42;\nint z = 3;");
            Assert.True(session.CanPrint);
            var savedLeft = Path.Combine(dir, "merged_left.cs");
            await session.SaveLeftFileAsync(savedLeft);
            Assert.True(File.Exists(savedLeft));

            var redlinePdf = Path.Combine(dir, "redline.pdf");
            await session.ExportPdfRedlineAsync(redlinePdf);
            Assert.True(File.Exists(redlinePdf));
            Assert.True(new FileInfo(redlinePdf).Length > 1000);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void SaveSolidPng(string path, int w, int h, SKColor bg, SKRectI? patchRect = null, SKColor? patchColor = null)
    {
        using var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(bg);
        if (patchRect is { } pr && patchColor is { } pc)
        {
            using var p = new SKPaint { Color = pc };
            canvas.DrawRect(pr, p);
        }
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }
}
