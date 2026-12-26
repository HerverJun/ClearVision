// ContourExtremaCore.cs
// 零原生 OpenCV P/Invoke 依赖的轮廓极值纯托管双精度核心：
// 1. 多格式轮廓（Point/Point2f/Point2d/Position/Vector2/元组/数组/JSON/字典列表）与参考点严格双精度解析，拒绝 null 元素、bool 伪造、千分位陷阱与 NaN/±Infinity
// 2. Direction 端口覆盖与参数配置（horizontal/x、vertical/y、angle、distance），非法方向字符串严格失败关闭，AngleDeg 与 ReferencePoint 按激活模式物理隔离，SatisfiedByInputPorts 参数不在静态 ValidateParameters 中误拦
// 3. 双精度轴向投影、首点局部中心化任意角度 (cos θ, sin θ) 投影（double.SinCosPi 消除基数角浮点误差与大坐标灾难性抵消）、防平方溢出欧氏距离及确定性多级平局决胜
// 4. 1e8+ / 1e12+ 超大坐标防 OOM 自适应各向同性缩放画布规划与 OpenCV XY_SHIFT=16（[-16384, 16384]）Liang-Barsky 安全视口裁剪

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ContourExtremaDirectionMode
{
    Horizontal = 0,
    Vertical = 1,
    Angle = 2,
    Distance = 3
}

internal readonly record struct ContourExtremaPoint2D(double X, double Y)
{
    public Point2f ToPoint2f() => new(
        (float)Math.Clamp(X, -float.MaxValue, float.MaxValue),
        (float)Math.Clamp(Y, -float.MaxValue, float.MaxValue));

    public Point2d ToPoint2d() => new(X, Y);

    public Position ToPosition() => new(X, Y);
}

internal readonly record struct ContourExtremaSegment2D(double StartX, double StartY, double EndX, double EndY)
{
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double Length => ContourExtremaCore.SafeHypot(EndX - StartX, EndY - StartY);
}

internal readonly record struct ContourExtremaBoundingBox(double MinX, double MinY, double MaxX, double MaxY)
{
    public double SpanX => MaxX - MinX;
    public double SpanY => MaxY - MinY;
}

internal readonly record struct ContourExtremaViewport(double MinX, double MinY, double MaxX, double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) &&
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY;
}

internal readonly record struct ContourExtremaClippedSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    double ExactStartX,
    double ExactStartY,
    double ExactEndX,
    double ExactEndY);

internal readonly record struct ContourExtremaStaticParameters(
    bool RequireMultiplePoints,
    bool IsStaticAngleActive,
    double StaticAngleDeg);

internal readonly record struct ContourExtremaRuntimeSettings(
    ContourExtremaDirectionMode DirectionMode,
    string CanonicalDirection,
    double AngleDeg,
    ContourExtremaPoint2D? ActiveReferencePoint,
    bool RequireMultiplePoints);

internal sealed record ContourExtremaComputationResult(
    ContourExtremaPoint2D MinPointExact,
    ContourExtremaPoint2D MaxPointExact,
    Point2f MinPoint,
    Point2f MaxPoint,
    List<Point2f> ExtremaPoints,
    List<Position> ExtremaPositions,
    int MinIndex,
    int MaxIndex,
    double MinValue,
    double MaxValue,
    double SpanValue,
    ContourExtremaDirectionMode DirectionMode,
    string CanonicalDirection,
    double AngleDeg,
    ContourExtremaPoint2D? ActiveReferencePoint,
    int PointCount);

internal readonly record struct ContourExtremaCanvasSegment(int StartX, int StartY, int EndX, int EndY);

internal readonly record struct ContourExtremaCanvasMarker(int CenterX, int CenterY, int Radius);

internal sealed record ContourExtremaCanvasPlan(
    int Width,
    int Height,
    int Padding,
    double Scale,
    ContourExtremaBoundingBox WorldBounds,
    ContourExtremaViewport SafeViewport,
    IReadOnlyList<ContourExtremaCanvasSegment> ContourSegments,
    ContourExtremaCanvasMarker? SingleContourMarker,
    ContourExtremaCanvasMarker MinMarker,
    ContourExtremaCanvasMarker MaxMarker,
    (int X, int Y) MinLabelAnchor,
    (int X, int Y) MaxLabelAnchor,
    ContourExtremaCanvasMarker? ReferenceMarker,
    ContourExtremaCanvasSegment? ReferenceToMinSegment,
    ContourExtremaCanvasSegment? ReferenceToMaxSegment);

internal static class ContourExtremaCore
{
    public const string DefaultDirection = "horizontal";
    public const double DefaultAngleDeg = 0.0;
    public const double MinAngleDeg = -360.0;
    public const double MaxAngleDeg = 360.0;
    public const bool DefaultRequireMultiplePoints = false;

    public const int MinCanvasWidth = 400;
    public const int MinCanvasHeight = 300;
    public const int MaxCanvasDimension = 2048;
    public const int DefaultCanvasPadding = 50;
    public const int SafeFixedPointDrawLimit = 16_384;

    public const string DirectionRuleReasonCode = "CONTOUR_EXTREMA_DIRECTION_OVERRIDDEN_BY_INPUT_PORT";
    public const string AngleDegRuleReasonCode = "CONTOUR_EXTREMA_ANGLE_ONLY_IN_ANGLE_DIRECTION";
    public const string ReferencePointRuleReasonCode = "CONTOUR_EXTREMA_REFERENCE_POINT_ONLY_IN_DISTANCE_DIRECTION";
    public const string RequireMultiplePointsRuleReasonCode = "CONTOUR_EXTREMA_REQUIRE_MULTIPLE_POINTS_OPTIONAL";

