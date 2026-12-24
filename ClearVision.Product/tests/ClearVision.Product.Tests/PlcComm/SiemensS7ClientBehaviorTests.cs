using System.Text;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Siemens;
using FluentAssertions;
using S7.Net;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
public class SiemensS7ClientBehaviorTests
{
    [Fact]
    public async Task ReadCoreAsync_WordAddress_ShouldRequestTwoBytesForSingleElement()
    {
        var sut = new TestableSiemensS7Client();
        sut.EnqueueReadResponse(0x12, 0x34);

        var result = await sut.ReadCorePublicAsync("MW0", 1);

        result.IsSuccess.Should().BeTrue();
        result.Content.Should().Equal(0x12, 0x34);
        sut.LastReadByteCount.Should().Be(2);
        sut.LastReadAddress.Should().NotBeNull();
        sut.LastReadAddress!.AreaType.Should().Be("M");
        sut.LastReadAddress.StartAddress.Should().Be(0);
    }

    [Fact]
    public async Task ReadCoreAsync_FloatAddress_ShouldRequestFourBytesPerElement()
    {
        var sut = new TestableSiemensS7Client();
        sut.EnqueueReadResponse(0x41, 0x48, 0x00, 0x00);

        var result = await sut.ReadCorePublicAsync("DB1.DBR0", 1);

        result.IsSuccess.Should().BeTrue();
        sut.LastReadByteCount.Should().Be(4);
        sut.LastReadAddress.Should().NotBeNull();
        sut.LastReadAddress!.AreaType.Should().Be("DB");
        sut.LastReadAddress.DbNumber.Should().Be(1);
    }

    [Fact]
    public async Task ReadCoreAsync_BitAddress_ShouldReadSingleBool()
    {
        var sut = new TestableSiemensS7Client();
        sut.EnqueueBoolResponse(true);

        var result = await sut.ReadCorePublicAsync("DB1.DBX10.3", 1);

        result.IsSuccess.Should().BeTrue();
        result.Content.Should().Equal(0x01);
        sut.LastReadBoolLength.Should().Be(1);
        sut.LastReadAddress.Should().NotBeNull();
        sut.LastReadAddress!.BitOffset.Should().Be(3);
    }

    [Fact]
    public async Task ReadCoreAsync_BitAddressWithMultiLength_ShouldReadBoolArray()
    {
        var sut = new TestableSiemensS7Client();
        sut.EnqueueBoolResponse(true, false);

        var result = await sut.ReadCorePublicAsync("M10.3", 2);

        result.IsSuccess.Should().BeTrue();
        result.Content.Should().Equal(0x01, 0x00);
        sut.LastReadBoolLength.Should().Be(2);
    }

    [Fact]
    public async Task WriteCoreAsync_BitAddress_ShouldWriteBool()
    {
        var sut = new TestableSiemensS7Client();

        var result = await sut.WriteCorePublicAsync("M10.3", new byte[] { 0x01 });

        result.IsSuccess.Should().BeTrue();
        sut.LastWriteBoolAddress.Should().Be("M10.3");
        sut.LastWriteBoolValue.Should().BeTrue();
    }

    [Fact]
    public async Task WriteCoreAsync_BitAddress_ShouldWriteFalseBool()
    {
        var sut = new TestableSiemensS7Client();

        var result = await sut.WriteCorePublicAsync("M10.3", new byte[] { 0x00 });

        result.IsSuccess.Should().BeTrue();
        sut.LastWriteBoolAddress.Should().Be("M10.3");
        sut.LastWriteBoolValue.Should().BeFalse();
    }

    [Fact]
    public async Task WriteCoreAsync_WordAddress_ShouldWriteRawBytes()
    {
        var sut = new TestableSiemensS7Client();

        var result = await sut.WriteCorePublicAsync("MW0", new byte[] { 0x12, 0x34 });

        result.IsSuccess.Should().BeTrue();
        sut.LastWriteBytesAddress.Should().Be("MW0");
        sut.LastWriteBytes.Should().Equal(0x12, 0x34);
    }

    [Fact]
    public async Task PingCoreAsync_WithoutHeartbeatAddress_ShouldNotBlindlyReadMw0_AndUseConfiguredAddressWhenSet()
    {
        var sut = new TestableSiemensS7Client();
        sut.SetConnectedForTest(true);

        var withoutAddress = await sut.PingCorePublicAsync();
        withoutAddress.Should().BeTrue();
        sut.LastReadAddress.Should().BeNull();

        sut.HeartbeatAddress = "MW0";
        sut.EnqueueReadResponse(0x12, 0x34);
        var withAddress = await sut.PingCorePublicAsync();
        withAddress.Should().BeTrue();
        sut.LastReadAddress.Should().NotBeNull();
        sut.LastReadAddress!.AreaType.Should().Be("M");
        sut.LastReadAddress.StartAddress.Should().Be(0);
        sut.LastReadByteCount.Should().Be(2);
    }

