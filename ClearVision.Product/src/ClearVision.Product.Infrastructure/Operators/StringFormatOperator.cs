// StringFormatOperator.cs
// 字符串格式化算子 - Sprint 3 Task 3.6a
// 支持模板替换和字符串拼接

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 字符串格式化算子
/// 
/// 功能：
/// - 模板替换：{0}, {1}, {Name}, {Value}
/// - 字符串拼接
/// - 日期格式化
/// 
/// 使用场景：
/// - 报告生成
/// - 日志拼装
/// - 文件名生成
/// </summary>
[OperatorMeta(
    DisplayName = "字符串格式化",
    Description = "按模板生成字符串（支持 4 路输入与数值格式符）",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "text",
    Version = "1.2.0"
)]
[AlgorithmInfo(
    Name = "占位符模板替换（含标准格式符）、多参数分隔拼接与本地日期时间格式化",
    CoreApi = "StringFormatCore（4路声明端口原位归一化 + InvariantCulture 标准格式说明符 + 共享参数校验）",
    ImplementationStrategy = "仅对声明端口 Arg1~Arg4 执行大小写不敏感原位归一化与重键冲突拦截（保留未声明的框架注入参数且绝不混入输出）；按不变文化 Mode 分派 Template 占位符单次扫描替换（支持 {0:F3}、{Arg2:0.00} 等 IFormattable 标准数字格式说明符）、Join 分隔拼接与 Date 当前本地时间格式化，捕获非法格式说明符或 DateFormat 并返回 Failure。",
    TimeComplexity = "O(L)，L 为模板及输入字符串总长度",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(L)",
    SuitableUseCases = new[] { "拼装通信发送报文、条码比对文本、日志摘要或带时间戳的归档文件名。", "将最多四路检测结果按指定分隔符或高精度数值模板（如 {0:F3}）合成为单条结果文本。" },
    UnsuitableUseCases = new[] { "需要 6D 机器人坐标安全失败报文与 Seq 透传防复用（请改用 RobotPoseFormat 算子）。", "需要 UTC 标准时间而非本机时区时间（DateTime.Now）的跨时区审计时间戳。" },
    KnownLimitations = new[] { "Template 模式仅支持最多四路声明端口（Arg1~Arg4 / {0}~{3}）；未连线端口对应的占位符会保留原样。", "当 inputs 字典本身为 null 时（无任何上游输入上下文）算子将返回执行失败。" }
)]
[OperatorGenerationDependency(typeof(StringFormatCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("Arg1", "参数 1", PortDataType.Any, IsRequired = false, Description = "第一路可选输入参数，在模板模式中映射至 {0} 与 {Arg1}（支持 {0:F3} 格式符），在拼接模式中作为第 1 项。")]
[InputPort("Arg2", "参数 2", PortDataType.Any, IsRequired = false, Description = "第二路可选输入参数，在模板模式中映射至 {1} 与 {Arg2}（支持 {1:0.00} 格式符），在拼接模式中作为第 2 项。")]
[InputPort("Arg3", "参数 3", PortDataType.Any, IsRequired = false, Description = "第三路可选输入参数，在模板模式中映射至 {2} 与 {Arg3}（支持 {2:F3} 格式符），在拼接模式中作为第 3 项。")]
[InputPort("Arg4", "参数 4", PortDataType.Any, IsRequired = false, Description = "第四路可选输入参数，在模板模式中映射至 {3} 与 {Arg4}（支持 {3:F3} 格式符），在拼接模式中作为第 4 项。")]
[OutputPort("Result", "结果", PortDataType.String, Description = "格式化或拼接生成的目标字符串。")]
[OutputPort("Length", "结果长度", PortDataType.Integer, Description = "生成结果字符串的字符长度（Result.Length）。")]
[OutputPort("IsEmpty", "结果为空", PortDataType.Boolean, Description = "生成结果字符串长度为 0 时输出 true，否则输出 false。")]
[OperatorParam("Mode", "格式模式", "enum", DefaultValue = "Template", Options = new[] { "Template|模板", "Join|拼接", "Date|日期时间" }, Description = "文本生成方式：按占位符模板替换、按分隔符拼接有效输入参数或输出当前本地日期时间。")]
[OperatorParam("Template", "模板", "string", DefaultValue = "Result is {0} and {1}", Description = "模板模式下的目标文本模板，支持 {0}~{3}、{Arg1}~{Arg4} 占位符及标准格式说明符（如 {0:F3}、{1:0.00}）；留空时直接无缝拼接有效输入。")]
[OperatorParam("Separator", "分隔符", "string", DefaultValue = "", Description = "拼接（Join）模式下插入在已提供输入参数之间的连接字符串。")]
[OperatorParam("DateFormat", "日期格式", "string", DefaultValue = "yyyy-MM-dd HH:mm:ss", Description = "日期时间（Date）模式下的 .NET 标准或自定义日期时间格式串（基于本机当前时间 DateTime.Now，按不变文化格式化）。")]
[OperatorParameterRule("Template", DisabledWhenAll = new[] { "Mode!=Template" }, HiddenWhenAll = new[] { "Mode!=Template" }, IgnoredWhenAll = new[] { "Mode!=Template" }, ReasonCode = "STRING_FORMAT_TEMPLATE_MODE_ONLY")]
[OperatorParameterRule("Separator", DisabledWhenAll = new[] { "Mode!=Join" }, HiddenWhenAll = new[] { "Mode!=Join" }, IgnoredWhenAll = new[] { "Mode!=Join" }, ReasonCode = "STRING_FORMAT_JOIN_MODE_ONLY")]
[OperatorParameterRule("DateFormat", DisabledWhenAll = new[] { "Mode!=Date" }, HiddenWhenAll = new[] { "Mode!=Date" }, IgnoredWhenAll = new[] { "Mode!=Date" }, ReasonCode = "STRING_FORMAT_DATE_MODE_ONLY")]
public class StringFormatOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.StringFormat;

    public StringFormatOperator(ILogger<StringFormatOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("StringFormat 算子需要输入数据"));
        }

        if (!StringFormatCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!StringFormatCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!StringFormatCore.TryFormat(parameters, inputs, DateTime.Now, out var result, out var formatError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(formatError));
        }

        Logger.LogDebug("[StringFormat] 模式={Mode}, 结果={Result}", parameters.NormalizedMode, result);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Result", result },
            { "Length", result.Length },
            { "IsEmpty", string.IsNullOrEmpty(result) }
        }));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return StringFormatCore.ValidateParameters(@operator);
    }
}
