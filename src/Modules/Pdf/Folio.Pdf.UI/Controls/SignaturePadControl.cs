using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using SkiaSharp;

namespace Folio.Pdf.UI.Controls;

/// <summary>
/// Interactive vector signature pad that captures smooth ink strokes and exports
/// crisp transparent PNG bytes suitable for stamping onto PDF pages.
/// </summary>
public sealed class SignaturePadControl : Control, ICustomHitTest
{
    public static readonly StyledProperty<string> InkColorHexProperty =
        AvaloniaProperty.Register<SignaturePadControl, string>(nameof(InkColorHex), "#0F172A");

    static SignaturePadControl()
    {
        AffectsRender<SignaturePadControl>(InkColorHexProperty);
    }

    private readonly List<List<Point>> _strokes = [];
    private List<Point>? _activeStroke;

    public SignaturePadControl()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public string InkColorHex
    {
        get => GetValue(InkColorHexProperty);
        set => SetValue(InkColorHexProperty, value);
    }

    public bool HasInk => _strokes.Any(s => s.Count >= 2);

    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    public void Clear()
    {
        _strokes.Clear();
        _activeStroke = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _activeStroke = [e.GetPosition(this)];
        _strokes.Add(_activeStroke);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_activeStroke is null) return;
        var pt = e.GetPosition(this);
        var last = _activeStroke[^1];
        if ((pt.X - last.X) * (pt.X - last.X) + (pt.Y - last.Y) * (pt.Y - last.Y) >= 4.0)
        {
            _activeStroke.Add(pt);
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_activeStroke is null) return;
        _activeStroke = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
        var guidePen = new Pen(new SolidColorBrush(Color.Parse("#CBD5E1")), 1, new DashStyle([4, 4], 0));
        context.DrawLine(guidePen, new Point(24, h * 0.74), new Point(w - 24, h * 0.74));

        var inkColor = Color.TryParse(InkColorHex, out var c) ? c : Color.Parse("#0F172A");
        var pen = new Pen(new SolidColorBrush(inkColor), 2.6, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var stroke in _strokes)
        {
            if (stroke.Count < 2) continue;
            var geo = new StreamGeometry();
            using (var gc = geo.Open())
            {
                gc.BeginFigure(stroke[0], false);
                for (var i = 1; i < stroke.Count; i++)
                    gc.LineTo(stroke[i]);
            }
            context.DrawGeometry(null, pen, geo);
        }
    }

    public byte[]? ExportDrawnPng(int width = 560, int height = 180)
    {
        if (!HasInk || Bounds.Width <= 2 || Bounds.Height <= 2) return null;

        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bmp = new SKBitmap(info);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        var sx = (float)(width / Bounds.Width);
        var sy = (float)(height / Bounds.Height);
        var skColor = SKColor.TryParse(InkColorHex, out var parsed) ? parsed : new SKColor(15, 23, 42);
        using var paint = new SKPaint
        {
            Color = skColor,
            StrokeWidth = 3.2f * MathF.Min(sx, sy),
            Style = SKPaintStyle.Stroke,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true
        };

        foreach (var stroke in _strokes)
        {
            if (stroke.Count < 2) continue;
            using var pb = new SKPathBuilder();
            pb.MoveTo((float)stroke[0].X * sx, (float)stroke[0].Y * sy);
            for (var i = 1; i < stroke.Count; i++)
                pb.LineTo((float)stroke[i].X * sx, (float)stroke[i].Y * sy);
            using var path = pb.Detach();
            canvas.DrawPath(path, paint);
        }

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static byte[]? RenderTypedSignaturePng(string name, string inkHex = "#0F172A", int width = 560, int height = 160)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bmp = new SKBitmap(info);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);

        var skColor = SKColor.TryParse(inkHex, out var parsed) ? parsed : new SKColor(15, 23, 42);
        using var typeface = SKTypeface.FromFamilyName("Georgia", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Italic)
                             ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 56f);
        using var paint = new SKPaint { Color = skColor, IsAntialias = true };

        var textWidth = font.MeasureText(name.Trim());
        if (textWidth > width - 48)
            font.Size = MathF.Max(22f, 56f * (width - 48f) / textWidth);

        canvas.DrawText(name.Trim(), width / 2f, height * 0.64f, SKTextAlign.Center, font, paint);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

public sealed record SavedSignatureItem(string FilePath, string Name, byte[] PngBytes);

public static class SignatureStore
{
    public static string SignaturesDirectory
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
            return Path.Combine(root, "Folio", "signatures");
        }
    }

    public static IReadOnlyList<SavedSignatureItem> LoadAll()
    {
        try
        {
            if (!Directory.Exists(SignaturesDirectory)) return [];
            var list = new List<SavedSignatureItem>();
            foreach (var file in Directory.EnumerateFiles(SignaturesDirectory, "*.png").OrderByDescending(File.GetLastWriteTimeUtc).Take(8))
            {
                try
                {
                    list.Add(new SavedSignatureItem(file, Path.GetFileNameWithoutExtension(file), File.ReadAllBytes(file)));
                }
                catch { /* skip corrupt */ }
            }
            return list;
        }
        catch { return []; }
    }

    public static SavedSignatureItem Save(string label, byte[] pngBytes)
    {
        Directory.CreateDirectory(SignaturesDirectory);
        var safe = string.Concat(label.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ')).Trim();
        if (string.IsNullOrWhiteSpace(safe)) safe = $"Signature_{DateTime.Now:yyyyMMdd_HHmmss}";
        var path = Path.Combine(SignaturesDirectory, $"{safe}.png");
        File.WriteAllBytes(path, pngBytes);
        return new SavedSignatureItem(path, safe, pngBytes);
    }

    public static void Delete(string filePath)
    {
        try { if (File.Exists(filePath)) File.Delete(filePath); } catch { /* ignore */ }
    }
}
