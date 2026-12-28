using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using Folio.Archive.Core.Models;
using Folio.Archive.Core.Services;
using Xunit;

namespace Folio.Archive.Tests;

public sealed class ArchiveV11ParityTests
{
    [Theory]
    [InlineData(true)]  // WinZip AES-256 (AE-2)
    [InlineData(false)] // Legacy PKWARE ZipCrypto
    public void PasswordProtectedZip_RoundTripsEntries_AndRejectsWrongPassword(bool useAes256)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_enczip_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var srcDir = Path.Combine(tempDir, "src");
            Directory.CreateDirectory(Path.Combine(srcDir, "sub"));
            File.WriteAllText(Path.Combine(srcDir, "secret.txt"), "Top secret payload for Folio v11!");
            File.WriteAllText(Path.Combine(srcDir, "sub", "data.json"), "{\"ok\":true,\"items\":[1,2,3]}");

            var zipPath = Path.Combine(tempDir, useAes256 ? "aes256.zip" : "zipcrypto.zip");
            EncryptedZipCodec.CreateEncryptedZip(srcDir, zipPath, "CorrectHorseBattery99!", useAes256);

            Assert.True(EncryptedZipCodec.IsEncryptedZip(zipPath));
            var entries = ArchiveService.ListEntries(zipPath);
            Assert.Contains(entries, e => e.FullName == "secret.txt");
            Assert.Contains(entries, e => e.FullName == "sub/data.json");

            // Wrong password must fail
            Assert.ThrowsAny<CryptographicException>(() =>
                EncryptedZipCodec.ReadEntryBytes(zipPath, "secret.txt", "WrongPassword!"));

            // Correct password extracts cleanly
            var outDir = Path.Combine(tempDir, "out");
            var count = ArchiveService.ExtractAll(zipPath, outDir, ExtractConflictPolicy.Overwrite, "CorrectHorseBattery99!");
            Assert.Equal(2, count);
            Assert.Equal("Top secret payload for Folio v11!", File.ReadAllText(Path.Combine(outDir, "secret.txt")));
            Assert.Contains("\"ok\":true", File.ReadAllText(Path.Combine(outDir, "sub", "data.json")), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void StreamingFvaultV2_EncryptsAndDecryptsMultiChunkFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_fvault2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var srcPath = Path.Combine(tempDir, "large.bin");
            var vaultPath = Path.Combine(tempDir, "large.fvault");
            var decPath = Path.Combine(tempDir, "restored.bin");

            // 32 KB random payload encrypted with 8 KB chunks (4 chunks)
            var payload = RandomNumberGenerator.GetBytes(32 * 1024 + 333);
            File.WriteAllBytes(srcPath, payload);

            ArchiveVaultCrypto.EncryptFileToVaultStreaming(srcPath, vaultPath, "StreamVaultPass!", chunkSize: 8192);
            var header = File.ReadAllBytes(vaultPath)[..8];
            Assert.Equal("FVAULT02", Encoding.ASCII.GetString(header));

            ArchiveVaultCrypto.DecryptVaultToFile(vaultPath, decPath, "StreamVaultPass!");
            Assert.Equal(payload, File.ReadAllBytes(decPath));

            // Wrong passphrase fails GCM tag verification
            Assert.ThrowsAny<CryptographicException>(() =>
                ArchiveVaultCrypto.DecryptVaultToFile(vaultPath, decPath + ".bad", "BadPass!"));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ExtendedFormats_Zstd_TarZst_SevenZip_Rar5_AndHexDump_WorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_extfmt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1) .zst single file (Raw + RLE)
            var zstPath = Path.Combine(tempDir, "notes.txt.zst");
            var zstText = "Hello RFC 8878 Zstandard from Folio v11!";
            ExtendedArchiveFormats.CompressToZstd(Encoding.UTF8.GetBytes(zstText), zstPath);
            Assert.Equal(ArchiveKind.Zstd, ArchiveService.DetectKind(zstPath));
            var zstEntries = ArchiveService.ListEntries(zstPath);
            Assert.Single(zstEntries);
            Assert.Equal("notes.txt", zstEntries[0].Name);
            Assert.Equal(zstText, Encoding.UTF8.GetString(ArchiveService.ReadEntryPreviewBytes(zstPath, "notes.txt")));

