using System.IO.Compression;
using System.Security.Cryptography;
using Folio.Archive.Core.Services;
using Xunit;

namespace Folio.Archive.Tests;

public sealed class ArchiveV8ParityTests
{
    [Fact]
    public void VaultCrypto_Aes256Gcm_RoundTrips_And_RejectsWrongPassword()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_arc_v8_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var zip = Path.Combine(dir, "secret.zip");
            ArchiveService.CreateSampleZip(zip);
            var vault = Path.Combine(dir, "secret.fvault");
            var restored = Path.Combine(dir, "restored.zip");

            ArchiveVaultCrypto.EncryptFileToVault(zip, vault, "UltraSecret#2026");
            Assert.True(File.Exists(vault));
            Assert.NotEqual(File.ReadAllBytes(zip), File.ReadAllBytes(vault));

            Assert.ThrowsAny<CryptographicException>(() =>
                ArchiveVaultCrypto.DecryptVaultToFile(vault, restored, "WrongPassword"));

            ArchiveVaultCrypto.DecryptVaultToFile(vault, restored, "UltraSecret#2026");
            Assert.Equal(File.ReadAllBytes(zip), File.ReadAllBytes(restored));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SplitAndRejoin_MultiVolumeParts_RestoresBitExactArchive()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_split_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var src = Path.Combine(dir, "bundle.bin");
            var payload = new byte[5000];
            Random.Shared.NextBytes(payload);
            File.WriteAllBytes(src, payload);

            var parts = ArchiveVaultCrypto.SplitArchive(src, chunkSizeBytes: 2048);
            Assert.Equal(3, parts.Count);
            Assert.EndsWith(".001", parts[0]);

            var rejoined = Path.Combine(dir, "rejoined.bin");
            var count = ArchiveVaultCrypto.RejoinMultiVolume(parts[0], rejoined);
            Assert.Equal(3, count);
            Assert.Equal(payload, File.ReadAllBytes(rejoined));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ZipComment_And_DuplicateDetector_WorkCleanly()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"folio_dedup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var zip = Path.Combine(dir, "dupes.zip");
            using (var arc = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                void Add(string name, string text)
                {
                    using var sw = new StreamWriter(arc.CreateEntry(name).Open());
                    sw.Write(text);
                }
                Add("a.txt", "identical-payload-12345");
                Add("sub/b.txt", "identical-payload-12345");
                Add("unique.txt", "something-else");
            }

            ArchiveVaultCrypto.WriteZipComment(zip, "Signed release archive v8.0");
            Assert.Equal("Signed release archive v8.0", ArchiveVaultCrypto.ReadZipComment(zip));

            var groups = ArchiveVaultCrypto.FindDuplicateEntries(zip);
            Assert.Single(groups);
            Assert.Equal(2, groups[0].EntryPaths.Count);
        }
        finally { Directory.Delete(dir, true); }
    }
}
