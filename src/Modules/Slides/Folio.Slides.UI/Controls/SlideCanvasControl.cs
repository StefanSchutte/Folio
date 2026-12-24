using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using Folio.Slides.Core.Models;

namespace Folio.Slides.UI.Controls;

public sealed class SlideCanvasControl : Control, ICustomHitTest
{
    public static readonly StyledProperty<SlidePage?> SlideProperty =
        AvaloniaProperty.Register<SlideCanvasControl, SlidePage?>(nameof(Slide));

    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<SlideCanvasControl, int>(nameof(RenderVersion));

    public static readonly StyledProperty<string?> SelectedElementIdProperty =
        AvaloniaProperty.Register<SlideCanvasControl, string?>(nameof(SelectedElementId));

    public static readonly StyledProperty<IReadOnlyCollection<string>?> MultiSelectedIdsProperty =
        AvaloniaProperty.Register<SlideCanvasControl, IReadOnlyCollection<string>?>(nameof(MultiSelectedIds));

    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<SlideCanvasControl, bool>(nameof(IsInteractive), true);

    public static readonly StyledProperty<string?> SlideNumberLabelProperty =
        AvaloniaProperty.Register<SlideCanvasControl, string?>(nameof(SlideNumberLabel));

    public static readonly StyledProperty<string?> FooterTextProperty =
        AvaloniaProperty.Register<SlideCanvasControl, string?>(nameof(FooterText));

    public static readonly StyledProperty<int?> MaxRevealStepProperty =
        AvaloniaProperty.Register<SlideCanvasControl, int?>(nameof(MaxRevealStep));

