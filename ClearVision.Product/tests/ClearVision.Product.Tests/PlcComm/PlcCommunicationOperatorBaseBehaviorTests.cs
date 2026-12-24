using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
[Collection("PLC Operator Integration")]
public class PlcCommunicationOperatorBaseBehaviorTests
{
    [Fact]
    public void GetReadElementCount_ShouldAlwaysReturnSingleElement()
    {
        var sut = new TestPlcOperator();

        sut.GetReadElementCountPublic("BOOL").Should().Be(1);
        sut.GetReadElementCountPublic("WORD").Should().Be(1);
        sut.GetReadElementCountPublic("DWORD").Should().Be(1);
        sut.GetReadElementCountPublic("FLOAT").Should().Be(1);
    }

    [Fact]
    public void ConvertBytesToValue_BigEndianClient_ShouldDecodeBoolBooleanWordDwordAndFloat()
    {
        var sut = new TestPlcOperator();
        var client = new TestPlcClient(BigEndianTransform.Instance);

        sut.ConvertBytesToValuePublic(client, new byte[] { 0x01 }, "BOOL").Should().Be(true);
        sut.ConvertBytesToValuePublic(client, new byte[] { 0x01 }, "Boolean").Should().Be(true);
        sut.ConvertBytesToValuePublic(client, new byte[] { 0x00 }, "Boolean").Should().Be(false);
        sut.ConvertBytesToValuePublic(client, new byte[] { 0x12, 0x34 }, "WORD").Should().Be((ushort)0x1234);
        sut.ConvertBytesToValuePublic(client, new byte[] { 0x12, 0x34, 0x56, 0x78 }, "DWORD").Should().Be(0x12345678u);
        ((float)sut.ConvertBytesToValuePublic(client, BigEndianTransform.Instance.GetBytes(12.5f), "FLOAT")).Should().BeApproximately(12.5f, 0.001f);
    }

    [Fact]
    public void ConvertBytesToValue_LittleEndianClient_ShouldDecodeBoolWordDwordFloatAndMultiElementArrays()
    {
        var sut = new TestPlcOperator();
        var client = new TestPlcClient(LittleEndianTransform.Instance);

        sut.ConvertBytesToValuePublic(client, new byte[] { 0x01 }, "BOOL").Should().Be(true);
        sut.ConvertBytesToValuePublic(client, new byte[] { 0x34, 0x12 }, "WORD").Should().Be((ushort)0x1234);
        sut.ConvertBytesToValuePublic(client, new byte[] { 0x78, 0x56, 0x34, 0x12 }, "DWORD").Should().Be(0x12345678u);
        ((float)sut.ConvertBytesToValuePublic(client, LittleEndianTransform.Instance.GetBytes(12.5f), "FLOAT")).Should().BeApproximately(12.5f, 0.001f);

        // 多元素数组解码（P0-16）
        var words = sut.ConvertBytesToValuePublic(client, [0x01, 0x00, 0x02, 0x00, 0x03, 0x00], "Word", elementCount: 3);
        words.Should().BeOfType<ushort[]>().Which.Should().Equal((ushort)1, (ushort)2, (ushort)3);

        var bools = sut.ConvertBytesToValuePublic(client, [0x01, 0x00, 0x01], "Boolean", elementCount: 3, boolByteStride: 1);
        bools.Should().BeOfType<bool[]>().Which.Should().Equal(true, false, true);
    }