            // 2) .tar.zst multi-file archive
            var tarSrcDir = Path.Combine(tempDir, "tarsrc");
            Directory.CreateDirectory(tarSrcDir);
            File.WriteAllText(Path.Combine(tarSrcDir, "a.txt"), "Alpha");
            File.WriteAllText(Path.Combine(tarSrcDir, "b.txt"), "Bravo");
            var rawTar = Path.Combine(tempDir, "bundle.tar");
            TarFile.CreateFromDirectory(tarSrcDir, rawTar, includeBaseDirectory: false);
            var tarZstPath = Path.Combine(tempDir, "bundle.tar.zst");
            ExtendedArchiveFormats.CompressToZstd(File.ReadAllBytes(rawTar), tarZstPath);
            Assert.Equal(ArchiveKind.TarZstd, ArchiveService.DetectKind(tarZstPath));
            var tzEntries = ArchiveService.ListEntries(tarZstPath);
            Assert.Contains(tzEntries, e => e.Name == "a.txt");
            Assert.Equal("Bravo", Encoding.UTF8.GetString(ArchiveService.ReadEntryPreviewBytes(tarZstPath, "b.txt")));

            // 3) .7z pure-C# store archive
            var szPath = Path.Combine(tempDir, "pack.7z");
            ExtendedArchiveFormats.CreateStore7z([
                ("readme.md", Encoding.UTF8.GetBytes("# 7z OK")),
                ("dir/val.txt", Encoding.UTF8.GetBytes("12345"))
            ], szPath);
            Assert.Equal(ArchiveKind.SevenZip, ArchiveService.DetectKind(szPath));
            var szEntries = ArchiveService.ListEntries(szPath);
            Assert.Equal(2, szEntries.Count);
            Assert.Equal("12345", Encoding.UTF8.GetString(ArchiveService.ReadEntryPreviewBytes(szPath, "dir/val.txt")));

            // 4) .rar RAR5 store archive
            var rarPath = Path.Combine(tempDir, "pack.rar");
            ExtendedArchiveFormats.CreateStoreRar5([
                ("hello.txt", Encoding.UTF8.GetBytes("RAR5 Native OK!"))
            ], rarPath);
            Assert.Equal(ArchiveKind.Rar, ArchiveService.DetectKind(rarPath));
            var rarEntries = ArchiveService.ListEntries(rarPath);
            Assert.Single(rarEntries);
            Assert.Equal("RAR5 Native OK!", Encoding.UTF8.GetString(ArchiveService.ReadEntryPreviewBytes(rarPath, "hello.txt")));

