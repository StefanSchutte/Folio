using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Folio.Docs.Core.Services;

namespace Folio.Docs.UI.Controls;

/// <summary>
/// Interactive Obsidian-style force-directed Vault Knowledge Graph viewer.
/// Supports wheel zoom, background pan, node dragging, and click-to-open notes.
/// </summary>
public sealed class VaultGraphControl : Control
{
    public static readonly StyledProperty<VaultKnowledgeGraph?> GraphProperty =
        AvaloniaProperty.Register<VaultGraphControl, VaultKnowledgeGraph?>(nameof(Graph));

    private readonly Dictionary<string, (double X, double Y)> _nodeOverrides = new(StringComparer.Ordinal);
    private double _zoom = 1.0;
    private double _panX;
    private double _panY;
    private string? _draggingNodeId;
    private bool _panning;
    private Point _dragStart;
    private (double PanX, double PanY) _panStart;
    private bool _movedDuringDrag;

    static VaultGraphControl()
    {
        AffectsRender<VaultGraphControl>(GraphProperty);
    }

    public VaultKnowledgeGraph? Graph
    {
        get => GetValue(GraphProperty);
        set => SetValue(GraphProperty, value);
    }

    public event Action<string>? NodeClicked;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GraphProperty)
        {
            _nodeOverrides.Clear();
            _zoom = 1.0;
            _panX = 0;
            _panY = 0;
        }
    }

    private Point ToScreen(VaultGraphNode node, double w, double h)
    {
        var (nx, ny) = _nodeOverrides.TryGetValue(node.Id, out var ov) ? ov : (node.X, node.Y);
        var cx = w / 2.0;
        var cy = h / 2.0;
        return new Point(cx + (nx * w - cx) * _zoom + _panX, cy + (ny * h - cy) * _zoom + _panY);
    }

    private (double X, double Y) FromScreen(Point pt, double w, double h)
    {
        var cx = w / 2.0;
        var cy = h / 2.0;
        var worldX = ((pt.X - _panX - cx) / _zoom + cx) / w;
        var worldY = ((pt.Y - _panY - cy) / _zoom + cy) / h;
        return (Math.Clamp(worldX, 0.03, 0.97), Math.Clamp(worldY, 0.03, 0.97));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(13, 17, 23)), new Rect(Bounds.Size));

        var g = Graph;
        if (g is null || g.Nodes.Count == 0)
        {
            var empty = new FormattedText("Open a Vault folder with Markdown notes & [[wikilinks]] to explore your Knowledge Graph.",
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12.5,
                new SolidColorBrush(Color.FromRgb(148, 163, 184)))
            {
                MaxTextWidth = Math.Max(200, Bounds.Width - 48),
                TextAlignment = TextAlignment.Center
            };
            context.DrawText(empty, new Point(24, Bounds.Height / 2 - empty.Height / 2));
            return;
        }

        var w = Math.Max(100, Bounds.Width);
        var h = Math.Max(100, Bounds.Height);
        var byId = g.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var edgePen = new Pen(new SolidColorBrush(Color.FromArgb(115, 79, 140, 255)), 1.3);

        foreach (var e in g.Edges)
        {
            if (byId.TryGetValue(e.SourceId, out var a) && byId.TryGetValue(e.TargetId, out var b))
                context.DrawLine(edgePen, ToScreen(a, w, h), ToScreen(b, w, h));
        }

        var nodeBrush = new SolidColorBrush(Color.FromRgb(45, 212, 191));
        var activeBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));
        var nodePen = new Pen(new SolidColorBrush(Color.FromRgb(248, 250, 252)), 1.4);
        var labelBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var tf = new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Medium);

        foreach (var n in g.Nodes)
        {
            var pt = ToScreen(n, w, h);
            var r = Math.Clamp((6 + n.LinkCount * 1.6) * Math.Sqrt(_zoom), 5, 22);
            context.DrawEllipse(n.Id == _draggingNodeId ? activeBrush : nodeBrush, nodePen, pt, r, r);

            var ft = new FormattedText(n.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, Math.Clamp(11.5 * Math.Sqrt(_zoom), 9, 15), labelBrush);
            context.DrawText(ft, new Point(pt.X - ft.Width / 2, pt.Y + r + 4));
        }

        var hint = new FormattedText(
            string.Create(CultureInfo.InvariantCulture, $"Zoom {Math.Round(_zoom * 100)}%  ·  Wheel to zoom  ·  Drag nodes or canvas  ·  Click node to open"),
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10.5,
            new SolidColorBrush(Color.FromRgb(148, 163, 184)));
        context.DrawText(hint, new Point(14, Bounds.Height - 24));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var factor = e.Delta.Y > 0 ? 1.12 : 1.0 / 1.12;
        _zoom = Math.Clamp(_zoom * factor, 0.4, 3.5);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var g = Graph;
        if (g is null || g.Nodes.Count == 0) return;

        var pos = e.GetPosition(this);
        var w = Math.Max(100, Bounds.Width);
        var h = Math.Max(100, Bounds.Height);
        _dragStart = pos;
        _movedDuringDrag = false;

        foreach (var n in g.Nodes)
        {
            var pt = ToScreen(n, w, h);
            var dx = pos.X - pt.X;
            var dy = pos.Y - pt.Y;
            if (Math.Sqrt(dx * dx + dy * dy) <= 18)
            {
                _draggingNodeId = n.Id;
                e.Pointer.Capture(this);
                e.Handled = true;
                return;
            }
        }

        _panning = true;
        _panStart = (_panX, _panY);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_draggingNodeId is null && !_panning) return;

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) > 4 || Math.Abs(pos.Y - _dragStart.Y) > 4)
            _movedDuringDrag = true;

        var w = Math.Max(100, Bounds.Width);
        var h = Math.Max(100, Bounds.Height);

        if (_draggingNodeId is not null)
        {
            _nodeOverrides[_draggingNodeId] = FromScreen(pos, w, h);
            InvalidateVisual();
            e.Handled = true;
        }
        else if (_panning)
        {
            _panX = _panStart.PanX + (pos.X - _dragStart.X);
            _panY = _panStart.PanY + (pos.Y - _dragStart.Y);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var clickedNodeId = !_movedDuringDrag ? _draggingNodeId : null;
        _draggingNodeId = null;
        _panning = false;
        e.Pointer.Capture(null);
        InvalidateVisual();

        if (clickedNodeId is not null && Graph is not null)
        {
            var hit = Graph.Nodes.FirstOrDefault(n => n.Id == clickedNodeId);
            if (hit is not null)
                NodeClicked?.Invoke(hit.FilePath);
        }
        e.Handled = true;
    }
}
