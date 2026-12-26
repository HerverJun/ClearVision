// SubpixelEdgeDetectionCore.cs
// 亚像素边缘检测算子纯托管核心：
// 1. 四引擎（Devernay / Steger / GradientInterp / GaussianFit）严格参数解析与条件参数物理隔离
// 2. 高位深（CV_8U / CV_16U / CV_32F）连续浮点强度域规划与非有限值前置拦截校验
// 3. 纯托管梯度候选点法向归一化、三点抛物线插值（GradientInterp）、对数高斯三点拟合（GaussianFit）与 Steger 海森/方向阶跃亚像素求解
// 4. Reference 非工业级计量披露元数据构造与 [-16384, 16384] Liang-Barsky 视口安全叠加裁剪规划
// 5. 28 变体精确图像输入契约提供器 SubpixelEdgeDetectionImageContractProvider（零 OpenCV 原生调用）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum SubpixelEdgeDetectionMethod
{
    Steger = 0,
    GradientInterp = 1,
    GaussianFit = 2,
    Devernay = 3
}

internal readonly record struct SubpixelEdgeDetectionSettings(
    SubpixelEdgeDetectionMethod Method,
    string CanonicalMethodName,
    double Sigma,
    double EffectiveLowThreshold,
    double EffectiveHighThreshold,
    double EffectiveEdgeThreshold);

internal readonly record struct SubpixelEdgeDetectionIntensityDomainPlan(
    bool IsConstant,
    double DomainMin,
    double DomainMax,
    double ScaleToContinuousByteDomain,
    double OffsetBeforeScale);

internal readonly record struct SubpixelEdgeDetectionCandidate(
    int X,
    int Y,
    double DxNorm,
    double DyNorm,
    double Strength);

internal readonly record struct SubpixelEdgeDetectionPointData(
    double X,
    double Y,
    double NormalX,
    double NormalY,
    double Strength);

internal readonly record struct SubpixelEdgeDetectionDisclosure(
    string CanonicalMethod,
    string AlgorithmClass,
    string MethodDisclosure,
    string CapabilityLevel,
    bool IndustrialGradeModel,
    bool NotIndustrialMetrologyModel,
    bool RequiresApplicationValidation,
    string[] Diagnostics);

