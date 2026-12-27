using System.Net;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "communication-audit")]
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
