// ImageResizeCore.cs
// 图像缩放算子纯托管参数校验、目标尺寸推导、输入键规范化与图像契约提供器（零 OpenCV 依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageResizeInterpolation
{
    Nearest = 0,
    Linear = 1,
    Cubic = 2,
    Area = 3,
    Lanczos4 = 4
}

internal readonly record struct ImageResizeParameters(
    bool UseScale,
    int Width,
    int Height,
    double ScaleFactor,
    ImageResizeInterpolation Interpolation,
    string NormalizedInterpolation);

internal readonly record struct ImageResizeTargetDimensions(
    int TargetWidth,
    int TargetHeight,
    long TotalPixels);

internal static class ImageResizeCore
{
    public const int DefaultWidth = 640;
    public const int DefaultHeight = 480;
    public const double DefaultScaleFactor = 1.0;
    public const bool DefaultUseScale = false;
    public const string DefaultInterpolation = "Linear";

    public const int MinDimension = 1;
    public const int MaxFixedDimension = 8192;
    public const int MaxScaledDimension = 32768;
    public const long MaxTotalPixels = 268_435_456L; // 256 MP

    public const double MinScaleFactor = 0.01;
    public const double MaxScaleFactor = 10.0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv8S = "CV_8S";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv16S = "CV_16S";
    public const string DepthCv32S = "CV_32S";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string NonFiniteInputFailureCode = "IMAGE_RESIZE_NONFINITE_INPUT";
    public const string NonFiniteOutputFailureCode = "IMAGE_RESIZE_NONFINITE_OUTPUT";
    public const string DepthUnsupportedFailureCode = "IMAGE_DEPTH_UNSUPPORTED";
    public const string ChannelsUnsupportedFailureCode = "IMAGE_CHANNELS_UNSUPPORTED";

    private const NumberStyles StrictIntStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign;

    private const NumberStyles StrictFloatStyles =
        NumberStyles.AllowLeadingWhite |
        NumberStyles.AllowTrailingWhite |
        NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint |
        NumberStyles.AllowExponent;

    public static bool IsFloatingDepth(string depthName) =>
        string.Equals(depthName, DepthCv32F, StringComparison.Ordinal) ||
        string.Equals(depthName, DepthCv64F, StringComparison.Ordinal);

    public static ValidationResult ValidateParameters(Operator @operator)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        return TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryResolveParameters(
        Operator @operator,
        out ImageResizeParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;
        error = string.Empty;

        if (!TryBuildUniqueParameterMap(@operator, out var paramMap, out error))
        {
            return false;
        }

        if (!TryReadStrictBoolParam(paramMap, "UseScale", DefaultUseScale, out var useScale))
        {
            return Fail("UseScale 必须是有效的布尔值（true/false）。", out error);
        }

        if (!TryResolveInterpolation(paramMap, out var interpolation, out var normalizedInterpolation, out error))
        {
            return false;
        }

        // 物理隔离：UseScale == true 时完全忽略 Width / Height；UseScale == false 时完全忽略 ScaleFactor。
        if (useScale)
        {
            if (!TryReadStrictDoubleParam(paramMap, "ScaleFactor", DefaultScaleFactor, out var scaleFactor) ||
                scaleFactor < MinScaleFactor ||
                scaleFactor > MaxScaleFactor)
            {
                return Fail($"缩放比例必须在 {MinScaleFactor.ToString("0.00", CultureInfo.InvariantCulture)}-{MaxScaleFactor.ToString("0.0", CultureInfo.InvariantCulture)} 之间，且必须是有限数值。", out error);
            }

            parameters = new ImageResizeParameters(
                UseScale: true,
                Width: DefaultWidth,
                Height: DefaultHeight,
                ScaleFactor: scaleFactor,
                Interpolation: interpolation,
                NormalizedInterpolation: normalizedInterpolation);
            return true;
        }

        if (!TryReadStrictIntParam(paramMap, "Width", DefaultWidth, out var width) ||
            width < MinDimension ||
            width > MaxFixedDimension)
        {
            return Fail($"目标宽度必须是 {MinDimension}-{MaxFixedDimension} 之间的整数。", out error);
        }

        if (!TryReadStrictIntParam(paramMap, "Height", DefaultHeight, out var height) ||
            height < MinDimension ||
            height > MaxFixedDimension)
        {
            return Fail($"目标高度必须是 {MinDimension}-{MaxFixedDimension} 之间的整数。", out error);
        }

        parameters = new ImageResizeParameters(
            UseScale: false,
            Width: width,
            Height: height,
            ScaleFactor: DefaultScaleFactor,
            Interpolation: interpolation,
            NormalizedInterpolation: normalizedInterpolation);
        return true;
    }

