using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "循环计数器",
    Description = "获取当前循环次数和统计信息",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "cycle",
    Version = "1.0.1"
)]
[OperatorGenerationDependency(typeof(FlowTimingCore))]
[AlgorithmInfo(
    Name = "运行上下文循环计数器读写、上限门控自增与进度核算",
    CoreApi = "IVariableContext.CycleCount / IncrementCycleCount / ResetCycleCount",
    ImplementationStrategy = "访问当前工作流运行上下文 IVariableContext 的 64 位循环计数，按 Action 执行只读快照、清零重置或受 MaxCycles 上限门控的单步递增，并同步计算是否达限、剩余次数与百分比进度。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "在连续循环执行的工作流中监控当前迭代轮次、批次完成进度及剩余次数。", "结合条件分支在达到预设最大循环次数（IsLimitReached=true）时触发停机或批次归档。" },
    UnsuitableUseCases = new[] { "需要按任意步长（非 +1）或跨多个独立业务名称分别计数的场景（应使用变量递增算子）。", "跨应用重启持久保存的生产总产量计数（运行上下文生命周期绑定会话）。" },
    KnownLimitations = new[] { "在 Increment 模式下，若配置了 MaxCycles > 0 且当前计数已达到或超过 MaxCycles，计数器将停止继续递增并保持 IsLimitReached=true。", "当 MaxCycles=0（无限制）时，RemainingCycles 固定输出 -1 且 Progress 固定输出 0。" }
)]
[OutputPort("CycleCount", "当前次数", PortDataType.Integer, Description = "执行本次读取、重置或递增操作后的当前循环计数值（64 位整数）。")]
[OutputPort("MaxCycles", "最大次数", PortDataType.Integer, Description = "回显当前配置的最大循环次数上限（0 表示不限制上限）。")]
[OutputPort("IsLimitReached", "是否达到限制", PortDataType.Boolean, Description = "当 MaxCycles > 0 且当前循环次数 >= MaxCycles 时输出 true，否则输出 false。")]
[OutputPort("RemainingCycles", "剩余次数", PortDataType.Integer, Description = "距离达到 MaxCycles 还剩余的可循环次数；当 MaxCycles 为 0（无限制）时输出 -1。")]
[OutputPort("Progress", "进度(%)", PortDataType.Float, Description = "当前循环进度百分比（0~100，封顶 100.0）；当 MaxCycles 为 0 时固定输出 0。")]
[OperatorParam("Action", "操作", "enum", Description = "读取/重置/递增", DefaultValue = "Read", Options = new[] { "Read|读取", "Reset|重置", "Increment|递增" })]
[OperatorParam("MaxCycles", "最大循环次数", "int", Description = "0表示无限制", DefaultValue = 0)]
public class CycleCounterOperator : OperatorBase
{
    private readonly IVariableContext _variableContext;

    public override OperatorType OperatorType => OperatorType.CycleCounter;

    public CycleCounterOperator(
        ILogger<CycleCounterOperator> logger,
        IVariableContext variableContext) : base(logger)
    {
        _variableContext = variableContext;
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var action = FlowTimingCore.NormalizeCycleAction(GetStringParam(@operator, "Action", "Read"));
        if (!FlowTimingCore.IsSupportedCycleAction(action))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Unsupported action: {action}"));
        }

        if (!FlowTimingCore.TryValidateMaxCycles(@operator, out var maxCycles, out var maxCyclesError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(maxCyclesError));
        }

        long currentCount = _variableContext.CycleCount;
        switch (action)
        {
            case FlowTimingCore.CycleResetAction:
                _variableContext.ResetCycleCount();
                currentCount = 0;
                Logger.LogInformation("[CycleCounter] 循环计数器已重置");
                break;

            case FlowTimingCore.CycleIncrementAction:
                try
                {
                    if (_variableContext is VariableContext concreteContext)
                    {
                        if (!concreteContext.TryIncrementCycleCount(maxCycles, out currentCount))
                        {
                            Logger.LogWarning("[CycleCounter] 循环计数器已达到最大次数 {MaxCycles}", maxCycles);
                            break;
                        }
                    }
                    else
                    {
                        if (maxCycles > 0 && currentCount >= maxCycles)
                        {
                            Logger.LogWarning("[CycleCounter] 循环计数器已达到最大次数 {MaxCycles}", maxCycles);
                            break;
                        }

                        if (currentCount == long.MaxValue)
                        {
                            return Task.FromResult(OperatorExecutionOutput.Failure("CycleCount cannot be incremented beyond Int64.MaxValue."));
                        }

                        _variableContext.IncrementCycleCount();
                        currentCount = _variableContext.CycleCount;
                    }
                }
                catch (OverflowException ex)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(ex.Message));
                }

                if (currentCount < 0)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure("CycleCount overflow detected after increment."));
                }

                Logger.LogInformation("[CycleCounter] 循环计数器递增: {Count}", currentCount);
                break;

            default:
                Logger.LogDebug("[CycleCounter] 读取循环计数: {Count}", currentCount);
                break;
        }

        var (isLimitReached, remainingCycles, progress) = FlowTimingCore.ComputeCycleMetrics(currentCount, maxCycles);
        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "CycleCount", currentCount },
            { "MaxCycles", maxCycles },
            { "IsLimitReached", isLimitReached },
            { "RemainingCycles", remainingCycles },
            { "Progress", progress }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var action = FlowTimingCore.NormalizeCycleAction(GetStringParam(@operator, "Action", "Read"));
        if (!FlowTimingCore.IsSupportedCycleAction(action))
        {
            return ValidationResult.Invalid($"Unsupported action: {action}");
        }

        if (!FlowTimingCore.TryValidateMaxCycles(@operator, out _, out var maxCyclesError))
        {
            return ValidationResult.Invalid(maxCyclesError);
        }

        return ValidationResult.Valid();
    }
}
