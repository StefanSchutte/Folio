using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Folio.Writer.Core.AuthorStudio;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// ProWritingAid / SmartEdit style Sentence-Length Pacing Chart visualizing rhythm variance
/// across a chapter or manuscript (Short = Teal, Balanced = Indigo, Hard = Amber, Very Hard = Coral).
/// </summary>
public sealed class PacingChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<SentenceLengthPoint>?> PointsProperty =
        AvaloniaProperty.Register<PacingChartControl, IReadOnlyList<SentenceLengthPoint>?>(nameof(Points));

    static PacingChartControl()
    {
        AffectsRender<PacingChartControl>(PointsProperty);
    }

    public IReadOnlyList<SentenceLengthPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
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
        var padX = 12.0;
        var padY = 14.0;
        var plotW = Math.Max(20, w - padX * 2);
        var plotH = Math.Max(20, h - padY * 2 - 14);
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

        for (var i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var bh = Math.Max(3, (p.WordCount / (double)maxWords) * plotH);
            var bx = padX + i * barStep + (barStep - barW) / 2;
            var by = padY + plotH - bh;
            var brush = p.IsVeryHard ? coral : p.IsHard ? amber : p.WordCount <= 10 ? teal : indigo;
            context.DrawRectangle(brush, null, new Rect(bx, by, barW, bh), 2, 2);
        }

        var legend = new FormattedText("Sentence Pacing (Words/Sentence) · Teal ≤10 · Indigo 11–24 · Amber 25–34 · Red 35+",
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9.5,
            new SolidColorBrush(Color.FromRgb(148, 163, 184)));
        context.DrawText(legend, new Point(padX, h - 14));
    }
}
