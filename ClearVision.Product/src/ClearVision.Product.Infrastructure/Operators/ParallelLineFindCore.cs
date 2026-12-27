// ParallelLineFindCore.cs
// 平行线查找算子纯托管核心逻辑（零 OpenCV 原生依赖）

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ParallelLineInputMode { Image = 0, ExternalLines = 1 }

internal sealed record ParallelLineFindParameters(
    ParallelLineInputMode InputMode, string CanonicalInputMode,
    double AngleTolerance, double MinLength, double MinDistance, double MaxDistance, double MinOverlapRatio,
    double CannyLowThreshold, double CannyHighThreshold, int HoughThreshold, double MaxLineGap);

internal sealed record ParallelLinePairGeometry(
    LineData AlignedLine1, LineData AlignedLine2, LineData CenterLine,
    double AngleDifference, double NormalDistance, double CorridorNormalDistance,
    double StartSignedNormalGap, double EndSignedNormalGap,
    double OverlapLength, double OverlapRatio, double MutualOverlapRatio,
    double SharedTangentX, double SharedTangentY, double SharedNormalX, double SharedNormalY,
    bool SegmentsIntersect);

internal sealed record ParallelLinePairMatch(
    LineData AlignedLine1, LineData AlignedLine2, LineData CenterLine,
    double NormalDistance, double AngleDifference, double OverlapLength, double OverlapRatio, double Score);

internal sealed record ParallelLineSearchResult(
    bool Found, int PairCount, int CandidatePairCount,
    ParallelLinePairMatch? BestPair, IReadOnlyList<ParallelLinePairMatch> Pairs);

internal static class ParallelLineFindCore
{
    public const string DefaultInputMode = "Image";
    public const double DefaultAngleTolerance = 5.0;
    public const double MinAngleTolerance = 0.0;
    public const double MaxAngleTolerance = 45.0;
    public const double DefaultMinLength = 40.0;
    public const double MinAllowedLength = 1.0;
    public const double MaxAllowedLength = 100_000.0;
    public const double DefaultMinDistance = 2.0;
    public const double DefaultMaxDistance = 200.0;
    public const double MinAllowedDistance = 0.0;
    public const double MaxAllowedDistance = 100_000.0;
    public const double DefaultMinOverlapRatio = 0.25;
    public const double MinAllowedOverlapRatio = 0.05;
    public const double MaxAllowedOverlapRatio = 1.0;
    public const double DefaultCannyLowThreshold = 60.0;
    public const double DefaultCannyHighThreshold = 180.0;
    public const double MinCannyThreshold = 0.0;
    public const double MaxCannyThreshold = 255.0;
    public const int DefaultHoughThreshold = 80;
    public const int MinHoughThreshold = 1;
    public const int MaxHoughThreshold = 5000;
    public const double DefaultMaxLineGap = 10.0;
    public const double MinAllowedLineGap = 0.0;
    public const double MaxAllowedLineGap = 10_000.0;

    private const double DegenerateLengthEpsilon = 1e-6;
    private const double NumericalTolerance = 1e-9;
    private const int MaxPrunedCandidates = 64;

    private static ParallelLineSearchResult EmptyResult { get; } =
        new(false, 0, 0, null, Array.Empty<ParallelLinePairMatch>());

