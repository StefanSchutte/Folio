using System.Collections.Concurrent;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfRenderSchedulerTests
{
    private sealed class ConcurrencyTrackingRenderer : IPdfPageRenderer
    {
        private int _inFlight;
        private int _maxConcurrent;
        private int _callCount;
        public ManualResetEventSlim? Gate { get; init; }
        public ConcurrentQueue<int> ExecutionOrder { get; } = new();
        public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);
        public int CallCount => Volatile.Read(ref _callCount);

        public RenderedPage RenderPage(string filePath, int sourcePageIndex, int dpi, int rotationDegrees, string? password = null)
        {
            var current = Interlocked.Increment(ref _inFlight);
            Interlocked.Increment(ref _callCount);
            UpdateMax(ref _maxConcurrent, current);

            try
            {
                if (sourcePageIndex == 0 && Gate is not null)
                    Gate.Wait(TimeSpan.FromSeconds(5));
                else
                    Thread.Sleep(2);

                ExecutionOrder.Enqueue(sourcePageIndex);
                return new RenderedPage(10, 10, 40, new byte[400]);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private static void UpdateMax(ref int target, int value)
        {
            int initial;
            do
            {
                initial = Volatile.Read(ref target);
                if (value <= initial) return;
            } while (Interlocked.CompareExchange(ref target, value, initial) != initial);
        }
    }

    [Fact]
    public async Task RenderAsync_NeverInvokesRendererConcurrently()
    {
        var renderer = new ConcurrencyTrackingRenderer();
        using var scheduler = new PdfRenderScheduler(renderer);

        var tasks = Enumerable.Range(0, 20)
            .Select(i => scheduler.RenderAsync("doc1", "fake.pdf", i, 96, 0, RenderPriority.VisibleViewport))
            .ToArray();

        await Task.WhenAll(tasks);
        Assert.Equal(1, renderer.MaxConcurrent);
        Assert.Equal(20, renderer.CallCount);
    }

    [Fact]
    public async Task RenderAsync_ServesVisibleViewportBeforeThumbnail()
    {
        using var gate = new ManualResetEventSlim(false);
        var renderer = new ConcurrencyTrackingRenderer { Gate = gate };
        using var scheduler = new PdfRenderScheduler(renderer);

        // Page 0 holds the single worker thread while we enqueue queued items.
        var blocker = scheduler.RenderAsync("doc1", "fake.pdf", 0, 96, 0, RenderPriority.VisibleViewport);
        Thread.Sleep(30);

        var thumb = scheduler.RenderAsync("doc1", "fake.pdf", 1, 36, 0, RenderPriority.Thumbnail);
        var prefetch = scheduler.RenderAsync("doc1", "fake.pdf", 2, 96, 0, RenderPriority.AdjacentPrefetch);
        var visible = scheduler.RenderAsync("doc1", "fake.pdf", 3, 96, 0, RenderPriority.VisibleViewport);

        gate.Set();
        await Task.WhenAll(blocker, thumb, prefetch, visible);

        var order = renderer.ExecutionOrder.ToArray();
        Assert.Equal([0, 3, 2, 1], order);
    }

    [Fact]
    public async Task RenderAsync_CacheHitSkipsRenderer()
    {
        var renderer = new ConcurrencyTrackingRenderer();
        using var scheduler = new PdfRenderScheduler(renderer);

        await scheduler.RenderAsync("doc1", "fake.pdf", 5, 96, 0, RenderPriority.VisibleViewport);
        await scheduler.RenderAsync("doc1", "fake.pdf", 5, 96, 0, RenderPriority.VisibleViewport);

        Assert.Equal(1, renderer.CallCount);
        Assert.Equal(1, scheduler.GetCacheStats().Hits);
    }

    [Fact]
    public async Task RenderAsync_CancelledWhileQueuedDoesNotInvokeRenderer()
    {
        using var gate = new ManualResetEventSlim(false);
        var renderer = new ConcurrencyTrackingRenderer { Gate = gate };
        using var scheduler = new PdfRenderScheduler(renderer);

        var blocker = scheduler.RenderAsync("doc1", "fake.pdf", 0, 96, 0, RenderPriority.VisibleViewport);
        Thread.Sleep(30);

        using var cts = new CancellationTokenSource();
        var cancelledTask = scheduler.RenderAsync("doc1", "fake.pdf", 9, 96, 0, RenderPriority.Thumbnail, cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledTask);
        gate.Set();
        await blocker;

        Assert.DoesNotContain(9, renderer.ExecutionOrder);
    }
}
