using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ProjectVariables;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Pure-managed validation, JSON unwrapping, strict culture-invariant scalar conversion,
/// and input-port normalization helpers shared by VariableRead, VariableWrite, and VariableIncrement.
/// </summary>
internal static class VariableOperatorCore
{
    public const string ScopeRun = "Run";
    public const string ScopeProject = "Project";

    private static readonly string[] ValidDataTypes =
    [
        "string", "int", "integer", "double", "float", "bool", "boolean", "object", "any"
    ];

    private static readonly string[] ValidResetConditions =
    [
        "none", "greaterthan", "lessthan", "equal"
    ];

    /// <summary>
    /// Validates Scope strictly. Only "Run" and "Project" (case-insensitive) are accepted.
    /// </summary>
    public static bool TryParseScope(string? rawScope, out string normalizedScope, out string error)
    {
        normalizedScope = string.Empty;
        error = string.Empty;

        var trimmed = rawScope?.Trim() ?? string.Empty;
        if (trimmed.Equals(ScopeRun, StringComparison.OrdinalIgnoreCase))
        {
            normalizedScope = ScopeRun;
            return true;
        }

        if (trimmed.Equals(ScopeProject, StringComparison.OrdinalIgnoreCase))
        {
            normalizedScope = ScopeProject;
            return true;
        }

        error = $"Unsupported Scope: '{rawScope}'. Only 'Run' and 'Project' are supported.";
        return false;
    }

    public static bool TryValidateScopeAndTarget(
        Operator @operator,
        out string normalizedScope,
        out string variableIdText,
        out string variableName,
        out string error)
    {
        variableIdText = GetStringParam(@operator, "VariableId", string.Empty);
        variableName = GetStringParam(@operator, "VariableName", string.Empty);
        var rawScope = GetStringParam(@operator, "Scope", ScopeRun);

        if (!TryParseScope(rawScope, out normalizedScope, out error))
        {
            return false;
        }

        if (normalizedScope == ScopeProject)
        {
            if (string.IsNullOrWhiteSpace(variableIdText) && string.IsNullOrWhiteSpace(variableName))
            {
                error = "Project 作用域必须配置 VariableId 或 VariableName";
                return false;
            }
        }
        else if (string.IsNullOrWhiteSpace(variableName))
        {
            error = "变量名不能为空";
            return false;
        }

        return true;
    }

    public static bool TryValidateReadOrWriteParameters(
        Operator @operator,
        out string normalizedScope,
        out string variableIdText,
        out string variableName,
        out string normalizedDataType,
        out ProjectVariableConversionMode conversionMode,
        out string error)
    {
        normalizedDataType = string.Empty;
        conversionMode = ProjectVariableConversionMode.Exact;

        if (!TryValidateScopeAndTarget(@operator, out normalizedScope, out variableIdText, out variableName, out error))
        {
            return false;
        }

        var rawDataType = GetStringParam(@operator, "DataType", "String").Trim().ToLowerInvariant();
        if (!ValidDataTypes.Contains(rawDataType, StringComparer.Ordinal))
        {
            error = $"不支持的数据类型: {rawDataType}";
            return false;
        }

        if (normalizedScope == ScopeProject && rawDataType is "object" or "any")
        {
            error = "Object/Any DataType is only supported for Run scope variables.";
            return false;
        }

        normalizedDataType = rawDataType;

        var rawMode = GetStringParam(@operator, "ConversionMode", nameof(ProjectVariableConversionMode.Exact)).Trim();
        if (!Enum.TryParse(rawMode, ignoreCase: true, out conversionMode) || !Enum.IsDefined(conversionMode))
        {
            error = $"Unsupported ConversionMode: '{rawMode}'.";
            return false;
        }

        return true;
    }

    public static bool TryValidateResetCondition(string? rawCondition, out string normalizedCondition, out string error)
    {
        normalizedCondition = (rawCondition ?? string.Empty).Trim().ToLowerInvariant();
        error = string.Empty;

        if (!ValidResetConditions.Contains(normalizedCondition, StringComparer.Ordinal))
        {
            error = $"不支持的重置条件: {normalizedCondition}";
            return false;
        }

        return true;
    }

