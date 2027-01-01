// InspectionRuntimeCoordinator.cs
// 实时检测运行时协调器实现
// 职责：线程安全的会话状态管理
// 作者：架构修复方案 v2

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// 实时检测运行时协调器实现
/// 线程安全：使用 ConcurrentDictionary + 单一状态锁串行化状态迁移和清理。
/// </summary>
public partial class InspectionRuntimeCoordinator : IInspectionRuntimeCoordinator, IDisposable
{
    private readonly ILogger<InspectionRuntimeCoordinator> _logger;

    // 会话状态存储
    private readonly ConcurrentDictionary<Guid, RuntimeSession> _sessions = new();

    // 已结束会话终态快照（在活跃会话清理后供 REST/SSE 查询展示停机原因与 PLC 输出状态，新会话启动时清除）
    private readonly ConcurrentDictionary<Guid, RuntimeState> _lastTerminalStates = new();

    // 取消令牌源存储（用于 Worker 取消）
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _ctsMap = new();

    // 单一状态锁，避免 project lock 字典长期累积并让生命周期边界更直观。
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private readonly ConcurrentDictionary<(Guid ProjectId, Guid SessionId), Task> _cleanupTasks = new();
    private readonly HashSet<Guid> _mutationLeases = [];

    private readonly object _autoRunLock = new();
    private RuntimeState? _autoRunStatus;

    // 关机标志
    private volatile bool _isShuttingDown = false;

    public InspectionRuntimeCoordinator(ILogger<InspectionRuntimeCoordinator> logger)
    {
        _logger = logger;
    }

    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public Task<StartResult> TryStartAsync(Guid projectId, Guid sessionId, CancellationToken ct)
    {
        if (_isShuttingDown)
        {
            _logger.LogWarning("[Coordinator] 拒绝启动请求，正在关机中: {ProjectId}", projectId);
            return Task.FromResult(StartResult.ShutdownInProgress);
        }

        return StartAsyncInternal(projectId, sessionId, null, ct);
    }

    public Task<StartResult> TryStartAsync(ExecutionSnapshot snapshot, Guid sessionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_isShuttingDown)
        {
            return Task.FromResult(StartResult.ShutdownInProgress);
        }

