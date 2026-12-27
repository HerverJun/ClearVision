// ImageComposeCore.cs
// 图像组合算子纯托管参数严格解析、四端口原位规范化、排版/合并画布规划与 28 变体精确图像契约（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public enum ImageComposeMode
{
    Horizontal = 0,
    Vertical = 1,
    Grid = 2,
    ChannelMerge = 3
}

public readonly record struct ImageComposeColorRgb(byte R, byte G, byte B, byte A = 255);

public readonly record struct ImageComposeParameters(
    ImageComposeMode Mode,
    int Padding,
    ImageComposeColorRgb BackgroundColor);

public readonly record struct ImageComposeImageSpec(
    int Width,
    int Height,
    string DepthName,
    int Channels);

public readonly record struct ImageComposeCellPlacement(
    int SourceIndex,
    int X,
    int Y,
    int Width,
    int Height);

public readonly record struct ImageComposeLayoutPlan(
    ImageComposeMode Mode,
    int OutputWidth,
    int OutputHeight,
    long TotalPixels,
    int Columns,
    int Rows,
    string OutputDepthName,
    int OutputChannels,
    IReadOnlyList<ImageComposeCellPlacement> Placements);

public static class ImageComposeCore
{
    public const string Image1Port = "Image1";
    public const string Image2Port = "Image2";
    public const string Image3Port = "Image3";
    public const string Image4Port = "Image4";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string PaddingRuleReasonCode = "IMAGE_COMPOSE_PADDING_IGNORED_IN_CHANNEL_MERGE";
    public const string BackgroundColorRuleReasonCode = "IMAGE_COMPOSE_BACKGROUND_COLOR_IGNORED_IN_CHANNEL_MERGE";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const int MinPaddingPx = 0;
    public const int MaxPaddingPx = 1000;
    public const int MaxCanvasDimension = 32_768;
    public const long MaxCanvasPixels = 100_000_000L;

    public const string DefaultMode = "Horizontal";
    public const int DefaultPadding = 0;
    public const string DefaultBackgroundColor = "#000000";

