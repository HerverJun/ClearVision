using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using ClearVision.PlcComm.Common;
using ClearVision.PlcComm.Core;
using ClearVision.PlcComm.Interfaces;
using ClearVision.PlcComm.Siemens;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.PlcComm;

[TestClassification(TestDomain.Plc, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "plc", Suites = "PlcRegression")]
[Collection("PLC Operator Integration")]
public sealed class PlcIndustrialFailClosedContractTests : IAsyncLifetime
{
    private static readonly string[] ExpectedPollingConditions =
    [
        "Equal",
        "NotEqual",
        "GreaterThan",
        "LessThan",
        "GreaterOrEqual",
        "LessOrEqual"
    ];

    public static IEnumerable<object[]> SupportedPollingConditions =>
        ExpectedPollingConditions.Select(condition => new object[] { condition });

    public static IEnumerable<object[]> SupportedPollingConditionExecutionCases =>
        new[]
        {
            new object[] { "Equal", (ushort)1, "1" },
            new object[] { "equal", (ushort)1, "1" },
            new object[] { "NotEqual", (ushort)1, "2" },
            new object[] { "GreaterThan", (ushort)2, "1" },
            new object[] { "LessThan", (ushort)1, "2" },
            new object[] { "GreaterOrEqual", (ushort)2, "2" },
            new object[] { "LessOrEqual", (ushort)2, "2" }
        }
        .SelectMany(testCase => new[] { "S7", "MC", "FINS" }
            .Select(protocol => new[] { protocol, testCase[0], testCase[1], testCase[2] }));

    public static IEnumerable<object[]> InvalidPollingConditionCases =>
        new[] { "", " ", "Equal ", "GreaterThanOrEqual", "Unknown" }
            .SelectMany(condition => new[] { "S7", "MC", "FINS" }
                .Select(protocol => new object[] { protocol, condition }));

    public Task InitializeAsync() => ResetAsync();

    public Task DisposeAsync() => ResetAsync();

    [Fact]
    public void AllThreePlcOperators_Metadata_ShouldDeclareGenerationDependenciesVersion2AndChineseDisplayNames()
    {
        var operatorTypes = new[]
        {
            typeof(SiemensS7CommunicationOperator),
            typeof(MitsubishiMcCommunicationOperator),
            typeof(OmronFinsCommunicationOperator)
        };

        foreach (var type in operatorTypes)
        {
            var meta = type.GetCustomAttribute<OperatorMetaAttribute>(inherit: false);
            meta.Should().NotBeNull();
            meta!.Version.Should().Be("2.0.0");

            var deps = type.GetCustomAttributes<OperatorGenerationDependencyAttribute>(inherit: false)
                .Select(attr => attr.DependencyType)
                .ToArray();
            deps.Should().Contain(typeof(PlcCommunicationOperatorBase));
            deps.Should().Contain(typeof(PlcOperatorParameterContract));
            deps.Should().Contain(typeof(OperatorScalarInputHelper));

            var paramAttrs = type.GetCustomAttributes<OperatorParamAttribute>(inherit: false).ToArray();
            paramAttrs.Select(p => p.Name).Should().Contain("Length");
            paramAttrs.Single(p => p.Name == "Address").DisplayName.Should().Be("PLC地址");
            paramAttrs.Single(p => p.Name == "Length").DisplayName.Should().Be("读取长度");
            paramAttrs.Single(p => p.Name == "Operation").DisplayName.Should().Be("操作");
            paramAttrs.Single(p => p.Name == "WriteValue").DisplayName.Should().Be("写入值");
            paramAttrs.Single(p => p.Name == "PollingMode").DisplayName.Should().Be("轮询模式");
        }
    }

