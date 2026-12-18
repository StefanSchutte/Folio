using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        if (ViewModel is not null)
            await ViewModel.OpenSelectedAsync();
    }
}
