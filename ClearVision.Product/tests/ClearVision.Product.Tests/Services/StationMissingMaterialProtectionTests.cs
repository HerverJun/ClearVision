using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Cameras;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "runtime")]
public sealed class StationMissingMaterialProtectionTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "ClearVisionStationMissingMaterialTests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task StationMode_RealStreamCoordinator_ShouldSupportEnabledDisabledResumeAndDisconnect()
    {
        // 1) Enabled timeout = 1s
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = SilentIndustrialCamera.CreateExternalCameraManager("cam-stn-1", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var (host, _) = await CreateStationHostAsync("stn-timeout", "cam-stn-1", cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1, ConsecutiveFailureStopThreshold = 1 });
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => host.GetSnapshot().State != RuntimeHostState.Running, TimeSpan.FromSeconds(6));
                host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.ProtectionMissingMaterial);
                host.GetSnapshot().SessionErrorCount.Should().Be(0);
            }
        }

        // 2) Disabled timeout = 0 -> stays running, and disconnect still faults cleanly instead of hanging forever
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = SilentIndustrialCamera.CreateExternalCameraManager("cam-stn-2", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var (host, _) = await CreateStationHostAsync("stn-disabled-disc", "cam-stn-2", cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 0, ConsecutiveFailureStopThreshold = 1 });
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-stn-2").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                await Task.Delay(1100);
                host.GetSnapshot().State.Should().Be(RuntimeHostState.Running, "timeout=0 must keep running while camera is online");

                camera.SimulateDisconnect();
                await WaitUntilAsync(() => host.GetSnapshot().State == RuntimeHostState.Faulted, TimeSpan.FromSeconds(5));
                host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.CameraStreamLost);
            }
        }

        // 3) Material resumes mid-wait -> resets timer and executes frames
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = SilentIndustrialCamera.CreateExternalCameraManager("cam-stn-3", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var (host, _) = await CreateStationHostAsync("stn-resume", "cam-stn-3", cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 3, ConsecutiveFailureStopThreshold = 2 });
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-stn-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await WaitUntilAsync(() => host.GetSnapshot().SessionOkCount >= 1 && stream.SnapshotStreamUsage("cam-stn-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await WaitUntilAsync(() => host.GetSnapshot().SessionOkCount >= 2 && stream.SnapshotStreamUsage("cam-stn-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await WaitUntilAsync(() => host.GetSnapshot().SessionOkCount >= 3, TimeSpan.FromSeconds(10));
                host.GetSnapshot().State.Should().Be(RuntimeHostState.Running);
                host.GetSnapshot().SessionOkCount.Should().BeGreaterOrEqualTo(3);
                await host.StopAsync();
            }
        }

        // 4) Camera disconnects during short slice (<2s probe) -> must fault with CameraStreamLost + CAMERA_DISCONNECTED alarm (P1-1)
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = SilentIndustrialCamera.CreateExternalCameraManager("cam-stn-4", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var (host, alarms) = await CreateStationHostAsync("stn-disc-5s", "cam-stn-4", cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 5, ConsecutiveFailureStopThreshold = 1 });
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-stn-4").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                camera.SimulateDisconnect();
                await WaitUntilAsync(() => host.GetSnapshot().State == RuntimeHostState.Faulted, TimeSpan.FromSeconds(15));
                host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.CameraStreamLost);
                alarms.Should().Contain(a => a.IsCritical && a.Code == "CAMERA_DISCONNECTED");
            }
        }
    }

    [Fact]
    public async Task StationMode_SoftwareAndPhotoelectricTrigger_ShouldApplySettingsAndTreatTriggerTimeoutAsMissingMaterial()
    {
        // 1) Software trigger applies Exposure/Gain/PixelFormat/SoftwareTrigger before acquiring
        {
            var camera = Substitute.For<IIndustrialCamera>();
            camera.IsConnected.Returns(true);
            camera.AcquireSingleFrameAsync().Returns(Task.FromResult(new byte[] { 1, 2, 3, 4 }));
            var lease = Substitute.For<ICameraLease>();
            lease.Camera.Returns(camera);
            var binding = new CameraBindingConfig
            {
                Id = "cam-sw-1",
                SerialNumber = "SN-SW-1",
                IsEnabled = true,
                TriggerMode = "Software",
                ExposureTimeUs = 4500,
                GainDb = 6.5,
                PixelFormat = "Mono8"
            };
            var cameraManager = Substitute.For<ICameraManager>();
            cameraManager.GetBindings().Returns([binding]);
            cameraManager.AcquireByBindingLeaseAsync("cam-sw-1", Arg.Any<CancellationToken>()).Returns(lease);

            var (host, _) = await CreateStationHostAsync("stn-sw-settings", "cam-sw-1", cameraManager, null,
                new RuntimeConfig { ApplyProtectionRules = true, StopOnConsecutiveNg = 1 }, emitNg: true);
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => host.GetSnapshot().State != RuntimeHostState.Running, TimeSpan.FromSeconds(5));
                await camera.Received().SetExposureTimeAsync(4500);
                await camera.Received().SetGainAsync(6.5);
                await camera.Received().SetPixelFormatAsync(CameraPixelFormat.Mono8);
                await camera.Received().SetTriggerModeAsync(CameraTriggerMode.Software, null);
            }
        }

        // 2) Photoelectric trigger timeout -> ProtectionMissingMaterial without Error result
        {
            var camera = Substitute.For<IIndustrialCamera>();
            camera.IsConnected.Returns(true);
            var binding = new CameraBindingConfig
            {
                Id = "cam-pe-1",
                SerialNumber = "SN-PE-1",
                IsEnabled = true,
                TriggerMode = "Software",
                SoftwareTriggerSource = "EnterPhotoelectric",
                EnterPhotoelectricTimeoutMs = 200
            };
            var cameraManager = Substitute.For<ICameraManager>();
            cameraManager.GetBindings().Returns([binding]);
            var triggerService = Substitute.For<ITriggerInputService>();
            triggerService.WaitForEnterPhotoelectricAsync(Arg.Any<EnterPhotoelectricTriggerOptions>(), Arg.Any<CancellationToken>())
                .Returns(async Task<TriggerInputEvent> (callInfo) =>
                {
                    await Task.Delay(150, callInfo.Arg<CancellationToken>());
                    throw new TimeoutException("photoelectric wait timeout");
                });

            var (host, _) = await CreateStationHostAsync("stn-pe-timeout", "cam-pe-1", cameraManager, null,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1, ConsecutiveFailureStopThreshold = 1 },
                triggerInputService: triggerService);
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => host.GetSnapshot().State != RuntimeHostState.Running, TimeSpan.FromSeconds(6));
                host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.ProtectionMissingMaterial);
                host.GetSnapshot().SessionErrorCount.Should().Be(0);
            }
        }
    }

    private async Task<(RuntimeHost Host, List<RuntimeAlarmNotification> Alarms)> CreateStationHostAsync(
        string name,
        string cameraId,
        ICameraManager cameraManager,
        ICameraFrameStreamCoordinator? streamCoordinator,
        RuntimeConfig runtimeConfig,
        bool emitNg = false,
        ITriggerInputService? triggerInputService = null)
    {
        Directory.CreateDirectory(_tempRoot);
        var projectId = Guid.NewGuid();
        var camOpId = Guid.NewGuid();
        var judgeOpId = Guid.NewGuid();
        var portId = Guid.NewGuid();

        var project = new ProjectDto
        {
            Id = projectId,
            Name = name,
            PersistenceRevision = 1,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "station-flow",
                DecisionConfiguration = new DecisionConfiguration
                {
                    FinalDecisionBinding = new FinalDecisionBinding
                    {
                        SourceOperatorId = judgeOpId,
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
                        Id = camOpId,
                        Name = "CameraAcquire",
                        Type = OperatorType.ImageAcquisition,
                        Parameters =
                        [
                            new ParameterDto { Name = "SourceType", Value = "Camera" },
                            new ParameterDto { Name = "CameraId", Value = cameraId }
                        ]
                    },
                    new OperatorDto
                    {
                        Id = judgeOpId,
                        Name = "Judgment",
                        Type = OperatorType.ResultJudgment,
                        OutputPorts = [new PortDto { Id = portId, Name = "JudgmentResult", Direction = PortDirection.Output, DataType = PortDataType.String }]
                    }
                ]
            }
        };

        var exporter = new RuntimePackageExporter(Substitute.For<IOperatorFactory>(), NullLogger<RuntimePackageExporter>.Instance);
        var export = await exporter.ExportAsync(new RuntimePackageExportRequest
        {
            Project = project,
            TargetRootDirectory = Path.Combine(_tempRoot, name),
            RuntimeConfig = runtimeConfig
        });

        var flowService = Substitute.For<IFlowExecutionService>();
        flowService.ValidateSnapshot(Arg.Any<ExecutionSnapshot>()).Returns(new FlowValidationResult { IsValid = true });
        flowService.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>?>(),
                Arg.Any<ProjectVariableExecutionContext>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 5,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = emitNg ? "NG" : "OK" }
            }));

        var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
        var host = RuntimeHost.CreateForDirectExecution(
            flowService,
            loader,
            new RuntimeResultNormalizer(),
            NullLogger<RuntimeHost>.Instance,
            cameraManager: cameraManager,
            streamCoordinator: streamCoordinator,
            triggerInputService: triggerInputService);
        var alarms = new List<RuntimeAlarmNotification>();
        host.AlarmRaised += a => alarms.Add(a);
        await host.LoadPackageAsync(export.PackageRootPath, RuntimePathTrustMode.UserInteractiveSelection);
        return (host, alarms);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        predicate().Should().BeTrue("expected runtime condition within timeout");
    }
}
