using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum RegionErosionKernelShape
{
    Rectangle = 0,
    Ellipse = 1,
    Cross = 2
}

public readonly record struct RegionErosionParameters(
    RegionErosionKernelShape KernelShape,
    string KernelShapeName,
    int KernelWidth,
    int KernelHeight,
    int Iterations);

public readonly record struct RegionErosionRowSpan(int Dy, int DxMin, int DxMax);

public readonly record struct RegionErosionCanvasPlan(
    int Width,
    int Height,
    double OriginX,
    double OriginY,
    double PadX,
    double PadY,
    double Scale,
    bool IsScaled);

public static class RegionErosionCore
{
    public const string RegionInputPort = "Region";
    public const string ImageInputPort = "Image";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const int MinKernelSize = 1;
    public const int MaxKernelSize = 99;
    public const int MinIterations = 1;
    public const int MaxIterations = 100;
    public const int MaxRunCount = 5_000_000;

    public const int MinCanvasWidth = 400;
    public const int MinCanvasHeight = 300;
    public const int MaxCanvasDimension = 4096;
    public const int DefaultCanvasPadding = 20;

    public const string DefaultKernelShapeName = "Rectangle";
    public const int DefaultKernelWidth = 3;
    public const int DefaultKernelHeight = 3;
    public const int DefaultIterations = 1;

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];
    public static readonly string[] AllDepths = [DepthCv8U, DepthCv8S, DepthCv16U, DepthCv16S, DepthCv32S, DepthCv32F, DepthCv64F];

    public static bool TryResolveParameters(
        Operator @operator,
        out RegionErosionParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictKernelShape(@operator, out var shape, out var shapeName, out error))
        {
            return false;
        }

        if (!TryReadBoundedIntParam(@operator, "KernelWidth", DefaultKernelWidth, MinKernelSize, MaxKernelSize, out var kernelWidth, out error) ||
            !TryReadBoundedIntParam(@operator, "KernelHeight", DefaultKernelHeight, MinKernelSize, MaxKernelSize, out var kernelHeight, out error) ||
            !TryReadBoundedIntParam(@operator, "Iterations", DefaultIterations, MinIterations, MaxIterations, out var iterations, out error))
        {
            return false;
        }

        parameters = new RegionErosionParameters(shape, shapeName, kernelWidth, kernelHeight, iterations);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out bool hasRegion,
        out bool hasNonNullImage,
        out string error)
    {
        hasRegion = false;
        hasNonNullImage = false;
        error = string.Empty;

        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        if (!TryFindSingleCaseInsensitiveKey(inputs, RegionInputPort, out var matchedRegionKey, out error) ||
            !TryFindSingleCaseInsensitiveKey(inputs, ImageInputPort, out var matchedImageKey, out error))
        {
            return false;
        }

        if (matchedRegionKey is not null)
        {
            if (!string.Equals(matchedRegionKey, RegionInputPort, StringComparison.Ordinal))
            {
                var value = inputs[matchedRegionKey];
                inputs.Remove(matchedRegionKey);
                inputs[RegionInputPort] = value;
            }

            hasRegion = inputs[RegionInputPort] is not null;
        }

        if (matchedImageKey is not null)
        {
            if (!string.Equals(matchedImageKey, ImageInputPort, StringComparison.Ordinal))
            {
                var value = inputs[matchedImageKey];
                inputs.Remove(matchedImageKey);
                inputs[ImageInputPort] = value;
            }

            hasNonNullImage = inputs[ImageInputPort] is not null;
        }

        return true;
    }

    public static bool IsSupportedImageLayout(
        string depthName,
        int channels,
        out bool requiresFiniteCheck,
        out string error)
    {
        requiresFiniteCheck = false;
        if (Array.IndexOf(AdmittedDepths, depthName) < 0)
        {
            error = $"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth '{depthName}'. Supported depths: {string.Join(", ", AdmittedDepths)}.";
            return false;
        }

        if (Array.IndexOf(AdmittedChannels, channels) < 0)
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: Unsupported channel count '{channels}'. Supported channel counts: 1, 3, 4.";
            return false;
        }

        requiresFiniteCheck = depthName is DepthCv32F or DepthCv64F;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Builds exact row-wise horizontal closed intervals matching OpenCV cv::getStructuringElement
    /// with anchor ((width - 1) / 2, (height - 1) / 2).
    /// </summary>
    public static IReadOnlyList<RegionErosionRowSpan> BuildKernelRowSpans(
        RegionErosionKernelShape shape,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            return Array.Empty<RegionErosionRowSpan>();
        }

        int anchorX = width / 2;
        int anchorY = height / 2;
        int r = height / 2;
        int c = width / 2;
        double invR2 = r > 0 ? 1.0 / ((double)r * r) : 0.0;

        var spans = new List<RegionErosionRowSpan>(height);
        for (int i = 0; i < height; i++)
        {
            int j1 = 0;
            int j2 = 0;

            if (shape == RegionErosionKernelShape.Rectangle || (shape == RegionErosionKernelShape.Cross && i == r))
            {
                j1 = 0;
                j2 = width;
            }
            else if (shape == RegionErosionKernelShape.Cross)
            {
                j1 = c;
                j2 = c + 1;
            }
            else
            {
                int absDy = Math.Abs(i - r);
                if (absDy <= r)
                {
                    int dx = (int)Math.Round(
                        c * Math.Sqrt(((double)r * r - (double)absDy * absDy) * invR2),
                        MidpointRounding.ToEven);
                    j1 = Math.Max(c - dx, 0);
                    j2 = Math.Min(c + dx + 1, width);
                }
            }

            if (j2 > j1)
            {
                spans.Add(new RegionErosionRowSpan(i - anchorY, j1 - anchorX, (j2 - 1) - anchorX));
            }
        }

        return spans;
    }

    /// <summary>
    /// Performs exact pure-managed RLE row-interval morphological erosion.
    /// Equivalent to keeping (x, y) iff every (dx, dy) in the structuring element satisfies (x + dx, y + dy) in region.
    /// </summary>
    public static bool TryErodeRegion(
        Region region,
        RegionErosionParameters parameters,
        out Region eroded,
        out string error)
    {
        eroded = new Region();
        if (region is null)
        {
            error = "Input region must not be null.";
            return false;
        }

        if (parameters.KernelWidth < MinKernelSize || parameters.KernelWidth > MaxKernelSize)
        {
            error = $"KernelWidth must be between {MinKernelSize} and {MaxKernelSize} (got {parameters.KernelWidth}).";
            return false;
        }

        if (parameters.KernelHeight < MinKernelSize || parameters.KernelHeight > MaxKernelSize)
        {
            error = $"KernelHeight must be between {MinKernelSize} and {MaxKernelSize} (got {parameters.KernelHeight}).";
            return false;
        }

        if (parameters.Iterations < MinIterations || parameters.Iterations > MaxIterations)
        {
            error = $"Iterations must be between {MinIterations} and {MaxIterations} (got {parameters.Iterations}).";
            return false;
        }

        if (region.IsEmpty)
        {
            error = string.Empty;
            return true;
        }

        var rawRuns = region.RunLengths;
        if (rawRuns.Count > MaxRunCount)
        {
            error = $"Input region run count {rawRuns.Count} exceeds budget {MaxRunCount}.";
            return false;
        }

        for (int i = 0; i < rawRuns.Count; i++)
        {
            if (rawRuns[i].StartX > rawRuns[i].EndX)
            {
                error = $"Invalid run length at index {i}: StartX ({rawRuns[i].StartX}) > EndX ({rawRuns[i].EndX}).";
                return false;
            }
        }

        var spans = BuildKernelRowSpans(parameters.KernelShape, parameters.KernelWidth, parameters.KernelHeight);
        if (spans.Count == 0)
        {
            eroded = region.MergeAdjacentRuns();
            error = string.Empty;
            return true;
        }

        var currentRows = BuildMergedRowMap(rawRuns);
        List<RunLength>? lastRuns = null;

        for (int iter = 0; iter < parameters.Iterations; iter++)
        {
            if (!TryErodeOnce(currentRows, spans, out var nextRows, out var nextRuns, out error))
            {
                return false;
            }

            if (nextRuns.Count == 0)
            {
                eroded = new Region();
                error = string.Empty;
                return true;
            }

            currentRows = nextRows;
            lastRuns = nextRuns;
        }

        eroded = lastRuns is { Count: > 0 } ? new Region(lastRuns) : new Region();
        error = string.Empty;
        return true;
    }

    public static RegionErosionCanvasPlan BuildCanvasPlan(RegionRect bbox)
    {
        if (bbox.Width <= 0 || bbox.Height <= 0)
        {
            return new RegionErosionCanvasPlan(
                MinCanvasWidth,
                MinCanvasHeight,
                0,
                0,
                DefaultCanvasPadding,
                DefaultCanvasPadding,
                1.0,
                false);
        }

        long rawWidth = (long)bbox.Width + DefaultCanvasPadding * 2L;
        long rawHeight = (long)bbox.Height + DefaultCanvasPadding * 2L;

        if (rawWidth <= MaxCanvasDimension && rawHeight <= MaxCanvasDimension)
        {
            int width = (int)Math.Max(MinCanvasWidth, rawWidth);
            int height = (int)Math.Max(MinCanvasHeight, rawHeight);
            return new RegionErosionCanvasPlan(
                width,
                height,
                bbox.X,
                bbox.Y,
                DefaultCanvasPadding,
                DefaultCanvasPadding,
                1.0,
                false);
        }

        double maxContentW = MaxCanvasDimension - DefaultCanvasPadding * 2.0;
        double maxContentH = MaxCanvasDimension - DefaultCanvasPadding * 2.0;
        double scale = Math.Min(maxContentW / bbox.Width, maxContentH / bbox.Height);
        if (scale <= 0.0 || !double.IsFinite(scale))
        {
            scale = 1.0;
        }

        int scaledW = Math.Clamp((int)Math.Ceiling(bbox.Width * scale) + DefaultCanvasPadding * 2, MinCanvasWidth, MaxCanvasDimension);
        int scaledH = Math.Clamp((int)Math.Ceiling(bbox.Height * scale) + DefaultCanvasPadding * 2, MinCanvasHeight, MaxCanvasDimension);

        double padX = (scaledW - bbox.Width * scale) * 0.5;
        double padY = (scaledH - bbox.Height * scale) * 0.5;

        return new RegionErosionCanvasPlan(
            scaledW,
            scaledH,
            bbox.X,
            bbox.Y,
            padX,
            padY,
            scale,
            true);
    }

    public static bool TryClipRunToViewport(
        RunLength run,
        int viewportWidth,
        int viewportHeight,
        out int y,
        out int startX,
        out int endX)
    {
        y = 0;
        startX = 0;
        endX = 0;

        if (viewportWidth <= 0 || viewportHeight <= 0 || run.StartX > run.EndX)
        {
            return false;
        }

        if (run.Y < 0 || run.Y >= viewportHeight)
        {
            return false;
        }

        int clippedStart = Math.Max(0, run.StartX);
        int clippedEnd = Math.Min(viewportWidth - 1, run.EndX);
        if (clippedStart > clippedEnd)
        {
            return false;
        }

        y = run.Y;
        startX = clippedStart;
        endX = clippedEnd;
        return true;
    }

    public static bool TryMapRunToCanvas(
        RunLength run,
        RegionErosionCanvasPlan plan,
        out int yStart,
        out int yEnd,
        out int xStart,
        out int xEnd)
    {
        yStart = 0;
        yEnd = 0;
        xStart = 0;
        xEnd = 0;

        if (plan.Width <= 0 || plan.Height <= 0 || run.StartX > run.EndX)
        {
            return false;
        }

        if (!plan.IsScaled)
        {
            long py = (long)run.Y - (long)plan.OriginY + (long)plan.PadY;
            if (py < 0 || py >= plan.Height)
            {
                return false;
            }

            long px1 = (long)run.StartX - (long)plan.OriginX + (long)plan.PadX;
            long px2 = (long)run.EndX - (long)plan.OriginX + (long)plan.PadX;
            if (px2 < 0 || px1 >= plan.Width)
            {
                return false;
            }

            yStart = (int)py;
            yEnd = (int)py;
            xStart = (int)Math.Max(0L, px1);
            xEnd = (int)Math.Min(plan.Width - 1L, px2);
            return xStart <= xEnd;
        }

        double mappedY1 = ((double)run.Y - plan.OriginY) * plan.Scale + plan.PadY;
        double mappedY2 = (run.Y + 1.0 - plan.OriginY) * plan.Scale + plan.PadY;
        double mappedX1 = ((double)run.StartX - plan.OriginX) * plan.Scale + plan.PadX;
        double mappedX2 = (run.EndX + 1.0 - plan.OriginX) * plan.Scale + plan.PadX;

        int iy1 = Math.Max(0, (int)Math.Floor(mappedY1));
        int iy2 = Math.Min(plan.Height - 1, Math.Max(iy1, (int)Math.Ceiling(mappedY2) - 1));
        int ix1 = Math.Max(0, (int)Math.Floor(mappedX1));
        int ix2 = Math.Min(plan.Width - 1, Math.Max(ix1, (int)Math.Ceiling(mappedX2) - 1));

        if (iy1 >= plan.Height || ix1 >= plan.Width || iy1 > iy2 || ix1 > ix2)
        {
            return false;
        }

        yStart = iy1;
        yEnd = iy2;
        xStart = ix1;
        xEnd = ix2;
        return true;
    }

    private static Dictionary<int, (int StartX, int EndX)[]> BuildMergedRowMap(List<RunLength> runs)
    {
        var grouped = new Dictionary<int, List<(int StartX, int EndX)>>();
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (!grouped.TryGetValue(run.Y, out var list))
            {
                list = new List<(int StartX, int EndX)>();
                grouped[run.Y] = list;
            }

            list.Add((run.StartX, run.EndX));
        }

        var result = new Dictionary<int, (int StartX, int EndX)[]>(grouped.Count);
        foreach (var (y, list) in grouped)
        {
            if (list.Count > 1)
            {
                list.Sort(static (a, b) => a.StartX != b.StartX ? a.StartX.CompareTo(b.StartX) : a.EndX.CompareTo(b.EndX));
            }

            var merged = new List<(int StartX, int EndX)>(list.Count);
            var current = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                var next = list[i];
                if ((long)next.StartX <= (long)current.EndX + 1L)
                {
                    current = (current.StartX, Math.Max(current.EndX, next.EndX));
                }
                else
                {
                    merged.Add(current);
                    current = next;
                }
            }

            merged.Add(current);
            result[y] = merged.ToArray();
        }

        return result;
    }

    private static bool TryErodeOnce(
        Dictionary<int, (int StartX, int EndX)[]> rowMap,
        IReadOnlyList<RegionErosionRowSpan> spans,
        out Dictionary<int, (int StartX, int EndX)[]> nextRowMap,
        out List<RunLength> nextRuns,
        out string error)
    {
        nextRowMap = new Dictionary<int, (int StartX, int EndX)[]>();
        nextRuns = new List<RunLength>();
        error = string.Empty;

        var anchorSpan = spans[0];
        var survivingRows = new List<(int Y, (int StartX, int EndX)[] Intervals)>();
        var current = new List<(int StartX, int EndX)>();
        var scratch = new List<(int StartX, int EndX)>();
        long totalRuns = 0;

        foreach (var srcY in rowMap.Keys)
        {
            long candidateYLong = (long)srcY - anchorSpan.Dy;
            if (candidateYLong < int.MinValue || candidateYLong > int.MaxValue)
            {
                continue;
            }

            int y = (int)candidateYLong;

            // Fast pre-check: ensure all required source rows exist before building intervals.
            bool allRowsPresent = true;
            for (int s = 1; s < spans.Count; s++)
            {
                long targetYLong = (long)y + spans[s].Dy;
                if (targetYLong < int.MinValue || targetYLong > int.MaxValue || !rowMap.ContainsKey((int)targetYLong))
                {
                    allRowsPresent = false;
                    break;
                }
            }

            if (!allRowsPresent)
            {
                continue;
            }

            current.Clear();
            AppendShrunkIntervals(rowMap[srcY], anchorSpan, current);
            if (current.Count == 0)
            {
                continue;
            }

            for (int s = 1; s < spans.Count; s++)
            {
                var span = spans[s];
                var targetRuns = rowMap[(int)((long)y + span.Dy)];

                scratch.Clear();
                IntersectWithShrunk(current, targetRuns, span, scratch);
                if (scratch.Count == 0)
                {
                    current.Clear();
                    break;
                }

                (current, scratch) = (scratch, current);
            }

            if (current.Count == 0)
            {
                continue;
            }

            totalRuns += current.Count;
            if (totalRuns > MaxRunCount)
            {
                error = $"Eroded region run count exceeded budget {MaxRunCount}.";
                return false;
            }

            survivingRows.Add((y, current.ToArray()));
        }

        if (survivingRows.Count == 0)
        {
            return true;
        }

        survivingRows.Sort(static (a, b) => a.Y.CompareTo(b.Y));
        nextRowMap = new Dictionary<int, (int StartX, int EndX)[]>(survivingRows.Count);
        nextRuns = new List<RunLength>((int)totalRuns);

        for (int i = 0; i < survivingRows.Count; i++)
        {
            var (y, intervals) = survivingRows[i];
            nextRowMap[y] = intervals;
            for (int j = 0; j < intervals.Length; j++)
            {
                nextRuns.Add(new RunLength(y, intervals[j].StartX, intervals[j].EndX));
            }
        }

        return true;
    }

    private static void AppendShrunkIntervals(
        (int StartX, int EndX)[] runs,
        RegionErosionRowSpan span,
        List<(int StartX, int EndX)> output)
    {
        for (int i = 0; i < runs.Length; i++)
        {
            long s = (long)runs[i].StartX - span.DxMin;
            long e = (long)runs[i].EndX - span.DxMax;
            if (s < int.MinValue) s = int.MinValue;
            if (e > int.MaxValue) e = int.MaxValue;
            if (s <= e)
            {
                output.Add(((int)s, (int)e));
            }
        }
    }

    private static void IntersectWithShrunk(
        List<(int StartX, int EndX)> current,
        (int StartX, int EndX)[] targetRuns,
        RegionErosionRowSpan span,
        List<(int StartX, int EndX)> output)
    {
        int i = 0;
        int j = 0;

        while (i < current.Count && j < targetRuns.Length)
        {
            long bStartLong = (long)targetRuns[j].StartX - span.DxMin;
            long bEndLong = (long)targetRuns[j].EndX - span.DxMax;
            if (bStartLong > bEndLong)
            {
                j++;
                continue;
            }

            if (bStartLong < int.MinValue) bStartLong = int.MinValue;
            if (bEndLong > int.MaxValue) bEndLong = int.MaxValue;
            int bStart = (int)bStartLong;
            int bEnd = (int)bEndLong;

            int start = Math.Max(current[i].StartX, bStart);
            int end = Math.Min(current[i].EndX, bEnd);
            if (start <= end)
            {
                output.Add((start, end));
            }

            if (current[i].EndX < bEnd)
            {
                i++;
            }
            else
            {
                j++;
            }
        }
    }

    private static bool TryFindSingleCaseInsensitiveKey(
        Dictionary<string, object> inputs,
        string canonicalName,
        out string? matchedKey,
        out string error)
    {
        matchedKey = null;
        error = string.Empty;

        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous input port keys detected: '{matchedKey}' and '{key}'. Provide only a single '{canonicalName}' key.";
                return false;
            }

            matchedKey = key;
        }

        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictKernelShape(
        Operator @operator,
        out RegionErosionKernelShape shape,
        out string canonicalName,
        out string error)
    {
        shape = RegionErosionKernelShape.Rectangle;
        canonicalName = DefaultKernelShapeName;
        error = string.Empty;

        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("KernelShape", StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        string text;
        if (raw is string s)
        {
            text = s;
        }
        else if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            text = je.GetString() ?? string.Empty;
        }
        else
        {
            error = $"KernelShape must be a string value (got {raw.GetType().Name}: '{raw}').";
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var token = text.Trim();
        var pipeIdx = token.IndexOf('|');
        if (pipeIdx >= 0)
        {
            token = token[..pipeIdx].Trim();
        }

        switch (token.ToLowerInvariant())
        {
            case "rectangle":
                shape = RegionErosionKernelShape.Rectangle;
                canonicalName = "Rectangle";
                return true;
            case "ellipse":
                shape = RegionErosionKernelShape.Ellipse;
                canonicalName = "Ellipse";
                return true;
            case "cross":
                shape = RegionErosionKernelShape.Cross;
                canonicalName = "Cross";
                return true;
            default:
                error = $"KernelShape must be one of: Rectangle, Ellipse, Cross (got '{text}').";
                return false;
        }
    }

    private static bool TryReadBoundedIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        int minValue,
        int maxValue,
        out int value,
        out string error)
    {
        if (!TryReadStrictIntParam(@operator, paramName, defaultValue, out value, out error))
        {
            return false;
        }

        if (value < minValue || value > maxValue)
        {
            error = $"{paramName} must be between {minValue} and {maxValue} (got {value}).";
            return false;
        }

        return true;
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
            error = string.Empty;
            return true;
        }

        switch (raw)
        {
            case int i:
                value = i;
                error = string.Empty;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                error = string.Empty;
                return true;
            case short s:
                value = s;
                error = string.Empty;
                return true;
            case byte b:
                value = b;
                error = string.Empty;
                return true;
            case string str:
                if (int.TryParse(str.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    error = string.Empty;
                    return true;
                }

                value = default;
                error = $"{paramName} must be a strict integer (got '{str}').";
                return false;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                var jsonText = je.GetString();
                if (jsonText is not null &&
                    int.TryParse(jsonText.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var jsi))
                {
                    value = jsi;
                    error = string.Empty;
                    return true;
                }

                value = default;
                error = $"{paramName} must be a strict integer (got '{jsonText}').";
                return false;
            default:
                value = default;
                error = $"{paramName} must be a strict integer (got {raw.GetType().Name}: '{raw}').";
                return false;
        }
    }
}

