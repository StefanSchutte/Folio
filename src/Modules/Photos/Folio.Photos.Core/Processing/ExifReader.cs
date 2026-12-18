using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Folio.Photos.Core.Processing;

/// <summary>
/// Lightweight, zero-dependency JPEG APP1 EXIF reader (IFD0 + Exif SubIFD).
/// Safely returns an empty dictionary for non-JPEG or malformed inputs.
/// </summary>
public static class ExifReader
{
    public static IReadOnlyDictionary<string, string> ReadFromFile(string filePath)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            var header = new byte[Math.Min(fs.Length, 131072)];
            var read = fs.Read(header, 0, header.Length);
            return ReadFromBytes(header.AsSpan(0, read));
        }
        catch
        {
            return new Dictionary<string, string>();
        }
    }

    public static IReadOnlyDictionary<string, string> ReadFromBytes(ReadOnlySpan<byte> data)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (data.Length < 12 || data[0] != 0xFF || data[1] != 0xD8)
            return result;

        var pos = 2;
        while (pos + 4 <= data.Length)
        {
            if (data[pos] != 0xFF) break;
            var marker = data[pos + 1];
            pos += 2;
            if (marker == 0xDA || marker == 0xD9) break; // SOS / EOI
            if (marker is >= 0xD0 and <= 0xD7 or 0x01) continue;

            var segLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
            if (segLen < 2 || pos + segLen > data.Length) break;

            if (marker == 0xE1 && segLen >= 16)
            {
                var payload = data.Slice(pos + 2, segLen - 2);
                if (payload.Length >= 14 &&
                    payload[0] == (byte)'E' && payload[1] == (byte)'x' &&
                    payload[2] == (byte)'i' && payload[3] == (byte)'f' &&
                    payload[4] == 0 && payload[5] == 0)
                {
                    ParseTiff(payload[6..], result);
                    break;
                }
            }

            pos += segLen;
        }

        return result;
    }

    private static void ParseTiff(ReadOnlySpan<byte> tiff, Dictionary<string, string> result)
    {
        if (tiff.Length < 8) return;
        bool littleEndian;
        if (tiff[0] == (byte)'I' && tiff[1] == (byte)'I') littleEndian = true;
        else if (tiff[0] == (byte)'M' && tiff[1] == (byte)'M') littleEndian = false;
        else return;

        if (ReadU16(tiff, 2, littleEndian) != 42) return;
        var ifd0Offset = (int)ReadU32(tiff, 4, littleEndian);
        var exifSubIfd = ParseIfd(tiff, ifd0Offset, littleEndian, isSubIfd: false, result);
        if (exifSubIfd > 0)
            ParseIfd(tiff, exifSubIfd, littleEndian, isSubIfd: true, result);
    }

    private static int ParseIfd(ReadOnlySpan<byte> tiff, int offset, bool le, bool isSubIfd, Dictionary<string, string> result)
    {
        if (offset < 0 || offset + 2 > tiff.Length) return 0;
        var count = ReadU16(tiff, offset, le);
        var entryPos = offset + 2;
        var subIfdOffset = 0;

        for (var i = 0; i < count; i++)
        {
            if (entryPos + 12 > tiff.Length) break;
            var tag = ReadU16(tiff, entryPos, le);
            var type = ReadU16(tiff, entryPos + 2, le);
            var num = ReadU32(tiff, entryPos + 4, le);
            var valOffsetBytes = tiff.Slice(entryPos + 8, 4);
            entryPos += 12;

            if (!isSubIfd && tag == 0x8769)
            {
                subIfdOffset = (int)ReadU32(valOffsetBytes, 0, le);
                continue;
            }

            if (!isSubIfd)
            {
                switch (tag)
                {
                    case 0x010F: TryAdd("Camera Make", ReadAscii(tiff, type, num, valOffsetBytes, le), result); break;
                    case 0x0110: TryAdd("Camera Model", ReadAscii(tiff, type, num, valOffsetBytes, le), result); break;
                    case 0x0131: TryAdd("Software", ReadAscii(tiff, type, num, valOffsetBytes, le), result); break;
                    case 0x0132: TryAdd("Modified", ReadAscii(tiff, type, num, valOffsetBytes, le), result); break;
                    case 0x0112 when type == 3 && num >= 1:
                        result["Orientation"] = ReadU16(valOffsetBytes, 0, le).ToString(CultureInfo.InvariantCulture);
                        break;
                }
            }
            else
            {
                switch (tag)
                {
                    case 0x9003: TryAdd("Date Taken", ReadAscii(tiff, type, num, valOffsetBytes, le), result); break;
                    case 0x8827 when type == 3 && num >= 1:
                        result["ISO"] = ReadU16(valOffsetBytes, 0, le).ToString(CultureInfo.InvariantCulture);
                        break;
                    case 0x829A:
                        if (TryReadRational(tiff, type, num, valOffsetBytes, le, out var en, out var ed) && en > 0 && ed > 0)
                            result["Exposure"] = en < ed
                                ? string.Create(CultureInfo.InvariantCulture, $"1/{Math.Round((double)ed / en)} s")
                                : string.Create(CultureInfo.InvariantCulture, $"{(double)en / ed:0.##} s");
                        break;
                    case 0x829D:
                        if (TryReadRational(tiff, type, num, valOffsetBytes, le, out var fn, out var fd) && fd > 0)
                            result["Aperture"] = string.Create(CultureInfo.InvariantCulture, $"f/{(double)fn / fd:0.#}");
                        break;
                    case 0x920A:
                        if (TryReadRational(tiff, type, num, valOffsetBytes, le, out var fln, out var fld) && fld > 0)
                            result["Focal Length"] = string.Create(CultureInfo.InvariantCulture, $"{(double)fln / fld:0.#} mm");
                        break;
                }
            }
        }

        return subIfdOffset;
    }

    private static string? ReadAscii(ReadOnlySpan<byte> tiff, ushort type, uint count, ReadOnlySpan<byte> inline, bool le)
    {
        if (type != 2 || count == 0 || count > 512) return null;
        ReadOnlySpan<byte> bytes;
        if (count <= 4)
        {
            bytes = inline[..(int)count];
        }
        else
        {
            var off = (int)ReadU32(inline, 0, le);
            if (off < 0 || off + count > tiff.Length) return null;
            bytes = tiff.Slice(off, (int)count);
        }
        return Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' ');
    }

    private static bool TryReadRational(ReadOnlySpan<byte> tiff, ushort type, uint count, ReadOnlySpan<byte> inline, bool le, out uint num, out uint den)
    {
        num = den = 0;
        if (type != 5 || count < 1) return false;
        var off = (int)ReadU32(inline, 0, le);
        if (off < 0 || off + 8 > tiff.Length) return false;
        num = ReadU32(tiff, off, le);
        den = ReadU32(tiff, off + 4, le);
        return true;
    }

    private static void TryAdd(string key, string? val, Dictionary<string, string> dict)
    {
        if (!string.IsNullOrWhiteSpace(val)) dict[key] = val;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> s, int off, bool le)
        => le ? BinaryPrimitives.ReadUInt16LittleEndian(s.Slice(off, 2)) : BinaryPrimitives.ReadUInt16BigEndian(s.Slice(off, 2));

    private static uint ReadU32(ReadOnlySpan<byte> s, int off, bool le)
        => le ? BinaryPrimitives.ReadUInt32LittleEndian(s.Slice(off, 4)) : BinaryPrimitives.ReadUInt32BigEndian(s.Slice(off, 4));
}
