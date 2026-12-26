using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ClaheExecutionMode { Gray = 0, All = 1, Lab = 2, Hsv = 3, YCrCb = 4 }

internal readonly record struct ClaheParameters(
    double ClipLimit, int TileWidth, int TileHeight, string ColorSpace, string Channel);

internal readonly record struct ClaheExecutionPlan(
    ClaheExecutionMode Mode, string ResolvedColorSpace, string ResolvedChannel, bool PreserveAlpha, int OutputChannels);

internal static class ClaheEnhancementCore
{
    public const double DefaultClipLimit = 2.0;
    public const double MinClipLimit = 0.01;
    public const double MaxClipLimit = 40.0;
    public const int DefaultTileSize = 8;
    public const int MinTileSize = 2;
    public const int MaxTileSize = 64;
    public const string DefaultColorSpace = "Lab";
    public const string DefaultChannel = "Auto";
    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string ColorSpaceRuleReasonCode = "CLAHE_COLOR_SPACE_ONLY_WHEN_CHANNEL_AUTO";

    public static bool TryParseParameters(Operator @operator, out ClaheParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ClipLimit", DefaultClipLimit, out var clipLimit) ||
            !double.IsFinite(clipLimit) || clipLimit < MinClipLimit || clipLimit > MaxClipLimit)
        {
            error = "ClipLimit must be a finite number in [0.01, 40].";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "TileWidth", DefaultTileSize, out var tileWidth) ||
            tileWidth < MinTileSize || tileWidth > MaxTileSize)
        {
            error = "TileWidth must be an integer between 2 and 64.";
            return false;
        }

        if (!TryReadStrictIntParam(@operator, "TileHeight", DefaultTileSize, out var tileHeight) ||
            tileHeight < MinTileSize || tileHeight > MaxTileSize)
        {
            error = "TileHeight must be an integer between 2 and 64.";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "Channel", DefaultChannel, out var rawChannel) ||
            !TryNormalizeChannel(rawChannel, out var channel))
        {
            error = $"Unsupported channel: {rawChannel}";
            return false;
        }

        string colorSpace;
        if (channel.Equals(DefaultChannel, StringComparison.Ordinal))
        {
            if (!TryReadStrictStringParam(@operator, "ColorSpace", DefaultColorSpace, out var rawColorSpace) ||
                !TryNormalizeColorSpace(rawColorSpace, out colorSpace))
            {
                error = $"Unsupported color space: {rawColorSpace}";
                return false;
            }
        }
        else
        {
            colorSpace = TryReadStrictStringParam(@operator, "ColorSpace", DefaultColorSpace, out var ignoredRaw) &&
                         !string.IsNullOrWhiteSpace(ignoredRaw)
                ? (TryNormalizeColorSpace(ignoredRaw, out var normalizedIgnored) ? normalizedIgnored : ignoredRaw)
                : DefaultColorSpace;
        }

        parameters = new ClaheParameters(clipLimit, tileWidth, tileHeight, colorSpace, channel);
        error = string.Empty;
        return true;
    }

    public static bool TryBuildExecutionPlan(
        ClaheParameters parameters, string inputDepth, int inputChannels,
        out ClaheExecutionPlan plan, out string error)
    {
        plan = default;
        if (inputDepth is not (DepthCv8U or DepthCv16U))
        {
            error = $"Unsupported image depth '{inputDepth}'. CLAHE only supports CV_8U and CV_16U.";
            return false;
        }

        if (inputChannels is not (1 or 3 or 4))
        {
            error = $"Unsupported image channel count '{inputChannels}'. CLAHE supports 1, 3, or 4 channels.";
            return false;
        }

        if (inputChannels == 1)
        {
            plan = new ClaheExecutionPlan(ClaheExecutionMode.Gray, "Gray", "Gray", false, 1);
            error = string.Empty;
            return true;
        }

        var (mode, resolvedColorSpace, resolvedChannel) =
            !parameters.Channel.Equals(DefaultChannel, StringComparison.OrdinalIgnoreCase)
                ? parameters.Channel switch
                {
                    "L" => (ClaheExecutionMode.Lab, "Lab", "L"),
                    "V" => (ClaheExecutionMode.Hsv, "HSV", "V"),
                    "Y" => (ClaheExecutionMode.YCrCb, "YCrCb", "Y"),
                    "All" => (ClaheExecutionMode.All, "BGR", "All"),
                    _ => default
                }
                : parameters.ColorSpace switch
                {
                    "Lab" => (ClaheExecutionMode.Lab, "Lab", "L"),
                    "HSV" => (ClaheExecutionMode.Hsv, "HSV", "V"),
                    "Gray" => (ClaheExecutionMode.Gray, "Gray", "Gray"),
                    "All" => (ClaheExecutionMode.All, "BGR", "All"),
                    _ => default
                };

        if (string.IsNullOrEmpty(resolvedColorSpace))
        {
            error = $"Unable to resolve CLAHE mode for Channel='{parameters.Channel}', ColorSpace='{parameters.ColorSpace}'.";
            return false;
        }

        if (inputDepth == DepthCv16U && mode is ClaheExecutionMode.Lab or ClaheExecutionMode.Hsv)
        {
            error = $"CV_16U {inputChannels}-channel color images are not supported in {resolvedColorSpace} mode because OpenCV BGR2{resolvedColorSpace} only supports CV_8U and CV_32F; use Channel=Y (YCrCb), Channel=All, or ColorSpace=Gray.";
            return false;
        }

        var outputChannels = mode == ClaheExecutionMode.Gray ? 1 : inputChannels;
        plan = new ClaheExecutionPlan(mode, resolvedColorSpace, resolvedChannel, mode != ClaheExecutionMode.Gray && inputChannels == 4, outputChannels);
        error = string.Empty;
        return true;
    }

    public static bool TryNormalizeChannel(string? raw, out string normalized)
    {
        if (!TryExtractOptionToken(raw, out var token))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = token.ToLowerInvariant() switch
        {
            "auto" => "Auto", "l" => "L", "v" => "V", "y" => "Y", "all" => "All", _ => string.Empty
        };
        return normalized.Length > 0;
    }

    public static bool TryNormalizeColorSpace(string? raw, out string normalized)
    {
        if (!TryExtractOptionToken(raw, out var token))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = token.ToLowerInvariant() switch
        {
            "lab" => "Lab", "hsv" => "HSV", "gray" => "Gray", "all" => "All", _ => string.Empty
        };
        return normalized.Length > 0;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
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

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }

        const NumberStyles styles = NumberStyles.Float;
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s when double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), styles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd; return double.IsFinite(jsd);
            default:
                value = double.NaN; return false;
        }
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }

        switch (raw)
        {
            case int i: value = i; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d); return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f); return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji):
                value = ji; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when
                je.TryGetDouble(out var jd) && double.IsFinite(jd) && Math.Abs(jd - Math.Round(jd)) < 1e-9 && jd is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(jd); return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi; return true;
            default:
                value = default; return false;
        }
    }

    public static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRawParameterValue(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        if (raw is string s) { value = s.Trim(); return true; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = je.GetString()?.Trim() ?? string.Empty; return true; }
        value = raw.ToString() ?? string.Empty;
        return false;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;
}

