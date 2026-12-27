using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum RegionOpeningKernelShape
{
    Rectangle = 0,
    Ellipse = 1,
    Cross = 2
}

public readonly record struct RegionOpeningParameters(
    RegionOpeningKernelShape KernelShape,
    int KernelWidth,
    int KernelHeight)
{
    public string KernelShapeName => KernelShape switch
    {
        RegionOpeningKernelShape.Ellipse => "Ellipse",
        RegionOpeningKernelShape.Cross => "Cross",
        _ => "Rectangle"
    };
}

public readonly record struct RegionOpeningRowSpan(int Dy, int DxMin, int DxMax);

public readonly record struct RegionOpeningCanvasPlan(
    int Width,
    int Height,
    long OffsetX,
    long OffsetY,
    bool IsClipped);

public static class RegionOpeningCore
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
        out RegionOpeningParameters parameters,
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

        parameters = new RegionOpeningParameters(shape, width, height);
        error = string.Empty;
        return true;
    }

    public static bool TryParseKernelShape(string? raw, out RegionOpeningKernelShape shape)
    {
        if (string.IsNullOrEmpty(raw))
        {
            shape = RegionOpeningKernelShape.Rectangle;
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
                shape = RegionOpeningKernelShape.Rectangle;
                return true;
            case "ellipse":
                shape = RegionOpeningKernelShape.Ellipse;
                return true;
            case "cross":
                shape = RegionOpeningKernelShape.Cross;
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

    public static RegionOpeningRowSpan[] BuildKernelRowSpans(
        RegionOpeningKernelShape shape,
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

        var spans = new List<RegionOpeningRowSpan>(height);
        for (int i = 0; i < height; i++)
        {
            int j1 = 0;
            int j2 = 0;

            if (shape == RegionOpeningKernelShape.Rectangle ||
                (shape == RegionOpeningKernelShape.Cross && i == r))
            {
                j1 = 0;
                j2 = width;
            }
            else if (shape == RegionOpeningKernelShape.Cross)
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
                spans.Add(new RegionOpeningRowSpan(
                    Dy: i - anchorY,
                    DxMin: j1 - anchorX,
                    DxMax: (j2 - 1) - anchorX));
            }
        }

        return spans.ToArray();
    }

    public static bool TryOpenRegion(
        Region region,
        RegionOpeningParameters parameters,
        out Region opened,
        out string error)
    {
        opened = new Region();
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

        if (!TryValidateAndGroupRunsByRow(region, out var rowsByY, out error))
        {
            return false;
        }

        var spans = BuildKernelRowSpans(parameters.KernelShape, parameters.KernelWidth, parameters.KernelHeight);
        if (spans.Length == 0)
        {
            opened = region.MergeAdjacentRuns();
            return true;
        }

        if (!TryErodeRows(rowsByY, spans, out var erodedRuns, out error))
        {
            return false;
        }

        if (erodedRuns.Count == 0)
        {
            opened = new Region();
            return true;
        }

        if (!TryDilateRuns(erodedRuns, spans, out opened, out error))
        {
            return false;
        }

        return true;
    }

    public static RegionOpeningCanvasPlan CreatePreviewCanvasPlan(Region original)
    {
        if (original is null || original.IsEmpty)
        {
            return new RegionOpeningCanvasPlan(
                MinPreviewCanvasWidth,
                MinPreviewCanvasHeight,
                0,
                0,
                false);
        }

        var bbox = original.BoundingBox;
        long desiredWidth = Math.Max((long)MinPreviewCanvasWidth, (long)bbox.Width + PreviewPaddingPx * 2L);
        long desiredHeight = Math.Max((long)MinPreviewCanvasHeight, (long)bbox.Height + PreviewPaddingPx * 2L);

        int width = (int)Math.Min(desiredWidth, MaxPreviewCanvasWidth);
        int height = (int)Math.Min(desiredHeight, MaxPreviewCanvasHeight);
        bool isClipped = desiredWidth > MaxPreviewCanvasWidth || desiredHeight > MaxPreviewCanvasHeight;

        long offsetX = (long)PreviewPaddingPx - bbox.X;
        long offsetY = (long)PreviewPaddingPx - bbox.Y;

        return new RegionOpeningCanvasPlan(width, height, offsetX, offsetY, isClipped);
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
            if (list.Count <= 1)
            {
                continue;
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

        return true;
    }

    private static bool TryErodeRows(
        SortedDictionary<int, List<LongInterval>> rowsByY,
        RegionOpeningRowSpan[] spans,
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
                    error = $"Eroded run coordinate overflows Int32 at Y={candidateY}: [{interval.StartX}, {interval.EndX}].";
                    return false;
                }

                erodedRuns.Add(new RunLength(candidateY, (int)interval.StartX, (int)interval.EndX));
            }
        }

        return true;
    }

    private static void ProjectShrunkIntervals(
        List<LongInterval> sourceIntervals,
        RegionOpeningRowSpan span,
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
        RegionOpeningRowSpan span,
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

    private static bool TryDilateRuns(
        List<RunLength> erodedRuns,
        RegionOpeningRowSpan[] spans,
        out Region opened,
        out string error)
    {
        opened = new Region();
        error = string.Empty;

        const long maxCandidateIntervals = 20_000_000L;
        long candidateCount = 0;
        var expandedByY = new SortedDictionary<int, List<LongInterval>>();
        for (int i = 0; i < erodedRuns.Count; i++)
        {
            var run = erodedRuns[i];
            for (int s = 0; s < spans.Length; s++)
            {
                if (++candidateCount > maxCandidateIntervals)
                {
                    error = $"Intermediate dilated interval count exceeds safety budget ({maxCandidateIntervals}).";
                    return false;
                }

                var span = spans[s];
                long targetYLong = (long)run.Y + span.Dy;
                long startLong = (long)run.StartX + span.DxMin;
                long endLong = (long)run.EndX + span.DxMax;

                if (targetYLong < int.MinValue || targetYLong > int.MaxValue ||
                    startLong < int.MinValue || endLong > int.MaxValue)
                {
                    error = $"Dilated run coordinate overflows Int32 from Y={run.Y} [{run.StartX}, {run.EndX}].";
                    return false;
                }

                int targetY = (int)targetYLong;
                if (!expandedByY.TryGetValue(targetY, out var list))
                {
                    list = [];
                    expandedByY[targetY] = list;
                }

                list.Add(new LongInterval(startLong, endLong));
            }
        }

        var mergedRuns = new List<RunLength>();
        long totalArea = 0;

        foreach (var (y, list) in expandedByY)
        {
            if (list.Count == 0)
            {
                continue;
            }

            list.Sort(static (a, b) =>
            {
                int cmp = a.StartX.CompareTo(b.StartX);
                return cmp != 0 ? cmp : a.EndX.CompareTo(b.EndX);
            });

            var current = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                var next = list[i];
                if (next.StartX <= current.EndX + 1L)
                {
                    if (next.EndX > current.EndX)
                    {
                        current = new LongInterval(current.StartX, next.EndX);
                    }
                }
                else
                {
                    totalArea += current.EndX - current.StartX + 1L;
                    if (totalArea > MaxOutputPixels)
                    {
                        error = $"Opened region area exceeds the maximum allowed pixel budget ({MaxOutputPixels}).";
                        return false;
                    }

                    mergedRuns.Add(new RunLength(y, (int)current.StartX, (int)current.EndX));
                    current = next;
                }
            }

            totalArea += current.EndX - current.StartX + 1L;
            if (totalArea > MaxOutputPixels)
            {
                error = $"Opened region area exceeds the maximum allowed pixel budget ({MaxOutputPixels}).";
                return false;
            }

            mergedRuns.Add(new RunLength(y, (int)current.StartX, (int)current.EndX));
        }

        opened = new Region(mergedRuns);
        return true;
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
        out RegionOpeningKernelShape shape,
        out string error)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => p.Name.Equals("KernelShape", StringComparison.OrdinalIgnoreCase));
        if (parameter is null)
        {
            shape = RegionOpeningKernelShape.Rectangle;
            error = string.Empty;
            return true;
        }

        var raw = parameter.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            shape = RegionOpeningKernelShape.Rectangle;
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

