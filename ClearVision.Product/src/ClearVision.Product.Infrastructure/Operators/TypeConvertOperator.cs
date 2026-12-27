// TypeConvertOperator.cs
// 类型转换算子
// 在常见数据类型之间执行安全转换
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "类型转换",
    Description = "在字符串、浮点、整数、布尔等类型之间转换输入数据。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "convert",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多目标基础标量类型安全转换与格式化",
    CoreApi = "TypeConvertCore（IFormattable.ToString(InvariantCulture) + NumberStyles.Float/Integer TryParse + 非有限/溢出拦截 + OperatorValueConverter.TryParseIndustrialBooleanString）",
    ImplementationStrategy = "仅对声明端口 Input 执行大小写不敏感原位归一化与重键冲突拦截；对非空输入同步计算不变文化字符串（捕获非法格式串并返回 Failure）、单精度浮点、32 位整数及工业布尔值四路结果，严格拦截 NaN/Infinity 及目标数值溢出，并根据 TargetType 输出主端口 Output。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "在弱类型通信报文、JSON 提取值与下游强类型数值或布尔端口之间做桥接转换。", "一次性获取同一输入值的字符串、浮点、整型与布尔表示以及原始 CLR 类型名。" },
    UnsuitableUseCases = new[] { "要求普通非数值文本在转换数值时也严格报错中断的高精度计量门控（应使用变量读取/写入的 Exact 模式）。", "数组、字典或图像等复合结构对象的序列化反序列化。" },
    KnownLimitations = new[] { "无法解析为数值且非 NaN/Infinity 的普通文本在 AsFloat 与 AsInteger 上会静默回退为 0，不会触发算子执行失败。", "当 TargetType 不是 Float/Integer 时，无关派生数值端口若仅因超出 float/Int32 范围溢出（非 NaN/Infinity）会安全回退为 0；非有限数（NaN/Infinity）在任意模式下均会返回失败。", "非空且不属于标准工业假值（false/0/NG/FAIL/NO/OFF）的普通未知字符串在 AsBoolean 上会被判定为 true。" }
)]
[OperatorGenerationDependency(typeof(TypeConvertCore))]
[OperatorGenerationDependency(typeof(OperatorValueConverter))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Input", "输入值", PortDataType.Any, IsRequired = true, Description = "待转换的任意非 null 输入值（支持数值、布尔、字符串或实现 IFormattable 的对象）。")]
[OutputPort("Output", "转换输出", PortDataType.Any, Description = "按 TargetType 参数选定的目标类型主转换结果。")]
[OutputPort("AsString", "字符串值", PortDataType.String, Description = "输入值转换后的字符串结果；配置了有效 Format 且输入实现 IFormattable 时按不变文化格式化，非法格式串返回失败。")]
[OutputPort("AsFloat", "浮点数值", PortDataType.Float, Description = "输入值转换后的单精度浮点数（true 转 1，false 或无法解析的普通文本回退为 0；非有限数或溢出返回失败）。")]
[OutputPort("AsInteger", "整数值", PortDataType.Integer, Description = "输入值截断或解析后的 32 位整数（浮点数向零截断，无法解析的普通文本回退为 0；非有限数或溢出返回失败）。")]
[OutputPort("AsBoolean", "布尔值", PortDataType.Boolean, Description = "输入值转换后的布尔值（非零数值、true/OK/PASS 及其他非空非假值字符串为 true）。")]
[OutputPort("OriginalType", "原始类型", PortDataType.String, Description = "输入对象转换前的原始 .NET 运行时类型短名称（GetType().Name）。")]
[OperatorParam("TargetType", "Target Type", "enum", DefaultValue = "String", Options = new[] { "String|字符串", "Float|浮点数", "Integer|整数", "Boolean|布尔值" }, Description = "决定主输出端口 Output 返回的目标数据类型（不影响 AsString/AsFloat 等派生端口同步输出）。")]
[OperatorParam("Format", "Format", "string", DefaultValue = "", Description = "转换为字符串时可选的 .NET 格式说明符（如 F2、0000、X4）；格式无效时返回失败。")]
public class TypeConvertOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.TypeConvert;

    public TypeConvertOperator(ILogger<TypeConvertOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TypeConvertCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (inputs is null ||
            !inputs.TryGetValue(TypeConvertCore.InputPortName, out var value) ||
            value is null ||
            value is System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined })
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("TypeConvert requires 'Input' value."));
        }

        if (!TypeConvertCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TypeConvertCore.TryConvertAll(value, parameters.Format, parameters.TargetType, out var converted, out var convertError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(convertError));
        }

        var outputValue = TypeConvertCore.SelectOutput(converted, parameters.TargetType);

        Logger.LogDebug(
            "[TypeConvert] Source={SourceType}, Target={TargetType}, Output={Output}",
            converted.OriginalType,
            parameters.TargetType,
            outputValue);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Output", outputValue },
            { "AsString", converted.AsString },
            { "AsFloat", converted.AsFloat },
            { "AsInteger", converted.AsInteger },
            { "AsBoolean", converted.AsBoolean },
            { "OriginalType", converted.OriginalType }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return TypeConvertCore.ValidateParameters(@operator);
    }
}
