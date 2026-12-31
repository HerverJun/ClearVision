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
    public void Metadata_ShouldExposeCoreParametersAndThreeOutputPorts()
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
            "TimeoutMs",
            "DrainBeforeReceive",
            "TargetClientEndpoint"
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

    [Fact]
    public async Task ExecuteAsync_LineModeOverrideOnRawProfile_AndSendOnly_ShouldNotDropOrDuplicateLineEnding()
    {
        var receivedChunks = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            var clientTasks = new List<Task>();
            while (!cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                clientTasks.Add(Task.Run(async () =>
                {
                    using (client)
                    await using (var stream = client.GetStream())
                    {
                        var buf = new byte[256];
                        while (!cts.IsCancellationRequested)
                        {
                            var read = await stream.ReadAsync(buf, cts.Token);
                            if (read <= 0) break;
                            var text = Encoding.UTF8.GetString(buf, 0, read);
                            receivedChunks.Enqueue(text);
                            if (text.Contains("PING_OVERRIDE"))
                            {
                                await stream.WriteAsync(Encoding.UTF8.GetBytes("PONG_OVERRIDE\r\n"), cts.Token);
                                await stream.FlushAsync(cts.Token);
                            }
                        }
                    }
                }, CancellationToken.None));
            }

            try { await Task.WhenAll(clientTasks); } catch { }
        }, CancellationToken.None);

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "raw-crlf",
            Name = "Raw CRLF",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            FrameMode = TcpCommunicationProfile.FrameModeRaw,
            LineEnding = TcpCommunicationProfile.LineEndingCrlf,
            TimeoutMs = 3000,
            Reconnect = true
        });
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "line-crlf",
            Name = "Line CRLF",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingCrlf,
            TimeoutMs = 3000,
            Reconnect = true
        });

        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        await using var realManager = new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());
        var sut = new TcpCommunicationOperator(Substitute.For<ILogger<TcpCommunicationOperator>>(), realManager);

        try
        {
            // 1. Raw Profile + ReceiveEndMode="Line" 覆盖时发包须自动附加 CRLF
            var overrideOp = CreateOp("raw-crlf");
            overrideOp.AddParameter(TestHelpers.CreateParameter("SendData", "PING_OVERRIDE", "string"));
            overrideOp.AddParameter(TestHelpers.CreateParameter("ReceiveEndMode", "Line", "enum"));
            overrideOp.AddParameter(TestHelpers.CreateParameter("StripDelimiter", true, "bool"));

            var overrideRes = await sut.ExecuteAsync(overrideOp, null, cts.Token);
            overrideRes.IsSuccess.Should().BeTrue(overrideRes.ErrorMessage);
            overrideRes.OutputData!["Response"].Should().Be("PONG_OVERRIDE");

            // 2. Line Profile + SendOnly 已带 \r\n 不重复追加
            var sendOnlyOp = CreateOp("line-crlf");
            sendOnlyOp.AddParameter(TestHelpers.CreateParameter("Operation", "SendOnly", "enum"));
            sendOnlyOp.AddParameter(TestHelpers.CreateParameter("SendData", "CMD_ONCE\\r\\n", "string"));

            var sendRes = await sut.ExecuteAsync(sendOnlyOp, null, cts.Token);
            sendRes.IsSuccess.Should().BeTrue(sendRes.ErrorMessage);

            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (DateTime.UtcNow < deadline && !string.Concat(receivedChunks).Contains("CMD_ONCE\r\n", StringComparison.Ordinal))
            {
                await Task.Delay(20, cts.Token);
            }

            var joined = string.Concat(receivedChunks);
            joined.Should().Contain("PING_OVERRIDE\r\n");
            joined.Should().Contain("CMD_ONCE\r\n");
            joined.Should().NotContain("CMD_ONCE\r\n\r\n");
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
            try { await serverTask; } catch { }
        }
    }

    [Fact]
    public async Task ExecuteAsync_ReceiveOnlyWithDrainBeforeReceive_ShouldDiscardStaleClientFrame()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("STALE_OLD\r\n"), cts.Token);
            await stream.FlushAsync(cts.Token);
            await Task.Delay(120, cts.Token);
            await stream.WriteAsync(Encoding.UTF8.GetBytes("FRESH_NEW\r\n"), cts.Token);
            await stream.FlushAsync(cts.Token);
        }, CancellationToken.None);

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "drain-client",
            Name = "Drain Client",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingCrlf,
            StripDelimiter = true,
            TimeoutMs = 3000,
            Reconnect = true
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        await using var realManager = new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());
        var sut = new TcpCommunicationOperator(Substitute.For<ILogger<TcpCommunicationOperator>>(), realManager);

        try
        {
            (await realManager.ConnectAsync("drain-client", cts.Token)).Success.Should().BeTrue();
            await Task.Delay(60, cts.Token); // Ensure STALE_OLD arrives in socket receive buffer

            var recvOp = CreateOp("drain-client");
            recvOp.AddParameter(TestHelpers.CreateParameter("Operation", "ReceiveOnly", "enum"));
            recvOp.AddParameter(TestHelpers.CreateParameter("DrainBeforeReceive", true, "bool"));

            var res = await sut.ExecuteAsync(recvOp, null, cts.Token);
            res.IsSuccess.Should().BeTrue(res.ErrorMessage);
            res.OutputData!["Response"].Should().Be("FRESH_NEW");
            await serverTask;
        }
        finally
        {
            cts.Cancel();
            listener.Stop();
        }
    }

    [Fact]
    public async Task ExecuteAsync_ServerModeWithTargetClientEndpoint_ShouldRouteToTargetedClientAndFailOnUnknown()
    {
        using var probeListener = new TcpListener(IPAddress.Loopback, 0);
        probeListener.Start();
        var port = ((IPEndPoint)probeListener.LocalEndpoint).Port;
        probeListener.Stop();

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "srv-target",
            Name = "Server Target",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeServer,
            LocalHost = "127.0.0.1",
            LocalPort = port,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingLf,
            StripDelimiter = true,
            TimeoutMs = 3000
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        await using var realManager = new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());
        var sut = new TcpCommunicationOperator(Substitute.For<ILogger<TcpCommunicationOperator>>(), realManager);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        (await realManager.StartServerAsync("srv-target", cts.Token)).Success.Should().BeTrue();

        using var clientA = new TcpClient();
        await clientA.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamA = clientA.GetStream();
        var clientAEndpoint = clientA.Client.LocalEndPoint!.ToString()!;
        await Task.Delay(40, cts.Token);

        using var clientB = new TcpClient();
        await clientB.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamB = clientB.GetStream();
        await Task.Delay(40, cts.Token);

        // Even though clientB connected latest, TargetClientEndpoint routes specifically to clientA
        var clientAReply = Task.Run(async () =>
        {
            var buf = new byte[64];
            var n = await streamA.ReadAsync(buf, cts.Token);
            Encoding.UTF8.GetString(buf, 0, n).Should().Be("TO_A\n");
            await streamA.WriteAsync(Encoding.UTF8.GetBytes("FROM_A\n"), cts.Token);
        }, cts.Token);

        var op = CreateOp("srv-target");
        op.AddParameter(TestHelpers.CreateParameter("SendData", "TO_A", "string"));
        op.AddParameter(TestHelpers.CreateParameter("TargetClientEndpoint", clientAEndpoint, "string"));

        var routed = await sut.ExecuteAsync(op, null, cts.Token);
        routed.IsSuccess.Should().BeTrue(routed.ErrorMessage);
        await clientAReply;
        routed.OutputData!["Response"].Should().Be("FROM_A");

        // Unknown endpoint fails clearly instead of silently misrouting
        var badOp = CreateOp("srv-target");
        badOp.AddParameter(TestHelpers.CreateParameter("SendData", "TO_NONE", "string"));
        badOp.AddParameter(TestHelpers.CreateParameter("TargetClientEndpoint", "127.0.0.1:65432", "string"));
        var badRes = await sut.ExecuteAsync(badOp, null, cts.Token);
        badRes.IsSuccess.Should().BeFalse();
        badRes.ErrorMessage.Should().Contain("未找到匹配目标");
    }

    [Fact]
    public async Task ExecuteAsync_ServerModeReceiveOnlyWithTargetClientEndpoint_ShouldFilterAndNotMisreadOtherClient()
    {
        using var probeListener = new TcpListener(IPAddress.Loopback, 0);
        probeListener.Start();
        var port = ((IPEndPoint)probeListener.LocalEndpoint).Port;
        probeListener.Stop();

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "srv-rx-target",
            Name = "Server Rx Target",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeServer,
            LocalHost = "127.0.0.1",
            LocalPort = port,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingLf,
            StripDelimiter = true,
            TimeoutMs = 250
        });
        var configService = Substitute.For<IConfigurationService>();
        configService.LoadAsync().Returns(Task.FromResult(config));
        configService.GetCurrent().Returns(config);
        await using var realManager = new TcpDeviceManager(configService, Substitute.For<ILogger<TcpDeviceManager>>());
        var sut = new TcpCommunicationOperator(Substitute.For<ILogger<TcpCommunicationOperator>>(), realManager);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        (await realManager.StartServerAsync("srv-rx-target", cts.Token)).Success.Should().BeTrue();

        using var clientA = new TcpClient();
        await clientA.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamA = clientA.GetStream();
        var clientAEndpoint = clientA.Client.LocalEndPoint!.ToString()!;
        await Task.Delay(40, cts.Token);

        using var clientB = new TcpClient();
        await clientB.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        await using var streamB = clientB.GetStream();
        var clientBEndpoint = clientB.Client.LocalEndPoint!.ToString()!;
        await Task.Delay(40, cts.Token);

        // Client A sends first, but ReceiveOnly targeting Client B must timeout instead of misreading Client A.
        await streamA.WriteAsync(Encoding.UTF8.GetBytes("FROM_A\n"), cts.Token);
        await Task.Delay(60, cts.Token);

        var opWaitB = CreateOp("srv-rx-target");
        opWaitB.AddParameter(TestHelpers.CreateParameter("Operation", "ReceiveOnly", "enum"));
        opWaitB.AddParameter(TestHelpers.CreateParameter("TargetClientEndpoint", clientBEndpoint, "string"));
        var missB = await sut.ExecuteAsync(opWaitB, null, cts.Token);
        missB.IsSuccess.Should().BeFalse();
        missB.ErrorMessage.Should().Contain("超时");

        // Now Client B sends; ReceiveOnly targeting Client B must succeed with FROM_B.
        await streamB.WriteAsync(Encoding.UTF8.GetBytes("FROM_B\n"), cts.Token);
        var opReadB = CreateOp("srv-rx-target");
        opReadB.AddParameter(TestHelpers.CreateParameter("Operation", "ReceiveOnly", "enum"));
        opReadB.AddParameter(TestHelpers.CreateParameter("TargetClientEndpoint", clientBEndpoint, "string"));
        var hitB = await sut.ExecuteAsync(opReadB, null, cts.Token);
        hitB.IsSuccess.Should().BeTrue(hitB.ErrorMessage);
        hitB.OutputData!["Response"].Should().Be("FROM_B");

        // Client A's buffered frame must remain intact when subsequently targeting Client A.
        var opReadA = CreateOp("srv-rx-target");
        opReadA.AddParameter(TestHelpers.CreateParameter("Operation", "ReceiveOnly", "enum"));
        opReadA.AddParameter(TestHelpers.CreateParameter("TargetClientEndpoint", clientAEndpoint, "string"));
        var hitA = await sut.ExecuteAsync(opReadA, null, cts.Token);
        hitA.IsSuccess.Should().BeTrue(hitA.ErrorMessage);
        hitA.OutputData!["Response"].Should().Be("FROM_A");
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
