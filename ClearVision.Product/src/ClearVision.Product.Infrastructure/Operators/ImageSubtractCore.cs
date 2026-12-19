// ImageSubtractCore.cs
// 图像减法算子纯托管参数严格解析、双图布局对齐决策、无损高精度差分统计与双端口图像契约（零 OpenCV 原生依赖）
// 作者：蘅芜君

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageSubtractDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2
}

internal enum ImageSubtractAlignmentKind
{
    DirectSameSize = 0,
    ResizeToReference = 1,
    FailInvalid = 2
}

internal readonly record struct ImageSubtractParameters(bool AbsoluteDiff);

internal readonly record struct ImageSubtractStatistics(
    double MinDifference,
    double MaxDifference,
    double MeanDifference);

internal readonly record struct ImageSubtractLayoutDecision(
    bool IsSuccess,
    ImageSubtractAlignmentKind Kind,
    string FailureCode,
    string Message);

internal static class ImageSubtractCore
{
    public const bool DefaultAbsoluteDiff = true;

    // OpenCV BGR2GRAY / BGRA2GRAY 标准连续浮点亮度线性组合权重：Y = 0.114 * B + 0.587 * G + 0.299 * R
    public const double LuminanceBlueWeight = 0.114;
    public const double LuminanceGreenWeight = 0.587;
    public const double LuminanceRedWeight = 0.299;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";
    public const string FailureCodePairMismatch = "IMAGE_PAIR_MISMATCH";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out ImageSubtractParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        if (!TryReadStrictBoolParam(
                @operator,
                "AbsoluteDiff",
                DefaultAbsoluteDiff,
                "绝对差值模式 AbsoluteDiff",
                out var absoluteDiff,
                out error))
        {
            return false;
        }