    [Fact]
    public async Task ReadTypedAsync_ShouldRequestExactByteCountWithoutDoubling()
    {
        var sut = new TestableSiemensS7Client();
        sut.SetConnectedForTest(true);
        sut.EnqueueReadResponse(0x41, 0x48, 0x00, 0x00); // 12.5f big-endian

        var floatResult = await sut.ReadAsync<float>("DB1.DBD0");
        floatResult.IsSuccess.Should().BeTrue(floatResult.Message);
        floatResult.Content.Should().Be(12.5f);
        sut.LastReadByteCount.Should().Be(4);

        sut.EnqueueReadResponse(0x12, 0x34);
        var shortResult = await sut.ReadAsync<short>("DB1.DBB0");
        shortResult.IsSuccess.Should().BeTrue(shortResult.Message);
        shortResult.Content.Should().Be(0x1234);
        sut.LastReadByteCount.Should().Be(2);
    }

    [Fact]
    public async Task ReadAndWriteStringAsync_ShouldProtectS7StringHeaderAndSupportLongStrings()
    {
        var sut = new TestableSiemensS7Client();
        sut.SetConnectedForTest(true);

        // 1. 写入时先读 2B 头 (MaxLen=32, CurLen=5)，保留 MaxLen=32 并写出 [32, 3, 'O', 'K', '1']
        sut.EnqueueReadResponse(32, 5);
        var writeResult = await sut.WriteStringAsync("DB1.DBB10", "OK1");
        writeResult.IsSuccess.Should().BeTrue(writeResult.Message);
        sut.LastWriteBytes.Should().Equal(32, 3, (byte)'O', (byte)'K', (byte)'1');

        // 2. 写入超出 PLC 已声明 MaxLen=4 时必须中止保护内存
        sut.EnqueueReadResponse(4, 2);
        var overflowWrite = await sut.WriteStringAsync("DB1.DBB10", "TOOLONG");
        overflowWrite.IsSuccess.Should().BeFalse();
        overflowWrite.Message.Should().Contain("最大容量");

        // 3. 长字符串读取（40 字符，读 2 + 40 = 42 字节）
        const string longText = "CLEARVISION_SN_20261224_BATCH001_PASS_01";
        var s7Payload = SiemensS7Client.EncodeS7String(longText, 64);
        var padded = new byte[42];
        Array.Copy(s7Payload, padded, s7Payload.Length);
        sut.EnqueueReadResponse(padded);

        var readResult = await sut.ReadStringAsync("DB1.DBB10", 40);
        readResult.IsSuccess.Should().BeTrue(readResult.Message);
        readResult.Content.Should().Be(longText);
        sut.LastReadByteCount.Should().Be(42);
    }

    [Fact]
    public async Task BaseReadBoolProtocol_ShouldRejectNonBitAddressAndOutOfBoundsBitRange()
    {
        var sut = new BaseBoolTestS7Client();
        sut.SetConnectedForTest(true);

        var nonBitSingle = await sut.CallBaseReadBoolAsync("DB1.DBW0");
        nonBitSingle.IsSuccess.Should().BeFalse();
        nonBitSingle.Message.Should().Contain("位地址");

        var nonBitMulti = await sut.CallBaseReadBoolArrayAsync("MW10", 4);
        nonBitMulti.IsSuccess.Should().BeFalse();
        nonBitMulti.Message.Should().Contain("位地址");

        var nonBitWrite = await sut.CallBaseWriteBoolAsync("DB1.DBW0", true);
        nonBitWrite.IsSuccess.Should().BeFalse();
        nonBitWrite.Message.Should().Contain("位地址");

        var outOfBounds = await sut.CallBaseReadBoolArrayAsync("DB1.DBX65535.6", 4);
        outOfBounds.IsSuccess.Should().BeFalse();
        outOfBounds.Message.Should().Contain("65535");
    }

    [Fact]
    public async Task ReadCoreAsync_WhenByteCountOverflows_ShouldFailGracefullyWithoutThrowing()
    {
        var sut = new TestableSiemensS7Client();

        var overflowResult = await sut.ReadCorePublicAsync("DB1.DBW0", 40000);

        overflowResult.IsSuccess.Should().BeFalse();
        overflowResult.Message.Should().Contain("溢出");
    }

