using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum RegionComplementDimensionSource
{
    Explicit = 0,
    ReferenceImage = 1,
    BoundingBoxFallback = 2,
    DefaultFallback = 3
}

public readonly record struct RegionComplementDomainPlan(
    int Width,
    int Height,
    long TotalArea,
    RegionComplementDimensionSource WidthSource,
    RegionComplementDimensionSource HeightSource);

public readonly record struct RegionComplementCanvasPlan(
    int Width,
    int Height,
    bool IsScaled);

public readonly record struct RegionComplementResult(
    Region Complement,
    long ComplementArea,
    long InputArea,
    long ClippedInputArea,
    long TotalArea,
    double FillRatio,
    int Width,
    int Height);

public static class RegionComplementCore
{
    public const string RegionInputPort = "Region";
    public const string ImageWidthInputPort = "ImageWidth";
    public const string ImageHeightInputPort = "ImageHeight";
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

    public const int MinImageDimension = 1;
    public const int MaxImageDimension = 32768;
    public const int DefaultFallbackDimension = 100;
    public const int BoundingBoxPaddingPx = 10;

    public const int MaxPreviewCanvasWidth = 4096;
    public const int MaxPreviewCanvasHeight = 4096;

    public const int MaxInputRuns = 2_000_000;

    public static readonly string[] AllowedInputPorts =
    [
        RegionInputPort,
        ImageWidthInputPort,
        ImageHeightInputPort,
        ImageInputPort
    ];

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryValidateParameters(Operator? @operator, out string error) =>
        TryResolveParameters(@operator, out _, out _, out error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out int? imageWidthParam,
        out int? imageHeightParam,
        out string error)
    {
        imageWidthParam = null;
        imageHeightParam = null;

        if (@operator is null)
        {
            error = "Operator instance is required.";
            return false;
        }

        if (@operator.Parameters is null || @operator.Parameters.Count == 0)
        {
            error = string.Empty;
            return true;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null)
            {
                error = "Operator parameter entry cannot be null.";
                return false;
            }

            var name = parameter.Name?.Trim() ?? string.Empty;
            if (!seen.Add(name))
            {
                error = $"Duplicate parameter '{parameter.Name}' is not allowed.";
                return false;
            }

            if (name.Equals(ImageWidthInputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseOptionalNonNegativeDimension(ImageWidthInputPort, parameter.Value, out imageWidthParam, out error))
                {
                    return false;
                }
                continue;
            }

            if (name.Equals(ImageHeightInputPort, StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseOptionalNonNegativeDimension(ImageHeightInputPort, parameter.Value, out imageHeightParam, out error))
                {
                    return false;
                }
                continue;
            }

            error = $"Unknown parameter '{parameter.Name}' is not supported by RegionComplement.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryParseOptionalNonNegativeDimension(
        string name,
        object? raw,
        out int? value,
        out string error)
    {
        value = null;
        error = string.Empty;
        if (IsNullValue(raw))
        {
            return true;
        }

        if (raw is int i && i == 0)
        {
            return true;
        }
        if (raw is long l && l == 0)
        {
            return true;
        }
        if (raw is double d && double.IsFinite(d) && d == 0.0)
        {
            return true;
        }
        if (raw is string s && s.Trim() == "0")
        {
            return true;
        }
        if (raw is JsonElement je &&
            ((je.ValueKind == JsonValueKind.Number && je.TryGetInt64(out var jl) && jl == 0) ||
             (je.ValueKind == JsonValueKind.String && je.GetString()?.Trim() == "0")))
        {
            return true;
        }

        if (!TryParseStrictPositiveDimension(name, raw!, out var parsed, out error))
        {
            return false;
        }

        value = parsed;
        return true;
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

        if (!TryNormalizeSingleInputPort(inputs, RegionInputPort, out _, out _, out error) ||
            !TryNormalizeSingleInputPort(inputs, ImageWidthInputPort, out _, out _, out error) ||
            !TryNormalizeSingleInputPort(inputs, ImageHeightInputPort, out _, out _, out error) ||
            !TryNormalizeSingleInputPort(inputs, ImageInputPort, out var hasImageEntry, out var imageValue, out error))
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

    public static bool TryParseStrictPositiveDimension(
        string portName,
        object raw,
        out int value,
        out string error)
    {
        value = 0;
        error = string.Empty;

        long parsedLong;
        switch (raw)
        {
            case bool:
                error = $"{portName} must be a positive integer in [{MinImageDimension}, {MaxImageDimension}], not a boolean.";
                return false;
            case int i:
                parsedLong = i;
                break;
            case long l:
                parsedLong = l;
                break;
            case short s:
                parsedLong = s;
                break;
            case sbyte sb:
                parsedLong = sb;
                break;
            case byte b:
                parsedLong = b;
                break;
            case ushort us:
                parsedLong = us;
                break;
            case uint ui:
                parsedLong = ui;
                break;
            case ulong ul:
                if (ul > MaxImageDimension)
                {
                    error = $"{portName} must be in [{MinImageDimension}, {MaxImageDimension}] (got {ul}).";
                    return false;
                }
                parsedLong = (long)ul;
                break;
            case double d:
                if (!double.IsFinite(d) || Math.Truncate(d) != d)
                {
                    error = $"{portName} must be a finite integer value (got '{d}').";
                    return false;
                }
                if (d < MinImageDimension || d > MaxImageDimension)
                {
                    error = $"{portName} must be in [{MinImageDimension}, {MaxImageDimension}] (got '{d}').";
                    return false;
                }
                parsedLong = (long)d;
                break;
            case float f:
                if (!float.IsFinite(f) || MathF.Truncate(f) != f)
                {
                    error = $"{portName} must be a finite integer value (got '{f}').";
                    return false;
                }
                if (f < MinImageDimension || f > MaxImageDimension)
                {
                    error = $"{portName} must be in [{MinImageDimension}, {MaxImageDimension}] (got '{f}').";
                    return false;
                }
                parsedLong = (long)f;
                break;
            case decimal m:
                if (decimal.Truncate(m) != m)
                {
                    error = $"{portName} must be an exact integer value (got '{m}').";
                    return false;
                }
                if (m < MinImageDimension || m > MaxImageDimension)
                {
                    error = $"{portName} must be in [{MinImageDimension}, {MaxImageDimension}] (got '{m}').";
                    return false;
                }
                parsedLong = (long)m;
                break;
            case string str:
                if (!TryParseStrictInvariantInt64(str, out parsedLong))
                {
                    error = $"{portName} must be a strict positive integer string without separators (got '{str}').";
                    return false;
                }
                break;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number)
                {
                    if (!je.TryGetInt64(out parsedLong))
                    {
                        error = $"{portName} JSON number must be an exact integer in [{MinImageDimension}, {MaxImageDimension}] (got '{je.GetRawText()}').";
                        return false;
                    }
                    break;
                }
                if (je.ValueKind == JsonValueKind.String)
                {
                    var text = je.GetString();
                    if (text is null || !TryParseStrictInvariantInt64(text, out parsedLong))
                    {
                        error = $"{portName} JSON string must be a strict positive integer without separators (got '{text}').";
                        return false;
                    }
                    break;
                }
                error = $"{portName} must be a positive integer (got JSON {je.ValueKind}).";
                return false;
            default:
                error = $"{portName} must be a positive integer (got {raw.GetType().Name}: '{raw}').";
                return false;
        }

        if (parsedLong < MinImageDimension || parsedLong > MaxImageDimension)
        {
            error = $"{portName} must be in [{MinImageDimension}, {MaxImageDimension}] (got {parsedLong}).";
            return false;
        }

        value = (int)parsedLong;
        return true;
    }

