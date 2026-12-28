using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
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
        Canvas.MarkupSelected += (_, id) => { if (ViewModel is not null) ViewModel.SelectedMarkupId = id; };
        Canvas.SpotHealDrawn += (_, h) => ViewModel?.OnSpotHealDrawn(h.TargetX, h.TargetY, h.SourceX, h.SourceY);
        Canvas.RadialMaskDrawn += (_, r) => ViewModel?.OnRadialMaskDrawn(r.Cx, r.Cy, r.Rx, r.Ry);
        ToneCurveEditor.DragStarted += (_, _) => ViewModel?.BeginSliderDrag();
        ToneCurveEditor.DragCompleted += (_, _) => ViewModel?.EndSliderDrag();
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

    private async void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.Source is TextBox) return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (ctrl && e.Key == Key.C)
        {
            await CopyImageToClipboardAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.V)
        {
            await PasteImageFromClipboardAsync();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Delete or Key.Back && ViewModel.HasSelectedMarkup)
        {
            ViewModel.DeleteSelectedMarkup();
            e.Handled = true;
        }
        else if (e.Key == Key.Left && ViewModel.CanNavigateSiblings)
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

    private async Task CopyImageToClipboardAsync()
    {
        if (ViewModel is null) return;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is null) return;
            var pngBytes = ViewModel.ExportRenderedPngBytes();
            var b64 = "data:image/png;base64," + Convert.ToBase64String(pngBytes);
            await top.Clipboard.SetTextAsync(b64);
            ViewModel.TelemetryText = "Copied image PNG to clipboard";
        }
        catch { /* ignore headless clipboard */ }
    }

    private async Task PasteImageFromClipboardAsync()
    {
        if (ViewModel is null) return;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is null) return;
            var text = await top.Clipboard.TryGetTextAsync();
            if (string.IsNullOrWhiteSpace(text)) return;
            if (text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = text.IndexOf(',');
                if (comma > 0)
                {
                    var raw = Convert.FromBase64String(text[(comma + 1)..]);
                    ViewModel.LoadImageBytes(raw);
                    return;
                }
            }
            var trimmed = text.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                var bytes = await File.ReadAllBytesAsync(trimmed);
                ViewModel.LoadImageBytes(bytes);
            }
        }
        catch { /* ignore invalid clipboard */ }
    }
}
