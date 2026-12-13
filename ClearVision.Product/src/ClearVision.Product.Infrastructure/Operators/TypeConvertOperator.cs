// TypeConvertOperator.cs
// 类型转换算子
// 在常见数据类型之间执行安全转换
// 作者：蘅芜君
using System.Globalization;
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
    IconName = "convert"
)]
[AlgorithmInfo(
    Name = "多目标基础标量类型安全转换与格式化",
    CoreApi = "IFormattable.ToString(InvariantCulture) + float/int.TryParse + OperatorValueConverter.TryParseIndustrialBooleanString",
    ImplementationStrategy = "对非空输入同步计算字符串（支持可选自定义格式串）、单精度浮点、32 位整数及工业布尔值四路转换结果，并根据 TargetType 将指定类型绑定至主输出端口 Output，解析失败时安全回退零值。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "在弱类型通信报文、JSON 提取值与下游强类型数值或布尔端口之间做桥接转换。", "一次性获取同一输入值的字符串、浮点、整型与布尔表示以及原始 CLR 类型名。" },
    UnsuitableUseCases = new[] { "要求转换失败时严格抛错中断而非静默回退 0 的高精度计量门控（应使用变量读取/写入的 Exact 模式）。", "数组、字典或图像等复合结构对象的序列化反序列化。" },
    KnownLimitations = new[] { "无法解析为数值的文本在 AsFloat 与 AsInteger 上会静默回退为 0，不会触发算子执行失败。", "非空且不属于标准工业假值（false/0/NG/FAIL/NO/OFF）的普通未知字符串在 AsBoolean 上会被判定为 true。" }
)]
[InputPort("Input", "输入值", PortDataType.Any, IsRequired = true, Description = "待转换的任意非 null 输入值（支持数值、布尔、字符串或实现 IFormattable 的对象）。")]
[OutputPort("Output", "转换输出", PortDataType.Any, Description = "按 TargetType 参数选定的目标类型主转换结果。")]
[OutputPort("AsString", "字符串值", PortDataType.String, Description = "输入值转换后的字符串结果；配置了有效 Format 且输入实现 IFormattable 时按不变文化格式化。")]
[OutputPort("AsFloat", "浮点数值", PortDataType.Float, Description = "输入值转换后的单精度浮点数（true 转 1，false 或无法解析的文本回退为 0）。")]
[OutputPort("AsInteger", "整数值", PortDataType.Integer, Description = "输入值截断或解析后的 32 位整数（浮点数向零截断，无法解析的文本回退为 0）。")]
[OutputPort("AsBoolean", "布尔值", PortDataType.Boolean, Description = "输入值转换后的布尔值（非零数值、true/OK/PASS 及其他非空非假值字符串为 true）。")]
[OutputPort("OriginalType", "原始类型", PortDataType.String, Description = "输入对象转换前的原始 .NET 运行时类型短名称（GetType().Name）。")]
[OperatorParam("TargetType", "Target Type", "enum", DefaultValue = "String", Options = new[] { "String|字符串", "Float|浮点数", "Integer|整数", "Boolean|布尔值" }, Description = "决定主输出端口 Output 返回的目标数据类型（不影响 AsString/AsFloat 等派生端口同步输出）。")]
[OperatorParam("Format", "Format", "string", DefaultValue = "", Description = "转换为字符串时可选的 .NET 格式说明符（如 F2、0000、X4）；格式无效或留空时回退默认 ToString。")]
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
        if (!TryReadInputValue(inputs, out var value))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("TypeConvert requires 'Input' value."));
        }

        var format = GetStringParam(@operator, "Format", "");
        var targetType = GetStringParam(@operator, "TargetType", "String");

        var asString = ConvertToString(value!, format);
        var asFloat = ConvertToFloat(value!);
        var asInteger = ConvertToInteger(value!);
        var asBoolean = ConvertToBoolean(value!);

        object outputValue = targetType.ToLowerInvariant() switch
        {
            "string" => asString,
            "float" => asFloat,
            "integer" => asInteger,
            "boolean" => asBoolean,
            _ => asString
        };

        Logger.LogDebug(
            "[TypeConvert] Source={SourceType}, Target={TargetType}, Output={Output}",
            value!.GetType().Name,
            targetType,
            outputValue);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Output", outputValue },
            { "AsString", asString },
            { "AsFloat", asFloat },
            { "AsInteger", asInteger },
            { "AsBoolean", asBoolean },
            { "OriginalType", value.GetType().Name }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var targetType = GetStringParam(@operator, "TargetType", "String");
        var validTargetTypes = new[] { "String", "Float", "Integer", "Boolean" };
        if (!validTargetTypes.Contains(targetType, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("TargetType must be String, Float, Integer or Boolean.");
        }

        return ValidationResult.Valid();
    }

    private static bool TryReadInputValue(Dictionary<string, object>? inputs, out object? value)
    {
        value = null;
        if (inputs == null)
        {
            return false;
        }

        // Primary key: Input (matches InputPort contract).
        if (inputs.TryGetValue("Input", out value) && value != null)
        {
            return true;
        }

        return false;
    }

    private static string ConvertToString(object value, string format)
    {
        if (!string.IsNullOrEmpty(format) && value is IFormattable formattable)
        {
            try
            {
                return formattable.ToString(format, CultureInfo.InvariantCulture);
            }
            catch
            {
                // Fallback to default formatting.
            }
        }

        return value.ToString() ?? string.Empty;
    }

    private static float ConvertToFloat(object value)
    {
        return value switch
        {
            float f => f,
            double d => (float)d,
            int i => i,
            bool b => b ? 1f : 0f,
            _ => float.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0f
        };
    }

    private static int ConvertToInteger(object value)
    {
        return value switch
        {
            int i => i,
            float f => (int)f,
            double d => (int)d,
            bool b => b ? 1 : 0,
            _ => int.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0
        };
    }

    private static bool ConvertToBoolean(object value)
    {
        return value switch
        {
            bool b => b,
            int i => i != 0,
            float f => Math.Abs(f) > float.Epsilon,
            double d => Math.Abs(d) > double.Epsilon,
            _ => TryParseBoolean(value.ToString())
        };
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
}
