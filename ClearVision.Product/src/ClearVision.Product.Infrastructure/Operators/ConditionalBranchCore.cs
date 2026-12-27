using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct ConditionalBranchConfig(
    string Condition,
    string CompareListDelimiter,
    string CompareListDelimiters,
    double NumericTolerance,
    double RangeMin,
    double RangeMax,
    bool IsRangeCondition,
    bool IsListCondition);

/// <summary>
/// 条件分支算子纯托管核心逻辑（零 OpenCvSharp 依赖）：
/// 负责输入端口大小写原位规范化与重复键冲突拦截、参数统一严格校验、
/// 严格无千分位浮点解析以及 JsonValue/JsonElement 零异常标量解包。
/// </summary>
internal static class ConditionalBranchCore
{
    internal const string ValuePortName = "Value";
    internal const string ComparePortName = "Compare";
    internal const string DefaultCondition = "GreaterThan";
    internal const string DefaultCompareListDelimiter = ",";
    internal const double DefaultNumericTolerance = 0.0;
    internal const double DefaultRangeMin = 0.0;
    internal const double DefaultRangeMax = 1.0;

    internal static readonly string[] DeclaredInputPorts =
    [
        ValuePortName,
        ComparePortName
    ];

    internal static readonly string[] ValidConditions =
    [
        "GreaterThan",
        "GreaterThanOrEqual",
        "LessThan",
        "LessThanOrEqual",
        "Equal",
        "NotEqual",
        "InRange",
        "Between",
        "NotInRange",
        "InList",
        "NotInList",
        "Contains",
        "StartsWith",
        "EndsWith",
        "Matches",
        "IsTrue",
        "IsFalse",
        "IsEmpty",
        "IsNotEmpty"
    ];

    /// <summary>
    /// 原位规范化已声明输入端口（Value、Compare）的大小写键名，并拦截大小写重复键冲突。
    /// 保留未识别的框架注入键，严禁克隆新字典或拒绝未知键。
    /// </summary>
    internal static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            if (!TryNormalizeSinglePort(inputs, canonicalPort, out error))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryNormalizeSinglePort(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = matchedValue!;
        }

