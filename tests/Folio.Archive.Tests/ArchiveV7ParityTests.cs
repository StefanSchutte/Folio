using System.IO.Compression;
using System.Text;
using Folio.Archive.Core.Services;
using Xunit;

namespace Folio.Archive.Tests;

public sealed class ArchiveV7ParityTests
{
    [Fact]
    public async Task CreateBlankZip_NewFolder_Rename_MultiExtractDelete_Checksums_And_Convert_WorkEndToEnd()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_arc7_{Guid.NewGuid():N}");
        var outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(dir);
        try
        {
            var zipPath = Path.Combine(dir, "blank.zip");
            ArchiveService.CreateEmptyZip(zipPath);
            Assert.True(File.Exists(zipPath));

            var sampleA = Path.Combine(dir, "alpha.txt");
            var sampleB = Path.Combine(dir, "beta.txt");
            await File.WriteAllTextAsync(sampleA, "Hello Folio v7!", new UTF8Encoding(false));
            await File.WriteAllTextAsync(sampleB, "Second payload.", new UTF8Encoding(false));

            await using var session = new ArchiveDocumentSession(zipPath);
            await session.CreateFolderAsync("", "notes");
            await session.AddFileAsync(sampleA, "notes/", CompressionLevel.SmallestSize);
            await session.AddFileAsync(sampleB, "", CompressionLevel.NoCompression);
            Assert.Contains(session.Entries, e => e.FullName == "notes/alpha.txt");

            // Rename file inside ZIP
            var alpha = session.Entries.First(e => e.FullName == "notes/alpha.txt");
            await session.RenameEntryAsync(alpha, "renamed.txt");
            Assert.Contains(session.Entries, e => e.FullName == "notes/renamed.txt");
            Assert.DoesNotContain(session.Entries, e => e.FullName == "notes/alpha.txt");

            // Compute SHA-256 & CRC32 checksums
            var renamed = session.Entries.First(e => e.FullName == "notes/renamed.txt");
            var hash = await session.ComputeChecksumAsync(renamed);
            Assert.Equal(64, hash.Sha256Hex.Length);
            Assert.Equal(8, hash.Crc32Hex.Length);
            Assert.Equal("Hello Folio v7!".Length, hash.SizeBytes);

            // Replace entry (Edit-in-Place repack primitive)
            await File.WriteAllTextAsync(sampleA, "Updated in place!", new UTF8Encoding(false));
            ArchiveService.ReplaceEntryInZip(zipPath, "notes/renamed.txt", sampleA);
            var preview = ArchiveService.ReadEntryPreviewBytes(zipPath, "notes/renamed.txt");
            Assert.Equal("Updated in place!", Encoding.UTF8.GetString(preview));

            // Convert .zip -> .tar.gz -> verify entries survived
            var tarGzPath = Path.Combine(dir, "converted.tar.gz");
            await session.ConvertFormatAsync(tarGzPath, CompressionLevel.Optimal);
            Assert.True(File.Exists(tarGzPath));
            var tarEntries = ArchiveService.ListEntries(tarGzPath);
            Assert.Contains(tarEntries, e => e.FullName == "notes/renamed.txt");
            Assert.Contains(tarEntries, e => e.FullName == "beta.txt");

            // Multi-entry extract & multi-entry delete
            session.Reload();
            var toExtract = session.Entries.Where(e => !e.IsDirectory).ToList();
            var extracted = await session.ExtractEntriesAsync(toExtract, outDir);
            Assert.Equal(2, extracted);
            Assert.True(File.Exists(Path.Combine(outDir, "notes", "renamed.txt")));

            await session.DeleteEntriesAsync(toExtract);
            Assert.DoesNotContain(session.Entries, e => !e.IsDirectory);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