    private const double DoubleMachineEpsilon = 2.2204460492503131e-16; // 2^-52
    private const double CoincidentPointTolerance = 1e-9;

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        // Direction 与 ReferencePoint 声明了 SatisfiedByInputPorts，静态阶段无连线拓扑上下文，严禁静态拦截；
        // 此处仅严格校验无端口覆盖的 RequireMultiplePoints 与静态显式激活 Direction=="angle" 时的 AngleDeg。
        return TryValidateStaticParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryValidateStaticParameters(
        Operator @operator,
        out ContourExtremaStaticParameters staticParameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        staticParameters = default;
        error = string.Empty;

        if (!TryReadStrictBoolParam(@operator, "RequireMultiplePoints", DefaultRequireMultiplePoints, out var requireMultiple, out error))
        {
            return false;
        }

        var hasStaticDir = TryGetExplicitParameterValue(@operator, "Direction", out var rawDir, out var staticDirError);
        if (!string.IsNullOrEmpty(staticDirError))
        {
            return Fail(staticDirError, out error);
        }

        var isStaticAngle =
            hasStaticDir &&
            !IsNullPayload(rawDir) &&
            TryParseDirectionToken(rawDir, out var staticMode, out _) &&
            staticMode == ContourExtremaDirectionMode.Angle;

        var staticAngleDeg = DefaultAngleDeg;
        if (isStaticAngle && !TryReadStrictAngleDegParam(@operator, out staticAngleDeg, out error))
        {
            return false;
        }

        staticParameters = new ContourExtremaStaticParameters(requireMultiple, isStaticAngle, staticAngleDeg);
        return true;
    }

    public static bool TryResolveRuntimeSettings(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out ContourExtremaRuntimeSettings settings,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = default;
        error = string.Empty;

        if (!TryReadStrictBoolParam(@operator, "RequireMultiplePoints", DefaultRequireMultiplePoints, out var requireMultiple, out error))
        {
            return false;
        }

        ContourExtremaDirectionMode directionMode;
        string canonicalDirection;
        if (TryGetInputValue(inputs, "Direction", out var rawPortDirection) && !IsNullPayload(rawPortDirection))
        {
            if (!TryParseDirectionToken(rawPortDirection, out directionMode, out canonicalDirection))
            {
                return Fail("Invalid Direction input: expected 'horizontal' ('x'), 'vertical' ('y'), 'angle', or 'distance'.", out error);
            }
        }
        else
        {
            var hasParamDir = TryGetExplicitParameterValue(@operator, "Direction", out var rawParamDirection, out var dirLookupError);
            if (!string.IsNullOrEmpty(dirLookupError))
            {
                return Fail(dirLookupError, out error);
            }

            if (hasParamDir)
            {
                if (IsNullPayload(rawParamDirection))
                {
                    directionMode = ContourExtremaDirectionMode.Horizontal;
                    canonicalDirection = DefaultDirection;
                }
                else if (!TryParseDirectionToken(rawParamDirection, out directionMode, out canonicalDirection))
                {
                    return Fail("Invalid Direction parameter: expected 'horizontal' ('x'), 'vertical' ('y'), 'angle', or 'distance'.", out error);
                }
            }
            else
            {
                directionMode = ContourExtremaDirectionMode.Horizontal;
                canonicalDirection = DefaultDirection;
            }
        }

        var angleDeg = DefaultAngleDeg;
        if (directionMode == ContourExtremaDirectionMode.Angle &&
            !TryReadStrictAngleDegParam(@operator, out angleDeg, out error))
        {
            return false;
        }

        ContourExtremaPoint2D? activeReferencePoint = null;
        if (directionMode == ContourExtremaDirectionMode.Distance)
        {
            if (TryGetInputValue(inputs, "ReferencePoint", out var rawPortRef) && !IsNullPayload(rawPortRef))
            {
                if (!TryParsePointStrict(rawPortRef, "ReferencePoint", out var parsedRef, out error))
                {
                    return false;
                }

                activeReferencePoint = parsedRef;
            }
            else
            {
                var hasParamRef = TryGetExplicitParameterValue(@operator, "ReferencePoint", out var rawParamRef, out var refLookupError);
                if (!string.IsNullOrEmpty(refLookupError))
                {
                    return Fail(refLookupError, out error);
                }

                if (hasParamRef)
                {
                    if (IsNullOrEmptyStringPayload(rawParamRef))
                    {
                        return Fail("ReferencePoint is required when Direction is 'distance'.", out error);
                    }

                    if (!TryParsePointStrict(rawParamRef, "ReferencePoint", out var parsedFallbackRef, out error))
                    {
                        return false;
                    }

                    activeReferencePoint = parsedFallbackRef;
                }
                else
                {
                    return Fail("ReferencePoint is required when Direction is 'distance'.", out error);
                }
            }
        }

        settings = new ContourExtremaRuntimeSettings(
            directionMode,
            canonicalDirection,
            angleDeg,
            activeReferencePoint,
            requireMultiple);
        return true;
    }

    public static bool TryExecute(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out ContourExtremaComputationResult result,
        out ContourExtremaCanvasPlan canvasPlan,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = null!;
        canvasPlan = null!;

        if (!TryGetInputValue(inputs, "Contour", out var rawContour) || IsNullPayload(rawContour))
        {
            return Fail("Contour must contain at least one point.", out error);
        }

        if (!TryParseContourStrict(rawContour, out var contour, out error) ||
            !TryResolveRuntimeSettings(@operator, inputs, out var settings, out error))
        {
            return false;
        }

        if (settings.RequireMultiplePoints && contour.Count < 2)
        {
            return Fail("Contour must contain at least two points when RequireMultiplePoints is enabled.", out error);
        }

        if (!TryComputeExtrema(contour, settings, out result, out error))
        {
            return false;
        }

        canvasPlan = BuildCanvasPlan(contour, result);
        return true;
    }