    public static ValidationResult Validate(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(Operator @operator, out ParallelLineFindParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        if (!TryReadStrictStringParam(@operator, "InputMode", DefaultInputMode, out var rawInputMode) ||
            !TryParseInputMode(rawInputMode, out var inputMode, out var canonicalInputMode))
            return Fail("InputMode must be Image or ExternalLines.", out error);

        if (!TryReadStrictDoubleParam(@operator, "AngleTolerance", DefaultAngleTolerance, out var angleTolerance) ||
            angleTolerance is < MinAngleTolerance or > MaxAngleTolerance)
            return Fail("AngleTolerance must be a finite value within [0, 45].", out error);

        if (!TryReadStrictDoubleParam(@operator, "MinLength", DefaultMinLength, out var minLength) ||
            minLength is < MinAllowedLength or > MaxAllowedLength)
            return Fail("MinLength must be a finite value within [1, 100000].", out error);

        if (!TryReadStrictDoubleParam(@operator, "MinDistance", DefaultMinDistance, out var minDistance) ||
            minDistance is < MinAllowedDistance or > MaxAllowedDistance)
            return Fail("MinDistance must be a finite value within [0, 100000].", out error);

        if (!TryReadStrictDoubleParam(@operator, "MaxDistance", DefaultMaxDistance, out var maxDistance) ||
            maxDistance <= 0.0 || maxDistance > MaxAllowedDistance)
            return Fail("MaxDistance must be a finite value within (0, 100000].", out error);

        if (minDistance > maxDistance)
            return Fail("MinDistance must not exceed MaxDistance.", out error);

        if (!TryReadStrictDoubleParam(@operator, "MinOverlapRatio", DefaultMinOverlapRatio, out var minOverlapRatio) ||
            minOverlapRatio is < MinAllowedOverlapRatio or > MaxAllowedOverlapRatio)
            return Fail("MinOverlapRatio must be a finite value within [0.05, 1.0].", out error);

        double cannyLow = DefaultCannyLowThreshold, cannyHigh = DefaultCannyHighThreshold, maxLineGap = DefaultMaxLineGap;
        var houghThreshold = DefaultHoughThreshold;

        if (inputMode == ParallelLineInputMode.Image)
        {
            if (!TryReadStrictDoubleParam(@operator, "CannyLowThreshold", DefaultCannyLowThreshold, out cannyLow) ||
                cannyLow is < MinCannyThreshold or > MaxCannyThreshold)
                return Fail("CannyLowThreshold must be a finite value within [0, 255].", out error);

            if (!TryReadStrictDoubleParam(@operator, "CannyHighThreshold", DefaultCannyHighThreshold, out cannyHigh) ||
                cannyHigh is < MinCannyThreshold or > MaxCannyThreshold)
                return Fail("CannyHighThreshold must be a finite value within [0, 255].", out error);

            if (cannyLow > cannyHigh)
                return Fail("CannyLowThreshold must not exceed CannyHighThreshold.", out error);

            if (!TryReadStrictIntParam(@operator, "HoughThreshold", DefaultHoughThreshold, out houghThreshold) ||
                houghThreshold is < MinHoughThreshold or > MaxHoughThreshold)
                return Fail("HoughThreshold must be an integer within [1, 5000].", out error);

            if (!TryReadStrictDoubleParam(@operator, "MaxLineGap", DefaultMaxLineGap, out maxLineGap) ||
                maxLineGap is < MinAllowedLineGap or > MaxAllowedLineGap)
                return Fail("MaxLineGap must be a finite value within [0, 10000].", out error);
        }

        parameters = new ParallelLineFindParameters(
            inputMode, canonicalInputMode, angleTolerance, minLength, minDistance, maxDistance, minOverlapRatio,
            cannyLow, cannyHigh, houghThreshold, maxLineGap);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveExternalLines(
        IReadOnlyDictionary<string, object>? inputs, out List<LineData> lines, out string error)
    {
        lines = [];
        if (!TryGetExplicitInput(inputs, "Lines", out var rawLines) || rawLines is null)
            return Fail("Input 'Lines' is required when InputMode is ExternalLines.", out error);

        if (rawLines is string or IDictionary || rawLines is IEnumerable<KeyValuePair<string, object>>)
            return Fail("Input 'Lines' must be a collection of line segments.", out error);

        if (rawLines is JsonElement jsonElement)
        {
            if (jsonElement.ValueKind != JsonValueKind.Array)
                return Fail("Input 'Lines' JSON payload must be an array of line segments.", out error);

            var index = 0;
            foreach (var item in jsonElement.EnumerateArray())
            {
                if (!TryParseLine(item, out var parsed))
                    return Fail($"Input 'Lines' contains an invalid, non-finite, or degenerate line segment at index {index}.", out error);
                lines.Add(parsed);
                index++;
            }

            error = string.Empty;
            return true;
        }

        if (rawLines is IEnumerable enumerable)
        {
            var index = 0;
            foreach (var item in enumerable)
            {
                if (!TryParseLine(item, out var parsed))
                    return Fail($"Input 'Lines' contains an invalid, non-finite, or degenerate line segment at index {index}.", out error);
                lines.Add(parsed);
                index++;
            }

            error = string.Empty;
            return true;
        }

        return Fail("Input 'Lines' must be a collection of line segments.", out error);
    }

    public static double ComputeUnorientedAngleDifference(double angleDeg1, double angleDeg2)
    {
        var diff = Math.Abs(angleDeg1 - angleDeg2) % 180.0;
        return diff > 90.0 ? 180.0 - diff : diff;
    }

    public static bool TryComputePairGeometry(LineData rawLine1, LineData rawLine2, out ParallelLinePairGeometry geometry)
    {
        geometry = null!;
        if (rawLine1 is null || rawLine2 is null) return false;
        if (!TryValidateLineCoordinates(rawLine1.StartX, rawLine1.StartY, rawLine1.EndX, rawLine1.EndY, out var aligned1) ||
            !TryValidateLineCoordinates(rawLine2.StartX, rawLine2.StartY, rawLine2.EndX, rawLine2.EndY, out var valid2))
            return false;

        double x1s = aligned1.StartX, y1s = aligned1.StartY, x1e = aligned1.EndX, y1e = aligned1.EndY;
        double dx1 = x1e - x1s, dy1 = y1e - y1s;
        var len1 = Math.Sqrt((dx1 * dx1) + (dy1 * dy1));
        double u1x = dx1 / len1, u1y = dy1 / len1;

        double x2s = valid2.StartX, y2s = valid2.StartY, x2e = valid2.EndX, y2e = valid2.EndY;
        double dx2 = x2e - x2s, dy2 = y2e - y2s;
        if ((dx1 * dx2) + (dy1 * dy2) < 0.0)
        {
            (x2s, y2s, x2e, y2e) = (x2e, y2e, x2s, y2s);
            dx2 = -dx2;
            dy2 = -dy2;
        }

        var len2 = Math.Sqrt((dx2 * dx2) + (dy2 * dy2));
        double u2x = dx2 / len2, u2y = dy2 / len2;
        var aligned2 = new LineData((float)x2s, (float)y2s, (float)x2e, (float)y2e);

        var cross = Math.Abs((u1x * u2y) - (u1y * u2x));
        var dot = Math.Max(0.0, (u1x * u2x) + (u1y * u2y));
        var angleDiff = Math.Atan2(cross, dot) * 180.0 / Math.PI;

        double sumTx = u1x + u2x, sumTy = u1y + u2y;
        var sumNorm = Math.Sqrt((sumTx * sumTx) + (sumTy * sumTy));
        var tx = sumNorm > 1e-9 ? sumTx / sumNorm : u1x;
        var ty = sumNorm > 1e-9 ? sumTy / sumNorm : u1y;
        double nx = -ty, ny = tx;

        double mid1X = 0.5 * (x1s + x1e), mid1Y = 0.5 * (y1s + y1e);
        // 基于对齐后的共享单位法向 n = (-ty, tx)，以 mid1 为局部原点避免大坐标相减灾难性抵消
        var n1s = ((x1s - mid1X) * nx) + ((y1s - mid1Y) * ny);
        var n1e = ((x1e - mid1X) * nx) + ((y1e - mid1Y) * ny);
        var n2s = ((x2s - mid1X) * nx) + ((y2s - mid1Y) * ny);
        var n2e = ((x2e - mid1X) * nx) + ((y2e - mid1Y) * ny);
        var normalDistance = Math.Abs((0.5 * (n2s + n2e)) - (0.5 * (n1s + n1e)));

        var s1s = ((x1s - mid1X) * tx) + ((y1s - mid1Y) * ty);
        var s1e = ((x1e - mid1X) * tx) + ((y1e - mid1Y) * ty);
        var s2s = ((x2s - mid1X) * tx) + ((y2s - mid1Y) * ty);
        var s2e = ((x2e - mid1X) * tx) + ((y2e - mid1Y) * ty);

        double s1Min = Math.Min(s1s, s1e), s1Max = Math.Max(s1s, s1e);
        double s2Min = Math.Min(s2s, s2e), s2Max = Math.Max(s2s, s2e);
        double overlapStart = Math.Max(s1Min, s2Min), overlapEnd = Math.Min(s1Max, s2Max);
        var overlapLength = Math.Max(0.0, overlapEnd - overlapStart);
        var shorterLength = Math.Min(len1, len2);
        var overlapRatio = shorterLength > DegenerateLengthEpsilon
            ? Math.Clamp(overlapLength / shorterLength, 0.0, 1.0)
            : 0.0;

        var unionSpan = Math.Max(s1Max, s2Max) - Math.Min(s1Min, s2Min);
        var mutualOverlapRatio = unionSpan > DegenerateLengthEpsilon
            ? Math.Clamp(overlapLength / unionSpan, 0.0, 1.0)
            : 0.0;

        InterpolatePointAtLongitudinalS(x1s, y1s, x1e, y1e, s1s, s1e, overlapStart, out var q1StartX, out var q1StartY);
        InterpolatePointAtLongitudinalS(x1s, y1s, x1e, y1e, s1s, s1e, overlapEnd, out var q1EndX, out var q1EndY);
        InterpolatePointAtLongitudinalS(x2s, y2s, x2e, y2e, s2s, s2e, overlapStart, out var q2StartX, out var q2StartY);
        InterpolatePointAtLongitudinalS(x2s, y2s, x2e, y2e, s2s, s2e, overlapEnd, out var q2EndX, out var q2EndY);

        var startSignedGap = ((q2StartX - q1StartX) * nx) + ((q2StartY - q1StartY) * ny);
        var endSignedGap = ((q2EndX - q1EndX) * nx) + ((q2EndY - q1EndY) * ny);
        var corridorNormalDistance = 0.5 * (Math.Abs(startSignedGap) + Math.Abs(endSignedGap));

        var centerLine = overlapLength > DegenerateLengthEpsilon
            ? new LineData(
                (float)(0.5 * (q1StartX + q2StartX)), (float)(0.5 * (q1StartY + q2StartY)),
                (float)(0.5 * (q1EndX + q2EndX)), (float)(0.5 * (q1EndY + q2EndY)))
            : new LineData(
                (float)(0.5 * (x1s + x2s)), (float)(0.5 * (y1s + y2s)),
                (float)(0.5 * (x1e + x2e)), (float)(0.5 * (y1e + y2e)));

        var segmentsIntersect = DoFiniteSegmentsIntersect(x1s, y1s, x1e, y1e, len1, x2s, y2s, x2e, y2e, len2);
        geometry = new ParallelLinePairGeometry(
            aligned1, aligned2, centerLine, angleDiff, normalDistance, corridorNormalDistance,
            startSignedGap, endSignedGap, overlapLength, overlapRatio, mutualOverlapRatio,
            tx, ty, nx, ny, segmentsIntersect);
        return true;
    }

    public static bool TryEvaluatePair(
        LineData rawLine1, LineData rawLine2, ParallelLineFindParameters parameters, out ParallelLinePairMatch match)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        match = null!;

        if (!TryComputePairGeometry(rawLine1, rawLine2, out var geo)) return false;
        if (geo.AlignedLine1.Length + NumericalTolerance < parameters.MinLength ||
            geo.AlignedLine2.Length + NumericalTolerance < parameters.MinLength)
            return false;
        if (geo.AngleDifference > parameters.AngleTolerance + NumericalTolerance) return false;

        // 严格使用真实法向垂距过滤，同时核查重叠走廊两端同侧不交叉且均值落在 [MinDistance, MaxDistance]
        if (geo.NormalDistance <= DegenerateLengthEpsilon ||
            geo.NormalDistance + NumericalTolerance < parameters.MinDistance ||
            geo.NormalDistance - NumericalTolerance > parameters.MaxDistance)
            return false;

        if (geo.OverlapLength <= DegenerateLengthEpsilon ||
            geo.OverlapRatio + NumericalTolerance < parameters.MinOverlapRatio)
            return false;

        if (geo.SegmentsIntersect || (geo.StartSignedNormalGap * geo.EndSignedNormalGap) <= 1e-12)
            return false;

        if (geo.CorridorNormalDistance + NumericalTolerance < parameters.MinDistance ||
            geo.CorridorNormalDistance - NumericalTolerance > parameters.MaxDistance)
            return false;

        var clampedAngleDiff = Math.Min(geo.AngleDifference, parameters.AngleTolerance);
        var score = ComputePairQualityScore(
            clampedAngleDiff, geo.OverlapLength, geo.OverlapRatio, geo.MutualOverlapRatio,
            geo.StartSignedNormalGap, geo.EndSignedNormalGap, geo.CorridorNormalDistance);
        if (!double.IsFinite(score) || score <= 0.0) return false;

        match = new ParallelLinePairMatch(
            geo.AlignedLine1, geo.AlignedLine2, geo.CenterLine,
            geo.NormalDistance, clampedAngleDiff, geo.OverlapLength, geo.OverlapRatio, score);
        return true;
    }

    public static ParallelLineSearchResult FindParallelLines(
        IReadOnlyList<LineData>? rawSegments,
        ParallelLineFindParameters parameters,
        bool deduplicateDoubleEdges = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        cancellationToken.ThrowIfCancellationRequested();
        if (rawSegments is null || rawSegments.Count < 2) return EmptyResult;

        var validCandidates = new List<LineData>(rawSegments.Count);
        foreach (var segment in rawSegments)
        {
            if (segment is null ||
                !TryValidateLineCoordinates(segment.StartX, segment.StartY, segment.EndX, segment.EndY, out var valid) ||
                valid.Length + NumericalTolerance < parameters.MinLength)
                continue;
            validCandidates.Add(CanonicalizeSegmentDirection(valid));
        }

        if (validCandidates.Count < 2) return EmptyResult;
        var candidates = PruneCandidates(validCandidates, parameters, deduplicateDoubleEdges);
        if (candidates.Count < 2) return EmptyResult;

        var matches = new List<ParallelLinePairMatch>();
        for (var i = 0; i < candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var j = i + 1; j < candidates.Count; j++)
            {
                if (TryEvaluatePair(candidates[i], candidates[j], parameters, out var match))
                    matches.Add(match);
            }
        }

        if (matches.Count == 0) return EmptyResult;
        matches.Sort(CompareMatchesDescending);
        return new ParallelLineSearchResult(true, 1, matches.Count, matches[0], matches);
    }

