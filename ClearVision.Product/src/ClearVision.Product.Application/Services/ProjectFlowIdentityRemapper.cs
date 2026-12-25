using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;

namespace ClearVision.Product.Application.Services;

/// <summary>
/// 在新建工程（导入/模板复制）或更新工程流程（套用自定义画布模板）落库前，
/// 检测与其他工程（含软删除历史工程）冲突或流程内部重复的算子/端口/参数主键，
/// 并一致性重映射连线、最终判定绑定与工程全局变量绑定。
/// </summary>
internal static class ProjectFlowIdentityRemapper
{
    public static async Task<bool> RemapConflictingIdentitiesAsync(
        IProjectRepository projectRepository,
        Guid projectId,
        OperatorFlowDto? flow,
        ProjectGlobalVariableSchema? globalVariables = null)
    {
        ArgumentNullException.ThrowIfNull(projectRepository);
        if (flow == null || flow.Operators.Count == 0)
        {
            return false;
        }

        var operatorIds = new List<Guid>(flow.Operators.Count);
        var inputPortIds = new List<Guid>();
        var outputPortIds = new List<Guid>();
        var parameterIds = new List<Guid>();

        foreach (var op in flow.Operators)
        {
            operatorIds.Add(op.Id);
            foreach (var port in op.InputPorts) inputPortIds.Add(port.Id);
            foreach (var port in op.OutputPorts) outputPortIds.Add(port.Id);
            foreach (var param in op.Parameters) parameterIds.Add(param.Id);
        }

        var conflicts = await projectRepository.FindConflictingFlowIdentitiesAsync(
            projectId,
            operatorIds,
            inputPortIds,
            outputPortIds,
            parameterIds) ?? FlowIdentityConflicts.Empty;

        var usedOperators = new HashSet<Guid>(conflicts.OperatorIds);
        var usedInputPorts = new HashSet<Guid>(conflicts.InputPortIds);
        var usedOutputPorts = new HashSet<Guid>(conflicts.OutputPortIds);
        var usedParameters = new HashSet<Guid>(conflicts.ParameterIds);

        var operatorMap = new Dictionary<Guid, Guid>();
        var inputPortMapByOp = new Dictionary<(Guid OldOpId, Guid OldPortId), Guid>();
        var inputPortMapGlobal = new Dictionary<Guid, Guid>();
        var outputPortMapByOp = new Dictionary<(Guid OldOpId, Guid OldPortId), Guid>();
        var outputPortMapGlobal = new Dictionary<Guid, Guid>();
        var parameterMapByOp = new Dictionary<(Guid OldOpId, Guid OldParamId), Guid>();
        var parameterMapGlobal = new Dictionary<Guid, Guid>();

        var anyChanged = false;

        foreach (var op in flow.Operators)
        {
            var oldOpId = op.Id;
            if (oldOpId == Guid.Empty || !usedOperators.Add(oldOpId))
            {
                var nextOpId = AllocateUniqueGuid(usedOperators);
                op.Id = nextOpId;
                if (oldOpId != Guid.Empty && !operatorMap.ContainsKey(oldOpId))
                {
                    operatorMap[oldOpId] = nextOpId;
                }

                anyChanged = true;
            }

            foreach (var port in op.InputPorts)
            {
                var oldPortId = port.Id;
                if (oldPortId == Guid.Empty || !usedInputPorts.Add(oldPortId))
                {
                    var nextPortId = AllocateUniqueGuid(usedInputPorts);
                    port.Id = nextPortId;
                    if (oldPortId != Guid.Empty)
                    {
                        inputPortMapByOp[(oldOpId, oldPortId)] = nextPortId;
                        inputPortMapGlobal.TryAdd(oldPortId, nextPortId);
                    }

                    anyChanged = true;
                }
            }

            foreach (var port in op.OutputPorts)
            {
                var oldPortId = port.Id;
                if (oldPortId == Guid.Empty || !usedOutputPorts.Add(oldPortId))
                {
                    var nextPortId = AllocateUniqueGuid(usedOutputPorts);
                    port.Id = nextPortId;
                    if (oldPortId != Guid.Empty)
                    {
                        outputPortMapByOp[(oldOpId, oldPortId)] = nextPortId;
                        outputPortMapGlobal.TryAdd(oldPortId, nextPortId);
                    }

                    anyChanged = true;
                }
            }

            foreach (var param in op.Parameters)
            {
                var oldParamId = param.Id;
                if (oldParamId == Guid.Empty || !usedParameters.Add(oldParamId))
                {
                    var nextParamId = AllocateUniqueGuid(usedParameters);
                    param.Id = nextParamId;
                    if (oldParamId != Guid.Empty)
                    {
                        parameterMapByOp[(oldOpId, oldParamId)] = nextParamId;
                        parameterMapGlobal.TryAdd(oldParamId, nextParamId);
                    }

                    anyChanged = true;
                }
            }
        }

        if (!anyChanged)
        {
            return false;
        }

        foreach (var conn in flow.Connections)
        {
            var oldSourceOp = conn.SourceOperatorId;
            var oldTargetOp = conn.TargetOperatorId;
            var edgeChanged = false;

            if (operatorMap.TryGetValue(oldSourceOp, out var nextSourceOp))
            {
                conn.SourceOperatorId = nextSourceOp;
                edgeChanged = true;
            }

            if (ResolveScoped(oldSourceOp, conn.SourcePortId, outputPortMapByOp, outputPortMapGlobal, out var nextSourcePort))
            {
                conn.SourcePortId = nextSourcePort;
                edgeChanged = true;
            }

            if (operatorMap.TryGetValue(oldTargetOp, out var nextTargetOp))
            {
                conn.TargetOperatorId = nextTargetOp;
                edgeChanged = true;
            }

            if (ResolveScoped(oldTargetOp, conn.TargetPortId, inputPortMapByOp, inputPortMapGlobal, out var nextTargetPort))
            {
                conn.TargetPortId = nextTargetPort;
                edgeChanged = true;
            }

            if (edgeChanged || conn.Id == Guid.Empty)
            {
                conn.Id = Guid.NewGuid();
            }
        }

        var binding = flow.DecisionConfiguration?.FinalDecisionBinding;
        if (binding != null)
        {
            var oldBindingOp = binding.SourceOperatorId;
            if (operatorMap.TryGetValue(oldBindingOp, out var nextBindingOp))
            {
                binding.SourceOperatorId = nextBindingOp;
            }

            if (binding.SourceOutputPortId is { } oldBindingPort &&
                ResolveScoped(oldBindingOp, oldBindingPort, outputPortMapByOp, outputPortMapGlobal, out var nextBindingPort))
            {
                binding.SourceOutputPortId = nextBindingPort;
            }
        }

        if (globalVariables != null)
        {
            foreach (var source in globalVariables.SourceBindings)
            {
                var oldOpId = source.OperatorId;
                if (operatorMap.TryGetValue(oldOpId, out var nextOpId))
                {
                    source.OperatorId = nextOpId;
                }

                if (ResolveScoped(oldOpId, source.OutputPortId, outputPortMapByOp, outputPortMapGlobal, out var nextPortId))
                {
                    source.OutputPortId = nextPortId;
                }
            }

            foreach (var target in globalVariables.TargetBindings)
            {
                var oldOpId = target.OperatorId;
                if (operatorMap.TryGetValue(oldOpId, out var nextOpId))
                {
                    target.OperatorId = nextOpId;
                }

                if (ResolveScoped(oldOpId, target.ParameterId, parameterMapByOp, parameterMapGlobal, out var nextParamId))
                {
                    target.ParameterId = nextParamId;
                }
            }
        }

        return true;
    }

    private static bool ResolveScoped(
        Guid oldOperatorId,
        Guid oldChildId,
        Dictionary<(Guid OldOpId, Guid OldChildId), Guid> scopedMap,
        Dictionary<Guid, Guid> globalMap,
        out Guid nextChildId)
    {
        if (scopedMap.TryGetValue((oldOperatorId, oldChildId), out nextChildId))
        {
            return true;
        }

        return globalMap.TryGetValue(oldChildId, out nextChildId);
    }

    private static Guid AllocateUniqueGuid(HashSet<Guid> used)
    {
        Guid candidate;
        do
        {
            candidate = Guid.NewGuid();
        } while (!used.Add(candidate));

        return candidate;
    }
}
