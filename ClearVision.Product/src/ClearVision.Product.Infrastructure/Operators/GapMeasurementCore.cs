using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct GapDiagnostics(bool LowContrast, bool OverExposed, bool WideBrightStripe)
{
    public static GapDiagnostics None => new(false, false, false);
}

internal readonly record struct ProjectionBandRange(int Start, int Length);
internal readonly record struct ProjectionGapAnalysis(List<double> FeaturePositions, List<double> Gaps);
internal readonly record struct GapLineSegment(int X1, int Y1, int X2, int Y2);

internal readonly record struct ResolvedGapParameters(
    string Direction, double MinGap, double MaxGap, int ExpectedCount,
    bool RobustMode, double OutlierSigmaK, int MinValidSamples, int MultiScanCount);

internal readonly record struct GapFilterSummary(
    List<double> Gaps, int RawCount, int Count, double MeanGap, double MinGap, double MaxGap,
    double P95Gap, double StdDev, double ValidSampleRate, double Confidence, double UncertaintyPx,
    string StatusCode, string StatusMessage);

internal static class GapMeasurementCore
{
    public const string ImageInputPort = "Image";
    public const string PointsInputPort = "Points";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public const int MaxCanvasDimension = 32_768;
    public const int MaxDirectLineSpan = 8_192;
    internal const string DefaultDirection = "Auto";
    internal const double DefaultMinGap = 0.0;
    internal const double DefaultMaxGap = 0.0;
    internal const double MaxGapBound = 1_000_000.0;
    internal const int DefaultExpectedCount = 0;
    internal const int MaxExpectedCount = 10_000;
    internal const bool DefaultRobustMode = true;
    internal const double DefaultOutlierSigmaK = 3.0;
    internal const double MinOutlierSigmaK = 0.5;
    internal const double MaxOutlierSigmaK = 10.0;
    internal const int DefaultMinValidSamples = 0;
    internal const int MaxMinValidSamples = 256;
    internal const int DefaultMultiScanCount = 8;
    internal const int MinMultiScanCount = 1;
    internal const int MaxMultiScanCount = 64;
    private const double QuantizedInlierSigmaFloorPx = 0.25;

    public static string? NormalizeDirection(string? rawDirection)
    {
        if (string.IsNullOrWhiteSpace(rawDirection)) return null;
        var trimmed = rawDirection.Trim();
        if (trimmed.Equals("Horizontal", StringComparison.OrdinalIgnoreCase)) return "Horizontal";
        if (trimmed.Equals("Vertical", StringComparison.OrdinalIgnoreCase)) return "Vertical";
        if (trimmed.Equals("Auto", StringComparison.OrdinalIgnoreCase)) return "Auto";
        return null;
    }

    public static ValidationResult ValidateParameters(
        string? direction, double minGap, double maxGap, int expectedCount,
        bool robustMode, double outlierSigmaK, int minValidSamples, int multiScanCount)
    {
        if (NormalizeDirection(direction) is null)
            return ValidationResult.Invalid("Direction must be Horizontal, Vertical or Auto");

        if (!double.IsFinite(minGap) || minGap < 0.0 || minGap > MaxGapBound ||
            !double.IsFinite(maxGap) || maxGap < 0.0 || maxGap > MaxGapBound)
            return ValidationResult.Invalid("MinGap and MaxGap must be finite values within [0, 1000000]");

        if (maxGap > 0.0 && minGap > maxGap)
            return ValidationResult.Invalid("MinGap cannot be greater than MaxGap");

        if (expectedCount < 0 || expectedCount > MaxExpectedCount)
            return ValidationResult.Invalid("ExpectedCount must be within [0, 10000]");

        if (robustMode && (!double.IsFinite(outlierSigmaK) || outlierSigmaK < MinOutlierSigmaK || outlierSigmaK > MaxOutlierSigmaK))
            return ValidationResult.Invalid("OutlierSigmaK must be within [0.5, 10.0]");

        if (minValidSamples < 0 || minValidSamples > MaxMinValidSamples)
            return ValidationResult.Invalid("MinValidSamples must be within [0, 256]");

        if (expectedCount > 0 && minValidSamples > expectedCount)
            return ValidationResult.Invalid("MinValidSamples cannot exceed ExpectedCount when ExpectedCount > 0");

        if (multiScanCount < MinMultiScanCount || multiScanCount > MaxMultiScanCount)
            return ValidationResult.Invalid("MultiScanCount must be within [1, 64]");

        return ValidationResult.Valid();
    }

