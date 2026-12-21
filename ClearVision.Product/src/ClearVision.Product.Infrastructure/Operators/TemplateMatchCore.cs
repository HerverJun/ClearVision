// TemplateMatchCore.cs
// 模板匹配算子纯托管核心逻辑与三端口 28 变体图像契约声明（零 OpenCvSharp 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum TemplateMatchMethodKind
{
    CCoeffNormed = 0,
    SqDiff = 1,
    SqDiffNormed = 2,
    CCorr = 3,
    CCorrNormed = 4,
    CCoeff = 5
}

public enum TemplateMatchDomainKind
{
    Gray = 0,
    Edge = 1,
    Gradient = 2,
    GradientVector = 3
}

public enum TemplateMatchOriginModeKind
{
    Center = 0,
    TopLeft = 1,
    Custom = 2
}

public readonly record struct TemplateMatchRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct TemplateMatchPoseOptions(
    bool Enabled,
    double AngleStart,
    double AngleExtent,
    double AngleStep,
    double ScaleMin,
    double ScaleMax,
    double ScaleStep,
    int PyramidLevels);

public sealed record TemplateMatchParameters(
    TemplateMatchMethodKind Method,
    string CanonicalMethodName,
    TemplateMatchDomainKind Domain,
    string CanonicalDomainName,
    double Threshold,
    int MaxMatches,
    bool UseRoi,
    int RoiX,
    int RoiY,
    int RoiWidth,
    int RoiHeight,
    TemplateMatchOriginModeKind OriginMode,
    string CanonicalOriginModeName,
    double OriginX,
    double OriginY,
    TemplateMatchPoseOptions PoseSearch);

public readonly record struct TemplateMatchSubpixelPeak(
    double OffsetX,
    double OffsetY,
    double Curvature,
    bool IsDegenerate);

public readonly record struct TemplateMatchNmsBox(
    int X,
    int Y,
    int Width,
    int Height,
    double Score,
    double NormalizedScore,
    double AngleDeg,
    double Scale);

public readonly record struct TemplateMatchLineSegment(int X1, int Y1, int X2, int Y2);

public static class TemplateMatchCore
{
    public const string ImageInputPort = "Image";
    public const string TemplateInputPort = "Template";
    public const string MaskInputPort = "Mask";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeMaskMethodUnsupported = "TEMPLATE_MATCH_MASK_METHOD_UNSUPPORTED";

    public const double DefaultThreshold = 0.8;
    public const double MinThreshold = 0.0;
    public const double MaxThreshold = 1.0;

    public const int DefaultMaxMatches = 1;
    public const int MinMaxMatches = 1;
    public const int MaxMaxMatches = 100;

    public const double DefaultAngleStart = 0.0;
    public const double MinAngleStart = -180.0;
    public const double MaxAngleStart = 180.0;

    public const double DefaultAngleExtent = 0.0;
    public const double MinAngleExtent = 0.0;
    public const double MaxAngleExtent = 360.0;

    public const double DefaultAngleStep = 1.0;
    public const double MinAngleStep = 0.1;
    public const double MaxAngleStep = 45.0;

    public const double DefaultScaleMin = 1.0;
    public const double DefaultScaleMax = 1.0;
    public const double MinScale = 0.2;
    public const double MaxScale = 3.0;

    public const double DefaultScaleStep = 0.05;
    public const double MinScaleStep = 0.01;
    public const double MaxScaleStep = 1.0;

    public const int DefaultPyramidLevels = 1;
    public const int MinPyramidLevels = 1;
    public const int MaxPyramidLevels = 4;

    public const double DefaultNmsIouThreshold = 0.35;
    public const double SubpixelOffsetClamp = 0.5;
    public const int LargeCanvasDrawThreshold = 16384;
    public const int LargeCanvasMaxEdge = 32768;
    public const int DiagonalBisectSpan = 8192;

