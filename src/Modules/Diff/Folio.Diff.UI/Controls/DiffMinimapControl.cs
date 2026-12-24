using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Folio.Diff.UI.Controls;

/// <summary>
/// Clickable Diff Overview Minimap rail displaying green (added), red (removed),
/// and amber (modified) markers scaled proportionally across the entire file.
/// </summary>
public sealed class DiffMinimapControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<int>?> MarkersProperty =
        AvaloniaProperty.Register<DiffMinimapControl, IReadOnlyList<int>?>(nameof(Markers));

    private static readonly IBrush BgBrush = new SolidColorBrush(Color.Parse("#141922"));
    private static readonly IBrush AddedBrush = new SolidColorBrush(Color.Parse("#10B981"));
    private static readonly IBrush RemovedBrush = new SolidColorBrush(Color.Parse("#EF4444"));
    private static readonly IBrush ModifiedBrush = new SolidColorBrush(Color.Parse("#F59E0B"));

    static DiffMinimapControl()
    {
        AffectsRender<DiffMinimapControl>(MarkersProperty);
    }

    public DiffMinimapControl()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public IReadOnlyList<int>? Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public event EventHandler<int>? RowJumpRequested;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        context.FillRectangle(BgBrush, new Rect(0, 0, w, h));

        var markers = Markers;
        if (markers is null || markers.Count == 0) return;

        var total = markers.Count;
        var rowH = Math.Max(2.0, h / total);
        for (var i = 0; i < total; i++)
        {
            var code = markers[i];
            if (code == 0) continue;
            var brush = code switch
            {
                1 => AddedBrush,
                2 => RemovedBrush,
                _ => ModifiedBrush
            };
            var y = i * h / total;
            context.FillRectangle(brush, new Rect(2, y, Math.Max(4, w - 4), rowH));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        JumpToPointer(e.GetPosition(this).Y);
        e.Handled = true;
    }

    private void JumpToPointer(double y)
    {
        var markers = Markers;
        if (markers is null || markers.Count == 0 || Bounds.Height <= 0) return;
        var frac = Math.Clamp(y / Bounds.Height, 0, 1);
        var idx = Math.Clamp((int)Math.Floor(frac * markers.Count), 0, markers.Count - 1);
        RowJumpRequested?.Invoke(this, idx);
    }
}
