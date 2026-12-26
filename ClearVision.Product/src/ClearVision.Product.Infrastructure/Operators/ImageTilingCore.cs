using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public enum ImageTilingOutputMode
{
    Array = 0,
    Sequential = 1
}

public readonly record struct ImageTilingParameters(
    int Rows,
    int Cols,
    int Overlap,
    ImageTilingOutputMode OutputMode);

public readonly record struct ImageTilingRect(int X, int Y, int Width, int Height);

public readonly record struct ImageTilingSegment(int X1, int Y1, int X2, int Y2);

public readonly record struct ImageTilingCellPlan(
    int Row,
    int Col,
    ImageTilingRect BaseRect,
    ImageTilingRect ExpandedRect,
    IReadOnlyList<ImageTilingSegment> GridSegments);

public readonly record struct ImageTilingPlan(
    int SrcWidth,
    int SrcHeight,
    int TileWidth,
    int TileHeight,
    long TotalTilePixels,
    IReadOnlyList<ImageTilingCellPlan> Cells);

public static class ImageTilingCore
{
    public const string ImageInputPort = "Image";
    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const int MinRows = 1;
    public const int MaxRows = 100;
    public const int MinCols = 1;
    public const int MaxCols = 100;
    public const int MinOverlap = 0;
    public const int MaxOverlap = 10_000;

    public const int DefaultRows = 2;
    public const int DefaultCols = 2;
    public const int DefaultOverlap = 0;
    public const string DefaultOutputMode = "Array";

    public const int MaxSourceDimension = 32_768;
    public const long MaxTotalTilePixels = 200_000_000L;
    public const int MaxDrawingCoord = 16_384;

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out ImageTilingParameters parameters,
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

        if (!TryReadStrictIntParam(@operator, "Rows", DefaultRows, out var rows, out error))
        {
            return false;
        }

