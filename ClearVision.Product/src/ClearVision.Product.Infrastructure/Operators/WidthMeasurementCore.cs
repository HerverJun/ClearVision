using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct WidthScanConfig(
    int SampleCount,
    int MultiScanCount,
    bool HasExplicitSampleCount,
    bool HasExplicitMultiScanCount,
    bool HasMalformedScanCount = false);

internal readonly record struct CaliperScanSegment(
    Position ScanStart,
    Position ScanEnd,
    double SegmentLength,
    double ScanLength,
    double ExpectedStartPos,
    double ExpectedEndPos,
    int ProfileSampleCount,
    double AveragingThickness)
{
    public double SamplePitchPx => ProfileSampleCount > 1
        ? ScanLength / (ProfileSampleCount - 1)
        : 1.0;
}

internal readonly record struct ReferenceScanPair(
    Position ReferenceStart,
    Position ReferenceEnd,
    double ReferenceWidth);

internal readonly record struct WidthMeasurementSummary(
    IReadOnlyList<double> UsedWidths,
    double MeanWidth,
    double MinWidth,
    double MaxWidth,
    double P95Width,
    double StdDev,
    int ValidSampleCount,
    double ValidSampleRate,
    double Confidence);

internal readonly record struct WidthLineSegment(int X1, int Y1, int X2, int Y2);

internal static class WidthMeasurementCore
{
    public const string ImageInputPort = "Image";
    public const string Line1InputPort = "Line1";
    public const string Line2InputPort = "Line2";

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

    public const int MaxSupportedCanvasDimension = 32768;
    public const int LineBisectMaxSpan = 8192;

    internal const int DefaultSampleCount = 24;
    internal const int MinScanCount = 10;
    internal const int MaxScanCount = 256;
    internal const double MinOutlierSigmaK = 0.5;
    internal const double MaxOutlierSigmaK = 10.0;
    internal const double MinSegmentLengthPx = 4.0;
    internal const double DefaultPhysicalGaussianSigmaPx = 1.1;
    internal const double MinPhysicalStepThreshold = 8.0;

    // Physical subpixel quantization dispersion floor (px) when >50% of scanlines agree to < 1e-6 (MAD == 0).
    // Preserves 50% breakdown point (unlike un-trimmed MeanAD, which collapses at >=27% gross outliers).
    private const double QuantizedInlierSigmaFloorPx = 0.25;
    private const int MaxEdgesForPairSearch = 64;

    private static readonly string[] ValidMeasureModes = ["AutoEdge", "ManualLines"];
    private static readonly string[] ValidDirections = ["Perpendicular", "Custom"];
    private static readonly string[] DeclaredInputPorts = [ImageInputPort, Line1InputPort, Line2InputPort];

    public static WidthScanConfig ResolveScanConfig(Operator @operator)
    {
        var hasMalformed = false;
        var hasExplicitSampleCount = false;
        var sampleCount = DefaultSampleCount;

        if (HasExplicitParameterValue(@operator, "SampleCount", out var rawSampleCount))
        {
            hasExplicitSampleCount = true;
            if (!TryParseStrictInt(rawSampleCount, out sampleCount))
            {
                hasMalformed = true;
            }
        }
        else if (HasExplicitParameterValue(@operator, "NumSamples", out var rawLegacySamples))
        {
            // Keep a read-only migration path for historical flows that still store NumSamples.
            hasExplicitSampleCount = true;
            if (!TryParseStrictInt(rawLegacySamples, out sampleCount))
            {
                hasMalformed = true;
            }
        }

        var hasExplicitMultiScanCount = false;
        var multiScanCount = sampleCount;
        if (HasExplicitParameterValue(@operator, "MultiScanCount", out var rawMultiScanCount))
        {
            hasExplicitMultiScanCount = true;
            if (!TryParseStrictInt(rawMultiScanCount, out multiScanCount))
            {
                hasMalformed = true;
            }
        }

        return new WidthScanConfig(
            sampleCount,
            multiScanCount,
            hasExplicitSampleCount,
            hasExplicitMultiScanCount,
            hasMalformed);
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

    public static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    public static bool TryReadStrictStringParam(Operator @operator, string name, string defaultValue, out string value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case string s:
                value = s;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                value = je.GetString() ?? defaultValue;
                return true;
            default:
                value = defaultValue;
                return false;
        }
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        if (!HasExplicitParameterValue(@operator, name, out var raw))
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.True:
                value = true;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.False:
                value = false;
                return true;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                return bool.TryParse(je.GetString()?.Trim(), out value);
            case string s:
                return bool.TryParse(s.Trim(), out value);
            default:
                value = defaultValue;
                return false;
        }
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            List<string>? matches = null;
            foreach (var key in inputs.Keys)
            {
                if (string.Equals(key, canonicalPort, StringComparison.OrdinalIgnoreCase))
                {
                    matches ??= new List<string>(2);
                    matches.Add(key);
                }
            }

            if (matches is null || matches.Count == 0)
            {
                continue;
            }

