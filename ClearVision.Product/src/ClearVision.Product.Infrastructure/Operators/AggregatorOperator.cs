using System.Globalization;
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
    Keywords = new[] { "聚合", "合并", "汇总", "最大值", "最小值", "均值", "多路合并", "Aggregate", "Merge", "Max", "Min", "Average" }
)]
[AlgorithmInfo(
    Name = "多路数据列表合并与有限数值统计聚合",
    CoreApi = "List<object> 多路收集 + TryConvertToFiniteDouble + Enumerable.Max/Min/Average",
    ImplementationStrategy = "按序收集 Value1~Value3 中非空输入构建合并列表，利用不变区域文化解析有限双精度数值集合并计算最大值、最小值与算术均值，再按 Mode 路由主结果 Result。",
    TimeComplexity = "O(K)，K 为有效输入端口数（最多 3 路）",
    TypicalLatency = "< 0.1 ms",
    SpaceComplexity = "O(K)",
    SuitableUseCases = new[] { "汇总多分支测量标量并提取极值或均值。", "将最多三路异构输出打包为单列表供下游算子统一消费。" },
    UnsuitableUseCases = new[] { "超过三路的大规模动态集合聚合（应使用数组或脚本算子）。", "嵌套集合的递归展平统计。" },
    KnownLimitations = new[] { "仅遍历顶层 Value1~Value3 标量或对象，不自动展开传入的数组元素。", "当 Mode 为 Max/Min/Average 且无任何有限数值输入时将返回失败。" }
)]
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
        var mode = GetStringParam(@operator, "Mode", "Merge");
        var modeKey = mode.Trim().ToLowerInvariant();
        var validModes = new[] { "merge", "max", "min", "average" };
        if (!validModes.Contains(modeKey, StringComparer.Ordinal))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Mode must be Merge, Max, Min or Average."));
        }

        var mergedList = new List<object>();
        foreach (var key in new[] { "Value1", "Value2", "Value3" })
        {
            if (inputs != null && inputs.TryGetValue(key, out var value) && value != null)
            {
                mergedList.Add(value);
            }
        }

        var numericValues = new List<double>();
        foreach (var item in mergedList)
        {
            if (TryConvertToFiniteDouble(item, out var parsed))
            {
                numericValues.Add(parsed);
            }
        }

        var numericCount = numericValues.Count;
        var max = numericCount > 0 ? numericValues.Max() : 0.0;
        var min = numericCount > 0 ? numericValues.Min() : 0.0;
        var average = numericCount > 0 ? numericValues.Average() : 0.0;

        if (modeKey is "max" or "min" or "average")
        {
            if (numericCount == 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"Mode '{mode}' requires at least one finite numeric input."));
            }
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
            _ => mergedList
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "Mode", "Merge");
        var validModes = new[] { "Merge", "Max", "Min", "Average" };
        return validModes.Contains(mode, StringComparer.OrdinalIgnoreCase)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid("Mode must be Merge, Max, Min or Average.");
    }

    private static bool TryConvertToFiniteDouble(object value, out double parsed)
    {
        parsed = 0;

        var success = value switch
        {
            double d => (parsed = d) == d || double.IsNaN(d),
            float f => (parsed = f) == f || float.IsNaN(f),
            byte b => (parsed = b) == b,
            sbyte sb => (parsed = sb) == sb,
            short s => (parsed = s) == s,
            ushort us => (parsed = us) == us,
            int i => (parsed = i) == i,
            uint ui => (parsed = ui) == ui,
            long l => (parsed = l) == l,
            ulong ul => (parsed = ul) == ul,
            decimal m => (parsed = (double)m) == (double)m,
            string text => double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out parsed),
            IFormattable formattable => double.TryParse(formattable.ToString(null, CultureInfo.InvariantCulture), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out parsed),
            _ => double.TryParse(value.ToString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out parsed)
        };

        return success && double.IsFinite(parsed);
    }
}
