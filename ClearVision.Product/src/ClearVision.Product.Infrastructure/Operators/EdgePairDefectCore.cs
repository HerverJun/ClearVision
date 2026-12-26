// EdgePairDefectCore.cs
// 边缘间距缺陷检测算子纯托管核心逻辑（零 OpenCV 原生依赖）

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum EdgePairEdgeMethodKind { Canny, Sobel }
internal readonly record struct EdgePairPoint2D(double X, double Y);

internal readonly record struct EdgePairDefectSegment(
    int StartIndex, int EndIndex, int SampleCount,
    double MaxAbsDeviation, double PeakSignedDeviation, double CenterX, double CenterY);

internal sealed record EdgePairDefectParameters(
    EdgePairEdgeMethodKind EdgeMethod, string CanonicalEdgeMethod,
    double ExpectedWidth, double Tolerance, int NumSamples,
    double CannyLowThreshold, double CannyHighThreshold, double SobelThreshold);

internal sealed record EdgePairInspectionResult(
    LineData AlignedLine1, LineData AlignedLine2,
    List<double> Deviations, List<EdgePairDefectSegment> DefectSegments,
    List<(int X, int Y)> DefectMarkerPoints,
    int DefectCount, double MaxDeviation, int MissingEdgeSampleCount);

internal static class EdgePairDefectCore
{
    public const double DefaultExpectedWidth = 20.0;
    public const double MinExpectedWidth = 0.0;
    public const double MaxExpectedWidth = 100_000.0;
    public const double DefaultTolerance = 2.0;
    public const double MinTolerance = 0.0;
    public const double MaxTolerance = 100_000.0;
    public const int DefaultNumSamples = 100;
    public const int MinNumSamples = 5;
    public const int MaxNumSamples = 5000;
    public const string DefaultEdgeMethod = "Canny";
    public const double DefaultCannyLowThreshold = 60.0;
    public const double DefaultCannyHighThreshold = 160.0;
    public const double DefaultSobelThreshold = 60.0;
    public const double MinEdgeThreshold = 0.0;
    public const double MaxEdgeThreshold = 255.0;
    public const double MinLineLength = 1e-6;
    public const double MinIntersectionDeterminant = 1e-6;

