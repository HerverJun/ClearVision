using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

public sealed record DraftNodeInput(
    string Alias,
    string OperatorType,
    string? Name = null,
    Dictionary<string, JsonElement>? Parameters = null);

public sealed record DraftConnectionInput(
    string SourceNode,
    string SourcePort,
    string TargetNode,
    string TargetPort);

public sealed record DraftBuildResult(
    bool Success,
    OperatorFlow? Flow,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

public sealed record AgentV2EffectiveParameterItem(
    string NodeAlias,
    string NodeName,
    string OperatorType,
    string ParameterName,
    string? Value,
    string? DefaultValue);

/// <summary>
/// 精简草稿建图器：复用 IOperatorFactory、OperatorFlow.AddConnection、IOperatorExecutor.ValidateParameters、
/// OperatorParameterConstraintEvaluator 与 FlowLinter，遇错立即返回精确原因供模型自纠错。
/// </summary>
public sealed partial class AgentV2FlowDraftBuilder
{
    private readonly IOperatorFactory _operatorFactory;
    private readonly IReadOnlyDictionary<OperatorType, IOperatorExecutor> _executors;
    private readonly FlowLinter _flowLinter;
    private readonly Func<string, (bool Valid, string? Error)>? _validateCameraBinding;

    public AgentV2FlowDraftBuilder(
        IOperatorFactory operatorFactory,
        IEnumerable<IOperatorExecutor>? executors = null,
        FlowLinter? flowLinter = null,
        Func<string, (bool Valid, string? Error)>? validateCameraBinding = null)
    {
        _operatorFactory = operatorFactory;
        _executors = executors?
            .GroupBy(e => e.OperatorType)
            .ToDictionary(g => g.Key, g => g.First())
            ?? new Dictionary<OperatorType, IOperatorExecutor>();
        _flowLinter = flowLinter ?? new FlowLinter();
        _validateCameraBinding = validateCameraBinding;
    }

    public DraftBuildResult BuildDraft(
        IReadOnlyList<DraftNodeInput> nodes,
        IReadOnlyList<DraftConnectionInput> connections,
        AgentV2SessionState sessionState,
        string flowName = "AI 视觉检测流程",
        DraftFinalDecisionInput? finalDecision = null)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (nodes == null || nodes.Count == 0)
        {
            return new DraftBuildResult(false, null, ["nodes 不能为空，至少需要 1 个算子。"], warnings);
        }

        var priorNonDefaultSnapshot = CapturePriorNonDefaultParams(sessionState);
        var priorFlow = sessionState.CurrentFlow;
        var priorMetaByAlias = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
        if (priorFlow != null)
        {
            foreach (var oldOp in priorFlow.Operators)
            {
                if (oldOp.Metadata is { Count: > 0 })
                {
                    priorMetaByAlias[sessionState.GetNodeAlias(oldOp.Id)] = new Dictionary<string, object?>(oldOp.Metadata);
                }
            }
        }

        var flow = new OperatorFlow(flowName);
        var aliasToOp = new Dictionary<string, Operator>(StringComparer.OrdinalIgnoreCase);
        var explicitParamsByOpId = new Dictionary<Guid, HashSet<string>>();

        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (string.IsNullOrWhiteSpace(node.Alias))
            {
                errors.Add($"第 {i + 1} 个节点缺少 alias。");
                continue;
            }

            var alias = node.Alias.Trim();
            if (aliasToOp.ContainsKey(alias))
            {
                errors.Add($"节点别名重复: '{alias}'。");
                continue;
            }

            if (!Enum.TryParse<OperatorType>(node.OperatorType?.Trim(), ignoreCase: true, out var parsedType) ||
                !Enum.IsDefined(typeof(OperatorType), parsedType))
            {
                errors.Add($"节点 '{alias}' 的算子类型 '{node.OperatorType}' 不存在，请先调用 SearchOperators 查询合法类型名。");
                continue;
            }

            // 统一将历史旧别名（GaussianBlur/Preprocessing/OnnxInference 等）归一化为规范算子类型，防止绕过执行器校验与副作用目录
            var opType = OperatorTypeAliasResolver.Resolve(parsedType);
            var metadata = _operatorFactory.GetMetadata(opType);
            if (metadata == null)
            {
                errors.Add($"算子类型 '{opType}' 未在当前产品中注册或已禁用。");
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(node.Name) ? metadata.DisplayName : node.Name.Trim();
            var op = _operatorFactory.CreateOperator(opType, displayName, 120 + i * 260, 180);
            if (priorMetaByAlias.TryGetValue(alias, out var preservedMeta))
            {
                op.Metadata = new Dictionary<string, object?>(preservedMeta);
            }

            var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rawInputParamNames = new HashSet<string>(StringComparer.Ordinal);
            if (node.Parameters != null)
            {
                foreach (var k in node.Parameters.Keys) rawInputParamNames.Add(k.Trim());
                var validated = ValidateAndConvertParameters(op, alias, node.Parameters, errors);
                foreach (var (param, converted) in validated)
                {
                    op.UpdateParameter(param.Name, converted);
                    explicitNames.Add(param.Name);
                }
            }

            ValidateExecutorParameters(op, alias, errors);
            CollectConstraintWarnings(op, alias, metadata, explicitNames, rawInputParamNames, warnings);

            flow.AddOperator(op);
            aliasToOp[alias] = op;
            explicitParamsByOpId[op.Id] = explicitNames;
        }

        if (errors.Count > 0)
        {
            return new DraftBuildResult(false, null, errors, warnings);
        }

        flow.DecisionConfiguration = RemapDecisionConfiguration(priorFlow, sessionState, aliasToOp, warnings);

        if (connections != null)
        {
            foreach (var conn in connections)
            {
                if (!aliasToOp.TryGetValue(conn.SourceNode?.Trim() ?? string.Empty, out var sourceOp))
                {
                    errors.Add($"连线源节点 '{conn.SourceNode}' 不存在。");
                    continue;
                }

                if (!aliasToOp.TryGetValue(conn.TargetNode?.Trim() ?? string.Empty, out var targetOp))
                {
                    errors.Add($"连线目标节点 '{conn.TargetNode}' 不存在。");
                    continue;
                }

                var sourcePort = sourceOp.OutputPorts.FirstOrDefault(
                    p => string.Equals(p.Name, conn.SourcePort?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (sourcePort == null)
                {
                    var valid = string.Join(", ", sourceOp.OutputPorts.Select(p => $"{p.Name}({p.DataType})"));
                    errors.Add($"节点 '{conn.SourceNode}' ({sourceOp.Type}) 不存在输出端口 '{conn.SourcePort}'，可用输出端口: [{valid}]。");
                    continue;
                }

                var targetPort = targetOp.InputPorts.FirstOrDefault(
                    p => string.Equals(p.Name, conn.TargetPort?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (targetPort == null)
                {
                    var valid = string.Join(", ", targetOp.InputPorts.Select(p => $"{p.Name}({p.DataType})"));
                    errors.Add($"节点 '{conn.TargetNode}' ({targetOp.Type}) 不存在输入端口 '{conn.TargetPort}'，可用输入端口: [{valid}]。");
                    continue;
                }

                try
                {
                    flow.AddConnection(new OperatorConnection(sourceOp.Id, sourcePort.Id, targetOp.Id, targetPort.Id));
                }
                catch (Exception ex)
                {
                    errors.Add($"连线 {conn.SourceNode}.{sourcePort.Name} -> {conn.TargetNode}.{targetPort.Name} 失败: {ex.Message}");
                }
            }
        }

        if (errors.Count > 0)
        {
            return new DraftBuildResult(false, null, errors, warnings);
        }

        var aliasByNodeId = aliasToOp.ToDictionary(kv => kv.Value.Id, kv => kv.Key);
        ApplyOrAutoBindDecisionConfiguration(flow, aliasToOp.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.OrdinalIgnoreCase), aliasByNodeId, finalDecision, errors, warnings);
        if (errors.Count > 0)
        {
            return new DraftBuildResult(false, null, errors, warnings);
        }

        RunFlowLint(flow, aliasByNodeId, errors, warnings, blockOnStructuralErrors: true);
        if (errors.Count > 0)
        {
            return new DraftBuildResult(false, null, errors, warnings);
        }

        AppendRobustnessWarnings(flow, aliasByNodeId, warnings);
        AutoLayoutFlow(flow);
        AppendResetParameterWarnings(priorNonDefaultSnapshot, aliasToOp, warnings);

        sessionState.CurrentFlow = flow;
        sessionState.HasStructuralDraftRebuild = true;
        sessionState.OriginalCanvasFlowJson = null;
        sessionState.PatchedNodeParameters.Clear();
        sessionState.IncrementDraftBuildRevision();
        sessionState.IncrementFlowMutationRevision();
        sessionState.AliasToNodeId.Clear();
        sessionState.NodeIdToAlias.Clear();
        foreach (var (alias, op) in aliasToOp)
        {
            sessionState.AliasToNodeId[alias] = op.Id;
            sessionState.NodeIdToAlias[op.Id] = alias;
        }

        return new DraftBuildResult(true, flow, errors, warnings);
    }

    public (bool Success, List<AgentV2ParameterChange> AppliedChanges, List<string> Errors, List<string> Warnings) PatchNodeParameters(
        AgentV2SessionState sessionState,
        string nodeRef,
        Dictionary<string, JsonElement> parameters)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var changes = new List<AgentV2ParameterChange>();

        if (sessionState.CurrentFlow == null)
        {
            errors.Add("当前尚未创建流程草稿，请先调用 SetFlowDraft。");
            return (false, changes, errors, warnings);
        }

        if (!sessionState.TryResolveNodeId(nodeRef, out var nodeId))
        {
            var available = string.Join(", ", sessionState.AliasToNodeId.Keys);
            errors.Add($"找不到节点 '{nodeRef}'，当前流程可用节点别名: [{available}]。");
            return (false, changes, errors, warnings);
        }

        var op = sessionState.CurrentFlow.Operators.First(o => o.Id == nodeId);
        var alias = sessionState.GetNodeAlias(nodeId);

        // 原子校验阶段 1：先完整校验所有待改参数的名称、类型、枚举与上下限，任何失败都不落盘
        var validated = ValidateAndConvertParameters(op, alias, parameters, errors);
        if (errors.Count > 0)
        {
            return (false, changes, errors, warnings);
        }

        // 原子校验阶段 2：在临时副本上调用算子级 ValidateParameters 与相机绑定校验，防止组合参数冲突导致半成功
        var needsExecutorOrCameraValidation = _executors.ContainsKey(op.Type) ||
            (op.Type == OperatorType.ImageAcquisition && _validateCameraBinding != null);
        if (needsExecutorOrCameraValidation && !ShouldExemptImageAcquisitionValidation(op, validated))
        {
            var cloneOp = CloneOperatorWithOverrides(op, validated);
            ValidateExecutorParameters(cloneOp, alias, errors);
            if (errors.Count > 0)
            {
                return (false, changes, errors, warnings);
            }
        }

        // 原子校验阶段 3：在克隆流程上运行静态检查，若参数修改导致已连输出端口失效（STRUCT_006）或产生无守护写操作（SAFETY_001）则拒绝落盘
        var probeFlow = ExecutionFlowIdentity.CloneFlow(sessionState.CurrentFlow);
        var probeOp = probeFlow.Operators.FirstOrDefault(o => o.Id == nodeId);
        if (probeOp != null)
        {
            foreach (var (param, converted) in validated)
            {
                probeOp.UpdateParameter(param.Name, converted);
            }

            var lintErrors = new List<string>();
            RunFlowLint(probeFlow, sessionState.NodeIdToAlias, lintErrors, [], blockOnStructuralErrors: true);
            var blockingPatchErrors = lintErrors.Where(e =>
                e.Contains("STRUCT_006", StringComparison.OrdinalIgnoreCase) ||
                e.Contains("SAFETY_001", StringComparison.OrdinalIgnoreCase)).ToList();
            if (blockingPatchErrors.Count > 0)
            {
                errors.AddRange(blockingPatchErrors);
                return (false, changes, errors, warnings);
            }
        }

        // 校验全部通过后原子提交
        var draftRevision = sessionState.DraftBuildRevision;
        var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rawInputParamNames = new HashSet<string>(parameters.Keys.Select(k => k.Trim()), StringComparer.Ordinal);
        foreach (var (param, converted) in validated)
        {
            explicitNames.Add(param.Name);
            var oldValue = FormatValue(param.GetValue());
            op.UpdateParameter(param.Name, converted);
            var newValue = FormatValue(param.GetValue());

            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                sessionState.MarkParameterPatched(op.Id, param.Name);
                var change = new AgentV2ParameterChange(
                    sessionState.NextParamStepIndex(),
                    alias,
                    op.Id,
                    op.Name,
                    param.Name,
                    oldValue,
                    newValue,
                    DateTimeOffset.UtcNow,
                    draftRevision);
                sessionState.RecordParameterChange(change);
                changes.Add(change);
            }
        }

        if (changes.Count > 0)
        {
            sessionState.IncrementFlowMutationRevision();
        }

        var metadata = _operatorFactory.GetMetadata(op.Type);
        if (metadata != null)
        {
            CollectConstraintWarnings(op, alias, metadata, explicitNames, rawInputParamNames, warnings);
        }

        RunFlowLint(sessionState.CurrentFlow, sessionState.NodeIdToAlias, errors, warnings, blockOnStructuralErrors: false);
        AppendRobustnessWarnings(sessionState.CurrentFlow, sessionState.NodeIdToAlias, warnings);

        return (true, changes, errors, warnings);
    }

    internal List<(Parameter Param, object ConvertedValue)> ValidateOperatorParametersForPerturbation(
        Operator op,
        Dictionary<string, JsonElement> parameters,
        List<string> errors)
        => ValidateAndConvertParameters(op, op.Type.ToString(), parameters, errors);

    public static List<AgentV2EffectiveParameterItem> BuildEffectiveNonDefaultParameters(
        OperatorFlow? flow,
        AgentV2SessionState? sessionState = null)
    {
        var result = new List<AgentV2EffectiveParameterItem>();
        if (flow == null)
        {
            return result;
        }

        foreach (var op in flow.GetExecutionOrder())
        {
            var alias = sessionState?.GetNodeAlias(op.Id) ?? op.Id.ToString("N")[..8];
            foreach (var param in op.Parameters)
            {
                var currentStr = FormatValue(param.GetValue());
                var defaultStr = FormatValue(param.DefaultValue);
                var isChanged = !string.Equals(currentStr, defaultStr, StringComparison.Ordinal);
                var isExplicitlyPatched = sessionState?.IsParameterPatched(op.Id, param.Name) == true;
                if (isChanged || isExplicitlyPatched)
                {
                    result.Add(new AgentV2EffectiveParameterItem(
                        alias,
                        op.Name,
                        op.Type.ToString(),
                        param.Name,
                        currentStr,
                        defaultStr));
                }
            }
        }

        return result;
    }

    public IReadOnlyList<string> CollectFlowLintWarnings(OperatorFlow? flow, IReadOnlyDictionary<Guid, string>? nodeIdToAlias = null)
    {
        if (flow == null)
        {
            return [];
        }

        var errors = new List<string>();
        var warnings = new List<string>();
        RunFlowLint(flow, nodeIdToAlias ?? new Dictionary<Guid, string>(), errors, warnings, blockOnStructuralErrors: false);
        return warnings;
    }

    private List<(Parameter Param, object ConvertedValue)> ValidateAndConvertParameters(
        Operator op,
        string alias,
        Dictionary<string, JsonElement> parameters,
        List<string> errors)
    {
        var metadata = _operatorFactory.GetMetadata(op.Type);
        var validated = new List<(Parameter, object)>();

        foreach (var (paramName, rawValue) in parameters)
        {
            var param = op.Parameters.FirstOrDefault(
                p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
            if (param == null)
            {
                var valid = string.Join(", ", op.Parameters.Select(p => p.Name));
                errors.Add($"节点 '{alias}' ({op.Type}) 不存在参数 '{paramName}'，可用参数: [{valid}]。");
                continue;
            }

            if (!TryConvertParameterValue(param, rawValue, out var converted, out var convertError))
            {
                errors.Add($"节点 '{alias}' 参数 '{param.Name}' 赋值失败: {convertError}");
                continue;
            }

            var metaParam = metadata?.Parameters.FirstOrDefault(
                p => string.Equals(p.Name, param.Name, StringComparison.OrdinalIgnoreCase));
            if (metaParam?.Options is { Count: > 0 } && converted is string enumVal)
            {
                var matched = metaParam.Options.FirstOrDefault(
                    opt => string.Equals(opt.Value, enumVal, StringComparison.OrdinalIgnoreCase));
                if (matched == null)
                {
                    var validOptions = string.Join(", ", metaParam.Options.Select(o => o.Value));
                    errors.Add($"节点 '{alias}' 参数 '{param.Name}' 的枚举值 '{enumVal}' 非法，可选值: [{validOptions}]。");
                    continue;
                }

                converted = matched.Value;
            }

            if (converted != null && !ValidateNumericRange(alias, param, metaParam, converted, out var rangeError))
            {
                errors.Add(rangeError!);
                continue;
            }

            if (converted is string pathStr &&
                !string.IsNullOrWhiteSpace(pathStr) &&
                (string.Equals(param.DataType, "file", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(param.Name, "FilePath", StringComparison.OrdinalIgnoreCase)))
            {
                var trimmedPath = pathStr.Trim();
                if (trimmedPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                    trimmedPath.StartsWith("//", StringComparison.Ordinal))
                {
                    errors.Add($"节点 '{alias}' 参数 '{param.Name}' 不允许使用 UNC 网络路径。");
                    continue;
                }
            }

            validated.Add((param, converted!));
        }

        return validated;
    }

    private static bool ValidateNumericRange(
        string alias,
        Parameter param,
        ParameterDefinition? metaParam,
        object converted,
        out string? error)
    {
        error = null;
        if (!TryToDouble(converted, out var actual))
        {
            return true;
        }

        if (!double.IsFinite(actual))
        {
            error = $"节点 '{alias}' 参数 '{param.Name}' 不允许非有限数值 (NaN/Infinity)。";
            return false;
        }

        var minObj = metaParam?.MinValue ?? param.MinValue;
        var maxObj = metaParam?.MaxValue ?? param.MaxValue;

        if (minObj != null && TryToDouble(minObj, out var min) && actual < min)
        {
            error = $"节点 '{alias}' 参数 '{param.Name}' 的值 {FormatValue(converted)} 小于允许最小值 {FormatValue(minObj)}。";
            return false;
        }

        if (maxObj != null && TryToDouble(maxObj, out var max) && actual > max)
        {
            error = $"节点 '{alias}' 参数 '{param.Name}' 的值 {FormatValue(converted)} 大于允许最大值 {FormatValue(maxObj)}。";
            return false;
        }

        return true;
    }

    private static bool TryToDouble(object value, out double result)
    {
        switch (value)
        {
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case float f:
                result = f;
                return true;
            case double d:
                result = d;
                return true;
            case decimal m:
                result = (double)m;
                return true;
            default:
                return double.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out result);
        }
    }

    private void ValidateExecutorParameters(Operator op, string alias, List<string> errors)
    {
        if (_executors.TryGetValue(op.Type, out var executor) && !IsImageAcquisitionWithEmptyFilePath(op))
        {
            try
            {
                var validation = executor.ValidateParameters(op);
                if (!validation.IsValid && validation.Errors.Count > 0)
                {
                    foreach (var err in validation.Errors)
                    {
                        if (!string.IsNullOrWhiteSpace(err))
                        {
                            errors.Add($"节点 '{alias}' ({op.Type}) 参数校验失败: {err}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"节点 '{alias}' ({op.Type}) 参数校验异常: {ex.Message}");
            }
        }

        ValidateCameraBinding(op, alias, errors);
    }

    private void ValidateCameraBinding(Operator op, string alias, List<string> errors)
    {
        if (op.Type != OperatorType.ImageAcquisition || _validateCameraBinding == null)
        {
            return;
        }

        var rawSourceType = op.Parameters
            .FirstOrDefault(p => string.Equals(p.Name, "SourceType", StringComparison.OrdinalIgnoreCase))
            ?.GetValue()?.ToString()?.Trim();
        var normalizedSourceType = rawSourceType?.Split('|', 2)[0].Trim();
        if (!string.Equals(normalizedSourceType, "Camera", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var cameraId = op.Parameters
            .FirstOrDefault(p => string.Equals(p.Name, "CameraId", StringComparison.OrdinalIgnoreCase))
            ?.GetValue()?.ToString()?.Trim()
            ?? string.Empty;

        try
        {
            var (valid, cameraError) = _validateCameraBinding(cameraId);
            if (!valid)
            {
                var detail = string.IsNullOrWhiteSpace(cameraError)
                    ? $"相机绑定 '{cameraId}' 无效或未启用。"
                    : cameraError.Trim();
                errors.Add($"节点 '{alias}' ({op.Type}) 相机绑定校验失败: {detail}");
            }
        }
        catch (Exception ex)
        {
            errors.Add($"节点 '{alias}' ({op.Type}) 相机绑定校验异常: {ex.Message}");
        }
    }

    private static bool IsImageAcquisitionWithEmptyFilePath(Operator op)
    {
        if (op.Type != OperatorType.ImageAcquisition)
        {
            return false;
        }

        var sourceType = op.Parameters
            .FirstOrDefault(p => string.Equals(p.Name, "SourceType", StringComparison.OrdinalIgnoreCase))
            ?.GetValue()?.ToString();
        var filePath = op.Parameters
            .FirstOrDefault(p => string.Equals(p.Name, "FilePath", StringComparison.OrdinalIgnoreCase))
            ?.GetValue()?.ToString();

        var isFileMode = string.IsNullOrWhiteSpace(sourceType) ||
                         string.Equals(sourceType, "File", StringComparison.OrdinalIgnoreCase);
        return isFileMode && string.IsNullOrWhiteSpace(filePath);
    }

    private static bool ShouldExemptImageAcquisitionValidation(
        Operator op,
        List<(Parameter Param, object ConvertedValue)> overrides)
    {
        if (op.Type != OperatorType.ImageAcquisition)
        {
            return false;
        }

        var clone = CloneOperatorWithOverrides(op, overrides);
        return IsImageAcquisitionWithEmptyFilePath(clone);
    }

    private static Operator CloneOperatorWithOverrides(
        Operator source,
        List<(Parameter Param, object ConvertedValue)> overrides)
    {
        var clone = new Operator(source.Id, source.Name, source.Type, source.Position.X, source.Position.Y);
        var overrideMap = overrides.ToDictionary(x => x.Param.Name, x => x.ConvertedValue, StringComparer.OrdinalIgnoreCase);
        foreach (var p in source.Parameters)
        {
            var clonedParam = new Parameter(
                p.Id, p.Name, p.DisplayName, p.Description, p.DataType,
                p.DefaultValue, p.MinValue, p.MaxValue, p.IsRequired, p.Options);
            clonedParam.SetValue(overrideMap.TryGetValue(p.Name, out var ov) ? ov : p.GetValue());
            clone.AddParameter(clonedParam);
        }
        return clone;
    }

    private static void CollectConstraintWarnings(
        Operator op,
        string alias,
        OperatorMetadata metadata,
        HashSet<string> explicitParameterNames,
        HashSet<string> rawInputParameterNames,
        List<string> warnings)
    {
        if (explicitParameterNames.Count == 0 || metadata.ParameterConstraints.Count == 0)
        {
            return;
        }

        var values = op.Parameters.ToDictionary(p => p.Name, p => p.GetValue(), StringComparer.OrdinalIgnoreCase);
        var states = OperatorParameterConstraintEvaluator.ResolveStates(metadata, values, explicitParameterNames);
        foreach (var state in states)
        {
            if (!explicitParameterNames.Contains(state.Constraint.Parameter))
            {
                continue;
            }

            if (state.EffectiveIgnored || state.EffectiveDisabled)
            {
                warnings.Add(
                    $"节点 '{alias}' ({op.Type}) 显式设置了参数 '{state.Constraint.Parameter}'，但在当前参数组合下该参数未生效/被忽略 ({state.Constraint.ReasonCode})。");
            }
            else if (state.Constraint.Deprecated)
            {
                // 对于仅大小写不同的历史别名（如 sourceType -> SourceType），仅当调用方确实传入了旧大小写键名时才提示弃用，
                // 避免规范参数 SourceType 因 OrdinalIgnoreCase 匹配到 sourceType 触发自指误报。
                if (!string.IsNullOrWhiteSpace(state.Constraint.AliasFor) &&
                    string.Equals(state.Constraint.Parameter, state.Constraint.AliasFor, StringComparison.OrdinalIgnoreCase) &&
                    !rawInputParameterNames.Contains(state.Constraint.Parameter))
                {
                    continue;
                }

                var hint = !string.IsNullOrWhiteSpace(state.Constraint.AliasFor)
                    ? $"，建议改用 '{state.Constraint.AliasFor}'"
                    : string.Empty;
                warnings.Add($"节点 '{alias}' ({op.Type}) 使用了已弃用参数 '{state.Constraint.Parameter}'{hint}。");
            }
        }
    }

    private void RunFlowLint(
        OperatorFlow flow,
        IReadOnlyDictionary<Guid, string> nodeIdToAlias,
        List<string> errors,
        List<string> warnings,
        bool blockOnStructuralErrors)
    {
        try
        {
            var lint = _flowLinter.Lint(flow);
            foreach (var issue in lint.Issues)
            {
                if (issue.Severity == LintSeverity.Information)
                {
                    continue;
                }

                var nodePrefix = issue.OperatorId != Guid.Empty && nodeIdToAlias.TryGetValue(issue.OperatorId, out var alias)
                    ? $"[{alias}] "
                    : string.Empty;
                var suggestion = string.IsNullOrWhiteSpace(issue.Suggestion) ? string.Empty : $"（建议：{issue.Suggestion}）";
                var formatted = $"[{issue.Code}] {nodePrefix}{issue.Message}{suggestion}";

                var shouldBlock = false;
                if (blockOnStructuralErrors && issue.Severity == LintSeverity.Error)
                {
                    if (issue.Code.StartsWith("STRUCT_", StringComparison.OrdinalIgnoreCase))
                    {
                        shouldBlock = true;
                    }
                    else if (string.Equals(issue.Code, "SAFETY_001", StringComparison.OrdinalIgnoreCase) &&
                             issue.OperatorId != Guid.Empty)
                    {
                        var targetOp = flow.Operators.FirstOrDefault(o => o.Id == issue.OperatorId);
                        if (targetOp != null &&
                            targetOp.IsEnabled &&
                            (ExecutionSideEffectCatalog.GetCapabilities(targetOp) & ExecutionSideEffect.NetworkWrite) != ExecutionSideEffect.None)
                        {
                            shouldBlock = true;
                        }
                    }
                }

                if (shouldBlock)
                {
                    if (!errors.Contains(formatted, StringComparer.Ordinal))
                    {
                        errors.Add(formatted);
                    }
                }
                else if (!warnings.Contains(formatted, StringComparer.Ordinal))
                {
                    warnings.Add(formatted);
                }
            }
        }
        catch
        {
            // Lint 异常不阻塞主流程构建
        }
    }

    private static Dictionary<string, (OperatorType Type, Dictionary<string, string?> NonDefaults)> CapturePriorNonDefaultParams(
        AgentV2SessionState sessionState)
    {
        var snapshot = new Dictionary<string, (OperatorType, Dictionary<string, string?>)>(StringComparer.OrdinalIgnoreCase);
        if (sessionState.CurrentFlow == null)
        {
            return snapshot;
        }

        foreach (var op in sessionState.CurrentFlow.Operators)
        {
            var alias = sessionState.GetNodeAlias(op.Id);
            var nonDefaults = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in op.Parameters)
            {
                var cur = FormatValue(p.GetValue());
                var def = FormatValue(p.DefaultValue);
                if (!string.Equals(cur, def, StringComparison.Ordinal))
                {
                    nonDefaults[p.Name] = cur;
                }
            }

            if (nonDefaults.Count > 0)
            {
                snapshot[alias] = (op.Type, nonDefaults);
            }
        }

        return snapshot;
    }

    private static void AppendResetParameterWarnings(
        Dictionary<string, (OperatorType Type, Dictionary<string, string?> NonDefaults)> priorSnapshot,
        Dictionary<string, Operator> newAliasToOp,
        List<string> warnings)
    {
        if (priorSnapshot.Count == 0)
        {
            return;
        }

        var resetItems = new List<string>();
        foreach (var (newAlias, newOp) in newAliasToOp)
        {
            if (!priorSnapshot.TryGetValue(newAlias, out var prior) || prior.Type != newOp.Type)
            {
                continue;
            }

            foreach (var (paramName, priorValue) in prior.NonDefaults)
            {
                var newParam = newOp.Parameters.FirstOrDefault(
                    p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
                if (newParam == null)
                {
                    continue;
                }

                var currentVal = FormatValue(newParam.GetValue());
                var defaultVal = FormatValue(newParam.DefaultValue);
                if (string.Equals(currentVal, defaultVal, StringComparison.Ordinal) &&
                    !string.Equals(priorValue, defaultVal, StringComparison.Ordinal))
                {
                    resetItems.Add($"{newAlias}.{paramName}(原 {priorValue} -> 默认 {defaultVal})");
                }
            }
        }

        if (resetItems.Count > 0)
        {
            warnings.Add(
                $"注意：本次 SetFlowDraft 重建流程，以下先前已调整的参数已恢复为默认值：[{string.Join(", ", resetItems)}]。如需保留请通过 PatchNodeParameters 重新设置。");
        }
    }

    private static bool TryConvertParameterValue(
        Parameter param,
        JsonElement raw,
        out object? converted,
        out string? error)
    {
        error = null;
        converted = null;
        var dataType = (param.DataType ?? "string").Trim().ToLowerInvariant();

        try
        {
            switch (dataType)
            {
                case "int":
                case "integer":
                    if (raw.ValueKind == JsonValueKind.Number)
                    {
                        if (raw.TryGetInt32(out var i32))
                        {
                            converted = i32;
                            return true;
                        }

                        if (raw.TryGetDouble(out var dInt) &&
                            double.IsFinite(dInt) &&
                            dInt >= int.MinValue &&
                            dInt <= int.MaxValue &&
                            Math.Truncate(dInt) == dInt)
                        {
                            converted = (int)dInt;
                            return true;
                        }

                        error = $"期望 32 位精确整数 (int)，不接受小数、溢出或非有限值，实际收到 {raw}。";
                        return false;
                    }
                    if (raw.ValueKind == JsonValueKind.String)
                    {
                        var str = raw.GetString()?.Trim();
                        if (int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                        {
                            converted = parsedInt;
                            return true;
                        }

                        error = $"期望 32 位精确整数 (int)，不接受小数、溢出或非有限值，实际收到 {raw}。";
                        return false;
                    }
                    error = $"期望整数 (int)，实际收到 {raw}。";
                    return false;

                case "double":
                case "float":
                case "number":
                    if (raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var dbl))
                    {
                        if (!double.IsFinite(dbl))
                        {
                            error = $"期望有限数值 (double)，不允许 NaN 或 Infinity，实际收到 {raw}。";
                            return false;
                        }

                        converted = dbl;
                        return true;
                    }
                    if (raw.ValueKind == JsonValueKind.String &&
                        double.TryParse(raw.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDbl))
                    {
                        if (!double.IsFinite(parsedDbl))
                        {
                            error = $"期望有限数值 (double)，不允许 NaN 或 Infinity，实际收到 {raw}。";
                            return false;
                        }

                        converted = parsedDbl;
                        return true;
                    }
                    error = $"期望有限数值 (double)，实际收到 {raw}。";
                    return false;

                case "bool":
                case "boolean":
                    if (raw.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        converted = raw.GetBoolean();
                        return true;
                    }
                    if (raw.ValueKind == JsonValueKind.String && bool.TryParse(raw.GetString(), out var parsedBool))
                    {
                        converted = parsedBool;
                        return true;
                    }
                    error = $"期望布尔值 (bool)，实际收到 {raw}。";
                    return false;

                default:
                    converted = raw.ValueKind == JsonValueKind.String
                        ? raw.GetString() ?? string.Empty
                        : raw.ToString();
                    return true;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string? FormatValue(object? val)
    {
        return val switch
        {
            null => null,
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => val.ToString()
        };
    }

    private static void AutoLayoutFlow(OperatorFlow flow)
    {
        var order = flow.GetExecutionOrder().ToList();
        var level = new Dictionary<Guid, int>();

        foreach (var op in order)
        {
            var incoming = flow.Connections.Where(c => c.TargetOperatorId == op.Id).ToList();
            if (incoming.Count == 0)
            {
                level[op.Id] = 0;
            }
            else
            {
                level[op.Id] = incoming.Max(c => level.TryGetValue(c.SourceOperatorId, out var lv) ? lv : 0) + 1;
            }
        }

        foreach (var group in order.GroupBy(op => level[op.Id]))
        {
            var col = group.Key;
            var row = 0;
            foreach (var op in group)
            {
                op.UpdatePosition(100 + col * 260, 120 + row * 160);
                row++;
            }
        }
    }

    private static ClearVision.Product.Core.Decisions.DecisionConfiguration? RemapDecisionConfiguration(
        OperatorFlow? priorFlow,
        AgentV2SessionState sessionState,
        IReadOnlyDictionary<string, Operator> aliasToOp,
        List<string> warnings)
    {
        if (priorFlow?.DecisionConfiguration == null)
        {
            return null;
        }

        var cloned = ExecutionFlowIdentity.CloneFlow(priorFlow).DecisionConfiguration;
        if (cloned?.FinalDecisionBinding == null)
        {
            return cloned;
        }

        var binding = cloned.FinalDecisionBinding;
        var oldSourceOp = priorFlow.Operators.FirstOrDefault(o => o.Id == binding.SourceOperatorId);
        Operator? rebuiltSourceOp = null;
        if (sessionState.NodeIdToAlias.TryGetValue(binding.SourceOperatorId, out var oldAlias) &&
            aliasToOp.TryGetValue(oldAlias, out var matchedByAlias))
        {
            rebuiltSourceOp = matchedByAlias;
        }
        else if (oldSourceOp != null)
        {
            var sameTypeAndName = aliasToOp.Values
                .Where(op => op.Type == oldSourceOp.Type &&
                             string.Equals(op.Name, oldSourceOp.Name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sameTypeAndName.Count == 1)
            {
                rebuiltSourceOp = sameTypeAndName[0];
            }
        }

        if (rebuiltSourceOp == null)
        {
            cloned.FinalDecisionBinding = null;
            warnings.Add("原最终判定绑定节点在重建后已移除，已清除失效绑定，请在应用到画布后重新配置最终判定绑定。");
            return cloned;
        }

        var oldPortName = binding.SourceOutputPortId.HasValue
            ? oldSourceOp?.OutputPorts.FirstOrDefault(p => p.Id == binding.SourceOutputPortId.Value)?.Name ?? binding.SourceOutputName
            : binding.SourceOutputName;

        if (!string.IsNullOrWhiteSpace(oldPortName))
        {
            var rebuiltPort = rebuiltSourceOp.OutputPorts.FirstOrDefault(
                p => string.Equals(p.Name, oldPortName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (rebuiltPort == null)
            {
                cloned.FinalDecisionBinding = null;
                warnings.Add($"原最终判定绑定输出端口 '{oldPortName}' 在重建后不可用，已清除失效绑定，请在应用到画布后重新配置。");
                return cloned;
            }

            binding.SourceOperatorId = rebuiltSourceOp.Id;
            binding.SourceOutputPortId = rebuiltPort.Id;
            binding.SourceOutputName = rebuiltPort.Name;
            return cloned;
        }

        if (binding.SourceOutputPortId.HasValue)
        {
            cloned.FinalDecisionBinding = null;
            warnings.Add("原最终判定绑定端口在重建后无法映射到新节点端口，已清除失效绑定，请在应用到画布后重新配置。");
            return cloned;
        }

        binding.SourceOperatorId = rebuiltSourceOp.Id;
        return cloned;
    }

    private static readonly HashSet<OperatorType> IlluminationPreprocessorTypes =
    [
        OperatorType.ShadingCorrection,
        OperatorType.ClaheEnhancement,
        OperatorType.HistogramEqualization,
        OperatorType.ImageNormalize
    ];

    private static readonly HashSet<OperatorType> PositioningOrFollowupTypes =
    [
        OperatorType.TemplateMatching,
        OperatorType.ShapeMatching,
        OperatorType.GradientShapeMatch,
        OperatorType.PyramidShapeMatch,
        OperatorType.PlanarMatching,
        OperatorType.OrbFeatureMatch,
        OperatorType.AkazeFeatureMatch,
        OperatorType.LocalDeformableMatching,
        OperatorType.RoiTransform,
        OperatorType.PositionCorrection,
        OperatorType.AffineTransform,
        OperatorType.PerspectiveTransform,
        OperatorType.PointAlignment
    ];

    private static readonly HashSet<OperatorType> AnalyticalVisionTypes =
    [
        OperatorType.BlobAnalysis,
        OperatorType.SurfaceDefectDetection,
        OperatorType.EdgePairDefect,
        OperatorType.DeepLearning,
        OperatorType.AnomalyDetection,
        OperatorType.VariationModel,
        OperatorType.ColorAnomaly,
        OperatorType.CircleMeasurement,
        OperatorType.LineMeasurement,
        OperatorType.AngleMeasurement,
        OperatorType.ContourMeasurement,
        OperatorType.WidthMeasurement,
        OperatorType.GapMeasurement,
        OperatorType.CaliperTool,
        OperatorType.Measurement,
        OperatorType.GeoMeasurement,
        OperatorType.LineLineDistance,
        OperatorType.PointLineDistance,
        OperatorType.ColorMeasurement,
        OperatorType.ColorDetection,
        OperatorType.CodeRecognition,
        OperatorType.OcrRecognition,
        OperatorType.ImageDiff
    ];

    private static readonly HashSet<OperatorType> DecisionOrControlTypes =
    [
        OperatorType.ResultJudgment,
        OperatorType.Comparator,
        OperatorType.LogicGate,
        OperatorType.ConditionalBranch,
        OperatorType.DetectionSequenceJudge,
        OperatorType.DualModalVoting,
        OperatorType.GeometricTolerance,
        OperatorType.TryCatch
    ];

    private static readonly (OperatorType Type, string DefaultPort)[] AutoBindDecisionPriority =
    [
        (OperatorType.ResultJudgment, "IsOk"),
        (OperatorType.DualModalVoting, "IsOk"),
        (OperatorType.DetectionSequenceJudge, "IsMatch"),
        (OperatorType.GeometricTolerance, "Accepted")
    ];

    private static void AppendRobustnessWarnings(
        OperatorFlow flow,
        IReadOnlyDictionary<Guid, string> nodeIdToAlias,
        List<string> warnings)
    {
        var enabledOps = flow.Operators.Where(o => o.IsEnabled).ToList();
        if (enabledOps.Count == 0)
        {
            return;
        }

        var opById = enabledOps.ToDictionary(o => o.Id);
        var incomingByTarget = flow.Connections
            .GroupBy(c => c.TargetOperatorId)
            .ToDictionary(g => g.Key, g => g.Select(c => c.SourceOperatorId).Distinct().ToList());

        var hasAnyPositioningInFlow = enabledOps.Any(o =>
            PositioningOrFollowupTypes.Contains(OperatorTypeAliasResolver.Resolve(o.Type)));

        foreach (var op in enabledOps)
        {
            var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);
            var alias = nodeIdToAlias.TryGetValue(op.Id, out var a) ? a : op.Name;

            // ROBUST_001: 固定手动阈值且上游缺少光照/对比度预处理
            if (resolvedType == OperatorType.Thresholding && !ReadBoolParameter(op, "UseOtsu", defaultValue: false))
            {
                var upstreamTypes = CollectUpstreamTypes(op.Id, opById, incomingByTarget);
                if (!upstreamTypes.Overlaps(IlluminationPreprocessorTypes))
                {
                    AddWarningUnique(warnings,
                        $"[ROBUST_001] [{alias}] 当前使用手动固定阈值（Thresholding, UseOtsu=false）且上游无光照校正/增强算子，产线光照波动时易失稳（建议：评估开启 UseOtsu=true、改用 AdaptiveThreshold 或前置 ShadingCorrection/ClaheEnhancement，并用 RunRobustnessCheck 验证光照鲁棒性）。");
                }
            }

            // ROBUST_002: 固定坐标裁剪/ROI 且上游未接入定位跟随
            if (resolvedType is OperatorType.ImageCrop or OperatorType.RoiManager && !hasAnyPositioningInFlow)
            {
                var upstreamTypes = CollectUpstreamTypes(op.Id, opById, incomingByTarget);
                if (!upstreamTypes.Overlaps(PositioningOrFollowupTypes))
                {
                    AddWarningUnique(warnings,
                        $"[ROBUST_002] [{alias}] 使用固定坐标区域裁剪（{resolvedType}）且上游未接入定位跟随，来料发生平移/旋转偏移时可能切偏目标（建议：若无机械硬定位，建议前置模板/形状匹配 + RoiTransform/PositionCorrection，并用 RunRobustnessCheck 压测位姿偏移）。");
                }
            }
        }

        // ROBUST_003: 含视觉分析/检测/测量算子但缺少任何判定或控制收口
        var hasAnalytical = enabledOps.Any(o => AnalyticalVisionTypes.Contains(OperatorTypeAliasResolver.Resolve(o.Type)));
        var hasDecisionOrControl = enabledOps.Any(o => DecisionOrControlTypes.Contains(OperatorTypeAliasResolver.Resolve(o.Type)));
        if (hasAnalytical && !hasDecisionOrControl)
        {
            AddWarningUnique(warnings,
                "[ROBUST_003] 当前流程仅输出视觉特征/测量原始值，尚未接入判定或流程控制算子（建议：按需补充 Comparator / LogicGate / ResultJudgment / ConditionalBranch 并绑定最终判定输出，形成可直接上线运行的 OK/NG 判定闭环）。");
        }
    }

    private static void ApplyOrAutoBindDecisionConfiguration(
        OperatorFlow flow,
        IReadOnlyDictionary<string, Guid> aliasToId,
        IReadOnlyDictionary<Guid, string> idToAlias,
        DraftFinalDecisionInput? explicitInput,
        List<string> errors,
        List<string> warnings)
    {
        if (explicitInput != null)
        {
            if (explicitInput.Clear)
            {
                flow.DecisionConfiguration = null;
                return;
            }

            if (string.IsNullOrWhiteSpace(explicitInput.SourceNode))
            {
                errors.Add("finalDecision 缺少 sourceNode（节点别名、名称或 GUID）。");
                return;
            }

            if (!TryResolveWorkingOperator(flow, aliasToId, explicitInput.SourceNode, out var sourceOp, out var resolveErr))
            {
                errors.Add($"finalDecision.sourceNode 解析失败: {resolveErr}");
                return;
            }

            if (!sourceOp.IsEnabled)
            {
                errors.Add($"finalDecision 指向的节点 '{idToAlias[sourceOp.Id]}' 已被禁用，无法作为最终判定来源。");
                return;
            }

            Port? port;
            if (!string.IsNullOrWhiteSpace(explicitInput.SourcePort))
            {
                port = sourceOp.OutputPorts.FirstOrDefault(
                    p => string.Equals(p.Name, explicitInput.SourcePort.Trim(), StringComparison.OrdinalIgnoreCase));
                if (port == null)
                {
                    var validPorts = string.Join(", ", sourceOp.OutputPorts.Select(p => $"{p.Name}({p.DataType})"));
                    errors.Add($"finalDecision.sourcePort '{explicitInput.SourcePort}' 在节点 '{idToAlias[sourceOp.Id]}' 上不存在，可用输出端口: [{validPorts}]。");
                    return;
                }
            }
            else
            {
                port = ResolveDefaultDecisionPort(sourceOp);
                if (port == null)
                {
                    errors.Add($"节点 '{idToAlias[sourceOp.Id]}' ({sourceOp.Type}) 没有可自动推断的默认判定输出端口，请显式指定 finalDecision.sourcePort。");
                    return;
                }
            }

            if (!FinalDecisionConfigurationCatalog.TryGetEligibleOutput(sourceOp, port, out var candidate) || candidate == null)
            {
                var eligibleOnNode = sourceOp.OutputPorts
                    .Where(p => FinalDecisionConfigurationCatalog.TryGetEligibleOutput(sourceOp, p, out _))
                    .Select(p => p.Name)
                    .ToList();
                var hint = eligibleOnNode.Count > 0
                    ? $"该节点支持的判定输出端口: [{string.Join(", ", eligibleOnNode)}]"
                    : "该算子不具备正式判定输出契约，请在其下游衔接 ResultJudgment 或 Comparator";
                errors.Add($"finalDecision 输出 '{idToAlias[sourceOp.Id]}.{port.Name}' 不是合法的最终判定源（{hint}）。");
                return;
            }

            DecisionComparator? parsedComparator = null;
            if (!string.IsNullOrWhiteSpace(explicitInput.Comparator))
            {
                if (!TryParseDecisionComparator(explicitInput.Comparator, out var cmp))
                {
                    errors.Add($"finalDecision.comparator '{explicitInput.Comparator}' 无效，可选值: Equal, NotEqual, GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual。");
                    return;
                }
                parsedComparator = cmp;
            }

            var missingPolicy = flow.DecisionConfiguration?.MissingDecisionPolicy ?? MissingDecisionPolicy.Undetermined;
            if (!string.IsNullOrWhiteSpace(explicitInput.MissingDecisionPolicy))
            {
                if (!Enum.TryParse<MissingDecisionPolicy>(explicitInput.MissingDecisionPolicy.Trim(), ignoreCase: true, out var parsedPolicy))
                {
                    errors.Add($"finalDecision.missingDecisionPolicy '{explicitInput.MissingDecisionPolicy}' 无效，可选值: Undetermined, NotApplicable, Invalid。");
                    return;
                }
                missingPolicy = parsedPolicy;
            }

            var binding = new FinalDecisionBinding
            {
                SourceOperatorId = sourceOp.Id,
                SourceOutputPortId = port.Id,
                SourceOutputName = port.Name,
                DataType = candidate.DataType,
                Rule = candidate.Rule,
                TrueMeansOk = explicitInput.TrueMeansOk ?? candidate.DefaultTrueMeansOk ?? true,
                OkValue = string.IsNullOrWhiteSpace(explicitInput.OkValue) ? candidate.DefaultOkValue : explicitInput.OkValue.Trim(),
                NgValue = string.IsNullOrWhiteSpace(explicitInput.NgValue) ? candidate.DefaultNgValue : explicitInput.NgValue.Trim(),
                Comparator = parsedComparator,
                Threshold = explicitInput.Threshold
            };

            var previousConfig = flow.DecisionConfiguration;
            flow.DecisionConfiguration = new DecisionConfiguration
            {
                FinalDecisionBinding = binding,
                MissingDecisionPolicy = missingPolicy
            };

            var validationIssues = FinalDecisionResolver.Validate(flow);
            if (validationIssues.Count > 0)
            {
                flow.DecisionConfiguration = previousConfig;
                foreach (var issue in validationIssues)
                {
                    errors.Add($"finalDecision 校验失败 [{issue.Code}]: {issue.Message}");
                }
            }
            return;
        }

        // 未显式指定时：若已有合法 FinalDecisionBinding 则保留；否则自动绑定唯一的高语义判定节点
        if (flow.DecisionConfiguration?.FinalDecisionBinding != null &&
            FinalDecisionResolver.Validate(flow).Count == 0)
        {
            return;
        }

        foreach (var (priorityType, defaultPortName) in AutoBindDecisionPriority)
        {
            var matchedOps = flow.Operators
                .Where(o => o.IsEnabled && OperatorTypeAliasResolver.Resolve(o.Type) == priorityType)
                .ToList();
            if (matchedOps.Count != 1)
            {
                continue;
            }

            var op = matchedOps[0];
            var port = op.OutputPorts.FirstOrDefault(p => string.Equals(p.Name, defaultPortName, StringComparison.OrdinalIgnoreCase));
            if (port == null || !FinalDecisionConfigurationCatalog.TryGetEligibleOutput(op, port, out var candidate) || candidate == null)
            {
                continue;
            }

            var autoConfig = new DecisionConfiguration
            {
                MissingDecisionPolicy = flow.DecisionConfiguration?.MissingDecisionPolicy ?? MissingDecisionPolicy.Undetermined,
                FinalDecisionBinding = new FinalDecisionBinding
                {
                    SourceOperatorId = op.Id,
                    SourceOutputPortId = port.Id,
                    SourceOutputName = port.Name,
                    DataType = candidate.DataType,
                    Rule = candidate.Rule,
                    TrueMeansOk = candidate.DefaultTrueMeansOk ?? true,
                    OkValue = candidate.DefaultOkValue,
                    NgValue = candidate.DefaultNgValue
                }
            };

            var prev = flow.DecisionConfiguration;
            flow.DecisionConfiguration = autoConfig;
            if (FinalDecisionResolver.Validate(flow).Count != 0)
            {
                flow.DecisionConfiguration = prev;
            }
            else
            {
                var alias = idToAlias.TryGetValue(op.Id, out var a) ? a : op.Name;
                AddWarningUnique(warnings, $"已自动将唯一判定节点 '{alias}.{port.Name}' 绑定为流程最终判定输出（FinalDecisionBinding），可直接进入「检测」页执行。");
            }
            return;
        }
    }

    private static Port? ResolveDefaultDecisionPort(Operator op)
    {
        var resolved = OperatorTypeAliasResolver.Resolve(op.Type);
        var preferredPortName = resolved switch
        {
            OperatorType.ResultJudgment => "IsOk",
            OperatorType.DualModalVoting => "IsOk",
            OperatorType.DetectionSequenceJudge => "IsMatch",
            OperatorType.GeometricTolerance => "Accepted",
            OperatorType.Comparator => "Result",
            OperatorType.AnomalyDetection or OperatorType.VariationModel or OperatorType.ColorAnomaly => "IsAnomaly",
            OperatorType.SharpnessEvaluation => "IsSharp",
            OperatorType.Statistics => "IsCapable",
            _ => null
        };

        if (preferredPortName != null)
        {
            var matched = op.OutputPorts.FirstOrDefault(p => string.Equals(p.Name, preferredPortName, StringComparison.OrdinalIgnoreCase));
            if (matched != null) return matched;
        }

        return op.OutputPorts.FirstOrDefault(p => FinalDecisionConfigurationCatalog.TryGetEligibleOutput(op, p, out _));
    }

    private static bool TryParseDecisionComparator(string raw, out DecisionComparator comparator)
    {
        var normalized = raw.Trim();
        switch (normalized)
        {
            case "==" or "=":
                comparator = DecisionComparator.Equal;
                return true;
            case "!=" or "<>":
                comparator = DecisionComparator.NotEqual;
                return true;
            case ">":
                comparator = DecisionComparator.GreaterThan;
                return true;
            case ">=":
                comparator = DecisionComparator.GreaterThanOrEqual;
                return true;
            case "<":
                comparator = DecisionComparator.LessThan;
                return true;
            case "<=":
                comparator = DecisionComparator.LessThanOrEqual;
                return true;
            default:
                return Enum.TryParse(normalized, ignoreCase: true, out comparator);
        }
    }

    private static HashSet<OperatorType> CollectUpstreamTypes(
        Guid startOpId,
        Dictionary<Guid, Operator> opById,
        Dictionary<Guid, List<Guid>> incomingByTarget)
    {
        var visited = new HashSet<Guid> { startOpId };
        var queue = new Queue<Guid>();
        queue.Enqueue(startOpId);
        var types = new HashSet<OperatorType>();

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!incomingByTarget.TryGetValue(current, out var sources))
            {
                continue;
            }

            foreach (var srcId in sources)
            {
                if (!visited.Add(srcId))
                {
                    continue;
                }

                if (opById.TryGetValue(srcId, out var srcOp))
                {
                    types.Add(OperatorTypeAliasResolver.Resolve(srcOp.Type));
                    queue.Enqueue(srcId);
                }
            }
        }

        return types;
    }

    private static bool ReadBoolParameter(Operator op, string paramName, bool defaultValue)
    {
        var raw = op.Parameters.FirstOrDefault(p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase))?.GetValue();
        return raw switch
        {
            bool b => b,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            string s when bool.TryParse(s.Trim(), out var parsed) => parsed,
            _ => defaultValue
        };
    }

    private static void AddWarningUnique(List<string> warnings, string message)
    {
        if (!warnings.Contains(message, StringComparer.Ordinal))
        {
            warnings.Add(message);
        }
    }
}
