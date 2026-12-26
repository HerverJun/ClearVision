// DistanceTransformCore.cs
// 距离变换纯托管核心逻辑与图像输入契约提供器

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum DistanceTransformMetric { Euclidean = 0, Manhattan = 1, Chessboard = 2 }

internal enum DistanceMaskOccupancy { Mixed = 0, AllBackground = 1, AllForeground = 2 }

internal readonly record struct DistanceTransformParameters(
    DistanceTransformMetric Metric,
    string CanonicalDistanceType,
    int MaskSize,
    int EffectiveOpenCvMaskSize,
    bool Signed,
    double Threshold,
    bool Invert,
    bool Normalize,
    double MaxDistanceLimit,
    bool ValidateAnalyticAccuracy);

internal readonly record struct ExtremeMaskEvaluation(
    DistanceMaskOccupancy Occupancy,
    bool IsExtreme,
    bool HasZeroReference,
    bool HasForegroundReference,
    float ConstantDistanceValue);

internal readonly record struct ManagedDistanceFieldSummary(
    float[] DistanceMap,
    double MinDistance,
    double MaxDistance,
    double MeanDistance,
    Position MaxLocation,
    DistanceMaskOccupancy Occupancy,
    bool HasZeroReference);

internal static class DistanceTransformCore
{
    public const string DefaultDistanceType = "Euclidean";
    public const int DefaultMaskSize = 5;
    public const bool DefaultSigned = false;
    public const double DefaultThreshold = 127.0;
    public const double MinThreshold = 0.0;
    public const double MaxThreshold = 255.0;
    public const bool DefaultInvert = false;
    public const bool DefaultNormalize = false;
    public const double DefaultMaxDistanceLimit = 0.0;
    public const double MinMaxDistanceLimit = 0.0;
    public const double MaxMaxDistanceLimit = 10000.0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    private const double FloatUnitDomainEpsilon = 1e-6;
    private const double VisualizationSpanEpsilon = 1e-6;

