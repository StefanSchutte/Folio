using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Interactive MS Word-style horizontal page ruler:
/// - Drag left or right margin markers to resize document margins live
/// - Click the printable track to toggle custom tab-stop markers
/// </summary>
public sealed class WriterRulerControl : Control
{
    public static readonly StyledProperty<double> PageWidthProperty =
        AvaloniaProperty.Register<WriterRulerControl, double>(nameof(PageWidth), 794.0);

    public static readonly StyledProperty<double> MarginPixelsProperty =
        AvaloniaProperty.Register<WriterRulerControl, double>(nameof(MarginPixels), 75.0);

    public static readonly StyledProperty<double> FirstLineIndentPixelsProperty =
        AvaloniaProperty.Register<WriterRulerControl, double>(nameof(FirstLineIndentPixels), 0.0);

    public static readonly StyledProperty<IReadOnlyList<double>?> TabStopsPointsProperty =
        AvaloniaProperty.Register<WriterRulerControl, IReadOnlyList<double>?>(nameof(TabStopsPoints));

    private readonly List<double> _tabStops = [];
    private int _dragMode; // 0 = none, 1 = left margin, 2 = right margin, 3 = first-line indent
    private double _dragMarginPx;
    private double _dragFirstLinePx;

    public event EventHandler<double>? MarginPointsCommitted;
    public event EventHandler<double>? FirstLineIndentPointsCommitted;
    public event EventHandler<IReadOnlyList<double>>? TabStopsPointsCommitted;

    static WriterRulerControl()
    {
        AffectsRender<WriterRulerControl>(PageWidthProperty, MarginPixelsProperty, FirstLineIndentPixelsProperty, TabStopsPointsProperty);
        TabStopsPointsProperty.Changed.AddClassHandler<WriterRulerControl>((c, _) => c.SyncTabStopsFromProperty());
    }

