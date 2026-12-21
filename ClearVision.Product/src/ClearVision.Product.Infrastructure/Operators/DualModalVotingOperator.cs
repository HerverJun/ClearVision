using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "双模态投票",
    Description = "融合深度学习与传统视觉检测结果，输出最终判定。",
    CategoryId = OperatorCategoryId.DefectDetection,
    IconName = "voting",
    Version = "1.1.0"
)]
[OperatorGenerationDependency(typeof(DualModalVotingCore))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Core/Services/DetectionResultAdapter.cs")]
[AlgorithmInfo(
    Name = "深度学习与传统视觉双模态决策融合",
    CoreApi = "DetectionResultAdapter 决策归一化 -> OK 后验概率映射 -> 多策略加权/一致性/置信度择优融合",
    ImplementationStrategy = "通过 DetectionResultAdapter 将深度学习与传统视觉两路异构输出统一适配为带置信度的 OK/NG 决策，换算为 OK 概率（缺失或失败支路按中性概率 0.5 处理），再依据 VotingStrategy（加权平均、全票一致、多数/高置信度优先或单模态优先）生成最终布尔判定、决策置信度与可配置通信字符串。",
    TimeComplexity = "O(1)（输入为单组聚合判定字典或列表摘要）",
    TypicalLatency = "< 0.05 ms（纯内存逻辑决策运算）",
    SpaceComplexity = "O(1)（常数级结果字典）",
    SuitableUseCases = new[]
    {
        "AI 深度学习缺陷检出与传统规则算法并行复核的双保险质检工位。",
        "高严苛零漏检场景（使用 Unanimous 全票一致放行）或互补置信度融合场景（使用 WeightedAverage）。"
    },
    UnsuitableUseCases = new[]
    {
        "两路模态在像素级掩膜或边界框空间坐标层面的 IoU 合并（本算子仅融合工位级 OK/NG 决策与置信度）。",
        "三路及以上多传感器/多模型任意路数的动态投票。"
    },
    KnownLimitations = new[]
    {
        "当两路输入同时缺失或均无法被 DetectionResultAdapter 解析时，算子直接返回执行失败；仅单路缺失时缺失路按失败（OK 概率 0.5、标签置信度 0）参与计算。",
        "在 WeightedAverage 策略下，参数校验与执行期均要求 DLWeight + TraditionalWeight 之和与 1.0 的偏差不超过 0.01。",
        "若任一已解析分支的置信度为非有限值（NaN 或 ±Infinity），算子立即失败并返回错误诊断。"
    }
)]
[InputPort("DLResult", "深度学习结果", PortDataType.Any, IsRequired = true, Description = "深度学习分支的判定结果（支持布尔值、DetectionResult、检测列表或含 IsOk/Confidence 的结果字典）。")]
[InputPort("TraditionalResult", "传统视觉结果", PortDataType.Any, IsRequired = true, Description = "传统视觉分支的判定结果（支持布尔值、DetectionResult、检测列表或含 IsOk/Confidence 的结果字典）。")]
[OutputPort("IsOk", "最终判定OK", PortDataType.Boolean, Description = "双模态投票融合后的最终良品判定布尔值（true 为 OK，false 为 NG）。")]
[OutputPort("Confidence", "判定置信度", PortDataType.Float, Description = "与最终 IsOk 结论方向一致的融合决策置信度（范围 0.0~1.0）。")]
[OutputPort("JudgmentValue", "判定输出值", PortDataType.String, Description = "供下游 PLC 或通信算子直接消费的判定字符串（OK 时输出 OkOutputValue，NG 时输出 NgOutputValue）。")]
[OperatorParam("VotingStrategy", "Voting strategy", "enum", DefaultValue = "WeightedAverage", Options = new[] { "WeightedAverage|加权平均", "Unanimous|全票一致", "Majority|多数/高置信度优先", "PrioritizeDeepLearning|深度学习优先", "PrioritizeTraditional|传统算法优先" }, Description = "双模态决策融合策略：支持概率加权平均、双路全票一致放行、分歧时高置信度优先或指定单路优先。")]
[OperatorParam("DLWeight", "Deep learning weight", "double", DefaultValue = 0.6, Min = 0.0, Max = 1.0, Description = "WeightedAverage 模式下深度学习分支的投票权重（0.0~1.0，与传统权重之和须约等于 1.0）。")]
[OperatorParam("TraditionalWeight", "Traditional weight", "double", DefaultValue = 0.4, Min = 0.0, Max = 1.0, Description = "WeightedAverage 模式下传统视觉分支的投票权重（0.0~1.0，与深度学习权重之和须约等于 1.0）。")]
[OperatorParam("ConfidenceThreshold", "Confidence threshold", "double", DefaultValue = 0.5, Min = 0.0, Max = 1.0, Description = "WeightedAverage 模式下加权 OK 概率判定为良品（IsOk=true）所需的最低阈值（0.0~1.0）。")]
[OperatorParam("OkOutputValue", "OK output value", "string", DefaultValue = "1", Description = "当最终融合判定 IsOk 为 true 时写入 JudgmentValue 输出端口的字符串值（默认 1）。")]
[OperatorParam("NgOutputValue", "NG output value", "string", DefaultValue = "0", Description = "当最终融合判定 IsOk 为 false 时写入 JudgmentValue 输出端口的字符串值（默认 0）。")]
[OperatorParameterRule("DLWeight", DisabledWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, HiddenWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, IgnoredWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, ReasonCode = "DUAL_MODAL_WEIGHT_ONLY_IN_WEIGHTED_AVERAGE")]
[OperatorParameterRule("TraditionalWeight", DisabledWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, HiddenWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, IgnoredWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, ReasonCode = "DUAL_MODAL_WEIGHT_ONLY_IN_WEIGHTED_AVERAGE")]
[OperatorParameterRule("ConfidenceThreshold", DisabledWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, HiddenWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, IgnoredWhenAll = new[] { "VotingStrategy!=WeightedAverage" }, ReasonCode = "DUAL_MODAL_THRESHOLD_ONLY_IN_WEIGHTED_AVERAGE")]
public class DualModalVotingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.DualModalVoting;

    public DualModalVotingOperator(ILogger<DualModalVotingOperator> logger)
        : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!DualModalVotingCore.TryResolveParameters(@operator, out var parameters, out var parameterError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(parameterError));
        }

        if (!DualModalVotingCore.TryNormalizeInputs(inputs, out var normalizedInputs, out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        if (!DualModalVotingCore.TryExecute(parameters, normalizedInputs, out var decision, out var executionError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(executionError));
        }

        var outputData = new Dictionary<string, object>
        {
            { "IsOk", decision.IsOk },
            { "Confidence", decision.Confidence },
            { "JudgmentValue", decision.JudgmentValue }
        };

        Logger.LogInformation(
            "[DualModalVoting] Voting completed. Strategy: {Strategy}, IsOk: {IsOk}, Confidence: {Confidence:F2}, Details: {Details}",
            decision.Strategy,
            decision.IsOk,
            decision.Confidence,
            decision.Details);

        return Task.FromResult(OperatorExecutionOutput.Success(outputData));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return DualModalVotingCore.TryResolveParameters(@operator, out _, out var errorMessage)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(errorMessage);
    }
}
