// FlowExecutionService.cs
// 流程执行服务实现
// 负责流程调度、调试缓存和图像生命周期管理。

using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.ResultPaths;
using ClearVision.Product.Core.RuntimeAssets;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;
using ClearVision.Product.Infrastructure.Logging;
using ClearVision.Product.Infrastructure.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// 流程执行服务实现
/// </summary>
public class FlowExecutionService : IFlowExecutionEngine, IFlowDefinitionValidator, IDisposable
{
    private static readonly TimeSpan DebugCleanupInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DebugSessionTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ExecutionStatusTtl = TimeSpan.FromSeconds(30);
    private static readonly Lazy<OperatorFactory> ConstraintMetadataFactory = new(() => new OperatorFactory());
    private const string OperatorCanceledErrorMessage = "Operator execution was canceled.";
    private const int DefaultDebugCacheMaxEntries = 256;
    private static readonly JsonSerializerOptions SpatialJsonOptions = new(JsonSerializerDefaults.Web);
    private const long DefaultDebugCacheMaxBytes = 128L * 1024 * 1024;
    private const long DefaultDebugCacheMaxEntryBytes = 32L * 1024 * 1024;
    internal const int MaxNormalizedCollectionItems = 4096;
    private const int MaxDirectoryFingerprintEntries = 512;

    private sealed record CachedRawImagePayload(
        int Rows,
        int Cols,
        int MatTypeValue,
        byte[] RawBytes,
        bool RestoreAsBareMat);

    private sealed record CachedEncodedImagePayload(byte[] Bytes);
    private sealed record CachedTypedListPayload(Type ConcreteListType, IReadOnlyList<object?> Items);
    private sealed record CachedTypedArrayPayload(Type ElementType, IReadOnlyList<object?> Items);
    private sealed record CachedTypedDictionaryPayload(Type ConcreteDictionaryType, IReadOnlyList<KeyValuePair<object, object?>> Entries);
    private static readonly ConditionalWeakTable<OperatorFlow, FlowExecutionPlanCache> FlowExecutionPlanCaches = new();
    private static readonly ConditionalWeakTable<Operator, ParameterFingerprintOrderCache> FingerprintParameterOrderCaches = new();
    private static readonly HashSet<OperatorType> AutoParallelBlockedOperatorTypes =
    [
        OperatorType.ImageAcquisition,
        OperatorType.ResultOutput,
        OperatorType.ModbusCommunication,
        OperatorType.ModbusRtuCommunication,
        OperatorType.TcpCommunication,
        OperatorType.SerialCommunication,
        OperatorType.SiemensS7Communication,
        OperatorType.MitsubishiMcCommunication,
        OperatorType.OmronFinsCommunication,
        OperatorType.DatabaseWrite,
        OperatorType.HttpRequest,
        OperatorType.MqttPublish,
        OperatorType.ImageSave,
        OperatorType.TextSave,
        OperatorType.VariableWrite,
        OperatorType.VariableIncrement,
        OperatorType.CycleCounter,
        OperatorType.TimerStatistics,
        OperatorType.ForEach,
        OperatorType.ScriptOperator,
        OperatorType.TriggerModule,
        OperatorType.FrameChangeTrigger,
        OperatorType.FrameAveraging,
        OperatorType.DeepLearning,
        OperatorType.OnnxInference,
        OperatorType.SemanticSegmentation,
        OperatorType.AnomalyDetection,
        OperatorType.VariationModel,
        OperatorType.ColorAnomaly,
        OperatorType.CalibrationLoader,
        OperatorType.CameraCalibration,
        OperatorType.TranslationRotationCalibration,
        OperatorType.StereoCalibration,
        OperatorType.HandEyeCalibration
    ];

    private static string SanitizeLogValue(object? value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    private readonly ConcurrentDictionary<Guid, FlowExecutionStatus> _executionStatuses = new();
    private readonly Dictionary<OperatorType, IOperatorExecutor> _executors;
    private readonly ILogger<FlowExecutionService> _logger;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _executionCancellations = new();
    private readonly IVariableContext _variableContext;
    private readonly IProjectVariableExecutionContextAccessor _projectVariableContextAccessor;
    private readonly IExecutionResourceProfileResolver? _resourceProfileResolver;

    // 调试输出缓存按调试会话和算子分桶；大小索引在 _debugCacheEvictionGate 下同步维护。
    private readonly ConcurrentDictionary<(Guid DebugSessionId, Guid OperatorId), Dictionary<string, object>> _debugCache = new();
    private readonly ConcurrentDictionary<(Guid DebugSessionId, Guid OperatorId), string> _debugCacheFingerprints = new();
    private readonly ConcurrentDictionary<(Guid DebugSessionId, Guid OperatorId), long> _debugCacheEntrySizes = new();
    private readonly ConcurrentDictionary<Guid, DebugOptions> _debugOptions = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _debugSessionLastAccess = new();
    private readonly ConcurrentDictionary<Guid, SandboxSessionVariableState> _sandboxSessionVariables = new();
    private readonly object _debugCacheEvictionGate = new();

    private sealed class SandboxSessionVariableState
    {
        public long CycleCount { get; set; }
        public Dictionary<string, object> Variables { get; } = new(StringComparer.Ordinal);
    }
    private readonly int _debugCacheMaxEntries;
    private readonly long _debugCacheMaxBytes;
    private readonly long _debugCacheMaxEntryBytes;
    private long _debugCacheBytes;
    private readonly Timer _debugCacheCleanupTimer;
    private bool _disposed;

    private readonly record struct FlowExecutionPlanStamp(
        DateTime? FlowModifiedAt,
        int OperatorCount,
        int ConnectionCount,
        int TopologyHash);

    private sealed class FlowExecutionPlan
    {
        private FlowExecutionPlan(
            OperatorFlow flow,
            FlowExecutionPlanStamp stamp,
            FlowTopologyIndex topology,
            List<Operator> executionOrder,
            List<List<Operator>> executionLayers,
            Dictionary<(Guid OperatorId, Guid PortId), int> fanOutDegrees)
        {
            Flow = flow;
            Stamp = stamp;
            Topology = topology;
            ExecutionOrder = executionOrder;
            ExecutionLayers = executionLayers;
            FanOutDegrees = fanOutDegrees;
            ResultOutputCandidates = BuildReverseCandidates(executionOrder, op => op.Type == OperatorType.ResultOutput);
            ResultJudgmentCandidates = BuildReverseCandidates(executionOrder, op => op.Type == OperatorType.ResultJudgment);
            ReverseExecutionOrder = BuildReverseCandidates(executionOrder, _ => true);
        }

        public OperatorFlow Flow { get; }
        public FlowExecutionPlanStamp Stamp { get; }
        public FlowTopologyIndex Topology { get; }
        public List<Operator> ExecutionOrder { get; }
        public List<List<Operator>> ExecutionLayers { get; }
        public Dictionary<(Guid OperatorId, Guid PortId), int> FanOutDegrees { get; }
        public List<Operator> ResultOutputCandidates { get; }
        public List<Operator> ResultJudgmentCandidates { get; }
        public List<Operator> ReverseExecutionOrder { get; }

        public static FlowExecutionPlan Build(OperatorFlow flow, FlowExecutionPlanStamp stamp)
        {
            var topology = FlowTopologyIndex.Build(flow);
            var executionOrder = topology.BuildExecutionOrder(flow.Operators);
            var executionLayers = BuildExecutionLayers(executionOrder, topology);
            var fanOutDegrees = AnalyzeFanOutDegrees(flow.Connections);
            return new FlowExecutionPlan(flow, stamp, topology, executionOrder, executionLayers, fanOutDegrees);
        }

        public FlowInputPreparationIndex CreateInputPreparationIndex() => new(Topology);

        private static List<Operator> BuildReverseCandidates(
            IReadOnlyList<Operator> executionOrder,
            Func<Operator, bool> predicate)
        {
            var candidates = new List<Operator>();
            for (var index = executionOrder.Count - 1; index >= 0; index--)
            {
                var op = executionOrder[index];
                if (predicate(op))
                {
                    candidates.Add(op);
                }
            }

            return candidates;
        }
    }

    private sealed class FlowExecutionPlanCache
    {
        private readonly object _gate = new();
        private FlowExecutionPlan? _plan;

        public FlowExecutionPlan GetOrBuild(OperatorFlow flow, FlowExecutionPlanStamp stamp)
        {
            var cached = _plan;
            if (cached != null && cached.Stamp.Equals(stamp))
            {
                return cached;
            }

            lock (_gate)
            {
                cached = _plan;
                if (cached != null && cached.Stamp.Equals(stamp))
                {
                    return cached;
                }

                var rebuilt = FlowExecutionPlan.Build(flow, stamp);
                _plan = rebuilt;
                return rebuilt;
            }
        }
    }

    private sealed class OperatorInputPreparationException : Exception
    {
        public OperatorInputPreparationException(string code, string message)
            : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }

    private enum SpatialContextResolverStatus
    {
        Absent,
        Matched,
        InvalidBinding,
        AmbiguousBinding,
        Malformed
    }

    private enum SpatialContextPortAssociation
    {
        None,
        Current,
        Other
    }

    private sealed record SpatialContextCandidate(string Key, SpatialContextV1 Context);

    private sealed record SpatialContextResolverOutcome(
        SpatialContextResolverStatus Status,
        SpatialContextV1? Context,
        string? ErrorCode,
        string Message)
    {
        public static SpatialContextResolverOutcome Absent { get; } =
            new(SpatialContextResolverStatus.Absent, null, null, string.Empty);

        public static SpatialContextResolverOutcome Matched(SpatialContextV1 context) =>
            new(SpatialContextResolverStatus.Matched, context, null, string.Empty);

        public static SpatialContextResolverOutcome Fail(
            SpatialContextResolverStatus status,
            string errorCode,
            string message) =>
            new(status, null, errorCode, message);
    }

    private sealed class FlowTopologyIndex
    {
        private readonly Dictionary<Guid, Operator> _operatorsById;
        private readonly Dictionary<Guid, List<OperatorConnection>> _incomingConnectionsByTargetId;
        private readonly Dictionary<Guid, List<OperatorConnection>> _outgoingConnectionsBySourceId;
        private readonly Dictionary<(Guid OperatorId, Guid PortId), Port> _outputPortsByOperatorPortId;
        private readonly Dictionary<(Guid OperatorId, Guid PortId), Port> _inputPortsByOperatorPortId;
        private readonly Dictionary<(Guid OperatorId, string PortName), Port> _outputPortsByOperatorName;

        private FlowTopologyIndex(
            Dictionary<Guid, Operator> operatorsById,
            Dictionary<Guid, List<OperatorConnection>> incomingConnectionsByTargetId,
            Dictionary<Guid, List<OperatorConnection>> outgoingConnectionsBySourceId,
            Dictionary<(Guid OperatorId, Guid PortId), Port> outputPortsByOperatorPortId,
            Dictionary<(Guid OperatorId, Guid PortId), Port> inputPortsByOperatorPortId,
            Dictionary<(Guid OperatorId, string PortName), Port> outputPortsByOperatorName)
        {
            _operatorsById = operatorsById;
            _incomingConnectionsByTargetId = incomingConnectionsByTargetId;
            _outgoingConnectionsBySourceId = outgoingConnectionsBySourceId;
            _outputPortsByOperatorPortId = outputPortsByOperatorPortId;
            _inputPortsByOperatorPortId = inputPortsByOperatorPortId;
            _outputPortsByOperatorName = outputPortsByOperatorName;
        }

        public static FlowTopologyIndex Build(OperatorFlow flow)
        {
            var operatorsById = new Dictionary<Guid, Operator>(flow.Operators.Count);
            var incomingConnectionsByTargetId = new Dictionary<Guid, List<OperatorConnection>>();
            var outgoingConnectionsBySourceId = new Dictionary<Guid, List<OperatorConnection>>();
            var outputPortsByOperatorPortId = new Dictionary<(Guid OperatorId, Guid PortId), Port>();
            var inputPortsByOperatorPortId = new Dictionary<(Guid OperatorId, Guid PortId), Port>();
            var outputPortsByOperatorName = new Dictionary<(Guid OperatorId, string PortName), Port>();

            foreach (var op in flow.Operators)
            {
                operatorsById[op.Id] = op;

                foreach (var outputPort in op.OutputPorts)
                {
                    outputPortsByOperatorPortId[(op.Id, outputPort.Id)] = outputPort;
                    outputPortsByOperatorName.TryAdd((op.Id, outputPort.Name), outputPort);
                }

                foreach (var inputPort in op.InputPorts)
                {
                    inputPortsByOperatorPortId[(op.Id, inputPort.Id)] = inputPort;
                }
            }

            foreach (var connection in flow.Connections)
            {
                if (!incomingConnectionsByTargetId.TryGetValue(connection.TargetOperatorId, out var list))
                {
                    list = new List<OperatorConnection>();
                    incomingConnectionsByTargetId[connection.TargetOperatorId] = list;
                }

                // Keep original flow connection order to preserve merge/override semantics.
                list.Add(connection);

                if (!outgoingConnectionsBySourceId.TryGetValue(connection.SourceOperatorId, out var outgoingList))
                {
                    outgoingList = new List<OperatorConnection>();
                    outgoingConnectionsBySourceId[connection.SourceOperatorId] = outgoingList;
                }

                outgoingList.Add(connection);
            }

            return new FlowTopologyIndex(
                operatorsById,
                incomingConnectionsByTargetId,
                outgoingConnectionsBySourceId,
                outputPortsByOperatorPortId,
                inputPortsByOperatorPortId,
                outputPortsByOperatorName);
        }

        public List<Operator> BuildExecutionOrder(IReadOnlyList<Operator> operators)
        {
            var visited = new HashSet<Guid>();
            var result = new List<Operator>(operators.Count);

            foreach (var op in operators)
            {
                VisitOperator(op, visited, result);
            }

            return result;
        }

        public IReadOnlyList<OperatorConnection> GetIncomingConnections(Guid targetOperatorId) =>
            _incomingConnectionsByTargetId.TryGetValue(targetOperatorId, out var list)
                ? list
                : [];

        public IReadOnlyList<OperatorConnection> GetOutgoingConnections(Guid sourceOperatorId) =>
            _outgoingConnectionsBySourceId.TryGetValue(sourceOperatorId, out var list)
                ? list
                : [];

        public Operator? GetOperator(Guid operatorId)
        {
            _operatorsById.TryGetValue(operatorId, out var op);
            return op;
        }

        public Port? GetSourcePort(Guid sourceOperatorId, Guid sourcePortId)
        {
            _outputPortsByOperatorPortId.TryGetValue((sourceOperatorId, sourcePortId), out var sourcePort);
            return sourcePort;
        }

        public Port? GetTargetPort(Guid targetOperatorId, Guid targetPortId)
        {
            _inputPortsByOperatorPortId.TryGetValue((targetOperatorId, targetPortId), out var targetPort);
            return targetPort;
        }

        public Port? GetOutputPortByName(Guid operatorId, string portName)
        {
            _outputPortsByOperatorName.TryGetValue((operatorId, portName), out var port);
            return port;
        }

        private void VisitOperator(Operator op, HashSet<Guid> visited, List<Operator> result)
        {
            if (!visited.Add(op.Id))
            {
                return;
            }

            if (_incomingConnectionsByTargetId.TryGetValue(op.Id, out var dependencies))
            {
                foreach (var connection in dependencies)
                {
                    if (_operatorsById.TryGetValue(connection.SourceOperatorId, out var dependency))
                    {
                        VisitOperator(dependency, visited, result);
                    }
                }
            }

            result.Add(op);
        }
    }

    private sealed class FlowInputPreparationIndex
    {
        private readonly FlowTopologyIndex _topology;

        public int IncomingConnectionLookupCount { get; private set; }
        public int SourceOperatorLookupCount { get; private set; }
        public int SourcePortLookupCount { get; private set; }
        public int TargetPortLookupCount { get; private set; }

        public FlowInputPreparationIndex(OperatorFlow flow)
            : this(FlowTopologyIndex.Build(flow))
        {
        }

        public FlowInputPreparationIndex(FlowTopologyIndex topology)
        {
            _topology = topology;
        }

        public IReadOnlyList<OperatorConnection> GetIncomingConnections(Guid targetOperatorId)
        {
            IncomingConnectionLookupCount++;
            return _topology.GetIncomingConnections(targetOperatorId);
        }

        public Operator? GetSourceOperator(Guid sourceOperatorId)
        {
            SourceOperatorLookupCount++;
            return _topology.GetOperator(sourceOperatorId);
        }

        public Port? GetSourcePort(Guid sourceOperatorId, Guid sourcePortId)
        {
            SourcePortLookupCount++;
            return _topology.GetSourcePort(sourceOperatorId, sourcePortId);
        }

        public Port? GetTargetPort(Guid targetOperatorId, Guid targetPortId)
        {
            TargetPortLookupCount++;
            return _topology.GetTargetPort(targetOperatorId, targetPortId);
        }
    }

    private sealed record ParameterFingerprintOrderCache(
        DateTime? ModifiedAt,
        int ParameterCount,
        Parameter[] Parameters);

    private static FlowInputPreparationIndex BuildFlowInputPreparationIndex(OperatorFlow flow)
    {
        return GetFlowExecutionPlan(flow).CreateInputPreparationIndex();
    }

    private static FlowExecutionPlan GetFlowExecutionPlan(OperatorFlow flow)
    {
        var stamp = CreateFlowExecutionPlanStamp(flow);
        return FlowExecutionPlanCaches
            .GetValue(flow, _ => new FlowExecutionPlanCache())
            .GetOrBuild(flow, stamp);
    }

    private static FlowExecutionPlanStamp CreateFlowExecutionPlanStamp(OperatorFlow flow)
    {
        var hash = new HashCode();

        foreach (var op in flow.Operators)
        {
            hash.Add(op.Id);
            hash.Add(op.Type);
            hash.Add(op.IsEnabled);
            hash.Add(op.InputPorts.Count);
            foreach (var inputPort in op.InputPorts)
            {
                hash.Add(inputPort.Id);
                hash.Add(inputPort.Name, StringComparer.Ordinal);
                hash.Add(inputPort.DataType);
            }

            hash.Add(op.OutputPorts.Count);
            foreach (var outputPort in op.OutputPorts)
            {
                hash.Add(outputPort.Id);
                hash.Add(outputPort.Name, StringComparer.Ordinal);
                hash.Add(outputPort.DataType);
            }
        }

        foreach (var connection in flow.Connections)
        {
            hash.Add(connection.SourceOperatorId);
            hash.Add(connection.SourcePortId);
            hash.Add(connection.TargetOperatorId);
            hash.Add(connection.TargetPortId);
        }

        return new FlowExecutionPlanStamp(
            flow.ModifiedAt,
            flow.Operators.Count,
            flow.Connections.Count,
            hash.ToHashCode());
    }

    private static bool IsFlowSafeForAutoParallelization(OperatorFlow flow)
    {
        foreach (var op in flow.Operators)
        {
            if (AutoParallelBlockedOperatorTypes.Contains(op.Type))
            {
                return false;
            }
        }

        return true;
    }

    public FlowExecutionService(
        IEnumerable<IOperatorExecutor> executors,
        ILogger<FlowExecutionService> logger,
        IVariableContext variableContext,
        IProjectVariableExecutionContextAccessor? projectVariableContextAccessor = null,
        long? debugCacheMaxBytes = null,
        int? debugCacheMaxEntries = null,
        long? debugCacheMaxEntryBytes = null,
        IExecutionResourceProfileResolver? resourceProfileResolver = null)
    {
        _executors = BuildExecutorLookup(executors);
        _logger = logger;
        _variableContext = variableContext;
        _projectVariableContextAccessor = projectVariableContextAccessor ?? new ProjectVariableExecutionContextAccessor();
        _resourceProfileResolver = resourceProfileResolver;
        _debugCacheMaxBytes = Math.Max(0, debugCacheMaxBytes ?? DefaultDebugCacheMaxBytes);
        _debugCacheMaxEntries = Math.Max(0, debugCacheMaxEntries ?? DefaultDebugCacheMaxEntries);
        _debugCacheMaxEntryBytes = Math.Min(
            Math.Max(0, debugCacheMaxEntryBytes ?? DefaultDebugCacheMaxEntryBytes),
            _debugCacheMaxBytes);
        _debugCacheCleanupTimer = new Timer(CleanupStaleDebugSessions, null, DebugCleanupInterval, DebugCleanupInterval);
    }

    private static Dictionary<OperatorType, IOperatorExecutor> BuildExecutorLookup(IEnumerable<IOperatorExecutor> executors)
    {
        ArgumentNullException.ThrowIfNull(executors);

        var executorList = executors.ToList();
        var duplicateOperatorTypes = executorList
            .GroupBy(executor => executor.OperatorType)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(executor => executor.GetType().FullName).OrderBy(name => name))}")
            .OrderBy(item => item)
            .ToList();

        if (duplicateOperatorTypes.Count > 0)
        {
            throw new InvalidOperationException(
                "Duplicate operator executors by OperatorType: " + string.Join("; ", duplicateOperatorTypes));
        }