            // 5) Hex binary preview dump
            var hex = ExtendedArchiveFormats.FormatHexDump([0x50, 0x4B, 0x03, 0x04, 0x00, 0x41, 0x42]);
            Assert.Contains("00000000  50 4B 03 04 00 41 42", hex, StringComparison.Ordinal);
            Assert.Contains("|PK...AB|", hex, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void V12Fixes_AllFiveCoreOperationsWorkAcross7zRarTarZstEncryptedZipAndVault()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"folio_arc_v12_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var dupBytes = Encoding.UTF8.GetBytes("duplicate needle content\nsecond line");

            // 1) .7z with duplicate entries
            var szPath = Path.Combine(tempDir, "multi.7z");
            ExtendedArchiveFormats.CreateStore7z([
                ("a.txt", dupBytes),
                ("sub/b.txt", dupBytes),
                ("c.txt", Encoding.UTF8.GetBytes("unique payload"))
            ], szPath);
            var szOut = Path.Combine(tempDir, "sz_sel");
            Assert.Equal(1, ArchiveService.ExtractEntries(szPath, [ArchiveService.ListEntries(szPath).First(e => e.FullName == "sub/b.txt")], szOut));
            Assert.True(File.Exists(Path.Combine(szOut, "sub", "b.txt")));
            Assert.NotEmpty(ArchiveService.SearchTextInArchive(szPath, "needle"));
            Assert.Equal(dupBytes.Length, ArchiveService.ComputeEntryChecksum(szPath, "a.txt").SizeBytes);
            Assert.True(ArchiveService.VerifyIntegrity(szPath).IsValid);
            Assert.Single(ArchiveVaultCrypto.FindDuplicateEntries(szPath));

            // 2) .rar with duplicate entries
            var rarPath = Path.Combine(tempDir, "multi.rar");
            ExtendedArchiveFormats.CreateStoreRar5([("x.txt", dupBytes), ("y.txt", dupBytes)], rarPath);
            Assert.NotEmpty(ArchiveService.SearchTextInArchive(rarPath, "needle"));
            Assert.True(ArchiveService.VerifyIntegrity(rarPath).IsValid);
            Assert.Single(ArchiveVaultCrypto.FindDuplicateEntries(rarPath));
            Assert.Equal(dupBytes.Length, ArchiveService.ComputeEntryChecksum(rarPath, "x.txt").SizeBytes);

            // 3) .tzst (.tar.zst)
            var srcDir = Path.Combine(tempDir, "src");
            Directory.CreateDirectory(srcDir);
            File.WriteAllBytes(Path.Combine(srcDir, "one.txt"), dupBytes);
            File.WriteAllBytes(Path.Combine(srcDir, "two.txt"), dupBytes);
            var rawTar = Path.Combine(tempDir, "t.tar");
            TarFile.CreateFromDirectory(srcDir, rawTar, includeBaseDirectory: false);
            var tzstPath = Path.Combine(tempDir, "bundle.tzst");
            ExtendedArchiveFormats.CompressToZstd(File.ReadAllBytes(rawTar), tzstPath);
            Assert.Equal(ArchiveKind.TarZstd, ArchiveService.DetectKind(tzstPath));
            Assert.NotEmpty(ArchiveService.SearchTextInArchive(tzstPath, "needle"));
            Assert.True(ArchiveService.VerifyIntegrity(tzstPath).IsValid);
            Assert.Single(ArchiveVaultCrypto.FindDuplicateEntries(tzstPath));

            // 4) Password-protected AES-256 ZIP — all 5 ops + ConvertArchiveFormat with password
            var encZip = Path.Combine(tempDir, "locked.zip");
            EncryptedZipCodec.CreateEncryptedZip(srcDir, encZip, "Pass1234!", useAes256: true);
            Assert.NotEmpty(ArchiveService.SearchTextInArchive(encZip, "needle", password: "Pass1234!"));
            Assert.Equal(dupBytes.Length, ArchiveService.ComputeEntryChecksum(encZip, "one.txt", password: "Pass1234!").SizeBytes);
            Assert.True(ArchiveService.VerifyIntegrity(encZip, password: "Pass1234!").IsValid);
            Assert.False(ArchiveService.VerifyIntegrity(encZip, password: "Wrong!").IsValid);
            Assert.Single(ArchiveVaultCrypto.FindDuplicateEntries(encZip, password: "Pass1234!"));
            var convertedTar = Path.Combine(tempDir, "converted.tar.gz");
            ArchiveService.ConvertArchiveFormat(encZip, convertedTar, password: "Pass1234!");
            Assert.Equal(2, ArchiveService.ListEntries(convertedTar).Count(e => !e.IsDirectory));

            // 5) .fvault VerifyIntegrity & ComputeEntryChecksum do not crash into TarReader
            var vaultPath = Path.Combine(tempDir, "box.fvault");
            ArchiveVaultCrypto.EncryptFileToVault(rawTar, vaultPath, "VaultPass!");
            Assert.True(ArchiveService.VerifyIntegrity(vaultPath).IsValid);
            Assert.True(ArchiveService.VerifyIntegrity(vaultPath, password: "VaultPass!").IsValid);
            Assert.False(ArchiveService.VerifyIntegrity(vaultPath, password: "Wrong!").IsValid);
            Assert.True(ArchiveService.ComputeEntryChecksum(vaultPath, "Encrypted Vault").SizeBytes > 0);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
