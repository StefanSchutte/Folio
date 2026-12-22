using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Folio.Diff.Core.Models;

namespace Folio.Diff.UI.Controls;

/// <summary>
/// Renders a single diff line with inline word/token-level highlight runs (GitHub / VS Code style).
/// </summary>
public sealed class DiffHighlightBlock : TextBlock
{
    private static readonly IBrush AddedTokenBg = new SolidColorBrush(Color.Parse("#5E34D399"));
    private static readonly IBrush RemovedTokenBg = new SolidColorBrush(Color.Parse("#5EF87171"));

    public static readonly StyledProperty<IReadOnlyList<InlineDiffSpan>?> SpansProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, IReadOnlyList<InlineDiffSpan>?>(nameof(Spans));

    public static readonly StyledProperty<string?> FallbackTextProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, string?>(nameof(FallbackText));

    public static readonly StyledProperty<bool> IsAddedSideProperty =
        AvaloniaProperty.Register<DiffHighlightBlock, bool>(nameof(IsAddedSide));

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

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SpansProperty ||
            change.Property == FallbackTextProperty ||
            change.Property == IsAddedSideProperty)
        {
            RebuildInlines();
        }
    }

    private void RebuildInlines()
    {
        var spans = Spans;
        if (spans is null || spans.Count == 0)
        {
            Inlines?.Clear();
            Text = FallbackText ?? string.Empty;
            return;
        }

        Text = null;
        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();
        var highlightBrush = IsAddedSide ? AddedTokenBg : RemovedTokenBg;
        foreach (var span in spans)
        {
            var run = new Run(span.Text);
            if (span.IsChanged)
                run.Background = highlightBrush;
            inlines.Add(run);
        }
    }
}
