using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;

namespace Folio.Docs.UI.Controls;

/// <summary>
/// Live Markdown syntax-highlighted text layer synchronized 1:1 with the editor TextBox
/// (headings, fenced code blocks, callouts, wikilinks/transclusions, inline code, bold/italic, tags).
/// </summary>
public sealed partial class MarkdownEditorHighlightControl : TextBlock
{
    public static readonly StyledProperty<string> SourceTextProperty =
        AvaloniaProperty.Register<MarkdownEditorHighlightControl, string>(nameof(SourceText), string.Empty);

    [GeneratedRegex(@"(`[^`\n]+`|!?\[\[[^\]\n]+\]\]|!?\[[^\]\n]+\]\([^\)\n]+\)|\*\*[^*\n]+\*\*|\*[^*\n]+\*|==[^=\n]+==|\$[^$\n]+\$|#[A-Za-z][A-Za-z0-9_-]*)")]
    private static partial Regex InlineTokenRegex();

    public MarkdownEditorHighlightControl()
    {
        IsHitTestVisible = false;
        TextWrapping = TextWrapping.Wrap;
        ActualThemeVariantChanged += (_, _) => Rebuild();
    }

    public string SourceText
    {
        get => GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceTextProperty)
            Rebuild();
    }

    private void Rebuild()
    {
        Inlines ??= new InlineCollection();
        Inlines.Clear();
        var text = SourceText ?? string.Empty;
        if (text.Length == 0) return;

        var isLight = ActualThemeVariant == ThemeVariant.Light;
        var baseBrush = FindBrush("FolioTextPrimary", isLight ? Brushes.Black : Brushes.White);
        var headingBrush = new SolidColorBrush(Color.Parse(isLight ? "#1D4ED8" : "#60A5FA"));
        var codeBrush = new SolidColorBrush(Color.Parse(isLight ? "#0F766E" : "#2DD4BF"));
        var wikiBrush = new SolidColorBrush(Color.Parse(isLight ? "#7C3AED" : "#C084FC"));
        var quoteBrush = new SolidColorBrush(Color.Parse(isLight ? "#64748B" : "#94A3B8"));
        var boldBrush = new SolidColorBrush(Color.Parse(isLight ? "#B45309" : "#FBBF24"));
        var taskBrush = new SolidColorBrush(Color.Parse(isLight ? "#059669" : "#34D399"));

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var inCodeFence = false;

        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) Inlines.Add(new Run("\n"));
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                Inlines.Add(new Run(line) { Foreground = codeBrush });
                continue;
            }

            if (inCodeFence)
            {
                Inlines.Add(new Run(line) { Foreground = codeBrush });
                continue;
            }

            if (trimmed.StartsWith('#') && trimmed.IndexOf(' ') is > 0 and <= 6)
            {
                Inlines.Add(new Run(line) { Foreground = headingBrush, FontWeight = FontWeight.SemiBold });
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                Inlines.Add(new Run(line) { Foreground = trimmed.Contains("[!", StringComparison.Ordinal) ? headingBrush : quoteBrush });
                continue;
            }

            if (trimmed.StartsWith("- [ ] ", StringComparison.Ordinal) || trimmed.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase))
            {
                var leadLen = line.Length - trimmed.Length;
                Inlines.Add(new Run(line[..(leadLen + 6)]) { Foreground = taskBrush });
                EmitInlineRuns(line[(leadLen + 6)..], baseBrush, codeBrush, wikiBrush, boldBrush);
                continue;
            }

            EmitInlineRuns(line, baseBrush, codeBrush, wikiBrush, boldBrush);
        }
    }

    private void EmitInlineRuns(string line, IBrush baseBrush, IBrush codeBrush, IBrush wikiBrush, IBrush boldBrush)
    {
        var cursor = 0;
        foreach (Match m in InlineTokenRegex().Matches(line))
        {
            if (m.Index > cursor)
                Inlines!.Add(new Run(line[cursor..m.Index]) { Foreground = baseBrush });

            var tok = m.Value;
            if (tok.StartsWith('`') || tok.StartsWith('$'))
                Inlines!.Add(new Run(tok) { Foreground = codeBrush });
            else if (tok.StartsWith("![[", StringComparison.Ordinal) || tok.StartsWith("[[", StringComparison.Ordinal) || tok.StartsWith('#'))
                Inlines!.Add(new Run(tok) { Foreground = wikiBrush });
            else if (tok.StartsWith("![", StringComparison.Ordinal) || tok.StartsWith('['))
                Inlines!.Add(new Run(tok) { Foreground = codeBrush });
            else if (tok.StartsWith("**", StringComparison.Ordinal))
                Inlines!.Add(new Run(tok) { Foreground = boldBrush });
            else if (tok.StartsWith("==", StringComparison.Ordinal))
                Inlines!.Add(new Run(tok) { Foreground = boldBrush });
            else
                Inlines!.Add(new Run(tok) { Foreground = baseBrush, FontStyle = FontStyle.Italic });

            cursor = m.Index + m.Length;
        }
        if (cursor < line.Length)
            Inlines!.Add(new Run(line[cursor..]) { Foreground = baseBrush });
    }

    private IBrush FindBrush(string key, IBrush fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush)
            return brush;
        return fallback;
    }
}