    public static readonly ImageComposeColorRgb DefaultColorRgb = new(0, 0, 0, 255);
    public static readonly string[] AllInputPorts = [Image1Port, Image2Port, Image3Port, Image4Port];
    public static readonly string[] AllStandardDepths = [DepthCv8U, DepthCv8S, DepthCv16U, DepthCv16S, DepthCv32S, DepthCv32F, DepthCv64F];
    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv32F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv16S, DepthCv32S, DepthCv64F];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out ImageComposeParameters parameters,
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

        if (!TryReadStrictStringParam(@operator, "Mode", DefaultMode, out var rawMode, out error))
        {
            return false;
        }

        if (!TryParseMode(rawMode, out var mode))
        {
            error = $"Mode must be one of Horizontal, Vertical, Grid, or ChannelMerge (got '{rawMode}').";
            return false;
        }

        // Physical isolation: when Mode == ChannelMerge, completely skip parsing and validating Padding and BackgroundColor.
        if (mode == ImageComposeMode.ChannelMerge)
        {
            parameters = new ImageComposeParameters(mode, DefaultPadding, DefaultColorRgb);
            error = string.Empty;
            return true;
        }

        if (!TryReadStrictIntParam(@operator, "Padding", DefaultPadding, out var padding, out error))
        {
            return false;
        }

        if (padding < MinPaddingPx || padding > MaxPaddingPx)
        {
            error = $"Padding must be an integer in [{MinPaddingPx}, {MaxPaddingPx}] (got {padding}).";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "BackgroundColor", DefaultBackgroundColor, out var rawBgColor, out error))
        {
            return false;
        }

        if (!TryParseHexColor(rawBgColor, out var bgColor, out error))
        {
            return false;
        }

        parameters = new ImageComposeParameters(mode, padding, bgColor);
        error = string.Empty;
        return true;
    }

    public static bool TryParseMode(string? raw, out ImageComposeMode mode)
    {
        if (!TryExtractOptionToken(raw, out var token))
        {
            mode = default;
            return false;
        }

        switch (token.ToLowerInvariant())
        {
            case "horizontal":
                mode = ImageComposeMode.Horizontal;
                return true;
            case "vertical":
                mode = ImageComposeMode.Vertical;
                return true;
            case "grid":
                mode = ImageComposeMode.Grid;
                return true;
            case "channelmerge":
                mode = ImageComposeMode.ChannelMerge;
                return true;
            default:
                mode = default;
                return false;
        }
    }

    private static bool TryExtractOptionToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx < 0)
        {
            token = trimmed;
            return true;
        }

        if (pipeIdx == 0 || trimmed.IndexOf('|', pipeIdx + 1) >= 0)
        {
            return false;
        }

        var candidate = trimmed[..pipeIdx].Trim();
        var label = trimmed[(pipeIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(label))
        {
            return false;
        }

        token = candidate;
        return true;
    }

    public static bool TryParseHexColor(string? raw, out ImageComposeColorRgb color, out string error)
    {
        if (raw is null)
        {
            color = DefaultColorRgb;
            error = string.Empty;
            return true;
        }

        var text = raw.Trim();
        if (text.Length == 0)
        {
            color = DefaultColorRgb;
            error = string.Empty;
            return true;
        }

        if (text[0] != '#')
        {
            color = default;
            error = $"BackgroundColor must start with '#' and use #RRGGBB or #RRGGBBAA format (got '{raw}').";
            return false;
        }

        var hex = text[1..];
        if (hex.Length is not (6 or 8))
        {
            color = default;
            error = $"BackgroundColor must be #RRGGBB (6 hex digits) or #RRGGBBAA (8 hex digits) (got '{raw}').";
            return false;
        }

        for (var i = 0; i < hex.Length; i++)
        {
            if (!Uri.IsHexDigit(hex[i]))
            {
                color = default;
                error = $"BackgroundColor contains non-hex character '{hex[i]}' (got '{raw}').";
                return false;
            }
        }

        var r = byte.Parse(hex.AsSpan(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var g = byte.Parse(hex.AsSpan(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var b = byte.Parse(hex.AsSpan(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var a = hex.Length == 8
            ? byte.Parse(hex.AsSpan(6, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : (byte)255;

        color = new ImageComposeColorRgb(r, g, b, a);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        List<(string OldKey, string CanonicalKey, object Value)>? renames = null;

        foreach (var canonicalPort in AllInputPorts)
        {
            string? matchedKey = null;
            foreach (var key in inputs.Keys)
            {
                if (!key.Equals(canonicalPort, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"Ambiguous input image keys detected: '{matchedKey}' and '{key}'. Provide only a single '{canonicalPort}' key.";
                    return false;
                }

                matchedKey = key;
            }

            if (matchedKey is not null && !matchedKey.Equals(canonicalPort, StringComparison.Ordinal))
            {
                renames ??= new List<(string, string, object)>(4);
                renames.Add((matchedKey, canonicalPort, inputs[matchedKey]));
            }
        }

        if (renames is not null)
        {
            foreach (var (oldKey, canonicalKey, value) in renames)
            {
                inputs.Remove(oldKey);
                inputs[canonicalKey] = value;
            }
        }

        return true;
    }

    public static bool TryBuildLayoutPlan(
        ImageComposeParameters parameters,
        IReadOnlyList<ImageComposeImageSpec> images,
        out ImageComposeLayoutPlan plan,
        out string error)
    {
        plan = default;
        if (images is null || images.Count < 2)
        {
            error = "Image1 and Image2 are required.";
            return false;
        }

        for (var i = 0; i < images.Count; i++)
        {
            var spec = images[i];
            if (spec.Width <= 0 || spec.Height <= 0)
            {
                error = $"Input image Image{i + 1} dimensions must be positive (got {spec.Width}x{spec.Height}).";
                return false;
            }
        }

        if (parameters.Mode == ImageComposeMode.ChannelMerge)
        {
            return TryBuildChannelMergePlan(images, out plan, out error);
        }

        return TryBuildSpatialPlan(parameters, images, out plan, out error);
    }

    private static bool TryBuildChannelMergePlan(
        IReadOnlyList<ImageComposeImageSpec> images,
        out ImageComposeLayoutPlan plan,
        out string error)
    {
        plan = default;
        var count = Math.Min(3, images.Count);
        var targetWidth = images[0].Width;
        var targetHeight = images[0].Height;

        if (!TryValidateCanvasBudget(targetWidth, targetHeight, out var totalPixels, out error))
        {
            return false;
        }

        for (var i = 0; i < count; i++)
        {
            var spec = images[i];
            if (spec.Width != targetWidth || spec.Height != targetHeight)
            {
                error = $"ChannelMerge requires all participating input images to have identical dimensions (Image1 is {targetWidth}x{targetHeight}, Image{i + 1} is {spec.Width}x{spec.Height}).";
                return false;
            }

            if (spec.Channels is not (1 or 3 or 4))
            {
                error = $"{FailureCodeChannelsUnsupported}: Image{i + 1} only supports 1, 3, or 4 channels (got {spec.Channels}).";
                return false;
            }

            if (!IsSupportedDepth(spec.DepthName))
            {
                error = $"{FailureCodeDepthUnsupported}: Image{i + 1} depth '{spec.DepthName}' is not supported.";
                return false;
            }
        }

        var firstDepth = images[0].DepthName;
        var hasMixedDepths = false;
        for (var i = 1; i < count; i++)
        {
            if (!string.Equals(images[i].DepthName, firstDepth, StringComparison.Ordinal))
            {
                hasMixedDepths = true;
                break;
            }
        }

        var outputDepth = hasMixedDepths ? DepthCv8U : firstDepth;
        var placements = new ImageComposeCellPlacement[count];
        for (var i = 0; i < count; i++)
        {
            placements[i] = new ImageComposeCellPlacement(i, 0, 0, targetWidth, targetHeight);
        }

        plan = new ImageComposeLayoutPlan(
            ImageComposeMode.ChannelMerge,
            targetWidth,
            targetHeight,
            totalPixels,
            Columns: 1,
            Rows: 1,
            OutputDepthName: outputDepth,
            OutputChannels: 3,
            Placements: placements);
        error = string.Empty;
        return true;
    }

    private static bool TryBuildSpatialPlan(
        ImageComposeParameters parameters,
        IReadOnlyList<ImageComposeImageSpec> images,
        out ImageComposeLayoutPlan plan,
        out string error)
    {
        plan = default;
        var padding = (long)parameters.Padding;
        long canvasWidth;
        long canvasHeight;
        int columns;
        int rows;
        var placements = new ImageComposeCellPlacement[images.Count];

        switch (parameters.Mode)
        {
            case ImageComposeMode.Horizontal:
            {
                long sumWidth = 0;
                long maxHeight = 0;
                for (var i = 0; i < images.Count; i++)
                {
                    sumWidth = checked(sumWidth + images[i].Width);
                    if (images[i].Height > maxHeight)
                    {
                        maxHeight = images[i].Height;
                    }
                }

                canvasWidth = checked(sumWidth + padding * (images.Count - 1));
                canvasHeight = maxHeight;
                columns = images.Count;
                rows = 1;

                if (!TryValidateCanvasBudget(canvasWidth, canvasHeight, out var totalPixels, out error))
                {
                    return false;
                }

                var x = 0;
                for (var i = 0; i < images.Count; i++)
                {
                    placements[i] = new ImageComposeCellPlacement(i, x, 0, images[i].Width, images[i].Height);
                    x += images[i].Width + parameters.Padding;
                }

                plan = new ImageComposeLayoutPlan(
                    parameters.Mode,
                    (int)canvasWidth,
                    (int)canvasHeight,
                    totalPixels,
                    columns,
                    rows,
                    DepthCv8U,
                    3,
                    placements);
                return true;
            }

            case ImageComposeMode.Vertical:
            {
                long maxWidth = 0;
                long sumHeight = 0;
                for (var i = 0; i < images.Count; i++)
                {
                    if (images[i].Width > maxWidth)
                    {
                        maxWidth = images[i].Width;
                    }

                    sumHeight = checked(sumHeight + images[i].Height);
                }

                canvasWidth = maxWidth;
                canvasHeight = checked(sumHeight + padding * (images.Count - 1));
                columns = 1;
                rows = images.Count;

                if (!TryValidateCanvasBudget(canvasWidth, canvasHeight, out var totalPixels, out error))
                {
                    return false;
                }

                var y = 0;
                for (var i = 0; i < images.Count; i++)
                {
                    placements[i] = new ImageComposeCellPlacement(i, 0, y, images[i].Width, images[i].Height);
                    y += images[i].Height + parameters.Padding;
                }

                plan = new ImageComposeLayoutPlan(
                    parameters.Mode,
                    (int)canvasWidth,
                    (int)canvasHeight,
                    totalPixels,
                    columns,
                    rows,
                    DepthCv8U,
                    3,
                    placements);
                return true;
            }

            case ImageComposeMode.Grid:
            {
                columns = 2;
                rows = (images.Count + 1) / 2;
                long cellW = 0;
                long cellH = 0;
                for (var i = 0; i < images.Count; i++)
                {
                    if (images[i].Width > cellW)
                    {
                        cellW = images[i].Width;
                    }

                    if (images[i].Height > cellH)
                    {
                        cellH = images[i].Height;
                    }
                }

                canvasWidth = checked(columns * cellW + padding * (columns - 1));
                canvasHeight = checked(rows * cellH + padding * (rows - 1));

                if (!TryValidateCanvasBudget(canvasWidth, canvasHeight, out var totalPixels, out error))
                {
                    return false;
                }

                var cellWidthInt = (int)cellW;
                var cellHeightInt = (int)cellH;
                for (var i = 0; i < images.Count; i++)
                {
                    var r = i / columns;
                    var c = i % columns;
                    var x = c * (cellWidthInt + parameters.Padding);
                    var y = r * (cellHeightInt + parameters.Padding);
                    placements[i] = new ImageComposeCellPlacement(i, x, y, images[i].Width, images[i].Height);
                }

                plan = new ImageComposeLayoutPlan(
                    parameters.Mode,
                    (int)canvasWidth,
                    (int)canvasHeight,
                    totalPixels,
                    columns,
                    rows,
                    DepthCv8U,
                    3,
                    placements);
                return true;
            }

            default:
                error = $"Unsupported compose mode '{parameters.Mode}'.";
                return false;
        }
    }

    private static bool TryValidateCanvasBudget(long width, long height, out long totalPixels, out string error)
    {
        totalPixels = 0;
        if (width <= 0 || height <= 0)
        {
            error = $"Output canvas dimensions must be positive (got {width}x{height}).";
            return false;
        }

        if (width > MaxCanvasDimension || height > MaxCanvasDimension)
        {
            error = $"Output canvas dimensions {width}x{height} exceed the maximum allowed dimension ({MaxCanvasDimension}px).";
            return false;
        }

        try
        {
            totalPixels = checked(width * height);
        }
        catch (OverflowException)
        {
            error = $"Output canvas pixel count overflows for dimensions {width}x{height}.";
            return false;
        }

        if (totalPixels > MaxCanvasPixels)
        {
            error = $"Output canvas pixel count {totalPixels} exceeds the maximum allowed limit ({MaxCanvasPixels}).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool IsSupportedDepth(string depthName) =>
        depthName is DepthCv8U or DepthCv16U or DepthCv32F;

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

    private static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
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

        if (raw is string s)
        {
            value = s.Trim();
            error = string.Empty;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString()?.Trim() ?? string.Empty;
            error = string.Empty;
            return true;
        }

        value = string.Empty;
        error = $"{paramName} must be a string value (got {raw.GetType().Name}: '{raw}').";
        return false;
    }
}

public sealed class ImageComposeExactImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        _ = operatorType;
        _ = lifecycle;

        const string evidence = "E2_OPERATOR_AND_PACKAGE_TESTS";
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : ImageComposeCore.AllInputPorts;
        var variants = BuildExactVariants(evidence);

        return ports.Select(port => new ImageInputContract(
            port,
            ImageComposeCore.AdmittedDepths,
            ImageComposeCore.AdmittedChannels,
            ImageComposeCore.AdmittedDepths,
            "Exact support for CV_8U/CV_16U/CV_32F with 1, 3, or 4 channels (9 allowed, 19 rejected, 0 unknown).",
            "Spatial layout modes (Horizontal/Vertical/Grid) convert inputs to a CV_8UC3 canvas using linear dynamic-range scaling for non-8-bit sources. ChannelMerge converts each input to single-channel gray preserving native depth when all inputs share the same depth, or normalizing via linear dynamic-range scaling to CV_8U when depths are mixed.",
            "Spatial modes output CV_8UC3 at computed canvas dimensions; ChannelMerge outputs 3 channels preserving shared depth or CV_8UC3 when depths are mixed.",
            "CV_32F inputs reject NaN and Infinity fail-closed before composition or channel merge.",
            variants,
            "RejectNonFiniteFor32F",
            ImageComposeCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static IReadOnlyList<ImageContractVariant> BuildExactVariants(string evidence)
    {
        var variants = new List<ImageContractVariant>(28);

        // 1. Allowed: CV_8U, CV_16U, CV_32F × C1, C3, C4 = 9 variants
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            ImageComposeCore.AdmittedDepths,
            ImageComposeCore.AdmittedChannels,
            "CV_8U, CV_16U, and CV_32F images with 1, 3, or 4 channels are supported for spatial composition and channel merge.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Spatial modes map inputs to CV_8UC3 via linear dynamic-range scaling when non-8-bit; ChannelMerge preserves identical source depth or uses linear dynamic-range scaling to CV_8U on mixed depths.",
            "Spatial modes produce CV_8UC3 canvas; ChannelMerge produces 3-channel merged output.",
            "CV_32F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: ImageComposeCore.FailureCodeNonFiniteInput,
            inputValuePolicy: depth => depth == ImageComposeCore.DepthCv32F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        // 2. Rejected C2: all 7 standard depths × C2 = 7 variants
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ImageComposeCore.AllStandardDepths,
            ImageComposeCore.RejectedChannels,
            "Two-channel images are outside the supported ImageCompose contract (supported: 1, 3, 4 channels).",
            ImageComposeCore.FailureCodeChannelsUnsupported,
            evidence));

        // 3. Rejected unsupported depths: CV_8S, CV_16S, CV_32S, CV_64F × C1, C3, C4 = 12 variants
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ImageComposeCore.RejectedDepths,
            ImageComposeCore.AdmittedChannels,
            "CV_8S, CV_16S, CV_32S, and CV_64F depths are not supported by ImageCompose.",
            ImageComposeCore.FailureCodeDepthUnsupported,
            evidence));

        return variants;
    }
}
