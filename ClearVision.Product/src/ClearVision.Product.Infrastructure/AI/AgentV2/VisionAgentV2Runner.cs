using System.Text;
using ClearVision.Product.Core.Services;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 阶段 1 最小闭环运行器：真正复用 Microsoft.Agents.AI.ChatClientAgent + AgentSession
/// 与 Microsoft.Extensions.AI 自动工具循环，实现“看图 -> 选算子 -> 建图 -> 跑样本 -> 看标注图调参”。
/// </summary>
public sealed class VisionAgentV2Runner
{
    public const string DefaultSystemInstructions = """
        你是 ClearVision 工业机器视觉检测软件的 AI 视觉工程助手。
        你的工作不是空谈方案，而是像资深视觉工程师一样动手调试出真实可用的视觉流程：

        1. 先根据用户的检测目标观察样本图，关注与任务相关的特征；若用户询问现有流程或希望在当前画布上修改参数，务必先调用 get_current_flow 读取最新画布流程，不要依赖过往记忆。
        2. 已有工程只做局部调参时，直接使用 patch_node_parameters 修改指定节点的参数，不要无故调用 set_flow_draft 重建整条流程，以保留工程原有的判定配置、节点元数据和节点/连线 ID。
        3. 需要从零搭建或重构流程前，先调用 search_operators 和 get_operator_spec 核实算子的精确类型名、端口名和参数名（不要盲猜），再调用 set_flow_draft 搭建清晰简洁的纯图像检测流程（建议以 ImageAcquisition 作为输入起点）。注意：
           - 初次搭建请尽量使用算子合理默认值或保守初始参数，然后立即调用 run_flow_on_image 在本会话样本图上试跑，通过真实结果与标注图来驱动调参。
           - run_flow_on_image 仅接受本会话已选图片的 sampleImageId（留空则使用默认已选样本图），切勿传入本地磁盘路径。
           - 若连线或参数报错，根据返回错误信息自行修复后重跑。
        4. 调用 run_flow_on_image 后，系统会把最新结果图（rendered_overlay 或 actual_output）直接发给你查看。请务必认真看图：
           - 结合算子的结构化输出和结果图，核对结果是否满足用户目标；首次试跑已满足目标即可交付。
           - 如果发现影响任务的误检、漏检或结果异常，指出可观察到的问题，调整相关参数或流程后再次调用 run_flow_on_image 复验。
        5. 最终用简洁中文先报告用户要求的实测结果。识码时按算子返回值原样报告识别文本和码制，空结果就说明未识别；测量时报告测量值及已知单位；计数时报告实际数量。随后简述采用的算子及连接关系。发生过调参时再说明参数变化与对应的复验结果。
           - 面板会展示工具生成的结果图。提及图片时用试跑轮次和节点名称指明对应图片。
        """;

    private readonly IOperatorFactory _operatorFactory;
    private readonly IFlowExecutionService _executionService;

    public VisionAgentV2Runner(
        IOperatorFactory operatorFactory,
        IFlowExecutionService executionService)
    {
        _operatorFactory = operatorFactory;
        _executionService = executionService;
    }

    public async Task<AgentV2RunSummary> RunAsync(
        AiModelConfig modelConfig,
        AgentV2SessionState sessionState,
        string userPrompt,
        string? inputImagePath = null,
        int maxToolIterations = 12,
        Action<AgentV2ProgressEvent>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var chatClient = AgentV2ChatClientFactory.CreateChatClient(
            modelConfig,
            sessionState,
            maxToolIterations,
            onProgress);

        var draftBuilder = new AgentV2FlowDraftBuilder(_operatorFactory);
        var sandboxRunner = new AgentV2SandboxRunner(_executionService);
        var tools = new AgentV2VisionTools(
            _operatorFactory,
            draftBuilder,
            sandboxRunner,
            sessionState,
            onProgress);

        var agent = new ChatClientAgent(
            chatClient,
            new ChatClientAgentOptions
            {
                Name = "ClearVisionAgentV2",
                Description = "ClearVision 多模态视觉工程调试 Agent",
                ChatOptions = new ChatOptions
                {
                    Instructions = DefaultSystemInstructions,
                    Tools = tools.CreateAITools()
                }
            });

        var session = await agent.CreateSessionAsync(cancellationToken);

        var messageContents = new List<AIContent>
        {
            new TextContent(userPrompt)
        };

        AgentV2ImageArtifact? sampleArtifact = null;
        if (!string.IsNullOrWhiteSpace(inputImagePath) && File.Exists(inputImagePath))
        {
            sampleArtifact = sessionState.RegisterSampleImageFromFile(inputImagePath);
        }
        else if (sessionState.TryResolveSessionSampleImage(null, out var existingSample, out _))
        {
            sampleArtifact = existingSample;
        }

        if (sampleArtifact != null && File.Exists(sampleArtifact.FilePath))
        {
            var encoded = ToolImageObservationDelegatingChatClient.EncodeForVisionModel(sampleArtifact.FilePath, out var w, out var h);
            if (encoded is { Length: > 0 })
            {
                messageContents.Add(new TextContent($"[用户上传样本原图 role=input | imageId={sampleArtifact.ImageId} | file={sampleArtifact.NodeName} | size={w}x{h}]"));
                messageContents.Add(new DataContent(encoded, "image/jpeg"));
                onProgress?.Invoke(new AgentV2ProgressEvent(
                    "user_image_attached",
                    $"已附带用户样本原图给视觉模型: {sampleArtifact.NodeName} ({w}x{h}) [imageId={sampleArtifact.ImageId}]"));
            }
        }

        var userMessage = new AiChatMessage(ChatRole.User, messageContents);
        var textBuilder = new StringBuilder();

        await foreach (var update in agent.RunStreamingAsync(userMessage, session, cancellationToken: cancellationToken))
        {
            if (!string.IsNullOrEmpty(update.Text))
            {
                textBuilder.Append(update.Text);
                onProgress?.Invoke(new AgentV2ProgressEvent("text_delta", update.Text));
            }
        }

        return new AgentV2RunSummary(
            textBuilder.ToString(),
            sessionState.CurrentFlow,
            sessionState.RunHistory.ToList(),
            sessionState.ParameterChanges.ToList(),
            sessionState.DeliveredVisualObservations.ToList());
    }
}

public sealed record AgentV2RunSummary(
    string FinalAssistantText,
    ClearVision.Product.Core.Entities.OperatorFlow? FinalFlow,
    IReadOnlyList<AgentV2SandboxRunRecord> RunHistory,
    IReadOnlyList<AgentV2ParameterChange> ParameterChanges,
    IReadOnlyList<AgentV2ImageArtifact> DeliveredVisualObservations);
