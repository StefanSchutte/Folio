using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using Folio.Photos.Core.Services;
using Xunit;

namespace Folio.Photos.Tests;

public sealed class PhotosV7ParityTests
{
    [Fact]
    public async Task ExposureHighlightsShadowsLevelsStraighten_And_Markups_RenderAndUndoCleanly()
    {
        var bmp = PhotoProcessor.GenerateSampleLandscape(320, 200);
        await using var session = new PhotoDocumentSession(bmp);

        var adj = new PhotoAdjustments(
            Exposure: 0.6f,
            Highlights: -0.3f,
            Shadows: 0.35f,
            Tint: 0.2f,
            LevelsBlack: 0.05f,
            LevelsGamma: 1.2f,
            LevelsWhite: 0.95f,
            StraightenDegrees: 8.5f);
        session.SetAdjustments(adj, recordUndo: true);
        Assert.True(session.IsDirty);
        Assert.Equal(320, session.Width);
        Assert.Equal(200, session.Height);

        session.AddMarkup(new PhotoMarkupItem("m1", PhotoMarkupKind.Arrow, 0.1, 0.2, 0.6, 0.5, ColorHex: "#EF4444"));
        session.AddMarkup(new PhotoMarkupItem("m2", PhotoMarkupKind.StepBadge, 0.5, 0.5, 0.5, 0.5, StepNumber: 1));
        session.AddMarkup(new PhotoMarkupItem("m3", PhotoMarkupKind.Text, 0.2, 0.7, 0.2, 0.7, Text: "Look here"));
        session.SetWatermark("© Folio");
        Assert.Equal(4, session.Markups.Count);

        var (frame, _) = session.GetCurrentPreview();
        Assert.Equal(320 * 200 * 4, frame.BgraPixels.Length);

        // Estimate JPEG sizes: quality 30 should be smaller than quality 95
        var lowBytes = session.EstimateExportBytes(".jpg", 30);
        var highBytes = session.EstimateExportBytes(".jpg", 95);
        Assert.True(lowBytes > 500 && highBytes > lowBytes);

        // Undo watermark & markups cleanly
        Assert.True(session.Undo());
        Assert.Equal(3, session.Markups.Count);
        session.ClearMarkups();
        Assert.Empty(session.Markups);
        Assert.True(session.Undo());
        Assert.Equal(3, session.Markups.Count);
    }

    [Fact]
    public async Task ContactSheetPdf_And_UpgradedBatchPipeline_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_photos7_{Guid.NewGuid():N}");
        var srcDir = Path.Combine(dir, "src");
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(srcDir);
        try
        {
            var imgPaths = new List<string>();
            for (var i = 1; i <= 4; i++)
            {
                using var sample = PhotoProcessor.GenerateSampleLandscape(240, 160);
                var p = Path.Combine(srcDir, $"photo_{i}.png");
                PhotoProcessor.EncodeToFile(sample, p);
                imgPaths.Add(p);
            }

            // PDF Contact Sheet
            var contactPdf = Path.Combine(dir, "contact_sheet.pdf");
            await PhotoDocumentSession.ExportContactSheetPdfAsync(imgPaths, "Vacation Sheet", contactPdf, columns: 2);
            Assert.True(File.Exists(contactPdf));
            Assert.True(new FileInfo(contactPdf).Length > 1500);

            // Upgraded Batch Pipeline (resize + quality + watermark + adjustments)
            var count = await PhotoDocumentSession.BatchProcessFolderAsync(
                srcDir,
                outDir,
                new PhotoBatchOptions(
                    TargetExt: "jpg",
                    Quality: 75,
                    MaxWidth: 160,
                    WatermarkText: "SAMPLE",
                    Adjustments: PhotoAdjustments.Preset("vivid")));
            Assert.Equal(4, count);

            var outFile = Path.Combine(outDir, "photo_1.jpg");
            Assert.True(File.Exists(outFile));
            using var reloaded = PhotoProcessor.LoadBitmap(outFile);
            Assert.Equal(160, reloaded.Width);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
