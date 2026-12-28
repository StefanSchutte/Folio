using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Folio.Sheets.UI.Controls;

public enum SheetChartKind
{
    Bar,
    StackedBar,
    Line,
    Area,
    Scatter,
    Pie
}

public sealed record SheetChartSeries(string Name, IReadOnlyList<double> Values, Color Color);

public sealed record SheetChartData(
    string Title,
    IReadOnlyList<string> Labels,
    IReadOnlyList<SheetChartSeries> Series);

public sealed class SheetChartControl : Control
{
    public static readonly StyledProperty<SheetChartData?> DataProperty =
        AvaloniaProperty.Register<SheetChartControl, SheetChartData?>(nameof(Data));

    public static readonly StyledProperty<SheetChartKind> ChartKindProperty =
        AvaloniaProperty.Register<SheetChartControl, SheetChartKind>(nameof(ChartKind), SheetChartKind.Bar);

    public static readonly StyledProperty<IBrush?> TextBrushProperty =
        AvaloniaProperty.Register<SheetChartControl, IBrush?>(nameof(TextBrush));

    public static readonly StyledProperty<IBrush?> MutedBrushProperty =
        AvaloniaProperty.Register<SheetChartControl, IBrush?>(nameof(MutedBrush));

    public static readonly StyledProperty<IBrush?> GridBrushProperty =
        AvaloniaProperty.Register<SheetChartControl, IBrush?>(nameof(GridBrush));

    private static readonly Color[] Palette =
    [
        Color.Parse("#4F8CFF"),
        Color.Parse("#34D399"),
        Color.Parse("#F59E0B"),
        Color.Parse("#A78BFA"),
        Color.Parse("#F87171"),
        Color.Parse("#2DD4BF")
    ];

    static SheetChartControl()
    {
        AffectsRender<SheetChartControl>(DataProperty, ChartKindProperty, TextBrushProperty, MutedBrushProperty, GridBrushProperty);
    }