        return true;
    }

    internal static bool TryValidateAndParseParameters(
        Operator @operator,
        out ConditionalBranchConfig config,
        out string error)
    {
        config = default;
        error = string.Empty;

        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param.Name) && !seenParams.Add(param.Name))
            {
                error = $"Duplicate parameter name detected (case-insensitive): '{param.Name}'.";
                return false;
            }
        }

        var condition = ReadStringParam(@operator, "Condition", DefaultCondition);
        if (!ValidConditions.Contains(condition, StringComparer.OrdinalIgnoreCase))
        {
            error = $"条件必须是以下之一: {string.Join(", ", ValidConditions)}";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "NumericTolerance", DefaultNumericTolerance, out var numericTolerance, out error))
        {
            return false;
        }

        if (numericTolerance < 0.0)
        {
            error = "NumericTolerance must be greater than or equal to 0.";
            return false;
        }

        var isRange = IsRangeCondition(condition);
        var rangeMin = DefaultRangeMin;
        var rangeMax = DefaultRangeMax;
        if (isRange)
        {
            if (!TryReadStrictDoubleParam(@operator, "RangeMin", DefaultRangeMin, out rangeMin, out error) ||
                !TryReadStrictDoubleParam(@operator, "RangeMax", DefaultRangeMax, out rangeMax, out error))
            {
                return false;
            }

            if (rangeMin > rangeMax)
            {
                error = "RangeMin must be less than or equal to RangeMax.";
                return false;
            }
        }

        var compareListDelimiter = ReadStringParam(@operator, "CompareListDelimiter", DefaultCompareListDelimiter);
        var compareListDelimiters = ReadStringParam(@operator, "CompareListDelimiters", string.Empty);
        var isList = IsListCondition(condition);
        if (isList && BuildCompareListDelimiters(compareListDelimiter, compareListDelimiters).Length == 0)
        {
            error = "Compare list delimiters must not be empty for InList/NotInList.";
            return false;
        }

        config = new ConditionalBranchConfig(
            condition,
            compareListDelimiter,
            compareListDelimiters,
            numericTolerance,
            rangeMin,
            rangeMax,
            isRange,
            isList);
        return true;
    }

    internal static string ReadStringParam(Operator @operator, string paramName, string defaultValue)
    {
        var param = FindParameter(@operator, paramName);
        if (param?.Value is null)
        {
            return defaultValue;
        }

        if (param.Value is JsonValue jsonValue && TryUnwrapJsonValue(jsonValue, out var unwrapped))
        {
            return unwrapped is null ? defaultValue : FormatScalar(unwrapped);
        }

        if (param.Value is JsonElement jsonElement)
        {
            return jsonElement.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => defaultValue,
                JsonValueKind.String => jsonElement.GetString() ?? defaultValue,
                _ => jsonElement.GetRawText()
            };
        }

        return FormatScalar(param.Value);
    }

    internal static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string error)
    {
        error = string.Empty;
        var param = FindParameter(@operator, paramName);
        if (param?.Value is null)
        {
            value = defaultValue;
            return true;
        }

        var raw = param.Value;
        if (raw is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        if (!TryConvertToDouble(raw, out value))
        {
            error = $"Parameter '{paramName}' must be a valid finite number (InvariantCulture, no thousands separators).";
            return false;
        }

        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName)
    {
        return @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
    }

    internal static string NormalizeCondition(string condition)
    {
        return (condition ?? string.Empty)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToLowerInvariant();
    }

    internal static bool IsRangeCondition(string condition)
    {
        return NormalizeCondition(condition) is "inrange" or "between" or "notinrange";
    }

    internal static bool IsListCondition(string condition)
    {
        return NormalizeCondition(condition) is "inlist" or "notinlist";
    }

    internal static string[] BuildCompareListDelimiters(
        string compareListDelimiter,
        string compareListDelimiters)
    {
        var delimiters = new List<string>();
        AddDelimiter(compareListDelimiter);

        if (!string.IsNullOrWhiteSpace(compareListDelimiters))
        {
            foreach (var delimiter in compareListDelimiters.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddDelimiter(delimiter);
            }
        }

        return delimiters
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        void AddDelimiter(string delimiter)
        {
            if (!string.IsNullOrEmpty(delimiter))
            {
                delimiters.Add(delimiter);
            }
        }
    }

    /// <summary>
    /// 零异常解包 JsonValue 标量。严禁对可能包含 NaN/Infinity 的 JsonValue 调用 GetValueKind()。
    /// </summary>
    internal static bool TryUnwrapJsonValue(JsonValue jsonValue, out object? unwrapped)
    {
        if (jsonValue.TryGetValue<bool>(out var boolValue))
        {
            unwrapped = boolValue;
            return true;
        }

        if (jsonValue.TryGetValue<string>(out var stringValue))
        {
            unwrapped = stringValue;
            return true;
        }

        if (jsonValue.TryGetValue<long>(out var longValue))
        {
            unwrapped = longValue;
            return true;
        }

        if (jsonValue.TryGetValue<int>(out var intValue))
        {
            unwrapped = intValue;
            return true;
        }

        if (jsonValue.TryGetValue<short>(out var shortValue))
        {
            unwrapped = shortValue;
            return true;
        }

        if (jsonValue.TryGetValue<byte>(out var byteValue))
        {
            unwrapped = byteValue;
            return true;
        }

        if (jsonValue.TryGetValue<sbyte>(out var sbyteValue))
        {
            unwrapped = sbyteValue;
            return true;
        }

        if (jsonValue.TryGetValue<ushort>(out var ushortValue))
        {
            unwrapped = ushortValue;
            return true;
        }

        if (jsonValue.TryGetValue<uint>(out var uintValue))
        {
            unwrapped = uintValue;
            return true;
        }

        if (jsonValue.TryGetValue<ulong>(out var ulongValue))
        {
            unwrapped = ulongValue;
            return true;
        }

        if (jsonValue.TryGetValue<decimal>(out var decimalValue))
        {
            unwrapped = decimalValue;
            return true;
        }

        if (jsonValue.TryGetValue<double>(out var doubleValue))
        {
            unwrapped = doubleValue;
            return true;
        }

        if (jsonValue.TryGetValue<float>(out var floatValue))
        {
            unwrapped = floatValue;
            return true;
        }

        if (jsonValue.TryGetValue<JsonElement>(out var jsonElement))
        {
            unwrapped = jsonElement;
            return true;
        }

        unwrapped = null;
        return false;
    }

    internal static bool TryConvertToDouble(object? raw, out double value)
    {
        value = 0.0;
        if (raw is JsonValue jsonValue)
        {
            if (!TryUnwrapJsonValue(jsonValue, out var unwrapped))
            {
                return false;
            }

            raw = unwrapped;
        }

        switch (raw)
        {
            case null:
            case bool:
                return false;
            case double d:
                if (!double.IsFinite(d)) return false;
                value = d;
                return true;
            case float f:
                if (!float.IsFinite(f)) return false;
                value = f;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case long l:
                value = l;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case int i:
                value = i;
                return true;
            case uint ui:
                value = ui;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case JsonElement element:
                return TryConvertJsonNumber(element, out value);
            case string text:
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
            default:
                var fallbackText = raw.ToString();
                return double.TryParse(fallbackText, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
        }
    }

    internal static bool TryConvertJsonNumber(JsonElement element, out double value)
    {
        value = 0.0;
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetDouble(out value) && double.IsFinite(value),
            JsonValueKind.String => double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value) && double.IsFinite(value),
            _ => false
        };
    }

    internal static bool TryConvertToBool(object? raw, out bool value)
    {
        value = false;
        if (raw is JsonValue jsonValue)
        {
            if (!TryUnwrapJsonValue(jsonValue, out var unwrapped))
            {
                return false;
            }

            raw = unwrapped;
        }

        switch (raw)
        {
            case bool boolean:
                value = boolean;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
        }

        var text = FormatScalar(raw).Trim();
        if (bool.TryParse(text, out value))
        {
            return true;
        }

        switch (text.ToUpperInvariant())
        {
            case "1":
            case "OK":
            case "PASS":
            case "TRUE":
                value = true;
                return true;
            case "0":
            case "NG":
            case "FAIL":
            case "FALSE":
                value = false;
                return true;
            default:
                return false;
        }
    }

    internal static bool IsEmpty(object? value)
    {
        if (value is JsonValue jsonValue)
        {
            if (!TryUnwrapJsonValue(jsonValue, out var unwrapped))
            {
                return false;
            }

            value = unwrapped;
        }

        return value switch
        {
            null => true,
            string text => string.IsNullOrWhiteSpace(text),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => true,
            JsonElement { ValueKind: JsonValueKind.String } element => string.IsNullOrWhiteSpace(element.GetString()),
            System.Collections.ICollection collection => collection.Count == 0,
            _ => false
        };
    }

    internal static string FormatScalar(object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (value is JsonValue jsonValue)
        {
            return TryUnwrapJsonValue(jsonValue, out var unwrapped)
                ? FormatScalar(unwrapped)
                : string.Empty;
        }

        if (value is JsonElement jsonElement)
        {
            return jsonElement.ValueKind switch
            {
                JsonValueKind.String => jsonElement.GetString() ?? string.Empty,
                JsonValueKind.Null => string.Empty,
                JsonValueKind.Undefined => string.Empty,
                _ => jsonElement.GetRawText()
            };
        }

        if (value is IFormattable formattable && value is not string)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        return value.ToString() ?? string.Empty;
    }
}
