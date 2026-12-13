using System.Globalization;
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
    Keywords = new[] { "计算", "数学", "加减乘除", "数值", "判断大小", "运算", "Math", "Calculate", "Add", "Subtract", "Multiply", "Divide" }
)]
[AlgorithmInfo(
    Name = "有限双精度标量算术与初等函数运算",
    CoreApi = "System.Math (Abs/Min/Max/Pow/Sqrt/Round) + double 四则与取余运算 + double.IsFinite 校验",
    ImplementationStrategy = "按不变区域文化将输入端口解析为有限双精度浮点数，根据单目（Abs/Sqrt/Round）或双目运算分派计算，拦截除零、负数开方及无穷/NaN 溢出并同步输出符号标志。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "对上游几何测量值执行补偿偏移、比例缩放、差值绝对值或平方根换算。", "在无需编写表达式脚本的场景下快速完成两路标量四则与极值运算。" },
    UnsuitableUseCases = new[] { "含三个以上变量或带括号优先级的复合代数公式（应使用脚本算子 CSharpExpression）。", "矩阵、向量或图像像素级的批量代数运算。" },
    KnownLimitations = new[] { "二元运算（加减乘除、取大取小、幂运算、取余）强制要求连接并提供有限数值 ValueB。", "Round 采用 .NET 默认银行家舍入（MidpointRounding.ToEven）取整为浮点数。" }
)]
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

        var operation = GetStringParam(@operator, "Operation", "Add").Trim();
        var requiresSecondOperand = RequiresSecondOperand(operation);

        if (!TryGetRequiredFiniteInputDouble(inputs, "ValueA", out var valueA, out var valueAError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(valueAError));
        }

        var valueB = 0.0;
        if (requiresSecondOperand &&
            !TryGetRequiredFiniteInputDouble(inputs, "ValueB", out valueB, out var valueBError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(valueBError));
        }

        double result;
        try
        {
            result = operation.ToLowerInvariant() switch
            {
                "add" => valueA + valueB,
                "subtract" => valueA - valueB,
                "multiply" => valueA * valueB,
                "divide" => valueB != 0 ? valueA / valueB : throw new DivideByZeroException("Divisor cannot be zero."),
                "abs" => Math.Abs(valueA),
                "min" => Math.Min(valueA, valueB),
                "max" => Math.Max(valueA, valueB),
                "power" => Math.Pow(valueA, valueB),
                "sqrt" => valueA >= 0 ? Math.Sqrt(valueA) : throw new ArgumentException("Cannot calculate sqrt for a negative number."),
                "round" => Math.Round(valueA),
                "modulo" => valueB != 0 ? valueA % valueB : throw new DivideByZeroException("Modulo divisor cannot be zero."),
                _ => throw new ArgumentException($"Unsupported operation: {operation}")
            };

            if (!double.IsFinite(result))
            {
                throw new ArithmeticException("Computation result must be a finite number.");
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[MathOperation] Computation failed: {Operation}({ValueA}, {ValueB})", operation, valueA, valueB);
            return Task.FromResult(OperatorExecutionOutput.Failure($"Computation failed: {ex.Message}"));
        }

        Logger.LogDebug("[MathOperation] {ValueA} {Operation} {ValueB} = {Result}", valueA, operation, valueB, result);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Result", result },
            { "ResultFloat", (float)result },
            { "ResultInt", (int)result },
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
        var operation = GetStringParam(@operator, "Operation", "Add");
        var validOperations = new[]
        {
            "Add", "Subtract", "Multiply", "Divide",
            "Abs", "Min", "Max", "Power", "Sqrt", "Round", "Modulo"
        };

        if (!validOperations.Contains(operation, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"Operation must be one of: {string.Join(", ", validOperations)}");
        }

        return ValidationResult.Valid();
    }

    private static bool RequiresSecondOperand(string operation)
    {
        return operation.ToLowerInvariant() switch
        {
            "add" => true,
            "subtract" => true,
            "multiply" => true,
            "divide" => true,
            "min" => true,
            "max" => true,
            "power" => true,
            "modulo" => true,
            _ => false
        };
    }

    private static bool TryGetRequiredFiniteInputDouble(
        Dictionary<string, object> inputs,
        string key,
        out double value,
        out string errorMessage)
    {
        value = 0;
        errorMessage = string.Empty;

        if (!inputs.TryGetValue(key, out var rawValue) || rawValue == null)
        {
            errorMessage = $"Input '{key}' is required.";
            return false;
        }

        if (!TryConvertToDouble(rawValue, out value))
        {
            errorMessage = $"Input '{key}' must be a valid number.";
            return false;
        }

        if (!double.IsFinite(value))
        {
            errorMessage = $"Input '{key}' must be a finite number.";
            return false;
        }

        return true;
    }

    private static bool TryConvertToDouble(object raw, out double value)
    {
        value = 0;

        switch (raw)
        {
            case double d:
                value = d;
                return true;
            case float f:
                value = f;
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
            case int i:
                value = i;
                return true;
            case uint ui:
                value = ui;
                return true;
            case long l:
                value = l;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal m:
                value = (double)m;
                return true;
            case string text:
                return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
            case IFormattable formattable:
                return double.TryParse(formattable.ToString(null, CultureInfo.InvariantCulture), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
            default:
                return double.TryParse(raw.ToString(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
        }
    }
}
