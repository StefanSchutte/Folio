using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Diff.UI.ViewModels;

namespace Folio.Diff.UI.Views;

public partial class DiffView : UserControl
{
    private DiffViewModel? _vm;
    private bool _committingInlineEdit;

    public DiffView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => AttachVm(DataContext as DiffViewModel);
        DetachedFromVisualTree += (_, _) => DetachVm();
        SideMinimap.RowJumpRequested += (_, idx) => _vm?.JumpToMinimapRow(idx);
        UnifiedMinimap.RowJumpRequested += (_, idx) => _vm?.JumpToMinimapRow(idx);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachVm();
        AttachVm(DataContext as DiffViewModel);
    }

    private void AttachVm(DiffViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_vm, vm)) return;
        _vm = vm;
        _vm.ScrollToRowRequested += OnScrollToRowRequested;
    }

    private void DetachVm()
    {
        if (_vm is not null)
        {
            _vm.ScrollToRowRequested -= OnScrollToRowRequested;
            _vm = null;
        }
    }

    private void OnScrollToRowRequested(object? sender, int index)
    {
        if (index < 0 || _vm is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_vm is null) return;
            if (_vm.IsSideBySide && index < SideBySideList.ItemCount)
                SideBySideList.ScrollIntoView(index);
            else if (_vm.IsUnified && index < UnifiedList.ItemCount)
                UnifiedList.ScrollIntoView(index);
            else if (_vm.IsBinaryHexMode && index < HexDiffList.ItemCount)
                HexDiffList.ScrollIntoView(index);
            else if (_vm.IsSpreadsheetMode && index < SheetDiffList.ItemCount)
                SheetDiffList.ScrollIntoView(index);
        }, DispatcherPriority.Loaded);
    }

    private void OnInlineMergeLeftToRight(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { Tag: int hunkIdx })
            _vm.MergeSpecificHunk(hunkIdx, leftToRight: true);
    }

    private void OnInlineMergeRightToLeft(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { Tag: int hunkIdx })
            _vm.MergeSpecificHunk(hunkIdx, leftToRight: false);
    }

    private void CommitInlineSafe(bool isLeft, int lineNo, string text)
    {
        if (_vm is null || _committingInlineEdit) return;
        _committingInlineEdit = true;
        try
        {
            _vm.CommitInlineLineEdit(isLeft, lineNo, text);
        }
        finally
        {
            Dispatcher.UIThread.Post(() => _committingInlineEdit = false, DispatcherPriority.Background);
        }
    }

    private void OnInlineLeftLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: int lineNo } tb)
            CommitInlineSafe(isLeft: true, lineNo, tb.Text ?? string.Empty);
    }

    private void OnInlineRightLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { Tag: int lineNo } tb)
            CommitInlineSafe(isLeft: false, lineNo, tb.Text ?? string.Empty);
    }

    private void OnInlineLeftKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox { Tag: int lineNo } tb)
        {
            CommitInlineSafe(isLeft: true, lineNo, tb.Text ?? string.Empty);
            e.Handled = true;
        }
    }

    private void OnInlineRightKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox { Tag: int lineNo } tb)
        {
            CommitInlineSafe(isLeft: false, lineNo, tb.Text ?? string.Empty);
            e.Handled = true;
        }
    }

    private void OnDiffFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _vm.FindPrev();
            else _vm.FindNext();
            e.Handled = true;
        }
    }

    private void OnHexOffsetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _vm is not null)
        {
            _vm.JumpToHexOffset();
            e.Handled = true;
        }
    }

    private void OnResolveConflictLeft(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { Tag: int idx })
            _vm.ResolveSingleConflict(idx, "Left");
    }

    private void OnResolveConflictRight(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { Tag: int idx })
            _vm.ResolveSingleConflict(idx, "Right");
    }

    private void OnResolveConflictBoth(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Button { Tag: int idx })
            _vm.ResolveSingleConflict(idx, "Both");
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.F7) { _vm.PrevHunk(); e.Handled = true; return; }
        if (e.Key == Key.F8) { _vm.NextHunk(); e.Handled = true; return; }
        if (e.Key == Key.Escape && _vm.IsFindOpen) { _vm.CloseFind(); e.Handled = true; return; }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl) return;
        if (e.Key == Key.F)
        {
            _vm.OpenFind();
            Dispatcher.UIThread.Post(() => { DiffFindBox.Focus(); DiffFindBox.SelectAll(); });
            e.Handled = true;
        }
        else if (e.Key == Key.Z && e.Source is not TextBox && _vm.CanUndo)
        {
            _vm.Undo();
            e.Handled = true;
        }
        else if (e.Key == Key.Y && e.Source is not TextBox && _vm.CanRedo)
        {
            _vm.Redo();
            e.Handled = true;
        }
    }

    private async void OnFolderEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is not null)
        {
            try { await _vm.OpenSelectedFolderEntryAsync(); } catch { /* handled in VM */ }
        }
    }
}
