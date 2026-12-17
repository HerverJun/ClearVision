// PointLineDistanceCore.cs
// 零原生 OpenCV P/Invoke 依赖的点线距离测量纯托管双精度核心：
// 1. DistanceModel / Unit 参数严格解析（InvariantCulture + OrdinalIgnoreCase，拒绝非字符串伪造与异常吞没回退）
// 2. 多格式 Point / Line 双精度有限值严格解析（拒绝 bool / NaN / ±Infinity / Hashtable null 伪造 0 / 跨族冲突键 / 区域逗号陷阱，全程保持 double 不窄化 float）
// 3. 零长与近零长退化参考线段（hypot(dx, dy) <= 1e-6 px）严格失败关闭
// 4. 最近端点局部中心化双精度正交投影（消除 1e8+ 大坐标偏移下的灾难性抵消）、有符号/无符号距离与平移不变解析雅可比不确定度传播
// 5. OpenCV XY_SHIFT=16（[-16384, 16384]）定点安全视口 Liang-Barsky 裁剪与几何叠加规划

using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum PointLineDistanceModel
{
    Segment = 0,
    InfiniteLine = 1
}

internal enum PointLineDistanceUnit
{
    Pixel = 0
}

internal readonly record struct PointLinePoint2D(double X, double Y)
{
    public Position ToPosition() => new(X, Y);
}

internal readonly record struct PointLineSegment2D(double StartX, double StartY, double EndX, double EndY)
{
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double MidX => StartX + ((EndX - StartX) * 0.5);
    public double MidY => StartY + ((EndY - StartY) * 0.5);
    public double Length => PointLineDistanceCore.SafeHypot(EndX - StartX, EndY - StartY);
}

internal readonly record struct PointLineDistanceParameters(
    PointLineDistanceModel DistanceModel,
    string CanonicalDistanceModel,
    PointLineDistanceUnit Unit,
    string CanonicalUnit);

internal readonly record struct PointLineDistanceResult(
    double Distance,
    double SignedDistance,
    double SignedPerpendicularDistance,
    Position FootPoint,
    double FootPointX,
    double FootPointY,
    double DeltaX,
    double DeltaY,
    double ProjectionFactor,
    double ClampedProjectionFactor,
    bool IsClamped,
    double PointSigmaPx,
    double LineSigmaPx,
    double UncertaintyPx,
    double Confidence,
    PointLineDistanceModel DistanceModel,
    string CanonicalDistanceModel,
    string CanonicalUnit,
    PointLinePoint2D Point,
    PointLineSegment2D Line);

internal readonly record struct PointLineViewportEnvelope(double MinX, double MinY, double MaxX, double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) &&
        x >= MinX && x <= MaxX &&
        y >= MinY && y <= MaxY;
}

internal enum PointLineOverlayRole
{
    ReferenceSegment = 0,
    ExtensionGuide = 1,
    DistanceConnector = 2,
    QueryPointMarker = 3,
    FootPointMarker = 4
}

internal readonly record struct ClippedPointLineSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    double ExactStartX,
    double ExactStartY,
    double ExactEndX,
    double ExactEndY)
{
    public double ClippedLength => PointLineDistanceCore.SafeHypot(ExactEndX - ExactStartX, ExactEndY - ExactStartY);
}

internal readonly record struct PointLineOverlaySegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    PointLineOverlayRole Role,
    int Thickness);

internal readonly record struct PointLineOverlayMarker(
    int CenterX,
    int CenterY,
    int Radius,
    PointLineOverlayRole Role);

internal sealed record PointLineOverlayPlan(
    IReadOnlyList<PointLineOverlaySegment> Segments,
    IReadOnlyList<PointLineOverlayMarker> Markers,
    (int X, int Y) LabelAnchor,
    string LabelText);

internal static class PointLineDistanceCore
{
    public const string DefaultDistanceModel = "Segment";
    public const string DefaultUnit = "Pixel";
    public const double MinReferenceLineLengthPx = 1e-6;
    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;

