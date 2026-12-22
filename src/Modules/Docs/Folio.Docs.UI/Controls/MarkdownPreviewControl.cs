using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;

namespace Folio.Docs.UI.Controls;

/// <summary>
/// Renders a parsed Markdown AST into crisp, theme-aware Avalonia typography controls
/// with interactive checkboxes, theme-adaptive syntax highlighting, and local images.
/// </summary>
public sealed class MarkdownPreviewControl : StackPanel
{
    public static readonly StyledProperty<string> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownPreviewControl, string>(nameof(Markdown), string.Empty);

    public static readonly StyledProperty<string?> BaseDirectoryProperty =
        AvaloniaProperty.Register<MarkdownPreviewControl, string?>(nameof(BaseDirectory));

    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");
    private readonly List<Bitmap> _loadedImages = [];

    public MarkdownPreviewControl()
    {
        Spacing = 12;
        ActualThemeVariantChanged += (_, _) => Rebuild();
        DetachedFromVisualTree += (_, _) => DisposeImages();
    }

    public event EventHandler<int>? TaskToggled;

    public string Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public string? BaseDirectory
    {
        get => GetValue(BaseDirectoryProperty);
        set => SetValue(BaseDirectoryProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == BaseDirectoryProperty)
            Rebuild();
    }

    private void DisposeImages()
    {
        foreach (var bmp in _loadedImages) bmp.Dispose();
        _loadedImages.Clear();
    }