    internal static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv32F];
    internal static readonly string[] RejectedDepths = [DepthCv8S, DepthCv16S, DepthCv32S, DepthCv64F];
    internal static readonly int[] AdmittedChannels = [1, 3, 4];
    internal static readonly int[] RejectedChannels = [2];
    internal static readonly string[] ImageInputPorts = [ImageInputPort, TemplateInputPort, MaskInputPort];

    private const double SubpixelEpsilon = 1e-9;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out bool hasMask,
        out string error)
    {
        hasMask = false;
        error = string.Empty;

        if (inputs is null)
        {
            error = "未提供输入图像。";
            return false;
        }

        // Validate no unknown ports are supplied.
        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(ImageInputPort, StringComparison.OrdinalIgnoreCase) &&
                !key.Equals(TemplateInputPort, StringComparison.OrdinalIgnoreCase) &&
                !key.Equals(MaskInputPort, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Unknown input port '{key}'. Allowed ports are: {ImageInputPort}, {TemplateInputPort}, {MaskInputPort}.";
                return false;
            }
        }

        if (!TryNormalizeSingleInputPort(inputs, ImageInputPort, out _, out error) ||
            !TryNormalizeSingleInputPort(inputs, TemplateInputPort, out _, out error) ||
            !TryNormalizeSingleInputPort(inputs, MaskInputPort, out hasMask, out error))
        {
            return false;
        }

        return true;
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out TemplateMatchParameters parameters,
        out string error)
    {
        parameters = null!;
        error = string.Empty;

        if (@operator is null)
        {
            error = "Operator instance cannot be null.";
            return false;
        }

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        // 1. Method (strict enum validation; accepts legacy alias NCC -> CCoeffNormed)
        if (!TryReadStringParam(@operator, "Method", "CCoeffNormed", out var rawMethod, out error) ||
            !TryParseMethod(rawMethod, out var methodKind, out var canonicalMethodName))
        {
            if (string.IsNullOrEmpty(error))
            {
                error = $"不支持的匹配方法: {rawMethod}";
            }
            return false;
        }

        // 2. Domain (strict enum validation; accepts legacy alias NGVC -> GradientVector)
        if (!TryReadStringParam(@operator, "Domain", "Gray", out var rawDomain, out error) ||
            !TryParseDomain(rawDomain, out var domainKind, out var canonicalDomainName))
        {
            if (string.IsNullOrEmpty(error))
            {
                error = $"Domain must be Gray, Edge, Gradient, or GradientVector (got '{rawDomain}').";
            }
            return false;
        }

        // 3. Threshold
        if (!TryReadStrictDoubleParam(@operator, "Threshold", DefaultThreshold, out var threshold, out error))
        {
            return false;
        }
        if (threshold < MinThreshold || threshold > MaxThreshold)
        {
            error = "阈值必须在 0-1 之间。";
            return false;
        }

        // 4. MaxMatches
        if (!TryReadStrictIntParam(@operator, "MaxMatches", DefaultMaxMatches, out var maxMatches, out error))
        {
            return false;
        }
        if (maxMatches < MinMaxMatches || maxMatches > MaxMaxMatches)
        {
            error = $"MaxMatches must be between {MinMaxMatches} and {MaxMaxMatches}.";
            return false;
        }

        // 5. UseRoi and physically isolated ROI parameters
        if (!TryReadStrictBoolParam(@operator, "UseRoi", false, out var useRoi, out error))
        {
            return false;
        }

        int roiX = 0, roiY = 0, roiWidth = 0, roiHeight = 0;
        if (useRoi)
        {
            if (!TryReadStrictIntParam(@operator, "RoiX", 0, out roiX, out error) ||
                !TryReadStrictIntParam(@operator, "RoiY", 0, out roiY, out error) ||
                !TryReadStrictIntParam(@operator, "RoiWidth", 0, out roiWidth, out error) ||
                !TryReadStrictIntParam(@operator, "RoiHeight", 0, out roiHeight, out error))
            {
                return false;
            }

            if (roiX < 0 || roiY < 0)
            {
                error = "RoiX and RoiY must be non-negative when UseRoi is enabled.";
                return false;
            }

            if (roiWidth <= 0 || roiHeight <= 0)
            {
                error = "RoiWidth and RoiHeight must be greater than 0 when UseRoi is enabled.";
                return false;
            }
        }

        // 6. OriginMode and physically isolated OriginX/OriginY parameters
        if (!TryReadStringParam(@operator, "OriginMode", "Center", out var rawOriginMode, out error) ||
            !TryParseOriginMode(rawOriginMode, out var originModeKind, out var canonicalOriginModeName))
        {
            if (string.IsNullOrEmpty(error))
            {
                error = $"OriginMode must be Center, TopLeft, or Custom (got '{rawOriginMode}').";
            }
            return false;
        }

        double originX = 0.0, originY = 0.0;
        if (originModeKind == TemplateMatchOriginModeKind.Custom)
        {
            if (!TryReadStrictDoubleParam(@operator, "OriginX", 0.0, out originX, out error) ||
                !TryReadStrictDoubleParam(@operator, "OriginY", 0.0, out originY, out error))
            {
                return false;
            }
        }

        // 7. EnablePoseSearch and physically isolated pose parameters
        if (!TryReadStrictBoolParam(@operator, "EnablePoseSearch", false, out var enablePoseSearch, out error))
        {
            return false;
        }

        var poseOptions = new TemplateMatchPoseOptions(
            Enabled: false,
            AngleStart: DefaultAngleStart,
            AngleExtent: DefaultAngleExtent,
            AngleStep: DefaultAngleStep,
            ScaleMin: DefaultScaleMin,
            ScaleMax: DefaultScaleMax,
            ScaleStep: DefaultScaleStep,
            PyramidLevels: DefaultPyramidLevels);

        if (enablePoseSearch)
        {
            if (!TryReadStrictDoubleParam(@operator, "AngleStart", DefaultAngleStart, out var angleStart, out error) ||
                !TryReadStrictDoubleParam(@operator, "AngleExtent", DefaultAngleExtent, out var angleExtent, out error) ||
                !TryReadStrictDoubleParam(@operator, "AngleStep", DefaultAngleStep, out var angleStep, out error) ||
                !TryReadStrictDoubleParam(@operator, "ScaleMin", DefaultScaleMin, out var scaleMin, out error) ||
                !TryReadStrictDoubleParam(@operator, "ScaleMax", DefaultScaleMax, out var scaleMax, out error) ||
                !TryReadStrictDoubleParam(@operator, "ScaleStep", DefaultScaleStep, out var scaleStep, out error) ||
                !TryReadStrictIntParam(@operator, "PyramidLevels", DefaultPyramidLevels, out var pyramidLevels, out error))
            {
                return false;
            }

            if (angleStart < MinAngleStart || angleStart > MaxAngleStart)
            {
                error = $"AngleStart must be between {MinAngleStart} and {MaxAngleStart}.";
                return false;
            }

            if (angleExtent < MinAngleExtent || angleExtent > MaxAngleExtent || angleStep < MinAngleStep || angleStep > MaxAngleStep)
            {
                error = "AngleExtent must be 0..360 and AngleStep must be 0.1..45.";
                return false;
            }

            if (scaleMin < MinScale || scaleMax > MaxScale || scaleMin > scaleMax || scaleStep < MinScaleStep || scaleStep > MaxScaleStep)
            {
                error = "ScaleMin/ScaleMax must be within [0.2, 3.0], ScaleMin <= ScaleMax, and ScaleStep must be 0.01..1.0.";
                return false;
            }

            if (pyramidLevels < MinPyramidLevels || pyramidLevels > MaxPyramidLevels)
            {
                error = $"PyramidLevels must be between {MinPyramidLevels} and {MaxPyramidLevels}.";
                return false;
            }

            poseOptions = new TemplateMatchPoseOptions(
                Enabled: true,
                AngleStart: angleStart,
                AngleExtent: angleExtent,
                AngleStep: angleStep,
                ScaleMin: scaleMin,
                ScaleMax: scaleMax,
                ScaleStep: scaleStep,
                PyramidLevels: pyramidLevels);
        }

        parameters = new TemplateMatchParameters(
            methodKind,
            canonicalMethodName,
            domainKind,
            canonicalDomainName,
            threshold,
            maxMatches,
            useRoi,
            roiX,
            roiY,
            roiWidth,
            roiHeight,
            originModeKind,
            canonicalOriginModeName,
            originX,
            originY,
            poseOptions);
        return true;
    }

    public static bool TryParseMethod(
        string? rawMethod,
        out TemplateMatchMethodKind kind,
        out string canonicalName)
    {
        switch ((rawMethod ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "ccoeffnormed":
            case "ncc":
                kind = TemplateMatchMethodKind.CCoeffNormed;
                canonicalName = "CCoeffNormed";
                return true;
            case "sqdiff":
                kind = TemplateMatchMethodKind.SqDiff;
                canonicalName = "SqDiff";
                return true;
            case "sqdiffnormed":
                kind = TemplateMatchMethodKind.SqDiffNormed;
                canonicalName = "SqDiffNormed";
                return true;
            case "ccorr":
                kind = TemplateMatchMethodKind.CCorr;
                canonicalName = "CCorr";
                return true;
            case "ccorrnormed":
                kind = TemplateMatchMethodKind.CCorrNormed;
                canonicalName = "CCorrNormed";
                return true;
            case "ccoeff":
                kind = TemplateMatchMethodKind.CCoeff;
                canonicalName = "CCoeff";
                return true;
            default:
                kind = default;
                canonicalName = string.Empty;
                return false;
        }
    }

    public static bool TryParseDomain(
        string? rawDomain,
        out TemplateMatchDomainKind kind,
        out string canonicalName)
    {
        switch ((rawDomain ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "gray":
                kind = TemplateMatchDomainKind.Gray;
                canonicalName = "Gray";
                return true;
            case "edge":
                kind = TemplateMatchDomainKind.Edge;
                canonicalName = "Edge";
                return true;
            case "gradient":
                kind = TemplateMatchDomainKind.Gradient;
                canonicalName = "Gradient";
                return true;
            case "gradientvector":
            case "ngvc":
                kind = TemplateMatchDomainKind.GradientVector;
                canonicalName = "GradientVector";
                return true;
            default:
                kind = default;
                canonicalName = string.Empty;
                return false;
        }
    }

    public static bool TryParseOriginMode(
        string? rawOriginMode,
        out TemplateMatchOriginModeKind kind,
        out string canonicalName)
    {
        switch ((rawOriginMode ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "center":
                kind = TemplateMatchOriginModeKind.Center;
                canonicalName = "Center";
                return true;
            case "topleft":
                kind = TemplateMatchOriginModeKind.TopLeft;
                canonicalName = "TopLeft";
                return true;
            case "custom":
                kind = TemplateMatchOriginModeKind.Custom;
                canonicalName = "Custom";
                return true;
            default:
                kind = default;
                canonicalName = string.Empty;
                return false;
        }
    }

    /// <summary>
    /// Checks whether OpenCV's native MatchTemplate supports a template-pixel mask for the given method.
    /// OpenCV natively supports masked matching only for SqDiff and CCorrNormed.
    /// </summary>
    public static bool IsOpenCvMaskedTemplateMethodSupported(TemplateMatchMethodKind method, out string error)
    {
        if (method is TemplateMatchMethodKind.SqDiff or TemplateMatchMethodKind.CCorrNormed)
        {
            error = string.Empty;
            return true;
        }

        error = $"{FailureCodeMaskMethodUnsupported}: OpenCV MatchTemplate with a template mask only supports SqDiff and CCorrNormed (got '{method}').";
        return false;
    }

    public static bool TryResolveSearchRoi(
        bool useRoi,
        int roiX,
        int roiY,
        int roiWidth,
        int roiHeight,
        int imageWidth,
        int imageHeight,
        out TemplateMatchRect resolvedRoi,
        out string error)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            resolvedRoi = default;
            error = "Input image dimensions must be positive.";
            return false;
        }

        if (!useRoi)
        {
            resolvedRoi = new TemplateMatchRect(0, 0, imageWidth, imageHeight);
            error = string.Empty;
            return true;
        }

        if (roiWidth <= 0 || roiHeight <= 0)
        {
            resolvedRoi = default;
            error = "RoiWidth and RoiHeight must be greater than 0 when UseRoi is enabled.";
            return false;
        }

        var left = Math.Max(0L, roiX);
        var top = Math.Max(0L, roiY);
        var right = Math.Min((long)imageWidth, (long)roiX + roiWidth);
        var bottom = Math.Min((long)imageHeight, (long)roiY + roiHeight);
        if (right <= left || bottom <= top)
        {
            resolvedRoi = default;
            error = $"Configured ROI ({roiX}, {roiY}, {roiWidth}x{roiHeight}) does not intersect image bounds ({imageWidth}x{imageHeight}).";
            return false;
        }

        resolvedRoi = new TemplateMatchRect((int)left, (int)top, (int)(right - left), (int)(bottom - top));
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Fits a 2D quadratic surface over a 3x3 neighborhood centered at (0,0) with Hessian
    /// determinant and negative-definiteness guards. Offsets are clamped strictly to [-0.5, 0.5].
    /// </summary>
    public static TemplateMatchSubpixelPeak EstimateSubpixelPeak3x3(
        double nw, double n, double ne,
        double w,  double c, double e,
        double sw, double s, double se)
    {
        if (!double.IsFinite(nw) || !double.IsFinite(n) || !double.IsFinite(ne) ||
            !double.IsFinite(w)  || !double.IsFinite(c) || !double.IsFinite(e)  ||
            !double.IsFinite(sw) || !double.IsFinite(s) || !double.IsFinite(se))
        {
            return new TemplateMatchSubpixelPeak(0.0, 0.0, 0.0, IsDegenerate: true);
        }

        var gx = 0.5 * (e - w);
        var gy = 0.5 * (s - n);
        var hxx = w - (2.0 * c) + e;
        var hyy = n - (2.0 * c) + s;
        var hxy = 0.25 * (se - sw - ne + nw);

        var curvatureX = Math.Max(0.0, -hxx);
        var curvatureY = Math.Max(0.0, -hyy);
        var curvature = 0.5 * (curvatureX + curvatureY);

        var det = (hxx * hyy) - (hxy * hxy);
        // Require a strict local maximum (negative-definite Hessian: hxx < 0 and det > 0).
        if (!double.IsFinite(det) || hxx >= -SubpixelEpsilon || hyy >= -SubpixelEpsilon || det <= SubpixelEpsilon)
        {
            return new TemplateMatchSubpixelPeak(0.0, 0.0, curvature, IsDegenerate: true);
        }

        var dx = -((hyy * gx) - (hxy * gy)) / det;
        var dy = -((-hxy * gx) + (hxx * gy)) / det;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return new TemplateMatchSubpixelPeak(0.0, 0.0, curvature, IsDegenerate: true);
        }

        return new TemplateMatchSubpixelPeak(
            Math.Clamp(dx, -SubpixelOffsetClamp, SubpixelOffsetClamp),
            Math.Clamp(dy, -SubpixelOffsetClamp, SubpixelOffsetClamp),
            curvature,
            IsDegenerate: false);
    }

    public static double CalculateIoU(TemplateMatchRect a, TemplateMatchRect b)
    {
        if (a.IsEmpty || b.IsEmpty)
        {
            return 0.0;
        }

        var interLeft = Math.Max((long)a.X, b.X);
        var interTop = Math.Max((long)a.Y, b.Y);
        var interRight = Math.Min((long)a.Right, b.Right);
        var interBottom = Math.Min((long)a.Bottom, b.Bottom);

        if (interRight <= interLeft || interBottom <= interTop)
        {
            return 0.0;
        }

        var intersectionArea = (double)(interRight - interLeft) * (interBottom - interTop);
        var areaA = (double)a.Width * a.Height;
        var areaB = (double)b.Width * b.Height;
        var unionArea = areaA + areaB - intersectionArea;
        if (!double.IsFinite(unionArea) || unionArea <= 0.0)
        {
            return 0.0;
        }

        return Math.Clamp(intersectionArea / unionArea, 0.0, 1.0);
    }

    public static List<T> SelectDeterministicNms<T>(
        IEnumerable<T> candidates,
        Func<T, TemplateMatchNmsBox> boxSelector,
        double iouThreshold,
        int maxMatches)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(boxSelector);

        if (maxMatches <= 0)
        {
            return [];
        }

        var ordered = candidates
            .Select(item => (Item: item, Box: boxSelector(item)))
            .OrderByDescending(static entry => entry.Box.Score)
            .ThenByDescending(static entry => entry.Box.NormalizedScore)
            .ThenBy(static entry => entry.Box.Y)
            .ThenBy(static entry => entry.Box.X)
            .ThenBy(static entry => Math.Abs(entry.Box.AngleDeg))
            .ThenBy(static entry => entry.Box.AngleDeg)
            .ThenBy(static entry => Math.Abs(entry.Box.Scale - 1.0))
            .ThenBy(static entry => entry.Box.Scale)
            .ToList();

        var selected = new List<T>(Math.Min(maxMatches, ordered.Count));
        var selectedBoxes = new List<TemplateMatchRect>(Math.Min(maxMatches, ordered.Count));

        foreach (var entry in ordered)
        {
            var rect = new TemplateMatchRect(entry.Box.X, entry.Box.Y, entry.Box.Width, entry.Box.Height);
            var suppressed = false;
            for (var i = 0; i < selectedBoxes.Count; i++)
            {
                if (CalculateIoU(selectedBoxes[i], rect) >= iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (suppressed)
            {
                continue;
            }

            selected.Add(entry.Item);
            selectedBoxes.Add(rect);
            if (selected.Count >= maxMatches)
            {
                break;
            }
        }

        return selected;
    }

    public static bool IsSupportedImageLayout(
        string portName,
        string depthName,
        int channels,
        out string error)
    {
        if (!AdmittedDepths.Contains(depthName, StringComparer.Ordinal))
        {
            error = $"{FailureCodeDepthUnsupported}: Input '{portName}' depth '{depthName}' is not supported (supported: CV_8U, CV_16U, CV_32F).";
            return false;
        }

        if (!AdmittedChannels.Contains(channels))
        {
            error = $"{FailureCodeChannelsUnsupported}: Input '{portName}' channel count {channels} is not supported (supported: 1, 3, 4).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static IReadOnlyList<TemplateMatchLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = DiagonalBisectSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<TemplateMatchLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<TemplateMatchLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new TemplateMatchLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectRecursive(x1, y1, mx, my, maxSpan, output);
        BisectRecursive(mx, my, x2, y2, maxSpan, output);
    }

    private static bool TryNormalizeSingleInputPort(
        Dictionary<string, object> inputs,
        string canonicalName,
        out bool hasEntry,
        out string error)
    {
        hasEntry = false;
        error = string.Empty;

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous input port keys detected: '{matchedKey}' and '{key}'. Provide only a single '{canonicalName}' key.";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is null)
        {
            return true;
        }

        hasEntry = true;
        if (!matchedKey.Equals(canonicalName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[canonicalName] = value;
        }

        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static object? GetRawParameterValue(Operator @operator, string paramName)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        return parameter?.Value;
    }

    private static bool TryReadStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string error)
    {
        var raw = GetRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        if (raw is string s)
        {
            value = s;
            error = string.Empty;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString() ?? string.Empty;
            error = string.Empty;
            return true;
        }

        value = string.Empty;
        error = $"Parameter '{paramName}' must be a string value (got {raw.GetType().Name}).";
        return false;
    }

    private static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value,
        out string error)
    {
        var raw = GetRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                error = string.Empty;
                return true;
            case string s when bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jsp):
                value = jsp;
                error = string.Empty;
                return true;
            default:
                value = false;
                error = $"Parameter '{paramName}' must be a valid boolean value.";
                return false;
        }
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        var raw = GetRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                error = string.Empty;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                error = string.Empty;
                return true;
            case short s:
                value = s;
                error = string.Empty;
                return true;
            case byte b:
                value = b;
                error = string.Empty;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Truncate(d)) < 1e-9 && d >= int.MinValue && d <= int.MaxValue:
                value = (int)Math.Truncate(d);
                error = string.Empty;
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Truncate(f)) < 1e-6 && f >= int.MinValue && f <= int.MaxValue:
                value = (int)Math.Truncate(f);
                error = string.Empty;
                return true;
            case string str when int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when int.TryParse(je.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                error = string.Empty;
                return true;
            default:
                value = 0;
                error = $"Parameter '{paramName}' must be a valid integer (no booleans, thousands separators, or fractional values).";
                return false;
        }
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string error)
    {
        var raw = GetRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = double.NaN;
                error = $"Parameter '{paramName}' must be a finite number, not a boolean.";
                return false;
            case double d when double.IsFinite(d):
                value = d;
                error = string.Empty;
                return true;
            case float f when float.IsFinite(f):
                value = f;
                error = string.Empty;
                return true;
            case int i:
                value = i;
                error = string.Empty;
                return true;
            case long l:
                value = l;
                error = string.Empty;
                return true;
            case short s:
                value = s;
                error = string.Empty;
                return true;
            case byte b:
                value = b;
                error = string.Empty;
                return true;
            case decimal dec when double.IsFinite((double)dec):
                value = (double)dec;
                error = string.Empty;
                return true;
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed):
                value = parsed;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) && double.IsFinite(jd):
                value = jd;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd) && double.IsFinite(jsd):
                value = jsd;
                error = string.Empty;
                return true;
            default:
                value = double.NaN;
                error = $"Parameter '{paramName}' must be a finite number (no NaN, Infinity, booleans, or thousands separators).";
                return false;
        }
    }
}