    [Fact]
    public void ConvertValueToBytes_ShouldEncodeProtocolTypesAndUnwrapJsonScalars()
    {
        var sut = new TestPlcOperator();
        var bigEndianClient = new TestPlcClient(BigEndianTransform.Instance);
        var littleEndianClient = new TestPlcClient(LittleEndianTransform.Instance);

        sut.ConvertValueToBytesPublic(bigEndianClient, true, "Boolean").Should().Equal(0x01);
        sut.ConvertValueToBytesPublic(bigEndianClient, JsonValue.Create(true)!, "Boolean").Should().Equal(0x01);
        sut.ConvertValueToBytesPublic(bigEndianClient, (ushort)0x1234, "WORD").Should().Equal(0x12, 0x34);
        sut.ConvertValueToBytesPublic(bigEndianClient, 0x12345678u, "DWORD").Should().Equal(0x12, 0x34, 0x56, 0x78);
        sut.ConvertValueToBytesPublic(bigEndianClient, 12.5f, "FLOAT").Should().Equal(BigEndianTransform.Instance.GetBytes(12.5f));

        sut.ConvertValueToBytesPublic(littleEndianClient, JsonValue.Create(0x1234)!, "WORD").Should().Equal(0x34, 0x12);
        using var jsonDoc = JsonDocument.Parse("12.5");
        sut.ConvertValueToBytesPublic(littleEndianClient, jsonDoc.RootElement, "FLOAT")
            .Should().Equal(LittleEndianTransform.Instance.GetBytes(12.5f));
    }

    [Theory]
    [InlineData("Float", "NaN")]
    [InlineData("Float", "Infinity")]
    [InlineData("Float", "-Infinity")]
    [InlineData("Double", "NaN")]
    [InlineData("Double", "Infinity")]
    [InlineData("Double", "-Infinity")]
    public void ConvertValueToBytes_WithNonFiniteFloatOrDouble_ShouldReject(string dataType, string textValue)
    {
        var sut = new TestPlcOperator();
        var client = new TestPlcClient(BigEndianTransform.Instance);

        var actText = () => sut.ConvertValueToBytesPublic(client, textValue, dataType);
        actText.Should().Throw<ArgumentOutOfRangeException>();

        var nanNode = JsonValue.Create(double.NaN)!;
        var actJson = () => sut.ConvertValueToBytesPublic(client, nanNode, dataType);
        actJson.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("Byte")]
    [InlineData("Word")]
    [InlineData("Int16")]
    [InlineData("DWord")]
    [InlineData("Int32")]
    [InlineData("Float")]
    [InlineData("LWord")]
    [InlineData("Int64")]
    [InlineData("Double")]
    public void ConvertValueToBytes_WithBooleanForNumericRegister_ShouldReject(string numericDataType)
    {
        var sut = new TestPlcOperator();
        var client = new TestPlcClient(BigEndianTransform.Instance);

        var actBool = () => sut.ConvertValueToBytesPublic(client, true, numericDataType);
        actBool.Should().Throw<ArgumentException>();

        var actJsonBool = () => sut.ConvertValueToBytesPublic(client, JsonValue.Create(false)!, numericDataType);
        actJsonBool.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ConvertValueToBytes_WithThousandsSeparatorString_ShouldReject()
    {
        var sut = new TestPlcOperator();
        var client = new TestPlcClient(BigEndianTransform.Instance);

        var act = () => sut.ConvertValueToBytesPublic(client, "1,000", "Int32");
        act.Should().Throw<FormatException>();
    }

    private sealed class TestPlcOperator : PlcCommunicationOperatorBase
    {
        public TestPlcOperator()
            : base(NullLogger.Instance)
        {
        }

        public override OperatorType OperatorType => OperatorType.SiemensS7Communication;

        public ushort GetReadElementCountPublic(string dataType) => GetReadElementCount(dataType);

        public object ConvertBytesToValuePublic(
            IPlcClient client,
            byte[] data,
            string dataType,
            int elementCount = 1,
            int boolByteStride = 1) =>
            ConvertBytesToValue(client, data, dataType, elementCount, boolByteStride);

        public byte[] ConvertValueToBytesPublic(IPlcClient client, object value, string dataType) =>
            ConvertValueToBytes(client, value, dataType);

        protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
    }

    private sealed class TestPlcClient : IPlcClient
    {
        public TestPlcClient(IByteTransform byteTransform)
        {
            ByteTransform = byteTransform;
        }

        public string IpAddress => "127.0.0.1";
        public int Port => 0;
        public bool IsConnected => true;
        public int ConnectTimeout { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public string? HeartbeatAddress { get; set; }
        public ReconnectPolicy ReconnectPolicy { get; set; } = new();
        public IByteTransform ByteTransform { get; set; }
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
        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);
        public void Dispose() { }
    }
}