    public static bool TryComputeExtrema(
        IReadOnlyList<ContourExtremaPoint2D> contour,
        ContourExtremaRuntimeSettings settings,
        out ContourExtremaComputationResult result,
        out string error)
    {
        result = null!;
        error = string.Empty;

        if (contour is null || contour.Count == 0)
        {
            return Fail("Contour must contain at least one point.", out error);
        }

        if (settings.RequireMultiplePoints && contour.Count < 2)
        {
            return Fail("Contour must contain at least two points when RequireMultiplePoints is enabled.", out error);
        }

        if (settings.DirectionMode == ContourExtremaDirectionMode.Distance)
        {
            if (!settings.ActiveReferencePoint.HasValue)
            {
                return Fail("ReferencePoint is required when Direction is 'distance'.", out error);
            }

            var rp = settings.ActiveReferencePoint.Value;
            if (!double.IsFinite(rp.X) || !double.IsFinite(rp.Y))
            {
                return Fail("[NonFiniteCoordinate] ReferencePoint contains non-finite coordinates (NaN or Infinity).", out error);
            }
        }

        if (settings.DirectionMode == ContourExtremaDirectionMode.Angle && !double.IsFinite(settings.AngleDeg))
        {
            return Fail("AngleDeg must be a finite number.", out error);
        }

        var count = contour.Count;
        for (var i = 0; i < count; i++)
        {
            if (!double.IsFinite(contour[i].X) || !double.IsFinite(contour[i].Y))
            {
                return Fail($"[NonFiniteCoordinate] Input 'Contour' contains non-finite coordinates (NaN or Infinity) at index {i}.", out error);
            }
        }

        double ux = 1.0, uy = 0.0;
        if (settings.DirectionMode == ContourExtremaDirectionMode.Angle)
        {
            var (sin, cos) = double.SinCosPi(settings.AngleDeg / 180.0);
            ux = cos;
            uy = sin;
        }

        var anchor = contour[0];
        var refPoint = settings.ActiveReferencePoint.GetValueOrDefault();
        var comparisonMetrics = new double[count];
        var orthoMetrics = settings.DirectionMode == ContourExtremaDirectionMode.Angle ? new double[count] : null;

        var rawMinMetric = double.PositiveInfinity;
        var rawMaxMetric = double.NegativeInfinity;
        var maxLocalMagnitude = 0.0;

        for (var i = 0; i < count; i++)
        {
            var pt = contour[i];
            double metric;
            switch (settings.DirectionMode)
            {
                case ContourExtremaDirectionMode.Horizontal:
                    metric = pt.X;
                    break;
                case ContourExtremaDirectionMode.Vertical:
                    metric = pt.Y;
                    break;
                case ContourExtremaDirectionMode.Angle:
                {
                    var dx = pt.X - anchor.X;
                    var dy = pt.Y - anchor.Y;
                    if (!double.IsFinite(dx) || !double.IsFinite(dy))
                    {
                        return Fail("Contour coordinate span overflowed double precision.", out error);
                    }

                    metric = (dx * ux) + (dy * uy);
                    var ortho = (-dx * uy) + (dy * ux);
                    if (!double.IsFinite(metric) || !double.IsFinite(ortho))
                    {
                        return Fail("Contour angular projection overflowed double precision.", out error);
                    }

                    orthoMetrics![i] = ortho;
                    maxLocalMagnitude = Math.Max(maxLocalMagnitude, Math.Max(Math.Abs(dx), Math.Abs(dy)));
                    break;
                }
                case ContourExtremaDirectionMode.Distance:
                {
                    var dx = pt.X - refPoint.X;
                    var dy = pt.Y - refPoint.Y;
                    metric = double.IsFinite(dx) && double.IsFinite(dy)
                        ? SafeHypot(dx, dy)
                        : SafeHypotOverflowProtected(pt.X, pt.Y, refPoint.X, refPoint.Y);
                    if (!double.IsFinite(metric))
                    {
                        return Fail("Distance between Contour and ReferencePoint overflowed double precision.", out error);
                    }

                    maxLocalMagnitude = Math.Max(maxLocalMagnitude, metric);
                    break;
                }
                default:
                    return Fail($"Unsupported DirectionMode '{settings.DirectionMode}'.", out error);
            }

            comparisonMetrics[i] = metric;
            if (metric < rawMinMetric) rawMinMetric = metric;
            if (metric > rawMaxMetric) rawMaxMetric = metric;
        }

        var tieTolerance = settings.DirectionMode is ContourExtremaDirectionMode.Angle or ContourExtremaDirectionMode.Distance
            ? Math.Max(1e-12, 64.0 * DoubleMachineEpsilon * maxLocalMagnitude)
            : 0.0;

        int minIndex = -1, maxIndex = -1;
        for (var i = 0; i < count; i++)
        {
            var m = comparisonMetrics[i];
            if ((m - rawMinMetric) <= tieTolerance &&
                (minIndex < 0 || CompareTieBreak(contour, orthoMetrics, settings.DirectionMode, i, minIndex) < 0))
            {
                minIndex = i;
            }

            if ((rawMaxMetric - m) <= tieTolerance &&
                (maxIndex < 0 || CompareTieBreak(contour, orthoMetrics, settings.DirectionMode, i, maxIndex) > 0))
            {
                maxIndex = i;
            }
        }

        var minPt = contour[minIndex];
        var maxPt = contour[maxIndex];
        double minValue, maxValue, spanValue;

        if (settings.DirectionMode == ContourExtremaDirectionMode.Angle)
        {
            var anchorAbsProj = (anchor.X * ux) + (anchor.Y * uy);
            var minAbsCandidate = anchorAbsProj + comparisonMetrics[minIndex];
            var maxAbsCandidate = anchorAbsProj + comparisonMetrics[maxIndex];
            minValue = double.IsFinite(minAbsCandidate) ? NormalizeZero(minAbsCandidate) : NormalizeZero((minPt.X * ux) + (minPt.Y * uy));
            maxValue = double.IsFinite(maxAbsCandidate) ? NormalizeZero(maxAbsCandidate) : NormalizeZero((maxPt.X * ux) + (maxPt.Y * uy));
            spanValue = Math.Max(0.0, comparisonMetrics[maxIndex] - comparisonMetrics[minIndex]);
            if (!double.IsFinite(minValue) || !double.IsFinite(maxValue) || !double.IsFinite(spanValue))
            {
                return Fail("Angular projection value overflowed double precision.", out error);
            }
        }
        else
        {
            minValue = NormalizeZero(comparisonMetrics[minIndex]);
            maxValue = NormalizeZero(comparisonMetrics[maxIndex]);
            spanValue = Math.Max(0.0, maxValue - minValue);
            if (!double.IsFinite(spanValue))
            {
                return Fail("Extrema span overflowed double precision.", out error);
            }
        }

        var minPt2f = minPt.ToPoint2f();
        var maxPt2f = maxPt.ToPoint2f();
        var areSamePoint = minIndex == maxIndex || AreCoincidentPoints(minPt, maxPt);

        var extremaPoints = areSamePoint
            ? new List<Point2f>(1) { minPt2f }
            : new List<Point2f>(2) { minPt2f, maxPt2f };
        var extremaPositions = areSamePoint
            ? new List<Position>(1) { minPt.ToPosition() }
            : new List<Position>(2) { minPt.ToPosition(), maxPt.ToPosition() };

        result = new ContourExtremaComputationResult(
            MinPointExact: minPt,
            MaxPointExact: maxPt,
            MinPoint: minPt2f,
            MaxPoint: maxPt2f,
            ExtremaPoints: extremaPoints,
            ExtremaPositions: extremaPositions,
            MinIndex: minIndex,
            MaxIndex: maxIndex,
            MinValue: minValue,
            MaxValue: maxValue,
            SpanValue: NormalizeZero(spanValue),
            DirectionMode: settings.DirectionMode,
            CanonicalDirection: settings.CanonicalDirection,
            AngleDeg: settings.AngleDeg,
            ActiveReferencePoint: settings.ActiveReferencePoint,
            PointCount: count);
        return true;
    }

