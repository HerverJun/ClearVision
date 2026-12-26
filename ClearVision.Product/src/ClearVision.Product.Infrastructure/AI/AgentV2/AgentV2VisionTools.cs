using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.AI;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 视觉工具集（共 11 个精简工具，注册名为 PascalCase 方法名）：
/// 通过 AIFunctionFactory.Create 直接暴露给 Microsoft.Agents.AI ChatClientAgent。
/// </summary>
public sealed class AgentV2VisionTools
{
    private const ExecutionSideEffect IoNodeSideEffects =
        ExecutionSideEffect.DeviceRead |
        ExecutionSideEffect.DeviceWrite |
        ExecutionSideEffect.NetworkRead |
        ExecutionSideEffect.NetworkWrite |
        ExecutionSideEffect.FileWrite;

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
    private readonly AgentV2DeviceCatalogProvider? _deviceCatalogProvider;
    private readonly AgentV2RobustnessEngine _robustnessEngine;

    public AgentV2VisionTools(
        IOperatorFactory operatorFactory,
        AgentV2FlowDraftBuilder draftBuilder,
        AgentV2SandboxRunner sandboxRunner,
        AgentV2SessionState sessionState,
        Action<AgentV2ProgressEvent>? onProgress = null,
        AgentV2DeviceCatalogProvider? deviceCatalogProvider = null,
        IAgentV2ImagePerturbationBackend? perturbationBackend = null)
    {
        _operatorFactory = operatorFactory;
        _draftBuilder = draftBuilder;
        _sandboxRunner = sandboxRunner;
        _sessionState = sessionState;
        _onProgress = onProgress;
        _deviceCatalogProvider = deviceCatalogProvider;
        _robustnessEngine = new AgentV2RobustnessEngine(operatorFactory, draftBuilder, sandboxRunner, perturbationBackend);
    }

    public IList<AITool> CreateAITools()
    {
        return
        [
            AIFunctionFactory.Create(SearchOperators),
            AIFunctionFactory.Create(GetOperatorSpec),
            AIFunctionFactory.Create(GetFlowDesignPatterns),
            AIFunctionFactory.Create(ListConfiguredDevices),
            AIFunctionFactory.Create(GetCurrentFlow),
            AIFunctionFactory.Create(SetFlowDraft),
            AIFunctionFactory.Create(EditFlowTopology),
            AIFunctionFactory.Create(PatchNodeParameters),
            AIFunctionFactory.Create(RunFlowOnImage),
            AIFunctionFactory.Create(RunRobustnessCheck),
            AIFunctionFactory.Create(InspectNodeImage)
        ];
    }