    private static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.Parse("#2DD4BF")), 1.6, new DashStyle([4, 2], 0));
    private static readonly IPen MultiSelectionPen = new Pen(new SolidColorBrush(Color.Parse("#60A5FA")), 1.4, new DashStyle([3, 3], 0));
    private static readonly IPen SnapGuidePen = new Pen(new SolidColorBrush(Color.Parse("#EC4899")), 1.1, new DashStyle([4, 3], 0));
    private static readonly IBrush HandleBrush = Brushes.White;
    private static readonly IPen HandlePen = new Pen(new SolidColorBrush(Color.Parse("#2DD4BF")), 1.5);
    private static readonly IBrush RotateHandleBrush = new SolidColorBrush(Color.Parse("#2DD4BF"));

    private enum DragHandle { None, Move, NW, N, NE, E, SE, S, SW, W, Rotate }

    private readonly Dictionary<string, (int Length, Bitmap Bitmap)> _bitmapCache = [];
    private SlideElement? _dragElement;
    private DragHandle _dragHandle = DragHandle.None;
    private Point _dragStartPtr;
    private (double X, double Y, double W, double H, double Rot) _dragStartRect;
    private List<(SlideElement Element, double X, double Y)>? _multiDragStarts;
    private double? _snapLineX;
    private double? _snapLineY;
    private DateTime _lastClickUtc;
    private string? _lastClickId;

    static SlideCanvasControl()
    {
        AffectsRender<SlideCanvasControl>(
            SlideProperty,
            RenderVersionProperty,
            SelectedElementIdProperty,
            MultiSelectedIdsProperty,
            SlideNumberLabelProperty,
            FooterTextProperty,
            MaxRevealStepProperty);
    }

    public SlideCanvasControl()
    {
        ClipToBounds = true;
        DetachedFromVisualTree += (_, _) =>
        {
            foreach (var entry in _bitmapCache.Values) entry.Bitmap.Dispose();
            _bitmapCache.Clear();
        };
    }

    public SlidePage? Slide { get => GetValue(SlideProperty); set => SetValue(SlideProperty, value); }
    public int RenderVersion { get => GetValue(RenderVersionProperty); set => SetValue(RenderVersionProperty, value); }
    public string? SelectedElementId { get => GetValue(SelectedElementIdProperty); set => SetValue(SelectedElementIdProperty, value); }
    public IReadOnlyCollection<string>? MultiSelectedIds { get => GetValue(MultiSelectedIdsProperty); set => SetValue(MultiSelectedIdsProperty, value); }
    public bool IsInteractive { get => GetValue(IsInteractiveProperty); set => SetValue(IsInteractiveProperty, value); }
    public string? SlideNumberLabel { get => GetValue(SlideNumberLabelProperty); set => SetValue(SlideNumberLabelProperty, value); }
    public string? FooterText { get => GetValue(FooterTextProperty); set => SetValue(FooterTextProperty, value); }
    public int? MaxRevealStep { get => GetValue(MaxRevealStepProperty); set => SetValue(MaxRevealStepProperty, value); }

    public event EventHandler<(SlideElement? Element, bool Additive)>? ElementSelected;
    public event EventHandler<(SlideElement Element, double X, double Y, double W, double H, double Rotation)>? ElementTransformCommitted;
    public event EventHandler<IReadOnlyList<(SlideElement Element, double X, double Y)>>? MultiElementsMoved;
    public event EventHandler<(SlideElement Element, Rect ScreenRect)>? ElementEditRequested;
    public event EventHandler<(SlideElement Element, int Row, int Col, Rect CellRect)>? TableCellEditRequested;

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public override void Render(DrawingContext context)
    {
        var ctx = context;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        var slide = Slide;
        var bg = ParseColor(slide?.BackgroundHex, Color.Parse("#0F172A"));
        ctx.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, w, h));
        if (slide is null) return;

        var scale = w / 960.0;
        var revealLimit = MaxRevealStep;

        foreach (var el in slide.Elements)
        {
            if (revealLimit is { } maxStep && el.AnimationOrder > maxStep)
                continue;

            var r = ToRect(el, w, h);
            var opacity = Math.Clamp(el.Opacity, 0.05, 1.0);
            var hasRot = Math.Abs(el.RotationDegrees) > 0.01;
            var center = r.Center;

            using var opacityScope = opacity < 0.999 ? ctx.PushOpacity(opacity) : default;
            using var rotScope = hasRot
                ? ctx.PushTransform(
                    Matrix.CreateTranslation(-center.X, -center.Y) *
                    Matrix.CreateRotation(el.RotationDegrees * Math.PI / 180.0) *
                    Matrix.CreateTranslation(center.X, center.Y))
                : default;

            DrawElement(ctx, el, r, scale);
        }

        // Slide footer & slide number
        if (!string.IsNullOrWhiteSpace(FooterText) || !string.IsNullOrWhiteSpace(SlideNumberLabel))
        {
            var fBrush = new SolidColorBrush(Color.FromArgb(165, 148, 163, 184));
            var fTf = new Typeface(new FontFamily("Segoe UI, Inter, Arial, sans-serif"));
            var fSize = Math.Max(4, 10.5 * scale);
            if (!string.IsNullOrWhiteSpace(FooterText))
            {
                var ft = new FormattedText(FooterText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, fTf, fSize, fBrush);
                ctx.DrawText(ft, new Point(22 * scale, h - 24 * scale));
            }
            if (!string.IsNullOrWhiteSpace(SlideNumberLabel))
            {
                var nt = new FormattedText(SlideNumberLabel, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, fTf, fSize, fBrush);
                ctx.DrawText(nt, new Point(w - nt.Width - 22 * scale, h - 24 * scale));
            }
        }

        // Interactive selection overlays (drawn unclipped on top)
        if (IsInteractive)
        {
            var multi = MultiSelectedIds;
            foreach (var el in slide.Elements)
            {
                var r = ToRect(el, w, h);
                var isPrimary = string.Equals(el.Id, SelectedElementId, StringComparison.Ordinal);
                var isMulti = multi is not null && multi.Contains(el.Id);
                if (isPrimary)
                {
                    DrawPrimarySelection(ctx, r, el.AnimationOrder);
                }
                else if (isMulti)
                {
                    ctx.DrawRectangle(null, MultiSelectionPen, r);
                }
            }

            if (_dragElement is not null && _dragHandle == DragHandle.Move)
            {
                if (_snapLineX is { } sx)
                    ctx.DrawLine(SnapGuidePen, new Point(sx * w, 0), new Point(sx * w, h));
                if (_snapLineY is { } sy)
                    ctx.DrawLine(SnapGuidePen, new Point(0, sy * h), new Point(w, sy * h));
            }
        }
    }

    private void DrawElement(DrawingContext ctx, SlideElement el, Rect r, double scale)
    {
        if (el.Kind == SlideElementKind.Image && el.ImageBytes is { Length: > 0 })
        {
            if (GetCachedBitmap(el.Id, el.ImageBytes) is { } bmp)
            {
                using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                    ctx.DrawImage(bmp, r);
            }
            return;
        }

        if (el.Kind == SlideElementKind.Chart && el.ChartData.Count > 0)
        {
            DrawChart(ctx, el, r, scale);
            return;
        }

        if (el.Kind == SlideElementKind.Table && el.TableRows.Count > 0)
        {
            var cols = Math.Max(1, el.TableRows.Max(row => row.Count));
            var cw = r.Width / cols;
            var ch = r.Height / el.TableRows.Count;
            var hdrBg = new SolidColorBrush(ParseColor(el.StrokeColorHex, Color.Parse("#334155")));
            var bodyBg = new SolidColorBrush(ParseColor(el.FillColorHex, Color.Parse("#1E293B")));
            var bPen = new Pen(new SolidColorBrush(ParseColor(el.StrokeColorHex, Color.Parse("#475569"))), Math.Max(0.7, 1.0 * scale));
            var fg = new SolidColorBrush(ParseColor(el.TextColorHex, Colors.White));
            var fam = new FontFamily($"{el.FontFamily}, Segoe UI, Inter, Arial, sans-serif");
            var hdrTf = new Typeface(fam, FontStyle.Normal, FontWeight.SemiBold);
            var cellTf = new Typeface(fam);
            for (var ri = 0; ri < el.TableRows.Count; ri++)
            {
                for (var ci = 0; ci < cols; ci++)
                {
                    var cr = new Rect(r.X + ci * cw, r.Y + ri * ch, cw, ch);
                    ctx.DrawRectangle(ri == 0 ? hdrBg : bodyBg, bPen, cr);
                    var cellText = ci < el.TableRows[ri].Count ? el.TableRows[ri][ci] : string.Empty;
                    if (string.IsNullOrEmpty(cellText)) continue;
                    var ft = new FormattedText(cellText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ri == 0 ? hdrTf : cellTf, Math.Max(3, el.FontSize * scale), fg)
                    {
                        MaxTextWidth = Math.Max(4, cw - 12 * scale)
                    };
                    using (ctx.PushClip(cr))
                        ctx.DrawText(ft, new Point(cr.X + 6 * scale, cr.Y + Math.Max(2, (ch - ft.Height) / 2)));
                }
            }
            return;
        }

        var fill = !string.IsNullOrWhiteSpace(el.FillColorHex) ? new SolidColorBrush(ParseColor(el.FillColorHex, Colors.Transparent)) : null;
        var pen = !string.IsNullOrWhiteSpace(el.StrokeColorHex) ? new Pen(new SolidColorBrush(ParseColor(el.StrokeColorHex, Colors.Transparent)), Math.Max(0.8, 1.6 * scale)) : null;

        switch (el.Kind)
        {
            case SlideElementKind.Line:
            {
                var lPen = pen ?? new Pen(new SolidColorBrush(ParseColor(el.FillColorHex, Color.Parse("#2DD4BF"))), Math.Max(1.2, 2.4 * scale), lineCap: PenLineCap.Round);
                ctx.DrawLine(lPen, new Point(r.X, r.Center.Y), new Point(r.Right, r.Center.Y));
                break;
            }
            case SlideElementKind.Arrow:
            {
                var arrowColor = ParseColor(el.StrokeColorHex ?? el.FillColorHex, Color.Parse("#2DD4BF"));
                var ab = new SolidColorBrush(arrowColor);
                var aPen = new Pen(ab, Math.Max(1.4, 2.6 * scale), lineCap: PenLineCap.Round);
                var headLen = Math.Min(r.Width * 0.35, Math.Max(8, 16 * scale));
                var cy = r.Center.Y;
                ctx.DrawLine(aPen, new Point(r.X, cy), new Point(r.Right - headLen * 0.7, cy));
                var head = new StreamGeometry();
                using (var gc = head.Open())
                {
                    gc.BeginFigure(new Point(r.Right, cy), true);
                    gc.LineTo(new Point(r.Right - headLen, cy - headLen * 0.55));
                    gc.LineTo(new Point(r.Right - headLen, cy + headLen * 0.55));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(ab, null, head);
                break;
            }
            case SlideElementKind.Triangle:
            {
                var tri = new StreamGeometry();
                using (var gc = tri.Open())
                {
                    gc.BeginFigure(new Point(r.Center.X, r.Y), true);
                    gc.LineTo(new Point(r.Right, r.Bottom));
                    gc.LineTo(new Point(r.X, r.Bottom));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fill, pen, tri);
                break;
            }
            case SlideElementKind.Callout:
            {
                var bodyH = r.Height * 0.80;
                var rad = Math.Min(el.CornerRadius * scale, Math.Min(r.Width, bodyH) / 2);
                ctx.DrawRectangle(fill, pen, new Rect(r.X, r.Y, r.Width, bodyH), rad, rad);
                var tail = new StreamGeometry();
                using (var gc = tail.Open())
                {
                    gc.BeginFigure(new Point(r.X + r.Width * 0.22, r.Y + bodyH - 1), true);
                    gc.LineTo(new Point(r.X + r.Width * 0.14, r.Bottom));
                    gc.LineTo(new Point(r.X + r.Width * 0.36, r.Y + bodyH - 1));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fill, pen, tail);
                break;
            }
            case SlideElementKind.Ellipse:
                ctx.DrawEllipse(fill, pen, r.Center, r.Width / 2, r.Height / 2);
                break;
            default:
                if (fill is not null || pen is not null)
                {
                    var rad = Math.Min(el.CornerRadius * scale, Math.Min(r.Width, r.Height) / 2);
                    ctx.DrawRectangle(fill, pen, r, rad, rad);
                }
                break;
        }

        if (!string.IsNullOrEmpty(el.Text))
        {
            var padX = 8 * scale;
            var padY = 5 * scale;
            var textRect = el.Kind == SlideElementKind.Callout ? new Rect(r.X, r.Y, r.Width, r.Height * 0.80) : r;
            var maxTextW = Math.Max(4, textRect.Width - padX * 2);
            var tf = new Typeface(
                new FontFamily($"{el.FontFamily}, Segoe UI, Inter, Arial, sans-serif"),
                el.Italic ? FontStyle.Italic : FontStyle.Normal,
                el.Bold ? FontWeight.Bold : FontWeight.Normal);
            var ft = new FormattedText(
                el.Text,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                tf,
                Math.Max(2.5, el.FontSize * scale),
                new SolidColorBrush(ParseColor(el.TextColorHex, Colors.White)))
            {
                MaxTextWidth = maxTextW,
                TextAlignment = el.Alignment switch
                {
                    SlideAlignment.Center => TextAlignment.Center,
                    SlideAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left
                },
                LineHeight = Math.Max(3, el.FontSize * scale * 1.24)
            };
            if (el.Underline)
                ft.SetTextDecorations(TextDecorations.Underline);

            var ty = el.Kind == SlideElementKind.Text
                ? textRect.Y + padY
                : textRect.Y + Math.Max(padY, (textRect.Height - ft.Height) / 2);

            using (ctx.PushClip(textRect))
                ctx.DrawText(ft, new Point(textRect.X + padX, ty));
        }
    }

    private static void DrawChart(DrawingContext ctx, SlideElement el, Rect r, double scale)
    {
        var bg = new SolidColorBrush(ParseColor(el.FillColorHex, Color.Parse("#1E293B")));
        var border = new Pen(new SolidColorBrush(ParseColor(el.StrokeColorHex, Color.Parse("#334155"))), Math.Max(0.8, 1.0 * scale));
        var rad = Math.Min(12 * scale, Math.Min(r.Width, r.Height) / 2);
        ctx.DrawRectangle(bg, border, r, rad, rad);

        var fg = new SolidColorBrush(ParseColor(el.TextColorHex, Colors.White));
        var fam = new FontFamily($"{el.FontFamily}, Segoe UI, Inter, Arial, sans-serif");
        var titleTf = new Typeface(fam, FontStyle.Normal, FontWeight.SemiBold);
        var labelTf = new Typeface(fam);

        var topOffset = 14 * scale;
        if (!string.IsNullOrWhiteSpace(el.Text))
        {
            var titleFt = new FormattedText(el.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, titleTf, Math.Max(4, 14 * scale), fg);
            ctx.DrawText(titleFt, new Point(r.X + 14 * scale, r.Y + 10 * scale));
            topOffset = 36 * scale;
        }

        var plot = new Rect(r.X + 18 * scale, r.Y + topOffset, Math.Max(10, r.Width - 36 * scale), Math.Max(10, r.Height - topOffset - 28 * scale));
        var maxPos = Math.Max(0.0, el.ChartData.Max(d => d.Value));
        var minNeg = Math.Min(0.0, el.ChartData.Min(d => d.Value));
        var range = Math.Max(1.0, maxPos - minNeg);
        var usableH = Math.Max(4, plot.Height - 18 * scale);
        var zeroY = plot.Y + 12 * scale + (maxPos / range) * usableH;

        var axisPen = new Pen(new SolidColorBrush(Color.FromArgb(95, 148, 163, 184)), Math.Max(0.6, 1.0 * scale));
        ctx.DrawLine(axisPen, new Point(plot.X, zeroY), new Point(plot.Right, zeroY));

        var slotW = plot.Width / el.ChartData.Count;
        var barW = Math.Max(4, slotW * 0.56);

        for (var i = 0; i < el.ChartData.Count; i++)
        {
            var item = el.ChartData[i];
            var barH = Math.Max(2, (Math.Abs(item.Value) / range) * usableH);
            var bx = plot.X + i * slotW + (slotW - barW) / 2;
            var by = item.Value >= 0 ? zeroY - barH : zeroY;
            ctx.DrawRectangle(new SolidColorBrush(ParseColor(item.ColorHex, Color.Parse("#2DD4BF"))), null, new Rect(bx, by, barW, barH), 3 * scale, 3 * scale);

            if (scale >= 0.35)
            {
                var valFt = new FormattedText(item.Value.ToString("0.#", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, labelTf, Math.Max(4, 10 * scale), fg);
                var valY = item.Value >= 0
                    ? Math.Max(plot.Y, by - valFt.Height - 2 * scale)
                    : Math.Min(plot.Bottom - valFt.Height, by + barH + 2 * scale);
                ctx.DrawText(valFt, new Point(bx + (barW - valFt.Width) / 2, valY));

                var lblFt = new FormattedText(item.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, labelTf, Math.Max(4, 10 * scale), fg);
                ctx.DrawText(lblFt, new Point(plot.X + i * slotW + (slotW - lblFt.Width) / 2, plot.Bottom + 4 * scale));
            }
        }
    }

    private static void DrawPrimarySelection(DrawingContext ctx, Rect r, int animOrder)
    {
        ctx.DrawRectangle(null, SelectionPen, r);
        const double hs = 7;
        foreach (var pt in GetEightHandles(r))
            ctx.DrawRectangle(HandleBrush, HandlePen, new Rect(pt.X - hs / 2, pt.Y - hs / 2, hs, hs), 1.5, 1.5);

        // Rotation handle above top-center
        var rotPt = new Point(r.Center.X, r.Y - 18);
        ctx.DrawLine(HandlePen, new Point(r.Center.X, r.Y), rotPt);
        ctx.DrawEllipse(RotateHandleBrush, null, rotPt, 4.5, 4.5);

        // Animation order badge if click-to-reveal is enabled
        if (animOrder > 0)
        {
            var ft = new FormattedText(animOrder.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 10, Brushes.White);
            var badge = new Rect(r.X - 2, r.Y - 18, Math.Max(16, ft.Width + 8), 15);
            ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#8B5CF6")), null, badge, 4, 4);
            ctx.DrawText(ft, new Point(badge.X + (badge.Width - ft.Width) / 2, badge.Y + 1));
        }
    }

    private static Point[] GetEightHandles(Rect r) =>
    [
        new(r.X, r.Y),
        new(r.Center.X, r.Y),
        new(r.Right, r.Y),
        new(r.Right, r.Center.Y),
        new(r.Right, r.Bottom),
        new(r.Center.X, r.Bottom),
        new(r.X, r.Bottom),
        new(r.X, r.Center.Y)
    ];

    private static DragHandle HitTestHandle(Point pos, Rect sr)
    {
        const double tol = 8.0;
        if (Math.Abs(pos.X - sr.Center.X) <= tol && Math.Abs(pos.Y - (sr.Y - 18)) <= tol) return DragHandle.Rotate;
        if (Math.Abs(pos.X - sr.X) <= tol && Math.Abs(pos.Y - sr.Y) <= tol) return DragHandle.NW;
        if (Math.Abs(pos.X - sr.Center.X) <= tol && Math.Abs(pos.Y - sr.Y) <= tol) return DragHandle.N;
        if (Math.Abs(pos.X - sr.Right) <= tol && Math.Abs(pos.Y - sr.Y) <= tol) return DragHandle.NE;
        if (Math.Abs(pos.X - sr.Right) <= tol && Math.Abs(pos.Y - sr.Center.Y) <= tol) return DragHandle.E;
        if (Math.Abs(pos.X - sr.Right) <= tol && Math.Abs(pos.Y - sr.Bottom) <= tol) return DragHandle.SE;
        if (Math.Abs(pos.X - sr.Center.X) <= tol && Math.Abs(pos.Y - sr.Bottom) <= tol) return DragHandle.S;
        if (Math.Abs(pos.X - sr.X) <= tol && Math.Abs(pos.Y - sr.Bottom) <= tol) return DragHandle.SW;
        if (Math.Abs(pos.X - sr.X) <= tol && Math.Abs(pos.Y - sr.Center.Y) <= tol) return DragHandle.W;
        return DragHandle.None;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInteractive || Slide is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var pos = e.GetPosition(this);
        var w = Bounds.Width;
        var h = Bounds.Height;

        // Check 8 resize handles + rotation handle on currently selected element first
        if (!string.IsNullOrEmpty(SelectedElementId))
        {
            var sel = Slide.Elements.FirstOrDefault(x => x.Id == SelectedElementId);
            if (sel is not null)
            {
                var handle = HitTestHandle(pos, ToRect(sel, w, h));
                if (handle != DragHandle.None)
                {
                    _dragElement = sel;
                    _dragHandle = handle;
                    _dragStartPtr = pos;
                    _dragStartRect = (sel.X, sel.Y, sel.Width, sel.Height, sel.RotationDegrees);
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }
            }
        }

        SlideElement? hit = null;
        for (var i = Slide.Elements.Count - 1; i >= 0; i--)
        {
            if (ToRect(Slide.Elements[i], w, h).Contains(pos))
            {
                hit = Slide.Elements[i];
                break;
            }
        }

        var additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alreadyInMulti = !additive && hit is not null && MultiSelectedIds is { Count: > 1 } ms && ms.Contains(hit.Id);
        if (!alreadyInMulti)
        {
            SelectedElementId = hit?.Id;
            ElementSelected?.Invoke(this, (hit, additive));
        }
        else
        {
            SelectedElementId = hit!.Id;
        }

        var now = DateTime.UtcNow;
        var isDouble = hit is not null && hit.Id == _lastClickId && (now - _lastClickUtc).TotalMilliseconds < 380;
        _lastClickUtc = now;
        _lastClickId = hit?.Id;

        if (isDouble && hit is not null)
        {
            var hr = ToRect(hit, w, h);
            if (hit.Kind == SlideElementKind.Table && hit.TableRows.Count > 0)
            {
                var cols = Math.Max(1, hit.TableRows.Max(row => row.Count));
                var row = Math.Clamp((int)((pos.Y - hr.Y) / (hr.Height / hit.TableRows.Count)), 0, hit.TableRows.Count - 1);
                var col = Math.Clamp((int)((pos.X - hr.X) / (hr.Width / cols)), 0, cols - 1);
                var cw = hr.Width / cols;
                var ch = hr.Height / hit.TableRows.Count;
                TableCellEditRequested?.Invoke(this, (hit, row, col, new Rect(hr.X + col * cw, hr.Y + row * ch, cw, ch)));
                e.Handled = true;
                return;
            }
            if (hit.Kind is not SlideElementKind.Image and not SlideElementKind.Chart)
            {
                ElementEditRequested?.Invoke(this, (hit, hr));
                e.Handled = true;
                return;
            }
        }

        if (hit is not null)
        {
            _dragElement = hit;
            _dragHandle = DragHandle.Move;
            _dragStartPtr = pos;
            _dragStartRect = (hit.X, hit.Y, hit.Width, hit.Height, hit.RotationDegrees);
            _multiDragStarts = MultiSelectedIds is { Count: > 1 } mIds && mIds.Contains(hit.Id)
                ? Slide.Elements.Where(el => mIds.Contains(el.Id)).Select(el => (el, el.X, el.Y)).ToList()
                : null;
            e.Pointer.Capture(this);
        }

        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragElement is null || Bounds.Width <= 0 || Bounds.Height <= 0) return;

        var pos = e.GetPosition(this);
        var dx = (pos.X - _dragStartPtr.X) / Bounds.Width;
        var dy = (pos.Y - _dragStartPtr.Y) / Bounds.Height;

        if (_dragHandle == DragHandle.Rotate)
        {
            var cx = (_dragStartRect.X + _dragStartRect.W / 2) * Bounds.Width;
            var cy = (_dragStartRect.Y + _dragStartRect.H / 2) * Bounds.Height;
            var angle = Math.Atan2(pos.Y - cy, pos.X - cx) * 180.0 / Math.PI + 90.0;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                angle = Math.Round(angle / 15.0) * 15.0;
            _dragElement.RotationDegrees = Math.Round(angle, 1);
            _snapLineX = _snapLineY = null;
        }
        else if (_dragHandle == DragHandle.Move)
        {
            var rawX = Math.Clamp(_dragStartRect.X + dx, 0, Math.Max(0, 1.0 - _dragStartRect.W));
            var rawY = Math.Clamp(_dragStartRect.Y + dy, 0, Math.Max(0, 1.0 - _dragStartRect.H));
            (_dragElement.X, _snapLineX) = ComputeMagneticSnap(rawX, _dragElement.Width, isVerticalAxis: false);
            (_dragElement.Y, _snapLineY) = ComputeMagneticSnap(rawY, _dragElement.Height, isVerticalAxis: true);
            if (_multiDragStarts is { Count: > 1 })
            {
                var appliedDx = _dragElement.X - _dragStartRect.X;
                var appliedDy = _dragElement.Y - _dragStartRect.Y;
                foreach (var (mEl, sx, sy) in _multiDragStarts)
                {
                    if (ReferenceEquals(mEl, _dragElement)) continue;
                    mEl.X = Math.Clamp(sx + appliedDx, 0, Math.Max(0, 1.0 - mEl.Width));
                    mEl.Y = Math.Clamp(sy + appliedDy, 0, Math.Max(0, 1.0 - mEl.Height));
                }
            }
        }
        else
        {
            _snapLineX = _snapLineY = null;
            double x = _dragStartRect.X, y = _dragStartRect.Y, w = _dragStartRect.W, h = _dragStartRect.H;
            const double minW = 0.04, minH = 0.025;
            switch (_dragHandle)
            {
                case DragHandle.E: w = Math.Clamp(w + dx, minW, 1.0 - x); break;
                case DragHandle.S: h = Math.Clamp(h + dy, minH, 1.0 - y); break;
                case DragHandle.SE:
                    w = Math.Clamp(w + dx, minW, 1.0 - x);
                    h = Math.Clamp(h + dy, minH, 1.0 - y);
                    break;
                case DragHandle.W:
                    var nw = Math.Clamp(w - dx, minW, x + w);
                    x = x + w - nw;
                    w = nw;
                    break;
                case DragHandle.N:
                    var nh = Math.Clamp(h - dy, minH, y + h);
                    y = y + h - nh;
                    h = nh;
                    break;
                case DragHandle.NW:
                    var nw2 = Math.Clamp(w - dx, minW, x + w);
                    x = x + w - nw2; w = nw2;
                    var nh2 = Math.Clamp(h - dy, minH, y + h);
                    y = y + h - nh2; h = nh2;
                    break;
                case DragHandle.NE:
                    w = Math.Clamp(w + dx, minW, 1.0 - x);
                    var nh3 = Math.Clamp(h - dy, minH, y + h);
                    y = y + h - nh3; h = nh3;
                    break;
                case DragHandle.SW:
                    var nw3 = Math.Clamp(w - dx, minW, x + w);
                    x = x + w - nw3; w = nw3;
                    h = Math.Clamp(h + dy, minH, 1.0 - y);
                    break;
            }
            _dragElement.X = x;
            _dragElement.Y = y;
            _dragElement.Width = w;
            _dragElement.Height = h;
        }

        InvalidateVisual();
        e.Handled = true;
    }

    private (double SnappedPos, double? GuideLine) ComputeMagneticSnap(double pos, double size, bool isVerticalAxis)
    {
        const double threshold = 0.012;
        var targets = new List<double> { 0.5 };
        if (Slide is not null)
        {
            foreach (var other in Slide.Elements)
            {
                if (ReferenceEquals(other, _dragElement)) continue;
                var oPos = isVerticalAxis ? other.Y : other.X;
                var oSize = isVerticalAxis ? other.Height : other.Width;
                targets.Add(oPos);
                targets.Add(oPos + oSize / 2.0);
                targets.Add(oPos + oSize);
            }
        }

        double bestDelta = threshold;
        double? bestPos = null;
        double? bestGuide = null;

        ReadOnlySpan<double> offsets = [0.0, size / 2.0, size];
        foreach (var target in targets)
        {
            foreach (var off in offsets)
            {
                var delta = Math.Abs((pos + off) - target);
                if (delta < bestDelta)
                {
                    bestDelta = delta;
                    bestPos = Math.Clamp(target - off, 0, Math.Max(0, 1.0 - size));
                    bestGuide = target;
                }
            }
        }

        return (bestPos ?? pos, bestGuide);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragElement is null) return;
        var multiStarts = _multiDragStarts;
        _multiDragStarts = null;

        if (multiStarts is { Count: > 1 } && _dragHandle == DragHandle.Move)
        {
            var moved = new List<(SlideElement Element, double X, double Y)>(multiStarts.Count);
            var anyChanged = false;
            foreach (var (mEl, sx, sy) in multiStarts)
            {
                moved.Add((mEl, mEl.X, mEl.Y));
                if (Math.Abs(mEl.X - sx) > 1e-4 || Math.Abs(mEl.Y - sy) > 1e-4) anyChanged = true;
                mEl.X = sx;
                mEl.Y = sy;
            }
            _dragElement = null;
            _dragHandle = DragHandle.None;
            _snapLineX = null;
            _snapLineY = null;
            e.Pointer.Capture(null);
            InvalidateVisual();
            if (anyChanged) MultiElementsMoved?.Invoke(this, moved);
            e.Handled = true;
            return;
        }

        var el = _dragElement;
        var (nx, ny, nw, nh, nrot) = (el.X, el.Y, el.Width, el.Height, el.RotationDegrees);
        el.X = _dragStartRect.X;
        el.Y = _dragStartRect.Y;
        el.Width = _dragStartRect.W;
        el.Height = _dragStartRect.H;
        el.RotationDegrees = _dragStartRect.Rot;
        _dragElement = null;
        _dragHandle = DragHandle.None;
        _snapLineX = null;
        _snapLineY = null;
        e.Pointer.Capture(null);
        InvalidateVisual();

        if (Math.Abs(nx - _dragStartRect.X) > 1e-4 || Math.Abs(ny - _dragStartRect.Y) > 1e-4 ||
            Math.Abs(nw - _dragStartRect.W) > 1e-4 || Math.Abs(nh - _dragStartRect.H) > 1e-4 ||
            Math.Abs(nrot - _dragStartRect.Rot) > 0.05)
        {
            ElementTransformCommitted?.Invoke(this, (el, nx, ny, nw, nh, nrot));
        }
        e.Handled = true;
    }

    private Bitmap? GetCachedBitmap(string id, byte[] bytes)
    {
        if (_bitmapCache.TryGetValue(id, out var entry) && entry.Length == bytes.Length)
            return entry.Bitmap;
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            if (_bitmapCache.TryGetValue(id, out var old)) old.Bitmap.Dispose();
            _bitmapCache[id] = (bytes.Length, bmp);
            return bmp;
        }
        catch { return null; }
    }

    private static Rect ToRect(SlideElement el, double w, double h)
        => new(el.X * w, el.Y * h, el.Width * w, el.Height * h);

    private static Color ParseColor(string? hex, Color fallback)
        => !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c) ? c : fallback;
}
