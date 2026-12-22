using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Folio.Archive.UI.ViewModels;

namespace Folio.Archive.UI.Views;

public partial class ArchiveView : UserControl
{
    public ArchiveView()
    {
        InitializeComponent();
    }

    private ArchiveViewModel? ViewModel => DataContext as ArchiveViewModel;

    private void OnBreadcrumbClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            ViewModel?.NavigateTo(path);
    }

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual v || v.FindAncestorOfType<ListBoxItem>() is null)
            return;
        if (ViewModel is not null)
            await ViewModel.OpenSelectedAsync();
    }
}
