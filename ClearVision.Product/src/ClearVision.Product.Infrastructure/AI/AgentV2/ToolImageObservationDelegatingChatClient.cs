using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;
using OpenCvSharp;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 跟踪单轮 Agent 请求中工具调用循环的真实状态，用于检测迭代触顶、长度截断与未执行悬空工具调用。
/// </summary>
public sealed class AgentV2TurnExecutionTracker
{
    public AgentV2TurnExecutionTracker(int maxToolIterations)
    {
        MaxToolIterations = Math.Max(1, maxToolIterations);
    }

    public int MaxToolIterations { get; }

    public int ModelCallCount { get; private set; }

    public int ToolRoundCount { get; private set; }

    public bool HitToolsStrippedFinalPass { get; private set; }

    public bool HasUnexecutedFunctionCalls { get; private set; }

    public ChatFinishReason? LastFinishReason { get; private set; }

    public string LastPassText { get; private set; } = string.Empty;

    internal void BeginModelCall(bool hasTools)
    {
        ModelCallCount++;
        // 若进入新一次模型调用且上一轮发出了工具调用，说明上一轮工具调用已真实执行完毕
        if (HasUnexecutedFunctionCalls)
        {
            ToolRoundCount++;
        }
        HasUnexecutedFunctionCalls = false;
        LastFinishReason = null;
        LastPassText = string.Empty;
        if (!hasTools && ToolRoundCount >= MaxToolIterations)
        {
            HitToolsStrippedFinalPass = true;
        }
    }

    internal void CompleteModelCall(bool emittedFunctionCalls, ChatFinishReason? finishReason, string passText)
    {
        LastFinishReason = finishReason;
        LastPassText = passText;
        if (emittedFunctionCalls)
        {
            HasUnexecutedFunctionCalls = true;
        }
    }
}

/// <summary>
/// 挂在 FunctionInvokingChatClient 内侧的多模态图像观察与迭代追踪中间件：
/// 1. 保持 tool 响应为纯文本 JSON，并在工具产出结果图后紧跟 tool 消息补发 User 多模态观察消息（不原地篡改上游 messages 列表）；
/// 2. 对早期轮次的历史沙盒观察图启用滑动窗口降级，避免多轮试跑撑爆上下文或干扰模型看图；
/// 3. 跟踪工具迭代步数、FinishReason 与未执行悬空 FunctionCallContent，并在触顶剥离 Tools 时自动附带收口指令。
/// </summary>
public sealed class ToolImageObservationDelegatingChatClient : DelegatingChatClient
{
    private const int MaxEdgePixels = 1024;
    private const int JpegQuality = 88;
    private const int MaxRetainedToolObservationImages = 2;
    private const string ToolObservationPrefix = "以下是刚刚工具在沙盒中执行流程后生成的真实图像";
    private const string ArchivedImagePlaceholder = "[早期试跑结果图已归档为摘要，仅保留最新视觉观察图以节省上下文]";

    private readonly AgentV2SessionState _sessionState;
    private readonly Action<AgentV2ProgressEvent>? _onProgress;
    private readonly AgentV2TurnExecutionTracker? _tracker;

    public ToolImageObservationDelegatingChatClient(
        IChatClient innerClient,
        AgentV2SessionState sessionState,
        Action<AgentV2ProgressEvent>? onProgress = null,
        AgentV2TurnExecutionTracker? tracker = null)
        : base(innerClient)
    {
        _sessionState = sessionState;
        _onProgress = onProgress;
        _tracker = tracker;
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<AiChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var hasTools = options?.Tools is { Count: > 0 };
        _tracker?.BeginModelCall(hasTools);
        var enriched = PrepareMessagesForModelCall(messages, hasTools);
        var response = await base.GetResponseAsync(enriched, options, cancellationToken);
        var emittedCalls = response.Messages.Any(m => m.Contents.OfType<FunctionCallContent>().Any());
        _tracker?.CompleteModelCall(emittedCalls, response.FinishReason, response.Text ?? string.Empty);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<AiChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var hasTools = options?.Tools is { Count: > 0 };
        _tracker?.BeginModelCall(hasTools);
        var enriched = PrepareMessagesForModelCall(messages, hasTools);

        var emittedCalls = false;
        ChatFinishReason? finishReason = null;
        var passText = new StringBuilder();

        await foreach (var update in base.GetStreamingResponseAsync(enriched, options, cancellationToken))
        {
            if (!string.IsNullOrEmpty(update.Text))
            {
                passText.Append(update.Text);
            }

            if (update.Contents.OfType<FunctionCallContent>().Any())
            {
                emittedCalls = true;
            }

            if (update.FinishReason.HasValue)
            {
                finishReason = update.FinishReason;
            }

            yield return update;
        }

        _tracker?.CompleteModelCall(emittedCalls, finishReason, passText.ToString());
    }