        parameters = new ImageSubtractParameters(absoluteDiff);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveInputEntries(
        IReadOnlyDictionary<string, object>? inputs,
        out string image1Key,
        out object? rawImage1,
        out string image2Key,
        out object? rawImage2,
        out string error)
    {
        image1Key = string.Empty;
        rawImage1 = null;
        image2Key = string.Empty;
        rawImage2 = null;

        if (inputs is null)
        {
            error = "Image1 is required.";
            return false;
        }

        if (HasDuplicatePortKey(inputs, "Image1", out error) ||
            HasDuplicatePortKey(inputs, "Image2", out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(
                inputs,
                "Image1",
                "Image1 is required.",
                out image1Key,
                out rawImage1,
                out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(
                inputs,
                "Image2",
                "Image2 is required.",
                out image2Key,
                out rawImage2,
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
        out ImageSubtractDepth depth,
        out string failureCode,
        out string error)
    {
        depth = ImageSubtractDepth.Cv8U;

        // 优先校验通道数：确保所有 C2 变体与契约一致返回 IMAGE_CHANNELS_UNSUPPORTED
        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: Port '{portName}' only supports 1, 3, or 4 channels, but received {channels} channels (Depth={depthName}).";
            return false;
        }

        switch (depthName)
        {
            case DepthCv8U:
                depth = ImageSubtractDepth.Cv8U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv16U:
                depth = ImageSubtractDepth.Cv16U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv32F:
                depth = ImageSubtractDepth.Cv32F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: Port '{portName}' only supports CV_8U, CV_16U, and CV_32F depths, but received '{depthName}'.";
                return false;
        }
    }

    public static ImageSubtractLayoutDecision EvaluatePairLayout(
        string depth1Name,
        int channels1,
        int width1,
        int height1,
        string depth2Name,
        int channels2,
        int width2,
        int height2,
        out ImageSubtractDepth depth)
    {
        depth = ImageSubtractDepth.Cv8U;

        if (!TryValidateImageLayout(depth1Name, channels1, "Image1", out var depth1, out var code1, out var err1))
        {
            return new ImageSubtractLayoutDecision(false, ImageSubtractAlignmentKind.FailInvalid, code1, err1);
        }

        if (!TryValidateImageLayout(depth2Name, channels2, "Image2", out var depth2, out var code2, out var err2))
        {
            return new ImageSubtractLayoutDecision(false, ImageSubtractAlignmentKind.FailInvalid, code2, err2);
        }

        if (width1 <= 0 || height1 <= 0 || width2 <= 0 || height2 <= 0)
        {
            return new ImageSubtractLayoutDecision(
                false,
                ImageSubtractAlignmentKind.FailInvalid,
                FailureCodePairMismatch,
                $"Input image dimensions must be positive: Image1={width1}x{height1}, Image2={width2}x{height2}.");
        }

        if (depth1 != depth2)
        {
            return new ImageSubtractLayoutDecision(
                false,
                ImageSubtractAlignmentKind.FailInvalid,
                FailureCodePairMismatch,
                $"{FailureCodePairMismatch}: Image1 ({depth1Name}) and Image2 ({depth2Name}) must have identical bit depth.");
        }

        if (channels1 != channels2)
        {
            return new ImageSubtractLayoutDecision(
                false,
                ImageSubtractAlignmentKind.FailInvalid,
                FailureCodePairMismatch,
                $"{FailureCodePairMismatch}: Image1 ({channels1}ch) and Image2 ({channels2}ch) must have identical channel count.");
        }

        depth = depth1;
        if (width1 == width2 && height1 == height2)
        {
            return new ImageSubtractLayoutDecision(
                true,
                ImageSubtractAlignmentKind.DirectSameSize,
                string.Empty,
                "Image sizes already match.");
        }

        return new ImageSubtractLayoutDecision(
            true,
            ImageSubtractAlignmentKind.ResizeToReference,
            string.Empty,
            $"Image2 will be resized from {width2}x{height2} to {width1}x{height1}.");
    }

    public static string ToDepthName(ImageSubtractDepth depth) =>
        depth switch
        {
            ImageSubtractDepth.Cv8U => DepthCv8U,
            ImageSubtractDepth.Cv16U => DepthCv16U,
            ImageSubtractDepth.Cv32F => DepthCv32F,
            _ => throw new ArgumentOutOfRangeException(nameof(depth), $"Unsupported ImageSubtractDepth: {depth}.")
        };

    public static double ComputeLuminanceBgr(double blue, double green, double red) =>
        (LuminanceBlueWeight * blue) + (LuminanceGreenWeight * green) + (LuminanceRedWeight * red);

    public static bool ValidateFiniteStatistics(
        double minDifference,
        double maxDifference,
        double meanDifference,
        out string failureCode,
        out string error)
    {
        if (!double.IsFinite(minDifference) || !double.IsFinite(maxDifference) || !double.IsFinite(meanDifference))
        {
            failureCode = FailureCodeNonFiniteOutput;
            error = $"{FailureCodeNonFiniteOutput}: Difference statistics contain NaN or Infinity (Min={minDifference}, Max={maxDifference}, Mean={meanDifference}).";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 纯托管无损精度差分与全局灰度亮度统计参考实现（用于校验 8U/16U/32F × C1/C3/C4 饱和/绝对差分及 32F 溢出门禁）。
    /// </summary>
    public static bool TryComputeManagedStatistics(
        ReadOnlySpan<double> image1Samples,
        ReadOnlySpan<double> image2Samples,
        int width,
        int height,
        ImageSubtractDepth depth,
        int channels,
        bool absoluteDiff,
        out ImageSubtractStatistics statistics,
        out string failureCode,
        out string error)
    {
        statistics = default;
        failureCode = string.Empty;
        error = string.Empty;

        if (!TryValidateImageLayout(ToDepthName(depth), channels, "Image1", out _, out failureCode, out error))
        {
            return false;
        }

        if (width <= 0 || height <= 0)
        {
            failureCode = FailureCodePairMismatch;
            error = $"Image dimensions must be positive: {width}x{height}.";
            return false;
        }

        var expectedLength = (long)width * height * channels;
        if (expectedLength > int.MaxValue || image1Samples.Length != (int)expectedLength || image2Samples.Length != (int)expectedLength)
        {
            failureCode = FailureCodePairMismatch;
            error = $"Sample buffer lengths ({image1Samples.Length}, {image2Samples.Length}) do not match {width}*{height}*{channels}.";
            return false;
        }

        var pixelCount = width * height;
        var minVal = double.PositiveInfinity;
        var maxVal = double.NegativeInfinity;
        var sum = 0.0;
        var diffPixel = new double[channels];

        for (var p = 0; p < pixelCount; p++)
        {
            var baseIndex = p * channels;
            for (var c = 0; c < channels; c++)
            {
                var v1 = image1Samples[baseIndex + c];
                var v2 = image2Samples[baseIndex + c];

                if (!TryValidateSample(v1, depth, "Image1", baseIndex + c, out failureCode, out error) ||
                    !TryValidateSample(v2, depth, "Image2", baseIndex + c, out failureCode, out error))
                {
                    return false;
                }

                double diff;
                if (depth == ImageSubtractDepth.Cv32F)
                {
                    var f1 = (float)v1;
                    var f2 = (float)v2;
                    var fDiff = absoluteDiff ? MathF.Abs(f1 - f2) : (f1 - f2);
                    if (!float.IsFinite(fDiff))
                    {
                        failureCode = FailureCodeNonFiniteOutput;
                        error = $"{FailureCodeNonFiniteOutput}: CV_32F subtraction overflowed to NaN or Infinity at sample index {baseIndex + c}.";
                        return false;
                    }

                    diff = fDiff == 0.0f ? 0.0 : fDiff;
                }
                else
                {
                    var raw = absoluteDiff ? Math.Abs(v1 - v2) : Math.Max(0.0, v1 - v2);
                    diff = depth == ImageSubtractDepth.Cv8U
                        ? Math.Clamp(Math.Round(raw, MidpointRounding.ToEven), byte.MinValue, byte.MaxValue)
                        : Math.Clamp(Math.Round(raw, MidpointRounding.ToEven), ushort.MinValue, ushort.MaxValue);
                }

                diffPixel[c] = diff;
            }

            var scalar = channels == 1
                ? diffPixel[0]
                : ComputeLuminanceBgr(diffPixel[0], diffPixel[1], diffPixel[2]);

            if (!double.IsFinite(scalar))
            {
                failureCode = FailureCodeNonFiniteOutput;
                error = $"{FailureCodeNonFiniteOutput}: Difference luminance overflowed to NaN or Infinity at pixel index {p}.";
                return false;
            }

            if (scalar < minVal)
            {
                minVal = scalar;
            }

            if (scalar > maxVal)
            {
                maxVal = scalar;
            }

            sum += scalar;
        }

        var mean = sum / pixelCount;
        if (!ValidateFiniteStatistics(minVal, maxVal, mean, out failureCode, out error))
        {
            return false;
        }

        statistics = new ImageSubtractStatistics(
            NormalizeZero(minVal),
            NormalizeZero(maxVal),
            NormalizeZero(mean));
        return true;
    }

    internal static bool TryParseStrictBool(object? rawValue, out bool result)
    {
        result = false;
        switch (rawValue)
        {
            case bool b:
                result = b;
                return true;

            case string str:
                return TryParseStrictBoolString(str, out result);

            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.True => AssignBool(true, out result),
                    JsonValueKind.False => AssignBool(false, out result),
                    JsonValueKind.String => TryParseStrictBoolString(je.GetString(), out result),
                    _ => false
                };

            default:
                return false;
        }
    }

    private static bool TryParseStrictBoolString(string? rawString, out bool result)
    {
        result = false;
        if (string.IsNullOrWhiteSpace(rawString))
        {
            return false;
        }

        var trimmed = rawString.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        {
            result = false;
            return true;
        }

        return false;
    }

    private static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        string displayLabel,
        out bool value,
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

        if (!TryParseStrictBool(rawValue, out var parsed))
        {
            error = $"{displayLabel} 必须是布尔值 true 或 false，收到无效值。";
            return false;
        }

        value = parsed;
        error = string.Empty;
        return true;
    }

    private static bool TryValidateSample(
        double value,
        ImageSubtractDepth depth,
        string portName,
        int index,
        out string failureCode,
        out string error)
    {
        failureCode = string.Empty;
        error = string.Empty;

        switch (depth)
        {
            case ImageSubtractDepth.Cv32F:
                if (!double.IsFinite(value) || !float.IsFinite((float)value))
                {
                    failureCode = FailureCodeNonFiniteInput;
                    error = $"{FailureCodeNonFiniteInput}: Port '{portName}' CV_32F input contains NaN or Infinity at sample index {index}.";
                    return false;
                }

                return true;

            case ImageSubtractDepth.Cv8U:
                if (!double.IsFinite(value) || value < byte.MinValue || value > byte.MaxValue)
                {
                    failureCode = FailureCodePairMismatch;
                    error = $"Port '{portName}' CV_8U sample {value.ToString(CultureInfo.InvariantCulture)} is outside [0, 255].";
                    return false;
                }

                return true;

            case ImageSubtractDepth.Cv16U:
                if (!double.IsFinite(value) || value < ushort.MinValue || value > ushort.MaxValue)
                {
                    failureCode = FailureCodePairMismatch;
                    error = $"Port '{portName}' CV_16U sample {value.ToString(CultureInfo.InvariantCulture)} is outside [0, 65535].";
                    return false;
                }

                return true;

            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: Unsupported depth '{depth}'.";
                return false;
        }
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

    private static bool AssignBool(bool source, out bool target)
    {
        target = source;
        return true;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class ImageSubtractImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllStandardDepths =
        ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];

    private static readonly string[] AllowedDepths =
        ["CV_8U", "CV_16U", "CV_32F"];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    private static readonly string[] DefaultPorts = ["Image1", "Image2"];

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
            var isReferencePort = string.Equals(port, "Image1", StringComparison.Ordinal);
            var variants = BuildExactVariantsForPort(isReferencePort);

            contracts.Add(new ImageInputContract(
                port,
                AllowedDepths,
                [1, 3, 4],
                AllowedDepths,
                isReferencePort
                    ? "Verified reference-canvas support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Image1."
                    : "Verified matching-layout support for CV_8U, CV_16U, and CV_32F with 1, 3, or 4 channels on Image2 (bilinear resize when spatial size differs from Image1).",
                isReferencePort
                    ? "None; Image1 defines the output spatial resolution, channel count, and bit depth."
                    : "No implicit depth or channel conversion; Image2 must match Image1 depth and channel count. Only spatial dimensions resize toward Image1.",
                "Output Image preserves Image1 exact resolution, channel count, and bit depth; scalar difference statistics are computed in double precision for 16U/32F multi-channel inputs.",
                "Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite floating-point subtraction with pre- and post-subtraction finite range gates on CV_32F.",
                variants,
                "RejectNaNAndInfinityForFloatingVariants",
                ImageSubtractCore.FailureCodeDepthUnsupported,
                OperatorImageContractResolver.ContractVersion));
        }

        return contracts;
    }

    private static IReadOnlyList<ImageContractVariant> BuildExactVariantsForPort(bool isReferencePort)
    {
        var variants = new List<ImageContractVariant>(28);

        // 1. Allowed: CV_8U, CV_16U, CV_32F × C1/C3/C4 = 9 项
        foreach (var depth in AllowedDepths)
        {
            var isFloating = depth == ImageSubtractCore.DepthCv32F;
            var dynamicRangePolicy = DescribeDynamicRangePolicy(depth);

            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    isReferencePort
                        ? $"Reference input {depth}C{ch} defines output resolution, channel layout, and bit depth for subtraction."
                        : $"Secondary input {depth}C{ch} must match Image1 depth and channel count and is resized bilinearly to Image1 size when needed.",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "None",
                    $"Output Image preserves {depth}C{ch} exact MatType.",
                    dynamicRangePolicy,
                    isFloating
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloating
                        ? ImageSubtractCore.FailureCodeNonFiniteInput
                        : ImageSubtractCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
        }

        // 2. Rejected C2: 全部 7 种标准位深 × C2 = 7 项，统一返回 IMAGE_CHANNELS_UNSUPPORTED
        foreach (var depth in AllStandardDepths)
        {
            variants.Add(CreateRejectedVariant(
                depth,
                2,
                $"Two-channel ({depth}C2) layout is unsupported for ImageSubtract.",
                ImageSubtractCore.FailureCodeChannelsUnsupported));
        }

        // 3. Rejected 位深: CV_8S, CV_16S, CV_32S, CV_64F × C1/C3/C4 = 12 项，统一返回 IMAGE_DEPTH_UNSUPPORTED
        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(CreateRejectedVariant(
                    depth,
                    ch,
                    $"Bit depth {depth}C{ch} is not supported by ImageSubtract.",
                    ImageSubtractCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static string DescribeDynamicRangePolicy(string depth) =>
        depth switch
        {
            ImageSubtractCore.DepthCv8U => "8-bit unsigned [0, 255] linear domain with saturation subtraction when AbsoluteDiff=false and symmetric absolute difference when AbsoluteDiff=true.",
            ImageSubtractCore.DepthCv16U => "16-bit unsigned [0, 65535] linear domain with saturation subtraction when AbsoluteDiff=false and double-precision scalar statistics.",
            ImageSubtractCore.DepthCv32F => "32-bit IEEE-754 finite floating-point linear domain with pre- and post-subtraction finite range gates and double-precision scalar statistics.",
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
            "No output; rejected before native subtraction.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
