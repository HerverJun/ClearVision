// MeasureDistanceCore.cs
// 零原生 OpenCV P/Invoke 依赖的统一二维基础几何测量纯托管双精度核心与 28 变体权威图像契约提供器：
// 1. 六模式（PointToPoint / Horizontal / Vertical / PointToLine / LineToLine / ThreePointAngle）严格解析与非活跃条件参数物理隔离
// 2. SatisfiedByInputPorts 回退坐标（X1/Y1/X2/Y2）静态校验不拦截；运行期显式端口优先，非法/空值/非有限端口严格失败关闭，严禁静默回退默认坐标
// 3. InvariantCulture + NumberStyles.Float（无 AllowThousands，拒绝 bool 与 NaN/±Infinity）解析多格式点/线几何，全程保持 IEEE-754 double 不窄化 float
// 4. 局部锚点/质心平移消除 1e8+ 大坐标灾难性抵消，尺度感知 IEEE-754 阈值 max(1e-11, 64 * 2^-52 * scale) 退化/共线门禁与平移不变不确定度传播
// 5. OpenCV XY_SHIFT=16（[-16384, 16384]）定点安全视口 Liang-Barsky 裁剪叠加规划与 28 精确变体图像输入契约

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum MeasureDistanceMode
{
    PointToPoint = 0,
    Horizontal = 1,
    Vertical = 2,
    PointToLine = 3,
    LineToLine = 4,
    ThreePointAngle = 5
}

internal enum MeasureDistanceLineModel
{
    Segment = 0,
    InfiniteLine = 1
}

internal enum MeasureDistanceAngleUnit
{
    Degree = 0,
    Radian = 1
}

internal enum MeasureDistanceOverlayRole
{
    MeasurementBridge = 0,
    ReferenceLine1 = 1,
    ReferenceLine2 = 2,
    ExtensionGuide = 3,
    PrimaryEndpointMarker = 4,
    SecondaryEndpointMarker = 5,
    TertiaryEndpointMarker = 6,
    IntersectionOrVertexMarker = 7,
    AngleArc = 8
}

internal readonly record struct MeasureDistancePoint2D(double X, double Y)
{
    public Position ToPosition() => new(X, Y);
}

internal readonly record struct MeasureDistanceLine2D(double StartX, double StartY, double EndX, double EndY)
{
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double MidX => MeasureDistanceCore.SymmetricMidpoint(StartX, EndX);
    public double MidY => MeasureDistanceCore.SymmetricMidpoint(StartY, EndY);
    public double Length => MeasureDistanceCore.SafeHypot(EndX - StartX, EndY - StartY);
}

internal readonly record struct MeasureDistanceParameters(
    MeasureDistanceMode Mode,
    string CanonicalMeasureType,
    MeasureDistanceLineModel DistanceModel,
    string CanonicalDistanceModel,
    double ParallelThresholdDeg,
    MeasureDistanceAngleUnit AngleUnit,
    string CanonicalAngleUnit);

internal readonly record struct MeasureDistanceResult(
    MeasureDistanceMode Mode,
    string CanonicalMeasureType,
    double Value,
    string CanonicalUnit,
    double Distance,
    double SignedDistance,
    double DeltaX,
    double DeltaY,
    double Angle,
    double AngleDegrees,
    double AngleRadians,
    double UncertaintyPx,
    double UncertaintyDeg,
    double UncertaintyRad,
    double Confidence,
    string CanonicalDistanceModel,
    MeasureDistanceLineModel DistanceModel,
    Position FootPoint,
    Position Intersection,
    bool HasIntersection,
    bool IsParallel,
    Position ClosestPoint1,
    Position ClosestPoint2,
    Position Vertex,
    MeasureDistancePoint2D StartPoint,
    MeasureDistancePoint2D RawEndPoint,
    MeasureDistancePoint2D ResolvedEndPoint,
    MeasureDistancePoint2D ThirdPoint,
    MeasureDistanceLine2D Line1,
    MeasureDistanceLine2D Line2,
    bool UsedPortInputs);

internal readonly record struct MeasureDistanceViewportEnvelope(double MinX, double MinY, double MaxX, double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) &&
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY;
}

internal readonly record struct MeasureDistanceSafePixelPoint(int X, int Y);

internal readonly record struct MeasureDistanceClippedSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    double ExactStartX,
    double ExactStartY,
    double ExactEndX,
    double ExactEndY)
{
    public double ClippedLength => MeasureDistanceCore.SafeHypot(ExactEndX - ExactStartX, ExactEndY - ExactStartY);
}

internal readonly record struct MeasureDistanceOverlaySegmentItem(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    MeasureDistanceOverlayRole Role,
    int Thickness);

internal readonly record struct MeasureDistanceOverlayCircleItem(
    int CenterX,
    int CenterY,
    int Radius,
    MeasureDistanceOverlayRole Role);

internal sealed record MeasureDistanceOverlayPlan(
    IReadOnlyList<MeasureDistanceOverlaySegmentItem> Segments,
    IReadOnlyList<MeasureDistanceOverlayCircleItem> Circles,
    IReadOnlyList<MeasureDistanceSafePixelPoint> ArcPolyline,
    MeasureDistanceSafePixelPoint LabelAnchor,
    string LabelText);

internal static class MeasureDistanceCore
{
    public const int DefaultX1 = 0;
    public const int DefaultY1 = 0;
    public const int DefaultX2 = 100;
    public const int DefaultY2 = 100;

    public const string DefaultMeasureType = "PointToPoint";
    public const string DefaultDistanceModel = "Segment";
    public const double DefaultParallelThresholdDeg = 2.0;
    public const double MinParallelThresholdDeg = 0.0;
    public const double MaxParallelThresholdDeg = 45.0;
    public const string DefaultAngleUnit = "Degree";

    public const double DoubleUnitRoundoff = 2.2204460492503131e-16; // IEEE-754 binary64 2^-52
    public const double BaseExactGeometryTolerancePx = 1e-11;
    public const double MinDirectionalSegmentLengthPx = 1e-6;
    public const double ParallelSinThreshold = 1e-12;

    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string MeasureTypeRuleReasonCode = "MEASUREMENT_TYPE";
    public const string CoordinatesRuleReasonCode = "MEASUREMENT_COORDINATES_ONLY_FOR_POINT_DISTANCE";
    public const string DistanceModelRuleReasonCode = "MEASUREMENT_DISTANCE_MODEL_ONLY_FOR_LINE_DISTANCE";
    public const string ParallelThresholdRuleReasonCode = "MEASUREMENT_PARALLEL_THRESHOLD_ONLY_FOR_LINE_TO_LINE";
    public const string AngleUnitRuleReasonCode = "MEASUREMENT_ANGLE_UNIT_ONLY_FOR_ANGLE";

    private const double DashLengthPx = 8.0;
    private const double DashGapPx = 6.0;
    private const int MaxDashCountPerExtension = 512;
    private const double ArcMarkerRadiusPx = 18.0;
    private const int ArcPolylineSampleCount = 16;

    private static readonly string[] StartEndScalarKeys = ["StartX", "StartY", "EndX", "EndY"];
    private static readonly string[] LegacyLineScalarKeys = ["X1", "Y1", "X2", "Y2"];
    private static readonly string[] StartEndPointKeys = ["Start", "End"];
    private static readonly string[] P1P2PointKeys = ["P1", "P2"];
    private static readonly string[] Point1Point2Keys = ["Point1", "Point2"];

    public static Position NoIntersection => MeasurementGeometryHelper.NoIntersection;