        return StartAsyncInternal(snapshot.ProjectId, sessionId, snapshot, ct);
    }

    private async Task<StartResult> StartAsyncInternal(
        Guid projectId,
        Guid sessionId,
        ExecutionSnapshot? snapshot,
        CancellationToken ct)
    {
        StateChangedEventArgs? stateChanged = null;
        StartResult result;
        await _stateLock.WaitAsync(ct);
        try
        {
            if (_isShuttingDown)
            {
                result = StartResult.ShutdownInProgress;
            }
            else
            {
                // 双重检查：避免锁等待期间状态变化
                if (_sessions.TryGetValue(projectId, out var existing))
                {
                    if (existing.Status is RuntimeStatus.Running or RuntimeStatus.Starting or RuntimeStatus.Stopping)
                    {
                        _logger.LogWarning("[Coordinator] 项目 {ProjectId} 已在运行中: {SessionId}",
                            projectId, existing.SessionId);
                        result = StartResult.AlreadyRunning;
                    }
                    else
                    {
                        // 清理旧会话状态
                        CleanupSessionCore(projectId, existing.SessionId);
                        result = TryCreateSessionLocked(projectId, sessionId, snapshot, out stateChanged);
                    }
                }
                else
                {
                    result = TryCreateSessionLocked(projectId, sessionId, snapshot, out stateChanged);
                }
            }
        }
        finally
        {
            _stateLock.Release();
        }

        RaiseStateChanged(stateChanged);
        return result;
    }

    public async Task<ProjectMutationLease?> TryAcquireMutationLeaseAsync(Guid projectId, string reason, CancellationToken ct)
    {
        if (_isShuttingDown)
        {
            return null;
        }

        await _stateLock.WaitAsync(ct);
        try
        {
            if (_isShuttingDown)
            {
                return null;
            }

            if (_mutationLeases.Contains(projectId))
            {
                return null;
            }

            if (_sessions.TryGetValue(projectId, out var existing) &&
                existing.Status is RuntimeStatus.Starting or RuntimeStatus.Running or RuntimeStatus.Stopping)
            {
                return null;
            }

            _mutationLeases.Add(projectId);
            return new ProjectMutationLease(projectId, reason, () => ReleaseMutationLeaseAsync(projectId));
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<bool> TryStopAsync(Guid projectId, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(projectId, out var session))
        {
            _logger.LogWarning("[Coordinator] 尝试停止不存在的会话: {ProjectId}", projectId);
            return false;
        }

        CancellationTokenSource? workerCts = null;
        StateChangedEventArgs? stateChanged = null;
        await _stateLock.WaitAsync(ct);
        try
        {
            // 再次检查状态
            if (!_sessions.TryGetValue(projectId, out session))
                return false;

            if (session.Status != RuntimeStatus.Running && session.Status != RuntimeStatus.Starting)
            {
                _logger.LogWarning("[Coordinator] 会话不在运行状态: {ProjectId}, Status: {Status}",
                    projectId, session.Status);
                return false;
            }

            // 更新状态
            var oldStatus = session.Status;
            session.Status = RuntimeStatus.Stopping;
            stateChanged = CreateStateChangedEventArgs(projectId, session.SessionId, RuntimeStatus.Stopping, oldStatus);
            workerCts = session.CancellationTokenSource;
        }
        finally
        {
            _stateLock.Release();
        }

        RaiseStateChanged(stateChanged);

        // 触发取消
        if (workerCts != null)
        {
            try
            {
                await workerCts.CancelAsync();
                _logger.LogInformation("[Coordinator] 已发送取消信号: {ProjectId}", projectId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[Coordinator] 取消令牌触发失败: {ProjectId}", projectId);
            }
        }

        return true;
    }

    public CancellationToken GetCancellationToken(Guid projectId)
    {
        return _ctsMap.TryGetValue(projectId, out var cts)
            ? cts.Token
            : CancellationToken.None;
    }

    public void MarkAsFaulted(Guid projectId, Guid sessionId, string errorMessage) =>
        MarkAsFaulted(
            projectId,
            sessionId,
            errorMessage,
            stopReasonCode: null,
            stopReasonMessage: errorMessage,
            recoveryAction: null);

    public void MarkAsFaulted(
        Guid projectId,
        Guid sessionId,
        string errorMessage,
        string? stopReasonCode,
        string? stopReasonMessage,
        string? recoveryAction,
        int consecutiveNgCount = 0,
        double? missingMaterialElapsedSeconds = null,
        string? protectionStopOutputStatus = null,
        string? protectionStopOutputMessage = null)
    {
        RuntimeSession? session;
        RuntimeStatus oldStatus;
        _stateLock.Wait();
        try
        {
            if (!TryGetMatchingSessionUnsafe(projectId, sessionId, out session))
            {
                return;
            }

            oldStatus = session.Status;
            if (oldStatus == RuntimeStatus.Faulted)
            {
                return;
            }

            session.Status = RuntimeStatus.Faulted;
            session.ErrorMessage = errorMessage;
            session.StopReasonCode = stopReasonCode ?? session.StopReasonCode;
            session.StopReasonMessage = stopReasonMessage ?? session.StopReasonMessage ?? errorMessage;
            session.RecoveryAction = recoveryAction ?? session.RecoveryAction;
            session.ConsecutiveNgCount = consecutiveNgCount;
            session.MissingMaterialElapsedSeconds = missingMaterialElapsedSeconds;
            session.ProtectionStopOutputStatus = protectionStopOutputStatus ?? session.ProtectionStopOutputStatus;
            session.ProtectionStopOutputMessage = protectionStopOutputMessage ?? session.ProtectionStopOutputMessage;
            session.StoppedAt = DateTime.UtcNow;
            _lastTerminalStates[projectId] = CreateRuntimeStateSnapshot(session);
        }
        finally
        {
            _stateLock.Release();
        }

        _logger.LogError("[Coordinator] 会话故障: {ProjectId}, Code: {Code}, Error: {Error}",
            projectId, session!.StopReasonCode, errorMessage);

        RaiseStateChanged(CreateStateChangedEventArgs(
            projectId,
            session.SessionId,
            RuntimeStatus.Faulted,
            oldStatus,
            errorMessage,
            session.StopReasonCode,
            session.StopReasonMessage,
            session.RecoveryAction,
            session.ConsecutiveNgCount,
            session.MissingMaterialElapsedSeconds,
            session.ProtectionStopOutputStatus,
            session.ProtectionStopOutputMessage));
        ScheduleCleanup(projectId, sessionId);
    }

    public void MarkAsStopped(Guid projectId, Guid sessionId) =>
        MarkAsStopped(projectId, sessionId, stopReasonCode: null);

    public void MarkAsStopped(
        Guid projectId,
        Guid sessionId,
        string? stopReasonCode,
        string? stopReasonMessage = null,
        string? recoveryAction = null,
        int consecutiveNgCount = 0,
        double? missingMaterialElapsedSeconds = null,
        string? protectionStopOutputStatus = null,
        string? protectionStopOutputMessage = null)
    {
        RuntimeSession? session;
        RuntimeStatus oldStatus;
        _stateLock.Wait();
        try
        {
            if (!TryGetMatchingSessionUnsafe(projectId, sessionId, out session))
            {
                return;
            }

            oldStatus = session.Status;
            if (oldStatus is RuntimeStatus.Stopped or RuntimeStatus.Faulted)
            {
                return;
            }

            session.Status = RuntimeStatus.Stopped;
            session.StopReasonCode = stopReasonCode
                ?? session.StopReasonCode
                ?? (oldStatus == RuntimeStatus.Stopping
                    ? RuntimeStopReasonCodes.UserRequested
                    : RuntimeStopReasonCodes.FlowCompleted);
            session.StopReasonMessage = stopReasonMessage ?? session.StopReasonMessage;
            session.RecoveryAction = recoveryAction ?? session.RecoveryAction;
            session.ConsecutiveNgCount = consecutiveNgCount;
            session.MissingMaterialElapsedSeconds = missingMaterialElapsedSeconds;
            session.ProtectionStopOutputStatus = protectionStopOutputStatus ?? session.ProtectionStopOutputStatus;
            session.ProtectionStopOutputMessage = protectionStopOutputMessage ?? session.ProtectionStopOutputMessage;
            session.StoppedAt = DateTime.UtcNow;
            _lastTerminalStates[projectId] = CreateRuntimeStateSnapshot(session);
        }
        finally
        {
            _stateLock.Release();
        }

        _logger.LogInformation("[Coordinator] 会话已停止: {ProjectId}, Code: {Code}",
            projectId, session!.StopReasonCode);

        RaiseStateChanged(CreateStateChangedEventArgs(
            projectId,
            session.SessionId,
            RuntimeStatus.Stopped,
            oldStatus,
            errorMessage: null,
            session.StopReasonCode,
            session.StopReasonMessage,
            session.RecoveryAction,
            session.ConsecutiveNgCount,
            session.MissingMaterialElapsedSeconds,
            session.ProtectionStopOutputStatus,
            session.ProtectionStopOutputMessage));
        ScheduleCleanup(projectId, sessionId);
    }

    public void UpdateSessionStatus(Guid projectId, Guid sessionId, RuntimeStatus status)
    {
        RuntimeSession? session;
        RuntimeStatus oldStatus;
        _stateLock.Wait();
        try
        {
            if (!TryGetMatchingSessionUnsafe(projectId, sessionId, out session))
            {
                return;
            }

            oldStatus = session.Status;
            if (oldStatus == status)
            {
                return;
            }

            session.Status = status;
        }
        finally
        {
            _stateLock.Release();
        }
        _logger.LogInformation("[Coordinator] 会话状态更新: {ProjectId}, {OldStatus} -> {NewStatus}",
            projectId, oldStatus, status);

        RaiseStateChanged(CreateStateChangedEventArgs(projectId, session!.SessionId, status, oldStatus));
    }

    public IEnumerable<RuntimeState> GetActiveSessions()
    {
        return _sessions
            .Where(kvp => kvp.Value.Status == RuntimeStatus.Running || kvp.Value.Status == RuntimeStatus.Starting)
            .Select(kvp => new RuntimeState
            {
                ProjectId = kvp.Value.ProjectId,
                SessionId = kvp.Value.SessionId,
                Status = kvp.Value.Status,
                StartedAt = kvp.Value.StartedAt
            })
            .ToList();
    }

    /// <summary>
    /// 准备关机：阻止新任务，返回活跃会话列表
    /// </summary>
    public IEnumerable<RuntimeSession> PrepareShutdown()
    {
        _isShuttingDown = true;
        return _sessions.Values.Where(s => s.Status == RuntimeStatus.Running || s.Status == RuntimeStatus.Starting);
    }

    public void Dispose()
    {
        _isShuttingDown = true;

        var pendingCleanupTasks = _cleanupTasks.Values.ToArray();

        _stateLock.Wait();
        try
        {
            foreach (var cts in _ctsMap.Values)
            {
                try
                {
                    cts.Cancel();
                    cts.Dispose();
                }
                catch
                {
                }
            }

            _ctsMap.Clear();
            _sessions.Clear();
            _lastTerminalStates.Clear();
            _mutationLeases.Clear();
        }
        finally
        {
            _stateLock.Release();
        }

        try
        {
            Task.WhenAll(pendingCleanupTasks).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Coordinator] 等待清理任务结束时异常");
        }
    }
}
