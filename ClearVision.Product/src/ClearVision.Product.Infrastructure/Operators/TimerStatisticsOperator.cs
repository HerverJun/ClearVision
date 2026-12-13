// TimerStatisticsOperator.cs
// 计时统计算子
// 统计流程或算子的耗时并输出指标
// 作者：蘅芜君
using System.Collections.Concurrent;
using System.Diagnostics;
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
    Version = "1.0.2"
)]
[AlgorithmInfo(
    Name = "基于 Stopwatch 与实例状态隔离的触发周期计时统计",
    CoreApi = "System.Diagnostics.Stopwatch + ExecutionStateKey 内存状态表 + TTL 过期清理",
    ImplementationStrategy = "按算子实例 ID 维护独立 Stopwatch 状态机：首次触发启动计时器并输出 0ms，后续每次触发读取距上次触发的间隔毫秒数并重启秒表；在 Cumulative 模式下累加总耗时与平均节拍（CT），支持按定长次数自动归零或手动重置。",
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
    private readonly ConcurrentDictionary<ExecutionStateKey, TimerState> _states = new();

    public override OperatorType OperatorType => OperatorType.TimerStatistics;

    public TimerStatisticsOperator(ILogger<TimerStatisticsOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var mode = GetStringParam(@operator, "Mode", "SingleShot");
        if (!IsValidMode(mode))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Mode must be SingleShot or Cumulative"));
        }

        var resetInterval = GetIntParam(@operator, "ResetInterval", 0);
        if (resetInterval < 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ResetInterval must be >= 0"));
        }

        if (resetInterval > 1_000_000)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ResetInterval must be <= 1000000"));
        }

        var stateTtlMinutes = GetIntParam(@operator, "StateTtlMinutes", 120, min: 0, max: 10_080);
        var reset = GetBoolParam(@operator, "Reset", false);
        var nowUtc = DateTime.UtcNow;
        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);
        CleanupStaleStates(nowUtc, stateKey);

        if (reset)
        {
            _states.TryRemove(stateKey, out _);
            return Task.FromResult(OperatorExecutionOutput.Success(CreateOutput(
                elapsedMs: 0,
                totalMs: 0,
                averageMs: 0,
                count: 0,
                stateKey,
                stateTtlMinutes,
                resetApplied: true,
                inputs)));
        }

        double elapsedMs;
        double totalMs;
        double averageMs;
        int count;
        var state = _states.GetOrAdd(stateKey, static _ => new TimerState());

        lock (state.SyncRoot)
        {
            if (!state.Started)
            {
                state.IntervalStopwatch.Start();
                state.Started = true;
                elapsedMs = 0;
            }
            else
            {
                elapsedMs = state.IntervalStopwatch.Elapsed.TotalMilliseconds;
                state.IntervalStopwatch.Restart();
            }

            if (mode.Equals("Cumulative", StringComparison.OrdinalIgnoreCase))
            {
                state.Count++;
                state.TotalMs += elapsedMs;

                totalMs = state.TotalMs;
                count = state.Count;
                averageMs = state.Count > 0 ? state.TotalMs / state.Count : 0;

                if (resetInterval > 0 && state.Count >= resetInterval)
                {
                    state.Count = 0;
                    state.TotalMs = 0;
                    state.IntervalStopwatch.Restart();
                }
            }
            else
            {
                totalMs = elapsedMs;
                averageMs = elapsedMs;
                count = 1;
            }

            state.LastTouchedUtc = nowUtc;
            state.Ttl = TimeSpan.FromMinutes(stateTtlMinutes);
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateOutput(
            elapsedMs,
            totalMs,
            averageMs,
            count,
            stateKey,
            stateTtlMinutes,
            resetApplied: false,
            inputs)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "Mode", "SingleShot");
        if (!IsValidMode(mode))
        {
            return ValidationResult.Invalid("Mode must be SingleShot or Cumulative");
        }

        var resetInterval = GetIntParam(@operator, "ResetInterval", 0);
        if (resetInterval < 0)
        {
            return ValidationResult.Invalid("ResetInterval must be >= 0");
        }

        if (resetInterval > 1_000_000)
        {
            return ValidationResult.Invalid("ResetInterval must be <= 1000000");
        }

        var stateTtlMinutes = GetIntParam(@operator, "StateTtlMinutes", 120);
        if (stateTtlMinutes < 0 || stateTtlMinutes > 10_080)
        {
            return ValidationResult.Invalid("StateTtlMinutes must be between 0 and 10080.");
        }

        return ValidationResult.Valid();
    }

    private static bool IsValidMode(string mode)
    {
        return mode.Equals("SingleShot", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("Cumulative", StringComparison.OrdinalIgnoreCase);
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

        if (inputs != null && inputs.TryGetValue("Trigger", out var trigger))
        {
            if (trigger is ImageWrapper triggerImage)
            {
                triggerImage.AddRef();
            }

            output["Trigger"] = trigger;
        }

        return output;
    }

    private void CleanupStaleStates(DateTime nowUtc, ExecutionStateKey currentStateKey)
    {
        foreach (var entry in _states)
        {
            if (entry.Key == currentStateKey)
            {
                continue;
            }

            var shouldRemove = false;
            lock (entry.Value.SyncRoot)
            {
                shouldRemove = entry.Value.LastTouchedUtc <= nowUtc - entry.Value.Ttl;
            }

            if (shouldRemove)
            {
                _states.TryRemove(entry.Key, out _);
            }
        }
    }

    private sealed class TimerState
    {
        public object SyncRoot { get; } = new();
        public Stopwatch IntervalStopwatch { get; } = new();
        public bool Started { get; set; }
        public double TotalMs { get; set; }
        public int Count { get; set; }
        public DateTime LastTouchedUtc { get; set; } = DateTime.UtcNow;
        public TimeSpan Ttl { get; set; } = TimeSpan.FromMinutes(120);
    }
}

