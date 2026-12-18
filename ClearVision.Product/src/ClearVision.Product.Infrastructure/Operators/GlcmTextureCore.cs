// GlcmTextureCore.cs
// 灰度共生矩阵（GLCM）纯托管核心引擎与精确 28 变体图像位深契约提供器（零 OpenCV 依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Infrastructure.ImageProcessing;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum GlcmTextureQuantizationMode : byte
{
    /// <summary>
    /// 无符号整型原生满量程线性分箱（8U: [0, 256) -&gt; [0, Levels-1]；16U: [0, 65536) -&gt; [0, Levels-1]）。
    /// </summary>
    FixedFullScale = 0,

    /// <summary>
    /// 基于当前 ROI 有限极值的单步仿射线性分箱（[min, max] -&gt; [0, Levels-1]；max == min 时恒映射至 0 阶）。
    /// </summary>
    PerRoiAffineRange = 1
}

internal readonly record struct GlcmTextureRoiRect(
    int X,
    int Y,
    int Width,
    int Height);

internal readonly record struct GlcmTextureParameters(
    int Levels,
    int Distance,
    IReadOnlyList<GlcmDirection> Directions,
    string CanonicalDirectionsText,
    bool Symmetric,
    bool Normalize,
    int RoiX,
    int RoiY,
    int RoiW,
    int RoiH);

internal readonly record struct GlcmTextureDirectionAnalysis(
    GlcmDirection Direction,
    GlcmFeatures Features,
    long OrderedPairCount,
    double MatrixWeightSum,
    double[,] Matrix);

internal readonly record struct GlcmTextureComputationResult(
    GlcmFeatures Mean,
    IReadOnlyDictionary<GlcmDirection, GlcmFeatures> PerDirection,
    IReadOnlyList<GlcmTextureDirectionAnalysis> DirectionAnalyses,
    int Levels,
    int Distance,
    bool Symmetric,
    bool Normalize);

internal static class GlcmTextureCore
{
    public const int DefaultLevels = 16;
    public const int MinLevels = 2;
    public const int MaxLevels = 256;

    public const int DefaultDistance = 1;
    public const int MinDistance = 1;
    public const int MaxOperatorDistance = 64;

    public const string DefaultDirectionsDeg = "0,45,90,135";
    public const bool DefaultSymmetric = true;
    public const bool DefaultNormalize = true;
    public const int DefaultRoiValue = 0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    private static readonly GlcmDirection[] DefaultDirectionArray =
    [
        new GlcmDirection(1, 0, 0),
        new GlcmDirection(1, -1, 45),
        new GlcmDirection(0, -1, 90),
        new GlcmDirection(-1, -1, 135)
    ];

    public static IReadOnlyList<GlcmDirection> GetDefaultDirections() =>
    [
        DefaultDirectionArray[0],
        DefaultDirectionArray[1],
        DefaultDirectionArray[2],
        DefaultDirectionArray[3]
    ];

