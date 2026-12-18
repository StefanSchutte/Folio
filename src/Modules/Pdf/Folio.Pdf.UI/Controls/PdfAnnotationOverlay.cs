using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Folio.Pdf.Core.Models;
using Folio.Pdf.UI.Models;

namespace Folio.Pdf.UI.Controls;

public sealed record AnnotationCreatedEventArgs(string PageId, PdfAnnotation Annotation);
public sealed record AnnotationSelectedEventArgs(string PageId, PdfAnnotation? Annotation);
public sealed record TextPlacementEventArgs(string PageId, double NormX, double NormY);

/// <summary>
/// Interactive vector overlay rendered directly above each PDF page bitmap.
/// Displays search highlights, live watermark preview, annotations, pending redactions,
/// and supports pointer creation/selection for all <see cref="PdfEditTool"/> modes.
/// </summary>
public sealed class PdfAnnotationOverlay : Control, ICustomHitTest
{
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);
    public static readonly StyledProperty<string> PageIdProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, string>(nameof(PageId), string.Empty);

    public static readonly StyledProperty<PdfEditTool> ActiveToolProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, PdfEditTool>(nameof(ActiveTool), PdfEditTool.Select);

    public static readonly StyledProperty<IReadOnlyList<PdfAnnotation>?> AnnotationsProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, IReadOnlyList<PdfAnnotation>?>(nameof(Annotations));

    public static readonly StyledProperty<string?> SelectedAnnotationIdProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, string?>(nameof(SelectedAnnotationId));

    public static readonly StyledProperty<IReadOnlyList<PdfSearchMatch>?> SearchMatchesProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, IReadOnlyList<PdfSearchMatch>?>(nameof(SearchMatches));

    public static readonly StyledProperty<int> ActiveMatchGlobalIndexProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, int>(nameof(ActiveMatchGlobalIndex), -1);

    public static readonly StyledProperty<PdfWatermarkOptions?> WatermarkProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, PdfWatermarkOptions?>(nameof(Watermark));

    public static readonly StyledProperty<int> OverlayVersionProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, int>(nameof(OverlayVersion));

    private static readonly IBrush SearchBrush = new SolidColorBrush(Color.FromArgb(115, 250, 204, 21));
    private static readonly IBrush ActiveSearchBrush = new SolidColorBrush(Color.FromArgb(170, 249, 115, 22));
    private static readonly IBrush RedactFillBrush = new SolidColorBrush(Color.FromArgb(185, 15, 15, 18));
    private static readonly IPen RedactBorderPen = new Pen(new SolidColorBrush(Color.FromRgb(239, 68, 68)), 1.5);
    private static readonly IPen RedactStripePen = new Pen(new SolidColorBrush(Color.FromArgb(120, 239, 68, 68)), 1.2);
    private static readonly IPen SelectionPen = new Pen(
        new SolidColorBrush(Color.FromRgb(79, 140, 255)),
        1.5,
        dashStyle: new DashStyle([4, 3], 0));

    private bool _isDragging;
    private NormalizedPoint _dragStart;
    private NormalizedPoint _dragCurrent;
    private List<NormalizedPoint>? _inkPoints;

    static PdfAnnotationOverlay()
    {
        AffectsRender<PdfAnnotationOverlay>(
            AnnotationsProperty,
            SelectedAnnotationIdProperty,
            SearchMatchesProperty,
            ActiveMatchGlobalIndexProperty,
            WatermarkProperty,
            OverlayVersionProperty);
    }

    public PdfAnnotationOverlay()
    {
        ClipToBounds = true;
    }

    public event EventHandler<AnnotationCreatedEventArgs>? AnnotationCreated;
    public event EventHandler<AnnotationSelectedEventArgs>? AnnotationSelected;
    public event EventHandler<TextPlacementEventArgs>? TextPlacementRequested;

    public string PageId { get => GetValue(PageIdProperty); set => SetValue(PageIdProperty, value); }
    public PdfEditTool ActiveTool { get => GetValue(ActiveToolProperty); set => SetValue(ActiveToolProperty, value); }
    public IReadOnlyList<PdfAnnotation>? Annotations { get => GetValue(AnnotationsProperty); set => SetValue(AnnotationsProperty, value); }
    public string? SelectedAnnotationId { get => GetValue(SelectedAnnotationIdProperty); set => SetValue(SelectedAnnotationIdProperty, value); }
    public IReadOnlyList<PdfSearchMatch>? SearchMatches { get => GetValue(SearchMatchesProperty); set => SetValue(SearchMatchesProperty, value); }
    public int ActiveMatchGlobalIndex { get => GetValue(ActiveMatchGlobalIndexProperty); set => SetValue(ActiveMatchGlobalIndexProperty, value); }
    public PdfWatermarkOptions? Watermark { get => GetValue(WatermarkProperty); set => SetValue(WatermarkProperty, value); }
    public int OverlayVersion { get => GetValue(OverlayVersionProperty); set => SetValue(OverlayVersionProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ActiveToolProperty)
        {
            Cursor = ActiveTool switch
            {
                PdfEditTool.Text => new Cursor(StandardCursorType.Ibeam),
                PdfEditTool.Select => new Cursor(StandardCursorType.Arrow),
                _ => new Cursor(StandardCursorType.Cross)
            };
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Bounds.Width <= 1 || Bounds.Height <= 1)
            return;

        var norm = ToNormalized(e.GetPosition(this));

        if (ActiveTool == PdfEditTool.Select)
        {
            var hit = HitTest(norm.X, norm.Y);
            AnnotationSelected?.Invoke(this, new AnnotationSelectedEventArgs(PageId, hit));
            return;
        }

        if (ActiveTool == PdfEditTool.Text)
        {
            TextPlacementRequested?.Invoke(this, new TextPlacementEventArgs(PageId, norm.X, norm.Y));
            e.Handled = true;
            return;
        }

        _isDragging = true;
        _dragStart = norm;
        _dragCurrent = norm;
        if (ActiveTool == PdfEditTool.Ink)
            _inkPoints = [norm];

        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging)
            return;

        var norm = ToNormalized(e.GetPosition(this));
        _dragCurrent = norm;
        if (ActiveTool == PdfEditTool.Ink && _inkPoints is not null)
        {
            var last = _inkPoints[^1];
            var dx = norm.X - last.X;
            var dy = norm.Y - last.Y;
            if (dx * dx + dy * dy >= 0.000004) // light decimation
                _inkPoints.Add(norm);
        }

        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isDragging)
            return;

        _isDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        var rect = NormalizedRect.FromPoints(_dragStart, _dragCurrent);
        PdfAnnotation? created = ActiveTool switch
        {
            PdfEditTool.Highlight when rect.Width > 0.008 && rect.Height > 0.004
                => new HighlightAnnotation(Guid.NewGuid().ToString("N"), rect),
            PdfEditTool.Rectangle when rect.Width > 0.008 && rect.Height > 0.008
                => new RectAnnotation(Guid.NewGuid().ToString("N"), rect),
            PdfEditTool.Redact when rect.Width > 0.008 && rect.Height > 0.004
                => new RedactionAnnotation(Guid.NewGuid().ToString("N"), rect),
            PdfEditTool.Ink when _inkPoints is { Count: >= 2 }
                => new InkAnnotation(Guid.NewGuid().ToString("N"), _inkPoints.ToArray()),
            _ => null
        };

        _inkPoints = null;
        InvalidateVisual();

        if (created is not null)
            AnnotationCreated?.Invoke(this, new AnnotationCreatedEventArgs(PageId, created));
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1)
            return;

        // 1. Live watermark preview
        if (Watermark is { } wm && !string.IsNullOrWhiteSpace(wm.Text))
        {
            var color = ParseColor(wm.ColorHex, wm.Opacity);
            var scale = w / 595.0; // relative to A4 points
            var ft = new FormattedText(
                wm.Text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold),
                Math.Max(10, wm.FontSize * scale),
                new SolidColorBrush(color));

            var radians = wm.AngleDegrees * Math.PI / 180.0;
            var matrix = Matrix.CreateTranslation(-ft.Width / 2.0, -ft.Height / 2.0)
                         * Matrix.CreateRotation(radians)
                         * Matrix.CreateTranslation(w / 2.0, h / 2.0);
            using (context.PushTransform(matrix))
            {
                context.DrawText(ft, new Point(0, 0));
            }
        }

        // 2. Search match highlights
        if (SearchMatches is { Count: > 0 } matches)
        {
            foreach (var match in matches)
            {
                var brush = match.GlobalIndex == ActiveMatchGlobalIndex ? ActiveSearchBrush : SearchBrush;
                foreach (var r in match.Rects)
                {
                    context.DrawRectangle(brush, null, new Rect(r.X * w - 1, r.Y * h - 1, r.Width * w + 2, r.Height * h + 2), 2, 2);
                }
            }
        }

        // 3. Committed annotations
        var fontScale = w / 595.0;
        if (Annotations is { Count: > 0 } annotations)
        {
            foreach (var ann in annotations)
            {
                DrawAnnotation(context, ann, w, h, fontScale);
                if (ann.Id == SelectedAnnotationId && GetBounds(ann) is { } sel)
                {
                    var pad = 4;
                    context.DrawRectangle(null, SelectionPen, new Rect(sel.X * w - pad, sel.Y * h - pad, sel.Width * w + pad * 2, sel.Height * h + pad * 2), 3, 3);
                }
            }
        }

        // 4. Live in-progress drag preview
        if (_isDragging)
        {
            var rect = NormalizedRect.FromPoints(_dragStart, _dragCurrent);
            switch (ActiveTool)
            {
                case PdfEditTool.Highlight:
                    DrawAnnotation(context, new HighlightAnnotation("_", rect), w, h, fontScale);
                    break;
                case PdfEditTool.Rectangle:
                    DrawAnnotation(context, new RectAnnotation("_", rect), w, h, fontScale);
                    break;
                case PdfEditTool.Redact:
                    DrawAnnotation(context, new RedactionAnnotation("_", rect), w, h, fontScale);
                    break;
                case PdfEditTool.Ink when _inkPoints is { Count: >= 2 }:
                    DrawAnnotation(context, new InkAnnotation("_", _inkPoints), w, h, fontScale);
                    break;
            }
        }
    }

    private static void DrawAnnotation(DrawingContext context, PdfAnnotation annotation, double w, double h, double fontScale)
    {
        switch (annotation)
        {
            case HighlightAnnotation hl:
                context.DrawRectangle(
                    new SolidColorBrush(ParseColor(hl.ColorHex, hl.Opacity)),
                    null,
                    new Rect(hl.Rect.X * w, hl.Rect.Y * h, hl.Rect.Width * w, hl.Rect.Height * h),
                    2, 2);
                break;

            case RectAnnotation rc:
                context.DrawRectangle(
                    null,
                    new Pen(new SolidColorBrush(ParseColor(rc.StrokeHex, 1.0)), Math.Max(1.0, rc.StrokeWidth * fontScale)),
                    new Rect(rc.Rect.X * w, rc.Rect.Y * h, rc.Rect.Width * w, rc.Rect.Height * h),
                    2, 2);
                break;

            case TextAnnotation txt when !string.IsNullOrWhiteSpace(txt.Text):
                var ft = new FormattedText(
                    txt.Text,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    Typeface.Default,
                    Math.Max(9, txt.FontSize * fontScale),
                    new SolidColorBrush(ParseColor(txt.ColorHex, 1.0)));
                var origin = new Point(txt.X * w, txt.Y * h);
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), null, new Rect(origin.X - 3, origin.Y - 1, ft.Width + 6, ft.Height + 2), 3, 3);
                context.DrawText(ft, origin);
                break;

            case InkAnnotation ink when ink.Points.Count >= 2:
                var pen = new Pen(
                    new SolidColorBrush(ParseColor(ink.StrokeHex, 1.0)),
                    Math.Max(1.2, ink.StrokeWidth * fontScale),
                    lineCap: PenLineCap.Round,
                    lineJoin: PenLineJoin.Round);
                var geo = new StreamGeometry();
                using (var gc = geo.Open())
                {
                    gc.BeginFigure(new Point(ink.Points[0].X * w, ink.Points[0].Y * h), false);
                    for (var i = 1; i < ink.Points.Count; i++)
                        gc.LineTo(new Point(ink.Points[i].X * w, ink.Points[i].Y * h));
                }
                context.DrawGeometry(null, pen, geo);
                break;

            case RedactionAnnotation red:
                var box = new Rect(red.Rect.X * w, red.Rect.Y * h, red.Rect.Width * w, red.Rect.Height * h);
                context.DrawRectangle(RedactFillBrush, RedactBorderPen, box);
                using (context.PushClip(box))
                {
                    const double step = 10;
                    for (var d = -box.Height; d < box.Width + box.Height; d += step)
                        context.DrawLine(RedactStripePen, new Point(box.X + d, box.Y), new Point(box.X + d - box.Height, box.Bottom));
                }
                break;
        }
    }

    private PdfAnnotation? HitTest(double nx, double ny)
    {
        if (Annotations is null) return null;
        for (var i = Annotations.Count - 1; i >= 0; i--)
        {
            var ann = Annotations[i];
            if (GetBounds(ann) is { } b && b.Contains(nx, ny, padding: 0.012))
                return ann;
        }
        return null;
    }

    private static NormalizedRect? GetBounds(PdfAnnotation ann) => ann switch
    {
        HighlightAnnotation h => h.Rect,
        RectAnnotation r => r.Rect,
        RedactionAnnotation d => d.Rect,
        TextAnnotation t => new NormalizedRect(t.X, t.Y, Math.Clamp(t.Text.Length * 0.011, 0.04, 0.6), 0.028),
        InkAnnotation ink when ink.Points.Count > 0 => new NormalizedRect(
            ink.Points.Min(p => p.X),
            ink.Points.Min(p => p.Y),
            ink.Points.Max(p => p.X) - ink.Points.Min(p => p.X),
            ink.Points.Max(p => p.Y) - ink.Points.Min(p => p.Y)),
        _ => null
    };

    private NormalizedPoint ToNormalized(Point p) => new(
        Math.Clamp(p.X / Bounds.Width, 0, 1),
        Math.Clamp(p.Y / Bounds.Height, 0, 1));

    private static Color ParseColor(string hex, double opacity)
    {
        var clean = hex.Trim().TrimStart('#');
        byte r = 0, g = 0, b = 0;
        if (clean.Length == 6)
        {
            r = byte.Parse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            g = byte.Parse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            b = byte.Parse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        return Color.FromArgb((byte)Math.Clamp(Math.Round(opacity * 255), 0, 255), r, g, b);
    }
}
