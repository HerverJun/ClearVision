using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 沙盒产出的图像语义角色，显式区分输入图、纯输出图与可视化叠加图。
/// </summary>
public enum AgentV2ImageRole
{
    Input,
    ActualOutput,
    RenderedOverlay
}

/// <summary>
/// 单轮 Agent 执行结束时的诚实状态标识。
/// </summary>
public static class AgentV2CompletionStatus
{
    public const string Completed = "completed";
    public const string MaxIterationsReached = "max_iterations_reached";
    public const string IncompleteUnverified = "incomplete_unverified";
}

/// <summary>
/// 沙盒执行产生的一张可持久化与可回传视觉模型的图像制品。
/// </summary>
public sealed record AgentV2ImageArtifact(
    string ImageId,
    int RunIndex,
    string NodeAlias,
    Guid NodeId,
    string NodeName,
    OperatorType OperatorType,
    AgentV2ImageRole Role,
    string SourceKey,
    string FilePath,
    int Width,
    int Height,
    string Note,
    string? OriginalSourcePath = null);

/// <summary>
/// 记录一次参数修改前后的精确变化，便于追踪与验收展示。
/// </summary>
public sealed record AgentV2ParameterChange(
    int StepIndex,
    string NodeAlias,
    Guid NodeId,
    string NodeName,
    string ParameterName,
    string? OldValue,
    string? NewValue,
    DateTimeOffset TimestampUtc,
    int DraftRevision = 0);

/// <summary>
/// 记录一次沙盒试跑的关键结果摘要。
/// </summary>
public sealed record AgentV2SandboxRunRecord(
    int RunIndex,
    string SampleImagePath,
    bool IsSuccess,
    long ExecutionTimeMs,
    string? ErrorMessage,
    IReadOnlyList<string> SkippedSideEffectNodes,
    IReadOnlyList<AgentV2NodeRunSummary> Nodes,
    IReadOnlyList<AgentV2ImageArtifact> Images,
    IReadOnlyDictionary<Guid, string>? NodeSampleImageIds = null,
    IReadOnlyList<AgentV2CommunicationSimulationRecord>? CommunicationSimulations = null);

/// <summary>
/// 单个节点的精简运行摘要。
/// </summary>
public sealed record AgentV2NodeRunSummary(
    string NodeAlias,
    Guid NodeId,
    string NodeName,
    OperatorType OperatorType,
    bool IsSuccess,
    long ExecutionTimeMs,
    string? ErrorMessage,
    Dictionary<string, object?> Outputs,
    [property: JsonIgnore] IReadOnlyDictionary<string, string>? FullTextDigests = null);

/// <summary>
/// 供前端或演示程序实时订阅的轻量进度事件。
/// </summary>
public sealed record AgentV2ProgressEvent(
    string Kind,
    string Message,
    object? Data = null);

/// <summary>
/// 单次视觉 Agent 会话的内存工作区状态（旁路隔离，不污染数据库与旧栈）。
/// </summary>
public sealed class AgentV2SessionState
{
    private readonly object _sync = new();
    private readonly List<string> _sampleImageOrder = new();
    private readonly Dictionary<string, (bool HasExplicitProject, string? ProjectId)> _sampleImageScopes = new(StringComparer.OrdinalIgnoreCase);
    private int _runCounter;
    private int _paramStepCounter;
    private int _draftBuildRevision;
    private int _flowMutationRevision;
    private int _lastSandboxRunMutationRevision;
    private int _turnSequence;
    private bool _hasUnappliedDraft;
    private readonly List<AgentV2RetainedVisualObservation> _retainedTurnObservations = new();

    public string SessionId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// 沙盒结果图落盘目录（用于展示、复查与前端预览）。
    /// </summary>
    public string ArtifactDirectory { get; }

    /// <summary>
    /// 当前会话绑定的工程 ID（可空，切工程时用于严格隔离上下文）。
    /// </summary>
    public string? BoundProjectId { get; set; }

    /// <summary>
    /// 上次从前端画布同步进会话的规范流程哈希，用于判断用户是否回画布手动编辑或切换了流程。
    /// </summary>
    public string? LastSyncedCanvasFlowHash { get; set; }

    /// <summary>
    /// 载入已有画布流程时保存的原始 JSON 快照；若仅做局部参数微调（未整图重建），导出时原地 Patch 以 100% 保留判定配置、节点元数据与所有原始 ID。
    /// </summary>
    public JsonElement? OriginalCanvasFlowJson { get; set; }

