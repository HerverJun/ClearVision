using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// JSON 提取器纯托管核心（零 OpenCvSharp / 零外部依赖）。
/// </summary>
public static class JsonExtractorCore
{
    public const string JsonPortName = "Json";
    public const string JsonPathParamName = "JsonPath";
    public const string OutputTypeParamName = "OutputType";
    public const string DefaultValueParamName = "DefaultValue";
    public const string RequiredParamName = "Required";

    public const string DefaultJsonPath = "$.data";
    public const string DefaultOutputType = "Any";

    public static readonly string[] ValidOutputTypes =
    [
        "Any",
        "String",
        "Float",
        "Double",
        "Integer",
        "Int",
        "Boolean",
        "Bool"
    ];

    public readonly record struct PathSegment(string? PropertyName, int? ArrayIndex)
    {
        public bool IsArrayIndex => ArrayIndex.HasValue;
    }

    /// <summary>
    /// 仅对声明的输入端口（Json）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, [JsonPortName], out error);
    }

    /// <summary>
    /// 校验并解析 JsonPath、OutputType 与可选参数（供 ValidateParameters 与 ExecuteCoreAsync 共用）。
    /// </summary>
    public static bool TryParseParameters(
        Operator? @operator,
        out string jsonPath,
        out List<PathSegment> segments,
        out string outputType,
        out string error)
    {
        return TryParseParameters(@operator, out jsonPath, out segments, out outputType, out _, out _, out error);
    }

    public static bool TryParseParameters(
        Operator? @operator,
        out string jsonPath,
        out List<PathSegment> segments,
        out string outputType,
        out string defaultValue,
        out bool required,
        out string error)
    {
        jsonPath = DefaultJsonPath;
        segments = [];
        outputType = DefaultOutputType;
        defaultValue = string.Empty;
        required = false;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var pathParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, JsonPathParamName, StringComparison.OrdinalIgnoreCase));
        if (pathParam is not null)
        {
            if (pathParam.GetValue() is not string pathText)
            {
                error = "JsonPath 不能为空";
                return false;
            }

            jsonPath = pathText;
        }

        if (!TryParseJsonPath(jsonPath, out segments, out error))
        {
            return false;
        }

        var typeParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, OutputTypeParamName, StringComparison.OrdinalIgnoreCase));
        if (typeParam is not null)
        {
            if (typeParam.GetValue() is not string typeText)
            {
                error = $"OutputType 必须是以下之一: {string.Join(", ", ValidOutputTypes)}";
                return false;
            }

            outputType = typeText;
        }

        if (!ValidOutputTypes.Contains(outputType, StringComparer.OrdinalIgnoreCase))
        {
            error = $"OutputType 必须是以下之一: {string.Join(", ", ValidOutputTypes)}";
            return false;
        }

        if (!TryParseOptionalOptions(@operator, out defaultValue, out required, out error))
        {
            return false;
        }

        return true;
    }

    public static bool TryParseOptionalOptions(
        Operator @operator,
        out string defaultValue,
        out bool required,
        out string error)
    {
        defaultValue = string.Empty;
        required = false;
        error = string.Empty;

        var defaultParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, DefaultValueParamName, StringComparison.OrdinalIgnoreCase));
        if (defaultParam?.GetValue() is { } rawDefault)
        {
            defaultValue = rawDefault switch
            {
                string s => s,
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => rawDefault.ToString() ?? string.Empty
            };
        }

        var reqParam = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, RequiredParamName, StringComparison.OrdinalIgnoreCase));
        if (reqParam?.GetValue() is { } rawReq)
        {
            var unwrappedReq = OperatorScalarInputHelper.UnwrapJsonScalar(rawReq);
            if (unwrappedReq is null)
            {
                return true;
            }

            switch (unwrappedReq)
            {
                case bool b:
                    required = b;
                    break;
                case int i when i is 0 or 1:
                    required = i == 1;
                    break;
                case long l when l is 0 or 1:
                    required = l == 1;
                    break;
                case uint ui when ui is 0 or 1:
                    required = ui == 1;
                    break;
                case ulong ul when ul is 0 or 1:
                    required = ul == 1;
                    break;
                case short s when s is 0 or 1:
                    required = s == 1;
                    break;
                case ushort us when us is 0 or 1:
                    required = us == 1;
                    break;
                case byte bt when bt is 0 or 1:
                    required = bt == 1;
                    break;
                case sbyte sb when sb is 0 or 1:
                    required = sb == 1;
                    break;
                case string s when bool.TryParse(s.Trim(), out var parsed):
                    required = parsed;
                    break;
                case string s when s.Trim() == "1":
                    required = true;
                    break;
                case string s when s.Trim() == "0":
                    required = false;
                    break;
                default:
                    error = "Required 参数必须是有效的布尔值。";
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 校验算子参数。
    /// </summary>
    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    /// <summary>
    /// 严格解析 JSONPath 子集：支持 '$' 根节点、点号属性层级、引号转义属性名（$['a.b']/$["a.b"]）以及非负整数数组下标 [0]。
    /// 拦截括号未闭合、空属性段（如 $.a..b）、尾部点号、非法/负数组下标等语法错误。
    /// </summary>
    public static bool TryParseJsonPath(string path, out List<PathSegment> segments, out string error)
    {
        segments = [];
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "JsonPath 不能为空";
            return false;
        }

        var trimmed = path.Trim();
        var pos = 0;
        var length = trimmed.Length;

        if (trimmed[0] == '$')
        {
            pos = 1;
            if (pos == length)
            {
                return true;
            }

            if (trimmed[pos] != '.' && trimmed[pos] != '[')
            {
                error = $"JsonPath 语法无效：'$' 后必须紧跟 '.' 或 '['（路径：{path}）。";
                return false;
            }
        }

        var expectPropertyAfterDot = false;

        while (pos < length)
        {
            var ch = trimmed[pos];

            if (ch == '.')
            {
                if (expectPropertyAfterDot)
                {
                    error = $"JsonPath 语法无效：存在连续点号或空属性段（路径：{path}）。";
                    return false;
                }

                pos++;
                if (pos >= length)
                {
                    error = $"JsonPath 语法无效：不能以 '.' 结尾（路径：{path}）。";
                    return false;
                }

                expectPropertyAfterDot = true;
                continue;
            }

            if (ch == '[')
            {
                if (expectPropertyAfterDot)
                {
                    error = $"JsonPath 语法无效：'.' 后不能直接跟 '['（路径：{path}）。";
                    return false;
                }

                pos++;
                if (pos >= length)
                {
                    error = $"JsonPath 语法无效：'[' 未闭合（路径：{path}）。";
                    return false;
                }

                if (trimmed[pos] is '\'' or '"')
                {
                    var quote = trimmed[pos++];
                    var sb = new StringBuilder();
                    var closed = false;

                    while (pos < length)
                    {
                        var c = trimmed[pos++];
                        if (c == '\\')
                        {
                            if (pos >= length)
                            {
                                error = $"JsonPath 语法无效：转义序列不完整（路径：{path}）。";
                                return false;
                            }

                            sb.Append(trimmed[pos++]);
                            continue;
                        }

                        if (c == quote)
                        {
                            closed = true;
                            break;
                        }

                        sb.Append(c);
                    }

                    if (!closed)
                    {
                        error = $"JsonPath 语法无效：引号属性名未闭合（路径：{path}）。";
                        return false;
                    }

                    if (pos >= length || trimmed[pos] != ']')
                    {
                        error = $"JsonPath 语法无效：引号属性名后缺少 ']'（路径：{path}）。";
                        return false;
                    }

                    pos++;
                    if (pos < length && trimmed[pos] is not ('.' or '['))
                    {
                        error = $"JsonPath 语法无效：']' 后必须紧跟 '.' 或 '['（路径：{path}）。";
                        return false;
                    }

                    segments.Add(new PathSegment(sb.ToString(), null));
                    continue;
                }

                var closeBracket = trimmed.IndexOf(']', pos);
                if (closeBracket < 0)
                {
                    error = $"JsonPath 语法无效：'[' 未闭合（路径：{path}）。";
                    return false;
                }

                var indexStr = trimmed[pos..closeBracket];
                if (indexStr.Length == 0 ||
                    (indexStr.Length > 1 && indexStr[0] == '0') ||
                    !indexStr.All(char.IsAsciiDigit) ||
                    !int.TryParse(indexStr, NumberStyles.None, CultureInfo.InvariantCulture, out var arrayIndex) ||
                    arrayIndex < 0)
                {
                    error = $"JsonPath 语法无效：数组下标必须为不含前导零的非负整数（实际：{indexStr}，路径：{path}）。";
                    return false;
                }

                pos = closeBracket + 1;
                if (pos < length && trimmed[pos] is not ('.' or '['))
                {
                    error = $"JsonPath 语法无效：']' 后必须紧跟 '.' 或 '['（路径：{path}）。";
                    return false;
                }

                segments.Add(new PathSegment(null, arrayIndex));
                continue;
            }

            if (ch == ']')
            {
                error = $"JsonPath 语法无效：存在未匹配的 ']'（路径：{path}）。";
                return false;
            }

            var start = pos;
            while (pos < length && trimmed[pos] != '.' && trimmed[pos] != '[' && trimmed[pos] != ']')
            {
                pos++;
            }

            var propertyName = trimmed[start..pos];
            if (string.IsNullOrEmpty(propertyName))
            {
                error = $"JsonPath 语法无效：属性名不能为空（路径：{path}）。";
                return false;
            }

            segments.Add(new PathSegment(propertyName, null));
            expectPropertyAfterDot = false;
        }

        if (expectPropertyAfterDot)
        {
            error = $"JsonPath 语法无效：不能以 '.' 结尾（路径：{path}）。";
            return false;
        }

        return true;
    }

    /// <summary>
    /// 按已解析的路径段在 JsonNode 树上提取目标节点。
    /// </summary>
    public static JsonNode? ExtractValue(JsonNode root, IReadOnlyList<PathSegment> segments)
    {
        var current = root;
        for (var i = 0; i < segments.Count; i++)
        {
            if (current is null)
            {
                return null;
            }

            var segment = segments[i];
            if (segment.IsArrayIndex)
            {
                var index = segment.ArrayIndex!.Value;
                if (current is JsonArray arr && index >= 0 && index < arr.Count)
                {
                    current = arr[index];
                    continue;
                }

                return null;
            }

            if (current is JsonObject obj && obj.TryGetPropertyValue(segment.PropertyName!, out current))
            {
                continue;
            }

            return null;
        }

        return current;
    }

    /// <summary>
    /// 将提取结果或默认值严格转换为目标类型（InvariantCulture，禁用 AllowThousands，拒绝 NaN/Infinity、bool 转数值及浮点截断转整数）。
    /// </summary>
    public static bool TryConvertToOutputType(object? value, string outputType, out object? convertedValue)
    {
        convertedValue = null;
        if (value is null)
        {
            return false;
        }

        var normalizedType = outputType.Trim().ToLowerInvariant();
        if (normalizedType == "any")
        {
            convertedValue = UnwrapAnyValue(value);
            return true;
        }

        if (value is JsonValue jsonValue)
        {
            if (normalizedType is "float" or "double" or "integer" or "int")
            {
                if (jsonValue.TryGetValue<bool>(out _))
                {
                    return false;
                }
            }
        }
        else if (value is bool && normalizedType is "float" or "double" or "integer" or "int")
        {
            return false;
        }

        var valueStr = value is IFormattable formattable
            ? formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty
            : value.ToString() ?? string.Empty;
        switch (normalizedType)
        {
            case "string":
                convertedValue = valueStr;
                return true;

            case "float":
                if (float.TryParse(valueStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f))
                {
                    convertedValue = f;
                    return true;
                }

                return false;

            case "double":
                if (double.TryParse(valueStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
                {
                    convertedValue = d;
                    return true;
                }

                return false;

            case "integer":
            case "int":
                if (int.TryParse(valueStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
                {
                    convertedValue = i;
                    return true;
                }

                return false;

            case "boolean":
            case "bool":
                if (bool.TryParse(valueStr, out var b))
                {
                    convertedValue = b;
                    return true;
                }

                return false;

            default:
                return false;
        }
    }

    private static object? UnwrapAnyValue(object value)
    {
        if (value is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<bool>(out var b))
            {
                return b;
            }

            if (jsonValue.TryGetValue<long>(out var l))
            {
                return l;
            }

            if (jsonValue.TryGetValue<ulong>(out var ul))
            {
                return ul;
            }

            if (jsonValue.TryGetValue<double>(out var d))
            {
                return d;
            }

            if (jsonValue.TryGetValue<string>(out var s))
            {
                return s;
            }

            if (jsonValue.TryGetValue<JsonElement>(out var je))
            {
                return UnwrapJsonElement(je);
            }
        }
        else if (value is JsonElement element)
        {
            return UnwrapJsonElement(element);
        }

        return value;
    }

    private static object? UnwrapJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var l) => l,
            JsonValueKind.Number when element.TryGetUInt64(out var ul) => ul,
            JsonValueKind.Number when element.TryGetDouble(out var d) => d,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.Clone()
        };
    }
}
