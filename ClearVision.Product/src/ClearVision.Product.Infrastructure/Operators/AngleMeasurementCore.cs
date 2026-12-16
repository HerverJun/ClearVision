// AngleMeasurementCore.cs
// 零原生 OpenCV 依赖的角度测量纯托管核心：
// 1. 两线（Line1/Line2）与三点（Point1/Point2/Point3）成对失败关闭解析，禁止单侧连线或部分端口与默认参数静默混用
// 2. 零长线段 / 重合顶点（< 1e-6 px）与非有限坐标严格拦截
// 3. 平行线无交点判定、尺度无关单位向量夹角与角度/弧度/不确定度一致折算
// 4. OpenCV XY_SHIFT=16（[-16384, 16384]）定点安全视口 Liang-Barsky 裁剪与远交点虚线叠加规划

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

public enum AngleUnitKind { Degree = 0, Radian = 1 }

internal readonly record struct ExactLineSegment2D(double StartX, double StartY, double EndX, double EndY)
{
    public double MidX => (StartX + EndX) * 0.5;
    public double MidY => (StartY + EndY) * 0.5;
    public double Length => AngleMeasurementCore.SafeHypot(EndX - StartX, EndY - StartY);
}

internal readonly record struct ResolvedAngleGeometry(
    Position Point1,
    Position Point2,
    Position Point3,
    double Point1SigmaPx,
    double VertexSigmaPx,
    double Point3SigmaPx,
    ExactLineSegment2D? ExactLine1,
    ExactLineSegment2D? ExactLine2,
    LineData? Line1,
    LineData? Line2,
    bool IsLineMode,
    bool HasIntersection,
    string SourceMode)
{
    public Position VertexPosition => Point2;
    public double AveragePointSigmaPx => (Point1SigmaPx + VertexSigmaPx + Point3SigmaPx) / 3.0;
}

internal readonly record struct AngleMeasurementResult(
    double Angle,
    double AngleDegrees,
    double AngleRadians,
    string CanonicalUnit,
    AngleUnitKind UnitKind,
    Position Vertex,
    bool HasIntersection,
    string InputMode,
    double UncertaintyPx,
    double UncertaintyDeg,
    double UncertaintyRad,
    double Confidence,
    ResolvedAngleGeometry Geometry);

public readonly record struct AngleViewportEnvelope(double MinX, double MinY, double MaxX, double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) && double.IsFinite(y) && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

public readonly record struct SafePixelPoint2D(int X, int Y);

public readonly record struct ClippedPixelSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    double ExactStartX,
    double ExactStartY,
    double ExactEndX,
    double ExactEndY)
{
    public double ClippedLength => AngleMeasurementCore.SafeHypot(ExactEndX - ExactStartX, ExactEndY - ExactStartY);
}

public enum AngleOverlayColorRole
{
    PrimaryArmOrLine1 = 0,
    SecondaryLine2 = 1,
    ExtensionGuide = 2,
    Point1Marker = 3,
    VertexMarker = 4,
    Point3Marker = 5,
    AngleArc = 6
}

public readonly record struct AngleOverlaySegmentItem(int StartX, int StartY, int EndX, int EndY, AngleOverlayColorRole Role, int Thickness);
public readonly record struct AngleOverlayCircleItem(int CenterX, int CenterY, int Radius, AngleOverlayColorRole Role);

internal sealed record AngleOverlayPlan(
    IReadOnlyList<AngleOverlaySegmentItem> Segments,
    IReadOnlyList<AngleOverlayCircleItem> Circles,
    IReadOnlyList<SafePixelPoint2D> ArcPolyline,
    bool HasVertexMarker,
    SafePixelPoint2D LabelAnchor,
    string LabelText);

public sealed class AngleMeasurementImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle) =>
        imageInputPorts.Select(port =>
        {
            var variants = new List<ImageContractVariant>(28);
            variants.AddRange(ImageContractVariantFactory.Allowed(
                "Default", AdmittedDepths, [1, 3, 4],
                "Verified CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA inputs for geometric angle overlay visualization.",
                (depth, channels) => depth == "CV_8U" && channels == 3
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
                "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR canvas conversion.",
                "Visualization Image output is always CV_8UC3; scalar angle and vertex outputs are double precision.",
                "Angle geometry is computed in subpixel coordinate space; visualization canvas maps source intensity range affinely to 8-bit BGR (constant frames map to 0).",
                "E2_OPERATOR_AND_PACKAGE_TESTS",
                failureCode: "IMAGE_NONFINITE_INPUT",
                inputValuePolicy: depth => depth == "CV_32F"
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", AdmittedDepths, [2],
                "Two-channel images have no defined grayscale/BGR visualization conversion.",
                "IMAGE_CHANNELS_UNSUPPORTED", "E2_OPERATOR_AND_PACKAGE_TESTS"));
            variants.AddRange(ImageContractVariantFactory.Rejected(
                "Default", RejectedDepths, [1, 2, 3, 4],
                "Signed integer and 64-bit floating-point depths are outside the verified visualization input contract.",
                "IMAGE_DEPTH_UNSUPPORTED", "E2_OPERATOR_AND_PACKAGE_TESTS"));

            return new ImageInputContract(
                port, AdmittedDepths, [1, 3, 4], ["CV_8U"],
                "Exact support is declared for CV_8U, CV_16U, and CV_32F 1/3/4-channel images.",
                "CV_8U C1/C4 convert to CV_8UC3; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] CV_8UC3 visualization canvas.",
                "Visualization Image output is always CV_8UC3.",
                "Subpixel coordinate domain for geometry; 8-bit BGR canvas for overlay rendering.",
                variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
                OperatorImageContractResolver.ContractVersion);
        }).ToArray();
}

