using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "点线距离",
    Description = "计算点到直线或线段的最短距离。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "distance",
    Keywords = new[] { "point", "line", "distance", "perpendicular", "segment" }
)]
[AlgorithmInfo(
    Name = "二维点到线段/无限直线正交投影距离与不确定度传播",
    CoreApi = "MeasurementGeometryHelper（ProjectPointToSegment / ProjectPointToInfiniteLine / DistancePointToSegment / DistancePointToInfiniteLine / PropagatePointLineDistanceUncertainty 点线正交投影）",
    ImplementationStrategy = "解析多格式输入点与直线并校验坐标有限性及非零长度约束；按 Segment 或 InfiniteLine 模型将待测点正交投影至有限线段（投影比例钳位至 [0,1]）或无限延伸直线，闭式计算垂足坐标与最短欧氏距离，并结合点与直线的定位标准差完成一阶距离不确定度传播。",
    TimeComplexity = "O(1)（常数级闭式几何投影）",
    TypicalLatency = "< 0.05 ms（纯标量解析几何计算）",
    SpaceComplexity = "O(1)（常数级标量内存）",
    SuitableUseCases = new[]
    {
        "圆心、焊点、角点或特征质心到零件基准边缘直线的最短垂距与投影垂足坐标精确求解。",
        "配合上游卡尺、圆测量与直线测量算子构建零图像拷贝的轻量化二维尺寸链计算。"
    },
    UnsuitableUseCases = new[]
    {
        "点到圆弧、椭圆、自由样条曲线或多段折线轮廓的最短距离计算。"
    },
    KnownLimitations = new[]
    {
        "输出距离为无符号非负欧氏像素距离（px），不区分待测点位于有向直线的哪一侧。",
        "输入直线段长度小于 1e-9 px 时将作为 DegenerateGeometry 退化几何拒绝计算。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Point", "Point", PortDataType.Point, IsRequired = true, Description = "待测二维特征点（支持 Position、OpenCvSharp Point/Point2f/Point2d、含 X/Y 的字典或逗号分隔坐标文本，单位 px）。")]
[InputPort("Line", "Line", PortDataType.LineData, IsRequired = true, Description = "目标参考直线或线段（支持 LineData 或含 StartX/StartY/EndX/EndY 或 X1/Y1/X2/Y2 的字典，单位 px）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "待测点到目标有限线段或无限延长直线的最短欧氏像素距离（px）。")]
[OutputPort("FootPoint", "垂足", PortDataType.Point, Description = "待测点在目标直线上的正交投影垂足像素坐标（Position，px；Segment 模型下超出线段区间时钳位至最近端点）。")]
[OperatorParam("DistanceModel", "Distance Model", "enum", DefaultValue = "Segment", Options = new[] { "Segment|有限线段模型", "InfiniteLine|无限直线模型" }, Description = "直线边界模型：Segment 限制在有限线段端点区间内求最近距离与投影点，InfiniteLine 按无限直线求正交垂距。")]
[OperatorParam("Unit", "Unit", "enum", DefaultValue = "Pixel", Options = new[] { "Pixel|像素 (px)" }, Description = "输出距离的计量单位（当前固定为图像像素域 Pixel）。")]
public class PointLineDistanceOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.PointLineDistance;

    public PointLineDistanceOperator(ILogger<PointLineDistanceOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("PointLineDistance requires Point and Line inputs"));
        }

        if (!inputs.TryGetValue("Point", out var pointObj) || !TryParsePoint(pointObj, out var point))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Point' is missing or invalid"));
        }

        if (!inputs.TryGetValue("Line", out var lineObj) || !TryParseLine(lineObj, out var line))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input 'Line' is missing or invalid"));
        }

        if (!MeasurementGeometryHelper.IsFinite(line) || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[DegenerateGeometry] Point/Line coordinates must be finite numbers"));
        }

        if (line.Length < 1e-9)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("[DegenerateGeometry] Line is zero length"));
        }

        var distanceModel = GetStringParam(@operator, "DistanceModel", "Segment");
        if (!TryParseDistanceModel(distanceModel, out var parsedModel))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("DistanceModel must be Segment or InfiniteLine"));
        }

        if (!GetStringParam(@operator, "Unit", "Pixel").Equals("Pixel", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Unit must be Pixel"));
        }

        var footPoint = parsedModel == DistanceModel.Segment
            ? MeasurementGeometryHelper.ProjectPointToSegment(point.X, point.Y, line)
            : MeasurementGeometryHelper.ProjectPointToInfiniteLine(point.X, point.Y, line);
        var distance = parsedModel == DistanceModel.Segment
            ? MeasurementGeometryHelper.DistancePointToSegment(point.X, point.Y, line)
            : MeasurementGeometryHelper.DistancePointToInfiniteLine(point.X, point.Y, line);
        var pointSigmaPx = MeasurementGeometryHelper.EstimatePointSigma(point);
        var lineSigmaPx = MeasurementGeometryHelper.EstimateLineSigma(line);
        var uncertaintyPx = MeasurementGeometryHelper.PropagatePointLineDistanceUncertainty(
            point,
            pointSigmaPx,
            line,
            lineSigmaPx,
            parsedModel == DistanceModel.Segment);

        var output = new Dictionary<string, object>
        {
            { "Distance", distance },
            { "FootPoint", footPoint },
            { "FootPointX", footPoint.X },
            { "FootPointY", footPoint.Y },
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
            return true;
        }

        if (string.Equals(model, "InfiniteLine", StringComparison.OrdinalIgnoreCase))
        {
            parsed = DistanceModel.InfiniteLine;
            return true;
        }

        return false;
    }

    private static bool TryParsePoint(object? obj, out Position point)
    {
        point = new Position(0, 0);
        if (obj == null)
        {
            return false;
        }

        switch (obj)
        {
            case Position position:
                point = position;
                return true;
            case Point cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
            case Point2f cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
            case Point2d cvPoint:
                point = new Position(cvPoint.X, cvPoint.Y);
                return true;
        }

        if (obj is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var x) &&
            TryGetDouble(dict, "Y", out var y))
        {
            point = new Position(x, y);
            return true;
        }

        if (obj is IDictionary legacyDict)
        {
            var normalized = legacyDict.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            if (TryGetDouble(normalized, "X", out var parsedX) && TryGetDouble(normalized, "Y", out var parsedY))
            {
                point = new Position(parsedX, parsedY);
                return true;
            }
        }

        var text = obj.ToString();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var stripped = text.Trim().Trim('(', ')', '[', ']');
            var parts = stripped.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 &&
                double.TryParse(parts[0], out var px) &&
                double.TryParse(parts[1], out var py))
            {
                point = new Position(px, py);
                return true;
            }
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

        if (raw is double d)
        {
            value = d;
            return true;
        }

        if (raw is float f)
        {
            value = f;
            return true;
        }

        if (raw is int i)
        {
            value = i;
            return true;
        }

        return double.TryParse(raw.ToString(), out value);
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
