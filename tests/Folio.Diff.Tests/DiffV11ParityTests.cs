using System.Globalization;
using System.Text;
using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Models;
using Folio.Diff.Core.Services;
using SkiaSharp;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class DiffV11ParityTests
{
    [Fact]
    public void PatienceHistogramDiff_PreservesAnchorsOnLarge2500EditFiles()
    {
        // Build two 3,200-line files with >2,500 edits interspersed with 400 unique anchor lines.
        // Previously Myers exceeded MaxMyersEditDistance (2000) and collapsed into a full-file replace!
        var left = new List<string>(3200);
        var right = new List<string>(3200);

        for (var block = 0; block < 400; block++)
        {
            left.Add(string.Create(CultureInfo.InvariantCulture, $"ANCHOR_BLOCK_{block:D4}_STABLE"));
            right.Add(string.Create(CultureInfo.InvariantCulture, $"ANCHOR_BLOCK_{block:D4}_STABLE"));

            for (var k = 0; k < 4; k++)
            {
                left.Add(string.Create(CultureInfo.InvariantCulture, $"old_payload_{block}_{k}"));
                right.Add(string.Create(CultureInfo.InvariantCulture, $"new_payload_{block}_{k}"));
            }
        }

        var leftText = string.Join('\n', left);
        var rightText = string.Join('\n', right);

        // Both Auto (fallback >2000 edits) and explicit Patience must align all 400 anchors!
        var autoResult = MyersDiff.Compute(leftText, rightText, new DiffOptions(Algorithm: DiffAlgorithm.Auto));
        var patienceResult = MyersDiff.Compute(leftText, rightText, new DiffOptions(Algorithm: DiffAlgorithm.Patience));

        Assert.Equal(400, autoResult.UnchangedCount);
        Assert.Equal(1600, autoResult.AddedCount);
        Assert.Equal(1600, autoResult.RemovedCount);

        Assert.Equal(400, patienceResult.UnchangedCount);
        Assert.Equal(1600, patienceResult.AddedCount);
        Assert.Equal(1600, patienceResult.RemovedCount);
    }

    [Fact]
    public void PatienceDiff_ProducesCleanFunctionBlockAlignment()
    {
        var left = string.Join('\n',
        [
            "void Alpha() {",
            "    int x = 1;",
            "}",
            "",
            "void Beta() {",
            "    int y = 2;",
            "}"
        ]);
        var right = string.Join('\n',
        [
            "void Alpha() {",
            "    int x = 1;",
            "}",
            "",
            "void Gamma() {",
            "    int z = 3;",
            "}",
            "",
            "void Beta() {",
            "    int y = 2;",
            "}"
        ]);

        var res = MyersDiff.Compute(left, right, new DiffOptions(Algorithm: DiffAlgorithm.Patience));
        Assert.Equal(7, res.UnchangedCount);
        Assert.Equal(4, res.AddedCount);
        Assert.Equal(0, res.RemovedCount);
    }

    [Fact]
    public void InlineSideLineEditing_UpdatesLiveDiffAndSupportsUndoRedo()
    {
        var session = new DiffDocumentSession("a.txt", "b.txt", "line1\nline2\nline3", "line1\nLINE2\nline3");
        Assert.False(session.Result.IsIdentical);

        // Edit right line 2 in-place so both sides match!
        Assert.True(session.EditSideLine(isLeft: false, lineNumber1Based: 2, "line2"));
        Assert.True(session.Result.IsIdentical);
        Assert.Equal("line1\nline2\nline3", session.RightText);
        Assert.True(session.CommandHistory.CanUndo);

        // Undo restores the diff
        Assert.True(session.Undo());
        Assert.False(session.Result.IsIdentical);
        Assert.Equal("line1\nLINE2\nline3", session.RightText);

        // Redo re-applies the inline edit
        Assert.True(session.Redo());
        Assert.True(session.Result.IsIdentical);
    }

    [Fact]
    public void CompareBinaryHexGrid_AlignsFixed16ByteOffsetsAndCountsChangedBytes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_diff_hex_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var leftPath = Path.Combine(tempDir, "left.bin");
            var rightPath = Path.Combine(tempDir, "right.bin");

            var leftBytes = new byte[40];
            var rightBytes = new byte[48];
            for (var i = 0; i < leftBytes.Length; i++) leftBytes[i] = (byte)(i + 0x20);
            for (var i = 0; i < rightBytes.Length; i++) rightBytes[i] = (byte)(i + 0x20);

            // Modify 2 bytes in row 1 (offset 0x10..0x1F); row 2 also has 8 trailing bytes only in right
            rightBytes[0x12] ^= 0xFF;
            rightBytes[0x1F] ^= 0x55;

            File.WriteAllBytes(leftPath, leftBytes);
            File.WriteAllBytes(rightPath, rightBytes);

            var grid = DiffProExporter.CompareBinaryHexGrid(leftPath, rightPath);
            Assert.Equal(48, grid.TotalBytes);
            Assert.Equal(3, grid.Rows.Count); // 48 / 16 = 3 rows
            Assert.Equal("00000000", grid.Rows[0].OffsetHex);
            Assert.Equal("00000010", grid.Rows[1].OffsetHex);
            Assert.Equal("00000020", grid.Rows[2].OffsetHex);

            Assert.False(grid.Rows[0].HasDiff);
            Assert.True(grid.Rows[1].HasDiff);
            Assert.Equal(2, grid.Rows[1].DiffByteCount);
            Assert.True(grid.Rows[2].HasDiff);
            Assert.Equal(8, grid.Rows[2].DiffByteCount);
            Assert.Equal(10, grid.ChangedBytes);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CompareImages_RespectsColorToleranceThreshold()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_diff_img_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var leftPath = Path.Combine(tempDir, "left.png");
            var rightPath = Path.Combine(tempDir, "right.png");

            SaveSolidPng(leftPath, 16, 16, new SKColor(100, 120, 140, 255));
            SaveSolidPng(rightPath, 16, 16, new SKColor(110, 120, 140, 255)); // ΔR = 10 on all 256 pixels

            var strict = DiffTextLoader.CompareImages(leftPath, rightPath, colorTolerance: 0);
            Assert.Equal(256, strict.ChangedPixels);
            Assert.Equal(100.0, strict.ChangedPercent, precision: 2);
            Assert.Equal(0, strict.Tolerance);

            var tolerant = DiffTextLoader.CompareImages(leftPath, rightPath, colorTolerance: 20);
            Assert.Equal(0, tolerant.ChangedPixels);
            Assert.Equal(0.0, tolerant.ChangedPercent, precision: 2);
            Assert.Equal(20, tolerant.Tolerance);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void SaveSolidPng(string path, int w, int h, SKColor color)
    {
        using var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bmp))
            canvas.Clear(color);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }
}
