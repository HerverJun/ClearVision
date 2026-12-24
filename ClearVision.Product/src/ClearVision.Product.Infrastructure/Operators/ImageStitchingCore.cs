// ImageStitchingCore.cs
// 图像拼接算子纯托管参数严格解析、条件参数物理隔离、单应矩阵退化与画布包围盒推导、手动拼接布局、多频段金字塔层数规划与双端口图像契约（零 OpenCV 原生依赖）
// 作者：蘅芜君

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageStitchingMethod
{
    FeatureBased = 0,
    Manual = 1
}

internal enum ImageStitchingBlendMode
{
    Linear = 0,
    MultiBand = 1
}

internal enum ImageStitchingDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2
}

internal readonly record struct ImageStitchingPoint2d(double X, double Y);

internal readonly record struct ImageStitchingParameters(
    ImageStitchingMethod Method,
    string CanonicalMethod,
    double OverlapPercent,
    ImageStitchingBlendMode BlendMode,
    string CanonicalBlendMode);

internal readonly record struct ImageStitchingCanvasPlan(
    bool IsValid,
    int CanvasWidth,
    int CanvasHeight,
    double OffsetX,
    double OffsetY,
    double MinX,
    double MinY,
    double MaxX,
    double MaxY,
    double AreaExpansionRatio,
    string FailureReason);

internal readonly record struct ImageStitchingManualLayout(
    bool IsValid,
    int OverlapWidth,
    int CanvasWidth,
    int CanvasHeight,
    int Image2StartX,
    double OverlapRatio,
    string FailureReason);

internal readonly record struct ImageStitchingBlendPlan(
    int PyramidLevels,
    int LinearTransitionWidth,
    bool IsValid,
    string FailureReason);

internal static class ImageStitchingCore
{
    public const string DefaultMethod = "FeatureBased";
    public const string DefaultBlendMode = "Linear";
    public const double DefaultOverlapPercent = 20.0;
    public const double MinOverlapPercent = 0.0;
    public const double MaxOverlapPercent = 90.0;

    public const string LinearBlendImplementation = "FeatherDistanceBlend";
    public const string MultiBandBlendImplementation = "LaplacianPyramidMultiBand";

    public const string OverlapPercentRuleReasonCode = "IMAGE_STITCHING_OVERLAP_ONLY_IN_MANUAL";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const int MaxAbsoluteCanvasDimension = 8192;
    public const int CanvasDimensionMultiplierLimit = 3;
    public const double MaxCanvasTotalPixels = 64_000_000.0;
    public const double MaxAreaExpansionRatio = 12.0;

    public const int MaxPyramidLevels = 5;
    public const int MinPyramidDimension = 32;

    public const int MinRansacInlierCount = 8;
    public const double MinRansacInlierRatio = 0.25;

    private const double HomographyScaleEpsilon = 1e-9;
    private const double HomographyDenominatorEpsilon = 1e-4;
    private const double JacobianDeterminantEpsilon = 1e-4;
    private const double ConvexCrossEpsilon = 1e-3;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out ImageStitchingParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        if (!TryReadMethod(@operator, out var method, out var canonicalMethod, out error))
        {
            return false;
        }

        if (!TryReadBlendMode(@operator, out var blendMode, out var canonicalBlendMode, out error))
        {
            return false;
        }

        // 条件参数物理隔离：OverlapPercent 仅在 Method == Manual 时生效；FeatureBased 模式下忽略脏值并回退默认值。
        var overlapPercent = DefaultOverlapPercent;
        if (method == ImageStitchingMethod.Manual)
        {
            if (!TryReadStrictDoubleParam(
                    @operator,
                    "OverlapPercent",
                    DefaultOverlapPercent,
                    MinOverlapPercent,
                    MaxOverlapPercent,
                    "重叠百分比 OverlapPercent",
                    out overlapPercent,
                    out error))
            {
                return false;
            }
        }

