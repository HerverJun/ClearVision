using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Memory;

/// <summary>
/// Thread-safe bounded LRU resource cache with per-entry reference-counted leases
/// and lock-free deferred disposal. Evicted or cleared resources with active leases
/// remain valid until their final lease is released, and resource disposal always
/// executes outside the cache lock.
/// </summary>
internal sealed class RefCountedResourceCache<TKey, TResource> : IDisposable
    where TKey : notnull
{
    private readonly int _defaultCapacity;
    private readonly Action<TResource> _disposeResource;
    private readonly Dictionary<TKey, LinkedListNode<CacheEntry>> _entries;
    private readonly LinkedList<CacheEntry> _lru = new();
    private readonly HashSet<CacheEntry> _retired = new();
    private readonly object _lock = new();
    private bool _disposed;

    public RefCountedResourceCache(
        int defaultCapacity,
        Action<TResource> disposeResource,
        IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(defaultCapacity, 1);
        ArgumentNullException.ThrowIfNull(disposeResource);

        _defaultCapacity = defaultCapacity;
        _disposeResource = disposeResource;
        _entries = new Dictionary<TKey, LinkedListNode<CacheEntry>>(comparer);
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public int RetiredCount
    {
        get
        {
            lock (_lock)
            {
                return _retired.Count;
            }
        }
    }

    public IReadOnlyCollection<TKey> Keys
    {
        get
        {
            lock (_lock)
            {
                return _entries.Keys.ToArray();
            }
        }
    }

    public bool TryAcquire(TKey key, [NotNullWhen(true)] out Lease? lease)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(RefCountedResourceCache<TKey, TResource>));
            }

            if (_entries.TryGetValue(key, out var node))
            {
                TouchLocked(node);
                node.Value.ActiveLeases++;
                lease = new Lease(this, node.Value);
                return true;
            }
        }

        lease = null;
        return false;
    }

    public Lease GetOrAdd(TKey key, Func<TKey, TResource> factory, int? capacityOverride = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var effectiveCapacity = Math.Max(1, capacityOverride ?? _defaultCapacity);

        if (TryAcquire(key, out var existingLease))
        {
            return existingLease;
        }

        var createdResource = factory(key);
        var createdEntry = new CacheEntry(key, createdResource);
        List<CacheEntry>? toDispose = null;
        CacheEntry chosen;

        lock (_lock)
        {
            if (_disposed)
            {
                toDispose = new List<CacheEntry> { createdEntry };
                chosen = null!;
            }
            else if (_entries.TryGetValue(key, out var existingNode))
            {
                // Another thread populated the same key concurrently; reuse it and dispose our duplicate outside lock.
                toDispose = new List<CacheEntry> { createdEntry };
                TouchLocked(existingNode);
                existingNode.Value.ActiveLeases++;
                chosen = existingNode.Value;
            }
            else
            {
                createdEntry.ActiveLeases = 1;
                var newNode = new LinkedListNode<CacheEntry>(createdEntry);
                _entries[key] = newNode;
                _lru.AddFirst(newNode);
                toDispose = TrimLocked(effectiveCapacity);
                chosen = createdEntry;
            }
        }

        var resultLease = chosen != null ? new Lease(this, chosen) : null;
        try
        {
            DisposeEntries(toDispose);
        }
        catch
        {
            resultLease?.Dispose();
            throw;
        }

        if (resultLease == null)
        {
            throw new ObjectDisposedException(nameof(RefCountedResourceCache<TKey, TResource>));
        }

        return resultLease;
    }

    public void RetireWhere(Func<TKey, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        List<CacheEntry>? toDispose = null;

        lock (_lock)
        {
            if (_entries.Count == 0)
            {
                return;
            }

            var matchingKeys = new List<TKey>();
            foreach (var key in _entries.Keys)
            {
                if (predicate(key))
                {
                    matchingKeys.Add(key);
                }
            }

            foreach (var key in matchingKeys)
            {
                if (_entries.Remove(key, out var node))
                {
                    _lru.Remove(node);
                    RetireEntryLocked(node.Value, ref toDispose);
                }
            }
        }

        DisposeEntries(toDispose);
    }

    public void Clear()
    {
        List<CacheEntry>? toDispose = null;
        lock (_lock)
        {
            foreach (var node in _entries.Values)
            {
                RetireEntryLocked(node.Value, ref toDispose);
            }

            _entries.Clear();
            _lru.Clear();
        }

        DisposeEntries(toDispose);
    }

    public void Dispose()
    {
        List<CacheEntry>? toDispose = null;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var node in _entries.Values)
            {
                RetireEntryLocked(node.Value, ref toDispose);
            }

            _entries.Clear();
            _lru.Clear();
        }

        DisposeEntries(toDispose);
    }

    private void TouchLocked(LinkedListNode<CacheEntry> node)
    {
        if (node != _lru.First)
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
        }
    }

    private List<CacheEntry>? TrimLocked(int capacity)
    {
        List<CacheEntry>? toDispose = null;
        while (_entries.Count > capacity && _lru.Last != null)
        {
            var oldestNode = _lru.Last;
            _lru.RemoveLast();
            if (!_entries.Remove(oldestNode.Value.Key))
            {
                continue;
            }

            RetireEntryLocked(oldestNode.Value, ref toDispose);
        }

        return toDispose;
    }

    private void RetireEntryLocked(CacheEntry entry, ref List<CacheEntry>? toDispose)
    {
        entry.IsRetired = true;
        if (entry.ActiveLeases > 0)
        {
            _retired.Add(entry);
        }
        else
        {
            toDispose ??= new List<CacheEntry>();
            toDispose.Add(entry);
        }
    }

    private void ReleaseLease(CacheEntry entry)
    {
        CacheEntry? toDispose = null;
        lock (_lock)
        {
            entry.ActiveLeases--;
            if (entry.ActiveLeases == 0 && entry.IsRetired)
            {
                _retired.Remove(entry);
                toDispose = entry;
            }
        }

        if (toDispose != null)
        {
            _disposeResource(toDispose.Resource);
        }
    }

    private void DisposeEntries(List<CacheEntry>? entries)
    {
        if (entries == null)
        {
            return;
        }

        List<Exception>? exceptions = null;
        foreach (var entry in entries)
        {
            try
            {
                _disposeResource(entry.Resource);
            }
            catch (Exception ex)
            {
                exceptions ??= new List<Exception>();
                exceptions.Add(ex);
            }
        }

        if (exceptions is { Count: 1 })
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
        }
        else if (exceptions is { Count: > 1 })
        {
            throw new AggregateException(exceptions);
        }
    }

    internal sealed class CacheEntry
    {
        public CacheEntry(TKey key, TResource resource)
        {
            Key = key;
            Resource = resource;
        }

        public TKey Key { get; }
        public TResource Resource { get; }
        public int ActiveLeases { get; set; }
        public bool IsRetired { get; set; }
    }

    public sealed class Lease : IDisposable
    {
        private readonly RefCountedResourceCache<TKey, TResource> _cache;
        private CacheEntry? _entry;

        internal Lease(RefCountedResourceCache<TKey, TResource> cache, CacheEntry entry)
        {
            _cache = cache;
            _entry = entry;
        }

        public TResource Resource =>
            Volatile.Read(ref _entry) is { } entry
                ? entry.Resource
                : throw new ObjectDisposedException(nameof(Lease));

        public void Dispose()
        {
            var entry = Interlocked.Exchange(ref _entry, null);
            if (entry != null)
            {
                _cache.ReleaseLease(entry);
            }
        }
    }
}

