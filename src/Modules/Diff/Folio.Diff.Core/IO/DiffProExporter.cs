using System.Globalization;
using System.Net;
using System.Text;
using Folio.Diff.Core.Models;

namespace Folio.Diff.Core.IO;

public sealed record BinaryHexDiffSummary(string LeftHex, string RightHex, int ChangedBytes, int ComparedBytes);

/// <summary>
/// Folio Diff v8.0 Pro tools:
/// - Binary / Hex byte-level comparison view (16-byte canonical hex + ASCII dump)
/// - Standalone self-contained HTML5 side-by-side diff report export
/// </summary>
public static class DiffProExporter
{
    public static BinaryHexDiffSummary CompareBinaryHex(string leftPath, string rightPath, int maxBytes = 65536)
    {
        var leftBytes = ReadHead(leftPath, maxBytes);
        var rightBytes = ReadHead(rightPath, maxBytes);
        var maxLen = Math.Max(leftBytes.Length, rightBytes.Length);
        var changed = 0;
        for (var i = 0; i < maxLen; i++)
        {
            var lb = i < leftBytes.Length ? leftBytes[i] : -1;
            var rb = i < rightBytes.Length ? rightBytes[i] : -1;
            if (lb != rb) changed++;
        }

        return new BinaryHexDiffSummary(
            FormatHexDump(leftBytes),
            FormatHexDump(rightBytes),
            changed,
            maxLen);
    }

    /// <summary>
    /// Builds a fixed-offset 16-byte/row synchronized binary hex grid with per-byte diff highlight spans
    /// for a window of up to <paramref name="maxBytes"/> bytes (default 1 MB) starting at <paramref name="startOffset"/>.
    /// </summary>
    public static BinaryHexDiffGrid CompareBinaryHexGrid(
        string leftPath,
        string rightPath,
        int maxBytes = 1024 * 1024,
        long startOffset = 0)
    {
        var safeOffset = Math.Max(0, startOffset - (startOffset % 16));
        var leftTotal = new FileInfo(leftPath).Length;
        var rightTotal = new FileInfo(rightPath).Length;
        var actualMax = Math.Max(leftTotal, rightTotal);

        var leftBytes = ReadSlice(leftPath, safeOffset, maxBytes);
        var rightBytes = ReadSlice(rightPath, safeOffset, maxBytes);
        var maxLen = Math.Max(leftBytes.Length, rightBytes.Length);
        var rows = new List<BinaryHexDiffRow>((maxLen + 15) / 16);
        var totalChanged = 0;

        var lHex = new StringBuilder(52);
        var rHex = new StringBuilder(52);
        var lAsc = new StringBuilder(16);
        var rAsc = new StringBuilder(16);

        static void AppendSpan(List<InlineDiffSpan> spans, string text, bool isChanged)
        {
            if (text.Length == 0) return;
            if (spans.Count > 0 && spans[^1].IsChanged == isChanged)
                spans[^1] = new InlineDiffSpan(spans[^1].Text + text, isChanged);
            else
                spans.Add(new InlineDiffSpan(text, isChanged));
        }

        for (var rel = 0; rel < maxLen; rel += 16)
        {
            lHex.Clear();
            rHex.Clear();
            lAsc.Clear();
            rAsc.Clear();
            var lHexSpans = new List<InlineDiffSpan>(18);
            var rHexSpans = new List<InlineDiffSpan>(18);
            var lAscSpans = new List<InlineDiffSpan>(16);
            var rAscSpans = new List<InlineDiffSpan>(16);
            var rowDiffs = 0;

            for (var i = 0; i < 16; i++)
            {
                if (i == 8)
                {
                    lHex.Append(' ');
                    rHex.Append(' ');
                    AppendSpan(lHexSpans, " ", false);
                    AppendSpan(rHexSpans, " ", false);
                }
                var hasL = rel + i < leftBytes.Length;
                var hasR = rel + i < rightBytes.Length;
                var lb = hasL ? leftBytes[rel + i] : -1;
                var rb = hasR ? rightBytes[rel + i] : -1;
                var byteChanged = lb != rb;
                if (byteChanged) rowDiffs++;

                var lHexTok = hasL ? leftBytes[rel + i].ToString("X2", CultureInfo.InvariantCulture) : "  ";
                var rHexTok = hasR ? rightBytes[rel + i].ToString("X2", CultureInfo.InvariantCulture) : "  ";
                lHex.Append(lHexTok);
                rHex.Append(rHexTok);
                AppendSpan(lHexSpans, lHexTok, byteChanged);
                AppendSpan(rHexSpans, rHexTok, byteChanged);
                if (i < 15)
                {
                    lHex.Append(' ');
                    rHex.Append(' ');
                    AppendSpan(lHexSpans, " ", false);
                    AppendSpan(rHexSpans, " ", false);
                }

                var lChar = hasL ? (lb is >= 32 and <= 126 ? (char)lb : '.') : ' ';
                var rChar = hasR ? (rb is >= 32 and <= 126 ? (char)rb : '.') : ' ';
                lAsc.Append(lChar);
                rAsc.Append(rChar);
                AppendSpan(lAscSpans, lChar.ToString(), byteChanged);
                AppendSpan(rAscSpans, rChar.ToString(), byteChanged);
            }

            totalChanged += rowDiffs;
            var absOffset = safeOffset + rel;
            rows.Add(new BinaryHexDiffRow(
                absOffset,
                absOffset.ToString("X8", CultureInfo.InvariantCulture),
                lHex.ToString().TrimEnd(),
                lAsc.ToString(),
                rHex.ToString().TrimEnd(),
                rAsc.ToString(),
                rowDiffs > 0,
                rowDiffs,
                rowDiffs > 0 ? lHexSpans : null,
                rowDiffs > 0 ? rHexSpans : null,
                rowDiffs > 0 ? lAscSpans : null,
                rowDiffs > 0 ? rAscSpans : null));
        }

        var isTruncated = safeOffset > 0 || safeOffset + maxLen < actualMax;
        return new BinaryHexDiffGrid(rows, totalChanged, maxLen, isTruncated, actualMax, safeOffset);
    }