        if (rows < MinRows || rows > MaxRows)
        {
            error = $"Rows must be an integer in [{MinRows}, {MaxRows}] (got {rows}).";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "Cols", DefaultCols, out var cols, out error))
        {
            return false;
        }

        if (cols < MinCols || cols > MaxCols)
        {
            error = $"Cols must be an integer in [{MinCols}, {MaxCols}] (got {cols}).";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "Overlap", DefaultOverlap, out var overlap, out error))
        {
            return false;
        }

        if (overlap < MinOverlap || overlap > MaxOverlap)
        {
            error = $"Overlap must be an integer in [{MinOverlap}, {MaxOverlap}] (got {overlap}).";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "OutputMode", DefaultOutputMode, out var rawOutputMode, out error))
        {
            return false;
        }

        if (!TryParseOutputMode(rawOutputMode, out var outputMode))
        {
            error = $"OutputMode must be Array or Sequential (got '{rawOutputMode}').";
            return false;
        }

        parameters = new ImageTilingParameters(rows, cols, overlap, outputMode);
        error = string.Empty;
        return true;
    }

    public static bool TryParseOutputMode(string? raw, out ImageTilingOutputMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = ImageTilingOutputMode.Array;
            return true;
        }

        if (!TryExtractOptionToken(raw, out var token))
        {
            mode = default;
            return false;
        }

        switch (token.ToLowerInvariant())
        {
            case "array":
                mode = ImageTilingOutputMode.Array;
                return true;
            case "sequential":
                mode = ImageTilingOutputMode.Sequential;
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

    public static bool TryNormalizeInputImagePort(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(ImageInputPort, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous input image keys detected: '{matchedKey}' and '{key}'. Provide only a single '{ImageInputPort}' key.";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is not null && !matchedKey.Equals(ImageInputPort, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[ImageInputPort] = value;
        }

        return true;
    }

    public static bool TryBuildTilingPlan(
        int srcWidth,
        int srcHeight,
        ImageTilingParameters parameters,
        out ImageTilingPlan plan,
        out string error)
    {
        plan = default;
        if (srcWidth <= 0 || srcHeight <= 0)
        {
            error = $"Input image dimensions must be positive (got {srcWidth}x{srcHeight}).";
            return false;
        }

        if (srcWidth > MaxSourceDimension || srcHeight > MaxSourceDimension)
        {
            error = $"Input image dimensions {srcWidth}x{srcHeight} exceed maximum allowed dimension ({MaxSourceDimension}px).";
            return false;
        }

        if (parameters.Rows < MinRows || parameters.Rows > MaxRows)
        {
            error = $"Rows must be an integer in [{MinRows}, {MaxRows}] (got {parameters.Rows}).";
            return false;
        }

        if (parameters.Cols < MinCols || parameters.Cols > MaxCols)
        {
            error = $"Cols must be an integer in [{MinCols}, {MaxCols}] (got {parameters.Cols}).";
            return false;
        }

        if (parameters.Overlap < MinOverlap || parameters.Overlap > MaxOverlap)
        {
            error = $"Overlap must be an integer in [{MinOverlap}, {MaxOverlap}] (got {parameters.Overlap}).";
            return false;
        }

        if (srcWidth < parameters.Cols)
        {
            error = $"Input image width ({srcWidth}) must be greater than or equal to Cols ({parameters.Cols}).";
            return false;
        }

        if (srcHeight < parameters.Rows)
        {
            error = $"Input image height ({srcHeight}) must be greater than or equal to Rows ({parameters.Rows}).";
            return false;
        }

        long canvasPixels;
        try
        {
            canvasPixels = checked((long)srcWidth * srcHeight);
        }
        catch (OverflowException)
        {
            error = $"Input image canvas pixel count overflows for dimensions {srcWidth}x{srcHeight}.";
            return false;
        }

        if (canvasPixels > MaxTotalTilePixels)
        {
            error = $"Input image canvas pixel count ({canvasPixels}) exceeds maximum allowed budget ({MaxTotalTilePixels}).";
            return false;
        }

        var tileW = srcWidth / parameters.Cols;
        var tileH = srcHeight / parameters.Rows;
        const int clipMinX = 0;
        const int clipMinY = 0;
        var clipMaxX = srcWidth - 1;
        var clipMaxY = srcHeight - 1;

        var cellCount = checked(parameters.Rows * parameters.Cols);
        var cells = new List<ImageTilingCellPlan>(cellCount);
        long totalTilePixels = 0;

        for (var r = 0; r < parameters.Rows; r++)
        {
            for (var c = 0; c < parameters.Cols; c++)
            {
                var x = (long)c * tileW;
                var y = (long)r * tileH;
                var w = c == parameters.Cols - 1 ? srcWidth - x : tileW;
                var h = r == parameters.Rows - 1 ? srcHeight - y : tileH;

                var roiLeft = Math.Max(0L, x - parameters.Overlap);
                var roiTop = Math.Max(0L, y - parameters.Overlap);
                var roiRight = Math.Min((long)srcWidth, x + w + parameters.Overlap);
                var roiBottom = Math.Min((long)srcHeight, y + h + parameters.Overlap);
                var roiX = roiLeft;
                var roiY = roiTop;
                var roiW = roiRight - roiLeft;
                var roiH = roiBottom - roiTop;

                if (roiW <= 0 || roiH <= 0)
                {
                    error = $"Computed invalid tile ROI {roiW}x{roiH} at cell ({r}, {c}).";
                    return false;
                }

                long cellPixels;
                try
                {
                    cellPixels = checked(roiW * roiH);
                    totalTilePixels = checked(totalTilePixels + cellPixels);
                }
                catch (OverflowException)
                {
                    error = $"Aggregated tile pixel count overflows maximum allowed budget ({MaxTotalTilePixels}).";
                    return false;
                }

                if (totalTilePixels > MaxTotalTilePixels)
                {
                    error = $"Aggregated tile pixel count ({totalTilePixels}) exceeds maximum allowed budget ({MaxTotalTilePixels}). Reduce Rows, Cols, or Overlap.";
                    return false;
                }

                var baseRect = new ImageTilingRect((int)x, (int)y, (int)w, (int)h);
                var expandedRect = new ImageTilingRect((int)roiX, (int)roiY, (int)roiW, (int)roiH);
                var segments = BuildClippedBorderSegments(baseRect, clipMinX, clipMinY, clipMaxX, clipMaxY);

                cells.Add(new ImageTilingCellPlan(r, c, baseRect, expandedRect, segments));
            }
        }

        plan = new ImageTilingPlan(srcWidth, srcHeight, tileW, tileH, totalTilePixels, cells);
        error = string.Empty;
        return true;
    }

    public static bool TryClipSegmentLiangBarsky(
        double x1,
        double y1,
        double x2,
        double y2,
        double minX,
        double minY,
        double maxX,
        double maxY,
        out ImageTilingSegment segment)
    {
        segment = default;
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2) ||
            !double.IsFinite(minX) || !double.IsFinite(minY) || !double.IsFinite(maxX) || !double.IsFinite(maxY) ||
            minX > maxX || minY > maxY)
        {
            return false;
        }

        var dx = x2 - x1;
        var dy = y2 - y1;
        var t0 = 0.0;
        var t1 = 1.0;

        if (!ClipTest(-dx, x1 - minX, ref t0, ref t1) ||
            !ClipTest(dx, maxX - x1, ref t0, ref t1) ||
            !ClipTest(-dy, y1 - minY, ref t0, ref t1) ||
            !ClipTest(dy, maxY - y1, ref t0, ref t1))
        {
            return false;
        }

        var cx1 = (int)Math.Round(x1 + t0 * dx, MidpointRounding.AwayFromZero);
        var cy1 = (int)Math.Round(y1 + t0 * dy, MidpointRounding.AwayFromZero);
        var cx2 = (int)Math.Round(x1 + t1 * dx, MidpointRounding.AwayFromZero);
        var cy2 = (int)Math.Round(y1 + t1 * dy, MidpointRounding.AwayFromZero);

        var clampedMinX = (int)Math.Ceiling(minX);
        var clampedMinY = (int)Math.Ceiling(minY);
        var clampedMaxX = (int)Math.Floor(maxX);
        var clampedMaxY = (int)Math.Floor(maxY);
        if (clampedMinX > clampedMaxX || clampedMinY > clampedMaxY)
        {
            return false;
        }

        cx1 = Math.Clamp(cx1, clampedMinX, clampedMaxX);
        cy1 = Math.Clamp(cy1, clampedMinY, clampedMaxY);
        cx2 = Math.Clamp(cx2, clampedMinX, clampedMaxX);
        cy2 = Math.Clamp(cy2, clampedMinY, clampedMaxY);

        segment = new ImageTilingSegment(cx1, cy1, cx2, cy2);
        return true;
    }

    private static IReadOnlyList<ImageTilingSegment> BuildClippedBorderSegments(
        ImageTilingRect baseRect,
        int clipMinX,
        int clipMinY,
        int clipMaxX,
        int clipMaxY)
    {
        var segments = new List<ImageTilingSegment>(4);
        var x1 = (double)baseRect.X;
        var y1 = (double)baseRect.Y;
        var x2 = (double)baseRect.X + baseRect.Width - 1;
        var y2 = (double)baseRect.Y + baseRect.Height - 1;

        if (TryClipSegmentLiangBarsky(x1, y1, x2, y1, clipMinX, clipMinY, clipMaxX, clipMaxY, out var top))
        {
            segments.Add(top);
        }

        if (TryClipSegmentLiangBarsky(x2, y1, x2, y2, clipMinX, clipMinY, clipMaxX, clipMaxY, out var right))
        {
            segments.Add(right);
        }

        if (TryClipSegmentLiangBarsky(x2, y2, x1, y2, clipMinX, clipMinY, clipMaxX, clipMaxY, out var bottom))
        {
            segments.Add(bottom);
        }

        if (TryClipSegmentLiangBarsky(x1, y2, x1, y1, clipMinX, clipMinY, clipMaxX, clipMaxY, out var left))
        {
            segments.Add(left);
        }

        return segments;
    }

    private static bool ClipTest(double p, double q, ref double t0, ref double t1)
    {
        if (Math.Abs(p) < double.Epsilon)
        {
            return q >= 0.0;
        }

        var r = q / p;
        if (p < 0.0)
        {
            if (r > t1)
            {
                return false;
            }

            if (r > t0)
            {
                t0 = r;
            }
        }
        else
        {
            if (r < t0)
            {
                return false;
            }

            if (r < t1)
            {
                t1 = r;
            }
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
            var trimmed = s.Trim();
            value = trimmed.Length == 0 ? defaultValue : trimmed;
            error = string.Empty;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            var trimmed = je.GetString()?.Trim() ?? string.Empty;
            value = trimmed.Length == 0 ? defaultValue : trimmed;
            error = string.Empty;
            return true;
        }

        value = string.Empty;
        error = $"{paramName} must be a string value (got {raw.GetType().Name}: '{raw}').";
        return false;
    }
}

public sealed class ImageTilingImageContractProvider : IOperatorImageContractProvider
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
            ImageTilingCore.AdmittedDepths,
            ImageTilingCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are tiled losslessly preserving native depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "No implicit depth or channel conversion on Tiles output; the Image preview output uses an 8-bit BGR visualization canvas with yellow base grid overlays.",
            "Each tile in Tiles preserves exact source depth and channel count; preview Image is CV_8UC3 with source dimensions.",
            "Native depth domain preserved for all tiles; floating-point 32F/64F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: depth => depth is ImageTilingCore.DepthCv32F or ImageTilingCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ImageTilingCore.AdmittedDepths,
            ImageTilingCore.RejectedChannels,
            "Two-channel images are outside the supported ImageTiling contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ImageTilingCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not supported by ImageTiling.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            ImageTilingCore.AdmittedDepths,
            ImageTilingCore.AdmittedChannels,
            ImageTilingCore.AdmittedDepths,
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "Tiles output preserves native source depth and channels; preview Image renders an 8-bit BGR visualization canvas with clipped yellow grid lines.",
            "Tiles contains Rows*Cols independent ImageWrapper instances preserving source depth and channel count; preview Image is CV_8UC3.",
            "Native source pixel domain preserved in Tiles; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
