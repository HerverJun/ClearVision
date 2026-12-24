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
/// 阶段 1 纯图像闭环沙盒执行器：
/// 直接复用 ExecutionFlowIdentity.CloneFlow、ExecutionSideEffectCatalog 与 IFlowExecutionService.ExecuteDebugWithSnapshotAsync，
/// 零修改公共执行引擎；自动隔离写副作用，并将输出图按语义区分保存为 Input / ActualOutput / RenderedOverlay。
/// </summary>
public sealed class AgentV2SandboxRunner
{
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

    private static readonly HashSet<string> KnownOverlayKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ColoredMap",
        "AnomalyMap"
    };

    private static readonly HashSet<string> KnownPureOutputImageKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "OriginalImage",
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

    public async Task<AgentV2SandboxRunRecord> RunAsync(
        AgentV2SessionState sessionState,
        OperatorFlow flow,
        string sampleImagePath,
        Guid? stopAtNodeId = null,
        bool enqueueVisualObservation = true,
        CancellationToken cancellationToken = default)
    {
        var runIndex = sessionState.NextRunIndex();
        var fullImagePath = Path.GetFullPath(sampleImagePath);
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

        // 2. 注入本地样本图字节并通过现有 Debug 引擎执行
        var imageBytes = await File.ReadAllBytesAsync(fullImagePath, cancellationToken);
        var inputData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            ["Image"] = imageBytes
        };

        var debugOptions = new DebugOptions
        {
            DebugSessionId = Guid.NewGuid(),
            EnableIntermediateCache = false,
            BreakAtOperatorId = stopAtNodeId,
            ImageFormat = ".png"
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

            // 提取输入图（仅当存在显式 InputSnapshot["Image"] 且非首节点 ImageAcquisition 时）
            if (opType != OperatorType.ImageAcquisition &&
                TryExtractBytes(nodeDebug.InputSnapshot, "Image", out var inBytes) &&
                inBytes != null)
            {
                var inputArtifact = SaveArtifact(
                    sessionState, runIndex, alias, nodeDebug.OperatorId, nodeDebug.OperatorName,
                    opType, AgentV2ImageRole.Input, "Image", inBytes, "节点实际接收的输入图");
                if (inputArtifact != null)
                {
                    allImages.Add(inputArtifact);
                }
            }

            // 提取输出图并按语义区分 ActualOutput vs RenderedOverlay
            var outDict = nodeDebug.OutputSnapshot ?? nodeDebug.OutputData;
            if (outDict != null)
            {
                foreach (var (key, value) in outDict)
                {
                    if (!TryConvertToImageBytes(value, out var outBytes) || outBytes == null)
                    {
                        continue;
                    }

                    AgentV2ImageRole role;
                    string note;
                    if (string.Equals(key, "Image", StringComparison.OrdinalIgnoreCase))
                    {
                        if (BurnedOverlayOperators.Contains(opType))
                        {
                            role = AgentV2ImageRole.RenderedOverlay;
                            note = $"{opType} 已在像素上直接绘制检测框/轮廓/标注";
                        }
                        else
                        {
                            role = AgentV2ImageRole.ActualOutput;
                            note = $"{opType} 产出的纯像素处理结果图（无叠加框）";
                        }
                    }
                    else if (KnownOverlayKeys.Contains(key))
                    {
                        role = AgentV2ImageRole.RenderedOverlay;
                        note = $"{opType} 产出的着色/热力可视化图 ({key})";
                    }
                    else if (KnownPureOutputImageKeys.Contains(key))
                    {
                        role = AgentV2ImageRole.ActualOutput;
                        note = $"{opType} 产出的辅助纯图像 ({key})";
                    }
                    else
                    {
                        role = AgentV2ImageRole.ActualOutput;
                        note = $"{opType} 图像输出 ({key})";
                    }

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

        // 4. 自动选择最有价值的视觉观察图回传给 VLM（优先最后一个可视化叠加图，其次最后一个纯输出图）
        if (enqueueVisualObservation && allImages.Count > 0)
        {
            var preferred =
                allImages.LastOrDefault(i => i.Role == AgentV2ImageRole.RenderedOverlay) ??
                allImages.LastOrDefault(i => i.Role == AgentV2ImageRole.ActualOutput);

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
            allImages);

        sessionState.RecordRun(record);
        if (stopAtNodeId == null && record.IsSuccess)
        {
            sessionState.MarkSandboxRunVerified();
        }
        return record;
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

    private static bool TryExtractBytes(Dictionary<string, object>? dict, string key, out byte[]? bytes)
    {
        bytes = null;
        if (dict == null)
        {
            return false;
        }

        foreach (var (k, v) in dict)
        {
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            {
                return TryConvertToImageBytes(v, out bytes);
            }
        }

        return false;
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
