using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Folio.Diff.UI.ViewModels;

namespace Folio.Diff.UI.Views;

public partial class DiffView : UserControl
{
    private DiffViewModel? _vm;

    public DiffView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => AttachVm(DataContext as DiffViewModel);
        DetachedFromVisualTree += (_, _) => DetachVm();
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
        }, DispatcherPriority.Loaded);
    }

    private async void OnFolderEntryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is not null)
        {
            try { await _vm.OpenSelectedFolderEntryAsync(); } catch { /* handled in VM */ }
        }
    }
}
