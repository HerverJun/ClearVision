// StatisticsOperator.cs
// 统计算子
// 对输入数据执行统计聚合与指标输出
// 作者：蘅芜君
using System.Collections.Concurrent;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "统计分析",
    Description = "基于滚动历史计算均值、标准差和 Cpk 统计结果。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "stats",
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "基于单调双端队列与增量平方和的滚动窗口 SPC 过程能力统计",
    CoreApi = "ExecutionStateKey 状态隔离 + 单调链表 O(1) 极值维护 + 样本标准差与 Cp/Cpk 计算",
    ImplementationStrategy = "按算子实例 ID 维护线程安全的滑动窗口队列、累加和/平方和及单调极值候选链表，O(1) 均摊更新均值、无偏样本标准差与极值；当同时配置 USL/LSL 且样本数 >= 2、标准差 > 0 时计算 Cpk 并以 1.33 判定过程能力，后台定期清理过期 TTL 状态。",
    TimeComplexity = "单次样本更新均摊 O(1)；触发每 5 分钟一次的过期状态扫描时 O(M)",
    TypicalLatency = "< 0.1 ms",
    SpaceComplexity = "O(W)，W 为滚动窗口容量 WindowSize",
    SuitableUseCases = new[] { "产线关键尺寸在线 SPC 滚动监控、均值漂移跟踪与 Cpk 过程能力实时评估。", "长周期连续检测下的滑动窗口极值与波动率（样本标准差）统计。" },
    UnsuitableUseCases = new[] { "需要跨进程重启持久化的历史统计（内存状态在应用重启后清空）。", "超大窗口且数值量级极高但波动极微小时的高精度方差分析（一趟平方和公式存在浮点灾难性抵消风险）。" },
    KnownLimitations = new[] { "仅当同时配置合法 USL > LSL、样本数 Count >= 2 且 StdDev > 0 时，输出字典中才会包含 Cpk 与 IsCapable 字段。", "Reset 参数若保持为 true，每次执行都会先清空历史队列，导致窗口样本数始终为 1 且无法产出 Cpk。" }
)]
[InputPort("Value", "输入数值", PortDataType.Float, IsRequired = true, Description = "当前检测周期追加进滚动统计窗口的样本测量数值。")]
[OutputPort("Mean", "Mean", PortDataType.Float, Description = "当前滑动窗口内所有有效历史样本的算术平均值。")]
[OutputPort("StdDev", "标准差", PortDataType.Float, Description = "当前滑动窗口样本的无偏样本标准差（分母为 N-1）；单样本时输出 0。")]
[OutputPort("Count", "样本数", PortDataType.Integer, Description = "当前滑动窗口内累计的有效样本数量（不超过 WindowSize）。")]
[OutputPort("Min", "最小值", PortDataType.Float, Description = "当前滑动窗口内历史样本的最小值。")]
[OutputPort("Max", "最大值", PortDataType.Float, Description = "当前滑动窗口内历史样本的最大值。")]
[OutputPort("Cpk", "Cpk指数", PortDataType.Float, Description = "制程能力指数 min(CPU, CPL)，四舍五入保留 4 位小数；未同时配置 USL/LSL 或样本不足/零方差时不输出此键。")]
[OutputPort("IsCapable", "过程能力达标", PortDataType.Boolean, Description = "制程能力是否达标（Cpk >= 1.33 时为 true）；仅在成功计算出 Cpk 时包含此输出键。")]
[OperatorParam("USL", "Upper Specification Limit", "double", DefaultValue = "", Description = "可选规格上限（需严格大于 LSL）；仅当 USL 与 LSL 同时配置且有效样本数 >= 2 时计算 Cpk。")]
[OperatorParam("LSL", "Lower Specification Limit", "double", DefaultValue = "", Description = "可选规格下限（需严格小于 USL）；仅当 USL 与 LSL 同时配置且有效样本数 >= 2 时计算 Cpk。")]
[OperatorParam("WindowSize", "Window Size", "int", DefaultValue = 1000, Min = 2, Max = 50000, Description = "滚动历史统计窗口保留的最大样本容量（范围 2~50000），超出后按先进先出淘汰最旧样本。")]
[OperatorParam("StateTtlMinutes", "State TTL Minutes", "int", DefaultValue = 120, Min = 1, Max = 10080, Description = "算子内存统计状态的空闲存活时长（分钟，范围 1~10080），超时未触发将被后台自动回收。")]
[OperatorParam("Reset", "Reset History", "bool", DefaultValue = false, Description = "为 true 时在写入本次样本前先清空该节点的全部滚动历史累计数据。")]
public class StatisticsOperator : OperatorBase
{
    private static readonly ConcurrentDictionary<ExecutionStateKey, RollingHistoryState> HistoryByScope = new();
    private static readonly object CleanupSync = new();
    private static DateTime _lastCleanupUtc = DateTime.MinValue;
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromMinutes(5);

