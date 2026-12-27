using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 单个扰动步骤定义：既支持 ClearVision 原生纯图像算子（type="operator"），也支持 13 种物理退化原语。
/// </summary>
public sealed record AgentV2PerturbationStep(
    string Type,
    string? OperatorType,
    IReadOnlyDictionary<string, JsonElement> Params);

/// <summary>
/// 一组可串联多步扰动的压力测试场景。
/// </summary>
public sealed record AgentV2PerturbationScenario(
    string Name,
    string Description,
    IReadOnlyList<AgentV2PerturbationStep> Steps);

public sealed record AgentV2RobustnessCaseResult(
    string Name,
    string Description,
    string Mode,
    string[] AppliedSteps,
    bool ExecutionSuccess,
    string Status,
    bool? DecisionConsistent,
    long? CountDelta,
    bool? TextMatched,
    double? MaxRelativeDriftPct,
    Dictionary<string, object?> KeyOutputs,
    string DiffSummary,
    string? ErrorMessage,
    string? PerturbedInputImageId,
    string? OutputImageId);

public sealed record AgentV2RobustnessReport(
    bool Success,
    string? Error,
    string OverallVerdict,
    string PassRate,
    bool UsedDefaultBaselineScenarios,
    string EvaluationNodeAlias,
    string EvaluationNodeType,
    string? PerturbedAcquisitionAlias,
    Dictionary<string, object?> BaselineKeyOutputs,
    IReadOnlyList<AgentV2RobustnessCaseResult> Cases,
    IReadOnlyList<string> Diagnostics,
    string? Hint);

/// <summary>
/// 模型主导的可编程鲁棒性压力测试引擎：
/// 1. 解析并安全校验模型自主编排的扰动场景（支持 ClearVision 原生纯图像算子 + 13 种物理退化原语任意串联）；
/// 2. 支持多图会话样本批量回归与双图/模板流程的定向单节点扰动；
/// 3. 计算确定性的判定翻转/计数变化/测量漂移指标并生成客观诊断，不污染正常 RunHistory 与应用绑定。
/// </summary>
public sealed class AgentV2RobustnessEngine
{
    public const int MaxScenariosPerRun = 8;
    public const int MaxStepsPerScenario = 5;
    private const double RelativeDriftWarningThresholdPct = 10.0;

    private static readonly HashSet<OperatorType> DecisionNodeTypes =
    [
        OperatorType.ResultJudgment,
        OperatorType.DualModalVoting,
        OperatorType.DetectionSequenceJudge,
        OperatorType.GeometricTolerance,
        OperatorType.Comparator,
        OperatorType.LogicGate
    ];

    private static readonly string[] DecisionKeys =
    [
        "IsOk", "JudgmentResult", "IsAnomaly", "IsMatch", "IsMatched",
        "Accepted", "IsSharp", "IsCapable", "ConditionResult", "Result",
        "HueValid", "Found", "HasIntersection", "VerificationPassed", "IsSuccess",
        "TopClassLabel"
    ];

    private static readonly string[] CountKeys =
    [
        "BlobCount", "DefectCount", "MatchCount", "ObjectCount",
        "ContourCount", "CircleCount", "LineCount", "CodeCount", "PairCount", "Count"
    ];