    public static ValidationResult Validate(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(Operator @operator, out EdgePairDefectParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in @operator.Parameters)
        {
            if (!seenParams.Add(p.Name))
            {
                return Fail($"Duplicate parameter '{p.Name}' with differing casing is not allowed.", out error);
            }
        }

        if (!TryReadStrictDoubleParam(@operator, "ExpectedWidth", DefaultExpectedWidth, out var expectedWidth) ||
            expectedWidth is < MinExpectedWidth or > MaxExpectedWidth)
            return Fail("ExpectedWidth must be a finite value within [0, 100000].", out error);

        if (!TryReadStrictDoubleParam(@operator, "Tolerance", DefaultTolerance, out var tolerance) ||
            tolerance is < MinTolerance or > MaxTolerance)
            return Fail("Tolerance must be a finite value within [0, 100000].", out error);

        if (!TryReadStrictIntParam(@operator, "NumSamples", DefaultNumSamples, out var numSamples) ||
            numSamples is < MinNumSamples or > MaxNumSamples)
            return Fail("NumSamples must be an integer within [5, 5000].", out error);

        if (!TryReadStrictStringParam(@operator, "EdgeMethod", DefaultEdgeMethod, out var rawMethod) ||
            !TryParseEdgeMethod(rawMethod, out var edgeMethod, out var canonicalMethod))
            return Fail("EdgeMethod must be Canny or Sobel.", out error);

        double cannyLow = DefaultCannyLowThreshold, cannyHigh = DefaultCannyHighThreshold, sobelThreshold = DefaultSobelThreshold;
        if (edgeMethod == EdgePairEdgeMethodKind.Canny)
        {
            if (!TryReadStrictDoubleParam(@operator, "CannyLowThreshold", DefaultCannyLowThreshold, out cannyLow) ||
                cannyLow is < MinEdgeThreshold or > MaxEdgeThreshold)
                return Fail("CannyLowThreshold must be a finite value within [0, 255].", out error);
            if (!TryReadStrictDoubleParam(@operator, "CannyHighThreshold", DefaultCannyHighThreshold, out cannyHigh) ||
                cannyHigh is < MinEdgeThreshold or > MaxEdgeThreshold)
                return Fail("CannyHighThreshold must be a finite value within [0, 255].", out error);
            if (cannyLow > cannyHigh)
                return Fail("CannyLowThreshold must not exceed CannyHighThreshold.", out error);
        }
        else if (!TryReadStrictDoubleParam(@operator, "SobelThreshold", DefaultSobelThreshold, out sobelThreshold) ||
                 sobelThreshold is < MinEdgeThreshold or > MaxEdgeThreshold)
        {
            return Fail("SobelThreshold must be a finite value within [0, 255].", out error);
        }

        parameters = new EdgePairDefectParameters(
            edgeMethod, canonicalMethod, expectedWidth, tolerance, numSamples, cannyLow, cannyHigh, sobelThreshold);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveExplicitLines(
        IReadOnlyDictionary<string, object>? inputs,
        out bool hasExplicitLines, out LineData line1, out LineData line2, out string error)
    {
        line1 = new LineData();
        line2 = new LineData();
        error = string.Empty;

        if (!TryGetExplicitInput(inputs, "Line1", out var hasLine1, out var raw1, out error) ||
            !TryGetExplicitInput(inputs, "Line2", out var hasLine2, out var raw2, out error))
        {
            hasExplicitLines = true;
            return false;
        }

        hasExplicitLines = hasLine1 || hasLine2;
        if (!hasExplicitLines) return true;
        if (!hasLine1 || !hasLine2)
            return Fail("Failed to resolve Line1/Line2: both Line1 and Line2 must be provided when specifying explicit reference lines.", out error);
        if (!TryParseLine(raw1, out var parsed1) || !TryParseLine(raw2, out var parsed2))
            return Fail("Failed to resolve Line1/Line2: invalid, non-finite, or degenerate line geometry.", out error);

        return TryAlignLinePair(parsed1, parsed2, out line1, out line2, out _, out _, out _, out error);
    }

    public static bool TryAlignLinePair(
        LineData rawLine1, LineData rawLine2,
        out LineData alignedLine1, out LineData alignedLine2,
        out EdgePairPoint2D normal1, out EdgePairPoint2D direction2, out double determinant, out string error)
    {
        alignedLine1 = new LineData();
        alignedLine2 = new LineData();
        normal1 = default;
        direction2 = default;
        determinant = 0.0;

        if (!TryValidateLineCoordinates(rawLine1.StartX, rawLine1.StartY, rawLine1.EndX, rawLine1.EndY, out alignedLine1) ||
            !TryValidateLineCoordinates(rawLine2.StartX, rawLine2.StartY, rawLine2.EndX, rawLine2.EndY, out var validLine2))
            return Fail("Failed to resolve Line1/Line2: line coordinates are non-finite or degenerate.", out error);

        double x1s = alignedLine1.StartX, y1s = alignedLine1.StartY, x1e = alignedLine1.EndX, y1e = alignedLine1.EndY;
        double dx1 = x1e - x1s, dy1 = y1e - y1s;
        var len1 = Math.Sqrt((dx1 * dx1) + (dy1 * dy1));
        var tangent1 = new EdgePairPoint2D(dx1 / len1, dy1 / len1);

        double x2s = validLine2.StartX, y2s = validLine2.StartY, x2e = validLine2.EndX, y2e = validLine2.EndY;
        if (((x2e - x2s) * tangent1.X) + ((y2e - y2s) * tangent1.Y) < 0.0)
            (x2s, y2s, x2e, y2e) = (x2e, y2e, x2s, y2s);

        alignedLine2 = new LineData((float)x2s, (float)y2s, (float)x2e, (float)y2e);
        double dx2 = x2e - x2s, dy2 = y2e - y2s;
        var len2 = Math.Sqrt((dx2 * dx2) + (dy2 * dy2));
        direction2 = new EdgePairPoint2D(dx2 / len2, dy2 / len2);

        normal1 = new EdgePairPoint2D(-tangent1.Y, tangent1.X);
        var midDeltaX = (0.5 * (x2s + x2e)) - (0.5 * (x1s + x1e));
        var midDeltaY = (0.5 * (y2s + y2e)) - (0.5 * (y1s + y1e));
        if ((midDeltaX * normal1.X) + (midDeltaY * normal1.Y) < 0.0)
            normal1 = new EdgePairPoint2D(-normal1.X, -normal1.Y);

        determinant = (normal1.Y * direction2.X) - (normal1.X * direction2.Y);
        if (!double.IsFinite(determinant) || Math.Abs(determinant) <= MinIntersectionDeterminant)
            return Fail("Failed to resolve Line1/Line2: lines are nearly orthogonal.", out error);

        error = string.Empty;
        return true;
    }

    public static int ComputeLocalSearchRadius(double expectedWidth, double tolerance) =>
        Math.Max(4, (int)Math.Ceiling(Math.Max(tolerance * 2.0, expectedWidth * 0.25)));

    public static int ComputeLocalSearchRadius(double expectedWidth, double tolerance, int imageWidth, int imageHeight)
    {
        var unbounded = ComputeLocalSearchRadius(expectedWidth, tolerance);
        var maxExtent = Math.Max(4, Math.Max(imageWidth, imageHeight));
        return Math.Min(unbounded, maxExtent);
    }

    public static bool TryInspectEdgePair(
        ReadOnlySpan<byte> edgeMap, int width, int height,
        LineData rawLine1, LineData rawLine2,
        double expectedWidth, double tolerance, int sampleCount,
        CancellationToken cancellationToken,
        out EdgePairInspectionResult result, out string error)
    {
        result = null!;
        if (width <= 0 || height <= 0 || edgeMap.Length < (long)width * height)
            return Fail("Edge map buffer dimensions are invalid.", out error);
        if (sampleCount < 1)
            return Fail("Sample count must be positive.", out error);
        if (!TryAlignLinePair(rawLine1, rawLine2, out var line1, out var line2, out var normal, out var dir2, out var det, out error))
            return false;

        var searchRadius = ComputeLocalSearchRadius(expectedWidth, tolerance, width, height);
        var deviations = new List<double>(sampleCount);
        var defectSegments = new List<EdgePairDefectSegment>();
        var markerPoints = new List<(int X, int Y)>();
        var maxDeviation = 0.0;
        var missingEdgeCount = 0;

        double x1s = line1.StartX, y1s = line1.StartY, x1e = line1.EndX, y1e = line1.EndY;
        double x2s = line2.StartX, y2s = line2.StartY;
        var inSegment = false;
        int segStart = 0, segEnd = 0, segCount = 0;
        double segMaxAbs = 0.0, segPeakSigned = 0.0, segSumX = 0.0, segSumY = 0.0;

        for (var i = 0; i < sampleCount; i++)
        {
            if ((i & 63) == 0) cancellationToken.ThrowIfCancellationRequested();

            var t = sampleCount <= 1 ? 0.0 : (double)i / (sampleCount - 1);
            var predictedFirst = new EdgePairPoint2D(x1s + ((x1e - x1s) * t), y1s + ((y1e - y1s) * t));
            var normalStep = (((y2s - predictedFirst.Y) * dir2.X) - ((x2s - predictedFirst.X) * dir2.Y)) / det;
            var predictedSecond = new EdgePairPoint2D(
                predictedFirst.X + (normalStep * normal.X),
                predictedFirst.Y + (normalStep * normal.Y));

            var foundFirst = TryFindLocalEdgePoint(edgeMap, width, height, predictedFirst, normal, searchRadius, normalStep, cancellationToken, out var localFirst);
            var foundSecond = TryFindLocalEdgePoint(edgeMap, width, height, predictedSecond, normal, searchRadius, -normalStep, cancellationToken, out var localSecond);
            var firstPoint = foundFirst ? localFirst : predictedFirst;
            var secondPoint = foundSecond ? localSecond : predictedSecond;
            if (!foundFirst || !foundSecond) missingEdgeCount++;

            var measuredWidth = Math.Abs(((secondPoint.X - firstPoint.X) * normal.X) + ((secondPoint.Y - firstPoint.Y) * normal.Y));
            var deviation = measuredWidth - expectedWidth;
            deviations.Add(deviation);

            var absDeviation = Math.Abs(deviation);
            if (absDeviation > maxDeviation) maxDeviation = absDeviation;

            if (absDeviation > tolerance)
            {
                var midX = (firstPoint.X + secondPoint.X) * 0.5;
                var midY = (firstPoint.Y + secondPoint.Y) * 0.5;
                markerPoints.Add(((int)Math.Round(midX), (int)Math.Round(midY)));

                if (!inSegment)
                {
                    inSegment = true;
                    segStart = segEnd = i;
                    segCount = 1;
                    segMaxAbs = absDeviation;
                    segPeakSigned = deviation;
                    segSumX = midX;
                    segSumY = midY;
                }
                else
                {
                    segEnd = i;
                    segCount++;
                    segSumX += midX;
                    segSumY += midY;
                    if (absDeviation > segMaxAbs) { segMaxAbs = absDeviation; segPeakSigned = deviation; }
                }
            }
            else if (inSegment)
            {
                defectSegments.Add(new(segStart, segEnd, segCount, segMaxAbs, segPeakSigned, segSumX / segCount, segSumY / segCount));
                inSegment = false;
            }
        }

        if (inSegment)
            defectSegments.Add(new(segStart, segEnd, segCount, segMaxAbs, segPeakSigned, segSumX / segCount, segSumY / segCount));

        result = new EdgePairInspectionResult(
            line1, line2, deviations, defectSegments, markerPoints, defectSegments.Count, maxDeviation, missingEdgeCount);
        error = string.Empty;
        return true;
    }

    public static bool TrySelectBestLinePair(
        IReadOnlyList<LineData>? rawSegments, double expectedWidth, double tolerance,
        out LineData line1, out LineData line2)
    {
        line1 = new LineData();
        line2 = new LineData();
        if (rawSegments == null || rawSegments.Count < 2) return false;

        var candidates = rawSegments
            .Where(s => s != null && TryValidateLineCoordinates(s.StartX, s.StartY, s.EndX, s.EndY, out _))
            .OrderByDescending(s => s.Length)
            .Take(30)
            .ToList();
        if (candidates.Count < 2) return false;

        var bestScore = double.NegativeInfinity;
        (LineData First, LineData Second)? bestPair = null;

        for (var i = 0; i < candidates.Count; i++)
        {
            for (var j = i + 1; j < candidates.Count; j++)
            {
                var a = candidates[i];
                var b = candidates[j];
                if (AngleDiff(a.Angle, b.Angle) > 8.0) continue;

                var separation = DistancePointToLine(a.MidX, a.MidY, b);
                if (separation <= 1.0) continue;
                if (!TryAlignLinePair(a, b, out var alignedA, out var alignedB, out _, out _, out _, out _)) continue;

                var widthDelta = Math.Abs(separation - expectedWidth);
                var score = alignedA.Length + alignedB.Length
                    - (widthDelta * (10.0 / (tolerance + 1.0)))
                    + (widthDelta <= tolerance ? 60.0 : 0.0);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestPair = (alignedA, alignedB);
                }
            }
        }

        if (!bestPair.HasValue) return false;
        (line1, line2) = bestPair.Value;
        return true;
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
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji)) { value = ji; return true; }
                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) && jd is >= int.MinValue and <= int.MaxValue && jd == Math.Truncate(jd))
                {
                    value = (int)jd;
                    return true;
                }
                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi; return true;
            default:
                value = default; return false;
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

    private static bool TryFindLocalEdgePoint(
        ReadOnlySpan<byte> edgeMap, int width, int height,
        EdgePairPoint2D predictedPoint, EdgePairPoint2D normal, int searchRadius, double stepToOppositeEdge,
        CancellationToken cancellationToken,
        out EdgePairPoint2D edgePoint)
    {
        edgePoint = default;
        if (width <= 0 || height <= 0) return false;
        var oppositeDistance = Math.Abs(stepToOppositeEdge);

        for (var delta = 0; delta <= searchRadius; delta++)
        {
            if ((delta & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var passes = delta == 0 ? 1 : 2;
            for (var pass = 0; pass < passes; pass++)
            {
                var signedDelta = pass == 0 ? delta : -delta;
                if (delta > 0 &&
                    oppositeDistance > 1.5 &&
                    (signedDelta * stepToOppositeEdge) > 0.0 &&
                    delta >= oppositeDistance - 1.5)
                {
                    continue;
                }

                var roundedX = (int)Math.Round(predictedPoint.X + (normal.X * signedDelta));
                var roundedY = (int)Math.Round(predictedPoint.Y + (normal.Y * signedDelta));

                var hitCount = 0;
                double sumX = 0.0, sumY = 0.0;
                for (var offsetY = -1; offsetY <= 1; offsetY++)
                {
                    var candidateY = roundedY + offsetY;
                    if ((uint)candidateY >= (uint)height) continue;
                    var rowOffset = candidateY * width;
                    for (var offsetX = -1; offsetX <= 1; offsetX++)
                    {
                        var candidateX = roundedX + offsetX;
                        if ((uint)candidateX >= (uint)width || edgeMap[rowOffset + candidateX] == 0) continue;
                        hitCount++;
                        sumX += candidateX;
                        sumY += candidateY;
                    }
                }

                if (hitCount > 0)
                {
                    edgePoint = new EdgePairPoint2D(sumX / hitCount, sumY / hitCount);
                    return true;
                }
            }
        }

        return false;
    }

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
        if (Math.Sqrt((dx * dx) + (dy * dy)) <= MinLineLength) return false;
        line = new LineData(fx1, fy1, fx2, fy2);
        return true;
    }

    private static bool TryGetExplicitInput(
        IReadOnlyDictionary<string, object>? inputs,
        string key,
        out bool found,
        out object? value,
        out string error)
    {
        found = false;
        value = null;
        error = string.Empty;
        if (inputs == null) return true;
        foreach (var kv in inputs)
        {
            if (!kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
            if (found)
            {
                error = $"Failed to resolve {key}: ambiguous duplicate input keys with differing casing.";
                return false;
            }

            if (kv.Value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
            {
                found = true;
                value = null;
                continue;
            }

            found = true;
            value = kv.Value;
        }

        if (found && value is null)
        {
            found = false;
        }

        return true;
    }

    private static double DistancePointToLine(double px, double py, LineData line)
    {
        double a = (double)line.EndY - line.StartY;
        double b = (double)line.StartX - line.EndX;
        double c = ((double)line.EndX * line.StartY) - ((double)line.StartX * line.EndY);
        var denominator = Math.Sqrt((a * a) + (b * b));
        return denominator <= MinLineLength ? 0.0 : Math.Abs((a * px) + (b * py) + c) / denominator;
    }

    private static double AngleDiff(double a, double b)
    {
        var diff = Math.Abs(a - b) % 180.0;
        return diff > 90.0 ? 180.0 - diff : diff;
    }

    private static bool TryParseEdgeMethod(string raw, out EdgePairEdgeMethodKind kind, out string canonical)
    {
        if (raw.Equals("Canny", StringComparison.OrdinalIgnoreCase)) { kind = EdgePairEdgeMethodKind.Canny; canonical = "Canny"; return true; }
        if (raw.Equals("Sobel", StringComparison.OrdinalIgnoreCase)) { kind = EdgePairEdgeMethodKind.Sobel; canonical = "Sobel"; return true; }
        kind = default;
        canonical = string.Empty;
        return false;
    }

    private static object? FindRawParameter(Operator @operator, string name) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error) { error = message; return false; }
}

public sealed class EdgePairDefectImageContractProvider : IOperatorImageContractProvider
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
                    "Input is converted to grayscale and quantized to CV_8UC1 before Canny/Sobel edge extraction and normal profile sampling.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && channels == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1.",
                    "Output Image is CV_8UC3 visualization; DefectCount, MaxDeviation, and Deviations are pixel-domain measurements.",
                    "8-bit 0..255 edge threshold working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    "IMAGE_NONFINITE_INPUT", "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
            foreach (var channels in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, channels, "Unsupported bit depth for edge-pair defect inspection.", "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before Canny/Sobel edge extraction.",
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
