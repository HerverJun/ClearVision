using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 数据聚合算子纯托管核心（零 OpenCvSharp / 零外部依赖）。
/// </summary>
public static class AggregatorCore
{
    public const string Value1PortName = "Value1";
    public const string Value2PortName = "Value2";
    public const string Value3PortName = "Value3";
    public const string ModeParamName = "Mode";

    public const string DefaultMode = "Merge";

    public static readonly string[] InputPortNames =
    [
        Value1PortName,
        Value2PortName,
        Value3PortName
    ];

    public static readonly string[] ValidModes =
    [
        "Merge",
        "Max",
        "Min",
        "Average"
    ];

    /// <summary>
    /// 仅对声明的输入端口（Value1~Value3）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var renames = new List<(string OldKey, string CanonicalKey, object Value)>();

        foreach (var canonical in InputPortNames)
        {
            string? matchedKey = null;
            object? matchedValue = null;

            foreach (var kvp in inputs)
            {
                if (!string.Equals(kvp.Key, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"输入字典中存在大小写重复冲突的端口键 '{canonical}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                    return false;
                }

                matchedKey = kvp.Key;
                matchedValue = kvp.Value;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonical, StringComparison.Ordinal))
            {
                renames.Add((matchedKey, canonical, matchedValue!));
            }
        }

        foreach (var (oldKey, canonicalKey, value) in renames)
        {
            inputs.Remove(oldKey);
            inputs[canonicalKey] = value;
        }

        return true;
    }

    /// <summary>
    /// 校验并解析 Mode 参数。
    /// </summary>
    public static bool TryParseMode(Operator? @operator, out string mode, out string modeKey, out string error)
    {
        mode = DefaultMode;
        modeKey = "merge";
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var param = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, ModeParamName, StringComparison.OrdinalIgnoreCase));

        if (param is null)
        {
            return true;
        }

        var raw = param.GetValue();
        if (raw is not string text)
        {
            error = "Mode must be Merge, Max, Min or Average.";
            return false;
        }

        mode = text;
        modeKey = text.Trim().ToLowerInvariant();
        if (modeKey is not ("merge" or "max" or "min" or "average"))
        {
            error = "Mode must be Merge, Max, Min or Average.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// 校验算子参数（供 ValidateParameters 与 ExecuteCoreAsync 共用）。
    /// </summary>
    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseMode(@operator, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// 将输入值严格解析为有限双精度浮点数（InvariantCulture，禁用 AllowThousands，拒绝 bool）。
    /// 若输入是显式非有限浮点值（double/float 的 NaN 或 Infinity），则标记 <paramref name="isExplicitNonFiniteFloat"/> 为 true。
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

    public static bool TryConvertToFiniteDouble(object value, out double parsed, out bool isExplicitNonFiniteFloat)
    {
        parsed = 0;
        isExplicitNonFiniteFloat = false;

        var unwrapped = UnwrapJsonScalar(value);
        if (unwrapped is null)
        {
            return false;
        }

        switch (unwrapped)
        {
            case double d:
                if (!double.IsFinite(d))
                {
                    isExplicitNonFiniteFloat = true;
                    return false;
                }

                parsed = d;
                return true;

            case float f:
                if (!float.IsFinite(f))
                {
                    isExplicitNonFiniteFloat = true;
                    return false;
                }

                parsed = f;
                return true;

            case bool:
                return false;

            case byte b:
                parsed = b;
                return true;

            case sbyte sb:
                parsed = sb;
                return true;

            case short s:
                parsed = s;
                return true;

            case ushort us:
                parsed = us;
                return true;

            case int i:
                parsed = i;
                return true;

            case uint ui:
                parsed = ui;
                return true;

            case long l:
                parsed = l;
                return true;

            case ulong ul:
                parsed = ul;
                return true;

            case decimal m:
                parsed = (double)m;
                return double.IsFinite(parsed);

            case string text:
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
                       && double.IsFinite(parsed);

            case IFormattable formattable:
                return double.TryParse(
                           formattable.ToString(null, CultureInfo.InvariantCulture),
                           NumberStyles.Float,
                           CultureInfo.InvariantCulture,
                           out parsed)
                       && double.IsFinite(parsed);

            default:
                return false;
        }
    }

    /// <summary>
    /// 计算有限数值序列的 Max、Min、Average，并拦截任何求和/均值溢出导致的 NaN/Infinity。
    /// </summary>
    public static bool TryComputeStatistics(
        IReadOnlyList<double> numericValues,
        out double max,
        out double min,
        out double average,
        out string error)
    {
        max = 0.0;
        min = 0.0;
        average = 0.0;
        error = string.Empty;

        if (numericValues.Count == 0)
        {
            return true;
        }

        max = numericValues[0];
        min = numericValues[0];
        var sum = 0.0;

        for (var i = 0; i < numericValues.Count; i++)
        {
            var v = numericValues[i];
            if (!double.IsFinite(v))
            {
                error = "Numeric aggregation received a non-finite value (NaN or Infinity).";
                return false;
            }

            if (v > max) max = v;
            if (v < min) min = v;
            sum += v;
        }

        if (!double.IsFinite(sum))
        {
            error = "Numeric aggregation overflowed to a non-finite value.";
            return false;
        }

        average = sum / numericValues.Count;
        if (!double.IsFinite(max) || !double.IsFinite(min) || !double.IsFinite(average))
        {
            error = "Numeric aggregation produced a non-finite result.";
            return false;
        }

        return true;
    }
}
