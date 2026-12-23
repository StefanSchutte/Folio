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
    public event EventHandler<string>? LinkClicked;
    public event EventHandler<string>? WikiLinkClicked;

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
                case FrontmatterBlock fm:
                {
                    var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
                    foreach (var field in fm.Fields)
                    {
                        wrap.Children.Add(new Border
                        {
                            Background = accentSubtle,
                            BorderBrush = border,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(5),
                            Padding = new Thickness(8, 3),
                            Margin = new Thickness(0, 0, 6, 4),
                            Child = new TextBlock
                            {
                                FontSize = 11,
                                Inlines = new InlineCollection
                                {
                                    new Run($"{field.Key}: ") { FontWeight = FontWeight.SemiBold, Foreground = accent },
                                    new Run(field.Value) { Foreground = textPrimary }
                                }
                            }
                        });
                    }
                    Children.Add(new Border
                    {
                        Background = surface,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 8),
                        Child = wrap
                    });
                    break;
                }

                case CalloutBlock cb:
                {
                    var colorHex = cb.Kind switch
                    {
                        "TIP" => "#10B981",
                        "WARNING" => "#D97706",
                        "CAUTION" => "#DC2626",
                        "IMPORTANT" => "#8B5CF6",
                        _ => "#3B82F6"
                    };
                    var callBrush = new SolidColorBrush(Color.Parse(colorHex));
                    var stack = new StackPanel { Spacing = 4 };
                    stack.Children.Add(new TextBlock
                    {
                        Text = cb.Kind,
                        FontSize = 10.5,
                        FontWeight = FontWeight.Bold,
                        LetterSpacing = 0.8,
                        Foreground = callBrush
                    });
                    var tb = BuildInlineTextBlock(cb.Inlines, 13.5, FontWeight.Normal, textPrimary, accent, accentSubtle);
                    tb.LineHeight = 21;
                    stack.Children.Add(tb);
                    Children.Add(new Border
                    {
                        BorderBrush = callBrush,
                        BorderThickness = new Thickness(3.5, 0, 0, 0),
                        Background = surface,
                        CornerRadius = new CornerRadius(0, 7, 7, 0),
                        Padding = new Thickness(14, 10),
                        Child = stack
                    });
                    break;
                }

                case FootnoteDefinitionBlock fn:
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
                    row.Children.Add(new TextBlock
                    {
                        Text = $"[{fn.Id}]",
                        FontSize = 11.5,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = accent,
                        VerticalAlignment = VerticalAlignment.Top
                    });
                    var tb = BuildInlineTextBlock(fn.Inlines, 12.5, FontWeight.Normal, textMuted, accent, accentSubtle);
                    tb.LineHeight = 19;
                    Grid.SetColumn(tb, 1);
                    row.Children.Add(tb);
                    Children.Add(row);
                    break;
                }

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
                    for (var idx = 0; idx < bl.Items.Count; idx++)
                    {
                        var indent = bl.IndentLevels is not null && idx < bl.IndentLevels.Count ? bl.IndentLevels[idx] : 0;
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("18,*"), Margin = new Thickness(indent * 18, 0, 0, 0) };
                        var dot = new TextBlock
                        {
                            Text = indent == 0 ? "•" : indent == 1 ? "◦" : "▪",
                            FontSize = 15,
                            Foreground = accent,
                            Margin = new Thickness(4, -1, 0, 0),
                            VerticalAlignment = VerticalAlignment.Top
                        };
                        var tb = BuildInlineTextBlock(bl.Items[idx], 14, FontWeight.Normal, textSecondary, accent, accentSubtle);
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
                        var indent = ol.IndentLevels is not null && idx < ol.IndentLevels.Count ? ol.IndentLevels[idx] : 0;
                        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*"), Margin = new Thickness(indent * 18, 0, 0, 0) };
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
                case BoldItalicInline bi:
                    tb.Inlines.Add(new Run(bi.Text) { FontWeight = FontWeight.SemiBold, FontStyle = FontStyle.Italic, Foreground = primaryBrush });
                    break;
                case StrikethroughInline st:
                    tb.Inlines.Add(new Run(st.Text) { TextDecorations = TextDecorations.Strikethrough });
                    break;
                case FootnoteRefInline fn:
                    tb.Inlines.Add(new Run($"[{fn.Id}]") { FontSize = Math.Max(9.5, fontSize * 0.72), Foreground = accentBrush, BaselineAlignment = BaselineAlignment.Superscript });
                    break;
                case LinkInline lk:
                {
                    var linkBtn = new Button
                    {
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0),
                        MinHeight = 0,
                        MinWidth = 0,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = new TextBlock
                        {
                            Text = lk.Text,
                            FontSize = fontSize,
                            Foreground = accentBrush,
                            TextDecorations = TextDecorations.Underline
                        }
                    };
                    ToolTip.SetTip(linkBtn, lk.Url);
                    var url = lk.Url;
                    linkBtn.Click += (_, _) => LinkClicked?.Invoke(this, url);
                    tb.Inlines.Add(new InlineUIContainer(linkBtn));
                    break;
                }
                case WikiLinkInline wl:
                {
                    var wikiBrush = new SolidColorBrush(Color.Parse("#A78BFA"));
                    var wikiBtn = new Button
                    {
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0),
                        MinHeight = 0,
                        MinWidth = 0,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = new TextBlock
                        {
                            Text = wl.Display,
                            FontSize = fontSize,
                            Foreground = wikiBrush,
                            TextDecorations = TextDecorations.Underline
                        }
                    };
                    ToolTip.SetTip(wikiBtn, $"Open note: {wl.Target}");
                    var target = wl.Target;
                    wikiBtn.Click += (_, _) => WikiLinkClicked?.Invoke(this, target);
                    tb.Inlines.Add(new InlineUIContainer(wikiBtn));
                    break;
                }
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
