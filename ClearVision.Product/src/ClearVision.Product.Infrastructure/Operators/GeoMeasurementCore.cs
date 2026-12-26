// GeoMeasurementCore.cs
// 零原生 OpenCV P/Invoke 依赖的多态二维几何测量纯托管双精度核心：
// 1. Element1Type / Element2Type / DistanceModel 参数直接基于 Parameter.Value + InvariantCulture 严格校验（拒绝空串、布尔值、数值伪造与非法枚举）
// 2. 多态几何图元（Point / Line / Circle：支持强类型值对象、OpenCvSharp 纯托管值结构体、元组、IDictionary 与 JsonElement）全双精度解析，关闭 AllowThousands，拒绝 bool / null 归零 / 垃圾后缀 / NaN / ±Infinity，并对零长退化直线与非正半径圆严格失败关闭
// 3. 完整覆盖 Point-Point、Point-Line、Point-Circle、Line-Line、Line-Circle、Circle-Circle（含正反顺序交换对称性）在 Segment 与 InfiniteLine 两种模型下的距离、中心距、有界最大距离、无向夹角、交点、最近点对与拓扑关系
// 4. 局部锚点平移消除 1e8+ 大坐标灾难性有效数字相消，采用尺度自适应 IEEE-754 容差 max(1e-11, 64 * 2^-52 * globalScale) 与因式分解 / Kahan 面积求根保证微米小尺度与超大世界坐标下的相切/共线判据稳定性，并提供平移不变双精度一阶不确定度传播与 [-16384, 16384] Liang-Barsky 裁剪辅助

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum GeoMeasurementElementKind
{
    Auto = 0,
    Point = 1,
    Line = 2,
    Circle = 3
}

internal enum GeoMeasurementPrimitiveKind
{
    Point = 1,
    Line = 2,
    Circle = 3
}

internal enum GeoMeasurementLineModel
{
    Segment = 0,
    InfiniteLine = 1
}

internal readonly record struct GeoMeasurementPoint2D(double X, double Y)
{
    public Position ToPosition() => new(GeoMeasurementCore.NormalizeZero(X), GeoMeasurementCore.NormalizeZero(Y));
}

internal readonly record struct GeoMeasurementLine2D(double StartX, double StartY, double EndX, double EndY)
{
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double MidX => GeoMeasurementCore.SymmetricMidpoint(StartX, EndX);
    public double MidY => GeoMeasurementCore.SymmetricMidpoint(StartY, EndY);
    public double Length => GeoMeasurementCore.SafeHypot(EndX - StartX, EndY - StartY);
}

internal readonly record struct GeoMeasurementCircle2D(double CenterX, double CenterY, double Radius)
{
    public GeoMeasurementPoint2D Center => new(CenterX, CenterY);
}

internal readonly record struct GeoMeasurementPrimitive(
    GeoMeasurementPrimitiveKind Kind,
    GeoMeasurementPoint2D Point,
    GeoMeasurementLine2D Line,
    GeoMeasurementCircle2D Circle,
    double PositionSigmaPx,
    double RadiusSigmaPx)
{
    public static GeoMeasurementPrimitive FromPoint(GeoMeasurementPoint2D point, double sigmaPx) =>
        new(GeoMeasurementPrimitiveKind.Point, point, default, default, sigmaPx, 0.0);

    public static GeoMeasurementPrimitive FromLine(GeoMeasurementLine2D line, double sigmaPx) =>
        new(GeoMeasurementPrimitiveKind.Line, default, line, default, sigmaPx, 0.0);

    public static GeoMeasurementPrimitive FromCircle(GeoMeasurementCircle2D circle, double centerSigmaPx, double radiusSigmaPx) =>
        new(GeoMeasurementPrimitiveKind.Circle, default, default, circle, centerSigmaPx, radiusSigmaPx);
}

internal readonly record struct GeoMeasurementParameters(
    GeoMeasurementElementKind Element1Type,
    string CanonicalElement1Type,
    GeoMeasurementElementKind Element2Type,
    string CanonicalElement2Type,
    GeoMeasurementLineModel DistanceModel,
    string CanonicalDistanceModel);

internal readonly record struct GeoMeasurementEvaluationResult(
    double Distance,
    double CenterDistance,
    double? MaxDistance,
    double Angle,
    Position Intersection1,
    Position Intersection2,
    int IntersectionCount,
    Position ClosestPoint1,
    Position ClosestPoint2,
    string MeasureType,
    GeoMeasurementLineModel DistanceModel,
    string CanonicalDistanceModel,
    string DistanceUnit,
    string DistanceMeaning,
    string Relation,
    double UncertaintyPx,
    double Confidence,
    GeoMeasurementPrimitive Element1,
    GeoMeasurementPrimitive Element2);

internal readonly record struct GeoMeasurementViewportEnvelope(double MinX, double MinY, double MaxX, double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) &&
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY;
}

internal readonly record struct GeoMeasurementClippedSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    double ExactStartX,
    double ExactStartY,
    double ExactEndX,
    double ExactEndY);

internal static class GeoMeasurementCore
{
    public const string DefaultElementType = "Auto";
    public const string DefaultDistanceModel = "Segment";
    public const string DefaultDistanceUnit = "Pixel";

    public const string Element1TypeRuleReasonCode = "GEO_MEASUREMENT_ELEMENT1_TYPE_REQUIRED";
    public const string Element2TypeRuleReasonCode = "GEO_MEASUREMENT_ELEMENT2_TYPE_REQUIRED";
    public const string DistanceModelRuleReasonCode = "GEO_MEASUREMENT_DISTANCE_MODEL_REQUIRED";

    public const double DoubleMachineEpsilon = 2.2204460492503131e-16; // IEEE-754 binary64 2^-52
    public const double MinAbsolutePrimitiveExtent = 1e-12;
    public const double BaseAdaptiveToleranceFloor = 1e-11;
    public const double MaxParallelSinTolerance = 1e-4;
    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;

    private const NumberStyles StrictFloatStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowExponent;

