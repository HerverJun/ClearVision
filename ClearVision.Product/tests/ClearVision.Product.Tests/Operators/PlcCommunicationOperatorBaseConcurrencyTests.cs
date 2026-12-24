using System.Diagnostics;
using System.Reflection;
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

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Collection("PLC Operator Integration")]
public class PlcCommunicationOperatorBaseConcurrencyTests : IDisposable
{
    public PlcCommunicationOperatorBaseConcurrencyTests()
    {
        ResetStaticConnectionState();
    }

    public void Dispose()
    {
        ResetStaticConnectionState();
    }

    [Fact]
    public async Task AcquireConnectionLeaseAsync_DifferentKeys_ShouldNotBlockEachOther()
    {
        var sut = new TestPlcOperator();

        var slowConnectStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowClient = new DelayedConnectPlcClient(
            connectDelay: TimeSpan.FromMilliseconds(700),
            onConnectStart: () => slowConnectStarted.TrySetResult());
        var fastClient = new DelayedConnectPlcClient(connectDelay: TimeSpan.FromMilliseconds(80));

        var slowTask = sut.AcquirePublicAsync("S7:192.168.0.1:102:S71200:0:1", () => slowClient);
        await slowConnectStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var sw = Stopwatch.StartNew();
        await using var fastLease = await sut.AcquirePublicAsync("S7:192.168.0.2:102:S71200:0:1", () => fastClient)
            .WaitAsync(TimeSpan.FromSeconds(2));
        sw.Stop();

        fastLease.Connection.Should().BeSameAs(fastClient);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(350));

