using System.Diagnostics.CodeAnalysis;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Services;

public partial class InspectionRuntimeCoordinator
{
    public RuntimeState? GetState(Guid projectId)
    {
        if (!_sessions.TryGetValue(projectId, out var session))
            return null;

        return CreateRuntimeStateSnapshot(session);
    }

    public RuntimeState? GetLastTerminalState(Guid projectId)
    {
        return _lastTerminalStates.TryGetValue(projectId, out var state)
            ? CloneRuntimeState(state)
            : null;
    }

    private static RuntimeState CreateRuntimeStateSnapshot(RuntimeSession session)
    {
        return new RuntimeState
        {
            ProjectId = session.ProjectId,
            SessionId = session.SessionId,
            Status = session.Status,
            StartedAt = session.StartedAt,
            StoppedAt = session.StoppedAt,
            ErrorMessage = session.ErrorMessage,
            StopReasonCode = session.StopReasonCode,
            StopReasonMessage = session.StopReasonMessage,
            RecoveryAction = session.RecoveryAction,
            ConsecutiveNgCount = session.ConsecutiveNgCount,
            MissingMaterialElapsedSeconds = session.MissingMaterialElapsedSeconds,
            ProtectionStopOutputStatus = session.ProtectionStopOutputStatus,
            ProtectionStopOutputMessage = session.ProtectionStopOutputMessage,
            AutoRunLastMessage = session.AutoRunLastMessage,
            ExecutionSnapshotId = session.ExecutionSnapshot?.SnapshotId,
            FlowHash = session.ExecutionSnapshot?.FlowHash,
            ProjectRevision = session.ExecutionSnapshot?.PersistenceRevision,
            DecisionConfigurationHash = session.ExecutionSnapshot?.DecisionConfigurationHash,
            ExecutionSource = session.ExecutionSnapshot?.Source.ToString()
        };
    }

    private static RuntimeState CloneRuntimeState(RuntimeState state)
    {
        return new RuntimeState
        {
            ProjectId = state.ProjectId,
            SessionId = state.SessionId,
            Status = state.Status,
            StartedAt = state.StartedAt,
            StoppedAt = state.StoppedAt,
            ErrorMessage = state.ErrorMessage,
            StopReasonCode = state.StopReasonCode,
            StopReasonMessage = state.StopReasonMessage,
            RecoveryAction = state.RecoveryAction,
            ConsecutiveNgCount = state.ConsecutiveNgCount,
            MissingMaterialElapsedSeconds = state.MissingMaterialElapsedSeconds,
            ProtectionStopOutputStatus = state.ProtectionStopOutputStatus,
            ProtectionStopOutputMessage = state.ProtectionStopOutputMessage,
            AutoRunLastMessage = state.AutoRunLastMessage,
            ExecutionSnapshotId = state.ExecutionSnapshotId,
            FlowHash = state.FlowHash,
            ProjectRevision = state.ProjectRevision,
            DecisionConfigurationHash = state.DecisionConfigurationHash,
            ExecutionSource = state.ExecutionSource
        };
    }

    public void RecordAutoRunStatus(
        Guid? projectId,
        string? stopReasonCode,
        string? message,
        string? recoveryAction = null)
    {
        var now = DateTime.UtcNow;
        var resolvedProjectId = projectId ?? Guid.Empty;
        var isBlocked = !string.IsNullOrWhiteSpace(stopReasonCode);
        lock (_autoRunLock)
        {
            _autoRunStatus = new RuntimeState
            {
                ProjectId = resolvedProjectId,
                SessionId = Guid.Empty,
                Status = isBlocked ? RuntimeStatus.Stopped : RuntimeStatus.Running,
                StartedAt = now,
                StoppedAt = isBlocked ? now : null,
                ErrorMessage = isBlocked ? message : null,
                StopReasonCode = stopReasonCode,
                StopReasonMessage = isBlocked ? message : null,
                RecoveryAction = recoveryAction,
                AutoRunLastMessage = message
            };
        }

        if (resolvedProjectId != Guid.Empty &&
            _sessions.TryGetValue(resolvedProjectId, out var session))
        {
            session.AutoRunLastMessage = message;
        }
    }

    public RuntimeState? GetAutoRunStatus()
    {
        lock (_autoRunLock)
        {
            return _autoRunStatus;
        }
    }

    private StartResult TryCreateSessionLocked(
        Guid projectId,
        Guid sessionId,
        ExecutionSnapshot? snapshot,
        out StateChangedEventArgs? stateChanged)
    {
        stateChanged = null;
        if (_mutationLeases.Contains(projectId))
        {
            _logger.LogWarning("[Coordinator] 项目 {ProjectId} 正在配置变更中，拒绝启动运行。", projectId);
            return StartResult.MutationInProgress;
        }

        // 创建新的取消令牌源（与 HTTP 请求 token 无关）
        var cts = new CancellationTokenSource();
        _ctsMap[projectId] = cts;

        // 创建新会话
        var session = new RuntimeSession
        {
            ProjectId = projectId,
            SessionId = sessionId,
            Status = RuntimeStatus.Starting,
            StartedAt = DateTime.UtcNow,
            CancellationTokenSource = cts,
            ExecutionSnapshot = snapshot
        };

        _sessions[projectId] = session;
        _lastTerminalStates.TryRemove(projectId, out _);

        _logger.LogInformation("[Coordinator] 会话已启动: {ProjectId}, Session: {SessionId}",
            projectId, sessionId);

        stateChanged = CreateStateChangedEventArgs(projectId, sessionId, RuntimeStatus.Starting, RuntimeStatus.Stopped);
        return StartResult.Success;
    }

