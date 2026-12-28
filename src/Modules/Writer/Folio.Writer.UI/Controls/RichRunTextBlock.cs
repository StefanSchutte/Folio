using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Folio.Writer.Core.Models;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Renders mixed inline-styled WriterInlineRun spans (bold, italic, underline, strike, color,
/// highlight, superscript/subscript, hyperlinks, and Track Changes insertions/deletions)
/// inside a single paragraph when the block is not actively being edited in the TextBox.
/// </summary>
public sealed class RichRunTextBlock : TextBlock
{
    public static readonly StyledProperty<IReadOnlyList<WriterInlineRun>?> RunsProperty =
        AvaloniaProperty.Register<RichRunTextBlock, IReadOnlyList<WriterInlineRun>?>(nameof(Runs));

    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<RichRunTextBlock, int>(nameof(RenderVersion));

    public static readonly StyledProperty<bool> IsDarkPaperProperty =
        AvaloniaProperty.Register<RichRunTextBlock, bool>(nameof(IsDarkPaper));

    public static readonly StyledProperty<double> FirstLineIndentPixelsProperty =
        AvaloniaProperty.Register<RichRunTextBlock, double>(nameof(FirstLineIndentPixels));

    public static readonly StyledProperty<IReadOnlyList<double>?> TabStopsPtProperty =
        AvaloniaProperty.Register<RichRunTextBlock, IReadOnlyList<double>?>(nameof(TabStopsPt));

    static RichRunTextBlock()
    {
        RunsProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        RenderVersionProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        IsDarkPaperProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        FirstLineIndentPixelsProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        TabStopsPtProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
    }

    public RichRunTextBlock()
    {
        TextWrapping = TextWrapping.Wrap;
        PointerPressed += OnPointerPressed;
    }

    public bool IsDarkPaper
    {
        get => GetValue(IsDarkPaperProperty);
        set => SetValue(IsDarkPaperProperty, value);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;
        var url = Runs?.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.HyperlinkUrl))?.HyperlinkUrl;
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
                e.Handled = true;
            }
            catch { /* ignore launch failure */ }
        }
    }

    public IReadOnlyList<WriterInlineRun>? Runs
    {
        get => GetValue(RunsProperty);
        set => SetValue(RunsProperty, value);
    }

    public int RenderVersion
    {
        get => GetValue(RenderVersionProperty);
        set => SetValue(RenderVersionProperty, value);
    }

    public double FirstLineIndentPixels
    {
        get => GetValue(FirstLineIndentPixelsProperty);
        set => SetValue(FirstLineIndentPixelsProperty, value);
    }

    public IReadOnlyList<double>? TabStopsPt
    {
        get => GetValue(TabStopsPtProperty);
        set => SetValue(TabStopsPtProperty, value);
    }

    private void Rebuild()
    {
        Inlines?.Clear();
        if (Runs is not { Count: > 0 } runs || Inlines is null)
            return;

        if (FirstLineIndentPixels > 0.5)
        {
            Inlines.Add(new InlineUIContainer
            {
                Child = new Border { Width = FirstLineIndentPixels, Height = 1, Background = Brushes.Transparent }
            });
        }

        var stops = TabStopsPt is { Count: > 0 } ? TabStopsPt.OrderBy(t => t).ToList() : null;
        var colPt = FirstLineIndentPixels * (72.0 / 96.0);

        foreach (var r in runs)
        {
            var expandedText = ExpandTabs(r.Text, stops, ref colPt);
            var span = new Run(expandedText)
            {
                FontWeight = r.Bold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = r.Italic ? FontStyle.Italic : FontStyle.Normal
            };

            if (r.ScriptMode != WriterScriptMode.Normal)
            {
                span.FontSize = Math.Max(8.5, FontSize * 0.72);
                span.BaselineAlignment = r.ScriptMode == WriterScriptMode.Superscript
                    ? BaselineAlignment.Superscript
                    : BaselineAlignment.Subscript;
            }

            if (r.RevisionKind == WriterRevisionKind.Inserted)
            {
                span.Foreground = new SolidColorBrush(Color.Parse("#047857"));
                span.Background = new SolidColorBrush(Color.Parse("#D1FAE5"));
            }
            else if (r.RevisionKind == WriterRevisionKind.Deleted)
            {
                span.Foreground = new SolidColorBrush(Color.Parse("#DC2626"));
                span.Background = new SolidColorBrush(Color.Parse("#FEE2E2"));
            }
            else if (!string.IsNullOrWhiteSpace(r.HyperlinkUrl))
            {
                span.Foreground = new SolidColorBrush(Color.Parse(IsDarkPaper ? "#60A5FA" : "#2563EB"));
            }
            else if (IsDarkPaper)
            {
                if (!string.IsNullOrWhiteSpace(r.TextColorHex) && Color.TryParse(r.TextColorHex, out var fg) && (fg.R + fg.G + fg.B) > 220)
                    span.Foreground = new SolidColorBrush(fg);
                else
                    span.Foreground = new SolidColorBrush(Color.Parse("#E2E8F0"));
            }
            else if (!string.IsNullOrWhiteSpace(r.TextColorHex) && Color.TryParse(r.TextColorHex, out var fg))
            {
                span.Foreground = new SolidColorBrush(fg);
            }

            if (r.RevisionKind == WriterRevisionKind.None &&
                !string.IsNullOrWhiteSpace(r.HighlightHex) && Color.TryParse(r.HighlightHex, out var bg))
            {
                span.Background = new SolidColorBrush(bg);
            }

            var wantUnderline = r.Underline || !string.IsNullOrWhiteSpace(r.HyperlinkUrl) || r.RevisionKind == WriterRevisionKind.Inserted;
            var wantStrike = r.Strikethrough || r.RevisionKind == WriterRevisionKind.Deleted;
            if (wantUnderline || wantStrike)
            {
                var decs = new TextDecorationCollection();
                if (wantUnderline) decs.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
                if (wantStrike) decs.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
                span.TextDecorations = decs;
            }

            Inlines.Add(span);
        }
    }

    private static string ExpandTabs(string text, List<double>? stops, ref double colPt)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (!text.Contains('\t'))
        {
            colPt += text.Length * 5.2;
            return text;
        }
        var sb = new System.Text.StringBuilder(text.Length + 12);
        foreach (var ch in text)
        {
            if (ch == '\t')
            {
                var curCol = colPt;
                var nextStop = (Math.Floor(curCol / 36.0) + 1) * 36.0;
                if (stops is { Count: > 0 })
                {
                    foreach (var st in stops)
                    {
                        if (st > curCol + 4) { nextStop = st; break; }
                    }
                }
                if (nextStop <= curCol) nextStop = curCol + 36.0;
                var spaces = Math.Clamp((int)Math.Round((nextStop - curCol) / 4.2), 2, 24);
                sb.Append(' ', spaces);
                colPt = nextStop;
            }
            else
            {
                sb.Append(ch);
                colPt = ch == '\n' ? 0 : colPt + 5.2;
            }
        }
        return sb.ToString();
    }
}
