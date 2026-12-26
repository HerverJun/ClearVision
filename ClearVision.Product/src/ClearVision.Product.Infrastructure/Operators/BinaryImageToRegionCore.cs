using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum BinaryImageToRegionForegroundMode
{
    NonZero = 0,
    Threshold = 1
}

public readonly record struct BinaryImageToRegionParameters(
    BinaryImageToRegionForegroundMode ForegroundMode,
    int Threshold,
    bool Invert)
{
    public string ForegroundModeName => ForegroundMode == BinaryImageToRegionForegroundMode.Threshold
        ? BinaryImageToRegionCore.ModeThreshold
        : BinaryImageToRegionCore.ModeNonZero;
}

public static class BinaryImageToRegionCore
{
    public const string ImageInputPort = "Image";
    public const string ModeNonZero = "NonZero";
    public const string ModeThreshold = "Threshold";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string ThresholdRuleReasonCode = "BINARY_IMAGE_TO_REGION_THRESHOLD_ONLY_WHEN_THRESHOLD_MODE";

    public const string DefaultForegroundMode = ModeNonZero;
    public const int DefaultThreshold = 1;
    public const int MinThreshold = 0;
    public const int MaxThreshold = 255;

    public const int MaxImageDimension = 32_768;
    public const long MaxImagePixels = 100_000_000L;

    public static readonly string[] AllDepths =
        [DepthCv8U, DepthCv8S, DepthCv16U, DepthCv16S, DepthCv32S, DepthCv32F, DepthCv64F];

    public static readonly string[] AdmittedDepths = [DepthCv8U, DepthCv16U, DepthCv32F, DepthCv64F];
    public static readonly string[] RejectedDepths = [DepthCv8S, DepthCv16S, DepthCv32S];
    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out BinaryImageToRegionParameters parameters,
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

        if (!TryReadStrictStringParam(
                @operator,
                "ForegroundMode",
                DefaultForegroundMode,
                out var rawForegroundMode,
                out var modeReadError))
        {
            error = modeReadError;
            return false;
        }

