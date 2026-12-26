using System.Diagnostics.CodeAnalysis;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

public sealed partial class AgentV2FlowDraftBuilder
{
    /// <summary>
    /// 在现有流程草稿上执行原子化增量拓扑编辑（增删连线、增删节点、批量改参）。
    /// 全部操作在深拷贝副本上校验与执行，失败时原 sessionState 零污染，成功时保留原节点 GUID、坐标、Metadata 与判定配置。
    /// </summary>
    public FlowTopologyEditResult EditTopology(
        AgentV2SessionState sessionState,
        FlowTopologyEditInput edit)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (sessionState == null)
        {
            return new FlowTopologyEditResult(false, null, ["sessionState 不能为空。"], warnings, [], [], []);
        }

        if (sessionState.CurrentFlow == null || sessionState.CurrentFlow.Operators.Count == 0)
        {
            return new FlowTopologyEditResult(
                false,
                null,
                ["当前画布/草稿为空，请先调用 SetFlowDraft 创建基础流程后再进行增量拓扑编辑。"],
                warnings,
                [],
                [],
                []);
        }

        var hasOperations = edit != null &&
            ((edit.AddNodes is { Count: > 0 }) ||
             (edit.RemoveNodes is { Count: > 0 }) ||
             (edit.AddConnections is { Count: > 0 }) ||
             (edit.RemoveConnections is { Count: > 0 }) ||
             (edit.UpdateParameters is { Count: > 0 }) ||
             edit.FinalDecision != null);

        if (!hasOperations)
        {
            return new FlowTopologyEditResult(
                false,
                null,
                ["增量拓扑编辑请求为空，请至少提供 addNodes、removeNodes、addConnections、removeConnections、updateParameters 或 finalDecision 之一。"],
                warnings,
                [],
                [],
                []);
        }

        // 1. 在深拷贝副本上维护独立的流程与别名映射表，失败时原 sessionState 零污染
        var workingFlow = ExecutionFlowIdentity.CloneFlow(sessionState.CurrentFlow);
        var workingAliasToId = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var workingIdToAlias = new Dictionary<Guid, string>();
        InitializeWorkingAliases(workingFlow, sessionState, workingAliasToId, workingIdToAlias);

        // 2. RemoveConnections：按源/目标节点与端口精准移除匹配连线
        if (edit!.RemoveConnections is { Count: > 0 })
        {
            foreach (var conn in edit.RemoveConnections)
            {
                if (!TryResolveConnectionEndpoints(
                        workingFlow, workingAliasToId, workingIdToAlias, conn, "移除连线",
                        out var sourceOp, out var sourcePort, out var targetOp, out var targetPort, out var connErr))
                {
                    errors.Add(connErr!);
                    continue;
                }

                var matchedConnections = workingFlow.Connections
                    .Where(c => c.SourceOperatorId == sourceOp.Id &&
                                c.SourcePortId == sourcePort.Id &&
                                c.TargetOperatorId == targetOp.Id &&
                                c.TargetPortId == targetPort.Id)
                    .ToList();

                if (matchedConnections.Count == 0)
                {
                    warnings.Add(
                        $"未找到待移除的连线 {workingIdToAlias[sourceOp.Id]}.{sourcePort.Name} -> {workingIdToAlias[targetOp.Id]}.{targetPort.Name}，已跳过。");
                    continue;
                }

                foreach (var matched in matchedConnections)
                {
                    workingFlow.RemoveConnection(matched.Id);
                }
            }
        }

        // 3. RemoveNodes：移除目标节点及其关联连线，并清理失效的 DecisionConfiguration 绑定
        var removedNodeIds = new HashSet<Guid>();
        var removedAliases = new List<string>();
        var removedNodeIdToAlias = new Dictionary<Guid, string>();

