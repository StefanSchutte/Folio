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

    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<SlideCanvasControl, bool>(nameof(IsInteractive), true);

    private static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.Parse("#2DD4BF")), 1.6, new DashStyle([4, 2], 0));
    private static readonly IPen SnapGuidePen = new Pen(new SolidColorBrush(Color.Parse("#EC4899")), 1.1, new DashStyle([4, 3], 0));
    private static readonly IBrush HandleBrush = new SolidColorBrush(Color.Parse("#2DD4BF"));

    private readonly Dictionary<string, (int Length, Bitmap Bitmap)> _bitmapCache = [];
    private SlideElement? _dragElement;
    private bool _isResizing;
    private Point _dragStartPtr;
    private (double X, double Y, double W, double H) _dragStartRect;
    private double? _snapLineX;
    private double? _snapLineY;
    private DateTime _lastClickUtc;
    private string? _lastClickId;

    static SlideCanvasControl()
    {
        AffectsRender<SlideCanvasControl>(SlideProperty, RenderVersionProperty, SelectedElementIdProperty);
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
    public bool IsInteractive { get => GetValue(IsInteractiveProperty); set => SetValue(IsInteractiveProperty, value); }

    public event EventHandler<SlideElement?>? ElementSelected;
    public event EventHandler<(SlideElement Element, double X, double Y, double W, double H)>? ElementTransformCommitted;
    public event EventHandler<(SlideElement Element, Rect ScreenRect)>? ElementEditRequested;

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

        var scale = w / 960.0; // reference 16:9 canvas is 960x540

        foreach (var el in slide.Elements)
        {
            var r = ToRect(el, w, h);

            if (el.Kind == SlideElementKind.Image && el.ImageBytes is { Length: > 0 })
            {
                if (GetCachedBitmap(el.Id, el.ImageBytes) is { } bmp)
                {
                    using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                        ctx.DrawImage(bmp, r);
                }
            }
            else if (el.Kind == SlideElementKind.Table && el.TableRows.Count > 0)
            {
                var cols = Math.Max(1, el.TableRows.Max(row => row.Count));
                var cw = r.Width / cols;
                var ch = r.Height / el.TableRows.Count;
                var hdrBg = new SolidColorBrush(ParseColor(el.StrokeColorHex, Color.Parse("#334155")));
                var bodyBg = new SolidColorBrush(ParseColor(el.FillColorHex, Color.Parse("#1E293B")));
                var bPen = new Pen(new SolidColorBrush(ParseColor(el.StrokeColorHex, Color.Parse("#475569"))), Math.Max(0.7, 1.0 * scale));
                var fg = new SolidColorBrush(ParseColor(el.TextColorHex, Colors.White));
                var hdrTf = new Typeface(new FontFamily("Segoe UI, Inter, Arial, sans-serif"), FontStyle.Normal, FontWeight.SemiBold);
                var cellTf = new Typeface(new FontFamily("Segoe UI, Inter, Arial, sans-serif"));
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
            }
            else
            {
                var fill = !string.IsNullOrWhiteSpace(el.FillColorHex) ? new SolidColorBrush(ParseColor(el.FillColorHex, Colors.Transparent)) : null;
                var pen = !string.IsNullOrWhiteSpace(el.StrokeColorHex) ? new Pen(new SolidColorBrush(ParseColor(el.StrokeColorHex, Colors.Transparent)), Math.Max(0.8, 1.4 * scale)) : null;

                if (el.Kind == SlideElementKind.Ellipse)
                {
                    ctx.DrawEllipse(fill, pen, r.Center, r.Width / 2, r.Height / 2);
                }
                else if (fill is not null || pen is not null)
                {
                    var rad = Math.Min(el.CornerRadius * scale, Math.Min(r.Width, r.Height) / 2);
                    ctx.DrawRectangle(fill, pen, r, rad, rad);
                }

                if (!string.IsNullOrEmpty(el.Text))
                {
                    var padX = 8 * scale;
                    var padY = 5 * scale;
                    var maxTextW = Math.Max(4, r.Width - padX * 2);
                    var tf = new Typeface(
                        new FontFamily("Segoe UI, Inter, Arial, sans-serif"),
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

                    var ty = el.Kind == SlideElementKind.Text
                        ? r.Y + padY
                        : r.Y + Math.Max(padY, (r.Height - ft.Height) / 2);

                    using (ctx.PushClip(r))
                        ctx.DrawText(ft, new Point(r.X + padX, ty));
                }
            }

            if (IsInteractive && string.Equals(el.Id, SelectedElementId, StringComparison.Ordinal))
            {
                ctx.DrawRectangle(null, SelectionPen, r);
                const double hs = 8;
                ctx.DrawRectangle(HandleBrush, null, new Rect(r.Right - hs / 2, r.Bottom - hs / 2, hs, hs), 2, 2);
            }
        }

        if (IsInteractive && _dragElement is not null && !_isResizing)
        {
            if (_snapLineX is { } sx)
                ctx.DrawLine(SnapGuidePen, new Point(sx * w, 0), new Point(sx * w, h));
            if (_snapLineY is { } sy)
                ctx.DrawLine(SnapGuidePen, new Point(0, sy * h), new Point(w, sy * h));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInteractive || Slide is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var pos = e.GetPosition(this);
        var w = Bounds.Width;
        var h = Bounds.Height;

        // Check resize handle on currently selected element first
        if (!string.IsNullOrEmpty(SelectedElementId))
        {
            var sel = Slide.Elements.FirstOrDefault(x => x.Id == SelectedElementId);
            if (sel is not null)
            {
                var sr = ToRect(sel, w, h);
                if (Math.Abs(pos.X - sr.Right) <= 10 && Math.Abs(pos.Y - sr.Bottom) <= 10)
                {
                    _dragElement = sel;
                    _isResizing = true;
                    _dragStartPtr = pos;
                    _dragStartRect = (sel.X, sel.Y, sel.Width, sel.Height);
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

        SelectedElementId = hit?.Id;
        ElementSelected?.Invoke(this, hit);

        var now = DateTime.UtcNow;
        var isDouble = hit is not null && hit.Id == _lastClickId && (now - _lastClickUtc).TotalMilliseconds < 380;
        _lastClickUtc = now;
        _lastClickId = hit?.Id;

        if (isDouble && hit is not null && hit.Kind != SlideElementKind.Image)
        {
            ElementEditRequested?.Invoke(this, (hit, ToRect(hit, w, h)));
            e.Handled = true;
            return;
        }

        if (hit is not null)
        {
            _dragElement = hit;
            _isResizing = false;
            _dragStartPtr = pos;
            _dragStartRect = (hit.X, hit.Y, hit.Width, hit.Height);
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

        if (_isResizing)
        {
            _dragElement.Width = Math.Clamp(_dragStartRect.W + dx, 0.04, 1.0 - _dragStartRect.X);
            _dragElement.Height = Math.Clamp(_dragStartRect.H + dy, 0.03, 1.0 - _dragStartRect.Y);
            _snapLineX = null;
            _snapLineY = null;
        }
        else
        {
            var rawX = Math.Clamp(_dragStartRect.X + dx, 0, Math.Max(0, 1.0 - _dragStartRect.W));
            var rawY = Math.Clamp(_dragStartRect.Y + dy, 0, Math.Max(0, 1.0 - _dragStartRect.H));
            (_dragElement.X, _snapLineX) = ComputeMagneticSnap(rawX, _dragElement.Width, isVerticalAxis: false);
            (_dragElement.Y, _snapLineY) = ComputeMagneticSnap(rawY, _dragElement.Height, isVerticalAxis: true);
        }
        InvalidateVisual();
        e.Handled = true;
    }

    private (double SnappedPos, double? GuideLine) ComputeMagneticSnap(double pos, double size, bool isVerticalAxis)
    {
        const double threshold = 0.012;
        var targets = new List<double> { 0.5 }; // Always snap to slide center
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
        var el = _dragElement;
        var (nx, ny, nw, nh) = (el.X, el.Y, el.Width, el.Height);
        // Restore pre-drag coords briefly so the VM's undo command records the clean delta
        el.X = _dragStartRect.X;
        el.Y = _dragStartRect.Y;
        el.Width = _dragStartRect.W;
        el.Height = _dragStartRect.H;
        _dragElement = null;
        _snapLineX = null;
        _snapLineY = null;
        e.Pointer.Capture(null);
        InvalidateVisual();

        if (Math.Abs(nx - _dragStartRect.X) > 1e-4 || Math.Abs(ny - _dragStartRect.Y) > 1e-4 ||
            Math.Abs(nw - _dragStartRect.W) > 1e-4 || Math.Abs(nh - _dragStartRect.H) > 1e-4)
        {
            ElementTransformCommitted?.Invoke(this, (el, nx, ny, nw, nh));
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
