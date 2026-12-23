using System.Text;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Pdf.Core.Commands;
using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using SkiaSharp;
using UglyToad.PdfPig;

namespace Folio.Pdf.Core.Services;

public sealed class PdfDocumentSession : IDocumentSession
{
    private readonly IPdfRenderScheduler _renderScheduler;
    private readonly IPdfDocumentLoader _loader;
    private readonly IPdfDocumentWriter _writer;
    private readonly IPdfSearchService _searchService;
    private bool _disposed;
    private int _cleanMutationVersion;
    private int _mutationVersion;

    public PdfDocumentSession(
        PdfDocumentModel model,
        IPdfRenderScheduler renderScheduler,
        IPdfDocumentLoader loader,
        IPdfDocumentWriter writer,
        IPdfSearchService searchService)
    {
        Model = model;
        _renderScheduler = renderScheduler;
        _loader = loader;
        _writer = writer;
        _searchService = searchService;
        CommandHistory = new CommandHistory();
    }

    public PdfDocumentModel Model { get; }
    public string SessionId => Model.DocumentId;
    public string ModuleId => PdfDocumentModule.Id;
    public string? FilePath => Model.FilePath;
    public string Title => Path.GetFileName(Model.FilePath);
    public bool IsDirty => _mutationVersion != _cleanMutationVersion;
    public bool CanSave => true;
    public bool CanPrint => true;
    public ICommandHistory CommandHistory { get; }
    public int PageCount => Model.Pages.Count;
    public bool HasPendingRedactions => Model.HasPendingRedactions;

    public event EventHandler? StateChanged;
    public event EventHandler? PagesChanged;
    public event EventHandler<string>? AnnotationsChanged;

    public Task<RenderedPage> RenderPageAsync(
        int logicalPageIndex,
        int dpi,
        RenderPriority priority,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var page = Model.Pages[logicalPageIndex];
        if (page.IsBlankPage || page.SourcePageIndex < 0)
        {
            var w = Math.Max(16, (int)Math.Round(page.EffectiveWidthPoints / 72.0 * dpi));
            var h = Math.Max(16, (int)Math.Round(page.EffectiveHeightPoints / 72.0 * dpi));
            var stride = w * 4;
            var pixels = new byte[stride * h];
            Array.Fill(pixels, (byte)255);
            return Task.FromResult(new RenderedPage(w, h, stride, pixels));
        }
        var sourcePath = page.SourceFilePath ?? Model.FilePath;
        return _renderScheduler.RenderAsync(
            Model.DocumentId,
            sourcePath,
            page.SourcePageIndex,
            dpi,
            page.RotationDegrees,
            priority,
            cancellationToken);
    }

    public void RotatePage(int logicalPageIndex, int deltaDegrees)
    {
        if (logicalPageIndex < 0 || logicalPageIndex >= Model.Pages.Count) return;
        ExecuteEdit(new RotatePageCommand(Model, logicalPageIndex, deltaDegrees), notifyPages: true);
    }

    public void SetPageCrop(int logicalPageIndex, NormalizedRect? cropBox)
    {
        if (logicalPageIndex < 0 || logicalPageIndex >= Model.Pages.Count) return;
        ExecuteEdit(new CropPageCommand(Model, logicalPageIndex, cropBox), notifyPages: true);
    }

    public void SetCropAllPages(NormalizedRect? cropBox)
        => ExecuteEdit(new CropAllPagesCommand(Model, cropBox), notifyPages: true);

    public void SetBates(PdfBatesOptions? bates)
        => ExecuteEdit(new SetBatesCommand(Model, bates), notifyPages: true);

    public void SetHeaderFooter(PdfHeaderFooterOptions? options)
        => ExecuteEdit(new SetHeaderFooterCommand(Model, options), notifyPages: true);

    public void InsertBlankPage(int insertIndex)
    {
        var refPage = Model.Pages.Count > 0 ? Model.Pages[Math.Clamp(insertIndex - 1, 0, Model.Pages.Count - 1)] : null;
        var w = refPage?.EffectiveWidthPoints ?? 595.0;
        var h = refPage?.EffectiveHeightPoints ?? 842.0;
        ExecuteEdit(new InsertBlankPageCommand(Model, insertIndex, w, h), notifyPages: true);
    }