    public static bool TryResolveTargetDimensions(
        int sourceWidth,
        int sourceHeight,
        in ImageResizeParameters parameters,
        out ImageResizeTargetDimensions target,
        out string error)
    {
        target = default;
        error = string.Empty;

        if (sourceWidth < MinDimension || sourceHeight < MinDimension)
        {
            return Fail("源图像尺寸无效（宽和高必须至少为 1 像素）。", out error);
        }

        int targetWidth;
        int targetHeight;
        if (parameters.UseScale)
        {
            if (!double.IsFinite(parameters.ScaleFactor) ||
                parameters.ScaleFactor < MinScaleFactor ||
                parameters.ScaleFactor > MaxScaleFactor)
            {
                return Fail($"缩放比例必须在 {MinScaleFactor.ToString("0.00", CultureInfo.InvariantCulture)}-{MaxScaleFactor.ToString("0.0", CultureInfo.InvariantCulture)} 之间。", out error);
            }

            var rawWidth = sourceWidth * parameters.ScaleFactor;
            var rawHeight = sourceHeight * parameters.ScaleFactor;
            if (!double.IsFinite(rawWidth) || !double.IsFinite(rawHeight))
            {
                return Fail("缩放后目标尺寸溢出或非有限。", out error);
            }

            var roundedWidth = Math.Round(rawWidth, MidpointRounding.AwayFromZero);
            var roundedHeight = Math.Round(rawHeight, MidpointRounding.AwayFromZero);

            if (roundedWidth < MinDimension || roundedHeight < MinDimension)
            {
                return Fail(
                    $"缩放后目标尺寸 ({roundedWidth.ToString("0", CultureInfo.InvariantCulture)}x{roundedHeight.ToString("0", CultureInfo.InvariantCulture)}) 小于最小允许值 {MinDimension}x{MinDimension} 像素。",
                    out error);
            }

            if (roundedWidth > MaxScaledDimension || roundedHeight > MaxScaledDimension)
            {
                return Fail(
                    $"缩放后目标尺寸 ({roundedWidth.ToString("0", CultureInfo.InvariantCulture)}x{roundedHeight.ToString("0", CultureInfo.InvariantCulture)}) 超过最大边长上限 {MaxScaledDimension} 像素。",
                    out error);
            }

            targetWidth = (int)roundedWidth;
            targetHeight = (int)roundedHeight;
        }
        else
        {
            if (parameters.Width < MinDimension || parameters.Width > MaxFixedDimension ||
                parameters.Height < MinDimension || parameters.Height > MaxFixedDimension)
            {
                return Fail($"固定目标尺寸必须在 {MinDimension}-{MaxFixedDimension} 像素范围内。", out error);
            }

            targetWidth = parameters.Width;
            targetHeight = parameters.Height;
        }

        var totalPixels = (long)targetWidth * targetHeight;
        if (totalPixels <= 0 || totalPixels > MaxTotalPixels)
        {
            return Fail($"目标图像总像素数 ({totalPixels}) 超过安全上限 {MaxTotalPixels}。", out error);
        }

        target = new ImageResizeTargetDimensions(targetWidth, targetHeight, totalPixels);
        return true;
    }

