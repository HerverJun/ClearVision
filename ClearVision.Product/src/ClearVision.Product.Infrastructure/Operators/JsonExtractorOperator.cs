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
    IconName = "json",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "基于 JsonNode 的轻量级路径寻址与严格类型转换提取",
    CoreApi = "JsonExtractorCore（端口大小写归一化 + 严格 JSONPath 解析 + InvariantCulture 类型转换）+ JsonNode.Parse",
    ImplementationStrategy = "原位归一化 Json 端口并拦截大小写冲突，校验 JSONPath 语法（支持 $ 根节点、点号层级、引号转义属性名及非负整数数组下标），使用 JsonNode.Parse 解析 JSON 报文后导航并严格转换输出类型（禁用 AllowThousands，拒绝 NaN/Infinity 与 bool 转数值）。",
    TimeComplexity = "O(L + D)，L 为 JSON 文本长度，D 为路径层级深度",
    TypicalLatency = "< 0.3 ms（常规千字节级报文）",
    SpaceComplexity = "O(L)",
    SuitableUseCases = new[] { "从 HTTP 接口响应、MES 报文或 TCP JSON 负载中提取指定业务字段。", "将提取出的 JSON 节点直接强类型化为 Float/Double/Integer/Boolean 供下游判定。" },
    UnsuitableUseCases = new[] { "包含通配符（*）、递归下降（..）或谓词过滤表达式（?[...]）的复杂标准 JSONPath 查询。", "超大流式 JSON 文件的零拷贝增量解析。" },
    KnownLimitations = new[] { "不支持通配符、递归下降及过滤表达式。", "当路径未命中且 Required=false 时，DefaultValue 也必须能合法转换为所配置的 OutputType，否则仍会返回失败。" }
)]
[OperatorGenerationDependency(typeof(JsonExtractorCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Json", "JSON字符串", PortDataType.String, IsRequired = true, Description = "待解析的合法 JSON 格式文本输入，不能为空或纯空白字符串。")]
[OutputPort("Value", "提取值", PortDataType.Any, Description = "按 OutputType 转换后的提取结果；路径未命中且非必需时输出转换后的默认值。")]
[OutputPort("IsSuccess", "是否命中路径", PortDataType.Boolean, Description = "JSONPath 对应节点存在且非 null 时为 true；未命中回退默认值时为 false。")]
[OperatorParam("JsonPath", "JSONPath", "string", DefaultValue = "$.data", Description = "目标字段提取路径，支持 $ 根节点、点号属性层级、引号属性名（$['a.b']）与非负整数数组索引（如 $.data.items[0].score）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!JsonExtractorCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("JsonExtractor 算子需要输入数据"));
        }

        if (!inputs.TryGetValue(JsonExtractorCore.JsonPortName, out var jsonObj) || jsonObj == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供 Json 输入"));
        }

        var jsonString = jsonObj.ToString();
        if (string.IsNullOrWhiteSpace(jsonString))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Json 输入为空"));
        }

        if (!JsonExtractorCore.TryParseParameters(
                @operator,
                out var jsonPath,
                out var segments,
                out var outputType,
                out var defaultValue,
                out var required,
                out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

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

            var extractedValue = JsonExtractorCore.ExtractValue(rootNode, segments);
            if (extractedValue == null)
            {
                if (required)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"未找到路径 '{jsonPath}' 对应值"));
                }

                if (!JsonExtractorCore.TryConvertToOutputType(defaultValue, outputType, out var defaultResult))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"DefaultValue cannot be converted to output type '{outputType}'."));
                }

                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    { "Value", defaultResult ?? string.Empty },
                    { "IsSuccess", false }
                }));
            }

            if (!JsonExtractorCore.TryConvertToOutputType(extractedValue, outputType, out var result))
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogError(ex, "[JsonExtractor] 提取失败: {JsonPath}", jsonPath);
            return Task.FromResult(OperatorExecutionOutput.Failure($"JSON 提取失败: {ex.Message}"));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return JsonExtractorCore.ValidateParameters(@operator);
    }
}
