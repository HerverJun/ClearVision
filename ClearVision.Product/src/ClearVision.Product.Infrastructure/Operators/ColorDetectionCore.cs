using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ColorDetectionAnalysisMode
{
    Average,
    Dominant,
    Range,
    HsvInspection,
    LabDeltaE
}

internal readonly record struct ColorDetectionRoi(int X, int Y, int Width, int Height);

internal readonly record struct BgrByteSample(byte B, byte G, byte R);

internal readonly record struct DominantColorCluster(
    int Rank,
    double Percentage,
    double B,
    double G,
    double R,
    string Hex);

internal readonly record struct DominantColorBarLayout(
    int X,
    int Y,
    int Width,
    int Height,
    byte B,
    byte G,
    byte R);

internal readonly record struct WhiteBalanceEvaluation(
    string Status,
    double Deviation,
    double MeanB,
    double MeanG,
    double MeanR);

internal sealed record ColorDetectionParameters(
    ColorDetectionAnalysisMode Mode,
    string CanonicalMode,
    string CanonicalColorSpace,
    int RoiX,
    int RoiY,
    int RoiW,
    int RoiH,
    double WhiteBalanceTolerance,
    int HueLow,
    int HueHigh,
    int SatLow,
    int SatHigh,
    int ValLow,
    int ValHigh,
    int DominantK,
    string CanonicalDeltaEMethod);