    public static bool TryValidateIncrementParameters(
        Operator @operator,
        out string normalizedScope,
        out string variableIdText,
        out string variableName,
        out long delta,
        out string resetCondition,
        out string normalizedCondition,
        out long resetThreshold,
        out long resetValue,
        out string error)
    {
        delta = 1L;
        resetCondition = "None";
        normalizedCondition = "none";
        resetThreshold = 100L;
        resetValue = 0L;

        if (!TryValidateScopeAndTarget(@operator, out normalizedScope, out variableIdText, out variableName, out error))
        {
            return false;
        }

        resetCondition = GetStringParam(@operator, "ResetCondition", "None");
        if (!TryValidateResetCondition(resetCondition, out normalizedCondition, out error))
        {
            return false;
        }

        if (!TryGetStrictInt64Param(@operator, "Delta", 1L, out delta, out error))
        {
            return false;
        }

        if (!TryGetStrictInt64Param(@operator, "ResetThreshold", 100L, out resetThreshold, out error))
        {
            return false;
        }

        if (!TryGetStrictInt64Param(@operator, "ResetValue", 0L, out resetValue, out error))
        {
            return false;
        }

        if (normalizedCondition != "none" && !TryAddInt64Checked(resetValue, delta, out _))
        {
            error = $"ResetValue ({resetValue}) + Delta ({delta}) overflows Int64 range.";
            return false;
        }

        return true;
    }

    public static bool TryAddInt64Checked(long left, long right, out long result)
    {
        try
        {
            result = checked(left + right);
            return true;
        }
        catch (OverflowException)
        {
            result = 0L;
            return false;
        }
    }

    /// <summary>
    /// Normalizes a single declared input port key in place (case-insensitive) and rejects duplicate
    /// keys that differ only by case. Unrecognized keys and dynamic paths are preserved untouched.
    /// </summary>
    public static bool TryNormalizeInputPortInPlace(
        Dictionary<string, object> inputs,
        string declaredPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        List<string>? duplicates = null;

        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(declaredPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey == null)
            {
                matchedKey = key;
            }
            else
            {
                duplicates ??= [matchedKey];
                duplicates.Add(key);
            }
        }

        if (duplicates != null)
        {
            error = $"Duplicate input port keys differing only by case for '{declaredPortName}': {string.Join(", ", duplicates)}.";
            return false;
        }

        if (matchedKey != null && !string.Equals(matchedKey, declaredPortName, StringComparison.Ordinal))
        {
            var val = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[declaredPortName] = val;
        }