    private static readonly string[] StartEndKeys = ["StartX", "StartY", "EndX", "EndY"];
    private static readonly string[] X1Y1X2Y2Keys = ["X1", "Y1", "X2", "Y2"];
    private static readonly string[] StartEndPointKeys = ["Start", "End"];
    private static readonly string[] P1P2PointKeys = ["P1", "P2"];
    private static readonly string[] Point1Point2Keys = ["Point1", "Point2"];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out PointLineDistanceParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryResolveDistanceModel(@operator, out var distanceModel, out var canonicalModel, out error))
        {
            return false;
        }

        if (!TryResolveUnit(@operator, out var unit, out var canonicalUnit, out error))
        {
            return false;
        }

        parameters = new PointLineDistanceParameters(distanceModel, canonicalModel, unit, canonicalUnit);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveDistanceModel(
        Operator @operator,
        out PointLineDistanceModel distanceModel,
        out string canonicalDistanceModel,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        distanceModel = PointLineDistanceModel.Segment;
        canonicalDistanceModel = DefaultDistanceModel;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, "DistanceModel", out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return Fail(lookupError, out error);
            }

            return true;
        }

        var token = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            PointLineDistanceModel typed => typed == PointLineDistanceModel.InfiniteLine ? "InfiniteLine" : "Segment",
            _ => null
        };

        if (string.IsNullOrEmpty(token))
        {
            return Fail("DistanceModel must be Segment or InfiniteLine.", out error);
        }

        if (token.Equals("Segment", StringComparison.OrdinalIgnoreCase))
        {
            distanceModel = PointLineDistanceModel.Segment;
            canonicalDistanceModel = "Segment";
            return true;
        }

        if (token.Equals("InfiniteLine", StringComparison.OrdinalIgnoreCase))
        {
            distanceModel = PointLineDistanceModel.InfiniteLine;
            canonicalDistanceModel = "InfiniteLine";
            return true;
        }

        return Fail("DistanceModel must be Segment or InfiniteLine.", out error);
    }

    public static bool TryResolveUnit(
        Operator @operator,
        out PointLineDistanceUnit unit,
        out string canonicalUnit,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        unit = PointLineDistanceUnit.Pixel;
        canonicalUnit = DefaultUnit;
        error = string.Empty;

        if (!TryGetExplicitParameterValue(@operator, "Unit", out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return Fail(lookupError, out error);
            }

            return true;
        }

        var token = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            PointLineDistanceUnit typed when typed == PointLineDistanceUnit.Pixel => "Pixel",
            _ => null
        };

        if (!string.IsNullOrEmpty(token) && token.Equals("Pixel", StringComparison.OrdinalIgnoreCase))
        {
            unit = PointLineDistanceUnit.Pixel;
            canonicalUnit = "Pixel";
            return true;
        }

        return Fail("Unit must be Pixel.", out error);
    }

    public static bool TryMeasure(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out PointLineDistanceResult result,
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
            return Fail("PointLineDistance requires Point and Line inputs.", out error);
        }

        if (!TryGetRequiredInput(inputs, "Point", out var rawPoint, out error))
        {
            return false;
        }

        if (!TryParsePointStrict(rawPoint, "Point", out var point, out var pointSigmaPx, out error))
        {
            return false;
        }

        if (!TryGetRequiredInput(inputs, "Line", out var rawLine, out error))
        {
            return false;
        }

        if (!TryParseLineStrict(rawLine, "Line", out var line, out var lineSigmaPx, out error))
        {
            return false;
        }

        return TryComputeGeometry(
            point,
            pointSigmaPx,
            line,
            lineSigmaPx,
            parameters,
            out result,
            out error);
    }

    public static bool TryComputeGeometry(
        PointLinePoint2D point,
        double pointSigmaPx,
        PointLineSegment2D line,
        double lineSigmaPx,
        PointLineDistanceParameters parameters,
        out PointLineDistanceResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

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
            return Fail("[DegenerateGeometry] Reference line coordinate span overflowed finite double bounds.", out error);
        }

        if (length <= MinReferenceLineLengthPx)
        {
            return Fail("[DegenerateGeometry] Reference line is zero-length or degenerate (length <= 1e-6 px).", out error);
        }

        var ux = vx / length;
        var uy = vy / length;

        // 选择距离待测点更近的线段端点作为局部双精度中心原点：
        // 在 1e8+ 大坐标偏移下，由 Sterbenz 引理可完全抵消高位偏移量，消除全局原点叉积 A*x + B*y + C 的灾难性有效数字损失。
        var dxStart = point.X - line.StartX;
        var dyStart = point.Y - line.StartY;
        var dxEnd = point.X - line.EndX;
        var dyEnd = point.Y - line.EndY;
        if (!double.IsFinite(dxStart) || !double.IsFinite(dyStart) ||
            !double.IsFinite(dxEnd) || !double.IsFinite(dyEnd))
        {
            return Fail("[DegenerateGeometry] Relative offset between Point and Line overflowed finite double bounds.", out error);
        }

        var distToStart = SafeHypot(dxStart, dyStart);
        var distToEnd = SafeHypot(dxEnd, dyEnd);
        if (!double.IsFinite(distToStart) || !double.IsFinite(distToEnd))
        {
            return Fail("[DegenerateGeometry] Point-to-endpoint Euclidean distance overflowed finite double bounds.", out error);
        }

        var anchorAtStart = distToStart <= distToEnd;
        double rawT;
        double signedPerp;
        double projFromAnchor;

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

        if (!double.IsFinite(rawT) || !double.IsFinite(signedPerp) || !double.IsFinite(projFromAnchor))
        {
            return Fail("[DegenerateGeometry] Orthogonal projection produced non-finite values.", out error);
        }

        signedPerp = NormalizeZero(signedPerp);

        var isSegmentModel = parameters.DistanceModel == PointLineDistanceModel.Segment;
        double effectiveT;
        bool isClamped;
        double footX;
        double footY;
        double deltaX;
        double deltaY;
        double distance;

        if (isSegmentModel && rawT <= 0.0)
        {
            effectiveT = 0.0;
            isClamped = rawT < 0.0;
            footX = line.StartX;
            footY = line.StartY;
            deltaX = -dxStart;
            deltaY = -dyStart;
            distance = distToStart;
        }
        else if (isSegmentModel && rawT >= 1.0)
        {
            effectiveT = 1.0;
            isClamped = rawT > 1.0;
            footX = line.EndX;
            footY = line.EndY;
            deltaX = -dxEnd;
            deltaY = -dyEnd;
            distance = distToEnd;
        }
        else
        {
            effectiveT = rawT;
            isClamped = false;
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

            // 在正交基 (u, n) 下，局部位移 FootPoint - Point = -signedPerp * n = (signedPerp * uy, -signedPerp * ux)，
            // 直接在局部相对域求解避免 FootPoint.X - Point.X 二次大坐标相减丢精度。
            deltaX = signedPerp * uy;
            deltaY = -signedPerp * ux;
            distance = Math.Abs(signedPerp);
        }

        distance = NormalizeZero(distance);
        deltaX = NormalizeZero(deltaX);
        deltaY = NormalizeZero(deltaY);
        var signedDistance = distance == 0.0
            ? 0.0
            : (signedPerp < 0.0 ? -distance : distance);

        var safePointSigma = double.IsFinite(pointSigmaPx) && pointSigmaPx > 0.0 ? pointSigmaPx : 0.0;
        var safeLineSigma = double.IsFinite(lineSigmaPx) && lineSigmaPx > 0.0 ? lineSigmaPx : 0.0;
        var uncertaintyPx = PropagateAnalyticalDistanceUncertainty(safePointSigma, safeLineSigma, effectiveT);
        var confidence = ComputeConfidence(uncertaintyPx);

        if (!double.IsFinite(footX) || !double.IsFinite(footY) ||
            !double.IsFinite(deltaX) || !double.IsFinite(deltaY) ||
            !double.IsFinite(distance) || !double.IsFinite(signedDistance) ||
            !double.IsFinite(uncertaintyPx) || !double.IsFinite(confidence))
        {
            return Fail("[DegenerateGeometry] Computed distance or foot point overflowed finite double bounds.", out error);
        }

        var footPoint = new Position(footX, footY);
        result = new PointLineDistanceResult(
            Distance: distance,
            SignedDistance: signedDistance,
            SignedPerpendicularDistance: signedPerp,
            FootPoint: footPoint,
            FootPointX: footX,
            FootPointY: footY,
            DeltaX: deltaX,
            DeltaY: deltaY,
            ProjectionFactor: NormalizeZero(rawT),
            ClampedProjectionFactor: NormalizeZero(effectiveT),
            IsClamped: isClamped,
            PointSigmaPx: safePointSigma,
            LineSigmaPx: safeLineSigma,
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            DistanceModel: parameters.DistanceModel,
            CanonicalDistanceModel: parameters.CanonicalDistanceModel,
            CanonicalUnit: parameters.CanonicalUnit,
            Point: point,
            Line: line);
        return true;
    }

    /// <summary>
    /// 基于局部正交标架的一阶解析雅可比不确定度传播：
    /// σ_d = sqrt(σ_P^2 + ((1 - t_eff)^2 + t_eff^2) * σ_L^2)。
    /// 相比全局坐标有限差分，完全消除大坐标 float 重量化阶梯噪声、步长越界失真与 d=0 绝对值尖点零导数伪完美置信度，且严格平移不变。
    /// </summary>
    public static double PropagateAnalyticalDistanceUncertainty(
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

    public static double ComputeConfidence(double uncertaintyPx)
    {
        if (!double.IsFinite(uncertaintyPx) || uncertaintyPx < 0.0)
        {
            return 0.0;
        }

        return Math.Clamp(1.0 / (1.0 + uncertaintyPx), 0.0, 1.0);
    }

    public static bool TryParsePointStrict(
        object? raw,
        string portName,
        out PointLinePoint2D point,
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

                point = new PointLinePoint2D(pos.X, pos.Y);
                sigmaPx = EstimatePointSigma(point);
                return true;
            case Point2d pt2d:
                if (!double.IsFinite(pt2d.X) || !double.IsFinite(pt2d.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new PointLinePoint2D(pt2d.X, pt2d.Y);
                sigmaPx = EstimatePointSigma(point);
                return true;
            case Point2f pt2f:
                if (!float.IsFinite(pt2f.X) || !float.IsFinite(pt2f.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new PointLinePoint2D(pt2f.X, pt2f.Y);
                sigmaPx = EstimatePointSigma(point);
                return true;
            case Vector2 vec2:
                if (!float.IsFinite(vec2.X) || !float.IsFinite(vec2.Y))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                point = new PointLinePoint2D(vec2.X, vec2.Y);
                sigmaPx = EstimatePointSigma(point);
                return true;
            case Point ptInt:
                point = new PointLinePoint2D(ptInt.X, ptInt.Y);
                sigmaPx = 0.5;
                return true;
            case ValueTuple<double, double> vtDouble:
                return ValidateParsedPoint(vtDouble.Item1, vtDouble.Item2, portName, out point, out sigmaPx, out error);
            case ValueTuple<float, float> vtFloat:
                return ValidateParsedPoint(vtFloat.Item1, vtFloat.Item2, portName, out point, out sigmaPx, out error);
            case ValueTuple<int, int> vtInt:
                point = new PointLinePoint2D(vtInt.Item1, vtInt.Item2);
                sigmaPx = 0.5;
                return true;
            case ValueTuple<long, long> vtLong:
                point = new PointLinePoint2D(vtLong.Item1, vtLong.Item2);
                sigmaPx = 0.5;
                return true;
            case ValueTuple<decimal, decimal> vtDec:
                return ValidateParsedPoint((double)vtDec.Item1, (double)vtDec.Item2, portName, out point, out sigmaPx, out error);
            case Tuple<double, double> tupDouble:
                return ValidateParsedPoint(tupDouble.Item1, tupDouble.Item2, portName, out point, out sigmaPx, out error);
            case Tuple<float, float> tupFloat:
                return ValidateParsedPoint(tupFloat.Item1, tupFloat.Item2, portName, out point, out sigmaPx, out error);
            case Tuple<int, int> tupInt:
                point = new PointLinePoint2D(tupInt.Item1, tupInt.Item2);
                sigmaPx = 0.5;
                return true;
            case Tuple<long, long> tupLong:
                point = new PointLinePoint2D(tupLong.Item1, tupLong.Item2);
                sigmaPx = 0.5;
                return true;
            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParsePointJsonObject(jsonElement, portName, out point, out sigmaPx, out error),
                    JsonValueKind.Array => TryParsePointJsonArray(jsonElement, portName, out point, out sigmaPx, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), portName, out point, out sigmaPx, out error),
                    _ => Fail($"Input '{portName}' has an unsupported JSON point payload ({jsonElement.ValueKind}).", out error)
                };
            case string text:
                return TryParsePointString(text, portName, out point, out sigmaPx, out error);
        }

        if (TryExtractNormalizedMap(raw!, portName, out var map, out var mapError))
        {
            return TryParsePointMap(map, portName, out point, out sigmaPx, out error);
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

            point = new PointLinePoint2D(sx, sy);
            sigmaPx = EstimatePointSigma(point);
            return true;
        }

        return Fail($"Input '{portName}' is missing or invalid.", out error);
    }

    public static bool TryParseLineStrict(
        object? raw,
        string portName,
        out PointLineSegment2D line,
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
            case bool or string:
                return Fail($"Input '{portName}' is not a valid line segment payload.", out error);
            case LineData ld:
                if (!float.IsFinite(ld.StartX) || !float.IsFinite(ld.StartY) ||
                    !float.IsFinite(ld.EndX) || !float.IsFinite(ld.EndY))
                {
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                }

                line = new PointLineSegment2D(ld.StartX, ld.StartY, ld.EndX, ld.EndY);
                sigmaPx = EstimateLineSigma(line);
                return true;
            case LineSegmentPoint segPt:
                line = new PointLineSegment2D(segPt.P1.X, segPt.P1.Y, segPt.P2.X, segPt.P2.Y);
                sigmaPx = 0.5;
                return true;
            case ValueTuple<Position, Position> vtPos:
                return TryBuildLineFromEndpointObjects(vtPos.Item1, vtPos.Item2, portName, out line, out sigmaPx, out error);
            case ValueTuple<Point2d, Point2d> vtPt2d:
                return TryBuildLineFromEndpointObjects(vtPt2d.Item1, vtPt2d.Item2, portName, out line, out sigmaPx, out error);
            case ValueTuple<Point2f, Point2f> vtPt2f:
                return TryBuildLineFromEndpointObjects(vtPt2f.Item1, vtPt2f.Item2, portName, out line, out sigmaPx, out error);
            case ValueTuple<Point, Point> vtPtInt:
                line = new PointLineSegment2D(vtPtInt.Item1.X, vtPtInt.Item1.Y, vtPtInt.Item2.X, vtPtInt.Item2.Y);
                sigmaPx = 0.5;
                return true;
            case ValueTuple<double, double, double, double> vt4d:
                return ValidateParsedLine(vt4d.Item1, vt4d.Item2, vt4d.Item3, vt4d.Item4, portName, out line, out sigmaPx, out error);
            case ValueTuple<float, float, float, float> vt4f:
                return ValidateParsedLine(vt4f.Item1, vt4f.Item2, vt4f.Item3, vt4f.Item4, portName, out line, out sigmaPx, out error);
            case ValueTuple<int, int, int, int> vt4i:
                line = new PointLineSegment2D(vt4i.Item1, vt4i.Item2, vt4i.Item3, vt4i.Item4);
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
                    _ => Fail($"Input '{portName}' has an unsupported JSON line payload ({jsonElement.ValueKind}).", out error)
                };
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

                line = new PointLineSegment2D(sx, sy, ex, ey);
                sigmaPx = EstimateLineSigma(line);
                return true;
            }

            return Fail($"Input '{portName}' sequence must contain either 2 endpoint points or 4 scalar coordinates.", out error);
        }

        return Fail($"Input '{portName}' is missing or invalid.", out error);
    }

    public static PointLineViewportEnvelope CreateSafeViewport(
        int imageWidth,
        int imageHeight,
        double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return new PointLineViewportEnvelope(0.0, 0.0, 0.0, 0.0);
        }

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return new PointLineViewportEnvelope(minX, minY, maxX, maxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        PointLineViewportEnvelope viewport,
        out ClippedPointLineSegment clipped)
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

        clipped = new ClippedPointLineSegment(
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

    public static PointLineOverlayPlan BuildOverlayPlan(
        PointLineDistanceResult measurement,
        int imageWidth,
        int imageHeight,
        double marginPx = DefaultViewportMarginPx)
    {
        var viewport = CreateSafeViewport(imageWidth, imageHeight, marginPx);
        var segments = new List<PointLineOverlaySegment>(4);
        var markers = new List<PointLineOverlayMarker>(2);

        if (TryClipSegmentLiangBarsky(
                measurement.Line.StartX,
                measurement.Line.StartY,
                measurement.Line.EndX,
                measurement.Line.EndY,
                viewport,
                out var refSeg))
        {
            segments.Add(new PointLineOverlaySegment(
                refSeg.StartX,
                refSeg.StartY,
                refSeg.EndX,
                refSeg.EndY,
                PointLineOverlayRole.ReferenceSegment,
                2));
        }

        if (measurement.DistanceModel == PointLineDistanceModel.InfiniteLine &&
            (measurement.ProjectionFactor < 0.0 || measurement.ProjectionFactor > 1.0))
        {
            var extAnchorX = measurement.ProjectionFactor < 0.0 ? measurement.Line.StartX : measurement.Line.EndX;
            var extAnchorY = measurement.ProjectionFactor < 0.0 ? measurement.Line.StartY : measurement.Line.EndY;
            if (TryClipSegmentLiangBarsky(
                    extAnchorX,
                    extAnchorY,
                    measurement.FootPointX,
                    measurement.FootPointY,
                    viewport,
                    out var extSeg) &&
                (extSeg.StartX != extSeg.EndX || extSeg.StartY != extSeg.EndY))
            {
                segments.Add(new PointLineOverlaySegment(
                    extSeg.StartX,
                    extSeg.StartY,
                    extSeg.EndX,
                    extSeg.EndY,
                    PointLineOverlayRole.ExtensionGuide,
                    1));
            }
        }

        if (TryClipSegmentLiangBarsky(
                measurement.Point.X,
                measurement.Point.Y,
                measurement.FootPointX,
                measurement.FootPointY,
                viewport,
                out var distSeg))
        {
            segments.Add(new PointLineOverlaySegment(
                distSeg.StartX,
                distSeg.StartY,
                distSeg.EndX,
                distSeg.EndY,
                PointLineOverlayRole.DistanceConnector,
                2));
        }

        if (viewport.Contains(measurement.Point.X, measurement.Point.Y))
        {
            markers.Add(new PointLineOverlayMarker(
                ClampToSafeFixedPointInt(measurement.Point.X),
                ClampToSafeFixedPointInt(measurement.Point.Y),
                4,
                PointLineOverlayRole.QueryPointMarker));
        }

        if (viewport.Contains(measurement.FootPointX, measurement.FootPointY))
        {
            markers.Add(new PointLineOverlayMarker(
                ClampToSafeFixedPointInt(measurement.FootPointX),
                ClampToSafeFixedPointInt(measurement.FootPointY),
                4,
                PointLineOverlayRole.FootPointMarker));
        }

        var labelText = string.Create(
            CultureInfo.InvariantCulture,
            $"Dist: {measurement.Distance:F3} px");

        var midX = measurement.Point.X + (measurement.DeltaX * 0.5);
        var midY = measurement.Point.Y + (measurement.DeltaY * 0.5);
        var labelAnchor = ResolveSafeLabelAnchor(midX, midY, segments, imageWidth, imageHeight, viewport);
        return new PointLineOverlayPlan(segments, markers, labelAnchor, labelText);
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

    internal static double EstimatePointSigma(PointLinePoint2D point) =>
        HasFractionalComponent(point.X) || HasFractionalComponent(point.Y) ? 0.05 : 0.5;

    internal static double EstimateLineSigma(PointLineSegment2D line) =>
        HasFractionalComponent(line.StartX) ||
        HasFractionalComponent(line.StartY) ||
        HasFractionalComponent(line.EndX) ||
        HasFractionalComponent(line.EndY)
            ? 0.05
            : 0.5;

    private static bool HasFractionalComponent(double value) =>
        double.IsFinite(value) && Math.Abs(value - Math.Round(value)) > 1e-6;

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static (int X, int Y) ResolveSafeLabelAnchor(
        double preferredX,
        double preferredY,
        IReadOnlyList<PointLineOverlaySegment> segments,
        int imageWidth,
        int imageHeight,
        PointLineViewportEnvelope viewport)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return (0, 0);
        }

        double rawX;
        double rawY;
        if (double.IsFinite(preferredX) && double.IsFinite(preferredY) &&
            preferredX >= 0.0 && preferredX <= imageWidth - 1.0 &&
            preferredY >= 0.0 && preferredY <= imageHeight - 1.0)
        {
            rawX = preferredX + 8.0;
            rawY = preferredY - 8.0;
        }
        else if (segments.Count > 0)
        {
            var seg = segments[^1];
            rawX = ((seg.StartX + seg.EndX) * 0.5) + 8.0;
            rawY = ((seg.StartY + seg.EndY) * 0.5) - 8.0;
        }
        else
        {
            rawX = 12.0;
            rawY = 24.0;
        }

        var maxImgX = Math.Max(0.0, imageWidth - 1.0);
        var minImgY = imageHeight >= 20 ? 18.0 : 0.0;
        var maxImgY = Math.Max(0.0, imageHeight - 1.0);
        var clampedX = Math.Clamp(rawX, Math.Max(viewport.MinX, 0.0), Math.Min(viewport.MaxX, maxImgX));
        var clampedY = Math.Clamp(rawY, Math.Max(viewport.MinY, minImgY), Math.Min(viewport.MaxY, maxImgY));
        return (ClampToSafeFixedPointInt(clampedX), ClampToSafeFixedPointInt(clampedY));
    }

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= double.Epsilon)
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

    private static bool TryGetExplicitParameterValue(
        Operator @operator,
        string canonicalName,
        out object rawValue,
        out string error)
    {
        rawValue = null!;
        error = string.Empty;

        Parameter? exactMatch = null;
        Parameter? caseInsensitiveMatch = null;
        var exactCount = 0;
        var caseInsensitiveCount = 0;

        foreach (var param in @operator.Parameters)
        {
            if (param?.Name is null)
            {
                continue;
            }

            if (param.Name.Equals(canonicalName, StringComparison.Ordinal))
            {
                exactMatch ??= param;
                exactCount++;
            }
            else if (param.Name.Equals(canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                caseInsensitiveMatch ??= param;
                caseInsensitiveCount++;
            }
        }

        if (exactCount > 1 || (exactCount == 0 && caseInsensitiveCount > 1))
        {
            error = $"Duplicate parameter entries detected for '{canonicalName}'.";
            return false;
        }

        var selected = exactMatch is not null && !IsNullPayload(exactMatch.Value)
            ? exactMatch
            : (caseInsensitiveMatch ?? exactMatch);
        if (selected is null || IsNullPayload(selected.Value))
        {
            return false;
        }

        rawValue = selected.Value!;
        return true;
    }

    private static bool TryGetRequiredInput(
        IReadOnlyDictionary<string, object> inputs,
        string portName,
        out object? rawValue,
        out string error)
    {
        rawValue = null;
        error = string.Empty;

        var matchCount = 0;
        foreach (var kvp in inputs)
        {
            if (kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                rawValue = kvp.Value;
                matchCount++;
            }
        }

        if (matchCount == 0)
        {
            return Fail($"Input '{portName}' is missing or invalid.", out error);
        }

        if (matchCount > 1)
        {
            return Fail($"Input dictionary contains duplicate case-colliding keys for '{portName}'.", out error);
        }

        if (IsNullPayload(rawValue))
        {
            return Fail($"Input '{portName}' is missing or invalid.", out error);
        }

        return true;
    }

    private static bool ValidateParsedPoint(
        double x,
        double y,
        string portName,
        out PointLinePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
        }

        point = new PointLinePoint2D(x, y);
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
        out PointLineSegment2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || !double.IsFinite(ex) || !double.IsFinite(ey))
        {
            return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
        }

        line = new PointLineSegment2D(sx, sy, ex, ey);
        sigmaPx = EstimateLineSigma(line);
        error = string.Empty;
        return true;
    }

    private static bool TryBuildLineFromEndpointObjects(
        object? rawStart,
        object? rawEnd,
        string portName,
        out PointLineSegment2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        if (!TryParsePointStrict(rawStart, $"{portName}.Start", out var pStart, out var s1, out error) ||
            !TryParsePointStrict(rawEnd, $"{portName}.End", out var pEnd, out var s2, out error))
        {
            return false;
        }

        line = new PointLineSegment2D(pStart.X, pStart.Y, pEnd.X, pEnd.Y);
        sigmaPx = Math.Min(s1, s2) < 0.5 ? 0.05 : EstimateLineSigma(line);
        return true;
    }

    private static bool TryParsePointJsonObject(
        JsonElement element,
        string portName,
        out PointLinePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (!TryExtractJsonObjectMap(element, portName, out var map, out error))
        {
            return false;
        }

        return TryParsePointMap(map, portName, out point, out sigmaPx, out error);
    }

    private static bool TryParsePointJsonArray(
        JsonElement element,
        string portName,
        out PointLinePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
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
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' JSON coordinate array contains invalid numeric values.",
                out error);
        }

        point = new PointLinePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out PointLinePoint2D point,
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

        point = new PointLinePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(
        string? rawText,
        string portName,
        out PointLinePoint2D point,
        out double sigmaPx,
        out string error)
    {
        point = default;
        sigmaPx = 0.0;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return Fail($"Input '{portName}' coordinate text is empty.", out error);
        }

        var span = rawText.AsSpan().Trim();
        if (span.Length >= 2)
        {
            var first = span[0];
            var last = span[^1];
            if ((first == '(' && last == ')') || (first == '[' && last == ']'))
            {
                span = span[1..^1].Trim();
            }
            else if (first is '(' or '[' || last is ')' or ']')
            {
                return Fail($"Input '{portName}' coordinate text has mismatched brackets.", out error);
            }
        }

        var normalized = span.ToString();
        var parts = normalized.Split(',');
        if (parts.Length != 2)
        {
            return Fail($"Input '{portName}' coordinate text must contain exactly two comma-separated InvariantCulture numbers.", out error);
        }

        var okX = TryParseCoordinateString(parts[0], out var x, out var nfX);
        var okY = TryParseCoordinateString(parts[1], out var y, out var nfY);
        if (!okX || !okY)
        {
            return Fail(
                nfX || nfY
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' coordinate text is not a valid InvariantCulture numeric pair.",
                out error);
        }

        point = new PointLinePoint2D(x, y);
        sigmaPx = EstimatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParseLineJsonObject(
        JsonElement element,
        string portName,
        out PointLineSegment2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        if (!TryExtractJsonObjectMap(element, portName, out var map, out error))
        {
            return false;
        }

        return TryParseLineMap(map, portName, out line, out sigmaPx, out error);
    }

    private static bool TryParseLineJsonArray(
        JsonElement element,
        string portName,
        out PointLineSegment2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;
        var count = element.GetArrayLength();
        if (count == 2 &&
            element[0].ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
            element[1].ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            return TryBuildLineFromEndpointObjects(element[0], element[1], portName, out line, out sigmaPx, out error);
        }

        if (count == 4)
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
                        : $"Input '{portName}' JSON coordinate array contains invalid numeric values.",
                    out error);
                }

            line = new PointLineSegment2D(sx, sy, ex, ey);
            sigmaPx = EstimateLineSigma(line);
            error = string.Empty;
            return true;
        }

        return Fail($"Input '{portName}' JSON line array must contain 4 scalar coordinates or 2 endpoint objects/arrays.", out error);
    }

    private static bool TryParseLineMap(
        IReadOnlyDictionary<string, object?> map,
        string portName,
        out PointLineSegment2D line,
        out double sigmaPx,
        out string error)
    {
        line = default;
        sigmaPx = 0.0;

        var hasStartEndScalars = HasAnyKey(map, StartEndKeys);
        var hasX1Y1X2Y2Scalars = HasAnyKey(map, X1Y1X2Y2Keys);
        var hasStartEndPoints = HasAnyKey(map, StartEndPointKeys);
        var hasP1P2Points = HasAnyKey(map, P1P2PointKeys);
        var hasPoint1Point2 = HasAnyKey(map, Point1Point2Keys);

        var matchedFamilies =
            (hasStartEndScalars ? 1 : 0) +
            (hasX1Y1X2Y2Scalars ? 1 : 0) +
            (hasStartEndPoints ? 1 : 0) +
            (hasP1P2Points ? 1 : 0) +
            (hasPoint1Point2 ? 1 : 0);

        if (matchedFamilies == 0)
        {
            return Fail($"Input '{portName}' dictionary does not contain recognized line coordinate fields.", out error);
        }

        if (matchedFamilies > 1)
        {
            return Fail($"Input '{portName}' dictionary mixes conflicting line coordinate key families.", out error);
        }

        if (hasStartEndScalars || hasX1Y1X2Y2Scalars)
        {
            var keys = hasStartEndScalars ? StartEndKeys : X1Y1X2Y2Keys;
            if (!map.TryGetValue(keys[0], out var r0) || IsNullPayload(r0) ||
                !map.TryGetValue(keys[1], out var r1) || IsNullPayload(r1) ||
                !map.TryGetValue(keys[2], out var r2) || IsNullPayload(r2) ||
                !map.TryGetValue(keys[3], out var r3) || IsNullPayload(r3))
            {
                return Fail(
                    $"Input '{portName}' dictionary must provide non-null ({keys[0]}, {keys[1]}, {keys[2]}, {keys[3]}) fields.",
                    out error);
            }

            var ok0 = TryParseCoordinateComponent(r0!, out var sx, out var nf0);
            var ok1 = TryParseCoordinateComponent(r1!, out var sy, out var nf1);
            var ok2 = TryParseCoordinateComponent(r2!, out var ex, out var nf2);
            var ok3 = TryParseCoordinateComponent(r3!, out var ey, out var nf3);
            if (!ok0 || !ok1 || !ok2 || !ok3)
            {
                return Fail(
                    nf0 || nf1 || nf2 || nf3
                        ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                        : $"Input '{portName}' dictionary contains invalid numeric coordinate values.",
                    out error);
            }

            line = new PointLineSegment2D(sx, sy, ex, ey);
            sigmaPx = EstimateLineSigma(line);
            error = string.Empty;
            return true;
        }

        var pointPairKeys = hasStartEndPoints
            ? StartEndPointKeys
            : (hasP1P2Points ? P1P2PointKeys : Point1Point2Keys);

        if (!map.TryGetValue(pointPairKeys[0], out var rawEp1) || IsNullPayload(rawEp1) ||
            !map.TryGetValue(pointPairKeys[1], out var rawEp2) || IsNullPayload(rawEp2))
        {
            return Fail(
                $"Input '{portName}' dictionary must provide non-null '{pointPairKeys[0]}' and '{pointPairKeys[1]}' endpoints.",
                out error);
        }

        return TryBuildLineFromEndpointObjects(rawEp1, rawEp2, portName, out line, out sigmaPx, out error);
    }

    private static bool HasAnyKey(IReadOnlyDictionary<string, object?> map, string[] keys)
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

    private static bool TryExtractJsonObjectMap(
        JsonElement element,
        string portName,
        out Dictionary<string, object?> map,
        out string error)
    {
        map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;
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

        return true;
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
                    error = $"Input '{portName}' dictionary contains duplicate case-colliding key '{kvp.Key}'.";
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
                    error = $"Input '{portName}' dictionary contains duplicate case-colliding key '{kvp.Key}'.";
                    return false;
                }
            }

            return true;
        }

        if (raw is IDictionary legacyDict)
        {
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

                // 严格保留 entry.Value（含 null），绝不以 ?? 0.0 静默伪造零坐标！
                if (!normalized.TryAdd(key, entry.Value))
                {
                    error = $"Input '{portName}' dictionary contains duplicate case-colliding key '{key}'.";
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static bool IsScalarCoordinateCandidate(object? raw) =>
        raw is double or float or int or long or short or sbyte or byte or ushort or uint or ulong or decimal or bool or string or
            JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False };

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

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
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        // 严格禁用 NumberStyles.AllowThousands，防止 de-DE / tr-TR 用户误传 "1,234" 时在 InvariantCulture 下被当作千分位静默放大 1000 倍。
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