internal static class ColorDetectionCore
{
    internal const int MaxDominantSampleSide = 64;
    internal const int DefaultDominantMaxIterations = 20;
    private const string MissingCompleteReferencePrefix =
        "LabDeltaE mode requires a complete reference color";

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryResolveParameters(@operator, out var parameters, out var error))
        {
            return ValidationResult.Invalid(error);
        }

        if (parameters.Mode == ColorDetectionAnalysisMode.LabDeltaE &&
            !ValidateOptionalParameterReference(@operator, out var refError))
        {
            return ValidationResult.Invalid(refError);
        }

        return ValidationResult.Valid();
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out ColorDetectionParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;
        error = string.Empty;

        if (!TryResolveAnalysisMode(@operator, out var mode, out var canonicalMode, out error))
        {
            return false;
        }

        if (!TryReadRoiParameters(@operator, out var roiX, out var roiY, out var roiW, out var roiH, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "WhiteBalanceTolerance", 12.0, out var whiteBalanceTolerance) ||
            whiteBalanceTolerance is < 0.0 or > 255.0)
        {
            error = "WhiteBalanceTolerance must be a finite number within [0, 255]";
            return false;
        }

        var canonicalColorSpace = "HSV";
        int hueLow = 0, hueHigh = 180, satLow = 50, satHigh = 255, valLow = 50, valHigh = 255;
        var dominantK = 3;
        var canonicalDeltaEMethod = "CIEDE2000";

        switch (mode)
        {
            case ColorDetectionAnalysisMode.Average:
                if (!TryResolveColorSpace(@operator, out canonicalColorSpace, out error))
                {
                    return false;
                }

                break;

            case ColorDetectionAnalysisMode.Dominant:
                canonicalColorSpace = "BGR";
                if (!TryReadStrictIntParam(@operator, "DominantK", 3, out dominantK) ||
                    dominantK is < 1 or > 10)
                {
                    error = "DominantK must be an integer within [1, 10]";
                    return false;
                }

                break;

            case ColorDetectionAnalysisMode.Range:
                if (!TryResolveColorSpace(@operator, out canonicalColorSpace, out error))
                {
                    return false;
                }

                if (!TryReadRangeThresholds(
                        @operator,
                        isHsvDomain: string.Equals(canonicalColorSpace, "HSV", StringComparison.Ordinal),
                        out hueLow,
                        out hueHigh,
                        out satLow,
                        out satHigh,
                        out valLow,
                        out valHigh,
                        out error))
                {
                    return false;
                }

                break;

            case ColorDetectionAnalysisMode.HsvInspection:
                canonicalColorSpace = "HSV";
                if (!TryReadRangeThresholds(
                        @operator,
                        isHsvDomain: true,
                        out hueLow,
                        out hueHigh,
                        out satLow,
                        out satHigh,
                        out valLow,
                        out valHigh,
                        out error))
                {
                    return false;
                }

                break;

            case ColorDetectionAnalysisMode.LabDeltaE:
                canonicalColorSpace = "Lab";
                if (!TryResolveDeltaEMethod(@operator, out canonicalDeltaEMethod, out error))
                {
                    return false;
                }

                break;
        }

        parameters = new ColorDetectionParameters(
            mode,
            canonicalMode,
            canonicalColorSpace,
            roiX,
            roiY,
            roiW,
            roiH,
            whiteBalanceTolerance,
            hueLow,
            hueHigh,
            satLow,
            satHigh,
            valLow,
            valHigh,
            dominantK,
            canonicalDeltaEMethod);
        return true;
    }

    public static bool TryResolveAnalysisMode(
        Operator @operator,
        out ColorDetectionAnalysisMode mode,
        out string canonicalMode,
        out string error)
    {
        mode = ColorDetectionAnalysisMode.Average;
        canonicalMode = "Average";
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "AnalysisMode", out var rawMode))
        {
            return true;
        }

        if (rawMode is not string && rawMode is not JsonElement { ValueKind: JsonValueKind.String })
        {
            error = "AnalysisMode must be Average, Dominant, Range, HsvInspection or LabDeltaE";
            return false;
        }

        var text = ExtractRawString(rawMode)?.Trim();
        if (string.Equals(text, "Average", StringComparison.OrdinalIgnoreCase))
        {
            mode = ColorDetectionAnalysisMode.Average;
            canonicalMode = "Average";
            return true;
        }

        if (string.Equals(text, "Dominant", StringComparison.OrdinalIgnoreCase))
        {
            mode = ColorDetectionAnalysisMode.Dominant;
            canonicalMode = "Dominant";
            return true;
        }

        if (string.Equals(text, "Range", StringComparison.OrdinalIgnoreCase))
        {
            mode = ColorDetectionAnalysisMode.Range;
            canonicalMode = "Range";
            return true;
        }

        if (string.Equals(text, "HsvInspection", StringComparison.OrdinalIgnoreCase))
        {
            mode = ColorDetectionAnalysisMode.HsvInspection;
            canonicalMode = "HsvInspection";
            return true;
        }

        if (string.Equals(text, "LabDeltaE", StringComparison.OrdinalIgnoreCase))
        {
            mode = ColorDetectionAnalysisMode.LabDeltaE;
            canonicalMode = "LabDeltaE";
            return true;
        }

        error = "AnalysisMode must be Average, Dominant, Range, HsvInspection or LabDeltaE";
        return false;
    }

    public static bool TryResolveColorSpace(Operator @operator, out string canonicalColorSpace, out string error)
    {
        canonicalColorSpace = "HSV";
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "ColorSpace", out var rawColorSpace))
        {
            return true;
        }

        if (rawColorSpace is not string && rawColorSpace is not JsonElement { ValueKind: JsonValueKind.String })
        {
            error = "ColorSpace must be HSV or Lab";
            return false;
        }

        var text = ExtractRawString(rawColorSpace)?.Trim();
        if (string.Equals(text, "HSV", StringComparison.OrdinalIgnoreCase))
        {
            canonicalColorSpace = "HSV";
            return true;
        }

        if (string.Equals(text, "Lab", StringComparison.OrdinalIgnoreCase))
        {
            canonicalColorSpace = "Lab";
            return true;
        }

        error = "ColorSpace must be HSV or Lab";
        return false;
    }

    public static bool TryResolveDeltaEMethod(Operator @operator, out string canonicalMethod, out string error)
    {
        canonicalMethod = "CIEDE2000";
        error = string.Empty;

        if (!HasExplicitParameterValue(@operator, "DeltaEMethod", out var rawMethod))
        {
            return true;
        }

        if (rawMethod is not string && rawMethod is not JsonElement { ValueKind: JsonValueKind.String })
        {
            error = "DeltaEMethod must be CIE76 or CIEDE2000";
            return false;
        }

        var text = ExtractRawString(rawMethod)?.Trim();
        if (string.Equals(text, "CIE76", StringComparison.OrdinalIgnoreCase))
        {
            canonicalMethod = "CIE76";
            return true;
        }

        if (string.Equals(text, "CIEDE2000", StringComparison.OrdinalIgnoreCase))
        {
            canonicalMethod = "CIEDE2000";
            return true;
        }

        error = "DeltaEMethod must be CIE76 or CIEDE2000";
        return false;
    }

    public static bool TryReadRoiParameters(
        Operator @operator,
        out int roiX,
        out int roiY,
        out int roiW,
        out int roiH,
        out string error)
    {
        roiX = roiY = roiW = roiH = 0;
        error = string.Empty;

        if (!TryReadStrictIntParam(@operator, "RoiX", 0, out roiX) ||
            !TryReadStrictIntParam(@operator, "RoiY", 0, out roiY) ||
            !TryReadStrictIntParam(@operator, "RoiW", 0, out roiW) ||
            !TryReadStrictIntParam(@operator, "RoiH", 0, out roiH))
        {
            error = "RoiX/RoiY/RoiW/RoiH must be valid integers";
            return false;
        }

        if (roiW < 0 || roiH < 0)
        {
            error = "RoiW/RoiH must be >= 0";
            return false;
        }

        return true;
    }

    public static bool TryClipRoi(
        int x,
        int y,
        int w,
        int h,
        int imageWidth,
        int imageHeight,
        out ColorDetectionRoi roi,
        out string error)
    {
        roi = default;
        if (w < 0 || h < 0)
        {
            error = "RoiW/RoiH must be >= 0";
            return false;
        }

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            error = "Image dimensions are invalid.";
            return false;
        }

        var left = Math.Max(0, x);
        var top = Math.Max(0, y);
        var right = w == 0 ? imageWidth : Math.Min(imageWidth, (long)x + w);
        var bottom = h == 0 ? imageHeight : Math.Min(imageHeight, (long)y + h);
        if (right <= left || bottom <= top)
        {
            error = "ROI is invalid.";
            return false;
        }

        roi = new ColorDetectionRoi(left, top, (int)(right - left), (int)(bottom - top));
        error = string.Empty;
        return true;
    }

    public static bool TryResolveReferenceLab(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out CieLab referenceLab,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        referenceLab = default;
        error = string.Empty;

        if (inputs != null &&
            inputs.TryGetValue("ReferenceColor", out var referenceObj) &&
            !IsNullOrJsonNull(referenceObj))
        {
            // Explicit non-null ReferenceColor input must be complete and finite;
            // never fall back to RefL/RefA/RefB parameters if malformed or incomplete.
            return TryParseExplicitReferenceInput(referenceObj!, out referenceLab, out error);
        }

        var hasL = HasExplicitParameterValue(@operator, "RefL", out var rawL);
        var hasA = HasExplicitParameterValue(@operator, "RefA", out var rawA);
        var hasB = HasExplicitParameterValue(@operator, "RefB", out var rawB);

        if (!hasL || !hasA || !hasB)
        {
            error = $"{MissingCompleteReferencePrefix} (ReferenceColor or RefL/RefA/RefB).";
            return false;
        }

        if (!TryParseStrictDouble(rawL, out var refL) ||
            !TryParseStrictDouble(rawA, out var refA) ||
            !TryParseStrictDouble(rawB, out var refB))
        {
            error = $"{MissingCompleteReferencePrefix}: RefL, RefA, and RefB must all be finite numbers.";
            return false;
        }

        referenceLab = new CieLab(refL, refA, refB);
        return true;
    }

    public static (int Width, int Height) ComputeDownsampleDimensions(
        int roiWidth,
        int roiHeight,
        int maxSide = MaxDominantSampleSide)
    {
        if (roiWidth <= 0 || roiHeight <= 0)
        {
            return (0, 0);
        }

        var clampedMax = Math.Max(1, maxSide);
        return (Math.Min(clampedMax, roiWidth), Math.Min(clampedMax, roiHeight));
    }

    public static IReadOnlyList<DominantColorCluster> ExtractDominantColors(
        ReadOnlySpan<BgrByteSample> samples,
        int requestedK,
        int maxIterations = DefaultDominantMaxIterations)
    {
        if (samples.IsEmpty || requestedK <= 0)
        {
            return Array.Empty<DominantColorCluster>();
        }

        var totalSamples = samples.Length;
        var histogram = new Dictionary<int, int>(capacity: Math.Min(totalSamples, 256));
        for (var i = 0; i < totalSamples; i++)
        {
            var s = samples[i];
            var packedRgb = (s.R << 16) | (s.G << 8) | s.B;
            histogram[packedRgb] = histogram.TryGetValue(packedRgb, out var count) ? count + 1 : 1;
        }

        var unique = new WeightedBgrEntry[histogram.Count];
        var entryIndex = 0;
        foreach (var (packedRgb, weight) in histogram)
        {
            var r = (byte)((packedRgb >> 16) & 0xFF);
            var g = (byte)((packedRgb >> 8) & 0xFF);
            var b = (byte)(packedRgb & 0xFF);
            unique[entryIndex++] = new WeightedBgrEntry(b, g, r, packedRgb, weight);
        }

        // Deterministic canonical order: highest frequency first, tie-broken by descending packed RGB.
        Array.Sort(unique, static (left, right) =>
        {
            var weightCmp = right.Weight.CompareTo(left.Weight);
            return weightCmp != 0 ? weightCmp : right.PackedRgb.CompareTo(left.PackedRgb);
        });

        var effectiveK = Math.Min(requestedK, unique.Length);
        if (unique.Length <= requestedK)
        {
            var exactClusters = new DominantColorCluster[unique.Length];
            for (var i = 0; i < unique.Length; i++)
            {
                var u = unique[i];
                exactClusters[i] = new DominantColorCluster(
                    Rank: i + 1,
                    Percentage: (double)u.Weight / totalSamples,
                    B: u.B,
                    G: u.G,
                    R: u.R,
                    Hex: FormatHexColor(u.R, u.G, u.B));
            }

            return exactClusters;
        }

        // Deterministic weighted farthest-first seeding (exact 64-bit integer MAP of K-Means++ D^2 weighting).
        var centerB = new double[effectiveK];
        var centerG = new double[effectiveK];
        var centerR = new double[effectiveK];

        centerB[0] = unique[0].B;
        centerG[0] = unique[0].G;
        centerR[0] = unique[0].R;

        var minDistSq = new long[unique.Length];
        for (var i = 0; i < unique.Length; i++)
        {
            minDistSq[i] = ComputeSquaredDistanceInt(unique[i], unique[0]);
        }

        for (var c = 1; c < effectiveK; c++)
        {
            var bestIdx = 0;
            var bestScore = -1L;
            for (var i = 0; i < unique.Length; i++)
            {
                var score = (long)unique[i].Weight * minDistSq[i];
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            var chosen = unique[bestIdx];
            centerB[c] = chosen.B;
            centerG[c] = chosen.G;
            centerR[c] = chosen.R;

            for (var i = 0; i < unique.Length; i++)
            {
                var distSq = ComputeSquaredDistanceInt(unique[i], chosen);
                if (distSq < minDistSq[i])
                {
                    minDistSq[i] = distSq;
                }
            }
        }

        // Deterministic Lloyd iterations with exact 64-bit integer weighted centroid accumulation.
        var assignments = new int[unique.Length];
        Array.Fill(assignments, -1);
        var sumB = new long[effectiveK];
        var sumG = new long[effectiveK];
        var sumR = new long[effectiveK];
        var clusterWeights = new int[effectiveK];
        var iterations = Math.Max(1, maxIterations);

        for (var iter = 0; iter < iterations; iter++)
        {
            Array.Clear(sumB);
            Array.Clear(sumG);
            Array.Clear(sumR);
            Array.Clear(clusterWeights);
            var changed = false;

            for (var i = 0; i < unique.Length; i++)
            {
                var u = unique[i];
                var bestCluster = 0;
                var bestDist = ComputeSquaredDistanceDouble(u, centerB[0], centerG[0], centerR[0]);
                for (var c = 1; c < effectiveK; c++)
                {
                    var dist = ComputeSquaredDistanceDouble(u, centerB[c], centerG[c], centerR[c]);
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestCluster = c;
                    }
                }

                if (assignments[i] != bestCluster)
                {
                    assignments[i] = bestCluster;
                    changed = true;
                }

                sumB[bestCluster] += (long)u.Weight * u.B;
                sumG[bestCluster] += (long)u.Weight * u.G;
                sumR[bestCluster] += (long)u.Weight * u.R;
                clusterWeights[bestCluster] += u.Weight;
            }

            // Deterministically re-seed any empty cluster from the highest-error sample in a multi-entry cluster.
            for (var c = 0; c < effectiveK; c++)
            {
                if (clusterWeights[c] > 0)
                {
                    continue;
                }

                var donorIndex = FindHighestErrorDonorSample(unique, assignments, clusterWeights, centerB, centerG, centerR);
                if (donorIndex < 0)
                {
                    break;
                }

                var oldCluster = assignments[donorIndex];
                var donor = unique[donorIndex];
                sumB[oldCluster] -= (long)donor.Weight * donor.B;
                sumG[oldCluster] -= (long)donor.Weight * donor.G;
                sumR[oldCluster] -= (long)donor.Weight * donor.R;
                clusterWeights[oldCluster] -= donor.Weight;

                assignments[donorIndex] = c;
                sumB[c] = (long)donor.Weight * donor.B;
                sumG[c] = (long)donor.Weight * donor.G;
                sumR[c] = (long)donor.Weight * donor.R;
                clusterWeights[c] = donor.Weight;
                changed = true;
            }

            for (var c = 0; c < effectiveK; c++)
            {
                if (clusterWeights[c] > 0)
                {
                    var inv = 1.0 / clusterWeights[c];
                    centerB[c] = sumB[c] * inv;
                    centerG[c] = sumG[c] * inv;
                    centerR[c] = sumR[c] * inv;
                }
            }

            if (!changed)
            {
                break;
            }
        }

        var rawResults = new List<(int Weight, double B, double G, double R, int PackedRoundedRgb)>(effectiveK);
        for (var c = 0; c < effectiveK; c++)
        {
            if (clusterWeights[c] <= 0)
            {
                continue;
            }

            var b = Math.Clamp(centerB[c], 0.0, 255.0);
            var g = Math.Clamp(centerG[c], 0.0, 255.0);
            var r = Math.Clamp(centerR[c], 0.0, 255.0);
            var bByte = ClampRoundToByte(b);
            var gByte = ClampRoundToByte(g);
            var rByte = ClampRoundToByte(r);
            var packedRoundedRgb = (rByte << 16) | (gByte << 8) | bByte;
            rawResults.Add((clusterWeights[c], b, g, r, packedRoundedRgb));
        }

        rawResults.Sort(static (left, right) =>
        {
            var weightCmp = right.Weight.CompareTo(left.Weight);
            return weightCmp != 0 ? weightCmp : right.PackedRoundedRgb.CompareTo(left.PackedRoundedRgb);
        });

        var clusters = new DominantColorCluster[rawResults.Count];
        for (var i = 0; i < rawResults.Count; i++)
        {
            var item = rawResults[i];
            var rByte = (byte)((item.PackedRoundedRgb >> 16) & 0xFF);
            var gByte = (byte)((item.PackedRoundedRgb >> 8) & 0xFF);
            var bByte = (byte)(item.PackedRoundedRgb & 0xFF);
            clusters[i] = new DominantColorCluster(
                Rank: i + 1,
                Percentage: (double)item.Weight / totalSamples,
                B: item.B,
                G: item.G,
                R: item.R,
                Hex: FormatHexColor(rByte, gByte, bByte));
        }

        return clusters;
    }

    public static IReadOnlyList<DominantColorBarLayout> ComputeDominantColorBars(
        int imageWidth,
        int imageHeight,
        IReadOnlyList<DominantColorCluster> clusters,
        int maxBars = 5)
    {
        ArgumentNullException.ThrowIfNull(clusters);
        if (imageWidth < 4 || imageHeight < 4 || clusters.Count == 0 || maxBars <= 0)
        {
            return Array.Empty<DominantColorBarLayout>();
        }

        var count = Math.Min(clusters.Count, maxBars);
        var marginX = imageWidth >= 40 ? 10 : Math.Max(1, imageWidth / 10);
        var marginY = imageHeight >= 40 ? 10 : Math.Max(1, imageHeight / 10);
        var availableWidth = Math.Min(200, imageWidth - (2 * marginX));
        var availableHeight = imageHeight - (2 * marginY);
        if (availableWidth <= 0 || availableHeight <= 0)
        {
            return Array.Empty<DominantColorBarLayout>();
        }

        var gap = availableHeight >= (count * 29) - 5 ? 5 : Math.Max(1, availableHeight / Math.Max(4, count * 5));
        var maxBarHeightForAll = (availableHeight - ((count - 1) * gap)) / count;
        int barHeight;
        int visibleCount;
        if (maxBarHeightForAll >= 3)
        {
            barHeight = Math.Min(24, maxBarHeightForAll);
            visibleCount = count;
        }
        else
        {
            barHeight = Math.Min(24, Math.Max(2, availableHeight));
            gap = 1;
            visibleCount = Math.Clamp((availableHeight + gap) / (barHeight + gap), 1, count);
        }

        var bars = new List<DominantColorBarLayout>(visibleCount);
        var baseBottomY = imageHeight - marginY - barHeight;
        for (var i = 0; i < visibleCount; i++)
        {
            var topY = baseBottomY - (i * (barHeight + gap));
            if (topY < 0)
            {
                break;
            }

            var cluster = clusters[i];
            var barWidth = Math.Clamp((int)Math.Round(availableWidth * Math.Clamp(cluster.Percentage, 0.0, 1.0)), 1, availableWidth);
            var clampedWidth = Math.Min(barWidth, imageWidth - marginX);
            var clampedHeight = Math.Min(barHeight, imageHeight - topY);
            if (clampedWidth <= 0 || clampedHeight <= 0)
            {
                continue;
            }

            bars.Add(new DominantColorBarLayout(
                X: marginX,
                Y: topY,
                Width: clampedWidth,
                Height: clampedHeight,
                B: ClampRoundToByte(cluster.B),
                G: ClampRoundToByte(cluster.G),
                R: ClampRoundToByte(cluster.R)));
        }

        return bars;
    }

    public static WhiteBalanceEvaluation EvaluateWhiteBalance(
        double meanB,
        double meanG,
        double meanR,
        double tolerance)
    {
        var minChannel = Math.Min(meanB, Math.Min(meanG, meanR));
        var maxChannel = Math.Max(meanB, Math.Max(meanG, meanR));
        var deviation = maxChannel - minChannel;
        return new WhiteBalanceEvaluation(
            deviation <= tolerance ? "Balanced" : "Suspect",
            deviation,
            meanB,
            meanG,
            meanR);
    }

    public static bool IsHsvPixelInRange(
        byte hueHalfDeg,
        byte saturation,
        byte value,
        int hueLow,
        int hueHigh,
        int satLow,
        int satHigh,
        int valLow,
        int valHigh)
    {
        var hueMatch = hueLow <= hueHigh
            ? hueHalfDeg >= hueLow && hueHalfDeg <= hueHigh
            : hueHalfDeg <= hueHigh || hueHalfDeg >= hueLow;
        return hueMatch &&
               saturation >= satLow && saturation <= satHigh &&
               value >= valLow && value <= valHigh;
    }

    public static byte ScaleUInt16ToByte(ushort value) =>
        ClampRoundToByte(value * (255.0 / ushort.MaxValue));

    public static bool TryScaleFloat32ToByte(float value, out byte scaled)
    {
        if (!float.IsFinite(value))
        {
            scaled = 0;
            return false;
        }

        scaled = ClampRoundToByte(Math.Clamp((double)value, 0.0, 1.0) * 255.0);
        return true;
    }

    public static byte ClampRoundToByte(double value) =>
        (byte)Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);

    public static string FormatHexColor(byte r, byte g, byte b) =>
        $"#{r:X2}{g:X2}{b:X2}";

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryReadRangeThresholds(
        Operator @operator,
        bool isHsvDomain,
        out int hueLow,
        out int hueHigh,
        out int satLow,
        out int satHigh,
        out int valLow,
        out int valHigh,
        out string error)
    {
        hueLow = 0;
        hueHigh = 180;
        satLow = 50;
        satHigh = 255;
        valLow = 50;
        valHigh = 255;
        error = string.Empty;

        if (!TryReadStrictIntParam(@operator, "HueLow", 0, out hueLow) ||
            !TryReadStrictIntParam(@operator, "HueHigh", 180, out hueHigh) ||
            !TryReadStrictIntParam(@operator, "SatLow", 50, out satLow) ||
            !TryReadStrictIntParam(@operator, "SatHigh", 255, out satHigh) ||
            !TryReadStrictIntParam(@operator, "ValLow", 50, out valLow) ||
            !TryReadStrictIntParam(@operator, "ValHigh", 255, out valHigh))
        {
            error = "HueLow/HueHigh/SatLow/SatHigh/ValLow/ValHigh must be valid integers";
            return false;
        }

        var maxChannel0 = isHsvDomain ? 180 : 255;
        if (hueLow < 0 || hueLow > maxChannel0 || hueHigh < 0 || hueHigh > maxChannel0)
        {
            error = $"HueLow and HueHigh must be within [0, {maxChannel0}]";
            return false;
        }

        if (!isHsvDomain && hueLow > hueHigh)
        {
            error = "HueLow must be <= HueHigh in Lab Range mode";
            return false;
        }

        if (satLow is < 0 or > 255 || satHigh is < 0 or > 255)
        {
            error = "SatLow and SatHigh must be within [0, 255]";
            return false;
        }

        if (satLow > satHigh)
        {
            error = "SatLow must be <= SatHigh";
            return false;
        }

        if (valLow is < 0 or > 255 || valHigh is < 0 or > 255)
        {
            error = "ValLow and ValHigh must be within [0, 255]";
            return false;
        }

        if (valLow > valHigh)
        {
            error = "ValLow must be <= ValHigh";
            return false;
        }

        return true;
    }

    private static bool ValidateOptionalParameterReference(Operator @operator, out string error)
    {
        error = string.Empty;
        var hasL = HasExplicitParameterValue(@operator, "RefL", out var rawL);
        var hasA = HasExplicitParameterValue(@operator, "RefA", out var rawA);
        var hasB = HasExplicitParameterValue(@operator, "RefB", out var rawB);

        if (!hasL && !hasA && !hasB)
        {
            // ReferenceColor input port may supply the reference Lab at execution time.
            return true;
        }

        if (!hasL || !hasA || !hasB)
        {
            error = $"{MissingCompleteReferencePrefix}: RefL, RefA, and RefB must all be provided when configuring parameter reference.";
            return false;
        }

        if (!TryParseStrictDouble(rawL, out _) ||
            !TryParseStrictDouble(rawA, out _) ||
            !TryParseStrictDouble(rawB, out _))
        {
            error = $"{MissingCompleteReferencePrefix}: RefL, RefA, and RefB must all be finite numbers.";
            return false;
        }

        return true;
    }

    private static bool TryParseExplicitReferenceInput(object referenceObj, out CieLab referenceLab, out string error)
    {
        referenceLab = default;
        error = string.Empty;

        if (referenceObj is CieLab cieLab)
        {
            if (!double.IsFinite(cieLab.L) || !double.IsFinite(cieLab.A) || !double.IsFinite(cieLab.B))
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor contains non-finite Lab values.";
                return false;
            }

            referenceLab = cieLab;
            return true;
        }

        if (referenceObj is double[] doubles)
        {
            if (doubles.Length < 3 ||
                !double.IsFinite(doubles[0]) ||
                !double.IsFinite(doubles[1]) ||
                !double.IsFinite(doubles[2]))
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor double[] must contain at least 3 finite Lab values.";
                return false;
            }

            referenceLab = new CieLab(doubles[0], doubles[1], doubles[2]);
            return true;
        }

        if (referenceObj is float[] floats)
        {
            if (floats.Length < 3 ||
                !float.IsFinite(floats[0]) ||
                !float.IsFinite(floats[1]) ||
                !float.IsFinite(floats[2]))
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor float[] must contain at least 3 finite Lab values.";
                return false;
            }

            referenceLab = new CieLab(floats[0], floats[1], floats[2]);
            return true;
        }

        if (referenceObj is IReadOnlyList<double> doubleList)
        {
            if (doubleList.Count < 3 ||
                !double.IsFinite(doubleList[0]) ||
                !double.IsFinite(doubleList[1]) ||
                !double.IsFinite(doubleList[2]))
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor list must contain at least 3 finite Lab values.";
                return false;
            }

            referenceLab = new CieLab(doubleList[0], doubleList[1], doubleList[2]);
            return true;
        }

        if (referenceObj is IReadOnlyList<float> floatList)
        {
            if (floatList.Count < 3 ||
                !float.IsFinite(floatList[0]) ||
                !float.IsFinite(floatList[1]) ||
                !float.IsFinite(floatList[2]))
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor list must contain at least 3 finite Lab values.";
                return false;
            }

            referenceLab = new CieLab(floatList[0], floatList[1], floatList[2]);
            return true;
        }

        if (referenceObj is JsonElement jsonElement)
        {
            return TryParseJsonReference(jsonElement, out referenceLab, out error);
        }

        var normalized = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (referenceObj is IEnumerable<KeyValuePair<string, object>> typedPairs)
        {
            foreach (var kvp in typedPairs)
            {
                normalized[kvp.Key] = kvp.Value;
            }
        }
        else if (referenceObj is IEnumerable<KeyValuePair<string, object?>> nullablePairs)
        {
            foreach (var kvp in nullablePairs)
            {
                normalized[kvp.Key] = kvp.Value;
            }
        }
        else if (referenceObj is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                if (entry.Key != null)
                {
                    var keyText = Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? string.Empty;
                    normalized[keyText] = entry.Value;
                }
            }
        }
        else
        {
            error = $"{MissingCompleteReferencePrefix}: ReferenceColor must be a 3-element array or Lab dictionary containing finite L, A, and B values.";
            return false;
        }

        if (!normalized.TryGetValue("L", out var rawL) || rawL == null || !TryParseStrictDouble(rawL, out var l) ||
            !normalized.TryGetValue("A", out var rawA) || rawA == null || !TryParseStrictDouble(rawA, out var a) ||
            !normalized.TryGetValue("B", out var rawB) || rawB == null || !TryParseStrictDouble(rawB, out var b))
        {
            error = $"{MissingCompleteReferencePrefix}: ReferenceColor dictionary must simultaneously contain finite L, A, and B values.";
            return false;
        }

        referenceLab = new CieLab(l, a, b);
        return true;
    }

    private static bool TryParseJsonReference(JsonElement element, out CieLab referenceLab, out string error)
    {
        referenceLab = default;
        error = string.Empty;

        if (element.ValueKind == JsonValueKind.Array)
        {
            if (element.GetArrayLength() < 3 ||
                !TryParseStrictDouble(element[0], out var l) ||
                !TryParseStrictDouble(element[1], out var a) ||
                !TryParseStrictDouble(element[2], out var b))
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor JSON array must contain at least 3 finite Lab values.";
                return false;
            }

            referenceLab = new CieLab(l, a, b);
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            double l = 0, a = 0, b = 0;
            bool hasL = false, hasA = false, hasB = false;
            foreach (var prop in element.EnumerateObject())
            {
                if (string.Equals(prop.Name, "L", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseStrictDouble(prop.Value, out l))
                    {
                        error = $"{MissingCompleteReferencePrefix}: ReferenceColor.L must be a finite number.";
                        return false;
                    }

                    hasL = true;
                }
                else if (string.Equals(prop.Name, "A", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseStrictDouble(prop.Value, out a))
                    {
                        error = $"{MissingCompleteReferencePrefix}: ReferenceColor.A must be a finite number.";
                        return false;
                    }

                    hasA = true;
                }
                else if (string.Equals(prop.Name, "B", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryParseStrictDouble(prop.Value, out b))
                    {
                        error = $"{MissingCompleteReferencePrefix}: ReferenceColor.B must be a finite number.";
                        return false;
                    }

                    hasB = true;
                }
            }

            if (!hasL || !hasA || !hasB)
            {
                error = $"{MissingCompleteReferencePrefix}: ReferenceColor JSON object must contain finite L, A, and B properties.";
                return false;
            }

            referenceLab = new CieLab(l, a, b);
            return true;
        }

        error = $"{MissingCompleteReferencePrefix}: ReferenceColor must be a 3-element array or Lab dictionary.";
        return false;
    }

    private static int FindHighestErrorDonorSample(
        WeightedBgrEntry[] unique,
        int[] assignments,
        int[] clusterWeights,
        double[] centerB,
        double[] centerG,
        double[] centerR)
    {
        var bestIndex = -1;
        var bestError = -1.0;
        for (var i = 0; i < unique.Length; i++)
        {
            var cluster = assignments[i];
            if (cluster < 0 || clusterWeights[cluster] <= unique[i].Weight)
            {
                continue;
            }

            var err = unique[i].Weight * ComputeSquaredDistanceDouble(unique[i], centerB[cluster], centerG[cluster], centerR[cluster]);
            if (err > bestError)
            {
                bestError = err;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private static long ComputeSquaredDistanceInt(WeightedBgrEntry a, WeightedBgrEntry b)
    {
        var db = (long)a.B - b.B;
        var dg = (long)a.G - b.G;
        var dr = (long)a.R - b.R;
        return (db * db) + (dg * dg) + (dr * dr);
    }

    private static double ComputeSquaredDistanceDouble(WeightedBgrEntry sample, double cb, double cg, double cr)
    {
        var db = sample.B - cb;
        var dg = sample.G - cg;
        var dr = sample.R - cr;
        return (db * db) + (dg * dg) + (dr * dr);
    }

    private static bool IsNullOrJsonNull(object? value) =>
        value is null || (value is JsonElement je && je.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined);

    private static string? ExtractRawString(object raw) =>
        raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture)
        };

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null || IsNullOrJsonNull(parameter.Value))
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }

    public static bool TryParseStrictInt(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case byte b8:
                value = b8;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when double.IsFinite(d) && d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue:
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f == MathF.Truncate(f) && f is >= int.MinValue and <= int.MaxValue:
                value = (int)f;
                return true;
            case decimal dec when dec == decimal.Truncate(dec) && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case bool:
                return false;
            case string s:
                return TryParseInvariantExactIntString(s, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var jsonInt))
                {
                    value = jsonInt;
                    return true;
                }

                if (je.TryGetDouble(out var jsonDouble) &&
                    double.IsFinite(jsonDouble) &&
                    jsonDouble == Math.Truncate(jsonDouble) &&
                    jsonDouble is >= int.MinValue and <= int.MaxValue)
                {
                    value = (int)jsonDouble;
                    return true;
                }

                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                var str = je.GetString();
                return str != null && TryParseInvariantExactIntString(str, out value);
            default:
                return false;
        }
    }

    public static bool TryParseStrictDouble(object raw, out double value)
    {
        value = double.NaN;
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
            case byte b8:
                value = b8;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case bool:
                return false;
            case string s:
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                var str = je.GetString();
                return str != null &&
                       double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                       double.IsFinite(value);
            default:
                return false;
        }
    }

    private static bool TryParseInvariantExactIntString(string text, out int value)
    {
        value = 0;
        var trimmed = text.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            double.IsFinite(asDouble) &&
            asDouble == Math.Truncate(asDouble) &&
            asDouble is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)asDouble;
            return true;
        }

        return false;
    }

    private readonly record struct WeightedBgrEntry(byte B, byte G, byte R, int PackedRgb, int Weight);
}