    public static bool TryParseParameters(
        Operator @operator,
        out DistanceTransformParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;
        error = string.Empty;

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!seenNames.Add(param.Name))
            {
                error = $"Duplicate parameter '{param.Name}' with differing casing is not allowed.";
                return false;
            }
        }

        if (!TryReadStrictStringParam(@operator, "DistanceType", DefaultDistanceType, out var rawDistanceType))
        {
            error = "DistanceType must be a valid string ('Euclidean', 'Manhattan', 'Chessboard', or 'C').";
            return false;
        }

        if (!TryNormalizeDistanceType(rawDistanceType, out var metric, out var canonicalDistanceType, out error))
        {
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "MaskSize", DefaultMaskSize, out var maskSize) || !IsValidMaskSize(maskSize))
        {
            error = "MaskSize must be an integer equal to 3 or 5 for standard distance transform.";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "Signed", DefaultSigned, out var signed))
        {
            error = "Signed must be a valid boolean value.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "Threshold", DefaultThreshold, out var threshold) ||
            threshold < MinThreshold || threshold > MaxThreshold)
        {
            error = "Threshold must be a finite number between 0 and 255.";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "Invert", DefaultInvert, out var invert))
        {
            error = "Invert must be a valid boolean value.";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "Normalize", DefaultNormalize, out var normalize))
        {
            error = "Normalize must be a valid boolean value.";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "MaxDistanceLimit", DefaultMaxDistanceLimit, out var maxDistanceLimit) ||
            maxDistanceLimit < MinMaxDistanceLimit || maxDistanceLimit > MaxMaxDistanceLimit)
        {
            error = "MaxDistanceLimit must be a finite number between 0 and 10000.";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "ValidateAnalyticAccuracy", false, out var validateAnalyticAccuracy))
        {
            error = "ValidateAnalyticAccuracy must be a valid boolean value.";
            return false;
        }

        parameters = new DistanceTransformParameters(
            metric,
            canonicalDistanceType,
            maskSize,
            ResolveEffectiveOpenCvMaskSize(metric, maskSize),
            signed,
            threshold,
            invert,
            normalize,
            maxDistanceLimit,
            validateAnalyticAccuracy);
        error = string.Empty;
        return true;
    }

    public static bool IsValidMaskSize(int maskSize) => maskSize is 3 or 5;

    public static int ResolveEffectiveOpenCvMaskSize(DistanceTransformMetric metric, int requestedMaskSize)
    {
        if (!IsValidMaskSize(requestedMaskSize))
        {
            throw new ArgumentOutOfRangeException(nameof(requestedMaskSize), "MaskSize must be 3 or 5.");
        }

        // OpenCV DIST_L1 and DIST_C are exact 3x3 scan recurrences; mapping them explicitly to 3x3
        // keeps MaskSize=3 and MaskSize=5 deterministic while DIST_L2 uses 3x3 or 5x5 Chamfer masks.
        return metric == DistanceTransformMetric.Euclidean ? requestedMaskSize : 3;
    }

    public static bool TryNormalizeDistanceType(
        string? raw,
        out DistanceTransformMetric metric,
        out string canonical,
        out string error)
    {
        metric = default;
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "DistanceType cannot be empty.";
            return false;
        }

        var token = raw.Trim();
        switch (token.ToLowerInvariant())
        {
            case "euclidean" or "l2":
                metric = DistanceTransformMetric.Euclidean;
                canonical = "Euclidean";
                error = string.Empty;
                return true;
            case "manhattan" or "l1":
                metric = DistanceTransformMetric.Manhattan;
                canonical = "Manhattan";
                error = string.Empty;
                return true;
            case "chessboard":
                metric = DistanceTransformMetric.Chessboard;
                canonical = "Chessboard";
                error = string.Empty;
                return true;
            case "c":
                metric = DistanceTransformMetric.Chessboard;
                canonical = "C";
                error = string.Empty;
                return true;
            case "l12":
                error = "DistanceType 'L12' is not supported by OpenCV distanceTransform with 3x3 or 5x5 Chamfer masks (DIST_L12 is a fitLine M-estimator loss); use Euclidean, Manhattan, Chessboard, or C.";
                return false;
            default:
                error = $"Unsupported DistanceType '{token}'. Supported values are Euclidean, Manhattan, Chessboard, or C.";
                return false;
        }
    }

    public static bool IsSupportedImageLayout(string depthName, int channels, out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            error = $"Unsupported image bit depth '{depthName}'. DistanceTransform supports CV_8U, CV_16U, and CV_32F.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            error = $"Unsupported image channel count '{channels}'. DistanceTransform supports 1, 3, or 4 channels.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Maps an 8-bit reference threshold [0, 255] proportionally to the source depth's nominal intensity domain
    /// without per-image MinMax collapse, preserving constant all-white images as foreground.
    /// </summary>
    public static bool TryResolveNativeThreshold(
        string depthName,
        double byteThreshold,
        double observedMin,
        double observedMax,
        out double nativeThreshold,
        out string error)
    {
        nativeThreshold = double.NaN;
        if (!double.IsFinite(byteThreshold) || byteThreshold < MinThreshold || byteThreshold > MaxThreshold)
        {
            error = "Threshold must be a finite number between 0 and 255.";
            return false;
        }

        switch (depthName)
        {
            case DepthCv8U:
                nativeThreshold = byteThreshold;
                error = string.Empty;
                return true;

            case DepthCv16U:
                nativeThreshold = ScaleProportional(byteThreshold, ushort.MaxValue);
                error = string.Empty;
                return true;

            case DepthCv32F:
                if (!double.IsFinite(observedMin) || !double.IsFinite(observedMax) || observedMax < observedMin)
                {
                    error = "Input CV_32F image contains non-finite values or an invalid intensity range.";
                    return false;
                }

                if (observedMin >= -FloatUnitDomainEpsilon && observedMax <= 1.0 + FloatUnitDomainEpsilon)
                {
                    nativeThreshold = ScaleProportional(byteThreshold, 1.0);
                }
                else if (observedMin >= -FloatUnitDomainEpsilon)
                {
                    nativeThreshold = ScaleProportional(byteThreshold, observedMax <= 255.0 ? 255.0 : observedMax);
                }
                else if (observedMax > observedMin)
                {
                    nativeThreshold = byteThreshold <= 0.0
                        ? observedMin
                        : byteThreshold >= 255.0
                            ? observedMax
                            : observedMin + ((byteThreshold / 255.0) * (observedMax - observedMin));
                }
                else
                {
                    nativeThreshold = 0.0;
                }

                error = string.Empty;
                return true;

            default:
                error = $"Unsupported image bit depth '{depthName}'. DistanceTransform supports CV_8U, CV_16U, and CV_32F.";
                return false;
        }
    }

    private static double ScaleProportional(double byteThreshold, double domainUpper) =>
        byteThreshold <= 0.0 ? 0.0 : byteThreshold >= 255.0 ? domainUpper : (byteThreshold / 255.0) * domainUpper;

    public static byte BinarizePixel(double pixelValue, double nativeThreshold, bool invert = false)
    {
        if (!double.IsFinite(pixelValue) || !double.IsFinite(nativeThreshold))
        {
            throw new ArgumentException("Pixel value and native threshold must be finite.");
        }

        var isForeground = pixelValue > nativeThreshold;
        if (invert)
        {
            isForeground = !isForeground;
        }

        return isForeground ? (byte)255 : (byte)0;
    }

    public static ExtremeMaskEvaluation EvaluateMaskOccupancy(
        int foregroundPixelCount,
        int width,
        int height,
        DistanceTransformMetric metric,
        double maxDistanceLimit)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }

        var totalPixels = (long)width * height;
        if (foregroundPixelCount < 0 || foregroundPixelCount > totalPixels)
        {
            throw new ArgumentOutOfRangeException(nameof(foregroundPixelCount), "Foreground pixel count is outside [0, width * height].");
        }

        if (foregroundPixelCount == 0)
        {
            return new ExtremeMaskEvaluation(
                Occupancy: DistanceMaskOccupancy.AllBackground,
                IsExtreme: true,
                HasZeroReference: true,
                HasForegroundReference: false,
                ConstantDistanceValue: 0.0f);
        }

        if (foregroundPixelCount == totalPixels)
        {
            var bounded = (float)ComputeAllForegroundBoundedDistance(width, height, metric, maxDistanceLimit);
            return new ExtremeMaskEvaluation(
                Occupancy: DistanceMaskOccupancy.AllForeground,
                IsExtreme: true,
                HasZeroReference: false,
                HasForegroundReference: true,
                ConstantDistanceValue: bounded);
        }

        return new ExtremeMaskEvaluation(
            Occupancy: DistanceMaskOccupancy.Mixed,
            IsExtreme: false,
            HasZeroReference: true,
            HasForegroundReference: true,
            ConstantDistanceValue: 0.0f);
    }

    public static double ComputeAllForegroundBoundedDistance(
        int width,
        int height,
        DistanceTransformMetric metric,
        double maxDistanceLimit = 0.0)
    {
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }

        var rawUpperBound = metric switch
        {
            DistanceTransformMetric.Manhattan => (double)width + height,
            DistanceTransformMetric.Chessboard => Math.Max(width, height),
            _ => Math.Sqrt(((double)width * width) + ((double)height * height))
        };

        return maxDistanceLimit > 0.0 ? Math.Min(rawUpperBound, maxDistanceLimit) : rawUpperBound;
    }

    public static float ClampDistanceValue(float distance, bool signed, double maxDistanceLimit)
    {
        if (!float.IsFinite(distance))
        {
            return 0.0f;
        }

        if (maxDistanceLimit <= 0.0)
        {
            return distance;
        }

        var limit = (float)maxDistanceLimit;
        if (distance > limit) return limit;
        if (signed && distance < -limit) return -limit;
        return distance;
    }

    public static ManagedDistanceFieldSummary ComputeManagedDistanceField(
        ReadOnlySpan<byte> binaryMask,
        int width,
        int height,
        DistanceTransformParameters parameters)
    {
        if (width <= 0 || height <= 0 || binaryMask.Length != width * height)
        {
            throw new ArgumentException("Binary mask length must equal width * height with positive dimensions.");
        }

        var total = width * height;
        var fgCount = 0;
        for (var i = 0; i < total; i++)
        {
            if (binaryMask[i] != 0) fgCount++;
        }

        var extreme = EvaluateMaskOccupancy(fgCount, width, height, parameters.Metric, parameters.MaxDistanceLimit);
        var map = new float[total];
        if (extreme.IsExtreme)
        {
            Array.Fill(map, extreme.ConstantDistanceValue);
            var constVal = (double)extreme.ConstantDistanceValue;
            return new ManagedDistanceFieldSummary(
                map, constVal, constVal, constVal,
                CreateMaxLocationPosition(0, 0),
                extreme.Occupancy,
                extreme.HasZeroReference);
        }

        var fgDist = ComputeExactUnsignedMetricDistances(binaryMask, invertZeroTarget: false, width, height, parameters.Metric);
        float[]? bgDist = parameters.Signed
            ? ComputeExactUnsignedMetricDistances(binaryMask, invertZeroTarget: true, width, height, parameters.Metric)
            : null;

        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        var sum = 0.0;
        var maxX = 0;
        var maxY = 0;

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var idx = rowOffset + x;
                var raw = bgDist is null ? fgDist[idx] : fgDist[idx] - bgDist[idx];
                var val = ClampDistanceValue(raw, parameters.Signed, parameters.MaxDistanceLimit);
                map[idx] = val;

                var dVal = (double)val;
                sum += dVal;
                if (dVal < minVal) minVal = dVal;
                if (dVal > maxVal)
                {
                    maxVal = dVal;
                    maxX = x;
                    maxY = y;
                }
            }
        }

        return new ManagedDistanceFieldSummary(
            map, minVal, maxVal, sum / total,
            CreateMaxLocationPosition(maxX, maxY),
            DistanceMaskOccupancy.Mixed,
            HasZeroReference: true);
    }

    public static (double Scale, double Shift) ComputeVisualizationTransform(
        double minVal,
        double maxVal,
        bool normalize)
    {
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal))
        {
            return (0.0, 0.0);
        }

        if (normalize)
        {
            var span = maxVal - minVal;
            if (double.IsFinite(span) && span > VisualizationSpanEpsilon)
            {
                var scale = 255.0 / span;
                return (scale, -minVal * scale);
            }

            return maxVal > 0.0 ? (0.0, 255.0) : (0.0, 0.0);
        }

        return maxVal > VisualizationSpanEpsilon ? (255.0 / maxVal, 0.0) : (0.0, 0.0);
    }

    public static Position CreateMaxLocationPosition(int x, int y) => new(x, y);

    public static double EstimateExpectedMaxDistance(int width, int height, DistanceTransformMetric metric)
    {
        var expectedRadius = Math.Min(width, height) / 2.0;
        return metric == DistanceTransformMetric.Manhattan ? expectedRadius * 0.7 : expectedRadius;
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int or long or short or ushort or byte or sbyte:
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                double.TryParse(js.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i: value = i; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when TryConvertExactIntegralDouble(d, out var di): value = di; return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi): value = fi; return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when TryParseStrictIntegralString(s, out var si): value = si; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji)) { value = ji; return true; }
                if (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi)) { value = jdi; return true; }
                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js && TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b: value = b; return true;
            case string s when bool.TryParse(s.Trim(), out var parsed): value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.True }: value = true; return true;
            case JsonElement { ValueKind: JsonValueKind.False }: value = false; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js && bool.TryParse(js.Trim(), out var jsp):
                value = jsp;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s) { value = s.Trim(); return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString()?.Trim() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) && candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            TryConvertExactIntegralDouble(asDouble, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static float[] ComputeExactUnsignedMetricDistances(
        ReadOnlySpan<byte> binaryMask,
        bool invertZeroTarget,
        int width,
        int height,
        DistanceTransformMetric metric)
    {
        var zeroPositions = new List<(int X, int Y)>();
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var isNonZero = binaryMask[rowOffset + x] != 0;
                if (invertZeroTarget ? isNonZero : !isNonZero)
                {
                    zeroPositions.Add((x, y));
                }
            }
        }

        var result = new float[width * height];
        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var isNonZero = binaryMask[rowOffset + x] != 0;
                if (invertZeroTarget ? isNonZero : !isNonZero)
                {
                    result[rowOffset + x] = 0.0f;
                    continue;
                }

                var best = double.PositiveInfinity;
                foreach (var (zx, zy) in zeroPositions)
                {
                    var dx = Math.Abs(x - zx);
                    var dy = Math.Abs(y - zy);
                    var dist = metric switch
                    {
                        DistanceTransformMetric.Manhattan => (double)(dx + dy),
                        DistanceTransformMetric.Chessboard => Math.Max(dx, dy),
                        _ => Math.Sqrt(((double)dx * dx) + ((double)dy * dy))
                    };
                    if (dist < best) best = dist;
                }

                result[rowOffset + x] = (float)best;
            }
        }

        return result;
    }
}

