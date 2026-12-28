using Folio.Pdf.Core.Models;

namespace Folio.Pdf.Core.Rendering;

public sealed record RenderCacheStats(long CurrentBytes, long MaxBytes, int EntryCount, long Hits, long Misses, double HitRate);

public interface IPdfRenderScheduler : IDisposable
{
    Task<RenderedPage> RenderAsync(
        string documentId,
        string filePath,
        int sourcePageIndex,
        int dpi,
        int rotationDegrees,
        RenderPriority priority,
        CancellationToken cancellationToken = default);

    Task<RenderedPage> RenderAsync(
        string documentId,
        string filePath,
        int sourcePageIndex,
        int dpi,
        int rotationDegrees,
        RenderPriority priority,
        string? password,
        CancellationToken cancellationToken = default);

    void EvictDocument(string documentId);
    RenderCacheStats GetCacheStats();
}

/// <summary>
/// Single-consumer, priority-queued PDF render scheduler with byte-bounded LRU caching.
/// Guarantees that non-thread-safe backends (PDFium) are never invoked concurrently while
/// serving visible viewport pages ahead of prefetch and sidebar thumbnails.
/// </summary>
public sealed class PdfRenderScheduler : IPdfRenderScheduler
{
    private sealed class QueuedRequest
    {
        public required RenderKey Key { get; init; }
        public required string FilePath { get; init; }
        public string? Password { get; init; }
        public required CancellationToken CancellationToken { get; init; }
        public required TaskCompletionSource<RenderedPage> Completion { get; init; }
        public CancellationTokenRegistration Registration { get; set; }
    }

    private const long DefaultCacheBudgetBytes = 192L * 1024 * 1024; // 192 MB

    private readonly IPdfPageRenderer _renderer;
    private readonly LruCache<RenderKey, RenderedPage> _cache;
    private readonly object _gate = new();
    private readonly PriorityQueue<QueuedRequest, (int Priority, long Sequence)> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Thread _workerThread;
    private long _sequence;
    private bool _disposed;

    public PdfRenderScheduler(IPdfPageRenderer renderer, long maxCacheBytes = DefaultCacheBudgetBytes)
    {
        _renderer = renderer;
        _cache = new LruCache<RenderKey, RenderedPage>(maxCacheBytes, p => p.ByteSize);

        _workerThread = new Thread(WorkerLoop)
        {
            Name = "Folio.PdfRenderWorker",
            IsBackground = true
        };
        _workerThread.Start();
    }

    public Task<RenderedPage> RenderAsync(
        string documentId,
        string filePath,
        int sourcePageIndex,
        int dpi,
        int rotationDegrees,
        RenderPriority priority,
        CancellationToken cancellationToken = default)
        => RenderAsync(documentId, filePath, sourcePageIndex, dpi, rotationDegrees, priority, null, cancellationToken);

    public Task<RenderedPage> RenderAsync(
        string documentId,
        string filePath,
        int sourcePageIndex,
        int dpi,
        int rotationDegrees,
        RenderPriority priority,
        string? password,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var clampedDpi = Math.Clamp(dpi, 24, 300);
        var normalizedRotation = PdfPageInfo.NormalizeRotation(rotationDegrees);
        var key = new RenderKey(documentId, filePath, sourcePageIndex, clampedDpi, normalizedRotation);

        if (_cache.TryGet(key, out var cached))
        {
            return Task.FromResult(cached);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<RenderedPage>(cancellationToken);
        }

        var tcs = new TaskCompletionSource<RenderedPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new QueuedRequest
        {
            Key = key,
            FilePath = filePath,
            Password = password,
            CancellationToken = cancellationToken,
            Completion = tcs
        };

        if (cancellationToken.CanBeCanceled)
        {
            request.Registration = cancellationToken.Register(static state =>
            {
                var req = (QueuedRequest)state!;
                req.Completion.TrySetCanceled(req.CancellationToken);
            }, request);
        }

        lock (_gate)
        {
            if (_disposed)
            {
                request.Registration.Dispose();
                return Task.FromException<RenderedPage>(new ObjectDisposedException(nameof(PdfRenderScheduler)));
            }

            var seq = Interlocked.Increment(ref _sequence);
            _queue.Enqueue(request, ((int)priority, seq));
        }

        _signal.Release();
        return tcs.Task;
    }

    public void EvictDocument(string documentId)
    {
        _cache.RemoveWhere(k => string.Equals(k.DocumentId, documentId, StringComparison.Ordinal));
    }

    public RenderCacheStats GetCacheStats() => new(
        _cache.CurrentBytes,
        _cache.MaxBytes,
        _cache.Count,
        _cache.Hits,
        _cache.Misses,
        _cache.HitRate);

    private void WorkerLoop()
    {
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                _signal.Wait(_shutdown.Token);

                QueuedRequest? request;
                lock (_gate)
                {
                    if (!_queue.TryDequeue(out request, out _))
                        continue;
                }

                using (request.Registration)
                {
                    if (request.CancellationToken.IsCancellationRequested || request.Completion.Task.IsCompleted)
                        continue;

                    if (_cache.TryGet(request.Key, out var cached))
                    {
                        request.Completion.TrySetResult(cached);
                        continue;
                    }

                    try
                    {
                        var rendered = _renderer.RenderPage(
                            request.FilePath,
                            request.Key.SourcePageIndex,
                            request.Key.Dpi,
                            request.Key.RotationDegrees,
                            request.Password);

                        _cache.Set(request.Key, rendered);
                        request.Completion.TrySetResult(rendered);
                    }
                    catch (Exception ex)
                    {
                        request.Completion.TrySetException(ex);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            DrainPendingOnShutdown();
        }
    }

    private void DrainPendingOnShutdown()
    {
        lock (_gate)
        {
            while (_queue.TryDequeue(out var pending, out _))
            {
                pending.Registration.Dispose();
                pending.Completion.TrySetCanceled();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        _shutdown.Cancel();
        var exited = true;
        if (_workerThread.IsAlive && Thread.CurrentThread != _workerThread)
        {
            exited = _workerThread.Join(TimeSpan.FromSeconds(3));
        }

        _cache.Clear();
        if (exited)
        {
            _shutdown.Dispose();
            _signal.Dispose();
        }
    }
}
