using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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

    [Fact]
    public async Task AcquireLeaseAsync_ConcurrentDifferentKeysAtMaxCapacity_ShouldReserveSlotsAndNeverExceedLimit()
    {
        var firstEnteredFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFactoryStarted = 0;
        var inFlightFactories = 0;
        var maxInFlightFactories = 0;

        await using var pool = new KeyedConnectionPool<FakeConnection>(
            static c => c.Alive,
            static c => c.DisposeAsync(),
            maxConnections: 1);

        var firstAcquire = pool.AcquireLeaseAsync("k1", async _ =>
        {
            var current = Interlocked.Increment(ref inFlightFactories);
            maxInFlightFactories = Math.Max(maxInFlightFactories, current);
            firstEnteredFactory.TrySetResult();
            await releaseFirstFactory.Task;
            Interlocked.Decrement(ref inFlightFactories);
            return new FakeConnection();
        });

        await firstEnteredFactory.Task.WaitAsync(TimeSpan.FromSeconds(2));

        using var secondCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var secondAcquire = pool.AcquireLeaseAsync("k2", _ =>
        {
            Interlocked.Increment(ref secondFactoryStarted);
            var current = Interlocked.Increment(ref inFlightFactories);
            maxInFlightFactories = Math.Max(maxInFlightFactories, current);
            Interlocked.Decrement(ref inFlightFactories);
            return Task.FromResult(new FakeConnection());
        }, secondCts.Token);

        // Give k2 time to reach the capacity gate while k1's factory is still in flight.
        await Task.Delay(50);
        Volatile.Read(ref secondFactoryStarted).Should().Be(0, "pending factory for k1 must reserve the single pool slot");
        secondAcquire.IsCompleted.Should().BeFalse();

        // Complete k1's factory; k1 is now actively leased, so k2 must still wait.
        releaseFirstFactory.TrySetResult();
        var lease1 = await firstAcquire;
        pool.ActiveCount.Should().Be(1);

        await Task.Delay(50);
        Volatile.Read(ref secondFactoryStarted).Should().Be(0, "leased entry for k1 cannot be evicted until released");
        secondAcquire.IsCompleted.Should().BeFalse();

        // Release lease1; k2 should evict idle k1 and acquire the single slot.
        await lease1.DisposeAsync();
        await using var lease2 = await secondAcquire.WaitAsync(TimeSpan.FromSeconds(2));

        Volatile.Read(ref secondFactoryStarted).Should().Be(1);
        maxInFlightFactories.Should().Be(1);
        pool.ActiveCount.Should().Be(1);
        pool.GetActiveKeys().Should().Equal(["k2"]);
        await WaitUntilAsync(() => lease1.Connection.IsDisposed);
    }

    [Fact]
    public async Task AcquireLeaseAsync_WhenAllEntriesLeasedAndCancelled_ShouldThrowWithoutExceedingCapacity()
    {
        await using var pool = new KeyedConnectionPool<FakeConnection>(
            static c => c.Alive,
            static c => c.DisposeAsync(),
            maxConnections: 1);

        await using var lease1 = await pool.AcquireLeaseAsync("k1", _ => Task.FromResult(new FakeConnection()));
        pool.ActiveCount.Should().Be(1);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
        var act = () => pool.AcquireLeaseAsync("k2", _ => Task.FromResult(new FakeConnection()), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        pool.ActiveCount.Should().Be(1);
        pool.GetActiveKeys().Should().Equal(["k1"]);
    }

    [Fact]
    public void AddVisionRuntimeCoreServices_ShouldPassValidateOnBuildWithoutConfigurationService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        ClearVision.Product.Infrastructure.DependencyInjection.VisionRuntimeServiceCollectionExtensions.AddVisionRuntimeCoreServices(services);
        services.AddSingleton(NSubstitute.Substitute.For<ClearVision.Product.Core.Interfaces.IProjectRepository>());

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

        provider.Should().NotBeNull();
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
