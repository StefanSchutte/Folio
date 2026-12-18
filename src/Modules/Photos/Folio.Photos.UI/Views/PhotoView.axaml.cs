using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Folio.Photos.UI.ViewModels;

namespace Folio.Photos.UI.Views;

public partial class PhotoView : UserControl
{
    public PhotoView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Canvas.ZoomChangedByUser += (_, z) => ViewModel?.UpdateZoomFromCanvas(z);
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
        if (ViewModel is not null)
        {
            ViewModel.FitRequested -= OnFitRequested;
            ViewModel.FitRequested += OnFitRequested;
            ViewModel.ActualSizeRequested -= OnActualRequested;
            ViewModel.ActualSizeRequested += OnActualRequested;
            ViewModel.ZoomByRequested -= OnZoomByRequested;
            ViewModel.ZoomByRequested += OnZoomByRequested;
        }
    }

    private void OnFitRequested(object? sender, EventArgs e) => Canvas.FitToViewport();
    private void OnActualRequested(object? sender, EventArgs e) => Canvas.ZoomToActual();
    private void OnZoomByRequested(object? sender, double factor) => Canvas.ZoomBy(factor);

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