        if (edit.RemoveNodes is { Count: > 0 })
        {
            foreach (var nodeRef in edit.RemoveNodes)
            {
                if (string.IsNullOrWhiteSpace(nodeRef))
                {
                    errors.Add("removeNodes 包含空节点引用。");
                    continue;
                }

                var trimmedRef = nodeRef.Trim();
                if (!TryResolveWorkingOperator(workingFlow, workingAliasToId, trimmedRef, out var targetOp, out var removeErr))
                {
                    if ((Guid.TryParse(trimmedRef, out var alreadyGuid) && removedNodeIds.Contains(alreadyGuid)) ||
                        removedAliases.Contains(trimmedRef, StringComparer.OrdinalIgnoreCase))
                    {
                        warnings.Add($"节点 '{trimmedRef}' 在本次 removeNodes 中重复指定，已忽略重复项。");
                        continue;
                    }

                    errors.Add($"移除节点失败: {removeErr}");
                    continue;
                }

                var removedAlias = workingIdToAlias[targetOp.Id];
                workingFlow.RemoveOperator(targetOp.Id);
                workingIdToAlias.Remove(targetOp.Id);
                workingAliasToId.Remove(removedAlias);
                removedNodeIds.Add(targetOp.Id);
                removedNodeIdToAlias[targetOp.Id] = removedAlias;
                removedAliases.Add(removedAlias);
            }
        }

        if (workingFlow.DecisionConfiguration?.FinalDecisionBinding is { } finalBinding &&
            finalBinding.SourceOperatorId != Guid.Empty &&
            !workingFlow.Operators.Any(o => o.Id == finalBinding.SourceOperatorId))
        {
            var removedLabel = removedNodeIdToAlias.TryGetValue(finalBinding.SourceOperatorId, out var rAlias)
                ? $"'{rAlias}'"
                : $"'{finalBinding.SourceOperatorId}'";
            workingFlow.DecisionConfiguration.FinalDecisionBinding = null;
            warnings.Add($"最终判定绑定原指向节点 {removedLabel}，该节点已移除，已自动清除失效的 FinalDecisionBinding，请在应用到画布后重新配置。");
        }

        // 4. AddNodes：别名冲突检查、类型归一化、创建节点并校验参数
        var addedAliases = new List<string>();
        var addedOperators = new List<Operator>();

        if (edit.AddNodes is { Count: > 0 })
        {
            for (var i = 0; i < edit.AddNodes.Count; i++)
            {
                var node = edit.AddNodes[i];
                if (node == null || string.IsNullOrWhiteSpace(node.Alias))
                {
                    errors.Add($"addNodes 第 {i + 1} 个节点缺少 alias。");
                    continue;
                }

                var alias = node.Alias.Trim();
                if (workingAliasToId.ContainsKey(alias))
                {
                    errors.Add($"新增节点别名冲突: '{alias}' 已存在于当前流程中。");
                    continue;
                }

                if (!Enum.TryParse<OperatorType>(node.OperatorType?.Trim(), ignoreCase: true, out var parsedType) ||
                    !Enum.IsDefined(typeof(OperatorType), parsedType))
                {
                    errors.Add($"新增节点 '{alias}' 的算子类型 '{node.OperatorType}' 不存在，请先调用 SearchOperators 查询合法类型名。");
                    continue;
                }

                var opType = OperatorTypeAliasResolver.Resolve(parsedType);
                var metadata = _operatorFactory.GetMetadata(opType);
                if (metadata == null)
                {
                    errors.Add($"新增节点 '{alias}' 的算子类型 '{opType}' 未在当前产品中注册或已禁用。");
                    continue;
                }

                var displayName = string.IsNullOrWhiteSpace(node.Name) ? metadata.DisplayName : node.Name.Trim();
                var op = _operatorFactory.CreateOperator(opType, displayName, 0, 0);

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

                workingFlow.AddOperator(op);
                workingAliasToId[alias] = op.Id;
                workingIdToAlias[op.Id] = alias;
                addedAliases.Add(alias);
                addedOperators.Add(op);
            }
        }