        if (!TryParseForegroundMode(rawForegroundMode, out var foregroundMode))
        {
            error = $"ForegroundMode must be NonZero or Threshold (got '{rawForegroundMode}').";
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "Invert", false, out var invert, out error))
        {
            return false;
        }

        // Physical isolation: when ForegroundMode == NonZero, Threshold is completely skipped and never parsed or validated.
        var threshold = DefaultThreshold;
        if (foregroundMode == BinaryImageToRegionForegroundMode.Threshold)
        {
            if (!TryReadStrictIntParam(@operator, "Threshold", DefaultThreshold, out threshold, out error))
            {
                return false;
            }

            if (threshold < MinThreshold || threshold > MaxThreshold)
            {
                error = $"Threshold must be an integer between {MinThreshold} and {MaxThreshold} (got {threshold}).";
                return false;
            }
        }

        parameters = new BinaryImageToRegionParameters(foregroundMode, threshold, invert);
        error = string.Empty;
        return true;
    }

    public static bool TryParseForegroundMode(string? raw, out BinaryImageToRegionForegroundMode mode)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = BinaryImageToRegionForegroundMode.NonZero;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "nonzero":
                mode = BinaryImageToRegionForegroundMode.NonZero;
                return true;
            case "threshold":
                mode = BinaryImageToRegionForegroundMode.Threshold;
                return true;
            default:
                mode = default;
                return false;
        }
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

    public static bool TryValidateImageDimensions(
        int width,
        int height,
        out int pixelCount,
        out string error)
    {
        pixelCount = 0;
        if (width < 1 || width > MaxImageDimension || height < 1 || height > MaxImageDimension)
        {
            error = $"Input image dimensions {width}x{height} are outside the allowed range (1..{MaxImageDimension} per side).";
            return false;
        }

        var totalPixels = (long)width * height;
        if (totalPixels > MaxImagePixels || totalPixels > int.MaxValue)
        {
            error = $"Input image pixel count {totalPixels} exceeds the maximum allowed limit ({MaxImagePixels}).";
            return false;
        }

        pixelCount = (int)totalPixels;
        error = string.Empty;
        return true;
    }

    public static Region BuildRegionFromBinaryMask8U(ReadOnlySpan<byte> mask8u, int width, int height)
    {
        if (!TryValidateImageDimensions(width, height, out var pixelCount, out var error))
        {
            throw new ArgumentOutOfRangeException(nameof(width), error);
        }

        if (mask8u.Length < pixelCount)
        {
            throw new ArgumentException(
                $"Binary mask buffer length {mask8u.Length} is smaller than expected pixel count {pixelCount}.",
                nameof(mask8u));
        }

        var runs = new List<RunLength>();
        for (var y = 0; y < height; y++)
        {
            var row = mask8u.Slice(y * width, width);
            var x = 0;
            while (x < width)
            {
                while (x < width && row[x] == 0)
                {
                    x++;
                }

                if (x >= width)
                {
                    break;
                }

                var startX = x;
                while (x < width && row[x] != 0)
                {
                    x++;
                }

                runs.Add(new RunLength(y, startX, x - 1));
            }
        }

        return new Region(runs);
    }

    public static Region BuildRegionFromGrayBuffer(
        ReadOnlySpan<double> grayValues,
        int width,
        int height,
        BinaryImageToRegionParameters parameters,
        double nativeThreshold)
    {
        if (!TryValidateImageDimensions(width, height, out var pixelCount, out var error))
        {
            throw new ArgumentOutOfRangeException(nameof(width), error);
        }

        if (grayValues.Length < pixelCount)
        {
            throw new ArgumentException(
                $"Gray buffer length {grayValues.Length} is smaller than expected pixel count {pixelCount}.",
                nameof(grayValues));
        }

        var runs = new List<RunLength>();
        for (var y = 0; y < height; y++)
        {
            var row = grayValues.Slice(y * width, width);
            var x = 0;
            while (x < width)
            {
                while (x < width && !IsForeground(row[x], parameters, nativeThreshold))
                {
                    x++;
                }

                if (x >= width)
                {
                    break;
                }

                var startX = x;
                while (x < width && IsForeground(row[x], parameters, nativeThreshold))
                {
                    x++;
                }

                runs.Add(new RunLength(y, startX, x - 1));
            }
        }

        return new Region(runs);
    }

    public static double ResolveNativeThreshold(
        string depthName,
        int byteThreshold,
        double observedMin = 0.0,
        double observedMax = 1.0)
    {
        var clampedByte = Math.Clamp(byteThreshold, MinThreshold, MaxThreshold);
        if (clampedByte == 0)
        {
            return double.NegativeInfinity;
        }

        var t = clampedByte / 255.0;
        switch (depthName)
        {
            case DepthCv8U:
                return clampedByte;
            case DepthCv16U:
                return t * ushort.MaxValue;
            case DepthCv32F:
            case DepthCv64F:
                if (!double.IsFinite(observedMin) || !double.IsFinite(observedMax) || observedMax < observedMin)
                {
                    return t;
                }

                const double eps = 1e-6;
                if (observedMin >= -eps && observedMax <= 1.0 + eps)
                {
                    return t;
                }

                if (observedMin >= -eps && observedMax <= 255.0 + eps)
                {
                    return clampedByte;
                }

                if (observedMin >= -eps)
                {
                    return t * observedMax;
                }

                if (observedMax <= observedMin)
                {
                    return observedMax <= 0.0 ? t : observedMin;
                }

                return ((1.0 - t) * observedMin) + (t * observedMax);
            default:
                return clampedByte;
        }
    }

    private static bool IsForeground(double value, BinaryImageToRegionParameters parameters, double nativeThreshold)
    {
        var rawForeground = parameters.ForegroundMode == BinaryImageToRegionForegroundMode.Threshold
            ? parameters.Threshold == 0 || value >= nativeThreshold
            : value > 0.0;

        return parameters.Invert ? !rawForeground : rawForeground;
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

    private static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value,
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
            case bool b:
                value = b;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                error = string.Empty;
                return true;
            case string str when bool.TryParse(str.Trim(), out var parsed):
                value = parsed;
                error = string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je
                when bool.TryParse(je.GetString()?.Trim(), out var jParsed):
                value = jParsed;
                error = string.Empty;
                return true;
            default:
                value = default;
                error = $"{paramName} must be a strict boolean value (got {raw.GetType().Name}: '{raw}').";
                return false;
        }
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

public sealed class BinaryImageToRegionImageContractProvider : IOperatorImageContractProvider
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
            BinaryImageToRegionCore.AdmittedDepths,
            BinaryImageToRegionCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels are converted to single-channel gray and compared via Cv2.Compare directly into a CV_8UC1 binary mask for RLE region encoding.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "Multi-channel inputs convert via BGR2GRAY/BGRA2GRAY without losing source depth prior to Cv2.Compare; CV_8UC1 binary mask is generated directly in native range without bit-depth truncation.",
            "Output Region is a pure managed RLE Region; visualization preview Image is always CV_8UC3.",
            "Native source pixel domain preserved for comparison; floating-point CV_32F/CV_64F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: depth => depth is BinaryImageToRegionCore.DepthCv32F or BinaryImageToRegionCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            BinaryImageToRegionCore.AllDepths,
            BinaryImageToRegionCore.RejectedChannels,
            "Two-channel images are outside the supported BinaryImageToRegion contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            BinaryImageToRegionCore.RejectedDepths,
            BinaryImageToRegionCore.AdmittedChannels,
            "Signed integer depths CV_8S, CV_16S, and CV_32S are not supported by BinaryImageToRegion.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            BinaryImageToRegionCore.AdmittedDepths,
            BinaryImageToRegionCore.AdmittedChannels,
            BinaryImageToRegionCore.AdmittedDepths,
            "Exact support for CV_8U/CV_16U/CV_32F/CV_64F with 1, 3, or 4 channels (12 allowed, 16 rejected, 0 unknown).",
            "Multi-channel inputs convert to single-channel gray and compare via Cv2.Compare directly into a CV_8UC1 binary mask; Threshold maps linearly into the native source range for non-8U inputs.",
            "Output Region is pure managed RLE; visualization output Image is CV_8UC3.",
            "Native source pixel domain; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
