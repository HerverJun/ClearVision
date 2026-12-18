// ImageAddCore.cs
// 图像加法算子纯托管参数严格解析、条件参数物理隔离、矩形交集对齐规划、跨位深/跨通道参考计算与双端口图像契约（零 OpenCV 原生依赖）
// 作者：蘅芜君

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ImageAddSizeMismatchPolicy
{
    Resize = 0,
    Fail = 1,
    Crop = 2,
    AnchorPaste = 3
}

internal enum ImageAddDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2,
    Cv64F = 3
}

internal enum ImageAddAlignmentKind
{
    DirectSameSize = 0,
    ResizeToReference = 1,
    CropTopLeftOverlap = 2,
    AnchorPasteCopy = 3,
    AnchorPasteZeroOverlap = 4,
    FailMismatch = 5
}

internal readonly record struct ImageAddRect(int X, int Y, int Width, int Height);

internal readonly record struct ImageAddParameters(
    double Scale1,
    double Scale2,
    double Offset,
    ImageAddSizeMismatchPolicy Policy,
    string CanonicalPolicy,
    int OffsetX,
    int OffsetY);

internal readonly record struct ImageAddAlignmentPlan(
    bool IsSuccess,
    ImageAddAlignmentKind Kind,
    string AppliedPolicy,
    string PolicyMessage,
    ImageAddRect SourceRect,
    ImageAddRect DestinationRect);

internal static class ImageAddCore
{
    public const double DefaultScale1 = 1.0;
    public const double DefaultScale2 = 1.0;
    public const double MinScale = 0.0;
    public const double MaxScale = 10.0;

    public const double DefaultOffset = 0.0;
    public const double MinOffset = -255.0;
    public const double MaxOffset = 255.0;

    public const string DefaultSizeMismatchPolicy = "Resize";

    public const int DefaultAnchorOffset = 0;
    public const int MinAnchorOffset = -100000;
    public const int MaxAnchorOffset = 100000;

    public const string AnchorOffsetRuleReasonCode = "IMAGE_ADD_OFFSET_ONLY_IN_ANCHOR_PASTE";

    // OpenCV BGR2GRAY 标准连续浮点亮度线性组合权重：Y = 0.114 * B + 0.587 * G + 0.299 * R
    public const double LuminanceBlueWeight = 0.114;
    public const double LuminanceGreenWeight = 0.587;
    public const double LuminanceRedWeight = 0.299;

    public const double Uint8OpaqueAlpha = 255.0;
    public const double Uint16OpaqueAlpha = 65535.0;
    public const double FloatOpaqueAlpha = 1.0;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator? @operator,
        out ImageAddParameters parameters,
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
                "Scale1",
                DefaultScale1,
                MinScale,
                MaxScale,
                "图像1权重 Scale1",
                out var scale1,
                out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(
                @operator,
                "Scale2",
                DefaultScale2,
                MinScale,
                MaxScale,
                "图像2权重 Scale2",
                out var scale2,
                out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(
                @operator,
                "Offset",
                DefaultOffset,
                MinOffset,
                MaxOffset,
                "亮度偏移 Offset",
                out var offset,
                out error))
        {
            return false;
        }

        if (!TryReadSizeMismatchPolicy(@operator, out var policy, out var canonicalPolicy, out error))
        {
            return false;
        }

        // 条件参数物理隔离：当 SizeMismatchPolicy != AnchorPaste 时，绝不读取、绝不校验 OffsetX 与 OffsetY，固定为 0
        var offsetX = DefaultAnchorOffset;
        var offsetY = DefaultAnchorOffset;
        if (policy == ImageAddSizeMismatchPolicy.AnchorPaste)
        {
            if (!TryReadStrictIntParam(
                    @operator,
                    "OffsetX",
                    DefaultAnchorOffset,
                    MinAnchorOffset,
                    MaxAnchorOffset,
                    "图像2偏移X OffsetX",
                    out offsetX,
                    out error))
            {
                return false;
            }

            if (!TryReadStrictIntParam(
                    @operator,
                    "OffsetY",
                    DefaultAnchorOffset,
                    MinAnchorOffset,
                    MaxAnchorOffset,
                    "图像2偏移Y OffsetY",
                    out offsetY,
                    out error))
            {
                return false;
            }
        }

