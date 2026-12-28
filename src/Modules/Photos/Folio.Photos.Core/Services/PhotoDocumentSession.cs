using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Photos.Core.IO;
using Folio.Photos.Core.Models;
using Folio.Photos.Core.Processing;
using SkiaSharp;

namespace Folio.Photos.Core.Services;

public sealed class PhotoDocumentSession : IDocumentSession
{
    private readonly object _gate = new();
    private readonly List<SKBitmap> _undoBitmaps = [];
    private SKBitmap _source;
    private SKBitmap _rendered;
    private string? _filePath;
    private long _fileSizeBytes;
    private IReadOnlyDictionary<string, string> _exif;
    private int _rotationDegrees;
    private bool _flipH;
    private bool _flipV;
    private PhotoAdjustments _adjustments = PhotoAdjustments.Identity;
    private List<PhotoMarkupItem> _markups = [];
    private int _mutationVersion;
    private int _cleanMutationVersion;
    private bool _hasUncommittedPreview;
    private bool _disposed;

    public PhotoDocumentSession(
        SKBitmap sourceBitmap,
        string? filePath = null,
        string defaultTitle = "Untitled.png",
        IReadOnlyDictionary<string, string>? exif = null)
    {
        _source = sourceBitmap;
        _rendered = PhotoProcessor.CloneBitmap(sourceBitmap);
        _filePath = filePath;
        _fileSizeBytes = filePath is not null && File.Exists(filePath) ? new FileInfo(filePath).Length : 0;
        _exif = exif ?? new Dictionary<string, string>();
        DefaultTitle = defaultTitle;
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
    }

