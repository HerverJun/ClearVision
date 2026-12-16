// ImageAddOperator.cs
// 图像加法算子 - 图像叠加// 功能实现合并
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
    IconName = "add"
)]
[AlgorithmInfo(
    Name = "双图像对齐与线性加权叠加",
    CoreApi = "Cv2.CvtColor / Mat.ConvertTo / Cv2.Resize / Cv2.AddWeighted",
    ImplementationStrategy = "以 Image1 为基准尺寸、通道与位深，自动将 Image2 转换对齐通道（1/3/4 通道互转）与位深，按 SizeMismatchPolicy 执行缩放、报错、左上角重叠区裁剪或带偏移锚点粘贴后，调用 Cv2.AddWeighted 计算饱和线性加权和。",
    TimeComplexity = "O(W_1×H_1×C_1)",
    TypicalLatency = "常规百万像素图像叠加耗时约 1~4 毫秒（若触发跨尺寸 Resize 或位深/通道转换则略增）",
    SpaceComplexity = "O(W_1×H_1×C_1)",
    SuitableUseCases = new[] { "多光源或多曝光采集图像的线性亮度补偿叠加与特征增强合并", "将局部掩膜、标记图层或辅助纹理按指定偏移坐标（AnchorPaste）叠加至基准画布" },
    UnsuitableUseCases = new[] { "需要保留超出位深上限溢出的无饱和高精度累积（整数位深下 AddWeighted 会做饱和截断，如 8U 截断至 255）", "存在未配准几何旋转或视差的双相机图像直接叠加（会产生重影，需先做几何变换或拼接配准）" },
    KnownLimitations = new[] { "输出图像的分辨率、通道数与位深始终以 Image1 为基准；尺寸相同时忽略偏移量直接叠加（仅尺寸不同且选 AnchorPaste 时应用 OffsetX/OffsetY）", "通道自动对齐仅支持 1、3、4 通道之间的转换，双通道（如复数频谱）与其他通道数混用会返回失败" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image1", "图像1", PortDataType.Image, IsRequired = true, Description = "作为输出画布尺寸、通道数（1/3/4）与数值位深基准的第一幅输入图像。")]
[InputPort("Image2", "图像2", PortDataType.Image, IsRequired = true, Description = "待与图像1叠加的第二幅输入图像，通道数（1/3/4）或位深不一致时会自动向图像1对齐。")]
[OutputPort("Image", "合成图像", PortDataType.Image, Description = "按 dst = saturate(Image1×Scale1 + Image2×Scale2 + Offset) 计算得到的合成图像，尺寸与类型同图像1。")]
[OperatorParam("Scale1", "图像1权重", "double", Description = "第一幅图像（Image1）的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。", DefaultValue = 1.0, Min = 0, Max = 10.0)]
[OperatorParam("Scale2", "图像2权重", "double", Description = "第二幅图像（Image2）对齐后的线性乘性权重系数（范围 0~10.0，1.0 表示原强度叠加）。", DefaultValue = 1.0, Min = 0, Max = 10.0)]
[OperatorParam("Offset", "亮度偏移", "double", Description = "两幅图像加权求和后附加的全局标量亮度偏置值（范围 -255~255）。", DefaultValue = 0, Min = -255, Max = 255)]
[OperatorParam("SizeMismatchPolicy", "尺寸不一致策略", "enum", Description = "两图宽高不一致时的对齐策略：Resize 缩放图像2至图像1尺寸，Fail 直接报错，Crop 取左上重叠区，AnchorPaste 按偏移粘贴。", DefaultValue = "Resize", Options = new[] { "Resize|缩放对齐", "Fail|严格报错", "Crop|重叠区裁剪", "AnchorPaste|锚点偏移粘贴" })]
[OperatorParam("OffsetX", "图像2偏移X", "int", Description = "尺寸不一致且策略为 AnchorPaste 时，图像2相对于图像1左上角原点的水平 X 偏移量（单位 px，正值向右）。", DefaultValue = 0, Min = -100000, Max = 100000)]
[OperatorParam("OffsetY", "图像2偏移Y", "int", Description = "尺寸不一致且策略为 AnchorPaste 时，图像2相对于图像1左上角原点的垂直 Y 偏移量（单位 px，正值向下）。", DefaultValue = 0, Min = -100000, Max = 100000)]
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
        // 获取两幅输入图像
        if (!TryGetInputImage(inputs, "Image1", out var image1Wrapper) || image1Wrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供第一幅输入图像(Image1)"));
        }

        if (!TryGetInputImage(inputs, "Image2", out var image2Wrapper) || image2Wrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供第二幅输入图像(Image2)"));
        }

        // 获取参数
        var scale1 = GetDoubleParam(@operator, "Scale1", 1.0, min: 0, max: 10.0);
        var scale2 = GetDoubleParam(@operator, "Scale2", 1.0, min: 0, max: 10.0);
        var offset = GetDoubleParam(@operator, "Offset", 0, min: -255, max: 255);
        var sizeMismatchPolicy = GetStringParam(@operator, "SizeMismatchPolicy", "Resize");
        var offsetX = GetIntParam(@operator, "OffsetX", 0, min: -100000, max: 100000);
        var offsetY = GetIntParam(@operator, "OffsetY", 0, min: -100000, max: 100000);

        var src1 = image1Wrapper.GetMat();
        var src2 = image2Wrapper.GetMat();

        if (src1.Empty() || src2.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (!TryPrepareAlignedImage(
                src1,
                src2,
                sizeMismatchPolicy,
                offsetX,
                offsetY,
                out var aligned2,
                out var appliedPolicy,
                out var policyMessage))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(policyMessage));
        }

        using var alignedMat = aligned2;
        var dst = new Mat();
        Cv2.AddWeighted(src1, scale1, alignedMat, scale2, offset, dst);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Scale1", scale1 },
            { "Scale2", scale2 },
            { "Offset", offset },
            { "SizeMismatchPolicy", appliedPolicy },
            { "PolicyMessage", policyMessage },
            { "OffsetX", offsetX },
            { "OffsetY", offsetY }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var scale1 = GetDoubleParam(@operator, "Scale1", 1.0);
        if (scale1 < 0 || scale1 > 10.0)
            return ValidationResult.Invalid("图像1缩放因子必须在 0-10.0 之间");

        var scale2 = GetDoubleParam(@operator, "Scale2", 1.0);
        if (scale2 < 0 || scale2 > 10.0)
            return ValidationResult.Invalid("图像2缩放因子必须在 0-10.0 之间");

        var policy = GetStringParam(@operator, "SizeMismatchPolicy", "Resize").Trim();
        var validPolicies = new[] { "Resize", "Fail", "Crop", "AnchorPaste" };
        if (!validPolicies.Contains(policy, StringComparer.OrdinalIgnoreCase))
            return ValidationResult.Invalid("尺寸不一致策略必须是 Resize / Fail / Crop / AnchorPaste");

        return ValidationResult.Valid();
    }

    private static bool TryPrepareAlignedImage(
        Mat reference,
        Mat source,
        string policyRaw,
        int offsetX,
        int offsetY,
        out Mat aligned,
        out string appliedPolicy,
        out string message)
    {
        aligned = null!;
        appliedPolicy = NormalizePolicy(policyRaw);
        message = "Image sizes already match.";

        using var convertedSource = TryConvertToReferenceType(source, reference, out var conversionError);
        if (convertedSource == null)
        {
            message = conversionError;
            return false;
        }

        if (reference.Size() == convertedSource.Size())
        {
            aligned = convertedSource.Clone();
            appliedPolicy = "SameSize";
            return true;
        }

        switch (appliedPolicy)
        {
            case "Resize":
            {
                aligned = new Mat();
                Cv2.Resize(convertedSource, aligned, reference.Size());
                message = $"Image2 resized from {convertedSource.Width}x{convertedSource.Height} to {reference.Width}x{reference.Height}.";
                return true;
            }

            case "Fail":
            {
                message = $"Image size mismatch: Image1={reference.Width}x{reference.Height}, Image2={convertedSource.Width}x{convertedSource.Height}. Set SizeMismatchPolicy to Resize/Crop/AnchorPaste.";
                return false;
            }

            case "Crop":
            {
                aligned = new Mat(reference.Size(), reference.Type(), Scalar.Black);
                var overlapWidth = Math.Min(reference.Width, convertedSource.Width);
                var overlapHeight = Math.Min(reference.Height, convertedSource.Height);
                if (overlapWidth <= 0 || overlapHeight <= 0)
                {
                    aligned.Dispose();
                    aligned = null!;
                    message = "No overlap region between Image1 and Image2 when applying Crop policy.";
                    return false;
                }

                using var srcRoi = new Mat(convertedSource, new Rect(0, 0, overlapWidth, overlapHeight));
                using var dstRoi = new Mat(aligned, new Rect(0, 0, overlapWidth, overlapHeight));
                srcRoi.CopyTo(dstRoi);
                message = $"Image2 cropped to overlap region {overlapWidth}x{overlapHeight} (top-left anchor).";
                return true;
            }

            case "AnchorPaste":
            {
                aligned = new Mat(reference.Size(), reference.Type(), Scalar.Black);
                if (!TryCopyWithOffset(convertedSource, aligned, offsetX, offsetY, out var copiedRect))
                {
                    aligned.Dispose();
                    aligned = null!;
                    message = $"Image2 is fully outside Image1 canvas after offset ({offsetX},{offsetY}).";
                    return false;
                }

                message = $"Image2 pasted with offset ({offsetX},{offsetY}), copied region {copiedRect.Width}x{copiedRect.Height}.";
                return true;
            }

            default:
            {
                message = $"Unsupported SizeMismatchPolicy: {policyRaw}";
                return false;
            }
        }
    }

    internal static string NormalizePolicy(string? policyRaw)
    {
        if (string.IsNullOrWhiteSpace(policyRaw))
        {
            return "Resize";
        }

        return policyRaw.Trim() switch
        {
            var value when value.Equals("Resize", StringComparison.OrdinalIgnoreCase) => "Resize",
            var value when value.Equals("Fail", StringComparison.OrdinalIgnoreCase) => "Fail",
            var value when value.Equals("Crop", StringComparison.OrdinalIgnoreCase) => "Crop",
            var value when value.Equals("CropToOverlap", StringComparison.OrdinalIgnoreCase) => "Crop",
            var value when value.Equals("AnchorPaste", StringComparison.OrdinalIgnoreCase) => "AnchorPaste",
            var other => other
        };
    }

    private static Mat? TryConvertToReferenceType(Mat source, Mat reference, out string error)
    {
        error = string.Empty;
        var converted = source.Clone();
        try
        {
            if (converted.Channels() != reference.Channels())
            {
                using var channelAdjusted = new Mat();
                if (!TryConvertChannels(converted, channelAdjusted, reference.Channels()))
                {
                    converted.Dispose();
                    error = $"Image channel mismatch is unsupported: Image1 channels={reference.Channels()}, Image2 channels={source.Channels()}.";
                    return null;
                }

                converted.Dispose();
                converted = channelAdjusted.Clone();
            }

            if (converted.Type() != reference.Type())
            {
                using var depthAdjusted = new Mat();
                converted.ConvertTo(depthAdjusted, reference.Type());
                converted.Dispose();
                converted = depthAdjusted.Clone();
            }

            return converted;
        }
        catch (Exception ex)
        {
            converted.Dispose();
            error = $"Failed to align Image2 type/channels: {ex.Message}";
            return null;
        }
    }

    private static bool TryConvertChannels(Mat source, Mat destination, int targetChannels)
    {
        if (source.Channels() == targetChannels)
        {
            source.CopyTo(destination);
            return true;
        }

        if (source.Channels() == 1 && targetChannels == 3)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.GRAY2BGR);
            return true;
        }

        if (source.Channels() == 1 && targetChannels == 4)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.GRAY2BGRA);
            return true;
        }

        if (source.Channels() == 3 && targetChannels == 1)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGR2GRAY);
            return true;
        }

        if (source.Channels() == 3 && targetChannels == 4)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGR2BGRA);
            return true;
        }

        if (source.Channels() == 4 && targetChannels == 3)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGRA2BGR);
            return true;
        }

        if (source.Channels() == 4 && targetChannels == 1)
        {
            Cv2.CvtColor(source, destination, ColorConversionCodes.BGRA2GRAY);
            return true;
        }

        return false;
    }

    private static bool TryCopyWithOffset(Mat source, Mat destination, int offsetX, int offsetY, out Rect copiedRect)
    {
        copiedRect = new Rect();

        var dstX = Math.Max(0, offsetX);
        var dstY = Math.Max(0, offsetY);
        var srcX = Math.Max(0, -offsetX);
        var srcY = Math.Max(0, -offsetY);

        var copyWidth = Math.Min(source.Width - srcX, destination.Width - dstX);
        var copyHeight = Math.Min(source.Height - srcY, destination.Height - dstY);
        if (copyWidth <= 0 || copyHeight <= 0)
        {
            return false;
        }

        copiedRect = new Rect(dstX, dstY, copyWidth, copyHeight);
        using var srcRoi = new Mat(source, new Rect(srcX, srcY, copyWidth, copyHeight));
        using var dstRoi = new Mat(destination, copiedRect);
        srcRoi.CopyTo(dstRoi);
        return true;
    }
}
