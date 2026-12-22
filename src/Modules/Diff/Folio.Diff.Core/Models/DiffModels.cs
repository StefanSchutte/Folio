using System.Globalization;

namespace Folio.Diff.Core.Models;

public enum DiffLineKind
{
    Unchanged,
    Added,
    Removed,
    Empty
}

public sealed record DiffOptions(
    bool IgnoreWhitespace = false,
    bool IgnoreCase = false);

public sealed record UnifiedDiffLine(
    DiffLineKind Kind,
    int? LeftLine,
    int? RightLine,
    string Text,
    string? RightText = null)
{
    public string EffectiveRightText => RightText ?? Text;

    public string Prefix => Kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "-",
        _ => " "
    };

    public string LeftLineLabel => LeftLine.HasValue
        ? LeftLine.Value.ToString(CultureInfo.InvariantCulture)
        : string.Empty;

    public string RightLineLabel => RightLine.HasValue
        ? RightLine.Value.ToString(CultureInfo.InvariantCulture)
        : string.Empty;
}

public sealed record SideBySideDiffRow(
    int? LeftLine,
    string LeftText,
    DiffLineKind LeftKind,
    int? RightLine,
    string RightText,
    DiffLineKind RightKind)
{
    public string LeftLineLabel => LeftLine.HasValue
        ? LeftLine.Value.ToString(CultureInfo.InvariantCulture)
        : string.Empty;

    public string RightLineLabel => RightLine.HasValue
        ? RightLine.Value.ToString(CultureInfo.InvariantCulture)
        : string.Empty;

    public bool IsChange => LeftKind != DiffLineKind.Unchanged || RightKind != DiffLineKind.Unchanged;
}

public sealed record DiffResult(
    IReadOnlyList<UnifiedDiffLine> Unified,
    IReadOnlyList<SideBySideDiffRow> SideBySide,
    IReadOnlyList<int> HunkRowIndices,
    int AddedCount,
    int RemovedCount,
    int UnchangedCount)
{
    public bool IsIdentical => AddedCount == 0 && RemovedCount == 0;
}

public sealed record ParsedPatch(
    string LeftTitle,
    string RightTitle,
    string LeftText,
    string RightText);