    [Fact]
    public async Task TypedAccess_ShouldRejectMismatchedBitAndWordAreas()
    {
        var sut = new TestableSiemensS7Client();
        sut.SetConnectedForTest(true);

        var writeShortToBit = await sut.WriteAsync<short>("DB1.DBX0.0", 1);
        writeShortToBit.IsSuccess.Should().BeFalse();

        var writeBoolToWord = await sut.WriteAsync<bool>("DB1.DBW0", true);
        writeBoolToWord.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void IsTransportError_ShouldIncludeWrongNumberReceivedBytes()
    {
        var ex = new PlcException(ErrorCode.WrongNumberReceivedBytes, "short read");
        SiemensS7Client.IsTransportError(ex).Should().BeTrue();
    }

    private sealed class BaseBoolTestS7Client : SiemensS7Client
    {
        private bool _connected;

        public BaseBoolTestS7Client() : base("127.0.0.1")
        {
        }

        public override bool IsConnected => _connected || base.IsConnected;
        public void SetConnectedForTest(bool connected) => _connected = connected;

        public Task<OperateResult<bool>> CallBaseReadBoolAsync(string address) =>
            base.ReadBoolProtocolAsync(address, CancellationToken.None);

        public Task<OperateResult<bool[]>> CallBaseReadBoolArrayAsync(string address, ushort length) =>
            base.ReadBoolProtocolAsync(address, length, CancellationToken.None);

        public Task<OperateResult> CallBaseWriteBoolAsync(string address, bool value) =>
            base.WriteBoolProtocolAsync(address, value, CancellationToken.None);
    }

    private sealed class TestableSiemensS7Client : SiemensS7Client
    {
        private readonly Queue<byte[]?> _readResponses = new();
        private readonly Queue<bool[]> _boolResponses = new();
        private readonly S7AddressParser _parser = new();
        private bool _connectedForTest;

        public TestableSiemensS7Client()
            : base("127.0.0.1")
        {
        }

        public override bool IsConnected => _connectedForTest || base.IsConnected;

        public void SetConnectedForTest(bool connected) => _connectedForTest = connected;

        public PlcAddress? LastReadAddress { get; private set; }
        public int LastReadByteCount { get; private set; }
        public ushort LastReadBoolLength { get; private set; }
        public string? LastWriteBoolAddress { get; private set; }
        public bool? LastWriteBoolValue { get; private set; }
        public string? LastWriteBytesAddress { get; private set; }
        public byte[]? LastWriteBytes { get; private set; }

        public void EnqueueReadResponse(params byte[] data)
        {
            _readResponses.Enqueue(data);
        }

        public void EnqueueBoolResponse(params bool[] data)
        {
            _boolResponses.Enqueue(data);
        }

        public Task<OperateResult<byte[]>> ReadCorePublicAsync(string address, ushort length)
        {
            return ReadCoreAsync(address, length, CancellationToken.None);
        }

        public Task<OperateResult> WriteCorePublicAsync(string address, byte[] value)
        {
            return WriteCoreAsync(address, value, CancellationToken.None);
        }

        public Task<bool> PingCorePublicAsync()
        {
            return PingCoreAsync(CancellationToken.None);
        }

        protected override Task<OperateResult<byte[]>> ReadBytesProtocolAsync(
            string address,
            ushort byteCount,
            CancellationToken ct)
        {
            LastReadAddress = _parser.Parse(address).Content;
            LastReadByteCount = byteCount;
            var payload = _readResponses.Count > 0 ? _readResponses.Dequeue() : Array.Empty<byte>();
            return Task.FromResult(OperateResult<byte[]>.Success(payload ?? Array.Empty<byte>()));
        }

        protected override Task<OperateResult<bool>> ReadBoolProtocolAsync(string address, CancellationToken ct)
        {
            LastReadAddress = _parser.Parse(address).Content;
            LastReadBoolLength = 1;
            var payload = _boolResponses.Count > 0 ? _boolResponses.Dequeue() : new[] { true };
            return Task.FromResult(OperateResult<bool>.Success(payload[0]));
        }

        protected override Task<OperateResult<bool[]>> ReadBoolProtocolAsync(
            string address,
            ushort length,
            CancellationToken ct)
        {
            LastReadAddress = _parser.Parse(address).Content;
            LastReadBoolLength = length;
            var payload = _boolResponses.Count > 0
                ? _boolResponses.Dequeue()
                : Enumerable.Repeat(true, length).ToArray();
            return Task.FromResult(OperateResult<bool[]>.Success(payload));
        }

        protected override Task<OperateResult> WriteBoolProtocolAsync(string address, bool value, CancellationToken ct)
        {
            LastWriteBoolAddress = address;
            LastWriteBoolValue = value;
            return Task.FromResult(OperateResult.Success());
        }

        protected override Task<OperateResult> WriteBytesProtocolAsync(string address, byte[] value, CancellationToken ct)
        {
            LastWriteBytesAddress = address;
            LastWriteBytes = value.ToArray();
            return Task.FromResult(OperateResult.Success());
        }
    }
}
