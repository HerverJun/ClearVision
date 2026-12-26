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
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, [InputPortName], out error);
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

    public static bool TryConvertAll(
        object value,
        string format,
        out TypeConvertResult result,
        out string error)
    {
        return TryConvertAll(value, format, DefaultTargetType, out result, out error);
    }

    public static bool TryConvertAll(
        object value,
        string format,
        string targetType,
        out TypeConvertResult result,
        out string error)
    {
        result = default;
        error = string.Empty;
        var originalType = value.GetType().Name;
        var effectiveValue = OperatorScalarInputHelper.UnwrapJsonScalar(value) ?? string.Empty;
        var normalizedTarget = targetType.Trim().ToLowerInvariant();

        var isNonFiniteInput = IsNonFiniteScalar(effectiveValue);
        if (isNonFiniteInput)
        {
            error = $"Input numeric value must be finite (non-finite value '{effectiveValue}' is not allowed).";
            return false;
        }

        if (!TryConvertToString(effectiveValue, format, out var asString, out error))
        {
            return false;
        }

        if (!TryConvertToFloat(effectiveValue, out var asFloat, out var floatError))
        {
            if (normalizedTarget == "float")
            {
                error = floatError;
                return false;
            }

            asFloat = 0f;
        }

        if (!TryConvertToInteger(effectiveValue, out var asInteger, out var intError))
        {
            if (normalizedTarget == "integer")
            {
                error = intError;
                return false;
            }

            asInteger = 0;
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
                        error = IsNonFiniteToken(text)
                            ? $"Input string represents a non-finite float value ('{text}')."
                            : $"Input string overflows float range ('{text}').";
                        return false;
                    }

                    result = parsed;
                    return true;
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
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
                {
                    if (parsedLong < int.MinValue || parsedLong > int.MaxValue)
                    {
                        error = $"Input integer string overflows Int32 range ('{text}').";
                        return false;
                    }

                    result = (int)parsedLong;
                    return true;
                }

                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble))
                {
                    if (!double.IsFinite(parsedDouble))
                    {
                        error = IsNonFiniteToken(text)
                            ? $"Input string represents a non-finite numeric value ('{text}')."
                            : $"Input string overflows Int32 range ('{text}').";
                        return false;
                    }

                    var truncatedDouble = Math.Truncate(parsedDouble);
                    if (truncatedDouble < int.MinValue || truncatedDouble > int.MaxValue)
                    {
                        error = $"Input string overflows Int32 range ('{text}').";
                        return false;
                    }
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
            float f => f != 0f,
            double d => d != 0d,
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

    private static bool IsNonFiniteScalar(object value) =>
        value switch
        {
            double d => !double.IsFinite(d),
            float f => !float.IsFinite(f),
            string s => IsNonFiniteToken(s.Trim()),
            _ => false
        };

    private static bool IsNonFiniteToken(string text) =>
        text.Equals("NaN", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("Infinity", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("+Infinity", StringComparison.OrdinalIgnoreCase) ||
        text.Equals("-Infinity", StringComparison.OrdinalIgnoreCase);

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

        if (CanFormat(() => Guid.Empty.ToString(format, CultureInfo.InvariantCulture)))
        {
            return true;
        }

        if (CanFormat(() => TimeSpan.Zero.ToString(format, CultureInfo.InvariantCulture)))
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