    public static bool TryResolveDomainPlan(
        Region region,
        Dictionary<string, object>? inputs,
        int? referenceWidth,
        int? referenceHeight,
        out RegionComplementDomainPlan plan,
        out string error) =>
        TryResolveDomainPlan(region, inputs, null, null, referenceWidth, referenceHeight, out plan, out error);

    public static bool TryResolveDomainPlan(
        Region region,
        Dictionary<string, object>? inputs,
        int? paramWidth,
        int? paramHeight,
        int? referenceWidth,
        int? referenceHeight,
        out RegionComplementDomainPlan plan,
        out string error)
    {
        plan = default;
        error = string.Empty;

        if (region is null)
        {
            error = "Region required.";
            return false;
        }

        int? explicitWidth = null;
        int? explicitHeight = null;

        if (inputs is not null)
        {
            if (inputs.TryGetValue(ImageWidthInputPort, out var rawWidth) && !IsNullValue(rawWidth))
            {
                if (!TryParseStrictPositiveDimension(ImageWidthInputPort, rawWidth, out var parsedWidth, out error))
                {
                    return false;
                }
                explicitWidth = parsedWidth;
            }

            if (inputs.TryGetValue(ImageHeightInputPort, out var rawHeight) && !IsNullValue(rawHeight))
            {
                if (!TryParseStrictPositiveDimension(ImageHeightInputPort, rawHeight, out var parsedHeight, out error))
                {
                    return false;
                }
                explicitHeight = parsedHeight;
            }
        }

        // 参数优先级低于显式输入端口、高于参考图与外接框回退
        explicitWidth ??= paramWidth;
        explicitHeight ??= paramHeight;

        bool hasValidRuns = TryComputeSafeValidBounds(region, out var maxValidX, out var maxValidY);

        int width;
        RegionComplementDimensionSource widthSource;
        if (explicitWidth.HasValue)
        {
            width = explicitWidth.Value;
            widthSource = RegionComplementDimensionSource.Explicit;
        }
        else if (referenceWidth.HasValue && referenceWidth.Value > 0)
        {
            if (referenceWidth.Value > MaxImageDimension)
            {
                error = $"Reference image width {referenceWidth.Value} exceeds the maximum allowed limit ({MaxImageDimension}).";
                return false;
            }
            width = referenceWidth.Value;
            widthSource = RegionComplementDimensionSource.ReferenceImage;
        }
        else if (hasValidRuns)
        {
            long computedRight = maxValidX + 1L + BoundingBoxPaddingPx;
            if (computedRight > MaxImageDimension)
            {
                error = $"Derived fallback width {computedRight} exceeds the maximum allowed limit ({MaxImageDimension}). Specify an explicit ImageWidth.";
                return false;
            }
            if (computedRight <= 0L)
            {
                width = DefaultFallbackDimension;
                widthSource = RegionComplementDimensionSource.DefaultFallback;
            }
            else
            {
                width = (int)computedRight;
                widthSource = RegionComplementDimensionSource.BoundingBoxFallback;
            }
        }
        else
        {
            width = DefaultFallbackDimension;
            widthSource = RegionComplementDimensionSource.DefaultFallback;
        }

        int height;
        RegionComplementDimensionSource heightSource;
        if (explicitHeight.HasValue)
        {
            height = explicitHeight.Value;
            heightSource = RegionComplementDimensionSource.Explicit;
        }
        else if (referenceHeight.HasValue && referenceHeight.Value > 0)
        {
            if (referenceHeight.Value > MaxImageDimension)
            {
                error = $"Reference image height {referenceHeight.Value} exceeds the maximum allowed limit ({MaxImageDimension}).";
                return false;
            }
            height = referenceHeight.Value;
            heightSource = RegionComplementDimensionSource.ReferenceImage;
        }
        else if (hasValidRuns)
        {
            long computedBottom = maxValidY + 1L + BoundingBoxPaddingPx;
            if (computedBottom > MaxImageDimension)
            {
                error = $"Derived fallback height {computedBottom} exceeds the maximum allowed limit ({MaxImageDimension}). Specify an explicit ImageHeight.";
                return false;
            }
            if (computedBottom <= 0L)
            {
                height = DefaultFallbackDimension;
                heightSource = RegionComplementDimensionSource.DefaultFallback;
            }
            else
            {
                height = (int)computedBottom;
                heightSource = RegionComplementDimensionSource.BoundingBoxFallback;
            }
        }
        else
        {
            height = DefaultFallbackDimension;
            heightSource = RegionComplementDimensionSource.DefaultFallback;
        }

        long totalArea = (long)width * height;
        plan = new RegionComplementDomainPlan(width, height, totalArea, widthSource, heightSource);
        return true;
    }

