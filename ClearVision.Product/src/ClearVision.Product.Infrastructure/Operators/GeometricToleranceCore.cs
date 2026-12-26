// GeometricToleranceCore.cs
// 零原生 OpenCV P/Invoke 依赖的二维几何公差（GD&T）纯托管双精度评定核心与权威图像位深契约提供器：
// 1. 严格以 CultureInfo.InvariantCulture 解析参数与多格式几何输入（关闭 AllowThousands、拒绝 bool 与非有限数），ZoneSize <= 0 严格失败关闭
// 2. EvaluationMode / NominalX / NominalY 仅在 Position 模式下激活，非活跃模式下校验与执行期严格物理隔离
// 3. 平行度 / 垂直度 / 位置度 / 同心度全程采用局部锚点中心化与 IEEE-754 双精度内积/叉积/防溢出欧氏范数（Math.Hypot 等价缩放），彻底消除 1e8+ 大坐标灾难性抵消
// 4. 位置度双基准 DatumA-DatumB 平行/近似共线（|u_A × u_B| <= MinDatumFrameSinAngle）与零长退化基准、非正半径圆严格失败关闭
// 5. 可选底图叠加绘制前统一经 [-16384, 16384] Liang-Barsky 线段/大圆弧裁剪与文字锚点钳位，彻底杜绝 OpenCV XY_SHIFT=16 定点溢出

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

internal enum GeometricToleranceKind
{
    Parallelism = 0,
    Perpendicularity = 1,
    Position = 2,
    Concentricity = 3
}

internal enum GeometricToleranceZoneMode
{
    CircularZone = 0,
    RectangularZone = 1,
    Projected2D = 2
}

internal enum GeometricToleranceOverlayRole
{
    DatumA = 0,
    DatumB = 1,
    FeaturePrimary = 2,
    DatumOrigin = 3
}

internal readonly record struct GeometricToleranceParameters(
    GeometricToleranceKind ToleranceKind,
    string CanonicalToleranceType,
    double ZoneSize,
    GeometricToleranceZoneMode EvaluationMode,
    string CanonicalEvaluationMode,
    double NominalX,
    double NominalY);

internal readonly record struct GeometricTolerancePoint2D(
    double X,
    double Y,
    double SigmaPx);

internal readonly record struct GeometricToleranceLine2D(
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    double SigmaPx)
{
    public double DeltaX => EndX - StartX;
    public double DeltaY => EndY - StartY;
    public double MidX => StartX + ((EndX - StartX) * 0.5);
    public double MidY => StartY + ((EndY - StartY) * 0.5);
    public double Length => GeometricToleranceCore.SafeHypot(EndX - StartX, EndY - StartY);
}

internal readonly record struct GeometricToleranceCircle2D(
    double CenterX,
    double CenterY,
    double Radius,
    double SigmaPx);

internal readonly record struct GeometricToleranceDatumFrame2D(
    double OriginX,
    double OriginY,
    double AxisXX,
    double AxisXY,
    double AxisYX,
    double AxisYY,
    double SinAngle);

internal readonly record struct GeometricToleranceViewport(
    double MinX,
    double MinY,
    double MaxX,
    double MaxY)
{
    public bool Contains(double x, double y) =>
        double.IsFinite(x) &&
        double.IsFinite(y) &&
        x >= MinX &&
        x <= MaxX &&
        y >= MinY &&
        y <= MaxY;
}

internal readonly record struct GeometricToleranceClippedSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    double ExactStartX,
    double ExactStartY,
    double ExactEndX,
    double ExactEndY);

internal readonly record struct GeometricToleranceOverlaySegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY,
    GeometricToleranceOverlayRole Role,
    int Thickness);

internal readonly record struct GeometricToleranceOverlayCircle(
    int CenterX,
    int CenterY,
    int Radius,
    GeometricToleranceOverlayRole Role,
    int Thickness);

internal sealed record GeometricToleranceOverlayPlan(
    GeometricToleranceViewport SafeViewport,
    IReadOnlyList<GeometricToleranceOverlaySegment> Segments,
    IReadOnlyList<GeometricToleranceOverlayCircle> Circles,
    (int X, int Y) LabelAnchor,
    string LabelText,
    bool Accepted);

internal sealed record GeometricToleranceEvaluationResult(
    GeometricToleranceParameters Parameters,
    double Tolerance,
    double AcceptanceLimit,
    double ZoneDeviation,
    double AngularDeviationDeg,
    double LinearBand,
    double ToleranceMargin,
    bool Accepted,
    string MeasurementModel,
    string ResultText,
    string StatusCode,
    string StatusMessage,
    double UncertaintyPx,
    double Confidence,
    GeometricToleranceLine2D? FeatureLine,
    GeometricToleranceCircle2D? FeatureCircle,
    GeometricTolerancePoint2D? FeaturePoint,
    GeometricToleranceLine2D? DatumALine,
    GeometricToleranceCircle2D? DatumACircle,
    GeometricToleranceLine2D? DatumBLine,
    GeometricToleranceDatumFrame2D? DatumFrame);

internal static class GeometricToleranceCore
{
    public const string MeasurementModelName = "DatumZone2D";

    public const string DefaultToleranceType = "Parallelism";
    public const string DefaultEvaluationMode = "CircularZone";
    public const double DefaultZoneSize = 2.0;
    public const double MinZoneSize = 1e-9;
    public const double DefaultNominalX = 0.0;
    public const double DefaultNominalY = 0.0;

    public const double MinLineLengthPx = 1e-7;
    public const double MinDatumFrameSinAngle = 1e-3;
    public const double DoubleMachineEpsilon = 2.2204460492503131e-16; // IEEE-754 binary64 2^-52

