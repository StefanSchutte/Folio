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
    Zoom,
    Morph
}

public sealed record SlideComment(string Id, string Author, string Text, DateTimeOffset CreatedUtc, bool Resolved = false);

public sealed record SlideMasterSettings(
    string BrandFontFamily = "Segoe UI",
    string HeaderBrandText = "",
    string FooterText = "",
    string AccentHex = "#2DD4BF");

public enum SlideChartKind
{
    Bar,
    StackedBar,
    Line,
    Pie,
    Donut
}

public sealed record SlideChartItem(string Label, double Value, string ColorHex);

public sealed record SlideChartSeries(string Name, string ColorHex, List<double> Values)
{
    public SlideChartSeries DeepCopy() => new(Name, ColorHex, [.. Values]);
}

public sealed record SlideTextRun(
    string Text,
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    string? ColorHex = null,
    string? HyperlinkUrl = null);

public static class SlideRichTextParser
{
    /// <summary>
    /// Resolves paragraph-grouped rich inline runs for a slide element.
    /// Uses explicit <see cref="SlideElement.RichRuns"/> when present, otherwise parses inline rich markup
    /// (<c>**bold**</c>, <c>*italic*</c>, <c>__underline__</c>, <c>[label](url)</c>, <c>[#HEX]text[/]</c>).
    /// </summary>
    public static List<List<SlideTextRun>> GetParagraphs(SlideElement el)
    {
        if (el.RichRuns.Count > 0)
        {
            var paras = new List<List<SlideTextRun>> { new() };
            foreach (var run in el.RichRuns)
            {
                var parts = (run.Text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) paras.Add([]);
                    if (parts[i].Length > 0 || parts.Length == 1)
                        paras[^1].Add(run with { Text = parts[i] });
                }
            }
            return paras;
        }

        var result = new List<List<SlideTextRun>>();
        var lines = (el.Text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var line in lines)
            result.Add(ParseInlineLine(line, el.Bold, el.Italic, el.Underline, el.TextColorHex));
        return result;
    }

    public static List<SlideTextRun> ParseInlineLine(string line, bool baseBold, bool baseItalic, bool baseUnderline, string baseColorHex)
    {
        var runs = new List<SlideTextRun>();
        if (string.IsNullOrEmpty(line))
        {
            runs.Add(new SlideTextRun(string.Empty, baseBold, baseItalic, baseUnderline, baseColorHex));
            return runs;
        }

        var i = 0;
        var plainStart = 0;
        void FlushPlain(int end)
        {
            if (end > plainStart)
                runs.Add(new SlideTextRun(line[plainStart..end], baseBold, baseItalic, baseUnderline, baseColorHex));
        }

        while (i < line.Length)
        {
            // Bold: **text**
            if (i + 1 < line.Length && line[i] == '*' && line[i + 1] == '*')
            {
                var close = line.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain(i);
                    runs.Add(new SlideTextRun(line[(i + 2)..close], true, baseItalic, baseUnderline, baseColorHex));
                    i = close + 2;
                    plainStart = i;
                    continue;
                }
            }

            // Underline: __text__
            if (i + 1 < line.Length && line[i] == '_' && line[i + 1] == '_')
            {
                var close = line.IndexOf("__", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushPlain(i);
                    runs.Add(new SlideTextRun(line[(i + 2)..close], baseBold, baseItalic, true, baseColorHex));
                    i = close + 2;
                    plainStart = i;
                    continue;
                }
            }

            // Italic: *text*
            if (line[i] == '*' && (i + 1 >= line.Length || line[i + 1] != '*'))
            {
                var close = line.IndexOf('*', i + 1);
                if (close > i + 1)
                {
                    FlushPlain(i);
                    runs.Add(new SlideTextRun(line[(i + 1)..close], baseBold, true, baseUnderline, baseColorHex));
                    i = close + 1;
                    plainStart = i;
                    continue;
                }
            }

            // Color tag: [#RRGGBB]text[/]
            if (line[i] == '[' && i + 8 < line.Length && line[i + 1] == '#' && line[i + 8] == ']')
            {
                var hex = line[(i + 1)..(i + 8)];
                var close = line.IndexOf("[/]", i + 9, StringComparison.Ordinal);
                if (close > i + 9)
                {
                    FlushPlain(i);
                    runs.Add(new SlideTextRun(line[(i + 9)..close], baseBold, baseItalic, baseUnderline, hex));
                    i = close + 3;
                    plainStart = i;
                    continue;
                }
            }

            // Hyperlink: [label](url)
            if (line[i] == '[')
            {
                var mid = line.IndexOf("](", i + 1, StringComparison.Ordinal);
                if (mid > i + 1)
                {
                    var close = line.IndexOf(')', mid + 2);
                    if (close > mid + 2)
                    {
                        var label = line[(i + 1)..mid];
                        var url = line[(mid + 2)..close];
                        FlushPlain(i);
                        runs.Add(new SlideTextRun(label, baseBold, baseItalic, true, "#38BDF8", url));
                        i = close + 1;
                        plainStart = i;
                        continue;
                    }
                }
            }

            i++;
        }

        FlushPlain(line.Length);
        return runs;
    }

    public static string StripToPlainText(SlideElement el)
        => string.Join("\n", GetParagraphs(el).Select(p => string.Concat(p.Select(r => r.Text))));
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
    public SlideChartKind ChartKind { get; set; } = SlideChartKind.Bar;
    public List<SlideChartSeries> ChartSeries { get; set; } = [];
    public List<SlideTextRun> RichRuns { get; set; } = [];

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
        ChartData = ChartData.Select(d => d with { }).ToList(),
        ChartKind = ChartKind,
        ChartSeries = ChartSeries.Select(s => s.DeepCopy()).ToList(),
        RichRuns = RichRuns.Select(r => r with { }).ToList()
    };
}

