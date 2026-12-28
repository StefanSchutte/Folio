using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Folio.Archive.Core.Models;
using Folio.Archive.UI.ViewModels;

namespace Folio.Archive.UI.Views;

public partial class ArchiveView : UserControl
{
    public ArchiveView()
    {
        InitializeComponent();
        EntryList.AddHandler(DragDrop.DropEvent, OnEntryListDrop);
    }

    private ArchiveViewModel? ViewModel => DataContext as ArchiveViewModel;

    private void OnBreadcrumbClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            ViewModel?.NavigateTo(path);
    }

    private void OnFolderTreeClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
            ViewModel?.NavigateTo(path);
    }

    private void OnEntrySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null || EntryList.SelectedItems is null) return;
        var list = EntryList.SelectedItems.OfType<ArchiveEntryInfo>().ToList();
        ViewModel.UpdateSelectedEntries(list);
    }

    private async void OnEntryListDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is null) return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        if (paths.Count > 0)
            await ViewModel.AddDroppedFilesAsync(paths);
    }

    private async void OnEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual v || v.FindAncestorOfType<ListBoxItem>() is null)
            return;
        if (ViewModel is not null)
            await ViewModel.OpenSelectedAsync();
    }

    private async void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null || e.Source is TextBox) return;
        if (e.Key == Key.Back && ViewModel.CanGoUp)
        {
            ViewModel.GoUp();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ViewModel.HasSelection)
        {
            await ViewModel.OpenSelectedAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && ViewModel.CanModify && ViewModel.HasSelection)
        {
            await ViewModel.DeleteSelectedAsync();
            e.Handled = true;
        }
    }
}
