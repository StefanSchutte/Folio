using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Folio.Archive.Core.Services;

public sealed record ArchiveDuplicateGroup(string Sha256Hex, long SizeBytes, IReadOnlyList<string> EntryPaths);

/// <summary>
/// Folio v8.0 Pro Archive tools:
/// - AES-256-GCM Encrypted Vault (.fvault) with PBKDF2-SHA256 key derivation (encrypts filenames + payloads)
/// - Multi-volume archive splitting (.001, .002, ...) and rejoining
/// - Native ZIP archive comment read/write
/// - SHA-256 exact duplicate entry detector
/// </summary>
public static class ArchiveVaultCrypto
{
    private static readonly byte[] Magic = "FVAULT01"u8.ToArray();
    private const int SaltLen = 16;
    private const int NonceLen = 12;
    private const int TagLen = 16;
    private const int Pbkdf2Iterations = 100_000;

    public static void EncryptFileToVault(string sourceFilePath, string destVaultPath, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password must not be empty.", nameof(password));

        var plaintext = File.ReadAllBytes(sourceFilePath);
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagLen];

        try
        {
            using var gcm = new AesGcm(key, TagLen);
            gcm.Encrypt(nonce, plaintext, ciphertext, tag, Magic);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var fullDest = Path.GetFullPath(destVaultPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        using var fs = File.Create(fullDest);
        fs.Write(Magic);
        fs.Write(salt);
        fs.Write(nonce);
        fs.Write(tag);
        fs.Write(ciphertext);
    }

    public static void DecryptVaultToFile(string vaultPath, string destFilePath, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password must not be empty.", nameof(password));

        var raw = File.ReadAllBytes(vaultPath);
        var headerLen = Magic.Length + SaltLen + NonceLen + TagLen;
        if (raw.Length < headerLen || !raw.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("Not a valid Folio AES-256-GCM vault (.fvault) file.");

        var salt = raw.AsSpan(Magic.Length, SaltLen);
        var nonce = raw.AsSpan(Magic.Length + SaltLen, NonceLen);
        var tag = raw.AsSpan(Magic.Length + SaltLen + NonceLen, TagLen);
        var ciphertext = raw.AsSpan(headerLen);

        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var gcm = new AesGcm(key, TagLen);
            gcm.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var fullDest = Path.GetFullPath(destFilePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        File.WriteAllBytes(fullDest, plaintext);
    }

    public static IReadOnlyList<string> SplitArchive(string sourcePath, long chunkSizeBytes)
    {
        if (chunkSizeBytes < 1024)
            throw new ArgumentOutOfRangeException(nameof(chunkSizeBytes), "Chunk size must be at least 1 KB.");

        var fullSrc = Path.GetFullPath(sourcePath);
        var parts = new List<string>();
        var buffer = new byte[65536];
        using var src = File.OpenRead(fullSrc);
        var partIndex = 1;
        while (src.Position < src.Length || partIndex == 1)
        {
            var partPath = string.Create(CultureInfo.InvariantCulture, $"{fullSrc}.{partIndex:D3}");
            long remaining = chunkSizeBytes;
            using (var dst = File.Create(partPath))
            {
                while (remaining > 0)
                {
                    var toRead = (int)Math.Min(buffer.Length, remaining);
                    var n = src.Read(buffer, 0, toRead);
                    if (n <= 0) break;
                    dst.Write(buffer, 0, n);
                    remaining -= n;
                }
            }
            parts.Add(partPath);
            partIndex++;
            if (src.Position >= src.Length) break;
        }
        return parts;
    }

    public static int RejoinMultiVolume(string firstPartPath, string destinationPath)
    {
        var fullFirst = Path.GetFullPath(firstPartPath);
        var ext = Path.GetExtension(fullFirst);
        if (ext.Length != 4 || !int.TryParse(ext[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            throw new InvalidDataException("Select the .001 volume file to rejoin.");

        var basePrefix = fullFirst[..^4];
        var parts = new List<string>();
        for (var i = 1; i <= 999; i++)
        {
            var candidate = string.Create(CultureInfo.InvariantCulture, $"{basePrefix}.{i:D3}");
            if (!File.Exists(candidate)) break;
            parts.Add(candidate);
        }
        if (parts.Count == 0)
            throw new FileNotFoundException("No sequential multi-volume parts found.");

        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        using var dst = File.Create(fullDest);
        foreach (var p in parts)
        {
            using var src = File.OpenRead(p);
            src.CopyTo(dst);
        }
        return parts.Count;
    }

    public static string ReadZipComment(string zipPath)
    {
        if (ArchiveService.DetectKind(zipPath) != Models.ArchiveKind.Zip) return string.Empty;
        using var zip = ZipFile.OpenRead(zipPath);
        return zip.Comment ?? string.Empty;
    }

    public static void WriteZipComment(string zipPath, string comment)
    {
        if (ArchiveService.DetectKind(zipPath) != Models.ArchiveKind.Zip)
            throw new InvalidOperationException("Archive comments are only supported on .zip archives.");
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        zip.Comment = comment ?? string.Empty;
    }

    public static IReadOnlyList<ArchiveDuplicateGroup> FindDuplicateEntries(string archivePath)
    {
        var kind = ArchiveService.DetectKind(archivePath);
        if (kind is Models.ArchiveKind.Gzip or Models.ArchiveKind.Vault)
            return [];

        var byHash = new Dictionary<string, (long Size, List<string> Paths)>(StringComparer.Ordinal);
        var buf = new byte[32768];

        void HashAndRecord(string fullName, Stream? stream)
        {
            if (stream is null) return;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                sha.AppendData(buf, 0, n);
                size += n;
            }
            var hex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            if (!byHash.TryGetValue(hex, out var bucket))
            {
                bucket = (size, []);
                byHash[hex] = bucket;
            }
            bucket.Paths.Add(fullName);
        }

        if (kind == Models.ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                var norm = e.FullName.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrEmpty(norm) || norm.EndsWith('/')) continue;
                try
                {
                    using var s = e.Open();
                    HashAndRecord(norm, s);
                }
                catch { /* skip unreadable */ }
            }
        }
        else
        {
            // Single-pass O(N) scan for .tar and .tar.gz!
            using var fs = File.OpenRead(archivePath);
            using Stream stream = kind == Models.ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var reader = new TarReader(stream);
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    continue;
                var norm = entry.Name.Replace('\\', '/').TrimStart('/');
                if (norm.StartsWith("./", StringComparison.Ordinal)) norm = norm[2..];
                try
                {
                    HashAndRecord(norm, entry.DataStream);
                }
                catch { /* skip unreadable */ }
            }
        }

        return byHash
            .Where(kv => kv.Value.Paths.Count > 1)
            .Select(kv => new ArchiveDuplicateGroup(kv.Key, kv.Value.Size, kv.Value.Paths))
            .OrderByDescending(g => g.SizeBytes * g.EntryPaths.Count)
            .ToList();
    }
}