        parameters = new ImageAddParameters(
            NormalizeZero(scale1),
            NormalizeZero(scale2),
            NormalizeZero(offset),
            policy,
            canonicalPolicy,
            offsetX,
            offsetY);
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// 兼容规范化策略字符串（保留 CropToOverlap -> Crop 历史别名映射及 "token|label" 前缀提取）。
    /// 注意：正式参数校验 TryResolveParameters / ValidateParameters 仅准入 4 种正式策略 Resize / Fail / Crop / AnchorPaste。
    /// </summary>
    public static string NormalizePolicy(string? policyRaw)
    {
        if (string.IsNullOrWhiteSpace(policyRaw))
        {
            return DefaultSizeMismatchPolicy;
        }

        if (TryExtractPolicyToken(policyRaw, out var token))
        {
            if (token.Equals("Resize", StringComparison.OrdinalIgnoreCase))
            {
                return "Resize";
            }

            if (token.Equals("Fail", StringComparison.OrdinalIgnoreCase))
            {
                return "Fail";
            }

            if (token.Equals("Crop", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("CropToOverlap", StringComparison.OrdinalIgnoreCase))
            {
                return "Crop";
            }

            if (token.Equals("AnchorPaste", StringComparison.OrdinalIgnoreCase))
            {
                return "AnchorPaste";
            }
        }

        return policyRaw.Trim();
    }

    public static bool TryParseFormalPolicy(
        string? policyRaw,
        out ImageAddSizeMismatchPolicy policy,
        out string canonicalPolicy)
    {
        policy = ImageAddSizeMismatchPolicy.Resize;
        canonicalPolicy = string.Empty;

        if (!TryExtractPolicyToken(policyRaw, out var token))
        {
            return false;
        }

        if (token.Equals("Resize", StringComparison.OrdinalIgnoreCase))
        {
            policy = ImageAddSizeMismatchPolicy.Resize;
            canonicalPolicy = "Resize";
            return true;
        }

        if (token.Equals("Fail", StringComparison.OrdinalIgnoreCase))
        {
            policy = ImageAddSizeMismatchPolicy.Fail;
            canonicalPolicy = "Fail";
            return true;
        }

        if (token.Equals("Crop", StringComparison.OrdinalIgnoreCase))
        {
            policy = ImageAddSizeMismatchPolicy.Crop;
            canonicalPolicy = "Crop";
            return true;
        }

        if (token.Equals("AnchorPaste", StringComparison.OrdinalIgnoreCase))
        {
            policy = ImageAddSizeMismatchPolicy.AnchorPaste;
            canonicalPolicy = "AnchorPaste";
            return true;
        }

        return false;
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
            error = "未提供第一幅输入图像(Image1)";
            return false;
        }

        // 先扫描两个端口是否存在大小写重复冲突键（例如同时传 "Image1" 和 "image1"），确保立即拒绝歧义输入
        if (HasDuplicatePortKey(inputs, "Image1", out error) ||
            HasDuplicatePortKey(inputs, "Image2", out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(
                inputs,
                "Image1",
                "未提供第一幅输入图像(Image1)",
                out image1Key,
                out rawImage1,
                out error))
        {
            return false;
        }

        if (!TryGetRequiredInputEntry(
                inputs,
                "Image2",
                "未提供第二幅输入图像(Image2)",
                out image2Key,
                out rawImage2,
                out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool TryGetRequiredInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string canonicalPortName,
        string missingErrorMessage,
        out string matchedKey,
        out object? rawValue,
        out string error)
    {
        matchedKey = string.Empty;
        rawValue = null;

        if (inputs is null)
        {
            error = missingErrorMessage;
            return false;
        }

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

    public static bool TryValidateImageLayout(
        string depthName,
        int channels,
        string portName,
        out ImageAddDepth depth,
        out string failureCode,
        out string error)
    {
        depth = ImageAddDepth.Cv8U;

        // 优先校验通道数：确保所有 C2 变体（含 CV_8SC2 / CV_16SC2 / CV_32SC2）与契约一致返回 IMAGE_CHANNELS_UNSUPPORTED
        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: Port '{portName}' only supports 1, 3, or 4 channels, but received {channels} channels (Depth={depthName}).";
            return false;
        }

        switch (depthName)
        {
            case DepthCv8U:
                depth = ImageAddDepth.Cv8U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv16U:
                depth = ImageAddDepth.Cv16U;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv32F:
                depth = ImageAddDepth.Cv32F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            case DepthCv64F:
                depth = ImageAddDepth.Cv64F;
                failureCode = string.Empty;
                error = string.Empty;
                return true;
            default:
                failureCode = FailureCodeDepthUnsupported;
                error = $"{FailureCodeDepthUnsupported}: Port '{portName}' only supports CV_8U, CV_16U, CV_32F, and CV_64F depths, but received '{depthName}'.";
                return false;
        }
    }

    public static string ToDepthName(ImageAddDepth depth) =>
        depth switch
        {
            ImageAddDepth.Cv8U => DepthCv8U,
            ImageAddDepth.Cv16U => DepthCv16U,
            ImageAddDepth.Cv32F => DepthCv32F,
            ImageAddDepth.Cv64F => DepthCv64F,
            _ => throw new ArgumentOutOfRangeException(nameof(depth), $"Unsupported ImageAddDepth: {depth}.")
        };

    public static double GetDefaultOpaqueAlphaForDepth(ImageAddDepth depth) =>
        depth switch
        {
            ImageAddDepth.Cv8U => Uint8OpaqueAlpha,
            ImageAddDepth.Cv16U => Uint16OpaqueAlpha,
            ImageAddDepth.Cv32F => FloatOpaqueAlpha,
            ImageAddDepth.Cv64F => FloatOpaqueAlpha,
            _ => throw new ArgumentOutOfRangeException(nameof(depth), $"Unsupported ImageAddDepth: {depth}.")
        };

    public static int GetDepthPrecisionRank(ImageAddDepth depth) =>
        depth switch
        {
            ImageAddDepth.Cv8U => 0,
            ImageAddDepth.Cv16U => 1,
            ImageAddDepth.Cv32F => 2,
            ImageAddDepth.Cv64F => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(depth), $"Unsupported ImageAddDepth: {depth}.")
        };

    /// <summary>
    /// 当源图像与目标基准图像的位深和通道数同时不同时，决定确定性对齐顺序：
    /// 1. 若目标为 4 通道（1->4 或 3->4 需合成不透明 Alpha 通道），先转至目标位深再补目标数值域的不透明 Alpha（8U=255, 16U=65535, 32F/64F=1.0）；
    /// 2. 若目标位深精度更高（如 8UC3 -> 64FC1），先提升位深再执行浮点亮度变换，消除 8U 整数量化损失；
    /// 3. 若目标位深精度更低且无需补 Alpha（如 64FC3 -> 8UC1），先在源高精度域完成通道归约再饱和转换至目标位深。
    /// </summary>
    public static bool ShouldConvertDepthBeforeChannels(
        ImageAddDepth sourceDepth,
        int sourceChannels,
        ImageAddDepth targetDepth,
        int targetChannels)
    {
        _ = sourceChannels;
        if (targetChannels == 4)
        {
            return true;
        }

        return GetDepthPrecisionRank(targetDepth) > GetDepthPrecisionRank(sourceDepth);
    }

    public static double ComputeLuminanceBgr(double blue, double green, double red) =>
        (LuminanceBlueWeight * blue) + (LuminanceGreenWeight * green) + (LuminanceRedWeight * red);

    /// <summary>
    /// 使用 long 整数算术计算双图像对齐与交集裁剪方案（防止 -int.MinValue 溢出，且支持同尺寸/跨尺寸 AnchorPaste 正负偏移与完全出界零交集安全降级）。
    /// </summary>
    public static ImageAddAlignmentPlan ComputeAlignmentPlan(
        int referenceWidth,
        int referenceHeight,
        int sourceWidth,
        int sourceHeight,
        ImageAddParameters parameters)
    {
        if (referenceWidth <= 0 || referenceHeight <= 0 || sourceWidth <= 0 || sourceHeight <= 0)
        {
            return new ImageAddAlignmentPlan(
                IsSuccess: false,
                Kind: ImageAddAlignmentKind.FailMismatch,
                AppliedPolicy: parameters.CanonicalPolicy,
                PolicyMessage: $"Invalid image dimensions: Image1={referenceWidth}x{referenceHeight}, Image2={sourceWidth}x{sourceHeight}.",
                SourceRect: default,
                DestinationRect: default);
        }

        if (parameters.Policy == ImageAddSizeMismatchPolicy.AnchorPaste)
        {
            var refW = (long)referenceWidth;
            var refH = (long)referenceHeight;
            var srcW = (long)sourceWidth;
            var srcH = (long)sourceHeight;
            var offX = (long)parameters.OffsetX;
            var offY = (long)parameters.OffsetY;

            var interLeft = Math.Max(0L, offX);
            var interTop = Math.Max(0L, offY);
            var interRight = Math.Min(refW, offX + srcW);
            var interBottom = Math.Min(refH, offY + srcH);

            var copyWidth = interRight - interLeft;
            var copyHeight = interBottom - interTop;

            if (copyWidth <= 0L || copyHeight <= 0L)
            {
                return new ImageAddAlignmentPlan(
                    IsSuccess: true,
                    Kind: ImageAddAlignmentKind.AnchorPasteZeroOverlap,
                    AppliedPolicy: "AnchorPaste",
                    PolicyMessage: $"Image2 has zero overlap with Image1 canvas ({referenceWidth}x{referenceHeight}) after offset ({parameters.OffsetX},{parameters.OffsetY}); aligned canvas filled with zeros.",
                    SourceRect: default,
                    DestinationRect: default);
            }

            var srcLeft = interLeft - offX;
            var srcTop = interTop - offY;
            var w = (int)copyWidth;
            var h = (int)copyHeight;

            return new ImageAddAlignmentPlan(
                IsSuccess: true,
                Kind: ImageAddAlignmentKind.AnchorPasteCopy,
                AppliedPolicy: "AnchorPaste",
                PolicyMessage: $"Image2 pasted with offset ({parameters.OffsetX},{parameters.OffsetY}), copied region {w}x{h}.",
                SourceRect: new ImageAddRect((int)srcLeft, (int)srcTop, w, h),
                DestinationRect: new ImageAddRect((int)interLeft, (int)interTop, w, h));
        }

        if (referenceWidth == sourceWidth && referenceHeight == sourceHeight)
        {
            var fullRect = new ImageAddRect(0, 0, referenceWidth, referenceHeight);
            return new ImageAddAlignmentPlan(
                IsSuccess: true,
                Kind: ImageAddAlignmentKind.DirectSameSize,
                AppliedPolicy: "SameSize",
                PolicyMessage: "Image sizes already match.",
                SourceRect: fullRect,
                DestinationRect: fullRect);
        }

        return parameters.Policy switch
        {
            ImageAddSizeMismatchPolicy.Resize => new ImageAddAlignmentPlan(
                IsSuccess: true,
                Kind: ImageAddAlignmentKind.ResizeToReference,
                AppliedPolicy: "Resize",
                PolicyMessage: $"Image2 resized from {sourceWidth}x{sourceHeight} to {referenceWidth}x{referenceHeight}.",
                SourceRect: new ImageAddRect(0, 0, sourceWidth, sourceHeight),
                DestinationRect: new ImageAddRect(0, 0, referenceWidth, referenceHeight)),

            ImageAddSizeMismatchPolicy.Fail => new ImageAddAlignmentPlan(
                IsSuccess: false,
                Kind: ImageAddAlignmentKind.FailMismatch,
                AppliedPolicy: "Fail",
                PolicyMessage: $"Image size mismatch: Image1={referenceWidth}x{referenceHeight}, Image2={sourceWidth}x{sourceHeight}. Set SizeMismatchPolicy to Resize/Crop/AnchorPaste.",
                SourceRect: default,
                DestinationRect: default),

            ImageAddSizeMismatchPolicy.Crop => CreateCropPlan(referenceWidth, referenceHeight, sourceWidth, sourceHeight),

            _ => new ImageAddAlignmentPlan(
                IsSuccess: false,
                Kind: ImageAddAlignmentKind.FailMismatch,
                AppliedPolicy: parameters.CanonicalPolicy,
                PolicyMessage: $"Unsupported SizeMismatchPolicy: {parameters.CanonicalPolicy}",
                SourceRect: default,
                DestinationRect: default)
        };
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
    /// 纯托管双图像通道/位深确定性对齐、空间对齐（含 Resize 双线性插值、Crop、AnchorPaste 交集与零交集全零背景）及饱和/有限值门禁加权叠加引擎。
    /// </summary>
    public static bool TryExecuteManaged(
        ReadOnlySpan<double> image1Buffer,
        int width1,
        int height1,
        ImageAddDepth depth1,
        int channels1,
        ReadOnlySpan<double> image2Buffer,
        int width2,
        int height2,
        ImageAddDepth depth2,
        int channels2,
        ImageAddParameters parameters,
        out double[]? outputBuffer,
        out ImageAddAlignmentPlan alignmentPlan,
        out string failureCode,
        out string error)
    {
        outputBuffer = null;
        alignmentPlan = default;
        failureCode = string.Empty;

        if (!TryValidateImageLayout(ToDepthName(depth1), channels1, "Image1", out _, out failureCode, out error) ||
            !TryValidateImageLayout(ToDepthName(depth2), channels2, "Image2", out _, out failureCode, out error))
        {
            return false;
        }

        if (!TryValidateBufferShape(image1Buffer.Length, width1, height1, channels1, "Image1", out error) ||
            !TryValidateBufferShape(image2Buffer.Length, width2, height2, channels2, "Image2", out error))
        {
            return false;
        }

        if (!TryValidateSamplesForDepth(image1Buffer, depth1, "Image1", out failureCode, out error) ||
            !TryValidateSamplesForDepth(image2Buffer, depth2, "Image2", out failureCode, out error))
        {
            return false;
        }

        alignmentPlan = ComputeAlignmentPlan(width1, height1, width2, height2, parameters);
        if (!alignmentPlan.IsSuccess)
        {
            error = alignmentPlan.PolicyMessage;
            return false;
        }

        var totalOutSamples = width1 * height1 * channels1;
        double[] aligned2;

        if (alignmentPlan.Kind == ImageAddAlignmentKind.AnchorPasteZeroOverlap)
        {
            aligned2 = new double[totalOutSamples];
        }
        else
        {
            if (!TryConvertBufferToTargetType(
                    image2Buffer,
                    width2,
                    height2,
                    depth2,
                    channels2,
                    depth1,
                    channels1,
                    out var converted2,
                    out failureCode,
                    out error) ||
                converted2 is null)
            {
                return false;
            }

            aligned2 = alignmentPlan.Kind switch
            {
                ImageAddAlignmentKind.DirectSameSize => converted2,
                ImageAddAlignmentKind.ResizeToReference => ResizeBilinear(converted2, width2, height2, width1, height1, channels1, depth1),
                ImageAddAlignmentKind.CropTopLeftOverlap or ImageAddAlignmentKind.AnchorPasteCopy =>
                    CopyRoiOntoZeroCanvas(converted2, width2, width1, height1, channels1, alignmentPlan.SourceRect, alignmentPlan.DestinationRect),
                _ => new double[totalOutSamples]
            };
        }

        var result = new double[totalOutSamples];
        for (var i = 0; i < totalOutSamples; i++)
        {
            var rawSum = (image1Buffer[i] * parameters.Scale1) + (aligned2[i] * parameters.Scale2) + parameters.Offset;
            switch (depth1)
            {
                case ImageAddDepth.Cv8U:
                    result[i] = SaturateToByte(rawSum);
                    break;
                case ImageAddDepth.Cv16U:
                    result[i] = SaturateToUInt16(rawSum);
                    break;
                case ImageAddDepth.Cv32F:
                {
                    var asFloat = (float)rawSum;
                    if (!float.IsFinite(asFloat))
                    {
                        failureCode = FailureCodeNonFiniteOutput;
                        error = $"{FailureCodeNonFiniteOutput}: ImageAdd CV_32F output overflowed to NaN or Infinity.";
                        return false;
                    }

                    result[i] = asFloat == 0.0f ? 0.0 : asFloat;
                    break;
                }
                case ImageAddDepth.Cv64F:
                {
                    if (!double.IsFinite(rawSum))
                    {
                        failureCode = FailureCodeNonFiniteOutput;
                        error = $"{FailureCodeNonFiniteOutput}: ImageAdd CV_64F output overflowed to NaN or Infinity.";
                        return false;
                    }

                    result[i] = rawSum == 0.0 ? 0.0 : rawSum;
                    break;
                }
            }
        }

        outputBuffer = result;
        error = string.Empty;
        return true;
    }

    private static ImageAddAlignmentPlan CreateCropPlan(
        int referenceWidth,
        int referenceHeight,
        int sourceWidth,
        int sourceHeight)
    {
        var overlapWidth = Math.Min(referenceWidth, sourceWidth);
        var overlapHeight = Math.Min(referenceHeight, sourceHeight);
        var rect = new ImageAddRect(0, 0, overlapWidth, overlapHeight);
        return new ImageAddAlignmentPlan(
            IsSuccess: true,
            Kind: ImageAddAlignmentKind.CropTopLeftOverlap,
            AppliedPolicy: "Crop",
            PolicyMessage: $"Image2 cropped to overlap region {overlapWidth}x{overlapHeight} (top-left anchor).",
            SourceRect: rect,
            DestinationRect: rect);
    }

    private static bool TryConvertBufferToTargetType(
        ReadOnlySpan<double> source,
        int width,
        int height,
        ImageAddDepth sourceDepth,
        int sourceChannels,
        ImageAddDepth targetDepth,
        int targetChannels,
        out double[]? converted,
        out string failureCode,
        out string error)
    {
        converted = null;
        failureCode = string.Empty;
        error = string.Empty;

        var pixelCount = width * height;
        if (sourceDepth == targetDepth && sourceChannels == targetChannels)
        {
            converted = source.ToArray();
            return true;
        }

        if (sourceChannels == targetChannels)
        {
            return TryCastDepthBuffer(source, targetDepth, out converted, out failureCode, out error);
        }

        if (sourceDepth == targetDepth)
        {
            converted = ConvertChannelsInDepth(source, pixelCount, sourceChannels, targetChannels, sourceDepth);
            return true;
        }

        if (ShouldConvertDepthBeforeChannels(sourceDepth, sourceChannels, targetDepth, targetChannels))
        {
            if (!TryCastDepthBuffer(source, targetDepth, out var depthFirst, out failureCode, out error) ||
                depthFirst is null)
            {
                return false;
            }

            converted = ConvertChannelsInDepth(depthFirst, pixelCount, sourceChannels, targetChannels, targetDepth);
            return true;
        }

        var channelsFirst = ConvertChannelsInDepth(source, pixelCount, sourceChannels, targetChannels, sourceDepth);
        return TryCastDepthBuffer(channelsFirst, targetDepth, out converted, out failureCode, out error);
    }

    private static double[] ConvertChannelsInDepth(
        ReadOnlySpan<double> source,
        int pixelCount,
        int sourceChannels,
        int targetChannels,
        ImageAddDepth workingDepth)
    {
        var dst = new double[pixelCount * targetChannels];
        var opaqueAlpha = GetDefaultOpaqueAlphaForDepth(workingDepth);

        for (var i = 0; i < pixelCount; i++)
        {
            var sIdx = i * sourceChannels;
            var dIdx = i * targetChannels;

            if (sourceChannels == 1 && targetChannels == 3)
            {
                var gray = source[sIdx];
                dst[dIdx] = gray;
                dst[dIdx + 1] = gray;
                dst[dIdx + 2] = gray;
            }
            else if (sourceChannels == 1 && targetChannels == 4)
            {
                var gray = source[sIdx];
                dst[dIdx] = gray;
                dst[dIdx + 1] = gray;
                dst[dIdx + 2] = gray;
                dst[dIdx + 3] = opaqueAlpha;
            }
            else if (sourceChannels == 3 && targetChannels == 4)
            {
                dst[dIdx] = source[sIdx];
                dst[dIdx + 1] = source[sIdx + 1];
                dst[dIdx + 2] = source[sIdx + 2];
                dst[dIdx + 3] = opaqueAlpha;
            }
            else if (sourceChannels == 4 && targetChannels == 3)
            {
                dst[dIdx] = source[sIdx];
                dst[dIdx + 1] = source[sIdx + 1];
                dst[dIdx + 2] = source[sIdx + 2];
            }
            else if ((sourceChannels == 3 || sourceChannels == 4) && targetChannels == 1)
            {
                var lum = ComputeLuminanceBgr(source[sIdx], source[sIdx + 1], source[sIdx + 2]);
                dst[dIdx] = QuantizeToWorkingDepth(lum, workingDepth);
            }
        }

        return dst;
    }

    private static double QuantizeToWorkingDepth(double value, ImageAddDepth depth) =>
        depth switch
        {
            ImageAddDepth.Cv8U => SaturateToByte(value),
            ImageAddDepth.Cv16U => SaturateToUInt16(value),
            ImageAddDepth.Cv32F => (float)value,
            ImageAddDepth.Cv64F => value,
            _ => value
        };

    private static bool TryCastDepthBuffer(
        ReadOnlySpan<double> source,
        ImageAddDepth targetDepth,
        out double[]? destination,
        out string failureCode,
        out string error)
    {
        destination = new double[source.Length];
        failureCode = string.Empty;
        error = string.Empty;

        for (var i = 0; i < source.Length; i++)
        {
            var v = source[i];
            switch (targetDepth)
            {
                case ImageAddDepth.Cv8U:
                    destination[i] = SaturateToByte(v);
                    break;
                case ImageAddDepth.Cv16U:
                    destination[i] = SaturateToUInt16(v);
                    break;
                case ImageAddDepth.Cv32F:
                {
                    var f = (float)v;
                    if (!float.IsFinite(f))
                    {
                        destination = null;
                        failureCode = FailureCodeNonFiniteOutput;
                        error = $"{FailureCodeNonFiniteOutput}: Aligned Image2 overflowed CV_32F finite range during depth conversion.";
                        return false;
                    }

                    destination[i] = f == 0.0f ? 0.0 : f;
                    break;
                }
                case ImageAddDepth.Cv64F:
                {
                    if (!double.IsFinite(v))
                    {
                        destination = null;
                        failureCode = FailureCodeNonFiniteOutput;
                        error = $"{FailureCodeNonFiniteOutput}: Aligned Image2 contains non-finite CV_64F value.";
                        return false;
                    }

                    destination[i] = v == 0.0 ? 0.0 : v;
                    break;
                }
            }
        }

        return true;
    }

    private static double[] CopyRoiOntoZeroCanvas(
        ReadOnlySpan<double> source,
        int sourceWidth,
        int destWidth,
        int destHeight,
        int channels,
        ImageAddRect srcRect,
        ImageAddRect dstRect)
    {
        var dst = new double[destWidth * destHeight * channels];
        var rowElements = srcRect.Width * channels;

        for (var r = 0; r < srcRect.Height; r++)
        {
            var srcOffset = (((srcRect.Y + r) * sourceWidth) + srcRect.X) * channels;
            var dstOffset = (((dstRect.Y + r) * destWidth) + dstRect.X) * channels;
            source.Slice(srcOffset, rowElements).CopyTo(dst.AsSpan(dstOffset, rowElements));
        }

        return dst;
    }

    private static double[] ResizeBilinear(
        ReadOnlySpan<double> source,
        int srcWidth,
        int srcHeight,
        int dstWidth,
        int dstHeight,
        int channels,
        ImageAddDepth depth)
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
                    dst[dstBase + c] = QuantizeToWorkingDepth(val, depth);
                }
            }
        }

