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
public sealed record AnnotationMovedEventArgs(string PageId, string AnnotationId, double DeltaX, double DeltaY);
public sealed record TextPlacementEventArgs(string PageId, double NormX, double NormY);
public sealed record CropBoxDrawnEventArgs(string PageId, NormalizedRect CropBox);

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

    public static readonly StyledProperty<string> ActiveColorHexProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, string>(nameof(ActiveColorHex), "#EF4444");

    public static readonly StyledProperty<string> ActiveStampLabelProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, string>(nameof(ActiveStampLabel), "APPROVED");

    public static readonly StyledProperty<string?> PageNumberFooterProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, string?>(nameof(PageNumberFooter));

    public static readonly StyledProperty<NormalizedRect?> CropBoxProperty =
        AvaloniaProperty.Register<PdfAnnotationOverlay, NormalizedRect?>(nameof(CropBox));

    private static readonly IBrush CropDimBrush = new SolidColorBrush(Color.FromArgb(128, 15, 23, 42));
    private static readonly IPen CropFramePen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 1.8, new DashStyle([5, 3], 0));
    private static readonly IPen WhiteoutBorderPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 148, 163, 184)), 1.0, new DashStyle([3, 3], 0));

    private static readonly IBrush SearchBrush = new SolidColorBrush(Color.FromArgb(115, 250, 204, 21));
    private static readonly IBrush ActiveSearchBrush = new SolidColorBrush(Color.FromArgb(170, 249, 115, 22));
    private static readonly IBrush RedactFillBrush = new SolidColorBrush(Color.FromArgb(185, 15, 15, 18));
    private static readonly IPen RedactBorderPen = new Pen(new SolidColorBrush(Color.FromRgb(239, 68, 68)), 1.5);
    private static readonly IPen RedactStripePen = new Pen(new SolidColorBrush(Color.FromArgb(120, 239, 68, 68)), 1.2);
    private static readonly IPen SelectionPen = new Pen(
        new SolidColorBrush(Color.FromRgb(79, 140, 255)),
        1.5,
        dashStyle: new DashStyle([4, 3], 0));

    private readonly Dictionary<string, (int Length, Avalonia.Media.Imaging.Bitmap Bitmap)> _stampBitmapCache = [];
    private bool _isDragging;
    private bool _isMovingSelection;
    private string? _movingAnnotationId;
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
            PageNumberFooterProperty,
            CropBoxProperty,
            OverlayVersionProperty);
    }

    public PdfAnnotationOverlay()
    {
        ClipToBounds = true;
        DetachedFromVisualTree += (_, _) => ClearStampCache();
    }

    private void ClearStampCache()
    {
        foreach (var entry in _stampBitmapCache.Values) entry.Bitmap.Dispose();
        _stampBitmapCache.Clear();
    }

    public event EventHandler<AnnotationCreatedEventArgs>? AnnotationCreated;
    public event EventHandler<AnnotationSelectedEventArgs>? AnnotationSelected;
    public event EventHandler<AnnotationMovedEventArgs>? AnnotationMoved;
    public event EventHandler<TextPlacementEventArgs>? TextPlacementRequested;
    public event EventHandler<CropBoxDrawnEventArgs>? CropBoxDrawn;

    public string PageId { get => GetValue(PageIdProperty); set => SetValue(PageIdProperty, value); }
    public PdfEditTool ActiveTool { get => GetValue(ActiveToolProperty); set => SetValue(ActiveToolProperty, value); }
    public IReadOnlyList<PdfAnnotation>? Annotations { get => GetValue(AnnotationsProperty); set => SetValue(AnnotationsProperty, value); }
    public string? SelectedAnnotationId { get => GetValue(SelectedAnnotationIdProperty); set => SetValue(SelectedAnnotationIdProperty, value); }
    public IReadOnlyList<PdfSearchMatch>? SearchMatches { get => GetValue(SearchMatchesProperty); set => SetValue(SearchMatchesProperty, value); }
    public int ActiveMatchGlobalIndex { get => GetValue(ActiveMatchGlobalIndexProperty); set => SetValue(ActiveMatchGlobalIndexProperty, value); }
    public PdfWatermarkOptions? Watermark { get => GetValue(WatermarkProperty); set => SetValue(WatermarkProperty, value); }
    public string? PageNumberFooter { get => GetValue(PageNumberFooterProperty); set => SetValue(PageNumberFooterProperty, value); }
    public NormalizedRect? CropBox { get => GetValue(CropBoxProperty); set => SetValue(CropBoxProperty, value); }
    public string ActiveColorHex { get => GetValue(ActiveColorHexProperty); set => SetValue(ActiveColorHexProperty, value); }
    public string ActiveStampLabel { get => GetValue(ActiveStampLabelProperty); set => SetValue(ActiveStampLabelProperty, value); }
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
            if (hit is not null)
            {
                _isMovingSelection = true;
                _movingAnnotationId = hit.Id;
                _dragStart = norm;
                _dragCurrent = norm;
                e.Pointer.Capture(this);
                e.Handled = true;
            }
            return;
        }

        if (ActiveTool == PdfEditTool.Text)
        {
            TextPlacementRequested?.Invoke(this, new TextPlacementEventArgs(PageId, norm.X, norm.Y));
            e.Handled = true;
            return;
        }

        if (ActiveTool == PdfEditTool.Stamp)
        {
            var label = string.IsNullOrWhiteSpace(ActiveStampLabel) ? "APPROVED" : ActiveStampLabel.Trim().ToUpperInvariant();
            var color = label == "APPROVED" ? "#16A34A" : label == "REVIEWED" ? "#2563EB" : label == "DRAFT" ? "#D97706" : ActiveColorHex;
            var stamp = new StampAnnotation(Guid.NewGuid().ToString("N"), norm.X, norm.Y, label, color);
            AnnotationCreated?.Invoke(this, new AnnotationCreatedEventArgs(PageId, stamp));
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
        if (_isMovingSelection)
        {
            _dragCurrent = ToNormalized(e.GetPosition(this));
            InvalidateVisual();
            return;
        }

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
        if (_isMovingSelection)
        {
            _isMovingSelection = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            var dx = _dragCurrent.X - _dragStart.X;
            var dy = _dragCurrent.Y - _dragStart.Y;
            var movedId = _movingAnnotationId;
            _movingAnnotationId = null;
            InvalidateVisual();
            if (movedId is not null && (Math.Abs(dx) > 0.002 || Math.Abs(dy) > 0.002))
                AnnotationMoved?.Invoke(this, new AnnotationMovedEventArgs(PageId, movedId, dx, dy));
            return;
        }

        if (!_isDragging)
            return;

        _isDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;

        var rect = NormalizedRect.FromPoints(_dragStart, _dragCurrent);
        if (ActiveTool == PdfEditTool.Crop)
        {
            _inkPoints = null;
            InvalidateVisual();
            if (rect.Width > 0.08 && rect.Height > 0.08)
                CropBoxDrawn?.Invoke(this, new CropBoxDrawnEventArgs(PageId, rect));
            return;
        }

        var color = string.IsNullOrWhiteSpace(ActiveColorHex) ? "#EF4444" : ActiveColorHex;
        PdfAnnotation? created = ActiveTool switch
        {
            PdfEditTool.Highlight when rect.Width > 0.008 && rect.Height > 0.004
                => new HighlightAnnotation(Guid.NewGuid().ToString("N"), rect, "#FACC15"),
            PdfEditTool.Rectangle when rect.Width > 0.008 && rect.Height > 0.008
                => new RectAnnotation(Guid.NewGuid().ToString("N"), rect, color),
            PdfEditTool.Ellipse when rect.Width > 0.008 && rect.Height > 0.008
                => new EllipseAnnotation(Guid.NewGuid().ToString("N"), rect, color),
            PdfEditTool.Arrow when double.Hypot(_dragCurrent.X - _dragStart.X, _dragCurrent.Y - _dragStart.Y) > 0.015
                => new ArrowAnnotation(Guid.NewGuid().ToString("N"), _dragStart, _dragCurrent, color),
            PdfEditTool.Whiteout when rect.Width > 0.008 && rect.Height > 0.004
                => new WhiteoutAnnotation(Guid.NewGuid().ToString("N"), rect),
            PdfEditTool.Redact when rect.Width > 0.008 && rect.Height > 0.004
                => new RedactionAnnotation(Guid.NewGuid().ToString("N"), rect),
            PdfEditTool.Ink when _inkPoints is { Count: >= 2 }
                => new InkAnnotation(Guid.NewGuid().ToString("N"), _inkPoints.ToArray(), color),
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
                var isBeingMoved = _isMovingSelection && ann.Id == SelectedAnnotationId;
                if (isBeingMoved)
                {
                    var dx = (_dragCurrent.X - _dragStart.X) * w;
                    var dy = (_dragCurrent.Y - _dragStart.Y) * h;
                    using (context.PushTransform(Matrix.CreateTranslation(dx, dy)))
                    {
                        DrawAnnotation(context, ann, w, h, fontScale);
                        if (GetBounds(ann) is { } sel)
                        {
                            var pad = 4;
                            context.DrawRectangle(null, SelectionPen, new Rect(sel.X * w - pad, sel.Y * h - pad, sel.Width * w + pad * 2, sel.Height * h + pad * 2), 3, 3);
                        }
                    }
                }
                else
                {
                    DrawAnnotation(context, ann, w, h, fontScale);
                    if (ann.Id == SelectedAnnotationId && GetBounds(ann) is { } sel)
                    {
                        var pad = 4;
                        context.DrawRectangle(null, SelectionPen, new Rect(sel.X * w - pad, sel.Y * h - pad, sel.Width * w + pad * 2, sel.Height * h + pad * 2), 3, 3);
                    }
                }
            }
        }

        // 4. Live in-progress drag preview
        if (_isDragging)
        {
            var rect = NormalizedRect.FromPoints(_dragStart, _dragCurrent);
            var color = string.IsNullOrWhiteSpace(ActiveColorHex) ? "#EF4444" : ActiveColorHex;
            switch (ActiveTool)
            {
                case PdfEditTool.Highlight:
                    DrawAnnotation(context, new HighlightAnnotation("_", rect), w, h, fontScale);
                    break;
                case PdfEditTool.Rectangle:
                    DrawAnnotation(context, new RectAnnotation("_", rect, color), w, h, fontScale);
                    break;
                case PdfEditTool.Ellipse:
                    DrawAnnotation(context, new EllipseAnnotation("_", rect, color), w, h, fontScale);
                    break;
                case PdfEditTool.Arrow:
                    DrawAnnotation(context, new ArrowAnnotation("_", _dragStart, _dragCurrent, color), w, h, fontScale);
                    break;
                case PdfEditTool.Whiteout:
                    DrawAnnotation(context, new WhiteoutAnnotation("_", rect), w, h, fontScale);
                    break;
                case PdfEditTool.Crop:
                    DrawCropMask(context, rect, w, h);
                    break;
                case PdfEditTool.Redact:
                    DrawAnnotation(context, new RedactionAnnotation("_", rect), w, h, fontScale);
                    break;
                case PdfEditTool.Ink when _inkPoints is { Count: >= 2 }:
                    DrawAnnotation(context, new InkAnnotation("_", _inkPoints, color), w, h, fontScale);
                    break;
            }
        }

        // 4b. Committed CropBox visual frame preview
        if (!(_isDragging && ActiveTool == PdfEditTool.Crop) && CropBox is { } committedCrop)
        {
            DrawCropMask(context, committedCrop, w, h);
        }

        // 5. Optional live page number footer preview
        if (!string.IsNullOrWhiteSpace(PageNumberFooter))
        {
            var ft = new FormattedText(
                PageNumberFooter,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                Math.Max(9, 9.5 * fontScale),
                new SolidColorBrush(Color.FromArgb(190, 75, 85, 99)));
            context.DrawText(ft, new Point((w - ft.Width) / 2.0, h - Math.Max(18, 26 * fontScale)));
        }
    }

    private void DrawAnnotation(DrawingContext context, PdfAnnotation annotation, double w, double h, double fontScale)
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

            case EllipseAnnotation el:
                var er = new Rect(el.Rect.X * w, el.Rect.Y * h, el.Rect.Width * w, el.Rect.Height * h);
                context.DrawEllipse(
                    null,
                    new Pen(new SolidColorBrush(ParseColor(el.StrokeHex, 1.0)), Math.Max(1.0, el.StrokeWidth * fontScale)),
                    er.Center, er.Width / 2.0, er.Height / 2.0);
                break;

            case ArrowAnnotation arr:
            {
                var brush = new SolidColorBrush(ParseColor(arr.StrokeHex, 1.0));
                var arrowPen = new Pen(brush, Math.Max(1.2, arr.StrokeWidth * fontScale), lineCap: PenLineCap.Round);
                var p1 = new Point(arr.Start.X * w, arr.Start.Y * h);
                var p2 = new Point(arr.End.X * w, arr.End.Y * h);
                context.DrawLine(arrowPen, p1, p2);
                var angle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
                var headLen = Math.Max(8, 11 * fontScale);
                const double spread = Math.PI / 6.0;
                var head = new StreamGeometry();
                using (var gc = head.Open())
                {
                    gc.BeginFigure(p2, true);
                    gc.LineTo(new Point(p2.X - headLen * Math.Cos(angle - spread), p2.Y - headLen * Math.Sin(angle - spread)));
                    gc.LineTo(new Point(p2.X - headLen * Math.Cos(angle + spread), p2.Y - headLen * Math.Sin(angle + spread)));
                    gc.EndFigure(true);
                }
                context.DrawGeometry(brush, null, head);
                break;
            }

            case StampAnnotation st when !string.IsNullOrWhiteSpace(st.Label):
            {
                var color = ParseColor(st.ColorHex, 0.9);
                var stampFt = new FormattedText(
                    st.Label.ToUpperInvariant(),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold),
                    Math.Max(11, 14 * fontScale),
                    new SolidColorBrush(color));
                var bw = stampFt.Width + 18 * fontScale;
                var bh = stampFt.Height + 8 * fontScale;
                var cx = st.X * w + bw / 2.0;
                var cy = st.Y * h + bh / 2.0;
                var matrix = Matrix.CreateRotation(-10 * Math.PI / 180.0) * Matrix.CreateTranslation(cx, cy);
                using (context.PushTransform(matrix))
                {
                    context.DrawRectangle(
                        new SolidColorBrush(ParseColor(st.ColorHex, 0.1)),
                        new Pen(new SolidColorBrush(color), Math.Max(1.5, 2.0 * fontScale)),
                        new Rect(-bw / 2.0, -bh / 2.0, bw, bh), 4, 4);
                    context.DrawText(stampFt, new Point(-stampFt.Width / 2.0, -stampFt.Height / 2.0));
                }
                break;
            }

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

            case ImageStampAnnotation img when img.ImageBytes.Length > 0:
            {
                try
                {
                    if (!_stampBitmapCache.TryGetValue(img.Id, out var cached) || cached.Length != img.ImageBytes.Length)
                    {
                        using var ms = new MemoryStream(img.ImageBytes);
                        var created = new Avalonia.Media.Imaging.Bitmap(ms);
                        if (_stampBitmapCache.TryGetValue(img.Id, out var old)) old.Bitmap.Dispose();
                        cached = (img.ImageBytes.Length, created);
                        _stampBitmapCache[img.Id] = cached;
                    }
                    var ir = new Rect(img.Rect.X * w, img.Rect.Y * h, img.Rect.Width * w, img.Rect.Height * h);
                    context.DrawImage(cached.Bitmap, ir);
                }
                catch { /* ignore corrupt embedded bytes */ }
                break;
            }

            case WhiteoutAnnotation wo:
                context.DrawRectangle(
                    new SolidColorBrush(ParseColor(wo.FillHex, 1.0)),
                    WhiteoutBorderPen,
                    new Rect(wo.Rect.X * w, wo.Rect.Y * h, wo.Rect.Width * w, wo.Rect.Height * h));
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
        EllipseAnnotation el => el.Rect,
        ImageStampAnnotation img => img.Rect,
        WhiteoutAnnotation wo => wo.Rect,
        RedactionAnnotation d => d.Rect,
        ArrowAnnotation a => NormalizedRect.FromPoints(a.Start, a.End),
        StampAnnotation s => new NormalizedRect(s.X, s.Y, Math.Clamp(s.Label.Length * 0.015 + 0.04, 0.1, 0.4), 0.045),
        TextAnnotation t => new NormalizedRect(t.X, t.Y, Math.Clamp(t.Text.Length * 0.011, 0.04, 0.6), 0.028),
        InkAnnotation ink when ink.Points.Count > 0 => new NormalizedRect(
            ink.Points.Min(p => p.X),
            ink.Points.Min(p => p.Y),
            ink.Points.Max(p => p.X) - ink.Points.Min(p => p.X),
            ink.Points.Max(p => p.Y) - ink.Points.Min(p => p.Y)),
        _ => null
    };

    private static void DrawCropMask(DrawingContext context, NormalizedRect crop, double w, double h)
    {
        var cx = crop.X * w;
        var cy = crop.Y * h;
        var cw = crop.Width * w;
        var ch = crop.Height * h;
        context.DrawRectangle(CropDimBrush, null, new Rect(0, 0, w, cy));
        context.DrawRectangle(CropDimBrush, null, new Rect(0, cy + ch, w, Math.Max(0, h - cy - ch)));
        context.DrawRectangle(CropDimBrush, null, new Rect(0, cy, cx, ch));
        context.DrawRectangle(CropDimBrush, null, new Rect(cx + cw, cy, Math.Max(0, w - cx - cw), ch));
        context.DrawRectangle(null, CropFramePen, new Rect(cx, cy, cw, ch));
    }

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
