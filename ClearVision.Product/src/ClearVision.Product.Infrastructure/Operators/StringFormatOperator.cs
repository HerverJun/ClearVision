// StringFormatOperator.cs
// 字符串格式化算子 - Sprint 3 Task 3.6a
// 支持模板替换和字符串拼接
// 作者：蘅芜君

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
    Description = "按模板生成字符串",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "text"
)]
[AlgorithmInfo(
    Name = "占位符模板替换、多参数分隔拼接与本地日期时间格式化",
    CoreApi = "string.Replace 序号/具名占位符替换 + string.Join + DateTime.Now.ToString",
    ImplementationStrategy = "按 Mode 分派三类文本构造逻辑：Template 模式将 {0}/{1} 与 {Arg1}/{Arg2} 替换为对应输入端口的字符串值；Join 模式用 Separator 拼接已提供的输入端口值；Date 模式按 DateFormat 格式化当前本地时间。",
    TimeComplexity = "O(L)，L 为模板及输入字符串总长度",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(L)",
    SuitableUseCases = new[] { "拼装通信发送报文、条码比对文本、日志摘要或带时间戳的归档文件名。", "将两路检测结果按指定分隔符或可读模板合成为单条结果文本。" },
    UnsuitableUseCases = new[] { "超过两路动态参数或需要对数值指定小数位数格式符（如 {0:F3}）的复杂格式化。", "需要 UTC 标准时间而非本机时区时间（DateTime.Now）的跨时区审计时间戳。" },
    KnownLimitations = new[] { "Template 模式采用字面量替换而非 string.Format，不支持 {0:0.00} 等标准 .NET 格式说明符；未连线端口对应的占位符会保留原样。", "当 inputs 字典本身为 null 时（无任何上游输入上下文）算子将返回执行失败。" }
)]
[InputPort("Arg1", "参数 1", PortDataType.Any, IsRequired = false, Description = "第一路可选输入参数，在模板模式中映射至 {0} 与 {Arg1}，在拼接模式中作为首项。")]
[InputPort("Arg2", "参数 2", PortDataType.Any, IsRequired = false, Description = "第二路可选输入参数，在模板模式中映射至 {1} 与 {Arg2}，在拼接模式中作为次项。")]
[OutputPort("Result", "结果", PortDataType.String, Description = "格式化或拼接生成的目标字符串。")]
[OutputPort("Length", "结果长度", PortDataType.Integer, Description = "生成结果字符串的字符长度（Result.Length）。")]
[OutputPort("IsEmpty", "结果为空", PortDataType.Boolean, Description = "生成结果字符串长度为 0 时输出 true，否则输出 false。")]
[OperatorParam("Mode", "格式模式", "enum", DefaultValue = "Template", Options = new[] { "Template|模板", "Join|拼接", "Date|日期时间" }, Description = "文本生成方式：按占位符模板替换、按分隔符拼接有效输入参数或输出当前本地日期时间。")]
[OperatorParam("Template", "模板", "string", DefaultValue = "Result is {0} and {1}", Description = "模板模式下的目标文本模板，支持 {0}、{1} 或 {Arg1}、{Arg2} 占位符；留空时直接无缝拼接有效输入。")]
[OperatorParam("Separator", "分隔符", "string", DefaultValue = "", Description = "拼接（Join）模式下插入在已提供输入参数之间的连接字符串。")]
[OperatorParam("DateFormat", "日期格式", "string", DefaultValue = "yyyy-MM-dd HH:mm:ss", Description = "日期时间（Date）模式下的 .NET 标准或自定义日期时间格式串（基于本机当前时间 DateTime.Now）。")]
[OperatorParameterRule("Template", DisabledWhenAll = new[] { "Mode!=Template" }, HiddenWhenAll = new[] { "Mode!=Template" }, IgnoredWhenAll = new[] { "Mode!=Template" }, ReasonCode = "STRING_FORMAT_TEMPLATE_MODE_ONLY")]
[OperatorParameterRule("Separator", DisabledWhenAll = new[] { "Mode!=Join" }, HiddenWhenAll = new[] { "Mode!=Join" }, IgnoredWhenAll = new[] { "Mode!=Join" }, ReasonCode = "STRING_FORMAT_JOIN_MODE_ONLY")]
[OperatorParameterRule("DateFormat", DisabledWhenAll = new[] { "Mode!=Date" }, HiddenWhenAll = new[] { "Mode!=Date" }, IgnoredWhenAll = new[] { "Mode!=Date" }, ReasonCode = "STRING_FORMAT_DATE_MODE_ONLY")]
public class StringFormatOperator : OperatorBase
{
    private static readonly string[] DeclaredInputNames = ["Arg1", "Arg2"];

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

        // 获取参数
        var template = GetStringParam(@operator, "Template", "Result is {0} and {1}");
        var separator = GetStringParam(@operator, "Separator", "");
        var mode = GetStringParam(@operator, "Mode", "Template"); // Template, Join, Date

        string result;

        switch (mode.Trim().ToLowerInvariant())
        {
            case "template":
                result = FormatTemplate(template, inputs);
                break;

            case "join":
                result = string.Join(separator, GetDeclaredInputValues(inputs));
                break;

            case "date":
                var format = GetStringParam(@operator, "DateFormat", "yyyy-MM-dd HH:mm:ss");
                result = DateTime.Now.ToString(format);
                break;

            default:
                return Task.FromResult(OperatorExecutionOutput.Failure($"不支持的模式: {mode}"));
        }

        Logger.LogDebug("[StringFormat] 模式={Mode}, 结果={Result}", mode, result);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Result", result },
            { "Length", result.Length },
            { "IsEmpty", string.IsNullOrEmpty(result) }
        }));
    }

    /// <summary>
    /// 模板替换
    /// 支持 {0}, {1}, ... 和 {KeyName}
    /// </summary>
    private static string FormatTemplate(string template, IReadOnlyDictionary<string, object> inputs)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Concat(GetDeclaredInputValues(inputs));
        }

        var result = template;
        for (var index = 0; index < DeclaredInputNames.Length; index += 1)
        {
            var inputName = DeclaredInputNames[index];
            if (!inputs.TryGetValue(inputName, out var value))
            {
                continue;
            }

            var text = value?.ToString() ?? string.Empty;
            result = result.Replace($"{{{index}}}", text, StringComparison.Ordinal);
            result = result.Replace($"{{{inputName}}}", text, StringComparison.Ordinal);
        }

        return result;
    }

    private static IEnumerable<string> GetDeclaredInputValues(IReadOnlyDictionary<string, object> inputs)
    {
        foreach (var inputName in DeclaredInputNames)
        {
            if (inputs.TryGetValue(inputName, out var value))
            {
                yield return value?.ToString() ?? string.Empty;
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var mode = GetStringParam(@operator, "Mode", "Template").Trim();

        var validModes = new[] { "Template", "Join", "Date" };
        if (!validModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"Mode 必须是以下之一: {string.Join(", ", validModes)}");
        }

        return ValidationResult.Valid();
    }
}
