// EdgeIntersectionCore.cs
// 边线交点算子纯托管几何核心（零原生 OpenCV Mat P/Invoke 依赖）：
// 1. InvariantCulture 参数与多格式直线严格有限值解析（拒绝 NaN/Infinity/bool/残缺键/空值静默归零）
// 2. 局部锚点中心化双精度交点求解（消除大坐标偏移下的二阶行列式灾难性相消与 float 截断失真）
// 3. 无量纲单位方向向量正弦门禁 |u1 × u2| > 1e-9（彻底具备尺度不变性）与良态 atan2 [0°, 90°] 锐角/直角折算
// 4. 参数化区间 t, u ∈ [-1e-8, 1 + 1e-8] 有限线段命中判定（覆盖 T 型交点、共端点接触及平行/共线确定性分类）
// 5. OpenCV XY_SHIFT=16（[-16384, 16384]）定点绘图安全视口 Liang-Barsky 裁剪与远场交点延长虚线叠加规划

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

public enum EdgeIntersectionMode { InfiniteLine = 0, SegmentOnly = 1 }

public enum EdgeIntersectionRelation
{
    IntersectingSegments = 0,
    IntersectingExtendedLines = 1,
    ParallelDisjoint = 2,
    CollinearSeparated = 3,
    CollinearOverlapping = 4
}

internal readonly record struct EdgeLineSegment2D(double StartX, double StartY, double EndX, double EndY)
{
    public double MidX => StartX + ((EndX - StartX) * 0.5);
    public double MidY => StartY + ((EndY - StartY) * 0.5);
    public double Length => EdgeIntersectionCore.SafeHypot(EndX - StartX, EndY - StartY);

    public LineData ToLineData() => new(
        EdgeIntersectionCore.ClampToFloatRepresentable(StartX),
        EdgeIntersectionCore.ClampToFloatRepresentable(StartY),
        EdgeIntersectionCore.ClampToFloatRepresentable(EndX),
        EdgeIntersectionCore.ClampToFloatRepresentable(EndY));
}

internal readonly record struct EdgeIntersectionResult(
    Position Point,
    double AngleDegrees,
    bool HasIntersection,
    bool SegmentsIntersect,
    bool HasUniqueLineIntersection,
    EdgeIntersectionMode Mode,
    string CanonicalMode,
    EdgeIntersectionRelation Relation,
    double ParameterT,
    double ParameterU,
    EdgeLineSegment2D Line1,
    EdgeLineSegment2D Line2);

