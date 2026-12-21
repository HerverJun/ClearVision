using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct RegionDifferenceResult(
    Region Region,
    int Area,
    int Region1Area,
    int Region2Area,
    int RemovedArea);

public readonly record struct RegionDifferenceCanvasPlan(
    int Width,
    int Height,
    long OffsetX,
    long OffsetY,
    bool IsClipped);

public static class RegionDifferenceCore
{
    public const string Region1InputPort = "Region1";
    public const string Region2InputPort = "Region2";

    public const int MinPreviewCanvasWidth = 400;
    public const int MinPreviewCanvasHeight = 300;
    public const int MaxPreviewCanvasWidth = 4096;
    public const int MaxPreviewCanvasHeight = 4096;
    public const int PreviewPaddingPx = 20;

    private readonly record struct RegionDifferenceRow(int Y, List<RunLength> Runs);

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
                error = "Parameter name cannot be null or empty.";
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
            error = $"Unknown parameter '{@operator.Parameters[0].Name}' is not supported by RegionDifferenceOperator.";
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
        error = string.Empty;

        if (inputs is null || inputs.Count == 0)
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
            }
            else if (key.Equals(Region2InputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (region2Key is not null)
                {
                    error = $"Ambiguous input port keys detected: '{region2Key}' and '{key}'. Provide only a single '{Region2InputPort}' key.";
                    return false;
                }

                region2Key = key;
            }
            else
            {
                error = $"Unknown input port '{key}'. Supported ports: {Region1InputPort}, {Region2InputPort}.";
                return false;
            }
        }

        if (region1Key is null)
        {
            error = "Region1 required.";
            return false;
        }

        if (region2Key is null)
        {
            error = "Region2 required.";
            return false;
        }

        var rawRegion1 = inputs[region1Key];
        var rawRegion2 = inputs[region2Key];

        if (!region1Key.Equals(Region1InputPort, StringComparison.Ordinal))
        {
            inputs.Remove(region1Key);
            inputs[Region1InputPort] = rawRegion1;
        }

        if (!region2Key.Equals(Region2InputPort, StringComparison.Ordinal))
        {
            inputs.Remove(region2Key);
            inputs[Region2InputPort] = rawRegion2;
        }

        if (rawRegion1 is not Region r1)
        {
            error = $"Input '{Region1InputPort}' must be a Region (got {rawRegion1?.GetType().Name ?? "null"}).";
            return false;
        }

        if (rawRegion2 is not Region r2)
        {
            error = $"Input '{Region2InputPort}' must be a Region (got {rawRegion2?.GetType().Name ?? "null"}).";
            return false;
        }

        region1 = r1;
        region2 = r2;
        return true;
    }

    public static bool TryComputeDifference(
        Region region1,
        Region region2,
        out RegionDifferenceResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (region1 is null)
        {
            error = "Region1 required.";
            return false;
        }

        if (region2 is null)
        {
            error = "Region2 required.";
            return false;
        }

        if (!TryNormalizeRows(region1, Region1InputPort, out var rows1, out var area1, out error) ||
            !TryNormalizeRows(region2, Region2InputPort, out var rows2, out var area2, out error))
        {
            return false;
        }

        if (rows1.Count == 0)
        {
            result = new RegionDifferenceResult(new Region(), 0, 0, (int)area2, 0);
            return true;
        }

        if (rows2.Count == 0)
        {
            var copyRuns = new List<RunLength>();
            for (int r = 0; r < rows1.Count; r++)
            {
                copyRuns.AddRange(rows1[r].Runs);
            }

            result = new RegionDifferenceResult(
                new Region(copyRuns),
                (int)area1,
                (int)area1,
                0,
                0);
            return true;
        }

        var diffRuns = new List<RunLength>();
        long diffArea = 0;

        int i1 = 0;
        int i2 = 0;
        while (i1 < rows1.Count)
        {
            var row1 = rows1[i1];
            while (i2 < rows2.Count && rows2[i2].Y < row1.Y)
            {
                i2++;
            }

            if (i2 >= rows2.Count || rows2[i2].Y > row1.Y)
            {
                for (int a = 0; a < row1.Runs.Count; a++)
                {
                    var run = row1.Runs[a];
                    diffRuns.Add(run);
                    diffArea += (long)run.EndX - run.StartX + 1L;
                }

                i1++;
                continue;
            }

            SubtractSortedRowRuns(row1.Y, row1.Runs, rows2[i2].Runs, diffRuns, ref diffArea);
            i1++;
            i2++;
        }

        long removedArea = area1 - diffArea;
        result = new RegionDifferenceResult(
            diffRuns.Count == 0 ? new Region() : new Region(diffRuns),
            (int)diffArea,
            (int)area1,
            (int)area2,
            (int)removedArea);
        return true;
    }

    public static RegionDifferenceCanvasPlan CreatePreviewCanvasPlan(
        Region? region1,
        Region? region2 = null,
        Region? difference = null)
    {
        bool hasBounds = false;
        long minX = 0;
        long minY = 0;
        long maxX = 0;
        long maxY = 0;

        AccumulateBounds(region1, ref hasBounds, ref minX, ref minY, ref maxX, ref maxY);
        AccumulateBounds(region2, ref hasBounds, ref minX, ref minY, ref maxX, ref maxY);
        AccumulateBounds(difference, ref hasBounds, ref minX, ref minY, ref maxX, ref maxY);

        if (!hasBounds)
        {
            return new RegionDifferenceCanvasPlan(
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

        return new RegionDifferenceCanvasPlan(width, height, offsetX, offsetY, isClipped);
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

        if (viewportWidth <= 0 || viewportHeight <= 0 || run.EndX < run.StartX)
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

    private static void SubtractSortedRowRuns(
        int y,
        List<RunLength> rowA,
        List<RunLength> rowB,
        List<RunLength> output,
        ref long outputArea)
    {
        int j = 0;
        int n = rowB.Count;

        for (int i = 0; i < rowA.Count; i++)
        {
            var run1 = rowA[i];
            long currentStart = run1.StartX;
            long run1End = run1.EndX;

            while (j < n && rowB[j].EndX < currentStart)
            {
                j++;
            }

            int k = j;
            while (k < n && rowB[k].StartX <= run1End)
            {
                long bStart = rowB[k].StartX;
                long bEnd = rowB[k].EndX;

                if (bStart > currentStart)
                {
                    int leftStart = (int)currentStart;
                    int leftEnd = (int)(bStart - 1L);
                    output.Add(new RunLength(y, leftStart, leftEnd));
                    outputArea += (long)leftEnd - leftStart + 1L;
                }

                long nextStart = bEnd + 1L;
                if (nextStart > currentStart)
                {
                    currentStart = nextStart;
                }

                if (bEnd <= run1End)
                {
                    j = k + 1;
                }

                if (currentStart > run1End)
                {
                    break;
                }

                k++;
            }

            if (currentStart <= run1End)
            {
                int tailStart = (int)currentStart;
                int tailEnd = (int)run1End;
                output.Add(new RunLength(y, tailStart, tailEnd));
                outputArea += (long)tailEnd - tailStart + 1L;
            }
        }
    }

    private static bool TryNormalizeRows(
        Region region,
        string portName,
        out List<RegionDifferenceRow> rows,
        out long totalArea,
        out string error)
    {
        rows = [];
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

        int currentY = validRuns[0].Y;
        var currentRowRuns = new List<RunLength>();
        var currentRun = validRuns[0];

        for (int i = 1; i < validRuns.Count; i++)
        {
            var next = validRuns[i];
            if (next.Y != currentY)
            {
                currentRowRuns.Add(currentRun);
                if (!TryAccumulateArea(ref totalArea, currentRun, portName, out error))
                {
                    return false;
                }

                rows.Add(new RegionDifferenceRow(currentY, currentRowRuns));
                currentY = next.Y;
                currentRowRuns = [];
                currentRun = next;
                continue;
            }

            if ((long)next.StartX <= (long)currentRun.EndX + 1L)
            {
                if (next.EndX > currentRun.EndX)
                {
                    currentRun = new RunLength(currentY, currentRun.StartX, next.EndX);
                }
            }
            else
            {
                currentRowRuns.Add(currentRun);
                if (!TryAccumulateArea(ref totalArea, currentRun, portName, out error))
                {
                    return false;
                }

                currentRun = next;
            }
        }

        currentRowRuns.Add(currentRun);
        if (!TryAccumulateArea(ref totalArea, currentRun, portName, out error))
        {
            return false;
        }

        rows.Add(new RegionDifferenceRow(currentY, currentRowRuns));
        return true;
    }

    private static bool TryAccumulateArea(ref long totalArea, RunLength run, string portName, out string error)
    {
        long runLength = (long)run.EndX - run.StartX + 1L;
        if (runLength > int.MaxValue - totalArea)
        {
            error = $"Input '{portName}' normalized area exceeds Int32.MaxValue.";
            return false;
        }

        totalArea += runLength;
        error = string.Empty;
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

            long rx0 = run.StartX;
            long rx1 = (long)run.EndX + 1L;
            long ry0 = run.Y;
            long ry1 = (long)run.Y + 1L;

            if (!hasBounds)
            {
                hasBounds = true;
                minX = rx0;
                maxX = rx1;
                minY = ry0;
                maxY = ry1;
            }
            else
            {
                if (rx0 < minX) minX = rx0;
                if (rx1 > maxX) maxX = rx1;
                if (ry0 < minY) minY = ry0;
                if (ry1 > maxY) maxY = ry1;
            }
        }
    }
}
