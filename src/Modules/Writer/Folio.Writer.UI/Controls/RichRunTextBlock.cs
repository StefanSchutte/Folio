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

    static RichRunTextBlock()
    {
        RunsProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        RenderVersionProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        IsDarkPaperProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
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
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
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

    private void Rebuild()
    {
        Inlines?.Clear();
        if (Runs is not { Count: > 0 } runs || Inlines is null)
            return;

        foreach (var r in runs)
        {
            var span = new Run(r.Text)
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
}
