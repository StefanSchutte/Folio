using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Folio.UI.Controls;

/// <summary>
/// Renders a 24x24 stroke-based vector icon with crisp scaling and optional color/thickness.
/// </summary>
public sealed class FolioIcon : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<FolioIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<FolioIcon, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<FolioIcon, double>(nameof(StrokeThickness), 1.85);

    public static readonly StyledProperty<double> SizeProperty =
        AvaloniaProperty.Register<FolioIcon, double>(nameof(Size), 15.0);

    static FolioIcon()
    {
        AffectsRender<FolioIcon>(DataProperty, StrokeProperty, StrokeThicknessProperty, TextBlock.ForegroundProperty);
        AffectsMeasure<FolioIcon>(SizeProperty);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var s = Size;
        return new Size(s, s);
    }

    public override void Render(DrawingContext context)
    {
        if (Data is null)
            return;

        var brush = Stroke ?? GetValue(TextBlock.ForegroundProperty);
        if (brush is null)
            return;

        var scale = Math.Min(Bounds.Width, Bounds.Height) / 24.0;
        if (scale <= 0)
            return;

        var offsetX = (Bounds.Width - 24.0 * scale) / 2.0;
        var offsetY = (Bounds.Height - 24.0 * scale) / 2.0;
        var pen = new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            context.DrawGeometry(null, pen, Data);
        }
    }
}