    /// <summary>
    /// 载入已有画布流程时的原始流程 ID。
    /// </summary>
    public Guid? OriginalFlowId { get; set; }

    /// <summary>
    /// 载入已有画布流程时的原始连线 ID 映射（key: srcOp|srcPort|tgtOp|tgtPort）。
    /// </summary>
    public Dictionary<string, Guid> OriginalConnectionIds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 标记当前会话草稿是否通过 set_flow_draft 进行了结构重建（false 表示沿用原画布结构仅做改参）。
    /// </summary>
    public bool HasStructuralDraftRebuild { get; set; }

    /// <summary>
    /// 当前会话已通过 set_flow_draft 构建草稿的版本号。
    /// </summary>
    public int DraftBuildRevision => Volatile.Read(ref _draftBuildRevision);

    /// <summary>
    /// 流程草稿发生任何变更（新建、重建、改参）时的单调递增版本号。
    /// </summary>
    public int FlowMutationRevision => Volatile.Read(ref _flowMutationRevision);

    /// <summary>
    /// 最近一次沙盒试跑时对应的流程变更版本号。
    /// </summary>
    public int LastSandboxRunMutationRevision => Volatile.Read(ref _lastSandboxRunMutationRevision);

    /// <summary>
    /// 当前草稿自上次试跑后是否存在尚未试跑验证的改动。
    /// </summary>
    public bool HasUnverifiedDraftChanges =>
        CurrentFlow != null &&
        FlowMutationRevision > 0 &&
        FlowMutationRevision > LastSandboxRunMutationRevision;

    /// <summary>
    /// 会话已启动的对话轮次单调序号，用于拒绝飞行延迟的过时 /applied 同步通知。
    /// </summary>
    public int TurnSequence => Volatile.Read(ref _turnSequence);

    public int NextTurnSequence() => Interlocked.Increment(ref _turnSequence);

    public void AddRetainedTurnObservation(AgentV2RetainedVisualObservation observation)
    {
        lock (_sync)
        {
            _retainedTurnObservations.Add(observation);
        }
    }

    public IReadOnlyList<AgentV2RetainedVisualObservation> GetRetainedTurnObservationsSnapshot()
    {
        lock (_sync)
        {
            return _retainedTurnObservations.ToList();
        }
    }

    public void ClearRetainedTurnObservations()
    {
        lock (_sync)
        {
            _retainedTurnObservations.Clear();
        }
    }

    public void ClearPendingVisualObservations()
    {
        while (PendingVisualObservations.TryDequeue(out _))
        {
        }
    }

    /// <summary>
    /// 是否存在尚未应用到工程的有效草稿。
    /// </summary>
    public bool HasUnappliedDraft
    {
        get { lock (_sync) return _hasUnappliedDraft; }
        set { lock (_sync) _hasUnappliedDraft = value; }
    }

