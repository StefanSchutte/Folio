using System.Globalization;

namespace Folio.Diff.Core.Models;

public enum DiffLineKind
{
    Unchanged,
    Added,
    Removed,
    Empty
}

public enum DiffAlgorithm
{
    Auto,
    Myers,
    Patience
}

public sealed record DiffOptions(
    bool IgnoreWhitespace = false,
    bool IgnoreCase = false,
    bool IgnoreBlankLines = false,
    string? IgnoreRegexPattern = null,
    DiffAlgorithm Algorithm = DiffAlgorithm.Auto);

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

public sealed record InlineDiffSpan(string Text, bool IsChanged);

public sealed record SideBySideDiffRow(
    int? LeftLine,
    string LeftText,
    DiffLineKind LeftKind,
    int? RightLine,
    string RightText,
    DiffLineKind RightKind,
    IReadOnlyList<InlineDiffSpan>? LeftSpans = null,
    IReadOnlyList<InlineDiffSpan>? RightSpans = null)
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

public enum FolderDiffStatus
{
    Modified,
    Added,
    Removed,
    Identical
}

public sealed record FolderDiffEntry(
    string RelativePath,
    FolderDiffStatus Status,
    string? LeftFullPath,
    string? RightFullPath,
    long LeftSizeBytes,
    long RightSizeBytes)
{
    public string StatusLabel => Status switch
    {
        FolderDiffStatus.Added => "ADDED",
        FolderDiffStatus.Removed => "REMOVED",
        FolderDiffStatus.Modified => "MODIFIED",
        _ => "SAME"
    };

    public string SizeSummary => Status switch
    {
        FolderDiffStatus.Added => $"+{FormatSize(RightSizeBytes)}",
        FolderDiffStatus.Removed => $"−{FormatSize(LeftSizeBytes)}",
        FolderDiffStatus.Modified => $"{FormatSize(LeftSizeBytes)} → {FormatSize(RightSizeBytes)}",
        _ => FormatSize(LeftSizeBytes)
    };

    private static string FormatSize(long b) => b < 1024
        ? string.Create(CultureInfo.InvariantCulture, $"{b} B")
        : string.Create(CultureInfo.InvariantCulture, $"{b / 1024.0:0.0} KB");
}

public sealed record SpreadsheetCellDiff(
    string SheetName,
    string Address,
    string LeftDisplay,
    string RightDisplay,
    string LeftFormula,
    string RightFormula,
    string Kind);

public sealed record BinaryHexDiffRow(
    long Offset,
    string OffsetHex,
    string LeftHex,
    string LeftAscii,
    string RightHex,
    string RightAscii,
    bool HasDiff,
    int DiffByteCount,
    IReadOnlyList<InlineDiffSpan>? LeftHexSpans = null,
    IReadOnlyList<InlineDiffSpan>? RightHexSpans = null,
    IReadOnlyList<InlineDiffSpan>? LeftAsciiSpans = null,
    IReadOnlyList<InlineDiffSpan>? RightAsciiSpans = null);

public sealed record BinaryHexDiffGrid(
    IReadOnlyList<BinaryHexDiffRow> Rows,
    int ChangedBytes,
    long TotalBytes,
    bool IsTruncated = false,
    long ActualFileBytes = 0,
    long WindowOffset = 0);

public sealed record ImageDiffReport(
    int Width,
    int Height,
    int ChangedPixels,
    double ChangedPercent,
    byte[] LeftPngBytes,
    byte[] RightPngBytes,
    byte[] HeatmapPngBytes,
    int Tolerance = 6);

public sealed record ThreeWayMergeResult(
    string MergedText,
    int ConflictCount,
    int AutoMergedCount);
