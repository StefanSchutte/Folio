namespace Folio.Pdf.Core.Models;

public sealed record PdfDocumentMetadata(
    string? Title,
    string? Author,
    string? Subject,
    string? Creator,
    string? Producer,
    int PageCount,
    long FileSizeBytes);

/// <summary>
/// Represents a normalized point in top-left page display space ([0..1] x [0..1]),
/// independent of DPI and zoom level.
/// </summary>
public readonly record struct NormalizedPoint(double X, double Y);

/// <summary>
/// Represents a normalized rectangle in top-left page display space ([0..1] x [0..1]).
/// </summary>
public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public static NormalizedRect FromPoints(NormalizedPoint a, NormalizedPoint b)
    {
        var x = Math.Clamp(Math.Min(a.X, b.X), 0, 1);
        var y = Math.Clamp(Math.Min(a.Y, b.Y), 0, 1);
        var r = Math.Clamp(Math.Max(a.X, b.X), 0, 1);
        var bt = Math.Clamp(Math.Max(a.Y, b.Y), 0, 1);
        return new NormalizedRect(x, y, r - x, bt - y);
    }

    public bool Contains(double px, double py, double padding = 0)
        => px >= X - padding && px <= Right + padding && py >= Y - padding && py <= Bottom + padding;
}

public sealed record PdfWatermarkOptions(
    string Text,
    double Opacity = 0.22,
    double FontSize = 54,
    double AngleDegrees = -35,
    string ColorHex = "#64748B");

public sealed record PdfBatesOptions(
    string Prefix,
    int StartNumber = 1,
    int Digits = 6);

public sealed record PdfHeaderFooterOptions(
    string LeftHeader = "",
    string CenterHeader = "",
    string RightHeader = "",
    string LeftFooter = "",
    string CenterFooter = "",
    string RightFooter = "",
    double FontSize = 9.0)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(LeftHeader) && string.IsNullOrWhiteSpace(CenterHeader) && string.IsNullOrWhiteSpace(RightHeader) &&
        string.IsNullOrWhiteSpace(LeftFooter) && string.IsNullOrWhiteSpace(CenterFooter) && string.IsNullOrWhiteSpace(RightFooter);
}

public sealed record PdfTextSelectionResult(
    string PageId,
    string Text,
    IReadOnlyList<NormalizedRect> Rects,
    NormalizedRect BoundingRect);

public sealed record PdfBatchPipelineOptions(
    bool Optimize = true,
    string? WatermarkText = null,
    string? BatesPrefix = null,
    string? UserPassword = null);

public abstract record PdfAnnotation(string Id);

public sealed record HighlightAnnotation(
    string Id,
    NormalizedRect Rect,
    string ColorHex = "#FACC15",
    double Opacity = 0.38) : PdfAnnotation(Id);

public sealed record RectAnnotation(
    string Id,
    NormalizedRect Rect,
    string StrokeHex = "#EF4444",
    double StrokeWidth = 2.0) : PdfAnnotation(Id);

public sealed record TextAnnotation(
    string Id,
    double X,
    double Y,
    string Text,
    double FontSize = 14,
    string ColorHex = "#111827") : PdfAnnotation(Id);

public sealed record InkAnnotation(
    string Id,
    IReadOnlyList<NormalizedPoint> Points,
    string StrokeHex = "#2563EB",
    double StrokeWidth = 2.2) : PdfAnnotation(Id);

public sealed record EllipseAnnotation(
    string Id,
    NormalizedRect Rect,
    string StrokeHex = "#2563EB",
    double StrokeWidth = 2.0) : PdfAnnotation(Id);

public sealed record ArrowAnnotation(
    string Id,
    NormalizedPoint Start,
    NormalizedPoint End,
    string StrokeHex = "#EF4444",
    double StrokeWidth = 2.0) : PdfAnnotation(Id);

public sealed record StampAnnotation(
    string Id,
    double X,
    double Y,
    string Label,
    string ColorHex = "#DC2626") : PdfAnnotation(Id);

public sealed record ImageStampAnnotation(
    string Id,
    NormalizedRect Rect,
    byte[] ImageBytes) : PdfAnnotation(Id);

public sealed record StickyNoteReply(
    string Id,
    string Author,
    DateTimeOffset CreatedUtc,
    string Text);

public sealed record StickyNoteAnnotation(
    string Id,
    double X,
    double Y,
    string Text,
    string Author = "Folio User",
    string ColorHex = "#FBBF24",
    bool IsResolved = false,
    List<StickyNoteReply>? Replies = null) : PdfAnnotation(Id);

public enum PdfFormFieldKind
{
    Text,
    CheckBox,
    RadioGroup,
    Dropdown,
    Signature
}

public enum PdfCompressionPreset
{
    Screen72,
    Ebook150,
    Print300
}

public sealed record WhiteoutAnnotation(
    string Id,
    NormalizedRect Rect,
    string FillHex = "#FFFFFF") : PdfAnnotation(Id);

public sealed record PdfBookmarkItem(string Title, int PageNumber, int Level)
{
    public double Indent => Level * 12.0;
}

