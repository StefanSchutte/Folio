namespace Folio.Pdf.Core.Rendering;

/// <summary>
/// Thread-safe, byte-bounded Least-Recently-Used (LRU) cache.
/// Evicts the oldest entries whenever adding a new entry exceeds <see cref="MaxBytes"/>.
/// </summary>
public sealed class LruCache<TKey, TValue> where TKey : notnull
{
    private sealed record Entry(TKey Key, TValue Value, long Bytes);

    private readonly long _maxBytes;
    private readonly Func<TValue, long> _sizeSelector;
    private readonly Action<TValue>? _onEvict;
    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _map = new();
    private readonly LinkedList<Entry> _lru = new();

    private long _currentBytes;
    private long _hits;
    private long _misses;

    public LruCache(long maxBytes, Func<TValue, long> sizeSelector, Action<TValue>? onEvict = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _maxBytes = maxBytes;
        _sizeSelector = sizeSelector;
        _onEvict = onEvict;
    }

    public long MaxBytes => _maxBytes;

    public long CurrentBytes
    {
        get { lock (_gate) return _currentBytes; }
    }

    public int Count
    {
        get { lock (_gate) return _map.Count; }
    }

    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);

    public double HitRate
    {
        get
        {
            var hits = Hits;
            var total = hits + Misses;
            return total == 0 ? 0.0 : (double)hits / total;
        }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                Interlocked.Increment(ref _hits);
                value = node.Value.Value;
                return true;
            }
        }

        Interlocked.Increment(ref _misses);
        value = default!;
        return false;
    }

    public void Set(TKey key, TValue value)
    {
        var bytes = Math.Max(0, _sizeSelector(value));
        List<TValue>? evicted = null;

        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _map.Remove(key);
                _currentBytes -= existing.Value.Bytes;
                if (!ReferenceEquals(existing.Value.Value, value))
                {
                    evicted ??= [];
                    evicted.Add(existing.Value.Value);
                }
            }

            // Do not cache a single entry larger than the entire cache budget.
            if (bytes > _maxBytes)
            {
                InvokeEvictions(evicted);
                return;
            }

            var node = new LinkedListNode<Entry>(new Entry(key, value, bytes));
            _lru.AddFirst(node);
            _map[key] = node;
            _currentBytes += bytes;

            while (_currentBytes > _maxBytes && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
                _currentBytes -= oldest.Value.Bytes;
                evicted ??= [];
                evicted.Add(oldest.Value.Value);
            }
        }

        InvokeEvictions(evicted);
    }

    public int RemoveWhere(Func<TKey, bool> predicate)
    {
        List<TValue>? evicted = null;
        int removed = 0;

        lock (_gate)
        {
            var current = _lru.First;
            while (current is not null)
            {
                var next = current.Next;
                if (predicate(current.Value.Key))
                {
                    _lru.Remove(current);
                    _map.Remove(current.Value.Key);
                    _currentBytes -= current.Value.Bytes;
                    evicted ??= [];
                    evicted.Add(current.Value.Value);
                    removed++;
                }

                current = next;
            }
        }

        InvokeEvictions(evicted);
        return removed;
    }

    public void Clear()
    {
        List<TValue>? evicted = null;
        lock (_gate)
        {
            if (_map.Count == 0)
                return;

            evicted = _lru.Select(e => e.Value).ToList();
            _lru.Clear();
            _map.Clear();
            _currentBytes = 0;
        }

        InvokeEvictions(evicted);
    }

    private void InvokeEvictions(List<TValue>? evicted)
    {
        if (evicted is null || _onEvict is null)
            return;

        foreach (var item in evicted)
        {
            _onEvict(item);
        }
    }
}