            if (matches.Count > 1)
            {
                error = $"Conflicting case-insensitive keys for input port '{canonicalPort}': {string.Join(", ", matches)}.";
                return false;
            }

            var existingKey = matches[0];
            if (!string.Equals(existingKey, canonicalPort, StringComparison.Ordinal))
            {
                var value = inputs[existingKey];
                inputs.Remove(existingKey);
                inputs[canonicalPort] = value;
            }
        }

        return true;
    }

    public static bool TryParseLine(object? obj, out LineData line)
    {
        line = new LineData();
        if (obj is null)
        {
            return false;
        }

        if (obj is LineData lineData)
        {
            if (!IsValidFiniteNonDegenerateLine(lineData.StartX, lineData.StartY, lineData.EndX, lineData.EndY))
            {
                return false;
            }

            line = lineData;
            return true;
        }

        if (obj is IDictionary<string, object> dict)
        {
            if (TryGetStrictDictDouble(dict, "StartX", out var sx) &&
                TryGetStrictDictDouble(dict, "StartY", out var sy) &&
                TryGetStrictDictDouble(dict, "EndX", out var ex) &&
                TryGetStrictDictDouble(dict, "EndY", out var ey) &&
                IsValidFiniteNonDegenerateLine(sx, sy, ex, ey))
            {
                var candidate = new LineData((float)sx, (float)sy, (float)ex, (float)ey);
                if (!IsValidFiniteNonDegenerateLine(candidate.StartX, candidate.StartY, candidate.EndX, candidate.EndY))
                {
                    return false;
                }

                line = candidate;
                return true;
            }

            if (TryGetStrictDictDouble(dict, "X1", out sx) &&
                TryGetStrictDictDouble(dict, "Y1", out sy) &&
                TryGetStrictDictDouble(dict, "X2", out ex) &&
                TryGetStrictDictDouble(dict, "Y2", out ey) &&
                IsValidFiniteNonDegenerateLine(sx, sy, ex, ey))
            {
                var candidate = new LineData((float)sx, (float)sy, (float)ex, (float)ey);
                if (!IsValidFiniteNonDegenerateLine(candidate.StartX, candidate.StartY, candidate.EndX, candidate.EndY))
                {
                    return false;
                }

                line = candidate;
                return true;
            }

            return false;
        }

        if (obj is System.Collections.IDictionary legacy)
        {
            var normalized = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry entry in legacy)
            {
                var key = entry.Key?.ToString();
                if (key is null || entry.Value is null)
                {
                    continue;
                }

                if (normalized.ContainsKey(key))
                {
                    return false;
                }

                normalized[key] = entry.Value;
            }

            return TryParseLine(normalized, out line);
        }

        return false;
    }

    public static IReadOnlyList<WidthLineSegment> BisectLineSegment(
        int x1, int y1, int x2, int y2, int maxSpan = LineBisectMaxSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<WidthLineSegment>();
        BisectLineSegmentRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectLineSegmentRecursive(
        int x1, int y1, int x2, int y2, int maxSpan, List<WidthLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new WidthLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectLineSegmentRecursive(x1, y1, mx, my, maxSpan, output);
        BisectLineSegmentRecursive(mx, my, x2, y2, maxSpan, output);
    }

    private static bool IsValidFiniteNonDegenerateLine(double sx, double sy, double ex, double ey)
    {
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || !double.IsFinite(ex) || !double.IsFinite(ey))
        {
            return false;
        }

        var fsx = (float)sx;
        var fsy = (float)sy;
        var fex = (float)ex;
        var fey = (float)ey;
        if (!float.IsFinite(fsx) || !float.IsFinite(fsy) || !float.IsFinite(fex) || !float.IsFinite(fey))
        {
            return false;
        }

        var dx = ex - sx;
        var dy = ey - sy;
        return Math.Sqrt((dx * dx) + (dy * dy)) > 1e-6;
    }

    private static bool TryGetStrictDictDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = double.NaN;
        if (dict.TryGetValue(key, out var raw))
        {
            return raw is not null && TryParseStrictDouble(raw, out value);
        }

        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return kv.Value is not null && TryParseStrictDouble(kv.Value, out value);
            }
        }

        return false;
    }

    public static ValidationResult ValidateParameters(
        string mode,
        WidthScanConfig scanConfig,
        string direction,
        double customAngle,
        double outlierSigmaK,
        int minValidSamples)
    {
        if (!ValidMeasureModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("MeasureMode must be AutoEdge or ManualLines");
        }

        if (scanConfig.HasMalformedScanCount)
        {
            return ValidationResult.Invalid("SampleCount and MultiScanCount must be valid integers");
        }

        if (scanConfig.SampleCount < MinScanCount || scanConfig.SampleCount > MaxScanCount)
        {
            return ValidationResult.Invalid($"SampleCount must be within [{MinScanCount}, {MaxScanCount}]");
        }

        if (scanConfig.MultiScanCount < MinScanCount || scanConfig.MultiScanCount > MaxScanCount)
        {
            return ValidationResult.Invalid($"MultiScanCount must be within [{MinScanCount}, {MaxScanCount}]");
        }

        if (scanConfig.MultiScanCount < scanConfig.SampleCount)
        {
            return ValidationResult.Invalid("MultiScanCount must be greater than or equal to SampleCount");
        }

        if (!ValidDirections.Contains(direction, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Direction must be Perpendicular or Custom");
        }

        if (direction.Equals("Custom", StringComparison.OrdinalIgnoreCase) &&
            (!double.IsFinite(customAngle) || customAngle < -180.0 || customAngle > 180.0))
        {
            return ValidationResult.Invalid("CustomAngle must be a finite value within [-180.0, 180.0]");
        }

        if (!double.IsFinite(outlierSigmaK) || outlierSigmaK < MinOutlierSigmaK || outlierSigmaK > MaxOutlierSigmaK)
        {
            return ValidationResult.Invalid($"OutlierSigmaK must be within [{MinOutlierSigmaK:0.0}, {MaxOutlierSigmaK:0.0}]");
        }

        if (minValidSamples < 0 || minValidSamples > MaxScanCount)
        {
            return ValidationResult.Invalid($"MinValidSamples must be within [0, {MaxScanCount}]");
        }

        if (minValidSamples > scanConfig.MultiScanCount)
        {
            return ValidationResult.Invalid("MinValidSamples must not exceed MultiScanCount");
        }

        return ValidationResult.Valid();
    }

    public static List<ReferenceScanPair> BuildReferenceScanPairs(
        LineData line1,
        LineData line2,
        int scanCount,
        string direction,
        double customAngle)
    {
        var pairs = new List<ReferenceScanPair>(Math.Max(0, scanCount));
        if (scanCount <= 0)
        {
            return pairs;
        }

        var isCustom = direction.Equals("Custom", StringComparison.OrdinalIgnoreCase);
        if (!isCustom)
        {
            return BuildSymmetricPerpendicularScanPairs(line1, line2, scanCount);
        }

        for (var i = 0; i < scanCount; i++)
        {
            var t = scanCount <= 1 ? 0.0 : (double)i / (scanCount - 1);
            var referenceStart = new Position(
                line1.StartX + ((line1.EndX - line1.StartX) * t),
                line1.StartY + ((line1.EndY - line1.StartY) * t));

            // Bidirectional measurement axis intersection: AutoEdge / ManualLines line ordering
            // (Line1 vs Line2) is arbitrary, so CustomAngle defines an undirected axis across the strip.
            if (!TryIntersectAxisWithLine(referenceStart.X, referenceStart.Y, customAngle, line2, out var referenceEnd, out _))
            {
                continue;
            }

            var width = Distance(referenceStart, referenceEnd);
            if (width <= 1e-6)
            {
                continue;
            }

            pairs.Add(new ReferenceScanPair(referenceStart, referenceEnd, width));
        }

        return pairs;
    }

    private static List<ReferenceScanPair> BuildSymmetricPerpendicularScanPairs(LineData line1, LineData line2, int scanCount)
    {
        var pairs = new List<ReferenceScanPair>(Math.Max(0, scanCount));
        double d1x = (double)line1.EndX - line1.StartX, d1y = (double)line1.EndY - line1.StartY;
        double d2x = (double)line2.EndX - line2.StartX, d2y = (double)line2.EndY - line2.StartY;
        double len1 = Math.Sqrt((d1x * d1x) + (d1y * d1y));
        double len2 = Math.Sqrt((d2x * d2x) + (d2y * d2y));
        if (len1 < 1e-9 || len2 < 1e-9)
        {
            return pairs;
        }

        double u1x = d1x / len1, u1y = d1y / len1;
        double u2x = d2x / len2, u2y = d2y / len2;
        if ((u1x * u2x) + (u1y * u2y) < 0.0)
        {
            u2x = -u2x;
            u2y = -u2y;
        }

        double tx = u1x + u2x, ty = u1y + u2y;
        double tLen = Math.Sqrt((tx * tx) + (ty * ty));
        if (tLen < 1e-9)
        {
            tx = u1x;
            ty = u1y;
        }
        else
        {
            tx /= tLen;
            ty /= tLen;
        }

        // Project both segments onto shared average tangent axis to obtain symmetric overlap span.
        double s1a = (line1.StartX * tx) + (line1.StartY * ty);
        double s1b = (line1.EndX * tx) + (line1.EndY * ty);
        double s2a = (line2.StartX * tx) + (line2.StartY * ty);
        double s2b = (line2.EndX * tx) + (line2.EndY * ty);

        double min1 = Math.Min(s1a, s1b), max1 = Math.Max(s1a, s1b);
        double min2 = Math.Min(s2a, s2b), max2 = Math.Max(s2a, s2b);
        double overlapStart = Math.Max(min1, min2);
        double overlapEnd = Math.Min(max1, max2);
        if (overlapEnd - overlapStart < 1e-6)
        {
            overlapStart = min1;
            overlapEnd = max1;
        }

        double normalAngleDeg = Math.Atan2(tx, -ty) * (180.0 / Math.PI);
        for (var i = 0; i < scanCount; i++)
        {
            var frac = scanCount <= 1 ? 0.5 : (double)i / (scanCount - 1);
            var s = overlapStart + ((overlapEnd - overlapStart) * frac);
            var anchorX = s * tx;
            var anchorY = s * ty;
            if (!TryIntersectAxisWithLine(anchorX, anchorY, normalAngleDeg, line1, out var p1, out _) ||
                !TryIntersectAxisWithLine(anchorX, anchorY, normalAngleDeg, line2, out var p2, out _))
            {
                continue;
            }

            var width = Distance(p1, p2);
            if (width <= 1e-6)
            {
                continue;
            }

            pairs.Add(new ReferenceScanPair(p1, p2, width));
        }

        return pairs;
    }

    public static bool TryBuildCaliperScanSegment(
        Position referenceStart,
        Position referenceEnd,
        out CaliperScanSegment segment)
    {
        var segmentLength = Distance(referenceStart, referenceEnd);
        if (segmentLength < MinSegmentLengthPx)
        {
            segment = default;
            return false;
        }

        var dirX = (referenceEnd.X - referenceStart.X) / segmentLength;
        var dirY = (referenceEnd.Y - referenceStart.Y) / segmentLength;

        // Extend beyond both reference endpoints so edges lying directly on line1/line2
        // (common in AutoEdge mode) retain full Gaussian support and gradient contrast.
        var marginPx = Math.Clamp(segmentLength * 0.15, 4.0, 12.0);
        var scanStart = new Position(
            referenceStart.X - (dirX * marginPx),
            referenceStart.Y - (dirY * marginPx));
        var scanEnd = new Position(
            referenceEnd.X + (dirX * marginPx),
            referenceEnd.Y + (dirY * marginPx));

        var scanLength = segmentLength + (marginPx * 2.0);
        var profileSampleCount = Math.Clamp((int)Math.Ceiling(scanLength * 4.0), 48, 1025);
        var expectedStartPos = (marginPx / scanLength) * (profileSampleCount - 1);
        var expectedEndPos = ((marginPx + segmentLength) / scanLength) * (profileSampleCount - 1);
        var averagingThickness = Math.Clamp(segmentLength / 18.0, 2.0, 6.0);

        segment = new CaliperScanSegment(
            scanStart,
            scanEnd,
            segmentLength,
            scanLength,
            expectedStartPos,
            expectedEndPos,
            profileSampleCount,
            averagingThickness);
        return true;
    }

    /// <summary>
    /// 使用物理空间（像素尺度）Steger 1D 高斯导数检测卡尺剖面上的亚像素台阶边缘，
    /// 解耦 4x 过采样步长与高斯核物理 Sigma / 灰度对比度门限。
    /// </summary>
    public static List<IndustrialCaliperEdge> DetectPhysicalStepEdges(
        IReadOnlyList<double> profile,
        double samplePitchPx,
        double sigmaPx = DefaultPhysicalGaussianSigmaPx,
        double minimumThreshold = MinPhysicalStepThreshold,
        CancellationToken cancellationToken = default)
    {
        if (profile.Count < 5)
        {
            return new List<IndustrialCaliperEdge>();
        }

        var safePitch = double.IsFinite(samplePitchPx) && samplePitchPx > 1e-9 ? samplePitchPx : 0.25;
        var safeSigmaPx = double.IsFinite(sigmaPx) ? Math.Clamp(sigmaPx, 0.5, 10.0) : DefaultPhysicalGaussianSigmaPx;
        var threshold = EstimatePhysicalStepEdgeThreshold(profile, safePitch, safeSigmaPx, minimumThreshold);

        var detected = CaliperMeasurementEngine.DetectEdgesGaussianDerivative(
            profile,
            new CaliperGaussianDerivativeOptions(
                EdgeThreshold: threshold,
                Polarity: "Both",
                SigmaPx: safeSigmaPx,
                SamplePitchPx: safePitch),
            cancellationToken);

        var result = new List<IndustrialCaliperEdge>(detected.Count);
        for (var i = 0; i < detected.Count; i++)
        {
            var e = detected[i];
            var polarity = e.Polarity == CaliperEdgePolarity.DarkToLight
                ? IndustrialCaliperPolarity.DarkToLight
                : IndustrialCaliperPolarity.LightToDark;
            result.Add(new IndustrialCaliperEdge(e.SamplePosition, e.Strength, polarity));
        }

        return result;
    }

    public static double EstimatePhysicalStepEdgeThreshold(
        IReadOnlyList<double> profile,
        double samplePitchPx,
        double sigmaPx = DefaultPhysicalGaussianSigmaPx,
        double minimumThreshold = MinPhysicalStepThreshold)
    {
        if (profile.Count < 5)
        {
            return minimumThreshold;
        }

        var safePitch = double.IsFinite(samplePitchPx) && samplePitchPx > 1e-9 ? samplePitchPx : 0.25;
        var sigmaSamples = Math.Max(0.5, sigmaPx / safePitch);
        var kernel = CaliperMeasurementEngine.BuildStepNormalizedGaussianDerivativeKernel(sigmaSamples);
        var radius = (kernel.Length - 1) / 2;
        var n = profile.Count;
        var absResponses = new double[n];

        for (var i = 0; i < n; i++)
        {
            var sum = 0.0;
            for (var k = -radius; k <= radius; k++)
            {
                var idx = Math.Clamp(i - k, 0, n - 1);
                sum += profile[idx] * kernel[k + radius];
            }

            absResponses[i] = Math.Abs(sum);
        }

        var medianAbs = MeasurementStatisticsHelper.ComputeMedian(absResponses);
        var deviations = new double[n];
        for (var i = 0; i < n; i++)
        {
            deviations[i] = Math.Abs(absResponses[i] - medianAbs);
        }

        var madAbs = MeasurementStatisticsHelper.ComputeMedian(deviations);
        var adaptive = medianAbs + (3.5 * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor * madAbs);
        return Math.Max(minimumThreshold, Math.Min(45.0, adaptive));
    }

    public static bool TrySelectBestEdgePair(
        IReadOnlyList<IndustrialCaliperEdge> edges,
        double expectedStartPos,
        double expectedEndPos,
        out IndustrialCaliperEdgePair bestPair,
        IndustrialCaliperPolarity? preferredFirstPolarity = null,
        IndustrialCaliperPolarity? preferredSecondPolarity = null)
    {
        bestPair = default;
        if (edges.Count < 2)
        {
            return false;
        }

        IReadOnlyList<IndustrialCaliperEdge> candidates = edges;
        if (edges.Count > MaxEdgesForPairSearch)
        {
            candidates = edges
                .OrderByDescending(static edge => edge.Strength)
                .Take(MaxEdgesForPairSearch)
                .OrderBy(static edge => edge.Position)
                .ToArray();
        }

        var expectedWidth = Math.Max(1.0, expectedEndPos - expectedStartPos);
        var maxStrength = 0.0;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Strength > maxStrength)
            {
                maxStrength = candidates[i].Strength;
            }
        }

        var strengthNorm = Math.Max(maxStrength, 1e-6);

        if (preferredFirstPolarity.HasValue && preferredSecondPolarity.HasValue)
        {
            return TryFindBestScoredPair(
                candidates,
                expectedStartPos,
                expectedEndPos,
                expectedWidth,
                strengthNorm,
                requireOppositePolarity: preferredFirstPolarity.Value != preferredSecondPolarity.Value,
                preferredFirstPolarity,
                preferredSecondPolarity,
                out bestPair);
        }

        var foundOpposite = TryFindBestScoredPair(
            candidates,
            expectedStartPos,
            expectedEndPos,
            expectedWidth,
            strengthNorm,
            requireOppositePolarity: true,
            preferredFirstPolarity: null,
            preferredSecondPolarity: null,
            out bestPair);
        if (foundOpposite)
        {
            return true;
        }

        return TryFindBestScoredPair(
            candidates,
            expectedStartPos,
            expectedEndPos,
            expectedWidth,
            strengthNorm,
            requireOppositePolarity: false,
            preferredFirstPolarity: null,
            preferredSecondPolarity: null,
            out bestPair);
    }

    /// <summary>
    /// 跨扫描线强制主极性对（如 DarkToLight -> LightToDark 亮条带或 LightToDark -> DarkToLight 暗槽）一致性：
    /// 防止个别扫描线因单侧边缘断裂而反向配对到邻近杂散边。
    /// </summary>
    public static IndustrialCaliperEdgePair?[] SelectConsistentEdgePairsAcrossScans(
        IReadOnlyList<IReadOnlyList<IndustrialCaliperEdge>> scanEdges,
        IReadOnlyList<(double ExpectedStartPos, double ExpectedEndPos)> expectedAnchors)
    {
        var count = Math.Min(scanEdges.Count, expectedAnchors.Count);
        var selected = new IndustrialCaliperEdgePair?[count];
        if (count == 0)
        {
            return selected;
        }

        var d2lToL2dWeight = 0.0;
        var l2dToD2lWeight = 0.0;
        var oppositePairCount = 0;

        for (var i = 0; i < count; i++)
        {
            if (!TrySelectBestEdgePair(
                    scanEdges[i],
                    expectedAnchors[i].ExpectedStartPos,
                    expectedAnchors[i].ExpectedEndPos,
                    out var pair))
            {
                continue;
            }

            selected[i] = pair;
            if (pair.First.Polarity != pair.Second.Polarity)
            {
                oppositePairCount++;
                var weight = Math.Max(1.0, 0.5 * (pair.First.Strength + pair.Second.Strength));
                if (pair.First.Polarity == IndustrialCaliperPolarity.DarkToLight)
                {
                    d2lToL2dWeight += weight;
                }
                else
                {
                    l2dToD2lWeight += weight;
                }
            }
        }

        var totalOppositeWeight = d2lToL2dWeight + l2dToD2lWeight;
        if (oppositePairCount >= 4 && totalOppositeWeight > 1e-9)
        {
            var dominantRatio = Math.Max(d2lToL2dWeight, l2dToD2lWeight) / totalOppositeWeight;
            if (dominantRatio >= 0.60)
            {
                var domFirst = d2lToL2dWeight >= l2dToD2lWeight
                    ? IndustrialCaliperPolarity.DarkToLight
                    : IndustrialCaliperPolarity.LightToDark;
                var domSecond = domFirst == IndustrialCaliperPolarity.DarkToLight
                    ? IndustrialCaliperPolarity.LightToDark
                    : IndustrialCaliperPolarity.DarkToLight;

                for (var i = 0; i < count; i++)
                {
                    if (!selected[i].HasValue)
                    {
                        continue;
                    }

                    var current = selected[i]!.Value;
                    if (current.First.Polarity == domFirst && current.Second.Polarity == domSecond)
                    {
                        continue;
                    }

                    if (TrySelectBestEdgePair(
                            scanEdges[i],
                            expectedAnchors[i].ExpectedStartPos,
                            expectedAnchors[i].ExpectedEndPos,
                            out var alignedPair,
                            domFirst,
                            domSecond))
                    {
                        selected[i] = alignedPair;
                    }
                    else
                    {
                        selected[i] = null;
                    }
                }
            }
        }

        return selected;
    }

    public static List<double> ApplyMadOutlierFilter(IReadOnlyList<double> values, double sigmaK)
    {
        if (values.Count <= 2)
        {
            return values.ToList();
        }

        var median = MeasurementStatisticsHelper.ComputeMedian(values);
        var absDeviation = new double[values.Count];
        var maxDeviation = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var dev = Math.Abs(values[i] - median);
            absDeviation[i] = dev;
            if (dev > maxDeviation)
            {
                maxDeviation = dev;
            }
        }

        var mad = MeasurementStatisticsHelper.ComputeMedian(absDeviation);
        var robustSigma = mad * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor;
        if (robustSigma < 1e-6)
        {
            if (maxDeviation < 1e-6)
            {
                return values.ToList();
            }

            // >50% of scanlines agree to < 1e-6 (quantized inliers, MAD == 0).
            // Use bounded 65th-percentile subpixel jitter floored at QuantizedInlierSigmaFloorPx (0.25 px)
            // instead of un-trimmed MeanAD, preserving a near-50% breakdown point even under 30%~45% gross outliers.
            var sortedDeviations = (double[])absDeviation.Clone();
            Array.Sort(sortedDeviations);
            var q65Index = (int)Math.Floor((sortedDeviations.Length - 1) * 0.65);
            var q65 = sortedDeviations[Math.Clamp(q65Index, 0, sortedDeviations.Length - 1)];
            var boundedQ65 = Math.Min(q65, 1.0);
            robustSigma = boundedQ65 > 1e-6
                ? Math.Max(QuantizedInlierSigmaFloorPx, boundedQ65 * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor)
                : QuantizedInlierSigmaFloorPx;
        }

        var threshold = robustSigma * sigmaK;
        var kept = new List<double>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            if (absDeviation[i] <= threshold)
            {
                kept.Add(values[i]);
            }
        }

        return kept;
    }

    public static WidthMeasurementSummary ComputeSummary(
        IReadOnlyList<double> rawWidths,
        int plannedScanCount,
        bool robustMode,
        double outlierSigmaK)
    {
        var usedWidths = robustMode ? ApplyMadOutlierFilter(rawWidths, outlierSigmaK) : rawWidths.ToList();
        if (usedWidths.Count == 0)
        {
            return new WidthMeasurementSummary(
                Array.Empty<double>(),
                0.0,
                0.0,
                0.0,
                0.0,
                0.0,
                0,
                0.0,
                0.0);
        }

        var minWidth = usedWidths[0];
        var maxWidth = usedWidths[0];
        var sum = 0.0;
        for (var i = 0; i < usedWidths.Count; i++)
        {
            var value = usedWidths[i];
            if (value < minWidth)
            {
                minWidth = value;
            }

            if (value > maxWidth)
            {
                maxWidth = value;
            }

            sum += value;
        }

        var meanWidth = sum / usedWidths.Count;
        var p95Width = MeasurementStatisticsHelper.ComputePercentile(usedWidths, 0.95);
        var stdDev = ComputeSampleStandardDeviation(usedWidths, meanWidth);
        var validSampleRate = plannedScanCount > 0
            ? Math.Clamp(usedWidths.Count / (double)plannedScanCount, 0.0, 1.0)
            : 0.0;

        return new WidthMeasurementSummary(
            usedWidths,
            meanWidth,
            minWidth,
            maxWidth,
            p95Width,
            stdDev,
            usedWidths.Count,
            validSampleRate,
            validSampleRate);
    }

    public static double ComputeSampleStandardDeviation(IReadOnlyList<double> values, double mean)
    {
        if (values.Count <= 1)
        {
            return 0.0;
        }

        var sumSquares = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var delta = values[i] - mean;
            sumSquares += delta * delta;
        }

        var variance = sumSquares / (values.Count - 1);
        return Math.Sqrt(Math.Max(0.0, variance));
    }

    public static double AngleDiffDeg(float a, float b)
    {
        var diff = Math.Abs(a - b) % 180.0;
        if (diff > 90.0)
        {
            diff = 180.0 - diff;
        }

        return diff;
    }

    public static double DistancePointToLine(double px, double py, LineData line)
    {
        double sx = line.StartX;
        double sy = line.StartY;
        double dx = (double)line.EndX - sx;
        double dy = (double)line.EndY - sy;
        var denom = Math.Sqrt((dx * dx) + (dy * dy));
        if (denom < 1e-9)
        {
            return 0.0;
        }

        return Math.Abs(((px - sx) * dy) - ((py - sy) * dx)) / denom;
    }

    public static double Distance(Position start, Position end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public static Position ProjectPointToLine(double px, double py, LineData line)
    {
        var dx = line.EndX - line.StartX;
        var dy = line.EndY - line.StartY;
        var norm2 = (dx * dx) + (dy * dy);
        if (norm2 < 1e-9)
        {
            return new Position(line.StartX, line.StartY);
        }

        var t = (((px - line.StartX) * dx) + ((py - line.StartY) * dy)) / norm2;
        return new Position(line.StartX + (t * dx), line.StartY + (t * dy));
    }

    public static bool TryIntersectAxisWithLine(
        double px,
        double py,
        double angleDeg,
        LineData line,
        out Position intersection,
        out double distance)
    {
        var angleRad = angleDeg * Math.PI / 180.0;
        var axisDx = Math.Cos(angleRad);
        var axisDy = Math.Sin(angleRad);
        var lineDx = line.EndX - line.StartX;
        var lineDy = line.EndY - line.StartY;

        var denominator = (axisDx * lineDy) - (axisDy * lineDx);
        if (Math.Abs(denominator) < 1e-9)
        {
            intersection = new Position(px, py);
            distance = 0.0;
            return false;
        }

        var deltaX = line.StartX - px;
        var deltaY = line.StartY - py;
        var axisT = ((deltaX * lineDy) - (deltaY * lineDx)) / denominator;

        intersection = new Position(px + (axisT * axisDx), py + (axisT * axisDy));
        distance = Distance(new Position(px, py), intersection);
        return double.IsFinite(distance);
    }

    public static bool TryIntersectRayWithLine(
        double px,
        double py,
        double angleDeg,
        LineData line,
        out Position intersection,
        out double distance)
    {
        var angleRad = angleDeg * Math.PI / 180.0;
        var rayDx = Math.Cos(angleRad);
        var rayDy = Math.Sin(angleRad);
        var lineDx = line.EndX - line.StartX;
        var lineDy = line.EndY - line.StartY;

        var denominator = (rayDx * lineDy) - (rayDy * lineDx);
        if (Math.Abs(denominator) < 1e-9)
        {
            intersection = new Position(px, py);
            distance = 0.0;
            return false;
        }

        var deltaX = line.StartX - px;
        var deltaY = line.StartY - py;
        var rayT = ((deltaX * lineDy) - (deltaY * lineDx)) / denominator;
        if (rayT < 0.0)
        {
            intersection = new Position(px, py);
            distance = 0.0;
            return false;
        }

        intersection = new Position(px + (rayT * rayDx), py + (rayT * rayDy));
        distance = Distance(new Position(px, py), intersection);
        return true;
    }

    private static bool TryFindBestScoredPair(
        IReadOnlyList<IndustrialCaliperEdge> edges,
        double expectedStartPos,
        double expectedEndPos,
        double expectedWidth,
        double strengthNorm,
        bool requireOppositePolarity,
        IndustrialCaliperPolarity? preferredFirstPolarity,
        IndustrialCaliperPolarity? preferredSecondPolarity,
        out IndustrialCaliperEdgePair bestPair)
    {
        bestPair = default;
        var found = false;
        var bestScore = double.NegativeInfinity;
        var corridorTolerance = expectedWidth * 0.03;

        for (var i = 0; i < edges.Count - 1; i++)
        {
            var first = edges[i];
            if (preferredFirstPolarity.HasValue && first.Polarity != preferredFirstPolarity.Value)
            {
                continue;
            }

            for (var j = i + 1; j < edges.Count; j++)
            {
                var second = edges[j];
                if (preferredSecondPolarity.HasValue && second.Polarity != preferredSecondPolarity.Value)
                {
                    continue;
                }

                if (requireOppositePolarity && first.Polarity == second.Polarity)
                {
                    continue;
                }

                var pairWidth = second.Position - first.Position;
                if (pairWidth <= 1e-6)
                {
                    continue;
                }

                var startError = Math.Abs(first.Position - expectedStartPos) / expectedWidth;
                var endError = Math.Abs(second.Position - expectedEndPos) / expectedWidth;
                var widthError = Math.Abs(pairWidth - expectedWidth) / expectedWidth;
                var strengthScore = (first.Strength + second.Strength) / (2.0 * strengthNorm);

                // Edges strictly inside the ManualLines corridor [expectedStartPos, expectedEndPos] receive
                // a gentler anchor penalty than external background clutter outside the reference lines,
                // while strong true edges dominate weak boundary noise.
                var firstInsideCorridor = first.Position >= (expectedStartPos - corridorTolerance) &&
                                          first.Position <= (expectedEndPos + corridorTolerance);
                var secondInsideCorridor = second.Position >= (expectedStartPos - corridorTolerance) &&
                                           second.Position <= (expectedEndPos + corridorTolerance);
                var startWeight = firstInsideCorridor ? 0.55 : 0.95;
                var endWeight = secondInsideCorridor ? 0.55 : 0.95;

                var score = (1.60 * strengthScore)
                            - (startWeight * startError)
                            - (endWeight * endError)
                            - (0.35 * widthError);
                if (!found || score > bestScore)
                {
                    found = true;
                    bestScore = score;
                    bestPair = new IndustrialCaliperEdgePair(first, second);
                }
            }
        }

        return found;
    }

    private static bool HasExplicitParameterValue(Operator @operator, string name, out object raw)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            raw = null!;
            return false;
        }

        if (parameter.Value is JsonElement je && je.ValueKind == JsonValueKind.Null)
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
        switch (raw)
        {
            case bool:
                return false;
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case byte b:
                value = b;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f);
                return true;
            case string s:
                return int.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetInt32(out var jsonInt))
                {
                    value = jsonInt;
                    return true;
                }

                if (jsonElement.ValueKind == JsonValueKind.String &&
                    int.TryParse(jsonElement.GetString()?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedJsonInt))
                {
                    value = parsedJsonInt;
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private static bool TryParseStrictDouble(object raw, out double value)
    {
        value = double.NaN;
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
            case short s:
                value = s;
                return true;
            case byte b:
                value = b;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s:
                return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                    && double.IsFinite(value);
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetDouble(out var jd))
                {
                    value = jd;
                    return double.IsFinite(jd);
                }

                if (jsonElement.ValueKind == JsonValueKind.String &&
                    double.TryParse(jsonElement.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd))
                {
                    value = jsd;
                    return double.IsFinite(jsd);
                }

                return false;
            default:
                return false;
        }
    }
}

