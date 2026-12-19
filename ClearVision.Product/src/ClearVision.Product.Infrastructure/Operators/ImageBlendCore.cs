// ImageBlendCore.cs
// 图像融合算子纯托管参数严格解析、双端口输入规范化、尺寸/类型契约规划、线性混合参考计算与 28 变体图像契约（零 OpenCV 原生依赖）
// 作者：蘅芜君

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageBlendDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2
}

internal enum ImageBlendAlignmentKind
{
    DirectSameSize = 0,
    ResizeForegroundToBackground = 1,
    FailMismatch = 2
}

internal readonly record struct ImageBlendParameters(
    double Alpha,
    double Beta,
    double Gamma);

internal readonly record struct ImageBlendAlignmentPlan(
    bool IsSuccess,
    ImageBlendAlignmentKind Kind,
    bool RequiresResize,
    int TargetWidth,
    int TargetHeight,
    string FailureCode,
    string Message);

internal static class ImageBlendCore
{
    public const string BackgroundPortName = "Background";
    public const string ForegroundPortName = "Foreground";

    public const double DefaultAlpha = 0.5;
    public const double DefaultBeta = 0.5;
    public const double DefaultGamma = 0.0;

    public const double MinWeight = 0.0;
    public const double MaxWeight = 1.0;
    public const double MinGamma = -255.0;
    public const double MaxGamma = 255.0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeTypeMismatch = "IMAGE_TYPE_MISMATCH";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out ImageBlendParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        if (!TryReadStrictDoubleParam(
                @operator,
                "Alpha",
                DefaultAlpha,
                MinWeight,
                MaxWeight,
                "背景权重(Alpha)",
                out var alpha,
                out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(
                @operator,
                "Beta",
                DefaultBeta,
                MinWeight,
                MaxWeight,
                "前景权重(Beta)",
                out var beta,
                out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(
                @operator,
                "Gamma",
                DefaultGamma,
                MinGamma,
                MaxGamma,
                "亮度偏移(Gamma)",
                out var gamma,
                out error))
        {
            return false;
        }

        parameters = new ImageBlendParameters(
            NormalizeZero(alpha),
            NormalizeZero(beta),
            NormalizeZero(gamma));
        error = string.Empty;
        return true;
    }

    public static bool TryResolveInputEntries(
        IReadOnlyDictionary<string, object>? inputs,
        out string backgroundKey,
        out object? rawBackground,
        out string foregroundKey,
        out object? rawForeground,
        out string error)
    {
        backgroundKey = string.Empty;
        rawBackground = null;
        foregroundKey = string.Empty;
        rawForeground = null;

        if (inputs is null)
        {
            error = "未提供背景图像(Background)";
            return false;
        }

        if (HasDuplicatePortKey(inputs, BackgroundPortName, out error) ||
            HasDuplicatePortKey(inputs, ForegroundPortName, out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(
                inputs,
                BackgroundPortName,
                "未提供背景图像(Background)",
                out backgroundKey,
                out rawBackground,
                out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(
                inputs,
                ForegroundPortName,
                "未提供前景图像(Foreground)",
                out foregroundKey,
                out rawForeground,
                out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryValidateImageLayout(
        string depthName,
        int channels,
        string portName,
        out ImageBlendDepth depth,
        out string failureCode,
        out string error)
    {
        depth = ImageBlendDepth.Cv8U;

        // 优先校验通道数：确保所有 C2 变体（含 CV_8SC2 / CV_16SC2 / CV_32SC2 / CV_64FC2）与契约一致返回 IMAGE_CHANNELS_UNSUPPORTED
        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: Port '{portName}' only supports 1, 3, or 4 channels, but received {channels} channels (Depth={depthName}).";
            return false;
        }

        switch (depthName)
        {
            case DepthCv8U:
                depth = ImageBlendDepth.Cv8U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv16U:
                depth = ImageBlendDepth.Cv16U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv32F:
                depth = ImageBlendDepth.Cv32F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: Port '{portName}' only supports CV_8U, CV_16U, and CV_32F depths, but received '{depthName}'.";
                return false;
        }
    }

    public static string ToDepthName(ImageBlendDepth depth) =>
        depth switch
        {
            ImageBlendDepth.Cv8U => DepthCv8U,
            ImageBlendDepth.Cv16U => DepthCv16U,
            ImageBlendDepth.Cv32F => DepthCv32F,
            _ => throw new ArgumentOutOfRangeException(nameof(depth), $"Unsupported ImageBlendDepth: {depth}.")
        };

    /// <summary>
    /// 确定性双图混合契约规划：
    /// 1. 背景与前景必须具备完全一致的位深与通道数（失败关闭，返回 IMAGE_TYPE_MISMATCH）；
    /// 2. 尺寸不同时按既有契约将前景双线性缩放对齐至背景尺寸（ResizeForegroundToBackground）。
    /// </summary>
    public static ImageBlendAlignmentPlan ComputeAlignmentPlan(
        int backgroundWidth,
        int backgroundHeight,
        ImageBlendDepth backgroundDepth,
        int backgroundChannels,
        int foregroundWidth,
        int foregroundHeight,
        ImageBlendDepth foregroundDepth,
        int foregroundChannels)
    {
        if (backgroundWidth <= 0 || backgroundHeight <= 0 || foregroundWidth <= 0 || foregroundHeight <= 0)
        {
            return new ImageBlendAlignmentPlan(
                IsSuccess: false,
                Kind: ImageBlendAlignmentKind.FailMismatch,
                RequiresResize: false,
                TargetWidth: 0,
                TargetHeight: 0,
                FailureCode: FailureCodeTypeMismatch,
                Message: $"Invalid image dimensions: Background={backgroundWidth}x{backgroundHeight}, Foreground={foregroundWidth}x{foregroundHeight}.");
        }

        if (backgroundDepth != foregroundDepth || backgroundChannels != foregroundChannels)
        {
            return new ImageBlendAlignmentPlan(
                IsSuccess: false,
                Kind: ImageBlendAlignmentKind.FailMismatch,
                RequiresResize: false,
                TargetWidth: backgroundWidth,
                TargetHeight: backgroundHeight,
                FailureCode: FailureCodeTypeMismatch,
                Message: $"{FailureCodeTypeMismatch}: Background ({ToDepthName(backgroundDepth)}C{backgroundChannels}) and Foreground ({ToDepthName(foregroundDepth)}C{foregroundChannels}) must have the same depth and channel count.");
        }

        if (backgroundWidth == foregroundWidth && backgroundHeight == foregroundHeight)
        {
            return new ImageBlendAlignmentPlan(
                IsSuccess: true,
                Kind: ImageBlendAlignmentKind.DirectSameSize,
                RequiresResize: false,
                TargetWidth: backgroundWidth,
                TargetHeight: backgroundHeight,
                FailureCode: string.Empty,
                Message: "Image sizes and types match.");
        }

        return new ImageBlendAlignmentPlan(
            IsSuccess: true,
            Kind: ImageBlendAlignmentKind.ResizeForegroundToBackground,
            RequiresResize: true,
            TargetWidth: backgroundWidth,
            TargetHeight: backgroundHeight,
            FailureCode: string.Empty,
            Message: $"Foreground resized from {foregroundWidth}x{foregroundHeight} to {backgroundWidth}x{backgroundHeight}.");
    }

    public static byte SaturateToByte(double value)
    {
        if (value <= byte.MinValue)
        {
            return byte.MinValue;
        }

        if (value >= byte.MaxValue)
        {
            return byte.MaxValue;
        }

        return (byte)Math.Round(value, MidpointRounding.ToEven);
    }

    public static ushort SaturateToUInt16(double value)
    {
        if (value <= ushort.MinValue)
        {
            return ushort.MinValue;
        }

        if (value >= ushort.MaxValue)
        {
            return ushort.MaxValue;
        }

        return (ushort)Math.Round(value, MidpointRounding.ToEven);
    }

    /// <summary>
    /// 纯托管线性加权融合参考计算引擎，用于零 OpenCV 单测验证饱和截断、跨尺寸双线性对齐与 CV_32F 溢出门禁。
    /// </summary>
    public static bool TryExecuteManaged(
        ReadOnlySpan<double> backgroundBuffer,
        int bgWidth,
        int bgHeight,
        ImageBlendDepth bgDepth,
        int bgChannels,
        ReadOnlySpan<double> foregroundBuffer,
        int fgWidth,
        int fgHeight,
        ImageBlendDepth fgDepth,
        int fgChannels,
        ImageBlendParameters parameters,
        out double[]? outputBuffer,
        out ImageBlendAlignmentPlan alignmentPlan,
        out string failureCode,
        out string error)
    {
        outputBuffer = null;
        alignmentPlan = default;
        failureCode = string.Empty;

        if (!TryValidateImageLayout(ToDepthName(bgDepth), bgChannels, BackgroundPortName, out _, out failureCode, out error) ||
            !TryValidateImageLayout(ToDepthName(fgDepth), fgChannels, ForegroundPortName, out _, out failureCode, out error))
        {
            return false;
        }

        if (!TryValidateBufferShape(backgroundBuffer.Length, bgWidth, bgHeight, bgChannels, BackgroundPortName, out error) ||
            !TryValidateBufferShape(foregroundBuffer.Length, fgWidth, fgHeight, fgChannels, ForegroundPortName, out error))
        {
            return false;
        }

        if (!TryValidateSamplesForDepth(backgroundBuffer, bgDepth, BackgroundPortName, out failureCode, out error) ||
            !TryValidateSamplesForDepth(foregroundBuffer, fgDepth, ForegroundPortName, out failureCode, out error))
        {
            return false;
        }

        alignmentPlan = ComputeAlignmentPlan(
            bgWidth,
            bgHeight,
            bgDepth,
            bgChannels,
            fgWidth,
            fgHeight,
            fgDepth,
            fgChannels);
        if (!alignmentPlan.IsSuccess)
        {
            failureCode = alignmentPlan.FailureCode;
            error = alignmentPlan.Message;
            return false;
        }

        var totalSamples = bgWidth * bgHeight * bgChannels;
        var alignedForeground = alignmentPlan.RequiresResize
            ? ResizeBilinear(foregroundBuffer, fgWidth, fgHeight, bgWidth, bgHeight, bgChannels, bgDepth)
            : foregroundBuffer.ToArray();

        var result = new double[totalSamples];
        for (var i = 0; i < totalSamples; i++)
        {
            var rawSum = (backgroundBuffer[i] * parameters.Alpha) + (alignedForeground[i] * parameters.Beta) + parameters.Gamma;
            switch (bgDepth)
            {
                case ImageBlendDepth.Cv8U:
                    result[i] = SaturateToByte(rawSum);
                    break;
                case ImageBlendDepth.Cv16U:
                    result[i] = SaturateToUInt16(rawSum);
                    break;
                case ImageBlendDepth.Cv32F:
                {
                    var asFloat = (float)rawSum;
                    if (!float.IsFinite(asFloat))
                    {
                        failureCode = FailureCodeNonFiniteOutput;
                        error = $"{FailureCodeNonFiniteOutput}: ImageBlend CV_32F output overflowed to NaN or Infinity.";
                        return false;
                    }

                    result[i] = asFloat == 0.0f ? 0.0 : asFloat;
                    break;
                }
            }
        }

        outputBuffer = result;
        error = string.Empty;
        return true;
    }

    internal static bool TryParseStrictFiniteDouble(object? rawValue, out double result)
    {
        result = default;
        switch (rawValue)
        {
            case null:
            case bool:
                return false;

            case double d when double.IsFinite(d):
                result = d;
                return true;

            case float f when float.IsFinite(f):
                result = f;
                return true;

            case decimal dec:
                result = (double)dec;
                return double.IsFinite(result);

            case sbyte sb:
                result = sb;
                return true;

            case byte b:
                result = b;
                return true;

            case short s:
                result = s;
                return true;

            case ushort us:
                result = us;
                return true;

            case int i:
                result = i;
                return true;

            case uint ui:
                result = ui;
                return true;

            case long l:
                result = l;
                return true;

            case ulong ul:
                result = ul;
                return true;

            case string str:
                return TryParseStrictDoubleString(str, out result);

            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.Number => je.TryGetDouble(out var jd) && double.IsFinite(jd) && AssignDouble(jd, out result),
                    JsonValueKind.String => TryParseStrictDoubleString(je.GetString(), out result),
                    _ => false
                };

            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleString(string? rawString, out double result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(rawString))
        {
            return false;
        }

        // NumberStyles.Float 不包含 AllowThousands，严格拦截千分位与逗号小数区域污染
        var trimmed = rawString.Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
               double.IsFinite(result);
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        double min,
        double max,
        string displayLabel,
        out double value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindSingleParameter(@operator, paramName, out var hasParam, out var rawValue, out error))
        {
            return false;
        }

        if (!hasParam || IsNullPayload(rawValue))
        {
            error = string.Empty;
            return true;
        }

        if (!TryParseStrictFiniteDouble(rawValue, out var parsed) || parsed < min || parsed > max)
        {
            error = $"{displayLabel} 必须在 [{min.ToString("0.0", CultureInfo.InvariantCulture)}, {max.ToString("0.0", CultureInfo.InvariantCulture)}] 范围内且为有限数值。";
            return false;
        }

        value = parsed;
        error = string.Empty;
        return true;
    }

    private static bool TryFindSingleParameter(
        Operator @operator,
        string paramName,
        out bool found,
        out object? rawValue,
        out string error)
    {
        found = false;
        rawValue = null;
        string? matchedName = null;

        foreach (var param in @operator.Parameters)
        {
            if (!string.Equals(param.Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedName is not null)
            {
                error = $"算子参数列表中存在大小写重复冲突的参数名 '{paramName}'（'{matchedName}' 与 '{param.Name}'）。";
                return false;
            }

            matchedName = param.Name;
            found = true;
            rawValue = param.Value;
        }

        error = string.Empty;
        return true;
    }

    private static bool HasDuplicatePortKey(
        IReadOnlyDictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        string? firstKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!string.Equals(key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (firstKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{firstKey}' 与 '{key}'）。";
                return true;
            }

            firstKey = key;
        }

        error = string.Empty;
        return false;
    }

    private static bool TryGetRequiredInputEntry(
        IReadOnlyDictionary<string, object> inputs,
        string canonicalPortName,
        string missingErrorMessage,
        out string matchedKey,
        out object? rawValue,
        out string error)
    {
        matchedKey = string.Empty;
        rawValue = null;

        string? foundKey = null;
        object? foundValue = null;
        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (foundKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{foundKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            foundKey = kvp.Key;
            foundValue = kvp.Value;
        }

        if (foundKey is null || IsNullPayload(foundValue))
        {
            error = missingErrorMessage;
            return false;
        }

        matchedKey = foundKey;
        rawValue = foundValue;
        error = string.Empty;
        return true;
    }

    private static bool TryValidateBufferShape(
        int bufferLength,
        int width,
        int height,
        int channels,
        string portName,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = $"Port '{portName}' dimensions must be positive, got {width}x{height}.";
            return false;
        }

        var expected = (long)width * height * channels;
        if (expected > int.MaxValue || bufferLength != (int)expected)
        {
            error = $"Port '{portName}' buffer length ({bufferLength}) does not match {width}*{height}*{channels}.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryValidateSamplesForDepth(
        ReadOnlySpan<double> samples,
        ImageBlendDepth depth,
        string portName,
        out string failureCode,
        out string error)
    {
        failureCode = string.Empty;
        error = string.Empty;

        for (var i = 0; i < samples.Length; i++)
        {
            var v = samples[i];
            switch (depth)
            {
                case ImageBlendDepth.Cv32F:
                    if (!double.IsFinite(v) || !float.IsFinite((float)v))
                    {
                        failureCode = FailureCodeNonFiniteInput;
                        error = $"{FailureCodeNonFiniteInput}: Port '{portName}' CV_32F input contains NaN or Infinity at sample index {i}.";
                        return false;
                    }

                    break;

                case ImageBlendDepth.Cv8U:
                    if (!double.IsFinite(v) || v < byte.MinValue || v > byte.MaxValue)
                    {
                        error = $"Port '{portName}' CV_8U sample {v.ToString(CultureInfo.InvariantCulture)} is outside [0, 255].";
                        return false;
                    }

                    break;

                case ImageBlendDepth.Cv16U:
                    if (!double.IsFinite(v) || v < ushort.MinValue || v > ushort.MaxValue)
                    {
                        error = $"Port '{portName}' CV_16U sample {v.ToString(CultureInfo.InvariantCulture)} is outside [0, 65535].";
                        return false;
                    }

                    break;
            }
        }

        return true;
    }

    private static double[] ResizeBilinear(
        ReadOnlySpan<double> source,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        int channels,
        ImageBlendDepth depth)
    {
        var dst = new double[dstWidth * dstHeight * channels];
        var scaleX = (double)srcWidth / dstWidth;
        var scaleY = (double)srcHeight / dstHeight;

        for (var dy = 0; dy < dstHeight; dy++)
        {
            var fy = ((dy + 0.5) * scaleY) - 0.5;
            var sy = (int)Math.Floor(fy);
            var wy = fy - sy;
            var sy0 = Math.Clamp(sy, 0, srcHeight - 1);
            var sy1 = Math.Clamp(sy + 1, 0, srcHeight - 1);

            for (var dx = 0; dx < dstWidth; dx++)
            {
                var fx = ((dx + 0.5) * scaleX) - 0.5;
                var sx = (int)Math.Floor(fx);
                var wx = fx - sx;
                var sx0 = Math.Clamp(sx, 0, srcWidth - 1);
                var sx1 = Math.Clamp(sx + 1, 0, srcWidth - 1);

                var dstBase = ((dy * dstWidth) + dx) * channels;
                var p00 = ((sy0 * srcWidth) + sx0) * channels;
                var p10 = ((sy0 * srcWidth) + sx1) * channels;
                var p01 = ((sy1 * srcWidth) + sx0) * channels;
                var p11 = ((sy1 * srcWidth) + sx1) * channels;

                for (var c = 0; c < channels; c++)
                {
                    var top = ((1.0 - wx) * source[p00 + c]) + (wx * source[p10 + c]);
                    var bottom = ((1.0 - wx) * source[p01 + c]) + (wx * source[p11 + c]);
                    var val = ((1.0 - wy) * top) + (wy * bottom);
                    dst[dstBase + c] = depth switch
                    {
                        ImageBlendDepth.Cv8U => SaturateToByte(val),
                        ImageBlendDepth.Cv16U => SaturateToUInt16(val),
                        ImageBlendDepth.Cv32F => (float)val,
                        _ => val
                    };
                }
            }
        }

        return dst;
    }

    private static bool AssignDouble(double source, out double target)
    {
        target = source;
        return true;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class ImageBlendImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllStandardDepths =
        ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];

    private static readonly string[] AllowedDepths =
        ["CV_8U", "CV_16U", "CV_32F"];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    private static readonly string[] DefaultPorts =
        [ImageBlendCore.BackgroundPortName, ImageBlendCore.ForegroundPortName];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        _ = operatorType;
        _ = lifecycle;

        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var contracts = new List<ImageInputContract>(ports.Count);

        foreach (var port in ports)
        {
            var isBackground = string.Equals(port, ImageBlendCore.BackgroundPortName, StringComparison.Ordinal);
            var variants = BuildExactVariantsForPort(isBackground);

            contracts.Add(new ImageInputContract(
                port,
                AllowedDepths,
                [1, 3, 4],
                AllowedDepths,
                isBackground
                    ? "Verified precision-preserving blending support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Background."
                    : "Verified precision-preserving blending support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Foreground (must match Background MatType).",
                isBackground
                    ? "None; Background defines the output resolution, channel count, and bit depth."
                    : "None; Foreground is resized with linear interpolation when spatial size differs, and must share the exact same depth and channel count as Background.",
                "Output Image preserves Background exact resolution, channel count, and bit depth.",
                "Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite linear weighted blending with pre/post finite range gates on CV_32F.",
                variants,
                "RejectNaNAndInfinityForFloatingVariants",
                ImageBlendCore.FailureCodeDepthUnsupported,
                OperatorImageContractResolver.ContractVersion));
        }

        return contracts;
    }

    private static IReadOnlyList<ImageContractVariant> BuildExactVariantsForPort(bool isBackground)
    {
        var variants = new List<ImageContractVariant>(28);

        // 1. Allowed: CV_8U, CV_16U, CV_32F × C1/C3/C4 = 9 项
        foreach (var depth in AllowedDepths)
        {
            var isFloating = depth == ImageBlendCore.DepthCv32F;
            var dynamicRangePolicy = DescribeDynamicRangePolicy(depth);

            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    isBackground
                        ? $"Background input {depth}C{ch} defines output resolution, channel count, and target bit depth."
                        : $"Foreground input {depth}C{ch} must match Background depth and channel count; resized to Background resolution when dimensions differ.",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "None",
                    $"Output Image preserves {depth}C{ch} exact MatType.",
                    dynamicRangePolicy,
                    isFloating
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloating
                        ? ImageBlendCore.FailureCodeNonFiniteInput
                        : ImageBlendCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
        }

        // 2. Rejected C2: 全部 7 种标准位深 × C2 = 7 项，统一返回 IMAGE_CHANNELS_UNSUPPORTED
        foreach (var depth in AllStandardDepths)
        {
            variants.Add(CreateRejectedVariant(
                depth,
                2,
                $"Two-channel ({depth}C2) layout is unsupported for ImageBlend.",
                ImageBlendCore.FailureCodeChannelsUnsupported));
        }

        // 3. Rejected 不支持位深: CV_8S, CV_16S, CV_32S, CV_64F × C1/C3/C4 = 12 项，统一返回 IMAGE_DEPTH_UNSUPPORTED
        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(CreateRejectedVariant(
                    depth,
                    ch,
                    $"Bit depth {depth}C{ch} is not supported by ImageBlend.",
                    ImageBlendCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static string DescribeDynamicRangePolicy(string depth) =>
        depth switch
        {
            ImageBlendCore.DepthCv8U => "8-bit unsigned [0, 255] linear domain with saturation arithmetic.",
            ImageBlendCore.DepthCv16U => "16-bit unsigned [0, 65535] linear domain with saturation arithmetic.",
            ImageBlendCore.DepthCv32F => "32-bit IEEE-754 finite floating-point linear domain with pre- and post-blend finite range gates.",
            _ => "Linear numeric domain."
        };

    private static ImageContractVariant CreateRejectedVariant(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before native weighted blending.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
