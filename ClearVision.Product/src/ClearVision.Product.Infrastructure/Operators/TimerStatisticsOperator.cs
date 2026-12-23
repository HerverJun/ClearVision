// TimerStatisticsOperator.cs
// 计时统计算子
// 统计流程或算子的耗时并输出指标
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "计时统计",
    Description = "统计耗时和周期时间。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "timer",
    Keywords = new[] { "timer", "elapsed", "cycle time", "ct", "statistics" },
    Version = "1.1.0"
)]
[OperatorGenerationDependency(typeof(TimerStatisticsCore))]
[OperatorGenerationDependency(typeof(StatisticsCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs")]
[AlgorithmInfo(
    Name = "基于 Stopwatch、Neumaier 补偿累加与实例状态隔离的触发周期计时统计",
    CoreApi = "TimerStatisticsCore / TimerStatisticsStore / System.Diagnostics.Stopwatch / ExecutionStateKey",
    ImplementationStrategy = "前置严格执行 Trigger 端口原位大小写归一化与重键冲突拦截，拒绝非有限浮点 Trigger 与非法/越界参数（零静默夹紧）；按 ExecutionStateKey 隔离维护独立 Stopwatch 状态机，Cumulative 模式使用 Neumaier 补偿求和累加总耗时与平均节拍（CT）并校验输出有限性，TTL 清理采用无锁原子时间戳快照 + 单条目锁双检 + 条件 TryRemove。",
    TimeComplexity = "单次计时 O(1)；附带惰性扫描过期实例状态 O(M)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1) 每算子实例",
    SuitableUseCases = new[] { "在线测量工作流相邻两次循环触发之间的产线节拍时间（Cycle Time）与平均吞吐耗时。", "按固定批次间隔（ResetInterval）统计阶段性总耗时与平均间隔。" },
    UnsuitableUseCases = new[] { "测量单个算子内部执行耗时（本算子测量的是该节点前后两次被调用的时间差，首次调用恒为 0）。", "需要持久化跨会话节拍日志的审计归档。" },
    KnownLimitations = new[] { "首次执行（或 Reset=true 清空状态后的首次执行）因尚无前序参考时刻，ElapsedMs 固定输出 0。", "当 Reset=true 时本次执行直接移除状态并返回全 0 计数，需恢复为 false 后才重新开始计时。" }
)]
[InputPort("Trigger", "触发信号", PortDataType.Any, IsRequired = false, Description = "可选上游触发数据；连接后确保算子按数据流顺序触发，并将原值透传至输出字典 Trigger 键。")]
[OutputPort("ElapsedMs", "单次间隔(ms)", PortDataType.Float, Description = "距该节点上一次触发所经过的时间间隔（毫秒）；首次触发或重置当次输出 0。")]
[OutputPort("TotalMs", "累计耗时(ms)", PortDataType.Float, Description = "Cumulative 模式下累计的总间隔毫秒数；SingleShot 模式下等于本次 ElapsedMs。")]
[OutputPort("AverageMs", "平均间隔(ms)", PortDataType.Float, Description = "Cumulative 模式下累计总耗时除以触发次数的平均周期（毫秒）；SingleShot 模式下等于 ElapsedMs。")]
[OutputPort("Count", "触发次数", PortDataType.Integer, Description = "Cumulative 模式下的当前周期累计触发次数（含首次启动帧）；SingleShot 模式下恒为 1，重置当次为 0。")]
[OperatorParam("Mode", "Mode", "enum", DefaultValue = "SingleShot", Options = new[] { "SingleShot|单次间隔", "Cumulative|累计统计" }, Description = "计时统计模式：SingleShot 仅输出相邻两次触发间隔，Cumulative 持续累加总耗时与平均节拍。")]
[OperatorParam("ResetInterval", "Reset Interval", "int", DefaultValue = 0, Min = 0, Max = 1000000, Description = "Cumulative 模式下的自动清零周期次数（0~1000000）；填 0 表示不自动清零，达到设定次数当帧输出后归零。")]
[OperatorParam("StateTtlMinutes", "State TTL Minutes", "int", DefaultValue = 120, Min = 0, Max = 10080, Description = "计时器内存状态的空闲保留时长（分钟，0~10080），超时未访问的其他实例状态将被自动清理。")]
[OperatorParam("Reset", "Reset History", "bool", DefaultValue = false, Description = "为 true 时立即移除当前节点的计时器历史状态并输出全零统计结果。")]
public class TimerStatisticsOperator : OperatorBase
{
    private readonly TimerStatisticsCore.TimerStatisticsStore _store = new();

    public override OperatorType OperatorType => OperatorType.TimerStatistics;

    public TimerStatisticsOperator(ILogger<TimerStatisticsOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TimerStatisticsCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(normalizeError));
        }

        if (!TimerStatisticsCore.TryValidateTriggerInput(inputs, out var triggerError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(triggerError));
        }

        if (!TimerStatisticsCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var nowUtc = DateTime.UtcNow;
        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);

        if (!_store.TryRecord(stateKey, parameters, nowUtc, out var snapshot, out var recordError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(recordError));
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateOutput(
            snapshot.ElapsedMs,
            snapshot.TotalMs,
            snapshot.AverageMs,
            snapshot.Count,
            stateKey,
            parameters.StateTtlMinutes,
            snapshot.ResetApplied,
            inputs)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return TimerStatisticsCore.TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    private Dictionary<string, object> CreateOutput(
        double elapsedMs,
        double totalMs,
        double averageMs,
        int count,
        ExecutionStateKey stateKey,
        int stateTtlMinutes,
        bool resetApplied,
        Dictionary<string, object>? inputs)
    {
        var output = new Dictionary<string, object>
        {
            { "ElapsedMs", elapsedMs },
            { "TotalMs", totalMs },
            { "AverageMs", averageMs },
            { "Count", count },
            { "StateScope", "Project/Session/Flow/Run/Operator" },
            { "StateKey", stateKey.ToString() },
            { "StateTtlMinutes", stateTtlMinutes },
            { "ResetApplied", resetApplied },
            { "Diagnostics", new Dictionary<string, object>
                {
                    { "StateScope", "Project/Session/Flow/Run/Operator" },
                    { "StateStorage", "InMemoryByExecutionStateKey" },
                    { "StateTtlMinutes", stateTtlMinutes },
                    { "ResetApplied", resetApplied }
                }
            }
        };

        if (inputs != null && inputs.TryGetValue(TimerStatisticsCore.TriggerPortName, out var trigger))
        {
            if (trigger is ImageWrapper triggerImage)
            {
                triggerImage.AddRef();
            }

            output[TimerStatisticsCore.TriggerPortName] = trigger;
        }

        return output;
    }
}

