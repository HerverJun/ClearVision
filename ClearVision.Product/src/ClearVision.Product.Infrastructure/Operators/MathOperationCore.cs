using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 数值计算算子纯托管核心（零 OpenCvSharp 依赖）。
/// </summary>
public static class MathOperationCore
{
    public const string ValueAPortName = "ValueA";
    public const string ValueBPortName = "ValueB";
    public const string OperationParamName = "Operation";
    public const string DefaultOperation = "Add";

    public static readonly IReadOnlyList<string> ValidOperations = new[]
    {
        "Add", "Subtract", "Multiply", "Divide",
        "Abs", "Min", "Max", "Power", "Sqrt", "Round", "Modulo"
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
    /// 校验并解析算子参数（拒绝非法或空运算名）。
    /// </summary>
    public static bool TryParseParameters(Operator? @operator, out string operation, out string error)
    {
        operation = DefaultOperation;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, OperationParamName, StringComparison.OrdinalIgnoreCase));

        if (param is null)
        {
            operation = DefaultOperation;
            return true;
        }

        var raw = param.GetValue();
        if (raw is null)
        {
            operation = DefaultOperation;
            return true;
        }

        if (raw is not string rawString)
        {
            error = $"Operation must be one of: {string.Join(", ", ValidOperations)}";
            return false;
        }

        var trimmed = rawString.Trim();
        var canonical = ValidOperations.FirstOrDefault(
            op => string.Equals(op, trimmed, StringComparison.OrdinalIgnoreCase));

        if (canonical is null)
        {
            error = $"Operation must be one of: {string.Join(", ", ValidOperations)}";
            return false;
        }

        operation = canonical;
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool RequiresSecondOperand(string operation)
    {
        return operation.ToLowerInvariant() switch
        {
            "add" => true,
            "subtract" => true,
            "multiply" => true,
            "divide" => true,
            "min" => true,
            "max" => true,
            "power" => true,
            "modulo" => true,
            _ => false
        };
    }

    public static bool TryReadRequiredFiniteDouble(
        Dictionary<string, object>? inputs,
        string key,
        out double value,
        out string errorMessage)
    {
        value = 0;
        errorMessage = string.Empty;

        if (inputs is null || !inputs.TryGetValue(key, out var rawValue) || rawValue is null)
        {
            errorMessage = $"Input '{key}' is required.";
            return false;
        }

        if (!TryConvertToFiniteDouble(rawValue, out value, out var conversionError))
        {
            errorMessage = $"Input '{key}' {conversionError}";
            return false;
        }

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
            error = "must be a valid finite number.";
            return false;
        }

        switch (raw)
        {
            case bool:
                error = "must be a valid finite number (boolean is not allowed).";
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
                    error = "must be a valid finite number.";
                    return false;
                }
                break;
            default:
                error = "must be a valid finite number.";
                return false;
        }

        if (!double.IsFinite(value))
        {
            error = "must be a finite number.";
            return false;
        }

        return true;
    }

    public static bool TryCompute(
        string operation,
        double valueA,
        double valueB,
        out double result,
        out string errorMessage)
    {
        result = 0;
        errorMessage = string.Empty;

        if (!double.IsFinite(valueA))
        {
            errorMessage = "Input 'ValueA' must be a finite number.";
            return false;
        }

        if (RequiresSecondOperand(operation) && !double.IsFinite(valueB))
        {
            errorMessage = "Input 'ValueB' must be a finite number.";
            return false;
        }

        switch (operation.ToLowerInvariant())
        {
            case "add":
                result = valueA + valueB;
                break;
            case "subtract":
                result = valueA - valueB;
                break;
            case "multiply":
                result = valueA * valueB;
                break;
            case "divide":
                if (valueB == 0.0)
                {
                    errorMessage = "Divisor cannot be zero.";
                    return false;
                }
                result = valueA / valueB;
                break;
            case "abs":
                result = Math.Abs(valueA);
                break;
            case "min":
                result = Math.Min(valueA, valueB);
                break;
            case "max":
                result = Math.Max(valueA, valueB);
                break;
            case "power":
                result = Math.Pow(valueA, valueB);
                break;
            case "sqrt":
                if (valueA < 0.0)
                {
                    errorMessage = "Cannot calculate sqrt for a negative number.";
                    return false;
                }
                result = Math.Sqrt(valueA);
                break;
            case "round":
                result = Math.Round(valueA);
                break;
            case "modulo":
                if (valueB == 0.0)
                {
                    errorMessage = "Modulo divisor cannot be zero.";
                    return false;
                }
                result = valueA % valueB;
                break;
            default:
                errorMessage = $"Unsupported operation: {operation}";
                return false;
        }

        if (!double.IsFinite(result))
        {
            errorMessage = "Computation result must be a finite number.";
            return false;
        }

        return true;
    }
}
