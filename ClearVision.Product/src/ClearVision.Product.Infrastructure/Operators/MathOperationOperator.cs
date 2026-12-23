using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "数值计算",
    Description = "支持加减乘除、取绝对值、开方等常用运算",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "calc",
    Keywords = new[] { "计算", "数学", "加减乘除", "数值", "判断大小", "运算", "Math", "Calculate", "Add", "Subtract", "Multiply", "Divide" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "有限双精度标量算术与初等函数运算",
    CoreApi = "MathOperationCore (TryNormalizeInputPorts/TryParseParameters/TryConvertToFiniteDouble/TryCompute) + System.Math",
    ImplementationStrategy = "原位大小写不敏感归一化 ValueA/ValueB 并拦截重键冲突，严格按不变区域文化解析有限双精度浮点数（禁用千分位逗号、禁止布尔值隐式转数值），根据单目（Abs/Sqrt/Round）或双目运算分派计算，拦截除零、负数开方及无穷/NaN 溢出并同步输出符号标志。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "对上游几何测量值执行补偿偏移、比例缩放、差值绝对值或平方根换算。", "在无需编写表达式脚本的场景下快速完成两路标量四则与极值运算。" },
    UnsuitableUseCases = new[] { "含三个以上变量或带括号优先级的复合代数公式（应使用脚本算子 CSharpExpression）。", "矩阵、向量或图像像素级的批量代数运算。" },
    KnownLimitations = new[] { "二元运算（加减乘除、取大取小、幂运算、取余）强制要求连接并提供有限数值 ValueB。", "Round 采用 .NET 默认银行家舍入（MidpointRounding.ToEven）取整为浮点数。", "输出派生字段 ResultFloat 与 ResultInt 在超出目标类型范围时会按上下界饱和钳位，而主输出 Result 始终保留有限双精度值。" }
)]
[OperatorGenerationDependency(typeof(MathOperationCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("ValueA", "数值 A", PortDataType.Float, IsRequired = true, Description = "第一操作数（必填有限数值），在减法/除法/幂运算/取余中作为左操作数，也是单目运算的唯一输入。")]
[InputPort("ValueB", "数值 B", PortDataType.Float, IsRequired = false, Description = "第二操作数（右操作数/指数/除数）；单目运算（Abs/Sqrt/Round）无需提供，二元运算时必填。")]
[OutputPort("Result", "结果", PortDataType.Float, Description = "算术运算得到的有限双精度浮点结果。")]
[OutputPort("IsPositive", "大于零", PortDataType.Boolean, Description = "运算结果严格大于 0 时输出 true，等于或小于 0 时输出 false。")]
[OperatorParam("Operation", "运算类型", "enum", DefaultValue = "Add", Options = new[] { "Add|加 (+)", "Subtract|减 (-)", "Multiply|乘 (×)", "Divide|除 (÷)", "Abs|绝对值 (Abs)", "Min|取小 (Min)", "Max|取大 (Max)", "Power|幂运算 (Power)", "Sqrt|平方根 (Sqrt)", "Round|取整 (Round)", "Modulo|取余 (Modulo)" }, Description = "执行的数学运算模式；除法与取余除数不可为 0，平方根输入不可为负数，结果溢出非有限值时报错。")]
public class MathOperationOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.MathOperation;

    public MathOperationOperator(ILogger<MathOperationOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("MathOperation requires input data."));
        }

        if (!MathOperationCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!MathOperationCore.TryParseParameters(@operator, out var operation, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var requiresSecondOperand = MathOperationCore.RequiresSecondOperand(operation);

        if (!MathOperationCore.TryReadRequiredFiniteDouble(inputs, MathOperationCore.ValueAPortName, out var valueA, out var valueAError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(valueAError));
        }

        var valueB = 0.0;
        if (requiresSecondOperand &&
            !MathOperationCore.TryReadRequiredFiniteDouble(inputs, MathOperationCore.ValueBPortName, out valueB, out var valueBError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(valueBError));
        }

        if (!MathOperationCore.TryCompute(operation, valueA, valueB, out var result, out var computeError))
        {
            Logger.LogError("[MathOperation] Computation failed: {Operation}({ValueA}, {ValueB}) - {Error}", operation, valueA, valueB, computeError);
            return Task.FromResult(OperatorExecutionOutput.Failure($"Computation failed: {computeError}"));
        }

        Logger.LogDebug("[MathOperation] {ValueA} {Operation} {ValueB} = {Result}", valueA, operation, valueB, result);

        var clampedFloat = result > float.MaxValue
            ? float.MaxValue
            : result < float.MinValue
                ? float.MinValue
                : (float)result;
        var clampedInt = result >= int.MaxValue
            ? int.MaxValue
            : result <= int.MinValue
                ? int.MinValue
                : (int)result;

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Result", result },
            { "ResultFloat", clampedFloat },
            { "ResultInt", clampedInt },
            { "IsPositive", result > 0 },
            { "IsZero", result == 0 },
            { "IsNegative", result < 0 },
            { "InputA", valueA },
            { "InputB", valueB },
            { "Operation", operation }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return MathOperationCore.ValidateParameters(@operator);
    }
}