    public static Dictionary<string, object> BuildOutputDictionary(ParallelLineSearchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var best = result.BestPair;
        var pairsPayload = result.Pairs
            .Select(p => new Dictionary<string, object>
            {
                ["Line1"] = p.AlignedLine1,
                ["Line2"] = p.AlignedLine2,
                ["CenterLine"] = p.CenterLine,
                ["Distance"] = p.NormalDistance,
                ["Angle"] = p.AngleDifference,
                ["AngleDifference"] = p.AngleDifference,
                ["OverlapLength"] = p.OverlapLength,
                ["OverlapRatio"] = p.OverlapRatio,
                ["Score"] = p.Score
            })
            .ToList();

        return new Dictionary<string, object>
        {
            ["Found"] = result.Found,
            ["PairCount"] = result.Found ? 1 : 0,
            ["CandidatePairCount"] = result.CandidatePairCount,
            ["Line1"] = best?.AlignedLine1 ?? new LineData(),
            ["Line2"] = best?.AlignedLine2 ?? new LineData(),
            ["CenterLine"] = best?.CenterLine ?? new LineData(),
            ["Distance"] = best?.NormalDistance ?? 0.0,
            ["Angle"] = best?.AngleDifference ?? 0.0,
            ["AngleDifference"] = best?.AngleDifference ?? 0.0,
            ["OverlapLength"] = best?.OverlapLength ?? 0.0,
            ["OverlapRatio"] = best?.OverlapRatio ?? 0.0,
            ["Score"] = best?.Score ?? 0.0,
            ["Pairs"] = pairsPayload
        };
    }

