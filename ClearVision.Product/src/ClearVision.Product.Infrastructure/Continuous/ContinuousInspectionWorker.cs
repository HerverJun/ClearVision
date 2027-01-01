using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Continuous;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Diagnostics;
using ClearVision.Product.Infrastructure.Replay;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Continuous;

public sealed class ContinuousInspectionWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CameraStreamRestartDelay = TimeSpan.FromMilliseconds(500);
    private const string ReplayWriteFailureSummary =
        "Replay capture was skipped because auxiliary persistence failed.";
    private readonly ILogger _logger;
    private readonly IFrameReplayRecorderFactory _replayRecorderFactory;

    private static string SanitizeLogValue(object? value)
    {
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    public ContinuousInspectionWorker(ILogger logger)
        : this(logger, FrameReplayRecorderFactory.Instance)
    {
    }

    public ContinuousInspectionWorker(
        ILogger logger,
        IFrameReplayRecorderFactory replayRecorderFactory)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _replayRecorderFactory = replayRecorderFactory ??
            throw new ArgumentNullException(nameof(replayRecorderFactory));
    }

    public async Task RunAsync(
        ExecutionSnapshot executionSnapshot,
        Guid sessionId,
        string cameraId,
        ContinuousInspectionConfig config,
        ContinuousInspectionMode mode,
        ICameraFrameStreamCoordinator streamCoordinator,
        IFlowExecutionService flowExecution,
        IInspectionResultChannelWriter resultChannelWriter,
        IInspectionImagePersistenceService imagePersistenceService,
        IInspectionEventBus eventBus,
        CancellationToken cancellationToken,
        Func<ContinuousInspectionMode>? resolveCurrentMode = null,
        IImageCacheRepository? imageCacheRepository = null,
        IProjectVariableSession? projectVariableSession = null,
        ProjectVariableBindingIndex? projectVariableBindingIndex = null,
        ProjectVariableCommitHandler? projectVariableCommitHandler = null,
        ProjectSaveCoordinator? projectSaveCoordinator = null,
        Func<IProjectVariableSession?>? resolveProjectVariableSession = null,
        IConfigurationService? configurationService = null,
        IProtectionStopOutputWriter? protectionStopOutputWriter = null,
        Func<RuntimeProtectionDecision, Task>? onProtectionStop = null)
    {
        ArgumentNullException.ThrowIfNull(executionSnapshot);
        if (mode != ContinuousInspectionMode.Primary ||
            executionSnapshot.RunMode != ExecutionRunMode.FormalPrimary)
        {
            throw new InvalidOperationException(
                "ContinuousInspectionWorker executes the primary baseline only; shadow requires an explicit candidate snapshot in InspectionWorker.");
        }

        var projectId = executionSnapshot.ProjectId;
        var flow = executionSnapshot.CreateExecutionFlow();
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        ArgumentNullException.ThrowIfNull(config);
        config.Normalize();

        var validation = await flowExecution.ValidateSnapshotAsync(executionSnapshot, cancellationToken);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                $"ADMISSION_EXECUTION_SNAPSHOT_INVALID: {string.Join("; ", validation.Errors)}");
        }

        var authoritativeCameraBindingId = ResolveAuthoritativeExternalCameraBinding(executionSnapshot);
        if (!string.Equals(cameraId.Trim(), authoritativeCameraBindingId, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "ADMISSION_EXTERNAL_CAMERA_BINDING_MISMATCH: Continuous camera does not match the immutable execution snapshot.");
        }

        cameraId = authoritativeCameraBindingId;

        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workerCt = stopCts.Token;
        var protectionTracker = new RuntimeProtectionTracker();
        var protectionGate = new object();
        var protectionStopTaskLock = new object();
        Task? pendingProtectionStopTask = null;

        RuntimeProtectionOptions GetProtectionOptions() =>
            RuntimeProtectionOptions.FromRuntimeConfig(configurationService?.GetCurrent()?.Runtime);

        async Task ExecuteProtectionStopAsync(RuntimeProtectionDecision decision)
        {
            // 先立即取消采集与调度循环（外层 finally 会等待本任务结束，因此不会提前被 FlowCompleted 覆盖）
            try
            {
                await stopCts.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
            }

            string outputStatus;
            string? outputMessage;
            var runtime = configurationService?.GetCurrent()?.Runtime;
            var hasPlcProfile = !string.IsNullOrWhiteSpace(runtime?.ProtectionStopPlcProfileId);
            var hasPlcAddress = !string.IsNullOrWhiteSpace(runtime?.ProtectionStopPlcAddress);
            if (!hasPlcProfile && !hasPlcAddress)
            {
                outputStatus = ProtectionStopOutputStatuses.NotConfigured;
                outputMessage = "仅软件已停机，未配置保护停机 PLC 输出。";
            }
            else if (protectionStopOutputWriter == null)
            {
                outputStatus = ProtectionStopOutputStatuses.Failed;
                outputMessage = "已配置保护停机 PLC 输出，但当前运行宿主未注册 PLC 输出服务；仅软件已停机，实际设备停机状态未知，请立即现场确认。";
                _logger.LogError(
                    "[ContinuousInspection] {Message} ProjectId={ProjectId}",
                    outputMessage,
                    projectId);
            }
            else
            {
                try
                {
                    var writeResult = await protectionStopOutputWriter.TryWriteProtectionStopAsync(
                        new ProtectionStopOutputRequest(
                            runtime!.ProtectionStopPlcProfileId,
                            runtime.ProtectionStopPlcAddress,
                            runtime.ProtectionStopPlcValue,
                            decision.StopReasonCode ?? RuntimeStopReasonCodes.ProtectionConsecutiveFailure,
                            decision.StopReasonMessage,
                            projectId),
                        CancellationToken.None);
                    outputStatus = writeResult.EffectiveStatus;
                    outputMessage = writeResult.Message;
                }
                catch (Exception ex)
                {
                    outputStatus = ProtectionStopOutputStatuses.Unknown;
                    outputMessage = $"保护停机 PLC 写入异常（实际设备停机状态未知，请立即现场确认）：{ex.Message}";
                    _logger.LogError(
                        ex,
                        "[ContinuousInspection] Protection stop PLC output write failed without blocking stop. ProjectId={ProjectId}",
                        projectId);
                }
            }

            var enrichedDecision = decision with
            {
                ProtectionStopOutputStatus = outputStatus,
                ProtectionStopOutputMessage = outputMessage
            };

            if (onProtectionStop != null)
            {
                try
                {
                    await onProtectionStop(enrichedDecision);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "[ContinuousInspection] Protection stop callback failed. ProjectId={ProjectId}",
                        projectId);
                }
            }
        }

        Task TriggerProtectionStopAsync(RuntimeProtectionDecision decision)
        {
            lock (protectionStopTaskLock)
            {
                pendingProtectionStopTask ??= ExecuteProtectionStopAsync(decision);
                return pendingProtectionStopTask;
            }
        }

        await using var scheduler = new InferenceScheduler(config.SchedulerQueueLength, _logger);
        using var detector = new FrameDifferenceArrivalDetector();
        var tracker = new LightweightTracker(new LightweightTrackerOptions(
            MaxSequenceGap: Math.Max(2, config.PreEventFrames + config.PostEventFrames + 1),
            TrackTimeoutMs: Math.Max(100, config.MaxLatencyMs * 4),
            FreezeAfterSignals: 1));
        var consensus = new TrackConsensusJudge(config.MinConsensusFrames, config.ConsensusThreshold);
        var trackWindows = new ConcurrentDictionary<string, TrackWindowState>(StringComparer.Ordinal);
        var metrics = new ContinuousMetricsCollector();
        var replay = CreateReplayRecorder();

        async Task HandleTrackFailureAsync(
            ScheduledInferenceResult scheduled,
            InspectionResult failure,
            InspectionOutcome failureOutcome)
        {
            if (string.IsNullOrWhiteSpace(scheduled.TrackId) ||
                !trackWindows.TryGetValue(scheduled.TrackId, out var window))
            {
                failure.SetExecutionTraceability(executionSnapshot, null, sessionId);
                await PublishOrSuppressAsync(
                    failure,
                    mode,
                    imagePersistenceService,
                    imageCacheRepository,
                    resultChannelWriter,
                    eventBus,
                    projectId,
                    sessionId,
                    workerCt);
                RuntimeProtectionDecision decision;
                lock (protectionGate)
                {
                    decision = RuntimeProtectionEvaluator.EvaluateOutcome(GetProtectionOptions(), protectionTracker, failureOutcome);
                }

                if (decision.ShouldStop)
                {
                    await TriggerProtectionStopAsync(decision);
                }
                return;
            }

            if (!window.RecordFailure(failure, failureOutcome, out var shouldEmit, out var emittedFailure, out var emittedOutcome))
            {
                return;
            }

            trackWindows.TryRemove(scheduled.TrackId, out _);
            if (!shouldEmit || emittedFailure == null)
            {
                return;
            }

            emittedFailure.SetExecutionTraceability(executionSnapshot, null, sessionId);
            await PublishOrSuppressAsync(
                emittedFailure,
                mode,
                imagePersistenceService,
                imageCacheRepository,
                resultChannelWriter,
                eventBus,
                projectId,
                sessionId,
                workerCt);

            RuntimeProtectionDecision protectionDecision;
            lock (protectionGate)
            {
                protectionDecision = RuntimeProtectionEvaluator.EvaluateOutcome(
                    GetProtectionOptions(),
                    protectionTracker,
                    emittedOutcome);
            }

            if (protectionDecision.ShouldStop)
            {
                await TriggerProtectionStopAsync(protectionDecision);
            }
        }

        scheduler.ResultReady += async scheduled =>
        {
            metrics.RecordInferenceCompleted(scheduled.Latency);
            if (scheduled.Error != null)
            {
                _logger.LogWarning(
                    scheduled.Error,
                    "[ContinuousInspection] Flow inference failed. CameraId={CameraId}, Sequence={Sequence}, TrackId={TrackId}",
                    cameraId,
                    scheduled.Frame.Sequence,
                    scheduled.TrackId);
                var failure = BuildExecutionFailureResult(
                    projectId,
                    sessionId,
                    scheduled,
                    "CONTINUOUS_INFERENCE_EXCEPTION",
                    scheduled.Error.Message,
                    mode);
                await HandleTrackFailureAsync(scheduled, failure, failure.GetOutcome());
                return;
            }

            if (scheduled.Result == null)
            {
                var failure = BuildExecutionFailureResult(
                    projectId,
                    sessionId,
                    scheduled,
                    "CONTINUOUS_EMPTY_INFERENCE_RESULT",
                    "Continuous inference returned no flow result.",
                    mode);
                await HandleTrackFailureAsync(scheduled, failure, failure.GetOutcome());
                return;
            }

            var outputData = scheduled.Result.OutputData ?? new Dictionary<string, object>();
            scheduled.Result.OutputData = outputData;
            var frameOutcome = InspectionOutcomeResolver.Resolve(scheduled.Result, flow);
            InspectionOutcomeResolver.SetDiagnostics(outputData, frameOutcome);
            if (frameOutcome.Execution != ExecutionOutcome.Succeeded)
            {
                var failure = BuildFrameResult(projectId, sessionId, scheduled, frameOutcome, mode);
                await HandleTrackFailureAsync(scheduled, failure, frameOutcome);
                return;
            }

            if (string.IsNullOrWhiteSpace(scheduled.TrackId))
            {
                var failure = BuildExecutionFailureResult(
                    projectId,
                    sessionId,
                    scheduled,
                    "CONTINUOUS_TRACK_ID_MISSING",
                    "Continuous inference completed without a track id.",
                    mode);
                await HandleTrackFailureAsync(scheduled, failure, failure.GetOutcome());
                return;
            }

            trackWindows.TryGetValue(scheduled.TrackId, out var windowState);
            var windowCompleted = windowState?.RecordSuccess() ?? false;

            var decision = consensus.AddFrame(new TrackFrameJudgment(
                scheduled.TrackId,
                scheduled.Frame.Sequence,
                outputData,
                ResolveConfidence(outputData),
                frameOutcome,
                scheduled.Frame.EffectiveCorrelationId,
                ResolveOutputImage(outputData),
                scheduled.Latency));
            if (decision == null)
            {
                if (windowCompleted)
                {
                    trackWindows.TryRemove(scheduled.TrackId, out _);
                }
                return;
            }

            windowState?.MarkDecisionFinalized();
            trackWindows.TryRemove(scheduled.TrackId, out _);

            metrics.RecordDecisionFinalized();
            var replayStatus = await PersistReplayIfNeededAsync(
                streamCoordinator,
                cameraId,
                config,
                replay,
                decision,
                workerCt);

            var result = BuildInspectionResult(projectId, sessionId, decision, mode, replayStatus);
            result.SetExecutionTraceability(executionSnapshot, null, sessionId);
            AppendRuntimeMetrics(
                result,
                decision.ResultFrame?.OutputData ?? new Dictionary<string, object>(),
                metrics.Snapshot(),
                scheduler.Snapshot(),
                streamCoordinator.SnapshotFrameBufferStats(cameraId));
            await PublishOrSuppressAsync(
                result,
                mode,
                imagePersistenceService,
                imageCacheRepository,
                resultChannelWriter,
                eventBus,
                projectId,
                sessionId,
                workerCt);

            RuntimeProtectionDecision protectionDecision;
            lock (protectionGate)
            {
                protectionDecision = RuntimeProtectionEvaluator.EvaluateOutcome(
                    GetProtectionOptions(),
                    protectionTracker,
                    result.GetOutcome());
            }

            if (protectionDecision.ShouldStop)
            {
                await TriggerProtectionStopAsync(protectionDecision);
            }
        };

        async Task<(bool TimedOutWait, ClearVision.Product.Core.Streaming.FrameEnvelope? Frame, RuntimeProtectionDecision? StopDecision)>
            WaitForNextFrameOrMissingMaterialAsync(
                CameraStreamLease currentLease,
                long? afterSequence)
        {
            while (!workerCt.IsCancellationRequested)
            {
                var options = GetProtectionOptions();
                if (!options.ApplyProtectionRules || options.MissingMaterialTimeoutSeconds <= 0)
                {
                    var directFrame = await streamCoordinator.WaitForNextFrameEnvelopeAsync(
                        currentLease,
                        afterSequence,
                        workerCt);
                    return (false, directFrame, null);
                }

                TimeSpan sliceTimeout;
                lock (protectionGate)
                {
                    var now = DateTimeOffset.UtcNow;
                    var preWaitCheck = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                        options,
                        protectionTracker,
                        now);
                    if (preWaitCheck.ShouldStop)
                    {
                        return (true, null, preWaitCheck);
                    }

                    var waitStart = protectionTracker.MissingMaterialWaitStartedAtUtc ?? now;
                    var remaining = TimeSpan.FromSeconds(options.MissingMaterialTimeoutSeconds) - (now - waitStart);
                    if (remaining <= TimeSpan.Zero)
                    {
                        remaining = TimeSpan.FromMilliseconds(50);
                    }

                    sliceTimeout = remaining <= TimeSpan.FromSeconds(1)
                        ? remaining
                        : TimeSpan.FromSeconds(1);
                }

                using var waitSliceCts = CancellationTokenSource.CreateLinkedTokenSource(workerCt);
                waitSliceCts.CancelAfter(sliceTimeout);
                try
                {
                    var waitedFrame = await streamCoordinator.WaitForNextFrameEnvelopeAsync(
                        currentLease,
                        afterSequence,
                        waitSliceCts.Token);
                    return (false, waitedFrame, null);
                }
                catch (OperationCanceledException) when (waitSliceCts.IsCancellationRequested && !workerCt.IsCancellationRequested)
                {
                }
                catch (TimeoutException) when (!workerCt.IsCancellationRequested)
                {
                }
            }

            workerCt.ThrowIfCancellationRequested();
            return (false, null, null);
        }

        try
        {
            while (!workerCt.IsCancellationRequested)
        {
            var restartRequested = false;
            CameraStreamLease? lease = null;
            try
            {
                var access = projectSaveCoordinator == null
                    ? null
                    : await projectSaveCoordinator.AcquireProjectAccessAsync(projectId, workerCt);
                await using (access)
                {
                    using (access?.EnterHeldScope())
                    {
                        validation = await flowExecution.ValidateSnapshotAsync(executionSnapshot, workerCt);
                    }
                    if (!validation.IsValid)
                    {
                        throw new InvalidOperationException(
                            $"ADMISSION_EXECUTION_SNAPSHOT_INVALID: {string.Join("; ", validation.Errors)}");
                    }

                    lease = await streamCoordinator.AcquireStreamLeaseAsync(cameraId, workerCt);
                }
            }
            catch (OperationCanceledException) when (workerCt.IsCancellationRequested)
            {
                return;
            }
            catch (InvalidOperationException ex) when (IsRecoverableOrReconnectLimitStreamFault(ex) && !workerCt.IsCancellationRequested)
            {
                var isReconnectLimit = IsReconnectLimitExceededFault(ex);
                RuntimeProtectionDecision leaseFaultDecision;
                lock (protectionGate)
                {
                    leaseFaultDecision = RuntimeProtectionEvaluator.EvaluateFailure(
                        GetProtectionOptions(),
                        protectionTracker,
                        ex.Message,
                        isCameraStreamLost: true);
                }

                if (isReconnectLimit || leaseFaultDecision.ShouldStop)
                {
                    await TriggerProtectionStopAsync(EnsureCameraStreamLostDecision(leaseFaultDecision, ex.Message, protectionTracker));
                    return;
                }

                await Task.Delay(CameraStreamRestartDelay, workerCt);
                continue;
            }

            // 1. 创建基于 Bounded 背压的帧收集 Channel (包含 Frame 和 TrackId 元组)
            var frameChannel = Channel.CreateBounded<(ClearVision.Product.Core.Streaming.FrameEnvelope Frame, string TrackId)>(new BoundedChannelOptions(config.SchedulerQueueLength > 0 ? config.SchedulerQueueLength : 100)
            {
                SingleWriter = true,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.DropOldest // 满时丢弃最老，实现优雅背压
            });

            // 2. 启动单一的工控后台处理流水线 Task，专门负责本连接周期内的异步帧收集与推理排程
            var pipelineTask = Task.Run(async () =>
            {
                try
                {
                    await foreach (var item in frameChannel.Reader.ReadAllAsync(workerCt))
                    {
                        try
                        {
                            var frames = await CollectDecisionFramesAsync(
                                streamCoordinator,
                                lease,
                                cameraId,
                                item.Frame,
                                config,
                                workerCt);

                            var windowState = new TrackWindowState(frames.Count);
                            trackWindows[item.TrackId] = windowState;
                            var scheduledCount = 0;

                            foreach (var candidate in frames)
                            {
                                var scheduled = scheduler.TrySchedule(new ScheduledInferenceItem(
                                    candidate,
                                    item.TrackId,
                                     (envelope, ct) =>
                                     {
                                         var inputs = new Dictionary<string, object> { ["ProvidedFrameEnvelope"] = envelope };
                                         var activeVariableSession = resolveProjectVariableSession?.Invoke() ?? projectVariableSession;
                                         if (activeVariableSession == null || projectVariableBindingIndex == null)
                                         {
                                            return flowExecution.ExecuteWithSnapshotAsync(executionSnapshot, inputs, cancellationToken: ct);
                                         }

                                        var isPreview = mode != ContinuousInspectionMode.Primary;
                                        var context = new ProjectVariableExecutionContext(
                                            activeVariableSession,
                                            projectVariableBindingIndex,
                                            Guid.NewGuid(),
                                            isPreview,
                                            isPreview ? null : projectVariableCommitHandler);
                                        return flowExecution.ExecuteWithSnapshotAsync(executionSnapshot, inputs, context, cancellationToken: ct);
                                    }));
                                if (scheduled)
                                {
                                    scheduledCount++;
                                    metrics.RecordInferenceScheduled();
                                }
                                else
                                {
                                    metrics.RecordInferenceDropped();
                                }
                            }

                            if (!windowState.SetScheduledCount(scheduledCount))
                            {
                                trackWindows.TryRemove(item.TrackId, out _);
                            }

                            PruneStaleTrackWindows(trackWindows, DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(Math.Max(5000, config.MaxLatencyMs * 10)));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogError(ex, "[ContinuousInspection] Pipeline frame collection and scheduling failed. CameraId={CameraId}, TrackId={TrackId}", SanitizeLogValue(cameraId), SanitizeLogValue(item.TrackId));
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            }, workerCt);

            try
            {
                long? lastSequence = null;
                while (!workerCt.IsCancellationRequested)
                {
                    if (resolveCurrentMode?.Invoke() is { } currentMode &&
                        (currentMode == ContinuousInspectionMode.Disabled || currentMode != mode))
                    {
                        _logger.LogInformation(
                            "[ContinuousInspection] Loop stopped by configuration change. CameraId={CameraId}, PreviousMode={PreviousMode}, CurrentMode={CurrentMode}",
                            SanitizeLogValue(cameraId),
                            mode,
                            currentMode);
                        return;
                    }

                    var (timedOutWait, frame, waitStopDecision) = await WaitForNextFrameOrMissingMaterialAsync(lease, lastSequence);
                    if (timedOutWait || frame == null)
                    {
                        var decisionToTrigger = waitStopDecision;
                        if (decisionToTrigger == null)
                        {
                            lock (protectionGate)
                            {
                                decisionToTrigger = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                                    GetProtectionOptions(),
                                    protectionTracker,
                                    DateTimeOffset.UtcNow);
                            }
                        }

                        if (decisionToTrigger.ShouldStop)
                        {
                            await TriggerProtectionStopAsync(decisionToTrigger);
                            return;
                        }

                        continue;
                    }

                    lastSequence = frame.Sequence;
                    metrics.RecordFrameReceived();

                    if (frame.Sequence % config.DetectEveryNFrames != 0)
                    {
                        RuntimeProtectionDecision? decimatedWaitDecision = null;
                        lock (protectionGate)
                        {
                            if (protectionTracker.MissingMaterialWaitStartedAtUtc.HasValue)
                            {
                                decimatedWaitDecision = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                                    GetProtectionOptions(),
                                    protectionTracker,
                                    DateTimeOffset.UtcNow);
                            }
                        }

                        if (decimatedWaitDecision is { ShouldStop: true })
                        {
                            await TriggerProtectionStopAsync(decimatedWaitDecision);
                            return;
                        }

                        continue;
                    }

                    var signal = detector.Update(frame);
                    if (signal == null)
                    {
                        RuntimeProtectionDecision missingMaterialDecision;
                        lock (protectionGate)
                        {
                            missingMaterialDecision = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                                GetProtectionOptions(),
                                protectionTracker,
                                DateTimeOffset.UtcNow);
                        }

                        if (missingMaterialDecision.ShouldStop)
                        {
                            await TriggerProtectionStopAsync(missingMaterialDecision);
                            return;
                        }

                        continue;
                    }

                    lock (protectionGate)
                    {
                        protectionTracker.ResetMissingMaterialWait();
                    }

                    metrics.RecordArrivalSignal();
                    var track = tracker.Update(signal);
                    if (track.IsNew)
                    {
                        metrics.RecordTrackCreated();
                    }

                    // 极速、同步、非阻塞地将当前帧与 TrackId 写入 Channel 流水线，0% 线程池开销
                    frameChannel.Writer.TryWrite((frame, track.TrackId));
                }
            }
            catch (OperationCanceledException) when (workerCt.IsCancellationRequested)
            {
                return;
            }
            catch (InvalidOperationException ex) when (IsRecoverableOrReconnectLimitStreamFault(ex) && !workerCt.IsCancellationRequested)
            {
                var isReconnectLimit = IsReconnectLimitExceededFault(ex);
                RuntimeProtectionDecision streamFaultDecision;
                lock (protectionGate)
                {
                    streamFaultDecision = RuntimeProtectionEvaluator.EvaluateFailure(
                        GetProtectionOptions(),
                        protectionTracker,
                        ex.Message,
                        isCameraStreamLost: true);
                }

                if (isReconnectLimit || streamFaultDecision.ShouldStop)
                {
                    await TriggerProtectionStopAsync(EnsureCameraStreamLostDecision(streamFaultDecision, ex.Message, protectionTracker));
                    return;
                }

                restartRequested = true;
                _logger.LogWarning(
                    ex,
                    "[ContinuousInspection] Shared camera stream faulted; releasing lease and restarting. CameraId={CameraId}, Mode={Mode}",
                    SanitizeLogValue(cameraId),
                    mode);
            }
            finally
            {
                // 关闭 Channel 写入端并安全等待流水线结束，彻底终结任何并发生命周期竞争
                frameChannel.Writer.Complete();
                try
                {
                    await pipelineTask;
                }
                catch
                {
                }

                if (lease != null)
                {
                    await streamCoordinator.ReleaseStreamLeaseAsync(lease);
                }
                var snapshot = metrics.Snapshot();
                var logMessage = restartRequested
                    ? "[ContinuousInspection] Stream lease released for restart. CameraId={CameraId}, Mode={Mode}, Frames={Frames}, Signals={Signals}, Tracks={Tracks}, Scheduled={Scheduled}, Completed={Completed}, Decisions={Decisions}, AvgLatencyMs={AvgLatencyMs:F1}"
                    : "[ContinuousInspection] Loop stopped. CameraId={CameraId}, Mode={Mode}, Frames={Frames}, Signals={Signals}, Tracks={Tracks}, Scheduled={Scheduled}, Completed={Completed}, Decisions={Decisions}, AvgLatencyMs={AvgLatencyMs:F1}";
                _logger.LogInformation(
                    logMessage,
                    SanitizeLogValue(cameraId),
                    mode,
                    snapshot.FramesReceived,
                    snapshot.ArrivalSignals,
                    snapshot.TracksCreated,
                    snapshot.ScheduledInferences,
                    snapshot.CompletedInferences,
                    snapshot.FinalDecisions,
                    snapshot.AverageInferenceLatencyMs);
            }

            if (!restartRequested)
            {
                break;
            }

            await Task.Delay(CameraStreamRestartDelay, workerCt);
        }
        }
        finally
        {
            Task? stopTask;
            lock (protectionStopTaskLock)
            {
                stopTask = pendingProtectionStopTask;
            }

            if (stopTask != null)
            {
                try
                {
                    await stopTask;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "[ContinuousInspection] Pending protection stop completion failed. ProjectId={ProjectId}",
                        projectId);
                }
            }
        }
    }

    private static string ResolveAuthoritativeExternalCameraBinding(ExecutionSnapshot snapshot)
    {
        if (!snapshot.ExternalCapabilities.HasFlag(ExecutionSideEffect.DeviceRead) ||
            !snapshot.ResourceBindings.TryGetValue("CameraBindingId", out var cameraBindingId) ||
            string.IsNullOrWhiteSpace(cameraBindingId))
        {
            throw new InvalidOperationException(
                "ADMISSION_EXTERNAL_CAMERA_BINDING_REQUIRED: Continuous inspection requires a server-bound snapshot camera.");
        }

        return cameraBindingId.Trim();
    }

    private static bool IsRecoverableCameraStreamFault(InvalidOperationException exception)
    {
        return exception.Message.Contains("stopped producing frames", StringComparison.OrdinalIgnoreCase) ||
               exception.Message.Contains("lost connection", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReconnectLimitExceededFault(InvalidOperationException exception)
    {
        return exception.Message.Contains("exceeded maximum reconnect limit", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRecoverableOrReconnectLimitStreamFault(InvalidOperationException exception)
    {
        return IsRecoverableCameraStreamFault(exception) || IsReconnectLimitExceededFault(exception);
    }

    private static RuntimeProtectionDecision EnsureCameraStreamLostDecision(
        RuntimeProtectionDecision candidate,
        string errorMessage,
        RuntimeProtectionTracker tracker)
    {
        if (candidate.ShouldStop)
        {
            return candidate;
        }

        return new RuntimeProtectionDecision(
            ShouldStop: true,
            TargetStatus: RuntimeStatus.Faulted,
            StopReasonCode: RuntimeStopReasonCodes.CameraStreamLost,
            StopReasonMessage: $"相机采集流已断开：{errorMessage}",
            RecoveryAction: "检查相机网线、供电及连接状态后重新启动。",
            ConsecutiveNgCount: tracker.ConsecutiveNgCount,
            ConsecutiveFailureCount: tracker.ConsecutiveFailureCount,
            MissingMaterialElapsedSeconds: tracker.MissingMaterialElapsedSeconds);
    }

    private static void PruneStaleTrackWindows(
        ConcurrentDictionary<string, TrackWindowState> windows,
        DateTimeOffset nowUtc,
        TimeSpan maxAge)
    {
        if (windows.Count <= 64)
        {
            return;
        }

        foreach (var pair in windows)
        {
            if (nowUtc - pair.Value.CreatedAtUtc > maxAge)
            {
                windows.TryRemove(pair.Key, out _);
            }
        }
    }

    private sealed class TrackWindowState
    {
        private readonly object _gate = new();
        private int _expectedFrames;
        private int _completedCount;
        private int _succeededCount;
        private int _failedCount;
        private bool _decisionFinalized;
        private InspectionResult? _lastFailure;
        private InspectionOutcome _lastFailureOutcome;

        public TrackWindowState(int expectedFrames)
        {
            _expectedFrames = Math.Max(1, expectedFrames);
            CreatedAtUtc = DateTimeOffset.UtcNow;
        }

        public DateTimeOffset CreatedAtUtc { get; }

        public bool SetScheduledCount(int scheduledCount)
        {
            lock (_gate)
            {
                if (scheduledCount <= 0)
                {
                    return false;
                }

                _expectedFrames = scheduledCount;
                return true;
            }
        }

        public bool RecordSuccess()
        {
            lock (_gate)
            {
                _completedCount++;
                _succeededCount++;
                return _completedCount >= _expectedFrames;
            }
        }

        public void MarkDecisionFinalized()
        {
            lock (_gate)
            {
                _decisionFinalized = true;
            }
        }

        public bool RecordFailure(
            InspectionResult failure,
            InspectionOutcome outcome,
            out bool shouldEmit,
            out InspectionResult? emittedFailure,
            out InspectionOutcome emittedOutcome)
        {
            lock (_gate)
            {
                _completedCount++;
                _failedCount++;
                _lastFailure = failure;
                _lastFailureOutcome = outcome;
                shouldEmit = ContinuousInspectionOutcomePolicy.ShouldEmitWindowFailure(
                    _decisionFinalized,
                    _completedCount,
                    _expectedFrames,
                    _succeededCount,
                    _failedCount);
                if (!shouldEmit)
                {
                    emittedFailure = null;
                    emittedOutcome = default;
                    return _completedCount >= _expectedFrames;
                }

                _decisionFinalized = true;
                emittedFailure = _lastFailure;
                emittedOutcome = _lastFailureOutcome;
                return true;
            }
        }
    }

    private IFrameReplayRecorder? CreateReplayRecorder()
    {
        try
        {
            return _replayRecorderFactory.Create(
                Path.Combine(AppContext.BaseDirectory, "continuous-replay")) ??
                throw new InvalidOperationException("Replay recorder factory returned no recorder.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[ContinuousInspection] Replay recorder initialization failed; formal results will continue without replay persistence.");
            return null;
        }
    }

    private static async Task<IReadOnlyList<ClearVision.Product.Core.Streaming.FrameEnvelope>> CollectDecisionFramesAsync(
        ICameraFrameStreamCoordinator streamCoordinator,
        CameraStreamLease lease,
        string cameraId,
        ClearVision.Product.Core.Streaming.FrameEnvelope centerFrame,
        ContinuousInspectionConfig config,
        CancellationToken cancellationToken)
    {
        var frames = new List<ClearVision.Product.Core.Streaming.FrameEnvelope>(config.PreEventFrames + config.PostEventFrames + 1);
        var windowFrames = streamCoordinator.GetFrameEnvelopeWindow(cameraId, centerFrame.Sequence, config.PreEventFrames, 0);
        var hasCenterFrame = false;

        foreach (var frame in windowFrames)
        {
            if (frame.Sequence == centerFrame.Sequence)
            {
                hasCenterFrame = true;
            }

            frames.Add(frame);
        }

        if (!hasCenterFrame)
        {
            frames.Add(centerFrame);
        }

        var lastSequence = centerFrame.Sequence;
        for (var index = 0; index < config.PostEventFrames; index++)
        {
            var postFrame = await streamCoordinator.WaitForNextFrameEnvelopeAsync(lease, lastSequence, cancellationToken);
            lastSequence = postFrame.Sequence;
            frames.Add(postFrame);
        }

        return frames;
    }

    private async Task<ReplayPersistenceStatus> PersistReplayIfNeededAsync(
        ICameraFrameStreamCoordinator streamCoordinator,
        string cameraId,
        ContinuousInspectionConfig config,
        IFrameReplayRecorder? replay,
        TrackDecision decision,
        CancellationToken cancellationToken)
    {
        if (config.SaveReplayOnNgOnly && decision.Status != InspectionStatus.NG)
        {
            return ReplayPersistenceStatus.NotRequired;
        }

        if (decision.ResultFrame == null)
        {
            return ReplayPersistenceStatus.NoResultFrame;
        }

        var frames = streamCoordinator.GetFrameEnvelopeWindow(
            cameraId,
            decision.ResultFrame.Sequence,
            config.PreEventFrames,
            config.PostEventFrames);
        if (frames.Count == 0)
        {
            return ReplayPersistenceStatus.NoFrames;
        }

        if (replay == null)
        {
            return ReplayPersistenceStatus.Failed;
        }

        try
        {
            await replay.SaveTrackAsync(decision.TrackId, frames, decision, cancellationToken);
            return ReplayPersistenceStatus.Saved;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[ContinuousInspection] Replay persistence failed; formal result publication will continue. CameraId={CameraId}, TrackId={TrackId}",
                SanitizeLogValue(cameraId),
                SanitizeLogValue(decision.TrackId));
            return ReplayPersistenceStatus.Failed;
        }
    }

    private static InspectionResult BuildInspectionResult(
        Guid projectId,
        Guid sessionId,
        TrackDecision decision,
        ContinuousInspectionMode mode,
        ReplayPersistenceStatus replayStatus)
    {
        // The consensus decision owns its selected frame. Never fall back to the
        // callback that happened to close the window: its data can support the
        // opposite conclusion.
        var resultFrame = decision.ResultFrame;
        var outputData = resultFrame?.OutputData ?? new Dictionary<string, object>();
        outputData["ContinuousInspection"] = new Dictionary<string, object?>
        {
            ["Mode"] = mode.ToString(),
            ["TrackId"] = decision.TrackId,
            ["Status"] = decision.Status.ToString(),
            ["FrameCount"] = decision.FrameCount,
            ["OkVotes"] = decision.OkVotes,
            ["NgVotes"] = decision.NgVotes,
            ["BestSequence"] = decision.BestSequence,
            ["RepresentativeSequence"] = decision.RepresentativeFrame?.Sequence,
            ["ConsensusScore"] = decision.ConsensusScore,
            ["CorrelationId"] = resultFrame?.CorrelationId,
            ["LatencyMs"] = resultFrame?.Latency.TotalMilliseconds ?? 0,
            ["Confidence"] = resultFrame?.Confidence,
            ["replaySkipped"] = replayStatus.Skipped,
            ["replayStatus"] = replayStatus.Status,
            ["replayFailureCode"] = replayStatus.FailureCode,
            ["replayFailureSummary"] = replayStatus.FailureSummary
        };

        var result = new InspectionResult(projectId);
        var consensusOutcome = decision.Outcome ?? new InspectionOutcome(
            ExecutionOutcome.Succeeded,
            decision.Status == InspectionStatus.OK ? DecisionOutcome.Ok : DecisionOutcome.Ng,
            "ContinuousConsensus",
            "CONTINUOUS_CONSENSUS_REACHED",
            null,
            HasJudgmentSignal: true);
        InspectionOutcomeResolver.SetDiagnostics(outputData, consensusOutcome);
        result.SetOutcome(
            consensusOutcome,
            Math.Max(0, (long)(resultFrame?.Latency.TotalMilliseconds ?? 0)),
            resultFrame?.Confidence);
        if (resultFrame?.OutputImage is { Length: > 0 } outputImage)
        {
            result.SetOutputImage(outputImage);
        }
        return result;
    }

    private static InspectionResult BuildFrameResult(
        Guid projectId,
        Guid sessionId,
        ScheduledInferenceResult scheduled,
        InspectionOutcome outcome,
        ContinuousInspectionMode mode)
    {
        var outputData = scheduled.Result?.OutputData ?? new Dictionary<string, object>();
        outputData["ContinuousInspection"] = new Dictionary<string, object?>
        {
            ["Mode"] = mode.ToString(),
            ["TrackId"] = scheduled.TrackId,
            ["BestSequence"] = scheduled.Frame.Sequence,
            ["CorrelationId"] = scheduled.Frame.EffectiveCorrelationId,
            ["LatencyMs"] = scheduled.Latency.TotalMilliseconds
        };
        InspectionOutcomeResolver.SetDiagnostics(outputData, outcome);
        var result = new InspectionResult(projectId);
        result.SetOutcome(outcome, Math.Max(0, (long)scheduled.Latency.TotalMilliseconds));
        if (outputData.TryGetValue("Image", out var image) && image is byte[] imageBytes)
        {
            result.SetOutputImage(imageBytes);
        }
        AnalysisPayloadSerialization.TrySetOutputDataJson(result, outputData, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        return result;
    }

    private static InspectionResult BuildExecutionFailureResult(
        Guid projectId,
        Guid sessionId,
        ScheduledInferenceResult scheduled,
        string reasonCode,
        string message,
        ContinuousInspectionMode mode) =>
        BuildFrameResult(
            projectId,
            sessionId,
            scheduled,
            new InspectionOutcome(
                ExecutionOutcome.Failed,
                DecisionOutcome.Undetermined,
                "ContinuousPrimary",
                reasonCode,
                message,
                HasJudgmentSignal: false),
            mode);

    private async Task PublishOrSuppressAsync(
        InspectionResult result,
        ContinuousInspectionMode mode,
        IInspectionImagePersistenceService imagePersistenceService,
        IImageCacheRepository? imageCacheRepository,
        IInspectionResultChannelWriter resultChannelWriter,
        IInspectionEventBus eventBus,
        Guid projectId,
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (mode == ContinuousInspectionMode.Primary)
        {
            await imagePersistenceService.PersistAsync(result, cancellationToken);
            await CacheResultImageAsync(imageCacheRepository, result);
            await resultChannelWriter.WriteAsync(result, cancellationToken);
            await PublishResultEventAsync(eventBus, projectId, sessionId, result, cancellationToken);
            return;
        }

        var outcome = result.GetOutcome();
        _logger.LogInformation(
            "[ContinuousInspection] Shadow outcome suppressed. Execution={Execution}, Decision={Decision}, Reason={ReasonCode}",
            outcome.Execution,
            outcome.Decision,
            outcome.ReasonCode);
    }

    private static void AppendRuntimeMetrics(
        InspectionResult result,
        Dictionary<string, object> outputData,
        ContinuousMetricsSnapshot metrics,
        InferenceSchedulerSnapshot scheduler,
        RingBufferStats buffer)
    {
        if (outputData.TryGetValue("ContinuousInspection", out var value) &&
            value is Dictionary<string, object?> continuous)
        {
            continuous["DroppedFrames"] = metrics.DroppedInferences;
            continuous["AverageInferenceLatencyMs"] = metrics.AverageInferenceLatencyMs;
            continuous["QueueDepth"] = scheduler.QueueDepth;
            continuous["SchedulerSubscriberFailureCount"] = scheduler.SubscriberFailureCount;
            continuous["BufferCapacity"] = buffer.Capacity;
            continuous["BufferCount"] = buffer.Count;
            continuous["BufferOverwrittenCount"] = buffer.OverwrittenCount;
        }

        AnalysisPayloadSerialization.TrySetOutputDataJson(result, outputData, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var analysisData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (outputData.TryGetValue("ContinuousInspection", out var continuousInspection))
        {
            analysisData["continuousInspection"] = continuousInspection;
        }

        result.SetAnalysisDataJson(JsonSerializer.Serialize(analysisData, JsonOptions));
    }

    private static async Task PublishResultEventAsync(
        IInspectionEventBus eventBus,
        Guid projectId,
        Guid sessionId,
        InspectionResult result,
        CancellationToken cancellationToken)
    {
        await eventBus.PublishAsync(new InspectionResultEvent
        {
            ProjectId = projectId,
            SessionId = sessionId,
            ResultId = result.Id,
            ImageId = result.ImageId,
            Status = result.Status.ToString(),
            ExecutionOutcome = result.GetOutcome().Execution.ToString(),
            DecisionOutcome = result.GetOutcome().Decision.ToString(),
            DecisionSource = result.GetOutcome().DecisionSource,
            ReasonCode = result.GetOutcome().ReasonCode,
            HasJudgmentSignal = result.GetOutcome().HasJudgmentSignal,
            DefectCount = result.Defects.Count,
            ProcessingTimeMs = result.ProcessingTimeMs,
            ErrorMessage = result.ErrorMessage,
            OutputImageBase64 = BuildInlineOutputImageBase64(result),
            OutputData = AnalysisPayloadSerialization.DeserializeJsonDictionary(result.OutputDataJson),
            AnalysisData = AnalysisPayloadSerialization.DeserializeJsonDictionary(result.AnalysisDataJson)
        }, cancellationToken);
    }

    private static async Task CacheResultImageAsync(IImageCacheRepository? imageCacheRepository, InspectionResult result)
    {
        if (imageCacheRepository == null || result.OutputImage == null || result.OutputImage.Length == 0)
        {
            return;
        }

        var imageId = await imageCacheRepository.AddResultAsync(
            result.OutputImage,
            "png",
            new ResultImageCacheAuthority(result.ProjectId, result.Id));
        if (imageId != Guid.Empty)
        {
            result.SetImageId(imageId);
        }
    }

    private static string? BuildInlineOutputImageBase64(InspectionResult result)
    {
        if (result.ImageId.HasValue)
        {
            return null;
        }

        return result.OutputImage != null
            ? Convert.ToBase64String(result.OutputImage)
            : null;
    }

    private static double ResolveConfidence(Dictionary<string, object> outputData)
    {
        foreach (var key in new[] { "Confidence", "Score", "confidence", "score" })
        {
            if (outputData.TryGetValue(key, out var value) && double.TryParse(value?.ToString(), out var parsed))
            {
                return Math.Clamp(parsed, 0.0, 1.0);
            }
        }

        return 1.0;
    }

    private static byte[]? ResolveOutputImage(Dictionary<string, object> outputData) =>
        outputData.TryGetValue("Image", out var image) && image is byte[] imageBytes
            ? imageBytes
            : null;

    private readonly record struct ReplayPersistenceStatus(
        bool Skipped,
        string Status,
        string? FailureCode,
        string? FailureSummary)
    {
        public static ReplayPersistenceStatus Saved { get; } =
            new(false, "saved", null, null);

        public static ReplayPersistenceStatus NotRequired { get; } =
            new(true, "skipped_not_required", null, null);

        public static ReplayPersistenceStatus NoResultFrame { get; } =
            new(true, "skipped_no_result_frame", null, null);

        public static ReplayPersistenceStatus NoFrames { get; } =
            new(true, "skipped_no_frames", null, null);

        public static ReplayPersistenceStatus Failed { get; } =
            new(
                true,
                "skipped_write_failed",
                FrameReplayFailureCodes.WriteFailed,
                ReplayWriteFailureSummary);
    }
}
