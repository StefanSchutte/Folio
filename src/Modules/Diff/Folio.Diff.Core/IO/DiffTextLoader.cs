using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Folio.Diff.Core.Models;
using SkiaSharp;
using UglyToad.PdfPig;

namespace Folio.Diff.Core.IO;

public static partial class DiffTextLoader
{
    private const long MaxTextFileBytes = 10L * 1024 * 1024;

    [GeneratedRegex(@"^@@\s+-\d+(?:,(\d+))?\s+\+\d+(?:,(\d+))?\s+@@", RegexOptions.CultureInvariant)]
    private static partial Regex HunkHeaderRegex();

    public static string LoadFileText(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        if (!File.Exists(full))
            throw new FileNotFoundException("File not found.", full);

        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (ext == ".pdf")
            return ExtractPdfText(full);
        if (ext == ".docx")
            return ExtractDocxText(full);
        if (ext == ".xlsx")
            return ExtractXlsxText(full);
        if (ext is ".zip" or ".tar" or ".tgz" || full.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
            return ExtractArchiveManifest(full);

        var fi = new FileInfo(full);
        if (fi.Length > MaxTextFileBytes)
            throw new InvalidDataException($"File is too large to diff as text ({fi.Length / (1024 * 1024)} MB; limit is 10 MB).");

        // Reject binary files containing NUL bytes in the leading sample
        using (var probe = File.OpenRead(full))
        {
            var buf = new byte[(int)Math.Min(8192, fi.Length)];
            var read = probe.Read(buf, 0, buf.Length);
            if (Array.IndexOf(buf, (byte)0, 0, read) >= 0)
                throw new InvalidDataException("Binary file cannot be compared as text.");
        }

        return File.ReadAllText(full, Encoding.UTF8);
    }

    public static string ExtractPdfText(string pdfPath)
    {
        var sb = new StringBuilder();
        using var doc = PdfDocument.Open(pdfPath);
        foreach (var page in doc.GetPages())
        {
            if (sb.Length > 0)
                sb.AppendLine();

            sb.Append(CultureInfo.InvariantCulture, $"--- Page {page.Number} ---").AppendLine();
            var words = page.GetWords()?.ToList();
            if (words is null || words.Count == 0)
                continue;

            // Group words into visual lines (top-to-bottom Y, left-to-right X)
            var lines = new List<(double BaselineY, List<UglyToad.PdfPig.Content.Word> Words)>();
            foreach (var word in words.OrderByDescending(w => w.BoundingBox.Bottom))
            {
                var y = word.BoundingBox.Bottom;
                var bucket = lines.FirstOrDefault(l => Math.Abs(l.BaselineY - y) <= 3.0);
                if (bucket.Words is not null)
                    bucket.Words.Add(word);
                else
                    lines.Add((y, [word]));
            }

            foreach (var (_, lineWords) in lines.OrderByDescending(l => l.BaselineY))
            {
                sb.AppendLine(string.Join(' ', lineWords.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)));
            }
        }
        return sb.ToString();
    }

    public static string ExtractDocxText(string docxPath)
    {
        var sb = new StringBuilder();
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is null) return string.Empty;

