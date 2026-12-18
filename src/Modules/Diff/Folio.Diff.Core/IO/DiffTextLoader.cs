using System.Globalization;
using System.Text;
using Folio.Diff.Core.Models;
using UglyToad.PdfPig;

namespace Folio.Diff.Core.IO;

public static class DiffTextLoader
{
    public static string LoadFileText(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        if (!File.Exists(full))
            throw new FileNotFoundException("File not found.", full);

        if (string.Equals(Path.GetExtension(full), ".pdf", StringComparison.OrdinalIgnoreCase))
            return ExtractPdfText(full);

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
            var words = page.GetWords();
            if (words is null)
                continue;

            double? currentBaseline = null;
            var firstOnLine = true;
            foreach (var word in words)
            {
                var y = word.BoundingBox.Bottom;
                if (currentBaseline is null || Math.Abs(y - currentBaseline.Value) > 3.0)
                {
                    if (currentBaseline is not null)
                        sb.AppendLine();
                    currentBaseline = y;
                    firstOnLine = true;
                }

                if (!firstOnLine)
                    sb.Append(' ');

                sb.Append(word.Text);
                firstOnLine = false;
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static ParsedPatch ParseUnifiedPatch(string patchText, string? fallbackTitle = null)
    {
        var leftTitle = "Original";
        var rightTitle = "Modified";
        var leftLines = new List<string>();
        var rightLines = new List<string>();
        var inHunk = false;
        var sawHunk = false;

        var normalized = (patchText ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

        foreach (var line in normalized.Split('\n'))
        {
            if (line.StartsWith("--- ", StringComparison.Ordinal))
            {
                leftTitle = CleanPatchHeader(line[4..], "a/", leftTitle);
                continue;
            }
            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                rightTitle = CleanPatchHeader(line[4..], "b/", rightTitle);
                continue;
            }
            if (line.StartsWith("@@ ", StringComparison.Ordinal) || line.StartsWith("@@\t", StringComparison.Ordinal))
            {
                if (sawHunk)
                {
                    leftLines.Add(string.Empty);
                    rightLines.Add(string.Empty);
                }
                inHunk = true;
                sawHunk = true;
                continue;
            }
            if (line.StartsWith("diff --git ", StringComparison.Ordinal) ||
                line.StartsWith("index ", StringComparison.Ordinal) ||
                line.StartsWith("new file mode ", StringComparison.Ordinal) ||
                line.StartsWith("deleted file mode ", StringComparison.Ordinal) ||
                line.StartsWith("\\ No newline", StringComparison.Ordinal))
            {
                continue;
            }

            if (!inHunk)
                continue;

            if (line.StartsWith('+'))
            {
                rightLines.Add(line[1..]);
            }
            else if (line.StartsWith('-'))
            {
                leftLines.Add(line[1..]);
            }
            else if (line.StartsWith(' '))
            {
                var content = line[1..];
                leftLines.Add(content);
                rightLines.Add(content);
            }
            else if (line.Length > 0)
            {
                leftLines.Add(line);
                rightLines.Add(line);
            }
        }

        if (!sawHunk && !string.IsNullOrWhiteSpace(normalized))
        {
            return new ParsedPatch(
                fallbackTitle ?? leftTitle,
                rightTitle,
                normalized,
                normalized);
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