public sealed class ClaheEnhancementImageContractProvider : IOperatorImageContractProvider
{
    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        const string ev = "E2_OPERATOR_AND_PACKAGE_TESTS";
        string[] depths = [ClaheEnhancementCore.DepthCv8U, ClaheEnhancementCore.DepthCv16U];
        int[] channels = [1, 3, 4];
        var variants = ImageContractVariantFactory.Allowed(
            "Default", depths, channels,
            "8U/16U C1 runs directly; 8U C3/C4 supports Lab/HSV/YCrCb/Gray/All; 16U C3/C4 supports YCrCb/Gray/All and rejects Lab/HSV fail-closed; C4 preserves Alpha.",
            (_, ch) => ch == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
            "Enhance luminance or BGR channels without depth scaling; 4-channel BGRA preserves Alpha untouched.",
            "Preserve source depth; preserve channel count except Gray mode (1-channel).",
            "Native 8-bit [0..255] or 16-bit [0..65535] intensity domain without implicit rescaling.",
            ev, "IMAGE_MODE_DEPTH_UNSUPPORTED").ToList();
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default", depths, [2], "CLAHE supports 1, 3, or 4 channels.", "IMAGE_CHANNELS_UNSUPPORTED", ev));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default", ["CV_8S", "CV_16S", "CV_32S", "CV_32F", "CV_64F"], [1, 2, 3, 4],
            "OpenCV CLAHE only supports CV_8U and CV_16U.", "IMAGE_DEPTH_UNSUPPORTED", ev));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, depths, channels, depths,
            "Supports CV_8U and CV_16U with 1, 3, or 4 channels; CV_16U 3/4-channel inputs reject Lab/HSV fail-closed.",
            "No depth scaling; 4-channel BGRA preserves Alpha in color/All modes and uses BGRA2GRAY in Gray mode.",
            "Preserve source depth (CV_8U or CV_16U); preserve channel count except Gray mode (1-channel).",
            "Native 8-bit [0..255] and 16-bit [0..65535] CLAHE histogram domain.",
            variants, "NotApplicableForUnsignedIntegerDepths", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