    public override OperatorType OperatorType => OperatorType.Statistics;

    public StatisticsOperator(ILogger<StatisticsOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputValue<double>(inputs, "Value", out var value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input Value is required."));
        }

        var usl = GetOptionalDoubleParam(@operator, "USL");
        var lsl = GetOptionalDoubleParam(@operator, "LSL");
        var windowSize = GetIntParam(@operator, "WindowSize", 1000, min: 2, max: 50_000);
        var stateTtlMinutes = GetIntParam(@operator, "StateTtlMinutes", 120, min: 1, max: 10_080);
        var reset = GetBoolParam(@operator, "Reset", false);
        var nowUtc = DateTime.UtcNow;

        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);
        var state = HistoryByScope.GetOrAdd(stateKey, _ => new RollingHistoryState());

        RollingStatisticsSnapshot snapshot;
        lock (state.SyncRoot)
        {
            if (reset)
            {
                state.Clear();
            }

            state.Add(value, windowSize);
            state.LastTouchedUtc = nowUtc;
            state.Ttl = TimeSpan.FromMinutes(stateTtlMinutes);
            snapshot = state.Snapshot();
        }

        TryCleanupStaleStates(nowUtc);

        var count = snapshot.Count;
        var mean = snapshot.Mean;
        var min = snapshot.Min;
        var max = snapshot.Max;
        var stdDev = snapshot.StdDev;

        var output = new Dictionary<string, object>
        {
            { "Mean", mean },
            { "StdDev", stdDev },
            { "Count", count },
            { "Min", min },
            { "Max", max },
            { "Range", max - min },
            { "WindowSize", windowSize },
            { "StateTtlMinutes", stateTtlMinutes }
        };

        if (usl.HasValue && lsl.HasValue && count >= 2 && stdDev > 0)
        {
            var cp = (usl.Value - lsl.Value) / (6.0 * stdDev);
            var cpu = (usl.Value - mean) / (3.0 * stdDev);
            var cpl = (mean - lsl.Value) / (3.0 * stdDev);
            var cpk = Math.Min(cpu, cpl);

            output["Cp"] = Math.Round(cp, 4);
            output["Cpk"] = Math.Round(cpk, 4);
            output["CPU"] = Math.Round(cpu, 4);
            output["CPL"] = Math.Round(cpl, 4);
            output["USL"] = usl.Value;
            output["LSL"] = lsl.Value;
            output["IsCapable"] = cpk >= 1.33;
        }

        Logger.LogDebug(
            "[Statistics] Operator={OperatorId}, Count={Count}, Mean={Mean:F4}, StdDev={StdDev:F4}",
            @operator.Id,
            count,
            mean,
            stdDev);

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var usl = GetOptionalDoubleParam(@operator, "USL");
        var lsl = GetOptionalDoubleParam(@operator, "LSL");

        if (usl.HasValue && lsl.HasValue && usl.Value <= lsl.Value)
        {
            return ValidationResult.Invalid("USL must be greater than LSL.");
        }

