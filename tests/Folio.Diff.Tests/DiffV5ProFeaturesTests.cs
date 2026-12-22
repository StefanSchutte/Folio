using Folio.Diff.Core.Engine;
using Folio.Diff.Core.Models;
using Folio.Diff.Core.Services;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class DiffV5ProFeaturesTests
{
    [Fact]
    public void ComputeInlineSpans_HighlightsChangedTokensInsideModifiedLine()
    {
        var (left, right) = MyersDiff.ComputeInlineSpans(
            "public int TimeoutSeconds = 30;",
            "public int TimeoutSeconds = 90;",
            new DiffOptions());

        Assert.Contains(left, s => s.IsChanged && s.Text == "30");
        Assert.Contains(right, s => s.IsChanged && s.Text == "90");
        Assert.Contains(left, s => !s.IsChanged && s.Text.Contains("TimeoutSeconds", StringComparison.Ordinal));
    }

    [Fact]
    public void MergeHunk_LeftToRight_AndUndoRedo_UpdatesRightText()
    {
        var session = new DiffDocumentSession("left.txt", "right.txt", "line1\noldValue\nline3", "line1\nnewValue\nline3");
        Assert.Single(session.Result.HunkRowIndices);

        Assert.True(session.MergeHunk(0, leftToRight: true));
        Assert.Equal("line1\noldValue\nline3", session.RightText);
        Assert.Empty(session.Result.HunkRowIndices);

        Assert.True(session.Undo());
        Assert.Equal("line1\nnewValue\nline3", session.RightText);
        Assert.Single(session.Result.HunkRowIndices);

        Assert.True(session.Redo());
        Assert.Equal("line1\noldValue\nline3", session.RightText);
    }

    [Fact]
    public void FolderDiffService_DetectsSameModifiedRemovedAndAdded()
    {
        var root = Path.Combine(Path.GetTempPath(), $"folio_fdiff_{Guid.NewGuid():N}");
        var leftDir = Path.Combine(root, "left");
        var rightDir = Path.Combine(root, "right");
        Directory.CreateDirectory(Path.Combine(leftDir, "sub"));
        Directory.CreateDirectory(Path.Combine(rightDir, "sub"));

        try
        {
            File.WriteAllText(Path.Combine(leftDir, "same.txt"), "hello");
            File.WriteAllText(Path.Combine(rightDir, "same.txt"), "hello");

            File.WriteAllText(Path.Combine(leftDir, "sub", "changed.txt"), "v1");
            File.WriteAllText(Path.Combine(rightDir, "sub", "changed.txt"), "v2");

            File.WriteAllText(Path.Combine(leftDir, "only_left.txt"), "L");
            File.WriteAllText(Path.Combine(rightDir, "only_right.txt"), "R");

            var entries = FolderDiffService.Compare(leftDir, rightDir);
            Assert.Contains(entries, e => e.RelativePath == "same.txt" && e.Status == FolderDiffStatus.Identical);
            Assert.Contains(entries, e => e.RelativePath == "sub/changed.txt" && e.Status == FolderDiffStatus.Modified);
            Assert.Contains(entries, e => e.RelativePath == "only_left.txt" && e.Status == FolderDiffStatus.Removed);
            Assert.Contains(entries, e => e.RelativePath == "only_right.txt" && e.Status == FolderDiffStatus.Added);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
