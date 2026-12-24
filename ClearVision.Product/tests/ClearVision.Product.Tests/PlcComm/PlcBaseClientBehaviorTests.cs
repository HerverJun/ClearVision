using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using ClearVision.PlcComm.Core;
using FluentAssertions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
public class PlcBaseClientBehaviorTests
{

    [Fact]
    public void GetRetryDelay_WhenExponentialBackoffExceedsMax_ShouldClampToMaxRetryInterval()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success(new byte[] { 0x01 })),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));

        sut.ReconnectPolicy = new ReconnectPolicy
        {
            Enabled = true,
            ExponentialBackoff = true,
            RetryInterval = TimeSpan.FromSeconds(1),
            MaxRetryInterval = TimeSpan.FromSeconds(3)
        };

        InvokeGetRetryDelay(sut, 0).Should().Be(TimeSpan.FromSeconds(1));
        InvokeGetRetryDelay(sut, 1).Should().Be(TimeSpan.FromSeconds(2));
        InvokeGetRetryDelay(sut, 2).Should().Be(TimeSpan.FromSeconds(3));
        InvokeGetRetryDelay(sut, 5).Should().Be(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void GetRetryDelay_WhenFixedRetryIntervalExceedsMax_ShouldClampToMaxRetryInterval()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success(new byte[] { 0x01 })),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));

        sut.ReconnectPolicy = new ReconnectPolicy
        {
            Enabled = true,
            ExponentialBackoff = false,
            RetryInterval = TimeSpan.FromSeconds(5),
            MaxRetryInterval = TimeSpan.FromSeconds(2)
        };

        InvokeGetRetryDelay(sut, 0).Should().Be(TimeSpan.FromSeconds(2));
        InvokeGetRetryDelay(sut, 3).Should().Be(TimeSpan.FromSeconds(2));
    }
    [Fact]
    public async Task ReadAsync_WhenReadCoreThrowsIOException_ShouldNotRetryOperation()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => throw new IOException("half packet"),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));

        sut.ReconnectPolicy = new ReconnectPolicy
        {
            Enabled = true,
            MaxRetries = 3,
            RetryInterval = TimeSpan.Zero,
            MaxRetryInterval = TimeSpan.Zero
        };

        var result = await sut.ReadAsync("D0", 1);

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Contain("通信IO异常");
        sut.ReadCoreCallCount.Should().Be(1);
        sut.DisconnectCoreCallCount.Should().Be(1);
    }

    [Fact]
    public async Task WriteAsync_WhenWriteCoreThrowsIOException_ShouldNotRetryOperation()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success(new byte[] { 0x01 })),
            writeCore: (_, _, _) => throw new IOException("write lost"));

        sut.ReconnectPolicy = new ReconnectPolicy
        {
            Enabled = true,
            MaxRetries = 3,
            RetryInterval = TimeSpan.Zero,
            MaxRetryInterval = TimeSpan.Zero
        };

        var result = await sut.WriteAsync("D0", new byte[] { 0x01 });

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Contain("通信IO异常");
        sut.WriteCoreCallCount.Should().Be(1);
        sut.DisconnectCoreCallCount.Should().Be(1);
    }

    [Fact]
    public async Task ReadAsync_WhenReadCoreReturnsFailure_ShouldRaiseErrorOccurred()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Failure(42, "read failed")),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));

        PlcErrorEventArgs? captured = null;
        sut.ErrorOccurred += (_, args) => captured = args;

        var result = await sut.ReadAsync("D0", 1);

        result.IsSuccess.Should().BeFalse();
        captured.Should().NotBeNull();
        captured!.ErrorCode.Should().Be(42);
        captured.Message.Should().Be("read failed");
        captured.OperationType.Should().Be("Read");
    }

    [Fact]
    public async Task WriteAsync_WhenWriteCoreReturnsFailure_ShouldRaiseErrorOccurred()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success(new byte[] { 0x01 })),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Failure(24, "write failed")));

        PlcErrorEventArgs? captured = null;
        sut.ErrorOccurred += (_, args) => captured = args;

        var result = await sut.WriteAsync("D0", new byte[] { 0x01 });

        result.IsSuccess.Should().BeFalse();
        captured.Should().NotBeNull();
        captured!.ErrorCode.Should().Be(24);
        captured.Message.Should().Be("write failed");
        captured.OperationType.Should().Be("Write");
    }

    [Fact]
    public async Task ReadAsync_WhenClientNotConnected_ShouldRaiseErrorOccurred()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success(new byte[] { 0x01 })),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));
        sut.SetConnected(false);
        sut.ReconnectPolicy = new ReconnectPolicy { Enabled = false };

        PlcErrorEventArgs? captured = null;
        sut.ErrorOccurred += (_, args) => captured = args;

        var result = await sut.ReadAsync("D0", 1);

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Be("PLC未连接");
        captured.Should().NotBeNull();
        captured!.Message.Should().Be("PLC未连接");
        captured.OperationType.Should().Be("Read");
        sut.ReadCoreCallCount.Should().Be(0);
    }

    [Fact]
    public async Task WriteAsync_WhenClientNotConnected_ShouldRaiseErrorOccurred()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success(new byte[] { 0x01 })),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));
        sut.SetConnected(false);
        sut.ReconnectPolicy = new ReconnectPolicy { Enabled = false };

        PlcErrorEventArgs? captured = null;
        sut.ErrorOccurred += (_, args) => captured = args;

        var result = await sut.WriteAsync("D0", new byte[] { 0x01 });

        result.IsSuccess.Should().BeFalse();
        result.Message.Should().Be("PLC未连接");
        captured.Should().NotBeNull();
        captured!.Message.Should().Be("PLC未连接");
        captured.OperationType.Should().Be("Write");
        sut.WriteCoreCallCount.Should().Be(0);
    }

    [Fact]
    public async Task Dispose_WhenTransportAllocated_ShouldReleaseSocketAndInvokeDisconnectCore()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var acceptTask = listener.AcceptTcpClientAsync();

        var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, endpoint.Port);
        using var serverSocket = await acceptTask;

        var sut = new LifecycleTestPlcClient();
        sut.AttachConnectedTransport(clientSocket);

        DisconnectionEventArgs? disconnected = null;
        sut.Disconnected += (_, args) => disconnected = args;

        sut.Dispose();

        sut.DisconnectCoreCallCount.Should().Be(1);
        sut.HasTcpClient.Should().BeFalse();
        sut.HasNetworkStream.Should().BeFalse();
        sut.IsConnected.Should().BeFalse();
        disconnected.Should().NotBeNull();
        disconnected!.Reason.Should().Be(DisconnectionReason.UserInitiated);
    }

    [Fact]
    public async Task Dispose_WhenAlreadyDisconnected_ShouldNotInvokeDisconnectCoreAgain()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var acceptTask = listener.AcceptTcpClientAsync();

        var clientSocket = new TcpClient();
        await clientSocket.ConnectAsync(IPAddress.Loopback, endpoint.Port);
        using var serverSocket = await acceptTask;

        var sut = new LifecycleTestPlcClient();
        sut.AttachConnectedTransport(clientSocket);

        await sut.DisconnectAsync();
        sut.Dispose();

        sut.DisconnectCoreCallCount.Should().Be(1);
        sut.HasTcpClient.Should().BeFalse();
        sut.HasNetworkStream.Should().BeFalse();
    }

    [Fact]
    public async Task PingAsync_WhenCancelledInFlight_ShouldDisconnectTransportBeforeThrowing()
    {
        var pingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = new TestPlcClient(
            (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success([0x00, 0x01])),
            (_, _, _) => Task.FromResult(OperateResult.Success()),
            async ct =>
            {
                pingEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return true;
            });

        using var pingCts = new CancellationTokenSource();
        var pingTask = sut.PingAsync(pingCts.Token);
        await pingEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        pingCts.Cancel();
        var act = async () => await pingTask;
        await act.Should().ThrowAsync<OperationCanceledException>();

        sut.DisconnectCoreCallCount.Should().Be(1);
        sut.IsConnected.Should().BeFalse();
    }

    [Fact]
    public async Task PingAsync_WhenCancelledWhileWaitingForCommunicationLock_ShouldKeepTransportConnected()
    {
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sut = new TestPlcClient(
            async (_, _, ct) =>
            {
                readEntered.TrySetResult();
                await releaseRead.Task.WaitAsync(ct);
                return OperateResult<byte[]>.Success([0x12, 0x34]);
            },
            (_, _, _) => Task.FromResult(OperateResult.Success()));

        var readTask = sut.ReadAsync("D100", 1);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using var pingCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var pingAct = async () => await sut.PingAsync(pingCts.Token);
        await pingAct.Should().ThrowAsync<OperationCanceledException>();

        sut.DisconnectCoreCallCount.Should().Be(0);
        sut.IsConnected.Should().BeTrue();

        releaseRead.TrySetResult();
        var readResult = await readTask;
        readResult.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void GetRetryDelay_ShouldHonorRetryIntervalAndCapWithoutOverflow()
    {
        var sut = new TestPlcClient(
            (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success([0x01])),
            (_, _, _) => Task.FromResult(OperateResult.Success()));

        sut.ReconnectPolicy = new ReconnectPolicy
        {
            Enabled = true,
            ExponentialBackoff = true,
            RetryInterval = TimeSpan.FromSeconds(2),
            MaxRetryInterval = TimeSpan.FromSeconds(30)
        };

        InvokeGetRetryDelay(sut, 0).Should().Be(TimeSpan.FromSeconds(2));
        InvokeGetRetryDelay(sut, 1).Should().Be(TimeSpan.FromSeconds(4));
        InvokeGetRetryDelay(sut, 2).Should().Be(TimeSpan.FromSeconds(8));
        InvokeGetRetryDelay(sut, 100).Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task ReadAsync_WhenErrorSubscriberThrows_ShouldStillDisconnectTransportFirst()
    {
        var events = new List<string>();
        var sut = new TestPlcClient(
            readCore: (_, _, _) => throw new IOException("desync"),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));

        sut.Disconnected += (_, _) => events.Add("Disconnected");
        sut.ErrorOccurred += (_, _) =>
        {
            events.Add("ErrorOccurred");
            throw new InvalidOperationException("subscriber crash");
        };

        var result = await sut.ReadAsync("D0", 1);

        result.IsSuccess.Should().BeFalse();
        sut.IsConnected.Should().BeFalse();
        sut.DisconnectCoreCallCount.Should().Be(1);
        events.Should().Equal("Disconnected", "ErrorOccurred");
    }

    [Fact]
    public async Task PingAsync_WithoutHeartbeatAddress_ShouldNotIssueReadPackage()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success([0x01, 0x02])),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()));

        var aliveWithoutAddr = await sut.PingAsync();
        aliveWithoutAddr.Should().BeTrue();
        sut.ReadCoreCallCount.Should().Be(0);

        sut.HeartbeatAddress = "D10";
        var aliveWithAddr = await sut.PingAsync();
        aliveWithAddr.Should().BeTrue();
        sut.ReadCoreCallCount.Should().Be(1);
    }

    [Fact]
    public async Task ReadAsync_WhenNegativeMaxRetriesConfigured_ShouldClampToZeroWithoutHanging()
    {
        var sut = new TestPlcClient(
            readCore: (_, _, _) => Task.FromResult(OperateResult<byte[]>.Success([0x01])),
            writeCore: (_, _, _) => Task.FromResult(OperateResult.Success()),
            connectCore: _ => Task.FromResult(false));
        sut.SetConnected(false);
        sut.ReconnectPolicy = new ReconnectPolicy
        {
            Enabled = true,
            MaxRetries = -5,
            RetryInterval = TimeSpan.Zero,
            MaxRetryInterval = TimeSpan.Zero
        };

        var result = await sut.ReadAsync("D0", 1);

        result.IsSuccess.Should().BeFalse();
        sut.ConnectCoreCallCount.Should().Be(1);
    }


    private static TimeSpan InvokeGetRetryDelay(PlcBaseClient client, int retry)
    {
        var method = typeof(PlcBaseClient).GetMethod("GetRetryDelay", BindingFlags.Instance | BindingFlags.NonPublic);
        method.Should().NotBeNull();
        return (TimeSpan)method!.Invoke(client, new object[] { retry })!;
    }
    private sealed class TestPlcClient : PlcBaseClient
    {
        private readonly Func<string, ushort, CancellationToken, Task<OperateResult<byte[]>>> _readCore;
        private readonly Func<string, byte[], CancellationToken, Task<OperateResult>> _writeCore;
        private readonly Func<CancellationToken, Task<bool>>? _pingCore;
        private readonly Func<CancellationToken, Task<bool>>? _connectCore;
        private bool _hasActiveConnection = true;
        private bool _isConnected = true;

        public TestPlcClient(
            Func<string, ushort, CancellationToken, Task<OperateResult<byte[]>>> readCore,
            Func<string, byte[], CancellationToken, Task<OperateResult>> writeCore,
            Func<CancellationToken, Task<bool>>? pingCore = null,
            Func<CancellationToken, Task<bool>>? connectCore = null)
        {
            _readCore = readCore;
            _writeCore = writeCore;
            _pingCore = pingCore;
            _connectCore = connectCore;
        }

        public int ConnectCoreCallCount { get; private set; }
        public int ReadCoreCallCount { get; private set; }
        public int WriteCoreCallCount { get; private set; }
        public int DisconnectCoreCallCount { get; private set; }

        public override int DefaultPort => 0;
        public override bool IsConnected => _isConnected;
        protected override bool UsesManagedTcpTransport => false;

        public void SetConnected(bool isConnected)
        {
            _isConnected = isConnected;
            _hasActiveConnection = isConnected;
        }

        protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
        {
            ConnectCoreCallCount++;
            if (_connectCore != null)
            {
                var ok = await _connectCore(ct);
                _isConnected = ok;
                _hasActiveConnection = ok;
                return ok;
            }

            _isConnected = true;
            _hasActiveConnection = true;
            return true;
        }

        protected override Task DisconnectCoreAsync()
        {
            _isConnected = false;
            _hasActiveConnection = false;
            DisconnectCoreCallCount++;
            return Task.CompletedTask;
        }

        protected override bool HasActiveConnectionResources()
        {
            return _hasActiveConnection;
        }

        protected override async Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct)
        {
            ReadCoreCallCount++;
            return await _readCore(address, length, ct);
        }

        protected override async Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct)
        {
            WriteCoreCallCount++;
            return await _writeCore(address, value, ct);
        }

        protected override Task<bool> PingCoreAsync(CancellationToken ct)
        {
            return _pingCore != null ? _pingCore(ct) : base.PingCoreAsync(ct);
        }
    }

    private sealed class LifecycleTestPlcClient : PlcBaseClient
    {
        public override int DefaultPort => 0;
        public int DisconnectCoreCallCount { get; private set; }
        public bool HasTcpClient => _tcpClient != null;
        public bool HasNetworkStream => _networkStream != null;

        public void AttachConnectedTransport(TcpClient clientSocket)
        {
            _tcpClient = clientSocket;
            _networkStream = clientSocket.GetStream();
            _lastCommunicationTime = DateTime.Now;
        }

        protected override Task<bool> ConnectCoreAsync(CancellationToken ct)
        {
            return Task.FromResult(true);
        }

        protected override Task DisconnectCoreAsync()
        {
            DisconnectCoreCallCount++;
            return Task.CompletedTask;
        }

        protected override Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct)
        {
            return Task.FromResult(OperateResult<byte[]>.Success(Array.Empty<byte>()));
        }

        protected override Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct)
        {
            return Task.FromResult(OperateResult.Success());
        }
    }
}
