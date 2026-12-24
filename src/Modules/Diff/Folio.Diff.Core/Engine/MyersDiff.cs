using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Folio.Diff.Core.Models;

namespace Folio.Diff.Core.Engine;

/// <summary>
/// From-scratch Myers O(ND) shortest-edit-script diff engine with common prefix/suffix
/// trimming, side-by-side alignment, hunk indexing, and unified patch formatting.
/// </summary>
public static class MyersDiff
{
    private const int MaxMyersEditDistance = 2000;

    public static string[] SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                             .Replace('\r', '\n');
        var lines = normalized.Split('\n');

        // Trim a single trailing empty sentinel produced by a final newline so
        // standard LF-terminated files don't report a phantom trailing blank line.
        if (lines.Length > 0 && lines[^1].Length == 0 && normalized.EndsWith('\n'))
            return lines[..^1];

        return lines;
    }

    public static DiffResult Compute(string? leftText, string? rightText, DiffOptions? options = null)
    {
        var opts = options ?? new DiffOptions();
        var rawLeft = SplitLines(leftText);
        var rawRight = SplitLines(rightText);

        string[] left = rawLeft;
        string[] right = rawRight;
        if (opts.IgnoreBlankLines)
        {
            left = rawLeft.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
            right = rawRight.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        }

        var normLeft = NormalizeAll(left, opts);
        var normRight = NormalizeAll(right, opts);

        var n = left.Length;
        var m = right.Length;

        var prefix = 0;
        while (prefix < n && prefix < m && string.Equals(normLeft[prefix], normRight[prefix], StringComparison.Ordinal))
            prefix++;

        var suffix = 0;
        while (suffix < n - prefix && suffix < m - prefix &&
               string.Equals(normLeft[n - 1 - suffix], normRight[m - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var unified = new List<UnifiedDiffLine>(n + m);

        for (var i = 0; i < prefix; i++)
            unified.Add(new(DiffLineKind.Unchanged, i + 1, i + 1, left[i], right[i]));

        var sn = n - prefix - suffix;
        var sm = m - prefix - suffix;

        if (sn == 0 && sm > 0)
        {
            for (var j = 0; j < sm; j++)
                unified.Add(new(DiffLineKind.Added, null, prefix + j + 1, right[prefix + j]));
        }
        else if (sm == 0 && sn > 0)
        {
            for (var i = 0; i < sn; i++)
                unified.Add(new(DiffLineKind.Removed, prefix + i + 1, null, left[prefix + i]));
        }
        else if (sn > 0 && sm > 0)
        {
            var middle = ComputeMyersCore(normLeft, normRight, left, right, prefix, sn, sm);
            unified.AddRange(middle);
        }

        for (var i = 0; i < suffix; i++)
        {
            var li = n - suffix + i;
            var ri = m - suffix + i;
            unified.Add(new(DiffLineKind.Unchanged, li + 1, ri + 1, left[li], right[ri]));
        }

        return BuildResult(unified, opts);
    }

    private static List<UnifiedDiffLine> ComputeMyersCore(
        string[] normLeft,
        string[] normRight,
        string[] left,
        string[] right,
        int prefix,
        int sn,
        int sm)
    {
        var max = sn + sm;
        var limit = Math.Min(max, MaxMyersEditDistance);
        var offset = limit + 1;
        var v = new int[2 * (limit + 1) + 1];
        var trace = new List<int[]>(Math.Min(limit + 1, 256));
        var foundD = -1;

        for (var d = 0; d <= limit; d++)
        {
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (d == 0)
                {
                    x = 0;
                }
                else if (k == -d || (k != d && v[k - 1 + offset] < v[k + 1 + offset]))
                {
                    x = v[k + 1 + offset];
                }
                else
                {
                    x = v[k - 1 + offset] + 1;
                }

                var y = x - k;
                while (x < sn && y < sm &&
                       string.Equals(normLeft[prefix + x], normRight[prefix + y], StringComparison.Ordinal))
                {
                    x++;
                    y++;
                }

                v[k + offset] = x;
                if (x == sn && y == sm)
                    foundD = d;
            }

            var snap = new int[2 * d + 1];
            Array.Copy(v, offset - d, snap, 0, 2 * d + 1);
            trace.Add(snap);

            if (foundD >= 0)
                break;
        }

        if (foundD < 0)
            return BuildFallbackReplace(left, right, prefix, sn, sm);

        var reversed = new List<UnifiedDiffLine>(sn + sm);
        var cx = sn;
        var cy = sm;

        for (var d = foundD; d >= 0; d--)
        {
            if (d == 0)
            {
                while (cx > 0 && cy > 0)
                {
                    cx--;
                    cy--;
                    reversed.Add(new(DiffLineKind.Unchanged, prefix + cx + 1, prefix + cy + 1, left[prefix + cx], right[prefix + cy]));
                }
                break;
            }

            var k = cx - cy;
            var prev = trace[d - 1];
            var prevD = d - 1;

            int prevK;
            if (k == -d || (k != d && prev[k - 1 + prevD] < prev[k + 1 + prevD]))
                prevK = k + 1;
            else
                prevK = k - 1;

            var prevX = prev[prevK + prevD];
            var prevY = prevX - prevK;

            while (cx > prevX && cy > prevY)
            {
                cx--;
                cy--;
                reversed.Add(new(DiffLineKind.Unchanged, prefix + cx + 1, prefix + cy + 1, left[prefix + cx], right[prefix + cy]));
            }

            if (cx == prevX)
            {
                reversed.Add(new(DiffLineKind.Added, null, prefix + cy, right[prefix + cy - 1]));
            }
            else
            {
                reversed.Add(new(DiffLineKind.Removed, prefix + cx, null, left[prefix + cx - 1]));
            }

            cx = prevX;
            cy = prevY;
        }

        reversed.Reverse();
        return reversed;
    }

    private static List<UnifiedDiffLine> BuildFallbackReplace(
        string[] left,
        string[] right,
        int prefix,
        int sn,
        int sm)
    {
        var list = new List<UnifiedDiffLine>(sn + sm);
        for (var i = 0; i < sn; i++)
            list.Add(new(DiffLineKind.Removed, prefix + i + 1, null, left[prefix + i]));
        for (var j = 0; j < sm; j++)
            list.Add(new(DiffLineKind.Added, null, prefix + j + 1, right[prefix + j]));
        return list;
    }

    private static DiffResult BuildResult(List<UnifiedDiffLine> unified, DiffOptions opts)
    {
        var sideBySide = new List<SideBySideDiffRow>(unified.Count);
        var hunkRows = new List<int>();
        var added = 0;
        var removed = 0;
        var unchanged = 0;

        var i = 0;
        while (i < unified.Count)
        {
            var item = unified[i];
            if (item.Kind == DiffLineKind.Unchanged)
            {
                unchanged++;
                sideBySide.Add(new(
                    item.LeftLine, item.Text, DiffLineKind.Unchanged,
                    item.RightLine, item.EffectiveRightText, DiffLineKind.Unchanged));
                i++;
                continue;
            }

            var removedRun = new List<UnifiedDiffLine>();
            var addedRun = new List<UnifiedDiffLine>();
            while (i < unified.Count && unified[i].Kind != DiffLineKind.Unchanged)
            {
                if (unified[i].Kind == DiffLineKind.Removed)
                    removedRun.Add(unified[i]);
                else
                    addedRun.Add(unified[i]);
                i++;
            }

            removed += removedRun.Count;
            added += addedRun.Count;

            if (sideBySide.Count == 0 || !sideBySide[^1].IsChange)
                hunkRows.Add(sideBySide.Count);

            var pairCount = Math.Max(removedRun.Count, addedRun.Count);
            for (var p = 0; p < pairCount; p++)
            {
                var hasL = p < removedRun.Count;
                var hasR = p < addedRun.Count;
                IReadOnlyList<InlineDiffSpan>? leftSpans = null;
                IReadOnlyList<InlineDiffSpan>? rightSpans = null;
                if (hasL && hasR)
                    (leftSpans, rightSpans) = ComputeInlineSpans(removedRun[p].Text, addedRun[p].Text, opts);

                sideBySide.Add(new(
                    hasL ? removedRun[p].LeftLine : null,
                    hasL ? removedRun[p].Text : string.Empty,
                    hasL ? DiffLineKind.Removed : DiffLineKind.Empty,
                    hasR ? addedRun[p].RightLine : null,
                    hasR ? addedRun[p].Text : string.Empty,
                    hasR ? DiffLineKind.Added : DiffLineKind.Empty,
                    leftSpans,
                    rightSpans));
            }
        }

        return new DiffResult(unified, sideBySide, hunkRows, added, removed, unchanged);
    }

    /// <summary>
    /// Computes word/token-level inline highlights for a paired modified line (like GitHub / VS Code).
    /// </summary>
    public static (IReadOnlyList<InlineDiffSpan> Left, IReadOnlyList<InlineDiffSpan> Right) ComputeInlineSpans(
        string leftLine,
        string rightLine,
        DiffOptions? options = null)
    {
        var opts = options ?? new DiffOptions();
        var a = TokenizeLine(leftLine);
        var b = TokenizeLine(rightLine);
        if (a.Count == 0 || b.Count == 0 || a.Count > 180 || b.Count > 180)
            return ([new InlineDiffSpan(leftLine, true)], [new InlineDiffSpan(rightLine, true)]);

        var cmp = opts.IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var n = a.Count;
        var m = b.Count;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                if (cmp.Equals(a[i], b[j]))
                    dp[i, j] = dp[i + 1, j + 1] + 1;
                else
                    dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var leftSpans = new List<InlineDiffSpan>();
        var rightSpans = new List<InlineDiffSpan>();
        void Append(List<InlineDiffSpan> list, string text, bool changed)
        {
            if (list.Count > 0 && list[^1].IsChanged == changed)
                list[^1] = new InlineDiffSpan(list[^1].Text + text, changed);
            else
                list.Add(new InlineDiffSpan(text, changed));
        }

        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (cmp.Equals(a[x], b[y]))
            {
                Append(leftSpans, a[x], false);
                Append(rightSpans, b[y], false);
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                Append(leftSpans, a[x++], true);
            }
            else
            {
                Append(rightSpans, b[y++], true);
            }
        }
        while (x < n) Append(leftSpans, a[x++], true);
        while (y < m) Append(rightSpans, b[y++], true);

        return (leftSpans, rightSpans);
    }

    private static List<string> TokenizeLine(string line)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < line.Length)
        {
            var start = i;
            var ch = line[i];
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
            }
            else if (char.IsWhiteSpace(ch))
            {
                while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            }
            else
            {
                i++;
            }
            tokens.Add(line[start..i]);
        }
        return tokens;
    }

    public static string FormatUnifiedPatch(string leftName, string rightName, DiffResult result, int contextLines = 3)
    {
        var sb = new StringBuilder();
        var lName = string.IsNullOrWhiteSpace(leftName) ? "left.txt" : leftName.Trim();
        var rName = string.IsNullOrWhiteSpace(rightName) ? "right.txt" : rightName.Trim();

        sb.Append("--- a/").AppendLine(lName);
        sb.Append("+++ b/").AppendLine(rName);

        var lines = result.Unified;
        if (lines.Count == 0 || result.IsIdentical)
            return sb.ToString();

        var ctx = Math.Max(0, contextLines);
        var ranges = new List<(int Start, int End)>();

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind == DiffLineKind.Unchanged)
                continue;

            var start = Math.Max(0, i - ctx);
            var end = Math.Min(lines.Count - 1, i + ctx);
            if (ranges.Count > 0 && start <= ranges[^1].End + 1)
                ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, end));
            else
                ranges.Add((start, end));
        }

        foreach (var (start, end) in ranges)
        {
            var leftCount = 0;
            var rightCount = 0;
            int? firstLeft = null;
            int? firstRight = null;

            for (var i = start; i <= end; i++)
            {
                var line = lines[i];
                if (line.Kind != DiffLineKind.Added)
                {
                    firstLeft ??= line.LeftLine;
                    leftCount++;
                }
                if (line.Kind != DiffLineKind.Removed)
                {
                    firstRight ??= line.RightLine;
                    rightCount++;
                }
            }

            var leftStart = firstLeft ?? (start > 0 ? (lines[start - 1].LeftLine ?? 0) : 0);
            var rightStart = firstRight ?? (start > 0 ? (lines[start - 1].RightLine ?? 0) : 0);

            sb.Append(CultureInfo.InvariantCulture, $"@@ -{leftStart},{leftCount} +{rightStart},{rightCount} @@")
              .AppendLine();

            for (var i = start; i <= end; i++)
                sb.Append(lines[i].Prefix).AppendLine(lines[i].Text);
        }

        return sb.ToString();
    }

    private static string[] NormalizeAll(string[] lines, DiffOptions opts)
    {
        Regex? ignoreRx = null;
        if (!string.IsNullOrWhiteSpace(opts.IgnoreRegexPattern))
        {
            try { ignoreRx = new Regex(opts.IgnoreRegexPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)); }
            catch { ignoreRx = null; }
        }

        if (!opts.IgnoreWhitespace && !opts.IgnoreCase && ignoreRx is null)
            return lines;

        var result = new string[lines.Length];
        for (var i = 0; i < lines.Length; i++)
            result[i] = NormalizeLine(lines[i], opts, ignoreRx);
        return result;
    }

    private static string NormalizeLine(string line, DiffOptions opts, Regex? ignoreRx)
    {
        var s = line;
        if (ignoreRx is not null)
        {
            try { s = ignoreRx.Replace(s, string.Empty); }
            catch { /* regex timeout */ }
        }
        if (opts.IgnoreWhitespace)
        {
            var sb = new StringBuilder(s.Length);
            var inWs = false;
            foreach (var ch in s.Trim())
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!inWs)
                    {
                        sb.Append(' ');
                        inWs = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    inWs = false;
                }
            }
            s = sb.ToString();
        }

        if (opts.IgnoreCase)
            s = s.ToUpperInvariant();

        return s;
    }
}
