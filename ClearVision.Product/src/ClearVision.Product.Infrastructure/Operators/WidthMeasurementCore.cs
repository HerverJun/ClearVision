using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct WidthScanConfig(
    int SampleCount,
    int MultiScanCount,
    bool HasExplicitSampleCount,
    bool HasExplicitMultiScanCount);

internal readonly record struct CaliperScanSegment(
    Position ScanStart,
    Position ScanEnd,
    double SegmentLength,
    double ScanLength,
    double ExpectedStartPos,
    double ExpectedEndPos,
    int ProfileSampleCount,
    double AveragingThickness);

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

internal static class WidthMeasurementCore
{
    internal const int DefaultSampleCount = 24;
    internal const int MinScanCount = 10;
    internal const int MaxScanCount = 256;
    internal const double MinOutlierSigmaK = 0.5;
    internal const double MaxOutlierSigmaK = 10.0;
    internal const double MinSegmentLengthPx = 4.0;

    // Normal-consistency scale factor sqrt(pi / 2) for MeanAD fallback when MAD == 0.
    private const double NormalConsistencyMeanAdScaleFactor = 1.2533141373155002;
    private const int MaxEdgesForPairSearch = 64;

    private static readonly string[] ValidMeasureModes = ["AutoEdge", "ManualLines"];
    private static readonly string[] ValidDirections = ["Perpendicular", "Custom"];

    public static WidthScanConfig ResolveScanConfig(Operator @operator)
    {
        var hasExplicitSampleCount = TryReadIntParameter(@operator, "SampleCount", out var sampleCount);
        if (!hasExplicitSampleCount)
        {
            // Keep a read-only migration path for historical flows that still store NumSamples.
            if (TryReadIntParameter(@operator, "NumSamples", out var legacyNumSamples))
            {
                sampleCount = legacyNumSamples;
                hasExplicitSampleCount = true;
            }
            else
            {
                sampleCount = DefaultSampleCount;
            }
        }

        var hasExplicitMultiScanCount = TryReadIntParameter(@operator, "MultiScanCount", out var multiScanCount);
        if (!hasExplicitMultiScanCount)
        {
            multiScanCount = sampleCount;
        }

        return new WidthScanConfig(
            sampleCount,
            multiScanCount,
            hasExplicitSampleCount,
            hasExplicitMultiScanCount);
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
        for (var i = 0; i < scanCount; i++)
        {
            var t = scanCount <= 1 ? 0.0 : (double)i / (scanCount - 1);
            var referenceStart = new Position(
                line1.StartX + ((line1.EndX - line1.StartX) * t),
                line1.StartY + ((line1.EndY - line1.StartY) * t));

            Position referenceEnd;
            if (isCustom)
            {
                if (!TryIntersectRayWithLine(referenceStart.X, referenceStart.Y, customAngle, line2, out referenceEnd, out _))
                {
                    continue;
                }
            }
            else
            {
                referenceEnd = ProjectPointToLine(referenceStart.X, referenceStart.Y, line2);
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
        var profileSampleCount = Math.Max((int)Math.Ceiling(scanLength * 4.0), 48);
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

    public static bool TrySelectBestEdgePair(
        IReadOnlyList<IndustrialCaliperEdge> edges,
        double expectedStartPos,
        double expectedEndPos,
        out IndustrialCaliperEdgePair bestPair)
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

        var foundOpposite = TryFindBestScoredPair(
            candidates,
            expectedStartPos,
            expectedEndPos,
            expectedWidth,
            strengthNorm,
            requireOppositePolarity: true,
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
            out bestPair);
    }

    public static List<double> ApplyMadOutlierFilter(IReadOnlyList<double> values, double sigmaK)
    {
        if (values.Count <= 2)
        {
            return values.ToList();
        }

        var median = MeasurementStatisticsHelper.ComputeMedian(values);
        var absDeviation = new double[values.Count];
        var deviationSum = 0.0;
        for (var i = 0; i < values.Count; i++)
        {
            var dev = Math.Abs(values[i] - median);
            absDeviation[i] = dev;
            deviationSum += dev;
        }

        var mad = MeasurementStatisticsHelper.ComputeMedian(absDeviation);
        var robustSigma = mad * MeasurementStatisticsHelper.NormalConsistencyMadScaleFactor;
        if (robustSigma < 1e-6)
        {
            var meanAbsDeviation = deviationSum / values.Count;
            if (meanAbsDeviation < 1e-6)
            {
                return values.ToList();
            }

            // When >50% of samples are identical (MAD == 0), fall back to MeanAD scaling
            // so isolated gross outliers are still rejected instead of bypassing the filter.
            robustSigma = meanAbsDeviation * NormalConsistencyMeanAdScaleFactor;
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
        var a = line.EndY - line.StartY;
        var b = line.StartX - line.EndX;
        var c = (line.EndX * line.StartY) - (line.StartX * line.EndY);
        var denom = Math.Sqrt((a * a) + (b * b));
        if (denom < 1e-9)
        {
            return 0.0;
        }

        return Math.Abs((a * px) + (b * py) + c) / denom;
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
        out IndustrialCaliperEdgePair bestPair)
    {
        bestPair = default;
        var found = false;
        var bestScore = double.NegativeInfinity;

        for (var i = 0; i < edges.Count - 1; i++)
        {
            var first = edges[i];
            for (var j = i + 1; j < edges.Count; j++)
            {
                var second = edges[j];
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

                var score = strengthScore - (0.85 * (startError + endError)) - (0.50 * widthError);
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

    private static bool TryReadIntParameter(Operator @operator, string name, out int value)
    {
        value = 0;
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (parameter?.Value == null)
        {
            return false;
        }

        var raw = parameter.Value;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d);
                return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f);
                return true;
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetInt32(out var jsonInt))
                {
                    value = jsonInt;
                    return true;
                }

                if (jsonElement.ValueKind == JsonValueKind.String &&
                    int.TryParse(jsonElement.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedJsonInt))
                {
                    value = parsedJsonInt;
                    return true;
                }

                return false;
            default:
                return int.TryParse(raw.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
    }
}
