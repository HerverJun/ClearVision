// ComparatorOperator.cs
// 比较算子
// 对数值或文本输入执行条件比较与分支判断
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "数值比较",
    Description = "比较两个数值的大小关系，输出布尔判定结果与差值",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "compare",
    Keywords = new[] { "比较", "判断", "大于", "小于", "等于", "超限", "阈值判定", "公差", "Compare", "Threshold", "GreaterThan", "LessThan" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "双精度标量关系比较与容差区间判定",
    CoreApi = "double 算术差值计算 + Math.Abs 容差比对 + 闭区间边界检查",
    ImplementationStrategy = "将必填输入 ValueA 与可选输入 ValueB（未提供时回退至 CompareValue）解析为双精度浮点数，计算差值 Difference = ValueA - ValueB，并根据所选关系算子、容差或闭区间上下限输出布尔结果。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "尺寸测量值与标准公差上下限或基准值的超限判定。", "结合下游逻辑门或条件分支构建轻量级数值门控逻辑。" },
    UnsuitableUseCases = new[] { "字符串、枚举或复杂结构字段的多类型条件路由（应使用条件分支或结果判定算子）。", "数组或批量测量序列的逐元素向量化比较。" },
    KnownLimitations = new[] { "InRange 模式仅检查 ValueA 是否落在 [RangeMin, RangeMax] 闭区间内，但 Difference 仍按 ValueA - ValueB 计算。", "当 ValueB 显式传入非空但无法解析为数值的对象时会直接返回失败而非回退到 CompareValue。" }
)]
[InputPort("ValueA", "数值 A", PortDataType.Float, IsRequired = true, Description = "参与比较的主数值输入（被减数），支持浮点、整数、十进制或可解析为数值的字符串。")]
[InputPort("ValueB", "数值 B", PortDataType.Float, IsRequired = false, Description = "可选的参考比较数值（减数）；未连线或为 null 时自动使用参数 CompareValue。")]
[OutputPort("Result", "判定结果", PortDataType.Boolean, Description = "当前比较条件成立时输出 true，否则输出 false。")]
[OutputPort("Difference", "差值", PortDataType.Float, Description = "两个操作数的有符号差值（ValueA - ValueB）。")]
[OperatorParam("Condition", "比较条件", "enum", DefaultValue = "GreaterThan", Options = new[] { "GreaterThan|大于", "GreaterThanOrEqual|大于等于", "LessThan|小于", "LessThanOrEqual|小于等于", "Equal|等于", "NotEqual|不等于", "InRange|在范围内" }, Description = "数值比较关系类型；等于/不等于结合容差 Tolerance 判定，在范围内检查 [RangeMin, RangeMax] 闭区间。")]
[OperatorParam("CompareValue", "默认比较值", "double", Description = "当 ValueB 未连线时使用此值", DefaultValue = 0.0)]
[OperatorParam("Tolerance", "容差", "double", Description = "等于/不等于判断的容差", DefaultValue = 0.0001, Min = 0.0)]
[OperatorParam("RangeMin", "范围下限", "double", Description = "InRange 模式的下限", DefaultValue = 0.0)]
[OperatorParam("RangeMax", "范围上限", "double", Description = "InRange 模式的上限", DefaultValue = 1.0)]
public class ComparatorOperator : OperatorBase
{
    private static readonly HashSet<string> ValidConditions = new(StringComparer.Ordinal)
    {
        "GreaterThan",
        "GreaterThanOrEqual",
        "LessThan",
        "LessThanOrEqual",
        "Equal",
        "NotEqual",
        "InRange"
    };

    public override OperatorType OperatorType => OperatorType.Comparator;

    public ComparatorOperator(ILogger<ComparatorOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!TryReadRequired(inputs, "ValueA", out var a, out var aError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(aError));
        }

        var hasExplicitNonNullB = inputs != null &&
            inputs.TryGetValue("ValueB", out var rawB) &&
            rawB != null;
        var hasB = TryReadOptional(inputs, "ValueB", out var b, out var bError);
        if (hasExplicitNonNullB && !hasB)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(bError));
        }

        if (!hasB)
        {
            b = GetDoubleParam(@operator, "CompareValue", 0);
        }

        var condition = GetStringParam(@operator, "Condition", "GreaterThan");
        if (!ValidConditions.Contains(condition))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"COMPARATOR_CONDITION_UNSUPPORTED: '{condition}' is not a supported Condition."));
        }

        var tolerance = Math.Abs(GetDoubleParam(@operator, "Tolerance", 0.0001));
        var min = GetDoubleParam(@operator, "RangeMin", 0);
        var max = GetDoubleParam(@operator, "RangeMax", 1);
        var diff = a - b;

        var result = condition switch
        {
            "GreaterThan" => a > b,
            "GreaterThanOrEqual" => a >= b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            "Equal" => Math.Abs(diff) <= tolerance,
            "NotEqual" => Math.Abs(diff) > tolerance,
            "InRange" => a >= min && a <= max,
            _ => throw new InvalidOperationException("Validated Comparator condition was not dispatched.")
        };

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Result"] = result,
            ["Difference"] = diff
        }));
    }

    private static bool TryReadRequired(Dictionary<string, object>? inputs, string key, out double value, out string error)
    {
        value = 0;
        error = string.Empty;

        if (inputs == null || !inputs.TryGetValue(key, out var obj) || obj == null)
        {
            error = $"{key} input is required.";
            return false;
        }

        if (!TryConvertToDouble(obj, out value))
        {
            error = $"{key} must be a numeric value.";
            return false;
        }

        return true;
    }

    private static bool TryReadOptional(Dictionary<string, object>? inputs, string key, out double value, out string error)
    {
        value = 0;
        error = string.Empty;

        if (inputs == null || !inputs.TryGetValue(key, out var obj) || obj == null)
        {
            return false;
        }

        if (!TryConvertToDouble(obj, out value))
        {
            error = $"{key} must be a numeric value.";
            return false;
        }

        return true;
    }

    private static bool TryConvertToDouble(object raw, out double value)
    {
        value = 0;
        return raw switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            decimal m => (value = (double)m) == (double)m,
            _ => double.TryParse(raw.ToString(), out value)
        };
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var condition = GetStringParam(@operator, "Condition", "GreaterThan");
        return ValidConditions.Contains(condition)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(
                $"COMPARATOR_CONDITION_UNSUPPORTED: '{condition}' is not a supported Condition.");
    }
}