    /// <summary>
    /// 记录自上次载入画布以来被 patch_node_parameters 修改过的节点参数键（nodeId:paramName）。
    /// </summary>
    public HashSet<string> PatchedNodeParameters { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 当前会话最新选中的默认样本图 ID（run_flow_on_image 仅接受本会话注册的图片 ID）。
    /// </summary>
    public string? DefaultSampleImageId { get; set; }

    /// <summary>
    /// 当前会话绑定的默认样本图路径（仅由本会话已注册样本图推导，不接受工具外部任意路径）。
    /// </summary>
    public string? DefaultSampleImagePath { get; set; }

    /// <summary>
    /// 本会话已显式选择/上传的样本图集合（SampleImageId -> Artifact）。
    /// </summary>
    public ConcurrentDictionary<string, AgentV2ImageArtifact> SessionSampleImages { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 当前正在沙盒中构建与迭代的流程草稿。
    /// </summary>
    public OperatorFlow? CurrentFlow { get; set; }

    /// <summary>
    /// 模型可读短别名（如 "n1"/"blob"）到真实算子 GUID 的映射。
    /// </summary>
    public Dictionary<string, Guid> AliasToNodeId { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 真实算子 GUID 到模型可读短别名的反向映射。
    /// </summary>
    public Dictionary<Guid, string> NodeIdToAlias { get; } = new();

    /// <summary>
    /// 待在下一次模型请求中自动以多模态观察消息回传给 VLM 的图像队列。
    /// </summary>
    public ConcurrentQueue<AgentV2ImageArtifact> PendingVisualObservations { get; } = new();

    /// <summary>
    /// 实际已经通过 DelegatingChatClient 注入并发送给视觉模型的图像记录。
    /// </summary>
    public List<AgentV2ImageArtifact> DeliveredVisualObservations { get; } = new();

    /// <summary>
    /// 本会话的全部参数调整轨迹。
    /// </summary>
    public List<AgentV2ParameterChange> ParameterChanges { get; } = new();

    /// <summary>
    /// 本会话的全部沙盒执行历史。
    /// </summary>
    public List<AgentV2SandboxRunRecord> RunHistory { get; } = new();

    /// <summary>
    /// 本会话已产出的所有图像索引（ImageId -> Artifact，含上传样本图与沙盒结果图）。
    /// </summary>
    public ConcurrentDictionary<string, AgentV2ImageArtifact> ImageIndex { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 当前轮次的动态进度事件接收器（支持多轮会话复用同一 ChatClientAgent 时切换 SSE 推流通道）。
    /// </summary>
    public Action<AgentV2ProgressEvent>? ActiveProgressSink { get; set; }

    public void EmitProgress(AgentV2ProgressEvent ev)
    {
        ActiveProgressSink?.Invoke(ev);
    }

    public AgentV2SessionState(string artifactDirectory, string? defaultSampleImagePath = null)
    {
        ArtifactDirectory = Path.GetFullPath(artifactDirectory);
        Directory.CreateDirectory(ArtifactDirectory);

        if (!string.IsNullOrWhiteSpace(defaultSampleImagePath) && File.Exists(defaultSampleImagePath))
        {
            RegisterSampleImageFromFile(defaultSampleImagePath);
        }
    }

    public int NextRunIndex() => Interlocked.Increment(ref _runCounter);

    public int NextParamStepIndex() => Interlocked.Increment(ref _paramStepCounter);

    public int IncrementDraftBuildRevision() => Interlocked.Increment(ref _draftBuildRevision);

    public int IncrementFlowMutationRevision()
    {
        lock (_sync)
        {
            _hasUnappliedDraft = true;
            return Interlocked.Increment(ref _flowMutationRevision);
        }
    }

    public void MarkSandboxRunVerified()
    {
        Interlocked.Exchange(ref _lastSandboxRunMutationRevision, FlowMutationRevision);
    }

    public void MarkFlowApplied(string? projectId, string? canvasFlowHash, bool flowSynchronized = false)
    {
        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(projectId))
            {
                BoundProjectId = projectId.Trim();
            }

            if (flowSynchronized && !string.IsNullOrWhiteSpace(canvasFlowHash))
            {
                LastSyncedCanvasFlowHash = canvasFlowHash.Trim();
            }
            else if (!flowSynchronized)
            {
                // 未同步应用后的实际画布快照时，主动失效同步哈希，确保下一轮请求从权威画布重新载入
                LastSyncedCanvasFlowHash = null;
            }

            _hasUnappliedDraft = false;
        }
    }

    public AgentV2FlowRollbackSnapshot CaptureFlowRollbackSnapshot()
    {
        lock (_sync)
        {
            return new AgentV2FlowRollbackSnapshot(
                CurrentFlow != null ? ClearVision.Product.Core.Services.ExecutionFlowIdentity.CloneFlow(CurrentFlow) : null,
                new Dictionary<string, Guid>(AliasToNodeId, StringComparer.OrdinalIgnoreCase),
                new Dictionary<Guid, string>(NodeIdToAlias),
                OriginalCanvasFlowJson?.Clone(),
                OriginalFlowId,
                new Dictionary<string, Guid>(OriginalConnectionIds, StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(PatchedNodeParameters, StringComparer.OrdinalIgnoreCase),
                HasStructuralDraftRebuild,
                DraftBuildRevision,
                FlowMutationRevision,
                LastSandboxRunMutationRevision,
                _hasUnappliedDraft,
                ParameterChanges.Count,
                RunHistory.Count);
        }
    }

    public void RestoreFlowRollbackSnapshot(AgentV2FlowRollbackSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_sync)
        {
            CurrentFlow = snapshot.Flow != null
                ? ClearVision.Product.Core.Services.ExecutionFlowIdentity.CloneFlow(snapshot.Flow)
                : null;
            AliasToNodeId.Clear();
            foreach (var kv in snapshot.AliasToNodeId) AliasToNodeId[kv.Key] = kv.Value;
            NodeIdToAlias.Clear();
            foreach (var kv in snapshot.NodeIdToAlias) NodeIdToAlias[kv.Key] = kv.Value;
            OriginalCanvasFlowJson = snapshot.OriginalCanvasFlowJson?.Clone();
            OriginalFlowId = snapshot.OriginalFlowId;
            OriginalConnectionIds.Clear();
            foreach (var kv in snapshot.OriginalConnectionIds) OriginalConnectionIds[kv.Key] = kv.Value;
            PatchedNodeParameters.Clear();
            foreach (var key in snapshot.PatchedNodeParameters) PatchedNodeParameters.Add(key);
            HasStructuralDraftRebuild = snapshot.HasStructuralDraftRebuild;
            Interlocked.Exchange(ref _draftBuildRevision, snapshot.DraftBuildRevision);
            Interlocked.Exchange(ref _flowMutationRevision, snapshot.FlowMutationRevision);
            Interlocked.Exchange(ref _lastSandboxRunMutationRevision, snapshot.LastSandboxRunMutationRevision);
            _hasUnappliedDraft = snapshot.HasUnappliedDraft;
            if (ParameterChanges.Count > snapshot.ParameterChangesCount)
            {
                ParameterChanges.RemoveRange(snapshot.ParameterChangesCount, ParameterChanges.Count - snapshot.ParameterChangesCount);
            }
            if (RunHistory.Count > snapshot.RunHistoryCount)
            {
                RunHistory.RemoveRange(snapshot.RunHistoryCount, RunHistory.Count - snapshot.RunHistoryCount);
            }
            while (PendingVisualObservations.TryDequeue(out _))
            {
            }
            _retainedTurnObservations.Clear();
        }
    }

    public static string BuildConnectionLookupKey(Guid srcOp, Guid srcPort, Guid tgtOp, Guid tgtPort)
        => $"{srcOp:N}|{srcPort:N}|{tgtOp:N}|{tgtPort:N}";

    public static string BuildPatchedParameterKey(Guid nodeId, string parameterName)
        => $"{nodeId:N}:{parameterName.Trim().ToLowerInvariant()}";

    public void MarkParameterPatched(Guid nodeId, string parameterName)
    {
        lock (_sync)
        {
            PatchedNodeParameters.Add(BuildPatchedParameterKey(nodeId, parameterName));
        }
    }

    public bool IsParameterPatched(Guid nodeId, string parameterName)
    {
        lock (_sync)
        {
            return PatchedNodeParameters.Contains(BuildPatchedParameterKey(nodeId, parameterName));
        }
    }

    public void ClearCurrentFlowState()
    {
        lock (_sync)
        {
            CurrentFlow = null;
            AliasToNodeId.Clear();
            NodeIdToAlias.Clear();
            OriginalCanvasFlowJson = null;
            OriginalFlowId = null;
            OriginalConnectionIds.Clear();
            PatchedNodeParameters.Clear();
            HasStructuralDraftRebuild = false;
            _hasUnappliedDraft = false;
            Interlocked.Exchange(ref _flowMutationRevision, 0);
            Interlocked.Exchange(ref _lastSandboxRunMutationRevision, 0);
        }
    }

    public void ClearRunHistoryForCanvasSync()
    {
        lock (_sync)
        {
            RunHistory.Clear();
            Interlocked.Exchange(ref _lastSandboxRunMutationRevision, FlowMutationRevision);
        }
    }

    public void ResetProjectScopedArtifacts(
        bool clearSamples,
        string? preserveProjectId = null,
        bool preserveIncomingProjectSamples = false)
    {
        lock (_sync)
        {
            RunHistory.Clear();
            ParameterChanges.Clear();
            Interlocked.Exchange(ref _draftBuildRevision, 0);
            Interlocked.Exchange(ref _flowMutationRevision, 0);
            Interlocked.Exchange(ref _lastSandboxRunMutationRevision, 0);
            _retainedTurnObservations.Clear();
            while (PendingVisualObservations.TryDequeue(out _))
            {
            }

            if (clearSamples)
            {
                if (preserveIncomingProjectSamples)
                {
                    var normalizedTarget = NormalizeScopeProjectId(preserveProjectId);
                    var idsToRemove = new List<string>();
                    foreach (var imageId in SessionSampleImages.Keys)
                    {
                        var keep = _sampleImageScopes.TryGetValue(imageId, out var scope) && (
                            normalizedTarget != null
                                ? scope.ProjectId != null && string.Equals(scope.ProjectId, normalizedTarget, StringComparison.OrdinalIgnoreCase)
                                : scope.HasExplicitProject && scope.ProjectId == null);
                        if (!keep)
                        {
                            idsToRemove.Add(imageId);
                        }
                    }

                    foreach (var imageId in idsToRemove)
                    {
                        SessionSampleImages.TryRemove(imageId, out _);
                        _sampleImageOrder.RemoveAll(id => string.Equals(id, imageId, StringComparison.OrdinalIgnoreCase));
                        _sampleImageScopes.Remove(imageId);
                    }

                    RefreshDefaultSampleImageLocked();
                }
                else
                {
                    SessionSampleImages.Clear();
                    _sampleImageOrder.Clear();
                    _sampleImageScopes.Clear();
                    DefaultSampleImageId = null;
                    DefaultSampleImagePath = null;
                }
            }
        }
    }

    public void RegisterSampleImage(
        AgentV2ImageArtifact artifact,
        string? projectId = null,
        bool hasExplicitProject = false)
    {
        lock (_sync)
        {
            ImageIndex[artifact.ImageId] = artifact;
            SessionSampleImages[artifact.ImageId] = artifact;
            _sampleImageOrder.RemoveAll(id => string.Equals(id, artifact.ImageId, StringComparison.OrdinalIgnoreCase));
            _sampleImageOrder.Add(artifact.ImageId);
            _sampleImageScopes[artifact.ImageId] = hasExplicitProject
                ? (true, NormalizeScopeProjectId(projectId))
                : (false, NormalizeScopeProjectId(BoundProjectId));
            DefaultSampleImageId = artifact.ImageId;
            DefaultSampleImagePath = artifact.FilePath;
        }
    }

    public bool RemoveSampleImage(string imageId)
    {
        if (string.IsNullOrWhiteSpace(imageId))
        {
            return false;
        }

        var trimmed = imageId.Trim();
        lock (_sync)
        {
            // 仅从会话可用样本移除；严禁从 ImageIndex 删除或删除磁盘文件，以保留历史消息预览。
            var removed = SessionSampleImages.TryRemove(trimmed, out _);
            _sampleImageOrder.RemoveAll(id => string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase));
            _sampleImageScopes.Remove(trimmed);

            if (string.Equals(DefaultSampleImageId, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                RefreshDefaultSampleImageLocked();
            }

            return removed;
        }
    }

    public AgentV2ImageArtifact RegisterSampleImageFromFile(
        string localFilePath,
        string? displayFileName = null,
        string? projectId = null,
        bool hasExplicitProject = false)
    {
        var fullPath = Path.GetFullPath(localFilePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"图像文件不存在: {fullPath}");
        }

        using var mat = Cv2.ImRead(fullPath, ImreadModes.Color);
        if (mat.Empty())
        {
            throw new InvalidOperationException("文件无法解码为有效图像。");
        }

        var imageId = $"sample_{Guid.NewGuid():N}"[..18];
        var ext = Path.GetExtension(fullPath);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
        var safeFile = Path.Combine(ArtifactDirectory, $"{imageId}{ext}");
        File.Copy(fullPath, safeFile, overwrite: true);

        var artifact = new AgentV2ImageArtifact(
            imageId,
            0,
            "user",
            Guid.Empty,
            string.IsNullOrWhiteSpace(displayFileName) ? Path.GetFileName(fullPath) : displayFileName,
            OperatorType.ImageAcquisition,
            AgentV2ImageRole.Input,
            "Upload",
            safeFile,
            mat.Width,
            mat.Height,
            "本会话已选样本原图",
            OriginalSourcePath: fullPath);

        RegisterSampleImage(artifact, projectId, hasExplicitProject);
        return artifact;
    }

    private void RefreshDefaultSampleImageLocked()
    {
        AgentV2ImageArtifact? nextDefault = null;
        for (var i = _sampleImageOrder.Count - 1; i >= 0; i--)
        {
            var candidateId = _sampleImageOrder[i];
            if (SessionSampleImages.TryGetValue(candidateId, out var candidate) &&
                File.Exists(candidate.FilePath))
            {
                nextDefault = candidate;
                break;
            }
        }

        nextDefault ??= SessionSampleImages.Values
            .Where(a => File.Exists(a.FilePath))
            .OrderBy(a => a.ImageId, StringComparer.OrdinalIgnoreCase)
            .LastOrDefault();

        DefaultSampleImageId = nextDefault?.ImageId;
        DefaultSampleImagePath = nextDefault?.FilePath;
    }

    private static string? NormalizeScopeProjectId(string? projectId) =>
        string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim();

    public bool TryResolveSessionSampleImage(
        string? sampleImageId,
        out AgentV2ImageArtifact? artifact,
        out string? error)
    {
        artifact = null;
        error = null;

        if (!string.IsNullOrWhiteSpace(sampleImageId))
        {
            var trimmed = sampleImageId.Trim();
            if (!SessionSampleImages.TryGetValue(trimmed, out var found))
            {
                var availableIds = SessionSampleImages.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
                var availableHint = availableIds.Count > 0
                    ? $"当前会话可用样本图 ID: [{string.Join(", ", availableIds)}]"
                    : "当前会话尚未选择任何样本图";
                error = $"样本图 ID '{trimmed}' 未在当前会话中注册。run_flow_on_image 仅接受本会话已选图片的 imageId，不接受本地路径。{availableHint}。";
                return false;
            }

            if (!File.Exists(found.FilePath))
            {
                error = $"样本图 '{trimmed}' 对应的会话缓存文件已失效，请重新选择图片。";
                return false;
            }

            artifact = found;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(DefaultSampleImageId) &&
            SessionSampleImages.TryGetValue(DefaultSampleImageId, out var defArt) &&
            File.Exists(defArt.FilePath))
        {
            artifact = defArt;
            return true;
        }

        error = "当前会话尚未选择样本图，请先让用户在面板中选择、拖入或粘贴一张样本图后再试跑。";
        return false;
    }

    public IReadOnlyList<AgentV2ImageArtifact> ListSampleImages()
    {
        lock (_sync)
        {
            var result = new List<AgentV2ImageArtifact>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var id in _sampleImageOrder)
            {
                if (SessionSampleImages.TryGetValue(id, out var artifact) &&
                    File.Exists(artifact.FilePath) &&
                    seen.Add(artifact.ImageId))
                {
                    result.Add(artifact);
                }
            }

            foreach (var artifact in SessionSampleImages.Values
                .Where(a => File.Exists(a.FilePath) && seen.Add(a.ImageId))
                .OrderBy(a => a.ImageId, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(artifact);
            }

            return result;
        }
    }

    public void RecordDeliveredImage(AgentV2ImageArtifact artifact)
    {
        lock (_sync)
        {
            DeliveredVisualObservations.Add(artifact);
        }
    }

    public void RecordParameterChange(AgentV2ParameterChange change)
    {
        lock (_sync)
        {
            ParameterChanges.Add(change);
        }
    }

    public void RecordRun(AgentV2SandboxRunRecord record)
    {
        lock (_sync)
        {
            RunHistory.Add(record);
        }
    }

    /// <summary>
    /// 提取当前流程中每个 ImageAcquisition 节点在最近一次试跑里使用的有效会话样本图 ID 映射，
    /// 供「应用到工程」按节点精准回填各自的 FilePath，避免双图流程应用后被覆盖为同一张图。
    /// </summary>
    public Dictionary<string, string> GetActiveFlowNodeSampleBindings()
    {
        lock (_sync)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (CurrentFlow == null || RunHistory.Count == 0)
            {
                return result;
            }

            var currentOpIds = CurrentFlow.Operators
                .Select(o => o.Id)
                .ToHashSet();

            for (var i = RunHistory.Count - 1; i >= 0; i--)
            {
                var bindings = RunHistory[i].NodeSampleImageIds;
                if (bindings == null || bindings.Count == 0)
                {
                    continue;
                }

                var matchedAny = false;
                foreach (var (nodeId, imageId) in bindings)
                {
                    if (!currentOpIds.Contains(nodeId) ||
                        string.IsNullOrWhiteSpace(imageId) ||
                        !SessionSampleImages.TryGetValue(imageId, out var art) ||
                        !File.Exists(art.FilePath))
                    {
                        continue;
                    }

                    result[nodeId.ToString()] = art.ImageId;
                    matchedAny = true;
                }

                if (matchedAny)
                {
                    break;
                }
            }

            return result;
        }
    }