    public static bool TryNormalizeImageInputKey(
        Dictionary<string, object>? inputs,
        out bool hasImageEntry,
        out string error)
    {
        hasImageEntry = false;
        error = string.Empty;
        if (inputs is null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;
        foreach (var entry in inputs)
        {
            if (!string.Equals(entry.Key, "Image", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                return Fail("输入字典存在多个仅大小写不同的 'Image' 键。", out error);
            }

            matchedKey = entry.Key;
            matchedValue = entry.Value;
        }

        if (matchedKey is null)
        {
            return true;
        }

        hasImageEntry = true;
        if (!string.Equals(matchedKey, "Image", StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs["Image"] = matchedValue!;
        }

        return true;
    }

    private static bool TryBuildUniqueParameterMap(
        Operator @operator,
        out Dictionary<string, object?> paramMap,
        out string error)
    {
        paramMap = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        error = string.Empty;
        if (@operator.Parameters is null)
        {
            return true;
        }

        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            var key = parameter.Name.Trim();
            if (paramMap.ContainsKey(key))
            {
                return Fail($"检测到重复参数名 '{key}'。", out error);
            }

            paramMap[key] = parameter.Value;
        }

        return true;
    }

    private static bool TryResolveInterpolation(
        Dictionary<string, object?> paramMap,
        out ImageResizeInterpolation interpolation,
        out string normalized,
        out string error)
    {
        interpolation = ImageResizeInterpolation.Linear;
        normalized = DefaultInterpolation;
        error = string.Empty;

        if (!paramMap.TryGetValue("Interpolation", out var raw) || raw is null)
        {
            return true;
        }

        string? text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

        if (!TryExtractOptionToken(text, out var token))
        {
            return Fail($"Interpolation 必须是有效的插值算法名称（Nearest/Linear/Cubic/Area/Lanczos4），当前为 '{text}'。", out error);
        }

        switch (token.ToLowerInvariant())
        {
            case "nearest":
                interpolation = ImageResizeInterpolation.Nearest;
                normalized = "Nearest";
                return true;
            case "linear":
                interpolation = ImageResizeInterpolation.Linear;
                normalized = "Linear";
                return true;
            case "cubic":
                interpolation = ImageResizeInterpolation.Cubic;
                normalized = "Cubic";
                return true;
            case "area":
                interpolation = ImageResizeInterpolation.Area;
                normalized = "Area";
                return true;
            case "lanczos4":
                interpolation = ImageResizeInterpolation.Lanczos4;
                normalized = "Lanczos4";
                return true;
            default:
                return Fail($"不支持的插值算法 '{text}'。允许值：Nearest、Linear、Cubic、Area、Lanczos4。", out error);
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

    private static bool TryReadStrictBoolParam(
        Dictionary<string, object?> paramMap,
        string name,
        bool defaultValue,
        out bool value)
    {
        value = defaultValue;
        if (!paramMap.TryGetValue(name, out var raw) || raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return bool.TryParse(je.GetString()?.Trim(), out value);
            case string s:
                return bool.TryParse(s.Trim(), out value);
            default:
                return false;
        }
    }

    private static bool TryReadStrictIntParam(
        Dictionary<string, object?> paramMap,
        string name,
        int defaultValue,
        out int value)
    {
        value = defaultValue;
        if (!paramMap.TryGetValue(name, out var raw) || raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case bool:
                return false;
            case int i:
                value = i;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                return je.TryGetInt32(out value);
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return int.TryParse(je.GetString(), StrictIntStyles, CultureInfo.InvariantCulture, out value);
            case string str:
                return int.TryParse(str, StrictIntStyles, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    private static bool TryReadStrictDoubleParam(
        Dictionary<string, object?> paramMap,
        string name,
        double defaultValue,
        out double value)
    {
        value = defaultValue;
        if (!paramMap.TryGetValue(name, out var raw) || raw is null)
        {
            return true;
        }

        switch (raw)
        {
            case bool:
                return false;
            case double d when double.IsFinite(d):
                value = d;
                return true;
            case float f when float.IsFinite(f):
                value = f;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s:
                value = s;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui:
                value = ui;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd) && double.IsFinite(jd):
                value = jd;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                return TryParseStrictDoubleString(je.GetString(), out value);
            case string str:
                return TryParseStrictDoubleString(str, out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleString(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (!double.TryParse(text, StrictFloatStyles, CultureInfo.InvariantCulture, out var parsed) ||
            !double.IsFinite(parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class ImageResizeImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllDepths =
    [
        ImageResizeCore.DepthCv8U,
        ImageResizeCore.DepthCv8S,
        ImageResizeCore.DepthCv16U,
        ImageResizeCore.DepthCv16S,
        ImageResizeCore.DepthCv32S,
        ImageResizeCore.DepthCv32F,
        ImageResizeCore.DepthCv64F
    ];

    private static readonly string[] AdmittedDepths =
    [
        ImageResizeCore.DepthCv8U,
        ImageResizeCore.DepthCv16U,
        ImageResizeCore.DepthCv16S,
        ImageResizeCore.DepthCv32F,
        ImageResizeCore.DepthCv64F
    ];

    private static readonly string[] RejectedDepths =
    [
        ImageResizeCore.DepthCv8S,
        ImageResizeCore.DepthCv32S
    ];

    private static readonly int[] AdmittedChannels = [1, 3, 4];
    private static readonly int[] RejectedChannels = [2];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Cv2.Resize natively resamples 1/3/4-channel images across 8U, 16U, 16S, 32F, and 64F while preserving depth and channel count.",
            (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve admitted source numeric domain without implicit depth scaling; floating outputs are checked for finite values after resampling.",
            "E2_EXECUTABLE_PROBE",
            ImageResizeCore.NonFiniteInputFailureCode,
            depth => ImageResizeCore.IsFloatingDepth(depth)
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            AdmittedChannels,
            "Cv2.Resize contract rejects CV_8S and CV_32S depths.",
            ImageResizeCore.DepthUnsupportedFailureCode,
            "E2_EXECUTABLE_PROBE"));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AllDepths,
            RejectedChannels,
            "Cv2.Resize contract rejects 2-channel images; only 1, 3, or 4 channels are admitted.",
            ImageResizeCore.ChannelsUnsupportedFailureCode,
            "E2_EXECUTABLE_PROBE"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits native OpenCvSharp Cv2.Resize depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3, and 4 channels.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Preserve admitted source numeric domain without implicit depth scaling; reject non-finite floating inputs and overshoot outputs.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            ImageResizeCore.DepthUnsupportedFailureCode,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
