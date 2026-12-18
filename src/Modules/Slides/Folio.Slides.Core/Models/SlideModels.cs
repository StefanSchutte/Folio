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
    Image
}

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
    public double FontSize { get; set; } = 22;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public string TextColorHex { get; set; } = "#F8FAFC";
    public string? FillColorHex { get; set; }
    public string? StrokeColorHex { get; set; }
    public double CornerRadius { get; set; } = 10;
    public SlideAlignment Alignment { get; set; } = SlideAlignment.Left;
    public byte[]? ImageBytes { get; set; }

    public SlideElement Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        X = X,
        Y = Y,
        Width = Width,
        Height = Height,
        Text = Text,
        FontSize = FontSize,
        Bold = Bold,
        Italic = Italic,
        TextColorHex = TextColorHex,
        FillColorHex = FillColorHex,
        StrokeColorHex = StrokeColorHex,
        CornerRadius = CornerRadius,
        Alignment = Alignment,
        ImageBytes = ImageBytes is not null ? (byte[])ImageBytes.Clone() : null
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
        {
            var c = el.Clone();
            if (newIds) c = new SlideElement
            {
                Kind = c.Kind, X = c.X, Y = c.Y, Width = c.Width, Height = c.Height,
                Text = c.Text, FontSize = c.FontSize, Bold = c.Bold, Italic = c.Italic,
                TextColorHex = c.TextColorHex, FillColorHex = c.FillColorHex,
                StrokeColorHex = c.StrokeColorHex, CornerRadius = c.CornerRadius,
                Alignment = c.Alignment, ImageBytes = c.ImageBytes
            };
            copy.Elements.Add(c);
        }
        return copy;
    }
}

public sealed class SlideDeckModel
{
    public string Title { get; set; } = "Untitled Presentation";
    public string ThemeName { get; set; } = "Midnight";
    public List<SlidePage> Slides { get; } = [];
}