    public static readonly Position NoIntersection = new(double.NaN, double.NaN);

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out GeoMeasurementParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryResolveElementKindParameter(@operator, "Element1Type", out var type1, out var canonical1, out error))
        {
            return false;
        }

        if (!TryResolveElementKindParameter(@operator, "Element2Type", out var type2, out var canonical2, out error))
        {
            return false;
        }

        if (!TryResolveLineModelParameter(@operator, "DistanceModel", out var model, out var canonicalModel, out error))
        {
            return false;
        }

        parameters = new GeoMeasurementParameters(
            type1,
            canonical1,
            type2,
            canonical2,
            model,
            canonicalModel);
        error = string.Empty;
        return true;
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        if (inputs is null)
        {
            return Fail("Element1 and Element2 are required.", out error);
        }

        if (!TryGetExplicitInput(inputs, "Element1", out var rawElement1) || IsNullPayload(rawElement1))
        {
            return Fail("Element1 and Element2 are required.", out error);
        }

        if (!TryGetExplicitInput(inputs, "Element2", out var rawElement2) || IsNullPayload(rawElement2))
        {
            return Fail("Element1 and Element2 are required.", out error);
        }

        if (!TryParsePrimitive(rawElement1!, parameters.Element1Type, "Element1", out var primitive1, out error))
        {
            return false;
        }

        if (!TryParsePrimitive(rawElement2!, parameters.Element2Type, "Element2", out var primitive2, out error))
        {
            return false;
        }

        return TryEvaluate(primitive1, primitive2, parameters.DistanceModel, out result, out error);
    }

    public static bool TryEvaluate(
        GeoMeasurementPrimitive element1,
        GeoMeasurementPrimitive element2,
        GeoMeasurementLineModel distanceModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;

        if (!Enum.IsDefined(distanceModel))
        {
            return Fail("DistanceModel must be Segment or InfiniteLine.", out error);
        }

        if (!ValidatePrimitiveGeometry(element1, "Element1", out error) ||
            !ValidatePrimitiveGeometry(element2, "Element2", out error))
        {
            return false;
        }

        var canonicalModel = distanceModel == GeoMeasurementLineModel.InfiniteLine ? "InfiniteLine" : "Segment";

        var evaluated = (element1.Kind, element2.Kind) switch
        {
            (GeoMeasurementPrimitiveKind.Point, GeoMeasurementPrimitiveKind.Point) =>
                EvaluatePointPoint(element1, element2, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Point, GeoMeasurementPrimitiveKind.Line) =>
                EvaluatePointLine(element1, element2, pointIsFirst: true, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Line, GeoMeasurementPrimitiveKind.Point) =>
                EvaluatePointLine(element2, element1, pointIsFirst: false, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Point, GeoMeasurementPrimitiveKind.Circle) =>
                EvaluatePointCircle(element1, element2, pointIsFirst: true, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Circle, GeoMeasurementPrimitiveKind.Point) =>
                EvaluatePointCircle(element2, element1, pointIsFirst: false, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Line, GeoMeasurementPrimitiveKind.Line) =>
                EvaluateLineLine(element1, element2, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Line, GeoMeasurementPrimitiveKind.Circle) =>
                EvaluateLineCircle(element1, element2, lineIsFirst: true, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Circle, GeoMeasurementPrimitiveKind.Line) =>
                EvaluateLineCircle(element2, element1, lineIsFirst: false, distanceModel, canonicalModel, out result, out error),

            (GeoMeasurementPrimitiveKind.Circle, GeoMeasurementPrimitiveKind.Circle) =>
                EvaluateCircleCircle(element1, element2, distanceModel, canonicalModel, out result, out error),

            _ => Fail("Unsupported geometry type combination.", out error)
        };

        if (!evaluated)
        {
            return false;
        }

        if (!IsFiniteEvaluationResult(in result))
        {
            result = default;
            return Fail("[DegenerateGeometry] Computed geometry metrics or coordinates overflowed finite double bounds.", out error);
        }

        return true;
    }

    public static double ComputeAdaptiveTolerance(double globalScale)
    {
        var safeScale = double.IsFinite(globalScale) && globalScale > 0.0 ? globalScale : 0.0;
        return Math.Max(BaseAdaptiveToleranceFloor, 64.0 * DoubleMachineEpsilon * safeScale);
    }

    public static bool TryParsePrimitive(
        object? raw,
        GeoMeasurementElementKind requestedKind,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        error = string.Empty;

        if (!Enum.IsDefined(requestedKind))
        {
            return Fail($"Invalid element type requested for '{portName}'.", out error);
        }

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{portName}' is missing or null.", out error);
        }

        if (raw is bool)
        {
            return Fail($"Input '{portName}' cannot be a boolean value.", out error);
        }

        if (requestedKind != GeoMeasurementElementKind.Auto)
        {
            return requestedKind switch
            {
                GeoMeasurementElementKind.Point => TryParsePointStrict(raw!, portName, allowAmbiguousCircleShortKeys: false, out primitive, out error),
                GeoMeasurementElementKind.Line => TryParseLineStrict(raw!, portName, out primitive, out error),
                GeoMeasurementElementKind.Circle => TryParseCircleStrict(raw!, portName, out primitive, out error),
                _ => Fail($"Unsupported element type for '{portName}'.", out error)
            };
        }

        // Auto 强类型直派：命中强类型后若内部含非有限坐标或退化尺寸立即失败关闭，禁止静默跌落
        switch (raw)
        {
            case GeoMeasurementPrimitive alreadyParsed:
                if (!ValidatePrimitiveGeometry(alreadyParsed, portName, out error))
                {
                    return false;
                }

                primitive = alreadyParsed;
                return true;

            case GeoMeasurementPoint2D or Position or Point or Point2f or Point2d or Vector2
                or ValueTuple<double, double> or ValueTuple<float, float> or ValueTuple<int, int> or ValueTuple<long, long> or ValueTuple<decimal, decimal>
                or Tuple<double, double> or Tuple<float, float> or Tuple<int, int> or Tuple<long, long>:
                return TryParsePointStrict(raw, portName, allowAmbiguousCircleShortKeys: false, out primitive, out error);

            case GeoMeasurementLine2D or LineData or LineSegmentPoint
                or ValueTuple<Position, Position> or ValueTuple<Point2d, Point2d> or ValueTuple<Point2f, Point2f> or ValueTuple<Point, Point>
                or ValueTuple<double, double, double, double> or ValueTuple<float, float, float, float> or ValueTuple<int, int, int, int>
                or Tuple<Position, Position> or Tuple<Point2d, Point2d> or Tuple<double, double, double, double>:
                return TryParseLineStrict(raw, portName, out primitive, out error);

            case GeoMeasurementCircle2D or CircleData or CircleSegment:
                return TryParseCircleStrict(raw, portName, out primitive, out error);
        }

        if (raw is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind != JsonValueKind.Object)
            {
                return Fail($"Input '{portName}' JSON payload in Auto mode must be a JSON object describing Point, Line, or Circle.", out error);
            }

            if (!TryExtractJsonMap(jsonElement, portName, out var jsonMap, out error))
            {
                return false;
            }

            return TryParseDictionaryAuto(jsonMap, portName, out primitive, out error);
        }

        if (TryExtractNormalizedMap(raw!, portName, out var map, out var mapError))
        {
            return TryParseDictionaryAuto(map, portName, out primitive, out error);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        return Fail($"Failed to resolve geometry element type for '{portName}'.", out error);
    }

    public static GeoMeasurementViewportEnvelope CreateSafeViewport(
        int imageWidth,
        int imageHeight,
        double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return new GeoMeasurementViewportEnvelope(0.0, 0.0, 0.0, 0.0);
        }

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return new GeoMeasurementViewportEnvelope(minX, minY, maxX, maxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        GeoMeasurementViewportEnvelope viewport,
        out GeoMeasurementClippedSegment clipped)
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

        double t0 = 0.0, t1 = 1.0;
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

        clipped = new GeoMeasurementClippedSegment(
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

    /// <summary>
    /// 严格交换对称且在大坐标同号区间内不抬升指数位（避免 a+b 跨 2^k 损失末位有效位）的中点计算。
    /// </summary>
    internal static double SymmetricMidpoint(double a, double b)
    {
        var min = Math.Min(a, b);
        var max = Math.Max(a, b);
        var span = max - min;
        return double.IsFinite(span)
            ? min + (0.5 * span)
            : (0.5 * a) + (0.5 * b);
    }

    internal static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool EvaluatePointPoint(
        GeoMeasurementPrimitive p1Prim,
        GeoMeasurementPrimitive p2Prim,
        GeoMeasurementLineModel distanceModel,
        string canonicalModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;
        var p1 = p1Prim.Point;
        var p2 = p2Prim.Point;

        // 局部锚点设于 P1，防止大世界坐标差值溢出或丢精度
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var dist = SafeHypot(dx, dy);
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(dist))
        {
            return Fail("[DegenerateGeometry] Point-Point relative offset overflowed finite double bounds.", out error);
        }

        dist = NormalizeZero(dist);
        var globalScale = Math.Max(Math.Max(Math.Abs(p1.X), Math.Abs(p1.Y)), Math.Max(Math.Abs(p2.X), Math.Abs(p2.Y)));
        var tol = ComputeAdaptiveTolerance(globalScale);
        var relation = dist <= tol ? "Coincident" : "Separated";

        var uncertaintyPx = SafeHypot(p1Prim.PositionSigmaPx, p2Prim.PositionSigmaPx);
        var confidence = ComputeConfidence(uncertaintyPx);

        result = new GeoMeasurementEvaluationResult(
            Distance: dist,
            CenterDistance: dist,
            MaxDistance: dist,
            Angle: 0.0,
            Intersection1: NoIntersection,
            Intersection2: NoIntersection,
            IntersectionCount: 0,
            ClosestPoint1: p1.ToPosition(),
            ClosestPoint2: p2.ToPosition(),
            MeasureType: "Point-Point",
            DistanceModel: distanceModel,
            CanonicalDistanceModel: canonicalModel,
            DistanceUnit: DefaultDistanceUnit,
            DistanceMeaning: "CenterDistance",
            Relation: relation,
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            Element1: p1Prim,
            Element2: p2Prim);
        error = string.Empty;
        return true;
    }

    private static bool EvaluatePointLine(
        GeoMeasurementPrimitive pointPrim,
        GeoMeasurementPrimitive linePrim,
        bool pointIsFirst,
        GeoMeasurementLineModel distanceModel,
        string canonicalModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;
        var point = pointPrim.Point;
        var line = linePrim.Line;

        var vx = line.DeltaX;
        var vy = line.DeltaY;
        var len = SafeHypot(vx, vy);
        if (!double.IsFinite(len) || len <= 0.0)
        {
            return Fail("[DegenerateGeometry] Line length is zero or non-finite.", out error);
        }

        var ux = vx / len;
        var uy = vy / len;

        // 选择距待测点更近的线段端点作为局部锚点，消除大坐标叉积灾难性抵消
        var dxStart = point.X - line.StartX;
        var dyStart = point.Y - line.StartY;
        var dxEnd = point.X - line.EndX;
        var dyEnd = point.Y - line.EndY;
        var distStart = SafeHypot(dxStart, dyStart);
        var distEnd = SafeHypot(dxEnd, dyEnd);
        if (!double.IsFinite(distStart) || !double.IsFinite(distEnd))
        {
            return Fail("[DegenerateGeometry] Point-Line relative offset overflowed finite double bounds.", out error);
        }

        double rawT;
        double signedPerp;
        if (distStart <= distEnd)
        {
            var proj = (dxStart * ux) + (dyStart * uy);
            rawT = proj / len;
            signedPerp = (ux * dyStart) - (uy * dxStart);
        }
        else
        {
            var proj = (dxEnd * ux) + (dyEnd * uy);
            rawT = 1.0 + (proj / len);
            signedPerp = (ux * dyEnd) - (uy * dxEnd);
        }

        if (!double.IsFinite(rawT) || !double.IsFinite(signedPerp))
        {
            return Fail("[DegenerateGeometry] Point-Line orthogonal projection produced non-finite values.", out error);
        }

        var isSegment = distanceModel == GeoMeasurementLineModel.Segment;
        double effectiveT;
        GeoMeasurementPoint2D foot;
        double distance;

        if (isSegment && rawT <= 0.0)
        {
            effectiveT = 0.0;
            foot = new GeoMeasurementPoint2D(line.StartX, line.StartY);
            distance = distStart;
        }
        else if (isSegment && rawT >= 1.0)
        {
            effectiveT = 1.0;
            foot = new GeoMeasurementPoint2D(line.EndX, line.EndY);
            distance = distEnd;
        }
        else
        {
            effectiveT = rawT;
            // 直接由待测点沿法向偏移 -signedPerp * n = (signedPerp * uy, -signedPerp * ux)，避免远端锚点大数加减损失精度
            foot = new GeoMeasurementPoint2D(
                point.X + (signedPerp * uy),
                point.Y - (signedPerp * ux));
            distance = Math.Abs(signedPerp);
        }

        if (!double.IsFinite(foot.X) || !double.IsFinite(foot.Y) || !double.IsFinite(distance))
        {
            return Fail("[DegenerateGeometry] Point-Line computed foot point or distance is non-finite.", out error);
        }

        distance = NormalizeZero(distance);
        double? maxDistance = isSegment ? NormalizeZero(Math.Max(distStart, distEnd)) : null;

        var lineWeight = SafeHypot(1.0 - effectiveT, effectiveT);
        var uncertaintyPx = SafeHypot(pointPrim.PositionSigmaPx, lineWeight * linePrim.PositionSigmaPx);
        var confidence = ComputeConfidence(uncertaintyPx);

        var footPos = foot.ToPosition();
        var pointPos = point.ToPosition();
        var closest1 = pointIsFirst ? pointPos : footPos;
        var closest2 = pointIsFirst ? footPos : pointPos;
        var elem1 = pointIsFirst ? pointPrim : linePrim;
        var elem2 = pointIsFirst ? linePrim : pointPrim;

        result = new GeoMeasurementEvaluationResult(
            Distance: distance,
            CenterDistance: distance,
            MaxDistance: maxDistance,
            Angle: 0.0,
            Intersection1: footPos,
            Intersection2: NoIntersection,
            IntersectionCount: 1,
            ClosestPoint1: closest1,
            ClosestPoint2: closest2,
            MeasureType: "Point-Line",
            DistanceModel: distanceModel,
            CanonicalDistanceModel: canonicalModel,
            DistanceUnit: DefaultDistanceUnit,
            DistanceMeaning: isSegment ? "PointToSegmentDistance" : "PointToInfiniteLineDistance",
            Relation: "Projected",
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            Element1: elem1,
            Element2: elem2);
        error = string.Empty;
        return true;
    }

    private static bool EvaluatePointCircle(
        GeoMeasurementPrimitive pointPrim,
        GeoMeasurementPrimitive circlePrim,
        bool pointIsFirst,
        GeoMeasurementLineModel distanceModel,
        string canonicalModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;
        var point = pointPrim.Point;
        var circle = circlePrim.Circle;

        var dx = point.X - circle.CenterX;
        var dy = point.Y - circle.CenterY;
        var centerDist = SafeHypot(dx, dy);
        var maxDist = centerDist + circle.Radius;
        if (!double.IsFinite(centerDist) || !double.IsFinite(maxDist))
        {
            return Fail("[DegenerateGeometry] Point-Circle distance overflowed finite double bounds.", out error);
        }

        var globalScale = Math.Max(
            Math.Max(Math.Abs(point.X), Math.Abs(point.Y)),
            Math.Max(Math.Abs(circle.CenterX), Math.Abs(circle.CenterY)) + circle.Radius);
        var tol = ComputeAdaptiveTolerance(globalScale);

        var radialSigned = centerDist - circle.Radius;
        double distance;
        string relation;
        Position intersection1;
        int intersectionCount;

        if (Math.Abs(radialSigned) <= tol)
        {
            distance = 0.0;
            relation = "OnBoundary";
            intersection1 = point.ToPosition();
            intersectionCount = 1;
        }
        else if (radialSigned < 0.0)
        {
            distance = NormalizeZero(circle.Radius - centerDist);
            relation = "Inside";
            intersection1 = NoIntersection;
            intersectionCount = 0;
        }
        else
        {
            distance = NormalizeZero(radialSigned);
            relation = "Outside";
            intersection1 = NoIntersection;
            intersectionCount = 0;
        }

        GeoMeasurementPoint2D circleClosest;
        if (centerDist > MinAbsolutePrimitiveExtent)
        {
            var ux = dx / centerDist;
            var uy = dy / centerDist;
            circleClosest = new GeoMeasurementPoint2D(
                circle.CenterX + (circle.Radius * ux),
                circle.CenterY + (circle.Radius * uy));
        }
        else
        {
            circleClosest = new GeoMeasurementPoint2D(circle.CenterX + circle.Radius, circle.CenterY);
        }

        var circleSigmaCombined = SafeHypot(circlePrim.PositionSigmaPx, circlePrim.RadiusSigmaPx);
        var uncertaintyPx = SafeHypot(pointPrim.PositionSigmaPx, circleSigmaCombined);
        var confidence = ComputeConfidence(uncertaintyPx);

        var pointPos = point.ToPosition();
        var circlePos = circleClosest.ToPosition();
        var closest1 = pointIsFirst ? pointPos : circlePos;
        var closest2 = pointIsFirst ? circlePos : pointPos;
        var elem1 = pointIsFirst ? pointPrim : circlePrim;
        var elem2 = pointIsFirst ? circlePrim : pointPrim;

        result = new GeoMeasurementEvaluationResult(
            Distance: distance,
            CenterDistance: NormalizeZero(centerDist),
            MaxDistance: NormalizeZero(maxDist),
            Angle: 0.0,
            Intersection1: intersection1,
            Intersection2: NoIntersection,
            IntersectionCount: intersectionCount,
            ClosestPoint1: closest1,
            ClosestPoint2: closest2,
            MeasureType: "Point-Circle",
            DistanceModel: distanceModel,
            CanonicalDistanceModel: canonicalModel,
            DistanceUnit: DefaultDistanceUnit,
            DistanceMeaning: "BoundaryGap",
            Relation: relation,
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            Element1: elem1,
            Element2: elem2);
        error = string.Empty;
        return true;
    }

    private static bool EvaluateLineLine(
        GeoMeasurementPrimitive line1Prim,
        GeoMeasurementPrimitive line2Prim,
        GeoMeasurementLineModel distanceModel,
        string canonicalModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;
        var line1 = line1Prim.Line;
        var line2 = line2Prim.Line;

        var len1 = line1.Length;
        var len2 = line2.Length;
        if (!double.IsFinite(len1) || len1 <= 0.0 || !double.IsFinite(len2) || len2 <= 0.0)
        {
            return Fail("[DegenerateGeometry] Input line length is zero or non-finite.", out error);
        }

        // 对称局部原点 O = SymmetricMidpoint(M1, M2)，严格保证 Element1/Element2 交换对称且不损失末位精度
        var originX = SymmetricMidpoint(line1.MidX, line2.MidX);
        var originY = SymmetricMidpoint(line1.MidY, line2.MidY);
        if (!double.IsFinite(originX) || !double.IsFinite(originY))
        {
            return Fail("[DegenerateGeometry] Line midpoint coordinates overflowed finite double bounds.", out error);
        }

        var local1 = new GeoMeasurementLine2D(
            line1.StartX - originX,
            line1.StartY - originY,
            line1.EndX - originX,
            line1.EndY - originY);
        var local2 = new GeoMeasurementLine2D(
            line2.StartX - originX,
            line2.StartY - originY,
            line2.EndX - originX,
            line2.EndY - originY);

        var centerDist = SafeHypot(local2.MidX - local1.MidX, local2.MidY - local1.MidY);
        if (!double.IsFinite(centerDist))
        {
            return Fail("[DegenerateGeometry] Line-Line center distance overflowed finite double bounds.", out error);
        }

        var u1x = line1.DeltaX / len1;
        var u1y = line1.DeltaY / len1;
        var u2x = line2.DeltaX / len2;
        var u2y = line2.DeltaY / len2;

        var signedUnitCross = (u1x * u2y) - (u1y * u2x);
        var absCross = Math.Abs(signedUnitCross);
        var absDot = Math.Abs((u1x * u2x) + (u1y * u2y));
        var angleDeg = NormalizeZero(Math.Atan2(absCross, absDot) * (180.0 / Math.PI));

        var rawCoordScale = Math.Max(ComputeLineCoordScale(line1), ComputeLineCoordScale(line2));
        var spatialTol = ComputeAdaptiveTolerance(rawCoordScale);
        var rawParallelSinTol = 64.0 * DoubleMachineEpsilon * rawCoordScale * ((1.0 / len1) + (1.0 / len2));
        var parallelSinTol = double.IsFinite(rawParallelSinTol)
            ? Math.Clamp(rawParallelSinTol, BaseAdaptiveToleranceFloor, MaxParallelSinTolerance)
            : MaxParallelSinTolerance;

        double distance;
        double? maxDistance;
        Position intersection1;
        int intersectionCount;
        Position closest1;
        Position closest2;
        string relation;
        bool isParallelInfinite = absCross <= parallelSinTol;

        if (distanceModel == GeoMeasurementLineModel.Segment)
        {
            var dAA = SafeHypot(local1.StartX - local2.StartX, local1.StartY - local2.StartY);
            var dAB = SafeHypot(local1.StartX - local2.EndX, local1.StartY - local2.EndY);
            var dBA = SafeHypot(local1.EndX - local2.StartX, local1.EndY - local2.StartY);
            var dBB = SafeHypot(local1.EndX - local2.EndX, local1.EndY - local2.EndY);
            var maxSegDist = Math.Max(Math.Max(dAA, dAB), Math.Max(dBA, dBB));
            if (!double.IsFinite(maxSegDist))
            {
                return Fail("[DegenerateGeometry] Segment-Segment span overflowed finite double bounds.", out error);
            }

            maxDistance = NormalizeZero(maxSegDist);
            SolveSegmentSegmentLocal(
                local1,
                len1,
                u1x,
                u1y,
                local2,
                len2,
                u2x,
                u2y,
                signedUnitCross,
                parallelSinTol,
                spatialTol,
                originX,
                originY,
                out distance,
                out var hasSegIntersection,
                out intersection1,
                out closest1,
                out closest2);

            intersectionCount = hasSegIntersection ? 1 : 0;
            relation = hasSegIntersection ? "Intersecting" : "Separated";
        }
        else
        {
            maxDistance = null;
            if (!SolveInfiniteLineLineLocal(
                    local1,
                    u1x,
                    u1y,
                    local2,
                    u2x,
                    u2y,
                    signedUnitCross,
                    isParallelInfinite,
                    spatialTol,
                    originX,
                    originY,
                    out distance,
                    out intersection1,
                    out intersectionCount,
                    out closest1,
                    out closest2,
                    out relation,
                    out error))
            {
                return false;
            }
        }

        if (!double.IsFinite(distance) || distance < 0.0 ||
            !double.IsFinite(closest1.X) || !double.IsFinite(closest1.Y) ||
            !double.IsFinite(closest2.X) || !double.IsFinite(closest2.Y))
        {
            return Fail("[DegenerateGeometry] Computed Line-Line distance or closest points are non-finite.", out error);
        }

        var uncertaintyPx = PropagateLineLineUncertaintyLocal(
            local1,
            line1Prim.PositionSigmaPx,
            local2,
            line2Prim.PositionSigmaPx,
            distanceModel,
            isParallelInfinite,
            parallelSinTol,
            spatialTol,
            distance);
        var confidence = ComputeConfidence(uncertaintyPx);

        result = new GeoMeasurementEvaluationResult(
            Distance: NormalizeZero(distance),
            CenterDistance: NormalizeZero(centerDist),
            MaxDistance: maxDistance,
            Angle: angleDeg,
            Intersection1: intersection1,
            Intersection2: NoIntersection,
            IntersectionCount: intersectionCount,
            ClosestPoint1: closest1,
            ClosestPoint2: closest2,
            MeasureType: "Line-Line",
            DistanceModel: distanceModel,
            CanonicalDistanceModel: canonicalModel,
            DistanceUnit: DefaultDistanceUnit,
            DistanceMeaning: distanceModel == GeoMeasurementLineModel.Segment
                ? "SegmentShortestDistance"
                : "InfiniteLineShortestDistance",
            Relation: relation,
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            Element1: line1Prim,
            Element2: line2Prim);
        error = string.Empty;
        return true;
    }

    private static bool EvaluateLineCircle(
        GeoMeasurementPrimitive linePrim,
        GeoMeasurementPrimitive circlePrim,
        bool lineIsFirst,
        GeoMeasurementLineModel distanceModel,
        string canonicalModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;
        var line = linePrim.Line;
        var circle = circlePrim.Circle;

        var len = line.Length;
        if (!double.IsFinite(len) || len <= 0.0)
        {
            return Fail("[DegenerateGeometry] Line length is zero or non-finite.", out error);
        }

        var ux = line.DeltaX / len;
        var uy = line.DeltaY / len;

        // 以圆心 C 为局部坐标系原点，并选取离 C 更近的线段端点求解法向有向垂距，彻底根除 b^2 - 4ac 灾难性抵消
        var qAx = line.StartX - circle.CenterX;
        var qAy = line.StartY - circle.CenterY;
        var qBx = line.EndX - circle.CenterX;
        var qBy = line.EndY - circle.CenterY;
        var rA = SafeHypot(qAx, qAy);
        var rB = SafeHypot(qBx, qBy);
        if (!double.IsFinite(rA) || !double.IsFinite(rB))
        {
            return Fail("[DegenerateGeometry] Line-Circle relative offset overflowed finite double bounds.", out error);
        }

        double rawT;
        double signedPerp;
        if (rA <= rB)
        {
            var proj = -((qAx * ux) + (qAy * uy));
            rawT = proj / len;
            signedPerp = (ux * qAy) - (uy * qAx);
        }
        else
        {
            var proj = -((qBx * ux) + (qBy * uy));
            rawT = 1.0 + (proj / len);
            signedPerp = (ux * qBy) - (uy * qBx);
        }

        if (!double.IsFinite(rawT) || !double.IsFinite(signedPerp))
        {
            return Fail("[DegenerateGeometry] Line-Circle orthogonal projection produced non-finite values.", out error);
        }

        // 在以圆心 C 为原点的局部正交标架中，无限直线垂足坐标恒为 (-signedPerp * uy, signedPerp * ux)
        var footLocalX = -signedPerp * uy;
        var footLocalY = signedPerp * ux;
        var dPerp = Math.Abs(signedPerp);

        var globalScale = Math.Max(
            ComputeLineCoordScale(line),
            Math.Max(Math.Abs(circle.CenterX), Math.Abs(circle.CenterY)) + circle.Radius);
        var tol = ComputeAdaptiveTolerance(globalScale);
        var radius = circle.Radius;

        double distance;
        double centerDistance;
        double? maxDistance;
        string relation;
        Position intersection1 = NoIntersection;
        Position intersection2 = NoIntersection;
        int intersectionCount = 0;
        GeoMeasurementPoint2D lineClosest;
        GeoMeasurementPoint2D circleClosest;

        if (distanceModel == GeoMeasurementLineModel.InfiniteLine)
        {
            centerDistance = NormalizeZero(dPerp);
            maxDistance = null;

            if (dPerp > radius + tol)
            {
                distance = NormalizeZero(dPerp - radius);
                relation = "Separated";
                lineClosest = new GeoMeasurementPoint2D(circle.CenterX + footLocalX, circle.CenterY + footLocalY);
                var (wx, wy) = RadialUnitOrDefault(footLocalX, footLocalY, dPerp, -uy, ux);
                circleClosest = new GeoMeasurementPoint2D(circle.CenterX + (radius * wx), circle.CenterY + (radius * wy));
            }
            else if (Math.Abs(dPerp - radius) <= tol)
            {
                distance = 0.0;
                relation = "Tangent";
                var (wx, wy) = RadialUnitOrDefault(footLocalX, footLocalY, dPerp, -uy, ux);
                var midR = SymmetricMidpoint(dPerp, radius);
                var tangentPt = new GeoMeasurementPoint2D(circle.CenterX + (midR * wx), circle.CenterY + (midR * wy));
                intersection1 = tangentPt.ToPosition();
                intersectionCount = 1;
                lineClosest = tangentPt;
                circleClosest = tangentPt;
            }
            else
            {
                distance = 0.0;
                relation = "Overlap";
                var h = ComputeChordHalfLength(radius, dPerp);
                var p1 = new GeoMeasurementPoint2D(
                    circle.CenterX + (footLocalX - (h * ux)),
                    circle.CenterY + (footLocalY - (h * uy)));
                var p2 = new GeoMeasurementPoint2D(
                    circle.CenterX + (footLocalX + (h * ux)),
                    circle.CenterY + (footLocalY + (h * uy)));
                intersection1 = p1.ToPosition();
                intersection2 = p2.ToPosition();
                intersectionCount = 2;
                lineClosest = p1;
                circleClosest = p1;
            }
        }
        else
        {
            // Segment 模型：区分完全在圆外（Separated）、完全包含于圆内（Contained，到圆周净距为 R - rMax）与接触/穿透圆周
            double segMinLocalX, segMinLocalY, rMin;
            if (rawT <= 0.0)
            {
                segMinLocalX = qAx;
                segMinLocalY = qAy;
                rMin = rA;
            }
            else if (rawT >= 1.0)
            {
                segMinLocalX = qBx;
                segMinLocalY = qBy;
                rMin = rB;
            }
            else
            {
                segMinLocalX = footLocalX;
                segMinLocalY = footLocalY;
                rMin = dPerp;
            }

            var aIsFarther = rA >= rB;
            var rMax = aIsFarther ? rA : rB;
            var segMaxLocalX = aIsFarther ? qAx : qBx;
            var segMaxLocalY = aIsFarther ? qAy : qBy;

            centerDistance = NormalizeZero(rMin);
            var maxBound = rMax + radius;
            if (!double.IsFinite(maxBound))
            {
                return Fail("[DegenerateGeometry] Segment-Circle maximum distance overflowed finite double bounds.", out error);
            }

            maxDistance = NormalizeZero(maxBound);

            if (rMin > radius + tol)
            {
                // 线段整体在圆外部
                distance = NormalizeZero(rMin - radius);
                relation = "Separated";
                lineClosest = new GeoMeasurementPoint2D(circle.CenterX + segMinLocalX, circle.CenterY + segMinLocalY);
                var (wx, wy) = RadialUnitOrDefault(segMinLocalX, segMinLocalY, rMin, -uy, ux);
                circleClosest = new GeoMeasurementPoint2D(circle.CenterX + (radius * wx), circle.CenterY + (radius * wy));
            }
            else if (rMax < radius - tol)
            {
                // 线段整体严格位于圆内部：到圆周（而非圆盘）的最短边界净间隙由离圆心最远的端点实现
                distance = NormalizeZero(radius - rMax);
                relation = "Contained";
                lineClosest = new GeoMeasurementPoint2D(circle.CenterX + segMaxLocalX, circle.CenterY + segMaxLocalY);
                var (wx, wy) = RadialUnitOrDefault(segMaxLocalX, segMaxLocalY, rMax, ux, uy);
                circleClosest = new GeoMeasurementPoint2D(circle.CenterX + (radius * wx), circle.CenterY + (radius * wy));
            }
            else
            {
                // 线段与圆周相切或相割（rMin <= R + tol 且 rMax >= R - tol）
                distance = 0.0;
                var contacts = SolveSegmentCircleContactsLocal(
                    qAx,
                    qAy,
                    rA,
                    qBx,
                    qBy,
                    rB,
                    ux,
                    uy,
                    len,
                    footLocalX,
                    footLocalY,
                    dPerp,
                    radius,
                    tol,
                    circle.CenterX,
                    circle.CenterY);

                intersectionCount = contacts.Count;
                if (contacts.Count > 0)
                {
                    intersection1 = contacts[0].ToPosition();
                    lineClosest = contacts[0];
                    circleClosest = contacts[0];
                    if (contacts.Count > 1)
                    {
                        intersection2 = contacts[1].ToPosition();
                    }
                }
                else
                {
                    var fallbackPt = new GeoMeasurementPoint2D(circle.CenterX + segMinLocalX, circle.CenterY + segMinLocalY);
                    intersection1 = fallbackPt.ToPosition();
                    intersectionCount = 1;
                    lineClosest = fallbackPt;
                    circleClosest = fallbackPt;
                }

                relation = intersectionCount == 1 && rMin >= radius - tol
                    ? "Tangent"
                    : "Overlap";
            }
        }

        var localLine = new GeoMeasurementLine2D(qAx, qAy, qBx, qBy);
        var uncertaintyPx = PropagateLineCircleUncertaintyLocal(
            localLine,
            linePrim.PositionSigmaPx,
            radius,
            circlePrim.PositionSigmaPx,
            circlePrim.RadiusSigmaPx,
            distanceModel,
            tol,
            distance);
        var confidence = ComputeConfidence(uncertaintyPx);

        var linePos = lineClosest.ToPosition();
        var circlePos = circleClosest.ToPosition();
        var closest1 = lineIsFirst ? linePos : circlePos;
        var closest2 = lineIsFirst ? circlePos : linePos;
        var elem1 = lineIsFirst ? linePrim : circlePrim;
        var elem2 = lineIsFirst ? circlePrim : linePrim;

        result = new GeoMeasurementEvaluationResult(
            Distance: distance,
            CenterDistance: centerDistance,
            MaxDistance: maxDistance,
            Angle: 0.0,
            Intersection1: intersection1,
            Intersection2: intersection2,
            IntersectionCount: intersectionCount,
            ClosestPoint1: closest1,
            ClosestPoint2: closest2,
            MeasureType: "Line-Circle",
            DistanceModel: distanceModel,
            CanonicalDistanceModel: canonicalModel,
            DistanceUnit: DefaultDistanceUnit,
            DistanceMeaning: "BoundaryGap",
            Relation: relation,
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            Element1: elem1,
            Element2: elem2);
        error = string.Empty;
        return true;
    }

    private static bool EvaluateCircleCircle(
        GeoMeasurementPrimitive c1Prim,
        GeoMeasurementPrimitive c2Prim,
        GeoMeasurementLineModel distanceModel,
        string canonicalModel,
        out GeoMeasurementEvaluationResult result,
        out string error)
    {
        result = default;
        var c1 = c1Prim.Circle;
        var c2 = c2Prim.Circle;

        var dx = c2.CenterX - c1.CenterX;
        var dy = c2.CenterY - c1.CenterY;
        var d = SafeHypot(dx, dy);
        var rSum = c1.Radius + c2.Radius;
        var rDiff = Math.Abs(c1.Radius - c2.Radius);
        var maxDist = d + rSum;

        if (!double.IsFinite(d) || !double.IsFinite(rSum) || !double.IsFinite(maxDist))
        {
            return Fail("[DegenerateGeometry] Circle-Circle distance or radius sum overflowed finite double bounds.", out error);
        }

        var globalScale = Math.Max(
            Math.Max(Math.Abs(c1.CenterX), Math.Abs(c1.CenterY)) + c1.Radius,
            Math.Max(Math.Abs(c2.CenterX), Math.Abs(c2.CenterY)) + c2.Radius);
        var tol = ComputeAdaptiveTolerance(globalScale);

        double distance;
        string relation;
        Position intersection1 = NoIntersection;
        Position intersection2 = NoIntersection;
        int intersectionCount = 0;
        GeoMeasurementPoint2D closest1;
        GeoMeasurementPoint2D closest2;

        var combinedVar =
            (c1Prim.PositionSigmaPx * c1Prim.PositionSigmaPx) +
            (c1Prim.RadiusSigmaPx * c1Prim.RadiusSigmaPx) +
            (c2Prim.PositionSigmaPx * c2Prim.PositionSigmaPx) +
            (c2Prim.RadiusSigmaPx * c2Prim.RadiusSigmaPx);
        var fullRadialSigma = Math.Sqrt(Math.Max(0.0, combinedVar));
        double uncertaintyPx;

        if (d <= tol && rDiff <= tol)
        {
            // 同心等半径重合圆（优先于外切判定，防止小半径圆在 rSum <= tol 时被误判为外切并输出圆心为切点）
            distance = 0.0;
            relation = "Coincident";
            closest1 = new GeoMeasurementPoint2D(c1.CenterX + c1.Radius, c1.CenterY);
            closest2 = new GeoMeasurementPoint2D(c2.CenterX + c2.Radius, c2.CenterY);
            uncertaintyPx = 0.5 * fullRadialSigma;
        }
        else if (d > rSum + tol)
        {
            // 外离
            distance = NormalizeZero(d - rSum);
            relation = "Separated";
            var ux = dx / d;
            var uy = dy / d;
            closest1 = new GeoMeasurementPoint2D(c1.CenterX + (c1.Radius * ux), c1.CenterY + (c1.Radius * uy));
            closest2 = new GeoMeasurementPoint2D(c2.CenterX - (c2.Radius * ux), c2.CenterY - (c2.Radius * uy));
            uncertaintyPx = fullRadialSigma;
        }
        else if (d < rDiff - tol)
        {
            // 内含（严格无公共点，边界净间隙为 |R1 - R2| - d）
            distance = NormalizeZero(rDiff - d);
            relation = "Contained";
            if (d > tol)
            {
                var ux = dx / d;
                var uy = dy / d;
                if (c1.Radius > c2.Radius)
                {
                    closest1 = new GeoMeasurementPoint2D(c1.CenterX + (c1.Radius * ux), c1.CenterY + (c1.Radius * uy));
                    closest2 = new GeoMeasurementPoint2D(c2.CenterX + (c2.Radius * ux), c2.CenterY + (c2.Radius * uy));
                }
                else
                {
                    closest1 = new GeoMeasurementPoint2D(c1.CenterX - (c1.Radius * ux), c1.CenterY - (c1.Radius * uy));
                    closest2 = new GeoMeasurementPoint2D(c2.CenterX - (c2.Radius * ux), c2.CenterY - (c2.Radius * uy));
                }
            }
            else
            {
                closest1 = new GeoMeasurementPoint2D(c1.CenterX + c1.Radius, c1.CenterY);
                closest2 = new GeoMeasurementPoint2D(c2.CenterX + c2.Radius, c2.CenterY);
            }

            uncertaintyPx = fullRadialSigma;
        }
        else if (Math.Abs(d - rSum) <= tol && Math.Abs(d - rSum) <= Math.Abs(d - rDiff))
        {
            // 外切（双向均值对称切点）
            distance = 0.0;
            relation = "Tangent";
            var (ux, uy) = d > MinAbsolutePrimitiveExtent ? (dx / d, dy / d) : (1.0, 0.0);
            var p1x = c1.CenterX + (c1.Radius * ux);
            var p1y = c1.CenterY + (c1.Radius * uy);
            var p2x = c2.CenterX - (c2.Radius * ux);
            var p2y = c2.CenterY - (c2.Radius * uy);
            var tangent = new GeoMeasurementPoint2D(SymmetricMidpoint(p1x, p2x), SymmetricMidpoint(p1y, p2y));
            intersection1 = tangent.ToPosition();
            intersectionCount = 1;
            closest1 = tangent;
            closest2 = tangent;
            uncertaintyPx = 0.5 * fullRadialSigma;
        }
        else if (Math.Abs(d - rDiff) <= tol)
        {
            // 内切（双向均值对称切点）
            distance = 0.0;
            relation = "Tangent";
            var (ux, uy) = d > MinAbsolutePrimitiveExtent ? (dx / d, dy / d) : (1.0, 0.0);
            double p1x, p1y, p2x, p2y;
            if (c1.Radius >= c2.Radius)
            {
                p1x = c1.CenterX + (c1.Radius * ux);
                p1y = c1.CenterY + (c1.Radius * uy);
                p2x = c2.CenterX + (c2.Radius * ux);
                p2y = c2.CenterY + (c2.Radius * uy);
            }
            else
            {
                p1x = c1.CenterX - (c1.Radius * ux);
                p1y = c1.CenterY - (c1.Radius * uy);
                p2x = c2.CenterX - (c2.Radius * ux);
                p2y = c2.CenterY - (c2.Radius * uy);
            }

            var tangent = new GeoMeasurementPoint2D(SymmetricMidpoint(p1x, p2x), SymmetricMidpoint(p1y, p2y));
            intersection1 = tangent.ToPosition();
            intersectionCount = 1;
            closest1 = tangent;
            closest2 = tangent;
            uncertaintyPx = 0.5 * fullRadialSigma;
        }
        else
        {
            // 双点相交：以两圆心对称中点 M 为基点，m = (R1 - R2)*(R1 + R2)/(2*d)，配合 Kahan 排序 Heron 公式防细长三角形抵消
            distance = 0.0;
            relation = "Intersecting";
            var ux = dx / d;
            var uy = dy / d;

            var midX = SymmetricMidpoint(c1.CenterX, c2.CenterX);
            var midY = SymmetricMidpoint(c1.CenterY, c2.CenterY);
            var mOffset = ((0.5 * (c1.Radius - c2.Radius)) / d) * rSum;
            var radX = midX + (mOffset * ux);
            var radY = midY + (mOffset * uy);

            var h = ComputeKahanTriangleAltitude(c1.Radius, c2.Radius, d);
            var rx = -uy * h;
            var ry = ux * h;

            var pt1 = new GeoMeasurementPoint2D(radX + rx, radY + ry);
            var pt2 = new GeoMeasurementPoint2D(radX - rx, radY - ry);
            intersection1 = pt1.ToPosition();
            intersection2 = pt2.ToPosition();
            intersectionCount = 2;
            closest1 = pt1;
            closest2 = pt1;
            uncertaintyPx = 0.0;
        }

        var confidence = ComputeConfidence(uncertaintyPx);
        result = new GeoMeasurementEvaluationResult(
            Distance: distance,
            CenterDistance: NormalizeZero(d),
            MaxDistance: NormalizeZero(maxDist),
            Angle: 0.0,
            Intersection1: intersection1,
            Intersection2: intersection2,
            IntersectionCount: intersectionCount,
            ClosestPoint1: closest1.ToPosition(),
            ClosestPoint2: closest2.ToPosition(),
            MeasureType: "Circle-Circle",
            DistanceModel: distanceModel,
            CanonicalDistanceModel: canonicalModel,
            DistanceUnit: DefaultDistanceUnit,
            DistanceMeaning: "BoundaryGap",
            Relation: relation,
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            Element1: c1Prim,
            Element2: c2Prim);
        error = string.Empty;
        return true;
    }

    private static double ComputeChordHalfLength(double radius, double dPerp)
    {
        var diff = radius - dPerp;
        if (diff <= 0.0 || radius <= 0.0)
        {
            return 0.0;
        }

        // sqrt((R - d) * (R + d)) = R * sqrt((R - d) / R * (1 + d / R))
        // 既保留 d ≈ R 时 R - d 精确差值，又消除 R >= 1e155 时的平方上溢与极小半径下溢。
        return radius * Math.Sqrt((diff / radius) * (1.0 + (dPerp / radius)));
    }

    private static double ComputeKahanTriangleAltitude(double a, double b, double baseLength)
    {
        double x = a, y = b, z = baseLength;
        if (x < y) (x, y) = (y, x);
        if (y < z) (y, z) = (z, y);
        if (x < y) (x, y) = (y, x);

        if (x <= 0.0 || baseLength <= 0.0)
        {
            return 0.0;
        }

        // 采用 2 的幂次指数平移 Math.ScaleB(..., -exp) 将最大边 x 零尾数舍入缩放到 [1, 2)，
        // 既完整保留 Kahan 排序 Heron 公式防细长三角形抵消，又彻底消除 a,b,d >= 1e78 时四因子乘积上溢与极小尺度下溢。
        var exp = Math.ILogB(x);
        var sx = Math.ScaleB(x, -exp);
        var sy = Math.ScaleB(y, -exp);
        var sz = Math.ScaleB(z, -exp);
        var sb = Math.ScaleB(baseLength, -exp);
        if (sb <= 0.0)
        {
            return x == y ? ComputeChordHalfLength(x, 0.5 * baseLength) : 0.0;
        }

        var t1 = sx + (sy + sz);
        var t2 = sz - (sx - sy);
        var t3 = sz + (sx - sy);
        var t4 = sx + (sy - sz);
        if (t2 <= 0.0 || t4 <= 0.0)
        {
            return 0.0;
        }

        var scaledFourArea = Math.Sqrt(Math.Max(0.0, t1 * t4)) * Math.Sqrt(Math.Max(0.0, t2 * t3));
        var scaledAltitude = scaledFourArea / (2.0 * sb);
        return Math.ScaleB(scaledAltitude, exp);
    }

    private static bool IsFiniteEvaluationResult(in GeoMeasurementEvaluationResult result)
    {
        if (!double.IsFinite(result.Distance) ||
            !double.IsFinite(result.CenterDistance) ||
            (result.MaxDistance.HasValue && !double.IsFinite(result.MaxDistance.Value)) ||
            !double.IsFinite(result.Angle) ||
            !double.IsFinite(result.UncertaintyPx) ||
            !double.IsFinite(result.Confidence) ||
            result.ClosestPoint1 is null ||
            result.ClosestPoint2 is null ||
            !double.IsFinite(result.ClosestPoint1.X) ||
            !double.IsFinite(result.ClosestPoint1.Y) ||
            !double.IsFinite(result.ClosestPoint2.X) ||
            !double.IsFinite(result.ClosestPoint2.Y))
        {
            return false;
        }

        if (result.IntersectionCount >= 1 &&
            (result.Intersection1 is null ||
             !double.IsFinite(result.Intersection1.X) ||
             !double.IsFinite(result.Intersection1.Y)))
        {
            return false;
        }

        if (result.IntersectionCount >= 2 &&
            (result.Intersection2 is null ||
             !double.IsFinite(result.Intersection2.X) ||
             !double.IsFinite(result.Intersection2.Y)))
        {
            return false;
        }

        return true;
    }

    private static List<GeoMeasurementPoint2D> SolveSegmentCircleContactsLocal(
        double qAx,
        double qAy,
        double rA,
        double qBx,
        double qBy,
        double rB,
        double ux,
        double uy,
        double len,
        double footLocalX,
        double footLocalY,
        double dPerp,
        double radius,
        double tol,
        double centerX,
        double centerY)
    {
        var contacts = new List<(double S, GeoMeasurementPoint2D WorldPt)>(2);
        var rawMergeTol = Math.Max(tol, 1e-9 * Math.Max(radius, Math.Min(1.0, len)));
        var mergeTol = radius > 0.0 ? Math.Min(rawMergeTol, radius * 0.25) : rawMergeTol;

        if (dPerp >= radius - tol)
        {
            var projFootFromA = ((footLocalX - qAx) * ux) + ((footLocalY - qAy) * uy);
            if (projFootFromA >= -tol && projFootFromA <= len + tol && Math.Abs(dPerp - radius) <= tol)
            {
                var clampedS = Math.Clamp(projFootFromA, 0.0, len);
                var lx = qAx + (clampedS * ux);
                var ly = qAy + (clampedS * uy);
                var rLocal = SafeHypot(lx, ly);
                var (wx, wy) = RadialUnitOrDefault(lx, ly, rLocal, -uy, ux);
                var midR = SymmetricMidpoint(rLocal, radius);
                AddUniqueContact(
                    contacts,
                    clampedS,
                    new GeoMeasurementPoint2D(centerX + (midR * wx), centerY + (midR * wy)),
                    mergeTol);
            }

            if (Math.Abs(rA - radius) <= tol)
            {
                AddUniqueContact(contacts, 0.0, new GeoMeasurementPoint2D(centerX + qAx, centerY + qAy), mergeTol);
            }

            if (Math.Abs(rB - radius) <= tol)
            {
                AddUniqueContact(contacts, len, new GeoMeasurementPoint2D(centerX + qBx, centerY + qBy), mergeTol);
            }
        }
        else
        {
            var h = ComputeChordHalfLength(radius, dPerp);
            Span<double> signs = [-1.0, 1.0];
            foreach (var sign in signs)
            {
                var candX = footLocalX + (sign * h * ux);
                var candY = footLocalY + (sign * h * uy);
                var afterStart = ((candX - qAx) * ux) + ((candY - qAy) * uy);
                var beforeEnd = ((qBx - candX) * ux) + ((qBy - candY) * uy);

                if (afterStart >= 0.0 && beforeEnd >= 0.0)
                {
                    AddUniqueContact(
                        contacts,
                        afterStart,
                        new GeoMeasurementPoint2D(centerX + candX, centerY + candY),
                        mergeTol);
                }
                else if (afterStart < 0.0 && Math.Abs(rA - radius) <= tol)
                {
                    AddUniqueContact(contacts, 0.0, new GeoMeasurementPoint2D(centerX + qAx, centerY + qAy), mergeTol);
                }
                else if (beforeEnd < 0.0 && Math.Abs(rB - radius) <= tol)
                {
                    AddUniqueContact(contacts, len, new GeoMeasurementPoint2D(centerX + qBx, centerY + qBy), mergeTol);
                }
            }

            if (contacts.Count == 0)
            {
                if (Math.Abs(rA - radius) <= tol)
                {
                    AddUniqueContact(contacts, 0.0, new GeoMeasurementPoint2D(centerX + qAx, centerY + qAy), mergeTol);
                }

                if (Math.Abs(rB - radius) <= tol)
                {
                    AddUniqueContact(contacts, len, new GeoMeasurementPoint2D(centerX + qBx, centerY + qBy), mergeTol);
                }
            }
        }

        contacts.Sort(static (left, right) => left.S.CompareTo(right.S));
        var points = new List<GeoMeasurementPoint2D>(contacts.Count);
        foreach (var item in contacts)
        {
            points.Add(item.WorldPt);
        }

        return points;
    }

    private static void AddUniqueContact(
        List<(double S, GeoMeasurementPoint2D WorldPt)> contacts,
        double s,
        GeoMeasurementPoint2D point,
        double mergeTol)
    {
        for (var i = 0; i < contacts.Count; i++)
        {
            var existing = contacts[i];
            if (SafeHypot(existing.WorldPt.X - point.X, existing.WorldPt.Y - point.Y) <= mergeTol)
            {
                var merged = new GeoMeasurementPoint2D(
                    SymmetricMidpoint(existing.WorldPt.X, point.X),
                    SymmetricMidpoint(existing.WorldPt.Y, point.Y));
                contacts[i] = (SymmetricMidpoint(existing.S, s), merged);
                return;
            }
        }

        contacts.Add((s, point));
    }

    private static void SolveSegmentSegmentLocal(
        GeoMeasurementLine2D local1,
        double len1,
        double u1x,
        double u1y,
        GeoMeasurementLine2D local2,
        double len2,
        double u2x,
        double u2y,
        double signedUnitCross,
        double parallelSinTol,
        double spatialTol,
        double originX,
        double originY,
        out double distance,
        out bool hasIntersection,
        out Position intersection,
        out Position closest1,
        out Position closest2)
    {
        if (Math.Abs(signedUnitCross) > parallelSinTol)
        {
            var dMidX = local2.MidX - local1.MidX;
            var dMidY = local2.MidY - local1.MidY;
            var prelimS1 = ((dMidX * u2y) - (dMidY * u2x)) / signedUnitCross;
            var prelimS2 = ((dMidX * u1y) - (dMidY * u1x)) / signedUnitCross;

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
                var a1 = ((deltaX * u2y) - (deltaY * u2x)) / signedUnitCross;
                var a2 = ((deltaX * u1y) - (deltaY * u1x)) / signedUnitCross;

                if (double.IsFinite(a1) && double.IsFinite(a2))
                {
                    var clampedA1 = useStart1 ? Math.Clamp(a1, 0.0, len1) : Math.Clamp(a1, -len1, 0.0);
                    var clampedA2 = useStart2 ? Math.Clamp(a2, 0.0, len2) : Math.Clamp(a2, -len2, 0.0);
                    var p1x = anchor1X + (clampedA1 * u1x);
                    var p1y = anchor1Y + (clampedA1 * u1y);
                    var p2x = anchor2X + (clampedA2 * u2x);
                    var p2y = anchor2Y + (clampedA2 * u2y);

                    if (SafeHypot(p2x - p1x, p2y - p1y) <= spatialTol)
                    {
                        var ix = SymmetricMidpoint(p1x, p2x) + originX;
                        var iy = SymmetricMidpoint(p1y, p2y) + originY;
                        if (double.IsFinite(ix) && double.IsFinite(iy))
                        {
                            distance = 0.0;
                            hasIntersection = true;
                            intersection = new Position(NormalizeZero(ix), NormalizeZero(iy));
                            closest1 = intersection;
                            closest2 = intersection;
                            return;
                        }
                    }
                }
            }
        }

        // 共线重叠 / 共线端点接触对称检测
        var alignedSign = ((u1x * u2x) + (u1y * u2y)) >= 0.0 ? 1.0 : -1.0;
        var sumTx = u1x + (alignedSign * u2x);
        var sumTy = u1y + (alignedSign * u2y);
        var sumNorm = SafeHypot(sumTx, sumTy);
        var tx = sumNorm > 1e-9 ? sumTx / sumNorm : u1x;
        var ty = sumNorm > 1e-9 ? sumTy / sumNorm : u1y;
        var nx = -ty;
        var ny = tx;

        if (Math.Abs(signedUnitCross) <= Math.Max(1e-7, parallelSinTol * 16.0))
        {
            var n1Start = (local1.StartX * nx) + (local1.StartY * ny);
            var n1End = (local1.EndX * nx) + (local1.EndY * ny);
            var n2Start = (local2.StartX * nx) + (local2.StartY * ny);
            var n2End = (local2.EndX * nx) + (local2.EndY * ny);
            var maxNormalSpread = Math.Max(
                Math.Max(Math.Abs(n2Start - n1Start), Math.Abs(n2End - n1End)),
                Math.Max(Math.Abs(n2Start - n1End), Math.Abs(n2End - n1Start)));

            if (maxNormalSpread <= spatialTol)
            {
                var a0 = (local1.StartX * tx) + (local1.StartY * ty);
                var a1 = (local1.EndX * tx) + (local1.EndY * ty);
                var b0 = (local2.StartX * tx) + (local2.StartY * ty);
                var b1 = (local2.EndX * tx) + (local2.EndY * ty);
                var overlapLow = Math.Max(Math.Min(a0, a1), Math.Min(b0, b1));
                var overlapHigh = Math.Min(Math.Max(a0, a1), Math.Max(b0, b1));

                if (overlapLow <= overlapHigh + spatialTol)
                {
                    var sMid = SymmetricMidpoint(overlapLow, overlapHigh);
                    var nMid = 0.25 * (n1Start + n1End + n2Start + n2End);
                    var ix = (sMid * tx) + (nMid * nx) + originX;
                    var iy = (sMid * ty) + (nMid * ny) + originY;
                    if (double.IsFinite(ix) && double.IsFinite(iy))
                    {
                        distance = 0.0;
                        hasIntersection = true;
                        intersection = new Position(NormalizeZero(ix), NormalizeZero(iy));
                        closest1 = intersection;
                        closest2 = intersection;
                        return;
                    }
                }
            }
        }

        // 不相交有界线段：评估全部 4 端点到对侧线段投影，对并列最优候选做对称凸平均
        var f1StartOn2 = ProjectPointToSegmentLocal(local1.StartX, local1.StartY, local2);
        var f1EndOn2 = ProjectPointToSegmentLocal(local1.EndX, local1.EndY, local2);
        var f2StartOn1 = ProjectPointToSegmentLocal(local2.StartX, local2.StartY, local1);
        var f2EndOn1 = ProjectPointToSegmentLocal(local2.EndX, local2.EndY, local1);

        var d1 = SafeHypot(local1.StartX - f1StartOn2.X, local1.StartY - f1StartOn2.Y);
        var d2 = SafeHypot(local1.EndX - f1EndOn2.X, local1.EndY - f1EndOn2.Y);
        var d3 = SafeHypot(f2StartOn1.X - local2.StartX, f2StartOn1.Y - local2.StartY);
        var d4 = SafeHypot(f2EndOn1.X - local2.EndX, f2EndOn1.Y - local2.EndY);

        var minDist = Math.Min(Math.Min(d1, d2), Math.Min(d3, d4));
        var tieTol = 1e-11 * Math.Max(1.0, minDist);
        double sumP1X = 0.0, sumP1Y = 0.0, sumP2X = 0.0, sumP2Y = 0.0;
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

        if (minDist <= spatialTol)
        {
            var ix = SymmetricMidpoint(c1x, c2x);
            var iy = SymmetricMidpoint(c1y, c2y);
            distance = 0.0;
            hasIntersection = true;
            intersection = new Position(NormalizeZero(ix), NormalizeZero(iy));
            closest1 = intersection;
            closest2 = intersection;
            return;
        }

        distance = NormalizeZero(minDist);
        hasIntersection = false;
        intersection = NoIntersection;
        closest1 = new Position(NormalizeZero(c1x), NormalizeZero(c1y));
        closest2 = new Position(NormalizeZero(c2x), NormalizeZero(c2y));
    }

    private static bool SolveInfiniteLineLineLocal(
        GeoMeasurementLine2D local1,
        double u1x,
        double u1y,
        GeoMeasurementLine2D local2,
        double u2x,
        double u2y,
        double signedUnitCross,
        bool isParallel,
        double spatialTol,
        double originX,
        double originY,
        out double distance,
        out Position intersection,
        out int intersectionCount,
        out Position closest1,
        out Position closest2,
        out string relation,
        out string error)
    {
        error = string.Empty;
        if (!isParallel)
        {
            var dMidX = local2.MidX - local1.MidX;
            var dMidY = local2.MidY - local1.MidY;
            var s1 = ((dMidX * u2y) - (dMidY * u2x)) / signedUnitCross;
            var s2 = ((dMidX * u1y) - (dMidY * u1x)) / signedUnitCross;
            if (!double.IsFinite(s1) || !double.IsFinite(s2))
            {
                distance = 0.0;
                intersection = NoIntersection;
                intersectionCount = 0;
                closest1 = default!;
                closest2 = default!;
                relation = string.Empty;
                return Fail("[DegenerateGeometry] InfiniteLine intersection overflowed finite double bounds.", out error);
            }

            var p1x = local1.MidX + (s1 * u1x);
            var p1y = local1.MidY + (s1 * u1y);
            var p2x = local2.MidX + (s2 * u2x);
            var p2y = local2.MidY + (s2 * u2y);
            var ix = SymmetricMidpoint(p1x, p2x) + originX;
            var iy = SymmetricMidpoint(p1y, p2y) + originY;
            if (!double.IsFinite(ix) || !double.IsFinite(iy))
            {
                distance = 0.0;
                intersection = NoIntersection;
                intersectionCount = 0;
                closest1 = default!;
                closest2 = default!;
                relation = string.Empty;
                return Fail("[DegenerateGeometry] InfiniteLine world intersection overflowed finite double bounds.", out error);
            }

            distance = 0.0;
            intersection = new Position(NormalizeZero(ix), NormalizeZero(iy));
            intersectionCount = 1;
            closest1 = intersection;
            closest2 = intersection;
            relation = "Intersecting";
            return true;
        }

        // 平行或共线无限直线：采用双向对称中点正交垂距均值 0.5*(d(M1, L2) + d(M2, L1))
        var perpDist = ComputeSymmetricInfiniteParallelDistanceLocal(local1, u1x, u1y, local2, u2x, u2y);
        var foot1On2 = ProjectPointToInfiniteLineLocal(local1.MidX, local1.MidY, local2.MidX, local2.MidY, u2x, u2y);
        var foot2On1 = ProjectPointToInfiniteLineLocal(local2.MidX, local2.MidY, local1.MidX, local1.MidY, u1x, u1y);

        closest1 = new Position(
            NormalizeZero(SymmetricMidpoint(local1.MidX, foot2On1.X) + originX),
            NormalizeZero(SymmetricMidpoint(local1.MidY, foot2On1.Y) + originY));
        closest2 = new Position(
            NormalizeZero(SymmetricMidpoint(foot1On2.X, local2.MidX) + originX),
            NormalizeZero(SymmetricMidpoint(foot1On2.Y, local2.MidY) + originY));

        intersection = NoIntersection;
        intersectionCount = 0;

        if (perpDist <= spatialTol)
        {
            distance = 0.0;
            relation = "Collinear";
        }
        else
        {
            distance = NormalizeZero(perpDist);
            relation = "Separated";
        }

        return true;
    }

    private static double ComputeSymmetricInfiniteParallelDistanceLocal(
        GeoMeasurementLine2D local1,
        double u1x,
        double u1y,
        GeoMeasurementLine2D local2,
        double u2x,
        double u2y)
    {
        var dMidX = local2.MidX - local1.MidX;
        var dMidY = local2.MidY - local1.MidY;
        var distMid1ToLine2 = Math.Abs((dMidX * u2y) - (dMidY * u2x));
        var distMid2ToLine1 = Math.Abs((dMidX * u1y) - (dMidY * u1x));
        return 0.5 * (distMid1ToLine2 + distMid2ToLine1);
    }

    private static (double X, double Y) ProjectPointToSegmentLocal(double px, double py, GeoMeasurementLine2D seg)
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
        double anchorX,
        double anchorY,
        double ux,
        double uy)
    {
        var proj = ((px - anchorX) * ux) + ((py - anchorY) * uy);
        return (anchorX + (proj * ux), anchorY + (proj * uy));
    }

    private static double PropagateLineLineUncertaintyLocal(
        GeoMeasurementLine2D local1,
        double sigma1Px,
        GeoMeasurementLine2D local2,
        double sigma2Px,
        GeoMeasurementLineModel model,
        bool isParallelInfinite,
        double parallelSinTol,
        double spatialTol,
        double baseDistance)
    {
        if (model == GeoMeasurementLineModel.InfiniteLine && !isParallelInfinite)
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
            var jacobianSpatialTol = Math.Min(spatialTol, step * 0.05);

            coords[i] = original + step;
            var fPlus = EvaluateLineLineDistanceForJacobianLocal(
                new GeoMeasurementLine2D(coords[0], coords[1], coords[2], coords[3]),
                new GeoMeasurementLine2D(coords[4], coords[5], coords[6], coords[7]),
                model,
                parallelSinTol,
                jacobianSpatialTol);

            coords[i] = original - step;
            var fMinus = EvaluateLineLineDistanceForJacobianLocal(
                new GeoMeasurementLine2D(coords[0], coords[1], coords[2], coords[3]),
                new GeoMeasurementLine2D(coords[4], coords[5], coords[6], coords[7]),
                model,
                parallelSinTol,
                jacobianSpatialTol);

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

        return Math.Sqrt(Math.Max(0.0, variance));
    }

    private static double EvaluateLineLineDistanceForJacobianLocal(
        GeoMeasurementLine2D l1,
        GeoMeasurementLine2D l2,
        GeoMeasurementLineModel model,
        double parallelSinTol,
        double spatialTol)
    {
        var len1 = l1.Length;
        var len2 = l2.Length;
        if (!double.IsFinite(len1) || len1 <= MinAbsolutePrimitiveExtent * 0.1 ||
            !double.IsFinite(len2) || len2 <= MinAbsolutePrimitiveExtent * 0.1)
        {
            return double.NaN;
        }

        var u1x = l1.DeltaX / len1;
        var u1y = l1.DeltaY / len1;
        var u2x = l2.DeltaX / len2;
        var u2y = l2.DeltaY / len2;

        if (model == GeoMeasurementLineModel.InfiniteLine)
        {
            return ComputeSymmetricInfiniteParallelDistanceLocal(l1, u1x, u1y, l2, u2x, u2y);
        }

        var signedCross = (u1x * u2y) - (u1y * u2x);
        SolveSegmentSegmentLocal(
            l1,
            len1,
            u1x,
            u1y,
            l2,
            len2,
            u2x,
            u2y,
            signedCross,
            parallelSinTol,
            spatialTol,
            0.0,
            0.0,
            out var dist,
            out _,
            out _,
            out _,
            out _);
        return dist;
    }

    private static double PropagateLineCircleUncertaintyLocal(
        GeoMeasurementLine2D localLine,
        double lineSigmaPx,
        double radius,
        double centerSigmaPx,
        double radiusSigmaPx,
        GeoMeasurementLineModel model,
        double tol,
        double baseDistance)
    {
        Span<double> coords =
        [
            localLine.StartX, localLine.StartY, localLine.EndX, localLine.EndY,
            0.0, 0.0, radius
        ];
        Span<double> sigmas =
        [
            lineSigmaPx, lineSigmaPx, lineSigmaPx, lineSigmaPx,
            centerSigmaPx, centerSigmaPx, radiusSigmaPx
        ];

        var variance = 0.0;
        for (var i = 0; i < 7; i++)
        {
            var sigma = sigmas[i];
            if (!double.IsFinite(sigma) || sigma <= 0.0)
            {
                continue;
            }

            var original = coords[i];
            var step = Math.Max(1e-5, Math.Abs(original) * 1e-5);
            if (i == 6 && original - step <= 0.0)
            {
                step = original * 0.25;
            }

            if (step <= 0.0)
            {
                continue;
            }

            var jacobianTol = Math.Min(tol, step * 0.05);

            coords[i] = original + step;
            var fPlus = EvaluateLineCircleGapLocal(
                coords[0] - coords[4],
                coords[1] - coords[5],
                coords[2] - coords[4],
                coords[3] - coords[5],
                coords[6],
                model,
                jacobianTol);

            coords[i] = original - step;
            var fMinus = EvaluateLineCircleGapLocal(
                coords[0] - coords[4],
                coords[1] - coords[5],
                coords[2] - coords[4],
                coords[3] - coords[5],
                coords[6],
                model,
                jacobianTol);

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

        return Math.Sqrt(Math.Max(0.0, variance));
    }

    private static double EvaluateLineCircleGapLocal(
        double qAx,
        double qAy,
        double qBx,
        double qBy,
        double radius,
        GeoMeasurementLineModel model,
        double tol)
    {
        var vx = qBx - qAx;
        var vy = qBy - qAy;
        var len = SafeHypot(vx, vy);
        if (!double.IsFinite(len) || len <= MinAbsolutePrimitiveExtent * 0.1 || !double.IsFinite(radius) || radius <= 0.0)
        {
            return double.NaN;
        }

        var ux = vx / len;
        var uy = vy / len;
        var rA = SafeHypot(qAx, qAy);
        var rB = SafeHypot(qBx, qBy);

        double rawT;
        double dPerp;
        if (rA <= rB)
        {
            rawT = -((qAx * ux) + (qAy * uy)) / len;
            dPerp = Math.Abs((ux * qAy) - (uy * qAx));
        }
        else
        {
            rawT = 1.0 - (((qBx * ux) + (qBy * uy)) / len);
            dPerp = Math.Abs((ux * qBy) - (uy * qBx));
        }

        if (model == GeoMeasurementLineModel.InfiniteLine)
        {
            return dPerp > radius + tol ? dPerp - radius : 0.0;
        }

        var rMin = rawT <= 0.0 ? rA : (rawT >= 1.0 ? rB : dPerp);
        var rMax = Math.Max(rA, rB);
        if (rMin > radius + tol)
        {
            return rMin - radius;
        }

        if (rMax < radius - tol)
        {
            return radius - rMax;
        }

        return 0.0;
    }

    private static (double X, double Y) RadialUnitOrDefault(
        double dx,
        double dy,
        double norm,
        double fallbackX,
        double fallbackY)
    {
        if (double.IsFinite(norm) && norm > MinAbsolutePrimitiveExtent)
        {
            return (dx / norm, dy / norm);
        }

        var fNorm = SafeHypot(fallbackX, fallbackY);
        return fNorm > 0.0 ? (fallbackX / fNorm, fallbackY / fNorm) : (1.0, 0.0);
    }

    private static bool ValidatePrimitiveGeometry(GeoMeasurementPrimitive primitive, string portName, out string error)
    {
        error = string.Empty;
        switch (primitive.Kind)
        {
            case GeoMeasurementPrimitiveKind.Point:
                if (!double.IsFinite(primitive.Point.X) || !double.IsFinite(primitive.Point.Y))
                {
                    return Fail($"[DegenerateGeometry] Point '{portName}' contains non-finite coordinates.", out error);
                }

                return true;

            case GeoMeasurementPrimitiveKind.Line:
            {
                var line = primitive.Line;
                if (!double.IsFinite(line.StartX) || !double.IsFinite(line.StartY) ||
                    !double.IsFinite(line.EndX) || !double.IsFinite(line.EndY))
                {
                    return Fail($"[DegenerateGeometry] Line '{portName}' contains non-finite coordinates.", out error);
                }

                var len = line.Length;
                var lineScale = ComputeLineCoordScale(line);
                var minAllowedLen = Math.Max(MinAbsolutePrimitiveExtent, 64.0 * DoubleMachineEpsilon * lineScale);
                if (!double.IsFinite(len) || len <= minAllowedLen)
                {
                    return Fail($"[DegenerateGeometry] Line '{portName}' is zero-length or degenerate relative to coordinate scale.", out error);
                }

                return true;
            }

            case GeoMeasurementPrimitiveKind.Circle:
            {
                var circle = primitive.Circle;
                if (!double.IsFinite(circle.CenterX) || !double.IsFinite(circle.CenterY) || !double.IsFinite(circle.Radius))
                {
                    return Fail($"[DegenerateGeometry] Circle '{portName}' contains non-finite center or radius.", out error);
                }

                var centerScale = Math.Max(Math.Abs(circle.CenterX), Math.Abs(circle.CenterY));
                var minRepresentableRadius = centerScale > 0.0 ? 4.0 * DoubleMachineEpsilon * centerScale : 0.0;
                if (circle.Radius <= 0.0 || circle.Radius <= minRepresentableRadius)
                {
                    return Fail($"[DegenerateGeometry] Circle '{portName}' radius must be positive and representable at its center scale.", out error);
                }

                return true;
            }

            default:
                return Fail($"Unsupported primitive kind on '{portName}'.", out error);
        }
    }

    private static double ComputeLineCoordScale(GeoMeasurementLine2D line) =>
        Math.Max(
            Math.Max(Math.Abs(line.StartX), Math.Abs(line.StartY)),
            Math.Max(Math.Abs(line.EndX), Math.Abs(line.EndY)));

    private static bool TryParseDictionaryAuto(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        if (map.Count == 0)
        {
            return Fail($"Input '{portName}' dictionary cannot be empty.", out error);
        }

        var hasLineKeys = HasAnyKey(map, "StartX", "StartY", "EndX", "EndY", "X1", "Y1", "X2", "Y2", "Start", "End", "P1", "P2");
        var hasExplicitCircleKeys = HasAnyKey(map, "CenterX", "CenterY", "Radius", "Center");
        var hasXYKeys = map.ContainsKey("X") || map.ContainsKey("Y");

        if ((hasLineKeys && hasExplicitCircleKeys) ||
            (hasLineKeys && hasXYKeys))
        {
            return Fail($"Input '{portName}' dictionary contains conflicting cross-primitive geometry keys.", out error);
        }

        if (hasExplicitCircleKeys)
        {
            return TryParseCircleMap(map, portName, out primitive, out error);
        }

        if (hasLineKeys)
        {
            return TryParseLineMap(map, portName, out primitive, out error);
        }

        if (hasXYKeys)
        {
            return TryParsePointMap(map, portName, allowAmbiguousCircleShortKeys: true, out primitive, out error);
        }

        return Fail($"Input '{portName}' dictionary does not match Point, Line, or Circle schema.", out error);
    }

    private static bool TryParsePointStrict(
        object raw,
        string portName,
        bool allowAmbiguousCircleShortKeys,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        error = string.Empty;

        switch (raw)
        {
            case GeoMeasurementPrimitive { Kind: GeoMeasurementPrimitiveKind.Point } p:
                primitive = p;
                return ValidatePrimitiveGeometry(primitive, portName, out error);

            case GeoMeasurementPoint2D exactPt:
                return BuildValidatedPoint(exactPt.X, exactPt.Y, EstimateCoordSigma(exactPt.X, exactPt.Y), portName, out primitive, out error);

            case Position pos:
                return BuildValidatedPoint(pos.X, pos.Y, EstimateCoordSigma(pos.X, pos.Y), portName, out primitive, out error);

            case Point2d pt2d:
                return BuildValidatedPoint(pt2d.X, pt2d.Y, EstimateCoordSigma(pt2d.X, pt2d.Y), portName, out primitive, out error);

            case Point2f pt2f:
                if (!float.IsFinite(pt2f.X) || !float.IsFinite(pt2f.Y))
                {
                    return Fail($"[DegenerateGeometry] Point '{portName}' contains non-finite coordinates.", out error);
                }

                return BuildValidatedPoint(pt2f.X, pt2f.Y, EstimateCoordSigma(pt2f.X, pt2f.Y), portName, out primitive, out error);

            case Vector2 vec2:
                if (!float.IsFinite(vec2.X) || !float.IsFinite(vec2.Y))
                {
                    return Fail($"[DegenerateGeometry] Point '{portName}' contains non-finite coordinates.", out error);
                }

                return BuildValidatedPoint(vec2.X, vec2.Y, EstimateCoordSigma(vec2.X, vec2.Y), portName, out primitive, out error);

            case Point ptInt:
                return BuildValidatedPoint(ptInt.X, ptInt.Y, 0.5, portName, out primitive, out error);

            case ValueTuple<double, double> vtDouble:
                return BuildValidatedPoint(vtDouble.Item1, vtDouble.Item2, EstimateCoordSigma(vtDouble.Item1, vtDouble.Item2), portName, out primitive, out error);

            case ValueTuple<float, float> vtFloat:
                if (!float.IsFinite(vtFloat.Item1) || !float.IsFinite(vtFloat.Item2))
                {
                    return Fail($"[DegenerateGeometry] Point '{portName}' contains non-finite coordinates.", out error);
                }

                return BuildValidatedPoint(vtFloat.Item1, vtFloat.Item2, EstimateCoordSigma(vtFloat.Item1, vtFloat.Item2), portName, out primitive, out error);

            case ValueTuple<int, int> vtInt:
                return BuildValidatedPoint(vtInt.Item1, vtInt.Item2, 0.5, portName, out primitive, out error);

            case ValueTuple<long, long> vtLong:
                return BuildValidatedPoint(vtLong.Item1, vtLong.Item2, 0.5, portName, out primitive, out error);

            case ValueTuple<decimal, decimal> vtDec:
                return BuildValidatedPoint((double)vtDec.Item1, (double)vtDec.Item2, EstimateCoordSigma((double)vtDec.Item1, (double)vtDec.Item2), portName, out primitive, out error);

            case Tuple<double, double> tupDouble:
                return BuildValidatedPoint(tupDouble.Item1, tupDouble.Item2, EstimateCoordSigma(tupDouble.Item1, tupDouble.Item2), portName, out primitive, out error);

            case Tuple<float, float> tupFloat:
                if (!float.IsFinite(tupFloat.Item1) || !float.IsFinite(tupFloat.Item2))
                {
                    return Fail($"[DegenerateGeometry] Point '{portName}' contains non-finite coordinates.", out error);
                }

                return BuildValidatedPoint(tupFloat.Item1, tupFloat.Item2, EstimateCoordSigma(tupFloat.Item1, tupFloat.Item2), portName, out primitive, out error);

            case Tuple<int, int> tupInt:
                return BuildValidatedPoint(tupInt.Item1, tupInt.Item2, 0.5, portName, out primitive, out error);

            case Tuple<long, long> tupLong:
                return BuildValidatedPoint(tupLong.Item1, tupLong.Item2, 0.5, portName, out primitive, out error);

            case JsonElement jsonElement:
                if (jsonElement.ValueKind != JsonValueKind.Object)
                {
                    return Fail($"Input '{portName}' JSON point payload must be an object with X and Y fields.", out error);
                }

                return TryExtractJsonMap(jsonElement, portName, out var jsonMap, out error) &&
                       TryParsePointMap(jsonMap, portName, allowAmbiguousCircleShortKeys, out primitive, out error);
        }

        if (TryExtractNormalizedMap(raw, portName, out var map, out var mapError))
        {
            return TryParsePointMap(map, portName, allowAmbiguousCircleShortKeys, out primitive, out error);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        return Fail($"Input '{portName}' is not a valid Point geometry payload.", out error);
    }

    private static bool TryParsePointMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        bool allowAmbiguousCircleShortKeys,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        if (map.Count == 0)
        {
            return Fail($"Input '{portName}' point dictionary cannot be empty.", out error);
        }

        if (HasAnyKey(map, "StartX", "StartY", "EndX", "EndY", "X1", "Y1", "X2", "Y2", "CenterX", "CenterY", "Radius"))
        {
            return Fail($"Input '{portName}' point dictionary contains conflicting Line/Circle coordinate keys.", out error);
        }

        if (!allowAmbiguousCircleShortKeys && map.ContainsKey("R"))
        {
            return Fail($"Input '{portName}' was specified as Point, but contains Circle radius key 'R'.", out error);
        }

        if (!TryReadRequiredDoubleField(map, "X", portName, out var x, out error) ||
            !TryReadRequiredDoubleField(map, "Y", portName, out var y, out error))
        {
            return false;
        }

        return BuildValidatedPoint(x, y, EstimateCoordSigma(x, y), portName, out primitive, out error);
    }

    private static bool BuildValidatedPoint(
        double x,
        double y,
        double sigmaPx,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = GeoMeasurementPrimitive.FromPoint(new GeoMeasurementPoint2D(x, y), sigmaPx);
        return ValidatePrimitiveGeometry(primitive, portName, out error);
    }

    private static bool TryParseLineStrict(
        object raw,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        error = string.Empty;

        switch (raw)
        {
            case GeoMeasurementPrimitive { Kind: GeoMeasurementPrimitiveKind.Line } l:
                primitive = l;
                return ValidatePrimitiveGeometry(primitive, portName, out error);

            case GeoMeasurementLine2D exactLine:
                return BuildValidatedLine(
                    exactLine.StartX,
                    exactLine.StartY,
                    exactLine.EndX,
                    exactLine.EndY,
                    EstimateLineSigma(exactLine.StartX, exactLine.StartY, exactLine.EndX, exactLine.EndY),
                    portName,
                    out primitive,
                    out error);

            case LineData ld:
                if (!float.IsFinite(ld.StartX) || !float.IsFinite(ld.StartY) ||
                    !float.IsFinite(ld.EndX) || !float.IsFinite(ld.EndY))
                {
                    return Fail($"[DegenerateGeometry] Line '{portName}' contains non-finite coordinates.", out error);
                }

                return BuildValidatedLine(
                    ld.StartX,
                    ld.StartY,
                    ld.EndX,
                    ld.EndY,
                    EstimateLineSigma(ld.StartX, ld.StartY, ld.EndX, ld.EndY),
                    portName,
                    out primitive,
                    out error);

            case LineSegmentPoint segPt:
                return BuildValidatedLine(segPt.P1.X, segPt.P1.Y, segPt.P2.X, segPt.P2.Y, 0.5, portName, out primitive, out error);

            case ValueTuple<Position, Position> vtPos:
                return TryBuildLineFromEndpoints(vtPos.Item1, vtPos.Item2, portName, out primitive, out error);

            case ValueTuple<Point2d, Point2d> vtPt2d:
                return TryBuildLineFromEndpoints(vtPt2d.Item1, vtPt2d.Item2, portName, out primitive, out error);

            case ValueTuple<Point2f, Point2f> vtPt2f:
                return TryBuildLineFromEndpoints(vtPt2f.Item1, vtPt2f.Item2, portName, out primitive, out error);

            case ValueTuple<Point, Point> vtPtInt:
                return BuildValidatedLine(vtPtInt.Item1.X, vtPtInt.Item1.Y, vtPtInt.Item2.X, vtPtInt.Item2.Y, 0.5, portName, out primitive, out error);

            case ValueTuple<double, double, double, double> vt4d:
                return BuildValidatedLine(
                    vt4d.Item1,
                    vt4d.Item2,
                    vt4d.Item3,
                    vt4d.Item4,
                    EstimateLineSigma(vt4d.Item1, vt4d.Item2, vt4d.Item3, vt4d.Item4),
                    portName,
                    out primitive,
                    out error);

            case ValueTuple<float, float, float, float> vt4f:
                if (!float.IsFinite(vt4f.Item1) || !float.IsFinite(vt4f.Item2) ||
                    !float.IsFinite(vt4f.Item3) || !float.IsFinite(vt4f.Item4))
                {
                    return Fail($"[DegenerateGeometry] Line '{portName}' contains non-finite coordinates.", out error);
                }

                return BuildValidatedLine(
                    vt4f.Item1,
                    vt4f.Item2,
                    vt4f.Item3,
                    vt4f.Item4,
                    EstimateLineSigma(vt4f.Item1, vt4f.Item2, vt4f.Item3, vt4f.Item4),
                    portName,
                    out primitive,
                    out error);

            case ValueTuple<int, int, int, int> vt4i:
                return BuildValidatedLine(vt4i.Item1, vt4i.Item2, vt4i.Item3, vt4i.Item4, 0.5, portName, out primitive, out error);

            case Tuple<Position, Position> tupPos:
                return TryBuildLineFromEndpoints(tupPos.Item1, tupPos.Item2, portName, out primitive, out error);

            case Tuple<Point2d, Point2d> tupPt2d:
                return TryBuildLineFromEndpoints(tupPt2d.Item1, tupPt2d.Item2, portName, out primitive, out error);

            case Tuple<double, double, double, double> tup4d:
                return BuildValidatedLine(
                    tup4d.Item1,
                    tup4d.Item2,
                    tup4d.Item3,
                    tup4d.Item4,
                    EstimateLineSigma(tup4d.Item1, tup4d.Item2, tup4d.Item3, tup4d.Item4),
                    portName,
                    out primitive,
                    out error);

            case JsonElement jsonElement:
                if (jsonElement.ValueKind != JsonValueKind.Object)
                {
                    return Fail($"Input '{portName}' JSON line payload must be an object with line endpoint coordinates.", out error);
                }

                return TryExtractJsonMap(jsonElement, portName, out var jsonMap, out error) &&
                       TryParseLineMap(jsonMap, portName, out primitive, out error);
        }

        if (TryExtractNormalizedMap(raw, portName, out var map, out var mapError))
        {
            return TryParseLineMap(map, portName, out primitive, out error);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        return Fail($"Input '{portName}' is not a valid Line geometry payload.", out error);
    }

    private static bool TryBuildLineFromEndpoints(
        object? startObj,
        object? endObj,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        if (IsNullPayload(startObj) || IsNullPayload(endObj))
        {
            return Fail($"Input '{portName}' line endpoints cannot be null.", out error);
        }

        if (!TryParsePointStrict(startObj!, $"{portName}.Start", allowAmbiguousCircleShortKeys: false, out var pStart, out error) ||
            !TryParsePointStrict(endObj!, $"{portName}.End", allowAmbiguousCircleShortKeys: false, out var pEnd, out error))
        {
            return false;
        }

        var sigma = Math.Max(pStart.PositionSigmaPx, pEnd.PositionSigmaPx);
        return BuildValidatedLine(pStart.Point.X, pStart.Point.Y, pEnd.Point.X, pEnd.Point.Y, sigma, portName, out primitive, out error);
    }

    private static bool TryParseLineMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        if (map.Count == 0)
        {
            return Fail($"Input '{portName}' line dictionary cannot be empty.", out error);
        }

        if (HasAnyKey(map, "CenterX", "CenterY", "Radius", "R"))
        {
            return Fail($"Input '{portName}' line dictionary contains conflicting Circle keys.", out error);
        }

        var hasStartEnd = HasAnyKey(map, "StartX", "StartY", "EndX", "EndY");
        var hasXY12 = HasAnyKey(map, "X1", "Y1", "X2", "Y2");
        var hasNestedStartEnd = HasAnyKey(map, "Start", "End");
        var hasNestedP1P2 = HasAnyKey(map, "P1", "P2");

        if (hasStartEnd || hasXY12)
        {
            double sx = 0, sy = 0, ex = 0, ey = 0;
            if (hasStartEnd)
            {
                if (!TryReadRequiredDoubleField(map, "StartX", portName, out sx, out error) ||
                    !TryReadRequiredDoubleField(map, "StartY", portName, out sy, out error) ||
                    !TryReadRequiredDoubleField(map, "EndX", portName, out ex, out error) ||
                    !TryReadRequiredDoubleField(map, "EndY", portName, out ey, out error))
                {
                    return false;
                }
            }

            if (hasXY12)
            {
                if (!TryReadRequiredDoubleField(map, "X1", portName, out var x1, out error) ||
                    !TryReadRequiredDoubleField(map, "Y1", portName, out var y1, out error) ||
                    !TryReadRequiredDoubleField(map, "X2", portName, out var x2, out error) ||
                    !TryReadRequiredDoubleField(map, "Y2", portName, out var y2, out error))
                {
                    return false;
                }

                if (hasStartEnd)
                {
                    if (Math.Abs(sx - x1) > 1e-9 || Math.Abs(sy - y1) > 1e-9 ||
                        Math.Abs(ex - x2) > 1e-9 || Math.Abs(ey - y2) > 1e-9)
                    {
                        return Fail($"Input '{portName}' dictionary contains conflicting StartX..EndY and X1..Y2 coordinates.", out error);
                    }
                }
                else
                {
                    sx = x1;
                    sy = y1;
                    ex = x2;
                    ey = y2;
                }
            }

            return BuildValidatedLine(
                sx,
                sy,
                ex,
                ey,
                EstimateLineSigma(sx, sy, ex, ey),
                portName,
                out primitive,
                out error);
        }

        if (hasNestedStartEnd)
        {
            if (!map.TryGetValue("Start", out var sObj) || !map.TryGetValue("End", out var eObj))
            {
                return Fail($"Input '{portName}' dictionary must provide both 'Start' and 'End' endpoints.", out error);
            }

            return TryBuildLineFromEndpoints(sObj, eObj, portName, out primitive, out error);
        }

        if (hasNestedP1P2)
        {
            if (!map.TryGetValue("P1", out var p1Obj) || !map.TryGetValue("P2", out var p2Obj))
            {
                return Fail($"Input '{portName}' dictionary must provide both 'P1' and 'P2' endpoints.", out error);
            }

            return TryBuildLineFromEndpoints(p1Obj, p2Obj, portName, out primitive, out error);
        }

        return Fail($"Input '{portName}' line dictionary must provide (StartX, StartY, EndX, EndY) or (X1, Y1, X2, Y2).", out error);
    }

    private static bool BuildValidatedLine(
        double startX,
        double startY,
        double endX,
        double endY,
        double sigmaPx,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = GeoMeasurementPrimitive.FromLine(new GeoMeasurementLine2D(startX, startY, endX, endY), sigmaPx);
        return ValidatePrimitiveGeometry(primitive, portName, out error);
    }

    private static bool TryParseCircleStrict(
        object raw,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        error = string.Empty;

        switch (raw)
        {
            case GeoMeasurementPrimitive { Kind: GeoMeasurementPrimitiveKind.Circle } c:
                primitive = c;
                return ValidatePrimitiveGeometry(primitive, portName, out error);

            case GeoMeasurementCircle2D exactCircle:
            {
                var sigma = EstimateCircleSigma(exactCircle.CenterX, exactCircle.CenterY, exactCircle.Radius);
                return BuildValidatedCircle(exactCircle.CenterX, exactCircle.CenterY, exactCircle.Radius, sigma, portName, out primitive, out error);
            }

            case CircleData cd:
            {
                if (!float.IsFinite(cd.CenterX) || !float.IsFinite(cd.CenterY) || !float.IsFinite(cd.Radius))
                {
                    return Fail($"[DegenerateGeometry] Circle '{portName}' contains non-finite center or radius.", out error);
                }

                var sigma = EstimateCircleSigma(cd.CenterX, cd.CenterY, cd.Radius);
                return BuildValidatedCircle(cd.CenterX, cd.CenterY, cd.Radius, sigma, portName, out primitive, out error);
            }

            case CircleSegment cs:
            {
                if (!float.IsFinite(cs.Center.X) || !float.IsFinite(cs.Center.Y) || !float.IsFinite(cs.Radius))
                {
                    return Fail($"[DegenerateGeometry] Circle '{portName}' contains non-finite center or radius.", out error);
                }

                var sigma = EstimateCircleSigma(cs.Center.X, cs.Center.Y, cs.Radius);
                return BuildValidatedCircle(cs.Center.X, cs.Center.Y, cs.Radius, sigma, portName, out primitive, out error);
            }

            case JsonElement jsonElement:
                if (jsonElement.ValueKind != JsonValueKind.Object)
                {
                    return Fail($"Input '{portName}' JSON circle payload must be an object with center and radius fields.", out error);
                }

                return TryExtractJsonMap(jsonElement, portName, out var jsonMap, out error) &&
                       TryParseCircleMap(jsonMap, portName, out primitive, out error);
        }

        if (TryExtractNormalizedMap(raw, portName, out var map, out var mapError))
        {
            return TryParseCircleMap(map, portName, out primitive, out error);
        }

        if (!string.IsNullOrEmpty(mapError))
        {
            return Fail(mapError, out error);
        }

        return Fail($"Input '{portName}' is not a valid Circle geometry payload.", out error);
    }

    private static bool TryParseCircleMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = default;
        if (map.Count == 0)
        {
            return Fail($"Input '{portName}' circle dictionary cannot be empty.", out error);
        }

        if (HasAnyKey(map, "StartX", "StartY", "EndX", "EndY", "X1", "Y1", "X2", "Y2"))
        {
            return Fail($"Input '{portName}' circle dictionary contains conflicting Line coordinate keys.", out error);
        }

        var hasCenterXY = map.ContainsKey("CenterX") || map.ContainsKey("CenterY");
        var hasXY = map.ContainsKey("X") || map.ContainsKey("Y");
        var hasNestedCenter = map.ContainsKey("Center");

        double cx = 0, cy = 0;
        var resolvedCenter = false;

        if (hasCenterXY)
        {
            if (!TryReadRequiredDoubleField(map, "CenterX", portName, out cx, out error) ||
                !TryReadRequiredDoubleField(map, "CenterY", portName, out cy, out error))
            {
                return false;
            }

            resolvedCenter = true;
        }

        if (hasXY)
        {
            if (!TryReadRequiredDoubleField(map, "X", portName, out var x, out error) ||
                !TryReadRequiredDoubleField(map, "Y", portName, out var y, out error))
            {
                return false;
            }

            if (resolvedCenter && (Math.Abs(cx - x) > 1e-9 || Math.Abs(cy - y) > 1e-9))
            {
                return Fail($"Input '{portName}' circle dictionary contains conflicting CenterX/CenterY and X/Y fields.", out error);
            }

            cx = x;
            cy = y;
            resolvedCenter = true;
        }

        if (!resolvedCenter && hasNestedCenter)
        {
            if (!map.TryGetValue("Center", out var centerObj) || IsNullPayload(centerObj))
            {
                return Fail($"Input '{portName}.Center' cannot be null.", out error);
            }

            if (!TryParsePointStrict(centerObj!, $"{portName}.Center", allowAmbiguousCircleShortKeys: false, out var centerPt, out error))
            {
                return false;
            }

            cx = centerPt.Point.X;
            cy = centerPt.Point.Y;
            resolvedCenter = true;
        }

        if (!resolvedCenter)
        {
            return Fail($"Input '{portName}' circle dictionary must provide (CenterX, CenterY) or (X, Y).", out error);
        }

        var hasRadius = map.ContainsKey("Radius");
        var hasShortR = map.ContainsKey("R");
        if (!hasRadius && !hasShortR)
        {
            return Fail($"Input '{portName}' circle dictionary must provide 'Radius' or 'R'.", out error);
        }

        double radius = 0;
        if (hasRadius && !TryReadRequiredDoubleField(map, "Radius", portName, out radius, out error))
        {
            return false;
        }

        if (hasShortR)
        {
            if (!TryReadRequiredDoubleField(map, "R", portName, out var rVal, out error))
            {
                return false;
            }

            if (hasRadius && Math.Abs(radius - rVal) > 1e-9)
            {
                return Fail($"Input '{portName}' circle dictionary contains conflicting 'Radius' and 'R' values.", out error);
            }

            radius = rVal;
        }

        var sigma = EstimateCircleSigma(cx, cy, radius);
        return BuildValidatedCircle(cx, cy, radius, sigma, portName, out primitive, out error);
    }

    private static bool BuildValidatedCircle(
        double centerX,
        double centerY,
        double radius,
        double sigmaPx,
        string portName,
        out GeoMeasurementPrimitive primitive,
        out string error)
    {
        primitive = GeoMeasurementPrimitive.FromCircle(new GeoMeasurementCircle2D(centerX, centerY, radius), sigmaPx, sigmaPx);
        return ValidatePrimitiveGeometry(primitive, portName, out error);
    }

    private static bool TryReadRequiredDoubleField(
        IReadOnlyDictionary<string, object?> map,
        string key,
        string portName,
        out double value,
        out string error)
    {
        value = double.NaN;
        if (!map.TryGetValue(key, out var raw) || IsNullPayload(raw))
        {
            return Fail($"Input '{portName}' dictionary is missing required non-null numeric field '{key}'.", out error);
        }

        if (!TryParseStrictDouble(raw, out value, out var isNonFinite))
        {
            return Fail(
                isNonFinite
                    ? $"[DegenerateGeometry] Input '{portName}.{key}' must be a finite number."
                    : $"Input '{portName}.{key}' must be a valid InvariantCulture numeric value.",
                out error);
        }

        error = string.Empty;
        return true;
    }

    private static bool TryExtractJsonMap(
        JsonElement jsonObject,
        string portName,
        out Dictionary<string, object?> map,
        out string error)
    {
        map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;
        foreach (var prop in jsonObject.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name))
            {
                return Fail($"Input '{portName}' JSON object contains an empty property name.", out error);
            }

            if (map.ContainsKey(prop.Name))
            {
                return Fail($"Input '{portName}' JSON object contains duplicate case-insensitive property '{prop.Name}'.", out error);
            }

            map[prop.Name] = prop.Value;
        }

        return true;
    }

    private static bool TryExtractNormalizedMap(
        object raw,
        string portName,
        out Dictionary<string, object?> map,
        out string mapError)
    {
        map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        mapError = string.Empty;

        if (raw is string)
        {
            return false;
        }

        if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                {
                    mapError = $"Input '{portName}' dictionary contains an empty key.";
                    return false;
                }

                if (!map.TryAdd(kvp.Key, kvp.Value))
                {
                    mapError = $"Input '{portName}' dictionary contains duplicate case-insensitive key '{kvp.Key}'.";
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
                    mapError = $"Input '{portName}' dictionary contains an empty key.";
                    return false;
                }

                if (!map.TryAdd(kvp.Key, kvp.Value))
                {
                    mapError = $"Input '{portName}' dictionary contains duplicate case-insensitive key '{kvp.Key}'.";
                    return false;
                }
            }

            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key != null ? Convert.ToString(entry.Key, CultureInfo.InvariantCulture) : null;
                if (string.IsNullOrWhiteSpace(key))
                {
                    mapError = $"Input '{portName}' dictionary contains a null or empty key.";
                    return false;
                }

                if (!map.TryAdd(key, entry.Value))
                {
                    mapError = $"Input '{portName}' dictionary contains duplicate case-insensitive key '{key}'.";
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static bool TryResolveElementKindParameter(
        Operator @operator,
        string paramName,
        out GeoMeasurementElementKind kind,
        out string canonical,
        out string error)
    {
        kind = GeoMeasurementElementKind.Auto;
        canonical = DefaultElementType;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return Fail(lookupError, out error);
            }

            return true;
        }

        string? token = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            GeoMeasurementElementKind typed when Enum.IsDefined(typed) => typed.ToString(),
            _ => null
        };

        if (string.IsNullOrEmpty(token))
        {
            return Fail($"{paramName} must be Auto, Point, Line, or Circle.", out error);
        }

        var pipeIdx = token.IndexOf('|');
        if (pipeIdx > 0)
        {
            token = token[..pipeIdx].Trim();
        }

        if (token.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeoMeasurementElementKind.Auto;
            canonical = "Auto";
            return true;
        }

        if (token.Equals("Point", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeoMeasurementElementKind.Point;
            canonical = "Point";
            return true;
        }

        if (token.Equals("Line", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeoMeasurementElementKind.Line;
            canonical = "Line";
            return true;
        }

        if (token.Equals("Circle", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeoMeasurementElementKind.Circle;
            canonical = "Circle";
            return true;
        }

        return Fail($"{paramName} must be Auto, Point, Line, or Circle.", out error);
    }

    private static bool TryResolveLineModelParameter(
        Operator @operator,
        string paramName,
        out GeoMeasurementLineModel model,
        out string canonical,
        out string error)
    {
        model = GeoMeasurementLineModel.Segment;
        canonical = DefaultDistanceModel;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return Fail(lookupError, out error);
            }

            return true;
        }

        string? token = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            GeoMeasurementLineModel typed when Enum.IsDefined(typed) => typed.ToString(),
            _ => null
        };

        if (string.IsNullOrEmpty(token))
        {
            return Fail("DistanceModel must be Segment or InfiniteLine.", out error);
        }

        var pipeIdx = token.IndexOf('|');
        if (pipeIdx > 0)
        {
            token = token[..pipeIdx].Trim();
        }

        if (token.Equals("Segment", StringComparison.OrdinalIgnoreCase))
        {
            model = GeoMeasurementLineModel.Segment;
            canonical = "Segment";
            return true;
        }

        if (token.Equals("InfiniteLine", StringComparison.OrdinalIgnoreCase))
        {
            model = GeoMeasurementLineModel.InfiniteLine;
            canonical = "InfiniteLine";
            return true;
        }

        return Fail("DistanceModel must be Segment or InfiniteLine.", out error);
    }

    private static bool TryGetExplicitParameterValue(
        Operator @operator,
        string paramName,
        out object? rawValue,
        out string lookupError)
    {
        rawValue = null;
        lookupError = string.Empty;
        Parameter? matched = null;

        foreach (var param in @operator.Parameters)
        {
            if (!param.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matched is not null)
            {
                lookupError = $"Duplicate parameter '{paramName}' entries detected on operator.";
                return false;
            }

            matched = param;
        }

        if (matched is null)
        {
            return false;
        }

        var value = matched.Value;
        if (IsNullPayload(value))
        {
            return false;
        }

        rawValue = value;
        return true;
    }

    private static bool TryGetExplicitInput(
        IReadOnlyDictionary<string, object> inputs,
        string portName,
        out object? rawValue)
    {
        if (inputs.TryGetValue(portName, out rawValue))
        {
            return true;
        }

        foreach (var kvp in inputs)
        {
            if (kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                rawValue = kvp.Value;
                return true;
            }
        }

        rawValue = null;
        return false;
    }

    public static bool TryParseStrictDouble(object? raw, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;
        if (raw is null)
        {
            return false;
        }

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
                return TryParseStrictDoubleString(str, out value, out isNonFinite);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                isNonFinite = !double.IsFinite(jd);
                value = jd;
                return !isNonFinite;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictDoubleString(je.GetString(), out value, out isNonFinite);
            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleString(string? text, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (double.TryParse(trimmed, StrictFloatStyles, CultureInfo.InvariantCulture, out var parsed))
        {
            isNonFinite = !double.IsFinite(parsed);
            value = parsed;
            return !isNonFinite;
        }

        if (trimmed is "∞" or "+∞" or "-∞" ||
            trimmed.Equals("Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("+Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("-Infinity", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("NaN", StringComparison.OrdinalIgnoreCase))
        {
            isNonFinite = true;
        }

        return false;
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
            if (r > t1) return false;
            if (r > t0) t0 = r;
        }
        else
        {
            if (r < t0) return false;
            if (r < t1) t1 = r;
        }

        return true;
    }

    private static bool HasAnyKey(IReadOnlyDictionary<string, object?> map, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (map.ContainsKey(key))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double EstimateCoordSigma(double x, double y) =>
        HasFractionalComponent(x) || HasFractionalComponent(y) ? 0.05 : 0.5;

    private static double EstimateLineSigma(double x1, double y1, double x2, double y2) =>
        HasFractionalComponent(x1) || HasFractionalComponent(y1) ||
        HasFractionalComponent(x2) || HasFractionalComponent(y2)
            ? 0.05
            : 0.5;

    private static double EstimateCircleSigma(double cx, double cy, double r) =>
        HasFractionalComponent(cx) || HasFractionalComponent(cy) || HasFractionalComponent(r)
            ? 0.05
            : 0.5;

    private static bool HasFractionalComponent(double value) =>
        Math.Abs(value - Math.Round(value)) > 1e-6;

    private static double ComputeConfidence(double uncertaintyPx) =>
        double.IsFinite(uncertaintyPx) && uncertaintyPx >= 0.0
            ? Math.Clamp(1.0 / (1.0 + uncertaintyPx), 0.0, 1.0)
            : 0.0;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
