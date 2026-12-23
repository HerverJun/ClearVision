// TryCatchOperator.cs
// Try 分支透传算子
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Try 分支透传算子。
/// 算子本身不执行异常捕获，仅把输入透传到 Try 输出并返回无错误状态。
/// </summary>
[OperatorMeta(
    DisplayName = "Try分支透传",
    Description = "将输入透传到 Try 分支并输出空 Catch/无错误状态；本算子不捕获下游异常。",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "trycatch",
    Keywords = new[] { "Try", "Catch", "passthrough", "branch", "异常捕获", "Try-Catch 流程控制" },
    Version = "1.0.1"
)]
[OperatorGenerationDependency(typeof(FlowUtilityCore))]
[AlgorithmInfo(
    Name = "兼容拓扑的 Try 分支零拷贝/引用计数透传",
    CoreApi = "inputs.TryGetValue(Input) + ImageWrapper.AddRef -> Try 端口透传",
    ImplementationStrategy = "作为历史流程拓扑兼容的同步透传节点，读取可选 Input 输入（若为 ImageWrapper 则增加引用计数防止提前释放）后直接写入 Try 端口，同时固定输出 Catch=null、Error 为空字符串及 HasError=false。",
    TimeComplexity = "O(1)",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "兼容已包含 TryCatch 节点的存量工程流程拓扑并保持数据与图像引用正常向下游传递。", "在流程图上作为显式的主路径（Try 分支）接入标记点。" },
    UnsuitableUseCases = new[] { "期望拦截或吞掉下游算子运行时抛出的异常或执行失败（本算子不包裹下游子图执行，不具备异常捕获能力）。", "基于业务错误码的容错分流路由（应改用条件分支检查通信/解析状态端口，如 ParseSuccess 或 EvaluationSuccess）。" },
    KnownLimitations = new[] { "算子本身仅执行单节点同步透传，不会捕获上游或下游任何算子的失败与异常，Catch 端口恒为 null、HasError 恒为 false。", "EnableCatch、CatchOutputError 与 CatchOutputStackTrace 三个参数仅保留用于旧版配置反序列化兼容，不改变运行时行为。" }
)]
[InputPort("Input", "输入", PortDataType.Any, IsRequired = false, Description = "可选的上游输入载荷；非空时原样透传至 Try 分支（图像包装对象自动增加引用计数）。")]
[OutputPort("Try", "Try分支", PortDataType.Any, Description = "主路径透传输出端口，输出上游传入的 Input 对象（未连接输入或为 null 时输出 null）。")]
[OutputPort("Catch", "Catch分支", PortDataType.Any, Description = "兼容保留的异常分支输出端口；因当前节点不执行下游异常捕获，运行时恒输出 null。")]
[OutputPort("Error", "错误信息", PortDataType.String, Description = "兼容保留的错误消息文本端口；运行时恒输出空字符串。")]
[OutputPort("HasError", "是否有错", PortDataType.Boolean, Description = "兼容保留的错误标志端口；运行时恒输出 false。")]
[OperatorParam("EnableCatch", "启用Catch", "bool", Description = "兼容旧流程的开关；当前仅记录配置，不执行异常捕获。", DefaultValue = true)]
[OperatorParam("CatchOutputError", "输出错误信息", "bool", Description = "兼容旧流程的配置；当前 Error 输出始终为空。", DefaultValue = true)]
[OperatorParam("CatchOutputStackTrace", "输出堆栈", "bool", Description = "兼容旧流程的配置；当前不输出异常堆栈。", DefaultValue = false)]
public class TryCatchOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.TryCatch;

    public TryCatchOperator(ILogger<TryCatchOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!FlowUtilityCore.TryParseTryCatchParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!FlowUtilityCore.TryNormalizeOptionalInputPortInPlace(
                inputs,
                "Input",
                out var hasInput,
                out var input,
                out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        var outputData = new Dictionary<string, object>
        {
            ["Try"] = hasInput && input != null ? PreserveOutputValue(input) : null!,
            ["Catch"] = null!,
            ["Error"] = string.Empty,
            ["HasError"] = false
        };

        Logger.LogDebug("[TryCatch] Try分支透传完成，兼容Catch配置: {EnableCatch}", parameters.EnableCatch);

        return Task.FromResult(OperatorExecutionOutput.Success(outputData));
    }

    private static object PreserveOutputValue(object value)
    {
        if (value is ImageWrapper wrapper)
            return wrapper.AddRef();
        return value;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!FlowUtilityCore.TryParseTryCatchParameters(@operator, out _, out var error))
        {
            return ValidationResult.Invalid(error);
        }

        return ValidationResult.Valid();
    }
}
