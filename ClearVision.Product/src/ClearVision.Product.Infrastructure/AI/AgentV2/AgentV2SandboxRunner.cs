using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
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
        OperatorType.ArcCaliper,
        OperatorType.ContourMeasurement,
        OperatorType.CaliperTool,
        OperatorType.WidthMeasurement,
        OperatorType.GapMeasurement,
        OperatorType.GeometricFitting,
        OperatorType.GeometricTolerance,
        OperatorType.Measurement,
        OperatorType.MinEnclosingGeometry,
        OperatorType.PhaseClosure,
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
        OperatorType.CornerDetection,
        OperatorType.ParallelLineFind,
        OperatorType.QuadrilateralFind,
        OperatorType.ContourExtrema,
        OperatorType.RectangleDetection,
        OperatorType.BlobLabeling,
        OperatorType.SharpnessEvaluation,
        OperatorType.ColorAnomaly,
        OperatorType.VariationModel,
        OperatorType.BinaryImageToRegion,
        OperatorType.DistanceTransform,
        OperatorType.RegionUnion,
        OperatorType.RegionIntersection,
        OperatorType.RegionDifference,
        OperatorType.RegionErosion,
        OperatorType.RegionDilation,
        OperatorType.RegionOpening,
        OperatorType.RegionClosing,
        OperatorType.RegionSkeleton,
        OperatorType.RegionComplement,
        OperatorType.CameraCalibration,
        OperatorType.FisheyeCalibration,
        OperatorType.StereoCalibration,
        OperatorType.NPointCalibration,
        OperatorType.TranslationRotationCalibration,
        OperatorType.CoordinateTransform,
        OperatorType.PixelToWorldTransform,
        OperatorType.ImageTiling,
        OperatorType.FFT1D,
        OperatorType.FrequencyFilter,
        OperatorType.InverseFFT1D,
        OperatorType.BoxFilter,
        OperatorType.BoxNms
    ];

    private static readonly HashSet<OperatorType> PassthroughOriginalImageOperators =
    [
        OperatorType.ImageAcquisition,
        OperatorType.FrameChangeTrigger,
        OperatorType.ColorMeasurement,
        OperatorType.ConditionalBranch,
        OperatorType.Delay,
        OperatorType.TryCatch,
        OperatorType.Comment
    ];

    private static readonly HashSet<string> KnownOverlayKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ColoredMap",
        "AnomalyMap",
        "DiffMap"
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
    private readonly IExecutionResourceProfileResolver? _profileResolver;
    private readonly AgentV2CommunicationDryRunner _dryRunner;
    private readonly Dictionary<OperatorType, IOperatorExecutor> _executorsByType;

    internal IFlowExecutionService ExecutionService => _executionService;

    public AgentV2SandboxRunner(
        IFlowExecutionService executionService,
        IExecutionResourceProfileResolver? profileResolver = null,
        IEnumerable<IOperatorExecutor>? executors = null)
    {
        _executionService = executionService;
        _profileResolver = profileResolver;
        _dryRunner = new AgentV2CommunicationDryRunner(profileResolver);
        _executorsByType = new Dictionary<OperatorType, IOperatorExecutor>();
        if (executors != null)
        {
            foreach (var executor in executors)
            {
                if (executor != null)
                {
                    _executorsByType[OperatorTypeAliasResolver.Resolve(executor.OperatorType)] = executor;
                }
            }
        }
    }

    public Task<AgentV2SandboxRunRecord> RunAsync(
        AgentV2SessionState sessionState,
        OperatorFlow flow,
        string sampleImagePath,
        Guid? stopAtNodeId = null,
        bool enqueueVisualObservation = true,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs = null,
        bool liveTestVirtualDevices = false)
        => RunAsync(
            sessionState,
            flow,
            sampleImagePath,
            defaultSampleImageId: null,
            nodeImageBindings: null,
            stopAtNodeId: stopAtNodeId,
            enqueueVisualObservation: enqueueVisualObservation,
            cancellationToken: cancellationToken,
            mockIoInputs: mockIoInputs,
            liveTestVirtualDevices: liveTestVirtualDevices);

    public async Task<AgentV2SandboxRunRecord> RunAsync(
        AgentV2SessionState sessionState,
        OperatorFlow flow,
        string? defaultSampleImagePath,
        string? defaultSampleImageId,
        IReadOnlyList<AgentV2NodeImageBinding>? nodeImageBindings,
        Guid? stopAtNodeId = null,
        bool enqueueVisualObservation = true,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs = null,
        bool liveTestVirtualDevices = false,
        bool recordInSessionHistory = true)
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

        // 1. 保留原始启用状态快照、拓扑序与作用域，识别沙盒接管的通讯/触发节点
        var topoOrder = flow.GetExecutionOrder().ToList();
        var activeScopeIds = BuildActiveScopeIds(topoOrder, stopAtNodeId);
        var originalOpsById = flow.Operators.ToDictionary(o => o.Id);
        var managedCommOriginalOps = new Dictionary<Guid, Operator>();
        foreach (var origOp in flow.Operators)
        {
            if (origOp.IsEnabled && AgentV2CommunicationDryRunner.IsSupportedCommunicationOrTrigger(origOp.Type))
            {
                managedCommOriginalOps[origOp.Id] = origOp;
            }
        }

        var incomingByTargetId = flow.Connections
            .GroupBy(c => c.TargetOperatorId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var outgoingBySourceId = flow.Connections
            .GroupBy(c => c.SourceOperatorId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // 2. 深拷贝流程并净化副作用（不污染原草稿；被接管的通讯/触发节点交由阶段 A/C 执行，不再计入 skippedSideEffectNodes）
        //    注意：FlowExecutionService 对 SandboxDraft 已开启独立 AsyncLocal VariableContextScope，
        //    因此 Run 作用域的 VariableWrite/VariableIncrement 与 CycleCounter 可在内存态安全执行，仅屏蔽 Project 作用域全局变量写入。
        var clonedFlow = ExecutionFlowIdentity.CloneFlow(flow);
        var skippedSideEffectNodes = new List<string>();
        const ExecutionSideEffect SandboxBlockedCapabilities =
            ExecutionSideEffect.FileWrite |
            ExecutionSideEffect.NetworkRead |
            ExecutionSideEffect.NetworkWrite |
            ExecutionSideEffect.DeviceRead |
            ExecutionSideEffect.DeviceWrite |
            ExecutionSideEffect.FileRead;

        foreach (var op in clonedFlow.Operators)
        {
            if (!op.IsEnabled)
            {
                continue;
            }

            if (managedCommOriginalOps.ContainsKey(op.Id))
            {
                op.Disable();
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

                List<string> nestedBlocked;
                try
                {
                    nestedBlocked = NestedExecutionFlowCatalog.EnumerateEnabledOperators(subGraph)
                        .Select(subOp =>
                        {
                            var b = ExecutionSideEffectCatalog.GetCapabilities(subOp) & SandboxBlockedCapabilities;
                            if (b != ExecutionSideEffect.None)
                            {
                                return $"{subOp.Type}:{b}";
                            }
                            if (IsBlockedProjectScopeStateWrite(subOp))
                            {
                                return $"{subOp.Type}:ProjectScopeStateWrite";
                            }
                            return null;
                        })
                        .Where(item => item != null)
                        .Cast<string>()
                        .Distinct()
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
                    var detail = string.Join(",", nestedBlocked);
                    skippedSideEffectNodes.Add($"{sessionState.GetNodeAlias(op.Id)}(ForEach->[{detail}])");
                }
                continue;
            }

            if (IsBlockedProjectScopeStateWrite(op))
            {
                op.Disable();
                skippedSideEffectNodes.Add($"{sessionState.GetNodeAlias(op.Id)}({op.Type}:ProjectScopeStateWrite)");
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

        // 3. 加载会话样本图字节，并为所有启用的 ImageAcquisition 显式注入样本图（修复前置 Trigger/PLC 入边导致的断流）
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

        var operatorInitialInputs = new Dictionary<Guid, Dictionary<string, object>>();
        var recordedNodeSampleIds = new Dictionary<Guid, string>();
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

        var resolvedDefaultSampleId = !string.IsNullOrWhiteSpace(defaultSampleImageId)
            ? defaultSampleImageId
            : sessionState.SessionSampleImages.Values
                .FirstOrDefault(a => string.Equals(Path.GetFullPath(a.FilePath), fullImagePath, StringComparison.OrdinalIgnoreCase))
                ?.ImageId;

        foreach (var op in clonedFlow.Operators)
        {
            if (!op.IsEnabled || OperatorTypeAliasResolver.Resolve(op.Type) != OperatorType.ImageAcquisition)
            {
                continue;
            }

            if (!operatorInitialInputs.TryGetValue(op.Id, out var portMap))
            {
                portMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                operatorInitialInputs[op.Id] = portMap;
            }

            if (!portMap.ContainsKey("Image"))
            {
                portMap["Image"] = defaultImageBytes;
            }

            if (!string.IsNullOrWhiteSpace(resolvedDefaultSampleId) && !recordedNodeSampleIds.ContainsKey(op.Id))
            {
                recordedNodeSampleIds[op.Id] = resolvedDefaultSampleId;
            }
        }

        // 4. 按真实 DAG 依赖波次执行被接管的通讯/触发节点与普通视觉/分支/格式化节点：
        //    - 纯视觉或标准“前置通讯 -> 主视觉 -> 后置通讯”依然只调用 1 次主图引擎；
        //    - 静态响应型通讯（如 Tcp SendAndReceive("PING") -> ConditionalBranch）与交错依赖（视觉 -> Tcp -> 分支 -> Modbus）
        //      均严格按依赖顺序执行并跨波次传递输出，彻底消除消费者缺输入断流。
        var communicationSimulations = new List<AgentV2CommunicationSimulationRecord>();
        var commExecRecordsById = new Dictionary<Guid, CommNodeExecutionResult>();
        var nodeOutputsById = new Dictionary<Guid, Dictionary<string, object>>();
        var mainNodeSucceededById = new Dictionary<Guid, bool>();
        var commNodeSucceededById = new Dictionary<Guid, bool>();
        var skippedBranchNodeIds = new HashSet<Guid>();
        var allDebugOperatorResults = new List<OperatorDebugResult>();
        var allWaveErrors = new List<string>();
        long totalCommElapsedMs = 0;
        long totalMainElapsedMs = 0;
        var anyMainWaveFailed = false;
        var mainWaveIndex = 0;

        var remainingNormalIds = new HashSet<Guid>(
            clonedFlow.Operators
                .Where(op => op.IsEnabled && activeScopeIds.Contains(op.Id))
                .Select(op => op.Id));
        var remainingCommIds = new HashSet<Guid>(
            managedCommOriginalOps.Keys.Where(activeScopeIds.Contains));

        // 整轮沙盒执行（含被托管通讯节点拆分的多波次）复用同一个隔离 DebugSessionId，
        // 使 Run 作用域变量与 CycleCount 跨波次自然延续，并在整个 RunAsync 结束的 finally 中统一清理。
        var sandboxDebugSessionId = Guid.NewGuid();
        var executedAnyMainWave = false;
        try
        {
        while (remainingCommIds.Count > 0 || remainingNormalIds.Count > 0)
        {
            // 4a. 执行当前全部依赖已就绪的被接管通讯/触发节点（含静态 SendAndReceive / 读触发 / 依赖前序普通节点的通讯）
            var executedAnyCommInPass = true;
            while (executedAnyCommInPass && remainingCommIds.Count > 0)
            {
                executedAnyCommInPass = false;
                foreach (var origOp in topoOrder)
                {
                    if (!remainingCommIds.Contains(origOp.Id))
                    {
                        continue;
                    }

                    var incoming = incomingByTargetId.GetValueOrDefault(origOp.Id);
                    var hasPendingUpstream = incoming is { Count: > 0 } && incoming.Any(c =>
                        remainingNormalIds.Contains(c.SourceOperatorId) ||
                        remainingCommIds.Contains(c.SourceOperatorId));
                    if (hasPendingUpstream)
                    {
                        continue;
                    }

                    remainingCommIds.Remove(origOp.Id);
                    executedAnyCommInPass = true;

                    var branchStatus = EvaluatePostCommUpstreamStatus(
                        incoming,
                        activeScopeIds,
                        originalOpsById,
                        managedCommOriginalOps,
                        mainNodeSucceededById,
                        commNodeSucceededById,
                        skippedBranchNodeIds,
                        nodeOutputsById,
                        !anyMainWaveFailed);

                    if (branchStatus == PostCommUpstreamStatus.UpstreamFailedOrNotExecuted)
                    {
                        continue;
                    }

                    var alias = sessionState.GetNodeAlias(origOp.Id);
                    if (branchStatus == PostCommUpstreamStatus.SkippedBranch)
                    {
                        var skippedRecord = CreateSkippedBranchRecord(origOp, alias);
                        communicationSimulations.Add(skippedRecord);
                        commExecRecordsById[origOp.Id] = new CommNodeExecutionResult(skippedRecord, Outputs: null, ExecutionTimeMs: 0);
                        skippedBranchNodeIds.Add(origOp.Id);
                        commNodeSucceededById[origOp.Id] = true;
                        continue;
                    }

                    var inputs = PrepareCommunicationInputs(origOp, incomingByTargetId, originalOpsById, nodeOutputsById);
                    var commExec = await ExecuteCommunicationNodeAsync(
                        origOp,
                        alias,
                        inputs,
                        mockIoInputs,
                        liveTestVirtualDevices,
                        cancellationToken);

                    totalCommElapsedMs += commExec.ExecutionTimeMs;
                    communicationSimulations.Add(commExec.Record);
                    commExecRecordsById[origOp.Id] = commExec;
                    commNodeSucceededById[origOp.Id] = commExec.Record.IsSuccess;

                    if (!commExec.Record.IsSuccess)
                    {
                        // 若尚未运行任何主图波次且前置通讯失败，直接短路返回，避免空跑无意义主图
                        if (mainWaveIndex == 0 && remainingNormalIds.Count > 0 && HasConsumersInSet(origOp.Id, outgoingBySourceId, remainingNormalIds))
                        {
                            var phaseASummaries = topoOrder
                                .Where(op => commExecRecordsById.ContainsKey(op.Id))
                                .Select(op =>
                                {
                                    var exec = commExecRecordsById[op.Id];
                                    return new AgentV2NodeRunSummary(
                                        sessionState.GetNodeAlias(op.Id),
                                        op.Id,
                                        op.Name,
                                        op.Type,
                                        exec.Record.IsSuccess,
                                        exec.ExecutionTimeMs,
                                        exec.Record.ErrorMessage,
                                        SanitizeOutputs(exec.Outputs));
                                })
                                .ToList();

                            var failMsg = $"前置通讯节点 {commExec.Record.NodeName}({commExec.Record.NodeAlias}) 执行失败: {commExec.Record.ErrorMessage ?? "未知错误"}";
                            var failedRecord = new AgentV2SandboxRunRecord(
                                runIndex,
                                fullImagePath,
                                false,
                                totalCommElapsedMs,
                                failMsg,
                                skippedSideEffectNodes,
                                phaseASummaries,
                                [],
                                recordedNodeSampleIds.Count > 0 ? recordedNodeSampleIds : null,
                                communicationSimulations);
                            if (recordInSessionHistory)
                            {
                                sessionState.RecordRun(failedRecord);
                            }
                            return failedRecord;
                        }

                        continue;
                    }

                    if (commExec.Outputs != null)
                    {
                        nodeOutputsById[origOp.Id] = commExec.Outputs;
                        PropagatePhaseAOutputsToInitialInputs(
                            origOp,
                            commExec.Outputs,
                            outgoingBySourceId,
                            originalOpsById,
                            operatorInitialInputs);
                    }
                }
            }

            if (remainingNormalIds.Count == 0)
            {
                break;
            }

            // 4b. 收集本波可立即执行的普通节点（不依赖任何尚未执行的被接管通讯节点）
            var waveNormalIds = new HashSet<Guid>();
            var deferredNormalIds = new HashSet<Guid>();
            foreach (var origOp in topoOrder)
            {
                if (!remainingNormalIds.Contains(origOp.Id))
                {
                    continue;
                }

                var incoming = incomingByTargetId.GetValueOrDefault(origOp.Id);
                var blockedByPending = incoming is { Count: > 0 } && incoming.Any(c =>
                    remainingCommIds.Contains(c.SourceOperatorId) ||
                    deferredNormalIds.Contains(c.SourceOperatorId));
                if (blockedByPending)
                {
                    deferredNormalIds.Add(origOp.Id);
                    continue;
                }

                // 仅对跨波次（已完成）前驱检查分支跳过/失败状态；同波次前驱由当前主图波次内部流转
                var sameWaveIncoming = incoming?.Where(c => waveNormalIds.Contains(c.SourceOperatorId)).ToList();
                var crossWaveIncoming = incoming?.Where(c => !waveNormalIds.Contains(c.SourceOperatorId)).ToList();
                if (crossWaveIncoming is { Count: > 0 })
                {
                    var upstreamStatus = EvaluatePostCommUpstreamStatus(
                        crossWaveIncoming,
                        activeScopeIds,
                        originalOpsById,
                        managedCommOriginalOps,
                        mainNodeSucceededById,
                        commNodeSucceededById,
                        skippedBranchNodeIds,
                        nodeOutputsById,
                        mainGraphSucceeded: true);
                    if (upstreamStatus == PostCommUpstreamStatus.SkippedBranch &&
                        (sameWaveIncoming == null || sameWaveIncoming.Count == 0))
                    {
                        skippedBranchNodeIds.Add(origOp.Id);
                        mainNodeSucceededById[origOp.Id] = true;
                        remainingNormalIds.Remove(origOp.Id);
                        continue;
                    }

                    if (upstreamStatus == PostCommUpstreamStatus.UpstreamFailedOrNotExecuted)
                    {
                        mainNodeSucceededById[origOp.Id] = false;
                        remainingNormalIds.Remove(origOp.Id);
                        continue;
                    }
                }

                waveNormalIds.Add(origOp.Id);
            }

            if (waveNormalIds.Count == 0)
            {
                if (remainingCommIds.Count == 0)
                {
                    break;
                }

                continue;
            }

            var allEnabledNormalInWave = clonedFlow.Operators.All(op => !op.IsEnabled || waveNormalIds.Contains(op.Id));
            var isSingleCompleteWave = mainWaveIndex == 0 &&
                                       deferredNormalIds.Count == 0 &&
                                       skippedBranchNodeIds.Count == 0 &&
                                       allEnabledNormalInWave;
            var waveFlow = isSingleCompleteWave
                ? clonedFlow
                : BuildNormalWaveFlow(clonedFlow, waveNormalIds);

            if (!isSingleCompleteWave)
            {
                // 将前面波次普通节点与通讯节点的输出按连线预灌入本波节点，支撑跨波次依赖（如 视觉 -> Tcp -> ConditionalBranch）
                PropagateCompletedOutputsToWaveInitialInputs(
                    waveNormalIds,
                    incomingByTargetId,
                    originalOpsById,
                    nodeOutputsById,
                    operatorInitialInputs);
            }

            var waveStopAtId = stopAtNodeId.HasValue && waveNormalIds.Contains(stopAtNodeId.Value)
                ? stopAtNodeId
                : null;
            var debugOptions = new DebugOptions
            {
                DebugSessionId = sandboxDebugSessionId,
                EnableIntermediateCache = false,
                BreakAtOperatorId = waveStopAtId,
                ImageFormat = ".png",
                OperatorInitialInputs = operatorInitialInputs.Count > 0 ? operatorInitialInputs : null
            };

            var snapshot = new ExecutionSnapshot(
                projectId: waveFlow.Id != Guid.Empty ? waveFlow.Id : sandboxDebugSessionId,
                flow: waveFlow,
                persistenceRevision: 0,
                source: ExecutionSnapshotSource.SandboxDraft,
                runMode: ExecutionRunMode.Debug,
                sessionId: sandboxDebugSessionId);

            var hasStateWrite = NestedExecutionFlowCatalog.EnumerateEnabledOperators(waveFlow).Any(op =>
                ExecutionSideEffectCatalog.GetCapabilities(op).HasFlag(ExecutionSideEffect.StateWrite));
            using var isolatedPreviewSession = hasStateWrite
                ? new ProjectVariableSession(new ProjectGlobalVariableSchema())
                : null;
            var previewVariableContext = isolatedPreviewSession != null
                ? new ProjectVariableExecutionContext(
                    isolatedPreviewSession,
                    ProjectVariableBindingIndex.Build(new ProjectGlobalVariableSchema()),
                    snapshot.RunId,
                    isPreview: true)
                : null;

            executedAnyMainWave = true;
            var waveDebugResult = await _executionService.ExecuteDebugWithSnapshotAsync(
                snapshot,
                debugOptions,
                inputData,
                projectVariables: previewVariableContext,
                cancellationToken: cancellationToken);

            mainWaveIndex++;
            totalMainElapsedMs += waveDebugResult.ExecutionTimeMs;
            if (!waveDebugResult.IsSuccess)
            {
                anyMainWaveFailed = true;
                if (!string.IsNullOrWhiteSpace(waveDebugResult.ErrorMessage))
                {
                    allWaveErrors.Add(waveDebugResult.ErrorMessage);
                }
            }

            var waveExecutedIds = new HashSet<Guid>();
            foreach (var nodeDebug in waveDebugResult.DebugOperatorResults)
            {
                if (!isSingleCompleteWave && !waveNormalIds.Contains(nodeDebug.OperatorId))
                {
                    continue;
                }

                allDebugOperatorResults.Add(nodeDebug);
                if (managedCommOriginalOps.ContainsKey(nodeDebug.OperatorId))
                {
                    continue;
                }

                waveExecutedIds.Add(nodeDebug.OperatorId);
                mainNodeSucceededById[nodeDebug.OperatorId] = nodeDebug.IsSuccess;
                var rawOutputs = nodeDebug.OutputData is { Count: > 0 }
                    ? nodeDebug.OutputData
                    : nodeDebug.OutputSnapshot;
                if (rawOutputs != null)
                {
                    nodeOutputsById[nodeDebug.OperatorId] = rawOutputs;
                }
            }

            // 本波成功结束但未出现在 DebugOperatorResults 中的节点，若因波内条件分支未命中而被短路跳过，按拓扑序补标 skippedBranchNodeIds
            if (waveDebugResult.IsSuccess)
            {
                foreach (var origOp in topoOrder)
                {
                    if (!waveNormalIds.Contains(origOp.Id) || waveExecutedIds.Contains(origOp.Id))
                    {
                        continue;
                    }

                    var status = EvaluatePostCommUpstreamStatus(
                        incomingByTargetId.GetValueOrDefault(origOp.Id),
                        activeScopeIds,
                        originalOpsById,
                        managedCommOriginalOps,
                        mainNodeSucceededById,
                        commNodeSucceededById,
                        skippedBranchNodeIds,
                        nodeOutputsById,
                        mainGraphSucceeded: true);
                    if (status == PostCommUpstreamStatus.SkippedBranch)
                    {
                        skippedBranchNodeIds.Add(origOp.Id);
                        mainNodeSucceededById[origOp.Id] = true;
                    }
                }
            }

            foreach (var doneId in waveNormalIds)
            {
                remainingNormalIds.Remove(doneId);
            }

            if (!waveDebugResult.IsSuccess && deferredNormalIds.Count > 0)
            {
                remainingNormalIds.Clear();
            }
        }
        }
        finally
        {
            if (executedAnyMainWave)
            {
                await _executionService.ClearDebugCacheAsync(sandboxDebugSessionId);
            }
        }

        // 7. 收集每节点摘要（按拓扑/执行序整合全部波次与通讯仿真结果）与精确分类的三类图像
        var nodeSummaries = new List<AgentV2NodeRunSummary>();
        var emittedSummaryIds = new HashSet<Guid>();
        var allImages = new List<AgentV2ImageArtifact>();
        var opMap = clonedFlow.Operators.ToDictionary(o => o.Id);

        foreach (var nodeDebug in allDebugOperatorResults)
        {
            if (!emittedSummaryIds.Add(nodeDebug.OperatorId))
            {
                continue;
            }

            opMap.TryGetValue(nodeDebug.OperatorId, out var op);
            var opType = op?.Type ?? OperatorType.ImageAcquisition;
            var alias = sessionState.GetNodeAlias(nodeDebug.OperatorId);

            if (commExecRecordsById.TryGetValue(nodeDebug.OperatorId, out var commExec))
            {
                nodeSummaries.Add(new AgentV2NodeRunSummary(
                    alias,
                    nodeDebug.OperatorId,
                    nodeDebug.OperatorName,
                    opType,
                    commExec.Record.IsSuccess,
                    commExec.ExecutionTimeMs,
                    commExec.Record.ErrorMessage,
                    SanitizeOutputs(commExec.Outputs)));
                continue;
            }

            // 提取结构化非图像输出（并保留超长文本的完整 SHA-256 摘要，避免压测漏检 300 字符之后的文本变化）
            var rawOutDict = nodeDebug.OutputSnapshot ?? nodeDebug.OutputData;
            var sanitizedOutputs = SanitizeOutputs(rawOutDict);
            var fullTextDigests = ExtractFullTextDigests(rawOutDict);
            nodeSummaries.Add(new AgentV2NodeRunSummary(
                alias,
                nodeDebug.OperatorId,
                nodeDebug.OperatorName,
                opType,
                nodeDebug.IsSuccess,
                nodeDebug.ExecutionTimeMs,
                nodeDebug.ErrorMessage,
                sanitizedOutputs,
                fullTextDigests));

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
                    ((resolvedOpType == OperatorType.EdgeDetection || resolvedOpType == OperatorType.FisheyeUndistort) &&
                     HasUsableImageOutput(outDict, "Image")) ||
                    (resolvedOpType == OperatorType.ImageDiff && HasUsableImageOutput(outDict, "DiffImage"));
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

        // 兜底补齐未出现在 DebugOperatorResults 中的被接管通讯/触发节点摘要（如多波次或测试 stub 省略了禁用节点）
        foreach (var origOp in topoOrder)
        {
            if (commExecRecordsById.TryGetValue(origOp.Id, out var commExec) &&
                emittedSummaryIds.Add(origOp.Id))
            {
                nodeSummaries.Add(new AgentV2NodeRunSummary(
                    sessionState.GetNodeAlias(origOp.Id),
                    origOp.Id,
                    origOp.Name,
                    origOp.Type,
                    commExec.Record.IsSuccess,
                    commExec.ExecutionTimeMs,
                    commExec.Record.ErrorMessage,
                    SanitizeOutputs(commExec.Outputs)));
            }
        }

        // 8. 自动选择最有价值的视觉观察图回传给 VLM（优先最后一个可视化叠加图，其次最后一个非原图纯输出图）
        if (enqueueVisualObservation && allImages.Count > 0)
        {
            var preferred = SelectPreferredVisualObservation(allImages);
            if (preferred != null)
            {
                sessionState.PendingVisualObservations.Enqueue(preferred);
            }
        }

        var firstFailedComm = communicationSimulations.FirstOrDefault(r =>
            !r.IsSuccess && !string.Equals(r.Mode, "SkippedBranch", StringComparison.OrdinalIgnoreCase));
        var mainErrorSummary = allWaveErrors.Count > 0 ? string.Join("; ", allWaveErrors) : null;
        var overallSuccess = !anyMainWaveFailed && firstFailedComm == null;
        var overallError = anyMainWaveFailed && !string.IsNullOrWhiteSpace(mainErrorSummary)
            ? mainErrorSummary
            : firstFailedComm != null
                ? $"通讯节点 {firstFailedComm.NodeName}({firstFailedComm.NodeAlias}) 执行失败: {firstFailedComm.ErrorMessage ?? "未知错误"}"
                : mainErrorSummary;

        var record = new AgentV2SandboxRunRecord(
            runIndex,
            fullImagePath,
            overallSuccess,
            totalMainElapsedMs + totalCommElapsedMs,
            overallError,
            skippedSideEffectNodes,
            nodeSummaries,
            allImages,
            recordedNodeSampleIds.Count > 0 ? recordedNodeSampleIds : null,
            communicationSimulations.Count > 0 ? communicationSimulations : null);

        if (recordInSessionHistory)
        {
            sessionState.RecordRun(record);
            if (stopAtNodeId == null && record.IsSuccess)
            {
                sessionState.MarkSandboxRunVerified();
            }
        }
        return record;
    }

    private static bool IsBlockedProjectScopeStateWrite(Operator op)
    {
        var resolved = OperatorTypeAliasResolver.Resolve(op.Type);
        if (resolved is not (OperatorType.VariableWrite or OperatorType.VariableIncrement))
        {
            return false;
        }

        var rawScope = GetStringParam(op, "Scope", "Run").Trim();
        var sep = rawScope.IndexOf('|', StringComparison.Ordinal);
        var normalized = sep > 0 ? rawScope[..sep].Trim() : rawScope;
        return string.Equals(normalized, "Project", StringComparison.OrdinalIgnoreCase);
    }

    private enum PostCommUpstreamStatus
    {
        Ready,
        SkippedBranch,
        UpstreamFailedOrNotExecuted
    }

    private sealed record CommNodeExecutionResult(
        AgentV2CommunicationSimulationRecord Record,
        Dictionary<string, object>? Outputs,
        long ExecutionTimeMs);

    private static bool HasConsumersInSet(
        Guid sourceId,
        Dictionary<Guid, List<OperatorConnection>> outgoingBySourceId,
        HashSet<Guid> targetSet)
    {
        return outgoingBySourceId.TryGetValue(sourceId, out var outgoing) &&
               outgoing.Any(c => targetSet.Contains(c.TargetOperatorId));
    }

    private static OperatorFlow BuildNormalWaveFlow(OperatorFlow sanitizedBaseFlow, HashSet<Guid> waveNormalIds)
    {
        var waveFlow = ExecutionFlowIdentity.CloneFlow(sanitizedBaseFlow);
        foreach (var op in waveFlow.Operators)
        {
            if (op.IsEnabled && !waveNormalIds.Contains(op.Id))
            {
                op.Disable();
            }
        }
        return waveFlow;
    }

    private static void PropagateCompletedOutputsToWaveInitialInputs(
        HashSet<Guid> waveNormalIds,
        Dictionary<Guid, List<OperatorConnection>> incomingByTargetId,
        Dictionary<Guid, Operator> originalOpsById,
        Dictionary<Guid, Dictionary<string, object>> nodeOutputsById,
        Dictionary<Guid, Dictionary<string, object>> operatorInitialInputs)
    {
        foreach (var targetId in waveNormalIds)
        {
            if (!originalOpsById.TryGetValue(targetId, out var targetOp) ||
                !incomingByTargetId.TryGetValue(targetId, out var incoming) ||
                incoming.Count == 0)
            {
                continue;
            }

            foreach (var conn in incoming)
            {
                if (waveNormalIds.Contains(conn.SourceOperatorId))
                {
                    continue;
                }

                if (!originalOpsById.TryGetValue(conn.SourceOperatorId, out var sourceOp) ||
                    !nodeOutputsById.TryGetValue(conn.SourceOperatorId, out var sourceOutputs))
                {
                    continue;
                }

                var sourcePort = sourceOp.OutputPorts.FirstOrDefault(p => p.Id == conn.SourcePortId);
                var targetPort = targetOp.InputPorts.FirstOrDefault(p => p.Id == conn.TargetPortId);
                if (sourcePort == null || targetPort == null)
                {
                    continue;
                }

                if (OperatorTypeAliasResolver.Resolve(targetOp.Type) == OperatorType.ImageAcquisition &&
                    string.Equals(targetPort.Name, "Image", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                object? data;
                if (OperatorTypeAliasResolver.Resolve(sourceOp.Type) == OperatorType.ConditionalBranch)
                {
                    if (!TryGetValueCaseInsensitive(sourceOutputs, sourcePort.Name, out data) || data == null)
                    {
                        continue;
                    }
                }
                else if (!TryResolveConnectedSourceOutput(sourceOutputs, sourceOp, sourcePort, out data) || data == null)
                {
                    continue;
                }

                if (!operatorInitialInputs.TryGetValue(targetOp.Id, out var portMap))
                {
                    portMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    operatorInitialInputs[targetOp.Id] = portMap;
                }

                portMap[targetPort.Name] = data;
            }
        }
    }

    private static HashSet<Guid> BuildActiveScopeIds(IReadOnlyList<Operator> topoOrder, Guid? stopAtNodeId)
    {
        var scope = new HashSet<Guid>();
        if (!stopAtNodeId.HasValue)
        {
            foreach (var op in topoOrder) scope.Add(op.Id);
            return scope;
        }

        foreach (var op in topoOrder)
        {
            scope.Add(op.Id);
            if (op.Id == stopAtNodeId.Value)
            {
                break;
            }
        }
        return scope;
    }

    private static PostCommUpstreamStatus EvaluatePostCommUpstreamStatus(
        List<OperatorConnection>? incoming,
        HashSet<Guid> activeScopeIds,
        Dictionary<Guid, Operator> originalOpsById,
        Dictionary<Guid, Operator> managedCommOriginalOps,
        Dictionary<Guid, bool> mainNodeSucceededById,
        Dictionary<Guid, bool> commNodeSucceededById,
        HashSet<Guid> skippedBranchNodeIds,
        Dictionary<Guid, Dictionary<string, object>> nodeOutputsById,
        bool mainGraphSucceeded)
    {
        if (incoming is null || incoming.Count == 0)
        {
            return mainGraphSucceeded
                ? PostCommUpstreamStatus.Ready
                : PostCommUpstreamStatus.UpstreamFailedOrNotExecuted;
        }

        var enabledIncoming = incoming
            .Where(c => originalOpsById.TryGetValue(c.SourceOperatorId, out var src) && src.IsEnabled && activeScopeIds.Contains(src.Id))
            .ToList();
        if (enabledIncoming.Count == 0)
        {
            return mainGraphSucceeded
                ? PostCommUpstreamStatus.Ready
                : PostCommUpstreamStatus.UpstreamFailedOrNotExecuted;
        }

        var branchConns = enabledIncoming
            .Where(c => originalOpsById.TryGetValue(c.SourceOperatorId, out var src) &&
                        OperatorTypeAliasResolver.Resolve(src.Type) == OperatorType.ConditionalBranch)
            .ToList();
        if (branchConns.Count > 0)
        {
            foreach (var conn in branchConns)
            {
                if (!mainNodeSucceededById.TryGetValue(conn.SourceOperatorId, out var brOk) || !brOk)
                {
                    return PostCommUpstreamStatus.UpstreamFailedOrNotExecuted;
                }
            }

            var anyBranchActivated = false;
            foreach (var conn in branchConns)
            {
                var srcOp = originalOpsById[conn.SourceOperatorId];
                var srcPort = srcOp.OutputPorts.FirstOrDefault(p => p.Id == conn.SourcePortId);
                if (srcPort != null &&
                    nodeOutputsById.TryGetValue(conn.SourceOperatorId, out var srcOutputs) &&
                    TryGetValueCaseInsensitive(srcOutputs, srcPort.Name, out var branchVal) &&
                    branchVal != null)
                {
                    anyBranchActivated = true;
                    break;
                }
            }

            if (!anyBranchActivated)
            {
                return PostCommUpstreamStatus.SkippedBranch;
            }
        }

        if (enabledIncoming.All(c => skippedBranchNodeIds.Contains(c.SourceOperatorId)))
        {
            return PostCommUpstreamStatus.SkippedBranch;
        }

        foreach (var conn in enabledIncoming)
        {
            if (skippedBranchNodeIds.Contains(conn.SourceOperatorId))
            {
                continue;
            }

            if (managedCommOriginalOps.ContainsKey(conn.SourceOperatorId))
            {
                if (!commNodeSucceededById.TryGetValue(conn.SourceOperatorId, out var commOk) || !commOk)
                {
                    return PostCommUpstreamStatus.UpstreamFailedOrNotExecuted;
                }
            }
            else
            {
                if (!mainNodeSucceededById.TryGetValue(conn.SourceOperatorId, out var mainOk) || !mainOk)
                {
                    return PostCommUpstreamStatus.UpstreamFailedOrNotExecuted;
                }
            }
        }

        return PostCommUpstreamStatus.Ready;
    }

    private static Dictionary<string, object>? PrepareCommunicationInputs(
        Operator targetOp,
        Dictionary<Guid, List<OperatorConnection>> incomingByTargetId,
        Dictionary<Guid, Operator> originalOpsById,
        Dictionary<Guid, Dictionary<string, object>> nodeOutputsById)
    {
        if (!incomingByTargetId.TryGetValue(targetOp.Id, out var incoming) || incoming.Count == 0)
        {
            return null;
        }

        var inputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var conn in incoming)
        {
            if (!originalOpsById.TryGetValue(conn.SourceOperatorId, out var sourceOp) ||
                !nodeOutputsById.TryGetValue(conn.SourceOperatorId, out var sourceOutputs))
            {
                continue;
            }

            var sourcePort = sourceOp.OutputPorts.FirstOrDefault(p => p.Id == conn.SourcePortId);
            var targetPort = targetOp.InputPorts.FirstOrDefault(p => p.Id == conn.TargetPortId);
            if (sourcePort == null)
            {
                continue;
            }

            var resolvedSourceType = OperatorTypeAliasResolver.Resolve(sourceOp.Type);
            if (resolvedSourceType == OperatorType.ConditionalBranch)
            {
                var portName = sourcePort.Name;
                if (TryGetValueCaseInsensitive(sourceOutputs, portName, out var portData) && portData != null)
                {
                    if (targetPort != null)
                    {
                        inputs[targetPort.Name] = portData;
                    }
                    if (!inputs.ContainsKey(portName))
                    {
                        inputs[portName] = portData;
                    }
                    if (TryGetValueCaseInsensitive(sourceOutputs, "Result", out var res) && res != null)
                    {
                        inputs["ConditionResult"] = res;
                    }
                    if (TryGetValueCaseInsensitive(sourceOutputs, "Condition", out var cond) && cond != null)
                    {
                        inputs["Condition"] = cond;
                    }
                    if (TryGetValueCaseInsensitive(sourceOutputs, "ActualValue", out var actual) && actual != null)
                    {
                        inputs["ActualValue"] = actual;
                    }
                }
            }
            else if (TryResolveConnectedSourceOutput(sourceOutputs, sourceOp, sourcePort, out var data) && data != null)
            {
                var targetKey = targetPort?.Name ?? sourcePort.Name;
                inputs[targetKey] = data;
            }
        }

        return inputs.Count > 0 ? inputs : null;
    }

    private static void PropagatePhaseAOutputsToInitialInputs(
        Operator sourceOp,
        Dictionary<string, object> sourceOutputs,
        Dictionary<Guid, List<OperatorConnection>> outgoingBySourceId,
        Dictionary<Guid, Operator> originalOpsById,
        Dictionary<Guid, Dictionary<string, object>> operatorInitialInputs)
    {
        if (!outgoingBySourceId.TryGetValue(sourceOp.Id, out var outgoing) || outgoing.Count == 0)
        {
            return;
        }

        foreach (var conn in outgoing)
        {
            if (!originalOpsById.TryGetValue(conn.TargetOperatorId, out var targetOp))
            {
                continue;
            }

            var sourcePort = sourceOp.OutputPorts.FirstOrDefault(p => p.Id == conn.SourcePortId);
            var targetPort = targetOp.InputPorts.FirstOrDefault(p => p.Id == conn.TargetPortId);
            if (sourcePort == null || targetPort == null)
            {
                continue;
            }

            // 严禁覆写 ImageAcquisition 的样本图像输入
            if (OperatorTypeAliasResolver.Resolve(targetOp.Type) == OperatorType.ImageAcquisition &&
                string.Equals(targetPort.Name, "Image", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryResolveConnectedSourceOutput(sourceOutputs, sourceOp, sourcePort, out var data) || data == null)
            {
                continue;
            }

            if (!operatorInitialInputs.TryGetValue(targetOp.Id, out var portMap))
            {
                portMap = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                operatorInitialInputs[targetOp.Id] = portMap;
            }

            portMap[targetPort.Name] = data;
        }
    }

    private async Task<CommNodeExecutionResult> ExecuteCommunicationNodeAsync(
        Operator origOp,
        string alias,
        Dictionary<string, object>? inputs,
        IReadOnlyDictionary<string, JsonElement>? mockIoInputs,
        bool liveTestVirtualDevices,
        CancellationToken cancellationToken)
    {
        var resolvedType = OperatorTypeAliasResolver.Resolve(origOp.Type);
        var sw = Stopwatch.StartNew();

        var canLive = _dryRunner.CanRunVirtualLive(origOp, liveTestVirtualDevices, out var denyReason);
        if (canLive && _executorsByType.TryGetValue(resolvedType, out var executor))
        {
            // 先做纯内存协议预演提取目标点位、解析值与报文编码预览，再发起真实本机回环执行
            var preview = _dryRunner.Simulate(origOp, alias, CloneInputDictionary(inputs), mockIoInputs);
            OperatorExecutionOutput execOut;
            try
            {
                execOut = await executor.ExecuteAsync(origOp, CloneInputDictionary(inputs), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                execOut = OperatorExecutionOutput.Failure($"本机虚拟设备联调异常: {ex.Message}");
            }

            sw.Stop();
            var meta = preview.Record;
            string? responsePreview = null;
            if (execOut.IsSuccess && execOut.OutputData != null)
            {
                if (TryGetValueCaseInsensitive(execOut.OutputData, "Response", out var respVal) && respVal != null)
                {
                    var text = Convert.ToString(respVal, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrEmpty(text))
                    {
                        responsePreview = text;
                    }
                }
                else if (TryGetValueCaseInsensitive(execOut.OutputData, "Value", out var valObj) && valObj != null)
                {
                    responsePreview = Convert.ToString(valObj, CultureInfo.InvariantCulture);
                }
            }

            var liveRecord = new AgentV2CommunicationSimulationRecord(
                NodeAlias: alias,
                NodeName: origOp.Name,
                OperatorType: resolvedType.ToString(),
                Mode: "VirtualLive",
                Direction: meta.Direction,
                ProfileId: meta.ProfileId,
                Protocol: meta.Protocol,
                Target: meta.Target,
                Operation: meta.Operation,
                IsSuccess: execOut.IsSuccess,
                ResolvedValue: meta.ResolvedValue,
                EncodedPreview: meta.EncodedPreview,
                ResponsePreview: responsePreview,
                ErrorMessage: execOut.IsSuccess ? null : (execOut.ErrorMessage ?? "本机虚拟设备实测执行失败。"),
                Note: execOut.IsSuccess ? "已通过本机回环虚拟设备真实协议实测" : "本机回环虚拟设备真实协议实测失败");

            return new CommNodeExecutionResult(
                liveRecord,
                execOut.IsSuccess ? execOut.OutputData : null,
                sw.ElapsedMilliseconds);
        }

        string? noteOverride = null;
        if (liveTestVirtualDevices)
        {
            noteOverride = denyReason ?? $"未注入 {resolvedType} 实时执行器，已降级为 Dry-Run 预演。";
        }

        var outcome = _dryRunner.Simulate(origOp, alias, CloneInputDictionary(inputs), mockIoInputs, noteOverride);
        sw.Stop();
        return new CommNodeExecutionResult(outcome.Record, outcome.Outputs, sw.ElapsedMilliseconds);
    }

    private AgentV2CommunicationSimulationRecord CreateSkippedBranchRecord(Operator origOp, string alias)
    {
        var resolvedType = OperatorTypeAliasResolver.Resolve(origOp.Type);
        var profileId = GetStringParam(origOp, "ProfileId", string.Empty).Trim();
        string protocol;
        string operation;
        string direction;
        string target;

        switch (resolvedType)
        {
            case OperatorType.SiemensS7Communication:
            case OperatorType.MitsubishiMcCommunication:
            case OperatorType.OmronFinsCommunication:
            {
                protocol = resolvedType switch
                {
                    OperatorType.SiemensS7Communication => ExecutionPlcProtocols.SiemensS7,
                    OperatorType.MitsubishiMcCommunication => ExecutionPlcProtocols.MitsubishiMc,
                    _ => ExecutionPlcProtocols.OmronFins
                };
                var rawOp = OperatorEnumOptionHelper.StripLabel(GetStringParam(origOp, "Operation", "Read")).Trim();
                operation = PlcOperatorParameterContract.TryNormalizeOperation(rawOp, out var normOp) ? normOp : rawOp;
                direction = PlcOperatorParameterContract.IsWrite(operation) ? "Write" : "Read";
                var addr = GetStringParam(origOp, "Address", string.Empty).Trim();
                target = ResolvePlcDisplayTarget(profileId, protocol, addr, operation);
                break;
            }
            case OperatorType.ModbusCommunication:
            {
                protocol = ExecutionPlcProtocols.ModbusTcp;
                operation = OperatorEnumOptionHelper.StripLabel(GetStringParam(origOp, "FunctionCode", "ReadHolding")).Trim();
                direction = operation.Equals("WriteSingle", StringComparison.OrdinalIgnoreCase) ||
                            operation.Equals("WriteMultiple", StringComparison.OrdinalIgnoreCase)
                    ? "Write"
                    : "Read";
                var addr = GetStringParam(origOp, "RegisterAddress", "0").Trim();
                target = ResolvePlcDisplayTarget(profileId, protocol, addr, operation);
                break;
            }
            case OperatorType.TcpCommunication:
            {
                protocol = "TCP";
                operation = OperatorEnumOptionHelper.StripLabel(GetStringParam(origOp, "Operation", "SendAndReceive")).Trim();
                direction = operation.Equals("SendOnly", StringComparison.OrdinalIgnoreCase)
                    ? "Write"
                    : operation.Equals("ReceiveOnly", StringComparison.OrdinalIgnoreCase)
                        ? "Read"
                        : "ReadWrite";
                target = TcpCommunicationProfile.ModeClient;
                if (_profileResolver != null && !string.IsNullOrWhiteSpace(profileId))
                {
                    var tcpRes = _profileResolver.ResolveTcp(profileId, operation);
                    if (tcpRes.Resolved && tcpRes.Resource != null)
                    {
                        target = TcpCommunicationProfile.NormalizeMode(tcpRes.Resource.Profile.Mode);
                    }
                }
                break;
            }
            default:
            {
                protocol = "Trigger";
                operation = "Trigger";
                direction = "Trigger";
                target = OperatorEnumOptionHelper.StripLabel(GetStringParam(origOp, "TriggerMode", "Software")).Trim();
                break;
            }
        }

        return new AgentV2CommunicationSimulationRecord(
            NodeAlias: alias,
            NodeName: origOp.Name,
            OperatorType: resolvedType.ToString(),
            Mode: "SkippedBranch",
            Direction: direction,
            ProfileId: profileId,
            Protocol: protocol,
            Target: target,
            Operation: operation,
            IsSuccess: true,
            Note: "条件分支未命中，已跳过");
    }

    private string ResolvePlcDisplayTarget(string profileId, string protocol, string address, string operation)
    {
        if (_profileResolver != null && !string.IsNullOrWhiteSpace(profileId) && !string.IsNullOrWhiteSpace(address))
        {
            var resolution = _profileResolver.ResolvePlc(
                profileId,
                new PlcExecutionResourceRequest(protocol, address, operation, 1));
            if (resolution.Resolved && resolution.Resource != null && !string.IsNullOrWhiteSpace(resolution.Resource.BindingName))
            {
                return $"{resolution.Resource.Address} ({resolution.Resource.BindingName.Trim()})";
            }
        }
        return address;
    }

    private static bool TryResolveConnectedSourceOutput(
        IReadOnlyDictionary<string, object> sourceOutputs,
        Operator sourceOp,
        Port sourcePort,
        out object? data)
    {
        if (TryGetValueCaseInsensitive(sourceOutputs, sourcePort.Name, out data))
        {
            return true;
        }

        if (sourceOp.OutputPorts.Count == 1)
        {
            foreach (var fallbackKey in new[] { "Value", "Response", "Result", "Output" })
            {
                if (TryGetValueCaseInsensitive(sourceOutputs, fallbackKey, out data))
                {
                    return true;
                }
            }
        }

        data = null;
        return false;
    }

    private static bool TryGetValueCaseInsensitive(
        IReadOnlyDictionary<string, object> dict,
        string key,
        out object? value)
    {
        if (dict.TryGetValue(key, out value))
        {
            return true;
        }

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

    private static Dictionary<string, object>? CloneInputDictionary(Dictionary<string, object>? inputs)
        => inputs is { Count: > 0 }
            ? new Dictionary<string, object>(inputs, StringComparer.OrdinalIgnoreCase)
            : null;

    private static string GetStringParam(Operator op, string name, string defaultValue)
    {
        var param = op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        var val = param is null ? null : OperatorScalarInputHelper.UnwrapJsonScalar(param.GetValue() ?? param.Value);
        return val is null ? defaultValue : Convert.ToString(val, CultureInfo.InvariantCulture) ?? defaultValue;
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
        (resolvedOpType == OperatorType.FisheyeUndistort && string.Equals(key, "UndistortedImage", StringComparison.OrdinalIgnoreCase)) ||
        (resolvedOpType == OperatorType.ImageDiff && string.Equals(key, "Image", StringComparison.OrdinalIgnoreCase));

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

    internal static bool TryExtractImageBytes(object? value, out byte[]? bytes)
        => TryConvertToImageBytes(value, out bytes);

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

    private static Dictionary<string, string>? ExtractFullTextDigests(Dictionary<string, object>? raw)
    {
        if (raw == null || raw.Count == 0)
        {
            return null;
        }

        Dictionary<string, string>? digests = null;
        foreach (var (key, value) in raw)
        {
            string? fullText = value switch
            {
                string s => s,
                JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
                _ => null
            };
            if (string.IsNullOrEmpty(fullText) || fullText.Length <= 300)
            {
                continue;
            }

            digests ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            digests[key] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullText)));
        }

        return digests;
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
            case bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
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
