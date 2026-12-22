using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Folio.UI.ViewModels;

namespace Folio.Desktop.Views;

public partial class MainWindow : Window
{
    private bool _allowClose;
    private bool _isClosing;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += OnWindowClosing;
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || ViewModel is null)
            return;

        if (_isClosing)
        {
            e.Cancel = true;
            return;
        }

        if (!ViewModel.Tabs.Any(t => !t.IsHome && t.IsDirty && t.Session.CanSave))
            return;

        e.Cancel = true;
        _isClosing = true;
        try
        {
            foreach (var tab in ViewModel.Tabs.ToList())
            {
                if (!tab.IsHome && tab.IsDirty && tab.Session.CanSave)
                {
                    var ok = await ViewModel.CloseTabAsync(tab);
                    if (!ok)
                        return;
                }
            }

            _allowClose = true;
            Close();
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Close failed: {ex.Message}";
        }
        finally
        {
            _isClosing = false;
        }
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
            return;

        // Exclude AltGr (Control+Alt on European layouts) from triggering suite shortcuts.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl)
            return;

        try
        {
            switch (e.Key)
            {
                case Key.K:
                    e.Handled = true;
                    ViewModel.OpenCommandPalette();
                    break;
                case Key.O:
                    e.Handled = true;
                    await ViewModel.OpenFileDialogAsync();
                    break;
                case Key.S:
                    e.Handled = true;
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                        await ViewModel.SaveActiveAsAsync();
                    else
                        await ViewModel.SaveActiveAsync();
                    break;
                case Key.T:
                    e.Handled = true;
                    ViewModel.OpenHomeTab();
                    break;
                case Key.P:
                    e.Handled = true;
                    await ViewModel.PrintActiveAsync();
                    break;
                case Key.W:
                    e.Handled = true;
                    await ViewModel.CloseTabAsync(ViewModel.ActiveTab);
                    break;
                case Key.Z:
                    if (FocusManager?.GetFocusedElement() is not TextBox)
                    {
                        e.Handled = true;
                        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                            ViewModel.Redo();
                        else
                            ViewModel.Undo();
                    }
                    break;
                case Key.Y:
                    if (FocusManager?.GetFocusedElement() is not TextBox)
                    {
                        e.Handled = true;
                        ViewModel.Redo();
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Command failed: {ex.Message}";
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var hasFile = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = hasFile ? DragDropEffects.Copy : DragDropEffects.None;
        if (ViewModel is not null)
            ViewModel.IsDragOver = hasFile;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        if (ViewModel is not null)
            ViewModel.IsDragOver = false;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (ViewModel is null)
            return;

        ViewModel.IsDragOver = false;

        try
        {
            var files = e.DataTransfer.TryGetFiles();
            if (files is null)
                return;

            foreach (var item in files)
            {
                try
                {
                    if (item is IStorageFile file && file.TryGetLocalPath() is { } path)
                        await ViewModel.OpenFileAsync(path);
                }
                finally
                {
                    item.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = $"Drop failed: {ex.Message}";
        }
    }

    private async void OnCloseTabClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: DocumentTabViewModel tab })
        {
            e.Handled = true;
            try { await ViewModel.CloseTabAsync(tab); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Close tab failed: {ex.Message}"; }
        }
    }

    private async void OnRecentFileClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
        {
            try { await ViewModel.OpenFileAsync(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Open failed: {ex.Message}"; }
        }
    }

    private void OnTogglePinRecentClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
        {
            e.Handled = true;
            ViewModel.TogglePinRecent(path);
        }
    }

    private void OnRemoveRecentClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
        {
            e.Handled = true;
            ViewModel.RemoveRecent(path);
        }
    }
}
