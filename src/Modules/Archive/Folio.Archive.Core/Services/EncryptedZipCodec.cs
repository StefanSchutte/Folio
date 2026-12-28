using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Folio.Archive.Core.Models;

namespace Folio.Archive.Core.Services;

/// <summary>
/// Pure-C# standards-compliant Password-Protected ZIP codec supporting:
/// - WinZip AES-256 (AE-2, compression method 99, extra field 0x9901, PBKDF2-HMAC-SHA1, AES-256-CTR + 10-byte HMAC-SHA1)
/// - Legacy PKWARE ZipCrypto (bit 0 encrypted flag, 3x32-bit CRC32 keystream)
/// Zero external NuGet dependencies; interoperable with 7-Zip, WinRAR, macOS, and Windows.
/// </summary>
public static class EncryptedZipCodec
{
    private const uint LocalFileHeaderSig = 0x04034B50;
    private const uint CentralDirHeaderSig = 0x02014B50;
    private const uint EndOfCentralDirSig = 0x06054B50;
    private const ushort WinZipAesMethod = 99;
    private const ushort WinZipAesExtraId = 0x9901;

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private sealed record ZipCentralEntry(
        string FullName,
        ushort Flags,
        ushort Method,
        ushort ActualMethod,
        byte AesStrength, // 1=128, 2=192, 3=256
        uint Crc32,
        long CompressedSize,
        long UncompressedSize,
        long LocalHeaderOffset,
        DateTimeOffset LastModifiedUtc);

    public static bool IsEncryptedZip(string zipPath)
    {
        if (!File.Exists(zipPath)) return false;
        try
        {
            var entries = ParseCentralDirectory(zipPath);
            return entries.Any(e => (e.Flags & 0x0001) != 0 || e.Method == WinZipAesMethod);
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<ArchiveEntryInfo> ListEntries(string zipPath)
    {
        var raw = ParseCentralDirectory(zipPath);
        var map = new Dictionary<string, ArchiveEntryInfo>(StringComparer.Ordinal);
        foreach (var e in raw)
        {
            var norm = e.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(norm)) continue;
            var isDir = norm.EndsWith('/');
            if (isDir)
            {
                var trimmed = norm.TrimEnd('/');
                if (string.IsNullOrEmpty(trimmed)) continue;
                var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                map[norm] = new ArchiveEntryInfo(norm, name, true, 0, 0, e.LastModifiedUtc);
            }
            else
            {
                var name = norm[(norm.LastIndexOf('/') + 1)..];
                map[norm] = new ArchiveEntryInfo(norm, name, false, e.UncompressedSize, e.CompressedSize, e.LastModifiedUtc);
                var slash = norm.LastIndexOf('/');
                while (slash > 0)
                {
                    var folder = norm[..(slash + 1)];
                    if (!map.ContainsKey(folder))
                    {
                        var trimmed = folder.TrimEnd('/');
                        var fName = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                        map[folder] = new ArchiveEntryInfo(folder, fName, true, 0, 0, e.LastModifiedUtc);
                    }
                    slash = norm.LastIndexOf('/', slash - 1);
                }
            }
        }
        return map.Values.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static byte[] ReadEntryBytes(string zipPath, string entryFullName, string password)
    {
        var normTarget = entryFullName.Replace('\\', '/').TrimStart('/');
        var entries = ParseCentralDirectory(zipPath);
        var match = entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), normTarget, StringComparison.Ordinal))
            ?? throw new FileNotFoundException($"Entry '{entryFullName}' not found.");

