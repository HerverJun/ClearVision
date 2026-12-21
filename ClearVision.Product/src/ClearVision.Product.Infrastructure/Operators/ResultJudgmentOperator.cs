using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "结果判定",
    Description = "对数值、字符串等结果执行业务判定，输出条件检查结果。",
    CategoryId = OperatorCategoryId.FlowControl,
    IconName = "result-judgment",
    Keywords = new[] { "judgment", "ok", "ng", "condition", "threshold" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "带置信度门限与绝对/相对双容差的工位业务 OK/NG 综合判定",
    CoreApi = "MinConfidence 前置门控 + NearlyEqual(absTol, relTol) 无溢出浮点容差比对 + 布尔/字符串相等判定",
    ImplementationStrategy = "优先按 FieldName（精确大小写优先，未命中再忽略大小写，仍未命中时回退至 Value 键）从输入字典提取待判值并归一化 JsonElement，先核验可选的 Confidence 是否为有限数值且满足最低置信度门限，再按布尔、有限双精度浮点（无溢出绝对/相对容差）或精确字符串比较规则评估条件，统一产出 OK/NG 文本、布尔标志与 1/0 字符串码。",
    TimeComplexity = "O(K)，K 为输入字典键数量（通常为常数级 O(1)）",
    TypicalLatency = "< 0.05 ms",
    SpaceComplexity = "O(1)",
    SuitableUseCases = new[] { "工位末端将测量尺寸、检测数量、分类标签及推理置信度统一收敛为标准 OK/NG 与 1/0 通信状态码。", "对跨数量级浮点测量值同时应用绝对容差与相对容差执行稳健相等或闭区间公差判定。" },
    UnsuitableUseCases = new[] { "需要按 True/False 互斥激活不同下游子链路的物理分支短路路由（应使用条件分支算子）。", "深层嵌套 JSON/对象的点号路径提取（FieldName 仅匹配顶层输入字典键名）。" },
    KnownLimitations = new[] { "当 MinConfidence > 0 但未提供有效有限数值 Confidence 输入时，算子不会抛错中断，而是直接判定为 NG（Details 提示置信度缺失或过低）。", "字符串相等比较区分大小写（Ordinal），且仅在双方均无法解析为布尔或有限数值时才退化为纯文本比较。" }
)]
[OperatorGenerationDependency(typeof(ResultJudgmentCore))]
[InputPort("Value", "判定值", PortDataType.Any, IsRequired = false, Description = "待判定的主输入值；当输入字典中未找到 FieldName 指定键名时回退读取该端口值。")]
[InputPort("Confidence", "Confidence", PortDataType.Float, IsRequired = false, Description = "可选的检测或识别置信度（0.0~1.0）；当参数 MinConfidence > 0 时必须提供且不低于该阈值才允许判定为 OK。")]
[OutputPort("JudgmentResult", "判定结果", PortDataType.String, Description = "标准工业文本判定结论，合格输出 OK，不合格输出 NG。")]
[OutputPort("IsOk", "是否合格", PortDataType.Boolean, Description = "最终业务判定布尔结果（通过置信度门限且满足条件时为 true，否则为 false）。")]
[OutputPort("ConditionResult", "条件结果", PortDataType.Boolean, Description = "与 IsOk 同步的布尔判定标志，供下游结果输出或逻辑门直接消费。")]
[OutputPort("JudgmentValue", "判定数值", PortDataType.String, Description = "方便 PLC/串口报文直接拼装的数字字符串码：合格为 1，不合格为 0。")]
[OutputPort("Details", "判定详情", PortDataType.String, Description = "描述本次比较表达式求值过程或未通过原因（如置信度不足、实际值缺失）的可读诊断说明。")]
[OperatorParam("FieldName", "Field Name", "string", DefaultValue = "Value", Description = "优先从输入字典中查找的顶层键名（精确大小写优先，未命中再忽略大小写）；找不到对应非空值时自动回退读取 Value 端口。")]
[OperatorParam("Condition", "Condition", "enum", DefaultValue = "Equal", Description = "业务合规比较条件；等于/不等于兼容布尔、数值容差及精确字符串，其余大小与区间条件要求有限数值输入。", Options = new[]
{
    "Equal|等于",
    "NotEqual|不等于",
    "GreaterThan|大于",
    "LessThan|小于",
    "GreaterOrEqual|大于等于",
    "LessOrEqual|小于等于",
    "Range|范围内"
})]
[OperatorParam("ExpectValue", "Expected Value", "string", DefaultValue = "1", IsRequired = false, Description = "非 Range 模式下的期望目标值（支持数值、true/false/1/0/yes/no 布尔字面量或精确匹配文本）。")]
[OperatorParam("ExpectValueMin", "Expected Min", "string", DefaultValue = "", IsRequired = false, Description = "Range 范围判定模式下的数值下限文本（含容差闭区间），需可解析为有限浮点数。")]
[OperatorParam("ExpectValueMax", "Expected Max", "string", DefaultValue = "", IsRequired = false, Description = "Range 范围判定模式下的数值上限文本（含容差闭区间），需可解析为有限浮点数。")]
[OperatorParam("MinConfidence", "Min Confidence", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "前置最低置信度阈值（0.0~1.0）；大于 0 时若 Confidence 端口缺失或低于此值将直接判为 NG。")]
[OperatorParam("NumericAbsTolerance", "Numeric Absolute Tolerance", "double", DefaultValue = 1e-4, Min = 0.0, Max = 1000000.0, Description = "数值相等与边界比较允许的最大绝对误差阈值（|a - b| <= AbsTol 即视为相等）。")]
[OperatorParam("NumericRelTolerance", "Numeric Relative Tolerance", "double", DefaultValue = 1e-6, Min = 0.0, Max = 1.0, Description = "数值相等与边界比较允许的最大相对误差比例（|a - b| <= max(|a|,|b|) * RelTol 即视为相等）。")]
[OperatorParameterRule(
    "ExpectValue",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Condition==Range" },
    HiddenWhenAll = new[] { "Condition==Range" },
    IgnoredWhenAll = new[] { "Condition==Range" },
    ReasonCode = "RESULT_JUDGMENT_EXPECT_VALUE_NOT_USED_IN_RANGE")]
[OperatorParameterRule(
    "ExpectValueMin",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Condition!=Range" },
    HiddenWhenAll = new[] { "Condition!=Range" },
    IgnoredWhenAll = new[] { "Condition!=Range" },
    ReasonCode = "RESULT_JUDGMENT_EXPECT_MIN_ONLY_IN_RANGE")]
[OperatorParameterRule(
    "ExpectValueMax",
    RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Condition!=Range" },
    HiddenWhenAll = new[] { "Condition!=Range" },
    IgnoredWhenAll = new[] { "Condition!=Range" },
    ReasonCode = "RESULT_JUDGMENT_EXPECT_MAX_ONLY_IN_RANGE")]
public sealed class ResultJudgmentOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ResultJudgment;

    public ResultJudgmentOperator(ILogger<ResultJudgmentOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!ResultJudgmentCore.TryResolveParameters(@operator, out var parameters, out var errorMessage))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(errorMessage));
        }

        var evaluation = ResultJudgmentCore.Evaluate(parameters, inputs);
        return Task.FromResult(OperatorExecutionOutput.Success(evaluation.ToOutputDictionary()));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (!ResultJudgmentCore.TryResolveParameters(@operator, out _, out var errorMessage))
        {
            return ValidationResult.Invalid(errorMessage);
        }

        return ValidationResult.Valid();
    }
}
