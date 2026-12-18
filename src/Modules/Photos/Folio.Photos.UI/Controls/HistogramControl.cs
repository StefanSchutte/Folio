using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Folio.Photos.Core.Models;

namespace Folio.Photos.UI.Controls;

public sealed class HistogramControl : Control
{
    public static readonly StyledProperty<PhotoHistogram?> HistogramProperty =
        AvaloniaProperty.Register<HistogramControl, PhotoHistogram?>(nameof(Histogram));

    private static readonly IBrush RedFill = new SolidColorBrush(Color.Parse("#55EF4444"));
    private static readonly IBrush GreenFill = new SolidColorBrush(Color.Parse("#5522C55E"));
    private static readonly IBrush BlueFill = new SolidColorBrush(Color.Parse("#553B82F6"));
    private static readonly IPen LumaPen = new Pen(new SolidColorBrush(Color.Parse("#CCE2E8F0")), 1.2);
    private static readonly IBrush BgBrush = new SolidColorBrush(Color.Parse("#0B0E14"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.Parse("#22FFFFFF")), 0.7);

    static HistogramControl()
    {
        AffectsRender<HistogramControl>(HistogramProperty);
    }

    public PhotoHistogram? Histogram
    {
        get => GetValue(HistogramProperty);
        set => SetValue(HistogramProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        context.DrawRectangle(BgBrush, null, new Rect(0, 0, w, h), 5, 5);
        for (var i = 1; i <= 3; i++)
        {
            var gx = w * i / 4.0;
            context.DrawLine(GridPen, new Point(gx, 0), new Point(gx, h));
        }

        var hist = Histogram;
        if (hist is null || hist.Red.Length < 2) return;

        DrawChannel(context, hist.Red, RedFill, null, w, h);
        DrawChannel(context, hist.Green, GreenFill, null, w, h);
        DrawChannel(context, hist.Blue, BlueFill, null, w, h);
        DrawChannel(context, hist.Luminance, null, LumaPen, w, h);
    }

    private static void DrawChannel(DrawingContext ctx, float[] bins, IBrush? fill, IPen? stroke, double w, double h)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            var step = w / (bins.Length - 1);
            var padTop = 5.0;
            var usableH = h - padTop;
            if (fill is not null)
            {
                g.BeginFigure(new Point(0, h), true);
                for (var i = 0; i < bins.Length; i++)
                    g.LineTo(new Point(i * step, h - Math.Clamp(bins[i], 0, 1) * usableH));
                g.LineTo(new Point(w, h));
                g.EndFigure(true);
            }
            else
            {
                g.BeginFigure(new Point(0, h - Math.Clamp(bins[0], 0, 1) * usableH), false);
                for (var i = 1; i < bins.Length; i++)
                    g.LineTo(new Point(i * step, h - Math.Clamp(bins[i], 0, 1) * usableH));
                g.EndFigure(false);
            }
        }
        ctx.DrawGeometry(fill, stroke, geo);
    }
}
