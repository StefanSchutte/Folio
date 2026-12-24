using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Folio.Docs.Core.Services;

namespace Folio.Docs.UI.Controls;

/// <summary>
/// Interactive Obsidian-style force-directed Vault Knowledge Graph viewer.
/// Click any note node to open it in Folio Markdown.
/// </summary>
public sealed class VaultGraphControl : Control
{
    public static readonly StyledProperty<VaultKnowledgeGraph?> GraphProperty =
        AvaloniaProperty.Register<VaultGraphControl, VaultKnowledgeGraph?>(nameof(Graph));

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
        var edgePen = new Pen(new SolidColorBrush(Color.FromArgb(110, 79, 140, 255)), 1.3);

        foreach (var e in g.Edges)
        {
            if (byId.TryGetValue(e.SourceId, out var a) && byId.TryGetValue(e.TargetId, out var b))
                context.DrawLine(edgePen, new Point(a.X * w, a.Y * h), new Point(b.X * w, b.Y * h));
        }

        var nodeBrush = new SolidColorBrush(Color.FromRgb(45, 212, 191));
        var nodePen = new Pen(new SolidColorBrush(Color.FromRgb(248, 250, 252)), 1.4);
        var labelBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var tf = new Typeface("Segoe UI", FontStyle.Normal, FontWeight.Medium);

        foreach (var n in g.Nodes)
        {
            var pt = new Point(n.X * w, n.Y * h);
            var r = Math.Clamp(6 + n.LinkCount * 1.6, 6, 15);
            context.DrawEllipse(nodeBrush, nodePen, pt, r, r);

            var ft = new FormattedText(n.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11.5, labelBrush);
            context.DrawText(ft, new Point(pt.X - ft.Width / 2, pt.Y + r + 4));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var g = Graph;
        if (g is null || g.Nodes.Count == 0) return;

        var pos = e.GetPosition(this);
        var w = Math.Max(100, Bounds.Width);
        var h = Math.Max(100, Bounds.Height);
        foreach (var n in g.Nodes)
        {
            var dx = pos.X - n.X * w;
            var dy = pos.Y - n.Y * h;
            if (Math.Sqrt(dx * dx + dy * dy) <= 18)
            {
                NodeClicked?.Invoke(n.FilePath);
                e.Handled = true;
                return;
            }
        }
    }
}