    public string DefaultTitle { get; }
    public string SessionId { get; }
    public string ModuleId => PhotoDocumentModule.Id;
    public string? FilePath => _filePath;
    public string Title => _filePath is not null ? Path.GetFileName(_filePath) : DefaultTitle;
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }

    public int RotationDegrees => _rotationDegrees;
    public bool FlipHorizontalState => _flipH;
    public bool FlipVerticalState => _flipV;
    public PhotoAdjustments Adjustments => _adjustments;
    public IReadOnlyList<PhotoMarkupItem> Markups => _markups;
    public int Width { get { lock (_gate) return _rendered.Width; } }
    public int Height { get { lock (_gate) return _rendered.Height; } }

    public event EventHandler? StateChanged;
    public event EventHandler? ImageChanged;

    public (PhotoFrame Frame, PhotoHistogram Histogram) GetCurrentPreview()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return (PhotoProcessor.ToFrame(_rendered), PhotoProcessor.ComputeHistogram(_rendered));
        }
    }

    public PhotoFrame GetOriginalOrientedFrame()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var oriented = PhotoProcessor.ApplyPipeline(_source, _rotationDegrees, _flipH, _flipV, PhotoAdjustments.Identity with { NonDestructiveCrop = _adjustments.NonDestructiveCrop });
            return PhotoProcessor.ToFrame(oriented);
        }
    }

    public PhotoMetadata GetMetadata()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var ext = Path.GetExtension(Title).TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrEmpty(ext)) ext = "PNG";
            return new PhotoMetadata(
                _rendered.Width,
                _rendered.Height,
                ext,
                _fileSizeBytes,
                _rendered.ColorType.ToString(),
                _rendered.AlphaType != SKAlphaType.Opaque,
                PhotoProcessor.ComputeAspectRatioLabel(_rendered.Width, _rendered.Height),
                _exif);
        }
    }

    public IReadOnlyList<string> GetSiblingImagePaths()
    {
        if (string.IsNullOrWhiteSpace(_filePath)) return [];
        var dir = Path.GetDirectoryName(_filePath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return [];

        var supported = new HashSet<string>(PhotoDocumentModule.Extensions, StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(dir)
            .Where(f => supported.Contains(Path.GetExtension(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void Rotate(int deltaDegrees)
    {
        var oldRot = _rotationDegrees;
        var newRot = PhotoProcessor.NormalizeRotation(_rotationDegrees + deltaDegrees);
        ExecuteEdit(new DelegatePhotoCommand(
            deltaDegrees > 0 ? "Rotate Right" : "Rotate Left",
            () => { _rotationDegrees = newRot; RebuildRendered(); },
            () => { _rotationDegrees = oldRot; RebuildRendered(); }));
    }

    public void FlipHorizontal()
    {
        ExecuteEdit(new DelegatePhotoCommand(
            "Flip Horizontal",
            () => { _flipH = !_flipH; RebuildRendered(); },
            () => { _flipH = !_flipH; RebuildRendered(); }));
    }

    public void FlipVertical()
    {
        ExecuteEdit(new DelegatePhotoCommand(
            "Flip Vertical",
            () => { _flipV = !_flipV; RebuildRendered(); },
            () => { _flipV = !_flipV; RebuildRendered(); }));
    }

    public void CommitAdjustmentsChange(PhotoAdjustments previous, PhotoAdjustments next)
    {
        lock (_gate)
        {
            if (_hasUncommittedPreview)
            {
                _mutationVersion--;
                _hasUncommittedPreview = false;
            }
        }
        if (previous == next)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        ExecuteEdit(new DelegatePhotoCommand(
            "Adjust Image",
            () => { _adjustments = next; RebuildRendered(); },
            () => { _adjustments = previous; RebuildRendered(); }));
    }

    public void SetAdjustments(PhotoAdjustments next, bool recordUndo = true)
    {
        if (next == _adjustments) return;
        if (!recordUndo)
        {
            lock (_gate)
            {
                _adjustments = next;
                RebuildRendered();
                if (!_hasUncommittedPreview)
                {
                    _hasUncommittedPreview = true;
                    _mutationVersion++;
                }
            }
            ImageChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var prev = _adjustments;
        ExecuteEdit(new DelegatePhotoCommand(
            "Adjust Image",
            () => { _adjustments = next; RebuildRendered(); },
            () => { _adjustments = prev; RebuildRendered(); }));
    }

    public void ApplyCrop(PhotoCropRect normalizedRect)
    {
        if (!normalizedRect.IsValid) return;

        // Non-destructive crop: composes with any existing NonDestructiveCrop in _adjustments
        // so original _source pixels are NEVER discarded and crop can always be reset or undone!
        var cur = _adjustments;
        PhotoCropRect composed;
        if (cur.NonDestructiveCrop is { IsValid: true } existing)
        {
            composed = new PhotoCropRect(
                existing.X + normalizedRect.X * existing.Width,
                existing.Y + normalizedRect.Y * existing.Height,
                normalizedRect.Width * existing.Width,
                normalizedRect.Height * existing.Height);
        }
        else
        {
            composed = normalizedRect;
        }

        SetAdjustments(cur with { NonDestructiveCrop = composed }, recordUndo: true);
    }

    public void ClearNonDestructiveCrop()
    {
        if (_adjustments.NonDestructiveCrop is null) return;
        SetAdjustments(_adjustments with { NonDestructiveCrop = null }, recordUndo: true);
    }

    public void AddSpotHeal(PhotoSpotHeal heal)
    {
        var list = _adjustments.SpotHeals is { Count: > 0 } existing ? existing.Concat([heal]).ToList() : [heal];
        SetAdjustments(_adjustments with { SpotHeals = list }, recordUndo: true);
    }

    public void AddSpotHealFromViewport(double targetU, double targetV, double sourceU, double sourceV, double radiusNormalized = 0.035)
    {
        double tx = targetU, ty = targetV, sx = sourceU, sy = sourceV, rad = radiusNormalized;
        if (_adjustments.NonDestructiveCrop is { IsValid: true } crop)
        {
            (tx, ty) = crop.ToFullSpace(targetU, targetV);
            (sx, sy) = crop.ToFullSpace(sourceU, sourceV);
            rad = Math.Clamp(radiusNormalized * Math.Min(crop.Width, crop.Height), 0.004, 0.25);
        }
        AddSpotHeal(new PhotoSpotHeal(Guid.NewGuid().ToString("N")[..8], tx, ty, sx, sy, rad));
    }

    public void ClearSpotHeals()
    {
        if (_adjustments.SpotHeals is not { Count: > 0 }) return;
        SetAdjustments(_adjustments with { SpotHeals = null }, recordUndo: true);
    }

    public void AddRadialMask(PhotoRadialMask mask)
    {
        var list = _adjustments.RadialMasks is { Count: > 0 } existing ? existing.Concat([mask]).ToList() : [mask];
        SetAdjustments(_adjustments with { RadialMasks = list }, recordUndo: true);
    }

    public void AddRadialMaskFromViewport(
        double centerU,
        double centerV,
        double radiusU,
        double radiusV,
        float exposureDelta,
        float saturationDelta,
        float warmthDelta,
        bool invert)
    {
        double cx = centerU, cy = centerV, rx = radiusU, ry = radiusV;
        if (_adjustments.NonDestructiveCrop is { IsValid: true } crop)
        {
            (cx, cy) = crop.ToFullSpace(centerU, centerV);
            rx = Math.Clamp(radiusU * crop.Width, 0.01, 1.0);
            ry = Math.Clamp(radiusV * crop.Height, 0.01, 1.0);
        }
        AddRadialMask(new PhotoRadialMask(
            Guid.NewGuid().ToString("N")[..8],
            cx, cy, rx, ry,
            exposureDelta,
            saturationDelta,
            warmthDelta,
            invert));
    }

    public void UpdateLastRadialMask(float exposureDelta, float saturationDelta, float warmthDelta, bool invert, bool recordUndo = false)
    {
        if (_adjustments.RadialMasks is not { Count: > 0 } existing) return;
        var updated = existing.ToList();
        var last = updated[^1];
        updated[^1] = last with
        {
            ExposureDelta = exposureDelta,
            SaturationDelta = saturationDelta,
            WarmthDelta = warmthDelta,
            Invert = invert
        };
        SetAdjustments(_adjustments with { RadialMasks = updated }, recordUndo);
    }

    public void ClearRadialMasks()
    {
        if (_adjustments.RadialMasks is not { Count: > 0 }) return;
        SetAdjustments(_adjustments with { RadialMasks = null }, recordUndo: true);
    }

    public static Dictionary<string, int> LoadFolderRatings(string folderPath)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(folderPath, ".folio-ratings.json");
        if (!File.Exists(path)) return map;
        try
        {
            var raw = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path));
            if (raw is not null)
                foreach (var (k, v) in raw) map[k] = Math.Clamp(v, 0, 5);
        }
        catch { /* ignore malformed ratings file */ }
        return map;
    }

    private static readonly System.Text.Json.JsonSerializerOptions RatingsJsonOptions = new() { WriteIndented = true };

    public static void SaveFolderRating(string imageFilePath, int rating)
    {
        var dir = Path.GetDirectoryName(imageFilePath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        var map = LoadFolderRatings(dir);
        var name = Path.GetFileName(imageFilePath);
        var clamped = Math.Clamp(rating, 0, 5);
        if (clamped == 0) map.Remove(name);
        else map[name] = clamped;
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(map, RatingsJsonOptions);
            File.WriteAllText(Path.Combine(dir, ".folio-ratings.json"), json);
        }
        catch { /* best effort */ }
    }

    public void ApplyResize(int targetWidth, int targetHeight)
    {
        if (targetWidth < 1 || targetHeight < 1) return;

        SKBitmap prevSource;
        SKBitmap nextSource;
        int prevRot;
        bool prevFH, prevFV;
        PhotoAdjustments prevAdj;

        lock (_gate)
        {
            prevSource = PhotoProcessor.CloneBitmap(_source);
            prevRot = _rotationDegrees;
            prevFH = _flipH;
            prevFV = _flipV;
            prevAdj = _adjustments;
            using var oriented = PhotoProcessor.ApplyPipeline(_source, _rotationDegrees, _flipH, _flipV, PhotoAdjustments.Identity with { NonDestructiveCrop = _adjustments.NonDestructiveCrop });
            nextSource = PhotoProcessor.Resize(oriented, targetWidth, targetHeight);
            _undoBitmaps.Add(prevSource);
            _undoBitmaps.Add(nextSource);
        }

        ExecuteEdit(new DelegatePhotoCommand(
            "Resize Image",
            () =>
            {
                _source.Dispose();
                _source = PhotoProcessor.CloneBitmap(nextSource);
                _rotationDegrees = 0;
                _flipH = false;
                _flipV = false;
                _adjustments = _adjustments with { NonDestructiveCrop = null };
                RebuildRendered();
            },
            () =>
            {
                _source.Dispose();
                _source = PhotoProcessor.CloneBitmap(prevSource);
                _rotationDegrees = prevRot;
                _flipH = prevFH;
                _flipV = prevFV;
                _adjustments = prevAdj;
                RebuildRendered();
            },
            () => { prevSource.Dispose(); nextSource.Dispose(); }));
    }

    public void AutoEnhance()
    {
        PhotoAdjustments next;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            next = PhotoProcessor.AutoEnhance(_source).PreservingSpatialFrom(_adjustments);
        }
        SetAdjustments(next, recordUndo: true);
    }

    public void ApplyPrivacyBlur(PhotoCropRect normalizedRect)
    {
        if (!normalizedRect.IsValid) return;

        SKBitmap prevSource;
        SKBitmap nextSource;
        int prevRot;
        bool prevFH, prevFV;
        PhotoAdjustments prevAdj;

        lock (_gate)
        {
            prevSource = PhotoProcessor.CloneBitmap(_source);
            prevRot = _rotationDegrees;
            prevFH = _flipH;
            prevFV = _flipV;
            prevAdj = _adjustments;
            using var oriented = PhotoProcessor.ApplyPipeline(_source, _rotationDegrees, _flipH, _flipV, PhotoAdjustments.Identity with { NonDestructiveCrop = _adjustments.NonDestructiveCrop });
            nextSource = PhotoProcessor.ApplyPrivacyBlurRect(oriented, normalizedRect);
            _undoBitmaps.Add(prevSource);
            _undoBitmaps.Add(nextSource);
        }

        ExecuteEdit(new DelegatePhotoCommand(
            "Privacy Censor Region",
            () =>
            {
                _source.Dispose();
                _source = PhotoProcessor.CloneBitmap(nextSource);
                _rotationDegrees = 0;
                _flipH = false;
                _flipV = false;
                _adjustments = _adjustments with { NonDestructiveCrop = null };
                RebuildRendered();
            },
            () =>
            {
                _source.Dispose();
                _source = PhotoProcessor.CloneBitmap(prevSource);
                _rotationDegrees = prevRot;
                _flipH = prevFH;
                _flipV = prevFV;
                _adjustments = prevAdj;
                RebuildRendered();
            },
            () => { prevSource.Dispose(); nextSource.Dispose(); }));
    }

    public void AddMarkup(PhotoMarkupItem item)
    {
        var before = _markups.ToList();
        var after = _markups.Concat([item]).ToList();
        ExecuteEdit(new DelegatePhotoCommand(
            $"Add {item.Kind} Markup",
            () => { _markups = after.ToList(); RebuildRendered(); },
            () => { _markups = before.ToList(); RebuildRendered(); }));
    }

    public PhotoMarkupItem AddMarkupFromViewport(
        PhotoMarkupKind kind,
        double u1,
        double v1,
        double u2,
        double v2,
        string text,
        string colorHex,
        float strokeWidth,
        int stepNumber)
    {
        double x1 = u1, y1 = v1, x2 = u2, y2 = v2;
        if (_adjustments.NonDestructiveCrop is { IsValid: true } crop)
        {
            (x1, y1) = crop.ToFullSpace(u1, v1);
            (x2, y2) = crop.ToFullSpace(u2, v2);
        }
        var item = new PhotoMarkupItem(
            Guid.NewGuid().ToString("N"), kind, x1, y1, x2, y2, text, colorHex, strokeWidth, stepNumber);
        AddMarkup(item);
        return item;
    }

    public void RemoveLastMarkup()
    {
        if (_markups.Count == 0) return;
        var before = _markups.ToList();
        var after = _markups.Take(_markups.Count - 1).ToList();
        ExecuteEdit(new DelegatePhotoCommand(
            "Remove Last Markup",
            () => { _markups = after.ToList(); RebuildRendered(); },
            () => { _markups = before.ToList(); RebuildRendered(); }));
    }

    public void RemoveMarkupById(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_markups.Any(m => string.Equals(m.Id, id, StringComparison.Ordinal))) return;
        var before = _markups.ToList();
        var after = _markups.Where(m => !string.Equals(m.Id, id, StringComparison.Ordinal)).ToList();
        ExecuteEdit(new DelegatePhotoCommand(
            "Delete Markup",
            () => { _markups = after.ToList(); RebuildRendered(); },
            () => { _markups = before.ToList(); RebuildRendered(); }));
    }

    public byte[] ExportRenderedPngBytes()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return PhotoProcessor.EncodeToPngBytes(_rendered);
        }
    }

    public void ClearMarkups()
    {
        if (_markups.Count == 0) return;
        var before = _markups.ToList();
        ExecuteEdit(new DelegatePhotoCommand(
            "Clear Markups",
            () => { _markups = []; RebuildRendered(); },
            () => { _markups = before.ToList(); RebuildRendered(); }));
    }

    public void SetWatermark(string? text)
    {
        var before = _markups.ToList();
        var after = _markups.Where(m => m.Kind != PhotoMarkupKind.Watermark).ToList();
        if (!string.IsNullOrWhiteSpace(text))
            after.Add(new PhotoMarkupItem(Guid.NewGuid().ToString("N"), PhotoMarkupKind.Watermark, 0.5, 0.5, 0.5, 0.5, text.Trim()));
        ExecuteEdit(new DelegatePhotoCommand(
            "Set Watermark",
            () => { _markups = after.ToList(); RebuildRendered(); },
            () => { _markups = before.ToList(); RebuildRendered(); }));
    }

    public long EstimateExportBytes(string ext, int quality = 90)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return PhotoProcessor.EstimateEncodedByteSize(_rendered, ext, quality);
        }
    }

    public static Task<int> BatchConvertFolderAsync(string sourceFolder, string destFolder, string targetExt, int? maxWidth = null, CancellationToken cancellationToken = default)
        => Task.Run(() => PhotoProcessor.BatchConvertFolder(sourceFolder, destFolder, targetExt, maxWidth, cancellationToken), cancellationToken);

    public static Task<int> BatchProcessFolderAsync(string sourceFolder, string destFolder, PhotoBatchOptions options, CancellationToken cancellationToken = default)
        => Task.Run(() => PhotoProcessor.BatchProcessFolder(sourceFolder, destFolder, options, cancellationToken), cancellationToken);

    public static Task ExportContactSheetPdfAsync(IReadOnlyList<string> imagePaths, string title, string destinationPath, int columns = 3, CancellationToken cancellationToken = default)
        => Task.Run(() => PhotoToPdfConverter.ExportContactSheetToPdf(imagePaths, title, destinationPath, columns, cancellationToken), cancellationToken);

    public void ResetAdjustmentsAndTransforms()
    {
        var prevRot = _rotationDegrees;
        var prevFH = _flipH;
        var prevFV = _flipV;
        var prevAdj = _adjustments;
        var prevMarkups = _markups.ToList();
        if (prevRot == 0 && !prevFH && !prevFV && prevAdj.IsIdentity && prevMarkups.Count == 0) return;

        ExecuteEdit(new DelegatePhotoCommand(
            "Reset Edits",
            () =>
            {
                _rotationDegrees = 0;
                _flipH = false;
                _flipV = false;
                _adjustments = PhotoAdjustments.Identity;
                _markups = [];
                RebuildRendered();
            },
            () =>
            {
                _rotationDegrees = prevRot;
                _flipH = prevFH;
                _flipV = prevFV;
                _adjustments = prevAdj;
                _markups = prevMarkups.ToList();
                RebuildRendered();
            }));
    }

    public bool Undo()
    {
        lock (_gate)
        {
            if (!CommandHistory.Undo()) return false;
            _mutationVersion--;
        }
        ImageChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        lock (_gate)
        {
            if (!CommandHistory.Redo()) return false;
            _mutationVersion++;
        }
        ImageChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_filePath))
            throw new InvalidOperationException("No file path set. Use Save As first.");
        return SaveAsAsync(_filePath, cancellationToken);
    }

    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
        => SaveAsAsync(destinationPath, quality: 92, stripExif: true, cancellationToken);

    public Task SaveAsAsync(string destinationPath, int quality, CancellationToken cancellationToken = default)
        => SaveAsAsync(destinationPath, quality, stripExif: true, cancellationToken);

    public Task SaveAsAsync(string destinationPath, int quality, bool stripExif, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            SKBitmap snapshot;
            int savedVersion;
            string? srcPath;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                snapshot = PhotoProcessor.CloneBitmap(_rendered);
                savedVersion = _mutationVersion;
                srcPath = _filePath;
            }

            try
            {
                PhotoProcessor.EncodeToFile(snapshot, fullDest, quality, stripExif, srcPath);
                var len = new FileInfo(fullDest).Length;
                lock (_gate)
                {
                    _filePath = fullDest;
                    _fileSizeBytes = len;
                    _cleanMutationVersion = savedVersion;
                    _hasUncommittedPreview = false;
                }
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                snapshot.Dispose();
            }
        }, cancellationToken);
    }

    public Task ExportCopyAsync(string destinationPath, CancellationToken cancellationToken = default)
        => ExportCopyAsync(destinationPath, quality: 92, stripExif: true, cancellationToken);

    public Task ExportCopyAsync(string destinationPath, int quality, CancellationToken cancellationToken = default)
        => ExportCopyAsync(destinationPath, quality, stripExif: true, cancellationToken);

    public Task ExportCopyAsync(string destinationPath, int quality, bool stripExif, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            SKBitmap snapshot;
            string? srcPath;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                snapshot = PhotoProcessor.CloneBitmap(_rendered);
                srcPath = _filePath;
            }

            try
            {
                PhotoProcessor.EncodeToFile(snapshot, fullDest, quality, stripExif, srcPath);
            }
            finally
            {
                snapshot.Dispose();
            }
        }, cancellationToken);
    }

    public async Task<bool> TryWriteRecoverySnapshotAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        await ExportCopyAsync(snapshotPath, quality: 95, stripExif: false, cancellationToken);
        return true;
    }

    public Task ExportPdfAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            SKBitmap snapshot;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                snapshot = PhotoProcessor.CloneBitmap(_rendered);
            }
            try
            {
                PhotoToPdfConverter.ExportBitmapToPdf(snapshot, Path.GetFileNameWithoutExtension(Title), destinationPath);
            }
            finally
            {
                snapshot.Dispose();
            }
        }, cancellationToken);
    }

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_print_{Guid.NewGuid():N}.pdf");
        await ExportPdfAsync(tempPdf, cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    private void RebuildRendered()
    {
        var next = PhotoProcessor.ApplyPipeline(_source, _rotationDegrees, _flipH, _flipV, _adjustments, _markups);
        _rendered.Dispose();
        _rendered = next;
    }

    private void ExecuteEdit(IUndoableCommand command)
    {
        lock (_gate)
        {
            if (_mutationVersion < _cleanMutationVersion)
                _cleanMutationVersion = int.MinValue;
            CommandHistory.Execute(command);
            _mutationVersion++;
        }
        ImageChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ReplaceWithBitmap(SKBitmap newBitmap)
    {
        lock (_gate)
        {
            if (_disposed) { newBitmap.Dispose(); return; }
            _source.Dispose();
            _rendered.Dispose();
            foreach (var b in _undoBitmaps) b.Dispose();
            _undoBitmaps.Clear();
            CommandHistory.Clear();
            _source = newBitmap;
            _rendered = PhotoProcessor.CloneBitmap(newBitmap);
            _filePath = null;
            _fileSizeBytes = 0;
            _exif = new Dictionary<string, string>();
            _rotationDegrees = 0;
            _flipH = false;
            _flipV = false;
            _adjustments = PhotoAdjustments.Identity;
            _markups = [];
            _mutationVersion = 1;
            _cleanMutationVersion = 0;
            _hasUncommittedPreview = false;
        }
        ImageChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task LoadFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullPath = Path.GetFullPath(filePath);
            var exif = ExifReader.ReadFromFile(fullPath);
            var bmp = ApplyExifOrientation(PhotoProcessor.LoadBitmap(fullPath), exif);
            lock (_gate)
            {
                if (_disposed) { bmp.Dispose(); return; }
                _source.Dispose();
                _rendered.Dispose();
                foreach (var b in _undoBitmaps) b.Dispose();
                _undoBitmaps.Clear();
                CommandHistory.Clear();
                _source = bmp;
                _rendered = PhotoProcessor.CloneBitmap(bmp);
                _filePath = fullPath;
                _fileSizeBytes = new FileInfo(fullPath).Length;
                _exif = exif;
                _rotationDegrees = 0;
                _flipH = false;
                _flipV = false;
                _adjustments = PhotoAdjustments.Identity;
                _markups = [];
                _mutationVersion = 0;
                _cleanMutationVersion = 0;
                _hasUncommittedPreview = false;
            }
            ImageChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    internal static SKBitmap ApplyExifOrientation(SKBitmap bmp, IReadOnlyDictionary<string, string> exif)
    {
        if (!exif.TryGetValue("Orientation", out var raw) || !int.TryParse(raw, out var orient))
            return bmp;
        var (rot, flipH) = orient switch
        {
            2 => (0, true),
            3 => (180, false),
            4 => (180, true),
            5 => (90, true),
            6 => (90, false),
            7 => (270, true),
            8 => (270, false),
            _ => (0, false)
        };
        if (rot == 0 && !flipH) return bmp;
        var fixedBmp = PhotoProcessor.ApplyPipeline(bmp, rot, flipH, false, PhotoAdjustments.Identity);
        bmp.Dispose();
        return fixedBmp;
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            _source.Dispose();
            _rendered.Dispose();
            foreach (var b in _undoBitmaps) b.Dispose();
            _undoBitmaps.Clear();
        }
        return ValueTask.CompletedTask;
    }

    private sealed class DelegatePhotoCommand(string description, Action execute, Action undo, Action? onDispose = null) : IUndoableCommand, IDisposable
    {
        public string Description { get; } = description;
        public void Execute() => execute();
        public void Undo() => undo();
        public void Dispose() => onDispose?.Invoke();
    }
}

public sealed class PhotoDocumentModule : IDocumentModule
{
    public const string Id = "folio.photos";
    internal static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"];

    public string ModuleId => Id;
    public string DisplayName => "Photos";
    public string Description => "Image viewer & non-destructive editor with SkiaSharp adjustments, presets, crop, resize, EXIF, and PDF export.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run<IDocumentSession>(() =>
        {
            var fullPath = Path.GetFullPath(filePath);
            var exif = ExifReader.ReadFromFile(fullPath);
            var bmp = PhotoDocumentSession.ApplyExifOrientation(PhotoProcessor.LoadBitmap(fullPath), exif);
            return new PhotoDocumentSession(bmp, fullPath, exif: exif);
        }, cancellationToken);
    }

    public static PhotoDocumentSession CreateNew(bool withSample = true)
    {
        var bmp = withSample
            ? PhotoProcessor.GenerateSampleLandscape()
            : PhotoProcessor.GenerateSampleLandscape(800, 600);
        return new PhotoDocumentSession(bmp, defaultTitle: "Sample Landscape.png");
    }
}
