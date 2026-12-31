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
        missingRes.Message.Should().Contain("RESOURCE_PLC_PROFILE_NOT_FOUND");

        // Executor throws exception -> must be caught and reported as Succeeded=false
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
        faultRes.Message.Should().Contain("Simulated socket fault");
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

        var mbResult = await sut.TryWriteProtectionStopAsync(new ProtectionStopOutputRequest(
            "mb-alarm", "10", "1", "ProtectionMissingMaterial"));
        mbResult.Attempted.Should().BeTrue();
        mbResult.Succeeded.Should().BeTrue();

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