internal static class AngleMeasurementCore
{
    public const double MinGeometryArmLengthPx = 1e-6;
    public const double ParallelSinThreshold = 1e-12;
    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;

    public const int DefaultPoint1X = 0;
    public const int DefaultPoint1Y = 0;
    public const int DefaultPoint2X = 100;
    public const int DefaultPoint2Y = 100;
    public const int DefaultPoint3X = 200;
    public const int DefaultPoint3Y = 0;
    public const string DefaultUnit = "Degree";

    private const double DashLengthPx = 8.0;
    private const double DashGapPx = 6.0;
    private const int MaxDashCountPerExtension = 512;
    private const double ArcMarkerRadiusPx = 18.0;
    private const int ArcPolylineSampleCount = 16;

    private static readonly (string Name, int DefaultValue)[] FallbackCoordinateParameters =
    [
        ("Point1X", DefaultPoint1X), ("Point1Y", DefaultPoint1Y),
        ("Point2X", DefaultPoint2X), ("Point2Y", DefaultPoint2Y),
        ("Point3X", DefaultPoint3X), ("Point3Y", DefaultPoint3Y)
    ];

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        if (!TryResolveUnit(@operator, out _, out _, out var unitError))
            return ValidationResult.Invalid(unitError);

        foreach (var (paramName, defaultVal) in FallbackCoordinateParameters)
        {
            if (!TryReadCoordinateParameter(@operator, paramName, defaultVal, out _, out var coordError))
                return ValidationResult.Invalid(coordError);
        }

