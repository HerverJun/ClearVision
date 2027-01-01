// IInspectionRuntimeCoordinator.cs
// 实时检测运行时协调器接口
// 职责：管理实时检测会话状态（进程级单例）
// 作者：架构修复方案 v2

namespace ClearVision.Product.Core.Services;

/// <summary>
/// 实时检测运行时协调器
/// 职责：管理实时检测会话状态，不执行具体业务逻辑
/// 生命周期：Singleton（进程级单例）
/// </summary>
public interface IInspectionRuntimeCoordinator
{
    /// <summary>
    /// 尝试启动实时检测会话
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <param name="sessionId">会话ID（由调用方生成）</param>
    /// <param name="ct">取消令牌（仅用于等待锁，不影响已启动的会话）</param>
    /// <returns>启动结果</returns>
    Task<StartResult> TryStartAsync(Guid projectId, Guid sessionId, CancellationToken ct);

    Task<StartResult> TryStartAsync(ExecutionSnapshot snapshot, Guid sessionId, CancellationToken ct) =>
        TryStartAsync(snapshot.ProjectId, sessionId, ct);

    /// <summary>
    /// 尝试获取项目级配置变更租约。成功后调用方必须释放租约。
    /// </summary>
    Task<ProjectMutationLease?> TryAcquireMutationLeaseAsync(Guid projectId, string reason, CancellationToken ct);

    /// <summary>
    /// 尝试停止实时检测会话
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>是否成功停止</returns>
    Task<bool> TryStopAsync(Guid projectId, CancellationToken ct);

    /// <summary>
    /// 获取会话状态
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <returns>会话状态，如果不存在返回 null</returns>
    RuntimeState? GetState(Guid projectId);

    /// <summary>
    /// 获取项目最近一次已结束会话的终态快照（在活跃会话清理后仍保留停机原因与保护停机输出反馈，直至新会话启动）。
    /// </summary>
    RuntimeState? GetLastTerminalState(Guid projectId) => null;

    /// <summary>
    /// 获取会话的取消令牌（用于 Worker 内部取消）
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <returns>取消令牌，如果不存在返回 CancellationToken.None</returns>
    CancellationToken GetCancellationToken(Guid projectId);

    /// <summary>
    /// 标记会话为故障状态
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <param name="sessionId">会话ID</param>
    /// <param name="errorMessage">错误信息</param>
    void MarkAsFaulted(Guid projectId, Guid sessionId, string errorMessage);

    void MarkAsFaulted(
        Guid projectId,
        Guid sessionId,
        string errorMessage,
        string? stopReasonCode,
        string? stopReasonMessage,
        string? recoveryAction,
        int consecutiveNgCount = 0,
        double? missingMaterialElapsedSeconds = null,
        string? protectionStopOutputStatus = null,
        string? protectionStopOutputMessage = null) =>
        MarkAsFaulted(projectId, sessionId, errorMessage);

    /// <summary>
    /// 标记会话为已停止
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <param name="sessionId">会话ID</param>
    void MarkAsStopped(Guid projectId, Guid sessionId);

    void MarkAsStopped(
        Guid projectId,
        Guid sessionId,
        string? stopReasonCode,
        string? stopReasonMessage = null,
        string? recoveryAction = null,
        int consecutiveNgCount = 0,
        double? missingMaterialElapsedSeconds = null,
        string? protectionStopOutputStatus = null,
        string? protectionStopOutputMessage = null) =>
        MarkAsStopped(projectId, sessionId);

    void RecordAutoRunStatus(
        Guid? projectId,
        string? stopReasonCode,
        string? message,
        string? recoveryAction = null)
    {
    }

    RuntimeState? GetAutoRunStatus() => null;

    /// <summary>
    /// 更新会话状态
    /// </summary>
    /// <param name="projectId">项目ID</param>
    /// <param name="sessionId">会话ID</param>
    /// <param name="status">新状态</param>
    void UpdateSessionStatus(Guid projectId, Guid sessionId, RuntimeStatus status);

    /// <summary>
    /// 状态变更事件
    /// </summary>
    event EventHandler<StateChangedEventArgs> StateChanged;

    /// <summary>
    /// 获取所有活跃会话
    /// </summary>
    IEnumerable<RuntimeState> GetActiveSessions();
}

/// <summary>
/// 启动结果
/// </summary>
public enum StartResult
{
    Success,
    AlreadyRunning,
    MutationInProgress,
    ShutdownInProgress
}

public sealed class ProjectMutationLease : IAsyncDisposable
{
    private readonly Func<ValueTask> _releaseAsync;
    private int _disposed;

    public ProjectMutationLease(Guid projectId, string reason, Func<ValueTask> releaseAsync)
    {
        ProjectId = projectId;
        Reason = reason;
        _releaseAsync = releaseAsync ?? throw new ArgumentNullException(nameof(releaseAsync));
    }

    public Guid ProjectId { get; }

    public string Reason { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await _releaseAsync();
        }
    }
}

/// <summary>
/// 运行时停机原因标准码
/// </summary>
public static class RuntimeStopReasonCodes
{
    public const string UserRequested = "UserRequested";
    public const string FlowCompleted = "FlowCompleted";
    public const string ProtectionConsecutiveNg = "ProtectionConsecutiveNg";
    public const string ProtectionMissingMaterial = "ProtectionMissingMaterial";
    public const string ProtectionConsecutiveFailure = "ProtectionConsecutiveFailure";
    public const string DeviceNotReady = "DeviceNotReady";
    public const string CameraStreamLost = "CameraStreamLost";
    public const string AutoRunBlocked = "AutoRunBlocked";
}

/// <summary>
/// 运行时状态
/// </summary>
public class RuntimeState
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
    public Guid? ExecutionSnapshotId { get; init; }
    public string? FlowHash { get; init; }
    public long? ProjectRevision { get; init; }
    public string? DecisionConfigurationHash { get; init; }
    public string? ExecutionSource { get; init; }
}

/// <summary>
/// 运行时状态枚举
/// </summary>
public enum RuntimeStatus
{
    Starting,
    Running,
    Stopping,
    Stopped,
    Faulted
}

/// <summary>
/// 状态变更事件参数
/// </summary>
public class StateChangedEventArgs : EventArgs
{
    public required Guid ProjectId { get; init; }
    public required Guid SessionId { get; init; }
    public required RuntimeStatus NewStatus { get; init; }
    public required RuntimeStatus OldStatus { get; init; }
    public string? ErrorMessage { get; init; }
    public string? StopReasonCode { get; init; }
    public string? StopReasonMessage { get; init; }
    public string? RecoveryAction { get; init; }
    public int ConsecutiveNgCount { get; init; }
    public double? MissingMaterialElapsedSeconds { get; init; }
    public string? ProtectionStopOutputStatus { get; init; }
    public string? ProtectionStopOutputMessage { get; init; }
    public DateTimeOffset Timestamp { get; } = DateTimeOffset.UtcNow;
}
