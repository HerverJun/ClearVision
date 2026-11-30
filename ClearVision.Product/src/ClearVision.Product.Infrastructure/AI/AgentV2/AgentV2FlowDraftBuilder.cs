using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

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

/// <summary>
/// 精简草稿建图器：直接复用 IOperatorFactory.CreateOperator 与 OperatorFlow.AddConnection，
/// 不另起覆盖全仓的重型审批或校验系统，遇到具体错误原样返回给模型自纠错。
/// </summary>
public sealed class AgentV2FlowDraftBuilder
{
    private readonly IOperatorFactory _operatorFactory;

    public AgentV2FlowDraftBuilder(IOperatorFactory operatorFactory)
    {
        _operatorFactory = operatorFactory;
    }

    public DraftBuildResult BuildDraft(
        IReadOnlyList<DraftNodeInput> nodes,
        IReadOnlyList<DraftConnectionInput> connections,
        AgentV2SessionState sessionState,
        string flowName = "AI 视觉检测流程")
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (nodes == null || nodes.Count == 0)
        {
            return new DraftBuildResult(false, null, ["nodes 不能为空，至少需要 1 个算子。"], warnings);
        }

        var flow = new OperatorFlow(flowName);
        var aliasToOp = new Dictionary<string, Operator>(StringComparer.OrdinalIgnoreCase);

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

            if (!Enum.TryParse<OperatorType>(node.OperatorType?.Trim(), ignoreCase: true, out var opType) ||
                !Enum.IsDefined(typeof(OperatorType), opType))
            {
                errors.Add($"节点 '{alias}' 的算子类型 '{node.OperatorType}' 不存在，请先调用 search_operators 查询合法类型名。");
                continue;
            }

            var metadata = _operatorFactory.GetMetadata(opType);
            if (metadata == null)
            {
                errors.Add($"算子类型 '{opType}' 未在当前产品中注册或已禁用。");
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(node.Name) ? metadata.DisplayName : node.Name.Trim();
            var op = _operatorFactory.CreateOperator(opType, displayName, 120 + i * 260, 180);

            if (node.Parameters != null)
            {
                ApplyParameters(op, alias, node.Parameters, errors, warnings, sessionState: null);
            }

            flow.AddOperator(op);
            aliasToOp[alias] = op;
        }

        if (errors.Count > 0)
        {
            return new DraftBuildResult(false, null, errors, warnings);
        }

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
                    // 直接走现有 OperatorFlow.AddConnection() 复用端口类型兼容、重复占用与环路保护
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

        AutoLayoutFlow(flow);

        sessionState.CurrentFlow = flow;
        sessionState.HasStructuralDraftRebuild = true;
        sessionState.OriginalCanvasFlowJson = null;
        sessionState.PatchedNodeParameters.Clear();
        sessionState.IncrementDraftBuildRevision();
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
            errors.Add("当前尚未创建流程草稿，请先调用 set_flow_draft。");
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
        ApplyParameters(op, alias, parameters, errors, warnings, sessionState, changes);

        return (errors.Count == 0, changes, errors, warnings);
    }

    private void ApplyParameters(
        Operator op,
        string alias,
        Dictionary<string, JsonElement> parameters,
        List<string> errors,
        List<string> warnings,
        AgentV2SessionState? sessionState,
        List<AgentV2ParameterChange>? appliedChanges = null)
    {
        var metadata = _operatorFactory.GetMetadata(op.Type);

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

            var oldValue = FormatValue(param.GetValue());
            op.UpdateParameter(param.Name, converted!);
            var newValue = FormatValue(param.GetValue());

            if (sessionState != null && !string.Equals(oldValue, newValue, StringComparison.Ordinal))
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
                    DateTimeOffset.UtcNow);
                sessionState.RecordParameterChange(change);
                appliedChanges?.Add(change);
            }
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
                    if (raw.ValueKind == JsonValueKind.Number && raw.TryGetInt32(out var i32))
                    {
                        converted = i32;
                        return true;
                    }
                    if (raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var dInt))
                    {
                        converted = (int)Math.Round(dInt);
                        return true;
                    }
                    if (raw.ValueKind == JsonValueKind.String && int.TryParse(raw.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedInt))
                    {
                        converted = parsedInt;
                        return true;
                    }
                    error = $"期望整数 (int)，实际收到 {raw}。";
                    return false;

                case "double":
                case "float":
                case "number":
                    if (raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out var dbl))
                    {
                        converted = dbl;
                        return true;
                    }
                    if (raw.ValueKind == JsonValueKind.String && double.TryParse(raw.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedDbl))
                    {
                        converted = parsedDbl;
                        return true;
                    }
                    error = $"期望数值 (double)，实际收到 {raw}。";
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
}