    public static bool TryReadStrictStringParam(Operator @operator, string name, string defaultValue, out string value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s) { value = s; return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = je.GetString() ?? string.Empty; return true; }
        value = string.Empty;
        return false;
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        value = false;
        return raw switch
        {
            bool b => (value = b) == b,
            string s => bool.TryParse(s.Trim(), out value),
            JsonElement { ValueKind: JsonValueKind.True } => value = true,
            JsonElement { ValueKind: JsonValueKind.False } => !(value = false),
            JsonElement { ValueKind: JsonValueKind.String } je => bool.TryParse(je.GetString()?.Trim(), out value),
            _ => false
        };
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseFiniteDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool ResolveDirectionByPoints(string direction, IReadOnlyList<Position> points)
    {
        if (direction.Equals("Horizontal", StringComparison.OrdinalIgnoreCase)) return true;
        if (direction.Equals("Vertical", StringComparison.OrdinalIgnoreCase)) return false;
        if (points.Count == 0) return true;

        var xRange = points.Max(static p => p.X) - points.Min(static p => p.X);
        var yRange = points.Max(static p => p.Y) - points.Min(static p => p.Y);
        return xRange >= yRange;
    }

    public static List<double> ComputeGapsFromPoints(IReadOnlyList<Position> points, bool horizontal)
    {
        var sorted = horizontal
            ? points.OrderBy(static p => p.X).ToList()
            : points.OrderBy(static p => p.Y).ToList();

        var gaps = new List<double>(Math.Max(0, sorted.Count - 1));
        for (var i = 1; i < sorted.Count; i++)
        {
            var gap = horizontal ? sorted[i].X - sorted[i - 1].X : sorted[i].Y - sorted[i - 1].Y;
            if (gap > 0.0 && double.IsFinite(gap)) gaps.Add(gap);
        }

        return gaps;
    }

    public static IReadOnlyList<ProjectionBandRange> BuildProjectionBandRanges(int orthogonalLength, int multiScanCount)
    {
        if (orthogonalLength <= 0) return Array.Empty<ProjectionBandRange>();

        var effectiveScanCount = Math.Min(orthogonalLength, Math.Clamp(multiScanCount, MinMultiScanCount, MaxMultiScanCount));
        var ranges = new ProjectionBandRange[effectiveScanCount];
        for (var i = 0; i < effectiveScanCount; i++)
        {
            var start = (int)((long)i * orthogonalLength / effectiveScanCount);
            var end = (int)((long)(i + 1) * orthogonalLength / effectiveScanCount);
            ranges[i] = new ProjectionBandRange(start, end - start);
        }

        return ranges;
    }

    public static double ComputeVariance(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0.0;
        var mean = values.Average();
        var sum = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var diff = values[i] - mean;
            sum += diff * diff;
        }

