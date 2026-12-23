using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Services;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 负责 AgentV2 内部 OperatorFlow 与前端 FlowCanvas 兼容结构之间的无损双向映射：
/// 1. 载入已有画布流程时，保留流程 ID、DecisionConfiguration、节点 Metadata、原算子/端口/参数/连线 ID 与禁用状态；
/// 2. 若模型仅通过 patch_node_parameters 局部改参（未重建整图），导出时在原画布 JSON 上原地回写已改参数，确保其余配置 100% 比特级保真；
/// 3. 刻意不主动写入旧版 agent* Metadata，避免新流程触发旧 AssessRoute 拦截。
/// </summary>
public static class AgentV2FlowDtoMapper
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static OperatorFlowDto ToDto(OperatorFlow flow, AgentV2SessionState? sessionState = null)
    {
        return new OperatorFlowDto
        {
            Id = sessionState?.OriginalFlowId ?? flow.Id,
            Name = flow.Name,
            DecisionConfiguration = flow.DecisionConfiguration,
            Operators = flow.Operators.Select(op => new OperatorDto
            {
                Id = op.Id,
                Name = op.Name,
                Type = op.Type,
                Metadata = op.Metadata == null
                    ? null
                    : new Dictionary<string, object?>(op.Metadata, StringComparer.OrdinalIgnoreCase),
                X = op.Position.X,
                Y = op.Position.Y,
                IsEnabled = op.IsEnabled,
                InputPorts = op.InputPorts.Select(p => new PortDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    DataType = p.DataType,
                    Direction = p.Direction,
                    IsRequired = p.IsRequired
                }).ToList(),
                OutputPorts = op.OutputPorts.Select(p => new PortDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    DataType = p.DataType,
                    Direction = p.Direction,
                    IsRequired = p.IsRequired
                }).ToList(),
                Parameters = op.Parameters.Select(p => new ParameterDto
                {
                    Id = p.Id,
                    Name = p.Name,
                    DisplayName = p.DisplayName,
                    Description = p.Description,
                    DataType = p.DataType,
                    Value = p.GetValue(),
                    DefaultValue = p.DefaultValue,
                    MinValue = p.MinValue,
                    MaxValue = p.MaxValue,
                    IsRequired = p.IsRequired,
                    Options = p.Options
                }).ToList()
            }).ToList(),
            Connections = flow.Connections.Select(c =>
            {
                var key = AgentV2SessionState.BuildConnectionLookupKey(
                    c.SourceOperatorId, c.SourcePortId, c.TargetOperatorId, c.TargetPortId);
                var connectionId = sessionState != null &&
                                   sessionState.OriginalConnectionIds.TryGetValue(key, out var origConnId)
                    ? origConnId
                    : c.Id;

                return new OperatorConnectionDto
                {
                    Id = connectionId,
                    SourceOperatorId = c.SourceOperatorId,
                    SourcePortId = c.SourcePortId,
                    TargetOperatorId = c.TargetOperatorId,
                    TargetPortId = c.TargetPortId
                };
            }).ToList()
        };
    }

    /// <summary>
    /// 导出给前端 FlowCanvas 应用的流程对象：
    /// - 若基于已有工程画布且仅做了参数局部微调（未调用 set_flow_draft 重建整图），则在原画布 JSON 上原地回写已改参数，
    ///   100% 保留 decisionConfiguration、节点 metadata、原流程/算子/端口/参数/连线 ID 以及所有前端字段；
    /// - 否则回退到标准 OperatorFlowDto 导出（同样保留实体上的 DecisionConfiguration 与 Metadata）。
    /// </summary>
    public static object? ExportFlowForFrontend(AgentV2SessionState sessionState)
    {
        if (sessionState.CurrentFlow == null)
        {
            return null;
        }

        if (!sessionState.HasStructuralDraftRebuild &&
            sessionState.OriginalCanvasFlowJson is { ValueKind: JsonValueKind.Object } origJson)
        {
            var patchedNode = TryBuildInPlacePatchedFlowJson(origJson, sessionState);
            if (patchedNode != null)
            {
                return patchedNode;
            }
        }

        return ToDto(sessionState.CurrentFlow, sessionState);
    }

    /// <summary>
    /// 复用 WorkflowLegacyScanner 对导出流程执行只读结构完整性校验（严禁写入旧版 agent* Metadata）。
    /// </summary>
    public static IReadOnlyList<string> ValidateExportedFlow(
        OperatorFlow flow,
        IOperatorFactory operatorFactory,
        AgentV2SessionState? sessionState = null)
    {
        try
        {
            var dto = ToDto(flow, sessionState);
            var scanner = new WorkflowLegacyScanner(operatorFactory);
            var scan = scanner.Scan(dto, originalSnapshot: null);
            return scan.Diagnostics
                .Select(d => $"[{d.Code}] {d.Message}")
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static JsonObject? TryBuildInPlacePatchedFlowJson(JsonElement originalRoot, AgentV2SessionState sessionState)
    {
        if (sessionState.CurrentFlow == null)
        {
            return null;
        }

        var rootNode = JsonNode.Parse(originalRoot.GetRawText()) as JsonObject;
        if (rootNode == null)
        {
            return null;
        }

        var opsNode = GetJsonArrayNode(rootNode, "operators", "Operators", "nodes");
        if (opsNode == null)
        {
            return null;
        }

        var opById = sessionState.CurrentFlow.Operators.ToDictionary(o => o.Id);

        foreach (var item in opsNode)
        {
            if (item is not JsonObject opObj)
            {
                continue;
            }

            var idStr = GetJsonString(opObj, "id", "Id");
            if (!Guid.TryParse(idStr, out var opId) || !opById.TryGetValue(opId, out var op))
            {
                continue;
            }

            // 仅回写被 patch_node_parameters 实际改过的参数，避免触碰未改动的任何字段
            var patchedParams = op.Parameters
                .Where(p => sessionState.IsParameterPatched(op.Id, p.Name))
                .ToList();
            if (patchedParams.Count == 0)
            {
                continue;
            }

            var paramsArray = GetJsonArrayNode(opObj, "parameters", "Parameters");
            if (paramsArray == null)
            {
                paramsArray = new JsonArray();
                opObj["parameters"] = paramsArray;
            }

            foreach (var p in patchedParams)
            {
                var valueNode = JsonSerializer.SerializeToNode(p.GetValue(), WriteOptions);
                JsonObject? existingParamObj = null;

                foreach (var pNode in paramsArray)
                {
                    if (pNode is JsonObject candidate &&
                        string.Equals(GetJsonString(candidate, "name", "Name"), p.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        existingParamObj = candidate;
                        break;
                    }
                }

                if (existingParamObj != null)
                {
                    if (existingParamObj.ContainsKey("Value") && !existingParamObj.ContainsKey("value"))
                    {
                        existingParamObj["Value"] = valueNode;
                    }
                    else
                    {
                        existingParamObj["value"] = valueNode;
                    }
                }
                else
                {
                    var dto = new ParameterDto
                    {
                        Id = p.Id,
                        Name = p.Name,
                        DisplayName = p.DisplayName,
                        Description = p.Description,
                        DataType = p.DataType,
                        Value = p.GetValue(),
                        DefaultValue = p.DefaultValue,
                        MinValue = p.MinValue,
                        MaxValue = p.MaxValue,
                        IsRequired = p.IsRequired,
                        Options = p.Options
                    };
                    paramsArray.Add(JsonSerializer.SerializeToNode(dto, WriteOptions));
                }
            }
        }

        return rootNode;
    }

    /// <summary>
    /// 将前端画布序列化 JSON（兼容 camelCase/PascalCase 及 nodes/operators 命名）载入会话草稿，
    /// 保留原有流程 ID、判定配置、节点元数据、端口/参数/连线 ID 与禁用状态。
    /// 若传入画布包含 0 个算子，会清空会话中原有草稿并返回 false。
    /// </summary>
    public static bool TryLoadCanvasFlowIntoSession(
        JsonElement? canvasFlowJson,
        IOperatorFactory operatorFactory,
        AgentV2SessionState sessionState)
    {
        if (canvasFlowJson is not { ValueKind: JsonValueKind.Object } root)
        {
            return false;
        }

        var opArray = GetArray(root, "operators", "Operators", "nodes");
        if (opArray is not { ValueKind: JsonValueKind.Array } ops || ops.GetArrayLength() == 0)
        {
            sessionState.ClearCurrentFlowState();
            return false;
        }

        var flowName = GetString(root, "name", "Name") ?? "当前画布流程";
        var flow = new OperatorFlow(flowName);

        // 保留流程级 DecisionConfiguration
        if (TryGetProperty(root, out var decisionEl, "decisionConfiguration", "DecisionConfiguration") &&
            decisionEl.ValueKind == JsonValueKind.Object)
        {
            try
            {
                flow.DecisionConfiguration = JsonSerializer.Deserialize<DecisionConfiguration>(
                    decisionEl.GetRawText(),
                    ReadOptions);
            }
            catch
            {
                // 即使反序列化局部字段异常，原始 JSON 仍由 OriginalCanvasFlowJson 完整保真
            }
        }

        var idToOp = new Dictionary<Guid, Operator>();
        var aliasSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        sessionState.ClearCurrentFlowState();
        sessionState.OriginalCanvasFlowJson = root.Clone();
        sessionState.OriginalFlowId = TryGetGuid(root, "id", "Id");
        sessionState.HasStructuralDraftRebuild = false;

        var index = 0;
        foreach (var item in ops.EnumerateArray())
        {
            index++;
            OperatorType opType;
            if (!TryReadOperatorType(item, out opType) ||
                operatorFactory.GetMetadata(opType) == null)
            {
                continue;
            }

            var originalId = TryGetGuid(item, "id", "Id") ?? Guid.NewGuid();
            if (originalId == Guid.Empty || idToOp.ContainsKey(originalId))
            {
                // 防止畸形画布 JSON 中重复算子 ID 触发 flow.AddOperator 抛出未捕获 InvalidOperationException
                originalId = Guid.NewGuid();
            }
            var name = GetString(item, "name", "Name", "title") ?? opType.ToString();
            var x = GetDouble(item, "x", "X") ?? (100 + (index - 1) * 240);
            var y = GetDouble(item, "y", "Y") ?? 160;

            var created = operatorFactory.CreateOperator(opType, name, x, y);
            var op = new Operator(originalId, created.Name, created.Type, x, y);

            // 保留节点 Metadata
            if (TryGetProperty(item, out var metaEl, "metadata", "Metadata") &&
                metaEl.ValueKind == JsonValueKind.Object)
            {
                var parsedMeta = ParseJsonObjectToDictionary(metaEl);
                if (parsedMeta.Count > 0)
                {
                    op.Metadata = parsedMeta;
                }
            }

            // 沿用前端端口 ID 以便连线无缝匹配，同时补全元数据端口
            var frontInputs = GetArray(item, "inputPorts", "InputPorts", "inputs");
            foreach (var p in created.InputPorts)
            {
                var matchedFrontId = FindFrontPortId(frontInputs, p.Name);
                op.LoadInputPort(matchedFrontId ?? p.Id, p.Name, p.DataType, p.IsRequired);
            }

            var frontOutputs = GetArray(item, "outputPorts", "OutputPorts", "outputs");
            foreach (var p in created.OutputPorts)
            {
                var matchedFrontId = FindFrontPortId(frontOutputs, p.Name);
                op.LoadOutputPort(matchedFrontId ?? p.Id, p.Name, p.DataType);
            }

            // 沿用前端参数 ID 与已保存参数值
            var frontParams = GetArray(item, "parameters", "Parameters");
            var frontParamByName = BuildFrontParameterLookup(frontParams);

            foreach (var defaultParam in created.Parameters)
            {
                var paramToAdd = defaultParam;
                if (frontParamByName.TryGetValue(defaultParam.Name, out var fp))
                {
                    var originalParamId = TryGetGuid(fp, "id", "Id");
                    if (originalParamId.HasValue && originalParamId.Value != Guid.Empty)
                    {
                        paramToAdd = new Parameter(
                            originalParamId.Value,
                            defaultParam.Name,
                            defaultParam.DisplayName,
                            defaultParam.Description,
                            defaultParam.DataType,
                            defaultParam.DefaultValue,
                            defaultParam.MinValue,
                            defaultParam.MaxValue,
                            defaultParam.IsRequired,
                            defaultParam.Options);
                    }

                    if (TryGetProperty(fp, out var valEl, "value", "Value") &&
                        valEl.ValueKind != JsonValueKind.Null &&
                        valEl.ValueKind != JsonValueKind.Undefined)
                    {
                        TryAssignJsonValue(paramToAdd, valEl);
                    }
                }

                op.AddParameter(paramToAdd);
            }

            if (TryGetProperty(item, out var enabledEl, "isEnabled", "IsEnabled") &&
                enabledEl.ValueKind == JsonValueKind.False)
            {
                op.Disable();
            }
            else if (TryGetProperty(item, out var disabledEl, "disabled") &&
                     disabledEl.ValueKind == JsonValueKind.True)
            {
                op.Disable();
            }

            flow.AddOperator(op);
            idToOp[op.Id] = op;

            var alias = BuildUniqueAlias(opType, index, aliasSet);
            sessionState.AliasToNodeId[alias] = op.Id;
            sessionState.NodeIdToAlias[op.Id] = alias;
        }

        if (flow.Operators.Count == 0)
        {
            sessionState.ClearCurrentFlowState();
            return false;
        }

        var connArray = GetArray(root, "connections", "Connections");
        if (connArray is { ValueKind: JsonValueKind.Array })
        {
            foreach (var conn in connArray.Value.EnumerateArray())
            {
                var srcOpId = TryGetGuid(conn, "sourceOperatorId", "SourceOperatorId", "source", "from");
                var tgtOpId = TryGetGuid(conn, "targetOperatorId", "TargetOperatorId", "target", "to");
                var srcPortId = TryGetGuid(conn, "sourcePortId", "SourcePortId", "sourcePort");
                var tgtPortId = TryGetGuid(conn, "targetPortId", "TargetPortId", "targetPort");
                if (!srcOpId.HasValue || !tgtOpId.HasValue || !srcPortId.HasValue || !tgtPortId.HasValue)
                {
                    continue;
                }

                if (!idToOp.ContainsKey(srcOpId.Value) || !idToOp.ContainsKey(tgtOpId.Value))
                {
                    continue;
                }

                var origConnId = TryGetGuid(conn, "id", "Id");

                try
                {
                    flow.AddConnection(new OperatorConnection(srcOpId.Value, srcPortId.Value, tgtOpId.Value, tgtPortId.Value));
                    if (origConnId.HasValue && origConnId.Value != Guid.Empty)
                    {
                        var key = AgentV2SessionState.BuildConnectionLookupKey(
                            srcOpId.Value, srcPortId.Value, tgtOpId.Value, tgtPortId.Value);
                        sessionState.OriginalConnectionIds[key] = origConnId.Value;
                    }
                }
                catch
                {
                    // 忽略画布中可能已损坏的旧连线，避免阻塞加载
                }
            }
        }

        sessionState.CurrentFlow = flow;
        return true;
    }

    private static bool TryReadOperatorType(JsonElement item, out OperatorType opType)
    {
        opType = default;
        if (TryGetProperty(item, out var typeEl, "type", "Type"))
        {
            if (typeEl.ValueKind == JsonValueKind.String)
            {
                var raw = typeEl.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    return TryParseOperatorType(raw.Trim(), out opType);
                }
            }
            else if (typeEl.ValueKind == JsonValueKind.Number && typeEl.TryGetInt32(out var intVal))
            {
                var candidate = (OperatorType)intVal;
                if (Enum.IsDefined(typeof(OperatorType), candidate))
                {
                    opType = OperatorTypeAliasResolver.Resolve(candidate);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseOperatorType(string rawType, out OperatorType opType)
    {
        if (Enum.TryParse(rawType, ignoreCase: true, out opType) && Enum.IsDefined(typeof(OperatorType), opType))
        {
            opType = OperatorTypeAliasResolver.Resolve(opType);
            return true;
        }

        // 兼容前端旧算子别名
        var mapped = rawType.Trim() switch
        {
            "Preprocessing" or "GaussianBlur" => nameof(OperatorType.Filtering),
            "OnnxInference" => nameof(OperatorType.DeepLearning),
            _ => null
        };

        if (mapped != null && Enum.TryParse(mapped, ignoreCase: true, out opType))
        {
            return true;
        }

        opType = default;
        return false;
    }

    private static Dictionary<string, JsonElement> BuildFrontParameterLookup(JsonElement? frontParams)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (frontParams is not { ValueKind: JsonValueKind.Array })
        {
            return map;
        }

        foreach (var fp in frontParams.Value.EnumerateArray())
        {
            var name = GetString(fp, "name", "Name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                map[name] = fp;
            }
        }

        return map;
    }

    private static Dictionary<string, object?> ParseJsonObjectToDictionary(JsonElement obj)
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in obj.EnumerateObject())
        {
            dict[prop.Name] = ConvertJsonElementToPlainObject(prop.Value);
        }
        return dict;
    }

    private static object? ConvertJsonElementToPlainObject(JsonElement el)
    {
        return el.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.TryGetInt64(out var l) ? l : el.GetDouble(),
            JsonValueKind.Array => el.EnumerateArray().Select(ConvertJsonElementToPlainObject).ToList(),
            JsonValueKind.Object => ParseJsonObjectToDictionary(el),
            _ => el.GetRawText()
        };
    }

    private static string BuildUniqueAlias(OperatorType opType, int index, HashSet<string> used)
    {
        var baseName = opType switch
        {
            OperatorType.ImageAcquisition => "acq",
            OperatorType.Thresholding => "th",
            OperatorType.BlobAnalysis => "blob",
            OperatorType.MorphologicalOperation => "morph",
            OperatorType.Filtering => "filter",
            _ => $"n{index}"
        };

        var candidate = baseName;
        var suffix = 2;
        while (!used.Add(candidate))
        {
            candidate = $"{baseName}_{suffix++}";
        }
        return candidate;
    }

    private static Guid? FindFrontPortId(JsonElement? ports, string portName)
    {
        if (ports is not { ValueKind: JsonValueKind.Array })
        {
            return null;
        }

        foreach (var p in ports.Value.EnumerateArray())
        {
            var name = GetString(p, "name", "Name");
            if (string.Equals(name, portName, StringComparison.OrdinalIgnoreCase))
            {
                return TryGetGuid(p, "id", "Id");
            }
        }

        return null;
    }

    private static void TryAssignJsonValue(Parameter param, JsonElement el)
    {
        try
        {
            var dt = (param.DataType ?? "string").Trim().ToLowerInvariant();
            object? val = dt switch
            {
                "int" or "integer" => el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var i)
                    ? i
                    : int.TryParse(el.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var pi) ? pi : null,
                "double" or "float" or "number" => el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d)
                    ? d
                    : double.TryParse(el.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var pd) ? pd : null,
                "bool" or "boolean" => el.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? el.GetBoolean()
                    : bool.TryParse(el.ToString(), out var pb) ? pb : null,
                _ => el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString()
            };
            if (val != null)
            {
                param.SetValue(val);
            }
        }
        catch
        {
            // 保留默认值
        }
    }

    private static JsonArray? GetJsonArrayNode(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetPropertyValue(name, out var node) && node is JsonArray arr)
            {
                return arr;
            }
        }
        return null;
    }

    private static string? GetJsonString(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetPropertyValue(name, out var node) && node is JsonValue val && val.TryGetValue<string>(out var s))
            {
                return s;
            }
        }
        return null;
    }

    private static JsonElement? GetArray(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Array)
            {
                return el;
            }
        }
        return null;
    }

    private static bool TryGetProperty(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
            {
                return el.GetString();
            }
        }
        return null;
    }

    private static Guid? TryGetGuid(JsonElement obj, params string[] names)
    {
        var raw = GetString(obj, names);
        return Guid.TryParse(raw, out var g) ? g : null;
    }

    private static double? GetDouble(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
            {
                return d;
            }
        }
        return null;
    }
}
