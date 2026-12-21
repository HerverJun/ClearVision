// LocalDeformableMatchingCore.cs
// Pure managed core logic and exact 28-variant image contract provider for LocalDeformableMatchingOperator.
// Zero OpenCvSharp native calls.

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct LocalDeformableMatchingPoint2D(double X, double Y);

internal readonly record struct LocalDeformableMatchingRect(int X, int Y, int Width, int Height)
{
    public int Left => X;
    public int Top => Y;
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long Area => Math.Max(0L, Width) * Math.Max(0L, Height);
}

internal readonly record struct LocalDeformableMatchingCandidateRankingKey(
    bool IsSuccess,
    bool VerificationPassed,
    double Score,
    double CandidateScore,
    int BoundingBoxX,
    int BoundingBoxY,
    int CandidateIndex);

internal sealed record LocalDeformableMatchingParameters(
    string TemplatePath,
    int PyramidLevels,
    int TpsGridSize,
    double TpsLambda,
    double MaxDeformation,
    double OcclusionThreshold,
    double MinMatchScore,
    bool EnableFallback,
    int MaxIterations,
    double ConvergenceThreshold,
    int MaxMatches,
    double CandidateThreshold,
    bool EnableNms,
    double NmsThreshold,
    bool ParallelCandidates);

internal static class LocalDeformableMatchingCore
{
    public const int DefaultPyramidLevels = 3;
    public const int MinPyramidLevels = 1;
    public const int MaxPyramidLevels = 6;

    public const int DefaultTpsGridSize = 4;
    public const int MinTpsGridSize = 2;
    public const int MaxTpsGridSize = 8;

    public const double DefaultTpsLambda = 0.01;
    public const double MinTpsLambda = 0.001;
    public const double MaxTpsLambda = 1.0;

    public const double DefaultMaxDeformation = 20.0;
    public const double MinMaxDeformation = 5.0;
    public const double MaxMaxDeformation = 100.0;

    public const double DefaultOcclusionThreshold = 0.3;
    public const double MinOcclusionThreshold = 0.1;
    public const double MaxOcclusionThreshold = 0.9;

    public const double DefaultMinMatchScore = 0.6;
    public const double MinMinMatchScore = 0.0;
    public const double MaxMinMatchScore = 1.0;

    public const bool DefaultEnableFallback = false;

    public const int DefaultMaxIterations = 5;
    public const int MinMaxIterations = 1;
    public const int MaxMaxIterations = 20;

    public const double DefaultConvergenceThreshold = 0.5;
    public const double MinConvergenceThreshold = 0.1;
    public const double MaxConvergenceThreshold = 5.0;

    public const int DefaultMaxMatches = 5;
    public const int MinMaxMatches = 1;
    public const int MaxMaxMatches = 20;

    public const double DefaultCandidateThreshold = 0.65;
    public const double MinCandidateThreshold = 0.1;
    public const double MaxCandidateThreshold = 1.0;

    public const bool DefaultEnableNms = true;

    public const double DefaultNmsThreshold = 0.35;
    public const double MinNmsThreshold = 0.0;
    public const double MaxNmsThreshold = 1.0;

    public const bool DefaultParallelCandidates = true;

    public const double SafeLambdaFloor = 1e-4;
    public const double LargeCanvasSpanThreshold = 8192.0;
    public const int MaxCanvasDimension = 32768;

    private static readonly string[] CanonicalInputPorts = ["Image", "Template"];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out LocalDeformableMatchingParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        if (!TryReadOptionalStringParam(@operator, "TemplatePath", string.Empty, out var templatePath))
            return Fail("TemplatePath must be a string value.", out error);

        if (!TryReadStrictIntParam(@operator, "PyramidLevels", DefaultPyramidLevels, out var pyramidLevels) ||
            pyramidLevels < MinPyramidLevels || pyramidLevels > MaxPyramidLevels)
            return Fail($"PyramidLevels must be an integer between {MinPyramidLevels} and {MaxPyramidLevels}.", out error);

