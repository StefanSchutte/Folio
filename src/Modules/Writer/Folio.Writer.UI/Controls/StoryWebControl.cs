using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Folio.Writer.Core.AuthorStudio;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Interactive Campfire-style Story Bible Relationship Web displaying characters,
/// locations, factions, and labeled connections in a clean circular force layout.
/// </summary>
public sealed class StoryWebControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<StoryEntity>?> EntitiesProperty =
        AvaloniaProperty.Register<StoryWebControl, IReadOnlyList<StoryEntity>?>(nameof(Entities));

    public static readonly StyledProperty<IReadOnlyList<StoryRelation>?> RelationsProperty =
        AvaloniaProperty.Register<StoryWebControl, IReadOnlyList<StoryRelation>?>(nameof(Relations));

    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<StoryWebControl, int>(nameof(RenderVersion));

    static StoryWebControl()
    {
        AffectsRender<StoryWebControl>(EntitiesProperty, RelationsProperty, RenderVersionProperty);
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

    public int RenderVersion
    {
        get => GetValue(RenderVersionProperty);
        set => SetValue(RenderVersionProperty, value);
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

        var cx = Bounds.Width / 2.0;
        var cy = Bounds.Height / 2.0;
        var rad = Math.Max(40, Math.Min(Bounds.Width, Bounds.Height) * 0.34);
        var pos = new Dictionary<string, Point>(StringComparer.Ordinal);
        for (var i = 0; i < ents.Count; i++)
        {
            var angle = -Math.PI / 2 + 2 * Math.PI * i / ents.Count;
            pos[ents[i].Id] = new Point(cx + rad * Math.Cos(angle), cy + rad * Math.Sin(angle));
        }

        var edgePen = new Pen(new SolidColorBrush(Color.FromArgb(145, 99, 102, 241)), 1.6);
        var labelBg = new SolidColorBrush(Color.FromArgb(220, 15, 23, 42));
        var labelFg = new SolidColorBrush(Color.FromRgb(203, 213, 225));
        var tf = new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Medium);

        if (Relations is not null)
        {
            foreach (var rel in Relations)
            {
                if (!pos.TryGetValue(rel.SourceEntityId, out var a) || !pos.TryGetValue(rel.TargetEntityId, out var b))
                    continue;
                context.DrawLine(edgePen, a, b);
                if (!string.IsNullOrWhiteSpace(rel.Label))
                {
                    var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
                    var ft = new FormattedText(rel.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 9.5, labelFg);
                    var pill = new Rect(mid.X - ft.Width / 2 - 5, mid.Y - ft.Height / 2 - 2, ft.Width + 10, ft.Height + 4);
                    context.DrawRectangle(labelBg, new Pen(new SolidColorBrush(Color.FromRgb(51, 65, 85)), 0.8), pill, 4, 4);
                    context.DrawText(ft, new Point(mid.X - ft.Width / 2, mid.Y - ft.Height / 2));
                }
            }
        }

        var rimPen = new Pen(new SolidColorBrush(Color.FromRgb(248, 250, 252)), 1.5);
        foreach (var e in ents)
        {
            var pt = pos[e.Id];
            var fill = Color.TryParse(e.ColorHex, out var c) ? new SolidColorBrush(c) : new SolidColorBrush(Color.FromRgb(45, 212, 191));
            context.DrawEllipse(fill, rimPen, pt, 12, 12);
            var ft = new FormattedText(e.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, new SolidColorBrush(Color.FromRgb(241, 245, 249)));
            context.DrawText(ft, new Point(pt.X - ft.Width / 2, pt.Y + 15));
        }
    }
}
