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

    public static readonly StyledProperty<string> ActiveMarkupToolProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, string>(nameof(ActiveMarkupTool), "None");

    public static readonly StyledProperty<string> MarkupColorHexProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, string>(nameof(MarkupColorHex), "#EF4444");

    public static readonly StyledProperty<IReadOnlyList<PhotoMarkupItem>?> MarkupsProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, IReadOnlyList<PhotoMarkupItem>?>(nameof(Markups));

    public static readonly StyledProperty<string?> SelectedMarkupIdProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, string?>(nameof(SelectedMarkupId));

    public static readonly StyledProperty<PhotoCropRect?> ActiveCropRectProperty =
        AvaloniaProperty.Register<PhotoCanvasControl, PhotoCropRect?>(nameof(ActiveCropRect));

    private static readonly IBrush CheckerA = new SolidColorBrush(Color.Parse("#1C2029"));
    private static readonly IBrush CheckerB = new SolidColorBrush(Color.Parse("#252A36"));
    private static readonly IBrush DimMask = new SolidColorBrush(Color.Parse("#99000000"));
    private static readonly IPen CropBorderPen = new Pen(Brushes.White, 1.6);
    private static readonly IPen CropGridPen = new Pen(new SolidColorBrush(Color.Parse("#66FFFFFF")), 0.8);
    private static readonly IPen ImageBorderPen = new Pen(new SolidColorBrush(Color.Parse("#44FFFFFF")), 1.0);

    private enum CropDragMode { None, NewBox, Move, NW, N, NE, E, SE, S, SW, W }

    private Point _panOffset;
    private bool _hasFittedInitial;
    private bool _isPanning;
    private Point _panStartPointer;
    private Point _panStartOffset;

    private bool _isDraggingCrop;
    private CropDragMode _cropDragMode;
    private PhotoCropRect _cropStartRect;
    private Point _cropStartNorm;
    private bool _isDraggingMarkup;
    private Point _markupStartNorm;
    private Point _markupCurrentNorm;
    private bool _isDraggingCompare;
    private double _comparePos = 0.5;

    static PhotoCanvasControl()
    {
        AffectsRender<PhotoCanvasControl>(ImageProperty, ZoomProperty, IsCropModeProperty, CropRectProperty, CropAspectRatioProperty, IsCompareModeProperty, OriginalImageProperty, ActiveMarkupToolProperty, MarkupColorHexProperty, MarkupsProperty, SelectedMarkupIdProperty, ActiveCropRectProperty);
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
        IsCropModeProperty.Changed.AddClassHandler<PhotoCanvasControl>((c, _) => c.UpdateCursor());
        ActiveMarkupToolProperty.Changed.AddClassHandler<PhotoCanvasControl>((c, _) => c.UpdateCursor());
    }

    private void UpdateCursor()
    {
        var isMarkup = !string.Equals(ActiveMarkupTool, "None", StringComparison.OrdinalIgnoreCase);
        Cursor = (IsCropMode || isMarkup) ? new Cursor(StandardCursorType.Cross) : new Cursor(StandardCursorType.Hand);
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

    public PhotoCropRect? ActiveCropRect
    {
        get => GetValue(ActiveCropRectProperty);
        set => SetValue(ActiveCropRectProperty, value);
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

    public string ActiveMarkupTool
    {
        get => GetValue(ActiveMarkupToolProperty);
        set => SetValue(ActiveMarkupToolProperty, value);
    }

    public string MarkupColorHex
    {
        get => GetValue(MarkupColorHexProperty);
        set => SetValue(MarkupColorHexProperty, value);
    }

    public IReadOnlyList<PhotoMarkupItem>? Markups
    {
        get => GetValue(MarkupsProperty);
        set => SetValue(MarkupsProperty, value);
    }

    public string? SelectedMarkupId
    {
        get => GetValue(SelectedMarkupIdProperty);
        set => SetValue(SelectedMarkupIdProperty, value);
    }

    public event EventHandler<double>? ZoomChangedByUser;
    public event EventHandler<PhotoCropRect>? CropRectChanged;
    public event EventHandler<(PhotoMarkupKind Kind, double X1, double Y1, double X2, double Y2)>? MarkupDrawn;
    public event EventHandler<string?>? MarkupSelected;
    public event EventHandler<(double TargetX, double TargetY, double SourceX, double SourceY)>? SpotHealDrawn;
    public event EventHandler<(double Cx, double Cy, double Rx, double Ry)>? RadialMaskDrawn;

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

            // Border & 8 handles (corners + edge midpoints)
            context.DrawRectangle(null, CropBorderPen, cr);
            const double hs = 7.0;
            Point[] handles =
            [
                new(cr.X, cr.Y), new(cr.Center.X, cr.Y), new(cr.Right, cr.Y),
                new(cr.Right, cr.Center.Y), new(cr.Right, cr.Bottom),
                new(cr.Center.X, cr.Bottom), new(cr.X, cr.Bottom), new(cr.X, cr.Center.Y)
            ];
            foreach (var hp in handles)
                context.DrawRectangle(Brushes.White, null, new Rect(hp.X - hs / 2, hp.Y - hs / 2, hs, hs));
        }

        if (!string.IsNullOrEmpty(SelectedMarkupId) && Markups is { Count: > 0 } mList)
        {
            var sel = mList.FirstOrDefault(m => string.Equals(m.Id, SelectedMarkupId, StringComparison.Ordinal));
            if (sel is not null && sel.Kind != PhotoMarkupKind.Watermark)
            {
                var (vx1, vy1) = ActiveCropRect is { IsValid: true } ac ? ac.ToViewportSpace(sel.X1, sel.Y1) : (sel.X1, sel.Y1);
                var (vx2, vy2) = ActiveCropRect is { IsValid: true } ac2 ? ac2.ToViewportSpace(sel.X2, sel.Y2) : (sel.X2, sel.Y2);
                var mx1 = dest.X + Math.Min(vx1, vx2) * dest.Width;
                var my1 = dest.Y + Math.Min(vy1, vy2) * dest.Height;
                var mw = Math.Max(26, Math.Abs(vx2 - vx1) * dest.Width);
                var mh = Math.Max(26, Math.Abs(vy2 - vy1) * dest.Height);
                if (sel.Kind is PhotoMarkupKind.StepBadge or PhotoMarkupKind.Text)
                {
                    mx1 = dest.X + vx1 * dest.Width - 18;
                    my1 = dest.Y + vy1 * dest.Height - 18;
                    mw = Math.Max(36, sel.Kind == PhotoMarkupKind.Text ? 110 : 36);
                    mh = 36;
                }
                context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.Parse("#2DD4BF")), 1.8, new DashStyle([4, 2], 0)), new Rect(mx1 - 4, my1 - 4, mw + 8, mh + 8), 4, 4);
            }
        }

        if (_isDraggingMarkup)
        {
            var col = Color.TryParse(MarkupColorHex, out var mc) ? mc : Color.Parse("#EF4444");
            var pen = new Pen(new SolidColorBrush(col), 2.4, lineCap: PenLineCap.Round);
            var p1 = new Point(dest.X + _markupStartNorm.X * dest.Width, dest.Y + _markupStartNorm.Y * dest.Height);
            var p2 = new Point(dest.X + _markupCurrentNorm.X * dest.Width, dest.Y + _markupCurrentNorm.Y * dest.Height);
            var box = new Rect(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), Math.Abs(p2.X - p1.X), Math.Abs(p2.Y - p1.Y));
            if (string.Equals(ActiveMarkupTool, "SpotHeal", StringComparison.OrdinalIgnoreCase))
            {
                var radPx = Math.Max(10.0, 0.035 * Math.Min(dest.Width, dest.Height));
                var targetPen = new Pen(new SolidColorBrush(Color.Parse("#2DD4BF")), 1.8, new DashStyle([4, 2], 0));
                var sourcePen = new Pen(new SolidColorBrush(Color.Parse("#F59E0B")), 1.8, new DashStyle([4, 2], 0));
                var linkPen = new Pen(new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)), 1.4, new DashStyle([3, 3], 0));
                context.DrawLine(linkPen, p2, p1);
                context.DrawEllipse(new SolidColorBrush(Color.FromArgb(36, 45, 212, 191)), targetPen, p1, radPx, radPx);
                context.DrawEllipse(new SolidColorBrush(Color.FromArgb(32, 245, 158, 11)), sourcePen, p2, radPx, radPx);
            }
            else if (string.Equals(ActiveMarkupTool, "RadialMask", StringComparison.OrdinalIgnoreCase))
            {
                var rxPx = Math.Max(12.0, box.Width / 2.0);
                var ryPx = Math.Max(12.0, box.Height / 2.0);
                var maskPen = new Pen(new SolidColorBrush(Color.Parse("#38BDF8")), 2.0, new DashStyle([5, 3], 0));
                context.DrawEllipse(new SolidColorBrush(Color.FromArgb(32, 56, 189, 248)), maskPen, box.Center, rxPx, ryPx);
                context.DrawLine(maskPen, new Point(box.Center.X - 6, box.Center.Y), new Point(box.Center.X + 6, box.Center.Y));
                context.DrawLine(maskPen, new Point(box.Center.X, box.Center.Y - 6), new Point(box.Center.X, box.Center.Y + 6));
            }
            else if (string.Equals(ActiveMarkupTool, "Arrow", StringComparison.OrdinalIgnoreCase))
                context.DrawLine(pen, p1, p2);
            else if (string.Equals(ActiveMarkupTool, "Highlighter", StringComparison.OrdinalIgnoreCase))
                context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(115, col.R, col.G, col.B)), 14, lineCap: PenLineCap.Round), p1, p2);
            else if (string.Equals(ActiveMarkupTool, "Ellipse", StringComparison.OrdinalIgnoreCase))
                context.DrawEllipse(null, pen, box.Center, box.Width / 2, box.Height / 2);
            else if (string.Equals(ActiveMarkupTool, "BlurBox", StringComparison.OrdinalIgnoreCase))
                context.DrawRectangle(new SolidColorBrush(Color.FromArgb(80, 148, 163, 184)), new Pen(Brushes.White, 1.4, new DashStyle([4, 3], 0)), box, 3, 3);
            else if (string.Equals(ActiveMarkupTool, "Rectangle", StringComparison.OrdinalIgnoreCase))
                context.DrawRectangle(null, pen, box, 4, 4);
        }
    }

    private static CropDragMode HitTestCrop(Point pos, Rect cr)
    {
        const double tol = 10.0;
        if (Math.Abs(pos.X - cr.X) <= tol && Math.Abs(pos.Y - cr.Y) <= tol) return CropDragMode.NW;
        if (Math.Abs(pos.X - cr.Center.X) <= tol && Math.Abs(pos.Y - cr.Y) <= tol) return CropDragMode.N;
        if (Math.Abs(pos.X - cr.Right) <= tol && Math.Abs(pos.Y - cr.Y) <= tol) return CropDragMode.NE;
        if (Math.Abs(pos.X - cr.Right) <= tol && Math.Abs(pos.Y - cr.Center.Y) <= tol) return CropDragMode.E;
        if (Math.Abs(pos.X - cr.Right) <= tol && Math.Abs(pos.Y - cr.Bottom) <= tol) return CropDragMode.SE;
        if (Math.Abs(pos.X - cr.Center.X) <= tol && Math.Abs(pos.Y - cr.Bottom) <= tol) return CropDragMode.S;
        if (Math.Abs(pos.X - cr.X) <= tol && Math.Abs(pos.Y - cr.Bottom) <= tol) return CropDragMode.SW;
        if (Math.Abs(pos.X - cr.X) <= tol && Math.Abs(pos.Y - cr.Center.Y) <= tol) return CropDragMode.W;
        if (cr.Contains(pos)) return CropDragMode.Move;
        return CropDragMode.NewBox;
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
            if (CropRect is { IsValid: true } existing)
            {
                var cr = new Rect(dest.X + existing.X * dest.Width, dest.Y + existing.Y * dest.Height, existing.Width * dest.Width, existing.Height * dest.Height);
                _cropDragMode = HitTestCrop(pos, cr);
                _cropStartRect = existing;
            }
            else
            {
                _cropDragMode = CropDragMode.NewBox;
                _cropStartRect = default;
            }
            _isDraggingCrop = true;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (!string.Equals(ActiveMarkupTool, "None", StringComparison.OrdinalIgnoreCase))
        {
            var dest = GetImageRect();
            if (dest.Width > 0 && dest.Height > 0 && dest.Contains(pos))
            {
                var norm = new Point(Math.Clamp((pos.X - dest.X) / dest.Width, 0, 1), Math.Clamp((pos.Y - dest.Y) / dest.Height, 0, 1));
                if (string.Equals(ActiveMarkupTool, "StepBadge", StringComparison.OrdinalIgnoreCase))
                {
                    MarkupDrawn?.Invoke(this, (PhotoMarkupKind.StepBadge, norm.X, norm.Y, norm.X, norm.Y));
                    e.Handled = true;
                    return;
                }
                if (string.Equals(ActiveMarkupTool, "Text", StringComparison.OrdinalIgnoreCase))
                {
                    MarkupDrawn?.Invoke(this, (PhotoMarkupKind.Text, norm.X, norm.Y, norm.X, norm.Y));
                    e.Handled = true;
                    return;
                }
                _markupStartNorm = norm;
                _markupCurrentNorm = norm;
                _isDraggingMarkup = true;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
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

        // Click-to-select an existing markup item when not in crop/draw tool mode
        if (Markups is { Count: > 0 } existingMarkups)
        {
            var dest = GetImageRect();
            if (dest.Width > 0 && dest.Height > 0 && dest.Contains(pos))
            {
                var nx = (pos.X - dest.X) / dest.Width;
                var ny = (pos.Y - dest.Y) / dest.Height;
                string? hitId = null;
                for (var i = existingMarkups.Count - 1; i >= 0; i--)
                {
                    var m = existingMarkups[i];
                    if (m.Kind == PhotoMarkupKind.Watermark) continue;
                    var (vx1, vy1) = ActiveCropRect is { IsValid: true } ac ? ac.ToViewportSpace(m.X1, m.Y1) : (m.X1, m.Y1);
                    var (vx2, vy2) = ActiveCropRect is { IsValid: true } ac2 ? ac2.ToViewportSpace(m.X2, m.Y2) : (m.X2, m.Y2);
                    var minX = Math.Min(vx1, vx2) - 0.025;
                    var maxX = Math.Max(vx1, vx2) + 0.025;
                    var minY = Math.Min(vy1, vy2) - 0.025;
                    var maxY = Math.Max(vy1, vy2) + 0.025;
                    if (nx >= minX && nx <= maxX && ny >= minY && ny <= maxY)
                    {
                        hitId = m.Id;
                        break;
                    }
                }
                if (hitId != SelectedMarkupId)
                {
                    SelectedMarkupId = hitId;
                    MarkupSelected?.Invoke(this, hitId);
                    InvalidateVisual();
                }
                if (hitId is not null)
                {
                    e.Handled = true;
                    return;
                }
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

        if (_isDraggingMarkup)
        {
            var dest = GetImageRect();
            if (dest.Width > 0 && dest.Height > 0)
            {
                _markupCurrentNorm = new Point(
                    Math.Clamp((pos.X - dest.X) / dest.Width, 0, 1),
                    Math.Clamp((pos.Y - dest.Y) / dest.Height, 0, 1));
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

            PhotoCropRect rect;
            if (_cropDragMode == CropDragMode.Move)
            {
                var dx = nx - _cropStartNorm.X;
                var dy = ny - _cropStartNorm.Y;
                var x = Math.Clamp(_cropStartRect.X + dx, 0, Math.Max(0, 1.0 - _cropStartRect.Width));
                var y = Math.Clamp(_cropStartRect.Y + dy, 0, Math.Max(0, 1.0 - _cropStartRect.Height));
                rect = new PhotoCropRect(x, y, _cropStartRect.Width, _cropStartRect.Height);
            }
            else if (_cropDragMode == CropDragMode.NewBox)
            {
                if (CropAspectRatio is { } ratio && ratio > 0 && Image is not null)
                {
                    var imgAspect = Image.PixelSize.Width / (double)Image.PixelSize.Height;
                    var dx = nx - _cropStartNorm.X;
                    var signY = ny >= _cropStartNorm.Y ? 1.0 : -1.0;
                    var targetNormH = Math.Abs(dx) * imgAspect / ratio;
                    ny = Math.Clamp(_cropStartNorm.Y + signY * targetNormH, 0, 1);
                }
                rect = PhotoCropRect.FromPoints(_cropStartNorm.X, _cropStartNorm.Y, nx, ny);
            }
            else
            {
                double l = _cropStartRect.X, t = _cropStartRect.Y, r = _cropStartRect.X + _cropStartRect.Width, b = _cropStartRect.Y + _cropStartRect.Height;
                switch (_cropDragMode)
                {
                    case CropDragMode.NW: l = nx; t = ny; break;
                    case CropDragMode.N: t = ny; break;
                    case CropDragMode.NE: r = nx; t = ny; break;
                    case CropDragMode.E: r = nx; break;
                    case CropDragMode.SE: r = nx; b = ny; break;
                    case CropDragMode.S: b = ny; break;
                    case CropDragMode.SW: l = nx; b = ny; break;
                    case CropDragMode.W: l = nx; break;
                }
                rect = PhotoCropRect.FromPoints(l, t, r, b);

                // Enforce locked aspect ratio across all 8 handles
                if (CropAspectRatio is { } ratio && ratio > 0 && Image is not null)
                {
                    var imgAspect = Image.PixelSize.Width / (double)Image.PixelSize.Height;
                    var normRatio = ratio / imgAspect; // normW / normH
                    double w = rect.Width, h = rect.Height;
                    if (_cropDragMode is CropDragMode.N or CropDragMode.S)
                    {
                        w = Math.Clamp(h * normRatio, 0.02, 1.0);
                        h = w / normRatio;
                        var cx = (_cropStartRect.X + _cropStartRect.Width / 2.0);
                        var x = Math.Clamp(cx - w / 2.0, 0, Math.Max(0, 1.0 - w));
                        var y = _cropDragMode == CropDragMode.N ? Math.Clamp(b - h, 0, Math.Max(0, 1.0 - h)) : t;
                        rect = new PhotoCropRect(x, y, w, h);
                    }
                    else
                    {
                        h = Math.Clamp(w / normRatio, 0.02, 1.0);
                        w = Math.Clamp(h * normRatio, 0.02, 1.0);
                        var x = _cropDragMode is CropDragMode.NW or CropDragMode.W or CropDragMode.SW
                            ? Math.Clamp(r - w, 0, Math.Max(0, 1.0 - w))
                            : Math.Clamp(l, 0, Math.Max(0, 1.0 - w));
                        var y = _cropDragMode is CropDragMode.NW or CropDragMode.NE
                            ? Math.Clamp(b - h, 0, Math.Max(0, 1.0 - h))
                            : _cropDragMode is CropDragMode.E or CropDragMode.W
                                ? Math.Clamp(_cropStartRect.Y + (_cropStartRect.Height - h) / 2.0, 0, Math.Max(0, 1.0 - h))
                                : Math.Clamp(t, 0, Math.Max(0, 1.0 - h));
                        rect = new PhotoCropRect(x, y, w, h);
                    }
                }
            }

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
        if (_isDraggingMarkup)
        {
            _isDraggingMarkup = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            InvalidateVisual();
            var toolLower = ActiveMarkupTool.ToLowerInvariant();
            if (toolLower == "spotheal")
            {
                var distHeal = double.Hypot(_markupCurrentNorm.X - _markupStartNorm.X, _markupCurrentNorm.Y - _markupStartNorm.Y);
                var sx = distHeal > 0.01 ? _markupCurrentNorm.X : Math.Clamp(_markupStartNorm.X + 0.06, 0, 1);
                var sy = distHeal > 0.01 ? _markupCurrentNorm.Y : _markupStartNorm.Y;
                SpotHealDrawn?.Invoke(this, (_markupStartNorm.X, _markupStartNorm.Y, sx, sy));
                return;
            }
            if (toolLower == "radialmask")
            {
                var cx = (_markupStartNorm.X + _markupCurrentNorm.X) / 2.0;
                var cy = (_markupStartNorm.Y + _markupCurrentNorm.Y) / 2.0;
                var rx = Math.Max(0.06, Math.Abs(_markupCurrentNorm.X - _markupStartNorm.X) / 2.0);
                var ry = Math.Max(0.06, Math.Abs(_markupCurrentNorm.Y - _markupStartNorm.Y) / 2.0);
                RadialMaskDrawn?.Invoke(this, (cx, cy, rx, ry));
                return;
            }
            var dist = double.Hypot(_markupCurrentNorm.X - _markupStartNorm.X, _markupCurrentNorm.Y - _markupStartNorm.Y);
            if (dist > 0.015)
            {
                var kind = toolLower switch
                {
                    "rectangle" => PhotoMarkupKind.Rectangle,
                    "ellipse" => PhotoMarkupKind.Ellipse,
                    "highlighter" => PhotoMarkupKind.Highlighter,
                    "blurbox" => PhotoMarkupKind.BlurBox,
                    _ => PhotoMarkupKind.Arrow
                };
                MarkupDrawn?.Invoke(this, (kind, _markupStartNorm.X, _markupStartNorm.Y, _markupCurrentNorm.X, _markupCurrentNorm.Y));
            }
            return;
        }

        if (_isDraggingCrop || _isPanning || _isDraggingCompare)
        {
            _isDraggingCrop = false;
            _cropDragMode = CropDragMode.None;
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
