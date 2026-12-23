using Folio.Slides.Core.Models;

namespace Folio.Slides.Core.Services;

/// <summary>
/// Converts a Markdown outline into a styled widescreen 16:9 <see cref="SlideDeckModel"/>.
/// Splits slides on horizontal rules (<c>---</c>) or H1/H2 headings, mapping bullets,
/// blockquotes, and GFM tables into native slide elements.
/// </summary>
public static class MarkdownToSlidesImporter
{
    public static SlideDeckModel BuildDeck(string markdown, string themeName = "Midnight", string defaultTitle = "Imported Deck")
    {
        var theme = SlideThemePalette.Get(themeName);
        var deck = new SlideDeckModel
        {
            Title = defaultTitle,
            ThemeName = theme.Name,
            ShowSlideNumbers = true
        };

        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var sections = SplitIntoSections(lines);
        if (sections.Count == 0)
        {
            deck.Slides.Add(SlideLayoutFactory.Create("title", theme));
            return deck;
        }

        for (var i = 0; i < sections.Count; i++)
        {
            var sec = sections[i];
            if (i == 0 && !string.IsNullOrWhiteSpace(sec.Title))
                deck.Title = sec.Title;

            var slide = new SlidePage { BackgroundHex = theme.BackgroundHex, Notes = sec.Notes };
            var isHero = i == 0 && sec.TableRows.Count == 0 && sec.Bullets.Count <= 2;

            if (isHero)
            {
                slide.Elements.Add(new SlideElement
                {
                    Kind = SlideElementKind.Text,
                    X = 0.08, Y = 0.28, Width = 0.84, Height = 0.18,
                    Text = string.IsNullOrWhiteSpace(sec.Title) ? defaultTitle : sec.Title,
                    FontSize = 44, Bold = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center
                });
                var sub = string.Join("\n", sec.BodyLines.Concat(sec.Bullets.Select(b => "• " + b)));
                if (!string.IsNullOrWhiteSpace(sub))
                {
                    slide.Elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Text,
                        X = 0.14, Y = 0.50, Width = 0.72, Height = 0.22,
                        Text = sub, FontSize = 20, TextColorHex = theme.BodyHex, Alignment = SlideAlignment.Center
                    });
                }
            }
            else
            {
                var contentTop = 0.10;
                if (!string.IsNullOrWhiteSpace(sec.Title))
                {
                    slide.Elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Text,
                        X = 0.06, Y = 0.07, Width = 0.88, Height = 0.12,
                        Text = sec.Title, FontSize = 32, Bold = true, TextColorHex = theme.TitleHex
                    });
                    slide.Elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Rectangle,
                        X = 0.06, Y = 0.19, Width = 0.10, Height = 0.010,
                        FillColorHex = theme.AccentHex, CornerRadius = 3
                    });
                    contentTop = 0.24;
                }

                if (sec.TableRows.Count > 0)
                {
                    slide.Elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Table,
                        X = 0.06, Y = contentTop, Width = 0.88, Height = Math.Clamp(0.10 * sec.TableRows.Count, 0.28, 0.62),
                        FontSize = 14, TextColorHex = theme.TitleHex, FillColorHex = theme.SurfaceHex, StrokeColorHex = theme.AccentHex,
                        TableRows = sec.TableRows
                    });
                }
                else if (!string.IsNullOrWhiteSpace(sec.Quote) && sec.Bullets.Count == 0 && sec.BodyLines.Count == 0)
                {
                    slide.Elements.Add(new SlideElement
                    {
                        Kind = SlideElementKind.Text,
                        X = 0.10, Y = 0.30, Width = 0.80, Height = 0.42,
                        Text = $"“{sec.Quote}”", FontSize = 30, Italic = true, TextColorHex = theme.TitleHex, Alignment = SlideAlignment.Center
                    });
                }
                else
                {
                    var textParts = new List<string>();
                    textParts.AddRange(sec.BodyLines);
                    textParts.AddRange(sec.Bullets.Select(b => "• " + b));
                    if (!string.IsNullOrWhiteSpace(sec.Quote))
                        textParts.Add($"“{sec.Quote}”");

                    if (textParts.Count > 0)
                    {
                        slide.Elements.Add(new SlideElement
                        {
                            Kind = SlideElementKind.Text,
                            X = 0.06, Y = contentTop, Width = 0.88, Height = Math.Max(0.25, 0.86 - contentTop),
                            Text = string.Join("\n", textParts),
                            FontSize = textParts.Count > 6 ? 16 : 20,
                            TextColorHex = theme.BodyHex
                        });
                    }
                }
            }

            deck.Slides.Add(slide);
        }

        return deck;
    }

    private sealed class Section
    {
        public string Title { get; set; } = string.Empty;
        public List<string> BodyLines { get; } = [];
        public List<string> Bullets { get; } = [];
        public string Quote { get; set; } = string.Empty;
        public string Notes { get; set; } = string.Empty;
        public List<List<string>> TableRows { get; } = [];
        public bool HasContent => !string.IsNullOrWhiteSpace(Title) || BodyLines.Count > 0 || Bullets.Count > 0 || !string.IsNullOrWhiteSpace(Quote) || TableRows.Count > 0;
    }

    private static List<Section> SplitIntoSections(string[] lines)
    {
        var result = new List<Section>();
        var current = new Section();
        var inCode = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                current.BodyLines.Add("  " + line);
                continue;
            }

            if (trimmed is "---" or "***" or "___")
            {
                if (current.HasContent) { result.Add(current); current = new Section(); }
                continue;
            }

            if (trimmed.StartsWith("# ", StringComparison.Ordinal) || trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                if (current.HasContent) { result.Add(current); current = new Section(); }
                current.Title = trimmed.TrimStart('#').Trim();
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                current.BodyLines.Add(trimmed[4..].Trim());
                continue;
            }

            if (trimmed.StartsWith("Notes:", StringComparison.OrdinalIgnoreCase))
            {
                current.Notes = string.IsNullOrEmpty(current.Notes) ? trimmed[6..].Trim() : current.Notes + "\n" + trimmed[6..].Trim();
                continue;
            }

            if (trimmed.StartsWith('|') && trimmed.EndsWith('|'))
            {
                var cells = trimmed.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                if (cells.All(c => c.All(ch => ch is '-' or ':' or ' '))) continue; // separator row
                if (cells.Count > 0) current.TableRows.Add(cells);
                continue;
            }

            if (trimmed.StartsWith("> ", StringComparison.Ordinal))
            {
                var q = trimmed[2..].Trim();
                current.Quote = string.IsNullOrEmpty(current.Quote) ? q : current.Quote + " " + q;
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                current.Bullets.Add(trimmed[2..].Trim());
                continue;
            }

            if (!string.IsNullOrWhiteSpace(trimmed))
                current.BodyLines.Add(trimmed);
        }

        if (current.HasContent)
            result.Add(current);

        return result;
    }
}