        return true;
    }

    /// <summary>
    /// Unwraps System.Text.Json.Nodes.JsonValue and System.Text.Json.JsonElement scalars without
    /// throwing. Never calls GetValueKind() on JsonValue because non-finite IEEE-754 floats
    /// (NaN, Infinity) cause JsonValue.GetValueKind() to throw.
    /// </summary>
    public static object? UnwrapJsonScalar(object? raw)
    {
        if (raw is JsonElement jsonElement)
        {
            return OperatorValueConverter.ConvertJsonElement(jsonElement);
        }

        if (raw is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<bool>(out var boolValue))
            {
                return boolValue;
            }

            if (jsonValue.TryGetValue<long>(out var longValue))
            {
                return longValue;
            }

            if (jsonValue.TryGetValue<int>(out var intValue))
            {
                return (long)intValue;
            }

            if (jsonValue.TryGetValue<short>(out var shortValue))
            {
                return (long)shortValue;
            }

            if (jsonValue.TryGetValue<byte>(out var byteValue))
            {
                return (long)byteValue;
            }

            if (jsonValue.TryGetValue<decimal>(out var decimalValue))
            {
                return decimalValue;
            }

            if (jsonValue.TryGetValue<double>(out var doubleValue))
            {
                return doubleValue;
            }

            if (jsonValue.TryGetValue<float>(out var floatValue))
            {
                return floatValue;
            }

            if (jsonValue.TryGetValue<string>(out var stringValue))
            {
                return stringValue;
            }

            if (jsonValue.TryGetValue<JsonElement>(out var nestedElement))
            {
                return OperatorValueConverter.ConvertJsonElement(nestedElement);
            }

            return jsonValue.ToString();
        }

        return raw;
    }

    public static bool TryGetStrictInt64Param(
        Operator @operator,
        string name,
        long defaultValue,
        out long value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter == null || parameter.Value == null)
        {
            return true;
        }

        if (TryParseStrictInt64(parameter.Value, out value))
        {
            return true;
        }

        error = $"Parameter '{name}' must be a valid Int64 integer, got '{FormatScalar(parameter.Value)}'.";
        return false;
    }

    public static bool TryParseStrictInt64(object? raw, out long value)
    {
        value = 0L;
        var unwrapped = UnwrapJsonScalar(raw);
        if (unwrapped == null || unwrapped is bool)
        {
            return false;
        }

        try
        {
            switch (unwrapped)
            {
                case long longValue:
                    value = longValue;
                    return true;
                case int intValue:
                    value = intValue;
                    return true;
                case short shortValue:
                    value = shortValue;
                    return true;
                case sbyte sbyteValue:
                    value = sbyteValue;
                    return true;
                case byte byteValue:
                    value = byteValue;
                    return true;
                case ushort ushortValue:
                    value = ushortValue;
                    return true;
                case uint uintValue:
                    value = uintValue;
                    return true;
                case ulong ulongValue when ulongValue <= long.MaxValue:
                    value = (long)ulongValue;
                    return true;
                case ulong:
                    return false;
                case double doubleValue when double.IsFinite(doubleValue) &&
                                              Math.Truncate(doubleValue) == doubleValue &&
                                              doubleValue >= long.MinValue &&
                                              doubleValue < 9223372036854775808.0:
                    value = Convert.ToInt64(doubleValue);
                    return true;
                case double:
                    return false;
                case float floatValue when float.IsFinite(floatValue) &&
                                           MathF.Truncate(floatValue) == floatValue &&
                                           floatValue >= long.MinValue &&
                                           floatValue < 9223372036854775808.0f:
                    value = Convert.ToInt64(floatValue);
                    return true;
                case float:
                    return false;
                case decimal decimalValue when decimal.Truncate(decimalValue) == decimalValue &&
                                               decimalValue >= long.MinValue &&
                                               decimalValue <= long.MaxValue:
                    value = decimal.ToInt64(decimalValue);
                    return true;
                case decimal:
                    return false;
                case string text:
                    return long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
                default:
                    return false;
            }
        }
        catch (OverflowException)
        {
            value = 0L;
            return false;
        }
    }

    public static bool TryConvertToInt64WithoutRounding(object? raw, out long value)
    {
        value = 0L;
        var unwrapped = UnwrapJsonScalar(raw);
        if (unwrapped == null || unwrapped is bool)
        {
            return false;
        }

        try
        {
            switch (unwrapped)
            {
                case long longValue:
                    value = longValue;
                    return true;
                case int intValue:
                    value = intValue;
                    return true;
                case short shortValue:
                    value = shortValue;
                    return true;
                case sbyte sbyteValue:
                    value = sbyteValue;
                    return true;
                case byte byteValue:
                    value = byteValue;
                    return true;
                case ushort ushortValue:
                    value = ushortValue;
                    return true;
                case uint uintValue:
                    value = uintValue;
                    return true;
                case ulong ulongValue when ulongValue <= long.MaxValue:
                    value = (long)ulongValue;
                    return true;
                case ulong:
                    return false;
                case double doubleValue when double.IsFinite(doubleValue) &&
                                              doubleValue >= long.MinValue &&
                                              doubleValue < 9223372036854775808.0:
                    value = Convert.ToInt64(doubleValue);
                    return true;
                case double:
                    return false;
                case float floatValue when float.IsFinite(floatValue) &&
                                           floatValue >= long.MinValue &&
                                           floatValue < 9223372036854775808.0f:
                    value = Convert.ToInt64(floatValue);
                    return true;
                case float:
                    return false;
                case decimal decimalValue when decimalValue >= long.MinValue && decimalValue <= long.MaxValue:
                    value = Convert.ToInt64(decimalValue, CultureInfo.InvariantCulture);
                    return true;
                case decimal:
                    return false;
                default:
                    return long.TryParse(
                        FormatScalar(unwrapped),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out value);
            }
        }
        catch (OverflowException)
        {
            value = 0L;
            return false;
        }
    }

    public static bool TryConvertToDecimalStrict(object? raw, out decimal number)
    {
        number = 0m;
        var unwrapped = UnwrapJsonScalar(raw);
        if (unwrapped == null || unwrapped is bool)
        {
            return false;
        }

        try
        {
            switch (unwrapped)
            {
                case decimal decimalValue:
                    number = decimalValue;
                    return true;
                case byte byteValue:
                    number = byteValue;
                    return true;
                case sbyte sbyteValue:
                    number = sbyteValue;
                    return true;
                case short shortValue:
                    number = shortValue;
                    return true;
                case ushort ushortValue:
                    number = ushortValue;
                    return true;
                case int intValue:
                    number = intValue;
                    return true;
                case uint uintValue:
                    number = uintValue;
                    return true;
                case long longValue:
                    number = longValue;
                    return true;
                case ulong ulongValue:
                    number = ulongValue;
                    return true;
                case float floatValue when float.IsFinite(floatValue):
                    number = Convert.ToDecimal(floatValue);
                    return true;
                case float:
                    return false;
                case double doubleValue when double.IsFinite(doubleValue):
                    number = Convert.ToDecimal(doubleValue);
                    return true;
                case double:
                    return false;
                default:
                    return decimal.TryParse(
                        FormatScalar(unwrapped),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out number);
            }
        }
        catch (OverflowException)
        {
            number = 0m;
            return false;
        }
    }

    public static bool TryConvertToDoubleStrict(object? raw, out double value)
    {
        value = 0.0;
        var unwrapped = UnwrapJsonScalar(raw);
        if (unwrapped == null || unwrapped is bool)
        {
            return false;
        }

        switch (unwrapped)
        {
            case double doubleValue when double.IsFinite(doubleValue):
                value = doubleValue;
                return true;
            case double:
                return false;
            case float floatValue when float.IsFinite(floatValue):
                value = floatValue;
                return true;
            case float:
                return false;
            case decimal decimalValue:
                value = (double)decimalValue;
                return double.IsFinite(value);
            case long longValue:
                value = longValue;
                return true;
            case ulong ulongValue:
                value = ulongValue;
                return true;
            case int intValue:
                value = intValue;
                return true;
            case uint uintValue:
                value = uintValue;
                return true;
            case short shortValue:
                value = shortValue;
                return true;
            case ushort ushortValue:
                value = ushortValue;
                return true;
            case sbyte sbyteValue:
                value = sbyteValue;
                return true;
            case byte byteValue:
                value = byteValue;
                return true;
            case string text:
                return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
            default:
                return false;
        }
    }

    public static bool TryConvertToBoolStrict(object? raw, out bool value)
    {
        value = false;
        var unwrapped = UnwrapJsonScalar(raw);
        if (unwrapped == null)
        {
            return false;
        }

        switch (unwrapped)
        {
            case bool boolean:
                value = boolean;
                return true;
            case int i:
                value = i != 0;
                return true;
            case long l:
                value = l != 0;
                return true;
            case short s:
                value = s != 0;
                return true;
            case byte b:
                value = b != 0;
                return true;
            case sbyte sb:
                value = sb != 0;
                return true;
            case ushort us:
                value = us != 0;
                return true;
            case uint ui:
                value = ui != 0;
                return true;
            case ulong ul:
                value = ul != 0;
                return true;
            case double d when double.IsFinite(d):
                value = Math.Abs(d) > double.Epsilon;
                return true;
            case double:
                return false;
            case float f when float.IsFinite(f):
                value = MathF.Abs(f) > float.Epsilon;
                return true;
            case float:
                return false;
            case decimal m:
                value = m != 0m;
                return true;
            case string text:
                return TryParseBoolStringStrict(text, out value);
            default:
                return false;
        }
    }

    private static bool TryParseBoolStringStrict(string rawText, out bool value)
    {
        value = false;
        var text = rawText.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        if (bool.TryParse(text, out value))
        {
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            double.IsFinite(number))
        {
            value = Math.Abs(number) > double.Epsilon;
            return true;
        }

        switch (text.ToUpperInvariant())
        {
            case "OK":
            case "PASS":
            case "TRUE":
                value = true;
                return true;
            case "NG":
            case "FAIL":
            case "FALSE":
                value = false;
                return true;
            default:
                return false;
        }
    }

    public static string FormatScalar(object? value)
    {
        if (value == null)
        {
            return string.Empty;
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

        if (value is JsonValue jsonValue)
        {
            var unwrapped = UnwrapJsonScalar(jsonValue);
            return unwrapped == null ? string.Empty : FormatScalar(unwrapped);
        }

        if (value is IFormattable formattable && value is not string)
        {
            return formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        if (value is System.Collections.IEnumerable and not string)
        {
            try
            {
                return JsonSerializer.Serialize(value);
            }
            catch
            {
                return value.ToString() ?? string.Empty;
            }
        }

        return value.ToString() ?? string.Empty;
    }

    private static string GetStringParam(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            return defaultValue;
        }

        return parameter.Value.ToString() ?? defaultValue;
    }
}
