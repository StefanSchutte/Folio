using Avalonia;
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
    private bool _canvasEventsWired;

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
        DesignCanvas.ShowGrid = vm.ShowGrid;
        DesignCanvas.SnapToGrid = vm.SnapToGrid;
        DesignCanvas.ShowRulers = vm.ShowRulers;

        if (!_canvasEventsWired)
        {
            _canvasEventsWired = true;
            DesignCanvas.SelectionChanged += () => ViewModel?.RefreshLayersAndInspector();
            DesignCanvas.ViewportChanged += () => ViewModel?.SyncZoomLabel();
            DesignCanvas.CommitMutation += (desc, mutate) => ViewModel?.ExecuteCanvasMutation(desc, mutate);
            DesignCanvas.InlineEditRequested += OnInlineEditRequested;
            DesignCanvas.ToolChanged += tool => { if (ViewModel is { } v) v.ActiveTool = tool; };
            DesignCanvas.CommentPinPlaced += pt => ViewModel?.AddCommentAt(pt.X, pt.Y);
            DesignCanvas.CommentPinClicked += id => ViewModel?.JumpToComment(id);
            DesignCanvas.ColorSampled += hex => ViewModel?.OnColorSampledFromCanvas(hex);
        }
    }

    private void OnInlineEditRequested(DesignNode node)
    {
        _editingNodeId = node.Id;
        InlineEditBox.Text = node.IsFrame ? node.Name : node.Text;
        InlineEditHost.IsVisible = true;
        InlineEditBox.Focus();
        InlineEditBox.SelectAll();
    }

    private void OnInlineEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            OnInlineEditCancel(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            OnInlineEditCommit(sender, e);
            e.Handled = true;
        }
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

    private void OnInspectorFieldCommit(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasSelection: true } vm)
            vm.ApplyInspectorChanges();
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

    private void OnInsertComponentClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.InsertComponentInstance(id);
    }

    private void OnToggleCommentResolvedClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.ToggleCommentResolved(id);
    }

    private void OnDeleteCommentClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.DeleteComment(id);
    }

    private void OnCommentRowClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string id })
            ViewModel.JumpToComment(id);
    }

    private void OnColorTokenClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string hex })
            ViewModel.ApplyFillSwatch(hex);
    }

    private void OnRemoveColorTokenClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is MenuItem { Tag: string hex })
            ViewModel.RemoveColorToken(hex);
    }

    private void OnOpacitySliderCommit(object? sender, RoutedEventArgs e)
    {
        ViewModel?.CommitPendingOpacity();
    }

    private async void OnCopyCssClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is not null)
        {
            await top.Clipboard.SetTextAsync(ViewModel.DevCssCode);
            ViewModel.StatusText = $"Copied {ViewModel.DevCodeMode} code to clipboard";
        }
    }

    private async void OnCopyMermaidClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is not null)
        {
            await top.Clipboard.SetTextAsync(ViewModel.MermaidInput);
            ViewModel.StatusText = "Copied Mermaid diagram code to clipboard";
        }
    }

    private void OnDesignKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (e.Key == Key.Space && focused is not TextBox)
        {
            DesignCanvas.SetSpacePan(true);
            return;
        }
        if (e.Key is Key.LeftAlt or Key.RightAlt)
        {
            DesignCanvas.SetAltMeasure(true);
            return;
        }

        if (focused is TextBox or NumericUpDown)
            return;

        if (DesignCanvas.HasActivePenPath && e.Key == Key.Enter)
        {
            DesignCanvas.CommitPenPath(closed: false);
            e.Handled = true;
            return;
        }
        if (DesignCanvas.HasActivePenPath && e.Key == Key.Escape)
        {
            DesignCanvas.CancelPenPath();
            ViewModel.StatusText = "Cancelled pen path";
            e.Handled = true;
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.A: e.Handled = true; ViewModel.SelectAll(); return;
                case Key.C: e.Handled = true; ViewModel.CopySelected(); return;
                case Key.X: e.Handled = true; ViewModel.CutSelected(); return;
                case Key.V: e.Handled = true; ViewModel.PasteClipboard(); return;
                case Key.D: e.Handled = true; ViewModel.DuplicateSelected(); return;
                case Key.G:
                    e.Handled = true;
                    if (shift) ViewModel.UngroupSelected();
                    else ViewModel.GroupSelected();
                    return;
            }
            return;
        }

        var step = shift ? 10.0 : 1.0;
        switch (e.Key)
        {
            case Key.Left: ViewModel.NudgeSelected(-step, 0); e.Handled = true; break;
            case Key.Right: ViewModel.NudgeSelected(step, 0); e.Handled = true; break;
            case Key.Up: ViewModel.NudgeSelected(0, -step); e.Handled = true; break;
            case Key.Down: ViewModel.NudgeSelected(0, step); e.Handled = true; break;
            case Key.OemCloseBrackets:
                if (shift) ViewModel.BringToFront(); else ViewModel.BringForward();
                e.Handled = true; break;
            case Key.OemOpenBrackets:
                if (shift) ViewModel.SendToBack(); else ViewModel.SendBackward();
                e.Handled = true; break;
            case Key.D1 when shift: ViewModel.ZoomFit(); e.Handled = true; break;
            case Key.D2 when shift: ViewModel.ZoomSelection(); e.Handled = true; break;
            case Key.V: ViewModel.ActiveTool = DesignTool.Select; e.Handled = true; break;
            case Key.H: ViewModel.ActiveTool = DesignTool.Hand; e.Handled = true; break;
            case Key.F: ViewModel.ActiveTool = DesignTool.Frame; e.Handled = true; break;
            case Key.R: ViewModel.ActiveTool = DesignTool.Rectangle; e.Handled = true; break;
            case Key.O: ViewModel.ActiveTool = DesignTool.Ellipse; e.Handled = true; break;
            case Key.D: ViewModel.ActiveTool = DesignTool.Diamond; e.Handled = true; break;
            case Key.T: ViewModel.ActiveTool = DesignTool.Text; e.Handled = true; break;
            case Key.C: ViewModel.ActiveTool = DesignTool.Connector; e.Handled = true; break;
            case Key.P: ViewModel.ActiveTool = DesignTool.Pen; e.Handled = true; break;
            case Key.B: ViewModel.ActiveTool = DesignTool.Pencil; e.Handled = true; break;
            case Key.I: ViewModel.ActiveTool = DesignTool.Eyedropper; e.Handled = true; break;
            case Key.S: ViewModel.ActiveTool = DesignTool.Sticky; e.Handled = true; break;
            case Key.M: ViewModel.ActiveTool = DesignTool.Comment; e.Handled = true; break;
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
        else if (e.Key is Key.LeftAlt or Key.RightAlt)
            DesignCanvas.SetAltMeasure(false);
    }
}
