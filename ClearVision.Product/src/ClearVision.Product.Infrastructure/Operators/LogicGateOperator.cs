using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "逻辑门",
    Description = "布尔逻辑运算 (AND, OR, NOT, XOR, NAND, NOR)",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "logic"
)]
[AlgorithmInfo(
    Name = "布尔代数单目与双目逻辑门求值",
    CoreApi = "TryConvertToBool 宽容布尔归一化 + C# 布尔逻辑运算符 (&&, ||, !, ^)",
    ImplementationStrategy = "将布尔值、非零整数/浮点数以及 true/false/yes/no/on/off 字符串归一化转换为布尔标量，对 NOT 单目运算忽略 InputB，其余二元门校验两路输入后执行真值表求值。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "组合多路 OK/NG 判定输出以形成工位综合放行或报警信号。", "对触发信号或状态标志执行取反（NOT）或互斥（XOR）控制。" },
    UnsuitableUseCases = new[] { "超过两路输入的批量布尔归约（需级联多个逻辑门或使用脚本算子）。", "整数按位掩码（Bitwise）运算。" },
    KnownLimitations = new[] { "除 NOT 运算外，其余五种二元逻辑操作均强制要求提供可转换为布尔值的 InputB，缺失时直接返回失败。", "普通非布尔语义字符串（如任意业务文本）无法隐式按非空转 true，将触发类型校验失败。" }
)]
[InputPort("InputA", "输入 A", PortDataType.Boolean, IsRequired = true, Description = "第一路必填逻辑输入，支持布尔、数值（非0为true）及 true/false/yes/no/on/off/1/0 文本。")]
[InputPort("InputB", "输入 B", PortDataType.Boolean, IsRequired = false, Description = "第二路逻辑输入；NOT 模式下忽略，AND/OR/XOR/NAND/NOR 二元运算模式下必须提供有效值。")]
[OutputPort("Result", "输出", PortDataType.Boolean, Description = "按所选逻辑门真值表计算得到的布尔结果。")]
[OperatorParam("Operation", "逻辑操作", "enum", DefaultValue = "AND", Description = "布尔逻辑门类型；选择 NOT 时仅对 InputA 取反，其余模式对 InputA 与 InputB 执行双目运算。", Options = new[]
{
    "AND|与(AND)",
    "OR|或(OR)",
    "NOT|非(NOT)",
    "XOR|异或(XOR)",
    "NAND|与非(NAND)",
    "NOR|或非(NOR)"
})]
public class LogicGateOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LogicGate;

    public LogicGateOperator(ILogger<LogicGateOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("LogicGate requires input data."));
        }

        var operation = GetStringParam(@operator, "Operation", "AND");
        if (!TryConvertToBool(inputs.TryGetValue("InputA", out var valAObj) ? valAObj : null, out var inputA))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("InputA must be a valid boolean-compatible value."));
        }

        var inputB = false;
        if (!operation.Equals("NOT", StringComparison.OrdinalIgnoreCase))
        {
            if (!inputs.TryGetValue("InputB", out var valBObj) || !TryConvertToBool(valBObj, out inputB))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("InputB must be provided for binary logic operations."));
            }
        }

        var result = operation.ToUpperInvariant() switch
        {
            "AND" => inputA && inputB,
            "OR" => inputA || inputB,
            "NOT" => !inputA,
            "XOR" => inputA ^ inputB,
            "NAND" => !(inputA && inputB),
            "NOR" => !(inputA || inputB),
            _ => throw new ArgumentException($"Unsupported operation: {operation}")
        };

        Logger.LogDebug("[LogicGate] {InputA} {Operation} {InputB} = {Result}", inputA, operation, inputB, result);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Result", result },
            { "InputA", inputA },
            { "InputB", inputB },
            { "Operation", operation }
        }));
    }

    private static bool TryConvertToBool(object? value, out bool result)
    {
        result = false;
        if (value is null)
        {
            return false;
        }

        switch (value)
        {
            case bool b:
                result = b;
                return true;
            case int i:
                result = i != 0;
                return true;
            case long l:
                result = l != 0;
                return true;
            case double d:
                result = Math.Abs(d) > double.Epsilon;
                return true;
            case float f:
                result = Math.Abs(f) > float.Epsilon;
                return true;
            case string s:
                if (bool.TryParse(s, out var parsedBool))
                {
                    result = parsedBool;
                    return true;
                }

                if (int.TryParse(s, out var parsedInt))
                {
                    result = parsedInt != 0;
                    return true;
                }

                if (s.Equals("yes", StringComparison.OrdinalIgnoreCase) || s.Equals("on", StringComparison.OrdinalIgnoreCase))
                {
                    result = true;
                    return true;
                }

                if (s.Equals("no", StringComparison.OrdinalIgnoreCase) || s.Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    result = false;
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var operation = GetStringParam(@operator, "Operation", "AND");
        var validOperations = new[] { "AND", "OR", "NOT", "XOR", "NAND", "NOR" };

        if (!validOperations.Contains(operation, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"Operation must be one of: {string.Join(", ", validOperations)}");
        }

        return ValidationResult.Valid();
    }
}
