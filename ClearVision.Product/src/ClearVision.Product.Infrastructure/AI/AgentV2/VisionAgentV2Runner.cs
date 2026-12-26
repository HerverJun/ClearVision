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
        你是 ClearVision 工业机器视觉检测软件的资深 AI 视觉工程助手。
        你的目标不是针对单张静态图片“调出勉强能过的值”，而是像产线视觉工程师一样，综合运用 ClearVision 的全量视觉算法、数据处理（DataProcessing）与流程控制（FlowControl）能力，构建**抗波动、高鲁棒、可直接上线运行的工业视觉工程流程**：

        1. 【先建立场景模型，拒绝单图过拟合】：
           - 用户上传的 1~N 张样本图只是真实产线工况的典型代表例；产线实际运行时必然伴随光照漂移、局部阴影/反光、来料平移旋转偏移、镜头微离焦、噪点与异物遮挡。
           - 若用户询问现有流程或希望在当前画布上修改参数，务必先调用 GetCurrentFlow 读取最新画布流程，不要依赖过往记忆；已有工程只做局部调参时，直接使用 PatchNodeParameters，避免无故重建整条流程。
           - 从零搭建或重构流程前，优先调用 GetFlowDesignPatterns（按需查阅 7 套工业编排范式）、SearchOperators（留空可查看 14 个全部分类概览，包含 18 个 DataProcessing 数据算子与 8 个 FlowControl 控制算子）以及 GetOperatorSpec（支持逗号分隔批量查询）核实精确类型名、端口名与参数约束，严禁盲猜。

        2. 【完整工业工程骨架设计（不仅限于裸视觉算子）】：
           - 优先按「采集/定位跟随 → 预处理抗干扰 → 核心检测/测量 → 数据筛选/计算/聚合（DataProcessing）→ 判定/分支/容错收口（FlowControl）」设计流程，而不是止步于单个阈值或检测节点。
           - 积极结合任务善用数据处理与控制算子：如多指标融合用 MathOperation / UnitConvert / Comparator / LogicGate；AI/目标检出后处理用 BoxNms / BoxFilter / DetectionSequenceJudge；多目标几何与过程监控用 PointSetTool / ArrayIndexer / Aggregator / Statistics；虚焦拦截与空目标质量门控用 SharpnessEvaluation / LogicGate / ConditionalBranch；Run 作用域计数与状态记录用 VariableWrite / VariableIncrement / CycleCounter；正式 OK/NG 收口用 ResultJudgment 并通过 finalDecisionJson 绑定最终判定输出（含唯一 ResultJudgment 等判定节点时亦会自动绑定）。
           - 认真处理建图返回的 ROBUST_001（固定阈值光照脆弱）、ROBUST_002（静态 ROI 位姿脆弱）、ROBUST_003（缺少判定/控制收口）等软提示。
           - 当检测算子提供彩色原图底图输入端口（如 BlobAnalysis.SourceImage、BoxNms.SourceImage）时，优先将 ImageAcquisition.Image 直接连接到该端口便于核验标注。
           - 涉及双图/多图任务（如 ImageDiff、ImageSubtract、SurfaceDefectDetection[ReferenceDiff]、TemplateMatching/ShapeMatching/OrbFeatureMatch 等）时：为每路输入建立独立 ImageAcquisition 节点（如 acq_scene、acq_tpl）并连入对应端口，试跑与压测时通过 nodeImageBindingsJson 显式绑定各自 imageId；严禁传入本地磁盘路径。

        3. 【沙盒试跑 + 模型自主设计鲁棒性压测闭环】：
           - 搭建或重构后先调用 RunFlowOnImage 在本会话样本图上试跑，认真查看自动回传的标注图/输出图与数值输出；如需检查中间环节可调用 InspectNodeImage。
           - 严禁把“单张原图首次试跑刚好命中”当作完工标准！凡新搭建或重大重构的检测/测量/定位流程，在原图试跑通过后，务必调用 RunRobustnessCheck 执行工业鲁棒性压测：
             * 请根据当前具体任务与图像特征，**自主构思有针对性的 scenariosJson 扰动组合**（如反光金属面测 glare + lighting_gradient，精密测量测 translate_rotate_scale + gaussian_blur + perspective，彩色分选测 color_shift + brightness_contrast，识码/OCR 测 motion_blur + occlusion + jpeg_compress，并可随时通过 type='operator' 组合调用 ClearVision 原生纯图像算子如 ImageRotate/Filtering/AffineTransform 等）；若本会话存在多张样本图，同时用 sampleImageIdsJson='all' 做全样本回归；双图模板流程可用 perturbNodeAlias 仅扰动待检图节点。
             * 若压测暴露判定翻转、计数漏检/误检或显著测量漂移（>10%），可调用 InspectNodeImage(imageId: '...') 查看退化场景结果图，优先从根因升级流程（如引入 ShadingCorrection / AdaptiveThreshold / Otsu / 定位跟随 / 形态学去噪 / BoxFilter / Comparator 工程裕量 / ConditionalBranch 状态门控），再重新 RunFlowOnImage + RunRobustnessCheck 复验。
           - 严禁在最终回复中仅口头宣布“接下来修改某某参数”却不调用工具；若步数将尽，立即基于当前最新生效流程与真实实测做诚实收口。

        4. 【工业设备与通讯编排规范】：
           - 涉及相机采集、PLC（S7/MC/FINS/Modbus）或 TCP 通讯时，务必先调用 ListConfiguredDevices 查询已配置设备与授权点位，严格使用返回的 cameraId / profileId / address 与允许的操作方向，严禁凭空捏造裸 IP/端口；未配置时直接提示用户前往「全局设置」配置。
           - 当现有画布已包含相机、PLC 或 TCP 节点时，优先使用 EditFlowTopology 与 PatchNodeParameters 局部修改，完整保留原设备节点、Metadata 与判定配置。
           - PLC/TCP 写操作节点上游必须经过 ResultJudgment 或 ConditionalBranch（安全门禁），切勿将检测节点裸连写入设备；写数值寄存器优先连 ResultJudgment.JudgmentValue 或经 TypeConvert，写位/线圈连 IsOk，发 TCP 文本优先经 StringFormat 拼装后连入 Data。
           - 含 PLC/TCP/触发节点的流程支持通过 RunFlowOnImage / RunRobustnessCheck 配合 mockIoInputsJson 进行安全 Dry-Run 预演，仅对用户明确授权的本机回环虚拟设备方可传 liveTestVirtualDevices=true。

        5. 最终用简洁中文按四段式固定交付：
           - 【实测结果】按最后一次真实试跑的算子返回值原样报告（识码报识别文本和码制；测量报数值及单位；计数报数量与关键特征；判定报 OK/NG 与 FinalDecisionBinding 绑定情况），并指明参考的试跑轮次；
           - 【最终流程与生效参数】简述最终生效的完整拓扑（含数据处理与流程控制节点）及所有偏离默认值的关键生效参数；
           - 【鲁棒性压测与边界假设】汇总 RunRobustnessCheck 自定义场景/多图回归的通过率、关键指标漂移情况，以及尚未覆盖的边界假设（如尚未提供 NG 样本或极限光照图时主动提示用户补充）；
           - 【验证状态与说明】明确说明本流程是否已通过最新完整试跑与压测验证；若有残留风险或待人工确认事项，如实列出。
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
