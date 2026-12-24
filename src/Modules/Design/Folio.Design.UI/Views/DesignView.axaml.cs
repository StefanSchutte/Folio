using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Design.Core.Models;
using Folio.Design.UI.Controls;
using Folio.Design.UI.ViewModels;

namespace Folio.Design.UI.Views;

public partial class DesignView : UserControl
{
    private string? _editingNodeId;

    public DesignView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            if (DataContext is DesignViewModel vm)
            {
                DesignCanvas.Page = vm.CurrentPage;
                Dispatcher.UIThread.Post(() =>
                {
                    DesignCanvas.ZoomToFit();
                    vm.SyncZoomLabel();
                }, DispatcherPriority.Loaded);
            }
        };
    }

    private DesignViewModel? ViewModel => DataContext as DesignViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm) return;
        vm.CanvasControl = DesignCanvas;
        DesignCanvas.Page = vm.CurrentPage;
        DesignCanvas.SelectionChanged += () => vm.RefreshLayersAndInspector();
        DesignCanvas.ViewportChanged += () => vm.SyncZoomLabel();
        DesignCanvas.CommitMutation += (desc, mutate) => vm.ExecuteCanvasMutation(desc, mutate);
        DesignCanvas.InlineEditRequested += OnInlineEditRequested;
    }

    private void OnInlineEditRequested(DesignNode node)
    {
        _editingNodeId = node.Id;
        InlineEditBox.Text = node.Text;
        InlineEditHost.IsVisible = true;
        InlineEditBox.Focus();
        InlineEditBox.SelectAll();
    }

    private void OnInlineEditCommit(object? sender, RoutedEventArgs e)
    {
        if (_editingNodeId is not null && ViewModel is not null)
            ViewModel.CommitInlineText(_editingNodeId, InlineEditBox.Text ?? string.Empty);
        _editingNodeId = null;
        InlineEditHost.IsVisible = false;
    }

    private void OnInlineEditCancel(object? sender, RoutedEventArgs e)
    {
        _editingNodeId = null;
        InlineEditHost.IsVisible = false;
    }

    private void OnLayerClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.SelectLayerById(id);
    }

    private void OnToggleLayerVisClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.ToggleLayerVisibility(id);
    }

    private void OnToggleLayerLockClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.ToggleLayerLock(id);
    }

    private void OnStencilClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: StencilItem item })
            ViewModel.InsertStencil(item);
    }

    private async void OnCopyCssClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is not null)
        {
            await top.Clipboard.SetTextAsync(ViewModel.DevCssCode);
            ViewModel.StatusText = "Copied production CSS to clipboard";
        }
    }

    private void OnDesignKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.Key == Key.Space && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
        {
            DesignCanvas.SetSpacePan(true);
            return;
        }

        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.G:
                    e.Handled = true;
                    if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ViewModel.UngroupSelected();
                    else ViewModel.GroupSelected();
                    return;
                case Key.D:
                    e.Handled = true;
                    ViewModel.DuplicateSelected();
                    return;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.V: ViewModel.ActiveTool = DesignTool.Select; e.Handled = true; break;
            case Key.H: ViewModel.ActiveTool = DesignTool.Hand; e.Handled = true; break;
            case Key.F: ViewModel.ActiveTool = DesignTool.Frame; e.Handled = true; break;
            case Key.R: ViewModel.ActiveTool = DesignTool.Rectangle; e.Handled = true; break;
            case Key.O: ViewModel.ActiveTool = DesignTool.Ellipse; e.Handled = true; break;
            case Key.D: ViewModel.ActiveTool = DesignTool.Diamond; e.Handled = true; break;
            case Key.T: ViewModel.ActiveTool = DesignTool.Text; e.Handled = true; break;
            case Key.C: ViewModel.ActiveTool = DesignTool.Connector; e.Handled = true; break;
            case Key.P: ViewModel.ActiveTool = DesignTool.Pencil; e.Handled = true; break;
            case Key.S: ViewModel.ActiveTool = DesignTool.Sticky; e.Handled = true; break;
            case Key.Delete:
            case Key.Back:
                ViewModel.DeleteSelected();
                e.Handled = true;
                break;
        }
    }

    private void OnDesignKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
            DesignCanvas.SetSpacePan(false);
    }
}
