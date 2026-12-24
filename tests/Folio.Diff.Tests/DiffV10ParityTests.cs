using Folio.Diff.Core.Engine;
using Folio.Diff.Core.Models;
using Folio.Diff.Core.Services;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class DiffV10ParityTests
{
    [Fact]
    public void ThreeWayMerger_Parses_And_Resolves_Individual_Conflicts()
    {
        const string baseTxt = "line1\nvalue = 1\nline3\n";
        const string leftTxt = "line1\nvalue = 2\nline3\n";
        const string rightTxt = "line1\nvalue = 3\nline3\n";

        var merged = ThreeWayMerger.Merge(baseTxt, leftTxt, rightTxt);
        Assert.Equal(1, merged.ConflictCount);

        var conflicts = ThreeWayMerger.ParseConflicts(merged.MergedText);
        var c = Assert.Single(conflicts);
        Assert.Equal("value = 2", c.LeftPreview);
        Assert.Equal("value = 3", c.RightPreview);

        var leftResolved = ThreeWayMerger.ResolveConflict(merged.MergedText, 0, "Left");
        Assert.DoesNotContain("<<<<<<<", leftResolved);
        Assert.Contains("value = 2", leftResolved);
        Assert.DoesNotContain("value = 3", leftResolved);

        var bothResolved = ThreeWayMerger.ResolveConflict(merged.MergedText, 0, "Both");
        Assert.Contains("value = 2\nvalue = 3", bothResolved);
    }

    [Fact]
    public void FolderDiff_ExcludesPatterns_And_BatchSyncs_Mirror_And_Newer()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"folio_fdiff_v10_{Guid.NewGuid():N}");
        var left = Path.Combine(tmpRoot, "left");
        var right = Path.Combine(tmpRoot, "right");
        Directory.CreateDirectory(Path.Combine(left, "bin"));
        Directory.CreateDirectory(right);

        try
        {
            File.WriteAllText(Path.Combine(left, "keep.txt"), "from-left");
            File.WriteAllText(Path.Combine(left, "debug.tmp"), "ignore-me");
            File.WriteAllText(Path.Combine(left, "bin", "out.dll"), "ignore-dir");
            File.WriteAllText(Path.Combine(right, "extra.txt"), "from-right");

            var entries = FolderDiffService.Compare(left, right, ["bin", "*.tmp"]);
            Assert.Equal(2, entries.Count);
            Assert.DoesNotContain(entries, e => e.RelativePath.Contains("bin", StringComparison.Ordinal) || e.RelativePath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

            var mirrored = FolderDiffService.MirrorLeftToRight(entries, left, right, deleteExtraRight: false);
            Assert.Equal(1, mirrored);
            Assert.Equal("from-left", File.ReadAllText(Path.Combine(right, "keep.txt")));
            Assert.True(File.Exists(Path.Combine(right, "extra.txt")));

            var session = new DiffDocumentSession("L", "R", "a\nb", "a\nc");
            Assert.True(session.MergeAll(leftToRight: true));
            Assert.Equal("a\nb", session.RightText);
            Assert.True(session.Undo());
            Assert.Equal("a\nc", session.RightText);
        }
        finally
        {
            if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true);
        }
    }
}
