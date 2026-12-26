using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public enum CopyMakeBorderMode
{
    Constant = 0,
    Replicate = 1,
    Reflect = 2,
    Reflect101 = 3,
    Wrap = 4
}

public readonly record struct CopyMakeBorderColorRgba(byte R, byte G, byte B, byte A);

public readonly record struct CopyMakeBorderScalarValues(double V0, double V1, double V2, double V3);

public readonly record struct CopyMakeBorderParameters(
    int Top,
    int Bottom,
    int Left,
    int Right,
    CopyMakeBorderMode BorderType,
    CopyMakeBorderColorRgba Color);

public readonly record struct CopyMakeBorderOutputPlan(
    int OutputWidth,
    int OutputHeight,
    long TotalPixels,
    CopyMakeBorderScalarValues BorderScalar);

public static class CopyMakeBorderCore
{
    public const string ImageInputPort = "Image";
    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string ColorRuleReasonCode = "COPY_MAKE_BORDER_COLOR_ONLY_WHEN_CONSTANT";

    public const int MinPaddingPx = 0;
    public const int MaxPaddingPx = 10_000;
    public const int MaxCanvasDimension = 32_768;
    public const long MaxCanvasPixels = 100_000_000L;

    public const string DefaultBorderType = "Constant";
    public const string DefaultColor = "#000000";

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static readonly CopyMakeBorderColorRgba DefaultColorRgba = new(0, 0, 0, 255);

    public static bool TryResolveParameters(
        Operator @operator,
        out CopyMakeBorderParameters parameters,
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

        if (!TryReadPaddingParam(@operator, "Top", out var top, out error) ||
            !TryReadPaddingParam(@operator, "Bottom", out var bottom, out error) ||
            !TryReadPaddingParam(@operator, "Left", out var left, out error) ||
            !TryReadPaddingParam(@operator, "Right", out var right, out error))
        {
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "BorderType", DefaultBorderType, out var rawBorderType, out var borderReadError))
        {
            error = borderReadError;
            return false;
        }

        if (!TryParseBorderType(rawBorderType, out var borderMode))
        {
            error = $"BorderType must be one of Constant, Replicate, Reflect, Reflect101, or Wrap (got '{rawBorderType}').";
            return false;
        }

        // Physical isolation: when BorderType != Constant, Color is completely ignored (never parsed or validated).
        var color = DefaultColorRgba;
        if (borderMode == CopyMakeBorderMode.Constant)
        {
            if (!TryReadStrictStringParam(@operator, "Color", DefaultColor, out var rawColor, out var colorReadError))
            {
                error = colorReadError;
                return false;
            }

            if (!TryParseHexColor(rawColor, out color, out error))
            {
                return false;
            }
        }

