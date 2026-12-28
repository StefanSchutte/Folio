using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Folio.Diff.Core.Models;

namespace Folio.Diff.UI.Controls;

/// <summary>
/// Renders a single diff line with inline word/token-level highlight runs AND lightweight
/// syntax coloring (keywords, strings, comments, numbers) like VS Code / Beyond Compare.
/// </summary>
public sealed partial class DiffHighlightBlock : TextBlock
{
    private static readonly IBrush AddedTokenBg = new SolidColorBrush(Color.Parse("#5E34D399"));
    private static readonly IBrush RemovedTokenBg = new SolidColorBrush(Color.Parse("#5EF87171"));
    private static readonly IBrush KeywordFg = new SolidColorBrush(Color.Parse("#93C5FD"));
    private static readonly IBrush StringFg = new SolidColorBrush(Color.Parse("#FDBA74"));
    private static readonly IBrush CommentFg = new SolidColorBrush(Color.Parse("#64748B"));
    private static readonly IBrush NumberFg = new SolidColorBrush(Color.Parse("#C4B5FD"));

    [GeneratedRegex(@"(//.*$|--\s.*$|#.*$)|(""[^""\\]*(?:\\.[^""\\]*)*""|'[^'\\]*(?:\\.[^'\\]*)*')|\b(public|private|protected|internal|static|readonly|sealed|class|struct|record|interface|enum|namespace|using|return|if|else|for|foreach|while|switch|case|break|continue|new|var|void|int|long|double|float|decimal|bool|string|async|await|try|catch|finally|throw|true|false|null|const|let|function|import|export|def|from|SELECT|FROM|WHERE|JOIN|INSERT|UPDATE|DELETE)\b|\b\d+(?:\.\d+)?\b", RegexOptions.CultureInvariant)]
    private static partial Regex SyntaxTokenRegex();

    public static readonly StyledProperty<IReadOnlyList<InlineDiffSpan>?> SpansProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, IReadOnlyList<InlineDiffSpan>?>(nameof(Spans));

    public static readonly StyledProperty<string?> FallbackTextProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, string?>(nameof(FallbackText));

    public static readonly StyledProperty<bool> IsAddedSideProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, bool>(nameof(IsAddedSide));

    public static readonly StyledProperty<bool> ShowWhitespaceProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, bool>(nameof(ShowWhitespace));

    public static readonly StyledProperty<bool> DisableSyntaxColoringProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, bool>(nameof(DisableSyntaxColoring));

    public IReadOnlyList<InlineDiffSpan>? Spans
    {
        get => GetValue(SpansProperty);
        set => SetValue(SpansProperty, value);
    }

    public string? FallbackText
    {
        get => GetValue(FallbackTextProperty);
        set => SetValue(FallbackTextProperty, value);
    }

    public bool IsAddedSide
    {
        get => GetValue(IsAddedSideProperty);
        set => SetValue(IsAddedSideProperty, value);
    }

    public bool ShowWhitespace
    {
        get => GetValue(ShowWhitespaceProperty);
        set => SetValue(ShowWhitespaceProperty, value);
    }

    public bool DisableSyntaxColoring
    {
        get => GetValue(DisableSyntaxColoringProperty);
        set => SetValue(DisableSyntaxColoringProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SpansProperty ||
            change.Property == FallbackTextProperty ||
            change.Property == IsAddedSideProperty ||
            change.Property == ShowWhitespaceProperty ||
            change.Property == DisableSyntaxColoringProperty)
        {
            RebuildInlines();
        }
    }

    private string FormatText(string text)
        => ShowWhitespace ? text.Replace('\t', '→').Replace(' ', '·') : text;

    private void RebuildInlines()
    {
        var spans = Spans;
        Text = null;
        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();

        var plainOnly = DisableSyntaxColoring;
        if (spans is null || spans.Count == 0)
        {
            var txt = FormatText(FallbackText ?? string.Empty);
            if (plainOnly) { if (!string.IsNullOrEmpty(txt)) inlines.Add(new Run(txt)); }
            else AppendSyntaxRuns(inlines, txt, bg: null);
            return;
        }

        var highlightBrush = IsAddedSide ? AddedTokenBg : RemovedTokenBg;
        foreach (var span in spans)
        {
            var txt = FormatText(span.Text);
            if (plainOnly)
            {
                if (string.IsNullOrEmpty(txt)) continue;
                var run = new Run(txt);
                if (span.IsChanged)
                {
                    run.Background = highlightBrush;
                    run.FontWeight = FontWeight.Bold;
                }
                inlines.Add(run);
            }
            else
            {
                AppendSyntaxRuns(inlines, txt, span.IsChanged ? highlightBrush : null);
            }
        }
    }

    private static void AppendSyntaxRuns(InlineCollection inlines, string text, IBrush? bg)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (text.Length > 400)
        {
            var plain = new Run(text);
            if (bg is not null) plain.Background = bg;
            inlines.Add(plain);
            return;
        }

        var pos = 0;
        foreach (Match m in SyntaxTokenRegex().Matches(text))
        {
            if (m.Index > pos)
            {
                var r = new Run(text[pos..m.Index]);
                if (bg is not null) r.Background = bg;
                inlines.Add(r);
            }

            var tok = new Run(m.Value);
            if (bg is not null) tok.Background = bg;
            if (m.Groups[1].Success) tok.Foreground = CommentFg;
            else if (m.Groups[2].Success) tok.Foreground = StringFg;
            else if (m.Groups[3].Success) tok.Foreground = KeywordFg;
            else tok.Foreground = NumberFg;
            inlines.Add(tok);
            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
        {
            var tail = new Run(text[pos..]);
            if (bg is not null) tail.Background = bg;
            inlines.Add(tail);
        }
    }
}
