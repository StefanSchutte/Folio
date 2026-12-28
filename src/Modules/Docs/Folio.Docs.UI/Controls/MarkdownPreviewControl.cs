using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Folio.Docs.Core.Models;
using Folio.Docs.Core.Parsing;

namespace Folio.Docs.UI.Controls;

/// <summary>
/// Renders a parsed Markdown AST into crisp, theme-aware Avalonia typography controls
/// with interactive checkboxes, LaTeX math, Mermaid flowchart previews, code copy, and cached local images.
/// </summary>
public sealed partial class MarkdownPreviewControl : StackPanel
{
    public static readonly StyledProperty<string> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownPreviewControl, string>(nameof(Markdown), string.Empty);

    public static readonly StyledProperty<string?> BaseDirectoryProperty =
        AvaloniaProperty.Register<MarkdownPreviewControl, string?>(nameof(BaseDirectory));

    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Menlo, DejaVu Sans Mono, monospace");
    private static readonly FontFamily MathFont = new("Cambria Math, Georgia, Times New Roman, serif");
    private readonly Dictionary<string, (DateTime WriteUtc, Bitmap Bitmap)> _imageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _debounceTimer;
    private bool _hasRenderedOnce;

    [GeneratedRegex(@"([A-Za-z0-9_]+)(?:\[([^\]]+)\]|\(([^)]+)\)|\{([^}]+)\})?\s*(?:--+>?|==+>?|\.\.+>?)\s*(?:\|([^|]+)\|\s*)?([A-Za-z0-9_]+)(?:\[([^\]]+)\]|\(([^)]+)\)|\{([^}]+)\})?")]
    private static partial Regex MermaidEdgeRegex();

