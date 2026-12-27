// CaliperToolCore.cs
// 卡尺测量算子纯托管核心引擎与图像输入契约（零 OpenCV P/Invoke 依赖）：
// 1. 文化无关严格参数解析、定义域/交叉约束校验与隐藏/忽略态条件参数物理隔离
// 2. SearchRegion 多态严格解析（字典 / JsonElement / RegionOfInterest / RawRect）与图像边界交集/退化扫描区间失败关闭
// 3. 高位深（CV_8U / CV_16U / CV_32F）保精度连续 [0, 255] 强度域映射规划与次正规极差防上溢保护
// 4. 纯托管一维扫描几何构建、双线性 α-截尾鲁棒条带投影、Steger 1D 高斯导数与梯度矩/质心亚像素边缘测量、有限值门禁
// 5. [-16384, 16384] Liang-Barsky 视口安全叠加裁剪规划与 28 变体精确契约提供器 CaliperToolImageContractProvider

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum CaliperToolScanDirection
{
    Horizontal = 0,
    Vertical = 1,
    Custom = 2
}

internal enum CaliperToolPolarityFilter
{
    DarkToLight = 0,
    LightToDark = 1,
    Both = 2
}

internal enum CaliperToolMeasureMode
{
    EdgePairs = 0,
    SingleEdge = 1
}

internal enum CaliperToolPairDirection
{
    PositiveToNegative = 0,
    NegativeToPositive = 1,
    Any = 2
}

internal enum CaliperToolPairSelection
{
    First = 0,
    Last = 1,
    Strongest = 2,
    BestScore = 3,
    ClosestToCenter = 4
}

internal enum CaliperToolSingleEdgeSelection
{
    First = 0,
    Last = 1,
    Strongest = 2,
    ClosestToCenter = 3,
    All = 4
}

internal enum CaliperToolSubPixelModel
{
    GradientCentroid = 0,
    GradientMoment = 1,
    GaussianDerivative = 2
}

internal readonly record struct CaliperToolSettings(
    CaliperToolScanDirection Direction,
    string CanonicalDirection,
    double AngleDeg,
    CaliperToolPolarityFilter Polarity,
    string CanonicalPolarity,
    double EdgeThreshold,
    int ExpectedCount,
    CaliperToolMeasureMode MeasureMode,
    string CanonicalMeasureMode,
    CaliperToolPairDirection PairDirection,
    string CanonicalPairDirection,
    CaliperToolPairSelection PairSelect,
    string CanonicalPairSelect,
    CaliperToolSingleEdgeSelection EdgeSelect,
    string CanonicalEdgeSelect,
    double ExpectedWidth,
    double MinWidth,
    double MaxWidth,
    bool SubpixelAccuracy,
    CaliperToolSubPixelModel SubPixelModel,
    string RequestedSubPixelMode,
    string EffectiveSubPixelMode,
    double SigmaPx,
    double ProjectionWidth,
    double ProjectionTrimRatio)
{
    public bool IsSingleEdgeMode => MeasureMode == CaliperToolMeasureMode.SingleEdge;

    public bool IsGaussianDerivative => SubPixelModel == CaliperToolSubPixelModel.GaussianDerivative;

    public bool UseBoundedProjection =>
        IsGaussianDerivative || ProjectionWidth > 0.0 || ProjectionTrimRatio > 1e-9;
}

internal readonly record struct CaliperToolRawRect(
    double X,
    double Y,
    double Width,
    double Height);

