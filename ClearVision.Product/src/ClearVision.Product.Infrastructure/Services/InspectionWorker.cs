// InspectionWorker.cs
// 实时检测工作器
// 职责：在独立 Scope 中执行检测循环
// 生命周期：IHostedService（Singleton）
// 作者：架构修复方案 v2

using System.Collections;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
using ClearVision.Product.Infrastructure.Metrics;
using ClearVision.Product.Infrastructure.Replay;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// 实时检测工作器实现
/// 特性：
/// 1. IHostedService - 纳入 Host 生命周期管理
/// 2. 三重异常保护
/// 3. 优雅关机支持
/// 4. 独立 Scope 执行
/// </summary>
public class InspectionWorker : IHostedService, IInspectionWorker, IAsyncDisposable
{
    private const string TraceabilityFieldName = "Traceability";
    private static readonly JsonSerializerOptions FlowHashJsonOptions = new() { WriteIndented = false };

    private static string SanitizeLogValue(object? value)
    {
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IInspectionRuntimeCoordinator _coordinator;
    private readonly IInspectionEventBus _eventBus;
    private readonly ILogger<InspectionWorker> _logger;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly InspectionMetrics _metrics;
    private readonly IImageCacheRepository _imageCacheRepository;
    private readonly IAnalysisDataBuilder _analysisDataBuilder;
    private readonly IInspectionImagePersistenceService _imagePersistenceService;
    private readonly IFrameReplayRecorderFactory _replayRecorderFactory;

    // 并发控制：跟踪运行中的任务
    private readonly ConcurrentDictionary<Guid, RunningTaskEntry> _runningTasks = new();

    // 关机控制
    private readonly SemaphoreSlim _shutdownLock = new(1, 1);
    private readonly object _shutdownTaskSync = new();
    private Task? _gracefulShutdownTask;
    private volatile bool _isShuttingDown = false;
    private int _disposeState = 0;

    // 未处理异常记录
    private readonly ConcurrentDictionary<Guid, ExceptionRecord> _unhandledExceptions = new();

    private record RunningTaskEntry
    {
        public required Guid ProjectId { get; init; }
        public required Guid SessionId { get; init; }
        public required Task Task { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public required DateTime StartedAt { get; init; }
        public TaskCompletionSource<bool> ExitCompletion { get; init; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private class ExceptionRecord
    {
        public required Exception Exception { get; init; }
        public required DateTime Timestamp { get; init; }
        public required string Context { get; init; }
    }

    public InspectionWorker(
        IServiceScopeFactory scopeFactory,
        IInspectionRuntimeCoordinator coordinator,
        IInspectionEventBus eventBus,
        ILogger<InspectionWorker> logger,
        IHostApplicationLifetime lifetime,
        InspectionMetrics metrics,
        IImageCacheRepository imageCacheRepository,
        IAnalysisDataBuilder analysisDataBuilder,
        IInspectionImagePersistenceService? imagePersistenceService = null,
        IFrameReplayRecorderFactory? replayRecorderFactory = null)
    {
        _scopeFactory = scopeFactory;
        _coordinator = coordinator;
        _eventBus = eventBus;
        _logger = logger;
        _lifetime = lifetime;
        _metrics = metrics;
        _imageCacheRepository = imageCacheRepository;
        _analysisDataBuilder = analysisDataBuilder;
        _imagePersistenceService = imagePersistenceService ?? NullInspectionImagePersistenceService.Instance;
        _replayRecorderFactory = replayRecorderFactory ?? FrameReplayRecorderFactory.Instance;

        // 订阅应用关闭事件
        _lifetime.ApplicationStopping.Register(OnApplicationStopping);
    }

    public InspectionWorker(
        IServiceScopeFactory scopeFactory,
        IInspectionRuntimeCoordinator coordinator,
        IInspectionEventBus eventBus,
        ILogger<InspectionWorker> logger,
        IHostApplicationLifetime lifetime,
        InspectionMetrics metrics)
        : this(
            scopeFactory,
            coordinator,
            eventBus,
            logger,
            lifetime,
            metrics,
            new ClearVision.Product.Infrastructure.Repositories.LruImageCacheRepository(),
            new AnalysisDataBuilder())
    {
    }

    public InspectionWorker(
        IServiceScopeFactory scopeFactory,
        IInspectionRuntimeCoordinator coordinator,
        IInspectionEventBus eventBus,
        ILogger<InspectionWorker> logger,
        IHostApplicationLifetime lifetime,
        InspectionMetrics metrics,
        IAnalysisDataBuilder analysisDataBuilder)
        : this(
            scopeFactory,
            coordinator,
            eventBus,
            logger,
            lifetime,
            metrics,
            new ClearVision.Product.Infrastructure.Repositories.LruImageCacheRepository(),
            analysisDataBuilder)
    {
    }

    #region IHostedService Implementation

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("[InspectionWorker] 工作器已启动，准备接受任务");
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await EnsureGracefulShutdownAsync(cancellationToken);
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

    #endregion

    #region IInspectionWorker Implementation

    public async Task<bool> TryStartRunAsync(
        Guid sessionId,
        ExecutionSnapshot snapshot,
        string? cameraId,
        ExecutionSnapshot? shadowCandidateSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var projectId = snapshot.ProjectId;
        if (shadowCandidateSnapshot != null &&
            (shadowCandidateSnapshot.RunMode != ExecutionRunMode.ShadowCandidate ||
             shadowCandidateSnapshot.ShadowRole != ShadowExecutionRole.Candidate ||
             string.Equals(shadowCandidateSnapshot.FlowHash, snapshot.FlowHash, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogWarning(
                "[InspectionWorker] Rejected shadow candidate without an independent candidate identity. ProjectId={ProjectId}",
                projectId);
            return false;
        }

        // Repeat the immutable authority check at the worker boundary before
        // registering a background task. InspectionService performs the
        // repository-aware admission first; this local guard prevents a future
        // internal caller from reaching state, event, or device work with an
        // invalid snapshot.
        try
        {
            await using var validationScope = _scopeFactory.CreateAsyncScope();
            var flowExecution = validationScope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
            if (!await TryValidateSnapshotAsync(flowExecution, snapshot, "primary", CancellationToken.None) ||
                (shadowCandidateSnapshot != null &&
                 !await TryValidateSnapshotAsync(flowExecution, shadowCandidateSnapshot, "shadow-candidate", CancellationToken.None)))
            {
                return false;
            }

            var requestedCameraBindingId = ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(
                snapshot.CreateExecutionFlow())
                ? null
                : cameraId;
            if (!TryResolveAuthoritativeExternalCameraBinding(snapshot, requestedCameraBindingId, out cameraId))
            {
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "[InspectionWorker] Snapshot validation failed before run registration. ProjectId={ProjectId}",
                projectId);
            return false;
        }

        if (_isShuttingDown)
        {
            _logger.LogWarning("[InspectionWorker] 拒绝新任务，正在关机中: {ProjectId}", projectId);
            return false;
        }

        // 防重复启动检查
        if (_runningTasks.ContainsKey(projectId))
        {
            _logger.LogWarning("[InspectionWorker] 项目 {ProjectId} 已有运行中任务", projectId);
            return false;
        }

        // 创建新的 CancellationTokenSource（与 HTTP 请求无关）
        var coordinatorToken = _coordinator.GetCancellationToken(projectId);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(coordinatorToken);
        var exitCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Create the task before registration, but keep execution gated until bookkeeping is complete.
        var task = Task.Run(async () =>
        {
            await startGate.Task.ConfigureAwait(false);
            await RunWithTripleExceptionProtectionAsync(snapshot, shadowCandidateSnapshot, sessionId, cameraId, cts.Token);
        }, CancellationToken.None);

        var taskEntry = new RunningTaskEntry
        {
            ProjectId = projectId,
            SessionId = sessionId,
            Cts = cts,
            StartedAt = DateTime.UtcNow,
            Task = task,
            ExitCompletion = exitCompletion
        };

        // 注册到运行任务字典
        if (!_runningTasks.TryAdd(projectId, taskEntry))
        {
            // 竞争失败，取消任务
            await cts.CancelAsync();
            startGate.TrySetCanceled(CancellationToken.None);
            cts.Dispose();
            return false;
        }

        // 任务完成后清理
        // Clean up bookkeeping when the background task exits.
        _ = task
            .ContinueWith(_ => CleanupTaskAsync(projectId, taskEntry), TaskScheduler.Default)
            .Unwrap();

        _metrics.IncrementActiveWorkers();
        _metrics.UpdateActiveSessions(_runningTasks.Count);

        _logger.LogInformation("[InspectionWorker] 任务已启动: {ProjectId}, Session: {SessionId}",
            projectId, sessionId);

        startGate.TrySetResult();
        return true;
    }

    public async Task<bool> WaitForRunExitAsync(
        Guid projectId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        return await WaitForRunExitCoreAsync(projectId, null, timeout, cancellationToken);
    }

    public async Task<bool> WaitForRunExitAsync(
        Guid projectId,
        Guid sessionId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        return await WaitForRunExitCoreAsync(projectId, sessionId, timeout, cancellationToken);
    }

    private async Task<bool> WaitForRunExitCoreAsync(
        Guid projectId,
        Guid? sessionId,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (!_runningTasks.TryGetValue(projectId, out var entry))
        {
            return true;
        }

        if (sessionId.HasValue && entry.SessionId != sessionId.Value)
        {
            return true;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await entry.ExitCompletion.Task.WaitAsync(timeoutCts.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    #endregion

    #region Core Execution Logic

    /// <summary>
    /// 三重异常保护
    /// 第一层：Worker 级
    /// 第二层：Coordinator 级
    /// 第三层：Scope 级（在 RunWithScopeAsync 中）
    /// </summary>
    private async Task RunWithTripleExceptionProtectionAsync(
        ExecutionSnapshot snapshot,
        ExecutionSnapshot? shadowCandidateSnapshot,
        Guid sessionId,
        string? cameraId,
        CancellationToken ct)
    {
        var projectId = snapshot.ProjectId;
        // 第一层保护：Worker 级
        try
        {
            await RunWithScopeAsync(snapshot, shadowCandidateSnapshot, sessionId, cameraId, ct);
            await EnsureStoppedStateAsync(projectId, sessionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogInformation("[InspectionWorker] 任务正常取消: {ProjectId}", projectId);
            await EnsureStoppedStateAsync(projectId, sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[InspectionWorker] 任务异常: {ProjectId}", projectId);

            // 第二层保护：Coordinator 级
            try
            {
                _coordinator.MarkAsFaulted(
                    projectId,
                    sessionId,
                    ex.Message,
                    stopReasonCode: IsCameraStreamFaultException(ex)
                        ? RuntimeStopReasonCodes.CameraStreamLost
                        : RuntimeStopReasonCodes.ProtectionConsecutiveFailure,
                    stopReasonMessage: ex.Message,
                    recoveryAction: "排查异常原因并确认设备连接状态后重新启动。");
            }
            catch (Exception coordEx)
            {
                _logger.LogCritical(coordEx, "[InspectionWorker] Coordinator 也失败，记录到未处理异常");
                _unhandledExceptions[sessionId] = new ExceptionRecord
                {
                    Exception = ex,
                    Timestamp = DateTime.UtcNow,
                    Context = $"Project: {projectId}, Session: {sessionId}"
                };
            }
        }
    }

    /// <summary>
    /// 在独立 Scope 中执行检测循环
    /// 第三层保护：Scope 级
    /// </summary>
    private async Task RunWithScopeAsync(
        ExecutionSnapshot snapshot,
        ExecutionSnapshot? shadowCandidateSnapshot,
        Guid sessionId,
        string? cameraId,
        CancellationToken ct)
    {
        var projectId = snapshot.ProjectId;
        var flow = snapshot.CreateExecutionFlow();
        // 第三层保护：Scope 级
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();

            // Revalidate at the actual dispatch scope before resolving resource
            // consumers or changing run-visible state. This closes the gap
            // between task registration and background execution.
            var flowExecution = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
            if (!await TryValidateSnapshotAsync(flowExecution, snapshot, "primary", ct) ||
                (shadowCandidateSnapshot != null &&
                 !await TryValidateSnapshotAsync(flowExecution, shadowCandidateSnapshot, "shadow-candidate", ct)))
            {
                throw new InvalidOperationException(
                    "ADMISSION_EXECUTION_SNAPSHOT_INVALID: Realtime execution snapshot was rejected before dispatch.");
            }

            var requestedCameraBindingId = ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow)
                ? null
                : cameraId;
            if (!TryResolveAuthoritativeExternalCameraBinding(snapshot, requestedCameraBindingId, out cameraId))
            {
                throw new InvalidOperationException(
                    "ADMISSION_EXTERNAL_CAMERA_BINDING_MISMATCH: Realtime camera does not match the immutable execution snapshot.");
            }

            // Resolve resource consumers only after authority validation.
            var imageAcquisition = scope.ServiceProvider.GetRequiredService<IImageAcquisitionService>();
            var resultChannelWriter = scope.ServiceProvider.GetRequiredService<IInspectionResultChannelWriter>();
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<InspectionWorker>>();
            var streamCoordinator = scope.ServiceProvider.GetService<ICameraFrameStreamCoordinator>();
            var configurationService = scope.ServiceProvider.GetService<IConfigurationService>();
            var stopOutputWriter = scope.ServiceProvider.GetService<IProtectionStopOutputWriter>();
            var projectSaveCoordinator = scope.ServiceProvider.GetService<ProjectSaveCoordinator>();
            var projectVariableSessions = scope.ServiceProvider.GetService<ProjectVariableSessionRegistry>();
            var globalVariables = snapshot.CreateGlobalVariables();
            IProjectVariableSession? projectVariableSession;
            ProjectVariableBindingIndex? projectVariableBindingIndex;
            if (projectVariableSessions == null && globalVariables.Variables.Count > 0)
            {
                throw new InvalidOperationException(
                    "GV040: project global variable formal execution requires ProjectVariableSessionRegistry.");
            }

            projectVariableSession = globalVariables.Variables.Count == 0
                ? null
                : projectVariableSessions?.GetOrCreate(projectId, globalVariables);
            projectVariableBindingIndex = projectVariableSession == null
                ? null
                : ProjectVariableBindingIndex.Build(globalVariables);

            // 创建日志上下文
            // Create the logging / correlation scope for this run.
            using var inspectionScope = InspectionContext.BeginScope(projectId, sessionId);
            var correlationId = InspectionContext.Current?.CorrelationId ?? sessionId;

            using (logger.BeginInspectionScope(correlationId, projectId, sessionId))
            {
                _coordinator.UpdateSessionStatus(projectId, sessionId, RuntimeStatus.Running);
                logger.LogInformation("[InspectionWorker] 开始检测循环");

                // 发布状态变更事件：Running
                await _eventBus.PublishAsync(new InspectionStateChangedEvent
                {
                    ProjectId = projectId,
                    SessionId = sessionId,
                    OldState = "Starting",
                    NewState = "Running"
                }, ct);

                // 执行检测循环
                await RunRealtimeLoopAsync(
                    snapshot,
                    shadowCandidateSnapshot,
                    sessionId,
                    cameraId,
                    ResolveContinuousInspectionMode(scope.ServiceProvider, cameraId, flow),
                    streamCoordinator,
                    IsFrameDrivenExecution(flow, cameraId, scope.ServiceProvider),
                    IsBlockingSoftwareTriggerExecution(flow, cameraId, scope.ServiceProvider),
                    flowExecution,
                    imageAcquisition,
                    resultChannelWriter,
                    configurationService,
                    stopOutputWriter,
                    projectSaveCoordinator,
                    projectVariableSessions,
                    projectVariableSession,
                    projectVariableBindingIndex,
                    ct);

                logger.LogInformation("[InspectionWorker] 检测循环结束");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[InspectionWorker] Scope 级异常: {ProjectId}", projectId);

            // 发布故障事件
            var stopReasonCode = IsCameraStreamFaultException(ex)
                ? RuntimeStopReasonCodes.CameraStreamLost
                : RuntimeStopReasonCodes.ProtectionConsecutiveFailure;
            await _eventBus.PublishAsync(new InspectionStateChangedEvent
            {
                ProjectId = projectId,
                SessionId = sessionId,
                OldState = "Running",
                NewState = "Faulted",
                ErrorMessage = ex.Message,
                StopReasonCode = stopReasonCode,
                StopReasonMessage = ex.Message,
                RecoveryAction = IsCameraStreamFaultException(ex)
                    ? "检查相机网线、供电及连接状态后重新启动。"
                    : "排查异常原因并确认设备连接状态后重新启动。"
            }, CancellationToken.None);

            throw; // 抛到外层，由第一层保护处理
        }
    }

    private async Task<bool> TryValidateSnapshotAsync(
        IFlowExecutionService flowExecution,
        ExecutionSnapshot snapshot,
        string role,
        CancellationToken cancellationToken)
    {
        var validation = await flowExecution.ValidateSnapshotAsync(snapshot, cancellationToken);
        if (validation.IsValid)
        {
            return true;
        }

        _logger.LogWarning(
            "[InspectionWorker] Rejected {SnapshotRole} execution snapshot before side effects. " +
            "ProjectId={ProjectId}, SnapshotId={SnapshotId}, Errors={Errors}",
            role,
            snapshot.ProjectId,
            snapshot.SnapshotId,
            validation.Errors.Count == 0 ? "unspecified" : string.Join("; ", validation.Errors));
        return false;
    }

    private bool TryResolveAuthoritativeExternalCameraBinding(
        ExecutionSnapshot snapshot,
        string? requestedCameraBindingId,
        out string? authoritativeCameraBindingId)
    {
        authoritativeCameraBindingId = null;
        if (snapshot.ExternalCapabilities.HasFlag(ExecutionSideEffect.DeviceRead))
        {
            if (!snapshot.ResourceBindings.TryGetValue("CameraBindingId", out var boundCameraBindingId) ||
                string.IsNullOrWhiteSpace(boundCameraBindingId))
            {
                _logger.LogWarning(
                    "[InspectionWorker] External camera authority is missing its immutable binding. SnapshotId={SnapshotId}",
                    snapshot.SnapshotId);
                return false;
            }

            authoritativeCameraBindingId = boundCameraBindingId.Trim();
        }

        if (!string.IsNullOrWhiteSpace(requestedCameraBindingId) &&
            !string.Equals(
                requestedCameraBindingId.Trim(),
                authoritativeCameraBindingId,
                StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "[InspectionWorker] Rejected camera binding mismatch. SnapshotId={SnapshotId}",
                snapshot.SnapshotId);
            authoritativeCameraBindingId = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 实时检测循环
    /// </summary>
    private async Task RunRealtimeLoopAsync(
        ExecutionSnapshot snapshot,
        ExecutionSnapshot? shadowCandidateSnapshot,
        Guid sessionId,
        string? cameraId,
        ContinuousInspectionMode continuousInspectionMode,
        ICameraFrameStreamCoordinator? streamCoordinator,
        bool frameDrivenExecution,
        bool blockingSoftwareTriggerExecution,
        IFlowExecutionService flowExecution,
        IImageAcquisitionService imageAcquisition,
        IInspectionResultChannelWriter resultChannelWriter,
        IConfigurationService? configurationService,
        IProtectionStopOutputWriter? stopOutputWriter,
        ProjectSaveCoordinator? projectSaveCoordinator,
        ProjectVariableSessionRegistry? projectVariableSessions,
        IProjectVariableSession? projectVariableSession,
        ProjectVariableBindingIndex? projectVariableBindingIndex,
        CancellationToken ct)
    {
        var projectId = snapshot.ProjectId;
        var flow = snapshot.CreateExecutionFlow();
        if (continuousInspectionMode == ContinuousInspectionMode.Primary)
        {
            if (streamCoordinator == null ||
                !TryResolveContinuousInspectionConfig(flow, cameraId, out var continuousCameraId, out var continuousConfig))
            {
                throw new InvalidOperationException(
                    "ADMISSION_EXTERNAL_CAMERA_BINDING_INVALID: Continuous inspection requires the authoritative snapshot camera binding and configuration.");
            }
            else
            {
                var continuousWorker = new ClearVision.Product.Infrastructure.Continuous.ContinuousInspectionWorker(
                    _logger,
                    _replayRecorderFactory);
                await continuousWorker.RunAsync(
                    snapshot,
                    sessionId,
                    continuousCameraId,
                    continuousConfig,
                    continuousInspectionMode,
                    streamCoordinator,
                    flowExecution,
                    resultChannelWriter,
                    _imagePersistenceService,
                    _eventBus,
                    ct,
                    () => ResolveContinuousInspectionMode(flow, cameraId),
                    _imageCacheRepository,
                    projectVariableSession,
                    projectVariableBindingIndex,
                    CreateProjectVariableCommitHandler(projectId, projectVariableSessions),
                    projectSaveCoordinator,
                    resolveProjectVariableSession: projectVariableSession == null || projectVariableSessions == null
                        ? null
                        : () => projectVariableSessions.GetOrCreate(projectId, snapshot.CreateGlobalVariables()),
                    configurationService: configurationService,
                    protectionStopOutputWriter: stopOutputWriter,
                    onProtectionStop: decision => HandleProtectionStopAsync(
                        projectId,
                        sessionId,
                        decision,
                        configurationService,
                        stopOutputWriter,
                        writeOutput: false));
                return;
            }
        }

        const int minIntervalMs = 100;
        const int maxIntervalMs = 5000;
        int currentIntervalMs = 500;
        int cycleCount = 0;
        var protectionTracker = new RuntimeProtectionTracker();

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var currentContinuousInspectionMode = ResolveContinuousInspectionMode(flow, cameraId);
                if (currentContinuousInspectionMode == ContinuousInspectionMode.Primary)
                {
                    await RunRealtimeLoopAsync(
                        snapshot,
                        shadowCandidateSnapshot,
                        sessionId,
                        cameraId,
                        currentContinuousInspectionMode,
                        streamCoordinator,
                        frameDrivenExecution,
                        blockingSoftwareTriggerExecution,
                        flowExecution,
                        imageAcquisition,
                        resultChannelWriter,
                        configurationService,
                        stopOutputWriter,
                        projectSaveCoordinator,
                        projectVariableSessions,
                        projectVariableSession,
                        projectVariableBindingIndex,
                        ct);
                    return;
                }

                var startTime = DateTime.UtcNow;
                var waitAttemptStartedAtUtc = DateTimeOffset.UtcNow;
                cycleCount++;
                var cycleSucceeded = false;
                var protectionOptions = ResolveRuntimeProtectionOptions(configurationService);
                var acquireWaitSlice = ComputeAcquireWaitSlice(protectionOptions, protectionTracker, waitAttemptStartedAtUtc);

                try
                {
                    _logger.LogDebug("[InspectionWorker] 开始第 {CycleCount} 轮检测", cycleCount);

                    // 执行单轮检测
                    var result = await ExecuteCycleCoreAsync(
                        snapshot,
                        currentContinuousInspectionMode == ContinuousInspectionMode.Shadow
                            ? shadowCandidateSnapshot
                            : null,
                        sessionId,
                        cameraId,
                        currentContinuousInspectionMode,
                        streamCoordinator,
                        flowExecution,
                        imageAcquisition,
                        configurationService,
                        projectSaveCoordinator,
                        projectVariableSessions,
                        projectVariableSession,
                        projectVariableBindingIndex,
                        acquireWaitSlice,
                        ct);

                    var canonicalOutcome = result.GetOutcome();
                    if (canonicalOutcome.Execution == ExecutionOutcome.Skipped)
                    {
                        currentIntervalMs = 500;
                        cycleSucceeded = true;

                        await _eventBus.PublishAsync(new InspectionProgressEvent
                        {
                            ProjectId = projectId,
                            SessionId = sessionId,
                            ProcessedCount = cycleCount
                        }, ct);

                        protectionTracker.MissingMaterialWaitStartedAtUtc ??= waitAttemptStartedAtUtc;
                        var waitDecision = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                            protectionOptions,
                            protectionTracker,
                            DateTimeOffset.UtcNow);
                        if (waitDecision.ShouldStop)
                        {
                            _logger.LogWarning(
                                "[InspectionWorker] 缺料等待超时，触发保护停机: {ProjectId}, ElapsedSeconds={ElapsedSeconds:F1}, Threshold={Threshold}",
                                projectId,
                                waitDecision.MissingMaterialElapsedSeconds ?? 0d,
                                protectionOptions.MissingMaterialTimeoutSeconds);
                            await HandleProtectionStopAsync(
                                projectId,
                                sessionId,
                                waitDecision,
                                configurationService,
                                stopOutputWriter);
                            break;
                        }
                    }
                    else
                    {
                        await resultChannelWriter.WriteAsync(result, ct);

                        var outputPayload = EnsureTraceabilityPayload(
                            AnalysisPayloadSerialization.DeserializeJsonDictionary(result.OutputDataJson),
                            result);
                        var analysisPayload = EnsureTraceabilityPayload(
                            AnalysisPayloadSerialization.DeserializeJsonDictionary(result.AnalysisDataJson),
                            result);

                        await _eventBus.PublishAsync(new InspectionResultEvent
                        {
                            ProjectId = projectId,
                            SessionId = sessionId,
                            ResultId = result.Id,
                            ImageId = result.ImageId,
                            Status = result.Status.ToString(),
                            ExecutionOutcome = canonicalOutcome.Execution.ToString(),
                            DecisionOutcome = canonicalOutcome.Decision.ToString(),
                            DecisionSource = canonicalOutcome.DecisionSource,
                            ReasonCode = canonicalOutcome.ReasonCode,
                            HasJudgmentSignal = canonicalOutcome.HasJudgmentSignal,
                            DefectCount = result.Defects.Count,
                            ProcessingTimeMs = result.ProcessingTimeMs,
                            ErrorMessage = result.ErrorMessage,
                            OutputImageBase64 = BuildInlineOutputImageBase64(result),
                            OutputData = outputPayload,
                            AnalysisData = analysisPayload
                        }, ct);
                        _metrics.RecordDetectionLatency(result.ProcessingTimeMs, result.Status.ToString());
                        _metrics.RecordInspectionCompleted(result.Status.ToString(), result.Defects.Count);

                        // 【架构修复 v2】发布进度事件
                        await _eventBus.PublishAsync(new InspectionProgressEvent
                        {
                            ProjectId = projectId,
                            SessionId = sessionId,
                            ProcessedCount = cycleCount
                        }, ct);

                        var protectionDecision = RuntimeProtectionEvaluator.EvaluateOutcome(
                            protectionOptions,
                            protectionTracker,
                            canonicalOutcome);
                        if (protectionDecision.ShouldStop)
                        {
                            _logger.LogWarning(
                                "[InspectionWorker] 触发运行保护停机: {ProjectId}, Code={StopReasonCode}, Message={StopReasonMessage}",
                                projectId,
                                protectionDecision.StopReasonCode,
                                protectionDecision.StopReasonMessage);
                            await HandleProtectionStopAsync(
                                projectId,
                                sessionId,
                                protectionDecision,
                                configurationService,
                                stopOutputWriter);
                            break;
                        }

                        if (canonicalOutcome.Execution is ExecutionOutcome.Failed or ExecutionOutcome.TimedOut)
                        {
                            _metrics.RecordInspectionFailed(result.ErrorMessage ?? canonicalOutcome.Execution.ToString());
                            currentIntervalMs = Math.Min(currentIntervalMs * 2, maxIntervalMs);
                        }
                        else
                        {
                            currentIntervalMs = 500;
                            cycleSucceeded = true;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw; // 正常取消，退出循环
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[InspectionWorker] 第 {CycleCount} 轮检测异常", cycleCount);
                    _metrics.RecordInspectionFailed(ex.GetType().Name);
                    var isCameraStreamLost = IsCameraStreamFaultException(ex);
                    var isReconnectLimit = IsCameraReconnectLimitException(ex);
                    var failureDecision = RuntimeProtectionEvaluator.EvaluateFailure(
                        protectionOptions,
                        protectionTracker,
                        ex.Message,
                        isCameraStreamLost);
                    if (isReconnectLimit || failureDecision.ShouldStop)
                    {
                        var stopDecision = failureDecision.ShouldStop
                            ? failureDecision
                            : new RuntimeProtectionDecision(
                                ShouldStop: true,
                                TargetStatus: RuntimeStatus.Faulted,
                                StopReasonCode: RuntimeStopReasonCodes.CameraStreamLost,
                                StopReasonMessage: $"相机采集流重连超限，已触发故障停机：{ex.Message}",
                                RecoveryAction: "检查相机网线、供电及连接状态后重新启动。",
                                ConsecutiveNgCount: protectionTracker.ConsecutiveNgCount,
                                ConsecutiveFailureCount: protectionTracker.ConsecutiveFailureCount,
                                MissingMaterialElapsedSeconds: protectionTracker.MissingMaterialElapsedSeconds);
                        await HandleProtectionStopAsync(
                            projectId,
                            sessionId,
                            stopDecision,
                            configurationService,
                            stopOutputWriter);
                        break;
                    }
                    currentIntervalMs = Math.Min(currentIntervalMs * 2, maxIntervalMs);
                }

                // 计算间隔
                var elapsedMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
                if ((frameDrivenExecution || blockingSoftwareTriggerExecution) && cycleSucceeded)
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }

                    await Task.Yield();
                    continue;
                }

                var delayMs = Math.Max(currentIntervalMs - elapsedMs, minIntervalMs);

                try
                {
                    await Task.Delay(delayMs, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            await ReleaseFrameDrivenStreamIfIdleAsync(streamCoordinator, flow, cameraId, frameDrivenExecution);
            _logger.LogInformation("[InspectionWorker] 检测循环结束，共执行 {CycleCount} 轮", cycleCount);
        }
    }

    private async Task ReleaseFrameDrivenStreamIfIdleAsync(
        ICameraFrameStreamCoordinator? streamCoordinator,
        OperatorFlow flow,
        string? cameraId,
        bool frameDrivenExecution)
    {
        if (!frameDrivenExecution ||
            streamCoordinator == null ||
            !TryResolveCycleCameraId(flow, cameraId, out var releaseCameraId))
        {
            return;
        }

        try
        {
            await streamCoordinator.ReleaseIdleStreamAsync(releaseCameraId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[InspectionWorker] Failed to release idle camera stream after realtime loop stopped. CameraId={CameraId}", SanitizeLogValue(releaseCameraId));
        }
    }

    private static RuntimeProtectionOptions ResolveRuntimeProtectionOptions(IConfigurationService? configurationService)
    {
        return RuntimeProtectionOptions.FromRuntimeConfig(configurationService?.GetCurrent()?.Runtime);
    }

    private static TimeSpan? ComputeAcquireWaitSlice(
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        DateTimeOffset nowUtc)
    {
        if (!options.ApplyProtectionRules || options.MissingMaterialTimeoutSeconds <= 0)
        {
            return null;
        }

        var waitStart = tracker.MissingMaterialWaitStartedAtUtc ?? nowUtc;
        var remaining = TimeSpan.FromSeconds(options.MissingMaterialTimeoutSeconds) - (nowUtc - waitStart);
        if (remaining <= TimeSpan.Zero)
        {
            return TimeSpan.FromMilliseconds(50);
        }

        var clampedMs = Math.Clamp(remaining.TotalMilliseconds, 50d, 1000d);
        return TimeSpan.FromMilliseconds(clampedMs);
    }

    private static bool IsCameraStreamFaultException(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current.Message.Contains("stopped producing frames", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("lost connection", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("exceeded maximum reconnect limit", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCameraReconnectLimitException(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current.Message.Contains("exceeded maximum reconnect limit", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private async Task HandleProtectionStopAsync(
        Guid projectId,
        Guid sessionId,
        RuntimeProtectionDecision decision,
        IConfigurationService? configurationService,
        IProtectionStopOutputWriter? stopOutputWriter,
        bool writeOutput = true)
    {
        string outputStatus;
        string? outputMessage;

        if (!writeOutput)
        {
            outputStatus = !string.IsNullOrWhiteSpace(decision.ProtectionStopOutputStatus)
                ? decision.ProtectionStopOutputStatus!
                : ProtectionStopOutputStatuses.NotConfigured;
            outputMessage = decision.ProtectionStopOutputMessage;
        }
        else
        {
            var runtime = configurationService?.GetCurrent()?.Runtime;
            var hasPlcProfile = !string.IsNullOrWhiteSpace(runtime?.ProtectionStopPlcProfileId);
            var hasPlcAddress = !string.IsNullOrWhiteSpace(runtime?.ProtectionStopPlcAddress);
            if (!hasPlcProfile && !hasPlcAddress)
            {
                outputStatus = ProtectionStopOutputStatuses.NotConfigured;
                outputMessage = "仅软件已停机，未配置保护停机 PLC 输出。";
            }
            else if (stopOutputWriter == null)
            {
                outputStatus = ProtectionStopOutputStatuses.Failed;
                outputMessage = "已配置保护停机 PLC 输出，但当前运行宿主未注册 PLC 输出服务；仅软件已停机，实际设备停机状态未知，请立即现场确认。";
                _logger.LogError(
                    "[InspectionWorker] {Message} ProjectId={ProjectId}, Reason={Reason}",
                    outputMessage,
                    projectId,
                    decision.StopReasonCode);
            }
            else
            {
                try
                {
                    var writeResult = await stopOutputWriter.TryWriteProtectionStopAsync(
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
                        "[InspectionWorker] 保护停机 PLC 输出写入异常（实际设备停机状态未知，不阻塞软件停机）。ProjectId={ProjectId}",
                        projectId);
                }
            }
        }

        var outputFailedOrUnknown = outputStatus is ProtectionStopOutputStatuses.Failed or ProtectionStopOutputStatuses.Unknown;
        if (outputFailedOrUnknown)
        {
            _logger.LogError(
                "[InspectionWorker] 保护停机 PLC 输出未确认成功: ProjectId={ProjectId}, OutputStatus={OutputStatus}, Detail={Detail}",
                projectId,
                outputStatus,
                outputMessage);
        }

        var effectiveRecoveryAction = outputFailedOrUnknown
            ? string.IsNullOrWhiteSpace(decision.RecoveryAction)
                ? "请立即现场人工确认设备已安全停机，并检查 PLC 连接与保护停机点位写权限后再复位重启。"
                : $"请立即现场人工确认设备停机状态，并排查 PLC 停机输出故障；{decision.RecoveryAction}"
            : decision.RecoveryAction;

        var currentState = _coordinator.GetState(projectId);
        var oldStateName = currentState?.Status.ToString() ?? nameof(RuntimeStatus.Running);
        var isFault = decision.TargetStatus == RuntimeStatus.Faulted;

        try
        {
            await _eventBus.PublishAsync(new InspectionStateChangedEvent
            {
                ProjectId = projectId,
                SessionId = sessionId,
                OldState = oldStateName,
                NewState = decision.TargetStatus.ToString(),
                ErrorMessage = isFault ? decision.StopReasonMessage : null,
                StopReasonCode = decision.StopReasonCode,
                StopReasonMessage = decision.StopReasonMessage,
                RecoveryAction = effectiveRecoveryAction,
                ConsecutiveNgCount = decision.ConsecutiveNgCount,
                MissingMaterialElapsedSeconds = decision.MissingMaterialElapsedSeconds,
                ProtectionStopOutputStatus = outputStatus,
                ProtectionStopOutputMessage = outputMessage
            }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[InspectionWorker] 发布保护停机状态事件失败: {ProjectId}", projectId);
        }

        if (isFault)
        {
            _coordinator.MarkAsFaulted(
                projectId,
                sessionId,
                decision.StopReasonMessage ?? "运行保护触发故障停机",
                decision.StopReasonCode,
                decision.StopReasonMessage,
                effectiveRecoveryAction,
                decision.ConsecutiveNgCount,
                decision.MissingMaterialElapsedSeconds,
                outputStatus,
                outputMessage);
        }
        else
        {
            _coordinator.MarkAsStopped(
                projectId,
                sessionId,
                decision.StopReasonCode,
                decision.StopReasonMessage,
                effectiveRecoveryAction,
                decision.ConsecutiveNgCount,
                decision.MissingMaterialElapsedSeconds,
                outputStatus,
                outputMessage);
        }
    }

    /// <summary>
    /// 执行单轮检测
    /// </summary>
    private static bool IsFrameDrivenExecution(OperatorFlow flow, string? cameraId, IServiceProvider serviceProvider)
    {
        if (ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(cameraId) && flow.Operators.All(item => item.Type != OperatorType.ImageAcquisition))
        {
            return false;
        }

        var cameraManager = serviceProvider.GetService<ICameraManager>();
        if (cameraManager == null)
        {
            return false;
        }

        if (IsFrameDrivenBinding(cameraManager, cameraId))
        {
            return true;
        }

        foreach (var op in flow.Operators.Where(item => item.Type == OperatorType.ImageAcquisition))
        {
            var sourceType = op.Parameters
                .FirstOrDefault(parameter => parameter.Name.Equals("SourceType", StringComparison.OrdinalIgnoreCase))
                ?.Value?.ToString();
            sourceType = NormalizeOptionValue(sourceType);
            var bindingId = op.Parameters
                .FirstOrDefault(parameter => parameter.Name.Equals("CameraId", StringComparison.OrdinalIgnoreCase))
                ?.Value?.ToString();
            if (!string.Equals(sourceType, "Camera", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(sourceType) && !string.IsNullOrWhiteSpace(bindingId))
                {
                    // Continue to frame-driven binding check for legacy flows that only persisted CameraId.
                }
                else
                {
                    continue;
                }
            }
            if (IsFrameDrivenBinding(cameraManager, bindingId))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBlockingSoftwareTriggerExecution(OperatorFlow flow, string? cameraId, IServiceProvider serviceProvider)
    {
        if (ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow))
        {
            return false;
        }

        var cameraManager = serviceProvider.GetService<ICameraManager>();
        if (cameraManager == null)
        {
            return false;
        }

        if (IsBlockingSoftwareTriggerBinding(cameraManager, cameraId))
        {
            return true;
        }

        foreach (var op in flow.Operators.Where(item => item.Type == OperatorType.ImageAcquisition))
        {
            var sourceType = op.Parameters
                .FirstOrDefault(parameter => parameter.Name.Equals("SourceType", StringComparison.OrdinalIgnoreCase))
                ?.Value?.ToString();
            sourceType = NormalizeOptionValue(sourceType);
            var bindingId = op.Parameters
                .FirstOrDefault(parameter => parameter.Name.Equals("CameraId", StringComparison.OrdinalIgnoreCase))
                ?.Value?.ToString();
            if (!string.Equals(sourceType, "Camera", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(sourceType) && !string.IsNullOrWhiteSpace(bindingId))
                {
                    // Continue to trigger binding check for legacy flows that only persisted CameraId.
                }
                else
                {
                    continue;
                }
            }

            if (IsBlockingSoftwareTriggerBinding(cameraManager, bindingId))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeOptionValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim();
        var separatorIndex = normalized.IndexOf('|', StringComparison.Ordinal);
        return separatorIndex >= 0
            ? normalized[..separatorIndex].Trim()
            : normalized;
    }

    private static bool IsFrameDrivenBinding(ICameraManager cameraManager, string? cameraId)
    {
        var binding = cameraManager.FindBinding(cameraId);
        if (binding == null)
        {
            return false;
        }

        binding.Normalize();
        return CameraTriggerModeExtensions.Normalize(binding.TriggerMode).IsFrameDriven();
    }

    private static bool IsBlockingSoftwareTriggerBinding(ICameraManager cameraManager, string? cameraId)
    {
        var binding = cameraManager.FindBinding(cameraId);
        if (binding == null)
        {
            return false;
        }

        binding.Normalize();
        return binding.UsesEnterPhotoelectricTrigger() || binding.UsesSerialPhotoelectricTrigger();
    }

    private static ContinuousInspectionMode ResolveContinuousInspectionMode(
        IServiceProvider serviceProvider,
        string? cameraId,
        OperatorFlow flow)
    {
        var configurationService = serviceProvider.GetService<IConfigurationService>();
        var config = configurationService?.GetCurrent();
        if (config?.Features?.ContinuousInspection?.Enabled != true ||
            config.Features.ContinuousInspection.EmergencyRollback)
        {
            return ContinuousInspectionMode.Disabled;
        }

        if (!TryResolveCycleCameraId(flow, cameraId, out var resolvedCameraId))
        {
            return ContinuousInspectionMode.Disabled;
        }

        var binding = config.Cameras.FirstOrDefault(camera =>
            camera.Id.Equals(resolvedCameraId, StringComparison.OrdinalIgnoreCase) ||
            camera.SerialNumber.Equals(resolvedCameraId, StringComparison.OrdinalIgnoreCase));
        binding?.Normalize();
        return binding?.ContinuousInspection?.Mode ?? ContinuousInspectionMode.Disabled;
    }

    private ContinuousInspectionMode ResolveContinuousInspectionMode(OperatorFlow flow, string? cameraId)
    {
        using var scope = _scopeFactory.CreateScope();
        return ResolveContinuousInspectionMode(scope.ServiceProvider, cameraId, flow);
    }

    private bool TryResolveContinuousInspectionConfig(
        OperatorFlow flow,
        string? cameraId,
        out string resolvedCameraId,
        out ContinuousInspectionConfig config)
    {
        resolvedCameraId = string.Empty;
        config = new ContinuousInspectionConfig();

        using var scope = _scopeFactory.CreateScope();
        var configurationService = scope.ServiceProvider.GetService<IConfigurationService>();
        var appConfig = configurationService?.GetCurrent();
        if (appConfig?.Features?.ContinuousInspection?.Enabled != true ||
            appConfig.Features.ContinuousInspection.EmergencyRollback ||
            !TryResolveCycleCameraId(flow, cameraId, out resolvedCameraId))
        {
            return false;
        }

        var lookupCameraId = resolvedCameraId;
        var binding = appConfig.Cameras.FirstOrDefault(camera =>
            camera.Id.Equals(lookupCameraId, StringComparison.OrdinalIgnoreCase) ||
            camera.SerialNumber.Equals(lookupCameraId, StringComparison.OrdinalIgnoreCase));
        if (binding == null)
        {
            return false;
        }

        binding.Normalize();
        resolvedCameraId = binding.Id;
        config = binding.ContinuousInspection;
        return config.Mode != ContinuousInspectionMode.Disabled;
    }

    private static bool TryResolveCycleCameraId(OperatorFlow flow, string? cameraId, out string resolvedCameraId)
    {
        return ImageAcquisitionFlowAnalyzer.TryResolveCameraId(flow, cameraId, out resolvedCameraId);
    }

    private static ProjectVariableCommitHandler? CreateProjectVariableCommitHandler(
        Guid projectId,
        ProjectVariableSessionRegistry? projectVariableSessions)
    {
        if (projectVariableSessions == null)
        {
            return null;
        }

        return (workingSession, expectedVersions) =>
            projectVariableSessions.TryCommitAndPersist(projectId, workingSession, expectedVersions, out _, out var error)
                ? ProjectVariableCommitResult.Success()
                : ProjectVariableCommitResult.Failure(error);
    }

    private Task<InspectionResult> ExecuteCycleAsync(
        ExecutionSnapshot executionSnapshot,
        ExecutionSnapshot? shadowCandidateSnapshot,
        Guid sessionId,
        string? cameraId,
        ContinuousInspectionMode continuousInspectionMode,
        ICameraFrameStreamCoordinator? streamCoordinator,
        IFlowExecutionService flowExecution,
        IImageAcquisitionService imageAcquisition,
        IConfigurationService? configurationService,
        ProjectSaveCoordinator? projectSaveCoordinator,
        ProjectVariableSessionRegistry? projectVariableSessions,
        IProjectVariableSession? projectVariableSession,
        ProjectVariableBindingIndex? projectVariableBindingIndex,
        CancellationToken ct) =>
        ExecuteCycleCoreAsync(
            executionSnapshot,
            shadowCandidateSnapshot,
            sessionId,
            cameraId,
            continuousInspectionMode,
            streamCoordinator,
            flowExecution,
            imageAcquisition,
            configurationService,
            projectSaveCoordinator,
            projectVariableSessions,
            projectVariableSession,
            projectVariableBindingIndex,
            acquireWaitSlice: null,
            ct);

    private async Task<InspectionResult> ExecuteCycleCoreAsync(
        ExecutionSnapshot executionSnapshot,
        ExecutionSnapshot? shadowCandidateSnapshot,
        Guid sessionId,
        string? cameraId,
        ContinuousInspectionMode continuousInspectionMode,
        ICameraFrameStreamCoordinator? streamCoordinator,
        IFlowExecutionService flowExecution,
        IImageAcquisitionService imageAcquisition,
        IConfigurationService? configurationService,
        ProjectSaveCoordinator? projectSaveCoordinator,
        ProjectVariableSessionRegistry? projectVariableSessions,
        IProjectVariableSession? projectVariableSession,
        ProjectVariableBindingIndex? projectVariableBindingIndex,
        TimeSpan? acquireWaitSlice,
        CancellationToken ct)
    {
        var projectId = executionSnapshot.ProjectId;
        var flow = executionSnapshot.CreateExecutionFlow();
        var result = new InspectionResult(projectId);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            // 准备输入数据
            var inputData = new Dictionary<string, object>();
            var access = projectSaveCoordinator == null
                ? null
                : await projectSaveCoordinator.AcquireProjectAccessAsync(projectId, ct);
            await using (access)
            {
                bool snapshotValid;
                using (access?.EnterHeldScope())
                {
                    snapshotValid = await TryValidateSnapshotAsync(flowExecution, executionSnapshot, "cycle", ct);
                }

                if (!snapshotValid)
                {
                    throw new InvalidOperationException(
                        "ADMISSION_EXECUTION_SNAPSHOT_INVALID: Execution snapshot changed before camera acquisition.");
                }

                var requestedCameraBindingId = ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow)
                    ? null
                    : cameraId;
                if (!TryResolveAuthoritativeExternalCameraBinding(
                        executionSnapshot,
                        requestedCameraBindingId,
                        out cameraId))
                {
                    throw new InvalidOperationException(
                        "ADMISSION_EXTERNAL_CAMERA_BINDING_MISMATCH: Cycle camera does not match the immutable execution snapshot.");
                }

                // 如果指定了相机，预加载图像
                var shouldUseExternalCameraInput = !ImageAcquisitionFlowAnalyzer.ShouldBypassExternalCameraInput(flow);
                if (shouldUseExternalCameraInput &&
                    continuousInspectionMode is ContinuousInspectionMode.Primary or ContinuousInspectionMode.Shadow &&
                    streamCoordinator != null &&
                    TryResolveCycleCameraId(flow, cameraId, out var envelopeCameraId))
                {
                    using var acquireSliceCts = acquireWaitSlice.HasValue
                        ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                        : null;
                    if (acquireSliceCts != null && acquireWaitSlice.HasValue)
                    {
                        acquireSliceCts.CancelAfter(acquireWaitSlice.Value);
                    }

                    var acquireCt = acquireSliceCts?.Token ?? ct;
                    try
                    {
                        var envelope = await streamCoordinator.AcquireFrameEnvelopeAsync(envelopeCameraId, acquireCt);
                        inputData["ProvidedFrameEnvelope"] = envelope;
                    }
                    catch (TimeoutException)
                    {
                        stopwatch.Stop();
                        return CreateMissingMaterialWaitResult(projectId, executionSnapshot, sessionId, stopwatch.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException) when (acquireSliceCts != null && acquireSliceCts.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        stopwatch.Stop();
                        return CreateMissingMaterialWaitResult(projectId, executionSnapshot, sessionId, stopwatch.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            "CAMERA_ACQUISITION_FAILED: Continuous frame acquisition failed before flow dispatch.",
                            ex);
                    }
                }
                else if (shouldUseExternalCameraInput && !string.IsNullOrEmpty(cameraId))
                {
                    ClearVision.Product.Application.DTOs.ImageDto? imageDto = null;
                    using var acquireSliceCts = acquireWaitSlice.HasValue
                        ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                        : null;
                    if (acquireSliceCts != null && acquireWaitSlice.HasValue)
                    {
                        acquireSliceCts.CancelAfter(acquireWaitSlice.Value);
                    }

                    var acquireCt = acquireSliceCts?.Token ?? ct;
                    try
                    {
                        imageDto = await imageAcquisition.AcquireFromCameraAsync(cameraId, acquireCt);
                        if (!string.IsNullOrEmpty(imageDto.DataBase64))
                        {
                            var imageData = Convert.FromBase64String(imageDto.DataBase64);
                            inputData["Image"] = imageData;
                        }
                        else
                        {
                            throw new InvalidOperationException(
                                "CAMERA_ACQUISITION_FAILED: Camera returned no image before flow dispatch.");
                        }
                    }
                    catch (TimeoutException)
                    {
                        stopwatch.Stop();
                        return CreateMissingMaterialWaitResult(projectId, executionSnapshot, sessionId, stopwatch.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException) when (acquireSliceCts != null && acquireSliceCts.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        stopwatch.Stop();
                        return CreateMissingMaterialWaitResult(projectId, executionSnapshot, sessionId, stopwatch.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            "CAMERA_ACQUISITION_FAILED: Camera preload failed before flow dispatch.",
                            ex);
                    }
                    finally
                    {
                        if (imageDto?.Id is { } imageId && imageId != Guid.Empty)
                        {
                            try
                            {
                                await imageAcquisition.ReleaseImageAsync(imageId);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug(ex, "[InspectionWorker] Failed to release preloaded camera image cache. ImageId={ImageId}", imageId);
                            }
                        }
                    }
                }
            }

            // 执行流程（每轮从 Registry 获取当前权威变量会话，避免复用已提交后的过期版本快照）
            var activeProjectVariableSession = projectVariableSession == null
                ? null
                : projectVariableSessions?.GetOrCreate(projectId, executionSnapshot.CreateGlobalVariables())
                  ?? projectVariableSession;
            var flowResult = activeProjectVariableSession == null || projectVariableBindingIndex == null
                ? await flowExecution.ExecuteWithSnapshotAsync(executionSnapshot, inputData, cancellationToken: ct)
                : await flowExecution.ExecuteWithSnapshotAsync(
                    executionSnapshot,
                    inputData,
                    new ProjectVariableExecutionContext(
                        activeProjectVariableSession,
                        projectVariableBindingIndex,
                        Guid.NewGuid(),
                        commitHandler: CreateProjectVariableCommitHandler(projectId, projectVariableSessions)),
                    cancellationToken: ct);

            var outputData = flowResult.OutputData ?? new Dictionary<string, object>();
            flowResult.OutputData = outputData;

            stopwatch.Stop();
            _metrics.RecordFlowExecutionLatency(flowResult.ExecutionTimeMs, flowResult.IsSuccess);

            if (flowResult.WasShortCircuited)
            {
                outputData["NoMaterialFrame"] = true;
                outputData["StatusReason"] = "NoMaterialFrame";
                outputData["MissingJudgmentSignal"] = false;

                var skippedOutcome = InspectionOutcomeResolver.Resolve(flowResult, flow);
                InspectionOutcomeResolver.SetDiagnostics(outputData, skippedOutcome);
                result.SetOutcome(skippedOutcome, flowResult.ExecutionTimeMs);
                result.SetExecutionTraceability(
                    executionSnapshot,
                    TryResolveCalibrationBundleId(flowResult.OutputData),
                    sessionId);

                var skippedPayload = EnsureTraceabilityPayload(flowResult.OutputData, result);
                AnalysisPayloadSerialization.TrySetOutputDataJson(result, skippedPayload, _logger);
                return result;
            }

            // 判定状态
            var outcome = InspectionOutcomeResolver.Resolve(flowResult, flow);
            InspectionOutcomeResolver.SetDiagnostics(outputData, outcome);
            var status = LegacyInspectionStatusProjection.Project(outcome);

            result.SetOutcome(outcome, flowResult.ExecutionTimeMs);
            result.SetExecutionTraceability(
                executionSnapshot,
                TryResolveCalibrationBundleId(flowResult.OutputData),
                sessionId);

            // 提取输出图像
            var inspectionImage = ResolveInspectionImage(flowResult);
            if (inspectionImage != null)
            {
                result.SetOutputImage(inspectionImage);
            }

            AppendCanonicalDefects(result, flowResult.OutputData);

            var analysisData = _analysisDataBuilder.Build(flow, flowResult, status);
            var outputPayload = EnsureTraceabilityPayload(flowResult.OutputData, result);
            AnalysisPayloadSerialization.TrySetOutputDataJson(result, outputPayload, _logger);
            AnalysisPayloadSerialization.TrySetAnalysisDataJson(result, analysisData, _logger);
            if (continuousInspectionMode == ContinuousInspectionMode.Shadow)
            {
                await TryAppendShadowComparisonAsync(
                    result,
                    shadowCandidateSnapshot,
                    inputData,
                    flowExecution,
                    outcome,
                    activeProjectVariableSession,
                    projectVariableBindingIndex,
                    ct);
            }

            TryAppendTraceabilityToAnalysisPayload(result);
            await _imagePersistenceService.PersistAsync(result, ct);
            await CacheResultImageAsync(result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsCameraStreamFaultException(ex))
        {
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.SetOutcome(
                new InspectionOutcome(
                    ExecutionOutcome.Failed,
                    DecisionOutcome.Undetermined,
                    "InspectionWorker",
                    "CycleExecutionException",
                    ex.Message),
                stopwatch.ElapsedMilliseconds);
            result.SetExecutionTraceability(executionSnapshot, null, sessionId);

            var outputData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                ["StatusReason"] = $"CycleExecutionException:{ex.Message}",
                ["ErrorMessage"] = ex.Message
            };
            AnalysisPayloadSerialization.TrySetOutputDataJson(result, outputData, _logger);

            return result;
        }
    }

    private static InspectionResult CreateMissingMaterialWaitResult(
        Guid projectId,
        ExecutionSnapshot executionSnapshot,
        Guid sessionId,
        long processingTimeMs)
    {
        var result = new InspectionResult(projectId);
        result.SetOutcome(
            new InspectionOutcome(
                ExecutionOutcome.Skipped,
                DecisionOutcome.Undetermined,
                "TriggerWait",
                "TriggerWaitTimeout",
                "等待触发信号超时，进入等料计时。",
                HasJudgmentSignal: false),
            processingTimeMs);
        result.SetExecutionTraceability(executionSnapshot, null, sessionId);
        return result;
    }

    private static void AppendCanonicalDefects(
        InspectionResult result,
        IReadOnlyDictionary<string, object>? outputData)
    {
        if (!DetectionResultAdapter.TryExtractFromOutput(outputData, out var detections, out var hasDetectionPayload))
        {
            if (hasDetectionPayload)
            {
                throw new InvalidOperationException(
                    "DETECTION_OUTPUT_MALFORMED: The operator emitted an invalid detection payload.");
            }

            return;
        }

        foreach (var detection in detections)
        {
            result.AddDefect(new Defect(
                result.Id,
                DefectType.Other,
                detection.X,
                detection.Y,
                detection.Width,
                detection.Height,
                detection.Confidence,
                string.IsNullOrWhiteSpace(detection.Label) ? "unknown" : detection.Label));
        }
    }

    private async Task TryAppendShadowComparisonAsync(
        InspectionResult baselineResult,
        ExecutionSnapshot? candidateSnapshot,
        IReadOnlyDictionary<string, object> baselineInputs,
        IFlowExecutionService flowExecution,
        InspectionOutcome baselineOutcome,
        IProjectVariableSession? projectVariableSession,
        ProjectVariableBindingIndex? projectVariableBindingIndex,
        CancellationToken ct)
    {
        try
        {
            if (candidateSnapshot == null)
            {
                _logger.LogWarning(
                    "[InspectionWorker] Shadow disabled because no authoritative candidate snapshot was supplied. BaselineSnapshotId={SnapshotId}",
                    baselineResult.ExecutionSnapshotId);
                return;
            }

            if (candidateSnapshot.ProjectId != baselineResult.ProjectId ||
                candidateSnapshot.RunMode != ExecutionRunMode.ShadowCandidate ||
                candidateSnapshot.ShadowRole != ShadowExecutionRole.Candidate ||
                string.Equals(candidateSnapshot.FlowHash, baselineResult.FlowVersionHash, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning(
                    "[InspectionWorker] Shadow disabled because the candidate identity is invalid or identical to baseline. BaselineSnapshotId={SnapshotId}",
                    baselineResult.ExecutionSnapshotId);
                return;
            }

            if (!TryResolveShadowInputIdentity(baselineInputs, out var inputIdentity, out var sequence, out var correlationId))
            {
                _logger.LogWarning(
                    "[InspectionWorker] Shadow disabled because the baseline input has no immutable identity. BaselineSnapshotId={SnapshotId}",
                    baselineResult.ExecutionSnapshotId);
                return;
            }

            var started = DateTime.UtcNow;
            var candidateFlow = candidateSnapshot.CreateExecutionFlow();
            var shadowInputs = new Dictionary<string, object>(baselineInputs, StringComparer.OrdinalIgnoreCase);
            var shadowResult = projectVariableSession == null || projectVariableBindingIndex == null
                ? await flowExecution.ExecuteWithSnapshotAsync(candidateSnapshot, shadowInputs, cancellationToken: ct)
                : await flowExecution.ExecuteWithSnapshotAsync(
                    candidateSnapshot,
                    shadowInputs,
                    new ProjectVariableExecutionContext(
                        projectVariableSession,
                        projectVariableBindingIndex,
                        Guid.NewGuid(),
                        isPreview: true,
                        commitHandler: null),
                    cancellationToken: ct);
            var candidateOutcome = InspectionOutcomeResolver.Resolve(shadowResult, candidateFlow);
            var outcomeComparison = ShadowOutcomeComparison.Evaluate(baselineOutcome, candidateOutcome);
            var latencyMs = Math.Max(0, (DateTime.UtcNow - started).TotalMilliseconds);
            var comparison = new Dictionary<string, object?>
            {
                ["Mode"] = ContinuousInspectionMode.Shadow.ToString(),
                ["BaselineStatus"] = LegacyInspectionStatusProjection.Project(baselineOutcome).ToString(),
                ["ContinuousStatus"] = LegacyInspectionStatusProjection.Project(candidateOutcome).ToString(),
                ["Comparable"] = outcomeComparison.Comparable,
                ["ComparisonReason"] = outcomeComparison.ComparisonReason,
                ["BaselineExecution"] = baselineOutcome.Execution.ToString(),
                ["BaselineDecision"] = baselineOutcome.Decision.ToString(),
                ["CandidateExecution"] = candidateOutcome.Execution.ToString(),
                ["CandidateDecision"] = candidateOutcome.Decision.ToString(),
                ["Matched"] = outcomeComparison.Matched,
                ["BaselineFlowHash"] = baselineResult.FlowVersionHash,
                ["BaselineRevision"] = baselineResult.ProjectPersistenceRevision,
                ["BaselineSnapshotId"] = baselineResult.ExecutionSnapshotId?.ToString("D"),
                ["CandidateFlowHash"] = candidateSnapshot.FlowHash,
                ["CandidateRevision"] = candidateSnapshot.PersistenceRevision,
                ["CandidateSnapshotId"] = candidateSnapshot.SnapshotId.ToString("D"),
                ["CandidateDecisionConfigurationHash"] = candidateSnapshot.DecisionConfigurationHash,
                ["CandidateShadowRole"] = candidateSnapshot.ShadowRole.ToString(),
                ["InputIdentity"] = inputIdentity,
                ["Sequence"] = sequence,
                ["CorrelationId"] = correlationId,
                ["LatencyMs"] = latencyMs,
                ["Fps"] = null,
                ["DroppedFrames"] = null,
                ["QueueDepth"] = null,
                ["StatusReason"] = candidateOutcome.ReasonCode,
                ["ErrorMessage"] = candidateOutcome.Message
            };

            var outputPayload = AnalysisPayloadSerialization.DeserializeJsonDictionary(baselineResult.OutputDataJson)
                ?? new Dictionary<string, object>();
            outputPayload["ContinuousInspection"] = comparison;
            outputPayload["ShadowComparison"] = comparison;
            AnalysisPayloadSerialization.TrySetOutputDataJson(baselineResult, outputPayload, _logger);

            var analysisPayload = AnalysisPayloadSerialization.DeserializeJsonDictionary(baselineResult.AnalysisDataJson)
                ?? new Dictionary<string, object>();
            analysisPayload["continuousInspection"] = comparison;
            analysisPayload["shadowComparison"] = comparison;
            baselineResult.SetAnalysisDataJson(JsonSerializer.Serialize(analysisPayload));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[InspectionWorker] Shadow comparison failed.");
        }
    }

    private static bool TryResolveShadowInputIdentity(
        IReadOnlyDictionary<string, object> inputs,
        out string inputIdentity,
        out long? sequence,
        out string? correlationId)
    {
        if (inputs.TryGetValue("ProvidedFrameEnvelope", out var envelopeValue) &&
            envelopeValue is ClearVision.Product.Core.Streaming.FrameEnvelope envelope)
        {
            inputIdentity = $"frame:{envelope.EffectiveCorrelationId}";
            sequence = envelope.Sequence;
            correlationId = envelope.EffectiveCorrelationId;
            return true;
        }

        if (inputs.TryGetValue("Image", out var imageValue) && imageValue is byte[] imageBytes && imageBytes.Length > 0)
        {
            inputIdentity = $"image:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(imageBytes))}";
            sequence = null;
            correlationId = null;
            return true;
        }

        inputIdentity = string.Empty;
        sequence = null;
        correlationId = null;
        return false;
    }

    private void TryAppendTraceabilityToAnalysisPayload(InspectionResult result)
    {
        try
        {
            var analysisPayload = AnalysisPayloadSerialization.DeserializeJsonDictionary(result.AnalysisDataJson);
            var enrichedPayload = EnsureTraceabilityPayload(analysisPayload, result);
            if (enrichedPayload == null)
            {
                return;
            }

            result.SetAnalysisDataJson(JsonSerializer.Serialize(enrichedPayload));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[InspectionWorker] Failed to append traceability to analysis payload.");
        }
    }

    private static Dictionary<string, object>? EnsureTraceabilityPayload(
        Dictionary<string, object>? payload,
        InspectionResult result)
    {
        var traceability = BuildTraceabilityPayload(result);
        if (traceability.Count == 0)
        {
            return payload;
        }

        var merged = payload != null
            ? new Dictionary<string, object>(payload, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        merged[TraceabilityFieldName] = traceability;
        return merged;
    }

    private static Dictionary<string, object> BuildTraceabilityPayload(InspectionResult result)
    {
        var payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(result.FlowVersionHash))
        {
            payload["FlowVersionHash"] = result.FlowVersionHash;
        }

        if (!string.IsNullOrWhiteSpace(result.CalibrationBundleId))
        {
            payload["CalibrationBundleId"] = result.CalibrationBundleId;
        }

        if (result.SessionId.HasValue)
        {
            payload["SessionId"] = result.SessionId.Value.ToString("D");
        }

        return payload;
    }

    private string? ComputeFlowVersionHash(OperatorFlow flow)
    {
        try
        {
            return ExecutionFlowIdentity.ComputeFlowHash(flow);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[InspectionWorker] Failed to compute flow version hash.");
            return null;
        }
    }

    private static string? TryResolveCalibrationBundleId(Dictionary<string, object>? outputData)
    {
        if (outputData == null)
        {
            return null;
        }

        if (TryResolveBundleIdFromDictionary(outputData, out var directId))
        {
            return directId;
        }

        foreach (var containerKey in new[] { TraceabilityFieldName, "Calibration", "CalibrationBundle", "CalibrationInfo" })
        {
            if (!outputData.TryGetValue(containerKey, out var nested) || nested == null)
            {
                continue;
            }

            if (TryResolveBundleIdFromObject(nested, out var nestedId))
            {
                return nestedId;
            }
        }

        return null;
    }

    private static bool TryResolveBundleIdFromDictionary(
        IReadOnlyDictionary<string, object> data,
        out string? bundleId)
    {
        bundleId = null;
        if (TryReadStringValue(data, "CalibrationBundleId", out var calibrationBundleId))
        {
            bundleId = calibrationBundleId;
            return true;
        }

        if (TryReadStringValue(data, "BundleId", out var legacyBundleId))
        {
            bundleId = legacyBundleId;
            return true;
        }

        return false;
    }

    private static bool TryReadStringValue(
        IReadOnlyDictionary<string, object> data,
        string key,
        out string? value)
    {
        value = null;
        if (!data.TryGetValue(key, out var raw))
        {
            return false;
        }

        return TryResolveBundleIdFromObject(raw, out value);
    }

    private static bool TryResolveBundleIdFromObject(object value, out string? bundleId)
    {
        bundleId = null;
        switch (value)
        {
            case string text when !string.IsNullOrWhiteSpace(text):
                bundleId = text.Trim();
                return true;
            case Guid guid when guid != Guid.Empty:
                bundleId = guid.ToString("D");
                return true;
            case Dictionary<string, object> dictionary:
                return TryResolveBundleIdFromDictionary(dictionary, out bundleId);
            case IReadOnlyDictionary<string, object> dictionary:
                return TryResolveBundleIdFromDictionary(dictionary, out bundleId);
            case JsonElement element:
                return TryResolveBundleIdFromJsonElement(element, out bundleId);
            default:
                return false;
        }
    }

    private static bool TryResolveBundleIdFromJsonElement(JsonElement element, out string? bundleId)
    {
        bundleId = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                var raw = element.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    bundleId = raw.Trim();
                    return true;
                }
            }

            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals("CalibrationBundleId", StringComparison.OrdinalIgnoreCase)
                && !property.Name.Equals("BundleId", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var raw = property.Value.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            bundleId = raw.Trim();
            return true;
        }

        return false;
    }

    private async Task CacheResultImageAsync(InspectionResult result)
    {
        if (result.OutputImage == null || result.OutputImage.Length == 0)
        {
            return;
        }

        try
        {
            var imageId = await _imageCacheRepository.AddResultAsync(
                result.OutputImage,
                InspectionImageFormatDetector.GuessFormat(result.OutputImage),
                new ResultImageCacheAuthority(result.ProjectId, result.Id));
            if (imageId != Guid.Empty)
            {
                result.SetImageId(imageId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[InspectionWorker] 结果图像缓存失败");
        }
    }

    private static byte[]? ResolveInspectionImage(FlowExecutionResult flowResult)
    {
        if (flowResult.OutputData?.TryGetValue("Image", out var outputImage) == true &&
            outputImage is byte[] imageBytes &&
            imageBytes.Length > 0)
        {
            return imageBytes;
        }

        return flowResult.InputImage is { Length: > 0 }
            ? flowResult.InputImage
            : null;
    }

    #endregion

    #region Graceful Shutdown

    private void OnApplicationStopping()
    {
        _logger.LogInformation("[InspectionWorker] 应用程序正在关闭...");
        _isShuttingDown = true;
    }

    private Task EnsureGracefulShutdownAsync(CancellationToken cancellationToken)
    {
        Task shutdownTask;

        lock (_shutdownTaskSync)
        {
            _gracefulShutdownTask ??= PerformGracefulShutdownCoreAsync();
            shutdownTask = _gracefulShutdownTask;
        }

        return cancellationToken.CanBeCanceled
            ? shutdownTask.WaitAsync(cancellationToken)
            : shutdownTask;
    }

    private async Task PerformGracefulShutdownCoreAsync()
    {
        _isShuttingDown = true;

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await _shutdownLock.WaitAsync(timeoutCts.Token);
        try
        {
            var activeTasks = _runningTasks.Values.ToList();
            _logger.LogInformation("[InspectionWorker] 开始优雅关机，等待 {Count} 个任务完成", activeTasks.Count);

            // 1. 取消所有运行中的任务
            foreach (var entry in activeTasks)
            {
                try
                {
                    await entry.Cts.CancelAsync();
                    _logger.LogDebug("[InspectionWorker] 已发送取消信号: {ProjectId}", entry.ProjectId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[InspectionWorker] 取消任务失败: {ProjectId}", entry.ProjectId);
                }
            }

            // 2. 等待所有任务完成
            if (activeTasks.Count > 0)
            {
                var tasks = activeTasks.Select(e => e.Task).ToArray();
                var tasksCompleted = false;
                try
                {
                    await Task.WhenAll(tasks).WaitAsync(timeoutCts.Token);
                    tasksCompleted = true;
                }
                catch (OperationCanceledException) when (tasks.All(task => task.IsCompleted) && !timeoutCts.IsCancellationRequested)
                {
                    tasksCompleted = true;
                }
                catch (Exception ex) when (tasks.All(task => task.IsCompleted) && !timeoutCts.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "[InspectionWorker] 任务完成时存在异常，继续执行停止态兜底清理");
                    tasksCompleted = true;
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[InspectionWorker] 等待任务完成时异常");
                }

                if (tasksCompleted)
                {
                    foreach (var entry in activeTasks)
                    {
                        await EnsureStoppedStateAsync(entry.ProjectId, entry.SessionId);
                    }

                    await Task.WhenAll(activeTasks.Select(e => e.ExitCompletion.Task)).WaitAsync(timeoutCts.Token);
                    _logger.LogInformation("[InspectionWorker] 所有任务已正常完成");
                }
                else
                {
                    _logger.LogWarning("[InspectionWorker] 优雅关机超时，强制退出");
                }
            }

            // 3. 报告未处理异常
            if (!_unhandledExceptions.IsEmpty)
            {
                _logger.LogError("[InspectionWorker] 关机时发现 {Count} 个未处理异常",
                    _unhandledExceptions.Count);
                foreach (var record in _unhandledExceptions.Values)
                {
                    _logger.LogError(record.Exception, "[InspectionWorker] 未处理异常: {Context}", record.Context);
                }
            }
        }
        finally
        {
            _shutdownLock.Release();
        }
    }

    private async Task CleanupTaskAsync(Guid projectId, RunningTaskEntry entry)
    {
        var removed = _runningTasks.TryRemove(projectId, out _);
        await EnsureStoppedStateAsync(projectId, entry.SessionId);

        try
        {
            await entry.Cts.CancelAsync();
            entry.Cts.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[InspectionWorker] 清理任务资源时异常: {ProjectId}", projectId);
        }

        if (removed)
        {
            _metrics.DecrementActiveWorkers();
            _metrics.UpdateActiveSessions(_runningTasks.Count);
        }

        entry.ExitCompletion.TrySetResult(true);
    }

    private async Task EnsureStoppedStateAsync(Guid projectId, Guid sessionId)
    {
        var state = _coordinator.GetState(projectId);
        if (state == null)
        {
            return;
        }

        if (state.SessionId != sessionId)
        {
            return;
        }

        if (state.Status is RuntimeStatus.Starting or RuntimeStatus.Running or RuntimeStatus.Stopping)
        {
            var stopReasonCode = state.StopReasonCode
                ?? (state.Status == RuntimeStatus.Stopping
                    ? RuntimeStopReasonCodes.UserRequested
                    : RuntimeStopReasonCodes.FlowCompleted);
            var stopReasonMessage = state.StopReasonMessage
                ?? (stopReasonCode == RuntimeStopReasonCodes.UserRequested
                    ? "操作员已停止实时检测。"
                    : "检测流程运行已结束。");
            try
            {
                await _eventBus.PublishAsync(new InspectionStateChangedEvent
                {
                    ProjectId = projectId,
                    SessionId = sessionId,
                    OldState = state.Status.ToString(),
                    NewState = RuntimeStatus.Stopped.ToString(),
                    StopReasonCode = stopReasonCode,
                    StopReasonMessage = stopReasonMessage,
                    RecoveryAction = state.RecoveryAction,
                    ConsecutiveNgCount = state.ConsecutiveNgCount,
                    MissingMaterialElapsedSeconds = state.MissingMaterialElapsedSeconds
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[InspectionWorker] 发布停止状态事件失败，继续释放运行态: {ProjectId}", projectId);
            }

            _coordinator.MarkAsStopped(
                projectId,
                sessionId,
                stopReasonCode,
                stopReasonMessage,
                state.RecoveryAction,
                state.ConsecutiveNgCount,
                state.MissingMaterialElapsedSeconds);
        }
    }

    #endregion

    #region IAsyncDisposable

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        try
        {
            await EnsureGracefulShutdownAsync(CancellationToken.None);
        }
        finally
        {
            _shutdownLock.Dispose();
        }
    }

    #endregion
}
