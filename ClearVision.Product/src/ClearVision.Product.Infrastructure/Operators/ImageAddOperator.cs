// ImageAddOperator.cs
// 图像加法算子 - 双图像对齐与饱和/有限值门禁线性加权叠加（核心参数/规则/交集规划/契约委托给 ImageAddCore）
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像加法算子 - 图像叠加/合并
/// 【第三优先级】图像预处理算子扩展
/// </summary>
[OperatorMeta(
    DisplayName = "图像加法",
    Description = "两幅图像叠加/合并",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "add",
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(ImageAddImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageAddCore))]
[OperatorGenerationDependency(typeof(ImageAddImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorParameterRule(
    "OffsetX",
    DisabledWhenAll = new[] { "SizeMismatchPolicy!=AnchorPaste" },
    HiddenWhenAll = new[] { "SizeMismatchPolicy!=AnchorPaste" },
    IgnoredWhenAll = new[] { "SizeMismatchPolicy!=AnchorPaste" },
    ReasonCode = ImageAddCore.AnchorOffsetRuleReasonCode)]
[OperatorParameterRule(
    "OffsetY",
    DisabledWhenAll = new[] { "SizeMismatchPolicy!=AnchorPaste" },
    HiddenWhenAll = new[] { "SizeMismatchPolicy!=AnchorPaste" },
    IgnoredWhenAll = new[] { "SizeMismatchPolicy!=AnchorPaste" },
    ReasonCode = ImageAddCore.AnchorOffsetRuleReasonCode)]
[AlgorithmInfo(
    Name = "双图像对齐与线性加权叠加",
    CoreApi = "ImageAddCore.TryResolveParameters / ImageAddCore.ComputeAlignmentPlan / Cv2.CheckRange / Cv2.CvtColor / Cv2.Split / Cv2.Merge / Mat.ConvertTo / Cv2.Resize / Cv2.AddWeighted",
    ImplementationStrategy = "以 Image1 为基准分辨率、通道数（1/3/4）与位深（CV_8U/CV_16U/CV_32F/CV_64F），前置严格校验参数、条件参数物理隔离与浮点输入有限性，将 Image2 确定性对齐至 Image1 通道与位深（CV_64F 采用双精度 Split/Merge 与 0.114*B+0.587*G+0.299*R 线性亮度组合，避免 cvtColor 64F 异常），按 SizeMismatchPolicy 执行缩放、报错、左上角重叠区裁剪或支持正负偏移与完全出界零交集降级的锚点粘贴后，显式指定 Image1 位深调用 Cv2.AddWeighted 并经输出有限性门禁返回合成图像。",
    TimeComplexity = "O(W_1×H_1×C_1)",
    TypicalLatency = "常规百万像素图像叠加耗时约 1~4 毫秒（若触发跨尺寸 Resize 或位深/通道转换则略增）",
    SpaceComplexity = "O(W_1×H_1×C_1)",
    SuitableUseCases = new[] { "多光源或多曝光采集图像的线性亮度补偿叠加与特征增强合并", "将局部掩膜、标记图层或辅助纹理按指定正负偏移坐标（AnchorPaste，支持同尺寸与不同尺寸及边界安全裁剪）叠加至基准画布" },
    UnsuitableUseCases = new[] { "需要保留超出无符号整型位深上限溢出的累积（8U/16U 位深下 AddWeighted 会做饱和截断，需无截断浮点累积请以 CV_32F/CV_64F 作为 Image1）", "存在未配准几何旋转或视差的双相机图像直接叠加（会产生重影，需先做几何变换或拼接配准）" },
    KnownLimitations = new[] { "输出图像的分辨率、通道数与位深始终以 Image1 为基准；AnchorPaste 模式下图像2完全移出画布边界时平滑退化为与全零对齐矩阵叠加（保留 saturate(Image1×Scale1 + Offset)）", "通道自动对齐仅支持 1、3、4 通道且位深为 CV_8U、CV_16U、CV_32F、CV_64F 的输入图像，双通道与有符号整型位深将被准入契约直接拒绝" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image1", "图像1", PortDataType.Image, IsRequired = true, Description = "作为输出画布尺寸、通道数（1/3/4）与数值位深（8U/16U/32F/64F）基准的第一幅输入图像。")]
[InputPort("Image2", "图像2", PortDataType.Image, IsRequired = true, Description = "待与图像1叠加的第二幅输入图像，通道数（1/3/4）或位深（8U/16U/32F/64F）不一致时会自动向图像1确定性对齐。")]
[OutputPort("Image", "合成图像", PortDataType.Image, Description = "按 dst = saturate(Image1×Scale1 + Image2×Scale2 + Offset) 计算得到的合成图像，尺寸与类型同图像1。")]
[OperatorParam("Scale1", "图像1权重", "double", Description = "第一幅图像（Image1）的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。", DefaultValue = 1.0, Min = 0, Max = 10.0)]
[OperatorParam("Scale2", "图像2权重", "double", Description = "第二幅图像（Image2）对齐后的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。", DefaultValue = 1.0, Min = 0, Max = 10.0)]
[OperatorParam("Offset", "亮度偏移", "double", Description = "两幅图像加权求和后附加的全局标量亮度偏置值（范围 -255~255）。", DefaultValue = 0, Min = -255, Max = 255)]
[OperatorParam("SizeMismatchPolicy", "尺寸不一致策略", "enum", Description = "两图空间对齐策略：Resize 缩放图像2至图像1尺寸，Fail 尺寸不同时报错，Crop 取左上重叠区，AnchorPaste 按正负偏移安全裁剪粘贴。", DefaultValue = "Resize", Options = new[] { "Resize|缩放对齐", "Fail|严格报错", "Crop|重叠区裁剪", "AnchorPaste|锚点偏移粘贴" })]
[OperatorParam("OffsetX", "图像2偏移X", "int", Description = "策略为 AnchorPaste 时，图像2相对于图像1左上角原点的水平 X 偏移量（单位 px，正值向右，负值向左）。", DefaultValue = 0, Min = -100000, Max = 100000)]
[OperatorParam("OffsetY", "图像2偏移Y", "int", Description = "策略为 AnchorPaste 时，图像2相对于图像1左上角原点的垂直 Y 偏移量（单位 px，正值向下，负值向上）。", DefaultValue = 0, Min = -100000, Max = 100000)]
public class ImageAddOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageAdd;

    public ImageAddOperator(ILogger<ImageAddOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageAddCore.TryResolveInputEntries(
                inputs,
                out var image1Key,
                out var rawImage1,
                out var image2Key,
                out var rawImage2,
                out var inputEntryError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputEntryError));
        }

        // 规范化大小写非标准端口键（如 "image1" / "image2"），以便统一触发运行时图像契约校验与基类生命周期释放
        var hadNonCanonicalPortKey = false;
        if (inputs is not null)
        {
            if (!string.Equals(image1Key, "Image1", StringComparison.Ordinal))
            {
                inputs.Remove(image1Key);
                inputs["Image1"] = rawImage1!;
                hadNonCanonicalPortKey = true;
            }

            if (!string.Equals(image2Key, "Image2", StringComparison.Ordinal))
            {
                inputs.Remove(image2Key);
                inputs["Image2"] = rawImage2!;
                hadNonCanonicalPortKey = true;
            }
        }

        if (hadNonCanonicalPortKey &&
            !ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var runtimeContractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(runtimeContractError));
        }

        if (!TryGetInputImage(inputs, "Image1", out var image1Wrapper) || image1Wrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供第一幅输入图像(Image1)"));
        }

        if (!TryGetInputImage(inputs, "Image2", out var image2Wrapper) || image2Wrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供第二幅输入图像(Image2)"));
        }

        if (!ImageAddCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var src1 = image1Wrapper.GetMat();
        var src2 = image2Wrapper.GetMat();
        if (src1.Empty() || src1.Rows <= 0 || src1.Cols <= 0 ||
            src2.Empty() || src2.Rows <= 0 || src2.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var depth1Name = ImageInputRuntimeContractEvaluator.ToDepthName(src1.Depth());
        if (!ImageAddCore.TryValidateImageLayout(depth1Name, src1.Channels(), "Image1", out var depth1, out _, out var layoutError1))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError1));
        }

        var depth2Name = ImageInputRuntimeContractEvaluator.ToDepthName(src2.Depth());
        if (!ImageAddCore.TryValidateImageLayout(depth2Name, src2.Channels(), "Image2", out var depth2, out _, out var layoutError2))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError2));
        }

        // 前置非有限浮点门禁：拦截 Image1 / Image2 中的 NaN 或 ±Infinity
        if (depth1 is ImageAddDepth.Cv32F or ImageAddDepth.Cv64F && !Cv2.CheckRange(src1, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{ImageAddCore.FailureCodeNonFiniteInput}: 输入端口 Image1 ({src1.Type()}) 包含 NaN 或 Infinity 非有限像素值。"));
        }

        if (depth2 is ImageAddDepth.Cv32F or ImageAddDepth.Cv64F && !Cv2.CheckRange(src2, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{ImageAddCore.FailureCodeNonFiniteInput}: 输入端口 Image2 ({src2.Type()}) 包含 NaN 或 Infinity 非有限像素值。"));
        }

        var alignmentPlan = ImageAddCore.ComputeAlignmentPlan(
            src1.Width,
            src1.Height,
            src2.Width,
            src2.Height,
            parameters);
        if (!alignmentPlan.IsSuccess)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(alignmentPlan.PolicyMessage));
        }

        Mat? ownedAligned2 = null;
        Mat? dst = null;
        try
        {
            Mat alignedViewForAdd;
            if (alignmentPlan.Kind == ImageAddAlignmentKind.DirectSameSize && src2.Type() == src1.Type())
            {
                alignedViewForAdd = src2;
            }
            else
            {
                if (!TryBuildAlignedSourceMat(
                        src1,
                        depth1,
                        src2,
                        depth2,
                        alignmentPlan,
                        out ownedAligned2,
                        out var alignError) ||
                    ownedAligned2 is null)
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(alignError));
                }

                alignedViewForAdd = ownedAligned2;
            }

            if (depth1 is ImageAddDepth.Cv32F or ImageAddDepth.Cv64F &&
                !ReferenceEquals(alignedViewForAdd, src2) &&
                !Cv2.CheckRange(alignedViewForAdd, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageAddCore.FailureCodeNonFiniteOutput}: Image2 向 Image1 ({src1.Type()}) 转换对齐后产生 NaN 或 Infinity 非有限值。"));
            }

            dst = new Mat();
            Cv2.AddWeighted(
                src1,
                parameters.Scale1,
                alignedViewForAdd,
                parameters.Scale2,
                parameters.Offset,
                dst,
                (int)src1.Depth());

            // 后置非有限浮点门禁：拦截如 1e308 * 2.0 或 3e38f * 2.0 线性叠加后的 ±Infinity / NaN 上溢
            if ((dst.Depth() == MatType.CV_32F || dst.Depth() == MatType.CV_64F) &&
                !Cv2.CheckRange(dst, quiet: true))
            {
                var overflowType = dst.Type();
                dst.Dispose();
                dst = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageAddCore.FailureCodeNonFiniteOutput}: 合成结果 ({overflowType}) 发生浮点溢出，包含 NaN 或 Infinity 非有限值。"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = dst;
            dst = null;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                { "Scale1", parameters.Scale1 },
                { "Scale2", parameters.Scale2 },
                { "Offset", parameters.Offset },
                { "SizeMismatchPolicy", alignmentPlan.AppliedPolicy },
                { "PolicyMessage", alignmentPlan.PolicyMessage },
                { "OffsetX", parameters.OffsetX },
                { "OffsetY", parameters.OffsetY }
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "ImageAdd execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"图像加法执行失败: {ex.Message}"));
        }
        finally
        {
            ownedAligned2?.Dispose();
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageAddCore.ValidateParameters(@operator);

    internal static string NormalizePolicy(string? policyRaw) =>
        ImageAddCore.NormalizePolicy(policyRaw);

    private static bool TryBuildAlignedSourceMat(
        Mat reference,
        ImageAddDepth referenceDepth,
        Mat source,
        ImageAddDepth sourceDepth,
        ImageAddAlignmentPlan plan,
        out Mat? aligned,
        out string error)
    {
        aligned = null;
        error = string.Empty;

        var targetType = reference.Type();
        var targetChannels = reference.Channels();

        switch (plan.Kind)
        {
            case ImageAddAlignmentKind.AnchorPasteZeroOverlap:
            {
                aligned = new Mat(reference.Rows, reference.Cols, targetType, Scalar.All(0));
                return true;
            }

            case ImageAddAlignmentKind.DirectSameSize:
            {
                return TryConvertMatToTargetType(
                    source,
                    sourceDepth,
                    referenceDepth,
                    targetChannels,
                    targetType,
                    out aligned,
                    out error);
            }

            case ImageAddAlignmentKind.ResizeToReference:
            {
                if (!TryConvertMatToTargetType(
                        source,
                        sourceDepth,
                        referenceDepth,
                        targetChannels,
                        targetType,
                        out var converted,
                        out error) ||
                    converted is null)
                {
                    return false;
                }

                using (converted)
                {
                    var resized = new Mat();
                    try
                    {
                        Cv2.Resize(converted, resized, reference.Size(), 0, 0, InterpolationFlags.Linear);
                        aligned = resized;
                        return true;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        resized.Dispose();
                        error = $"Failed to resize Image2 to reference canvas: {ex.Message}";
                        return false;
                    }
                }
            }

            case ImageAddAlignmentKind.CropTopLeftOverlap:
            case ImageAddAlignmentKind.AnchorPasteCopy:
            {
                var canvas = new Mat(reference.Rows, reference.Cols, targetType, Scalar.All(0));
                try
                {
                    var srcRect = new Rect(
                        plan.SourceRect.X,
                        plan.SourceRect.Y,
                        plan.SourceRect.Width,
                        plan.SourceRect.Height);
                    var dstRect = new Rect(
                        plan.DestinationRect.X,
                        plan.DestinationRect.Y,
                        plan.DestinationRect.Width,
                        plan.DestinationRect.Height);

                    using var srcRoi = new Mat(source, srcRect);
                    using var dstRoi = new Mat(canvas, dstRect);

                    if (srcRoi.Type() == targetType)
                    {
                        srcRoi.CopyTo(dstRoi);
                    }
                    else
                    {
                        if (!TryConvertMatToTargetType(
                                srcRoi,
                                sourceDepth,
                                referenceDepth,
                                targetChannels,
                                targetType,
                                out var convertedRoi,
                                out error) ||
                            convertedRoi is null)
                        {
                            canvas.Dispose();
                            return false;
                        }

                        using (convertedRoi)
                        {
                            convertedRoi.CopyTo(dstRoi);
                        }
                    }

                    aligned = canvas;
                    return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    canvas.Dispose();
                    error = $"Failed to align Image2 ROI onto reference canvas: {ex.Message}";
                    return false;
                }
            }

            default:
            {
                error = plan.PolicyMessage;
                return false;
            }
        }
    }

    private static bool TryConvertMatToTargetType(
        Mat source,
        ImageAddDepth sourceDepth,
        ImageAddDepth targetDepth,
        int targetChannels,
        MatType targetType,
        out Mat? converted,
        out string error)
    {
        converted = null;
        error = string.Empty;

        var sourceChannels = source.Channels();
        if (source.Type() == targetType)
        {
            converted = source.Clone();
            return true;
        }

        try
        {
            if (sourceChannels == targetChannels)
            {
                converted = ConvertDepthSafely(source, sourceDepth, targetDepth, targetType);
                return true;
            }

            if (sourceDepth == targetDepth)
            {
                var channelOnly = new Mat();
                try
                {
                    if (!TryConvertChannelsInSameDepth(source, sourceDepth, channelOnly, targetChannels))
                    {
                        channelOnly.Dispose();
                        error = $"Image channel mismatch is unsupported: Image1 channels={targetChannels}, Image2 channels={sourceChannels}.";
                        return false;
                    }

                    converted = channelOnly;
                    return true;
                }
                catch
                {
                    channelOnly.Dispose();
                    throw;
                }
            }

            if (ImageAddCore.ShouldConvertDepthBeforeChannels(sourceDepth, sourceChannels, targetDepth, targetChannels))
            {
                var intermediateType = MatType.MakeType(ToOpenCvDepth(targetDepth), sourceChannels);
                using var depthAdjusted = ConvertDepthSafely(source, sourceDepth, targetDepth, intermediateType);
                var finalMat = new Mat();
                try
                {
                    if (!TryConvertChannelsInSameDepth(depthAdjusted, targetDepth, finalMat, targetChannels))
                    {
                        finalMat.Dispose();
                        error = $"Image channel mismatch is unsupported: Image1 channels={targetChannels}, Image2 channels={sourceChannels}.";
                        return false;
                    }

                    converted = finalMat;
                    return true;
                }
                catch
                {
                    finalMat.Dispose();
                    throw;
                }
            }
            else
            {
                using var channelAdjusted = new Mat();
                if (!TryConvertChannelsInSameDepth(source, sourceDepth, channelAdjusted, targetChannels))
                {
                    error = $"Image channel mismatch is unsupported: Image1 channels={targetChannels}, Image2 channels={sourceChannels}.";
                    return false;
                }

                converted = ConvertDepthSafely(channelAdjusted, sourceDepth, targetDepth, targetType);
                return true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            converted?.Dispose();
            converted = null;
            error = $"Failed to align Image2 type/channels: {ex.Message}";
            return false;
        }
    }

    private static Mat ConvertDepthSafely(
        Mat source,
        ImageAddDepth sourceDepth,
        ImageAddDepth targetDepth,
        MatType targetType)
    {
        var dst = new Mat();
        try
        {
            // 防范 x86_64 SSE2 cvRound(_mm_cvtsd_si32) 在浮点幅值 > INT_MAX 时回绕至 0x80000000 导致无符号饱和错变为 0
            if (sourceDepth is ImageAddDepth.Cv32F or ImageAddDepth.Cv64F &&
                targetDepth is ImageAddDepth.Cv8U or ImageAddDepth.Cv16U)
            {
                var upperBound = targetDepth == ImageAddDepth.Cv8U
                    ? ImageAddCore.Uint8OpaqueAlpha
                    : ImageAddCore.Uint16OpaqueAlpha;
                using var clamped = new Mat();
                Cv2.Min(source, upperBound, clamped);
                Cv2.Max(clamped, 0.0, clamped);
                clamped.ConvertTo(dst, targetType);
                return dst;
            }

            source.ConvertTo(dst, targetType);
            return dst;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dst.Dispose();
            throw;
        }
    }

    private static bool TryConvertChannelsInSameDepth(
        Mat source,
        ImageAddDepth depth,
        Mat destination,
        int targetChannels)
    {
        var sourceChannels = source.Channels();
        if (sourceChannels == targetChannels)
        {
            source.CopyTo(destination);
            return true;
        }

        // OpenCV Cv2.CvtColor(GRAY<->BGR/BGRA) 仅支持 CV_8U / CV_16U / CV_32F，对 CV_64F 必须走无损双精度 Split/Merge 与线性亮度组合
        if (depth == ImageAddDepth.Cv64F)
        {
            return TryConvertChannelsCv64F(source, destination, targetChannels);
        }

        if (sourceChannels == 1 && targetChannels == 3)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.GRAY2BGR);
            return true;
        }

        if (sourceChannels == 1 && targetChannels == 4)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.GRAY2BGRA);
            return true;
        }

        if (sourceChannels == 3 && targetChannels == 1)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGR2GRAY);
            return true;
        }

        if (sourceChannels == 3 && targetChannels == 4)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGR2BGRA);
            return true;
        }

        if (sourceChannels == 4 && targetChannels == 3)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGRA2BGR);
            return true;
        }

        if (sourceChannels == 4 && targetChannels == 1)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGRA2GRAY);
            return true;
        }

        return false;
    }

    private static bool TryConvertChannelsCv64F(Mat source64, Mat destination64, int targetChannels)
    {
        var sourceChannels = source64.Channels();
        if (sourceChannels == 1 && targetChannels == 3)
        {
            Cv2.Merge(new[] { source64, source64, source64 }, destination64);
            return true;
        }

        if (sourceChannels == 1 && targetChannels == 4)
        {
            using var alpha64 = new Mat(
                source64.Rows,
                source64.Cols,
                MatType.CV_64FC1,
                Scalar.All(ImageAddCore.FloatOpaqueAlpha));
            Cv2.Merge(new[] { source64, source64, source64, alpha64 }, destination64);
            return true;
        }

        if (sourceChannels == 3 && targetChannels == 4)
        {
            Mat[]? bgr = null;
            try
            {
                Cv2.Split(source64, out bgr);
                using var alpha64 = new Mat(
                    source64.Rows,
                    source64.Cols,
                    MatType.CV_64FC1,
                    Scalar.All(ImageAddCore.FloatOpaqueAlpha));
                Cv2.Merge(new[] { bgr[0], bgr[1], bgr[2], alpha64 }, destination64);
                return true;
            }
            finally
            {
                DisposeMatArray(bgr);
            }
        }

        if (sourceChannels == 4 && targetChannels == 3)
        {
            Mat[]? bgra = null;
            try
            {
                Cv2.Split(source64, out bgra);
                Cv2.Merge(new[] { bgra[0], bgra[1], bgra[2] }, destination64);
                return true;
            }
            finally
            {
                DisposeMatArray(bgra);
            }
        }

        if ((sourceChannels == 3 || sourceChannels == 4) && targetChannels == 1)
        {
            Mat[]? channels = null;
            try
            {
                Cv2.Split(source64, out channels);
                using var bg64 = new Mat();
                Cv2.AddWeighted(
                    channels[0],
                    ImageAddCore.LuminanceBlueWeight,
                    channels[1],
                    ImageAddCore.LuminanceGreenWeight,
                    0.0,
                    bg64,
                    (int)MatType.CV_64F);
                Cv2.ScaleAdd(
                    channels[2],
                    ImageAddCore.LuminanceRedWeight,
                    bg64,
                    destination64);
                return true;
            }
            finally
            {
                DisposeMatArray(channels);
            }
        }

        return false;
    }

    private static MatType ToOpenCvDepth(ImageAddDepth depth) =>
        depth switch
        {
            ImageAddDepth.Cv8U => MatType.CV_8U,
            ImageAddDepth.Cv16U => MatType.CV_16U,
            ImageAddDepth.Cv32F => MatType.CV_32F,
            ImageAddDepth.Cv64F => MatType.CV_64F,
            _ => MatType.CV_8U
        };

    private static void DisposeMatArray(Mat[]? mats)
    {
        if (mats is null)
        {
            return;
        }

        foreach (var mat in mats)
        {
            mat?.Dispose();
        }
    }
}
