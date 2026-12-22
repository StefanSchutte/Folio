using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Folio.Docs.UI.ViewModels;

namespace Folio.Docs.UI.Views;

public partial class DocView : UserControl
{
    public DocView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        EditorBox.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta))
            return;

        if (e.Key == Key.B)
        {
            WrapSelection("**", "**", "bold text");
            e.Handled = true;
        }
        else if (e.Key == Key.I)
        {
            WrapSelection("*", "*", "italic text");
            e.Handled = true;
        }
        else if (e.Key == Key.F)
        {
            OpenFindBar();
            e.Handled = true;
        }
    }

    private void OpenFindBar()
    {
        FindBar.IsVisible = true;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void OnOpenFind(object? sender, RoutedEventArgs e) => OpenFindBar();
    private void OnCloseFind(object? sender, RoutedEventArgs e) { FindBar.IsVisible = false; EditorBox.Focus(); }
    private void OnFindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FindNextMatch(); e.Handled = true; }
        else if (e.Key == Key.Escape) { FindBar.IsVisible = false; EditorBox.Focus(); e.Handled = true; }
    }
    private void OnFindNext(object? sender, RoutedEventArgs e) => FindNextMatch();

    private void FindNextMatch()
    {
        var query = FindBox.Text ?? string.Empty;
        var text = EditorBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(text)) { FindStatusText.Text = string.Empty; return; }
        var start = Math.Clamp(Math.Max(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var idx = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
        if (idx < 0 && start > 0) idx = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) { FindStatusText.Text = "0"; return; }
        EditorBox.SelectionStart = idx;
        EditorBox.SelectionEnd = idx + query.Length;
        EditorBox.CaretIndex = idx + query.Length;
        FindStatusText.Text = "Found";
    }

    private void OnReplaceOne(object? sender, RoutedEventArgs e)
    {
        var query = FindBox.Text ?? string.Empty;
        var repl = ReplaceBox.Text ?? string.Empty;
        var text = EditorBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query)) return;
        var s = Math.Clamp(Math.Min(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var len = end - s;
        if (len == query.Length && string.Equals(text.Substring(s, len), query, StringComparison.OrdinalIgnoreCase))
        {
            EditorBox.Text = text[..s] + repl + text[(s + len)..];
            EditorBox.SelectionStart = s + repl.Length;
            EditorBox.SelectionEnd = s + repl.Length;
        }
        FindNextMatch();
    }

    private void OnReplaceAll(object? sender, RoutedEventArgs e)
    {
        var query = FindBox.Text ?? string.Empty;
        var repl = ReplaceBox.Text ?? string.Empty;
        var text = EditorBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(text)) return;
        EditorBox.Text = text.Replace(query, repl, StringComparison.OrdinalIgnoreCase);
        FindStatusText.Text = "Done";
    }

    private DocViewModel? _wiredVm;
    private DocViewModel? ViewModel => DataContext as DocViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_wiredVm is not null)
        {
            _wiredVm.PropertyChanged -= OnVmPropertyChanged;
            _wiredVm = null;
        }
        if (ViewModel is not null)
        {
            _wiredVm = ViewModel;
            _wiredVm.PropertyChanged += OnVmPropertyChanged;
            UpdatePaneColumns();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocViewModel.ViewMode))
            UpdatePaneColumns();
    }

    private void UpdatePaneColumns()
    {
        if (ViewModel is null) return;
        PaneGrid.ColumnDefinitions[0].Width = ViewModel.ViewMode switch
        {
            DocViewMode.Editor => new GridLength(1, GridUnitType.Star),
            DocViewMode.Split => new GridLength(1, GridUnitType.Star),
            _ => new GridLength(0)
        };
        PaneGrid.ColumnDefinitions[2].Width = ViewModel.ViewMode switch
        {
            DocViewMode.Preview => new GridLength(1, GridUnitType.Star),
            DocViewMode.Split => new GridLength(1, GridUnitType.Star),
            _ => new GridLength(0)
        };
    }

    private void WrapSelection(string prefix, string suffix, string placeholder)
    {
        var text = EditorBox.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var selected = end > start ? text[start..end] : placeholder;

        var updated = text[..start] + prefix + selected + suffix + text[end..];
        EditorBox.Text = updated;
        EditorBox.CaretIndex = start + prefix.Length + selected.Length + suffix.Length;
        EditorBox.Focus();
    }

    private void PrefixLine(string prefix)
    {
        var text = EditorBox.Text ?? string.Empty;
        var caret = Math.Clamp(EditorBox.CaretIndex, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        EditorBox.Text = text[..lineStart] + prefix + text[lineStart..];
        EditorBox.CaretIndex = caret + prefix.Length;
        EditorBox.Focus();
    }

    private void OnFormatH1(object? sender, RoutedEventArgs e) => PrefixLine("# ");
    private void OnFormatH2(object? sender, RoutedEventArgs e) => PrefixLine("## ");
    private void OnFormatBold(object? sender, RoutedEventArgs e) => WrapSelection("**", "**", "bold text");
    private void OnFormatItalic(object? sender, RoutedEventArgs e) => WrapSelection("*", "*", "italic text");
    private void OnFormatCode(object? sender, RoutedEventArgs e) => WrapSelection("`", "`", "code");
    private void OnFormatList(object? sender, RoutedEventArgs e) => PrefixLine("- ");
    private void OnFormatTask(object? sender, RoutedEventArgs e) => PrefixLine("- [ ] ");
    private void OnFormatQuote(object? sender, RoutedEventArgs e) => PrefixLine("> ");

    private void OnFormatTable(object? sender, RoutedEventArgs e)
    {
        var text = EditorBox.Text ?? string.Empty;
        var caret = Math.Clamp(EditorBox.CaretIndex, 0, text.Length);
        const string snippet = "\n| Column A | Column B | Column C |\n| --- | --- | --- |\n| Value 1 | Value 2 | Value 3 |\n";
        EditorBox.Text = text.Insert(caret, snippet);
        EditorBox.CaretIndex = caret + snippet.Length;
        EditorBox.Focus();
    }

    private void OnTocClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int lineIndex }) return;
        var text = EditorBox.Text ?? string.Empty;
        var totalLines = Math.Max(1, text.Split('\n').Length);
        if (ViewModel?.ShowEditor == true)
        {
            var pos = 0;
            var curLine = 0;
            while (pos < text.Length && curLine < lineIndex)
            {
                if (text[pos] == '\n') curLine++;
                pos++;
            }
            EditorBox.CaretIndex = pos;
            EditorBox.Focus();
        }
        if (ViewModel?.ShowPreview == true && PreviewScroller.ScrollBarMaximum.Y > 0)
        {
            var frac = Math.Clamp(lineIndex / (double)totalLines, 0, 1);
            PreviewScroller.Offset = new Vector(PreviewScroller.Offset.X, frac * PreviewScroller.ScrollBarMaximum.Y);
        }
    }

    private void OnPreviewTaskToggled(object? sender, int taskIndex)
    {
        if (ViewModel is null) return;
        var lines = (ViewModel.Content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var seen = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("- [ ] ", StringComparison.Ordinal) ||
                trimmed.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("* [ ] ", StringComparison.Ordinal) ||
                trimmed.StartsWith("* [x] ", StringComparison.OrdinalIgnoreCase))
            {
                if (seen == taskIndex)
                {
                    var bracketIdx = lines[i].IndexOf('[', StringComparison.Ordinal);
                    if (bracketIdx >= 0 && bracketIdx + 2 < lines[i].Length)
                    {
                        var isChecked = lines[i][bracketIdx + 1] is 'x' or 'X';
                        lines[i] = lines[i][..(bracketIdx + 1)] + (isChecked ? ' ' : 'x') + lines[i][(bracketIdx + 2)..];
                        ViewModel.Content = string.Join(Environment.NewLine, lines);
                    }
                    return;
                }
                seen++;
            }
        }
    }
}
