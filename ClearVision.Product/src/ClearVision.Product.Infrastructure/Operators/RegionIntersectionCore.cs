// RegionIntersectionCore.cs
// 区域交集纯托管核心实现（零 OpenCvSharp native 依赖）

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct RegionIntersectionResult(
    Region Region,
    int Area,
    int Region1Area,
    int Region2Area,
    double OverlapRatio);

public readonly record struct RegionIntersectionCanvasPlan(
    int Width,
    int Height,
    long OffsetX,
    long OffsetY,
    bool IsClipped);

public static class RegionIntersectionCore
{
    public const string Region1InputPort = "Region1";
    public const string Region2InputPort = "Region2";

    public const int MinPreviewCanvasWidth = 400;
    public const int MinPreviewCanvasHeight = 300;
    public const int MaxPreviewCanvasWidth = 4096;
    public const int MaxPreviewCanvasHeight = 4096;
    public const int PreviewPaddingPx = 20;

    public static bool TryValidateParameters(Operator @operator, out string error)
    {
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Name))
            {
                error = "Parameter name must not be empty.";
                return false;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        if (@operator.Parameters.Count > 0)
        {
            error = $"Unknown parameter '{@operator.Parameters[0].Name}' is not supported by RegionIntersection.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryResolveInputs(
        Dictionary<string, object>? inputs,
        out Region region1,
        out Region region2,
        out string error)
    {
        region1 = null!;
        region2 = null!;
        error = string.Empty;

        if (inputs is null || inputs.Count == 0)
        {
            error = $"{Region1InputPort} required.";
            return false;
        }

        string? matchedKey1 = null;
        string? matchedKey2 = null;

        foreach (var key in inputs.Keys)
        {
            if (key.Equals(Region1InputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (matchedKey1 is not null)
                {
                    error = $"Ambiguous input port keys detected: '{matchedKey1}' and '{key}'. Provide only a single '{Region1InputPort}' key.";
                    return false;
                }

                matchedKey1 = key;
            }
            else if (key.Equals(Region2InputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (matchedKey2 is not null)
                {
                    error = $"Ambiguous input port keys detected: '{matchedKey2}' and '{key}'. Provide only a single '{Region2InputPort}' key.";
                    return false;
                }

                matchedKey2 = key;
            }
            else
            {
                error = $"Unknown input port '{key}'. Supported input ports: '{Region1InputPort}', '{Region2InputPort}'.";
                return false;
            }
        }

        if (matchedKey1 is null)
        {
            error = $"{Region1InputPort} required.";
            return false;
        }

        if (matchedKey2 is null)
        {
            error = $"{Region2InputPort} required.";
            return false;
        }

        var value1 = inputs[matchedKey1];
        var value2 = inputs[matchedKey2];

        if (!matchedKey1.Equals(Region1InputPort, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey1);
            inputs[Region1InputPort] = value1;
        }

        if (!matchedKey2.Equals(Region2InputPort, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey2);
            inputs[Region2InputPort] = value2;
        }

        if (value1 is not Region r1)
        {
            error = value1 is null
                ? $"{Region1InputPort} required."
                : $"Input '{Region1InputPort}' must be of type Region, got '{value1.GetType().Name}'.";
            return false;
        }

        if (value2 is not Region r2)
        {
            error = value2 is null
                ? $"{Region2InputPort} required."
                : $"Input '{Region2InputPort}' must be of type Region, got '{value2.GetType().Name}'.";
            return false;
        }

        region1 = r1;
        region2 = r2;
        return true;
    }

    public static bool TryIntersect(
        Region region1,
        Region region2,
        out RegionIntersectionResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (region1 is null)
        {
            error = $"{Region1InputPort} required.";
            return false;
        }

        if (region2 is null)
        {
            error = $"{Region2InputPort} required.";
            return false;
        }

        if (!TryNormalizeRunsAndComputeArea(region1, Region1InputPort, out var runs1, out var area1, out error))
        {
            return false;
        }

        if (!TryNormalizeRunsAndComputeArea(region2, Region2InputPort, out var runs2, out var area2, out error))
        {
            return false;
        }

        if (runs1.Count == 0 || runs2.Count == 0)
        {
            result = new RegionIntersectionResult(new Region(), 0, (int)area1, (int)area2, 0.0);
            return true;
        }

        var intersectRuns = new List<RunLength>();
        long intersectionArea = 0;

        int i = 0;
        int j = 0;
        while (i < runs1.Count && j < runs2.Count)
        {
            var r1 = runs1[i];
            var r2 = runs2[j];

            if (r1.Y < r2.Y)
            {
                i++;
                continue;
            }

            if (r2.Y < r1.Y)
            {
                j++;
                continue;
            }

            int start = Math.Max(r1.StartX, r2.StartX);
            int end = Math.Min(r1.EndX, r2.EndX);
            if (start <= end)
            {
                intersectRuns.Add(new RunLength(r1.Y, start, end));
                intersectionArea += (long)end - start + 1L;
            }

            if (r1.EndX < r2.EndX)
            {
                i++;
            }
            else if (r2.EndX < r1.EndX)
            {
                j++;
            }
            else
            {
                i++;
                j++;
            }
        }

        var intersection = intersectRuns.Count == 0 ? new Region() : new Region(intersectRuns);
        long minArea = Math.Min(area1, area2);
        double overlapRatio = minArea > 0
            ? Math.Clamp((double)intersectionArea / minArea, 0.0, 1.0)
            : 0.0;

        result = new RegionIntersectionResult(
            intersection,
            (int)intersectionArea,
            (int)area1,
            (int)area2,
            overlapRatio);
        return true;
    }

    public static RegionIntersectionCanvasPlan CreatePreviewCanvasPlan(
        Region? region1,
        Region? region2,
        Region? intersection = null)
    {
        bool hasBounds = false;
        long minX = 0;
        long minY = 0;
        long maxX = 0;
        long maxY = 0;

        AccumulateBounds(region1, ref hasBounds, ref minX, ref minY, ref maxX, ref maxY);
        AccumulateBounds(region2, ref hasBounds, ref minX, ref minY, ref maxX, ref maxY);
        AccumulateBounds(intersection, ref hasBounds, ref minX, ref minY, ref maxX, ref maxY);

        if (!hasBounds)
        {
            return new RegionIntersectionCanvasPlan(
                MinPreviewCanvasWidth,
                MinPreviewCanvasHeight,
                0,
                0,
                false);
        }

        long bboxWidth = Math.Max(0L, maxX - minX);
        long bboxHeight = Math.Max(0L, maxY - minY);
        long desiredWidth = Math.Max((long)MinPreviewCanvasWidth, bboxWidth + PreviewPaddingPx * 2L);
        long desiredHeight = Math.Max((long)MinPreviewCanvasHeight, bboxHeight + PreviewPaddingPx * 2L);

        int width = (int)Math.Min(desiredWidth, MaxPreviewCanvasWidth);
        int height = (int)Math.Min(desiredHeight, MaxPreviewCanvasHeight);
        bool isClipped = desiredWidth > MaxPreviewCanvasWidth || desiredHeight > MaxPreviewCanvasHeight;

        long offsetX = (long)PreviewPaddingPx - minX;
        long offsetY = (long)PreviewPaddingPx - minY;

        return new RegionIntersectionCanvasPlan(width, height, offsetX, offsetY, isClipped);
    }

    public static bool TryClipRunToViewport(
        RunLength run,
        long offsetX,
        long offsetY,
        int viewportWidth,
        int viewportHeight,
        out int destY,
        out int destStartX,
        out int destEndX)
    {
        destY = 0;
        destStartX = 0;
        destEndX = 0;

        if (viewportWidth <= 0 || viewportHeight <= 0 || run.StartX > run.EndX)
        {
            return false;
        }

        long yLong = (long)run.Y + offsetY;
        if (yLong < 0 || yLong >= viewportHeight)
        {
            return false;
        }

        long startXLong = (long)run.StartX + offsetX;
        long endXLong = (long)run.EndX + offsetX;
        long clippedStart = Math.Max(0L, startXLong);
        long clippedEnd = Math.Min((long)viewportWidth - 1L, endXLong);

        if (clippedStart > clippedEnd)
        {
            return false;
        }

        destY = (int)yLong;
        destStartX = (int)clippedStart;
        destEndX = (int)clippedEnd;
        return true;
    }

    private static bool TryNormalizeRunsAndComputeArea(
        Region region,
        string portName,
        out List<RunLength> normalized,
        out long totalArea,
        out string error)
    {
        normalized = [];
        totalArea = 0;
        error = string.Empty;

        var rawRuns = region.RunLengths;
        if (rawRuns.Count == 0)
        {
            return true;
        }

        var validRuns = new List<RunLength>(rawRuns.Count);
        for (int i = 0; i < rawRuns.Count; i++)
        {
            var run = rawRuns[i];
            if (run.EndX >= run.StartX)
            {
                validRuns.Add(run);
            }
        }

        if (validRuns.Count == 0)
        {
            return true;
        }

        validRuns.Sort(static (a, b) =>
        {
            int cmpY = a.Y.CompareTo(b.Y);
            if (cmpY != 0)
            {
                return cmpY;
            }

            int cmpStart = a.StartX.CompareTo(b.StartX);
            return cmpStart != 0 ? cmpStart : a.EndX.CompareTo(b.EndX);
        });

        var current = validRuns[0];
        for (int i = 1; i < validRuns.Count; i++)
        {
            var next = validRuns[i];
            if (next.Y == current.Y && (long)next.StartX <= (long)current.EndX + 1L)
            {
                if (next.EndX > current.EndX)
                {
                    current = new RunLength(current.Y, current.StartX, next.EndX);
                }
            }
            else
            {
                totalArea += (long)current.EndX - current.StartX + 1L;
                if (totalArea > int.MaxValue)
                {
                    error = $"Input '{portName}' normalized area exceeds Int32.MaxValue ({int.MaxValue}).";
                    return false;
                }

                normalized.Add(current);
                current = next;
            }
        }

        totalArea += (long)current.EndX - current.StartX + 1L;
        if (totalArea > int.MaxValue)
        {
            error = $"Input '{portName}' normalized area exceeds Int32.MaxValue ({int.MaxValue}).";
            return false;
        }

        normalized.Add(current);
        return true;
    }

    private static void AccumulateBounds(
        Region? region,
        ref bool hasBounds,
        ref long minX,
        ref long minY,
        ref long maxX,
        ref long maxY)
    {
        if (region is null || region.RunLengths.Count == 0)
        {
            return;
        }

        var runs = region.RunLengths;
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.EndX < run.StartX)
            {
                continue;
            }

            long runMinX = run.StartX;
            long runMaxX = (long)run.EndX + 1L;
            long runMinY = run.Y;
            long runMaxY = (long)run.Y + 1L;

            if (!hasBounds)
            {
                hasBounds = true;
                minX = runMinX;
                minY = runMinY;
                maxX = runMaxX;
                maxY = runMaxY;
            }
            else
            {
                if (runMinX < minX) minX = runMinX;
                if (runMinY < minY) minY = runMinY;
                if (runMaxX > maxX) maxX = runMaxX;
                if (runMaxY > maxY) maxY = runMaxY;
            }
        }
    }
}