    private IList<AiChatMessage> PrepareMessagesForModelCall(IEnumerable<AiChatMessage> messages, bool hasTools)
    {
        // 始终复制新列表，严禁原地篡改 FunctionInvokingChatClient 内部消息集合
        var list = new List<AiChatMessage>(messages);

        // 先对历史上已存在对话中的工具观察图应用滑动窗口，保留原样本图和最近 N 条沙盒结果图
        PruneOlderToolObservationImages(list);

        // 先将新产出的沙盒图出队编码并加入本轮保留观察缓存（仅首次出队时 emit vision_image_sent），
        // 再把保留缓存按最近 2 张滑动窗口合并进本次请求（不原地篡改上游 messages 列表，且跨非图像工具调用不丢失）
        DrainPendingObservationsIntoCache();
        var observationContents = BuildRetainedVisualObservationContents();

        // 若已触发迭代上限导致框架剥离 Tools，附带明确收口指令，防止模型继续输出“我再去改参试跑”后截断
        if (_tracker != null && !hasTools && _tracker.HitToolsStrippedFinalPass)
        {
            observationContents.Add(new TextContent(
                "[系统收口指令：本轮工具调试次数已达上限，当前已禁止继续调用工具。请不要再宣布“我将修改参数或再次试跑”，请立即基于当前实际生效的流程与最近一次真实试跑结果，用简洁中文如实汇报：1）实测结果数值；2）当前生效算子与关键参数；3）尚未完成或需人工确认之处。]"));
        }
        else if (_tracker != null && hasTools)
        {
            var remaining = _tracker.MaxToolIterations - _tracker.ToolRoundCount;
            if (remaining is > 0 and <= 2)
            {
                observationContents.Add(new TextContent(
                    $"[系统提示：本轮工具调用额度仅剩余 {remaining} 步，请尽快完成最终验证并向用户输出完整结论。]"));
            }
        }

        if (observationContents.Count > 0)
        {
            // 若末条消息已是 User（如无工具收口总结），将观察内容合并至其副本，避免连续两条 User 消息被严格网关拒绝
            if (list.Count > 0 && list[^1].Role == ChatRole.User)
            {
                var merged = new List<AIContent>(list[^1].Contents);
                merged.AddRange(observationContents);
                list[^1] = new AiChatMessage(ChatRole.User, merged);
            }
            else
            {
                list.Add(new AiChatMessage(ChatRole.User, observationContents));
            }
        }

        return list;
    }

    private void DrainPendingObservationsIntoCache()
    {
        if (_sessionState.PendingVisualObservations.IsEmpty)
        {
            return;
        }

        while (_sessionState.PendingVisualObservations.TryDequeue(out var artifact))
        {
            if (!File.Exists(artifact.FilePath))
            {
                continue;
            }

            var jpegBytes = EncodeForVisionModel(artifact.FilePath, out var encodedWidth, out var encodedHeight);
            if (jpegBytes == null || jpegBytes.Length == 0)
            {
                continue;
            }

            var roleText = artifact.Role switch
            {
                AgentV2ImageRole.Input => "input（节点输入图）",
                AgentV2ImageRole.ActualOutput => "actual_output（纯算法输出图）",
                AgentV2ImageRole.RenderedOverlay => "rendered_overlay（可视化标注叠加图）",
                _ => artifact.Role.ToString()
            };

            _sessionState.AddRetainedTurnObservation(new AgentV2RetainedVisualObservation(
                artifact,
                roleText,
                jpegBytes,
                encodedWidth,
                encodedHeight));

            _sessionState.RecordDeliveredImage(artifact);
            var ev = new AgentV2ProgressEvent(
                "vision_image_sent",
                $"已向视觉模型发送结果图: [{roleText}] {artifact.NodeName} ({Path.GetFileName(artifact.FilePath)})",
                artifact);
            _onProgress?.Invoke(ev);
            _sessionState.EmitProgress(ev);
        }
    }

