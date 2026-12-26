// LineLineDistanceCore.cs
// 零原生 OpenCV P/Invoke 依赖的线线距离纯托管核心：
// 1. InvariantCulture + double.IsFinite 严格参数校验（拒绝越界钳位、区域性小数点歧义、NaN/Infinity 与非法枚举）
// 2. 多格式双线（LineData / LineSegmentPoint / JsonElement / 各类字典）全双精度无损解析，拒绝 null 字段静默归零与零长退化线段
// 3. 局部质心平移消去大坐标（如 1e8 px）灾难性有效数字抵消，基于 atan2(|u1×u2|, |u1·u2|) 保持微倾小角度全双精度
// 4. Segment 模型：完备覆盖横截相交、T 型接触、端点接触、共线重叠（返回对称重叠中心交点）及不相交 4 端点投影凸组合对称最近点对
// 5. InfiniteLine 模型：平行/近平行时采用双向中点正交垂距均值 0.5*(d(M1,L2)+d(M2,L1))，满足严格平行精确性与端口交换/端点反转对称性
// 6. 纯双精度同分支一阶不确定度传播与 OpenCV XY_SHIFT=16（[-16384, 16384]）安全视口 Liang-Barsky 裁剪叠加规划

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

public enum LineLineDistanceModelKind { Segment = 0, InfiniteLine = 1 }

internal readonly record struct ExactLine2D(double StartX, double StartY, double EndX, double EndY)
{
    public double MidX => (StartX + EndX) * 0.5;
    public double MidY => (StartY + EndY) * 0.5;
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double Length => LineLineDistanceCore.SafeHypot(EndX - StartX, EndY - StartY);

    public LineData ToLineData() => new(
        LineLineDistanceCore.ClampToFloatRepresentable(StartX),
        LineLineDistanceCore.ClampToFloatRepresentable(StartY),
        LineLineDistanceCore.ClampToFloatRepresentable(EndX),
        LineLineDistanceCore.ClampToFloatRepresentable(EndY));
}

internal readonly record struct LineLineDistanceParameters(
    double ParallelThresholdDeg,
    LineLineDistanceModelKind DistanceModel,
    string CanonicalDistanceModel,
    string CanonicalUnit);

internal readonly record struct LineLineDistanceMeasurementResult(
    double Distance,
    double AngleDegrees,
    Position Intersection,
    bool HasIntersection,
    bool IsParallel,
    Position ClosestPoint1,
    Position ClosestPoint2,
    LineLineDistanceModelKind DistanceModel,
    string CanonicalDistanceModel,
    string CanonicalUnit,
    double Line1SigmaPx,
    double Line2SigmaPx,
    double UncertaintyPx,
    double Confidence,
    ExactLine2D ExactLine1,
    ExactLine2D ExactLine2);

