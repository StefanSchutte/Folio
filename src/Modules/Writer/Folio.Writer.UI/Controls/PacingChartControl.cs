using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Folio.Writer.Core.AuthorStudio;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Interactive ProWritingAid / SmartEdit style Sentence-Length Pacing Chart:
/// - Hover any sentence bar to inspect word count, glue %, scene title & excerpt
/// - Click any bar to jump straight to that scene in Draft mode
/// </summary>
public sealed class PacingChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<SentenceLengthPoint>?> PointsProperty =
        AvaloniaProperty.Register<PacingChartControl, IReadOnlyList<SentenceLengthPoint>?>(nameof(Points));

    private int _hoveredIndex = -1;

    public event EventHandler<SentenceLengthPoint>? PointClicked;

    static PacingChartControl()
    {
        AffectsRender<PacingChartControl>(PointsProperty);
    }

    public IReadOnlyList<SentenceLengthPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    private int HitTestBar(Point pos)
    {
        var pts = Points;
        if (pts is null || pts.Count == 0 || Bounds.Width < 40) return -1;
        const double padX = 12.0;
        var plotW = Math.Max(20, Bounds.Width - padX * 2);
        if (pos.X < padX || pos.X > Bounds.Width - padX) return -1;
        var idx = (int)Math.Floor((pos.X - padX) / (plotW / pts.Count));
        return idx >= 0 && idx < pts.Count ? idx : -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var idx = HitTestBar(e.GetPosition(this));
        if (idx != _hoveredIndex)
        {
            _hoveredIndex = idx;
            Cursor = new Cursor(idx >= 0 ? StandardCursorType.Hand : StandardCursorType.Arrow);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoveredIndex != -1)
        {
            _hoveredIndex = -1;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var idx = HitTestBar(e.GetPosition(this));
        if (idx >= 0 && Points is { } pts && idx < pts.Count)
        {
            PointClicked?.Invoke(this, pts[idx]);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(15, 19, 26)), new Rect(0, 0, w, h));

        var pts = Points;
        if (pts is null || pts.Count == 0)
        {
            var empty = new FormattedText("Run Prose Diagnostics to graph sentence pacing & rhythm.",
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11.5,
                new SolidColorBrush(Color.FromRgb(148, 163, 184)));
            context.DrawText(empty, new Point(14, h / 2 - empty.Height / 2));
            return;
        }

        var maxWords = Math.Max(30, pts.Max(p => p.WordCount));
        const double padX = 12.0;
        const double padY = 20.0;
        var plotW = Math.Max(20, w - padX * 2);
        var plotH = Math.Max(20, h - padY - 20);
        var barStep = plotW / pts.Count;
        var barW = Math.Max(3, barStep * 0.72);

        // Reference line at 25 words (Hard sentence threshold)
        var hardY = padY + plotH * (1.0 - 25.0 / maxWords);
        context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(110, 245, 158, 11)), 1, DashStyle.Dash),
            new Point(padX, hardY), new Point(w - padX, hardY));

        var teal = new SolidColorBrush(Color.FromRgb(45, 212, 191));
        var indigo = new SolidColorBrush(Color.FromRgb(99, 102, 241));
        var amber = new SolidColorBrush(Color.FromRgb(245, 158, 11));
        var coral = new SolidColorBrush(Color.FromRgb(239, 68, 68));
        var hoverPen = new Pen(new SolidColorBrush(Color.FromRgb(248, 250, 252)), 1.4);

        for (var i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var bh = Math.Max(3, (p.WordCount / (double)maxWords) * plotH);
            var bx = padX + i * barStep + (barStep - barW) / 2;
            var by = padY + plotH - bh;
            var brush = p.IsVeryHard ? coral : p.IsHard ? amber : p.WordCount <= 10 ? teal : indigo;
            context.DrawRectangle(brush, i == _hoveredIndex ? hoverPen : null, new Rect(bx, by, barW, bh), 2, 2);
        }

        var statusStr = _hoveredIndex >= 0 && _hoveredIndex < pts.Count
            ? string.Create(CultureInfo.InvariantCulture,
                $"#{pts[_hoveredIndex].Index} · {pts[_hoveredIndex].WordCount} words · Glue {pts[_hoveredIndex].GluePercent:0}% · {pts[_hoveredIndex].SceneTitle} — \"{pts[_hoveredIndex].Excerpt}\" (click to open)")
            : "Sentence Pacing (click any bar to jump to scene) · Teal ≤10 · Indigo 11–24 · Amber 25–34 · Red 35+";

        var legend = new FormattedText(statusStr,
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9.5,
            new SolidColorBrush(_hoveredIndex >= 0 ? Color.FromRgb(226, 232, 240) : Color.FromRgb(148, 163, 184)));
        context.DrawText(legend, new Point(padX, h - 15));
    }
}
