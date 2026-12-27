using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "数组索引器",
    Description = "从列表中按索引或条件提取元素",
    CategoryId = OperatorCategoryId.DataProcessing,
    IconName = "index",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "集合索引寻址与检测目标度量择优提取",
    CoreApi = "ArrayIndexerCore（端口大小写归一化 + 严格整数解析 + 有限度量校验）+ DetectionList / IEnumerable 线性封装",
    ImplementationStrategy = "原位归一化 List 端口并拦截大小写冲突（不兼容旧键 Items），校验 Mode 与严格整数 Index 参数，可选按忽略大小写的 LabelFilter 过滤 DetectionResult 后，按指定下标、首尾位置或经有限性校验的置信度/面积极值提取单个元素，并对 ImageWrapper 执行 PreserveFlowValue 引用计数保持。",
    TimeComplexity = "O(N)，N 为输入集合元素数量",
    TypicalLatency = "< 0.2 ms",
    SpaceComplexity = "O(N)",
    SuitableUseCases = new[] { "从深度学习或几何检测列表中提取最高置信度或最大面积目标。", "按固定下标或首尾位置从通用可枚举集合中取出单个元素并保留其在原列表中的索引。" },
    UnsuitableUseCases = new[] { "对非 DetectionResult 列表执行按标签过滤或置信度/面积择优。", "一次性切片提取多个子集元素（应使用候选框筛选算子）。" },
    KnownLimitations = new[] { "字符串类型不被视为可枚举集合输入，传入 string 会直接报错。", "Index 模式在非空过滤后若下标越界将返回执行失败，而空列表或标签未命中时返回 Found=false 且 Index=-1。", "MaxConfidence/MaxArea/MinArea 模式下遇到 NaN/Infinity 度量或负面积时将直接返回失败。" }
)]
[OperatorGenerationDependency(typeof(ArrayIndexerCore))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
[InputPort("List", "列表", PortDataType.Any, IsRequired = true, Description = "待提取元素的输入集合，支持 DetectionList 或除 string 外的任意 IEnumerable。")]
[OutputPort("Item", "元素", PortDataType.Any, Description = "提取出的单个元素对象（若为图像包装对象会自动增加引用计数）；未命中时为 null。")]
[OutputPort("Found", "是否找到", PortDataType.Boolean, Description = "是否成功从集合中定位并提取到非空目标元素。")]
[OutputPort("Index", "原始索引", PortDataType.Integer, Description = "命中元素在未过滤原始输入列表中的零基下标；空列表或未命中时输出 -1。")]
[OperatorParam("Mode", "提取模式", "enum", DefaultValue = "Index", Options = new[] { "Index|按索引", "MaxConfidence|最大置信度", "MaxArea|最大面积", "MinArea|最小面积", "First|第一个", "Last|最后一个" }, Description = "元素选取策略；其中最大置信度、最大面积与最小面积模式仅支持 DetectionResult 元素集合。")]
[OperatorParam("Index", "索引", "int", DefaultValue = 0, Description = "按索引（Index）模式下要提取的零基位置下标（>= 0），在标签过滤后的候选序列上生效。")]
[OperatorParam("LabelFilter", "标签过滤", "string", DefaultValue = "", Description = "可选的类别标签过滤字符串（忽略大小写）；非空时仅保留 Label 匹配的 DetectionResult 后再执行提取。")]
public class ArrayIndexerOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ArrayIndexer;

    public ArrayIndexerOperator(ILogger<ArrayIndexerOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!ArrayIndexerCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ArrayIndexer 算子需要输入数据"));
        }

        if (!inputs.TryGetValue(ArrayIndexerCore.ListPortName, out var itemsObj) || itemsObj == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供 List 输入"));
        }

        if (!ArrayIndexerCore.TryParseParameters(@operator, out var mode, out var modeKey, out var index, out var labelFilter, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var candidates = ParseItems(itemsObj);
        if (candidates == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"List 必须是可枚举类型，实际类型: {itemsObj.GetType().Name}"));
        }

        if (candidates.Count == 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
            {
                { "Item", null! },
                { "Found", false },
                { "Index", -1 }
            }));
        }

        if (!TryValidateCandidateMode(candidates, mode, labelFilter, out var candidateValidationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(candidateValidationError));
        }

        if (!string.IsNullOrWhiteSpace(labelFilter))
        {
            candidates = candidates.Where(i => MatchesLabel(i.Item, labelFilter)).ToList();
            if (candidates.Count == 0)
            {
                return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
                {
                    { "Item", null! },
                    { "Found", false },
                    { "Index", -1 },
                    { "Message", $"未找到标签为 '{labelFilter}' 的项" }
                }));
            }
        }

        object? result = null;
        var resultIndex = -1;
        var message = string.Empty;

        switch (modeKey)
        {
            case "index":
                if (index < 0 || index >= candidates.Count)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure($"索引越界: {index}，有效范围: 0-{candidates.Count - 1}"));
                }

                result = candidates[index].Item;
                resultIndex = candidates[index].OriginalIndex;
                break;

            case "maxconfidence":
            {
                if (!TrySelectByMetric(candidates, GetConfidence, preferMax: true, requireNonNegative: false, "Confidence", out var selected, out var metric, out var metricError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(metricError));
                }

                result = selected.Item;
                resultIndex = selected.OriginalIndex;
                message = $"最大置信度: {metric:F4}";
                break;
            }

            case "minarea":
            {
                if (!TrySelectByMetric(candidates, GetArea, preferMax: false, requireNonNegative: true, "Area", out var selected, out var metric, out var metricError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(metricError));
                }

                result = selected.Item;
                resultIndex = selected.OriginalIndex;
                message = $"最小面积: {metric:F2}";
                break;
            }

            case "maxarea":
            {
                if (!TrySelectByMetric(candidates, GetArea, preferMax: true, requireNonNegative: true, "Area", out var selected, out var metric, out var metricError))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(metricError));
                }

                result = selected.Item;
                resultIndex = selected.OriginalIndex;
                message = $"最大面积: {metric:F2}";
                break;
            }

            case "first":
                result = candidates[0].Item;
                resultIndex = candidates[0].OriginalIndex;
                break;

            case "last":
                result = candidates[^1].Item;
                resultIndex = candidates[^1].OriginalIndex;
                break;

            default:
                return Task.FromResult(OperatorExecutionOutput.Failure($"不支持的模式: {mode}"));
        }

        Logger.LogDebug("[ArrayIndexer] 模式={Mode}, 结果原始索引={Index}, 可选项数量={Count}", mode, resultIndex, candidates.Count);

        return Task.FromResult(OperatorExecutionOutput.Success(new Dictionary<string, object>
        {
            { "Item", result != null ? PreserveFlowValue(result) : null! },
            { "Found", result != null },
            { "Index", result != null ? resultIndex : -1 },
            { "TotalCount", candidates.Count },
            { "Message", message }
        }));
    }

    private static List<IndexedItem>? ParseItems(object itemsObj)
    {
        if (itemsObj is DetectionList detectionList)
        {
            return detectionList.Detections
                .Select((item, idx) => new IndexedItem(item, idx))
                .ToList();
        }

        if (itemsObj is System.Text.Json.JsonElement jsonElement &&
            jsonElement.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var result = new List<IndexedItem>();
            var idx = 0;
            foreach (var elem in jsonElement.EnumerateArray())
            {
                object? unwrapped = elem.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String => elem.GetString(),
                    System.Text.Json.JsonValueKind.True => true,
                    System.Text.Json.JsonValueKind.False => false,
                    System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined => null,
                    System.Text.Json.JsonValueKind.Number when elem.TryGetInt64(out var l) => l,
                    System.Text.Json.JsonValueKind.Number when elem.TryGetUInt64(out var ul) => ul,
                    System.Text.Json.JsonValueKind.Number when elem.TryGetDouble(out var d) => d,
                    _ => elem.Clone()
                };
                result.Add(new IndexedItem(unwrapped!, idx));
                idx++;
            }

            return result;
        }

        if (itemsObj is System.Collections.IEnumerable enumerable && itemsObj is not string)
        {
            var result = new List<IndexedItem>();
            var idx = 0;
            foreach (var item in enumerable)
            {
                result.Add(new IndexedItem(item!, idx));
                idx++;
            }

            return result;
        }

        return null;
    }

    private static bool TrySelectByMetric(
        List<IndexedItem> candidates,
        Func<object, float> selector,
        bool preferMax,
        bool requireNonNegative,
        string metricName,
        out IndexedItem selected,
        out float bestMetric,
        out string error)
    {
        selected = candidates[0];
        bestMetric = selector(selected.Item);
        if (!ArrayIndexerCore.TryValidateMetric(bestMetric, requireNonNegative, metricName, out error))
        {
            return false;
        }

        for (var i = 1; i < candidates.Count; i++)
        {
            var current = candidates[i];
            var currentMetric = selector(current.Item);
            if (!ArrayIndexerCore.TryValidateMetric(currentMetric, requireNonNegative, metricName, out error))
            {
                return false;
            }

            var isBetter = preferMax ? currentMetric > bestMetric : currentMetric < bestMetric;
            if (!isBetter)
            {
                continue;
            }

            selected = current;
            bestMetric = currentMetric;
        }

        error = string.Empty;
        return true;
    }

    private static bool MatchesLabel(object item, string label)
    {
        if (item is DetectionResult detection)
        {
            return string.Equals(detection.Label, label, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static float GetConfidence(object item)
    {
        if (item is DetectionResult detection)
        {
            return detection.Confidence;
        }

        return 0f;
    }

    private static float GetArea(object item)
    {
        if (item is DetectionResult detection)
        {
            return detection.Area;
        }

        return 0f;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ArrayIndexerCore.ValidateParameters(@operator);
    }

    private readonly record struct IndexedItem(object Item, int OriginalIndex);

    private static bool TryValidateCandidateMode(
        List<IndexedItem> candidates,
        string mode,
        string labelFilter,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        var requiresDetectionResult =
            !string.IsNullOrWhiteSpace(labelFilter) ||
            mode.Equals("MaxConfidence", StringComparison.OrdinalIgnoreCase) ||
            mode.Equals("MaxArea", StringComparison.OrdinalIgnoreCase) ||
            mode.Equals("MinArea", StringComparison.OrdinalIgnoreCase);

        if (!requiresDetectionResult)
        {
            return true;
        }

        if (candidates.All(candidate => candidate.Item is DetectionResult))
        {
            return true;
        }

        errorMessage = $"Mode '{mode}' requires DetectionResult items.";
        return false;
    }
}