    [Theory]
    [MemberData(nameof(SupportedPollingConditions))]
    public void AllPlcValidators_ShouldAcceptTheSamePollingConditionMatrix(string condition)
    {
        foreach (var protocol in new[] { "S7", "MC", "FINS" })
        {
            var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
            var sut = CreateSut(protocol, client, static () => { });
            var @operator = CreateOperator(protocol, "Read", "WaitForValue", condition);

            sut.ValidateParameters(@operator).IsValid.Should().BeTrue(
                $"{protocol} should accept polling condition {condition}");
        }
    }

    [Theory]
    [InlineData("Equal", 1, "1", true)]
    [InlineData("equal", 1, "1", true)]
    [InlineData("NotEqual", 1, "2", true)]
    [InlineData("GreaterThan", 2, "1", true)]
    [InlineData("LessThan", 1, "2", true)]
    [InlineData("GreaterOrEqual", 2, "2", true)]
    [InlineData("LessOrEqual", 2, "2", true)]
    public void SharedPollingContract_ShouldEvaluateEverySupportedCondition(
        string condition,
        int current,
        string target,
        bool expected)
    {
        PlcOperatorParameterContract.EvaluatePollingCondition(current, condition, target)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(true, "Equal", "1", true)]
    [InlineData(true, "Equal", "true", true)]
    [InlineData(true, "Equal", "0", false)]
    [InlineData(false, "Equal", "0", true)]
    [InlineData(false, "Equal", "false", true)]
    [InlineData(false, "NotEqual", "1", true)]
    public void SharedPollingContract_ShouldMatchBoolAgainstOneZeroTrueFalse(
        bool current,
        string condition,
        string target,
        bool expected)
    {
        PlcOperatorParameterContract.EvaluatePollingCondition(current, condition, target)
            .Should().Be(expected);
    }

