using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using Folio.Photos.Core.Models;

namespace Folio.Photos.UI.Controls;

public sealed class PhotoCanvasControl : Control, ICustomHitTest
{
    public static readonly StyledProperty<Bitmap?> ImageProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, Bitmap?>(nameof(Image));

    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, double>(nameof(Zoom), 1.0);

    public static readonly StyledProperty<bool> IsCropModeProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, bool>(nameof(IsCropMode));

    public static readonly StyledProperty<PhotoCropRect?> CropRectProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, PhotoCropRect?>(nameof(CropRect));

    public static readonly StyledProperty<double?> CropAspectRatioProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, double?>(nameof(CropAspectRatio));

    public static readonly StyledProperty<bool> IsCompareModeProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, bool>(nameof(IsCompareMode));

    public static readonly StyledProperty<Bitmap?> OriginalImageProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, Bitmap?>(nameof(OriginalImage));

    private static readonly IBrush CheckerA = new SolidColorBrush(Color.Parse("#1C2029"));
    private static readonly IBrush CheckerB = new SolidColorBrush(Color.Parse("#252A36"));
    private static readonly IBrush DimMask = new SolidColorBrush(Color.Parse("#99000000"));
    private static readonly IPen CropBorderPen = new Pen(Brushes.White, 1.6);
    private static readonly IPen CropGridPen = new Pen(new SolidColorBrush(Color.Parse("#66FFFFFF")), 0.8);
    private static readonly IPen ImageBorderPen = new Pen(new SolidColorBrush(Color.Parse("#44FFFFFF")), 1.0);

    private Point _panOffset;
    private bool _hasFittedInitial;
    private bool _isPanning;
    private Point _panStartPointer;
    private Point _panStartOffset;

    private bool _isDraggingCrop;
    private Point _cropStartNorm;
    private bool _isDraggingCompare;
    private double _comparePos = 0.5;

    static PhotoCanvasControl()
    {
        AffectsRender<PhotoCanvasControl>(ImageProperty, ZoomProperty, IsCropModeProperty, CropRectProperty, CropAspectRatioProperty, IsCompareModeProperty, OriginalImageProperty);
        ImageProperty.Changed.AddClassHandler<PhotoCanvasControl>((c, e) =>
        {
            if (e.OldValue is Bitmap oldBmp && e.NewValue is Bitmap newBmp &&
                (oldBmp.PixelSize.Width != newBmp.PixelSize.Width || oldBmp.PixelSize.Height != newBmp.PixelSize.Height))
            {
                c._hasFittedInitial = false;
            }
            if (!c._hasFittedInitial && c.Bounds.Width > 20 && c.Bounds.Height > 20 && c.Image is not null)
                c.FitToViewport();
            c.InvalidateVisual();
        });
        IsCropModeProperty.Changed.AddClassHandler<PhotoCanvasControl>((c, _) =>
        {
            c.Cursor = c.IsCropMode ? new Cursor(StandardCursorType.Cross) : new Cursor(StandardCursorType.Hand);
        });
    }

