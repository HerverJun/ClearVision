using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
[Collection("PLC Operator Integration")]
public sealed class PlcConnectionPoolSafetyTests : IAsyncLifetime
{
    public Task InitializeAsync()
    {
        PlcCommunicationOperatorBase.StopHeartbeat();
        PlcCommunicationOperatorBase.ResetConnectionPoolForTesting();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        PlcCommunicationOperatorBase.StopHeartbeat();
        PlcCommunicationOperatorBase.ResetConnectionPoolForTesting();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Capacity_ShouldEvictOldestUnleasedEntryAndKeepBoundedCount()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-08-31T00:00:00Z"));
        PlcCommunicationOperatorBase.ConfigureConnectionPoolForTesting(
            maxConnections: 3,
            maxIdleAge: TimeSpan.FromHours(1),
            timeProvider: clock);

        var sut = new TestPlcOperator();
        var first = new FakePlcClient("profile-a");
        var second = new FakePlcClient("profile-b");
        var third = new FakePlcClient("profile-c");
        var fourth = new FakePlcClient("profile-d");

        await AcquireAndReleaseAsync(sut, "S7:profile-a", first);
        clock.Advance(TimeSpan.FromMinutes(1));
        await AcquireAndReleaseAsync(sut, "S7:profile-b", second);
        clock.Advance(TimeSpan.FromMinutes(1));
        await AcquireAndReleaseAsync(sut, "S7:profile-c", third);
        clock.Advance(TimeSpan.FromMinutes(1));
        await AcquireAndReleaseAsync(sut, "S7:profile-d", fourth);

        await WaitUntilAsync(() => first.DisposeCount == 1);

        PlcCommunicationOperatorBase.GetActivePoolCountForTesting().Should().Be(3);
        first.DisposeCount.Should().Be(1);
        second.DisposeCount.Should().Be(0);
        third.DisposeCount.Should().Be(0);
        fourth.DisposeCount.Should().Be(0);
    }

    [Fact]
    public async Task InvalidateConnectionPool_ShouldBeNonBlockingAndRetireActiveLeaseUponRelease()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-08-31T00:00:00Z"));
        PlcCommunicationOperatorBase.ConfigureConnectionPoolForTesting(
            maxConnections: 4,
            maxIdleAge: TimeSpan.FromMinutes(5),
            timeProvider: clock);

        var sut = new TestPlcOperator();
        var activeClient = new FakePlcClient("profile-active");
        var activeLease = await sut.AcquirePublicAsync("S7:profile-active", () => activeClient);

        // 非阻塞立即失效（绝不挂死配置保存 HTTP 请求）
        PlcCommunicationOperatorBase.InvalidateConnectionPool();
        PlcCommunicationOperatorBase.GetActivePoolCountForTesting().Should().Be(0);
        activeClient.DisposeCount.Should().Be(0, "活跃租约释放前不能销毁连接");

        await activeLease.DisposeAsync();
        await WaitUntilAsync(() => activeClient.DisposeCount == 1);
        activeClient.DisconnectCount.Should().Be(1);
        activeClient.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task IdleSweepAndDisconnectedClient_ShouldRespectActiveLeaseAndEvictWhenIdle()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-08-31T00:00:00Z"));
        PlcCommunicationOperatorBase.ConfigureConnectionPoolForTesting(
            maxConnections: 4,
            maxIdleAge: TimeSpan.FromMinutes(5),
            timeProvider: clock);

        var sut = new TestPlcOperator();
        var idleClient = new FakePlcClient("profile-idle");
        var activeLease = await sut.AcquirePublicAsync("MC:profile-idle", () => idleClient);

        clock.Advance(TimeSpan.FromMinutes(20));
        PlcCommunicationOperatorBase.SweepIdleForTesting();
        idleClient.DisposeCount.Should().Be(0, "仍有活跃租约的连接不可被空闲淘汰");

        await activeLease.DisposeAsync();
        clock.Advance(TimeSpan.FromMinutes(6));
        PlcCommunicationOperatorBase.SweepIdleForTesting();
        await WaitUntilAsync(() => idleClient.DisposeCount == 1);

        var disconnectedClient = new FakePlcClient("profile-disconnected");
        var replacementClient = new FakePlcClient("profile-replacement");
        await AcquireAndReleaseAsync(sut, "FINS:profile-disconnected", disconnectedClient);
        disconnectedClient.MarkDisconnected();