    private static readonly HashSet<string> NonMeasurementNumericKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ExecutionTimeMs", "ElapsedMs", "TotalMs", "AverageMs", "ProcessingTimeMs",
        "CycleCount", "MaxCycles", "RemainingCycles",
        "Version", "Index", "StatusCode", "BytesReceived", "TriggerCount",
        "InputCount", "SuppressedCount", "SampleCount", "NumericCount",
        // 质量/残差/不确定度诊断辅助项（扰动下理应变化，不应与业务尺寸主指标混算相对漂移）
        "FitResidual", "ResidualMean", "ResidualRmse", "ResidualMax",
        "UncertaintyPx", "UncertaintyDeg", "UncertaintyRad", "MeasurementUncertainty",
        "Confidence", "AmbiguityCount", "AmbiguityRate",
        "ProfileSampleCount", "SamplePitchPx", "OutlierCount", "RefineIterations",
        "RobustScale", "SigmaAngleDegrees", "SigmaOffsetPx",
        "DeltaEStdDev", "DeltaEStdError", "DeltaESampleCount",
        "HueCircularStdDeg", "HueStdErrorDeg"
    };

    private static readonly string[] MetricKeys =
    [
        "Width", "MeanWidth", "MinWidth", "MaxWidth", "P95Width",
        "Radius", "Circularity", "Area", "Perimeter", "Length", "Distance",
        "Angle", "AngleDegrees", "DeltaE", "HueMean", "SaturationMean", "ValueMean",
        "EdgePosition", "AverageDistance", "DistanceStdDev",
        "Score", "NormalizedScore", "AnomalyScore", "AbnormalAreaRatio", "AlignmentScore",
        "MeanGap", "MinGap", "MaxGap", "P95Gap", "MaxDeviation", "DiffRate",
        "Value", "Mean", "StdDev", "Median", "Min", "Max", "Cpk", "Result"
    ];

    private readonly IOperatorFactory _operatorFactory;
    private readonly AgentV2FlowDraftBuilder _draftBuilder;
    private readonly AgentV2SandboxRunner _sandboxRunner;
    private readonly IAgentV2ImagePerturbationBackend _backend;

    public AgentV2RobustnessEngine(
        IOperatorFactory operatorFactory,
        AgentV2FlowDraftBuilder draftBuilder,
        AgentV2SandboxRunner sandboxRunner,
        IAgentV2ImagePerturbationBackend? backend = null)
    {
        _operatorFactory = operatorFactory;
        _draftBuilder = draftBuilder;
        _sandboxRunner = sandboxRunner;
        _backend = backend ?? OpenCvImagePerturbationBackend.Instance;
    }

    public static IReadOnlyList<AgentV2PerturbationScenario> BuildDefaultBaselineScenarios() =>
    [
        new(
            "dim_lighting",
            "默认基线：轻度欠曝暗光（可按实际场景通过 scenariosJson 自定义）",
            [MakePrimitiveStep("brightness_contrast", """{"alpha":0.85,"beta":-15}""")]),
        new(
            "bright_lighting",
            "默认基线：轻度过曝亮光",
            [MakePrimitiveStep("brightness_contrast", """{"alpha":1.15,"beta":15}""")]),
        new(
            "pose_shift_rotate",
            "默认基线：轻度来料平移与旋转偏移",
            [MakePrimitiveStep("translate_rotate_scale", """{"dx":10,"dy":8,"angleDeg":2.5}""")]),
        new(
            "defocus_and_noise",
            "默认基线：轻度离焦模糊叠加传感器噪点",
            [
                MakePrimitiveStep("gaussian_blur", """{"kernelSize":3}"""),
                MakePrimitiveStep("gaussian_noise", """{"sigma":5,"seed":42}""")
            ])
    ];

    public bool TryParseAndValidateScenarios(
        string? scenariosJson,
        out List<AgentV2PerturbationScenario> scenarios,
        out List<string> errors)
    {
        scenarios = [];
        errors = [];

        if (string.IsNullOrWhiteSpace(scenariosJson))
        {
            return true;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(scenariosJson);
        }
        catch (Exception ex)
        {
            errors.Add($"scenariosJson 解析失败: {ex.Message}");
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                errors.Add("scenariosJson 必须为 JSON 数组，每项包含 name、description(可选)、steps（扰动步骤数组）。");
                return false;
            }

            var index = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                index++;
                if (scenarios.Count >= MaxScenariosPerRun)
                {
                    errors.Add($"单次压测最多支持 {MaxScenariosPerRun} 组场景，当前传入超过上限。");
                    return false;
                }

                if (item.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"第 {index} 组场景必须为 JSON 对象。");
                    continue;
                }

                var name = TryGetStringProp(item, "name") ?? $"scenario_{index}";
                var desc = TryGetStringProp(item, "description") ?? name;
                if (!TryGetProp(item, "steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array || stepsEl.GetArrayLength() == 0)
                {
                    errors.Add($"场景 '{name}' 必须提供非空的 steps 数组。");
                    continue;
                }

                if (stepsEl.GetArrayLength() > MaxStepsPerScenario)
                {
                    errors.Add($"场景 '{name}' 包含 {stepsEl.GetArrayLength()} 个扰动步骤，超过单场景上限 {MaxStepsPerScenario}。");
                    continue;
                }

                var parsedSteps = new List<AgentV2PerturbationStep>();
                var stepIdx = 0;
                foreach (var stepEl in stepsEl.EnumerateArray())
                {
                    stepIdx++;
                    if (stepEl.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"场景 '{name}' 第 {stepIdx} 步必须为 JSON 对象。");
                        continue;
                    }

                    var rawType = TryGetStringProp(stepEl, "type");
                    var rawOperatorType = TryGetStringProp(stepEl, "operatorType");
                    if (string.IsNullOrWhiteSpace(rawType) && !string.IsNullOrWhiteSpace(rawOperatorType))
                    {
                        rawType = "operator";
                    }

                    if (string.IsNullOrWhiteSpace(rawType))
                    {
                        errors.Add($"场景 '{name}' 第 {stepIdx} 步缺少 type（物理原语名或 'operator'）。");
                        continue;
                    }

                    var normalizedType = rawType.Trim();
                    if (string.Equals(normalizedType, "operator", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrWhiteSpace(rawOperatorType))
                        {
                            errors.Add($"场景 '{name}' 第 {stepIdx} 步 type='operator' 但缺少 operatorType。");
                            continue;
                        }

                        var opParams = ExtractOperatorParams(stepEl);
                        if (!ValidateOperatorPerturbationStep(name, stepIdx, rawOperatorType.Trim(), opParams, errors, out var canonicalOpType))
                        {
                            continue;
                        }

                        parsedSteps.Add(new AgentV2PerturbationStep("operator", canonicalOpType.ToString(), opParams));
                    }
                    else
                    {
                        if (!_backend.IsSupportedPrimitive(normalizedType))
                        {
                            var supported = string.Join(", ", OpenCvImagePerturbationBackend.SupportedPrimitiveNames.OrderBy(x => x));
                            errors.Add($"场景 '{name}' 第 {stepIdx} 步不支持的扰动类型 '{normalizedType}'。支持原语: [{supported}]，或传 type='operator' 复用纯图像算子。");
                            continue;
                        }

                        var primitiveParams = ExtractPrimitiveParams(stepEl);
                        parsedSteps.Add(new AgentV2PerturbationStep(normalizedType, null, primitiveParams));
                    }
                }

                if (parsedSteps.Count > 0)
                {
                    scenarios.Add(new AgentV2PerturbationScenario(name, desc, parsedSteps));
                }
            }
        }

        return errors.Count == 0;
    }

    public async Task<AgentV2RobustnessReport> ExecuteAsync(
        AgentV2SessionState sessionState,
        OperatorFlow flow,
        AgentV2ImageArtifact primarySample,
        IReadOnlyList<AgentV2NodeImageBinding> baseBindings,
        IReadOnlyList<AgentV2ImageArtifact>? multiSampleRegressionImages,
        IReadOnlyList<AgentV2PerturbationScenario>? customScenarios,
        string? perturbNodeAlias,
        string? targetNodeRef,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs,
        CancellationToken cancellationToken)
    {
        // 1. 解析需要对比的核心节点
        Guid? explicitTargetNodeId = null;
        if (!string.IsNullOrWhiteSpace(targetNodeRef))
        {
            if (!sessionState.TryResolveNodeId(targetNodeRef, out var resolvedId))
            {
                return FailedReport($"找不到指定的对比目标节点 '{targetNodeRef}'。");
            }
            explicitTargetNodeId = resolvedId;
        }

        // 2. 确定要扰动的采集节点（单图默认扰动主样本；多图流程优先按 perturbNodeAlias 或首个非模板采集节点）
        Guid? perturbNodeId = null;
        string? perturbNodeResolvedAlias = null;
        if (!string.IsNullOrWhiteSpace(perturbNodeAlias))
        {
            if (!sessionState.TryResolveNodeId(perturbNodeAlias, out var pId))
            {
                return FailedReport($"找不到指定的待扰动采集节点 '{perturbNodeAlias}'。");
            }

            var pOp = flow.Operators.FirstOrDefault(o => o.Id == pId);
            if (pOp == null || OperatorTypeAliasResolver.Resolve(pOp.Type) != OperatorType.ImageAcquisition)
            {
                return FailedReport($"perturbNodeAlias '{perturbNodeAlias}' 必须指向 ImageAcquisition 节点。");
            }

            perturbNodeId = pId;
            perturbNodeResolvedAlias = sessionState.GetNodeAlias(pId);
        }
        else if (baseBindings.Count > 0)
        {
            var chosen = baseBindings.FirstOrDefault(b =>
                             !sessionState.GetNodeAlias(b.NodeId).Contains("tpl", StringComparison.OrdinalIgnoreCase) &&
                             !sessionState.GetNodeAlias(b.NodeId).Contains("template", StringComparison.OrdinalIgnoreCase) &&
                             !sessionState.GetNodeAlias(b.NodeId).Contains("ref", StringComparison.OrdinalIgnoreCase) &&
                             !sessionState.GetNodeAlias(b.NodeId).Contains("base", StringComparison.OrdinalIgnoreCase))
                         ?? baseBindings[0];
            perturbNodeId = chosen.NodeId;
            perturbNodeResolvedAlias = sessionState.GetNodeAlias(chosen.NodeId);
        }

        // 3. 运行基准原图作为 Baseline（静默不污染 RunHistory）
        if (multiSampleRegressionImages is { Count: > MaxScenariosPerRun })
        {
            return FailedReport($"单次多样本回归最多支持 {MaxScenariosPerRun} 张样本图，当前请求 {multiSampleRegressionImages.Count} 张；为避免静默遗漏样本，请通过 sampleImageIdsJson 分批指定待测 imageId。");
        }

        var baselineRecord = await _sandboxRunner.RunAsync(
            sessionState,
            flow,
            primarySample.FilePath,
            primarySample.ImageId,
            baseBindings,
            stopAtNodeId: null,
            enqueueVisualObservation: false,
            cancellationToken: cancellationToken,
            mockIoInputs: mockIoInputs,
            liveTestVirtualDevices: false,
            recordInSessionHistory: false);

        if (!baselineRecord.IsSuccess)
        {
            return FailedReport($"基准原图试跑失败：{baselineRecord.ErrorMessage ?? "存在节点执行失败"}，请先修复主流程再执行鲁棒性压测。");
        }

        var evalNode = SelectEvaluationNode(flow, baselineRecord, explicitTargetNodeId);
        if (evalNode == null)
        {
            return FailedReport("基准原图试跑未找到可供对比的有效检测/判定节点输出。");
        }

        if (!evalNode.IsSuccess)
        {
            return FailedReport($"基准原图上的对比目标节点 '{evalNode.NodeAlias}' 执行失败：{evalNode.ErrorMessage ?? "未知错误"}，请先修复后再执行鲁棒性压测。");
        }

        var baselineDecision = TryEvaluateFinalDecision(flow, baselineRecord);
        var baselineKeyOutputs = ExtractKeyOutputs(evalNode.Outputs);
        if (baselineDecision.HasValue)
        {
            baselineKeyOutputs["FinalDecision"] = baselineDecision.Value.Decision.ToString();
        }

        var cases = new List<AgentV2RobustnessCaseResult>();
        var usedDefaultBaseline = false;

        // 4A. 多图会话真实样本回归（严格执行全量请求集合，绝不静默截断）
        if (multiSampleRegressionImages is { Count: > 0 })
        {
            foreach (var sampleImg in multiSampleRegressionImages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var caseBindings = ReplaceNodeBinding(baseBindings, perturbNodeId, sampleImg.ImageId, sampleImg.FilePath);
                var caseSamplePath = baseBindings.Count > 0 ? primarySample.FilePath : sampleImg.FilePath;
                var caseSampleId = baseBindings.Count > 0 ? primarySample.ImageId : sampleImg.ImageId;

                var runRec = await _sandboxRunner.RunAsync(
                    sessionState,
                    flow,
                    caseSamplePath,
                    caseSampleId,
                    caseBindings,
                    stopAtNodeId: null,
                    enqueueVisualObservation: false,
                    cancellationToken: cancellationToken,
                    mockIoInputs: mockIoInputs,
                    liveTestVirtualDevices: false,
                    recordInSessionHistory: false);

                cases.Add(EvaluateCase(
                    flow: flow,
                    name: $"sample:{sampleImg.ImageId}",
                    description: $"会话真实样本图 {sampleImg.NodeName}",
                    mode: "multi_sample",
                    appliedSteps: [$"sample({sampleImg.ImageId})"],
                    baselineRecord: baselineRecord,
                    baselineNode: evalNode,
                    baselineDecision: baselineDecision,
                    caseRecord: runRec,
                    perturbedInputImageId: sampleImg.ImageId));
            }
        }

        // 4B. 可编程扰动场景（模型自定义优先；若既未传自定义也未传多图则回退到 4 组默认基线）
        IReadOnlyList<AgentV2PerturbationScenario> scenariosToRun;
        if (customScenarios is { Count: > 0 })
        {
            scenariosToRun = customScenarios;
        }
        else if (cases.Count == 0)
        {
            scenariosToRun = BuildDefaultBaselineScenarios();
            usedDefaultBaseline = true;
        }
        else
        {
            scenariosToRun = [];
        }

        if (scenariosToRun.Count > 0)
        {
            var sourcePathToPerturb = perturbNodeId.HasValue
                ? baseBindings.FirstOrDefault(b => b.NodeId == perturbNodeId.Value)?.SampleImagePath ?? primarySample.FilePath
                : primarySample.FilePath;
            var sourceBytes = await File.ReadAllBytesAsync(sourcePathToPerturb, cancellationToken);

            foreach (var scenario in scenariosToRun)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stepLabels = scenario.Steps.Select(FormatStepLabel).ToArray();

                byte[] perturbedBytes;
                try
                {
                    perturbedBytes = await ApplyScenarioStepsAsync(sourceBytes, scenario.Steps, cancellationToken);
                }
                catch (Exception ex)
                {
                    cases.Add(new AgentV2RobustnessCaseResult(
                        Name: scenario.Name,
                        Description: scenario.Description,
                        Mode: "perturbation",
                        AppliedSteps: stepLabels,
                        ExecutionSuccess: false,
                        Status: "failed",
                        DecisionConsistent: null,
                        CountDelta: null,
                        TextMatched: null,
                        MaxRelativeDriftPct: null,
                        KeyOutputs: new Dictionary<string, object?>(),
                        DiffSummary: $"扰动生成失败: {ex.Message}",
                        ErrorMessage: ex.Message,
                        PerturbedInputImageId: null,
                        OutputImageId: null));
                    continue;
                }

                var safeScenarioSlug = string.Concat(scenario.Name.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_'));
                var inputImgId = $"rob_in_{Guid.NewGuid():N}"[..15] + $"_{safeScenarioSlug}";
                if (inputImgId.Length > 48) inputImgId = inputImgId[..48];
                var tempInputPath = Path.Combine(sessionState.ArtifactDirectory, $"{inputImgId}.png");
                await File.WriteAllBytesAsync(tempInputPath, perturbedBytes, cancellationToken);

                var perturbedInputArtifact = new AgentV2ImageArtifact(
                    ImageId: inputImgId,
                    RunIndex: 0,
                    NodeAlias: perturbNodeResolvedAlias ?? "acq",
                    NodeId: perturbNodeId ?? Guid.Empty,
                    NodeName: $"扰动输入({scenario.Name})",
                    OperatorType: OperatorType.ImageAcquisition,
                    Role: AgentV2ImageRole.Input,
                    SourceKey: "PerturbedInput",
                    FilePath: tempInputPath,
                    Width: primarySample.Width,
                    Height: primarySample.Height,
                    Note: $"鲁棒性压测扰动输入图: {scenario.Description}");
                sessionState.ImageIndex[inputImgId] = perturbedInputArtifact;

                var caseBindings = ReplaceNodeBinding(baseBindings, perturbNodeId, inputImgId, tempInputPath);
                var caseSamplePath = baseBindings.Count > 0 ? primarySample.FilePath : tempInputPath;
                var caseSampleId = baseBindings.Count > 0 ? primarySample.ImageId : inputImgId;

                var runRec = await _sandboxRunner.RunAsync(
                    sessionState,
                    flow,
                    caseSamplePath,
                    caseSampleId,
                    caseBindings,
                    stopAtNodeId: null,
                    enqueueVisualObservation: false,
                    cancellationToken: cancellationToken,
                    mockIoInputs: mockIoInputs,
                    liveTestVirtualDevices: false,
                    recordInSessionHistory: false);

                cases.Add(EvaluateCase(
                    flow: flow,
                    name: scenario.Name,
                    description: scenario.Description,
                    mode: "perturbation",
                    appliedSteps: stepLabels,
                    baselineRecord: baselineRecord,
                    baselineNode: evalNode,
                    baselineDecision: baselineDecision,
                    caseRecord: runRec,
                    perturbedInputImageId: inputImgId));
            }
        }

        // 5. 汇总整体判定与客观诊断线索
        var stableCount = cases.Count(c => c.Status == "stable");
        var failedCount = cases.Count(c => c.Status == "failed");
        var driftedCount = cases.Count(c => c.Status == "drifted");
        var verdict = failedCount > 0
            ? "fail"
            : driftedCount > 0
                ? "warning"
                : "pass";
        var diagnostics = BuildDiagnostics(cases, evalNode);
        var hint = usedDefaultBaseline
            ? "本次未提供 scenariosJson，已按 4 组默认轻度工业基线压测；建议后续结合任务特性自主构造 scenariosJson（可串联 13 种物理原语或 ClearVision 原生纯图像算子）。"
            : failedCount > 0 || driftedCount > 0
                ? "可调用 InspectNodeImage(imageId: '<outputImageId>') 直接查看退化/失败场景的结果图，优先升级算法结构或补充数据/控制算子，而非只微调固定阈值。"
                : "全部压测场景输出稳定，可进入最终交付。";

        return new AgentV2RobustnessReport(
            Success: true,
            Error: null,
            OverallVerdict: verdict,
            PassRate: $"{stableCount}/{cases.Count}",
            UsedDefaultBaselineScenarios: usedDefaultBaseline,
            EvaluationNodeAlias: evalNode.NodeAlias,
            EvaluationNodeType: evalNode.OperatorType.ToString(),
            PerturbedAcquisitionAlias: perturbNodeResolvedAlias,
            BaselineKeyOutputs: baselineKeyOutputs,
            Cases: cases,
            Diagnostics: diagnostics,
            Hint: hint);
    }

    private async Task<byte[]> ApplyScenarioStepsAsync(
        byte[] sourceBytes,
        IReadOnlyList<AgentV2PerturbationStep> steps,
        CancellationToken cancellationToken)
    {
        var current = sourceBytes;
        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(step.Type, "operator", StringComparison.OrdinalIgnoreCase))
            {
                current = await ApplyNativeOperatorStepAsync(current, step, cancellationToken);
            }
            else
            {
                current = _backend.ApplyPrimitive(current, step);
            }
        }
        return current;
    }

    private async Task<byte[]> ApplyNativeOperatorStepAsync(
        byte[] inputImageBytes,
        AgentV2PerturbationStep step,
        CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<OperatorType>(step.OperatorType, ignoreCase: true, out var parsedType))
        {
            throw new InvalidOperationException($"无法解析算子类型 '{step.OperatorType}'。");
        }

        var opType = OperatorTypeAliasResolver.Resolve(parsedType);
        var meta = _operatorFactory.GetMetadata(opType)
            ?? throw new InvalidOperationException($"算子类型 '{opType}' 未注册。");

        var op = _operatorFactory.CreateOperator(opType, $"Perturb_{meta.DisplayName}", 0, 0);
        if (step.Params.Count > 0)
        {
            var paramDict = new Dictionary<string, JsonElement>(step.Params, StringComparer.OrdinalIgnoreCase);
            var paramErrors = new List<string>();
            var validated = _draftBuilder.ValidateOperatorParametersForPerturbation(op, paramDict, paramErrors);
            if (paramErrors.Count > 0)
            {
                throw new InvalidOperationException(string.Join("; ", paramErrors));
            }

            foreach (var (param, converted) in validated)
            {
                op.UpdateParameter(param.Name, converted);
            }
        }

        // 双重安全门禁：仅允许无副作用纯图像算子
        var caps = ExecutionSideEffectCatalog.GetCapabilities(op);
        if (caps != ExecutionSideEffect.None)
        {
            throw new InvalidOperationException($"算子 '{opType}' 存在副作用 ({caps})，不允许用于图像扰动步骤。");
        }

        var singleFlow = new OperatorFlow("agent-v2-perturbation-step");
        singleFlow.AddOperator(op);

        var debugSessionId = Guid.NewGuid();
        var debugOptions = new DebugOptions
        {
            DebugSessionId = debugSessionId,
            EnableIntermediateCache = false,
            ImageFormat = ".png",
            OperatorInitialInputs = new Dictionary<Guid, Dictionary<string, object>>
            {
                [op.Id] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Image"] = inputImageBytes
                }
            }
        };

        var snapshot = new ExecutionSnapshot(
            projectId: debugSessionId,
            flow: singleFlow,
            persistenceRevision: 0,
            source: ExecutionSnapshotSource.SandboxDraft,
            runMode: ExecutionRunMode.Debug,
            sessionId: debugSessionId);

        FlowDebugExecutionResult debugResult;
        try
        {
            debugResult = await _sandboxRunner.ExecutionService.ExecuteDebugWithSnapshotAsync(
                snapshot,
                debugOptions,
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["Image"] = inputImageBytes },
                cancellationToken: cancellationToken);
        }
        finally
        {
            await _sandboxRunner.ExecutionService.ClearDebugCacheAsync(debugSessionId);
        }

        if (!debugResult.IsSuccess)
        {
            throw new InvalidOperationException($"原生算子扰动 '{opType}' 执行失败: {debugResult.ErrorMessage ?? "未知错误"}");
        }

        var opResult = debugResult.DebugOperatorResults.FirstOrDefault(r => r.OperatorId == op.Id);
        var outDict = opResult?.OutputSnapshot ?? opResult?.OutputData;
        if (outDict != null)
        {
            foreach (var key in new[] { "Image", "UndistortedImage", "FilteredImage" })
            {
                if (TryGetOutputImageBytes(outDict, key, out var bytes) && bytes != null)
                {
                    return bytes;
                }
            }
        }

        throw new InvalidOperationException($"原生算子扰动 '{opType}' 未返回有效的 Image 输出字节。");
    }

    private bool ValidateOperatorPerturbationStep(
        string scenarioName,
        int stepIdx,
        string rawOperatorType,
        Dictionary<string, JsonElement> opParams,
        List<string> errors,
        out OperatorType canonicalOpType)
    {
        canonicalOpType = default;
        if (!Enum.TryParse<OperatorType>(rawOperatorType, ignoreCase: true, out var parsed) ||
            !Enum.IsDefined(typeof(OperatorType), parsed))
        {
            errors.Add($"场景 '{scenarioName}' 第 {stepIdx} 步的算子类型 '{rawOperatorType}' 不存在。");
            return false;
        }

        canonicalOpType = OperatorTypeAliasResolver.Resolve(parsed);
        var meta = _operatorFactory.GetMetadata(canonicalOpType);
        if (meta == null)
        {
            errors.Add($"场景 '{scenarioName}' 第 {stepIdx} 步的算子类型 '{canonicalOpType}' 未在当前产品中注册。");
            return false;
        }

        var hasImageIn = meta.InputPorts.Any(p => string.Equals(p.Name, "Image", StringComparison.OrdinalIgnoreCase) && p.DataType == PortDataType.Image);
        var hasImageOut = meta.OutputPorts.Any(p => string.Equals(p.Name, "Image", StringComparison.OrdinalIgnoreCase) && p.DataType == PortDataType.Image);
        if (!hasImageIn || !hasImageOut)
        {
            errors.Add($"场景 '{scenarioName}' 第 {stepIdx} 步的算子 '{canonicalOpType}' 不是单图像输入(Image)->图像输出(Image)算子，不能作为图像扰动步骤。");
            return false;
        }

        var probe = _operatorFactory.CreateOperator(canonicalOpType, meta.DisplayName, 0, 0);
        var paramErrors = new List<string>();
        if (opParams.Count > 0)
        {
            var validated = _draftBuilder.ValidateOperatorParametersForPerturbation(probe, opParams, paramErrors);
            foreach (var (param, converted) in validated)
            {
                probe.UpdateParameter(param.Name, converted);
            }
        }

        if (paramErrors.Count > 0)
        {
            errors.AddRange(paramErrors.Select(e => $"场景 '{scenarioName}' 第 {stepIdx} 步: {e}"));
            return false;
        }

        var caps = ExecutionSideEffectCatalog.GetCapabilities(probe);
        if (caps != ExecutionSideEffect.None)
        {
            errors.Add($"场景 '{scenarioName}' 第 {stepIdx} 步的算子 '{canonicalOpType}' 包含副作用 ({caps})，图像扰动步骤仅允许无副作用纯图像算子。");
            return false;
        }

        return true;
    }

    internal static AgentV2NodeRunSummary? SelectEvaluationNode(
        OperatorFlow flow,
        AgentV2SandboxRunRecord baselineRecord,
        Guid? explicitTargetNodeId)
    {
        if (baselineRecord.Nodes.Count == 0)
        {
            return null;
        }

        if (explicitTargetNodeId.HasValue)
        {
            return baselineRecord.Nodes.LastOrDefault(n => n.NodeId == explicitTargetNodeId.Value);
        }

        var boundId = flow.DecisionConfiguration?.FinalDecisionBinding?.SourceOperatorId;
        if (boundId.HasValue && boundId.Value != Guid.Empty)
        {
            var bound = baselineRecord.Nodes.LastOrDefault(n => n.NodeId == boundId.Value);
            if (bound != null) return bound;
        }

        var lastDecision = baselineRecord.Nodes.LastOrDefault(n => DecisionNodeTypes.Contains(OperatorTypeAliasResolver.Resolve(n.OperatorType)));
        if (lastDecision != null) return lastDecision;

        var lastAnalytical = baselineRecord.Nodes.LastOrDefault(n =>
            n.Outputs.Count > 0 &&
            OperatorTypeAliasResolver.Resolve(n.OperatorType) is not (OperatorType.ImageAcquisition or OperatorType.ResultOutput or OperatorType.Comment));

        return lastAnalytical ?? baselineRecord.Nodes.LastOrDefault();
    }

    internal static AgentV2RobustnessCaseResult EvaluateCase(
        OperatorFlow flow,
        string name,
        string description,
        string mode,
        string[] appliedSteps,
        AgentV2SandboxRunRecord baselineRecord,
        AgentV2NodeRunSummary baselineNode,
        InspectionDecisionEvaluation? baselineDecision,
        AgentV2SandboxRunRecord caseRecord,
        string? perturbedInputImageId)
    {
        var preferredImg = AgentV2SandboxRunner.SelectPreferredVisualObservation(caseRecord.Images)
                           ?? caseRecord.Images.LastOrDefault();

        if (!caseRecord.IsSuccess)
        {
            return new AgentV2RobustnessCaseResult(
                Name: name,
                Description: description,
                Mode: mode,
                AppliedSteps: appliedSteps,
                ExecutionSuccess: false,
                Status: "failed",
                DecisionConsistent: false,
                CountDelta: null,
                TextMatched: null,
                MaxRelativeDriftPct: null,
                KeyOutputs: new Dictionary<string, object?>(),
                DiffSummary: $"流程执行失败: {caseRecord.ErrorMessage ?? "未知错误"}",
                ErrorMessage: caseRecord.ErrorMessage,
                PerturbedInputImageId: perturbedInputImageId,
                OutputImageId: preferredImg?.ImageId);
        }

        var caseNode = caseRecord.Nodes.LastOrDefault(n => n.NodeId == baselineNode.NodeId);
        if (caseNode == null || !caseNode.IsSuccess)
        {
            return new AgentV2RobustnessCaseResult(
                Name: name,
                Description: description,
                Mode: mode,
                AppliedSteps: appliedSteps,
                ExecutionSuccess: false,
                Status: "failed",
                DecisionConsistent: false,
                CountDelta: null,
                TextMatched: null,
                MaxRelativeDriftPct: null,
                KeyOutputs: new Dictionary<string, object?>(),
                DiffSummary: $"目标节点 {baselineNode.NodeAlias} 未执行或执行失败: {caseNode?.ErrorMessage ?? "被上游短路或跳过"}",
                ErrorMessage: caseNode?.ErrorMessage,
                PerturbedInputImageId: perturbedInputImageId,
                OutputImageId: preferredImg?.ImageId);
        }

        var caseKeyOutputs = ExtractKeyOutputs(caseNode.Outputs);
        var diffs = new List<string>();
        var status = "stable";

        // 1A. 权威最终判定绑定（FinalDecisionBinding，含布尔/字符串映射/数值阈值比较）一致性检查
        bool? decisionConsistent = null;
        if (baselineDecision.HasValue)
        {
            var caseDecision = TryEvaluateFinalDecision(flow, caseRecord);
            var caseOutcomeText = caseDecision.HasValue ? caseDecision.Value.Decision.ToString() : "Missing";
            caseKeyOutputs["FinalDecision"] = caseOutcomeText;
            var sameFinalDecision = caseDecision.HasValue && caseDecision.Value.Decision == baselineDecision.Value.Decision;
            decisionConsistent = sameFinalDecision;
            if (!sameFinalDecision)
            {
                diffs.Add($"FinalDecision: {baselineDecision.Value.Decision} -> {caseOutcomeText}（最终判定翻转）");
                status = "failed";
            }
        }

        // 1B. 节点显式布尔/OK-NG 判定输出键一致性检查（跳过数值型 Result 等连续测量输出，交由下方数值漂移评估）
        foreach (var dKey in DecisionKeys)
        {
            if (TryGetOutput(baselineNode.Outputs, dKey, out var baseVal) &&
                IsDiscreteDecisionValue(dKey, baseVal, baselineNode.OperatorType))
            {
                TryGetOutput(caseNode.Outputs, dKey, out var caseVal);
                var same = string.Equals(NormalizeScalar(baseVal), NormalizeScalar(caseVal), StringComparison.OrdinalIgnoreCase);
                decisionConsistent = (decisionConsistent ?? true) && same;
                if (!same)
                {
                    diffs.Add($"{dKey}: {NormalizeScalar(baseVal)} -> {NormalizeScalar(caseVal)}（判定翻转）");
                    status = "failed";
                }
            }
        }

        // 2. 识码/OCR 文本一致性检查（包含基准为空文本时的防误识比对，并优先按全文 SHA-256 摘要校验超长文本）
        bool? textMatched = null;
        if (TryGetOutput(baselineNode.Outputs, "Text", out var baseTextObj))
        {
            var baseText = NormalizeScalar(baseTextObj);
            TryGetOutput(caseNode.Outputs, "Text", out var caseTextObj);
            var caseText = NormalizeScalar(caseTextObj);
            var hasBaseDigest = TryGetTextDigest(baselineNode, "Text", out var baseDigest);
            var hasCaseDigest = TryGetTextDigest(caseNode, "Text", out var caseDigest);
            if (hasBaseDigest || hasCaseDigest)
            {
                textMatched = hasBaseDigest && hasCaseDigest &&
                              string.Equals(baseDigest, caseDigest, StringComparison.Ordinal);
            }
            else
            {
                textMatched = string.Equals(baseText, caseText, StringComparison.Ordinal);
            }

            if (textMatched == false)
            {
                diffs.Add(hasBaseDigest || hasCaseDigest
                    ? "Text: 完整识别文本内容发生变化（超出预览长度，已按全文摘要校验）"
                    : $"Text: '{baseText}' -> '{caseText}'");
                status = "failed";
            }
        }

        // 3. 目标计数检查
        long? countDelta = null;
        var comparedCountKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cKey in CountKeys)
        {
            if (TryGetNumericOutput(baselineNode.Outputs, cKey, out var baseCnt))
            {
                comparedCountKeys.Add(cKey);
                var hasCase = TryGetNumericOutput(caseNode.Outputs, cKey, out var caseCnt);
                var delta = hasCase ? (long)Math.Round(caseCnt - baseCnt) : -(long)Math.Round(baseCnt);
                countDelta ??= delta;
                if (delta != 0)
                {
                    diffs.Add($"{cKey}: {Math.Round(baseCnt)} -> {(hasCase ? Math.Round(caseCnt) : 0)} (Δ{(delta > 0 ? "+" : "")}{delta})");
                    if (baseCnt > 0 && (!hasCase || caseCnt <= 0))
                    {
                        status = "failed";
                    }
                    else if (status == "stable")
                    {
                        status = "drifted";
                    }
                }
            }
        }

        // 4. 测量/评分连续数值相对漂移检查（优先包含已知 MetricKeys，并自动覆盖节点全部其余有限数值测量输出；
        //    若基准为有限数值而扰动后变为 NaN/Infinity 或缺失，直接判 failed，绝不静默跳过）
        double? maxDriftPct = null;
        var metricCandidates = CollectNumericMetricKeys(baselineNode, comparedCountKeys);
        foreach (var mKey in metricCandidates)
        {
            if (!TryGetNumericOutput(baselineNode.Outputs, mKey, out var baseMetric))
            {
                continue;
            }

            if (!TryGetNumericOutput(caseNode.Outputs, mKey, out var caseMetric))
            {
                diffs.Add($"{mKey}: {baseMetric:G5} -> 缺失/无效值");
                status = "failed";
                continue;
            }

            var absDiff = Math.Abs(caseMetric - baseMetric);
            var driftPct = Math.Abs(baseMetric) > 1e-6
                ? (absDiff / Math.Abs(baseMetric)) * 100.0
                : (absDiff <= 1e-6 ? 0.0 : 100.0);
            driftPct = Math.Round(driftPct, 2);
            maxDriftPct = maxDriftPct.HasValue ? Math.Max(maxDriftPct.Value, driftPct) : driftPct;

            if (driftPct > RelativeDriftWarningThresholdPct)
            {
                diffs.Add($"{mKey}: {baseMetric:G5} -> {caseMetric:G5} (漂移 {driftPct:F1}%)");
                if (status == "stable")
                {
                    status = "drifted";
                }
            }
        }

        var summary = diffs.Count > 0 ? string.Join("；", diffs) : "输出与基准图一致";
        return new AgentV2RobustnessCaseResult(
            Name: name,
            Description: description,
            Mode: mode,
            AppliedSteps: appliedSteps,
            ExecutionSuccess: true,
            Status: status,
            DecisionConsistent: decisionConsistent,
            CountDelta: countDelta,
            TextMatched: textMatched,
            MaxRelativeDriftPct: maxDriftPct,
            KeyOutputs: caseKeyOutputs,
            DiffSummary: summary,
            ErrorMessage: null,
            PerturbedInputImageId: perturbedInputImageId,
            OutputImageId: preferredImg?.ImageId);
    }

    private static InspectionDecisionEvaluation? TryEvaluateFinalDecision(
        OperatorFlow flow,
        AgentV2SandboxRunRecord runRecord)
    {
        if (flow.DecisionConfiguration?.FinalDecisionBinding == null ||
            FinalDecisionResolver.Validate(flow).Count > 0)
        {
            return null;
        }

        var pseudoResult = new FlowExecutionResult
        {
            IsSuccess = runRecord.IsSuccess,
            ErrorMessage = runRecord.ErrorMessage,
            OperatorResults = runRecord.Nodes.Select(node => new OperatorExecutionResult
            {
                OperatorId = node.NodeId,
                OperatorName = node.NodeName,
                IsSuccess = node.IsSuccess,
                ErrorMessage = node.ErrorMessage,
                OutputData = node.Outputs
                    .Where(kv => kv.Value != null)
                    .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.OrdinalIgnoreCase)
            }).ToList()
        };

        return FinalDecisionResolver.Resolve(flow, pseudoResult);
    }

    private static List<string> BuildDiagnostics(IReadOnlyList<AgentV2RobustnessCaseResult> cases, AgentV2NodeRunSummary evalNode)
    {
        var diagnostics = new List<string>();
        var problemCases = cases.Where(c => c.Status != "stable").ToList();
        if (problemCases.Count == 0)
        {
            return diagnostics;
        }

        var stepText = string.Join(" ", problemCases.SelectMany(c => c.AppliedSteps)).ToLowerInvariant();
        if (stepText.Contains("brightness") || stepText.Contains("gamma") || stepText.Contains("lighting") || stepText.Contains("glare") || stepText.Contains("color_shift"))
        {
            diagnostics.Add("光照/对比度/色温扰动下输出不稳定：优先评估前置 ShadingCorrection / ClaheEnhancement / ImageNormalize，或将固定阈值改为 Otsu / AdaptiveThreshold。");
        }

        if (stepText.Contains("translate_rotate") || stepText.Contains("perspective") || stepText.Contains("imagerotate") || stepText.Contains("affinetransform"))
        {
            diagnostics.Add("位姿/几何扰动下输出不稳定：检查是否存在硬编码裁剪 ROI 或角度敏感参数，建议前置定位匹配 + RoiTransform/PositionCorrection 动态跟随。");
        }

        if (stepText.Contains("blur") || stepText.Contains("noise") || stepText.Contains("salt_pepper") || stepText.Contains("jpeg"))
        {
            diagnostics.Add("模糊/噪声扰动下输出不稳定：建议补充 Filtering / MedianBlur / BilateralFilter 或形态学开闭运算与 MinArea 滤波，必要时前置 SharpnessEvaluation 拦截虚焦帧。");
        }

        if (stepText.Contains("occlusion"))
        {
            diagnostics.Add("局部遮挡扰动下输出异常：评估结合 Comparator / LogicGate / ConditionalBranch 显式收口空目标与状态门控，并对特征筛选阈值留出工程裕量。");
        }

        if (diagnostics.Count == 0)
        {
            diagnostics.Add($"节点 '{evalNode.NodeAlias}' ({evalNode.OperatorType}) 在 {problemCases.Count}/{cases.Count} 组压测场景中发生退化或失败，请结合输出差异与结果图升级流程。");
        }

        return diagnostics;
    }

    private static List<AgentV2NodeImageBinding> ReplaceNodeBinding(
        IReadOnlyList<AgentV2NodeImageBinding> baseBindings,
        Guid? targetNodeId,
        string newImageId,
        string newFilePath)
    {
        if (baseBindings.Count == 0)
        {
            return [];
        }

        var replaced = new List<AgentV2NodeImageBinding>(baseBindings.Count);
        foreach (var b in baseBindings)
        {
            if (targetNodeId.HasValue && b.NodeId == targetNodeId.Value)
            {
                replaced.Add(new AgentV2NodeImageBinding(b.NodeId, b.PortName, newImageId, newFilePath));
            }
            else
            {
                replaced.Add(b);
            }
        }
        return replaced;
    }

    private static Dictionary<string, object?> ExtractKeyOutputs(Dictionary<string, object?> raw)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in DecisionKeys.Concat(["Text"]).Concat(CountKeys).Concat(MetricKeys))
        {
            if (TryGetOutput(raw, key, out var val) && val != null)
            {
                result[key] = val;
            }
        }

        if (result.Count == 0)
        {
            foreach (var kv in raw.Take(6))
            {
                result[kv.Key] = kv.Value;
            }
        }
        return result;
    }

    private static bool TryGetOutput(Dictionary<string, object?> dict, string key, out object? value)
    {
        if (dict.TryGetValue(key, out value)) return true;
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    private static List<string> CollectNumericMetricKeys(
        AgentV2NodeRunSummary baselineNode,
        HashSet<string> comparedCountKeys)
    {
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var known in MetricKeys)
        {
            if (comparedCountKeys.Contains(known)) continue;
            if (TryGetOutput(baselineNode.Outputs, known, out var v) &&
                !IsDiscreteDecisionValue(known, v, baselineNode.OperatorType) &&
                TryGetNumericOutput(baselineNode.Outputs, known, out _) &&
                seen.Add(known))
            {
                ordered.Add(known);
            }
        }

        foreach (var (key, value) in baselineNode.Outputs)
        {
            if (seen.Contains(key) ||
                comparedCountKeys.Contains(key) ||
                IsNonMeasurementNumericKey(key))
            {
                continue;
            }

            if (IsDiscreteDecisionValue(key, value, baselineNode.OperatorType))
            {
                continue;
            }

            if (TryGetNumericOutput(baselineNode.Outputs, key, out _))
            {
                seen.Add(key);
                ordered.Add(key);
            }
        }

        return ordered;
    }

    private static bool IsNonMeasurementNumericKey(string key) =>
        NonMeasurementNumericKeys.Contains(key) ||
        key.EndsWith("Ms", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("Millis", StringComparison.OrdinalIgnoreCase) ||
        key.EndsWith("Timestamp", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("Elapsed", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("Latency", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("Duration", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("ProcessingTime", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("InferenceTime", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("Cooldown", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiscreteDecisionValue(string key, object? value, OperatorType operatorType)
    {
        if (value == null)
        {
            return false;
        }

        if (value is bool || value is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            return true;
        }

        // Result 端口在 MathOperation / UnitConvert / Aggregator / StringFormat 等算子上不是离散 OK/NG 判定；
        // 仅当其为非数值布尔或明确 OK/NG 枚举文本（或来自 Comparator/LogicGate/ResultJudgment）时视为判定。
        if (value is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal ||
            value is JsonElement { ValueKind: JsonValueKind.Number })
        {
            return false;
        }

        var text = NormalizeScalar(value);
        if (string.Equals(key, "Result", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = OperatorTypeAliasResolver.Resolve(operatorType);
            if (resolved is not (OperatorType.Comparator or OperatorType.LogicGate or OperatorType.ResultJudgment))
            {
                return false;
            }
        }

        return !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    private static bool TryGetTextDigest(AgentV2NodeRunSummary node, string key, out string digest)
    {
        digest = string.Empty;
        if (node.FullTextDigests == null)
        {
            return false;
        }

        if (node.FullTextDigests.TryGetValue(key, out var direct))
        {
            digest = direct;
            return true;
        }

        foreach (var kv in node.FullTextDigests)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                digest = kv.Value;
                return true;
            }
        }

        return false;
    }

    private static bool TryGetNumericOutput(Dictionary<string, object?> dict, string key, out double number)
    {
        number = 0;
        if (!TryGetOutput(dict, key, out var val) || val == null || val is bool) return false;
        switch (val)
        {
            case int i: number = i; return true;
            case long l: number = l; return true;
            case float f when float.IsFinite(f): number = f; return true;
            case double d when double.IsFinite(d): number = d; return true;
            case decimal m: number = (double)m; return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd) && double.IsFinite(jd):
                number = jd;
                return true;
            default:
                return double.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                       double.IsFinite(number);
        }
    }

    private static string NormalizeScalar(object? val) =>
        val switch
        {
            null => string.Empty,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => val.ToString()?.Trim() ?? string.Empty
        };

    private static bool TryGetOutputImageBytes(Dictionary<string, object> dict, string key, out byte[]? bytes)
    {
        bytes = null;
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return AgentV2SandboxRunner.TryExtractImageBytes(kv.Value, out bytes);
            }
        }
        return false;
    }

    private static AgentV2PerturbationStep MakePrimitiveStep(string type, string jsonParams)
    {
        using var doc = JsonDocument.Parse(jsonParams);
        var dict = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            dict[prop.Name] = prop.Value.Clone();
        }
        return new AgentV2PerturbationStep(type, null, dict);
    }

    private static Dictionary<string, JsonElement> ExtractOperatorParams(JsonElement stepEl)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (TryGetProp(stepEl, "parameters", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in paramsEl.EnumerateObject())
            {
                result[prop.Name] = prop.Value.Clone();
            }
        }
        return result;
    }

    private static Dictionary<string, JsonElement> ExtractPrimitiveParams(JsonElement stepEl)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (TryGetProp(stepEl, "parameters", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in paramsEl.EnumerateObject())
            {
                result[prop.Name] = prop.Value.Clone();
            }
        }

        // 同时支持扁平字段写法（如 {"type":"brightness_contrast","alpha":0.85,"beta":-15}）
        foreach (var prop in stepEl.EnumerateObject())
        {
            if (string.Equals(prop.Name, "type", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prop.Name, "operatorType", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(prop.Name, "parameters", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            result[prop.Name] = prop.Value.Clone();
        }
        return result;
    }

    private static string FormatStepLabel(AgentV2PerturbationStep step)
    {
        var head = string.Equals(step.Type, "operator", StringComparison.OrdinalIgnoreCase)
            ? $"operator:{step.OperatorType}"
            : step.Type;
        if (step.Params.Count == 0) return head;
        var args = string.Join(", ", step.Params.Take(4).Select(kv => $"{kv.Key}={kv.Value}"));
        return $"{head}({args})";
    }

    private static bool TryGetProp(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetStringProp(JsonElement obj, string name) =>
        TryGetProp(obj, name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;

    private static AgentV2RobustnessReport FailedReport(string error) =>
        new(
            Success: false,
            Error: error,
            OverallVerdict: "fail",
            PassRate: "0/0",
            UsedDefaultBaselineScenarios: false,
            EvaluationNodeAlias: string.Empty,
            EvaluationNodeType: string.Empty,
            PerturbedAcquisitionAlias: null,
            BaselineKeyOutputs: new Dictionary<string, object?>(),
            Cases: [],
            Diagnostics: [],
            Hint: null);
}