    public PhotoCanvasControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public Bitmap? Image
    {
        get => GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, Math.Clamp(value, 0.1, 8.0));
    }

    public bool IsCropMode
    {
        get => GetValue(IsCropModeProperty);
        set => SetValue(IsCropModeProperty, value);
    }

    public PhotoCropRect? CropRect
    {
        get => GetValue(CropRectProperty);
        set => SetValue(CropRectProperty, value);
    }

    public double? CropAspectRatio
    {
        get => GetValue(CropAspectRatioProperty);
        set => SetValue(CropAspectRatioProperty, value);
    }

    public bool IsCompareMode
    {
        get => GetValue(IsCompareModeProperty);
        set => SetValue(IsCompareModeProperty, value);
    }

    public Bitmap? OriginalImage
    {
        get => GetValue(OriginalImageProperty);
        set => SetValue(OriginalImageProperty, value);
    }

    public event EventHandler<double>? ZoomChangedByUser;
    public event EventHandler<PhotoCropRect>? CropRectChanged;

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_hasFittedInitial && Image is not null && e.NewSize.Width > 20 && e.NewSize.Height > 20)
            FitToViewport();
    }

    public void FitToViewport()
    {
        if (Image is null || Bounds.Width <= 40 || Bounds.Height <= 40) return;
        const double pad = 48.0;
        var sx = (Bounds.Width - pad * 2) / Image.PixelSize.Width;
        var sy = (Bounds.Height - pad * 2) / Image.PixelSize.Height;
        var fit = Math.Clamp(Math.Min(sx, sy), 0.1, 4.0);
        Zoom = fit;
        _panOffset = default;
        _hasFittedInitial = true;
        ZoomChangedByUser?.Invoke(this, fit);
        InvalidateVisual();
    }

    public void ZoomToActual()
    {
        Zoom = 1.0;
        _panOffset = default;
        ZoomChangedByUser?.Invoke(this, 1.0);
        InvalidateVisual();
    }

    public void ZoomBy(double factor)
    {
        var next = Math.Clamp(Zoom * factor, 0.1, 8.0);
        Zoom = next;
        ZoomChangedByUser?.Invoke(this, next);
        InvalidateVisual();
    }

    private Rect GetImageRect()
    {
        if (Image is null) return default;
        var dw = Image.PixelSize.Width * Zoom;
        var dh = Image.PixelSize.Height * Zoom;
        var x = (Bounds.Width - dw) / 2.0 + _panOffset.X;
        var y = (Bounds.Height - dh) / 2.0 + _panOffset.Y;
        return new Rect(x, y, dw, dh);
    }

    public override void Render(DrawingContext context)
    {
        var img = Image;
        if (img is null) return;

        var dest = GetImageRect();
        if (dest.Width <= 0 || dest.Height <= 0) return;

        // Transparency checkerboard clipped to image bounds
        using (context.PushClip(dest))
        {
            const double tile = 12.0;
            context.DrawRectangle(CheckerA, null, dest);
            var startCol = (int)Math.Floor(dest.X / tile);
            var endCol = (int)Math.Ceiling(dest.Right / tile);
            var startRow = (int)Math.Floor(dest.Y / tile);
            var endRow = (int)Math.Ceiling(dest.Bottom / tile);
            // Avoid slow dense loops on huge zoom; skip if > 3000 tiles
            if ((endCol - startCol) * (endRow - startRow) <= 3000)
            {
                for (var r = startRow; r < endRow; r++)
                {
                    for (var c = startCol; c < endCol; c++)
                    {
                        if (((r + c) & 1) == 0)
                            context.DrawRectangle(CheckerB, null, new Rect(c * tile, r * tile, tile, tile));
                    }
                }
            }
        }

        var interp = Zoom >= 4.0 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = interp }))
        {
            context.DrawImage(img, new Rect(0, 0, img.PixelSize.Width, img.PixelSize.Height), dest);

            if (IsCompareMode && OriginalImage is { } orig && !IsCropMode)
            {
                var splitX = dest.X + dest.Width * _comparePos;
                using (context.PushClip(new Rect(dest.X, dest.Y, Math.Max(0, splitX - dest.X), dest.Height)))
                {
                    context.DrawImage(orig, new Rect(0, 0, orig.PixelSize.Width, orig.PixelSize.Height), dest);
                }
                context.DrawLine(new Pen(Brushes.White, 2.0), new Point(splitX, dest.Y), new Point(splitX, dest.Bottom));
                context.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.Parse("#66000000")), 1.2), new Point(splitX, dest.Y + dest.Height / 2), 9, 9);
                DrawCompareBadge(context, "BEFORE", dest.X + 10, dest.Y + 10);
                DrawCompareBadge(context, "AFTER", dest.Right - 58, dest.Y + 10);
            }
        }

        context.DrawRectangle(null, ImageBorderPen, dest);

        if (IsCropMode && CropRect is { IsValid: true } crop)
        {
            var cr = new Rect(
                dest.X + crop.X * dest.Width,
                dest.Y + crop.Y * dest.Height,
                crop.Width * dest.Width,
                crop.Height * dest.Height);

            // Dimmed surround
            context.DrawRectangle(DimMask, null, new Rect(dest.X, dest.Y, dest.Width, Math.Max(0, cr.Y - dest.Y)));
            context.DrawRectangle(DimMask, null, new Rect(dest.X, cr.Bottom, dest.Width, Math.Max(0, dest.Bottom - cr.Bottom)));
            context.DrawRectangle(DimMask, null, new Rect(dest.X, cr.Y, Math.Max(0, cr.X - dest.X), cr.Height));
            context.DrawRectangle(DimMask, null, new Rect(cr.Right, cr.Y, Math.Max(0, dest.Right - cr.Right), cr.Height));

            // Rule of thirds
            context.DrawLine(CropGridPen, new Point(cr.X + cr.Width / 3, cr.Y), new Point(cr.X + cr.Width / 3, cr.Bottom));
            context.DrawLine(CropGridPen, new Point(cr.X + 2 * cr.Width / 3, cr.Y), new Point(cr.X + 2 * cr.Width / 3, cr.Bottom));
            context.DrawLine(CropGridPen, new Point(cr.X, cr.Y + cr.Height / 3), new Point(cr.Right, cr.Y + cr.Height / 3));
            context.DrawLine(CropGridPen, new Point(cr.X, cr.Y + 2 * cr.Height / 3), new Point(cr.Right, cr.Y + 2 * cr.Height / 3));

            // Border & corner handles
            context.DrawRectangle(null, CropBorderPen, cr);
            const double hs = 7.0;
            context.DrawRectangle(Brushes.White, null, new Rect(cr.X - hs / 2, cr.Y - hs / 2, hs, hs));
            context.DrawRectangle(Brushes.White, null, new Rect(cr.Right - hs / 2, cr.Y - hs / 2, hs, hs));
            context.DrawRectangle(Brushes.White, null, new Rect(cr.X - hs / 2, cr.Bottom - hs / 2, hs, hs));
            context.DrawRectangle(Brushes.White, null, new Rect(cr.Right - hs / 2, cr.Bottom - hs / 2, hs, hs));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Image is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(this);

        if (IsCropMode)
        {
            var dest = GetImageRect();
            if (dest.Width <= 0 || dest.Height <= 0) return;
            _cropStartNorm = new Point(
                Math.Clamp((pos.X - dest.X) / dest.Width, 0, 1),
                Math.Clamp((pos.Y - dest.Y) / dest.Height, 0, 1));
            _isDraggingCrop = true;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (IsCompareMode && OriginalImage is not null)
        {
            var dest = GetImageRect();
            var splitX = dest.X + dest.Width * _comparePos;
            if (Math.Abs(pos.X - splitX) <= 18 && pos.Y >= dest.Y && pos.Y <= dest.Bottom)
            {
                _isDraggingCompare = true;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
        }

        _isPanning = true;
        _panStartPointer = pos;
        _panStartOffset = _panOffset;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        if (_isDraggingCompare)
        {
            var dest = GetImageRect();
            if (dest.Width > 0)
            {
                _comparePos = Math.Clamp((pos.X - dest.X) / dest.Width, 0.02, 0.98);
                InvalidateVisual();
            }
            e.Handled = true;
            return;
        }

        if (_isDraggingCrop)
        {
            var dest = GetImageRect();
            if (dest.Width <= 0 || dest.Height <= 0) return;
            var nx = Math.Clamp((pos.X - dest.X) / dest.Width, 0, 1);
            var ny = Math.Clamp((pos.Y - dest.Y) / dest.Height, 0, 1);
            if (CropAspectRatio is { } ratio && ratio > 0 && Image is not null)
            {
                var imgAspect = Image.PixelSize.Width / (double)Image.PixelSize.Height;
                var dx = nx - _cropStartNorm.X;
                var signY = ny >= _cropStartNorm.Y ? 1.0 : -1.0;
                var targetNormH = Math.Abs(dx) * imgAspect / ratio;
                ny = Math.Clamp(_cropStartNorm.Y + signY * targetNormH, 0, 1);
            }
            var rect = PhotoCropRect.FromPoints(_cropStartNorm.X, _cropStartNorm.Y, nx, ny);
            CropRect = rect;
            CropRectChanged?.Invoke(this, rect);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isPanning)
        {
            _panOffset = new Point(
                _panStartOffset.X + (pos.X - _panStartPointer.X),
                _panStartOffset.Y + (pos.Y - _panStartPointer.Y));
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDraggingCrop || _isPanning || _isDraggingCompare)
        {
            _isDraggingCrop = false;
            _isPanning = false;
            _isDraggingCompare = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Image is null) return;
        var factor = e.Delta.Y > 0 ? 1.15 : 1.0 / 1.15;
        var prevZoom = Zoom;
        var nextZoom = Math.Clamp(prevZoom * factor, 0.1, 8.0);
        if (Math.Abs(nextZoom - prevZoom) < 1e-4) return;

        var pointer = e.GetPosition(this);
        var center = new Point(Bounds.Width / 2.0 + _panOffset.X, Bounds.Height / 2.0 + _panOffset.Y);
        var ratio = nextZoom / prevZoom;
        _panOffset = new Point(
            _panOffset.X - (pointer.X - center.X) * (ratio - 1.0),
            _panOffset.Y - (pointer.Y - center.Y) * (ratio - 1.0));
        Zoom = nextZoom;
        ZoomChangedByUser?.Invoke(this, nextZoom);
        InvalidateVisual();
        e.Handled = true;
    }

    private static void DrawCompareBadge(DrawingContext ctx, string label, double x, double y)
    {
        var ft = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Bold), 9.5, Brushes.White);
        ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#AA0F172A")), null, new Rect(x, y, ft.Width + 10, ft.Height + 5), 4, 4);
        ctx.DrawText(ft, new Point(x + 5, y + 2.5));
    }
}
