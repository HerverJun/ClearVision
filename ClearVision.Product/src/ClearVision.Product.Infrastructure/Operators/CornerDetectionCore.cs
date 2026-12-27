// CornerDetectionCore.cs
// 角点检测算子纯托管参数校验、条件隔离、亚像素窗口规划、精化漂移回退与图像位深契约核心（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum CornerDetectionMethod
{
    ShiTomasi = 0,
    Harris = 1
}

internal readonly record struct CornerPoint2D(double X, double Y);

internal readonly record struct SafeDrawPoint2D(int X, int Y);

internal readonly record struct SubPixelWindowPlan(
    bool ShouldRunSubPixel,
    int EffectiveHalfWindow);

internal readonly record struct FloatWorkingRangePlan(
    bool IsConstant,
    bool NeedsAffineScaling,
    bool SubtractOffsetFirst,
    double OffsetToSubtract,
    double ScaleFactor);

internal readonly record struct CornerDetectionParameters(
    CornerDetectionMethod Method,
    int MaxCorners,
    double QualityLevel,
    double MinDistance,
    int BlockSize,
    double EffectiveHarrisK,
    bool EnableSubPixel,
    int EffectiveSubPixWinSize);

internal static class CornerDetectionCore
{
    public const string DefaultMethodName = "ShiTomasi";
    public const int DefaultMaxCorners = 100;
    public const int MinAllowedMaxCorners = 1;
    public const int MaxAllowedMaxCorners = 5000;

    public const double DefaultQualityLevel = 0.01;
    public const double MetadataMinQualityLevel = 1e-6;
    public const double MetadataMaxQualityLevel = 0.999999;

    public const double DefaultMinDistance = 10.0;
    public const double MinAllowedMinDistance = 0.0;
    public const double MaxAllowedMinDistance = 10000.0;

    public const int DefaultBlockSize = 3;
    public const int MinAllowedBlockSize = 2;
    public const int MaxAllowedBlockSize = 31;

    public const double DefaultHarrisK = 0.04;
    public const double MetadataMinHarrisK = 1e-4;
    public const double MetadataMaxHarrisK = 0.2499;
    public const double HarrisKUpperExclusiveBound = 0.25;

    public const bool DefaultEnableSubPixel = true;
    public const int DefaultSubPixWinSize = 5;
    public const int MinAllowedSubPixWinSize = 1;
    public const int MaxAllowedSubPixWinSize = 32;

    public const int SubPixMaxIterations = 30;
    public const double SubPixEpsilon = 0.01;

    // OpenCV cornerSubPix C++ 断言: src.cols >= win.width * 2 + 5 && src.rows >= win.height * 2 + 5
    public const int CornerSubPixBorderMarginPx = 5;
    public const int MinSubPixCapableImageDimensionPx = (2 * MinAllowedSubPixWinSize) + CornerSubPixBorderMarginPx; // 7

    // OpenCV XY_SHIFT=16 定点绘图安全坐标上限
    public const int OpenCvFixedPointSafeCoordLimit = 16_384;

    // CV_32FC1 原生直通安全动态范围门限（超出此范围执行保精度浮点仿射缩放以防 Harris 四次方 float32 上/下溢）
    public const double NativeFloatMinSpan = 1e-3;
    public const double NativeFloatMaxAbsAmplitude = 65535.0;
    public const double TargetNormalizedFloatSpan = 255.0;
    public const double DirectSubtractMaxSpan = 1e35;
    public const double MaxFloatScaleFactor = 1e35;