public sealed class WidthMeasurementImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var targetPorts = imageInputPorts is { Count: > 0 } ? imageInputPorts : [WidthMeasurementCore.ImageInputPort];
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            WidthMeasurementCore.AdmittedDepths,
            WidthMeasurementCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are supported for multi-scan subpixel caliper width measurement; multi-channel CV_16S/CV_64F use BT.601 channel split conversion and non-8U inputs are linearly scaled to CV_8UC1 working luminance without overflow.",
            static (depth, channels) =>
                depth == WidthMeasurementCore.DepthCv8U && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
            "Non-CV_8UC1 inputs are converted to single-channel CV_8UC1 working luminance via BT.601 channel weighting and overflow-safe linear range scaling.",
            "Output Image is a CV_8UC3 visualization canvas with reference lines, sampled subpixel caliper lines, endpoint markers, and width statistics overlaid using safe local SubMat drawing.",
            "Floating-point CV_32F and CV_64F inputs reject NaN and Infinity fail-closed with IMAGE_NONFINITE_INPUT.",
            evidence,
            failureCode: WidthMeasurementCore.FailureCodeNonFiniteInput,
            inputValuePolicy: static depth =>
                depth is WidthMeasurementCore.DepthCv32F or WidthMeasurementCore.DepthCv64F
                    ? ImageContractInputValuePolicy.RejectNonFinite
                    : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            WidthMeasurementCore.AdmittedDepths,
            WidthMeasurementCore.RejectedChannels,
            "Two-channel images are outside the supported WidthMeasurement input contract (supported channels: 1, 3, 4).",
            WidthMeasurementCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            WidthMeasurementCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not supported for WidthMeasurement input images.",
            WidthMeasurementCore.FailureCodeDepthUnsupported,
            evidence));

        return targetPorts.Select(port => new ImageInputContract(
            port,
            WidthMeasurementCore.AdmittedDepths,
            WidthMeasurementCore.AdmittedChannels,
            [WidthMeasurementCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "CV_8UC1 used directly; 3/4-channel inputs converted via BT.601 luminance weighting (channel split for CV_16S/CV_64F) and non-8U inputs scaled via overflow-safe linear range scaling.",
            "Output Image is CV_8UC3 with safe local SubMat overlay supporting wide canvases up to 32768 px.",
            "Non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "OverflowSafeLinearRangeScaling_RejectNonFiniteFor32FAnd64F",
            WidthMeasurementCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