    [Description("查询当前系统已启用的工业设备脱敏目录（相机绑定、PLC Profile 及授权点位、TCP Profile 及允许方向）。严禁暴露物理序列号或内网 IP/端口。涉及相机/PLC/TCP 编排前务必先调用本工具。")]
    public async Task<string> ListConfiguredDevices(
        [Description("可选设备类型过滤：all（全部，默认）、camera（相机）、plc（PLC Profile）、tcp（TCP Profile）")]
        string? deviceType = "all",
        CancellationToken cancellationToken = default)
    {
        var normalizedLabel = string.IsNullOrWhiteSpace(deviceType) ? "all" : deviceType.Trim().ToLowerInvariant();
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"list_configured_devices(deviceType={normalizedLabel})",
            new { tool = "ListConfiguredDevices", label = "查询已配置工业设备目录", detail = normalizedLabel }));

        if (_deviceCatalogProvider == null)
        {
            return JsonSerializer.Serialize(new AgentV2DeviceCatalogSnapshot(
                Success: true,
                DeviceType: normalizedLabel,
                Cameras: Array.Empty<AgentV2CameraSummary>(),
                PlcProfiles: Array.Empty<AgentV2PlcProfileSummary>(),
                TcpProfiles: Array.Empty<AgentV2TcpProfileSummary>(),
                Message: "当前运行环境未注入设备目录服务，无法查询已配置的相机/PLC/TCP 设备；如需编排工业设备，请先前往「全局设置」配置并启用后再使用。"), JsonOptions);
        }

        var snapshot = await _deviceCatalogProvider.GetConfiguredDevicesAsync(deviceType, cancellationToken);
        return JsonSerializer.Serialize(snapshot, JsonOptions);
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
        var lastRun = _sessionState.RunHistory.LastOrDefault();

        object? decisionConfigurationSummary = null;
        if (flow.DecisionConfiguration?.FinalDecisionBinding is { } finalBinding)
        {
            string? resolvedDecisionPort = null;
            if (finalBinding.SourceOutputPortId.HasValue &&
                portNames.TryGetValue(finalBinding.SourceOperatorId, out var decisionPorts) &&
                decisionPorts.TryGetValue(finalBinding.SourceOutputPortId.Value, out var matchedPortName))
            {
                resolvedDecisionPort = matchedPortName;
            }
            else if (!string.IsNullOrWhiteSpace(finalBinding.SourceOutputName))
            {
                resolvedDecisionPort = finalBinding.SourceOutputName.Trim();
            }

            decisionConfigurationSummary = new
            {
                sourceNode = finalBinding.SourceOperatorId != Guid.Empty
                    ? _sessionState.GetNodeAlias(finalBinding.SourceOperatorId)
                    : null,
                sourcePort = resolvedDecisionPort,
                missingDecisionPolicy = flow.DecisionConfiguration.MissingDecisionPolicy.ToString()
            };
        }

        return JsonSerializer.Serialize(new
        {
            hasFlow = true,
            projectId = _sessionState.BoundProjectId,
            flowId = _sessionState.OriginalFlowId ?? flow.Id,
            flowName = flow.Name,
            draftRevision = _sessionState.DraftBuildRevision,
            hasUnverifiedDraftChanges = _sessionState.HasUnverifiedDraftChanges,
            lastRun = lastRun == null
                ? null
                : new
                {
                    runIndex = lastRun.RunIndex,
                    isSuccess = lastRun.IsSuccess,
                    errorMessage = lastRun.ErrorMessage
                },
            hasDecisionConfiguration = flow.DecisionConfiguration != null,
            decisionConfiguration = decisionConfigurationSummary,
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
                isIoNode = IsIoNode(op),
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

    [Description("按关键词或分类检索 ClearVision 全量可用视觉、数据处理与流程控制算子目录。支持 14 个分类：Acquisition、ImagePreprocessing、SegmentationAndRegion、FeatureExtraction、MatchingAndLocalization、Measurement、DefectDetection、AiInference、CalibrationAndCoordinates、PointCloud3D、DataProcessing（18个：数值比较/逻辑门/数值计算/候选框筛选抑制/点集/数组/聚合/统计/变量读写递增/单位换算/类型转换/格式化）、FlowControl（8个：结果判定/条件分支/循环计数/帧变化触发/触发模块/ForEach循环等）、Communication、OutputAndAuxiliary。query 与 category 同时留空时返回全部 14 分类概览及高频算子，避免截断盲区。")]
    public string SearchOperators(
        [Description("搜索关键词，例如 'Blob'、'光照'、'定位'、'Comparator'、'LogicGate'、'BoxFilter'、'ResultJudgment'、'ConditionalBranch'、'Statistics'；与 category 同时留空时返回 14 分类全览")]
        string? query = null,
        [Description("可选分类名过滤，如 DataProcessing、FlowControl、ImagePreprocessing、SegmentationAndRegion、MatchingAndLocalization、Measurement、DefectDetection、FeatureExtraction、AiInference、Communication")]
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
            new { tool = "SearchOperators", label = "检索可用算子目录", detail = string.IsNullOrWhiteSpace(searchDetail) ? "全部分类概览" : searchDetail }));

        var all = _operatorFactory.GetAllMetadata()
            .Where(m => !m.DefaultHidden)
            .ToList();

        var isUnfilteredOverview = string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(category);
        if (isUnfilteredOverview)
        {
            var overview = all
                .GroupBy(m => m.CategoryId)
                .OrderBy(g => g.Key.ToString(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    category = g.Key.ToString(),
                    displayName = g.First().Category,
                    count = g.Count(),
                    operators = g.Select(m => $"{m.Type}({m.DisplayName})").ToArray()
                })
                .ToList();

            var sampledItems = all
                .GroupBy(m => m.CategoryId)
                .SelectMany(g => g.Take(2))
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

            return JsonSerializer.Serialize(new
            {
                totalMatched = all.Count,
                categoryOverview = overview,
                operators = sampledItems,
                hint = "可传 category='DataProcessing' 或 category='FlowControl' 查看全部数据处理与流程控制算子端口，或调用 GetFlowDesignPatterns 获取工业编排范式。"
            }, JsonOptions);
        }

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

    [Description("按需查询 ClearVision 精选的 7 套工业视觉工程编排范式（涵盖定位跟随防偏移、抗光照分割判定、多特征逻辑融合、AI后处理筛选、异常容错兜底、多目标几何统计与相机/PLC/TCP闭环），帮助跳出单图裸视觉短链，合理运用数据处理与流程控制算子。")]
    public string GetFlowDesignPatterns(
        [Description("可选场景关键词或范式 ID，如 'positioning_followup'、'illumination_robust_blob'、'multi_criteria_judgment'、'ai_postprocess_filter'、'fault_tolerant_fallback'、'geometry_and_stats'、'device_closed_loop'，或中文关键词如 '光照 阴影'、'定位 偏移'、'多条件 判定'；留空或 'all' 返回全部 7 套索引")]
        string? scenario = null)
    {
        var labelDetail = string.IsNullOrWhiteSpace(scenario) ? "全部范式索引" : scenario.Trim();
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"get_flow_design_patterns(scenario={scenario})",
            new { tool = "GetFlowDesignPatterns", label = "检索工业视觉编排范式", detail = labelDetail }));

        return JsonSerializer.Serialize(AgentV2FlowDesignPatterns.Query(scenario), JsonOptions);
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

    private object BuildOperatorSpecDto(OperatorMetadata meta)
    {
        var constraintsByParam = meta.ParameterConstraints
            .GroupBy(c => c.Parameter, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var defaultOperator = CreateDefaultOperatorForSpec(meta);
        var sideEffects = FormatSideEffects(ExecutionSideEffectCatalog.GetCapabilities(defaultOperator));

        return new
        {
            found = true,
            operatorType = meta.Type.ToString(),
            displayName = meta.DisplayName,
            description = meta.Description,
            sideEffects,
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
            parameters = meta.Parameters.Select(p =>
            {
                constraintsByParam.TryGetValue(p.Name, out var cList);
                var resourceKind = cList?
                    .Select(c => c.ResourceKind)
                    .FirstOrDefault(rk => !string.IsNullOrWhiteSpace(rk));

                return new OperatorSpecParameterDto
                {
                    Name = p.Name,
                    DisplayName = p.DisplayName,
                    DataType = p.DataType,
                    DefaultValue = p.DefaultValue,
                    MinValue = p.MinValue,
                    MaxValue = p.MaxValue,
                    IsRequired = p.IsRequired,
                    Description = p.Description,
                    Options = p.Options?.Select(o => $"{o.Value}({o.Label})").ToArray(),
                    ResourceKind = string.IsNullOrWhiteSpace(resourceKind) ? null : resourceKind.Trim(),
                    Constraints = cList != null
                        ? cList.Select(FormatConstraintSummary).ToArray()
                        : null
                };
            })
        };
    }

    private Operator CreateDefaultOperatorForSpec(OperatorMetadata meta)
    {
        try
        {
            var created = _operatorFactory.CreateOperator(meta.Type, meta.DisplayName, 0, 0);
            if (created != null)
            {
                return created;
            }
        }
        catch
        {
            // 测试中使用最小 Mock IOperatorFactory 时可能未配置 CreateOperator，安全回退到默认骨架算子
        }

        return new Operator(Guid.NewGuid(), meta.DisplayName, meta.Type, 0, 0);
    }

    private static string[] FormatSideEffects(ExecutionSideEffect capabilities)
    {
        if (capabilities == ExecutionSideEffect.None)
        {
            return [nameof(ExecutionSideEffect.None)];
        }

        var flags = new List<string>();
        foreach (var flag in Enum.GetValues<ExecutionSideEffect>())
        {
            if (flag != ExecutionSideEffect.None && capabilities.HasFlag(flag))
            {
                flags.Add(flag.ToString());
            }
        }

        return flags.Count > 0 ? flags.ToArray() : [nameof(ExecutionSideEffect.None)];
    }

    private static bool IsIoNode(Operator op)
        => (ExecutionSideEffectCatalog.GetCapabilities(op) & IoNodeSideEffects) != ExecutionSideEffect.None;

    private sealed class OperatorSpecParameterDto
    {
        public required string Name { get; init; }
        public required string DisplayName { get; init; }
        public required string DataType { get; init; }
        public object? DefaultValue { get; init; }
        public object? MinValue { get; init; }
        public object? MaxValue { get; init; }
        public bool IsRequired { get; init; }
        public string? Description { get; init; }
        public string[]? Options { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ResourceKind { get; init; }
        public object[]? Constraints { get; init; }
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

    [Description("创建或替换当前沙盒流程草稿。建图会经过 ClearVision 的端口类型、重复连线、环路与静态鲁棒性检查；若包含唯一判定节点（如 ResultJudgment）会自动绑定最终判定输出，也可通过 finalDecisionJson 显式绑定。")]
    public string SetFlowDraft(
        [Description("节点列表 JSON 数组，每项包含 alias(短英文ID), operatorType, name(可选中文名), parameters(可选参数字典)。示例: [{\"alias\":\"acq\",\"operatorType\":\"ImageAcquisition\"},{\"alias\":\"th\",\"operatorType\":\"Thresholding\",\"parameters\":{\"UseOtsu\":true}},{\"alias\":\"blob\",\"operatorType\":\"BlobAnalysis\"}]")]
        string nodesJson,
        [Description("连线列表 JSON 数组，每项包含 sourceNode(别名), sourcePort(输出端口名), targetNode(别名), targetPort(输入端口名)。示例: [{\"sourceNode\":\"acq\",\"sourcePort\":\"Image\",\"targetNode\":\"th\",\"targetPort\":\"Image\"}]")]
        string connectionsJson,
        [Description("可选流程名称")]
        string? flowName = null,
        [Description("可选最终判定绑定 JSON 对象（用于正式 OK/NG 判定），如 {\"sourceNode\":\"judge\",\"sourcePort\":\"IsOk\"} 或数值判定 {\"sourceNode\":\"blob\",\"sourcePort\":\"BlobCount\",\"comparator\":\"GreaterThanOrEqual\",\"threshold\":1}；留空且含唯一 ResultJudgment 等判定节点时会自动绑定")]
        string? finalDecisionJson = null)
    {
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            "set_flow_draft(...)",
            new { tool = "SetFlowDraft", label = "构建视觉流程草稿", detail = string.IsNullOrWhiteSpace(flowName) ? "" : flowName.Trim() }));

        List<DraftNodeInput>? nodes;
        List<DraftConnectionInput>? connections;
        DraftFinalDecisionInput? finalDecision = null;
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
            if (!string.IsNullOrWhiteSpace(finalDecisionJson))
            {
                finalDecision = JsonSerializer.Deserialize<DraftFinalDecisionInput>(finalDecisionJson, opts);
            }
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                errors = new[] { $"JSON 解析失败（请检查字段名，节点仅接受 alias/operatorType/name/parameters，连线仅接受 sourceNode/sourcePort/targetNode/targetPort，finalDecisionJson 仅接受 sourceNode/sourcePort/trueMeansOk/okValue/ngValue/comparator/threshold/missingDecisionPolicy/clear）: {ex.Message}" }
            }, JsonOptions);
        }

        var result = _draftBuilder.BuildDraft(
            nodes ?? [],
            connections ?? [],
            _sessionState,
            string.IsNullOrWhiteSpace(flowName) ? "AI 视觉检测流程" : flowName.Trim(),
            finalDecision);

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
        var decisionSummary = BuildDecisionConfigurationSummary(result.Flow);

        Notify(new AgentV2ProgressEvent(
            "flow_draft_updated",
            $"草稿已构建 (v{_sessionState.DraftBuildRevision})：{result.Flow.Operators.Count} 个算子，{result.Flow.Connections.Count} 条连线",
            new
            {
                draftRevision = _sessionState.DraftBuildRevision,
                operatorCount = result.Flow.Operators.Count,
                connectionCount = result.Flow.Connections.Count,
                decisionConfiguration = decisionSummary,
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
            decisionConfiguration = decisionSummary,
            nodes = summary,
            effectiveParameters = effectiveParams,
            warnings = result.Warnings
        }, JsonOptions);
    }

    [Description("在当前已有流程上执行原子化增量拓扑编辑（增删节点、增删连线、批量修改参数、更新 finalDecision 最终判定绑定），完整保留未改动节点的原始 GUID、坐标、Metadata 与判定配置。当现有流程已包含相机、PLC 或 TCP 等工业设备节点、仅需调整中间视觉算法或补充数据/判定节点时，优先使用本工具替代 SetFlowDraft。")]
    public string EditFlowTopology(
        [Description("增量拓扑编辑 JSON 对象，支持字段：addNodes、removeNodes、addConnections、removeConnections、updateParameters、finalDecision（可选最终判定绑定对象，含 sourceNode/sourcePort/trueMeansOk/okValue/ngValue/comparator/threshold/clear）。")]
        string operationsJson)
    {
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            "edit_flow_topology(...)",
            new { tool = "EditFlowTopology", label = "局部编辑流程拓扑", detail = "" }));

        FlowTopologyEditInput? input;
        try
        {
            var opts = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
            };
            input = JsonSerializer.Deserialize<FlowTopologyEditInput>(operationsJson, opts);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                errors = new[] { $"operationsJson 解析失败（仅接受 addNodes/removeNodes/addConnections/removeConnections/updateParameters/finalDecision）: {ex.Message}" }
            }, JsonOptions);
        }

        if (input == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                errors = new[] { "operationsJson 不能为空。" }
            }, JsonOptions);
        }

        var result = _draftBuilder.EditTopology(_sessionState, input);
        if (!result.Success || result.Flow == null)
        {
            return JsonSerializer.Serialize(new
            {
                success = false,
                errors = result.Errors,
                warnings = result.Warnings
            }, JsonOptions);
        }

        if (result.ParameterChanges.Count > 0)
        {
            foreach (var c in result.ParameterChanges)
            {
                Notify(new AgentV2ProgressEvent(
                    "parameter_changed",
                    $"参数变更: {c.NodeName}({c.NodeAlias}).{c.ParameterName}: {c.OldValue} -> {c.NewValue}",
                    c));
            }
        }

        var summary = result.Flow.GetExecutionOrder().Select(op => new
        {
            alias = _sessionState.GetNodeAlias(op.Id),
            id = op.Id,
            name = op.Name,
            operatorType = op.Type.ToString(),
            parameters = op.Parameters.ToDictionary(p => p.Name, p => p.GetValue())
        }).ToList();

        var effectiveParams = AgentV2FlowDraftBuilder.BuildEffectiveNonDefaultParameters(result.Flow, _sessionState);
        var decisionSummary = BuildDecisionConfigurationSummary(result.Flow);

        Notify(new AgentV2ProgressEvent(
            "flow_draft_updated",
            $"草稿已局部编辑 (v{_sessionState.DraftBuildRevision})：{result.Flow.Operators.Count} 个算子，{result.Flow.Connections.Count} 条连线（新增 {result.AddedAliases.Count}，移除 {result.RemovedAliases.Count}）",
            new
            {
                draftRevision = _sessionState.DraftBuildRevision,
                operatorCount = result.Flow.Operators.Count,
                connectionCount = result.Flow.Connections.Count,
                decisionConfiguration = decisionSummary,
                addedAliases = result.AddedAliases,
                removedAliases = result.RemovedAliases,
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
            decisionConfiguration = decisionSummary,
            addedAliases = result.AddedAliases,
            removedAliases = result.RemovedAliases,
            parameterChanges = result.ParameterChanges.Select(c => new
            {
                c.StepIndex,
                c.NodeAlias,
                c.NodeName,
                c.ParameterName,
                c.OldValue,
                c.NewValue,
                c.DraftRevision
            }),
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

    [Description("在后台无副作用沙盒中拿本会话已选样本图执行当前流程，返回每个节点的执行状态、耗时与关键数值输出（如 BlobCount、DiffRate、各目标尺寸），并自动把最终可视化标注图/输出图回传给你亲自查看。支持对 PLC/TCP/触发节点进行协议级 Dry-Run 通讯预演、通过 mockIoInputsJson 为前置读/触发节点注入模拟值，以及在 liveTestVirtualDevices=true 时对已授权本机回环虚拟 PLC/TCP 发起真实协议联调。单图流程传 sampleImageId（留空用默认图）；双图/多图流程务必搭建多个 ImageAcquisition 节点分别连入目标输入端口，并通过 nodeImageBindingsJson 为各 ImageAcquisition 节点绑定本会话已选图片的 imageId（严禁传本地磁盘路径）。")]
    public async Task<string> RunFlowOnImage(
        [Description("可选：单图流程或未单独绑定节点时回退使用的本会话样本图 imageId（不接受磁盘路径）；留空则自动使用本会话默认样本图")]
        string? sampleImageId = null,
        [Description("可选：多图流程的 ImageAcquisition 节点样本图绑定 JSON 对象，键为 ImageAcquisition 节点别名（如 'acq_base'），值为本会话已注册样本图的 imageId。示例: {\"acq_base\":\"upload_aaa\",\"acq_compare\":\"upload_bbb\"}")]
        string? nodeImageBindingsJson = null,
        [Description("可选：只运行到指定节点别名即停止")]
        string? stopAtNodeRef = null,
        [Description("可选：为前置 PLC 读、TCP 接收或触发节点注入模拟输入值的 JSON 对象，键为节点别名，如 {\"plc_trig\":1,\"tcp_in\":\"START\"}")]
        string? mockIoInputsJson = null,
        [Description("可选：是否对已开启「允许沙盒虚拟联调」的本机回环 (127.0.0.1/localhost) 虚拟 PLC/TCP Profile 发起真实协议联调，默认 false（仅走安全 Dry-Run 预演）")]
        bool liveTestVirtualDevices = false,
        CancellationToken cancellationToken = default)
    {
        var hasBindingsArg = !string.IsNullOrWhiteSpace(nodeImageBindingsJson);
        var requestedIdLabel = hasBindingsArg
            ? "多图绑定"
            : (string.IsNullOrWhiteSpace(sampleImageId)
                ? (_sessionState.DefaultSampleImageId ?? "default")
                : sampleImageId.Trim());

        var runDetail = string.IsNullOrWhiteSpace(stopAtNodeRef)
            ? $"样本 {requestedIdLabel}"
            : $"样本 {requestedIdLabel} · 截断至 {stopAtNodeRef.Trim()}";
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"run_flow_on_image(imageId={requestedIdLabel}, bindings={(hasBindingsArg ? "yes" : "none")}, stopAt={stopAtNodeRef})",
            new { tool = "RunFlowOnImage", label = "沙盒试跑当前流程", detail = runDetail }));

        var flow = _sessionState.CurrentFlow;
        if (flow == null)
        {
            return JsonSerializer.Serialize(new { success = false, error = "当前没有流程草稿，请先调用 SetFlowDraft。" }, JsonOptions);
        }

        // 1. 解析并校验多图节点/端口绑定（每个 imageId 均严格收口到当前会话已注册样本图）
        var resolvedBindings = new List<AgentV2NodeImageBinding>();
        var bindingSummaryByTarget = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var boundAcquisitionNodeIds = new HashSet<Guid>();
        var boundPortsByNode = new Dictionary<Guid, HashSet<string>>();

        if (hasBindingsArg)
        {
            Dictionary<string, string>? rawBindings;
            try
            {
                rawBindings = JsonSerializer.Deserialize<Dictionary<string, string>>(nodeImageBindingsJson!);
            }
            catch (Exception ex)
            {
                return JsonSerializer.Serialize(new
                {
                    success = false,
                    error = $"nodeImageBindingsJson 解析失败（应为 JSON 对象，如 {{\"acq_base\":\"upload_xxx\",\"acq_compare\":\"upload_yyy\"}}）: {ex.Message}"
                }, JsonOptions);
            }

            if (rawBindings == null || rawBindings.Count == 0)
            {
                return JsonSerializer.Serialize(new
                {
                    success = false,
                    error = "nodeImageBindingsJson 不能为空对象。"
                }, JsonOptions);
            }

            foreach (var (rawTarget, rawImageId) in rawBindings)
            {
                var target = (rawTarget ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(target))
                {
                    return JsonSerializer.Serialize(new { success = false, error = "nodeImageBindingsJson 包含空的节点键名。" }, JsonOptions);
                }

                Guid targetNodeId;
                string portName = "Image";
                if (_sessionState.TryResolveNodeId(target, out var directNodeId))
                {
                    targetNodeId = directNodeId;
                }
                else
                {
                    var dotIdx = target.LastIndexOf('.');
                    if (dotIdx <= 0 || dotIdx >= target.Length - 1)
                    {
                        var availableNodes = string.Join(", ", flow.Operators.Select(o => _sessionState.GetNodeAlias(o.Id)));
                        return JsonSerializer.Serialize(new
                        {
                            success = false,
                            error = $"nodeImageBindingsJson 找不到目标节点 '{target}'，当前流程可用节点别名: [{availableNodes}]。"
                        }, JsonOptions);
                    }

                    var nodePart = target[..dotIdx].Trim();
                    var portPart = target[(dotIdx + 1)..].Trim();
                    if (!_sessionState.TryResolveNodeId(nodePart, out targetNodeId))
                    {
                        var availableNodes = string.Join(", ", flow.Operators.Select(o => _sessionState.GetNodeAlias(o.Id)));
                        return JsonSerializer.Serialize(new
                        {
                            success = false,
                            error = $"nodeImageBindingsJson 找不到目标节点 '{nodePart}'（来自 '{target}'），当前流程可用节点别名: [{availableNodes}]。"
                        }, JsonOptions);
                    }

                    portName = portPart;
                }

                var targetOp = flow.Operators.FirstOrDefault(o => o.Id == targetNodeId);
                if (targetOp == null)
                {
                    return JsonSerializer.Serialize(new { success = false, error = $"找不到目标节点 '{target}'。" }, JsonOptions);
                }

                var resolvedTargetType = OperatorTypeAliasResolver.Resolve(targetOp.Type);
                if (resolvedTargetType != OperatorType.ImageAcquisition)
                {
                    var nodeAlias = _sessionState.GetNodeAlias(targetOp.Id);
                    var targetDesc = string.Equals(portName, "Image", StringComparison.OrdinalIgnoreCase)
                        ? nodeAlias
                        : $"{nodeAlias}.{portName}";
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = $"节点 '{nodeAlias}' ({targetOp.Type}) 不是 ImageAcquisition 采集节点，不支持在 nodeImageBindingsJson 中直接绑定样本图到 '{targetDesc}'（仅沙盒内存注入无法随流程持久化到工程）。请为该输入额外添加一个 ImageAcquisition 节点并连接到 '{nodeAlias}.{portName}'，再在 nodeImageBindingsJson 中绑定该 ImageAcquisition 节点。"
                    }, JsonOptions);
                }

                if (!string.Equals(portName, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = $"图像采集节点 '{_sessionState.GetNodeAlias(targetOp.Id)}' 仅支持绑定到节点别名或 Image 端口，不支持端口 '{portName}'。"
                    }, JsonOptions);
                }
                portName = "Image";
                boundAcquisitionNodeIds.Add(targetOp.Id);

                if (!_sessionState.TryResolveSessionSampleImage(rawImageId, out var boundArtifact, out var bindErr) ||
                    boundArtifact == null)
                {
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = $"节点 '{target}' 绑定样本图失败: {bindErr ?? "无效的样本图 ID。"}"
                    }, JsonOptions);
                }

                resolvedBindings.Add(new AgentV2NodeImageBinding(
                    targetOp.Id,
                    portName,
                    boundArtifact.ImageId,
                    boundArtifact.FilePath));

                if (!boundPortsByNode.TryGetValue(targetOp.Id, out var portSet))
                {
                    portSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    boundPortsByNode[targetOp.Id] = portSet;
                }
                portSet.Add(portName);

                var targetLabel = resolvedTargetType == OperatorType.ImageAcquisition
                    ? _sessionState.GetNodeAlias(targetOp.Id)
                    : $"{_sessionState.GetNodeAlias(targetOp.Id)}.{portName}";
                bindingSummaryByTarget[targetLabel] = boundArtifact.ImageId;
            }
        }

        // 2. 防静默自比对门禁：流程有多个启用的 ImageAcquisition 节点时，必须显式为每个采集节点绑定样本图
        var enabledAcqOps = flow.Operators
            .Where(o => o.IsEnabled && OperatorTypeAliasResolver.Resolve(o.Type) == OperatorType.ImageAcquisition)
            .ToList();
        if (enabledAcqOps.Count >= 2)
        {
            var unboundAcqAliases = enabledAcqOps
                .Where(o => !boundAcquisitionNodeIds.Contains(o.Id))
                .Select(o => _sessionState.GetNodeAlias(o.Id))
                .ToList();
            if (unboundAcqAliases.Count > 0)
            {
                var allAcqAliases = enabledAcqOps.Select(o => _sessionState.GetNodeAlias(o.Id)).ToList();
                var availableIds = _sessionState.ListSampleImages().Select(img => $"{img.ImageId}({img.NodeName})").ToList();
                var sampleHint = availableIds.Count > 0
                    ? $"当前会话可用样本图: [{string.Join(", ", availableIds)}]"
                    : "当前会话尚未上传足够样本图";
                return JsonSerializer.Serialize(new
                {
                    success = false,
                    error = $"当前流程包含 {enabledAcqOps.Count} 个启用的 ImageAcquisition 节点 ([{string.Join(", ", allAcqAliases)}])，其中 [{string.Join(", ", unboundAcqAliases)}] 未指定样本图。请通过 nodeImageBindingsJson 为每个采集节点分别绑定本会话已注册的 imageId（例如 {{\"{allAcqAliases[0]}\":\"<imageId1>\",\"{allAcqAliases[1]}\":\"<imageId2>\"}}），避免多路输入误用同一张图。{sampleHint}。"
                }, JsonOptions);
            }
        }
        else if (enabledAcqOps.Count == 0)
        {
            // 若未放 ImageAcquisition 且存在多必填图像输入端口未连线的算子，提醒显式绑定各端口或改用多个 ImageAcquisition
            var connectedTargetPorts = flow.Connections
                .Select(c => (c.TargetOperatorId, c.TargetPortId))
                .ToHashSet();
            foreach (var op in flow.Operators.Where(o => o.IsEnabled))
            {
                var missingRequiredImagePorts = op.InputPorts
                    .Where(p => p.IsRequired &&
                                p.DataType == PortDataType.Image &&
                                !connectedTargetPorts.Contains((op.Id, p.Id)) &&
                                !(boundPortsByNode.TryGetValue(op.Id, out var boundSet) && boundSet.Contains(p.Name)))
                    .Select(p => p.Name)
                    .ToList();
                if (missingRequiredImagePorts.Count >= 2)
                {
                    var alias = _sessionState.GetNodeAlias(op.Id);
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = $"节点 '{alias}' ({op.Type}) 有多个未连线的必填图像输入端口 ([{string.Join(", ", missingRequiredImagePorts)}])。请为每个图像输入分别添加 ImageAcquisition 节点并连入对应端口，再在 nodeImageBindingsJson 中为各 ImageAcquisition 节点绑定样本图。"
                    }, JsonOptions);
                }
            }
        }

        // 3. 解析默认样本图（若已提供完整多图绑定且未显式指定 sampleImageId，自动以首张绑定图作为主记录兜底）
        AgentV2ImageArtifact? sampleArtifact = null;
        if (!string.IsNullOrWhiteSpace(sampleImageId) || resolvedBindings.Count == 0)
        {
            if (!_sessionState.TryResolveSessionSampleImage(sampleImageId, out sampleArtifact, out var resolveError) ||
                sampleArtifact == null)
            {
                return JsonSerializer.Serialize(new { success = false, error = resolveError ?? "无效的样本图 ID。" }, JsonOptions);
            }
        }
        else
        {
            var primaryBinding = resolvedBindings[0];
            _sessionState.TryResolveSessionSampleImage(primaryBinding.SampleImageId, out sampleArtifact, out _);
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

        Dictionary<string, JsonElement>? mockIoInputs = null;
        if (!string.IsNullOrWhiteSpace(mockIoInputsJson))
        {
            try
            {
                using var mockDoc = JsonDocument.Parse(mockIoInputsJson);
                if (mockDoc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = "mockIoInputsJson 必须为 JSON 对象，例如 {\"plc_trig\":1,\"tcp_in\":\"START\"}。"
                    }, JsonOptions);
                }

                mockIoInputs = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in mockDoc.RootElement.EnumerateObject())
                {
                    mockIoInputs[prop.Name] = prop.Value.Clone();
                }
            }
            catch (Exception ex)
            {
                return JsonSerializer.Serialize(new
                {
                    success = false,
                    error = $"mockIoInputsJson 解析失败（应为 JSON 对象，如 {{\"plc_trig\":1,\"tcp_in\":\"START\"}}）: {ex.Message}"
                }, JsonOptions);
            }
        }

        var record = await _sandboxRunner.RunAsync(
            _sessionState,
            flow,
            sampleArtifact?.FilePath,
            sampleArtifact?.ImageId,
            resolvedBindings,
            stopAtId,
            enqueueVisualObservation: true,
            cancellationToken,
            mockIoInputs: mockIoInputs,
            liveTestVirtualDevices: liveTestVirtualDevices);

        var outputImageCount = record.Images.Count(i => i.Role != AgentV2ImageRole.Input);
        var commSimSuffix = record.CommunicationSimulations is { Count: > 0 }
            ? $"，通讯仿真 {record.CommunicationSimulations.Count} 项"
            : string.Empty;
        Notify(new AgentV2ProgressEvent(
            "sandbox_run_completed",
            $"沙盒执行 #{record.RunIndex}: {(record.IsSuccess ? "成功" : "失败")} ({record.ExecutionTimeMs}ms)，产出 {outputImageCount} 张过程/结果图像{commSimSuffix}",
            record));

        var isPartialRun = stopAtId.HasValue;
        var draftVerified = !_sessionState.HasUnverifiedDraftChanges;
        var visualObservationHint = !record.IsSuccess
            ? "本次沙盒试跑存在节点失败，当前流程草稿尚未通过完整验证，请根据错误信息修复后重新执行不带 stopAtNodeRef 的完整 RunFlowOnImage。"
            : isPartialRun
                ? "已自动将最新可视化标注图/输出图附在紧随其后的观察消息中供你查看。注意：本次使用了 stopAtNodeRef 截断试跑，尚未标记为完整流程验证通过；最终交付前请执行一次不带 stopAtNodeRef 的完整 RunFlowOnImage。"
                : "已自动将最新可视化标注图/输出图附在紧随其后的观察消息中供你查看；如需查看其他中间节点图像，可调用 InspectNodeImage。";

        var responseDto = new RunFlowOnImageResultDto
        {
            RunIndex = record.RunIndex,
            SampleImageId = sampleArtifact?.ImageId,
            NodeImageBindings = bindingSummaryByTarget.Count > 0 ? bindingSummaryByTarget : null,
            Success = record.IsSuccess,
            IsPartialRun = isPartialRun,
            DraftVerified = draftVerified,
            ExecutionTimeMs = record.ExecutionTimeMs,
            ErrorMessage = record.ErrorMessage,
            SkippedSideEffectNodes = record.SkippedSideEffectNodes,
            CommunicationSimulations = record.CommunicationSimulations is { Count: > 0 }
                ? record.CommunicationSimulations
                : null,
            Nodes = record.Nodes.Select(n => (object)new
            {
                n.NodeAlias,
                n.NodeName,
                operatorType = n.OperatorType.ToString(),
                n.IsSuccess,
                n.ExecutionTimeMs,
                n.ErrorMessage,
                n.Outputs
            }),
            Images = record.Images.Select(i => (object)new
            {
                i.ImageId,
                i.NodeAlias,
                i.NodeName,
                role = i.Role.ToString(),
                i.SourceKey,
                size = $"{i.Width}x{i.Height}",
                i.Note
            }),
            VisualObservationHint = visualObservationHint
        };

        return JsonSerializer.Serialize(responseDto, JsonOptions);
    }

    private sealed class RunFlowOnImageResultDto
    {
        public int RunIndex { get; init; }
        public string? SampleImageId { get; init; }
        public Dictionary<string, string>? NodeImageBindings { get; init; }
        public bool Success { get; init; }
        public bool IsPartialRun { get; init; }
        public bool DraftVerified { get; init; }
        public long ExecutionTimeMs { get; init; }
        public string? ErrorMessage { get; init; }
        public required IReadOnlyList<string> SkippedSideEffectNodes { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<AgentV2CommunicationSimulationRecord>? CommunicationSimulations { get; init; }
        public required IEnumerable<object> Nodes { get; init; }
        public required IEnumerable<object> Images { get; init; }
        public required string VisualObservationHint { get; init; }
    }

    [Description("对当前流程执行工业级鲁棒性压力测试（静默运行，不污染主试跑历史或视觉上下文）。支持两种模式并可同时使用：1) 由你根据当前视觉任务与产线工况自主设计 scenariosJson 扰动管线（每个场景可串联最多 5 步，自由混合 ClearVision 原生纯图像算子 {\"type\":\"operator\",\"operatorType\":\"ImageRotate\",\"parameters\":{\"Angle\":3}} 与 13 种物理退化原语：brightness_contrast、gamma、lighting_gradient、glare、translate_rotate_scale、perspective、gaussian_blur、motion_blur、gaussian_noise、salt_pepper、occlusion、color_shift、jpeg_compress）；2) 通过 sampleImageIdsJson（如 'all' 或 imageId 数组）在多张真实样本图上批量回归。返回与原图基线的确定性判定翻转/计数变化/测量漂移百分比报告及异常图 imageId。")]
    public async Task<string> RunRobustnessCheck(
        [Description("推荐由你结合业务场景自主设计的扰动场景 JSON 数组（上限 8 组）。示例: [{\"name\":\"shadow_dim\",\"description\":\"暗光+斜向阴影\",\"steps\":[{\"type\":\"brightness_contrast\",\"alpha\":0.8,\"beta\":-15},{\"type\":\"lighting_gradient\",\"direction\":\"diagonal\",\"strength\":-0.3}]},{\"name\":\"rot_blur\",\"description\":\"旋转+高斯模糊\",\"steps\":[{\"type\":\"operator\",\"operatorType\":\"ImageRotate\",\"parameters\":{\"Angle\":3}},{\"type\":\"gaussian_blur\",\"kernelSize\":3}]}]。留空且未传 sampleImageIdsJson 时自动按 4 组默认轻度基线压测")]
        string? scenariosJson = null,
        [Description("可选：基准样本图 imageId（留空用默认样本图）")]
        string? sampleImageId = null,
        [Description("可选：多图批量回归，传 'all' 跑会话全部样本图，或传 JSON 数组如 [\"upload_1\",\"upload_2\"]")]
        string? sampleImageIdsJson = null,
        [Description("可选：双图/多图流程的 ImageAcquisition 节点绑定 JSON 对象（同 RunFlowOnImage）")]
        string? nodeImageBindingsJson = null,
        [Description("可选：双图/模板匹配流程中指定仅对哪一个 ImageAcquisition 节点（如 'acq_scene' 或 'acq_compare'）施加扰动，保持模板/参考图节点不变")]
        string? perturbNodeAlias = null,
        [Description("可选：重点对比输出退化指标的目标节点别名（留空自动选取 FinalDecisionBinding 或末判定/检测节点）")]
        string? targetNodeRef = null,
        [Description("可选：前置 PLC/TCP/触发节点的模拟输入 JSON 对象（同 RunFlowOnImage）")]
        string? mockIoInputsJson = null,
        CancellationToken cancellationToken = default)
    {
        var detail = !string.IsNullOrWhiteSpace(scenariosJson)
            ? "模型自定义扰动场景"
            : (!string.IsNullOrWhiteSpace(sampleImageIdsJson) ? "多样本批量回归" : "默认工业扰动基线");
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"run_robustness_check(customScenarios={!string.IsNullOrWhiteSpace(scenariosJson)}, multiSample={sampleImageIdsJson})",
            new { tool = "RunRobustnessCheck", label = "执行工业鲁棒性压测", detail }));

        var flow = _sessionState.CurrentFlow;
        if (flow == null)
        {
            return JsonSerializer.Serialize(new { success = false, error = "当前没有流程草稿，请先调用 SetFlowDraft。" }, JsonOptions);
        }

        if (!_robustnessEngine.TryParseAndValidateScenarios(scenariosJson, out var customScenarios, out var parseErrors))
        {
            return JsonSerializer.Serialize(new { success = false, errors = parseErrors }, JsonOptions);
        }

        if (!TryResolveImageBindingsAndPrimary(
                flow,
                sampleImageId,
                nodeImageBindingsJson,
                out var primarySample,
                out var resolvedBindings,
                out _,
                out var bindingError) ||
            primarySample == null)
        {
            return JsonSerializer.Serialize(new { success = false, error = bindingError ?? "样本图解析失败。" }, JsonOptions);
        }

        if (!TryParseMockIoInputs(mockIoInputsJson, out var mockIoInputs, out var mockError))
        {
            return JsonSerializer.Serialize(new { success = false, error = mockError }, JsonOptions);
        }

        // 解析多图回归样本列表（严禁静默截断：超过单次上限时明确报错并提示分批传入）
        List<AgentV2ImageArtifact>? multiSamples = null;
        if (!string.IsNullOrWhiteSpace(sampleImageIdsJson))
        {
            var trimmedMulti = sampleImageIdsJson.Trim();
            if (string.Equals(trimmedMulti, "all", StringComparison.OrdinalIgnoreCase))
            {
                multiSamples = _sessionState.ListSampleImages()
                    .Where(img => !string.Equals(img.ImageId, primarySample.ImageId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (multiSamples.Count == 0)
                {
                    multiSamples = [primarySample];
                }

                if (multiSamples.Count > AgentV2RobustnessEngine.MaxScenariosPerRun)
                {
                    var allIds = string.Join(", ", multiSamples.Select(m => m.ImageId));
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = $"会话待回归样本共 {multiSamples.Count} 张，超过单次上限 {AgentV2RobustnessEngine.MaxScenariosPerRun} 张。为避免静默遗漏样本，请使用 sampleImageIdsJson 分批指定待测 imageId（当前全部候选: [{allIds}]）。"
                    }, JsonOptions);
                }
            }
            else
            {
                List<string>? ids;
                try
                {
                    ids = JsonSerializer.Deserialize<List<string>>(trimmedMulti);
                }
                catch (Exception ex)
                {
                    return JsonSerializer.Serialize(new { success = false, error = $"sampleImageIdsJson 解析失败（传 'all' 或 imageId 字符串数组）: {ex.Message}" }, JsonOptions);
                }

                if (ids == null || ids.Count == 0)
                {
                    return JsonSerializer.Serialize(new { success = false, error = "sampleImageIdsJson 不能为空数组。" }, JsonOptions);
                }

                if (ids.Count > AgentV2RobustnessEngine.MaxScenariosPerRun)
                {
                    return JsonSerializer.Serialize(new
                    {
                        success = false,
                        error = $"sampleImageIdsJson 请求了 {ids.Count} 张样本图，超过单次上限 {AgentV2RobustnessEngine.MaxScenariosPerRun} 张。为避免静默遗漏样本，请分批调用 RunRobustnessCheck。"
                    }, JsonOptions);
                }

                multiSamples = [];
                foreach (var id in ids)
                {
                    if (!_sessionState.TryResolveSessionSampleImage(id, out var imgArt, out var imgErr) || imgArt == null)
                    {
                        return JsonSerializer.Serialize(new { success = false, error = imgErr ?? $"无效的样本图 ID '{id}'。" }, JsonOptions);
                    }
                    multiSamples.Add(imgArt);
                }
            }
        }

        var report = await _robustnessEngine.ExecuteAsync(
            _sessionState,
            flow,
            primarySample,
            resolvedBindings,
            multiSamples,
            customScenarios.Count > 0 ? customScenarios : null,
            perturbNodeAlias,
            targetNodeRef,
            mockIoInputs,
            cancellationToken);

        Notify(new AgentV2ProgressEvent(
            "robustness_check_completed",
            report.Success
                ? $"鲁棒性压测完成：{report.OverallVerdict.ToUpperInvariant()}（通过 {report.PassRate}，对比节点 {report.EvaluationNodeAlias}）"
                : $"鲁棒性压测失败：{report.Error}",
            report));

        return JsonSerializer.Serialize(report, JsonOptions);
    }

    [Description("把沙盒执行中任意指定中间节点的输出图（或 RunRobustnessCheck 返回的指定 imageId 图像）发送给你亲自查看，用于排查二值化、滤波、双图差分、形态学或扰动退化场景的效果。")]
    public string InspectNodeImage(
        [Description("节点别名（如 'th' 或 'diff'）或节点名称；当显式传 imageId 时可留空")]
        string? nodeRef = null,
        [Description("可选图像角色：RenderedOverlay、ActualOutput 或 Input，默认优先返回 ActualOutput/RenderedOverlay")]
        string? role = null,
        [Description("可选图像端口/键名（如 'DiffImage'、'BaseImage'、'CompareImage'、'DefectMask'），同一节点多张图时用于精确指定")]
        string? sourceKey = null,
        [Description("可选：直接指定会话中已产出的图像 imageId（例如 RunRobustnessCheck 返回的 outputImageId 或 perturbedInputImageId）")]
        string? imageId = null)
    {
        var inspectDetail = string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(imageId) ? null : $"imageId={imageId.Trim()}",
            string.IsNullOrWhiteSpace(nodeRef) ? null : nodeRef.Trim(),
            string.IsNullOrWhiteSpace(role) ? null : role.Trim(),
            string.IsNullOrWhiteSpace(sourceKey) ? null : sourceKey.Trim()
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        Notify(new AgentV2ProgressEvent(
            "tool_call",
            $"inspect_node_image(nodeRef={nodeRef}, role={role}, sourceKey={sourceKey}, imageId={imageId})",
            new { tool = "InspectNodeImage", label = $"查看沙盒图像 · {inspectDetail}", detail = inspectDetail }));

        if (!string.IsNullOrWhiteSpace(imageId))
        {
            var trimmedId = imageId.Trim();
            if (!_sessionState.ImageIndex.TryGetValue(trimmedId, out var directImg) || !File.Exists(directImg.FilePath))
            {
                return JsonSerializer.Serialize(new { success = false, error = $"找不到指定的会话图像 imageId='{trimmedId}'。" }, JsonOptions);
            }

            _sessionState.PendingVisualObservations.Enqueue(directImg);
            return JsonSerializer.Serialize(new
            {
                success = true,
                queuedImageId = directImg.ImageId,
                role = directImg.Role.ToString(),
                nodeAlias = directImg.NodeAlias,
                sourceKey = directImg.SourceKey,
                note = "指定图像已加入下一轮视觉观察消息，请查看图像内容。"
            }, JsonOptions);
        }

        if (string.IsNullOrWhiteSpace(nodeRef))
        {
            return JsonSerializer.Serialize(new { success = false, error = "请提供 nodeRef 或 imageId。" }, JsonOptions);
        }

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

        IEnumerable<AgentV2ImageArtifact> filtered = candidates;
        if (!string.IsNullOrWhiteSpace(sourceKey))
        {
            var keyMatches = candidates
                .Where(i => string.Equals(i.SourceKey, sourceKey.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (keyMatches.Count > 0)
            {
                filtered = keyMatches;
            }
        }

        AgentV2ImageArtifact? picked = null;
        if (!string.IsNullOrWhiteSpace(role) && Enum.TryParse<AgentV2ImageRole>(role.Trim(), ignoreCase: true, out var parsedRole))
        {
            picked = filtered.FirstOrDefault(i => i.Role == parsedRole);
        }

        picked ??= filtered.FirstOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay)
                   ?? filtered.FirstOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput)
                   ?? filtered.First();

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

    private object? BuildDecisionConfigurationSummary(OperatorFlow flow)
    {
        if (flow.DecisionConfiguration?.FinalDecisionBinding is not { } finalBinding)
        {
            return null;
        }

        var sourceOp = flow.Operators.FirstOrDefault(o => o.Id == finalBinding.SourceOperatorId);
        string? resolvedPort = null;
        if (finalBinding.SourceOutputPortId.HasValue && sourceOp != null)
        {
            resolvedPort = sourceOp.OutputPorts.FirstOrDefault(p => p.Id == finalBinding.SourceOutputPortId.Value)?.Name;
        }
        resolvedPort ??= finalBinding.SourceOutputName?.Trim();

        return new
        {
            sourceNode = finalBinding.SourceOperatorId != Guid.Empty ? _sessionState.GetNodeAlias(finalBinding.SourceOperatorId) : null,
            sourcePort = resolvedPort,
            rule = finalBinding.Rule.ToString(),
            trueMeansOk = finalBinding.Rule == ClearVision.Product.Core.Decisions.DecisionInterpretationRule.Boolean ? (bool?)finalBinding.TrueMeansOk : null,
            comparator = finalBinding.Comparator?.ToString(),
            threshold = finalBinding.Threshold,
            missingDecisionPolicy = flow.DecisionConfiguration.MissingDecisionPolicy.ToString()
        };
    }

    private bool TryResolveImageBindingsAndPrimary(
        OperatorFlow flow,
        string? sampleImageId,
        string? nodeImageBindingsJson,
        out AgentV2ImageArtifact? sampleArtifact,
        out List<AgentV2NodeImageBinding> resolvedBindings,
        out Dictionary<string, string> bindingSummaryByTarget,
        out string? error)
    {
        sampleArtifact = null;
        resolvedBindings = [];
        bindingSummaryByTarget = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;

        var boundAcquisitionNodeIds = new HashSet<Guid>();
        var boundPortsByNode = new Dictionary<Guid, HashSet<string>>();

        if (!string.IsNullOrWhiteSpace(nodeImageBindingsJson))
        {
            Dictionary<string, string>? rawBindings;
            try
            {
                rawBindings = JsonSerializer.Deserialize<Dictionary<string, string>>(nodeImageBindingsJson);
            }
            catch (Exception ex)
            {
                error = $"nodeImageBindingsJson 解析失败（应为 JSON 对象，如 {{\"acq_base\":\"upload_xxx\",\"acq_compare\":\"upload_yyy\"}}）: {ex.Message}";
                return false;
            }

            if (rawBindings == null || rawBindings.Count == 0)
            {
                error = "nodeImageBindingsJson 不能为空对象。";
                return false;
            }

            foreach (var (rawTarget, rawImageId) in rawBindings)
            {
                var target = (rawTarget ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(target))
                {
                    error = "nodeImageBindingsJson 包含空的节点键名。";
                    return false;
                }

                Guid targetNodeId;
                var portName = "Image";
                if (_sessionState.TryResolveNodeId(target, out var directNodeId))
                {
                    targetNodeId = directNodeId;
                }
                else
                {
                    var dotIdx = target.LastIndexOf('.');
                    if (dotIdx <= 0 || dotIdx >= target.Length - 1)
                    {
                        var availableNodes = string.Join(", ", flow.Operators.Select(o => _sessionState.GetNodeAlias(o.Id)));
                        error = $"nodeImageBindingsJson 找不到目标节点 '{target}'，当前流程可用节点别名: [{availableNodes}]。";
                        return false;
                    }

                    var nodePart = target[..dotIdx].Trim();
                    var portPart = target[(dotIdx + 1)..].Trim();
                    if (!_sessionState.TryResolveNodeId(nodePart, out targetNodeId))
                    {
                        var availableNodes = string.Join(", ", flow.Operators.Select(o => _sessionState.GetNodeAlias(o.Id)));
                        error = $"nodeImageBindingsJson 找不到目标节点 '{nodePart}'（来自 '{target}'），当前流程可用节点别名: [{availableNodes}]。";
                        return false;
                    }

                    portName = portPart;
                }

                var targetOp = flow.Operators.FirstOrDefault(o => o.Id == targetNodeId);
                if (targetOp == null)
                {
                    error = $"找不到目标节点 '{target}'。";
                    return false;
                }

                var resolvedTargetType = OperatorTypeAliasResolver.Resolve(targetOp.Type);
                if (resolvedTargetType != OperatorType.ImageAcquisition)
                {
                    var nodeAlias = _sessionState.GetNodeAlias(targetOp.Id);
                    error = $"节点 '{nodeAlias}' ({targetOp.Type}) 不是 ImageAcquisition 采集节点，不支持直接绑定样本图。";
                    return false;
                }

                if (!string.Equals(portName, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"图像采集节点 '{_sessionState.GetNodeAlias(targetOp.Id)}' 仅支持绑定到节点别名或 Image 端口，不支持端口 '{portName}'。";
                    return false;
                }

                portName = "Image";
                boundAcquisitionNodeIds.Add(targetOp.Id);

                if (!_sessionState.TryResolveSessionSampleImage(rawImageId, out var boundArtifact, out var bindErr) ||
                    boundArtifact == null)
                {
                    error = $"节点 '{target}' 绑定样本图失败: {bindErr ?? "无效的样本图 ID。"}";
                    return false;
                }

                resolvedBindings.Add(new AgentV2NodeImageBinding(targetOp.Id, portName, boundArtifact.ImageId, boundArtifact.FilePath));
                if (!boundPortsByNode.TryGetValue(targetOp.Id, out var portSet))
                {
                    portSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    boundPortsByNode[targetOp.Id] = portSet;
                }
                portSet.Add(portName);
                bindingSummaryByTarget[_sessionState.GetNodeAlias(targetOp.Id)] = boundArtifact.ImageId;
            }
        }

        var enabledAcqOps = flow.Operators
            .Where(o => o.IsEnabled && OperatorTypeAliasResolver.Resolve(o.Type) == OperatorType.ImageAcquisition)
            .ToList();
        if (enabledAcqOps.Count >= 2)
        {
            var unboundAcqAliases = enabledAcqOps
                .Where(o => !boundAcquisitionNodeIds.Contains(o.Id))
                .Select(o => _sessionState.GetNodeAlias(o.Id))
                .ToList();
            if (unboundAcqAliases.Count > 0)
            {
                var allAcqAliases = enabledAcqOps.Select(o => _sessionState.GetNodeAlias(o.Id)).ToList();
                error = $"当前流程包含 {enabledAcqOps.Count} 个启用的 ImageAcquisition 节点 ([{string.Join(", ", allAcqAliases)}])，其中 [{string.Join(", ", unboundAcqAliases)}] 未通过 nodeImageBindingsJson 绑定样本图。";
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(sampleImageId) || resolvedBindings.Count == 0)
        {
            if (!_sessionState.TryResolveSessionSampleImage(sampleImageId, out sampleArtifact, out var resolveError) ||
                sampleArtifact == null)
            {
                error = resolveError ?? "无效的样本图 ID。";
                return false;
            }
        }
        else
        {
            var primaryBinding = resolvedBindings[0];
            _sessionState.TryResolveSessionSampleImage(primaryBinding.SampleImageId, out sampleArtifact, out _);
        }

        return sampleArtifact != null;
    }

    private static bool TryParseMockIoInputs(
        string? mockIoInputsJson,
        out Dictionary<string, JsonElement>? mockIoInputs,
        out string? error)
    {
        mockIoInputs = null;
        error = null;
        if (string.IsNullOrWhiteSpace(mockIoInputsJson))
        {
            return true;
        }

        try
        {
            using var mockDoc = JsonDocument.Parse(mockIoInputsJson);
            if (mockDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "mockIoInputsJson 必须为 JSON 对象，例如 {\"plc_trig\":1,\"tcp_in\":\"START\"}。";
                return false;
            }

            mockIoInputs = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in mockDoc.RootElement.EnumerateObject())
            {
                mockIoInputs[prop.Name] = prop.Value.Clone();
            }
            return true;
        }
        catch (Exception ex)
        {
            error = $"mockIoInputsJson 解析失败（应为 JSON 对象，如 {{\"plc_trig\":1,\"tcp_in\":\"START\"}}）: {ex.Message}";
            return false;
        }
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
