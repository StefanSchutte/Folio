using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;

namespace Folio.Diff.UI.Controls;

/// <summary>
/// Interactive horizontal Slider-Wipe comparison control overlaying Left and Right images pixel-for-pixel.
/// Drag anywhere horizontally (or bind <see cref="WipePercent"/>) to reveal Left vs. Right across the split line.
/// </summary>
public sealed class ImageWipeCompareControl : Control, ICustomHitTest
{
    public static readonly StyledProperty<Bitmap?> LeftImageProperty =
        AvaloniaProperty.Register<ImageWipeCompareControl, Bitmap?>(nameof(LeftImage));

    public static readonly StyledProperty<Bitmap?> RightImageProperty =
        AvaloniaProperty.Register<ImageWipeCompareControl, Bitmap?>(nameof(RightImage));

    public static readonly StyledProperty<double> WipePercentProperty =
        AvaloniaProperty.Register<ImageWipeCompareControl, double>(nameof(WipePercent), 50.0, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    private static readonly IPen DividerPen = new Pen(Brushes.White, 2.0);
    private static readonly IBrush HandleBg = new SolidColorBrush(Color.Parse("#0F172A"));
    private static readonly IPen HandleBorder = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 2.0);
    private bool _dragging;

    static ImageWipeCompareControl()
    {
        AffectsRender<ImageWipeCompareControl>(LeftImageProperty, RightImageProperty, WipePercentProperty);
    }

    public ImageWipeCompareControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    public Bitmap? LeftImage { get => GetValue(LeftImageProperty); set => SetValue(LeftImageProperty, value); }
    public Bitmap? RightImage { get => GetValue(RightImageProperty); set => SetValue(RightImageProperty, value); }
    public double WipePercent { get => GetValue(WipePercentProperty); set => SetValue(WipePercentProperty, Math.Clamp(value, 0, 100)); }

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    private Rect ComputeFitRect(Bitmap bmp)
    {
        var bw = Bounds.Width;
        var bh = Bounds.Height;
        if (bw <= 4 || bh <= 4 || bmp.PixelSize.Width <= 0 || bmp.PixelSize.Height <= 0)
            return default;
        var scale = Math.Min(bw / bmp.PixelSize.Width, bh / bmp.PixelSize.Height);
        var dw = bmp.PixelSize.Width * scale;
        var dh = bmp.PixelSize.Height * scale;
        return new Rect((bw - dw) / 2.0, (bh - dh) / 2.0, dw, dh);
    }

    public override void Render(DrawingContext context)
    {
        var left = LeftImage;
        var right = RightImage;
        var refBmp = left ?? right;
        if (refBmp is null) return;

        var dest = ComputeFitRect(refBmp);
        if (dest.Width <= 0 || dest.Height <= 0) return;

        var splitX = dest.X + dest.Width * (Math.Clamp(WipePercent, 0, 100) / 100.0);

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            if (right is not null)
                context.DrawImage(right, new Rect(0, 0, right.PixelSize.Width, right.PixelSize.Height), dest);

            if (left is not null)
            {
                using (context.PushClip(new Rect(dest.X, dest.Y, Math.Max(0, splitX - dest.X), dest.Height)))
                    context.DrawImage(left, new Rect(0, 0, left.PixelSize.Width, left.PixelSize.Height), dest);
            }
        }

        context.DrawLine(DividerPen, new Point(splitX, dest.Y), new Point(splitX, dest.Bottom));
        var cy = dest.Y + dest.Height / 2.0;
        context.DrawEllipse(HandleBg, HandleBorder, new Point(splitX, cy), 12, 12);
        var arrows = new FormattedText("↔", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 12, Brushes.White);
        context.DrawText(arrows, new Point(splitX - arrows.Width / 2, cy - arrows.Height / 2));

        DrawBadge(context, "LEFT", dest.X + 10, dest.Y + 10);
        DrawBadge(context, "RIGHT", dest.Right - 54, dest.Y + 10);
    }

    private static void DrawBadge(DrawingContext ctx, string label, double x, double y)
    {
        var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 9.5, Brushes.White);
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#B00F172A")), null, new Rect(x, y, ft.Width + 10, ft.Height + 4), 4, 4);
        ctx.DrawText(ft, new Point(x + 5, y + 2));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        UpdateFromPointer(e.GetPosition(this));
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging) return;
        UpdateFromPointer(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void UpdateFromPointer(Point p)
    {
        var refBmp = LeftImage ?? RightImage;
        if (refBmp is null) return;
        var dest = ComputeFitRect(refBmp);
        if (dest.Width <= 1) return;
        WipePercent = Math.Round(Math.Clamp((p.X - dest.X) / dest.Width * 100.0, 0, 100), 1);
        InvalidateVisual();
    }
}
