using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 数组索引器纯托管核心（零 OpenCvSharp / 零外部依赖）。
/// </summary>
public static class ArrayIndexerCore
{
    public const string ListPortName = "List";
    public const string ModeParamName = "Mode";
    public const string IndexParamName = "Index";
    public const string LabelFilterParamName = "LabelFilter";

    public const string DefaultMode = "Index";
    public const int DefaultIndex = 0;

    public static readonly string[] ValidModes =
    [
        "Index",
        "MaxConfidence",
        "MinArea",
        "MaxArea",
        "First",
        "Last"
    ];

    /// <summary>
    /// 仅对声明的输入端口（List）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（不将旧键 Items 映射为 List）。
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
            if (!string.Equals(kvp.Key, ListPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{ListPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, ListPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[ListPortName] = matchedValue!;
        }

        return true;
    }

    /// <summary>
    /// 严格解析整数（InvariantCulture，NumberStyles.Integer）；
    /// 拒绝 null、空串、浮点数、千分位逗号、bool、非有限数及超出 int 范围的值。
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

    public static bool TryParseStrictInt(object? raw, out int value, out string error)
    {
        value = 0;
        error = string.Empty;

        raw = UnwrapJsonScalar(raw);
        if (raw is null)
        {
            error = "值不能为空。";
            return false;
        }

        switch (raw)
        {
            case bool:
                error = "值不能为布尔类型。";
                return false;

            case float or double or decimal:
                error = $"值必须是整数，不能为浮点/小数类型（实际类型：{raw.GetType().Name}）。";
                return false;

            case int i:
                value = i;
                return true;

            case byte b:
                value = b;
                return true;

            case sbyte sb:
                value = sb;
                return true;

            case short s:
                value = s;
                return true;

            case ushort us:
                value = us;
                return true;

            case uint ui:
                if (ui > int.MaxValue)
                {
                    error = $"值超出 int 范围：{ui}。";
                    return false;
                }

                value = (int)ui;
                return true;

            case long l:
                if (l is < int.MinValue or > int.MaxValue)
                {
                    error = $"值超出 int 范围：{l}。";
                    return false;
                }

                value = (int)l;
                return true;

            case ulong ul:
                if (ul > int.MaxValue)
                {
                    error = $"值超出 int 范围：{ul}。";
                    return false;
                }

                value = (int)ul;
                return true;

            case string text:
                if (string.IsNullOrWhiteSpace(text))
                {
                    error = "值不能为空或空白字符串。";
                    return false;
                }

                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    error = $"无法将 '{text}' 严格解析为整数。";
                    return false;
                }

                return true;

            default:
                error = $"不支持的整数类型：{raw.GetType().Name}。";
                return false;
        }
    }

    /// <summary>
    /// 校验并解析 Mode、Index 与 LabelFilter 参数（供 ValidateParameters 与 ExecuteCoreAsync 共用）。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out string mode,
        out string modeKey,
        out int index,
        out string labelFilter,
        out string error)
    {
        mode = DefaultMode;
        modeKey = "index";
        index = DefaultIndex;
        labelFilter = string.Empty;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var modeParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, ModeParamName, StringComparison.OrdinalIgnoreCase));
        if (modeParam is not null)
        {
            if (modeParam.GetValue() is not string modeText)
            {
                error = $"Mode 必须是以下之一: {string.Join(", ", ValidModes)}";
                return false;
            }

            mode = modeText;
        }

        if (!ValidModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            error = $"Mode 必须是以下之一: {string.Join(", ", ValidModes)}";
            return false;
        }

        modeKey = mode.ToLowerInvariant();

        var indexParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, IndexParamName, StringComparison.OrdinalIgnoreCase));
        if (indexParam is not null)
        {
            if (!TryParseStrictInt(indexParam.GetValue(), out index, out var intError))
            {
                error = $"参数 '{IndexParamName}' 无效：{intError}";
                return false;
            }
        }

        if (modeKey == "index" && index < 0)
        {
            error = "Index 模式下 Index 必须 >= 0";
            return false;
        }

        var labelParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, LabelFilterParamName, StringComparison.OrdinalIgnoreCase));
        if (labelParam is not null && labelParam.GetValue() is string labelText)
        {
            labelFilter = labelText;
        }

        return true;
    }

    /// <summary>
    /// 校验算子参数。
    /// </summary>
    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// 校验浮点度量值（置信度/面积）是否有限，面积模式同时拒绝负值。
    /// </summary>
    public static bool TryValidateMetric(float metric, bool requireNonNegative, string metricName, out string error)
    {
        error = string.Empty;
        if (!float.IsFinite(metric))
        {
            error = $"检测结果 {metricName} 包含非有限值（NaN 或 Infinity）。";
            return false;
        }

        if (requireNonNegative && metric < 0f)
        {
            error = $"检测结果 {metricName} 不能为负数（当前值：{metric}）。";
            return false;
        }

        return true;
    }
}
