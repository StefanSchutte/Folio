using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Interactive MS Word-style horizontal page ruler displaying active margins and inch ticks.
/// </summary>
public sealed class WriterRulerControl : Control
{
    public static readonly StyledProperty<double> PageWidthProperty =
        AvaloniaProperty.Register<WriterRulerControl, double>(nameof(PageWidth), 794.0);

    public static readonly StyledProperty<double> MarginPixelsProperty =
        AvaloniaProperty.Register<WriterRulerControl, double>(nameof(MarginPixels), 75.0);

    static WriterRulerControl()
    {
        AffectsRender<WriterRulerControl>(PageWidthProperty, MarginPixelsProperty);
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
        var labelBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
        var tf = new Typeface("Segoe UI");

        var m = Math.Clamp(MarginPixels, 12, w * 0.35);
        context.FillRectangle(marginBg, new Rect(0, 0, w, h));
        context.FillRectangle(activeBg, new Rect(m, 0, Math.Max(0, w - 2 * m), h));

        // 96 px = 1 inch ticks from left margin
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

        // Left & right margin triangle markers
        context.FillRectangle(accentBrush, new Rect(m - 3, h - 5, 6, 5));
        context.FillRectangle(accentBrush, new Rect(w - m - 3, h - 5, 6, 5));
    }
}