    public MarkdownPreviewControl()
    {
        Spacing = 12;
        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            Rebuild();
        };
        ActualThemeVariantChanged += (_, _) => Rebuild();
        DetachedFromVisualTree += (_, _) =>
        {
            _debounceTimer.Stop();
            DisposeImages();
        };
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
        if (change.Property == BaseDirectoryProperty)
        {
            _debounceTimer.Stop();
            Rebuild();
        }
        else if (change.Property == MarkdownProperty)
        {
            if (!_hasRenderedOnce)
            {
                _hasRenderedOnce = true;
                Rebuild();
            }
            else
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
        }
    }

    private void DisposeImages()
    {
        foreach (var entry in _imageCache.Values) entry.Bitmap.Dispose();
        _imageCache.Clear();
    }

    private Bitmap? GetCachedImage(string fullPath)
    {
        try
        {
            var writeUtc = File.GetLastWriteTimeUtc(fullPath);
            if (_imageCache.TryGetValue(fullPath, out var existing) && existing.WriteUtc == writeUtc)
                return existing.Bitmap;
            var bmp = new Bitmap(fullPath);
            if (_imageCache.TryGetValue(fullPath, out var old)) old.Bitmap.Dispose();
            _imageCache[fullPath] = (writeUtc, bmp);
            return bmp;
        }
        catch { return null; }
    }

    private void Rebuild()
    {
        Children.Clear();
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

        var globalTaskIndex = 0;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        RenderBlocksInto(Children, blocks, ref globalTaskIndex, visited, transclusionDepth: 0);
    }

    private void RenderBlocksInto(
        Avalonia.Controls.Controls target,
        IReadOnlyList<MarkdownBlock> blocks,
        ref int globalTaskIndex,
        HashSet<string> visitedTransclusions,
        int transclusionDepth)
    {
        var isLight = ActualThemeVariant == ThemeVariant.Light;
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
                    target.Add(new Border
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
                    var headingLabel = string.IsNullOrWhiteSpace(cb.Title) ? cb.Kind : $"{cb.Kind} · {cb.Title}";
                    var bodyTb = BuildInlineTextBlock(cb.Inlines, 13.5, FontWeight.Normal, textPrimary, accent, accentSubtle);
                    bodyTb.LineHeight = 21;

                    if (cb.IsCollapsible)
                    {
                        var expanded = cb.DefaultExpanded;
                        bodyTb.IsVisible = expanded;
                        var headerText = new TextBlock
                        {
                            Text = (expanded ? "▾ " : "▸ ") + headingLabel,
                            FontSize = 11,
                            FontWeight = FontWeight.Bold,
                            LetterSpacing = 0.6,
                            Foreground = callBrush
                        };
                        var toggleBtn = new Button
                        {
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(0),
                            MinHeight = 0,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Cursor = new Cursor(StandardCursorType.Hand),
                            Content = headerText
                        };
                        toggleBtn.Click += (_, _) =>
                        {
                            expanded = !expanded;
                            bodyTb.IsVisible = expanded;
                            headerText.Text = (expanded ? "▾ " : "▸ ") + headingLabel;
                        };
                        stack.Children.Add(toggleBtn);
                    }
                    else
                    {
                        stack.Children.Add(new TextBlock
                        {
                            Text = headingLabel,
                            FontSize = 10.5,
                            FontWeight = FontWeight.Bold,
                            LetterSpacing = 0.8,
                            Foreground = callBrush
                        });
                    }
                    stack.Children.Add(bodyTb);
                    target.Add(new Border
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

                case TransclusionBlock tr:
                {
                    var cardStack = new StackPanel { Spacing = 8 };
                    var titleLabel = tr.Heading is not null ? $"{tr.Target} › {tr.Heading}" : tr.Target;
                    var openBtn = new Button
                    {
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0),
                        MinHeight = 0,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = new TextBlock
                        {
                            Text = $"↗ EMBEDDED NOTE · {titleLabel}",
                            FontSize = 10,
                            FontWeight = FontWeight.Bold,
                            LetterSpacing = 0.7,
                            Foreground = new SolidColorBrush(Color.Parse("#A78BFA"))
                        }
                    };
                    var navTarget = tr.Target;
                    openBtn.Click += (_, _) => WikiLinkClicked?.Invoke(this, navTarget);
                    cardStack.Children.Add(openBtn);

                    if (transclusionDepth < 3 &&
                        MarkdownParser.ResolveTransclusion(tr.Target, tr.Heading, BaseDirectory, new HashSet<string>(visitedTransclusions, StringComparer.OrdinalIgnoreCase)) is { } embeddedMd)
                    {
                        var childVisited = new HashSet<string>(visitedTransclusions, StringComparer.OrdinalIgnoreCase) { tr.Target };
                        var subBlocks = MarkdownParser.Parse(embeddedMd);
                        var subStack = new StackPanel { Spacing = 8 };
                        var embeddedTaskIndex = 0;
                        RenderBlocksInto(subStack.Children, subBlocks, ref embeddedTaskIndex, childVisited, transclusionDepth + 1);
                        cardStack.Children.Add(subStack);
                    }
                    else
                    {
                        cardStack.Children.Add(new TextBlock
                        {
                            Text = transclusionDepth >= 3
                                ? "Transclusion depth limit reached (cycle protection)."
                                : $"Note \"{tr.Target}\" not found in current vault folder.",
                            FontSize = 12,
                            FontStyle = FontStyle.Italic,
                            Foreground = textMuted
                        });
                    }

                    target.Add(new Border
                    {
                        Background = surface,
                        BorderBrush = new SolidColorBrush(Color.Parse("#7C3AED")),
                        BorderThickness = new Thickness(2.5, 1, 1, 1),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(14, 10),
                        Child = cardStack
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
                    target.Add(row);
                    break;
                }

                case HeadingBlock h:
                {
                    var size = h.Level switch { 1 => 26.0, 2 => 19.0, 3 => 15.5, _ => 14.0 };
                    var tb = BuildInlineTextBlock(h.Inlines, size, FontWeight.SemiBold, textPrimary, accent, accentSubtle);
                    tb.Margin = new Thickness(0, h.Level == 1 ? 0 : 12, 0, h.Level <= 2 ? 2 : 0);
                    target.Add(tb);
                    if (h.Level == 1)
                    {
                        target.Add(new Border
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
                    target.Add(tb);
                    break;
                }

                case QuoteBlock q:
                {
                    var tb = BuildInlineTextBlock(q.Inlines, 13.5, FontWeight.Normal, textSecondary, accent, accentSubtle);
                    tb.FontStyle = FontStyle.Italic;
                    tb.LineHeight = 22;
                    target.Add(new Border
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
                    target.Add(list);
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
                    target.Add(list);
                    break;
                }

                case MathBlock mb:
                {
                    var formatted = FormatLatexExpression(mb.Expression);
                    target.Add(new Border
                    {
                        Background = surface,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(18, 14),
                        Child = new StackPanel
                        {
                            Spacing = 4,
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = "MATH",
                                    FontSize = 9,
                                    FontWeight = FontWeight.Bold,
                                    LetterSpacing = 0.9,
                                    Foreground = accent
                                },
                                new TextBlock
                                {
                                    Text = formatted,
                                    FontFamily = MathFont,
                                    FontStyle = FontStyle.Italic,
                                    FontSize = 17,
                                    HorizontalAlignment = HorizontalAlignment.Center,
                                    TextAlignment = TextAlignment.Center,
                                    TextWrapping = TextWrapping.Wrap,
                                    Foreground = textPrimary
                                }
                            }
                        }
                    });
                    break;
                }

                case CodeBlock cb:
                {
                    if (string.Equals(cb.Language, "mermaid", StringComparison.OrdinalIgnoreCase) &&
                        TryBuildMermaidVisual(cb.Code, textPrimary, textMuted, accent, accentSubtle, surface, border) is { } mermaidCard)
                    {
                        target.Add(mermaidCard);
                        break;
                    }

                    var container = new StackPanel { Spacing = 6 };
                    var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                    header.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(cb.Language) ? "CODE" : cb.Language.ToUpperInvariant(),
                        FontSize = 9.5,
                        FontWeight = FontWeight.Bold,
                        LetterSpacing = 0.8,
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = textMuted
                    });
                    var copyBtn = new Button
                    {
                        Content = "Copy",
                        FontSize = 10,
                        Padding = new Thickness(7, 2),
                        MinHeight = 20,
                        Cursor = new Cursor(StandardCursorType.Hand)
                    };
                    copyBtn.Classes.Add("toolbar");
                    var codeSnapshot = cb.Code;
                    copyBtn.Click += async (_, _) =>
                    {
                        var top = TopLevel.GetTopLevel(this);
                        if (top?.Clipboard is not null)
                        {
                            await top.Clipboard.SetTextAsync(codeSnapshot);
                            copyBtn.Content = "Copied ✓";
                            await Task.Delay(1200);
                            copyBtn.Content = "Copy";
                        }
                    };
                    Grid.SetColumn(copyBtn, 1);
                    header.Children.Add(copyBtn);
                    container.Children.Add(header);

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
                    target.Add(new Border
                    {
                        Background = surface,
                        BorderBrush = border,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(16, 10, 16, 12),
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
                    target.Add(new Border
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
                    if (File.Exists(resolved) && GetCachedImage(resolved) is { } bmp)
                    {
                        target.Add(new Border
                        {
                            CornerRadius = new CornerRadius(8),
                            ClipToBounds = true,
                            BorderBrush = border,
                            BorderThickness = new Thickness(1),
                            Child = new Image { Source = bmp, Stretch = Stretch.Uniform, MaxHeight = 360 }
                        });
                        break;
                    }
                    target.Add(new Border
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
                    var isTranscluded = transclusionDepth > 0;
                    foreach (var item in tl.Items)
                    {
                        var taskIdx = isTranscluded ? -1 : globalTaskIndex++;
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
                            IsEnabled = !isTranscluded,
                            Cursor = isTranscluded ? Cursor.Default : new Cursor(StandardCursorType.Hand),
                            BorderBrush = item.IsChecked ? accent : border,
                            BorderThickness = new Thickness(1.4),
                            Background = item.IsChecked ? accent : Brushes.Transparent,
                            Content = item.IsChecked ? new TextBlock { Text = "✓", FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = Brushes.White } : null
                        };
                        if (!isTranscluded)
                            box.Click += (_, _) => TaskToggled?.Invoke(this, taskIdx);
                        var tb = BuildInlineTextBlock(item.Inlines, 14, FontWeight.Normal, item.IsChecked ? textMuted : textSecondary, accent, accentSubtle);
                        if (item.IsChecked) tb.TextDecorations = TextDecorations.Strikethrough;
                        tb.LineHeight = 22;
                        Grid.SetColumn(tb, 1);
                        row.Children.Add(box);
                        row.Children.Add(tb);
                        list.Children.Add(row);
                    }
                    target.Add(list);
                    break;
                }

                case TableBlock table:
                {
                    var cols = Math.Max(1, table.Headers.Count);
                    var grid = new Grid { Margin = new Thickness(0, 4, 0, 10) };
                    for (var c = 0; c < cols; c++)
                        grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

                    TextAlignment GetColAlign(int c) => c < (table.Alignments?.Count ?? 0) ? table.Alignments![c] switch
                    {
                        TableColumnAlignment.Center => TextAlignment.Center,
                        TableColumnAlignment.Right => TextAlignment.Right,
                        _ => TextAlignment.Left
                    } : TextAlignment.Left;

                    for (var c = 0; c < cols; c++)
                    {
                        var htb = BuildInlineTextBlock(MarkdownParser.ParseInlines(table.Headers[c]), 12.5, FontWeight.SemiBold, textPrimary, accent, accentSubtle);
                        htb.TextAlignment = GetColAlign(c);
                        var cell = new Border
                        {
                            Background = surface,
                            BorderBrush = border,
                            BorderThickness = new Thickness(c == 0 ? 1 : 0, 1, 1, 1),
                            Padding = new Thickness(10, 7),
                            Child = htb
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
                            var ctb = BuildInlineTextBlock(MarkdownParser.ParseInlines(txt), 12.5, FontWeight.Normal, textSecondary, accent, accentSubtle);
                            ctb.TextAlignment = GetColAlign(c);
                            var cell = new Border
                            {
                                BorderBrush = border,
                                BorderThickness = new Thickness(c == 0 ? 1 : 0, 0, 1, 1),
                                Padding = new Thickness(10, 6),
                                Child = ctb
                            };
                            Grid.SetRow(cell, r + 1);
                            Grid.SetColumn(cell, c);
                            grid.Children.Add(cell);
                        }
                    }
                    target.Add(grid);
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

        AppendInlinesRecursive(tb.Inlines, inlines, fontSize, primaryBrush, accentBrush, codeBgBrush, bold: false, italic: false, strike: false, highlight: false);
        return tb;
    }

    private void AppendInlinesRecursive(
        InlineCollection target,
        IReadOnlyList<MarkdownInline> inlines,
        double fontSize,
        IBrush primaryBrush,
        IBrush accentBrush,
        IBrush codeBgBrush,
        bool bold,
        bool italic,
        bool strike,
        bool highlight)
    {
        Run StyleRun(string text)
        {
            var run = new Run(text);
            if (bold) { run.FontWeight = FontWeight.SemiBold; run.Foreground = primaryBrush; }
            if (italic) run.FontStyle = FontStyle.Italic;
            if (strike) run.TextDecorations = TextDecorations.Strikethrough;
            if (highlight)
            {
                run.Background = new SolidColorBrush(Color.FromArgb(115, 251, 191, 36));
                run.Foreground = primaryBrush;
            }
            return run;
        }

        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case TextInline t:
                    target.Add(StyleRun(t.Text));
                    break;
                case BoldInline b:
                    if (b.Children is { Count: > 0 }) AppendInlinesRecursive(target, b.Children, fontSize, primaryBrush, accentBrush, codeBgBrush, true, italic, strike, highlight);
                    else target.Add(new Run(b.Text) { FontWeight = FontWeight.SemiBold, FontStyle = italic ? FontStyle.Italic : FontStyle.Normal, TextDecorations = strike ? TextDecorations.Strikethrough : null, Foreground = primaryBrush });
                    break;
                case ItalicInline it:
                    if (it.Children is { Count: > 0 }) AppendInlinesRecursive(target, it.Children, fontSize, primaryBrush, accentBrush, codeBgBrush, bold, true, strike, highlight);
                    else target.Add(new Run(it.Text) { FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, FontStyle = FontStyle.Italic, TextDecorations = strike ? TextDecorations.Strikethrough : null });
                    break;
                case BoldItalicInline bi:
                    if (bi.Children is { Count: > 0 }) AppendInlinesRecursive(target, bi.Children, fontSize, primaryBrush, accentBrush, codeBgBrush, true, true, strike, highlight);
                    else target.Add(new Run(bi.Text) { FontWeight = FontWeight.SemiBold, FontStyle = FontStyle.Italic, TextDecorations = strike ? TextDecorations.Strikethrough : null, Foreground = primaryBrush });
                    break;
                case StrikethroughInline st:
                    if (st.Children is { Count: > 0 }) AppendInlinesRecursive(target, st.Children, fontSize, primaryBrush, accentBrush, codeBgBrush, bold, italic, true, highlight);
                    else target.Add(new Run(st.Text) { FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, FontStyle = italic ? FontStyle.Italic : FontStyle.Normal, TextDecorations = TextDecorations.Strikethrough });
                    break;
                case FootnoteRefInline fn:
                    target.Add(new Run($"[{fn.Id}]") { FontSize = Math.Max(9.5, fontSize * 0.72), Foreground = accentBrush, BaselineAlignment = BaselineAlignment.Superscript });
                    break;
                case HighlightInline hl:
                    if (hl.Children is { Count: > 0 }) AppendInlinesRecursive(target, hl.Children, fontSize, primaryBrush, accentBrush, codeBgBrush, bold, italic, strike, true);
                    else target.Add(new Run($" {hl.Text} ")
                    {
                        Background = new SolidColorBrush(Color.FromArgb(115, 251, 191, 36)),
                        Foreground = primaryBrush,
                        FontWeight = FontWeight.Medium
                    });
                    break;
                case SuperscriptInline sup:
                    target.Add(new Run(sup.Text)
                    {
                        FontSize = Math.Max(9.5, fontSize * 0.74),
                        BaselineAlignment = BaselineAlignment.Superscript
                    });
                    break;
                case SubscriptInline sub:
                    target.Add(new Run(sub.Text)
                    {
                        FontSize = Math.Max(9.5, fontSize * 0.74),
                        BaselineAlignment = BaselineAlignment.Subscript
                    });
                    break;
                case MathInline mi:
                    target.Add(new Run($" {FormatLatexExpression(mi.Expression)} ")
                    {
                        FontFamily = MathFont,
                        FontStyle = FontStyle.Italic,
                        Foreground = primaryBrush,
                        Background = codeBgBrush
                    });
                    break;
                case ImageInline img:
                {
                    var resolved = Path.IsPathRooted(img.Source)
                        ? img.Source
                        : (!string.IsNullOrEmpty(BaseDirectory) ? Path.Combine(BaseDirectory, img.Source) : img.Source);
                    if (File.Exists(resolved) && GetCachedImage(resolved) is { } bmp)
                    {
                        target.Add(new InlineUIContainer(new Image
                        {
                            Source = bmp,
                            MaxHeight = Math.Max(22, fontSize * 2.2),
                            Stretch = Stretch.Uniform,
                            Margin = new Thickness(3, 0)
                        }));
                    }
                    else
                    {
                        target.Add(new Run($" [{img.AltText}] ") { FontStyle = FontStyle.Italic, Foreground = accentBrush });
                    }
                    break;
                }
                case TransclusionInline tr:
                {
                    var pillText = tr.Heading is not null ? $"↗ {tr.Target}#{tr.Heading}" : $"↗ {tr.Target}";
                    var chip = new Button
                    {
                        Background = codeBgBrush,
                        BorderThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1),
                        MinHeight = 0,
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = new TextBlock { Text = pillText, FontSize = Math.Max(11, fontSize - 1), Foreground = new SolidColorBrush(Color.Parse("#A78BFA")), FontWeight = FontWeight.Medium }
                    };
                    var targetNote = tr.Target;
                    chip.Click += (_, _) => WikiLinkClicked?.Invoke(this, targetNote);
                    target.Add(new InlineUIContainer(chip));
                    break;
                }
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
                    target.Add(new InlineUIContainer(linkBtn));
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
                    var targetName = wl.Target;
                    wikiBtn.Click += (_, _) => WikiLinkClicked?.Invoke(this, targetName);
                    target.Add(new InlineUIContainer(wikiBtn));
                    break;
                }
                case CodeInline c:
                    target.Add(new Run($" {c.Text} ")
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, fontSize - 1.5),
                        Foreground = accentBrush,
                        Background = codeBgBrush
                    });
                    break;
            }
        }
    }

    private static string FormatLatexExpression(string expr)
    {
        if (string.IsNullOrWhiteSpace(expr)) return string.Empty;
        return expr
            .Replace(@"\alpha", "α", StringComparison.Ordinal)
            .Replace(@"\beta", "β", StringComparison.Ordinal)
            .Replace(@"\gamma", "γ", StringComparison.Ordinal)
            .Replace(@"\delta", "δ", StringComparison.Ordinal)
            .Replace(@"\Delta", "Δ", StringComparison.Ordinal)
            .Replace(@"\theta", "θ", StringComparison.Ordinal)
            .Replace(@"\lambda", "λ", StringComparison.Ordinal)
            .Replace(@"\mu", "μ", StringComparison.Ordinal)
            .Replace(@"\pi", "π", StringComparison.Ordinal)
            .Replace(@"\sigma", "σ", StringComparison.Ordinal)
            .Replace(@"\Sigma", "Σ", StringComparison.Ordinal)
            .Replace(@"\omega", "ω", StringComparison.Ordinal)
            .Replace(@"\Omega", "Ω", StringComparison.Ordinal)
            .Replace(@"\sum", "∑", StringComparison.Ordinal)
            .Replace(@"\prod", "∏", StringComparison.Ordinal)
            .Replace(@"\int", "∫", StringComparison.Ordinal)
            .Replace(@"\sqrt", "√", StringComparison.Ordinal)
            .Replace(@"\infty", "∞", StringComparison.Ordinal)
            .Replace(@"\pm", "±", StringComparison.Ordinal)
            .Replace(@"\times", "×", StringComparison.Ordinal)
            .Replace(@"\cdot", "·", StringComparison.Ordinal)
            .Replace(@"\div", "÷", StringComparison.Ordinal)
            .Replace(@"\leq", "≤", StringComparison.Ordinal)
            .Replace(@"\le", "≤", StringComparison.Ordinal)
            .Replace(@"\geq", "≥", StringComparison.Ordinal)
            .Replace(@"\ge", "≥", StringComparison.Ordinal)
            .Replace(@"\neq", "≠", StringComparison.Ordinal)
            .Replace(@"\ne", "≠", StringComparison.Ordinal)
            .Replace(@"\approx", "≈", StringComparison.Ordinal)
            .Replace(@"\rightarrow", "→", StringComparison.Ordinal)
            .Replace(@"\Rightarrow", "⇒", StringComparison.Ordinal)
            .Replace(@"\to", "→", StringComparison.Ordinal)
            .Replace("^2", "²", StringComparison.Ordinal)
            .Replace("^3", "³", StringComparison.Ordinal)
            .Replace("^n", "ⁿ", StringComparison.Ordinal)
            .Replace("_0", "₀", StringComparison.Ordinal)
            .Replace("_1", "₁", StringComparison.Ordinal)
            .Replace("_i", "ᵢ", StringComparison.Ordinal);
    }

    private static Border? TryBuildMermaidVisual(
        string code,
        IBrush textPrimary,
        IBrush textMuted,
        IBrush accent,
        IBrush accentSubtle,
        IBrush surface,
        IBrush border)
    {
        var nodes = new Dictionary<string, string>(StringComparer.Ordinal);
        var edges = new List<(string From, string To, string Label)>();
        foreach (var rawLine in (code ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("%%", StringComparison.Ordinal) ||
                line.StartsWith("graph ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("flowchart ", StringComparison.OrdinalIgnoreCase))
                continue;
            var m = MermaidEdgeRegex().Match(line);
            if (!m.Success) continue;
            var fromId = m.Groups[1].Value;
            var fromLabel = !string.IsNullOrEmpty(m.Groups[2].Value) ? m.Groups[2].Value
                : !string.IsNullOrEmpty(m.Groups[3].Value) ? m.Groups[3].Value
                : !string.IsNullOrEmpty(m.Groups[4].Value) ? m.Groups[4].Value : fromId;
            var edgeLabel = m.Groups[5].Value.Trim();
            var toId = m.Groups[6].Value;
            var toLabel = !string.IsNullOrEmpty(m.Groups[7].Value) ? m.Groups[7].Value
                : !string.IsNullOrEmpty(m.Groups[8].Value) ? m.Groups[8].Value
                : !string.IsNullOrEmpty(m.Groups[9].Value) ? m.Groups[9].Value : toId;
            if (!nodes.ContainsKey(fromId) || fromLabel != fromId) nodes[fromId] = fromLabel;
            if (!nodes.ContainsKey(toId) || toLabel != toId) nodes[toId] = toLabel;
            edges.Add((fromId, toId, edgeLabel));
        }

        if (edges.Count == 0) return null;

        var flowPanel = new StackPanel { Spacing = 8 };
        flowPanel.Children.Add(new TextBlock
        {
            Text = string.Create(CultureInfo.InvariantCulture, $"MERMAID DIAGRAM · {nodes.Count} NODES · {edges.Count} EDGES"),
            FontSize = 9.5,
            FontWeight = FontWeight.Bold,
            LetterSpacing = 0.8,
            Foreground = accent
        });

        foreach (var (fromId, toId, edgeLabel) in edges.Take(20))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new Border
            {
                Background = accentSubtle,
                BorderBrush = accent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5),
                Child = new TextBlock { Text = nodes[fromId], FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = textPrimary }
            });
            var arrowText = string.IsNullOrEmpty(edgeLabel) ? "──▶" : $"─ {edgeLabel} ─▶";
            row.Children.Add(new TextBlock
            {
                Text = arrowText,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = textMuted
            });
            row.Children.Add(new Border
            {
                Background = surface,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 5),
                Child = new TextBlock { Text = nodes[toId], FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = textPrimary }
            });
            flowPanel.Children.Add(row);
        }

        return new Border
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
                Content = flowPanel
            }
        };
    }

    private IBrush FindBrush(string key, IBrush fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush)
            return brush;
        return fallback;
    }
}
