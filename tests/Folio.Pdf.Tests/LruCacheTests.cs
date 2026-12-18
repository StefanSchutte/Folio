using Folio.Pdf.Core.Rendering;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class LruCacheTests
{
    [Fact]
    public void Set_EvictsLeastRecentlyUsedWhenBudgetExceeded()
    {
        var evicted = new List<string>();
        var cache = new LruCache<string, byte[]>(
            maxBytes: 100,
            sizeSelector: b => b.Length,
            onEvict: b => evicted.Add($"len:{b.Length}"));

        cache.Set("a", new byte[40]);
        cache.Set("b", new byte[40]);
        Assert.Equal(80, cache.CurrentBytes);

        // Touch "a" so "b" becomes least recently used.
        Assert.True(cache.TryGet("a", out _));

        // Adding 40 bytes pushes total to 120 -> must evict "b".
        cache.Set("c", new byte[40]);

        Assert.Equal(80, cache.CurrentBytes);
        Assert.True(cache.TryGet("a", out _));
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out _));
        Assert.Single(evicted);
    }

    [Fact]
    public void Set_SkipsEntryLargerThanTotalBudget()
    {
        var cache = new LruCache<string, byte[]>(maxBytes: 50, sizeSelector: b => b.Length);
        cache.Set("huge", new byte[120]);

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.CurrentBytes);
        Assert.False(cache.TryGet("huge", out _));
    }

    [Fact]
    public void RemoveWhere_RemovesMatchingEntriesAndFreesBytes()
    {
        var cache = new LruCache<string, byte[]>(maxBytes: 200, sizeSelector: b => b.Length);
        cache.Set("doc1:0", new byte[30]);
        cache.Set("doc1:1", new byte[30]);
        cache.Set("doc2:0", new byte[30]);

        var removed = cache.RemoveWhere(k => k.StartsWith("doc1:", StringComparison.Ordinal));
        Assert.Equal(2, removed);
        Assert.Equal(30, cache.CurrentBytes);
        Assert.True(cache.TryGet("doc2:0", out _));
    }
}