    private static bool TryComputeSafeValidBounds(Region region, out long maxX, out long maxY)
    {
        maxX = long.MinValue;
        maxY = long.MinValue;
        bool found = false;
        var runs = region.RunLengths;
        for (int i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            if (run.EndX < run.StartX)
            {
                continue;
            }

            found = true;
            if (run.EndX > maxX) maxX = run.EndX;
            if (run.Y > maxY) maxY = run.Y;
        }

        return found;
    }

    public static bool TryComputeComplement(
        Region region,
        int width,
        int height,
        out RegionComplementResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (region is null)
        {
            error = "Region required.";
            return false;
        }

        if (width < MinImageDimension || width > MaxImageDimension)
        {
            error = $"{ImageWidthInputPort} must be in [{MinImageDimension}, {MaxImageDimension}] (got {width}).";
            return false;
        }

        if (height < MinImageDimension || height > MaxImageDimension)
        {
            error = $"{ImageHeightInputPort} must be in [{MinImageDimension}, {MaxImageDimension}] (got {height}).";
            return false;
        }

        var rawRuns = region.RunLengths;
        if (rawRuns.Count > MaxInputRuns)
        {
            error = $"Input region run count {rawRuns.Count} exceeds the maximum allowed limit ({MaxInputRuns}).";
            return false;
        }

        long totalArea = (long)width * height;
        var allRunsByRow = new Dictionary<int, List<RegionComplementInterval>>();
        var runsByRow = new Dictionary<int, List<RegionComplementInterval>>();
        for (int i = 0; i < rawRuns.Count; i++)
        {
            var run = rawRuns[i];
            if (run.EndX < run.StartX)
            {
                continue;
            }

            if (!allRunsByRow.TryGetValue(run.Y, out var allRowRuns))
            {
                allRowRuns = [];
                allRunsByRow[run.Y] = allRowRuns;
            }
            allRowRuns.Add(new RegionComplementInterval(run.StartX, run.EndX));

            if (run.Y < 0 || run.Y >= height)
            {
                continue;
            }

            long startX = Math.Max(0L, run.StartX);
            long endX = Math.Min((long)width - 1L, run.EndX);
            if (startX > endX)
            {
                continue;
            }

            if (!runsByRow.TryGetValue(run.Y, out var rowRuns))
            {
                rowRuns = [];
                runsByRow[run.Y] = rowRuns;
            }

            rowRuns.Add(new RegionComplementInterval(startX, endX));
        }

        long inputArea = 0;
        foreach (var (_, allRowRuns) in allRunsByRow)
        {
            MergeRowIntervalsInPlace(allRowRuns);
            for (int i = 0; i < allRowRuns.Count; i++)
            {
                inputArea += allRowRuns[i].EndX - allRowRuns[i].StartX + 1L;
            }
        }

        var compRuns = new List<RunLength>();
        long clippedInputArea = 0;
        long complementArea = 0;

        for (int y = 0; y < height; y++)
        {
            if (!runsByRow.TryGetValue(y, out var rowRuns) || rowRuns.Count == 0)
            {
                compRuns.Add(new RunLength(y, 0, width - 1));
                complementArea += width;
                continue;
            }

            MergeRowIntervalsInPlace(rowRuns);

            long currentPos = 0;
            for (int i = 0; i < rowRuns.Count; i++)
            {
                var merged = rowRuns[i];
                clippedInputArea += merged.EndX - merged.StartX + 1L;

                if (merged.StartX > currentPos)
                {
                    int gapStart = (int)currentPos;
                    int gapEnd = (int)(merged.StartX - 1L);
                    compRuns.Add(new RunLength(y, gapStart, gapEnd));
                    complementArea += gapEnd - gapStart + 1L;
                }

                currentPos = merged.EndX + 1L;
            }

            if (currentPos < width)
            {
                int tailStart = (int)currentPos;
                int tailEnd = width - 1;
                compRuns.Add(new RunLength(y, tailStart, tailEnd));
                complementArea += tailEnd - tailStart + 1L;
            }
        }

        var complement = new Region(compRuns);
        double fillRatio = totalArea > 0 ? (double)clippedInputArea / totalArea : 0.0;

        result = new RegionComplementResult(
            complement,
            complementArea,
            inputArea,
            clippedInputArea,
            totalArea,
            fillRatio,
            width,
            height);
        return true;
    }

