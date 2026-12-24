using System.IO.Compression;
using System.Text;
using Folio.Archive.Core.Models;
using Folio.Archive.Core.Services;
using Xunit;

namespace Folio.Archive.Tests;

public sealed class ArchiveV10ParityTests
{
    [Fact]
    public void PlainGzip_List_Preview_Verify_Checksum_And_Extract_Work()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_arc_gz_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var gzPath = Path.Combine(tmpDir, "server.log.gz");
            const string payload = "INFO Boot complete\nERROR Timeout connecting to cache\n";
            using (var fs = File.Create(gzPath))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
                gz.Write(Encoding.UTF8.GetBytes(payload));

            Assert.Equal(ArchiveKind.Gzip, ArchiveService.DetectKind(gzPath));
            var entries = ArchiveService.ListEntries(gzPath);
            var single = Assert.Single(entries);
            Assert.Equal("server.log", single.Name);
            Assert.Equal(payload.Length, single.SizeBytes);

            Assert.True(ArchiveService.VerifyIntegrity(gzPath).IsValid);
            var grep = ArchiveService.SearchTextInArchive(gzPath, "Timeout");
            Assert.Single(grep);
            Assert.Equal(2, grep[0].LineNumber);

            var outDir = Path.Combine(tmpDir, "out");
            Assert.Equal(1, ArchiveService.ExtractAll(gzPath, outDir, ExtractConflictPolicy.AutoSubfolder));
            var extracted = Path.Combine(outDir, "server.log", "server.log");
            Assert.True(File.Exists(extracted));
            Assert.Equal(payload, File.ReadAllText(extracted));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public async Task RecursiveFolderAdd_ContentGrep_ConflictSkip_And_Dedup_Work()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_arc_v10_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var srcFolder = Path.Combine(tmpDir, "pkg");
            Directory.CreateDirectory(Path.Combine(srcFolder, "sub"));
            File.WriteAllText(Path.Combine(srcFolder, "a.txt"), "hello world\nneedle line\n");
            File.WriteAllText(Path.Combine(srcFolder, "sub", "dup.txt"), "hello world\nneedle line\n");

            var zipPath = Path.Combine(tmpDir, "test.zip");
            ArchiveService.CreateEmptyZip(zipPath);
            await using var session = new ArchiveDocumentSession(zipPath);
            await session.AddFolderAsync(srcFolder, "");

            Assert.Contains(session.Entries, e => e.FullName == "pkg/a.txt");
            Assert.Contains(session.Entries, e => e.FullName == "pkg/sub/dup.txt");

            var matches = await session.SearchContentAsync("needle");
            Assert.Equal(2, matches.Count);

            var removed = await session.DeleteDuplicateEntriesAsync();
            Assert.Equal(1, removed);
            Assert.Single(session.Entries, e => !e.IsDirectory);

            // Test ExtractConflictPolicy.Skip
            var extractDir = Path.Combine(tmpDir, "extract");
            Directory.CreateDirectory(Path.Combine(extractDir, "pkg"));
            var existing = Path.Combine(extractDir, "pkg", "a.txt");
            File.WriteAllText(existing, "KEEP_ME");
            await session.ExtractAllAsync(extractDir, ExtractConflictPolicy.Skip);
            Assert.Equal("KEEP_ME", File.ReadAllText(existing));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }
}
