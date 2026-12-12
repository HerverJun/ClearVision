using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "线线距离",
    Description = "计算两条直线或线段之间的距离与夹角。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "parallel",
    Keywords = new[] { "line distance", "angle", "parallel", "segment" }
)]
[AlgorithmInfo(
    Name = "二维双线距离、方向夹角、交点求解与一阶不确定度传播",
    CoreApi = "MeasurementGeometryHelper（AngleBetweenLineDirections / DistanceSegmentToSegment / DistancePointToInfiniteLine / TryGetSegmentIntersection / PropagateLineLineDistanceUncertainty 双线几何求解）",
    ImplementationStrategy = "校验输入双线坐标有限性与非零长度约束后，计算两直线无向方向夹角并与 ParallelThreshold 比对判定平行关系；按 Segment 或 InfiniteLine 模型分别求解有限线段间最短距离/线段内交点，或无限平行直线垂距/延长线交点，并结合双线定位标准差完成距离不确定度传播。",
    TimeComplexity = "O(1)（常数级闭式几何运算）",
    TypicalLatency = "< 0.05 ms（纯托管标量几何运算）",
    SpaceComplexity = "O(1)（常数级标量内存）",
    SuitableUseCases = new[]
    {
        "工件对边平行间距、导轨槽宽、十字基准线交点坐标及双边缘平行度容差快速检验。",
        "承接上游直线测量或卡尺边缘拟合输出的 LineData 进行无图像开销的纯几何关系计算。"
    },
    UnsuitableUseCases = new[]
    {
        "两条边缘存在明显局部凹凸弯曲或宽度起伏、需要沿长度方向多截面统计最小/最大/P95 宽度的场景（应改用宽度测量算子）。"
    },
    KnownLimitations = new[]
    {
        "在 InfiniteLine 模型下，若两线夹角大于 ParallelThreshold 则视为相交无限直线，此时输出距离恒为 0 px；测微倾对边平均间距时宜使用 Segment 模型或适当调大 ParallelThreshold。",
        "任一输入线段长度小于 1e-9 px 时将作为 DegenerateGeometry 退化几何返回失败。"
    }
)]
[InputPort("Line1", "直线 1", PortDataType.LineData, IsRequired = true, Description = "第一条输入直线或线段（支持 LineData 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。")]
[InputPort("Line2", "直线 2", PortDataType.LineData, IsRequired = true, Description = "第二条输入直线或线段（支持 LineData 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "两线最短像素距离（px）：Segment 模型下为两有限线段最短距离；InfiniteLine 模型下平行时为垂距，非平行时为 0。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "两条直线方向之间的无向夹角（deg，范围 0°~90°）。")]
[OutputPort("Intersection", "交点", PortDataType.Point, Description = "当前距离模型下的两线交点像素坐标（Position，px）；无有效交点时坐标为 (NaN, NaN)。")]
[OutputPort("HasIntersection", "是否相交", PortDataType.Boolean, Description = "当前距离模型下是否存在有效交点（Segment 模型要求线段实体相交，InfiniteLine 模型要求非平行且存在交点）。")]
[OutputPort("IsParallel", "是否平行", PortDataType.Boolean, Description = "当两线方向夹角 Angle 小于或等于 ParallelThreshold 平行阈值时输出 true。")]
[OperatorParam("ParallelThreshold", "Parallel Threshold", "double", DefaultValue = 2.0, Min = 0.0, Max = 45.0, Description = "判定两条直线平行的最大无向夹角容差阈值（°，范围 0°~45°）。")]
[OperatorParam("DistanceModel", "Distance Model", "enum", DefaultValue = "Segment", Options = new[] { "Segment|有限线段模型", "InfiniteLine|无限直线模型" }, Description = "线线距离与交点计算模型：Segment 限制在线段端点区间内，InfiniteLine 按无限延伸直线计算。")]
[OperatorParam("Unit", "Unit", "enum", DefaultValue = "Pixel", Options = new[] { "Pixel|像素 (px)" }, Description = "输出距离的计量单位（当前固定为图像像素域 Pixel）。")]
public class LineLineDistanceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LineLineDistance;

    public LineLineDistanceOperator(ILogger<LineLineDistanceOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("LineLineDistance requires Line1 and Line2"));
        }

        if (!inputs.TryGetValue("Line1", out var line1Obj) || !TryParseLine(line1Obj, out var line1))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Line1' is missing or invalid"));
        }

        if (!inputs.TryGetValue("Line2", out var line2Obj) || !TryParseLine(line2Obj, out var line2))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Line2' is missing or invalid"));
        }

        var parallelThreshold = GetDoubleParam(@operator, "ParallelThreshold", 2.0, 0, 45);
        var distanceModel = GetStringParam(@operator, "DistanceModel", "Segment");
        var unit = GetStringParam(@operator, "Unit", "Pixel");

        if (!TryParseDistanceModel(distanceModel, out var parsedModel))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("DistanceModel must be Segment or InfiniteLine"));
        }

        if (!unit.Equals("Pixel", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Unit must be Pixel"));
        }

        var len1 = line1.Length;
        var len2 = line2.Length;
        if (!MeasurementGeometryHelper.IsFinite(line1) || !MeasurementGeometryHelper.IsFinite(line2))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[DegenerateGeometry] Line coordinates must be finite numbers"));
        }

        if (len1 < 1e-9 || len2 < 1e-9)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[DegenerateGeometry] Input line is zero length"));
        }

        var angleDeg = MeasurementGeometryHelper.AngleBetweenLineDirections(line1, line2);
        var isParallel = angleDeg <= parallelThreshold;

        var hasInfiniteIntersection = MeasurementGeometryHelper.TryGetInfiniteLineIntersection(line1, line2, out var infiniteIntersection);
        var hasSegmentIntersection = MeasurementGeometryHelper.TryGetSegmentIntersection(line1, line2, out var segmentIntersection);
        var hasIntersection = parsedModel == DistanceModel.Segment ? hasSegmentIntersection : (!isParallel && hasInfiniteIntersection);
        var intersection = parsedModel == DistanceModel.Segment
            ? (hasSegmentIntersection ? segmentIntersection : MeasurementGeometryHelper.NoIntersection)
            : (hasInfiniteIntersection ? infiniteIntersection : MeasurementGeometryHelper.NoIntersection);

        var distance = parsedModel switch
        {
            DistanceModel.Segment => MeasurementGeometryHelper.DistanceSegmentToSegment(line1, line2),
            DistanceModel.InfiniteLine => isParallel
                ? MeasurementGeometryHelper.DistancePointToInfiniteLine(line1.StartX, line1.StartY, line2)
                : 0.0,
            _ => 0.0
        };
        var line1SigmaPx = MeasurementGeometryHelper.EstimateLineSigma(line1);
        var line2SigmaPx = MeasurementGeometryHelper.EstimateLineSigma(line2);
        var uncertaintyPx = MeasurementGeometryHelper.PropagateLineLineDistanceUncertainty(
            line1,
            line1SigmaPx,
            line2,
            line2SigmaPx,
            parsedModel == DistanceModel.Segment,
            parallelThreshold);

        var output = new Dictionary<string, object>
        {
            { "Distance", distance },
            { "Angle", angleDeg },
            { "Intersection", hasIntersection ? intersection : MeasurementGeometryHelper.NoIntersection },
            { "HasIntersection", hasIntersection },
            { "IsParallel", isParallel },
            { "DistanceModel", parsedModel.ToString() },
            { "Unit", "Pixel" },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", ComputeConfidence(uncertaintyPx) },
            { "UncertaintyPx", uncertaintyPx }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var threshold = GetDoubleParam(@operator, "ParallelThreshold", 2.0);
        if (threshold < 0 || threshold > 45)
        {
            return ValidationResult.Invalid("ParallelThreshold must be within [0, 45]");
        }

        if (!TryParseDistanceModel(GetStringParam(@operator, "DistanceModel", "Segment"), out _))
        {
            return ValidationResult.Invalid("DistanceModel must be Segment or InfiniteLine");
        }

        if (!GetStringParam(@operator, "Unit", "Pixel").Equals("Pixel", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Unit must be Pixel");
        }

        return ValidationResult.Valid();
    }

    private static bool TryParseDistanceModel(string model, out DistanceModel parsed)
    {
        parsed = DistanceModel.Segment;
        if (string.Equals(model, "Segment", StringComparison.OrdinalIgnoreCase))
        {
            parsed = DistanceModel.Segment;
            return true;
        }

        if (string.Equals(model, "InfiniteLine", StringComparison.OrdinalIgnoreCase))
        {
            parsed = DistanceModel.InfiniteLine;
            return true;
        }

        return false;
    }

    private static bool TryParseLine(object? obj, out LineData line)
    {
        line = new LineData();
        if (obj == null)
        {
            return false;
        }

        if (obj is LineData lineData)
        {
            line = lineData;
            return true;
        }

        if (obj is IDictionary<string, object> dict)
        {
            if (TryGetDouble(dict, "StartX", out var sx) &&
                TryGetDouble(dict, "StartY", out var sy) &&
                TryGetDouble(dict, "EndX", out var ex) &&
                TryGetDouble(dict, "EndY", out var ey))
            {
                line = new LineData((float)sx, (float)sy, (float)ex, (float)ey);
                return true;
            }

            if (TryGetDouble(dict, "X1", out sx) &&
                TryGetDouble(dict, "Y1", out sy) &&
                TryGetDouble(dict, "X2", out ex) &&
                TryGetDouble(dict, "Y2", out ey))
            {
                line = new LineData((float)sx, (float)sy, (float)ex, (float)ey);
                return true;
            }
        }

        if (obj is IDictionary legacyDict)
        {
            var normalized = legacyDict.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryParseLine(normalized, out line);
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => double.TryParse(raw.ToString(), out value)
        };
    }

    private static double ComputeConfidence(double uncertaintyPx)
    {
        if (!double.IsFinite(uncertaintyPx) || uncertaintyPx < 0)
        {
            return 0.0;
        }

        return 1.0 / (1.0 + uncertaintyPx);
    }

    private enum DistanceModel
    {
        Segment = 0,
        InfiniteLine = 1
    }
}