public sealed class SlidePage
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string BackgroundHex { get; set; } = "#0F172A";
    public string Notes { get; set; } = string.Empty;
    public double RehearsedSeconds { get; set; }
    public List<SlideComment> Comments { get; } = [];
    public List<SlideElement> Elements { get; } = [];

    public SlidePage Clone(bool newIds = false)
    {
        var copy = new SlidePage
        {
            Id = newIds ? Guid.NewGuid().ToString("N") : Id,
            BackgroundHex = BackgroundHex,
            Notes = Notes,
            RehearsedSeconds = RehearsedSeconds
        };
        foreach (var c in Comments) copy.Comments.Add(c with { });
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
    public SlideMasterSettings Master { get; set; } = new();
    public List<SlidePage> Slides { get; } = [];

    public int ApplyMasterToAllSlides()
    {
        if (!string.IsNullOrWhiteSpace(Master.FooterText))
            FooterText = Master.FooterText;

        var updated = 0;
        foreach (var slide in Slides)
        {
            foreach (var el in slide.Elements)
            {
                if (!string.IsNullOrWhiteSpace(Master.BrandFontFamily))
                {
                    el.FontFamily = Master.BrandFontFamily;
                    updated++;
                }
            }

            if (!string.IsNullOrWhiteSpace(Master.HeaderBrandText))
            {
                var existingBrand = slide.Elements.FirstOrDefault(e => e.Kind == SlideElementKind.Text && e.Y <= 0.06 && e.FontSize <= 13);
                if (existingBrand is not null)
                    existingBrand.Text = Master.HeaderBrandText;
                else
                    slide.Elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Text,
                        X = 0.05, Y = 0.02, Width = 0.45, Height = 0.05,
                        Text = Master.HeaderBrandText,
                        FontFamily = Master.BrandFontFamily,
                        FontSize = 11,
                        Bold = true,
                        TextColorHex = Master.AccentHex
                    });
            }
        }
        return updated;
    }
}