        return sum / values.Count;
    }

    public static ProjectionGapAnalysis AnalyzeProfileFeatures(IReadOnlyList<double> profile, bool robustMode)
    {
        var featurePositions = new List<double>();
        var gaps = new List<double>();
        if (profile.Count < 5) return new ProjectionGapAnalysis(featurePositions, gaps);

        var sigma = robustMode ? 1.6 : 1.2;
        var threshold = CaliperMeasurementEngine.EstimateStepEdgeThreshold(profile, samplePitchPx: 1.0, sigmaPx: sigma, minimumThreshold: 5.0);
        var rawEdges = DetectProfileEdgesWindowed(profile, threshold, sigma)
            .OrderBy(static edge => edge.Position)
            .ToList();
        if (rawEdges.Count < 2) return new ProjectionGapAnalysis(featurePositions, gaps);

        var minPeakDistance = Math.Clamp(profile.Count / 150.0, 6.0, 8.0);
        var edges = new List<IndustrialCaliperEdge>(rawEdges.Count);
        foreach (var edge in rawEdges)
        {
            if (edges.Count > 0 && edge.Position - edges[^1].Position < minPeakDistance)
            {
                if (edge.Strength > edges[^1].Strength) edges[^1] = edge;
                continue;
            }

            edges.Add(edge);
        }

        featurePositions = edges.Select(static edge => edge.Position).ToList();
        var brightPairs = IndustrialCaliperKernel.BuildPairs(edges, "positive_to_negative", int.MaxValue);
        var darkPairs = IndustrialCaliperKernel.BuildPairs(edges, "negative_to_positive", int.MaxValue);
        gaps = ChooseMoreStableGapSet(ComputeInterStripeGaps(brightPairs), ComputeInterStripeGaps(darkPairs));
        if (gaps.Count == 0)
        {
            var centerFallback = BuildCenterFallbackGaps(rawEdges);
            if (centerFallback.Count > 0) gaps = centerFallback;
        }

        return new ProjectionGapAnalysis(featurePositions, gaps);
    }

    public static List<double> ApplyGapOutlierFilter(IReadOnlyList<double> gaps, double sigmaK)
    {
        if (gaps.Count <= 2) return gaps.ToList();

        var median = MeasurementStatisticsHelper.ComputeMedian(gaps);
        var absDeviations = new double[gaps.Count];
        var maxDeviation = 0.0;
        for (var i = 0; i < gaps.Count; i++)
        {
            var dev = Math.Abs(gaps[i] - median);
            absDeviations[i] = dev;
            if (dev > maxDeviation) maxDeviation = dev;
        }

        var mad = MeasurementStatisticsHelper.ComputeMedian(absDeviations);
        var robustSigma = mad * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor;
        if (robustSigma < 1e-6)
        {
            if (maxDeviation < 1e-6 || gaps.Count <= 3) return gaps.ToList();

            var sortedDeviations = (double[])absDeviations.Clone();
            Array.Sort(sortedDeviations);
            var q65Index = (int)Math.Floor((sortedDeviations.Length - 1) * 0.65);
            var q65 = sortedDeviations[Math.Clamp(q65Index, 0, sortedDeviations.Length - 1)];
            var boundedQ65 = Math.Min(q65, 1.0);
            robustSigma = boundedQ65 > 1e-6
                ? Math.Max(QuantizedInlierSigmaFloorPx, boundedQ65 * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor)
                : QuantizedInlierSigmaFloorPx;
        }

        var threshold = robustSigma * sigmaK;
        var kept = new List<double>(gaps.Count);
        for (var i = 0; i < gaps.Count; i++)
        {
            if (absDeviations[i] <= threshold) kept.Add(gaps[i]);
        }

        return kept;
    }

    public static GapFilterSummary FilterAndSummarizeGaps(
        IReadOnlyList<double> rawGaps, double minGapFilter, double maxGapFilter,
        int expectedCount, bool robustMode, double outlierSigmaK)
    {
        var rawGapCount = rawGaps.Count;
        IEnumerable<double> query = rawGaps;
        if (minGapFilter > 0.0) query = query.Where(g => g >= minGapFilter);
        if (maxGapFilter > 0.0) query = query.Where(g => g <= maxGapFilter);

        var filteredList = query.ToList();
        var gaps = robustMode ? ApplyGapOutlierFilter(filteredList, outlierSigmaK) : filteredList;
        if (expectedCount > 0 && gaps.Count > expectedCount)
        {
            gaps = gaps.Take(expectedCount).ToList();
        }
        var count = gaps.Count;
        var mean = count > 0 ? gaps.Average() : 0.0;
        var min = count > 0 ? gaps.Min() : 0.0;
        var max = count > 0 ? gaps.Max() : 0.0;
        var p95 = count > 0 ? MeasurementStatisticsHelper.ComputePercentile(gaps, 0.95) : 0.0;
        var stdDev = count > 1 ? ComputeSampleStdDev(gaps, mean) : 0.0;
        var validSampleRate = rawGapCount > 0 ? count / (double)rawGapCount : 0.0;
        var statusCode = count > 0 ? "OK" : "NoFeature";
        var statusMessage = count > 0 ? "Success" : "No gap found";
        var confidence = count > 0 ? Math.Clamp(validSampleRate, 0.0, 1.0) : 0.0;
        var uncertainty = count > 0 ? stdDev : double.NaN;

        return new GapFilterSummary(
            gaps, rawGapCount, count, mean, min, max, p95, stdDev,
            validSampleRate, confidence, uncertainty, statusCode, statusMessage);
    }

    public static GapDiagnostics AssessProfileDiagnostics(
        IReadOnlyList<double> profile, double imageStdDev, double overExposedRatio)
    {
        var lowContrast = imageStdDev < 8.0;
        var overExposed = overExposedRatio >= 0.35;
        var median = MeasurementStatisticsHelper.ComputeMedian(profile);
        var brightThreshold = median + Math.Max(12.0, imageStdDev * 2.0);
        var widestRun = GetMaxRunLength(profile, v => v >= brightThreshold);
        var wideBrightStripe = profile.Count > 0 && widestRun >= Math.Max(6, profile.Count / 8);
        return new GapDiagnostics(lowContrast, overExposed, wideBrightStripe);
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        return TryNormalizeSingleInputPort(inputs, ImageInputPort, out error) &&
               TryNormalizeSingleInputPort(inputs, PointsInputPort, out error);
    }

    public static IReadOnlyList<GapLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = MaxDirectLineSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<GapLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<GapLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new GapLineSegment(x1, y1, x2, y2));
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
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!string.Equals(key, canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous input port '{canonicalName}': multiple case-variant keys '{matchedKey}' and '{key}' were provided.";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[canonicalName] = value;
        }

        return true;
    }

    public static bool TryParseFiniteDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw is null) return false;
        switch (raw)
        {
            case bool:
                return false;
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case uint ui: value = ui; return true;
            case ulong ul: value = ul; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string str:
                return double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            case JsonElement:
                return false;
            default:
                return false;
        }
    }

    private static List<IndustrialCaliperEdge> DetectProfileEdgesWindowed(
        IReadOnlyList<double> profile,
        double threshold,
        double sigma)
    {
        const int WindowSize = 512;
        const int Margin = 32;
        const int Stride = WindowSize - (Margin * 2);

        var options = new CaliperGaussianDerivativeOptions(
            EdgeThreshold: threshold,
            Polarity: "Both",
            SigmaPx: sigma,
            SamplePitchPx: 1.0);

        if (profile.Count <= 768)
        {
            var detected = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(profile, options);
            var mapped = new List<IndustrialCaliperEdge>(detected.Count);
            foreach (var edge in detected)
            {
                mapped.Add(ToIndustrialEdge(edge.PhysicalPositionPx, edge.Strength, edge.Polarity));
            }

            return mapped;
        }

        var collected = new List<IndustrialCaliperEdge>();
        for (var start = 0; start < profile.Count; start += Stride)
        {
            var len = Math.Min(WindowSize, profile.Count - start);
            if (len < 5)
            {
                break;
            }

            var isFirst = start == 0;
            var isLast = start + len >= profile.Count;
            var slice = new double[len];
            for (var i = 0; i < len; i++)
            {
                slice[i] = profile[start + i];
            }

            var keepMin = isFirst ? 0.0 : Margin;
            var keepMax = isLast ? len : len - Margin;
            var localEdges = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(slice, options);
            foreach (var edge in localEdges)
            {
                if (edge.PhysicalPositionPx >= keepMin && (isLast ? edge.PhysicalPositionPx <= keepMax : edge.PhysicalPositionPx < keepMax))
                {
                    collected.Add(ToIndustrialEdge(start + edge.PhysicalPositionPx, edge.Strength, edge.Polarity));
                }
            }

            if (isLast)
            {
                break;
            }
        }

        return collected;
    }

    private static IndustrialCaliperEdge ToIndustrialEdge(double position, double strength, CaliperEdgePolarity polarity) =>
        new(
            position,
            strength,
            polarity == CaliperEdgePolarity.DarkToLight
                ? IndustrialCaliperPolarity.DarkToLight
                : IndustrialCaliperPolarity.LightToDark);

    private static List<double> BuildCenterFallbackGaps(IReadOnlyList<IndustrialCaliperEdge> rawEdges)
    {
        var brightCenters = IndustrialCaliperKernel.BuildPairs(rawEdges, "positive_to_negative", int.MaxValue)
            .Select(static pair => (pair.First.Position + pair.Second.Position) * 0.5)
            .ToList();
        var darkCenters = IndustrialCaliperKernel.BuildPairs(rawEdges, "negative_to_positive", int.MaxValue)
            .Select(static pair => (pair.First.Position + pair.Second.Position) * 0.5)
            .ToList();
        return ChooseMoreStableGapSet(ComputeSortedCenterGaps(brightCenters), ComputeSortedCenterGaps(darkCenters));
    }

    private static List<double> ComputeSortedCenterGaps(IReadOnlyList<double> centers)
    {
        if (centers.Count < 2) return new List<double>();
        var ordered = centers.OrderBy(static v => v).ToArray();
        var gaps = new List<double>(ordered.Length - 1);
        for (var i = 1; i < ordered.Length; i++)
        {
            var gap = ordered[i] - ordered[i - 1];
            if (gap > 0.0) gaps.Add(gap);
        }

        return gaps;
    }

    private static List<double> ComputeInterStripeGaps(IReadOnlyList<IndustrialCaliperEdgePair> stripePairs)
    {
        var gaps = new List<double>(Math.Max(0, stripePairs.Count - 1));
        for (var i = 1; i < stripePairs.Count; i++)
        {
            var gap = stripePairs[i].First.Position - stripePairs[i - 1].Second.Position;
            if (gap > 0.0) gaps.Add(gap);
        }

        return gaps;
    }

    private static List<double> ChooseMoreStableGapSet(IReadOnlyList<double> brightGaps, IReadOnlyList<double> darkGaps)
    {
        if (brightGaps.Count == 0) return darkGaps.ToList();
        if (darkGaps.Count == 0) return brightGaps.ToList();
        if (brightGaps.Count != darkGaps.Count)
            return brightGaps.Count > darkGaps.Count ? brightGaps.ToList() : darkGaps.ToList();

        var brightStdDev = ComputeSampleStdDev(brightGaps, brightGaps.Average());
        var darkStdDev = ComputeSampleStdDev(darkGaps, darkGaps.Average());
        return brightStdDev <= darkStdDev ? brightGaps.ToList() : darkGaps.ToList();
    }

    private static double ComputeSampleStdDev(IReadOnlyList<double> values, double mean)
    {
        if (values.Count <= 1) return 0.0;
        var sumSq = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var diff = values[i] - mean;
            sumSq += diff * diff;
        }

        return Math.Sqrt(Math.Max(0.0, sumSq / (values.Count - 1)));
    }

    private static int GetMaxRunLength(IReadOnlyList<double> values, Func<double, bool> predicate)
    {
        var maxRun = 0;
        var current = 0;
        for (var i = 0; i < values.Count; i++)
        {
            if (predicate(values[i])) { if (++current > maxRun) maxRun = current; }
            else current = 0;
        }

        return maxRun;
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null || parameter.Value is JsonElement { ValueKind: JsonValueKind.Null })
        {
            raw = null!;
            return false;
        }

        raw = parameter.Value;
        return true;
    }

    private static bool TryParseStrictInt(object raw, out int value)
    {
        value = 0;
        return raw switch
        {
            bool => false,
            int i => (value = i) == i,
            long l when l is >= int.MinValue and <= int.MaxValue => (value = (int)l) == (int)l,
            short s => (value = s) == s,
            ushort us => (value = us) == us,
            byte b => (value = b) == b,
            sbyte sb => (value = sb) == sb,
            uint ui when ui <= int.MaxValue => (value = (int)ui) == (int)ui,
            ulong ul when ul <= int.MaxValue => (value = (int)ul) == (int)ul,
            double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue => (value = (int)Math.Round(d)) == (int)Math.Round(d),
            float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue => (value = (int)Math.Round(f)) == (int)Math.Round(f),
            string s => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            JsonElement { ValueKind: JsonValueKind.Number } je => je.TryGetInt32(out value),
            JsonElement { ValueKind: JsonValueKind.String } je => int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }
}