    public static RegionComplementCanvasPlan CreatePreviewCanvasPlan(int domainWidth, int domainHeight)
    {
        if (domainWidth <= 0 || domainHeight <= 0)
        {
            return new RegionComplementCanvasPlan(DefaultFallbackDimension, DefaultFallbackDimension, false);
        }

        if (domainWidth <= MaxPreviewCanvasWidth && domainHeight <= MaxPreviewCanvasHeight)
        {
            return new RegionComplementCanvasPlan(domainWidth, domainHeight, false);
        }

        double scaleX = (double)MaxPreviewCanvasWidth / domainWidth;
        double scaleY = (double)MaxPreviewCanvasHeight / domainHeight;
        double scale = Math.Min(scaleX, scaleY);

        int previewWidth = Math.Clamp((int)Math.Round(domainWidth * scale), 1, MaxPreviewCanvasWidth);
        int previewHeight = Math.Clamp((int)Math.Round(domainHeight * scale), 1, MaxPreviewCanvasHeight);
        return new RegionComplementCanvasPlan(previewWidth, previewHeight, true);
    }

    public static bool TryClipRunToViewport(
        RunLength run,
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

        if (run.Y < 0 || run.Y >= viewportHeight)
        {
            return false;
        }

        long startX = Math.Max(0L, run.StartX);
        long endX = Math.Min((long)viewportWidth - 1L, run.EndX);
        if (startX > endX)
        {
            return false;
        }

        destY = run.Y;
        destStartX = (int)startX;
        destEndX = (int)endX;
        return true;
    }