        if (workingFlow.Operators.Count == 0)
        {
            errors.Add("编辑后流程至少需要保留 1 个算子，不能清空全部节点。");
        }

        // 5. UpdateParameters：对现存或刚新增的节点执行参数类型/范围/枚举与执行器校验
        var pendingPatchedKeys = new List<(Guid NodeId, string ParameterName)>();
        var pendingParameterChanges = new List<(string NodeAlias, Guid NodeId, string NodeName, string ParameterName, string? OldValue, string? NewValue)>();

        if (edit.UpdateParameters is { Count: > 0 })
        {
            foreach (var (nodeRef, paramMap) in edit.UpdateParameters)
            {
                if (paramMap == null || paramMap.Count == 0)
                {
                    continue;
                }

                if (!TryResolveWorkingOperator(workingFlow, workingAliasToId, nodeRef, out var targetOp, out var resolveErr))
                {
                    errors.Add($"更新参数失败: {resolveErr}");
                    continue;
                }

                var alias = workingIdToAlias[targetOp.Id];
                var errorCountBefore = errors.Count;
                var validated = ValidateAndConvertParameters(targetOp, alias, paramMap, errors);
                if (errors.Count > errorCountBefore)
                {
                    continue;
                }

                var needsExecutorOrCameraValidation = _executors.ContainsKey(targetOp.Type) ||
                    (targetOp.Type == OperatorType.ImageAcquisition && _validateCameraBinding != null);
                if (needsExecutorOrCameraValidation && !ShouldExemptImageAcquisitionValidation(targetOp, validated))
                {
                    var cloneOp = CloneOperatorWithOverrides(targetOp, validated);
                    var execErrorCountBefore = errors.Count;
                    ValidateExecutorParameters(cloneOp, alias, errors);
                    if (errors.Count > execErrorCountBefore)
                    {
                        continue;
                    }
                }

                var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rawInputParamNames = new HashSet<string>(paramMap.Keys.Select(k => k.Trim()), StringComparer.Ordinal);
                foreach (var (param, converted) in validated)
                {
                    explicitNames.Add(param.Name);
                    var oldValue = FormatValue(param.GetValue());
                    targetOp.UpdateParameter(param.Name, converted);
                    var newValue = FormatValue(param.GetValue());

                    if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                    {
                        pendingPatchedKeys.Add((targetOp.Id, param.Name));
                        pendingParameterChanges.Add((alias, targetOp.Id, targetOp.Name, param.Name, oldValue, newValue));
                    }
                }

                var metadata = _operatorFactory.GetMetadata(targetOp.Type);
                if (metadata != null)
                {
                    CollectConstraintWarnings(targetOp, alias, metadata, explicitNames, rawInputParamNames, warnings);
                }
            }
        }

        // 6. AddConnections：按节点引用与端口名校验并添加连线（含类型兼容、重复与环路校验）
        if (edit.AddConnections is { Count: > 0 })
        {
            foreach (var conn in edit.AddConnections)
            {
                if (!TryResolveConnectionEndpoints(
                        workingFlow, workingAliasToId, workingIdToAlias, conn, "新增连线",
                        out var sourceOp, out var sourcePort, out var targetOp, out var targetPort, out var connErr))
                {
                    errors.Add(connErr!);
                    continue;
                }

                try
                {
                    workingFlow.AddConnection(new OperatorConnection(sourceOp.Id, sourcePort.Id, targetOp.Id, targetPort.Id));
                }
                catch (Exception ex)
                {
                    errors.Add($"连线 {workingIdToAlias[sourceOp.Id]}.{sourcePort.Name} -> {workingIdToAlias[targetOp.Id]}.{targetPort.Name} 失败: {ex.Message}");
                }
            }
        }

        if (errors.Count > 0)
        {
            return new FlowTopologyEditResult(false, null, errors, warnings, [], [], []);
        }