    public static bool IsSupportedImageLayout(
        string? depthName,
        int channels,
        out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            error =
                $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depthName ?? "null"}'. " +
                "GlcmTexture supports CV_8U, CV_16U, and CV_32F.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            error =
                $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported channel count {channels}. " +
                "GlcmTexture requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryParseParameters(
        Operator? @operator,
        out GlcmTextureParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryParseStrictIntParameter(@operator, "Levels", DefaultLevels, MinLevels, MaxLevels, out var levels, out error) ||
            !TryParseStrictIntParameter(@operator, "Distance", DefaultDistance, MinDistance, MaxOperatorDistance, out var distance, out error) ||
            !TryParseDirectionsParameter(@operator, "DirectionsDeg", out var directions, out var canonicalDirections, out error) ||
            !TryParseStrictBoolParameter(@operator, "Symmetric", DefaultSymmetric, out var symmetric, out error) ||
            !TryParseStrictBoolParameter(@operator, "Normalize", DefaultNormalize, out var normalize, out error) ||
            !TryParseStrictIntParameter(@operator, "RoiX", DefaultRoiValue, 0, int.MaxValue, out var roiX, out error) ||
            !TryParseStrictIntParameter(@operator, "RoiY", DefaultRoiValue, 0, int.MaxValue, out var roiY, out error) ||
            !TryParseStrictIntParameter(@operator, "RoiW", DefaultRoiValue, 0, int.MaxValue, out var roiW, out error) ||
            !TryParseStrictIntParameter(@operator, "RoiH", DefaultRoiValue, 0, int.MaxValue, out var roiH, out error))
        {
            return false;
        }

        parameters = new GlcmTextureParameters(
            Levels: levels,
            Distance: distance,
            Directions: directions,
            CanonicalDirectionsText: canonicalDirections,
            Symmetric: symmetric,
            Normalize: normalize,
            RoiX: roiX,
            RoiY: roiY,
            RoiW: roiW,
            RoiH: roiH);
        error = string.Empty;
        return true;
    }

    public static bool TryParseDirections(
        string? raw,
        out IReadOnlyList<GlcmDirection> directions,
        out string canonicalText,
        out string error)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            directions = GetDefaultDirections();
            canonicalText = DefaultDirectionsDeg;
            error = string.Empty;
            return true;
        }

        var parts = raw.Split(',');
        var parsed = new List<GlcmDirection>(parts.Length);
        var seenCanonicalDegrees = new HashSet<int>();

        foreach (var rawPart in parts)
        {
            var token = rawPart.Trim();
            if (token.Length == 0)
            {
                directions = Array.Empty<GlcmDirection>();
                canonicalText = string.Empty;
                error = $"DirectionsDeg invalid: contains an empty direction token in \"{raw}\".";
                return false;
            }

            if (!TryParseStrictIntegralToken(token, out var deg))
            {
                directions = Array.Empty<GlcmDirection>();
                canonicalText = string.Empty;
                error = $"DirectionsDeg invalid: cannot parse integer direction angle \"{token}\".";
                return false;
            }

            var canonicalDeg = (int)(((deg % 360L) + 360L) % 360L);
            GlcmDirection resolved;
            switch (canonicalDeg)
            {
                case 0:
                    resolved = DefaultDirectionArray[0];
                    break;
                case 45:
                    resolved = DefaultDirectionArray[1];
                    break;
                case 90:
                    resolved = DefaultDirectionArray[2];
                    break;
                case 135:
                    resolved = DefaultDirectionArray[3];
                    break;
                default:
                    directions = Array.Empty<GlcmDirection>();
                    canonicalText = string.Empty;
                    error =
                        $"DirectionsDeg invalid: unsupported direction {canonicalDeg}° (from \"{token}\"). " +
                        "Supported canonical directions are 0, 45, 90, and 135.";
                    return false;
            }

            if (!seenCanonicalDegrees.Add(canonicalDeg))
            {
                directions = Array.Empty<GlcmDirection>();
                canonicalText = string.Empty;
                error =
                    $"DirectionsDeg invalid: duplicate canonical direction {canonicalDeg}° (token \"{token}\").";
                return false;
            }

            parsed.Add(resolved);
        }

        directions = parsed;
        canonicalText = string.Join(",", parsed.Select(static d => d.Degrees.ToString(CultureInfo.InvariantCulture)));
        error = string.Empty;
        return true;
    }

    public static bool TryResolveRoi(
        GlcmTextureParameters parameters,
        int imageWidth,
        int imageHeight,
        out GlcmTextureRoiRect resolvedRoi,
        out string error) =>
        TryResolveRoi(
            parameters.RoiX,
            parameters.RoiY,
            parameters.RoiW,
            parameters.RoiH,
            imageWidth,
            imageHeight,
            out resolvedRoi,
            out error);

    public static bool TryResolveRoi(
        int roiX,
        int roiY,
        int roiW,
        int roiH,
        int imageWidth,
        int imageHeight,
        out GlcmTextureRoiRect resolvedRoi,
        out string error)
    {
        resolvedRoi = default;

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            error = $"Image dimensions ({imageWidth}x{imageHeight}) must be positive.";
            return false;
        }

        if (roiX < 0 || roiY < 0 || roiW < 0 || roiH < 0)
        {
            error = $"ROI parameters must be non-negative (received X={roiX}, Y={roiY}, W={roiW}, H={roiH}).";
            return false;
        }

        if (roiX >= imageWidth || roiY >= imageHeight)
        {
            error =
                $"ROI is invalid: origin ({roiX}, {roiY}) lies outside image bounds ({imageWidth}x{imageHeight}).";
            return false;
        }

        var maxWidth = imageWidth - roiX;
        var maxHeight = imageHeight - roiY;
        var width = roiW == 0 ? maxWidth : Math.Min(roiW, maxWidth);
        var height = roiH == 0 ? maxHeight : Math.Min(roiH, maxHeight);

        if (width <= 0 || height <= 0)
        {
            error = $"ROI is invalid: resolved extent ({width}x{height}) must be positive.";
            return false;
        }

        resolvedRoi = new GlcmTextureRoiRect(roiX, roiY, width, height);
        error = string.Empty;
        return true;
    }

    public static bool TryValidateDirectionSet(
        IReadOnlyList<GlcmDirection>? directions,
        out string error)
    {
        if (directions is null || directions.Count == 0)
        {
            error = "At least one GLCM sampling direction is required.";
            return false;
        }

        var seenDirections = new HashSet<GlcmDirection>();
        var seenDegrees = new HashSet<int>();
        foreach (var dir in directions)
        {
            if (dir.Dx == 0 && dir.Dy == 0)
            {
                error = $"GLCM direction {dir} has a zero displacement vector (0, 0).";
                return false;
            }

            if (!seenDirections.Add(dir) || !seenDegrees.Add(dir.Degrees))
            {
                error = $"Duplicate GLCM direction '{dir}' is not permitted.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static bool TryValidateSamplingGeometry(
        int width,
        int height,
        int distance,
        IReadOnlyList<GlcmDirection>? directions,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = $"ROI dimensions ({width}x{height}) must be positive.";
            return false;
        }

        if (distance < MinDistance)
        {
            error = $"Distance ({distance}) must be >= {MinDistance}.";
            return false;
        }

        if (!TryValidateDirectionSet(directions, out error))
        {
            return false;
        }

        foreach (var dir in directions!)
        {
            var absStepX = Math.Abs((long)dir.Dx * distance);
            var absStepY = Math.Abs((long)dir.Dy * distance);
            if (absStepX >= width || absStepY >= height)
            {
                error =
                    $"ROI size ({width}x{height}) is too small for Distance={distance} along direction {dir.Degrees}° " +
                    $"(offset=({(long)dir.Dx * distance}, {(long)dir.Dy * distance}) yields 0 valid co-occurrence pixel pairs).";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static byte[] QuantizeUInt8(
        ReadOnlySpan<byte> samples,
        int levels,
        GlcmTextureQuantizationMode mode = GlcmTextureQuantizationMode.FixedFullScale)
    {
        ValidateLevelsArgument(levels);
        var quantized = new byte[samples.Length];
        if (samples.IsEmpty)
        {
            return quantized;
        }

        if (mode == GlcmTextureQuantizationMode.FixedFullScale)
        {
            for (var idx = 0; idx < samples.Length; idx++)
            {
                var q = (int)(((long)samples[idx] * levels) >> 8);
                quantized[idx] = (byte)Math.Clamp(q, 0, levels - 1);
            }

            return quantized;
        }

        byte min = samples[0];
        byte max = samples[0];
        for (var idx = 1; idx < samples.Length; idx++)
        {
            var v = samples[idx];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        if (max <= min)
        {
            return quantized;
        }

        var span = (double)(max - min);
        for (var idx = 0; idx < samples.Length; idx++)
        {
            var norm = Math.Clamp((samples[idx] - min) / span, 0.0, 1.0);
            var q = (int)Math.Floor(norm * levels);
            quantized[idx] = (byte)Math.Clamp(q, 0, levels - 1);
        }

        return quantized;
    }

    public static byte[] QuantizeUInt16(
        ReadOnlySpan<ushort> samples,
        int levels,
        GlcmTextureQuantizationMode mode = GlcmTextureQuantizationMode.FixedFullScale)
    {
        ValidateLevelsArgument(levels);
        var quantized = new byte[samples.Length];
        if (samples.IsEmpty)
        {
            return quantized;
        }

        if (mode == GlcmTextureQuantizationMode.FixedFullScale)
        {
            for (var idx = 0; idx < samples.Length; idx++)
            {
                var q = (int)(((long)samples[idx] * levels) >> 16);
                quantized[idx] = (byte)Math.Clamp(q, 0, levels - 1);
            }

            return quantized;
        }

        ushort min = samples[0];
        ushort max = samples[0];
        for (var idx = 1; idx < samples.Length; idx++)
        {
            var v = samples[idx];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        if (max <= min)
        {
            return quantized;
        }

        var span = (double)(max - min);
        for (var idx = 0; idx < samples.Length; idx++)
        {
            var norm = Math.Clamp((samples[idx] - min) / span, 0.0, 1.0);
            var q = (int)Math.Floor(norm * levels);
            quantized[idx] = (byte)Math.Clamp(q, 0, levels - 1);
        }

        return quantized;
    }

    public static bool TryQuantizeFloat32(
        ReadOnlySpan<float> samples,
        int levels,
        out byte[] quantized,
        out string error)
    {
        if (levels < MinLevels || levels > MaxLevels)
        {
            quantized = Array.Empty<byte>();
            error = $"Levels ({levels}) must be within [{MinLevels}, {MaxLevels}].";
            return false;
        }

        if (samples.IsEmpty)
        {
            quantized = Array.Empty<byte>();
            error = string.Empty;
            return true;
        }

        var first = samples[0];
        if (!float.IsFinite(first))
        {
            quantized = Array.Empty<byte>();
            error = "IMAGE_NONFINITE_INPUT: Input CV_32F buffer contains NaN or Infinity at index 0.";
            return false;
        }

        var min = first;
        var max = first;
        for (var idx = 1; idx < samples.Length; idx++)
        {
            var v = samples[idx];
            if (!float.IsFinite(v))
            {
                quantized = Array.Empty<byte>();
                error = $"IMAGE_NONFINITE_INPUT: Input CV_32F buffer contains NaN or Infinity at index {idx}.";
                return false;
            }

            if (v < min) min = v;
            if (v > max) max = v;
        }

        quantized = new byte[samples.Length];
        if (max <= min)
        {
            error = string.Empty;
            return true;
        }

        var minD = (double)min;
        var span = (double)max - minD;
        if (!double.IsFinite(span) || span <= 0.0)
        {
            error = string.Empty;
            return true;
        }

        for (var idx = 0; idx < samples.Length; idx++)
        {
            var norm = Math.Clamp(((double)samples[idx] - minD) / span, 0.0, 1.0);
            var q = (int)Math.Floor(norm * levels);
            quantized[idx] = (byte)Math.Clamp(q, 0, levels - 1);
        }

        error = string.Empty;
        return true;
    }

    public static bool TryComputeFromUInt8(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int levels,
        int distance,
        IReadOnlyList<GlcmDirection>? directions,
        bool symmetric,
        bool normalize,
        out GlcmTextureComputationResult result,
        out string error,
        GlcmTextureQuantizationMode quantizationMode = GlcmTextureQuantizationMode.FixedFullScale)
    {
        result = default;
        var activeDirections = directions ?? GetDefaultDirections();
        if (!TryValidateBufferAndArguments(pixels.Length, width, height, levels, distance, activeDirections, out error))
        {
            return false;
        }

        var quantized = QuantizeUInt8(pixels, levels, quantizationMode);
        return TryComputeFromValidatedQuantized(
            quantized,
            width,
            height,
            levels,
            distance,
            activeDirections,
            symmetric,
            normalize,
            out result,
            out error);
    }

    public static bool TryComputeFromUInt16(
        ReadOnlySpan<ushort> pixels,
        int width,
        int height,
        int levels,
        int distance,
        IReadOnlyList<GlcmDirection>? directions,
        bool symmetric,
        bool normalize,
        out GlcmTextureComputationResult result,
        out string error,
        GlcmTextureQuantizationMode quantizationMode = GlcmTextureQuantizationMode.FixedFullScale)
    {
        result = default;
        var activeDirections = directions ?? GetDefaultDirections();
        if (!TryValidateBufferAndArguments(pixels.Length, width, height, levels, distance, activeDirections, out error))
        {
            return false;
        }

        var quantized = QuantizeUInt16(pixels, levels, quantizationMode);
        return TryComputeFromValidatedQuantized(
            quantized,
            width,
            height,
            levels,
            distance,
            activeDirections,
            symmetric,
            normalize,
            out result,
            out error);
    }

    public static bool TryComputeFromFloat32(
        ReadOnlySpan<float> pixels,
        int width,
        int height,
        int levels,
        int distance,
        IReadOnlyList<GlcmDirection>? directions,
        bool symmetric,
        bool normalize,
        out GlcmTextureComputationResult result,
        out string error)
    {
        result = default;
        var activeDirections = directions ?? GetDefaultDirections();
        if (!TryValidateBufferAndArguments(pixels.Length, width, height, levels, distance, activeDirections, out error))
        {
            return false;
        }

        if (!TryQuantizeFloat32(pixels, levels, out var quantized, out error))
        {
            return false;
        }

        return TryComputeFromValidatedQuantized(
            quantized,
            width,
            height,
            levels,
            distance,
            activeDirections,
            symmetric,
            normalize,
            out result,
            out error);
    }

    public static bool TryComputeFromQuantizedLevels(
        ReadOnlySpan<byte> quantized,
        int width,
        int height,
        int levels,
        int distance,
        IReadOnlyList<GlcmDirection>? directions,
        bool symmetric,
        bool normalize,
        out GlcmTextureComputationResult result,
        out string error)
    {
        result = default;
        var activeDirections = directions ?? GetDefaultDirections();
        if (!TryValidateBufferAndArguments(quantized.Length, width, height, levels, distance, activeDirections, out error))
        {
            return false;
        }

        for (var idx = 0; idx < quantized.Length; idx++)
        {
            if (quantized[idx] >= levels)
            {
                error =
                    $"Quantized level {quantized[idx]} at index {idx} exceeds the configured range [0, {levels - 1}].";
                return false;
            }
        }

        return TryComputeFromValidatedQuantized(
            quantized,
            width,
            height,
            levels,
            distance,
            activeDirections,
            symmetric,
            normalize,
            out result,
            out error);
    }

    private static bool TryComputeFromValidatedQuantized(
        ReadOnlySpan<byte> quantized,
        int width,
        int height,
        int levels,
        int distance,
        IReadOnlyList<GlcmDirection> directions,
        bool symmetric,
        bool normalize,
        out GlcmTextureComputationResult result,
        out string error)
    {
        var perDirection = new Dictionary<GlcmDirection, GlcmFeatures>(directions.Count);
        var analyses = new List<GlcmTextureDirectionAnalysis>(directions.Count);

        double sumContrast = 0.0;
        double sumCorrelation = 0.0;
        double sumEnergy = 0.0;
        double sumHomogeneity = 0.0;
        double sumEntropy = 0.0;

        foreach (var dir in directions)
        {
            var analysis = ComputeDirectionAnalysis(
                quantized,
                width,
                height,
                levels,
                distance,
                dir,
                symmetric,
                normalize);

            perDirection[dir] = analysis.Features;
            analyses.Add(analysis);

            sumContrast += analysis.Features.Contrast;
            sumCorrelation += analysis.Features.Correlation;
            sumEnergy += analysis.Features.Energy;
            sumHomogeneity += analysis.Features.Homogeneity;
            sumEntropy += analysis.Features.Entropy;
        }

        var count = directions.Count;
        var meanContrast = Math.Max(0.0, sumContrast / count);
        var meanCorrelation = NormalizeZero(Math.Clamp(sumCorrelation / count, -1.0, 1.0));
        var meanEnergy = normalize
            ? Math.Clamp(sumEnergy / count, 0.0, 1.0)
            : Math.Max(0.0, sumEnergy / count);
        var meanHomogeneity = normalize
            ? Math.Clamp(sumHomogeneity / count, 0.0, 1.0)
            : Math.Max(0.0, sumHomogeneity / count);
        var meanEntropy = Math.Max(0.0, sumEntropy / count);

        var mean = new GlcmFeatures(
            Contrast: meanContrast,
            Correlation: meanCorrelation,
            Energy: meanEnergy,
            Homogeneity: meanHomogeneity,
            Entropy: meanEntropy);

        result = new GlcmTextureComputationResult(
            Mean: mean,
            PerDirection: perDirection,
            DirectionAnalyses: analyses,
            Levels: levels,
            Distance: distance,
            Symmetric: symmetric,
            Normalize: normalize);
        error = string.Empty;
        return true;
    }

    private static GlcmTextureDirectionAnalysis ComputeDirectionAnalysis(
        ReadOnlySpan<byte> quantized,
        int width,
        int height,
        int levels,
        int distance,
        GlcmDirection dir,
        bool symmetric,
        bool normalize)
    {
        var stepX = dir.Dx * distance;
        var stepY = dir.Dy * distance;

        var yStart = Math.Max(0, -stepY);
        var yEnd = Math.Min(height, height - stepY);
        var xStart = Math.Max(0, -stepX);
        var xEnd = Math.Min(width, width - stepX);

        var asymCounts = new long[levels * levels];
        long pairCount = 0;

        for (var y = yStart; y < yEnd; y++)
        {
            var srcRowOffset = y * width;
            var dstRowOffset = (y + stepY) * width + stepX;
            for (var x = xStart; x < xEnd; x++)
            {
                var i = quantized[srcRowOffset + x];
                var j = quantized[dstRowOffset + x];
                asymCounts[(i * levels) + j]++;
            }

            pairCount += xEnd - xStart;
        }

        if (pairCount <= 0)
        {
            throw new InvalidOperationException(
                $"Direction {dir.Degrees}° produced 0 valid co-occurrence pairs on ROI ({width}x{height}) with Distance={distance}.");
        }

        var totalWeight = symmetric ? (2L * pairCount) : pairCount;
        var counts = new long[levels * levels];
        var rowCounts = new long[levels];
        var colCounts = new long[levels];

        for (var i = 0; i < levels; i++)
        {
            var rowBase = i * levels;
            long rowSum = 0;
            for (var j = 0; j < levels; j++)
            {
                var c = symmetric
                    ? asymCounts[rowBase + j] + asymCounts[(j * levels) + i]
                    : asymCounts[rowBase + j];
                counts[rowBase + j] = c;
                rowSum += c;
                colCounts[j] += c;
            }

            rowCounts[i] = rowSum;
        }

        var activeRowBins = 0;
        var soleRowBin = 0;
        var activeColBins = 0;
        var soleColBin = 0;

        var px = new double[levels];
        var py = new double[levels];
        double mux = 0.0;
        double muy = 0.0;

        for (var i = 0; i < levels; i++)
        {
            if (rowCounts[i] > 0)
            {
                activeRowBins++;
                soleRowBin = i;
                var pRow = (double)rowCounts[i] / totalWeight;
                px[i] = pRow;
                mux += i * pRow;
            }

            if (colCounts[i] > 0)
            {
                activeColBins++;
                soleColBin = i;
                var pCol = (double)colCounts[i] / totalWeight;
                py[i] = pCol;
                muy += i * pCol;
            }
        }

        if (activeRowBins == 1)
        {
            mux = soleRowBin;
        }

        if (activeColBins == 1)
        {
            muy = soleColBin;
        }

        double sigx2 = 0.0;
        double sigy2 = 0.0;
        if (activeRowBins > 1)
        {
            for (var i = 0; i < levels; i++)
            {
                if (rowCounts[i] <= 0)
                {
                    continue;
                }

                var dxm = i - mux;
                sigx2 += (dxm * dxm) * px[i];
            }
        }

        if (activeColBins > 1)
        {
            for (var j = 0; j < levels; j++)
            {
                if (colCounts[j] <= 0)
                {
                    continue;
                }

                var dym = j - muy;
                sigy2 += (dym * dym) * py[j];
            }
        }

        var matrix = new double[levels, levels];
        double contrast = 0.0;
        double energy = 0.0;
        double homogeneity = 0.0;
        double entropy = 0.0;
        double corrNumer = 0.0;

        for (var i = 0; i < levels; i++)
        {
            var rowBase = i * levels;
            var di = i - mux;
            for (var j = 0; j < levels; j++)
            {
                var c = counts[rowBase + j];
                if (c <= 0)
                {
                    continue;
                }

                var p = (double)c / totalWeight;
                var m = normalize ? p : (double)c;
                matrix[i, j] = m;

                var diff = i - j;
                var absDiff = Math.Abs(diff);
                contrast += (double)(diff * diff) * m;
                energy += m * m;
                homogeneity += m / (1.0 + absDiff);

                // Strict limit lim_{p -> 0+} p*ln(p) = 0 and 1*ln(1) = 0 (never negative entropy).
                if (c < totalWeight && p > 0.0)
                {
                    entropy -= p * Math.Log(p);
                }

                corrNumer += (di * (j - muy)) * p;
            }
        }

        double correlation;
        if (activeRowBins <= 1 || activeColBins <= 1 || sigx2 <= 0.0 || sigy2 <= 0.0)
        {
            correlation = 0.0;
        }
        else
        {
            var denom = Math.Sqrt(sigx2) * Math.Sqrt(sigy2);
            correlation = denom <= 0.0
                ? 0.0
                : NormalizeZero(Math.Clamp(corrNumer / denom, -1.0, 1.0));
        }

        contrast = Math.Max(0.0, contrast);
        energy = normalize ? Math.Clamp(energy, 0.0, 1.0) : Math.Max(0.0, energy);
        homogeneity = normalize ? Math.Clamp(homogeneity, 0.0, 1.0) : Math.Max(0.0, homogeneity);
        entropy = Math.Max(0.0, entropy);

        var features = new GlcmFeatures(
            Contrast: contrast,
            Correlation: correlation,
            Energy: energy,
            Homogeneity: homogeneity,
            Entropy: entropy);

        return new GlcmTextureDirectionAnalysis(
            Direction: dir,
            Features: features,
            OrderedPairCount: pairCount,
            MatrixWeightSum: normalize ? 1.0 : totalWeight,
            Matrix: matrix);
    }

    private static bool TryValidateBufferAndArguments(
        int bufferLength,
        int width,
        int height,
        int levels,
        int distance,
        IReadOnlyList<GlcmDirection> directions,
        out string error)
    {
        if (levels < MinLevels || levels > MaxLevels)
        {
            error = $"Levels ({levels}) must be within [{MinLevels}, {MaxLevels}].";
            return false;
        }

        if (!TryValidateSamplingGeometry(width, height, distance, directions, out error))
        {
            return false;
        }

        var expectedCount = (long)width * height;
        if (expectedCount != bufferLength)
        {
            error =
                $"Pixel buffer length ({bufferLength}) does not match width * height ({width} * {height} = {expectedCount}).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static void ValidateLevelsArgument(int levels)
    {
        if (levels < MinLevels || levels > MaxLevels)
        {
            throw new ArgumentOutOfRangeException(
                nameof(levels),
                levels,
                $"Levels must be within [{MinLevels}, {MaxLevels}].");
        }
    }

    private static bool TryParseDirectionsParameter(
        Operator @operator,
        string paramName,
        out IReadOnlyList<GlcmDirection> directions,
        out string canonicalText,
        out string error)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return TryParseDirections(DefaultDirectionsDeg, out directions, out canonicalText, out error);
        }

        if (raw is string text)
        {
            return TryParseDirections(text, out directions, out canonicalText, out error);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } jsonString)
        {
            return TryParseDirections(jsonString.GetString(), out directions, out canonicalText, out error);
        }

        directions = Array.Empty<GlcmDirection>();
        canonicalText = string.Empty;
        error = $"Parameter '{paramName}' must be a comma-separated integer angle string.";
        return false;
    }

    private static bool TryParseStrictIntParameter(
        Operator @operator,
        string paramName,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string error)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        if (raw is bool or JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            value = default;
            error = $"Parameter '{paramName}' must be an integer, not a boolean.";
            return false;
        }

        bool parsedOk;
        int parsedValue = default;
        switch (raw)
        {
            case int i:
                parsedValue = i;
                parsedOk = true;
                break;
            case short s16:
                parsedValue = s16;
                parsedOk = true;
                break;
            case sbyte s8:
                parsedValue = s8;
                parsedOk = true;
                break;
            case byte u8:
                parsedValue = u8;
                parsedOk = true;
                break;
            case ushort u16:
                parsedValue = u16;
                parsedOk = true;
                break;
            case long i64 when i64 is >= int.MinValue and <= int.MaxValue:
                parsedValue = (int)i64;
                parsedOk = true;
                break;
            case uint u32 when u32 <= int.MaxValue:
                parsedValue = (int)u32;
                parsedOk = true;
                break;
            case ulong u64 when u64 <= int.MaxValue:
                parsedValue = (int)u64;
                parsedOk = true;
                break;
            case float f32:
                parsedOk = TryConvertExactIntegralDouble(f32, out parsedValue);
                break;
            case double f64:
                parsedOk = TryConvertExactIntegralDouble(f64, out parsedValue);
                break;
            case decimal dec:
                parsedOk = TryConvertExactIntegralDecimal(dec, out parsedValue);
                break;
            case string str:
                parsedOk = TryParseStrictIntegralString(str, out parsedValue);
                break;
            case JsonElement { ValueKind: JsonValueKind.Number } jsonNum:
                if (jsonNum.TryGetInt32(out parsedValue))
                {
                    parsedOk = true;
                }
                else if (jsonNum.TryGetDecimal(out var jsonDec))
                {
                    parsedOk = TryConvertExactIntegralDecimal(jsonDec, out parsedValue);
                }
                else if (jsonNum.TryGetDouble(out var jsonDbl))
                {
                    parsedOk = TryConvertExactIntegralDouble(jsonDbl, out parsedValue);
                }
                else
                {
                    parsedOk = false;
                }
                break;
            case JsonElement { ValueKind: JsonValueKind.String } jsonStr:
                parsedOk = TryParseStrictIntegralString(jsonStr.GetString() ?? string.Empty, out parsedValue);
                break;
            default:
                parsedOk = false;
                break;
        }

        if (!parsedOk)
        {
            value = default;
            error = $"Parameter '{paramName}' has an invalid integer value.";
            return false;
        }

        if (parsedValue < min || parsedValue > max)
        {
            value = default;
            error = max == int.MaxValue
                ? $"Parameter '{paramName}' ({parsedValue}) must be >= {min}."
                : $"Parameter '{paramName}' ({parsedValue}) must be within [{min}, {max}].";
            return false;
        }

        value = parsedValue;
        error = string.Empty;
        return true;
    }

    private static bool TryParseStrictBoolParameter(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value,
        out string error)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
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
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                error = string.Empty;
                return true;
            case string str when bool.TryParse(str.Trim(), out var parsedBool):
                value = parsedBool;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } jsonStr
                when bool.TryParse((jsonStr.GetString() ?? string.Empty).Trim(), out var parsedJsonBool):
                value = parsedJsonBool;
                error = string.Empty;
                return true;
            default:
                value = default;
                error = $"Parameter '{paramName}' must be a boolean ('true' or 'false').";
                return false;
        }
    }

    private static bool TryParseStrictIntegralToken(string token, out int result) =>
        int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0)
        {
            result = default;
            return false;
        }

        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        const NumberStyles strictFloatStyle =
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (decimal.TryParse(trimmed, strictFloatStyle, CultureInfo.InvariantCulture, out var asDecimal))
        {
            return TryConvertExactIntegralDecimal(asDecimal, out result);
        }

        result = default;
        return false;
    }

    private static bool TryConvertExactIntegralDecimal(decimal candidate, out int result)
    {
        if (candidate == decimal.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static double NormalizeZero(double v) => v == 0.0 ? 0.0 : v;

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters
            .FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?
            .Value;
}

public sealed class GlcmTextureExactImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [GlcmTextureCore.DepthCv8U, GlcmTextureCore.DepthCv16U, GlcmTextureCore.DepthCv32F];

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
                var isSingleChannel = ch == 1;
                var isFloat = depth == GlcmTextureCore.DepthCv32F;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) ROI inputs are quantized directly to [0, Levels-1] without intermediate 8-bit staircase truncation.",
                    ImageContractAdmission.Allowed,
                    isSingleChannel
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isSingleChannel
                        ? "Single-channel ROI is quantized in a single step (CV_8U [0,256), CV_16U [0,65536), CV_32F finite ROI affine span) directly to [0, Levels-1]."
                        : "C3 converts via BGR2GRAY and C4 converts via BGRA2GRAY at native bit depth, followed by direct single-step quantization to [0, Levels-1].",
                    "No image output; emits double-precision Haralick scalar features and PerDirection dictionary.",
                    depth switch
                    {
                        GlcmTextureCore.DepthCv8U => "Fixed 8-bit full-scale domain [0, 256) mapped directly to [0, Levels-1].",
                        GlcmTextureCore.DepthCv16U => "Fixed 16-bit full-scale domain [0, 65536) mapped directly to [0, Levels-1] without intermediate CV_8U conversion.",
                        _ => "Finite 32-bit float ROI affine span mapped in one double-precision step to [0, Levels-1] (constant flat ROI maps deterministically to bin 0)."
                    },
                    isFloat
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloat
                        ? "IMAGE_NONFINITE_INPUT"
                        : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; GlcmTexture requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths do not have a verified grayscale conversion and quantization contract for GLCM co-occurrence counting.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            AllowedDepths,
            "Exact support is declared for CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) images.",
            "C3/C4 convert to single-channel grayscale via BGR2GRAY/BGRA2GRAY at native bit depth, then quantize directly to [0, Levels-1] without intermediate 8-bit truncation.",
            "No image output; outputs five double-precision Haralick scalar ports and PerDirection dictionary.",
            "Direct quantization to [0, Levels-1] from native CV_8U [0, 256), native CV_16U [0, 65536), or finite CV_32F ROI affine span.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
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
            "No output; rejected before native OpenCV conversion or GLCM co-occurrence counting.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
