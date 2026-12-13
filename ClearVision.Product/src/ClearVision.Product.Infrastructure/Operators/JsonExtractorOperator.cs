using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "JSON 提取器",
    Description = "按 JSONPath 从字符串中提取字段",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "json"
)]
[AlgorithmInfo(
    Name = "基于 JsonNode 的轻量级路径寻址与类型转换提取",
    CoreApi = "System.Text.Json.Nodes.JsonNode.Parse + 点号/下标分段导航 + InvariantCulture 类型转换",
    ImplementationStrategy = "使用 JsonNode.Parse 解析输入 JSON 文本，剥离可选前缀 $. 后按点号和单层数组下标 [i] 逐级遍历 JsonObject/JsonArray，并将命中节点或回退默认值转换为目标 CLR 标量类型。",
    TimeComplexity = "O(L + D)，L 为 JSON 文本长度，D 为路径层级深度",
    TypicalLatency = "< 0.3 ms（常规千字节级报文）",
    SpaceComplexity = "O(L)",
    SuitableUseCases = new[] { "从 HTTP 接口响应、MES 报文或 TCP JSON 负载中提取指定业务字段。", "将提取出的 JSON 节点直接强类型化为 Float/Double/Integer/Boolean 供下游判定。" },
    UnsuitableUseCases = new[] { "包含通配符（*）、递归下降（..）或谓词过滤表达式（?[...]）的复杂标准 JSONPath 查询。", "超大流式 JSON 文件的零拷贝增量解析。" },
    KnownLimitations = new[] { "路径解析仅支持以 . 分隔的属性名及每段最多一个非负整数数组下标（如 $.items[0].value），不支持多维连续下标如 a[0][1]。", "当路径未命中且 Required=false 时，DefaultValue 也必须能合法转换为所配置的 OutputType，否则仍会返回失败。" }
)]
[InputPort("Json", "JSON字符串", PortDataType.String, IsRequired = true, Description = "待解析的合法 JSON 格式文本输入，不能为空或纯空白字符串。")]
[OutputPort("Value", "提取值", PortDataType.Any, Description = "按 OutputType 转换后的提取结果；路径未命中且非必需时输出转换后的默认值。")]
[OutputPort("IsSuccess", "是否命中路径", PortDataType.Boolean, Description = "JSONPath 对应节点存在且非 null 时为 true；未命中回退默认值时为 false。")]
[OperatorParam("JsonPath", "JSONPath", "string", DefaultValue = "$.data", Description = "目标字段提取路径，支持 $ 根节点、点号属性层级与单层数组索引（如 $.data.items[0].score）。")]
[OperatorParam("OutputType", "输出类型", "string", DefaultValue = "Any", Description = "提取结果的目标转换类型，支持 Any、String、Float、Double、Integer/Int、Boolean/Bool。")]
[OperatorParam("DefaultValue", "默认值", "string", DefaultValue = "", Description = "当目标路径不存在且 Required 为 false 时使用的回退文本值，会同步按 OutputType 执行类型转换。")]
[OperatorParam("Required", "是否必需", "bool", DefaultValue = false, Description = "为 true 时若指定 JSONPath 未找到对应节点或节点为 null，算子直接返回失败而非回退默认值。")]
public class JsonExtractorOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.JsonExtractor;

    public JsonExtractorOperator(ILogger<JsonExtractorOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("JsonExtractor 算子需要输入数据"));
        }

        if (!inputs.TryGetValue("Json", out var jsonObj) || jsonObj == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供 Json 输入"));
        }

        var jsonString = jsonObj.ToString();
        if (string.IsNullOrWhiteSpace(jsonString))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Json 输入为空"));
        }

        var jsonPath = GetStringParam(@operator, "JsonPath", "$.data");
        var outputType = GetStringParam(@operator, "OutputType", "Any");
        var defaultValue = GetStringParam(@operator, "DefaultValue", string.Empty);
        var required = GetBoolParam(@operator, "Required", false);

        try
        {
            JsonNode? rootNode;
            try
            {
                rootNode = JsonNode.Parse(jsonString);
            }
            catch (JsonException ex)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"JSON 解析失败: {ex.Message}"));
            }

            if (rootNode == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("JSON 解析结果为空"));
            }

            var extractedValue = ExtractValue(rootNode, jsonPath);
            if (extractedValue == null)
            {
                if (required)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"未找到路径 '{jsonPath}' 对应值"));
                }

                if (!TryConvertToOutputType(defaultValue, outputType, out var defaultResult))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"DefaultValue cannot be converted to output type '{outputType}'."));
                }

                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    { "Value", defaultResult ?? string.Empty },
                    { "IsSuccess", false }
                }));
            }

            if (!TryConvertToOutputType(extractedValue, outputType, out var result))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure($"Extracted value cannot be converted to output type '{outputType}'."));
            }

            Logger.LogDebug(
                "[JsonExtractor] JsonPath={JsonPath}, IsSuccess=true, ValueType={ValueType}",
                jsonPath,
                result?.GetType().Name ?? "null");

            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "Value", result ?? string.Empty },
                { "IsSuccess", true }
            }));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[JsonExtractor] 提取失败: {JsonPath}", jsonPath);
            return Task.FromResult(OperatorExecutionOutput.Failure($"JSON 提取失败: {ex.Message}"));
        }
    }

    private static JsonNode? ExtractValue(JsonNode root, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "$")
        {
            return root;
        }

        var normalizedPath = path.StartsWith("$", StringComparison.Ordinal) ? path[1..] : path;
        if (normalizedPath.StartsWith(".", StringComparison.Ordinal))
        {
            normalizedPath = normalizedPath[1..];
        }

        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return root;
        }

        var segments = normalizedPath.Split('.');
        var current = root;

        foreach (var segment in segments)
        {
            if (current == null)
            {
                return null;
            }

            var bracketIndex = segment.IndexOf('[');
            if (bracketIndex >= 0)
            {
                var propertyName = bracketIndex > 0 ? segment[..bracketIndex] : null;
                var indexStr = segment[(bracketIndex + 1)..].TrimEnd(']');

                if (!string.IsNullOrEmpty(propertyName) && current is JsonObject obj)
                {
                    if (!obj.TryGetPropertyValue(propertyName, out current))
                    {
                        return null;
                    }
                }

                if (int.TryParse(indexStr, out var index) && current is JsonArray arr)
                {
                    if (index < 0 || index >= arr.Count)
                    {
                        return null;
                    }

                    current = arr[index];
                    continue;
                }

                return null;
            }

            if (current is JsonObject jsonObj)
            {
                if (!jsonObj.TryGetPropertyValue(segment, out current))
                {
                    return null;
                }

                continue;
            }

            return null;
        }

        return current;
    }

    private static bool TryConvertToOutputType(object? value, string outputType, out object? convertedValue)
    {
        convertedValue = null;
        if (value == null)
        {
            return false;
        }

        var valueStr = value.ToString() ?? string.Empty;
        switch (outputType.ToLowerInvariant())
        {
            case "string":
                convertedValue = valueStr;
                return true;
            case "float":
                if (float.TryParse(valueStr, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f))
                {
                    convertedValue = f;
                    return true;
                }

                return false;
            case "double":
                if (double.TryParse(valueStr, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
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
                convertedValue = value;
                return true;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var jsonPath = GetStringParam(@operator, "JsonPath", "$.data");
        var outputType = GetStringParam(@operator, "OutputType", "Any");

        if (string.IsNullOrWhiteSpace(jsonPath))
        {
            return ValidationResult.Invalid("JsonPath 不能为空");
        }

        var validTypes = new[] { "Any", "String", "Float", "Double", "Integer", "Int", "Boolean", "Bool" };
        if (!validTypes.Contains(outputType, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"OutputType 必须是以下之一: {string.Join(", ", validTypes)}");
        }

        return ValidationResult.Valid();
    }
}
