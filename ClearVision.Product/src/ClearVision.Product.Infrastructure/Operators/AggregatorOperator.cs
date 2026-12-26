using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "数据聚合",
    Description = "将多路输入数据合并为列表，并提取极值与均值",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "merge",
    Keywords = new[] { "聚合", "合并", "汇总", "最大值", "最小值", "均值", "多路合并", "Aggregate", "Merge", "Max", "Min", "Average" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多路数据列表合并与有限数值统计聚合",
    CoreApi = "AggregatorCore（端口大小写归一化 + 严格有限双精度解析 + 溢出安全极值与均值计算）",
    ImplementationStrategy = "原位归一化 Value1~Value3 端口并拦截大小写冲突，按序收集非空输入构建合并列表，使用 InvariantCulture（禁用 AllowThousands、拒绝 bool）解析有限双精度数值，拦截显式 NaN/Infinity 浮点值及求和/均值溢出，再按 Mode 路由主结果 Result。",
    TimeComplexity = "O(K)，K 为有效输入端口数（最多 3 路）",
    TypicalLatency = "< 0.1 ms",
    SpaceComplexity = "O(K)",
    SuitableUseCases = new[] { "汇总多分支测量标量并提取极值或均值。", "将最多三路异构输出打包为单列表供下游算子统一消费。" },
    UnsuitableUseCases = new[] { "超过三路的大规模动态集合聚合（应使用数组或脚本算子）。", "嵌套集合的递归展平统计。" },
    KnownLimitations = new[] { "仅遍历顶层 Value1~Value3 标量或对象，不自动展开传入的数组元素。", "当 Mode 为 Max/Min/Average 且无任何有限数值输入时将返回失败。", "显式传入非有限浮点值（double/float 的 NaN 或 Infinity）或 Average 模式求和溢出时将返回失败。" }
)]
[OperatorGenerationDependency(typeof(AggregatorCore))]
[OperatorGenerationDependency(typeof(StatisticsCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Value1", "值 1", PortDataType.Any, IsRequired = false, Description = "第一路待聚合输入数据，为空或未连线时自动跳过。")]
[InputPort("Value2", "值 2", PortDataType.Any, IsRequired = false, Description = "第二路待聚合输入数据，为空或未连线时自动跳过。")]
[InputPort("Value3", "值 3", PortDataType.Any, IsRequired = false, Description = "第三路待聚合输入数据，为空或未连线时自动跳过。")]
[OutputPort("Result", "结果", PortDataType.Any, Description = "按聚合模式输出的主结果：Merge 模式为合并列表，其余模式为对应统计浮点值。")]
[OutputPort("MergedList", "合并列表", PortDataType.Any, Description = "按端口顺序收集的所有非空输入对象列表（List<object>）。")]
[OutputPort("MaxValue", "最大值", PortDataType.Float, Description = "有效数值输入中的最大值；无有效数值时在 Merge 模式下为 0。")]
[OutputPort("MinValue", "最小值", PortDataType.Float, Description = "有效数值输入中的最小值；无有效数值时在 Merge 模式下为 0。")]
[OutputPort("Average", "均值", PortDataType.Float, Description = "有效数值输入的算术平均值；无有效数值时在 Merge 模式下为 0。")]
[OutputPort("NumericCount", "数值数量", PortDataType.Integer, Description = "成功解析为有限双精度浮点数的有效输入个数。")]
[OperatorParam("Mode", "聚合模式", "enum", DefaultValue = "Merge", Options = new[] { "Merge|合并列表", "Max|提取最大值", "Min|提取最小值", "Average|计算均值" }, Description = "决定 Result 主输出端口返回合并列表还是极值/均值统计量；数值统计模式要求至少存在一个有效有限数值。")]
public class AggregatorOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.Aggregator;

    public AggregatorOperator(ILogger<AggregatorOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!AggregatorCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!AggregatorCore.TryParseMode(@operator, out var mode, out var modeKey, out var modeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(modeError));
        }

        var rawValues = new List<object>();
        foreach (var key in AggregatorCore.InputPortNames)
        {
            if (inputs != null && inputs.TryGetValue(key, out var value) && value != null)
            {
                rawValues.Add(value);
            }
        }

        var numericValues = new List<double>();
        foreach (var item in rawValues)
        {
            if (AggregatorCore.TryConvertToFiniteDouble(item, out var parsed, out var isExplicitNonFiniteFloat))
            {
                numericValues.Add(parsed);
            }
            else if (isExplicitNonFiniteFloat)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Input contains a non-finite floating-point value (NaN or Infinity)."));
            }
        }

        var numericCount = numericValues.Count;
        if (modeKey is "max" or "min" or "average")
        {
            if (numericCount == 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"Mode '{mode}' requires at least one finite numeric input."));
            }
        }

        if (!AggregatorCore.TryComputeStatistics(
                numericValues,
                requireFiniteAverage: modeKey == "average",
                out var max,
                out var min,
                out var average,
                out var statsError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(statsError));
        }

        // 所有校验与统计均确认成功后才对流转值执行 PreserveFlowValue，避免失败路径泄漏 ImageWrapper 引用计数
        var mergedList = new List<object>(rawValues.Count);
        foreach (var item in rawValues)
        {
            mergedList.Add(PreserveFlowValue(item));
        }

        var output = new Dictionary<string, object>
        {
            ["MergedList"] = mergedList,
            ["MaxValue"] = max,
            ["MinValue"] = min,
            ["Average"] = average,
            ["NumericCount"] = numericCount
        };

        output["Result"] = modeKey switch
        {
            "max" => max,
            "min" => min,
            "average" => average,
            _ => new List<object>(mergedList)
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return AggregatorCore.ValidateParameters(@operator);
    }
}
