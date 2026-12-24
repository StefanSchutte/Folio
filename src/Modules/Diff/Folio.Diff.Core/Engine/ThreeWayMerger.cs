using Folio.Diff.Core.Models;

namespace Folio.Diff.Core.Engine;

/// <summary>
/// Line-level 3-way merge engine (Base vs Left &amp; Right) that cleanly auto-merges
/// non-overlapping edits and emits conflict markers when both sides modify the same region.
/// </summary>
public static class ThreeWayMerger
{
    public static ThreeWayMergeResult Merge(string baseText, string leftText, string rightText)
    {
        var baseLines = SplitLines(baseText);
        var leftLines = SplitLines(leftText);
        var rightLines = SplitLines(rightText);

        var leftEdits = BuildBaseMap(baseLines, leftLines);
        var rightEdits = BuildBaseMap(baseLines, rightLines);

        var output = new List<string>();
        var conflicts = 0;
        var autoMerged = 0;

        for (var i = 0; i <= baseLines.Length; i++)
        {
            var lIns = leftEdits.Insertions[i];
            var rIns = rightEdits.Insertions[i];
            if (lIns.Count > 0 || rIns.Count > 0)
            {
                if (lIns.SequenceEqual(rIns, StringComparer.Ordinal))
                {
                    output.AddRange(lIns);
                }
                else if (lIns.Count > 0 && rIns.Count == 0)
                {
                    output.AddRange(lIns);
                    autoMerged++;
                }
                else if (rIns.Count > 0 && lIns.Count == 0)
                {
                    output.AddRange(rIns);
                    autoMerged++;
                }
                else
                {
                    conflicts++;
                    output.Add("<<<<<<< LEFT");
                    output.AddRange(lIns);
                    output.Add("=======");
                    output.AddRange(rIns);
                    output.Add(">>>>>>> RIGHT");
                }
            }

            if (i == baseLines.Length) break;

            var baseLine = baseLines[i];
            var lState = leftEdits.LineReplacements[i];
            var rState = rightEdits.LineReplacements[i];

            if (lState.Changed == false && rState.Changed == false)
            {
                output.Add(baseLine);
            }
            else if (lState.Changed && !rState.Changed)
            {
                if (lState.NewText is not null) output.Add(lState.NewText);
                autoMerged++;
            }
            else if (!lState.Changed && rState.Changed)
            {
                if (rState.NewText is not null) output.Add(rState.NewText);
                autoMerged++;
            }
            else if (string.Equals(lState.NewText, rState.NewText, StringComparison.Ordinal))
            {
                if (lState.NewText is not null) output.Add(lState.NewText);
            }
            else
            {
                conflicts++;
                output.Add("<<<<<<< LEFT");
                if (lState.NewText is not null) output.Add(lState.NewText);
                output.Add("=======");
                if (rState.NewText is not null) output.Add(rState.NewText);
                output.Add(">>>>>>> RIGHT");
            }
        }

        return new ThreeWayMergeResult(string.Join("\n", output), conflicts, autoMerged);
    }

    public sealed record MergeConflictBlock(int Index, string LeftPreview, string RightPreview);

    public static IReadOnlyList<MergeConflictBlock> ParseConflicts(string mergedText)
    {
        var lines = SplitLines(mergedText);
        var list = new List<MergeConflictBlock>();
        var idx = 0;
        var i = 0;
        while (i < lines.Length)
        {
            if (lines[i].StartsWith("<<<<<<<", StringComparison.Ordinal))
            {
                var sep = -1;
                var end = -1;
                for (var k = i + 1; k < lines.Length; k++)
                {
                    if (sep < 0 && lines[k].StartsWith("=======", StringComparison.Ordinal)) sep = k;
                    else if (sep >= 0 && lines[k].StartsWith(">>>>>>>", StringComparison.Ordinal)) { end = k; break; }
                }
                if (sep > i && end > sep)
                {
                    var leftStr = string.Join(" ↵ ", lines[(i + 1)..sep]);
                    var rightStr = string.Join(" ↵ ", lines[(sep + 1)..end]);
                    list.Add(new MergeConflictBlock(idx++, leftStr, rightStr));
                    i = end + 1;
                    continue;
                }
            }
            i++;
        }
        return list;
    }

    public static string ResolveConflict(string mergedText, int conflictIndex, string choice)
    {
        var lines = SplitLines(mergedText);
        var output = new List<string>(lines.Length);
        var current = 0;
        var i = 0;
        while (i < lines.Length)
        {
            if (lines[i].StartsWith("<<<<<<<", StringComparison.Ordinal))
            {
                var sep = -1;
                var end = -1;
                for (var k = i + 1; k < lines.Length; k++)
                {
                    if (sep < 0 && lines[k].StartsWith("=======", StringComparison.Ordinal)) sep = k;
                    else if (sep >= 0 && lines[k].StartsWith(">>>>>>>", StringComparison.Ordinal)) { end = k; break; }
                }
                if (sep > i && end > sep)
                {
                    if (conflictIndex < 0 || current == conflictIndex)
                    {
                        var leftSlice = lines[(i + 1)..sep];
                        var rightSlice = lines[(sep + 1)..end];
                        if (string.Equals(choice, "Left", StringComparison.OrdinalIgnoreCase))
                            output.AddRange(leftSlice);
                        else if (string.Equals(choice, "Right", StringComparison.OrdinalIgnoreCase))
                            output.AddRange(rightSlice);
                        else
                        {
                            output.AddRange(leftSlice);
                            output.AddRange(rightSlice);
                        }
                    }
                    else
                    {
                        for (var k = i; k <= end; k++) output.Add(lines[k]);
                    }
                    current++;
                    i = end + 1;
                    continue;
                }
            }
            output.Add(lines[i++]);
        }
        return string.Join("\n", output);
    }

    private sealed record BaseEditMap(List<string>[] Insertions, (bool Changed, string? NewText)[] LineReplacements);

    private static BaseEditMap BuildBaseMap(string[] baseLines, string[] targetLines)
    {
        var insertions = new List<string>[baseLines.Length + 1];
        for (var i = 0; i < insertions.Length; i++) insertions[i] = [];
        var replacements = new (bool Changed, string? NewText)[baseLines.Length];

        var diff = MyersDiff.Compute(string.Join("\n", baseLines), string.Join("\n", targetLines));
        var baseCursor = 0;

        foreach (var row in diff.SideBySide)
        {
            if (row.LeftKind == DiffLineKind.Unchanged && row.RightKind == DiffLineKind.Unchanged)
            {
                if (baseCursor < baseLines.Length)
                    replacements[baseCursor] = (false, row.LeftText);
                baseCursor++;
            }
            else if (row.LeftKind == DiffLineKind.Removed && row.RightKind == DiffLineKind.Added)
            {
                if (baseCursor < baseLines.Length)
                    replacements[baseCursor] = (true, row.RightText);
                baseCursor++;
            }
            else if (row.LeftKind == DiffLineKind.Removed && row.RightKind == DiffLineKind.Empty)
            {
                if (baseCursor < baseLines.Length)
                    replacements[baseCursor] = (true, null);
                baseCursor++;
            }
            else if (row.LeftKind == DiffLineKind.Empty && row.RightKind == DiffLineKind.Added)
            {
                insertions[Math.Clamp(baseCursor, 0, baseLines.Length)].Add(row.RightText);
            }
        }

        return new BaseEditMap(insertions, replacements);
    }

    private static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
    }
}