        parameters = new CopyMakeBorderParameters(top, bottom, left, right, borderMode, color);
        error = string.Empty;
        return true;
    }

    public static bool TryParseBorderType(string? raw, out CopyMakeBorderMode mode)
    {
        if (!TryExtractOptionToken(raw, out var token))
        {
            mode = default;
            return false;
        }

        switch (token.ToLowerInvariant())
        {
            case "constant":
                mode = CopyMakeBorderMode.Constant;
                return true;
            case "replicate":
                mode = CopyMakeBorderMode.Replicate;
                return true;
            case "reflect":
                mode = CopyMakeBorderMode.Reflect;
                return true;
            case "reflect101":
                mode = CopyMakeBorderMode.Reflect101;
                return true;
            case "wrap":
                mode = CopyMakeBorderMode.Wrap;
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

    public static bool TryParseHexColor(string? raw, out CopyMakeBorderColorRgba color, out string error)
    {
        color = DefaultColorRgba;
        if (raw is null)
        {
            error = "Color must be a #RRGGBB or #RRGGBBAA hex string (got null).";
            return false;
        }

        var text = raw.Trim();
        if (text.Length == 0)
        {
            error = "Color must be a #RRGGBB or #RRGGBBAA hex string (got empty string).";
            return false;
        }

        if (text[0] != '#')
        {
            error = $"Color must start with '#' and use #RRGGBB or #RRGGBBAA format (got '{raw}').";
            return false;
        }

        var hex = text[1..];
        if (hex.Length is not (6 or 8))
        {
            error = $"Color must be #RRGGBB (6 hex digits) or #RRGGBBAA (8 hex digits) (got '{raw}').";
            return false;
        }

        for (var i = 0; i < hex.Length; i++)
        {
            if (!Uri.IsHexDigit(hex[i]))
            {
                error = $"Color contains non-hex character '{hex[i]}' (got '{raw}').";
                return false;
            }
        }

        var r = byte.Parse(hex.AsSpan(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var g = byte.Parse(hex.AsSpan(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var b = byte.Parse(hex.AsSpan(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var a = hex.Length == 8
            ? byte.Parse(hex.AsSpan(6, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : (byte)255;

        color = new CopyMakeBorderColorRgba(r, g, b, a);
        error = string.Empty;
        return true;
    }

    public static bool TryBuildOutputPlan(
        CopyMakeBorderParameters parameters,
        int srcWidth,
        int srcHeight,
        string depthName,
        int channels,
        out CopyMakeBorderOutputPlan plan,
        out string error)
    {
        plan = default;
        if (srcWidth <= 0 || srcHeight <= 0)
        {
            error = $"Input image dimensions must be positive (got {srcWidth}x{srcHeight}).";
            return false;
        }

        if (!IsSupportedDepth(depthName))
        {
            error = $"Unsupported image depth '{depthName}'. Supported depths: {string.Join(", ", AdmittedDepths)}.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            error = $"Unsupported channel count '{channels}'. Supported channel counts: 1, 3, 4.";
            return false;
        }

        var outWidthLong = (long)srcWidth + parameters.Left + parameters.Right;
        var outHeightLong = (long)srcHeight + parameters.Top + parameters.Bottom;
        if (outWidthLong > MaxCanvasDimension || outHeightLong > MaxCanvasDimension)
        {
            error = $"Output canvas dimensions {outWidthLong}x{outHeightLong} exceed the maximum allowed dimension ({MaxCanvasDimension}px).";
            return false;
        }

        long totalPixels;
        try
        {
            totalPixels = checked(outWidthLong * outHeightLong);
        }
        catch (OverflowException)
        {
            error = $"Output canvas pixel count overflows for dimensions {outWidthLong}x{outHeightLong}.";
            return false;
        }

        if (totalPixels > MaxCanvasPixels)
        {
            error = $"Output canvas pixel count {totalPixels} exceeds the maximum allowed limit ({MaxCanvasPixels}).";
            return false;
        }

        var scalar = parameters.BorderType == CopyMakeBorderMode.Constant
            ? MapColorToScalar(parameters.Color, depthName, channels)
            : new CopyMakeBorderScalarValues(0, 0, 0, 0);

        plan = new CopyMakeBorderOutputPlan((int)outWidthLong, (int)outHeightLong, totalPixels, scalar);
        error = string.Empty;
        return true;
    }

    public static CopyMakeBorderScalarValues MapColorToScalar(
        CopyMakeBorderColorRgba color,
        string depthName,
        int channels)
    {
        if (channels == 1)
        {
            // ITU-R BT.601 luminance in [0..255] byte domain, then mapped to target depth.
            var lumaByte = 0.114 * color.B + 0.587 * color.G + 0.299 * color.R;
            var scaledLuma = ScaleChannelValue(lumaByte, depthName);
            return new CopyMakeBorderScalarValues(scaledLuma, 0, 0, 0);
        }

        var b = ScaleChannelValue(color.B, depthName);
        var g = ScaleChannelValue(color.G, depthName);
        var r = ScaleChannelValue(color.R, depthName);
        if (channels == 4)
        {
            var a = ScaleChannelValue(color.A, depthName);
            return new CopyMakeBorderScalarValues(b, g, r, a);
        }

        return new CopyMakeBorderScalarValues(b, g, r, 0);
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

    private static double ScaleChannelValue(double valueInByteRange, string depthName) => depthName switch
    {
        DepthCv8U => Math.Clamp(Math.Round(valueInByteRange, MidpointRounding.AwayFromZero), 0.0, 255.0),
        DepthCv16U => Math.Clamp(Math.Round(valueInByteRange * 257.0, MidpointRounding.AwayFromZero), 0.0, 65535.0),
        DepthCv16S => Math.Clamp(Math.Round(valueInByteRange * (32767.0 / 255.0), MidpointRounding.AwayFromZero), 0.0, 32767.0),
        DepthCv32F or DepthCv64F => valueInByteRange / 255.0,
        _ => throw new ArgumentOutOfRangeException(nameof(depthName), depthName, "Unsupported image depth.")
    };

    private static bool IsSupportedDepth(string depthName) =>
        depthName is DepthCv8U or DepthCv16U or DepthCv16S or DepthCv32F or DepthCv64F;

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

    private static bool TryReadPaddingParam(Operator @operator, string paramName, out int value, out string error)
    {
        if (!TryReadStrictIntParam(@operator, paramName, 0, out value, out error))
        {
            return false;
        }

        if (value < MinPaddingPx || value > MaxPaddingPx)
        {
            error = $"{paramName} must be an integer in [{MinPaddingPx}, {MaxPaddingPx}] (got {value}).";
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

public sealed class CopyMakeBorderImageContractProvider : IOperatorImageContractProvider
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
            CopyMakeBorderCore.AdmittedDepths,
            CopyMakeBorderCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are padded natively by Cv2.CopyMakeBorder preserving depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "No implicit depth or channel conversion; constant border color is scaled natively from 8-bit hex to the source depth domain (8U:[0..255], 16U:[0..65535], 16S:[0..32767], 32F/64F:[0..1]).",
            "Output preserves exact source depth and channel count with dimensions (W+Left+Right)x(H+Top+Bottom).",
            "Native depth domain preserved; floating-point 32F/64F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: depth => depth is CopyMakeBorderCore.DepthCv32F or CopyMakeBorderCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            CopyMakeBorderCore.AdmittedDepths,
            CopyMakeBorderCore.RejectedChannels,
            "Two-channel images are outside the supported CopyMakeBorder contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            CopyMakeBorderCore.RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not natively supported by Cv2.CopyMakeBorder.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            CopyMakeBorderCore.AdmittedDepths,
            CopyMakeBorderCore.AdmittedChannels,
            CopyMakeBorderCore.AdmittedDepths,
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "No implicit depth or channel conversion; constant fill hex color is scaled to source depth (8U:0..255, 16U:0..65535, 16S:0..32767, 32F/64F:0..1) and BT.601 luminance for C1.",
            "Output preserves source depth and channel count at (W+Left+Right)x(H+Top+Bottom).",
            "Native source pixel domain; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