        foreach (var child in body.ChildElements)
        {
            if (child is Paragraph p)
            {
                var line = string.Concat(p.Descendants<Text>().Select(t => t.Text));
                sb.AppendLine(line);
            }
            else if (child is Table tbl)
            {
                foreach (var row in tbl.Elements<TableRow>())
                {
                    var cells = row.Elements<TableCell>()
                        .Select(c => string.Join(" ", c.Elements<Paragraph>().Select(p2 => string.Concat(p2.Descendants<Text>().Select(t => t.Text)))).Trim());
                    sb.AppendLine("| " + string.Join(" | ", cells) + " |");
                }
            }
        }
        return sb.ToString().TrimEnd();
    }

    public static string ExtractXlsxText(string xlsxPath)
    {
        var sb = new StringBuilder();
        using var wb = new XLWorkbook(xlsxPath);
        foreach (var ws in wb.Worksheets)
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"=== Sheet: {ws.Name} ===");
            var range = ws.RangeUsed();
            if (range is null) continue;
            foreach (var row in range.RowsUsed())
            {
                var cells = new List<string>();
                foreach (var c in row.CellsUsed())
                {
                    var val = c.GetFormattedString();
                    var f = c.HasFormula ? $" [={c.FormulaA1}]" : string.Empty;
                    cells.Add($"{c.Address.ToStringRelative()}: {val}{f}");
                }
                if (cells.Count > 0) sb.AppendLine(string.Join("  |  ", cells));
            }
        }
        return sb.ToString().TrimEnd();
    }

    public static string ExtractArchiveManifest(string archivePath)
    {
        var lines = new List<string>();
        var lower = archivePath.ToLowerInvariant();
        if (lower.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries.OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase))
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{e.FullName}  ({e.Length} B, packed {e.CompressedLength} B)"));
        }
        else
        {
            using var fs = File.OpenRead(archivePath);
            using Stream stream = (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
                ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var reader = new TarReader(stream);
            while (reader.GetNextEntry() is { } entry)
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{entry.Name}  ({entry.Length} B)"));
            lines.Sort(StringComparer.OrdinalIgnoreCase);
        }
        return string.Join(Environment.NewLine, lines);
    }

    public static IReadOnlyList<SpreadsheetCellDiff> CompareSpreadsheets(string leftPath, string rightPath)
    {
        var leftCells = ReadSpreadsheetCells(leftPath);
        var rightCells = ReadSpreadsheetCells(rightPath);

        var allKeys = new SortedSet<(string Sheet, string Addr)>(
            Comparer<(string Sheet, string Addr)>.Create((a, b) =>
            {
                var c = StringComparer.OrdinalIgnoreCase.Compare(a.Sheet, b.Sheet);
                return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.Addr, b.Addr);
            }));
        foreach (var k in leftCells.Keys) allKeys.Add(k);
        foreach (var k in rightCells.Keys) allKeys.Add(k);

        var diffs = new List<SpreadsheetCellDiff>();
        foreach (var key in allKeys)
        {
            var hasL = leftCells.TryGetValue(key, out var lv);
            var hasR = rightCells.TryGetValue(key, out var rv);
            if (hasL && !hasR)
                diffs.Add(new(key.Sheet, key.Addr, lv.Display, "", lv.Formula, "", "Removed"));
            else if (!hasL && hasR)
                diffs.Add(new(key.Sheet, key.Addr, "", rv.Display, "", rv.Formula, "Added"));
            else if (!string.Equals(lv.Display, rv.Display, StringComparison.Ordinal) ||
                     !string.Equals(lv.Formula, rv.Formula, StringComparison.OrdinalIgnoreCase))
                diffs.Add(new(key.Sheet, key.Addr, lv.Display, rv.Display, lv.Formula, rv.Formula, "Modified"));
        }
        return diffs;
    }

    private static Dictionary<(string Sheet, string Addr), (string Display, string Formula)> ReadSpreadsheetCells(string path)
    {
        var map = new Dictionary<(string Sheet, string Addr), (string Display, string Formula)>();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".csv")
        {
            var rows = ParseCsvRows(File.ReadAllText(path, Encoding.UTF8));
            for (var r = 0; r < rows.Count; r++)
            {
                var cols = rows[r];
                for (var c = 0; c < cols.Count; c++)
                {
                    var val = cols[c].Trim();
                    if (string.IsNullOrEmpty(val)) continue;
                    var addr = $"{ColumnIndexToLetters(c)}{r + 1}";
                    map[("CSV", addr)] = (val, string.Empty);
                }
            }
            return map;
        }

        using var wb = new XLWorkbook(path);
        foreach (var ws in wb.Worksheets)
        {
            var used = ws.RangeUsed();
            if (used is null) continue;
            foreach (var cell in used.CellsUsed())
            {
                var disp = cell.GetFormattedString();
                var formula = cell.HasFormula ? "=" + cell.FormulaA1 : string.Empty;
                map[(ws.Name, cell.Address.ToStringRelative())] = (disp, formula);
            }
        }
        return map;
    }

    public static List<List<string>> ParseCsvRows(string text)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;

        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"' && field.Length == 0)
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    currentRow.Add(field.ToString());
                    field.Clear();
                    rows.Add(currentRow);
                    currentRow = [];
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }

    private static string ColumnIndexToLetters(int index)
    {
        var sb = new StringBuilder();
        var n = index + 1;
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    public static ImageDiffReport CompareImages(string leftPath, string rightPath, int colorTolerance = 6)
    {
        var tol = Math.Clamp(colorTolerance, 0, 128);
        using var bmpL = LoadBgra(leftPath);
        using var bmpR = LoadBgra(rightPath);

        var w = Math.Max(bmpL.Width, bmpR.Width);
        var h = Math.Max(bmpL.Height, bmpR.Height);

        using var normL = NormalizeToCanvas(bmpL, w, h);
        using var normR = NormalizeToCanvas(bmpR, w, h);
        using var heat = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));

        var spanL = normL.GetPixelSpan();
        var spanR = normR.GetPixelSpan();
        var spanH = heat.GetPixelSpan();
        var changed = 0;
        var total = w * h;

        for (var y = 0; y < h; y++)
        {
            var rowL = y * normL.RowBytes;
            var rowR = y * normR.RowBytes;
            var rowH = y * heat.RowBytes;
            for (var x = 0; x < w; x++)
            {
                var off = x * 4;
                var db = Math.Abs(spanL[rowL + off] - spanR[rowR + off]);
                var dg = Math.Abs(spanL[rowL + off + 1] - spanR[rowR + off + 1]);
                var dr = Math.Abs(spanL[rowL + off + 2] - spanR[rowR + off + 2]);
                var da = Math.Abs(spanL[rowL + off + 3] - spanR[rowR + off + 3]);
                var delta = Math.Max(Math.Max(dr, dg), Math.Max(db, da));

                if (delta > tol)
                {
                    changed++;
                    spanH[rowH + off] = 48;
                    spanH[rowH + off + 1] = (byte)Math.Max(30, 120 - delta / 2);
                    spanH[rowH + off + 2] = 244; // bright red/coral diff hotspot
                    spanH[rowH + off + 3] = 255;
                }
                else
                {
                    // Dimmed grayscale context pixel
                    var lum = (byte)((spanL[rowL + off + 2] * 30 + spanL[rowL + off + 1] * 59 + spanL[rowL + off] * 11) / 100 / 3);
                    spanH[rowH + off] = lum;
                    spanH[rowH + off + 1] = lum;
                    spanH[rowH + off + 2] = lum;
                    spanH[rowH + off + 3] = 255;
                }
            }
        }

        var pct = total > 0 ? changed * 100.0 / total : 0.0;
        return new ImageDiffReport(w, h, changed, Math.Round(pct, 2), EncodePng(normL), EncodePng(normR), EncodePng(heat), tol);
    }

    private static SKBitmap LoadBgra(string path)
    {
        using var fs = File.OpenRead(path);
        using var codec = SKCodec.Create(fs) ?? throw new InvalidDataException($"Unsupported image: {Path.GetFileName(path)}");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(info);
        codec.GetPixels(info, bmp.GetPixels());
        return bmp;
    }

    private static SKBitmap NormalizeToCanvas(SKBitmap src, int w, int h)
    {
        var dst = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        using var img = SKImage.FromBitmap(src);
        canvas.DrawImage(img, 0f, 0f, SKSamplingOptions.Default);
        return dst;
    }

    private static byte[] EncodePng(SKBitmap bmp)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static ParsedPatch ParseUnifiedPatch(string patchText, string? fallbackTitle = null)
    {
        var leftTitle = "Original";
        var rightTitle = "Modified";
        var leftLines = new List<string>();
        var rightLines = new List<string>();
        var inHunk = false;
        var sawHunk = false;
        var sawFileHeaders = false;
        var remLeft = 0;
        var remRight = 0;

        var normalized = (patchText ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var rawLines = normalized.Split('\n');
        var lineCount = rawLines.Length;
        if (lineCount > 0 && rawLines[^1].Length == 0 && normalized.EndsWith('\n'))
            lineCount--;

        for (var idx = 0; idx < lineCount; idx++)
        {
            var line = rawLines[idx];
            var insideActiveHunk = inHunk && (remLeft > 0 || remRight > 0);

            if (!insideActiveHunk)
            {
                if (line.StartsWith("--- ", StringComparison.Ordinal))
                {
                    leftTitle = CleanPatchHeader(line[4..], "a/", leftTitle);
                    sawFileHeaders = true;
                    inHunk = false;
                    continue;
                }
                if (line.StartsWith("+++ ", StringComparison.Ordinal))
                {
                    rightTitle = CleanPatchHeader(line[4..], "b/", rightTitle);
                    sawFileHeaders = true;
                    inHunk = false;
                    continue;
                }
                var hunkMatch = HunkHeaderRegex().Match(line);
                if (hunkMatch.Success)
                {
                    if (sawHunk)
                    {
                        leftLines.Add(string.Empty);
                        rightLines.Add(string.Empty);
                    }
                    remLeft = hunkMatch.Groups[1].Success
                        ? int.Parse(hunkMatch.Groups[1].Value, CultureInfo.InvariantCulture)
                        : 1;
                    remRight = hunkMatch.Groups[2].Success
                        ? int.Parse(hunkMatch.Groups[2].Value, CultureInfo.InvariantCulture)
                        : 1;
                    inHunk = true;
                    sawHunk = true;
                    continue;
                }
                if (line.StartsWith("diff --git ", StringComparison.Ordinal) ||
                    line.StartsWith("index ", StringComparison.Ordinal) ||
                    line.StartsWith("new file mode ", StringComparison.Ordinal) ||
                    line.StartsWith("deleted file mode ", StringComparison.Ordinal))
                {
                    inHunk = false;
                    continue;
                }
            }

            if (line.StartsWith("\\ No newline", StringComparison.Ordinal))
                continue;

            if (!inHunk)
                continue;

            if (line.StartsWith('+'))
            {
                rightLines.Add(line[1..]);
                if (remRight > 0) remRight--;
            }
            else if (line.StartsWith('-'))
            {
                leftLines.Add(line[1..]);
                if (remLeft > 0) remLeft--;
            }
            else if (line.StartsWith(' '))
            {
                var content = line[1..];
                leftLines.Add(content);
                rightLines.Add(content);
                if (remLeft > 0) remLeft--;
                if (remRight > 0) remRight--;
            }
            else if (line.Length == 0)
            {
                leftLines.Add(string.Empty);
                rightLines.Add(string.Empty);
                if (remLeft > 0) remLeft--;
                if (remRight > 0) remRight--;
            }
            else
            {
                leftLines.Add(line);
                rightLines.Add(line);
                if (remLeft > 0) remLeft--;
                if (remRight > 0) remRight--;
            }
        }

        if (!sawHunk)
        {
            if (sawFileHeaders)
                return new ParsedPatch(leftTitle, rightTitle, string.Empty, string.Empty);

            if (!string.IsNullOrWhiteSpace(normalized))
                return new ParsedPatch(fallbackTitle ?? leftTitle, rightTitle, normalized, normalized);
        }

        return new ParsedPatch(
            leftTitle,
            rightTitle,
            string.Join(Environment.NewLine, leftLines),
            string.Join(Environment.NewLine, rightLines));
    }

    private static string CleanPatchHeader(string raw, string prefixToStrip, string fallback)
    {
        var tab = raw.IndexOf('\t');
        var name = (tab >= 0 ? raw[..tab] : raw).Trim();
        if (name.StartsWith(prefixToStrip, StringComparison.Ordinal))
            name = name[prefixToStrip.Length..];
        return string.IsNullOrWhiteSpace(name) || name == "/dev/null" ? fallback : name;
    }
}