        return dst;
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
        ImageAddDepth depth,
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
                case ImageAddDepth.Cv32F:
                    if (!double.IsFinite(v) || !float.IsFinite((float)v))
                    {
                        failureCode = FailureCodeNonFiniteInput;
                        error = $"{FailureCodeNonFiniteInput}: Port '{portName}' CV_32F input contains NaN or Infinity at sample index {i}.";
                        return false;
                    }

                    break;

                case ImageAddDepth.Cv64F:
                    if (!double.IsFinite(v))
                    {
                        failureCode = FailureCodeNonFiniteInput;
                        error = $"{FailureCodeNonFiniteInput}: Port '{portName}' CV_64F input contains NaN or Infinity at sample index {i}.";
                        return false;
                    }

                    break;

                case ImageAddDepth.Cv8U:
                    if (!double.IsFinite(v) || v < byte.MinValue || v > byte.MaxValue)
                    {
                        error = $"Port '{portName}' CV_8U sample {v.ToString(CultureInfo.InvariantCulture)} is outside [0, 255].";
                        return false;
                    }

                    break;

                case ImageAddDepth.Cv16U:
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

    private static bool TryReadSizeMismatchPolicy(
        Operator @operator,
        out ImageAddSizeMismatchPolicy policy,
        out string canonicalPolicy,
        out string error)
    {
        policy = ImageAddSizeMismatchPolicy.Resize;
        canonicalPolicy = DefaultSizeMismatchPolicy;

        if (!TryFindSingleParameter(@operator, "SizeMismatchPolicy", out var hasParam, out var rawValue, out error))
        {
            return false;
        }

        if (!hasParam || IsNullPayload(rawValue))
        {
            error = string.Empty;
            return true;
        }

        if (rawValue is ImageAddSizeMismatchPolicy enumVal && Enum.IsDefined(enumVal))
        {
            policy = enumVal;
            canonicalPolicy = enumVal.ToString();
            error = string.Empty;
            return true;
        }

        var rawString = rawValue switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

        if (rawString is not null && TryParseFormalPolicy(rawString, out policy, out canonicalPolicy))
        {
            error = string.Empty;
            return true;
        }

        error = "尺寸不一致策略 SizeMismatchPolicy 必须是 Resize / Fail / Crop / AnchorPaste。";
        return false;
    }

