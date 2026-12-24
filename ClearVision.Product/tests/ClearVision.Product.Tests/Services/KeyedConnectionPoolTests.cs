using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "communication", Suites = "ServicesRegression")]
public sealed class KeyedConnectionPoolTests
{
    private sealed class FakeConnection
    {
        private int _disposed;
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public bool Alive { get; set; } = true;
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public int DisposeCount => Volatile.Read(ref _disposed);

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _disposed);
            Alive = false;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    [Fact]
    public async Task ExecuteExclusiveAsync_CaseInsensitiveKey_ShouldReuseConnectionAndSerializeIo()
    {
        var factoryCalls = 0;
        var active = 0;
        var maxActive = 0;
        var seenIds = new System.Collections.Concurrent.ConcurrentBag<string>();

        await using var pool = new KeyedConnectionPool<FakeConnection>(
            static c => c.Alive,
            static c => c.DisposeAsync());

        var tasks = new[] { "COM1", "com1", " Com1 " }.Select(key =>
            pool.ExecuteExclusiveAsync(
                key,
                _ =>
                {
                    Interlocked.Increment(ref factoryCalls);
                    return Task.FromResult(new FakeConnection());
                },
                async (conn, ct) =>
                {
                    var now = Interlocked.Increment(ref active);
                    while (true)
                    {
                        var observed = Volatile.Read(ref maxActive);
                        if (now <= observed || Interlocked.CompareExchange(ref maxActive, now, observed) == observed)
                        {
                            break;
                        }
                    }

                    seenIds.Add(conn.Id);
                    await Task.Delay(15, ct);
                    Interlocked.Decrement(ref active);
                    return conn.Id;
                })).ToArray();

        await Task.WhenAll(tasks);

        factoryCalls.Should().Be(1);
        maxActive.Should().Be(1);
        seenIds.Distinct().Should().HaveCount(1);
        pool.ActiveCount.Should().Be(1);
    }

    [Fact]
    public async Task InvalidateAll_WithInFlightLease_ShouldWaitUntilReleaseThenDispose()
    {
        var created = new List<FakeConnection>();
        await using var pool = new KeyedConnectionPool<FakeConnection>(
            static c => c.Alive,
            static c => c.DisposeAsync());

        var lease1 = await pool.AcquireLeaseAsync("S7:127.0.0.1:102", _ =>
        {
            var conn = new FakeConnection();
            created.Add(conn);
            return Task.FromResult(conn);
        });

        pool.InvalidateAll();

        pool.ActiveCount.Should().Be(0);
        lease1.Connection.IsDisposed.Should().BeFalse("in-flight lease must keep connection alive until released");

        var lease2 = await pool.AcquireLeaseAsync("s7:127.0.0.1:102", _ =>
        {
            var conn = new FakeConnection();
            created.Add(conn);
            return Task.FromResult(conn);
        });

        created.Should().HaveCount(2);
        ReferenceEquals(lease1.Connection, lease2.Connection).Should().BeFalse();

        await lease1.DisposeAsync();
        await WaitUntilAsync(() => lease1.Connection.IsDisposed);
        lease1.Connection.DisposeCount.Should().Be(1);
        lease2.Connection.IsDisposed.Should().BeFalse();

        await lease2.DisposeAsync();
    }

    [Fact]
    public async Task ExecuteExclusiveAsync_ShouldHonorShouldRetireOnExceptionPolicy()
    {
        var connections = new List<FakeConnection>();
        await using var pool = new KeyedConnectionPool<FakeConnection>(
            static c => c.Alive,
            static c => c.DisposeAsync());

        // Non-transport exception: keep connection alive and reusable.
        Func<Task> businessFailure = () => pool.ExecuteExclusiveAsync<int>(
            "MODBUS:127.0.0.1:502",
            _ =>
            {
                var c = new FakeConnection();
                connections.Add(c);
                return Task.FromResult(c);
            },
            (_, _) => throw new InvalidOperationException("SlaveException"),
            shouldRetireOnException: ex => ex is not InvalidOperationException);

        await businessFailure.Should().ThrowAsync<InvalidOperationException>();
        connections.Should().ContainSingle();
        connections[0].IsDisposed.Should().BeFalse();
        pool.ActiveCount.Should().Be(1);

        // Transport exception: retire and dispose connection.
        Func<Task> transportFailure = () => pool.ExecuteExclusiveAsync<int>(
            "MODBUS:127.0.0.1:502",
            _ =>
            {
                var c = new FakeConnection();
                connections.Add(c);
                return Task.FromResult(c);
            },
            (_, _) => throw new IOException("broken pipe"),
            shouldRetireOnException: ex => ex is not InvalidOperationException);

        await transportFailure.Should().ThrowAsync<IOException>();
        await WaitUntilAsync(() => connections[0].IsDisposed);
        pool.ActiveCount.Should().Be(0);
    }

    [Fact]
    public async Task AcquireLeaseAsync_ShouldEvictIdleAndEnforceMaxCapacity()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var created = new Dictionary<string, FakeConnection>();
        await using var pool = new KeyedConnectionPool<FakeConnection>(
            static c => c.Alive,
            static c => c.DisposeAsync(),
            maxConnections: 2,
            maxIdleAge: TimeSpan.FromMinutes(5),
            timeProvider: clock);

        await using (await pool.AcquireLeaseAsync("k1", _ => Task.FromResult(created["k1"] = new FakeConnection()))) { }
        clock.Advance(TimeSpan.FromMinutes(1));
        await using (await pool.AcquireLeaseAsync("k2", _ => Task.FromResult(created["k2"] = new FakeConnection()))) { }

        // Capacity eviction removes oldest idle entry (k1).
        await using (await pool.AcquireLeaseAsync("k3", _ => Task.FromResult(created["k3"] = new FakeConnection()))) { }
        await WaitUntilAsync(() => created["k1"].IsDisposed);
        pool.ActiveCount.Should().Be(2);
        pool.GetActiveKeys().Should().BeEquivalentTo(["k2", "k3"]);

        // Idle timeout eviction removes remaining entries on SweepIdle.
        clock.Advance(TimeSpan.FromMinutes(6));
        pool.SweepIdle();
        await WaitUntilAsync(() => created["k2"].IsDisposed && created["k3"].IsDisposed);
        pool.ActiveCount.Should().Be(0);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 1500)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
        }

        predicate().Should().BeTrue("background retirement disposal should complete promptly");
    }
}
