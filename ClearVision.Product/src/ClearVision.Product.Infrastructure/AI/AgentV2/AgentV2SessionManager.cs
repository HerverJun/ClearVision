using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ClearVision.Product.Core.Services;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 桌面端多轮视觉 Agent 会话管理器（Singleton）：
/// 复用 Microsoft.Agents.AI.ChatClientAgent + AgentSession 保持多轮上下文，
/// 支持附件/选图（严格收口到本会话已注册 imageId）、工程与手改画布权威同步、实时 SSE 事件推流、运行取消与结果图安全访问。
/// </summary>
public sealed class AgentV2SessionManager
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOperatorFactory _operatorFactory;
    private readonly AiConfigStore _aiConfigStore;
    private readonly string _sessionsRootDir;
    private readonly ConcurrentDictionary<string, ManagedAgentSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

    public AgentV2SessionManager(
        IServiceScopeFactory scopeFactory,
        IOperatorFactory operatorFactory,
        AiConfigStore aiConfigStore)
    {
        _scopeFactory = scopeFactory;
        _operatorFactory = operatorFactory;
        _aiConfigStore = aiConfigStore;
        _sessionsRootDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClearVision",
            "agent-v2-artifacts");
        Directory.CreateDirectory(_sessionsRootDir);
    }

    public ManagedAgentSession CreateSession(
        JsonElement? initialCanvasFlow = null,
        string? sampleImagePath = null,
        string? projectId = null,
        string? canvasFlowHash = null,
        string? ownerUserId = null)
    {
        CleanupExpiredSessions();
        ValidateLocalImagePath(sampleImagePath);

        var tempId = Guid.NewGuid().ToString("N");
        var artifactDir = Path.Combine(_sessionsRootDir, tempId);
        var state = new AgentV2SessionState(artifactDir, sampleImagePath)
        {
            BoundProjectId = NormalizeProjectId(projectId)
        };

        if (initialCanvasFlow.HasValue)
        {
            AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(initialCanvasFlow, _operatorFactory, state);
            state.LastSyncedCanvasFlowHash = ResolveCanvasHash(canvasFlowHash, initialCanvasFlow);
        }

        var managed = new ManagedAgentSession(state, ownerUserId);
        _sessions[state.SessionId] = managed;
        return managed;
    }

    public ManagedAgentSession? GetSession(string sessionId, string? ownerUserId = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        if (_sessions.TryGetValue(sessionId.Trim(), out var managed))
        {
            if (!managed.IsOwnedBy(ownerUserId))
            {
                return null;
            }

            managed.Touch();
            return managed;
        }

        return null;
    }

    public AgentV2ImageArtifact RegisterImageFile(ManagedAgentSession managed, string localFilePath, string? displayFileName = null)
    {
        ValidateLocalImagePath(localFilePath);
        var artifact = managed.State.RegisterSampleImageFromFile(localFilePath, displayFileName);
        managed.Touch();
        return artifact;
    }

    private static void ValidateLocalImagePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("不允许使用 UNC 网络路径作为本地样本图。", nameof(path));
        }
    }

    public async Task<AgentV2ImageArtifact> SaveUploadedImageBytesAsync(
        ManagedAgentSession managed,
        byte[] bytes,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        if (bytes == null || bytes.Length == 0)
        {
            throw new InvalidOperationException("上传的图像内容为空。");
        }

        using var mat = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (mat.Empty())
        {
            throw new InvalidOperationException("上传的文件无法解码为有效图像（支持 PNG/JPG/BMP/WEBP）。");
        }

        var imageId = $"upload_{Guid.NewGuid():N}"[..18];
        var savedPath = Path.Combine(managed.State.ArtifactDirectory, $"{imageId}.png");
        await Task.Run(() => Cv2.ImWrite(savedPath, mat), cancellationToken);

        var artifact = new AgentV2ImageArtifact(
            imageId,
            0,
            "user",
            Guid.Empty,
            string.IsNullOrWhiteSpace(fileName) ? $"{imageId}.png" : fileName,
            ClearVision.Product.Core.Enums.OperatorType.ImageAcquisition,
            AgentV2ImageRole.Input,
            "Upload",
            savedPath,
            mat.Width,
            mat.Height,
            "用户上传的样本原图");

        managed.State.RegisterSampleImage(artifact);
        managed.Touch();
        return artifact;
    }

    public bool RemoveSampleImage(ManagedAgentSession managed, string imageId)
    {
        var removed = managed.State.RemoveSampleImage(imageId);
        managed.Touch();
        return removed;
    }

    public bool TryGetImageArtifact(string sessionId, string imageId, out AgentV2ImageArtifact? artifact, string? ownerUserId = null)
    {
        artifact = null;
        if (!_sessions.TryGetValue(sessionId, out var managed) || !managed.IsOwnedBy(ownerUserId))
        {
            return false;
        }

        if (managed.State.ImageIndex.TryGetValue(imageId, out var found) && File.Exists(found.FilePath))
        {
            artifact = found;
            return true;
        }

        return false;
    }

    public bool CancelActiveTurn(string sessionId, string? ownerUserId = null)
    {
        if (_sessions.TryGetValue(sessionId, out var managed) && managed.IsOwnedBy(ownerUserId))
        {
            return managed.CancelActiveTurn();
        }
        return false;
    }

    public IReadOnlyList<object> ListAvailableModels()
    {
        return _aiConfigStore.GetAll()
            .Where(m => m.IsEnabled)
            .Select(m =>
            {
                var protocol = AiModelConfig.NormalizeProtocol(m.Protocol, m.Provider);
                var supported = string.Equals(protocol, AiModelConfig.ProtocolOpenAiCompatible, StringComparison.OrdinalIgnoreCase);
                return (object)new
                {
                    id = m.Id,
                    name = string.IsNullOrWhiteSpace(m.DisplayName) ? m.Name : m.DisplayName,
                    model = m.Model,
                    protocol,
                    wireApi = AiModelConfig.NormalizeWireApi(m.WireApi),
                    isActive = m.IsActive,
                    supportedByV2 = supported
                };
            })
            .ToList();
    }

    public async IAsyncEnumerable<AgentV2ProgressEvent> StreamTurnAsync(
        ManagedAgentSession managed,
        string userMessageText,
        string? imageId = null,
        JsonElement? currentCanvasFlow = null,
        string? projectId = null,
        string? canvasFlowHash = null,
        string? modelId = null,
        int maxToolIterations = 12,
        [EnumeratorCancellation] CancellationToken requestAborted = default)
    {
        managed.Touch();

        var (selectedModel, modelError) = ResolveModel(modelId);
        if (selectedModel == null)
        {
            yield return new AgentV2ProgressEvent("error", modelError ?? "未找到已启用的 AI 模型配置，请先在设置 -> AI 模型中配置并启用。");
            yield break;
        }

        if (!await managed.TurnLock.WaitAsync(0, requestAborted))
        {
            yield return new AgentV2ProgressEvent("error", "当前会话正在运行中，请等待完成或先点击停止。");
            yield break;
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        managed.SetActiveCts(linkedCts);

        var channel = Channel.CreateUnbounded<AgentV2ProgressEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        var runTask = Task.Run(async () =>
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var executionService = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();

            managed.State.ActiveProgressSink = ev => channel.Writer.TryWrite(ev);
            try
            {
                // 1. 权威同步工程上下文与最新画布流程（区分切工程、手改画布与未改动连续追问）
                var syncNotice = SynchronizeCanvasAndProject(
                    managed,
                    currentCanvasFlow,
                    projectId,
                    canvasFlowHash,
                    ev => channel.Writer.TryWrite(ev));

                // 2. 校验本轮携带的样本图 ID（仅接受本会话已选图片的 imageId）
                AgentV2ImageArtifact? resolvedSampleArtifact = null;
                if (!string.IsNullOrWhiteSpace(imageId))
                {
                    if (!managed.State.TryResolveSessionSampleImage(imageId, out resolvedSampleArtifact, out var imgErr))
                    {
                        channel.Writer.TryWrite(new AgentV2ProgressEvent("error", imgErr ?? "无效的样本图 ID。"));
                        return;
                    }

                    managed.State.DefaultSampleImageId = resolvedSampleArtifact!.ImageId;
                    managed.State.DefaultSampleImagePath = resolvedSampleArtifact.FilePath;
                }

                var beforeParamCount = managed.State.ParameterChanges.Count;
                var beforeRunCount = managed.State.RunHistory.Count;
                var beforeDraftBuildRev = managed.State.DraftBuildRevision;

                // 3. 确保 ChatClientAgent 与 AgentSession 就绪（同工程复用 AgentSession，切工程已在上方重置）
                var agent = await managed.EnsureAgentAsync(
                    selectedModel,
                    _operatorFactory,
                    executionService,
                    maxToolIterations,
                    linkedCts.Token);

                var messageContents = new List<AIContent>();
                if (!string.IsNullOrWhiteSpace(syncNotice))
                {
                    messageContents.Add(new TextContent(syncNotice));
                }

                messageContents.Add(new TextContent(userMessageText));

                if (resolvedSampleArtifact != null && File.Exists(resolvedSampleArtifact.FilePath))
                {
                    var encoded = ToolImageObservationDelegatingChatClient.EncodeForVisionModel(
                        resolvedSampleArtifact.FilePath,
                        out var w,
                        out var h);
                    if (encoded is { Length: > 0 })
                    {
                        messageContents.Add(new TextContent(
                            $"[用户本轮附带样本原图 role=input | imageId={resolvedSampleArtifact.ImageId} | file={resolvedSampleArtifact.NodeName} | size={w}x{h}]"));
                        messageContents.Add(new DataContent(encoded, "image/jpeg"));
                        channel.Writer.TryWrite(new AgentV2ProgressEvent(
                            "user_image_attached",
                            $"已附带样本图: {resolvedSampleArtifact.NodeName} ({w}x{h}) [imageId={resolvedSampleArtifact.ImageId}]"));
                    }
                }

                var userMessage = new AiChatMessage(ChatRole.User, messageContents);
                var textBuilder = new StringBuilder();

                await foreach (var update in agent.RunStreamingAsync(userMessage, managed.AgentSession!, cancellationToken: linkedCts.Token))
                {
                    if (!string.IsNullOrEmpty(update.Text))
                    {
                        textBuilder.Append(update.Text);
                        channel.Writer.TryWrite(new AgentV2ProgressEvent("text_delta", update.Text));
                    }
                }

                var newParamChanges = managed.State.ParameterChanges.Skip(beforeParamCount).ToList();
                var newRuns = managed.State.RunHistory.Skip(beforeRunCount).ToList();
                var hasFlowMutation = newParamChanges.Count > 0 || managed.State.DraftBuildRevision > beforeDraftBuildRev;

                var exportedFlow = hasFlowMutation && managed.State.CurrentFlow != null
                    ? AgentV2FlowDtoMapper.ExportFlowForFrontend(managed.State)
                    : null;

                var commitId = exportedFlow != null ? Guid.NewGuid().ToString("N") : null;
                channel.Writer.TryWrite(new AgentV2ProgressEvent("done", "完成", new
                {
                    sessionId = managed.State.SessionId,
                    projectId = managed.State.BoundProjectId,
                    model = selectedModel.Model,
                    commitId,
                    flow = exportedFlow,
                    parameterChanges = newParamChanges,
                    runCount = newRuns.Count,
                    assistantText = textBuilder.ToString()
                }));
            }
            catch (OperationCanceledException)
            {
                channel.Writer.TryWrite(new AgentV2ProgressEvent("cancelled", "已停止当前生成。"));
            }
            catch (Exception ex)
            {
                channel.Writer.TryWrite(new AgentV2ProgressEvent("error", $"运行失败: {ex.Message}"));
            }
            finally
            {
                managed.State.ActiveProgressSink = null;
                managed.ClearActiveCts(linkedCts);
                managed.TurnLock.Release();
                channel.Writer.TryComplete();
            }
        }, CancellationToken.None);

        await foreach (var ev in channel.Reader.ReadAllAsync(requestAborted))
        {
            yield return ev;
        }

        await runTask;
    }

    private string? SynchronizeCanvasAndProject(
        ManagedAgentSession managed,
        JsonElement? currentCanvasFlow,
        string? projectId,
        string? canvasFlowHash,
        Action<AgentV2ProgressEvent> emit)
    {
        var state = managed.State;
        var incomingProjectId = NormalizeProjectId(projectId);
        var incomingHash = ResolveCanvasHash(canvasFlowHash, currentCanvasFlow);

        var projectChanged = !string.Equals(state.BoundProjectId, incomingProjectId, StringComparison.OrdinalIgnoreCase);
        var isInitialAutoProjectBind =
            projectChanged &&
            state.BoundProjectId == null &&
            incomingProjectId != null &&
            incomingHash != null &&
            string.Equals(incomingHash, state.LastSyncedCanvasFlowHash, StringComparison.Ordinal);

        if (isInitialAutoProjectBind)
        {
            state.BoundProjectId = incomingProjectId;
            return null;
        }

        if (projectChanged)
        {
            // 跨工程切换：重置对话上下文与流程草稿，彻底隔离上一工程残留
            managed.ResetConversationSession();
            state.BoundProjectId = incomingProjectId;

            if (currentCanvasFlow.HasValue)
            {
                var loaded = AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(currentCanvasFlow, _operatorFactory, state);
                state.LastSyncedCanvasFlowHash = incomingHash;
                var opCount = loaded ? state.CurrentFlow?.Operators.Count ?? 0 : 0;
                emit(new AgentV2ProgressEvent(
                    "canvas_synced",
                    $"工程已切换，已载入当前工程画布流程（{opCount} 个算子）"));
                return $"[系统同步：当前已切换到新的工程上下文，画布共 {opCount} 个算子。请先调用 get_current_flow 获取当前工程最新流程。]";
            }

            state.ClearCurrentFlowState();
            state.LastSyncedCanvasFlowHash = incomingHash;
            emit(new AgentV2ProgressEvent("canvas_synced", "工程已切换，当前画布为空"));
            return "[系统同步：当前已切换到新工程，画布为空。]";
        }

        // 同工程下：若前端传来了当前画布且哈希与上次同步不一致，说明用户手改了画布、应用/撤销或清空了流程
        if (currentCanvasFlow.HasValue &&
            !string.Equals(incomingHash, state.LastSyncedCanvasFlowHash, StringComparison.Ordinal))
        {
            var hadPriorSync = state.LastSyncedCanvasFlowHash != null;
            var loaded = AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(currentCanvasFlow, _operatorFactory, state);
            state.LastSyncedCanvasFlowHash = incomingHash;
            var opCount = loaded ? state.CurrentFlow?.Operators.Count ?? 0 : 0;

            emit(new AgentV2ProgressEvent(
                "canvas_synced",
                opCount > 0 ? $"已同步最新画布流程（{opCount} 个算子）" : "已同步画布状态（当前为空画布）"));

            if (hadPriorSync)
            {
                return $"[系统画布同步：用户画布流程已发生变化（当前共 {opCount} 个算子）。请务必先调用 get_current_flow 读取最新算子、ID 和参数后再作答或调参，切勿依赖历史对话中的旧流程。]";
            }
        }

        return null;
    }

    private static string? NormalizeProjectId(string? projectId)
        => string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim();

    private static string? ResolveCanvasHash(string? explicitHash, JsonElement? flowJson)
    {
        if (!string.IsNullOrWhiteSpace(explicitHash))
        {
            return explicitHash.Trim();
        }

        if (flowJson is { ValueKind: JsonValueKind.Object } obj)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(obj.GetRawText()));
            return Convert.ToHexString(bytes)[..16];
        }

        return null;
    }

    private (AiModelConfig? Model, string? ErrorMessage) ResolveModel(string? modelId)
    {
        var models = _aiConfigStore.GetAll();
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            var requestedId = modelId.Trim();
            var found = models.FirstOrDefault(m =>
                string.Equals(m.Id, requestedId, StringComparison.OrdinalIgnoreCase));
            if (found == null)
            {
                return (null, "指定的 AI 模型不存在或已被删除，请重新选择可用模型。");
            }

            var displayName = !string.IsNullOrWhiteSpace(found.DisplayName)
                ? found.DisplayName
                : !string.IsNullOrWhiteSpace(found.Name) ? found.Name : found.Id;

            if (!found.IsEnabled)
            {
                return (null, $"指定的 AI 模型“{displayName}”已停用，请重新选择可用模型。");
            }

            var protocol = AiModelConfig.NormalizeProtocol(found.Protocol, found.Provider);
            if (!string.Equals(protocol, AiModelConfig.ProtocolOpenAiCompatible, StringComparison.OrdinalIgnoreCase))
            {
                return (null, $"指定的 AI 模型“{displayName}”当前协议（{protocol}）不兼容 Agent V2，请重新选择 OpenAI 兼容模型。");
            }

            return (found, null);
        }

        var compatibleEnabled = models
            .Where(m => m.IsEnabled &&
                string.Equals(
                    AiModelConfig.NormalizeProtocol(m.Protocol, m.Provider),
                    AiModelConfig.ProtocolOpenAiCompatible,
                    StringComparison.OrdinalIgnoreCase))
            .ToList();

        var fallback = compatibleEnabled.FirstOrDefault(m => m.IsActive)
                       ?? compatibleEnabled.FirstOrDefault();
        if (fallback == null)
        {
            return (null, "未找到已启用且兼容 Agent V2 的 OpenAI 兼容 AI 模型配置，请先在设置 -> AI 模型中配置并启用。");
        }

        return (fallback, null);
    }

    private void CleanupExpiredSessions()
    {
        var cutoff = DateTimeOffset.UtcNow.AddHours(-2);
        foreach (var (id, session) in _sessions)
        {
            if (session.LastTouchedUtc < cutoff && session.TurnLock.CurrentCount > 0)
            {
                if (_sessions.TryRemove(id, out var removed))
                {
                    try
                    {
                        if (Directory.Exists(removed.State.ArtifactDirectory))
                        {
                            Directory.Delete(removed.State.ArtifactDirectory, recursive: true);
                        }
                    }
                    catch
                    {
                        // 忽略清理失败
                    }
                }
            }
        }
    }

    public sealed class ManagedAgentSession
    {
        private readonly object _ctsLock = new();
        private CancellationTokenSource? _activeCts;
        private string? _boundModelFingerprint;

        public AgentV2SessionState State { get; }
        public string? OwnerUserId { get; }
        public SemaphoreSlim TurnLock { get; } = new(1, 1);
        public DateTimeOffset LastTouchedUtc { get; private set; } = DateTimeOffset.UtcNow;
        public ChatClientAgent? Agent { get; private set; }
        public AgentSession? AgentSession { get; private set; }

        public ManagedAgentSession(AgentV2SessionState state, string? ownerUserId = null)
        {
            State = state;
            OwnerUserId = string.IsNullOrWhiteSpace(ownerUserId) ? null : ownerUserId.Trim();
        }

        public bool IsOwnedBy(string? userId)
        {
            if (string.IsNullOrWhiteSpace(OwnerUserId))
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(userId) &&
                   string.Equals(OwnerUserId, userId.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public void Touch() => LastTouchedUtc = DateTimeOffset.UtcNow;

        public void ResetConversationSession()
        {
            AgentSession = null;
            while (State.PendingVisualObservations.TryDequeue(out _))
            {
            }
        }

        public void SetActiveCts(CancellationTokenSource cts)
        {
            lock (_ctsLock)
            {
                _activeCts = cts;
            }
        }

        public void ClearActiveCts(CancellationTokenSource cts)
        {
            lock (_ctsLock)
            {
                if (ReferenceEquals(_activeCts, cts))
                {
                    _activeCts = null;
                }
            }
        }

        public bool CancelActiveTurn()
        {
            lock (_ctsLock)
            {
                if (_activeCts == null) return false;
                try
                {
                    _activeCts.Cancel();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public async Task<ChatClientAgent> EnsureAgentAsync(
            AiModelConfig modelConfig,
            IOperatorFactory operatorFactory,
            IFlowExecutionService executionService,
            int maxToolIterations,
            CancellationToken cancellationToken)
        {
            var fingerprint = $"{modelConfig.Id}|{modelConfig.Model}|{modelConfig.BaseUrl}|{modelConfig.WireApi}|{modelConfig.UpdatedAt}";
            // 每轮使用当前 DI Scope 的 executionService 重建工具与 Agent，同工程复用同一个 AgentSession 保留完整多轮对话历史
            var chatClient = AgentV2ChatClientFactory.CreateChatClient(
                modelConfig,
                State,
                maxToolIterations);

            var draftBuilder = new AgentV2FlowDraftBuilder(operatorFactory);
            var sandboxRunner = new AgentV2SandboxRunner(executionService);
            var tools = new AgentV2VisionTools(operatorFactory, draftBuilder, sandboxRunner, State);

            Agent = new ChatClientAgent(
                chatClient,
                new ChatClientAgentOptions
                {
                    Name = "ClearVisionAgentV2",
                    Description = "ClearVision 多模态视觉工程调试 Agent",
                    ChatOptions = new ChatOptions
                    {
                        Instructions = VisionAgentV2Runner.DefaultSystemInstructions,
                        Tools = tools.CreateAITools()
                    }
                });

            if (AgentSession == null)
            {
                AgentSession = await Agent.CreateSessionAsync(cancellationToken);
            }

            _boundModelFingerprint = fingerprint;
            return Agent;
        }
    }
}
