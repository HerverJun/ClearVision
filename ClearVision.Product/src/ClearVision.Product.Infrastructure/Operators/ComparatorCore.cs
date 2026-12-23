using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct ComparatorParameters(
    string Condition,
    double CompareValue,
    double Tolerance,
    double RangeMin,
    double RangeMax);

/// <summary>
/// 数值比较算子纯托管核心（零 OpenCvSharp 依赖）。
/// </summary>
public static class ComparatorCore
{
    public const string ValueAPortName = "ValueA";
    public const string ValueBPortName = "ValueB";

    public const string ConditionParamName = "Condition";
    public const string CompareValueParamName = "CompareValue";
    public const string ToleranceParamName = "Tolerance";
    public const string RangeMinParamName = "RangeMin";
    public const string RangeMaxParamName = "RangeMax";

    public const string DefaultCondition = "GreaterThan";
    public const double DefaultCompareValue = 0.0;
    public const double DefaultTolerance = 0.0001;
    public const double DefaultRangeMin = 0.0;
    public const double DefaultRangeMax = 1.0;

    public static readonly HashSet<string> ValidConditions = new(StringComparer.Ordinal)
    {
        "GreaterThan",
        "GreaterThanOrEqual",
        "LessThan",
        "LessThanOrEqual",
        "Equal",
        "NotEqual",
        "InRange"
    };

    private static readonly string[] DeclaredInputPorts =
    {
        ValueAPortName,
        ValueBPortName
    };

    /// <summary>
    /// 仅对声明的输入端口（ValueA、ValueB）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            string? matchedKey = null;
            object? matchedValue = null;

