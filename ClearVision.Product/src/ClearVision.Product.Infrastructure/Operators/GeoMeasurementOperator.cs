using System.Collections;
using System.Globalization;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "几何测量",
    Description = "对点、线、圆等几何元素进行通用几何测量。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "geometry",
    Keywords = new[] { "geometry", "point-line", "line-circle", "circle-circle" }
)]
[AlgorithmInfo(
    Name = "二维多态几何元素解析、距离交点求解与一阶不确定度传播",
    CoreApi = "MeasurementGeometryHelper（DistancePointToSegment / DistanceSegmentToSegment / TryGetInfiniteLineIntersection / Propagate*Uncertainty 几何距离与误差传播）",
    ImplementationStrategy = "自动或按显式类型将两个输入解析为点、直线、正圆基元，分派执行点-点、点-线、点-圆、线-线、线-圆、圆-圆共 6 类解析几何闭式计算（支持有限线段区间裁剪与无限延长线两种几何模型），输出最短距离或圆周边界净间隙、线线夹角、至多两个交点（或垂足）坐标，并调用 MeasurementGeometryHelper 进行一阶定位不确定度传播。",
    TimeComplexity = "O(1)（闭式解析几何与二次方程求根）",
    TypicalLatency = "< 0.05 ms（纯托管标量几何计算）",
    SpaceComplexity = "O(1)（常数级标量内存）",
    SuitableUseCases = new[]
    {
        "上游拟合出的特征点、边缘直线、圆孔之间的孔边净距、双孔边界间隙、线圆交点或点线垂足组合测量。",
        "需要在有限线段（Segment）与无限延长基准线（InfiniteLine）两种制图语义间切换的二维几何关系解算。"
    },
    UnsuitableUseCases = new[]
    {
        "椭圆、样条曲线或任意自由多边形轮廓之间的最短距离求解（当前仅支持点、直线、正圆三类基元）。",
        "未经标定转换直接要求三维空间物理毫米距离的场景（本算子输出均为图像像素域 px）。"
    },
    KnownLimitations = new[]
    {
        "当输入为通用字典且类型设为 Auto 时，按 Point(X/Y) -> Line(StartX..EndY) -> Circle(CenterX/CenterY/Radius 或 X/Y/R) 顺序推断；若圆字典使用 X/Y/R 键名，须显式将元素类型设为 Circle 以免被优先识别为 Point。",
        "两圆同心/分离或线圆相离无实交点时，Intersection1 与 Intersection2 坐标分量输出为 NaN。"
    }
)]
[InputPort("Element1", "几何元素 1", PortDataType.Any, IsRequired = true, Description = "第一个输入几何基元（支持 Position、LineData、CircleData 或含对应坐标键的字典，单位 px）。")]
[InputPort("Element2", "几何元素 2", PortDataType.Any, IsRequired = true, Description = "第二个输入几何基元（支持 Position、LineData、CircleData 或含对应坐标键的字典，单位 px）。")]
[OutputPort("Distance", "Distance", PortDataType.Float, Description = "两几何元素间的最短像素距离或圆周边界净间隙（px）：点-点为中心距，含圆组合为边界净间隙（相交时线-圆与圆-圆间隙为 0）。")]
[OutputPort("Angle", "Angle", PortDataType.Float, Description = "线-线组合下的无向直线方向夹角（deg，范围 0°~90°）；其余几何元素组合固定输出 0。")]
[OutputPort("Intersection1", "交点 1", PortDataType.Point, Description = "第一交点或点到直线的投影垂足像素坐标（Position，px）；无交点时坐标为 (NaN, NaN)。")]
[OutputPort("Intersection2", "交点 2", PortDataType.Point, Description = "线-圆或圆-圆相交时的第二交点像素坐标（Position，px）；单交点或无交点时坐标为 (NaN, NaN)。")]
[OutputPort("MeasureType", "测量类型", PortDataType.String, Description = "实际解析执行的几何元素组合标识（如 Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle）。")]
[OperatorParam("Element1Type", "Element1 Type", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动识别", "Point|点", "Line|直线", "Circle|圆" }, Description = "几何元素 1 的解析类型；设为 Auto 时按点、直线、圆的数据结构顺序自动推断。")]
[OperatorParam("Element2Type", "Element2 Type", "enum", DefaultValue = "Auto", Options = new[] { "Auto|自动识别", "Point|点", "Line|直线", "Circle|圆" }, Description = "几何元素 2 的解析类型；设为 Auto 时按点、直线、圆的数据结构顺序自动推断。")]
[OperatorParam("DistanceModel", "Distance Model", "enum", DefaultValue = "Segment", Options = new[] { "Segment|有限线段模型", "InfiniteLine|无限直线模型" }, Description = "涉及直线基元时的几何模型：Segment 限制在线段首尾端点之间求距离与交点，InfiniteLine 按无限延伸直线计算。")]
public class GeoMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.GeoMeasurement;

    public GeoMeasurementOperator(ILogger<GeoMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs == null ||
            !inputs.TryGetValue("Element1", out var element1Obj) ||
            !inputs.TryGetValue("Element2", out var element2Obj))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Element1 and Element2 are required"));
        }

        var type1 = ResolveType(element1Obj, GetStringParam(@operator, "Element1Type", "Auto"));
        var type2 = ResolveType(element2Obj, GetStringParam(@operator, "Element2Type", "Auto"));
        if (type1 == GeoElementType.Unknown || type2 == GeoElementType.Unknown)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Failed to resolve element types"));
        }

        if (!TryParseDistanceModel(GetStringParam(@operator, "DistanceModel", "Segment"), out var distanceModel))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("DistanceModel must be Segment or InfiniteLine"));
        }

        if (!TryMeasure(element1Obj, element2Obj, type1, type2, distanceModel, out var measurement, out var error))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(error ?? "Unsupported geometry type combination"));
        }
        var uncertaintyPx = ComputeMeasurementUncertainty(element1Obj, element2Obj, type1, type2, distanceModel);

        var output = new Dictionary<string, object>
        {
            { "Distance", measurement.Distance },
            { "Angle", measurement.Angle },
            { "Intersection1", measurement.Intersection1 },
            { "Intersection2", measurement.Intersection2 },
            { "MeasureType", measurement.MeasureType },
            { "DistanceModel", distanceModel.ToString() },
            { "DistanceUnit", "Pixel" },
            { "DistanceMeaning", measurement.DistanceMeaning },
            { "Relation", measurement.Relation },
            { "IntersectionCount", measurement.IntersectionCount },
            { "StatusCode", "OK" },
            { "StatusMessage", "Success" },
            { "Confidence", ComputeConfidence(uncertaintyPx) },
            { "UncertaintyPx", uncertaintyPx }
        };

        return Task.FromResult(OperatorExecutionOutput.Success(output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var validTypes = new[] { "Auto", "Point", "Line", "Circle" };
        var type1 = GetStringParam(@operator, "Element1Type", "Auto");
        if (!validTypes.Contains(type1, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Element1Type must be Auto, Point, Line, or Circle");
        }

        var type2 = GetStringParam(@operator, "Element2Type", "Auto");
        if (!validTypes.Contains(type2, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Element2Type must be Auto, Point, Line, or Circle");
        }

        var distanceModel = GetStringParam(@operator, "DistanceModel", "Segment");
        if (!TryParseDistanceModel(distanceModel, out _))
        {
            return ValidationResult.Invalid("DistanceModel must be Segment or InfiniteLine");
        }

        return ValidationResult.Valid();
    }

    private static bool TryMeasure(
        object element1,
        object element2,
        GeoElementType type1,
        GeoElementType type2,
        DistanceModel distanceModel,
        out GeometryMeasurement measurement,
        out string? error)
    {
        measurement = default;
        error = null;

        if (type1 == GeoElementType.Point && type2 == GeoElementType.Point &&
            TryParsePoint(element1, out var point1) &&
            TryParsePoint(element2, out var point2))
        {
            measurement = new GeometryMeasurement(
                Distance: MeasurementGeometryHelper.Distance(point1, point2),
                Angle: 0.0,
                Intersection1: MeasurementGeometryHelper.NoIntersection,
                Intersection2: MeasurementGeometryHelper.NoIntersection,
                MeasureType: "Point-Point",
                DistanceMeaning: "CenterDistance",
                Relation: "Separated",
                IntersectionCount: 0);
            return true;
        }

        if (type1 == GeoElementType.Point && type2 == GeoElementType.Line &&
            TryParsePoint(element1, out var point) &&
            TryParseLine(element2, out var line))
        {
            measurement = CreatePointLineMeasurement(point, line, distanceModel);
            return true;
        }

        if (type1 == GeoElementType.Line && type2 == GeoElementType.Point &&
            TryParseLine(element1, out line) &&
            TryParsePoint(element2, out point))
        {
            measurement = CreatePointLineMeasurement(point, line, distanceModel) with { MeasureType = "Point-Line" };
            return true;
        }

        if (type1 == GeoElementType.Point && type2 == GeoElementType.Circle &&
            TryParsePoint(element1, out point) &&
            TryParseCircle(element2, out var circle))
        {
            var centerDistance = MeasurementGeometryHelper.Distance(point.X, point.Y, circle.CenterX, circle.CenterY);
            measurement = new GeometryMeasurement(
                Distance: Math.Abs(centerDistance - circle.Radius),
                Angle: 0.0,
                Intersection1: MeasurementGeometryHelper.NoIntersection,
                Intersection2: MeasurementGeometryHelper.NoIntersection,
                MeasureType: "Point-Circle",
                DistanceMeaning: "BoundaryGap",
                Relation: centerDistance < circle.Radius ? "Inside" : "Outside",
                IntersectionCount: 0);
            return true;
        }

        if (type1 == GeoElementType.Circle && type2 == GeoElementType.Point &&
            TryParseCircle(element1, out circle) &&
            TryParsePoint(element2, out point))
        {
            var centerDistance = MeasurementGeometryHelper.Distance(point.X, point.Y, circle.CenterX, circle.CenterY);
            measurement = new GeometryMeasurement(
                Distance: Math.Abs(centerDistance - circle.Radius),
                Angle: 0.0,
                Intersection1: MeasurementGeometryHelper.NoIntersection,
                Intersection2: MeasurementGeometryHelper.NoIntersection,
                MeasureType: "Point-Circle",
                DistanceMeaning: "BoundaryGap",
                Relation: centerDistance < circle.Radius ? "Inside" : "Outside",
                IntersectionCount: 0);
            return true;
        }

        if (type1 == GeoElementType.Line && type2 == GeoElementType.Line &&
            TryParseLine(element1, out var line1) &&
            TryParseLine(element2, out var line2))
        {
            var infiniteIntersection = MeasurementGeometryHelper.TryGetInfiniteLineIntersection(line1, line2, out var cross)
                ? cross
                : MeasurementGeometryHelper.NoIntersection;
            var segmentIntersection = MeasurementGeometryHelper.TryGetSegmentIntersection(line1, line2, out var segmentCross)
                ? segmentCross
                : MeasurementGeometryHelper.NoIntersection;
            var hasSegmentIntersection = !double.IsNaN(segmentIntersection.X);
            var distance = distanceModel == DistanceModel.Segment
                ? MeasurementGeometryHelper.DistanceSegmentToSegment(line1, line2)
                : (!double.IsNaN(infiniteIntersection.X) ? 0.0 : MeasurementGeometryHelper.DistancePointToInfiniteLine(line1.StartX, line1.StartY, line2));

            measurement = new GeometryMeasurement(
                Distance: distance,
                Angle: MeasurementGeometryHelper.AngleBetweenLineDirections(line1, line2),
                Intersection1: distanceModel == DistanceModel.Segment ? segmentIntersection : infiniteIntersection,
                Intersection2: MeasurementGeometryHelper.NoIntersection,
                MeasureType: "Line-Line",
                DistanceMeaning: distanceModel == DistanceModel.Segment ? "SegmentShortestDistance" : "InfiniteLineShortestDistance",
                Relation: hasSegmentIntersection ? "Intersecting" : "Separated",
                IntersectionCount: distanceModel == DistanceModel.Segment
                    ? (hasSegmentIntersection ? 1 : 0)
                    : (double.IsNaN(infiniteIntersection.X) ? 0 : 1));
            return true;
        }

        if (type1 == GeoElementType.Line && type2 == GeoElementType.Circle &&
            TryParseLine(element1, out line1) &&
            TryParseCircle(element2, out circle))
        {
            measurement = CreateLineCircleMeasurement(line1, circle, distanceModel);
            return true;
        }

        if (type1 == GeoElementType.Circle && type2 == GeoElementType.Line &&
            TryParseCircle(element1, out circle) &&
            TryParseLine(element2, out line1))
        {
            measurement = CreateLineCircleMeasurement(line1, circle, distanceModel);
            return true;
        }

        if (type1 == GeoElementType.Circle && type2 == GeoElementType.Circle &&
            TryParseCircle(element1, out var circle1) &&
            TryParseCircle(element2, out var circle2))
        {
            measurement = CreateCircleCircleMeasurement(circle1, circle2);
            return true;
        }

        error = "Unsupported geometry type combination";
        return false;
    }

    private static GeometryMeasurement CreatePointLineMeasurement(Position point, LineData line, DistanceModel distanceModel)
    {
        var distance = distanceModel == DistanceModel.Segment
            ? MeasurementGeometryHelper.DistancePointToSegment(point.X, point.Y, line)
            : MeasurementGeometryHelper.DistancePointToInfiniteLine(point.X, point.Y, line);
        var footPoint = distanceModel == DistanceModel.Segment
            ? MeasurementGeometryHelper.ProjectPointToSegment(point.X, point.Y, line)
            : MeasurementGeometryHelper.ProjectPointToInfiniteLine(point.X, point.Y, line);

        return new GeometryMeasurement(
            Distance: distance,
            Angle: 0.0,
            Intersection1: footPoint,
            Intersection2: MeasurementGeometryHelper.NoIntersection,
            MeasureType: "Point-Line",
            DistanceMeaning: distanceModel == DistanceModel.Segment ? "PointToSegmentDistance" : "PointToInfiniteLineDistance",
            Relation: "Projected",
            IntersectionCount: 1);
    }

    private static GeometryMeasurement CreateLineCircleMeasurement(LineData line, CircleSpec circle, DistanceModel distanceModel)
    {
        var centerDistance = distanceModel == DistanceModel.Segment
            ? MeasurementGeometryHelper.DistancePointToSegment(circle.CenterX, circle.CenterY, line)
            : MeasurementGeometryHelper.DistancePointToInfiniteLine(circle.CenterX, circle.CenterY, line);
        var boundaryGap = Math.Max(0.0, centerDistance - circle.Radius);
        var intersections = SolveLineCircleIntersections(line, circle, distanceModel == DistanceModel.Segment);
        var relation = centerDistance > circle.Radius
            ? "Separated"
            : Math.Abs(centerDistance - circle.Radius) <= 1e-6
                ? "Tangent"
                : "Overlap";

        return new GeometryMeasurement(
            Distance: boundaryGap,
            Angle: 0.0,
            Intersection1: intersections.Count > 0 ? intersections[0] : MeasurementGeometryHelper.NoIntersection,
            Intersection2: intersections.Count > 1 ? intersections[1] : MeasurementGeometryHelper.NoIntersection,
            MeasureType: "Line-Circle",
            DistanceMeaning: "BoundaryGap",
            Relation: relation,
            IntersectionCount: intersections.Count);
    }

    private static GeometryMeasurement CreateCircleCircleMeasurement(CircleSpec first, CircleSpec second)
    {
        var centerDistance = MeasurementGeometryHelper.Distance(first.CenterX, first.CenterY, second.CenterX, second.CenterY);
        string relation;
        double distance;

        if (centerDistance > first.Radius + second.Radius)
        {
            relation = "Separated";
            distance = centerDistance - first.Radius - second.Radius;
        }
        else if (centerDistance < Math.Abs(first.Radius - second.Radius))
        {
            relation = "Contained";
            distance = Math.Abs(first.Radius - second.Radius) - centerDistance;
        }
        else
        {
            relation = Math.Abs(centerDistance - (first.Radius + second.Radius)) <= 1e-6 ||
                       Math.Abs(centerDistance - Math.Abs(first.Radius - second.Radius)) <= 1e-6
                ? "Tangent"
                : "Intersecting";
            distance = 0.0;
        }

        var intersections = SolveCircleCircleIntersections(first, second);
        return new GeometryMeasurement(
            Distance: distance,
            Angle: 0.0,
            Intersection1: intersections.Count > 0 ? intersections[0] : MeasurementGeometryHelper.NoIntersection,
            Intersection2: intersections.Count > 1 ? intersections[1] : MeasurementGeometryHelper.NoIntersection,
            MeasureType: "Circle-Circle",
            DistanceMeaning: "BoundaryGap",
            Relation: relation,
            IntersectionCount: intersections.Count);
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

    private static double ComputeMeasurementUncertainty(
        object element1,
        object element2,
        GeoElementType type1,
        GeoElementType type2,
        DistanceModel distanceModel)
    {
        if (type1 == GeoElementType.Point && type2 == GeoElementType.Point &&
            TryParsePoint(element1, out var point1) &&
            TryParsePoint(element2, out var point2))
        {
            return MeasurementGeometryHelper.PropagatePointPointDistanceUncertainty(
                point1,
                MeasurementGeometryHelper.EstimatePointSigma(point1),
                point2,
                MeasurementGeometryHelper.EstimatePointSigma(point2));
        }

        if (type1 == GeoElementType.Point && type2 == GeoElementType.Line &&
            TryParsePoint(element1, out var point) &&
            TryParseLine(element2, out var line))
        {
            return MeasurementGeometryHelper.PropagatePointLineDistanceUncertainty(
                point,
                MeasurementGeometryHelper.EstimatePointSigma(point),
                line,
                MeasurementGeometryHelper.EstimateLineSigma(line),
                distanceModel == DistanceModel.Segment);
        }

        if (type1 == GeoElementType.Line && type2 == GeoElementType.Point &&
            TryParseLine(element1, out line) &&
            TryParsePoint(element2, out point))
        {
            return MeasurementGeometryHelper.PropagatePointLineDistanceUncertainty(
                point,
                MeasurementGeometryHelper.EstimatePointSigma(point),
                line,
                MeasurementGeometryHelper.EstimateLineSigma(line),
                distanceModel == DistanceModel.Segment);
        }

        if (type1 == GeoElementType.Line && type2 == GeoElementType.Line &&
            TryParseLine(element1, out var line1) &&
            TryParseLine(element2, out var line2))
        {
            return MeasurementGeometryHelper.PropagateLineLineDistanceUncertainty(
                line1,
                MeasurementGeometryHelper.EstimateLineSigma(line1),
                line2,
                MeasurementGeometryHelper.EstimateLineSigma(line2),
                distanceModel == DistanceModel.Segment,
                0.5);
        }

        if (type1 == GeoElementType.Point && type2 == GeoElementType.Circle &&
            TryParsePoint(element1, out point) &&
            TryParseCircle(element2, out var circle))
        {
            var circleSigma = MeasurementGeometryHelper.EstimateCircleSigma(circle.CenterX, circle.CenterY, circle.Radius);
            return MeasurementGeometryHelper.PropagatePointCircleGapUncertainty(
                point,
                MeasurementGeometryHelper.EstimatePointSigma(point),
                new Position(circle.CenterX, circle.CenterY),
                circleSigma,
                circle.Radius,
                circleSigma);
        }

        if (type1 == GeoElementType.Circle && type2 == GeoElementType.Point &&
            TryParseCircle(element1, out circle) &&
            TryParsePoint(element2, out point))
        {
            var circleSigma = MeasurementGeometryHelper.EstimateCircleSigma(circle.CenterX, circle.CenterY, circle.Radius);
            return MeasurementGeometryHelper.PropagatePointCircleGapUncertainty(
                point,
                MeasurementGeometryHelper.EstimatePointSigma(point),
                new Position(circle.CenterX, circle.CenterY),
                circleSigma,
                circle.Radius,
                circleSigma);
        }

        if (type1 == GeoElementType.Line && type2 == GeoElementType.Circle &&
            TryParseLine(element1, out line) &&
            TryParseCircle(element2, out circle))
        {
            var circleSigma = MeasurementGeometryHelper.EstimateCircleSigma(circle.CenterX, circle.CenterY, circle.Radius);
            return MeasurementGeometryHelper.PropagateLineCircleGapUncertainty(
                line,
                MeasurementGeometryHelper.EstimateLineSigma(line),
                new Position(circle.CenterX, circle.CenterY),
                circleSigma,
                circle.Radius,
                circleSigma,
                distanceModel == DistanceModel.Segment);
        }

        if (type1 == GeoElementType.Circle && type2 == GeoElementType.Line &&
            TryParseCircle(element1, out circle) &&
            TryParseLine(element2, out line))
        {
            var circleSigma = MeasurementGeometryHelper.EstimateCircleSigma(circle.CenterX, circle.CenterY, circle.Radius);
            return MeasurementGeometryHelper.PropagateLineCircleGapUncertainty(
                line,
                MeasurementGeometryHelper.EstimateLineSigma(line),
                new Position(circle.CenterX, circle.CenterY),
                circleSigma,
                circle.Radius,
                circleSigma,
                distanceModel == DistanceModel.Segment);
        }

        if (type1 == GeoElementType.Circle && type2 == GeoElementType.Circle &&
            TryParseCircle(element1, out var circle1) &&
            TryParseCircle(element2, out var circle2))
        {
            var circle1Sigma = MeasurementGeometryHelper.EstimateCircleSigma(circle1.CenterX, circle1.CenterY, circle1.Radius);
            var circle2Sigma = MeasurementGeometryHelper.EstimateCircleSigma(circle2.CenterX, circle2.CenterY, circle2.Radius);
            return MeasurementGeometryHelper.PropagateCircleCircleGapUncertainty(
                new Position(circle1.CenterX, circle1.CenterY),
                circle1Sigma,
                circle1.Radius,
                circle1Sigma,
                new Position(circle2.CenterX, circle2.CenterY),
                circle2Sigma,
                circle2.Radius,
                circle2Sigma);
        }

        return double.NaN;
    }

    private static double ComputeConfidence(double uncertaintyPx)
    {
        if (!double.IsFinite(uncertaintyPx) || uncertaintyPx < 0)
        {
            return 0.0;
        }

        return 1.0 / (1.0 + uncertaintyPx);
    }

    private static GeoElementType ResolveType(object raw, string preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && !preferred.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            return preferred.ToLowerInvariant() switch
            {
                "point" => GeoElementType.Point,
                "line" => GeoElementType.Line,
                "circle" => GeoElementType.Circle,
                _ => GeoElementType.Unknown
            };
        }

        if (TryParsePoint(raw, out _))
        {
            return GeoElementType.Point;
        }

        if (TryParseLine(raw, out _))
        {
            return GeoElementType.Line;
        }

        return TryParseCircle(raw, out _) ? GeoElementType.Circle : GeoElementType.Unknown;
    }

    private static List<Position> SolveLineCircleIntersections(LineData line, CircleSpec circle, bool clampToSegment)
    {
        var result = new List<Position>();
        var x1 = line.StartX - circle.CenterX;
        var y1 = line.StartY - circle.CenterY;
        var x2 = line.EndX - circle.CenterX;
        var y2 = line.EndY - circle.CenterY;
        var dx = x2 - x1;
        var dy = y2 - y1;

        var a = (dx * dx) + (dy * dy);
        var b = 2 * ((x1 * dx) + (y1 * dy));
        var c = (x1 * x1) + (y1 * y1) - (circle.Radius * circle.Radius);
        var delta = (b * b) - (4 * a * c);
        if (delta < 0 || Math.Abs(a) < 1e-12)
        {
            return result;
        }

        var sqrtDelta = Math.Sqrt(Math.Max(0.0, delta));
        var roots = new[] { (-b + sqrtDelta) / (2 * a), (-b - sqrtDelta) / (2 * a) };
        foreach (var t in roots)
        {
            if (clampToSegment && (t < -1e-9 || t > 1 + 1e-9))
            {
                continue;
            }

            var point = new Position(
                line.StartX + (t * (line.EndX - line.StartX)),
                line.StartY + (t * (line.EndY - line.StartY)));

            if (result.All(existing => MeasurementGeometryHelper.Distance(existing, point) > 1e-6))
            {
                result.Add(point);
            }
        }

        return result;
    }

    private static List<Position> SolveCircleCircleIntersections(CircleSpec first, CircleSpec second)
    {
        var result = new List<Position>();
        var dx = second.CenterX - first.CenterX;
        var dy = second.CenterY - first.CenterY;
        var distance = Math.Sqrt((dx * dx) + (dy * dy));

        if (distance < 1e-9 || distance > first.Radius + second.Radius || distance < Math.Abs(first.Radius - second.Radius))
        {
            return result;
        }

        var a = ((first.Radius * first.Radius) - (second.Radius * second.Radius) + (distance * distance)) / (2 * distance);
        var hSquared = (first.Radius * first.Radius) - (a * a);
        if (hSquared < 0)
        {
            return result;
        }

        var h = Math.Sqrt(Math.Max(0.0, hSquared));
        var xm = first.CenterX + ((a * dx) / distance);
        var ym = first.CenterY + ((a * dy) / distance);
        var rx = -dy * (h / distance);
        var ry = dx * (h / distance);

        result.Add(new Position(xm + rx, ym + ry));
        if (h > 1e-9)
        {
            result.Add(new Position(xm - rx, ym - ry));
        }

        return result;
    }

    private static bool TryParsePoint(object? obj, out Position point)
    {
        point = new Position(0, 0);
        if (obj == null)
        {
            return false;
        }

        if (obj is Position position)
        {
            if (!IsFinite(position.X) || !IsFinite(position.Y))
            {
                return false;
            }

            point = position;
            return true;
        }

        if (obj is IDictionary<string, object> dict &&
            TryGetDouble(dict, "X", out var x) &&
            TryGetDouble(dict, "Y", out var y))
        {
            point = new Position(x, y);
            return true;
        }

        if (obj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryParsePoint(normalized, out point);
        }

        return false;
    }

    private static bool TryParseLine(object? raw, out LineData line)
    {
        line = new LineData();
        if (raw == null)
        {
            return false;
        }

        if (raw is LineData data)
        {
            if (!IsFinite(data.StartX) ||
                !IsFinite(data.StartY) ||
                !IsFinite(data.EndX) ||
                !IsFinite(data.EndY))
            {
                return false;
            }

            line = data;
            return true;
        }

        if (raw is IDictionary<string, object> dict &&
            TryGetFloat(dict, "StartX", out var x1) &&
            TryGetFloat(dict, "StartY", out var y1) &&
            TryGetFloat(dict, "EndX", out var x2) &&
            TryGetFloat(dict, "EndY", out var y2))
        {
            line = new LineData(x1, y1, x2, y2);
            return true;
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0f, StringComparer.OrdinalIgnoreCase);
            return TryParseLine(normalized, out line);
        }

        return false;
    }

    private static bool TryParseCircle(object? raw, out CircleSpec circle)
    {
        circle = new CircleSpec(0, 0, 0);
        if (raw == null)
        {
            return false;
        }

        if (raw is CircleData data)
        {
            if (!IsValidRadius(data.Radius) || !IsFinite(data.CenterX) || !IsFinite(data.CenterY))
            {
                return false;
            }

            circle = new CircleSpec(data.CenterX, data.CenterY, data.Radius);
            return true;
        }

        if (raw is IDictionary<string, object> dict)
        {
            if (TryGetDouble(dict, "CenterX", out var cx) &&
                TryGetDouble(dict, "CenterY", out var cy) &&
                TryGetDouble(dict, "Radius", out var radius) &&
                IsValidRadius(radius))
            {
                circle = new CircleSpec(cx, cy, radius);
                return true;
            }

            if (TryGetDouble(dict, "X", out cx) &&
                TryGetDouble(dict, "Y", out cy) &&
                TryGetDouble(dict, "R", out radius) &&
                IsValidRadius(radius))
            {
                circle = new CircleSpec(cx, cy, radius);
                return true;
            }
        }

        if (raw is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryParseCircle(normalized, out circle);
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

        var parsed = raw switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            _ => TryParseInvariantDouble(raw.ToString(), out var invariantValue) ? invariantValue : double.NaN
        };

        if (!IsFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryGetFloat(IDictionary<string, object> dict, string key, out float value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        var parsed = raw switch
        {
            float f => f,
            double d => (float)d,
            int i => i,
            long l => l,
            _ => TryParseInvariantFloat(raw.ToString(), out var invariantValue) ? invariantValue : float.NaN
        };

        if (!IsFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryParseInvariantDouble(string? raw, out double value)
    {
        value = 0;
        return !string.IsNullOrWhiteSpace(raw) &&
               double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseInvariantFloat(string? raw, out float value)
    {
        value = 0;
        return !string.IsNullOrWhiteSpace(raw) &&
               float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsFinite(double value) => double.IsFinite(value);

    private static bool IsFinite(float value) => float.IsFinite(value);

    private static bool IsValidRadius(double radius) => IsFinite(radius) && radius > 0;

    private static bool IsValidRadius(float radius) => IsFinite(radius) && radius > 0;

    private enum GeoElementType
    {
        Unknown = 0,
        Point,
        Line,
        Circle
    }

    private enum DistanceModel
    {
        Segment = 0,
        InfiniteLine = 1
    }

    private sealed record CircleSpec(double CenterX, double CenterY, double Radius);

    private readonly record struct GeometryMeasurement(
        double Distance,
        double Angle,
        Position Intersection1,
        Position Intersection2,
        string MeasureType,
        string DistanceMeaning,
        string Relation,
        int IntersectionCount);
}
