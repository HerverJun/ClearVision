// ScriptOperator.cs
// 脚本算子
// 执行内嵌受控表达式并输出脚本运行结果
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "脚本算子",
    Description = "运行用户自定义 C# 表达式。",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "script",
    Version = "1.1.0",
    Keywords = new[] { "script", "custom", "code", "expression", "formula" }
)]
[AlgorithmInfo(
    Name = "受限沙箱多语句赋值与纯托管递归下降表达式求值",
    CoreApi = "ScriptOperatorCore（词法分析 + 深度受限递归下降求值 + 严格数值/端口归一化校验）",
    ImplementationStrategy = "仅对声明端口 Input1~Input4 执行原位大小写不敏感归一化与重键冲突拦截（保留未识别扩展键但隔离于脚本上下文外）；按换行或分号切分多条语句，严格解析 Timeout（无静默夹紧）与 CSharpExpression 语言模式；通过纯托管递归下降求值器执行算术/比较/逻辑运算，使用 NumberStyles.Float + InvariantCulture 拒绝欧式逗号与非有限数值，拦截 bool 算术、除零/模零、溢出与深层递归栈溢出，并在每步响应取消令牌与超时。",
    TimeComplexity = "O(S * T)，S 为语句条数，T 为单条表达式词法单元数",
    TypicalLatency = "< 0.5 ms",
    SpaceComplexity = "O(S + T + D)，D 为最大嵌套深度（上限 64）",
    SuitableUseCases = new[] { "多路测量数值的线性组合、公差换算公式及布尔条件组合求值。", "通过中间变量分步赋值同时计算并产出 Output1 与 Output2 两路标量结果。" },
    UnsuitableUseCases = new[] { "调用 Math.Sin 等任意方法、访问对象属性成员、循环控制流或完整 Roslyn C# 脚本。", "字符串插值拼接或复杂集合/图像对象操作。" },
    KnownLimitations = new[] { "严格仅支持 CSharpExpression 模式，显式禁止任何带括号的函数调用（触发 SCRIPT_FUNCTION_UNSUPPORTED）。", "参与算术与关系比较的操作数必须为有限数值（禁止 bool 隐式转数值、千分位/欧式逗号数字及 NaN/Infinity）；最大嵌套深度 64。" }
)]
[OperatorGenerationDependency(typeof(ScriptOperatorCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Input1", "输入 1", PortDataType.Any, IsRequired = false, Description = "表达式变量 Input1；未连线时在求值上下文中默认初始化为数值 0。")]
[InputPort("Input2", "输入 2", PortDataType.Any, IsRequired = false, Description = "表达式变量 Input2；未连线时在求值上下文中默认初始化为数值 0。")]
[InputPort("Input3", "输入 3", PortDataType.Any, IsRequired = false, Description = "表达式变量 Input3；未连线时在求值上下文中默认初始化为数值 0。")]
[InputPort("Input4", "输入 4", PortDataType.Any, IsRequired = false, Description = "表达式变量 Input4；未连线时在求值上下文中默认初始化为数值 0。")]
[OutputPort("Output1", "输出 1", PortDataType.Any, Description = "主输出端口；接收显式赋给 Output1 的值，或最后一条无赋值目标表达式的求值结果（未赋值时为空字符串）。")]
[OutputPort("Output2", "输出 2", PortDataType.Any, Description = "第二输出端口；仅当语句显式对 Output2 赋值时产出对应结果，否则输出空字符串。")]
[OperatorParam("ScriptLanguage", "Script Language", "enum", DefaultValue = "CSharpExpression", Options = new[] { "CSharpExpression|C#表达式" }, Description = "表达式求值语言模式，当前受控沙箱仅支持精确匹配 CSharpExpression。")]
[OperatorParam("Code", "Code", "string", DefaultValue = "Input1 + Input2", Description = "待求值的单条或多条表达式语句（以分号或换行分隔），支持变量赋值、四则运算、比较及 and/or/not 逻辑。")]
[OperatorParam("Timeout", "Timeout (ms)", "int", DefaultValue = ScriptOperatorCore.DefaultTimeoutMs, Min = ScriptOperatorCore.MinTimeoutMs, Max = ScriptOperatorCore.MaxTimeoutMs, Description = "单次表达式语句序列求值的取消超时时间（毫秒，范围 1~120000）。")]
public class ScriptOperator : OperatorBase
{
    internal const string UnsupportedLanguageCode = ScriptOperatorCore.UnsupportedLanguageCode;
    internal const string InvalidLanguageCode = ScriptOperatorCore.InvalidLanguageCode;
    internal const string InvalidAssignmentCode = ScriptOperatorCore.InvalidAssignmentCode;
    internal const string UnresolvedVariableCode = ScriptOperatorCore.UnresolvedVariableCode;
    internal const string UnsupportedFunctionCode = ScriptOperatorCore.UnsupportedFunctionCode;
    internal const string InvalidExpressionCode = ScriptOperatorCore.InvalidExpressionCode;

    public override OperatorType OperatorType => OperatorType.ScriptOperator;

    public ScriptOperator(ILogger<ScriptOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!ScriptOperatorCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ScriptOperatorCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(parameters.TimeoutMs);

        try
        {
            if (!ScriptOperatorCore.TryExecute(parameters, inputs, out var outputs, out var executionError, cts.Token))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(executionError));
            }

            // 透传输入 ImageWrapper 时按实例去重执行 PreserveFlowValue，避免生命周期退出释放输入后悬空
            HashSet<ImageWrapper>? preservedImages = null;
            foreach (var key in outputs.Keys.ToArray())
            {
                if (outputs[key] is ImageWrapper img)
                {
                    preservedImages ??= new HashSet<ImageWrapper>(ReferenceEqualityComparer.Instance);
                    if (preservedImages.Add(img))
                    {
                        outputs[key] = PreserveFlowValue(img);
                    }
                }
            }

            return Task.FromResult(OperatorExecutionOutput.Success(outputs));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{InvalidExpressionCode}: Script execution timed out after {parameters.TimeoutMs} ms."));
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ScriptOperatorCore.ValidateParameters(@operator);
    }
}
