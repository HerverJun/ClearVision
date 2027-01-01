using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.DependencyInjection;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "communication", Suites = "ServicesRegression")]
public sealed class PlcProtectionStopOutputWriterTests
{
    [Fact]
    public async Task TryWriteProtectionStopAsync_WhenNotConfigured_ShouldReturnNotAttemptedAndSucceeded()
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        var sut = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance);

        var result = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            PlcProfileId: null,
            PlcAddress: null,
            PlcValue: null,
            StopReasonCode: "ProtectionConsecutiveNg"));

        result.Attempted.Should().BeFalse();
        result.Succeeded.Should().BeTrue();
        result.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.NotConfigured);
    }

    [Fact]
    public async Task TryWriteProtectionStopAsync_WhenHalfConfigured_ShouldReturnFailedWithoutThrowing()
    {
        var sut = new PlcProtectionStopOutputWriter(
            Substitute.For<IExecutionResourceProfileResolver>(),
            NullLogger<PlcProtectionStopOutputWriter>.Instance);

        var result = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            PlcProfileId: "plc-s7",
            PlcAddress: "",
            PlcValue: "1",
            StopReasonCode: "ProtectionConsecutiveNg"));

        result.Attempted.Should().BeTrue();
        result.Succeeded.Should().BeFalse();
        result.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Failed);
        result.Message.Should().Contain("不完整");
    }

    [Fact]
    public async Task TryWriteProtectionStopAsync_WhenEndpointMissingOrExecutorThrows_ShouldReturnFailedWithoutThrowing()
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolvePlcEndpoint("missing-plc").Returns(
            ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Reject(
                "RESOURCE_PLC_PROFILE_NOT_FOUND",
                "Profile not found."));

        var sut = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance);

        var missingRes = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "missing-plc", "DB1.DBX0.0", "true", "ProtectionConsecutiveNg"));
        missingRes.Attempted.Should().BeTrue();
        missingRes.Succeeded.Should().BeFalse();
        missingRes.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Failed);
        missingRes.Message.Should().Contain("RESOURCE_PLC_PROFILE_NOT_FOUND");

        // Executor throws exception -> must be caught and reported as Unknown (actual machine state uncertain)
        resolver.ResolvePlcEndpoint("s7-err").Returns(
            ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Allow(
                new ResolvedPlcEndpoint("s7-err", "S7", ExecutionPlcProtocols.SiemensS7, "127.0.0.1", 102, "S71200", 0, 1, 0, "Default", "", 0)));
        var throwingExecutor = Substitute.For<IOperatorExecutor>();
        throwingExecutor
            .ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns<Task<OperatorExecutionOutput>>(_ => throw new InvalidOperationException("Simulated socket fault"));

        var sutWithThrow = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance,
            null,
            NullLoggerFactory.Instance,
            _ => throwingExecutor);

        var faultRes = await sutWithThrow.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "s7-err", "DB1.DBX0.0", "true", "ProtectionMissingMaterial"));
        faultRes.Attempted.Should().BeTrue();
        faultRes.Succeeded.Should().BeFalse();
        faultRes.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Unknown);
        faultRes.Message.Should().Contain("Simulated socket fault");
        faultRes.Message.Should().Contain("实际设备停机状态未知");
    }

    [Fact]
    public async Task TryWriteProtectionStopAsync_WhenWriteTimesOutOrPermissionDenied_ShouldDistinguishUnknownFromFailed()
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolvePlcEndpoint("s7-1").Returns(
            ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Allow(
                new ResolvedPlcEndpoint("s7-1", "S7", ExecutionPlcProtocols.SiemensS7, "127.0.0.1", 102, "S71200", 0, 1, 0, "Default", "", 0)));

        var slowExecutor = Substitute.For<IOperatorExecutor>();
        slowExecutor
            .ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(async Task<OperatorExecutionOutput> (callInfo) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, callInfo.Arg<CancellationToken>());
                return OperatorExecutionOutput.Success([]);
            });

        var timeoutSut = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance,
            null,
            NullLoggerFactory.Instance,
            _ => slowExecutor,
            writeTimeoutMs: 50);

        var timeoutRes = await timeoutSut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "s7-1", "DB1.DBX0.0", "1", "ProtectionConsecutiveNg"));
        timeoutRes.Attempted.Should().BeTrue();
        timeoutRes.Succeeded.Should().BeFalse();
        timeoutRes.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Unknown);
        timeoutRes.Message.Should().Contain("超时");
        timeoutRes.Message.Should().Contain("实际设备停机状态未知");

        var deniedExecutor = Substitute.For<IOperatorExecutor>();
        deniedExecutor
            .ExecuteAsync(Arg.Any<Operator>(), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(OperatorExecutionOutput.Failure("RESOURCE_PLC_WRITE_FORBIDDEN: address is read-only")));

        var deniedSut = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance,
            null,
            NullLoggerFactory.Instance,
            _ => deniedExecutor);

        var deniedRes = await deniedSut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "s7-1", "DB1.DBX0.0", "1", "ProtectionConsecutiveNg"));
        deniedRes.Attempted.Should().BeTrue();
        deniedRes.Succeeded.Should().BeFalse();
        deniedRes.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Failed);
        deniedRes.Message.Should().Contain("RESOURCE_PLC_WRITE_FORBIDDEN");
    }

    [Fact]
    public async Task TryWriteProtectionStopAsync_ShouldDispatchS7AndModbusThroughAuthorizedOperators()
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolvePlcEndpoint("s7-alarm").Returns(
            ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Allow(
                new ResolvedPlcEndpoint("s7-alarm", "S7", ExecutionPlcProtocols.SiemensS7, "127.0.0.1", 102, "S71200", 0, 1, 0, "Default", "", 0)));
        resolver.ResolvePlcEndpoint("mb-alarm").Returns(
            ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Allow(
                new ResolvedPlcEndpoint("mb-alarm", "Modbus", ExecutionPlcProtocols.ModbusTcp, "127.0.0.1", 502, "", 0, 0, 1, "Default", "", 0)));
        resolver.ResolvePlc("mb-alarm", Arg.Is<PlcExecutionResourceRequest>(r => r.Operation == "WriteSingle"))
            .Returns(ExecutionResourceProfileResolution<ResolvedPlcExecutionResource>.Allow(
                new ResolvedPlcExecutionResource("mb-alarm", ExecutionPlcProtocols.ModbusTcp, "127.0.0.1", 502, "", 0, 0, 1, "10", "WriteSingle", "Bool", 1)));

        var capturedOperators = new List<Operator>();
        var executor = Substitute.For<IOperatorExecutor>();
        executor
            .ExecuteAsync(Arg.Do<Operator>(op => capturedOperators.Add(op)), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object> { ["Status"] = true })));

        var sut = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance,
            null,
            NullLoggerFactory.Instance,
            _ => executor);

        var s7Result = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "s7-alarm", "V0.0", "true", "ProtectionConsecutiveNg"));
        s7Result.Attempted.Should().BeTrue();
        s7Result.Succeeded.Should().BeTrue();
        s7Result.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Succeeded);
        s7Result.Message.Should().Contain("现场联锁");

        var mbResult = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "mb-alarm", "10", "1", "ProtectionMissingMaterial"));
        mbResult.Attempted.Should().BeTrue();
        mbResult.Succeeded.Should().BeTrue();
        mbResult.EffectiveStatus.Should().Be(ProtectionStopOutputStatuses.Succeeded);

        capturedOperators.Should().HaveCount(2);
        capturedOperators[0].Type.Should().Be(OperatorType.SiemensS7Communication);
        capturedOperators[0].Parameters.Single(p => p.Name == "Address").GetValue().Should().Be("V0.0");
        capturedOperators[0].Parameters.Single(p => p.Name == "Operation").GetValue().Should().Be("Write");
        capturedOperators[0].Parameters.Single(p => p.Name == "WriteValue").GetValue().Should().Be("true");

        capturedOperators[1].Type.Should().Be(OperatorType.ModbusCommunication);
        capturedOperators[1].Parameters.Single(p => p.Name == "RegisterAddress").GetValue().Should().Be(10);
        capturedOperators[1].Parameters.Single(p => p.Name == "FunctionCode").GetValue().Should().Be("WriteSingle");
        capturedOperators[1].Parameters.Single(p => p.Name == "WriteValue").GetValue().Should().Be("1");
    }

    [Fact]
    public async Task TryWriteProtectionStopAsync_WhenPlcValueEmpty_ShouldDefaultToOne()
    {
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolvePlcEndpoint("s7-alarm").Returns(
            ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Allow(
                new ResolvedPlcEndpoint("s7-alarm", "S7", ExecutionPlcProtocols.SiemensS7, "127.0.0.1", 102, "S71200", 0, 1, 0, "Default", "", 0)));

        var capturedOperators = new List<Operator>();
        var executor = Substitute.For<IOperatorExecutor>();
        executor
            .ExecuteAsync(Arg.Do<Operator>(op => capturedOperators.Add(op)), Arg.Any<Dictionary<string, object>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object> { ["Status"] = true })));

        var sut = new PlcProtectionStopOutputWriter(
            resolver,
            NullLogger<PlcProtectionStopOutputWriter>.Instance,
            null,
            NullLoggerFactory.Instance,
            _ => executor);

        var result = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "s7-alarm", "DB1.DBX0.0", "   ", "ProtectionConsecutiveNg"));

        result.Attempted.Should().BeTrue();
        result.Succeeded.Should().BeTrue();
        capturedOperators.Should().ContainSingle();
        capturedOperators[0].Parameters.Single(p => p.Name == "WriteValue").GetValue().Should().Be("1");
    }

    [Fact]
    public void AddCommunicationProtectionOutputWriter_ShouldRegisterPlcProtectionStopOutputWriter()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Substitute.For<IExecutionResourceProfileResolver>());
        services.AddLogging();

        services.AddCommunicationProtectionOutputWriter();

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IProtectionStopOutputWriter>().Should().BeOfType<PlcProtectionStopOutputWriter>();
    }
}