    private List<AIContent> BuildRetainedVisualObservationContents()
    {
        var contents = new List<AIContent>();
        var retained = _sessionState.GetRetainedTurnObservationsSnapshot();
        if (retained.Count == 0)
        {
            return contents;
        }

        contents.Add(new TextContent(
            $"{ToolObservationPrefix}，请仔细观察图中的目标、标注框/轮廓及可能存在的误检或漏检，再决定下一步是修改参数重跑还是结束回答："));

        var keepStart = Math.Max(0, retained.Count - MaxRetainedToolObservationImages);
        for (var i = 0; i < retained.Count; i++)
        {
            var entry = retained[i];
            var artifact = entry.Artifact;
            var metaLine = $"[图像 role={entry.RoleText} | run=#{artifact.RunIndex} | node={artifact.NodeName}({artifact.NodeAlias}, {artifact.OperatorType}) | key={artifact.SourceKey} | size={artifact.Width}x{artifact.Height} -> sent={entry.EncodedWidth}x{entry.EncodedHeight} | 说明={artifact.Note}]";
            contents.Add(new TextContent(metaLine));
            if (i < keepStart)
            {
                contents.Add(new TextContent(ArchivedImagePlaceholder));
            }
            else
            {
                contents.Add(new DataContent(entry.JpegBytes, "image/jpeg"));
            }
        }

        return contents;
    }

    private static void PruneOlderToolObservationImages(List<AiChatMessage> list)
    {
        var toolObservationIndices = new List<int>();
        for (var i = 0; i < list.Count; i++)
        {
            var msg = list[i];
            if (msg.Role != ChatRole.User || msg.Contents.Count == 0)
            {
                continue;
            }

            var hasBinary = msg.Contents.OfType<DataContent>().Any();
            var isToolObservation = msg.Contents.OfType<TextContent>()
                .Any(t => t.Text?.Contains(ToolObservationPrefix, StringComparison.Ordinal) == true);
            if (hasBinary && isToolObservation)
            {
                toolObservationIndices.Add(i);
            }
        }

        var pruneCount = toolObservationIndices.Count - MaxRetainedToolObservationImages;
        for (var i = 0; i < pruneCount; i++)
        {
            var msgIdx = toolObservationIndices[i];
            var oldMsg = list[msgIdx];
            var prunedContents = new List<AIContent>();
            foreach (var content in oldMsg.Contents)
            {
                if (content is DataContent)
                {
                    prunedContents.Add(new TextContent(ArchivedImagePlaceholder));
                }
                else
                {
                    prunedContents.Add(content);
                }
            }

            list[msgIdx] = new AiChatMessage(oldMsg.Role, prunedContents);
        }
    }

    public static byte[]? EncodeForVisionModel(string imagePath, out int outWidth, out int outHeight)
    {
        outWidth = 0;
        outHeight = 0;
        if (!File.Exists(imagePath))
        {
            return null;
        }

        using var mat = Cv2.ImRead(imagePath, ImreadModes.Color);
        if (mat.Empty())
        {
            return null;
        }

        Mat target = mat;
        Mat? resized = null;
        try
        {
            var maxSide = Math.Max(mat.Width, mat.Height);
            if (maxSide > MaxEdgePixels)
            {
                var scale = (double)MaxEdgePixels / maxSide;
                resized = new Mat();
                Cv2.Resize(mat, resized, new Size((int)Math.Round(mat.Width * scale), (int)Math.Round(mat.Height * scale)), 0, 0, InterpolationFlags.Area);
                target = resized;
            }

            outWidth = target.Width;
            outHeight = target.Height;
            Cv2.ImEncode(".jpg", target, out var bytes, new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, JpegQuality) });
            return bytes;
        }
        finally
        {
            resized?.Dispose();
        }
    }
}
