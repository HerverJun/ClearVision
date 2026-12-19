using System.Text;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Siemens;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
public sealed class PlcCommAuditRegressionTests
{
    [Fact]
    public async Task ReadAsyncBool_OnMultiByteWordBuffer_ShouldCheckAllBytes()
    {
        using var client = new StubPlcClient
        {
            ReadHandler = (_, _) => Task.FromResult(OperateResult<byte[]>.Success([0x00, 0x01]))
        };
        await client.ConnectAsync();

        var result = await client.ReadAsync<bool>("DB1.DBW0");

        result.IsSuccess.Should().BeTrue();
        result.Content.Should().BeTrue();
    }

    [Fact]
    public async Task WriteStringAsync_ByteOrientedProtocol_ShouldNotPadOddAsciiLength()
    {
        byte[]? captured = null;
        using var client = new StubPlcClient
        {
            WriteHandler = (_, data) =>
            {
                captured = data;
                return Task.FromResult(OperateResult.Success());
            }
        };
        await client.ConnectAsync();

        var emptyResult = await client.WriteStringAsync("DB1.DBB0", string.Empty);
        emptyResult.IsSuccess.Should().BeFalse();

        var oddResult = await client.WriteStringAsync("DB1.DBB0", "ABC");
        oddResult.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Length.Should().Be(3);
        Encoding.ASCII.GetString(captured).Should().Be("ABC");
    }

    [Fact]
    public async Task WriteStringAsync_WordOrientedProtocol_ShouldPadOddAsciiLength()
    {
        byte[]? captured = null;
        using var client = new StubPlcClient
        {
            WordAlignedStringWrite = true,
            WriteHandler = (_, data) =>
            {
                captured = data;
                return Task.FromResult(OperateResult.Success());
            }
        };
        await client.ConnectAsync();

        var oddResult = await client.WriteStringAsync("D100", "ABC");
        oddResult.IsSuccess.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Length.Should().Be(4);
        Encoding.ASCII.GetString(captured, 0, 3).Should().Be("ABC");
        captured[3].Should().Be(0);
    }

    [Fact]
    public async Task SiemensS7Client_WriteStringAsync_ShouldPreserveExactOddByteLength()
    {
        using var client = new RecordingS7Client();
        await client.ConnectAsync();

        var result = await client.WriteStringAsync("DB1.DBB0", "ABC");

        result.IsSuccess.Should().BeTrue();
        client.LastWrittenBytes.Should().NotBeNull();
        client.LastWrittenBytes!.Length.Should().Be(3);
        Encoding.ASCII.GetString(client.LastWrittenBytes).Should().Be("ABC");
    }

    [Fact]
    public async Task SiemensS7Client_MultiBitWritePastMaxAddress_ShouldFailBeforeWritingAnyBit()
    {
        using var client = new RecordingS7Client();
        await client.ConnectAsync();

        var result = await client.WriteAsync("DB1.DBX65535.6", new byte[] { 1, 1, 1, 1 });

        result.IsSuccess.Should().BeFalse();
        client.WrittenBitAddresses.Should().BeEmpty();
    }

    [Fact]
    public async Task ConnectAsync_WhenDisposedConcurrently_ShouldDisconnectInsteadOfLeaking()
    {
        var enteredConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = new StubPlcClient
        {
            ConnectGate = async () =>
            {
                enteredConnect.TrySetResult();
                await releaseConnect.Task;
            }
        };

        var connectTask = Task.Run(() => client.ConnectAsync());
        await enteredConnect.Task;

        client.Dispose();
        releaseConnect.TrySetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => connectTask);
        client.DisconnectCount.Should().BeGreaterThanOrEqualTo(1);
    }

    private sealed class StubPlcClient : PlcBaseClient
    {
        public StubPlcClient() : base(NullLogger.Instance)
        {
            ByteTransform = BigEndianTransform.Instance;
        }

        public override int DefaultPort => 502;
        protected override bool UsesManagedTcpTransport => false;
        public bool WordAlignedStringWrite { get; init; }
        protected override bool RequiresWordAlignedStringWrite(string address) => WordAlignedStringWrite;
        private bool _connected;
        public override bool IsConnected => _connected;
        public int DisconnectCount { get; private set; }
        public Func<Task>? ConnectGate { get; init; }
        public Func<string, ushort, Task<OperateResult<byte[]>>>? ReadHandler { get; init; }
        public Func<string, byte[], Task<OperateResult>>? WriteHandler { get; init; }

        protected override async Task<bool> ConnectCoreAsync(CancellationToken ct)
        {
            if (ConnectGate != null)
            {
                await ConnectGate();
            }

            _connected = true;
            return true;
        }

        protected override Task DisconnectCoreAsync()
        {
            _connected = false;
            DisconnectCount++;
            return Task.CompletedTask;
        }

        protected override Task<OperateResult<byte[]>> ReadCoreAsync(string address, ushort length, CancellationToken ct) =>
            ReadHandler != null
                ? ReadHandler(address, length)
                : Task.FromResult(OperateResult<byte[]>.Success(Array.Empty<byte>()));

        protected override Task<OperateResult> WriteCoreAsync(string address, byte[] value, CancellationToken ct) =>
            WriteHandler != null
                ? WriteHandler(address, value)
                : Task.FromResult(OperateResult.Success());
    }

    private sealed class RecordingS7Client : SiemensS7Client
    {
        public RecordingS7Client() : base("127.0.0.1", SiemensCpuType.S71200, 0, 1, NullLogger.Instance)
        {
        }

        public List<string> WrittenBitAddresses { get; } = [];
        public byte[]? LastWrittenBytes { get; private set; }

        protected override Task<bool> ConnectCoreAsync(CancellationToken ct) => Task.FromResult(true);

        protected override Task DisconnectCoreAsync() => Task.CompletedTask;

        public override bool IsConnected => true;

        protected override Task<OperateResult> WriteBoolProtocolAsync(string address, bool value, CancellationToken ct)
        {
            WrittenBitAddresses.Add(address);
            return Task.FromResult(OperateResult.Success());
        }

        protected override Task<OperateResult> WriteBytesProtocolAsync(string address, byte[] value, CancellationToken ct)
        {
            LastWrittenBytes = value;
            return Task.FromResult(OperateResult.Success());
        }
    }
}