        return executorList.ToDictionary(executor => executor.OperatorType);
    }

    private static string CreateMissingExecutorMessage(OperatorType operatorType)
    {
        return $"算子 {operatorType} 尚未接入执行器，不能运行。";
    }

    public Task<FlowExecutionResult> ExecuteFlowAsync(
        OperatorFlow flow,
        Dictionary<string, object>? inputData,
        FlowExecutionMode executionMode,
        CancellationToken cancellationToken = default)
    {
        var enableParallel = executionMode == FlowExecutionMode.AutoSafeParallel &&
            IsFlowSafeForAutoParallelization(flow);

        if (executionMode == FlowExecutionMode.AutoSafeParallel && !enableParallel)
        {
            _logger.LogDebug(
                "[FlowExecution] AutoSafeParallel requested for flow {FlowId}, but the flow contains stateful or side-effect operators. Falling back to sequential execution.",
                flow.Id);
        }

        return ExecuteFlowAsync(flow, inputData, enableParallel, cancellationToken);
    }

    public async Task<FlowExecutionResult> ExecuteFlowAsync(
        OperatorFlow flow,
        Dictionary<string, object>? inputData = null,
        bool enableParallel = false,
        CancellationToken cancellationToken = default)
    {
        var unavailableOutputErrors = ValidateConnectedOutputAvailability(flow);
        if (unavailableOutputErrors.Count > 0)
        {
            return new FlowExecutionResult
            {
                IsSuccess = false,
                ErrorMessage = string.Join("; ", unavailableOutputErrors)
            };
        }

        var projectVariableContext = _projectVariableContextAccessor.Current;
        using var variableScope = _variableContext.BeginScope(new VariableContextScope(
            flow.Id,
            projectVariableContext?.RunId ?? Guid.NewGuid(),
            enableParallel ? "parallel-flow-run" : "sequential-flow-run"));

        // 每次流程执行视为一次变量循环，先递增再写入算子可读取的上下文。
        _variableContext.IncrementCycleCount();
        _logger.LogDebug("[FlowExecution] 循环计数: {CycleCount}", _variableContext.CycleCount);

        // Each ExecuteFlowAsync call owns its own FlowExecutionResult instance.
        var result = new FlowExecutionResult();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        ConcurrentDictionary<Guid, Dictionary<string, object>>? operatorOutputs = null;

        // 创建链接的 CancellationTokenSource
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _executionCancellations[flow.Id] = cts;

        try
        {
            // 执行计划缓存包含拓扑、扇出和端口索引，并按流程 stamp 自动失效。
            var plan = GetFlowExecutionPlan(flow);

            // 获取执行顺序（拓扑排序）
            var executionOrder = CreateProjectVariableExecutionOrder(plan, projectVariableContext);
            var executionLayers = CreateProjectVariableExecutionLayers(plan, projectVariableContext, executionOrder);
            var inputPreparationIndex = plan.CreateInputPreparationIndex();

            // 初始化执行状态
            var status = new FlowExecutionStatus
            {
                FlowId = flow.Id,
                IsExecuting = true,
                StartTime = DateTime.UtcNow,
                ProgressPercentage = 0
            };
            _executionStatuses[flow.Id] = status;

            // 存储每个算子的输出 - 使用 ConcurrentDictionary 支持并行执行
            operatorOutputs = new ConcurrentDictionary<Guid, Dictionary<string, object>>();

            // 设置初始输入数据
            if (inputData != null)
            {
                ApplyInitialInputRefCounts(inputData, executionOrder, inputPreparationIndex);
                operatorOutputs[Guid.Empty] = inputData;
            }

            if (enableParallel && executionOrder.Count > 1)
            {
                // 并行执行模式
                await ExecuteFlowParallelAsync(plan, executionOrder, executionLayers, operatorOutputs, result, status, cts.Token, inputPreparationIndex);
            }
            else
            {
                // 顺序执行模式
                await ExecuteFlowSequentialAsync(flow, plan, executionOrder, operatorOutputs, result, status, cts.Token, inputPreparationIndex);
            }

            stopwatch.Stop();
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;

            // Check whether execution was canceled.
            if (cts.Token.IsCancellationRequested)
            {
                result.IsSuccess = false;
                result.ErrorMessage = "Flow was canceled.";
            }
            else
            {
                result.IsSuccess = result.OperatorResults.All(r => r.IsSuccess);
            }

            result.WasShortCircuited = result.OperatorResults.Any(r => r.ShortCircuitedFlow);
            result.InputImage = result.OperatorResults
                .Select(operatorResult => operatorResult.InputImage)
                .FirstOrDefault(image => image is { Length: > 0 });

            // 记录流程执行完成日志
            _logger.LogFlowExecution(flow.Id, executionOrder.Count, stopwatch.ElapsedMilliseconds, result.IsSuccess);

            if (result.IsSuccess)
            {
                var flowOutputOperator = ResolveFlowOutputOperator(plan, operatorOutputs);
                if (flowOutputOperator != null)
                {
                    result.OutputData = ConvertImageWrappersToBytes(operatorOutputs[flowOutputOperator.Id]);
                }
            }

            status.IsExecuting = false;
            status.ProgressPercentage = 100;
            status.CompletedAt = DateTime.UtcNow;

            return result;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            result.IsSuccess = false;
            result.ErrorMessage = "Flow was canceled.";
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;
            return result;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.IsSuccess = false;
            result.ErrorMessage = $"流程执行异常: {ex.Message}";
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;
            _logger.LogError(ex, "流程执行异常: {FlowId}", flow.Id);
            return result;
        }
        finally
        {
            // 清理 CancellationTokenSource
            if (_executionCancellations.TryRemove(flow.Id, out var removedCts))
            {
                removedCts.Dispose();
            }

            if (_executionStatuses.TryGetValue(flow.Id, out var finalStatus))
            {
                finalStatus.IsExecuting = false;
                finalStatus.ProgressPercentage = 100;
                finalStatus.CompletedAt ??= DateTime.UtcNow;
            }

            if (operatorOutputs != null)
            {
                ReleaseRemainingImageWrappers(operatorOutputs, inputData);
            }
        }
    }

    public async Task<FlowExecutionResult> ExecuteFlowAsync(
        OperatorFlow flow,
        Dictionary<string, object>? inputData,
        ProjectVariableExecutionContext projectVariables,
        bool enableParallel = false,
        CancellationToken cancellationToken = default)
    {
        var authoritativeSession = projectVariables.Session;
        var requiresAuthoritativeCommit = ProjectGlobalVariableFlowValidator.HasProjectVariableWriteCapability(
            flow,
            authoritativeSession.Schema);
        if (!projectVariables.IsPreview &&
            requiresAuthoritativeCommit &&
            projectVariables.CommitHandler == null)
        {
            return CreateProjectVariableCommitCapabilityFailureResult();
        }

        var expectedVersions = authoritativeSession.GetSnapshots()
            .ToDictionary(snapshot => snapshot.VariableId, snapshot => snapshot.Version);
        using var workingSession = authoritativeSession.CreateSnapshotClone();
        var effectiveContext = new ProjectVariableExecutionContext(
            workingSession,
            projectVariables.BindingIndex,
            projectVariables.RunId,
            projectVariables.IsPreview);

        using var scope = _projectVariableContextAccessor.BeginScope(effectiveContext);
        var result = await ExecuteFlowAsync(flow, inputData, enableParallel, cancellationToken);
        if (!projectVariables.IsPreview && requiresAuthoritativeCommit && result.IsSuccess && !result.WasShortCircuited)
        {
            var commitResult = CommitProjectVariableChanges(projectVariables, authoritativeSession, workingSession, expectedVersions);
            if (!commitResult.Succeeded)
            {
                result.IsSuccess = false;
                result.ErrorMessage = commitResult.Error;
            }
        }

        return result;
    }

    private static FlowExecutionResult CreateProjectVariableCommitCapabilityFailureResult() => new()
    {
        IsSuccess = false,
        ErrorMessage = "GV040: project global variable formal writes require a persistence-capable commit handler before execution."
    };

    private static ProjectVariableCommitResult CommitProjectVariableChanges(
        ProjectVariableExecutionContext projectVariables,
        IProjectVariableSession authoritativeSession,
        IProjectVariableSession workingSession,
        IReadOnlyDictionary<Guid, long> expectedVersions)
    {
        if (projectVariables.CommitHandler != null)
        {
            try
            {
                return projectVariables.CommitHandler(workingSession, expectedVersions);
            }
            catch (Exception ex)
            {
                return ProjectVariableCommitResult.Failure($"GV030: project global variable commit failed: {ex.Message}");
            }
        }

        return ProjectVariableCommitResult.Failure(
            "GV040: project global variable formal writes require a persistence-capable commit handler before execution.");
    }

    /// <summary>
    /// 顺序执行流程
    /// </summary>
    private async Task ExecuteFlowSequentialAsync(
        OperatorFlow flow,
        FlowExecutionPlan plan,
        IReadOnlyList<Operator> executionOrder,
        ConcurrentDictionary<Guid, Dictionary<string, object>> operatorOutputs,
        FlowExecutionResult result,
        FlowExecutionStatus status,
        CancellationToken cancellationToken,
        FlowInputPreparationIndex inputPreparationIndex)
    {
        int completedCount = 0;
        foreach (var op in executionOrder)
        {
            // Check cancellation before the next operator.
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            status.CurrentOperatorId = op.Id;
            status.ProgressPercentage = (double)completedCount / executionOrder.Count * 100;

            if (!op.IsEnabled)
            {
                result.OperatorResults.Add(CreateSkippedOperatorResult(op));
                completedCount++;
                continue;
            }

            if (!TryResolveExecutor(op.Type, out var executor))
            {
                result.OperatorResults.Add(new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = false,
                    ErrorMessage = CreateMissingExecutorMessage(op.Type)
                });
                continue;
            }

            // 更新当前执行状态
            status.CurrentOperatorId = op.Id;
            status.ProgressPercentage = (double)completedCount / executionOrder.Count * 100;

            // 准备输入数据
            Dictionary<string, object> inputs;
            try
            {
                inputs = PrepareOperatorInputs(flow, op, operatorOutputs, inputPreparationIndex);
            }
            catch (OperatorInputPreparationException ex)
            {
                var preparationFailure = CreateInputPreparationFailureResult(op, ex);
                result.OperatorResults.Add(preparationFailure);
                result.IsSuccess = false;
                result.ErrorMessage = $"Operator '{op.Name}' input preparation failed: {preparationFailure.ErrorMessage}";
                break;
            }

            if (!TryApplyProjectVariableTargetBindings(op, inputs, out var effectiveOp, out var targetBindingError))
            {
                result.OperatorResults.Add(new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = false,
                    ErrorMessage = targetBindingError
                });
                result.IsSuccess = false;
                result.ErrorMessage = $"算子 '{op.Name}' 执行失败: {targetBindingError}";
                break;
            }

            // 执行算子
            var opResult = await ExecuteOperatorInternalAsync(effectiveOp, executor, inputs, cancellationToken);
            result.OperatorResults.Add(opResult);

            if (!opResult.IsSuccess)
            {
                result.IsSuccess = false;
                result.ErrorMessage = $"算子 '{op.Name}' 执行失败: {opResult.ErrorMessage}";
                break;
            }

            var outputs = opResult.OutputData ?? new Dictionary<string, object>();
            operatorOutputs[op.Id] = outputs;

            // Sprint 1 Task 1.1: 应用扇出引用计数
            ApplyFanOutRefCounts(op, outputs, plan.FanOutDegrees, plan.Topology);
            if (!TryCommitProjectVariableSourceBindings(op, outputs, out var sourceBindingError))
            {
                result.OperatorResults.Add(new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = false,
                    ErrorMessage = sourceBindingError
                });
                result.IsSuccess = false;
                result.ErrorMessage = $"算子 '{op.Name}' 执行失败: {sourceBindingError}";
                break;
            }

            completedCount++;

            if (opResult.ShortCircuitedFlow)
            {
                _logger.LogDebug(
                    "[FlowExecution] Operator '{OperatorName}' short-circuited this flow cycle.",
                    op.Name);
                break;
            }
        }
    }

    private static List<Operator> CreateProjectVariableExecutionOrder(
        FlowExecutionPlan plan,
        ProjectVariableExecutionContext? projectVariables)
    {
        var baseOrder = plan.ExecutionOrder;
        if (projectVariables == null ||
            !ProjectGlobalVariableFlowValidator.HasProjectVariableSemantics(plan.Flow, projectVariables.Session.Schema))
        {
            return baseOrder.ToList();
        }

        var schema = projectVariables.Session.Schema;
        if (!ProjectGlobalVariableFlowValidator.TryBuildExecutionOrder(
            plan.Flow,
            schema,
            baseOrder,
            out var ordered,
            out var diagnosticChain))
        {
            throw new InvalidOperationException($"GV024: {diagnosticChain}");
        }

        return ordered;
    }

    private static List<List<Operator>> CreateProjectVariableExecutionLayers(
        FlowExecutionPlan plan,
        ProjectVariableExecutionContext? projectVariables,
        IReadOnlyList<Operator> executionOrder)
    {
        return projectVariables == null ||
            !ProjectGlobalVariableFlowValidator.HasProjectVariableSemantics(plan.Flow, projectVariables.Session.Schema)
            ? plan.ExecutionLayers
            : BuildExecutionLayers(executionOrder, plan.Flow, projectVariables.Session.Schema);
    }

    private bool TryApplyProjectVariableTargetBindings(
        Operator op,
        Dictionary<string, object> inputs,
        out Operator effectiveOp,
        out string? error)
    {
        effectiveOp = op;
        error = null;
        var context = _projectVariableContextAccessor.Current;
        if (context == null)
        {
            return true;
        }

        var bindings = context.BindingIndex.GetTargets(op.Id);
        if (bindings.Count == 0)
        {
            return true;
        }

        var parameterOverrides = new Dictionary<Guid, object?>();
        foreach (var binding in bindings)
        {
            if (!context.Session.TryGetDefinition(binding.VariableId, out var definition))
            {
                error = $"GV008: project global variable '{binding.VariableId}' does not exist.";
                return false;
            }

            if (!context.Session.TryGetValue(binding.VariableId, out var value))
            {
                error = $"GV021: project global variable '{definition.Name}' has no current value.";
                return false;
            }

            var parameter = op.Parameters.FirstOrDefault(item => item.Id == binding.ParameterId);
            if (parameter == null)
            {
                error = $"GV011: target parameter '{binding.ParameterId}' does not exist on operator '{op.Name}'.";
                return false;
            }

            var expressionVariables = ProjectVariableValueTransform.BuildExpressionVariables(context.Session, ProjectVariableValueConverter.ToObject(value));
            if (!ProjectVariableValueTransform.TryConvertForParameter(
                    value,
                    definition.ValueType,
                    parameter.DataType,
                    binding.ConversionMode,
                    binding.Expression,
                    expressionVariables,
                    out var converted,
                    out var convertError))
            {
                error = $"GV022: project global variable '{definition.Name}' cannot be applied to parameter '{parameter.Name}' ({parameter.DataType}): {convertError}";
                return false;
            }

            inputs[parameter.Name] = converted!;
            parameterOverrides[parameter.Id] = converted;
        }

        effectiveOp = CloneOperatorWithParameterOverrides(op, parameterOverrides);
        return true;
    }

    private static Operator CloneOperatorWithParameterOverrides(
        Operator source,
        IReadOnlyDictionary<Guid, object?> parameterOverrides)
    {
        var clone = new Operator(source.Id, source.Name, source.Type, source.Position.X, source.Position.Y)
        {
            IsEnabled = source.IsEnabled,
            Metadata = source.Metadata,
            InputPorts = source.InputPorts,
            OutputPorts = source.OutputPorts,
            Parameters = new List<Parameter>(source.Parameters.Count)
        };

        foreach (var parameter in source.Parameters)
        {
            if (!parameterOverrides.TryGetValue(parameter.Id, out var overrideValue))
            {
                clone.Parameters.Add(parameter);
                continue;
            }

            var overridden = new Parameter(
                parameter.Id,
                parameter.Name,
                parameter.DisplayName,
                parameter.Description,
                parameter.DataType,
                parameter.DefaultValue,
                parameter.MinValue,
                parameter.MaxValue,
                parameter.IsRequired,
                parameter.Options);
            overridden.SetValue(overrideValue);
            clone.Parameters.Add(overridden);
        }

        return clone;
    }

    private bool TryCommitProjectVariableSourceBindings(
        Operator op,
        IReadOnlyDictionary<string, object> outputs,
        out string? error)
    {
        error = null;
        var context = _projectVariableContextAccessor.Current;
        if (context == null)
        {
            return true;
        }

        var bindings = context.BindingIndex.GetSources(op.Id);
        if (bindings.Count == 0)
        {
            return true;
        }

        if (!context.AllowWrites)
        {
            error = "GV042: project global variable source bindings cannot write inside a ForEach SubGraph.";
            return false;
        }

        var updates = new List<(Guid VariableId, JsonElement Value)>(bindings.Count);
        foreach (var binding in bindings)
        {
            if (!context.Session.TryGetDefinition(binding.VariableId, out var definition))
            {
                error = $"GV008: project global variable '{binding.VariableId}' does not exist.";
                return false;
            }

            var port = op.OutputPorts.FirstOrDefault(item => item.Id == binding.OutputPortId);
            if (port == null)
            {
                error = $"GV010: source output port '{binding.OutputPortId}' does not exist on operator '{op.Name}'.";
                return false;
            }

            var foundPortValue = outputs.TryGetValue(port.Name, out var value);
            if (!foundPortValue &&
                !string.IsNullOrWhiteSpace(binding.OutputPortName))
            {
                foundPortValue = outputs.TryGetValue(binding.OutputPortName, out value);
            }

            if (!foundPortValue)
            {
                error = $"GV023: source output '{port.Name}' did not produce a value for project global variable '{definition.Name}'.";
                return false;
            }

            try
            {
                var resolved = ResolveSourceBindingResultPath(binding, value);
                if (!resolved.Succeeded)
                {
                    error = $"GV029: source output '{port.Name}' cannot update project global variable '{definition.Name}': {resolved.Diagnostic}";
                    return false;
                }

                var resolvedValue = resolved.Value;
                var expressionVariables = ProjectVariableValueTransform.BuildExpressionVariables(context.Session, resolvedValue);
                if (!ProjectVariableValueTransform.TryConvertToVariableValue(
                        resolvedValue,
                        definition.ValueType,
                        binding.ConversionMode,
                        binding.Expression,
                        expressionVariables,
                        out var converted,
                        out var convertError))
                {
                    error = $"GV029: source output '{port.Name}' cannot update project global variable '{definition.Name}': {convertError}";
                    return false;
                }

                updates.Add((binding.VariableId, converted));
            }
            catch (Exception ex)
            {
                error = $"GV029: source output '{port.Name}' cannot update project global variable '{definition.Name}': {ex.Message}";
                return false;
            }
        }

        foreach (var update in updates)
        {
            context.Session.SetValue(
                update.VariableId,
                update.Value,
                ProjectVariableUpdatedBy.OperatorOutput,
                context.RunId,
                op.Id);
        }

        return true;
    }

    private static ResultPathResolutionResult ResolveSourceBindingResultPath(
        ProjectGlobalVariableSourceBinding binding,
        object? outputPortRoot)
    {
        var hasVersion = binding.ResultPathVersion.HasValue;
        var hasPath = binding.ResultPath != null;
        if (hasVersion != hasPath)
        {
            return new ResultPathResolutionResult(
                null,
                null,
                new ResultPathDiagnostic("RP101", "ResultPathVersion and ResultPath must be provided together."));
        }

        var version = hasVersion ? binding.ResultPathVersion!.Value : ResultPathV1.Version;
        var path = hasPath ? binding.ResultPath : ResultPathV1.Root;
        return ResultPathResolver.Resolve(version, path, outputPortRoot);
    }

    /// <summary>
    /// 并行执行流程 - 按层级并行执行无依赖的算子
    /// </summary>
    private async Task ExecuteFlowParallelAsync(
        FlowExecutionPlan plan,
        IReadOnlyList<Operator> executionOrder,
        IReadOnlyList<List<Operator>> executionLayers,
        ConcurrentDictionary<Guid, Dictionary<string, object>> operatorOutputs,
        FlowExecutionResult result,
        FlowExecutionStatus status,
        CancellationToken cancellationToken,
        FlowInputPreparationIndex inputPreparationIndex)
    {
        // 构建执行层级（哪些算子可以并行执行）
        var completedOperators = new HashSet<Guid>();
        var failed = false;

        foreach (var layer in executionLayers)
        {
            if (failed || cancellationToken.IsCancellationRequested)
                break;

            // 更新状态
            status.CurrentOperatorId = layer.First().Id;
            status.ProgressPercentage = (double)completedOperators.Count / executionOrder.Count * 100;

            using var layerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            OperatorExecutionResult? primaryLayerFailure = null;

            // 同一层级内的算子可并行执行；首个失败会通过 layerCts 请求取消同层剩余任务。
            var layerTasks = layer.Select(op => ExecuteParallelLayerOperatorAsync(
                plan,
                op,
                operatorOutputs,
                inputPreparationIndex,
                cancellationToken,
                layerCts,
                failedResult => Interlocked.CompareExchange(ref primaryLayerFailure, failedResult, null) is null)).ToList();

            // Wait for the layer to drain before mutating the method-local result accumulator.
            var layerResults = await Task.WhenAll(layerTasks);
            result.OperatorResults.AddRange(layerResults);

            // Stop parallel execution when any operator failed.
            if (layerResults.Any(r => !r.IsSuccess))
            {
                failed = true;
                var failedOp = primaryLayerFailure
                    ?? layerResults
                    .FirstOrDefault(r => !r.IsSuccess && !IsCanceledOperatorResult(r))
                    ?? layerResults.First(r => !r.IsSuccess);
                result.IsSuccess = false;
                result.ErrorMessage = cancellationToken.IsCancellationRequested
                    ? "Flow was canceled."
                    : $"算子 '{failedOp.OperatorName}' 执行失败: {failedOp.ErrorMessage}";
            }
            else if (layerResults.Any(r => r.ShortCircuitedFlow))
            {
                break;
            }

            foreach (var op in layer)
            {
                completedOperators.Add(op.Id);
            }
        }
    }

    private async Task<OperatorExecutionResult> ExecuteParallelLayerOperatorAsync(
        FlowExecutionPlan plan,
        Operator op,
        ConcurrentDictionary<Guid, Dictionary<string, object>> operatorOutputs,
        FlowInputPreparationIndex inputPreparationIndex,
        CancellationToken cancellationToken,
        CancellationTokenSource layerCts,
        Func<OperatorExecutionResult, bool> signalLayerFailure)
    {
        if (layerCts.Token.IsCancellationRequested)
        {
            return CreateCanceledOperatorResult(op);
        }

        if (!op.IsEnabled)
        {
            return CreateSkippedOperatorResult(op);
        }

        if (!TryResolveExecutor(op.Type, out var executor))
        {
            var missingExecutorResult = new OperatorExecutionResult
            {
                OperatorId = op.Id,
                OperatorName = op.Name,
                IsSuccess = false,
                ErrorMessage = CreateMissingExecutorMessage(op.Type)
            };

            if (!cancellationToken.IsCancellationRequested && signalLayerFailure(missingExecutorResult))
            {
                await CancelLayerAsync(layerCts);
            }

            return missingExecutorResult;
        }

        Dictionary<string, object> inputs;
        try
        {
            inputs = PrepareOperatorInputs(plan.Flow, op, operatorOutputs, inputPreparationIndex);
        }
        catch (OperatorInputPreparationException ex)
        {
            var preparationFailure = CreateInputPreparationFailureResult(op, ex);
            if (!cancellationToken.IsCancellationRequested && signalLayerFailure(preparationFailure))
            {
                await CancelLayerAsync(layerCts);
            }

            return preparationFailure;
        }

        if (!TryApplyProjectVariableTargetBindings(op, inputs, out var effectiveOp, out var targetBindingError))
        {
            var targetBindingResult = new OperatorExecutionResult
            {
                OperatorId = op.Id,
                OperatorName = op.Name,
                IsSuccess = false,
                ErrorMessage = targetBindingError
            };

            if (!cancellationToken.IsCancellationRequested && signalLayerFailure(targetBindingResult))
            {
                await CancelLayerAsync(layerCts);
            }

            return targetBindingResult;
        }

        var opResult = await ExecuteOperatorInternalAsync(effectiveOp, executor, inputs, layerCts.Token);

        if (opResult.IsSuccess)
        {
            var outputs = opResult.OutputData ?? new Dictionary<string, object>();
            operatorOutputs[op.Id] = outputs;

            ApplyFanOutRefCounts(op, outputs, plan.FanOutDegrees, plan.Topology);
            if (!TryCommitProjectVariableSourceBindings(op, outputs, out var sourceBindingError))
            {
                var sourceBindingResult = new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = false,
                    ErrorMessage = sourceBindingError
                };

                if (!cancellationToken.IsCancellationRequested && signalLayerFailure(sourceBindingResult))
                {
                    await CancelLayerAsync(layerCts);
                }

                return sourceBindingResult;
            }

            if (opResult.ShortCircuitedFlow)
            {
                _logger.LogDebug(
                    "[FlowExecution] Operator '{OperatorName}' short-circuited the current parallel layer.",
                    op.Name);
            }

            return opResult;
        }

        if (!cancellationToken.IsCancellationRequested && signalLayerFailure(opResult))
        {
            await CancelLayerAsync(layerCts);
        }

        if (!cancellationToken.IsCancellationRequested &&
            layerCts.IsCancellationRequested &&
            string.IsNullOrWhiteSpace(opResult.ErrorMessage))
        {
            return CreateCanceledOperatorResult(op, opResult.ExecutionTimeMs);
        }

        return opResult;
    }

    /// <summary>
    /// 构建执行层级 - 将算子分组，同一层的算子可以并行执行
    /// </summary>
    private static List<List<Operator>> BuildExecutionLayers(
        IReadOnlyList<Operator> executionOrder,
        FlowTopologyIndex topology)
    {
        var layers = new List<List<Operator>>();
        var inDegreeByOperatorId = new Dictionary<Guid, int>(executionOrder.Count);
        var scheduled = new HashSet<Guid>();

        foreach (var op in executionOrder)
        {
            inDegreeByOperatorId[op.Id] = topology.GetIncomingConnections(op.Id).Count;
        }

        var currentLayer = executionOrder
            .Where(op => inDegreeByOperatorId[op.Id] == 0)
            .ToList();
        if (currentLayer.Count == 0)
        {
            currentLayer = executionOrder.ToList();
        }

        while (currentLayer.Count > 0)
        {
            layers.Add(currentLayer);

            foreach (var op in currentLayer)
            {
                scheduled.Add(op.Id);
            }

            var nextLayer = new List<Operator>();
            foreach (var op in currentLayer)
            {
                foreach (var connection in topology.GetOutgoingConnections(op.Id))
                {
                    if (!inDegreeByOperatorId.TryGetValue(connection.TargetOperatorId, out var inDegree))
                    {
                        continue;
                    }

                    inDegree--;
                    inDegreeByOperatorId[connection.TargetOperatorId] = inDegree;
                    if (inDegree == 0 &&
                        !scheduled.Contains(connection.TargetOperatorId) &&
                        topology.GetOperator(connection.TargetOperatorId) is { } nextOperator)
                    {
                        nextLayer.Add(nextOperator);
                    }
                }
            }

            if (nextLayer.Count == 0)
            {
                var remaining = executionOrder
                    .Where(op => !scheduled.Contains(op.Id))
                    .ToList();
                if (remaining.Count == 0)
                {
                    break;
                }

                nextLayer = remaining;
            }

            currentLayer = nextLayer;
        }

        return layers;
    }

    private static List<List<Operator>> BuildExecutionLayers(
        IReadOnlyList<Operator> executionOrder,
        OperatorFlow flow,
        ProjectGlobalVariableSchema schema)
    {
        var operatorIds = executionOrder.Select(op => op.Id).ToHashSet();
        var operatorsById = executionOrder.ToDictionary(op => op.Id);
        var outgoing = executionOrder.ToDictionary(op => op.Id, _ => new HashSet<Guid>());
        var inDegree = executionOrder.ToDictionary(op => op.Id, _ => 0);

        void AddDependency(Guid sourceOperatorId, Guid targetOperatorId)
        {
            if (sourceOperatorId == targetOperatorId ||
                !operatorIds.Contains(sourceOperatorId) ||
                !operatorIds.Contains(targetOperatorId))
            {
                return;
            }

            if (outgoing[sourceOperatorId].Add(targetOperatorId))
            {
                inDegree[targetOperatorId]++;
            }
        }

        foreach (var connection in flow.Connections)
        {
            AddDependency(connection.SourceOperatorId, connection.TargetOperatorId);
        }

        foreach (var edge in ProjectGlobalVariableFlowValidator.BuildDependencyEdges(flow, schema, executionOrder))
        {
            AddDependency(edge.SourceOperatorId, edge.TargetOperatorId);
        }

        var scheduled = new HashSet<Guid>();
        var layers = new List<List<Operator>>();
        var currentLayer = executionOrder
            .Where(op => inDegree[op.Id] == 0)
            .ToList();
        if (currentLayer.Count == 0)
        {
            throw new InvalidOperationException("GV024: Project global variable bindings create an execution cycle.");
        }

        while (currentLayer.Count > 0)
        {
            layers.Add(currentLayer);
            foreach (var op in currentLayer)
            {
                scheduled.Add(op.Id);
            }

            var nextLayer = new List<Operator>();
            foreach (var op in currentLayer)
            {
                foreach (var targetOperatorId in outgoing[op.Id])
                {
                    inDegree[targetOperatorId]--;
                    if (inDegree[targetOperatorId] == 0 &&
                        !scheduled.Contains(targetOperatorId) &&
                        operatorsById.TryGetValue(targetOperatorId, out var nextOperator))
                    {
                        nextLayer.Add(nextOperator);
                    }
                }
            }

            if (nextLayer.Count == 0)
            {
                break;
            }

            currentLayer = nextLayer;
        }

        if (scheduled.Count != executionOrder.Count)
        {
            throw new InvalidOperationException("GV024: Project global variable bindings create an execution cycle.");
        }

        return layers;
    }

    // 单算子默认超时与最大超时保护（通讯算子可根据自身超时/轮询配置动态放宽至上限）。
    private const int DefaultOperatorTimeoutMs = 30000;
    private const int MaxOperatorTimeoutMs = 600000;
    private const int TimeoutBufferMs = 5000;

    private const ExecutionSideEffect WriteAuditCapabilities =
        ExecutionSideEffect.NetworkWrite | ExecutionSideEffect.FileWrite | ExecutionSideEffect.DeviceWrite;

    private int ResolveOperatorTimeoutMs(Operator op)
    {
        var resolvedType = OperatorTypeAliasResolver.Resolve(op.Type);
        var requiredMs = DefaultOperatorTimeoutMs;

        switch (resolvedType)
        {
            case OperatorType.SiemensS7Communication:
            case OperatorType.MitsubishiMcCommunication:
            case OperatorType.OmronFinsCommunication:
            {
                var pollingMode = ReadOperatorParamString(op, "PollingMode");
                if (string.Equals(pollingMode, "WaitForValue", StringComparison.OrdinalIgnoreCase))
                {
                    var pollingTimeout = ReadOperatorParamInt(op, "PollingTimeout", DefaultOperatorTimeoutMs);
                    requiredMs = Math.Max(requiredMs, pollingTimeout + TimeoutBufferMs);
                }
                else
                {
                    var timeoutMs = ReadOperatorParamInt(op, "TimeoutMs", DefaultOperatorTimeoutMs);
                    requiredMs = Math.Max(requiredMs, timeoutMs + TimeoutBufferMs);
                }
                break;
            }
            case OperatorType.HttpRequest:
            {
                var timeoutMs = ReadOperatorParamInt(op, "TimeoutMs", 10000);
                var retryCount = Math.Clamp(ReadOperatorParamInt(op, "RetryCount", 0), 0, 5);
                var retryDelayMs = Math.Clamp(ReadOperatorParamInt(op, "RetryDelayMs", 1000), 0, 10000);
                var totalBudget = (long)(timeoutMs + retryDelayMs) * (retryCount + 1) + TimeoutBufferMs;
                requiredMs = (int)Math.Clamp(Math.Max(requiredMs, totalBudget), DefaultOperatorTimeoutMs, MaxOperatorTimeoutMs);
                break;
            }
            case OperatorType.TcpCommunication:
            {
                var timeoutMs = ReadOperatorParamInt(op, "TimeoutMs", 0);
                if (timeoutMs <= 0 && _resourceProfileResolver != null)
                {
                    var profileId = ReadOperatorParamString(op, "ProfileId");
                    if (!string.IsNullOrWhiteSpace(profileId))
                    {
                        var resolution = _resourceProfileResolver.ResolveTcp(profileId);
                        if (resolution.Resolved && resolution.Resource != null && resolution.Resource.Profile.TimeoutMs > 0)
                        {
                            timeoutMs = resolution.Resource.Profile.TimeoutMs;
                        }
                    }
                }

                if (timeoutMs > 0)
                {
                    requiredMs = Math.Max(requiredMs, timeoutMs + TimeoutBufferMs);
                }
                break;
            }
            case OperatorType.SerialCommunication:
            case OperatorType.ModbusCommunication:
            {
                var timeoutMs = ReadOperatorParamInt(op, "TimeoutMs", DefaultOperatorTimeoutMs);
                requiredMs = Math.Max(requiredMs, timeoutMs + TimeoutBufferMs);
                break;
            }
        }

        return Math.Clamp(requiredMs, DefaultOperatorTimeoutMs, MaxOperatorTimeoutMs);
    }

    private static string ReadOperatorParamString(Operator op, string name)
    {
        var raw = op.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.GetValue()?.ToString()?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        var separator = raw.IndexOf('|', StringComparison.Ordinal);
        return separator >= 0 ? raw[..separator].Trim() : raw;
    }

    private static int ReadOperatorParamInt(Operator op, string name, int fallback)
    {
        var raw = op.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.GetValue();
        if (raw == null)
        {
            return fallback;
        }

        if (raw is int i)
        {
            return i;
        }

        if (raw is JsonElement element && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var jsonInt))
        {
            return jsonInt;
        }

        return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
    }

    /// <summary>
    /// 执行单个算子，并将异常、取消和超时归一化为 OperatorExecutionResult
    /// </summary>
    private async Task<OperatorExecutionResult> ExecuteOperatorInternalAsync(
        Operator op,
        IOperatorExecutor executor,
        Dictionary<string, object> inputs,
        CancellationToken cancellationToken = default)
    {
        op.MarkExecutionStarted();
        var opStopwatch = System.Diagnostics.Stopwatch.StartNew();
        var effectiveTimeoutMs = ResolveOperatorTimeoutMs(op);
        var capabilities = ExecutionSideEffectCatalog.GetCapabilities(op);
        var requiresWriteAudit = (capabilities & WriteAuditCapabilities) != ExecutionSideEffect.None;
        var runId = ExecutionAuthorityContext.Current?.RunId ?? Guid.Empty;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(effectiveTimeoutMs));
            timeoutCts.Token.ThrowIfCancellationRequested();

            if (requiresWriteAudit)
            {
                _logger.LogInformation(
                    "Side-effect write starting. RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, Capabilities={Capabilities}",
                    runId,
                    op.Id,
                    op.Type,
                    capabilities);
            }

            // 具体执行器负责核心逻辑；OperatorBase 会统一释放输入中的 ImageWrapper 引用。
            var opResult = await executor.ExecuteAsync(op, inputs, timeoutCts.Token);
            opStopwatch.Stop();

            if (cancellationToken.IsCancellationRequested)
            {
                if (requiresWriteAudit)
                {
                    _logger.LogWarning(
                        "Side-effect write canceled after invocation (outcome unknown). RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, ElapsedMs={ElapsedMs}",
                        runId,
                        op.Id,
                        op.Type,
                        opStopwatch.ElapsedMilliseconds);
                }

                return new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = false,
                    ExecutionTimeMs = opStopwatch.ElapsedMilliseconds,
                    ErrorMessage = "Operator execution was canceled."
                };
            }

            if (opResult.IsSuccess)
            {
                var inputImage = CaptureAcquisitionInputImage(op, opResult.OutputData);
                op.MarkExecutionCompleted(opStopwatch.ElapsedMilliseconds);
                _logger.LogOperatorExecution(op.Id, op.Name, opStopwatch.ElapsedMilliseconds, true);
                if (requiresWriteAudit)
                {
                    _logger.LogInformation(
                        "Side-effect write succeeded. RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, ElapsedMs={ElapsedMs}",
                        runId,
                        op.Id,
                        op.Type,
                        opStopwatch.ElapsedMilliseconds);
                }

                return new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = true,
                    ExecutionTimeMs = opStopwatch.ElapsedMilliseconds,
                    OutputData = opResult.OutputData,
                    InputImage = inputImage,
                    ShortCircuitedFlow = opResult.ShouldShortCircuitFlow
                };
            }
            else
            {
                op.MarkExecutionFailed(opResult.ErrorMessage ?? "未知错误");
                _logger.LogOperatorExecution(op.Id, op.Name, opStopwatch.ElapsedMilliseconds, false);
                _logger.LogError("算子执行失败: {OperatorName} ({OperatorId}), 错误: {ErrorMessage}",
                    SanitizeLogValue(op.Name), SanitizeLogValue(op.Id), SanitizeLogValue(opResult.ErrorMessage));
                if (requiresWriteAudit)
                {
                    _logger.LogWarning(
                        "Side-effect write failed. RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, ElapsedMs={ElapsedMs}, Error={Error}",
                        runId,
                        op.Id,
                        op.Type,
                        opStopwatch.ElapsedMilliseconds,
                        SanitizeLogValue(opResult.ErrorMessage));
                }

                return new OperatorExecutionResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = false,
                    ExecutionTimeMs = opStopwatch.ElapsedMilliseconds,
                    ErrorMessage = opResult.ErrorMessage,
                    OutputData = opResult.OutputData
                };
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            opStopwatch.Stop();
            var timeoutSeconds = Math.Max(1, effectiveTimeoutMs / 1000);
            op.MarkExecutionFailed($"Operator timed out ({timeoutSeconds}s)");
            if (requiresWriteAudit)
            {
                _logger.LogWarning(
                    "Side-effect write timed out (outcome unknown). RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, TimeoutMs={TimeoutMs}, ElapsedMs={ElapsedMs}",
                    runId,
                    op.Id,
                    op.Type,
                    effectiveTimeoutMs,
                    opStopwatch.ElapsedMilliseconds);
            }

            _logger.LogError("算子执行超时: {OperatorName} ({OperatorId}), 超时={TimeoutMs}ms",
                SanitizeLogValue(op.Name), SanitizeLogValue(op.Id), effectiveTimeoutMs);

            return new OperatorExecutionResult
            {
                OperatorId = op.Id,
                OperatorName = op.Name,
                IsSuccess = false,
                ExecutionTimeMs = opStopwatch.ElapsedMilliseconds,
                ErrorMessage = $"Operator '{op.Name}' timed out ({timeoutSeconds}s)"
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            opStopwatch.Stop();
            op.MarkExecutionFailed("Operator execution was canceled.");
            if (requiresWriteAudit)
            {
                _logger.LogWarning(
                    "Side-effect write canceled (outcome unknown). RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, ElapsedMs={ElapsedMs}",
                    runId,
                    op.Id,
                    op.Type,
                    opStopwatch.ElapsedMilliseconds);
            }

            _logger.LogWarning("算子执行被取消: {OperatorName} ({OperatorId})", SanitizeLogValue(op.Name), SanitizeLogValue(op.Id));

            return CreateCanceledOperatorResult(op, opStopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            opStopwatch.Stop();
            op.MarkExecutionFailed(ex.Message);
            if (requiresWriteAudit)
            {
                _logger.LogError(
                    ex,
                    "Side-effect write threw exception (outcome unknown). RunId={RunId}, OperatorId={OperatorId}, OperatorType={OperatorType}, ElapsedMs={ElapsedMs}",
                    runId,
                    op.Id,
                    op.Type,
                    opStopwatch.ElapsedMilliseconds);
            }

            _logger.LogError(ex, "算子执行异常: {OperatorName} ({OperatorId})", SanitizeLogValue(op.Name), SanitizeLogValue(op.Id));

            return new OperatorExecutionResult
            {
                OperatorId = op.Id,
                OperatorName = op.Name,
                IsSuccess = false,
                ExecutionTimeMs = opStopwatch.ElapsedMilliseconds,
                ErrorMessage = ex.Message
            };
        }
    }

    public async Task<OperatorExecutionResult> ExecuteOperatorAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryResolveExecutor(@operator.Type, out var executor))
        {
            return new OperatorExecutionResult
            {
                OperatorId = @operator.Id,
                OperatorName = @operator.Name,
                IsSuccess = false,
                ErrorMessage = CreateMissingExecutorMessage(@operator.Type)
            };
        }

        Dictionary<string, object> normalizedInputs;
        if (inputs == null)
        {
            normalizedInputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }
        else if (ReferenceEquals(inputs.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            normalizedInputs = inputs;
        }
        else
        {
            normalizedInputs = new Dictionary<string, object>(inputs.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in inputs)
            {
                if (!normalizedInputs.TryAdd(kvp.Key, kvp.Value))
                {
                    ReleaseInputImageWrappers(inputs);
                    return new OperatorExecutionResult
                    {
                        OperatorId = @operator.Id,
                        OperatorName = @operator.Name,
                        IsSuccess = false,
                        ErrorMessage = $"IMAGE_INPUT_KEY_CONFLICT: Ambiguous duplicate input keys (输入字典包含大小写冲突键): '{kvp.Key}'。"
                    };
                }
            }
        }

        return await ExecuteOperatorInternalAsync(
            @operator,
            executor,
            normalizedInputs,
            cancellationToken);
    }

    private static void ReleaseInputImageWrappers(Dictionary<string, object>? inputs)
    {
        if (inputs == null || inputs.Count == 0)
        {
            return;
        }

        var released = new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
        foreach (var value in inputs.Values)
        {
            if (value is ImageWrapper wrapper && released.Add(wrapper))
            {
                wrapper.Release();
            }
        }
    }

    public FlowValidationResult ValidateFlow(OperatorFlow flow)
    {
        var result = new FlowValidationResult();

        // Validate that the flow contains operators.
        if (flow.Operators.Count == 0)
        {
            result.Errors.Add("\u6d41\u7a0b\u4e2d\u6ca1\u6709\u4efb\u4f55\u7b97\u5b50");
            return result;
        }

        var hasInputOperator = false;
        var hasOutputOperator = false;

        // 验证每个算子的参数
        foreach (var op in flow.Operators)
        {
            hasInputOperator |= op.Type == OperatorType.ImageAcquisition;
            hasOutputOperator |= op.Type == OperatorType.ResultOutput;

            if (TryResolveExecutor(op.Type, out var executor))
            {
                var validation = executor.ValidateParameters(op);
                if (!validation.IsValid)
                {
                    foreach (var error in validation.Errors)
                    {
                        result.Errors.Add($"算子 '{op.Name}': {error}");
                    }
                }
            }
        }

        result.Errors.AddRange(ValidateConnectedOutputAvailability(flow));
        result.Errors.AddRange(ValidateConnectedPortTypeCompatibility(flow));

        if (!hasInputOperator)
        {
            result.Warnings.Add("流程缺少图像采集算子作为输入");
        }

        if (!hasOutputOperator)
        {
            result.Warnings.Add("流程缺少结果输出算子");
        }

        result.IsValid = result.Errors.Count == 0;
        return result;
    }

    public FlowExecutionStatus? GetExecutionStatus(Guid flowId)
    {
        return _executionStatuses.TryGetValue(flowId, out var status) ? status : null;
    }

    private bool TryResolveExecutor(OperatorType operatorType, out IOperatorExecutor executor)
    {
        if (_executors.TryGetValue(operatorType, out executor!))
        {
            return true;
        }

        var resolvedType = OperatorTypeAliasResolver.Resolve(operatorType);
        if (resolvedType != operatorType && _executors.TryGetValue(resolvedType, out executor!))
        {
            return true;
        }

        executor = null!;
        return false;
    }

    public Task CancelExecutionAsync(Guid flowId)
    {
        if (_executionCancellations.TryGetValue(flowId, out var cts))
        {
            try
            {
                cts.Cancel();
                _logger.LogInformation("Cancellation requested for flow: {FlowId}", flowId);
            }
            catch (ObjectDisposedException)
            {
                // 取消可能与正常清理并发；CTS 已释放时无需再处理。
            }
        }

        if (_executionStatuses.TryGetValue(flowId, out var status))
        {
            status.IsExecuting = false;
            status.CompletedAt = DateTime.UtcNow;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 将调试输出中的 ImageWrapper/Mat 按指定快照格式安全归一化为 byte[]，并过滤运行时上下文输入。
    /// 当 <paramref name="imageFormat"/> 为 <c>null</c> 或空白时，未解码的 <see cref="ImageWrapper"/> 直接透传原始编码字节，
    /// 已解码的 <see cref="Mat"/> 默认编码为 <c>.png</c>。
    /// </summary>
    private Dictionary<string, object> ConvertImageWrappersToBytes(
        Dictionary<string, object>? outputData,
        string? imageFormat = null,
        int maxCollectionItems = 0,
        Dictionary<object, byte[]>? encodedImageCache = null)
    {
        if (outputData == null)
            return new Dictionary<string, object>();

        var normalizedFormat = string.IsNullOrWhiteSpace(imageFormat)
            ? null
            : DebugOptions.NormalizeImageFormat(imageFormat);
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in outputData)
        {
            if (IsAmbientRuntimeInputKey(kvp.Key))
            {
                continue;
            }

            if (TryNormalizeOutputValueCore(kvp.Value, out var normalized, depth: 0, normalizedFormat, maxCollectionItems, encodedImageCache))
            {
                result[kvp.Key] = normalized!;
            }
        }
        return result;
    }

    /// <summary>
    /// 在算子失败路径上安全归一化快照，逐项隔离编码异常，确保不覆盖算子的真实 ErrorMessage。
    /// </summary>
    private Dictionary<string, object> SafeConvertImageWrappersToBytes(
        Dictionary<string, object>? outputData,
        string? imageFormat = null,
        int maxCollectionItems = 0,
        Dictionary<object, byte[]>? encodedImageCache = null)
    {
        if (outputData == null || outputData.Count == 0)
            return new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        var normalizedFormat = string.IsNullOrWhiteSpace(imageFormat)
            ? null
            : DebugOptions.NormalizeImageFormat(imageFormat);
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in outputData)
        {
            if (IsAmbientRuntimeInputKey(kvp.Key))
            {
                continue;
            }

            try
            {
                if (TryNormalizeOutputValueCore(kvp.Value, out var normalized, depth: 0, normalizedFormat, maxCollectionItems, encodedImageCache))
                {
                    result[kvp.Key] = normalized!;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "[FlowExecution] Ignored snapshot normalization error for key '{Key}' on failure path.",
                    SanitizeLogValue(kvp.Key));
            }
        }

        return result;
    }

    /// <summary>
    /// 在一次调试步骤内复用图像编码结果，构建带 4096 项上限的调试快照与完整无截断的公开 OutputData，
    /// 避免输出同时包含大图像与超大集合时重复进行 PNG/BMP 编码。
    /// </summary>
    private (Dictionary<string, object> Snapshot, Dictionary<string, object> PublicOutput) BuildDebugSnapshotAndPublicOutput(
        Dictionary<string, object>? outputData,
        string? imageFormat,
        bool safeMode)
    {
        var encodedImageCache = new Dictionary<object, byte[]>(ReferenceEqualityComparer.Instance);
        var snapshot = safeMode
            ? SafeConvertImageWrappersToBytes(outputData, imageFormat, MaxNormalizedCollectionItems, encodedImageCache)
            : ConvertImageWrappersToBytes(outputData, imageFormat, MaxNormalizedCollectionItems, encodedImageCache);

        if (outputData == null || !ContainsOversizedCollection(outputData, MaxNormalizedCollectionItems))
        {
            return (snapshot, snapshot);
        }

        var normalizedFormat = string.IsNullOrWhiteSpace(imageFormat)
            ? null
            : DebugOptions.NormalizeImageFormat(imageFormat);
        var publicOutput = new Dictionary<string, object>(snapshot.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in outputData)
        {
            if (IsAmbientRuntimeInputKey(kvp.Key))
            {
                continue;
            }

            if (!ValueContainsOversizedCollection(kvp.Value, MaxNormalizedCollectionItems, depth: 0))
            {
                if (snapshot.TryGetValue(kvp.Key, out var existing))
                {
                    publicOutput[kvp.Key] = existing;
                }
                continue;
            }

            if (safeMode)
            {
                try
                {
                    if (TryNormalizeOutputValueCore(kvp.Value, out var normalized, depth: 0, normalizedFormat, maxCollectionItems: 0, encodedImageCache))
                    {
                        publicOutput[kvp.Key] = normalized!;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "[FlowExecution] Ignored public output normalization error for key '{Key}' on failure path.",
                        SanitizeLogValue(kvp.Key));
                }
            }
            else if (TryNormalizeOutputValueCore(kvp.Value, out var normalized, depth: 0, normalizedFormat, maxCollectionItems: 0, encodedImageCache))
            {
                publicOutput[kvp.Key] = normalized!;
            }
        }

        return (snapshot, publicOutput);
    }

    private static bool ContainsOversizedCollection(Dictionary<string, object>? data, int cap)
    {
        if (data == null || cap <= 0)
        {
            return false;
        }

        foreach (var (key, val) in data)
        {
            if (IsAmbientRuntimeInputKey(key) || val == null)
            {
                continue;
            }

            if (ValueContainsOversizedCollection(val, cap, depth: 0))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ValueContainsOversizedCollection(object? value, int cap, int depth)
    {
        const int maxDepth = 8;
        if (value == null || depth > maxDepth || value is string or byte[] or ImageWrapper or Mat or PointCloud.PointCloud)
        {
            return false;
        }

        switch (value)
        {
            case CachedTypedListPayload cachedList:
                return ValueContainsOversizedCollection(cachedList.Items, cap, depth);
            case CachedTypedArrayPayload cachedArray:
                return ValueContainsOversizedCollection(cachedArray.Items, cap, depth);
            case CachedTypedDictionaryPayload cachedDict:
                return cachedDict.Entries.Any(entry => ValueContainsOversizedCollection(entry.Value, cap, depth + 1));
            case DetectionList detList:
                return detList.Detections.Count > cap;
        }

        if (value is ICollection collection and not IDictionary)
        {
            if (collection.Count > cap)
            {
                return true;
            }
        }

        if (value is IDictionary<string, object> typedDict)
        {
            foreach (var child in typedDict.Values)
            {
                if (ValueContainsOversizedCollection(child, cap, depth + 1))
                {
                    return true;
                }
            }
            return false;
        }

        if (value is IDictionary dict)
        {
            foreach (DictionaryEntry entry in dict)
            {
                if (ValueContainsOversizedCollection(entry.Value, cap, depth + 1))
                {
                    return true;
                }
            }
            return false;
        }

        if (value is IEnumerable enumerable)
        {
            var count = 0;
            foreach (var item in enumerable)
            {
                count++;
                if (count > cap || ValueContainsOversizedCollection(item, cap, depth + 1))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private byte[]? CaptureAcquisitionInputImage(
        Operator op,
        Dictionary<string, object>? outputData)
    {
        if (op.Type != OperatorType.ImageAcquisition || outputData == null)
        {
            return null;
        }

        var imageEntry = outputData.FirstOrDefault(entry =>
            string.Equals(entry.Key, "Image", StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrWhiteSpace(imageEntry.Key))
        {
            return null;
        }

        try
        {
            return TryNormalizeOutputValue(imageEntry.Value, out var normalized) &&
                   normalized is byte[] bytes &&
                   bytes.Length > 0
                ? bytes.ToArray()
                : null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[FlowExecution] Failed to snapshot acquisition image for inspection display. Operator={OperatorName} ({OperatorId})",
                SanitizeLogValue(op.Name),
                SanitizeLogValue(op.Id));
            return null;
        }
    }

    private Operator? ResolveFlowOutputOperator(
        FlowExecutionPlan plan,
        ConcurrentDictionary<Guid, Dictionary<string, object>> operatorOutputs)
    {
        foreach (var candidate in plan.ResultOutputCandidates)
        {
            if (operatorOutputs.ContainsKey(candidate.Id))
            {
                return candidate;
            }
        }

        foreach (var candidate in plan.ResultJudgmentCandidates)
        {
            if (operatorOutputs.ContainsKey(candidate.Id))
            {
                return candidate;
            }
        }

        foreach (var op in plan.ReverseExecutionOrder)
        {
            if (operatorOutputs.ContainsKey(op.Id))
            {
                return op;
            }
        }

        return null;
    }

    private static bool TryNormalizeOutputValue(
        object? value,
        out object? normalized,
        int depth = 0) =>
        TryNormalizeOutputValueCore(value, out normalized, depth, imageFormat: null, maxCollectionItems: 0, encodedImageCache: null);

    private static bool TryNormalizeOutputValueCore(
        object? value,
        out object? normalized,
        int depth,
        string? imageFormat,
        int maxCollectionItems,
        Dictionary<object, byte[]>? encodedImageCache = null)
    {
        const int maxDepth = 8;
        if (depth > maxDepth)
        {
            normalized = value?.ToString();
            return normalized != null;
        }

        switch (value)
        {
            case null:
                normalized = null;
                return true;
            case ImageWrapper wrapper:
                if (encodedImageCache != null && encodedImageCache.TryGetValue(wrapper, out var cachedWrapperBytes))
                {
                    normalized = cachedWrapperBytes;
                    return true;
                }

                var encodedWrapperBytes = imageFormat is null
                    ? wrapper.GetBytes()
                    : wrapper.GetBytes(imageFormat);
                if (encodedImageCache != null)
                {
                    encodedImageCache[wrapper] = encodedWrapperBytes;
                }
                normalized = encodedWrapperBytes;
                return true;
            case Mat mat:
                if (encodedImageCache != null && encodedImageCache.TryGetValue(mat, out var cachedMatBytes))
                {
                    normalized = cachedMatBytes;
                    return true;
                }

                var encodedMatBytes = ImageWrapper.EncodeMatForSnapshot(mat, imageFormat ?? ".png");
                if (encodedImageCache != null)
                {
                    encodedImageCache[mat] = encodedMatBytes;
                }
                normalized = encodedMatBytes;
                return true;
            case CachedEncodedImagePayload encodedPayload:
                if (encodedImageCache != null && encodedImageCache.TryGetValue(encodedPayload, out var cachedEncodedBytes))
                {
                    normalized = cachedEncodedBytes;
                    return true;
                }

                byte[] normalizedEncodedBytes;
                if (imageFormat is null)
                {
                    normalizedEncodedBytes = encodedPayload.Bytes.ToArray();
                }
                else
                {
                    using var tempWrapper = new ImageWrapper(encodedPayload.Bytes.ToArray());
                    normalizedEncodedBytes = tempWrapper.GetBytes(imageFormat);
                }

                if (encodedImageCache != null)
                {
                    encodedImageCache[encodedPayload] = normalizedEncodedBytes;
                }
                normalized = normalizedEncodedBytes;
                return true;
            case CachedRawImagePayload rawPayload:
                if (encodedImageCache != null && encodedImageCache.TryGetValue(rawPayload, out var cachedRawBytes))
                {
                    normalized = cachedRawBytes;
                    return true;
                }

                byte[] normalizedRawBytes;
                using (var tempMat = ImageWrapper.CreateMatFromContiguousBytes(
                    rawPayload.Rows,
                    rawPayload.Cols,
                    new MatType(rawPayload.MatTypeValue),
                    rawPayload.RawBytes))
                {
                    normalizedRawBytes = ImageWrapper.EncodeMatForSnapshot(tempMat, imageFormat ?? ".png");
                }

                if (encodedImageCache != null)
                {
                    encodedImageCache[rawPayload] = normalizedRawBytes;
                }
                normalized = normalizedRawBytes;
                return true;
            case CachedTypedListPayload cachedList:
                return TryNormalizeOutputValueCore(cachedList.Items, out normalized, depth, imageFormat, maxCollectionItems, encodedImageCache);
            case CachedTypedArrayPayload cachedArray:
                return TryNormalizeOutputValueCore(cachedArray.Items, out normalized, depth, imageFormat, maxCollectionItems, encodedImageCache);
            case CachedTypedDictionaryPayload cachedDict:
            {
                var dictResult = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in cachedDict.Entries)
                {
                    var key = entry.Key?.ToString();
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        continue;
                    }

                    if (TryNormalizeOutputValueCore(entry.Value, out var child, depth + 1, imageFormat, maxCollectionItems, encodedImageCache))
                    {
                        dictResult[key] = child;
                    }
                }
                normalized = dictResult;
                return true;
            }
            case byte[] bytes:
                normalized = bytes;
                return true;
            case Position position:
                normalized = new Dictionary<string, object>
                {
                    ["X"] = position.X,
                    ["Y"] = position.Y
                };
                return true;
            case Point2f point2f:
                normalized = new Dictionary<string, object>
                {
                    ["X"] = (double)point2f.X,
                    ["Y"] = (double)point2f.Y
                };
                return true;
            case Point3f point3f:
                normalized = new Dictionary<string, object>
                {
                    ["X"] = (double)point3f.X,
                    ["Y"] = (double)point3f.Y,
                    ["Z"] = (double)point3f.Z
                };
                return true;
            case Point3d point3d:
                normalized = new Dictionary<string, object>
                {
                    ["X"] = point3d.X,
                    ["Y"] = point3d.Y,
                    ["Z"] = point3d.Z
                };
                return true;
            case PointCloud.PointCloud pointCloud:
                normalized = pointCloud.IsDisposed
                    ? new Dictionary<string, object> { ["IsDisposed"] = true }
                    : new Dictionary<string, object>
                    {
                        ["Count"] = pointCloud.Count,
                        ["Width"] = pointCloud.Width,
                        ["Height"] = pointCloud.Height,
                        ["IsOrganized"] = pointCloud.IsOrganized,
                        ["HasColors"] = pointCloud.Colors != null,
                        ["HasNormals"] = pointCloud.Normals != null
                    };
                return true;
            case string or bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or DateTime or DateTimeOffset or TimeSpan or Guid:
                normalized = value;
                return true;
        }

        var type = value.GetType();
        if (type.IsEnum)
        {
            normalized = value.ToString() ?? string.Empty;
            return true;
        }

        if (value is IDictionary<string, object> typedDict)
        {
            var dictResult = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, dictValue) in typedDict)
            {
                if (TryNormalizeOutputValueCore(dictValue, out var child, depth + 1, imageFormat, maxCollectionItems, encodedImageCache))
                {
                    dictResult[key] = child;
                }
            }

            normalized = dictResult;
            return true;
        }

        if (value is IDictionary dictionary)
        {
            var dictResult = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in dictionary)
            {
                var key = entry.Key?.ToString();
                if (string.IsNullOrWhiteSpace(key))
                    continue;

                if (TryNormalizeOutputValueCore(entry.Value, out var child, depth + 1, imageFormat, maxCollectionItems, encodedImageCache))
                {
                    dictResult[key] = child;
                }
            }

            normalized = dictResult;
            return true;
        }

        if (value is IEnumerable enumerable)
        {
            var list = new List<object?>();
            foreach (var item in enumerable)
            {
                if (maxCollectionItems > 0 && list.Count >= maxCollectionItems)
                {
                    break;
                }

                if (TryNormalizeOutputValueCore(item, out var child, depth + 1, imageFormat, maxCollectionItems, encodedImageCache))
                {
                    list.Add(child);
                }
            }

            normalized = list;
            return true;
        }

        if (value is DetectionList detectionList &&
            maxCollectionItems > 0 &&
            detectionList.Detections.Count > maxCollectionItems)
        {
            var cappedList = new DetectionList(detectionList.Detections.Take(maxCollectionItems));
            if (TrySerializeJsonValue(cappedList, out var cappedElement))
            {
                normalized = cappedElement;
                return true;
            }
        }

        if (TrySerializeJsonValue(value, out var jsonElement))
        {
            normalized = jsonElement;
            return true;
        }

        normalized = value.ToString();
        return normalized != null;
    }

    private static bool TrySerializeJsonValue(object value, out JsonElement jsonElement)
    {
        try
        {
            jsonElement = JsonSerializer.SerializeToElement(value, value.GetType());
            return true;
        }
        catch
        {
            jsonElement = default;
            return false;
        }
    }

    private static void ReleaseRemainingImageWrappers(
        IEnumerable<KeyValuePair<Guid, Dictionary<string, object>>> operatorOutputs,
        Dictionary<string, object>? externalInputData = null)
    {
        var wrappers = new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
        var pointClouds = new HashSet<PointCloud.PointCloud>(ReferenceEqualityComparer.Instance);
        var externalPointClouds = new HashSet<PointCloud.PointCloud>(ReferenceEqualityComparer.Instance);

        if (externalInputData != null)
        {
            foreach (var extVal in externalInputData.Values)
            {
                CollectFlowResources(extVal, null, externalPointClouds);
            }
        }

        foreach (var (_, outputData) in operatorOutputs)
        {
            foreach (var value in outputData.Values)
            {
                CollectFlowResources(value, wrappers, pointClouds);
            }
        }

        foreach (var wrapper in wrappers.OrderByDescending(w => w.SharedViewDepth))
        {
            while (wrapper.RefCount > 0)
            {
                try
                {
                    wrapper.Release();
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }
            }
        }

        foreach (var cloud in pointClouds)
        {
            if (!externalPointClouds.Contains(cloud))
            {
                cloud.Dispose();
            }
        }
    }

    private static void CollectFlowResources(
        object? value,
        HashSet<ImageWrapper>? wrappers,
        HashSet<PointCloud.PointCloud>? pointClouds,
        int depth = 0)
    {
        const int maxDepth = 8;
        if (value == null || depth > maxDepth)
        {
            return;
        }

        if (value is ImageWrapper wrapper)
        {
            wrappers?.Add(wrapper);
            return;
        }

        if (value is PointCloud.PointCloud cloud)
        {
            pointClouds?.Add(cloud);
            return;
        }

        if (value is string or byte[] or Mat)
        {
            return;
        }

        if (value is IDictionary<string, object> typedDict)
        {
            foreach (var child in typedDict.Values)
            {
                CollectFlowResources(child, wrappers, pointClouds, depth + 1);
            }
            return;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                CollectFlowResources(entry.Value, wrappers, pointClouds, depth + 1);
            }
            return;
        }

        if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable)
            {
                CollectFlowResources(item, wrappers, pointClouds, depth + 1);
            }
        }
    }

    #region Sprint 1 Task 1.1: 扇出预分析与引用计数管理

    /// <summary>
    /// 分析每个输出端口连接到多少个下游算子。
    /// 用于决定 ImageWrapper 的引用计数初始值。
    /// </summary>
    private static Dictionary<(Guid OperatorId, Guid PortId), int> AnalyzeFanOutDegrees(
        IReadOnlyCollection<OperatorConnection> connections)
    {
        var targetsBySourcePort = new Dictionary<(Guid OperatorId, Guid PortId), HashSet<Guid>>();
        foreach (var conn in connections)
        {
            var key = (conn.SourceOperatorId, conn.SourcePortId);
            if (!targetsBySourcePort.TryGetValue(key, out var targets))
            {
                targets = new HashSet<Guid>();
                targetsBySourcePort[key] = targets;
            }

            // One downstream operator executes once even if multiple input ports are wired
            // to the same source output port, so fan-out should be counted by unique consumers.
            targets.Add(conn.TargetOperatorId);
        }

        return targetsBySourcePort.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Count);
    }

    /// <summary>
    /// 根据扇出度为输出 ImageWrapper 增加引用计数。
    /// 每个下游消费者都会在算子生命周期结束时释放自己的引用。
    /// </summary>
    private void ApplyFanOutRefCounts(
        Operator op,
        Dictionary<string, object> outputs,
        IReadOnlyDictionary<(Guid OperatorId, Guid PortId), int> fanOutDegrees,
        FlowTopologyIndex topology)
    {
        foreach (var (portName, value) in outputs)
        {
            if (value is not ImageWrapper img)
                continue;

            // 尝试通过名称查找端口 ID，以匹配扇出度分析使用的 Key
            var port = topology.GetOutputPortByName(op.Id, portName);
            if (port == null && op.OutputPorts.Count == 1 && IsStandardImageOutputKey(portName))
            {
                port = op.OutputPorts[0];
            }

            int actualFanOut = port != null
                ? fanOutDegrees.GetValueOrDefault((op.Id, port.Id), 0)
                : 0;
            int fanOut = actualFanOut > 0 ? actualFanOut : 1;

            // 输出初始引用已为 1，只为额外消费者补 AddRef；
            // ResultOutput / ResultJudgment 存在下游消费者时，再保留 1 份给流程最终输出归一化，并在 finally 统一释放。
            bool reserveForFlowOutput = actualFanOut > 0 &&
                op.Type is OperatorType.ResultOutput or OperatorType.ResultJudgment;
            int extraRefs = (fanOut - 1) + (reserveForFlowOutput ? 1 : 0);
            for (int i = 0; i < extraRefs; i++)
            {
                img.AddRef();
            }

            _logger.LogDebug("[FlowExecution] Set ref count: Operator={OperatorName}, Port={PortName}, FanOut={FanOut}, RefCount={RefCount}",
                SanitizeLogValue(op.Name), SanitizeLogValue(portName), fanOut, img.RefCount);
        }
    }

    private void ApplyInitialInputRefCounts(
        Dictionary<string, object> inputData,
        IReadOnlyCollection<Operator> executionOrder,
        FlowInputPreparationIndex inputPreparationIndex)
    {
        var consumerCount = CountInitialInputConsumers(executionOrder, inputPreparationIndex);
        if (consumerCount <= 1)
        {
            return;
        }

        var wrappers = new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
        foreach (var value in inputData.Values)
        {
            if (value is ImageWrapper wrapper)
            {
                wrappers.Add(wrapper);
            }
        }

        foreach (var wrapper in wrappers)
        {
            for (var i = 1; i < consumerCount; i++)
            {
                wrapper.AddRef();
            }
        }
    }

    private int CountInitialInputConsumers(
        IReadOnlyCollection<Operator> executionOrder,
        FlowInputPreparationIndex inputPreparationIndex)
    {
        var count = 0;
        foreach (var op in executionOrder)
        {
            if (!op.IsEnabled)
            {
                continue;
            }

            if (inputPreparationIndex.GetIncomingConnections(op.Id).Count != 0)
            {
                continue;
            }

            if (TryResolveExecutor(op.Type, out var executor) && executor is OperatorBase)
            {
                count++;
            }
        }

        return count;
    }

    #endregion

    private Dictionary<string, object> PrepareOperatorInputs(
        OperatorFlow flow,
        Operator op,
        IDictionary<Guid, Dictionary<string, object>> operatorOutputs,
        FlowInputPreparationIndex? inputPreparationIndex = null)
    {
        return PrepareOperatorInputs(flow, op, operatorOutputs, inputPreparationIndex, operatorInitialInputs: null);
    }

    private Dictionary<string, object> PrepareOperatorInputs(
        OperatorFlow flow,
        Operator op,
        IDictionary<Guid, Dictionary<string, object>> operatorOutputs,
        FlowInputPreparationIndex? inputPreparationIndex,
        IReadOnlyDictionary<Guid, Dictionary<string, object>>? operatorInitialInputs)
    {
        var inputs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        inputPreparationIndex ??= BuildFlowInputPreparationIndex(flow);

        // 先注入算子参数作为基础输入，连接输入随后按端口映射补充或覆盖对应字段。
        foreach (var param in op.Parameters)
        {
            if (param.Value != null)
            {
                inputs[param.Name] = param.Value;
            }
        }

        // 再按拓扑连接收集上游输出。
        var incomingConnections = inputPreparationIndex.GetIncomingConnections(op.Id);
        Dictionary<string, object>? perOperatorInitial = null;
        if (operatorInitialInputs != null)
        {
            operatorInitialInputs.TryGetValue(op.Id, out perOperatorInitial);
        }

        // 如果没有输入连接，优先使用按节点指定的独立初始输入，再回退全局初始输入 (Guid.Empty)
        if (incomingConnections.Count == 0)
        {
            if (perOperatorInitial != null)
            {
                foreach (var kvp in perOperatorInitial)
                {
                    if (!inputs.ContainsKey(kvp.Key))
                    {
                        inputs[kvp.Key] = kvp.Value;
                    }
                }
            }

            if (operatorOutputs.TryGetValue(Guid.Empty, out var initialInputs))
            {
                foreach (var kvp in initialInputs)
                {
                    // Use case-insensitive key matching to avoid "image" vs "Image" mismatches.
                    if (!inputs.ContainsKey(kvp.Key))
                    {
                        inputs[kvp.Key] = kvp.Value;
                    }
                }
            }
        }
        else
        {
            foreach (var connection in incomingConnections)
            {
                var sourceOperator = inputPreparationIndex.GetSourceOperator(connection.SourceOperatorId);
                var sourcePort = sourceOperator != null
                    ? inputPreparationIndex.GetSourcePort(connection.SourceOperatorId, connection.SourcePortId)
                    : null;
                var targetPort = inputPreparationIndex.GetTargetPort(op.Id, connection.TargetPortId);

                if (sourcePort != null && targetPort != null)
                {
                    ValidateConnectedPortStaticCompatibility(sourceOperator, sourcePort, op, targetPort);
                }

                if (operatorOutputs.TryGetValue(connection.SourceOperatorId, out var sourceOutputs))
                {
                    // 按源算子类型选择条件分支特殊处理或普通端口映射。
                    if (sourceOperator?.Type == OperatorType.ConditionalBranch)
                    {
                        // 条件分支只向被激活的输出端口传播数据。
                        if (sourcePort != null)
                        {
                            var portName = sourcePort.Name;
                            var hasPort = sourceOutputs.TryGetValue(portName, out var portData);
                            var isActiveBranch =
                                (string.Equals(portName, "True", StringComparison.OrdinalIgnoreCase) &&
                                 sourceOutputs.TryGetValue("Result", out var trueResult) &&
                                 trueResult is bool tb &&
                                 tb) ||
                                (string.Equals(portName, "False", StringComparison.OrdinalIgnoreCase) &&
                                 sourceOutputs.TryGetValue("Result", out var falseResult) &&
                                 falseResult is bool fb &&
                                 !fb);
                            // Forward source output data when the source port produced a non-null value,
                            // or when this True/False branch is explicitly active with a null Value (e.g. IsEmpty/IsNotEmpty).
                            if (hasPort && (portData != null || isActiveBranch))
                            {
                                if (targetPort != null)
                                {
                                    if (portData != null)
                                    {
                                        ValidateConnectedPortRuntimeValue(sourceOperator, sourcePort, op, targetPort, portData);
                                    }

                                    inputs[targetPort.Name] = portData!;
                                }

                                if (!inputs.ContainsKey(portName))
                                {
                                    inputs[portName] = portData!;
                                }
                                // 保留条件判断详情，兼容读取这些字段的下游算子。
                                if (sourceOutputs.TryGetValue("Result", out var result))
                                    inputs["ConditionResult"] = result;
                                if (sourceOutputs.TryGetValue("Condition", out var condition))
                                    inputs["Condition"] = condition;
                                if (sourceOutputs.TryGetValue("ActualValue", out var actualValue))
                                    inputs["ActualValue"] = actualValue;
                            }
                            // 未命中的分支不注入数据，避免下游误以为有有效输入。
                        }
                    }
                    else
                    {
                        // 普通算子只使用端口元数据做精确映射和受控的单输出图像别名。
                        if (sourceOperator != null && sourcePort != null && targetPort != null)
                        {
                            // 【Bug 4 修复】基于端口名称的精确映射
                            // 按源端口解析实际输出数据，兼容 Image/Output/端口名等历史键。
                            if (TryResolveConnectedSourceOutputData(sourceOutputs, sourceOperator, sourcePort, out var data) && data != null)
                            {
                                ValidateConnectedPortRuntimeValue(sourceOperator, sourcePort, op, targetPort, data);
                                // 按目标端口名写入，避免源/目标端口名不一致时丢输入。
                                // 例如：源输出 "Image" -> 目标输入 "Background"
                                inputs[targetPort.Name] = data;
                                PropagateSpatialContextForConnection(sourceOutputs, connection, sourceOperator, sourcePort, targetPort, inputs);
                            }
                        }

                        // A connection transports only its declared source port value. Historical
                        // compatibility is limited to aliases handled by TryResolveConnectedSourceOutputData.
                    }
                }
            }

            // 对已部分连线的多端口节点，允许按节点初始输入补齐尚未由连线填充的端口
            if (perOperatorInitial != null)
            {
                foreach (var kvp in perOperatorInitial)
                {
                    if (!inputs.ContainsKey(kvp.Key))
                    {
                        inputs[kvp.Key] = kvp.Value;
                    }
                }
            }
        }

        PropagateAmbientRuntimeInputs(operatorOutputs, inputs);

        return inputs;
    }

    private static void PropagateAmbientRuntimeInputs(
        IDictionary<Guid, Dictionary<string, object>> operatorOutputs,
        Dictionary<string, object> inputs)
    {
        if (!operatorOutputs.TryGetValue(Guid.Empty, out var initialInputs) ||
            !initialInputs.TryGetValue(RuntimeAssetInputKeys.RuntimeAssetContext, out var assetContext) ||
            inputs.ContainsKey(RuntimeAssetInputKeys.RuntimeAssetContext))
        {
            return;
        }

        inputs[RuntimeAssetInputKeys.RuntimeAssetContext] = assetContext;
    }

    private static bool IsAmbientRuntimeInputKey(string key) =>
        key.Equals(RuntimeAssetInputKeys.RuntimeAssetContext, StringComparison.OrdinalIgnoreCase);

    private void PropagateSpatialContextForConnection(
        IReadOnlyDictionary<string, object> sourceOutputs,
        OperatorConnection connection,
        Operator? sourceOperator,
        Port sourcePort,
        Port targetPort,
        Dictionary<string, object> inputs)
    {
        if (!RequiresSpatialContextBinding(targetPort))
        {
            return;
        }

        var sourceName = sourceOperator?.Name ?? connection.SourceOperatorId.ToString();
        var outcome = ResolveSpatialContextForConnection(sourceOutputs, connection, sourceOperator, sourcePort, sourceName, targetPort.Name);
        switch (outcome.Status)
        {
            case SpatialContextResolverStatus.Absent:
                return;
            case SpatialContextResolverStatus.Matched:
                inputs[GetSpatialContextInputKey(targetPort.Name)] = outcome.Context!;
                return;
            case SpatialContextResolverStatus.InvalidBinding:
            case SpatialContextResolverStatus.AmbiguousBinding:
            case SpatialContextResolverStatus.Malformed:
                throw new OperatorInputPreparationException(outcome.ErrorCode!, outcome.Message);
            default:
                throw new OperatorInputPreparationException(
                    "SPATIAL_CONTEXT_BINDING_INVALID",
                    "SpatialContext binding resolver returned an unsupported outcome.");
        }
    }

    private static bool RequiresSpatialContextBinding(Port targetPort) =>
        targetPort.DataType is PortDataType.Image or PortDataType.PointList;

    private static SpatialContextResolverOutcome ResolveSpatialContextForConnection(
        IReadOnlyDictionary<string, object> sourceOutputs,
        OperatorConnection connection,
        Operator? sourceOperator,
        Port sourcePort,
        string sourceName,
        string targetPortName)
    {
        var candidates = CollectSpatialContextCandidatesForConnection(
            sourceOutputs,
            connection,
            sourceOperator,
            sourcePort,
            out var malformedKey,
            out var invalidBindingKey);
        if (malformedKey != null)
        {
            return SpatialContextResolverOutcome.Fail(
                SpatialContextResolverStatus.Malformed,
                "SPATIAL_CONTEXT_MALFORMED",
                $"Malformed SpatialContext sidecar '{malformedKey}' from {sourceName}.{sourcePort.Name} cannot be bound to target input {targetPortName}.");
        }

        if (invalidBindingKey != null)
        {
            return SpatialContextResolverOutcome.Fail(
                SpatialContextResolverStatus.InvalidBinding,
                "SPATIAL_CONTEXT_BINDING_INVALID",
                $"SpatialContext sidecar '{invalidBindingKey}' binding does not match source {sourceName}.{sourcePort.Name} for target input {targetPortName}.");
        }

        if (candidates.Count == 0)
        {
            return SpatialContextResolverOutcome.Absent;
        }

        var matching = candidates
            .OrderBy(candidate => candidate.Key, StringComparer.Ordinal)
            .ToList();

        return matching.Count switch
        {
            1 => SpatialContextResolverOutcome.Matched(matching[0].Context),
            0 => SpatialContextResolverOutcome.Fail(
                SpatialContextResolverStatus.InvalidBinding,
                "SPATIAL_CONTEXT_BINDING_INVALID",
                $"SpatialContext sidecar was present on source {sourceName}.{sourcePort.Name} but none matched SourceOperatorId/OutputPortId for target input {targetPortName}."),
            _ => SpatialContextResolverOutcome.Fail(
                SpatialContextResolverStatus.AmbiguousBinding,
                "SPATIAL_CONTEXT_BINDING_AMBIGUOUS",
                $"Multiple SpatialContext sidecars matched source {sourceName}.{sourcePort.Name} for target input {targetPortName}.")
        };
    }

    private static List<SpatialContextCandidate> CollectSpatialContextCandidatesForConnection(
        IReadOnlyDictionary<string, object> outputs,
        OperatorConnection connection,
        Operator? sourceOperator,
        Port sourcePort,
        out string? malformedKey,
        out string? invalidBindingKey)
    {
        malformedKey = null;
        invalidBindingKey = null;
        var candidates = new List<SpatialContextCandidate>();
        foreach (var pair in outputs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (!IsSpatialContextFallbackValue(pair.Key, pair.Value))
            {
                continue;
            }

            var keyCompanionOutputName = GetSpatialContextCompanionOutputName(pair.Key, sourceOperator);
            var keyAssociatesCurrentPort = OutputNameMatches(keyCompanionOutputName, sourcePort.Name);

            if (TryReadSpatialContextSidecar(pair.Value, out var context))
            {
                var bindingAssociation = GetSpatialContextBindingAssociation(context.Binding, connection, sourcePort);
                var bindingAssociatesCurrentPort = bindingAssociation == SpatialContextPortAssociation.Current;
                if (!keyAssociatesCurrentPort && !bindingAssociatesCurrentPort)
                {
                    continue;
                }

                if (IsSpatialContextBindingInvalidForCurrentConnection(
                    context.Binding,
                    bindingAssociation,
                    keyCompanionOutputName,
                    keyAssociatesCurrentPort,
                    connection))
                {
                    invalidBindingKey = pair.Key;
                    return candidates;
                }

                candidates.Add(new SpatialContextCandidate(pair.Key, context));
                continue;
            }

            if (keyAssociatesCurrentPort)
            {
                malformedKey = pair.Key;
                return candidates;
            }
        }

        return candidates;
    }

    private static SpatialContextPortAssociation GetSpatialContextBindingAssociation(
        SpatialContextBindingV1 binding,
        OperatorConnection connection,
        Port sourcePort)
    {
        if (!binding.HasFlowOutputBinding)
        {
            return SpatialContextPortAssociation.None;
        }

        if (binding.SourceOperatorId.HasValue &&
            binding.SourceOperatorId.Value != connection.SourceOperatorId)
        {
            return SpatialContextPortAssociation.Other;
        }

        if (binding.OutputPortId.HasValue)
        {
            return binding.OutputPortId.Value == connection.SourcePortId
                ? SpatialContextPortAssociation.Current
                : SpatialContextPortAssociation.Other;
        }

        if (!string.IsNullOrWhiteSpace(binding.OutputName))
        {
            return binding.OutputName.Equals(sourcePort.Name, StringComparison.OrdinalIgnoreCase)
                ? SpatialContextPortAssociation.Current
                : SpatialContextPortAssociation.Other;
        }

        return SpatialContextPortAssociation.None;
    }

    private static bool IsSpatialContextBindingInvalidForCurrentConnection(
        SpatialContextBindingV1 binding,
        SpatialContextPortAssociation bindingAssociation,
        string? keyCompanionOutputName,
        bool keyAssociatesCurrentPort,
        OperatorConnection connection)
    {
        if (!binding.HasFlowOutputBinding)
        {
            return false;
        }

        if (binding.SourceOperatorId.HasValue &&
            binding.SourceOperatorId.Value != connection.SourceOperatorId)
        {
            return keyAssociatesCurrentPort;
        }

        var hasOutputSpecificBinding =
            binding.OutputPortId.HasValue ||
            !string.IsNullOrWhiteSpace(binding.OutputName);
        if (!hasOutputSpecificBinding)
        {
            return false;
        }

        if (bindingAssociation == SpatialContextPortAssociation.Current)
        {
            return keyCompanionOutputName != null && !keyAssociatesCurrentPort;
        }

        return keyAssociatesCurrentPort;
    }

    private static string? GetSpatialContextCompanionOutputName(string key, Operator? sourceOperator)
    {
        string? candidate = null;
        if (key.Equals(RoiManagerOperator.SpatialContextOutputKey, StringComparison.OrdinalIgnoreCase))
        {
            candidate = "Image";
        }
        else if (key.EndsWith(RoiManagerOperator.SpatialContextOutputKey, StringComparison.OrdinalIgnoreCase))
        {
            var prefix = key[..^RoiManagerOperator.SpatialContextOutputKey.Length];
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                candidate = prefix;
            }
        }

        if (candidate == null)
        {
            return null;
        }

        if (sourceOperator == null)
        {
            return candidate;
        }

        return sourceOperator.OutputPorts.Any(port => port.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase))
            ? candidate
            : null;
    }

    private static bool OutputNameMatches(string? left, string right) =>
        !string.IsNullOrWhiteSpace(left) &&
        left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static bool TryReadSpatialContextSidecar(object? raw, out SpatialContextV1 context)
    {
        context = SpatialContextV1.DefaultImageFull();
        switch (raw)
        {
            case SpatialContextV1 typed:
                context = typed;
                return true;
            case JsonElement element:
                try
                {
                    var parsed = element.Deserialize<SpatialContextV1>(SpatialJsonOptions);
                    if (parsed != null)
                    {
                        context = parsed;
                        return true;
                    }
                }
                catch
                {
                    return false;
                }

                return false;
            case string text when !string.IsNullOrWhiteSpace(text):
                try
                {
                    var parsed = JsonSerializer.Deserialize<SpatialContextV1>(text, SpatialJsonOptions);
                    if (parsed != null)
                    {
                        context = parsed;
                        return true;
                    }
                }
                catch
                {
                    return false;
                }

                return false;
            default:
                return false;
        }
    }

    public static string GetSpatialContextInputKey(string targetInputPortName) =>
        string.IsNullOrWhiteSpace(targetInputPortName)
            ? RoiManagerOperator.SpatialContextOutputKey
            : $"{targetInputPortName.Trim()}SpatialContext";

    private static bool TryResolveConnectedSourceOutputData(
        IReadOnlyDictionary<string, object> sourceOutputs,
        Operator? sourceOperator,
        Port sourcePort,
        out object? data)
    {
        if (sourceOutputs.TryGetValue(sourcePort.Name, out data))
        {
            return true;
        }

        if (sourceOperator?.OutputPorts.Count == 1)
        {
            foreach (var key in new[] { "Image", "Mask", "Edges" })
            {
                if (sourceOutputs.TryGetValue(key, out data))
                {
                    return true;
                }
            }
        }

        data = null;
        return false;
    }

    private static void ValidateConnectedPortStaticCompatibility(
        Operator? sourceOperator,
        Port sourcePort,
        Operator targetOperator,
        Port targetPort)
    {
        if (PortDataTypeCompatibility.AreCompatible(sourcePort.DataType, targetPort.DataType))
        {
            return;
        }

        var sourceName = sourceOperator?.Name ?? "Unknown";
        throw new OperatorInputPreparationException(
            "PORT_TYPE_MISMATCH",
            $"算子 '{sourceName}' 输出端口 '{sourcePort.Name}' ({sourcePort.DataType}) 与算子 '{targetOperator.Name}' 输入端口 '{targetPort.Name}' ({targetPort.DataType}) 静态类型不兼容。" +
            PortDataTypeCompatibility.BuildMismatchMessage(sourcePort.DataType, targetPort.DataType));
    }

    private static void ValidateConnectedPortRuntimeValue(
        Operator? sourceOperator,
        Port sourcePort,
        Operator targetOperator,
        Port targetPort,
        object data)
    {
        if (sourcePort.DataType != PortDataType.Any ||
            targetPort.DataType is PortDataType.Any or PortDataType.String)
        {
            return;
        }

        if (PortRuntimeValueValidator.IsRuntimeValueCompatible(targetPort.DataType, data, out var mismatchReason))
        {
            return;
        }

        var sourceName = sourceOperator?.Name ?? "Unknown";
        throw new OperatorInputPreparationException(
            "PORT_RUNTIME_TYPE_MISMATCH",
            $"算子 '{sourceName}' 通用输出端口 '{sourcePort.Name}' (Any) 传输的运行时值无法绑定到算子 '{targetOperator.Name}' 输入端口 '{targetPort.Name}' ({targetPort.DataType})。{mismatchReason}");
    }

    private static List<string> ValidateConnectedPortTypeCompatibility(OperatorFlow flow)
    {
        var errors = new List<string>();
        foreach (var connection in flow.Connections)
        {
            var sourceOperator = flow.Operators.FirstOrDefault(op => op.Id == connection.SourceOperatorId);
            var targetOperator = flow.Operators.FirstOrDefault(op => op.Id == connection.TargetOperatorId);
            var sourcePort = sourceOperator?.OutputPorts.FirstOrDefault(port => port.Id == connection.SourcePortId);
            var targetPort = targetOperator?.InputPorts.FirstOrDefault(port => port.Id == connection.TargetPortId);
            if (sourceOperator == null || targetOperator == null || sourcePort == null || targetPort == null)
            {
                continue;
            }

            if (!PortDataTypeCompatibility.AreCompatible(sourcePort.DataType, targetPort.DataType))
            {
                errors.Add(
                    $"PORT_TYPE_MISMATCH: 算子 '{sourceOperator.Name}' 输出端口 '{sourcePort.Name}' ({sourcePort.DataType}) " +
                    $"与算子 '{targetOperator.Name}' 输入端口 '{targetPort.Name}' ({targetPort.DataType}) 类型不兼容。" +
                    PortDataTypeCompatibility.BuildMismatchMessage(sourcePort.DataType, targetPort.DataType));
            }
        }

        return errors;
    }

    private static List<string> ValidateConnectedOutputAvailability(OperatorFlow flow)
    {
        var errors = new List<string>();
        foreach (var connection in flow.Connections)
        {
            var sourceOperator = flow.Operators.FirstOrDefault(op => op.Id == connection.SourceOperatorId);
            var sourcePort = sourceOperator?.OutputPorts.FirstOrDefault(port => port.Id == connection.SourcePortId);
            if (sourceOperator == null || sourcePort == null)
            {
                continue;
            }

            var metadata = ConstraintMetadataFactory.Value.GetMetadata(sourceOperator.Type);
            if (metadata == null || metadata.OutputAvailabilityRules.Count == 0)
            {
                continue;
            }

            var values = sourceOperator.Parameters
                .GroupBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Value,
                    StringComparer.OrdinalIgnoreCase);
            var explicitNames = values.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outputState = OperatorOutputAvailabilityEvaluator
                .ResolveStates(metadata, values, explicitNames)
                .FirstOrDefault(state => state.Output.Equals(sourcePort.Name, StringComparison.OrdinalIgnoreCase));
            if (outputState?.IsAvailable != false)
            {
                continue;
            }

            errors.Add(
                $"STRUCT_006: Operator '{sourceOperator.Name}' output '{sourcePort.Name}' is unavailable " +
                "for the current parameter mode.");
        }

        return errors;
    }

    private static bool IsSpatialContextFallbackValue(string key, object? value) =>
        key.Contains("SpatialContext", StringComparison.OrdinalIgnoreCase) ||
        value is SpatialContextV1 ||
        value is JsonElement element && LooksLikeSpatialContextJson(element) ||
        value is string text && LooksLikeSpatialContextJson(text);

    private static bool LooksLikeSpatialContextJson(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object &&
        (element.TryGetProperty("currentFrame", out _) ||
         element.TryGetProperty("CurrentFrame", out _)) &&
        (element.TryGetProperty("transforms", out _) ||
         element.TryGetProperty("Transforms", out _));

    private static bool LooksLikeSpatialContextJson(string text)
    {
        var trimmed = text.TrimStart();
        return trimmed.StartsWith("{", StringComparison.Ordinal) &&
            (trimmed.Contains("\"currentFrame\"", StringComparison.OrdinalIgnoreCase) ||
             trimmed.Contains("\"CurrentFrame\"", StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns true for well-known output keys produced by OperatorBase.CreateImageOutput
    /// and other standard operator output methods.
    /// </summary>
    private static bool IsStandardImageOutputKey(string key)
    {
        return string.Equals(key, "Image", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Edges", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Mask", StringComparison.OrdinalIgnoreCase);
    }

    #region 调试功能实现

    /// <summary>
    /// 在项目变量上下文中执行调试流程，成功完整运行后提交正式变量写入
    /// </summary>
    public async Task<FlowDebugExecutionResult> ExecuteFlowDebugAsync(
        OperatorFlow flow,
        DebugOptions options,
        Dictionary<string, object>? inputData,
        ProjectVariableExecutionContext projectVariables,
        CancellationToken cancellationToken = default)
    {
        var authoritativeSession = projectVariables.Session;
        var requiresAuthoritativeCommit = ProjectGlobalVariableFlowValidator.HasProjectVariableWriteCapability(
            flow,
            authoritativeSession.Schema);
        if (!projectVariables.IsPreview &&
            requiresAuthoritativeCommit &&
            projectVariables.CommitHandler == null)
        {
            return new FlowDebugExecutionResult
            {
                DebugSessionId = options.DebugSessionId,
                IsSuccess = false,
                ErrorMessage = "GV040: project global variable formal writes require a persistence-capable commit handler before execution."
            };
        }

        var expectedVersions = authoritativeSession.GetSnapshots()
            .ToDictionary(snapshot => snapshot.VariableId, snapshot => snapshot.Version);
        using var workingSession = authoritativeSession.CreateSnapshotClone();
        var effectiveContext = new ProjectVariableExecutionContext(
            workingSession,
            projectVariables.BindingIndex,
            projectVariables.RunId,
            projectVariables.IsPreview);

        using var scope = _projectVariableContextAccessor.BeginScope(effectiveContext);
        var result = await ExecuteFlowDebugAsync(flow, options, inputData, cancellationToken);
        if (!projectVariables.IsPreview &&
            requiresAuthoritativeCommit &&
            result.IsSuccess &&
            !result.WasShortCircuited &&
            !result.BreakpointHit &&
            !result.PausedOperatorId.HasValue)
        {
            var commitResult = CommitProjectVariableChanges(projectVariables, authoritativeSession, workingSession, expectedVersions);
            if (!commitResult.Succeeded)
            {
                result.IsSuccess = false;
                result.ErrorMessage = commitResult.Error;
            }
        }

        return result;
    }

    public async Task<FlowDebugExecutionResult> ExecuteFlowDebugAsync(
        OperatorFlow flow,
        DebugOptions options,
        Dictionary<string, object>? inputData = null,
        CancellationToken cancellationToken = default)
    {
        var sideEffectViolations = ExecutionSideEffectPolicy.For(ExecutionRunMode.Debug).Validate(flow);
        if (sideEffectViolations.Count > 0)
        {
            return new FlowDebugExecutionResult
            {
                DebugSessionId = options.DebugSessionId,
                IsSuccess = false,
                ErrorMessage = $"SIDE_EFFECT_POLICY_BLOCKED: {string.Join("; ", sideEffectViolations.Select(violation => violation.Message))}",
                OperatorResults = sideEffectViolations.Select(violation => new OperatorExecutionResult
                {
                    OperatorId = violation.OperatorId,
                    OperatorName = violation.OperatorName,
                    IsSuccess = false,
                    ErrorMessage = $"{violation.Code}: {violation.Message}"
                }).ToList()
            };
        }

        var unavailableOutputErrors = ValidateConnectedOutputAvailability(flow);
        if (unavailableOutputErrors.Count > 0)
        {
            return new FlowDebugExecutionResult
            {
                DebugSessionId = options.DebugSessionId,
                IsSuccess = false,
                ErrorMessage = string.Join("; ", unavailableOutputErrors)
            };
        }

        var result = new FlowDebugExecutionResult
        {
            DebugSessionId = options.DebugSessionId
        };

        // Agent V2 沙盒草稿（SandboxDraft）必须在隔离的 VariableContextScope 中运行，严禁篡改全局产线 CycleCount 与运行态变量；
        // 同一 DebugSessionId 跨通讯波次时恢复并持久化本次沙盒隔离变量快照，在 ClearDebugCacheAsync 时释放。
        var isSandboxDraft = ExecutionAuthorityContext.Current?.Source == ExecutionSnapshotSource.SandboxDraft;
        using var variableScope = isSandboxDraft
            ? _variableContext.BeginScope(new VariableContextScope(
                flow.Id,
                _projectVariableContextAccessor.Current?.RunId ?? options.DebugSessionId,
                "sandbox-debug-flow-run",
                SessionId: options.DebugSessionId))
            : null;
        if (isSandboxDraft && _sandboxSessionVariables.TryGetValue(options.DebugSessionId, out var priorSandboxState))
        {
            RestoreSandboxVariableState(priorSandboxState);
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        ConcurrentDictionary<Guid, Dictionary<string, object>>? operatorOutputs = null;
        var replayedBareMats = new List<Mat>();

        // 保存调试选项
        _debugOptions[options.DebugSessionId] = options;
        TouchDebugSession(options.DebugSessionId);

        // 创建链接的 CancellationTokenSource
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _executionCancellations[flow.Id] = cts;

        try
        {
            // 获取执行顺序（拓扑排序）
            var plan = GetFlowExecutionPlan(flow);
            var executionOrder = CreateProjectVariableExecutionOrder(plan, _projectVariableContextAccessor.Current);
            var inputPreparationIndex = plan.CreateInputPreparationIndex();

            // 初始化执行状态
            var status = new FlowExecutionStatus
            {
                FlowId = flow.Id,
                IsExecuting = true,
                StartTime = DateTime.UtcNow,
                ProgressPercentage = 0
            };
            _executionStatuses[flow.Id] = status;

            // 存储每个算子的输出
            operatorOutputs = new ConcurrentDictionary<Guid, Dictionary<string, object>>();

            // 设置初始输入数据
            if (inputData != null)
            {
                ApplyInitialInputRefCounts(inputData, executionOrder, inputPreparationIndex);
                operatorOutputs[Guid.Empty] = inputData;
            }

            // 调试模式按拓扑顺序逐个执行，支持断点和单步暂停。
            int completedCount = 0;
            Guid? pausedOperatorId = null;

            foreach (var op in executionOrder)
            {
                // Check cancellation before the next operator.
                if (cts.Token.IsCancellationRequested)
                {
                    break;
                }

                // Check whether this operator is a breakpoint.
                if (options.Breakpoints.Contains(op.Id))
                {
                    pausedOperatorId = op.Id;
                    result.BreakpointHit = true;
                    result.PausedOperatorId = pausedOperatorId;
                    _logger.LogInformation("[调试] 命中断点: {OperatorName} ({OperatorId})", SanitizeLogValue(op.Name), SanitizeLogValue(op.Id));

                    if (options.StepMode)
                    {
                        // 单步模式命中断点后暂停，等待下一次调试请求继续。
                        break;
                    }
                }

                status.CurrentOperatorId = op.Id;
                status.ProgressPercentage = (double)completedCount / executionOrder.Count * 100;

                if (!op.IsEnabled)
                {
                    var skippedDebugResult = CreateSkippedDebugOperatorResult(op, completedCount, options.Breakpoints.Contains(op.Id));
                    result.DebugOperatorResults.Add(skippedDebugResult);
                    result.OperatorResults.Add(skippedDebugResult);
                    result.IntermediateResults[op.Id] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                    completedCount++;

                    if (options.BreakAtOperatorId.HasValue && op.Id == options.BreakAtOperatorId.Value)
                    {
                        pausedOperatorId = op.Id;
                        result.PausedOperatorId = pausedOperatorId;
                        break;
                    }

                    continue;
                }

                if (!TryResolveExecutor(op.Type, out var executor))
                {
                    var debugResult = new OperatorDebugResult
                    {
                        OperatorId = op.Id,
                        OperatorName = op.Name,
                        IsSuccess = false,
                        ErrorMessage = CreateMissingExecutorMessage(op.Type),
                        ExecutionOrder = completedCount,
                        IsBreakpoint = options.Breakpoints.Contains(op.Id)
                    };
                    result.DebugOperatorResults.Add(debugResult);
                    result.OperatorResults.Add(debugResult);
                    continue;
                }

                // 更新当前执行状态
                status.CurrentOperatorId = op.Id;
                status.ProgressPercentage = (double)completedCount / executionOrder.Count * 100;

                // 准备输入数据
                Dictionary<string, object> inputs;
                try
                {
                    inputs = PrepareOperatorInputs(flow, op, operatorOutputs, inputPreparationIndex, options.OperatorInitialInputs);
                }
                catch (OperatorInputPreparationException ex)
                {
                    var debugResult = CreateInputPreparationDebugFailureResult(op, ex, completedCount, options.Breakpoints.Contains(op.Id));
                    result.DebugOperatorResults.Add(debugResult);
                    result.OperatorResults.Add(debugResult);
                    result.IsSuccess = false;
                    result.ErrorMessage = $"Operator '{op.Name}' input preparation failed: {debugResult.ErrorMessage}";
                    break;
                }

                if (!TryApplyProjectVariableTargetBindings(op, inputs, out var effectiveOp, out var targetBindingError))
                {
                    var debugResult = new OperatorDebugResult
                    {
                        OperatorId = op.Id,
                        OperatorName = op.Name,
                        IsSuccess = false,
                        ErrorMessage = targetBindingError,
                        ExecutionOrder = completedCount,
                        IsBreakpoint = options.Breakpoints.Contains(op.Id),
                        InputSnapshot = CloneNormalizedDictionary(SafeConvertImageWrappersToBytes(inputs, options.ImageFormat, MaxNormalizedCollectionItems))
                    };
                    result.DebugOperatorResults.Add(debugResult);
                    result.OperatorResults.Add(debugResult);
                    result.IsSuccess = false;
                    result.ErrorMessage = $"Operator '{op.Name}' project variable target binding failed: {targetBindingError}";
                    break;
                }

                var normalizedInputSnapshot = ConvertImageWrappersToBytes(inputs, options.ImageFormat, MaxNormalizedCollectionItems);
                var cacheKey = (options.DebugSessionId, op.Id);
                var cacheEnabledForOperator = options.EnableIntermediateCache &&
                    CanUseDebugIntermediateCache(effectiveOp, _projectVariableContextAccessor.Current);
                string? cacheFingerprint = null;
                if (cacheEnabledForOperator)
                {
                    cacheFingerprint = CreateDebugCacheFingerprint(effectiveOp, inputs);
                }
                else if (options.EnableIntermediateCache)
                {
                    RemoveDebugCacheEntry(cacheKey);
                }

                if (cacheEnabledForOperator &&
                    TryReplayDebugCacheEntry(cacheKey, cacheFingerprint!, replayedBareMats, out var replayedOutputs))
                {
                    operatorOutputs[op.Id] = replayedOutputs!;
                    ApplyFanOutRefCounts(op, replayedOutputs!, plan.FanOutDegrees, plan.Topology);

                    var (replayedSnapshot, replayedPublicOutput) = BuildDebugSnapshotAndPublicOutput(
                        replayedOutputs!,
                        options.ImageFormat,
                        safeMode: false);
                    var cachedDebugResult = new OperatorDebugResult
                    {
                        OperatorId = op.Id,
                        OperatorName = op.Name,
                        IsSuccess = true,
                        ExecutionTimeMs = 0,
                        ExecutionOrder = completedCount,
                        StartTime = DateTime.UtcNow,
                        EndTime = DateTime.UtcNow,
                        IsBreakpoint = options.Breakpoints.Contains(op.Id),
                        InputSnapshot = CloneNormalizedDictionary(normalizedInputSnapshot),
                        OutputData = CloneNormalizedDictionary(replayedPublicOutput),
                        OutputSnapshot = CloneNormalizedDictionary(replayedSnapshot)
                    };

                    result.DebugOperatorResults.Add(cachedDebugResult);
                    result.OperatorResults.Add(cachedDebugResult);
                    result.IntermediateResults[op.Id] = CloneNormalizedDictionary(replayedSnapshot);
                    TouchDebugSession(options.DebugSessionId);
                    if (!TryCommitProjectVariableSourceBindings(op, replayedOutputs!, out var cachedSourceBindingError))
                    {
                        cachedDebugResult.IsSuccess = false;
                        cachedDebugResult.ErrorMessage = cachedSourceBindingError;
                        result.IsSuccess = false;
                        result.ErrorMessage = $"Operator '{op.Name}' project variable source binding failed: {cachedSourceBindingError}";
                        break;
                    }

                    completedCount++;

                    if (options.BreakAtOperatorId.HasValue && op.Id == options.BreakAtOperatorId.Value)
                    {
                        pausedOperatorId = op.Id;
                        result.PausedOperatorId = pausedOperatorId;
                        _logger.LogInformation("[Debug] Reused cached output and paused at breakpoint operator {OperatorName} ({OperatorId})", SanitizeLogValue(op.Name), SanitizeLogValue(op.Id));
                        break;
                    }

                    continue;
                }

                // 执行算子
                var opResult = await ExecuteOperatorInternalAsync(effectiveOp, executor, inputs, cts.Token);
                var (normalizedOutputData, publicOutputData) = BuildDebugSnapshotAndPublicOutput(
                    opResult.OutputData,
                    options.ImageFormat,
                    safeMode: !opResult.IsSuccess);

                // 创建调试结果
                var debugOpResult = new OperatorDebugResult
                {
                    OperatorId = op.Id,
                    OperatorName = op.Name,
                    IsSuccess = opResult.IsSuccess,
                    ExecutionTimeMs = opResult.ExecutionTimeMs,
                    ErrorMessage = opResult.ErrorMessage,
                    ShortCircuitedFlow = opResult.ShortCircuitedFlow,
                    InputImage = opResult.InputImage,
                    OutputData = CloneNormalizedDictionary(publicOutputData),
                    ExecutionOrder = completedCount,
                    StartTime = DateTime.UtcNow.AddMilliseconds(-opResult.ExecutionTimeMs),
                    EndTime = DateTime.UtcNow,
                    IsBreakpoint = options.Breakpoints.Contains(op.Id),
                    InputSnapshot = CloneNormalizedDictionary(normalizedInputSnapshot),
                    OutputSnapshot = CloneNormalizedDictionary(normalizedOutputData)
                };

                result.DebugOperatorResults.Add(debugOpResult);
                result.OperatorResults.Add(debugOpResult);
                result.IntermediateResults[op.Id] = CloneNormalizedDictionary(normalizedOutputData);

                if (!opResult.IsSuccess)
                {
                    if (opResult.OutputData is { Count: > 0 })
                    {
                        ReleaseRemainingImageWrappers(
                            [new KeyValuePair<Guid, Dictionary<string, object>>(op.Id, opResult.OutputData)],
                            inputs);
                    }

                    result.IsSuccess = false;
                    result.ErrorMessage = $"算子 '{op.Name}' 执行失败: {opResult.ErrorMessage}";
                    break;
                }

                // 保存输出
                var outputs = opResult.OutputData ?? new Dictionary<string, object>();
                operatorOutputs[op.Id] = outputs;
                ApplyFanOutRefCounts(op, outputs, plan.FanOutDegrees, plan.Topology);
                if (!TryCommitProjectVariableSourceBindings(op, outputs, out var sourceBindingError))
                {
                    debugOpResult.IsSuccess = false;
                    debugOpResult.ErrorMessage = sourceBindingError;
                    result.IsSuccess = false;
                    result.ErrorMessage = $"Operator '{op.Name}' project variable source binding failed: {sourceBindingError}";
                    break;
                }

                // 缓存独立于算子生命周期的强类型运行时输出载荷（避免类型丢失与浮点截断）。
                if (cacheEnabledForOperator && outputs.Count > 0)
                {
                    if (TryCaptureRuntimeDictionaryForDebugCache(outputs, out var runtimeCachePayload) &&
                        runtimeCachePayload.Count > 0)
                    {
                        SetDebugCacheEntry(cacheKey, runtimeCachePayload, cacheFingerprint!);
                        TouchDebugSession(options.DebugSessionId);
                    }
                    else
                    {
                        RemoveDebugCacheEntry(cacheKey);
                        _logger.LogDebug(
                            "[Debug] Skipped intermediate cache for operator {OperatorName} ({OperatorId}): output exceeded safe deep-clone depth.",
                            SanitizeLogValue(op.Name),
                            SanitizeLogValue(op.Id));
                    }
                }

                TouchDebugSession(options.DebugSessionId);
                completedCount++;

                if (opResult.ShortCircuitedFlow)
                {
                    break;
                }

                // 【Phase 3】检查是否到达指定的断点算子
                if (options.BreakAtOperatorId.HasValue && op.Id == options.BreakAtOperatorId.Value)
                {
                    pausedOperatorId = op.Id;
                    result.PausedOperatorId = pausedOperatorId;
                    _logger.LogInformation("[Debug] Reached breakpoint operator: {OperatorName} ({OperatorId}), stopping execution.", SanitizeLogValue(op.Name), SanitizeLogValue(op.Id));
                    break;
                }
            }

            stopwatch.Stop();
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;

            // Check whether execution was canceled.
            if (cts.Token.IsCancellationRequested)
            {
                result.IsSuccess = false;
                result.ErrorMessage = "Flow was canceled.";
            }
            else
            {
                result.IsSuccess = result.OperatorResults.All(r => r.IsSuccess);
            }

            result.WasShortCircuited = result.OperatorResults.Any(r => r.ShortCircuitedFlow);
            result.InputImage = result.OperatorResults
                .Select(operatorResult => operatorResult.InputImage)
                .FirstOrDefault(image => image is { Length: > 0 });

            if (result.IsSuccess)
            {
                var flowOutputOperator = ResolveFlowOutputOperator(plan, operatorOutputs);
                if (flowOutputOperator != null)
                {
                    result.OutputData = ConvertImageWrappersToBytes(operatorOutputs[flowOutputOperator.Id], options.ImageFormat);
                }
            }

            status.IsExecuting = false;
            status.ProgressPercentage = 100;
            status.CompletedAt = DateTime.UtcNow;

            return result;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            result.IsSuccess = false;
            result.ErrorMessage = "Flow was canceled.";
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;
            return result;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.IsSuccess = false;
            result.ErrorMessage = $"流程执行异常: {ex.Message}";
            result.ExecutionTimeMs = stopwatch.ElapsedMilliseconds;
            _logger.LogError(ex, "调试流程执行异常: {FlowId}", flow.Id);
            return result;
        }
        finally
        {
            if (_executionCancellations.TryRemove(flow.Id, out var removedCts))
            {
                removedCts.Dispose();
            }

            if (_executionStatuses.TryGetValue(flow.Id, out var finalStatus))
            {
                finalStatus.IsExecuting = false;
                finalStatus.ProgressPercentage = 100;
                finalStatus.CompletedAt ??= DateTime.UtcNow;
            }

            if (operatorOutputs != null)
            {
                ReleaseRemainingImageWrappers(operatorOutputs, inputData);
            }

            if (options.OperatorInitialInputs is { Count: > 0 })
            {
                ReleaseRemainingImageWrappers(options.OperatorInitialInputs, inputData);
            }

            foreach (var bareMat in replayedBareMats)
            {
                if (!bareMat.IsDisposed)
                {
                    bareMat.Dispose();
                }
            }

            if (isSandboxDraft)
            {
                _sandboxSessionVariables[options.DebugSessionId] = CaptureSandboxVariableState();
            }
        }
    }

    private void RestoreSandboxVariableState(SandboxSessionVariableState saved)
    {
        _variableContext.Clear();
        for (long i = 0; i < saved.CycleCount; i++)
        {
            _variableContext.IncrementCycleCount();
        }

        foreach (var (name, val) in saved.Variables)
        {
            _variableContext.SetValue(name, val);
        }
    }

    private SandboxSessionVariableState CaptureSandboxVariableState()
    {
        var snapshot = new SandboxSessionVariableState
        {
            CycleCount = _variableContext.CycleCount
        };
        foreach (var name in _variableContext.GetVariableNames())
        {
            var val = _variableContext.GetValue<object>(name);
            if (val != null)
            {
                snapshot.Variables[name] = val;
            }
        }
        return snapshot;
    }

    /// <summary>
    /// 获取调试中间结果（返回 UI 归一化快照副本；图像编码在锁外执行，避免阻塞其他调试会话）
    /// </summary>
    public Dictionary<string, object>? GetDebugIntermediateResult(Guid debugSessionId, Guid operatorId)
    {
        Dictionary<string, object>? detachedPayload = null;
        string imageFormat = ".png";
        lock (_debugCacheEvictionGate)
        {
            if (_debugCache.TryGetValue((debugSessionId, operatorId), out var cachedPayload))
            {
                imageFormat = _debugOptions.TryGetValue(debugSessionId, out var sessionOptions)
                    ? sessionOptions.ImageFormat
                    : ".png";
                detachedPayload = DetachDebugCachePayloadForSnapshotLocked(cachedPayload);
            }
        }

        if (detachedPayload != null)
        {
            var snapshot = ConvertImageWrappersToBytes(detachedPayload, imageFormat, MaxNormalizedCollectionItems);
            TouchDebugSession(debugSessionId);
            return CloneNormalizedDictionary(snapshot);
        }

        return null;
    }

    private static Dictionary<string, object> DetachDebugCachePayloadForSnapshotLocked(Dictionary<string, object> cachedPayload)
    {
        var detached = new Dictionary<string, object>(cachedPayload.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in cachedPayload)
        {
            detached[key] = DetachDebugCacheValueForSnapshotLocked(value, depth: 0)!;
        }

        return detached;
    }

    private static object? DetachDebugCacheValueForSnapshotLocked(object? value, int depth)
    {
        const int maxDepth = 8;
        if (value == null)
        {
            return null;
        }

        if (depth > maxDepth)
        {
            return value.ToString();
        }

        switch (value)
        {
            case CachedRawImagePayload:
            case CachedEncodedImagePayload:
            case string:
            case byte[]:
            case bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
            case DateTime or DateTimeOffset or TimeSpan or Guid:
            case JsonElement:
                return value;

            case PointCloud.PointCloud pointCloud:
                return pointCloud.IsDisposed
                    ? new Dictionary<string, object> { ["IsDisposed"] = true }
                    : new Dictionary<string, object>
                    {
                        ["Count"] = pointCloud.Count,
                        ["Width"] = pointCloud.Width,
                        ["Height"] = pointCloud.Height,
                        ["IsOrganized"] = pointCloud.IsOrganized,
                        ["HasColors"] = pointCloud.Colors != null,
                        ["HasNormals"] = pointCloud.Normals != null
                    };

            case CachedTypedListPayload cachedList:
                return new CachedTypedListPayload(
                    cachedList.ConcreteListType,
                    cachedList.Items.Select(item => DetachDebugCacheValueForSnapshotLocked(item, depth + 1)).ToList());

            case CachedTypedArrayPayload cachedArray:
                return new CachedTypedArrayPayload(
                    cachedArray.ElementType,
                    cachedArray.Items.Select(item => DetachDebugCacheValueForSnapshotLocked(item, depth + 1)).ToList());

            case CachedTypedDictionaryPayload cachedDict:
                return new CachedTypedDictionaryPayload(
                    cachedDict.ConcreteDictionaryType,
                    cachedDict.Entries.Select(entry => new KeyValuePair<object, object?>(
                        entry.Key,
                        DetachDebugCacheValueForSnapshotLocked(entry.Value, depth + 1))).ToList());

            case Dictionary<string, object> dict:
            {
                var copy = new Dictionary<string, object>(dict.Count, dict.Comparer);
                foreach (var (k, v) in dict)
                {
                    copy[k] = DetachDebugCacheValueForSnapshotLocked(v, depth + 1)!;
                }
                return copy;
            }

            case IDisposable and not IEnumerable:
                return value.ToString();

            default:
                return value;
        }
    }

    private bool TryReplayDebugCacheEntry(
        (Guid DebugSessionId, Guid OperatorId) cacheKey,
        string expectedFingerprint,
        List<Mat> replayedBareMats,
        out Dictionary<string, object>? replayedOutputs)
    {
        replayedOutputs = null;
        lock (_debugCacheEvictionGate)
        {
            if (!_debugCache.TryGetValue(cacheKey, out var cachedPayload) ||
                !_debugCacheFingerprints.TryGetValue(cacheKey, out var cachedFingerprint) ||
                !string.Equals(cachedFingerprint, expectedFingerprint, StringComparison.Ordinal))
            {
                return false;
            }

            var bareMatStartIndex = replayedBareMats.Count;
            try
            {
                replayedOutputs = RestoreRuntimeDictionaryFromDebugCache(cachedPayload, replayedBareMats);
                return true;
            }
            catch (Exception ex)
            {
                for (var i = replayedBareMats.Count - 1; i >= bareMatStartIndex; i--)
                {
                    var bareMat = replayedBareMats[i];
                    if (!bareMat.IsDisposed)
                    {
                        bareMat.Dispose();
                    }
                    replayedBareMats.RemoveAt(i);
                }

                RemoveDebugCacheEntryUnderLock(cacheKey);
                replayedOutputs = null;
                _logger.LogWarning(
                    ex,
                    "[Debug] Failed to replay cached output for operator {OperatorId}; evicted corrupt cache entry and falling back to fresh execution.",
                    cacheKey.OperatorId);
                return false;
            }
        }
    }

    /// <summary>
    /// 清除调试缓存
    /// </summary>
    public Task ClearDebugCacheAsync(Guid debugSessionId)
    {
        // 在同一锁内移除缓存和大小计数，保证总字节数一致。
        lock (_debugCacheEvictionGate)
        {
            var keysToRemove = _debugCache.Keys.Where(k => k.DebugSessionId == debugSessionId).ToList();
            foreach (var key in keysToRemove)
            {
                RemoveDebugCacheEntryUnderLock(key);
            }
        }

        _debugOptions.TryRemove(debugSessionId, out _);
        _debugSessionLastAccess.TryRemove(debugSessionId, out _);
        _sandboxSessionVariables.TryRemove(debugSessionId, out _);

        _logger.LogInformation("[Debug] Cleared debug cache: {DebugSessionId}", debugSessionId);
        return Task.CompletedTask;
    }

    private void SetDebugCacheEntry(
        (Guid DebugSessionId, Guid OperatorId) cacheKey,
        Dictionary<string, object> runtimeCachePayload,
        string fingerprint)
    {
        if (_debugCacheMaxEntries <= 0 || _debugCacheMaxBytes <= 0 || _debugCacheMaxEntryBytes <= 0)
        {
            DisposeDebugCachePayloadResources(runtimeCachePayload);
            lock (_debugCacheEvictionGate)
            {
                RemoveDebugCacheEntryUnderLock(cacheKey);
            }

            return;
        }

        var entryBytes = EstimateDebugCacheSize(runtimeCachePayload);
        if (entryBytes > _debugCacheMaxEntryBytes)
        {
            DisposeDebugCachePayloadResources(runtimeCachePayload);
            lock (_debugCacheEvictionGate)
            {
                RemoveDebugCacheEntryUnderLock(cacheKey);
            }

            _logger.LogDebug(
                "[Debug] Skipped intermediate cache entry {DebugSessionId}/{OperatorId}: {EntryBytes} bytes exceeds per-entry limit {MaxEntryBytes} bytes.",
                cacheKey.DebugSessionId,
                cacheKey.OperatorId,
                entryBytes,
                _debugCacheMaxEntryBytes);
            return;
        }

        lock (_debugCacheEvictionGate)
        {
            if (_debugCache.TryGetValue(cacheKey, out var previousPayload) &&
                !ReferenceEquals(previousPayload, runtimeCachePayload))
            {
                DisposeDebugCachePayloadResources(previousPayload);
            }

            if (_debugCacheEntrySizes.TryGetValue(cacheKey, out var previousBytes))
            {
                _debugCacheBytes -= previousBytes;
            }

            _debugCache[cacheKey] = runtimeCachePayload;
            _debugCacheFingerprints[cacheKey] = fingerprint;
            _debugCacheEntrySizes[cacheKey] = entryBytes;
            _debugCacheBytes += entryBytes;

            TrimDebugCacheUnderLock(cacheKey);
        }
    }

    private void RemoveDebugCacheEntry((Guid DebugSessionId, Guid OperatorId) cacheKey)
    {
        lock (_debugCacheEvictionGate)
        {
            RemoveDebugCacheEntryUnderLock(cacheKey);
        }
    }

    private static bool CanUseDebugIntermediateCache(Operator op, ProjectVariableExecutionContext? _)
    {
        return op.Type is not (
            OperatorType.VariableRead or
            OperatorType.VariableWrite or
            OperatorType.VariableIncrement or
            OperatorType.TcpCommunication or
            OperatorType.SerialCommunication or
            OperatorType.SiemensS7Communication or
            OperatorType.MitsubishiMcCommunication or
            OperatorType.OmronFinsCommunication or
            OperatorType.ModbusCommunication or
            OperatorType.ModbusRtuCommunication);
    }

    private void TrimDebugCacheUnderLock((Guid DebugSessionId, Guid OperatorId) protectedKey)
    {
        if (_debugCacheEntrySizes.Count <= _debugCacheMaxEntries && _debugCacheBytes <= _debugCacheMaxBytes)
        {
            return;
        }

        var candidates = _debugCacheEntrySizes.Keys
            .Where(key => !key.Equals(protectedKey))
            .OrderBy(key => _debugSessionLastAccess.TryGetValue(key.DebugSessionId, out var lastAccess)
                ? lastAccess
                : DateTime.MinValue)
            .ThenBy(key => key.DebugSessionId)
            .ThenBy(key => key.OperatorId)
            .ToList();

        foreach (var key in candidates)
        {
            if (_debugCacheEntrySizes.Count <= _debugCacheMaxEntries && _debugCacheBytes <= _debugCacheMaxBytes)
            {
                break;
            }

            RemoveDebugCacheEntryUnderLock(key);
        }
    }

    private void RemoveDebugCacheEntryUnderLock((Guid DebugSessionId, Guid OperatorId) cacheKey)
    {
        if (_debugCache.TryRemove(cacheKey, out var removedPayload))
        {
            DisposeDebugCachePayloadResources(removedPayload);
        }

        _debugCacheFingerprints.TryRemove(cacheKey, out _);
        if (_debugCacheEntrySizes.TryRemove(cacheKey, out var entryBytes))
        {
            _debugCacheBytes = Math.Max(0, _debugCacheBytes - entryBytes);
        }
    }

    private static void DisposeDebugCachePayloadResources(object? value, int depth = 0)
    {
        const int maxDepth = 8;
        if (value == null || depth > maxDepth || value is string or byte[])
        {
            return;
        }

        if (value is PointCloud.PointCloud cloud)
        {
            cloud.Dispose();
            return;
        }

        if (value is CachedTypedListPayload cachedList)
        {
            foreach (var child in cachedList.Items)
            {
                DisposeDebugCachePayloadResources(child, depth + 1);
            }
            return;
        }

        if (value is CachedTypedArrayPayload cachedArray)
        {
            foreach (var child in cachedArray.Items)
            {
                DisposeDebugCachePayloadResources(child, depth + 1);
            }
            return;
        }

        if (value is CachedTypedDictionaryPayload cachedDict)
        {
            foreach (var entry in cachedDict.Entries)
            {
                DisposeDebugCachePayloadResources(entry.Key, depth + 1);
                DisposeDebugCachePayloadResources(entry.Value, depth + 1);
            }
            return;
        }

        if (value is IDisposable disposable and not IEnumerable)
        {
            disposable.Dispose();
            return;
        }

        if (value is IDictionary<string, object> typedDict)
        {
            foreach (var child in typedDict.Values)
            {
                DisposeDebugCachePayloadResources(child, depth + 1);
            }
            return;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                DisposeDebugCachePayloadResources(entry.Value, depth + 1);
            }
            return;
        }

        if (value is IEnumerable enumerable)
        {
            foreach (var child in enumerable)
            {
                DisposeDebugCachePayloadResources(child, depth + 1);
            }
        }
    }

    private static bool TryCaptureRuntimeDictionaryForDebugCache(
        Dictionary<string, object> source,
        out Dictionary<string, object> captured)
    {
        captured = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source)
        {
            if (IsAmbientRuntimeInputKey(key))
            {
                continue;
            }

            if (!TryCaptureRuntimeValueForDebugCache(value, depth: 0, out var clonedValue))
            {
                DisposeDebugCachePayloadResources(captured);
                captured = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                return false;
            }

            captured[key] = clonedValue!;
        }

        return true;
    }

    private static bool TryCaptureRuntimeValueForDebugCache(object? value, int depth, out object? captured)
    {
        const int maxDepth = 8;
        if (value == null)
        {
            captured = null;
            return true;
        }

        if (depth > maxDepth)
        {
            switch (value)
            {
                case string:
                case bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
                case DateTime or DateTimeOffset or TimeSpan or Guid:
                    captured = value;
                    return true;
                case Enum:
                    captured = value;
                    return true;
                case byte[] deepBytes:
                    captured = deepBytes.ToArray();
                    return true;
                default:
                    // Refuse to cache references beyond maxDepth so eviction/disposal can never cause use-after-dispose.
                    captured = null;
                    return false;
            }
        }

        switch (value)
        {
            case byte[] bytes:
                captured = bytes.ToArray();
                return true;

            case string:
            case bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
            case DateTime or DateTimeOffset or TimeSpan or Guid:
                captured = value;
                return true;

            case JsonElement jsonElement:
                captured = jsonElement.Clone();
                return true;

            case ImageWrapper wrapper:
            {
                var undecoded = wrapper.PeekEncodedBytesIfUndecoded();
                if (undecoded != null)
                {
                    captured = new CachedEncodedImagePayload(undecoded);
                    return true;
                }

                var mat = wrapper.GetMat();
                captured = new CachedRawImagePayload(
                    mat.Rows,
                    mat.Cols,
                    (int)mat.Type(),
                    ImageWrapper.CopyMatToContiguousBytes(mat),
                    RestoreAsBareMat: false);
                return true;
            }

            case Mat mat:
                captured = new CachedRawImagePayload(
                    mat.Rows,
                    mat.Cols,
                    (int)mat.Type(),
                    ImageWrapper.CopyMatToContiguousBytes(mat),
                    RestoreAsBareMat: true);
                return true;

            case PointCloud.PointCloud cloud:
                captured = cloud.Clone();
                return true;

            case ClearVision.Product.Core.ValueObjects.DetectionResult detection:
                captured = CloneDetectionResult(detection);
                return true;

            case DetectionList detectionList:
                captured = new DetectionList(detectionList.Detections.Select(CloneDetectionResult));
                return true;

            case Region region:
                captured = new Region(region.RunLengths);
                return true;

            case Position position:
                captured = new Position(position.X, position.Y);
                return true;

            case CircleData circle:
                captured = new CircleData(circle.CenterX, circle.CenterY, circle.Radius);
                return true;

            case LineData line:
                captured = new LineData(line.StartX, line.StartY, line.EndX, line.EndY);
                return true;

            case RegionOfInterest roi:
                captured = new RegionOfInterest(roi.Name, roi.X, roi.Y, roi.Width, roi.Height, roi.Color, roi.Thickness);
                return true;

            case ImageData imageData:
                captured = CloneImageData(imageData);
                return true;

            case Array array when array.Rank == 1:
                return TryCaptureSingleDimensionArrayForCache(array, depth, out captured);

            case Dictionary<string, object> dict:
            {
                var copy = new Dictionary<string, object>(dict.Comparer);
                foreach (var (k, v) in dict)
                {
                    if (!IsAmbientRuntimeInputKey(k))
                    {
                        if (!TryCaptureRuntimeValueForDebugCache(v, depth + 1, out var clonedChild))
                        {
                            DisposeDebugCachePayloadResources(copy);
                            captured = null;
                            return false;
                        }
                        copy[k] = clonedChild!;
                    }
                }
                captured = copy;
                return true;
            }

            case IDictionary genericDict:
                return TryCaptureDictionaryForCache(genericDict, depth, out captured);

            case IList genericList:
                return TryCaptureListForCache(genericList, depth, out captured);

            default:
                captured = value is ICloneable cloneable ? cloneable.Clone() : value;
                return true;
        }
    }

    private static Dictionary<string, object> RestoreRuntimeDictionaryFromDebugCache(
        Dictionary<string, object> cached,
        List<Mat>? replayedBareMats = null)
    {
        var restored = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in cached)
        {
            restored[key] = RestoreRuntimeValueFromDebugCache(value, depth: 0, replayedBareMats)!;
        }

        return restored;
    }

    private static object? RestoreRuntimeValueFromDebugCache(
        object? value,
        int depth,
        List<Mat>? replayedBareMats = null)
    {
        const int maxDepth = 8;
        if (value == null)
        {
            return null;
        }

        if (depth > maxDepth)
        {
            return value;
        }

        switch (value)
        {
            case byte[] bytes:
                return bytes.ToArray();

            case string:
            case bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
            case DateTime or DateTimeOffset or TimeSpan or Guid:
                return value;

            case JsonElement jsonElement:
                return jsonElement.Clone();

            case CachedEncodedImagePayload encodedImage:
                return new ImageWrapper(encodedImage.Bytes.ToArray());

            case CachedRawImagePayload rawImage:
            {
                var matType = new MatType(rawImage.MatTypeValue);
                if (rawImage.RestoreAsBareMat)
                {
                    var bareMat = ImageWrapper.CreateMatFromContiguousBytes(
                        rawImage.Rows,
                        rawImage.Cols,
                        matType,
                        rawImage.RawBytes,
                        pool: null);
                    replayedBareMats?.Add(bareMat);
                    return bareMat;
                }

                var pooledMat = ImageWrapper.CreateMatFromContiguousBytes(
                    rawImage.Rows,
                    rawImage.Cols,
                    matType,
                    rawImage.RawBytes,
                    ClearVision.Product.Infrastructure.Memory.MatPool.Shared);
                return new ImageWrapper(pooledMat);
            }

            case PointCloud.PointCloud cloud:
                return cloud.Clone();

            case ClearVision.Product.Core.ValueObjects.DetectionResult detection:
                return CloneDetectionResult(detection);

            case DetectionList detectionList:
                return new DetectionList(detectionList.Detections.Select(CloneDetectionResult));

            case Region region:
                return new Region(region.RunLengths);

            case Position position:
                return new Position(position.X, position.Y);

            case CircleData circle:
                return new CircleData(circle.CenterX, circle.CenterY, circle.Radius);

            case LineData line:
                return new LineData(line.StartX, line.StartY, line.EndX, line.EndY);

            case RegionOfInterest roi:
                return new RegionOfInterest(roi.Name, roi.X, roi.Y, roi.Width, roi.Height, roi.Color, roi.Thickness);

            case ImageData imageData:
                return CloneImageData(imageData);

            case CachedTypedArrayPayload cachedArray:
                return RestoreTypedArrayFromCache(cachedArray, depth, replayedBareMats);

            case CachedTypedDictionaryPayload cachedDict:
                return RestoreTypedDictionaryFromCache(cachedDict, depth, replayedBareMats);

            case CachedTypedListPayload cachedList:
                return RestoreTypedListFromCache(cachedList, depth, replayedBareMats);

            case Array array when array.Rank == 1:
                return (Array)array.Clone();

            case Dictionary<string, object> dict:
            {
                var copy = new Dictionary<string, object>(dict.Comparer);
                foreach (var (k, v) in dict)
                {
                    copy[k] = RestoreRuntimeValueFromDebugCache(v, depth + 1, replayedBareMats)!;
                }
                return copy;
            }

            default:
                return value is ICloneable cloneable ? cloneable.Clone() : value;
        }
    }

    private static ClearVision.Product.Core.ValueObjects.DetectionResult CloneDetectionResult(ClearVision.Product.Core.ValueObjects.DetectionResult source) =>
        new(source.Label ?? string.Empty, source.Confidence, source.X, source.Y, source.Width, source.Height);

    private static ImageData CloneImageData(ImageData source)
    {
        var copy = new ImageData(
            source.Data.ToArray(),
            source.Width,
            source.Height,
            source.Channels,
            source.Format,
            source.Source);
        foreach (var roi in source.Regions)
        {
            copy.AddRegion(new RegionOfInterest(roi.Name, roi.X, roi.Y, roi.Width, roi.Height, roi.Color, roi.Thickness));
        }

        return copy;
    }

    private static bool TryCaptureSingleDimensionArrayForCache(Array source, int depth, out object? captured)
    {
        var elementType = source.GetType().GetElementType()!;
        if (IsImmutableArrayElementType(elementType))
        {
            captured = (Array)source.Clone();
            return true;
        }

        var items = new object?[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            if (!TryCaptureRuntimeValueForDebugCache(source.GetValue(i), depth + 1, out var clonedItem))
            {
                DisposeDebugCachePayloadResources(items);
                captured = null;
                return false;
            }
            items[i] = clonedItem;
        }

        captured = new CachedTypedArrayPayload(elementType, items);
        return true;
    }

    private static Array RestoreTypedArrayFromCache(CachedTypedArrayPayload payload, int depth, List<Mat>? replayedBareMats)
    {
        var copy = Array.CreateInstance(payload.ElementType, payload.Items.Count);
        for (var i = 0; i < payload.Items.Count; i++)
        {
            var restored = RestoreRuntimeValueFromDebugCache(payload.Items[i], depth + 1, replayedBareMats);
            copy.SetValue(restored, i);
        }

        return copy;
    }

    private static bool IsImmutableArrayElementType(Type elementType) =>
        elementType.IsPrimitive ||
        elementType.IsEnum ||
        elementType == typeof(decimal) ||
        elementType == typeof(string) ||
        elementType == typeof(Guid) ||
        elementType == typeof(DateTime) ||
        elementType == typeof(DateTimeOffset) ||
        elementType == typeof(TimeSpan) ||
        elementType == typeof(System.Numerics.Complex) ||
        elementType == typeof(RunLength) ||
        (elementType.IsValueType && string.Equals(elementType.Namespace, "OpenCvSharp", StringComparison.Ordinal));

    private static bool TryCaptureDictionaryForCache(IDictionary source, int depth, out object? captured)
    {
        var entries = new List<KeyValuePair<object, object?>>(source.Count);
        foreach (DictionaryEntry entry in source)
        {
            if (!TryCaptureRuntimeValueForDebugCache(entry.Key, depth + 1, out var capturedKey))
            {
                DisposeDebugCachePayloadResources(new CachedTypedDictionaryPayload(source.GetType(), entries));
                captured = null;
                return false;
            }

            if (capturedKey == null)
            {
                continue;
            }

            if (!TryCaptureRuntimeValueForDebugCache(entry.Value, depth + 1, out var capturedVal))
            {
                DisposeDebugCachePayloadResources(capturedKey);
                DisposeDebugCachePayloadResources(new CachedTypedDictionaryPayload(source.GetType(), entries));
                captured = null;
                return false;
            }

            entries.Add(new KeyValuePair<object, object?>(capturedKey, capturedVal));
        }

        captured = new CachedTypedDictionaryPayload(source.GetType(), entries);
        return true;
    }

    private static object RestoreTypedDictionaryFromCache(CachedTypedDictionaryPayload payload, int depth, List<Mat>? replayedBareMats)
    {
        if (payload.ConcreteDictionaryType.GetConstructor(Type.EmptyTypes) != null &&
            Activator.CreateInstance(payload.ConcreteDictionaryType) is IDictionary typedClone &&
            !typedClone.IsReadOnly)
        {
            foreach (var entry in payload.Entries)
            {
                var restoredKey = RestoreRuntimeValueFromDebugCache(entry.Key, depth + 1, replayedBareMats);
                if (restoredKey == null)
                {
                    continue;
                }

                typedClone[restoredKey] = RestoreRuntimeValueFromDebugCache(entry.Value, depth + 1, replayedBareMats);
            }

            return typedClone;
        }

        var fallback = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in payload.Entries)
        {
            var restoredKey = RestoreRuntimeValueFromDebugCache(entry.Key, depth + 1, replayedBareMats)?.ToString();
            if (string.IsNullOrWhiteSpace(restoredKey))
            {
                continue;
            }

            fallback[restoredKey] = RestoreRuntimeValueFromDebugCache(entry.Value, depth + 1, replayedBareMats);
        }

        return fallback;
    }

    private static bool TryCaptureListForCache(IList source, int depth, out object? captured)
    {
        var items = new List<object?>(source.Count);
        foreach (var item in source)
        {
            if (!TryCaptureRuntimeValueForDebugCache(item, depth + 1, out var clonedItem))
            {
                DisposeDebugCachePayloadResources(items);
                captured = null;
                return false;
            }

            items.Add(clonedItem);
        }

        captured = new CachedTypedListPayload(source.GetType(), items);
        return true;
    }

    private static object RestoreTypedListFromCache(CachedTypedListPayload payload, int depth, List<Mat>? replayedBareMats)
    {
        var restoredItems = new List<object?>(payload.Items.Count);
        foreach (var item in payload.Items)
        {
            restoredItems.Add(RestoreRuntimeValueFromDebugCache(item, depth + 1, replayedBareMats));
        }

        if (!payload.ConcreteListType.IsArray &&
            payload.ConcreteListType.GetConstructor(Type.EmptyTypes) != null &&
            Activator.CreateInstance(payload.ConcreteListType) is IList typedClone &&
            !typedClone.IsReadOnly)
        {
            foreach (var restored in restoredItems)
            {
                typedClone.Add(restored);
            }

            return typedClone;
        }

        var genericEnumerableInterface = payload.ConcreteListType
            .GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (genericEnumerableInterface != null)
        {
            var elemType = genericEnumerableInterface.GetGenericArguments()[0];
            var genericListType = typeof(List<>).MakeGenericType(elemType);
            if (Activator.CreateInstance(genericListType) is IList fallbackTypedList)
            {
                foreach (var restored in restoredItems)
                {
                    fallbackTypedList.Add(restored);
                }

                if (payload.ConcreteListType.IsGenericType &&
                    payload.ConcreteListType.GetGenericTypeDefinition() == typeof(System.Collections.ObjectModel.ReadOnlyCollection<>))
                {
                    return Activator.CreateInstance(payload.ConcreteListType, fallbackTypedList) ?? fallbackTypedList;
                }

                return fallbackTypedList;
            }
        }

        return restoredItems;
    }

    internal static long EstimateDebugCacheSize(object? value, int depth = 0)
    {
        const int maxDepth = 8;
        if (value == null)
        {
            return 0;
        }

        if (depth > maxDepth)
        {
            return 64;
        }

        return value switch
        {
            byte[] bytes => bytes.LongLength,
            CachedEncodedImagePayload encodedImage => encodedImage.Bytes.LongLength,
            CachedRawImagePayload rawImage => AddClamped(32L, rawImage.RawBytes.LongLength),
            CachedTypedListPayload cachedList => AddClamped(48L, EstimateEnumerableSize(cachedList.Items, depth + 1)),
            CachedTypedArrayPayload cachedArray => AddClamped(48L, EstimateEnumerableSize(cachedArray.Items, depth + 1)),
            CachedTypedDictionaryPayload cachedDict => AddClamped(
                64L,
                cachedDict.Entries.Aggregate(
                    0L,
                    (acc, entry) => AddClamped(
                        acc,
                        AddClamped(EstimateDebugCacheSize(entry.Key, depth + 1), EstimateDebugCacheSize(entry.Value, depth + 1))))),
            ImageWrapper wrapper => EstimateImageWrapperBytes(wrapper),
            Mat mat => EstimateMatBytes(mat),
            PointCloud.PointCloud pointCloud => EstimatePointCloudBytes(pointCloud),
            DetectionList detectionList => EstimateDetectionListBytes(detectionList),
            ClearVision.Product.Core.ValueObjects.DetectionResult detectionResult => EstimateDetectionResultBytes(detectionResult),
            Region region => AddClamped(48L, (long)region.RunLengths.Count * 12L),
            ImageData imageData => AddClamped(64L, AddClamped(imageData.Data.LongLength, (long)imageData.Regions.Count * 64L)),
            Array array when array.Rank == 1 && (array.GetType().GetElementType()?.IsPrimitive ?? false) => Buffer.ByteLength(array),
            string text => (long)text.Length * sizeof(char),
            Dictionary<string, object> dictionary => EstimateStringObjectDictionarySize(dictionary, depth),
            IDictionary<string, object> dictionary => EstimateStringObjectDictionarySize(dictionary, depth),
            IDictionary dictionary => EstimateUntypedDictionarySize(dictionary, depth),
            IEnumerable enumerable when value is not string => EstimateEnumerableSize(enumerable, depth),
            _ => 64
        };
    }

    private static long EstimateImageWrapperBytes(ImageWrapper wrapper)
    {
        var undecoded = wrapper.PeekEncodedBytesIfUndecoded();
        return undecoded != null
            ? undecoded.LongLength
            : EstimateMatBytes(wrapper.GetMat());
    }

    private static long EstimateMatBytes(Mat mat)
    {
        if (mat.IsDisposed || mat.Empty() || mat.Rows <= 0 || mat.Cols <= 0)
        {
            return 32L;
        }

        return AddClamped(32L, (long)mat.Rows * mat.Cols * mat.ElemSize());
    }

    private static long EstimatePointCloudBytes(PointCloud.PointCloud cloud)
    {
        if (cloud.IsDisposed)
        {
            return 64L;
        }

        var count = Math.Max(0L, cloud.Count);
        var pointsBytes = count * 3L * sizeof(float);
        var colorsBytes = cloud.Colors != null ? count * 3L * sizeof(byte) : 0L;
        var normalsBytes = cloud.Normals != null ? count * 3L * sizeof(float) : 0L;
        return AddClamped(64L, AddClamped(pointsBytes, AddClamped(colorsBytes, normalsBytes)));
    }

    private static long EstimateDetectionListBytes(DetectionList detectionList)
    {
        var total = 48L;
        foreach (var detection in detectionList.Detections)
        {
            total = AddClamped(total, EstimateDetectionResultBytes(detection));
        }

        return total;
    }

    private static long EstimateDetectionResultBytes(ClearVision.Product.Core.ValueObjects.DetectionResult detection) =>
        64L + ((long)(detection.Label?.Length ?? 0) * sizeof(char));

    private static long EstimateStringObjectDictionarySize(IDictionary<string, object> dictionary, int depth)
    {
        var total = 0L;
        foreach (var (key, child) in dictionary)
        {
            total = AddClamped(total, (long)key.Length * sizeof(char));
            total = AddClamped(total, EstimateDebugCacheSize(child, depth + 1));
        }

        return total;
    }

    private static long EstimateUntypedDictionarySize(IDictionary dictionary, int depth)
    {
        var total = 0L;
        foreach (DictionaryEntry entry in dictionary)
        {
            total = AddClamped(total, EstimateDebugCacheSize(entry.Key, depth + 1));
            total = AddClamped(total, EstimateDebugCacheSize(entry.Value, depth + 1));
        }

        return total;
    }

    private static long EstimateEnumerableSize(IEnumerable enumerable, int depth)
    {
        var total = 0L;
        foreach (var child in enumerable)
        {
            total = AddClamped(total, EstimateDebugCacheSize(child, depth + 1));
        }

        return total;
    }

    private static long AddClamped(long current, long addition)
    {
        return addition > long.MaxValue - current ? long.MaxValue : current + addition;
    }

    private static Dictionary<string, object> CloneNormalizedDictionary(Dictionary<string, object> source)
    {
        var clone = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in source)
        {
            clone[key] = CloneNormalizedValue(value)!;
        }

        return clone;
    }

    private static object? CloneNormalizedValue(object? value)
    {
        return value switch
        {
            null => null,
            byte[] bytes => bytes.ToArray(),
            JsonElement jsonElement => jsonElement.Clone(),
            Dictionary<string, object> dictionary => CloneNormalizedDictionary(dictionary),
            IDictionary<string, object> typedDictionary => CloneNormalizedDictionary(
                typedDictionary.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)),
            IEnumerable enumerable when value is not string => enumerable.Cast<object?>().Select(CloneNormalizedValue).ToList(),
            _ => value
        };
    }

    internal static string CreateDebugCacheFingerprint(Operator op, Dictionary<string, object> inputs)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        AppendFingerprintString(hasher, op.Id.ToString("D"));
        AppendFingerprintString(hasher, op.Type.ToString());

        foreach (var parameter in GetFingerprintParameters(op))
        {
            var parameterValue = parameter.GetValue();
            AppendFingerprintString(hasher, parameter.Name);
            AppendFingerprintValue(hasher, parameterValue);
            if (IsLocalPathCandidateParameter(parameter))
            {
                TryAppendLocalPathFingerprintMetadata(hasher, parameterValue);
            }
        }

        foreach (var (key, value) in inputs
                     .Where(pair => !IsAmbientRuntimeInputKey(pair.Key))
                     .OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            AppendFingerprintString(hasher, key);
            AppendFingerprintValue(hasher, value);
            if (IsLocalPathCandidateName(key))
            {
                TryAppendLocalPathFingerprintMetadata(hasher, value);
            }
        }

        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    private static bool IsLocalPathCandidateParameter(Parameter parameter)
    {
        if (string.Equals(parameter.DataType, "file", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parameter.DataType, "filepath", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parameter.DataType, "directory", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(parameter.DataType, "folder", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsLocalPathCandidateName(parameter.Name);
    }

    private static bool IsLocalPathCandidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (string.Equals(name, "ResultPath", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "JsonPath", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return name.EndsWith("Path", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("File", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Directory", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Folder", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Dir", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSupportedFilesystemFingerprintPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        var trimmed = rawPath.Trim();
        if (trimmed.Length > 1024 || trimmed.Contains("://", StringComparison.Ordinal))
        {
            return false;
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // Valid Windows UNC path must look like \\server\share...
            if (trimmed.Length < 5 || trimmed[2] == '\\')
            {
                return false;
            }

            var shareSeparatorIndex = trimmed.IndexOf('\\', 2);
            return shareSeparatorIndex > 2 &&
                   shareSeparatorIndex + 1 < trimmed.Length &&
                   trimmed[shareSeparatorIndex + 1] != '\\';
        }

        if (trimmed.StartsWith(@"\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private static void TryAppendLocalPathFingerprintMetadata(IncrementalHash hasher, object? rawValue)
    {
        if (rawValue is not string rawPath || !IsSupportedFilesystemFingerprintPath(rawPath))
        {
            return;
        }

        var trimmed = rawPath.Trim();

        try
        {
            var fullPath = Path.GetFullPath(trimmed);
            if (File.Exists(fullPath))
            {
                var fileInfo = new FileInfo(fullPath);
                AppendFingerprintString(hasher, "<local-file>");
                AppendFingerprintString(hasher, fullPath);
                hasher.AppendData(BitConverter.GetBytes(fileInfo.Length));
                hasher.AppendData(BitConverter.GetBytes(fileInfo.LastWriteTimeUtc.Ticks));
                TryAppendFileContentSample(hasher, fullPath, fileInfo.Length);
                return;
            }

            if (Directory.Exists(fullPath))
            {
                var dirInfo = new DirectoryInfo(fullPath);
                AppendFingerprintString(hasher, "<local-dir>");
                AppendFingerprintString(hasher, fullPath);
                hasher.AppendData(BitConverter.GetBytes(dirInfo.LastWriteTimeUtc.Ticks));

                var count = 0;
                foreach (var entry in dirInfo.EnumerateFileSystemInfos()
                             .OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    if (count >= MaxDirectoryFingerprintEntries)
                    {
                        break;
                    }

                    AppendFingerprintString(hasher, entry.Name);
                    if (entry is FileInfo childFile)
                    {
                        AppendFingerprintString(hasher, "F");
                        hasher.AppendData(BitConverter.GetBytes(childFile.Length));
                        hasher.AppendData(BitConverter.GetBytes(childFile.LastWriteTimeUtc.Ticks));
                    }
                    else
                    {
                        AppendFingerprintString(hasher, "D");
                        hasher.AppendData(BitConverter.GetBytes(entry.LastWriteTimeUtc.Ticks));
                    }

                    count++;
                }

                return;
            }

            AppendFingerprintString(hasher, "<local-path-missing>");
        }
        catch
        {
            // Ignore any invalid path characters or filesystem permission errors during cache fingerprinting.
        }
    }

    private static void TryAppendFileContentSample(IncrementalHash hasher, string fullPath, long fileLength)
    {
        if (fileLength <= 0)
        {
            return;
        }

        try
        {
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            const int fullDigestThreshold = 64 * 1024;
            const int sampleChunkSize = 4096;
            if (fileLength <= fullDigestThreshold)
            {
                Span<byte> buffer = stackalloc byte[sampleChunkSize];
                int bytesRead;
                while ((bytesRead = stream.Read(buffer)) > 0)
                {
                    hasher.AppendData(buffer[..bytesRead]);
                }

                return;
            }

            Span<byte> sampleBuffer = stackalloc byte[sampleChunkSize];
            var headRead = stream.Read(sampleBuffer);
            if (headRead > 0)
            {
                hasher.AppendData(sampleBuffer[..headRead]);
            }

            var midOffset = Math.Max(0L, (fileLength / 2) - (sampleChunkSize / 2));
            stream.Seek(midOffset, SeekOrigin.Begin);
            var midRead = stream.Read(sampleBuffer);
            if (midRead > 0)
            {
                hasher.AppendData(sampleBuffer[..midRead]);
            }

            var tailOffset = Math.Max(0L, fileLength - sampleChunkSize);
            stream.Seek(tailOffset, SeekOrigin.Begin);
            var tailRead = stream.Read(sampleBuffer);
            if (tailRead > 0)
            {
                hasher.AppendData(sampleBuffer[..tailRead]);
            }
        }
        catch
        {
            // Ignore transient file locks; FullPath + Length + LastWriteTimeUtc.Ticks remain hashed.
        }
    }

    private static IReadOnlyList<Parameter> GetFingerprintParameters(Operator op)
    {
        if (FingerprintParameterOrderCaches.TryGetValue(op, out var cache) &&
            cache.ModifiedAt == op.ModifiedAt &&
            cache.ParameterCount == op.Parameters.Count)
        {
            return cache.Parameters;
        }

        var parameters = op.Parameters
            .OrderBy(parameter => parameter.Name, StringComparer.Ordinal)
            .ToArray();

        var newCache = new ParameterFingerprintOrderCache(op.ModifiedAt, op.Parameters.Count, parameters);
        lock (FingerprintParameterOrderCaches)
        {
            FingerprintParameterOrderCaches.Remove(op);
            FingerprintParameterOrderCaches.Add(op, newCache);
        }

        return parameters;
    }

    private static void AppendFingerprintValue(IncrementalHash hasher, object? value, int depth = 0)
    {
        const int maxFingerprintDepth = 16;
        if (value is null)
        {
            AppendFingerprintString(hasher, "<null>");
            return;
        }

        if (depth > maxFingerprintDepth)
        {
            if (TrySerializeJsonValue(value, out var deepJson))
            {
                AppendTypedFingerprintValue(hasher, deepJson);
                return;
            }

            AppendFingerprintString(hasher, $"<{value.GetType().FullName}>");
            AppendFingerprintString(hasher, value.ToString() ?? string.Empty);
            return;
        }

        if (value is ImageWrapper wrapper)
        {
            var undecoded = wrapper.PeekEncodedBytesIfUndecoded();
            if (undecoded != null)
            {
                AppendFingerprintString(hasher, "<image-encoded>");
                hasher.AppendData(BitConverter.GetBytes(undecoded.Length));
                hasher.AppendData(undecoded);
                return;
            }

            AppendMatFingerprint(hasher, wrapper.GetMat());
            return;
        }

        if (value is Mat mat)
        {
            AppendMatFingerprint(hasher, mat);
            return;
        }

        if (value is PointCloud.PointCloud pointCloud)
        {
            AppendPointCloudFingerprint(hasher, pointCloud);
            return;
        }

        if (value is byte[] rawBytes)
        {
            AppendFingerprintString(hasher, "<bytes>");
            hasher.AppendData(BitConverter.GetBytes(rawBytes.Length));
            hasher.AppendData(rawBytes);
            return;
        }

        if (value is JsonElement directJson)
        {
            AppendTypedFingerprintValue(hasher, directJson);
            return;
        }

        if (value is string or bool or char or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or DateTime or DateTimeOffset or TimeSpan or Guid)
        {
            AppendTypedFingerprintValue(hasher, value);
            return;
        }

        if (value is IDictionary rawDictionary)
        {
            AppendDictionaryFingerprint(hasher, rawDictionary, depth);
            return;
        }

        if (value is IDictionary<string, object> typedStringDictionary)
        {
            AppendFingerprintString(hasher, "<dict>");
            hasher.AppendData(BitConverter.GetBytes(typedStringDictionary.Count));
            foreach (var (key, nestedValue) in typedStringDictionary.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                AppendFingerprintString(hasher, key);
                AppendFingerprintValue(hasher, nestedValue, depth + 1);
            }
            AppendFingerprintString(hasher, "</dict>");
            return;
        }

        if (value is IEnumerable rawEnumerable)
        {
            AppendEnumerableFingerprint(hasher, rawEnumerable, depth);
            return;
        }

        if (!TryNormalizeOutputValueCore(
                value,
                out var normalized,
                depth: 0,
                imageFormat: ".png",
                maxCollectionItems: 0))
        {
            AppendFingerprintString(hasher, "<unsupported>");
            return;
        }

        switch (normalized)
        {
            case null:
                AppendFingerprintString(hasher, "<null>");
                return;
            case byte[] bytes:
                AppendFingerprintString(hasher, "<bytes>");
                hasher.AppendData(BitConverter.GetBytes(bytes.Length));
                hasher.AppendData(bytes);
                return;
            case IDictionary normalizedDictionary:
                AppendDictionaryFingerprint(hasher, normalizedDictionary, depth);
                return;
            case IEnumerable normalizedEnumerable when normalized is not string:
                AppendEnumerableFingerprint(hasher, normalizedEnumerable, depth);
                return;
            default:
                AppendTypedFingerprintValue(hasher, normalized);
                return;
        }
    }

    private static void AppendDictionaryFingerprint(IncrementalHash hasher, IDictionary dictionary, int depth)
    {
        var entries = new List<(string Key, object? Value)>();
        foreach (DictionaryEntry entry in dictionary)
        {
            var key = entry.Key?.ToString();
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            entries.Add((key, entry.Value));
        }

        AppendFingerprintString(hasher, "<dict>");
        hasher.AppendData(BitConverter.GetBytes(entries.Count));
        foreach (var (key, nestedValue) in entries.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            AppendFingerprintString(hasher, key);
            AppendFingerprintValue(hasher, nestedValue, depth + 1);
        }
        AppendFingerprintString(hasher, "</dict>");
    }

    private static void AppendEnumerableFingerprint(IncrementalHash hasher, IEnumerable enumerable, int depth)
    {
        AppendFingerprintString(hasher, "<list>");
        var count = 0;
        foreach (var item in enumerable)
        {
            AppendFingerprintValue(hasher, item, depth + 1);
            count++;
        }
        hasher.AppendData(BitConverter.GetBytes(count));
        AppendFingerprintString(hasher, "</list>");
    }

    private static void AppendMatFingerprint(IncrementalHash hasher, Mat mat)
    {
        if (mat.IsDisposed || mat.Empty() || mat.Rows <= 0 || mat.Cols <= 0)
        {
            AppendFingerprintString(hasher, "<mat-empty>");
            return;
        }

        AppendFingerprintString(hasher, "<mat-raw>");
        hasher.AppendData(BitConverter.GetBytes(mat.Rows));
        hasher.AppendData(BitConverter.GetBytes(mat.Cols));
        hasher.AppendData(BitConverter.GetBytes((int)mat.Type()));
        var raw = ImageWrapper.CopyMatToContiguousBytes(mat);
        hasher.AppendData(BitConverter.GetBytes(raw.Length));
        hasher.AppendData(raw);
    }

    private static void AppendPointCloudFingerprint(IncrementalHash hasher, PointCloud.PointCloud pointCloud)
    {
        if (pointCloud.IsDisposed)
        {
            AppendFingerprintString(hasher, "<pointcloud-disposed>");
            return;
        }

        AppendFingerprintString(hasher, "<pointcloud-raw>");
        hasher.AppendData(BitConverter.GetBytes(pointCloud.Count));
        hasher.AppendData(BitConverter.GetBytes(pointCloud.Width));
        hasher.AppendData(BitConverter.GetBytes(pointCloud.Height));
        AppendFingerprintString(hasher, pointCloud.IsOrganized ? "1" : "0");
        AppendMatFingerprint(hasher, pointCloud.Points);
        if (pointCloud.Colors != null)
        {
            AppendMatFingerprint(hasher, pointCloud.Colors);
        }
        if (pointCloud.Normals != null)
        {
            AppendMatFingerprint(hasher, pointCloud.Normals);
        }
    }

    private static void AppendTypedFingerprintValue(IncrementalHash hasher, object value)
    {
        switch (value)
        {
            case string text:
                AppendFingerprintString(hasher, "<string>");
                AppendFingerprintString(hasher, text);
                return;
            case bool boolValue:
                AppendFingerprintString(hasher, "<bool>");
                AppendFingerprintString(hasher, boolValue ? "1" : "0");
                return;
            case char charValue:
                AppendFingerprintString(hasher, "<char>");
                AppendFingerprintString(hasher, charValue.ToString());
                return;
            case sbyte sbyteValue:
                AppendFingerprintString(hasher, "<sbyte>");
                AppendFingerprintString(hasher, sbyteValue.ToString(CultureInfo.InvariantCulture));
                return;
            case byte byteValue:
                AppendFingerprintString(hasher, "<byte>");
                AppendFingerprintString(hasher, byteValue.ToString(CultureInfo.InvariantCulture));
                return;
            case short shortValue:
                AppendFingerprintString(hasher, "<short>");
                AppendFingerprintString(hasher, shortValue.ToString(CultureInfo.InvariantCulture));
                return;
            case ushort ushortValue:
                AppendFingerprintString(hasher, "<ushort>");
                AppendFingerprintString(hasher, ushortValue.ToString(CultureInfo.InvariantCulture));
                return;
            case int intValue:
                AppendFingerprintString(hasher, "<int>");
                AppendFingerprintString(hasher, intValue.ToString(CultureInfo.InvariantCulture));
                return;
            case uint uintValue:
                AppendFingerprintString(hasher, "<uint>");
                AppendFingerprintString(hasher, uintValue.ToString(CultureInfo.InvariantCulture));
                return;
            case long longValue:
                AppendFingerprintString(hasher, "<long>");
                AppendFingerprintString(hasher, longValue.ToString(CultureInfo.InvariantCulture));
                return;
            case ulong ulongValue:
                AppendFingerprintString(hasher, "<ulong>");
                AppendFingerprintString(hasher, ulongValue.ToString(CultureInfo.InvariantCulture));
                return;
            case float floatValue:
                AppendFingerprintString(hasher, "<float>");
                AppendFingerprintString(hasher, floatValue.ToString("R", CultureInfo.InvariantCulture));
                return;
            case double doubleValue:
                AppendFingerprintString(hasher, "<double>");
                AppendFingerprintString(hasher, doubleValue.ToString("R", CultureInfo.InvariantCulture));
                return;
            case decimal decimalValue:
                AppendFingerprintString(hasher, "<decimal>");
                AppendFingerprintString(hasher, decimalValue.ToString(CultureInfo.InvariantCulture));
                return;
            case DateTime dateTimeValue:
                AppendFingerprintString(hasher, "<datetime>");
                AppendFingerprintString(hasher, dateTimeValue.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateTimeOffset dateTimeOffsetValue:
                AppendFingerprintString(hasher, "<datetimeoffset>");
                AppendFingerprintString(hasher, dateTimeOffsetValue.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                return;
            case TimeSpan timeSpanValue:
                AppendFingerprintString(hasher, "<timespan>");
                AppendFingerprintString(hasher, timeSpanValue.ToString("c", CultureInfo.InvariantCulture));
                return;
            case Guid guidValue:
                AppendFingerprintString(hasher, "<guid>");
                AppendFingerprintString(hasher, guidValue.ToString("D"));
                return;
            case JsonElement jsonElement:
                AppendFingerprintString(hasher, $"<json:{jsonElement.ValueKind}>");
                if (jsonElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    AppendFingerprintString(hasher, jsonElement.GetRawText());
                }
                return;
            case IFormattable formattable:
                AppendFingerprintString(hasher, $"<{value.GetType().FullName}>");
                AppendFingerprintString(hasher, formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty);
                return;
            default:
                AppendFingerprintString(hasher, $"<{value.GetType().FullName}>");
                AppendFingerprintString(hasher, value.ToString() ?? string.Empty);
                return;
        }
    }

    private static void AppendFingerprintString(IncrementalHash hasher, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        hasher.AppendData(BitConverter.GetBytes(bytes.Length));
        hasher.AppendData(bytes);
    }

    private void TouchDebugSession(Guid debugSessionId)
    {
        _debugSessionLastAccess[debugSessionId] = DateTime.UtcNow;
    }

    private void CleanupStaleDebugSessions(object? state)
    {
        try
        {
            var staleBefore = DateTime.UtcNow - DebugSessionTtl;
            foreach (var entry in _debugSessionLastAccess)
            {
                if (entry.Value < staleBefore)
                {
                    _ = ClearDebugCacheAsync(entry.Key);
                }
            }

            CleanupStaleExecutionStatuses(DateTime.UtcNow - ExecutionStatusTtl);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Debug] Failed to cleanup stale debug sessions.");
        }
    }

    private void CleanupStaleExecutionStatuses(DateTime staleBefore)
    {
        foreach (var entry in _executionStatuses)
        {
            if (entry.Value.IsExecuting)
            {
                continue;
            }

            if (entry.Value.CompletedAt is DateTime completedAt && completedAt < staleBefore)
            {
                _executionStatuses.TryRemove(entry.Key, out _);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // This service does not have a finalizer. Per-execution CancellationTokenSources are disposed
        // in the finally blocks of ExecuteFlowAsync / ExecuteFlowDebugAsync; Dispose tears down
        // the service-level cleanup timer and releases any unmanaged resources retained in debug cache.
        _debugCacheCleanupTimer.Dispose();
        lock (_debugCacheEvictionGate)
        {
            foreach (var key in _debugCache.Keys.ToList())
            {
                RemoveDebugCacheEntryUnderLock(key);
            }
        }
        _disposed = true;
    }

    private static OperatorExecutionResult CreateCanceledOperatorResult(Operator op, long executionTimeMs = 0)
    {
        return new OperatorExecutionResult
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            IsSuccess = false,
            ExecutionTimeMs = executionTimeMs,
            ErrorMessage = OperatorCanceledErrorMessage
        };
    }

    private static OperatorExecutionResult CreateSkippedOperatorResult(Operator op)
    {
        return new OperatorExecutionResult
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            IsSuccess = true,
            ExecutionTimeMs = 0,
            OutputData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        };
    }

    private static OperatorExecutionResult CreateInputPreparationFailureResult(Operator op, OperatorInputPreparationException ex)
    {
        return new OperatorExecutionResult
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            IsSuccess = false,
            ExecutionTimeMs = 0,
            ErrorMessage = $"{ex.Code}: {ex.Message}"
        };
    }

    private static OperatorDebugResult CreateSkippedDebugOperatorResult(Operator op, int executionOrder, bool isBreakpoint)
    {
        var now = DateTime.UtcNow;
        return new OperatorDebugResult
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            IsSuccess = true,
            ExecutionTimeMs = 0,
            ExecutionOrder = executionOrder,
            StartTime = now,
            EndTime = now,
            IsBreakpoint = isBreakpoint,
            InputSnapshot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
            OutputData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
            OutputSnapshot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        };
    }

    private static OperatorDebugResult CreateInputPreparationDebugFailureResult(
        Operator op,
        OperatorInputPreparationException ex,
        int executionOrder,
        bool isBreakpoint)
    {
        var now = DateTime.UtcNow;
        return new OperatorDebugResult
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            IsSuccess = false,
            ExecutionTimeMs = 0,
            ExecutionOrder = executionOrder,
            StartTime = now,
            EndTime = now,
            IsBreakpoint = isBreakpoint,
            ErrorMessage = $"{ex.Code}: {ex.Message}",
            InputSnapshot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
            OutputData = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
            OutputSnapshot = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        };
    }

    private static bool IsCanceledOperatorResult(OperatorExecutionResult result)
    {
        return string.Equals(result.ErrorMessage, OperatorCanceledErrorMessage, StringComparison.Ordinal);
    }

    private static async Task CancelLayerAsync(CancellationTokenSource layerCts)
    {
        try
        {
            await layerCts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    #endregion
}