public static class SlideSmartArtFactory
{
    public static List<SlideElement> Create(string kind, SlideThemePalette theme)
    {
        var elements = new List<SlideElement>();
        switch (kind.ToLowerInvariant())
        {
            case "process":
            {
                string[] steps = ["1. Discover", "2. Design", "3. Build", "4. Launch"];
                for (var i = 0; i < steps.Length; i++)
                {
                    var x = 0.06 + i * 0.23;
                    elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Rectangle,
                        X = x, Y = 0.36, Width = 0.19, Height = 0.26,
                        FillColorHex = i == steps.Length - 1 ? theme.AccentHex : theme.SurfaceHex,
                        StrokeColorHex = theme.AccentHex, CornerRadius = 10,
                        Text = steps[i], FontSize = 16, Bold = true,
                        TextColorHex = i == steps.Length - 1 ? "#0F172A" : theme.TitleHex,
                        Alignment = SlideAlignment.Center
                    });
                    if (i < steps.Length - 1)
                    {
                        elements.Add(new SlideElement
                        {
                            Kind = SlideElementKind.Arrow,
                            X = x + 0.192, Y = 0.46, Width = 0.036, Height = 0.06,
                            StrokeColorHex = theme.AccentHex, FillColorHex = theme.AccentHex
                        });
                    }
                }
                break;
            }
            case "timeline":
            {
                elements.Add(new SlideElement { Kind = SlideElementKind.Line, X = 0.08, Y = 0.48, Width = 0.84, Height = 0.04, StrokeColorHex = theme.AccentHex });
                string[] milestones = ["Q1\nKickoff", "Q2\nBeta", "Q3\nScale", "Q4\nGA"];
                for (var i = 0; i < milestones.Length; i++)
                {
                    var cx = 0.14 + i * 0.23;
                    elements.Add(new SlideElement { Kind = SlideElementKind.Ellipse, X = cx, Y = 0.45, Width = 0.055, Height = 0.10, FillColorHex = theme.AccentHex });
                    elements.Add(new SlideElement { Kind = SlideElementKind.Text, X = cx - 0.06, Y = i % 2 == 0 ? 0.24 : 0.58, Width = 0.18, Height = 0.16, Text = milestones[i], FontSize = 15, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
                }
                break;
            }
            case "funnel":
            {
                string[] stages = ["Awareness — 10,000", "Qualified — 3,200", "Proposal — 950", "Closed Won — 340"];
                for (var i = 0; i < stages.Length; i++)
                {
                    var w = 0.72 - i * 0.12;
                    elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Rectangle,
                        X = (1.0 - w) / 2.0, Y = 0.24 + i * 0.15, Width = w, Height = 0.12,
                        FillColorHex = i == 3 ? theme.AccentHex : theme.SurfaceHex,
                        StrokeColorHex = theme.AccentHex, CornerRadius = 8,
                        Text = stages[i], FontSize = 15, Bold = true,
                        TextColorHex = i == 3 ? "#0F172A" : theme.TitleHex,
                        Alignment = SlideAlignment.Center
                    });
                }
                break;
            }
            default: // OrgChart
            {
                elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = 0.37, Y = 0.18, Width = 0.26, Height = 0.16, FillColorHex = theme.AccentHex, CornerRadius = 10, Text = "Executive Lead", FontSize = 16, Bold = true, TextColorHex = "#0F172A", Alignment = SlideAlignment.Center });
                string[] teams = ["Engineering", "Product Design", "Operations"];
                for (var i = 0; i < teams.Length; i++)
                {
                    var x = 0.08 + i * 0.30;
                    elements.Add(new SlideElement { Kind = SlideElementKind.Rectangle, X = x, Y = 0.54, Width = 0.24, Height = 0.18, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex, CornerRadius = 10, Text = teams[i], FontSize = 15, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center });
                }
                break;
            }
        }
        return elements;
    }
}

public static class SlideMorphInterpolator
{
    /// <summary>
    /// Computes a smoothly interpolated intermediate slide between <paramref name="from"/> and <paramref name="to"/> at progress <paramref name="t"/> in [0..1].
    /// Matches elements with identical Kind + Text (or same index &amp; Kind) for PowerPoint Morph-style motion.
    /// </summary>
    public static SlidePage Interpolate(SlidePage from, SlidePage to, double t)
    {
        var eased = t * t * (3.0 - 2.0 * t); // smoothstep
        var frame = new SlidePage { BackgroundHex = eased < 0.5 ? from.BackgroundHex : to.BackgroundHex };
        var usedFrom = new HashSet<int>();

        for (var i = 0; i < to.Elements.Count; i++)
        {
            var dst = to.Elements[i];
            var matchIdx = -1;
            for (var j = 0; j < from.Elements.Count; j++)
            {
                if (usedFrom.Contains(j)) continue;
                var src = from.Elements[j];
                if (src.Kind == dst.Kind && !string.IsNullOrWhiteSpace(dst.Text) &&
                    string.Equals(src.Text, dst.Text, StringComparison.Ordinal))
                {
                    matchIdx = j;
                    break;
                }
            }
            if (matchIdx < 0 && i < from.Elements.Count && !usedFrom.Contains(i) && from.Elements[i].Kind == dst.Kind)
                matchIdx = i;

            var el = dst.Clone();
            if (matchIdx >= 0)
            {
                usedFrom.Add(matchIdx);
                var src = from.Elements[matchIdx];
                el.X = src.X + (dst.X - src.X) * eased;
                el.Y = src.Y + (dst.Y - src.Y) * eased;
                el.Width = src.Width + (dst.Width - src.Width) * eased;
                el.Height = src.Height + (dst.Height - src.Height) * eased;
                el.RotationDegrees = src.RotationDegrees + (dst.RotationDegrees - src.RotationDegrees) * eased;
                el.Opacity = src.Opacity + (dst.Opacity - src.Opacity) * eased;
            }
            else
            {
                el.Opacity = dst.Opacity * eased;
            }
            frame.Elements.Add(el);
        }

        return frame;
    }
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
