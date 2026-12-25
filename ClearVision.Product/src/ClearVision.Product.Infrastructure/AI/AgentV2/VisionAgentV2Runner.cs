using System.Text;
using ClearVision.Product.Core.Operators;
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

        1. 先根据用户的检测目标观察样本图，关注与任务相关的特征；若用户询问现有流程或希望在当前画布上修改参数，务必先调用 GetCurrentFlow 读取最新画布流程，不要依赖过往记忆。
        2. 已有工程只做局部调参时，直接使用 PatchNodeParameters 修改指定节点的参数，不要无故调用 SetFlowDraft 重建整条流程，以保留工程原有的判定配置、节点元数据和节点/连线 ID。
        3. 需要从零搭建或重构流程前，先调用 SearchOperators 和 GetOperatorSpec 核实算子的精确类型名、端口名、参数名与参数依赖规则（不要盲猜；GetOperatorSpec 支持逗号分隔一次批量查询多个算子以节省步数），再调用 SetFlowDraft 搭建清晰简洁的纯图像检测流程（建议以 ImageAcquisition 作为输入起点）。注意：
           - 当检测算子提供彩色原图底图输入端口（例如 BlobAnalysis.SourceImage）时，优先将 ImageAcquisition.Image 直接连接到该端口，使标注框直接叠加在彩色原图上，便于看图核验效果。
           - 若因架构调整必须重新调用 SetFlowDraft，务必把之前已经验证有效的关键参数一并写进节点 parameters，或随后用 PatchNodeParameters 补齐，切勿以为重建会自动继承旧调参。
           - 初次搭建请尽量使用算子合理默认值或保守初始参数，然后立即调用 RunFlowOnImage 在本会话样本图上试跑，通过真实结果与标注图来驱动调参。
           - 涉及双图或多图任务（如两张图片对比 ImageDiff、图像相减 ImageSubtract、表面参考图差分 SurfaceDefectDetection[Method=ReferenceDiff]、模板/特征匹配 TemplateMatching/ShapeMatching/OrbFeatureMatch 等）时：为每路输入分别搭建独立的 ImageAcquisition 节点（例如 acq_base、acq_compare 或 acq_scene、acq_template）并连入下游算子的对应图像端口；调用 RunFlowOnImage 时务必通过 nodeImageBindingsJson（例如 {"acq_base":"<imageId1>","acq_compare":"<imageId2>"}）为每个采集节点分别绑定本会话已上传的 imageId。
           - RunFlowOnImage 仅接受本会话已选图片的 imageId（单图传 sampleImageId，多图传 nodeImageBindingsJson），切勿传入本地磁盘路径。
           - 若连线、参数或静态检查报错，根据返回错误信息自行修复后重跑。
        4. 调用 RunFlowOnImage 后，系统会把最新结果图（rendered_overlay 或 actual_output）直接发给你查看。请务必认真看图：
           - 结合算子的结构化输出和结果图，核对结果是否满足用户目标；首次试跑已满足目标即可交付。
           - 如果发现影响任务的误检、漏检或结果异常，指出可观察到的问题，调整相关参数或流程后再次调用 RunFlowOnImage 复验。
           - 严禁在最终回复中仅口头宣布“我接下来修改某某参数再试跑”却不调用工具；如需调整必须直接执行工具调用并复验，若步数将尽则直接基于当前最新生效流程与实测结果做诚实收口汇报。
        5. 【工业设备与通讯编排规范】：
           - 涉及相机采集、PLC（S7/MC/FINS/Modbus）或 TCP 通讯时，务必先调用 ListConfiguredDevices 查询已配置设备与授权点位，严格使用返回的 cameraId / profileId / address 与允许的操作方向，严禁凭空捏造或填写裸 IP/端口；若所需设备或点位未配置，直接告知用户先前往「全局设置」配置后再继续。
           - 当现有画布已包含相机、PLC 或 TCP 节点时，调整或替换中间视觉算法应优先使用 EditFlowTopology 与 PatchNodeParameters 局部修改，保留原有头尾设备节点与判定配置，不要无故调用 SetFlowDraft 推倒重来。
           - PLC/TCP 写操作节点上游必须经过 ResultJudgment 或 ConditionalBranch（安全门禁），切勿将检测节点裸连写入设备；写数值寄存器（Word/Int16/Int32/Float）优先连 ResultJudgment.JudgmentValue 或经 TypeConvert，写位/线圈（Bit/Bool）连 IsOk，发 TCP 文本优先经 StringFormat 拼装后连入 Data。
           - 含 PLC/TCP/触发节点的流程同样支持直接调用 RunFlowOnImage 进行安全的协议级 Dry-Run 通讯预演；可用 mockIoInputsJson 为前置读/触发节点注入模拟值，仅对用户已明确配置允许沙盒虚拟联调的本机回环虚拟设备方可传 liveTestVirtualDevices=true。
        6. 最终用简洁中文按三段式固定交付：
           - 【实测结果】按最后一次真实试跑的算子返回值原样报告（识码报识别文本和码制，空结果说明未识别；测量报数值及单位；计数报实际数量与关键位置/尺寸），并指明参考的试跑轮次与节点图像；
           - 【最终流程与生效参数】简述最终生效的算子拓扑及所有偏离默认值的关键生效参数（只列当前草稿里真实生效的值，不列已被重建覆盖的旧值）；
           - 【验证状态与说明】明确说明本流程是否已通过最新试跑验证；若仍有误检/漏检或待人工确认事项，如实列出。
        """;

    private readonly IOperatorFactory _operatorFactory;
    private readonly IFlowExecutionService _executionService;
    private readonly AgentV2DeviceCatalogProvider? _deviceCatalogProvider;
    private readonly IExecutionResourceProfileResolver? _profileResolver;
    private readonly IEnumerable<IOperatorExecutor>? _executors;

    internal AgentV2DeviceCatalogProvider? DeviceCatalogProvider => _deviceCatalogProvider;

    public VisionAgentV2Runner(
        IOperatorFactory operatorFactory,
        IFlowExecutionService executionService,
        AgentV2DeviceCatalogProvider? deviceCatalogProvider = null,
        IExecutionResourceProfileResolver? profileResolver = null,
        IEnumerable<IOperatorExecutor>? executors = null)
    {
        _operatorFactory = operatorFactory;
        _executionService = executionService;
        _deviceCatalogProvider = deviceCatalogProvider;
        _profileResolver = profileResolver;
        _executors = executors;
    }

    public async Task<AgentV2RunSummary> RunAsync(
        AiModelConfig modelConfig,
        AgentV2SessionState sessionState,
        string userPrompt,
        string? inputImagePath = null,
        int maxToolIterations = AgentV2ChatClientFactory.DefaultMaxToolIterations,
        Action<AgentV2ProgressEvent>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var chatClient = AgentV2ChatClientFactory.CreateChatClient(
            modelConfig,
            sessionState,
            maxToolIterations,
            onProgress);

        Func<string, (bool Valid, string? Error)>? validateCameraBinding = _deviceCatalogProvider != null
            ? _deviceCatalogProvider.ValidateCameraBinding
            : null;
        var draftBuilder = new AgentV2FlowDraftBuilder(
            _operatorFactory,
            _executors,
            validateCameraBinding: validateCameraBinding);
        var sandboxRunner = new AgentV2SandboxRunner(_executionService, _profileResolver, _executors);
        var tools = new AgentV2VisionTools(
            _operatorFactory,
            draftBuilder,
            sandboxRunner,
            sessionState,
            onProgress,
            deviceCatalogProvider: _deviceCatalogProvider);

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
            AgentV2SessionManager.EmitReasoningDeltas(update.Contents, onProgress);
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