    public static double ComputeScaleAwareTolerance(double coordinateScale, double floor = BaseExactGeometryTolerancePx)
    {
        var safeScale = double.IsFinite(coordinateScale) && coordinateScale > 1.0 ? coordinateScale : 1.0;
        var safeFloor = double.IsFinite(floor) && floor > 0.0 ? floor : BaseExactGeometryTolerancePx;
        return Math.Max(safeFloor, 64.0 * DoubleUnitRoundoff * safeScale);
    }

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        // X1/Y1/X2/Y2 均声明了 SatisfiedByInputPorts（PointA / PointB），静态参数校验阶段无画布连线与 inputs 上下文，
        // 严禁在静态阶段拦截回退坐标参数；同时非当前激活 MeasureType 的隐藏/忽略参数在此处彻底物理隔离。
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out MeasureDistanceParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictStringParameter(@operator, "MeasureType", DefaultMeasureType, out var rawMeasureType, out error))
        {
            return false;
        }

        if (!TryParseMeasureMode(rawMeasureType, out var mode, out var canonicalMeasureType))
        {
            return Fail($"Unsupported measure type: {rawMeasureType}", out error);
        }

        var distanceModel = MeasureDistanceLineModel.Segment;
        var canonicalDistanceModel = DefaultDistanceModel;
        var parallelThreshold = DefaultParallelThresholdDeg;
        var angleUnit = MeasureDistanceAngleUnit.Degree;
        var canonicalAngleUnit = DefaultAngleUnit;

        // 按激活模式物理隔离：仅解析当前 MeasureType 真正启用的子参数，隐藏/忽略态脏值绝不污染活跃模式
        if (mode is MeasureDistanceMode.PointToLine or MeasureDistanceMode.LineToLine)
        {
            if (!TryReadStrictStringParameter(@operator, "DistanceModel", DefaultDistanceModel, out var rawDistanceModel, out error) ||
                !TryParseDistanceModel(rawDistanceModel, out distanceModel, out canonicalDistanceModel))
            {
                return Fail("DistanceModel must be Segment or InfiniteLine.", out error);
            }
        }

        if (mode == MeasureDistanceMode.LineToLine)
        {
            if (!TryReadStrictDoubleParameter(@operator, "ParallelThreshold", DefaultParallelThresholdDeg, out parallelThreshold, out error) ||
                parallelThreshold < MinParallelThresholdDeg ||
                parallelThreshold > MaxParallelThresholdDeg)
            {
                return Fail("ParallelThreshold must be a finite number within [0, 45].", out error);
            }
        }

        if (mode == MeasureDistanceMode.ThreePointAngle)
        {
            if (!TryReadStrictStringParameter(@operator, "AngleUnit", DefaultAngleUnit, out var rawAngleUnit, out error) ||
                !TryParseAngleUnit(rawAngleUnit, out angleUnit, out canonicalAngleUnit))
            {
                return Fail("AngleUnit must be Degree or Radian.", out error);
            }
        }

        parameters = new MeasureDistanceParameters(
            mode,
            canonicalMeasureType,
            distanceModel,
            canonicalDistanceModel,
            parallelThreshold,
            angleUnit,
            canonicalAngleUnit);
        error = string.Empty;
        return true;
    }

    public static bool TryMeasure(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        bool hasValidImage,
        out MeasureDistanceResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        return TryMeasureResolved(parameters, @operator, inputs, hasValidImage, out result, out error);
    }

    public static bool TryMeasureResolved(
        in MeasureDistanceParameters parameters,
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        bool hasValidImage,
        out MeasureDistanceResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        return parameters.Mode switch
        {
            MeasureDistanceMode.PointToPoint or MeasureDistanceMode.Horizontal or MeasureDistanceMode.Vertical =>
                TryExecutePointDistanceMode(in parameters, @operator, inputs, hasValidImage, out result, out error),
            MeasureDistanceMode.PointToLine =>
                TryExecutePointToLineMode(in parameters, inputs, out result, out error),
            MeasureDistanceMode.LineToLine =>
                TryExecuteLineToLineMode(in parameters, inputs, out result, out error),
            MeasureDistanceMode.ThreePointAngle =>
                TryExecuteThreePointAngleMode(in parameters, inputs, out result, out error),
            _ => FailResult($"Unsupported measure type: {parameters.CanonicalMeasureType}", out result, out error)
        };
    }

    public static Dictionary<string, object> BuildOutputDictionary(in MeasureDistanceResult result)
    {
        var output = new Dictionary<string, object>
        {
            ["MeasurementType"] = result.CanonicalMeasureType,
            ["Value"] = result.Value,
            ["Unit"] = result.CanonicalUnit,
            ["StatusCode"] = "OK",
            ["StatusMessage"] = "Success",
            ["Confidence"] = result.Confidence,
            ["UncertaintyPx"] = result.UncertaintyPx
        };

        switch (result.Mode)
        {
            case MeasureDistanceMode.PointToPoint:
            case MeasureDistanceMode.Horizontal:
            case MeasureDistanceMode.Vertical:
                output["Distance"] = result.Distance;
                output["X1"] = result.StartPoint.X;
                output["Y1"] = result.StartPoint.Y;
                output["X2"] = result.ResolvedEndPoint.X;
                output["Y2"] = result.ResolvedEndPoint.Y;
                output["DeltaX"] = result.DeltaX;
                output["DeltaY"] = result.DeltaY;
                output["MeasureType"] = result.CanonicalMeasureType;
                break;

            case MeasureDistanceMode.PointToLine:
                output["Distance"] = result.Distance;
                output["DistanceModel"] = result.CanonicalDistanceModel;
                output["FootPoint"] = result.FootPoint;
                output["FootPointX"] = result.FootPoint.X;
                output["FootPointY"] = result.FootPoint.Y;
                output["DeltaX"] = result.DeltaX;
                output["DeltaY"] = result.DeltaY;
                output["SignedDistance"] = result.SignedDistance;
                break;

            case MeasureDistanceMode.LineToLine:
                output["Distance"] = result.Distance;
                output["Angle"] = result.Angle;
                output["DistanceModel"] = result.CanonicalDistanceModel;
                output["Intersection"] = result.HasIntersection ? result.Intersection : NoIntersection;
                output["HasIntersection"] = result.HasIntersection;
                output["IsParallel"] = result.IsParallel;
                output["ClosestPoint1"] = result.ClosestPoint1;
                output["ClosestPoint2"] = result.ClosestPoint2;
                break;

            case MeasureDistanceMode.ThreePointAngle:
                output["Angle"] = result.Angle;
                output["AngleDegrees"] = result.AngleDegrees;
                output["AngleRadians"] = result.AngleRadians;
                output["UncertaintyDeg"] = result.UncertaintyDeg;
                output["UncertaintyRad"] = result.UncertaintyRad;
                output["Vertex"] = result.Vertex;
                break;
        }

        return output;
    }

    public static bool TryComputePointDistanceGeometry(
        MeasureDistancePoint2D pointA,
        double pointASigmaPx,
        MeasureDistancePoint2D pointB,
        double pointBSigmaPx,
        MeasureDistanceMode mode,
        string canonicalMeasureType,
        bool usedPortInputs,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;
        if (!double.IsFinite(pointA.X) || !double.IsFinite(pointA.Y) ||
            !double.IsFinite(pointB.X) || !double.IsFinite(pointB.Y))
        {
            return Fail("[DegenerateGeometry] Point coordinates must be finite numbers.", out error);
        }

        var rawDeltaX = pointB.X - pointA.X;
        var rawDeltaY = pointB.Y - pointA.Y;
        if (!double.IsFinite(rawDeltaX) || !double.IsFinite(rawDeltaY))
        {
            return Fail("[DegenerateGeometry] Point coordinate span overflowed finite double bounds.", out error);
        }

        var coordScale = MaxAbs4(pointA.X, pointA.Y, pointB.X, pointB.Y);
        var degeneracyTol = ComputeScaleAwareTolerance(coordScale, BaseExactGeometryTolerancePx);

        double distance;
        MeasureDistancePoint2D resolvedEnd;
        double deltaX;
        double deltaY;

        switch (mode)
        {
            case MeasureDistanceMode.PointToPoint:
                distance = SafeHypot(rawDeltaX, rawDeltaY);
                resolvedEnd = pointB;
                deltaX = NormalizeZero(rawDeltaX);
                deltaY = NormalizeZero(rawDeltaY);
                break;

            case MeasureDistanceMode.Horizontal:
                distance = Math.Abs(rawDeltaX);
                resolvedEnd = new MeasureDistancePoint2D(pointB.X, pointA.Y);
                deltaX = NormalizeZero(rawDeltaX);
                deltaY = 0.0;
                break;

            case MeasureDistanceMode.Vertical:
                distance = Math.Abs(rawDeltaY);
                resolvedEnd = new MeasureDistancePoint2D(pointA.X, pointB.Y);
                deltaX = 0.0;
                deltaY = NormalizeZero(rawDeltaY);
                break;

            default:
                return Fail($"Unsupported point distance mode: {mode}.", out error);
        }

        if (!double.IsFinite(distance) || distance <= degeneracyTol)
        {
            return Fail("[DegenerateGeometry] Measurement distance is zero or below IEEE-754 coordinate resolution.", out error);
        }

        var safeSigmaA = double.IsFinite(pointASigmaPx) && pointASigmaPx > 0.0 ? pointASigmaPx : 0.0;
        var safeSigmaB = double.IsFinite(pointBSigmaPx) && pointBSigmaPx > 0.0 ? pointBSigmaPx : 0.0;
        // 各向同性二维点定位误差下，欧氏距离与水平/垂直分量的一阶解析雅可比合成标准差均为 hypot(sigmaA, sigmaB)，严格平移不变
        var uncertaintyPx = SafeHypot(safeSigmaA, safeSigmaB);
        var confidence = ComputeDistanceConfidence(uncertaintyPx);

        result = new MeasureDistanceResult(
            Mode: mode,
            CanonicalMeasureType: canonicalMeasureType,
            Value: NormalizeZero(distance),
            CanonicalUnit: "Pixel",
            Distance: NormalizeZero(distance),
            SignedDistance: NormalizeZero(distance),
            DeltaX: deltaX,
            DeltaY: deltaY,
            Angle: 0.0,
            AngleDegrees: 0.0,
            AngleRadians: 0.0,
            UncertaintyPx: uncertaintyPx,
            UncertaintyDeg: 0.0,
            UncertaintyRad: 0.0,
            Confidence: confidence,
            CanonicalDistanceModel: DefaultDistanceModel,
            DistanceModel: MeasureDistanceLineModel.Segment,
            FootPoint: resolvedEnd.ToPosition(),
            Intersection: NoIntersection,
            HasIntersection: false,
            IsParallel: false,
            ClosestPoint1: pointA.ToPosition(),
            ClosestPoint2: resolvedEnd.ToPosition(),
            Vertex: NoIntersection,
            StartPoint: pointA,
            RawEndPoint: pointB,
            ResolvedEndPoint: resolvedEnd,
            ThirdPoint: default,
            Line1: default,
            Line2: default,
            UsedPortInputs: usedPortInputs);
        error = string.Empty;
        return true;
    }

    public static bool TryComputePointToLineGeometry(
        MeasureDistancePoint2D point,
        double pointSigmaPx,
        MeasureDistanceLine2D line,
        double lineSigmaPx,
        MeasureDistanceLineModel distanceModel,
        string canonicalDistanceModel,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            !double.IsFinite(line.StartX) || !double.IsFinite(line.StartY) ||
            !double.IsFinite(line.EndX) || !double.IsFinite(line.EndY))
        {
            return Fail("[DegenerateGeometry] Point/Line coordinates must be finite numbers.", out error);
        }

        var vx = line.EndX - line.StartX;
        var vy = line.EndY - line.StartY;
        var length = SafeHypot(vx, vy);
        if (!double.IsFinite(vx) || !double.IsFinite(vy) || !double.IsFinite(length))
        {
            return Fail("[DegenerateGeometry] Line1 coordinate span overflowed finite double bounds.", out error);
        }

        var lineCoordScale = MaxAbs4(line.StartX, line.StartY, line.EndX, line.EndY);
        var minLineLen = ComputeScaleAwareTolerance(lineCoordScale, MinDirectionalSegmentLengthPx);
        if (length <= minLineLen)
        {
            return Fail("[DegenerateGeometry] Line1 is zero length or degenerate.", out error);
        }

        var ux = vx / length;
        var uy = vy / length;

        // 选取距离待测点更近的线段端点作为局部双精度中心原点，彻底消除 1e8+ 全局大坐标叉积灾难性抵消
        var dxStart = point.X - line.StartX;
        var dyStart = point.Y - line.StartY;
        var dxEnd = point.X - line.EndX;
        var dyEnd = point.Y - line.EndY;
        if (!double.IsFinite(dxStart) || !double.IsFinite(dyStart) ||
            !double.IsFinite(dxEnd) || !double.IsFinite(dyEnd))
        {
            return Fail("[DegenerateGeometry] Relative offset between PointA and Line1 overflowed finite double bounds.", out error);
        }

        var distToStart = SafeHypot(dxStart, dyStart);
        var distToEnd = SafeHypot(dxEnd, dyEnd);
        if (!double.IsFinite(distToStart) || !double.IsFinite(distToEnd))
        {
            return Fail("[DegenerateGeometry] Point-to-endpoint Euclidean distance overflowed finite double bounds.", out error);
        }

        var anchorAtStart = distToStart <= distToEnd;
        double projFromAnchor;
        double rawT;
        double signedPerp;

        if (anchorAtStart)
        {
            projFromAnchor = (dxStart * ux) + (dyStart * uy);
            rawT = projFromAnchor / length;
            signedPerp = (ux * dyStart) - (uy * dxStart);
        }
        else
        {
            projFromAnchor = (dxEnd * ux) + (dyEnd * uy);
            rawT = 1.0 + (projFromAnchor / length);
            signedPerp = (ux * dyEnd) - (uy * dxEnd);
        }

        if (!double.IsFinite(projFromAnchor) || !double.IsFinite(rawT) || !double.IsFinite(signedPerp))
        {
            return Fail("[DegenerateGeometry] Orthogonal projection produced non-finite values.", out error);
        }

        signedPerp = NormalizeZero(signedPerp);
        var isSegmentModel = distanceModel == MeasureDistanceLineModel.Segment;

        double effectiveT;
        double footX;
        double footY;
        double deltaX;
        double deltaY;
        double distance;

        if (isSegmentModel && rawT <= 0.0)
        {
            effectiveT = 0.0;
            footX = line.StartX;
            footY = line.StartY;
            deltaX = -dxStart;
            deltaY = -dyStart;
            distance = distToStart;
        }
        else if (isSegmentModel && rawT >= 1.0)
        {
            effectiveT = 1.0;
            footX = line.EndX;
            footY = line.EndY;
            deltaX = -dxEnd;
            deltaY = -dyEnd;
            distance = distToEnd;
        }
        else
        {
            effectiveT = rawT;
            if (anchorAtStart)
            {
                footX = line.StartX + (projFromAnchor * ux);
                footY = line.StartY + (projFromAnchor * uy);
            }
            else
            {
                footX = line.EndX + (projFromAnchor * ux);
                footY = line.EndY + (projFromAnchor * uy);
            }

            // 在局部正交基 (u, n) 下直接求解位移向量 FootPoint - PointA，避免大坐标二次相减损失有效位
            deltaX = signedPerp * uy;
            deltaY = -signedPerp * ux;
            distance = Math.Abs(signedPerp);
        }

        distance = NormalizeZero(distance);
        deltaX = NormalizeZero(deltaX);
        deltaY = NormalizeZero(deltaY);
        var signedDistance = distance == 0.0 ? 0.0 : (signedPerp < 0.0 ? -distance : distance);

        var safePointSigma = double.IsFinite(pointSigmaPx) && pointSigmaPx > 0.0 ? pointSigmaPx : 0.0;
        var safeLineSigma = double.IsFinite(lineSigmaPx) && lineSigmaPx > 0.0 ? lineSigmaPx : 0.0;
        var uncertaintyPx = PropagateAnalyticalPointLineUncertainty(safePointSigma, safeLineSigma, effectiveT);
        var confidence = ComputeDistanceConfidence(uncertaintyPx);

        if (!double.IsFinite(footX) || !double.IsFinite(footY) ||
            !double.IsFinite(deltaX) || !double.IsFinite(deltaY) ||
            !double.IsFinite(distance) || !double.IsFinite(uncertaintyPx))
        {
            return Fail("[DegenerateGeometry] Computed PointToLine projection overflowed finite double bounds.", out error);
        }

        var footPosition = new Position(footX, footY);
        var footPt = new MeasureDistancePoint2D(footX, footY);
        result = new MeasureDistanceResult(
            Mode: MeasureDistanceMode.PointToLine,
            CanonicalMeasureType: "PointToLine",
            Value: distance,
            CanonicalUnit: "Pixel",
            Distance: distance,
            SignedDistance: signedDistance,
            DeltaX: deltaX,
            DeltaY: deltaY,
            Angle: 0.0,
            AngleDegrees: 0.0,
            AngleRadians: 0.0,
            UncertaintyPx: uncertaintyPx,
            UncertaintyDeg: 0.0,
            UncertaintyRad: 0.0,
            Confidence: confidence,
            CanonicalDistanceModel: canonicalDistanceModel,
            DistanceModel: distanceModel,
            FootPoint: footPosition,
            Intersection: NoIntersection,
            HasIntersection: false,
            IsParallel: false,
            ClosestPoint1: point.ToPosition(),
            ClosestPoint2: footPosition,
            Vertex: NoIntersection,
            StartPoint: point,
            RawEndPoint: footPt,
            ResolvedEndPoint: footPt,
            ThirdPoint: default,
            Line1: line,
            Line2: default,
            UsedPortInputs: true);
        error = string.Empty;
        return true;
    }

    public static bool TryComputeLineToLineGeometry(
        MeasureDistanceLine2D line1,
        double line1SigmaPx,
        MeasureDistanceLine2D line2,
        double line2SigmaPx,
        MeasureDistanceLineModel distanceModel,
        string canonicalDistanceModel,
        double parallelThresholdDeg,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;
        if (!IsFiniteLine(line1) || !IsFiniteLine(line2))
        {
            return Fail("[DegenerateGeometry] Line coordinates must be finite numbers.", out error);
        }

        var len1 = line1.Length;
        var len2 = line2.Length;
        var scale1 = MaxAbs4(line1.StartX, line1.StartY, line1.EndX, line1.EndY);
        var scale2 = MaxAbs4(line2.StartX, line2.StartY, line2.EndX, line2.EndY);
        var minLen1 = ComputeScaleAwareTolerance(scale1, MinDirectionalSegmentLengthPx);
        var minLen2 = ComputeScaleAwareTolerance(scale2, MinDirectionalSegmentLengthPx);

        if (!double.IsFinite(len1) || len1 <= minLen1 ||
            !double.IsFinite(len2) || len2 <= minLen2)
        {
            return Fail("[DegenerateGeometry] Input line is zero length or degenerate.", out error);
        }

        // 对称局部原点 O = 0.5 * (M1 + M2) 平移，消除 1e8+ 大坐标偏移下的交叉乘积灾难性抵消与 1e308 均值上溢
        var originX = SymmetricMidpoint(line1.MidX, line2.MidX);
        var originY = SymmetricMidpoint(line1.MidY, line2.MidY);
        if (!double.IsFinite(originX) || !double.IsFinite(originY))
        {
            return Fail("[DegenerateGeometry] Line midpoint coordinates overflowed finite double bounds.", out error);
        }

        var local1 = new MeasureDistanceLine2D(
            line1.StartX - originX,
            line1.StartY - originY,
            line1.EndX - originX,
            line1.EndY - originY);
        var local2 = new MeasureDistanceLine2D(
            line2.StartX - originX,
            line2.StartY - originY,
            line2.EndX - originX,
            line2.EndY - originY);
        if (!IsFiniteLine(local1) || !IsFiniteLine(local2))
        {
            return Fail("[DegenerateGeometry] Local centered line coordinates overflowed finite double bounds.", out error);
        }

        var angleDeg = ComputeUnorientedLineAngleDegrees(local1, len1, local2, len2);
        if (!double.IsFinite(angleDeg))
        {
            return Fail("[DegenerateGeometry] Computed line angle is non-finite.", out error);
        }

        var isParallel = angleDeg <= parallelThresholdDeg;
        double distance;
        bool hasIntersection;
        Position intersection;
        Position closest1;
        Position closest2;

        if (distanceModel == MeasureDistanceLineModel.Segment)
        {
            SolveSegmentGeometryLocal(
                local1,
                len1,
                local2,
                len2,
                originX,
                originY,
                out distance,
                out hasIntersection,
                out intersection,
                out closest1,
                out closest2);
        }
        else
        {
            if (!TrySolveInfiniteLineGeometryLocal(
                    local1,
                    len1,
                    local2,
                    len2,
                    isParallel,
                    originX,
                    originY,
                    out distance,
                    out hasIntersection,
                    out intersection,
                    out closest1,
                    out closest2,
                    out error))
            {
                return false;
            }
        }

        if (!double.IsFinite(distance) || distance < 0.0 ||
            !double.IsFinite(closest1.X) || !double.IsFinite(closest1.Y) ||
            !double.IsFinite(closest2.X) || !double.IsFinite(closest2.Y))
        {
            return Fail("[DegenerateGeometry] Computed line-line distance produced non-finite values.", out error);
        }

        var uncertaintyPx = PropagateLineLineDistanceUncertaintyLocal(
            local1,
            line1SigmaPx,
            local2,
            line2SigmaPx,
            distanceModel,
            isParallel,
            distance);
        if (!double.IsFinite(uncertaintyPx) || uncertaintyPx < 0.0)
        {
            uncertaintyPx = 0.0;
        }

        var normalizedDist = NormalizeZero(distance);
        result = new MeasureDistanceResult(
            Mode: MeasureDistanceMode.LineToLine,
            CanonicalMeasureType: "LineToLine",
            Value: normalizedDist,
            CanonicalUnit: "Pixel",
            Distance: normalizedDist,
            SignedDistance: normalizedDist,
            DeltaX: NormalizeZero(closest2.X - closest1.X),
            DeltaY: NormalizeZero(closest2.Y - closest1.Y),
            Angle: NormalizeZero(angleDeg),
            AngleDegrees: NormalizeZero(angleDeg),
            AngleRadians: NormalizeZero(angleDeg * (Math.PI / 180.0)),
            UncertaintyPx: uncertaintyPx,
            UncertaintyDeg: 0.0,
            UncertaintyRad: 0.0,
            Confidence: ComputeDistanceConfidence(uncertaintyPx),
            CanonicalDistanceModel: canonicalDistanceModel,
            DistanceModel: distanceModel,
            FootPoint: closest2,
            Intersection: hasIntersection ? intersection : NoIntersection,
            HasIntersection: hasIntersection,
            IsParallel: isParallel,
            ClosestPoint1: closest1,
            ClosestPoint2: closest2,
            Vertex: hasIntersection ? intersection : NoIntersection,
            StartPoint: new MeasureDistancePoint2D(closest1.X, closest1.Y),
            RawEndPoint: new MeasureDistancePoint2D(closest2.X, closest2.Y),
            ResolvedEndPoint: new MeasureDistancePoint2D(closest2.X, closest2.Y),
            ThirdPoint: default,
            Line1: line1,
            Line2: line2,
            UsedPortInputs: true);
        error = string.Empty;
        return true;
    }

    public static bool TryComputeThreePointAngleGeometry(
        MeasureDistancePoint2D pointA,
        double pointASigmaPx,
        MeasureDistancePoint2D vertexB,
        double vertexBSigmaPx,
        MeasureDistancePoint2D pointC,
        double pointCSigmaPx,
        MeasureDistanceAngleUnit angleUnit,
        string canonicalAngleUnit,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;
        if (!double.IsFinite(pointA.X) || !double.IsFinite(pointA.Y) ||
            !double.IsFinite(vertexB.X) || !double.IsFinite(vertexB.Y) ||
            !double.IsFinite(pointC.X) || !double.IsFinite(pointC.Y))
        {
            return Fail("[DegenerateGeometry] ThreePointAngle coordinates must be finite numbers.", out error);
        }

        // 以顶点 PointB 为局部中心原点平移两臂向量，消除 1e8+ 大坐标偏移下的减法精度损失
        var v1x = pointA.X - vertexB.X;
        var v1y = pointA.Y - vertexB.Y;
        var v2x = pointC.X - vertexB.X;
        var v2y = pointC.Y - vertexB.Y;
        var len1 = SafeHypot(v1x, v1y);
        var len2 = SafeHypot(v2x, v2y);

        var scale1 = MaxAbs4(pointA.X, pointA.Y, vertexB.X, vertexB.Y);
        var scale2 = MaxAbs4(pointC.X, pointC.Y, vertexB.X, vertexB.Y);
        var minArm1 = ComputeScaleAwareTolerance(scale1, MinDirectionalSegmentLengthPx);
        var minArm2 = ComputeScaleAwareTolerance(scale2, MinDirectionalSegmentLengthPx);

        if (!double.IsFinite(len1) || !double.IsFinite(len2) ||
            len1 <= minArm1 || len2 <= minArm2)
        {
            return Fail("[DegenerateGeometry] Angle vertex has zero-length or degenerate arm.", out error);
        }

        var u1x = v1x / len1;
        var u1y = v1y / len1;
        var u2x = v2x / len2;
        var u2y = v2y / len2;
        var cross = (u1x * u2y) - (u1y * u2x);
        var dot = (u1x * u2x) + (u1y * u2y);

        var angleRadians = NormalizeZero(Math.Atan2(Math.Abs(cross), dot));
        var angleDegrees = NormalizeZero(angleRadians * (180.0 / Math.PI));
        var primaryValue = angleUnit == MeasureDistanceAngleUnit.Radian ? angleRadians : angleDegrees;

        var safeSigmaA = double.IsFinite(pointASigmaPx) && pointASigmaPx > 0.0 ? pointASigmaPx : 0.0;
        var safeSigmaB = double.IsFinite(vertexBSigmaPx) && vertexBSigmaPx > 0.0 ? vertexBSigmaPx : 0.0;
        var safeSigmaC = double.IsFinite(pointCSigmaPx) && pointCSigmaPx > 0.0 ? pointCSigmaPx : 0.0;

        var firstArmSigma = SafeHypot(safeSigmaA, safeSigmaB);
        var secondArmSigma = SafeHypot(safeSigmaC, safeSigmaB);
        var uncertaintyRad = SafeHypot(firstArmSigma / len1, secondArmSigma / len2);
        var uncertaintyDeg = uncertaintyRad * (180.0 / Math.PI);
        var averageInputSigmaPx = (safeSigmaA + safeSigmaB + safeSigmaC) / 3.0;
        var confidence = ComputeAngleConfidence(uncertaintyDeg);

        if (!double.IsFinite(primaryValue) || !double.IsFinite(uncertaintyDeg) || !double.IsFinite(uncertaintyRad))
        {
            return Fail("[DegenerateGeometry] Computed ThreePointAngle geometry produced non-finite values.", out error);
        }

        var vertexPos = vertexB.ToPosition();
        result = new MeasureDistanceResult(
            Mode: MeasureDistanceMode.ThreePointAngle,
            CanonicalMeasureType: "ThreePointAngle",
            Value: primaryValue,
            CanonicalUnit: canonicalAngleUnit,
            Distance: 0.0,
            SignedDistance: 0.0,
            DeltaX: 0.0,
            DeltaY: 0.0,
            Angle: primaryValue,
            AngleDegrees: angleDegrees,
            AngleRadians: angleRadians,
            UncertaintyPx: averageInputSigmaPx,
            UncertaintyDeg: uncertaintyDeg,
            UncertaintyRad: uncertaintyRad,
            Confidence: confidence,
            CanonicalDistanceModel: DefaultDistanceModel,
            DistanceModel: MeasureDistanceLineModel.Segment,
            FootPoint: vertexPos,
            Intersection: vertexPos,
            HasIntersection: true,
            IsParallel: false,
            ClosestPoint1: pointA.ToPosition(),
            ClosestPoint2: pointC.ToPosition(),
            Vertex: vertexPos,
            StartPoint: pointA,
            RawEndPoint: vertexB,
            ResolvedEndPoint: vertexB,
            ThirdPoint: pointC,
            Line1: default,
            Line2: default,
            UsedPortInputs: true);
        error = string.Empty;
        return true;
    }

    public static double PropagateAnalyticalPointLineUncertainty(
        double pointSigmaPx,
        double lineSigmaPx,
        double effectiveProjectionFactor)
    {
        if (!double.IsFinite(pointSigmaPx) || pointSigmaPx < 0.0 ||
            !double.IsFinite(lineSigmaPx) || lineSigmaPx < 0.0 ||
            !double.IsFinite(effectiveProjectionFactor))
        {
            return double.NaN;
        }

        var lineStartComponent = (1.0 - effectiveProjectionFactor) * lineSigmaPx;
        var lineEndComponent = effectiveProjectionFactor * lineSigmaPx;
        var lineCombinedSigma = SafeHypot(lineStartComponent, lineEndComponent);
        return SafeHypot(pointSigmaPx, lineCombinedSigma);
    }

    public static double ComputeUnorientedLineAngleDegrees(
        MeasureDistanceLine2D first,
        double len1,
        MeasureDistanceLine2D second,
        double len2)
    {
        var u1x = first.DeltaX / len1;
        var u1y = first.DeltaY / len1;
        var u2x = second.DeltaX / len2;
        var u2y = second.DeltaY / len2;
        var cross = Math.Abs((u1x * u2y) - (u1y * u2x));
        var dot = Math.Abs((u1x * u2x) + (u1y * u2y));
        return Math.Atan2(cross, dot) * (180.0 / Math.PI);
    }

    public static double ComputeSymmetricInfiniteParallelDistance(
        MeasureDistanceLine2D first,
        MeasureDistanceLine2D second)
    {
        var len1 = first.Length;
        var len2 = second.Length;
        if (!double.IsFinite(len1) || len1 <= MinDirectionalSegmentLengthPx * 0.1 ||
            !double.IsFinite(len2) || len2 <= MinDirectionalSegmentLengthPx * 0.1)
        {
            return double.NaN;
        }

        var dMidX = second.MidX - first.MidX;
        var dMidY = second.MidY - first.MidY;
        var u1x = first.DeltaX / len1;
        var u1y = first.DeltaY / len1;
        var u2x = second.DeltaX / len2;
        var u2y = second.DeltaY / len2;

        var distMid1ToLine2 = Math.Abs((-dMidX * -u2y) + (-dMidY * u2x));
        var distMid2ToLine1 = Math.Abs((dMidX * -u1y) + (dMidY * u1x));
        return 0.5 * (distMid1ToLine2 + distMid2ToLine1);
    }

    public static double ComputeDistanceConfidence(double uncertaintyPx) =>
        double.IsFinite(uncertaintyPx) && uncertaintyPx >= 0.0
            ? Math.Clamp(1.0 / (1.0 + uncertaintyPx), 0.0, 1.0)
            : 0.0;

    public static double ComputeAngleConfidence(double uncertaintyDeg) =>
        double.IsFinite(uncertaintyDeg) && uncertaintyDeg >= 0.0
            ? Math.Clamp(1.0 / (1.0 + (uncertaintyDeg * 4.0)), 0.0, 1.0)
            : 0.0;

    public static MeasureDistanceViewportEnvelope CreateSafeViewport(
        int imageWidth,
        int imageHeight,
        double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return new MeasureDistanceViewportEnvelope(0.0, 0.0, 0.0, 0.0);
        }

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return new MeasureDistanceViewportEnvelope(minX, minY, maxX, maxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        MeasureDistanceViewportEnvelope viewport,
        out MeasureDistanceClippedSegment clipped)
    {
        clipped = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            return false;
        }

        var minX = Math.Clamp(Math.Min(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp(Math.Max(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(Math.Min(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp(Math.Max(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);

        var dx = x1 - x0;
        var dy = y1 - y0;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return false;
        }

        var t0 = 0.0;
        var t1 = 1.0;
        if (!LiangBarskyClipTest(-dx, x0 - minX, ref t0, ref t1) ||
            !LiangBarskyClipTest(dx, maxX - x0, ref t0, ref t1) ||
            !LiangBarskyClipTest(-dy, y0 - minY, ref t0, ref t1) ||
            !LiangBarskyClipTest(dy, maxY - y0, ref t0, ref t1))
        {
            return false;
        }

        var cx0 = Math.Clamp(x0 + (t0 * dx), minX, maxX);
        var cy0 = Math.Clamp(y0 + (t0 * dy), minY, maxY);
        var cx1 = Math.Clamp(x0 + (t1 * dx), minX, maxX);
        var cy1 = Math.Clamp(y0 + (t1 * dy), minY, maxY);

        clipped = new MeasureDistanceClippedSegment(
            ClampToSafeFixedPointInt(cx0),
            ClampToSafeFixedPointInt(cy0),
            ClampToSafeFixedPointInt(cx1),
            ClampToSafeFixedPointInt(cy1),
            cx0,
            cy0,
            cx1,
            cy1);
        return true;
    }

    public static int ClampToSafeFixedPointInt(double coordinate) =>
        double.IsFinite(coordinate)
            ? (int)Math.Clamp(Math.Round(coordinate), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit)
            : 0;

    public static MeasureDistanceOverlayPlan BuildOverlayPlan(
        in MeasureDistanceResult result,
        int imageWidth,
        int imageHeight)
    {
        var viewport = CreateSafeViewport(imageWidth, imageHeight, DefaultViewportMarginPx);
        var segments = new List<MeasureDistanceOverlaySegmentItem>(12);
        var circles = new List<MeasureDistanceOverlayCircleItem>(4);
        var arcPolyline = new List<MeasureDistanceSafePixelPoint>();
        string labelText;
        double preferredLabelX;
        double preferredLabelY;

        switch (result.Mode)
        {
            case MeasureDistanceMode.PointToPoint:
            case MeasureDistanceMode.Horizontal:
            case MeasureDistanceMode.Vertical:
            {
                var p1 = result.StartPoint;
                var p2 = result.ResolvedEndPoint;
                if (TryClipSegmentLiangBarsky(p1.X, p1.Y, p2.X, p2.Y, viewport, out var bridge))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        bridge.StartX, bridge.StartY, bridge.EndX, bridge.EndY,
                        MeasureDistanceOverlayRole.MeasurementBridge, 2));
                }

                if (viewport.Contains(p1.X, p1.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(p1.X), ClampToSafeFixedPointInt(p1.Y),
                        5, MeasureDistanceOverlayRole.PrimaryEndpointMarker));
                }

                if (viewport.Contains(p2.X, p2.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(p2.X), ClampToSafeFixedPointInt(p2.Y),
                        5, MeasureDistanceOverlayRole.SecondaryEndpointMarker));
                }

                preferredLabelX = ((p1.X + p2.X) * 0.5) + 6.0;
                preferredLabelY = ((p1.Y + p2.Y) * 0.5) - 6.0;
                labelText = string.Create(CultureInfo.InvariantCulture, $"{result.Distance:F2}px");
                break;
            }

            case MeasureDistanceMode.PointToLine:
            {
                var line = result.Line1;
                var pt = result.StartPoint;
                var foot = result.FootPoint;

                if (TryClipSegmentLiangBarsky(line.StartX, line.StartY, line.EndX, line.EndY, viewport, out var refSeg))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        refSeg.StartX, refSeg.StartY, refSeg.EndX, refSeg.EndY,
                        MeasureDistanceOverlayRole.ReferenceLine1, 2));
                }

                AppendDashedExtensionIfOutsideSegment(line, foot, viewport, segments);

                if (result.Distance > BaseExactGeometryTolerancePx &&
                    TryClipSegmentLiangBarsky(pt.X, pt.Y, foot.X, foot.Y, viewport, out var connector))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        connector.StartX, connector.StartY, connector.EndX, connector.EndY,
                        MeasureDistanceOverlayRole.MeasurementBridge, 2));
                }

                if (viewport.Contains(pt.X, pt.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(pt.X), ClampToSafeFixedPointInt(pt.Y),
                        5, MeasureDistanceOverlayRole.PrimaryEndpointMarker));
                }

                if (viewport.Contains(foot.X, foot.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(foot.X), ClampToSafeFixedPointInt(foot.Y),
                        4, MeasureDistanceOverlayRole.SecondaryEndpointMarker));
                }

                preferredLabelX = ((pt.X + foot.X) * 0.5) + 6.0;
                preferredLabelY = ((pt.Y + foot.Y) * 0.5) - 6.0;
                labelText = string.Create(CultureInfo.InvariantCulture, $"Dist: {result.Distance:F2}px");
                break;
            }

            case MeasureDistanceMode.LineToLine:
            {
                var l1 = result.Line1;
                var l2 = result.Line2;

                if (TryClipSegmentLiangBarsky(l1.StartX, l1.StartY, l1.EndX, l1.EndY, viewport, out var seg1))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        seg1.StartX, seg1.StartY, seg1.EndX, seg1.EndY,
                        MeasureDistanceOverlayRole.ReferenceLine1, 2));
                }

                if (TryClipSegmentLiangBarsky(l2.StartX, l2.StartY, l2.EndX, l2.EndY, viewport, out var seg2))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        seg2.StartX, seg2.StartY, seg2.EndX, seg2.EndY,
                        MeasureDistanceOverlayRole.ReferenceLine2, 2));
                }

                if (result.Distance > BaseExactGeometryTolerancePx &&
                    TryClipSegmentLiangBarsky(
                        result.ClosestPoint1.X, result.ClosestPoint1.Y,
                        result.ClosestPoint2.X, result.ClosestPoint2.Y,
                        viewport, out var bridge))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        bridge.StartX, bridge.StartY, bridge.EndX, bridge.EndY,
                        MeasureDistanceOverlayRole.MeasurementBridge, 2));
                }

                if (viewport.Contains(result.ClosestPoint1.X, result.ClosestPoint1.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(result.ClosestPoint1.X),
                        ClampToSafeFixedPointInt(result.ClosestPoint1.Y),
                        4, MeasureDistanceOverlayRole.PrimaryEndpointMarker));
                }

                if (result.Distance > BaseExactGeometryTolerancePx &&
                    viewport.Contains(result.ClosestPoint2.X, result.ClosestPoint2.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(result.ClosestPoint2.X),
                        ClampToSafeFixedPointInt(result.ClosestPoint2.Y),
                        4, MeasureDistanceOverlayRole.SecondaryEndpointMarker));
                }

                if (result.HasIntersection &&
                    double.IsFinite(result.Intersection.X) &&
                    double.IsFinite(result.Intersection.Y))
                {
                    AppendDashedExtensionIfOutsideSegment(l1, result.Intersection, viewport, segments);
                    AppendDashedExtensionIfOutsideSegment(l2, result.Intersection, viewport, segments);

                    if (viewport.Contains(result.Intersection.X, result.Intersection.Y))
                    {
                        circles.Add(new MeasureDistanceOverlayCircleItem(
                            ClampToSafeFixedPointInt(result.Intersection.X),
                            ClampToSafeFixedPointInt(result.Intersection.Y),
                            5, MeasureDistanceOverlayRole.IntersectionOrVertexMarker));
                    }
                }

                preferredLabelX = ((result.ClosestPoint1.X + result.ClosestPoint2.X) * 0.5) + 6.0;
                preferredLabelY = ((result.ClosestPoint1.Y + result.ClosestPoint2.Y) * 0.5) - 6.0;
                labelText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Dist: {result.Distance:F2}px | Angle: {result.AngleDegrees:F2}deg");
                break;
            }

            case MeasureDistanceMode.ThreePointAngle:
            default:
            {
                var pA = result.StartPoint;
                var vB = result.ResolvedEndPoint;
                var pC = result.ThirdPoint;

                if (TryClipSegmentLiangBarsky(pA.X, pA.Y, vB.X, vB.Y, viewport, out var arm1))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        arm1.StartX, arm1.StartY, arm1.EndX, arm1.EndY,
                        MeasureDistanceOverlayRole.ReferenceLine1, 2));
                }

                if (TryClipSegmentLiangBarsky(vB.X, vB.Y, pC.X, pC.Y, viewport, out var arm2))
                {
                    segments.Add(new MeasureDistanceOverlaySegmentItem(
                        arm2.StartX, arm2.StartY, arm2.EndX, arm2.EndY,
                        MeasureDistanceOverlayRole.ReferenceLine1, 2));
                }

                if (viewport.Contains(pA.X, pA.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(pA.X), ClampToSafeFixedPointInt(pA.Y),
                        5, MeasureDistanceOverlayRole.PrimaryEndpointMarker));
                }

                if (viewport.Contains(vB.X, vB.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(vB.X), ClampToSafeFixedPointInt(vB.Y),
                        5, MeasureDistanceOverlayRole.IntersectionOrVertexMarker));
                    BuildThreePointInteriorArcPolyline(pA, vB, pC, viewport, arcPolyline);
                }

                if (viewport.Contains(pC.X, pC.Y))
                {
                    circles.Add(new MeasureDistanceOverlayCircleItem(
                        ClampToSafeFixedPointInt(pC.X), ClampToSafeFixedPointInt(pC.Y),
                        5, MeasureDistanceOverlayRole.TertiaryEndpointMarker));
                }

                preferredLabelX = vB.X + 8.0;
                preferredLabelY = vB.Y - 8.0;
                labelText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Angle: {result.Angle:F2} {result.CanonicalUnit}");
                break;
            }
        }

        var labelAnchor = ResolveSafeLabelAnchor(
            preferredLabelX,
            preferredLabelY,
            segments,
            imageWidth,
            imageHeight,
            viewport);

        return new MeasureDistanceOverlayPlan(segments, circles, arcPolyline, labelAnchor, labelText);
    }

    public static bool TryParseMeasureMode(
        string? raw,
        out MeasureDistanceMode mode,
        out string canonical)
    {
        mode = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("PointToPoint", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("PointToPoint|点到点", StringComparison.OrdinalIgnoreCase))
        {
            mode = MeasureDistanceMode.PointToPoint;
            canonical = "PointToPoint";
            return true;
        }

        if (trimmed.Equals("Horizontal", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Horizontal|水平距离", StringComparison.OrdinalIgnoreCase))
        {
            mode = MeasureDistanceMode.Horizontal;
            canonical = "Horizontal";
            return true;
        }

        if (trimmed.Equals("Vertical", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Vertical|垂直距离", StringComparison.OrdinalIgnoreCase))
        {
            mode = MeasureDistanceMode.Vertical;
            canonical = "Vertical";
            return true;
        }

        if (trimmed.Equals("PointToLine", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("PointToLine|点到线", StringComparison.OrdinalIgnoreCase))
        {
            mode = MeasureDistanceMode.PointToLine;
            canonical = "PointToLine";
            return true;
        }

        if (trimmed.Equals("LineToLine", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("LineToLine|线到线", StringComparison.OrdinalIgnoreCase))
        {
            mode = MeasureDistanceMode.LineToLine;
            canonical = "LineToLine";
            return true;
        }

        if (trimmed.Equals("ThreePointAngle", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("ThreePointAngle|三点角度", StringComparison.OrdinalIgnoreCase))
        {
            mode = MeasureDistanceMode.ThreePointAngle;
            canonical = "ThreePointAngle";
            return true;
        }

        return false;
    }

    public static bool TryParseDistanceModel(
        string? raw,
        out MeasureDistanceLineModel model,
        out string canonical)
    {
        model = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("Segment", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Segment|线段", StringComparison.OrdinalIgnoreCase))
        {
            model = MeasureDistanceLineModel.Segment;
            canonical = "Segment";
            return true;
        }

        if (trimmed.Equals("InfiniteLine", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("InfiniteLine|无限直线", StringComparison.OrdinalIgnoreCase))
        {
            model = MeasureDistanceLineModel.InfiniteLine;
            canonical = "InfiniteLine";
            return true;
        }

        return false;
    }

    public static bool TryParseAngleUnit(
        string? raw,
        out MeasureDistanceAngleUnit unit,
        out string canonical)
    {
        unit = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Equals("Degree", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Degree|度", StringComparison.OrdinalIgnoreCase))
        {
            unit = MeasureDistanceAngleUnit.Degree;
            canonical = "Degree";
            return true;
        }

        if (trimmed.Equals("Radian", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Radian|弧度", StringComparison.OrdinalIgnoreCase))
        {
            unit = MeasureDistanceAngleUnit.Radian;
            canonical = "Radian";
            return true;
        }

        return false;
    }

    public static bool TryParsePointStrict(
        object? raw,
        string portName,
        bool useAnglePointSigmaPolicy,
        out MeasureDistancePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{portName}' is missing or null.", out error);
        }

        switch (raw)
        {
            case bool:
                return Fail($"Input '{portName}' cannot be a boolean value.", out error);

            case Position pos:
                if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new MeasureDistancePoint2D(pos.X, pos.Y);
                sigmaPx = useAnglePointSigmaPolicy ? 0.05 : EstimatePointSigma(point);
                return true;

            case Point2d pt2d:
                if (!double.IsFinite(pt2d.X) || !double.IsFinite(pt2d.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new MeasureDistancePoint2D(pt2d.X, pt2d.Y);
                sigmaPx = useAnglePointSigmaPolicy ? 0.05 : EstimatePointSigma(point);
                return true;

            case Point2f pt2f:
                if (!float.IsFinite(pt2f.X) || !float.IsFinite(pt2f.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new MeasureDistancePoint2D(pt2f.X, pt2f.Y);
                sigmaPx = useAnglePointSigmaPolicy ? 0.08 : EstimatePointSigma(point);
                return true;

            case Vector2 vec2:
                if (!float.IsFinite(vec2.X) || !float.IsFinite(vec2.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new MeasureDistancePoint2D(vec2.X, vec2.Y);
                sigmaPx = useAnglePointSigmaPolicy ? 0.08 : EstimatePointSigma(point);
                return true;

            case Point ptInt:
                point = new MeasureDistancePoint2D(ptInt.X, ptInt.Y);
                sigmaPx = 0.5;
                return true;

            case ValueTuple<double, double> vtDouble:
                return ApplyAnglePointSigmaPolicy(ValidateParsedPoint(vtDouble.Item1, vtDouble.Item2, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.05, ref sigmaPx);

            case ValueTuple<float, float> vtFloat:
                return ApplyAnglePointSigmaPolicy(ValidateParsedPoint(vtFloat.Item1, vtFloat.Item2, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.08, ref sigmaPx);

            case ValueTuple<int, int> vtInt:
                point = new MeasureDistancePoint2D(vtInt.Item1, vtInt.Item2);
                sigmaPx = 0.5;
                return true;

            case ValueTuple<long, long> vtLong:
                point = new MeasureDistancePoint2D(vtLong.Item1, vtLong.Item2);
                sigmaPx = 0.5;
                return true;

            case ValueTuple<decimal, decimal> vtDec:
                return ApplyAnglePointSigmaPolicy(ValidateParsedPoint((double)vtDec.Item1, (double)vtDec.Item2, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.05, ref sigmaPx);

            case Tuple<double, double> tupDouble:
                return ApplyAnglePointSigmaPolicy(ValidateParsedPoint(tupDouble.Item1, tupDouble.Item2, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.05, ref sigmaPx);

            case Tuple<float, float> tupFloat:
                return ApplyAnglePointSigmaPolicy(ValidateParsedPoint(tupFloat.Item1, tupFloat.Item2, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.08, ref sigmaPx);

            case Tuple<int, int> tupInt:
                point = new MeasureDistancePoint2D(tupInt.Item1, tupInt.Item2);
                sigmaPx = 0.5;
                return true;

            case Tuple<long, long> tupLong:
                point = new MeasureDistancePoint2D(tupLong.Item1, tupLong.Item2);
                sigmaPx = 0.5;
                return true;

            case JsonElement jsonElement:
            {
                var parsed = jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParsePointJsonObject(jsonElement, portName, out point, out sigmaPx, out error),
                    JsonValueKind.Array => TryParsePointJsonArray(jsonElement, portName, out point, out sigmaPx, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), portName, out point, out sigmaPx, out error),
                    _ => Fail($"Input '{portName}' has an unsupported JSON point payload ({jsonElement.ValueKind}).", out error)
                };
                return ApplyAnglePointSigmaPolicy(parsed, useAnglePointSigmaPolicy, 0.05, ref sigmaPx);
            }

            case string text:
                return ApplyAnglePointSigmaPolicy(TryParsePointString(text, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.05, ref sigmaPx);
        }

        if (TryExtractNormalizedMap(raw!, portName, out var map, out var mapError))
        {
            return ApplyAnglePointSigmaPolicy(TryParsePointMap(map, portName, out point, out sigmaPx, out error), useAnglePointSigmaPolicy, 0.05, ref sigmaPx);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        if (raw is IEnumerable enumerable)
        {
            var items = new List<object?>(3);
            foreach (var item in enumerable)
            {
                items.Add(item);
                if (items.Count > 2)
                {
                    return Fail($"Input '{portName}' coordinate sequence must contain exactly 2 elements.", out error);
                }
            }

            if (items.Count != 2)
            {
                return Fail($"Input '{portName}' coordinate sequence must contain exactly 2 elements.", out error);
            }

            if (IsNullPayload(items[0]) || IsNullPayload(items[1]))
            {
                return Fail($"Input '{portName}' coordinate sequence contains null elements.", out error);
            }

            var okX = TryParseCoordinateComponent(items[0]!, out var sx, out var nfX);
            var okY = TryParseCoordinateComponent(items[1]!, out var sy, out var nfY);
            if (!okX || !okY)
            {
                return Fail(
                    nfX || nfY
                        ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                        : $"Input '{portName}' coordinate sequence contains non-numeric values.",
                    out error);
            }

            point = new MeasureDistancePoint2D(sx, sy);
            sigmaPx = useAnglePointSigmaPolicy ? 0.05 : EstimatePointSigma(point);
            return true;
        }

        return Fail($"Input '{portName}' is not a valid 2D point.", out error);
    }

    private static bool ApplyAnglePointSigmaPolicy(bool parsed, bool useAnglePointSigmaPolicy, double angleSigmaPx, ref double sigmaPx)
    {
        if (parsed && useAnglePointSigmaPolicy)
        {
            sigmaPx = angleSigmaPx;
        }

        return parsed;
    }

    public static bool TryParseLineStrict(
        object? raw,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{portName}' is missing or null.", out error);
        }

        switch (raw)
        {
            case bool:
                return Fail($"Input '{portName}' cannot be a boolean value.", out error);

            case LineData ld:
                if (!float.IsFinite(ld.StartX) || !float.IsFinite(ld.StartY) ||
                    !float.IsFinite(ld.EndX) || !float.IsFinite(ld.EndY))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                line = new MeasureDistanceLine2D(ld.StartX, ld.StartY, ld.EndX, ld.EndY);
                sigmaPx = EstimateLineSigma(line);
                return true;

            case LineSegmentPoint segPt:
                line = new MeasureDistanceLine2D(segPt.P1.X, segPt.P1.Y, segPt.P2.X, segPt.P2.Y);
                sigmaPx = 0.5;
                return true;

            case ValueTuple<Position, Position> vtPos:
                return TryBuildLineFromEndpointObjects(vtPos.Item1, vtPos.Item2, portName, out line, out sigmaPx, out error);

            case ValueTuple<Point2d, Point2d> vtPt2d:
                return TryBuildLineFromEndpointObjects(vtPt2d.Item1, vtPt2d.Item2, portName, out line, out sigmaPx, out error);

            case ValueTuple<Point2f, Point2f> vtPt2f:
                return TryBuildLineFromEndpointObjects(vtPt2f.Item1, vtPt2f.Item2, portName, out line, out sigmaPx, out error);

            case ValueTuple<Point, Point> vtPtInt:
                line = new MeasureDistanceLine2D(vtPtInt.Item1.X, vtPtInt.Item1.Y, vtPtInt.Item2.X, vtPtInt.Item2.Y);
                sigmaPx = 0.5;
                return true;

            case ValueTuple<double, double, double, double> vt4d:
                return ValidateParsedLine(vt4d.Item1, vt4d.Item2, vt4d.Item3, vt4d.Item4, portName, out line, out sigmaPx, out error);

            case ValueTuple<float, float, float, float> vt4f:
                return ValidateParsedLine(vt4f.Item1, vt4f.Item2, vt4f.Item3, vt4f.Item4, portName, out line, out sigmaPx, out error);

            case ValueTuple<int, int, int, int> vt4i:
                line = new MeasureDistanceLine2D(vt4i.Item1, vt4i.Item2, vt4i.Item3, vt4i.Item4);
                sigmaPx = 0.5;
                return true;

            case Tuple<Position, Position> tupPos:
                return TryBuildLineFromEndpointObjects(tupPos.Item1, tupPos.Item2, portName, out line, out sigmaPx, out error);

            case Tuple<Point2d, Point2d> tupPt2d:
                return TryBuildLineFromEndpointObjects(tupPt2d.Item1, tupPt2d.Item2, portName, out line, out sigmaPx, out error);

            case Tuple<double, double, double, double> tup4d:
                return ValidateParsedLine(tup4d.Item1, tup4d.Item2, tup4d.Item3, tup4d.Item4, portName, out line, out sigmaPx, out error);

            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParseLineJsonObject(jsonElement, portName, out line, out sigmaPx, out error),
                    JsonValueKind.Array => TryParseLineJsonArray(jsonElement, portName, out line, out sigmaPx, out error),
                    JsonValueKind.String => TryParseLineJsonString(jsonElement.GetString(), portName, out line, out sigmaPx, out error),
                    _ => Fail($"Input '{portName}' has an unsupported JSON line payload ({jsonElement.ValueKind}).", out error)
                };

            case string lineText:
                return TryParseLineJsonString(lineText, portName, out line, out sigmaPx, out error);
        }

        if (TryExtractNormalizedMap(raw!, portName, out var map, out var mapError))
        {
            return TryParseLineMap(map, portName, out line, out sigmaPx, out error);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        if (raw is IEnumerable enumerable)
        {
            var items = new List<object?>(5);
            foreach (var item in enumerable)
            {
                items.Add(item);
                if (items.Count > 4)
                {
                    return Fail($"Input '{portName}' sequence must contain either 2 endpoint points or 4 scalar coordinates.", out error);
                }
            }

            if (items.Count == 2 && !IsScalarCoordinateCandidate(items[0]) && !IsScalarCoordinateCandidate(items[1]))
            {
                return TryBuildLineFromEndpointObjects(items[0], items[1], portName, out line, out sigmaPx, out error);
            }

            if (items.Count == 4)
            {
                if (IsNullPayload(items[0]) || IsNullPayload(items[1]) ||
                    IsNullPayload(items[2]) || IsNullPayload(items[3]))
                {
                    return Fail($"Input '{portName}' coordinate sequence contains null elements.", out error);
                }

                var ok1 = TryParseCoordinateComponent(items[0]!, out var sx, out var nf1);
                var ok2 = TryParseCoordinateComponent(items[1]!, out var sy, out var nf2);
                var ok3 = TryParseCoordinateComponent(items[2]!, out var ex, out var nf3);
                var ok4 = TryParseCoordinateComponent(items[3]!, out var ey, out var nf4);
                if (!ok1 || !ok2 || !ok3 || !ok4)
                {
                    return Fail(
                        nf1 || nf2 || nf3 || nf4
                            ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                            : $"Input '{portName}' coordinate sequence contains invalid numeric values.",
                        out error);
                }

                line = new MeasureDistanceLine2D(sx, sy, ex, ey);
                sigmaPx = EstimateLineSigma(line);
                return true;
            }

            return Fail($"Input '{portName}' sequence must contain either 2 endpoint points or 4 scalar coordinates.", out error);
        }

        return Fail($"Input '{portName}' is not a valid line segment payload.", out error);
    }

    internal static bool TryGetOptionalInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool hasExplicitKey,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        hasExplicitKey = false;
        hasNonNullValue = false;
        value = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
        object? matchedValue = null;
        foreach (var kvp in inputs)
        {
            if (!kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchCount++;
            if (matchCount > 1)
            {
                return Fail($"Ambiguous duplicate input keys matching '{portName}'.", out error);
            }

            matchedValue = kvp.Value;
        }

        if (matchCount == 0)
        {
            return true;
        }

        hasExplicitKey = true;
        if (IsNullPayload(matchedValue))
        {
            return true;
        }

        hasNonNullValue = true;
        value = matchedValue;
        return true;
    }

    internal static double SafeHypot(double dx, double dy)
    {
        var ax = Math.Abs(dx);
        var ay = Math.Abs(dy);
        if (!double.IsFinite(ax) || !double.IsFinite(ay))
        {
            return double.NaN;
        }

        var max = Math.Max(ax, ay);
        if (max == 0.0)
        {
            return 0.0;
        }

        var rx = ax / max;
        var ry = ay / max;
        return max * Math.Sqrt((rx * rx) + (ry * ry));
    }

    private static bool TryExecutePointDistanceMode(
        in MeasureDistanceParameters parameters,
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        bool hasValidImage,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;

        if (!TryGetOptionalInputEntry(inputs, "PointA", out var hasPointAKey, out var hasPointAValue, out var rawPointA, out error) ||
            !TryGetOptionalInputEntry(inputs, "PointB", out var hasPointBKey, out var hasPointBValue, out var rawPointB, out error))
        {
            return false;
        }

        // 只要显式连入了 PointA 或 PointB 任一端口，严格走端口路径，严禁因端口空值/格式错误/部分缺失而静默回退到 X1/Y1/X2/Y2
        if (hasPointAKey || hasPointBKey)
        {
            if (!hasPointAValue || !hasPointBValue)
            {
                return Fail(
                    "Point distance measurement requires both non-null 'PointA' and 'PointB' when point ports are provided; partial or null port input cannot fall back to X1/Y1/X2/Y2 parameters.",
                    out error);
            }

            if (!TryParsePointStrict(rawPointA, "PointA", useAnglePointSigmaPolicy: false, out var portPointA, out var sigmaA, out error) ||
                !TryParsePointStrict(rawPointB, "PointB", useAnglePointSigmaPolicy: false, out var portPointB, out var sigmaB, out error))
            {
                return false;
            }

            return TryComputePointDistanceGeometry(
                portPointA,
                sigmaA,
                portPointB,
                sigmaB,
                parameters.Mode,
                parameters.CanonicalMeasureType,
                usedPortInputs: true,
                out result,
                out error);
        }

        // 未连接任何点端口时，要求提供有效输入图像以配合 X1/Y1/X2/Y2 回退像素坐标执行测量
        if (!hasValidImage)
        {
            return Fail("未提供输入图像或 PointA/PointB", out error);
        }

        if (!TryReadStrictDoubleParameter(@operator, "X1", DefaultX1, out var x1, out error) ||
            !TryReadStrictDoubleParameter(@operator, "Y1", DefaultY1, out var y1, out error) ||
            !TryReadStrictDoubleParameter(@operator, "X2", DefaultX2, out var x2, out error) ||
            !TryReadStrictDoubleParameter(@operator, "Y2", DefaultY2, out var y2, out error))
        {
            return false;
        }

        var fallbackA = new MeasureDistancePoint2D(x1, y1);
        var fallbackB = new MeasureDistancePoint2D(x2, y2);
        return TryComputePointDistanceGeometry(
            fallbackA,
            EstimatePointSigma(fallbackA),
            fallbackB,
            EstimatePointSigma(fallbackB),
            parameters.Mode,
            parameters.CanonicalMeasureType,
            usedPortInputs: false,
            out result,
            out error);
    }

    private static bool TryExecutePointToLineMode(
        in MeasureDistanceParameters parameters,
        IReadOnlyDictionary<string, object>? inputs,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;

        if (!TryGetOptionalInputEntry(inputs, "PointA", out _, out var hasPointA, out var rawPointA, out error) ||
            !TryGetOptionalInputEntry(inputs, "Line1", out _, out var hasLine1, out var rawLine1, out error))
        {
            return false;
        }

        if (!hasPointA)
        {
            return Fail("PointToLine requires PointA.", out error);
        }

        if (!TryParsePointStrict(rawPointA, "PointA", useAnglePointSigmaPolicy: false, out var pointA, out var pointASigma, out error))
        {
            return false;
        }

        if (!hasLine1)
        {
            return Fail("PointToLine requires Line1.", out error);
        }

        if (!TryParseLineStrict(rawLine1, "Line1", out var line1, out var line1Sigma, out error))
        {
            return false;
        }

        return TryComputePointToLineGeometry(
            pointA,
            pointASigma,
            line1,
            line1Sigma,
            parameters.DistanceModel,
            parameters.CanonicalDistanceModel,
            out result,
            out error);
    }

    private static bool TryExecuteLineToLineMode(
        in MeasureDistanceParameters parameters,
        IReadOnlyDictionary<string, object>? inputs,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;

        if (!TryGetOptionalInputEntry(inputs, "Line1", out _, out var hasLine1, out var rawLine1, out error) ||
            !TryGetOptionalInputEntry(inputs, "Line2", out _, out var hasLine2, out var rawLine2, out error))
        {
            return false;
        }

        if (!hasLine1 || !hasLine2)
        {
            return Fail("LineToLine requires Line1 and Line2.", out error);
        }

        if (!TryParseLineStrict(rawLine1, "Line1", out var line1, out var line1Sigma, out error) ||
            !TryParseLineStrict(rawLine2, "Line2", out var line2, out var line2Sigma, out error))
        {
            return false;
        }

        return TryComputeLineToLineGeometry(
            line1,
            line1Sigma,
            line2,
            line2Sigma,
            parameters.DistanceModel,
            parameters.CanonicalDistanceModel,
            parameters.ParallelThresholdDeg,
            out result,
            out error);
    }

    private static bool TryExecuteThreePointAngleMode(
        in MeasureDistanceParameters parameters,
        IReadOnlyDictionary<string, object>? inputs,
        out MeasureDistanceResult result,
        out string error)
    {
        result = default;

        if (!TryGetOptionalInputEntry(inputs, "PointA", out _, out var hasPointA, out var rawPointA, out error) ||
            !TryGetOptionalInputEntry(inputs, "PointB", out _, out var hasPointB, out var rawPointB, out error) ||
            !TryGetOptionalInputEntry(inputs, "PointC", out _, out var hasPointC, out var rawPointC, out error))
        {
            return false;
        }

        if (!hasPointA || !hasPointB || !hasPointC)
        {
            return Fail("ThreePointAngle requires PointA, PointB and PointC.", out error);
        }

        if (!TryParsePointStrict(rawPointA, "PointA", useAnglePointSigmaPolicy: true, out var pointA, out var sigmaA, out error) ||
            !TryParsePointStrict(rawPointB, "PointB", useAnglePointSigmaPolicy: true, out var vertexB, out var sigmaB, out error) ||
            !TryParsePointStrict(rawPointC, "PointC", useAnglePointSigmaPolicy: true, out var pointC, out var sigmaC, out error))
        {
            return false;
        }

        return TryComputeThreePointAngleGeometry(
            pointA,
            sigmaA,
            vertexB,
            sigmaB,
            pointC,
            sigmaC,
            parameters.AngleUnit,
            parameters.CanonicalAngleUnit,
            out result,
            out error);
    }

    private static void SolveSegmentGeometryLocal(
        MeasureDistanceLine2D local1,
        double len1,
        MeasureDistanceLine2D local2,
        double len2,
        double originX,
        double originY,
        out double distance,
        out bool hasIntersection,
        out Position intersection,
        out Position closest1,
        out Position closest2)
    {
        var u1x = local1.DeltaX / len1;
        var u1y = local1.DeltaY / len1;
        var u2x = local2.DeltaX / len2;
        var u2y = local2.DeltaY / len2;

        var maxLocalCoord = Math.Max(
            MaxAbs4(local1.StartX, local1.StartY, local1.EndX, local1.EndY),
            MaxAbs4(local2.StartX, local2.StartY, local2.EndX, local2.EndY));
        var globalCoordScale = Math.Max(1.0, maxLocalCoord + Math.Max(Math.Abs(originX), Math.Abs(originY)));
        var numericalTol = ComputeScaleAwareTolerance(globalCoordScale, BaseExactGeometryTolerancePx);

        var unitCross = (u1x * u2y) - (u1y * u2x);
        if (Math.Abs(unitCross) >= ParallelSinThreshold)
        {
            var dMidX = local2.MidX - local1.MidX;
            var dMidY = local2.MidY - local1.MidY;
            var prelimS1 = ((dMidX * u2y) - (dMidY * u2x)) / unitCross;
            var prelimS2 = ((dMidX * u1y) - (dMidY * u1x)) / unitCross;

            if (double.IsFinite(prelimS1) && double.IsFinite(prelimS2))
            {
                var useStart1 = prelimS1 <= 0.0;
                var useStart2 = prelimS2 <= 0.0;
                var anchor1X = useStart1 ? local1.StartX : local1.EndX;
                var anchor1Y = useStart1 ? local1.StartY : local1.EndY;
                var anchor2X = useStart2 ? local2.StartX : local2.EndX;
                var anchor2Y = useStart2 ? local2.StartY : local2.EndY;

                var deltaX = anchor2X - anchor1X;
                var deltaY = anchor2Y - anchor1Y;
                var a1 = ((deltaX * u2y) - (deltaY * u2x)) / unitCross;
                var a2 = ((deltaX * u1y) - (deltaY * u1x)) / unitCross;

                if (double.IsFinite(a1) && double.IsFinite(a2))
                {
                    var clampedA1 = useStart1 ? Math.Clamp(a1, 0.0, len1) : Math.Clamp(a1, -len1, 0.0);
                    var clampedA2 = useStart2 ? Math.Clamp(a2, 0.0, len2) : Math.Clamp(a2, -len2, 0.0);
                    var p1x = anchor1X + (clampedA1 * u1x);
                    var p1y = anchor1Y + (clampedA1 * u1y);
                    var p2x = anchor2X + (clampedA2 * u2x);
                    var p2y = anchor2Y + (clampedA2 * u2y);

                    if (SafeHypot(p2x - p1x, p2y - p1y) <= numericalTol)
                    {
                        var ix = (0.5 * (p1x + p2x)) + originX;
                        var iy = (0.5 * (p1y + p2y)) + originY;
                        if (double.IsFinite(ix) && double.IsFinite(iy))
                        {
                            distance = 0.0;
                            hasIntersection = true;
                            intersection = new Position(ix, iy);
                            closest1 = intersection;
                            closest2 = intersection;
                            return;
                        }
                    }
                }
            }
        }

        // 共线重叠或共线端点接触检测（满足端口交换与端点翻转严格对称性）
        var alignedSign = ((u1x * u2x) + (u1y * u2y)) >= 0.0 ? 1.0 : -1.0;
        var sumTx = u1x + (alignedSign * u2x);
        var sumTy = u1y + (alignedSign * u2y);
        var sumNorm = SafeHypot(sumTx, sumTy);
        var tx = sumNorm > 1e-9 ? sumTx / sumNorm : u1x;
        var ty = sumNorm > 1e-9 ? sumTy / sumNorm : u1y;
        var nx = -ty;
        var ny = tx;

        if (Math.Abs(unitCross) < 1e-8)
        {
            var n1Start = (local1.StartX * nx) + (local1.StartY * ny);
            var n1End = (local1.EndX * nx) + (local1.EndY * ny);
            var n2Start = (local2.StartX * nx) + (local2.StartY * ny);
            var n2End = (local2.EndX * nx) + (local2.EndY * ny);
            var maxNormalSpread = Math.Max(
                Math.Max(Math.Abs(n2Start - n1Start), Math.Abs(n2End - n1End)),
                Math.Max(Math.Abs(n2Start - n1End), Math.Abs(n2End - n1Start)));

            if (maxNormalSpread <= numericalTol)
            {
                var a0 = (local1.StartX * tx) + (local1.StartY * ty);
                var a1 = (local1.EndX * tx) + (local1.EndY * ty);
                var b0 = (local2.StartX * tx) + (local2.StartY * ty);
                var b1 = (local2.EndX * tx) + (local2.EndY * ty);
                var overlapLow = Math.Max(Math.Min(a0, a1), Math.Min(b0, b1));
                var overlapHigh = Math.Min(Math.Max(a0, a1), Math.Max(b0, b1));

                if (overlapLow <= overlapHigh + numericalTol)
                {
                    var sMid = 0.5 * (overlapLow + overlapHigh);
                    var nMid = 0.25 * (n1Start + n1End + n2Start + n2End);
                    var ix = (sMid * tx) + (nMid * nx) + originX;
                    var iy = (sMid * ty) + (nMid * ny) + originY;
                    if (double.IsFinite(ix) && double.IsFinite(iy))
                    {
                        distance = 0.0;
                        hasIntersection = true;
                        intersection = new Position(ix, iy);
                        closest1 = intersection;
                        closest2 = intersection;
                        return;
                    }
                }
            }
        }

        // 不相交有限线段：评估 4 端点到对侧线段钳位投影并求并列最优凸平均
        var f1StartOn2 = ProjectPointToSegmentLocal(local1.StartX, local1.StartY, local2);
        var f1EndOn2 = ProjectPointToSegmentLocal(local1.EndX, local1.EndY, local2);
        var f2StartOn1 = ProjectPointToSegmentLocal(local2.StartX, local2.StartY, local1);
        var f2EndOn1 = ProjectPointToSegmentLocal(local2.EndX, local2.EndY, local1);

        var d1 = SafeHypot(local1.StartX - f1StartOn2.X, local1.StartY - f1StartOn2.Y);
        var d2 = SafeHypot(local1.EndX - f1EndOn2.X, local1.EndY - f1EndOn2.Y);
        var d3 = SafeHypot(f2StartOn1.X - local2.StartX, f2StartOn1.Y - local2.StartY);
        var d4 = SafeHypot(f2EndOn1.X - local2.EndX, f2EndOn1.Y - local2.EndY);

        var minDist = Math.Min(Math.Min(d1, d2), Math.Min(d3, d4));
        var tieTol = BaseExactGeometryTolerancePx * Math.Max(1.0, minDist);
        var sumP1X = 0.0;
        var sumP1Y = 0.0;
        var sumP2X = 0.0;
        var sumP2Y = 0.0;
        var optCount = 0;

        if (d1 <= minDist + tieTol)
        {
            sumP1X += local1.StartX;
            sumP1Y += local1.StartY;
            sumP2X += f1StartOn2.X;
            sumP2Y += f1StartOn2.Y;
            optCount++;
        }

        if (d2 <= minDist + tieTol)
        {
            sumP1X += local1.EndX;
            sumP1Y += local1.EndY;
            sumP2X += f1EndOn2.X;
            sumP2Y += f1EndOn2.Y;
            optCount++;
        }

        if (d3 <= minDist + tieTol)
        {
            sumP1X += f2StartOn1.X;
            sumP1Y += f2StartOn1.Y;
            sumP2X += local2.StartX;
            sumP2Y += local2.StartY;
            optCount++;
        }

        if (d4 <= minDist + tieTol)
        {
            sumP1X += f2EndOn1.X;
            sumP1Y += f2EndOn1.Y;
            sumP2X += local2.EndX;
            sumP2Y += local2.EndY;
            optCount++;
        }

        var c1x = (sumP1X / optCount) + originX;
        var c1y = (sumP1Y / optCount) + originY;
        var c2x = (sumP2X / optCount) + originX;
        var c2y = (sumP2Y / optCount) + originY;

        if (minDist <= numericalTol)
        {
            var ix = SymmetricMidpoint(c1x, c2x);
            var iy = SymmetricMidpoint(c1y, c2y);
            hasIntersection = true;
            intersection = new Position(ix, iy);
            distance = 0.0;
            closest1 = intersection;
            closest2 = intersection;
            return;
        }

        hasIntersection = false;
        intersection = NoIntersection;
        distance = minDist;
        closest1 = new Position(c1x, c1y);
        closest2 = new Position(c2x, c2y);
    }

    internal static double SymmetricMidpoint(double a, double b)
    {
        if (a == b)
        {
            return a;
        }

        return (a < 0.0) != (b < 0.0)
            ? (a + b) * 0.5
            : a + ((b - a) * 0.5);
    }

    private static bool TrySolveInfiniteLineGeometryLocal(
        MeasureDistanceLine2D local1,
        double len1,
        MeasureDistanceLine2D local2,
        double len2,
        bool isParallel,
        double originX,
        double originY,
        out double distance,
        out bool hasIntersection,
        out Position intersection,
        out Position closest1,
        out Position closest2,
        out string error)
    {
        error = string.Empty;
        var u1x = local1.DeltaX / len1;
        var u1y = local1.DeltaY / len1;
        var u2x = local2.DeltaX / len2;
        var u2y = local2.DeltaY / len2;
        var unitCross = (u1x * u2y) - (u1y * u2x);

        if (!isParallel)
        {
            if (Math.Abs(unitCross) < ParallelSinThreshold)
            {
                distance = double.NaN;
                hasIntersection = false;
                intersection = NoIntersection;
                closest1 = NoIntersection;
                closest2 = NoIntersection;
                return Fail("[DegenerateGeometry] Non-parallel InfiniteLine pair is nearly collinear without a numerically stable intersection.", out error);
            }

            var dMidX = local2.MidX - local1.MidX;
            var dMidY = local2.MidY - local1.MidY;
            var prelimS1 = ((dMidX * u2y) - (dMidY * u2x)) / unitCross;
            var prelimS2 = ((dMidX * u1y) - (dMidY * u1x)) / unitCross;

            if (!double.IsFinite(prelimS1) || !double.IsFinite(prelimS2))
            {
                distance = double.NaN;
                hasIntersection = false;
                intersection = NoIntersection;
                closest1 = NoIntersection;
                closest2 = NoIntersection;
                return Fail("[DegenerateGeometry] InfiniteLine intersection overflowed finite double bounds.", out error);
            }

            var anchor1X = prelimS1 <= 0.0 ? local1.StartX : local1.EndX;
            var anchor1Y = prelimS1 <= 0.0 ? local1.StartY : local1.EndY;
            var anchor2X = prelimS2 <= 0.0 ? local2.StartX : local2.EndX;
            var anchor2Y = prelimS2 <= 0.0 ? local2.StartY : local2.EndY;

            var deltaX = anchor2X - anchor1X;
            var deltaY = anchor2Y - anchor1Y;
            var a1 = ((deltaX * u2y) - (deltaY * u2x)) / unitCross;
            var a2 = ((deltaX * u1y) - (deltaY * u1x)) / unitCross;

            var p1x = anchor1X + (a1 * u1x);
            var p1y = anchor1Y + (a1 * u1y);
            var p2x = anchor2X + (a2 * u2x);
            var p2y = anchor2Y + (a2 * u2y);
            var ix = (0.5 * (p1x + p2x)) + originX;
            var iy = (0.5 * (p1y + p2y)) + originY;

            if (!double.IsFinite(ix) || !double.IsFinite(iy))
            {
                distance = double.NaN;
                hasIntersection = false;
                intersection = NoIntersection;
                closest1 = NoIntersection;
                closest2 = NoIntersection;
                return Fail("[DegenerateGeometry] InfiniteLine intersection overflowed finite double bounds.", out error);
            }

            distance = 0.0;
            hasIntersection = true;
            intersection = new Position(ix, iy);
            closest1 = intersection;
            closest2 = intersection;
            return true;
        }

        hasIntersection = false;
        intersection = NoIntersection;
        distance = ComputeSymmetricInfiniteParallelDistance(local1, local2);

        var foot1On2 = ProjectPointToInfiniteLineLocal(local1.MidX, local1.MidY, local2, u2x, u2y);
        var foot2On1 = ProjectPointToInfiniteLineLocal(local2.MidX, local2.MidY, local1, u1x, u1y);
        closest1 = new Position((0.5 * (local1.MidX + foot2On1.X)) + originX, (0.5 * (local1.MidY + foot2On1.Y)) + originY);
        closest2 = new Position((0.5 * (foot1On2.X + local2.MidX)) + originX, (0.5 * (foot1On2.Y + local2.MidY)) + originY);
        return true;
    }

    private static double EvaluateSegmentDistanceOnlyLocal(MeasureDistanceLine2D local1, MeasureDistanceLine2D local2)
    {
        var len1 = local1.Length;
        var len2 = local2.Length;
        if (!double.IsFinite(len1) || len1 <= MinDirectionalSegmentLengthPx * 0.1 ||
            !double.IsFinite(len2) || len2 <= MinDirectionalSegmentLengthPx * 0.1)
        {
            return double.NaN;
        }

        SolveSegmentGeometryLocal(local1, len1, local2, len2, 0.0, 0.0, out var dist, out _, out _, out _, out _);
        return dist;
    }

    private static double PropagateLineLineDistanceUncertaintyLocal(
        MeasureDistanceLine2D local1,
        double sigma1Px,
        MeasureDistanceLine2D local2,
        double sigma2Px,
        MeasureDistanceLineModel modelKind,
        bool isParallel,
        double baseDistance)
    {
        if (modelKind == MeasureDistanceLineModel.InfiniteLine && !isParallel)
        {
            return 0.0;
        }

        Span<double> coords =
        [
            local1.StartX, local1.StartY, local1.EndX, local1.EndY,
            local2.StartX, local2.StartY, local2.EndX, local2.EndY
        ];
        Span<double> sigmas =
        [
            sigma1Px, sigma1Px, sigma1Px, sigma1Px,
            sigma2Px, sigma2Px, sigma2Px, sigma2Px
        ];
        Func<MeasureDistanceLine2D, MeasureDistanceLine2D, double> evaluator =
            modelKind == MeasureDistanceLineModel.Segment
                ? EvaluateSegmentDistanceOnlyLocal
                : ComputeSymmetricInfiniteParallelDistance;

        var variance = 0.0;
        for (var i = 0; i < 8; i++)
        {
            var sigma = sigmas[i];
            if (!double.IsFinite(sigma) || sigma <= 0.0)
            {
                continue;
            }

            var original = coords[i];
            var step = Math.Max(1e-5, Math.Abs(original) * 1e-5);

            coords[i] = original + step;
            var fPlus = evaluator(
                new MeasureDistanceLine2D(coords[0], coords[1], coords[2], coords[3]),
                new MeasureDistanceLine2D(coords[4], coords[5], coords[6], coords[7]));

            coords[i] = original - step;
            var fMinus = evaluator(
                new MeasureDistanceLine2D(coords[0], coords[1], coords[2], coords[3]),
                new MeasureDistanceLine2D(coords[4], coords[5], coords[6], coords[7]));
            coords[i] = original;

            if (!double.IsFinite(fPlus) || !double.IsFinite(fMinus))
            {
                continue;
            }

            var derivative = baseDistance == 0.0 && fPlus > 0.0 && fMinus > 0.0
                ? (fPlus + fMinus) / (2.0 * step)
                : (fPlus - fMinus) / (2.0 * step);
            variance += derivative * derivative * sigma * sigma;
        }

        return Math.Sqrt(Math.Max(variance, 0.0));
    }

    private static (double X, double Y) ProjectPointToSegmentLocal(double px, double py, MeasureDistanceLine2D seg)
    {
        var len = seg.Length;
        if (len <= 0.0 || !double.IsFinite(len))
        {
            return (seg.StartX, seg.StartY);
        }

        var ux = seg.DeltaX / len;
        var uy = seg.DeltaY / len;
        var proj = Math.Clamp(((px - seg.StartX) * ux) + ((py - seg.StartY) * uy), 0.0, len);
        return (seg.StartX + (proj * ux), seg.StartY + (proj * uy));
    }

    private static (double X, double Y) ProjectPointToInfiniteLineLocal(
        double px,
        double py,
        MeasureDistanceLine2D line,
        double ux,
        double uy)
    {
        var proj = ((px - line.MidX) * ux) + ((py - line.MidY) * uy);
        return (line.MidX + (proj * ux), line.MidY + (proj * uy));
    }

    private static void AppendDashedExtensionIfOutsideSegment(
        MeasureDistanceLine2D line,
        Position targetPoint,
        MeasureDistanceViewportEnvelope viewport,
        List<MeasureDistanceOverlaySegmentItem> segments)
    {
        if (!double.IsFinite(targetPoint.X) || !double.IsFinite(targetPoint.Y))
        {
            return;
        }

        var minX = Math.Min(line.StartX, line.EndX) - 1e-6;
        var maxX = Math.Max(line.StartX, line.EndX) + 1e-6;
        var minY = Math.Min(line.StartY, line.EndY) - 1e-6;
        var maxY = Math.Max(line.StartY, line.EndY) + 1e-6;
        if (targetPoint.X >= minX && targetPoint.X <= maxX &&
            targetPoint.Y >= minY && targetPoint.Y <= maxY)
        {
            return;
        }

        var distStart = SafeHypot(targetPoint.X - line.StartX, targetPoint.Y - line.StartY);
        var distEnd = SafeHypot(targetPoint.X - line.EndX, targetPoint.Y - line.EndY);
        var anchorX = distStart <= distEnd ? line.StartX : line.EndX;
        var anchorY = distStart <= distEnd ? line.StartY : line.EndY;
        if (!TryClipSegmentLiangBarsky(anchorX, anchorY, targetPoint.X, targetPoint.Y, viewport, out var clipped))
        {
            return;
        }

        var totalLen = clipped.ClippedLength;
        if (!double.IsFinite(totalLen) || totalLen < 1.5)
        {
            return;
        }

        var dirX = (clipped.ExactEndX - clipped.ExactStartX) / totalLen;
        var dirY = (clipped.ExactEndY - clipped.ExactStartY) / totalLen;
        var stride = DashLengthPx + DashGapPx;
        var dashCount = 0;

        for (var offset = 0.0; offset < totalLen && dashCount < MaxDashCountPerExtension; offset += stride)
        {
            var dashEnd = Math.Min(totalLen, offset + DashLengthPx);
            var sx = ClampToSafeFixedPointInt(clipped.ExactStartX + (offset * dirX));
            var sy = ClampToSafeFixedPointInt(clipped.ExactStartY + (offset * dirY));
            var ex = ClampToSafeFixedPointInt(clipped.ExactStartX + (dashEnd * dirX));
            var ey = ClampToSafeFixedPointInt(clipped.ExactStartY + (dashEnd * dirY));
            if (sx != ex || sy != ey)
            {
                segments.Add(new MeasureDistanceOverlaySegmentItem(
                    sx, sy, ex, ey, MeasureDistanceOverlayRole.ExtensionGuide, 1));
            }

            dashCount++;
        }
    }

    private static void BuildThreePointInteriorArcPolyline(
        MeasureDistancePoint2D pA,
        MeasureDistancePoint2D vertexB,
        MeasureDistancePoint2D pC,
        MeasureDistanceViewportEnvelope viewport,
        List<MeasureDistanceSafePixelPoint> arcPoints)
    {
        var len1 = SafeHypot(pA.X - vertexB.X, pA.Y - vertexB.Y);
        var len2 = SafeHypot(pC.X - vertexB.X, pC.Y - vertexB.Y);
        if (len1 < 8.0 || len2 < 8.0)
        {
            return;
        }

        var r1X = (pA.X - vertexB.X) / len1;
        var r1Y = (pA.Y - vertexB.Y) / len1;
        var r2X = (pC.X - vertexB.X) / len2;
        var r2Y = (pC.Y - vertexB.Y) / len2;

        var a1 = Math.Atan2(r1Y, r1X);
        var a2 = Math.Atan2(r2Y, r2X);
        var delta = a2 - a1;
        while (delta <= -Math.PI)
        {
            delta += 2.0 * Math.PI;
        }

        while (delta > Math.PI)
        {
            delta -= 2.0 * Math.PI;
        }

        if (Math.Abs(delta) < 1e-3)
        {
            return;
        }

        var radius = Math.Min(ArcMarkerRadiusPx, Math.Min(len1, len2) * 0.35);
        for (var i = 0; i <= ArcPolylineSampleCount; i++)
        {
            var theta = a1 + (delta * i / ArcPolylineSampleCount);
            var px = vertexB.X + (radius * Math.Cos(theta));
            var py = vertexB.Y + (radius * Math.Sin(theta));
            if (!viewport.Contains(px, py))
            {
                arcPoints.Clear();
                return;
            }

            arcPoints.Add(new MeasureDistanceSafePixelPoint(
                ClampToSafeFixedPointInt(px),
                ClampToSafeFixedPointInt(py)));
        }
    }

    private static MeasureDistanceSafePixelPoint ResolveSafeLabelAnchor(
        double preferredX,
        double preferredY,
        IReadOnlyList<MeasureDistanceOverlaySegmentItem> segments,
        int imageWidth,
        int imageHeight,
        MeasureDistanceViewportEnvelope viewport)
    {
        if (double.IsFinite(preferredX) && double.IsFinite(preferredY) &&
            viewport.Contains(preferredX, preferredY))
        {
            return ClampLabelAnchor(preferredX, preferredY, imageWidth, imageHeight, viewport);
        }

        if (segments.Count > 0)
        {
            var first = segments[0];
            return ClampLabelAnchor(
                ((first.StartX + first.EndX) * 0.5) + 6.0,
                ((first.StartY + first.EndY) * 0.5) - 6.0,
                imageWidth,
                imageHeight,
                viewport);
        }

        return ClampLabelAnchor(12.0, 24.0, imageWidth, imageHeight, viewport);
    }

    private static MeasureDistanceSafePixelPoint ClampLabelAnchor(
        double rawX,
        double rawY,
        int imageWidth,
        int imageHeight,
        MeasureDistanceViewportEnvelope viewport)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return new MeasureDistanceSafePixelPoint(0, 0);
        }

        var maxImgX = Math.Max(0.0, imageWidth - 1.0);
        var minImgY = imageHeight >= 20 ? 18.0 : 0.0;
        var maxImgY = Math.Max(0.0, imageHeight - 1.0);
        var x = Math.Clamp(rawX, Math.Max(viewport.MinX, 0.0), Math.Min(viewport.MaxX, maxImgX));
        var y = Math.Clamp(rawY, Math.Max(viewport.MinY, minImgY), Math.Min(viewport.MaxY, maxImgY));
        return new MeasureDistanceSafePixelPoint(
            ClampToSafeFixedPointInt(x),
            ClampToSafeFixedPointInt(y));
    }

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-18)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (!double.IsFinite(r))
        {
            return false;
        }

        if (p < 0.0)
        {
            if (r > t1)
            {
                return false;
            }

            if (r > t0)
            {
                t0 = r;
            }
        }
        else
        {
            if (r < t0)
            {
                return false;
            }

            if (r < t1)
            {
                t1 = r;
            }
        }

        return true;
    }

    private static bool ValidateParsedPoint(
        double x,
        double y,
        string portName,
        out MeasureDistancePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
        }

        point = new MeasureDistancePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool ValidateParsedLine(
        double sx,
        double sy,
        double ex,
        double ey,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        if (!double.IsFinite(sx) || !double.IsFinite(sy) ||
            !double.IsFinite(ex) || !double.IsFinite(ey))
        {
            return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
        }

        line = new MeasureDistanceLine2D(sx, sy, ex, ey);
        sigmaPx = EstimateLineSigma(line);
        error = string.Empty;
        return true;
    }

    private static bool TryBuildLineFromEndpointObjects(
        object? firstEndpoint,
        object? secondEndpoint,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        if (!TryParsePointStrict(firstEndpoint, $"{portName}.Start", useAnglePointSigmaPolicy: false, out var p1, out var s1, out error) ||
            !TryParsePointStrict(secondEndpoint, $"{portName}.End", useAnglePointSigmaPolicy: false, out var p2, out var s2, out error))
        {
            return false;
        }

        line = new MeasureDistanceLine2D(p1.X, p1.Y, p2.X, p2.Y);
        sigmaPx = Math.Min(s1, s2);
        return true;
    }

    private static bool TryParsePointJsonObject(
        JsonElement element,
        string portName,
        out MeasureDistancePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in element.EnumerateObject())
        {
            if (!map.TryAdd(prop.Name, prop.Value))
            {
                return Fail($"Input '{portName}' JSON object contains duplicate case-insensitive key '{prop.Name}'.", out error);
            }
        }

        return TryParsePointMap(map, portName, out point, out sigmaPx, out error);
    }

    private static bool TryParsePointJsonArray(
        JsonElement element,
        string portName,
        out MeasureDistancePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (element.GetArrayLength() != 2)
        {
            return Fail($"Input '{portName}' JSON point array must contain exactly 2 coordinates.", out error);
        }

        var okX = TryParseCoordinateComponent(element[0], out var x, out var nfX);
        var okY = TryParseCoordinateComponent(element[1], out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' JSON point array contains non-numeric values.",
                out error);
        }

        point = new MeasureDistancePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(
        string? rawText,
        string portName,
        out MeasureDistancePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return Fail($"Input '{portName}' string coordinate cannot be empty.", out error);
        }

        var trimmed = rawText.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '{' && trimmed[^1] == '}')
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                    ? TryParsePointJsonObject(doc.RootElement, portName, out point, out sigmaPx, out error)
                    : Fail($"Input '{portName}' JSON point string must represent an object.", out error);
            }
            catch (JsonException)
            {
                return Fail($"Input '{portName}' contains malformed JSON point text.", out error);
            }
        }

        var body = trimmed;
        if ((body.StartsWith('(') && body.EndsWith(')')) ||
            (body.StartsWith('[') && body.EndsWith(']')))
        {
            body = body[1..^1].Trim();
        }

        if (body.IndexOfAny(['(', ')', '[', ']']) >= 0)
        {
            return Fail($"Input '{portName}' has unbalanced or nested brackets.", out error);
        }

        var parts = body.Split(',');
        if (parts.Length != 2)
        {
            return Fail($"Input '{portName}' coordinate text must contain exactly two comma-separated InvariantCulture numbers.", out error);
        }

        var okX = TryParseInvariantFiniteDoubleString(parts[0], out var x, out var nfX);
        var okY = TryParseInvariantFiniteDoubleString(parts[1], out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' coordinate text is not a valid InvariantCulture numeric pair.",
                out error);
        }

        point = new MeasureDistancePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out MeasureDistancePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (!map.TryGetValue("X", out var rawX) || !map.TryGetValue("Y", out var rawY) ||
            IsNullPayload(rawX) || IsNullPayload(rawY))
        {
            return Fail($"Input '{portName}' dictionary must contain non-null 'X' and 'Y' fields.", out error);
        }

        var okX = TryParseCoordinateComponent(rawX!, out var x, out var nfX);
        var okY = TryParseCoordinateComponent(rawY!, out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' dictionary contains invalid numeric 'X' or 'Y' values.",
                out error);
        }

        point = new MeasureDistancePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParseLineJsonObject(
        JsonElement element,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in element.EnumerateObject())
        {
            if (!map.TryAdd(prop.Name, prop.Value))
            {
                return Fail($"Input '{portName}' JSON object contains duplicate case-insensitive key '{prop.Name}'.", out error);
            }
        }

        return TryParseLineMap(map, portName, out line, out sigmaPx, out error);
    }

    private static bool TryParseLineJsonArray(
        JsonElement element,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        var len = element.GetArrayLength();
        if (len == 2 &&
            element[0].ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
            element[1].ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            return TryBuildLineFromEndpointObjects(element[0], element[1], portName, out line, out sigmaPx, out error);
        }

        if (len == 4)
        {
            var ok1 = TryParseCoordinateComponent(element[0], out var sx, out var nf1);
            var ok2 = TryParseCoordinateComponent(element[1], out var sy, out var nf2);
            var ok3 = TryParseCoordinateComponent(element[2], out var ex, out var nf3);
            var ok4 = TryParseCoordinateComponent(element[3], out var ey, out var nf4);
            if (!ok1 || !ok2 || !ok3 || !ok4)
            {
                return Fail(
                    nf1 || nf2 || nf3 || nf4
                        ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                        : $"Input '{portName}' JSON line array contains invalid numeric coordinates.",
                    out error);
            }

            line = new MeasureDistanceLine2D(sx, sy, ex, ey);
            sigmaPx = EstimateLineSigma(line);
            error = string.Empty;
            return true;
        }

        return Fail($"Input '{portName}' JSON line array must contain 2 endpoint elements or 4 scalar coordinates.", out error);
    }

    private static bool TryParseLineJsonString(
        string? rawText,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return Fail($"Input '{portName}' line string cannot be empty.", out error);
        }

        var trimmed = rawText.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) ||
            (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return doc.RootElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParseLineJsonObject(doc.RootElement, portName, out line, out sigmaPx, out error),
                    JsonValueKind.Array => TryParseLineJsonArray(doc.RootElement, portName, out line, out sigmaPx, out error),
                    _ => Fail($"Input '{portName}' JSON line string must be an object or array.", out error)
                };
            }
            catch (JsonException)
            {
                return Fail($"Input '{portName}' contains malformed JSON line text.", out error);
            }
        }

        return Fail($"Input '{portName}' string is not a valid JSON line representation.", out error);
    }

    private static bool TryParseLineMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out MeasureDistanceLine2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;

        var hasStartEndScalars = AnyKeyPresent(map, StartEndScalarKeys);
        var hasLegacyScalars = AnyKeyPresent(map, LegacyLineScalarKeys);
        var hasStartEndPts = AnyKeyPresent(map, StartEndPointKeys);
        var hasP1P2Pts = AnyKeyPresent(map, P1P2PointKeys);
        var hasPoint1Point2Pts = AnyKeyPresent(map, Point1Point2Keys);

        var matchedFamilies =
            (hasStartEndScalars ? 1 : 0) +
            (hasLegacyScalars ? 1 : 0) +
            (hasStartEndPts ? 1 : 0) +
            (hasP1P2Pts ? 1 : 0) +
            (hasPoint1Point2Pts ? 1 : 0);

        if (matchedFamilies == 0)
        {
            return Fail($"Input '{portName}' dictionary does not contain recognized line coordinate keys.", out error);
        }

        if (matchedFamilies > 1)
        {
            return Fail($"Input '{portName}' dictionary contains conflicting cross-family line coordinate keys.", out error);
        }

        if (hasStartEndPts || hasP1P2Pts || hasPoint1Point2Pts)
        {
            var keys = hasStartEndPts ? StartEndPointKeys : (hasP1P2Pts ? P1P2PointKeys : Point1Point2Keys);
            if (!map.TryGetValue(keys[0], out var ep1) || !map.TryGetValue(keys[1], out var ep2) ||
                IsNullPayload(ep1) || IsNullPayload(ep2))
            {
                return Fail($"Input '{portName}' dictionary must provide non-null '{keys[0]}' and '{keys[1]}' endpoints.", out error);
            }

            return TryBuildLineFromEndpointObjects(ep1, ep2, portName, out line, out sigmaPx, out error);
        }

        var scalarKeys = hasStartEndScalars ? StartEndScalarKeys : LegacyLineScalarKeys;
        if (!map.TryGetValue(scalarKeys[0], out var r1X) || IsNullPayload(r1X) ||
            !map.TryGetValue(scalarKeys[1], out var r1Y) || IsNullPayload(r1Y) ||
            !map.TryGetValue(scalarKeys[2], out var r2X) || IsNullPayload(r2X) ||
            !map.TryGetValue(scalarKeys[3], out var r2Y) || IsNullPayload(r2Y))
        {
            return Fail(
                $"Input '{portName}' dictionary must provide complete non-null ({string.Join(", ", scalarKeys)}) fields.",
                out error);
        }

        var ok1 = TryParseCoordinateComponent(r1X!, out var sx, out var nf1);
        var ok2 = TryParseCoordinateComponent(r1Y!, out var sy, out var nf2);
        var ok3 = TryParseCoordinateComponent(r2X!, out var ex, out var nf3);
        var ok4 = TryParseCoordinateComponent(r2Y!, out var ey, out var nf4);
        if (!ok1 || !ok2 || !ok3 || !ok4)
        {
            return Fail(
                nf1 || nf2 || nf3 || nf4
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' dictionary contains invalid numeric coordinate values.",
                out error);
        }

        line = new MeasureDistanceLine2D(sx, sy, ex, ey);
        sigmaPx = EstimateLineSigma(line);
        error = string.Empty;
        return true;
    }

    private static bool AnyKeyPresent(IReadOnlyDictionary<string, object?> map, string[] keys)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            if (map.ContainsKey(keys[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryExtractNormalizedMap(
        object raw,
        string portName,
        out Dictionary<string, object?> normalized,
        out string error)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                {
                    error = $"Input '{portName}' dictionary contains an empty key.";
                    return false;
                }

                if (!normalized.TryAdd(kvp.Key, kvp.Value))
                {
                    error = $"Input '{portName}' dictionary contains duplicate case-insensitive key '{kvp.Key}'.";
                    return false;
                }
            }

            return true;
        }

        if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            foreach (var kvp in nullablePairs)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                {
                    error = $"Input '{portName}' dictionary contains an empty key.";
                    return false;
                }

                if (!normalized.TryAdd(kvp.Key, kvp.Value))
                {
                    error = $"Input '{portName}' dictionary contains duplicate case-insensitive key '{kvp.Key}'.";
                    return false;
                }
            }

            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key as string ?? Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(key))
                {
                    error = $"Input '{portName}' dictionary contains a null or empty key.";
                    return false;
                }

                if (!normalized.TryAdd(key, entry.Value))
                {
                    error = $"Input '{portName}' dictionary contains duplicate case-insensitive key '{key}'.";
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static bool TryReadStrictStringParameter(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string error)
    {
        value = defaultValue;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var hasValue, out var raw, out error))
        {
            return false;
        }

        if (!hasValue)
        {
            return true;
        }

        switch (raw)
        {
            case string s:
                value = s.Trim();
                return true;

            case JsonElement { ValueKind: JsonValueKind.String } je:
                value = je.GetString()?.Trim() ?? string.Empty;
                return true;

            default:
                return Fail($"Parameter '{paramName}' must be a string value.", out error);
        }
    }

    private static bool TryReadStrictDoubleParameter(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string error)
    {
        value = defaultValue;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var hasValue, out var raw, out error))
        {
            return false;
        }

        if (!hasValue)
        {
            return true;
        }

        if (TryParseCoordinateComponent(raw!, out value, out var isNonFinite))
        {
            return true;
        }

        return Fail(
            isNonFinite
                ? $"[DegenerateGeometry] Parameter '{paramName}' must be a finite number."
                : $"Parameter '{paramName}' must be a valid finite InvariantCulture number.",
            out error);
    }

    private static bool TryGetExplicitParameterValue(
        Operator @operator,
        string paramName,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        hasNonNullValue = false;
        value = null;
        error = string.Empty;

        var matchCount = 0;
        Parameter? matched = null;
        foreach (var param in @operator.Parameters)
        {
            if (!param.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchCount++;
            if (matchCount > 1)
            {
                return Fail($"Duplicate parameter definitions found for '{paramName}'.", out error);
            }

            matched = param;
        }

        if (matched is null || IsNullPayload(matched.Value))
        {
            return true;
        }

        hasNonNullValue = true;
        value = matched.Value;
        return true;
    }

    private static bool TryParseCoordinateComponent(object raw, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;

        switch (raw)
        {
            case bool:
                return false;
            case double d:
                isNonFinite = !double.IsFinite(d);
                value = d;
                return !isNonFinite;
            case float f:
                isNonFinite = !float.IsFinite(f);
                value = f;
                return !isNonFinite;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                isNonFinite = !double.IsFinite(value);
                return !isNonFinite;
            case string str:
                return TryParseInvariantFiniteDoubleString(str, out value, out isNonFinite);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                isNonFinite = !double.IsFinite(jd);
                value = jd;
                return !isNonFinite;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseInvariantFiniteDoubleString(je.GetString(), out value, out isNonFinite);
            default:
                return false;
        }
    }

    private static bool TryParseInvariantFiniteDoubleString(string? text, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Equals("NaN", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("+Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("-Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Inf", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("+Inf", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("-Inf", StringComparison.OrdinalIgnoreCase))
        {
            isNonFinite = true;
            return false;
        }

        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        if (!double.IsFinite(parsed))
        {
            isNonFinite = true;
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool IsScalarCoordinateCandidate(object? candidate) =>
        candidate is double or float or int or long or short or ushort or byte or sbyte or uint or ulong or decimal or string
            or JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.String };

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool IsFiniteLine(MeasureDistanceLine2D line) =>
        double.IsFinite(line.StartX) && double.IsFinite(line.StartY) &&
        double.IsFinite(line.EndX) && double.IsFinite(line.EndY);

    private static double EstimatePointSigma(MeasureDistancePoint2D point) =>
        HasFractionalComponent(point.X) || HasFractionalComponent(point.Y) ? 0.05 : 0.5;

    private static double EstimateLineSigma(MeasureDistanceLine2D line) =>
        HasFractionalComponent(line.StartX) ||
        HasFractionalComponent(line.StartY) ||
        HasFractionalComponent(line.EndX) ||
        HasFractionalComponent(line.EndY)
            ? 0.05
            : 0.5;

    private static bool HasFractionalComponent(double value) =>
        Math.Abs(value - Math.Round(value)) > 1e-6;

    private static double NormalizeZero(double value) =>
        value == 0.0 ? 0.0 : value;

    private static double MaxAbs4(double a, double b, double c, double d) =>
        Math.Max(Math.Max(Math.Abs(a), Math.Abs(b)), Math.Max(Math.Abs(c), Math.Abs(d)));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private static bool FailResult(string message, out MeasureDistanceResult result, out string error)
    {
        result = default;
        error = message;
        return false;
    }
}

public sealed class MeasureDistanceImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [MeasureDistanceCore.DepthCv8U, MeasureDistanceCore.DepthCv16U, MeasureDistanceCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var isDirectBgr8 = depth == MeasureDistanceCore.DepthCv8U && ch == 3;
                var isFloatDepth = depth == MeasureDistanceCore.DepthCv32F;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "Verified optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) inputs for geometric measurement overlay rendering.",
                    ImageContractAdmission.Allowed,
                    isDirectBgr8
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isDirectBgr8
                        ? "CV_8UC3 clones directly as the 8-bit BGR visualization canvas."
                        : "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion.",
                    "Optional visualization Image output is always CV_8UC3; scalar distance and angle outputs are computed in IEEE-754 double precision.",
                    "Geometric distance and angle calculations operate in IEEE-754 double-precision pixel coordinate space; optional visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0).",
                    isFloatDepth
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloatDepth
                        ? MeasureDistanceCore.FailureCodeNonFiniteInput
                        : (ch == 3 ? MeasureDistanceCore.FailureCodeDepthUnsupported : MeasureDistanceCore.FailureCodeChannelsUnsupported),
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; MeasureDistance optional visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                depth == MeasureDistanceCore.DepthCv32F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any,
                MeasureDistanceCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            var valuePolicy = depth == "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any;

            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths are outside the verified optional visualization canvas contract for MeasureDistance.",
                    valuePolicy,
                    MeasureDistanceCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [MeasureDistanceCore.DepthCv8U],
            "Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "CV_8U C1/C4 convert to CV_8UC3 via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine intensity range scaling to [0, 255] CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            "Optional visualization Image output is always CV_8UC3.",
            "IEEE-754 double-precision coordinate domain for geometric measurements; 8-bit BGR canvas for clipped overlay rendering.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            MeasureDistanceCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        ImageContractInputValuePolicy inputValuePolicy,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before visualization canvas conversion.",
            "Not applicable.",
            inputValuePolicy,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
