using System.Diagnostics;
using System.IO.Ports;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public class SerialCommunicationOperatorTests
{
    private readonly SerialCommunicationOperator _operator;

    static SerialCommunicationOperatorTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public SerialCommunicationOperatorTests()
    {
        _operator = new SerialCommunicationOperator(Substitute.For<ILogger<SerialCommunicationOperator>>());
    }

    [Fact]
    public void OperatorType_ShouldBeSerialCommunication()
    {
        _operator.OperatorType.Should().Be(OperatorType.SerialCommunication);
    }

    [Fact]
    public void Metadata_ShouldExposeTenCleanParams_ThreeOutputPorts_NoGhostParams_AndVersion2()
    {
        var type = typeof(SerialCommunicationOperator);
        var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
        meta.Should().NotBeNull();
        meta!.Version.Should().Be("2.0.0");

        var paramNames = type.GetCustomAttributes<OperatorParamAttribute>(inherit: false)
            .Select(a => a.Name)
            .ToArray();
        paramNames.Should().Equal(
            "ProfileId",
            "Operation",
            "SendData",
            "DataFormat",
            "Encoding",
            "LineEnding",
            "FrameDelimiter",
            "TimeoutMs",
            "ResponseWaitMs",
            "InterCharacterTimeoutMs");
        paramNames.Should().NotContain(["PortName", "BaudRate", "DataBits", "StopBits", "Parity"]);

        var outputPorts = type.GetCustomAttributes<OutputPortAttribute>(inherit: false)
            .Select(a => (a.Name, a.DataType))
            .ToArray();
        outputPorts.Should().Equal(
            ("Response", PortDataType.String),
            ("IsSuccess", PortDataType.Boolean),
            ("BytesReceived", PortDataType.Integer));

        var rules = type.GetCustomAttributes<OperatorParameterRuleAttribute>(inherit: false)
            .ToDictionary(r => r.Parameter, StringComparer.Ordinal);
        rules["ProfileId"].RequiredPolicy.Should().Be(OperatorParameterRequiredPolicy.Required);
        rules["ProfileId"].ResourceKind.Should().Be(OperatorResourceKind.SerialProfile);
        rules["ProfileId"].ReasonCode.Should().Be("SERIAL_PROFILE_REQUIRED");
        rules["SendData"].DisabledWhenAll.Should().Equal("Operation==ReceiveOnly");
        rules["Encoding"].DisabledWhenAll.Should().Equal("DataFormat==Hex");
        rules["LineEnding"].DisabledWhenAny.Should().BeEquivalentTo("Operation==ReceiveOnly", "DataFormat==Hex");
        rules["FrameDelimiter"].DisabledWhenAll.Should().Equal("Operation==SendOnly");
        rules["ResponseWaitMs"].DisabledWhenAll.Should().Equal("Operation==SendOnly");
        rules["InterCharacterTimeoutMs"].DisabledWhenAll.Should().Equal("Operation==SendOnly");
    }

    [Theory]
    [InlineData("PortName", "COM1")]
    [InlineData("portname", "COM2")]
    [InlineData("BaudRate", "9600")]
    [InlineData("DataBits", 8)]
    [InlineData("StopBits", "One")]
    [InlineData("Parity", "None")]
    public async Task RawConnectionParameters_ShouldBeRejectedInValidationAndExecuteWithoutOpeningPort(
        string paramName,
        object paramValue)
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator((paramName, paramValue), ("SendData", "PING"));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(SerialCommunicationOperator.ForbiddenRawConnectionParamCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(SerialCommunicationOperator.ForbiddenRawConnectionParamCode);
        fakeConnection.OpenCalls.Should().Be(0);
        fakeConnection.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithRejectedProfile_ShouldFailBeforeCreatingOrOpeningPort()
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveSerial(Arg.Any<string>()).Returns(
            ExecutionResourceProfileResolution<ResolvedSerialExecutionResource>.Reject(
                "RESOURCE_SERIAL_PROFILE_NOT_FOUND",
                "The requested server serial profile does not exist."));
        var connectionFactoryCalls = 0;
        var sut = new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            resolver,
            _ =>
            {
                connectionFactoryCalls++;
                return new FakeSerialPortConnection([]);
            });
        var op = CreateOperator(("SendData", "PING"));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("RESOURCE_SERIAL_PROFILE_NOT_FOUND");
        connectionFactoryCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithMissingProfileId_ShouldFailWithProfileRequired()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("ProfileId", ""));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(SerialCommunicationOperator.ProfileRequiredCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(SerialCommunicationOperator.ProfileRequiredCode);
        fakeConnection.OpenCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_SendAndReceive_ShouldReturnExactDeclaredOutputsAndServerResolvedSettings()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        SerialCommunicationOperator.SerialPortConnectionSettings? dispatchedSettings = null;
        var resolver = CreateSerialResolver(
            portName: "COM_SERVER_37",
            baudRate: 115200,
            dataBits: 7,
            stopBits: "Two",
            parity: "Even");
        var sut = new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            resolver,
            settings =>
            {
                dispatchedSettings = settings;
                return fakeConnection;
            });
        var op = CreateOperator(
            ("Operation", "SendAndReceive"),
            ("SendData", "PING"),
            ("Encoding", "ASCII"),
            ("ResponseWaitMs", 200),
            ("InterCharacterTimeoutMs", 0));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        fakeConnection.Opened.Should().BeTrue();
        Encoding.ASCII.GetString(fakeConnection.WrittenBytes.ToArray()).Should().Be("PING");
        dispatchedSettings.Should().NotBeNull();
        dispatchedSettings!.Value.PortName.Should().Be("COM_SERVER_37");
        dispatchedSettings.Value.BaudRate.Should().Be(115200);
        dispatchedSettings.Value.DataBits.Should().Be(7);
        dispatchedSettings.Value.StopBits.Should().Be(StopBits.Two);
        dispatchedSettings.Value.Parity.Should().Be(Parity.Even);
        result.OutputData!.Keys.Should().BeEquivalentTo(new[] { "Response", "IsSuccess", "BytesReceived" });
        result.OutputData["Response"].Should().Be("OK");
        result.OutputData["IsSuccess"].Should().Be(true);
        result.OutputData["BytesReceived"].Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_SendOnly_ShouldWriteWithoutReadingAndReturnEmptyResponse()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("SHOULD_NOT_READ"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("Operation", "SendOnly"),
            ("SendData", "TRIGGER"),
            ("LineEnding", "CRLF"));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        fakeConnection.WriteCalls.Should().Be(1);
        fakeConnection.ReadCalls.Should().Be(0);
        Encoding.UTF8.GetString(fakeConnection.WrittenBytes.ToArray()).Should().Be("TRIGGER\r\n");
        result.OutputData!.Keys.Should().BeEquivalentTo(new[] { "Response", "IsSuccess", "BytesReceived" });
        result.OutputData["Response"].Should().Be(string.Empty);
        result.OutputData["IsSuccess"].Should().Be(true);
        result.OutputData["BytesReceived"].Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_ReceiveOnly_ShouldReadWithoutWritingOrDiscardingBuffer()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("BARCODE-99\r\n"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("Operation", "ReceiveOnly"),
            ("SendData", "MUST_BE_IGNORED"),
            ("FrameDelimiter", "\\r\\n"),
            ("ResponseWaitMs", 200));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        fakeConnection.WriteCalls.Should().Be(0);
        fakeConnection.DiscardInBufferCalls.Should().Be(0);
        fakeConnection.WrittenBytes.Should().BeEmpty();
        result.OutputData!["Response"].Should().Be("BARCODE-99\r\n");
        result.OutputData["IsSuccess"].Should().Be(true);
        result.OutputData["BytesReceived"].Should().Be(12);
    }

    [Theory]
    [InlineData("SendAndReceive")]
    [InlineData("ReceiveOnly")]
    public async Task ExecuteAsync_WhenNoResponseBytesReceived_ShouldReturnFailure(string operation)
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("Operation", operation),
            ("SendData", "PING"),
            ("TimeoutMs", 200),
            ("ResponseWaitMs", 60));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("串口等待响应超时，未收到数据");
    }

    [Theory]
    [InlineData("one", "none", StopBits.One, Parity.None)]
    [InlineData("onepointfive", "odd", StopBits.OnePointFive, Parity.Odd)]
    [InlineData("TWO", "EVEN", StopBits.Two, Parity.Even)]
    public async Task LowercaseAndMixedCaseStopBitsAndParity_ShouldValidateAndDispatchCorrectly(
        string stopBits,
        string parity,
        StopBits expectedStopBits,
        Parity expectedParity)
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        SerialCommunicationOperator.SerialPortConnectionSettings? dispatched = null;
        var sut = new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            CreateSerialResolver("COM5", 9600, 8, stopBits, parity),
            settings =>
            {
                dispatched = settings;
                return fakeConnection;
            });
        var op = CreateOperator(("Operation", "SendOnly"), ("SendData", "A"));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        dispatched.Should().NotBeNull();
        dispatched!.Value.StopBits.Should().Be(expectedStopBits);
        dispatched.Value.Parity.Should().Be(expectedParity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("One ")]
    [InlineData("1")]
    [InlineData("Zero")]
    public async Task InvalidStopBits_ShouldFailValidationAndExecuteWithoutOpeningPort(string stopBits)
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection, stopBits: stopBits);
        var op = CreateOperator(("SendData", "PING"));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(SerialCommunicationOperator.InvalidStopBitsCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(SerialCommunicationOperator.InvalidStopBitsCode);
        fakeConnection.OpenCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Even ")]
    [InlineData("2")]
    [InlineData("Mark")]
    public async Task InvalidParity_ShouldFailValidationAndExecuteWithoutOpeningPort(string parity)
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection, parity: parity);
        var op = CreateOperator(("SendData", "PING"));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(SerialCommunicationOperator.InvalidParityCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(SerialCommunicationOperator.InvalidParityCode);
        fakeConnection.OpenCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("TimeoutMs", -100, SerialCommunicationOperator.InvalidTimeoutCode)]
    [InlineData("TimeoutMs", 99, SerialCommunicationOperator.InvalidTimeoutCode)]
    [InlineData("TimeoutMs", 60001, SerialCommunicationOperator.InvalidTimeoutCode)]
    [InlineData("TimeoutMs", "abc", SerialCommunicationOperator.InvalidTimeoutCode)]
    [InlineData("TimeoutMs", 3000.5, SerialCommunicationOperator.InvalidTimeoutCode)]
    [InlineData("ResponseWaitMs", -1, SerialCommunicationOperator.InvalidResponseWaitCode)]
    [InlineData("ResponseWaitMs", 49, SerialCommunicationOperator.InvalidResponseWaitCode)]
    [InlineData("ResponseWaitMs", 60001, SerialCommunicationOperator.InvalidResponseWaitCode)]
    [InlineData("InterCharacterTimeoutMs", -1, SerialCommunicationOperator.InvalidInterCharTimeoutCode)]
    [InlineData("InterCharacterTimeoutMs", 5001, SerialCommunicationOperator.InvalidInterCharTimeoutCode)]
    public async Task OutOfRangeOrNonIntegerTimingParameters_ShouldBeRejectedWithoutClampingOrThrowing(
        string paramName,
        object invalidValue,
        string expectedErrorCode)
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator((paramName, invalidValue), ("SendData", "PING"));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(expectedErrorCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(expectedErrorCode);
        fakeConnection.OpenCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLineEndingCrlfAndControlEscapes_ShouldDecodeBackslashAndAppendCrlf()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("ACK"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("SendData", "CMD\\tA\\\\nB\\r"),
            ("LineEnding", "CRLF"),
            ("Encoding", "ASCII"),
            ("InterCharacterTimeoutMs", 0));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Encoding.ASCII.GetString(fakeConnection.WrittenBytes.ToArray()).Should().Be("CMD\tA\\nB\r\r\n");
    }

    [Fact]
    public async Task ExecuteAsync_WithGbkEncoding_ShouldEncodeRequestAndDecodeResponseInCodePage936()
    {
        var gbk = Encoding.GetEncoding(936);
        var expectedRequest = "开始检测";
        var expectedResponse = "合格状态";
        var fakeConnection = new FakeSerialPortConnection(gbk.GetBytes(expectedResponse));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("DataFormat", "Text"),
            ("Encoding", "GBK"),
            ("SendData", expectedRequest),
            ("InterCharacterTimeoutMs", 0));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        fakeConnection.WrittenBytes.Should().Equal(gbk.GetBytes(expectedRequest));
        result.OutputData!["Response"].Should().Be(expectedResponse);
        result.OutputData["BytesReceived"].Should().Be(gbk.GetByteCount(expectedResponse));
    }

    [Theory]
    [InlineData("Hex", "0AFF", new byte[] { 0x0A, 0xFF })]
    [InlineData("hex", "0A FF", new byte[] { 0x0A, 0xFF })]
    [InlineData("HEX", "0A-FF\r\n\t01", new byte[] { 0x0A, 0xFF, 0x01 })]
    [InlineData("hex", "00 7f-A5", new byte[] { 0x00, 0x7F, 0xA5 })]
    public async Task HexDataFormat_CaseInsensitive_ShouldParseSeparatorsAndOutputCompactUppercaseHex(
        string dataFormat,
        string payload,
        byte[] expectedBytes)
    {
        var fakeConnection = new FakeSerialPortConnection([0x01, 0xA0, 0xFF]);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("DataFormat", dataFormat),
            ("SendData", payload),
            ("LineEnding", "CRLF"),
            ("InterCharacterTimeoutMs", 0));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        fakeConnection.WrittenBytes.Should().Equal(expectedBytes);
        result.OutputData!["Response"].Should().Be("01A0FF");
        result.OutputData["BytesReceived"].Should().Be(3);
    }

    [Theory]
    [InlineData("Hex", "0")]
    [InlineData("hex", "ABC")]
    [InlineData("hex", "0G")]
    [InlineData("Hex", "0x01")]
    [InlineData("HEX", "01:02")]
    [InlineData("hex", "01 ZZ")]
    public async Task InvalidHexPayload_IncludingLowercaseHexFormat_ShouldFailValidationAndExecuteWithoutOpening(
        string dataFormat,
        string payload)
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("DataFormat", dataFormat), ("SendData", payload));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(SerialCommunicationOperator.InvalidHexCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(SerialCommunicationOperator.InvalidHexCode);
        fakeConnection.OpenCalls.Should().Be(0);
        fakeConnection.WriteCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("HEX")]
    [InlineData("UTF8 ")]
    [InlineData("Binary")]
    public async Task InvalidEncoding_InTextFormat_ShouldFailValidationAndExecuteWithoutOpeningPort(string encoding)
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("DataFormat", "Text"), ("Encoding", encoding), ("SendData", "PING"));

        var validation = sut.ValidateParameters(op);
        var result = await sut.ExecuteAsync(op);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(SerialCommunicationOperator.InvalidEncodingCode);
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith(SerialCommunicationOperator.InvalidEncodingCode);
        fakeConnection.OpenCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithDuplicateCaseDataPortKeys_ShouldFailBeforeOpeningPort()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("Operation", "SendOnly"));
        var inputs = new Dictionary<string, object>
        {
            ["Data"] = "FIRST",
            ["data"] = "SECOND"
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Data");
        fakeConnection.OpenCalls.Should().Be(0);
        fakeConnection.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task ExecuteAsync_WithLowercaseDataKeyAndUndeclaredKeys_ShouldNormalizeAndPreserveFrameworkKeys()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("Operation", "SendOnly"));
        var inputs = new Dictionary<string, object>
        {
            ["data"] = JsonValue.Create("DYN-99")!,
            ["__frameworkTraceId"] = "trace-123"
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Encoding.UTF8.GetString(fakeConnection.WrittenBytes.ToArray()).Should().Be("DYN-99");
        inputs.Should().ContainKey("Data");
        inputs.Should().ContainKey("__frameworkTraceId").WhoseValue.Should().Be("trace-123");
    }

    [Fact]
    public async Task ExecuteAsync_WithComplexObjectAndJsonInputs_ShouldSerializeAsJsonWithoutTypeName()
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("Operation", "SendOnly"), ("LineEnding", "LF"));
        var inputs = new Dictionary<string, object>
        {
            ["Data"] = new Dictionary<string, object>
            {
                ["result"] = "OK",
                ["count"] = 5
            }
        };

        var result = await sut.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        var sent = Encoding.UTF8.GetString(fakeConnection.WrittenBytes.ToArray());
        sent.Should().NotContain("System.Collections.Generic.Dictionary");
        sent.Should().EndWith("\n");
        using var doc = JsonDocument.Parse(sent.TrimEnd('\n'));
        doc.RootElement.GetProperty("result").GetString().Should().Be("OK");
        doc.RootElement.GetProperty("count").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task ExecuteAsync_WithJudgmentValueAndStaticFallback_ShouldRespectPriority()
    {
        var fakeConnection = new FakeSerialPortConnection([]);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("Operation", "SendOnly"), ("SendData", "STATIC"));

        var judgmentResult = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["JudgmentValue"] = "PASS" });
        judgmentResult.IsSuccess.Should().BeTrue();
        Encoding.UTF8.GetString(fakeConnection.WrittenBytes.ToArray()).Should().Be("PASS");

        fakeConnection.WrittenBytes.Clear();
        var staticResult = await sut.ExecuteAsync(op, new Dictionary<string, object>());
        staticResult.IsSuccess.Should().BeTrue();
        Encoding.UTF8.GetString(fakeConnection.WrittenBytes.ToArray()).Should().Be("STATIC");
    }

    [Fact]
    public async Task ExecuteAsync_WithStickyMultiFrames_ShouldExtractFirstFrameImmediatelyAndPreserveTail()
    {
        // 单次到达两帧粘包 "OK\r\nNEXT"，第 1 次读取必须立刻截出 "OK\r\n" 不卡超时，
        // 多余的 "NEXT" 保存在连接剩余缓冲中，供后续 ReceiveOnly 与新到达的 "\r\n" 拼成完整第 2 帧。
        var fakeConnection = new QueueChunkSerialPortConnection(
            new[] { Encoding.ASCII.GetBytes("OK\r\nNEXT") });
        var sut = CreateWithConnection(fakeConnection);

        var firstOp = CreateOperator(
            ("Operation", "SendAndReceive"),
            ("SendData", "Q1"),
            ("FrameDelimiter", "\\r\\n"),
            ("TimeoutMs", 3000),
            ("ResponseWaitMs", 1000));

        var sw = Stopwatch.StartNew();
        var firstResult = await sut.ExecuteAsync(firstOp);
        sw.Stop();

        firstResult.IsSuccess.Should().BeTrue(firstResult.ErrorMessage);
        firstResult.OutputData!["Response"].Should().Be("OK\r\n");
        firstResult.OutputData["BytesReceived"].Should().Be(4);
        sw.ElapsedMilliseconds.Should().BeLessThan(800, "粘包命中首个定界符应立即截断返回，不应卡到超时");

        // 模拟设备随后补发第 2 帧的结束符 "\r\n"
        fakeConnection.EnqueueChunk(Encoding.ASCII.GetBytes("\r\n"));
        var secondOp = CreateOperator(
            ("Operation", "ReceiveOnly"),
            ("FrameDelimiter", "\\r\\n"),
            ("TimeoutMs", 1000),
            ("ResponseWaitMs", 500));

        var secondResult = await sut.ExecuteAsync(secondOp);
        secondResult.IsSuccess.Should().BeTrue(secondResult.ErrorMessage);
        secondResult.OutputData!["Response"].Should().Be("NEXT\r\n");
        secondResult.OutputData["BytesReceived"].Should().Be(6);
    }

    [Fact]
    public async Task ExecuteAsync_WithContinuousStreamNeverMatchingDelimiter_ShouldStopAtTimeoutWithoutHanging()
    {
        var fakeConnection = new ContinuousNoiseSerialPortConnection(chunkSize: 16, readDelayMs: 5);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("Operation", "SendAndReceive"),
            ("SendData", "REQ"),
            ("FrameDelimiter", "\\r\\n"),
            ("TimeoutMs", 180),
            ("ResponseWaitMs", 100));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("超时");
        fakeConnection.ReadCalls.Should().BeGreaterThan(0);
        fakeConnection.ReadCalls.Should().BeLessThan(1000, "持续噪声流必须在总超时内停止读取，不得进入无界循环");
    }

    [Fact]
    public async Task ExecuteAsync_WithOversizedStreamExceedingMaxFrameBytes_ShouldFailAndRetirePort()
    {
        var fakeConnection = new ContinuousNoiseSerialPortConnection(chunkSize: 65536, readDelayMs: 0);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(
            ("Operation", "ReceiveOnly"),
            ("FrameDelimiter", "\\r\\n"),
            ("TimeoutMs", 5000),
            ("ResponseWaitMs", 500));

        var result = await sut.ExecuteAsync(op);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("最大单帧限制");
        fakeConnection.Disposed.Should().BeTrue("触发 MaxFrameBytes 保护后应立即关闭并退休串口以防 OOM");
    }

    [Fact]
    public async Task ExecuteAsync_WhenWriteBlocksBeyondTimeout_ShouldCancelRetireAndReleaseExclusiveLock()
    {
        var blockingPort = new BlockingWriteSerialPortConnection();
        var healthyPort = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("RECOVERED"));
        var createdCount = 0;

        var sut = new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            CreateSerialResolver("COM_LOCK", 115200, 8, "One", "None"),
            _ =>
            {
                createdCount++;
                return createdCount == 1 ? blockingPort : healthyPort;
            });

        var firstOp = CreateOperator(
            ("Operation", "SendAndReceive"),
            ("SendData", "STUCK"),
            ("TimeoutMs", 150),
            ("ResponseWaitMs", 100));

        var firstResult = await sut.ExecuteAsync(firstOp);

        firstResult.IsSuccess.Should().BeFalse();
        firstResult.ErrorMessage.Should().Contain("超时");
        blockingPort.Disposed.Should().BeTrue("写入超时后必须关闭故障连接并从池中退休");

        // 紧接着第二次调用必须能立即拿到独占锁并打开新连接成功通信
        var secondOp = CreateOperator(
            ("Operation", "SendAndReceive"),
            ("SendData", "PING"),
            ("TimeoutMs", 1000),
            ("ResponseWaitMs", 500),
            ("InterCharacterTimeoutMs", 0));

        var secondResult = await sut.ExecuteAsync(secondOp).WaitAsync(TimeSpan.FromSeconds(2));
        secondResult.IsSuccess.Should().BeTrue(secondResult.ErrorMessage);
        secondResult.OutputData!["Response"].Should().Be("RECOVERED");
        createdCount.Should().Be(2);
    }

    [Fact]
    public async Task ExecuteAsync_WhenWaitingForResponse_ShouldHonorExternalCancellation()
    {
        using var cts = new CancellationTokenSource();
        var fakeConnection = new FakeSerialPortConnection(
            [],
            onBytesToRead: cts.Cancel);
        var sut = CreateWithConnection(fakeConnection);
        var op = CreateOperator(("TimeoutMs", 30000), ("ResponseWaitMs", 30000));
        var execution = sut.ExecuteAsync(op, cancellationToken: cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => execution.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ExecuteAsync_WhenProfileBaudRateChanges_ShouldRetireOldConnectionAndRecreate()
    {
        var currentBaudRate = 9600;
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveSerial("serial-main").Returns(_ =>
            ExecutionResourceProfileResolution<ResolvedSerialExecutionResource>.Allow(
                new ResolvedSerialExecutionResource("serial-main", "Main Serial", "COM_RELOAD", currentBaudRate, 8, "One", "None")));

        var createdConnections = new List<(SerialCommunicationOperator.SerialPortConnectionSettings Settings, FakeSerialPortConnection Port)>();
        var sut = new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            resolver,
            settings =>
            {
                var port = new FakeSerialPortConnection(Encoding.ASCII.GetBytes($"BAUD:{settings.BaudRate}"));
                createdConnections.Add((settings, port));
                return port;
            });

        var op = CreateOperator(("SendData", "INFO"), ("InterCharacterTimeoutMs", 0));

        var first = await sut.ExecuteAsync(op);
        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        first.OutputData!["Response"].Should().Be("BAUD:9600");

        currentBaudRate = 115200;
        var second = await sut.ExecuteAsync(op);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        second.OutputData!["Response"].Should().Be("BAUD:115200");

        createdConnections.Should().HaveCount(2);
        createdConnections[0].Port.Disposed.Should().BeTrue();
        createdConnections[1].Settings.BaudRate.Should().Be(115200);
    }

    [Fact]
    public async Task ExecuteAsync_ReceiveOnly_WhenIncompleteDelimiterTimesOut_ShouldPreservePartialBytesForNextReceive()
    {
        var port = new StagedSerialPortConnection();
        port.EnqueueChunk(Encoding.ASCII.GetBytes("ABC"));
        var sut = CreateWithConnection(port, portName: "COM_PARTIAL_RECV");

        var op = CreateOperator(
            ("Operation", "ReceiveOnly"),
            ("FrameDelimiter", "\\n"),
            ("TimeoutMs", 150),
            ("ResponseWaitMs", 100),
            ("InterCharacterTimeoutMs", 0));

        var first = await sut.ExecuteAsync(op);
        first.IsSuccess.Should().BeFalse("incomplete prefix without delimiter must fail on timeout");
        first.ErrorMessage.Should().Contain("未收到完整响应帧");

        // Now deliver the remaining suffix; next ReceiveOnly must assemble the full "ABCDEF\n" instead of returning truncated "DEF\n".
        port.EnqueueChunk(Encoding.ASCII.GetBytes("DEF\n"));
        var second = await sut.ExecuteAsync(op);
        second.IsSuccess.Should().BeTrue(second.ErrorMessage);
        second.OutputData!["Response"].Should().Be("ABCDEF\n");
    }

    private sealed class StagedSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly object _sync = new();
        private readonly Queue<byte> _rx = new();
        private bool _opened;
        private bool _disposed;

        public void EnqueueChunk(byte[] bytes)
        {
            lock (_sync)
            {
                foreach (var b in bytes)
                {
                    _rx.Enqueue(b);
                }
            }
        }

        public bool IsOpen => _opened && !_disposed;

        public int BytesToRead
        {
            get
            {
                lock (_sync)
                {
                    return _rx.Count;
                }
            }
        }

        public Task OpenAsync(CancellationToken cancellationToken)
        {
            _opened = true;
            return Task.CompletedTask;
        }

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                var count = Math.Min(buffer.Length, _rx.Count);
                for (var i = 0; i < count; i++)
                {
                    buffer[i] = _rx.Dequeue();
                }

                return Task.FromResult(count);
            }
        }

        public void DiscardInBuffer()
        {
            lock (_sync)
            {
                _rx.Clear();
            }
        }

        public void Dispose() => _disposed = true;
    }

    private static SerialCommunicationOperator CreateWithConnection(
        SerialCommunicationOperator.ISerialPortConnection connection,
        string portName = "COM_SERVER",
        int baudRate = 115200,
        int dataBits = 8,
        string stopBits = "One",
        string parity = "None")
    {
        return new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            CreateSerialResolver(portName, baudRate, dataBits, stopBits, parity),
            _ => connection);
    }

    private static IExecutionResourceProfileResolver CreateSerialResolver(
        string portName,
        int baudRate,
        int dataBits,
        string stopBits,
        string parity)
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveSerial("serial-main").Returns(
            ExecutionResourceProfileResolution<ResolvedSerialExecutionResource>.Allow(
                new ResolvedSerialExecutionResource(
                    "serial-main",
                    "Main Serial",
                    portName,
                    baudRate,
                    dataBits,
                    stopBits,
                    parity)));
        return resolver;
    }

    private static Operator CreateOperator(params (string Name, object Value)[] parameters)
    {
        var op = new Operator("test", OperatorType.SerialCommunication, 0, 0);
        var hasProfileId = parameters.Any(p => string.Equals(p.Name, "ProfileId", StringComparison.OrdinalIgnoreCase));
        if (!hasProfileId)
        {
            op.AddParameter(TestHelpers.CreateParameter("ProfileId", "serial-main", "string"));
        }

        foreach (var (name, value) in parameters)
        {
            op.AddParameter(TestHelpers.CreateParameter(name, value, value.GetType().Name));
        }

        return op;
    }

    private sealed class FakeSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly byte[] _responseBytes;
        private readonly Action? _onBytesToRead;
        private int _readOffset;

        public FakeSerialPortConnection(byte[] responseBytes, Action? onBytesToRead = null)
        {
            _responseBytes = responseBytes;
            _onBytesToRead = onBytesToRead;
        }

        public bool Opened { get; private set; }
        public bool Disposed { get; private set; }
        public int OpenCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public int DiscardInBufferCalls { get; private set; }
        public List<byte> WrittenBytes { get; } = [];

        public bool IsOpen => Opened && !Disposed;

        public int BytesToRead
        {
            get
            {
                _onBytesToRead?.Invoke();
                return Math.Max(0, _responseBytes.Length - _readOffset);
            }
        }

        public Task OpenAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCalls++;
            Opened = true;
            return Task.CompletedTask;
        }

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteCalls++;
            WrittenBytes.AddRange(bytes);
            return Task.CompletedTask;
        }

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCalls++;
            var bytesToCopy = Math.Min(buffer.Length, Math.Max(0, _responseBytes.Length - _readOffset));
            Array.Copy(_responseBytes, _readOffset, buffer, 0, bytesToCopy);
            _readOffset += bytesToCopy;
            return Task.FromResult(bytesToCopy);
        }

        public void DiscardInBuffer()
        {
            DiscardInBufferCalls++;
        }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    private sealed class QueueChunkSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly List<byte> _buffer = new();
        private readonly Queue<byte[]> _chunks = new();
        private bool _opened;
        private bool _disposed;

        public QueueChunkSerialPortConnection(IEnumerable<byte[]> initialChunks)
        {
            foreach (var chunk in initialChunks)
            {
                _chunks.Enqueue(chunk);
            }
        }

        public bool IsOpen => _opened && !_disposed;

        public void EnqueueChunk(byte[] chunk) => _chunks.Enqueue(chunk);

        public int BytesToRead
        {
            get
            {
                if (_buffer.Count == 0 && _chunks.Count > 0)
                {
                    _buffer.AddRange(_chunks.Dequeue());
                }

                return _buffer.Count;
            }
        }

        public Task OpenAsync(CancellationToken cancellationToken)
        {
            _opened = true;
            return Task.CompletedTask;
        }

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            var count = Math.Min(buffer.Length, _buffer.Count);
            _buffer.CopyTo(0, buffer, 0, count);
            _buffer.RemoveRange(0, count);
            return Task.FromResult(count);
        }

        public void Dispose() => _disposed = true;
    }

    private sealed class ContinuousNoiseSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly int _chunkSize;
        private readonly int _readDelayMs;
        private bool _opened;

        public ContinuousNoiseSerialPortConnection(int chunkSize, int readDelayMs)
        {
            _chunkSize = chunkSize;
            _readDelayMs = readDelayMs;
        }

        public bool Disposed { get; private set; }
        public int ReadCalls { get; private set; }
        public bool IsOpen => _opened && !Disposed;
        public int BytesToRead => Disposed ? 0 : _chunkSize;

        public Task OpenAsync(CancellationToken cancellationToken)
        {
            _opened = true;
            return Task.CompletedTask;
        }

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            ReadCalls++;
            if (_readDelayMs > 0)
            {
                await Task.Delay(_readDelayMs, cancellationToken);
            }

            Array.Fill(buffer, (byte)'X');
            return buffer.Length;
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class BlockingWriteSerialPortConnection : SerialCommunicationOperator.ISerialPortConnection
    {
        private readonly TaskCompletionSource _neverCompletes = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _opened;

        public bool Disposed { get; private set; }
        public bool IsOpen => _opened && !Disposed;
        public int BytesToRead => 0;

        public Task OpenAsync(CancellationToken cancellationToken)
        {
            _opened = true;
            return Task.CompletedTask;
        }

        public Task WriteAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            // 故意忽略 cancellationToken，模拟劣质串口驱动挂死不响应取消的场景。
            return _neverCompletes.Task;
        }

        public Task<int> ReadAsync(byte[] buffer, CancellationToken cancellationToken) => Task.FromResult(0);

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task ExecuteAsync_WithLinuxDevicePath_ShouldPreserveExactPortPathCase()
    {
        var fakeConnection = new FakeSerialPortConnection(Encoding.ASCII.GetBytes("OK"));
        SerialCommunicationOperator.SerialPortConnectionSettings? captured = null;
        var sut = new SerialCommunicationOperator(
            Substitute.For<ILogger<SerialCommunicationOperator>>(),
            CreateSerialResolver(
                portName: " /dev/ttyUSB0 ",
                baudRate: 115200,
                dataBits: 8,
                stopBits: "One",
                parity: "None"),
            settings =>
            {
                captured = settings;
                return fakeConnection;
            });

        var result = await sut.ExecuteAsync(CreateOperator(("SendData", "PING")));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        captured.Should().NotBeNull();
        captured!.Value.PortName.Should().Be("/dev/ttyUSB0");
    }
}
