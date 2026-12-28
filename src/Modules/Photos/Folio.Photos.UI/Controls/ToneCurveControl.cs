using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Folio.Photos.Core.Models;

namespace Folio.Photos.UI.Controls;

/// <summary>
/// Interactive visual 5-point parametric Tone Curve editor drawn over a subtle luminance histogram.
/// Drag Shadows (25%), Midtones (50%), or Highlights (75%) handles vertically; double-click to reset.
/// </summary>
public sealed class ToneCurveControl : Control, ICustomHitTest
{
    public static readonly StyledProperty<PhotoHistogram?> HistogramProperty =
        AvaloniaProperty.Register<ToneCurveControl, PhotoHistogram?>(nameof(Histogram));

    public static readonly StyledProperty<double> CurveShadowsProperty =
        AvaloniaProperty.Register<ToneCurveControl, double>(nameof(CurveShadows), 0.0, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> CurveMidtonesProperty =
        AvaloniaProperty.Register<ToneCurveControl, double>(nameof(CurveMidtones), 0.0, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> CurveHighlightsProperty =
        AvaloniaProperty.Register<ToneCurveControl, double>(nameof(CurveHighlights), 0.0, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    private static readonly IBrush BgBrush = new SolidColorBrush(Color.Parse("#12151C"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#22FFFFFF")), 0.8);
    private static readonly IPen DiagPen = new Pen(new SolidColorBrush(Color.Parse("#38FFFFFF")), 1.0, new DashStyle([3, 3], 0));
    private static readonly IPen CurvePen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 2.0);
    private static readonly IBrush HistBrush = new SolidColorBrush(Color.Parse("#2894A3B8"));
    private static readonly IBrush NodeBrush = Brushes.White;
    private static readonly IPen NodePen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 1.6);

    private int _activeHandle = -1; // 0=Shadows, 1=Midtones, 2=Highlights
    private DateTime _lastClickUtc;

    static ToneCurveControl()
    {
        AffectsRender<ToneCurveControl>(HistogramProperty, CurveShadowsProperty, CurveMidtonesProperty, CurveHighlightsProperty);
    }

    public ToneCurveControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public PhotoHistogram? Histogram { get => GetValue(HistogramProperty); set => SetValue(HistogramProperty, value); }
    public double CurveShadows { get => GetValue(CurveShadowsProperty); set => SetValue(CurveShadowsProperty, Math.Clamp(value, -40, 40)); }
    public double CurveMidtones { get => GetValue(CurveMidtonesProperty); set => SetValue(CurveMidtonesProperty, Math.Clamp(value, -40, 40)); }
    public double CurveHighlights { get => GetValue(CurveHighlightsProperty); set => SetValue(CurveHighlightsProperty, Math.Clamp(value, -40, 40)); }

    public event EventHandler? DragStarted;
    public event EventHandler? DragCompleted;

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private double EvalCurve(double x)
    {
        var cs = CurveShadows / 100.0;
        var cm = CurveMidtones / 100.0;
        var ch = CurveHighlights / 100.0;
        var b1 = 4.0 * x * Math.Pow(1.0 - x, 3.0);
        var b2 = 6.0 * x * x * (1.0 - x) * (1.0 - x);
        var b3 = 4.0 * x * x * x * (1.0 - x);
        return Math.Clamp(x + cs * b1 * 1.4 + cm * b2 * 1.4 + ch * b3 * 1.4, 0.0, 1.0);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 10 || h < 10) return;

        context.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h));

        // 4x4 grid + identity diagonal
        for (var i = 1; i <= 3; i++)
        {
            var gx = w * i / 4.0;
            var gy = h * i / 4.0;
            context.DrawLine(GridPen, new Point(gx, 0), new Point(gx, h));
            context.DrawLine(GridPen, new Point(0, gy), new Point(w, gy));
        }
        context.DrawLine(DiagPen, new Point(0, h), new Point(w, 0));

        // Subtle luminance histogram behind curve
        if (Histogram?.Luminance is { Length: > 0 } lum)
        {
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(new Point(0, h), true);
                for (var i = 0; i < lum.Length; i++)
                {
                    var hx = i / (double)(lum.Length - 1) * w;
                    var hy = h - Math.Clamp(lum[i], 0f, 1f) * (h * 0.85);
                    gc.LineTo(new Point(hx, hy));
                }
                gc.LineTo(new Point(w, h));
                gc.EndFigure(true);
            }
            context.DrawGeometry(HistBrush, null, geo);
        }

        // Smooth spline curve
        var curveGeo = new StreamGeometry();
        using (var gc = curveGeo.Open())
        {
            const int steps = 48;
            for (var i = 0; i <= steps; i++)
            {
                var t = i / (double)steps;
                var pt = new Point(t * w, (1.0 - EvalCurve(t)) * h);
                if (i == 0) gc.BeginFigure(pt, false);
                else gc.LineTo(pt);
            }
            gc.EndFigure(false);
        }
        context.DrawGeometry(null, CurvePen, curveGeo);

        // 3 draggable control handles (Shadows @ 0.25, Midtones @ 0.50, Highlights @ 0.75)
        double[] xs = [0.25, 0.50, 0.75];
        for (var i = 0; i < xs.Length; i++)
        {
            var pt = new Point(xs[i] * w, (1.0 - EvalCurve(xs[i])) * h);
            var r = _activeHandle == i ? 5.5 : 4.2;
            context.DrawEllipse(NodeBrush, NodePen, pt, r, r);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var now = DateTime.UtcNow;
        if ((now - _lastClickUtc).TotalMilliseconds < 320)
        {
            // Double-click resets curve to identity
            DragStarted?.Invoke(this, EventArgs.Empty);
            CurveShadows = 0;
            CurveMidtones = 0;
            CurveHighlights = 0;
            DragCompleted?.Invoke(this, EventArgs.Empty);
            _lastClickUtc = DateTime.MinValue;
            e.Handled = true;
            return;
        }
        _lastClickUtc = now;

        var pos = e.GetPosition(this);
        var w = Math.Max(1, Bounds.Width);
        var nx = pos.X / w;
        _activeHandle = nx < 0.375 ? 0 : nx < 0.625 ? 1 : 2;
        DragStarted?.Invoke(this, EventArgs.Empty);
        ApplyDragAt(pos);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_activeHandle < 0) return;
        ApplyDragAt(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_activeHandle < 0) return;
        _activeHandle = -1;
        e.Pointer.Capture(null);
        DragCompleted?.Invoke(this, EventArgs.Empty);
        InvalidateVisual();
        e.Handled = true;
    }

    private void ApplyDragAt(Point pos)
    {
        var h = Math.Max(1, Bounds.Height);
        var targetY = Math.Clamp(1.0 - pos.Y / h, 0.0, 1.0);
        var baseX = _activeHandle == 0 ? 0.25 : _activeHandle == 1 ? 0.50 : 0.75;
        var deltaPct = Math.Clamp((targetY - baseX) * 165.0, -40.0, 40.0);
        if (_activeHandle == 0) CurveShadows = Math.Round(deltaPct);
        else if (_activeHandle == 1) CurveMidtones = Math.Round(deltaPct);
        else CurveHighlights = Math.Round(deltaPct);
        InvalidateVisual();
    }
}