    private static int CompareTieBreak(
        IReadOnlyList<ContourExtremaPoint2D> contour,
        double[]? orthoMetrics,
        ContourExtremaDirectionMode mode,
        int indexA,
        int indexB)
    {
        var a = contour[indexA];
        var b = contour[indexB];
        int cmp;

        if (mode == ContourExtremaDirectionMode.Horizontal)
        {
            cmp = a.Y.CompareTo(b.Y);
            if (cmp != 0) return cmp;
            cmp = a.X.CompareTo(b.X);
            return cmp != 0 ? cmp : indexA.CompareTo(indexB);
        }

        if (mode == ContourExtremaDirectionMode.Angle && orthoMetrics is not null)
        {
            var orthoDiff = orthoMetrics[indexA] - orthoMetrics[indexB];
            if (Math.Abs(orthoDiff) > 1e-12)
            {
                return orthoDiff < 0.0 ? -1 : 1;
            }
        }

        cmp = a.X.CompareTo(b.X);
        if (cmp != 0) return cmp;
        cmp = a.Y.CompareTo(b.Y);
        return cmp != 0 ? cmp : indexA.CompareTo(indexB);
    }

    public static ContourExtremaCanvasPlan BuildCanvasPlan(
        IReadOnlyList<ContourExtremaPoint2D> contour,
        ContourExtremaComputationResult result,
        int padding = DefaultCanvasPadding,
        int maxCanvasDimension = MaxCanvasDimension)
    {
        ArgumentNullException.ThrowIfNull(contour);
        ArgumentNullException.ThrowIfNull(result);
        if (contour.Count == 0)
        {
            throw new ArgumentException("Contour must contain at least one point.", nameof(contour));
        }

        var safeMaxDim = Math.Clamp(maxCanvasDimension, Math.Max(MinCanvasWidth, MinCanvasHeight), SafeFixedPointDrawLimit);
        var safePadding = Math.Clamp(padding, 8, safeMaxDim / 4);
        var maxInnerSpan = Math.Max(1.0, safeMaxDim - (2.0 * safePadding));

        double minX = contour[0].X, maxX = contour[0].X, minY = contour[0].Y, maxY = contour[0].Y;
        for (var i = 1; i < contour.Count; i++)
        {
            var pt = contour[i];
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        if (result.DirectionMode == ContourExtremaDirectionMode.Distance && result.ActiveReferencePoint.HasValue)
        {
            var rp = result.ActiveReferencePoint.Value;
            if (rp.X < minX) minX = rp.X;
            if (rp.X > maxX) maxX = rp.X;
            if (rp.Y < minY) minY = rp.Y;
            if (rp.Y > maxY) maxY = rp.Y;
        }

        var worldBounds = new ContourExtremaBoundingBox(minX, minY, maxX, maxY);
        var rawSpanX = maxX - minX;
        var rawSpanY = maxY - minY;
        var useHalfSpanMapping = !double.IsFinite(rawSpanX) || !double.IsFinite(rawSpanY);

        double scale, scaledSpanX, scaledSpanY, halfMaxSpan = 1.0;
        if (!useHalfSpanMapping)
        {
            var maxSpan = Math.Max(rawSpanX, rawSpanY);
            if (maxSpan <= maxInnerSpan)
            {
                scale = 1.0;
                scaledSpanX = rawSpanX;
                scaledSpanY = rawSpanY;
            }
            else
            {
                scale = maxInnerSpan / maxSpan;
                scaledSpanX = rawSpanX * scale;
                scaledSpanY = rawSpanY * scale;
            }
        }
        else
        {
            var halfSpanX = (maxX * 0.5) - (minX * 0.5);
            var halfSpanY = (maxY * 0.5) - (minY * 0.5);
            halfMaxSpan = Math.Max(1.0, Math.Max(halfSpanX, halfSpanY));
            scale = (maxInnerSpan * 0.5) / halfMaxSpan;
            scaledSpanX = (halfSpanX / halfMaxSpan) * maxInnerSpan;
            scaledSpanY = (halfSpanY / halfMaxSpan) * maxInnerSpan;
        }

        var canvasWidth = Math.Clamp((int)Math.Ceiling(Math.Clamp(scaledSpanX, 0.0, maxInnerSpan)) + (2 * safePadding), MinCanvasWidth, safeMaxDim);
        var canvasHeight = Math.Clamp((int)Math.Ceiling(Math.Clamp(scaledSpanY, 0.0, maxInnerSpan)) + (2 * safePadding), MinCanvasHeight, safeMaxDim);
        var viewport = CreateSafeViewport(canvasWidth, canvasHeight);

        (double X, double Y) MapPoint(ContourExtremaPoint2D pt) =>
            !useHalfSpanMapping
                ? (((pt.X - minX) * scale) + safePadding, ((pt.Y - minY) * scale) + safePadding)
                : (((((pt.X * 0.5) - (minX * 0.5)) / halfMaxSpan) * maxInnerSpan) + safePadding,
                   ((((pt.Y * 0.5) - (minY * 0.5)) / halfMaxSpan) * maxInnerSpan) + safePadding);

        var contourSegments = new List<ContourExtremaCanvasSegment>(Math.Max(0, contour.Count - 1));
        ContourExtremaCanvasMarker? singleContourMarker = null;

        if (contour.Count == 1)
        {
            var mappedSingle = MapPoint(contour[0]);
            singleContourMarker = new ContourExtremaCanvasMarker(
                ClampCanvasX(mappedSingle.X, canvasWidth),
                ClampCanvasY(mappedSingle.Y, canvasHeight),
                3);
        }
        else
        {
            var prevMapped = MapPoint(contour[0]);
            for (var i = 1; i < contour.Count; i++)
            {
                var currMapped = MapPoint(contour[i]);
                if (TryClipSegmentLiangBarsky(prevMapped.X, prevMapped.Y, currMapped.X, currMapped.Y, viewport, out var clipped))
                {
                    var candidate = new ContourExtremaCanvasSegment(clipped.StartX, clipped.StartY, clipped.EndX, clipped.EndY);
                    var isRedundantZeroLength =
                        contourSegments.Count > 0 &&
                        candidate.StartX == candidate.EndX &&
                        candidate.StartY == candidate.EndY &&
                        contourSegments[^1].EndX == candidate.EndX &&
                        contourSegments[^1].EndY == candidate.EndY;
                    if (!isRedundantZeroLength)
                    {
                        contourSegments.Add(candidate);
                    }
                }

                prevMapped = currMapped;
            }
        }

        var mappedMin = MapPoint(result.MinPointExact);
        var mappedMax = MapPoint(result.MaxPointExact);
        var minMarker = new ContourExtremaCanvasMarker(ClampCanvasX(mappedMin.X, canvasWidth), ClampCanvasY(mappedMin.Y, canvasHeight), 6);
        var maxMarker = new ContourExtremaCanvasMarker(ClampCanvasX(mappedMax.X, canvasWidth), ClampCanvasY(mappedMax.Y, canvasHeight), 6);

        var minLabelAnchor = ResolveSafeLabelAnchor(minMarker.CenterX + 8, minMarker.CenterY, canvasWidth, canvasHeight);
        var maxLabelAnchor = ResolveSafeLabelAnchor(maxMarker.CenterX + 8, maxMarker.CenterY, canvasWidth, canvasHeight);
        if (minLabelAnchor == maxLabelAnchor)
        {
            var shiftedY = maxLabelAnchor.Y + 16 <= canvasHeight - 8
                ? maxLabelAnchor.Y + 16
                : Math.Max(14, maxLabelAnchor.Y - 16);
            maxLabelAnchor = (maxLabelAnchor.X, shiftedY);
        }

        ContourExtremaCanvasMarker? referenceMarker = null;
        ContourExtremaCanvasSegment? refToMinSeg = null;
        ContourExtremaCanvasSegment? refToMaxSeg = null;

        if (result.DirectionMode == ContourExtremaDirectionMode.Distance && result.ActiveReferencePoint.HasValue)
        {
            var mappedRef = MapPoint(result.ActiveReferencePoint.Value);
            referenceMarker = new ContourExtremaCanvasMarker(ClampCanvasX(mappedRef.X, canvasWidth), ClampCanvasY(mappedRef.Y, canvasHeight), 5);
            if (TryClipSegmentLiangBarsky(mappedRef.X, mappedRef.Y, mappedMin.X, mappedMin.Y, viewport, out var clippedRefMin))
            {
                refToMinSeg = new ContourExtremaCanvasSegment(clippedRefMin.StartX, clippedRefMin.StartY, clippedRefMin.EndX, clippedRefMin.EndY);
            }

            if (TryClipSegmentLiangBarsky(mappedRef.X, mappedRef.Y, mappedMax.X, mappedMax.Y, viewport, out var clippedRefMax))
            {
                refToMaxSeg = new ContourExtremaCanvasSegment(clippedRefMax.StartX, clippedRefMax.StartY, clippedRefMax.EndX, clippedRefMax.EndY);
            }
        }

        return new ContourExtremaCanvasPlan(
            Width: canvasWidth,
            Height: canvasHeight,
            Padding: safePadding,
            Scale: scale,
            WorldBounds: worldBounds,
            SafeViewport: viewport,
            ContourSegments: contourSegments,
            SingleContourMarker: singleContourMarker,
            MinMarker: minMarker,
            MaxMarker: maxMarker,
            MinLabelAnchor: minLabelAnchor,
            MaxLabelAnchor: maxLabelAnchor,
            ReferenceMarker: referenceMarker,
            ReferenceToMinSegment: refToMinSeg,
            ReferenceToMaxSegment: refToMaxSeg);
    }

    public static ContourExtremaViewport CreateSafeViewport(int canvasWidth, int canvasHeight) =>
        canvasWidth <= 0 || canvasHeight <= 0
            ? new ContourExtremaViewport(0.0, 0.0, 0.0, 0.0)
            : new ContourExtremaViewport(
                0.0,
                0.0,
                Math.Clamp(canvasWidth - 1.0, 0.0, SafeFixedPointDrawLimit),
                Math.Clamp(canvasHeight - 1.0, 0.0, SafeFixedPointDrawLimit));

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        ContourExtremaViewport viewport,
        out ContourExtremaClippedSegment clipped)
    {
        clipped = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            return false;
        }