    public SheetChartData? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public SheetChartKind ChartKind { get => GetValue(ChartKindProperty); set => SetValue(ChartKindProperty, value); }
    public IBrush? TextBrush { get => GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public IBrush? MutedBrush { get => GetValue(MutedBrushProperty); set => SetValue(MutedBrushProperty, value); }
    public IBrush? GridBrush { get => GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    public override void Render(DrawingContext context)
    {
        var ctx = context;
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 80 || h < 80) return;

        var textBrush = TextBrush ?? Brushes.White;
        var mutedBrush = MutedBrush ?? Brushes.Gray;
        var gridPen = new Pen(GridBrush ?? new SolidColorBrush(Color.Parse("#22FFFFFF")), 0.8);
        var data = Data;

        if (data is null || data.Labels.Count == 0 || data.Series.Count == 0)
        {
            var empty = new FormattedText("Select numeric cells to chart", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11.5, mutedBrush);
            ctx.DrawText(empty, new Point((w - empty.Width) / 2, (h - empty.Height) / 2));
            return;
        }

        // Legend row at top
        var lx = 12.0;
        const double ly = 8.0;
        if (ChartKind == SheetChartKind.Pie)
        {
            for (var i = 0; i < data.Labels.Count && i < 6; i++)
            {
                var col = Palette[i % Palette.Length];
                ctx.DrawRectangle(new SolidColorBrush(col), null, new Rect(lx, ly + 3, 8, 8), 2, 2);
                var lbl = new FormattedText(Truncate(data.Labels[i], 10), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, mutedBrush);
                ctx.DrawText(lbl, new Point(lx + 11, ly));
                lx += lbl.Width + 20;
                if (lx > w - 40) break;
            }
        }
        else
        {
            foreach (var s in data.Series)
            {
                ctx.DrawRectangle(new SolidColorBrush(s.Color), null, new Rect(lx, ly + 3, 8, 8), 2, 2);
                var lbl = new FormattedText(Truncate(s.Name, 12), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, mutedBrush);
                ctx.DrawText(lbl, new Point(lx + 11, ly));
                lx += lbl.Width + 20;
                if (lx > w - 40) break;
            }
        }

        var plot = new Rect(42, 30, Math.Max(20, w - 56), Math.Max(20, h - 62));

        if (ChartKind == SheetChartKind.Pie)
        {
            DrawPie(ctx, data, plot, textBrush);
            return;
        }

        var allVals = data.Series.SelectMany(s => s.Values).ToList();
        if (allVals.Count == 0) return;
        var maxVal = ChartKind == SheetChartKind.StackedBar
            ? Math.Max(1.0, Enumerable.Range(0, data.Labels.Count).Max(i => data.Series.Sum(s => i < s.Values.Count ? Math.Max(0, s.Values[i]) : 0)))
            : Math.Max(1.0, allVals.Max());
        var minVal = ChartKind == SheetChartKind.StackedBar ? 0.0 : Math.Min(0.0, allVals.Min());
        var span = Math.Max(1e-6, maxVal - minVal);

        // 4 horizontal gridlines
        for (var i = 0; i <= 4; i++)
        {
            var frac = i / 4.0;
            var y = plot.Bottom - frac * plot.Height;
            ctx.DrawLine(gridPen, new Point(plot.X, y), new Point(plot.Right, y));
            var v = minVal + frac * span;
            var lbl = new FormattedText(FormatAxis(v), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 9.5, mutedBrush);
            ctx.DrawText(lbl, new Point(plot.X - lbl.Width - 6, y - lbl.Height / 2));
        }

        var count = data.Labels.Count;
        var groupW = plot.Width / count;

        if (ChartKind == SheetChartKind.StackedBar)
        {
            var barW = Math.Max(6, groupW - 14);
            for (var i = 0; i < count; i++)
            {
                var gx = plot.X + i * groupW + (groupW - barW) / 2;
                double acc = 0;
                for (var s = 0; s < data.Series.Count; s++)
                {
                    var val = i < data.Series[s].Values.Count ? Math.Max(0, data.Series[s].Values[i]) : 0;
                    var yBot = plot.Bottom - ((acc - minVal) / span) * plot.Height;
                    acc += val;
                    var yTop = plot.Bottom - ((acc - minVal) / span) * plot.Height;
                    var bh = Math.Max(1, yBot - yTop);
                    ctx.DrawRectangle(new SolidColorBrush(data.Series[s].Color), null, new Rect(gx, yTop, barW, bh), 1, 1);
                }
            }
        }
        else if (ChartKind == SheetChartKind.Bar)
        {
            var sCount = data.Series.Count;
            var barGap = 2.0;
            var innerW = Math.Max(6, groupW - 10);
            var barW = Math.Max(3, (innerW - barGap * (sCount - 1)) / sCount);
            var zeroY = plot.Bottom - ((0 - minVal) / span) * plot.Height;

            for (var i = 0; i < count; i++)
            {
                var gx = plot.X + i * groupW + (groupW - innerW) / 2;
                for (var s = 0; s < sCount; s++)
                {
                    var val = i < data.Series[s].Values.Count ? data.Series[s].Values[i] : 0;
                    var vy = plot.Bottom - ((val - minVal) / span) * plot.Height;
                    var top = Math.Min(zeroY, vy);
                    var bh = Math.Max(1.5, Math.Abs(vy - zeroY));
                    ctx.DrawRectangle(new SolidColorBrush(data.Series[s].Color), null, new Rect(gx + s * (barW + barGap), top, barW, bh), 2, 2);
                }
            }
        }
        else if (ChartKind == SheetChartKind.Area)
        {
            var zeroY = plot.Bottom - ((0 - minVal) / span) * plot.Height;
            foreach (var series in data.Series)
            {
                if (series.Values.Count < 2) continue;
                var areaGeo = new StreamGeometry();
                var pen = new Pen(new SolidColorBrush(series.Color), 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                using (var gc = areaGeo.Open())
                {
                    var firstX = plot.X + groupW / 2;
                    gc.BeginFigure(new Point(firstX, zeroY), true);
                    for (var i = 0; i < series.Values.Count; i++)
                    {
                        var px = plot.X + i * groupW + groupW / 2;
                        var py = plot.Bottom - ((series.Values[i] - minVal) / span) * plot.Height;
                        gc.LineTo(new Point(px, py));
                    }
                    var lastX = plot.X + (series.Values.Count - 1) * groupW + groupW / 2;
                    gc.LineTo(new Point(lastX, zeroY));
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(new SolidColorBrush(Color.FromArgb(65, series.Color.R, series.Color.G, series.Color.B)), null, areaGeo);
                Point? prev = null;
                for (var i = 0; i < series.Values.Count; i++)
                {
                    var pt = new Point(plot.X + i * groupW + groupW / 2, plot.Bottom - ((series.Values[i] - minVal) / span) * plot.Height);
                    if (prev is { } p) ctx.DrawLine(pen, p, pt);
                    prev = pt;
                }
            }
        }
        else if (ChartKind == SheetChartKind.Scatter)
        {
            foreach (var series in data.Series)
            {
                var fill = new SolidColorBrush(series.Color);
                var outline = new Pen(Brushes.White, 1.0);
                for (var i = 0; i < series.Values.Count; i++)
                {
                    var px = plot.X + i * groupW + groupW / 2;
                    var py = plot.Bottom - ((series.Values[i] - minVal) / span) * plot.Height;
                    ctx.DrawEllipse(fill, outline, new Point(px, py), 4.5, 4.5);
                }
            }
        }
        else // Line
        {
            foreach (var series in data.Series)
            {
                if (series.Values.Count == 0) continue;
                var pen = new Pen(new SolidColorBrush(series.Color), 2.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                var brush = new SolidColorBrush(series.Color);
                Point? prev = null;
                for (var i = 0; i < series.Values.Count; i++)
                {
                    var px = plot.X + i * groupW + groupW / 2;
                    var py = plot.Bottom - ((series.Values[i] - minVal) / span) * plot.Height;
                    var pt = new Point(px, py);
                    if (prev is { } p) ctx.DrawLine(pen, p, pt);
                    ctx.DrawEllipse(brush, null, pt, 3.0, 3.0);
                    prev = pt;
                }
            }
        }

        // X-axis labels
        var step = Math.Max(1, (int)Math.Ceiling(count / Math.Max(1.0, plot.Width / 52.0)));
        for (var i = 0; i < count; i += step)
        {
            var lbl = new FormattedText(Truncate(data.Labels[i], 9), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 9.5, mutedBrush);
            var lxPos = plot.X + i * groupW + groupW / 2 - lbl.Width / 2;
            var maxX = Math.Max(4.0, w - lbl.Width - 4);
            ctx.DrawText(lbl, new Point(Math.Clamp(lxPos, 4, maxX), plot.Bottom + 6));
        }
    }

    private static void DrawPie(DrawingContext ctx, SheetChartData data, Rect plot, IBrush textBrush)
    {
        var vals = data.Series[0].Values.Select(v => Math.Max(0, v)).ToList();
        var total = vals.Sum();
        if (total <= 0) return;

        var cx = plot.X + plot.Width / 2;
        var cy = plot.Y + plot.Height / 2 + 4;
        var radius = Math.Min(plot.Width, plot.Height) * 0.44;
        var angle = -Math.PI / 2;

        for (var i = 0; i < vals.Count; i++)
        {
            var sweep = (vals[i] / total) * Math.PI * 2;
            if (sweep < 0.005) continue;
            if (sweep >= Math.PI * 2 - 0.001)
            {
                ctx.DrawEllipse(new SolidColorBrush(Palette[i % Palette.Length]), null, new Point(cx, cy), radius, radius);
                break;
            }
            var x1 = cx + radius * Math.Cos(angle);
            var y1 = cy + radius * Math.Sin(angle);
            var x2 = cx + radius * Math.Cos(angle + sweep);
            var y2 = cy + radius * Math.Sin(angle + sweep);
            var largeArc = sweep > Math.PI;

            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(cx, cy), true);
                g.LineTo(new Point(x1, y1));
                g.ArcTo(new Point(x2, y2), new Size(radius, radius), 0, largeArc, SweepDirection.Clockwise);
                g.EndFigure(true);
            }
            ctx.DrawGeometry(new SolidColorBrush(Palette[i % Palette.Length]), null, geo);
            angle += sweep;
        }

        // Donut cutout label for total
        var innerR = radius * 0.52;
        ctx.DrawEllipse(new SolidColorBrush(Color.Parse("#CC111317")), null, new Point(cx, cy), innerR, innerR);
        var totText = new FormattedText(FormatAxis(total), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 12, textBrush);
        ctx.DrawText(totText, new Point(cx - totText.Width / 2, cy - totText.Height / 2));
    }

    private static string FormatAxis(double v) => Math.Abs(v) >= 1000
        ? string.Create(CultureInfo.InvariantCulture, $"{v / 1000.0:0.#}k")
        : string.Create(CultureInfo.InvariantCulture, $"{v:0.##}");

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
