using System.Globalization;
using System.Text;

namespace Folio.Design.Core.Models;

public enum DesignNodeKind
{
    Frame,
    Rectangle,
    Ellipse,
    Diamond,
    Cylinder,
    Parallelogram,
    Document,
    Cloud,
    Pill,
    StickyNote,
    Text,
    Path,
    Image,
    Connector
}

public enum ConnectorRouting
{
    Orthogonal,
    Curved,
    Straight
}

public enum ArrowHeadStyle
{
    None,
    OpenArrow,
    FilledArrow,
    Diamond,
    Circle
}

public enum AutoLayoutDirection
{
    None,
    Horizontal,
    Vertical
}

public enum AnchorSide
{
    Auto,
    Top,
    Right,
    Bottom,
    Left
}

public sealed record DesignPoint(double X, double Y);

public sealed class DesignNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "Layer";
    public DesignNodeKind Kind { get; set; } = DesignNodeKind.Rectangle;
    public string? ParentId { get; set; }
    public string? GroupId { get; set; }

    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 160;
    public double Height { get; set; } = 80;
    public double Rotation { get; set; }

    public string FillHex { get; set; } = "#1E293B";
    public string? GradientEndHex { get; set; }
    public double GradientAngle { get; set; } = 135;

    public string StrokeHex { get; set; } = "#4F8CFF";
    public double StrokeWidth { get; set; } = 1.5;
    public string StrokeDash { get; set; } = "Solid"; // Solid, Dashed, Dotted

    public double CornerRadius { get; set; } = 8;
    public double Opacity { get; set; } = 1.0;

    public bool HasShadow { get; set; }
    public string ShadowColorHex { get; set; } = "#55000000";
    public double ShadowBlur { get; set; } = 14;
    public double ShadowOffsetY { get; set; } = 6;

    public string Text { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 14;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public string TextColorHex { get; set; } = "#F8FAFC";
    public string TextAlign { get; set; } = "Center"; // Left, Center, Right

    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    public bool ClipContent { get; set; } = true;

    // Figma Auto-Layout (for Frame nodes)
    public AutoLayoutDirection AutoLayout { get; set; } = AutoLayoutDirection.None;
    public double LayoutPadding { get; set; } = 16;
    public double LayoutGap { get; set; } = 12;
    public string LayoutAlign { get; set; } = "Start"; // Start, Center, End

    // Vector Path / Freehand points (relative to X, Y)
    public List<DesignPoint> Points { get; set; } = [];
    public bool IsClosedPath { get; set; }

    // Embedded Image
    public string? ImageBase64 { get; set; }

    // Smart Connector (draw.io)
    public string? SourceNodeId { get; set; }
    public AnchorSide SourceSide { get; set; } = AnchorSide.Auto;
    public string? TargetNodeId { get; set; }
    public AnchorSide TargetSide { get; set; } = AnchorSide.Auto;
    public double EndX { get; set; } = 200;
    public double EndY { get; set; } = 100;
    public ConnectorRouting Routing { get; set; } = ConnectorRouting.Orthogonal;
    public ArrowHeadStyle StartArrow { get; set; } = ArrowHeadStyle.None;
    public ArrowHeadStyle EndArrow { get; set; } = ArrowHeadStyle.FilledArrow;

    public bool IsConnector => Kind == DesignNodeKind.Connector;
    public bool IsFrame => Kind == DesignNodeKind.Frame;

    public DesignNode Clone() => new()
    {
        Id = Id,
        Name = Name,
        Kind = Kind,
        ParentId = ParentId,
        GroupId = GroupId,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        Rotation = Rotation,
        FillHex = FillHex,
        GradientEndHex = GradientEndHex,
        GradientAngle = GradientAngle,
        StrokeHex = StrokeHex,
        StrokeWidth = StrokeWidth,
        StrokeDash = StrokeDash,
        CornerRadius = CornerRadius,
        Opacity = Opacity,
        HasShadow = HasShadow,
        ShadowColorHex = ShadowColorHex,
        ShadowBlur = ShadowBlur,
        ShadowOffsetY = ShadowOffsetY,
        Text = Text,
        FontFamily = FontFamily,
        FontSize = FontSize,
        Bold = Bold,
        Italic = Italic,
        TextColorHex = TextColorHex,
        TextAlign = TextAlign,
        IsVisible = IsVisible,
        IsLocked = IsLocked,
        ClipContent = ClipContent,
        AutoLayout = AutoLayout,
        LayoutPadding = LayoutPadding,
        LayoutGap = LayoutGap,
        LayoutAlign = LayoutAlign,
        Points = Points.ToList(),
        IsClosedPath = IsClosedPath,
        ImageBase64 = ImageBase64,
        SourceNodeId = SourceNodeId,
        SourceSide = SourceSide,
        TargetNodeId = TargetNodeId,
        TargetSide = TargetSide,
        EndX = EndX,
        EndY = EndY,
        Routing = Routing,
        StartArrow = StartArrow,
        EndArrow = EndArrow
    };
}

