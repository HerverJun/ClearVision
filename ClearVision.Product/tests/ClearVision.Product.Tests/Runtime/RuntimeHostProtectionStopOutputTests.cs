using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Runtime;

[TestClassification(TestDomain.General, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "runtime", Suites = "ServicesRegression")]
public sealed class RuntimeHostProtectionStopOutputTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"cv-station-stop-output-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(ProtectionStopOutputStatuses.Failed, "PROTECTION_STOP_PLC_OUTPUT_FAILED")]
    [InlineData(ProtectionStopOutputStatuses.Unknown, "PROTECTION_STOP_PLC_OUTPUT_UNKNOWN")]
    public async Task StartCameraRunAsync_WhenProtectionStopPlcOutputFailsOrUnknown_ShouldRaiseCriticalAlarmAndRecordDecision(
        string outputStatus,
        string expectedAlarmCode)
    {
        Directory.CreateDirectory(_root);
        var projectId = Guid.NewGuid();
        var cameraOperatorId = Guid.NewGuid();
        var judgmentOperatorId = Guid.NewGuid();
        var portId = Guid.NewGuid();

        var project = new ProjectDto
        {
            Id = projectId,
            Name = "StationStopOutputFeedbackProject",
            PersistenceRevision = 3,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "station-stop-output-flow",
                DecisionConfiguration = new DecisionConfiguration
                {
                    FinalDecisionBinding = new FinalDecisionBinding
                    {
                        SourceOperatorId = judgmentOperatorId,
                        SourceOutputPortId = portId,
                        SourceOutputName = "JudgmentResult",
                        DataType = DecisionValueType.String,
                        Rule = DecisionInterpretationRule.StringMap,
                        OkValue = "OK",
                        NgValue = "NG"
                    }
                },
                Operators =
                [
                    new OperatorDto
                    {
                        Id = cameraOperatorId,
                        Name = "CameraAcquire",
                        Type = OperatorType.ImageAcquisition,
                        Parameters =
                        [
                            new ParameterDto { Name = "SourceType", Value = "Camera" },
                            new ParameterDto { Name = "CameraId", Value = "cam-line-1" }
                        ]
                    },
                    new OperatorDto
                    {
                        Id = judgmentOperatorId,
                        Name = "Judgment",
                        Type = OperatorType.ResultJudgment,
                        OutputPorts = [new PortDto { Id = portId, Name = "JudgmentResult", Direction = PortDirection.Output, DataType = PortDataType.String }]
                    }
                ]
            }
        };

        var exporter = new RuntimePackageExporter(
            Substitute.For<IOperatorFactory>(),
            NullLogger<RuntimePackageExporter>.Instance);
        var exportResult = await exporter.ExportAsync(new RuntimePackageExportRequest
        {
            Project = project,
            TargetRootDirectory = _root,
            CreatedBy = "tester",
            RuntimeConfig = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 1,
                MissingMaterialTimeoutSeconds = 0,
                ProtectionStopPlcProfileId = "plc-main",
                ProtectionStopPlcAddress = "DB1.DBW10",
                ProtectionStopPlcValue = "1"
            }
        });

        var flowService = Substitute.For<IFlowExecutionService>();
        flowService.ValidateSnapshot(Arg.Any<ExecutionSnapshot>()).Returns(new FlowValidationResult { IsValid = true });
        flowService.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<ProjectVariableExecutionContext>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 4,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "NG" },
                OperatorResults =
                [
                    new OperatorExecutionResult
                    {
                        OperatorId = judgmentOperatorId,
                        OperatorName = "Judgment",
                        IsSuccess = true,
                        OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "NG" }
                    }
                ]
            });

        var camera = Substitute.For<ICamera>();
        camera.IsConnected.Returns(true);
        camera.AcquireSingleFrameAsync().Returns([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var lease = Substitute.For<ICameraLease>();
        lease.Camera.Returns(camera);

        var binding = new CameraBindingConfig
        {
            Id = "cam-line-1",
            IsEnabled = true,
            SerialNumber = "SN-01",
            TriggerMode = "Software"
        };
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns([binding]);
        cameraManager.FindBinding("cam-line-1").Should().BeSameAs(binding);
        cameraManager.AcquireByBindingLeaseAsync("cam-line-1", Arg.Any<CancellationToken>()).Returns(lease);

        var protectionWriter = Substitute.For<IProtectionStopOutputWriter>();
        if (outputStatus == ProtectionStopOutputStatuses.Unknown)
        {
            protectionWriter.TryWriteProtectionStopAsync(Arg.Any<ProtectionStopOutputRequest>(), Arg.Any<CancellationToken>())
                .Returns<Task<ProtectionStopOutputResult>>(_ => throw new TimeoutException("PLC write socket timeout"));
        }
        else
        {
            protectionWriter.TryWriteProtectionStopAsync(Arg.Any<ProtectionStopOutputRequest>(), Arg.Any<CancellationToken>())
                .Returns(new ProtectionStopOutputResult(
                    Attempted: true,
                    Succeeded: false,
                    Message: "仅软件已停机，PLC 停机输出写入失败（点位不可写）",
                    Status: ProtectionStopOutputStatuses.Failed));
        }

        var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
        await using var host = RuntimeHost.CreateForDirectExecution(
            flowService,
            loader,
            new RuntimeResultNormalizer(),
            NullLogger<RuntimeHost>.Instance,
            cameraManager: cameraManager,
            protectionStopOutputWriter: protectionWriter);

        var alarms = new List<RuntimeAlarmNotification>();
        host.AlarmRaised += alarm => alarms.Add(alarm);

        await host.LoadPackageAsync(exportResult.PackageRootPath, RuntimePathTrustMode.UserInteractiveSelection);
        await host.StartCameraRunAsync();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.GetSnapshot().State == RuntimeHostState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        host.GetSnapshot().State.Should().Be(RuntimeHostState.Loaded);
        host.LastProtectionStopDecision.Should().NotBeNull();
        host.LastProtectionStopDecision!.ProtectionStopOutputStatus.Should().Be(outputStatus);
        host.LastProtectionStopDecision.RecoveryAction.Should().Contain("人工确认");
        alarms.Should().Contain(a => a.IsCritical && a.Code == expectedAlarmCode);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