    [Fact]
    public void SharedPollingContract_ShouldNotTreatSmallNonZeroFloatAsZero_AndShouldKeepInt64Precision()
    {
        PlcOperatorParameterContract.EvaluatePollingCondition(0.00005d, "Equal", "0").Should().BeFalse();
        PlcOperatorParameterContract.EvaluatePollingCondition(0.00005d, "NotEqual", "0").Should().BeTrue();
        PlcOperatorParameterContract.EvaluatePollingCondition(9007199254740993L, "Equal", "9007199254740992").Should().BeFalse();
        PlcOperatorParameterContract.EvaluatePollingCondition(9007199254740993L, "Equal", "9007199254740993").Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(SupportedPollingConditionExecutionCases))]
    public async Task AllPlcDirectExecutors_ShouldAcceptAndDispatchEverySupportedPollingCondition(
        string protocol,
        string condition,
        ushort current,
        string target)
    {
        IByteTransform byteTransform = protocol == "MC"
            ? LittleEndianTransform.Instance
            : BigEndianTransform.Instance;
        var bytes = protocol == "MC"
            ? new[] { (byte)(current & 0xff), (byte)(current >> 8) }
            : new[] { (byte)(current >> 8), (byte)(current & 0xff) };
        var client = new SpyPlcClient(byteTransform, [bytes]);
        var factoryCalls = 0;
        var sut = CreateSut(protocol, client, () => factoryCalls++);
        var @operator = CreateOperator(protocol, "Read", "WaitForValue", condition);
        ReplaceParameter(@operator, "PollingValue", target);

        var result = await sut.ExecuteAsync(@operator);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["PollingMatched"].Should().Be(true);
        factoryCalls.Should().Be(1);
        client.ConnectCalls.Should().Be(1);
        client.ReadCalls.Should().Be(1);
        client.WriteCalls.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(InvalidPollingConditionCases))]
    public async Task InvalidPollingCondition_ShouldFailBothLayersWithZeroDeviceIo(
        string protocol,
        string condition)
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        var factoryCalls = 0;
        var sut = CreateSut(protocol, client, () => factoryCalls++);
        var @operator = CreateOperator(protocol, "Read", "WaitForValue", condition);

        var validation = sut.ValidateParameters(@operator);
        var result = await sut.ExecuteAsync(@operator);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("PLC_POLLING_CONDITION_INVALID:");
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("PLC_POLLING_CONDITION_INVALID:");
        factoryCalls.Should().Be(0);
        client.ConnectCalls.Should().Be(0);
        client.ReadCalls.Should().Be(0);
        client.WriteCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("S7", "")]
    [InlineData("S7", " ")]
    [InlineData("S7", "Read ")]
    [InlineData("S7", "WaitForValue")]
    [InlineData("MC", "")]
    [InlineData("MC", "Read ")]
    [InlineData("MC", "Unknown")]
    [InlineData("FINS", "")]
    [InlineData("FINS", "Write ")]
    [InlineData("FINS", "ReadOnce")]
    public async Task InvalidOperation_ShouldFailBeforeWriteValueResolutionOrDeviceIo(
        string protocol,
        string operation)
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        var factoryCalls = 0;
        var spyValue = new ToStringSpy();
        var sut = CreateSut(protocol, client, () => factoryCalls++);
        var @operator = CreateOperator(protocol, operation, "None", "Equal");

        var validation = sut.ValidateParameters(@operator);
        var result = await sut.ExecuteAsync(
            @operator,
            new Dictionary<string, object> { ["Data"] = spyValue });

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("PLC_OPERATION_INVALID:");
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("PLC_OPERATION_INVALID:");
        spyValue.ToStringCalls.Should().Be(0);
        factoryCalls.Should().Be(0);
        client.ConnectCalls.Should().Be(0);
        client.ReadCalls.Should().Be(0);
        client.WriteCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("Read")]
    [InlineData("read")]
    [InlineData("Write")]
    [InlineData("write")]
    public void AllPlcValidators_ShouldAcceptCaseInsensitiveReadAndWrite(string operation)
    {
        foreach (var protocol in new[] { "S7", "MC", "FINS" })
        {
            var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
            var sut = CreateSut(protocol, client, static () => { });
            var @operator = CreateOperator(protocol, operation, "None", "Equal");
            if (operation.Equals("Write", StringComparison.OrdinalIgnoreCase))
            {
                @operator.AddParameter(CreateParameter("WriteValue", "1"));
            }

            sut.ValidateParameters(@operator).IsValid.Should().BeTrue(
                $"{protocol} should accept {operation}");
        }
    }

    [Theory]
    [InlineData("S7")]
    [InlineData("MC")]
    [InlineData("FINS")]
    public async Task DuplicateCaseInsensitiveDataInputPort_ShouldFailWithZeroDeviceIo(string protocol)
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        var factoryCalls = 0;
        var sut = CreateSut(protocol, client, () => factoryCalls++);
        var @operator = CreateOperator(protocol, "Write", "None", "Equal");

        var result = await sut.ExecuteAsync(
            @operator,
            new Dictionary<string, object>
            {
                ["Data"] = 10,
                ["data"] = 20
            });

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("PLC_INPUT_PORT_CONFLICT:");
        factoryCalls.Should().Be(0);
        client.WriteCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("S7", "Length", 0, "PLC_LENGTH_INVALID:")]
    [InlineData("S7", "Length", 1000, "PLC_LENGTH_INVALID:")]
    [InlineData("MC", "Length", 0, "PLC_LENGTH_INVALID:")]
    [InlineData("MC", "Length", 1000, "PLC_LENGTH_INVALID:")]
    [InlineData("FINS", "Length", -5, "PLC_LENGTH_INVALID:")]
    [InlineData("S7", "PollingTimeout", 50, "PLC_POLLING_TIMEOUT_INVALID:")]
    [InlineData("MC", "PollingTimeout", 300001, "PLC_POLLING_TIMEOUT_INVALID:")]
    [InlineData("FINS", "PollingInterval", 5, "PLC_POLLING_INTERVAL_INVALID:")]
    [InlineData("S7", "PollingInterval", 5001, "PLC_POLLING_INTERVAL_INVALID:")]
    public async Task OutOfRangeIntParameters_ShouldBeRejectedWithoutSilentClamping(
        string protocol,
        string parameterName,
        int invalidValue,
        string expectedCodePrefix)
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        var factoryCalls = 0;
        var sut = CreateSut(protocol, client, () => factoryCalls++);
        var @operator = CreateOperator(protocol, "Read", "WaitForValue", "Equal");
        ReplaceParameter(@operator, parameterName, invalidValue);

        var validation = sut.ValidateParameters(@operator);
        var execution = await sut.ExecuteAsync(@operator);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(expectedCodePrefix);
        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().StartWith(expectedCodePrefix);
        factoryCalls.Should().Be(0);
    }

    [Fact]
    public async Task SiemensS7EmptyAddress_ShouldFailBothLayersWithZeroDeviceIo()
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        var factoryCalls = 0;
        var sut = CreateSut("S7", client, () => factoryCalls++);
        var @operator = CreateOperator("S7", "Read", "None", "Equal");
        ReplaceParameter(@operator, "Address", "   ");

        var validation = sut.ValidateParameters(@operator);
        var execution = await sut.ExecuteAsync(@operator);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("PLC_ADDRESS_REQUIRED:");
        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().StartWith("PLC_ADDRESS_REQUIRED:");
        factoryCalls.Should().Be(0);
    }

    [Fact]
    public async Task WriteNumericRegister_ShouldUnwrapJsonValue_AndRejectNaNInfinityAndBooleanWithZeroIo()
    {
        var client = new SpyPlcClient(LittleEndianTransform.Instance, [[0x00, 0x00]]);
        var factoryCalls = 0;
        var sut = CreateSut("MC", client, () => factoryCalls++, dataType: "Float");
        var @operator = CreateOperator("MC", "Write", "None", "Equal");

        // 1. 拒绝 "NaN" / "Infinity" / JsonValue(NaN) / bool 写 Float 寄存器，且零设备 IO
        object[] badInputs = ["NaN", "Infinity", "-Infinity", JsonValue.Create(double.NaN)!, true, JsonValue.Create(false)!];
        for (var i = 0; i < badInputs.Length; i++)
        {
            var badInput = badInputs[i];
            var badResult = await sut.ExecuteAsync(
                @operator,
                new Dictionary<string, object> { ["data"] = badInput });

            badResult.IsSuccess.Should().BeFalse($"bad input #{i} ({badInput.GetType().Name}) must be rejected");
            badResult.ErrorMessage.Should().StartWith("PLC_WRITE_VALUE_INVALID:");
        }

        factoryCalls.Should().Be(0);
        client.WriteCalls.Should().Be(0);

        // 2. 小写 "data" 经原位归一化为 "Data"，且 JsonValue(12.5) 正常解包并写入
        var okResult = await sut.ExecuteAsync(
            @operator,
            new Dictionary<string, object> { ["data"] = JsonValue.Create(12.5f)! });

        okResult.IsSuccess.Should().BeTrue(okResult.ErrorMessage);
        client.WriteCalls.Should().Be(1);
        client.LastWrittenBytes.Should().Equal(LittleEndianTransform.Instance.GetBytes(12.5f));
    }

    [Fact]
    public async Task SharedConnection_SwitchingFromCustomByteOrderBackToDefault_ShouldRestoreProtocolDefaultAndSupportLabeledEnum()
    {
        var sharedHost = $"10.220.0.{Random.Shared.Next(10, 240)}";
        var client = new SpyPlcClient(LittleEndianTransform.Instance, [[0x01, 0x00], [0x02, 0x00]]);
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolvePlc("mc-cdab", Arg.Any<PlcExecutionResourceRequest>())
            .Returns(ExecutionResourceProfileResolution<ResolvedPlcExecutionResource>.Allow(
                new ResolvedPlcExecutionResource("mc-cdab", ExecutionPlcProtocols.MitsubishiMc, sharedHost, 6000, string.Empty, 0, 0, 0, "D100", "Read", "Word", 1, "CDAB")));
        resolver.ResolvePlc("mc-default", Arg.Any<PlcExecutionResourceRequest>())
            .Returns(ExecutionResourceProfileResolution<ResolvedPlcExecutionResource>.Allow(
                new ResolvedPlcExecutionResource("mc-default", ExecutionPlcProtocols.MitsubishiMc, sharedHost, 6000, string.Empty, 0, 0, 0, "D100", "Read", "Word", 1, "Default")));

        var sut = new MitsubishiMcCommunicationOperator(
            NullLogger<MitsubishiMcCommunicationOperator>.Instance,
            resolver,
            (_, _) => client);

        var opCdab = CreateOperator("MC", "Read|读取", "None|不等待", "Equal|等于");
        ReplaceParameter(opCdab, "ProfileId", "mc-cdab");
        var res1 = await sut.ExecuteAsync(opCdab);
        res1.IsSuccess.Should().BeTrue(res1.ErrorMessage);
        client.ByteTransform.Should().BeSameAs(ClearVision.PlcComm.PlcClientFactory.ResolveByteTransform("CDAB"));

        var opDefault = CreateOperator("MC", "Read", "None", "Equal");
        ReplaceParameter(opDefault, "ProfileId", "mc-default");
        var res2 = await sut.ExecuteAsync(opDefault);
        res2.IsSuccess.Should().BeTrue(res2.ErrorMessage);
        client.ByteTransform.Should().BeSameAs(LittleEndianTransform.Instance);
    }

    [Fact]
    public async Task WaitForValue_DuringPollingSleep_ShouldNotBlockConcurrentReadsOnSameConnection()
    {
        var firstPollReadCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCallCount = 0;
        var client = new SpyPlcClient(
            BigEndianTransform.Instance,
            [[0x00, 0x00], [0x00, 0x07], [0x00, 0x01]],
            onRead: () =>
            {
                if (Interlocked.Increment(ref readCallCount) == 1)
                {
                    firstPollReadCompleted.TrySetResult();
                }
            });

        var sut = CreateSut("FINS", client, static () => { });
        var pollingOp = CreateOperator("FINS", "Read", "WaitForValue", "Equal");
        ReplaceParameter(pollingOp, "PollingValue", "1");
        ReplaceParameter(pollingOp, "PollingInterval", 400);
        ReplaceParameter(pollingOp, "PollingTimeout", 3000);

        var singleReadOp = CreateOperator("FINS", "Read", "None", "Equal");

        var pollingTask = sut.ExecuteAsync(pollingOp);
        await firstPollReadCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // 在轮询休眠 400ms 窗口内发起同连接的普通读取，必须立即返回不被阻塞！
        var sw = Stopwatch.StartNew();
        var concurrentResult = await sut.ExecuteAsync(singleReadOp).WaitAsync(TimeSpan.FromSeconds(2));
        sw.Stop();

        concurrentResult.IsSuccess.Should().BeTrue(concurrentResult.ErrorMessage);
        concurrentResult.OutputData!["Value"].Should().Be((ushort)7);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(200), "轮询休眠必须在连接操作锁外执行");

        var pollingResult = await pollingTask.WaitAsync(TimeSpan.FromSeconds(3));
        pollingResult.IsSuccess.Should().BeTrue(pollingResult.ErrorMessage);
        pollingResult.OutputData!["Value"].Should().Be((ushort)1);
    }

    [Theory]
    [InlineData("S7")]
    [InlineData("MC")]
    [InlineData("FINS")]
    public async Task RawPlcEndpoint_ShouldFailBeforeConnectionFactory(string protocol)
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        var factoryCalls = 0;
        var sut = CreateSut(protocol, client, () => factoryCalls++);
        var @operator = CreateOperator(protocol, "Read", "None", "Equal");
        @operator.AddParameter(CreateParameter("IpAddress", "203.0.113.77"));

        var validation = sut.ValidateParameters(@operator);
        var result = await sut.ExecuteAsync(@operator);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("PLC_RAW_TARGET_FORBIDDEN:");
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("PLC_RAW_TARGET_FORBIDDEN:");
        factoryCalls.Should().Be(0);
        client.ConnectCalls.Should().Be(0);
        client.ReadCalls.Should().Be(0);
        client.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task S7AuthoritativeProfile_ShouldSupplyEndpointCpuRackAndSlotToFactory()
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x01]]);
        (string Host, int Port, SiemensCpuType Cpu, int Rack, int Slot)? captured = null;
        var sut = new SiemensS7CommunicationOperator(
            NullLogger<SiemensS7CommunicationOperator>.Instance,
            CreateResolver("S7"),
            (host, port, cpu, rack, slot) =>
            {
                captured = (host, port, cpu, rack, slot);
                return client;
            });
        var @operator = CreateOperator("S7", "Read", "None", "Equal");

        var result = await sut.ExecuteAsync(@operator);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        captured.Should().NotBeNull();
        captured!.Value.Host.Should().Be("127.0.0.1");
        captured.Value.Port.Should().Be(32001);
        captured.Value.Cpu.Should().Be(SiemensCpuType.S71200);
        captured.Value.Rack.Should().Be(0);
        captured.Value.Slot.Should().Be(1);
    }

    [Fact]
    public async Task FinsPollingNone_ShouldPreserveSingleReadBehavior()
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x07], [0x00, 0x08]]);
        var sut = CreateSut("FINS", client, static () => { });
        var @operator = CreateOperator("FINS", "Read", "None", "Equal");

        var result = await sut.ExecuteAsync(@operator);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Value"].Should().Be((ushort)7);
        client.ReadCalls.Should().Be(1);
    }

    [Fact]
    public async Task FinsWaitForValue_ShouldPollUntilMatchedAndMatchBooleanWithOneOrZero()
    {
        var client = new SpyPlcClient(
            BigEndianTransform.Instance,
            [[0x00], [0x01]]);
        var sut = CreateSut("FINS", client, static () => { }, addressOverride: "CIO10.0", dataType: "Boolean");
        var @operator = CreateOperator("FINS", "Read", "WaitForValue", "Equal");
        ReplaceParameter(@operator, "Address", "CIO10.0");
        ReplaceParameter(@operator, "PollingValue", "1");
        ReplaceParameter(@operator, "PollingInterval", 10);
        ReplaceParameter(@operator, "PollingTimeout", 1000);

        var result = await sut.ExecuteAsync(@operator);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.OutputData!["Value"].Should().Be(true);
        result.OutputData["PollingMatched"].Should().Be(true);
        result.OutputData["PollingReadCount"].Should().Be(2);
        client.ReadCalls.Should().Be(2);
    }

    [Fact]
    public async Task FinsWaitForValue_ShouldReturnStableUnifiedTimeoutWithoutBusyLoop()
    {
        var client = new SpyPlcClient(BigEndianTransform.Instance, [[0x00, 0x00]]);
        var sut = CreateSut("FINS", client, static () => { });
        var @operator = CreateOperator("FINS", "Read", "WaitForValue", "Equal");
        ReplaceParameter(@operator, "PollingValue", "1");
        ReplaceParameter(@operator, "PollingInterval", 20);
        ReplaceParameter(@operator, "PollingTimeout", 100);

        var result = await sut.ExecuteAsync(@operator);

        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().StartWith("PLC_POLLING_TIMEOUT:");
        client.ReadCalls.Should().BeInRange(2, 8);
    }

    [Fact]
    public async Task FinsWaitForValue_ShouldPropagateCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var client = new SpyPlcClient(
            BigEndianTransform.Instance,
            [[0x00, 0x00]],
            onRead: cancellation.Cancel);
        var sut = CreateSut("FINS", client, static () => { });
        var @operator = CreateOperator("FINS", "Read", "WaitForValue", "Equal");
        ReplaceParameter(@operator, "PollingValue", "1");
        ReplaceParameter(@operator, "PollingInterval", 100);
        ReplaceParameter(@operator, "PollingTimeout", 1000);

        var execution = sut.ExecuteAsync(@operator, cancellationToken: cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        client.ReadCalls.Should().Be(1);
    }

    private static IOperatorExecutor CreateSut(
        string protocol,
        SpyPlcClient client,
        Action onFactoryCall,
        string? addressOverride = null,
        string dataType = "Word")
    {
        var resolver = CreateResolver(protocol, addressOverride, dataType);
        return protocol switch
        {
            "S7" => new SiemensS7CommunicationOperator(
                NullLogger<SiemensS7CommunicationOperator>.Instance,
                resolver,
                (_, _, _, _, _) =>
                {
                    onFactoryCall();
                    return client;
                }),
            "MC" => new MitsubishiMcCommunicationOperator(
                NullLogger<MitsubishiMcCommunicationOperator>.Instance,
                resolver,
                (_, _) =>
                {
                    onFactoryCall();
                    return client;
                }),
            "FINS" => new OmronFinsCommunicationOperator(
                NullLogger<OmronFinsCommunicationOperator>.Instance,
                resolver,
                (_, _) =>
                {
                    onFactoryCall();
                    return client;
                }),
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, null)
        };
    }

    private static Operator CreateOperator(
        string protocol,
        string operation,
        string pollingMode,
        string pollingCondition)
    {
        var (operatorType, profileId, address) = protocol switch
        {
            "S7" => (OperatorType.SiemensS7Communication, "test-s7-profile", "DB1.DBW100"),
            "MC" => (OperatorType.MitsubishiMcCommunication, "test-mc-profile", "D100"),
            "FINS" => (OperatorType.OmronFinsCommunication, "test-fins-profile", "DM100"),
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, null)
        };

        var @operator = new Operator($"{protocol} Contract", operatorType, 0, 0);
        @operator.AddParameter(CreateParameter("ProfileId", profileId));
        @operator.AddParameter(CreateParameter("Address", address));
        @operator.AddParameter(CreateParameter("Length", 1));
        @operator.AddParameter(CreateParameter("Operation", operation));
        @operator.AddParameter(CreateParameter("PollingMode", pollingMode));
        @operator.AddParameter(CreateParameter("PollingCondition", pollingCondition));
        @operator.AddParameter(CreateParameter("PollingValue", "1"));
        @operator.AddParameter(CreateParameter("PollingTimeout", 1000));
        @operator.AddParameter(CreateParameter("PollingInterval", 10));
        return @operator;
    }

    private static IExecutionResourceProfileResolver CreateResolver(
        string protocol,
        string? addressOverride = null,
        string dataType = "Word")
    {
        var (profileId, serverProtocol, defaultAddress) = protocol switch
        {
            "S7" => ("test-s7-profile", ExecutionPlcProtocols.SiemensS7, "DB1.DBW100"),
            "MC" => ("test-mc-profile", ExecutionPlcProtocols.MitsubishiMc, "D100"),
            "FINS" => ("test-fins-profile", ExecutionPlcProtocols.OmronFins, "DM100"),
            _ => throw new ArgumentOutOfRangeException(nameof(protocol), protocol, null)
        };
        var configurationService = Substitute.For<IConfigurationService>();
        configurationService.GetCurrent().Returns(new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                PlcProfiles =
                [
                    new PlcExecutionResourceProfile
                    {
                        Id = profileId,
                        Enabled = true,
                        Protocol = serverProtocol,
                        Host = "127.0.0.1",
                        Port = 32001,
                        CpuType = "S71200",
                        Rack = 0,
                        Slot = 1,
                        UnitId = 1,
                        Bindings =
                        [
                            new PlcExecutionResourceBinding
                            {
                                Address = addressOverride ?? defaultAddress,
                                DataType = dataType,
                                CanRead = true,
                                CanWrite = true,
                                MaxElementCount = 999
                            }
                        ]
                    }
                ]
            }
        });
        return new ServerExecutionResourceProfileResolver(configurationService);
    }

    private static Parameter CreateParameter(string name, object value) =>
        new(Guid.NewGuid(), name, name, string.Empty, "string", value);

    private static void ReplaceParameter(Operator @operator, string name, object value)
    {
        var existing = @operator.Parameters.Single(parameter => parameter.Name == name);
        existing.SetValue(value);
    }

    private static Task ResetAsync()
    {
        PlcCommunicationOperatorBase.StopHeartbeat();
        PlcCommunicationOperatorBase.ResetConnectionPoolForTesting();
        return Task.CompletedTask;
    }

    private sealed class ToStringSpy
    {
        public int ToStringCalls { get; private set; }

        public override string ToString()
        {
            ToStringCalls++;
            return "1";
        }
    }

    private sealed class SpyPlcClient : IPlcClient
    {
        private readonly Queue<byte[]> _readValues;
        private readonly byte[] _fallbackRead;
        private readonly Action? _onRead;

        public SpyPlcClient(
            IByteTransform byteTransform,
            IEnumerable<byte[]> readValues,
            Action? onRead = null)
        {
            ByteTransform = byteTransform;
            _readValues = new Queue<byte[]>(readValues.Select(value => value.ToArray()));
            _fallbackRead = _readValues.LastOrDefault()?.ToArray() ?? [0x00, 0x00];
            _onRead = onRead;
        }

        public int ConnectCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public byte[]? LastWrittenBytes { get; private set; }
        public string IpAddress => "127.0.0.1";
        public int Port => 32001;
        public bool IsConnected { get; private set; }
        public int ConnectTimeout { get; set; }
        public int ReadTimeout { get; set; }
        public int WriteTimeout { get; set; }
        public string? HeartbeatAddress { get; set; }
        public ReconnectPolicy ReconnectPolicy { get; set; } = new();
        public IByteTransform ByteTransform { get; set; }
        public event EventHandler<ConnectionEventArgs>? Connected { add { } remove { } }
        public event EventHandler<DisconnectionEventArgs>? Disconnected { add { } remove { } }
        public event EventHandler<PlcErrorEventArgs>? ErrorOccurred { add { } remove { } }

        public Task<bool> ConnectAsync(CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            ConnectCalls++;
            IsConnected = true;
            return Task.FromResult(true);
        }

        public Task DisconnectAsync()
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public Task<OperateResult<byte[]>> ReadAsync(
            string address,
            ushort length,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            ReadCalls++;
            _onRead?.Invoke();
            var value = _readValues.Count > 0 ? _readValues.Dequeue() : _fallbackRead;
            return Task.FromResult(OperateResult<byte[]>.Success(value.ToArray()));
        }

        public Task<OperateResult> WriteAsync(
            string address,
            byte[] value,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            WriteCalls++;
            LastWrittenBytes = value.ToArray();
            return Task.FromResult(OperateResult.Success());
        }

        public Task<OperateResult<T>> ReadAsync<T>(string address, CancellationToken ct = default)
            where T : struct => throw new NotSupportedException();

        public Task<OperateResult> WriteAsync<T>(string address, T value, CancellationToken ct = default)
            where T : struct => throw new NotSupportedException();

        public Task<OperateResult<Dictionary<string, byte[]>>> ReadBatchAsync(
            string[] addresses,
            ushort[] lengths,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<OperateResult<string>> ReadStringAsync(
            string address,
            ushort length,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<OperateResult> WriteStringAsync(
            string address,
            string value,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);

        public void Dispose()
        {
            IsConnected = false;
        }
    }
}
