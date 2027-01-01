using System.Reflection;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Continuous;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Cameras;
using ClearVision.Product.Infrastructure.Continuous;
using ClearVision.Product.Infrastructure.Events;
using ClearVision.Product.Infrastructure.Metrics;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "product")]
public sealed class MissingMaterialProtectionIntegrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "ClearVisionMissingMaterialTests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task NormalMode_RealImageAcquisitionAndStreamCoordinator_WhenSilentCameraEnabled_ShouldStopWithMissingMaterial()
    {
        var camera = new SilentIndustrialCamera();
        var cameraManager = CreateExternalCameraManager("cam-ext-1", camera);
        await using var coordinatorStream = new CameraFrameStreamCoordinator(
            cameraManager,
            NullLogger<CameraFrameStreamCoordinator>.Instance);
        using var realAcquisition = new ImageAcquisitionService(
            cameraManager,
            coordinatorStream,
            NullLogger<ImageAcquisitionService>.Instance);

        var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
            realAcquisition,
            cameraManager,
            coordinatorStream,
            new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1, ConsecutiveFailureStopThreshold = 2 });

        using (sp)
        {
            var flow = CreateDecisionFlow("NormalSilentTimeout");
            var snapshot = CreateSnapshot(flow, "cam-ext-1");
            await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);

            await Task.Run(() => InvokeRunRealtimeLoopAsync(
                worker, snapshot, flowExec, realAcquisition, resultWriter, configSvc,
                CancellationToken.None, coordinatorStream, "cam-ext-1", ContinuousInspectionMode.Disabled))
                .WaitAsync(TimeSpan.FromSeconds(8));

            camera.IsConnected.Should().BeTrue();
            camera.StartAcquisitionCount.Should().BeGreaterThanOrEqualTo(1);
            await resultWriter.DidNotReceiveWithAnyArgs().WriteAsync(default!, default);
            stateEvents.Should().Contain(e =>
                e.NewState == "Stopped" &&
                e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial &&
                e.MissingMaterialElapsedSeconds >= 0.9);
        }
    }

    [Fact]
    public async Task NormalMode_RealStreamCoordinator_WhenDisabledResumedOrDisconnected_ShouldBehaveAccurately()
    {
        // 1) Disabled (MissingMaterialTimeoutSeconds = 0): stays running without stopping
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-ext-dis", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            using var realAcquisition = new ImageAcquisitionService(cameraManager, stream, NullLogger<ImageAcquisitionService>.Instance);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                realAcquisition, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 0 });
            using (sp)
            {
                var flow = CreateDecisionFlow("NormalDisabled");
                var snapshot = CreateSnapshot(flow, "cam-ext-dis");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
                try
                {
                    await Task.Run(() => InvokeRunRealtimeLoopAsync(
                        worker, snapshot, flowExec, realAcquisition, resultWriter, configSvc,
                        cts.Token, stream, "cam-ext-dis", ContinuousInspectionMode.Disabled)).WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (OperationCanceledException) { }

                stateEvents.Should().NotContain(e => e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
            }
        }

        // 2) Material resumes mid-wait: resets timer and continues past 1s threshold
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-ext-resume", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var managedAcquisition = new StreamDelegatingManagedAcquisition(stream);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                managedAcquisition, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1 });
            using (sp)
            {
                var flow = CreateDecisionFlow("NormalResume");
                var snapshot = CreateSnapshot(flow, "cam-ext-resume");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);
                using var cts = new CancellationTokenSource();
                var loopTask = Task.Run(() => InvokeRunRealtimeLoopAsync(
                    worker, snapshot, flowExec, managedAcquisition, resultWriter, configSvc,
                    cts.Token, stream, "cam-ext-resume", ContinuousInspectionMode.Disabled));

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-ext-resume").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                await Task.Delay(450);
                camera.EmitSyntheticFrame();
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await Task.Delay(400);
                loopTask.IsCompleted.Should().BeFalse("material resumed before 1s missing-material timeout");
                await cts.CancelAsync();
                try { await loopTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch (OperationCanceledException) { }

                stateEvents.Should().NotContain(e => e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
                await resultWriter.Received(2).WriteAsync(Arg.Any<InspectionResult>(), Arg.Any<CancellationToken>());
            }
        }

        // 3) Camera disconnects while waiting under long timeout (30s): reports CameraStreamLost promptly
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-ext-disc", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            using var realAcquisition = new ImageAcquisitionService(cameraManager, stream, NullLogger<ImageAcquisitionService>.Instance);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                realAcquisition, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 30, ConsecutiveFailureStopThreshold = 1 });
            using (sp)
            {
                var flow = CreateDecisionFlow("NormalDisconnect");
                var snapshot = CreateSnapshot(flow, "cam-ext-disc");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);
                var loopTask = Task.Run(() => InvokeRunRealtimeLoopAsync(
                    worker, snapshot, flowExec, realAcquisition, resultWriter, configSvc,
                    CancellationToken.None, stream, "cam-ext-disc", ContinuousInspectionMode.Disabled));

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-ext-disc").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                camera.SimulateDisconnect();

                await loopTask.WaitAsync(TimeSpan.FromSeconds(5));
                stateEvents.Should().Contain(e =>
                    e.NewState == "Faulted" &&
                    e.StopReasonCode == RuntimeStopReasonCodes.CameraStreamLost);
                stateEvents.Should().NotContain(e => e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
            }
        }
    }

    [Fact]
    public async Task ShadowMode_RealStreamCoordinator_ShouldSupportEnabledResumeAndDisconnect()
    {
        // 1) Enabled timeout
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-shadow-1", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var managedAcq = new StreamDelegatingManagedAcquisition(stream);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                managedAcq, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1 },
                shadowCameraId: "cam-shadow-1");
            using (sp)
            {
                var flow = CreateDecisionFlow("ShadowTimeout");
                var snapshot = CreateSnapshot(flow, "cam-shadow-1");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);

                await Task.Run(() => InvokeRunRealtimeLoopAsync(
                    worker, snapshot, flowExec, managedAcq, resultWriter, configSvc,
                    CancellationToken.None, stream, "cam-shadow-1", ContinuousInspectionMode.Shadow))
                    .WaitAsync(TimeSpan.FromSeconds(6));

                stateEvents.Should().Contain(e =>
                    e.NewState == "Stopped" &&
                    e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
            }
        }

        // 2) Material resumes mid-wait
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-shadow-2", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var managedAcq = new StreamDelegatingManagedAcquisition(stream);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                managedAcq, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1 },
                shadowCameraId: "cam-shadow-2");
            using (sp)
            {
                var flow = CreateDecisionFlow("ShadowResume");
                var snapshot = CreateSnapshot(flow, "cam-shadow-2");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);
                using var cts = new CancellationTokenSource();
                var loopTask = Task.Run(() => InvokeRunRealtimeLoopAsync(
                    worker, snapshot, flowExec, managedAcq, resultWriter, configSvc,
                    cts.Token, stream, "cam-shadow-2", ContinuousInspectionMode.Shadow));

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-shadow-2").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                await Task.Delay(450);
                camera.EmitSyntheticFrame();
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await Task.Delay(350);
                loopTask.IsCompleted.Should().BeFalse();
                await cts.CancelAsync();
                try { await loopTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch (OperationCanceledException) { }
                stateEvents.Should().NotContain(e => e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
            }
        }

        // 3) Camera disconnects under 30s timeout -> CameraStreamLost
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-shadow-3", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var managedAcq = new StreamDelegatingManagedAcquisition(stream);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                managedAcq, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 30, ConsecutiveFailureStopThreshold = 1 },
                shadowCameraId: "cam-shadow-3");
            using (sp)
            {
                var flow = CreateDecisionFlow("ShadowDisconnect");
                var snapshot = CreateSnapshot(flow, "cam-shadow-3");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);
                var loopTask = Task.Run(() => InvokeRunRealtimeLoopAsync(
                    worker, snapshot, flowExec, managedAcq, resultWriter, configSvc,
                    CancellationToken.None, stream, "cam-shadow-3", ContinuousInspectionMode.Shadow));

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-shadow-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                camera.SimulateDisconnect();
                await loopTask.WaitAsync(TimeSpan.FromSeconds(5));
                stateEvents.Should().Contain(e =>
                    e.NewState == "Faulted" &&
                    e.StopReasonCode == RuntimeStopReasonCodes.CameraStreamLost);
            }
        }
    }

    [Fact]
    public async Task PrimaryMode_RealStreamCoordinator_ShouldSupportEnabledDisabledAndDisconnectUnderShortSlice()
    {
        // 1) Enabled timeout = 1s
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-pri-1", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var decision = await RunPrimaryWorkerAsync(
                stream, "cam-pri-1",
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1 },
                CancellationToken.None);

            decision.Should().NotBeNull();
            decision!.StopReasonCode.Should().Be(RuntimeStopReasonCodes.ProtectionMissingMaterial);
            decision.TargetStatus.Should().Be(RuntimeStatus.Stopped);
        }

        // 2) Disabled timeout = 0
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-pri-2", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
            var decision = await RunPrimaryWorkerAsync(
                stream, "cam-pri-2",
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 0 },
                cts.Token);

            decision.Should().BeNull("missing material protection is disabled");
        }

        // 3) Camera disconnects under 30s timeout (1s wait slice < default 2s health probe!) -> CameraStreamLost promptly
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-pri-3", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            RuntimeProtectionDecision? captured = null;
            var workerTask = Task.Run(async () =>
            {
                captured = await RunPrimaryWorkerAsync(
                    stream, "cam-pri-3",
                    new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 30, ConsecutiveFailureStopThreshold = 1 },
                    CancellationToken.None);
            });

            await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-pri-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
            camera.SimulateDisconnect();

            await workerTask.WaitAsync(TimeSpan.FromSeconds(5));
            captured.Should().NotBeNull();
            captured!.TargetStatus.Should().Be(RuntimeStatus.Faulted);
            captured.StopReasonCode.Should().Be(RuntimeStopReasonCodes.CameraStreamLost);
        }
    }

    [MissingMaterialWindowsOnlyFact]
    public async Task PrimaryMode_RealStreamCoordinator_WhenMaterialResumes_ShouldResetTimerAndStayRunning()
    {
        var camera = new SilentIndustrialCamera();
        var cameraManager = CreateExternalCameraManager("cam-pri-resume", camera);
        await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
        using var cts = new CancellationTokenSource();
        RuntimeProtectionDecision? captured = null;
        var workerTask = Task.Run(async () =>
        {
            captured = await RunPrimaryWorkerAsync(
                stream, "cam-pri-resume",
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1 },
                cts.Token);
        });

        await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-pri-resume").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
        camera.EmitPngFrame(0);
        await Task.Delay(350);
        camera.EmitPngFrame(255);
        await Task.Delay(450);
        camera.EmitPngFrame(0);
        await Task.Delay(450);
        workerTask.IsCompleted.Should().BeFalse();

        await cts.CancelAsync();
        await workerTask.WaitAsync(TimeSpan.FromSeconds(5));
        captured.Should().BeNull();
    }

    [Fact]
    public async Task StationMode_RealStreamCoordinator_ShouldSupportEnabledDisabledResumeAndDisconnect()
    {
        // 1) Enabled timeout = 1s
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-stn-1", camera);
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
            var cameraManager = CreateExternalCameraManager("cam-stn-2", camera);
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
            var cameraManager = CreateExternalCameraManager("cam-stn-3", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var (host, _) = await CreateStationHostAsync("stn-resume", "cam-stn-3", cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 1, ConsecutiveFailureStopThreshold = 2 });
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-stn-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                await Task.Delay(450);
                camera.EmitSyntheticFrame();
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await Task.Delay(400);
                host.GetSnapshot().State.Should().Be(RuntimeHostState.Running);
                host.GetSnapshot().SessionOkCount.Should().BeGreaterOrEqualTo(2);
                await host.StopAsync();
            }
        }

        // 4) Camera disconnects under 30s timeout -> CameraStreamLost promptly (not waiting 30s or misreporting missing material)
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-stn-4", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var (host, _) = await CreateStationHostAsync("stn-disc-30s", "cam-stn-4", cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 30, ConsecutiveFailureStopThreshold = 1 });
            await using (host)
            {
                await host.StartCameraRunAsync();
                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-stn-4").PendingFrameWaiters > 0, TimeSpan.FromSeconds(3));
                camera.SimulateDisconnect();
                await WaitUntilAsync(() => host.GetSnapshot().State == RuntimeHostState.Faulted, TimeSpan.FromSeconds(5));
                host.LastStopReasonCode.Should().Be(RuntimeStopReasonCodes.CameraStreamLost);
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

    private async Task<RuntimeProtectionDecision?> RunPrimaryWorkerAsync(
        CameraFrameStreamCoordinator stream,
        string cameraId,
        RuntimeConfig runtimeConfig,
        CancellationToken ct)
    {
        var flow = CreateDecisionFlow("PrimaryFlow");
        var snapshot = CreateSnapshot(flow, cameraId);
        var flowExec = CreateOkFlowExecution();
        var resultWriter = Substitute.For<IInspectionResultChannelWriter>();
        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var configSvc = Substitute.For<IConfigurationService>();
        configSvc.GetCurrent().Returns(new AppConfig { Runtime = runtimeConfig });
        var worker = new ContinuousInspectionWorker(NullLogger.Instance);
        RuntimeProtectionDecision? captured = null;

        await worker.RunAsync(
            snapshot,
            snapshot.SessionId,
            cameraId,
            new ContinuousInspectionConfig { Mode = ContinuousInspectionMode.Primary, DetectEveryNFrames = 1, MinConsensusFrames = 1 },
            ContinuousInspectionMode.Primary,
            stream,
            flowExec,
            resultWriter,
            NullInspectionImagePersistenceService.Instance,
            eventBus,
            ct,
            configurationService: configSvc,
            onProtectionStop: decision =>
            {
                captured = decision;
                return Task.CompletedTask;
            });

        return captured;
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
                Arg.Any<Dictionary<string, object>>(),
                Arg.Any<ProjectVariableExecutionContext?>(),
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

    private static (
        InspectionWorker Worker,
        InspectionRuntimeCoordinator Coordinator,
        List<InspectionStateChangedEvent> StateEvents,
        IInspectionResultChannelWriter ResultWriter,
        IFlowExecutionService FlowExec,
        IConfigurationService ConfigSvc,
        ServiceProvider ServiceProvider)
        CreateInspectionWorkerHarness(
            IImageAcquisitionService acquisitionService,
            ICameraManager cameraManager,
            ICameraFrameStreamCoordinator streamCoordinator,
            RuntimeConfig runtimeConfig,
            string? shadowCameraId = null)
    {
        var flowExec = CreateOkFlowExecution();
        var resultWriter = Substitute.For<IInspectionResultChannelWriter>();
        var configSvc = Substitute.For<IConfigurationService>();
        var appConfig = new AppConfig { Runtime = runtimeConfig };
        if (!string.IsNullOrWhiteSpace(shadowCameraId))
        {
            appConfig.Features.ContinuousInspection.Enabled = true;
            appConfig.Cameras.Add(new CameraBindingConfig
            {
                Id = shadowCameraId,
                SerialNumber = "SN-SHADOW",
                IsEnabled = true,
                TriggerMode = "External",
                ContinuousInspection = new ContinuousInspectionConfig { Mode = ContinuousInspectionMode.Shadow }
            });
        }
        configSvc.GetCurrent().Returns(appConfig);

        var services = new ServiceCollection();
        services.AddScoped(_ => flowExec);
        services.AddScoped(_ => acquisitionService);
        services.AddScoped(_ => resultWriter);
        services.AddScoped(_ => cameraManager);
        services.AddScoped(_ => streamCoordinator);
        services.AddScoped(_ => configSvc);
        services.AddLogging();
        var sp = services.BuildServiceProvider();

        var coordinator = new InspectionRuntimeCoordinator(NullLogger<InspectionRuntimeCoordinator>.Instance);
        var eventBus = new InMemoryInspectionEventBus(
            NullLogger<InMemoryInspectionEventBus>.Instance,
            new InMemoryEventStore(NullLogger<InMemoryEventStore>.Instance));
        var stateEvents = new List<InspectionStateChangedEvent>();
        eventBus.Subscribe<InspectionStateChangedEvent>((e, _) =>
        {
            stateEvents.Add(e);
            return Task.CompletedTask;
        });

        var worker = new InspectionWorker(
            sp.GetRequiredService<IServiceScopeFactory>(),
            coordinator,
            eventBus,
            NullLogger<InspectionWorker>.Instance,
            Substitute.For<IHostApplicationLifetime>(),
            new InspectionMetrics(),
            new AnalysisDataBuilder());

        return (worker, coordinator, stateEvents, resultWriter, flowExec, configSvc, sp);
    }

    private static IFlowExecutionService CreateOkFlowExecution()
    {
        var flowExec = Substitute.For<IFlowExecutionService>();
        flowExec.ValidateSnapshotAsync(Arg.Any<ExecutionSnapshot>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowValidationResult { IsValid = true }));
        flowExec.ExecuteWithSnapshotAsync(
                Arg.Any<ExecutionSnapshot>(),
                Arg.Any<Dictionary<string, object>>(),
                Arg.Any<bool>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new FlowExecutionResult
            {
                IsSuccess = true,
                ExecutionTimeMs = 5,
                OutputData = new Dictionary<string, object> { ["JudgmentResult"] = "OK" }
            }));
        return flowExec;
    }

    private static ICameraManager CreateExternalCameraManager(string bindingId, SilentIndustrialCamera camera) =>
        SilentIndustrialCamera.CreateExternalCameraManager(bindingId, camera);

    private static OperatorFlow CreateDecisionFlow(string name)
    {
        var flow = new OperatorFlow(name);
        var op = new Operator(Guid.NewGuid(), "ResultJudgment", OperatorType.ResultJudgment, 0, 0);
        op.AddOutputPort("JudgmentResult", PortDataType.String);
        flow.AddOperator(op);
        flow.DecisionConfiguration = new DecisionConfiguration
        {
            FinalDecisionBinding = new FinalDecisionBinding
            {
                SourceOperatorId = op.Id,
                SourceOutputPortId = op.OutputPorts.Single().Id,
                SourceOutputName = "JudgmentResult",
                DataType = DecisionValueType.String,
                Rule = DecisionInterpretationRule.StringMap,
                OkValue = "OK",
                NgValue = "NG"
            }
        };
        return flow;
    }

    private static ExecutionSnapshot CreateSnapshot(OperatorFlow flow, string cameraBindingId) =>
        new(
            Guid.NewGuid(),
            flow,
            persistenceRevision: 1,
            ExecutionSnapshotSource.PersistedProject,
            ExecutionRunMode.FormalPrimary,
            resourceBindings: ExecutionResourceBindingManifest.Build(
                flow,
                "StoredProject",
                new Dictionary<string, string> { ["ProjectRevision"] = "1" },
                new ExecutionExternalResourceManifest(cameraBindingId)),
            externalCapabilities: ExecutionSideEffect.DeviceRead);

    private static Task InvokeRunRealtimeLoopAsync(
        InspectionWorker worker,
        ExecutionSnapshot snapshot,
        IFlowExecutionService flowExec,
        IImageAcquisitionService acquisition,
        IInspectionResultChannelWriter resultWriter,
        IConfigurationService configSvc,
        CancellationToken ct,
        ICameraFrameStreamCoordinator streamCoordinator,
        string cameraId,
        ContinuousInspectionMode mode)
    {
        var method = typeof(InspectionWorker).GetMethod("RunRealtimeLoopAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        method.Should().NotBeNull();
        return (Task)method!.Invoke(worker,
        [
            snapshot, null, snapshot.SessionId, cameraId, mode, streamCoordinator,
            true, false, flowExec, acquisition, resultWriter, configSvc,
            null, null, null, null, null, ct
        ])!;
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
