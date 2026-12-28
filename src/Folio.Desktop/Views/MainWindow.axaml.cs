using System.ComponentModel;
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
    private MainWindowViewModel? _boundViewModel;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Closing += OnWindowClosing;
        Activated += (_, _) => ViewModel?.CheckActiveTabExternalModification();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _boundViewModel = ViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
            UpdateSplitLayout(_boundViewModel.IsSplitViewOpen);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsSplitViewOpen) && ViewModel is not null)
            UpdateSplitLayout(ViewModel.IsSplitViewOpen);
    }

    private void UpdateSplitLayout(bool isSplitOpen)
    {
        if (DocumentWorkspaceGrid is null || DocumentWorkspaceGrid.ColumnDefinitions.Count < 3)
            return;

        if (isSplitOpen)
        {
            DocumentWorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            DocumentWorkspaceGrid.ColumnDefinitions[1].Width = new GridLength(5, GridUnitType.Pixel);
            DocumentWorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            DocumentWorkspaceGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            DocumentWorkspaceGrid.ColumnDefinitions[1].Width = new GridLength(0, GridUnitType.Pixel);
            DocumentWorkspaceGrid.ColumnDefinitions[2].Width = new GridLength(0, GridUnitType.Pixel);
        }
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

        if (e.Key == Key.Escape && ViewModel.IsSettingsOpen)
        {
            e.Handled = true;
            ViewModel.CloseSettings();
            return;
        }

        // Exclude AltGr (Control+Alt on European layouts) from triggering suite shortcuts.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl)
            return;

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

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
                    if (shift)
                        await ViewModel.SaveActiveAsAsync();
                    else
                        await ViewModel.SaveActiveAsync();
                    break;
                case Key.T:
                    e.Handled = true;
                    if (shift)
                        await ViewModel.ReopenLastClosedTabAsync();
                    else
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
                case Key.OemBackslash:
                case Key.OemPipe:
                    e.Handled = true;
                    ViewModel.ToggleSplitView();
                    break;
                case Key.OemComma:
                    e.Handled = true;
                    ViewModel.ToggleSettings();
                    break;
                case Key.Tab:
                    e.Handled = true;
                    if (shift)
                        ViewModel.SelectPreviousTab();
                    else
                        ViewModel.SelectNextTab();
                    break;
                case Key.D1:
                case Key.D2:
                case Key.D3:
                case Key.D4:
                case Key.D5:
                case Key.D6:
                case Key.D7:
                case Key.D8:
                case Key.D9:
                    if (!shift)
                    {
                        e.Handled = true;
                        ViewModel.SelectTabByIndex(e.Key - Key.D1);
                    }
                    break;
                case Key.Z:
                    if (FocusManager?.GetFocusedElement() is not TextBox)
                    {
                        e.Handled = true;
                        if (shift)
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

    private void OnTabPinClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
            ViewModel.TogglePinTab(tab);
    }

    private void OnTabSplitRightClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
            ViewModel.SplitTabRight(tab);
    }

    private async void OnTabCloseMenuClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
        {
            try { await ViewModel.CloseTabAsync(tab); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Close failed: {ex.Message}"; }
        }
    }

    private async void OnTabCloseOthersClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
        {
            try { await ViewModel.CloseOtherTabsAsync(tab); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Close others failed: {ex.Message}"; }
        }
    }

    private async void OnTabCloseRightClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
        {
            try { await ViewModel.CloseTabsToRightAsync(tab); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Close right failed: {ex.Message}"; }
        }
    }

    private async void OnTabCopyPathClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
        {
            if (string.IsNullOrWhiteSpace(tab.FilePath))
            {
                ViewModel.StatusMessage = "Document has not been saved to disk yet";
                return;
            }
            if (Clipboard is not null)
            {
                await Clipboard.SetTextAsync(tab.FilePath);
                ViewModel.StatusMessage = $"Copied path: {tab.FilePath}";
            }
        }
    }

    private void OnTabRevealClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: DocumentTabViewModel tab })
            ViewModel.RevealInExplorer(tab);
    }

    private async void OnRecentFileClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
        {
            try { await ViewModel.OpenFileAsync(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Open failed: {ex.Message}"; }
        }
    }

    private async void OnUserTemplateClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
        {
            try { await ViewModel.OpenFromTemplateAsync(path); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Open template failed: {ex.Message}"; }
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

    private void OnDeleteTemplateClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
        {
            e.Handled = true;
            ViewModel.DeleteUserTemplate(path);
        }
    }

    private async void OnConvertSingleClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: ConverterCardViewModel card })
        {
            try { await ViewModel.ConvertSingleFileAsync(card); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Conversion failed: {ex.Message}"; }
        }
    }

    private async void OnConvertBatchClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: ConverterCardViewModel card })
        {
            try { await ViewModel.BatchConvertFolderAsync(card); }
            catch (Exception ex) { ViewModel.StatusMessage = $"Batch failed: {ex.Message}"; }
        }
    }

    private void OnSettingsBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        ViewModel?.CloseSettings();
    }

    private void OnSettingsCardPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
