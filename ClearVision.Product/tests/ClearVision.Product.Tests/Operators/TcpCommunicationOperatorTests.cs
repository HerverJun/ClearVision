using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
[Collection(RuntimeConcurrencyCollection.Name)]
public class TcpCommunicationOperatorTests
{
    private readonly ITcpDeviceManager _manager;
    private readonly TcpCommunicationOperator _operator;

    public TcpCommunicationOperatorTests()
    {
        _manager = Substitute.For<ITcpDeviceManager>();
        _operator = new TcpCommunicationOperator(
            Substitute.For<ILogger<TcpCommunicationOperator>>(),
            _manager);
    }

    [Fact]
    public void Metadata_ShouldExposeExactTenCoreParametersAndThreeOutputPorts()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.TcpCommunication)!;

        metadata.Version.Should().Be("2.0.0");
        metadata.InputPorts.Select(p => p.Name).Should().Equal(["Data"]);
        metadata.OutputPorts.Select(p => p.Name).Should().Equal(["Response", "IsSuccess", "BytesReceived"]);
        metadata.Parameters.Select(p => p.Name).Should().Equal([
            "ProfileId",
            "Operation",
            "SendData",
            "DataFormat",
            "Encoding",
            "ReceiveEndMode",
            "Delimiter",
            "FixedLength",
            "StripDelimiter",
            "TimeoutMs"
        ]);
        metadata.Parameters.Single(p => p.Name == "ProfileId").IsRequired.Should().BeTrue();

        foreach (var removed in new[]
                 {
                     "UseGlobalProfile", "Mode", "IpAddress", "Port", "PayloadTemplate",
                     "WaitResponse", "ResponseParseMode", "ExpectedResponse", "RejectedResponse"
                 })
        {
            metadata.Parameters.Should().NotContain(p => p.Name == removed);
        }
    }

    [Fact]
    public void ParameterRules_ShouldLinkOperationDataFormatAndReceiveEndMode()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.TcpCommunication)!;

        var receiveOnlyStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["ProfileId"] = "p1", ["Operation"] = "ReceiveOnly" });
        receiveOnlyStates.Single(s => s.Constraint.Parameter == "SendData").EffectiveDisabled.Should().BeTrue();

        var hexStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["ProfileId"] = "p1", ["DataFormat"] = "Hex" });
        hexStates.Single(s => s.Constraint.Parameter == "Encoding").EffectiveDisabled.Should().BeTrue();

        var sendOnlyStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["ProfileId"] = "p1", ["Operation"] = "SendOnly", ["ReceiveEndMode"] = "Delimiter" });
        sendOnlyStates.Single(s => s.Constraint.Parameter == "ReceiveEndMode").EffectiveDisabled.Should().BeTrue();
        sendOnlyStates.Single(s => s.Constraint.Parameter == "Delimiter").EffectiveDisabled.Should().BeTrue();
        sendOnlyStates.Single(s => s.Constraint.Parameter == "FixedLength").EffectiveDisabled.Should().BeTrue();
        sendOnlyStates.Single(s => s.Constraint.Parameter == "StripDelimiter").EffectiveDisabled.Should().BeTrue();

        var delimiterStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["ProfileId"] = "p1", ["Operation"] = "SendAndReceive", ["ReceiveEndMode"] = "Delimiter" });
        var delimiterState = delimiterStates.Single(s => s.Constraint.Parameter == "Delimiter");
        delimiterState.EffectiveDisabled.Should().BeFalse();
        delimiterState.EffectiveRequired.Should().BeTrue();
        delimiterStates.Single(s => s.Constraint.Parameter == "StripDelimiter").EffectiveDisabled.Should().BeFalse();

        var profileModeStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["ProfileId"] = "p1", ["Operation"] = "SendAndReceive", ["ReceiveEndMode"] = "Profile" });
        profileModeStates.Single(s => s.Constraint.Parameter == "StripDelimiter").EffectiveDisabled.Should().BeTrue();

        var fixedLengthStates = OperatorParameterConstraintEvaluator.ResolveStates(
            metadata,
            new Dictionary<string, object?> { ["ProfileId"] = "p1", ["Operation"] = "SendAndReceive", ["ReceiveEndMode"] = "FixedLength" });
        var fixedState = fixedLengthStates.Single(s => s.Constraint.Parameter == "FixedLength");
        fixedState.EffectiveDisabled.Should().BeFalse();
        fixedState.EffectiveRequired.Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_WithoutProfileOrPendingSentinel_ShouldFailBeforeNetworkCall()
    {
        var missingOp = CreateOp(profileId: "");
        var pendingOp = CreateOp(profileId: "<pending-tcp-profile>");

        _operator.ValidateParameters(missingOp).IsValid.Should().BeFalse();
        _operator.ValidateParameters(pendingOp).IsValid.Should().BeFalse();

        var res1 = await _operator.ExecuteAsync(missingOp, new Dictionary<string, object> { ["Data"] = "PING" });
        var res2 = await _operator.ExecuteAsync(pendingOp, new Dictionary<string, object> { ["Data"] = "PING" });

        res1.IsSuccess.Should().BeFalse();
        res1.ErrorMessage.Should().StartWith("TCP_PROFILE_REQUIRED:");
        res2.IsSuccess.Should().BeFalse();
        res2.ErrorMessage.Should().StartWith("TCP_PROFILE_REQUIRED:");
        await _manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ValidateParameters_WithLegacyRawEndpoint_ShouldReject()
    {
        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("IpAddress", "127.0.0.1", "string"));

        var result = _operator.ValidateParameters(op);

        result.IsValid.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().StartWith("TCP_RAW_ENDPOINT_FORBIDDEN:");
    }

    [Fact]
    public async Task ExecuteAsync_WithCaseDuplicateInputPortKeys_ShouldFailWithoutNetworkCall()
    {
        var op = CreateOp("robot-1");
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Data"] = "FIRST",
            ["data"] = "SECOND"
        };

        var result = await _operator.ExecuteAsync(op, inputs);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("重复冲突");
        await _manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(600001)]
    public async Task ExecuteAsync_WithOutOfRangeTimeoutMs_ShouldRejectWithoutClamping(int invalidTimeout)
    {
        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", invalidTimeout, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("TimeoutMs");
        await _manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("1,000")]
    [InlineData("abc")]
    public async Task ExecuteAsync_WithNonStrictIntegerTimeoutMs_ShouldReject(string invalidTimeout)
    {
        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", invalidTimeout, "string"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("TimeoutMs");
    }

    [Theory]
    [InlineData(-1, "Raw")]
    [InlineData(1048577, "FixedLength")]
    [InlineData(0, "FixedLength")]
    public async Task ExecuteAsync_WithInvalidFixedLength_ShouldRejectWithoutClamping(int fixedLength, string receiveMode)
    {
        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("ReceiveEndMode", receiveMode, "enum"));
        op.AddParameter(TestHelpers.CreateParameter("FixedLength", fixedLength, "int"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("FixedLength");
        await _manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteAsync_WithInvalidEnumParameter_ShouldReject()
    {
        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("Operation", "BogusOp", "enum"));

        _operator.ValidateParameters(op).IsValid.Should().BeFalse();
        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>());

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Operation");
    }

    [Fact]
    public async Task ExecuteAsync_SendAndReceive_ShouldReturnExactThreeDeclaredOutputKeys()
    {
        TcpDeviceSendRequest? captured = null;
        _manager
            .SendAsync("robot-1", Arg.Do<TcpDeviceSendRequest>(r => captured = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(TcpDeviceSendResult.Ok("ok", "ACK", bytesReceived: 5)));

        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("Operation", "SendAndReceive", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("SendData", "CMD\\r\\n", "string"));
        op.AddParameter(TestHelpers.CreateParameter("DataFormat", "Text", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Encoding", "GBK", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ReceiveEndMode", "Delimiter", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Delimiter", "\\r\\n", "string"));
        op.AddParameter(TestHelpers.CreateParameter("StripDelimiter", true, "bool"));
        op.AddParameter(TestHelpers.CreateParameter("TimeoutMs", 1500, "int"));

        var result = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["__FrameworkInjected"] = 123
        });

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData.Should().NotBeNull();
        result.OutputData!.Keys.Should().BeEquivalentTo(["Response", "IsSuccess", "BytesReceived"]);
        result.OutputData["Response"].Should().Be("ACK");
        result.OutputData["IsSuccess"].Should().Be(true);
        result.OutputData["BytesReceived"].Should().Be(5);

        captured.Should().NotBeNull();
        captured!.Payload.Should().Be("CMD\r\n");
        captured.IsHex.Should().BeFalse();
        captured.WaitResponse.Should().BeTrue();
        captured.Operation.Should().Be("SendAndReceive");
        captured.EncodingOverride.Should().Be("GBK");
        captured.ReceiveEndModeOverride.Should().Be("Delimiter");
        captured.DelimiterOverride.Should().Be("\r\n");
        captured.StripDelimiter.Should().BeTrue();
        captured.ResponseTimeoutMs.Should().Be(1500);
    }

    [Fact]
    public async Task ExecuteAsync_InputDataOverridesSendData_AndSerializesNonStringAndUnwrapsJsonScalar()
    {
        var payloads = new List<string>();
        _manager
            .SendAsync("robot-1", Arg.Do<TcpDeviceSendRequest>(r => payloads.Add(r.Payload)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(TcpDeviceSendResult.Ok("ok", "OK", bytesReceived: 2)));

        var op = CreateOp("robot-1");
        op.AddParameter(TestHelpers.CreateParameter("SendData", "FALLBACK", "string"));

        // 小写输入键应原位归一化，字符串直接发送
        var r1 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["data"] = "DIRECT_STR" });
        r1.IsSuccess.Should().BeTrue(r1.ErrorMessage);

        // JsonValue 标量解包
        var r2 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = JsonValue.Create("FROM_JSON_VALUE")! });
        r2.IsSuccess.Should().BeTrue(r2.ErrorMessage);

        // 非字符串对象 JSON 序列化
        var r3 = await _operator.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Data"] = new Dictionary<string, object> { ["ok"] = true, ["code"] = 7 }
        });
        r3.IsSuccess.Should().BeTrue(r3.ErrorMessage);

        // JsonElement 字符串解包
        using var doc = JsonDocument.Parse("\"FROM_JSON_ELEMENT\"");
        var r4 = await _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = doc.RootElement.Clone() });
        r4.IsSuccess.Should().BeTrue(r4.ErrorMessage);

        payloads[0].Should().Be("DIRECT_STR");
        payloads[1].Should().Be("FROM_JSON_VALUE");
        payloads[2].Should().Be("{\"ok\":true,\"code\":7}");
        payloads[3].Should().Be("FROM_JSON_ELEMENT");
    }

    [Fact]
    public async Task ExecuteAsync_SendOnlyHexAndReceiveOnly_ShouldMapRequestFieldsAccurately()
    {
        var requests = new List<TcpDeviceSendRequest>();
        _manager
            .SendAsync("robot-1", Arg.Do<TcpDeviceSendRequest>(r => requests.Add(r)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(TcpDeviceSendResult.Ok("ok", string.Empty, bytesReceived: 0)));

        var sendOnlyHex = CreateOp("robot-1");
        sendOnlyHex.AddParameter(TestHelpers.CreateParameter("Operation", "SendOnly", "enum"));
        sendOnlyHex.AddParameter(TestHelpers.CreateParameter("DataFormat", "Hex", "enum"));
        sendOnlyHex.AddParameter(TestHelpers.CreateParameter("SendData", "AA BB-CC", "string"));
        sendOnlyHex.AddParameter(TestHelpers.CreateParameter("Encoding", "GBK", "enum"));
        sendOnlyHex.AddParameter(TestHelpers.CreateParameter("TimeoutMs", 0, "int"));

        var r1 = await _operator.ExecuteAsync(sendOnlyHex, new Dictionary<string, object>());
        r1.IsSuccess.Should().BeTrue(r1.ErrorMessage);

        var receiveOnly = CreateOp("robot-1");
        receiveOnly.AddParameter(TestHelpers.CreateParameter("Operation", "ReceiveOnly", "enum"));
        receiveOnly.AddParameter(TestHelpers.CreateParameter("SendData", "IGNORED", "string"));
        receiveOnly.AddParameter(TestHelpers.CreateParameter("ReceiveEndMode", "FixedLength", "enum"));
        receiveOnly.AddParameter(TestHelpers.CreateParameter("FixedLength", 8, "int"));

        var r2 = await _operator.ExecuteAsync(receiveOnly, new Dictionary<string, object> { ["Data"] = "ALSO_IGNORED" });
        r2.IsSuccess.Should().BeTrue(r2.ErrorMessage);

        requests[0].Operation.Should().Be("SendOnly");
        requests[0].IsHex.Should().BeTrue();
        requests[0].WaitResponse.Should().BeFalse();
        requests[0].EncodingOverride.Should().BeNull();
        requests[0].ResponseTimeoutMs.Should().BeNull();
        requests[0].Payload.Should().Be("AA BB-CC");

        requests[1].Operation.Should().Be("ReceiveOnly");
        requests[1].Payload.Should().BeEmpty();
        requests[1].WaitResponse.Should().BeTrue();
        requests[1].ReceiveEndModeOverride.Should().Be("FixedLength");
        requests[1].FixedLengthOverride.Should().Be(8);
    }

    [Fact]
    public async Task ExecuteAsync_WhenCancelled_ShouldRethrowOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        _manager
            .SendAsync("robot-1", Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                cts.Cancel();
                return Task.FromCanceled<TcpDeviceSendResult>(cts.Token);
            });

        var op = CreateOp("robot-1");
        var act = () => _operator.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" }, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ExecuteAsync_EndToEndWithRealManager_ShouldSupportGbkAndStripDelimiter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            var buf = new byte[256];
            var read = await stream.ReadAsync(buf, cts.Token);
            var receivedGbk = gbk.GetString(buf, 0, read);
            receivedGbk.Should().Be("查询状态\r\n");

            var replyBytes = gbk.GetBytes("检测通过\r\n");
            await stream.WriteAsync(replyBytes, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, CancellationToken.None);

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "gbk-plc",
            Name = "GBK PLC",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            Encoding = TcpCommunicationProfile.EncodingUtf8,
            FrameMode = TcpCommunicationProfile.FrameModeRaw,
            TimeoutMs = 3000,
            Reconnect = true
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);

        await using var realManager = new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());
        var sut = new TcpCommunicationOperator(Substitute.For<ILogger<TcpCommunicationOperator>>(), realManager);
        var op = CreateOp("gbk-plc");
        op.AddParameter(TestHelpers.CreateParameter("SendData", "查询状态\\r\\n", "string"));
        op.AddParameter(TestHelpers.CreateParameter("Encoding", "GBK", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("ReceiveEndMode", "Delimiter", "enum"));
        op.AddParameter(TestHelpers.CreateParameter("Delimiter", "\\r\\n", "string"));
        op.AddParameter(TestHelpers.CreateParameter("StripDelimiter", true, "bool"));

        try
        {
            var result = await sut.ExecuteAsync(op, new Dictionary<string, object>(), cts.Token);

            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.OutputData!["Response"].Should().Be("检测通过");
            result.OutputData["IsSuccess"].Should().Be(true);
            result.OutputData["BytesReceived"].Should().Be(gbk.GetByteCount("检测通过\r\n"));
            await serverTask;
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
        }
    }

    private static Operator CreateOp(string profileId)
    {
        var op = new Operator("tcp-op", OperatorType.TcpCommunication, 0, 0);
        if (!string.IsNullOrEmpty(profileId))
        {
            op.AddParameter(TestHelpers.CreateParameter("ProfileId", profileId, "string"));
        }

        return op;
    }
}
