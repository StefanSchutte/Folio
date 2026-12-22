using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Folio.Writer.Core.Models;

namespace Folio.Writer.UI.Controls;

/// <summary>
/// Renders mixed inline-styled WriterInlineRun spans (bold, italic, underline, strike, color, highlight)
/// inside a single paragraph when the block is not actively being edited in the TextBox.
/// </summary>
public sealed class RichRunTextBlock : TextBlock
{
    public static readonly StyledProperty<IReadOnlyList<WriterInlineRun>?> RunsProperty =
        AvaloniaProperty.Register<RichRunTextBlock, IReadOnlyList<WriterInlineRun>?>(nameof(Runs));

    public static readonly StyledProperty<int> RenderVersionProperty =
        AvaloniaProperty.Register<RichRunTextBlock, int>(nameof(RenderVersion));

    static RichRunTextBlock()
    {
        RunsProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
        RenderVersionProperty.Changed.AddClassHandler<RichRunTextBlock>((tb, _) => tb.Rebuild());
    }

    public RichRunTextBlock()
    {
        TextWrapping = TextWrapping.Wrap;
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

            if (!string.IsNullOrWhiteSpace(r.TextColorHex) && Color.TryParse(r.TextColorHex, out var fg))
                span.Foreground = new SolidColorBrush(fg);

            if (!string.IsNullOrWhiteSpace(r.HighlightHex) && Color.TryParse(r.HighlightHex, out var bg))
                span.Background = new SolidColorBrush(bg);

            if (r.Underline || r.Strikethrough)
            {
                var decs = new TextDecorationCollection();
                if (r.Underline) decs.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
                if (r.Strikethrough) decs.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
                span.TextDecorations = decs;
            }

            Inlines.Add(span);
        }
    }
}