    public static bool TryParseLine(object? raw, out LineData line)
    {
        line = new LineData();
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) return false;
        if (raw is LineData data) return TryValidateLineCoordinates(data.StartX, data.StartY, data.EndX, data.EndY, out line);

        if (raw is JsonElement { ValueKind: JsonValueKind.Object } jsonObj)
        {
            var props = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in jsonObj.EnumerateObject()) props[prop.Name] = prop.Value;
            return TryParseLineFromMap(props, out line);
        }

        if (raw is IEnumerable<KeyValuePair<string, object>> kvPairs)
        {
            var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in kvPairs)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key)) map[kv.Key] = kv.Value;
            }
            return TryParseLineFromMap(map, out line);
        }

        if (raw is IDictionary legacy)
        {
            var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry entry in legacy)
            {
                var key = entry.Key?.ToString();
                if (!string.IsNullOrWhiteSpace(key)) map[key] = entry.Value;
            }
            return TryParseLineFromMap(map, out line);
        }

        return false;
    }

    public static bool TryParseFiniteDouble(object? raw, out double value)
    {
        value = double.NaN;
        if (raw is null) return false;
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case uint u32: value = u32; return true;
            case ulong u64: value = u64; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string text:
                return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            default:
                return false;
        }
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        return TryParseFiniteDouble(raw, out value);
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        switch (raw)
        {
            case int i: value = i; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case uint u32 when u32 <= int.MaxValue: value = (int)u32; return true;
            case ulong u64 when u64 <= int.MaxValue: value = (int)u64; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when double.IsFinite(d) && d is >= int.MinValue and <= int.MaxValue && d == Math.Truncate(d):
                value = (int)d; return true;
            case float f when float.IsFinite(f) && f is >= int.MinValue and <= int.MaxValue && f == MathF.Truncate(f):
                value = (int)f; return true;
            case decimal dec when dec is >= int.MinValue and <= int.MaxValue && dec == decimal.Truncate(dec):
                value = (int)dec; return true;
            case string s:
                return TryParseStrictIntegerText(s, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji)) { value = ji; return true; }
                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }
                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictIntegerText(je.GetString(), out value);
            default:
                value = default;
                return false;
        }
    }

    public static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRawParameter(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        if (raw is string text) { value = text.Trim(); return value.Length > 0; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = (je.GetString() ?? string.Empty).Trim(); return value.Length > 0; }
        value = string.Empty;
        return false;
    }

    private static bool TryParseStrictIntegerText(string? rawText, out int value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(rawText)) return false;
        var trimmed = rawText.Trim();
        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble) &&
            double.IsFinite(parsedDouble) && parsedDouble is >= int.MinValue and <= int.MaxValue &&
            parsedDouble == Math.Truncate(parsedDouble))
        {
            value = (int)parsedDouble;
            return true;
        }
        return false;
    }

    private static double ComputePairQualityScore(
        double angleDiff, double overlapLength, double overlapRatio, double mutualOverlapRatio,
        double startSignedGap, double endSignedGap, double corridorNormalDistance)
    {
        var parallelismFactor = 1.0 / (1.0 + (angleDiff * 0.35) + (angleDiff * angleDiff * 0.05));
        var overlapFactor = (0.65 * overlapRatio) + (0.35 * mutualOverlapRatio);
        var lengthFactor = overlapLength / (overlapLength + 60.0);
        var endpointGapDelta = Math.Abs(Math.Abs(endSignedGap) - Math.Abs(startSignedGap));
        var consistencyFactor = 1.0 / (1.0 + (endpointGapDelta / Math.Max(corridorNormalDistance, 1.0)));
        return parallelismFactor * overlapFactor * lengthFactor * consistencyFactor;
    }

    private static int CompareMatchesDescending(ParallelLinePairMatch left, ParallelLinePairMatch right)
    {
        if (Math.Abs(left.Score - right.Score) > 1e-12) return right.Score.CompareTo(left.Score);
        if (Math.Abs(left.AngleDifference - right.AngleDifference) > 1e-9) return left.AngleDifference.CompareTo(right.AngleDifference);
        if (Math.Abs(left.OverlapLength - right.OverlapLength) > 1e-9) return right.OverlapLength.CompareTo(left.OverlapLength);
        if (Math.Abs(left.NormalDistance - right.NormalDistance) > 1e-9) return left.NormalDistance.CompareTo(right.NormalDistance);
        var c1 = CompareLinesLexicographically(left.AlignedLine1, right.AlignedLine1);
        return c1 != 0 ? c1 : CompareLinesLexicographically(left.AlignedLine2, right.AlignedLine2);
    }

    private static int CompareLinesLexicographically(LineData a, LineData b)
    {
        var c = a.StartX.CompareTo(b.StartX);
        if (c != 0) return c;
        c = a.StartY.CompareTo(b.StartY);
        if (c != 0) return c;
        c = a.EndX.CompareTo(b.EndX);
        return c != 0 ? c : a.EndY.CompareTo(b.EndY);
    }

    private static LineData CanonicalizeSegmentDirection(LineData segment)
    {
        double dx = (double)segment.EndX - segment.StartX, dy = (double)segment.EndY - segment.StartY;
        return dx < -1e-9 || (Math.Abs(dx) <= 1e-9 && dy < 0.0)
            ? new LineData(segment.EndX, segment.EndY, segment.StartX, segment.StartY)
            : segment;
    }

    private static List<LineData> PruneCandidates(
        IReadOnlyList<LineData> candidates, ParallelLineFindParameters parameters, bool deduplicateDoubleEdges)
    {
        var ordered = candidates
            .OrderByDescending(c => c.Length)
            .ThenBy(c => c.StartX).ThenBy(c => c.StartY)
            .ThenBy(c => c.EndX).ThenBy(c => c.EndY);

        var angleDupLimit = deduplicateDoubleEdges ? Math.Max(1.0, parameters.AngleTolerance * 0.35) : 0.5;
        var normalDupLimit = deduplicateDoubleEdges
            ? (parameters.MaxDistance <= 8.0
                ? Math.Min(1.5, Math.Max(0.5, parameters.MinDistance * 0.45))
                : Math.Min(4.0, Math.Max(0.5, parameters.MinDistance * 0.45)))
            : Math.Min(0.5, parameters.MinDistance > 0.0 ? parameters.MinDistance * 0.25 : 0.5);
        var overlapDupLimit = deduplicateDoubleEdges ? 0.50 : 0.90;

        var kept = new List<LineData>(Math.Min(candidates.Count, MaxPrunedCandidates));
        foreach (var candidate in ordered)
        {
            var redundant = kept.Any(existing =>
                TryComputePairGeometry(existing, candidate, out var geo) &&
                geo.AngleDifference <= angleDupLimit &&
                geo.NormalDistance <= normalDupLimit &&
                geo.OverlapRatio >= overlapDupLimit);
            if (redundant) continue;

            kept.Add(candidate);
            if (kept.Count >= MaxPrunedCandidates) break;
        }

        return kept;
    }

    private static void InterpolatePointAtLongitudinalS(
        double xs, double ys, double xe, double ye, double ss, double se, double targetS, out double px, out double py)
    {
        var span = se - ss;
        if (Math.Abs(span) <= NumericalTolerance)
        {
            px = 0.5 * (xs + xe);
            py = 0.5 * (ys + ye);
            return;
        }
        var t = (targetS - ss) / span;
        px = xs + ((xe - xs) * t);
        py = ys + ((ye - ys) * t);
    }

    private static bool DoFiniteSegmentsIntersect(
        double ax1, double ay1, double ax2, double ay2, double lenA,
        double bx1, double by1, double bx2, double by2, double lenB)
    {
        var eps = 1e-7 * Math.Max(1.0, Math.Max(lenA, lenB));
        var o1 = Cross(ax2 - ax1, ay2 - ay1, bx1 - ax1, by1 - ay1);
        var o2 = Cross(ax2 - ax1, ay2 - ay1, bx2 - ax1, by2 - ay1);
        var o3 = Cross(bx2 - bx1, by2 - by1, ax1 - bx1, ay1 - by1);
        var o4 = Cross(bx2 - bx1, by2 - by1, ax2 - bx1, ay2 - by1);

        if (((o1 > eps && o2 < -eps) || (o1 < -eps && o2 > eps)) &&
            ((o3 > eps && o4 < -eps) || (o3 < -eps && o4 > eps)))
            return true;

        if (Math.Abs(o1) <= eps && IsPointWithinSegmentBounds(ax1, ay1, ax2, ay2, bx1, by1, eps)) return true;
        if (Math.Abs(o2) <= eps && IsPointWithinSegmentBounds(ax1, ay1, ax2, ay2, bx2, by2, eps)) return true;
        if (Math.Abs(o3) <= eps && IsPointWithinSegmentBounds(bx1, by1, bx2, by2, ax1, ay1, eps)) return true;
        if (Math.Abs(o4) <= eps && IsPointWithinSegmentBounds(bx1, by1, bx2, by2, ax2, ay2, eps)) return true;
        return false;
    }

    private static double Cross(double ux, double uy, double vx, double vy) => (ux * vy) - (uy * vx);

    private static bool IsPointWithinSegmentBounds(double x1, double y1, double x2, double y2, double px, double py, double eps) =>
        px >= Math.Min(x1, x2) - eps && px <= Math.Max(x1, x2) + eps &&
        py >= Math.Min(y1, y2) - eps && py <= Math.Max(y1, y2) + eps;

    private static bool TryParseLineFromMap(Dictionary<string, object?> map, out LineData line)
    {
        line = new LineData();
        if (TryGetMapDouble(map, "StartX", out var x1) && TryGetMapDouble(map, "StartY", out var y1) &&
            TryGetMapDouble(map, "EndX", out var x2) && TryGetMapDouble(map, "EndY", out var y2))
            return TryValidateLineCoordinates(x1, y1, x2, y2, out line);

        if (TryGetMapDouble(map, "X1", out x1) && TryGetMapDouble(map, "Y1", out y1) &&
            TryGetMapDouble(map, "X2", out x2) && TryGetMapDouble(map, "Y2", out y2))
            return TryValidateLineCoordinates(x1, y1, x2, y2, out line);

        return false;
    }

    private static bool TryGetMapDouble(Dictionary<string, object?> map, string key, out double value)
    {
        value = double.NaN;
        return map.TryGetValue(key, out var raw) && TryParseFiniteDouble(raw, out value);
    }

    private static bool TryValidateLineCoordinates(double x1, double y1, double x2, double y2, out LineData line)
    {
        line = new LineData();
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2)) return false;
        float fx1 = (float)x1, fy1 = (float)y1, fx2 = (float)x2, fy2 = (float)y2;
        if (!float.IsFinite(fx1) || !float.IsFinite(fy1) || !float.IsFinite(fx2) || !float.IsFinite(fy2)) return false;
        double dx = (double)fx2 - fx1, dy = (double)fy2 - fy1;
        if (Math.Sqrt((dx * dx) + (dy * dy)) <= DegenerateLengthEpsilon) return false;
        line = new LineData(fx1, fy1, fx2, fy2);
        return true;
    }

    private static bool TryGetExplicitInput(IReadOnlyDictionary<string, object>? inputs, string key, out object? value)
    {
        value = null;
        if (inputs is null) return false;
        foreach (var kv in inputs)
        {
            if (!kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (kv.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined }) return false;
            value = kv.Value;
            return true;
        }
        return false;
    }

    private static bool TryParseInputMode(string raw, out ParallelLineInputMode mode, out string canonical)
    {
        if (raw.Equals("Image", StringComparison.OrdinalIgnoreCase)) { mode = ParallelLineInputMode.Image; canonical = "Image"; return true; }
        if (raw.Equals("ExternalLines", StringComparison.OrdinalIgnoreCase)) { mode = ParallelLineInputMode.ExternalLines; canonical = "ExternalLines"; return true; }
        mode = default;
        canonical = string.Empty;
        return false;
    }

    private static object? FindRawParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    public const int SafeFixedPointDrawLimit = 16_384;
    public const int DefaultDrawViewportMargin = 64;

    public static bool TryClipSegmentToViewport(
        LineData segment,
        int imageWidth,
        int imageHeight,
        out (int StartX, int StartY, int EndX, int EndY) clipped,
        int marginPx = DefaultDrawViewportMargin)
    {
        clipped = default;
        if (imageWidth <= 0 || imageHeight <= 0 ||
            !float.IsFinite(segment.StartX) || !float.IsFinite(segment.StartY) ||
            !float.IsFinite(segment.EndX) || !float.IsFinite(segment.EndY))
        {
            return false;
        }

        var safeMargin = Math.Clamp(marginPx, 0, 512);
        var minX = Math.Clamp(-(double)safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxX = Math.Clamp((imageWidth - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var minY = Math.Clamp(-(double)safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var maxY = Math.Clamp((imageHeight - 1.0) + safeMargin, -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        if (minX > maxX || minY > maxY)
        {
            return false;
        }

        double x0 = segment.StartX, y0 = segment.StartY;
        double x1 = segment.EndX, y1 = segment.EndY;
        double dx = x1 - x0, dy = y1 - y0;
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
        {
            return false;
        }

        double t0 = 0.0, t1 = 1.0;
        if (!ClipViewportEdge(-dx, x0 - minX, ref t0, ref t1) ||
            !ClipViewportEdge(dx, maxX - x0, ref t0, ref t1) ||
            !ClipViewportEdge(-dy, y0 - minY, ref t0, ref t1) ||
            !ClipViewportEdge(dy, maxY - y0, ref t0, ref t1))
        {
            return false;
        }

        var cx0 = (int)Math.Clamp(Math.Round(Math.Clamp(x0 + (t0 * dx), minX, maxX)), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var cy0 = (int)Math.Clamp(Math.Round(Math.Clamp(y0 + (t0 * dy), minY, maxY)), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var cx1 = (int)Math.Clamp(Math.Round(Math.Clamp(x0 + (t1 * dx), minX, maxX)), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        var cy1 = (int)Math.Clamp(Math.Round(Math.Clamp(y0 + (t1 * dy), minY, maxY)), -SafeFixedPointDrawLimit, SafeFixedPointDrawLimit);
        clipped = (cx0, cy0, cx1, cy1);
        return true;
    }

    private static bool ClipViewportEdge(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) <= 1e-18)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (!double.IsFinite(r))
        {
            return false;
        }

        if (p < 0.0)
        {
            if (r > t1) return false;
            if (r > t0) t0 = r;
        }
        else
        {
            if (r < t0) return false;
            if (r < t1) t1 = r;
        }

        return true;
    }

    private static bool Fail(string message, out string error) { error = message; return false; }
}

public sealed class ParallelLineFindImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new("Default", depth, channels,
                    "Input is converted to grayscale and quantized to CV_8UC1 before Canny/Hough line detection, and rendered as CV_8UC3 visualization.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && channels == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1.",
                    "Output Image is CV_8UC3 visualization; Line1, Line2, CenterLine, Distance, and Angle are pixel/degree-domain measurements.",
                    "8-bit 0..255 edge detection working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    "IMAGE_NONFINITE_INPUT", "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var channels in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, channels, "Unsupported bit depth for parallel line detection.", "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny/Hough line extraction.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 edge threshold working domain.",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before the native image call.",
            "Not applicable.", ImageContractInputValuePolicy.Any, code, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
