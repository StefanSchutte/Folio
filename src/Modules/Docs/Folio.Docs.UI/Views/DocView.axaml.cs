using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Folio.Docs.Core.Services;
using Folio.Docs.UI.ViewModels;

namespace Folio.Docs.UI.Views;

public partial class DocView : UserControl
{
    private DocViewModel? _wiredVm;

    public DocView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        EditorBox.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        EditorScroller.AddHandler(DragDrop.DropEvent, OnEditorDrop);
        VaultGraph.NodeClicked += OnGraphNodeClicked;
    }

    private DocViewModel? ViewModel => DataContext as DocViewModel;

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);

        // Smart Enter list continuation (- , * , - [ ] , 1. )
        if (e.Key == Key.Enter && !ctrl && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            if (TryHandleSmartListEnter())
            {
                e.Handled = true;
                return;
            }
        }

        // Smart Tab / Shift+Tab 2-space indent/outdent on current line
        if (e.Key == Key.Tab && !ctrl)
        {
            HandleSmartIndent(outdent: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
            return;
        }

        if (!ctrl) return;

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
        else if (e.Key == Key.F || e.Key == Key.H)
        {
            OpenFindBar();
            e.Handled = true;
        }
        else if (e.Key == Key.Z && ViewModel?.CanUndo == true)
        {
            ViewModel.Undo();
            e.Handled = true;
        }
        else if (e.Key == Key.Y && ViewModel?.CanRedo == true)
        {
            ViewModel.Redo();
            e.Handled = true;
        }
    }

    private bool TryHandleSmartListEnter()
    {
        var text = EditorBox.Text ?? string.Empty;
        var caret = Math.Clamp(EditorBox.CaretIndex, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var currentLine = text[lineStart..caret].TrimEnd('\r');

        var m = Regex.Match(currentLine, @"^(\s*)(- \[[ xX]\] |- |\* |(\d+)\. )(.*)$");
        if (!m.Success) return false;

        var indent = m.Groups[1].Value;
        var marker = m.Groups[2].Value;
        var body = m.Groups[4].Value;

        // Pressing Enter on an empty list item exits the list cleanly
        if (string.IsNullOrWhiteSpace(body))
        {
            EditorBox.Text = text[..lineStart] + text[caret..];
            EditorBox.CaretIndex = lineStart;
            return true;
        }

        var nextMarker = marker.StartsWith("- [", StringComparison.Ordinal)
            ? "- [ ] "
            : m.Groups[3].Success && int.TryParse(m.Groups[3].Value, out var num)
                ? $"{num + 1}. "
                : marker;

        var insert = "\n" + indent + nextMarker;
        EditorBox.Text = text.Insert(caret, insert);
        EditorBox.CaretIndex = caret + insert.Length;
        return true;
    }

    private void HandleSmartIndent(bool outdent)
    {
        var text = EditorBox.Text ?? string.Empty;
        var caret = Math.Clamp(EditorBox.CaretIndex, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        if (!outdent)
        {
            EditorBox.Text = text.Insert(lineStart, "  ");
            EditorBox.CaretIndex = caret + 2;
        }
        else
        {
            var remove = text.Length >= lineStart + 2 && text[lineStart] == ' ' && text[lineStart + 1] == ' ' ? 2
                : text.Length > lineStart && text[lineStart] is ' ' or '\t' ? 1 : 0;
            if (remove > 0)
            {
                EditorBox.Text = text.Remove(lineStart, remove);
                EditorBox.CaretIndex = Math.Max(lineStart, caret - remove);
            }
        }
    }

    private void OnEditorScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (ViewModel?.IsSplitMode != true) return;
        var edMax = EditorScroller.ScrollBarMaximum.Y;
        var pvMax = PreviewScroller.ScrollBarMaximum.Y;
        if (edMax <= 1 || pvMax <= 1) return;
        var frac = Math.Clamp(EditorScroller.Offset.Y / edMax, 0, 1);
        PreviewScroller.Offset = new Vector(PreviewScroller.Offset.X, frac * pvMax);
    }

    private async void OnEditorDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is null) return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path)) continue;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif")
            {
                var rel = await ViewModel.ImportImageAssetAsync(path);
                if (!string.IsNullOrWhiteSpace(rel))
                {
                    var text = EditorBox.Text ?? string.Empty;
                    var caret = Math.Clamp(EditorBox.CaretIndex, 0, text.Length);
                    var snippet = $"\n![{Path.GetFileNameWithoutExtension(path)}]({rel})\n";
                    EditorBox.Text = text.Insert(caret, snippet);
                    EditorBox.CaretIndex = caret + snippet.Length;
                }
            }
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

    private Regex? BuildSearchRegex(string query)
    {
        if (string.IsNullOrEmpty(query)) return null;
        var useRegex = FindRegexToggle.IsChecked == true;
        var matchCase = FindCaseToggle.IsChecked == true;
        var wholeWord = FindWordToggle.IsChecked == true;

        var pattern = useRegex ? query : Regex.Escape(query);
        if (wholeWord) pattern = $@"\b{pattern}\b";
        var opts = matchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
        try { return new Regex(pattern, opts, TimeSpan.FromSeconds(1)); }
        catch { return null; }
    }

    private void FindNextMatch()
    {
        var query = FindBox.Text ?? string.Empty;
        var text = EditorBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(text)) { FindStatusText.Text = string.Empty; return; }
        var rx = BuildSearchRegex(query);
        if (rx is null) { FindStatusText.Text = "Bad regex"; return; }

        var start = Math.Clamp(Math.Max(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var match = rx.Match(text, start);
        if (!match.Success && start > 0) match = rx.Match(text, 0);
        if (!match.Success) { FindStatusText.Text = "0"; return; }

        EditorBox.SelectionStart = match.Index;
        EditorBox.SelectionEnd = match.Index + match.Length;
        EditorBox.CaretIndex = match.Index + match.Length;
        FindStatusText.Text = "Found";
    }

    private void OnReplaceOne(object? sender, RoutedEventArgs e)
    {
        var query = FindBox.Text ?? string.Empty;
        var repl = ReplaceBox.Text ?? string.Empty;
        var text = EditorBox.Text ?? string.Empty;
        var rx = BuildSearchRegex(query);
        if (rx is null) return;

        var s = Math.Clamp(Math.Min(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(EditorBox.SelectionStart, EditorBox.SelectionEnd), 0, text.Length);
        var selected = end > s ? text[s..end] : string.Empty;
        var m = rx.Match(selected);
        if (m.Success && m.Index == 0 && m.Length == selected.Length)
        {
            var replaced = rx.Replace(selected, repl, 1);
            EditorBox.Text = text[..s] + replaced + text[end..];
            EditorBox.SelectionStart = s + replaced.Length;
            EditorBox.SelectionEnd = s + replaced.Length;
        }
        FindNextMatch();
    }

    private void OnReplaceAll(object? sender, RoutedEventArgs e)
    {
        var query = FindBox.Text ?? string.Empty;
        var repl = ReplaceBox.Text ?? string.Empty;
        var text = EditorBox.Text ?? string.Empty;
        var rx = BuildSearchRegex(query);
        if (rx is null || string.IsNullOrEmpty(text)) return;

        var count = rx.Count(text);
        EditorBox.Text = rx.Replace(text, repl);
        FindStatusText.Text = count > 0 ? $"{count} replaced" : "0";
    }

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
        else if (e.PropertyName == nameof(DocViewModel.IsTypewriterMode))
        {
            var typewriter = ViewModel?.IsTypewriterMode == true;
            var pad = typewriter ? new Thickness(20, 220, 20, 220) : new Thickness(20, 22);
            EditorBox.Padding = pad;
            EditorHighlightLayer.Padding = pad;
            LineNumbersGutter.Padding = typewriter ? new Thickness(10, 220, 8, 220) : new Thickness(10, 22, 8, 22);
        }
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
    private void OnFormatTask(object? sender, RoutedEventArgs e) => PrefixLine("- [ ] ");

    private void OnFormatCallout(object? sender, RoutedEventArgs e)
    {
        var text = EditorBox.Text ?? string.Empty;
        var caret = Math.Clamp(EditorBox.CaretIndex, 0, text.Length);
        const string snippet = "\n> [!NOTE]\n> Key callout details here.\n";
        EditorBox.Text = text.Insert(caret, snippet);
        EditorBox.CaretIndex = caret + snippet.Length;
        EditorBox.Focus();
    }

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

    private async void OnVaultFileClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: VaultFileItem item })
            await ViewModel.OpenVaultFileAsync(item);
    }

    private async void OnBacklinkClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: VaultBacklink link })
            await ViewModel.OpenBacklinkAsync(link);
    }

    private async void OnGraphNodeClicked(string filePath)
    {
        if (ViewModel is not null)
            await ViewModel.OpenGraphNodeAsync(filePath);
    }

    private static void OnPreviewLinkClicked(object? sender, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme.ToLowerInvariant() is "http" or "https" or "mailto")
        {
            try { Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true }); }
            catch { /* ignore on headless CI */ }
        }
    }

    private async void OnPreviewWikiLinkClicked(object? sender, string target)
    {
        if (ViewModel is not null)
            await ViewModel.OpenWikiLinkAsync(target);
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