    public const int SafeFixedPointDrawLimit = 16_384;
    public const double DefaultViewportMarginPx = 64.0;
    private const int LargeCirclePolygonSampleCount = 128;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string ToleranceTypeRuleReasonCode = "GEOMETRIC_TOLERANCE_TYPE_REQUIRED";
    public const string ZoneSizeRuleReasonCode = "GEOMETRIC_TOLERANCE_ZONE_SIZE_REQUIRED";
    public const string EvaluationModeRuleReasonCode = "GEOMETRIC_TOLERANCE_EVALUATION_MODE_ONLY_IN_POSITION";
    public const string NominalCoordinateRuleReasonCode = "GEOMETRIC_TOLERANCE_NOMINAL_ONLY_IN_POSITION";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out GeometricToleranceParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictStringParam(@operator, "ToleranceType", DefaultToleranceType, out var rawToleranceType) ||
            !TryParseToleranceKind(rawToleranceType, out var toleranceKind, out var canonicalToleranceType))
        {
            error = $"Unsupported tolerance type: {rawToleranceType}. Expected Parallelism, Perpendicularity, Position, or Concentricity.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ZoneSize", DefaultZoneSize, out var zoneSize) ||
            zoneSize <= 0.0)
        {
            error = "ZoneSize must be a positive finite number (> 0).";
            return false;
        }

        // EvaluationMode、NominalX、NominalY 仅在 Position 模式下生效；
        // 非 Position 模式下严格物理隔离，不因隐藏态残留非法参数阻断活跃模式。
        var evaluationMode = GeometricToleranceZoneMode.CircularZone;
        var canonicalEvaluationMode = DefaultEvaluationMode;
        var nominalX = DefaultNominalX;
        var nominalY = DefaultNominalY;

        if (toleranceKind == GeometricToleranceKind.Position)
        {
            if (!TryReadStrictStringParam(@operator, "EvaluationMode", DefaultEvaluationMode, out var rawEvaluationMode) ||
                !TryParseEvaluationMode(rawEvaluationMode, out evaluationMode, out canonicalEvaluationMode))
            {
                error = $"Unsupported evaluation mode: {rawEvaluationMode}. Expected CircularZone, RectangularZone, or Projected2D.";
                return false;
            }

            if (!TryReadStrictDoubleParam(@operator, "NominalX", DefaultNominalX, out nominalX))
            {
                error = "NominalX must be a finite numeric value in Position mode.";
                return false;
            }

            if (!TryReadStrictDoubleParam(@operator, "NominalY", DefaultNominalY, out nominalY))
            {
                error = "NominalY must be a finite numeric value in Position mode.";
                return false;
            }
        }

        parameters = new GeometricToleranceParameters(
            toleranceKind,
            canonicalToleranceType,
            zoneSize,
            evaluationMode,
            canonicalEvaluationMode,
            nominalX,
            nominalY);
        error = string.Empty;
        return true;
    }

    public static string NormalizeToleranceType(string? rawToleranceType) =>
        TryParseToleranceKind(rawToleranceType, out _, out var canonical) ? canonical : string.Empty;

    public static string NormalizeEvaluationMode(string? rawEvaluationMode) =>
        TryParseEvaluationMode(rawEvaluationMode, out _, out var canonical) ? canonical : string.Empty;

    public static bool TryParseToleranceKind(
        string? raw,
        out GeometricToleranceKind kind,
        out string canonical)
    {
        kind = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var token = ExtractEnumToken(raw);
        if (token.Equals("Parallelism", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeometricToleranceKind.Parallelism;
            canonical = "Parallelism";
            return true;
        }

        if (token.Equals("Perpendicularity", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeometricToleranceKind.Perpendicularity;
            canonical = "Perpendicularity";
            return true;
        }

        if (token.Equals("Position", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeometricToleranceKind.Position;
            canonical = "Position";
            return true;
        }

        if (token.Equals("Concentricity", StringComparison.OrdinalIgnoreCase))
        {
            kind = GeometricToleranceKind.Concentricity;
            canonical = "Concentricity";
            return true;
        }

        return false;
    }

    public static bool TryParseEvaluationMode(
        string? raw,
        out GeometricToleranceZoneMode mode,
        out string canonical)
    {
        mode = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var token = ExtractEnumToken(raw);
        if (token.Equals("CircularZone", StringComparison.OrdinalIgnoreCase))
        {
            mode = GeometricToleranceZoneMode.CircularZone;
            canonical = "CircularZone";
            return true;
        }

        if (token.Equals("RectangularZone", StringComparison.OrdinalIgnoreCase))
        {
            mode = GeometricToleranceZoneMode.RectangularZone;
            canonical = "RectangularZone";
            return true;
        }

        if (token.Equals("Projected2D", StringComparison.OrdinalIgnoreCase))
        {
            mode = GeometricToleranceZoneMode.Projected2D;
            canonical = "Projected2D";
            return true;
        }

        return false;
    }

    public static bool TryEvaluate(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out GeometricToleranceEvaluationResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = null!;

        if (!TryParseParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        if (inputs == null)
        {
            error = "FeaturePrimary and DatumA are required.";
            return false;
        }

        if (!OperatorBase.TryLookupInputCaseInsensitive(inputs, "FeaturePrimary", out _, out var featureObj, out var hasFeatureConflict, out var featureConflictKeys))
        {
            error = hasFeatureConflict
                ? $"FeaturePrimary contains ambiguous case-variant keys ({featureConflictKeys})."
                : "FeaturePrimary is required.";
            return false;
        }

        if (featureObj is null || IsNullPayload(featureObj))
        {
            error = "FeaturePrimary is required.";
            return false;
        }

        if (!OperatorBase.TryLookupInputCaseInsensitive(inputs, "DatumA", out _, out var datumAObj, out var hasDatumAConflict, out var datumAConflictKeys))
        {
            error = hasDatumAConflict
                ? $"DatumA contains ambiguous case-variant keys ({datumAConflictKeys})."
                : "DatumA is required.";
            return false;
        }

        if (datumAObj is null || IsNullPayload(datumAObj))
        {
            error = "DatumA is required.";
            return false;
        }

        return parameters.ToleranceKind switch
        {
            GeometricToleranceKind.Parallelism =>
                TryEvaluateParallelism(parameters, featureObj, datumAObj, out result, out error),
            GeometricToleranceKind.Perpendicularity =>
                TryEvaluatePerpendicularity(parameters, featureObj, datumAObj, out result, out error),
            GeometricToleranceKind.Position =>
                TryEvaluatePosition(parameters, featureObj, datumAObj, inputs, out result, out error),
            GeometricToleranceKind.Concentricity =>
                TryEvaluateConcentricity(parameters, featureObj, datumAObj, out result, out error),
            _ => FailUnsupported(out result, out error)
        };
    }

    public static double GetAcceptanceLimit(GeometricToleranceKind kind, double zoneSize) =>
        kind is GeometricToleranceKind.Position or GeometricToleranceKind.Concentricity
            ? zoneSize * 0.5
            : zoneSize;

    public static double ComputePositionZoneDeviation(
        GeometricToleranceZoneMode mode,
        double deltaX,
        double deltaY) =>
        mode switch
        {
            GeometricToleranceZoneMode.RectangularZone => Math.Max(Math.Abs(deltaX), Math.Abs(deltaY)),
            GeometricToleranceZoneMode.Projected2D => Math.Abs(deltaX) + Math.Abs(deltaY),
            _ => SafeHypot(deltaX, deltaY)
        };

    public static double ComputeConfidence(double acceptanceLimit, double deviation, double uncertaintyPx)
    {
        if (!double.IsFinite(acceptanceLimit) || !double.IsFinite(deviation) || !double.IsFinite(uncertaintyPx))
        {
            return 0.0;
        }

        var margin = acceptanceLimit - deviation;
        var scale = Math.Max(acceptanceLimit + uncertaintyPx, 1e-6);
        if (margin >= 0.0)
        {
            return Math.Clamp(0.5 + (margin / scale), 0.0, 1.0);
        }

        return Math.Clamp(0.5 / (1.0 + (Math.Abs(margin) / scale)), 0.0, 0.5);
    }

    public static double SafeHypot(double dx, double dy)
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

    public static Dictionary<string, object> BuildOutputPayload(GeometricToleranceEvaluationResult evaluation)
    {
        ArgumentNullException.ThrowIfNull(evaluation);

        return new Dictionary<string, object>
        {
            { "Tolerance", evaluation.Tolerance },
            { "ZoneDeviation", evaluation.ZoneDeviation },
            { "AngularDeviationDeg", evaluation.AngularDeviationDeg },
            { "LinearBand", evaluation.LinearBand },
            { "ToleranceMargin", evaluation.ToleranceMargin },
            { "ToleranceType", evaluation.Parameters.CanonicalToleranceType },
            { "EvaluationMode", evaluation.Parameters.CanonicalEvaluationMode },
            { "MeasurementModel", evaluation.MeasurementModel },
            { "Accepted", evaluation.Accepted },
            { "Result", evaluation.ResultText },
            { "StatusCode", evaluation.StatusCode },
            { "StatusMessage", evaluation.StatusMessage },
            { "Confidence", evaluation.Confidence },
            { "UncertaintyPx", evaluation.UncertaintyPx }
        };
    }

    public static GeometricToleranceViewport CreateSafeViewport(
        int imageWidth,
        int imageHeight,
        double marginPx = DefaultViewportMarginPx)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return new GeometricToleranceViewport(0.0, 0.0, 0.0, 0.0);
        }

        var safeMargin = double.IsFinite(marginPx) && marginPx > 0.0 ? Math.Min(marginPx, 512.0) : 0.0;
        var minX = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        return new GeometricToleranceViewport(minX, minY, maxX, maxY);
    }

    public static int ClampToSafeFixedPointInt(double coordinate) =>
        double.IsFinite(coordinate)
            ? (int)Math.Clamp(Math.Round(coordinate), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit)
            : 0;

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        GeometricToleranceViewport viewport,
        out GeometricToleranceClippedSegment clipped)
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

        clipped = new GeometricToleranceClippedSegment(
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

    public static GeometricToleranceOverlayPlan BuildOverlayPlan(
        GeometricToleranceEvaluationResult evaluation,
        int imageWidth,
        int imageHeight,
        object? optionalDatumBRaw = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);

        var viewport = CreateSafeViewport(imageWidth, imageHeight, DefaultViewportMarginPx);
        var segments = new List<GeometricToleranceOverlaySegment>(16);
        var circles = new List<GeometricToleranceOverlayCircle>(4);

        if (evaluation.DatumALine is { } datumALine)
        {
            AppendLineOverlay(datumALine, GeometricToleranceOverlayRole.DatumA, viewport, segments);
        }
        else if (evaluation.DatumACircle is { } datumACircle)
        {
            AppendCircleOverlay(datumACircle, GeometricToleranceOverlayRole.DatumA, viewport, segments, circles);
        }

        if (evaluation.DatumBLine is { } datumBLine)
        {
            AppendLineOverlay(datumBLine, GeometricToleranceOverlayRole.DatumB, viewport, segments);
        }
        else if (!IsNullPayload(optionalDatumBRaw))
        {
            AppendArbitraryGeometryOverlay(optionalDatumBRaw!, GeometricToleranceOverlayRole.DatumB, viewport, segments, circles);
        }

        if (evaluation.DatumFrame is { } frame)
        {
            AppendPointMarkerOverlay(frame.OriginX, frame.OriginY, 4, GeometricToleranceOverlayRole.DatumOrigin, viewport, circles);
        }

        if (evaluation.FeatureLine is { } featureLine)
        {
            AppendLineOverlay(featureLine, GeometricToleranceOverlayRole.FeaturePrimary, viewport, segments);
        }
        else if (evaluation.FeatureCircle is { } featureCircle)
        {
            AppendCircleOverlay(featureCircle, GeometricToleranceOverlayRole.FeaturePrimary, viewport, segments, circles);
        }
        else if (evaluation.FeaturePoint is { } featurePoint)
        {
            AppendPointMarkerOverlay(featurePoint.X, featurePoint.Y, 4, GeometricToleranceOverlayRole.FeaturePrimary, viewport, circles);
        }

        var maxImgX = Math.Max(0, imageWidth - 1);
        var maxImgY = Math.Max(0, imageHeight - 1);
        var anchorX = ClampToSafeFixedPointInt(Math.Clamp(10.0, 0.0, maxImgX));
        var anchorY = ClampToSafeFixedPointInt(Math.Clamp(24.0, 0.0, maxImgY));

        var labelText = string.Create(
            CultureInfo.InvariantCulture,
            $"{(evaluation.Accepted ? "PASS" : "FAIL")} {evaluation.ZoneDeviation:F3}");

        return new GeometricToleranceOverlayPlan(
            viewport,
            segments,
            circles,
            (anchorX, anchorY),
            labelText,
            evaluation.Accepted);
    }

    private static bool TryEvaluateParallelism(
        GeometricToleranceParameters parameters,
        object featureObj,
        object datumAObj,
        out GeometricToleranceEvaluationResult result,
        out string error)
    {
        result = null!;
        if (!TryParseLineStrict(featureObj, "FeaturePrimary", out var featureLine, out error))
        {
            error = $"Parallelism requires FeaturePrimary and DatumA as valid lines: {error}";
            return false;
        }

        if (!TryParseLineStrict(datumAObj, "DatumA", out var datumALine, out error))
        {
            error = $"Parallelism requires FeaturePrimary and DatumA as valid lines: {error}";
            return false;
        }

        if (!TryEnsureNonDegenerateLine(featureLine, "FeaturePrimary", out _, out _, out error) ||
            !TryEnsureNonDegenerateLine(datumALine, "DatumA", out _, out _, out error))
        {
            return false;
        }

        if (!TryComputeParallelismMetrics(featureLine, datumALine, out var linearBand, out var angleDeviationDeg))
        {
            error = "Parallelism evaluation encountered degenerate or non-finite line geometry.";
            return false;
        }

        var uncertaintyPx = PropagateTwoLineZoneUncertainty(
            featureLine,
            datumALine,
            static (f, d) => TryComputeParallelismMetrics(f, d, out var band, out _) ? band : double.NaN);

        var acceptanceLimit = GetAcceptanceLimit(GeometricToleranceKind.Parallelism, parameters.ZoneSize);
        var margin = acceptanceLimit - linearBand;
        if (!double.IsFinite(linearBand) ||
            !double.IsFinite(angleDeviationDeg) ||
            !double.IsFinite(margin) ||
            !double.IsFinite(uncertaintyPx))
        {
            error = "Parallelism evaluation produced non-finite metrics.";
            return false;
        }

        var accepted = linearBand <= acceptanceLimit;
        var confidence = ComputeConfidence(acceptanceLimit, linearBand, uncertaintyPx);
        var resultText = string.Create(
            CultureInfo.InvariantCulture,
            $"Parallelism zone deviation = {linearBand:F4}px, angle deviation = {angleDeviationDeg:F4}deg");

        result = new GeometricToleranceEvaluationResult(
            parameters,
            Tolerance: parameters.ZoneSize,
            AcceptanceLimit: acceptanceLimit,
            ZoneDeviation: linearBand,
            AngularDeviationDeg: angleDeviationDeg,
            LinearBand: linearBand,
            ToleranceMargin: margin,
            Accepted: accepted,
            MeasurementModel: MeasurementModelName,
            ResultText: resultText,
            StatusCode: accepted ? "OK" : "OutOfTolerance",
            StatusMessage: accepted ? "Success" : "Out of tolerance",
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            FeatureLine: featureLine,
            FeatureCircle: null,
            FeaturePoint: null,
            DatumALine: datumALine,
            DatumACircle: null,
            DatumBLine: null,
            DatumFrame: null);
        error = string.Empty;
        return true;
    }

    private static bool TryEvaluatePerpendicularity(
        GeometricToleranceParameters parameters,
        object featureObj,
        object datumAObj,
        out GeometricToleranceEvaluationResult result,
        out string error)
    {
        result = null!;
        if (!TryParseLineStrict(featureObj, "FeaturePrimary", out var featureLine, out error))
        {
            error = $"Perpendicularity requires FeaturePrimary and DatumA as valid lines: {error}";
            return false;
        }

        if (!TryParseLineStrict(datumAObj, "DatumA", out var datumALine, out error))
        {
            error = $"Perpendicularity requires FeaturePrimary and DatumA as valid lines: {error}";
            return false;
        }

        if (!TryEnsureNonDegenerateLine(featureLine, "FeaturePrimary", out _, out _, out error) ||
            !TryEnsureNonDegenerateLine(datumALine, "DatumA", out _, out _, out error))
        {
            return false;
        }

        if (!TryComputePerpendicularityMetrics(featureLine, datumALine, out var perpendicularBand, out var angleDeviationDeg))
        {
            error = "Perpendicularity evaluation encountered degenerate or non-finite line geometry.";
            return false;
        }

        var uncertaintyPx = PropagateTwoLineZoneUncertainty(
            featureLine,
            datumALine,
            static (f, d) => TryComputePerpendicularityMetrics(f, d, out var band, out _) ? band : double.NaN);

        var acceptanceLimit = GetAcceptanceLimit(GeometricToleranceKind.Perpendicularity, parameters.ZoneSize);
        var margin = acceptanceLimit - perpendicularBand;
        if (!double.IsFinite(perpendicularBand) ||
            !double.IsFinite(angleDeviationDeg) ||
            !double.IsFinite(margin) ||
            !double.IsFinite(uncertaintyPx))
        {
            error = "Perpendicularity evaluation produced non-finite metrics.";
            return false;
        }

        var accepted = perpendicularBand <= acceptanceLimit;
        var confidence = ComputeConfidence(acceptanceLimit, perpendicularBand, uncertaintyPx);
        var resultText = string.Create(
            CultureInfo.InvariantCulture,
            $"Perpendicularity zone deviation = {perpendicularBand:F4}px, angle deviation = {angleDeviationDeg:F4}deg");

        result = new GeometricToleranceEvaluationResult(
            parameters,
            Tolerance: parameters.ZoneSize,
            AcceptanceLimit: acceptanceLimit,
            ZoneDeviation: perpendicularBand,
            AngularDeviationDeg: angleDeviationDeg,
            LinearBand: perpendicularBand,
            ToleranceMargin: margin,
            Accepted: accepted,
            MeasurementModel: MeasurementModelName,
            ResultText: resultText,
            StatusCode: accepted ? "OK" : "OutOfTolerance",
            StatusMessage: accepted ? "Success" : "Out of tolerance",
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            FeatureLine: featureLine,
            FeatureCircle: null,
            FeaturePoint: null,
            DatumALine: datumALine,
            DatumACircle: null,
            DatumBLine: null,
            DatumFrame: null);
        error = string.Empty;
        return true;
    }

    private static bool TryEvaluatePosition(
        GeometricToleranceParameters parameters,
        object featureObj,
        object datumAObj,
        IReadOnlyDictionary<string, object> inputs,
        out GeometricToleranceEvaluationResult result,
        out string error)
    {
        result = null!;
        if (!TryResolvePositionFeatureCenterStrict(
                featureObj,
                "FeaturePrimary",
                out var featureCenter,
                out var featureCircle,
                out var featurePoint,
                out error))
        {
            error = $"Position requires FeaturePrimary as a valid point or circle: {error}";
            return false;
        }

        if (!TryParseLineStrict(datumAObj, "DatumA", out var datumALine, out error))
        {
            error = $"Position requires DatumA as a valid line: {error}";
            return false;
        }

        if (!OperatorBase.TryLookupInputCaseInsensitive(inputs, "DatumB", out _, out var datumBObj, out var hasDatumBConflict, out var datumBConflictKeys))
        {
            error = hasDatumBConflict
                ? $"DatumB contains ambiguous case-variant keys ({datumBConflictKeys})."
                : "Position requires DatumB as a valid line.";
            return false;
        }

        if (datumBObj is null || IsNullPayload(datumBObj))
        {
            error = "Position requires DatumB as a valid line.";
            return false;
        }

        if (!TryParseLineStrict(datumBObj, "DatumB", out var datumBLine, out error))
        {
            error = $"Position requires DatumB as a valid line: {error}";
            return false;
        }

        if (!TryEnsureNonDegenerateLine(datumALine, "DatumA", out _, out _, out error) ||
            !TryEnsureNonDegenerateLine(datumBLine, "DatumB", out _, out _, out error))
        {
            return false;
        }

        if (!TryComputePositionMetrics(
                featureCenter.X,
                featureCenter.Y,
                datumALine,
                datumBLine,
                parameters.NominalX,
                parameters.NominalY,
                parameters.EvaluationMode,
                out var frame,
                out var zoneDeviation,
                out error))
        {
            return false;
        }

        var uncertaintyPx = PropagatePositionUncertainty(
            featureCenter,
            datumALine,
            datumBLine,
            parameters.NominalX,
            parameters.NominalY,
            parameters.EvaluationMode);

        var acceptanceLimit = GetAcceptanceLimit(GeometricToleranceKind.Position, parameters.ZoneSize);
        var margin = acceptanceLimit - zoneDeviation;
        if (!double.IsFinite(zoneDeviation) ||
            !double.IsFinite(margin) ||
            !double.IsFinite(uncertaintyPx))
        {
            error = "Position evaluation produced non-finite metrics.";
            return false;
        }

        var accepted = zoneDeviation <= acceptanceLimit;
        var confidence = ComputeConfidence(acceptanceLimit, zoneDeviation, uncertaintyPx);
        var resultText = string.Create(
            CultureInfo.InvariantCulture,
            $"Position deviation ({parameters.CanonicalEvaluationMode}) = {zoneDeviation:F4}px relative to nominal ({parameters.NominalX:F2}, {parameters.NominalY:F2})");

        result = new GeometricToleranceEvaluationResult(
            parameters,
            Tolerance: parameters.ZoneSize,
            AcceptanceLimit: acceptanceLimit,
            ZoneDeviation: zoneDeviation,
            AngularDeviationDeg: 0.0,
            LinearBand: zoneDeviation,
            ToleranceMargin: margin,
            Accepted: accepted,
            MeasurementModel: MeasurementModelName,
            ResultText: resultText,
            StatusCode: accepted ? "OK" : "OutOfTolerance",
            StatusMessage: accepted ? "Success" : "Out of tolerance",
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            FeatureLine: null,
            FeatureCircle: featureCircle,
            FeaturePoint: featurePoint,
            DatumALine: datumALine,
            DatumACircle: null,
            DatumBLine: datumBLine,
            DatumFrame: frame);
        error = string.Empty;
        return true;
    }

    private static bool TryEvaluateConcentricity(
        GeometricToleranceParameters parameters,
        object featureObj,
        object datumAObj,
        out GeometricToleranceEvaluationResult result,
        out string error)
    {
        result = null!;
        if (!TryParseCircleStrict(featureObj, "FeaturePrimary", out var featureCircle, out error))
        {
            error = $"Concentricity requires FeaturePrimary and DatumA as valid positive-radius circles: {error}";
            return false;
        }

        if (!TryParseCircleStrict(datumAObj, "DatumA", out var datumACircle, out error))
        {
            error = $"Concentricity requires FeaturePrimary and DatumA as valid positive-radius circles: {error}";
            return false;
        }

        // 先做局部中心偏移差，再以防平方溢出 SafeHypot 计算同心度径向偏移
        var dx = featureCircle.CenterX - datumACircle.CenterX;
        var dy = featureCircle.CenterY - datumACircle.CenterY;
        var centerOffset = SafeHypot(dx, dy);

        var anchorX = datumACircle.CenterX;
        var anchorY = datumACircle.CenterY;
        var localVars = new[]
        {
            featureCircle.CenterX - anchorX,
            featureCircle.CenterY - anchorY,
            0.0,
            0.0
        };
        var sigmas = new[]
        {
            featureCircle.SigmaPx,
            featureCircle.SigmaPx,
            datumACircle.SigmaPx,
            datumACircle.SigmaPx
        };
        var uncertaintyPx = PropagateLocalCoordinateUncertainty(
            localVars,
            sigmas,
            static v => SafeHypot(v[0] - v[2], v[1] - v[3]));

        var acceptanceLimit = GetAcceptanceLimit(GeometricToleranceKind.Concentricity, parameters.ZoneSize);
        var margin = acceptanceLimit - centerOffset;
        if (!double.IsFinite(centerOffset) ||
            !double.IsFinite(margin) ||
            !double.IsFinite(uncertaintyPx))
        {
            error = "Concentricity evaluation produced non-finite metrics.";
            return false;
        }

        var accepted = centerOffset <= acceptanceLimit;
        var confidence = ComputeConfidence(acceptanceLimit, centerOffset, uncertaintyPx);
        var resultText = string.Create(
            CultureInfo.InvariantCulture,
            $"Concentricity center offset = {centerOffset:F4}px");

        result = new GeometricToleranceEvaluationResult(
            parameters,
            Tolerance: parameters.ZoneSize,
            AcceptanceLimit: acceptanceLimit,
            ZoneDeviation: centerOffset,
            AngularDeviationDeg: 0.0,
            LinearBand: centerOffset,
            ToleranceMargin: margin,
            Accepted: accepted,
            MeasurementModel: MeasurementModelName,
            ResultText: resultText,
            StatusCode: accepted ? "OK" : "OutOfTolerance",
            StatusMessage: accepted ? "Success" : "Out of tolerance",
            UncertaintyPx: uncertaintyPx,
            Confidence: confidence,
            FeatureLine: null,
            FeatureCircle: featureCircle,
            FeaturePoint: null,
            DatumALine: null,
            DatumACircle: datumACircle,
            DatumBLine: null,
            DatumFrame: null);
        error = string.Empty;
        return true;
    }

    private static bool TryComputeParallelismMetrics(
        GeometricToleranceLine2D featureLine,
        GeometricToleranceLine2D datumLine,
        out double linearBand,
        out double angleDeviationDeg)
    {
        linearBand = double.NaN;
        angleDeviationDeg = double.NaN;

        if (!TryEnsureNonDegenerateLine(featureLine, "FeaturePrimary", out var uFx, out var uFy, out _) ||
            !TryEnsureNonDegenerateLine(datumLine, "DatumA", out var uAx, out var uAy, out _))
        {
            return false;
        }

        // 被测线段以自身起点局部中心化后投影到基准单位法向 n_A = (-u_Ay, u_Ax)，消除 1e8+ 跨元素大坐标相减误差
        var dfx = featureLine.EndX - featureLine.StartX;
        var dfy = featureLine.EndY - featureLine.StartY;
        linearBand = Math.Abs((dfx * (-uAy)) + (dfy * uAx));

        var cross = (uFx * uAy) - (uFy * uAx);
        var dot = (uFx * uAx) + (uFy * uAy);
        angleDeviationDeg = Math.Atan2(Math.Abs(cross), Math.Abs(dot)) * (180.0 / Math.PI);
        return double.IsFinite(linearBand) && double.IsFinite(angleDeviationDeg);
    }

    private static bool TryComputePerpendicularityMetrics(
        GeometricToleranceLine2D featureLine,
        GeometricToleranceLine2D datumLine,
        out double perpendicularBand,
        out double angleDeviationDeg)
    {
        perpendicularBand = double.NaN;
        angleDeviationDeg = double.NaN;

        if (!TryEnsureNonDegenerateLine(featureLine, "FeaturePrimary", out var uFx, out var uFy, out _) ||
            !TryEnsureNonDegenerateLine(datumLine, "DatumA", out var uAx, out var uAy, out _))
        {
            return false;
        }

        // 被测线段以自身起点局部中心化后投影到基准切向（即垂直理想平面法向）u_A = (u_Ax, u_Ay)
        var dfx = featureLine.EndX - featureLine.StartX;
        var dfy = featureLine.EndY - featureLine.StartY;
        perpendicularBand = Math.Abs((dfx * uAx) + (dfy * uAy));

        var cross = (uFx * uAy) - (uFy * uAx);
        var dot = (uFx * uAx) + (uFy * uAy);
        angleDeviationDeg = Math.Atan2(Math.Abs(dot), Math.Abs(cross)) * (180.0 / Math.PI);
        return double.IsFinite(perpendicularBand) && double.IsFinite(angleDeviationDeg);
    }

    private static bool TryComputePositionMetrics(
        double featureCenterX,
        double featureCenterY,
        GeometricToleranceLine2D datumA,
        GeometricToleranceLine2D datumB,
        double nominalX,
        double nominalY,
        GeometricToleranceZoneMode evaluationMode,
        out GeometricToleranceDatumFrame2D frame,
        out double zoneDeviation,
        out string error)
    {
        frame = default;
        zoneDeviation = double.NaN;

        if (!TryEnsureNonDegenerateLine(datumA, "DatumA", out var uAx, out var uAy, out error) ||
            !TryEnsureNonDegenerateLine(datumB, "DatumB", out var uBx, out var uBy, out error))
        {
            return false;
        }

        var sinAngle = (uAx * uBy) - (uAy * uBx);
        if (!double.IsFinite(sinAngle) || Math.Abs(sinAngle) <= MinDatumFrameSinAngle)
        {
            error = "DatumA and DatumB are parallel or nearly collinear and cannot intersect to define a stable orthogonal datum frame.";
            return false;
        }

        // 以 DatumA.Start 为局部锚点先做平移中心化，避免 x1*y2 - y1*x2 在 1e8+ 大坐标下发生 1e16 级灾难性抵消
        var anchorX = datumA.StartX;
        var anchorY = datumA.StartY;
        var relBx = datumB.StartX - anchorX;
        var relBy = datumB.StartY - anchorY;
        var relCx = featureCenterX - anchorX;
        var relCy = featureCenterY - anchorY;

        var tAlongDatumA = ((relBx * uBy) - (relBy * uBx)) / sinAngle;
        if (!double.IsFinite(tAlongDatumA))
        {
            error = "DatumA and DatumB intersection overflowed finite double precision.";
            return false;
        }

        var vx = relCx - (tAlongDatumA * uAx);
        var vy = relCy - (tAlongDatumA * uAy);
        var originX = anchorX + (tAlongDatumA * uAx);
        var originY = anchorY + (tAlongDatumA * uAy);
        if (!double.IsFinite(vx) || !double.IsFinite(vy) || !double.IsFinite(originX) || !double.IsFinite(originY))
        {
            error = "Datum reference frame coordinates overflowed finite bounds.";
            return false;
        }

        // 二维施密特正交化精确解析形式：AxisX = u_A，AxisY = normalize(u_B - (u_B·u_A)u_A) = sign(u_A × u_B) * (-u_Ay, u_Ax)
        var orientSign = sinAngle >= 0.0 ? 1.0 : -1.0;
        var axisYX = -uAy * orientSign;
        var axisYY = uAx * orientSign;

        var actualX = (vx * uAx) + (vy * uAy);
        var actualY = (vx * axisYX) + (vy * axisYY);
        var deltaX = actualX - nominalX;
        var deltaY = actualY - nominalY;

        zoneDeviation = ComputePositionZoneDeviation(evaluationMode, deltaX, deltaY);
        if (!double.IsFinite(zoneDeviation))
        {
            error = "Position zone deviation overflowed finite double precision.";
            return false;
        }

        frame = new GeometricToleranceDatumFrame2D(
            originX,
            originY,
            uAx,
            uAy,
            axisYX,
            axisYY,
            sinAngle);
        error = string.Empty;
        return true;
    }

    private static double PropagateTwoLineZoneUncertainty(
        GeometricToleranceLine2D featureLine,
        GeometricToleranceLine2D datumLine,
        Func<GeometricToleranceLine2D, GeometricToleranceLine2D, double> evaluator)
    {
        // 平行度/垂直度对两条线段各自平移严格不变，分别以各自起点作为局部原点做有限差分，
        // 既消除 1e8+ 差分步长膨胀，又避免 ±1e308 极端坐标跨线相减产生非必要上溢
        var localVars = new[]
        {
            0.0,
            0.0,
            featureLine.EndX - featureLine.StartX,
            featureLine.EndY - featureLine.StartY,
            0.0,
            0.0,
            datumLine.EndX - datumLine.StartX,
            datumLine.EndY - datumLine.StartY
        };
        var sigmas = new[]
        {
            featureLine.SigmaPx,
            featureLine.SigmaPx,
            featureLine.SigmaPx,
            featureLine.SigmaPx,
            datumLine.SigmaPx,
            datumLine.SigmaPx,
            datumLine.SigmaPx,
            datumLine.SigmaPx
        };

        return PropagateLocalCoordinateUncertainty(
            localVars,
            sigmas,
            v =>
            {
                var candidateFeature = new GeometricToleranceLine2D(v[0], v[1], v[2], v[3], featureLine.SigmaPx);
                var candidateDatum = new GeometricToleranceLine2D(v[4], v[5], v[6], v[7], datumLine.SigmaPx);
                return evaluator(candidateFeature, candidateDatum);
            });
    }

    private static double PropagatePositionUncertainty(
        GeometricTolerancePoint2D featureCenter,
        GeometricToleranceLine2D datumA,
        GeometricToleranceLine2D datumB,
        double nominalX,
        double nominalY,
        GeometricToleranceZoneMode evaluationMode)
    {
        var anchorX = datumA.StartX;
        var anchorY = datumA.StartY;
        var localVars = new[]
        {
            featureCenter.X - anchorX,
            featureCenter.Y - anchorY,
            0.0,
            0.0,
            datumA.EndX - anchorX,
            datumA.EndY - anchorY,
            datumB.StartX - anchorX,
            datumB.StartY - anchorY,
            datumB.EndX - anchorX,
            datumB.EndY - anchorY
        };
        var sigmas = new[]
        {
            featureCenter.SigmaPx,
            featureCenter.SigmaPx,
            datumA.SigmaPx,
            datumA.SigmaPx,
            datumA.SigmaPx,
            datumA.SigmaPx,
            datumB.SigmaPx,
            datumB.SigmaPx,
            datumB.SigmaPx,
            datumB.SigmaPx
        };

        return PropagateLocalCoordinateUncertainty(
            localVars,
            sigmas,
            v =>
            {
                var candA = new GeometricToleranceLine2D(v[2], v[3], v[4], v[5], datumA.SigmaPx);
                var candB = new GeometricToleranceLine2D(v[6], v[7], v[8], v[9], datumB.SigmaPx);
                return TryComputePositionMetrics(
                    v[0],
                    v[1],
                    candA,
                    candB,
                    nominalX,
                    nominalY,
                    evaluationMode,
                    out _,
                    out var dev,
                    out _)
                    ? dev
                    : double.NaN;
            });
    }

    private static double PropagateLocalCoordinateUncertainty(
        double[] localVariables,
        double[] sigmas,
        Func<double[], double> evaluator)
    {
        if (localVariables.Length != sigmas.Length)
        {
            return double.NaN;
        }

        var baseValue = evaluator(localVariables);
        if (!double.IsFinite(baseValue))
        {
            return double.NaN;
        }

        var work = (double[])localVariables.Clone();
        var variance = 0.0;
        for (var i = 0; i < work.Length; i++)
        {
            var sigma = sigmas[i];
            if (!double.IsFinite(sigma) || sigma <= 0.0)
            {
                continue;
            }

            var original = localVariables[i];
            var step = Math.Max(1e-5, Math.Abs(original) * 1e-6);

            work[i] = original + step;
            var fPlus = evaluator(work);

            work[i] = original - step;
            var fMinus = evaluator(work);

            work[i] = original;

            if (!double.IsFinite(fPlus) || !double.IsFinite(fMinus))
            {
                continue;
            }

            double derivative;
            if (baseValue <= step && fPlus > baseValue && fMinus > baseValue)
            {
                // 零偏差尖点及亚步长邻域（如 |x| 或 hypot(dx, dy) 在 0 附近）采用不跨尖点的外侧单侧敏感度，避免不确定度坍缩
                derivative = baseValue <= 1e-12
                    ? 0.5 * ((fPlus - baseValue) + (fMinus - baseValue)) / step
                    : (Math.Max(fPlus, fMinus) - baseValue) / step;
            }
            else
            {
                derivative = (fPlus - fMinus) / (2.0 * step);
            }

            variance += derivative * derivative * sigma * sigma;
        }

        return Math.Sqrt(Math.Max(variance, 0.0));
    }

    private static bool TryEnsureNonDegenerateLine(
        GeometricToleranceLine2D line,
        string lineName,
        out double unitX,
        out double unitY,
        out string error)
    {
        unitX = 0.0;
        unitY = 0.0;

        if (!double.IsFinite(line.StartX) ||
            !double.IsFinite(line.StartY) ||
            !double.IsFinite(line.EndX) ||
            !double.IsFinite(line.EndY))
        {
            error = $"{lineName} contains non-finite coordinates.";
            return false;
        }

        var dx = line.EndX - line.StartX;
        var dy = line.EndY - line.StartY;
        var norm = SafeHypot(dx, dy);
        var coordScale = Math.Max(
            1.0,
            Math.Max(
                Math.Max(Math.Abs(line.StartX), Math.Abs(line.StartY)),
                Math.Max(Math.Abs(line.EndX), Math.Abs(line.EndY))));
        var minLength = Math.Max(MinLineLengthPx, 64.0 * DoubleMachineEpsilon * coordScale);

        if (!double.IsFinite(norm) || norm < minLength)
        {
            error = $"{lineName} is degenerate (zero-length line).";
            return false;
        }

        unitX = dx / norm;
        unitY = dy / norm;
        error = string.Empty;
        return true;
    }

    public static bool TryParseLineStrict(
        object? raw,
        string fieldName,
        out GeometricToleranceLine2D line,
        out string error)
    {
        line = default;
        if (IsNullPayload(raw))
        {
            error = $"{fieldName} is null.";
            return false;
        }

        switch (raw)
        {
            case LineData lineData:
                if (!float.IsFinite(lineData.StartX) ||
                    !float.IsFinite(lineData.StartY) ||
                    !float.IsFinite(lineData.EndX) ||
                    !float.IsFinite(lineData.EndY))
                {
                    error = $"{fieldName} contains non-finite LineData coordinates.";
                    return false;
                }

                line = new GeometricToleranceLine2D(
                    lineData.StartX,
                    lineData.StartY,
                    lineData.EndX,
                    lineData.EndY,
                    EstimateCoordinatesSigma(lineData.StartX, lineData.StartY, lineData.EndX, lineData.EndY));
                error = string.Empty;
                return true;

            case LineSegmentPoint segPt:
                line = new GeometricToleranceLine2D(
                    segPt.P1.X,
                    segPt.P1.Y,
                    segPt.P2.X,
                    segPt.P2.Y,
                    0.5);
                error = string.Empty;
                return true;
        }

        if (TryNormalizeKeyValueMap(raw, out var map))
        {
            double sx, sy, ex, ey;
            if (HasAnyKey(map, "StartX", "StartY", "EndX", "EndY"))
            {
                if (!TryReadRequiredDoubleField(map, "StartX", fieldName, out sx, out error) ||
                    !TryReadRequiredDoubleField(map, "StartY", fieldName, out sy, out error) ||
                    !TryReadRequiredDoubleField(map, "EndX", fieldName, out ex, out error) ||
                    !TryReadRequiredDoubleField(map, "EndY", fieldName, out ey, out error))
                {
                    return false;
                }
            }
            else if (HasAnyKey(map, "X1", "Y1", "X2", "Y2"))
            {
                if (!TryReadRequiredDoubleField(map, "X1", fieldName, out sx, out error) ||
                    !TryReadRequiredDoubleField(map, "Y1", fieldName, out sy, out error) ||
                    !TryReadRequiredDoubleField(map, "X2", fieldName, out ex, out error) ||
                    !TryReadRequiredDoubleField(map, "Y2", fieldName, out ey, out error))
                {
                    return false;
                }
            }
            else
            {
                error = $"{fieldName} dictionary does not contain StartX/StartY/EndX/EndY or X1/Y1/X2/Y2.";
                return false;
            }

            var sigma = ResolveExplicitOrEstimatedSigma(map, sx, sy, ex, ey);
            line = new GeometricToleranceLine2D(sx, sy, ex, ey, sigma);
            error = string.Empty;
            return true;
        }

        error = $"{fieldName} is not a supported line representation.";
        return false;
    }

    public static bool TryParseCircleStrict(
        object? raw,
        string fieldName,
        out GeometricToleranceCircle2D circle,
        out string error)
    {
        circle = default;
        if (IsNullPayload(raw))
        {
            error = $"{fieldName} is null.";
            return false;
        }

        if (raw is CircleData circleData)
        {
            if (!float.IsFinite(circleData.CenterX) ||
                !float.IsFinite(circleData.CenterY) ||
                !float.IsFinite(circleData.Radius))
            {
                error = $"{fieldName} circle contains non-finite CenterX, CenterY, or Radius.";
                return false;
            }

            if (circleData.Radius <= 0.0f)
            {
                error = $"{fieldName} circle radius must be positive (> 0), but received {circleData.Radius}.";
                return false;
            }

            circle = new GeometricToleranceCircle2D(
                circleData.CenterX,
                circleData.CenterY,
                circleData.Radius,
                EstimateCoordinatesSigma(circleData.CenterX, circleData.CenterY, circleData.Radius));
            error = string.Empty;
            return true;
        }

        if (TryNormalizeKeyValueMap(raw, out var map) &&
            HasAnyKey(map, "CenterX", "CenterY", "Radius"))
        {
            if (!TryReadRequiredDoubleField(map, "CenterX", fieldName, out var cx, out error) ||
                !TryReadRequiredDoubleField(map, "CenterY", fieldName, out var cy, out error) ||
                !TryReadRequiredDoubleField(map, "Radius", fieldName, out var radius, out error))
            {
                return false;
            }

            if (radius <= 0.0)
            {
                error = $"{fieldName} circle radius must be positive (> 0), but received {radius}.";
                return false;
            }

            var sigma = ResolveExplicitOrEstimatedSigma(map, cx, cy, radius);
            circle = new GeometricToleranceCircle2D(cx, cy, radius, sigma);
            error = string.Empty;
            return true;
        }

        error = $"{fieldName} is not a supported circle representation.";
        return false;
    }

    public static bool TryParsePointStrict(
        object? raw,
        string fieldName,
        out GeometricTolerancePoint2D point,
        out string error)
    {
        point = default;
        if (IsNullPayload(raw))
        {
            error = $"{fieldName} is null.";
            return false;
        }

        switch (raw)
        {
            case Position position:
                if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
                {
                    error = $"{fieldName} contains non-finite Position coordinates.";
                    return false;
                }

                point = new GeometricTolerancePoint2D(
                    position.X,
                    position.Y,
                    EstimateCoordinatesSigma(position.X, position.Y));
                error = string.Empty;
                return true;

            case Point2d pt2d:
                if (!double.IsFinite(pt2d.X) || !double.IsFinite(pt2d.Y))
                {
                    error = $"{fieldName} contains non-finite Point2d coordinates.";
                    return false;
                }

                point = new GeometricTolerancePoint2D(
                    pt2d.X,
                    pt2d.Y,
                    EstimateCoordinatesSigma(pt2d.X, pt2d.Y));
                error = string.Empty;
                return true;

            case Point2f pt2f:
                if (!float.IsFinite(pt2f.X) || !float.IsFinite(pt2f.Y))
                {
                    error = $"{fieldName} contains non-finite Point2f coordinates.";
                    return false;
                }

                point = new GeometricTolerancePoint2D(
                    pt2f.X,
                    pt2f.Y,
                    EstimateCoordinatesSigma(pt2f.X, pt2f.Y));
                error = string.Empty;
                return true;

            case Point ptInt:
                point = new GeometricTolerancePoint2D(ptInt.X, ptInt.Y, 0.5);
                error = string.Empty;
                return true;
        }

        if (TryNormalizeKeyValueMap(raw, out var map) &&
            HasAnyKey(map, "X", "Y"))
        {
            if (!TryReadRequiredDoubleField(map, "X", fieldName, out var x, out error) ||
                !TryReadRequiredDoubleField(map, "Y", fieldName, out var y, out error))
            {
                return false;
            }

            var sigma = ResolveExplicitOrEstimatedSigma(map, x, y);
            point = new GeometricTolerancePoint2D(x, y, sigma);
            error = string.Empty;
            return true;
        }

        error = $"{fieldName} is not a supported point representation.";
        return false;
    }

    private static bool TryResolvePositionFeatureCenterStrict(
        object raw,
        string fieldName,
        out GeometricTolerancePoint2D center,
        out GeometricToleranceCircle2D? circleGeometry,
        out GeometricTolerancePoint2D? pointGeometry,
        out string error)
    {
        center = default;
        circleGeometry = null;
        pointGeometry = null;

        if (raw is CircleData ||
            (TryNormalizeKeyValueMap(raw, out var map) && HasAnyKey(map, "CenterX", "CenterY", "Radius")))
        {
            if (!TryParseCircleStrict(raw, fieldName, out var circle, out error))
            {
                return false;
            }

            center = new GeometricTolerancePoint2D(circle.CenterX, circle.CenterY, circle.SigmaPx);
            circleGeometry = circle;
            return true;
        }

        if (TryParsePointStrict(raw, fieldName, out var point, out error))
        {
            center = point;
            pointGeometry = point;
            return true;
        }

        error = $"{fieldName} must be a finite 2D point or a positive-radius circle.";
        return false;
    }

    public static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryConvertStrictDouble(raw, out value);
    }

    public static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s)
        {
            value = s.Trim();
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString()?.Trim() ?? string.Empty;
            return true;
        }

        value = raw?.ToString() ?? string.Empty;
        return false;
    }

    public static bool TryConvertStrictDouble(object? raw, out double value)
    {
        const NumberStyles styles = NumberStyles.Float;
        switch (raw)
        {
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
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
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case bool:
                value = double.NaN;
                return false;
            case string str when !string.IsNullOrWhiteSpace(str) &&
                                 double.TryParse(str.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                double.TryParse(js.Trim(), styles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static void AppendLineOverlay(
        GeometricToleranceLine2D line,
        GeometricToleranceOverlayRole role,
        GeometricToleranceViewport viewport,
        List<GeometricToleranceOverlaySegment> segments)
    {
        if (TryClipSegmentLiangBarsky(line.StartX, line.StartY, line.EndX, line.EndY, viewport, out var clipped))
        {
            segments.Add(new GeometricToleranceOverlaySegment(
                clipped.StartX,
                clipped.StartY,
                clipped.EndX,
                clipped.EndY,
                role,
                Thickness: 2));
        }
    }

    private static void AppendPointMarkerOverlay(
        double x,
        double y,
        int radius,
        GeometricToleranceOverlayRole role,
        GeometricToleranceViewport viewport,
        List<GeometricToleranceOverlayCircle> circles)
    {
        if (!viewport.Contains(x, y))
        {
            return;
        }

        var cx = ClampToSafeFixedPointInt(x);
        var cy = ClampToSafeFixedPointInt(y);
        var safeRadius = Math.Clamp(radius, 1, 64);
        if (cx - safeRadius >= -SafeFixedPointDrawLimit &&
            cx + safeRadius <= SafeFixedPointDrawLimit &&
            cy - safeRadius >= -SafeFixedPointDrawLimit &&
            cy + safeRadius <= SafeFixedPointDrawLimit)
        {
            circles.Add(new GeometricToleranceOverlayCircle(cx, cy, safeRadius, role, Thickness: -1));
        }
    }

    private static void AppendCircleOverlay(
        GeometricToleranceCircle2D circle,
        GeometricToleranceOverlayRole role,
        GeometricToleranceViewport viewport,
        List<GeometricToleranceOverlaySegment> segments,
        List<GeometricToleranceOverlayCircle> circles)
    {
        if (!double.IsFinite(circle.CenterX) ||
            !double.IsFinite(circle.CenterY) ||
            !double.IsFinite(circle.Radius) ||
            circle.Radius <= 0.0)
        {
            return;
        }

        // 先做圆环与安全视口矩形的快速相交门禁，O(1) 过滤完全位于视场外的大坐标圆
        var nearestX = Math.Clamp(circle.CenterX, viewport.MinX, viewport.MaxX);
        var nearestY = Math.Clamp(circle.CenterY, viewport.MinY, viewport.MaxY);
        var minDist = SafeHypot(circle.CenterX - nearestX, circle.CenterY - nearestY);

        var farX = Math.Abs(circle.CenterX - viewport.MinX) >= Math.Abs(circle.CenterX - viewport.MaxX)
            ? viewport.MinX
            : viewport.MaxX;
        var farY = Math.Abs(circle.CenterY - viewport.MinY) >= Math.Abs(circle.CenterY - viewport.MaxY)
            ? viewport.MinY
            : viewport.MaxY;
        var maxDist = SafeHypot(circle.CenterX - farX, circle.CenterY - farY);

        if (circle.Radius < minDist - 2.0 || circle.Radius > maxDist + 2.0)
        {
            return;
        }

        // 若圆包络完整落在 [-16384, 16384] 安全定点域内，直接使用原生圆绘制
        if (circle.CenterX - circle.Radius >= -SafeFixedPointDrawLimit &&
            circle.CenterX + circle.Radius <= SafeFixedPointDrawLimit &&
            circle.CenterY - circle.Radius >= -SafeFixedPointDrawLimit &&
            circle.CenterY + circle.Radius <= SafeFixedPointDrawLimit)
        {
            var cx = ClampToSafeFixedPointInt(circle.CenterX);
            var cy = ClampToSafeFixedPointInt(circle.CenterY);
            var r = Math.Max(1, ClampToSafeFixedPointInt(circle.Radius));
            circles.Add(new GeometricToleranceOverlayCircle(cx, cy, r, role, Thickness: 2));
            return;
        }

        // 超大半径或近边界大圆：仅在朝向视口中心的可见方位角扇区内做有界多边形采样并逐段 Liang-Barsky 裁剪
        var vpCenterX = (viewport.MinX + viewport.MaxX) * 0.5;
        var vpCenterY = (viewport.MinY + viewport.MaxY) * 0.5;
        var vpHalfDiag = SafeHypot(viewport.MaxX - viewport.MinX, viewport.MaxY - viewport.MinY) * 0.5 + 4.0;
        var centerToVpDist = SafeHypot(vpCenterX - circle.CenterX, vpCenterY - circle.CenterY);

        var startAngle = 0.0;
        var sweepAngle = 2.0 * Math.PI;
        if (centerToVpDist > vpHalfDiag && vpHalfDiag / centerToVpDist < 1.0)
        {
            var baseAzimuth = Math.Atan2(vpCenterY - circle.CenterY, vpCenterX - circle.CenterX);
            var halfAngle = Math.Min(Math.PI, Math.Asin(vpHalfDiag / centerToVpDist) + 0.05);
            startAngle = baseAzimuth - halfAngle;
            sweepAngle = 2.0 * halfAngle;
        }

        var prevAngle = startAngle;
        var prevX = circle.CenterX + (circle.Radius * Math.Cos(prevAngle));
        var prevY = circle.CenterY + (circle.Radius * Math.Sin(prevAngle));

        for (var i = 1; i <= LargeCirclePolygonSampleCount; i++)
        {
            var angle = startAngle + (sweepAngle * i / LargeCirclePolygonSampleCount);
            var currX = circle.CenterX + (circle.Radius * Math.Cos(angle));
            var currY = circle.CenterY + (circle.Radius * Math.Sin(angle));

            if (TryClipSegmentLiangBarsky(prevX, prevY, currX, currY, viewport, out var clipped))
            {
                segments.Add(new GeometricToleranceOverlaySegment(
                    clipped.StartX,
                    clipped.StartY,
                    clipped.EndX,
                    clipped.EndY,
                    role,
                    Thickness: 2));
            }

            prevX = currX;
            prevY = currY;
        }
    }

    private static void AppendArbitraryGeometryOverlay(
        object geometry,
        GeometricToleranceOverlayRole role,
        GeometricToleranceViewport viewport,
        List<GeometricToleranceOverlaySegment> segments,
        List<GeometricToleranceOverlayCircle> circles)
    {
        if (TryParseLineStrict(geometry, "OverlayGeometry", out var line, out _))
        {
            AppendLineOverlay(line, role, viewport, segments);
            return;
        }

        if (TryParseCircleStrict(geometry, "OverlayGeometry", out var circle, out _))
        {
            AppendCircleOverlay(circle, role, viewport, segments, circles);
            return;
        }

        if (TryParsePointStrict(geometry, "OverlayGeometry", out var point, out _))
        {
            AppendPointMarkerOverlay(point.X, point.Y, 4, role, viewport, circles);
        }
    }

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-15)
        {
            return q >= 0.0;
        }

        var r = q / p;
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

    private static bool TryNormalizeKeyValueMap(
        object? raw,
        out Dictionary<string, object?> normalized)
    {
        normalized = null!;
        switch (raw)
        {
            case IDictionary<string, object> dict:
                normalized = new Dictionary<string, object?>(dict.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in dict)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key))
                    {
                        normalized[kvp.Key] = kvp.Value;
                    }
                }

                return true;

            case IReadOnlyDictionary<string, object> roDict:
                normalized = new Dictionary<string, object?>(roDict.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in roDict)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key))
                    {
                        normalized[kvp.Key] = kvp.Value;
                    }
                }

                return true;

            case IDictionary legacyDict:
                normalized = new Dictionary<string, object?>(legacyDict.Count, StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry entry in legacyDict)
                {
                    var key = entry.Key?.ToString();
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        normalized[key] = entry.Value;
                    }
                }

                return true;

            case JsonElement { ValueKind: JsonValueKind.Object } jeObj:
                normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in jeObj.EnumerateObject())
                {
                    if (!string.IsNullOrWhiteSpace(prop.Name))
                    {
                        normalized[prop.Name] = prop.Value;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static bool HasAnyKey(Dictionary<string, object?> map, params string[] keys)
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

    private static bool TryReadRequiredDoubleField(
        Dictionary<string, object?> map,
        string key,
        string ownerName,
        out double value,
        out string error)
    {
        value = double.NaN;
        if (!map.TryGetValue(key, out var raw) || IsNullPayload(raw))
        {
            error = $"{ownerName} is missing required numeric field '{key}'.";
            return false;
        }

        if (!TryConvertStrictDouble(raw, out value))
        {
            error = $"{ownerName}.{key} must be a finite numeric value.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static double ResolveExplicitOrEstimatedSigma(
        Dictionary<string, object?> map,
        params double[] coordinates)
    {
        if (map.TryGetValue("UncertaintyPx", out var rawSigma) &&
            !IsNullPayload(rawSigma) &&
            TryConvertStrictDouble(rawSigma, out var explicitSigma) &&
            explicitSigma > 0.0)
        {
            return explicitSigma;
        }

        return EstimateCoordinatesSigma(coordinates);
    }

    private static double EstimateCoordinatesSigma(params double[] coordinates)
    {
        foreach (var value in coordinates)
        {
            if (double.IsFinite(value) && Math.Abs(value - Math.Round(value)) > 1e-6)
            {
                return 0.05;
            }
        }

        return 0.5;
    }

    private static string ExtractEnumToken(string raw)
    {
        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        return pipeIdx > 0 ? trimmed[..pipeIdx].Trim() : trimmed;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool FailUnsupported(out GeometricToleranceEvaluationResult result, out string error)
    {
        result = null!;
        error = "Unsupported tolerance type.";
        return false;
    }
}

public sealed class GeometricToleranceImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [GeometricToleranceCore.DepthCv8U, GeometricToleranceCore.DepthCv16U, GeometricToleranceCore.DepthCv32F];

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
                var isNativeBgr8 = depth == GeometricToleranceCore.DepthCv8U && ch == 3;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "Optional base image supports CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) layouts for GD&T datum/feature overlay visualization without altering double-precision tolerance evaluation.",
                    ImageContractAdmission.Allowed,
                    isNativeBgr8
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isNativeBgr8
                        ? "CV_8UC3 input is cloned directly as the 8-bit BGR overlay canvas."
                        : "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR canvas creation.",
                    "When optional Image is supplied, output Image is always CV_8UC3; scalar GD&T metrics remain IEEE-754 double.",
                    "Geometric tolerance evaluation runs purely in double-precision coordinate space; optional visualization maps source intensity range affinely to 8-bit BGR (constant frames map to 0).",
                    depth == GeometricToleranceCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == GeometricToleranceCore.DepthCv32F
                        ? GeometricToleranceCore.FailureCodeNonFiniteInput
                        : GeometricToleranceCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; GeometricTolerance optional base image requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                GeometricToleranceCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for GeometricTolerance.",
                    GeometricToleranceCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [GeometricToleranceCore.DepthCv8U],
            "Exact support is declared for optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization base images.",
            "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to grayscale and apply per-frame affine range scaling to [0, 255] before GRAY2BGR visualization canvas creation.",
            "When optional Image is supplied, output Image is always CV_8UC3; omitted Image produces pure scalar outputs.",
            "Double-precision subpixel coordinate domain for GD&T evaluation; 8-bit BGR canvas for clipped overlay rendering.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            GeometricToleranceCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before tolerance evaluation and overlay rendering.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
