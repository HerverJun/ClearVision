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
    IconName = "logic",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "布尔代数单目与双目逻辑门求值",
    CoreApi = "LogicGateCore (TryNormalizeInputPorts/TryParseParameters/TryConvertToBool/Evaluate)",
    ImplementationStrategy = "原位大小写不敏感归一化 InputA/InputB 并拦截重键冲突，将布尔值、有限数值（非零为 true）以及 true/false/yes/no/on/off/整数文本归一化为布尔标量，拒绝 NaN/Infinity 及非法文本；对 NOT 单目运算忽略 InputB，其余二元门校验两路输入后执行真值表求值。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "组合多路 OK/NG 判定输出以形成工位综合放行或报警信号。", "对触发信号或状态标志执行取反（NOT）或互斥（XOR）控制。" },
    UnsuitableUseCases = new[] { "超过两路输入的批量布尔归约（需级联多个逻辑门或使用脚本算子）。", "整数按位掩码（Bitwise）运算。" },
    KnownLimitations = new[] { "除 NOT 运算外，其余五种二元逻辑操作均强制要求提供可转换为布尔值的 InputB，缺失时直接返回失败。", "非有限浮点数（NaN/Infinity）及普通非布尔语义字符串将触发类型校验失败。" }
)]
[OperatorGenerationDependency(typeof(LogicGateCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("InputA", "输入 A", PortDataType.Boolean, IsRequired = true, Description = "第一路必填逻辑输入，支持布尔、有限数值（非0为true）及 true/false/yes/no/on/off/1/0 文本。")]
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

        if (!LogicGateCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!LogicGateCore.TryParseParameters(@operator, out var operation, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!LogicGateCore.TryConvertToBool(
                inputs.TryGetValue(LogicGateCore.InputAPortName, out var valAObj) ? valAObj : null,
                out var inputA))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("InputA must be a valid boolean-compatible value."));
        }

        var inputB = false;
        if (!LogicGateCore.IsUnaryOperation(operation))
        {
            if (!inputs.TryGetValue(LogicGateCore.InputBPortName, out var valBObj) ||
                !LogicGateCore.TryConvertToBool(valBObj, out inputB))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("InputB must be provided for binary logic operations."));
            }
        }

        var result = LogicGateCore.Evaluate(operation, inputA, inputB);

        Logger.LogDebug("[LogicGate] {InputA} {Operation} {InputB} = {Result}", inputA, operation, inputB, result);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Result", result },
            { "InputA", inputA },
            { "InputB", inputB },
            { "Operation", operation }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return LogicGateCore.ValidateParameters(@operator);
    }
}
