namespace Folio.Slides.Core.Models;

public sealed record SlideThemePalette(
    string Name,
    string BackgroundHex,
    string SurfaceHex,
    string AccentHex,
    string TitleHex,
    string BodyHex)
{
    public static IReadOnlyList<SlideThemePalette> All { get; } =
    [
        new("Midnight", "#0F172A", "#1E293B", "#2DD4BF", "#F8FAFC", "#CBD5E1"),
        new("Editorial", "#FFFFFF", "#F1F5F9", "#2563EB", "#0F172A", "#475569"),
        new("Emerald", "#06281E", "#0D3B2E", "#34D399", "#ECFDF5", "#A7F3D0"),
        new("Sunset", "#1F122B", "#311B47", "#F59E0B", "#FEF3C7", "#E9D5FF"),
        new("Ocean", "#0B192C", "#132A4A", "#38BDF8", "#F0F9FF", "#BAE6FD")
    ];

    public static SlideThemePalette Get(string? name)
        => All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

public enum SlideElementKind
{
    Text,
    Rectangle,
    Ellipse,
    Image,
    Table,
    Line,
    Arrow,
    Triangle,
    Callout,
    Chart
}

public enum SlideTransitionKind
{
    None,
    Fade,
    Slide,
    Zoom
}

public sealed record SlideChartItem(string Label, double Value, string ColorHex);

public enum SlideAlignment
{
    Left,
    Center,
    Right
}

/// <summary>
/// A single positioned element on a 16:9 slide using normalized [0..1] coordinates.
/// </summary>
public sealed class SlideElement
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public SlideElementKind Kind { get; set; } = SlideElementKind.Text;
    public double X { get; set; } = 0.1;
    public double Y { get; set; } = 0.1;
    public double Width { get; set; } = 0.4;
    public double Height { get; set; } = 0.15;
    public string Text { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 22;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public string TextColorHex { get; set; } = "#F8FAFC";
    public string? FillColorHex { get; set; }
    public string? StrokeColorHex { get; set; }
    public double CornerRadius { get; set; } = 10;
    public double Opacity { get; set; } = 1.0;
    public double RotationDegrees { get; set; }
    public int AnimationOrder { get; set; }
    public SlideAlignment Alignment { get; set; } = SlideAlignment.Left;
    public byte[]? ImageBytes { get; set; }
    public List<List<string>> TableRows { get; set; } = [];
    public List<SlideChartItem> ChartData { get; set; } = [];

    public SlideElement Clone(bool newId = false) => new()
    {
        Id = newId ? Guid.NewGuid().ToString("N") : Id,
        Kind = Kind,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        Text = Text,
        FontFamily = FontFamily,
        FontSize = FontSize,
        Bold = Bold,
        Italic = Italic,
        Underline = Underline,
        TextColorHex = TextColorHex,
        FillColorHex = FillColorHex,
        StrokeColorHex = StrokeColorHex,
        CornerRadius = CornerRadius,
        Opacity = Opacity,
        RotationDegrees = RotationDegrees,
        AnimationOrder = AnimationOrder,
        Alignment = Alignment,
        ImageBytes = ImageBytes is not null ? (byte[])ImageBytes.Clone() : null,
        TableRows = TableRows.Select(r => new List<string>(r)).ToList(),
        ChartData = ChartData.Select(d => d with { }).ToList()
    };
}

public sealed class SlidePage
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string BackgroundHex { get; set; } = "#0F172A";
    public string Notes { get; set; } = string.Empty;
    public List<SlideElement> Elements { get; } = [];

    public SlidePage Clone(bool newIds = false)
    {
        var copy = new SlidePage
        {
            Id = newIds ? Guid.NewGuid().ToString("N") : Id,
            BackgroundHex = BackgroundHex,
            Notes = Notes
        };
        foreach (var el in Elements)
            copy.Elements.Add(el.Clone(newIds));
        return copy;
    }
}

public sealed class SlideDeckModel
{
    public string Title { get; set; } = "Untitled Presentation";
    public string ThemeName { get; set; } = "Midnight";
    public SlideTransitionKind Transition { get; set; } = SlideTransitionKind.Fade;
    public bool ShowSlideNumbers { get; set; }
    public string FooterText { get; set; } = string.Empty;
    public List<SlidePage> Slides { get; } = [];
}

public static class SlideLayoutFactory
{
    public static SlidePage Create(string layoutName, SlideThemePalette theme)
    {
        var page = new SlidePage { BackgroundHex = theme.BackgroundHex };
        switch (layoutName.ToLowerInvariant())
        {
            case "title":
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.30, Width = 0.84, Height = 0.16, Text = "Presentation Title", FontSize = 44, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.15, Y = 0.50, Width = 0.70, Height = 0.10, Text = "Subtitle or presenter name", FontSize = 20, TextColorHex = theme.BodyHex, Alignment = SlideAlignment.Center });
                break;

            case "twocolumn":
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.06, Y = 0.08, Width = 0.88, Height = 0.12, Text = "Two-Column Overview", FontSize = 32, Bold = true, TextColorHex = theme.TitleHex });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.06, Y = 0.24, Width = 0.42, Height = 0.64, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, CornerRadius = 10, Text = "Left column key points", FontSize = 18, TextColorHex = theme.BodyHex });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.52, Y = 0.24, Width = 0.42, Height = 0.64, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, CornerRadius = 10, Text = "Right column key points", FontSize = 18, TextColorHex = theme.BodyHex });
                break;

            case "comparison":
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.06, Y = 0.08, Width = 0.88, Height = 0.11, Text = "Before vs. After", FontSize = 32, Bold = true, TextColorHex = theme.TitleHex });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.06, Y = 0.23, Width = 0.42, Height = 0.10, FillColorHex = theme.SurfaceHex, CornerRadius = 8, Text = "Option A", FontSize = 18, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.52, Y = 0.23, Width = 0.42, Height = 0.10, FillColorHex = theme.AccentHex, CornerRadius = 8, Text = "Option B (Recommended)", FontSize = 18, Bold = true, TextColorHex = "#0F172A", Alignment = SlideAlignment.Center });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.06, Y = 0.36, Width = 0.42, Height = 0.50, Text = "• Current baseline workflow\n• Higher overhead", FontSize = 16, TextColorHex = theme.BodyHex });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.52, Y = 0.36, Width = 0.42, Height = 0.50, Text = "• Faster local execution\n• Zero recurring cost", FontSize = 16, TextColorHex = theme.BodyHex });
                break;

            case "quote":
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.10, Y = 0.26, Width = 0.80, Height = 0.34, Text = "“Simplicity is the ultimate sophistication.”", FontSize = 34, Italic = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.20, Y = 0.64, Width = 0.60, Height = 0.08, Text = "— Attribution", FontSize = 18, TextColorHex = theme.AccentHex, Alignment = SlideAlignment.Center });
                break;

            case "blank":
                break;

            default: // TitleBody
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.10, Width = 0.84, Height = 0.12, Text = "Slide Title", FontSize = 34, Bold = true, TextColorHex = theme.TitleHex });
                page.Elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = 0.08, Y = 0.26, Width = 0.84, Height = 0.56, Text = "Double-click to edit, or drag elements with magnetic alignment guides.", FontSize = 18, TextColorHex = theme.BodyHex });
                break;
        }
        return page;
    }
}
