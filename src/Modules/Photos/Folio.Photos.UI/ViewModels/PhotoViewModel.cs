using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Photos.Core.Models;
using Folio.Photos.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Photos.UI.ViewModels;

public sealed record PhotoInfoRow(string Label, string Value);
public sealed record PhotoFilmstripItem(string FilePath, string FileName, bool IsCurrent, Bitmap? Thumbnail = null, int Rating = 0)
{
    public string RatingLabel => Rating > 0 ? new string('★', Rating) : string.Empty;
    public bool HasRating => Rating > 0;
}

public sealed partial class PhotoViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly PhotoDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private readonly DispatcherTimer _adjustDebounceTimer;
    private PhotoAdjustments? _pendingAsyncAdjustments;
    private bool _syncingSliders;
    private bool _syncingResize;
    private PhotoAdjustments? _sliderStartSnapshot;
    private string? _lastMetaKey;
    private IReadOnlyList<string> _siblings = [];
    private int _siblingIndex = -1;

    [ObservableProperty]
    private WriteableBitmap? _displayBitmap;

    [ObservableProperty]
    private WriteableBitmap? _originalBitmap;

    [ObservableProperty]
    private bool _isCompareMode;

    [ObservableProperty]
    private double? _cropAspectRatio;

    [ObservableProperty]
    private string _activeCropRatioLabel = "Free";

    [ObservableProperty]
    private PhotoHistogram? _histogram;

    [ObservableProperty]
    private double _zoom = 1.0;

    [ObservableProperty]
    private string _zoomText = "100%";

    [ObservableProperty]
    private bool _isCropMode;

    [ObservableProperty]
    private PhotoCropRect? _pendingCrop;

    [ObservableProperty]
    private bool _isInspectorVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAdjustTab))]
    [NotifyPropertyChangedFor(nameof(IsInfoTab))]
    private bool _showInfoTab;

    [ObservableProperty]
    private double _brightness; // -100..100

    [ObservableProperty]
    private double _contrast; // -100..100

    [ObservableProperty]
    private double _saturation; // -100..100

    [ObservableProperty]
    private double _temperature; // -100..100

    [ObservableProperty]
    private double _blur; // 0..12

    [ObservableProperty]
    private double _vignette; // 0..100

    [ObservableProperty]
    private double _sharpen; // 0..100

    [ObservableProperty]
    private double _exposure; // -2.0..+2.0

    [ObservableProperty]
    private double _highlights; // -100..100

    [ObservableProperty]
    private double _shadows; // -100..100

    [ObservableProperty]
    private double _tint; // -100..100

    [ObservableProperty]
    private double _levelsBlack; // 0..45

    [ObservableProperty]
    private double _levelsGamma = 1.0; // 0.3..3.0

    [ObservableProperty]
    private double _levelsWhite = 100; // 55..100

    [ObservableProperty]
    private double _straighten; // -45..+45

    [ObservableProperty]
    private double _curveShadows; // -40..+40

    [ObservableProperty]
    private double _curveMidtones; // -40..+40

    [ObservableProperty]
    private double _curveHighlights; // -40..+40

    [ObservableProperty]
    private double _clarity; // -100..+100

    [ObservableProperty]
    private double _splitToneStrength; // 0..100

    [ObservableProperty]
    private double _vibrance; // -100..+100

    [ObservableProperty]
    private double _whites; // -100..+100

    [ObservableProperty]
    private double _blacks; // -100..+100

    [ObservableProperty]
    private double _noiseReduction; // 0..100

    [ObservableProperty]
    private double _filmGrain; // 0..100

    [ObservableProperty]
    private double _radialMaskExposure = 0.5; // -2..+2 EV

    [ObservableProperty]
    private double _radialMaskSaturation = 12; // -100..+100

    [ObservableProperty]
    private double _radialMaskWarmth; // -100..+100

    [ObservableProperty]
    private bool _radialMaskInvert;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRating1))]
    [NotifyPropertyChangedFor(nameof(IsRating2))]
    [NotifyPropertyChangedFor(nameof(IsRating3))]
    [NotifyPropertyChangedFor(nameof(IsRating4))]
    [NotifyPropertyChangedFor(nameof(IsRating5))]
    private int _currentRating;

    [ObservableProperty]
    private int _minRatingFilter;

    public bool IsRating1 => CurrentRating >= 1;
    public bool IsRating2 => CurrentRating >= 2;
    public bool IsRating3 => CurrentRating >= 3;
    public bool IsRating4 => CurrentRating >= 4;
    public bool IsRating5 => CurrentRating >= 5;
    public bool HasSavedFile => !string.IsNullOrWhiteSpace(_session.FilePath);
    public PhotoCropRect? ActiveNonDestructiveCrop => _session.Adjustments.NonDestructiveCrop;
    public bool HasNonDestructiveCrop => _session.Adjustments.NonDestructiveCrop is { IsValid: true };
    public bool HasSpotHeals => _session.Adjustments.SpotHeals is { Count: > 0 };
    public bool HasRadialMasks => _session.Adjustments.RadialMasks is { Count: > 0 };
    public string LocalRetouchSummary => string.Create(CultureInfo.InvariantCulture,
        $"Heals: {_session.Adjustments.SpotHeals?.Count ?? 0} · Masks: {_session.Adjustments.RadialMasks?.Count ?? 0}");

    private readonly Dictionary<string, Bitmap> _thumbnailCache = new(StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private int _selectedHslChannel; // 0..7 (R,O,Y,G,A,B,P,M)

    [ObservableProperty]
    private double _hslChannelHue; // -30..+30 deg

    [ObservableProperty]
    private double _hslChannelSat; // -100..+100

    [ObservableProperty]
    private double _hslChannelLum; // -100..+100

    [ObservableProperty]
    private double _markupStrokeWidth = 3.2;

    [ObservableProperty]
    private string? _selectedMarkupId;

    private PhotoHslMixer _hslMixer = PhotoHslMixer.Identity;
    private static string? _copiedRecipeJson;

    public string[] HslChannelNames { get; } = ["Red", "Orange", "Yellow", "Green", "Aqua", "Blue", "Purple", "Magenta"];

    [ObservableProperty]
    private string _activeMarkupTool = "None";

    [ObservableProperty]
    private string _markupColorHex = "#EF4444";

    [ObservableProperty]
    private string _markupTextInput = "Callout";

    [ObservableProperty]
    private string _watermarkInput = string.Empty;

    [ObservableProperty]
    private int _exportQuality = 90;

    [ObservableProperty]
    private string _estimatedSizeText = string.Empty;

    [ObservableProperty]
    private bool _stripExifOnExport = true;

    [ObservableProperty]
    private bool _grayscale;

    [ObservableProperty]
    private bool _sepia;

    [ObservableProperty]
    private bool _invert;

    [ObservableProperty]
    private string _activePreset = "original";

    [ObservableProperty]
    private string _resizeWidthText = string.Empty;

    [ObservableProperty]
    private string _resizeHeightText = string.Empty;

    [ObservableProperty]
    private bool _lockAspectRatio = true;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private bool _canNavigateSiblings;

    [ObservableProperty]
    private string _siblingCounterText = string.Empty;

    public PhotoViewModel(
        PhotoDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;

        _adjustDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _adjustDebounceTimer.Tick += (_, _) =>
        {
            _adjustDebounceTimer.Stop();
            var next = _pendingAsyncAdjustments;
            _pendingAsyncAdjustments = null;
            if (next is not null && !_disposed)
            {
                _ = Task.Run(() =>
                {
                    if (!_disposed) _session.SetAdjustments(next, recordUndo: false);
                });
            }
        };

        _session.ImageChanged += OnSessionImageChanged;
        _session.StateChanged += OnSessionStateChanged;

        RefreshAll();
    }

    public ObservableCollection<PhotoInfoRow> InfoRows { get; } = [];
    public ObservableCollection<PhotoFilmstripItem> FilmstripItems { get; } = [];
    public IReadOnlyList<PhotoMarkupItem> Markups => _session.Markups;
    public bool HasMarkups => _session.Markups.Count > 0;
    public bool HasSelectedMarkup => !string.IsNullOrEmpty(SelectedMarkupId);
    public bool IsSpotHealActive => string.Equals(ActiveMarkupTool, "SpotHeal", StringComparison.OrdinalIgnoreCase);
    public bool IsRadialMaskActive => string.Equals(ActiveMarkupTool, "RadialMask", StringComparison.OrdinalIgnoreCase);
    public bool IsMarkupActive =>
        !string.Equals(ActiveMarkupTool, "None", StringComparison.OrdinalIgnoreCase) &&
        !IsSpotHealActive &&
        !IsRadialMaskActive;
    public bool IsDirty => _session.IsDirty;
    public bool CanUndo => _session.CommandHistory.CanUndo;
    public bool CanRedo => _session.CommandHistory.CanRedo;
    public bool IsAdjustTab => !ShowInfoTab;
    public bool IsInfoTab => ShowInfoTab;

    public event EventHandler? FitRequested;
    public event EventHandler? ActualSizeRequested;
    public event EventHandler<double>? ZoomByRequested;

    private void RefreshAll()
    {
        var (frame, hist) = _session.GetCurrentPreview();
        var nextBmp = new WriteableBitmap(
            new PixelSize(frame.Width, frame.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using (var fb = nextBmp.Lock())
        {
            var copyBytes = Math.Min(fb.RowBytes, frame.Stride);
            for (var y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(frame.BgraPixels, y * frame.Stride, fb.Address + y * fb.RowBytes, copyBytes);
            }
        }

        var old = DisplayBitmap;
        DisplayBitmap = nextBmp;
        old?.Dispose();
        Histogram = hist;

        if (IsCompareMode) RefreshOriginalBitmap();

        SyncSlidersFromSession();
        RefreshMetadataAndSiblings();
        UpdateEstimatedSize();
        UpdateTelemetry();
        OnPropertyChanged(nameof(Markups));
        OnPropertyChanged(nameof(HasMarkups));
        if (!string.IsNullOrEmpty(SelectedMarkupId) && !_session.Markups.Any(m => m.Id == SelectedMarkupId))
            SelectedMarkupId = null;
        OnPropertyChanged(nameof(HasSelectedMarkup));
    }

    private void UpdateEstimatedSize()
    {
        try
        {
            var bytes = _session.EstimateExportBytes(".jpg", ExportQuality);
            EstimatedSizeText = $"Est. JPEG ({ExportQuality}%): ~{FormatBytes(bytes)}";
        }
        catch { EstimatedSizeText = string.Empty; }
    }

    private void SyncSlidersFromSession()
    {
        _syncingSliders = true;
        try
        {
            var a = _session.Adjustments;
            Brightness = Math.Round(a.Brightness * 100);
            Contrast = Math.Round(a.Contrast * 100);
            Saturation = Math.Round(a.Saturation * 100);
            Temperature = Math.Round(a.Temperature * 100);
            Blur = Math.Round(a.BlurSigma, 1);
            Vignette = Math.Round(a.Vignette * 100);
            Sharpen = Math.Round(a.Sharpen * 100);
            Exposure = Math.Round(a.Exposure, 2);
            Highlights = Math.Round(a.Highlights * 100);
            Shadows = Math.Round(a.Shadows * 100);
            Tint = Math.Round(a.Tint * 100);
            LevelsBlack = Math.Round(a.LevelsBlack * 100);
            LevelsGamma = Math.Round(a.LevelsGamma, 2);
            LevelsWhite = Math.Round(a.LevelsWhite * 100);
            Straighten = Math.Round(a.StraightenDegrees, 1);
            CurveShadows = Math.Round(a.CurveShadows * 100);
            CurveMidtones = Math.Round(a.CurveMidtones * 100);
            CurveHighlights = Math.Round(a.CurveHighlights * 100);
            Clarity = Math.Round(a.Clarity * 100);
            SplitToneStrength = Math.Round(a.SplitToneStrength * 100);
            Vibrance = Math.Round(a.Vibrance * 100);
            Whites = Math.Round(a.Whites * 100);
            Blacks = Math.Round(a.Blacks * 100);
            NoiseReduction = Math.Round(a.NoiseReduction * 100);
            FilmGrain = Math.Round(a.FilmGrain * 100);
            OnPropertyChanged(nameof(HasNonDestructiveCrop));
            OnPropertyChanged(nameof(ActiveNonDestructiveCrop));
            OnPropertyChanged(nameof(HasSpotHeals));
            OnPropertyChanged(nameof(HasRadialMasks));
            OnPropertyChanged(nameof(LocalRetouchSummary));
            OnPropertyChanged(nameof(HasSavedFile));
            _hslMixer = a.HslMixer ?? PhotoHslMixer.Identity;
            var ch = _hslMixer.GetChannel(SelectedHslChannel);
            HslChannelHue = Math.Round(ch.Hue, 1);
            HslChannelSat = Math.Round(ch.Saturation * 100);
            HslChannelLum = Math.Round(ch.Luminance * 100);
            Grayscale = a.Grayscale;
            Sepia = a.Sepia;
            Invert = a.Invert;
        }
        finally
        {
            _syncingSliders = false;
        }
    }

    public void BeginSliderDrag()
    {
        _sliderStartSnapshot ??= _session.Adjustments;
    }

    public void EndSliderDrag()
    {
        if (_sliderStartSnapshot is not { } start) return;
        _sliderStartSnapshot = null;
        _adjustDebounceTimer.Stop();
        var current = _pendingAsyncAdjustments ?? _session.Adjustments;
        _pendingAsyncAdjustments = null;
        _session.CommitAdjustmentsChange(start, current);
    }

    private bool _disposed;
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private void RefreshMetadataAndSiblings(bool force = false)
    {
        if (_disposed) return;
        var meta = _session.GetMetadata();
        var metaKey = string.Create(CultureInfo.InvariantCulture, $"{_session.FilePath}|{_session.Width}|{_session.Height}|{_session.RotationDegrees}|{meta.FileSizeBytes}");
        if (!force && string.Equals(metaKey, _lastMetaKey, StringComparison.Ordinal))
            return;
        _lastMetaKey = metaKey;

        _syncingResize = true;
        ResizeWidthText = meta.Width.ToString(CultureInfo.InvariantCulture);
        ResizeHeightText = meta.Height.ToString(CultureInfo.InvariantCulture);
        _syncingResize = false;

        InfoRows.Clear();
        InfoRows.Add(new("Dimensions", string.Create(CultureInfo.InvariantCulture, $"{meta.Width} × {meta.Height} px")));
        InfoRows.Add(new("Aspect Ratio", meta.AspectRatioLabel));
        InfoRows.Add(new("Format", meta.Format));
        if (meta.FileSizeBytes > 0)
            InfoRows.Add(new("File Size", FormatBytes(meta.FileSizeBytes)));
        InfoRows.Add(new("Color Space", meta.ColorType));
        InfoRows.Add(new("Transparency", meta.HasAlpha ? "Alpha channel" : "Opaque"));
        if (_session.RotationDegrees != 0)
            InfoRows.Add(new("Rotation", string.Create(CultureInfo.InvariantCulture, $"{_session.RotationDegrees}°")));
        foreach (var kv in meta.Exif)
            InfoRows.Add(new(kv.Key, kv.Value));

        _siblings = _session.GetSiblingImagePaths();
        if (_siblings.Count > 1 && _session.FilePath is not null)
        {
            var full = Path.GetFullPath(_session.FilePath);
            _siblingIndex = -1;
            for (var i = 0; i < _siblings.Count; i++)
            {
                if (string.Equals(Path.GetFullPath(_siblings[i]), full, PathComparison))
                {
                    _siblingIndex = i;
                    break;
                }
            }
            CanNavigateSiblings = _siblingIndex >= 0;
            SiblingCounterText = CanNavigateSiblings
                ? string.Create(CultureInfo.InvariantCulture, $"{_siblingIndex + 1} / {_siblings.Count}")
                : string.Empty;
            var dir = Path.GetDirectoryName(full);
            var ratings = !string.IsNullOrEmpty(dir) ? PhotoDocumentSession.LoadFolderRatings(dir) : [];
            CurrentRating = ratings.TryGetValue(Path.GetFileName(full), out var cr) ? cr : 0;
            RebuildFilmstrip(full, ratings);
        }
        else
        {
            CanNavigateSiblings = false;
            SiblingCounterText = string.Empty;
            FilmstripItems.Clear();
            if (_session.FilePath is not null)
            {
                var dir = Path.GetDirectoryName(_session.FilePath);
                var ratings = !string.IsNullOrEmpty(dir) ? PhotoDocumentSession.LoadFolderRatings(dir) : [];
                CurrentRating = ratings.TryGetValue(Path.GetFileName(_session.FilePath), out var cr) ? cr : 0;
            }
            else CurrentRating = 0;
        }
    }

    private void RebuildFilmstrip(string currentFullPath, Dictionary<string, int> ratings)
    {
        FilmstripItems.Clear();
        var decoded = 0;
        foreach (var sib in _siblings)
        {
            var name = Path.GetFileName(sib);
            var r = ratings.TryGetValue(name, out var rv) ? rv : 0;
            var isCur = string.Equals(Path.GetFullPath(sib), currentFullPath, PathComparison);
            if (MinRatingFilter > 0 && r < MinRatingFilter && !isCur) continue;
            var thumb = decoded < 200 ? GetOrLoadThumbnail(sib) : (_thumbnailCache.TryGetValue(sib, out var cached) ? cached : null);
            if (thumb is not null) decoded++;
            FilmstripItems.Add(new PhotoFilmstripItem(sib, name, isCur, thumb, r));
        }
    }

    private Bitmap? GetOrLoadThumbnail(string filePath)
    {
        if (_thumbnailCache.TryGetValue(filePath, out var existing))
            return existing;
        try
        {
            using var fs = File.OpenRead(filePath);
            var bmp = Bitmap.DecodeToWidth(fs, 72, BitmapInterpolationMode.LowQuality);
            _thumbnailCache[filePath] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void PushAdjustments(bool recordUndo)
    {
        if (_syncingSliders) return;
        ActivePreset = "custom";
        var cur = _session.Adjustments;
        var next = new PhotoAdjustments(
            Brightness: (float)(Brightness / 100.0),
            Contrast: (float)(Contrast / 100.0),
            Saturation: (float)(Saturation / 100.0),
            Temperature: (float)(Temperature / 100.0),
            BlurSigma: (float)Blur,
            Grayscale: Grayscale,
            Sepia: Sepia,
            Invert: Invert,
            Vignette: (float)(Vignette / 100.0),
            Sharpen: (float)(Sharpen / 100.0),
            Exposure: (float)Exposure,
            Highlights: (float)(Highlights / 100.0),
            Shadows: (float)(Shadows / 100.0),
            Tint: (float)(Tint / 100.0),
            LevelsBlack: (float)(LevelsBlack / 100.0),
            LevelsGamma: (float)LevelsGamma,
            LevelsWhite: (float)(LevelsWhite / 100.0),
            StraightenDegrees: (float)Straighten,
            CurveShadows: (float)(CurveShadows / 100.0),
            CurveMidtones: (float)(CurveMidtones / 100.0),
            CurveHighlights: (float)(CurveHighlights / 100.0),
            Clarity: (float)(Clarity / 100.0),
            SplitToneStrength: (float)(SplitToneStrength / 100.0),
            HighlightTintHex: cur.HighlightTintHex,
            ShadowTintHex: cur.ShadowTintHex,
            HslMixer: _hslMixer.IsIdentity ? null : _hslMixer,
            Vibrance: (float)(Vibrance / 100.0),
            Whites: (float)(Whites / 100.0),
            Blacks: (float)(Blacks / 100.0),
            NoiseReduction: (float)(NoiseReduction / 100.0),
            FilmGrain: (float)(FilmGrain / 100.0),
            NonDestructiveCrop: cur.NonDestructiveCrop,
            SpotHeals: cur.SpotHeals,
            RadialMasks: cur.RadialMasks);
        if (recordUndo)
        {
            _adjustDebounceTimer.Stop();
            _pendingAsyncAdjustments = null;
            _session.SetAdjustments(next, recordUndo: true);
        }
        else
        {
            _pendingAsyncAdjustments = next;
            _adjustDebounceTimer.Stop();
            _adjustDebounceTimer.Start();
        }
    }

    partial void OnBrightnessChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnContrastChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnSaturationChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnTemperatureChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnBlurChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnVignetteChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnSharpenChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnExposureChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnHighlightsChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnShadowsChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnTintChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnLevelsBlackChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnLevelsGammaChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnLevelsWhiteChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnStraightenChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnCurveShadowsChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnCurveMidtonesChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnCurveHighlightsChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnClarityChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnSplitToneStrengthChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnVibranceChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnWhitesChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnBlacksChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnNoiseReductionChanged(double value) => PushAdjustments(recordUndo: false);
    partial void OnFilmGrainChanged(double value) => PushAdjustments(recordUndo: false);

    [RelayCommand]
    public void SetRating(string? starsStr)
    {
        if (!int.TryParse(starsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stars)) return;
        var next = CurrentRating == stars ? 0 : Math.Clamp(stars, 0, 5);
        CurrentRating = next;
        if (!string.IsNullOrWhiteSpace(_session.FilePath))
        {
            PhotoDocumentSession.SaveFolderRating(_session.FilePath, next);
            RefreshMetadataAndSiblings(force: true);
        }
    }

    [RelayCommand]
    public void SetMinRatingFilter(string? minStr)
    {
        MinRatingFilter = int.TryParse(minStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 5) : 0;
        RefreshMetadataAndSiblings(force: true);
    }

    [RelayCommand]
    public void ClearNonDestructiveCrop() => _session.ClearNonDestructiveCrop();

    [RelayCommand]
    public void ClearSpotHeals() => _session.ClearSpotHeals();

    [RelayCommand]
    public void ClearRadialMasks() => _session.ClearRadialMasks();

    public void OnSpotHealDrawn(double targetX, double targetY, double sourceX, double sourceY)
    {
        _session.AddSpotHealFromViewport(targetX, targetY, sourceX, sourceY, 0.035);
    }

    public void OnRadialMaskDrawn(double cx, double cy, double rx, double ry)
    {
        _session.AddRadialMaskFromViewport(
            cx, cy, rx, ry,
            exposureDelta: (float)RadialMaskExposure,
            saturationDelta: (float)(RadialMaskSaturation / 100.0),
            warmthDelta: (float)(RadialMaskWarmth / 100.0),
            invert: RadialMaskInvert);
    }

    partial void OnRadialMaskExposureChanged(double value) => UpdateLastRadialMaskLive(recordUndo: false);
    partial void OnRadialMaskSaturationChanged(double value) => UpdateLastRadialMaskLive(recordUndo: false);
    partial void OnRadialMaskWarmthChanged(double value) => UpdateLastRadialMaskLive(recordUndo: false);
    partial void OnRadialMaskInvertChanged(bool value) => UpdateLastRadialMaskLive(recordUndo: true);

    private void UpdateLastRadialMaskLive(bool recordUndo)
    {
        if (_syncingSliders || !HasRadialMasks) return;
        _session.UpdateLastRadialMask(
            (float)RadialMaskExposure,
            (float)(RadialMaskSaturation / 100.0),
            (float)(RadialMaskWarmth / 100.0),
            RadialMaskInvert,
            recordUndo);
    }

    partial void OnSelectedHslChannelChanged(int value)
    {
        _syncingSliders = true;
        try
        {
            var ch = _hslMixer.GetChannel(value);
            HslChannelHue = Math.Round(ch.Hue, 1);
            HslChannelSat = Math.Round(ch.Saturation * 100);
            HslChannelLum = Math.Round(ch.Luminance * 100);
        }
        finally { _syncingSliders = false; }
    }

    partial void OnHslChannelHueChanged(double value)
    {
        if (_syncingSliders) return;
        _hslMixer = _hslMixer.WithChannel(SelectedHslChannel, new PhotoHslChannel((float)(HslChannelSat / 100.0), (float)(HslChannelLum / 100.0), (float)value));
        PushAdjustments(recordUndo: false);
    }

    partial void OnHslChannelSatChanged(double value)
    {
        if (_syncingSliders) return;
        _hslMixer = _hslMixer.WithChannel(SelectedHslChannel, new PhotoHslChannel((float)(value / 100.0), (float)(HslChannelLum / 100.0), (float)HslChannelHue));
        PushAdjustments(recordUndo: false);
    }

    partial void OnHslChannelLumChanged(double value)
    {
        if (_syncingSliders) return;
        _hslMixer = _hslMixer.WithChannel(SelectedHslChannel, new PhotoHslChannel((float)(HslChannelSat / 100.0), (float)(value / 100.0), (float)HslChannelHue));
        PushAdjustments(recordUndo: false);
    }

    partial void OnSelectedMarkupIdChanged(string? value) => OnPropertyChanged(nameof(HasSelectedMarkup));

    [RelayCommand]
    public void CopyRecipe()
    {
        _copiedRecipeJson = PhotoRecipeSerializer.Serialize(_session.Adjustments);
        TelemetryText = "Copied Edit Recipe to memory";
    }

    [RelayCommand]
    public void PasteRecipe()
    {
        if (string.IsNullOrWhiteSpace(_copiedRecipeJson)) return;
        var parsed = PhotoRecipeSerializer.Deserialize(_copiedRecipeJson);
        if (parsed is null) return;
        _session.SetAdjustments(parsed, recordUndo: true);
        TelemetryText = "Pasted Edit Recipe";
    }

    [RelayCommand]
    public async Task SaveRecipePresetAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync("MyLook.fpreset", ".fpreset");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await File.WriteAllTextAsync(dest, PhotoRecipeSerializer.Serialize(_session.Adjustments));
        TelemetryText = $"Saved preset {Path.GetFileName(dest)}";
    }

    [RelayCommand]
    public async Task LoadRecipePresetAsync()
    {
        var path = await _fileDialogService.ShowOpenFileAsync([".fpreset", ".json"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        var json = await File.ReadAllTextAsync(path);
        var parsed = PhotoRecipeSerializer.Deserialize(json);
        if (parsed is null)
        {
            TelemetryText = "Invalid preset file";
            return;
        }
        _session.SetAdjustments(parsed, recordUndo: true);
        TelemetryText = $"Loaded preset {Path.GetFileName(path)}";
    }

    [RelayCommand]
    public void CaptureScreen()
    {
        var bmp = ScreenCaptureService.CapturePrimaryScreen();
        if (bmp is null)
        {
            TelemetryText = "Screen capture unavailable on this display";
            return;
        }
        _session.ReplaceWithBitmap(bmp);
        FitRequested?.Invoke(this, EventArgs.Empty);
        TelemetryText = $"Captured screen ({bmp.Width} × {bmp.Height})";
    }

    [RelayCommand]
    public async Task CaptureScreenDelayedAsync(string? secondsArg)
    {
        var secs = int.TryParse(secondsArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? Math.Clamp(s, 1, 10) : 3;
        for (var rem = secs; rem > 0; rem--)
        {
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Capturing screen in {rem}s...");
            await Task.Delay(1000);
            if (_disposed) return;
        }
        CaptureScreen();
    }

    public byte[] ExportRenderedPngBytes() => _session.ExportRenderedPngBytes();

    public bool LoadImageBytes(byte[] bytes)
    {
        var bmp = Folio.Photos.Core.Processing.PhotoProcessor.LoadBitmapFromBytes(bytes);
        if (bmp is null) return false;
        _session.ReplaceWithBitmap(bmp);
        FitRequested?.Invoke(this, EventArgs.Empty);
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Pasted image ({bmp.Width} × {bmp.Height})");
        return true;
    }
    partial void OnExportQualityChanged(int value) => UpdateEstimatedSize();
    partial void OnActiveMarkupToolChanged(string value)
    {
        OnPropertyChanged(nameof(IsMarkupActive));
        OnPropertyChanged(nameof(IsSpotHealActive));
        OnPropertyChanged(nameof(IsRadialMaskActive));
    }
    partial void OnGrayscaleChanged(bool value) => PushAdjustments(recordUndo: true);
    partial void OnSepiaChanged(bool value) => PushAdjustments(recordUndo: true);
    partial void OnInvertChanged(bool value) => PushAdjustments(recordUndo: true);

    partial void OnResizeWidthTextChanged(string value)
    {
        if (_syncingResize || !LockAspectRatio) return;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) && w > 0 && _session.Width > 0)
        {
            _syncingResize = true;
            var h = Math.Max(1, (int)Math.Round(w * (_session.Height / (double)_session.Width)));
            ResizeHeightText = h.ToString(CultureInfo.InvariantCulture);
            _syncingResize = false;
        }
    }

    partial void OnResizeHeightTextChanged(string value)
    {
        if (_syncingResize || !LockAspectRatio) return;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) && h > 0 && _session.Height > 0)
        {
            _syncingResize = true;
            var w = Math.Max(1, (int)Math.Round(h * (_session.Width / (double)_session.Height)));
            ResizeWidthText = w.ToString(CultureInfo.InvariantCulture);
            _syncingResize = false;
        }
    }

    public void UpdateZoomFromCanvas(double zoom)
    {
        Zoom = zoom;
        ZoomText = string.Create(CultureInfo.InvariantCulture, $"{Math.Round(zoom * 100)}%");
        UpdateTelemetry();
    }

    private void UpdateTelemetry()
    {
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{_session.Width} × {_session.Height} · {ZoomText}");
    }

    [RelayCommand]
    public void ApplyPreset(string name)
    {
        ActivePreset = name.ToLowerInvariant();
        _session.SetAdjustments(PhotoAdjustments.Preset(name).PreservingSpatialFrom(_session.Adjustments), recordUndo: true);
    }

    [RelayCommand]
    public void RotateLeft() => _session.Rotate(-90);

    [RelayCommand]
    public void RotateRight() => _session.Rotate(90);

    [RelayCommand]
    public void FlipHorizontal() => _session.FlipHorizontal();

    [RelayCommand]
    public void FlipVertical() => _session.FlipVertical();

    [RelayCommand]
    public void ToggleCompare()
    {
        IsCompareMode = !IsCompareMode;
        if (IsCompareMode) RefreshOriginalBitmap();
    }

    [RelayCommand]
    public void SetCropRatio(string label)
    {
        ActiveCropRatioLabel = label;
        CropAspectRatio = label switch
        {
            "1:1" => 1.0,
            "4:3" => 4.0 / 3.0,
            "16:9" => 16.0 / 9.0,
            "3:2" => 3.0 / 2.0,
            _ => null
        };
        if (IsCropMode && CropAspectRatio is { } ratio && _session.Width > 0 && _session.Height > 0)
        {
            var imgAspect = _session.Width / (double)_session.Height;
            var nw = 0.8;
            var nh = nw * imgAspect / ratio;
            if (nh > 0.8) { nh = 0.8; nw = nh * ratio / imgAspect; }
            PendingCrop = new PhotoCropRect((1 - nw) / 2, (1 - nh) / 2, nw, nh);
        }
    }

    private void RefreshOriginalBitmap()
    {
        var origFrame = _session.GetOriginalOrientedFrame();
        var nextOrig = new WriteableBitmap(new PixelSize(origFrame.Width, origFrame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = nextOrig.Lock())
        {
            var copyBytes = Math.Min(fb.RowBytes, origFrame.Stride);
            for (var y = 0; y < origFrame.Height; y++)
                Marshal.Copy(origFrame.BgraPixels, y * origFrame.Stride, fb.Address + y * fb.RowBytes, copyBytes);
        }
        var oldOrig = OriginalBitmap;
        OriginalBitmap = nextOrig;
        oldOrig?.Dispose();
    }

    [RelayCommand]
    public void ToggleCrop()
    {
        IsCropMode = !IsCropMode;
        PendingCrop = IsCropMode ? new PhotoCropRect(0.1, 0.1, 0.8, 0.8) : null;
    }

    [RelayCommand]
    public void AutoEnhance()
    {
        ActivePreset = "auto";
        _session.AutoEnhance();
    }

    [RelayCommand]
    public void ApplyCensorBlur()
    {
        if (PendingCrop is { IsValid: true } rect)
            _session.ApplyPrivacyBlur(rect);
        IsCropMode = false;
        PendingCrop = null;
    }

    [RelayCommand]
    public void SetMarkupTool(string tool)
    {
        ActiveMarkupTool = string.Equals(ActiveMarkupTool, tool, StringComparison.OrdinalIgnoreCase) ? "None" : tool;
        if (!string.Equals(ActiveMarkupTool, "None", StringComparison.OrdinalIgnoreCase)) IsCropMode = false;
    }

    [RelayCommand]
    public void SetMarkupColor(string hex) => MarkupColorHex = hex;

    public void OnMarkupDrawn(PhotoMarkupKind kind, double x1, double y1, double x2, double y2)
    {
        var nextStep = _session.Markups.Count(m => m.Kind == PhotoMarkupKind.StepBadge) + 1;
        var text = kind == PhotoMarkupKind.Text
            ? (string.IsNullOrWhiteSpace(MarkupTextInput) ? "Callout" : MarkupTextInput.Trim())
            : string.Empty;
        var item = _session.AddMarkupFromViewport(
            kind, x1, y1, x2, y2, text, MarkupColorHex, (float)Math.Clamp(MarkupStrokeWidth, 1.5, 14.0), nextStep);
        SelectedMarkupId = item.Id;
    }

    [RelayCommand]
    public void DeleteSelectedMarkup()
    {
        if (string.IsNullOrEmpty(SelectedMarkupId)) return;
        var id = SelectedMarkupId;
        SelectedMarkupId = null;
        _session.RemoveMarkupById(id);
    }

    [RelayCommand] public void RemoveLastMarkup() => _session.RemoveLastMarkup();
    [RelayCommand] public void ClearMarkups() => _session.ClearMarkups();
    [RelayCommand] public void ApplyWatermark() => _session.SetWatermark(WatermarkInput);
    [RelayCommand] public void ClearWatermark() { WatermarkInput = string.Empty; _session.SetWatermark(null); }

    public async Task OpenFilmstripItemAsync(PhotoFilmstripItem item)
    {
        if (!File.Exists(item.FilePath)) return;
        await _session.LoadFileAsync(item.FilePath);
        FitRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public async Task ExportContactSheetPdfAsync()
    {
        try
        {
            IReadOnlyList<string> paths = _siblings.Count > 1 ? _siblings : [];
            if (paths.Count == 0)
            {
                var folder = await _fileDialogService.ShowOpenFolderAsync("Select Photo Folder for PDF Contact Sheet");
                if (string.IsNullOrWhiteSpace(folder)) return;
                var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
                paths = Directory.EnumerateFiles(folder).Where(f => supported.Contains(Path.GetExtension(f))).OrderBy(f => f).ToList();
            }
            if (paths.Count == 0) return;
            var dest = await _fileDialogService.ShowSaveFileAsync("ContactSheet.pdf", ".pdf");
            if (string.IsNullOrWhiteSpace(dest)) return;
            await PhotoDocumentSession.ExportContactSheetPdfAsync(paths, "Photo Contact Sheet", dest);
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Exported {paths.Count} photos to contact sheet PDF");
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch { /* ignore */ }
    }

    [RelayCommand]
    public async Task BatchConvertFolderAsync(string format)
    {
        try
        {
            var src = await _fileDialogService.ShowOpenFolderAsync("Select Source Image Folder");
            if (string.IsNullOrWhiteSpace(src)) return;
            var dst = await _fileDialogService.ShowOpenFolderAsync("Select Output Folder");
            if (string.IsNullOrWhiteSpace(dst)) return;
            var opts = new PhotoBatchOptions(
                TargetExt: format,
                Quality: ExportQuality,
                WatermarkText: string.IsNullOrWhiteSpace(WatermarkInput) ? null : WatermarkInput.Trim(),
                Adjustments: _session.Adjustments.IsIdentity ? null : _session.Adjustments);
            var count = await PhotoDocumentSession.BatchProcessFolderAsync(src, dst, opts);
            TelemetryText = string.Create(CultureInfo.InvariantCulture, $"Batch exported {count} image(s) to .{format} (Q{ExportQuality})");
        }
        catch { /* ignored */ }
    }

    [RelayCommand]
    public void ApplyCrop()
    {
        if (PendingCrop is { IsValid: true } rect)
            _session.ApplyCrop(rect);
        IsCropMode = false;
        PendingCrop = null;
    }

    [RelayCommand]
    public void CancelCrop()
    {
        IsCropMode = false;
        PendingCrop = null;
    }

    [RelayCommand]
    public void ApplyResize()
    {
        if (int.TryParse(ResizeWidthText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var w) &&
            int.TryParse(ResizeHeightText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) &&
            w >= 1 && h >= 1)
        {
            _session.ApplyResize(w, h);
        }
    }

    [RelayCommand]
    public void ResetAll()
    {
        ActivePreset = "original";
        _session.ResetAdjustmentsAndTransforms();
    }

    [RelayCommand]
    public void Undo() => _session.Undo();

    [RelayCommand]
    public void Redo() => _session.Redo();

    [RelayCommand]
    public void ZoomIn() => ZoomByRequested?.Invoke(this, 1.25);

    [RelayCommand]
    public void ZoomOut() => ZoomByRequested?.Invoke(this, 0.8);

    [RelayCommand]
    public void FitToWindow() => FitRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    public void ZoomActual() => ActualSizeRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    public void ToggleInspector() => IsInspectorVisible = !IsInspectorVisible;

    [RelayCommand]
    public void SetInspectorTab(string tab) => ShowInfoTab = string.Equals(tab, "Info", StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    public async Task PreviousImageAsync()
    {
        if (!CanNavigateSiblings || _siblings.Count < 2) return;
        var next = (_siblingIndex - 1 + _siblings.Count) % _siblings.Count;
        try
        {
            await _session.LoadFileAsync(_siblings[next]);
            FitRequested?.Invoke(this, EventArgs.Empty);
        }
        catch { /* corrupt or deleted sibling */ }
    }

    [RelayCommand]
    public async Task NextImageAsync()
    {
        if (!CanNavigateSiblings || _siblings.Count < 2) return;
        var next = (_siblingIndex + 1) % _siblings.Count;
        try
        {
            await _session.LoadFileAsync(_siblings[next]);
            FitRequested?.Invoke(this, EventArgs.Empty);
        }
        catch { /* corrupt or deleted sibling */ }
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_session.FilePath) ||
                string.Equals(Path.GetExtension(_session.FilePath), ".gif", StringComparison.OrdinalIgnoreCase))
            {
                var baseName = Path.GetFileNameWithoutExtension(_session.Title);
                var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.png", ".png");
                if (string.IsNullOrWhiteSpace(dest)) return;
                await _session.SaveAsAsync(dest, ExportQuality, StripExifOnExport);
                return;
            }
            await _session.SaveAsAsync(_session.FilePath, ExportQuality, StripExifOnExport);
        }
        catch { /* surfaced via shell or ignored if cancelled */ }
    }

    [RelayCommand]
    public async Task ExportFormatAsync(string format)
    {
        try
        {
            var ext = "." + format.TrimStart('.').ToLowerInvariant();
            if (ext == ".pdf")
            {
                await ExportPdfAsync();
                return;
            }
            var baseName = Path.GetFileNameWithoutExtension(_session.Title);
            var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}{ext}", ext);
            if (string.IsNullOrWhiteSpace(dest)) return;
            await _session.ExportCopyAsync(dest, ExportQuality, StripExifOnExport);
        }
        catch { /* ignore failed export */ }
    }

    [RelayCommand]
    public async Task ExportPdfAsync()
    {
        try
        {
            var baseName = Path.GetFileNameWithoutExtension(_session.Title);
            var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.pdf", ".pdf");
            if (string.IsNullOrWhiteSpace(dest)) return;
            await _session.ExportPdfAsync(dest);
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch { /* ignore failed export */ }
    }

    private void OnSessionImageChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) RefreshAll();
        });
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            RefreshMetadataAndSiblings();
        });
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        if (bytes < 1024 * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.2} MB");
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("photos.fit", "Photos: Fit to Window", "Photos", null, _ => { FitToWindow(); return Task.CompletedTask; }),
        new("photos.actual", "Photos: Actual Size (100%)", "Photos", null, _ => { ZoomActual(); return Task.CompletedTask; }),
        new("photos.rotRight", "Photos: Rotate 90° Clockwise", "Photos", null, _ => { RotateRight(); return Task.CompletedTask; }),
        new("photos.rotLeft", "Photos: Rotate 90° Counter-Clockwise", "Photos", null, _ => { RotateLeft(); return Task.CompletedTask; }),
        new("photos.crop", "Photos: Toggle Crop Mode", "Photos", null, _ => { ToggleCrop(); return Task.CompletedTask; }),
        new("photos.autoEnhance", "Photos: Auto-Enhance Tone & Contrast", "Photos", null, _ => { AutoEnhance(); return Task.CompletedTask; }),
        new("photos.captureScreen", "Photos: 1-Click Capture Screen", "Photos", null, _ => { CaptureScreen(); return Task.CompletedTask; }),
        new("photos.copyRecipe", "Photos: Copy Edit Recipe", "Photos", null, _ => { CopyRecipe(); return Task.CompletedTask; }),
        new("photos.pasteRecipe", "Photos: Paste Edit Recipe", "Photos", null, _ => { PasteRecipe(); return Task.CompletedTask; }),
        new("photos.savePreset", "Photos: Save Custom Preset (.fpreset)...", "Photos", null, _ => SaveRecipePresetAsync()),
        new("photos.batchWebp", "Photos: Batch Convert Folder to WebP...", "Photos", null, _ => BatchConvertFolderAsync("webp")),
        new("photos.contactSheet", "Photos: Export Folder Contact Sheet PDF...", "Photos", null, _ => ExportContactSheetPdfAsync()),
        new("photos.reset", "Photos: Reset Adjustments", "Photos", null, _ => { ResetAll(); return Task.CompletedTask; }),
        new("photos.exportPng", "Export Image as PNG...", "Photos", null, _ => ExportFormatAsync("png")),
        new("photos.exportJpg", "Export Image as JPEG...", "Photos", null, _ => ExportFormatAsync("jpg")),
        new("photos.exportWebp", "Export Image as WebP...", "Photos", null, _ => ExportFormatAsync("webp")),
        new("photos.exportPdf", "Export Image to PDF...", "Photos", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _disposed = true;
        _adjustDebounceTimer.Stop();
        _session.ImageChanged -= OnSessionImageChanged;
        _session.StateChanged -= OnSessionStateChanged;
        var d = DisplayBitmap;
        var o = OriginalBitmap;
        DisplayBitmap = null;
        OriginalBitmap = null;
        d?.Dispose();
        o?.Dispose();
        foreach (var t in _thumbnailCache.Values) t.Dispose();
        _thumbnailCache.Clear();
    }
}