        var windowSize = GetIntParam(@operator, "WindowSize", 1000);
        if (windowSize < 2 || windowSize > 50_000)
        {
            return ValidationResult.Invalid("WindowSize must be between 2 and 50000.");
        }

        var stateTtlMinutes = GetIntParam(@operator, "StateTtlMinutes", 120);
        if (stateTtlMinutes < 1 || stateTtlMinutes > 10_080)
        {
            return ValidationResult.Invalid("StateTtlMinutes must be between 1 and 10080.");
        }

        return ValidationResult.Valid();
    }

    private static void TryCleanupStaleStates(DateTime nowUtc)
    {
        if ((nowUtc - _lastCleanupUtc) < CleanupInterval)
        {
            return;
        }

        lock (CleanupSync)
        {
            if ((nowUtc - _lastCleanupUtc) < CleanupInterval)
            {
                return;
            }

            foreach (var entry in HistoryByScope)
            {
                var shouldRemove = false;
                var state = entry.Value;
                lock (state.SyncRoot)
                {
                    shouldRemove = state.LastTouchedUtc < nowUtc - state.Ttl;
                }

                if (shouldRemove)
                {
                    HistoryByScope.TryRemove(entry.Key, out _);
                }
            }

            _lastCleanupUtc = nowUtc;
        }
    }

    private static double? GetOptionalDoubleParam(Operator @operator, string name)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value == null)
        {
            return null;
        }

        return double.TryParse(param.Value.ToString(), out var value) ? value : null;
    }

    private readonly record struct RollingStatisticsSnapshot(
        int Count,
        double Mean,
        double StdDev,
        double Min,
        double Max);

    private sealed class RollingHistoryState
    {
        public object SyncRoot { get; } = new();

        private readonly Queue<double> _values = new();
        private readonly LinkedList<double> _minCandidates = new();
        private readonly LinkedList<double> _maxCandidates = new();
        private double _sum;
        private double _sumSquares;

        public DateTime LastTouchedUtc { get; set; } = DateTime.UtcNow;

        public TimeSpan Ttl { get; set; } = TimeSpan.FromMinutes(120);

        public void Add(double value, int windowSize)
        {
            _values.Enqueue(value);
            _sum += value;
            _sumSquares += value * value;

            while (_minCandidates.Last != null && _minCandidates.Last.Value > value)
            {
                _minCandidates.RemoveLast();
            }

            _minCandidates.AddLast(value);

            while (_maxCandidates.Last != null && _maxCandidates.Last.Value < value)
            {
                _maxCandidates.RemoveLast();
            }

            _maxCandidates.AddLast(value);

            while (_values.Count > windowSize)
            {
                RemoveOldest();
            }
        }

        public void Clear()
        {
            _values.Clear();
            _minCandidates.Clear();
            _maxCandidates.Clear();
            _sum = 0.0;
            _sumSquares = 0.0;
        }

        public RollingStatisticsSnapshot Snapshot()
        {
            var count = _values.Count;
            if (count == 0)
            {
                return new RollingStatisticsSnapshot(0, 0.0, 0.0, 0.0, 0.0);
            }

            var mean = _sum / count;
            var variance = count > 1
                ? (_sumSquares - (_sum * _sum / count)) / (count - 1)
                : 0.0;
            return new RollingStatisticsSnapshot(
                count,
                mean,
                Math.Sqrt(Math.Max(0.0, variance)),
                _minCandidates.First!.Value,
                _maxCandidates.First!.Value);
        }

        private void RemoveOldest()
        {
            var removed = _values.Dequeue();
            _sum -= removed;
            _sumSquares -= removed * removed;

            if (_minCandidates.First != null && _minCandidates.First.Value.Equals(removed))
            {
                _minCandidates.RemoveFirst();
            }

            if (_maxCandidates.First != null && _maxCandidates.First.Value.Equals(removed))
            {
                _maxCandidates.RemoveFirst();
            }
        }
    }
}