public sealed class GapMeasurementImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [GapMeasurementCore.ImageInputPort];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            GapMeasurementCore.AdmittedDepths,
            GapMeasurementCore.AdmittedChannels,
            "CV_8U C1 is processed natively; CV_16U/CV_16S/CV_32F/CV_64F and 3/4-channel inputs are converted via depth-safe BT.601 luminance extraction and overflow-safe linear scaling to CV_8UC1/CV_8UC3.",
            static (depth, channels) =>
                depth == GapMeasurementCore.DepthCv8U && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
            "Multi-channel CV_16S/CV_64F inputs avoid OpenCV CvtColor via split + BT.601 weighted sum; non-8U inputs use overflow-safe linear scaling to [0, 255] before projection.",
            "Output Image is a CV_8UC3 visualization canvas with gap measurement overlays drawn using local SubMat and bisected line segments.",
            "Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: GapMeasurementCore.FailureCodeNonFiniteInput,
            inputValuePolicy: static depth =>
                depth is GapMeasurementCore.DepthCv32F or GapMeasurementCore.DepthCv64F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            [.. GapMeasurementCore.AdmittedDepths, .. GapMeasurementCore.RejectedDepths],
            GapMeasurementCore.RejectedChannels,
            "Two-channel images are outside the supported GapMeasurement image contract (supported channels: 1, 3, 4).",
            GapMeasurementCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            GapMeasurementCore.RejectedDepths,
            GapMeasurementCore.AdmittedChannels,
            "CV_8S and CV_32S depths are not supported for GapMeasurement image input.",
            GapMeasurementCore.FailureCodeDepthUnsupported,
            evidence));

        return ports.Select(port => new ImageInputContract(
            port,
            GapMeasurementCore.AdmittedDepths,
            GapMeasurementCore.AdmittedChannels,
            [GapMeasurementCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Depth-safe BT.601 luminance extraction and overflow-safe linear scaling to CV_8UC1 for projection and CV_8UC3 for visualization.",
            "Output Image is CV_8UC3; numerical gap outputs are computed in double precision from the aggregated 1D projection profile.",
            "Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            GapMeasurementCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
