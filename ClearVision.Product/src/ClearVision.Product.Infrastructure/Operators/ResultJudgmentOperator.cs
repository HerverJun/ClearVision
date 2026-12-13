using System.Globalization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "结果判定",
    Description = "对数值、字符串等结果执行业务判定，输出条件检查结果。",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "result-judgment",
    Keywords = new[] { "judgment", "ok", "ng", "condition", "threshold" },
    Version = "1.0.1"
)]
[AlgorithmInfo(
    Name = "带置信度门限与绝对/相对双容差的工位业务 OK/NG 综合判定",
    CoreApi = "MinConfidence 前置门控 + NearlyEqual(absTol, relTol) 浮点容差比对 + 布尔/字符串相等判定",
    ImplementationStrategy = "优先按 FieldName（忽略大小写，未命中时回退至 Value 键）从输入字典提取待判值，先核验可选的 Confidence 是否满足最低置信度门限，再按布尔、双精度浮点（同时支持绝对与相对容差）或精确字符串比较规则评估条件，统一产出 OK/NG 文本、布尔标志与 1/0 字符串码。",
    TimeComplexity = "O(K)，K 为输入字典键数量（通常为常数级 O(1)）",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "工位末端将测量尺寸、检测数量、分类标签及推理置信度统一收敛为标准 OK/NG 与 1/0 通信状态码。", "对跨数量级浮点测量值同时应用绝对容差与相对容差执行稳健相等或闭区间公差判定。" },
    UnsuitableUseCases = new[] { "需要按 True/False 互斥激活不同下游子链路的物理分支短路路由（应使用条件分支算子）。", "深层嵌套 JSON/对象的点号路径提取（FieldName 仅匹配顶层输入字典键名）。" },
    KnownLimitations = new[] { "当 MinConfidence > 0 但未提供有效数值 Confidence 输入时，算子不会抛错中断，而是直接判定为 NG（Details 提示置信度缺失或过低）。", "字符串相等比较区分大小写（Ordinal），且仅在双方均无法解析为布尔或数值时才退化为纯文本比较。" }
)]
[InputPort("Value", "判定值", PortDataType.Any, IsRequired = false, Description = "待判定的主输入值；当输入字典中未找到 FieldName 指定键名时回退读取该端口值。")]
[InputPort("Confidence", "Confidence", PortDataType.Float, IsRequired = false, Description = "可选的检测或识别置信度（0.0~1.0）；当参数 MinConfidence > 0 时必须提供且不低于该阈值才允许判定为 OK。")]
[OutputPort("JudgmentResult", "判定结果", PortDataType.String, Description = "标准工业文本判定结论，合格输出 OK，不合格输出 NG。")]
[OutputPort("IsOk", "是否合格", PortDataType.Boolean, Description = "最终业务判定布尔结果（通过置信度门限且满足条件时为 true，否则为 false）。")]
[OutputPort("ConditionResult", "条件结果", PortDataType.Boolean, Description = "与 IsOk 同步的布尔判定标志，供下游结果输出或逻辑门直接消费。")]
[OutputPort("JudgmentValue", "判定数值", PortDataType.String, Description = "方便 PLC/串口报文直接拼装的数字字符串码：合格为 1，不合格为 0。")]
[OutputPort("Details", "判定详情", PortDataType.String, Description = "描述本次比较表达式求值过程或未通过原因（如置信度不足、实际值缺失）的可读诊断说明。")]
[OperatorParam("FieldName", "Field Name", "string", DefaultValue = "Value", Description = "优先从输入字典中查找的顶层键名（忽略大小写）；找不到对应非空值时自动回退读取 Value 端口。")]
[OperatorParam("Condition", "Condition", "enum", DefaultValue = "Equal", Description = "业务合规比较条件；等于/不等于兼容布尔、数值容差及精确字符串，其余大小与区间条件要求数值输入。", Options = new[]
{
    "Equal|等于",
    "NotEqual|不等于",
    "GreaterThan|大于",
    "LessThan|小于",
    "GreaterOrEqual|大于等于",
    "LessOrEqual|小于等于",
    "Range|范围内"
})]
[OperatorParam("ExpectValue", "Expected Value", "string", DefaultValue = "1", Description = "非 Range 模式下的期望目标值（支持数值、true/false/1/0/yes/no 布尔字面量或精确匹配文本）。")]
[OperatorParam("ExpectValueMin", "Expected Min", "string", DefaultValue = "", Description = "Range 范围判定模式下的数值下限文本（含容差闭区间），需可解析为有限浮点数。")]
[OperatorParam("ExpectValueMax", "Expected Max", "string", DefaultValue = "", Description = "Range 范围判定模式下的数值上限文本（含容差闭区间），需可解析为有限浮点数。")]
[OperatorParam("MinConfidence", "Min Confidence", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "前置最低置信度阈值（0.0~1.0）；大于 0 时若 Confidence 端口缺失或低于此值将直接判为 NG。")]
[OperatorParam("NumericAbsTolerance", "Numeric Absolute Tolerance", "double", DefaultValue = 1e-4, Min = 0.0, Max = 1000000.0, Description = "数值相等与边界比较允许的最大绝对误差阈值（|a - b| <= AbsTol 即视为相等）。")]
[OperatorParam("NumericRelTolerance", "Numeric Relative Tolerance", "double", DefaultValue = 1e-6, Min = 0.0, Max = 1.0, Description = "数值相等与边界比较允许的最大相对误差比例（|a - b| <= max(|a|,|b|) * RelTol 即视为相等）。")]
public sealed class ResultJudgmentOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ResultJudgment;

    public ResultJudgmentOperator(ILogger<ResultJudgmentOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        var fieldName = GetStringParam(@operator, "FieldName", "Value");
        var condition = GetStringParam(@operator, "Condition", "Equal");
        var expectValue = GetStringParam(@operator, "ExpectValue", string.Empty);
        var expectValueMin = GetStringParam(@operator, "ExpectValueMin", string.Empty);
        var expectValueMax = GetStringParam(@operator, "ExpectValueMax", string.Empty);
        var minConfidence = GetDoubleParam(@operator, "MinConfidence", 0.0, 0.0, 1.0);
        var absTol = GetDoubleParam(@operator, "NumericAbsTolerance", 1e-4, 0.0, 1_000_000.0);
        var relTol = GetDoubleParam(@operator, "NumericRelTolerance", 1e-6, 0.0, 1.0);

        if (!IsSupportedCondition(condition))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"Unsupported condition: {condition}"));
        }

        inputs ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var actualValue = ResolveActualValue(inputs, fieldName);

        var confidenceInput = GetInputValue(inputs, "Confidence");
        if (minConfidence > 0 && !TryParseDoubleInvariant(confidenceInput, out var confidence))
        {
            var missingConfidenceOutput = CreateOutput(false, "MinConfidenceGate", "Confidence is missing or invalid", actualValue);
            return Task.FromResult(OperatorExecutionOutput.Success(missingConfidenceOutput));
        }

        if (TryParseDoubleInvariant(confidenceInput, out var parsedConfidence) &&
            parsedConfidence < minConfidence)
        {
            var lowConfidenceOutput = CreateOutput(false, "MinConfidenceGate", "Confidence below MinConfidence", actualValue);
            return Task.FromResult(OperatorExecutionOutput.Success(lowConfidenceOutput));
        }

        var (isOk, details) = EvaluateCondition(
            actualValue,
            condition,
            expectValue,
            expectValueMin,
            expectValueMax,
            absTol,
            relTol);

        var output = CreateOutput(isOk, condition, details, actualValue);
        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var condition = GetStringParam(@operator, "Condition", "Equal");
        if (!IsSupportedCondition(condition))
        {
            return ValidationResult.Invalid($"Unsupported condition: {condition}");
        }

        var minConfidence = GetDoubleParam(@operator, "MinConfidence", 0.0);
        if (minConfidence is < 0 or > 1)
        {
            return ValidationResult.Invalid("MinConfidence must be within [0, 1].");
        }

        var absTol = GetDoubleParam(@operator, "NumericAbsTolerance", 1e-4);
        if (absTol < 0)
        {
            return ValidationResult.Invalid("NumericAbsTolerance must be >= 0.");
        }

        var relTol = GetDoubleParam(@operator, "NumericRelTolerance", 1e-6);
        if (relTol < 0 || relTol > 1)
        {
            return ValidationResult.Invalid("NumericRelTolerance must be within [0, 1].");
        }

        return ValidationResult.Valid();
    }

    private static Dictionary<string, object> CreateOutput(bool isOk, string condition, string details, object? actualValue)
    {
        return new Dictionary<string, object>
        {
            ["JudgmentResult"] = isOk ? "OK" : "NG",
            ["IsOk"] = isOk,
            ["ConditionResult"] = isOk,
            ["JudgmentValue"] = isOk ? "1" : "0",
            ["Details"] = details,
            ["Condition"] = condition,
            ["ActualValue"] = actualValue?.ToString() ?? string.Empty
        };
    }

    private static object? ResolveActualValue(Dictionary<string, object> inputs, string fieldName)
    {
        var byField = GetInputValue(inputs, fieldName);
        if (byField != null)
        {
            return byField;
        }

        return GetInputValue(inputs, "Value");
    }

    private static object? GetInputValue(Dictionary<string, object> inputs, string key)
    {
        foreach (var pair in inputs)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return null;
    }

    private static bool IsSupportedCondition(string condition)
    {
        return condition.Trim().ToLowerInvariant() is
            "equal" or
            "notequal" or
            "greaterthan" or
            "lessthan" or
            "greaterorequal" or
            "lessorequal" or
            "range";
    }

    private static (bool isOk, string details) EvaluateCondition(
        object? actualValue,
        string condition,
        string expectValue,
        string expectValueMin,
        string expectValueMax,
        double absTol,
        double relTol)
    {
        if (actualValue == null)
        {
            return (false, "Actual value is missing.");
        }

        var actualText = actualValue?.ToString() ?? string.Empty;
        var actualIsNumeric = TryParseDoubleInvariant(actualText, out var actualNum);
        var expectIsNumeric = TryParseDoubleInvariant(expectValue, out var expectNum);
        var minIsNumeric = TryParseDoubleInvariant(expectValueMin, out var expectMin);
        var maxIsNumeric = TryParseDoubleInvariant(expectValueMax, out var expectMax);

        switch (condition.Trim().ToLowerInvariant())
        {
            case "equal":
                if (TryParseBoolean(actualValue, out var actualBooleanEqual) &&
                    TryParseBoolean(expectValue, out var expectedBooleanEqual))
                {
                    var ok = actualBooleanEqual == expectedBooleanEqual;
                    return (ok, $"{actualBooleanEqual} == {expectedBooleanEqual} => {ok}");
                }

                if (actualIsNumeric && expectIsNumeric)
                {
                    var ok = NearlyEqual(actualNum, expectNum, absTol, relTol);
                    return (ok, $"{actualNum} == {expectNum} => {ok}");
                }

                return (string.Equals(actualText, expectValue, StringComparison.Ordinal), $"{actualText} == {expectValue}");
            case "notequal":
                if (TryParseBoolean(actualValue, out var actualBooleanNotEqual) &&
                    TryParseBoolean(expectValue, out var expectedBooleanNotEqual))
                {
                    var ok = actualBooleanNotEqual != expectedBooleanNotEqual;
                    return (ok, $"{actualBooleanNotEqual} != {expectedBooleanNotEqual} => {ok}");
                }

                if (actualIsNumeric && expectIsNumeric)
                {
                    var ok = !NearlyEqual(actualNum, expectNum, absTol, relTol);
                    return (ok, $"{actualNum} != {expectNum} => {ok}");
                }

                return (!string.Equals(actualText, expectValue, StringComparison.Ordinal), $"{actualText} != {expectValue}");
            case "greaterthan":
                return (actualIsNumeric && expectIsNumeric && actualNum > expectNum, $"{actualNum} > {expectNum}");
            case "lessthan":
                return (actualIsNumeric && expectIsNumeric && actualNum < expectNum, $"{actualNum} < {expectNum}");
            case "greaterorequal":
                return (actualIsNumeric && expectIsNumeric && (actualNum > expectNum || NearlyEqual(actualNum, expectNum, absTol, relTol)), $"{actualNum} >= {expectNum}");
            case "lessorequal":
                return (actualIsNumeric && expectIsNumeric && (actualNum < expectNum || NearlyEqual(actualNum, expectNum, absTol, relTol)), $"{actualNum} <= {expectNum}");
            case "range":
                if (!(actualIsNumeric && minIsNumeric && maxIsNumeric))
                {
                    return (false, "Range requires numeric actual/min/max.");
                }

                var inRange = actualNum > expectMin || NearlyEqual(actualNum, expectMin, absTol, relTol);
                inRange &= actualNum < expectMax || NearlyEqual(actualNum, expectMax, absTol, relTol);
                return (inRange, $"{expectMin} <= {actualNum} <= {expectMax}");
            default:
                return (false, $"Unsupported condition: {condition}");
        }
    }

    private static bool NearlyEqual(double a, double b, double absTol, double relTol)
    {
        var diff = Math.Abs(a - b);
        if (diff <= absTol)
        {
            return true;
        }

        var scale = Math.Max(Math.Abs(a), Math.Abs(b));
        return diff <= scale * relTol;
    }

    private static bool TryParseDoubleInvariant(object? raw, out double value)
    {
        switch (raw)
        {
            case null:
                value = 0;
                return false;
            case double d:
                value = d;
                return double.IsFinite(value);
            case float f:
                value = f;
                return double.IsFinite(value);
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            default:
                return double.TryParse(
                    raw.ToString(),
                    NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.InvariantCulture,
                    out value);
        }
    }

    private static bool TryParseBoolean(object? raw, out bool value)
    {
        switch (raw)
        {
            case bool boolean:
                value = boolean;
                return true;
            case byte number when number is 0 or 1:
                value = number == 1;
                return true;
            case int number when number is 0 or 1:
                value = number == 1;
                return true;
        }

        var text = raw?.ToString()?.Trim();
        if (bool.TryParse(text, out value))
        {
            return true;
        }

        if (string.Equals(text, "1", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(text, "yes", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (string.Equals(text, "0", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(text, "no", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        value = false;
        return false;
    }
}
