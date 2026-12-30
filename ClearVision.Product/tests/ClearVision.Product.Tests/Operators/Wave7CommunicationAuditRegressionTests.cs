using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Tests.Runtime;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "communication-audit")]
[Collection(RuntimeConcurrencyCollection.Name)]
public sealed class Wave7CommunicationAuditRegressionTests
{
    [Fact]
    public void DuplicateCaseInsensitiveOperationOrFunctionCode_ShouldEscalateCapabilityAndFailClosed()
    {
        var s7 = new Operator("s7-dup", OperatorType.SiemensS7Communication, 0, 0);
        s7.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "plc-1"));
        s7.AddParameter(new Parameter(Guid.NewGuid(), "Address", "Address", "", "string", "DB1.DBW0"));
        s7.AddParameter(new Parameter(Guid.NewGuid(), "operation", "operation", "", "string", "Read"));
        s7.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "string", "Write"));

        var s7Flow = new OperatorFlow("s7-dup-flow");
        s7Flow.AddOperator(s7);
        var s7Manifest = ExecutionCapabilityManifest.Derive(s7Flow, isExplicit: true);
        s7Manifest.Capabilities.HasFlag(ExecutionSideEffect.NetworkWrite).Should().BeTrue();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(s7).Should().BeFalse();

        var s7Op = new SiemensS7CommunicationOperator(NullLogger<SiemensS7CommunicationOperator>.Instance);
        s7Op.ValidateParameters(s7).IsValid.Should().BeFalse();

        var modbus = new Operator("mb-dup", OperatorType.ModbusCommunication, 0, 0);
        modbus.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-1"));
        modbus.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 0));
        modbus.AddParameter(new Parameter(Guid.NewGuid(), "functioncode", "functioncode", "", "string", "ReadHolding"));
        modbus.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "string", "WriteSingle"));

        var mbFlow = new OperatorFlow("mb-dup-flow");
        mbFlow.AddOperator(modbus);
        var mbManifest = ExecutionCapabilityManifest.Derive(mbFlow, isExplicit: true);
        mbManifest.Capabilities.HasFlag(ExecutionSideEffect.NetworkWrite).Should().BeTrue();
        AgentV2CommunicationDryRunner.IsReadLikeCommunicationOrTrigger(modbus).Should().BeFalse();

        var mbOp = new ModbusCommunicationOperator(NullLogger<ModbusCommunicationOperator>.Instance);
        mbOp.ValidateParameters(modbus).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void PlcPollingCondition_WithNonFiniteValueOrText_ShouldReturnFalseEvenForNotEqual(string badText)
    {
        PlcOperatorParameterContract.EvaluatePollingCondition(double.NaN, "NotEqual", "0").Should().BeFalse();
        PlcOperatorParameterContract.EvaluatePollingCondition(double.PositiveInfinity, "NotEqual", "0").Should().BeFalse();
        PlcOperatorParameterContract.EvaluatePollingCondition(badText, "NotEqual", "0").Should().BeFalse();
        PlcOperatorParameterContract.EvaluatePollingCondition("1", "NotEqual", badText).Should().BeFalse();
    }

    [Fact]
    public void ModbusCommunication_MultiRegisterReadQuotaAndCommaStringWrite_ShouldEnforceExactWireUnits()
    {
        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "mb-float",
                        Name = "mb-float",
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 502,
                        UnitId = 1,
                        Enabled = true,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "0",
                                DataType = "Float",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 2,
                                AllowedFunctionCodes = ["ReadHolding", "WriteMultiple"]
                            }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "mb-str",
                        Name = "mb-str",
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 502,
                        UnitId = 1,
                        Enabled = true,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "0",
                                DataType = "String",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 2,
                                AllowedFunctionCodes = ["ReadHolding", "WriteMultiple"]
                            }
                        ]
                    }
                ]
            }
        };

        var cfgService = Substitute.For<IConfigurationService>();
        cfgService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(cfgService);
        var mbOp = new ModbusCommunicationOperator(NullLogger<ModbusCommunicationOperator>.Instance, resolver);

        // Reading 2 Float elements requires 4 registers > MaxElementCount(2) -> must be rejected
        var readOp = new Operator("mb-read", OperatorType.ModbusCommunication, 0, 0);
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-float"));
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "string", "ReadHolding"));
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 0));
        readOp.AddParameter(new Parameter(Guid.NewGuid(), "RegisterCount", "RegisterCount", "", "int", 2));
        mbOp.ValidateParameters(readOp).IsValid.Should().BeFalse();

        // String write containing commas ("A,B" = 3 bytes -> 2 registers <= MaxElementCount 2) must be valid
        var writeStrOp = new Operator("mb-write-str", OperatorType.ModbusCommunication, 0, 0);
        writeStrOp.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-str"));
        writeStrOp.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "string", "WriteMultiple"));
        writeStrOp.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 0));
        writeStrOp.AddParameter(new Parameter(Guid.NewGuid(), "WriteValue", "WriteValue", "", "string", "A,B"));
        mbOp.ValidateParameters(writeStrOp).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task HttpResourceBroker_CrossOriginRedirectAndHttpsToHttpGetDowngrade_ShouldStripSecretsAndRejectDowngrade()
    {
        var dns = new InlineDnsResolver([IPAddress.Parse("93.184.216.34")]);

        // 1. Cross-origin HTTPS->HTTPS redirect must strip X-API-Key / X-Auth-Token / custom token headers
        Dictionary<string, string>? secondHopHeaders = null;
        var redirectHandler = new InlineHttpMessageHandler(req =>
        {
            if (req.RequestUri!.Host.Equals("start.example", StringComparison.OrdinalIgnoreCase))
            {
                var r = new HttpResponseMessage(HttpStatusCode.Redirect);
                r.Headers.Location = new Uri("https://next.example/target");
                return r;
            }

            secondHopHeaders = req.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        });

        using var transport1 = new HttpMessageHandlerResourceTransport(redirectHandler);
        var broker1 = new ServerHttpResourceBroker(
            dns,
            transport1,
            Options.Create(new HttpResourceBrokerOptions
            {
                AllowedHosts = ["start.example", "next.example"],
                AllowedPorts = [80, 443]
            }));

        var res = await broker1.SendAsync(
            new HttpResourceRequest(
                "https://start.example/api",
                HttpMethod.Get,
                null,
                null,
                new Dictionary<string, string>
                {
                    ["X-API-Key"] = "secret-key",
                    ["X-Auth-Token"] = "secret-token",
                    ["X-Custom-Secret"] = "shh",
                    ["X-Trace-Id"] = "trace-123"
                }),
            CancellationToken.None);

        res.IsSuccessStatusCode.Should().BeTrue();
        secondHopHeaders.Should().NotBeNull();
        secondHopHeaders!.Should().NotContainKey("X-API-Key");
        secondHopHeaders.Should().NotContainKey("X-Auth-Token");
        secondHopHeaders.Should().NotContainKey("X-Custom-Secret");
        secondHopHeaders.Should().ContainKey("X-Trace-Id");

        // 2. HTTPS -> HTTP 302 GET downgrade to public host must be rejected with HTTP_REDIRECT_DOWNGRADE_FORBIDDEN
        var downgradeHandler = new InlineHttpMessageHandler(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Redirect);
            r.Headers.Location = new Uri("http://next.example/downgraded");
            return r;
        });

        using var transport2 = new HttpMessageHandlerResourceTransport(downgradeHandler);
        var broker2 = new ServerHttpResourceBroker(
            dns,
            transport2,
            Options.Create(new HttpResourceBrokerOptions
            {
                AllowedHosts = ["start.example", "next.example"],
                AllowedPorts = [80, 443]
            }));

        var act = () => broker2.SendAsync(
            new HttpResourceRequest("https://start.example/api", HttpMethod.Get, null, null),
            CancellationToken.None);
        var ex = await act.Should().ThrowAsync<HttpResourceBrokerException>();
        ex.Which.Code.Should().Be("HTTP_REDIRECT_DOWNGRADE_FORBIDDEN");
    }

    [Fact]
    public async Task TcpCommunication_WithNonFiniteDataPayloadOrDuplicateParams_ShouldFailClosed()
    {
        var tcpManager = Substitute.For<ITcpDeviceManager>();
        var sut = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, tcpManager);

        var op = new Operator("tcp-nan", OperatorType.TcpCommunication, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "tcp-1"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "string", "SendOnly"));

        var res = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = double.NaN });
        res.IsSuccess.Should().BeFalse();
        res.ErrorMessage.Should().Contain("TCP_PAYLOAD_NONFINITE");

        // Nested non-finite float inside structured payload must also fail closed and never dispatch to TCP device
        var nestedRes = await sut.ExecuteAsync(op, new Dictionary<string, object>
        {
            ["Data"] = new Dictionary<string, object> { ["measurement"] = double.NaN }
        });
        nestedRes.IsSuccess.Should().BeFalse();
        nestedRes.ErrorMessage.Should().Contain("TCP_PAYLOAD_NONFINITE");

        var dupOp = new Operator("tcp-dup", OperatorType.TcpCommunication, 0, 0);
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "tcp-1"));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "operation", "operation", "", "string", "ReceiveOnly"));
        dupOp.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "string", "SendOnly"));
        sut.ValidateParameters(dupOp).IsValid.Should().BeFalse();
    }

    [Fact]
    public void ModbusQuotaAndLabelStripping_ShouldMatchBetweenPreflightAndOperator()
    {
        var config = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "mb-audit",
                        Name = "mb-audit",
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 502,
                        UnitId = 1,
                        Enabled = true,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "0",
                                DataType = "Bool",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 4,
                                AllowedFunctionCodes = ["ReadCoils", "WriteSingle"]
                            },
                            new PlcExecutionResourceBinding
                            {
                                Address = "0",
                                DataType = "Float",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 2,
                                AllowedFunctionCodes = ["ReadHolding", "WriteMultiple"]
                            },
                            new PlcExecutionResourceBinding
                            {
                                Address = "10",
                                DataType = "String",
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 2,
                                AllowedFunctionCodes = ["ReadHolding", "WriteMultiple"]
                            }
                        ]
                    },
                    new PlcExecutionResourceProfile
                    {
                        Id = "s7-audit",
                        Name = "s7-audit",
                        Protocol = ExecutionPlcProtocols.SiemensS7,
                        Host = "127.0.0.1",
                        Port = 102,
                        CpuType = "S71200",
                        Rack = 0,
                        Slot = 1,
                        Enabled = true,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "DB1.DBW0",
                                DataType = "Word",
                                CanRead = true,
                                MaxElementCount = 2
                            }
                        ]
                    }
                ]
            }
        };

        // D3: Coil 0 and HoldingRegister 0 coexist on the same Modbus profile; duplicate HoldingRegister 0 is still rejected.
        CommunicationProfileValidator.ValidateAll(config.ExecutionResources.PlcProfiles, [], []).Should().BeEmpty();
        var duplicateProfile = new PlcExecutionResourceProfile
        {
            Id = "mb-dup",
            Name = "mb-dup",
            Protocol = ExecutionPlcProtocols.ModbusTcp,
            Host = "127.0.0.1",
            Port = 502,
            UnitId = 1,
            Enabled = true,
            Bindings =
            [
                new PlcExecutionResourceBinding { Address = "0", DataType = "Word", CanRead = true, AllowedFunctionCodes = ["ReadHolding"], MaxElementCount = 1 },
                new PlcExecutionResourceBinding { Address = "0", DataType = "Int16", CanRead = true, AllowedFunctionCodes = ["ReadHolding"], MaxElementCount = 1 }
            ]
        };
        CommunicationProfileValidator.ValidateAll([duplicateProfile], [], [])
            .Should().Contain(e => e.Message.Contains("重复"));

        // Overlapping WriteSingle across Coil 0 (Bool) and HoldingRegister 0 (Word) must be rejected to avoid runtime ambiguity.
        var ambiguousWriteProfile = new PlcExecutionResourceProfile
        {
            Id = "mb-write-ambig",
            Name = "mb-write-ambig",
            Protocol = ExecutionPlcProtocols.ModbusTcp,
            Host = "127.0.0.1",
            Port = 502,
            UnitId = 1,
            Enabled = true,
            Bindings =
            [
                new PlcExecutionResourceBinding { Address = "0", DataType = "Bool", CanRead = true, CanWrite = true, AllowedFunctionCodes = ["ReadCoils", "WriteSingle"], MaxElementCount = 1 },
                new PlcExecutionResourceBinding { Address = "0", DataType = "Word", CanRead = true, CanWrite = true, AllowedFunctionCodes = ["ReadHolding", "WriteSingle"], MaxElementCount = 1 }
            ]
        };
        CommunicationProfileValidator.ValidateAll([ambiguousWriteProfile], [], [])
            .Should().Contain(e => e.Field == "plcProfiles[0].bindings[1].allowedFunctionCodes" && e.Message.Contains("歧义"));

        var cfgService = Substitute.For<IConfigurationService>();
        cfgService.GetCurrent().Returns(config);
        var resolver = new ServerExecutionResourceProfileResolver(cfgService);
        var authority = new ServerExecutionResourceAuthority(cfgService, resolver);
        var mbOp = new ModbusCommunicationOperator(NullLogger<ModbusCommunicationOperator>.Instance, resolver);

        resolver.ResolvePlc("mb-audit", new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, "0", "ReadCoils", 1)).Resolved.Should().BeTrue();
        resolver.ResolvePlc("mb-audit", new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, "0", "ReadHolding", 1)).Resolved.Should().BeTrue();
        resolver.ResolvePlc("mb-audit", new PlcExecutionResourceRequest(ExecutionPlcProtocols.ModbusTcp, "0", "WriteSingle", 1)).Resolved.Should().BeTrue();

        // D2a: String with commas ("A,B" = 3 bytes = 2 regs <= MaxElementCount 2) must pass both operator & preflight.
        var strOkFlow = new OperatorFlow("str-ok");
        var strOkOp = new Operator("mb-str-ok", OperatorType.ModbusCommunication, 0, 0);
        strOkOp.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-audit"));
        strOkOp.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 10));
        strOkOp.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "enum", "WriteMultiple|写多个寄存器(16)"));
        strOkOp.AddParameter(new Parameter(Guid.NewGuid(), "WriteValue", "WriteValue", "", "string", "A,B"));
        strOkFlow.AddOperator(strOkOp);
        mbOp.ValidateParameters(strOkOp).IsValid.Should().BeTrue();
        authority.Validate(CreateStoredSnapshot(strOkFlow)).Allowed.Should().BeTrue();

        // D2b: String "ABCDEF" (3 regs > 2) and Float "1.0,2.0" (4 regs > 2) must fail both operator & preflight.
        var strTooLong = new Operator("mb-str-long", OperatorType.ModbusCommunication, 0, 0);
        strTooLong.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-audit"));
        strTooLong.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 10));
        strTooLong.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "enum", "WriteMultiple"));
        strTooLong.AddParameter(new Parameter(Guid.NewGuid(), "WriteValue", "WriteValue", "", "string", "ABCDEF"));
        var strLongFlow = new OperatorFlow("str-long");
        strLongFlow.AddOperator(strTooLong);
        mbOp.ValidateParameters(strTooLong).IsValid.Should().BeFalse();
        authority.Validate(CreateStoredSnapshot(strLongFlow)).Code.Should().Be("RESOURCE_PLC_COUNT_NOT_AUTHORIZED");

        var floatOver = new Operator("mb-float-over", OperatorType.ModbusCommunication, 0, 0);
        floatOver.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-audit"));
        floatOver.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 0));
        floatOver.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "enum", "WriteMultiple"));
        floatOver.AddParameter(new Parameter(Guid.NewGuid(), "WriteValue", "WriteValue", "", "string", "1.0,2.0"));
        var floatOverFlow = new OperatorFlow("float-over");
        floatOverFlow.AddOperator(floatOver);
        mbOp.ValidateParameters(floatOver).IsValid.Should().BeFalse();
        authority.Validate(CreateStoredSnapshot(floatOverFlow)).Code.Should().Be("RESOURCE_PLC_COUNT_NOT_AUTHORIZED");

        // D9: S7 Operation with "|label" suffix must pass preflight & resolver.
        var s7LabelOp = new Operator("s7-label", OperatorType.SiemensS7Communication, 0, 0);
        s7LabelOp.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "s7-audit"));
        s7LabelOp.AddParameter(new Parameter(Guid.NewGuid(), "Address", "Address", "", "string", "DB1.DBW0"));
        s7LabelOp.AddParameter(new Parameter(Guid.NewGuid(), "Operation", "Operation", "", "enum", "Read|读取"));
        var s7LabelFlow = new OperatorFlow("s7-label");
        s7LabelFlow.AddOperator(s7LabelOp);
        authority.Validate(CreateStoredSnapshot(s7LabelFlow)).Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task TcpHexDelimiter_ProfileStripDelimiter_AndLineEndingOverride_ShouldRespectProtocolSemantics()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        byte[]? rawReceived = null;
        var serverTask = AcceptOnceAsync(listener, async stream =>
        {
            var buf = new byte[64];
            var n = await stream.ReadAsync(buf, cts.Token);
            rawReceived = buf.AsSpan(0, n).ToArray();
            await stream.WriteAsync(new byte[] { 0x01, 0x02, 0xFF }, cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        var config = new AppConfig();
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "tcp-hex-delim",
            Name = "TCP Hex Delim",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            Encoding = TcpCommunicationProfile.EncodingHex,
            FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
            Delimiter = "FF",
            StripDelimiter = false,
            TimeoutMs = 5000,
            Reconnect = true
        });
        config.ExecutionResources.TcpProfiles.Add(new TcpCommunicationProfile
        {
            Id = "tcp-line-override",
            Name = "TCP Line Override",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            Encoding = TcpCommunicationProfile.EncodingUtf8,
            FrameMode = TcpCommunicationProfile.FrameModeLine,
            LineEnding = TcpCommunicationProfile.LineEndingCrlf,
            TimeoutMs = 5000,
            Reconnect = true
        });

        // Invalid HEX delimiter in HEX profile must fail validation.
        var badHexProfile = new TcpCommunicationProfile
        {
            Id = "bad-hex",
            Name = "bad",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = port,
            Encoding = TcpCommunicationProfile.EncodingHex,
            FrameMode = TcpCommunicationProfile.FrameModeDelimiter,
            Delimiter = "ZZ"
        };
        TcpCommunicationConfigValidator.Validate([badHexProfile]).IsValid.Should().BeFalse();

        var cfgService = Substitute.For<IConfigurationService>();
        cfgService.LoadAsync().Returns(Task.FromResult(config));
        cfgService.GetCurrent().Returns(config);

        await using var manager = new TcpDeviceManager(cfgService, NullLogger<TcpDeviceManager>.Instance);
        var hexRes = await manager.SendAsync("tcp-hex-delim", new TcpDeviceSendRequest("AA", IsHex: true, StripDelimiter: true), cts.Token);
        await serverTask;
        hexRes.Success.Should().BeTrue(hexRes.Message);
        rawReceived.Should().Equal([0xAA]);
        // Profile StripDelimiter = false must be honored in Profile mode, and FF must match binary 0xFF.
        hexRes.Response.Should().Be("0102FF");

        // Second connection: ReceiveEndMode override to Raw must NOT append profile LineEnding (\r\n).
        byte[]? rawTextReceived = null;
        var serverTask2 = AcceptOnceAsync(listener, async stream =>
        {
            var buf = new byte[64];
            var n = await stream.ReadAsync(buf, cts.Token);
            rawTextReceived = buf.AsSpan(0, n).ToArray();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("OK"), cts.Token);
            await stream.FlushAsync(cts.Token);
        }, cts.Token);

        var rawRes = await manager.SendAsync("tcp-line-override", new TcpDeviceSendRequest("PING", IsHex: false, ReceiveEndModeOverride: "Raw"), cts.Token);
        await serverTask2;
        rawRes.Success.Should().BeTrue(rawRes.Message);
        rawTextReceived.Should().Equal(Encoding.UTF8.GetBytes("PING"));

        // Third connection: disconnect first so SendOnly deterministically reconnects to the new server handler,
        // and verify no framing override on a Line/CRLF profile preserves \r\n.
        await manager.DisconnectAsync("tcp-line-override", cts.Token);
        byte[]? sendOnlyReceived = null;
        var serverTask3 = AcceptOnceAsync(listener, async stream =>
        {
            var buf = new byte[64];
            var n = await stream.ReadAsync(buf, cts.Token);
            sendOnlyReceived = buf.AsSpan(0, n).ToArray();
        }, cts.Token);

        var sendOnlyRes = await manager.SendAsync("tcp-line-override", new TcpDeviceSendRequest("PING", IsHex: false, WaitResponse: false, Operation: "SendOnly"), cts.Token);
        await serverTask3;
        sendOnlyRes.Success.Should().BeTrue(sendOnlyRes.Message);
        sendOnlyReceived.Should().Equal(Encoding.UTF8.GetBytes("PING\r\n"));
    }

    private static async Task AcceptOnceAsync(TcpListener listener, Func<NetworkStream, Task> handler, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        await using var stream = client.GetStream();
        await handler(stream);
    }

    [Fact]
    public void HeartbeatValidation_AndNonAsciiStringRejection_ShouldFailClosed()
    {
        var invalidHeartbeat = new PlcExecutionResourceProfile
        {
            Id = "mb-hb",
            Name = "mb-hb",
            Protocol = ExecutionPlcProtocols.ModbusTcp,
            Host = "127.0.0.1",
            Port = 502,
            UnitId = 1,
            Enabled = true,
            HeartbeatAddress = "99",
            HeartbeatIntervalMs = 500,
            Bindings =
            [
                new PlcExecutionResourceBinding
                {
                    Address = "0",
                    DataType = "Word",
                    CanRead = true,
                    AllowedFunctionCodes = ["ReadHolding"],
                    MaxElementCount = 1
                }
            ]
        };
        var hbErrors = CommunicationProfileValidator.ValidateAll([invalidHeartbeat], [], []);
        hbErrors.Should().Contain(e => e.Field == "plcProfiles[0].heartbeatIntervalMs");
        hbErrors.Should().Contain(e => e.Field == "plcProfiles[0].heartbeatAddress");

        // D8: Non-ASCII PLC/Modbus string writes must fail instead of silently turning into '?'
        var s7Act = () => SiemensS7Client.EncodeS7String("良品A", 10);
        s7Act.Should().Throw<ArgumentException>().WithMessage("*ASCII*");

        var contractAct = () => PlcOperatorParameterContract.EncodeValue(BigEndianTransform.Instance, "良品A", "String");
        contractAct.Should().Throw<ArgumentException>().WithMessage("*ASCII*");

        var mbConfig = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = "mb-str-ascii",
                        Name = "mb-str-ascii",
                        Protocol = ExecutionPlcProtocols.ModbusTcp,
                        Host = "127.0.0.1",
                        Port = 502,
                        UnitId = 1,
                        Enabled = true,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = "0",
                                DataType = "String",
                                CanWrite = true,
                                CanRead = false,
                                AllowedFunctionCodes = ["WriteMultiple"],
                                MaxElementCount = 10
                            }
                        ]
                    }
                ]
            }
        };
        var cfgService = Substitute.For<IConfigurationService>();
        cfgService.GetCurrent().Returns(mbConfig);
        var mbOp = new ModbusCommunicationOperator(NullLogger<ModbusCommunicationOperator>.Instance, new ServerExecutionResourceProfileResolver(cfgService));
        var op = new Operator("mb-non-ascii", OperatorType.ModbusCommunication, 0, 0);
        op.AddParameter(new Parameter(Guid.NewGuid(), "ProfileId", "ProfileId", "", "string", "mb-str-ascii"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "RegisterAddress", "RegisterAddress", "", "int", 0));
        op.AddParameter(new Parameter(Guid.NewGuid(), "FunctionCode", "FunctionCode", "", "enum", "WriteMultiple"));
        op.AddParameter(new Parameter(Guid.NewGuid(), "WriteValue", "WriteValue", "", "string", "良品A"));
        mbOp.ValidateParameters(op).IsValid.Should().BeFalse();
    }

    private static ExecutionSnapshot CreateStoredSnapshot(OperatorFlow flow)
    {
        const long revision = 1;
        var bindings = ExecutionResourceBindingManifest.Build(
            flow,
            "StoredProject",
            new Dictionary<string, string>
            {
                ["ProjectRevision"] = revision.ToString(CultureInfo.InvariantCulture)
            });
        return new ExecutionSnapshot(
            Guid.NewGuid(),
            flow,
            revision,
            ExecutionSnapshotSource.PersistedProject,
            ExecutionRunMode.FormalPrimary,
            bindings,
            principal: ExecutionPrincipal.System("comm-audit-test"));
    }

    private sealed class InlineDnsResolver(IReadOnlyList<IPAddress> addresses) : IHttpResourceDnsResolver
    {
        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
            Task.FromResult(addresses);
    }

    private sealed class InlineHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