        await using var slowLease = await slowTask.WaitAsync(TimeSpan.FromSeconds(3));
        slowLease.Connection.Should().BeSameAs(slowClient);
    }

    [Fact]
    public async Task AcquireConnectionLeaseAsync_SameKeyConcurrentCalls_ShouldCreateOnceAndReuse()
    {
        var sut = new TestPlcOperator();

        var factoryCalls = 0;
        var connectCalls = 0;
        Func<IPlcClient> factory = () =>
        {
            Interlocked.Increment(ref factoryCalls);
            return new DelayedConnectPlcClient(
                connectDelay: TimeSpan.FromMilliseconds(150),
                onConnectStart: () => Interlocked.Increment(ref connectCalls));
        };

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(async () =>
            {
                await startGate.Task;
                return await sut.AcquirePublicAsync("MC:192.168.1.10:5002", factory);
            }))
            .ToArray();

        startGate.TrySetResult();
        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            factoryCalls.Should().Be(1);
            connectCalls.Should().Be(1);

            var firstClient = results[0].Connection;
            results.Should().OnlyContain(r => ReferenceEquals(r.Connection, firstClient));
        }
        finally
        {
            await Task.WhenAll(results.Select(result => result.DisposeAsync().AsTask()));
        }
    }

    [Fact]
    public async Task ExecuteExclusivePooledAsync_SameKey_ShouldSerializeOperations()
    {
        var sut = new TestPlcOperator();
        var sharedClient = new DelayedConnectPlcClient(TimeSpan.FromMilliseconds(5));
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activeOperations = 0;
        var maxConcurrentOperations = 0;

        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(async () =>
            {
                await startGate.Task;
                await sut.ExecuteExclusivePublicAsync(
                    "S7:192.168.2.10:102:S71200:0:1",
                    () => sharedClient,
                    async (_, _) =>
                    {
                        var current = Interlocked.Increment(ref activeOperations);
                        UpdateMax(ref maxConcurrentOperations, current);
                        await Task.Delay(30);
                        Interlocked.Decrement(ref activeOperations);
                    });
            }))
            .ToArray();

        startGate.TrySetResult();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

        maxConcurrentOperations.Should().Be(1);
    }

    [Fact]
    public async Task HeartbeatProbe_ManySlowConnections_ShouldUseBoundedConcurrency()
    {
        var probe = new PingConcurrencyProbe();
        var sut = new TestPlcOperator();
        const int connectionCount = 8;

        for (var index = 0; index < connectionCount; index++)
        {
            await using var lease = await sut.AcquirePublicAsync(
                $"S7:192.168.3.{index}:102:S71200:0:1",
                () => new SlowPingPlcClient(TimeSpan.FromMilliseconds(150), probe));
        }

        await PlcCommunicationOperatorBase.RunHeartbeatProbeOnceForTestingAsync(CancellationToken.None);

        probe.MaxActive.Should().BeGreaterThan(1);
        probe.MaxActive.Should().BeLessThanOrEqualTo(4);
        probe.PingCount.Should().Be(connectionCount);
    }

    [Fact]
    public async Task StartHeartbeat_WhenCalledConcurrently_ShouldCreateSingleHeartbeatTask()
    {
        PlcCommunicationOperatorBase.StopHeartbeat();
        try
        {
            var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = Enumerable.Range(0, 16)
                .Select(_ => Task.Run(async () =>
                {
                    await startGate.Task;
                    PlcCommunicationOperatorBase.StartHeartbeat();
                    return GetHeartbeatTask();
                }))
                .ToArray();

            startGate.TrySetResult();
            var observedTasks = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
            var heartbeatTask = GetHeartbeatTask();

            heartbeatTask.Should().NotBeNull();
            observedTasks.Should().OnlyContain(task => ReferenceEquals(task, heartbeatTask));
        }
        finally
        {
            PlcCommunicationOperatorBase.StopHeartbeat();
        }
    }

    private static void ResetStaticConnectionState()
    {
        PlcCommunicationOperatorBase.StopHeartbeat();
        PlcCommunicationOperatorBase.ResetConnectionPoolForTesting();
    }

    private static Task? GetHeartbeatTask()
    {
        var heartbeatTaskField = typeof(PlcCommunicationOperatorBase).GetField("_heartbeatTask", BindingFlags.Static | BindingFlags.NonPublic);
        heartbeatTaskField.Should().NotBeNull();
        return heartbeatTaskField!.GetValue(null) as Task;
    }

    private static void UpdateMax(ref int target, int candidate)
    {
        while (true)
        {
            var current = Volatile.Read(ref target);
            if (candidate <= current)
                return;

            if (Interlocked.CompareExchange(ref target, candidate, current) == current)
                return;
        }
    }

    private sealed class TestPlcOperator : PlcCommunicationOperatorBase
    {
        public TestPlcOperator() : base(NullLogger.Instance)
        {
        }

        public override OperatorType OperatorType => OperatorType.SiemensS7Communication;

        public Task<KeyedConnectionPool<IPlcClient>.ConnectionLease> AcquirePublicAsync(
            string connectionKey,
            Func<IPlcClient> factory) =>
            AcquireConnectionLeaseAsync(connectionKey, factory);

        public Task ExecuteExclusivePublicAsync(
            string connectionKey,
            Func<IPlcClient> factory,
            Func<IPlcClient, CancellationToken, Task> operation) =>
            ExecuteExclusivePooledAsync(
                connectionKey,
                factory,
                async (client, ct) =>
                {
                    await operation(client, ct);
                    return true;
                },
                CancellationToken.None);

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
            Operator @operator,
            Dictionary<string, object>? inputs,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    private sealed class DelayedConnectPlcClient : IPlcClient
    {
        private readonly TimeSpan _connectDelay;
        private readonly Action? _onConnectStart;

        public DelayedConnectPlcClient(TimeSpan connectDelay, Action? onConnectStart = null)
        {
            _connectDelay = connectDelay;
            _onConnectStart = onConnectStart;
        }

        public string IpAddress => "127.0.0.1";
        public int Port => 0;
        public bool IsConnected { get; private set; }
        public int ConnectTimeout { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public string? HeartbeatAddress { get; set; }
        public ReconnectPolicy ReconnectPolicy { get; set; } = new();
        public IByteTransform ByteTransform { get; set; } = BigEndianTransform.Instance;

        public event EventHandler<ConnectionEventArgs>? Connected { add { } remove { } }
        public event EventHandler<DisconnectionEventArgs>? Disconnected { add { } remove { } }
        public event EventHandler<PlcErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public async Task<bool> ConnectAsync(CancellationToken ct = default)
        {
            _onConnectStart?.Invoke();
            await Task.Delay(_connectDelay, ct);
            IsConnected = true;
            return true;
        }

        public Task DisconnectAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<OperateResult<byte[]>> ReadAsync(string address, ushort length, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult> WriteAsync(string address, byte[] value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult<T>> ReadAsync<T>(string address, CancellationToken ct = default) where T : struct => throw new NotSupportedException();
        public Task<OperateResult> WriteAsync<T>(string address, T value, CancellationToken ct = default) where T : struct => throw new NotSupportedException();
        public Task<OperateResult<Dictionary<string, byte[]>>> ReadBatchAsync(string[] addresses, ushort[] lengths, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult<string>> ReadStringAsync(string address, ushort length, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult> WriteStringAsync(string address, string value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(IsConnected);
        public void Dispose() { }
    }

    private sealed class PingConcurrencyProbe
    {
        private int _active;
        private int _maxActive;
        private int _pingCount;

        public int MaxActive => Volatile.Read(ref _maxActive);
        public int PingCount => Volatile.Read(ref _pingCount);

        public int Enter()
        {
            Interlocked.Increment(ref _pingCount);
            var active = Interlocked.Increment(ref _active);
            UpdateMax(ref _maxActive, active);
            return active;
        }

        public void Exit() => Interlocked.Decrement(ref _active);
    }

    private sealed class SlowPingPlcClient : IPlcClient
    {
        private readonly TimeSpan _delay;
        private readonly PingConcurrencyProbe _probe;

        public SlowPingPlcClient(TimeSpan delay, PingConcurrencyProbe probe)
        {
            _delay = delay;
            _probe = probe;
        }

        public string IpAddress => "127.0.0.1";
        public int Port => 0;
        public bool IsConnected => true;
        public int ConnectTimeout { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public string? HeartbeatAddress { get; set; }
        public ReconnectPolicy ReconnectPolicy { get; set; } = new();
        public IByteTransform ByteTransform { get; set; } = BigEndianTransform.Instance;

        public event EventHandler<ConnectionEventArgs>? Connected { add { } remove { } }
        public event EventHandler<DisconnectionEventArgs>? Disconnected { add { } remove { } }
        public event EventHandler<PlcErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public Task<bool> ConnectAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task<OperateResult<byte[]>> ReadAsync(string address, ushort length, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult> WriteAsync(string address, byte[] value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult<T>> ReadAsync<T>(string address, CancellationToken ct = default) where T : struct => throw new NotSupportedException();
        public Task<OperateResult> WriteAsync<T>(string address, T value, CancellationToken ct = default) where T : struct => throw new NotSupportedException();
        public Task<OperateResult<Dictionary<string, byte[]>>> ReadBatchAsync(string[] addresses, ushort[] lengths, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult<string>> ReadStringAsync(string address, ushort length, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OperateResult> WriteStringAsync(string address, string value, CancellationToken ct = default) => throw new NotSupportedException();

        public async Task<bool> PingAsync(CancellationToken ct = default)
        {
            _probe.Enter();
            try
            {
                await Task.Delay(_delay, ct);
                return true;
            }
            finally
            {
                _probe.Exit();
            }
        }

        public void Dispose() { }
    }
}
