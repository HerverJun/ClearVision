using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Operators;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "product")]
public sealed class TcpAndPlcContractPhase1Tests
{
    [Theory]
    [InlineData(OperatorType.SiemensS7Communication)]
    [InlineData(OperatorType.MitsubishiMcCommunication)]
    [InlineData(OperatorType.OmronFinsCommunication)]
    public void PlcOperators_MetadataAndCreatedInstance_ShouldExposeValueAnyOutputPort(OperatorType operatorType)
    {
        var factory = new OperatorFactory();
        var metadata = factory.GetMetadata(operatorType);
        metadata.Should().NotBeNull();

        metadata!.OutputPorts.Select(p => p.Name).Should().ContainInOrder("Response", "Status", "Value");
        var valuePort = metadata.OutputPorts.Single(p => p.Name == "Value");
        valuePort.DisplayName.Should().Be("解析值");
        valuePort.DataType.Should().Be(PortDataType.Any);
        valuePort.Description.Should().NotBeNullOrWhiteSpace();

        var created = factory.CreateOperator(operatorType, "plc-node", 0, 0);
        created.OutputPorts.Should().ContainSingle(p => p.Name == "Value" && p.DataType == PortDataType.Any);
    }

    [Fact]
    public async Task TcpOperator_WithProfileResolver_ShouldRejectMissingProfileInValidateAndExecute()
    {
        var manager = Substitute.For<ITcpDeviceManager>();
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveTcp("missing-profile", "SendAndReceive").Returns(
            ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Reject(
                "RESOURCE_TCP_PROFILE_NOT_FOUND",
                "The requested server TCP profile does not exist."));

        var sut = new TcpCommunicationOperator(
            NullLogger<TcpCommunicationOperator>.Instance,
            manager,
            resolver);
        var op = CreateTcpOperator("missing-profile", "SendAndReceive");

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("RESOURCE_TCP_PROFILE_NOT_FOUND:");

        var execution = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" });
        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().StartWith("RESOURCE_TCP_PROFILE_NOT_FOUND:");
        await manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TcpOperator_WithProfileResolver_ShouldRejectDisabledProfileInValidateAndExecute()
    {
        var manager = Substitute.For<ITcpDeviceManager>();
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveTcp("disabled-profile", "SendAndReceive").Returns(
            ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Reject(
                "RESOURCE_TCP_PROFILE_DISABLED",
                "The requested server TCP profile is disabled."));

        var sut = new TcpCommunicationOperator(
            NullLogger<TcpCommunicationOperator>.Instance,
            manager,
            resolver);
        var op = CreateTcpOperator("disabled-profile", "SendAndReceive");

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("RESOURCE_TCP_PROFILE_DISABLED:");

        var execution = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" });
        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().StartWith("RESOURCE_TCP_PROFILE_DISABLED:");
        await manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TcpOperator_WithProfileResolver_ShouldRejectUnauthorizedOperationInValidateAndExecute()
    {
        var manager = Substitute.For<ITcpDeviceManager>();
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveTcp("read-only-tcp", "SendOnly").Returns(
            ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Reject(
                "RESOURCE_TCP_OPERATION_NOT_AUTHORIZED",
                "The requested TCP operation is not authorized by the server profile."));

        var sut = new TcpCommunicationOperator(
            NullLogger<TcpCommunicationOperator>.Instance,
            manager,
            resolver);
        var op = CreateTcpOperator("read-only-tcp", "SendOnly");

        var validation = sut.ValidateParameters(op);
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED:");

        var execution = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" });
        execution.IsSuccess.Should().BeFalse();
        execution.ErrorMessage.Should().StartWith("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED:");
        await manager.DidNotReceive().SendAsync(Arg.Any<string>(), Arg.Any<TcpDeviceSendRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TcpOperator_WithProfileResolver_ShouldAllowAuthorizedProfileAndOperationAndKeepProfileReceiveEndMode()
    {
        var manager = Substitute.For<ITcpDeviceManager>();
        TcpDeviceSendRequest? captured = null;
        manager
            .SendAsync("robot-1", Arg.Do<TcpDeviceSendRequest>(r => captured = r), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(TcpDeviceSendResult.Ok("ok", "ACK", bytesReceived: 3)));

        var profile = new TcpCommunicationProfile
        {
            Id = "robot-1",
            Name = "Robot 1",
            Enabled = true,
            Mode = TcpCommunicationProfile.ModeClient,
            RemoteHost = "127.0.0.1",
            RemotePort = 9000,
            AllowedOperations = [TcpCommunicationProfile.OperationSendAndReceive]
        };

        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveTcp("robot-1", "SendAndReceive").Returns(
            ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Allow(
                new ResolvedTcpExecutionResource("robot-1", profile)));

        var sut = new TcpCommunicationOperator(
            NullLogger<TcpCommunicationOperator>.Instance,
            manager,
            resolver);
        var op = CreateTcpOperator("robot-1", "SendAndReceive");
        op.AddParameter(TestHelpers.CreateParameter("ReceiveEndMode", "Profile", "enum"));

        sut.ValidateParameters(op).IsValid.Should().BeTrue();

        var execution = await sut.ExecuteAsync(op, new Dictionary<string, object> { ["Data"] = "PING" });
        execution.IsSuccess.Should().BeTrue(execution.ErrorMessage);
        captured.Should().NotBeNull();
        captured!.ReceiveEndModeOverride.Should().BeNull();
        resolver.Received(2).ResolveTcp("robot-1", "SendAndReceive");
    }

    [Fact]
    public void TcpOperator_DiRegistration_ShouldUnambiguouslySelectThreeArgConstructorWithProfileResolver()
    {
        var manager = Substitute.For<ITcpDeviceManager>();
        var resolver = Substitute.For<IExecutionResourceProfileResolver>();
        resolver.ResolveTcp("di-profile", "ReceiveOnly").Returns(
            ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Reject(
                "RESOURCE_TCP_OPERATION_NOT_AUTHORIZED",
                "Operation not allowed."));

        var services = new ServiceCollection();
        services.AddSingleton<ILogger<TcpCommunicationOperator>>(NullLogger<TcpCommunicationOperator>.Instance);
        services.AddSingleton(manager);
        services.AddSingleton(resolver);
        services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(IOperatorExecutor), typeof(TcpCommunicationOperator)));

        using var provider = services.BuildServiceProvider();
        var executor = provider.GetServices<IOperatorExecutor>()
            .OfType<TcpCommunicationOperator>()
            .Single();

        var validation = executor.ValidateParameters(CreateTcpOperator("di-profile", "ReceiveOnly"));
        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith("RESOURCE_TCP_OPERATION_NOT_AUTHORIZED:");
        resolver.Received(1).ResolveTcp("di-profile", "ReceiveOnly");
    }

    [Fact]
    public void TcpOperator_LegacyTwoArgConstructor_ShouldRemainCompatibleForStaticValidation()
    {
        var manager = Substitute.For<ITcpDeviceManager>();
        var sut = new TcpCommunicationOperator(NullLogger<TcpCommunicationOperator>.Instance, manager);
        var op = CreateTcpOperator("legacy-profile", "SendAndReceive");

        sut.ValidateParameters(op).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ImageAcquisitionOperator_Metadata_ShouldDocumentGlobalCameraBindingPrecedence()
    {
        var metadata = new OperatorFactory().GetMetadata(OperatorType.ImageAcquisition);
        metadata.Should().NotBeNull();

        foreach (var paramName in new[] { "ExposureTime", "Gain", "TriggerMode" })
        {
            var param = metadata!.Parameters.Single(p => p.Name == paramName);
            param.Description.Should().Contain("相机模式下运行时以全局相机绑定配置为准，节点处该值不覆盖全局配置");
        }
    }

    private static Operator CreateTcpOperator(string profileId, string operation)
    {
        var op = new Operator("tcp-contract-test", OperatorType.TcpCommunication, 0, 0);
        op.AddParameter(TestHelpers.CreateParameter("ProfileId", profileId, "string"));
        op.AddParameter(TestHelpers.CreateParameter("Operation", operation, "enum"));
        return op;
    }
}