    private static bool TryExtractPolicyToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIndex = trimmed.IndexOf('|');
        if (pipeIndex < 0)
        {
            token = trimmed;
            return token.Length > 0;
        }

        if (pipeIndex == 0 || trimmed.IndexOf('|', pipeIndex + 1) >= 0)
        {
            return false;
        }

        var prefix = trimmed[..pipeIndex].Trim();
        var suffix = trimmed[(pipeIndex + 1)..].Trim();
        if (prefix.Length == 0 || suffix.Length == 0)
        {
            return false;
        }

        token = prefix;
        return true;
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

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        int min,
        int max,
        string displayLabel,
        out int value,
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

        if (!TryParseStrictInt(rawValue, out var parsed) || parsed < min || parsed > max)
        {
            error = $"{displayLabel} 必须在 [{min.ToString(CultureInfo.InvariantCulture)}, {max.ToString(CultureInfo.InvariantCulture)}] 范围内且为精确整数。";
            return false;
        }

        value = parsed;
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

        // NumberStyles.Float 不包含 AllowThousands，可严格拦截千分位与逗号小数区域污染
        var trimmed = rawString.Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
               double.IsFinite(result);
    }

    internal static bool TryParseStrictInt(object? rawValue, out int result)
    {
        result = default;
        switch (rawValue)
        {
            case null:
            case bool:
                return false;

            case int i:
                result = i;
                return true;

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

            case uint ui when ui <= int.MaxValue:
                result = (int)ui;
                return true;

            case long l when l is >= int.MinValue and <= int.MaxValue:
                result = (int)l;
                return true;

            case ulong ul when ul <= int.MaxValue:
                result = (int)ul;
                return true;

            case float f:
                return TryConvertExactIntegralDouble(f, out result);

            case double d:
                return TryConvertExactIntegralDouble(d, out result);

            case decimal dec when dec == decimal.Truncate(dec) && dec is >= int.MinValue and <= int.MaxValue:
                result = (int)dec;
                return true;

            case string str:
                return TryParseStrictIntString(str, out result);

            case JsonElement je:
                return je.ValueKind switch
                {
                    JsonValueKind.Number =>
                        (je.TryGetInt32(out result)) ||
                        (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out result)),
                    JsonValueKind.String => TryParseStrictIntString(je.GetString(), out result),
                    _ => false
                };

            default:
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? rawString, out int result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(rawString))
        {
            return false;
        }

        // 仅允许前导正负号与十进制数字，关闭 AllowThousands，并拒绝带小数点或指数的浮点字符串
        var trimmed = rawString.Trim();
        return int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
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

    private static bool AssignDouble(double source, out double target)
    {
        target = source;
        return true;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}