public sealed class TemplateMatchImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : TemplateMatchCore.ImageInputPorts;

        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            TemplateMatchCore.AdmittedDepths,
            TemplateMatchCore.AdmittedChannels,
            "CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels are accepted and converted to single-channel grayscale prior to matching.",
            static (depth, channels) => depth == TemplateMatchCore.DepthCv8U && channels == 1
                ? ImageContractVerification.VerifiedSupport
                : ImageContractVerification.VerifiedConversion,
            "C3/C4 inputs are converted to grayscale; CV_16U and CV_32F inputs are scaled to CV_8UC1 via OperatorImageDepthHelper.EnsureSingleChannelGray.",
            "Visualization Output Image is always CV_8UC3; coordinates and scores are floating-point scalars.",
            "8-bit 0..255 working domain; CV_32F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: TemplateMatchCore.FailureCodeNonFiniteInput,
            inputValuePolicy: static depth => depth == TemplateMatchCore.DepthCv32F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            [.. TemplateMatchCore.AdmittedDepths, .. TemplateMatchCore.RejectedDepths],
            TemplateMatchCore.RejectedChannels,
            "Two-channel images are not supported by TemplateMatchOperator (supported channels: 1, 3, 4).",
            TemplateMatchCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            TemplateMatchCore.RejectedDepths,
            TemplateMatchCore.AdmittedChannels,
            "Bit depths CV_8S, CV_16S, CV_32S, and CV_64F are not supported by TemplateMatchOperator (supported: CV_8U, CV_16U, CV_32F).",
            TemplateMatchCore.FailureCodeDepthUnsupported,
            evidence));

        return ports.Select(port => new ImageInputContract(
            port,
            TemplateMatchCore.AdmittedDepths,
            TemplateMatchCore.AdmittedChannels,
            [TemplateMatchCore.DepthCv8U],
            "Exact support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels (9 allowed, 19 rejected, 0 unknown).",
            "Color and high-depth inputs are normalized to single-channel CV_8UC1 before matching; CV_32F rejects NaN and Infinity.",
            "Output Image is CV_8UC3 visualization canvas; geometric outputs are pixel-space coordinates.",
            "CV_32F inputs reject non-finite values fail-closed via CheckRange.",
            variants,
            "RejectNonFiniteFor32F",
            TemplateMatchCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
