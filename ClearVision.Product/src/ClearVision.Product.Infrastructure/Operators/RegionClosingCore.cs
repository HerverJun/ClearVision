using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum RegionClosingKernelShape
{
    Rectangle = 0,
    Ellipse = 1,
    Cross = 2
}

public readonly record struct RegionClosingParameters(
    RegionClosingKernelShape KernelShape,
    int KernelWidth,
    int KernelHeight)
{
    public string KernelShapeName => KernelShape switch
    {
        RegionClosingKernelShape.Ellipse => "Ellipse",
        RegionClosingKernelShape.Cross => "Cross",
        _ => "Rectangle"
    };
}

public readonly record struct RegionClosingRowSpan(int Dy, int DxMin, int DxMax);

public readonly record struct RegionClosingCanvasPlan(
    int Width,
    int Height,
    long OffsetX,
    long OffsetY,
    bool IsClipped);

public static class RegionClosingCore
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
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";

    public const int DefaultKernelWidth = 3;
    public const int DefaultKernelHeight = 3;
    public const int MinKernelSize = 1;
    public const int MaxKernelSize = 99;
    public const string DefaultKernelShape = "Rectangle";

    public const int MinPreviewCanvasWidth = 400;
    public const int MinPreviewCanvasHeight = 300;
    public const int MaxPreviewCanvasWidth = 4096;
    public const int MaxPreviewCanvasHeight = 4096;
    public const int PreviewPaddingPx = 20;

    public const int MaxInputRuns = 2_000_000;
    public const long MaxOutputPixels = 200_000_000L;

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out RegionClosingParameters parameters,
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

        if (!TryReadKernelShapeParam(@operator, out var shape, out error))
        {
            return false;
        }

        if (!TryReadKernelDimensionParam(@operator, "KernelWidth", DefaultKernelWidth, out var width, out error) ||
            !TryReadKernelDimensionParam(@operator, "KernelHeight", DefaultKernelHeight, out var height, out error))
        {
            return false;
        }

        parameters = new RegionClosingParameters(shape, width, height);
        error = string.Empty;
        return true;
    }

    public static bool TryParseKernelShape(string? raw, out RegionClosingKernelShape shape)
    {
        if (string.IsNullOrEmpty(raw))
        {
            shape = RegionClosingKernelShape.Rectangle;
            return true;
        }

        var token = raw.Trim();
        var pipeIdx = token.IndexOf('|');
        if (pipeIdx >= 0)
        {
            token = token[..pipeIdx].Trim();
        }

        switch (token.ToLowerInvariant())
        {
            case "rectangle":
                shape = RegionClosingKernelShape.Rectangle;
                return true;
            case "ellipse":
                shape = RegionClosingKernelShape.Ellipse;
                return true;
            case "cross":
                shape = RegionClosingKernelShape.Cross;
                return true;
            default:
                shape = default;
                return false;
        }
    }

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out bool hasImage,
        out string error)
    {
        hasImage = false;
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        if (!TryNormalizeSingleInputPort(inputs, RegionInputPort, out _, out _, out error))
        {
            return false;
        }

        if (!TryNormalizeSingleInputPort(inputs, ImageInputPort, out var hasImageEntry, out var imageValue, out error))
        {
            return false;
        }

        hasImage = hasImageEntry && imageValue is not null;
        return true;
    }

    public static bool IsSupportedImageLayout(string depthName, int channels, out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            error = $"{FailureCodeChannelsUnsupported}: Input '{ImageInputPort}' channel count '{channels}' is not supported. Supported channels: 1, 3, 4.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv16S or DepthCv32F or DepthCv64F))
        {
            error = $"{FailureCodeDepthUnsupported}: Input '{ImageInputPort}' depth '{depthName}' is not supported. Supported depths: {string.Join(", ", AdmittedDepths)}.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static RegionClosingRowSpan[] BuildKernelRowSpans(
        RegionClosingKernelShape shape,
        int width,
        int height)
    {
        if (width <= 0 || height <= 0)
        {
            return [];
        }

        int anchorX = width / 2;
        int anchorY = height / 2;
        int r = height / 2;
        int c = width / 2;
        double invR2 = r > 0 ? 1.0 / ((double)r * r) : 0.0;

        var spans = new List<RegionClosingRowSpan>(height);
        for (int i = 0; i < height; i++)
        {
            int j1 = 0;
            int j2 = 0;

            if (shape == RegionClosingKernelShape.Rectangle ||
                (shape == RegionClosingKernelShape.Cross && i == r))
            {
                j1 = 0;
                j2 = width;
            }
            else if (shape == RegionClosingKernelShape.Cross)
            {
                j1 = c;
                j2 = c + 1;
            }
            else
            {
                int absDy = Math.Abs(i - r);
                if (absDy <= r)
                {
                    double term = ((double)r * r - (double)absDy * absDy) * invR2;
                    int dx = (int)Math.Round(c * Math.Sqrt(Math.Max(0.0, term)), MidpointRounding.ToEven);
                    j1 = Math.Max(c - dx, 0);
                    j2 = Math.Min(c + dx + 1, width);
                }
            }

            if (j2 > j1)
            {
                spans.Add(new RegionClosingRowSpan(
                    Dy: i - anchorY,
                    DxMin: j1 - anchorX,
                    DxMax: (j2 - 1) - anchorX));
            }
        }

        return spans.ToArray();
    }

    public static bool TryCloseRegion(
        Region region,
        RegionClosingParameters parameters,
        out Region closed,
        out string error)
    {
        closed = new Region();
        error = string.Empty;

        if (region is null)
        {
            error = "Input region is required.";
            return false;
        }

        if (region.RunLengths.Count > MaxInputRuns)
        {
            error = $"Input region run count {region.RunLengths.Count} exceeds the maximum allowed limit ({MaxInputRuns}).";
            return false;
        }

        if (parameters.KernelWidth < MinKernelSize || parameters.KernelWidth > MaxKernelSize)
        {
            error = $"KernelWidth must be an integer in [{MinKernelSize}, {MaxKernelSize}] (got {parameters.KernelWidth}).";
            return false;
        }

        if (parameters.KernelHeight < MinKernelSize || parameters.KernelHeight > MaxKernelSize)
        {
            error = $"KernelHeight must be an integer in [{MinKernelSize}, {MaxKernelSize}] (got {parameters.KernelHeight}).";
            return false;
        }

        if (region.IsEmpty)
        {
            return true;
        }

        if (!TryValidateAndGroupRunsByRow(region, out var inputRowsByY, out error))
        {
            return false;
        }

        var spans = BuildKernelRowSpans(parameters.KernelShape, parameters.KernelWidth, parameters.KernelHeight);
        if (spans.Length == 0)
        {
            closed = region.MergeAdjacentRuns();
            return true;
        }

        // Closing = Dilation followed by dual Erosion using the same structuring element spans:
        //   D = { a + b | a in A, b in B }
        //   C = { p | p + B subseteq D }
        // This guarantees extensivity (A subseteq C), monotonicity, and idempotence (C(C(A)) == C(A))
        // for arbitrary odd/even-sized kernels without anchor drift.
        if (!TryDilateRows(inputRowsByY, spans, out var dilatedRowsByY, out error))
        {
            return false;
        }

        if (dilatedRowsByY.Count == 0)
        {
            closed = new Region();
            return true;
        }

        if (!TryErodeRows(dilatedRowsByY, spans, out var closedRuns, out error))
        {
            return false;
        }

        closed = closedRuns.Count == 0 ? new Region() : new Region(closedRuns);
        return true;
    }

    public static RegionClosingCanvasPlan CreatePreviewCanvasPlan(Region original, Region? closed = null)
    {
        if (original is null || original.IsEmpty)
        {
            return new RegionClosingCanvasPlan(
                MinPreviewCanvasWidth,
                MinPreviewCanvasHeight,
                0,
                0,
                false);
        }

        var origBbox = original.BoundingBox;
        long minX = origBbox.X;
        long minY = origBbox.Y;
        long maxX = (long)origBbox.X + origBbox.Width;
        long maxY = (long)origBbox.Y + origBbox.Height;

        if (closed is not null && !closed.IsEmpty)
        {
            var closedBbox = closed.BoundingBox;
            minX = Math.Min(minX, closedBbox.X);
            minY = Math.Min(minY, closedBbox.Y);
            maxX = Math.Max(maxX, (long)closedBbox.X + closedBbox.Width);
            maxY = Math.Max(maxY, (long)closedBbox.Y + closedBbox.Height);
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

        return new RegionClosingCanvasPlan(width, height, offsetX, offsetY, isClipped);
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

    private static bool TryValidateAndGroupRunsByRow(
        Region region,
        out SortedDictionary<int, List<LongInterval>> rowsByY,
        out string error)
    {
        rowsByY = new SortedDictionary<int, List<LongInterval>>();
        error = string.Empty;

        var rawRuns = region.RunLengths;
        for (int i = 0; i < rawRuns.Count; i++)
        {
            var run = rawRuns[i];
            if (run.StartX > run.EndX)
            {
                error = $"Input region contains an invalid run with StartX ({run.StartX}) > EndX ({run.EndX}) at Y={run.Y}.";
                return false;
            }

            if (!rowsByY.TryGetValue(run.Y, out var list))
            {
                list = [];
                rowsByY[run.Y] = list;
            }

            list.Add(new LongInterval(run.StartX, run.EndX));
        }

        foreach (var (_, list) in rowsByY)
        {
            MergeRowIntervalsInPlace(list);
        }

        return true;
    }

    private static bool TryDilateRows(
        SortedDictionary<int, List<LongInterval>> inputRowsByY,
        RegionClosingRowSpan[] spans,
        out SortedDictionary<int, List<LongInterval>> dilatedRowsByY,
        out string error)
    {
        dilatedRowsByY = new SortedDictionary<int, List<LongInterval>>();
        error = string.Empty;

        const long maxCandidateIntervals = 20_000_000L;
        long candidateCount = 0;
        foreach (var (sourceY, intervals) in inputRowsByY)
        {
            for (int i = 0; i < intervals.Count; i++)
            {
                var interval = intervals[i];
                for (int s = 0; s < spans.Length; s++)
                {
                    if (++candidateCount > maxCandidateIntervals)
                    {
                        error = $"Intermediate dilated interval count exceeds safety budget ({maxCandidateIntervals}).";
                        return false;
                    }

                    var span = spans[s];
                    long targetYLong = (long)sourceY + span.Dy;
                    long startLong = interval.StartX + span.DxMin;
                    long endLong = interval.EndX + span.DxMax;

                    if (targetYLong < int.MinValue || targetYLong > int.MaxValue ||
                        startLong < int.MinValue || endLong > int.MaxValue)
                    {
                        error = $"Dilated run coordinate overflows Int32 from Y={sourceY} [{interval.StartX}, {interval.EndX}].";
                        return false;
                    }

                    int targetY = (int)targetYLong;
                    if (!dilatedRowsByY.TryGetValue(targetY, out var list))
                    {
                        list = [];
                        dilatedRowsByY[targetY] = list;
                    }

                    list.Add(new LongInterval(startLong, endLong));
                }
            }
        }

        long totalDilatedPixels = 0;
        foreach (var (_, list) in dilatedRowsByY)
        {
            MergeRowIntervalsInPlace(list);
            for (int i = 0; i < list.Count; i++)
            {
                totalDilatedPixels += list[i].EndX - list[i].StartX + 1L;
                if (totalDilatedPixels > MaxOutputPixels)
                {
                    error = $"Intermediate dilated region area exceeds the maximum allowed pixel budget ({MaxOutputPixels}).";
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryErodeRows(
        SortedDictionary<int, List<LongInterval>> rowsByY,
        RegionClosingRowSpan[] spans,
        out List<RunLength> erodedRuns,
        out string error)
    {
        erodedRuns = [];
        error = string.Empty;

        // Pick the widest span as the anchor row generator to prune candidates aggressively.
        int anchorIndex = 0;
        long widestSpan = (long)spans[0].DxMax - spans[0].DxMin;
        for (int i = 1; i < spans.Length; i++)
        {
            long width = (long)spans[i].DxMax - spans[i].DxMin;
            if (width > widestSpan)
            {
                widestSpan = width;
                anchorIndex = i;
            }
        }

        var anchorSpan = spans[anchorIndex];
        var current = new List<LongInterval>();
        var next = new List<LongInterval>();

        foreach (var (sourceY, anchorIntervals) in rowsByY)
        {
            long candidateYLong = (long)sourceY - anchorSpan.Dy;
            if (candidateYLong < int.MinValue || candidateYLong > int.MaxValue)
            {
                continue;
            }

            int candidateY = (int)candidateYLong;

            current.Clear();
            ProjectShrunkIntervals(anchorIntervals, anchorSpan, current);
            if (current.Count == 0)
            {
                continue;
            }

            bool survived = true;
            for (int i = 0; i < spans.Length; i++)
            {
                if (i == anchorIndex)
                {
                    continue;
                }

                var span = spans[i];
                long targetRowLong = (long)candidateY + span.Dy;
                if (targetRowLong < int.MinValue || targetRowLong > int.MaxValue ||
                    !rowsByY.TryGetValue((int)targetRowLong, out var rowIntervals))
                {
                    survived = false;
                    break;
                }

                next.Clear();
                IntersectWithShrunkRow(current, rowIntervals, span, next);
                if (next.Count == 0)
                {
                    survived = false;
                    break;
                }

                (current, next) = (next, current);
            }

            if (!survived)
            {
                continue;
            }

            for (int i = 0; i < current.Count; i++)
            {
                var interval = current[i];
                if (interval.StartX < int.MinValue || interval.EndX > int.MaxValue)
                {
                    error = $"Closed run coordinate overflows Int32 at Y={candidateY}: [{interval.StartX}, {interval.EndX}].";
                    return false;
                }

                erodedRuns.Add(new RunLength(candidateY, (int)interval.StartX, (int)interval.EndX));
            }
        }

        return true;
    }

    private static void MergeRowIntervalsInPlace(List<LongInterval> list)
    {
        if (list.Count <= 1)
        {
            return;
        }

        list.Sort(static (a, b) =>
        {
            int cmp = a.StartX.CompareTo(b.StartX);
            return cmp != 0 ? cmp : a.EndX.CompareTo(b.EndX);
        });

        int write = 0;
        var current = list[0];
        for (int read = 1; read < list.Count; read++)
        {
            var next = list[read];
            if (next.StartX <= current.EndX + 1L)
            {
                if (next.EndX > current.EndX)
                {
                    current = new LongInterval(current.StartX, next.EndX);
                }
            }
            else
            {
                list[write++] = current;
                current = next;
            }
        }

        list[write++] = current;
        if (write < list.Count)
        {
            list.RemoveRange(write, list.Count - write);
        }
    }

    private static void ProjectShrunkIntervals(
        List<LongInterval> sourceIntervals,
        RegionClosingRowSpan span,
        List<LongInterval> destination)
    {
        for (int i = 0; i < sourceIntervals.Count; i++)
        {
            var interval = sourceIntervals[i];
            long start = interval.StartX - span.DxMin;
            long end = interval.EndX - span.DxMax;
            if (start <= end)
            {
                destination.Add(new LongInterval(start, end));
            }
        }
    }

    private static void IntersectWithShrunkRow(
        List<LongInterval> current,
        List<LongInterval> rowIntervals,
        RegionClosingRowSpan span,
        List<LongInterval> output)
    {
        int i = 0;
        int j = 0;
        while (i < current.Count && j < rowIntervals.Count)
        {
            var cur = current[i];
            var raw = rowIntervals[j];
            long rowStart = raw.StartX - span.DxMin;
            long rowEnd = raw.EndX - span.DxMax;

            if (rowStart > rowEnd)
            {
                j++;
                continue;
            }

            long overlapStart = Math.Max(cur.StartX, rowStart);
            long overlapEnd = Math.Min(cur.EndX, rowEnd);
            if (overlapStart <= overlapEnd)
            {
                output.Add(new LongInterval(overlapStart, overlapEnd));
            }

            if (cur.EndX <= rowEnd)
            {
                i++;
            }
            else
            {
                j++;
            }
        }
    }

    private static bool TryNormalizeSingleInputPort(
        Dictionary<string, object> inputs,
        string canonicalName,
        out bool hasEntry,
        out object? value,
        out string error)
    {
        hasEntry = false;
        value = null;
        error = string.Empty;

        string? matchedKey = null;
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

        if (matchedKey is null)
        {
            return true;
        }

        hasEntry = true;
        value = inputs[matchedKey];
        if (!matchedKey.Equals(canonicalName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalName] = value;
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

    private static bool TryReadKernelShapeParam(
        Operator @operator,
        out RegionClosingKernelShape shape,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("KernelShape", StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            shape = RegionClosingKernelShape.Rectangle;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            shape = RegionClosingKernelShape.Rectangle;
            error = string.Empty;
            return true;
        }

        string? text;
        if (raw is string s)
        {
            text = s;
        }
        else if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            text = je.GetString();
        }
        else
        {
            shape = default;
            error = $"KernelShape must be a string value (Rectangle, Ellipse, or Cross), got {raw.GetType().Name}.";
            return false;
        }

        if (!TryParseKernelShape(text, out shape))
        {
            error = $"KernelShape must be one of: Rectangle, Ellipse, Cross (got '{text}').";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadKernelDimensionParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        if (!TryReadStrictIntParam(@operator, paramName, defaultValue, out value, out error))
        {
            return false;
        }

        if (value < MinKernelSize || value > MaxKernelSize)
        {
            error = $"{paramName} must be an integer in [{MinKernelSize}, {MaxKernelSize}] (got {value}).";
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

    private readonly record struct LongInterval(long StartX, long EndX);
}

public sealed class RegionClosingImageContractProvider : IOperatorImageContractProvider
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
            RegionClosingCore.AdmittedDepths,
            RegionClosingCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as an optional visualization background canvas and converted to CV_8UC3 via depth-safe luminance scaling.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Optional reference image is used solely for BGR8 visualization overlay; it never participates in region closing computation.",
            "Output Image is a CV_8UC3 visualization canvas with the closed RLE region overlaid in semi-transparent green.",
            "Native depth domain admitted; floating-point 32F/64F reference images reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: RegionClosingCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth is RegionClosingCore.DepthCv32F or RegionClosingCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            [.. RegionClosingCore.AdmittedDepths, .. RegionClosingCore.RejectedDepths],
            RegionClosingCore.RejectedChannels,
            "Two-channel images are outside the supported RegionClosing optional reference image contract (supported: 1, 3, 4 channels).",
            RegionClosingCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionClosingCore.RejectedDepths,
            RegionClosingCore.AdmittedChannels,
            "CV_8S and CV_32S depths are not supported for the RegionClosing optional reference image.",
            RegionClosingCore.FailureCodeDepthUnsupported,
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            RegionClosingCore.AdmittedDepths,
            RegionClosingCore.AdmittedChannels,
            [RegionClosingCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Optional reference image converted to CV_8UC3 for visualization only; does not affect the closed Region output.",
            "Output Image is CV_8UC3 with viewport-clipped RLE overlay; output Region is computed purely in managed RLE space.",
            "Non-finite values in CV_32F/CV_64F optional reference images are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            RegionClosingCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
