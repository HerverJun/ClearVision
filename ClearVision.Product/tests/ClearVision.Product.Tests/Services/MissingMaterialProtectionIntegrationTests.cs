using System.Reflection;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Continuous;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Cameras;
using ClearVision.Product.Infrastructure.Continuous;
using ClearVision.Product.Infrastructure.Events;
using ClearVision.Product.Infrastructure.Metrics;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace ClearVision.Product.Tests.Services;

[TestClassification(TestDomain.Core, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Medium, TestFlakyPolicy.Blocking, "product")]
public sealed class MissingMaterialProtectionIntegrationTests
{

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

                cts.IsCancellationRequested.Should().BeTrue("timeout=0 loop should remain running until explicitly cancelled");
                stateEvents.Should().NotContain(e => e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
            }
        }

        // 2) Material resumes mid-wait: resets timer and continues past 3s threshold
        {
            var camera = new SilentIndustrialCamera();
            var cameraManager = CreateExternalCameraManager("cam-ext-resume", camera);
            await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            var managedAcquisition = new StreamDelegatingManagedAcquisition(stream);
            var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
                managedAcquisition, cameraManager, stream,
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 3 });
            using (sp)
            {
                var flow = CreateDecisionFlow("NormalResume");
                var snapshot = CreateSnapshot(flow, "cam-ext-resume");
                await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);
                using var cts = new CancellationTokenSource();
                var loopTask = Task.Run(() => InvokeRunRealtimeLoopAsync(
                    worker, snapshot, flowExec, managedAcquisition, resultWriter, configSvc,
                    cts.Token, stream, "cam-ext-resume", ContinuousInspectionMode.Disabled));

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-ext-resume").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await WaitUntilAsync(() => resultWriter.ReceivedCalls().Count() >= 1 && stream.SnapshotStreamUsage("cam-ext-resume").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await WaitUntilAsync(() => resultWriter.ReceivedCalls().Count() >= 2 && stream.SnapshotStreamUsage("cam-ext-resume").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(500);
                camera.EmitSyntheticFrame();
                await WaitUntilAsync(() => resultWriter.ReceivedCalls().Count() >= 3, TimeSpan.FromSeconds(10));
                loopTask.IsCompleted.Should().BeFalse("material resumed before missing-material timeout");
                await cts.CancelAsync();
                try { await loopTask.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }

                stateEvents.Should().NotContain(e => e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
                await resultWriter.Received(3).WriteAsync(Arg.Any<InspectionResult>(), Arg.Any<CancellationToken>());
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

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-ext-disc").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                camera.SimulateDisconnect();

                await loopTask.WaitAsync(TimeSpan.FromSeconds(15));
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
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 3 },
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

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-shadow-2").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                await Task.Delay(800);
                camera.EmitSyntheticFrame();
                await Task.Delay(900);
                camera.EmitSyntheticFrame();
                await Task.Delay(900);
                camera.EmitSyntheticFrame();
                await Task.Delay(800);
                loopTask.IsCompleted.Should().BeFalse();
                await cts.CancelAsync();
                try { await loopTask.WaitAsync(TimeSpan.FromSeconds(10)); } catch (OperationCanceledException) { }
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

                await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-shadow-3").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
                camera.SimulateDisconnect();
                await loopTask.WaitAsync(TimeSpan.FromSeconds(15));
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
                new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 4 },
                cts.Token);
        });

        await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-pri-resume").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
        // FrameDifferenceArrivalDetector CooldownMs=1200ms；持续以 400ms 间隔发送黑白交替 32x32 帧超过 4.5s（大于 4s 阈值），
        // 既可保证每隔 ~1.2s 触发真实到达信号重置缺料计时器，又能抗住 2 核高并发 CI 调度抖动。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        byte intensity = 0;
        while (sw.Elapsed < TimeSpan.FromMilliseconds(4500))
        {
            camera.EmitPngFrame(intensity);
            intensity = intensity == 0 ? (byte)255 : (byte)0;
            await Task.Delay(400);
        }

        workerTask.IsCompleted.Should().BeFalse(
            $"continuous arrival signals over {sw.Elapsed.TotalSeconds:F1}s must keep resetting the 4s timer (captured={captured?.StopReasonCode}:{captured?.StopReasonMessage})");

        await cts.CancelAsync();
        await workerTask.WaitAsync(TimeSpan.FromSeconds(10));
        captured.Should().BeNull();
    }

    [Fact]
    public async Task NormalMode_WhenCameraDisconnectsDuringFinalOneSecondSlice_ShouldFaultWithCameraStreamLostInsteadOfMissingMaterial()
    {
        // P1-1 确定性验证（1）：切片令牌取消时若相机已断连，Coordinator 必须优先抛相机流故障而非 OperationCanceledException
        {
            var detCamera = new SilentIndustrialCamera();
            var detManager = CreateExternalCameraManager("cam-slice-det", detCamera);
            await using var detStream = new CameraFrameStreamCoordinator(detManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
            using var sliceCts = new CancellationTokenSource();
            var acquireTask = detStream.AcquireFrameAsync("cam-slice-det", sliceCts.Token);
            await WaitUntilAsync(() => detStream.SnapshotStreamUsage("cam-slice-det").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
            detCamera.SimulateDisconnect();
            await sliceCts.CancelAsync();
            var act = async () => await acquireTask.WaitAsync(TimeSpan.FromSeconds(5));
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*lost connection*");
        }

        // P1-1 端到端验证（2）：InspectionWorker 在 <=1s 切片内断连（短于 2s 探针）上报 Faulted/CameraStreamLost 而非缺料停机
        var camera = new SilentIndustrialCamera();
        var cameraManager = CreateExternalCameraManager("cam-final-slice", camera);
        await using var stream = new CameraFrameStreamCoordinator(cameraManager, NullLogger<CameraFrameStreamCoordinator>.Instance);
        using var realAcquisition = new ImageAcquisitionService(cameraManager, stream, NullLogger<ImageAcquisitionService>.Instance);
        var (worker, runtimeCoordinator, stateEvents, resultWriter, flowExec, configSvc, sp) = CreateInspectionWorkerHarness(
            realAcquisition,
            cameraManager,
            stream,
            new RuntimeConfig { ApplyProtectionRules = true, MissingMaterialTimeoutSeconds = 5, ConsecutiveFailureStopThreshold = 1 });

        using (sp)
        {
            var flow = CreateDecisionFlow("NormalFinalSliceDisconnect");
            var snapshot = CreateSnapshot(flow, "cam-final-slice");
            await runtimeCoordinator.TryStartAsync(snapshot, snapshot.SessionId, CancellationToken.None);

            var loopTask = Task.Run(() => InvokeRunRealtimeLoopAsync(
                worker, snapshot, flowExec, realAcquisition, resultWriter, configSvc,
                CancellationToken.None, stream, "cam-final-slice", ContinuousInspectionMode.Disabled));

            await WaitUntilAsync(() => stream.SnapshotStreamUsage("cam-final-slice").PendingFrameWaiters > 0, TimeSpan.FromSeconds(10));
            camera.SimulateDisconnect();

            await loopTask.WaitAsync(TimeSpan.FromSeconds(15));
            stateEvents.Should().Contain(e =>
                e.NewState == "Faulted" &&
                e.StopReasonCode == RuntimeStopReasonCodes.CameraStreamLost);
            stateEvents.Should().NotContain(e =>
                e.StopReasonCode == RuntimeStopReasonCodes.ProtectionMissingMaterial);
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