        var origMinX = Math.Clamp(Math.Min(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var origMaxX = Math.Clamp(Math.Max(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var origMinY = Math.Clamp(Math.Min(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var origMaxY = Math.Clamp(Math.Max(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);

        double minX = origMinX, maxX = origMaxX, minY = origMinY, maxY = origMaxY;
        var dx = x1 - x0;
        var dy = y1 - y0;
        var scaleDown = 1.0;

        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            scaleDown = 0.25;
            x0 *= scaleDown; y0 *= scaleDown; x1 *= scaleDown; y1 *= scaleDown;
            minX *= scaleDown; maxX *= scaleDown; minY *= scaleDown; maxY *= scaleDown;
            dx = x1 - x0;
            dy = y1 - y0;
            if (!double.IsFinite(dx) || !double.IsFinite(dy))
            {
                return false;
            }
        }

        double t0 = 0.0, t1 = 1.0;
        if (!LiangBarskyClipTest(-dx, x0 - minX, ref t0, ref t1) ||
            !LiangBarskyClipTest(dx, maxX - x0, ref t0, ref t1) ||
            !LiangBarskyClipTest(-dy, y0 - minY, ref t0, ref t1) ||
            !LiangBarskyClipTest(dy, maxY - y0, ref t0, ref t1))
        {
            return false;
        }

        var invScale = 1.0 / scaleDown;
        var cx0 = Math.Clamp((x0 + (t0 * dx)) * invScale, origMinX, origMaxX);
        var cy0 = Math.Clamp((y0 + (t0 * dy)) * invScale, origMinY, origMaxY);
        var cx1 = Math.Clamp((x0 + (t1 * dx)) * invScale, origMinX, origMaxX);
        var cy1 = Math.Clamp((y0 + (t1 * dy)) * invScale, origMinY, origMaxY);

        clipped = new ContourExtremaClippedSegment(
            ClampToSafeFixedPointInt(cx0),
            ClampToSafeFixedPointInt(cy0),
            ClampToSafeFixedPointInt(cx1),
            ClampToSafeFixedPointInt(cy1),
            cx0, cy0, cx1, cy1);
        return true;
    }

    public static int ClampToSafeFixedPointInt(double coordinate) =>
        double.IsFinite(coordinate)
            ? (int)Math.Clamp(Math.Round(coordinate), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit)
            : 0;

    public static bool TryParseContourStrict(object? raw, out List<ContourExtremaPoint2D> contour, out string error)
    {
        contour = new List<ContourExtremaPoint2D>();
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail("Contour must contain at least one point.", out error);
        }

        switch (raw)
        {
            case bool:
                return Fail("Input 'Contour' must be a contour point collection, not a boolean.", out error);
            case IEnumerable<Point> ptsInt:
                return TryParseTypedContour(ptsInt, static p => (p.X, p.Y), out contour, out error);
            case IEnumerable<Point2f> pts2f:
                return TryParseTypedContour(pts2f, static p => (p.X, p.Y), out contour, out error);
            case IEnumerable<Point2d> pts2d:
                return TryParseTypedContour(pts2d, static p => (p.X, p.Y), out contour, out error);
            case IEnumerable<Position> ptsPos:
                return TryParseTypedContour(ptsPos, static p => (p.X, p.Y), out contour, out error);
            case IEnumerable<Vector2> ptsVec:
                return TryParseTypedContour(ptsVec, static p => (p.X, p.Y), out contour, out error);
            case IEnumerable<ContourExtremaPoint2D> corePts:
                return TryParseTypedContour(corePts, static p => (p.X, p.Y), out contour, out error);
            case JsonElement jsonElement:
                return TryParseContourJsonElement(jsonElement, out contour, out error);
            case string text:
            {
                var trimmed = text.Trim();
                if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(trimmed);
                        return TryParseContourJsonElement(doc.RootElement, out contour, out error);
                    }
                    catch (JsonException)
                    {
                        return Fail("Input 'Contour' contains invalid JSON contour syntax.", out error);
                    }
                }

                return Fail("Input 'Contour' must be a contour point collection.", out error);
            }
        }

        if (TryExtractNormalizedMap(raw!, "Contour", out _, out var mapErr) || !string.IsNullOrEmpty(mapErr))
        {
            return Fail("Input 'Contour' must be a list/array of points rather than a single dictionary.", out error);
        }

        if (raw is IEnumerable enumerable)
        {
            var idx = 0;
            foreach (var item in enumerable)
            {
                if (IsNullPayload(item))
                {
                    return Fail($"Input 'Contour' contains a null point element at index {idx}.", out error);
                }

                if (!TryParsePointStrict(item, $"Contour[{idx}]", out var parsedPt, out var itemError))
                {
                    return Fail(itemError, out error);
                }

                contour.Add(parsedPt);
                idx++;
            }

            return contour.Count > 0 || Fail("Contour must contain at least one point.", out error);
        }

        return Fail("Input 'Contour' must be a valid contour point collection.", out error);
    }

    private static bool TryParseTypedContour<T>(
        IEnumerable<T> source,
        Func<T, (double X, double Y)> selector,
        out List<ContourExtremaPoint2D> contour,
        out string error)
    {
        contour = source.TryGetNonEnumeratedCount(out var capacity)
            ? new List<ContourExtremaPoint2D>(capacity)
            : new List<ContourExtremaPoint2D>();
        error = string.Empty;

        var idx = 0;
        foreach (var item in source)
        {
            var (x, y) = selector(item);
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                return Fail($"[NonFiniteCoordinate] Input 'Contour' contains non-finite coordinates (NaN or Infinity) at index {idx}.", out error);
            }

            contour.Add(new ContourExtremaPoint2D(x, y));
            idx++;
        }

        return contour.Count > 0 || Fail("Contour must contain at least one point.", out error);
    }

    public static bool TryParsePointStrict(object? raw, string portName, out ContourExtremaPoint2D point, out string error)
    {
        point = default;
        error = string.Empty;

        if (IsNullPayload(raw))
        {
            return Fail($"Input '{portName}' is missing or null.", out error);
        }

        switch (raw)
        {
            case bool:
                return Fail($"Input '{portName}' cannot be a boolean value.", out error);
            case ContourExtremaPoint2D corePt:
                return ValidateCoordinates(corePt.X, corePt.Y, portName, out point, out error);
            case Position pos:
                return ValidateCoordinates(pos.X, pos.Y, portName, out point, out error);
            case Point2d pt2d:
                return ValidateCoordinates(pt2d.X, pt2d.Y, portName, out point, out error);
            case Point2f pt2f:
                return ValidateCoordinates(pt2f.X, pt2f.Y, portName, out point, out error);
            case Vector2 vec2:
                return ValidateCoordinates(vec2.X, vec2.Y, portName, out point, out error);
            case Point ptInt:
                point = new ContourExtremaPoint2D(ptInt.X, ptInt.Y);
                return true;
            case ValueTuple<double, double> vtDouble:
                return ValidateCoordinates(vtDouble.Item1, vtDouble.Item2, portName, out point, out error);
            case ValueTuple<float, float> vtFloat:
                return ValidateCoordinates(vtFloat.Item1, vtFloat.Item2, portName, out point, out error);
            case ValueTuple<int, int> vtInt:
                point = new ContourExtremaPoint2D(vtInt.Item1, vtInt.Item2);
                return true;
            case ValueTuple<long, long> vtLong:
                point = new ContourExtremaPoint2D(vtLong.Item1, vtLong.Item2);
                return true;
            case Tuple<double, double> tupDouble:
                return ValidateCoordinates(tupDouble.Item1, tupDouble.Item2, portName, out point, out error);
            case Tuple<float, float> tupFloat:
                return ValidateCoordinates(tupFloat.Item1, tupFloat.Item2, portName, out point, out error);
            case Tuple<int, int> tupInt:
                point = new ContourExtremaPoint2D(tupInt.Item1, tupInt.Item2);
                return true;
            case Tuple<long, long> tupLong:
                point = new ContourExtremaPoint2D(tupLong.Item1, tupLong.Item2);
                return true;
            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParsePointJsonObject(jsonElement, portName, out point, out error),
                    JsonValueKind.Array => TryParsePointJsonArray(jsonElement, portName, out point, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), portName, out point, out error),
                    _ => Fail($"Input '{portName}' has an unsupported JSON point payload ({jsonElement.ValueKind}).", out error)
                };
            case string text:
                return TryParsePointString(text, portName, out point, out error);
        }