public sealed class ImageAddImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllStandardDepths =
        ["CV_8U", "CV_8S", "CV_16U", "CV_16S", "CV_32S", "CV_32F", "CV_64F"];

    private static readonly string[] AllowedDepths =
        ["CV_8U", "CV_16U", "CV_32F", "CV_64F"];

    private static readonly string[] RejectedSignedOrIntDepths =
        ["CV_8S", "CV_16S", "CV_32S"];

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
                    ? "Verified reference-canvas support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels on Image1."
                    : "Verified deterministic alignment support for CV_8U, CV_16U, CV_32F, and CV_64F with 1, 3, or 4 channels on Image2.",
                isReferencePort
                    ? "None; Image1 defines the reference resolution, channel count, and output bit depth."
                    : "Explicit 1/3/4 channel alignment (using double-precision split/merge and 0.114*B+0.587*G+0.299*R luminance on CV_64F without cvtColor) and direct value cast alignment toward Image1 depth.",
                "Output Image preserves Image1 exact resolution, channel count, and bit depth.",
                "Unsigned integer saturation on CV_8U/CV_16U and IEEE-754 finite linear weighted addition with pre/post finite range gates on CV_32F/CV_64F.",
                variants,
                "RejectNaNAndInfinityForFloatingVariants",
                ImageAddCore.FailureCodeDepthUnsupported,
                OperatorImageContractResolver.ContractVersion));
        }

        return contracts;
    }

    private static IReadOnlyList<ImageContractVariant> BuildExactVariantsForPort(bool isReferencePort)
    {
        var variants = new List<ImageContractVariant>(28);

        // 1. Allowed: CV_8U, CV_16U, CV_32F, CV_64F × C1/C3/C4 = 12 项
        foreach (var depth in AllowedDepths)
        {
            var isFloating = depth is ImageAddCore.DepthCv32F or ImageAddCore.DepthCv64F;
            var dynamicRangePolicy = DescribeDynamicRangePolicy(depth);

            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    isReferencePort
                        ? $"Reference canvas input {depth}C{ch} directly defines output spatial resolution, channel layout, and target bit depth."
                        : $"Secondary input {depth}C{ch} is deterministically aligned in channels (1/3/4), bit depth, and spatial policy toward Image1 before weighted addition.",
                    ImageContractAdmission.Allowed,
                    isReferencePort
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isReferencePort
                        ? "None"
                        : "Deterministic 1/3/4 channel alignment (CV_64F handled via Split/Merge and 0.114*B+0.587*G+0.299*R without cvtColor) and value-domain depth conversion toward Image1.",
                    isReferencePort
                        ? $"Output Image preserves {depth}C{ch} exact MatType."
                        : "Aligned to Image1 bit depth and channel count; final weighted sum outputs Image1 exact MatType.",
                    dynamicRangePolicy,
                    isFloating
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloating
                        ? ImageAddCore.FailureCodeNonFiniteInput
                        : ImageAddCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
        }

        // 2. Rejected C2: 全部 7 种标准位深 × C2 = 7 项，统一返回 IMAGE_CHANNELS_UNSUPPORTED
        foreach (var depth in AllStandardDepths)
        {
            variants.Add(CreateRejectedVariant(
                depth,
                2,
                $"Two-channel ({depth}C2) layout is unsupported for ImageAdd 1/3/4-channel alignment.",
                ImageAddCore.FailureCodeChannelsUnsupported));
        }

        // 3. Rejected 有符号整型位深: CV_8S, CV_16S, CV_32S × C1/C3/C4 = 9 项，统一返回 IMAGE_DEPTH_UNSUPPORTED
        foreach (var depth in RejectedSignedOrIntDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(CreateRejectedVariant(
                    depth,
                    ch,
                    $"Signed integer depth {depth}C{ch} is not supported by ImageAdd.",
                    ImageAddCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static string DescribeDynamicRangePolicy(string depth) =>
        depth switch
        {
            ImageAddCore.DepthCv8U => "8-bit unsigned [0, 255] linear domain with saturation arithmetic.",
            ImageAddCore.DepthCv16U => "16-bit unsigned [0, 65535] linear domain with saturation arithmetic.",
            ImageAddCore.DepthCv32F => "32-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates.",
            ImageAddCore.DepthCv64F => "64-bit IEEE-754 finite floating-point linear domain with pre- and post-addition finite range gates.",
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
            "No output; rejected before native weighted addition.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
