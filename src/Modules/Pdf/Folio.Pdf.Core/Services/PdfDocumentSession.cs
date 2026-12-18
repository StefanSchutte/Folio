using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.Pdf.Core.Commands;
using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;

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

    public Task ExtractPagesAsync(IReadOnlyList<int> logicalIndices, string destinationPath, CancellationToken cancellationToken = default)
        => _writer.ExtractPagesAsync(Model, logicalIndices, destinationPath, cancellationToken);

    public Task SaveAsync(CancellationToken cancellationToken = default)
        => SaveAsAsync(Model.FilePath, cancellationToken);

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

        var reloaded = await _loader.LoadAsync(fullDest, cancellationToken);
        Model.FilePath = reloaded.FilePath;
        Model.Metadata = reloaded.Metadata;
        Model.Watermark = null;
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
    public string DisplayName => "PDF Studio";
    public string Description => "Fast cross-platform PDF viewer, page organizer, annotator, and redactor.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public async Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var model = await _loader.LoadAsync(filePath, cancellationToken);
        return new PdfDocumentSession(model, _renderScheduler, _loader, _writer, _searchService);
    }
}