    public static object BoxIntOrLong(long value) =>
        value >= int.MinValue && value <= int.MaxValue ? (int)value : value;

    private static void MergeRowIntervalsInPlace(List<RegionComplementInterval> rowRuns)
    {
        if (rowRuns.Count <= 1)
        {
            return;
        }

        rowRuns.Sort(static (a, b) =>
        {
            int cmp = a.StartX.CompareTo(b.StartX);
            return cmp != 0 ? cmp : a.EndX.CompareTo(b.EndX);
        });

        int write = 0;
        var current = rowRuns[0];
        for (int read = 1; read < rowRuns.Count; read++)
        {
            var next = rowRuns[read];
            if (next.StartX <= current.EndX + 1L)
            {
                if (next.EndX > current.EndX)
                {
                    current = new RegionComplementInterval(current.StartX, next.EndX);
                }
            }
            else
            {
                rowRuns[write++] = current;
                current = next;
            }
        }

        rowRuns[write++] = current;
        if (write < rowRuns.Count)
        {
            rowRuns.RemoveRange(write, rowRuns.Count - write);
        }
    }

    private static bool TryParseStrictInvariantInt64(string text, out long value)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            value = 0;
            return false;
        }

        return long.TryParse(
            trimmed,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out value);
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

    private static bool IsNullValue(object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null };

    private readonly record struct RegionComplementInterval(long StartX, long EndX);
}

public sealed class RegionComplementImageContractProvider : IOperatorImageContractProvider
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
            RegionComplementCore.AdmittedDepths,
            RegionComplementCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are accepted as an optional reference image to derive domain width/height and build a CV_8UC3 visualization canvas.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Optional reference image supplies fallback domain dimensions when ImageWidth/ImageHeight are omitted and provides the BGR8 visualization background.",
            "Output Image is a bounded CV_8UC3 visualization canvas with original and complement RLE regions overlaid.",
            "Native depth domain admitted; floating-point 32F/64F reference images reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: RegionComplementCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth is RegionComplementCore.DepthCv32F or RegionComplementCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            [.. RegionComplementCore.AdmittedDepths, .. RegionComplementCore.RejectedDepths],
            RegionComplementCore.RejectedChannels,
            "Two-channel images are outside the supported RegionComplement optional reference image contract (supported: 1, 3, 4 channels).",
            RegionComplementCore.FailureCodeChannelsUnsupported,
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RegionComplementCore.RejectedDepths,
            RegionComplementCore.AdmittedChannels,
            "CV_8S and CV_32S depths are not supported for the RegionComplement optional reference image.",
            RegionComplementCore.FailureCodeDepthUnsupported,
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            RegionComplementCore.AdmittedDepths,
            RegionComplementCore.AdmittedChannels,
            [RegionComplementCore.DepthCv8U],
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Optional reference image supplies fallback width/height and visualization background; never alters explicit domain bounds.",
            "Output Image is a bounded CV_8UC3 canvas with viewport-clipped RLE overlay; output Region is computed purely in managed RLE space.",
            "Non-finite values in CV_32F/CV_64F optional reference images are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            RegionComplementCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