/// <summary>
/// O(1) file metadata and raw-pixel fingerprinting helpers for resource caches.
/// </summary>
internal static class ResourceFingerprint
{
    public static string BuildFileMetadataKey(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var info = new FileInfo(fullPath);
        return info.Exists
            ? $"file:{fullPath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"
            : $"file:{fullPath}|missing";
    }

    public static string ComputeMatPixelHash(Mat mat)
    {
        if (mat == null || mat.Empty())
        {
            return "empty";
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<int> header = stackalloc int[4];
        header[0] = mat.Width;
        header[1] = mat.Height;
        header[2] = mat.Type();
        header[3] = mat.Channels();
        hasher.AppendData(MemoryMarshal.AsBytes(header));

        var rowBytes = mat.Cols * mat.ElemSize();
        if (rowBytes <= 0 || mat.Rows <= 0)
        {
            return Convert.ToHexString(hasher.GetHashAndReset());
        }

        if (mat.IsContinuous())
        {
            var totalBytes = (long)rowBytes * mat.Rows;
            unsafe
            {
                var ptr = (byte*)mat.DataPointer;
                long offset = 0;
                while (offset < totalBytes)
                {
                    var chunk = (int)Math.Min(65536L, totalBytes - offset);
                    hasher.AppendData(new ReadOnlySpan<byte>(ptr + offset, chunk));
                    offset += chunk;
                }
            }
        }
        else
        {
            var stride = (long)mat.Step();
            unsafe
            {
                var basePtr = (byte*)mat.DataPointer;
                for (var y = 0; y < mat.Rows; y++)
                {
                    hasher.AppendData(new ReadOnlySpan<byte>(basePtr + (y * stride), rowBytes));
                }
            }
        }

        return Convert.ToHexString(hasher.GetHashAndReset());
    }
}
