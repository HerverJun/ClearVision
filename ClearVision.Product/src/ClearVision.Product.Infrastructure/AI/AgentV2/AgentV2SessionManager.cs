using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 桌面端多轮视觉 Agent 会话管理器（Singleton）：
/// 复用 Microsoft.Agents.AI.ChatClientAgent + AgentSession 保持多轮上下文，
/// 支持附件/选图（严格收口到本会话已注册 imageId）、工程与手改画布权威同步、实时 SSE 事件推流、
/// 迭代终态诚实检测与无工具收口补救、应用样本图持久化绑定与结果图安全访问。
/// </summary>
public sealed class AgentV2SessionManager
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOperatorFactory _operatorFactory;
    private readonly AiConfigStore _aiConfigStore;
    private readonly string _sessionsRootDir;
    private readonly string _projectSamplesRootDir;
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
        _projectSamplesRootDir = Path.Combine(AppContext.BaseDirectory, "App_Data", "ProjectSamples");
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

    public AgentV2ImageArtifact RegisterImageFile(
        ManagedAgentSession managed,
        string localFilePath,
        string? displayFileName = null,
        string? projectId = null,
        bool hasExplicitProject = false)
    {
        ValidateLocalImagePath(localFilePath);
        var artifact = managed.State.RegisterSampleImageFromFile(localFilePath, displayFileName, projectId, hasExplicitProject);
        managed.Touch();
        return artifact;
    }

    /// <summary>
    /// 将会话中的参考样本图绑定为应用到画布时可长期使用的本地文件路径：
    /// - 若来自本机文件选择器且原文件存在，优先回填原始本地路径；
    /// - 若为拖拽/粘贴上传进临时目录的图片，持久化拷贝到 App_Data/ProjectSamples 目录避免 2 小时会话清理失效。
    /// </summary>
    public async Task<(bool Bound, string? FilePath, string Source, AgentV2ImageArtifact? Artifact, string? Error)> BindSampleImageForApplyAsync(
        ManagedAgentSession managed,
        string? projectId = null,
        string? imageId = null,
        CancellationToken cancellationToken = default)
    {
        managed.Touch();
        AgentV2ImageArtifact? artifact = null;

        if (!string.IsNullOrWhiteSpace(imageId))
        {
            var trimmed = imageId.Trim();
            // 仅允许绑定当前会话仍保留的未删除样本图（禁止回退 ImageIndex 绕过 DELETE）
            if (managed.State.SessionSampleImages.TryGetValue(trimmed, out var sessionImg) && File.Exists(sessionImg.FilePath))
            {
                artifact = sessionImg;
            }
        }
        else if (managed.State.TryResolveSessionSampleImage(null, out var defaultImg, out _))
        {
            artifact = defaultImg;
        }

        if (artifact == null)
        {
            return (false, null, "none", null, "当前会话没有可绑定的参考样本图。");
        }

        if (!string.IsNullOrWhiteSpace(artifact.OriginalSourcePath) && File.Exists(artifact.OriginalSourcePath))
        {
            try
            {
                ValidateLocalImagePath(artifact.OriginalSourcePath);
                return (true, Path.GetFullPath(artifact.OriginalSourcePath), "original_file", artifact, null);
            }
            catch (ArgumentException)
            {
                // 原始路径已不满足本地图像安全约束（如被替换为非图片或符号链接），不直接回填，降级使用受管缓存图
            }
        }

        if (!File.Exists(artifact.FilePath))
        {
            return (false, null, "missing", artifact, "参考样本图缓存文件已失效，请重新上传图片。");
        }

        var safeProjectFolder = SanitizePathSegment(
            !string.IsNullOrWhiteSpace(projectId) ? projectId : managed.State.BoundProjectId,
            "shared");
        var targetDir = Path.GetFullPath(Path.Combine(_projectSamplesRootDir, safeProjectFolder));
        var rootFull = Path.GetFullPath(_projectSamplesRootDir);
        if (!targetDir.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
        {
            targetDir = Path.Combine(rootFull, "shared");
        }

        Directory.CreateDirectory(targetDir);

        var rawExt = Path.GetExtension(artifact.FilePath);
        var ext = string.IsNullOrWhiteSpace(rawExt) ? ".png" : rawExt.ToLowerInvariant();
        var safeBaseName = SanitizePathSegment(Path.GetFileNameWithoutExtension(artifact.NodeName), "sample");
        if (safeBaseName.Length > 40)
        {
            safeBaseName = safeBaseName[..40];
        }

        var targetPath = Path.Combine(targetDir, $"{artifact.ImageId}_{safeBaseName}{ext}");
        await Task.Run(() => File.Copy(artifact.FilePath, targetPath, overwrite: true), cancellationToken);
        return (true, targetPath, "persisted_upload", artifact, null);
    }

    public async Task<bool> MarkFlowAppliedAsync(
        ManagedAgentSession managed,
        string? projectId,
        string? canvasFlowHash,
        JsonElement? appliedFlow = null,
        int? expectedTurnSequence = null,
        CancellationToken cancellationToken = default)
    {
        // 与正在运行的对话轮次串行化：若已有新轮次运行中（锁忙）或通知序号已过时，直接忽略避免冲毁新轮次草稿
        if (!await managed.TurnLock.WaitAsync(0, cancellationToken))
        {
            return false;
        }

        try
        {
            if (expectedTurnSequence.HasValue && managed.State.TurnSequence > expectedTurnSequence.Value)
            {
                return false;
            }

            var flowSynchronized = false;
            string? resolvedHash = canvasFlowHash;
            var normalizedTargetProject = NormalizeProjectId(projectId);
            var isCrossProjectApply = !string.IsNullOrWhiteSpace(managed.State.BoundProjectId) &&
                !string.IsNullOrWhiteSpace(normalizedTargetProject) &&
                !string.Equals(managed.State.BoundProjectId, normalizedTargetProject, StringComparison.OrdinalIgnoreCase);

            if (appliedFlow.HasValue && appliedFlow.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                if (!HasValidFlowOperatorsArray(appliedFlow.Value))
                {
                    return false;
                }

                AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(appliedFlow, _operatorFactory, managed.State);
                resolvedHash = ResolveCanvasHash(canvasFlowHash, appliedFlow);
                flowSynchronized = true;
            }

            if (isCrossProjectApply)
            {
                // 跨工程应用后必须隔离上一工程的对话记忆与试跑历史，严禁 A 工程上下文串入 B 工程
                managed.ResetConversationSession();
                managed.State.ResetProjectScopedArtifacts(clearSamples: false);
            }

            managed.State.MarkFlowApplied(projectId, resolvedHash, flowSynchronized);
            managed.Touch();
            return true;
        }
        finally
        {
            managed.TurnLock.Release();
        }
    }

    public bool MarkFlowApplied(
        ManagedAgentSession managed,
        string? projectId,
        string? canvasFlowHash,
        JsonElement? appliedFlow = null,
        int? expectedTurnSequence = null)
        => MarkFlowAppliedAsync(managed, projectId, canvasFlowHash, appliedFlow, expectedTurnSequence, CancellationToken.None)
            .GetAwaiter().GetResult();

    private static string SanitizePathSegment(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var cleaned = new string(raw.Trim()
            .Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_')
            .ToArray())
            .Trim('_');
        return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
    }

    private static readonly HashSet<string> AllowedLocalImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"
    };

    private static bool HasValidFlowOperatorsArray(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var prop in element.EnumerateObject())
        {
            if ((string.Equals(prop.Name, "operators", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(prop.Name, "nodes", StringComparison.OrdinalIgnoreCase)) &&
                prop.Value.ValueKind == JsonValueKind.Array)
            {
                return true;
            }
        }

        return false;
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

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"本地样本图路径无效: {ex.Message}", nameof(path));
        }

        var ext = Path.GetExtension(fullPath);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedLocalImageExtensions.Contains(ext))
        {
            throw new ArgumentException("仅支持本地图像文件（PNG/JPG/JPEG/BMP/WEBP/TIF/TIFF）。", nameof(path));
        }

        if (Directory.Exists(fullPath))
        {
            throw new ArgumentException("样本图路径不能是目录。", nameof(path));
        }

        if (File.Exists(fullPath))
        {
            var attrs = File.GetAttributes(fullPath);
            var info = new FileInfo(fullPath);
            if ((attrs & FileAttributes.ReparsePoint) != 0 || !string.IsNullOrEmpty(info.LinkTarget))
            {
                throw new ArgumentException("不允许使用符号链接或重解析点作为本地样本图。", nameof(path));
            }
        }
    }

    public async Task<AgentV2ImageArtifact> SaveUploadedImageBytesAsync(
        ManagedAgentSession managed,
        byte[] bytes,
        string fileName,
        CancellationToken cancellationToken = default,
        string? projectId = null,
        bool hasExplicitProject = false)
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

        managed.State.RegisterSampleImage(artifact, projectId, hasExplicitProject);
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
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(imageId))
        {
            return false;
        }

        if (!_sessions.TryGetValue(sessionId.Trim(), out var managed) || !managed.IsOwnedBy(ownerUserId))
        {
            return false;
        }

        if (managed.State.ImageIndex.TryGetValue(imageId.Trim(), out var found) && File.Exists(found.FilePath))
        {
            artifact = found;
            return true;
        }

        return false;
    }

    public bool CancelActiveTurn(string sessionId, string? ownerUserId = null, string? expectedClientTurnId = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        if (_sessions.TryGetValue(sessionId.Trim(), out var managed) && managed.IsOwnedBy(ownerUserId))
        {
            return managed.CancelActiveTurn(expectedClientTurnId);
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

    public const int MaxTurnSampleImages = 6;

    public async IAsyncEnumerable<AgentV2ProgressEvent> StreamTurnAsync(
        ManagedAgentSession managed,
        string userMessageText,
        string? imageId = null,
        JsonElement? currentCanvasFlow = null,
        string? projectId = null,
        string? canvasFlowHash = null,
        string? modelId = null,
        int maxToolIterations = AgentV2ChatClientFactory.DefaultMaxToolIterations,
        [EnumeratorCancellation] CancellationToken requestAborted = default,
        string? clientTurnId = null,
        IReadOnlyList<string>? imageIds = null)
    {
        managed.Touch();

        var (selectedModel, modelError) = ResolveModel(modelId);
        if (selectedModel == null)
        {
            yield return new AgentV2ProgressEvent("error", modelError ?? "未找到已启用的 AI 模型配置，请先在设置 -> AI 模型中配置并启用。");
            yield break;
        }

        // 短等 2 秒，允许刚因断流触发取消收尾的上一轮优雅释放锁；若确实仍在运行中则返回忙提示
        if (!await managed.TurnLock.WaitAsync(TimeSpan.FromSeconds(2), requestAborted))
        {
            yield return new AgentV2ProgressEvent("error", "当前会话正在运行中，请等待完成或先点击停止。");
            yield break;
        }

        CancellationTokenSource linkedCts;
        try
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
            managed.SetActiveCts(linkedCts, clientTurnId);
        }
        catch
        {
            managed.TurnLock.Release();
            throw;
        }

        var channel = Channel.CreateUnbounded<AgentV2ProgressEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        var runTask = Task.Run(async () =>
        {
            var textBuilder = new StringBuilder();
            var hadNonTextEventSinceLastDelta = false;
            AgentV2FlowRollbackSnapshot? rollbackSnapshot = null;
            AgentV2TurnExecutionTracker? activeTracker = null;
            var initialFlowMutationRev = 0;
            var initialDraftBuildRev = 0;

            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var executionService = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
                var executors = scope.ServiceProvider.GetServices<IOperatorExecutor>().ToList();
                var profileResolver = scope.ServiceProvider.GetService<IExecutionResourceProfileResolver>();
                var flowLinter = scope.ServiceProvider.GetService<FlowLinter>();
                var commProfileService = scope.ServiceProvider.GetService<ICommunicationProfileService>();
                var cameraManager = scope.ServiceProvider.GetService<ICameraManager>();
                var deviceCatalog = new AgentV2DeviceCatalogProvider(commProfileService, cameraManager);

                managed.State.ActiveProgressSink = ev =>
                {
                    if (!string.Equals(ev.Kind, "text_delta", StringComparison.Ordinal) &&
                        !string.Equals(ev.Kind, "reasoning_delta", StringComparison.Ordinal) &&
                        textBuilder.Length > 0)
                    {
                        hadNonTextEventSinceLastDelta = true;
                    }
                    channel.Writer.TryWrite(ev);
                };

                // 1. 权威同步工程上下文与最新画布流程（区分切工程、手改画布与未改动连续追问）
                var syncNotice = SynchronizeCanvasAndProject(
                    managed,
                    currentCanvasFlow,
                    projectId,
                    canvasFlowHash,
                    ev => channel.Writer.TryWrite(ev));

                // 2. 校验本轮携带的一个或多个样本图 ID（仅接受本会话已选图片的 imageId，兼容单图 imageId 与多图 imageIds）
                var requestedImageIds = new List<string>();
                var seenImageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (imageIds is { Count: > 0 })
                {
                    foreach (var rawId in imageIds)
                    {
                        var trimmed = rawId?.Trim();
                        if (!string.IsNullOrWhiteSpace(trimmed) && seenImageIds.Add(trimmed))
                        {
                            requestedImageIds.Add(trimmed);
                        }
                    }
                }
                if (!string.IsNullOrWhiteSpace(imageId))
                {
                    var trimmed = imageId.Trim();
                    if (seenImageIds.Add(trimmed))
                    {
                        requestedImageIds.Add(trimmed);
                    }
                }

                if (requestedImageIds.Count > MaxTurnSampleImages)
                {
                    channel.Writer.TryWrite(new AgentV2ProgressEvent("error", $"单轮对话最多同时附带 {MaxTurnSampleImages} 张样本图，请移除多余图片后再发送。"));
                    return;
                }

                var resolvedSampleArtifacts = new List<AgentV2ImageArtifact>();
                foreach (var reqId in requestedImageIds)
                {
                    if (!managed.State.TryResolveSessionSampleImage(reqId, out var resolvedArt, out var imgErr) ||
                        resolvedArt == null)
                    {
                        channel.Writer.TryWrite(new AgentV2ProgressEvent("error", imgErr ?? "无效的样本图 ID。"));
                        return;
                    }

                    resolvedSampleArtifacts.Add(resolvedArt);
                }

                if (resolvedSampleArtifacts.Count > 0)
                {
                    var explicitId = string.IsNullOrWhiteSpace(imageId) ? null : imageId.Trim();
                    var defaultSample = explicitId != null
                        ? resolvedSampleArtifacts.FirstOrDefault(a =>
                              string.Equals(a.ImageId, explicitId, StringComparison.OrdinalIgnoreCase))
                          ?? resolvedSampleArtifacts[^1]
                        : resolvedSampleArtifacts[^1];
                    managed.State.DefaultSampleImageId = defaultSample.ImageId;
                    managed.State.DefaultSampleImagePath = defaultSample.FilePath;
                }

                // 3. 在同步完成后、执行本轮工具前递增轮次号、清空上轮观察缓存/残留队列并拍摄回滚快照
                var turnSequence = managed.State.NextTurnSequence();
                managed.State.ClearRetainedTurnObservations();
                managed.State.ClearPendingVisualObservations();
                rollbackSnapshot = managed.State.CaptureFlowRollbackSnapshot();
                var beforeParamCount = managed.State.ParameterChanges.Count;
                var beforeRunCount = managed.State.RunHistory.Count;
                var beforeDraftBuildRev = managed.State.DraftBuildRevision;
                var beforeFlowMutationRev = managed.State.FlowMutationRevision;
                initialDraftBuildRev = beforeDraftBuildRev;
                initialFlowMutationRev = beforeFlowMutationRev;

                var clampedMaxIterations = Math.Clamp(maxToolIterations, 1, AgentV2ChatClientFactory.MaxAllowedToolIterations);
                var tracker = new AgentV2TurnExecutionTracker(clampedMaxIterations);
                activeTracker = tracker;
                var draftBuilder = new AgentV2FlowDraftBuilder(
                    _operatorFactory,
                    executors,
                    flowLinter,
                    deviceCatalog.ValidateCameraBinding);

                // 4. 确保 ChatClientAgent 与 AgentSession 就绪（同工程同模型复用，切工程或切模型重置）
                var (agent, modelSwitched) = await managed.EnsureAgentAsync(
                    selectedModel,
                    _operatorFactory,
                    executionService,
                    draftBuilder,
                    clampedMaxIterations,
                    tracker,
                    linkedCts.Token,
                    deviceCatalog,
                    profileResolver,
                    executors);

                var messageContents = new List<AIContent>();
                var hadConversationResetNotice = managed.ConsumeConversationResetNotice();
                if (modelSwitched)
                {
                    channel.Writer.TryWrite(new AgentV2ProgressEvent(
                        "canvas_synced",
                        $"已切换模型为 {selectedModel.Model}，已重建对话上下文"));
                    if (managed.State.CurrentFlow != null)
                    {
                        messageContents.Add(new TextContent(
                            "[系统同步：用户已切换 AI 模型，会话上下文已重置但当前流程草稿已保留。如需查看或修改流程，请先调用 GetCurrentFlow。]"));
                    }
                }
                else if (hadConversationResetNotice && managed.State.CurrentFlow != null)
                {
                    messageContents.Add(new TextContent(
                        "[系统同步：上一轮因存在未执行的尾部工具调用已重置对话记忆，但当前流程草稿、参数调整与试跑历史已保留。如需核对当前流程请先调用 GetCurrentFlow。]"));
                }

                if (!string.IsNullOrWhiteSpace(syncNotice))
                {
                    messageContents.Add(new TextContent(syncNotice));
                }

                if (managed.State.HasUnverifiedDraftChanges)
                {
                    var lastRun = managed.State.RunHistory.LastOrDefault();
                    var lastRunHint = lastRun != null
                        ? (lastRun.IsSuccess
                            ? $"最近一次试跑 #{lastRun.RunIndex} 虽然成功，但在那之后草稿又有新改动或当时为截断试跑"
                            : $"最近一次试跑 #{lastRun.RunIndex} 失败（{lastRun.ErrorMessage ?? "存在节点执行错误"}）")
                        : "当前草稿尚未执行过沙盒试跑";
                    messageContents.Add(new TextContent(
                        $"[系统验证状态：当前流程草稿（v{managed.State.DraftBuildRevision}）存在尚未通过完整沙盒试跑验证的改动（{lastRunHint}）。若本轮用于继续验证或收口交付，在输出最终结论前必须至少执行一次不传 stopAtNodeRef 的完整 RunFlowOnImage 且全部节点执行成功，切勿仅凭历史记忆口头宣称已完成验证。]"));
                }

                messageContents.Add(new TextContent(userMessageText));

                if (resolvedSampleArtifacts.Count > 0)
                {
                    var attachedDescriptions = new List<string>();
                    var totalSamples = resolvedSampleArtifacts.Count;
                    for (var idx = 0; idx < totalSamples; idx++)
                    {
                        var sampleArt = resolvedSampleArtifacts[idx];
                        if (!File.Exists(sampleArt.FilePath))
                        {
                            continue;
                        }

                        var encoded = ToolImageObservationDelegatingChatClient.EncodeForVisionModel(
                            sampleArt.FilePath,
                            out var w,
                            out var h);
                        if (encoded is not { Length: > 0 })
                        {
                            continue;
                        }

                        var orderPrefix = totalSamples > 1 ? $" #{idx + 1}/{totalSamples}" : string.Empty;
                        messageContents.Add(new TextContent(
                            $"[用户本轮附带样本原图{orderPrefix} role=input | imageId={sampleArt.ImageId} | file={sampleArt.NodeName} | size={w}x{h}]"));
                        messageContents.Add(new DataContent(encoded, "image/jpeg"));
                        attachedDescriptions.Add($"{sampleArt.NodeName} ({w}x{h}) [imageId={sampleArt.ImageId}]");
                    }

                    if (attachedDescriptions.Count == 1)
                    {
                        channel.Writer.TryWrite(new AgentV2ProgressEvent(
                            "user_image_attached",
                            $"已附带样本图: {attachedDescriptions[0]}"));
                    }
                    else if (attachedDescriptions.Count > 1)
                    {
                        channel.Writer.TryWrite(new AgentV2ProgressEvent(
                            "user_image_attached",
                            $"已附带 {attachedDescriptions.Count} 张样本图: {string.Join("；", attachedDescriptions)}"));
                    }
                }

                var userMessage = new AiChatMessage(ChatRole.User, messageContents);

                await foreach (var update in agent.RunStreamingAsync(userMessage, managed.AgentSession!, cancellationToken: linkedCts.Token))
                {
                    EmitReasoningDeltas(update.Contents, ev => channel.Writer.TryWrite(ev));
                    if (!string.IsNullOrEmpty(update.Text))
                    {
                        AppendTextDeltaWithBreak(update.Text, textBuilder, ref hadNonTextEventSinceLastDelta, channel.Writer);
                    }
                }

                // 5. 终态检测与无工具收口补救（避免迭代触顶/悬空工具调用/长度截断/未看最后一张结果图时草率结束）
                var hitMaxIterations = tracker.HitToolsStrippedFinalPass ||
                                       (tracker.ToolRoundCount >= tracker.MaxToolIterations && tracker.HasUnexecutedFunctionCalls);
                var truncatedByLength = tracker.LastFinishReason == ChatFinishReason.Length;
                var endedWithUnexecutedTool = tracker.HasUnexecutedFunctionCalls;
                var hasPendingVisionObs = !managed.State.PendingVisualObservations.IsEmpty;
                var needsSummaryFallback = !linkedCts.IsCancellationRequested &&
                    (endedWithUnexecutedTool ||
                     truncatedByLength ||
                     hasPendingVisionObs ||
                     (hitMaxIterations && string.IsNullOrWhiteSpace(tracker.LastPassText)) ||
                     textBuilder.Length == 0);

                string? summaryFallbackError = null;
                if (needsSummaryFallback)
                {
                    summaryFallbackError = await RunFinalSummaryFallbackAsync(
                        managed,
                        selectedModel,
                        userMessageText,
                        textBuilder,
                        channel.Writer,
                        linkedCts.Token);
                }

                // 若主循环因未执行悬空 tool_calls 结束，底层 AgentSession 末尾残留未配对 assistant(tool_calls)；
                // 必须清理底层对话会话（保留当前流程草稿、参数变更与试跑记录），避免下一轮发往严格 OpenAI 网关必报 HTTP 400。
                if (endedWithUnexecutedTool)
                {
                    managed.ResetConversationSession(notifyNextTurn: true);
                }

                var newParamChanges = managed.State.ParameterChanges.Skip(beforeParamCount).ToList();
                var newRuns = managed.State.RunHistory.Skip(beforeRunCount).ToList();
                var hasFlowMutation = newParamChanges.Count > 0 ||
                                      managed.State.DraftBuildRevision > beforeDraftBuildRev ||
                                      managed.State.FlowMutationRevision > beforeFlowMutationRev;
                var shouldExportFlow = managed.State.CurrentFlow != null &&
                                       (hasFlowMutation || (newRuns.Count > 0 && managed.State.HasUnappliedDraft));

                var exportedFlow = shouldExportFlow
                    ? AgentV2FlowDtoMapper.ExportFlowForFrontend(managed.State)
                    : null;

                var effectiveParameters = managed.State.CurrentFlow != null
                    ? AgentV2FlowDraftBuilder.BuildEffectiveNonDefaultParameters(managed.State.CurrentFlow, managed.State)
                    : [];

                var lintWarnings = new List<string>();
                if (shouldExportFlow && managed.State.CurrentFlow != null)
                {
                    lintWarnings.AddRange(draftBuilder.CollectFlowLintWarnings(managed.State.CurrentFlow, managed.State.NodeIdToAlias));
                    lintWarnings.AddRange(AgentV2FlowDtoMapper.ValidateExportedFlow(managed.State.CurrentFlow, _operatorFactory, managed.State));
                    lintWarnings = lintWarnings.Distinct(StringComparer.Ordinal).ToList();
                }

                var (completionStatus, completionNotice) = EvaluateCompletionStatus(
                    tracker,
                    managed.State,
                    hitMaxIterations,
                    truncatedByLength,
                    endedWithUnexecutedTool,
                    summaryFallbackError);

                var commitId = exportedFlow != null ? Guid.NewGuid().ToString("N") : null;
                var nodeSampleBindings = shouldExportFlow
                    ? managed.State.GetActiveFlowNodeSampleBindings()
                    : new Dictionary<string, string>();
                channel.Writer.TryWrite(new AgentV2ProgressEvent("done", completionNotice ?? "完成", new
                {
                    sessionId = managed.State.SessionId,
                    projectId = managed.State.BoundProjectId,
                    model = selectedModel.Model,
                    commitId,
                    flow = exportedFlow,
                    nodeSampleBindings = nodeSampleBindings.Count > 0 ? nodeSampleBindings : null,
                    draftRevision = managed.State.DraftBuildRevision,
                    parameterChanges = newParamChanges,
                    effectiveParameters,
                    lintWarnings,
                    runCount = newRuns.Count,
                    assistantText = textBuilder.ToString(),
                    completionStatus,
                    completionNotice,
                    turnSequence,
                    toolIterationsUsed = tracker.ToolRoundCount,
                    maxToolIterations = tracker.MaxToolIterations
                }));
            }
            catch (OperationCanceledException)
            {
                if (rollbackSnapshot != null)
                {
                    var hadTurnMutation = managed.State.FlowMutationRevision != initialFlowMutationRev ||
                                          managed.State.DraftBuildRevision != initialDraftBuildRev ||
                                          (activeTracker != null && (activeTracker.ToolRoundCount > 0 || activeTracker.HasUnexecutedFunctionCalls));
                    managed.State.RestoreFlowRollbackSnapshot(rollbackSnapshot);
                    if (hadTurnMutation)
                    {
                        managed.ResetConversationSession();
                    }
                }
                channel.Writer.TryWrite(new AgentV2ProgressEvent("cancelled", "已停止当前生成，本轮未完成的流程改动已回滚。"));
            }
            catch (Exception ex)
            {
                if (rollbackSnapshot != null)
                {
                    var hadTurnMutation = managed.State.FlowMutationRevision != initialFlowMutationRev ||
                                          managed.State.DraftBuildRevision != initialDraftBuildRev ||
                                          (activeTracker != null && (activeTracker.ToolRoundCount > 0 || activeTracker.HasUnexecutedFunctionCalls));
                    managed.State.RestoreFlowRollbackSnapshot(rollbackSnapshot);
                    if (hadTurnMutation)
                    {
                        managed.ResetConversationSession();
                    }
                }
                channel.Writer.TryWrite(new AgentV2ProgressEvent("error", $"运行失败: {ex.Message}"));
            }
            finally
            {
                managed.State.ActiveProgressSink = null;
                // 先在 _ctsLock 保护下清空活动 CTS 引用，再 Dispose，确保并发 CancelActiveTurn 绝不撞上已释放 CTS
                managed.ClearActiveCts(linkedCts);
                managed.TurnLock.Release();
                channel.Writer.TryComplete();
                linkedCts.Dispose();
            }
        }, CancellationToken.None);

        try
        {
            while (true)
            {
                while (channel.Reader.TryRead(out var readyEv))
                {
                    yield return readyEv;
                }

                var waitTask = channel.Reader.WaitToReadAsync(requestAborted).AsTask();
                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
                var delayTask = Task.Delay(TimeSpan.FromSeconds(15), heartbeatCts.Token);
                var completed = await Task.WhenAny(waitTask, delayTask);
                if (completed == delayTask)
                {
                    await delayTask;
                    yield return new AgentV2ProgressEvent("heartbeat", string.Empty);
                    continue;
                }

                heartbeatCts.Cancel();
                if (!await waitTask)
                {
                    break;
                }
            }
        }
        finally
        {
            // 无论消费端因序列化异常、HTTP 写入异常还是客户端断开提前退出，都立刻取消后台任务并短暂等待释放 TurnLock
            if (!runTask.IsCompleted)
            {
                managed.CancelActiveTurn();
                try
                {
                    await runTask.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch
                {
                    // 已发出取消信号，后台任务结束时由其 finally 负责释放锁与 CTS
                }
            }
        }
    }

    internal static void EmitReasoningDeltas(IList<AIContent>? contents, Action<AgentV2ProgressEvent>? emit)
    {
        if (contents == null || contents.Count == 0 || emit == null)
        {
            return;
        }

        foreach (var content in contents)
        {
            if (content is TextReasoningContent reasoning && !string.IsNullOrEmpty(reasoning.Text))
            {
                emit(new AgentV2ProgressEvent("reasoning_delta", reasoning.Text));
            }
        }
    }

    private static void AppendTextDeltaWithBreak(
        string delta,
        StringBuilder textBuilder,
        ref bool hadNonTextEventSinceLastDelta,
        ChannelWriter<AgentV2ProgressEvent> writer)
    {
        if (hadNonTextEventSinceLastDelta && textBuilder.Length > 0)
        {
            hadNonTextEventSinceLastDelta = false;
            var endsWithNewline = textBuilder[^1] == '\n';
            var startsWithNewline = delta.StartsWith('\n');
            if (!endsWithNewline && !startsWithNewline)
            {
                const string sep = "\n\n";
                textBuilder.Append(sep);
                writer.TryWrite(new AgentV2ProgressEvent("text_delta", sep));
            }
        }

        textBuilder.Append(delta);
        writer.TryWrite(new AgentV2ProgressEvent("text_delta", delta));
    }

    private static async Task<string?> RunFinalSummaryFallbackAsync(
        ManagedAgentSession managed,
        AiModelConfig selectedModel,
        string userMessageText,
        StringBuilder textBuilder,
        ChannelWriter<AgentV2ProgressEvent> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            var summaryClient = AgentV2ChatClientFactory.CreateChatClient(
                selectedModel,
                managed.State,
                maxToolIterations: 1,
                enableFunctionInvocation: false);

            var summaryAgent = new ChatClientAgent(
                summaryClient,
                new ChatClientAgentOptions
                {
                    Name = "ClearVisionAgentV2Summary",
                    Description = "ClearVision 视觉调试无工具收口总结器",
                    ChatOptions = new ChatOptions
                    {
                        Instructions = VisionAgentV2Runner.DefaultSystemInstructions
                    }
                });

            var summaryPrompt = BuildFinalSummaryPrompt(managed.State, userMessageText, includeUserPromptContext: true);
            if (textBuilder.Length > 0 && textBuilder[^1] != '\n')
            {
                const string sep = "\n\n";
                textBuilder.Append(sep);
                writer.TryWrite(new AgentV2ProgressEvent("text_delta", sep));
            }

            // 始终使用一次性干净临时会话基于权威草稿与真实试跑摘要收口：
            // 1）避免向含悬空 tool_calls 的主会话追加 User 消息导致严格网关报 400；
            // 2）避免把“本轮工具调用已结束，禁止再调用工具”的系统收口指令写入共享 AgentSession，污染后续「继续调试」轮次。
            var targetSession = await summaryAgent.CreateSessionAsync(cancellationToken);
            var promptMsg = new AiChatMessage(ChatRole.User, [new TextContent(summaryPrompt)]);
            await foreach (var update in summaryAgent.RunStreamingAsync(promptMsg, targetSession, cancellationToken: cancellationToken))
            {
                EmitReasoningDeltas(update.Contents, ev => writer.TryWrite(ev));
                if (!string.IsNullOrEmpty(update.Text))
                {
                    textBuilder.Append(update.Text);
                    writer.TryWrite(new AgentV2ProgressEvent("text_delta", update.Text));
                }
            }

            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return $"收口总结补全失败（{ex.Message}）";
        }
    }

    private static string BuildFinalSummaryPrompt(AgentV2SessionState state, string userMessageText, bool includeUserPromptContext)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[系统收口指令：本轮工具调用已结束，禁止再调用或宣布后续工具操作。请基于下方当前实际生效的流程与最近一次真实试跑结果，立即向用户输出完整、诚实的最终四段式总结（【实测结果】【最终流程与生效参数】【鲁棒性压测与边界假设】【验证状态与说明】）：]");
        if (includeUserPromptContext && !string.IsNullOrWhiteSpace(userMessageText))
        {
            sb.AppendLine($"- 用户本轮目标：{userMessageText.Trim()}");
        }

        if (state.CurrentFlow != null)
        {
            var nodeDesc = string.Join(" -> ", state.CurrentFlow.GetExecutionOrder()
                .Select(op => $"{op.Name}({state.GetNodeAlias(op.Id)}:{op.Type})"));
            sb.AppendLine($"- 当前生效流程（v{state.DraftBuildRevision}）：{nodeDesc}");
            if (state.CurrentFlow.DecisionConfiguration?.FinalDecisionBinding is { } finalBinding &&
                finalBinding.SourceOperatorId != Guid.Empty)
            {
                sb.AppendLine($"- 最终判定绑定：{state.GetNodeAlias(finalBinding.SourceOperatorId)}.{finalBinding.SourceOutputName} ({finalBinding.Rule})");
            }

            var effectiveParams = AgentV2FlowDraftBuilder.BuildEffectiveNonDefaultParameters(state.CurrentFlow, state);
            if (effectiveParams.Count > 0)
            {
                var paramDesc = string.Join("；", effectiveParams.Take(20)
                    .Select(p => $"{p.NodeAlias}.{p.ParameterName}={p.Value}"));
                sb.AppendLine($"- 当前非默认生效参数：{paramDesc}");
            }

            sb.AppendLine($"- 当前是否存在修改后尚未试跑验证的改动：{(state.HasUnverifiedDraftChanges ? "是（未验证）" : "否（已试跑验证）")}");
        }
        else
        {
            sb.AppendLine("- 当前尚未生成流程草稿。");
        }

        var lastRun = state.RunHistory.LastOrDefault();
        if (lastRun != null)
        {
            sb.AppendLine($"- 最近一次沙盒试跑：#{lastRun.RunIndex}，状态={(lastRun.IsSuccess ? "成功" : "失败")}，耗时={lastRun.ExecutionTimeMs}ms{(string.IsNullOrWhiteSpace(lastRun.ErrorMessage) ? "" : $"，错误={lastRun.ErrorMessage}")}");
            foreach (var node in lastRun.Nodes.TakeLast(4))
            {
                if (node.Outputs.Count > 0)
                {
                    var outText = string.Join(", ", node.Outputs.Take(6).Select(kv => $"{kv.Key}={kv.Value}"));
                    sb.AppendLine($"  * {node.NodeName}({node.NodeAlias}): {outText}");
                }
            }
        }
        else
        {
            sb.AppendLine("- 尚未执行过沙盒试跑。");
        }

        return sb.ToString();
    }

    private static (string Status, string? Notice) EvaluateCompletionStatus(
        AgentV2TurnExecutionTracker tracker,
        AgentV2SessionState state,
        bool hitMaxIterations,
        bool truncatedByLength,
        bool endedWithUnexecutedTool,
        string? summaryFallbackError)
    {
        var extraErr = string.IsNullOrWhiteSpace(summaryFallbackError) ? string.Empty : $"；{summaryFallbackError}";

        if (hitMaxIterations)
        {
            var verifyHint = state.HasUnverifiedDraftChanges
                ? "当前草稿包含尚未复跑验证的改动，"
                : string.Empty;
            return (
                AgentV2CompletionStatus.MaxIterationsReached,
                $"已达本轮工具调试步数上限（{tracker.ToolRoundCount}/{tracker.MaxToolIterations} 步），{verifyHint}可点击「继续调试」在当前草稿基础上接着优化{extraErr}。");
        }

        if (truncatedByLength)
        {
            return (
                AgentV2CompletionStatus.IncompleteUnverified,
                $"模型响应达到输出长度上限，已自动补充当前实测总结；如需进一步优化可点击「继续调试」{extraErr}。");
        }

        if (endedWithUnexecutedTool)
        {
            return (
                AgentV2CompletionStatus.IncompleteUnverified,
                $"本轮存在未执行的尾部工具调用，已基于当前实际生效草稿补充收口总结，可点击「继续调试」继续执行{extraErr}。");
        }

        if (state.HasUnverifiedDraftChanges)
        {
            return (
                AgentV2CompletionStatus.IncompleteUnverified,
                $"当前流程草稿在最后一次修改后尚未通过完整沙盒试跑验证，建议点击「继续调试」完成试跑验证后再应用{extraErr}。");
        }

        if (!string.IsNullOrWhiteSpace(summaryFallbackError))
        {
            return (AgentV2CompletionStatus.IncompleteUnverified, summaryFallbackError);
        }

        return (AgentV2CompletionStatus.Completed, null);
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
            // 跨工程切换：清空上一工程对话记忆、试跑、调参、旧工程样本图与流程草稿，同时保留切工程后已为目标工程新上传的样本图
            managed.ResetConversationSession();
            state.ResetProjectScopedArtifacts(
                clearSamples: true,
                preserveProjectId: incomingProjectId,
                preserveIncomingProjectSamples: true);
            state.BoundProjectId = incomingProjectId;

            if (currentCanvasFlow.HasValue)
            {
                var loaded = AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(currentCanvasFlow, _operatorFactory, state);
                state.LastSyncedCanvasFlowHash = incomingHash;
                var opCount = loaded ? state.CurrentFlow?.Operators.Count ?? 0 : 0;
                emit(new AgentV2ProgressEvent(
                    "canvas_synced",
                    $"工程已切换，已载入当前工程画布流程（{opCount} 个算子）"));
                return $"[系统同步：当前已切换到新的工程上下文，画布共 {opCount} 个算子。请先调用 GetCurrentFlow 获取当前工程最新流程。]";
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
            // 若此前从未同步过画布且会话中存在未应用的 AI 草稿，前端附带的空画布占位对象不应清空未应用草稿
            if (!hadPriorSync && state.HasUnappliedDraft && IsEmptyCanvasFlow(currentCanvasFlow.Value))
            {
                state.LastSyncedCanvasFlowHash = incomingHash;
                return null;
            }

            var loaded = AgentV2FlowDtoMapper.TryLoadCanvasFlowIntoSession(currentCanvasFlow, _operatorFactory, state);
            state.LastSyncedCanvasFlowHash = incomingHash;
            state.ClearRunHistoryForCanvasSync();
            var opCount = loaded ? state.CurrentFlow?.Operators.Count ?? 0 : 0;

            emit(new AgentV2ProgressEvent(
                "canvas_synced",
                opCount > 0 ? $"已同步最新画布流程（{opCount} 个算子）" : "已同步画布状态（当前为空画布）"));

            if (hadPriorSync)
            {
                return $"[系统画布同步：用户画布流程已发生变化（当前共 {opCount} 个算子）。请务必先调用 GetCurrentFlow 读取最新算子、ID 和参数后再作答或调参，切勿依赖历史对话中的旧流程。]";
            }
        }

        return null;
    }

    private static bool IsEmptyCanvasFlow(JsonElement flowJson)
    {
        if (flowJson.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        foreach (var prop in flowJson.EnumerateObject())
        {
            if ((string.Equals(prop.Name, "operators", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(prop.Name, "nodes", StringComparison.OrdinalIgnoreCase)) &&
                prop.Value.ValueKind == JsonValueKind.Array)
            {
                return prop.Value.GetArrayLength() == 0;
            }
        }

        return true;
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
            var canonical = CanonicalizeJsonElement(obj);
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(bytes)[..16];
        }

        return null;
    }

    private static string CanonicalizeJsonElement(JsonElement element)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            WriteCanonicalJson(writer, element);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteCanonicalJson(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var prop in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonicalJson(writer, prop.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalJson(writer, item);
                }
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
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
        private string? _activeClientTurnId;
        private string? _boundModelFingerprint;
        private bool _pendingConversationResetNotice;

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

        public void ResetConversationSession(bool notifyNextTurn = false)
        {
            AgentSession = null;
            _pendingConversationResetNotice = notifyNextTurn;
            State.ClearRetainedTurnObservations();
            State.ClearPendingVisualObservations();
        }

        public bool ConsumeConversationResetNotice()
        {
            var pending = _pendingConversationResetNotice;
            _pendingConversationResetNotice = false;
            return pending;
        }

        public void SetActiveCts(CancellationTokenSource cts, string? clientTurnId = null)
        {
            lock (_ctsLock)
            {
                _activeCts = cts;
                _activeClientTurnId = string.IsNullOrWhiteSpace(clientTurnId) ? null : clientTurnId.Trim();
            }
        }

        public void ClearActiveCts(CancellationTokenSource cts)
        {
            lock (_ctsLock)
            {
                if (ReferenceEquals(_activeCts, cts))
                {
                    _activeCts = null;
                    _activeClientTurnId = null;
                }
            }
        }

        public bool CancelActiveTurn(string? expectedClientTurnId = null)
        {
            lock (_ctsLock)
            {
                if (_activeCts == null) return false;
                if (!string.IsNullOrWhiteSpace(expectedClientTurnId) &&
                    !string.Equals(_activeClientTurnId, expectedClientTurnId.Trim(), StringComparison.Ordinal))
                {
                    // 延迟到达的旧轮次取消请求不得误杀当前已启动的新轮次
                    return false;
                }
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

        public async Task<(ChatClientAgent Agent, bool ModelSwitched)> EnsureAgentAsync(
            AiModelConfig modelConfig,
            IOperatorFactory operatorFactory,
            IFlowExecutionService executionService,
            AgentV2FlowDraftBuilder draftBuilder,
            int maxToolIterations,
            AgentV2TurnExecutionTracker tracker,
            CancellationToken cancellationToken,
            AgentV2DeviceCatalogProvider? deviceCatalogProvider = null,
            IExecutionResourceProfileResolver? profileResolver = null,
            IEnumerable<IOperatorExecutor>? executors = null)
        {
            var fingerprint = $"{modelConfig.Id}|{modelConfig.Model}|{AiModelConfig.NormalizeProtocol(modelConfig.Protocol, modelConfig.Provider)}|{modelConfig.BaseUrl}|{AiModelConfig.NormalizeWireApi(modelConfig.WireApi)}";
            var modelSwitched = !string.IsNullOrEmpty(_boundModelFingerprint) &&
                                !string.Equals(_boundModelFingerprint, fingerprint, StringComparison.Ordinal);

            if (modelSwitched)
            {
                ResetConversationSession();
            }

            var chatClient = AgentV2ChatClientFactory.CreateChatClient(
                modelConfig,
                State,
                maxToolIterations,
                tracker: tracker);

            var sandboxRunner = new AgentV2SandboxRunner(executionService, profileResolver, executors);
            var tools = new AgentV2VisionTools(
                operatorFactory,
                draftBuilder,
                sandboxRunner,
                State,
                deviceCatalogProvider: deviceCatalogProvider);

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
            return (Agent, modelSwitched);
        }
    }
}