        if (TryExtractNormalizedMap(raw!, portName, out var map, out var mapError))
        {
            return TryParsePointMap(map, portName, out point, out error);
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
                        ? $"[NonFiniteCoordinate] Input '{portName}' contains non-finite coordinates (NaN or Infinity)."
                        : $"Input '{portName}' coordinate sequence contains non-numeric values.",
                    out error);
            }

            point = new ContourExtremaPoint2D(sx, sy);
            return true;
        }

        return Fail($"Input '{portName}' is not a valid 2D point.", out error);
    }

    public static bool TryParseDirectionToken(object? raw, out ContourExtremaDirectionMode mode, out string canonicalDirection)
    {
        mode = ContourExtremaDirectionMode.Horizontal;
        canonicalDirection = DefaultDirection;

        var token = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            ContourExtremaDirectionMode typed => typed switch
            {
                ContourExtremaDirectionMode.Horizontal => "horizontal",
                ContourExtremaDirectionMode.Vertical => "vertical",
                ContourExtremaDirectionMode.Angle => "angle",
                ContourExtremaDirectionMode.Distance => "distance",
                _ => null
            },
            _ => null
        };

        if (string.IsNullOrEmpty(token)) return false;

        if (token.Equals("horizontal", StringComparison.OrdinalIgnoreCase) || token.Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            mode = ContourExtremaDirectionMode.Horizontal;
            canonicalDirection = "horizontal";
            return true;
        }

        if (token.Equals("vertical", StringComparison.OrdinalIgnoreCase) || token.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            mode = ContourExtremaDirectionMode.Vertical;
            canonicalDirection = "vertical";
            return true;
        }

        if (token.Equals("angle", StringComparison.OrdinalIgnoreCase))
        {
            mode = ContourExtremaDirectionMode.Angle;
            canonicalDirection = "angle";
            return true;
        }

        if (token.Equals("distance", StringComparison.OrdinalIgnoreCase))
        {
            mode = ContourExtremaDirectionMode.Distance;
            canonicalDirection = "distance";
            return true;
        }

        return false;
    }

    internal static double SafeHypot(double dx, double dy)
    {
        var ax = Math.Abs(dx);
        var ay = Math.Abs(dy);
        if (!double.IsFinite(ax) || !double.IsFinite(ay)) return double.NaN;

        var max = Math.Max(ax, ay);
        if (max == 0.0) return 0.0;

        var rx = ax / max;
        var ry = ay / max;
        return max * Math.Sqrt((rx * rx) + (ry * ry));
    }

    private static double SafeHypotOverflowProtected(double x1, double y1, double x2, double y2) =>
        SafeHypot((x1 * 0.5) - (x2 * 0.5), (y1 * 0.5) - (y2 * 0.5)) * 2.0;

    private static bool AreCoincidentPoints(ContourExtremaPoint2D a, ContourExtremaPoint2D b) =>
        Math.Abs(a.X - b.X) <= CoincidentPointTolerance &&
        Math.Abs(a.Y - b.Y) <= CoincidentPointTolerance;

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static int ClampCanvasX(double x, int width) =>
        (int)Math.Clamp(Math.Round(x), 0.0, Math.Min(Math.Max(0, width - 1), SafeFixedPointDrawLimit));

    private static int ClampCanvasY(double y, int height) =>
        (int)Math.Clamp(Math.Round(y), 0.0, Math.Min(Math.Max(0, height - 1), SafeFixedPointDrawLimit));

    private static (int X, int Y) ResolveSafeLabelAnchor(int preferredX, int preferredY, int canvasWidth, int canvasHeight) =>
        (Math.Clamp(preferredX, 4, Math.Min(Math.Max(4, canvasWidth - 44), SafeFixedPointDrawLimit)),
         Math.Clamp(preferredY, 14, Math.Min(Math.Max(14, canvasHeight - 8), SafeFixedPointDrawLimit)));

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0.0) return q >= 0.0;
        var r = q / p;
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

    private static bool TryParseContourJsonElement(JsonElement jsonElement, out List<ContourExtremaPoint2D> contour, out string error)
    {
        contour = new List<ContourExtremaPoint2D>();
        error = string.Empty;
        if (jsonElement.ValueKind != JsonValueKind.Array)
        {
            return Fail("Input 'Contour' JSON payload must be an array of points.", out error);
        }

        var idx = 0;
        foreach (var item in jsonElement.EnumerateArray())
        {
            if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return Fail($"Input 'Contour' contains a null point element at index {idx}.", out error);
            }

            if (!TryParsePointStrict(item, $"Contour[{idx}]", out var pt, out var itemError))
            {
                return Fail(itemError, out error);
            }

            contour.Add(pt);
            idx++;
        }

        return contour.Count > 0 || Fail("Contour must contain at least one point.", out error);
    }

    private static bool ValidateCoordinates(double x, double y, string portName, out ContourExtremaPoint2D point, out string error)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            point = default;
            return Fail($"[NonFiniteCoordinate] Input '{portName}' contains non-finite coordinates (NaN or Infinity).", out error);
        }

        point = new ContourExtremaPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointJsonObject(JsonElement element, string portName, out ContourExtremaPoint2D point, out string error)
    {
        point = default;
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in element.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(prop.Name))
            {
                return Fail($"Input '{portName}' JSON object contains an empty property name.", out error);
            }

            if (!map.TryAdd(prop.Name, prop.Value))
            {
                return Fail($"Input '{portName}' JSON object contains duplicate case-colliding key '{prop.Name}'.", out error);
            }
        }

        return TryParsePointMap(map, portName, out point, out error);
    }

    private static bool TryParsePointJsonArray(JsonElement element, string portName, out ContourExtremaPoint2D point, out string error)
    {
        point = default;
        if (element.GetArrayLength() != 2)
        {
            return Fail($"Input '{portName}' JSON coordinate array must contain exactly 2 elements.", out error);
        }

        var okX = TryParseCoordinateComponent(element[0], out var x, out var nfX);
        var okY = TryParseCoordinateComponent(element[1], out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[NonFiniteCoordinate] Input '{portName}' contains non-finite coordinates (NaN or Infinity)."
                    : $"Input '{portName}' JSON coordinate array contains non-numeric values.",
                out error);
        }

        point = new ContourExtremaPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(string? text, string portName, out ContourExtremaPoint2D point, out string error)
    {
        point = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail($"Input '{portName}' cannot be an empty coordinate string.", out error);
        }

        var trimmed = text.Trim();
        if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return TryParsePointStrict(doc.RootElement, portName, out point, out error);
            }
            catch (JsonException)
            {
                return Fail($"Input '{portName}' contains invalid JSON point syntax.", out error);
            }
        }

        if (trimmed.StartsWith('(') && trimmed.EndsWith(')') && trimmed.Length >= 5)
        {
            trimmed = trimmed[1..^1].Trim();
        }

        var parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || string.IsNullOrEmpty(parts[0]) || string.IsNullOrEmpty(parts[1]))
        {
            return Fail($"Input '{portName}' string must be formatted as 'x, y' or valid JSON.", out error);
        }

        var okX = TryParseCoordinateString(parts[0], out var x, out var nfX);
        var okY = TryParseCoordinateString(parts[1], out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[NonFiniteCoordinate] Input '{portName}' contains non-finite coordinates (NaN or Infinity)."
                    : $"Input '{portName}' contains invalid numeric coordinate text.",
                out error);
        }

        point = new ContourExtremaPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointMap(IReadOnlyDictionary<string, object?> map, string portName, out ContourExtremaPoint2D point, out string error)
    {
        point = default;
        if (!map.TryGetValue("X", out var rawX) || IsNullPayload(rawX) ||
            !map.TryGetValue("Y", out var rawY) || IsNullPayload(rawY))
        {
            return Fail($"Input '{portName}' dictionary must provide non-null 'X' and 'Y' coordinates.", out error);
        }

        var okX = TryParseCoordinateComponent(rawX!, out var x, out var nfX);
        var okY = TryParseCoordinateComponent(rawY!, out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[NonFiniteCoordinate] Input '{portName}' contains non-finite coordinates (NaN or Infinity)."
                    : $"Input '{portName}' dictionary contains non-numeric 'X' or 'Y' values.",
                out error);
        }

        point = new ContourExtremaPoint2D(x, y);
        error = string.Empty;
        return true;
    }

    private static bool TryExtractNormalizedMap(object raw, string portName, out Dictionary<string, object?> normalized, out string error)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;

        switch (raw)
        {
            case IEnumerable<KeyValuePair<string, object?>> pNullable:
                return TryPopulateMap(pNullable, portName, normalized, out error);
            case IEnumerable<KeyValuePair<string, double>> pDouble:
                return TryPopulateMap(pDouble, portName, normalized, out error);
            case IEnumerable<KeyValuePair<string, float>> pFloat:
                return TryPopulateMap(pFloat, portName, normalized, out error);
            case IEnumerable<KeyValuePair<string, int>> pInt:
                return TryPopulateMap(pInt, portName, normalized, out error);
            case IDictionary legacyDict:
                foreach (DictionaryEntry entry in legacyDict)
                {
                    if (entry.Key is null)
                    {
                        error = $"Input '{portName}' dictionary contains a null key.";
                        return false;
                    }

                    var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        error = $"Input '{portName}' dictionary contains an empty key.";
                        return false;
                    }

                    if (!normalized.TryAdd(key, entry.Value))
                    {
                        error = $"Input '{portName}' dictionary contains duplicate case-colliding key '{key}'.";
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }
    }

    private static bool TryPopulateMap<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> pairs,
        string portName,
        Dictionary<string, object?> normalized,
        out string error)
    {
        error = string.Empty;
        foreach (var kvp in pairs)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key))
            {
                error = $"Input '{portName}' dictionary contains an empty key.";
                return false;
            }

            if (!normalized.TryAdd(kvp.Key, kvp.Value))
            {
                error = $"Input '{portName}' dictionary contains duplicate case-colliding key '{kvp.Key}'.";
                return false;
            }
        }

        return true;
    }

    private static bool TryGetInputValue(IReadOnlyDictionary<string, object>? inputs, string key, out object? value)
    {
        if (inputs is null)
        {
            value = null;
            return false;
        }

        if (inputs.TryGetValue(key, out value)) return true;

        foreach (var pair in inputs)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryGetExplicitParameterValue(Operator @operator, string name, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        Parameter? matched = null;

        foreach (var parameter in @operator.Parameters)
        {
            if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (matched is not null)
                {
                    error = $"Operator contains duplicate parameter '{name}'.";
                    return false;
                }

                matched = parameter;
            }
        }

        if (matched is null) return false;
        value = matched.Value;
        return true;
    }

    private static bool TryReadStrictAngleDegParam(Operator @operator, out double angleDeg, out string error)
    {
        angleDeg = DefaultAngleDeg;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, "AngleDeg", out var raw, out var lookupError))
        {
            return string.IsNullOrEmpty(lookupError) || Fail(lookupError, out error);
        }

        if (IsNullPayload(raw)) return true;

        if (!TryParseCoordinateComponent(raw!, out var parsed, out var isNonFinite))
        {
            return Fail(isNonFinite ? "AngleDeg must be a finite number." : "AngleDeg must be a valid finite number.", out error);
        }

        if (parsed < MinAngleDeg || parsed > MaxAngleDeg)
        {
            return Fail($"AngleDeg must be between {MinAngleDeg:F0} and {MaxAngleDeg:F0} degrees.", out error);
        }

        angleDeg = NormalizeZero(parsed);
        return true;
    }

    private static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value, out string error)
    {
        value = defaultValue;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            return string.IsNullOrEmpty(lookupError) || Fail(lookupError, out error);
        }

        if (IsNullPayload(raw)) return true;

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jb):
                value = jb;
                return true;
            case string str when bool.TryParse(str.Trim(), out var sb):
                value = sb;
                return true;
            default:
                return Fail($"Parameter '{name}' must be a valid boolean.", out error);
        }
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool IsNullOrEmptyStringPayload(object? raw) =>
        raw switch
        {
            null => true,
            string s => string.IsNullOrWhiteSpace(s),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => true,
            JsonElement { ValueKind: JsonValueKind.String } je => string.IsNullOrWhiteSpace(je.GetString()),
            _ => false
        };

    private static bool TryParseCoordinateComponent(object raw, out double value, out bool isNonFinite)
    {
        value = double.NaN;
        isNonFinite = false;

        switch (raw)
        {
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
            case sbyte s8:
                value = s8;
                return true;
            case byte u8:
                value = u8;
                return true;
            case ushort u16:
                value = u16;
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
            case bool:
                return false;
            case string str:
                return TryParseCoordinateString(str, out value, out isNonFinite);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                isNonFinite = !double.IsFinite(jd);
                value = jd;
                return !isNonFinite;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseCoordinateString(je.GetString(), out value, out isNonFinite);
            default:
                return false;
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

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