        return ValidationResult.Valid();
    }

    public static bool TryResolveUnit(
        Operator @operator,
        out AngleUnitKind unitKind,
        out string canonicalUnit,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        unitKind = AngleUnitKind.Degree;
        canonicalUnit = DefaultUnit;
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "Unit", out var raw))
            return true;

        var text = raw switch
        {
            string s => s.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString()?.Trim(),
            AngleUnitKind kind => kind == AngleUnitKind.Radian ? "Radian" : "Degree",
            _ => null
        };

        if (string.IsNullOrEmpty(text))
            return Fail("Unit must be Degree or Radian.", out error);

        if (text.Equals("Degree", StringComparison.OrdinalIgnoreCase))
        {
            unitKind = AngleUnitKind.Degree;
            canonicalUnit = "Degree";
            return true;
        }

        if (text.Equals("Radian", StringComparison.OrdinalIgnoreCase))
        {
            unitKind = AngleUnitKind.Radian;
            canonicalUnit = "Radian";
            return true;
        }

        return Fail("Unit must be Degree or Radian.", out error);
    }

    public static bool TryMeasure(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out AngleMeasurementResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = default;

        if (!TryResolveUnit(@operator, out var unitKind, out var canonicalUnit, out error) ||
            !TryResolveGeometry(@operator, inputs, out var geometry, out error))
        {
            return false;
        }

        double angleRadians;
        double uncertaintyDeg;
        if (geometry.IsLineMode && geometry.ExactLine1 is { } line1 && geometry.ExactLine2 is { } line2)
        {
            var dx1 = line1.EndX - line1.StartX;
            var dy1 = line1.EndY - line1.StartY;
            var dx2 = line2.EndX - line2.StartX;
            var dy2 = line2.EndY - line2.StartY;
            var len1 = SafeHypot(dx1, dy1);
            var len2 = SafeHypot(dx2, dy2);
            if (!double.IsFinite(len1) || len1 < MinGeometryArmLengthPx ||
                !double.IsFinite(len2) || len2 < MinGeometryArmLengthPx)
            {
                return Fail("[DegenerateGeometry] Input line length must be at least 1e-6 px.", out error);
            }

            var u1x = dx1 / len1;
            var u1y = dy1 / len1;
            var u2x = dx2 / len2;
            var u2y = dy2 / len2;
            var cross = (u1x * u2y) - (u1y * u2x);
            var dot = (u1x * u2x) + (u1y * u2y);
            angleRadians = Math.Atan2(Math.Abs(cross), Math.Abs(dot));

            var sigma1Rad = (Math.Sqrt(2.0) * geometry.Point1SigmaPx) / len1;
            var sigma2Rad = (Math.Sqrt(2.0) * geometry.Point3SigmaPx) / len2;
            uncertaintyDeg = SafeHypot(sigma1Rad, sigma2Rad) * (180.0 / Math.PI);
        }
        else
        {
            var v1x = geometry.Point1.X - geometry.Point2.X;
            var v1y = geometry.Point1.Y - geometry.Point2.Y;
            var v2x = geometry.Point3.X - geometry.Point2.X;
            var v2y = geometry.Point3.Y - geometry.Point2.Y;
            var len1 = SafeHypot(v1x, v1y);
            var len2 = SafeHypot(v2x, v2y);
            if (!double.IsFinite(len1) || len1 < MinGeometryArmLengthPx ||
                !double.IsFinite(len2) || len2 < MinGeometryArmLengthPx)
            {
                return Fail("[DegenerateGeometry] Angle vertex has zero-length or degenerate arm (< 1e-6 px).", out error);
            }

            var u1x = v1x / len1;
            var u1y = v1y / len1;
            var u2x = v2x / len2;
            var u2y = v2y / len2;
            var cross = (u1x * u2y) - (u1y * u2x);
            var dot = (u1x * u2x) + (u1y * u2y);
            angleRadians = Math.Atan2(Math.Abs(cross), dot);

            uncertaintyDeg = PropagateThreePointAngleUncertaintyDegrees(
                len1, geometry.Point1SigmaPx, geometry.VertexSigmaPx, len2, geometry.Point3SigmaPx);
        }

        var angleDegrees = angleRadians * (180.0 / Math.PI);
        var uncertaintyRadOut = uncertaintyDeg * (Math.PI / 180.0);
        var primaryAngle = unitKind == AngleUnitKind.Radian ? angleRadians : angleDegrees;

        if (!double.IsFinite(primaryAngle) || !double.IsFinite(angleDegrees) || !double.IsFinite(angleRadians) ||
            !double.IsFinite(uncertaintyDeg) || !double.IsFinite(uncertaintyRadOut) ||
            !double.IsFinite(geometry.VertexPosition.X) || !double.IsFinite(geometry.VertexPosition.Y))
        {
            return Fail("[DegenerateGeometry] Computed angle geometry produced non-finite values.", out error);
        }

        result = new AngleMeasurementResult(
            primaryAngle, angleDegrees, angleRadians, canonicalUnit, unitKind,
            geometry.VertexPosition, geometry.HasIntersection, geometry.SourceMode,
            geometry.AveragePointSigmaPx, uncertaintyDeg, uncertaintyRadOut,
            ComputeConfidence(uncertaintyDeg), geometry);
        return true;
    }

    public static bool TryResolveGeometry(
        Operator @operator,
        Dictionary<string, object>? inputs,
        out ResolvedAngleGeometry geometry,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        geometry = default;
        error = string.Empty;

        var hasLine1Key = TryGetExplicitInput(inputs, "Line1", out var rawLine1);
        var hasLine2Key = TryGetExplicitInput(inputs, "Line2", out var rawLine2);
        if (hasLine1Key || hasLine2Key)
            return TryResolveTwoLinesMode(hasLine1Key, rawLine1, hasLine2Key, rawLine2, out geometry, out error);

        var hasPoint1Key = TryGetExplicitInput(inputs, "Point1", out var rawPoint1);
        var hasPoint2Key = TryGetExplicitInput(inputs, "Point2", out var rawPoint2);
        var hasPoint3Key = TryGetExplicitInput(inputs, "Point3", out var rawPoint3);
        if (hasPoint1Key || hasPoint2Key || hasPoint3Key)
        {
            return TryResolveThreePointPortsMode(
                hasPoint1Key, rawPoint1, hasPoint2Key, rawPoint2, hasPoint3Key, rawPoint3, out geometry, out error);
        }

        return TryResolveFallbackParameterMode(@operator, out geometry, out error);
    }

    public static AngleViewportEnvelope CreateSafeViewport(
        int imageWidth,
        int imageHeight,
        double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
            return new AngleViewportEnvelope(0.0, 0.0, 0.0, 0.0);

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return new AngleViewportEnvelope(minX, minY, maxX, maxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        AngleViewportEnvelope viewport,
        out ClippedPixelSegment clipped)
    {
        clipped = default;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
            return false;

        var minX = Math.Clamp(Math.Min(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp(Math.Max(viewport.MinX, viewport.MaxX), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(Math.Min(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp(Math.Max(viewport.MinY, viewport.MaxY), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);

        var dx = x1 - x0;
        var dy = y1 - y0;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
            return false;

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

        clipped = new ClippedPixelSegment(
            ClampToSafeFixedPointInt(cx0), ClampToSafeFixedPointInt(cy0),
            ClampToSafeFixedPointInt(cx1), ClampToSafeFixedPointInt(cy1),
            cx0, cy0, cx1, cy1);
        return true;
    }

    public static int ClampToSafeFixedPointInt(double coordinate) =>
        double.IsFinite(coordinate)
            ? (int)Math.Clamp(Math.Round(coordinate), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit)
            : 0;

    public static AngleOverlayPlan BuildOverlayPlan(
        AngleMeasurementResult measurement,
        int imageWidth,
        int imageHeight)
    {
        var viewport = CreateSafeViewport(imageWidth, imageHeight, DefaultViewportMarginPx);
        var segments = new List<AngleOverlaySegmentItem>(16);
        var circles = new List<AngleOverlayCircleItem>(3);
        var arcPolyline = new List<SafePixelPoint2D>();
        var hasVertexMarker = false;
        var labelText = string.Create(
            CultureInfo.InvariantCulture,
            $"Angle: {measurement.Angle:F4} {measurement.CanonicalUnit}");

        if (measurement.Geometry.IsLineMode &&
            measurement.Geometry.ExactLine1 is { } line1 &&
            measurement.Geometry.ExactLine2 is { } line2)
        {
            if (TryClipSegmentLiangBarsky(line1.StartX, line1.StartY, line1.EndX, line1.EndY, viewport, out var c1))
                segments.Add(new AngleOverlaySegmentItem(c1.StartX, c1.StartY, c1.EndX, c1.EndY, AngleOverlayColorRole.PrimaryArmOrLine1, 2));
            if (TryClipSegmentLiangBarsky(line2.StartX, line2.StartY, line2.EndX, line2.EndY, viewport, out var c2))
                segments.Add(new AngleOverlaySegmentItem(c2.StartX, c2.StartY, c2.EndX, c2.EndY, AngleOverlayColorRole.SecondaryLine2, 2));

            if (measurement.HasIntersection)
            {
                var intersection = measurement.Vertex;
                AppendDashedExtensionIfOutsideSegment(line1, intersection, viewport, segments);
                AppendDashedExtensionIfOutsideSegment(line2, intersection, viewport, segments);

                if (viewport.Contains(intersection.X, intersection.Y))
                {
                    hasVertexMarker = true;
                    circles.Add(new AngleOverlayCircleItem(
                        ClampToSafeFixedPointInt(intersection.X), ClampToSafeFixedPointInt(intersection.Y),
                        5, AngleOverlayColorRole.VertexMarker));
                    BuildTwoLineAcuteArcPolyline(line1, line2, intersection, viewport, arcPolyline);
                }
            }

            var lineAnchor = ResolveTwoLineLabelAnchor(measurement, line1, line2, hasVertexMarker, segments, imageWidth, imageHeight, viewport);
            return new AngleOverlayPlan(segments, circles, arcPolyline, hasVertexMarker, lineAnchor, labelText);
        }

        var p1 = measurement.Geometry.Point1;
        var p2 = measurement.Geometry.Point2;
        var p3 = measurement.Geometry.Point3;

        if (TryClipSegmentLiangBarsky(p1.X, p1.Y, p2.X, p2.Y, viewport, out var arm1))
            segments.Add(new AngleOverlaySegmentItem(arm1.StartX, arm1.StartY, arm1.EndX, arm1.EndY, AngleOverlayColorRole.PrimaryArmOrLine1, 2));
        if (TryClipSegmentLiangBarsky(p2.X, p2.Y, p3.X, p3.Y, viewport, out var arm2))
            segments.Add(new AngleOverlaySegmentItem(arm2.StartX, arm2.StartY, arm2.EndX, arm2.EndY, AngleOverlayColorRole.PrimaryArmOrLine1, 2));

        if (viewport.Contains(p1.X, p1.Y))
            circles.Add(new AngleOverlayCircleItem(ClampToSafeFixedPointInt(p1.X), ClampToSafeFixedPointInt(p1.Y), 5, AngleOverlayColorRole.Point1Marker));
        if (viewport.Contains(p2.X, p2.Y))
        {
            hasVertexMarker = true;
            circles.Add(new AngleOverlayCircleItem(ClampToSafeFixedPointInt(p2.X), ClampToSafeFixedPointInt(p2.Y), 5, AngleOverlayColorRole.VertexMarker));
            BuildThreePointInteriorArcPolyline(p1, p2, p3, viewport, arcPolyline);
        }

        if (viewport.Contains(p3.X, p3.Y))
            circles.Add(new AngleOverlayCircleItem(ClampToSafeFixedPointInt(p3.X), ClampToSafeFixedPointInt(p3.Y), 5, AngleOverlayColorRole.Point3Marker));

        var pointAnchor = ResolveThreePointLabelAnchor(p2, hasVertexMarker, segments, imageWidth, imageHeight, viewport);
        return new AngleOverlayPlan(segments, circles, arcPolyline, hasVertexMarker, pointAnchor, labelText);
    }

    internal static double SafeHypot(double dx, double dy)
    {
        var ax = Math.Abs(dx);
        var ay = Math.Abs(dy);
        if (!double.IsFinite(ax) || !double.IsFinite(ay))
            return double.NaN;

        var max = Math.Max(ax, ay);
        if (max == 0.0)
            return 0.0;

        var rx = ax / max;
        var ry = ay / max;
        return max * Math.Sqrt((rx * rx) + (ry * ry));
    }

    private static bool TryResolveTwoLinesMode(
        bool hasLine1Key,
        object? rawLine1,
        bool hasLine2Key,
        object? rawLine2,
        out ResolvedAngleGeometry geometry,
        out string error)
    {
        geometry = default;
        if (!hasLine1Key || IsNullPayload(rawLine1))
            return Fail("Two-line angle measurement requires both 'Line1' and 'Line2'; 'Line1' is missing or null.", out error);
        if (!hasLine2Key || IsNullPayload(rawLine2))
            return Fail("Two-line angle measurement requires both 'Line1' and 'Line2'; 'Line2' is missing or null.", out error);

        if (!TryParseLineStrict(rawLine1!, "Line1", out var exactLine1, out var lineData1, out var sigma1, out error) ||
            !TryParseLineStrict(rawLine2!, "Line2", out var exactLine2, out var lineData2, out var sigma2, out error))
        {
            return false;
        }

        var len1 = exactLine1.Length;
        var len2 = exactLine2.Length;
        if (!double.IsFinite(len1) || len1 < MinGeometryArmLengthPx)
            return Fail("[DegenerateGeometry] Line1 is zero-length or degenerate (< 1e-6 px).", out error);
        if (!double.IsFinite(len2) || len2 < MinGeometryArmLengthPx)
            return Fail("[DegenerateGeometry] Line2 is zero-length or degenerate (< 1e-6 px).", out error);

        var hasIntersection = TryComputeInfiniteLineIntersection(exactLine1, len1, exactLine2, len2, out var intersection);
        var fallbackMidpoint = new Position((exactLine1.MidX + exactLine2.MidX) * 0.5, (exactLine1.MidY + exactLine2.MidY) * 0.5);
        if (!double.IsFinite(fallbackMidpoint.X) || !double.IsFinite(fallbackMidpoint.Y))
            return Fail("[DegenerateGeometry] Line midpoint coordinates overflowed finite bounds.", out error);

        var vertex = hasIntersection ? intersection : fallbackMidpoint;
        geometry = new ResolvedAngleGeometry(
            new Position(exactLine1.StartX, exactLine1.StartY),
            vertex,
            new Position(exactLine2.EndX, exactLine2.EndY),
            sigma1, Math.Max(sigma1, sigma2), sigma2,
            exactLine1, exactLine2, lineData1, lineData2,
            IsLineMode: true, HasIntersection: hasIntersection,
            SourceMode: hasIntersection ? "TwoLines" : "TwoLinesNoIntersection");
        return true;
    }

    private static bool TryResolveThreePointPortsMode(
        bool hasPoint1Key, object? rawPoint1,
        bool hasPoint2Key, object? rawPoint2,
        bool hasPoint3Key, object? rawPoint3,
        out ResolvedAngleGeometry geometry,
        out string error)
    {
        geometry = default;
        if (!hasPoint1Key || !hasPoint2Key || !hasPoint3Key)
        {
            return Fail(
                "Three-point angle measurement requires 'Point1', 'Point2', and 'Point3' together; partial point port wiring cannot mix with fallback parameters.",
                out error);
        }

        if (IsNullPayload(rawPoint1) || IsNullPayload(rawPoint2) || IsNullPayload(rawPoint3))
            return Fail("Three-point angle measurement requires non-null 'Point1', 'Point2', and 'Point3' inputs.", out error);

        if (!TryParsePointStrict(rawPoint1!, "Point1", out var point1, out var sigma1, out error) ||
            !TryParsePointStrict(rawPoint2!, "Point2", out var point2, out var sigma2, out error) ||
            !TryParsePointStrict(rawPoint3!, "Point3", out var point3, out var sigma3, out error) ||
            !ValidateThreePointArms(point1, point2, point3, out error))
        {
            return false;
        }

        geometry = new ResolvedAngleGeometry(
            point1, point2, point3, sigma1, sigma2, sigma3,
            null, null, null, null, IsLineMode: false, HasIntersection: true, SourceMode: "ThreePointsInput");
        return true;
    }

    private static bool TryResolveFallbackParameterMode(
        Operator @operator,
        out ResolvedAngleGeometry geometry,
        out string error)
    {
        geometry = default;
        if (!TryReadCoordinateParameter(@operator, "Point1X", DefaultPoint1X, out var p1x, out error) ||
            !TryReadCoordinateParameter(@operator, "Point1Y", DefaultPoint1Y, out var p1y, out error) ||
            !TryReadCoordinateParameter(@operator, "Point2X", DefaultPoint2X, out var p2x, out error) ||
            !TryReadCoordinateParameter(@operator, "Point2Y", DefaultPoint2Y, out var p2y, out error) ||
            !TryReadCoordinateParameter(@operator, "Point3X", DefaultPoint3X, out var p3x, out error) ||
            !TryReadCoordinateParameter(@operator, "Point3Y", DefaultPoint3Y, out var p3y, out error))
        {
            return false;
        }

        var point1 = new Position(p1x, p1y);
        var point2 = new Position(p2x, p2y);
        var point3 = new Position(p3x, p3y);
        if (!ValidateThreePointArms(point1, point2, point3, out error))
            return false;

        geometry = new ResolvedAngleGeometry(
            point1, point2, point3,
            EstimateCoordinatePointSigma(point1),
            EstimateCoordinatePointSigma(point2),
            EstimateCoordinatePointSigma(point3),
            null, null, null, null, IsLineMode: false, HasIntersection: true, SourceMode: "ThreePointsParameters");
        return true;
    }

    private static bool ValidateThreePointArms(Position point1, Position vertexPoint2, Position point3, out string error)
    {
        error = string.Empty;
        var len1 = SafeHypot(point1.X - vertexPoint2.X, point1.Y - vertexPoint2.Y);
        var len2 = SafeHypot(point3.X - vertexPoint2.X, point3.Y - vertexPoint2.Y);
        return double.IsFinite(len1) && len1 >= MinGeometryArmLengthPx &&
               double.IsFinite(len2) && len2 >= MinGeometryArmLengthPx
            || Fail("[DegenerateGeometry] Angle vertex has zero-length or degenerate arm (< 1e-6 px).", out error);
    }

    private static bool TryComputeInfiniteLineIntersection(
        ExactLineSegment2D first, double len1, ExactLineSegment2D second, double len2, out Position intersection)
    {
        intersection = MeasurementGeometryHelper.NoIntersection;
        var u1x = (first.EndX - first.StartX) / len1;
        var u1y = (first.EndY - first.StartY) / len1;
        var u2x = (second.EndX - second.StartX) / len2;
        var u2y = (second.EndY - second.StartY) / len2;
        var unitCross = (u1x * u2y) - (u1y * u2x);
        if (!double.IsFinite(unitCross) || Math.Abs(unitCross) < ParallelSinThreshold)
            return false;

        var deltaX = second.StartX - first.StartX;
        var deltaY = second.StartY - first.StartY;
        var distanceAlongFirst = ((deltaX * u2y) - (deltaY * u2x)) / unitCross;
        var ix = first.StartX + (distanceAlongFirst * u1x);
        var iy = first.StartY + (distanceAlongFirst * u1y);
        if (!double.IsFinite(ix) || !double.IsFinite(iy))
            return false;

        intersection = new Position(ix, iy);
        return true;
    }

    private static double PropagateThreePointAngleUncertaintyDegrees(
        double firstArmLength, double firstSigmaPx, double vertexSigmaPx, double secondArmLength, double thirdSigmaPx)
    {
        var firstArmSigma = SafeHypot(firstSigmaPx, vertexSigmaPx);
        var secondArmSigma = SafeHypot(thirdSigmaPx, vertexSigmaPx);
        return SafeHypot(firstArmSigma / firstArmLength, secondArmSigma / secondArmLength) * (180.0 / Math.PI);
    }

    private static double ComputeConfidence(double uncertaintyDeg) =>
        double.IsFinite(uncertaintyDeg) && uncertaintyDeg >= 0.0
            ? Math.Clamp(1.0 / (1.0 + (uncertaintyDeg * 4.0)), 0.0, 1.0)
            : 0.0;

    private static void AppendDashedExtensionIfOutsideSegment(
        ExactLineSegment2D line,
        Position intersection,
        AngleViewportEnvelope viewport,
        List<AngleOverlaySegmentItem> segments)
    {
        var minX = Math.Min(line.StartX, line.EndX) - 1e-6;
        var maxX = Math.Max(line.StartX, line.EndX) + 1e-6;
        var minY = Math.Min(line.StartY, line.EndY) - 1e-6;
        var maxY = Math.Max(line.StartY, line.EndY) + 1e-6;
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
                segments.Add(new AngleOverlaySegmentItem(sx, sy, ex, ey, AngleOverlayColorRole.ExtensionGuide, 1));
            dashCount++;
        }
    }

    private static void BuildTwoLineAcuteArcPolyline(
        ExactLineSegment2D line1, ExactLineSegment2D line2, Position intersection,
        AngleViewportEnvelope viewport, List<SafePixelPoint2D> arcPoints)
    {
        var r1 = ChooseOutwardRayDirection(line1, intersection);
        var r2 = ChooseOutwardRayDirection(line2, intersection);
        if ((r1.X * r2.X) + (r1.Y * r2.Y) < 0.0)
            r2 = (-r2.X, -r2.Y);
        BuildArcSamplePoints(intersection, r1, r2, viewport, arcPoints);
    }

    private static void BuildThreePointInteriorArcPolyline(
        Position p1, Position vertex, Position p3, AngleViewportEnvelope viewport, List<SafePixelPoint2D> arcPoints)
    {
        var len1 = SafeHypot(p1.X - vertex.X, p1.Y - vertex.Y);
        var len2 = SafeHypot(p3.X - vertex.X, p3.Y - vertex.Y);
        if (len1 < 8.0 || len2 < 8.0)
            return;

        var r1 = ((p1.X - vertex.X) / len1, (p1.Y - vertex.Y) / len1);
        var r2 = ((p3.X - vertex.X) / len2, (p3.Y - vertex.Y) / len2);
        BuildArcSamplePoints(vertex, r1, r2, viewport, arcPoints, Math.Min(ArcMarkerRadiusPx, Math.Min(len1, len2) * 0.35));
    }

    private static void BuildArcSamplePoints(
        Position center, (double X, double Y) unitRay1, (double X, double Y) unitRay2,
        AngleViewportEnvelope viewport, List<SafePixelPoint2D> arcPoints, double radius = ArcMarkerRadiusPx)
    {
        var a1 = Math.Atan2(unitRay1.Y, unitRay1.X);
        var a2 = Math.Atan2(unitRay2.Y, unitRay2.X);
        var delta = a2 - a1;
        while (delta <= -Math.PI) delta += 2.0 * Math.PI;
        while (delta > Math.PI) delta -= 2.0 * Math.PI;
        if (Math.Abs(delta) < 1e-3)
            return;

        for (var i = 0; i <= ArcPolylineSampleCount; i++)
        {
            var theta = a1 + (delta * i / ArcPolylineSampleCount);
            var px = center.X + (radius * Math.Cos(theta));
            var py = center.Y + (radius * Math.Sin(theta));
            if (!viewport.Contains(px, py))
            {
                arcPoints.Clear();
                return;
            }

            arcPoints.Add(new SafePixelPoint2D(ClampToSafeFixedPointInt(px), ClampToSafeFixedPointInt(py)));
        }
    }

    private static (double X, double Y) ChooseOutwardRayDirection(ExactLineSegment2D line, Position intersection)
    {
        var toMidX = line.MidX - intersection.X;
        var toMidY = line.MidY - intersection.Y;
        var toMidLen = SafeHypot(toMidX, toMidY);
        if (toMidLen >= 1e-3)
            return (toMidX / toMidLen, toMidY / toMidLen);

        var dx = line.EndX - line.StartX;
        var dy = line.EndY - line.StartY;
        var len = SafeHypot(dx, dy);
        return len > 0.0 ? (dx / len, dy / len) : (1.0, 0.0);
    }

    private static SafePixelPoint2D ResolveTwoLineLabelAnchor(
        AngleMeasurementResult measurement, ExactLineSegment2D line1, ExactLineSegment2D line2,
        bool hasVisibleVertex, IReadOnlyList<AngleOverlaySegmentItem> segments,
        int imageWidth, int imageHeight, AngleViewportEnvelope viewport)
    {
        if (hasVisibleVertex && IsInsideImage(measurement.Vertex.X, measurement.Vertex.Y, imageWidth, imageHeight))
            return ClampLabelAnchor(measurement.Vertex.X + 8.0, measurement.Vertex.Y - 8.0, imageWidth, imageHeight, viewport);

        var midX = (line1.MidX + line2.MidX) * 0.5;
        var midY = (line1.MidY + line2.MidY) * 0.5;
        return viewport.Contains(midX, midY)
            ? ClampLabelAnchor(midX + 8.0, midY - 8.0, imageWidth, imageHeight, viewport)
            : FallbackLabelAnchorFromVisibleSegments(segments, imageWidth, imageHeight, viewport);
    }

    private static SafePixelPoint2D ResolveThreePointLabelAnchor(
        Position vertex, bool hasVisibleVertex, IReadOnlyList<AngleOverlaySegmentItem> segments,
        int imageWidth, int imageHeight, AngleViewportEnvelope viewport) =>
        hasVisibleVertex && IsInsideImage(vertex.X, vertex.Y, imageWidth, imageHeight)
            ? ClampLabelAnchor(vertex.X + 8.0, vertex.Y - 8.0, imageWidth, imageHeight, viewport)
            : FallbackLabelAnchorFromVisibleSegments(segments, imageWidth, imageHeight, viewport);

    private static SafePixelPoint2D FallbackLabelAnchorFromVisibleSegments(
        IReadOnlyList<AngleOverlaySegmentItem> segments, int imageWidth, int imageHeight, AngleViewportEnvelope viewport)
    {
        if (segments.Count > 0)
        {
            var first = segments[0];
            return ClampLabelAnchor(((first.StartX + first.EndX) * 0.5) + 8.0, ((first.StartY + first.EndY) * 0.5) - 8.0, imageWidth, imageHeight, viewport);
        }

        return ClampLabelAnchor(12.0, 24.0, imageWidth, imageHeight, viewport);
    }

    private static SafePixelPoint2D ClampLabelAnchor(
        double rawX, double rawY, int imageWidth, int imageHeight, AngleViewportEnvelope viewport)
    {
        var maxImgX = Math.Max(0.0, imageWidth - 1.0);
        var minImgY = imageHeight >= 20 ? 18.0 : 0.0;
        var maxImgY = Math.Max(0.0, imageHeight - 1.0);
        var x = Math.Clamp(rawX, Math.Max(viewport.MinX, 0.0), Math.Min(viewport.MaxX, maxImgX));
        var y = Math.Clamp(rawY, Math.Max(viewport.MinY, minImgY), Math.Min(viewport.MaxY, maxImgY));
        return new SafePixelPoint2D(ClampToSafeFixedPointInt(x), ClampToSafeFixedPointInt(y));
    }

    private static bool IsInsideImage(double x, double y, int width, int height) =>
        width > 0 && height > 0 && x >= 0.0 && x <= width - 1.0 && y >= 0.0 && y <= height - 1.0;

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= double.Epsilon)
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

    private static bool TryGetExplicitInput(Dictionary<string, object>? inputs, string portName, out object? rawValue)
    {
        rawValue = null;
        if (inputs == null)
            return false;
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

        return false;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool TryParsePointStrict(object raw, string portName, out Position point, out double sigmaPx, out string error)
    {
        point = new Position(0.0, 0.0);
        sigmaPx = 0.0;
        error = string.Empty;

        switch (raw)
        {
            case Position pos:
                if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                point = pos;
                sigmaPx = 0.05;
                return true;
            case Point intPoint:
                point = new Position(intPoint.X, intPoint.Y);
                sigmaPx = 0.5;
                return true;
            case Point2f floatPoint:
                if (!float.IsFinite(floatPoint.X) || !float.IsFinite(floatPoint.Y))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                point = new Position(floatPoint.X, floatPoint.Y);
                sigmaPx = 0.08;
                return true;
            case Point2d doublePoint:
                if (!double.IsFinite(doublePoint.X) || !double.IsFinite(doublePoint.Y))
                    return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);
                point = new Position(doublePoint.X, doublePoint.Y);
                sigmaPx = 0.05;
                return true;
            case JsonElement jsonElement:
                return jsonElement.ValueKind switch
                {
                    JsonValueKind.Object => TryParsePointJsonObject(jsonElement, portName, out point, out sigmaPx, out error),
                    JsonValueKind.String => TryParsePointString(jsonElement.GetString(), portName, out point, out sigmaPx, out error),
                    _ => Fail($"Input '{portName}' has an unsupported JSON point payload.", out error)
                };
            case string text:
                return TryParsePointString(text, portName, out point, out sigmaPx, out error);
        }

        if (TryExtractNormalizedDictionary(raw, out var dictionary))
        {
            if (!dictionary.TryGetValue("X", out var rawX) || !dictionary.TryGetValue("Y", out var rawY) || rawX == null || rawY == null)
                return Fail($"Input '{portName}' dictionary must contain non-null 'X' and 'Y' fields.", out error);

            var okX = TryParseCoordinateComponent(rawX, out var x, out var xNonFinite);
            var okY = TryParseCoordinateComponent(rawY, out var y, out var yNonFinite);
            if (!okX || !okY)
            {
                return Fail(
                    xNonFinite || yNonFinite
                        ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                        : $"Input '{portName}' dictionary has invalid numeric 'X' or 'Y' coordinates.",
                    out error);
            }

            point = new Position(x, y);
            sigmaPx = EstimateCoordinatePointSigma(point);
            return true;
        }

        return Fail($"Input '{portName}' could not be parsed as a valid 2D point.", out error);
    }

    private static bool TryParsePointJsonObject(
        JsonElement element, string portName, out Position point, out double sigmaPx, out string error)
    {
        point = new Position(0.0, 0.0);
        sigmaPx = 0.0;
        bool hasX = false, hasY = false;
        double x = 0.0, y = 0.0;

        foreach (var prop in element.EnumerateObject())
        {
            if (prop.Name.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseCoordinateComponent(prop.Value, out x, out var nf))
                    return Fail(nf ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates." : $"Input '{portName}' JSON field 'X' is invalid.", out error);
                hasX = true;
            }
            else if (prop.Name.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseCoordinateComponent(prop.Value, out y, out var nf))
                    return Fail(nf ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates." : $"Input '{portName}' JSON field 'Y' is invalid.", out error);
                hasY = true;
            }
        }

        if (!hasX || !hasY)
            return Fail($"Input '{portName}' JSON object must contain 'X' and 'Y' fields.", out error);

        point = new Position(x, y);
        sigmaPx = EstimateCoordinatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParsePointString(string? rawText, string portName, out Position point, out double sigmaPx, out string error)
    {
        point = new Position(0.0, 0.0);
        sigmaPx = 0.0;
        if (string.IsNullOrWhiteSpace(rawText))
            return Fail($"Input '{portName}' string coordinate is empty.", out error);

        var parts = rawText.Trim().Trim('(', ')', '[', ']', ' ').Split(',');
        if (parts.Length != 2)
            return Fail($"Input '{portName}' coordinate text must contain two comma-separated InvariantCulture numbers.", out error);

        var okX = TryParseCoordinateString(parts[0], out var x, out var xNonFinite);
        var okY = TryParseCoordinateString(parts[1], out var y, out var yNonFinite);
        if (!okX || !okY)
        {
            return Fail(
                xNonFinite || yNonFinite
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' coordinate text is not a valid InvariantCulture numeric pair.",
                out error);
        }

        point = new Position(x, y);
        sigmaPx = EstimateCoordinatePointSigma(point);
        error = string.Empty;
        return true;
    }

    private static bool TryParseLineStrict(
        object raw, string portName, out ExactLineSegment2D exactLine, out LineData lineData, out double sigmaPx, out string error)
    {
        exactLine = default;
        lineData = new LineData();
        sigmaPx = 0.0;
        error = string.Empty;

        if (raw is LineData ld)
        {
            if (!float.IsFinite(ld.StartX) || !float.IsFinite(ld.StartY) || !float.IsFinite(ld.EndX) || !float.IsFinite(ld.EndY))
                return Fail($"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates.", out error);

            exactLine = new ExactLineSegment2D(ld.StartX, ld.StartY, ld.EndX, ld.EndY);
            lineData = ld;
            sigmaPx = EstimateLineSigma(exactLine);
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Object } jsonObj)
        {
            var jsonDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in jsonObj.EnumerateObject())
                jsonDict[prop.Name] = prop.Value;
            return TryParseLineDictionary(jsonDict, portName, out exactLine, out lineData, out sigmaPx, out error);
        }

        return TryExtractNormalizedDictionary(raw, out var dictionary)
            ? TryParseLineDictionary(dictionary, portName, out exactLine, out lineData, out sigmaPx, out error)
            : Fail($"Input '{portName}' could not be parsed as a valid LineData segment.", out error);
    }

    private static bool TryParseLineDictionary(
        IReadOnlyDictionary<string, object?> dictionary, string portName,
        out ExactLineSegment2D exactLine, out LineData lineData, out double sigmaPx, out string error)
    {
        exactLine = default;
        lineData = new LineData();
        sigmaPx = 0.0;

        var hasStartEnd = dictionary.ContainsKey("StartX") || dictionary.ContainsKey("StartY") ||
                          dictionary.ContainsKey("EndX") || dictionary.ContainsKey("EndY");
        var (k1X, k1Y, k2X, k2Y) = hasStartEnd ? ("StartX", "StartY", "EndX", "EndY") : ("X1", "Y1", "X2", "Y2");

        if (!dictionary.TryGetValue(k1X, out var r1X) || r1X == null ||
            !dictionary.TryGetValue(k1Y, out var r1Y) || r1Y == null ||
            !dictionary.TryGetValue(k2X, out var r2X) || r2X == null ||
            !dictionary.TryGetValue(k2Y, out var r2Y) || r2Y == null)
        {
            return Fail($"Input '{portName}' dictionary must provide complete ({k1X}, {k1Y}, {k2X}, {k2Y}) fields.", out error);
        }

        var ok1 = TryParseCoordinateComponent(r1X, out var sx, out var nf1);
        var ok2 = TryParseCoordinateComponent(r1Y, out var sy, out var nf2);
        var ok3 = TryParseCoordinateComponent(r2X, out var ex, out var nf3);
        var ok4 = TryParseCoordinateComponent(r2Y, out var ey, out var nf4);
        if (!ok1 || !ok2 || !ok3 || !ok4)
        {
            return Fail(
                nf1 || nf2 || nf3 || nf4
                    ? $"[DegenerateGeometry] Input '{portName}' contains non-finite coordinates."
                    : $"Input '{portName}' dictionary contains invalid coordinate values.",
                out error);
        }

        exactLine = new ExactLineSegment2D(sx, sy, ex, ey);
        lineData = new LineData(
            ClampToFloatRepresentable(sx), ClampToFloatRepresentable(sy),
            ClampToFloatRepresentable(ex), ClampToFloatRepresentable(ey));
        sigmaPx = EstimateLineSigma(exactLine);
        error = string.Empty;
        return true;
    }

    private static float ClampToFloatRepresentable(double value) =>
        (float)Math.Clamp(value, -float.MaxValue, float.MaxValue);

    private static bool TryExtractNormalizedDictionary(object raw, out Dictionary<string, object?> normalized)
    {
        normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (raw is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs) normalized[kvp.Key] = kvp.Value;
            return true;
        }

        if (raw is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            foreach (var kvp in nullablePairs) normalized[kvp.Key] = kvp.Value;
            return true;
        }

        if (raw is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                var key = entry.Key != null ? Convert.ToString(entry.Key, CultureInfo.InvariantCulture) : null;
                if (!string.IsNullOrEmpty(key)) normalized[key] = entry.Value;
            }

            return true;
        }

        return false;
    }

    private static bool TryReadCoordinateParameter(
        Operator @operator, string parameterName, int defaultValue, out double value, out string error)
    {
        error = string.Empty;
        if (!HasExplicitParameterValue(@operator, parameterName, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseCoordinateComponent(raw, out value, out var nonFinite) ||
               Fail(nonFinite
                   ? $"[DegenerateGeometry] Parameter '{parameterName}' must be a finite number."
                   : $"Parameter '{parameterName}' must be a valid finite InvariantCulture numeric value.", out error);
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
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s16: value = s16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case ushort u16: value = u16; return true;
            case uint u32: value = u32; return true;
            case ulong u64: value = u64; return true;
            case decimal dec:
                value = (double)dec;
                isNonFinite = !double.IsFinite(value);
                return !isNonFinite;
            case bool: return false;
            case string str: return TryParseCoordinateString(str, out value, out isNonFinite);
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd):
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

    private static double EstimateCoordinatePointSigma(Position point) =>
        HasFractionalComponent(point.X) || HasFractionalComponent(point.Y) ? 0.05 : 0.5;

    private static double EstimateLineSigma(ExactLineSegment2D line) =>
        HasFractionalComponent(line.StartX) || HasFractionalComponent(line.StartY) ||
        HasFractionalComponent(line.EndX) || HasFractionalComponent(line.EndY)
            ? 0.05
            : 0.5;

    private static bool HasFractionalComponent(double value) =>
        Math.Abs(value - Math.Round(value)) > 1e-6;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}