        if (!TryReadStrictIntParam(@operator, "TPSGridSize", DefaultTpsGridSize, out var tpsGridSize) ||
            tpsGridSize < MinTpsGridSize || tpsGridSize > MaxTpsGridSize)
            return Fail($"TPSGridSize must be an integer between {MinTpsGridSize} and {MaxTpsGridSize}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "TPSLambda", DefaultTpsLambda, out var tpsLambda) ||
            tpsLambda < MinTpsLambda || tpsLambda > MaxTpsLambda)
            return Fail($"TPSLambda must be a finite number between {MinTpsLambda} and {MaxTpsLambda}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "MaxDeformation", DefaultMaxDeformation, out var maxDeformation) ||
            maxDeformation < MinMaxDeformation || maxDeformation > MaxMaxDeformation)
            return Fail($"MaxDeformation must be a finite number between {MinMaxDeformation} and {MaxMaxDeformation}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "OcclusionThreshold", DefaultOcclusionThreshold, out var occlusionThreshold) ||
            occlusionThreshold < MinOcclusionThreshold || occlusionThreshold > MaxOcclusionThreshold)
            return Fail($"OcclusionThreshold must be a finite number between {MinOcclusionThreshold} and {MaxOcclusionThreshold}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "MinMatchScore", DefaultMinMatchScore, out var minMatchScore) ||
            minMatchScore < MinMinMatchScore || minMatchScore > MaxMinMatchScore)
            return Fail($"MinMatchScore must be a finite number between {MinMinMatchScore} and {MaxMinMatchScore}.", out error);

        if (!TryReadStrictBoolParam(@operator, "EnableFallback", DefaultEnableFallback, out var enableFallback))
            return Fail("EnableFallback must be a boolean value.", out error);

        if (!TryReadStrictIntParam(@operator, "MaxIterations", DefaultMaxIterations, out var maxIterations) ||
            maxIterations < MinMaxIterations || maxIterations > MaxMaxIterations)
            return Fail($"MaxIterations must be an integer between {MinMaxIterations} and {MaxMaxIterations}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "ConvergenceThreshold", DefaultConvergenceThreshold, out var convergenceThreshold) ||
            convergenceThreshold < MinConvergenceThreshold || convergenceThreshold > MaxConvergenceThreshold)
            return Fail($"ConvergenceThreshold must be a finite number between {MinConvergenceThreshold} and {MaxConvergenceThreshold}.", out error);

        if (!TryReadStrictIntParam(@operator, "MaxMatches", DefaultMaxMatches, out var maxMatches) ||
            maxMatches < MinMaxMatches || maxMatches > MaxMaxMatches)
            return Fail($"MaxMatches must be an integer between {MinMaxMatches} and {MaxMaxMatches}.", out error);

        if (!TryReadStrictDoubleParam(@operator, "CandidateThreshold", DefaultCandidateThreshold, out var candidateThreshold) ||
            candidateThreshold < MinCandidateThreshold || candidateThreshold > MaxCandidateThreshold)
            return Fail($"CandidateThreshold must be a finite number between {MinCandidateThreshold} and {MaxCandidateThreshold}.", out error);

        if (!TryReadStrictBoolParam(@operator, "EnableNms", DefaultEnableNms, out var enableNms))
            return Fail("EnableNms must be a boolean value.", out error);