        // 6.5 显式或自动更新最终判定绑定（FinalDecisionBinding）
        ApplyOrAutoBindDecisionConfiguration(workingFlow, workingAliasToId, workingIdToAlias, edit.FinalDecision, errors, warnings);
        if (errors.Count > 0)
        {
            return new FlowTopologyEditResult(false, null, errors, warnings, [], [], []);
        }

        // 7. 静态 Lint 门禁（STRUCT_* 与具备 NetworkWrite 副作用的 SAFETY_001）与鲁棒性软提示
        RunFlowLint(workingFlow, workingIdToAlias, errors, warnings, blockOnStructuralErrors: true);
        if (errors.Count > 0)
        {
            return new FlowTopologyEditResult(false, null, errors, warnings, [], [], []);
        }

        AppendRobustnessWarnings(workingFlow, workingIdToAlias, warnings);

        // 8. 保真布局：绝不改动原有节点坐标，仅给本次 AddNodes 的新节点分配合理坐标
        PositionAddedNodes(workingFlow, addedOperators);

        // 9. 全部校验通过后原子提交到 sessionState
        sessionState.CurrentFlow = workingFlow;
        sessionState.HasStructuralDraftRebuild = true;
        sessionState.OriginalCanvasFlowJson = null;

        if (removedNodeIds.Count > 0)
        {
            var removedPrefixes = removedNodeIds.Select(id => $"{id:N}:").ToList();
            sessionState.PatchedNodeParameters.RemoveWhere(key =>
                removedPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
        }

        var nextDraftRevision = sessionState.IncrementDraftBuildRevision();
        sessionState.IncrementFlowMutationRevision();

        sessionState.AliasToNodeId.Clear();
        sessionState.NodeIdToAlias.Clear();
        foreach (var (alias, nodeId) in workingAliasToId)
        {
            sessionState.AliasToNodeId[alias] = nodeId;
            sessionState.NodeIdToAlias[nodeId] = alias;
        }

        foreach (var (nodeId, paramName) in pendingPatchedKeys)
        {
            sessionState.MarkParameterPatched(nodeId, paramName);
        }

        var recordedChanges = new List<AgentV2ParameterChange>(pendingParameterChanges.Count);
        var timestampUtc = DateTimeOffset.UtcNow;
        foreach (var change in pendingParameterChanges)
        {
            var record = new AgentV2ParameterChange(
                sessionState.NextParamStepIndex(),
                change.NodeAlias,
                change.NodeId,
                change.NodeName,
                change.ParameterName,
                change.OldValue,
                change.NewValue,
                timestampUtc,
                nextDraftRevision);
            sessionState.RecordParameterChange(record);
            recordedChanges.Add(record);
        }

        return new FlowTopologyEditResult(
            true,
            workingFlow,
            errors,
            warnings,
            addedAliases,
            removedAliases,
            recordedChanges);
    }

    private static void InitializeWorkingAliases(
        OperatorFlow flow,
        AgentV2SessionState sessionState,
        Dictionary<string, Guid> aliasToId,
        Dictionary<Guid, string> idToAlias)
    {
        var validOpIds = flow.Operators.Select(o => o.Id).ToHashSet();

        foreach (var (alias, nodeId) in sessionState.AliasToNodeId)
        {
            if (string.IsNullOrWhiteSpace(alias) || !validOpIds.Contains(nodeId))
            {
                continue;
            }

            var trimmed = alias.Trim();
            if (!aliasToId.ContainsKey(trimmed) && !idToAlias.ContainsKey(nodeId))
            {
                aliasToId[trimmed] = nodeId;
                idToAlias[nodeId] = trimmed;
            }
        }

        foreach (var (nodeId, alias) in sessionState.NodeIdToAlias)
        {
            if (string.IsNullOrWhiteSpace(alias) || !validOpIds.Contains(nodeId) || idToAlias.ContainsKey(nodeId))
            {
                continue;
            }

            var trimmed = alias.Trim();
            if (!aliasToId.ContainsKey(trimmed))
            {
                aliasToId[trimmed] = nodeId;
                idToAlias[nodeId] = trimmed;
            }
        }

        foreach (var op in flow.Operators)
        {
            if (idToAlias.ContainsKey(op.Id))
            {
                continue;
            }

            var baseAlias = op.Id.ToString("N")[..8];
            var candidate = baseAlias;
            var suffix = 2;
            while (aliasToId.ContainsKey(candidate))
            {
                candidate = $"{baseAlias}_{suffix++}";
            }

            aliasToId[candidate] = op.Id;
            idToAlias[op.Id] = candidate;
        }
    }

