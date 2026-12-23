using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.AI;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 视觉工具集（共 7 个精简工具，注册名为 PascalCase 方法名）：
/// 通过 AIFunctionFactory.Create 直接暴露给 Microsoft.Agents.AI ChatClientAgent。
/// </summary>
public sealed class AgentV2VisionTools
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly IOperatorFactory _operatorFactory;
    private readonly AgentV2FlowDraftBuilder _draftBuilder;
    private readonly AgentV2SandboxRunner _sandboxRunner;
    private readonly AgentV2SessionState _sessionState;
    private readonly Action<AgentV2ProgressEvent>? _onProgress;

    public AgentV2VisionTools(
        IOperatorFactory operatorFactory,
        AgentV2FlowDraftBuilder draftBuilder,
        AgentV2SandboxRunner sandboxRunner,
        AgentV2SessionState sessionState,
        Action<AgentV2ProgressEvent>? onProgress = null)
    {
        _operatorFactory = operatorFactory;
        _draftBuilder = draftBuilder;
        _sandboxRunner = sandboxRunner;
        _sessionState = sessionState;
        _onProgress = onProgress;
    }

    public IList<AITool> CreateAITools()
    {
        return
        [
            AIFunctionFactory.Create(SearchOperators),
            AIFunctionFactory.Create(GetOperatorSpec),
            AIFunctionFactory.Create(GetCurrentFlow),
            AIFunctionFactory.Create(SetFlowDraft),
            AIFunctionFactory.Create(PatchNodeParameters),
            AIFunctionFactory.Create(RunFlowOnImage),
            AIFunctionFactory.Create(InspectNodeImage)
        ];
    }

    private void Notify(AgentV2ProgressEvent ev)
    {
        _onProgress?.Invoke(ev);
        _sessionState.EmitProgress(ev);
    }

    [Description("查看当前流程草稿（或用户画布上已有流程）的算子列表、连线、当前参数以及本会话已选样本图 ID 列表，便于在现有流程上诊断或局部修改。")]
    public string GetCurrentFlow()
    {
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            "get_current_flow()",
            new { tool = "GetCurrentFlow", label = "读取当前画布流程", detail = "" }));

        var sampleImages = _sessionState.ListSampleImages().Select(img => new
        {
            imageId = img.ImageId,
            fileName = img.NodeName,
            size = $"{img.Width}x{img.Height}",
            isDefault = string.Equals(img.ImageId, _sessionState.DefaultSampleImageId, StringComparison.OrdinalIgnoreCase)
        }).ToList();

        var flow = _sessionState.CurrentFlow;
        if (flow == null || flow.Operators.Count == 0)
        {
            return JsonSerializer.Serialize(new
            {
                hasFlow = false,
                projectId = _sessionState.BoundProjectId,
                availableSampleImages = sampleImages,
                message = "当前画布/草稿为空，请调用 SetFlowDraft 搭建流程。"
            }, JsonOptions);
        }

        var portNames = flow.Operators.ToDictionary(
            op => op.Id,
            op => op.InputPorts.Concat(op.OutputPorts).ToDictionary(p => p.Id, p => p.Name));

        return JsonSerializer.Serialize(new
        {
            hasFlow = true,
            projectId = _sessionState.BoundProjectId,
            flowId = _sessionState.OriginalFlowId ?? flow.Id,
            flowName = flow.Name,
            hasDecisionConfiguration = flow.DecisionConfiguration != null,
            operatorCount = flow.Operators.Count,
            connectionCount = flow.Connections.Count,
            availableSampleImages = sampleImages,
            nodes = flow.GetExecutionOrder().Select(op => new
            {
                alias = _sessionState.GetNodeAlias(op.Id),
                id = op.Id,
                name = op.Name,
                operatorType = op.Type.ToString(),
                isEnabled = op.IsEnabled,
                hasMetadata = op.Metadata is { Count: > 0 },
                parameters = op.Parameters.ToDictionary(p => p.Name, p => p.GetValue())
            }),
            connections = flow.Connections.Select(c => new
            {
                sourceNode = _sessionState.GetNodeAlias(c.SourceOperatorId),
                sourcePort = portNames.TryGetValue(c.SourceOperatorId, out var sp) && sp.TryGetValue(c.SourcePortId, out var sName) ? sName : c.SourcePortId.ToString(),
                targetNode = _sessionState.GetNodeAlias(c.TargetOperatorId),
                targetPort = portNames.TryGetValue(c.TargetOperatorId, out var tp) && tp.TryGetValue(c.TargetPortId, out var tName) ? tName : c.TargetPortId.ToString()
            })
        }, JsonOptions);
    }

    [Description("按关键词或分类检索 ClearVision 可用视觉算子目录。建议先检索再搭建流程，不要盲猜算子名。")]
    public string SearchOperators(
        [Description("搜索关键词，例如 'Blob'、'阈值'、'形态学'、'滤波'、'计数'、'采集'，留空则返回常用纯图像视觉算子摘要")]
        string? query = null,
        [Description("可选分类名过滤，如 ImagePreprocessing、SegmentationAndRegion、Measurement、Acquisition")]
        string? category = null,
        [Description("返回最大条数，默认 20")]
        int limit = 20)
    {
        var searchDetail = string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(query) ? null : $"关键词：{query.Trim()}",
            string.IsNullOrWhiteSpace(category) ? null : $"分类：{category.Trim()}"
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"search_operators(query={query}, category={category})",
            new { tool = "SearchOperators", label = "检索可用视觉算子", detail = searchDetail }));

        var all = _operatorFactory.GetAllMetadata()
            .Where(m => !m.DefaultHidden)
            .ToList();

        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim();
            all = all.Where(m =>
                string.Equals(m.CategoryId.ToString(), cat, StringComparison.OrdinalIgnoreCase) ||
                m.Category.Contains(cat, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var terms = query.Split([' ', ',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            all = all
                .Select(m => (Meta: m, Score: ScoreMetadata(m, terms)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Meta)
                .ToList();
        }

        var items = all
            .Take(Math.Clamp(limit, 1, 40))
            .Select(m => new
            {
                operatorType = m.Type.ToString(),
                displayName = m.DisplayName,
                category = m.CategoryId.ToString(),
                description = m.Description,
                inputPorts = m.InputPorts.Select(p => $"{p.Name}:{p.DataType}{(p.IsRequired ? "*" : "")}").ToArray(),
                outputPorts = m.OutputPorts.Select(p => $"{p.Name}:{p.DataType}").ToArray()
            })
            .ToList();

        return JsonSerializer.Serialize(new { totalMatched = all.Count, operators = items }, JsonOptions);
    }

    [Description("查询一个或多个算子的完整输入/输出端口定义、参数（名称、数据类型、默认值、范围、枚举值）及参数生效依赖规则。支持逗号分隔批量查询，例如 'ImageAcquisition, Thresholding, BlobAnalysis' 以节省轮次。")]
    public string GetOperatorSpec(
        [Description("算子枚举类型名，支持单个（如 BlobAnalysis）或逗号分隔多个（如 'ImageAcquisition, Filtering, Thresholding, MorphologicalOperation, BlobAnalysis'）")]
        string operatorType)
    {
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"get_operator_spec({operatorType})",
            new { tool = "GetOperatorSpec", label = "查询算子端口与参数规格", detail = (operatorType ?? string.Empty).Trim() }));

        var allRequested = (operatorType ?? string.Empty)
            .Split([',', '，', ';', '；', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        const int MaxBatchSpecCount = 8;
        var names = allRequested.Take(MaxBatchSpecCount).ToList();
        var omittedOperators = allRequested.Skip(MaxBatchSpecCount).ToList();

        if (allRequested.Count <= 1)
        {
            var singleName = names.FirstOrDefault() ?? operatorType;
            if (!Enum.TryParse<OperatorType>(singleName?.Trim(), ignoreCase: true, out var parsed) ||
                _operatorFactory.GetMetadata(OperatorTypeAliasResolver.Resolve(parsed)) is not { } meta)
            {
                return JsonSerializer.Serialize(new
                {
                    found = false,
                    error = $"未找到算子类型 '{operatorType}'，请先调用 SearchOperators。"
                }, JsonOptions);
            }

            return JsonSerializer.Serialize(BuildOperatorSpecDto(meta), JsonOptions);
        }

        var foundSpecs = new List<object>();
        var notFound = new List<string>();
        foreach (var rawName in names)
        {
            if (Enum.TryParse<OperatorType>(rawName, ignoreCase: true, out var parsed) &&
                _operatorFactory.GetMetadata(OperatorTypeAliasResolver.Resolve(parsed)) is { } meta)
            {
                foundSpecs.Add(BuildOperatorSpecDto(meta));
            }
            else
            {
                notFound.Add(rawName);
            }
        }

        return JsonSerializer.Serialize(new
        {
            found = foundSpecs.Count > 0,
            count = foundSpecs.Count,
            truncated = omittedOperators.Count > 0,
            omittedOperators,
            notFound,
            operators = foundSpecs
        }, JsonOptions);
    }

    private static object BuildOperatorSpecDto(OperatorMetadata meta)
    {
        var constraintsByParam = meta.ParameterConstraints
            .GroupBy(c => c.Parameter, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        return new
        {
            found = true,
            operatorType = meta.Type.ToString(),
            displayName = meta.DisplayName,
            description = meta.Description,
            inputPorts = meta.InputPorts.Select(p => new
            {
                p.Name,
                p.DisplayName,
                dataType = p.DataType.ToString(),
                p.IsRequired,
                p.Description
            }),
            outputPorts = meta.OutputPorts.Select(p => new
            {
                p.Name,
                p.DisplayName,
                dataType = p.DataType.ToString(),
                p.Description
            }),
            parameters = meta.Parameters.Select(p => new
            {
                p.Name,
                p.DisplayName,
                p.DataType,
                p.DefaultValue,
                p.MinValue,
                p.MaxValue,
                p.IsRequired,
                p.Description,
                options = p.Options?.Select(o => $"{o.Value}({o.Label})").ToArray(),
                constraints = constraintsByParam.TryGetValue(p.Name, out var cList)
                    ? cList.Select(FormatConstraintSummary).ToArray()
                    : null
            })
        };
    }

    private static object FormatConstraintSummary(OperatorParameterConstraint c)
    {
        return new
        {
            reasonCode = c.ReasonCode,
            deprecated = c.Deprecated ? (bool?)true : null,
            aliasFor = c.AliasFor,
            requiredWhen = FormatConditionSet(c.RequiredWhen),
            enabledWhen = FormatConditionSet(c.EnabledWhen),
            disabledWhen = FormatConditionSet(c.DisabledWhen),
            ignoredWhen = FormatConditionSet(c.IgnoredWhen)
        };
    }

    private static string? FormatConditionSet(OperatorParameterConditionSet? set)
    {
        if (set == null)
        {
            return null;
        }

        var parts = new List<string>();
        if (set.All is { Count: > 0 })
        {
            parts.Add("ALL(" + string.Join(" && ", set.All.Select(FormatCondition)) + ")");
        }
        if (set.Any is { Count: > 0 })
        {
            parts.Add("ANY(" + string.Join(" || ", set.Any.Select(FormatCondition)) + ")");
        }
        return parts.Count > 0 ? string.Join(" && ", parts) : null;
    }

    private static string FormatCondition(OperatorParameterCondition cond)
        => cond.Value != null ? $"{cond.Parameter} {cond.Comparison} {cond.Value}" : $"{cond.Parameter} {cond.Comparison}";

    [Description("创建或替换当前沙盒流程草稿。建图会经过 ClearVision 的端口类型、重复连线与环路检查，若有错误会精确返回原因。")]
    public string SetFlowDraft(
        [Description("节点列表 JSON 数组，每项包含 alias(短英文ID), operatorType, name(可选中文名), parameters(可选参数字典)。示例: [{\"alias\":\"acq\",\"operatorType\":\"ImageAcquisition\"},{\"alias\":\"th\",\"operatorType\":\"Thresholding\",\"parameters\":{\"Threshold\":128}},{\"alias\":\"blob\",\"operatorType\":\"BlobAnalysis\"}]")]
        string nodesJson,
        [Description("连线列表 JSON 数组，每项包含 sourceNode(别名), sourcePort(输出端口名), targetNode(别名), targetPort(输入端口名)。示例: [{\"sourceNode\":\"acq\",\"sourcePort\":\"Image\",\"targetNode\":\"th\",\"targetPort\":\"Image\"}]")]
        string connectionsJson,
        [Description("可选流程名称")]
        string? flowName = null)
    {
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            "set_flow_draft(...)",
            new { tool = "SetFlowDraft", label = "构建视觉流程草稿", detail = string.IsNullOrWhiteSpace(flowName) ? "" : flowName.Trim() }));

        List<DraftNodeInput>? nodes;
        List<DraftConnectionInput>? connections;
        try
        {
            var opts = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            };
            nodes = JsonSerializer.Deserialize<List<DraftNodeInput>>(nodesJson, opts);
            connections = string.IsNullOrWhiteSpace(connectionsJson)
                ? []
                : JsonSerializer.Deserialize<List<DraftConnectionInput>>(connectionsJson, opts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                errors = new[] { $"JSON 解析失败（请检查字段名，节点仅接受 alias/operatorType/name/parameters，连线仅接受 sourceNode/sourcePort/targetNode/targetPort）: {ex.Message}" }
            }, JsonOptions);
        }

        var result = _draftBuilder.BuildDraft(
            nodes ?? [],
            connections ?? [],
            _sessionState,
            string.IsNullOrWhiteSpace(flowName) ? "AI 视觉检测流程" : flowName.Trim());

        if (!result.Success || result.Flow == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                errors = result.Errors,
                warnings = result.Warnings
            }, JsonOptions);
        }

        var summary = result.Flow.Operators.Select(op => new
        {
            alias = _sessionState.GetNodeAlias(op.Id),
            id = op.Id,
            name = op.Name,
            operatorType = op.Type.ToString(),
            parameters = op.Parameters.ToDictionary(p => p.Name, p => p.GetValue())
        }).ToList();

        var effectiveParams = AgentV2FlowDraftBuilder.BuildEffectiveNonDefaultParameters(result.Flow, _sessionState);

        Notify(new AgentV2ProgressEvent(
            "flow_draft_updated",
            $"草稿已构建 (v{_sessionState.DraftBuildRevision})：{result.Flow.Operators.Count} 个算子，{result.Flow.Connections.Count} 条连线",
            new
            {
                draftRevision = _sessionState.DraftBuildRevision,
                operatorCount = result.Flow.Operators.Count,
                connectionCount = result.Flow.Connections.Count,
                nodes = summary,
                effectiveParameters = effectiveParams,
                warnings = result.Warnings
            }));

        return JsonSerializer.Serialize(new
        {
            success = true,
            draftRevision = _sessionState.DraftBuildRevision,
            operatorCount = result.Flow.Operators.Count,
            connectionCount = result.Flow.Connections.Count,
            nodes = summary,
            effectiveParameters = effectiveParams,
            warnings = result.Warnings
        }, JsonOptions);
    }

    [Description("局部修改当前流程中某个节点的参数（用于看结果图后微调阈值、MinArea、滤波核大小等），无需重建整条流程。")]
    public string PatchNodeParameters(
        [Description("节点别名（如 'blob'）或节点名称/GUID")]
        string nodeRef,
        [Description("要修改的参数键值 JSON 对象，例如 {\"MinArea\": 600, \"MinCircularity\": 0.5}")]
        string parametersJson)
    {
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"patch_node_parameters({nodeRef}, {parametersJson})",
            new { tool = "PatchNodeParameters", label = $"调整节点参数 · {nodeRef}", detail = nodeRef }));

        Dictionary<string, JsonElement>? parameters;
        try
        {
            parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(parametersJson);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { success = false, errors = new[] { $"parametersJson 解析失败: {ex.Message}" } }, JsonOptions);
        }

        if (parameters == null || parameters.Count == 0)
        {
            return JsonSerializer.Serialize(new { success = false, errors = new[] { "parametersJson 不能为空对象。" } }, JsonOptions);
        }

        var (success, changes, errors, warnings) = _draftBuilder.PatchNodeParameters(_sessionState, nodeRef, parameters);

        if (success && changes.Count > 0)
        {
            foreach (var c in changes)
            {
                Notify(new AgentV2ProgressEvent(
                    "parameter_changed",
                    $"参数变更: {c.NodeName}({c.NodeAlias}).{c.ParameterName}: {c.OldValue} -> {c.NewValue}",
                    c));
            }
        }

        return JsonSerializer.Serialize(new
        {
            success,
            changes = changes.Select(c => new
            {
                c.StepIndex,
                c.NodeAlias,
                c.NodeName,
                c.ParameterName,
                c.OldValue,
                c.NewValue,
                c.DraftRevision
            }),
            errors,
            warnings
        }, JsonOptions);
    }

    [Description("在后台无副作用沙盒中拿本会话已选样本图执行当前流程，返回每个节点的执行状态、耗时与关键数值输出（如 BlobCount、各 Blob 面积），并自动把最终可视化标注图回传给你亲自查看。仅接受本会话已选图片的 imageId，不接受本地路径。")]
    public async Task<string> RunFlowOnImage(
        [Description("可选：本会话已选/已上传样本图的 imageId（不接受磁盘路径）；留空则自动使用本会话默认样本图")]
        string? sampleImageId = null,
        [Description("可选：只运行到指定节点别名即停止")]
        string? stopAtNodeRef = null,
        CancellationToken cancellationToken = default)
    {
        var requestedIdLabel = string.IsNullOrWhiteSpace(sampleImageId)
            ? (_sessionState.DefaultSampleImageId ?? "default")
            : sampleImageId.Trim();

        var runDetail = string.IsNullOrWhiteSpace(stopAtNodeRef)
            ? $"样本 {requestedIdLabel}"
            : $"样本 {requestedIdLabel} · 截断至 {stopAtNodeRef.Trim()}";
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"run_flow_on_image(imageId={requestedIdLabel}, stopAt={stopAtNodeRef})",
            new { tool = "RunFlowOnImage", label = "沙盒试跑当前流程", detail = runDetail }));

        if (_sessionState.CurrentFlow == null)
        {
            return JsonSerializer.Serialize(new { success = false, error = "当前没有流程草稿，请先调用 SetFlowDraft。" }, JsonOptions);
        }

        if (!_sessionState.TryResolveSessionSampleImage(sampleImageId, out var sampleArtifact, out var resolveError) ||
            sampleArtifact == null)
        {
            return JsonSerializer.Serialize(new { success = false, error = resolveError ?? "无效的样本图 ID。" }, JsonOptions);
        }

        Guid? stopAtId = null;
        if (!string.IsNullOrWhiteSpace(stopAtNodeRef))
        {
            if (!_sessionState.TryResolveNodeId(stopAtNodeRef, out var resolved))
            {
                return JsonSerializer.Serialize(new { success = false, error = $"找不到目标停止节点 '{stopAtNodeRef}'。" }, JsonOptions);
            }
            stopAtId = resolved;
        }

        var record = await _sandboxRunner.RunAsync(
            _sessionState,
            _sessionState.CurrentFlow,
            sampleArtifact.FilePath,
            stopAtId,
            enqueueVisualObservation: true,
            cancellationToken);

        Notify(new AgentV2ProgressEvent(
            "sandbox_run_completed",
            $"沙盒执行 #{record.RunIndex}: {(record.IsSuccess ? "成功" : "失败")} ({record.ExecutionTimeMs}ms)，产出 {record.Images.Count} 张图像",
            record));

        return JsonSerializer.Serialize(new
        {
            runIndex = record.RunIndex,
            sampleImageId = sampleArtifact.ImageId,
            success = record.IsSuccess,
            executionTimeMs = record.ExecutionTimeMs,
            errorMessage = record.ErrorMessage,
            skippedSideEffectNodes = record.SkippedSideEffectNodes,
            nodes = record.Nodes.Select(n => new
            {
                n.NodeAlias,
                n.NodeName,
                operatorType = n.OperatorType.ToString(),
                n.IsSuccess,
                n.ExecutionTimeMs,
                n.ErrorMessage,
                n.Outputs
            }),
            images = record.Images.Select(i => new
            {
                i.ImageId,
                i.NodeAlias,
                i.NodeName,
                role = i.Role.ToString(),
                i.SourceKey,
                size = $"{i.Width}x{i.Height}",
                i.Note
            }),
            visualObservationHint = "已自动将最新可视化标注图/输出图附在紧随其后的观察消息中供你查看；如需查看其他中间节点图像，可调用 InspectNodeImage。"
        }, JsonOptions);
    }

    [Description("把最近一次沙盒执行中任意指定中间节点的输出图（或输入图）发送给你亲自查看，用于排查二值化、滤波或形态学环节的效果。")]
    public string InspectNodeImage(
        [Description("节点别名（如 'th'）或节点名称")]
        string nodeRef,
        [Description("可选图像角色：RenderedOverlay、ActualOutput 或 Input，默认优先返回 ActualOutput/RenderedOverlay")]
        string? role = null)
    {
        var inspectDetail = string.IsNullOrWhiteSpace(role) ? nodeRef : $"{nodeRef} ({role.Trim()})";
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"inspect_node_image({nodeRef}, role={role})",
            new { tool = "InspectNodeImage", label = $"查看中间节点图像 · {nodeRef}", detail = inspectDetail }));

        var lastRun = _sessionState.RunHistory.LastOrDefault();
        if (lastRun == null)
        {
            return JsonSerializer.Serialize(new { success = false, error = "尚未执行过 RunFlowOnImage。" }, JsonOptions);
        }

        if (!_sessionState.TryResolveNodeId(nodeRef, out var nodeId))
        {
            return JsonSerializer.Serialize(new { success = false, error = $"找不到节点 '{nodeRef}'。" }, JsonOptions);
        }

        var candidates = lastRun.Images.Where(i => i.NodeId == nodeId).ToList();
        if (candidates.Count == 0)
        {
            return JsonSerializer.Serialize(new { success = false, error = $"节点 '{nodeRef}' 在最近一次运行中没有产出任何图像（可能为纯数据算子或未执行）。" }, JsonOptions);
        }

        AgentV2ImageArtifact? picked = null;
        if (!string.IsNullOrWhiteSpace(role) && Enum.TryParse<AgentV2ImageRole>(role.Trim(), ignoreCase: true, out var parsedRole))
        {
            picked = candidates.FirstOrDefault(i => i.Role == parsedRole);
        }

        picked ??= candidates.FirstOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay)
                   ?? candidates.FirstOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput)
                   ?? candidates.First();

        _sessionState.PendingVisualObservations.Enqueue(picked);
        return JsonSerializer.Serialize(new
        {
            success = true,
            queuedImageId = picked.ImageId,
            role = picked.Role.ToString(),
            nodeAlias = picked.NodeAlias,
            sourceKey = picked.SourceKey,
            note = "图像已加入下一轮视觉观察消息，请查看图像内容。"
        }, JsonOptions);
    }

    private static int ScoreMetadata(OperatorMetadata meta, string[] terms)
    {
        var score = 0;
        foreach (var term in terms)
        {
            if (meta.Type.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)) score += 10;
            if (meta.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 8;
            if (meta.Keywords != null && meta.Keywords.Any(k => k.Contains(term, StringComparison.OrdinalIgnoreCase))) score += 6;
            if (meta.Description.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 4;
            if (meta.Category.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                meta.CategoryId.ToString().Contains(term, StringComparison.OrdinalIgnoreCase)) score += 3;
        }
        return score;
    }
}
