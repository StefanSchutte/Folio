using Folio.Diff.Core.Engine;
using Folio.Diff.Core.IO;
using Folio.Diff.Core.Models;
using Xunit;

namespace Folio.Diff.Tests;

public sealed class DiffV8ParityTests
{
    [Fact]
    public void DiffOptions_IgnoreBlankLines_And_IgnoreRegex_SuppressNoise()
    {
        var left = "2026-01-01 INFO Server started\n\nReady";
        var right = "2026-12-24 INFO Server started\nReady";

        var strict = MyersDiff.Compute(left, right);
        Assert.False(strict.IsIdentical);

        var filtered = MyersDiff.Compute(left, right, new DiffOptions(
            IgnoreBlankLines: true,
            IgnoreRegexPattern: @"\d{4}-\d{2}-\d{2}"));
        Assert.True(filtered.IsIdentical);
    }

    [Fact]
    public void BinaryHexDiff_FormatsHexDump_And_CountsChangedBytes()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_hex_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var a = Path.Combine(dir, "a.bin");
            var b = Path.Combine(dir, "b.bin");
            File.WriteAllBytes(a, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            File.WriteAllBytes(b, [0x89, 0x50, 0x4E, 0x47, 0xFF, 0x0A, 0x1A, 0x00]);

            var summary = DiffProExporter.CompareBinaryHex(a, b);
            Assert.Equal(2, summary.ChangedBytes);
            Assert.Contains("89 50 4E 47", summary.LeftHex);
            Assert.Contains("PNG", summary.LeftHex);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ExportHtmlReport_GeneratesStandaloneDiffHtml()
    {
        var outPath = Path.Combine(Path.GetTempPath(), $"folio_diff_{Guid.NewGuid():N}.html");
        try
        {
            var res = MyersDiff.Compute("var x = 1;", "var x = 2;");
            DiffProExporter.ExportHtmlReport("a.cs", "b.cs", res, outPath);
            var html = File.ReadAllText(outPath);
            Assert.Contains("<!DOCTYPE html>", html);
            Assert.Contains("<mark class=\"add\">2</mark>", html);
            Assert.Contains("a.cs", html);
        }
        finally { if (File.Exists(outPath)) File.Delete(outPath); }
    }
}