        parameters = new ImageStitchingParameters(
            method,
            canonicalMethod,
            NormalizeZero(overlapPercent),
            blendMode,
            canonicalBlendMode);
        error = string.Empty;
        return true;
    }

    public static string ResolveBlendImplementation(ImageStitchingBlendMode blendMode) =>
        blendMode == ImageStitchingBlendMode.MultiBand
            ? MultiBandBlendImplementation
            : LinearBlendImplementation;

    public static string ResolveBlendImplementation(string? blendMode) =>
        TryParseBlendMode(blendMode, out var parsed, out _) && parsed == ImageStitchingBlendMode.MultiBand
            ? MultiBandBlendImplementation
            : LinearBlendImplementation;

    public static bool TryParseMethod(
        string? raw,
        out ImageStitchingMethod method,
        out string canonical)
    {
        method = ImageStitchingMethod.FeatureBased;
        canonical = string.Empty;

        if (!TryExtractToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("FeatureBased", StringComparison.OrdinalIgnoreCase))
        {
            method = ImageStitchingMethod.FeatureBased;
            canonical = "FeatureBased";
            return true;
        }

        if (token.Equals("Manual", StringComparison.OrdinalIgnoreCase))
        {
            method = ImageStitchingMethod.Manual;
            canonical = "Manual";
            return true;
        }

        return false;
    }

    public static bool TryParseBlendMode(
        string? raw,
        out ImageStitchingBlendMode blendMode,
        out string canonical)
    {
        blendMode = ImageStitchingBlendMode.Linear;
        canonical = string.Empty;

        if (!TryExtractToken(raw, out var token))
        {
            return false;
        }

        if (token.Equals("Linear", StringComparison.OrdinalIgnoreCase))
        {
            blendMode = ImageStitchingBlendMode.Linear;
            canonical = "Linear";
            return true;
        }

        if (token.Equals("MultiBand", StringComparison.OrdinalIgnoreCase))
        {
            blendMode = ImageStitchingBlendMode.MultiBand;
            canonical = "MultiBand";
            return true;
        }

        return false;
    }

    public static bool TryResolveInputEntries(
        IReadOnlyDictionary<string, object>? inputs,
        out string image1Key,
        out object? rawImage1,
        out string image2Key,
        out object? rawImage2,
        out string error)
    {
        image1Key = string.Empty;
        rawImage1 = null;
        image2Key = string.Empty;
        rawImage2 = null;

        if (inputs is null)
        {
            error = "Image1 and Image2 are required";
            return false;
        }

        if (HasDuplicatePortKey(inputs, "Image1", out error) ||
            HasDuplicatePortKey(inputs, "Image2", out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(inputs, "Image1", "Image1 and Image2 are required", out image1Key, out rawImage1, out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(inputs, "Image2", "Image1 and Image2 are required", out image2Key, out rawImage2, out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryValidateImageLayout(
        string depthName,
        int channels,
        string portName,
        out ImageStitchingDepth depth,
        out string failureCode,
        out string error)
    {
        depth = ImageStitchingDepth.Cv8U;

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: Port '{portName}' only supports 1, 3, or 4 channels, but received {channels} channels (Depth={depthName}).";
            return false;
        }

        switch (depthName)
        {
            case DepthCv8U:
                depth = ImageStitchingDepth.Cv8U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv16U:
                depth = ImageStitchingDepth.Cv16U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv32F:
                depth = ImageStitchingDepth.Cv32F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: Port '{portName}' only supports CV_8U, CV_16U, and CV_32F depths, but received '{depthName}'.";
                return false;
        }
    }

    public static bool EvaluateRansacInliers(
        int inlierCount,
        int totalMatches,
        out double inlierRatio,
        out string failureReason)
    {
        if (totalMatches <= 0)
        {
            inlierRatio = 0.0;
            failureReason = "RANSAC inlier gate rejected homography: total match count must be positive.";
            return false;
        }

        var clampedInliers = Math.Clamp(inlierCount, 0, totalMatches);
        inlierRatio = clampedInliers / (double)totalMatches;
        if (clampedInliers < MinRansacInlierCount)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"RANSAC inlier gate rejected homography: inlier count {clampedInliers} is below minimum {MinRansacInlierCount} (total matches: {totalMatches}).");
            return false;
        }

        if (inlierRatio < MinRansacInlierRatio)
        {
            failureReason = string.Create(
                CultureInfo.InvariantCulture,
                $"RANSAC inlier gate rejected homography: inlier ratio {inlierRatio:F3} ({clampedInliers}/{totalMatches}) is below minimum {MinRansacInlierRatio:F2}.");
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    public static bool TryNormalizeHomography(
        ReadOnlySpan<double> homography3x3,
        out double[] normalized)
    {
        normalized = Array.Empty<double>();
        if (homography3x3.Length != 9)
        {
            return false;
        }

        for (var i = 0; i < 9; i++)
        {
            if (!double.IsFinite(homography3x3[i]))
            {
                return false;
            }
        }

        var h22 = homography3x3[8];
        if (!double.IsFinite(h22) || Math.Abs(h22) < HomographyScaleEpsilon)
        {
            return false;
        }

        normalized = new double[9];
        for (var i = 0; i < 9; i++)
        {
            var value = homography3x3[i] / h22;
            if (!double.IsFinite(value))
            {
                normalized = Array.Empty<double>();
                return false;
            }

            normalized[i] = value;
        }

        normalized[8] = 1.0;
        return true;
    }

    public static ImageStitchingCanvasPlan PlanFeatureStitchCanvas(
        int width1,
        int height1,
        int width2,
        int height2,
        ReadOnlySpan<double> homography3x3,
        int maxAbsoluteDimension = MaxAbsoluteCanvasDimension,
        double maxTotalPixels = MaxCanvasTotalPixels,
        double maxAreaExpansionRatio = MaxAreaExpansionRatio)
    {
        if (width1 <= 0 || height1 <= 0 || width2 <= 0 || height2 <= 0)
        {
            return InvalidCanvas("Input image dimensions must be positive.");
        }

        if (!TryNormalizeHomography(homography3x3, out var h))
        {
            return InvalidCanvas("Homography matrix is non-finite or degenerate (|h22| too small).");
        }

        // 四角与中心齐次分母同号、局部雅可比保向非奇异校验（绕齐次分母 2x2 Schur 补）
        var samplePoints = new[]
        {
            new ImageStitchingPoint2d(0, 0),
            new ImageStitchingPoint2d(width2, 0),
            new ImageStitchingPoint2d(width2, height2),
            new ImageStitchingPoint2d(0, height2),
            new ImageStitchingPoint2d(width2 * 0.5, height2 * 0.5)
        };

        var warpedQuad = new ImageStitchingPoint2d[4];
        double? referenceSign = null;

        for (var i = 0; i < samplePoints.Length; i++)
        {
            var pt = samplePoints[i];
            var w = (h[6] * pt.X) + (h[7] * pt.Y) + h[8];
            if (!double.IsFinite(w) || Math.Abs(w) < HomographyDenominatorEpsilon)
            {
                return InvalidCanvas("Homography places vanishing line too close to Image2.");
            }

            var sign = w > 0.0 ? 1.0 : -1.0;
            if (referenceSign is null)
            {
                referenceSign = sign;
            }
            else if (referenceSign.Value != sign)
            {
                return InvalidCanvas("Homography flips homogeneous sign across Image2 (vanishing line intersection).");
            }

            var u = ((h[0] * pt.X) + (h[1] * pt.Y) + h[2]) / w;
            var v = ((h[3] * pt.X) + (h[4] * pt.Y) + h[5]) / w;
            if (!double.IsFinite(u) || !double.IsFinite(v))
            {
                return InvalidCanvas("Homography projected coordinate is non-finite.");
            }

            // 局部雅可比 J(x,y) = (1/w) * [[h0 - u*h6, h1 - u*h7], [h3 - v*h6, h4 - v*h7]]
            var j00 = h[0] - (u * h[6]);
            var j01 = h[1] - (u * h[7]);
            var j10 = h[3] - (v * h[6]);
            var j11 = h[4] - (v * h[7]);
            var localDet = ((j00 * j11) - (j01 * j10)) / (w * w);
            if (!double.IsFinite(localDet) || localDet <= JacobianDeterminantEpsilon)
            {
                return InvalidCanvas("Homography local Jacobian is singular or orientation-reversing.");
            }

            if (i < 4)
            {
                warpedQuad[i] = new ImageStitchingPoint2d(u, v);
            }
        }

        if (!IsStrictlyConvexQuad(warpedQuad))
        {
            return InvalidCanvas("Projected Image2 quadrilateral is non-convex or self-intersecting.");
        }

        var minX = Math.Min(0.0, Math.Min(Math.Min(warpedQuad[0].X, warpedQuad[1].X), Math.Min(warpedQuad[2].X, warpedQuad[3].X)));
        var minY = Math.Min(0.0, Math.Min(Math.Min(warpedQuad[0].Y, warpedQuad[1].Y), Math.Min(warpedQuad[2].Y, warpedQuad[3].Y)));
        var maxX = Math.Max(width1, Math.Max(Math.Max(warpedQuad[0].X, warpedQuad[1].X), Math.Max(warpedQuad[2].X, warpedQuad[3].X)));
        var maxY = Math.Max(height1, Math.Max(Math.Max(warpedQuad[0].Y, warpedQuad[1].Y), Math.Max(warpedQuad[2].Y, warpedQuad[3].Y)));

        minX = Math.Floor(minX);
        minY = Math.Floor(minY);
        maxX = Math.Ceiling(maxX);
        maxY = Math.Ceiling(maxY);

        var spanX = maxX - minX;
        var spanY = maxY - minY;
        if (!double.IsFinite(spanX) || !double.IsFinite(spanY) || spanX <= 0.0 || spanY <= 0.0)
        {
            return InvalidCanvas("Computed canvas span is invalid.");
        }

        var allowedWidth = Math.Min(maxAbsoluteDimension, Math.Max(4096, (width1 + width2) * CanvasDimensionMultiplierLimit));
        var allowedHeight = Math.Min(maxAbsoluteDimension, Math.Max(4096, (height1 + height2) * CanvasDimensionMultiplierLimit));
        if (spanX > allowedWidth || spanY > allowedHeight)
        {
            return InvalidCanvas($"Projected canvas dimensions ({spanX:F0}x{spanY:F0}) exceed safety limit ({allowedWidth}x{allowedHeight}).");
        }

        var canvasArea = spanX * spanY;
        if (!double.IsFinite(canvasArea) || canvasArea > maxTotalPixels)
        {
            return InvalidCanvas($"Projected canvas pixel count ({canvasArea:F0}) exceeds maximum budget ({maxTotalPixels:F0}).");
        }

        var inputAreaSum = ((double)width1 * height1) + ((double)width2 * height2);
        var expansionRatio = canvasArea / Math.Max(1.0, inputAreaSum);
        if (!double.IsFinite(expansionRatio) || expansionRatio > maxAreaExpansionRatio)
        {
            return InvalidCanvas($"Projected canvas area expansion ratio ({expansionRatio:F2}x) exceeds safety threshold ({maxAreaExpansionRatio:F2}x).");
        }

        var canvasWidth = Math.Max(1, (int)spanX);
        var canvasHeight = Math.Max(1, (int)spanY);

        return new ImageStitchingCanvasPlan(
            IsValid: true,
            CanvasWidth: canvasWidth,
            CanvasHeight: canvasHeight,
            OffsetX: NormalizeZero(-minX),
            OffsetY: NormalizeZero(-minY),
            MinX: NormalizeZero(minX),
            MinY: NormalizeZero(minY),
            MaxX: NormalizeZero(maxX),
            MaxY: NormalizeZero(maxY),
            AreaExpansionRatio: expansionRatio,
            FailureReason: string.Empty);
    }

    public static ImageStitchingManualLayout PlanManualHorizontalLayout(
        int width1,
        int height1,
        int width2,
        int height2,
        double overlapPercent,
        int maxAbsoluteDimension = MaxAbsoluteCanvasDimension,
        double maxTotalPixels = MaxCanvasTotalPixels)
    {
        if (width1 <= 0 || height1 <= 0 || width2 <= 0 || height2 <= 0)
        {
            return new ImageStitchingManualLayout(false, 0, 0, 0, 0, 0.0, "Input image dimensions must be positive.");
        }

        var clampedPercent = double.IsFinite(overlapPercent)
            ? Math.Clamp(overlapPercent, MinOverlapPercent, MaxOverlapPercent)
            : DefaultOverlapPercent;

        var minWidth = Math.Min(width1, width2);
        var rawOverlap = (int)Math.Round(minWidth * clampedPercent / 100.0, MidpointRounding.ToEven);
        var maxAllowedOverlap = Math.Max(0, minWidth - 1);
        var overlapWidth = Math.Clamp(rawOverlap, 0, maxAllowedOverlap);

        var canvasWidthLong = (long)width1 + width2 - overlapWidth;
        var canvasHeight = Math.Max(height1, height2);
        if (canvasWidthLong <= 0 || canvasWidthLong > maxAbsoluteDimension || canvasHeight > maxAbsoluteDimension)
        {
            return new ImageStitchingManualLayout(
                false,
                0,
                0,
                0,
                0,
                0.0,
                $"Manual canvas dimensions ({canvasWidthLong}x{canvasHeight}) exceed safety limit ({maxAbsoluteDimension}).");
        }

        var totalPixels = (double)canvasWidthLong * canvasHeight;
        if (!double.IsFinite(totalPixels) || totalPixels > maxTotalPixels)
        {
            return new ImageStitchingManualLayout(
                false,
                0,
                0,
                0,
                0,
                0.0,
                $"Manual canvas pixel count ({totalPixels:F0}) exceeds maximum budget ({maxTotalPixels:F0}).");
        }

        var canvasWidth = (int)canvasWidthLong;
        var image2StartX = width1 - overlapWidth;
        var overlapRatio = Math.Clamp(overlapWidth / (double)Math.Max(1, minWidth), 0.0, 1.0);

        return new ImageStitchingManualLayout(
            IsValid: true,
            OverlapWidth: overlapWidth,
            CanvasWidth: canvasWidth,
            CanvasHeight: canvasHeight,
            Image2StartX: image2StartX,
            OverlapRatio: overlapRatio,
            FailureReason: string.Empty);
    }

    public static int DeterminePyramidLevels(int canvasWidth, int canvasHeight, int overlapWidth = 0)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            return 1;
        }

        var minDimension = Math.Min(canvasWidth, canvasHeight);
        if (overlapWidth > 0)
        {
            minDimension = Math.Min(minDimension, Math.Max(1, overlapWidth * 2));
        }

        var levels = 1;
        while (levels < MaxPyramidLevels && minDimension >= MinPyramidDimension)
        {
            levels++;
            minDimension /= 2;
        }

        return levels;
    }

    public static ImageStitchingBlendPlan PlanBlend(
        int canvasWidth,
        int canvasHeight,
        int overlapWidth,
        ImageStitchingBlendMode blendMode)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            return new ImageStitchingBlendPlan(1, 0, false, "Canvas dimensions must be positive.");
        }

        var transitionWidth = Math.Max(0, Math.Min(overlapWidth, canvasWidth));
        var levels = blendMode == ImageStitchingBlendMode.MultiBand
            ? DeterminePyramidLevels(canvasWidth, canvasHeight, overlapWidth)
            : 1;

        return new ImageStitchingBlendPlan(levels, transitionWidth, true, string.Empty);
    }

    public static float ComputeLinearFeatherWeight(
        float firstDistance,
        float secondDistance,
        bool inFirst,
        bool inSecond)
    {
        if (inFirst && !inSecond)
        {
            return 1.0f;
        }

        if (!inFirst)
        {
            return 0.0f;
        }

        var w1 = float.IsFinite(firstDistance) && firstDistance > 0.0f ? firstDistance : 0.0f;
        var w2 = float.IsFinite(secondDistance) && secondDistance > 0.0f ? secondDistance : 0.0f;
        var sum = w1 + w2;
        if (sum <= 1e-6f)
        {
            return 0.5f;
        }

        return Math.Clamp(w1 / sum, 0.0f, 1.0f);
    }

    private static bool IsStrictlyConvexQuad(IReadOnlyList<ImageStitchingPoint2d> quad)
    {
        if (quad.Count != 4)
        {
            return false;
        }

        double? sign = null;
        for (var i = 0; i < 4; i++)
        {
            var a = quad[i];
            var b = quad[(i + 1) % 4];
            var c = quad[(i + 2) % 4];
            var abx = b.X - a.X;
            var aby = b.Y - a.Y;
            var bcx = c.X - b.X;
            var bcy = c.Y - b.Y;
            var cross = (abx * bcy) - (aby * bcx);
            if (!double.IsFinite(cross) || Math.Abs(cross) < ConvexCrossEpsilon)
            {
                return false;
            }

            var currentSign = cross > 0.0 ? 1.0 : -1.0;
            if (sign is null)
            {
                sign = currentSign;
            }
            else if (sign.Value != currentSign)
            {
                return false;
            }
        }

        return true;
    }

    private static ImageStitchingCanvasPlan InvalidCanvas(string reason) =>
        new(false, 0, 0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, reason);

    private static bool TryReadMethod(
        Operator @operator,
        out ImageStitchingMethod method,
        out string canonical,
        out string error)
    {
        method = ImageStitchingMethod.FeatureBased;
        canonical = DefaultMethod;

        if (!TryFindSingleParameter(@operator, "Method", out var hasParam, out var rawValue, out error))
        {
            return false;
        }

        if (!hasParam || IsNullPayload(rawValue))
        {
            error = string.Empty;
            return true;
        }

        var rawText = ExtractStringValue(rawValue);
        if (rawText is null || !TryParseMethod(rawText, out method, out canonical))
        {
            error = "Method must be FeatureBased or Manual";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadBlendMode(
        Operator @operator,
        out ImageStitchingBlendMode blendMode,
        out string canonical,
        out string error)
    {
        blendMode = ImageStitchingBlendMode.Linear;
        canonical = DefaultBlendMode;

        if (!TryFindSingleParameter(@operator, "BlendMode", out var hasParam, out var rawValue, out error))
        {
            return false;
        }

        if (!hasParam || IsNullPayload(rawValue))
        {
            error = string.Empty;
            return true;
        }

        var rawText = ExtractStringValue(rawValue);
        if (rawText is null || !TryParseBlendMode(rawText, out blendMode, out canonical))
        {
            error = "BlendMode must be Linear or MultiBand";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        double min,
        double max,
        string displayLabel,
        out double value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameter(@operator, paramName, out var hasParam, out var rawValue, out error))
        {
            return false;
        }

        if (!hasParam || IsNullPayload(rawValue))
        {
            error = string.Empty;
            return true;
        }

        if (!TryParseStrictFiniteDouble(rawValue, out var parsed) || parsed < min || parsed > max)
        {
            error = $"{displayLabel} must be a finite number in [{min.ToString("0.0", CultureInfo.InvariantCulture)}, {max.ToString("0.0", CultureInfo.InvariantCulture)}].";
            return false;
        }

        value = parsed;
        error = string.Empty;
        return true;
    }

    internal static bool TryParseStrictFiniteDouble(object? rawValue, out double result)
    {
        result = default;
        switch (rawValue)
        {
            case null:
            case bool:
                return false;

            case double d when double.IsFinite(d):
                result = d;
                return true;

            case float f when float.IsFinite(f):
                result = f;
                return true;

            case decimal dec:
                result = (double)dec;
                return double.IsFinite(result);

            case sbyte sb:
                result = sb;
                return true;

            case byte b:
                result = b;
                return true;

            case short s:
                result = s;
                return true;

            case ushort us:
                result = us;
                return true;

            case int i:
                result = i;
                return true;

            case uint ui:
                result = ui;
                return true;

            case long l:
                result = l;
                return true;

            case ulong ul:
                result = ul;
                return true;

            case string str:
                return TryParseStrictDoubleString(str, out result);

            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.Number => je.TryGetDouble(out var jd) && double.IsFinite(jd) && AssignDouble(jd, out result),
                    JsonValueKind.String => TryParseStrictDoubleString(je.GetString(), out result),
                    _ => false
                };

            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleString(string? rawString, out double result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(rawString))
        {
            return false;
        }

        // NumberStyles.Float 不包含 AllowThousands，严格拦截千分位与逗号小数区域污染
        return double.TryParse(rawString.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
               double.IsFinite(result);
    }

    private static bool TryExtractToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIndex = trimmed.IndexOf('|');
        if (pipeIndex < 0)
        {
            token = trimmed;
            return true;
        }

        if (trimmed.IndexOf('|', pipeIndex + 1) >= 0)
        {
            return false;
        }

        var left = trimmed[..pipeIndex].Trim();
        var right = trimmed[(pipeIndex + 1)..].Trim();
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
        {
            return false;
        }

        token = left;
        return true;
    }

    private static string? ExtractStringValue(object? raw) =>
        raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

    private static bool HasDuplicatePortKey(
        IReadOnlyDictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        string? firstKey = null;
        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (firstKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{firstKey}' 与 '{kvp.Key}'）。";
                return true;
            }

            firstKey = kvp.Key;
        }

        error = string.Empty;
        return false;
    }

    private static bool TryGetRequiredInputEntry(
        IReadOnlyDictionary<string, object> inputs,
        string canonicalPortName,
        string missingErrorMessage,
        out string matchedKey,
        out object? rawValue,
        out string error)
    {
        matchedKey = string.Empty;
        rawValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsNullPayload(kvp.Value))
            {
                error = missingErrorMessage;
                return false;
            }

            matchedKey = kvp.Key;
            rawValue = kvp.Value;
            error = string.Empty;
            return true;
        }

        error = missingErrorMessage;
        return false;
    }

    private static bool TryFindSingleParameter(
        Operator @operator,
        string paramName,
        out bool found,
        out object? rawValue,
        out string error)
    {
        found = false;
        rawValue = null;
        string? matchedName = null;

        foreach (var param in @operator.Parameters)
        {
            if (!string.Equals(param.Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedName is not null)
            {
                error = $"算子参数列表中存在大小写重复冲突的参数名 '{paramName}'（'{matchedName}' 与 '{param.Name}'）。";
                return false;
            }

            matchedName = param.Name;
            found = true;
            rawValue = param.Value;
        }

        error = string.Empty;
        return true;
    }

    private static bool AssignDouble(double source, out double target)
    {
        target = source;
        return true;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class ImageStitchingImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllStandardDepths =
        ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];

    private static readonly string[] AllowedDepths =
        ["CV_8U", "CV_16U", "CV_32F"];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    private static readonly string[] DefaultPorts = ["Image1", "Image2"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        _ = operatorType;
        _ = lifecycle;

        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var contracts = new List<ImageInputContract>(ports.Count);

        foreach (var port in ports)
        {
            var isReferencePort = string.Equals(port, "Image1", StringComparison.Ordinal);
            var variants = BuildExactVariantsForPort(isReferencePort);

            contracts.Add(new ImageInputContract(
                port,
                AllowedDepths,
                [1, 3, 4],
                AllowedDepths,
                isReferencePort
                    ? "Verified reference-frame stitching support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Image1."
                    : "Verified secondary-frame stitching support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels matching Image1 depth.",
                "Dual single-channel inputs preserve 1-channel output; 4-channel BGRA or mixed C1/C3/C4 pairs align explicitly to 3-channel BGR; feature extraction quantizes 16U/32F luminance to 8UC1 only for ORB descriptors while warping and blending preserve matching bit depth.",
                "Output Image preserves matching input bit depth (CV_8U/CV_16U/CV_32F) with 1 channel for C1+C1 or 3 channels for all other supported channel combinations.",
                "Unsigned saturation on CV_8U/CV_16U and IEEE-754 finite floating-point blending with pre- and post-execution finite range gates on CV_32F.",
                variants,
                "RejectNaNAndInfinityForFloatingVariants",
                ImageStitchingCore.FailureCodeDepthUnsupported,
                OperatorImageContractResolver.ContractVersion));
        }

        return contracts;
    }

    private static IReadOnlyList<ImageContractVariant> BuildExactVariantsForPort(bool isReferencePort)
    {
        var variants = new List<ImageContractVariant>(28);

        // 1. Allowed: CV_8U, CV_16U, CV_32F × C1/C3/C4 = 9 variants
        foreach (var depth in AllowedDepths)
        {
            var isFloating = depth == ImageStitchingCore.DepthCv32F;
            var dynamicRangePolicy = DescribeDynamicRangePolicy(depth);

            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    isReferencePort
                        ? $"Reference input {depth}C{ch} defines stitching coordinate frame and bit depth."
                        : $"Secondary input {depth}C{ch} must match Image1 depth; warped and blended onto joint panorama canvas.",
                    ImageContractAdmission.Allowed,
                    ch == 4
                        ? ImageContractVerification.VerifiedConversion
                        : ImageContractVerification.VerifiedSupport,
                    ch == 4
                        ? "BGRA converts explicitly to 3-channel BGR before stitching (alpha channel dropped)."
                        : "Preserves 1-channel for C1+C1; mixed C1+C3/C4 normalizes C1 to 3-channel BGR; feature detection uses 8UC1 luminance copy only.",
                    $"Output preserves {depth} depth (1 channel for C1+C1, 3 channels BGR otherwise).",
                    dynamicRangePolicy,
                    isFloating
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloating
                        ? ImageStitchingCore.FailureCodeNonFiniteInput
                        : ImageStitchingCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
        }

        // 2. Rejected C2: all 7 standard depths × C2 = 7 variants
        foreach (var depth in AllStandardDepths)
        {
            variants.Add(CreateRejectedVariant(
                depth,
                2,
                $"Two-channel ({depth}C2) layout is unsupported for ImageStitching.",
                ImageStitchingCore.FailureCodeChannelsUnsupported));
        }

        // 3. Rejected unsupported depths: CV_8S, CV_16S, CV_32S, CV_64F × C1/C3/C4 = 12 variants
        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(CreateRejectedVariant(
                    depth,
                    ch,
                    $"Depth {depth}C{ch} is not supported by ImageStitching.",
                    ImageStitchingCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static string DescribeDynamicRangePolicy(string depth) =>
        depth switch
        {
            ImageStitchingCore.DepthCv8U => "8-bit unsigned [0, 255] domain with feather or multi-band blending and unsigned saturation.",
            ImageStitchingCore.DepthCv16U => "16-bit unsigned [0, 65535] domain with feather or multi-band blending and unsigned saturation.",
            ImageStitchingCore.DepthCv32F => "32-bit IEEE-754 finite floating-point domain with pre- and post-execution finite range gates.",
            _ => "Linear numeric domain."
        };

    private static ImageContractVariant CreateRejectedVariant(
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
            "No output; rejected before native feature matching or blending.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