    public static string FormatHexDump(byte[] data)
    {
        var sb = new StringBuilder(data.Length * 5);
        for (var offset = 0; offset < data.Length; offset += 16)
        {
            if (offset > 0) sb.AppendLine();
            sb.Append(offset.ToString("X8", CultureInfo.InvariantCulture)).Append(": ");
            for (var i = 0; i < 16; i++)
            {
                if (offset + i < data.Length)
                    sb.Append(data[offset + i].ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
                else
                    sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append("| ");
            for (var i = 0; i < 16 && offset + i < data.Length; i++)
            {
                var b = data[offset + i];
                sb.Append(b is >= 32 and <= 126 ? (char)b : '.');
            }
        }
        return sb.ToString();
    }

    private static byte[] ReadHead(string path, int maxBytes) => ReadSlice(path, 0, maxBytes);

    private static byte[] ReadSlice(string path, long offset, int maxBytes)
    {
        using var fs = File.OpenRead(path);
        if (offset >= fs.Length) return [];
        fs.Seek(offset, SeekOrigin.Begin);
        var len = (int)Math.Min(maxBytes, fs.Length - offset);
        var buf = new byte[len];
        var read = 0;
        while (read < len)
        {
            var n = fs.Read(buf, read, len - read);
            if (n <= 0) break;
            read += n;
        }
        return read == len ? buf : buf[..read];
    }

    public static void ExportHtmlReport(string leftTitle, string rightTitle, DiffResult result, string destinationPath)
    {
        var sb = new StringBuilder(16384);
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.Append("<title>Folio Diff Report — ").Append(WebUtility.HtmlEncode(leftTitle)).Append(" vs ").Append(WebUtility.HtmlEncode(rightTitle)).AppendLine("</title>");
        sb.AppendLine("""
<style>
  body { margin:0; font-family: ui-sans-serif, system-ui, -apple-system, sans-serif; background:#0d1117; color:#e6edf3; }
  header { padding:16px 24px; background:#161b22; border-bottom:1px solid #30363d; display:flex; justify-content:space-between; align-items:center; }
  .badges span { padding:3px 8px; border-radius:6px; font-size:12px; font-weight:600; margin-left:6px; }
  .add-b { background:#12261e; color:#3fb950; } .rem-b { background:#2d1619; color:#f85149; }
  table { width:100%; border-collapse:collapse; font-family: ui-monospace, Consolas, monospace; font-size:12.5px; table-layout:fixed; }
  th { background:#161b22; color:#8b949e; text-align:left; padding:8px 12px; border-bottom:1px solid #30363d; }
  td { padding:2px 8px; white-space:pre-wrap; word-break:break-word; vertical-align:top; border-bottom:1px solid #1c2128; }
  td.ln { width:46px; text-align:right; color:#6e7681; user-select:none; border-right:1px solid #21262d; }
  td.rem { background:rgba(248,81,73,0.14); } td.add { background:rgba(63,185,80,0.14); } td.emp { background:rgba(139,148,158,0.06); }
  mark.rem { background:rgba(248,81,73,0.38); color:inherit; border-radius:2px; }
  mark.add { background:rgba(63,185,80,0.38); color:inherit; border-radius:2px; }
</style></head><body>
""");
        sb.Append("<header><div><strong>Folio Diff Report</strong> &nbsp;·&nbsp; ")
          .Append(WebUtility.HtmlEncode(leftTitle)).Append(" &harr; ").Append(WebUtility.HtmlEncode(rightTitle))
          .Append("</div><div class=\"badges\"><span class=\"add-b\">+").Append(result.AddedCount)
          .Append("</span><span class=\"rem-b\">&minus;").Append(result.RemovedCount)
          .AppendLine("</span></div></header>");
        sb.AppendLine("<table><thead><tr><th class=\"ln\">#</th><th>").Append(WebUtility.HtmlEncode(leftTitle))
          .Append("</th><th class=\"ln\">#</th><th>").Append(WebUtility.HtmlEncode(rightTitle)).AppendLine("</th></tr></thead><tbody>");

        foreach (var row in result.SideBySide)
        {
            var lCls = row.LeftKind switch { DiffLineKind.Removed => "rem", DiffLineKind.Empty => "emp", _ => "" };
            var rCls = row.RightKind switch { DiffLineKind.Added => "add", DiffLineKind.Empty => "emp", _ => "" };
            sb.Append("<tr><td class=\"ln\">").Append(row.LeftLineLabel).Append("</td><td class=\"").Append(lCls).Append("\">");
            AppendSpans(sb, row.LeftSpans, row.LeftText, "rem");
            sb.Append("</td><td class=\"ln\">").Append(row.RightLineLabel).Append("</td><td class=\"").Append(rCls).Append("\">");
            AppendSpans(sb, row.RightSpans, row.RightText, "add");
            sb.AppendLine("</td></tr>");
        }

        sb.AppendLine("</tbody></table></body></html>");
        var full = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full) ?? ".");
        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
    }

    private static void AppendSpans(StringBuilder sb, IReadOnlyList<InlineDiffSpan>? spans, string fallback, string markCls)
    {
        if (spans is null || spans.Count == 0)
        {
            sb.Append(WebUtility.HtmlEncode(fallback));
            return;
        }
        foreach (var s in spans)
        {
            var enc = WebUtility.HtmlEncode(s.Text);
            if (s.IsChanged) sb.Append("<mark class=\"").Append(markCls).Append("\">").Append(enc).Append("</mark>");
            else sb.Append(enc);
        }
    }
}
