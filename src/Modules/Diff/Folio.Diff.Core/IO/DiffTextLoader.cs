using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Folio.Diff.Core.Models;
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

        var ext = Path.GetExtension(full);
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
            return ExtractPdfText(full);
        if (string.Equals(ext, ".docx", StringComparison.OrdinalIgnoreCase))
            return ExtractDocxText(full);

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