        await using var newLease = await sut.AcquirePublicAsync("FINS:profile-disconnected", () => replacementClient);
        newLease.Connection.Should().BeSameAs(replacementClient);
        await WaitUntilAsync(() => disconnectedClient.DisposeCount == 1);
    }

    [Fact]
    public async Task ConcurrentSameProfile_ShouldConnectOnceAndShareSameInstance()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-08-31T00:00:00Z"));
        PlcCommunicationOperatorBase.ConfigureConnectionPoolForTesting(
            maxConnections: 4,
            maxIdleAge: TimeSpan.FromMinutes(5),
            timeProvider: clock);

        var sut = new TestPlcOperator();
        var connectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new FakePlcClient(
            "profile-shared",
            async cancellationToken =>
            {
                connectEntered.TrySetResult();
                await releaseConnect.Task.WaitAsync(cancellationToken);
            });
        var factoryCalls = 0;

        var acquisitions = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => sut.AcquirePublicAsync(
                "S7:profile-shared",
                () =>
                {
                    Interlocked.Increment(ref factoryCalls);
                    return client;
                })))
            .ToArray();

        try
        {
            await connectEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            releaseConnect.TrySetResult();
        }

        var leases = await Task.WhenAll(acquisitions);
        try
        {
            factoryCalls.Should().Be(1);
            client.ConnectCount.Should().Be(1);
            leases.Should().OnlyContain(lease => ReferenceEquals(lease.Connection, client));
        }
        finally
        {
            await Task.WhenAll(leases.Select(lease => lease.DisposeAsync().AsTask()));
        }

        PlcCommunicationOperatorBase.GetActivePoolCountForTesting().Should().Be(1);
        PlcCommunicationOperatorBase.GetConnectionStateSnapshot()["S7:profile-shared"].Should().BeTrue();
    }

    private static async Task AcquireAndReleaseAsync(
        TestPlcOperator sut,
        string connectionKey,
        FakePlcClient client)
    {
        await using var lease = await sut.AcquirePublicAsync(connectionKey, () => client);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
        }

        predicate().Should().BeTrue();
    }

    private sealed class TestPlcOperator : PlcCommunicationOperatorBase
    {
        public TestPlcOperator()
            : base(NullLogger.Instance)
        {
        }

        public override OperatorType OperatorType => OperatorType.SiemensS7Communication;

        public Task<KeyedConnectionPool<IPlcClient>.ConnectionLease> AcquirePublicAsync(
            string connectionKey,
            Func<IPlcClient> factory,
            CancellationToken cancellationToken = default) =>
            AcquireConnectionLeaseAsync(connectionKey, factory, cancellationToken);

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public ManualTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan amount) => _utcNow += amount;
    }

    private sealed class FakePlcClient : IPlcClient
    {
        private readonly Func<CancellationToken, Task>? _beforeConnectAsync;
        private int _isConnected;
        private int _connectCount;
        private int _disconnectCount;
        private int _disposeCount;

        public FakePlcClient(
            string profileName,
            Func<CancellationToken, Task>? beforeConnectAsync = null)
        {
            IpAddress = profileName;
            _beforeConnectAsync = beforeConnectAsync;
        }

        public int ConnectCount => Volatile.Read(ref _connectCount);
        public int DisconnectCount => Volatile.Read(ref _disconnectCount);
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public string IpAddress { get; }
        public int Port => 0;
        public bool IsConnected => Volatile.Read(ref _isConnected) != 0;
        public int ConnectTimeout { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public string? HeartbeatAddress { get; set; }
        public ReconnectPolicy ReconnectPolicy { get; set; } = new();
        public IByteTransform ByteTransform { get; set; } = LittleEndianTransform.Instance;
        public event EventHandler<ConnectionEventArgs>? Connected { add { } remove { } }
        public event EventHandler<DisconnectionEventArgs>? Disconnected { add { } remove { } }
        public event EventHandler<PlcErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public async Task<bool> ConnectAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _connectCount);
            if (_beforeConnectAsync != null)
            {
                await _beforeConnectAsync(ct);
            }

            Volatile.Write(ref _isConnected, 1);
            return true;
        }

        public Task DisconnectAsync()
        {
            Interlocked.Increment(ref _disconnectCount);
            Volatile.Write(ref _isConnected, 0);
            return Task.CompletedTask;
        }

        public void MarkDisconnected() => Volatile.Write(ref _isConnected, 0);

        public Task<OperateResult<byte[]>> ReadAsync(string address, ushort length, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult> WriteAsync(string address, byte[] value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult<T>> ReadAsync<T>(string address, CancellationToken ct = default) where T : struct => throw new NotSupportedException();
        public Task<OperateResult> WriteAsync<T>(string address, T value, CancellationToken ct = default) where T : struct => throw new NotSupportedException();
        public Task<OperateResult<Dictionary<string, byte[]>>> ReadBatchAsync(string[] addresses, ushort[] lengths, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult<string>> ReadStringAsync(string address, ushort length, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult> WriteStringAsync(string address, string value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            Volatile.Write(ref _isConnected, 0);
        }
    }
}