    public WriterRulerControl()
    {
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    public double PageWidth
    {
        get => GetValue(PageWidthProperty);
        set => SetValue(PageWidthProperty, value);
    }

    public double MarginPixels
    {
        get => GetValue(MarginPixelsProperty);
        set => SetValue(MarginPixelsProperty, value);
    }

    public double FirstLineIndentPixels
    {
        get => GetValue(FirstLineIndentPixelsProperty);
        set => SetValue(FirstLineIndentPixelsProperty, value);
    }

    public IReadOnlyList<double>? TabStopsPoints
    {
        get => GetValue(TabStopsPointsProperty);
        set => SetValue(TabStopsPointsProperty, value);
    }

    private void SyncTabStopsFromProperty()
    {
        _tabStops.Clear();
        if (TabStopsPoints is { Count: > 0 } stops)
        {
            foreach (var pt in stops)
                _tabStops.Add(Math.Round(pt * (96.0 / 72.0), 1));
        }
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pos = e.GetPosition(this);
        var w = Bounds.Width;
        if (w < 60) return;

        var m = Math.Clamp(MarginPixels, 24, w * 0.35);
        var flX = m + Math.Clamp(FirstLineIndentPixels, 0, Math.Max(0, w - 2 * m - 24));
        if (pos.Y <= Bounds.Height * 0.52 && Math.Abs(pos.X - flX) <= 9)
        {
            _dragMode = 3;
            _dragFirstLinePx = Math.Clamp(FirstLineIndentPixels, 0, 192);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (Math.Abs(pos.X - m) <= 10)
        {
            _dragMode = 1;
            _dragMarginPx = m;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (Math.Abs(pos.X - (w - m)) <= 10)
        {
            _dragMode = 2;
            _dragMarginPx = m;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // Click inside printable track toggles a custom tab stop wired directly to active paragraph
        if (pos.X > m + 12 && pos.X < w - m - 12)
        {
            var snapped = Math.Round((pos.X - m) / 12.0) * 12.0;
            var existing = _tabStops.FindIndex(t => Math.Abs(t - snapped) < 8);
            if (existing >= 0) _tabStops.RemoveAt(existing);
            else _tabStops.Add(snapped);
            _tabStops.Sort();
            var ptsList = _tabStops.Select(px => Math.Round(px * (72.0 / 96.0), 1)).ToList();
            TabStopsPointsCommitted?.Invoke(this, ptsList);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        var w = Bounds.Width;
        var m = Math.Clamp(_dragMode is 1 or 2 ? _dragMarginPx : MarginPixels, 24, w * 0.35);
        var flX = m + Math.Clamp(_dragMode == 3 ? _dragFirstLinePx : FirstLineIndentPixels, 0, Math.Max(0, w - 2 * m - 24));

        if (_dragMode == 0)
        {
            var nearHandle = Math.Abs(pos.X - m) <= 10 || Math.Abs(pos.X - (w - m)) <= 10 || (pos.Y <= Bounds.Height * 0.52 && Math.Abs(pos.X - flX) <= 9);
            Cursor = new Cursor(nearHandle ? StandardCursorType.SizeWestEast : StandardCursorType.Arrow);
            return;
        }

        if (_dragMode == 3)
        {
            var raw = Math.Clamp(pos.X - m, 0.0, Math.Min(192.0, Math.Max(24.0, w - 2 * m - 36)));
            _dragFirstLinePx = Math.Round(raw / 6.0) * 6.0;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var nextPx = _dragMode == 1 ? pos.X : (w - pos.X);
        _dragMarginPx = Math.Clamp(nextPx, 32.0, Math.Min(192.0, w * 0.32));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragMode == 0) return;
        var finished = _dragMode;
        _dragMode = 0;
        e.Pointer.Capture(null);
        if (finished == 3)
        {
            var flPts = Math.Round(_dragFirstLinePx * (72.0 / 96.0), 1);
            FirstLineIndentPointsCommitted?.Invoke(this, flPts);
        }
        else
        {
            var pts = Math.Round(_dragMarginPx * (72.0 / 96.0), 1);
            MarginPointsCommitted?.Invoke(this, pts);
        }
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 40 || h < 8) return;

        var marginBg = new SolidColorBrush(Color.FromRgb(26, 30, 38));
        var activeBg = new SolidColorBrush(Color.FromRgb(35, 41, 52));
        var tickPen = new Pen(new SolidColorBrush(Color.FromRgb(100, 116, 139)), 1);
        var accentBrush = new SolidColorBrush(Color.FromRgb(99, 102, 241));
        var tabBrush = new SolidColorBrush(Color.FromRgb(45, 212, 191));
        var labelBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
        var tf = new Typeface("Segoe UI");

        var m = Math.Clamp(_dragMode is 1 or 2 ? _dragMarginPx : MarginPixels, 24, w * 0.35);
        context.FillRectangle(marginBg, new Rect(0, 0, w, h));
        context.FillRectangle(activeBg, new Rect(m, 0, Math.Max(0, w - 2 * m), h));

        const double pxPerInch = 96.0;
        var printable = Math.Max(0, w - 2 * m);
        var inches = (int)Math.Ceiling(printable / pxPerInch);
        for (var i = 0; i <= inches; i++)
        {
            var x = m + i * pxPerInch;
            if (x > w - m + 2) break;
            context.DrawLine(tickPen, new Point(x, h - 7), new Point(x, h));
            if (i > 0)
            {
                var ft = new FormattedText(i.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 9.5, labelBrush);
                context.DrawText(ft, new Point(x - ft.Width / 2, 2));
            }
            var half = x + pxPerInch * 0.5;
            if (half < w - m)
                context.DrawLine(tickPen, new Point(half, h - 4), new Point(half, h));
        }

        // Custom Tab Stop 'L' markers
        foreach (var ts in _tabStops)
        {
            var tx = m + ts;
            if (tx >= w - m) continue;
            context.FillRectangle(tabBrush, new Rect(tx - 1, h - 7, 2, 7));
            context.FillRectangle(tabBrush, new Rect(tx - 1, h - 2, 5, 2));
        }

        // Interactive draggable left & right margin handles + top First-Line Indent triangle
        context.FillRectangle(accentBrush, new Rect(m - 4, h - 7, 8, 7));
        context.FillRectangle(accentBrush, new Rect(w - m - 4, h - 7, 8, 7));

        var flX = m + Math.Clamp(_dragMode == 3 ? _dragFirstLinePx : FirstLineIndentPixels, 0, Math.Max(0, w - 2 * m - 24));
        var flGeo = new StreamGeometry();
        using (var gc = flGeo.Open())
        {
            gc.BeginFigure(new Point(flX - 5, 1), true);
            gc.LineTo(new Point(flX + 5, 1));
            gc.LineTo(new Point(flX, 8));
            gc.EndFigure(true);
        }
        context.DrawGeometry(new SolidColorBrush(Color.FromRgb(251, 191, 36)), null, flGeo);
    }
}