public sealed class RegionErosionImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            RegionErosionCore.AdmittedDepths,
            RegionErosionCore.AdmittedChannels,
            "Optional reference Image supports CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels for CV_8UC3 overlay visualization only; region erosion computation is pure-managed RLE.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Converted to a CV_8UC3 visualization canvas via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas for semi-transparent region overlay rendering.",
            "Output visualization Image is CV_8UC3 matching reference image dimensions.",
            "Floating-point CV_32F/CV_64F reference inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: RegionErosionCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth is RegionErosionCore.DepthCv32F or RegionErosionCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionErosionCore.AllDepths,
            RegionErosionCore.RejectedChannels,
            "Two-channel reference images are outside the supported RegionErosion visualization contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionErosionCore.RejectedDepths,
            RegionErosionCore.AdmittedChannels,
            "CV_8S and CV_32S depths are not supported by the RegionErosion reference visualization contract.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            RegionErosionCore.AdmittedDepths,
            RegionErosionCore.AdmittedChannels,
            [RegionErosionCore.DepthCv8U],
            "Exact support for optional reference Image with CV_8U/CV_16U/CV_16S/CV_32F/CV_64F and 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Converted to CV_8UC3 solely for visualization overlay; input image does not participate in RLE erosion calculation.",
            "Output visualization Image is CV_8UC3.",
            "Non-finite values in CV_32F/CV_64F reference images are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
