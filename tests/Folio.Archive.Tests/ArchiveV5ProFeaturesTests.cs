using System.Text;
using Folio.Archive.Core.Services;
using Xunit;

namespace Folio.Archive.Tests;

public sealed class ArchiveV5ProFeaturesTests
{
    [Fact]
    public void CreateArchiveFromFolder_VerifyIntegrity_AndReadPreview_ZipAndTarGz()
    {
        var root = Path.Combine(Path.GetTempPath(), $"folio_arch5_{Guid.NewGuid():N}");
        var srcDir = Path.Combine(root, "src");
        Directory.CreateDirectory(Path.Combine(srcDir, "docs"));

        try
        {
            File.WriteAllText(Path.Combine(srcDir, "README.md"), "# Hello Archive v5");
            File.WriteAllText(Path.Combine(srcDir, "docs", "notes.txt"), "Nested content");

            var zipPath = Path.Combine(root, "pack.zip");
            ArchiveService.CreateArchiveFromFolder(srcDir, zipPath);
            var zipVerify = ArchiveService.VerifyIntegrity(zipPath);
            Assert.True(zipVerify.IsValid);
            Assert.Equal(2, zipVerify.VerifiedEntries);

            var previewBytes = ArchiveService.ReadEntryPreviewBytes(zipPath, "README.md", 1024);
            Assert.Contains("# Hello Archive v5", Encoding.UTF8.GetString(previewBytes), StringComparison.Ordinal);

            var tgzPath = Path.Combine(root, "pack.tar.gz");
            ArchiveService.CreateArchiveFromFolder(srcDir, tgzPath);
            var tgzVerify = ArchiveService.VerifyIntegrity(tgzPath);
            Assert.True(tgzVerify.IsValid);
            Assert.Equal(2, tgzVerify.VerifiedEntries);

            var nestedBytes = ArchiveService.ReadEntryPreviewBytes(tgzPath, "docs/notes.txt", 1024);
            Assert.Contains("Nested content", Encoding.UTF8.GetString(nestedBytes), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