internal readonly record struct SubpixelEdgeDetectionViewport(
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

internal readonly record struct SubpixelEdgeDetectionOverlayCircle(
    int CenterX,
    int CenterY,
    int Radius);

internal readonly record struct SubpixelEdgeDetectionOverlaySegment(
    int StartX,
    int StartY,
    int EndX,
    int EndY);

internal sealed record SubpixelEdgeDetectionOverlayPlan(
    int CanvasWidth,
    int CanvasHeight,
    SubpixelEdgeDetectionViewport SafeViewport,
    IReadOnlyList<SubpixelEdgeDetectionOverlayCircle> EdgeDots,
    IReadOnlyList<SubpixelEdgeDetectionOverlaySegment> NormalSegments,
    (int X, int Y) TitleAnchor,
    string TitleText);

internal static class SubpixelEdgeDetectionCore
{
    public const string DefaultMethodName = "GradientInterp";

    public const double DefaultLowThreshold = 50.0;
    public const double DefaultHighThreshold = 150.0;
    public const double MinHysteresisThreshold = 0.0;
    public const double MaxHysteresisThreshold = 255.0;

    public const double StegerFixedCannyLowThreshold = 50.0;
    public const double StegerFixedCannyHighThreshold = 150.0;

    public const double DefaultSigma = 1.0;
    public const double MinSigma = 0.1;
    public const double MaxSigma = 10.0;

    public const double DefaultEdgeThreshold = 10.0;
    public const double MinEdgeThreshold = 0.0;
    public const double MaxEdgeThreshold = 1000.0;

    public const double DefaultMaxOffset = 0.5;
    public const double NormalLineLengthPixels = 5.0;
    public const int SafeFixedPointDrawLimit = 16_384;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string EdgeThresholdRuleReasonCode = "SUBPIXEL_EDGE_THRESHOLD_ONLY_FOR_STEGER";
    public const string LowThresholdRuleReasonCode = "SUBPIXEL_LOW_THRESHOLD_IGNORED_IN_STEGER";
    public const string HighThresholdRuleReasonCode = "SUBPIXEL_HIGH_THRESHOLD_IGNORED_IN_STEGER";

    private const double CandidateGradientFloor = 1e-6;
    private const double LogAmplitudeFloor = 1e-9;
    private const double NumericalEpsilon = 1e-10;
    private const double MaxRawInterpolationOffset = 1.0;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out SubpixelEdgeDetectionSettings settings,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        settings = default;

        if (!TryReadStrictStringParam(@operator, "Method", DefaultMethodName, out var rawMethod, out var methodLookupError))
        {
            return Fail(
                string.IsNullOrEmpty(methodLookupError)
                    ? "Method must be one of: Steger, GradientInterp, GaussianFit, Devernay."
                    : methodLookupError,
                out error);
        }

        if (!TryParseMethod(rawMethod, out var method, out var canonicalMethodName))
        {
            return Fail("Method must be one of: Steger, GradientInterp, GaussianFit, Devernay.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "Sigma", DefaultSigma, out var sigma, out var sigmaLookupError))
        {
            return Fail(
                string.IsNullOrEmpty(sigmaLookupError)
                    ? $"Sigma must be a finite number between {MinSigma:0.0} and {MaxSigma:0.0}."
                    : sigmaLookupError,
                out error);
        }

        if (sigma < MinSigma || sigma > MaxSigma)
        {
            return Fail($"Sigma must be between {MinSigma:0.0} and {MaxSigma:0.0}.", out error);
        }

        // Steger 模式物理隔离：绝不读取 LowThreshold / HighThreshold，固定安全默认 Canny 候选门限 (50.0, 150.0)
        if (method == SubpixelEdgeDetectionMethod.Steger)
        {
            if (!TryReadStrictDoubleParam(@operator, "EdgeThreshold", DefaultEdgeThreshold, out var edgeThreshold, out var edgeLookupError))
            {
                return Fail(
                    string.IsNullOrEmpty(edgeLookupError)
                        ? $"EdgeThreshold must be a finite number between {MinEdgeThreshold:0} and {MaxEdgeThreshold:0}."
                        : edgeLookupError,
                    out error);
            }

            if (edgeThreshold < MinEdgeThreshold || edgeThreshold > MaxEdgeThreshold)
            {
                return Fail($"EdgeThreshold must be between {MinEdgeThreshold:0} and {MaxEdgeThreshold:0}.", out error);
            }

            settings = new SubpixelEdgeDetectionSettings(
                Method: method,
                CanonicalMethodName: canonicalMethodName,
                Sigma: NormalizeZero(sigma),
                EffectiveLowThreshold: StegerFixedCannyLowThreshold,
                EffectiveHighThreshold: StegerFixedCannyHighThreshold,
                EffectiveEdgeThreshold: NormalizeZero(edgeThreshold));
            error = string.Empty;
            return true;
        }

        // Devernay / GradientInterp / GaussianFit 物理隔离：绝不读取 EdgeThreshold
        if (!TryReadStrictDoubleParam(@operator, "LowThreshold", DefaultLowThreshold, out var lowThreshold, out var lowLookupError))
        {
            return Fail(
                string.IsNullOrEmpty(lowLookupError)
                    ? $"LowThreshold must be a finite number between {MinHysteresisThreshold:0} and {MaxHysteresisThreshold:0}."
                    : lowLookupError,
                out error);
        }

        if (lowThreshold < MinHysteresisThreshold || lowThreshold > MaxHysteresisThreshold)
        {
            return Fail($"LowThreshold must be between {MinHysteresisThreshold:0} and {MaxHysteresisThreshold:0}.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "HighThreshold", DefaultHighThreshold, out var highThreshold, out var highLookupError))
        {
            return Fail(
                string.IsNullOrEmpty(highLookupError)
                    ? $"HighThreshold must be a finite number between {MinHysteresisThreshold:0} and {MaxHysteresisThreshold:0}."
                    : highLookupError,
                out error);
        }

        if (highThreshold < MinHysteresisThreshold || highThreshold > MaxHysteresisThreshold)
        {
            return Fail($"HighThreshold must be between {MinHysteresisThreshold:0} and {MaxHysteresisThreshold:0}.", out error);
        }

        if (lowThreshold >= highThreshold)
        {
            return Fail("LowThreshold must be smaller than HighThreshold.", out error);
        }

        settings = new SubpixelEdgeDetectionSettings(
            Method: method,
            CanonicalMethodName: canonicalMethodName,
            Sigma: NormalizeZero(sigma),
            EffectiveLowThreshold: NormalizeZero(lowThreshold),
            EffectiveHighThreshold: NormalizeZero(highThreshold),
            EffectiveEdgeThreshold: DefaultEdgeThreshold);
        error = string.Empty;
        return true;
    }

    public static bool TryParseMethod(
        string? raw,
        out SubpixelEdgeDetectionMethod method,
        out string canonicalName)
    {
        method = default;
        canonicalName = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        string token;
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
        }
        else
        {
            token = trimmed;
        }

        if (token.Equals("Steger", StringComparison.OrdinalIgnoreCase))
        {
            method = SubpixelEdgeDetectionMethod.Steger;
            canonicalName = "Steger";
            return true;
        }

        if (token.Equals("GradientInterp", StringComparison.OrdinalIgnoreCase))
        {
            method = SubpixelEdgeDetectionMethod.GradientInterp;
            canonicalName = "GradientInterp";
            return true;
        }

        if (token.Equals("GaussianFit", StringComparison.OrdinalIgnoreCase))
        {
            method = SubpixelEdgeDetectionMethod.GaussianFit;
            canonicalName = "GaussianFit";
            return true;
        }

        if (token.Equals("Devernay", StringComparison.OrdinalIgnoreCase))
        {
            method = SubpixelEdgeDetectionMethod.Devernay;
            canonicalName = "Devernay";
            return true;
        }

        return false;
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
            error = $"{FailureCodeChannelsUnsupported}: SubpixelEdgeDetection supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: SubpixelEdgeDetection supports CV_8U, CV_16U, and CV_32F inputs, but received '{depthName ?? "Unknown"}'.";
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
        out SubpixelEdgeDetectionIntensityDomainPlan plan,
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

        if (maxValue == minValue)
        {
            plan = new SubpixelEdgeDetectionIntensityDomainPlan(
                IsConstant: true,
                DomainMin: minValue,
                DomainMax: maxValue,
                ScaleToContinuousByteDomain: 0.0,
                OffsetBeforeScale: 0.0);
            error = string.Empty;
            return true;
        }

        double scale;
        double offset = 0.0;

        if (depthName == DepthCv8U)
        {
            scale = 1.0;
        }
        else if (depthName == DepthCv16U)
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
            if (minValue >= -1e-6 && maxValue <= 1.0 + 1e-6)
            {
                scale = 255.0;
            }
            else if (minValue >= -1e-4 && maxValue <= 255.0 + 1e-3)
            {
                scale = 1.0;
            }
            else if (minValue >= -1e-2 && maxValue <= ushort.MaxValue + 1e-1)
            {
                scale = 255.0 / ushort.MaxValue;
            }
            else
            {
                var span = maxValue - minValue;
                if (!double.IsFinite(span) || span <= 0.0)
                {
                    return Fail(
                        $"{FailureCodeNonFiniteInput}: Floating-point dynamic range span overflowed.",
                        out error);
                }

                offset = minValue;
                scale = 255.0 / span;
                if (!double.IsFinite(scale) || scale <= 0.0)
                {
                    return Fail(
                        $"{FailureCodeNonFiniteInput}: Floating-point scaling factor is non-finite.",
                        out error);
                }
            }
        }
        else
        {
            return Fail($"{FailureCodeDepthUnsupported}: Unsupported image bit depth '{depthName}'.", out error);
        }

        plan = new SubpixelEdgeDetectionIntensityDomainPlan(
            IsConstant: false,
            DomainMin: minValue,
            DomainMax: maxValue,
            ScaleToContinuousByteDomain: scale,
            OffsetBeforeScale: offset);
        error = string.Empty;
        return true;
    }

    public static int ComputeTraditionalBlurKernelSize(double sigma)
    {
        var effectiveSigma = Math.Clamp(double.IsFinite(sigma) ? sigma : DefaultSigma, MinSigma, MaxSigma);
        return Math.Max(3, ((int)(effectiveSigma * 6.0)) | 1);
    }

    public static int ComputeStegerCannyBlurKernelSize(double sigma)
    {
        var effectiveSigma = Math.Clamp(double.IsFinite(sigma) ? sigma : DefaultSigma, MinSigma, MaxSigma);
        return Math.Max(3, ((int)Math.Ceiling(effectiveSigma * 6.0)) | 1);
    }

    public static int GetStegerKernelRadius(double sigma)
    {
        var effectiveSigma = Math.Clamp(double.IsFinite(sigma) ? sigma : DefaultSigma, MinSigma, MaxSigma);
        return Math.Max(1, (int)Math.Ceiling(effectiveSigma * 3.0));
    }

    public static (double[] SmoothingKernel, double[] FirstDerivativeKernel, double[] SecondDerivativeKernel, int Radius)
        CreateStegerGaussianKernels(double sigma)
    {
        var effectiveSigma = Math.Clamp(double.IsFinite(sigma) ? sigma : DefaultSigma, MinSigma, MaxSigma);
        var radius = GetStegerKernelRadius(effectiveSigma);
        var length = (radius * 2) + 1;
        var sigma2 = effectiveSigma * effectiveSigma;
        var sigma4 = sigma2 * sigma2;

        var gaussian = new double[length];
        double sum = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            var val = Math.Exp(-(i * i) / (2.0 * sigma2));
            gaussian[i + radius] = val;
            sum += val;
        }

        for (var i = 0; i < length; i++)
        {
            gaussian[i] /= sum;
        }

        var firstDeriv = new double[length];
        var secondDeriv = new double[length];
        double firstMoment = 0.0;
        double secondSum = 0.0;
        for (var i = -radius; i <= radius; i++)
        {
            var g = gaussian[i + radius];
            var f = (i / sigma2) * g;
            firstDeriv[i + radius] = f;
            firstMoment += i * f;
            var s = (((i * i) - sigma2) / sigma4) * g;
            secondDeriv[i + radius] = s;
            secondSum += s;
        }

        // 一阶矩归一化：防止小 Sigma (0.1~0.45) 离散核指数塌缩，确保斜坡导数恒等于 1
        if (Math.Abs(firstMoment) > 1e-12)
        {
            for (var i = 0; i < length; i++)
            {
                firstDeriv[i] /= firstMoment;
            }
        }
        else if (length >= 3)
        {
            firstDeriv[radius - 1] = -0.5;
            firstDeriv[radius] = 0.0;
            firstDeriv[radius + 1] = 0.5;
        }

        var secondMean = secondSum / length;
        double secondMoment = 0.0;
        for (var i = 0; i < length; i++)
        {
            secondDeriv[i] -= secondMean;
            var d = i - radius;
            secondMoment += 0.5 * d * d * secondDeriv[i];
        }

        if (Math.Abs(secondMoment) > 1e-12)
        {
            for (var i = 0; i < length; i++)
            {
                secondDeriv[i] /= secondMoment;
            }
        }
        else if (length >= 3)
        {
            secondDeriv[radius - 1] = 1.0;
            secondDeriv[radius] = -2.0;
            secondDeriv[radius + 1] = 1.0;
        }

        return (gaussian, firstDeriv, secondDeriv, radius);
    }

    public static bool TryCreateTraditionalCandidate(
        int x,
        int y,
        int width,
        int height,
        double dx,
        double dy,
        out SubpixelEdgeDetectionCandidate candidate)
    {
        candidate = default;
        if (x <= 0 || x >= width - 1 || y <= 0 || y >= height - 1)
        {
            return false;
        }

        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return false;
        }

        var gradMag = SafeHypot(dx, dy);
        if (!double.IsFinite(gradMag) || gradMag < CandidateGradientFloor)
        {
            return false;
        }

        candidate = new SubpixelEdgeDetectionCandidate(
            X: x,
            Y: y,
            DxNorm: dx / gradMag,
            DyNorm: dy / gradMag,
            Strength: gradMag);
        return true;
    }

    public static List<SubpixelEdgeDetectionCandidate> BuildUniqueCandidatesFromPlanes(
        IReadOnlyList<IReadOnlyList<(int X, int Y)>> contours,
        int width,
        int height,
        ReadOnlySpan<double> sobelX,
        ReadOnlySpan<double> sobelY)
    {
        ArgumentNullException.ThrowIfNull(contours);
        var candidates = new List<SubpixelEdgeDetectionCandidate>();
        if (width < 3 || height < 3)
        {
            return candidates;
        }

        var pixelCount = checked(width * height);
        if (sobelX.Length < pixelCount)
        {
            throw new ArgumentException("sobelX buffer length is smaller than width * height.", nameof(sobelX));
        }

        if (sobelY.Length < pixelCount)
        {
            throw new ArgumentException("sobelY buffer length is smaller than width * height.", nameof(sobelY));
        }

        var visited = new HashSet<(int X, int Y)>();
        for (var c = 0; c < contours.Count; c++)
        {
            var contour = contours[c];
            if (contour is null)
            {
                continue;
            }

            for (var i = 0; i < contour.Count; i++)
            {
                var (x, y) = contour[i];
                if (x <= 0 || x >= width - 1 || y <= 0 || y >= height - 1 || !visited.Add((x, y)))
                {
                    continue;
                }

                var idx = (y * width) + x;
                if (TryCreateTraditionalCandidate(x, y, width, height, sobelX[idx], sobelY[idx], out var candidate))
                {
                    candidates.Add(candidate);
                }
            }
        }

        return candidates;
    }

    public static bool TryComputeParabolicOffset(
        double mMinus,
        double mCenter,
        double mPlus,
        out double clampedOffset,
        double maxOffset = DefaultMaxOffset)
    {
        clampedOffset = 0.0;
        if (!double.IsFinite(mMinus) ||
            !double.IsFinite(mCenter) ||
            !double.IsFinite(mPlus) ||
            mCenter <= CandidateGradientFloor)
        {
            return false;
        }

        var effectiveMaxOffset = double.IsFinite(maxOffset) && maxOffset > 0.0
            ? Math.Min(maxOffset, DefaultMaxOffset)
            : DefaultMaxOffset;

        if (mCenter < mMinus || mCenter < mPlus)
        {
            return false;
        }

        var rawOffset = 0.0;
        var denom = mMinus - (2.0 * mCenter) + mPlus;
        if (Math.Abs(denom) > NumericalEpsilon)
        {
            rawOffset = 0.5 * (mMinus - mPlus) / denom;
        }

        if (!double.IsFinite(rawOffset) || Math.Abs(rawOffset) > MaxRawInterpolationOffset)
        {
            return false;
        }

        clampedOffset = NormalizeZero(Math.Clamp(rawOffset, -effectiveMaxOffset, effectiveMaxOffset));
        return true;
    }

    public static bool TryComputeGaussianFitOffset(
        double mMinus,
        double mCenter,
        double mPlus,
        out double clampedOffset,
        double maxOffset = DefaultMaxOffset)
    {
        clampedOffset = 0.0;
        if (!double.IsFinite(mMinus) ||
            !double.IsFinite(mCenter) ||
            !double.IsFinite(mPlus) ||
            mCenter <= CandidateGradientFloor)
        {
            return false;
        }

        var effectiveMaxOffset = double.IsFinite(maxOffset) && maxOffset > 0.0
            ? Math.Min(maxOffset, DefaultMaxOffset)
            : DefaultMaxOffset;

        if (mCenter < mMinus || mCenter < mPlus)
        {
            return false;
        }

        var rawOffset = 0.0;
        var ln1 = Math.Log(Math.Max(mMinus, LogAmplitudeFloor));
        var ln2 = Math.Log(Math.Max(mCenter, LogAmplitudeFloor));
        var ln3 = Math.Log(Math.Max(mPlus, LogAmplitudeFloor));
        var lnDenom = ln1 - (2.0 * ln2) + ln3;
        if (Math.Abs(lnDenom) > NumericalEpsilon)
        {
            rawOffset = 0.5 * (ln1 - ln3) / lnDenom;
        }

        if (!double.IsFinite(rawOffset) || Math.Abs(rawOffset) > MaxRawInterpolationOffset)
        {
            return false;
        }

        clampedOffset = NormalizeZero(Math.Clamp(rawOffset, -effectiveMaxOffset, effectiveMaxOffset));
        return true;
    }

    public static List<SubpixelEdgeDetectionPointData> RefineTraditionalCandidates(
        IReadOnlyList<SubpixelEdgeDetectionCandidate> candidates,
        ReadOnlySpan<double> mMinusValues,
        ReadOnlySpan<double> mPlusValues,
        bool useGaussianFit,
        double maxOffset = DefaultMaxOffset)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (mMinusValues.Length < candidates.Count)
        {
            throw new ArgumentException("mMinusValues length is smaller than candidates.Count.", nameof(mMinusValues));
        }

        if (mPlusValues.Length < candidates.Count)
        {
            throw new ArgumentException("mPlusValues length is smaller than candidates.Count.", nameof(mPlusValues));
        }

        var refined = new List<SubpixelEdgeDetectionPointData>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var ok = useGaussianFit
                ? TryComputeGaussianFitOffset(mMinusValues[i], candidate.Strength, mPlusValues[i], out var offset, maxOffset)
                : TryComputeParabolicOffset(mMinusValues[i], candidate.Strength, mPlusValues[i], out offset, maxOffset);

            if (!ok)
            {
                continue;
            }

            var subX = candidate.X + (offset * candidate.DxNorm);
            var subY = candidate.Y + (offset * candidate.DyNorm);
            if (!double.IsFinite(subX) || !double.IsFinite(subY))
            {
                continue;
            }

            refined.Add(new SubpixelEdgeDetectionPointData(
                X: subX,
                Y: subY,
                NormalX: candidate.DxNorm,
                NormalY: candidate.DyNorm,
                Strength: candidate.Strength));
        }

        return refined;
    }

    public static List<SubpixelEdgeDetectionPointData> EvaluateStegerCandidates(
        ReadOnlySpan<byte> candidateMask,
        int width,
        int height,
        int kernelRadius,
        ReadOnlySpan<double> dx,
        ReadOnlySpan<double> dy,
        ReadOnlySpan<double> dxx,
        ReadOnlySpan<double> dyy,
        ReadOnlySpan<double> dxy,
        double edgeThreshold,
        double maxOffset = DefaultMaxOffset,
        CancellationToken cancellationToken = default)
    {
        var result = new List<SubpixelEdgeDetectionPointData>();
        var margin = Math.Max(1, kernelRadius);
        if (width <= margin * 2 || height <= margin * 2)
        {
            return result;
        }

        var pixelCount = checked(width * height);
        if (candidateMask.Length < pixelCount ||
            dx.Length < pixelCount ||
            dy.Length < pixelCount ||
            dxx.Length < pixelCount ||
            dyy.Length < pixelCount ||
            dxy.Length < pixelCount)
        {
            throw new ArgumentException("Derivative or candidate buffer length is smaller than width * height.");
        }

        var effectiveMaxOffset = double.IsFinite(maxOffset) && maxOffset > 0.0
            ? Math.Min(maxOffset, DefaultMaxOffset)
            : DefaultMaxOffset;

        for (var y = margin; y < height - margin; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowOffset = y * width;

            for (var x = margin; x < width - margin; x++)
            {
                var idx = rowOffset + x;
                if (candidateMask[idx] == 0)
                {
                    continue;
                }

                if (x > 0 && x < width - 1 && y > 0 && y < height - 1 &&
                    TryComputeStegerDirectionalStepPoint(
                        x, y, width, height, dx, dy, edgeThreshold, effectiveMaxOffset, out var stepPoint))
                {
                    result.Add(stepPoint);
                    continue;
                }

                if (TryComputeStegerHessianPoint(
                        x, y, dx[idx], dy[idx], dxx[idx], dyy[idx], dxy[idx],
                        edgeThreshold, effectiveMaxOffset, out var hessianPoint))
                {
                    result.Add(hessianPoint);
                }
            }
        }

        return result;
    }

    public static bool TryComputeStegerHessianPoint(
        int x,
        int y,
        double gx,
        double gy,
        double gxx,
        double gyy,
        double gxy,
        double edgeThreshold,
        double maxOffset,
        out SubpixelEdgeDetectionPointData point)
    {
        point = default;
        if (!double.IsFinite(gx) ||
            !double.IsFinite(gy) ||
            !double.IsFinite(gxx) ||
            !double.IsFinite(gyy) ||
            !double.IsFinite(gxy))
        {
            return false;
        }

        var trace = gxx + gyy;
        var diff = gxx - gyy;
        var discriminant = (diff * diff) + (4.0 * gxy * gxy);
        if (!double.IsFinite(discriminant) || discriminant < 0.0)
        {
            return false;
        }

        var sqrtDisc = Math.Sqrt(discriminant);
        var lambda1 = 0.5 * (trace + sqrtDisc);
        var lambda2 = 0.5 * (trace - sqrtDisc);
        var lambda = Math.Abs(lambda1) >= Math.Abs(lambda2) ? lambda1 : lambda2;
        if (Math.Abs(lambda) < NumericalEpsilon)
        {
            return false;
        }

        if (!TryComputeStegerPrincipalNormal(gxx, gyy, gxy, lambda, out var nx, out var ny))
        {
            return false;
        }

        var projectedGradient = (gx * nx) + (gy * ny);
        if (projectedGradient < 0.0)
        {
            nx = -nx;
            ny = -ny;
            projectedGradient = -projectedGradient;
        }

        var t = -projectedGradient / lambda;
        if (!double.IsFinite(t) || Math.Abs(t) > maxOffset || projectedGradient < edgeThreshold)
        {
            return false;
        }

        point = new SubpixelEdgeDetectionPointData(
            X: x + (t * nx),
            Y: y + (t * ny),
            NormalX: nx,
            NormalY: ny,
            Strength: projectedGradient);
        return true;
    }

    public static SubpixelEdgeDetectionDisclosure BuildDisclosure(SubpixelEdgeDetectionMethod method) =>
        method switch
        {
            SubpixelEdgeDetectionMethod.Steger => new SubpixelEdgeDetectionDisclosure(
                CanonicalMethod: "Steger",
                AlgorithmClass: "HessianRidgeSubpixel",
                MethodDisclosure: "Steger Hessian-ridge detector",
                CapabilityLevel: "NonIndustrialReference",
                IndustrialGradeModel: false,
                NotIndustrialMetrologyModel: true,
                RequiresApplicationValidation: true,
                Diagnostics:
                [
                    "Steger mode follows a Hessian-ridge subpixel detector but is shipped as a non-industrial reference implementation.",
                    "It must not be presented as a replacement for a validated industrial subpixel metrology model without golden data, calibration, repeatability, and GR&R evidence."
                ]),
            SubpixelEdgeDetectionMethod.Devernay => new SubpixelEdgeDetectionDisclosure(
                CanonicalMethod: "Devernay",
                AlgorithmClass: "DevernayGaussianSubpixel",
                MethodDisclosure: "Devernay continuous Gaussian-derivative subpixel NMS with hysteresis chaining",
                CapabilityLevel: "NonIndustrialReference",
                IndustrialGradeModel: false,
                NotIndustrialMetrologyModel: true,
                RequiresApplicationValidation: true,
                Diagnostics:
                [
                    "Devernay mode computes separable continuous Gaussian first derivatives with axis-aligned 1D subpixel non-maxima suppression and hysteresis contour chaining.",
                    "Application-level calibration, repeatability, and GR&R verification are still required before metrology sign-off."
                ]),
            SubpixelEdgeDetectionMethod.GaussianFit => new SubpixelEdgeDetectionDisclosure(
                CanonicalMethod: "GaussianFit",
                AlgorithmClass: "GradientInterpolationRefinement",
                MethodDisclosure: "Gradient/interpolation refinement",
                CapabilityLevel: "NonIndustrialReference",
                IndustrialGradeModel: false,
                NotIndustrialMetrologyModel: true,
                RequiresApplicationValidation: true,
                Diagnostics:
                [
                    "GradientInterp/GaussianFit are lightweight gradient/interpolation refinements on top of binary edge candidates.",
                    "They are not Zernike moments and must not be presented as a replacement for a validated industrial subpixel metrology model."
                ]),
            _ => new SubpixelEdgeDetectionDisclosure(
                CanonicalMethod: "GradientInterp",
                AlgorithmClass: "GradientInterpolationRefinement",
                MethodDisclosure: "Gradient/interpolation refinement",
                CapabilityLevel: "NonIndustrialReference",
                IndustrialGradeModel: false,
                NotIndustrialMetrologyModel: true,
                RequiresApplicationValidation: true,
                Diagnostics:
                [
                    "GradientInterp/GaussianFit are lightweight gradient/interpolation refinements on top of binary edge candidates.",
                    "They are not Zernike moments and must not be presented as a replacement for a validated industrial subpixel metrology model."
                ])
        };

    public static Dictionary<string, object> BuildAdditionalOutputData(
        IReadOnlyList<SubpixelEdgeDetectionPointData> edgePoints,
        int contourCount,
        in SubpixelEdgeDetectionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(edgePoints);
        var disclosure = BuildDisclosure(settings.Method);
        var subpixelEdges = new List<Dictionary<string, object>>(edgePoints.Count);
        for (var i = 0; i < edgePoints.Count; i++)
        {
            var p = edgePoints[i];
            subpixelEdges.Add(new Dictionary<string, object>
            {
                { "X", p.X },
                { "Y", p.Y },
                { "NormalX", p.NormalX },
                { "NormalY", p.NormalY },
                { "Strength", p.Strength }
            });
        }

        return new Dictionary<string, object>
        {
            { "Edges", subpixelEdges },
            { "EdgeCount", edgePoints.Count },
            { "ContourCount", Math.Max(0, contourCount) },
            { "Method", settings.CanonicalMethodName },
            { "SigmaUsed", settings.Sigma },
            { "AlgorithmClass", disclosure.AlgorithmClass },
            { "MethodDisclosure", disclosure.MethodDisclosure },
            { "CapabilityLevel", disclosure.CapabilityLevel },
            { "IndustrialGradeModel", disclosure.IndustrialGradeModel },
            { "NotIndustrialMetrologyModel", disclosure.NotIndustrialMetrologyModel },
            { "RequiresApplicationValidation", disclosure.RequiresApplicationValidation },
            { "Diagnostics", disclosure.Diagnostics }
        };
    }

    public static SubpixelEdgeDetectionViewport ResolveSafeCanvasViewport(int canvasWidth, int canvasHeight)
    {
        var safeMaxX = Math.Min(Math.Max(0, canvasWidth - 1), SafeFixedPointDrawLimit);
        var safeMaxY = Math.Min(Math.Max(0, canvasHeight - 1), SafeFixedPointDrawLimit);
        return new SubpixelEdgeDetectionViewport(0.0, 0.0, safeMaxX, safeMaxY);
    }

    public static bool TryClipSegmentLiangBarsky(
        double x0,
        double y0,
        double x1,
        double y1,
        SubpixelEdgeDetectionViewport viewport,
        out SubpixelEdgeDetectionOverlaySegment clippedSegment)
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

        var cx0 = x0 + (t0 * dx);
        var cy0 = y0 + (t0 * dy);
        var cx1 = x0 + (t1 * dx);
        var cy1 = y0 + (t1 * dy);

        var intMinX = (int)Math.Ceiling(minX);
        var intMinY = (int)Math.Ceiling(minY);
        var intMaxX = (int)Math.Floor(maxX);
        var intMaxY = (int)Math.Floor(maxY);
        if (intMaxX < intMinX || intMaxY < intMinY)
        {
            return false;
        }

        clippedSegment = new SubpixelEdgeDetectionOverlaySegment(
            StartX: (int)Math.Clamp(Math.Round(cx0), intMinX, intMaxX),
            StartY: (int)Math.Clamp(Math.Round(cy0), intMinY, intMaxY),
            EndX: (int)Math.Clamp(Math.Round(cx1), intMinX, intMaxX),
            EndY: (int)Math.Clamp(Math.Round(cy1), intMinY, intMaxY));
        return true;
    }

    public static SubpixelEdgeDetectionOverlayPlan BuildOverlayPlan(
        int canvasWidth,
        int canvasHeight,
        IReadOnlyList<SubpixelEdgeDetectionPointData> edgePoints,
        string canonicalMethodName,
        double normalLineLength = NormalLineLengthPixels)
    {
        ArgumentNullException.ThrowIfNull(edgePoints);
        var methodTitle = string.IsNullOrWhiteSpace(canonicalMethodName)
            ? DefaultMethodName
            : canonicalMethodName.Trim();

        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            return new SubpixelEdgeDetectionOverlayPlan(
                CanvasWidth: Math.Max(0, canvasWidth),
                CanvasHeight: Math.Max(0, canvasHeight),
                SafeViewport: new SubpixelEdgeDetectionViewport(0.0, 0.0, 0.0, 0.0),
                EdgeDots: Array.Empty<SubpixelEdgeDetectionOverlayCircle>(),
                NormalSegments: Array.Empty<SubpixelEdgeDetectionOverlaySegment>(),
                TitleAnchor: (0, 0),
                TitleText: $"{methodTitle}: {edgePoints.Count} edges");
        }

        var viewport = ResolveSafeCanvasViewport(canvasWidth, canvasHeight);
        var effectiveLength = double.IsFinite(normalLineLength) && normalLineLength >= 0.0
            ? normalLineLength
            : NormalLineLengthPixels;

        var dots = new List<SubpixelEdgeDetectionOverlayCircle>(edgePoints.Count);
        var segments = new List<SubpixelEdgeDetectionOverlaySegment>(edgePoints.Count);

        var intMinX = (int)viewport.MinX;
        var intMinY = (int)viewport.MinY;
        var intMaxX = (int)viewport.MaxX;
        var intMaxY = (int)viewport.MaxY;

        for (var i = 0; i < edgePoints.Count; i++)
        {
            var pt = edgePoints[i];
            if (!double.IsFinite(pt.X) ||
                !double.IsFinite(pt.Y) ||
                !double.IsFinite(pt.NormalX) ||
                !double.IsFinite(pt.NormalY))
            {
                continue;
            }

            var roundedX = Math.Round(pt.X);
            var roundedY = Math.Round(pt.Y);
            if (roundedX >= intMinX && roundedX <= intMaxX &&
                roundedY >= intMinY && roundedY <= intMaxY)
            {
                dots.Add(new SubpixelEdgeDetectionOverlayCircle((int)roundedX, (int)roundedY, Radius: 1));
            }

            var endX = pt.X + (pt.NormalX * effectiveLength);
            var endY = pt.Y + (pt.NormalY * effectiveLength);
            if (TryClipSegmentLiangBarsky(roundedX, roundedY, endX, endY, viewport, out var segment))
            {
                segments.Add(segment);
            }
        }

        var anchorX = Math.Clamp(10, 0, intMaxX);
        var anchorY = Math.Clamp(30, 0, intMaxY);

        return new SubpixelEdgeDetectionOverlayPlan(
            CanvasWidth: canvasWidth,
            CanvasHeight: canvasHeight,
            SafeViewport: viewport,
            EdgeDots: dots,
            NormalSegments: segments,
            TitleAnchor: (anchorX, anchorY),
            TitleText: $"{methodTitle}: {edgePoints.Count} edges");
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

    public static bool TryConvertStrictDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (IsNullPayload(raw))
        {
            return false;
        }

        // 显式关闭 AllowThousands，拒绝 bool / 空串 / NaN / ±Infinity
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

    private static bool TryComputeStegerDirectionalStepPoint(
        int x,
        int y,
        int width,
        int height,
        ReadOnlySpan<double> dx,
        ReadOnlySpan<double> dy,
        double edgeThreshold,
        double maxOffset,
        out SubpixelEdgeDetectionPointData point)
    {
        point = default;
        var idx = (y * width) + x;
        var gx = dx[idx];
        var gy = dy[idx];
        var mag0 = SafeHypot(gx, gy);
        if (!double.IsFinite(mag0) || mag0 < edgeThreshold || mag0 < NumericalEpsilon)
        {
            return false;
        }

        var nx = gx / mag0;
        var ny = gy / mag0;
        var magMinus = SampleGradientMagnitudeBilinear(dx, dy, width, height, x - nx, y - ny);
        var magPlus = SampleGradientMagnitudeBilinear(dx, dy, width, height, x + nx, y + ny);
        if (mag0 < magMinus || mag0 < magPlus)
        {
            return false;
        }

        var denom = magMinus - (2.0 * mag0) + magPlus;
        var t = Math.Abs(denom) > NumericalEpsilon ? 0.5 * (magMinus - magPlus) / denom : 0.0;
        if (!double.IsFinite(t) || Math.Abs(t) > maxOffset)
        {
            return false;
        }

        point = new SubpixelEdgeDetectionPointData(
            X: x + (t * nx),
            Y: y + (t * ny),
            NormalX: nx,
            NormalY: ny,
            Strength: mag0);
        return true;
    }

    private static double SampleGradientMagnitudeBilinear(
        ReadOnlySpan<double> dx,
        ReadOnlySpan<double> dy,
        int width,
        int height,
        double sx,
        double sy)
    {
        var clampedX = Math.Clamp(sx, 0.0, width - 1.0);
        var clampedY = Math.Clamp(sy, 0.0, height - 1.0);
        var x0 = (int)Math.Floor(clampedX);
        var y0 = (int)Math.Floor(clampedY);
        var x1 = Math.Min(x0 + 1, width - 1);
        var y1 = Math.Min(y0 + 1, height - 1);
        var fx = clampedX - x0;
        var fy = clampedY - y0;

        var row0 = y0 * width;
        var row1 = y1 * width;
        var m00 = SafeHypot(dx[row0 + x0], dy[row0 + x0]);
        var m10 = SafeHypot(dx[row0 + x1], dy[row0 + x1]);
        var m01 = SafeHypot(dx[row1 + x0], dy[row1 + x0]);
        var m11 = SafeHypot(dx[row1 + x1], dy[row1 + x1]);

        var top = m00 + (fx * (m10 - m00));
        var bottom = m01 + (fx * (m11 - m01));
        return top + (fy * (bottom - top));
    }

    private static bool TryComputeStegerPrincipalNormal(
        double gxx,
        double gyy,
        double gxy,
        double lambda,
        out double nx,
        out double ny)
    {
        if (Math.Abs(gxy) > NumericalEpsilon)
        {
            nx = lambda - gyy;
            ny = gxy;
            if ((Math.Abs(nx) + Math.Abs(ny)) < NumericalEpsilon)
            {
                nx = gxy;
                ny = lambda - gxx;
            }
        }
        else if (Math.Abs(lambda - gxx) <= Math.Abs(lambda - gyy))
        {
            nx = 1.0;
            ny = 0.0;
        }
        else
        {
            nx = 0.0;
            ny = 1.0;
        }

        var norm = SafeHypot(nx, ny);
        if (!double.IsFinite(norm) || norm < NumericalEpsilon)
        {
            nx = 0.0;
            ny = 0.0;
            return false;
        }

        nx /= norm;
        ny /= norm;
        return true;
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

    private static double SafeHypot(double dx, double dy)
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

public sealed class SubpixelEdgeDetectionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [SubpixelEdgeDetectionCore.DepthCv8U, SubpixelEdgeDetectionCore.DepthCv16U, SubpixelEdgeDetectionCore.DepthCv32F];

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
                var isNative8BitGray = depth == SubpixelEdgeDetectionCore.DepthCv8U && channels == 1;
                var conversionPolicy = (depth, channels) switch
                {
                    (SubpixelEdgeDetectionCore.DepthCv8U, 1) =>
                        "Single-channel 8-bit grayscale runs natively in Canny candidate extraction and promotes to CV_64F for Gaussian/Sobel subpixel derivatives; visualization converts to CV_8UC3.",
                    (SubpixelEdgeDetectionCore.DepthCv8U, _) =>
                        "BGR/BGRA converts to CV_8UC1 via BGR2GRAY/BGRA2GRAY without depth rescaling, then promotes to CV_64F for Gaussian/Sobel subpixel derivatives; visualization renders on CV_8UC3.",
                    (SubpixelEdgeDetectionCore.DepthCv16U, 1) =>
                        "CV_16UC1 promotes directly to continuous CV_64F floating-point intensity domain for Gaussian/Sobel subpixel derivatives while Canny candidate masks use explicit affine range mapping to CV_8UC1; visualization renders on CV_8UC3.",
                    (SubpixelEdgeDetectionCore.DepthCv16U, _) =>
                        "BGR/BGRA converts at native 16-bit depth to CV_16UC1, promotes directly to continuous CV_64F for Gaussian/Sobel subpixel derivatives, and maps candidate masks affinely to CV_8UC1; visualization renders on CV_8UC3.",
                    (SubpixelEdgeDetectionCore.DepthCv32F, 1) =>
                        "Finite CV_32FC1 promotes directly to continuous CV_64F floating-point intensity domain for Gaussian/Sobel subpixel derivatives while Canny candidate masks use explicit affine range mapping to CV_8UC1; visualization renders on CV_8UC3.",
                    _ =>
                        "BGR/BGRA converts at native 32-bit float depth to finite CV_32FC1, promotes directly to continuous CV_64F for Gaussian/Sobel subpixel derivatives, and maps candidate masks affinely to CV_8UC1; visualization renders on CV_8UC3."
                };

                var dynamicRangePolicy = depth == SubpixelEdgeDetectionCore.DepthCv8U
                    ? "Native 0..255 grayscale intensity domain for Canny/Devernay hysteresis thresholds (LowThreshold/HighThreshold) and Steger response threshold (EdgeThreshold)."
                    : "Continuous 0..255 double-precision floating-point gradient domain preserving native 16U/32F sub-LSB continuity without 8-bit byte truncation in subpixel derivative refinement.";

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Admitted grayscale (C1), BGR (C3), or BGRA (C4) input across Devernay, Steger, GradientInterp, and GaussianFit reference subpixel engines.",
                    ImageContractAdmission.Allowed,
                    isNative8BitGray
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    conversionPolicy,
                    "Output Image port is always a 3-channel 8-bit BGR visualization canvas (CV_8UC3) with [-16384, 16384] viewport-clipped overlays; Edges port emits floating-point subpixel point dictionaries.",
                    dynamicRangePolicy,
                    depth == SubpixelEdgeDetectionCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == SubpixelEdgeDetectionCore.DepthCv32F
                        ? SubpixelEdgeDetectionCore.FailureCodeNonFiniteInput
                        : SubpixelEdgeDetectionCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; SubpixelEdgeDetection requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                SubpixelEdgeDetectionCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    channels == 2
                        ? "Unsupported 2-channel image layout; SubpixelEdgeDetection requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA."
                        : "Signed integer and 64-bit floating-point bit depths are not admitted; SubpixelEdgeDetection supports CV_8U, CV_16U, and finite CV_32F.",
                    channels == 2
                        ? SubpixelEdgeDetectionCore.FailureCodeChannelsUnsupported
                        : SubpixelEdgeDetectionCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [SubpixelEdgeDetectionCore.DepthCv8U, SubpixelEdgeDetectionCore.DepthCv32F, "CV_64F"],
            "Exact support is declared for CV_8U, CV_16U, and finite CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "C3/C4 convert at source bit depth via BGR2GRAY/BGRA2GRAY; subpixel Gaussian and Sobel derivatives evaluate in continuous CV_64F precision while Canny candidate masks on 16U/32F use explicit affine range mapping to CV_8UC1.",
            "Output Image is always a CV_8UC3 visualization canvas generated via EnsureBgr8VisualizationCanvas; Edges outputs floating-point subpixel coordinates and unit normals.",
            "Thresholds operate in the 0..255 continuous intensity domain (LowThreshold/HighThreshold for Devernay/GradientInterp/GaussianFit; EdgeThreshold in 0..1000 for Steger).",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            SubpixelEdgeDetectionCore.FailureCodeDepthUnsupported,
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
            "No output; rejected before subpixel edge extraction.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
