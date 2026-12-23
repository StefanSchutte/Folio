using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Folio.Photos.UI.ViewModels;

namespace Folio.Photos.UI.Views;

public partial class PhotoView : UserControl
{
    private PhotoViewModel? _wiredVm;

    public PhotoView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) => WireVm(ViewModel);
        DetachedFromVisualTree += (_, _) => UnwireVm();
        Canvas.ZoomChangedByUser += (_, z) => ViewModel?.UpdateZoomFromCanvas(z);
        Canvas.MarkupDrawn += (_, m) => ViewModel?.OnMarkupDrawn(m.Kind, m.X1, m.Y1, m.X2, m.Y2);
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnAnyPointerReleased, RoutingStrategies.Tunnel);
    }

    private void OnAnyPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual v && (v is Slider || v.FindAncestorOfType<Slider>() is not null))
            ViewModel?.BeginSliderDrag();
    }

    private void OnAnyPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        ViewModel?.EndSliderDrag();
    }

    private PhotoViewModel? ViewModel => DataContext as PhotoViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnwireVm();
        WireVm(ViewModel);
    }

    private void WireVm(PhotoViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_wiredVm, vm)) return;
        _wiredVm = vm;
        _wiredVm.FitRequested += OnFitRequested;
        _wiredVm.ActualSizeRequested += OnActualRequested;
        _wiredVm.ZoomByRequested += OnZoomByRequested;
    }

    private void UnwireVm()
    {
        if (_wiredVm is null) return;
        _wiredVm.FitRequested -= OnFitRequested;
        _wiredVm.ActualSizeRequested -= OnActualRequested;
        _wiredVm.ZoomByRequested -= OnZoomByRequested;
        _wiredVm = null;
    }

    private void OnFitRequested(object? sender, EventArgs e) => Canvas.FitToViewport();
    private void OnActualRequested(object? sender, EventArgs e) => Canvas.ZoomToActual();
    private void OnZoomByRequested(object? sender, double factor) => Canvas.ZoomBy(factor);

    private async void OnFilmstripClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PhotoFilmstripItem item })
            await ViewModel.OpenFilmstripItemAsync(item);
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.Source is TextBox) return;

        if (e.Key == Key.Left && ViewModel.CanNavigateSiblings)
        {
            _ = ViewModel.PreviousImageAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Right && ViewModel.CanNavigateSiblings)
        {
            _ = ViewModel.NextImageAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ViewModel.IsCropMode)
        {
            ViewModel.CancelCrop();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ViewModel.IsCropMode)
        {
            ViewModel.ApplyCrop();
            e.Handled = true;
        }
    }
}
