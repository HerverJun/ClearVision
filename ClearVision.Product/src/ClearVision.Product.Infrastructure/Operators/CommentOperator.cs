// CommentOperator.cs
// 注释算子
// 在流程中承载备注信息，不参与图像计算
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "注释",
    Description = "在工作流中添加说明文本，不影响数据流，仅用于标注设计意图",
    CategoryId = OperatorCategoryId.OutputAndAuxiliary,
    IconName = "comment",
    Version = "1.0.2",
    Keywords = new[] { "注释", "备注", "说明", "标注", "文本", "Comment", "Note", "Annotation" }
)]
[OperatorGenerationDependency(typeof(FlowUtilityCore))]
[AlgorithmInfo(
    Name = "工作流设计意图注释与零副作用载荷透传",
    CoreApi = "可选 Input 读取 -> ImageWrapper.AddRef 引用保持 -> Output + Message 双端口输出",
    ImplementationStrategy = "校验配置的注释文本不超过 4096 字符上限，原样转发可选的 Input 输入值（当输入为图像包装对象时递增引用计数以防生命周期提前释放），并将注释文本同步写入 Message 端口。",
    TimeComplexity = "O(1)",
    TypicalLatency = "22 组契约基准用例平均 1.176 ms（峰值 21.034 ms）",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "在工作流画布关键阶段标注工艺设计意图而不改变任何上游数据语义。", "将标量或图像载荷穿过可读的检查点节点向后透传。" },
    UnsuitableUseCases = new[] { "转换数据格式或执行条件分支路由（应使用专用数据处理或流程控制算子）。", "内嵌超过 4096 字符的长篇外部技术文档（应保持备注精炼并将长文档外置管理）。" },
    KnownLimitations = new[] { "Text 注释长度严格限制在 4096 个字符以内，超出上限时参数校验直接失败，以保证序列化工程文件体积可控。", "未连接 Input 输入或输入值为 null 时，Output 端口默认输出空字符串；算子绝不修改上游传入的对象内容。" }
)]
[InputPort("Input", "透传输入", PortDataType.Any, IsRequired = false, Description = "可选的上游透传数据（支持标量、对象或图像），连接后原样转发至 Output 端口。")]
[OutputPort("Output", "透传输出", PortDataType.Any, Description = "原样透传的 Input 数据（图像对象自动增加引用计数）；未连接输入或为 null 时输出空字符串。")]
[OutputPort("Message", "注释内容", PortDataType.String, Description = "输出参数面板中所配置的 Text 注释说明文本。")]
[OperatorParam("Text", "注释文本", "string", DefaultValue = "", Description = "用于标注当前流程节点设计意图的说明文字，最大允许长度为 4096 个字符。")]
public class CommentOperator : OperatorBase
{
    private const int MaxTextLength = 4096;

    public override OperatorType OperatorType => OperatorType.Comment;

    public CommentOperator(ILogger<CommentOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        if (!FlowUtilityCore.TryParseCommentText(@operator, MaxTextLength, out var text, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!FlowUtilityCore.TryNormalizeOptionalInputPortInPlace(
                inputs,
                "Input",
                out var hasInput,
                out var value,
                out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        object? input = null;
        if (hasInput && value is not null)
        {
            input = PreserveOutputValue(value);
        }

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            ["Output"] = input ?? string.Empty,
            ["Message"] = text
        }));
    }

    private static object PreserveOutputValue(object value)
    {
        if (value is ImageWrapper wrapper)
            return wrapper.AddRef();
        return value;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!FlowUtilityCore.TryParseCommentText(@operator, MaxTextLength, out _, out var error))
        {
            return ValidationResult.Invalid(error);
        }

        return ValidationResult.Valid();
    }
}