public sealed class DistanceTransformImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [DistanceTransformCore.DepthCv8U, DistanceTransformCore.DepthCv16U, DistanceTransformCore.DepthCv32F];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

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
                variants.Add(new ImageContractVariant(
                    "Default", depth, ch,
                    "8U/16U/32F C1 thresholds directly via nominal-domain proportional threshold comparison to CV_8UC1; C3/C4 convert via BGR2GRAY/BGRA2GRAY first.",
                    ImageContractAdmission.Allowed,
                    depth == DistanceTransformCore.DepthCv8U && ch == 1
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; 8U [0..255], 16U [0..65535], and 32F ([0..1] or wide positive float range) map Threshold proportionally and emit a CV_8UC1 binary mask via strict greater-than comparison.",
                    "Visualization Image output is always CV_8UC3; DistanceMap output wraps a CV_32FC1 floating-point distance matrix.",
                    "8-bit [0..255] reference threshold mapped proportionally to source depth nominal domain.",
                    depth == DistanceTransformCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == DistanceTransformCore.DepthCv32F ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout; expected 1, 3, or 4 channels.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var ch in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, ch, "Unsupported bit depth for distance transform thresholding; expected CV_8U, CV_16U, or CV_32F.", "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], [DistanceTransformCore.DepthCv8U],
            "Verified support for CV_8U, CV_16U, and CV_32F grayscale, BGR, and BGRA images.",
            "Explicit color-to-gray conversion (BGR/BGRA -> Gray) followed by nominal-domain proportional threshold comparison to CV_8UC1 binary mask.",
            "Visualization Image output is always CV_8UC3; DistanceMap port emits CV_32FC1 ImageWrapper.",
            "8-bit [0..255] reference threshold mapped proportionally to source nominal range ([0..255] for 8U, [0..65535] for 16U, [0..1] or wide positive range for 32F).",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before native OpenCV execution.",
            "Not applicable.", ImageContractInputValuePolicy.Any, code, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