        // Physically isolate NmsThreshold when EnableNms != true: ignore dirty or out-of-range values.
        var nmsThreshold = DefaultNmsThreshold;
        if (enableNms)
        {
            if (!TryReadStrictDoubleParam(@operator, "NmsThreshold", DefaultNmsThreshold, out nmsThreshold) ||
                nmsThreshold < MinNmsThreshold || nmsThreshold > MaxNmsThreshold)
                return Fail($"NmsThreshold must be a finite number between {MinNmsThreshold} and {MaxNmsThreshold}.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "ParallelCandidates", DefaultParallelCandidates, out var parallelCandidates))
            return Fail("ParallelCandidates must be a boolean value.", out error);

        parameters = new LocalDeformableMatchingParameters(
            templatePath,
            pyramidLevels,
            tpsGridSize,
            tpsLambda,
            maxDeformation,
            occlusionThreshold,
            minMatchScore,
            enableFallback,
            maxIterations,
            convergenceThreshold,
            maxMatches,
            candidateThreshold,
            enableNms,
            nmsThreshold,
            parallelCandidates);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out Dictionary<string, object>? normalizedInputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            normalizedInputs = null;
            return true;
        }

        normalizedInputs = new Dictionary<string, object>(StringComparer.Ordinal);
        var replacements = new List<(string OriginalKey, string CanonicalKey, object Value)>();

        foreach (var kvp in inputs)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key))
            {
                return Fail("Input port name cannot be empty.", out error);
            }

            var canonical = CanonicalInputPorts.FirstOrDefault(
                port => string.Equals(port, kvp.Key, StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
            {
                // Preserve FlowExecutionService-injected parameter and runtime context entries.
                continue;
            }

            if (normalizedInputs.ContainsKey(canonical))
            {
                return Fail($"Duplicate input port '{kvp.Key}' conflicts with canonical port '{canonical}'.", out error);
            }

            normalizedInputs[canonical] = kvp.Value;
            if (!string.Equals(kvp.Key, canonical, StringComparison.Ordinal))
            {
                replacements.Add((kvp.Key, canonical, kvp.Value));
            }
        }

        foreach (var (originalKey, canonicalKey, value) in replacements)
        {
            inputs.Remove(originalKey);
            inputs[canonicalKey] = value;
        }

        return true;
    }

    public static double ClampRegularizationLambda(double lambda)
    {
        if (!double.IsFinite(lambda) || lambda <= 0.0)
        {
            return SafeLambdaFloor;
        }

        return Math.Max(SafeLambdaFloor, lambda);
    }

    public static bool ValidateControlGrid(int gridSize, double width, double height, out string failureReason)
    {
        if (gridSize < MinTpsGridSize || gridSize > MaxTpsGridSize)
        {
            failureReason = $"Control grid size {gridSize} must be between {MinTpsGridSize} and {MaxTpsGridSize}.";
            return false;
        }

        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0.0 || height <= 0.0)
        {
            failureReason = "Control grid dimensions must be finite and positive.";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    public static bool AreControlPointsDegenerate(
        IReadOnlyList<LocalDeformableMatchingPoint2D> points,
        double minAreaThreshold = 1e-2)
    {
        if (points.Count < 3)
        {
            return true;
        }

        var minX = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var minY = double.PositiveInfinity;
        var maxY = double.NegativeInfinity;

        for (var i = 0; i < points.Count; i++)
        {
            var pt = points[i];
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y))
            {
                return true;
            }

            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
        }

        if (maxX - minX <= 1e-6 || maxY - minY <= 1e-6)
        {
            return true;
        }

        for (var i = 0; i < points.Count - 2; i++)
        {
            for (var j = i + 1; j < points.Count - 1; j++)
            {
                for (var k = j + 1; k < points.Count; k++)
                {
                    var area = Math.Abs(
                        (points[j].X - points[i].X) * (points[k].Y - points[i].Y) -
                        (points[j].Y - points[i].Y) * (points[k].X - points[i].X));
                    if (double.IsFinite(area) && area > minAreaThreshold)
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    public static double ComputeDisplacementMagnitude(
        LocalDeformableMatchingPoint2D referencePoint,
        LocalDeformableMatchingPoint2D deformedPoint)
    {
        if (!double.IsFinite(referencePoint.X) || !double.IsFinite(referencePoint.Y) ||
            !double.IsFinite(deformedPoint.X) || !double.IsFinite(deformedPoint.Y))
        {
            return double.NaN;
        }

        var dx = deformedPoint.X - referencePoint.X;
        var dy = deformedPoint.Y - referencePoint.Y;
        var magnitude = Math.Sqrt((dx * dx) + (dy * dy));
        return double.IsFinite(magnitude) ? magnitude : double.NaN;
    }

    public static LocalDeformableMatchingPoint2D ClampDeformationDisplacement(
        LocalDeformableMatchingPoint2D referencePoint,
        LocalDeformableMatchingPoint2D candidatePoint,
        double maxDeformation)
    {
        if (!double.IsFinite(referencePoint.X) || !double.IsFinite(referencePoint.Y))
        {
            return new LocalDeformableMatchingPoint2D(0.0, 0.0);
        }

        if (!double.IsFinite(candidatePoint.X) || !double.IsFinite(candidatePoint.Y))
        {
            return referencePoint;
        }

        if (!double.IsFinite(maxDeformation) || maxDeformation < 0.0)
        {
            return referencePoint;
        }

        var dx = candidatePoint.X - referencePoint.X;
        var dy = candidatePoint.Y - referencePoint.Y;
        var magnitude = Math.Sqrt((dx * dx) + (dy * dy));
        if (!double.IsFinite(magnitude))
        {
            return referencePoint;
        }

        if (magnitude <= maxDeformation || magnitude <= 1e-6)
        {
            return candidatePoint;
        }

        var scale = maxDeformation / magnitude;
        return new LocalDeformableMatchingPoint2D(
            referencePoint.X + (dx * scale),
            referencePoint.Y + (dy * scale));
    }

    public static double ComputeMeanDeformationMagnitude(
        IReadOnlyList<LocalDeformableMatchingPoint2D> controlPoints,
        IReadOnlyList<LocalDeformableMatchingPoint2D> deformedPoints)
    {
        var count = Math.Min(controlPoints.Count, deformedPoints.Count);
        if (count == 0)
        {
            return 0.0;
        }

        var sum = 0.0;
        var validCount = 0;
        for (var i = 0; i < count; i++)
        {
            var mag = ComputeDisplacementMagnitude(controlPoints[i], deformedPoints[i]);
            if (double.IsFinite(mag))
            {
                sum += mag;
                validCount++;
            }
        }

        return validCount == 0 ? 0.0 : sum / validCount;
    }

    public static double ComputeOcclusionRate(long occludedPixels, long supportPixels)
    {
        if (supportPixels <= 0)
        {
            return 1.0;
        }

        if (occludedPixels <= 0)
        {
            return 0.0;
        }

        return Math.Clamp(occludedPixels / (double)supportPixels, 0.0, 1.0);
    }

    public static double ComputeScoreWithOcclusionPenalty(
        double normalizedCorrelation,
        double visibleRatio,
        double meanError,
        double occlusionRate,
        double occlusionThreshold)
    {
        if (!double.IsFinite(normalizedCorrelation) ||
            !double.IsFinite(visibleRatio) ||
            !double.IsFinite(meanError) ||
            !double.IsFinite(occlusionRate) ||
            !double.IsFinite(occlusionThreshold))
        {
            return 0.0;
        }

        var corrScore = (Math.Clamp(normalizedCorrelation, -1.0, 1.0) + 1.0) * 0.5;
        var vis = Math.Clamp(visibleRatio, 0.0, 1.0);
        var errorScore = 1.0 - Math.Clamp(meanError / 255.0, 0.0, 1.0);
        var baseScore = Math.Clamp((corrScore * 0.7) + (vis * 0.2) + (errorScore * 0.1), 0.0, 1.0);

        var clampedRate = Math.Clamp(occlusionRate, 0.0, 1.0);
        var clampedThreshold = Math.Clamp(occlusionThreshold, 0.0, 1.0 - 1e-6);
        var penalty = clampedRate <= clampedThreshold
            ? 1.0
            : Math.Max(0.0, 1.0 - ((clampedRate - clampedThreshold) / Math.Max(1e-6, 1.0 - clampedThreshold)));

        return Math.Clamp(baseScore * penalty, 0.0, 1.0);
    }

    public static double ComputeIoU(LocalDeformableMatchingRect a, LocalDeformableMatchingRect b)
    {
        if (a.Width <= 0 || a.Height <= 0 || b.Width <= 0 || b.Height <= 0)
        {
            return 0.0;
        }

        var x1 = Math.Max((long)a.X, b.X);
        var y1 = Math.Max((long)a.Y, b.Y);
        var x2 = Math.Min((long)a.X + a.Width, (long)b.X + b.Width);
        var y2 = Math.Min((long)a.Y + a.Height, (long)b.Y + b.Height);

        var intersectionW = Math.Max(0L, x2 - x1);
        var intersectionH = Math.Max(0L, y2 - y1);
        var intersection = intersectionW * intersectionH;
        if (intersection <= 0L)
        {
            return 0.0;
        }

        var union = a.Area + b.Area - intersection;
        return union <= 0L ? 0.0 : Math.Clamp(intersection / (double)union, 0.0, 1.0);
    }

    public static int CompareCandidateRankingKeys(
        LocalDeformableMatchingCandidateRankingKey left,
        LocalDeformableMatchingCandidateRankingKey right)
    {
        var leftScore = double.IsFinite(left.Score) ? left.Score : double.NegativeInfinity;
        var rightScore = double.IsFinite(right.Score) ? right.Score : double.NegativeInfinity;
        var cmp = rightScore.CompareTo(leftScore); // descending
        if (cmp != 0) return cmp;

        var leftCand = double.IsFinite(left.CandidateScore) ? left.CandidateScore : double.NegativeInfinity;
        var rightCand = double.IsFinite(right.CandidateScore) ? right.CandidateScore : double.NegativeInfinity;
        cmp = rightCand.CompareTo(leftCand); // descending
        if (cmp != 0) return cmp;

        cmp = left.BoundingBoxY.CompareTo(right.BoundingBoxY); // ascending
        if (cmp != 0) return cmp;

        cmp = left.BoundingBoxX.CompareTo(right.BoundingBoxX); // ascending
        if (cmp != 0) return cmp;

        return left.CandidateIndex.CompareTo(right.CandidateIndex); // ascending
    }

    public static List<T> SelectAcceptedCandidatesDeterministic<T>(
        IEnumerable<T> candidates,
        Func<T, LocalDeformableMatchingCandidateRankingKey> keySelector,
        Func<T, LocalDeformableMatchingRect> boxSelector,
        double minMatchScore,
        bool enableNms,
        double nmsThreshold,
        int maxMatches)
    {
        if (maxMatches <= 0)
        {
            return new List<T>();
        }

        var ordered = candidates
            .Select(item => (Item: item, Key: keySelector(item), Box: boxSelector(item)))
            .Where(x => x.Key.IsSuccess && x.Key.VerificationPassed && double.IsFinite(x.Key.Score) && x.Key.Score >= minMatchScore)
            .OrderBy(static x => x.Key, Comparer<LocalDeformableMatchingCandidateRankingKey>.Create(CompareCandidateRankingKeys))
            .ToList();

        if (!enableNms)
        {
            return ordered.Take(maxMatches).Select(static x => x.Item).ToList();
        }

        var selected = new List<(T Item, LocalDeformableMatchingRect Box)>();
        foreach (var entry in ordered)
        {
            var overlaps = selected.Any(existing => ComputeIoU(existing.Box, entry.Box) > nmsThreshold);
            if (!overlaps)
            {
                selected.Add((entry.Item, entry.Box));
            }

            if (selected.Count >= maxMatches)
            {
                break;
            }
        }

        return selected.Select(static x => x.Item).ToList();
    }

    public static T? SelectBestCandidateDeterministic<T>(
        IEnumerable<T> candidates,
        Func<T, LocalDeformableMatchingCandidateRankingKey> keySelector) where T : class
    {
        return candidates
            .Select(item => (Item: item, Key: keySelector(item)))
            .OrderBy(static x => x.Key, Comparer<LocalDeformableMatchingCandidateRankingKey>.Create(CompareCandidateRankingKeys))
            .Select(static x => x.Item)
            .FirstOrDefault();
    }

    public static IReadOnlyList<(LocalDeformableMatchingPoint2D Start, LocalDeformableMatchingPoint2D End)> SubdivideLineSegment(
        LocalDeformableMatchingPoint2D start,
        LocalDeformableMatchingPoint2D end,
        double maxSpan = LargeCanvasSpanThreshold)
    {
        if (!double.IsFinite(start.X) || !double.IsFinite(start.Y) ||
            !double.IsFinite(end.X) || !double.IsFinite(end.Y))
        {
            return Array.Empty<(LocalDeformableMatchingPoint2D, LocalDeformableMatchingPoint2D)>();
        }

        var safeMaxSpan = double.IsFinite(maxSpan) && maxSpan > 1.0 ? maxSpan : LargeCanvasSpanThreshold;
        var span = Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
        if (span <= safeMaxSpan)
        {
            return [(start, end)];
        }

        var segments = (int)Math.Ceiling(span / safeMaxSpan);
        var result = new List<(LocalDeformableMatchingPoint2D, LocalDeformableMatchingPoint2D)>(segments);
        var prev = start;
        for (var i = 1; i <= segments; i++)
        {
            var t = i / (double)segments;
            var next = i == segments
                ? end
                : new LocalDeformableMatchingPoint2D(
                    start.X + ((end.X - start.X) * t),
                    start.Y + ((end.Y - start.Y) * t));
            result.Add((prev, next));
            prev = next;
        }

        return result;
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value) =>
        TryReadStrictIntValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value) =>
        TryReadStrictDoubleValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value) =>
        TryReadStrictBoolValue(FindRaw(@operator, paramName), defaultValue, out value);

    public static bool TryReadStrictIntValue(object? raw, int defaultValue, out int value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = default;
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
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f;
                return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec;
                return true;
            case string text when int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictDoubleValue(object? raw, double defaultValue, out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool:
                value = double.NaN;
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
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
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
            case string text when double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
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

    public static bool TryReadStrictBoolValue(object? raw, bool defaultValue, out bool value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string text when bool.TryParse(text.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je:
                value = je.GetBoolean();
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                bool.TryParse(je.GetString()?.Trim(), out var jsb):
                value = jsb;
                return true;
            default:
                value = default;
                return false;
        }
    }

    private static bool TryReadOptionalStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string text)
        {
            value = text.Trim();
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = (je.GetString() ?? string.Empty).Trim();
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static object? FindRaw(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class LocalDeformableMatchingExactImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];
    private static readonly string[] DefaultPorts = ["Image", "Template"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isFloat = string.Equals(depth, "CV_32F", StringComparison.Ordinal);
                var verification = depth == "CV_8U" && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    isFloat
                        ? "Finite 32-bit floating-point grayscale, BGR, or BGRA input is converted to 8-bit working grayscale before ORB/MLS matching."
                        : "ORB/template/MLS paths support 8U/16U grayscale, BGR, and BGRA inputs via explicit conversion to CV_8UC1.",
                    ImageContractAdmission.Allowed,
                    verification,
                    "C3/C4 -> Gray; non-8U gray -> explicit affine range quantization to CV_8UC1 prior to ORB/template/MLS matching.",
                    "Visualization output Image is CV_8UC3; OcclusionMask output remains CV_8UC1.",
                    "8-bit 0..255 working intensity domain for feature extraction and occlusion scoring.",
                    isFloat ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    isFloat ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_STAGE12_REGRESSION"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout for local deformable matching.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    "Unsupported bit depth for local deformable matching.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for 8U, 16U, and finite 32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range scaling to CV_8UC1 prior to feature extraction and template matching.",
            "Visualization Image output is CV_8UC3; OcclusionMask output is CV_8UC1.",
            "8-bit 0..255 working intensity domain.",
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
            "No output; rejected prior to native image processing.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_STAGE12_REGRESSION");
}