    public void DuplicatePage(int logicalPageIndex)
    {
        if (logicalPageIndex < 0 || logicalPageIndex >= Model.Pages.Count) return;
        ExecuteEdit(new DuplicatePageCommand(Model, logicalPageIndex), notifyPages: true);
    }

    public void ReverseAllPages()
    {
        if (Model.Pages.Count <= 1) return;
        ExecuteEdit(new ReversePagesCommand(Model), notifyPages: true);
    }

    public void ResizeAnnotation(string pageId, string annotationId, NormalizedRect nextRect)
    {
        var page = Model.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null) return;
        ExecuteEdit(new ResizeAnnotationCommand(page, annotationId, nextRect), notifyPages: false, annotationPageId: pageId);
    }

    public void UpdateTextAnnotation(string pageId, string annotationId, string text, double fontSize, string colorHex)
    {
        var page = Model.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null) return;
        ExecuteEdit(new UpdateTextAnnotationCommand(page, annotationId, text, fontSize, colorHex), notifyPages: false, annotationPageId: pageId);
    }

    public int MarkMatchesForRedaction(IReadOnlyList<PdfSearchMatch> matches)
    {
        var items = new List<(string PageId, RedactionAnnotation Redaction)>();
        foreach (var m in matches)
        {
            foreach (var r in m.Rects)
            {
                // Pad slightly so characters are completely covered
                var padded = new NormalizedRect(
                    Math.Max(0, r.X - 0.002),
                    Math.Max(0, r.Y - 0.002),
                    Math.Min(1 - Math.Max(0, r.X - 0.002), r.Width + 0.004),
                    Math.Min(1 - Math.Max(0, r.Y - 0.002), r.Height + 0.004));
                items.Add((m.PageId, new RedactionAnnotation(Guid.NewGuid().ToString("N"), padded)));
            }
        }
        if (items.Count == 0) return 0;
        ExecuteEdit(new AddBatchRedactionsCommand(Model, items), notifyPages: true);
        return items.Count;
    }

    public Task<bool> SanitizePrivacyAsync(string destinationPath, int dpi = 200, CancellationToken cancellationToken = default)
        => _writer.SanitizePrivacyAsync(Model, destinationPath, dpi, cancellationToken);

    public Task<int> SplitEveryNPagesAsync(int pagesPerChunk, string outputFolder, CancellationToken cancellationToken = default)
        => _writer.SplitEveryNPagesAsync(Model, pagesPerChunk, outputFolder, cancellationToken);

    public Task ExportToDocxAsync(string destinationPath, CancellationToken cancellationToken = default)
        => Task.Run(() => PdfToDocxConverter.ExportPdfToDocx(Model.FilePath, destinationPath, cancellationToken: cancellationToken), cancellationToken);

    public Task FlattenCopyAsync(string destinationPath, int dpi = 200, CancellationToken cancellationToken = default)
        => _writer.FlattenAsync(Model, destinationPath, dpi, cancellationToken);

    public void UpdateFormField(string name, string value, bool isChecked)
    {
        var field = Model.FormFields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
        if (field is null) return;
        if (field.IsCheckBox && field.IsChecked == isChecked) return;
        if (!field.IsCheckBox && string.Equals(field.Value, value, StringComparison.Ordinal)) return;
        ExecuteEdit(new UpdateFormFieldCommand(field, value, isChecked), notifyPages: false);
    }

    public Task<(long BeforeBytes, long AfterBytes)> OptimizeToAsync(string destinationPath, CancellationToken cancellationToken = default)
        => _writer.OptimizeAsync(Model.FilePath, destinationPath, cancellationToken);

    public bool DeletePage(int logicalPageIndex)
    {
        if (Model.Pages.Count <= 1 || logicalPageIndex < 0 || logicalPageIndex >= Model.Pages.Count)
            return false;

        ExecuteEdit(new DeletePageCommand(Model, logicalPageIndex), notifyPages: true);
        return true;
    }

    public void ReorderPage(int fromIndex, int toIndex)
    {
        if (fromIndex == toIndex || fromIndex < 0 || toIndex < 0 ||
            fromIndex >= Model.Pages.Count || toIndex >= Model.Pages.Count)
            return;

        ExecuteEdit(new ReorderPageCommand(Model, fromIndex, toIndex), notifyPages: true);
    }

    public async Task<int> InsertPdfAsync(string otherFilePath, int insertIndex, CancellationToken cancellationToken = default)
    {
        var loaded = await _loader.LoadAsync(otherFilePath, cancellationToken);
        var stamped = loaded.Pages
            .Select(p => p with { SourceFilePath = loaded.FilePath, PageId = Guid.NewGuid().ToString("N") })
            .ToList();

        var clamped = Math.Clamp(insertIndex, 0, Model.Pages.Count);
        ExecuteEdit(new InsertPagesCommand(Model, clamped, stamped, Path.GetFileName(otherFilePath)), notifyPages: true);
        return stamped.Count;
    }

    public void SetWatermark(PdfWatermarkOptions? watermark)
    {
        ExecuteEdit(new SetWatermarkCommand(Model, watermark), notifyPages: false);
        PagesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddAnnotation(string pageId, PdfAnnotation annotation)
    {
        var page = Model.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null) return;
        ExecuteEdit(new AddAnnotationCommand(page, annotation), notifyPages: false, annotationPageId: pageId);
    }

    public void RemoveAnnotation(string pageId, PdfAnnotation annotation)
    {
        var page = Model.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null) return;
        ExecuteEdit(new RemoveAnnotationCommand(page, annotation), notifyPages: false, annotationPageId: pageId);
    }

    public void MoveAnnotation(string pageId, string annotationId, double deltaX, double deltaY)
    {
        if (Math.Abs(deltaX) < 1e-4 && Math.Abs(deltaY) < 1e-4) return;
        var page = Model.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null) return;
        ExecuteEdit(new MoveAnnotationCommand(page, annotationId, deltaX, deltaY), notifyPages: false, annotationPageId: pageId);
    }

    public void UpdateMetadata(string? title, string? author, string? subject)
    {
        ExecuteEdit(new UpdateMetadataCommand(Model, title, author, subject), notifyPages: false);
    }

    public void SetPassword(string? userPassword, string? ownerPassword = null)
    {
        Model.UserPassword = string.IsNullOrEmpty(userPassword) ? null : userPassword;
        Model.OwnerPassword = string.IsNullOrEmpty(ownerPassword) ? null : ownerPassword;
        _mutationVersion++;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ExportAllPagesAsPngAsync(string outputFolder, int dpi = 150, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(outputFolder);
        var baseName = Path.GetFileNameWithoutExtension(Title);
        for (var i = 0; i < PageCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dest = Path.Combine(outputFolder, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{baseName}_page_{i + 1:000}.png"));
            await ExportPageAsPngAsync(i, dest, dpi, cancellationToken);
        }
    }

    public void SetAddPageNumbers(bool enabled)
    {
        if (Model.AddPageNumbers == enabled) return;
        ExecuteEdit(new SetAddPageNumbersCommand(Model, enabled), notifyPages: true);
    }

    public async Task ExportPageAsPngAsync(int logicalPageIndex, string destinationPath, int dpi = 150, CancellationToken cancellationToken = default)
    {
        var pageInfo = Model.Pages[logicalPageIndex];
        var redactions = pageInfo.Annotations.OfType<RedactionAnnotation>().ToList();
        var rendered = await RenderPageAsync(logicalPageIndex, dpi, RenderPriority.VisibleViewport, cancellationToken);
        await Task.Run(() =>
        {
            var pixels = redactions.Count > 0 ? (byte[])rendered.BgraPixels.Clone() : rendered.BgraPixels;
            foreach (var redaction in redactions)
            {
                var x0 = Math.Clamp((int)Math.Floor(redaction.Rect.X * rendered.Width), 0, rendered.Width);
                var y0 = Math.Clamp((int)Math.Floor(redaction.Rect.Y * rendered.Height), 0, rendered.Height);
                var x1 = Math.Clamp((int)Math.Ceiling(redaction.Rect.Right * rendered.Width), 0, rendered.Width);
                var y1 = Math.Clamp((int)Math.Ceiling(redaction.Rect.Bottom * rendered.Height), 0, rendered.Height);
                for (var y = y0; y < y1; y++)
                {
                    var rowStart = y * rendered.Stride;
                    for (var x = x0; x < x1; x++)
                    {
                        var idx = rowStart + x * 4;
                        pixels[idx] = 0;
                        pixels[idx + 1] = 0;
                        pixels[idx + 2] = 0;
                        pixels[idx + 3] = 255;
                    }
                }
            }

            var info = new SKImageInfo(rendered.Width, rendered.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bmp = new SKBitmap(info);
            var dst = bmp.GetPixelSpan();
            var rowBytes = Math.Min(bmp.RowBytes, rendered.Stride);
            for (var y = 0; y < rendered.Height; y++)
                pixels.AsSpan(y * rendered.Stride, rowBytes).CopyTo(dst.Slice(y * bmp.RowBytes, rowBytes));
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            var fullDest = Path.GetFullPath(destinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
            using var fs = File.Create(fullDest);
            data.SaveTo(fs);
        }, cancellationToken);
    }

    public Task ExtractAllTextAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var sb = new StringBuilder();
            var openDocs = new Dictionary<string, PdfDocument>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (var i = 0; i < Model.Pages.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var p = Model.Pages[i];
                    if (p.IsBlankPage || p.SourcePageIndex < 0)
                    {
                        sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"--- Page {i + 1} ---");
                        sb.AppendLine();
                        continue;
                    }
                    var src = p.SourceFilePath ?? Model.FilePath;
                    if (!openDocs.TryGetValue(src, out var doc))
                    {
                        doc = PdfDocument.Open(src);
                        openDocs[src] = doc;
                    }
                    sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"--- Page {i + 1} ---");
                    sb.AppendLine(doc.GetPage(p.SourcePageIndex + 1).Text);
                    sb.AppendLine();
                }
            }
            finally
            {
                foreach (var d in openDocs.Values) d.Dispose();
            }

            var fullDest = Path.GetFullPath(destinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
            File.WriteAllText(fullDest, sb.ToString(), Encoding.UTF8);
        }, cancellationToken);
    }

    public bool Undo()
    {
        if (!CommandHistory.Undo()) return false;
        _mutationVersion--;
        PagesChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CommandHistory.Redo()) return false;
        _mutationVersion++;
        PagesChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(string query, CancellationToken cancellationToken = default)
        => _searchService.SearchAsync(Model, query, cancellationToken);

    public Task<IReadOnlyList<PdfSearchMatch>> SearchAsync(string query, bool useRegex, CancellationToken cancellationToken = default)
        => _searchService.SearchAsync(Model, query, useRegex, cancellationToken);

    public Task<PdfTextSelectionResult?> ExtractTextInRegionAsync(string pageId, NormalizedRect region, CancellationToken cancellationToken = default)
        => _searchService.ExtractTextInRegionAsync(Model, pageId, region, cancellationToken);

    public Task ExtractPagesAsync(IReadOnlyList<int> logicalIndices, string destinationPath, CancellationToken cancellationToken = default)
        => _writer.ExtractPagesAsync(Model, logicalIndices, destinationPath, cancellationToken);

    public Task SaveAsync(CancellationToken cancellationToken = default)
        => SaveAsAsync(Model.FilePath, cancellationToken);

    public async Task<PrintableDocument?> PrepareForPrintAsync(CancellationToken cancellationToken = default)
    {
        if (!IsDirty && File.Exists(Model.FilePath))
            return new PrintableDocument(Model.FilePath, DeleteAfterPrint: false);

        var tempPdf = Path.Combine(Path.GetTempPath(), $"folio_print_{Guid.NewGuid():N}.pdf");
        await _writer.SaveAsync(Model, tempPdf, cancellationToken: cancellationToken);
        return new PrintableDocument(tempPdf, DeleteAfterPrint: true);
    }

    public async Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var fullDest = Path.GetFullPath(destinationPath);

        await _writer.SaveAsync(Model, fullDest, cancellationToken: cancellationToken);

        // Reload cleanly from the saved file so annotations/redactions/merges are committed
        // and cached renders + search index reflect the exact saved bytes.
        _renderScheduler.EvictDocument(Model.DocumentId);
        if (_searchService is PdfSearchService concreteSearch)
        {
            concreteSearch.InvalidateFile(Model.FilePath);
            concreteSearch.InvalidateFile(fullDest);
        }

        if (!string.IsNullOrEmpty(Model.UserPassword))
        {
            Model.FilePath = fullDest;
            Model.Watermark = null;
            Model.Bates = null;
            Model.HeaderFooter = null;
            Model.AddPageNumbers = false;
            Model.UserPassword = null;
            Model.OwnerPassword = null;
            foreach (var p in Model.Pages)
                p.Annotations.Clear();
            CommandHistory.Clear();
            _mutationVersion = 0;
            _cleanMutationVersion = 0;
            PagesChanged?.Invoke(this, EventArgs.Empty);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var reloaded = await _loader.LoadAsync(fullDest, cancellationToken);
        Model.FilePath = reloaded.FilePath;
        Model.Metadata = reloaded.Metadata;
        Model.Watermark = null;
        Model.Bates = null;
        Model.HeaderFooter = null;
        Model.AddPageNumbers = false;
        Model.UserPassword = null;
        Model.OwnerPassword = null;
        Model.Bookmarks.Clear();
        Model.Bookmarks.AddRange(reloaded.Bookmarks);
        Model.FormFields.Clear();
        Model.FormFields.AddRange(reloaded.FormFields);
        Model.Pages.Clear();
        Model.Pages.AddRange(reloaded.Pages);

        CommandHistory.Clear();
        _mutationVersion = 0;
        _cleanMutationVersion = 0;

        PagesChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public RenderCacheStats GetCacheStats() => _renderScheduler.GetCacheStats();

    private void ExecuteEdit(IUndoableCommand command, bool notifyPages, string? annotationPageId = null)
    {
        // If we had undone past the clean version and branched, clean state is no longer reachable.
        if (_mutationVersion < _cleanMutationVersion)
            _cleanMutationVersion = int.MinValue;

        CommandHistory.Execute(command);
        _mutationVersion++;

        if (notifyPages)
            PagesChanged?.Invoke(this, EventArgs.Empty);
        if (annotationPageId is not null)
            AnnotationsChanged?.Invoke(this, annotationPageId);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
            return ValueTask.CompletedTask;

        _disposed = true;
        _renderScheduler.EvictDocument(Model.DocumentId);
        if (_searchService is PdfSearchService concreteSearch)
            concreteSearch.InvalidateFile(Model.FilePath);
        return ValueTask.CompletedTask;
    }
}

public sealed class PdfDocumentModule : IDocumentModule
{
    public const string Id = "folio.pdf";

    private static readonly string[] Extensions = [".pdf"];
    private readonly IPdfDocumentLoader _loader;
    private readonly IPdfRenderScheduler _renderScheduler;
    private readonly IPdfDocumentWriter _writer;
    private readonly IPdfSearchService _searchService;

    public PdfDocumentModule(
        IPdfDocumentLoader loader,
        IPdfRenderScheduler renderScheduler,
        IPdfDocumentWriter writer,
        IPdfSearchService searchService)
    {
        _loader = loader;
        _renderScheduler = renderScheduler;
        _writer = writer;
        _searchService = searchService;
    }

    public string ModuleId => Id;
    public string DisplayName => "PDF";
    public string Description => "Fast cross-platform PDF viewer, page organizer, annotator, and redactor.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public async Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var model = await _loader.LoadAsync(filePath, cancellationToken);
        return new PdfDocumentSession(model, _renderScheduler, _loader, _writer, _searchService);
    }
}