public static class PdfPageRangeParser
{
    /// <summary>
    /// Parses a 1-based page range specification (e.g. "1-3, 5, 8-10") into sorted unique 0-based indices.
    /// </summary>
    public static List<int> Parse(string spec, int pageCount)
    {
        var result = new SortedSet<int>();
        if (string.IsNullOrWhiteSpace(spec) || pageCount <= 0)
            return [];

        foreach (var part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dash = part.IndexOf('-');
            if (dash > 0)
            {
                if (int.TryParse(part[..dash].Trim(), out var start) &&
                    int.TryParse(part[(dash + 1)..].Trim(), out var end))
                {
                    var lo = Math.Clamp(Math.Min(start, end), 1, pageCount);
                    var hi = Math.Clamp(Math.Max(start, end), 1, pageCount);
                    for (var p = lo; p <= hi; p++)
                        result.Add(p - 1);
                }
            }
            else if (int.TryParse(part, out var single) && single >= 1 && single <= pageCount)
            {
                result.Add(single - 1);
            }
        }

        return result.ToList();
    }
}

/// <summary>
/// Marks a region for permanent redaction. On save, the page is rasterized at high DPI
/// with pixels inside this rect permanently zeroed so underlying text cannot be extracted.
/// </summary>
public sealed record RedactionAnnotation(
    string Id,
    NormalizedRect Rect) : PdfAnnotation(Id);

public sealed record PdfPageInfo(
    int SourcePageIndex,
    double WidthPoints,
    double HeightPoints,
    int RotationDegrees = 0,
    string? SourceFilePath = null,
    string? PageId = null,
    NormalizedRect? CropBox = null,
    bool IsBlankPage = false)
{
    public string Id { get; init; } = PageId ?? Guid.NewGuid().ToString("N");

    public List<PdfAnnotation> Annotations { get; init; } = [];

    public double EffectiveWidthPoints => NormalizeRotation(RotationDegrees) is 90 or 270
        ? HeightPoints
        : WidthPoints;

    public double EffectiveHeightPoints => NormalizeRotation(RotationDegrees) is 90 or 270
        ? WidthPoints
        : HeightPoints;

    public bool HasRedactions => Annotations.Any(a => a is RedactionAnnotation);

    public static int NormalizeRotation(int degrees)
    {
        var normalized = degrees % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }
}

public enum RenderPriority
{
    VisibleViewport = 0,
    AdjacentPrefetch = 1,
    Thumbnail = 2
}

public readonly record struct RenderKey(
    string DocumentId,
    string SourceKey,
    int SourcePageIndex,
    int Dpi,
    int RotationDegrees);

/// <summary>
/// UI-agnostic rendered raster buffer in BGRA8888 premultiplied format.
/// </summary>
public sealed class RenderedPage
{
    public RenderedPage(int width, int height, int stride, byte[] bgraPixels)
    {
        Width = width;
        Height = height;
        Stride = stride;
        BgraPixels = bgraPixels;
    }

    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public byte[] BgraPixels { get; }
    public long ByteSize => BgraPixels.LongLength;
}

public sealed record PdfSearchMatch(
    string PageId,
    int LogicalPageIndex,
    int GlobalIndex,
    string Snippet,
    IReadOnlyList<NormalizedRect> Rects);

public sealed class PdfFormFieldInfo
{
    public required string Name { get; init; }
    public required string FieldType { get; init; }
    public PdfFormFieldKind Kind { get; init; } = PdfFormFieldKind.Text;
    public string Value { get; set; } = string.Empty;
    public bool IsChecked { get; set; }
    public bool IsCheckBox { get; init; }
    public List<string> Options { get; init; } = [];
    public bool IsModified { get; set; }
}

/// <summary>
/// Non-destructive in-memory representation of a PDF document.
/// Reordering, rotating, deleting, inserting, watermarking, annotating, and marking redactions
/// mutate this model via IUndoableCommand without touching the source file until Save.
/// </summary>
public sealed class PdfDocumentModel
{
    public PdfDocumentModel(
        string documentId,
        string filePath,
        PdfDocumentMetadata metadata,
        IEnumerable<PdfPageInfo> pages)
    {
        DocumentId = documentId;
        FilePath = filePath;
        Metadata = metadata;
        Pages = pages.ToList();
    }

    public string DocumentId { get; }
    public string FilePath { get; set; }
    public PdfDocumentMetadata Metadata { get; set; }
    public List<PdfPageInfo> Pages { get; }
    public List<PdfBookmarkItem> Bookmarks { get; } = [];
    public List<PdfFormFieldInfo> FormFields { get; } = [];
    public PdfWatermarkOptions? Watermark { get; set; }
    public PdfBatesOptions? Bates { get; set; }
    public PdfHeaderFooterOptions? HeaderFooter { get; set; }
    public bool AddPageNumbers { get; set; }
    public string? UserPassword { get; set; }
    public string? OwnerPassword { get; set; }
    public string? OpenPassword { get; set; }
    public bool IsLocked { get; set; }
    public bool HasPendingRedactions => Pages.Any(p => p.HasRedactions);
}
