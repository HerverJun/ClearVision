// ForEachOperator.cs
// ForEach 子图执行机制 - Sprint 2 Task 2.1
// 支持 IoMode 双模式：Parallel（并行纯计算）/ Sequential（串行含 I/O）

using System.Collections.Concurrent;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// ForEach 子图执行算子 - 对集合中的每个元素执行子流程
///
/// 核心特性：
/// 1. IoMode=Parallel: 纯计算子图，使用 Parallel.ForEachAsync 并行执行
/// 2. IoMode=Sequential: 含 I/O 的串行子图，顺序执行保护硬件连接
///
/// 使用场景：
/// - 多目标检测后的逐条处理（如每个缺陷上报 MES）
/// - 批量 HTTP 校验
/// - 并行图像处理（滤波、裁剪等）
/// </summary>
[OperatorMeta(
    DisplayName = "ForEach 循环",
    Description = "对集合中的每个元素执行子图",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "loop",
    Version = "1.0.2"
)]
[OperatorGenerationDependency(typeof(ForEachCore))]
[AlgorithmInfo(
    Name = "受控权限快照绑定的集合迭代子图并行/串行调度",
    CoreApi = "NestedExecutionFlowCatalog + ExecutionAuthorityMatrix + Parallel.ForEachAsync / IFlowExecutionService.ExecuteWithSnapshotAsync",
    ImplementationStrategy = "校验外层不可变执行快照、子图哈希绑定与副作用能力清单（ExecutionCapabilityManifest），为每个迭代项注入 CurrentItem/CurrentIndex/TotalCount 独立作用域快照；Parallel 模式通过 Parallel.ForEachAsync 并发调度纯计算子图，Sequential 模式逐项串行调度含外部 I/O 子图，最终按原始顺序聚合各子图的 Result 输出与通过率。",
    TimeComplexity = "串行 O(N * T_sub)；并行理想 O((N / P) * T_sub)，N 为元素数，P 为最大并行度",
    TypicalLatency = "取决于集合规模 N、并行度及子图单次执行耗时",
    SpaceComplexity = "O(N + P * S_sub)，每并发迭代创建独立 DI Scope 与不可变子快照",
    SuitableUseCases = new[] { "多目标或多 ROI 检测后，对每个候选区域并行执行独立的几何测量或二次分类纯计算子图。", "在 Sequential 串行模式下对批量条码或缺陷记录逐条调用 HTTP/MES/PLC 通信子图，防止连接争用与报文交错。" },
    UnsuitableUseCases = new[] { "在未捕获受控外层执行快照（ExecutionAuthorityContext）的裸单算子直调环境中运行。", "子图包含未在外层流程能力清单中声明的越权外部副作用。" },
    KnownLimitations = new[] { "Items 必须是非 string 的可枚举集合；传入空集合时直接跳过子图加载并返回空结果列表与 AllPass=true。", "Parallel 模式总超时按 Timeout * Items.Count 计算，而 Sequential 模式按单次迭代 Timeout 独立计时；子图需输出名为 Result 的键才会被采集入 Results 列表（缺失时默认记为 false）。" }
)]
[InputPort("Items", "集合", PortDataType.Any, IsRequired = true, Description = "待遍历的输入集合（支持除 string 外的任意 IEnumerable），每个元素将作为 CurrentItem 注入子图。")]
[OutputPort("Results", "结果列表", PortDataType.Any, Description = "按迭代顺序收集的各子图输出 Result 字段列表（List<object>，子图未产出 Result 或失败时对应项为 false）。")]
[OperatorParam("IoMode", "执行模式", "enum", DefaultValue = "Parallel", Options = new[] { "Parallel|并行(纯计算)", "Sequential|串行(含通信)" }, Description = "子图调度策略：纯图像/数值计算选 Parallel 并发加速；子图内含 PLC/串口/HTTP/数据库等外部 I/O 时必选 Sequential 串行保护连接。")]
[OperatorParam("MaxParallelism", "最大并行度", "int", DefaultValue = 8, Min = 1, Max = 64, Description = "Parallel 并行模式下同时执行子图的最大并发度上限（1~64）；Sequential 模式下忽略此参数。")]
[OperatorParam("Timeout", "超时(ms)", "int", DefaultValue = 30000, Description = "单次迭代基准超时时间（毫秒，有效校验范围 1000~300000）；串行模式作用于单次迭代，并行模式乘以元素数作为批次总超时。")]
[OperatorParam("FailFast", "遇错即停", "bool", DefaultValue = true, Description = "为 true 时任一元素子图执行失败或抛异常即刻取消/中断后续尚未执行的迭代项。")]
public class ForEachOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ForEach;

    private readonly IServiceScopeFactory _serviceScopeFactory;

    public ForEachOperator(
        ILogger<ForEachOperator> logger,
        IServiceScopeFactory serviceScopeFactory) : base(logger)
    {
        _serviceScopeFactory = serviceScopeFactory ?? throw new ArgumentNullException(nameof(serviceScopeFactory));
    }

    protected override async Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        // 1. 获取输入集合并执行原位端口归一化
        if (inputs == null)
        {
            return OperatorExecutionOutput.Failure("ForEach 算子需要输入数据");
        }

        if (!ForEachCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return OperatorExecutionOutput.Failure(portError);
        }

        // 2. 在空集合短路之前统一执行严格参数校验（禁止静默钳制）
        if (!ForEachCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return OperatorExecutionOutput.Failure(paramError);
        }

        // 尝试获取 Items（支持任何列表类型）
        if (!inputs.TryGetValue(ForEachCore.ItemsPortName, out var itemsObj) || itemsObj == null)
        {
            return OperatorExecutionOutput.Failure("未提供 Items 输入");
        }

        // 解析输入集合 - 使用 object 泛型处理任何类型
        var items = ParseItems(itemsObj);
        if (items == null)
        {
            return OperatorExecutionOutput.Failure($"Items 必须是可枚举类型，实际类型: {itemsObj.GetType().Name}");
        }

        if (items.Count == 0)
        {
            return OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "Results", new List<object>() },
                { "Count", 0 },
                { "PassCount", 0 },
                { "AllPass", true },
                { "SuccessCount", 0 }
            });
        }

        var ioMode = parameters.IoMode;
        var maxParallelism = parameters.MaxParallelism;
        var orderResults = parameters.OrderResults;
        var failFast = parameters.FailFast;
        var timeoutMs = parameters.TimeoutMs;

        Logger.LogInformation("[ForEach] 开始执行: 项目数={Count}, IoMode={IoMode}, MaxParallelism={MaxParallelism}, FailFast={FailFast}",
            items.Count, ioMode, maxParallelism, failFast);

        // 3. 获取或加载子图
        if (!NestedExecutionFlowCatalog.TryResolveForEachSubGraph(
                @operator,
                out var subGraph,
                out var nestedFlowCode,
                out var nestedFlowMessage) ||
            subGraph == null)
        {
            return OperatorExecutionOutput.Failure($"{nestedFlowCode}: {nestedFlowMessage}");
        }

        if (!TryCreateNestedExecutionPlan(
                @operator,
                subGraph,
                out var executionPlan,
                out var authorityError) ||
            executionPlan == null)
        {
            return OperatorExecutionOutput.Failure(authorityError);
        }

        // 4. 根据 IoMode 执行
        try
        {
            var results = ioMode.Equals("Sequential", StringComparison.OrdinalIgnoreCase)
                ? await ExecuteSequentialAsync(items, executionPlan, timeoutMs, failFast, cancellationToken)
                : await ExecuteParallelAsync(items, executionPlan, maxParallelism, timeoutMs, failFast, orderResults, cancellationToken);

            var aggregateResult = BuildAggregateResult(results, orderResults);

            Logger.LogInformation("[ForEach] 执行完成: 成功={SuccessCount}/{Total}, AllPass={AllPass}",
                aggregateResult.SuccessCount, aggregateResult.Count, aggregateResult.AllPass);

            return OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "Results", aggregateResult.Results },
                { "Count", aggregateResult.Count },
                { "PassCount", aggregateResult.PassCount },
                { "AllPass", aggregateResult.AllPass },
                { "SuccessCount", aggregateResult.SuccessCount },
                { "FailureCount", aggregateResult.FailureCount },
                { "AllSucceeded", aggregateResult.AllSucceeded }
            });
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("[ForEach] 执行被取消");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[ForEach] 执行异常");
            return OperatorExecutionOutput.Failure($"ForEach 执行失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 解析输入为列表
    /// </summary>
    private List<object>? ParseItems(object itemsObj)
    {
        if (itemsObj is System.Collections.IEnumerable enumerable && itemsObj is not string)
        {
            return enumerable.Cast<object>().ToList();
        }
        return null;
    }

    /// <summary>
    /// 并行模式：适用于纯计算子图（测量、图像处理、AI推理）
    /// 各迭代项相互独立，无通信副作用
    /// </summary>
    private async Task<List<ForEachItemResult>> ExecuteParallelAsync(
        List<object> items,
        NestedExecutionPlan executionPlan,
        int maxParallelism,
        int timeoutMs,
        bool failFast,
        bool orderResults,
        CancellationToken cancellationToken)
    {
        var results = new ConcurrentBag<(int Index, ForEachItemResult Result)>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(ForEachCore.ComputeParallelBatchTimeout(timeoutMs, items.Count)); // 总超时（防溢出）

        Logger.LogDebug("[ForEach] 并行模式: MaxParallelism={MaxParallelism}", maxParallelism);

        var failFastTriggered = 0;
        try
        {
            await Parallel.ForEachAsync(
                items.Select((item, idx) => (item, idx)),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxParallelism,
                    CancellationToken = cts.Token
                },
                async (entry, ct) =>
                {
                    var (item, index) = entry;
                    try
                    {
                        var subResult = await ExecuteSubGraphAsync(
                            executionPlan,
                            BuildSubInputs(item, index, items.Count),
                            ct);

                        // 从 OutputData 中获取 Result 字段
                        var resultValue = subResult.OutputData?.GetValueOrDefault("Result") ?? false;

                        results.Add((index, new ForEachItemResult
                        {
                            Index = index,
                            Item = item,
                            Result = resultValue,
                            Success = subResult.IsSuccess,
                            ErrorMessage = subResult.ErrorMessage
                        }));

                        if (failFast && !subResult.IsSuccess)
                        {
                            Logger.LogWarning("[ForEach] FailFast 触发: 第 {Index} 项失败，取消后续执行", index);
                            Interlocked.Exchange(ref failFastTriggered, 1);
                            cts.Cancel();
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        if (Volatile.Read(ref failFastTriggered) == 0)
                        {
                            results.Add((index, new ForEachItemResult
                            {
                                Index = index,
                                Item = item,
                                Result = false,
                                Success = false,
                                ErrorMessage = "执行超时"
                            }));
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Logger.LogError(ex, "[ForEach] 第 {Index} 项执行异常", index);
                        results.Add((index, new ForEachItemResult
                        {
                            Index = index,
                            Item = item,
                            Result = false,
                            Success = false,
                            ErrorMessage = ex.Message
                        }));

                        if (failFast)
                        {
                            Interlocked.Exchange(ref failFastTriggered, 1);
                            cts.Cancel();
                        }
                    }
                });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Parallel.ForEachAsync 因内部 FailFast 或批次超时而取消时，返回已收集的子项结果而非向上误抛外部取消异常
            Logger.LogWarning("[ForEach] 并行执行因 {Reason} 提前结束",
                Volatile.Read(ref failFastTriggered) != 0 ? "FailFast" : "批次超时");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return results.Select(r => r.Result).ToList();
    }

    /// <summary>
    /// 串行模式：适用于含通信算子的子图（逐条 HTTP 校验、逐个上报 MES）
    /// 保证对外部设备的访问严格串行，防止连接耗尽和报文错乱
    /// 牺牲并发性能换取正确性
    /// </summary>
    private async Task<List<ForEachItemResult>> ExecuteSequentialAsync(
        List<object> items,
        NestedExecutionPlan executionPlan,
        int timeoutMs,
        bool failFast,
        CancellationToken cancellationToken)
    {
        var results = new List<ForEachItemResult>();

        Logger.LogDebug("[ForEach] 串行模式: 共 {Count} 项", items.Count);

        foreach (var (item, index) in items.Select((item, idx) => (item, idx)))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);

                var subResult = await ExecuteSubGraphAsync(
                    executionPlan,
                    BuildSubInputs(item, index, items.Count),
                    linkedCts.Token);

                // 从 OutputData 中获取 Result 字段
                var resultValue = subResult.OutputData?.GetValueOrDefault("Result") ?? false;

                results.Add(new ForEachItemResult
                {
                    Index = index,
                    Item = item,
                    Result = resultValue,
                    Success = subResult.IsSuccess,
                    ErrorMessage = subResult.ErrorMessage
                });

                // 串行模式下 FailFast 语义：任一子图失败即立刻中断
                if (failFast && !subResult.IsSuccess)
                {
                    Logger.LogWarning("[ForEach] FailFast 触发(串行模式): 第 {Index} 项失败，中断执行", index);
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                // 超时或其他取消，记录并继续或中断
                results.Add(new ForEachItemResult
                {
                    Index = index,
                    Item = item,
                    Result = false,
                    Success = false,
                    ErrorMessage = "执行超时"
                });

                if (failFast)
                {
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "[ForEach] 第 {Index} 项执行异常", index);
                results.Add(new ForEachItemResult
                {
                    Index = index,
                    Item = item,
                    Result = false,
                    Success = false,
                    ErrorMessage = ex.Message
                });

                if (failFast)
                {
                    break;
                }
            }
        }

        return results;
    }

    /// <summary>
    /// 执行子图
    /// </summary>
    private async Task<FlowExecutionResult> ExecuteSubGraphAsync(
        NestedExecutionPlan executionPlan,
        Dictionary<string, object> inputs,
        CancellationToken cancellationToken)
    {
        // Each iteration receives a fresh immutable snapshot while retaining
        // the outer run/session identity used by stateful child operators.
        var childSnapshot = executionPlan.CreateSnapshot();
        using var scope = _serviceScopeFactory.CreateScope();
        var flowExecution = scope.ServiceProvider.GetRequiredService<IFlowExecutionService>();
        var projectVarAccessor = scope.ServiceProvider.GetService<IProjectVariableExecutionContextAccessor>();
        var outerProjectVarContext = projectVarAccessor?.Current;
        using var readOnlyProjectVarScope = outerProjectVarContext != null
            ? projectVarAccessor!.BeginScope(outerProjectVarContext.CreateNestedReadOnlyScope())
            : null;

        return await flowExecution.ExecuteWithSnapshotAsync(
            childSnapshot,
            inputs,
            enableParallel: false,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// 构建子图输入数据
    /// </summary>
    private static Dictionary<string, object> BuildSubInputs(
        object item, int index, int total)
    {
        return new Dictionary<string, object>
        {
            ["CurrentItem"] = PreserveFlowValue(item),
            ["CurrentIndex"] = index,
            ["TotalCount"] = total
        };
    }

    /// <summary>
    /// 聚合结果
    /// </summary>
    private static AggregateResult BuildAggregateResult(List<ForEachItemResult> results, bool orderResults)
    {
        var ordered = orderResults
            ? results.OrderBy(r => r.Index).ToList()
            : results;

        return new AggregateResult
        {
            Results = ordered.Select(r => r.Result).ToList(),
            Count = ordered.Count,
            PassCount = ordered.Count(r => r.Result is true),
            AllPass = ordered.All(r => r.Result is true),
            SuccessCount = ordered.Count(r => r.Success),
            FailureCount = ordered.Count(r => !r.Success),
            AllSucceeded = ordered.All(r => r.Success)
        };
    }

    private static bool TryCreateNestedExecutionPlan(
        Operator forEach,
        OperatorFlow requestedSubGraph,
        out NestedExecutionPlan? plan,
        out string error)
    {
        plan = null;
        var authorityScope = ExecutionAuthorityContext.Current;
        var outerSnapshot = authorityScope?.CapturedSnapshot;
        if (outerSnapshot == null)
        {
            error = "ADMISSION_NESTED_EXECUTION_AUTHORITY_REQUIRED: ForEach child graphs require a governed outer execution snapshot.";
            return false;
        }

        var boundOperators = outerSnapshot.CreateExecutionFlow().Operators
            .Where(item => item.Id == forEach.Id && item.Type == OperatorType.ForEach)
            .ToArray();
        if (boundOperators.Length != 1 ||
            ComputeOperatorHash(boundOperators[0]) != ComputeOperatorHash(forEach) ||
            !NestedExecutionFlowCatalog.TryResolveForEachSubGraph(
                boundOperators[0],
                out var boundSubGraph,
                out _,
                out _) ||
            boundSubGraph == null ||
            !string.Equals(
                ExecutionFlowIdentity.ComputeFlowHash(boundSubGraph),
                ExecutionFlowIdentity.ComputeFlowHash(requestedSubGraph),
                StringComparison.Ordinal))
        {
            error = "ADMISSION_NESTED_FLOW_NOT_BOUND: The ForEach operator or child graph differs from the immutable outer snapshot.";
            return false;
        }

        var frozenSubGraph = ExecutionFlowIdentity.CloneFlow(boundSubGraph);
        ExecutionCapabilityManifest childCapabilities;
        try
        {
            childCapabilities = ExecutionCapabilityManifest.Derive(
                frozenSubGraph,
                outerSnapshot.CapabilityManifest.IsExplicit);
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return false;
        }

        var undeclaredCapabilities =
            childCapabilities.Capabilities & ~outerSnapshot.CapabilityManifest.Capabilities;
        if (undeclaredCapabilities != ExecutionSideEffect.None)
        {
            error = $"ADMISSION_NESTED_CAPABILITY_NOT_DECLARED: The child graph requires undeclared capabilities '{undeclaredCapabilities}'.";
            return false;
        }

        IReadOnlyDictionary<string, string> scopedBindings;
        try
        {
            if (!ExecutionResourceBindingManifest.TryScopeToFlow(
                    frozenSubGraph,
                    outerSnapshot.ResourceBindings,
                    out scopedBindings,
                    out var resourceCode,
                    out var resourceMessage))
            {
                error = $"{resourceCode}: {resourceMessage}";
                return false;
            }
        }
        catch (InvalidOperationException ex)
        {
            error = ex.Message;
            return false;
        }

        var childBindings = scopedBindings.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal);
        if (outerSnapshot.Source == ExecutionSnapshotSource.Draft)
        {
            childBindings["FlowHash"] = ExecutionFlowIdentity.ComputeFlowHash(frozenSubGraph);
        }

        plan = new NestedExecutionPlan(
            outerSnapshot,
            frozenSubGraph,
            childCapabilities,
            childBindings);

        var authority = ExecutionAuthorityMatrix.Validate(plan.CreateSnapshot());
        if (!authority.Allowed)
        {
            plan = null;
            error = $"{authority.Code}: {authority.Message}";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static string ComputeOperatorHash(Operator @operator)
    {
        var flow = new OperatorFlow("ForEachAuthorityIdentity");
        flow.Operators.Add(@operator);
        return ExecutionFlowIdentity.ComputeFlowHash(flow);
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ForEachCore.ValidateParameters(@operator);
    }

    private sealed class NestedExecutionPlan(
        ExecutionSnapshot outerSnapshot,
        OperatorFlow frozenSubGraph,
        ExecutionCapabilityManifest capabilityManifest,
        IReadOnlyDictionary<string, string> resourceBindings)
    {
        public ExecutionSnapshot CreateSnapshot() => new(
            outerSnapshot.ProjectId,
            frozenSubGraph,
            outerSnapshot.PersistenceRevision,
            outerSnapshot.Source,
            outerSnapshot.RunMode,
            resourceBindings,
            runtimePackageId: outerSnapshot.RuntimePackageId,
            shadowRole: outerSnapshot.ShadowRole,
            globalVariables: outerSnapshot.CreateGlobalVariables(),
            principal: outerSnapshot.Principal,
            capabilityManifest: capabilityManifest,
            expectedProjectRevision: outerSnapshot.ExpectedProjectRevision,
            confirmationId: outerSnapshot.ConfirmationId,
            auditId: outerSnapshot.AuditId,
            sessionId: outerSnapshot.SessionId,
            runId: outerSnapshot.RunId);
    }

    /// <summary>
    /// 单个迭代项的执行结果
    /// </summary>
    private class ForEachItemResult
    {
        public int Index { get; set; }
        public object Item { get; set; } = null!;
        public object Result { get; set; } = false;
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
    }

    /// <summary>
    /// 聚合结果
    /// </summary>
    private class AggregateResult
    {
        public List<object> Results { get; set; } = new();
        public int Count { get; set; }
        public int PassCount { get; set; }
        public bool AllPass { get; set; }
        public int SuccessCount { get; set; }
        public int FailureCount { get; set; }
        public bool AllSucceeded { get; set; }
    }
}