        using var fs = File.OpenRead(zipPath);
        return ReadAndDecryptEntry(fs, match, password);
    }

    public static int ExtractAll(string zipPath, string destinationFolder, string password, ExtractConflictPolicy policy = ExtractConflictPolicy.Overwrite)
        => ExtractSelected(zipPath, null, destinationFolder, password, policy);

    public static int ExtractSelected(
        string zipPath,
        IReadOnlySet<string>? selectedEntries,
        string destinationFolder,
        string password,
        ExtractConflictPolicy policy = ExtractConflictPolicy.Overwrite)
    {
        var effectiveDest = policy == ExtractConflictPolicy.AutoSubfolder
            ? Path.Combine(Path.GetFullPath(destinationFolder), Path.GetFileNameWithoutExtension(zipPath))
            : Path.GetFullPath(destinationFolder);
        var fullRoot = Path.GetFullPath(effectiveDest);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar)) fullRoot += Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullRoot);

        var overwrite = policy != ExtractConflictPolicy.Skip;
        var entries = ParseCentralDirectory(zipPath);
        var count = 0;
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        using var fs = File.OpenRead(zipPath);
        foreach (var e in entries)
        {
            var norm = e.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(norm)) continue;
            var isDir = norm.EndsWith('/');
            if (selectedEntries is not null && (isDir || !selectedEntries.Contains(norm)))
                continue;
            var safeRel = norm.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
            var target = Path.GetFullPath(Path.Combine(fullRoot, safeRel));
            if (!target.StartsWith(fullRoot, cmp))
                throw new InvalidDataException($"Blocked Zip-Slip path: {norm}");

            if (isDir)
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                if (!overwrite && File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var data = ReadAndDecryptEntry(fs, e, password);
                File.WriteAllBytes(target, data);
                count++;
            }
        }
        return count;
    }

    public static void ForEachFileEntry(string zipPath, string password, Action<string, Func<byte[]>> onEntry)
    {
        var entries = ParseCentralDirectory(zipPath);
        using var fs = File.OpenRead(zipPath);
        foreach (var e in entries)
        {
            var norm = e.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(norm) || norm.EndsWith('/')) continue;
            onEntry(norm, () => ReadAndDecryptEntry(fs, e, password));
        }
    }

    /// <summary>
    /// Creates a standard password-protected .zip archive from a folder or single file
    /// using WinZip AES-256 (AE-2) or legacy PKWARE ZipCrypto.
    /// </summary>
    public static void CreateEncryptedZip(string sourcePath, string destZipPath, string password, bool useAes256 = true)
    {
        if (string.IsNullOrEmpty(password))
            throw new ArgumentException("Password must not be empty.", nameof(password));

        var items = new List<(string EntryName, byte[] Data, DateTimeOffset ModUtc)>();
        if (Directory.Exists(sourcePath))
        {
            var root = Path.GetFullPath(sourcePath);
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                items.Add((rel, File.ReadAllBytes(f), File.GetLastWriteTimeUtc(f)));
            }
        }
        else if (File.Exists(sourcePath))
        {
            items.Add((Path.GetFileName(sourcePath), File.ReadAllBytes(sourcePath), File.GetLastWriteTimeUtc(sourcePath)));
        }
        else
        {
            throw new FileNotFoundException("Source not found.", sourcePath);
        }

        WriteEncryptedZipEntries(items, destZipPath, password, useAes256);
    }

    public static void CreateEncryptedZipFromExistingZip(string sourceZipPath, string destZipPath, string password, bool useAes256 = true)
    {
        var items = new List<(string EntryName, byte[] Data, DateTimeOffset ModUtc)>();
        using (var zip = ZipFile.OpenRead(sourceZipPath))
        {
            foreach (var e in zip.Entries)
            {
                var norm = e.FullName.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrEmpty(norm) || norm.EndsWith('/')) continue;
                using var s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                items.Add((norm, ms.ToArray(), e.LastWriteTime));
            }
        }
        WriteEncryptedZipEntries(items, destZipPath, password, useAes256);
    }

    private static void WriteEncryptedZipEntries(
        List<(string EntryName, byte[] Data, DateTimeOffset ModUtc)> items,
        string destZipPath,
        string password,
        bool useAes256)
    {
        var fullDest = Path.GetFullPath(destZipPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using (var fs = File.Create(tempPath))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
            {
                var centralRecords = new List<byte[]>();

                foreach (var (entryName, plain, modUtc) in items)
                {
                    var nameBytes = Encoding.UTF8.GetBytes(entryName);
                    var (dosTime, dosDate) = ToDosDateTime(modUtc.UtcDateTime);
                    var crc = ComputeCrc32(plain);

                    byte[] deflated;
                    using (var ms = new MemoryStream())
                    {
                        using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                            ds.Write(plain, 0, plain.Length);
                        deflated = ms.ToArray();
                    }

                    var useDeflate = deflated.Length < plain.Length;
                    var payloadToEncrypt = useDeflate ? deflated : plain;
                    ushort actualMethod = useDeflate ? (ushort)8 : (ushort)0;

                    byte[] finalPayload;
                    byte[] extraField;
                    ushort headerMethod;
                    uint storedCrc;
                    ushort flags = 0x0001 | 0x0800; // Encrypted + UTF-8

                    if (useAes256)
                    {
                        var salt = RandomNumberGenerator.GetBytes(16);
                        var derived = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 1000, HashAlgorithmName.SHA1, 66);
                        var aesKey = derived.AsSpan(0, 32).ToArray();
                        var macKey = derived.AsSpan(32, 32).ToArray();
                        var pwdVerify = derived.AsSpan(64, 2).ToArray();
                        var encrypted = TransformWinZipAesCtr(payloadToEncrypt, aesKey);
                        byte[] mac10;
#pragma warning disable CA5350 // WinZip AE-2 specification mandates HMAC-SHA1-80 authentication tag
                        using (var hmac = new HMACSHA1(macKey))
                            mac10 = hmac.ComputeHash(encrypted)[..10];
#pragma warning restore CA5350
                        CryptographicOperations.ZeroMemory(derived);
                        CryptographicOperations.ZeroMemory(aesKey);
                        CryptographicOperations.ZeroMemory(macKey);

                        finalPayload = new byte[salt.Length + 2 + encrypted.Length + 10];
                        salt.CopyTo(finalPayload, 0);
                        pwdVerify.CopyTo(finalPayload, 16);
                        encrypted.CopyTo(finalPayload, 18);
                        mac10.CopyTo(finalPayload, 18 + encrypted.Length);

                        // WinZip AE-2 extra field (0x9901, 7 bytes payload)
                        extraField = new byte[11];
                        BinaryPrimitives.WriteUInt16LittleEndian(extraField.AsSpan(0), WinZipAesExtraId);
                        BinaryPrimitives.WriteUInt16LittleEndian(extraField.AsSpan(2), 7);
                        BinaryPrimitives.WriteUInt16LittleEndian(extraField.AsSpan(4), 2); // AE-2
                        extraField[6] = (byte)'A';
                        extraField[7] = (byte)'E';
                        extraField[8] = 3; // AES-256
                        BinaryPrimitives.WriteUInt16LittleEndian(extraField.AsSpan(9), actualMethod);

                        headerMethod = WinZipAesMethod;
                        storedCrc = 0; // AE-2 zeroes CRC32
                    }
                    else
                    {
                        finalPayload = EncryptZipCrypto(payloadToEncrypt, password, (byte)(crc >> 24));
                        extraField = [];
                        headerMethod = actualMethod;
                        storedCrc = crc;
                    }

                    var localOffset = (uint)fs.Position;

                    // Local File Header
                    bw.Write(LocalFileHeaderSig);
                    bw.Write((ushort)(useAes256 ? 51 : 20)); // version needed
                    bw.Write(flags);
                    bw.Write(headerMethod);
                    bw.Write(dosTime);
                    bw.Write(dosDate);
                    bw.Write(storedCrc);
                    bw.Write((uint)finalPayload.Length);
                    bw.Write((uint)plain.Length);
                    bw.Write((ushort)nameBytes.Length);
                    bw.Write((ushort)extraField.Length);
                    bw.Write(nameBytes);
                    bw.Write(extraField);
                    bw.Write(finalPayload);

                    // Central Directory Record
                    using var cdr = new MemoryStream();
                    using (var cbw = new BinaryWriter(cdr, Encoding.UTF8, leaveOpen: true))
                    {
                        cbw.Write(CentralDirHeaderSig);
                        cbw.Write((ushort)(useAes256 ? 51 : 20)); // version made by
                        cbw.Write((ushort)(useAes256 ? 51 : 20)); // version needed
                        cbw.Write(flags);
                        cbw.Write(headerMethod);
                        cbw.Write(dosTime);
                        cbw.Write(dosDate);
                        cbw.Write(storedCrc);
                        cbw.Write((uint)finalPayload.Length);
                        cbw.Write((uint)plain.Length);
                        cbw.Write((ushort)nameBytes.Length);
                        cbw.Write((ushort)extraField.Length);
                        cbw.Write((ushort)0); // comment len
                        cbw.Write((ushort)0); // disk start
                        cbw.Write((ushort)0); // internal attr
                        cbw.Write((uint)0);   // external attr
                        cbw.Write(localOffset);
                        cbw.Write(nameBytes);
                        cbw.Write(extraField);
                    }
                    centralRecords.Add(cdr.ToArray());
                }

                var cdOffset = (uint)fs.Position;
                foreach (var rec in centralRecords) bw.Write(rec);
                var cdSize = (uint)(fs.Position - cdOffset);

                // End of Central Directory
                bw.Write(EndOfCentralDirSig);
                bw.Write((ushort)0);
                bw.Write((ushort)0);
                bw.Write((ushort)centralRecords.Count);
                bw.Write((ushort)centralRecords.Count);
                bw.Write(cdSize);
                bw.Write(cdOffset);
                bw.Write((ushort)0);
            }

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { /* ignore */ } }
            throw;
        }
    }

    private static List<ZipCentralEntry> ParseCentralDirectory(string zipPath)
    {
        var result = new List<ZipCentralEntry>();
        using var fs = File.OpenRead(zipPath);
        if (fs.Length < 22) return result;

        var tailLen = (int)Math.Min(fs.Length, 65557);
        fs.Seek(-tailLen, SeekOrigin.End);
        var tail = new byte[tailLen];
        fs.ReadExactly(tail);

        var eocdPos = -1;
        for (var i = tailLen - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndOfCentralDirSig)
            {
                eocdPos = i;
                break;
            }
        }
        if (eocdPos < 0) return result;

        var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(eocdPos + 10));
        var cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(eocdPos + 16));

        fs.Seek(cdOffset, SeekOrigin.Begin);
        using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);

        for (var i = 0; i < entryCount && fs.Position + 46 <= fs.Length; i++)
        {
            if (br.ReadUInt32() != CentralDirHeaderSig) break;
            _ = br.ReadUInt16(); // version made
            _ = br.ReadUInt16(); // version needed
            var flags = br.ReadUInt16();
            var method = br.ReadUInt16();
            var dosTime = br.ReadUInt16();
            var dosDate = br.ReadUInt16();
            var crc = br.ReadUInt32();
            var compSize = (long)br.ReadUInt32();
            var uncompSize = (long)br.ReadUInt32();
            var nameLen = br.ReadUInt16();
            var extraLen = br.ReadUInt16();
            var commentLen = br.ReadUInt16();
            _ = br.ReadUInt16(); // disk
            _ = br.ReadUInt16(); // internal
            _ = br.ReadUInt32(); // external
            var localOffset = (long)br.ReadUInt32();

            var nameBytes = br.ReadBytes(nameLen);
            var extraBytes = br.ReadBytes(extraLen);
            if (commentLen > 0) fs.Seek(commentLen, SeekOrigin.Current);

            var enc = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.Latin1;
            var name = enc.GetString(nameBytes);

            ushort actualMethod = method;
            byte aesStrength = 0;
            if (method == WinZipAesMethod)
            {
                var pos = 0;
                while (pos + 4 <= extraBytes.Length)
                {
                    var eid = BinaryPrimitives.ReadUInt16LittleEndian(extraBytes.AsSpan(pos));
                    var elen = BinaryPrimitives.ReadUInt16LittleEndian(extraBytes.AsSpan(pos + 2));
                    if (eid == WinZipAesExtraId && elen >= 7 && pos + 4 + elen <= extraBytes.Length)
                    {
                        aesStrength = extraBytes[pos + 8];
                        actualMethod = BinaryPrimitives.ReadUInt16LittleEndian(extraBytes.AsSpan(pos + 9));
                        break;
                    }
                    pos += 4 + elen;
                }
            }

            result.Add(new ZipCentralEntry(
                name, flags, method, actualMethod, aesStrength,
                crc, compSize, uncompSize, localOffset, FromDosDateTime(dosDate, dosTime)));
        }

        return result;
    }

    private static byte[] ReadAndDecryptEntry(FileStream fs, ZipCentralEntry e, string password)
    {
        fs.Seek(e.LocalHeaderOffset, SeekOrigin.Begin);
        Span<byte> lfh = stackalloc byte[30];
        fs.ReadExactly(lfh);
        if (BinaryPrimitives.ReadUInt32LittleEndian(lfh) != LocalFileHeaderSig)
            throw new InvalidDataException("Invalid ZIP local file header.");

        var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh[26..]);
        var extraLen = BinaryPrimitives.ReadUInt16LittleEndian(lfh[28..]);
        fs.Seek(nameLen + extraLen, SeekOrigin.Current);

        var rawData = new byte[e.CompressedSize];
        if (rawData.Length > 0) fs.ReadExactly(rawData);

        byte[] compressedBytes;
        if (e.Method == WinZipAesMethod)
        {
            if (string.IsNullOrEmpty(password))
                throw new CryptographicException("This ZIP entry is AES-encrypted. Enter a password to unlock.");

            var (saltLen, keyLen) = e.AesStrength switch
            {
                1 => (8, 16),
                2 => (12, 24),
                _ => (16, 32)
            };
            if (rawData.Length < saltLen + 2 + 10)
                throw new InvalidDataException("Truncated WinZip AES payload.");

            var salt = rawData.AsSpan(0, saltLen).ToArray();
            var storedVerify = rawData.AsSpan(saltLen, 2);
            var cipherLen = rawData.Length - saltLen - 2 - 10;
            var cipher = rawData.AsSpan(saltLen + 2, cipherLen).ToArray();
            var storedMac = rawData.AsSpan(saltLen + 2 + cipherLen, 10);

            var derived = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 1000, HashAlgorithmName.SHA1, keyLen * 2 + 2);
            var aesKey = derived.AsSpan(0, keyLen).ToArray();
            var macKey = derived.AsSpan(keyLen, keyLen).ToArray();
            var calcVerify = derived.AsSpan(keyLen * 2, 2);

            try
            {
                if (!calcVerify.SequenceEqual(storedVerify))
                    throw new CryptographicException("Incorrect ZIP password.");

#pragma warning disable CA5350 // WinZip AE-2 specification mandates HMAC-SHA1-80 authentication tag
                using (var hmac = new HMACSHA1(macKey))
                {
                    var calcMac = hmac.ComputeHash(cipher).AsSpan(0, 10);
                    if (!CryptographicOperations.FixedTimeEquals(calcMac, storedMac))
                        throw new CryptographicException("ZIP AES authentication failed (wrong password or corrupt data).");
                }
#pragma warning restore CA5350

                compressedBytes = TransformWinZipAesCtr(cipher, aesKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(derived);
                CryptographicOperations.ZeroMemory(aesKey);
                CryptographicOperations.ZeroMemory(macKey);
            }
        }
        else if ((e.Flags & 0x0001) != 0)
        {
            if (string.IsNullOrEmpty(password))
                throw new CryptographicException("This ZIP entry is ZipCrypto-encrypted. Enter a password to unlock.");
            var checkByte = (e.Flags & 0x0008) != 0 ? (byte)0 : (byte)(e.Crc32 >> 24);
            compressedBytes = DecryptZipCrypto(rawData, password, checkByte, verifyCheckByte: (e.Flags & 0x0008) == 0);
        }
        else
        {
            compressedBytes = rawData;
        }

        byte[] plain;
        if (e.ActualMethod == 0)
        {
            plain = compressedBytes;
        }
        else if (e.ActualMethod == 8)
        {
            using var srcMs = new MemoryStream(compressedBytes);
            using var ds = new DeflateStream(srcMs, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            ds.CopyTo(outMs);
            plain = outMs.ToArray();
        }
        else
        {
            throw new NotSupportedException($"Unsupported ZIP compression method {e.ActualMethod}.");
        }

        if (e.Method != WinZipAesMethod && e.Crc32 != 0 && ComputeCrc32(plain) != e.Crc32)
            throw new CryptographicException("ZIP CRC32 mismatch (wrong password or corrupt archive).");

        return plain;
    }

    private static byte[] TransformWinZipAesCtr(byte[] input, byte[] key)
    {
        var output = new byte[input.Length];
        using var aes = Aes.Create();
        aes.Key = key;
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;

        var counterBlock = new byte[16];
        var keystream = new byte[16];
        ulong counter = 1;
        var offset = 0;

        while (offset < input.Length)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(counterBlock.AsSpan(0, 8), counter++);
            aes.EncryptEcb(counterBlock, keystream, PaddingMode.None);
            var take = Math.Min(16, input.Length - offset);
            for (var i = 0; i < take; i++)
                output[offset + i] = (byte)(input[offset + i] ^ keystream[i]);
            offset += take;
        }
        return output;
    }

    private static byte[] EncryptZipCrypto(byte[] plain, string password, byte checkByte)
    {
        InitZipCryptoKeys(password, out var k0, out var k1, out var k2);
        var header = RandomNumberGenerator.GetBytes(12);
        header[11] = checkByte;

        var result = new byte[12 + plain.Length];
        for (var i = 0; i < 12; i++)
        {
            var t = ZipCryptoByte(k2);
            result[i] = (byte)(header[i] ^ t);
            UpdateZipCryptoKeys(header[i], ref k0, ref k1, ref k2);
        }
        for (var i = 0; i < plain.Length; i++)
        {
            var t = ZipCryptoByte(k2);
            result[12 + i] = (byte)(plain[i] ^ t);
            UpdateZipCryptoKeys(plain[i], ref k0, ref k1, ref k2);
        }
        return result;
    }

    private static byte[] DecryptZipCrypto(byte[] data, string password, byte expectedCheckByte, bool verifyCheckByte)
    {
        if (data.Length < 12) throw new InvalidDataException("Truncated ZipCrypto header.");
        InitZipCryptoKeys(password, out var k0, out var k1, out var k2);

        byte lastHeader = 0;
        for (var i = 0; i < 12; i++)
        {
            var c = (byte)(data[i] ^ ZipCryptoByte(k2));
            UpdateZipCryptoKeys(c, ref k0, ref k1, ref k2);
            lastHeader = c;
        }
        if (verifyCheckByte && lastHeader != expectedCheckByte)
            throw new CryptographicException("Incorrect ZipCrypto password.");

        var plain = new byte[data.Length - 12];
        for (var i = 0; i < plain.Length; i++)
        {
            var c = (byte)(data[12 + i] ^ ZipCryptoByte(k2));
            UpdateZipCryptoKeys(c, ref k0, ref k1, ref k2);
            plain[i] = c;
        }
        return plain;
    }

    private static void InitZipCryptoKeys(string password, out uint k0, out uint k1, out uint k2)
    {
        k0 = 0x12345678u;
        k1 = 0x23456789u;
        k2 = 0x34567890u;
        foreach (var b in Encoding.UTF8.GetBytes(password))
            UpdateZipCryptoKeys(b, ref k0, ref k1, ref k2);
    }

    private static void UpdateZipCryptoKeys(byte b, ref uint k0, ref uint k1, ref uint k2)
    {
        k0 = Crc32Byte(k0, b);
        k1 = (k1 + (k0 & 0xFF)) * 134775813u + 1u;
        k2 = Crc32Byte(k2, (byte)(k1 >> 24));
    }

    private static byte ZipCryptoByte(uint k2)
    {
        var temp = (ushort)((k2 & 0xFFFF) | 2);
        return (byte)((temp * (temp ^ 1)) >> 8);
    }

    private static uint Crc32Byte(uint crc, byte b) => (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFF];

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data) crc = (crc >> 8) ^ Crc32Table[(crc ^ b) & 0xFF];
        return ~crc;
    }

    private static uint[] BuildCrc32Table()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : (c >> 1);
            t[i] = c;
        }
        return t;
    }

    private static (ushort Time, ushort Date) ToDosDateTime(DateTime utc)
    {
        var y = Math.Clamp(utc.Year - 1980, 0, 127);
        var date = (ushort)((y << 9) | (utc.Month << 5) | utc.Day);
        var time = (ushort)((utc.Hour << 11) | (utc.Minute << 5) | (utc.Second / 2));
        return (time, date);
    }

    private static DateTimeOffset FromDosDateTime(ushort dosDate, ushort dosTime)
    {
        try
        {
            var year = ((dosDate >> 9) & 0x7F) + 1980;
            var month = Math.Clamp((dosDate >> 5) & 0x0F, 1, 12);
            var day = Math.Clamp(dosDate & 0x1F, 1, DateTime.DaysInMonth(year, month));
            var hour = Math.Clamp((dosTime >> 11) & 0x1F, 0, 23);
            var min = Math.Clamp((dosTime >> 5) & 0x3F, 0, 59);
            var sec = Math.Clamp((dosTime & 0x1F) * 2, 0, 59);
            return new DateTimeOffset(year, month, day, hour, min, sec, TimeSpan.Zero);
        }
        catch
        {
            return DateTimeOffset.UtcNow;
        }
    }
}
