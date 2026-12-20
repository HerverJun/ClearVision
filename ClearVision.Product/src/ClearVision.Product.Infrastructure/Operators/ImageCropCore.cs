using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

public readonly record struct ImageCropParameters(
    int X,
    int Y,
    int Width,
    int Height);

public readonly record struct ImageCropPlan(
    int ClampedX,
    int ClampedY,
    int ClampedWidth,
    int ClampedHeight,
    long TotalPixels,
    bool WasClamped);

public static class ImageCropCore
{
    public const string ImageInputPort = "Image";
    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const int DefaultX = 0;
    public const int DefaultY = 0;
    public const int DefaultWidth = 100;
    public const int DefaultHeight = 100;

    public const int MaxOutputDimension = 32_768;
    public const long MaxOutputPixels = 100_000_000L;

    public static readonly string[] AllDepths =
        [DepthCv8U, DepthCv8S, DepthCv16U, DepthCv16S, DepthCv32S, DepthCv32F, DepthCv64F];

    public static readonly string[] AdmittedDepths =
        [DepthCv8U, DepthCv16U, DepthCv16S, DepthCv32F, DepthCv64F];

    public static readonly string[] RejectedDepths =
        [DepthCv8S, DepthCv32S];

    public static readonly int[] AdmittedChannels = [1, 3, 4];
    public static readonly int[] RejectedChannels = [2];

    public static bool TryResolveParameters(
        Operator @operator,
        out ImageCropParameters parameters,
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

        if (!TryReadStrictIntParam(@operator, "X", DefaultX, out var x, out error) ||
            !TryReadStrictIntParam(@operator, "Y", DefaultY, out var y, out error) ||
            !TryReadStrictIntParam(@operator, "Width", DefaultWidth, out var width, out error) ||
            !TryReadStrictIntParam(@operator, "Height", DefaultHeight, out var height, out error))
        {
            return false;
        }

        if (width < 1)
        {
            error = "裁剪宽度必须大于0";
            return false;
        }

        if (height < 1)
        {
            error = "裁剪高度必须大于0";
            return false;
        }

        if (x < 0)
        {
            error = "起始X不能为负数";
            return false;
        }

        if (y < 0)
        {
            error = "起始Y不能为负数";
            return false;
        }

        parameters = new ImageCropParameters(x, y, width, height);
        error = string.Empty;
        return true;
    }

    public static bool TryBuildCropPlan(
        int srcWidth,
        int srcHeight,
        ImageCropParameters parameters,
        out ImageCropPlan plan,
        out string error)
    {
        plan = default;
        if (srcWidth < 1 || srcHeight < 1)
        {
            error = $"Input image dimensions must be positive (got {srcWidth}x{srcHeight}).";
            return false;
        }

        if (parameters.Width < 1)
        {
            error = "裁剪宽度必须大于0";
            return false;
        }

        if (parameters.Height < 1)
        {
            error = "裁剪高度必须大于0";
            return false;
        }

        if (parameters.X < 0)
        {
            error = "起始X不能为负数";
            return false;
        }

        if (parameters.Y < 0)
        {
            error = "起始Y不能为负数";
            return false;
        }

        // Use long arithmetic to avoid int32 overflow (e.g. x=10, width=int.MaxValue).
        var clampedX = Math.Min(parameters.X, srcWidth - 1);
        var clampedY = Math.Min(parameters.Y, srcHeight - 1);
        var maxAvailWidth = srcWidth - clampedX;
        var maxAvailHeight = srcHeight - clampedY;
        var clampedWidth = (int)Math.Min((long)parameters.Width, maxAvailWidth);
        var clampedHeight = (int)Math.Min((long)parameters.Height, maxAvailHeight);

        if (clampedWidth > MaxOutputDimension || clampedHeight > MaxOutputDimension)
        {
            error = $"Cropped output dimensions {clampedWidth}x{clampedHeight} exceed the maximum allowed dimension ({MaxOutputDimension}px).";
            return false;
        }

        long totalPixels;
        try
        {
            totalPixels = checked((long)clampedWidth * clampedHeight);
        }
        catch (OverflowException)
        {
            error = $"Cropped output pixel count overflows for dimensions {clampedWidth}x{clampedHeight}.";
            return false;
        }

        if (totalPixels > MaxOutputPixels)
        {
            error = $"Cropped output pixel count {totalPixels} exceeds the maximum allowed limit ({MaxOutputPixels}).";
            return false;
        }

        var wasClamped = clampedX != parameters.X ||
                         clampedY != parameters.Y ||
                         clampedWidth != parameters.Width ||
                         clampedHeight != parameters.Height;

        plan = new ImageCropPlan(clampedX, clampedY, clampedWidth, clampedHeight, totalPixels, wasClamped);
        error = string.Empty;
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
}

public sealed class ImageCropImageContractProvider : IOperatorImageContractProvider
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
            ImageCropCore.AdmittedDepths,
            ImageCropCore.AdmittedChannels,
            "CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels are cropped natively preserving exact source depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "No implicit depth or channel conversion; pixels are copied directly from the clamped source ROI to the pooled output buffer.",
            "Output preserves exact source depth and channel count at the clamped ROI dimensions (at least 1x1).",
            "Native depth domain preserved; floating-point CV_32F/CV_64F inputs reject NaN and Infinity fail-closed.",
            evidence,
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: depth => depth is ImageCropCore.DepthCv32F or ImageCropCore.DepthCv64F
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ImageCropCore.AllDepths,
            ImageCropCore.RejectedChannels,
            "Two-channel images are outside the supported ImageCrop contract (supported: 1, 3, 4 channels).",
            "IMAGE_CHANNELS_UNSUPPORTED",
            evidence));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            ImageCropCore.RejectedDepths,
            ImageCropCore.AdmittedChannels,
            "CV_8S and CV_32S depths are outside the supported ImageCrop contract.",
            "IMAGE_DEPTH_UNSUPPORTED",
            evidence));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            ImageCropCore.AdmittedDepths,
            ImageCropCore.AdmittedChannels,
            ImageCropCore.AdmittedDepths,
            "Exact support for CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels (15 allowed, 13 rejected, 0 unknown).",
            "No implicit depth or channel conversion; exact ROI pixel copy preserving source depth and channel count.",
            "Output preserves source depth and channel count at clamped ROI dimensions.",
            "Native source pixel domain; non-finite values in CV_32F/CV_64F inputs are rejected fail-closed.",
            variants,
            "RejectNonFiniteFor32FAnd64F",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
