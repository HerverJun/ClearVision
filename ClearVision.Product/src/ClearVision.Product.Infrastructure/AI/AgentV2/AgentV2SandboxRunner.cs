using System.Collections;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 沙盒单次试跑中，某个节点（或节点指定输入端口）与本会话已注册样本图的绑定关系。
/// </summary>
public sealed record AgentV2NodeImageBinding(
    Guid NodeId,
    string PortName,
    string SampleImageId,
    string SampleImagePath);

/// <summary>
/// 阶段 1 纯图像闭环沙盒执行器：
/// 直接复用 ExecutionFlowIdentity.CloneFlow、ExecutionSideEffectCatalog 与 IFlowExecutionService.ExecuteDebugWithSnapshotAsync，
/// 零修改公共执行引擎；自动隔离写副作用，并将输出图按语义区分保存为 Input / ActualOutput / RenderedOverlay。
/// </summary>
public sealed class AgentV2SandboxRunner
{
    private static readonly HashSet<OperatorType> OptionalTemplatePortOperators =
    [
        OperatorType.ShapeMatching,
        OperatorType.AkazeFeatureMatch,
        OperatorType.OrbFeatureMatch,
        OperatorType.GradientShapeMatch,
        OperatorType.PyramidShapeMatch,
        OperatorType.PlanarMatching,
        OperatorType.LocalDeformableMatching
    ];
    private static readonly HashSet<OperatorType> BurnedOverlayOperators =
    [
        OperatorType.BlobAnalysis,
        OperatorType.CircleMeasurement,
        OperatorType.LineMeasurement,
        OperatorType.AngleMeasurement,
        OperatorType.ContourMeasurement,
        OperatorType.CaliperTool,
        OperatorType.WidthMeasurement,
        OperatorType.GapMeasurement,
        OperatorType.TemplateMatching,
        OperatorType.ShapeMatching,
        OperatorType.GradientShapeMatch,
        OperatorType.PyramidShapeMatch,
        OperatorType.OrbFeatureMatch,
        OperatorType.AkazeFeatureMatch,
        OperatorType.PlanarMatching,
        OperatorType.LocalDeformableMatching,
        OperatorType.DeepLearning,
        OperatorType.CodeRecognition,
        OperatorType.ColorDetection,
        OperatorType.SurfaceDefectDetection,
        OperatorType.EdgePairDefect,
        OperatorType.SubpixelEdgeDetection,
        OperatorType.ContourDetection,
        OperatorType.CornerDetection
    ];

    private static readonly HashSet<OperatorType> PassthroughOriginalImageOperators =
    [
        OperatorType.ImageAcquisition,
        OperatorType.FrameChangeTrigger,
        OperatorType.ColorMeasurement
    ];

