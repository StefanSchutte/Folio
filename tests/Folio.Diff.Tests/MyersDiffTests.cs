using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Models;
using Folio.Diff.Core.Services;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class MyersDiffTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"folio_diff_t_{Guid.NewGuid():N}");

    public MyersDiffTests() => Directory.CreateDirectory(_tempDir);

    [Fact]
    public void Compute_IdenticalAndEmptyInputs_ReturnZeroChanges()
    {
        var empty = MyersDiff.Compute(string.Empty, string.Empty);
        Assert.True(empty.IsIdentical);
        Assert.Empty(empty.Unified);
        Assert.Empty(empty.SideBySide);
        Assert.Empty(empty.HunkRowIndices);

        var same = MyersDiff.Compute("alpha\nbeta\ngamma\n", "alpha\r\nbeta\r\ngamma\r\n");
        Assert.True(same.IsIdentical);
        Assert.Equal(3, same.UnchangedCount);
        Assert.Empty(same.HunkRowIndices);
    }

    [Fact]
    public void Compute_AllAddedAndAllRemoved()
    {
        var added = MyersDiff.Compute("", "one\ntwo");
        Assert.Equal(2, added.AddedCount);
        Assert.Equal(0, added.RemovedCount);
        Assert.Single(added.HunkRowIndices);
        Assert.All(added.SideBySide, r => Assert.Equal(DiffLineKind.Empty, r.LeftKind));

        var removed = MyersDiff.Compute("one\ntwo", "");
        Assert.Equal(0, removed.AddedCount);
        Assert.Equal(2, removed.RemovedCount);
        Assert.Single(removed.HunkRowIndices);
        Assert.All(removed.SideBySide, r => Assert.Equal(DiffLineKind.Empty, r.RightKind));
    }

    [Fact]
    public void Compute_MixedEdits_ProducesOptimalEditScriptAndHunks()
    {
        var left = "a\nb\nc\nd\ne\nf\ng";
        var right = "a\nB\nc\nd\ne\nx\ny\ng";

        var result = MyersDiff.Compute(left, right);
        Assert.Equal(2, result.RemovedCount); // b, f
        Assert.Equal(3, result.AddedCount);   // B, x, y
        Assert.Equal(5, result.UnchangedCount);
        Assert.Equal(2, result.HunkRowIndices.Count);

        // Hunk 1 pairs b -> B on the same side-by-side row
        var row1 = result.SideBySide[1];
        Assert.Equal(DiffLineKind.Removed, row1.LeftKind);
        Assert.Equal("b", row1.LeftText);
        Assert.Equal(DiffLineKind.Added, row1.RightKind);
        Assert.Equal("B", row1.RightText);

        // Reconstruct left & right from unified diff
        var rebuiltLeft = result.Unified.Where(l => l.Kind != DiffLineKind.Added).Select(l => l.Text).ToArray();
        var rebuiltRight = result.Unified.Where(l => l.Kind != DiffLineKind.Removed).Select(l => l.Text).ToArray();
        Assert.Equal(["a", "b", "c", "d", "e", "f", "g"], rebuiltLeft);
        Assert.Equal(["a", "B", "c", "d", "e", "x", "y", "g"], rebuiltRight);
    }

    [Fact]
    public void Compute_IgnoreWhitespaceAndIgnoreCase()
    {
        var left = "  public   class   Foo ";
        var right = "public class foo";

        Assert.False(MyersDiff.Compute(left, right).IsIdentical);
        Assert.False(MyersDiff.Compute(left, right, new DiffOptions(IgnoreWhitespace: true)).IsIdentical);
        Assert.False(MyersDiff.Compute(left, right, new DiffOptions(IgnoreCase: true)).IsIdentical);

        var both = MyersDiff.Compute(left, right, new DiffOptions(IgnoreWhitespace: true, IgnoreCase: true));
        Assert.True(both.IsIdentical);
        Assert.Equal(1, both.UnchangedCount);
    }

    [Fact]
    public void UnifiedPatch_FormatAndParseRoundTrip()
    {
        var left = "line1\nline2\nline3\nline4\n";
        var right = "line1\nline2-mod\nline3\nline3b\nline4\n";

        var result = MyersDiff.Compute(left, right);
        var patch = MyersDiff.FormatUnifiedPatch("old.txt", "new.txt", result, contextLines: 10);

        Assert.Contains("--- a/old.txt", patch, StringComparison.Ordinal);
        Assert.Contains("+++ b/new.txt", patch, StringComparison.Ordinal);
        Assert.Contains("@@ -1,4 +1,5 @@", patch, StringComparison.Ordinal);

        var parsed = DiffTextLoader.ParseUnifiedPatch(patch);
        Assert.Equal("old.txt", parsed.LeftTitle);
        Assert.Equal("new.txt", parsed.RightTitle);
        Assert.Equal(MyersDiff.SplitLines(left), MyersDiff.SplitLines(parsed.LeftText));
        Assert.Equal(MyersDiff.SplitLines(right), MyersDiff.SplitLines(parsed.RightText));
    }

    [Fact]
    public async Task DiffSession_SwapSaveAndOpenPatch()
    {
        var session = DiffDocumentModule.CreateNew(sample: true);
        Assert.False(session.Result.IsIdentical);
        var origAdded = session.Result.AddedCount;
        var origRemoved = session.Result.RemovedCount;

        session.Swap();
        Assert.True(session.IsDirty);
        Assert.Equal("RenderCache.v2.cs", session.LeftTitle);
        Assert.Equal(origRemoved, session.Result.AddedCount);
        Assert.Equal(origAdded, session.Result.RemovedCount);

        var patchPath = Path.Combine(_tempDir, "swap.patch");
        await session.SaveAsAsync(patchPath);
        Assert.False(session.IsDirty);
        Assert.True(File.Exists(patchPath));

        var module = new DiffDocumentModule();
        await using var reopened = (DiffDocumentSession)await module.OpenAsync(patchPath);
        Assert.Equal("RenderCache.v2.cs", reopened.LeftTitle);
        Assert.Equal("RenderCache.v1.cs", reopened.RightTitle);
        Assert.Equal(origRemoved, reopened.Result.AddedCount);
        Assert.Equal(origAdded, reopened.Result.RemovedCount);
    }

    [Fact]
    public void UnifiedPatch_PreservesSqlCommentLinesStartingWithDoubleDashAndIdenticalPatches()
    {
        var left = "-- old comment\nSELECT 1;\n";
        var right = "++ new marker\nSELECT 1;\n";

        var result = MyersDiff.Compute(left, right);
        var patch = MyersDiff.FormatUnifiedPatch("query.sql", "query2.sql", result);
        var parsed = DiffTextLoader.ParseUnifiedPatch(patch);

        Assert.Equal("query.sql", parsed.LeftTitle);
        Assert.Equal("query2.sql", parsed.RightTitle);
        Assert.Contains("-- old comment", parsed.LeftText, StringComparison.Ordinal);
        Assert.Contains("++ new marker", parsed.RightText, StringComparison.Ordinal);

        // Identical patch should parse as empty content, not file headers
        var identicalPatch = MyersDiff.FormatUnifiedPatch("a.txt", "b.txt", MyersDiff.Compute("same", "same"));
        var parsedIdentical = DiffTextLoader.ParseUnifiedPatch(identicalPatch);
        Assert.Equal("a.txt", parsedIdentical.LeftTitle);
        Assert.Equal("b.txt", parsedIdentical.RightTitle);
        Assert.Equal(string.Empty, parsedIdentical.LeftText);
        Assert.Equal(string.Empty, parsedIdentical.RightText);
    }

    [Fact]
    public void IgnoreCaseAndWhitespace_PreservesActualRightPaneText()
    {
        var result = MyersDiff.Compute("  Hello   World", "hello world", new DiffOptions(IgnoreWhitespace: true, IgnoreCase: true));
        Assert.True(result.IsIdentical);
        Assert.Single(result.SideBySide);
        Assert.Equal("  Hello   World", result.SideBySide[0].LeftText);
        Assert.Equal("hello world", result.SideBySide[0].RightText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