internal readonly record struct CaliperToolRect(
    int X,
    int Y,
    int Width,
    int Height)
{
    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

internal readonly record struct CaliperToolScanLine(
    double StartX,
    double StartY,
    double EndX,
    double EndY,
    double Length,
    int SampleCount,
    double SamplePitchPx,
    bool UseBoundedProjection,
    double EffectivePerpendicularSpan,
    double LegacyAveragingThickness);

internal readonly record struct CaliperToolIntensityDomainPlan(
    bool IsIdentityByteDomain,
    bool IsConstant,
    bool UseSafeRatioFallback,
    double DomainMin,
    double DomainMax,
    double ScaleToContinuousByteDomain,
    double OffsetBeforeScale);

internal readonly record struct CaliperToolEdgeRecord(
    int Index,
    double SamplePosition,
    double PhysicalPositionPx,
    double Strength,
    CaliperEdgePolarity Polarity,
    Position Point,
    double LocalizationSigmaPx,
    double ModelResidual,
    bool Ambiguous,
    string Model);

internal sealed record CaliperToolMeasurementOutcome(
    bool MeetsExpectedCount,
    string FailureMessage,
    string EdgeModelName,
    double FitResidual,
    int AmbiguityCount,
    double AmbiguityRate,
    int TotalDetectedEdgeCount,
    int ReportedDetectedEdgeCount,
    int PairCount,
    double WidthValue,
    double PrimaryEdgePosition,
    double AverageDistance,
    double DistanceStdDev,
    double ReportedUncertaintyPx,
    IReadOnlyList<Position> OutputEdgePoints,
    IReadOnlyList<Position> DrawEdgePoints,
    IReadOnlyList<double> PairDistances,
    IReadOnlyList<double> PairScores,
    IReadOnlyList<double> PairUncertainties,
    Dictionary<string, object>[] EdgeDiagnostics);

internal readonly record struct CaliperToolViewport(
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

internal readonly record struct CaliperToolClippedSegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY);

internal readonly record struct CaliperToolOverlayMarker(
    int CenterX,
    int CenterY,
    int Radius,
    bool IsPairedOrSelected);

internal sealed record CaliperToolOverlayPlan(
    int CanvasWidth,
    int CanvasHeight,
    CaliperToolViewport SafeViewport,
    CaliperToolClippedSegment? ScanSegment,
    IReadOnlyList<CaliperToolOverlayMarker> EdgeMarkers,
    (int X, int Y) LabelAnchor,
    string LabelText);

internal static class CaliperToolCore
{
    public const string DefaultDirection = "Horizontal";
    public const double DefaultAngleDeg = 0.0;
    public const double MinAngleDeg = -180.0;
    public const double MaxAngleDeg = 180.0;

    public const string DefaultPolarity = "Both";
    public const double DefaultEdgeThreshold = 18.0;
    public const double MinEdgeThreshold = 1.0;
    public const double MaxEdgeThreshold = 255.0;

    public const int DefaultExpectedCount = 1;
    public const int MinExpectedCount = 1;
    public const int MaxExpectedCount = 100;

    public const string DefaultMeasureMode = "edge_pairs";
    public const string DefaultPairDirection = "any";
    public const string DefaultPairSelect = "First";
    public const string DefaultEdgeSelect = "First";

    public const double DefaultWidthConstraint = 0.0;
    public const double MinWidthConstraint = 0.0;
    public const double MaxWidthConstraint = 10000.0;

    public const bool DefaultSubpixelAccuracy = false;
    public const string DefaultSubPixelMode = "gradient_centroid";

    public const double DefaultSigmaPx = 1.2;
    public const double MinSigmaPx = 0.5;
    public const double MaxSigmaPx = 10.0;

    public const double DefaultProjectionWidth = 0.0;
    public const double MinProjectionWidth = 0.0;
    public const double MaxProjectionWidth = 2000.0;

    public const double DefaultProjectionTrimRatio = 0.0;
    public const double MinProjectionTrimRatio = 0.0;
    public const double MaxProjectionTrimRatio = 0.45;

    public const int SafeFixedPointDrawLimit = 16_384;
    public const int EdgeMarkerRadiusPx = 3;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string AngleRuleReasonCode = "CALIPER_ANGLE_ONLY_IN_CUSTOM_DIRECTION";
    public const string SigmaRuleReasonCode = "CALIPER_SIGMA_ONLY_IN_GAUSSIAN_DERIVATIVE";
    public const string PairParamsRuleReasonCode = "CALIPER_PAIR_PARAMS_ONLY_IN_EDGE_PAIRS";
    public const string EdgeSelectRuleReasonCode = "CALIPER_EDGE_SELECT_ONLY_IN_SINGLE_EDGE";

    private const float LegacyMinValidMomentSum = 1e-6f;
    private const double MinScanSpanPixels = 1.0 - 1e-9;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out CaliperToolSettings settings,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = default;

        if (!TryReadStrictStringParam(@operator, "Direction", DefaultDirection, out var rawDirection, out var lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "Direction must be Horizontal, Vertical, or Custom."
                    : lookupError,
                out error);
        }

        if (!TryParseDirection(rawDirection, out var direction, out var canonicalDirection))
        {
            return Fail("Direction must be Horizontal, Vertical, or Custom.", out error);
        }

        // 条件参数物理隔离：Angle 仅在 Direction == Custom 时读取并校验
        var angleDeg = DefaultAngleDeg;
        if (direction == CaliperToolScanDirection.Custom)
        {
            if (!TryReadStrictDoubleParam(@operator, "Angle", DefaultAngleDeg, out angleDeg, out lookupError))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "Angle must be a finite number between -180.0 and 180.0."
                        : lookupError,
                    out error);
            }

            if (angleDeg < MinAngleDeg || angleDeg > MaxAngleDeg)
            {
                return Fail("Angle must be between -180.0 and 180.0.", out error);
            }
        }

        if (!TryReadStrictStringParam(@operator, "Polarity", DefaultPolarity, out var rawPolarity, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "Polarity must be DarkToLight, LightToDark, or Both."
                    : lookupError,
                out error);
        }

        if (!TryParsePolarity(rawPolarity, out var polarity, out var canonicalPolarity))
        {
            return Fail("Polarity must be DarkToLight, LightToDark, or Both.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "EdgeThreshold", DefaultEdgeThreshold, out var edgeThreshold, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "EdgeThreshold must be a finite number between 1.0 and 255.0."
                    : lookupError,
                out error);
        }

        if (edgeThreshold < MinEdgeThreshold || edgeThreshold > MaxEdgeThreshold)
        {
            return Fail("EdgeThreshold must be between 1.0 and 255.0.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "ExpectedCount", DefaultExpectedCount, out var expectedCount, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "ExpectedCount must be a finite integer between 1 and 100."
                    : lookupError,
                out error);
        }

        if (expectedCount < MinExpectedCount || expectedCount > MaxExpectedCount)
        {
            return Fail("ExpectedCount must be between 1 and 100.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "MeasureMode", DefaultMeasureMode, out var rawMeasureMode, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "MeasureMode must be edge_pairs or single_edge."
                    : lookupError,
                out error);
        }

        if (!TryParseMeasureMode(rawMeasureMode, out var measureMode, out var canonicalMeasureMode))
        {
            return Fail("MeasureMode must be edge_pairs or single_edge.", out error);
        }

        var pairDirection = CaliperToolPairDirection.Any;
        var canonicalPairDirection = DefaultPairDirection;
        var pairSelect = CaliperToolPairSelection.First;
        var canonicalPairSelect = DefaultPairSelect;
        var expectedWidth = DefaultWidthConstraint;
        var minWidth = DefaultWidthConstraint;
        var maxWidth = DefaultWidthConstraint;

        var edgeSelect = CaliperToolSingleEdgeSelection.First;
        var canonicalEdgeSelect = DefaultEdgeSelect;

        if (measureMode == CaliperToolMeasureMode.EdgePairs)
        {
            // edge_pairs 模式下物理隔离 EdgeSelect，仅读取并校验配对参数
            if (!TryReadStrictStringParam(@operator, "PairDirection", DefaultPairDirection, out var rawPairDir, out lookupError) ||
                !TryParsePairDirection(rawPairDir, out pairDirection, out canonicalPairDirection))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "PairDirection must be positive_to_negative, negative_to_positive, or any."
                        : lookupError,
                    out error);
            }

            if (!TryReadStrictStringParam(@operator, "PairSelect", DefaultPairSelect, out var rawPairSelect, out lookupError) ||
                !TryParsePairSelection(rawPairSelect, out pairSelect, out canonicalPairSelect))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "PairSelect must be First, Last, Strongest, BestScore, or ClosestToCenter."
                        : lookupError,
                    out error);
            }

            if (!TryReadStrictDoubleParam(@operator, "ExpectedWidth", DefaultWidthConstraint, out expectedWidth, out lookupError))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "ExpectedWidth must be a finite number between 0.0 and 10000.0."
                        : lookupError,
                    out error);
            }

            if (expectedWidth < MinWidthConstraint || expectedWidth > MaxWidthConstraint)
            {
                return Fail("ExpectedWidth must be between 0.0 and 10000.0.", out error);
            }

            if (!TryReadStrictDoubleParam(@operator, "MinWidth", DefaultWidthConstraint, out minWidth, out lookupError))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "MinWidth must be a finite number between 0.0 and 10000.0."
                        : lookupError,
                    out error);
            }

            if (minWidth < MinWidthConstraint || minWidth > MaxWidthConstraint)
            {
                return Fail("MinWidth must be between 0.0 and 10000.0.", out error);
            }

            if (!TryReadStrictDoubleParam(@operator, "MaxWidth", DefaultWidthConstraint, out maxWidth, out lookupError))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "MaxWidth must be a finite number between 0.0 and 10000.0."
                        : lookupError,
                    out error);
            }

            if (maxWidth < MinWidthConstraint || maxWidth > MaxWidthConstraint)
            {
                return Fail("MaxWidth must be between 0.0 and 10000.0.", out error);
            }

            if (maxWidth > 0.0 && minWidth > maxWidth)
            {
                return Fail("MinWidth cannot be greater than MaxWidth when MaxWidth > 0.", out error);
            }
        }
        else
        {
            // single_edge 模式下物理隔离 PairDirection / PairSelect / ExpectedWidth / MinWidth / MaxWidth
            if (!TryReadStrictStringParam(@operator, "EdgeSelect", DefaultEdgeSelect, out var rawEdgeSelect, out lookupError) ||
                !TryParseSingleEdgeSelection(rawEdgeSelect, out edgeSelect, out canonicalEdgeSelect))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "EdgeSelect must be First, Last, Strongest, ClosestToCenter, or All."
                        : lookupError,
                    out error);
            }
        }

        if (!TryReadStrictBoolParam(@operator, "SubpixelAccuracy", DefaultSubpixelAccuracy, out var subpixelAccuracy, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "SubpixelAccuracy must be a valid boolean."
                    : lookupError,
                out error);
        }

        if (!TryReadStrictStringParam(@operator, "SubPixelMode", DefaultSubPixelMode, out var rawSubPixelMode, out lookupError) ||
            !TryParseSubPixelMode(rawSubPixelMode, out var subPixelModel, out var requestedSubPixelMode, out var effectiveSubPixelMode))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "SubPixelMode must be gradient_centroid, gradient_moment, gaussian_derivative, or legacy zernike."
                    : lookupError,
                out error);
        }

        // SigmaPx 仅在 SubPixelMode == gaussian_derivative 时参与一维高斯导数平滑核构建；
        // 非 gaussian_derivative 模式下物理隔离 SigmaPx 脏值，固定回退安全默认值 1.2
        var sigmaPx = DefaultSigmaPx;
        if (subPixelModel == CaliperToolSubPixelModel.GaussianDerivative)
        {
            if (!TryReadStrictDoubleParam(@operator, "SigmaPx", DefaultSigmaPx, out sigmaPx, out lookupError))
            {
                return Fail(
                    string.IsNullOrEmpty(lookupError)
                        ? "SigmaPx must be a finite number between 0.5 and 10.0."
                        : lookupError,
                    out error);
            }

            if (sigmaPx < MinSigmaPx || sigmaPx > MaxSigmaPx)
            {
                return Fail("SigmaPx must be between 0.5 and 10.0.", out error);
            }
        }

        if (!TryReadStrictDoubleParam(@operator, "ProjectionWidth", DefaultProjectionWidth, out var projectionWidth, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "ProjectionWidth must be a finite number between 0.0 and 2000.0."
                    : lookupError,
                out error);
        }

        if (projectionWidth < MinProjectionWidth || projectionWidth > MaxProjectionWidth)
        {
            return Fail("ProjectionWidth must be between 0.0 and 2000.0.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "ProjectionTrimRatio", DefaultProjectionTrimRatio, out var projectionTrimRatio, out lookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lookupError)
                    ? "ProjectionTrimRatio must be a finite number between 0.0 and 0.45."
                    : lookupError,
                out error);
        }

        if (projectionTrimRatio < MinProjectionTrimRatio || projectionTrimRatio > MaxProjectionTrimRatio)
        {
            return Fail("ProjectionTrimRatio must be between 0.0 and 0.45.", out error);
        }

        settings = new CaliperToolSettings(
            Direction: direction,
            CanonicalDirection: canonicalDirection,
            AngleDeg: NormalizeZero(angleDeg),
            Polarity: polarity,
            CanonicalPolarity: canonicalPolarity,
            EdgeThreshold: NormalizeZero(edgeThreshold),
            ExpectedCount: expectedCount,
            MeasureMode: measureMode,
            CanonicalMeasureMode: canonicalMeasureMode,
            PairDirection: pairDirection,
            CanonicalPairDirection: canonicalPairDirection,
            PairSelect: pairSelect,
            CanonicalPairSelect: canonicalPairSelect,
            EdgeSelect: edgeSelect,
            CanonicalEdgeSelect: canonicalEdgeSelect,
            ExpectedWidth: NormalizeZero(expectedWidth),
            MinWidth: NormalizeZero(minWidth),
            MaxWidth: NormalizeZero(maxWidth),
            SubpixelAccuracy: subpixelAccuracy,
            SubPixelModel: subPixelModel,
            RequestedSubPixelMode: requestedSubPixelMode,
            EffectiveSubPixelMode: effectiveSubPixelMode,
            SigmaPx: NormalizeZero(sigmaPx),
            ProjectionWidth: NormalizeZero(projectionWidth),
            ProjectionTrimRatio: NormalizeZero(projectionTrimRatio));
        error = string.Empty;
        return true;
    }

    public static bool TryGetInputEntryCaseInsensitive(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out string matchedKey,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        matchedKey = string.Empty;
        hasNonNullValue = false;
        value = null;
        error = string.Empty;

        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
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

            matchedKey = kvp.Key;
            value = kvp.Value;
        }

        if (matchCount == 0 || IsNullPayload(value))
        {
            value = null;
            return true;
        }

        hasNonNullValue = true;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        bool hasNonFiniteFloatValues,
        out string failureCode,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: CaliperTool supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: CaliperTool supports CV_8U, CV_16U, and finite CV_32F inputs, but received '{depthName ?? "Unknown"}'.";
            return false;
        }

        if (depthName == DepthCv32F && hasNonFiniteFloatValues)
        {
            failureCode = FailureCodeNonFiniteInput;
            error = $"{FailureCodeNonFiniteInput}: Input CV_32F image contains non-finite values (NaN or Infinity).";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryPlanContinuousIntensityDomain(
        string depthName,
        double minValue,
        double maxValue,
        out CaliperToolIntensityDomainPlan plan,
        out string error)
    {
        plan = default;
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
        {
            return Fail(
                $"{FailureCodeNonFiniteInput}: Grayscale image contains non-finite intensity bounds (NaN or Infinity).",
                out error);
        }

        if (maxValue < minValue)
        {
            return Fail("Invalid grayscale intensity bounds (max < min).", out error);
        }

        if (depthName == DepthCv8U)
        {
            plan = new CaliperToolIntensityDomainPlan(
                IsIdentityByteDomain: true,
                IsConstant: maxValue == minValue,
                UseSafeRatioFallback: false,
                DomainMin: minValue,
                DomainMax: maxValue,
                ScaleToContinuousByteDomain: 1.0,
                OffsetBeforeScale: 0.0);
            error = string.Empty;
            return true;
        }

        if (maxValue == minValue)
        {
            plan = new CaliperToolIntensityDomainPlan(
                IsIdentityByteDomain: false,
                IsConstant: true,
                UseSafeRatioFallback: false,
                DomainMin: minValue,
                DomainMax: maxValue,
                ScaleToContinuousByteDomain: 0.0,
                OffsetBeforeScale: 0.0);
            error = string.Empty;
            return true;
        }

        double scale;
        double offset = 0.0;
        bool useSafeRatioFallback = false;

        if (depthName == DepthCv16U)
        {
            if (maxValue <= 255.0)
            {
                scale = 1.0;
            }
            else if (maxValue <= 4095.0)
            {
                scale = 255.0 / 4095.0;
            }
            else
            {
                scale = 255.0 / ushort.MaxValue;
            }
        }
        else if (depthName == DepthCv32F)
        {
            var range = maxValue - minValue;
            if (minValue >= -1e-6 && maxValue <= 1.0 + 1e-6 && range >= 1e-3)
            {
                scale = 255.0;
            }
            else if (minValue >= -1e-4 && maxValue <= 255.0 + 1e-3 && maxValue > 1.0 + 1e-6)
            {
                scale = 1.0;
            }
            else if (minValue >= -1e-2 && maxValue <= ushort.MaxValue + 1e-1 && maxValue > 255.0 + 1e-3)
            {
                scale = 255.0 / ushort.MaxValue;
            }
            else
            {
                if (!double.IsFinite(range) || range <= 0.0)
                {
                    return Fail(
                        $"{FailureCodeNonFiniteInput}: Floating-point dynamic range span overflowed.",
                        out error);
                }

                offset = minValue;
                scale = 255.0 / range;
                if (!double.IsNormal(scale) || !double.IsFinite(range * scale))
                {
                    scale = 0.0;
                    useSafeRatioFallback = true;
                }
            }
        }
        else
        {
            return Fail($"{FailureCodeDepthUnsupported}: Unsupported image bit depth '{depthName}'.", out error);
        }

        plan = new CaliperToolIntensityDomainPlan(
            IsIdentityByteDomain: false,
            IsConstant: false,
            UseSafeRatioFallback: useSafeRatioFallback,
            DomainMin: minValue,
            DomainMax: maxValue,
            ScaleToContinuousByteDomain: scale,
            OffsetBeforeScale: offset);
        error = string.Empty;
        return true;
    }

    public static double MapValueToContinuousByteDomain(double value, in CaliperToolIntensityDomainPlan plan)
    {
        if (!double.IsFinite(value))
        {
            return double.NaN;
        }

        if (plan.IsIdentityByteDomain)
        {
            return value;
        }

        if (plan.IsConstant)
        {
            return 0.0;
        }

        if (plan.UseSafeRatioFallback)
        {
            var range = plan.DomainMax - plan.DomainMin;
            if (!double.IsFinite(range) || range <= 0.0)
            {
                return 0.0;
            }

            return NormalizeZero(Math.Clamp((value - plan.DomainMin) / range, 0.0, 1.0) * 255.0);
        }

        var mapped = (value - plan.OffsetBeforeScale) * plan.ScaleToContinuousByteDomain;
        if (!double.IsFinite(mapped))
        {
            var range = plan.DomainMax - plan.DomainMin;
            if (!double.IsFinite(range) || range <= 0.0)
            {
                return 0.0;
            }

            return NormalizeZero(Math.Clamp((value - plan.DomainMin) / range, 0.0, 1.0) * 255.0);
        }

        return NormalizeZero(mapped);
    }

    public static bool TryMapBufferToContinuousByteDomain(
        ReadOnlySpan<double> source,
        in CaliperToolIntensityDomainPlan plan,
        Span<double> destination,
        out string error)
    {
        if (destination.Length < source.Length)
        {
            return Fail("Destination buffer is smaller than source buffer.", out error);
        }

        for (var i = 0; i < source.Length; i++)
        {
            var mapped = MapValueToContinuousByteDomain(source[i], in plan);
            if (!double.IsFinite(mapped))
            {
                return Fail($"{FailureCodeNonFiniteInput}: Mapped intensity at index {i} is non-finite.", out error);
            }

            destination[i] = mapped;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryResolveSearchRegion(
        object? rawRegion,
        int imageWidth,
        int imageHeight,
        in CaliperToolSettings settings,
        out CaliperToolRect roi,
        out CaliperToolScanLine scanLine,
        out string error)
    {
        roi = default;
        scanLine = default;

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            return Fail("Image dimensions must be positive.", out error);
        }

        if (IsNullPayload(rawRegion))
        {
            roi = new CaliperToolRect(0, 0, imageWidth, imageHeight);
            return TryBuildValidatedScanGeometry(roi, in settings, out scanLine, out error);
        }

        if (!TryParseRawSearchRect(rawRegion, out var parsedX, out var parsedY, out var parsedWidth, out var parsedHeight, out error))
        {
            return false;
        }

        if (parsedWidth <= 0 || parsedHeight <= 0)
        {
            return Fail("SearchRegion Width and Height must be positive integers (> 0).", out error);
        }

        var left = Math.Max(0L, parsedX);
        var top = Math.Max(0L, parsedY);
        var right = Math.Min((long)imageWidth, (long)parsedX + parsedWidth);
        var bottom = Math.Min((long)imageHeight, (long)parsedY + parsedHeight);

        if (right <= left || bottom <= top)
        {
            return Fail(
                $"SearchRegion ({parsedX}, {parsedY}, {parsedWidth}, {parsedHeight}) lies outside image bounds ({imageWidth}x{imageHeight}).",
                out error);
        }

        roi = new CaliperToolRect((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        return TryBuildValidatedScanGeometry(roi, in settings, out scanLine, out error);
    }

    public static bool TryBuildValidatedScanGeometry(
        CaliperToolRect roi,
        in CaliperToolSettings settings,
        out CaliperToolScanLine scanLine,
        out string error)
    {
        scanLine = default;
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Fail("SearchRegion Width and Height must be positive.", out error);
        }

        var useBounded = settings.UseBoundedProjection;
        var (startX, startY, endX, endY, length) = useBounded
            ? BuildBoundedScanEndpoints(roi, settings.Direction, settings.AngleDeg)
            : BuildLegacyScanEndpoints(roi, settings.Direction, settings.AngleDeg);

        if (!double.IsFinite(length) || length < MinScanSpanPixels)
        {
            return Fail(
                $"SearchRegion effective scan span ({length:F2} px) is degenerate (< 1 px); increase SearchRegion size within image bounds.",
                out error);
        }

        var sampleCount = settings.IsGaussianDerivative
            ? Math.Clamp((int)Math.Round(Math.Max(length, 1.0)) + 1, 8, 4096)
            : ResolveLegacyProfileSampleCount(length, settings.SubpixelAccuracy);

        var samplePitchPx = length / Math.Max(sampleCount - 1, 1);
        if (!double.IsFinite(samplePitchPx) || samplePitchPx <= 0.0)
        {
            return Fail("Computed scan sample pitch is invalid or non-finite.", out error);
        }

        var maxPerpSpan = ResolveMaxPerpendicularSpan(roi, settings.Direction);
        var effectivePerpSpan = settings.ProjectionWidth > 0.0
            ? Math.Clamp(settings.ProjectionWidth - 1.0, 0.0, maxPerpSpan)
            : Math.Clamp(maxPerpSpan, 0.0, MaxProjectionWidth);
        var legacyThickness = Math.Clamp(Math.Min(roi.Width, roi.Height) / 6.0, 3.0, 9.0);

        scanLine = new CaliperToolScanLine(
            StartX: startX,
            StartY: startY,
            EndX: endX,
            EndY: endY,
            Length: length,
            SampleCount: sampleCount,
            SamplePitchPx: samplePitchPx,
            UseBoundedProjection: useBounded,
            EffectivePerpendicularSpan: effectivePerpSpan,
            LegacyAveragingThickness: legacyThickness);
        error = string.Empty;
        return true;
    }

    public static double[] SampleBoundedBandProfile(
        ReadOnlySpan<byte> grayPlane,
        int imageWidth,
        int imageHeight,
        CaliperToolRect roi,
        in CaliperToolScanLine scanLine,
        double trimRatio,
        CancellationToken cancellationToken = default)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || grayPlane.Length < checked(imageWidth * imageHeight))
        {
            throw new ArgumentException("Grayscale byte plane buffer is smaller than imageWidth * imageHeight.", nameof(grayPlane));
        }

        var profile = new double[Math.Max(scanLine.SampleCount, 2)];
        var minX = (double)roi.Left;
        var maxX = (double)(roi.Right - 1);
        var minY = (double)roi.Top;
        var maxY = (double)(roi.Bottom - 1);
        const double boundaryEps = 1e-9;

        var dx = scanLine.EndX - scanLine.StartX;
        var dy = scanLine.EndY - scanLine.StartY;
        var length = SafeHypot(dx, dy);
        if (!double.IsFinite(length) || length <= 1e-9)
        {
            var singleValue = SamplePlaneBilinear(
                grayPlane,
                imageWidth,
                imageHeight,
                Math.Clamp(scanLine.StartX, minX, maxX),
                Math.Clamp(scanLine.StartY, minY, maxY));
            Array.Fill(profile, singleValue);
            return profile;
        }

        var dirX = dx / length;
        var dirY = dy / length;
        var normalX = -dirY;
        var normalY = dirX;

        var safeSpan = Math.Max(0.0, scanLine.EffectivePerpendicularSpan);
        var acrossCount = safeSpan <= 1e-9 ? 1 : (int)Math.Ceiling(safeSpan) + 1;
        var halfSpan = safeSpan * 0.5;
        var acrossSamples = new double[acrossCount];
        var scratch = new double[acrossCount];

        for (var i = 0; i < profile.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var t = profile.Length <= 1 ? 0.0 : (double)i / (profile.Length - 1);
            var centerX = scanLine.StartX + ((scanLine.EndX - scanLine.StartX) * t);
            var centerY = scanLine.StartY + ((scanLine.EndY - scanLine.StartY) * t);

            var validCount = 0;
            for (var j = 0; j < acrossCount; j++)
            {
                var offset = ComputeAcrossOffset(j, acrossCount, halfSpan, safeSpan);
                var sampleX = centerX + (normalX * offset);
                var sampleY = centerY + (normalY * offset);
                if (sampleX < minX - boundaryEps || sampleX > maxX + boundaryEps ||
                    sampleY < minY - boundaryEps || sampleY > maxY + boundaryEps)
                {
                    continue;
                }

                acrossSamples[validCount++] = SamplePlaneBilinear(
                    grayPlane,
                    imageWidth,
                    imageHeight,
                    Math.Clamp(sampleX, minX, maxX),
                    Math.Clamp(sampleY, minY, maxY));
            }

            if (validCount == 0)
            {
                acrossSamples[validCount++] = SamplePlaneBilinear(
                    grayPlane,
                    imageWidth,
                    imageHeight,
                    Math.Clamp(centerX, minX, maxX),
                    Math.Clamp(centerY, minY, maxY));
            }

            profile[i] = CaliperMeasurementEngine.ComputeTrimmedMean(
                acrossSamples.AsSpan(0, validCount),
                trimRatio,
                scratch);
        }

        return profile;
    }

    public static double[] SampleBoundedBandProfile(
        ReadOnlySpan<double> grayPlane,
        int imageWidth,
        int imageHeight,
        CaliperToolRect roi,
        in CaliperToolScanLine scanLine,
        double trimRatio,
        CancellationToken cancellationToken = default)
    {
        if (imageWidth <= 0 || imageHeight <= 0 || grayPlane.Length < checked(imageWidth * imageHeight))
        {
            throw new ArgumentException("Grayscale double plane buffer is smaller than imageWidth * imageHeight.", nameof(grayPlane));
        }

        var profile = new double[Math.Max(scanLine.SampleCount, 2)];
        var minX = (double)roi.Left;
        var maxX = (double)(roi.Right - 1);
        var minY = (double)roi.Top;
        var maxY = (double)(roi.Bottom - 1);
        const double boundaryEps = 1e-9;

        var dx = scanLine.EndX - scanLine.StartX;
        var dy = scanLine.EndY - scanLine.StartY;
        var length = SafeHypot(dx, dy);
        if (!double.IsFinite(length) || length <= 1e-9)
        {
            var singleValue = SamplePlaneBilinear(
                grayPlane,
                imageWidth,
                imageHeight,
                Math.Clamp(scanLine.StartX, minX, maxX),
                Math.Clamp(scanLine.StartY, minY, maxY));
            Array.Fill(profile, singleValue);
            return profile;
        }

        var dirX = dx / length;
        var dirY = dy / length;
        var normalX = -dirY;
        var normalY = dirX;

        var safeSpan = Math.Max(0.0, scanLine.EffectivePerpendicularSpan);
        var acrossCount = safeSpan <= 1e-9 ? 1 : (int)Math.Ceiling(safeSpan) + 1;
        var halfSpan = safeSpan * 0.5;
        var acrossSamples = new double[acrossCount];
        var scratch = new double[acrossCount];

        for (var i = 0; i < profile.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var t = profile.Length <= 1 ? 0.0 : (double)i / (profile.Length - 1);
            var centerX = scanLine.StartX + ((scanLine.EndX - scanLine.StartX) * t);
            var centerY = scanLine.StartY + ((scanLine.EndY - scanLine.StartY) * t);

            var validCount = 0;
            for (var j = 0; j < acrossCount; j++)
            {
                var offset = ComputeAcrossOffset(j, acrossCount, halfSpan, safeSpan);
                var sampleX = centerX + (normalX * offset);
                var sampleY = centerY + (normalY * offset);
                if (sampleX < minX - boundaryEps || sampleX > maxX + boundaryEps ||
                    sampleY < minY - boundaryEps || sampleY > maxY + boundaryEps)
                {
                    continue;
                }

                acrossSamples[validCount++] = SamplePlaneBilinear(
                    grayPlane,
                    imageWidth,
                    imageHeight,
                    Math.Clamp(sampleX, minX, maxX),
                    Math.Clamp(sampleY, minY, maxY));
            }

            if (validCount == 0)
            {
                acrossSamples[validCount++] = SamplePlaneBilinear(
                    grayPlane,
                    imageWidth,
                    imageHeight,
                    Math.Clamp(centerX, minX, maxX),
                    Math.Clamp(centerY, minY, maxY));
            }

            profile[i] = CaliperMeasurementEngine.ComputeTrimmedMean(
                acrossSamples.AsSpan(0, validCount),
                trimRatio,
                scratch);
        }

        return profile;
    }

    public static bool TryEvaluateProfileMeasurement(
        IReadOnlyList<double> profile,
        in CaliperToolSettings settings,
        in CaliperToolScanLine scanLine,
        out CaliperToolMeasurementOutcome outcome,
        out string error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        outcome = null!;

        for (var i = 0; i < profile.Count; i++)
        {
            if (!double.IsFinite(profile[i]))
            {
                return Fail($"{FailureCodeNonFiniteInput}: Sampled caliper profile contains non-finite value at index {i}.", out error);
            }
        }

        var startPos = new Position(scanLine.StartX, scanLine.StartY);
        var endPos = new Position(scanLine.EndX, scanLine.EndY);
        var sampleCount = scanLine.SampleCount;
        var samplePitchPx = scanLine.SamplePitchPx;
        var isGaussianDerivative = settings.IsGaussianDerivative;
        var edgeModelName = isGaussianDerivative ? "GaussianDerivative" : "Legacy";

        var detectedEdges = new List<CaliperToolEdgeRecord>();
        var engineEdges = new List<CaliperDetectedEdge>();

        if (isGaussianDerivative)
        {
            var dogEdges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
                profile,
                new CaliperGaussianDerivativeOptions(
                    settings.EdgeThreshold,
                    settings.CanonicalPolarity,
                    settings.SigmaPx,
                    samplePitchPx),
                cancellationToken);

            foreach (var edge in dogEdges)
            {
                var profilePosition = settings.SubpixelAccuracy ? edge.SamplePosition : Math.Round(edge.SamplePosition);
                var physPos = profilePosition * samplePitchPx;
                var point = IndustrialCaliperKernel.InterpolatePosition(startPos, endPos, profilePosition, sampleCount);

                if (!double.IsFinite(physPos) || !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                    !double.IsFinite(edge.Strength) || !double.IsFinite(edge.LocalizationSigmaPx))
                {
                    return Fail("Non-finite edge measurement encountered during Gaussian-derivative localization.", out error);
                }

                engineEdges.Add(edge with { SamplePosition = profilePosition, PhysicalPositionPx = physPos });
                detectedEdges.Add(new CaliperToolEdgeRecord(
                    Index: (int)Math.Round(profilePosition),
                    SamplePosition: profilePosition,
                    PhysicalPositionPx: physPos,
                    Strength: edge.Strength,
                    Polarity: edge.Polarity,
                    Point: point,
                    LocalizationSigmaPx: edge.LocalizationSigmaPx,
                    ModelResidual: edge.ResidualRmse,
                    Ambiguous: edge.Ambiguous,
                    Model: edgeModelName));
            }
        }
        else
        {
            var adaptiveThreshold = Math.Max(
                settings.EdgeThreshold,
                IndustrialCaliperKernel.EstimateEdgeThreshold(profile, minimumThreshold: 3.0));
            var kernelEdges = IndustrialCaliperKernel.DetectEdges(profile, adaptiveThreshold, settings.CanonicalPolarity);

            foreach (var edge in kernelEdges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profilePosition = edge.Position;
                var edgePolarityFilter = edge.Polarity == IndustrialCaliperPolarity.DarkToLight
                    ? CaliperToolPolarityFilter.DarkToLight
                    : CaliperToolPolarityFilter.LightToDark;

                if (settings.SubpixelAccuracy)
                {
                    var refinedT = RefineSubpixelLegacy(
                        profile,
                        (int)Math.Round(edge.Position),
                        edge.Position / Math.Max(sampleCount - 1, 1),
                        sampleCount,
                        adaptiveThreshold,
                        edgePolarityFilter,
                        settings.SubPixelModel);
                    profilePosition = refinedT * Math.Max(sampleCount - 1, 1);
                }
                else
                {
                    profilePosition = Math.Round(profilePosition);
                }

                var point = IndustrialCaliperKernel.InterpolatePosition(startPos, endPos, profilePosition, sampleCount);
                var localizationSigmaPx = EstimateLocalizationSigmaPx(profile, profilePosition, sampleCount, scanLine.Length);
                var physPos = profilePosition * samplePitchPx;
                var mappedPolarity = edge.Polarity == IndustrialCaliperPolarity.DarkToLight
                    ? CaliperEdgePolarity.DarkToLight
                    : CaliperEdgePolarity.LightToDark;

                if (!double.IsFinite(physPos) || !double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
                    !double.IsFinite(edge.Strength) || !double.IsFinite(localizationSigmaPx))
                {
                    return Fail("Non-finite edge measurement encountered during legacy caliper localization.", out error);
                }

                engineEdges.Add(new CaliperDetectedEdge(
                    profilePosition,
                    physPos,
                    edge.Strength,
                    mappedPolarity,
                    double.NaN,
                    localizationSigmaPx,
                    false));

                detectedEdges.Add(new CaliperToolEdgeRecord(
                    Index: (int)Math.Round(profilePosition),
                    SamplePosition: profilePosition,
                    PhysicalPositionPx: physPos,
                    Strength: edge.Strength,
                    Polarity: mappedPolarity,
                    Point: point,
                    LocalizationSigmaPx: localizationSigmaPx,
                    ModelResidual: double.NaN,
                    Ambiguous: false,
                    Model: edgeModelName));
            }
        }

        var finiteResiduals = detectedEdges
            .Where(static e => double.IsFinite(e.ModelResidual))
            .Select(static e => e.ModelResidual)
            .ToArray();
        var fitResidual = finiteResiduals.Length > 0
            ? ComputeRms(finiteResiduals)
            : double.NaN;
        var ambiguityCount = detectedEdges.Count(static e => e.Ambiguous);
        var ambiguityRate = detectedEdges.Count > 0 ? ambiguityCount / (double)detectedEdges.Count : 0.0;

        var edgeDiagnostics = detectedEdges.Select(static edge => new Dictionary<string, object>
        {
            ["Index"] = edge.Index,
            ["Model"] = edge.Model,
            ["ResidualRmse"] = edge.ModelResidual,
            ["LocalizationSigmaPx"] = edge.LocalizationSigmaPx,
            ["Strength"] = edge.Strength,
            ["PhysicalPositionPx"] = edge.PhysicalPositionPx,
            ["Ambiguous"] = edge.Ambiguous,
            ["Polarity"] = edge.Polarity.ToString()
        }).ToArray();

        if (settings.IsSingleEdgeMode)
        {
            var selected = CaliperMeasurementEngine.SelectSingleEdges(
                engineEdges,
                settings.CanonicalEdgeSelect,
                settings.ExpectedCount,
                scanLine.Length * 0.5);
            var selectedPoints = selected
                .Select(e => IndustrialCaliperKernel.InterpolatePosition(startPos, endPos, e.SamplePosition, sampleCount))
                .ToList();
            var primaryPosition = selected.Count > 0 ? selected[0].PhysicalPositionPx : 0.0;
            var singleUncertainty = selected.Count > 0
                ? selected.Average(static e => e.LocalizationSigmaPx)
                : double.NaN;

            if (!double.IsFinite(primaryPosition) ||
                (selected.Count > 0 && !double.IsFinite(singleUncertainty)) ||
                selectedPoints.Any(static p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            {
                return Fail("Computed single-edge position or uncertainty is non-finite.", out error);
            }

            var meetsSingleCount = selected.Count >= settings.ExpectedCount;
            var singleFailMsg = meetsSingleCount
                ? string.Empty
                : $"[NoFeature] Expected at least {settings.ExpectedCount} edge(s), got {selected.Count}";

            outcome = new CaliperToolMeasurementOutcome(
                MeetsExpectedCount: meetsSingleCount,
                FailureMessage: singleFailMsg,
                EdgeModelName: edgeModelName,
                FitResidual: fitResidual,
                AmbiguityCount: ambiguityCount,
                AmbiguityRate: ambiguityRate,
                TotalDetectedEdgeCount: detectedEdges.Count,
                ReportedDetectedEdgeCount: meetsSingleCount ? selected.Count : detectedEdges.Count,
                PairCount: 0,
                WidthValue: 0.0,
                PrimaryEdgePosition: NormalizeZero(primaryPosition),
                AverageDistance: 0.0,
                DistanceStdDev: 0.0,
                ReportedUncertaintyPx: singleUncertainty,
                OutputEdgePoints: selectedPoints,
                DrawEdgePoints: selectedPoints,
                PairDistances: new List<double>(),
                PairScores: new List<double>(),
                PairUncertainties: new List<double>(),
                EdgeDiagnostics: edgeDiagnostics);
            error = string.Empty;
            return true;
        }

        var useScoredPairing = isGaussianDerivative
            || settings.PairSelect != CaliperToolPairSelection.First
            || settings.ExpectedWidth > 0.0
            || settings.MinWidth > 0.0
            || settings.MaxWidth > 0.0;

        var pairs = new List<(int First, int Second)>();
        var pairScores = new List<double>();
        if (useScoredPairing)
        {
            var scoredPairs = CaliperMeasurementEngine.BuildScoredPairs(
                engineEdges,
                new CaliperPairSelectionOptions(
                    settings.CanonicalPairDirection,
                    settings.CanonicalPairSelect,
                    settings.ExpectedCount,
                    settings.ExpectedWidth,
                    settings.MinWidth,
                    settings.MaxWidth,
                    scanLine.Length * 0.5));
            foreach (var sp in scoredPairs)
            {
                pairs.Add((sp.FirstIndex, sp.SecondIndex));
                pairScores.Add(sp.Score);
            }
        }
        else
        {
            pairs = BuildAdjacentEdgePairs(detectedEdges, settings.PairDirection, settings.ExpectedCount);
            foreach (var (first, second) in pairs)
            {
                pairScores.Add(SafeMidpoint(detectedEdges[first].Strength, detectedEdges[second].Strength));
            }
        }

        var pairDistances = new List<double>(pairs.Count);
        var pairUncertainties = new List<double>(pairs.Count);
        var pairedEdgePoints = new List<Position>(pairs.Count * 2);

        foreach (var (first, second) in pairs)
        {
            var p1 = detectedEdges[first].Point;
            var p2 = detectedEdges[second].Point;
            var distance = SafeHypot(p2.X - p1.X, p2.Y - p1.Y);
            var pairSigma = SafeHypot(
                detectedEdges[first].LocalizationSigmaPx,
                detectedEdges[second].LocalizationSigmaPx);

            if (!double.IsFinite(distance) || !double.IsFinite(pairSigma))
            {
                return Fail("Computed edge-pair distance or uncertainty overflowed to non-finite value.", out error);
            }

            pairDistances.Add(NormalizeZero(distance));
            pairUncertainties.Add(NormalizeZero(pairSigma));
            pairedEdgePoints.Add(p1);
            pairedEdgePoints.Add(p2);
        }

        var pairCount = pairDistances.Count;
        var averageDistance = pairCount > 0 ? pairDistances.Average() : 0.0;
        var distanceStdDev = ComputeSampleStdDev(pairDistances, averageDistance);
        var pairUncertaintyMean = pairUncertainties.Count > 0 ? pairUncertainties.Average() : double.NaN;
        var widthValue = averageDistance;
        var firstEdgePosition = pairs.Count > 0 ? detectedEdges[pairs[0].First].PhysicalPositionPx : 0.0;
        var reportedUncertaintyPx = pairCount > 0
            ? Math.Max(distanceStdDev, pairUncertaintyMean)
            : double.NaN;

        if (!double.IsFinite(widthValue) ||
            !double.IsFinite(firstEdgePosition) ||
            !double.IsFinite(averageDistance) ||
            !double.IsFinite(distanceStdDev) ||
            (pairCount > 0 && !double.IsFinite(reportedUncertaintyPx)) ||
            pairScores.Any(static s => !double.IsFinite(s)))
        {
            return Fail("Computed edge-pair summary metrics contain non-finite values.", out error);
        }

        var drawEdges = BuildDrawEdgeList(detectedEdges, pairs, pairedEdgePoints);
        var meetsPairCount = pairCount >= settings.ExpectedCount;
        var pairFailMsg = meetsPairCount
            ? string.Empty
            : $"[NoFeature] Expected at least {settings.ExpectedCount} edge pair(s), got {pairCount}";

        outcome = new CaliperToolMeasurementOutcome(
            MeetsExpectedCount: meetsPairCount,
            FailureMessage: pairFailMsg,
            EdgeModelName: edgeModelName,
            FitResidual: fitResidual,
            AmbiguityCount: ambiguityCount,
            AmbiguityRate: ambiguityRate,
            TotalDetectedEdgeCount: detectedEdges.Count,
            ReportedDetectedEdgeCount: detectedEdges.Count,
            PairCount: pairCount,
            WidthValue: NormalizeZero(widthValue),
            PrimaryEdgePosition: NormalizeZero(firstEdgePosition),
            AverageDistance: NormalizeZero(averageDistance),
            DistanceStdDev: NormalizeZero(distanceStdDev),
            ReportedUncertaintyPx: reportedUncertaintyPx,
            OutputEdgePoints: pairedEdgePoints,
            DrawEdgePoints: drawEdges,
            PairDistances: pairDistances,
            PairScores: pairScores,
            PairUncertainties: pairUncertainties,
            EdgeDiagnostics: edgeDiagnostics);
        error = string.Empty;
        return true;
    }

    public static CaliperToolViewport ResolveSafeCanvasViewport(int canvasWidth, int canvasHeight)
    {
        var safeMaxX = Math.Min(Math.Max(0, canvasWidth - 1), SafeFixedPointDrawLimit);
        var safeMaxY = Math.Min(Math.Max(0, canvasHeight - 1), SafeFixedPointDrawLimit);
        return new CaliperToolViewport(0.0, 0.0, safeMaxX, safeMaxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        CaliperToolViewport viewport,
        out CaliperToolClippedSegment clippedSegment)
    {
        clippedSegment = default;
        if (!double.IsFinite(x0) ||
            !double.IsFinite(y0) ||
            !double.IsFinite(x1) ||
            !double.IsFinite(y1))
        {
            return false;
        }

        var minX = Math.Max(-SafeFixedPointDrawLimit, viewport.MinX);
        var minY = Math.Max(-SafeFixedPointDrawLimit, viewport.MinY);
        var maxX = Math.Min(SafeFixedPointDrawLimit, viewport.MaxX);
        var maxY = Math.Min(SafeFixedPointDrawLimit, viewport.MaxY);
        if (maxX < minX || maxY < minY)
        {
            return false;
        }

        const double extremeCoordThreshold = 1e8;
        double cx0;
        double cy0;
        double cx1;
        double cy1;

        var maxCoordAbs = Math.Max(
            Math.Max(Math.Abs(x0), Math.Abs(y0)),
            Math.Max(Math.Abs(x1), Math.Abs(y1)));

        if (maxCoordAbs > extremeCoordThreshold)
        {
            if (!TryClipExtremeSegmentToBox(x0, y0, x1, y1, minX, minY, maxX, maxY, out cx0, out cy0, out cx1, out cy1))
            {
                return false;
            }
        }
        else
        {
            var dx = x1 - x0;
            var dy = y1 - y0;
            var t0 = 0.0;
            var t1 = 1.0;

            if (!LiangBarskyClipTest(-dx, x0 - minX, ref t0, ref t1) ||
                !LiangBarskyClipTest(dx, maxX - x0, ref t0, ref t1) ||
                !LiangBarskyClipTest(-dy, y0 - minY, ref t0, ref t1) ||
                !LiangBarskyClipTest(dy, maxY - y0, ref t0, ref t1))
            {
                return false;
            }

            cx0 = x0 + (t0 * dx);
            cy0 = y0 + (t0 * dy);
            cx1 = x0 + (t1 * dx);
            cy1 = y0 + (t1 * dy);
        }

        var intMinX = (int)Math.Ceiling(minX);
        var intMinY = (int)Math.Ceiling(minY);
        var intMaxX = (int)Math.Floor(maxX);
        var intMaxY = (int)Math.Floor(maxY);
        if (intMaxX < intMinX || intMaxY < intMinY)
        {
            return false;
        }

        clippedSegment = new CaliperToolClippedSegment(
            StartX: (int)Math.Clamp(Math.Round(cx0), intMinX, intMaxX),
            StartY: (int)Math.Clamp(Math.Round(cy0), intMinY, intMaxY),
            EndX: (int)Math.Clamp(Math.Round(cx1), intMinX, intMaxX),
            EndY: (int)Math.Clamp(Math.Round(cy1), intMinY, intMaxY));
        return true;
    }

    public static CaliperToolOverlayPlan BuildOverlayPlan(
        int canvasWidth,
        int canvasHeight,
        in CaliperToolScanLine scanLine,
        CaliperToolMeasurementOutcome outcome,
        bool isSingleEdgeMode)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var labelText = isSingleEdgeMode
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Caliper Edge: {outcome.PrimaryEdgePosition:F2}px | Count: {outcome.DrawEdgePoints.Count}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Caliper Width: {outcome.WidthValue:F2}px | Pairs: {outcome.PairCount}");

        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            return new CaliperToolOverlayPlan(
                CanvasWidth: Math.Max(0, canvasWidth),
                CanvasHeight: Math.Max(0, canvasHeight),
                SafeViewport: new CaliperToolViewport(0.0, 0.0, 0.0, 0.0),
                ScanSegment: null,
                EdgeMarkers: Array.Empty<CaliperToolOverlayMarker>(),
                LabelAnchor: (0, 0),
                LabelText: labelText);
        }

        var viewport = ResolveSafeCanvasViewport(canvasWidth, canvasHeight);
        CaliperToolClippedSegment? scanSegment = TryClipSegmentLiangBarsky(
            scanLine.StartX,
            scanLine.StartY,
            scanLine.EndX,
            scanLine.EndY,
            viewport,
            out var clipped)
            ? clipped
            : null;

        var intMinX = (int)viewport.MinX;
        var intMinY = (int)viewport.MinY;
        var intMaxX = (int)viewport.MaxX;
        var intMaxY = (int)viewport.MaxY;

        var markers = new List<CaliperToolOverlayMarker>(outcome.DrawEdgePoints.Count);
        for (var i = 0; i < outcome.DrawEdgePoints.Count; i++)
        {
            var pt = outcome.DrawEdgePoints[i];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            {
                continue;
            }

            var rx = Math.Round(pt.X);
            var ry = Math.Round(pt.Y);
            if (rx < intMinX || rx > intMaxX || ry < intMinY || ry > intMaxY)
            {
                continue;
            }

            var isPairedOrSelected = isSingleEdgeMode || i < outcome.PairCount * 2;
            markers.Add(new CaliperToolOverlayMarker(
                CenterX: (int)rx,
                CenterY: (int)ry,
                Radius: EdgeMarkerRadiusPx,
                IsPairedOrSelected: isPairedOrSelected));
        }

        var anchorX = Math.Clamp(8, 0, intMaxX);
        var anchorY = Math.Clamp(24, 0, intMaxY);

        return new CaliperToolOverlayPlan(
            CanvasWidth: canvasWidth,
            CanvasHeight: canvasHeight,
            SafeViewport: viewport,
            ScanSegment: scanSegment,
            EdgeMarkers: markers,
            LabelAnchor: (anchorX, anchorY),
            LabelText: labelText);
    }

    public static double SafeHypot(double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return double.NaN;
        }

        return double.Hypot(dx, dy);
    }

    public static double SafeMidpoint(double a, double b)
    {
        if (!double.IsFinite(a) || !double.IsFinite(b))
        {
            return double.NaN;
        }

        return (a < 0.0) != (b < 0.0)
            ? (a + b) * 0.5
            : a + ((b - a) * 0.5);
    }

    public static bool TryParseDirection(
        string? raw,
        out CaliperToolScanDirection direction,
        out string canonical)
    {
        direction = default;
        canonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("Horizontal", StringComparison.OrdinalIgnoreCase))
        {
            direction = CaliperToolScanDirection.Horizontal;
            canonical = "Horizontal";
            return true;
        }

        if (token.Equals("Vertical", StringComparison.OrdinalIgnoreCase))
        {
            direction = CaliperToolScanDirection.Vertical;
            canonical = "Vertical";
            return true;
        }

        if (token.Equals("Custom", StringComparison.OrdinalIgnoreCase))
        {
            direction = CaliperToolScanDirection.Custom;
            canonical = "Custom";
            return true;
        }

        return false;
    }

    public static bool TryParsePolarity(
        string? raw,
        out CaliperToolPolarityFilter polarity,
        out string canonical)
    {
        polarity = default;
        canonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("DarkToLight", StringComparison.OrdinalIgnoreCase))
        {
            polarity = CaliperToolPolarityFilter.DarkToLight;
            canonical = "DarkToLight";
            return true;
        }

        if (token.Equals("LightToDark", StringComparison.OrdinalIgnoreCase))
        {
            polarity = CaliperToolPolarityFilter.LightToDark;
            canonical = "LightToDark";
            return true;
        }

        if (token.Equals("Both", StringComparison.OrdinalIgnoreCase))
        {
            polarity = CaliperToolPolarityFilter.Both;
            canonical = "Both";
            return true;
        }

        return false;
    }

    public static bool TryParseMeasureMode(
        string? raw,
        out CaliperToolMeasureMode mode,
        out string canonical)
    {
        mode = default;
        canonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("edge_pairs", StringComparison.OrdinalIgnoreCase))
        {
            mode = CaliperToolMeasureMode.EdgePairs;
            canonical = "edge_pairs";
            return true;
        }

        if (token.Equals("single_edge", StringComparison.OrdinalIgnoreCase))
        {
            mode = CaliperToolMeasureMode.SingleEdge;
            canonical = "single_edge";
            return true;
        }

        return false;
    }

    public static bool TryParsePairDirection(
        string? raw,
        out CaliperToolPairDirection pairDirection,
        out string canonical)
    {
        pairDirection = default;
        canonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("positive_to_negative", StringComparison.OrdinalIgnoreCase))
        {
            pairDirection = CaliperToolPairDirection.PositiveToNegative;
            canonical = "positive_to_negative";
            return true;
        }

        if (token.Equals("negative_to_positive", StringComparison.OrdinalIgnoreCase))
        {
            pairDirection = CaliperToolPairDirection.NegativeToPositive;
            canonical = "negative_to_positive";
            return true;
        }

        if (token.Equals("any", StringComparison.OrdinalIgnoreCase))
        {
            pairDirection = CaliperToolPairDirection.Any;
            canonical = "any";
            return true;
        }

        return false;
    }

    public static bool TryParsePairSelection(
        string? raw,
        out CaliperToolPairSelection selection,
        out string canonical)
    {
        selection = default;
        canonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("First", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolPairSelection.First;
            canonical = "First";
            return true;
        }

        if (token.Equals("Last", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolPairSelection.Last;
            canonical = "Last";
            return true;
        }

        if (token.Equals("Strongest", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolPairSelection.Strongest;
            canonical = "Strongest";
            return true;
        }

        if (token.Equals("BestScore", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolPairSelection.BestScore;
            canonical = "BestScore";
            return true;
        }

        if (token.Equals("ClosestToCenter", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("closest_to_center", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolPairSelection.ClosestToCenter;
            canonical = "ClosestToCenter";
            return true;
        }

        return false;
    }

    public static bool TryParseSingleEdgeSelection(
        string? raw,
        out CaliperToolSingleEdgeSelection selection,
        out string canonical)
    {
        selection = default;
        canonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("First", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolSingleEdgeSelection.First;
            canonical = "First";
            return true;
        }

        if (token.Equals("Last", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolSingleEdgeSelection.Last;
            canonical = "Last";
            return true;
        }

        if (token.Equals("Strongest", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolSingleEdgeSelection.Strongest;
            canonical = "Strongest";
            return true;
        }

        if (token.Equals("ClosestToCenter", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("closest_to_center", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolSingleEdgeSelection.ClosestToCenter;
            canonical = "ClosestToCenter";
            return true;
        }

        if (token.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            selection = CaliperToolSingleEdgeSelection.All;
            canonical = "All";
            return true;
        }

        return false;
    }

    public static bool TryParseSubPixelMode(
        string? raw,
        out CaliperToolSubPixelModel model,
        out string requestedCanonical,
        out string effectiveCanonical)
    {
        model = default;
        requestedCanonical = string.Empty;
        effectiveCanonical = string.Empty;
        if (!TryExtractEnumToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("gradient_centroid", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("gradientcentroid", StringComparison.OrdinalIgnoreCase))
        {
            model = CaliperToolSubPixelModel.GradientCentroid;
            requestedCanonical = "gradient_centroid";
            effectiveCanonical = "gradient_centroid";
            return true;
        }

        if (token.Equals("gradient_moment", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("gradientmoment", StringComparison.OrdinalIgnoreCase))
        {
            model = CaliperToolSubPixelModel.GradientMoment;
            requestedCanonical = "gradient_moment";
            effectiveCanonical = "gradient_moment";
            return true;
        }

        if (token.Equals("zernike", StringComparison.OrdinalIgnoreCase))
        {
            model = CaliperToolSubPixelModel.GradientMoment;
            requestedCanonical = "zernike";
            effectiveCanonical = "gradient_moment";
            return true;
        }

        if (token.Equals("gaussian_derivative", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("gaussianderivative", StringComparison.OrdinalIgnoreCase) ||
            token.Equals("steger", StringComparison.OrdinalIgnoreCase))
        {
            model = CaliperToolSubPixelModel.GaussianDerivative;
            requestedCanonical = "gaussian_derivative";
            effectiveCanonical = "gaussian_derivative";
            return true;
        }

        return false;
    }

    public static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string lookupError)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        value = double.NaN;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return false;
            }

            value = defaultValue;
            return true;
        }

        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryConvertStrictDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string lookupError)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        value = 0;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return false;
            }

            value = defaultValue;
            return true;
        }

        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryConvertStrictInt(raw, out value);
    }

    public static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value,
        out string lookupError)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        value = false;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return false;
            }

            value = defaultValue;
            return true;
        }

        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryConvertStrictBool(raw, out value);
    }

    public static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string lookupError)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        value = string.Empty;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return false;
            }

            value = defaultValue;
            return true;
        }

        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s)
        {
            value = s.Trim();
            return !string.IsNullOrEmpty(value);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString()?.Trim() ?? string.Empty;
            return !string.IsNullOrEmpty(value);
        }

        return false;
    }

    public static bool TryConvertStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (IsNullPayload(raw))
        {
            return false;
        }

        const NumberStyles styles = NumberStyles.Float;
        switch (raw)
        {
            case bool:
                return false;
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
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s when !string.IsNullOrWhiteSpace(s) &&
                               double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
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
                return false;
        }
    }

    public static bool TryConvertStrictInt(object? raw, out int value)
    {
        value = 0;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw)
        {
            case bool:
                return false;
            case int i:
                value = i;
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
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                value = (int)u32;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                value = (int)u64;
                return true;
            case float f:
                return TryConvertExactIntegralDouble(f, out value);
            case double d:
                return TryConvertExactIntegralDouble(d, out value);
            case decimal dec when decimal.Truncate(dec) == dec && dec >= int.MinValue && dec <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s):
            {
                var trimmed = s.Trim();
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                {
                    value = parsedInt;
                    return true;
                }

                if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble))
                {
                    return TryConvertExactIntegralDouble(parsedDouble, out value);
                }

                return false;
            }
            case JsonElement { ValueKind: JsonValueKind.Number } je:
            {
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd))
                {
                    return TryConvertExactIntegralDouble(jd, out value);
                }

                return false;
            }
            case JsonElement { ValueKind: JsonValueKind.String } je when je.GetString() is { } js:
                return TryConvertStrictInt(js, out value);
            default:
                return false;
        }
    }

    public static bool TryConvertStrictBool(object? raw, out bool value)
    {
        value = false;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s when bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js && bool.TryParse(js.Trim(), out var parsedJsonBool):
                value = parsedJsonBool;
                return true;
            default:
                return false;
        }
    }

    private static bool TryParseRawSearchRect(
        object? rawRegion,
        out int x,
        out int y,
        out int width,
        out int height,
        out string error)
    {
        x = 0;
        y = 0;
        width = 0;
        height = 0;
        error = string.Empty;

        switch (rawRegion)
        {
            case CaliperToolRect typedRect:
                x = typedRect.X;
                y = typedRect.Y;
                width = typedRect.Width;
                height = typedRect.Height;
                return true;

            case CaliperToolRawRect rawRect:
                if (!TryConvertExactIntegralDouble(rawRect.X, out x) ||
                    !TryConvertExactIntegralDouble(rawRect.Y, out y) ||
                    !TryConvertExactIntegralDouble(rawRect.Width, out width) ||
                    !TryConvertExactIntegralDouble(rawRect.Height, out height))
                {
                    return Fail("SearchRegion coordinates and dimensions must be finite exact integers.", out error);
                }

                return true;

            case RegionOfInterest roiVo:
                if (!TryConvertExactIntegralDouble(roiVo.X, out x) ||
                    !TryConvertExactIntegralDouble(roiVo.Y, out y) ||
                    !TryConvertExactIntegralDouble(roiVo.Width, out width) ||
                    !TryConvertExactIntegralDouble(roiVo.Height, out height))
                {
                    return Fail("SearchRegion coordinates and dimensions must be finite exact integers.", out error);
                }

                return true;

            case JsonElement jsonElement:
                return TryParseSearchRectFromJsonElement(jsonElement, out x, out y, out width, out height, out error);

            case string jsonText when !string.IsNullOrWhiteSpace(jsonText):
                try
                {
                    using var doc = JsonDocument.Parse(jsonText);
                    return TryParseSearchRectFromJsonElement(doc.RootElement, out x, out y, out width, out height, out error);
                }
                catch (JsonException)
                {
                    return Fail("SearchRegion string input must be a valid JSON object with X, Y, Width, Height.", out error);
                }

            case IDictionary<string, object> genericDict:
                return TryParseSearchRectFromPairs(
                    genericDict.Select(static kv => new KeyValuePair<string, object?>(kv.Key, kv.Value)),
                    out x,
                    out y,
                    out width,
                    out height,
                    out error);

            case IReadOnlyDictionary<string, object?> readOnlyDict:
                return TryParseSearchRectFromPairs(
                    readOnlyDict,
                    out x,
                    out y,
                    out width,
                    out height,
                    out error);

            case IDictionary legacyDict:
            {
                var pairs = new List<KeyValuePair<string, object?>>(legacyDict.Count);
                foreach (DictionaryEntry entry in legacyDict)
                {
                    if (entry.Key is not string keyStr)
                    {
                        return Fail("SearchRegion dictionary keys must be strings.", out error);
                    }

                    pairs.Add(new KeyValuePair<string, object?>(keyStr, entry.Value));
                }

                return TryParseSearchRectFromPairs(pairs, out x, out y, out width, out height, out error);
            }

            default:
                return Fail(
                    "SearchRegion must be a Rect, RegionOfInterest, or dictionary/JSON object with finite integer X, Y, Width, Height.",
                    out error);
        }
    }

    private static bool TryParseSearchRectFromJsonElement(
        JsonElement element,
        out int x,
        out int y,
        out int width,
        out int height,
        out string error)
    {
        x = 0;
        y = 0;
        width = 0;
        height = 0;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return Fail("SearchRegion JSON payload must be an object with X, Y, Width, Height.", out error);
        }

        var pairs = new List<KeyValuePair<string, object?>>();
        foreach (var prop in element.EnumerateObject())
        {
            pairs.Add(new KeyValuePair<string, object?>(prop.Name, prop.Value));
        }

        return TryParseSearchRectFromPairs(pairs, out x, out y, out width, out height, out error);
    }

    private static bool TryParseSearchRectFromPairs(
        IEnumerable<KeyValuePair<string, object?>> pairs,
        out int x,
        out int y,
        out int width,
        out int height,
        out string error)
    {
        x = 0;
        y = 0;
        width = 0;
        height = 0;
        var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in pairs)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
            {
                continue;
            }

            var trimmedKey = kv.Key.Trim();
            if (!normalized.TryAdd(trimmedKey, kv.Value))
            {
                return Fail($"SearchRegion contains duplicate ambiguous field '{trimmedKey}'.", out error);
            }
        }

        if (!normalized.TryGetValue("X", out var rawX) ||
            !normalized.TryGetValue("Y", out var rawY) ||
            !normalized.TryGetValue("Width", out var rawW) ||
            !normalized.TryGetValue("Height", out var rawH))
        {
            return Fail("SearchRegion must contain X, Y, Width, and Height fields.", out error);
        }

        if (!TryConvertStrictInt(rawX, out x) ||
            !TryConvertStrictInt(rawY, out y) ||
            !TryConvertStrictInt(rawW, out width) ||
            !TryConvertStrictInt(rawH, out height))
        {
            return Fail("SearchRegion fields X, Y, Width, and Height must be finite exact integers.", out error);
        }

        error = string.Empty;
        return true;
    }

    private static (double StartX, double StartY, double EndX, double EndY, double Length) BuildBoundedScanEndpoints(
        CaliperToolRect roi,
        CaliperToolScanDirection direction,
        double angleDeg)
    {
        var minX = (double)roi.Left;
        var maxX = (double)(roi.Right - 1);
        var minY = (double)roi.Top;
        var maxY = (double)(roi.Bottom - 1);
        var cx = SafeMidpoint(minX, maxX);
        var cy = SafeMidpoint(minY, maxY);

        double startX;
        double startY;
        double endX;
        double endY;

        if (direction == CaliperToolScanDirection.Vertical)
        {
            startX = cx;
            startY = minY;
            endX = cx;
            endY = maxY;
        }
        else if (direction == CaliperToolScanDirection.Custom)
        {
            var rad = angleDeg * Math.PI / 180.0;
            var dirX = Math.Cos(rad);
            var dirY = Math.Sin(rad);
            var halfX = (maxX - minX) * 0.5;
            var halfY = (maxY - minY) * 0.5;
            var tMax = double.PositiveInfinity;
            if (Math.Abs(dirX) > 1e-12)
            {
                tMax = Math.Min(tMax, halfX / Math.Abs(dirX));
            }

            if (Math.Abs(dirY) > 1e-12)
            {
                tMax = Math.Min(tMax, halfY / Math.Abs(dirY));
            }

            if (!double.IsFinite(tMax))
            {
                tMax = 0.0;
            }

            startX = Math.Clamp(cx - (dirX * tMax), minX, maxX);
            startY = Math.Clamp(cy - (dirY * tMax), minY, maxY);
            endX = Math.Clamp(cx + (dirX * tMax), minX, maxX);
            endY = Math.Clamp(cy + (dirY * tMax), minY, maxY);
        }
        else
        {
            startX = minX;
            startY = cy;
            endX = maxX;
            endY = cy;
        }

        var length = SafeHypot(endX - startX, endY - startY);
        return (startX, startY, endX, endY, length);
    }

    private static (double StartX, double StartY, double EndX, double EndY, double Length) BuildLegacyScanEndpoints(
        CaliperToolRect roi,
        CaliperToolScanDirection direction,
        double angleDeg)
    {
        var cx = roi.X + (roi.Width * 0.5);
        var cy = roi.Y + (roi.Height * 0.5);

        double startX;
        double startY;
        double endX;
        double endY;

        if (direction == CaliperToolScanDirection.Vertical)
        {
            startX = cx;
            startY = roi.Top;
            endX = cx;
            endY = roi.Bottom - 1.0;
        }
        else if (direction == CaliperToolScanDirection.Custom)
        {
            var rad = angleDeg * Math.PI / 180.0;
            var halfLen = SafeHypot(roi.Width, roi.Height) * 0.5;
            var dx = Math.Cos(rad) * halfLen;
            var dy = Math.Sin(rad) * halfLen;
            startX = cx - dx;
            startY = cy - dy;
            endX = cx + dx;
            endY = cy + dy;
        }
        else
        {
            startX = roi.Left;
            startY = cy;
            endX = roi.Right - 1.0;
            endY = cy;
        }

        var length = SafeHypot(endX - startX, endY - startY);
        return (startX, startY, endX, endY, length);
    }

    private static double ResolveMaxPerpendicularSpan(CaliperToolRect roi, CaliperToolScanDirection direction) =>
        direction switch
        {
            CaliperToolScanDirection.Vertical => Math.Max(0.0, roi.Width - 1.0),
            CaliperToolScanDirection.Custom => Math.Max(0.0, Math.Min(roi.Width, roi.Height) - 1.0),
            _ => Math.Max(0.0, roi.Height - 1.0)
        };

    private static int ResolveLegacyProfileSampleCount(double scanLength, bool subpixel)
    {
        var oversample = subpixel ? 6.0 : 2.5;
        var sampleCount = (int)Math.Ceiling(Math.Max(scanLength, 1.0) * oversample);
        return Math.Clamp(Math.Max(sampleCount, 48), 48, 4096);
    }

    private static double ComputeAcrossOffset(int index, int acrossCount, double halfSpan, double safeSpan)
    {
        if (acrossCount <= 1)
        {
            return 0.0;
        }

        if (index == 0)
        {
            return -halfSpan;
        }

        if (index == acrossCount - 1)
        {
            return halfSpan;
        }

        return -halfSpan + (safeSpan * index / (acrossCount - 1));
    }

    private static double SamplePlaneBilinear(ReadOnlySpan<byte> plane, int width, int height, double x, double y)
    {
        var clampedX = Math.Clamp(x, 0.0, width - 1.0);
        var clampedY = Math.Clamp(y, 0.0, height - 1.0);
        var x0 = (int)Math.Floor(clampedX);
        var y0 = (int)Math.Floor(clampedY);
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = clampedX - x0;
        var fy = clampedY - y0;

        var row0 = y0 * width;
        var row1 = y1 * width;
        double v00 = plane[row0 + x0];
        double v10 = plane[row0 + x1];
        double v01 = plane[row1 + x0];
        double v11 = plane[row1 + x1];

        var top = v00 + ((v10 - v00) * fx);
        var bottom = v01 + ((v11 - v01) * fx);
        return top + ((bottom - top) * fy);
    }

    private static double SamplePlaneBilinear(ReadOnlySpan<double> plane, int width, int height, double x, double y)
    {
        var clampedX = Math.Clamp(x, 0.0, width - 1.0);
        var clampedY = Math.Clamp(y, 0.0, height - 1.0);
        var x0 = (int)Math.Floor(clampedX);
        var y0 = (int)Math.Floor(clampedY);
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = clampedX - x0;
        var fy = clampedY - y0;

        var row0 = y0 * width;
        var row1 = y1 * width;
        var v00 = plane[row0 + x0];
        var v10 = plane[row0 + x1];
        var v01 = plane[row1 + x0];
        var v11 = plane[row1 + x1];

        var top = v00 + ((v10 - v00) * fx);
        var bottom = v01 + ((v11 - v01) * fx);
        return top + ((bottom - top) * fy);
    }

    private static double RefineSubpixelLegacy(
        IReadOnlyList<double> samples,
        int idx,
        double fallbackT,
        int sampleCount,
        double edgeThreshold,
        CaliperToolPolarityFilter edgePolarity,
        CaliperToolSubPixelModel subPixelModel)
    {
        if (idx <= 0 || idx >= samples.Count - 1)
        {
            return fallbackT;
        }

        if (TryBuildGradientWindow(samples, idx, sampleCount, edgePolarity, out var window, out var start))
        {
            var thresholdByte = (byte)Math.Clamp(edgeThreshold, 1.0, 255.0);
            if (subPixelModel == CaliperToolSubPixelModel.GradientMoment &&
                TryComputeWindowGradientMoment(window, thresholdByte, out var momentOffset))
            {
                // 前向差分 window[i] = samples[start + i + 1] - samples[start + i] 的物理中心位于 start + i + 0.5
                var refinedSampleIdx = start + momentOffset + 0.5;
                return Math.Clamp(refinedSampleIdx / Math.Max(sampleCount - 1, 1), 0.0, 1.0);
            }

            if (TryComputeWindowCentroid(window, thresholdByte, out var centroidOffset))
            {
                var refinedSampleIdx = start + centroidOffset + 0.5;
                return Math.Clamp(refinedSampleIdx / Math.Max(sampleCount - 1, 1), 0.0, 1.0);
            }
        }

        // 梯度幅值三点抛物线插值回退（禁止对单调原始灰度斜坡拐点直接套二次极值公式导致除零发散）
        if (idx <= 1 || idx >= samples.Count - 2)
        {
            return fallbackT;
        }

        var gPrev = Math.Abs(samples[idx] - samples[idx - 2]) * 0.5;
        var gCurr = Math.Abs(samples[idx + 1] - samples[idx - 1]) * 0.5;
        var gNext = Math.Abs(samples[idx + 2] - samples[idx]) * 0.5;
        var denom = gPrev - (2.0 * gCurr) + gNext;
        if (!double.IsFinite(denom) || denom >= -1e-9 || gCurr < gPrev || gCurr < gNext)
        {
            return fallbackT;
        }

        var offset = Math.Clamp(0.5 * (gPrev - gNext) / denom, -0.5, 0.5);
        var refinedIndex = idx + offset;
        return Math.Clamp(refinedIndex / Math.Max(sampleCount - 1, 1), 0.0, 1.0);
    }

    private static bool TryBuildGradientWindow(
        IReadOnlyList<double> samples,
        int edgeIndex,
        int sampleCount,
        CaliperToolPolarityFilter polarity,
        out float[] window,
        out int start)
    {
        window = Array.Empty<float>();
        start = 0;

        var gradientCount = samples.Count - 1;
        if (gradientCount < 3)
        {
            return false;
        }

        var gradientIndex = edgeIndex - 1;
        if (gradientIndex < 0 || gradientIndex >= gradientCount)
        {
            return false;
        }

        var windowRadius = Math.Clamp(sampleCount / 20, 2, 6);
        start = Math.Max(0, gradientIndex - windowRadius);
        var end = Math.Min(gradientCount - 1, gradientIndex + windowRadius);
        var length = end - start + 1;
        if (length < 3)
        {
            return false;
        }

        window = new float[length];
        for (var i = 0; i < length; i++)
        {
            var grad = samples[start + i + 1] - samples[start + i];
            grad = polarity switch
            {
                CaliperToolPolarityFilter.DarkToLight => Math.Max(0.0, grad),
                CaliperToolPolarityFilter.LightToDark => Math.Max(0.0, -grad),
                _ => Math.Abs(grad)
            };
            window[i] = (float)Math.Min(255.0, grad);
        }

        return true;
    }

    private static bool TryComputeWindowCentroid(float[] grayValues, byte threshold, out float centroid)
    {
        centroid = -1f;
        if (grayValues.Length == 0)
        {
            return false;
        }

        byte effectiveThreshold = threshold > 0 ? threshold : (byte)20;
        double weightedSum = 0.0;
        double graySum = 0.0;

        for (var i = 0; i < grayValues.Length; i++)
        {
            var gray = grayValues[i];
            if (gray >= effectiveThreshold)
            {
                weightedSum += i * gray;
                graySum += gray;
            }
        }

        if (graySum < LegacyMinValidMomentSum)
        {
            return false;
        }

        centroid = (float)(weightedSum / graySum);
        return float.IsFinite(centroid);
    }

    private static bool TryComputeWindowGradientMoment(float[] values, byte threshold, out float position)
    {
        position = -1f;
        var length = values.Length;
        if (length < 2)
        {
            return false;
        }

        var gradientLength = length - 1;
        var center = (gradientLength - 1) / 2.0;
        var radius = Math.Max(center, 1.0);
        double gradientSum = 0.0;
        double firstOrderMoment = 0.0;
        double thresholdDouble = threshold;

        for (var i = 0; i < gradientLength; i++)
        {
            double gradientMagnitude = Math.Abs(values[i + 1] - values[i]);
            if (gradientMagnitude < thresholdDouble)
            {
                continue;
            }

            gradientSum += gradientMagnitude;
            firstOrderMoment += gradientMagnitude * ((i - center) / radius);
        }

        if (gradientSum < LegacyMinValidMomentSum)
        {
            return false;
        }

        var normalizedOffset = (firstOrderMoment / gradientSum) * 2.0;
        var offset = normalizedOffset * (radius / 2.0);
        var rawPos = center + offset + 0.5;
        position = (float)Math.Clamp(rawPos, 0.0, length - 1.0);
        return float.IsFinite(position);
    }

    private static double EstimateLocalizationSigmaPx(
        IReadOnlyList<double> samples,
        double edgePosition,
        int sampleCount,
        double physicalLengthPx)
    {
        if (samples.Count < 3)
        {
            return physicalLengthPx / Math.Max(sampleCount - 1, 1);
        }

        var centerIndex = Math.Clamp((int)Math.Round(edgePosition), 1, samples.Count - 2);
        var localGradient = Math.Max(
            Math.Max(
                Math.Abs(samples[centerIndex] - samples[centerIndex - 1]),
                Math.Abs(samples[centerIndex + 1] - samples[centerIndex])),
            Math.Abs(samples[centerIndex + 1] - samples[centerIndex - 1]) * 0.5);
        var localNoise = EstimateLocalNoise(samples, centerIndex, radius: 4);
        var samplePitchPx = physicalLengthPx / Math.Max(sampleCount - 1, 1);
        if (localGradient < 1e-6)
        {
            return samplePitchPx;
        }

        var sigmaSamples = Math.Clamp((localNoise + 0.25) / localGradient, 0.02, 1.0);
        return Math.Max(samplePitchPx * sigmaSamples, samplePitchPx * 0.05);
    }

    private static double EstimateLocalNoise(IReadOnlyList<double> samples, int centerIndex, int radius)
    {
        var start = Math.Max(1, centerIndex - radius);
        var end = Math.Min(samples.Count - 2, centerIndex + radius);
        if (end < start)
        {
            return 0.0;
        }

        var residuals = new List<double>(end - start + 1);
        for (var i = start; i <= end; i++)
        {
            var predicted = SafeMidpoint(samples[i - 1], samples[i + 1]);
            residuals.Add(Math.Abs(samples[i] - predicted));
        }

        if (residuals.Count == 0)
        {
            return 0.0;
        }

        residuals.Sort();
        var median = residuals[residuals.Count / 2];
        return median * 1.4826;
    }

    private static List<(int First, int Second)> BuildAdjacentEdgePairs(
        IReadOnlyList<CaliperToolEdgeRecord> edges,
        CaliperToolPairDirection pairDirection,
        int maxPairs)
    {
        var pairs = new List<(int First, int Second)>();
        if (maxPairs <= 0 || edges.Count < 2)
        {
            return pairs;
        }

        for (var i = 0; i < edges.Count - 1 && pairs.Count < maxPairs; i++)
        {
            var first = edges[i];
            var second = edges[i + 1];
            if (first.Polarity == second.Polarity)
            {
                continue;
            }

            if (!AdjacentPairDirectionMatches(first.Polarity, second.Polarity, pairDirection))
            {
                continue;
            }

            pairs.Add((i, i + 1));
            i++;
        }

        return pairs;
    }

    private static bool AdjacentPairDirectionMatches(
        CaliperEdgePolarity first,
        CaliperEdgePolarity second,
        CaliperToolPairDirection pairDirection) =>
        pairDirection switch
        {
            CaliperToolPairDirection.PositiveToNegative =>
                first == CaliperEdgePolarity.DarkToLight && second == CaliperEdgePolarity.LightToDark,
            CaliperToolPairDirection.NegativeToPositive =>
                first == CaliperEdgePolarity.LightToDark && second == CaliperEdgePolarity.DarkToLight,
            _ => true
        };

    private static List<Position> BuildDrawEdgeList(
        IReadOnlyList<CaliperToolEdgeRecord> detectedEdges,
        IReadOnlyList<(int First, int Second)> pairs,
        IReadOnlyList<Position> pairedEdgePoints)
    {
        if (pairs.Count == 0)
        {
            return detectedEdges.Select(static e => e.Point).ToList();
        }

        var used = new bool[detectedEdges.Count];
        foreach (var (first, second) in pairs)
        {
            if (first >= 0 && first < used.Length)
            {
                used[first] = true;
            }

            if (second >= 0 && second < used.Length)
            {
                used[second] = true;
            }
        }

        var drawEdges = new List<Position>(detectedEdges.Count);
        drawEdges.AddRange(pairedEdgePoints);
        for (var i = 0; i < detectedEdges.Count; i++)
        {
            if (!used[i])
            {
                drawEdges.Add(detectedEdges[i].Point);
            }
        }

        return drawEdges;
    }

    private static double ComputeRms(ReadOnlySpan<double> values)
    {
        if (values.Length == 0)
        {
            return double.NaN;
        }

        var maxAbs = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            var abs = Math.Abs(values[i]);
            if (abs > maxAbs)
            {
                maxAbs = abs;
            }
        }

        if (maxAbs == 0.0)
        {
            return 0.0;
        }

        double scaledSqSum = 0.0;
        for (var i = 0; i < values.Length; i++)
        {
            var r = values[i] / maxAbs;
            scaledSqSum += r * r;
        }

        return maxAbs * Math.Sqrt(scaledSqSum / values.Length);
    }

    private static double ComputeSampleStdDev(IReadOnlyList<double> values, double mean)
    {
        if (values.Count <= 1)
        {
            return 0.0;
        }

        var maxDiff = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var diff = Math.Abs(values[i] - mean);
            if (diff > maxDiff)
            {
                maxDiff = diff;
            }
        }

        if (maxDiff == 0.0)
        {
            return 0.0;
        }

        double scaledSumSq = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var r = (values[i] - mean) / maxDiff;
            scaledSumSq += r * r;
        }

        return maxDiff * Math.Sqrt(Math.Max(0.0, scaledSumSq / (values.Count - 1)));
    }

    private static bool TryClipExtremeSegmentToBox(
        double x0,
        double y0,
        double x1,
        double y1,
        double minX,
        double minY,
        double maxX,
        double maxY,
        out double cx0,
        out double cy0,
        out double cx1,
        out double cy1)
    {
        cx0 = 0.0;
        cy0 = 0.0;
        cx1 = 0.0;
        cy1 = 0.0;

        var absDx = Math.Abs((x1 * 0.5) - (x0 * 0.5));
        var absDy = Math.Abs((y1 * 0.5) - (y0 * 0.5));
        if (absDx == 0.0 && absDy == 0.0)
        {
            if (x0 < minX || x0 > maxX || y0 < minY || y0 > maxY)
            {
                return false;
            }

            cx0 = x0;
            cy0 = y0;
            cx1 = x0;
            cy1 = y0;
            return true;
        }

        if (absDx >= absDy)
        {
            var segMinX = Math.Min(x0, x1);
            var segMaxX = Math.Max(x0, x1);
            var xa = Math.Max(minX, segMinX);
            var xb = Math.Min(maxX, segMaxX);
            if (xa > xb)
            {
                return false;
            }

            var slope = ((y1 * 0.5) - (y0 * 0.5)) / ((x1 * 0.5) - (x0 * 0.5));
            var yAtZero = InterpolateCrossAxisAtZero(x0, y0, x1, y1, slope);
            if (!double.IsFinite(slope) || !double.IsFinite(yAtZero))
            {
                return false;
            }

            var sx0 = x1 >= x0 ? xa : xb;
            var sx1 = x1 >= x0 ? xb : xa;
            var sy0 = yAtZero + (slope * sx0);
            var sy1 = yAtZero + (slope * sx1);

            var dx = sx1 - sx0;
            var dy = sy1 - sy0;
            var t0 = 0.0;
            var t1 = 1.0;
            if (!LiangBarskyClipTest(-dx, sx0 - minX, ref t0, ref t1) ||
                !LiangBarskyClipTest(dx, maxX - sx0, ref t0, ref t1) ||
                !LiangBarskyClipTest(-dy, sy0 - minY, ref t0, ref t1) ||
                !LiangBarskyClipTest(dy, maxY - sy0, ref t0, ref t1))
            {
                return false;
            }

            cx0 = sx0 + (t0 * dx);
            cy0 = sy0 + (t0 * dy);
            cx1 = sx0 + (t1 * dx);
            cy1 = sy0 + (t1 * dy);
            return double.IsFinite(cx0) && double.IsFinite(cy0) && double.IsFinite(cx1) && double.IsFinite(cy1);
        }
        else
        {
            var segMinY = Math.Min(y0, y1);
            var segMaxY = Math.Max(y0, y1);
            var ya = Math.Max(minY, segMinY);
            var yb = Math.Min(maxY, segMaxY);
            if (ya > yb)
            {
                return false;
            }

            var invSlope = ((x1 * 0.5) - (x0 * 0.5)) / ((y1 * 0.5) - (y0 * 0.5));
            var xAtZero = InterpolateCrossAxisAtZero(y0, x0, y1, x1, invSlope);
            if (!double.IsFinite(invSlope) || !double.IsFinite(xAtZero))
            {
                return false;
            }

            var sy0 = y1 >= y0 ? ya : yb;
            var sy1 = y1 >= y0 ? yb : ya;
            var sx0 = xAtZero + (invSlope * sy0);
            var sx1 = xAtZero + (invSlope * sy1);

            var dx = sx1 - sx0;
            var dy = sy1 - sy0;
            var t0 = 0.0;
            var t1 = 1.0;
            if (!LiangBarskyClipTest(-dx, sx0 - minX, ref t0, ref t1) ||
                !LiangBarskyClipTest(dx, maxX - sx0, ref t0, ref t1) ||
                !LiangBarskyClipTest(-dy, sy0 - minY, ref t0, ref t1) ||
                !LiangBarskyClipTest(dy, maxY - sy0, ref t0, ref t1))
            {
                return false;
            }

            cx0 = sx0 + (t0 * dx);
            cy0 = sy0 + (t0 * dy);
            cx1 = sx0 + (t1 * dx);
            cy1 = sy0 + (t1 * dy);
            return double.IsFinite(cx0) && double.IsFinite(cy0) && double.IsFinite(cx1) && double.IsFinite(cy1);
        }
    }

    private static double InterpolateCrossAxisAtZero(double u0, double v0, double u1, double v1, double dvDu)
    {
        if ((u0 <= 0.0 && u1 >= 0.0) || (u1 <= 0.0 && u0 >= 0.0))
        {
            var a0 = Math.Abs(u0);
            var a1 = Math.Abs(u1);
            var maxA = Math.Max(a0, a1);
            if (maxA == 0.0)
            {
                return SafeMidpoint(v0, v1);
            }

            var r0 = a0 / maxA;
            var r1 = a1 / maxA;
            var denom = r0 + r1;
            var w0 = r1 / denom;
            var w1 = r0 / denom;
            return (w0 * v0) + (w1 * v1);
        }

        return Math.Abs(u0) <= Math.Abs(u1)
            ? v0 - (dvDu * u0)
            : v1 - (dvDu * u1);
    }

    private static bool LiangBarskyClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0.0)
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

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx >= 0)
        {
            if (pipeIdx == 0)
            {
                return false;
            }

            var tail = trimmed[(pipeIdx + 1)..].Trim();
            if (string.IsNullOrEmpty(tail) || tail.Contains('|'))
            {
                return false;
            }

            token = trimmed[..pipeIdx].Trim();
            return !string.IsNullOrEmpty(token);
        }

        token = trimmed;
        return true;
    }

    private static bool TryConvertExactIntegralDouble(double d, out int value)
    {
        value = 0;
        if (!double.IsFinite(d) || Math.Truncate(d) != d || d < int.MinValue || d > int.MaxValue)
        {
            return false;
        }

        value = (int)d;
        return true;
    }

    private static bool TryGetExplicitParameterValue(
        Operator @operator,
        string name,
        out object? value,
        out string lookupError)
    {
        value = null;
        lookupError = string.Empty;
        Parameter? matched = null;

        foreach (var parameter in @operator.Parameters)
        {
            if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (matched is not null)
                {
                    lookupError = $"Operator contains duplicate parameter '{name}'.";
                    return false;
                }

                matched = parameter;
            }
        }

        if (matched is null)
        {
            return false;
        }

        value = matched.Value;
        return true;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class CaliperToolImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [CaliperToolCore.DepthCv8U, CaliperToolCore.DepthCv16U, CaliperToolCore.DepthCv32F];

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
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isNative8BitGray = depth == CaliperToolCore.DepthCv8U && channels == 1;
                var conversionPolicy = (depth, channels) switch
                {
                    (CaliperToolCore.DepthCv8U, 1) =>
                        "Single-channel 8-bit grayscale runs natively in 1D caliper band projection and subpixel edge localization; visualization renders on CV_8UC3.",
                    (CaliperToolCore.DepthCv8U, _) =>
                        "BGR/BGRA converts to CV_8UC1 via BGR2GRAY/BGRA2GRAY without depth rescaling before 1D caliper band projection; visualization renders on CV_8UC3.",
                    (CaliperToolCore.DepthCv16U, 1) =>
                        "CV_16UC1 maps via explicit affine range scaling into continuous double-precision [0, 255] intensity domain preserving 16-bit sub-LSB continuity; visualization renders on CV_8UC3.",
                    (CaliperToolCore.DepthCv16U, _) =>
                        "BGR/BGRA converts at native 16-bit depth to CV_16UC1, then maps via explicit affine range scaling into continuous double-precision [0, 255] intensity domain; visualization renders on CV_8UC3.",
                    (CaliperToolCore.DepthCv32F, 1) =>
                        "Finite CV_32FC1 maps via explicit affine range scaling (with subnormal-safe ratio fallback) into continuous double-precision [0, 255] intensity domain; visualization renders on CV_8UC3.",
                    _ =>
                        "BGR/BGRA converts at native 32-bit float depth to finite CV_32FC1, then maps via explicit affine range scaling into continuous double-precision [0, 255] intensity domain; visualization renders on CV_8UC3."
                };

                var dynamicRangePolicy = depth == CaliperToolCore.DepthCv8U
                    ? "Native 0..255 grayscale contrast domain for EdgeThreshold (1..255) across Steger 1D Gaussian-derivative and legacy gradient estimators."
                    : "Continuous 0..255 double-precision contrast domain preserving native 16U/32F sub-LSB continuity without 8-bit integer truncation prior to caliper profile sampling.";

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across single_edge and edge_pairs 1D caliper measurement modes.",
                    ImageContractAdmission.Allowed,
                    isNative8BitGray
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    conversionPolicy,
                    "Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] Liang-Barsky viewport-clipped overlays; scalar and point outputs emit finite pixel-domain double measurements.",
                    dynamicRangePolicy,
                    depth == CaliperToolCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == CaliperToolCore.DepthCv32F
                        ? CaliperToolCore.FailureCodeNonFiniteInput
                        : CaliperToolCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; CaliperTool requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                CaliperToolCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    channels == 2
                        ? "Unsupported 2-channel image layout; CaliperTool requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA."
                        : "Signed integer and 64-bit floating-point bit depths are not admitted; CaliperTool supports CV_8U, CV_16U, and finite CV_32F.",
                    channels == 2
                        ? CaliperToolCore.FailureCodeChannelsUnsupported
                        : CaliperToolCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [CaliperToolCore.DepthCv8U, CaliperToolCore.DepthCv32F, "CV_64F"],
            "Exact support is declared for CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "C3/C4 convert at source bit depth via BGR2GRAY/BGRA2GRAY; CV_16U and finite CV_32F map via explicit affine range scaling to continuous CV_64F [0, 255] intensity precision without 8-bit byte truncation.",
            "Output Image is always a CV_8UC3 visualization canvas generated via EnsureBgr8VisualizationCanvas; numeric outputs emit finite pixel-domain measurements.",
            "EdgeThreshold operates in the 0..255 continuous grayscale contrast domain across both Steger 1D Gaussian-derivative and legacy gradient modes.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            CaliperToolCore.FailureCodeDepthUnsupported,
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
            "No output; rejected before caliper profile sampling.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