public readonly record struct EdgeIntersectionViewport(double MinX, double MinY, double MaxX, double MaxY, bool IsValid)
{
    public bool Contains(double x, double y) =>
        IsValid && double.IsFinite(x) && double.IsFinite(y) &&
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

public readonly record struct EdgeClippedSegment(
    int StartX, int StartY, int EndX, int EndY,
    double ExactStartX, double ExactStartY, double ExactEndX, double ExactEndY)
{
    public double ClippedLength => EdgeIntersectionCore.SafeHypot(ExactEndX - ExactStartX, ExactEndY - ExactStartY);
}

public enum EdgeOverlayElementRole { Line1 = 0, Line2 = 1, ExtensionGuide = 2, IntersectionPoint = 3 }

public readonly record struct EdgeOverlaySegmentItem(int StartX, int StartY, int EndX, int EndY, EdgeOverlayElementRole Role, int Thickness);
public readonly record struct EdgeOverlayMarkerItem(int CenterX, int CenterY, int Radius, EdgeOverlayElementRole Role);

internal sealed record EdgeIntersectionOverlayPlan(
    IReadOnlyList<EdgeOverlaySegmentItem> Segments,
    IReadOnlyList<EdgeOverlayMarkerItem> Markers,
    bool IsIntersectionVisible,
    (int X, int Y) LabelAnchor,
    string LabelText);

internal static class EdgeIntersectionCore
{
    public const string DefaultIntersectionMode = "InfiniteLine";
    public const double MinSegmentLength = 1e-6;
    public const double ParallelSinThreshold = 1e-9;
    public const double SegmentParameterEpsilon = 1e-8;
    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;

    private const double DashLengthPx = 8.0;
    private const double DashGapPx = 6.0;
    private const int MaxDashCountPerExtension = 512;

    private static readonly (string StartKey, string EndKey)[] EndpointPairKeyCandidates =
    [
        ("Start", "End"),
        ("StartPoint", "EndPoint"),
        ("Point1", "Point2"),
        ("P1", "P2")
    ];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveMode(@operator, out _, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveMode(
        Operator @operator,
        out EdgeIntersectionMode mode,
        out string canonicalMode,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        mode = EdgeIntersectionMode.InfiniteLine;
        canonicalMode = DefaultIntersectionMode;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "IntersectionMode", out var raw))
            return true;

        var text = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            EdgeIntersectionMode enumMode => enumMode == EdgeIntersectionMode.SegmentOnly ? "SegmentOnly" : "InfiniteLine",
            _ => null
        };

        if (string.IsNullOrEmpty(text))
            return Fail("IntersectionMode must be InfiniteLine or SegmentOnly.", out error);

        if (text.Equals("InfiniteLine", StringComparison.OrdinalIgnoreCase))
        {
            mode = EdgeIntersectionMode.InfiniteLine;
            canonicalMode = "InfiniteLine";
            return true;
        }

        if (text.Equals("SegmentOnly", StringComparison.OrdinalIgnoreCase))
        {
            mode = EdgeIntersectionMode.SegmentOnly;
            canonicalMode = "SegmentOnly";
            return true;
        }

        return Fail("IntersectionMode must be InfiniteLine or SegmentOnly.", out error);
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out EdgeIntersectionResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveMode(@operator, out var mode, out var canonicalMode, out error))
            return false;
        if (inputs is null)
            return Fail("Line1 and Line2 are required.", out error);

        if (!TryGetExplicitInput(inputs, "Line1", out var rawLine1) || IsNullPayload(rawLine1))
            return Fail("Input 'Line1' is missing or invalid.", out error);
        if (!TryParseLine(rawLine1!, "Line1", out var line1, out error))
            return false;

        if (!TryGetExplicitInput(inputs, "Line2", out var rawLine2) || IsNullPayload(rawLine2))
            return Fail("Input 'Line2' is missing or invalid.", out error);
        if (!TryParseLine(rawLine2!, "Line2", out var line2, out error))
            return false;

        return TryComputeGeometry(line1, line2, mode, canonicalMode, out result, out error);
    }

    public static bool TryComputeGeometry(
        EdgeLineSegment2D line1,
        EdgeLineSegment2D line2,
        EdgeIntersectionMode mode,
        out EdgeIntersectionResult result,
        out string error) =>
        TryComputeGeometry(
            line1,
            line2,
            mode,
            mode == EdgeIntersectionMode.SegmentOnly ? "SegmentOnly" : "InfiniteLine",
            out result,
            out error);

    private static bool TryComputeGeometry(
        EdgeLineSegment2D line1,
        EdgeLineSegment2D line2,
        EdgeIntersectionMode mode,
        string canonicalMode,
        out EdgeIntersectionResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (!double.IsFinite(line1.StartX) || !double.IsFinite(line1.StartY) ||
            !double.IsFinite(line1.EndX) || !double.IsFinite(line1.EndY) ||
            !double.IsFinite(line2.StartX) || !double.IsFinite(line2.StartY) ||
            !double.IsFinite(line2.EndX) || !double.IsFinite(line2.EndY))
        {
            return Fail("[DegenerateGeometry] Line1 and Line2 must contain finite coordinates.", out error);
        }

        double dx1 = line1.EndX - line1.StartX, dy1 = line1.EndY - line1.StartY;
        double dx2 = line2.EndX - line2.StartX, dy2 = line2.EndY - line2.StartY;
        double len1 = SafeHypot(dx1, dy1), len2 = SafeHypot(dx2, dy2);
        if (!double.IsFinite(len1) || len1 <= MinSegmentLength ||
            !double.IsFinite(len2) || len2 <= MinSegmentLength)
        {
            return Fail("[DegenerateGeometry] Line1 and Line2 must be non-degenerate line segments (length > 1e-6).", out error);
        }

        double u1x = dx1 / len1, u1y = dy1 / len1;
        double u2x = dx2 / len2, u2y = dy2 / len2;
        var unitCross = (u1x * u2y) - (u1y * u2x);
        var unitDot = (u1x * u2x) + (u1y * u2y);
        if (!double.IsFinite(unitCross) || !double.IsFinite(unitDot))
            return Fail("[DegenerateGeometry] Failed to compute finite line direction vectors.", out error);

        var angleDegrees = NormalizeZeroAndClamp(
            Math.Atan2(Math.Abs(unitCross), Math.Abs(unitDot)) * (180.0 / Math.PI), 0.0, 90.0);

        if (Math.Abs(unitCross) <= ParallelSinThreshold)
        {
            var parallelRelation = ClassifyParallelOrCollinearRelation(line1, len1, u1x, u1y, line2, len2, u2x, u2y);
            result = new EdgeIntersectionResult(
                new Position(0.0, 0.0), angleDegrees,
                HasIntersection: false, SegmentsIntersect: false, HasUniqueLineIntersection: false,
                mode, canonicalMode, parallelRelation, double.NaN, double.NaN, line1, line2);
            return true;
        }

        // 第一步：基于双线段中点局部差值初算，选取每条线段距离交点更近的端点作为局部锚点
        double midDeltaX = line2.MidX - line1.MidX, midDeltaY = line2.MidY - line1.MidY;
        var prelimT = 0.5 + ((((midDeltaX * u2y) - (midDeltaY * u2x)) / unitCross) / len1);
        var prelimU = 0.5 + ((((midDeltaX * u1y) - (midDeltaY * u1x)) / unitCross) / len2);

        bool useStart1 = prelimT <= 0.5, useStart2 = prelimU <= 0.5;
        double anchor1X = useStart1 ? line1.StartX : line1.EndX, anchor1Y = useStart1 ? line1.StartY : line1.EndY;
        double anchor2X = useStart2 ? line2.StartX : line2.EndX, anchor2Y = useStart2 ? line2.StartY : line2.EndY;

        // 第二步：在最近端点局部相对坐标系求解，消除 1e8+ 大全局坐标偏移的灾难性相消，共端点误差严格为 0
        double deltaX = anchor2X - anchor1X, deltaY = anchor2Y - anchor1Y;
        var s1 = ((deltaX * u2y) - (deltaY * u2x)) / unitCross;
        var s2 = ((deltaX * u1y) - (deltaY * u1x)) / unitCross;

        var (ix, iy) = Math.Abs(s1) <= Math.Abs(s2)
            ? (anchor1X + (s1 * u1x), anchor1Y + (s1 * u1y))
            : (anchor2X + (s2 * u2x), anchor2Y + (s2 * u2y));

        var t = useStart1 ? (s1 / len1) : (1.0 + (s1 / len1));
        var u = useStart2 ? (s2 / len2) : (1.0 + (s2 / len2));
        if (!double.IsFinite(ix) || !double.IsFinite(iy) || !double.IsFinite(t) || !double.IsFinite(u))
            return Fail("[DegenerateGeometry] Computed line intersection overflowed finite double-precision bounds.", out error);

        ix = NormalizeNegativeZero(ix);
        iy = NormalizeNegativeZero(iy);
        t = NormalizeNegativeZero(t);
        u = NormalizeNegativeZero(u);

        const double DoubleUnitRoundoff = 2.220446049250313e-16;
        var coordScale = Math.Max(
            1.0,
            Math.Max(
                Math.Max(Math.Max(Math.Abs(line1.StartX), Math.Abs(line1.StartY)), Math.Max(Math.Abs(line1.EndX), Math.Abs(line1.EndY))),
                Math.Max(Math.Max(Math.Abs(line2.StartX), Math.Abs(line2.StartY)), Math.Max(Math.Abs(line2.EndX), Math.Abs(line2.EndY)))));
        var maxPhysicalEndpointTol = Math.Max(1e-6, 64.0 * DoubleUnitRoundoff * coordScale);
        var epsT = Math.Min(SegmentParameterEpsilon, maxPhysicalEndpointTol / len1);
        var epsU = Math.Min(SegmentParameterEpsilon, maxPhysicalEndpointTol / len2);
        var segmentsIntersect =
            t >= -epsT && t <= 1.0 + epsT &&
            u >= -epsU && u <= 1.0 + epsU;
        var hasIntersection = mode == EdgeIntersectionMode.SegmentOnly ? segmentsIntersect : true;
        var relation = segmentsIntersect
            ? EdgeIntersectionRelation.IntersectingSegments
            : EdgeIntersectionRelation.IntersectingExtendedLines;

        result = new EdgeIntersectionResult(
            new Position(ix, iy), angleDegrees, hasIntersection, segmentsIntersect,
            HasUniqueLineIntersection: true, mode, canonicalMode, relation, t, u, line1, line2);
        return true;
    }

    public static Dictionary<string, object> BuildOutputDictionary(EdgeIntersectionResult result) => new()
    {
        { "Point", result.Point },
        { "Angle", result.AngleDegrees },
        { "HasIntersection", result.HasIntersection },
        { "SegmentsIntersect", result.SegmentsIntersect }
    };

    public static bool TryParseLine(object? raw, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        error = string.Empty;
        if (IsNullPayload(raw))
            return Fail($"Input '{portName}' is missing or null.", out error);

        switch (raw)
        {
            case EdgeLineSegment2D exact:
                return ValidateParsedCoordinates(exact.StartX, exact.StartY, exact.EndX, exact.EndY, portName, out line, out error);
            case LineData ld:
                return float.IsFinite(ld.StartX) && float.IsFinite(ld.StartY) && float.IsFinite(ld.EndX) && float.IsFinite(ld.EndY)
                    ? ValidateParsedCoordinates(ld.StartX, ld.StartY, ld.EndX, ld.EndY, portName, out line, out error)
                    : Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
            case ValueTuple<Position, Position> posPair:
                return TryCreateLineFromEndpoints(posPair.Item1, posPair.Item2, portName, out line, out error);
            case ValueTuple<Point2d, Point2d> p2dPair:
                return ValidateParsedCoordinates(p2dPair.Item1.X, p2dPair.Item1.Y, p2dPair.Item2.X, p2dPair.Item2.Y, portName, out line, out error);
            case ValueTuple<Point2f, Point2f> p2fPair:
                return ValidateParsedCoordinates(p2fPair.Item1.X, p2fPair.Item1.Y, p2fPair.Item2.X, p2fPair.Item2.Y, portName, out line, out error);
            case ValueTuple<Point, Point> ptPair:
                return ValidateParsedCoordinates(ptPair.Item1.X, ptPair.Item1.Y, ptPair.Item2.X, ptPair.Item2.Y, portName, out line, out error);
            case Tuple<Position, Position> refPosTuple:
                return TryCreateLineFromEndpoints(refPosTuple.Item1, refPosTuple.Item2, portName, out line, out error);
            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParseLineJsonObject(jsonElement, portName, out line, out error),
                    JsonValueKind.Array => TryParseLineJsonArray(jsonElement, portName, out line, out error),
                    _ => Fail($"Input '{portName}' has an unsupported JSON line payload.", out error)
                };
        }

        if (raw is not string)
        {
            if (TryExtractNormalizedDictionary(raw!, portName, out var dictionary, out var dictError))
                return TryParseLineDictionary(dictionary, portName, out line, out error);
            if (!string.IsNullOrEmpty(dictError))
                return Fail(dictError, out error);
            if (raw is IEnumerable enumerable)
                return TryParseLineSequence(enumerable, portName, out line, out error);
        }

        return Fail($"Input '{portName}' is missing or invalid.", out error);
    }

    public static EdgeIntersectionViewport CreateSafeViewport(
        int imageWidth, int imageHeight, double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
            return new EdgeIntersectionViewport(0.0, 0.0, 0.0, 0.0, IsValid: false);

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return minX <= maxX && minY <= maxY
            ? new EdgeIntersectionViewport(minX, minY, maxX, maxY, IsValid: true)
            : new EdgeIntersectionViewport(0.0, 0.0, 0.0, 0.0, IsValid: false);
    }

    public static int ClampToSafeFixedPointInt(double coordinate) =>
        double.IsFinite(coordinate)
            ? (int)Math.Clamp(Math.Round(coordinate), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit)
            : 0;

    public static bool TryClipSegmentLiangBarsky(
        double x0, double y0, double x1, double y1,
        EdgeIntersectionViewport viewport, out EdgeClippedSegment clipped)
    {
        clipped = default;
        if (!viewport.IsValid || !double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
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
        {
            return false;
        }

        var cx0 = Math.Clamp(x0 + (t0 * dx), minX, maxX);
        var cy0 = Math.Clamp(y0 + (t0 * dy), minY, maxY);
        var cx1 = Math.Clamp(x0 + (t1 * dx), minX, maxX);
        var cy1 = Math.Clamp(y0 + (t1 * dy), minY, maxY);
        clipped = new EdgeClippedSegment(
            ClampToSafeFixedPointInt(cx0), ClampToSafeFixedPointInt(cy0),
            ClampToSafeFixedPointInt(cx1), ClampToSafeFixedPointInt(cy1),
            cx0, cy0, cx1, cy1);
        return true;
    }

    public static EdgeIntersectionOverlayPlan BuildOverlayPlan(
        EdgeIntersectionResult result, int imageWidth, int imageHeight, double marginPx = DefaultViewportMarginPx)
    {
        var viewport = CreateSafeViewport(imageWidth, imageHeight, marginPx);
        var segments = new List<EdgeOverlaySegmentItem>(16);
        var markers = new List<EdgeOverlayMarkerItem>(1);
        var isIntersectionVisible = false;

        var labelText = result.HasIntersection
            ? string.Create(CultureInfo.InvariantCulture, $"({result.Point.X:F2}, {result.Point.Y:F2}) {result.AngleDegrees:F2} deg")
            : string.Create(CultureInfo.InvariantCulture, $"No Intersection ({result.AngleDegrees:F2} deg)");

        if (!viewport.IsValid)
            return new EdgeIntersectionOverlayPlan(segments, markers, false, (0, 0), labelText);

        if (TryClipSegmentLiangBarsky(result.Line1.StartX, result.Line1.StartY, result.Line1.EndX, result.Line1.EndY, viewport, out var c1))
            segments.Add(new EdgeOverlaySegmentItem(c1.StartX, c1.StartY, c1.EndX, c1.EndY, EdgeOverlayElementRole.Line1, 2));
        if (TryClipSegmentLiangBarsky(result.Line2.StartX, result.Line2.StartY, result.Line2.EndX, result.Line2.EndY, viewport, out var c2))
            segments.Add(new EdgeOverlaySegmentItem(c2.StartX, c2.StartY, c2.EndX, c2.EndY, EdgeOverlayElementRole.Line2, 2));

        if (result.HasUniqueLineIntersection)
        {
            AppendDashedExtensionIfOutsideSegment(result.Line1, result.ParameterT, result.Point, viewport, segments);
            AppendDashedExtensionIfOutsideSegment(result.Line2, result.ParameterU, result.Point, viewport, segments);

            if (viewport.Contains(result.Point.X, result.Point.Y))
            {
                isIntersectionVisible = true;
                markers.Add(new EdgeOverlayMarkerItem(
                    ClampToSafeFixedPointInt(result.Point.X), ClampToSafeFixedPointInt(result.Point.Y),
                    5, EdgeOverlayElementRole.IntersectionPoint));
            }
        }

        var anchor = ResolveSafeLabelAnchor(result, isIntersectionVisible, segments, imageWidth, imageHeight, viewport);
        return new EdgeIntersectionOverlayPlan(segments, markers, isIntersectionVisible, anchor, labelText);
    }

    internal static double SafeHypot(double dx, double dy)
    {
        double ax = Math.Abs(dx), ay = Math.Abs(dy);
        if (!double.IsFinite(ax) || !double.IsFinite(ay)) return double.NaN;
        var max = Math.Max(ax, ay);
        if (max == 0.0) return 0.0;
        double rx = ax / max, ry = ay / max;
        return max * Math.Sqrt((rx * rx) + (ry * ry));
    }

    internal static float ClampToFloatRepresentable(double value) =>
        (float)Math.Clamp(value, -float.MaxValue, float.MaxValue);

    private static EdgeIntersectionRelation ClassifyParallelOrCollinearRelation(
        EdgeLineSegment2D line1, double len1, double u1x, double u1y,
        EdgeLineSegment2D line2, double len2, double u2x, double u2y)
    {
        var (alignedU2X, alignedU2Y) = ((u1x * u2x) + (u1y * u2y)) < 0.0 ? (-u2x, -u2y) : (u2x, u2y);
        double sumTx = u1x + alignedU2X, sumTy = u1y + alignedU2Y;
        var sumNorm = SafeHypot(sumTx, sumTy);
        double tx = sumNorm > 1e-9 ? sumTx / sumNorm : u1x, ty = sumNorm > 1e-9 ? sumTy / sumNorm : u1y;
        double nx = -ty, ny = tx;

        const double DoubleUnitRoundoff = 2.220446049250313e-16;
        double mid1X = line1.MidX, mid1Y = line1.MidY;
        double midDeltaX = line2.MidX - mid1X, midDeltaY = line2.MidY - mid1Y;
        var normalDist = Math.Abs((midDeltaX * nx) + (midDeltaY * ny));
        var coordScale = Math.Max(
            1.0,
            Math.Max(
                Math.Max(Math.Max(Math.Abs(line1.StartX), Math.Abs(line1.StartY)), Math.Max(Math.Abs(line1.EndX), Math.Abs(line1.EndY))),
                Math.Max(Math.Max(Math.Abs(line2.StartX), Math.Abs(line2.StartY)), Math.Max(Math.Abs(line2.EndX), Math.Abs(line2.EndY)))));
        var normalTol = Math.Max(1e-7, 64.0 * DoubleUnitRoundoff * coordScale);
        if (normalDist > normalTol)
            return EdgeIntersectionRelation.ParallelDisjoint;

        var s1Start = ((line1.StartX - mid1X) * tx) + ((line1.StartY - mid1Y) * ty);
        var s1End = ((line1.EndX - mid1X) * tx) + ((line1.EndY - mid1Y) * ty);
        var s2Start = ((line2.StartX - mid1X) * tx) + ((line2.StartY - mid1Y) * ty);
        var s2End = ((line2.EndX - mid1X) * tx) + ((line2.EndY - mid1Y) * ty);

        var overlap = Math.Min(Math.Max(s1Start, s1End), Math.Max(s2Start, s2End)) -
                      Math.Max(Math.Min(s1Start, s1End), Math.Min(s2Start, s2End));
        var longitudinalTol = Math.Min(
            SegmentParameterEpsilon * Math.Max(1.0, Math.Min(len1, len2)),
            Math.Max(1e-6, 64.0 * DoubleUnitRoundoff * coordScale));
        return overlap >= -longitudinalTol
            ? EdgeIntersectionRelation.CollinearOverlapping
            : EdgeIntersectionRelation.CollinearSeparated;
    }

    private static void AppendDashedExtensionIfOutsideSegment(
        EdgeLineSegment2D line, double parameterAlongLine, Position intersection,
        EdgeIntersectionViewport viewport, List<EdgeOverlaySegmentItem> segments)
    {
        if (!double.IsFinite(parameterAlongLine) ||
            (parameterAlongLine >= -SegmentParameterEpsilon && parameterAlongLine <= 1.0 + SegmentParameterEpsilon))
            return;

        double anchorX = parameterAlongLine < 0.0 ? line.StartX : line.EndX;
        double anchorY = parameterAlongLine < 0.0 ? line.StartY : line.EndY;
        if (!TryClipSegmentLiangBarsky(anchorX, anchorY, intersection.X, intersection.Y, viewport, out var clipped))
            return;

        var totalLen = clipped.ClippedLength;
        if (!double.IsFinite(totalLen) || totalLen < 1.5) return;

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
                segments.Add(new EdgeOverlaySegmentItem(sx, sy, ex, ey, EdgeOverlayElementRole.ExtensionGuide, 1));
            dashCount++;
        }
    }

    private static (int X, int Y) ResolveSafeLabelAnchor(
        EdgeIntersectionResult result, bool isIntersectionVisible, IReadOnlyList<EdgeOverlaySegmentItem> segments,
        int imageWidth, int imageHeight, EdgeIntersectionViewport viewport)
    {
        if (isIntersectionVisible &&
            result.Point.X >= 0.0 && result.Point.X <= imageWidth - 1.0 &&
            result.Point.Y >= 0.0 && result.Point.Y <= imageHeight - 1.0)
        {
            return ClampLabelAnchor(result.Point.X + 8.0, result.Point.Y - 8.0, imageWidth, imageHeight, viewport);
        }

        double midX = (result.Line1.MidX + result.Line2.MidX) * 0.5, midY = (result.Line1.MidY + result.Line2.MidY) * 0.5;
        if (viewport.Contains(midX, midY))
            return ClampLabelAnchor(midX + 8.0, midY - 8.0, imageWidth, imageHeight, viewport);

        if (segments.Count > 0)
        {
            var first = segments[0];
            return ClampLabelAnchor(((first.StartX + first.EndX) * 0.5) + 8.0, ((first.StartY + first.EndY) * 0.5) - 8.0, imageWidth, imageHeight, viewport);
        }

        return ClampLabelAnchor(12.0, 24.0, imageWidth, imageHeight, viewport);
    }

    private static (int X, int Y) ClampLabelAnchor(
        double rawX, double rawY, int imageWidth, int imageHeight, EdgeIntersectionViewport viewport)
    {
        var maxImgX = Math.Max(0.0, imageWidth - 1.0);
        var minImgY = imageHeight >= 20 ? 18.0 : 0.0;
        var maxImgY = Math.Max(0.0, imageHeight - 1.0);
        var x = Math.Clamp(rawX, Math.Max(viewport.MinX, 0.0), Math.Min(viewport.MaxX, maxImgX));
        var y = Math.Clamp(rawY, Math.Max(viewport.MinY, minImgY), Math.Min(viewport.MaxY, maxImgY));
        return (ClampToSafeFixedPointInt(x), ClampToSafeFixedPointInt(y));
    }

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-18) return q >= 0.0;
        var r = q / p;
        if (!double.IsFinite(r)) return false;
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

    private static bool TryParseLineJsonObject(JsonElement jsonObj, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in jsonObj.EnumerateObject())
        {
            if (!map.TryAdd(prop.Name, prop.Value))
                return Fail($"Input '{portName}' JSON object contains duplicate coordinate key '{prop.Name}'.", out error);
        }
        return TryParseLineDictionary(map, portName, out line, out error);
    }

    private static bool TryParseLineJsonArray(JsonElement jsonArray, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        error = string.Empty;
        var items = new List<JsonElement>(4);
        foreach (var element in jsonArray.EnumerateArray())
        {
            items.Add(element);
            if (items.Count > 4)
                return Fail($"Input '{portName}' JSON array must contain 2 endpoint objects or 4 scalar coordinates.", out error);
        }

        if (items.Count == 2 &&
            TryParsePointStrict(items[0], portName, out var startPt, out error) &&
            TryParsePointStrict(items[1], portName, out var endPt, out error))
        {
            return ValidateParsedCoordinates(startPt.X, startPt.Y, endPt.X, endPt.Y, portName, out line, out error);
        }

        if (items.Count == 4)
        {
            bool ok1 = TryParseCoordinateComponent(items[0], out var x1, out var nf1);
            bool ok2 = TryParseCoordinateComponent(items[1], out var y1, out var nf2);
            bool ok3 = TryParseCoordinateComponent(items[2], out var x2, out var nf3);
            bool ok4 = TryParseCoordinateComponent(items[3], out var y2, out var nf4);
            if (!ok1 || !ok2 || !ok3 || !ok4)
            {
                return Fail(
                    nf1 || nf2 || nf3 || nf4
                        ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                        : $"Input '{portName}' JSON array must contain 4 valid numeric coordinates.",
                    out error);
            }
            return ValidateParsedCoordinates(x1, y1, x2, y2, portName, out line, out error);
        }

        return string.IsNullOrEmpty(error)
            ? Fail($"Input '{portName}' JSON array must contain 2 endpoints or 4 coordinates.", out error)
            : false;
    }

    private static bool TryParseLineSequence(IEnumerable enumerable, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        error = string.Empty;
        var items = new List<object?>(4);
        foreach (var item in enumerable)
        {
            items.Add(item);
            if (items.Count > 4)
                return Fail($"Input '{portName}' sequence must contain 2 endpoints or 4 scalar coordinates.", out error);
        }

        if (items.Count == 2 && items[0] is not null && items[1] is not null &&
            TryParsePointStrict(items[0]!, portName, out var p1, out error) &&
            TryParsePointStrict(items[1]!, portName, out var p2, out error))
        {
            return ValidateParsedCoordinates(p1.X, p1.Y, p2.X, p2.Y, portName, out line, out error);
        }

        if (items.Count == 4)
        {
            if (items[0] is null || items[1] is null || items[2] is null || items[3] is null)
                return Fail($"Input '{portName}' coordinate sequence contains null elements.", out error);

            bool ok1 = TryParseCoordinateComponent(items[0]!, out var x1, out var nf1);
            bool ok2 = TryParseCoordinateComponent(items[1]!, out var y1, out var nf2);
            bool ok3 = TryParseCoordinateComponent(items[2]!, out var x2, out var nf3);
            bool ok4 = TryParseCoordinateComponent(items[3]!, out var y2, out var nf4);
            if (!ok1 || !ok2 || !ok3 || !ok4)
            {
                return Fail(
                    nf1 || nf2 || nf3 || nf4
                        ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                        : $"Input '{portName}' sequence contains invalid numeric coordinates.",
                    out error);
            }
            return ValidateParsedCoordinates(x1, y1, x2, y2, portName, out line, out error);
        }

        return string.IsNullOrEmpty(error)
            ? Fail($"Input '{portName}' sequence must contain 2 endpoints or 4 coordinates.", out error)
            : false;
    }

    private static bool TryParseLineDictionary(
        IReadOnlyDictionary<string, object?> dictionary, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        if (dictionary.ContainsKey("StartX") || dictionary.ContainsKey("StartY") ||
            dictionary.ContainsKey("EndX") || dictionary.ContainsKey("EndY"))
        {
            return TryParseFourCoordinateKeys(dictionary, portName, "StartX", "StartY", "EndX", "EndY", out line, out error);
        }

        if (dictionary.ContainsKey("X1") || dictionary.ContainsKey("Y1") ||
            dictionary.ContainsKey("X2") || dictionary.ContainsKey("Y2"))
        {
            return TryParseFourCoordinateKeys(dictionary, portName, "X1", "Y1", "X2", "Y2", out line, out error);
        }

        foreach (var (startKey, endKey) in EndpointPairKeyCandidates)
        {
            if (!dictionary.ContainsKey(startKey) && !dictionary.ContainsKey(endKey))
                continue;

            if (!dictionary.TryGetValue(startKey, out var rawStart) || IsNullPayload(rawStart) ||
                !dictionary.TryGetValue(endKey, out var rawEnd) || IsNullPayload(rawEnd))
            {
                return Fail($"Input '{portName}' dictionary must provide complete non-null '{startKey}' and '{endKey}' endpoints.", out error);
            }

            if (!TryParsePointStrict(rawStart!, portName, out var startPt, out error) ||
                !TryParsePointStrict(rawEnd!, portName, out var endPt, out error))
                return false;

            return ValidateParsedCoordinates(startPt.X, startPt.Y, endPt.X, endPt.Y, portName, out line, out error);
        }

        return Fail(
            $"Input '{portName}' dictionary must contain (StartX, StartY, EndX, EndY), (X1, Y1, X2, Y2), or endpoint pair fields.",
            out error);
    }

    private static bool TryParseFourCoordinateKeys(
        IReadOnlyDictionary<string, object?> dictionary, string portName,
        string k1X, string k1Y, string k2X, string k2Y,
        out EdgeLineSegment2D line, out string error)
    {
        line = default;
        if (!dictionary.TryGetValue(k1X, out var r1X) || IsNullPayload(r1X) ||
            !dictionary.TryGetValue(k1Y, out var r1Y) || IsNullPayload(r1Y) ||
            !dictionary.TryGetValue(k2X, out var r2X) || IsNullPayload(r2X) ||
            !dictionary.TryGetValue(k2Y, out var r2Y) || IsNullPayload(r2Y))
        {
            return Fail($"Input '{portName}' dictionary must provide complete non-null ({k1X}, {k1Y}, {k2X}, {k2Y}) fields.", out error);
        }

        bool ok1 = TryParseCoordinateComponent(r1X!, out var sx, out var nf1);
        bool ok2 = TryParseCoordinateComponent(r1Y!, out var sy, out var nf2);
        bool ok3 = TryParseCoordinateComponent(r2X!, out var ex, out var nf3);
        bool ok4 = TryParseCoordinateComponent(r2Y!, out var ey, out var nf4);
        if (!ok1 || !ok2 || !ok3 || !ok4)
        {
            return Fail(
                nf1 || nf2 || nf3 || nf4
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' dictionary contains invalid coordinate values.",
                out error);
        }

        return ValidateParsedCoordinates(sx, sy, ex, ey, portName, out line, out error);
    }

    private static bool TryCreateLineFromEndpoints(
        Position? start, Position? end, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        return start is not null && end is not null
            ? ValidateParsedCoordinates(start.X, start.Y, end.X, end.Y, portName, out line, out error)
            : Fail($"Input '{portName}' contains a null endpoint.", out error);
    }

    private static bool TryParsePointStrict(object raw, string portName, out Position point, out string error)
    {
        point = new Position(0.0, 0.0);
        error = string.Empty;

        switch (raw)
        {
            case Position pos:
                if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite endpoint coordinates.", out error);
                point = pos;
                return true;
            case Point intPt:
                point = new Position(intPt.X, intPt.Y);
                return true;
            case Point2f floatPt:
                if (!float.IsFinite(floatPt.X) || !float.IsFinite(floatPt.Y))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite endpoint coordinates.", out error);
                point = new Position(floatPt.X, floatPt.Y);
                return true;
            case Point2d doublePt:
                if (!double.IsFinite(doublePt.X) || !double.IsFinite(doublePt.Y))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite endpoint coordinates.", out error);
                point = new Position(doublePt.X, doublePt.Y);
                return true;
            case ValueTuple<double, double> dTuple:
                if (!double.IsFinite(dTuple.Item1) || !double.IsFinite(dTuple.Item2))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite endpoint coordinates.", out error);
                point = new Position(dTuple.Item1, dTuple.Item2);
                return true;
            case JsonElement { ValueKind: JsonValueKind.Object } jsonObj:
            {
                var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in jsonObj.EnumerateObject())
                {
                    if (!map.TryAdd(prop.Name, prop.Value))
                        return Fail($"Input '{portName}' endpoint JSON contains duplicate key '{prop.Name}'.", out error);
                }
                return TryParsePointMap(map, portName, out point, out error);
            }
            case JsonElement { ValueKind: JsonValueKind.Array } jsonArr:
            {
                var coords = new List<JsonElement>(2);
                foreach (var item in jsonArr.EnumerateArray())
                {
                    coords.Add(item);
                    if (coords.Count > 2)
                        return Fail($"Input '{portName}' endpoint array must have 2 coordinates.", out error);
                }
                if (coords.Count != 2)
                    return Fail($"Input '{portName}' endpoint array must have 2 coordinates.", out error);

                bool okX = TryParseCoordinateComponent(coords[0], out var x, out var nfX);
                bool okY = TryParseCoordinateComponent(coords[1], out var y, out var nfY);
                if (!okX || !okY)
                {
                    return Fail(
                        nfX || nfY
                            ? $"[DegenerateGeometry] Input '{portName}' contains non-finite endpoint coordinates."
                            : $"Input '{portName}' endpoint array contains invalid numeric coordinates.",
                        out error);
                }
                point = new Position(x, y);
                return true;
            }
        }

        if (raw is not string)
        {
            if (TryExtractNormalizedDictionary(raw, portName, out var dict, out var dictErr))
                return TryParsePointMap(dict, portName, out point, out error);
            if (!string.IsNullOrEmpty(dictErr))
                return Fail(dictErr, out error);
        }

        return Fail($"Input '{portName}' endpoint could not be parsed as a valid 2D point.", out error);
    }

    private static bool TryParsePointMap(
        IReadOnlyDictionary<string, object?> map, string portName, out Position point, out string error)
    {
        point = new Position(0.0, 0.0);
        if (!map.TryGetValue("X", out var rawX) || IsNullPayload(rawX) ||
            !map.TryGetValue("Y", out var rawY) || IsNullPayload(rawY))
        {
            return Fail($"Input '{portName}' endpoint dictionary must contain non-null 'X' and 'Y' fields.", out error);
        }

        bool okX = TryParseCoordinateComponent(rawX!, out var x, out var nfX);
        bool okY = TryParseCoordinateComponent(rawY!, out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite endpoint coordinates."
                    : $"Input '{portName}' endpoint dictionary contains invalid 'X' or 'Y' values.",
                out error);
        }

        point = new Position(x, y);
        error = string.Empty;
        return true;
    }

    private static bool ValidateParsedCoordinates(
        double x1, double y1, double x2, double y2, string portName, out EdgeLineSegment2D line, out string error)
    {
        line = default;
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2))
            return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);

        double dx = x2 - x1, dy = y2 - y1, length = SafeHypot(dx, dy);
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || !double.IsFinite(length))
            return Fail($"[DegenerateGeometry] Input '{portName}' span overflowed finite double-precision bounds.", out error);
        if (length <= MinSegmentLength)
            return Fail($"[DegenerateGeometry] Input '{portName}' must be a non-degenerate line segment (length > 1e-6).", out error);

        line = new EdgeLineSegment2D(x1, y1, x2, y2);
        error = string.Empty;
        return true;
    }

    private static bool TryExtractNormalizedDictionary(
        object raw, string portName, out Dictionary<string, object?> normalized, out string error)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                    return Fail($"Input '{portName}' dictionary contains an empty key.", out error);
                if (!normalized.TryAdd(kvp.Key, kvp.Value))
                    return Fail($"Input '{portName}' dictionary contains duplicate key '{kvp.Key}'.", out error);
            }
            return true;
        }

        if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            foreach (var kvp in nullablePairs)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key))
                    return Fail($"Input '{portName}' dictionary contains an empty key.", out error);
                if (!normalized.TryAdd(kvp.Key, kvp.Value))
                    return Fail($"Input '{portName}' dictionary contains duplicate key '{kvp.Key}'.", out error);
            }
            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key != null ? Convert.ToString(entry.Key, CultureInfo.InvariantCulture) : null;
                if (string.IsNullOrWhiteSpace(key))
                    return Fail($"Input '{portName}' dictionary contains a null or empty key.", out error);
                if (!normalized.TryAdd(key, entry.Value))
                    return Fail($"Input '{portName}' dictionary contains duplicate key '{key}'.", out error);
            }
            return true;
        }

        return false;
    }

    public static bool TryParseCoordinateComponent(object raw, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;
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
            case string str: return TryParseCoordinateString(str, out value, out isNonFinite);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                isNonFinite = !double.IsFinite(jd); value = jd; return !isNonFinite;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseCoordinateString(je.GetString(), out value, out isNonFinite);
            default: return false;
        }
    }

    private static bool TryParseCoordinateString(string? text, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;
        if (string.IsNullOrWhiteSpace(text)) return false;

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

    private static bool TryGetExplicitInput(IReadOnlyDictionary<string, object>? inputs, string portName, out object? rawValue)
    {
        rawValue = null;
        if (inputs is null) return false;
        if (inputs.TryGetValue(portName, out rawValue)) return true;
        foreach (var kvp in inputs)
        {
            if (kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                rawValue = kvp.Value;
                return true;
            }
        }
        return false;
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

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double NormalizeNegativeZero(double value) => value == 0.0 ? 0.0 : value;

    private static double NormalizeZeroAndClamp(double value, double min, double max)
    {
        var clamped = Math.Clamp(value, min, max);
        return clamped == 0.0 ? 0.0 : clamped;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