            foreach (var kvp in inputs)
            {
                if (!string.Equals(kvp.Key, canonicalPort, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPort}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                    return false;
                }

                matchedKey = kvp.Key;
                matchedValue = kvp.Value;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonicalPort, StringComparison.Ordinal))
            {
                inputs.Remove(matchedKey);
                inputs[canonicalPort] = matchedValue!;
            }
        }

        return true;
    }

    /// <summary>
    /// 校验并解析 Comparator 全部参数（拒绝非法字符串、欧式逗号、bool、非有限值、负 Tolerance 与 RangeMin > RangeMax）。
    /// </summary>
    public static bool TryParseParameters(Operator? @operator, out ComparatorParameters parameters, out string error)
    {
        parameters = new ComparatorParameters(
            DefaultCondition,
            DefaultCompareValue,
            DefaultTolerance,
            DefaultRangeMin,
            DefaultRangeMax);
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var condition = DefaultCondition;
        var conditionParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, ConditionParamName, StringComparison.OrdinalIgnoreCase));
        if (conditionParam is not null)
        {
            var rawCondition = conditionParam.GetValue();
            if (rawCondition is not null)
            {
                if (rawCondition is not string conditionText)
                {
                    error = $"COMPARATOR_CONDITION_UNSUPPORTED: '{rawCondition}' is not a supported Condition.";
                    return false;
                }

                condition = conditionText;
            }
        }

        if (!ValidConditions.Contains(condition))
        {
            error = $"COMPARATOR_CONDITION_UNSUPPORTED: '{condition}' is not a supported Condition.";
            return false;
        }

        if (!TryParseOptionalFiniteDoubleParam(@operator, CompareValueParamName, DefaultCompareValue, out var compareValue, out error))
        {
            return false;
        }

        if (!TryParseOptionalFiniteDoubleParam(@operator, ToleranceParamName, DefaultTolerance, out var tolerance, out error))
        {
            return false;
        }

        if (tolerance < 0.0)
        {
            error = $"参数 '{ToleranceParamName}' 必须为非负有限数值（当前值：{tolerance}）。";
            return false;
        }

        if (!TryParseOptionalFiniteDoubleParam(@operator, RangeMinParamName, DefaultRangeMin, out var rangeMin, out error))
        {
            return false;
        }

        if (!TryParseOptionalFiniteDoubleParam(@operator, RangeMaxParamName, DefaultRangeMax, out var rangeMax, out error))
        {
            return false;
        }

        if (rangeMin > rangeMax)
        {
            error = $"参数 '{RangeMinParamName}' ({rangeMin}) 不能大于 '{RangeMaxParamName}' ({rangeMax})。";
            return false;
        }

        parameters = new ComparatorParameters(condition, compareValue, tolerance, rangeMin, rangeMax);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryReadRequiredFiniteDouble(
        Dictionary<string, object>? inputs,
        string key,
        out double value,
        out string error)
    {
        value = 0;
        error = string.Empty;

        if (inputs is null || !inputs.TryGetValue(key, out var obj) || obj is null)
        {
            error = $"{key} input is required.";
            return false;
        }

        if (!TryConvertToFiniteDouble(obj, out value, out var detailError))
        {
            error = $"{key} {detailError}";
            return false;
        }

        return true;
    }

    public static bool TryReadOptionalFiniteDouble(
        Dictionary<string, object>? inputs,
        string key,
        out bool hasValue,
        out double value,
        out string error)
    {
        hasValue = false;
        value = 0;
        error = string.Empty;

        if (inputs is null || !inputs.TryGetValue(key, out var obj) || obj is null)
        {
            return true;
        }

        if (!TryConvertToFiniteDouble(obj, out value, out var detailError))
        {
            error = $"{key} {detailError}";
            return false;
        }

        hasValue = true;
        return true;
    }

    private static object? UnwrapJsonScalar(object? raw)
    {
        if (raw is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<JsonElement>(out var wrappedElement))
            {
                raw = wrappedElement;
            }
            else if (jsonValue.TryGetValue<bool>(out var jb))
            {
                return jb;
            }
            else if (jsonValue.TryGetValue<double>(out var jd))
            {
                return jd;
            }
            else if (jsonValue.TryGetValue<float>(out var jf))
            {
                return jf;
            }
            else if (jsonValue.TryGetValue<decimal>(out var jm))
            {
                return jm;
            }
            else if (jsonValue.TryGetValue<int>(out var ji))
            {
                return ji;
            }
            else if (jsonValue.TryGetValue<long>(out var jl))
            {
                return jl;
            }
            else if (jsonValue.TryGetValue<uint>(out var jui))
            {
                return jui;
            }
            else if (jsonValue.TryGetValue<ulong>(out var jul))
            {
                return jul;
            }
            else if (jsonValue.TryGetValue<short>(out var jsh))
            {
                return jsh;
            }
            else if (jsonValue.TryGetValue<ushort>(out var jush))
            {
                return jush;
            }
            else if (jsonValue.TryGetValue<byte>(out var jby))
            {
                return jby;
            }
            else if (jsonValue.TryGetValue<sbyte>(out var jsb))
            {
                return jsb;
            }
            else if (jsonValue.TryGetValue<string>(out var js))
            {
                return js;
            }
            else
            {
                return raw;
            }
        }

        if (raw is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Number when je.TryGetInt64(out var l) => l is >= int.MinValue and <= int.MaxValue ? (int)l : l,
                JsonValueKind.Number when je.TryGetDouble(out var d) => d,
                JsonValueKind.Number => je.GetRawText(),
                _ => raw
            };
        }

        return raw;
    }

    public static bool TryConvertToFiniteDouble(object? raw, out double value, out string error)
    {
        value = 0;
        error = string.Empty;

        raw = UnwrapJsonScalar(raw);
        if (raw is null)
        {
            error = "must be a valid finite numeric value.";
            return false;
        }

        switch (raw)
        {
            case bool:
                error = "must be a valid finite numeric value (boolean is not allowed).";
                return false;
            case double d:
                value = d;
                break;
            case float f:
                value = f;
                break;
            case byte b:
                value = b;
                break;
            case sbyte sb:
                value = sb;
                break;
            case short s:
                value = s;
                break;
            case ushort us:
                value = us;
                break;
            case int i:
                value = i;
                break;
            case uint ui:
                value = ui;
                break;
            case long l:
                value = l;
                break;
            case ulong ul:
                value = ul;
                break;
            case decimal m:
                value = (double)m;
                break;
            case string text:
                if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                {
                    error = "must be a valid finite numeric value.";
                    return false;
                }
                break;
            default:
                error = "must be a valid finite numeric value.";
                return false;
        }

        if (!double.IsFinite(value))
        {
            error = "must be a finite numeric value.";
            return false;
        }

        return true;
    }

    public static bool Evaluate(
        ComparatorParameters parameters,
        double valueA,
        double valueB,
        out bool result,
        out double difference,
        out string error)
    {
        result = false;
        difference = 0;
        error = string.Empty;

        if (!double.IsFinite(valueA) || !double.IsFinite(valueB))
        {
            error = "Comparator inputs must be finite numeric values.";
            return false;
        }

        difference = valueA - valueB;
        if (!double.IsFinite(difference))
        {
            error = "Comparator difference overflowed to a non-finite value.";
            return false;
        }

        result = parameters.Condition switch
        {
            "GreaterThan" => valueA > valueB,
            "GreaterThanOrEqual" => valueA >= valueB,
            "LessThan" => valueA < valueB,
            "LessThanOrEqual" => valueA <= valueB,
            "Equal" => Math.Abs(difference) <= parameters.Tolerance,
            "NotEqual" => Math.Abs(difference) > parameters.Tolerance,
            "InRange" => valueA >= parameters.RangeMin && valueA <= parameters.RangeMax,
            _ => throw new InvalidOperationException("Validated Comparator condition was not dispatched.")
        };

        return true;
    }

    private static bool TryParseOptionalFiniteDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));

        if (param is null)
        {
            return true;
        }

        var raw = param.GetValue();
        if (raw is null)
        {
            return true;
        }

        if (!TryConvertToFiniteDouble(raw, out value, out _))
        {
            error = $"参数 '{paramName}' 必须是有限数值（当前值：{raw}）。";
            return false;
        }

        return true;
    }
}
