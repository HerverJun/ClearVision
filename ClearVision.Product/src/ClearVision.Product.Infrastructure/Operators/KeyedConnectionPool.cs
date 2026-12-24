using System.Collections.Concurrent;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Lightweight keyed connection pool shared by PLC (S7/MC/FINS), Modbus TCP, and Serial transports.
/// Guarantees case-insensitive key consistency across pool and locks, serialized per-key I/O,
/// safe reference-counted retirement (no SemaphoreSlim leak, no TOCTOU duplicate creation),
/// bounded pool size, idle eviction, and non-blocking invalidation on config reload.
/// </summary>
public sealed class KeyedConnectionPool<TConnection> : IAsyncDisposable
    where TConnection : class
{
    private readonly Func<TConnection, bool> _isAlive;
    private readonly Func<TConnection, ValueTask> _disposeConnection;
    private readonly int _maxConnections;
    private readonly TimeSpan _maxIdleAge;
    private readonly TimeProvider _timeProvider;

    private readonly object _sync = new();
    private readonly Dictionary<string, PoolEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, GateBox> _operationGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, GateBox> _connectGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<PoolEntry> _retiring = new();
    private int _pendingCreations;
    private TaskCompletionSource<bool> _capacitySignal = CreateCapacitySignal();
    private long _generation;
    private bool _disposed;

    public KeyedConnectionPool(
        Func<TConnection, bool> isAlive,
        Func<TConnection, ValueTask> disposeConnection,
        int maxConnections = 32,
        TimeSpan? maxIdleAge = null,
        TimeProvider? timeProvider = null)
    {
        _isAlive = isAlive ?? throw new ArgumentNullException(nameof(isAlive));
        _disposeConnection = disposeConnection ?? throw new ArgumentNullException(nameof(disposeConnection));
        _maxConnections = Math.Max(1, maxConnections);
        _maxIdleAge = maxIdleAge ?? TimeSpan.FromMinutes(10);
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int ActiveCount
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Acquires a per-key exclusive operation lock, obtains (or creates) a healthy pooled connection,
    /// executes the operation, and optionally retires the connection on transport fault.
    /// </summary>
    public async Task<TResult> ExecuteExclusiveAsync<TResult>(
        string key,
        Func<CancellationToken, Task<TConnection>> factory,
        Func<TConnection, CancellationToken, Task<TResult>> operation,
        Func<Exception, bool>? shouldRetireOnException = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var normalizedKey = NormalizeKey(key);
        using var opGate = AcquireGate(_operationGates, normalizedKey);
        await opGate.Semaphore.WaitAsync(cancellationToken);
        try
        {
            await using var lease = await AcquireLeaseAsync(normalizedKey, factory, cancellationToken);
            try
            {
                var result = await operation(lease.Connection, cancellationToken);
                lease.Touch(_timeProvider.GetUtcNow());
                return result;
            }
            catch (Exception ex) when (shouldRetireOnException?.Invoke(ex) ?? true)
            {
                RetireEntry(normalizedKey, lease.Entry);
                throw;
            }
        }
        finally
        {
            opGate.Semaphore.Release();
        }
    }

    /// <summary>
    /// Acquires a reference-counted lease for a pooled connection without holding the per-key operation lock.
    /// Useful for callers that manage their own serialization or want to release locks during polling delays.
    /// </summary>
    public async Task<ConnectionLease> AcquireLeaseAsync(
        string key,
        Func<CancellationToken, Task<TConnection>> factory,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(factory);
        var normalizedKey = NormalizeKey(key);

        if (TryRentExisting(normalizedKey, out var existingLease))
        {
            return existingLease!;
        }

        using var connectGate = AcquireGate(_connectGates, normalizedKey);
        await connectGate.Semaphore.WaitAsync(cancellationToken);
        var slotReserved = false;
        try
        {
            long observedGeneration = 0;
            while (!slotReserved)
            {
                if (TryRentExisting(normalizedKey, out existingLease))
                {
                    return existingLease!;
                }

                Task<bool>? waitTask = null;
                List<PoolEntry> toDisposeAfterLock;
                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    toDisposeAfterLock = EvictExpiredAndStaleLocked();
                    observedGeneration = _generation;

                    // Remove any dead entry for the same key before creating a replacement (prevents TOCTOU collision).
                    if (_entries.TryGetValue(normalizedKey, out var deadEntry))
                    {
                        _entries.Remove(normalizedKey);
                        ScheduleRetireLocked(deadEntry);
                        toDisposeAfterLock.Add(deadEntry);
                    }

                    EvictForCapacityLocked(toDisposeAfterLock);

                    if (_entries.Count + _pendingCreations < _maxConnections)
                    {
                        _pendingCreations++;
                        slotReserved = true;
                    }
                    else
                    {
                        waitTask = _capacitySignal.Task;
                    }
                }

                foreach (var evictedEntry in toDisposeAfterLock)
                {
                    TryStartDisposeIfIdle(evictedEntry);
                }

                if (!slotReserved)
                {
                    await waitTask!.WaitAsync(cancellationToken);
                }
            }

            var created = await factory(cancellationToken);
            var now = _timeProvider.GetUtcNow();
            var newEntry = new PoolEntry(normalizedKey, created, now, _disposeConnection);

            bool shouldRetireImmediately = false;
            lock (_sync)
            {
                _pendingCreations = Math.Max(0, _pendingCreations - 1);
                slotReserved = false;

                if (_disposed || _generation != observedGeneration)
                {
                    // Pool was invalidated or disposed while connecting; still honor this single call,
                    // then dispose the connection when the lease finishes.
                    shouldRetireImmediately = true;
                    SignalCapacityChangedLocked();
                }
                else
                {
                    if (_entries.TryGetValue(normalizedKey, out var displaced))
                    {
                        _entries.Remove(normalizedKey);
                        ScheduleRetireLocked(displaced);
                    }

                    _entries[normalizedKey] = newEntry;
                }

                newEntry.AddRef();
            }

            if (shouldRetireImmediately)
            {
                ScheduleRetire(newEntry);
            }

            return new ConnectionLease(this, newEntry);
        }
        finally
        {
            if (slotReserved)
            {
                lock (_sync)
                {
                    _pendingCreations = Math.Max(0, _pendingCreations - 1);
                    SignalCapacityChangedLocked();
                }
            }

            connectGate.Semaphore.Release();
        }
    }

    /// <summary>
    /// Runs an action holding the per-key exclusive operation lock, without forcing a connection creation.
    /// </summary>
    public async Task<bool> TryExecuteExclusiveIfPresentAsync(
        string key,
        Func<TConnection, CancellationToken, Task> action,
        TimeSpan waitTimeout,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return false;
        }

        var normalizedKey = NormalizeKey(key);
        using var opGate = AcquireGate(_operationGates, normalizedKey);
        if (!await opGate.Semaphore.WaitAsync(waitTimeout, cancellationToken))
        {
            return false;
        }

        try
        {
            if (!TryRentExisting(normalizedKey, out var lease) || lease == null)
            {
                return false;
            }

            await using (lease)
            {
                await action(lease.Connection, cancellationToken);
                lease.Touch(_timeProvider.GetUtcNow());
                return true;
            }
        }
        finally
        {
            opGate.Semaphore.Release();
        }
    }

    public void Retire(string key)
    {
        var normalizedKey = NormalizeKey(key);
        PoolEntry? removed = null;
        lock (_sync)
        {
            if (_entries.Remove(normalizedKey, out removed))
            {
                ScheduleRetireLocked(removed);
                SignalCapacityChangedLocked();
            }
        }

        if (removed != null)
        {
            TryStartDisposeIfIdle(removed);
        }
    }

    private void RetireEntry(string normalizedKey, PoolEntry target)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(normalizedKey, out var current) && ReferenceEquals(current, target))
            {
                _entries.Remove(normalizedKey);
                SignalCapacityChangedLocked();
            }

            ScheduleRetireLocked(target);
        }

        TryStartDisposeIfIdle(target);
    }

    /// <summary>
    /// Non-blocking invalidation of all active entries (used on configuration reload).
    /// Active in-flight leases complete safely and dispose their connection upon release.
    /// </summary>
    public void InvalidateAll()
    {
        List<PoolEntry> toRetire;
        lock (_sync)
        {
            _generation++;
            toRetire = _entries.Values.ToList();
            _entries.Clear();
            foreach (var entry in toRetire)
            {
                ScheduleRetireLocked(entry);
            }

            if (toRetire.Count > 0)
            {
                SignalCapacityChangedLocked();
            }
        }

        foreach (var entry in toRetire)
        {
            TryStartDisposeIfIdle(entry);
        }
    }

    /// <summary>
    /// Removes idle/dead connections and returns a point-in-time snapshot of remaining entries.
    /// </summary>
    public IReadOnlyDictionary<string, bool> GetConnectionStateSnapshot()
    {
        List<PoolEntry> evicted;
        Dictionary<string, bool> snapshot;
        lock (_sync)
        {
            evicted = EvictExpiredAndStaleLocked();
            snapshot = new Dictionary<string, bool>(_entries.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _entries)
            {
                bool alive;
                try
                {
                    alive = _isAlive(pair.Value.Connection);
                }
                catch
                {
                    alive = false;
                }

                snapshot[pair.Key] = alive;
            }
        }

        foreach (var entry in evicted)
        {
            TryStartDisposeIfIdle(entry);
        }

        return snapshot;
    }

    public IReadOnlyList<string> GetActiveKeys()
    {
        lock (_sync)
        {
            return _entries.Keys.ToArray();
        }
    }

    public void SweepIdle()
    {
        List<PoolEntry> evicted;
        lock (_sync)
        {
            evicted = EvictExpiredAndStaleLocked();
            if (evicted.Count > 0)
            {
                SignalCapacityChangedLocked();
            }
        }

        foreach (var entry in evicted)
        {
            TryStartDisposeIfIdle(entry);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<PoolEntry> all;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            all = _entries.Values.Concat(_retiring).Distinct().ToList();
            _entries.Clear();
            foreach (var entry in all)
            {
                entry.MarkRetired();
                _retiring.Add(entry);
            }

            SignalCapacityChangedLocked();
        }

        foreach (var entry in all)
        {
            TryStartDisposeIfIdle(entry);
        }

        // Wait briefly for retiring disposals without hanging shutdown forever.
        var disposeTasks = all.Select(e => e.DisposalTask).ToArray();
        if (disposeTasks.Length > 0)
        {
            var allDone = Task.WhenAll(disposeTasks);
            await Task.WhenAny(allDone, Task.Delay(TimeSpan.FromSeconds(5)));
        }
    }

    private bool TryRentExisting(string normalizedKey, out ConnectionLease? lease)
    {
        PoolEntry? deadToDispose = null;
        lock (_sync)
        {
            if (_disposed)
            {
                lease = null;
                return false;
            }

            if (_entries.TryGetValue(normalizedKey, out var entry))
            {
                var now = _timeProvider.GetUtcNow();
                var expired = entry.ActiveLeases == 0 && (now - entry.LastUsedAtUtc) >= _maxIdleAge;
                bool alive = false;
                if (!expired)
                {
                    try
                    {
                        alive = _isAlive(entry.Connection);
                    }
                    catch
                    {
                        alive = false;
                    }
                }

                if (alive)
                {
                    entry.AddRef();
                    entry.LastUsedAtUtc = now;
                    lease = new ConnectionLease(this, entry);
                    return true;
                }

                _entries.Remove(normalizedKey);
                ScheduleRetireLocked(entry);
                SignalCapacityChangedLocked();
                deadToDispose = entry;
            }
        }

        if (deadToDispose != null)
        {
            TryStartDisposeIfIdle(deadToDispose);
        }

        lease = null;
        return false;
    }

    private List<PoolEntry> EvictExpiredAndStaleLocked()
    {
        var evicted = new List<PoolEntry>();
        var now = _timeProvider.GetUtcNow();
        foreach (var pair in _entries.ToArray())
        {
            var entry = pair.Value;
            if (entry.ActiveLeases > 0)
            {
                continue;
            }

            if ((now - entry.LastUsedAtUtc) >= _maxIdleAge)
            {
                _entries.Remove(pair.Key);
                ScheduleRetireLocked(entry);
                evicted.Add(entry);
            }
        }

        return evicted;
    }

    private void EvictForCapacityLocked(List<PoolEntry> toDispose)
    {
        while (_entries.Count + _pendingCreations >= _maxConnections)
        {
            var candidate = _entries.Values
                .Where(e => e.ActiveLeases == 0)
                .OrderBy(e => e.LastUsedAtUtc)
                .FirstOrDefault();
            if (candidate == null)
            {
                break;
            }

            _entries.Remove(candidate.Key);
            ScheduleRetireLocked(candidate);
            toDispose.Add(candidate);
        }
    }

    private void ScheduleRetire(PoolEntry entry)
    {
        lock (_sync)
        {
            ScheduleRetireLocked(entry);
        }

        TryStartDisposeIfIdle(entry);
    }

    private void ScheduleRetireLocked(PoolEntry entry)
    {
        entry.MarkRetired();
        _retiring.Add(entry);
    }

    private void ReleaseLease(PoolEntry entry)
    {
        bool shouldDispose = false;
        lock (_sync)
        {
            entry.ReleaseRef();
            if (entry.ActiveLeases == 0)
            {
                SignalCapacityChangedLocked();
                if (entry.IsRetired)
                {
                    shouldDispose = true;
                }
            }
        }

        if (shouldDispose)
        {
            TryStartDisposeIfIdle(entry);
        }
    }

    private static TaskCompletionSource<bool> CreateCapacitySignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void SignalCapacityChangedLocked()
    {
        var previous = _capacitySignal;
        _capacitySignal = CreateCapacitySignal();
        previous.TrySetResult(true);
    }

    private void TryStartDisposeIfIdle(PoolEntry entry)
    {
        bool canDispose = false;
        lock (_sync)
        {
            if (entry.IsRetired && entry.ActiveLeases == 0 && entry.TryBeginDispose())
            {
                canDispose = true;
            }
        }

        if (canDispose)
        {
            _ = DisposeEntryBackgroundAsync(entry);
        }
    }

    private async Task DisposeEntryBackgroundAsync(PoolEntry entry)
    {
        try
        {
            await entry.DisposeConnectionAsync();
        }
        catch
        {
            // Ignore cleanup faults during retirement.
        }
        finally
        {
            lock (_sync)
            {
                _retiring.Remove(entry);
            }
        }
    }

    private static string NormalizeKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return key.Trim();
    }

    private static GateLease AcquireGate(ConcurrentDictionary<string, GateBox> map, string key)
    {
        while (true)
        {
            var box = map.GetOrAdd(key, static _ => new GateBox());
            if (box.TryAddRef())
            {
                return new GateLease(map, key, box);
            }

            map.TryRemove(new KeyValuePair<string, GateBox>(key, box));
        }
    }

    public sealed class ConnectionLease : IAsyncDisposable
    {
        private readonly KeyedConnectionPool<TConnection> _pool;
        internal readonly PoolEntry Entry;
        private int _released;

        internal ConnectionLease(KeyedConnectionPool<TConnection> pool, PoolEntry entry)
        {
            _pool = pool;
            Entry = entry;
        }

        public TConnection Connection => Entry.Connection;

        public void Touch(DateTimeOffset now) => Entry.LastUsedAtUtc = now;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                _pool.ReleaseLease(Entry);
            }

            return ValueTask.CompletedTask;
        }
    }

    internal sealed class PoolEntry
    {
        private readonly Func<TConnection, ValueTask> _disposeConnection;
        private readonly TaskCompletionSource _disposalTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _lastUsedUtcTicks;
        private bool _disposeStarted;

        public PoolEntry(
            string key,
            TConnection connection,
            DateTimeOffset now,
            Func<TConnection, ValueTask> disposeConnection)
        {
            Key = key;
            Connection = connection;
            _lastUsedUtcTicks = now.UtcTicks;
            _disposeConnection = disposeConnection;
        }

        public string Key { get; }
        public TConnection Connection { get; }
        public DateTimeOffset LastUsedAtUtc
        {
            get => new(Volatile.Read(ref _lastUsedUtcTicks), TimeSpan.Zero);
            set => Volatile.Write(ref _lastUsedUtcTicks, value.UtcTicks);
        }
        public int ActiveLeases { get; private set; }
        public bool IsRetired { get; private set; }
        public Task DisposalTask => _disposalTcs.Task;

        public void AddRef() => ActiveLeases++;
        public void ReleaseRef() => ActiveLeases = Math.Max(0, ActiveLeases - 1);
        public void MarkRetired() => IsRetired = true;

        public bool TryBeginDispose()
        {
            if (_disposeStarted)
            {
                return false;
            }

            _disposeStarted = true;
            return true;
        }

        public async Task DisposeConnectionAsync()
        {
            try
            {
                await _disposeConnection(Connection);
            }
            finally
            {
                _disposalTcs.TrySetResult();
            }
        }
    }

    private sealed class GateBox
    {
        private int _refCount;
        private int _disposed;
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public bool TryAddRef()
        {
            while (true)
            {
                var current = Volatile.Read(ref _refCount);
                if (current < 0)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref _refCount, current + 1, current) == current)
                {
                    return true;
                }
            }
        }

        public bool ReleaseRef()
        {
            while (true)
            {
                var current = Volatile.Read(ref _refCount);
                if (current <= 1)
                {
                    if (Interlocked.CompareExchange(ref _refCount, -1, current) == current)
                    {
                        return true;
                    }
                }
                else
                {
                    if (Interlocked.CompareExchange(ref _refCount, current - 1, current) == current)
                    {
                        return false;
                    }
                }
            }
        }

        public void DisposeOnce()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Semaphore.Dispose();
            }
        }
    }

    private readonly struct GateLease : IDisposable
    {
        private readonly ConcurrentDictionary<string, GateBox> _map;
        private readonly string _key;
        private readonly GateBox _box;

        public GateLease(ConcurrentDictionary<string, GateBox> map, string key, GateBox box)
        {
            _map = map;
            _key = key;
            _box = box;
        }

        public SemaphoreSlim Semaphore => _box.Semaphore;

        public void Dispose()
        {
            if (_box.ReleaseRef())
            {
                // Unconditionally dispose when refcount transitions 1 -> -1 so concurrent
                // map cleanup by another thread can never leak the SemaphoreSlim.
                _map.TryRemove(new KeyValuePair<string, GateBox>(_key, _box));
                _box.DisposeOnce();
            }
        }
    }
}