public sealed class RegionOpeningImageContractProvider : IOperatorImageContractProvider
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
            RegionOpeningCore.AdmittedDepths,
            RegionOpeningCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as an optional visualization background canvas and converted to CV_8UC3 via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Optional reference image is used solely for BGR8 visualization overlay; it never participates in region opening computation.",
            "Output Image is a CV_8UC3 visualization canvas with the opened RLE region overlaid in semi-transparent green.",
            "Native depth domain admitted; floating-point 32F/64F reference images reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: RegionOpeningCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth is RegionOpeningCore.DepthCv32F or RegionOpeningCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            [.. RegionOpeningCore.AdmittedDepths, .. RegionOpeningCore.RejectedDepths],
            RegionOpeningCore.RejectedChannels,
            "Two-channel images are outside the supported RegionOpening optional reference image contract (supported: 1, 3, 4 channels).",
            RegionOpeningCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionOpeningCore.RejectedDepths,
            RegionOpeningCore.AdmittedChannels,
            "CV_8S and CV_32S depths are not supported for the RegionOpening optional reference image.",
            RegionOpeningCore.FailureCodeDepthUnsupported,
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            RegionOpeningCore.AdmittedDepths,
            RegionOpeningCore.AdmittedChannels,
            [RegionOpeningCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Optional reference image converted to CV_8UC3 for visualization only; does not affect the opened Region output.",
            "Output Image is CV_8UC3 with viewport-clipped RLE overlay; output Region is computed purely in managed RLE space.",
            "Non-finite values in CV_32F/CV_64F optional reference images are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            RegionOpeningCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
