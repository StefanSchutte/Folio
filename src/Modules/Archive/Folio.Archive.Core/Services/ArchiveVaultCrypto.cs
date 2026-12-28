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
    private static readonly byte[] MagicV1 = "FVAULT01"u8.ToArray();
    private static readonly byte[] MagicV2 = "FVAULT02"u8.ToArray();
    private const int SaltLen = 16;
    private const int NonceLen = 12;
    private const int TagLen = 16;
    private const int Pbkdf2Iterations = 100_000;
    private const int DefaultChunkSize = 1024 * 1024; // 1 MB streaming chunks

    public static void EncryptFileToVault(string sourceFilePath, string destVaultPath, string password)
        => EncryptFileToVaultStreaming(sourceFilePath, destVaultPath, password, DefaultChunkSize);

    /// <summary>
    /// Streams a file of arbitrary size into an authenticated chunked AES-256-GCM vault (FVAULT02)
    /// using constant O(chunkSize) memory instead of loading the entire file into RAM.
    /// </summary>
    public static void EncryptFileToVaultStreaming(string sourceFilePath, string destVaultPath, string password, int chunkSize = DefaultChunkSize)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password must not be empty.", nameof(password));
        chunkSize = Math.Clamp(chunkSize, 4096, 8 * 1024 * 1024);

        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var baseNonce = RandomNumberGenerator.GetBytes(NonceLen);
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);

        var fullDest = Path.GetFullPath(destVaultPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using (var src = File.OpenRead(sourceFilePath))
            using (var dst = File.Create(tempPath))
            using (var gcm = new AesGcm(key, TagLen))
            {
                dst.Write(MagicV2);
                dst.Write(salt);
                dst.Write(baseNonce);
                Span<byte> chunkSizeLe = stackalloc byte[4];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(chunkSizeLe, chunkSize);
                dst.Write(chunkSizeLe);

                var plainBuf = new byte[chunkSize];
                var cipherBuf = new byte[chunkSize];
                var tag = new byte[TagLen];
                Span<byte> chunkNonce = stackalloc byte[NonceLen];
                Span<byte> aad = stackalloc byte[MagicV2.Length + 9];
                Span<byte> lenLe = stackalloc byte[4];

                long chunkIndex = 0;
                while (true)
                {
                    var read = ReadExactOrEof(src, plainBuf);
                    var isFinal = src.Position >= src.Length;
                    DeriveChunkNonce(baseNonce, chunkIndex, chunkNonce);
                    BuildChunkAad(MagicV2, chunkIndex, isFinal, aad);

                    gcm.Encrypt(chunkNonce, plainBuf.AsSpan(0, read), cipherBuf.AsSpan(0, read), tag, aad);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(lenLe, read);
                    dst.Write(lenLe);
                    dst.Write(tag);
                    if (read > 0) dst.Write(cipherBuf, 0, read);

                    chunkIndex++;
                    if (isFinal) break;
                }
            }

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { /* ignore */ } }
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static void DecryptVaultToFile(string vaultPath, string destFilePath, string password)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password must not be empty.", nameof(password));

        var fullDest = Path.GetFullPath(destFilePath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        byte[]? key = null;
        try
        {
            using (var src = File.OpenRead(vaultPath))
            {
                var magicBuf = new byte[8];
                if (ReadExactOrEof(src, magicBuf) < 8)
                    throw new InvalidDataException("Not a valid Folio AES-256-GCM vault (.fvault) file.");

                if (magicBuf.AsSpan().SequenceEqual(MagicV2))
                {
                    var salt = new byte[SaltLen];
                    var baseNonce = new byte[NonceLen];
                    var chunkSizeBuf = new byte[4];
                    if (ReadExactOrEof(src, salt) < SaltLen || ReadExactOrEof(src, baseNonce) < NonceLen || ReadExactOrEof(src, chunkSizeBuf) < 4)
                        throw new InvalidDataException("Truncated FVAULT02 header.");

                    var chunkSize = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(chunkSizeBuf);
                    if (chunkSize < 1 || chunkSize > 64 * 1024 * 1024)
                        throw new InvalidDataException("Invalid FVAULT02 chunk size.");

                    key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
                    using var gcm = new AesGcm(key, TagLen);
                    using var dst = File.Create(tempPath);

                    var cipherBuf = new byte[chunkSize];
                    var plainBuf = new byte[chunkSize];
                    var tag = new byte[TagLen];
                    var lenBuf = new byte[4];
                    Span<byte> chunkNonce = stackalloc byte[NonceLen];
                    Span<byte> aad = stackalloc byte[MagicV2.Length + 9];

                    long chunkIndex = 0;
                    while (src.Position < src.Length)
                    {
                        if (ReadExactOrEof(src, lenBuf) < 4 || ReadExactOrEof(src, tag) < TagLen)
                            throw new InvalidDataException("Truncated FVAULT02 chunk.");

                        var len = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                        if (len < 0 || len > chunkSize)
                            throw new InvalidDataException("Corrupt FVAULT02 chunk length.");
                        if (len > 0 && ReadExactOrEof(src, cipherBuf.AsSpan(0, len)) < len)
                            throw new InvalidDataException("Truncated FVAULT02 chunk payload.");

                        var isFinal = src.Position >= src.Length;
                        DeriveChunkNonce(baseNonce, chunkIndex, chunkNonce);
                        BuildChunkAad(MagicV2, chunkIndex, isFinal, aad);
                        gcm.Decrypt(chunkNonce, cipherBuf.AsSpan(0, len), tag, plainBuf.AsSpan(0, len), aad);
                        if (len > 0) dst.Write(plainBuf, 0, len);
                        chunkIndex++;
                    }
                }
                else if (magicBuf.AsSpan().SequenceEqual(MagicV1))
                {
                    var salt = new byte[SaltLen];
                    var nonce = new byte[NonceLen];
                    var tag = new byte[TagLen];
                    if (ReadExactOrEof(src, salt) < SaltLen || ReadExactOrEof(src, nonce) < NonceLen || ReadExactOrEof(src, tag) < TagLen)
                        throw new InvalidDataException("Truncated FVAULT01 header.");

                    var remaining = (int)(src.Length - src.Position);
                    var ciphertext = new byte[remaining];
                    if (remaining > 0 && ReadExactOrEof(src, ciphertext) < remaining)
                        throw new InvalidDataException("Truncated FVAULT01 payload.");

                    key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
                    var plaintext = new byte[remaining];
                    using var gcm = new AesGcm(key, TagLen);
                    gcm.Decrypt(nonce, ciphertext, tag, plaintext, MagicV1);
                    File.WriteAllBytes(tempPath, plaintext);
                }
                else
                {
                    throw new InvalidDataException("Not a valid Folio AES-256-GCM vault (.fvault) file.");
                }
            }

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { /* ignore */ } }
            throw;
        }
        finally
        {
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }

    private static int ReadExactOrEof(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = stream.Read(buffer[total..]);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static void DeriveChunkNonce(ReadOnlySpan<byte> baseNonce, long chunkIndex, Span<byte> dest)
    {
        baseNonce.CopyTo(dest);
        Span<byte> idxBytes = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(idxBytes, chunkIndex);
        for (var i = 0; i < 8; i++)
            dest[4 + i] ^= idxBytes[i];
    }

    private static void BuildChunkAad(ReadOnlySpan<byte> magic, long chunkIndex, bool isFinal, Span<byte> dest)
    {
        magic.CopyTo(dest);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(dest[magic.Length..], chunkIndex);
        dest[magic.Length + 8] = isFinal ? (byte)1 : (byte)0;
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

    public static bool VerifyVaultHeader(string vaultPath, string? password = null)
    {
        if (!File.Exists(vaultPath)) return false;
        using var fs = File.OpenRead(vaultPath);
        if (fs.Length < 8 + SaltLen + NonceLen + TagLen) return false;
        var magic = new byte[8];
        if (ReadExactOrEof(fs, magic) < 8) return false;
        var isV1 = magic.AsSpan().SequenceEqual(MagicV1);
        var isV2 = magic.AsSpan().SequenceEqual(MagicV2);
        if (!isV1 && !isV2) return false;

        if (!string.IsNullOrEmpty(password))
        {
            var tmpOut = Path.Combine(Path.GetTempPath(), $"folio_vault_verify_{Guid.NewGuid():N}.tmp");
            try
            {
                DecryptVaultToFile(vaultPath, tmpOut, password);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (File.Exists(tmpOut)) { try { File.Delete(tmpOut); } catch { /* ignore */ } }
            }
        }
        return true;
    }

    public static IReadOnlyList<ArchiveDuplicateGroup> FindDuplicateEntries(string archivePath, string? password = null)
    {
        var kind = ArchiveService.DetectKind(archivePath);
        if (kind is Models.ArchiveKind.Gzip or Models.ArchiveKind.Vault or Models.ArchiveKind.Zstd)
            return [];

        var byHash = new Dictionary<string, (long Size, List<string> Paths)>(StringComparer.Ordinal);
        var buf = new byte[32768];

        void HashBytesAndRecord(string fullName, byte[] data)
        {
            var hex = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if (!byHash.TryGetValue(hex, out var bucket))
            {
                bucket = (data.Length, []);
                byHash[hex] = bucket;
            }
            bucket.Paths.Add(fullName);
        }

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

        if (kind == Models.ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
        {
            EncryptedZipCodec.ForEachFileEntry(archivePath, password ?? string.Empty, (norm, readBytes) =>
            {
                try { HashBytesAndRecord(norm, readBytes()); }
                catch { /* skip unreadable */ }
            });
        }
        else if (kind is Models.ArchiveKind.SevenZip or Models.ArchiveKind.Rar or Models.ArchiveKind.TarZstd)
        {
            ExtendedArchiveFormats.ForEachEntry(archivePath, kind, (norm, isDir, readBytes) =>
            {
                if (isDir) return;
                try { HashBytesAndRecord(norm, readBytes()); }
                catch { /* skip unreadable */ }
            });
        }
        else if (kind == Models.ArchiveKind.Zip)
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
