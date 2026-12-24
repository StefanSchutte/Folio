using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Services;
using Folio.Pdf.UI.Helpers;

namespace Folio.Pdf.UI.ViewModels;

public sealed partial class PdfPageViewModel : ObservableObject, IDisposable
{
    private const double PointsPerInch = 72.0;
    private const double DipPerInch = 96.0;
    private const double PointsToDip = DipPerInch / PointsPerInch;
    private const double ThumbnailMaxWidth = 116.0;
    private const int ThumbnailDpi = 36;

    private readonly PdfDocumentSession _session;
    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _thumbCts;
    private int _renderedDpi;
    private int _renderedRotation;
    private bool _renderedInverted;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayNumber))]
    private int _logicalIndex;

    [ObservableProperty]
    private Bitmap? _pageImage;

    [ObservableProperty]
    private Bitmap? _thumbnailImage;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private double _displayWidth;

    [ObservableProperty]
    private double _displayHeight;

    [ObservableProperty]
    private double _thumbnailWidth;

    [ObservableProperty]
    private double _thumbnailHeight;

    [ObservableProperty]
    private bool _isCurrent;

    [ObservableProperty]
    private IReadOnlyList<PdfAnnotation> _annotations;

    [ObservableProperty]
    private IReadOnlyList<PdfSearchMatch>? _searchMatches;

    [ObservableProperty]
    private PdfWatermarkOptions? _watermark;

    [ObservableProperty]
    private string? _pageNumberFooter;

    [ObservableProperty]
    private string? _batesFooter;

    [ObservableProperty]
    private string? _headerPreviewText;

    [ObservableProperty]
    private string? _customFooterPreviewText;

    [ObservableProperty]
    private IReadOnlyList<NormalizedRect>? _selectedTextRects;

    [ObservableProperty]
    private NormalizedRect? _cropBox;

    [ObservableProperty]
    private double _widthPoints = 595.0;

    [ObservableProperty]
    private double _heightPoints = 842.0;

    [ObservableProperty]
    private int _overlayVersion;

    public PdfPageViewModel(PdfDocumentSession session, int logicalIndex, PdfPageInfo info)
    {
        _session = session;
        PageId = info.Id;
        _logicalIndex = logicalIndex;
        _annotations = info.Annotations;
        ApplyPageInfo(info, 1.0, invalidateImages: false);
    }

    public string PageId { get; }
    public int DisplayNumber => LogicalIndex + 1;
    public int RotationDegrees { get; private set; }

    public void SyncFrom(int logicalIndex, PdfPageInfo info, double zoomFactor, PdfWatermarkOptions? watermark)
    {
        LogicalIndex = logicalIndex;
        var rotationChanged = RotationDegrees != info.RotationDegrees;
        Annotations = info.Annotations;
        Watermark = watermark;
        CropBox = info.CropBox;
        ApplyPageInfo(info, zoomFactor, invalidateImages: rotationChanged);
        OverlayVersion++;
    }

    public void NotifyOverlayChanged() => OverlayVersion++;

    private void ApplyPageInfo(PdfPageInfo info, double zoomFactor, bool invalidateImages)
    {
        WidthPoints = info.EffectiveWidthPoints;
        HeightPoints = info.EffectiveHeightPoints;
        RotationDegrees = info.RotationDegrees;

        var aspect = WidthPoints > 0 ? HeightPoints / WidthPoints : 1.414;
        ThumbnailWidth = ThumbnailMaxWidth;
        ThumbnailHeight = Math.Clamp(ThumbnailMaxWidth * aspect, 40, 220);

        UpdateZoom(zoomFactor);

        if (invalidateImages)
        {
            ReleasePageImage();
            ReleaseThumbnail();
        }
    }

    public void UpdateZoom(double zoomFactor)
    {
        DisplayWidth = Math.Max(40, WidthPoints * PointsToDip * zoomFactor);
        DisplayHeight = Math.Max(40, HeightPoints * PointsToDip * zoomFactor);
    }

    public void EnsureRendered(int targetDpi, RenderPriority priority, bool invertColors = false, Action? onRenderCompleted = null)
    {
        if (_disposed)
            return;

        if (PageImage is not null && _renderedDpi == targetDpi && _renderedRotation == RotationDegrees && _renderedInverted == invertColors)
            return;

        CancelPendingRender();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var token = cts.Token;
        var indexSnapshot = LogicalIndex;
        var rotSnapshot = RotationDegrees;
        IsLoading = true;

        _ = Task.Run(async () =>
        {
            try
            {
                var rendered = await _session.RenderPageAsync(indexSnapshot, targetDpi, priority, token);
                if (token.IsCancellationRequested || _disposed)
                    return;

                var bitmap = BitmapConverter.ToAvaloniaBitmap(rendered, invertColors);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || _disposed || !ReferenceEquals(_renderCts, cts))
                    {
                        bitmap.Dispose();
                        return;
                    }

                    var old = PageImage;
                    PageImage = bitmap;
                    _renderedDpi = targetDpi;
                    _renderedRotation = rotSnapshot;
                    _renderedInverted = invertColors;
                    IsLoading = false;
                    old?.Dispose();
                    onRenderCompleted?.Invoke();
                });
            }
            catch (OperationCanceledException)
            {
                // Preempted by scroll or zoom change.
            }
            catch
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_renderCts, cts))
                        IsLoading = false;
                });
            }
        });
    }

    public void EnsureThumbnail()
    {
        if (_disposed || ThumbnailImage is not null || _thumbCts is not null)
            return;

        var cts = new CancellationTokenSource();
        _thumbCts = cts;
        var token = cts.Token;
        var indexSnapshot = LogicalIndex;

        _ = Task.Run(async () =>
        {
            try
            {
                var rendered = await _session.RenderPageAsync(indexSnapshot, ThumbnailDpi, RenderPriority.Thumbnail, token);
                if (token.IsCancellationRequested || _disposed)
                    return;

                var bitmap = BitmapConverter.ToAvaloniaBitmap(rendered);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || _disposed)
                    {
                        bitmap.Dispose();
                        return;
                    }

                    ThumbnailImage = bitmap;
                });
            }
            catch (OperationCanceledException)
            {
                // Ignored on close or rotation.
            }
            catch
            {
                // Keep placeholder.
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_thumbCts, cts))
                    {
                        _thumbCts.Dispose();
                        _thumbCts = null;
                    }
                });
            }
        });
    }

    public void CancelPendingRender()
    {
        if (_renderCts is null)
            return;

        _renderCts.Cancel();
        _renderCts.Dispose();
        _renderCts = null;
        IsLoading = false;
    }

    public void ReleasePageImage()
    {
        CancelPendingRender();
        if (PageImage is null)
            return;

        var old = PageImage;
        PageImage = null;
        _renderedDpi = 0;
        old.Dispose();
    }

    private void ReleaseThumbnail()
    {
        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        _thumbCts = null;
        if (ThumbnailImage is null)
            return;

        var old = ThumbnailImage;
        ThumbnailImage = null;
        old.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReleasePageImage();
        ReleaseThumbnail();
    }
}