    private static bool TryResolveWorkingOperator(
        OperatorFlow flow,
        IReadOnlyDictionary<string, Guid> aliasToId,
        string? nodeRef,
        [NotNullWhen(true)] out Operator? op,
        out string? resolveError)
    {
        op = null;
        resolveError = null;
        if (string.IsNullOrWhiteSpace(nodeRef))
        {
            resolveError = "节点引用不能为空。";
            return false;
        }

        var trimmed = nodeRef.Trim();
        if (aliasToId.TryGetValue(trimmed, out var idByAlias))
        {
            op = flow.Operators.FirstOrDefault(o => o.Id == idByAlias);
            if (op != null)
            {
                return true;
            }
        }

        if (Guid.TryParse(trimmed, out var parsedId))
        {
            op = flow.Operators.FirstOrDefault(o => o.Id == parsedId);
            if (op != null)
            {
                return true;
            }
        }

        var byName = flow.Operators
            .Where(o => string.Equals(o.Name, trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byName.Count == 1)
        {
            op = byName[0];
            return true;
        }

        if (byName.Count > 1)
        {
            resolveError = $"存在多个名为 '{trimmed}' 的节点，请改用节点别名或 GUID 以消除歧义。";
            return false;
        }

        var available = string.Join(", ", aliasToId.Keys);
        resolveError = $"找不到节点 '{trimmed}'，当前流程可用节点别名: [{available}]。";
        return false;
    }

    private static bool TryResolveConnectionEndpoints(
        OperatorFlow flow,
        IReadOnlyDictionary<string, Guid> aliasToId,
        IReadOnlyDictionary<Guid, string> idToAlias,
        DraftConnectionInput? conn,
        string actionLabel,
        [NotNullWhen(true)] out Operator? sourceOp,
        [NotNullWhen(true)] out Port? sourcePort,
        [NotNullWhen(true)] out Operator? targetOp,
        [NotNullWhen(true)] out Port? targetPort,
        out string? error)
    {
        sourceOp = null;
        sourcePort = null;
        targetOp = null;
        targetPort = null;
        error = null;

        if (conn == null)
        {
            error = $"{actionLabel}包含空连线项。";
            return false;
        }

        if (!TryResolveWorkingOperator(flow, aliasToId, conn.SourceNode, out sourceOp, out var srcErr))
        {
            error = $"{actionLabel}源节点解析失败: {srcErr}";
            return false;
        }

        if (!TryResolveWorkingOperator(flow, aliasToId, conn.TargetNode, out targetOp, out var tgtErr))
        {
            error = $"{actionLabel}目标节点解析失败: {tgtErr}";
            return false;
        }

        sourcePort = sourceOp.OutputPorts.FirstOrDefault(
            p => string.Equals(p.Name, conn.SourcePort?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (sourcePort == null)
        {
            var valid = string.Join(", ", sourceOp.OutputPorts.Select(p => $"{p.Name}({p.DataType})"));
            error = $"{actionLabel}失败：节点 '{idToAlias[sourceOp.Id]}' ({sourceOp.Type}) 不存在输出端口 '{conn.SourcePort}'，可用输出端口: [{valid}]。";
            return false;
        }

        targetPort = targetOp.InputPorts.FirstOrDefault(
            p => string.Equals(p.Name, conn.TargetPort?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (targetPort == null)
        {
            var valid = string.Join(", ", targetOp.InputPorts.Select(p => $"{p.Name}({p.DataType})"));
            error = $"{actionLabel}失败：节点 '{idToAlias[targetOp.Id]}' ({targetOp.Type}) 不存在输入端口 '{conn.TargetPort}'，可用输入端口: [{valid}]。";
            return false;
        }

        return true;
    }

    private static void PositionAddedNodes(OperatorFlow flow, IReadOnlyList<Operator> addedOperators)
    {
        if (addedOperators.Count == 0)
        {
            return;
        }

        const double stepX = 260;
        const double stepY = 160;
        const double defaultX = 100;
        const double defaultY = 120;

        var addedIds = addedOperators.Select(o => o.Id).ToHashSet();
        var existingOps = flow.Operators.Where(o => !addedIds.Contains(o.Id)).ToList();
        var placedIds = existingOps.Select(o => o.Id).ToHashSet();
        var occupied = existingOps.Select(o => (o.Position.X, o.Position.Y)).ToList();
        var opById = flow.Operators.ToDictionary(o => o.Id);

        var fallbackMaxX = existingOps.Count > 0
            ? existingOps.Max(o => o.Position.X)
            : defaultX - stepX;
        var fallbackY = existingOps.Count > 0
            ? existingOps.OrderByDescending(o => o.Position.X).First().Position.Y
            : defaultY;

        var orderedAdded = flow.GetExecutionOrder()
            .Where(o => addedIds.Contains(o.Id))
            .ToList();

        foreach (var op in orderedAdded)
        {
            var preds = flow.Connections
                .Where(c => c.TargetOperatorId == op.Id && placedIds.Contains(c.SourceOperatorId))
                .Select(c => opById[c.SourceOperatorId])
                .DistinctBy(o => o.Id)
                .ToList();

            var succs = flow.Connections
                .Where(c => c.SourceOperatorId == op.Id && placedIds.Contains(c.TargetOperatorId))
                .Select(c => opById[c.TargetOperatorId])
                .DistinctBy(o => o.Id)
                .ToList();

            double candidateX;
            double candidateY;

            if (preds.Count > 0 && succs.Count > 0)
            {
                var predMaxX = preds.Max(p => p.Position.X);
                var succMinX = succs.Min(s => s.Position.X);
                var avgPredY = preds.Average(p => p.Position.Y);
                var avgSuccY = succs.Average(s => s.Position.Y);

                if (succMinX > predMaxX + 40)
                {
                    candidateX = (predMaxX + succMinX) / 2.0;
                    candidateY = (avgPredY + avgSuccY) / 2.0;
                }
                else
                {
                    candidateX = predMaxX + stepX;
                    candidateY = avgPredY + stepY;
                }
            }
            else if (preds.Count > 0)
            {
                candidateX = preds.Max(p => p.Position.X) + stepX;
                candidateY = preds.Average(p => p.Position.Y);
            }
            else if (succs.Count > 0)
            {
                var succMinX = succs.Min(s => s.Position.X);
                candidateX = succMinX - stepX >= 20 ? succMinX - stepX : fallbackMaxX + stepX;
                candidateY = succs.Average(s => s.Position.Y);
            }
            else
            {
                fallbackMaxX += stepX;
                candidateX = fallbackMaxX;
                candidateY = fallbackY;
            }

            var attempts = 0;
            while (attempts < 50 && occupied.Any(pos =>
                       Math.Abs(pos.X - candidateX) < 120 &&
                       Math.Abs(pos.Y - candidateY) < 90))
            {
                candidateY += stepY;
                attempts++;
            }

            op.UpdatePosition(Math.Round(candidateX, 1), Math.Round(candidateY, 1));
            placedIds.Add(op.Id);
            occupied.Add((op.Position.X, op.Position.Y));
            fallbackMaxX = Math.Max(fallbackMaxX, op.Position.X);
        }
    }
}
