// StatisticsOperator.cs
// 统计算子
// 对输入数据执行统计聚合与指标输出
// 作者：蘅芜君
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
    Version = "1.1.0"
)]
[OperatorGenerationDependency(typeof(StatisticsCore))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Services/ExecutionAuthorityContext.cs")]
[AlgorithmInfo(
    Name = "基于平移双遍 Neumaier 补偿求和的滚动窗口 SPC 过程能力统计",
    CoreApi = "StatisticsCore / RollingStatisticsStore / ExecutionStateKey",
    ImplementationStrategy = "前置严格执行输入端口原位大小写归一化与重键冲突拦截，并使用 InvariantCulture 严格校验 USL/LSL、WindowSize、StateTtlMinutes、Reset 与输入 Value（拒绝非有限值、bool 与越界参数，零静默夹紧）；按 ExecutionStateKey 隔离维护滑动窗口缓冲，基于首样本平移双遍 Neumaier 补偿求和计算均值、无偏样本标准差与极值，彻底消除大偏移滑窗淘汰漂移与负方差 NaN；仅当同时配置合法 USL > LSL、Count >= 2 且 StdDev > 0 时计算并校验有限的 Cp/Cpk 指标。TTL 清理采用无锁时间戳快照 + 单条目锁双检 + 条件 TryRemove，杜绝锁序反转。",
    TimeComplexity = "单次样本更新与统计快照 O(W)，W 为当前窗口有效样本数（<= WindowSize）",
    TypicalLatency = "< 0.1 ms",
    SpaceComplexity = "O(W)，W 为滚动窗口容量 WindowSize",
    SuitableUseCases = new[] { "产线关键尺寸在线 SPC 滚动监控、均值漂移跟踪与 Cpk 过程能力实时评估。", "高偏移量级微波动场景（如 1e12 + delta）下的高精度滑动窗口方差统计。" },
    UnsuitableUseCases = new[] { "需要跨进程重启持久化的历史统计（内存状态在应用重启后清空）。" },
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
    private static readonly StatisticsCore.RollingStatisticsStore Store = new(TimeSpan.FromMinutes(5));

    public override OperatorType OperatorType => OperatorType.Statistics;

    public StatisticsOperator(ILogger<StatisticsOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!StatisticsCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(normalizeError));
        }

        if (!StatisticsCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!StatisticsCore.TryParseInputValue(inputs, out var value, out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        var nowUtc = DateTime.UtcNow;
        var stateKey = ExecutionStateKey.ForOperator(@operator.Id);
        var snapshot = Store.RecordAndSnapshot(
            stateKey,
            value,
            parameters.WindowSize,
            parameters.StateTtlMinutes,
            parameters.Reset,
            nowUtc);

        if (!double.IsFinite(snapshot.Mean) ||
            !double.IsFinite(snapshot.StdDev) ||
            !double.IsFinite(snapshot.Min) ||
            !double.IsFinite(snapshot.Max) ||
            !double.IsFinite(snapshot.Range))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "Statistics computation produced non-finite values (NaN or Infinity)."));
        }

        if (!StatisticsCore.TryComputeCapability(
                parameters.Usl,
                parameters.Lsl,
                in snapshot,
                out var capability,
                out var capabilityError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(capabilityError));
        }

        var output = new Dictionary<string, object>
        {
            { "Mean", snapshot.Mean },
            { "StdDev", snapshot.StdDev },
            { "Count", snapshot.Count },
            { "Min", snapshot.Min },
            { "Max", snapshot.Max },
            { "Range", snapshot.Range },
            { "WindowSize", parameters.WindowSize },
            { "StateTtlMinutes", parameters.StateTtlMinutes }
        };

        if (capability.HasValue)
        {
            var cap = capability.Value;
            output["Cp"] = cap.Cp;
            output["Cpk"] = cap.Cpk;
            output["CPU"] = cap.Cpu;
            output["CPL"] = cap.Cpl;
            output["USL"] = parameters.Usl!.Value;
            output["LSL"] = parameters.Lsl!.Value;
            output["IsCapable"] = cap.IsCapable;
        }

        Logger.LogDebug(
            "[Statistics] Operator={OperatorId}, Count={Count}, Mean={Mean:F4}, StdDev={StdDev:F4}",
            @operator.Id,
            snapshot.Count,
            snapshot.Mean,
            snapshot.StdDev);

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return StatisticsCore.TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