    private void Rebuild()
    {
        DisposeImages();
        Children.Clear();
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        var globalTaskIndex = 0;
        var blocks = MarkdownParser.Parse(Markdown ?? string.Empty);
        if (blocks.Count == 0)
        {
            Children.Add(new TextBlock
            {
                Text = "Nothing to preview yet — start writing Markdown on the left.",
                FontSize = 13,
                FontStyle = FontStyle.Italic,
                Foreground = FindBrush("FolioTextMuted", Brushes.Gray)
            });
            return;
        }

        var textPrimary = FindBrush("FolioTextPrimary", Brushes.White);
        var textSecondary = FindBrush("FolioTextSecondary", Brushes.LightGray);
        var textMuted = FindBrush("FolioTextMuted", Brushes.Gray);
        var accent = FindBrush("FolioAccentBrush", Brushes.DodgerBlue);
        var accentSubtle = FindBrush("FolioAccentSubtleBg", Brushes.DarkSlateBlue);
        var surface = FindBrush("FolioSurfaceBg", Brushes.DimGray);
        var border = FindBrush("FolioBorderBrush", Brushes.Gray);

        foreach (var block in blocks)
        {
            switch (block)
            {
                case HeadingBlock h:
                {
                    var size = h.Level switch { 1 => 26.0, 2 => 19.0, 3 => 15.5, _ => 14.0 };
                    var tb = BuildInlineTextBlock(h.Inlines, size, FontWeight.SemiBold, textPrimary, accent, accentSubtle);
                    tb.Margin = new Thickness(0, h.Level == 1 ? 0 : 12, 0, h.Level <= 2 ? 2 : 0);
                    Children.Add(tb);
                    if (h.Level == 1)
                    {
                        Children.Add(new Border
                        {
                            Height = 1,
                            Background = border,
                            Margin = new Thickness(0, -4, 0, 4)
                        });
                    }
                    break;
                }

                case ParagraphBlock p:
                {
                    var tb = BuildInlineTextBlock(p.Inlines, 14, FontWeight.Normal, textSecondary, accent, accentSubtle);
                    tb.LineHeight = 23;
                    Children.Add(tb);
                    break;
                }

                case QuoteBlock q:
                {
                    var tb = BuildInlineTextBlock(q.Inlines, 13.5, FontWeight.Normal, textSecondary, accent, accentSubtle);
                    tb.FontStyle = FontStyle.Italic;
                    tb.LineHeight = 22;
                    Children.Add(new Border
                    {
                        BorderBrush = accent,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Background = surface,
                        CornerRadius = new CornerRadius(0, 6, 6, 0),
                        Padding = new Thickness(16, 11),
                        Child = tb
                    });
                    break;
                }

                case BulletListBlock bl:
                {
                    var list = new StackPanel { Spacing = 6 };
                    foreach (var item in bl.Items)
                    {
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("18,*") };
                        var dot = new TextBlock
                        {
                            Text = "•",
                            FontSize = 15,
                            Foreground = accent,
                            Margin = new Thickness(4, -1, 0, 0),
                            VerticalAlignment = VerticalAlignment.Top
                        };
                        var tb = BuildInlineTextBlock(item, 14, FontWeight.Normal, textSecondary, accent, accentSubtle);
                        tb.LineHeight = 22;
                        Grid.SetColumn(tb, 1);
                        row.Children.Add(dot);
                        row.Children.Add(tb);
                        list.Children.Add(row);
                    }
                    Children.Add(list);
                    break;
                }

                case OrderedListBlock ol:
                {
                    var list = new StackPanel { Spacing = 6 };
                    for (var idx = 0; idx < ol.Items.Count; idx++)
                    {
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*") };
                        var num = new TextBlock
                        {
                            Text = string.Create(CultureInfo.InvariantCulture, $"{idx + 1}."),
                            FontSize = 13,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = accent,
                            Margin = new Thickness(2, 1, 0, 0),
                            VerticalAlignment = VerticalAlignment.Top
                        };
                        var tb = BuildInlineTextBlock(ol.Items[idx], 14, FontWeight.Normal, textSecondary, accent, accentSubtle);
                        tb.LineHeight = 22;
                        Grid.SetColumn(tb, 1);
                        row.Children.Add(num);
                        row.Children.Add(tb);
                        list.Children.Add(row);
                    }
                    Children.Add(list);
                    break;
                }

                case CodeBlock cb:
                {
                    var container = new StackPanel { Spacing = 6 };
                    if (!string.IsNullOrWhiteSpace(cb.Language))
                    {
                        container.Children.Add(new TextBlock
                        {
                            Text = cb.Language.ToUpperInvariant(),
                            FontSize = 9.5,
                            FontWeight = FontWeight.Bold,
                            LetterSpacing = 0.8,
                            Foreground = textMuted
                        });
                    }
                    var codeTb = new TextBlock
                    {
                        FontFamily = MonoFont,
                        FontSize = 12.5,
                        LineHeight = 19,
                        TextWrapping = TextWrapping.NoWrap,
                        Foreground = textPrimary,
                        Inlines = new InlineCollection()
                    };
                    Folio.Docs.UI.Helpers.SyntaxHighlighter.PopulateInlines(codeTb.Inlines, cb.Code, cb.Language, textPrimary, isLight);
                    container.Children.Add(codeTb);
                    Children.Add(new Border
                    {
                        Background = surface,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(16, 12),
                        Child = new ScrollViewer
                        {
                            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                            Content = container
                        }
                    });
                    break;
                }

                case HorizontalRuleBlock:
                {
                    Children.Add(new Border
                    {
                        Height = 1,
                        Background = border,
                        Margin = new Thickness(0, 6)
                    });
                    break;
                }

                case ImageBlock imgBlock:
                {
                    var resolved = Path.IsPathRooted(imgBlock.Source)
                        ? imgBlock.Source
                        : (!string.IsNullOrEmpty(BaseDirectory) ? Path.Combine(BaseDirectory, imgBlock.Source) : imgBlock.Source);
                    if (File.Exists(resolved))
                    {
                        try
                        {
                            var bmp = new Bitmap(resolved);
                            _loadedImages.Add(bmp);
                            Children.Add(new Border
                            {
                                CornerRadius = new CornerRadius(8),
                                ClipToBounds = true,
                                BorderBrush = border,
                                BorderThickness = new Thickness(1),
                                Child = new Image { Source = bmp, Stretch = Stretch.Uniform, MaxHeight = 360 }
                            });
                            break;
                        }
                        catch { /* fall through to caption */ }
                    }
                    Children.Add(new Border
                    {
                        Background = surface,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8),
                        Child = new TextBlock { Text = $"Image: {imgBlock.AltText} ({imgBlock.Source})", FontSize = 12, Foreground = textMuted }
                    });
                    break;
                }

                case TaskListBlock tl:
                {
                    var list = new StackPanel { Spacing = 6 };
                    foreach (var item in tl.Items)
                    {
                        var taskIdx = globalTaskIndex++;
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*") };
                        var box = new Button
                        {
                            Width = 16,
                            Height = 16,
                            MinWidth = 16,
                            MinHeight = 16,
                            Padding = new Thickness(0),
                            CornerRadius = new CornerRadius(3),
                            Margin = new Thickness(0, 3, 0, 0),
                            VerticalAlignment = VerticalAlignment.Top,
                            HorizontalContentAlignment = HorizontalAlignment.Center,
                            VerticalContentAlignment = VerticalAlignment.Center,
                            Cursor = new Cursor(StandardCursorType.Hand),
                            BorderBrush = item.IsChecked ? accent : border,
                            BorderThickness = new Thickness(1.4),
                            Background = item.IsChecked ? accent : Brushes.Transparent,
                            Content = item.IsChecked ? new TextBlock { Text = "✓", FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = Brushes.White } : null
                        };
                        box.Click += (_, _) => TaskToggled?.Invoke(this, taskIdx);
                        var tb = BuildInlineTextBlock(item.Inlines, 14, FontWeight.Normal, item.IsChecked ? textMuted : textSecondary, accent, accentSubtle);
                        if (item.IsChecked) tb.TextDecorations = TextDecorations.Strikethrough;
                        tb.LineHeight = 22;
                        Grid.SetColumn(tb, 1);
                        row.Children.Add(box);
                        row.Children.Add(tb);
                        list.Children.Add(row);
                    }
                    Children.Add(list);
                    break;
                }

                case TableBlock table:
                {
                    var cols = Math.Max(1, table.Headers.Count);
                    var grid = new Grid { Margin = new Thickness(0, 4, 0, 10) };
                    for (var c = 0; c < cols; c++)
                        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    for (var c = 0; c < cols; c++)
                    {
                        var cell = new Border
                        {
                            Background = surface,
                            BorderBrush = border,
                            BorderThickness = new Thickness(c == 0 ? 1 : 0, 1, 1, 1),
                            Padding = new Thickness(10, 7),
                            Child = BuildInlineTextBlock(MarkdownParser.ParseInlines(table.Headers[c]), 12.5, FontWeight.SemiBold, textPrimary, accent, accentSubtle)
                        };
                        Grid.SetRow(cell, 0);
                        Grid.SetColumn(cell, c);
                        grid.Children.Add(cell);
                    }
                    for (var r = 0; r < table.Rows.Count; r++)
                    {
                        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                        for (var c = 0; c < cols; c++)
                        {
                            var txt = c < table.Rows[r].Count ? table.Rows[r][c] : string.Empty;
                            var cell = new Border
                            {
                                BorderBrush = border,
                                BorderThickness = new Thickness(c == 0 ? 1 : 0, 0, 1, 1),
                                Padding = new Thickness(10, 6),
                                Child = BuildInlineTextBlock(MarkdownParser.ParseInlines(txt), 12.5, FontWeight.Normal, textSecondary, accent, accentSubtle)
                            };
                            Grid.SetRow(cell, r + 1);
                            Grid.SetColumn(cell, c);
                            grid.Children.Add(cell);
                        }
                    }
                    Children.Add(grid);
                    break;
                }
            }
        }
    }

    private TextBlock BuildInlineTextBlock(
        IReadOnlyList<MarkdownInline> inlines,
        double fontSize,
        FontWeight baseWeight,
        IBrush baseBrush,
        IBrush accentBrush,
        IBrush codeBgBrush)
    {
        var primaryBrush = FindBrush("FolioTextPrimary", baseBrush);
        var tb = new TextBlock
        {
            FontSize = fontSize,
            FontWeight = baseWeight,
            Foreground = baseBrush,
            TextWrapping = TextWrapping.Wrap,
            Inlines = new InlineCollection()
        };

        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case TextInline t:
                    tb.Inlines.Add(new Run(t.Text));
                    break;
                case BoldInline b:
                    tb.Inlines.Add(new Run(b.Text) { FontWeight = FontWeight.SemiBold, Foreground = primaryBrush });
                    break;
                case ItalicInline it:
                    tb.Inlines.Add(new Run(it.Text) { FontStyle = FontStyle.Italic });
                    break;
                case StrikethroughInline st:
                    tb.Inlines.Add(new Run(st.Text) { TextDecorations = TextDecorations.Strikethrough });
                    break;
                case LinkInline lk:
                    tb.Inlines.Add(new Run(lk.Text) { Foreground = accentBrush, TextDecorations = TextDecorations.Underline });
                    break;
                case CodeInline c:
                    tb.Inlines.Add(new Run($" {c.Text} ")
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, fontSize - 1.5),
                        Foreground = accentBrush,
                        Background = codeBgBrush
                    });
                    break;
            }
        }

        return tb;
    }

    private IBrush FindBrush(string key, IBrush fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush)
            return brush;
        return fallback;
    }
}
