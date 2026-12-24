using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Folio.Writer.Core.AuthorStudio;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Interactive Campfire-style Story Bible Relationship Web:
/// - Click any node to select that entity in the Story Bible Dossier
/// - Drag any node freely to arrange custom relationship maps
/// - Automatically offsets parallel relationships between the same pair of entities
/// </summary>
public sealed class StoryWebControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<StoryEntity>?> EntitiesProperty =
        AvaloniaProperty.Register<StoryWebControl, IReadOnlyList<StoryEntity>?>(nameof(Entities));

    public static readonly StyledProperty<IReadOnlyList<StoryRelation>?> RelationsProperty =
        AvaloniaProperty.Register<StoryWebControl, IReadOnlyList<StoryRelation>?>(nameof(Relations));

    public static readonly StyledProperty<string?> SelectedEntityIdProperty =
        AvaloniaProperty.Register<StoryWebControl, string?>(nameof(SelectedEntityId));

    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<StoryWebControl, int>(nameof(RenderVersion));

    private readonly Dictionary<string, Point> _customPositions = new(StringComparer.Ordinal);
    private string? _draggingEntityId;
    private string? _hoveredEntityId;

    public event EventHandler<string>? EntitySelected;

    static StoryWebControl()
    {
        AffectsRender<StoryWebControl>(EntitiesProperty, RelationsProperty, SelectedEntityIdProperty, RenderVersionProperty);
    }

    public IReadOnlyList<StoryEntity>? Entities
    {
        get => GetValue(EntitiesProperty);
        set => SetValue(EntitiesProperty, value);
    }

    public IReadOnlyList<StoryRelation>? Relations
    {
        get => GetValue(RelationsProperty);
        set => SetValue(RelationsProperty, value);
    }

    public string? SelectedEntityId
    {
        get => GetValue(SelectedEntityIdProperty);
        set => SetValue(SelectedEntityIdProperty, value);
    }

    public int RenderVersion
    {
        get => GetValue(RenderVersionProperty);
        set => SetValue(RenderVersionProperty, value);
    }

    private Dictionary<string, Point> ComputePositions(IReadOnlyList<StoryEntity> ents)
    {
        var cx = Bounds.Width / 2.0;
        var cy = Bounds.Height / 2.0;
        var rad = Math.Max(48, Math.Min(Bounds.Width, Bounds.Height) * 0.34);
        var pos = new Dictionary<string, Point>(StringComparer.Ordinal);
        for (var i = 0; i < ents.Count; i++)
        {
            var id = ents[i].Id;
            if (_customPositions.TryGetValue(id, out var custom))
            {
                pos[id] = new Point(
                    Math.Clamp(custom.X, 32, Math.Max(40, Bounds.Width - 32)),
                    Math.Clamp(custom.Y, 32, Math.Max(40, Bounds.Height - 40)));
            }
            else
            {
                var angle = -Math.PI / 2 + 2 * Math.PI * i / Math.Max(1, ents.Count);
                pos[id] = new Point(cx + rad * Math.Cos(angle), cy + rad * Math.Sin(angle));
            }
        }
        return pos;
    }

    private string? HitTestNode(Point pt)
    {
        var ents = Entities;
        if (ents is null || ents.Count == 0) return null;
        var pos = ComputePositions(ents);
        foreach (var e in ents)
        {
            var p = pos[e.Id];
            var dx = pt.X - p.X;
            var dy = pt.Y - p.Y;
            if (dx * dx + dy * dy <= 20 * 20)
                return e.Id;
        }
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var hit = HitTestNode(e.GetPosition(this));
        if (hit is not null)
        {
            _draggingEntityId = hit;
            e.Pointer.Capture(this);
            EntitySelected?.Invoke(this, hit);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pt = e.GetPosition(this);
        if (_draggingEntityId is not null)
        {
            _customPositions[_draggingEntityId] = new Point(
                Math.Clamp(pt.X, 32, Math.Max(40, Bounds.Width - 32)),
                Math.Clamp(pt.Y, 32, Math.Max(40, Bounds.Height - 40)));
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        var hit = HitTestNode(pt);
        if (!string.Equals(hit, _hoveredEntityId, StringComparison.Ordinal))
        {
            _hoveredEntityId = hit;
            Cursor = new Cursor(hit is not null ? StandardCursorType.Hand : StandardCursorType.Arrow);
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_draggingEntityId is not null)
        {
            _draggingEntityId = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(13, 17, 23)), new Rect(Bounds.Size));

        var ents = Entities;
        if (ents is null || ents.Count == 0)
        {
            var empty = new FormattedText("Add Story Bible entries & relationships to visualize your character and concept web.",
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12,
                new SolidColorBrush(Color.FromRgb(148, 163, 184)))
            { MaxTextWidth = Math.Max(140, Bounds.Width - 32), TextAlignment = TextAlignment.Center };
            context.DrawText(empty, new Point(16, Bounds.Height / 2 - empty.Height / 2));
            return;
        }

        var pos = ComputePositions(ents);
        var edgePen = new Pen(new SolidColorBrush(Color.FromArgb(165, 99, 102, 241)), 1.6);
        var activeEdgePen = new Pen(new SolidColorBrush(Color.FromArgb(230, 45, 212, 191)), 2.2);
        var labelBg = new SolidColorBrush(Color.FromArgb(230, 15, 23, 42));
        var labelFg = new SolidColorBrush(Color.FromRgb(203, 213, 225));
        var tf = new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Medium);

        if (Relations is not null)
        {
            // Group parallel relations between same unordered pair so labels don't overlap
            var pairCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var rel in Relations)
            {
                if (!pos.TryGetValue(rel.SourceEntityId, out var a) || !pos.TryGetValue(rel.TargetEntityId, out var b))
                    continue;
                var pairKey = string.CompareOrdinal(rel.SourceEntityId, rel.TargetEntityId) <= 0
                    ? $"{rel.SourceEntityId}|{rel.TargetEntityId}"
                    : $"{rel.TargetEntityId}|{rel.SourceEntityId}";
                var idx = pairCounts.GetValueOrDefault(pairKey, 0);
                pairCounts[pairKey] = idx + 1;

                var isSelEdge = !string.IsNullOrEmpty(SelectedEntityId) &&
                    (string.Equals(rel.SourceEntityId, SelectedEntityId, StringComparison.Ordinal) ||
                     string.Equals(rel.TargetEntityId, SelectedEntityId, StringComparison.Ordinal));
                var pen = isSelEdge ? activeEdgePen : edgePen;

                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var len = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                var nx = -dy / len;
                var ny = dx / len;
                var offset = idx == 0 ? 0.0 : ((idx % 2 == 1 ? 1 : -1) * ((idx + 1) / 2) * 24.0);
                var mid = new Point((a.X + b.X) / 2 + nx * offset, (a.Y + b.Y) / 2 + ny * offset);

                if (Math.Abs(offset) > 0.1)
                {
                    var geo = new StreamGeometry();
                    using (var gc = geo.Open())
                    {
                        gc.BeginFigure(a, false);
                        gc.QuadraticBezierTo(new Point((a.X + b.X) / 2 + nx * offset * 1.8, (a.Y + b.Y) / 2 + ny * offset * 1.8), b);
                    }
                    context.DrawGeometry(null, pen, geo);
                }
                else
                {
                    context.DrawLine(pen, a, b);
                }

                if (!string.IsNullOrWhiteSpace(rel.Label))
                {
                    var ft = new FormattedText(rel.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 9.5, labelFg);
                    var pill = new Rect(mid.X - ft.Width / 2 - 5, mid.Y - ft.Height / 2 - 2, ft.Width + 10, ft.Height + 4);
                    context.DrawRectangle(labelBg, new Pen(new SolidColorBrush(Color.FromRgb(51, 65, 85)), 0.8), pill, 4, 4);
                    context.DrawText(ft, new Point(mid.X - ft.Width / 2, mid.Y - ft.Height / 2));
                }
            }
        }

        var rimPen = new Pen(new SolidColorBrush(Color.FromRgb(248, 250, 252)), 1.5);
        var selHalo = new SolidColorBrush(Color.FromArgb(60, 45, 212, 191));
        var selPen = new Pen(new SolidColorBrush(Color.FromRgb(45, 212, 191)), 2.2);

        foreach (var e in ents)
        {
            var pt = pos[e.Id];
            var isSel = string.Equals(e.Id, SelectedEntityId, StringComparison.Ordinal);
            var isHov = string.Equals(e.Id, _hoveredEntityId, StringComparison.Ordinal);
            var fill = Color.TryParse(e.ColorHex, out var c) ? new SolidColorBrush(c) : new SolidColorBrush(Color.FromRgb(45, 212, 191));
            if (isSel || isHov)
                context.DrawEllipse(selHalo, isSel ? selPen : null, pt, 19, 19);
            context.DrawEllipse(fill, isSel ? selPen : rimPen, pt, 13, 13);
            var ft = new FormattedText(e.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, new SolidColorBrush(Color.FromRgb(241, 245, 249)));
            context.DrawText(ft, new Point(pt.X - ft.Width / 2, pt.Y + 17));
        }

        var hint = new FormattedText("Click a node to inspect · Drag nodes to arrange map",
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9.5,
            new SolidColorBrush(Color.FromRgb(100, 116, 139)));
        context.DrawText(hint, new Point(12, Math.Max(8, Bounds.Height - 18)));
    }
}
