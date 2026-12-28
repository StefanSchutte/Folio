using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Folio.Pdf.UI.Controls;
using Folio.Pdf.UI.Models;
using Folio.Pdf.UI.ViewModels;

namespace Folio.Pdf.UI.Views;

public partial class PdfViewerView : UserControl
{
    private TopLevel? _attachedTopLevel;
    private PdfViewerViewModel? _wiredVm;

    public PdfViewerView()
    {
        InitializeComponent();
        AttachedToVisualTree += OnAttached;
        DetachedFromVisualTree += OnDetached;
        DataContextChanged += OnDataContextChanged;
        PageScrollViewer.AddHandler(PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel);
    }

    private PdfViewerViewModel? ViewModel => DataContext as PdfViewerViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnwireViewModelEvents();
        WireViewModelEvents();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        WireViewModelEvents();
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        _attachedTopLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
        Dispatcher.UIThread.Post(NotifyViewport, DispatcherPriority.Loaded);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // Tab switches trigger DetachedFromVisualTree; only DocumentTabViewModel.DisposeAsync
        // disposes the view model when the tab is actually closed.
        _attachedTopLevel?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
        _attachedTopLevel = null;
        UnwireViewModelEvents();
    }

    private void UnwireViewModelEvents()
    {
        if (_wiredVm is null) return;
        _wiredVm.ScrollToOffsetRequested -= OnScrollToOffsetRequested;
        _wiredVm.FocusSearchRequested -= OnFocusSearchRequested;
        _wiredVm.FocusTextInputRequested -= OnFocusTextInputRequested;
        _wiredVm = null;
    }

    private void WireViewModelEvents()
    {
        if (ViewModel is null || ReferenceEquals(_wiredVm, ViewModel)) return;
        UnwireViewModelEvents();
        _wiredVm = ViewModel;
        _wiredVm.ScrollToOffsetRequested += OnScrollToOffsetRequested;
        _wiredVm.FocusSearchRequested += OnFocusSearchRequested;
        _wiredVm.FocusTextInputRequested += OnFocusTextInputRequested;
    }

    private void OnFocusSearchRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        });
    }

    private void OnFocusTextInputRequested(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            AnnotationTextBox.Focus();
            AnnotationTextBox.SelectAll();
        });
    }

    private void OnTopLevelKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
            return;

        if (e.Key == Key.Escape)
        {
            if (ViewModel.IsTextInputOpen)
            {
                ViewModel.CancelTextInput();
                e.Handled = true;
            }
            else if (ViewModel.IsSearchOpen)
            {
                ViewModel.CloseSearch();
                e.Handled = true;
            }
            else if (ViewModel.ActiveTool != PdfEditTool.Select)
            {
                ViewModel.ActiveTool = PdfEditTool.Select;
                e.Handled = true;
            }
            return;
        }

        if (e.Key is Key.Delete or Key.Back && _attachedTopLevel?.FocusManager?.GetFocusedElement() is not TextBox)
        {
            if (ViewModel.DeleteSelectedAnnotation())
            {
                e.Handled = true;
                return;
            }
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl)
            return;

        switch (e.Key)
        {
            case Key.F:
                ViewModel.OpenSearch();
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                ViewModel.ZoomIn();
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                ViewModel.ZoomOut();
                e.Handled = true;
                break;
            case Key.D0:
            case Key.NumPad0:
                ViewModel.ResetZoom();
                e.Handled = true;
                break;
            case Key.B:
                ViewModel.ToggleThumbnailRail();
                e.Handled = true;
                break;
        }
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (ViewModel is null)
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl)
            return;

        if (e.Delta.Y > 0)
            ViewModel.ZoomIn();
        else if (e.Delta.Y < 0)
            ViewModel.ZoomOut();

        e.Handled = true;
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e) => NotifyViewport();

    private void OnScrollToOffsetRequested(object? sender, double offsetY)
    {
        PageScrollViewer.Offset = new Vector(PageScrollViewer.Offset.X, offsetY);
    }

    private void NotifyViewport()
    {
        var vp = PageScrollViewer.Viewport;
        if (vp.Height <= 0 || vp.Width <= 0)
            return;

        ViewModel?.OnViewportChanged(PageScrollViewer.Offset.Y, vp.Height, vp.Width);
    }

    private void OnPageInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ViewModel?.CommitPageInput();
            e.Handled = true;
        }
    }

    private void OnPageInputLostFocus(object? sender, RoutedEventArgs e) => ViewModel?.CommitPageInput();

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.Key == Key.Enter)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                ViewModel.PreviousMatch();
            else
                ViewModel.NextMatch();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CloseSearch();
            e.Handled = true;
        }
    }

    private void OnAnnotationTextKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null) return;
        if (e.Key == Key.Enter)
        {
            ViewModel.CommitTextInput();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ViewModel.CancelTextInput();
            e.Handled = true;
        }
    }

    private void OnOverlayAnnotationCreated(object? sender, AnnotationCreatedEventArgs e)
        => ViewModel?.OnAnnotationCreated(e.PageId, e.Annotation);

    private void OnOverlayAnnotationSelected(object? sender, AnnotationSelectedEventArgs e)
        => ViewModel?.OnAnnotationSelected(e.PageId, e.Annotation);

    private void OnOverlayAnnotationMoved(object? sender, AnnotationMovedEventArgs e)
        => ViewModel?.OnAnnotationMoved(e.PageId, e.AnnotationId, e.DeltaX, e.DeltaY);

    private void OnOverlayAnnotationResized(object? sender, AnnotationResizedEventArgs e)
        => ViewModel?.OnAnnotationResized(e.PageId, e.AnnotationId, e.NextRect);

    private void OnOverlayTextPlacementRequested(object? sender, TextPlacementEventArgs e)
        => ViewModel?.BeginTextInput(e.PageId, e.NormX, e.NormY);

    private void OnOverlayTextEditRequested(object? sender, TextEditRequestedEventArgs e)
        => ViewModel?.BeginEditTextAnnotation(e.PageId, e.Annotation);

    private async void OnOverlayTextRegionSelected(object? sender, TextRegionSelectedEventArgs e)
    {
        if (ViewModel is not null)
            await ViewModel.OnTextRegionSelectedAsync(e.PageId, e.Region);
    }

    private void OnOverlayMeasurementUpdated(object? sender, MeasurementUpdatedEventArgs e)
        => ViewModel?.OnMeasurementUpdated(e.Summary);

    private void OnOverlayCropBoxDrawn(object? sender, CropBoxDrawnEventArgs e)
        => ViewModel?.OnCropBoxDrawn(e.PageId, e.CropBox);

    private async void OnOverlayFormFieldDrawn(object? sender, FormFieldDrawnEventArgs e)
    {
        if (ViewModel is not null)
            await ViewModel.OnFormFieldDrawnAsync(e.PageId, e.Rect);
    }

    private void OnOrganizerMoveLeftClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfPageViewModel p }) ViewModel.OrganizerMovePage(p, -1);
    }

    private void OnOrganizerMoveRightClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfPageViewModel p }) ViewModel.OrganizerMovePage(p, 1);
    }

    private void OnOrganizerRotateClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfPageViewModel p }) ViewModel.OrganizerRotatePage(p, 90);
    }

    private void OnOrganizerDuplicateClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfPageViewModel p }) ViewModel.OrganizerDuplicatePage(p);
    }

    private void OnOrganizerDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfPageViewModel p }) ViewModel.OrganizerDeletePage(p);
    }

    private async void OnCopySelectedTextClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || string.IsNullOrEmpty(ViewModel.SelectedTextFull)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(ViewModel.SelectedTextFull);
            ViewModel.TelemetryText = "Copied selected PDF text to clipboard";
        }
    }

    private void OnAnnotationItemClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfAnnotationSummaryItem item })
            ViewModel.JumpToAnnotation(item);
    }

    private void OnDeleteAnnotationItemClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: PdfAnnotationSummaryItem item })
            ViewModel.DeleteAnnotationItem(item);
    }

    private void OnDeleteSavedSignatureClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: string path })
            ViewModel.DeleteSavedSignature(path);
    }

    private void OnClearSignaturePadClicked(object? sender, RoutedEventArgs e)
        => SignaturePad.Clear();

    private void OnPlaceDrawnSignatureClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var bytes = SignaturePad.ExportDrawnPng();
        if (bytes is not null)
        {
            ViewModel.PlaceSignatureBytes(bytes, saveToStore: false);
            SignaturePad.Clear();
        }
    }

    private void OnSaveAndPlaceDrawnSignatureClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var bytes = SignaturePad.ExportDrawnPng();
        if (bytes is not null)
        {
            ViewModel.PlaceSignatureBytes(bytes, saveToStore: true, label: $"Sign_{DateTime.Now:MMdd_HHmm}");
            SignaturePad.Clear();
        }
    }

    private void OnPlaceTypedSignatureClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null) return;
        var bytes = SignaturePadControl.RenderTypedSignaturePng(ViewModel.TypedSignatureName, ViewModel.SignatureInkHex);
        if (bytes is not null)
            ViewModel.PlaceSignatureBytes(bytes, saveToStore: true, label: ViewModel.TypedSignatureName.Trim());
    }

    private void OnSavedSignatureClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: SavedSignatureItem item })
            ViewModel.PlaceSignatureBytes(item.PngBytes, saveToStore: false);
    }

    private void OnBookmarkClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: int pageNumber })
            ViewModel.GoToPage(pageNumber);
    }

    private void OnDeleteBookmarkClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is Button { Tag: Folio.Pdf.Core.Models.PdfBookmarkItem item })
            ViewModel.DeleteBookmark(item);
    }
}