    public bool TryResolveNodeId(string nodeRef, out Guid nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeRef))
        {
            nodeId = Guid.Empty;
            return false;
        }

        var trimmed = nodeRef.Trim();
        if (AliasToNodeId.TryGetValue(trimmed, out nodeId))
        {
            return true;
        }

        if (Guid.TryParse(trimmed, out var parsedId))
        {
            nodeId = parsedId;
            return CurrentFlow?.Operators.Any(o => o.Id == parsedId) == true;
        }

        var byName = CurrentFlow?.Operators.FirstOrDefault(
            o => string.Equals(o.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (byName != null)
        {
            nodeId = byName.Id;
            return true;
        }

        nodeId = Guid.Empty;
        return false;
    }

    public string GetNodeAlias(Guid nodeId)
    {
        return NodeIdToAlias.TryGetValue(nodeId, out var alias)
            ? alias
            : nodeId.ToString("N")[..8];
    }
}

public sealed record AgentV2RetainedVisualObservation(
    AgentV2ImageArtifact Artifact,
    string RoleText,
    byte[] JpegBytes,
    int EncodedWidth,
    int EncodedHeight);

public sealed record AgentV2FlowRollbackSnapshot(
    OperatorFlow? Flow,
    Dictionary<string, Guid> AliasToNodeId,
    Dictionary<Guid, string> NodeIdToAlias,
    JsonElement? OriginalCanvasFlowJson,
    Guid? OriginalFlowId,
    Dictionary<string, Guid> OriginalConnectionIds,
    HashSet<string> PatchedNodeParameters,
    bool HasStructuralDraftRebuild,
    int DraftBuildRevision,
    int FlowMutationRevision,
    int LastSandboxRunMutationRevision,
    bool HasUnappliedDraft,
    int ParameterChangesCount,
    int RunHistoryCount);

