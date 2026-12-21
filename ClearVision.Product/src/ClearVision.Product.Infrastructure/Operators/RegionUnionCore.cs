// RegionUnionCore.cs
// 区域并集纯托管核心实现（零 OpenCvSharp native 调用）

using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct RegionUnionCanvasPlan(
    int Width,
    int Height,
    long OffsetX,
    long OffsetY,
    bool IsClipped);

public readonly record struct RegionUnionResult(
    Region Region,
    int Area,
    int Region1Area,
    int Region2Area);

public static class RegionUnionCore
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
            if (parameter is null)
            {
                error = "Operator parameter entry cannot be null.";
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
            error = $"Unknown parameter '{@operator.Parameters[0].Name}' is not supported by RegionUnion.";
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
        region1 = new Region();
        region2 = new Region();

        if (inputs is null)
        {
            error = "Region1 required.";
            return false;
        }

        string? region1Key = null;
        string? region2Key = null;

        foreach (var key in inputs.Keys)
        {
            if (key.Equals(Region1InputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (region1Key is not null)
                {
                    error = $"Ambiguous input port keys detected: '{region1Key}' and '{key}'. Provide only a single '{Region1InputPort}' key.";
                    return false;
                }

                region1Key = key;
                continue;
            }

            if (key.Equals(Region2InputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (region2Key is not null)
                {
                    error = $"Ambiguous input port keys detected: '{region2Key}' and '{key}'. Provide only a single '{Region2InputPort}' key.";
                    return false;
                }

                region2Key = key;
                continue;
            }

            error = $"Unknown input port '{key}' is not supported by RegionUnion.";
            return false;
        }

        if (region1Key is null)
        {
            error = "Region1 required.";
            return false;
        }

        var raw1 = inputs[region1Key];
        if (raw1 is not Region r1)
        {
            error = raw1 is null
                ? "Region1 required."
                : $"Region1 required: expected Region, got {raw1.GetType().Name}.";
            return false;
        }

        if (region2Key is null)
        {
            error = "Region2 required.";
            return false;
        }

        var raw2 = inputs[region2Key];
        if (raw2 is not Region r2)
        {
            error = raw2 is null
                ? "Region2 required."
                : $"Region2 required: expected Region, got {raw2.GetType().Name}.";
            return false;
        }

        region1 = r1;
        region2 = r2;
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeRuns(
        Region? region,
        out List<RunLength> normalizedRuns,
        out long area,
        out string error)
    {
        normalizedRuns = [];
        area = 0;
        error = string.Empty;

        if (region is null || region.RunLengths.Count == 0)
        {
            return true;
        }

        var rawRuns = region.RunLengths;
        var valid = new List<RunLength>(rawRuns.Count);
        for (int i = 0; i < rawRuns.Count; i++)
        {
            var run = rawRuns[i];
            if (run.EndX >= run.StartX)
            {
                valid.Add(run);
            }
        }

        if (valid.Count == 0)
        {
            return true;
        }

        valid.Sort(CompareRuns);

        var current = valid[0];
        for (int i = 1; i < valid.Count; i++)
        {
            var next = valid[i];
            if (next.Y == current.Y && (long)next.StartX <= (long)current.EndX + 1L)
            {
                if (next.EndX > current.EndX)
                {
                    current = new RunLength(current.Y, current.StartX, next.EndX);
                }
            }
            else
            {
                if (!TryAppendRunAndAccumulateArea(normalizedRuns, current, ref area, out error))
                {
                    return false;
                }

                current = next;
            }
        }

        if (!TryAppendRunAndAccumulateArea(normalizedRuns, current, ref area, out error))
        {
            return false;
        }

        return true;
    }

    public static bool TryComputeUnion(
        Region? region1,
        Region? region2,
        out RegionUnionResult result,
        out string error)
    {
        result = new RegionUnionResult(new Region(), 0, 0, 0);

        if (!TryNormalizeRuns(region1, out var runs1, out var area1, out error))
        {
            return false;
        }

        if (!TryNormalizeRuns(region2, out var runs2, out var area2, out error))
        {
            return false;
        }

        if (runs1.Count == 0 && runs2.Count == 0)
        {
            result = new RegionUnionResult(new Region(), 0, 0, 0);
            error = string.Empty;
            return true;
        }

        var merged = new List<RunLength>(runs1.Count + runs2.Count);
        long unionArea = 0;

        int i = 0;
        int j = 0;
        bool hasCurrent = false;
        RunLength current = default;

        while (i < runs1.Count || j < runs2.Count)
        {
            RunLength next;
            if (i >= runs1.Count)
            {
                next = runs2[j++];
            }
            else if (j >= runs2.Count)
            {
                next = runs1[i++];
            }
            else if (CompareRuns(runs1[i], runs2[j]) <= 0)
            {
                next = runs1[i++];
            }
            else
            {
                next = runs2[j++];
            }

            if (!hasCurrent)
            {
                current = next;
                hasCurrent = true;
                continue;
            }

            if (next.Y == current.Y && (long)next.StartX <= (long)current.EndX + 1L)
            {
                if (next.EndX > current.EndX)
                {
                    current = new RunLength(current.Y, current.StartX, next.EndX);
                }
            }
            else
            {
                if (!TryAppendRunAndAccumulateArea(merged, current, ref unionArea, out error))
                {
                    return false;
                }

                current = next;
            }
        }

        if (hasCurrent && !TryAppendRunAndAccumulateArea(merged, current, ref unionArea, out error))
        {
            return false;
        }

        var unionRegion = merged.Count == 0 ? new Region() : new Region(merged);
        result = new RegionUnionResult(unionRegion, (int)unionArea, (int)area1, (int)area2);
        error = string.Empty;
        return true;
    }

    public static RegionUnionCanvasPlan CreatePreviewCanvasPlan(Region? unionRegion)
    {
        if (unionRegion is null || unionRegion.RunLengths.Count == 0)
        {
            return new RegionUnionCanvasPlan(
                MinPreviewCanvasWidth,
                MinPreviewCanvasHeight,
                0L,
                0L,
                false);
        }

        bool foundValid = false;
        long minX = 0;
        long maxX = 0;
        long minY = 0;
        long maxY = 0;

        var runs = unionRegion.RunLengths;
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.EndX < run.StartX)
            {
                continue;
            }

            if (!foundValid)
            {
                minX = run.StartX;
                maxX = run.EndX;
                minY = run.Y;
                maxY = run.Y;
                foundValid = true;
            }
            else
            {
                if (run.StartX < minX) minX = run.StartX;
                if (run.EndX > maxX) maxX = run.EndX;
                if (run.Y < minY) minY = run.Y;
                if (run.Y > maxY) maxY = run.Y;
            }
        }

        if (!foundValid)
        {
            return new RegionUnionCanvasPlan(
                MinPreviewCanvasWidth,
                MinPreviewCanvasHeight,
                0L,
                0L,
                false);
        }

        long bboxWidth = (maxX - minX) + 1L;
        long bboxHeight = (maxY - minY) + 1L;
        long desiredWidth = Math.Max((long)MinPreviewCanvasWidth, bboxWidth + PreviewPaddingPx * 2L);
        long desiredHeight = Math.Max((long)MinPreviewCanvasHeight, bboxHeight + PreviewPaddingPx * 2L);

        int width = (int)Math.Min(desiredWidth, MaxPreviewCanvasWidth);
        int height = (int)Math.Min(desiredHeight, MaxPreviewCanvasHeight);
        bool isClipped = desiredWidth > MaxPreviewCanvasWidth || desiredHeight > MaxPreviewCanvasHeight;

        long offsetX = (long)PreviewPaddingPx - minX;
        long offsetY = (long)PreviewPaddingPx - minY;

        return new RegionUnionCanvasPlan(width, height, offsetX, offsetY, isClipped);
    }

    public static bool TryClipRunToViewport(
        RunLength run,
        long offsetX,
        long offsetY,
        int canvasWidth,
        int canvasHeight,
        out int destY,
        out int destStartX,
        out int destEndX)
    {
        destY = 0;
        destStartX = 0;
        destEndX = 0;

        if (canvasWidth <= 0 || canvasHeight <= 0 || run.EndX < run.StartX)
        {
            return false;
        }

        long yLong = (long)run.Y + offsetY;
        if (yLong < 0L || yLong >= canvasHeight)
        {
            return false;
        }

        long startXLong = (long)run.StartX + offsetX;
        long endXLong = (long)run.EndX + offsetX;
        long clippedStart = Math.Max(0L, startXLong);
        long clippedEnd = Math.Min((long)canvasWidth - 1L, endXLong);

        if (clippedStart > clippedEnd)
        {
            return false;
        }

        destY = (int)yLong;
        destStartX = (int)clippedStart;
        destEndX = (int)clippedEnd;
        return true;
    }

    private static int CompareRuns(RunLength a, RunLength b)
    {
        int yCmp = a.Y.CompareTo(b.Y);
        if (yCmp != 0) return yCmp;

        int startCmp = a.StartX.CompareTo(b.StartX);
        if (startCmp != 0) return startCmp;

        return a.EndX.CompareTo(b.EndX);
    }

    private static bool TryAppendRunAndAccumulateArea(
        List<RunLength> destination,
        RunLength run,
        ref long area,
        out string error)
    {
        long runLength = (long)run.EndX - (long)run.StartX + 1L;
        if (runLength > int.MaxValue - area)
        {
            error = $"Region area exceeds Int32.MaxValue ({int.MaxValue}) during union normalization.";
            return false;
        }

        area += runLength;
        destination.Add(run);
        error = string.Empty;
        return true;
    }
}