    private static readonly HashSet<string> KnownOverlayKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ColoredMap",
        "AnomalyMap"
    };

    private static readonly HashSet<string> KnownPureOutputImageKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mask",
        "Edges",
        "SegmentationMap",
        "AnomalyMask",
        "DefectMask",
        "DiffImage",
        "ResponseImage",
        "UndistortedImage"
    };

    private readonly IFlowExecutionService _executionService;

    public AgentV2SandboxRunner(IFlowExecutionService executionService)
    {
        _executionService = executionService;
    }

    public Task<AgentV2SandboxRunRecord> RunAsync(
        AgentV2SessionState sessionState,
        OperatorFlow flow,
        string sampleImagePath,
        Guid? stopAtNodeId = null,
        bool enqueueVisualObservation = true,
        CancellationToken cancellationToken = default)
        => RunAsync(
            sessionState,
            flow,
            sampleImagePath,
            defaultSampleImageId: null,
            nodeImageBindings: null,
            stopAtNodeId: stopAtNodeId,
            enqueueVisualObservation: enqueueVisualObservation,
            cancellationToken: cancellationToken);

    public async Task<AgentV2SandboxRunRecord> RunAsync(
        AgentV2SessionState sessionState,
        OperatorFlow flow,
        string? defaultSampleImagePath,
        string? defaultSampleImageId,
        IReadOnlyList<AgentV2NodeImageBinding>? nodeImageBindings,
        Guid? stopAtNodeId = null,
        bool enqueueVisualObservation = true,
        CancellationToken cancellationToken = default)
    {
        var runIndex = sessionState.NextRunIndex();
        var activeBindings = nodeImageBindings ?? [];
        var primaryPathRaw = !string.IsNullOrWhiteSpace(defaultSampleImagePath)
            ? defaultSampleImagePath
            : activeBindings.FirstOrDefault()?.SampleImagePath;

        if (string.IsNullOrWhiteSpace(primaryPathRaw))
        {
            return new AgentV2SandboxRunRecord(
                runIndex,
                string.Empty,
                false,
                0,
                "未提供可用的样本图像。",
                [],
                [],
                []);
        }

        var fullImagePath = Path.GetFullPath(primaryPathRaw);
        if (!File.Exists(fullImagePath))
        {
            return new AgentV2SandboxRunRecord(
                runIndex,
                fullImagePath,
                false,
                0,
                $"样本图像不存在: {fullImagePath}",
                [],
                [],
                []);
        }

        foreach (var binding in activeBindings)
        {
            var bindingFullPath = Path.GetFullPath(binding.SampleImagePath);
            if (!File.Exists(bindingFullPath))
            {
                return new AgentV2SandboxRunRecord(
                    runIndex,
                    bindingFullPath,
                    false,
                    0,
                    $"节点绑定样本图像不存在: {bindingFullPath}",
                    [],
                    [],
                    []);
            }
        }

        // 1. 深拷贝流程并净化副作用（不污染原草稿，同时拦截 StateWrite 与 ForEach 嵌套子图中的副作用）
        var clonedFlow = ExecutionFlowIdentity.CloneFlow(flow);
        var skippedSideEffectNodes = new List<string>();
        const ExecutionSideEffect SandboxBlockedCapabilities =
            ExecutionSideEffect.FileWrite |
            ExecutionSideEffect.NetworkRead |
            ExecutionSideEffect.NetworkWrite |
            ExecutionSideEffect.DeviceRead |
            ExecutionSideEffect.DeviceWrite |
            ExecutionSideEffect.FileRead |
            ExecutionSideEffect.StateWrite;

        foreach (var op in clonedFlow.Operators)
        {
            if (!op.IsEnabled)
            {
                continue;
            }

            var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);
            if (resolvedType == OperatorType.ImageAcquisition)
            {
                SetParamIfExists(op, "SourceType", "File");
                SetParamIfExists(op, "FilePath", string.Empty);
                continue;
            }

            // 支持在线 Template 端口输入的匹配算子：若已通过上游连线提供 Template 图像，清空残留的离线 TemplatePath 避免触发 FileRead
            if (OptionalTemplatePortOperators.Contains(resolvedType) &&
                HasConnectedInputPort(clonedFlow, op, "Template"))
            {
                SetParamIfExists(op, "TemplatePath", string.Empty);
            }

            if (resolvedType == OperatorType.ResultOutput)
            {
                SetParamIfExists(op, "SaveToFile", false);
                continue;
            }

            if (resolvedType == OperatorType.ForEach)
            {
                if (!NestedExecutionFlowCatalog.TryResolveForEachSubGraph(op, out var subGraph, out _, out _) || subGraph == null)
                {
                    op.Disable();
                    skippedSideEffectNodes.Add($"{sessionState.GetNodeAlias(op.Id)}(ForEach:EmptyOrInvalidSubGraph)");
                    continue;
                }

                List<(Operator SubOp, ExecutionSideEffect Blocked)> nestedBlocked;
                try
                {
                    nestedBlocked = NestedExecutionFlowCatalog.EnumerateEnabledOperators(subGraph)
                        .Select(subOp => (SubOp: subOp, Blocked: ExecutionSideEffectCatalog.GetCapabilities(subOp) & SandboxBlockedCapabilities))
                        .Where(item => item.Blocked != ExecutionSideEffect.None)
                        .ToList();
                }
                catch (InvalidOperationException)
                {
                    op.Disable();
                    skippedSideEffectNodes.Add($"{sessionState.GetNodeAlias(op.Id)}(ForEach:InvalidNestedSubGraph)");
                    continue;
                }
                if (nestedBlocked.Count > 0)
                {
                    op.Disable();
                    var detail = string.Join(",", nestedBlocked.Select(item => $"{item.SubOp.Type}:{item.Blocked}").Distinct());
                    skippedSideEffectNodes.Add($"{sessionState.GetNodeAlias(op.Id)}(ForEach->[{detail}])");
                }
                continue;
            }

            var caps = ExecutionSideEffectCatalog.GetCapabilities(op);
            var blocked = caps & SandboxBlockedCapabilities;
            if (blocked != ExecutionSideEffect.None)
            {
                op.Disable();
                skippedSideEffectNodes.Add($"{sessionState.GetNodeAlias(op.Id)}({op.Type}:{blocked})");
            }
        }

        // 2. 加载会话样本图字节并通过现有 Debug 引擎执行（按节点独立注入支持多图流程，零 FileRead 副作用）
        var bytesCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        async Task<byte[]> LoadImageBytesCachedAsync(string path)
        {
            var normalized = Path.GetFullPath(path);
            if (!bytesCache.TryGetValue(normalized, out var cached))
            {
                cached = await File.ReadAllBytesAsync(normalized, cancellationToken);
                bytesCache[normalized] = cached;
            }
            return cached;
        }

        var defaultImageBytes = await LoadImageBytesCachedAsync(fullImagePath);
        var inputData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Image"] = defaultImageBytes
        };

        Dictionary<Guid, Dictionary<string, object>>? operatorInitialInputs = null;
        var recordedNodeSampleIds = new Dictionary<Guid, string>();
        if (activeBindings.Count > 0)
        {
            operatorInitialInputs = new Dictionary<Guid, Dictionary<string, object>>();
            foreach (var binding in activeBindings)
            {
                var bytes = await LoadImageBytesCachedAsync(binding.SampleImagePath);
                if (!operatorInitialInputs.TryGetValue(binding.NodeId, out var portMap))
                {
                    portMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    operatorInitialInputs[binding.NodeId] = portMap;
                }

                var portName = string.IsNullOrWhiteSpace(binding.PortName) ? "Image" : binding.PortName.Trim();
                portMap[portName] = bytes;

                if (string.Equals(portName, "Image", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(binding.SampleImageId))
                {
                    recordedNodeSampleIds[binding.NodeId] = binding.SampleImageId;
                }
            }
        }

        // 记录未显式覆盖但使用了默认样本图的 ImageAcquisition 节点绑定，供应用到工程时统一回填
        var resolvedDefaultSampleId = !string.IsNullOrWhiteSpace(defaultSampleImageId)
            ? defaultSampleImageId
            : sessionState.SessionSampleImages.Values
                .FirstOrDefault(a => string.Equals(Path.GetFullPath(a.FilePath), fullImagePath, StringComparison.OrdinalIgnoreCase))
                ?.ImageId;
        if (!string.IsNullOrWhiteSpace(resolvedDefaultSampleId))
        {
            foreach (var op in clonedFlow.Operators)
            {
                if (op.IsEnabled &&
                    OperatorTypeAliasResolver.Resolve(op.Type) == OperatorType.ImageAcquisition &&
                    !recordedNodeSampleIds.ContainsKey(op.Id))
                {
                    recordedNodeSampleIds[op.Id] = resolvedDefaultSampleId;
                }
            }
        }

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = false,
            BreakAtOperatorId = stopAtNodeId,
            ImageFormat = ".png",
            OperatorInitialInputs = operatorInitialInputs
        };

        var snapshot = new ExecutionSnapshot(
            projectId: clonedFlow.Id != Guid.Empty ? clonedFlow.Id : debugOptions.DebugSessionId,
            flow: clonedFlow,
            persistenceRevision: 0,
            source: ExecutionSnapshotSource.SandboxDraft,
            runMode: ExecutionRunMode.Debug,
            sessionId: debugOptions.DebugSessionId);

        FlowDebugExecutionResult debugResult;
        try
        {
            debugResult = await _executionService.ExecuteDebugWithSnapshotAsync(
                snapshot,
                debugOptions,
                inputData,
                cancellationToken: cancellationToken);
        }
        finally
        {
            await _executionService.ClearDebugCacheAsync(debugOptions.DebugSessionId);
        }

        // 3. 收集每节点摘要与精确分类的三类图像（严禁静默拿输入图冒充输出图）
        var nodeSummaries = new List<AgentV2NodeRunSummary>();
        var allImages = new List<AgentV2ImageArtifact>();
        var opMap = clonedFlow.Operators.ToDictionary(o => o.Id);

        foreach (var nodeDebug in debugResult.DebugOperatorResults)
        {
            opMap.TryGetValue(nodeDebug.OperatorId, out var op);
            var opType = op?.Type ?? OperatorType.ImageAcquisition;
            var alias = sessionState.GetNodeAlias(nodeDebug.OperatorId);

            // 提取结构化非图像输出
            var sanitizedOutputs = SanitizeOutputs(nodeDebug.OutputSnapshot ?? nodeDebug.OutputData);
            nodeSummaries.Add(new AgentV2NodeRunSummary(
                alias,
                nodeDebug.OperatorId,
                nodeDebug.OperatorName,
                opType,
                nodeDebug.IsSuccess,
                nodeDebug.ExecutionTimeMs,
                nodeDebug.ErrorMessage,
                sanitizedOutputs));

            // 提取所有显式图像输入端口（支持 Image、BaseImage、CompareImage、Image1/2、Template、Reference 等；排除首节点 ImageAcquisition 避免与输出重复）
            if (opType != OperatorType.ImageAcquisition && nodeDebug.InputSnapshot != null)
            {
                foreach (var (inKey, inVal) in nodeDebug.InputSnapshot)
                {
                    if (!TryConvertToImageBytes(inVal, out var inBytes) || inBytes == null)
                    {
                        continue;
                    }

                    var inputArtifact = SaveArtifact(
                        sessionState, runIndex, alias, nodeDebug.OperatorId, nodeDebug.OperatorName,
                        opType, AgentV2ImageRole.Input, inKey, inBytes, $"节点实际接收的输入图 ({inKey})");
                    if (inputArtifact != null)
                    {
                        allImages.Add(inputArtifact);
                    }
                }
            }

            // 提取输出图并按语义区分 Input（原始/直通原图）vs ActualOutput vs RenderedOverlay
            var resolvedOpType = OperatorTypeAliasResolver.Resolve(opType);
            var outDict = nodeDebug.OutputSnapshot ?? nodeDebug.OutputData;
            if (outDict != null)
            {
                var hasPrimaryImageOutput =
                    (resolvedOpType == OperatorType.EdgeDetection || resolvedOpType == OperatorType.FisheyeUndistort) &&
                    HasUsableImageOutput(outDict, "Image");
                foreach (var (key, value) in outDict)
                {
                    if (ShouldSkipOutputImage(opType, key, hasPrimaryImageOutput))
                    {
                        continue;
                    }

                    if (!TryConvertToImageBytes(value, out var outBytes) || outBytes == null)
                    {
                        continue;
                    }

                    var (role, note) = ClassifyOutputImage(opType, key, op);
                    var artifact = SaveArtifact(
                        sessionState, runIndex, alias, nodeDebug.OperatorId, nodeDebug.OperatorName,
                        opType, role, key, outBytes, note);
                    if (artifact != null)
                    {
                        allImages.Add(artifact);
                    }
                }
            }
        }

        // 4. 自动选择最有价值的视觉观察图回传给 VLM（优先最后一个可视化叠加图，其次最后一个非原图纯输出图）
        if (enqueueVisualObservation && allImages.Count > 0)
        {
            var preferred = SelectPreferredVisualObservation(allImages);
            if (preferred != null)
            {
                sessionState.PendingVisualObservations.Enqueue(preferred);
            }
        }

        var record = new AgentV2SandboxRunRecord(
            runIndex,
            fullImagePath,
            debugResult.IsSuccess,
            debugResult.ExecutionTimeMs,
            debugResult.ErrorMessage,
            skippedSideEffectNodes,
            nodeSummaries,
            allImages,
            recordedNodeSampleIds.Count > 0 ? recordedNodeSampleIds : null);

        sessionState.RecordRun(record);
        if (stopAtNodeId == null && record.IsSuccess)
        {
            sessionState.MarkSandboxRunVerified();
        }
        return record;
    }

    internal static bool ShouldSkipOutputImage(OperatorType opType, string key, bool hasPrimaryImageOutput)
    {
        var resolvedOpType = OperatorTypeAliasResolver.Resolve(opType);
        if (resolvedOpType == OperatorType.ResultOutput)
        {
            return true;
        }

        return hasPrimaryImageOutput && IsDuplicatePrimaryImagePort(resolvedOpType, key);
    }

    internal static (AgentV2ImageRole Role, string Note) ClassifyOutputImage(
        OperatorType opType,
        string key,
        Operator? op = null)
    {
        var resolvedOpType = OperatorTypeAliasResolver.Resolve(opType);
        if (string.Equals(key, "OriginalImage", StringComparison.OrdinalIgnoreCase))
        {
            return (AgentV2ImageRole.Input, $"{opType} 透传的原始输入图 ({key})");
        }

        if (string.Equals(key, "Image", StringComparison.OrdinalIgnoreCase))
        {
            if (IsOriginalImagePassthrough(resolvedOpType, op))
            {
                var note = resolvedOpType == OperatorType.ImageAcquisition
                    ? "图像采集输出的样本原图"
                    : $"{opType} 原样透传的输入原图";
                return (AgentV2ImageRole.Input, note);
            }

            if (BurnedOverlayOperators.Contains(resolvedOpType))
            {
                return (AgentV2ImageRole.RenderedOverlay, $"{opType} 已在像素上直接绘制检测框/轮廓/标注");
            }

            return (AgentV2ImageRole.ActualOutput, $"{opType} 产出的纯像素处理结果图（无叠加框）");
        }

        if (KnownOverlayKeys.Contains(key))
        {
            return (AgentV2ImageRole.RenderedOverlay, $"{opType} 产出的着色/热力可视化图 ({key})");
        }

        if (KnownPureOutputImageKeys.Contains(key))
        {
            return (AgentV2ImageRole.ActualOutput, $"{opType} 产出的辅助纯图像 ({key})");
        }

        return (AgentV2ImageRole.ActualOutput, $"{opType} 图像输出 ({key})");
    }

    internal static AgentV2ImageArtifact? SelectPreferredVisualObservation(IReadOnlyList<AgentV2ImageArtifact> images) =>
        images.LastOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay) ??
        images.LastOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput);

    private static bool IsOriginalImagePassthrough(OperatorType resolvedOpType, Operator? op)
    {
        if (PassthroughOriginalImageOperators.Contains(resolvedOpType))
        {
            return true;
        }

        if (resolvedOpType == OperatorType.SharpnessEvaluation && op != null)
        {
            var policy = op.Parameters
                .FirstOrDefault(p => string.Equals(p.Name, "OutputImagePolicy", StringComparison.OrdinalIgnoreCase))
                ?.GetValue()?.ToString()?.Trim();
            if (string.Equals(policy, "Passthrough", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDuplicatePrimaryImagePort(OperatorType resolvedOpType, string key) =>
        (resolvedOpType == OperatorType.EdgeDetection && string.Equals(key, "Edges", StringComparison.OrdinalIgnoreCase)) ||
        (resolvedOpType == OperatorType.FisheyeUndistort && string.Equals(key, "UndistortedImage", StringComparison.OrdinalIgnoreCase));

    private static bool HasUsableImageOutput(Dictionary<string, object> outDict, string targetKey)
    {
        foreach (var (key, value) in outDict)
        {
            if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
            {
                return value switch
                {
                    byte[] raw => raw.Length > 16,
                    ImageWrapper wrapper => wrapper.GetBytes() is { Length: > 16 },
                    Mat mat => !mat.Empty(),
                    _ => false
                };
            }
        }

        return false;
    }

    private static bool HasConnectedInputPort(OperatorFlow flow, Operator op, string portName)
    {
        var portIds = op.InputPorts
            .Where(p => string.Equals(p.Name, portName, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Id)
            .ToHashSet();
        return portIds.Count > 0 && flow.Connections.Any(c => c.TargetOperatorId == op.Id && portIds.Contains(c.TargetPortId));
    }

    private static AgentV2ImageArtifact? SaveArtifact(
        AgentV2SessionState sessionState,
        int runIndex,
        string alias,
        Guid nodeId,
        string nodeName,
        OperatorType opType,
        AgentV2ImageRole role,
        string sourceKey,
        byte[] imageBytes,
        string note)
    {
        using var mat = Cv2.ImDecode(imageBytes, ImreadModes.Unchanged);
        if (mat.Empty())
        {
            return null;
        }

        var roleSlug = role switch
        {
            AgentV2ImageRole.Input => "input",
            AgentV2ImageRole.ActualOutput => "output",
            AgentV2ImageRole.RenderedOverlay => "overlay",
            _ => "img"
        };

        var safeAlias = string.Concat(alias.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_'));
        var imageId = $"r{runIndex}_{safeAlias}_{roleSlug}_{sourceKey}";
        var filePath = Path.Combine(sessionState.ArtifactDirectory, $"{imageId}.png");
        Cv2.ImWrite(filePath, mat);

        var artifact = new AgentV2ImageArtifact(
            imageId,
            runIndex,
            alias,
            nodeId,
            nodeName,
            opType,
            role,
            sourceKey,
            filePath,
            mat.Width,
            mat.Height,
            note);

        sessionState.ImageIndex[imageId] = artifact;
        return artifact;
    }

    private static void SetParamIfExists(Operator op, string name, object value)
    {
        var p = op.Parameters.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        p?.SetValue(value);
    }

    private static bool TryConvertToImageBytes(object? value, out byte[]? bytes)
    {
        bytes = null;
        switch (value)
        {
            case byte[] raw when raw.Length > 16:
                bytes = raw;
                return true;
            case ImageWrapper wrapper:
                var data = wrapper.GetBytes();
                if (data is { Length: > 16 })
                {
                    bytes = data;
                    return true;
                }
                return false;
            case Mat mat when !mat.Empty():
                Cv2.ImEncode(".png", mat, out var encoded);
                bytes = encoded;
                return encoded.Length > 16;
            default:
                return false;
        }
    }

    private static Dictionary<string, object?> SanitizeOutputs(Dictionary<string, object>? raw)
    {
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (raw == null)
        {
            return result;
        }

        foreach (var (key, value) in raw)
        {
            if (value == null || value is byte[] || value is ImageWrapper || value is Mat)
            {
                continue;
            }

            result[key] = CompactValue(value, depth: 0);
        }

        return result;
    }

    private static object? CompactValue(object? value, int depth)
    {
        if (value == null || depth > 3)
        {
            return value?.ToString();
        }

        switch (value)
        {
            case string s:
                return s.Length > 300 ? s[..300] + "..." : s;
            case float f when float.IsNaN(f) || float.IsInfinity(f):
                return f.ToString(CultureInfo.InvariantCulture);
            case double d when double.IsNaN(d) || double.IsInfinity(d):
                return d.ToString(CultureInfo.InvariantCulture);
            case bool or int or long or float or double or decimal:
                return value;
            case byte[] or ImageWrapper or Mat:
                return "<binary_image>";
            case IDictionary dict:
            {
                var copy = new Dictionary<string, object?>();
                var count = 0;
                foreach (DictionaryEntry entry in dict)
                {
                    if (count++ >= 20) break;
                    var k = entry.Key?.ToString() ?? string.Empty;
                    if (entry.Value is byte[] or ImageWrapper or Mat) continue;
                    copy[k] = CompactValue(entry.Value, depth + 1);
                }
                return copy;
            }
            case IEnumerable list:
            {
                var items = new List<object?>();
                var total = 0;
                foreach (var item in list)
                {
                    total++;
                    if (items.Count < 20)
                    {
                        items.Add(CompactValue(item, depth + 1));
                    }
                }
                if (total > 20)
                {
                    items.Add($"... (共 {total} 项，已截断)");
                }
                return items;
            }
            default:
                return value.ToString();
        }
    }
}
