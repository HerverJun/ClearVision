using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Runtime;

[TestClassification(TestDomain.Runtime, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "runtime")]
public sealed class RuntimeHostTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "clearvision-runtime-host-m4-tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task StartCameraRunAsync_WhenConsecutiveNgReachesThreshold_ShouldStopAndWriteProtectionOutput()
    {
        Directory.CreateDirectory(_root);
        var projectId = Guid.NewGuid();
        var cameraOperatorId = Guid.NewGuid();
        var judgmentOperatorId = Guid.NewGuid();
        var portId = Guid.NewGuid();

        var project = new ProjectDto
        {
            Id = projectId,
            Name = "CameraProtectionProject",
            PersistenceRevision = 4,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "camera-flow",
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
            RuntimeConfig = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 2,
                ProtectionStopPlcProfileId = "plc-main",
                ProtectionStopPlcAddress = "DB1.DBW10",
                ProtectionStopPlcValue = "99"
            },
            StorageConfig = new StorageConfig
            {
                RetentionDays = 7,
                MinFreeSpaceGb = 2
            }
        });

        exportResult.Manifest.ProjectId.Should().Be(projectId);
        exportResult.Manifest.PackageVersion.Should().Be("1.0.4");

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

        var cameraBinding = new CameraBindingConfig
        {
            Id = "cam-line-1",
            IsEnabled = true,
            SerialNumber = "SN-01",
            TriggerMode = "Software"
        };
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns([cameraBinding]);
        cameraManager.FindBinding("cam-line-1").Should().BeSameAs(cameraBinding);
        cameraManager.AcquireByBindingLeaseAsync("cam-line-1", Arg.Any<CancellationToken>()).Returns(lease);

        var protectionWriter = Substitute.For<IProtectionStopOutputWriter>();
        protectionWriter.TryWriteProtectionStopAsync(Arg.Any<ProtectionStopOutputRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProtectionStopOutputResult(true, true, "OK"));

        var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
        await using var host = RuntimeHost.CreateForDirectExecution(
            flowService,
            loader,
            new RuntimeResultNormalizer(),
            NullLogger<RuntimeHost>.Instance,
            cameraManager: cameraManager,
            protectionStopOutputWriter: protectionWriter);

        var raisedAlarms = new List<RuntimeAlarmNotification>();
        host.AlarmRaised += alarm => raisedAlarms.Add(alarm);

        await host.LoadPackageAsync(exportResult.PackageRootPath, RuntimePathTrustMode.UserInteractiveSelection);
        host.IsCameraModeLoaded.Should().BeTrue();

        await host.StartCameraRunAsync();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.GetSnapshot().State == RuntimeHostState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(30);
        }

        host.GetSnapshot().State.Should().Be(RuntimeHostState.Loaded);
        host.GetSnapshot().SessionNgCount.Should().Be(2);
        host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.ProtectionConsecutiveNg);
        raisedAlarms.Should().Contain(a => a.IsCritical);
        await cameraManager.Received(2).AcquireByBindingLeaseAsync("cam-line-1", Arg.Any<CancellationToken>());
        await camera.Received(2).AcquireSingleFrameAsync();
        await protectionWriter.Received(1).TryWriteProtectionStopAsync(
            Arg.Is<ProtectionStopOutputRequest>(r =>
                r.PlcProfileId == "plc-main" &&
                r.PlcAddress == "DB1.DBW10" &&
                r.PlcValue == "99"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartCameraRunAsync_WhenCameraAcquireFailsToThreshold_ShouldTransitionHostToFaultedWithStopReason()
    {
        Directory.CreateDirectory(_root);
        var projectId = Guid.NewGuid();
        var cameraOperatorId = Guid.NewGuid();
        var judgmentOperatorId = Guid.NewGuid();
        var portId = Guid.NewGuid();

        var project = new ProjectDto
        {
            Id = projectId,
            Name = "CameraFaultProject",
            PersistenceRevision = 5,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "camera-fault-flow",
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
            TargetRootDirectory = Path.Combine(_root, "fault-pkg"),
            RuntimeConfig = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 0,
                ConsecutiveFailureStopThreshold = 2,
                ProtectionStopPlcProfileId = "plc-main",
                ProtectionStopPlcAddress = "DB1.DBW12",
                ProtectionStopPlcValue = "88"
            }
        });

        var flowService = Substitute.For<IFlowExecutionService>();
        flowService.ValidateSnapshot(Arg.Any<ExecutionSnapshot>()).Returns(new FlowValidationResult { IsValid = true });

        var camera = Substitute.For<ICamera>();
        camera.IsConnected.Returns(false);
        camera.AcquireSingleFrameAsync().Returns<byte[]>(_ => throw new InvalidOperationException("Camera stream disconnected"));
        var lease = Substitute.For<ICameraLease>();
        lease.Camera.Returns(camera);

        var cameraBinding = new CameraBindingConfig
        {
            Id = "cam-line-1",
            IsEnabled = true,
            SerialNumber = "SN-01",
            TriggerMode = "Software"
        };
        var cameraManager = Substitute.For<ICameraManager>();
        cameraManager.GetBindings().Returns([cameraBinding]);
        cameraManager.GetCamera("cam-line-1").Returns(camera);
        cameraManager.AcquireByBindingLeaseAsync("cam-line-1", Arg.Any<CancellationToken>()).Returns(lease);

        var protectionWriter = Substitute.For<IProtectionStopOutputWriter>();
        protectionWriter.TryWriteProtectionStopAsync(Arg.Any<ProtectionStopOutputRequest>(), Arg.Any<CancellationToken>())
            .Returns(new ProtectionStopOutputResult(true, true, "OK"));

        var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
        await using var host = RuntimeHost.CreateForDirectExecution(
            flowService,
            loader,
            new RuntimeResultNormalizer(),
            NullLogger<RuntimeHost>.Instance,
            cameraManager: cameraManager,
            protectionStopOutputWriter: protectionWriter);

        var raisedAlarms = new List<RuntimeAlarmNotification>();
        host.AlarmRaised += alarm => raisedAlarms.Add(alarm);

        await host.LoadPackageAsync(exportResult.PackageRootPath, RuntimePathTrustMode.UserInteractiveSelection);
        await host.StartCameraRunAsync();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.GetSnapshot().State == RuntimeHostState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(30);
        }

        host.GetSnapshot().State.Should().Be(RuntimeHostState.Faulted);
        host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.CameraStreamLost);
        host.LastStopReasonMessage.Should().NotBeNullOrWhiteSpace();
        host.LastProtectionStopDecision.Should().NotBeNull();
        host.LastProtectionStopDecision!.TargetStatus.Should().Be(RuntimeStatus.Faulted);
        raisedAlarms.Should().Contain(a => a.IsCritical && a.Code == RuntimeStopReasonCodes.CameraStreamLost);
        await cameraManager.Received(2).AcquireByBindingLeaseAsync("cam-line-1", Arg.Any<CancellationToken>());
        await protectionWriter.Received(1).TryWriteProtectionStopAsync(
            Arg.Is<ProtectionStopOutputRequest>(r =>
                r.PlcProfileId == "plc-main" &&
                r.PlcAddress == "DB1.DBW12" &&
                r.PlcValue == "88"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void DevicePreflightEvaluator_ShouldExtractAndValidateSerialCommunicationProfiles()
    {
        var flow = new OperatorFlowDto
        {
            Id = Guid.NewGuid(),
            Name = "serial-flow",
            Operators =
            [
                new OperatorDto
                {
                    Id = Guid.NewGuid(),
                    Name = "LightController",
                    Type = OperatorType.SerialCommunication,
                    Parameters = [new ParameterDto { Name = "ProfileId", Value = "serial-light-1" }]
                }
            ]
        };

        var req = RuntimeDevicePreflightEvaluator.ExtractRequirements(flow, "pkg-serial", "hash-serial");
        req.RequiredSerialProfiles.Should().ContainSingle(s => s.ProfileId == "serial-light-1");

        var missingConfig = new AppConfig();
        var missingResult = RuntimeDevicePreflightEvaluator.Evaluate(req, missingConfig);
        missingResult.IsReady.Should().BeFalse();
        missingResult.Issues.Should().ContainSingle(i => i.Code == "SERIAL_PROFILE_NOT_FOUND");

        var readyConfig = new AppConfig
        {
            ExecutionResources = new ExecutionResourceProfilesConfig
            {
                SerialProfiles =
                [
                    new SerialExecutionResourceProfile
                    {
                        Id = "serial-light-1",
                        Name = "Light",
                        Enabled = true,
                        PortName = "COM3",
                        BaudRate = 9600
                    }
                ]
            }
        };
        RuntimeDevicePreflightEvaluator.Evaluate(req, readyConfig).IsReady.Should().BeTrue();
    }

    [Fact]
    public void StorageRetention_ShouldCleanupExpiredDateDirectories()
    {
        var dataRoot = Path.Combine(_root, "retention-data");
        var expiredDay = DateTime.Now.Date.AddDays(-10).ToString("yyyyMMdd");
        var recentDay = DateTime.Now.Date.ToString("yyyyMMdd");
        var expiredImages = Path.Combine(dataRoot, "images", expiredDay);
        var recentImages = Path.Combine(dataRoot, "images", recentDay);
        var expiredRuns = Path.Combine(dataRoot, "runs", expiredDay);

        Directory.CreateDirectory(expiredImages);
        Directory.CreateDirectory(recentImages);
        Directory.CreateDirectory(expiredRuns);
        File.WriteAllText(Path.Combine(expiredImages, "old.png"), "old");
        File.WriteAllText(Path.Combine(recentImages, "new.png"), "new");
        File.WriteAllText(Path.Combine(expiredRuns, "runtime-results.jsonl"), "{}");

        var result = RuntimeStorageRetentionManager.EnforceRetention(dataRoot, retentionDays: 5, minFreeSpaceGb: 0);

        result.DeletedDirectoryCount.Should().Be(2);
        Directory.Exists(expiredImages).Should().BeFalse();
        Directory.Exists(expiredRuns).Should().BeFalse();
        Directory.Exists(recentImages).Should().BeTrue();
    }

    [Fact]
    public async Task ResolveProtectionOptions_WhenExportedWithZeroThresholds_ShouldKeepZeroDisabledUnderNonZeroStationConfig()
    {
        Directory.CreateDirectory(_root);
        var judgmentOperatorId = Guid.NewGuid();
        var portId = Guid.NewGuid();

        var project = new ProjectDto
        {
            Id = Guid.NewGuid(),
            Name = "ZeroThresholdProtectionProject",
            PersistenceRevision = 1,
            Flow = new OperatorFlowDto
            {
                Id = Guid.NewGuid(),
                Name = "zero-threshold-flow",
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
            RuntimeConfig = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 0,
                MissingMaterialTimeoutSeconds = 0,
                ConsecutiveFailureStopThreshold = 0
            }
        });

        var loader = new RuntimePackageLoader(new RuntimePackageValidator(), NullLogger<RuntimePackageLoader>.Instance);
        var loadedPackage = await loader.LoadAsync(exportResult.PackageRootPath, RuntimePathTrustMode.UserInteractiveSelection);

        loadedPackage.RuntimeProfile.HasProtectionSettingsSnapshot.Should().BeTrue();
        loadedPackage.RuntimeProfile.MissingMaterialTimeoutSeconds.Should().Be(0);
        loadedPackage.RuntimeProfile.ConsecutiveFailureStopThreshold.Should().Be(0);

        var configService = Substitute.For<IConfigurationService>();
        configService.GetCurrent().Returns(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 3,
                MissingMaterialTimeoutSeconds = 120,
                ConsecutiveFailureStopThreshold = 5
            }
        });

        var runner = new RuntimeCameraLoopRunner(
            cameraManager: null,
            streamCoordinator: null,
            protectionStopOutputWriter: null,
            configurationService: configService,
            logger: NullLogger.Instance);

        var resolved = runner.ResolveProtectionOptions(loadedPackage.RuntimeProfile);
        resolved.ApplyProtectionRules.Should().BeTrue();
        resolved.StopOnConsecutiveNg.Should().Be(0);
        resolved.MissingMaterialTimeoutSeconds.Should().Be(0);
        resolved.ConsecutiveFailureStopThreshold.Should().Be(0);

        var legacyZeroProfile = new RuntimeProfile
        {
            HasProtectionSettingsSnapshot = false,
            ApplyProtectionRules = true,
            StopOnConsecutiveNg = 0,
            MissingMaterialTimeoutSeconds = 0,
            ConsecutiveFailureStopThreshold = 0
        };
        var legacyResolved = runner.ResolveProtectionOptions(legacyZeroProfile);
        legacyResolved.StopOnConsecutiveNg.Should().Be(0);
        legacyResolved.MissingMaterialTimeoutSeconds.Should().Be(0);
        legacyResolved.ConsecutiveFailureStopThreshold.Should().Be(0);

        configService.GetCurrent().Returns(new AppConfig
        {
            Runtime = new RuntimeConfig
            {
                ApplyProtectionRules = true,
                StopOnConsecutiveNg = 0,
                MissingMaterialTimeoutSeconds = 0,
                ConsecutiveFailureStopThreshold = 0
            }
        });
        var negativeFallbackProfile = new RuntimeProfile
        {
            HasProtectionSettingsSnapshot = false,
            ApplyProtectionRules = true,
            StopOnConsecutiveNg = -1,
            MissingMaterialTimeoutSeconds = -1,
            ConsecutiveFailureStopThreshold = -1
        };
        var fallbackResolved = runner.ResolveProtectionOptions(negativeFallbackProfile);
        fallbackResolved.StopOnConsecutiveNg.Should().Be(0);
        fallbackResolved.MissingMaterialTimeoutSeconds.Should().Be(0);
        fallbackResolved.ConsecutiveFailureStopThreshold.Should().Be(0);
    }

    [Fact]
    public void DevicePreflightEvaluator_ShouldValidateProtectionStopPlcConfigAndWritePermission()
    {
        RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(new RuntimeProfile(), new AppConfig()).IsReady.Should().BeTrue();

        var halfConfigured = RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(
            new RuntimeProfile { ProtectionStopPlcProfileId = "plc-s7", ProtectionStopPlcAddress = "" },
            new AppConfig());
        halfConfigured.IsReady.Should().BeFalse();
        halfConfigured.Issues.Should().Contain(i => i.Code == "PROTECTION_STOP_PLC_CONFIG_INCOMPLETE");

        var readOnlyConfig = new AppConfig();
        readOnlyConfig.ExecutionResources.PlcProfiles.Add(new PlcExecutionResourceProfile
        {
            Id = "plc-s7",
            Name = "S7",
            Protocol = ExecutionPlcProtocols.SiemensS7,
            Enabled = true,
            Host = "127.0.0.1",
            Port = 102,
            Bindings = [new PlcExecutionResourceBinding { Address = "DB1.DBW10", DataType = "Word", CanRead = true, CanWrite = false }]
        });
        var readOnlyRes = RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(
            new RuntimeProfile { ProtectionStopPlcProfileId = "plc-s7", ProtectionStopPlcAddress = "DB1.DBW10" },
            readOnlyConfig);
        readOnlyRes.IsReady.Should().BeFalse();
        readOnlyRes.Issues.Should().Contain(i => i.Code == "PROTECTION_STOP_PLC_WRITE_NOT_ALLOWED");

        readOnlyConfig.ExecutionResources.PlcProfiles[0].Bindings[0].CanWrite = true;
        RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(
            new RuntimeProfile { ProtectionStopPlcProfileId = "plc-s7", ProtectionStopPlcAddress = "DB1.DBW10" },
            readOnlyConfig).IsReady.Should().BeTrue();

        var modbusConfig = new AppConfig();
        modbusConfig.ExecutionResources.PlcProfiles.Add(new PlcExecutionResourceProfile
        {
            Id = "plc-mb",
            Name = "Modbus",
            Protocol = ExecutionPlcProtocols.ModbusTcp,
            Enabled = true,
            Host = "127.0.0.1",
            Port = 502,
            Bindings = [new PlcExecutionResourceBinding { Address = "100", DataType = "Word", CanRead = true, CanWrite = true, AllowedFunctionCodes = ["ReadHolding"] }]
        });
        RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(
            new RuntimeProfile { ProtectionStopPlcProfileId = "plc-mb", ProtectionStopPlcAddress = "D100" },
            modbusConfig).Issues.Should().Contain(i => i.Code == "PROTECTION_STOP_PLC_ADDRESS_INVALID");
        RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(
            new RuntimeProfile { ProtectionStopPlcProfileId = "plc-mb", ProtectionStopPlcAddress = "100" },
            modbusConfig).Issues.Should().Contain(i => i.Code == "PROTECTION_STOP_PLC_FUNCTION_CODE_NOT_ALLOWED");

        modbusConfig.ExecutionResources.PlcProfiles[0].Bindings[0].AllowedFunctionCodes.Add("WriteSingle");
        RuntimeDevicePreflightEvaluator.EvaluateProtectionStopPlc(
            new RuntimeProfile { ProtectionStopPlcProfileId = "plc-mb", ProtectionStopPlcAddress = "100" },
            modbusConfig).IsReady.Should().BeTrue();
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
