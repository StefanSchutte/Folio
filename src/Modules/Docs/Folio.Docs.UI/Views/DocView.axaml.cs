using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Folio.Docs.UI.ViewModels;

namespace Folio.Docs.UI.Views;

public partial class DocView : UserControl
{
    public DocView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private DocViewModel? ViewModel => DataContext as DocViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.PropertyChanged -= OnVmPropertyChanged;
            ViewModel.PropertyChanged += OnVmPropertyChanged;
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
        var start = Math.Min(EditorBox.SelectionStart, EditorBox.SelectionEnd);
        var end = Math.Max(EditorBox.SelectionStart, EditorBox.SelectionEnd);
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
        var lineStart = text.LastIndexOf('\n', Math.Max(0, caret - 1)) + 1;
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
    private void OnFormatQuote(object? sender, RoutedEventArgs e) => PrefixLine("> ");
}
