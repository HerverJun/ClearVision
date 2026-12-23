using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 类型转换纯托管核心（零外部依赖）。
/// </summary>
public static class TypeConvertCore
{
    public const string InputPortName = "Input";
    public const string TargetTypeParamName = "TargetType";
    public const string FormatParamName = "Format";

    public const string DefaultTargetType = "String";
    public const string DefaultFormat = "";

    private static readonly string[] ValidTargetTypes = ["String", "Float", "Integer", "Boolean"];

    /// <summary>
    /// 仅对声明的输入端口（Input）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入），且不将旧键 Value 映射为 Input。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, InputPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{InputPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, InputPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[InputPortName] = matchedValue!;
        }

        return true;
    }

    public static bool TryParseParameters(Operator? @operator, out TypeConvertParameters parameters, out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var targetType = GetStringParameter(@operator, TargetTypeParamName, DefaultTargetType).Trim();
        if (!ValidTargetTypes.Contains(targetType, StringComparer.OrdinalIgnoreCase))
        {
            error = "TargetType must be String, Float, Integer or Boolean.";
            return false;
        }

        var format = GetStringParameter(@operator, FormatParamName, DefaultFormat);
        if (!string.IsNullOrEmpty(format) && !IsFormatValidForAnyScalar(format))
        {
            error = $"Format '{format}' is not a valid .NET format specifier.";
            return false;
        }

        parameters = new TypeConvertParameters(targetType, format);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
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

    public static bool TryConvertAll(
        object value,
        string format,
        out TypeConvertResult result,
        out string error)
    {
        result = default;
        error = string.Empty;
        var originalType = value.GetType().Name;
        var effectiveValue = UnwrapJsonScalar(value) ?? string.Empty;

        if (!TryConvertToString(effectiveValue, format, out var asString, out error))
        {
            return false;
        }

        if (!TryConvertToFloat(effectiveValue, out var asFloat, out error))
        {
            return false;
        }

        if (!TryConvertToInteger(effectiveValue, out var asInteger, out error))
        {
            return false;
        }

        var asBoolean = ConvertToBoolean(effectiveValue);
        result = new TypeConvertResult(asString, asFloat, asInteger, asBoolean, originalType);
        return true;
    }

    public static bool TryConvertToString(object value, string format, out string result, out string error)
    {
        error = string.Empty;
        if (value is IFormattable formattable)
        {
            if (!string.IsNullOrEmpty(format))
            {
                try
                {
                    result = formattable.ToString(format, CultureInfo.InvariantCulture) ?? string.Empty;
                    return true;
                }
                catch (FormatException ex)
                {
                    result = string.Empty;
                    error = $"Invalid Format '{format}' for type {value.GetType().Name}: {ex.Message}";
                    return false;
                }
            }

            result = formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty;
            return true;
        }

        result = value.ToString() ?? string.Empty;
        return true;
    }

    public static bool TryConvertToFloat(object value, out float result, out string error)
    {
        result = 0f;
        error = string.Empty;

        switch (value)
        {
            case float f:
                if (!float.IsFinite(f))
                {
                    error = $"Input float value must be finite (got {f}).";
                    return false;
                }

                result = f;
                return true;

            case double d:
                if (!double.IsFinite(d))
                {
                    error = $"Input double value must be finite (got {d}).";
                    return false;
                }

                var converted = (float)d;
                if (!float.IsFinite(converted))
                {
                    error = $"Input double value overflows float range (got {d.ToString(CultureInfo.InvariantCulture)}).";
                    return false;
                }

                result = converted;
                return true;

            case decimal m:
                result = (float)m;
                return true;

            case int i:
                result = i;
                return true;

            case uint ui:
                result = ui;
                return true;

            case short s:
                result = s;
                return true;

            case ushort us:
                result = us;
                return true;

            case byte b8:
                result = b8;
                return true;

            case sbyte sb:
                result = sb;
                return true;

            case long l:
                result = l;
                return true;

            case ulong ul:
                result = ul;
                return true;

            case bool b:
                result = b ? 1f : 0f;
                return true;

            default:
                var text = value.ToString()?.Trim();
                if (string.IsNullOrEmpty(text))
                {
                    result = 0f;
                    return true;
                }

                // 严禁使用 NumberStyles.Any，仅允许 Float + InvariantCulture（拒绝千分位/货币符号）
                if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    if (!float.IsFinite(parsed))
                    {
                        error = $"Input string represents a non-finite float value ('{text}').";
                        return false;
                    }

                    result = parsed;
                    return true;
                }

                // 检查是否因超出 float 范围而 TryParse 失败但本身是合法有限/非有限 double
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble))
                {
                    if (!double.IsFinite(parsedDouble))
                    {
                        error = $"Input string represents a non-finite numeric value ('{text}').";
                        return false;
                    }

                    error = $"Input string overflows float range ('{text}').";
                    return false;
                }

                result = 0f;
                return true;
        }
    }

    public static bool TryConvertToInteger(object value, out int result, out string error)
    {
        result = 0;
        error = string.Empty;

        switch (value)
        {
            case int i:
                result = i;
                return true;

            case short s:
                result = s;
                return true;

            case ushort us:
                result = us;
                return true;

            case byte b8:
                result = b8;
                return true;

            case sbyte sb:
                result = sb;
                return true;

            case uint ui:
                if (ui > int.MaxValue)
                {
                    error = $"Input uint value overflows Int32 range (got {ui}).";
                    return false;
                }

                result = (int)ui;
                return true;

            case long l:
                if (l < int.MinValue || l > int.MaxValue)
                {
                    error = $"Input long value overflows Int32 range (got {l}).";
                    return false;
                }

                result = (int)l;
                return true;

            case ulong ul:
                if (ul > int.MaxValue)
                {
                    error = $"Input ulong value overflows Int32 range (got {ul}).";
                    return false;
                }

                result = (int)ul;
                return true;

            case float f:
                return TryTruncateDoubleToInt(f, out result, out error);

            case double d:
                return TryTruncateDoubleToInt(d, out result, out error);

            case decimal m:
                var truncatedDecimal = Math.Truncate(m);
                if (truncatedDecimal < int.MinValue || truncatedDecimal > int.MaxValue)
                {
                    error = $"Input decimal value overflows Int32 range (got {m.ToString(CultureInfo.InvariantCulture)}).";
                    return false;
                }

                result = (int)truncatedDecimal;
                return true;

            case bool b:
                result = b ? 1 : 0;
                return true;

            default:
                var text = value.ToString()?.Trim();
                if (string.IsNullOrEmpty(text))
                {
                    result = 0;
                    return true;
                }

                // 严禁使用 NumberStyles.Any，仅允许 Integer + InvariantCulture
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    result = parsed;
                    return true;
                }

                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble) &&
                    !double.IsFinite(parsedDouble))
                {
                    error = $"Input string represents a non-finite numeric value ('{text}').";
                    return false;
                }

                result = 0;
                return true;
        }
    }

    public static bool ConvertToBoolean(object value)
    {
        return value switch
        {
            bool b => b,
            int i => i != 0,
            uint ui => ui != 0,
            short s => s != 0,
            ushort us => us != 0,
            byte b8 => b8 != 0,
            sbyte sb => sb != 0,
            long l => l != 0,
            ulong ul => ul != 0,
            decimal m => m != 0m,
            float f => Math.Abs(f) > float.Epsilon,
            double d => Math.Abs(d) > double.Epsilon,
            _ => TryParseBoolean(value.ToString())
        };
    }

    public static object SelectOutput(in TypeConvertResult result, string targetType)
    {
        return targetType.Trim().ToLowerInvariant() switch
        {
            "string" => result.AsString,
            "float" => result.AsFloat,
            "integer" => result.AsInteger,
            "boolean" => result.AsBoolean,
            _ => result.AsString
        };
    }

    private static bool TryTruncateDoubleToInt(double value, out int result, out string error)
    {
        result = 0;
        error = string.Empty;

        if (!double.IsFinite(value))
        {
            error = $"Input numeric value must be finite (got {value}).";
            return false;
        }

        var truncated = Math.Truncate(value);
        if (truncated < int.MinValue || truncated > int.MaxValue)
        {
            error = $"Input numeric value overflows Int32 range (got {value.ToString(CultureInfo.InvariantCulture)}).";
            return false;
        }

        result = (int)truncated;
        return true;
    }

    private static bool TryParseBoolean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (OperatorValueConverter.TryParseIndustrialBooleanString(value, out var parsedBool))
        {
            return parsedBool;
        }

        return true;
    }

    private static bool IsFormatValidForAnyScalar(string format)
    {
        if (CanFormat(() => 0.0.ToString(format, CultureInfo.InvariantCulture)))
        {
            return true;
        }

        if (CanFormat(() => 0L.ToString(format, CultureInfo.InvariantCulture)))
        {
            return true;
        }

        if (CanFormat(() => DateTime.UnixEpoch.ToString(format, CultureInfo.InvariantCulture)))
        {
            return true;
        }

        return false;
    }

    private static bool CanFormat(Func<string> formatter)
    {
        try
        {
            _ = formatter();
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }
}

public readonly record struct TypeConvertParameters(string TargetType, string Format);

public readonly record struct TypeConvertResult(
    string AsString,
    float AsFloat,
    int AsInteger,
    bool AsBoolean,
    string OriginalType);
