using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Pure managed core logic for <see cref="SurfaceDefectDetectionOperator"/> (zero OpenCV native dependency).
/// </summary>
internal static class SurfaceDefectDetectionCore
{
    public const double MinAcceptedPhaseCorrelationResponse = 0.02;
    public const double MaxAcceptedShiftRatio = 0.45;
    public const double MinAcceptedImprovementRatio = -0.04;
    public const string CandidateProfileDefault = "default";
    public const string CandidateProfileTaxonomyV2 = "taxonomy_v2";
    public const double TaxonomyV2ManualThresholdFloor = 15.0;

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d >= int.MinValue && d <= int.MaxValue:
                value = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f >= int.MinValue && f <= int.MaxValue:
                value = (int)Math.Round(f);
                return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Null:
                value = defaultValue;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var ji):
                value = ji;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        var raw = param?.Value;
        if (raw == null)
        {
            value = defaultValue;
            return true;
        }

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
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s:
                if (double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return double.IsFinite(parsed);
                }

                value = double.NaN;
                return false;
            case JsonElement je when je.ValueKind == JsonValueKind.Null:
                value = defaultValue;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement je when je.ValueKind == JsonValueKind.String &&
                                     double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    public static string NormalizeCandidateProfile(string? raw)
    {
        return string.IsNullOrWhiteSpace(raw)
            ? CandidateProfileDefault
            : raw.Trim().ToLowerInvariant();
    }

    public static bool IsSupportedCandidateProfile(string profile)
    {
        return profile is CandidateProfileDefault or CandidateProfileTaxonomyV2;
    }

    public static int ComputeOddKernelSize(int requestedSize, int minOddSize = 1)
    {
        var effectiveMin = minOddSize % 2 == 0 ? minOddSize + 1 : Math.Max(1, minOddSize);
        var clamped = Math.Max(effectiveMin, requestedSize);
        return clamped % 2 == 0 ? clamped + 1 : clamped;
    }

    public static int ComputeSamplingStride(int rows, int cols, int maxSamples = 262_144)
    {
        if (rows <= 0 || cols <= 0 || maxSamples <= 0)
        {
            return 1;
        }

        var totalPixels = (long)rows * cols;
        if (totalPixels <= maxSamples)
        {
            return 1;
        }

        return Math.Max(1, (int)Math.Sqrt(totalPixels / (double)maxSamples));
    }

    public static int PercentileIndex(int count, double percentile)
    {
        if (count <= 0)
        {
            return 0;
        }

        return (int)Math.Clamp(Math.Round((count - 1) * percentile), 0, count - 1);
    }

    public static (double Low, double High) ComputeFloatPercentiles(
        List<float> finiteValues,
        double lowPercentile,
        double highPercentile)
    {
        if (finiteValues.Count == 0)
        {
            return (double.NaN, double.NaN);
        }

        finiteValues.Sort();
        return (
            finiteValues[PercentileIndex(finiteValues.Count, lowPercentile)],
            finiteValues[PercentileIndex(finiteValues.Count, highPercentile)]);
    }

    public static bool TryComputeLinearByteMapping(double low, double high, out double scale, out double shift)
    {
        if (!double.IsFinite(low) || !double.IsFinite(high) || high <= low)
        {
            scale = 0.0;
            shift = 0.0;
            return false;
        }

        scale = 255.0 / (high - low);
        shift = -low * scale;
        return double.IsFinite(scale) && double.IsFinite(shift);
    }

    public static string ResolveThresholdMode(string method, string thresholdMode)
    {
        if (!thresholdMode.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            return thresholdMode;
        }

        return method.Equals("ReferenceDiff", StringComparison.OrdinalIgnoreCase)
            ? "ReferenceStats"
            : "Otsu";
    }

    public static double ComputeReferenceStatsThreshold(double mean, double stdDev, double manualFloor, double sigma)
    {
        var computed = mean + (stdDev * sigma);
        if (!double.IsFinite(computed))
        {
            return Math.Clamp(double.IsFinite(manualFloor) ? manualFloor : 0.0, 0.0, 255.0);
        }

        var floor = double.IsFinite(manualFloor) ? manualFloor : 0.0;
        return Math.Clamp(Math.Max(floor, computed), 0.0, 255.0);
    }

    public static double ComputeRobustReferenceStatsThresholdByte(
        IReadOnlyList<int> histogram,
        double manualFloor,
        double sigma)
    {
        var median = HistogramPercentile(histogram, 0.50);
        var mad = HistogramMedianAbsoluteDeviation(histogram, median);
        var robustSigma = 1.4826 * mad;
        var floor = double.IsFinite(manualFloor) ? manualFloor : 0.0;
        return Math.Clamp(Math.Max(floor, median + (sigma * robustSigma)), 0.0, 255.0);
    }

    public static double HistogramPercentile(IReadOnlyList<int> histogram, double percentile)
    {
        long total = 0;
        for (var i = 0; i < histogram.Count; i++)
        {
            if (histogram[i] > 0)
            {
                total += histogram[i];
            }
        }

        if (total <= 0)
        {
            return 0.0;
        }

        var clampedPercentile = Math.Clamp(percentile, 0.0, 1.0);
        var target = Math.Max(1L, (long)Math.Ceiling(total * clampedPercentile));
        long cumulative = 0;
        for (var i = 0; i < histogram.Count; i++)
        {
            if (histogram[i] > 0)
            {
                cumulative += histogram[i];
            }

            if (cumulative >= target)
            {
                return i;
            }
        }

        return histogram.Count - 1;
    }

    public static double HistogramMedianAbsoluteDeviation(IReadOnlyList<int> histogram, double median)
    {
        var deviationHistogram = new int[256];
        for (var i = 0; i < histogram.Count; i++)
        {
            if (histogram[i] <= 0)
            {
                continue;
            }

            var deviation = (int)Math.Clamp(Math.Round(Math.Abs(i - median)), 0, 255);
            deviationHistogram[deviation] += histogram[i];
        }

        return HistogramPercentile(deviationHistogram, 0.50);
    }

    public static string EvaluatePhaseCorrelationAlignment(
        double shiftX,
        double shiftY,
        double response,
        int imageWidth,
        int imageHeight,
        double baselineDifference,
        double alignedDifference)
    {
        if (!double.IsFinite(response) || !double.IsFinite(shiftX) || !double.IsFinite(shiftY))
        {
            return "PhaseCorrelation translation alignment rejected: phase correlation produced non-finite shift or response.";
        }

        var shiftMagnitude = Math.Sqrt((shiftX * shiftX) + (shiftY * shiftY));
        var maxAcceptedShift = Math.Min(imageWidth, imageHeight) * MaxAcceptedShiftRatio;
        if (shiftMagnitude > maxAcceptedShift)
        {
            return $"PhaseCorrelation translation alignment rejected: estimated shift ({shiftX:F2}, {shiftY:F2}) exceeds the supported translation range.";
        }

        if (response < MinAcceptedPhaseCorrelationResponse)
        {
            return $"PhaseCorrelation translation alignment rejected: response {response:F3} is below {MinAcceptedPhaseCorrelationResponse:F3}.";
        }

        var improvementRatio = baselineDifference <= 1e-6
            ? (alignedDifference > 1e-6 ? -1.0 : 0.0)
            : (baselineDifference - alignedDifference) / baselineDifference;
        var allowedDifferenceIncrease = baselineDifference <= 1e-6
            ? 0.5
            : Math.Max(2.0, baselineDifference * 0.12);

        if (shiftMagnitude > 0.5 &&
            alignedDifference > baselineDifference + allowedDifferenceIncrease &&
            improvementRatio < MinAcceptedImprovementRatio)
        {
            return $"PhaseCorrelation translation alignment rejected: translation-only alignment changed similarity by only {improvementRatio:P1}.";
        }

        return string.Empty;
    }

    public static (double MeanGate, double PeakGate) ComputeComponentResponseGates(
        bool enabled,
        double appliedThreshold,
        double responseMean,
        double responseStdDev)
    {
        if (!enabled)
        {
            return (0.0, 0.0);
        }

        var meanGate = Math.Max(appliedThreshold * 0.55, responseMean + (responseStdDev * 0.10));
        var peakGate = Math.Max(appliedThreshold, responseMean + (responseStdDev * 0.35));
        return (meanGate, peakGate);
    }

    public static bool AcceptComponentByResponseStats(
        double componentMean,
        double componentPeak,
        double componentMeanGate,
        double componentPeakGate)
    {
        return componentMean >= componentMeanGate || componentPeak >= componentPeakGate;
    }

    public static bool EvaluateComponentShapeStats(
        double area,
        double boxWidth,
        double boxHeight,
        double perimeter,
        int smallNoiseAreaMax,
        double minElongationForSmallComponent,
        int compactNoiseAreaMax,
        double compactNoiseCircularityMin,
        double compactNoiseFillRatioMin,
        out double elongation,
        out double fillRatio,
        out double circularity,
        out string rejectReason)
    {
        rejectReason = string.Empty;
        var safeWidth = Math.Max(1.0, boxWidth);
        var safeHeight = Math.Max(1.0, boxHeight);
        var shorterSide = Math.Min(safeWidth, safeHeight);
        var longerSide = Math.Max(safeWidth, safeHeight);
        elongation = longerSide / shorterSide;
        fillRatio = Math.Clamp(area / Math.Max(1.0, safeWidth * safeHeight), 0.0, 1.0);
        circularity = perimeter <= 1e-6
            ? 0.0
            : Math.Clamp((4.0 * Math.PI * area) / (perimeter * perimeter), 0.0, 1.0);

        var compactNoiseFilterEnabled =
            compactNoiseAreaMax > 0 &&
            area <= compactNoiseAreaMax &&
            (compactNoiseCircularityMin > 0.0 || compactNoiseFillRatioMin > 0.0);
        if (compactNoiseFilterEnabled)
        {
            var compactByCircularity = compactNoiseCircularityMin <= 0.0 || circularity >= compactNoiseCircularityMin;
            var compactByFill = compactNoiseFillRatioMin <= 0.0 || fillRatio >= compactNoiseFillRatioMin;
            if (compactByCircularity && compactByFill)
            {
                rejectReason = "CompactTextureNoise";
                return false;
            }
        }

        if (smallNoiseAreaMax <= 0 || minElongationForSmallComponent <= 0.0 || area > smallNoiseAreaMax)
        {
            return true;
        }

        if (elongation < minElongationForSmallComponent)
        {
            rejectReason = "SmallLowElongation";
            return false;
        }

        return true;
    }

    public static bool EvaluateLocalResponseProminence(
        double area,
        int compactNoiseAreaMax,
        double minLocalResponseProminence,
        double componentPeak,
        double ringMean,
        out double peakProminence)
    {
        peakProminence = 0.0;
        if (compactNoiseAreaMax <= 0 || minLocalResponseProminence <= 0.0 || area > compactNoiseAreaMax)
        {
            return true;
        }

        peakProminence = componentPeak - ringMean;
        return peakProminence >= minLocalResponseProminence;
    }

    public static (int X, int Y, int Width, int Height) ComputePaddedRoi(
        int rectX,
        int rectY,
        int rectWidth,
        int rectHeight,
        int imageWidth,
        int imageHeight,
        int padding)
    {
        var pad = Math.Max(0, padding);
        var x0 = Math.Clamp(rectX - pad, 0, Math.Max(0, imageWidth - 1));
        var y0 = Math.Clamp(rectY - pad, 0, Math.Max(0, imageHeight - 1));
        var x1 = Math.Clamp(rectX + rectWidth + pad, x0, imageWidth);
        var y1 = Math.Clamp(rectY + rectHeight + pad, y0, imageHeight);
        return (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }
}
