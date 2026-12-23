using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 逻辑门算子纯托管核心（零 OpenCvSharp 依赖）。
/// </summary>
public static class LogicGateCore
{
    public const string InputAPortName = "InputA";
    public const string InputBPortName = "InputB";
    public const string OperationParamName = "Operation";
    public const string DefaultOperation = "AND";

    public static readonly IReadOnlyList<string> ValidOperations = new[]
    {
        "AND", "OR", "NOT", "XOR", "NAND", "NOR"
    };

    private static readonly string[] DeclaredInputPorts =
    {
        InputAPortName,
        InputBPortName
    };

    /// <summary>
    /// 仅对声明的输入端口（InputA、InputB）执行大小写不敏感原位归一化与重复键冲突拦截；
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
    /// 校验并解析算子参数 Operation。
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

    public static bool IsUnaryOperation(string operation) =>
        string.Equals(operation, "NOT", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 严格布尔转换：支持 bool、有限数值（0 为 false，非 0 有限数为 true）以及 true/false/yes/no/on/off/整数文本；
    /// 明确拒绝 null、NaN、Infinity、非法字符串与不支持的复杂对象。
    /// </summary>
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

    public static bool TryConvertToBool(object? value, out bool result)
    {
        result = false;
        value = UnwrapJsonScalar(value);
        if (value is null)
        {
            return false;
        }

        switch (value)
        {
            case bool b:
                result = b;
                return true;
            case byte by:
                result = by != 0;
                return true;
            case sbyte sb:
                result = sb != 0;
                return true;
            case short sh:
                result = sh != 0;
                return true;
            case ushort us:
                result = us != 0;
                return true;
            case int i:
                result = i != 0;
                return true;
            case uint ui:
                result = ui != 0;
                return true;
            case long l:
                result = l != 0;
                return true;
            case ulong ul:
                result = ul != 0;
                return true;
            case decimal m:
                result = m != 0m;
                return true;
            case double d:
                if (!double.IsFinite(d))
                {
                    return false;
                }
                result = Math.Abs(d) > double.Epsilon;
                return true;
            case float f:
                if (!float.IsFinite(f))
                {
                    return false;
                }
                result = Math.Abs(f) > float.Epsilon;
                return true;
            case string s:
                var trimmed = s.Trim();
                if (trimmed.Length == 0)
                {
                    return false;
                }

                if (bool.TryParse(trimmed, out var parsedBool))
                {
                    result = parsedBool;
                    return true;
                }

                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                {
                    result = parsedInt != 0;
                    return true;
                }

                if (trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
                {
                    result = true;
                    return true;
                }

                if (trimmed.Equals("no", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    result = false;
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    public static bool Evaluate(string operation, bool inputA, bool inputB)
    {
        return operation.ToUpperInvariant() switch
        {
            "AND" => inputA && inputB,
            "OR" => inputA || inputB,
            "NOT" => !inputA,
            "XOR" => inputA ^ inputB,
            "NAND" => !(inputA && inputB),
            "NOR" => !(inputA || inputB),
            _ => throw new ArgumentException($"Unsupported operation: {operation}", nameof(operation))
        };
    }
}