    private static StateChangedEventArgs CreateStateChangedEventArgs(
        Guid projectId,
        Guid sessionId,
        RuntimeStatus newStatus,
        RuntimeStatus oldStatus,
        string? errorMessage = null,
        string? stopReasonCode = null,
        string? stopReasonMessage = null,
        string? recoveryAction = null,
        int consecutiveNgCount = 0,
        double? missingMaterialElapsedSeconds = null,
        string? protectionStopOutputStatus = null,
        string? protectionStopOutputMessage = null)
    {
        return new StateChangedEventArgs
        {
            ProjectId = projectId,
            SessionId = sessionId,
            NewStatus = newStatus,
            OldStatus = oldStatus,
            ErrorMessage = errorMessage,
            StopReasonCode = stopReasonCode,
            StopReasonMessage = stopReasonMessage,
            RecoveryAction = recoveryAction,
            ConsecutiveNgCount = consecutiveNgCount,
            MissingMaterialElapsedSeconds = missingMaterialElapsedSeconds,
            ProtectionStopOutputStatus = protectionStopOutputStatus,
            ProtectionStopOutputMessage = protectionStopOutputMessage
        };
    }

    private void RaiseStateChanged(StateChangedEventArgs? args)
    {
        if (args == null)
        {
            return;
        }

        var handlers = StateChanged;
        if (handlers == null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<StateChangedEventArgs>)handler).Invoke(this, args);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "[Coordinator] StateChanged 订阅者异常，已继续通知其它订阅者: {ProjectId}, {OldStatus} -> {NewStatus}",
                    args.ProjectId,
                    args.OldStatus,
                    args.NewStatus);
            }
        }
    }

    private void ScheduleCleanup(Guid projectId, Guid sessionId)
    {
        var cleanupKey = (projectId, sessionId);
        if (!_cleanupTasks.TryAdd(cleanupKey, Task.CompletedTask))
        {
            return;
        }

        var cleanupTask = CleanupSessionAsync(projectId, sessionId);
        _cleanupTasks.TryUpdate(cleanupKey, cleanupTask, Task.CompletedTask);
    }

    private async Task CleanupSessionAsync(Guid projectId, Guid sessionId)
    {
        try
        {
            // 延迟清理，确保 Worker 有机会处理取消
            await Task.Delay(100);
            await _stateLock.WaitAsync();
            try
            {
                CleanupSessionCore(projectId, sessionId);
            }
            finally
            {
                _stateLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Coordinator] CleanupSessionAsync 失败: {ProjectId}", projectId);
        }
        finally
        {
            _cleanupTasks.TryRemove((projectId, sessionId), out _);
        }
    }

    private bool TryGetMatchingSessionUnsafe(
        Guid projectId,
        Guid expectedSessionId,
        [NotNullWhen(true)] out RuntimeSession? session)
    {
        if (!_sessions.TryGetValue(projectId, out session))
        {
            _logger.LogWarning("[Coordinator] 尝试操作不存在的会话: {ProjectId}, Session: {SessionId}",
                projectId, expectedSessionId);
            return false;
        }

        if (session.SessionId != expectedSessionId)
        {
            _logger.LogDebug("[Coordinator] 忽略过期会话操作: {ProjectId}, ExpectedSession: {ExpectedSessionId}, CurrentSession: {CurrentSessionId}",
                projectId, expectedSessionId, session.SessionId);
            session = null;
            return false;
        }

        return true;
    }

    private void CleanupSessionCore(Guid projectId, Guid expectedSessionId)
    {
        if (!TryGetMatchingSessionUnsafe(projectId, expectedSessionId, out var session))
        {
            return;
        }

        if (_ctsMap.TryGetValue(projectId, out var currentCts) &&
            ReferenceEquals(currentCts, session!.CancellationTokenSource) &&
            _ctsMap.TryRemove(projectId, out var removedCts))
        {
            try
            {
                removedCts.Cancel();
                removedCts.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[Coordinator] 清理 CTS 时异常: {ProjectId}, Session: {SessionId}",
                    projectId, expectedSessionId);
            }
        }

        if (session.Status is RuntimeStatus.Stopped or RuntimeStatus.Faulted)
        {
            _lastTerminalStates[projectId] = CreateRuntimeStateSnapshot(session);
        }

        _sessions.TryRemove(projectId, out _);
    }

    private async ValueTask ReleaseMutationLeaseAsync(Guid projectId)
    {
        await _stateLock.WaitAsync();
        try
        {
            _mutationLeases.Remove(projectId);
        }
        finally
        {
            _stateLock.Release();
        }
    }
}

/// <summary>
/// 内部会话状态（包含 CTS 引用）
/// </summary>
public class RuntimeSession
{
    public required Guid ProjectId { get; init; }
    public required Guid SessionId { get; init; }
    public required RuntimeStatus Status { get; set; }
    public required DateTime StartedAt { get; init; }
    public DateTime? StoppedAt { get; set; }
    public string? ErrorMessage { get; set; }
    public string? StopReasonCode { get; set; }
    public string? StopReasonMessage { get; set; }
    public string? RecoveryAction { get; set; }
    public int ConsecutiveNgCount { get; set; }
    public double? MissingMaterialElapsedSeconds { get; set; }
    public string? ProtectionStopOutputStatus { get; set; }
    public string? ProtectionStopOutputMessage { get; set; }
    public string? AutoRunLastMessage { get; set; }
    public CancellationTokenSource? CancellationTokenSource { get; set; }
    public ExecutionSnapshot? ExecutionSnapshot { get; init; }
}