    private const double ZeroCoordEpsilon = 1e-12;
    private const double MinCollapseTolerancePx = 1e-6;
    private const double MaxCollapseTolerancePx = 0.05;

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Name)) continue;
            var trimmed = parameter.Name.Trim();
            if (!seen.Add(trimmed))
            {
                error = $"Duplicate or case-conflicting parameter '{trimmed}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out CornerDetectionParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadMethodParam(@operator, out var method, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "MaxCorners", DefaultMaxCorners, out var maxCorners) ||
            maxCorners < MinAllowedMaxCorners ||
            maxCorners > MaxAllowedMaxCorners)
        {
            return Fail(
                $"MaxCorners must be a finite integer in [{MinAllowedMaxCorners}, {MaxAllowedMaxCorners}].",
                out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "QualityLevel", DefaultQualityLevel, out var qualityLevel) ||
            qualityLevel <= 0.0 ||
            qualityLevel >= 1.0)
        {
            return Fail(
                "QualityLevel must be a finite number strictly inside the open interval (0, 1).",
                out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "MinDistance", DefaultMinDistance, out var minDistance) ||
            minDistance < MinAllowedMinDistance ||
            minDistance > MaxAllowedMinDistance)
        {
            return Fail(
                $"MinDistance must be a finite number in [{MinAllowedMinDistance:0.0}, {MaxAllowedMinDistance:0.0}].",
                out error);
        }

        if (!TryReadStrictIntParam(@operator, "BlockSize", DefaultBlockSize, out var blockSize) ||
            blockSize < MinAllowedBlockSize ||
            blockSize > MaxAllowedBlockSize)
        {
            return Fail(
                $"BlockSize must be a finite integer in [{MinAllowedBlockSize}, {MaxAllowedBlockSize}].",
                out error);
        }

        // 条件隔离 1：仅当 Method == Harris 时解析并校验 HarrisK；ShiTomasi 模式下彻底忽略 HarrisK 残留值
        var effectiveHarrisK = DefaultHarrisK;
        if (method == CornerDetectionMethod.Harris)
        {
            if (!TryReadStrictDoubleParam(@operator, "HarrisK", DefaultHarrisK, out var harrisK) ||
                harrisK <= 0.0 ||
                harrisK >= HarrisKUpperExclusiveBound)
            {
                return Fail(
                    "HarrisK must be a finite number strictly inside the open interval (0, 0.25) when Method is Harris.",
                    out error);
            }

            effectiveHarrisK = harrisK;
        }

        if (!TryReadStrictBoolParam(@operator, "EnableSubPixel", DefaultEnableSubPixel, out var enableSubPixel))
        {
            return Fail("EnableSubPixel must be a valid boolean value (true or false).", out error);
        }

        // 条件隔离 2：仅当 EnableSubPixel == true 时解析并校验 SubPixWinSize；关闭亚像素时彻底忽略 SubPixWinSize 残留值
        var effectiveSubPixWinSize = DefaultSubPixWinSize;
        if (enableSubPixel)
        {
            if (!TryReadStrictIntParam(@operator, "SubPixWinSize", DefaultSubPixWinSize, out var subPixWinSize) ||
                subPixWinSize < MinAllowedSubPixWinSize ||
                subPixWinSize > MaxAllowedSubPixWinSize)
            {
                return Fail(
                    $"SubPixWinSize must be a finite integer in [{MinAllowedSubPixWinSize}, {MaxAllowedSubPixWinSize}] when EnableSubPixel is true.",
                    out error);
            }

            effectiveSubPixWinSize = subPixWinSize;
        }

        parameters = new CornerDetectionParameters(
            method,
            maxCorners,
            qualityLevel,
            minDistance,
            blockSize,
            effectiveHarrisK,
            enableSubPixel,
            effectiveSubPixWinSize);
        error = string.Empty;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        bool hasNonFiniteFloat,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            return Fail(
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported image channel count '{channels}'. Expected 1, 3, or 4 channels.",
                out error);
        }

        if (depthName is not ("CV_8U" or "CV_16U" or "CV_32F"))
        {
            return Fail(
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depthName ?? "Unknown"}'. Expected CV_8U, CV_16U, or CV_32F.",
                out error);
        }

        if (depthName == "CV_32F" && hasNonFiniteFloat)
        {
            return Fail(
                "IMAGE_NONFINITE_INPUT: Input floating-point image contains non-finite values (NaN or Infinity).",
                out error);
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 针对有限 CV_32FC1 图像规划工作域：
    /// - maxValue &lt;= minValue 时判定为平坦常值图像，直接短路返回 0 角点；
    /// - 常规幅值且动态范围充足时保持原生 CV_32FC1 零拷贝直通；
    /// - 极微幅（如 [0, 1e-12]）或巨幅（如 [0, 1e15] / [-1e30, 1e30]）时在 CV_32FC1 内做保精度线性映射，
    ///   消除 Harris 响应四次方在 float32 中的下溢归零或上溢 NaN。
    /// </summary>
    public static bool TryPlanFloatWorkingRange(
        double minValue,
        double maxValue,
        out FloatWorkingRangePlan plan,
        out string error)
    {
        plan = default;
        if (!double.IsFinite(minValue) || !double.IsFinite(maxValue))
        {
            return Fail(
                "IMAGE_NONFINITE_INPUT: Grayscale floating-point image contains non-finite values (NaN or Infinity).",
                out error);
        }

        error = string.Empty;
        if (maxValue <= minValue)
        {
            plan = new FloatWorkingRangePlan(
                IsConstant: true,
                NeedsAffineScaling: false,
                SubtractOffsetFirst: false,
                OffsetToSubtract: 0.0,
                ScaleFactor: 1.0);
            return true;
        }

        var span = maxValue - minValue;
        var maxAbs = Math.Max(Math.Abs(minValue), Math.Abs(maxValue));
        if (span >= NativeFloatMinSpan && maxAbs <= NativeFloatMaxAbsAmplitude)
        {
            plan = new FloatWorkingRangePlan(
                IsConstant: false,
                NeedsAffineScaling: false,
                SubtractOffsetFirst: false,
                OffsetToSubtract: 0.0,
                ScaleFactor: 1.0);
            return true;
        }

        var scale = Math.Min(TargetNormalizedFloatSpan / span, MaxFloatScaleFactor);
        var subtractFirst = span <= DirectSubtractMaxSpan;
        plan = new FloatWorkingRangePlan(
            IsConstant: false,
            NeedsAffineScaling: true,
            SubtractOffsetFirst: subtractFirst,
            OffsetToSubtract: minValue,
            ScaleFactor: scale);
        return true;
    }

    /// <summary>
    /// 根据 OpenCV cornerSubPix 底层硬断言 (cols &gt;= 2*win + 5 &amp;&amp; rows &gt;= 2*win + 5 &amp;&amp; win &gt;= 1)
    /// 规划安全的亚像素精化半窗半径：空角点集、关闭亚像素或宽高 &lt; 7 px 时安全跳过；
    /// 宽高在 [7, 2*requested + 4] 之间时自动钳位至图像可容纳的最大安全半窗半径。
    /// </summary>
    public static SubPixelWindowPlan PlanSubPixelWindow(
        int imageWidth,
        int imageHeight,
        bool enableSubPixel,
        int requestedHalfWindow,
        int detectedCornerCount)
    {
        if (!enableSubPixel ||
            detectedCornerCount <= 0 ||
            requestedHalfWindow < MinAllowedSubPixWinSize ||
            imageWidth < MinSubPixCapableImageDimensionPx ||
            imageHeight < MinSubPixCapableImageDimensionPx)
        {
            return new SubPixelWindowPlan(ShouldRunSubPixel: false, EffectiveHalfWindow: 0);
        }

        var maxSafeHalfWidth = (imageWidth - CornerSubPixBorderMarginPx) / 2;
        var maxSafeHalfHeight = (imageHeight - CornerSubPixBorderMarginPx) / 2;
        var maxSafeHalfWindow = Math.Min(maxSafeHalfWidth, maxSafeHalfHeight);
        if (maxSafeHalfWindow < MinAllowedSubPixWinSize)
        {
            return new SubPixelWindowPlan(ShouldRunSubPixel: false, EffectiveHalfWindow: 0);
        }

        var effectiveHalfWindow = Math.Min(requestedHalfWindow, maxSafeHalfWindow);
        return new SubPixelWindowPlan(ShouldRunSubPixel: true, EffectiveHalfWindow: effectiveHalfWindow);
    }

    /// <summary>
    /// 对亚像素精化前后的角点列表执行逐点有限性、图像边界 [0, W-1]×[0, H-1] 与最大允许窗口漂移校验：
    /// - 精化坐标出现 NaN/Infinity、跳出 [0, W-1]×[0, H-1] 或单轴漂移超过 effectiveHalfWindow + 0.5 px 时，安全回退至原始有限像素角点；
    /// - 若原始角点亦非有限或越界则剔除；
    /// - 保持 GoodFeaturesToTrack 响应强度降序主序，并对精化后坍缩重叠的重复点按先强后弱确定性去重。
    /// </summary>
    public static IReadOnlyList<CornerPoint2D> SanitizeAndFinalizeCorners(
        IReadOnlyList<CornerPoint2D>? rawCorners,
        IReadOnlyList<CornerPoint2D>? refinedCorners,
        int imageWidth,
        int imageHeight,
        int effectiveHalfWindow,
        double minDistance)
    {
        if (rawCorners is null || rawCorners.Count == 0 || imageWidth <= 0 || imageHeight <= 0)
        {
            return Array.Empty<CornerPoint2D>();
        }

        var maxX = (double)(imageWidth - 1);
        var maxY = (double)(imageHeight - 1);
        var hasRefined = refinedCorners is not null && refinedCorners.Count == rawCorners.Count && effectiveHalfWindow > 0;
        var maxDriftPx = Math.Max(1.0, effectiveHalfWindow + 0.5);
        var collapseTolerance = double.IsFinite(minDistance) && minDistance > 0.0
            ? Math.Clamp(minDistance * 0.25, MinCollapseTolerancePx, MaxCollapseTolerancePx)
            : MinCollapseTolerancePx;
        var collapseToleranceSq = collapseTolerance * collapseTolerance;

        var accepted = new List<CornerPoint2D>(rawCorners.Count);
        for (var i = 0; i < rawCorners.Count; i++)
        {
            var raw = rawCorners[i];
            var rawValid = IsPointWithinImageBounds(raw, maxX, maxY);

            CornerPoint2D chosen;
            if (hasRefined)
            {
                var refined = refinedCorners![i];
                var refinedValid = IsPointWithinImageBounds(refined, maxX, maxY) &&
                                   (!rawValid ||
                                    (Math.Abs(refined.X - raw.X) <= maxDriftPx &&
                                     Math.Abs(refined.Y - raw.Y) <= maxDriftPx));

                if (refinedValid)
                {
                    chosen = NormalizeZero(refined);
                }
                else if (rawValid)
                {
                    chosen = NormalizeZero(raw);
                }
                else
                {
                    continue;
                }
            }
            else
            {
                if (!rawValid)
                {
                    continue;
                }

                chosen = NormalizeZero(raw);
            }

            if (IsCollapsedDuplicate(accepted, chosen, collapseToleranceSq))
            {
                continue;
            }

            accepted.Add(chosen);
        }

        return accepted;
    }

    /// <summary>
    /// 将角点浮点坐标投影到安全的 CV_8UC3 画布绘图整像素坐标，拦截非有限值、视口外坐标与 OpenCV ±16384 定点溢出坐标。
    /// </summary>
    public static bool TryProjectToSafeDrawPoint(
        CornerPoint2D point,
        int canvasWidth,
        int canvasHeight,
        out SafeDrawPoint2D drawPoint)
    {
        drawPoint = default;
        if (!double.IsFinite(point.X) ||
            !double.IsFinite(point.Y) ||
            canvasWidth <= 0 ||
            canvasHeight <= 0)
        {
            return false;
        }

        if (point.X < -0.5 || point.X > canvasWidth - 0.5 ||
            point.Y < -0.5 || point.Y > canvasHeight - 0.5)
        {
            return false;
        }

        var roundedX = Math.Round(point.X, MidpointRounding.AwayFromZero);
        var roundedY = Math.Round(point.Y, MidpointRounding.AwayFromZero);
        if (Math.Abs(roundedX) > OpenCvFixedPointSafeCoordLimit ||
            Math.Abs(roundedY) > OpenCvFixedPointSafeCoordLimit)
        {
            return false;
        }

        var clampedX = Math.Clamp((int)roundedX, 0, canvasWidth - 1);
        var clampedY = Math.Clamp((int)roundedY, 0, canvasHeight - 1);
        if (clampedX > OpenCvFixedPointSafeCoordLimit || clampedY > OpenCvFixedPointSafeCoordLimit)
        {
            return false;
        }

        drawPoint = new SafeDrawPoint2D(clampedX, clampedY);
        return true;
    }

    public static bool TryReadMethodParam(
        Operator @operator,
        out CornerDetectionMethod method,
        out string error)
    {
        var raw = FindRawParameter(@operator, "Method");
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            method = CornerDetectionMethod.ShiTomasi;
            error = string.Empty;
            return true;
        }

        string? text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            CornerDetectionMethod enumVal => enumVal.ToString(),
            _ => null
        };

        if (!string.IsNullOrWhiteSpace(text))
        {
            var trimmed = text.Trim();
            if (trimmed.Equals("ShiTomasi", StringComparison.OrdinalIgnoreCase))
            {
                method = CornerDetectionMethod.ShiTomasi;
                error = string.Empty;
                return true;
            }

            if (trimmed.Equals("Harris", StringComparison.OrdinalIgnoreCase))
            {
                method = CornerDetectionMethod.Harris;
                error = string.Empty;
                return true;
            }
        }

        method = default;
        return Fail("Method must be 'ShiTomasi' or 'Harris'.", out error);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictBool(raw, out value);
    }

    public static bool TryParseStrictInt(object? raw, out int value)
    {
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && (double)f is >= int.MinValue and <= int.MaxValue && (double)f == Math.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case string str:
                return TryParseStrictIntString(str, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) &&
                    double.IsFinite(jd) &&
                    jd is >= int.MinValue and <= int.MaxValue &&
                    jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictIntString(je.GetString(), out value);
            default:
                value = default;
                return false;
        }
    }

    public static bool TryParseStrictDouble(object? raw, out double value)
    {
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
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryParseStrictBool(object? raw, out bool value)
    {
        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string str when bool.TryParse(str.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jpb):
                value = jpb;
                return true;
            default:
                value = false;
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec) &&
            dec is >= int.MinValue and <= int.MaxValue &&
            dec == decimal.Truncate(dec))
        {
            value = (int)dec;
            return true;
        }

        return false;
    }

    private static bool IsPointWithinImageBounds(CornerPoint2D point, double maxX, double maxY) =>
        double.IsFinite(point.X) &&
        double.IsFinite(point.Y) &&
        point.X >= 0.0 &&
        point.X <= maxX &&
        point.Y >= 0.0 &&
        point.Y <= maxY;

    private static CornerPoint2D NormalizeZero(CornerPoint2D point) =>
        new(
            Math.Abs(point.X) < ZeroCoordEpsilon ? 0.0 : point.X,
            Math.Abs(point.Y) < ZeroCoordEpsilon ? 0.0 : point.Y);

    private static bool IsCollapsedDuplicate(
        IReadOnlyList<CornerPoint2D> accepted,
        CornerPoint2D candidate,
        double toleranceSq)
    {
        for (var i = 0; i < accepted.Count; i++)
        {
            var dx = accepted[i].X - candidate.X;
            var dy = accepted[i].Y - candidate.Y;
            if ((dx * dx) + (dy * dy) <= toleranceSq)
            {
                return true;
            }
        }

        return false;
    }

    private static object? FindRawParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class CornerDetectionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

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
                var isNative = (depth == "CV_8U" || depth == "CV_32F") && channels == 1;
                var conversionPolicy = (depth, channels) switch
                {
                    ("CV_8U", 1) => "None; native CV_8UC1 single-channel execution for GoodFeaturesToTrack and CornerSubPix.",
                    ("CV_8U", _) => "BGR/BGRA -> CV_8UC1 grayscale without depth rescaling.",
                    ("CV_16U", 1) => "CV_16UC1 -> CV_32FC1 lossless floating-point promotion without 8-bit quantization.",
                    ("CV_16U", _) => "BGR/BGRA -> CV_16UC1 grayscale -> CV_32FC1 lossless floating-point promotion without 8-bit quantization.",
                    ("CV_32F", 1) => "Native finite CV_32FC1 execution (extreme micro/macro spans affine-scaled within CV_32FC1 to prevent float32 overflow/underflow).",
                    _ => "BGR/BGRA -> finite CV_32FC1 grayscale (extreme micro/macro spans affine-scaled within CV_32FC1 to prevent float32 overflow/underflow)."
                };

                var dynamicRangePolicy = depth == "CV_8U"
                    ? "Native 8-bit 0..255 grayscale structure-tensor and subpixel gradient working domain."
                    : "32-bit floating-point grayscale structure-tensor and subpixel gradient working domain preserving full 16U/32F precision.";

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Single-channel or BGR/BGRA image admitted for Shi-Tomasi / Harris corner detection and optional subpixel refinement.",
                    ImageContractAdmission.Allowed,
                    isNative
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    conversionPolicy,
                    "Output Image is always CV_8UC3 visualization canvas; Corners and Count are pixel-domain feature outputs.",
                    dynamicRangePolicy,
                    depth == "CV_32F"
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == "CV_32F" ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    "Unsupported bit depth for GoodFeaturesToTrack and CornerSubPix.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U", "CV_32F"],
            "Verified support for CV_8U, CV_16U, and finite CV_32F grayscale, BGR, and BGRA inputs.",
            "Explicit BGR/BGRA to single-channel grayscale conversion; CV_8UC1 runs natively, while CV_16U and finite CV_32F execute in CV_32FC1 without 8-bit quantization.",
            "Output Image is always CV_8UC3 visualization canvas.",
            "Native 8-bit grayscale domain for CV_8U and full-precision 32-bit float grayscale domain for CV_16U/CV_32F.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before the native image call.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
