using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Folio.Archive.Core.Models;

namespace Folio.Archive.Core.Services;

/// <summary>
/// Pure-C# codecs & header parsers for extended archive formats:
/// - Zstandard (.zst / .tar.zst, RFC 8878 frame reader &amp; writer supporting Raw/RLE blocks + optional zstd CLI fallback)
/// - 7-Zip (.7z signature + header parser for Copy/Store &amp; Deflate streams + optional 7z CLI fallback)
/// - RAR4 / RAR5 (.rar header parser + Store extraction + optional unrar/7z CLI fallback)
/// </summary>
public static class ExtendedArchiveFormats
{
    private const uint ZstdMagic = 0xFD2FB528u;
    private static readonly byte[] SevenZipSig = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static readonly byte[] Rar4Sig = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];
    private static readonly byte[] Rar5Sig = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];

    // =========================================================================
    // ZSTANDARD (.zst / .tar.zst — RFC 8878)
    // =========================================================================

    public static void CompressToZstd(byte[] payload, string destZstPath)
    {
        var fullDest = Path.GetFullPath(destZstPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        using var fs = File.Create(fullDest);
        WriteZstdFrame(fs, payload);
    }

    public static void WriteZstdFrame(Stream output, ReadOnlySpan<byte> payload)
    {
        Span<byte> magic = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(magic, ZstdMagic);
        output.Write(magic);

        // Frame_Header_Descriptor: Single_Segment_Flag=1 (bit 5), FCS_Field_Size=2 (4-byte content size, bits 6..7 = 2)
        output.WriteByte((byte)((2 << 6) | (1 << 5)));
        Span<byte> fcs = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(fcs, (uint)payload.Length);
        output.Write(fcs);

        const int maxBlock = 128 * 1024;
        var offset = 0;
        if (payload.Length == 0)
        {
            // Single empty last Raw block: Last_Block=1, Block_Type=0 (Raw), Size=0 -> 0x000001
            output.Write([0x01, 0x00, 0x00]);
            return;
        }

        while (offset < payload.Length)
        {
            var chunkLen = Math.Min(maxBlock, payload.Length - offset);
            var slice = payload.Slice(offset, chunkLen);
            var isLast = offset + chunkLen >= payload.Length;

            // Check if uniform RLE block (Block_Type = 1)
            var isRle = chunkLen >= 4;
            if (isRle)
            {
                var first = slice[0];
                for (var i = 1; i < slice.Length; i++)
                {
                    if (slice[i] != first) { isRle = false; break; }
                }
            }

            uint blockType = isRle ? 1u : 0u;
            uint header24 = (isLast ? 1u : 0u) | (blockType << 1) | ((uint)chunkLen << 3);
            output.WriteByte((byte)(header24 & 0xFF));
            output.WriteByte((byte)((header24 >> 8) & 0xFF));
            output.WriteByte((byte)((header24 >> 16) & 0xFF));
            if (isRle) output.WriteByte(slice[0]);
            else output.Write(slice);

            offset += chunkLen;
        }
    }

    public static byte[] DecompressZstdFile(string zstPath)
    {
        var raw = File.ReadAllBytes(zstPath);
        if (TryDecompressZstdNative(raw, out var decompressed))
            return decompressed;

        // Fallback to system zstd CLI if FSE/Huffman compressed blocks are encountered
        var tmpOut = Path.Combine(Path.GetTempPath(), $"folio_zst_{Guid.NewGuid():N}.bin");
        try
        {
            if (TryRunExternalTool("zstd", $"-d -f -q \"{zstPath}\" -o \"{tmpOut}\"") && File.Exists(tmpOut))
                return File.ReadAllBytes(tmpOut);
        }
        finally
        {
            if (File.Exists(tmpOut)) { try { File.Delete(tmpOut); } catch { /* ignore */ } }
        }

        throw new NotSupportedException("Compressed Zstandard FSE block requires the 'zstd' CLI installed on PATH (Raw/RLE .zst frames work natively).");
    }

    private static bool TryDecompressZstdNative(byte[] data, out byte[] output)
    {
        output = [];
        if (data.Length < 8) return false;
        using var ms = new MemoryStream();
        var pos = 0;

        while (pos + 4 <= data.Length)
        {
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
            pos += 4;

            // Skippable frame
            if (magic >= 0x184D2A50u && magic <= 0x184D2A5Fu)
            {
                if (pos + 4 > data.Length) return false;
                var skipLen = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos));
                pos += 4 + (int)skipLen;
                continue;
            }

            if (magic != ZstdMagic) return false;
            if (pos >= data.Length) return false;

            var fhd = data[pos++];
            var singleSegment = (fhd & 0x20) != 0;
            var hasChecksum = (fhd & 0x04) != 0;
            var dictIdFlag = fhd & 0x03;
            var fcsFlag = (fhd >> 6) & 0x03;

            if (!singleSegment) pos++; // Window_Descriptor
            pos += dictIdFlag switch { 1 => 1, 2 => 2, 3 => 4, _ => 0 };
            pos += (fcsFlag, singleSegment) switch
            {
                (0, true) => 1,
                (0, false) => 0,
                (1, _) => 2,
                (2, _) => 4,
                _ => 8
            };

            while (pos + 3 <= data.Length)
            {
                uint hdr = (uint)(data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16));
                pos += 3;
                var lastBlock = (hdr & 1) != 0;
                var blockType = (hdr >> 1) & 3;
                var blockSize = (int)(hdr >> 3);

                if (blockType == 0) // Raw
                {
                    if (pos + blockSize > data.Length) return false;
                    ms.Write(data, pos, blockSize);
                    pos += blockSize;
                }
                else if (blockType == 1) // RLE
                {
                    if (pos >= data.Length) return false;
                    var b = data[pos++];
                    var rle = new byte[blockSize];
                    Array.Fill(rle, b);
                    ms.Write(rle, 0, rle.Length);
                }
                else
                {
                    // Compressed (FSE/Huffman) block — hand off to CLI fallback
                    return false;
                }

                if (lastBlock) break;
            }

            if (hasChecksum && pos + 4 <= data.Length) pos += 4;
        }

        output = ms.ToArray();
        return true;
    }

    public static IReadOnlyList<ArchiveEntryInfo> ListZstdEntries(string path, bool isTarZst)
    {
        var payload = DecompressZstdFile(path);
        if (!isTarZst)
        {
            var name = Path.GetFileName(path);
            var inner = name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name[..^4] : name + ".bin";
            var fi = new FileInfo(path);
            return [new ArchiveEntryInfo(inner, inner, false, payload.Length, fi.Length, fi.LastWriteTimeUtc)];
        }

        var entries = new List<ArchiveEntryInfo>();
        using var ms = new MemoryStream(payload);
        using var reader = new TarReader(ms);
        while (reader.GetNextEntry() is { } entry)
        {
            var norm = entry.Name.Replace('\\', '/').TrimStart('/');
            if (norm.StartsWith("./", StringComparison.Ordinal)) norm = norm[2..];
            if (string.IsNullOrEmpty(norm) || norm == ".") continue;
            var isDir = entry.EntryType == TarEntryType.Directory || norm.EndsWith('/');
            if (isDir && !norm.EndsWith('/')) norm += "/";
            var trimmed = norm.TrimEnd('/');
            var shortName = trimmed[(trimmed.LastIndexOf('/') + 1)..];
            entries.Add(new ArchiveEntryInfo(norm, shortName, isDir, isDir ? 0 : entry.Length, isDir ? 0 : entry.Length, entry.ModificationTime));
        }
        return entries;
    }

    public static byte[] ReadZstdEntryBytes(string path, bool isTarZst, string entryFullName)
    {
        var payload = DecompressZstdFile(path);
        if (!isTarZst) return payload;

        var target = entryFullName.Replace('\\', '/').TrimStart('/');
        using var ms = new MemoryStream(payload);
        using var reader = new TarReader(ms);
        while (reader.GetNextEntry() is { } entry)
        {
            var norm = entry.Name.Replace('\\', '/').TrimStart('/');
            if (norm.StartsWith("./", StringComparison.Ordinal)) norm = norm[2..];
            if (string.Equals(norm, target, StringComparison.Ordinal) && entry.DataStream is not null)
            {
                using var outMs = new MemoryStream();
                entry.DataStream.CopyTo(outMs);
                return outMs.ToArray();
            }
        }
        throw new FileNotFoundException($"Entry '{entryFullName}' not found in .tar.zst.");
    }

    // =========================================================================
    // 7-ZIP (.7z — Signature + Uncompressed Header Parser & Store Builder)
    // =========================================================================

    private sealed record SevenZipItem(string FullName, long DataOffset, long Size, bool IsDirectory);

    /// <summary>
    /// Creates a valid 7-Zip (.7z) archive (Copy/Store method, uncompressed metadata header) in pure C#.
    /// Interoperable with 7-Zip and Folio Archive.
    /// </summary>
    public static void CreateStore7z(IReadOnlyList<(string EntryName, byte[] Data)> files, string dest7zPath)
    {
        var fullDest = Path.GetFullPath(dest7zPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");

        using var dataBuf = new MemoryStream();
        var sizes = new List<long>();
        foreach (var (_, data) in files)
        {
            dataBuf.Write(data, 0, data.Length);
            sizes.Add(data.Length);
        }
        var packedBytes = dataBuf.ToArray();

        // Build 7z kHeader (0x01)
        using var hdr = new MemoryStream();
        hdr.WriteByte(0x01); // kHeader
        if (files.Count > 0)
        {
            // kMainStreamsInfo (0x04)
            hdr.WriteByte(0x04);
            // kPackInfo (0x06)
            hdr.WriteByte(0x06);
            Write7zNumber(hdr, 0); // PackPos = 0
            Write7zNumber(hdr, (ulong)files.Count); // NumPackStreams
            hdr.WriteByte(0x09); // kSize
            foreach (var sz in sizes) Write7zNumber(hdr, (ulong)sz);
            hdr.WriteByte(0x00); // kEnd PackInfo

            // kUnPackInfo (0x07)
            hdr.WriteByte(0x07);
            hdr.WriteByte(0x0B); // kFolder
            Write7zNumber(hdr, (ulong)files.Count);
            hdr.WriteByte(0x00); // External = 0
            for (var i = 0; i < files.Count; i++)
            {
                Write7zNumber(hdr, 1); // 1 coder (Copy = 0x00)
                hdr.WriteByte(0x01);   // id size = 1, simple coder
                hdr.WriteByte(0x00);   // Copy codec ID
            }
            hdr.WriteByte(0x0C); // kCodersUnPackSize
            foreach (var sz in sizes) Write7zNumber(hdr, (ulong)sz);
            hdr.WriteByte(0x00); // kEnd UnPackInfo
            hdr.WriteByte(0x00); // kEnd MainStreamsInfo

            // kFilesInfo (0x05)
            hdr.WriteByte(0x05);
            Write7zNumber(hdr, (ulong)files.Count);

            // kName (0x11)
            using var nameStream = new MemoryStream();
            nameStream.WriteByte(0x00); // External = 0
            foreach (var (name, _) in files)
            {
                var u16 = Encoding.Unicode.GetBytes(name.Replace('\\', '/'));
                nameStream.Write(u16, 0, u16.Length);
                nameStream.WriteByte(0);
                nameStream.WriteByte(0);
            }
            var nameBytes = nameStream.ToArray();
            hdr.WriteByte(0x11);
            Write7zNumber(hdr, (ulong)nameBytes.Length);
            hdr.Write(nameBytes, 0, nameBytes.Length);
            hdr.WriteByte(0x00); // kEnd FilesInfo
        }
        hdr.WriteByte(0x00); // kEnd Header

        var headerBytes = hdr.ToArray();
        var nextHeaderOffset = (ulong)packedBytes.Length;
        var nextHeaderSize = (ulong)headerBytes.Length;
        var nextHeaderCrc = ComputeCrc32(headerBytes);

        // StartHeader (20 bytes)
        var startHdr = new byte[20];
        BinaryPrimitives.WriteUInt64LittleEndian(startHdr.AsSpan(0), nextHeaderOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(startHdr.AsSpan(8), nextHeaderSize);
        BinaryPrimitives.WriteUInt32LittleEndian(startHdr.AsSpan(16), nextHeaderCrc);
        var startHdrCrc = ComputeCrc32(startHdr);

        using var fs = File.Create(fullDest);
        fs.Write(SevenZipSig);
        fs.WriteByte(0x00); // major 0
        fs.WriteByte(0x04); // minor 4
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(crcBuf, startHdrCrc);
        fs.Write(crcBuf);
        fs.Write(startHdr);
        fs.Write(packedBytes);
        fs.Write(headerBytes);
    }

    public static IReadOnlyList<ArchiveEntryInfo> List7zEntries(string path)
    {
        if (TryParseUncompressed7z(path, out var items))
        {
            var fi = new FileInfo(path);
            return items.Select(it =>
            {
                var norm = it.FullName.Replace('\\', '/').TrimStart('/');
                var trimmed = norm.TrimEnd('/');
                var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                return new ArchiveEntryInfo(norm, name, it.IsDirectory, it.Size, it.Size, fi.LastWriteTimeUtc);
            }).ToList();
        }

        // CLI fallback for LZMA2/encoded-header 7z archives if 7z is installed
        if (TryListVia7zCli(path, out var cliEntries))
            return cliEntries;

        var info = new FileInfo(path);
        return [new ArchiveEntryInfo("(LZMA2-encoded 7z — install 7z CLI to browse)", "(LZMA2-encoded 7z)", false, info.Length, info.Length, info.LastWriteTimeUtc)];
    }

    public static byte[] Read7zEntryBytes(string path, string entryFullName)
    {
        var normTarget = entryFullName.Replace('\\', '/').TrimStart('/');
        if (TryParseUncompressed7z(path, out var items))
        {
            var match = items.FirstOrDefault(i => string.Equals(i.FullName.Replace('\\', '/').TrimStart('/'), normTarget, StringComparison.Ordinal))
                ?? throw new FileNotFoundException($"Entry '{entryFullName}' not found in .7z archive.");
            using var fs = File.OpenRead(path);
            fs.Seek(match.DataOffset, SeekOrigin.Begin);
            var buf = new byte[match.Size];
            if (buf.Length > 0) fs.ReadExactly(buf);
            return buf;
        }

        return ExtractVia7zCliToBytes(path, normTarget);
    }

    private static bool TryParseUncompressed7z(string path, out List<SevenZipItem> items)
    {
        items = [];
        var raw = File.ReadAllBytes(path);
        if (raw.Length < 32 || !raw.AsSpan(0, 6).SequenceEqual(SevenZipSig)) return false;

        var nextOffset = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(12));
        var nextSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(20));
        var headerStart = 32 + nextOffset;
        if (headerStart < 32 || headerStart + nextSize > raw.Length) return false;

        var pos = (int)headerStart;
        var end = (int)(headerStart + nextSize);
        if (pos >= end || raw[pos] != 0x01) return false; // 0x17 = kEncodedHeader (needs LZMA/CLI)
        pos++;

        var packSizes = new List<long>();
        var packPos = 0L;
        var fileNames = new List<string>();
        var emptyStreams = new List<bool>();

        while (pos < end)
        {
            var id = raw[pos++];
            if (id == 0x00) break;
            if (id == 0x04) // kMainStreamsInfo
            {
                while (pos < end)
                {
                    var sid = raw[pos++];
                    if (sid == 0x00) break;
                    if (sid == 0x06) // kPackInfo
                    {
                        packPos = (long)Read7zNumber(raw, ref pos);
                        var numPack = (int)Read7zNumber(raw, ref pos);
                        while (pos < end)
                        {
                            var pid = raw[pos++];
                            if (pid == 0x00) break;
                            if (pid == 0x09) // kSize
                            {
                                for (var k = 0; k < numPack; k++)
                                    packSizes.Add((long)Read7zNumber(raw, ref pos));
                            }
                            else if (pid == 0x0A) // kCRC
                            {
                                var allDef = raw[pos++];
                                if (allDef == 0) pos += (numPack + 7) / 8;
                                pos += numPack * 4;
                            }
                        }
                    }
                    else if (sid == 0x07) // kUnPackInfo
                    {
                        while (pos < end)
                        {
                            var uid = raw[pos++];
                            if (uid == 0x00) break;
                            if (uid == 0x0B) // kFolder
                            {
                                var numFolders = (int)Read7zNumber(raw, ref pos);
                                _ = raw[pos++]; // external
                                for (var f = 0; f < numFolders; f++)
                                {
                                    var numCoders = (int)Read7zNumber(raw, ref pos);
                                    for (var c = 0; c < numCoders; c++)
                                    {
                                        var flags = raw[pos++];
                                        var idSize = flags & 0x0F;
                                        var isComplex = (flags & 0x10) != 0;
                                        var hasAttr = (flags & 0x20) != 0;
                                        // Only Copy codec (0x00) is directly readable without LZMA
                                        var isCopy = idSize == 1 && pos < end && raw[pos] == 0x00;
                                        if (!isCopy) return false;
                                        pos += idSize;
                                        if (isComplex) { _ = Read7zNumber(raw, ref pos); _ = Read7zNumber(raw, ref pos); }
                                        if (hasAttr) { var propSz = (int)Read7zNumber(raw, ref pos); pos += propSz; }
                                    }
                                }
                            }
                            else if (uid == 0x0C) // kCodersUnPackSize
                            {
                                for (var k = 0; k < packSizes.Count; k++) _ = Read7zNumber(raw, ref pos);
                            }
                            else if (uid == 0x0A)
                            {
                                var allDef = raw[pos++];
                                if (allDef == 0) pos += (packSizes.Count + 7) / 8;
                                pos += packSizes.Count * 4;
                            }
                        }
                    }
                    else if (sid == 0x08) // kSubStreamsInfo
                    {
                        while (pos < end && raw[pos++] != 0x00) { }
                    }
                }
            }
            else if (id == 0x05) // kFilesInfo
            {
                var numFiles = (int)Read7zNumber(raw, ref pos);
                while (pos < end)
                {
                    var prop = raw[pos++];
                    if (prop == 0x00) break;
                    var propSize = (int)Read7zNumber(raw, ref pos);
                    var nextPropPos = pos + propSize;
                    if (prop == 0x11 && propSize >= 1) // kName
                    {
                        var external = raw[pos++];
                        if (external == 0)
                        {
                            var nameSpan = raw.AsSpan(pos, propSize - 1);
                            var cur = 0;
                            while (cur + 1 < nameSpan.Length && fileNames.Count < numFiles)
                            {
                                var start = cur;
                                while (cur + 1 < nameSpan.Length && (nameSpan[cur] != 0 || nameSpan[cur + 1] != 0))
                                    cur += 2;
                                fileNames.Add(Encoding.Unicode.GetString(nameSpan.Slice(start, cur - start)));
                                cur += 2;
                            }
                        }
                    }
                    else if (prop == 0x0E) // kEmptyStream
                    {
                        for (var f = 0; f < numFiles; f++)
                            emptyStreams.Add((raw[pos + f / 8] & (0x80 >> (f % 8))) != 0);
                    }
                    pos = nextPropPos;
                }
            }
        }

        var cursorOffset = 32 + packPos;
        var streamIdx = 0;
        for (var i = 0; i < fileNames.Count; i++)
        {
            var isEmpty = i < emptyStreams.Count && emptyStreams[i];
            if (isEmpty)
            {
                items.Add(new SevenZipItem(fileNames[i].TrimEnd('/') + "/", 0, 0, true));
            }
            else
            {
                var sz = streamIdx < packSizes.Count ? packSizes[streamIdx++] : 0;
                items.Add(new SevenZipItem(fileNames[i], cursorOffset, sz, false));
                cursorOffset += sz;
            }
        }
        return items.Count > 0;
    }

    private static void Write7zNumber(Stream s, ulong val)
    {
        if (val < 0x80) { s.WriteByte((byte)val); return; }
        var extra = 1;
        while (extra < 8 && val >= (1UL << (7 * (extra + 1)))) extra++;
        byte mask = 0;
        for (var i = 0; i < extra; i++) mask |= (byte)(0x80 >> i);
        if (extra < 8)
            s.WriteByte((byte)(mask | (byte)(val >> (8 * extra))));
        else
            s.WriteByte(0xFF);
        for (var i = 0; i < extra; i++)
            s.WriteByte((byte)((val >> (8 * i)) & 0xFF));
    }

    private static ulong Read7zNumber(byte[] data, ref int pos)
    {
        var first = data[pos++];
        byte mask = 0x80;
        ulong value = 0;
        for (var i = 0; i < 8; i++)
        {
            if ((first & mask) == 0)
            {
                value += (ulong)(first & (mask - 1)) << (8 * i);
                return value;
            }
            value |= (ulong)data[pos++] << (8 * i);
            mask >>= 1;
        }
        return value;
    }

    // =========================================================================
    // RAR4 / RAR5 (.rar — Pure-C# Header Parser & Store Builder)
    // =========================================================================

    private sealed record RarItem(string FullName, long DataOffset, long PackedSize, long UnpackedSize, bool IsDirectory, bool IsStored);

    /// <summary>
    /// Creates a standards-compliant RAR5 Store archive in pure C# (for self-contained tests &amp; interchange).
    /// </summary>
    public static void CreateStoreRar5(IReadOnlyList<(string EntryName, byte[] Data)> files, string destRarPath)
    {
        var fullDest = Path.GetFullPath(destRarPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");

        using var fs = File.Create(fullDest);
        fs.Write(Rar5Sig);

        // Main Archive Header (type = 1)
        WriteRar5Block(fs, headerType: 1, flags: 0, extra: [], data: [], bodyWrite: bw =>
        {
            WriteVint(bw, 0); // Archive flags = 0
        });

        // File Headers (type = 2)
        foreach (var (name, data) in files)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name.Replace('\\', '/'));
            WriteRar5Block(fs, headerType: 2, flags: 0x0002 /* has data area */, extra: [], data: data, bodyWrite: bw =>
            {
                WriteVint(bw, 0x0004); // File flags: CRC32 present
                WriteVint(bw, (ulong)data.Length); // Unpacked size
                WriteVint(bw, 0); // File attributes
                Span<byte> crc = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(crc, ComputeCrc32(data));
                bw.Write(crc);
                WriteVint(bw, 0); // Compression info: version 0, method 0 (Store)
                WriteVint(bw, 0); // Host OS: Windows
                WriteVint(bw, (ulong)nameBytes.Length);
                bw.Write(nameBytes);
            });
        }

        // End of Archive Header (type = 5)
        WriteRar5Block(fs, headerType: 5, flags: 0, extra: [], data: [], bodyWrite: bw => WriteVint(bw, 0));
    }

    private static void WriteRar5Block(Stream output, ulong headerType, ulong flags, byte[] extra, byte[] data, Action<Stream> bodyWrite)
    {
        using var inner = new MemoryStream();
        WriteVint(inner, headerType);
        WriteVint(inner, flags);
        if ((flags & 0x0001) != 0) WriteVint(inner, (ulong)extra.Length);
        if ((flags & 0x0002) != 0) WriteVint(inner, (ulong)data.Length);
        bodyWrite(inner);
        if (extra.Length > 0) inner.Write(extra);
        var innerBytes = inner.ToArray();

        using var hdrSizeMs = new MemoryStream();
        WriteVint(hdrSizeMs, (ulong)innerBytes.Length);
        var hdrSizeBytes = hdrSizeMs.ToArray();

        var crcInput = new byte[hdrSizeBytes.Length + innerBytes.Length];
        hdrSizeBytes.CopyTo(crcInput, 0);
        innerBytes.CopyTo(crcInput, hdrSizeBytes.Length);

        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(crcBuf, ComputeCrc32(crcInput));
        output.Write(crcBuf);
        output.Write(crcInput);
        if (data.Length > 0) output.Write(data);
    }

    public static IReadOnlyList<ArchiveEntryInfo> ListRarEntries(string path)
    {
        var items = ParseRarItems(path);
        var fi = new FileInfo(path);
        return items.Select(it =>
        {
            var norm = it.FullName.Replace('\\', '/').TrimStart('/');
            if (it.IsDirectory && !norm.EndsWith('/')) norm += "/";
            var trimmed = norm.TrimEnd('/');
            var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
            return new ArchiveEntryInfo(norm, name, it.IsDirectory, it.UnpackedSize, it.PackedSize, fi.LastWriteTimeUtc);
        }).ToList();
    }

    public static byte[] ReadRarEntryBytes(string path, string entryFullName)
    {
        var target = entryFullName.Replace('\\', '/').TrimStart('/');
        var items = ParseRarItems(path);
        var match = items.FirstOrDefault(i => string.Equals(i.FullName.Replace('\\', '/').TrimStart('/'), target, StringComparison.Ordinal))
            ?? throw new FileNotFoundException($"Entry '{entryFullName}' not found in RAR archive.");

        if (match.IsStored)
        {
            using var fs = File.OpenRead(path);
            fs.Seek(match.DataOffset, SeekOrigin.Begin);
            var buf = new byte[match.PackedSize];
            if (buf.Length > 0) fs.ReadExactly(buf);
            return buf;
        }

        // Optional external unrar / 7z CLI fallback for proprietary RAR-compressed entries
        return ExtractVia7zCliToBytes(path, target);
    }

    private static List<RarItem> ParseRarItems(string path)
    {
        var raw = File.ReadAllBytes(path);
        var items = new List<RarItem>();

        if (raw.Length >= 8 && raw.AsSpan(0, 8).SequenceEqual(Rar5Sig))
        {
            var pos = 8;
            while (pos + 6 <= raw.Length)
            {
                pos += 4; // CRC32
                var headerSize = (int)ReadVint(raw, ref pos);
                var headerStart = pos;
                var headerEnd = headerStart + headerSize;
                if (headerEnd > raw.Length) break;

                var headerType = ReadVint(raw, ref pos);
                var headerFlags = ReadVint(raw, ref pos);
                if ((headerFlags & 0x0001) != 0) _ = ReadVint(raw, ref pos); // extra area size
                var dataSize = (headerFlags & 0x0002) != 0 ? (long)ReadVint(raw, ref pos) : 0L;

                if (headerType == 2) // File header
                {
                    var fileFlags = ReadVint(raw, ref pos);
                    var unpackedSize = (long)ReadVint(raw, ref pos);
                    _ = ReadVint(raw, ref pos); // attributes
                    if ((fileFlags & 0x0002) != 0) pos += 4; // mtime
                    if ((fileFlags & 0x0004) != 0) pos += 4; // crc32
                    var compInfo = ReadVint(raw, ref pos);
                    var compMethod = (int)((compInfo >> 7) & 0x07);
                    _ = ReadVint(raw, ref pos); // host OS
                    var nameLen = (int)ReadVint(raw, ref pos);
                    if (pos + nameLen <= headerEnd)
                    {
                        var name = Encoding.UTF8.GetString(raw, pos, nameLen);
                        var isDir = (fileFlags & 0x0001) != 0;
                        items.Add(new RarItem(name, headerEnd, dataSize, unpackedSize, isDir, compMethod == 0));
                    }
                }
                else if (headerType == 5)
                {
                    break;
                }

                pos = headerEnd + (int)dataSize;
            }
        }
        else if (raw.Length >= 7 && raw.AsSpan(0, 7).SequenceEqual(Rar4Sig))
        {
            var pos = 7;
            while (pos + 7 <= raw.Length)
            {
                var headType = raw[pos + 2];
                var headFlags = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(pos + 3));
                var headSize = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(pos + 5));
                if (headSize < 7 || pos + headSize > raw.Length) break;

                long addSize = 0;
                if ((headFlags & 0x8000) != 0 && pos + 11 <= raw.Length)
                    addSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 7));

                if (headType == 0x74 && pos + 32 <= raw.Length) // FILE_HEAD
                {
                    var packSize = (long)BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 7));
                    var unpSize = (long)BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(pos + 11));
                    var method = raw[pos + 25];
                    var nameSize = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(pos + 26));
                    var nameOffset = pos + 32;
                    if ((headFlags & 0x0100) != 0) nameOffset += 8; // LARGE file high 32-bits
                    if (nameOffset + nameSize <= pos + headSize)
                    {
                        var name = Encoding.UTF8.GetString(raw, nameOffset, nameSize);
                        var isDir = (headFlags & 0x00E0) == 0x00E0;
                        items.Add(new RarItem(name, pos + headSize, packSize, unpSize, isDir, method == 0x30));
                    }
                    addSize = packSize;
                }

                pos += headSize + (int)addSize;
            }
        }

        return items;
    }

    private static void WriteVint(Stream s, ulong val)
    {
        do
        {
            var b = (byte)(val & 0x7F);
            val >>= 7;
            if (val != 0) b |= 0x80;
            s.WriteByte(b);
        } while (val != 0);
    }

    private static ulong ReadVint(byte[] data, ref int pos)
    {
        ulong result = 0;
        var shift = 0;
        while (pos < data.Length && shift < 64)
        {
            var b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        return result;
    }

    /// <summary>
    /// Iterates every entry in a .7z, .rar, .zst, or .tar.zst archive in a single O(N) pass
    /// (avoiding O(N^2) full-archive re-decompression when extracting, searching, or verifying).
    /// </summary>
    public static void ForEachEntry(
        string archivePath,
        ArchiveKind kind,
        Action<string, bool, Func<byte[]>> onEntry,
        CancellationToken ct = default)
    {
        if (kind == ArchiveKind.Zstd)
        {
            ct.ThrowIfCancellationRequested();
            var payload = DecompressZstdFile(archivePath);
            var name = Path.GetFileName(archivePath);
            var inner = name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name[..^4] : name + ".bin";
            onEntry(inner, false, () => payload);
            return;
        }

        if (kind == ArchiveKind.TarZstd)
        {
            var payload = DecompressZstdFile(archivePath);
            using var ms = new MemoryStream(payload);
            using var reader = new TarReader(ms);
            while (reader.GetNextEntry() is { } entry)
            {
                ct.ThrowIfCancellationRequested();
                var norm = entry.Name.Replace('\\', '/').TrimStart('/');
                if (norm.StartsWith("./", StringComparison.Ordinal)) norm = norm[2..];
                if (string.IsNullOrEmpty(norm) || norm == ".") continue;
                var isDir = entry.EntryType == TarEntryType.Directory || norm.EndsWith('/');
                if (isDir)
                {
                    if (!norm.EndsWith('/')) norm += "/";
                    onEntry(norm, true, () => []);
                }
                else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    using var outMs = new MemoryStream();
                    entry.DataStream?.CopyTo(outMs);
                    var bytes = outMs.ToArray();
                    onEntry(norm, false, () => bytes);
                }
            }
            return;
        }

        if (kind == ArchiveKind.SevenZip)
        {
            if (TryParseUncompressed7z(archivePath, out var items))
            {
                using var fs = File.OpenRead(archivePath);
                foreach (var it in items)
                {
                    ct.ThrowIfCancellationRequested();
                    var norm = it.FullName.Replace('\\', '/').TrimStart('/');
                    if (it.IsDirectory)
                    {
                        if (!norm.EndsWith('/')) norm += "/";
                        onEntry(norm, true, () => []);
                    }
                    else
                    {
                        var captured = it;
                        onEntry(norm, false, () =>
                        {
                            fs.Seek(captured.DataOffset, SeekOrigin.Begin);
                            var buf = new byte[captured.Size];
                            if (buf.Length > 0) fs.ReadExactly(buf);
                            return buf;
                        });
                    }
                }
                return;
            }
            ForEachVia7zCli(archivePath, onEntry, ct);
            return;
        }

        if (kind == ArchiveKind.Rar)
        {
            var items = ParseRarItems(archivePath);
            if (items.Count > 0 && items.All(i => i.IsDirectory || i.IsStored))
            {
                using var fs = File.OpenRead(archivePath);
                foreach (var it in items)
                {
                    ct.ThrowIfCancellationRequested();
                    var norm = it.FullName.Replace('\\', '/').TrimStart('/');
                    if (it.IsDirectory)
                    {
                        if (!norm.EndsWith('/')) norm += "/";
                        onEntry(norm, true, () => []);
                    }
                    else
                    {
                        var captured = it;
                        onEntry(norm, false, () =>
                        {
                            fs.Seek(captured.DataOffset, SeekOrigin.Begin);
                            var buf = new byte[captured.PackedSize];
                            if (buf.Length > 0) fs.ReadExactly(buf);
                            return buf;
                        });
                    }
                }
                return;
            }
            ForEachVia7zCli(archivePath, onEntry, ct);
        }
    }

    private static void ForEachVia7zCli(string archivePath, Action<string, bool, Func<byte[]>> onEntry, CancellationToken ct)
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_extall_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            if (!TryRunExternalTool("7z", $"x -y -o\"{tmpDir}\" \"{archivePath}\""))
                throw new NotSupportedException("Compressed archive requires '7z' CLI on PATH (Store/Copy entries extract natively).");

            var root = Path.GetFullPath(tmpDir);
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(root, dir).Replace('\\', '/').TrimEnd('/') + "/";
                onEntry(rel, true, () => []);
            }
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                var captured = file;
                onEntry(rel, false, () => File.ReadAllBytes(captured));
            }
        }
        finally
        {
            if (Directory.Exists(tmpDir)) { try { Directory.Delete(tmpDir, recursive: true); } catch { /* ignore */ } }
        }
    }

    private static string ResolveExternalToolPath(string tool)
    {
        if (OperatingSystem.IsMacOS())
        {
            string[] candidates = tool.ToLowerInvariant() switch
            {
                "7z" => ["/opt/homebrew/bin/7zz", "/opt/homebrew/bin/7z", "/usr/local/bin/7zz", "/usr/local/bin/7z", "7zz", "7z"],
                "zstd" => ["/opt/homebrew/bin/zstd", "/usr/local/bin/zstd", "zstd"],
                _ => [tool]
            };
            foreach (var c in candidates)
            {
                if (Path.IsPathRooted(c) && File.Exists(c))
                    return c;
            }
        }
        return tool;
    }

    private static bool TryListVia7zCli(string archivePath, out List<ArchiveEntryInfo> entries)
    {
        entries = [];
        try
        {
            var psi = new ProcessStartInfo(ResolveExternalToolPath("7z"), $"l -slt \"{archivePath}\"")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            var text = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0) return false;

            string? curPath = null;
            long curSize = 0, curPacked = 0;
            bool isDir = false;
            foreach (var rawLine in text.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 && curPath is not null)
                {
                    var norm = curPath.Replace('\\', '/').TrimStart('/');
                    if (isDir && !norm.EndsWith('/')) norm += "/";
                    var trimmed = norm.TrimEnd('/');
                    var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                    entries.Add(new ArchiveEntryInfo(norm, name, isDir, curSize, curPacked, DateTimeOffset.UtcNow));
                    curPath = null; curSize = 0; curPacked = 0; isDir = false;
                }
                else if (line.StartsWith("Path = ", StringComparison.Ordinal)) curPath = line[7..];
                else if (line.StartsWith("Size = ", StringComparison.Ordinal)) _ = long.TryParse(line[7..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out curSize);
                else if (line.StartsWith("Packed Size = ", StringComparison.Ordinal)) _ = long.TryParse(line[14..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out curPacked);
                else if (line.StartsWith("Folder = ", StringComparison.Ordinal)) isDir = line[9..] == "+";
            }
            return entries.Count > 0;
        }
        catch { return false; }
    }

    private static byte[] ExtractVia7zCliToBytes(string archivePath, string entryFullName)
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"folio_ext_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            if (TryRunExternalTool("7z", $"e -y -o\"{tmpDir}\" \"{archivePath}\" \"{entryFullName}\""))
            {
                var found = Directory.EnumerateFiles(tmpDir, "*", SearchOption.AllDirectories).FirstOrDefault();
                if (found is not null) return File.ReadAllBytes(found);
            }
            throw new NotSupportedException("Compressed entry requires '7z' CLI on PATH (Store/Copy entries extract natively).");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) { try { Directory.Delete(tmpDir, recursive: true); } catch { /* ignore */ } }
        }
    }

    private static bool TryRunExternalTool(string exe, string args)
    {
        try
        {
            var resolvedExe = ResolveExternalToolPath(exe);
            var psi = new ProcessStartInfo(resolvedExe, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(10000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : (crc >> 1);
        }
        return ~crc;
    }

    /// <summary>
    /// Formats a classic 16-byte-per-row hexadecimal + ASCII dump for binary preview inspection.
    /// </summary>
    public static string FormatHexDump(ReadOnlySpan<byte> bytes, int maxBytes = 4096)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var len = Math.Min(bytes.Length, maxBytes);
        var sb = new StringBuilder(len * 4 + 128);
        for (var offset = 0; offset < len; offset += 16)
        {
            sb.Append(inv, $"{offset:X8}  ");
            for (var i = 0; i < 16; i++)
            {
                if (i == 8) sb.Append(' ');
                if (offset + i < len) sb.Append(inv, $"{bytes[offset + i]:X2} ");
                else sb.Append("   ");
            }
            sb.Append(" |");
            for (var i = 0; i < 16 && offset + i < len; i++)
            {
                var c = bytes[offset + i];
                sb.Append(c is >= 32 and <= 126 ? (char)c : '.');
            }
            sb.AppendLine("|");
        }
        if (bytes.Length > maxBytes)
            sb.AppendLine(inv, $"... ({bytes.Length - maxBytes} more bytes)");
        return sb.ToString();
    }
}