public sealed class DesignPage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Page 1";
    public string BackgroundHex { get; set; } = "#0F1218";
    public List<DesignNode> Nodes { get; set; } = [];

    public DesignPage Clone() => new()
    {
        Id = Id,
        Name = Name,
        BackgroundHex = BackgroundHex,
        Nodes = Nodes.Select(n => n.Clone()).ToList()
    };
}

public sealed class DesignDocumentModel
{
    public string Title { get; set; } = "Untitled Design";
    public List<DesignPage> Pages { get; set; } = [new DesignPage { Name = "Canvas 1" }];
    public List<string> ColorTokens { get; set; } =
    [
        "#4F8CFF", "#2DD4BF", "#A78BFA", "#F472B6",
        "#FBBF24", "#34D399", "#F87171", "#1E293B",
        "#0F172A", "#F8FAFC"
    ];

    public DesignDocumentModel Clone() => new()
    {
        Title = Title,
        Pages = Pages.Select(p => p.Clone()).ToList(),
        ColorTokens = ColorTokens.ToList()
    };
}

/// <summary>
/// Generates Figma Dev Mode CSS declarations for any selected node.
/// </summary>
public static class DesignCssGenerator
{
    public static string GenerateCss(DesignNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var selector = "." + SanitizeCssClass(node.Name);
        sb.AppendLine(inv, $"{selector} {{");
        sb.AppendLine(inv, $"  width: {Math.Round(node.Width)}px;");
        sb.AppendLine(inv, $"  height: {Math.Round(node.Height)}px;");

        if (node.AutoLayout != AutoLayoutDirection.None)
        {
            sb.AppendLine("  display: flex;");
            sb.AppendLine(node.AutoLayout == AutoLayoutDirection.Horizontal
                ? "  flex-direction: row;"
                : "  flex-direction: column;");
            sb.AppendLine(inv, $"  gap: {Math.Round(node.LayoutGap)}px;");
            sb.AppendLine(inv, $"  padding: {Math.Round(node.LayoutPadding)}px;");
            var align = node.LayoutAlign switch
            {
                "Center" => "center",
                "End" => "flex-end",
                _ => "flex-start"
            };
            sb.AppendLine(inv, $"  align-items: {align};");
        }

        if (!string.IsNullOrWhiteSpace(node.GradientEndHex))
        {
            sb.AppendLine(inv, $"  background: linear-gradient({Math.Round(node.GradientAngle)}deg, {node.FillHex}, {node.GradientEndHex});");
        }
        else if (!string.IsNullOrWhiteSpace(node.FillHex) && !string.Equals(node.FillHex, "transparent", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine(inv, $"  background-color: {node.FillHex};");
        }

        if (node.StrokeWidth > 0 && !string.IsNullOrWhiteSpace(node.StrokeHex) && !string.Equals(node.StrokeHex, "transparent", StringComparison.OrdinalIgnoreCase))
        {
            var style = node.StrokeDash.ToLowerInvariant() switch
            {
                "dashed" => "dashed",
                "dotted" => "dotted",
                _ => "solid"
            };
            sb.AppendLine(inv, $"  border: {node.StrokeWidth:0.##}px {style} {node.StrokeHex};");
        }

        if (node.Kind == DesignNodeKind.Ellipse)
            sb.AppendLine("  border-radius: 9999px;");
        else if (node.Kind == DesignNodeKind.Pill)
            sb.AppendLine(inv, $"  border-radius: {Math.Round(node.Height / 2)}px;");
        else if (node.CornerRadius > 0)
            sb.AppendLine(inv, $"  border-radius: {Math.Round(node.CornerRadius)}px;");

        if (node.Opacity < 0.999)
            sb.AppendLine(inv, $"  opacity: {node.Opacity:0.##};");

        if (node.HasShadow)
            sb.AppendLine(inv, $"  box-shadow: 0px {Math.Round(node.ShadowOffsetY)}px {Math.Round(node.ShadowBlur)}px {node.ShadowColorHex};");

        if (Math.Abs(node.Rotation) > 0.01)
            sb.AppendLine(inv, $"  transform: rotate({node.Rotation:0.#}deg);");

        if (!string.IsNullOrWhiteSpace(node.Text))
        {
            sb.AppendLine(inv, $"  color: {node.TextColorHex};");
            sb.AppendLine(inv, $"  font-family: '{node.FontFamily}', sans-serif;");
            sb.AppendLine(inv, $"  font-size: {node.FontSize:0.#}px;");
            if (node.Bold) sb.AppendLine("  font-weight: 700;");
            if (node.Italic) sb.AppendLine("  font-style: italic;");
        }

        sb.Append('}');
        return sb.ToString();
    }

    private static string SanitizeCssClass(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "layer";
        var sb = new StringBuilder();
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (ch is ' ' or '-' or '_') sb.Append('-');
        }
        var res = sb.ToString().Trim('-');
        if (string.IsNullOrEmpty(res) || char.IsDigit(res[0]))
            res = "layer-" + res;
        return res;
    }
}