/// <summary>
/// 最终判定绑定配置输入（用于 SetFlowDraft / EditFlowTopology 显式绑定 OK/NG 判定来源）。
/// </summary>
public sealed class DraftFinalDecisionInput
{
    [JsonPropertyName("clear")]
    public bool Clear { get; set; }

    [JsonPropertyName("sourceNode")]
    public string? SourceNode { get; set; }

    [JsonPropertyName("sourcePort")]
    public string? SourcePort { get; set; }

    [JsonPropertyName("trueMeansOk")]
    public bool? TrueMeansOk { get; set; }

    [JsonPropertyName("okValue")]
    public string? OkValue { get; set; }

    [JsonPropertyName("ngValue")]
    public string? NgValue { get; set; }

    [JsonPropertyName("comparator")]
    public string? Comparator { get; set; }

    [JsonPropertyName("threshold")]
    public double? Threshold { get; set; }

    [JsonPropertyName("missingDecisionPolicy")]
    public string? MissingDecisionPolicy { get; set; }
}

/// <summary>
/// 原子化增量拓扑编辑请求（支持 camelCase JSON 反序列化）。
/// </summary>
public sealed class FlowTopologyEditInput
{
    [JsonPropertyName("addNodes")]
    public List<DraftNodeInput>? AddNodes { get; set; }

    [JsonPropertyName("removeNodes")]
    public List<string>? RemoveNodes { get; set; }

    [JsonPropertyName("addConnections")]
    public List<DraftConnectionInput>? AddConnections { get; set; }

    [JsonPropertyName("removeConnections")]
    public List<DraftConnectionInput>? RemoveConnections { get; set; }

    [JsonPropertyName("updateParameters")]
    public Dictionary<string, Dictionary<string, JsonElement>>? UpdateParameters { get; set; }

    [JsonPropertyName("finalDecision")]
    public DraftFinalDecisionInput? FinalDecision { get; set; }
}

/// <summary>
/// 原子化增量拓扑编辑结果。
/// </summary>
public sealed record FlowTopologyEditResult(
    bool Success,
    OperatorFlow? Flow,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> AddedAliases,
    IReadOnlyList<string> RemovedAliases,
    IReadOnlyList<AgentV2ParameterChange> ParameterChanges);
