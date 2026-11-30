using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using OpenCvSharp;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 挂在 FunctionInvokingChatClient 内侧的极薄多模态图像观察中间件：
/// 保持 tool 响应为纯文本 JSON（避免 OpenAI Chat Completions / 中转站对 role=tool 内嵌图片报 400），
/// 并在工具产出结果图后，紧跟 tool 消息自动补发一条带明确角色标签的 User 多模态观察消息。
/// </summary>
public sealed class ToolImageObservationDelegatingChatClient : DelegatingChatClient
{
    private const int MaxEdgePixels = 1024;
    private const int JpegQuality = 88;

    private readonly AgentV2SessionState _sessionState;
    private readonly Action<AgentV2ProgressEvent>? _onProgress;

    public ToolImageObservationDelegatingChatClient(
        IChatClient innerClient,
        AgentV2SessionState sessionState,
        Action<AgentV2ProgressEvent>? onProgress = null)
        : base(innerClient)
    {
        _sessionState = sessionState;
        _onProgress = onProgress;
    }

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<AiChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var enriched = InjectPendingVisualObservations(messages);
        return base.GetResponseAsync(enriched, options, cancellationToken);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<AiChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var enriched = InjectPendingVisualObservations(messages);
        await foreach (var update in base.GetStreamingResponseAsync(enriched, options, cancellationToken))
        {
            yield return update;
        }
    }

    private IList<AiChatMessage> InjectPendingVisualObservations(IEnumerable<AiChatMessage> messages)
    {
        var list = messages as List<AiChatMessage> ?? messages.ToList();
        if (_sessionState.PendingVisualObservations.IsEmpty)
        {
            return list;
        }

        var pending = new List<AgentV2ImageArtifact>();
        while (_sessionState.PendingVisualObservations.TryDequeue(out var artifact))
        {
            if (File.Exists(artifact.FilePath))
            {
                pending.Add(artifact);
            }
        }

        if (pending.Count == 0)
        {
            return list;
        }

        var contents = new List<AIContent>
        {
            new TextContent(
                "以下是刚刚工具在沙盒中执行流程后生成的真实图像，请仔细观察图中的目标、标注框/轮廓及可能存在的误检或漏检，再决定下一步是修改参数重跑还是结束回答：")
        };

        foreach (var artifact in pending)
        {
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

            contents.Add(new TextContent(
                $"[图像 role={roleText} | run=#{artifact.RunIndex} | node={artifact.NodeName}({artifact.NodeAlias}, {artifact.OperatorType}) | key={artifact.SourceKey} | size={artifact.Width}x{artifact.Height} -> sent={encodedWidth}x{encodedHeight} | 说明={artifact.Note}]"));
            contents.Add(new DataContent(jpegBytes, "image/jpeg"));

            _sessionState.RecordDeliveredImage(artifact);
            var ev = new AgentV2ProgressEvent(
                "vision_image_sent",
                $"已向视觉模型发送结果图: [{roleText}] {artifact.NodeName} ({Path.GetFileName(artifact.FilePath)})",
                artifact);
            _onProgress?.Invoke(ev);
            _sessionState.EmitProgress(ev);
        }

        if (contents.Count > 1)
        {
            list.Add(new AiChatMessage(ChatRole.User, contents));
        }

        return list;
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