public readonly record struct LineLineViewportEnvelope(double MinX, double MinY, double MaxX, double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

public readonly record struct LineLineClippedSegment(
    int StartX, int StartY, int EndX, int EndY,
    double ExactStartX, double ExactStartY, double ExactEndX, double ExactEndY)
{
    public double ClippedLength => LineLineDistanceCore.SafeHypot(ExactEndX - ExactStartX, ExactEndY - ExactStartY);
}

public enum LineLineOverlayRole
{
    Line1 = 0,
    Line2 = 1,
    ClosestDistanceBridge = 2,
    ExtensionGuide = 3,
    ClosestPointMarker = 4,
    IntersectionMarker = 5
}

public readonly record struct LineLineOverlaySegmentItem(
    int StartX, int StartY, int EndX, int EndY, LineLineOverlayRole Role, int Thickness);

public readonly record struct LineLineOverlayCircleItem(
    int CenterX, int CenterY, int Radius, LineLineOverlayRole Role);

internal sealed record LineLineOverlayPlan(
    IReadOnlyList<LineLineOverlaySegmentItem> Segments,
    IReadOnlyList<LineLineOverlayCircleItem> Circles,
    bool HasVisibleIntersection,
    (int X, int Y) LabelAnchor,
    string LabelText);

internal static class LineLineDistanceCore
{
    public const double DefaultParallelThresholdDeg = 2.0;
    public const double MinParallelThresholdDeg = 0.0;
    public const double MaxParallelThresholdDeg = 45.0;
    public const string DefaultDistanceModel = "Segment";
    public const string DefaultUnit = "Pixel";

    public const double MinSegmentLengthPx = 1e-6;
    public const double ParallelSinThreshold = 1e-12;
    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;

    private const double DashLengthPx = 8.0;
    private const double DashGapPx = 6.0;
    private const int MaxDashCountPerExtension = 512;

    public static readonly Position NoIntersection = new(double.NaN, double.NaN);

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(Operator @operator, out LineLineDistanceParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictDoubleParameter(@operator, "ParallelThreshold", DefaultParallelThresholdDeg, out var threshold, out error))
            return false;

        if (threshold is < MinParallelThresholdDeg or > MaxParallelThresholdDeg)
            return Fail("ParallelThreshold must be within [0, 45].", out error);

        if (!TryReadStrictStringParameter(@operator, "DistanceModel", DefaultDistanceModel, out var rawModel, out error) ||
            !TryParseDistanceModel(rawModel, out var modelKind, out var canonicalModel))
            return Fail("DistanceModel must be Segment or InfiniteLine.", out error);

        if (!TryReadStrictStringParameter(@operator, "Unit", DefaultUnit, out var rawUnit, out error) ||
            !rawUnit.Equals("Pixel", StringComparison.OrdinalIgnoreCase))
            return Fail("Unit must be Pixel.", out error);

        parameters = new LineLineDistanceParameters(threshold, modelKind, canonicalModel, "Pixel");
        error = string.Empty;
        return true;
    }

    public static bool TryMeasure(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out LineLineDistanceMeasurementResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveParameters(@operator, out var parameters, out error))
            return false;

        if (inputs is null)
            return Fail("LineLineDistance requires Line1 and Line2.", out error);

        if (!TryGetExplicitInput(inputs, "Line1", out var rawLine1) || IsNullPayload(rawLine1))
            return Fail("Input 'Line1' is missing or invalid.", out error);
        if (!TryParseLineStrict(rawLine1!, "Line1", out var line1, out var sigma1, out error))
            return false;

        if (!TryGetExplicitInput(inputs, "Line2", out var rawLine2) || IsNullPayload(rawLine2))
            return Fail("Input 'Line2' is missing or invalid.", out error);
        if (!TryParseLineStrict(rawLine2!, "Line2", out var line2, out var sigma2, out error))
            return false;

        return TryComputeGeometry(line1, sigma1, line2, sigma2, parameters, out result, out error);
    }

    public static bool TryComputeGeometry(
        ExactLine2D line1, double line1SigmaPx,
        ExactLine2D line2, double line2SigmaPx,
        LineLineDistanceParameters parameters,
        out LineLineDistanceMeasurementResult result,
        out string error)
    {
        result = default;
        if (!IsFiniteLine(line1) || !IsFiniteLine(line2))
            return Fail("[DegenerateGeometry] Line coordinates must be finite numbers.", out error);

        var len1 = line1.Length;
        var len2 = line2.Length;
        if (!double.IsFinite(len1) || len1 <= MinSegmentLengthPx ||
            !double.IsFinite(len2) || len2 <= MinSegmentLengthPx)
            return Fail("[DegenerateGeometry] Input line is zero length or degenerate (<= 1e-6 px).", out error);

        // 对称局部原点 O = 0.5 * (M1 + M2)，消除大坐标偏移下的交叉乘积灾难性抵消
        var originX = (line1.MidX + line2.MidX) * 0.5;
        var originY = (line1.MidY + line2.MidY) * 0.5;
        if (!double.IsFinite(originX) || !double.IsFinite(originY))
            return Fail("[DegenerateGeometry] Line coordinates overflowed finite midpoint bounds.", out error);

        var local1 = new ExactLine2D(line1.StartX - originX, line1.StartY - originY, line1.EndX - originX, line1.EndY - originY);
        var local2 = new ExactLine2D(line2.StartX - originX, line2.StartY - originY, line2.EndX - originX, line2.EndY - originY);

        var angleDeg = ComputeUnorientedLineAngleDegrees(local1, len1, local2, len2);
        if (!double.IsFinite(angleDeg))
            return Fail("[DegenerateGeometry] Computed line angle is non-finite.", out error);

        var isParallel = angleDeg <= parameters.ParallelThresholdDeg;
        double distance;
        bool hasIntersection;
        Position intersection;
        Position closest1;
        Position closest2;

        if (parameters.DistanceModel == LineLineDistanceModelKind.Segment)
        {
            SolveSegmentGeometryLocal(
                local1, len1, local2, len2, originX, originY,
                out distance, out hasIntersection, out intersection, out closest1, out closest2);
        }
        else
        {
            SolveInfiniteLineGeometryLocal(
                local1, len1, local2, len2, isParallel, originX, originY,
                out distance, out hasIntersection, out intersection, out closest1, out closest2);
        }

        if (!double.IsFinite(distance) || distance < 0.0 ||
            !double.IsFinite(closest1.X) || !double.IsFinite(closest1.Y) ||
            !double.IsFinite(closest2.X) || !double.IsFinite(closest2.Y))
            return Fail("[DegenerateGeometry] Computed line-line distance produced non-finite values.", out error);

        var effectiveParallelForUncertainty = isParallel ||
            (parameters.DistanceModel == LineLineDistanceModelKind.InfiniteLine && !hasIntersection);
        var uncertaintyPx = PropagateDistanceUncertaintyLocal(
            local1, line1SigmaPx, local2, line2SigmaPx, parameters.DistanceModel, effectiveParallelForUncertainty, distance);
        if (!double.IsFinite(uncertaintyPx) || uncertaintyPx < 0.0)
            uncertaintyPx = 0.0;

        result = new LineLineDistanceMeasurementResult(
            distance, angleDeg, hasIntersection ? intersection : NoIntersection, hasIntersection, isParallel,
            closest1, closest2, parameters.DistanceModel, parameters.CanonicalDistanceModel, parameters.CanonicalUnit,
            line1SigmaPx, line2SigmaPx, uncertaintyPx, ComputeConfidence(uncertaintyPx), line1, line2);
        error = string.Empty;
        return true;
    }

    public static bool TryParseLineStrict(
        object raw, string portName, out ExactLine2D exactLine, out double sigmaPx, out string error)
    {
        exactLine = default;
        sigmaPx = 0.0;
        error = string.Empty;

        if (raw is LineData ld)
        {
            if (!float.IsFinite(ld.StartX) || !float.IsFinite(ld.StartY) ||
                !float.IsFinite(ld.EndX) || !float.IsFinite(ld.EndY))
                return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);

            exactLine = new ExactLine2D(ld.StartX, ld.StartY, ld.EndX, ld.EndY);
            sigmaPx = EstimateLineSigma(exactLine);
            return true;
        }

        if (raw is LineSegmentPoint segPt)
        {
            exactLine = new ExactLine2D(segPt.P1.X, segPt.P1.Y, segPt.P2.X, segPt.P2.Y);
            sigmaPx = 0.5;
            return true;
        }

        if (raw is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind != JsonValueKind.Object)
                return Fail($"Input '{portName}' JSON payload must be an object with line coordinates.", out error);

            var jsonDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in jsonElement.EnumerateObject())
                jsonDict[prop.Name] = prop.Value;

            return TryParseLineDictionary(jsonDict, portName, out exactLine, out sigmaPx, out error);
        }

        return TryExtractNormalizedDictionary(raw, out var dictionary)
            ? TryParseLineDictionary(dictionary, portName, out exactLine, out sigmaPx, out error)
            : Fail($"Input '{portName}' is missing or invalid.", out error);
    }

    public static double ComputeUnorientedLineAngleDegrees(ExactLine2D first, double len1, ExactLine2D second, double len2)
    {
        double u1x = first.DeltaX / len1, u1y = first.DeltaY / len1;
        double u2x = second.DeltaX / len2, u2y = second.DeltaY / len2;
        var cross = Math.Abs((u1x * u2y) - (u1y * u2x));
        var dot = Math.Abs((u1x * u2x) + (u1y * u2y));
        return Math.Atan2(cross, dot) * (180.0 / Math.PI);
    }

    public static double ComputeSymmetricInfiniteParallelDistance(ExactLine2D first, ExactLine2D second)
    {
        double len1 = first.Length, len2 = second.Length;
        if (!double.IsFinite(len1) || len1 <= MinSegmentLengthPx || !double.IsFinite(len2) || len2 <= MinSegmentLengthPx)
            return double.NaN;

        double dMidX = second.MidX - first.MidX, dMidY = second.MidY - first.MidY;
        double u1x = first.DeltaX / len1, u1y = first.DeltaY / len1;
        double u2x = second.DeltaX / len2, u2y = second.DeltaY / len2;

        // d(M1, L2) = |(M1 - M2) · n2|，d(M2, L1) = |(M2 - M1) · n1|
        var distMid1ToLine2 = Math.Abs((-dMidX * -u2y) + (-dMidY * u2x));
        var distMid2ToLine1 = Math.Abs((dMidX * -u1y) + (dMidY * u1x));
        return 0.5 * (distMid1ToLine2 + distMid2ToLine1);
    }

    public static LineLineViewportEnvelope CreateSafeViewport(
        int imageWidth, int imageHeight, double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
            return new LineLineViewportEnvelope(0.0, 0.0, 0.0, 0.0);

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return new LineLineViewportEnvelope(minX, minY, maxX, maxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0, double y0, double x1, double y1,
        LineLineViewportEnvelope viewport,
        out LineLineClippedSegment clipped)
    {
        clipped = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
            return false;

        var minX = Math.Clamp(Math.Min(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp(Math.Max(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(Math.Min(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp(Math.Max(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);

        double dx = x1 - x0, dy = y1 - y0;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
            return false;

        double t0 = 0.0, t1 = 1.0;
        if (!LiangBarskyClipTest(-dx, x0 - minX, ref t0, ref t1) ||
            !LiangBarskyClipTest(dx, maxX - x0, ref t0, ref t1) ||
            !LiangBarskyClipTest(-dy, y0 - minY, ref t0, ref t1) ||
            !LiangBarskyClipTest(dy, maxY - y0, ref t0, ref t1))
            return false;

        var cx0 = Math.Clamp(x0 + (t0 * dx), minX, maxX);
        var cy0 = Math.Clamp(y0 + (t0 * dy), minY, maxY);
        var cx1 = Math.Clamp(x0 + (t1 * dx), minX, maxX);
        var cy1 = Math.Clamp(y0 + (t1 * dy), minY, maxY);

        clipped = new LineLineClippedSegment(
            ClampToSafeFixedPointInt(cx0), ClampToSafeFixedPointInt(cy0),
            ClampToSafeFixedPointInt(cx1), ClampToSafeFixedPointInt(cy1),
            cx0, cy0, cx1, cy1);
        return true;
    }

    public static int ClampToSafeFixedPointInt(double coordinate) =>
        double.IsFinite(coordinate)
            ? (int)Math.Clamp(Math.Round(coordinate), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit)
            : 0;

    public static LineLineOverlayPlan BuildOverlayPlan(
        LineLineDistanceMeasurementResult measurement, int imageWidth, int imageHeight)
    {
        var viewport = CreateSafeViewport(imageWidth, imageHeight, DefaultViewportMarginPx);
        var segments = new List<LineLineOverlaySegmentItem>(12);
        var circles = new List<LineLineOverlayCircleItem>(4);

        var l1 = measurement.ExactLine1;
        var l2 = measurement.ExactLine2;
        if (TryClipSegmentLiangBarsky(l1.StartX, l1.StartY, l1.EndX, l1.EndY, viewport, out var c1))
            segments.Add(new LineLineOverlaySegmentItem(c1.StartX, c1.StartY, c1.EndX, c1.EndY, LineLineOverlayRole.Line1, 2));
        if (TryClipSegmentLiangBarsky(l2.StartX, l2.StartY, l2.EndX, l2.EndY, viewport, out var c2))
            segments.Add(new LineLineOverlaySegmentItem(c2.StartX, c2.StartY, c2.EndX, c2.EndY, LineLineOverlayRole.Line2, 2));

        if (measurement.Distance > MinSegmentLengthPx &&
            TryClipSegmentLiangBarsky(
                measurement.ClosestPoint1.X, measurement.ClosestPoint1.Y,
                measurement.ClosestPoint2.X, measurement.ClosestPoint2.Y,
                viewport, out var bridge))
        {
            segments.Add(new LineLineOverlaySegmentItem(
                bridge.StartX, bridge.StartY, bridge.EndX, bridge.EndY, LineLineOverlayRole.ClosestDistanceBridge, 2));
        }

        if (viewport.Contains(measurement.ClosestPoint1.X, measurement.ClosestPoint1.Y))
        {
            circles.Add(new LineLineOverlayCircleItem(
                ClampToSafeFixedPointInt(measurement.ClosestPoint1.X),
                ClampToSafeFixedPointInt(measurement.ClosestPoint1.Y),
                4, LineLineOverlayRole.ClosestPointMarker));
        }

        if (measurement.Distance > MinSegmentLengthPx &&
            viewport.Contains(measurement.ClosestPoint2.X, measurement.ClosestPoint2.Y))
        {
            circles.Add(new LineLineOverlayCircleItem(
                ClampToSafeFixedPointInt(measurement.ClosestPoint2.X),
                ClampToSafeFixedPointInt(measurement.ClosestPoint2.Y),
                4, LineLineOverlayRole.ClosestPointMarker));
        }

        var hasVisibleIntersection = false;
        if (measurement.HasIntersection &&
            double.IsFinite(measurement.Intersection.X) &&
            double.IsFinite(measurement.Intersection.Y))
        {
            AppendDashedExtensionIfOutsideSegment(l1, measurement.Intersection, viewport, segments);
            AppendDashedExtensionIfOutsideSegment(l2, measurement.Intersection, viewport, segments);

            if (viewport.Contains(measurement.Intersection.X, measurement.Intersection.Y))
            {
                hasVisibleIntersection = true;
                circles.Add(new LineLineOverlayCircleItem(
                    ClampToSafeFixedPointInt(measurement.Intersection.X),
                    ClampToSafeFixedPointInt(measurement.Intersection.Y),
                    5, LineLineOverlayRole.IntersectionMarker));
            }
        }

        var anchor = ResolveSafeLabelAnchor(measurement, segments, imageWidth, imageHeight, viewport);
        var labelText = string.Create(
            CultureInfo.InvariantCulture,
            $"Dist: {measurement.Distance:F3} px | Angle: {measurement.AngleDegrees:F2} deg");

        return new LineLineOverlayPlan(segments, circles, hasVisibleIntersection, anchor, labelText);
    }

    internal static double SafeHypot(double dx, double dy)
    {
        double ax = Math.Abs(dx), ay = Math.Abs(dy);
        if (!double.IsFinite(ax) || !double.IsFinite(ay))
            return double.NaN;

        var max = Math.Max(ax, ay);
        if (max == 0.0)
            return 0.0;

        double rx = ax / max, ry = ay / max;
        return max * Math.Sqrt((rx * rx) + (ry * ry));
    }

    internal static float ClampToFloatRepresentable(double value) =>
        (float)Math.Clamp(value, -float.MaxValue, float.MaxValue);

    private static void SolveSegmentGeometryLocal(
        ExactLine2D local1, double len1, ExactLine2D local2, double len2, double originX, double originY,
        out double distance, out bool hasIntersection, out Position intersection,
        out Position closest1, out Position closest2)
    {
        const double DoubleUnitRoundoff = 2.220446049250313e-16; // 2^-52
        double u1x = local1.DeltaX / len1, u1y = local1.DeltaY / len1;
        double u2x = local2.DeltaX / len2, u2y = local2.DeltaY / len2;

        var maxLocalCoord = Math.Max(
            Math.Max(Math.Max(Math.Abs(local1.StartX), Math.Abs(local1.StartY)), Math.Max(Math.Abs(local1.EndX), Math.Abs(local1.EndY))),
            Math.Max(Math.Max(Math.Abs(local2.StartX), Math.Abs(local2.StartY)), Math.Max(Math.Abs(local2.EndX), Math.Abs(local2.EndY))));
        var globalCoordScale = Math.Max(1.0, maxLocalCoord + Math.Max(Math.Abs(originX), Math.Abs(originY)));
        // 紧贴 IEEE-754 双精度法向/切向内积舍入误差上界（例如原点附近 1e-11 px，1e8 坐标下约 1.4e-6 px），
        // 严禁按 1e-9 * 线段长度放大，防止长平行线段之间真实可表征的微间距（如 0.05 px）被误判为共线相交。
        var numericalTol = Math.Max(1e-11, 64.0 * DoubleUnitRoundoff * globalCoordScale);

        var unitCross = (u1x * u2y) - (u1y * u2x);
        if (Math.Abs(unitCross) >= ParallelSinThreshold)
        {
            double dMidX = local2.MidX - local1.MidX, dMidY = local2.MidY - local1.MidY;
            var prelimS1 = ((dMidX * u2y) - (dMidY * u2x)) / unitCross;
            var prelimS2 = ((dMidX * u1y) - (dMidY * u1x)) / unitCross;

            if (double.IsFinite(prelimS1) && double.IsFinite(prelimS2))
            {
                bool useStart1 = prelimS1 <= 0.0, useStart2 = prelimS2 <= 0.0;
                double anchor1X = useStart1 ? local1.StartX : local1.EndX;
                double anchor1Y = useStart1 ? local1.StartY : local1.EndY;
                double anchor2X = useStart2 ? local2.StartX : local2.EndX;
                double anchor2Y = useStart2 ? local2.StartY : local2.EndY;

                double deltaX = anchor2X - anchor1X, deltaY = anchor2Y - anchor1Y;
                var a1 = ((deltaX * u2y) - (deltaY * u2x)) / unitCross;
                var a2 = ((deltaX * u1y) - (deltaY * u1x)) / unitCross;

                if (double.IsFinite(a1) && double.IsFinite(a2))
                {
                    var clampedA1 = useStart1 ? Math.Clamp(a1, 0.0, len1) : Math.Clamp(a1, -len1, 0.0);
                    var clampedA2 = useStart2 ? Math.Clamp(a2, 0.0, len2) : Math.Clamp(a2, -len2, 0.0);
                    double p1x = anchor1X + (clampedA1 * u1x), p1y = anchor1Y + (clampedA1 * u1y);
                    double p2x = anchor2X + (clampedA2 * u2x), p2y = anchor2Y + (clampedA2 * u2y);

                    if (SafeHypot(p2x - p1x, p2y - p1y) <= numericalTol)
                    {
                        double ix = (0.5 * (p1x + p2x)) + originX, iy = (0.5 * (p1y + p2y)) + originY;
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

        // 共线重叠 / 共线端点接触检测（与端口交换顺序及起止方向无关）
        var alignedSign = ((u1x * u2x) + (u1y * u2y)) >= 0.0 ? 1.0 : -1.0;
        double sumTx = u1x + (alignedSign * u2x), sumTy = u1y + (alignedSign * u2y);
        var sumNorm = SafeHypot(sumTx, sumTy);
        double tx = sumNorm > 1e-9 ? sumTx / sumNorm : u1x, ty = sumNorm > 1e-9 ? sumTy / sumNorm : u1y;
        double nx = -ty, ny = tx;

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
                    double ix = (sMid * tx) + (nMid * nx) + originX, iy = (sMid * ty) + (nMid * ny) + originY;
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

        // 不相交有限线段：评估全部 4 个端点到对侧线段（参数钳位至 [0, 1]）的正交投影，对并列最优候选求凸平均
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

        if (d1 <= minDist + tieTol) { sumP1X += local1.StartX; sumP1Y += local1.StartY; sumP2X += f1StartOn2.X; sumP2Y += f1StartOn2.Y; optCount++; }
        if (d2 <= minDist + tieTol) { sumP1X += local1.EndX; sumP1Y += local1.EndY; sumP2X += f1EndOn2.X; sumP2Y += f1EndOn2.Y; optCount++; }
        if (d3 <= minDist + tieTol) { sumP1X += f2StartOn1.X; sumP1Y += f2StartOn1.Y; sumP2X += local2.StartX; sumP2Y += local2.StartY; optCount++; }
        if (d4 <= minDist + tieTol) { sumP1X += f2EndOn1.X; sumP1Y += f2EndOn1.Y; sumP2X += local2.EndX; sumP2Y += local2.EndY; optCount++; }

        var c1 = new Position((sumP1X / optCount) + originX, (sumP1Y / optCount) + originY);
        var c2 = new Position((sumP2X / optCount) + originX, (sumP2Y / optCount) + originY);
        if (minDist <= numericalTol)
        {
            hasIntersection = true;
            distance = 0.0;
            intersection = new Position(0.5 * (c1.X + c2.X), 0.5 * (c1.Y + c2.Y));
            closest1 = intersection;
            closest2 = intersection;
        }
        else
        {
            hasIntersection = false;
            intersection = NoIntersection;
            distance = minDist;
            closest1 = c1;
            closest2 = c2;
        }
    }

    private static void SolveInfiniteLineGeometryLocal(
        ExactLine2D local1, double len1, ExactLine2D local2, double len2,
        bool isParallel, double originX, double originY,
        out double distance, out bool hasIntersection, out Position intersection,
        out Position closest1, out Position closest2)
    {
        double u1x = local1.DeltaX / len1, u1y = local1.DeltaY / len1;
        double u2x = local2.DeltaX / len2, u2y = local2.DeltaY / len2;
        var unitCross = (u1x * u2y) - (u1y * u2x);

        if (!isParallel)
        {
            if (Math.Abs(unitCross) >= ParallelSinThreshold)
            {
                double dMidX = local2.MidX - local1.MidX, dMidY = local2.MidY - local1.MidY;
                var s1 = ((dMidX * u2y) - (dMidY * u2x)) / unitCross;
                var s2 = ((dMidX * u1y) - (dMidY * u1x)) / unitCross;

                if (double.IsFinite(s1) && double.IsFinite(s2))
                {
                    double p1x = local1.MidX + (s1 * u1x), p1y = local1.MidY + (s1 * u1y);
                    double p2x = local2.MidX + (s2 * u2x), p2y = local2.MidY + (s2 * u2y);
                    double ix = (0.5 * (p1x + p2x)) + originX, iy = (0.5 * (p1y + p2y)) + originY;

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

        hasIntersection = false;
        intersection = NoIntersection;
        distance = ComputeSymmetricInfiniteParallelDistance(local1, local2);

        var foot1On2 = ProjectPointToInfiniteLineLocal(local1.MidX, local1.MidY, local2, u2x, u2y);
        var foot2On1 = ProjectPointToInfiniteLineLocal(local2.MidX, local2.MidY, local1, u1x, u1y);
        closest1 = new Position((0.5 * (local1.MidX + foot2On1.X)) + originX, (0.5 * (local1.MidY + foot2On1.Y)) + originY);
        closest2 = new Position((0.5 * (foot1On2.X + local2.MidX)) + originX, (0.5 * (foot1On2.Y + local2.MidY)) + originY);
    }

    private static double EvaluateSegmentDistanceOnlyLocal(ExactLine2D local1, ExactLine2D local2)
    {
        double len1 = local1.Length, len2 = local2.Length;
        if (!double.IsFinite(len1) || len1 <= MinSegmentLengthPx * 0.1 ||
            !double.IsFinite(len2) || len2 <= MinSegmentLengthPx * 0.1)
            return double.NaN;

        SolveSegmentGeometryLocal(local1, len1, local2, len2, 0.0, 0.0, out var dist, out _, out _, out _, out _);
        return dist;
    }

    private static double PropagateDistanceUncertaintyLocal(
        ExactLine2D local1, double sigma1Px, ExactLine2D local2, double sigma2Px,
        LineLineDistanceModelKind modelKind, bool isParallel, double baseDistance)
    {
        if (modelKind == LineLineDistanceModelKind.InfiniteLine && !isParallel)
            return 0.0;

        Span<double> coords = [local1.StartX, local1.StartY, local1.EndX, local1.EndY, local2.StartX, local2.StartY, local2.EndX, local2.EndY];
        Span<double> sigmas = [sigma1Px, sigma1Px, sigma1Px, sigma1Px, sigma2Px, sigma2Px, sigma2Px, sigma2Px];
        Func<ExactLine2D, ExactLine2D, double> evaluator = modelKind == LineLineDistanceModelKind.Segment
            ? EvaluateSegmentDistanceOnlyLocal
            : ComputeSymmetricInfiniteParallelDistance;

        var variance = 0.0;
        for (var i = 0; i < 8; i++)
        {
            var sigma = sigmas[i];
            if (!double.IsFinite(sigma) || sigma <= 0.0) continue;

            var original = coords[i];
            var step = Math.Max(1e-5, Math.Abs(original) * 1e-5);

            coords[i] = original + step;
            var fPlus = evaluator(
                new ExactLine2D(coords[0], coords[1], coords[2], coords[3]),
                new ExactLine2D(coords[4], coords[5], coords[6], coords[7]));

            coords[i] = original - step;
            var fMinus = evaluator(
                new ExactLine2D(coords[0], coords[1], coords[2], coords[3]),
                new ExactLine2D(coords[4], coords[5], coords[6], coords[7]));
            coords[i] = original;

            if (!double.IsFinite(fPlus) || !double.IsFinite(fMinus)) continue;

            var derivative = baseDistance == 0.0 && fPlus > 0.0 && fMinus > 0.0
                ? (fPlus + fMinus) / (2.0 * step)
                : (fPlus - fMinus) / (2.0 * step);
            variance += derivative * derivative * sigma * sigma;
        }

        return Math.Sqrt(Math.Max(variance, 0.0));
    }

    private static (double X, double Y) ProjectPointToSegmentLocal(double px, double py, ExactLine2D seg)
    {
        double dx = seg.DeltaX, dy = seg.DeltaY;
        var norm2 = (dx * dx) + (dy * dy);
        if (norm2 <= 0.0 || !double.IsFinite(norm2))
            return (seg.StartX, seg.StartY);

        var t = Math.Clamp((((px - seg.StartX) * dx) + ((py - seg.StartY) * dy)) / norm2, 0.0, 1.0);
        return (seg.StartX + (t * dx), seg.StartY + (t * dy));
    }

    private static (double X, double Y) ProjectPointToInfiniteLineLocal(
        double px, double py, ExactLine2D line, double ux, double uy)
    {
        var proj = ((px - line.MidX) * ux) + ((py - line.MidY) * uy);
        return (line.MidX + (proj * ux), line.MidY + (proj * uy));
    }

    private static void AppendDashedExtensionIfOutsideSegment(
        ExactLine2D line, Position intersection, LineLineViewportEnvelope viewport,
        List<LineLineOverlaySegmentItem> segments)
    {
        double minX = Math.Min(line.StartX, line.EndX) - 1e-6, maxX = Math.Max(line.StartX, line.EndX) + 1e-6;
        double minY = Math.Min(line.StartY, line.EndY) - 1e-6, maxY = Math.Max(line.StartY, line.EndY) + 1e-6;
        if (intersection.X >= minX && intersection.X <= maxX && intersection.Y >= minY && intersection.Y <= maxY)
            return;

        var distStart = SafeHypot(intersection.X - line.StartX, intersection.Y - line.StartY);
        var distEnd = SafeHypot(intersection.X - line.EndX, intersection.Y - line.EndY);
        var anchorX = distStart <= distEnd ? line.StartX : line.EndX;
        var anchorY = distStart <= distEnd ? line.StartY : line.EndY;
        if (!TryClipSegmentLiangBarsky(anchorX, anchorY, intersection.X, intersection.Y, viewport, out var clipped))
            return;

        var totalLen = clipped.ClippedLength;
        if (!double.IsFinite(totalLen) || totalLen < 1.5)
            return;

        double dirX = (clipped.ExactEndX - clipped.ExactStartX) / totalLen;
        double dirY = (clipped.ExactEndY - clipped.ExactStartY) / totalLen;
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
                segments.Add(new LineLineOverlaySegmentItem(sx, sy, ex, ey, LineLineOverlayRole.ExtensionGuide, 1));
            dashCount++;
        }
    }

    private static (int X, int Y) ResolveSafeLabelAnchor(
        LineLineDistanceMeasurementResult measurement, IReadOnlyList<LineLineOverlaySegmentItem> segments,
        int imageWidth, int imageHeight, LineLineViewportEnvelope viewport)
    {
        var bridgeMidX = (measurement.ClosestPoint1.X + measurement.ClosestPoint2.X) * 0.5;
        var bridgeMidY = (measurement.ClosestPoint1.Y + measurement.ClosestPoint2.Y) * 0.5;
        if (viewport.Contains(bridgeMidX, bridgeMidY))
            return ClampLabelAnchor(bridgeMidX + 8.0, bridgeMidY - 8.0, imageWidth, imageHeight, viewport);

        if (segments.Count > 0)
        {
            var first = segments[0];
            return ClampLabelAnchor(
                ((first.StartX + first.EndX) * 0.5) + 8.0, ((first.StartY + first.EndY) * 0.5) - 8.0,
                imageWidth, imageHeight, viewport);
        }

        return ClampLabelAnchor(12.0, 24.0, imageWidth, imageHeight, viewport);
    }

    private static (int X, int Y) ClampLabelAnchor(
        double rawX, double rawY, int imageWidth, int imageHeight, LineLineViewportEnvelope viewport)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
            return (0, 0);

        var maxImgX = Math.Max(0.0, imageWidth - 1.0);
        var minImgY = imageHeight >= 20 ? 18.0 : 0.0;
        var maxImgY = Math.Max(0.0, imageHeight - 1.0);
        var x = Math.Clamp(rawX, Math.Max(viewport.MinX, 0.0), Math.Min(viewport.MaxX, maxImgX));
        var y = Math.Clamp(rawY, Math.Max(viewport.MinY, minImgY), Math.Min(viewport.MaxY, maxImgY));
        return (ClampToSafeFixedPointInt(x), ClampToSafeFixedPointInt(y));
    }

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-18)
            return q >= 0.0;

        var r = q / p;
        if (!double.IsFinite(r))
            return false;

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

    private static bool TryParseLineDictionary(
        IReadOnlyDictionary<string, object?> dictionary, string portName,
        out ExactLine2D exactLine, out double sigmaPx, out string error)
    {
        exactLine = default;
        sigmaPx = 0.0;

        var hasStartEnd = dictionary.ContainsKey("StartX") || dictionary.ContainsKey("StartY") ||
                          dictionary.ContainsKey("EndX") || dictionary.ContainsKey("EndY");
        var hasXY12 = dictionary.ContainsKey("X1") || dictionary.ContainsKey("Y1") ||
                      dictionary.ContainsKey("X2") || dictionary.ContainsKey("Y2");

        if (!hasStartEnd && !hasXY12)
            return Fail($"Input '{portName}' dictionary must provide (StartX, StartY, EndX, EndY) or (X1, Y1, X2, Y2).", out error);

        if (hasStartEnd && hasXY12)
        {
            if (!TryExtractQuad(dictionary, "StartX", "StartY", "EndX", "EndY", portName, out var sLine, out error) ||
                !TryExtractQuad(dictionary, "X1", "Y1", "X2", "Y2", portName, out var xLine, out error))
                return false;

            if (Math.Abs(sLine.StartX - xLine.StartX) > 1e-9 || Math.Abs(sLine.StartY - xLine.StartY) > 1e-9 ||
                Math.Abs(sLine.EndX - xLine.EndX) > 1e-9 || Math.Abs(sLine.EndY - xLine.EndY) > 1e-9)
                return Fail($"Input '{portName}' dictionary contains conflicting StartX..EndY and X1..Y2 coordinates.", out error);

            exactLine = sLine;
            sigmaPx = EstimateLineSigma(exactLine);
            return true;
        }

        var (k1X, k1Y, k2X, k2Y) = hasStartEnd ? ("StartX", "StartY", "EndX", "EndY") : ("X1", "Y1", "X2", "Y2");
        if (!TryExtractQuad(dictionary, k1X, k1Y, k2X, k2Y, portName, out exactLine, out error))
            return false;

        sigmaPx = EstimateLineSigma(exactLine);
        return true;
    }

    private static bool TryExtractQuad(
        IReadOnlyDictionary<string, object?> dictionary,
        string k1X, string k1Y, string k2X, string k2Y, string portName,
        out ExactLine2D exactLine, out string error)
    {
        exactLine = default;
        if (!dictionary.TryGetValue(k1X, out var r1X) || IsNullPayload(r1X) ||
            !dictionary.TryGetValue(k1Y, out var r1Y) || IsNullPayload(r1Y) ||
            !dictionary.TryGetValue(k2X, out var r2X) || IsNullPayload(r2X) ||
            !dictionary.TryGetValue(k2Y, out var r2Y) || IsNullPayload(r2Y))
            return Fail($"Input '{portName}' dictionary must provide complete non-null ({k1X}, {k1Y}, {k2X}, {k2Y}) fields.", out error);

        var ok1 = TryParseStrictDouble(r1X!, out var sx, out var nf1);
        var ok2 = TryParseStrictDouble(r1Y!, out var sy, out var nf2);
        var ok3 = TryParseStrictDouble(r2X!, out var ex, out var nf3);
        var ok4 = TryParseStrictDouble(r2Y!, out var ey, out var nf4);
        if (!ok1 || !ok2 || !ok3 || !ok4)
        {
            return Fail(
                nf1 || nf2 || nf3 || nf4
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' dictionary contains invalid InvariantCulture coordinate values.",
                out error);
        }

        exactLine = new ExactLine2D(sx, sy, ex, ey);
        error = string.Empty;
        return true;
    }

    private static bool TryExtractNormalizedDictionary(object raw, out Dictionary<string, object?> normalized)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key)) normalized[kvp.Key] = kvp.Value;
            }
            return true;
        }

        if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            foreach (var kvp in nullablePairs)
            {
                if (!string.IsNullOrWhiteSpace(kvp.Key)) normalized[kvp.Key] = kvp.Value;
            }
            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key != null ? Convert.ToString(entry.Key, CultureInfo.InvariantCulture) : null;
                if (!string.IsNullOrWhiteSpace(key)) normalized[key] = entry.Value;
            }
            return true;
        }

        return false;
    }

    private static bool TryGetExplicitInput(IReadOnlyDictionary<string, object> inputs, string portName, out object? rawValue)
    {
        if (inputs.TryGetValue(portName, out rawValue))
            return true;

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

    private static bool TryParseDistanceModel(string raw, out LineLineDistanceModelKind kind, out string canonical)
    {
        if (raw.Equals("Segment", StringComparison.OrdinalIgnoreCase))
        {
            kind = LineLineDistanceModelKind.Segment;
            canonical = "Segment";
            return true;
        }

        if (raw.Equals("InfiniteLine", StringComparison.OrdinalIgnoreCase))
        {
            kind = LineLineDistanceModelKind.InfiniteLine;
            canonical = "InfiniteLine";
            return true;
        }

        kind = default;
        canonical = string.Empty;
        return false;
    }

    private static bool TryReadStrictDoubleParameter(
        Operator @operator, string paramName, double defaultValue, out double value, out string error)
    {
        error = string.Empty;
        if (!HasExplicitParameterValue(@operator, paramName, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value, out var isNonFinite) ||
               Fail(isNonFinite
                   ? $"Parameter '{paramName}' must be a finite number."
                   : $"Parameter '{paramName}' must be a valid InvariantCulture numeric value.", out error);
    }

    private static bool TryReadStrictStringParameter(
        Operator @operator, string paramName, string defaultValue, out string value, out string error)
    {
        error = string.Empty;
        if (!HasExplicitParameterValue(@operator, paramName, out var raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string text when !string.IsNullOrWhiteSpace(text):
                value = text.Trim();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when !string.IsNullOrWhiteSpace(je.GetString()):
                value = je.GetString()!.Trim();
                return true;
            case LineLineDistanceModelKind kind when paramName.Equals("DistanceModel", StringComparison.OrdinalIgnoreCase):
                value = kind == LineLineDistanceModelKind.InfiniteLine ? "InfiniteLine" : "Segment";
                return true;
            default:
                value = string.Empty;
                return Fail($"Parameter '{paramName}' must be a non-empty string.", out error);
        }
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }

    public static bool TryParseStrictDouble(object? raw, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;
        if (raw is null) return false;

        switch (raw)
        {
            case double d: isNonFinite = !double.IsFinite(d); value = d; return !isNonFinite;
            case float f: isNonFinite = !float.IsFinite(f); value = f; return !isNonFinite;
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case uint u32: value = u32; return true;
            case ulong u64: value = u64; return true;
            case decimal dec: value = (double)dec; isNonFinite = !double.IsFinite(value); return !isNonFinite;
            case bool: return false;
            case string str: return TryParseStrictDoubleString(str, out value, out isNonFinite);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                isNonFinite = !double.IsFinite(jd); value = jd; return !isNonFinite;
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
            return false;

        var trimmed = text.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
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

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool IsFiniteLine(ExactLine2D line) =>
        double.IsFinite(line.StartX) && double.IsFinite(line.StartY) &&
        double.IsFinite(line.EndX) && double.IsFinite(line.EndY);

    private static double EstimateLineSigma(ExactLine2D line) =>
        HasFractionalComponent(line.StartX) || HasFractionalComponent(line.StartY) ||
        HasFractionalComponent(line.EndX) || HasFractionalComponent(line.EndY)
            ? 0.05
            : 0.5;

    private static bool HasFractionalComponent(double value) =>
        Math.Abs(value - Math.Round(value)) > 1e-6;

    private static double ComputeConfidence(double uncertaintyPx) =>
        double.IsFinite(uncertaintyPx) && uncertaintyPx >= 0.0
            ? 1.0 / (1.0 + uncertaintyPx)
            : 0.0;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
