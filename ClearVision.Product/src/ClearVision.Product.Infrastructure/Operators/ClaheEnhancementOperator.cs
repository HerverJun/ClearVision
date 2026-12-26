using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "CLAHE增强",
    Description = "使用自适应直方图均衡提升局部对比度，适合低对比或光照不均的图像。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "clahe",
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "限制对比度自适应直方图均衡化（CLAHE）",
    CoreApi = "Cv2.CreateCLAHE / CLAHE.Apply / Cv2.CvtColor / Cv2.ExtractChannel / Cv2.Split / Cv2.Merge",
    ImplementationStrategy = "将图像划分为 TileWidth×TileHeight 局部网格，在指定颜色空间的亮度通道（Lab-L、HSV-V、YCrCb-Y）、灰度图或 BGR 全通道上对局部直方图做 ClipLimit 限幅裁剪与重分布，再经双线性插值消除网格块边界；4 通道 BGRA 输入在非 Gray 模式下无损保留 Alpha 通道。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "百万像素级单通道或亮度通道增强通常在数毫秒内完成，彩色图含色彩空间往返转换开销",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "背光不均、反光或阴影遮挡场景下的工件表面低对比度划痕、字符与纹理细节增强", "内窥或暗场照明图像的局部动态范围拉伸且避免全局直方图均衡导致的过曝噪声" },
    UnsuitableUseCases = new[] { "依赖绝对灰度值进行光度立体或辐射定标测量的定量灰度分析任务", "大面积纯色极低信噪比背景（ClipLimit 偏大时仍会将传感器底噪放大为伪纹理）" },
    KnownLimitations = new[] { "底层 OpenCV CLAHE 仅支持 8 位无符号（CV_8U）和 16 位无符号（CV_16U）图像，且 OpenCV Lab/HSV 色彩转换不支持 CV_16U 彩色图（16 位彩色图需选用 Channel=Y、All 或 ColorSpace=Gray）", "当彩色图像选择 ColorSpace=Gray（且 Channel=Auto）时，输出将转换为单通道灰度图像而非三/四通道彩色图像" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ClaheEnhancementImageContractProvider))]
[OperatorGenerationDependency(typeof(ClaheEnhancementCore))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(MatPool))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待增强局部对比度的输入图像，支持 CV_8U 或 CV_16U 位深的单通道灰度图、三通道 BGR 或四通道 BGRA 图像。")]
[OutputPort("Image", "增强图像", PortDataType.Image, Description = "完成局部自适应对比度增强后的输出图像；除 Gray 模式输出单通道灰度图外，其余模式保持原通道数与位深（4 通道 BGRA 保留原 Alpha 通道）。")]
[OperatorParam("ClipLimit", "裁剪限制", "double", Description = "局部直方图对比度放大限幅阈值（范围 [0.01, 40]，建议 0.1~40），用于截断过高直方图峰值以抑制平坦区域噪声过度放大。", DefaultValue = 2.0, Min = 0.01, Max = 40)]
[OperatorParam("TileWidth", "网格宽度", "int", Description = "水平方向划分的局部上下文网格列数（范围 2~64），决定单个均衡化子块的水平尺寸。", DefaultValue = 8, Min = 2, Max = 64)]
[OperatorParam("TileHeight", "网格高度", "int", Description = "垂直方向划分的局部上下文网格行数（范围 2~64），决定单个均衡化子块的垂直尺寸。", DefaultValue = 8, Min = 2, Max = 64)]
[OperatorParam("ColorSpace", "颜色空间", "enum", Description = "Channel 设为 Auto 时彩色图像的转换空间：Lab/HSV 仅增强亮度分量以保持色调，Gray 转灰度增强，All 逐通道增强。", DefaultValue = "Lab", Options = new[] { "Lab|Lab - L通道", "HSV|HSV - V通道", "Gray|灰度", "All|所有通道" })]
[OperatorParam("Channel", "目标通道", "enum", Options = new[] { "Auto|自动", "L|L通道", "V|V通道", "Y|Y通道", "All|所有通道" }, DefaultValue = "Auto", Description = "指定均衡化处理分支：Auto 遵循颜色空间参数，L/V/Y 分别强制在 Lab/HSV/YCrCb 亮度通道处理，All 对 BGR 彩色通道独立处理。")]
[OperatorParameterRule(
    "ColorSpace",
    DisabledWhenAll = new[] { "Channel!=Auto" },
    HiddenWhenAll = new[] { "Channel!=Auto" },
    IgnoredWhenAll = new[] { "Channel!=Auto" },
    ReasonCode = ClaheEnhancementCore.ColorSpaceRuleReasonCode)]
public class ClaheEnhancementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ClaheEnhancement;

    public ClaheEnhancementOperator(ILogger<ClaheEnhancementOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided."));

        if (!ClaheEnhancementCore.TryParseParameters(@operator, out var parameters, out var validationError))
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));

        var src = imageWrapper.GetMat();
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));

        var depthName = src.Depth() == MatType.CV_8U ? ClaheEnhancementCore.DepthCv8U
            : src.Depth() == MatType.CV_16U ? ClaheEnhancementCore.DepthCv16U : src.Depth().ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!ClaheEnhancementCore.TryBuildExecutionPlan(parameters, depthName, src.Channels(), out var plan, out var planError))
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));

        using var clahe = Cv2.CreateCLAHE(parameters.ClipLimit, new Size(parameters.TileWidth, parameters.TileHeight));
        Mat? dst = plan.Mode switch
        {
            ClaheExecutionMode.Gray => ApplyClaheToGray(src, clahe),
            ClaheExecutionMode.All => ApplyClaheToAllChannels(src, clahe, plan.PreserveAlpha, cancellationToken),
            ClaheExecutionMode.Lab => ApplyClaheToSingleChannel(src, clahe, ColorConversionCodes.BGR2Lab, ColorConversionCodes.Lab2BGR, 0, plan.PreserveAlpha),
            ClaheExecutionMode.Hsv => ApplyClaheToSingleChannel(src, clahe, ColorConversionCodes.BGR2HSV, ColorConversionCodes.HSV2BGR, 2, plan.PreserveAlpha),
            ClaheExecutionMode.YCrCb => ApplyClaheToSingleChannel(src, clahe, ColorConversionCodes.BGR2YCrCb, ColorConversionCodes.YCrCb2BGR, 0, plan.PreserveAlpha),
            _ => throw new InvalidOperationException($"Unsupported CLAHE mode: {plan.Mode}")
        };

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = CreateImageOutput(dst, new Dictionary<string, object>
            {
                { "ClipLimit", parameters.ClipLimit },
                { "TileSize", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{parameters.TileWidth}x{parameters.TileHeight}") },
                { "ColorSpace", parameters.ColorSpace },
                { "Channel", parameters.Channel },
                { "ResolvedColorSpace", plan.ResolvedColorSpace },
                { "ResolvedChannel", plan.ResolvedChannel }
            });
            dst = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            ReturnMat(dst);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ClaheEnhancementCore.TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    private static Mat ApplyClaheToGray(Mat src, CLAHE clahe)
    {
        if (src.Channels() == 1) return ApplyClahe1Ch(src, clahe);

        Mat? gray = MatPool.Shared.Rent(src.Width, src.Height, MatType.MakeType(src.Depth(), 1));
        try
        {
            Cv2.CvtColor(src, gray, src.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            return ApplyClahe1Ch(gray, clahe);
        }
        finally
        {
            ReturnMat(gray);
        }
    }

    private static Mat ApplyClaheToAllChannels(Mat src, CLAHE clahe, bool preserveAlpha, CancellationToken cancellationToken)
    {
        if (src.Channels() == 1) return ApplyClahe1Ch(src, clahe);

        var channelCount = src.Channels();
        var singleChannelType = MatType.MakeType(src.Depth(), 1);
        var channels = new Mat?[channelCount];
        Mat? sourceChannel = null;
        try
        {
            sourceChannel = MatPool.Shared.Rent(src.Width, src.Height, singleChannelType);
            var enhanceCount = preserveAlpha && channelCount == 4 ? 3 : channelCount;
            for (var i = 0; i < enhanceCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Cv2.ExtractChannel(src, sourceChannel, i);
                channels[i] = ApplyClahe1Ch(sourceChannel, clahe);
            }

            for (var i = enhanceCount; i < channelCount; i++)
            {
                var passthrough = MatPool.Shared.Rent(src.Width, src.Height, singleChannelType);
                channels[i] = passthrough;
                Cv2.ExtractChannel(src, passthrough, i);
            }

            return MergeChannelsPooled(channels, src.Width, src.Height, src.Type());
        }
        finally
        {
            ReturnMat(sourceChannel);
            ReturnAll(channels);
        }
    }

    private static Mat ApplyClaheToSingleChannel(
        Mat src, CLAHE clahe, ColorConversionCodes toColorSpace, ColorConversionCodes fromColorSpace,
        int channelIndex, bool preserveAlpha)
    {
        if (!preserveAlpha)
            return EnhanceBgrLuminanceChannel(src, clahe, toColorSpace, fromColorSpace, channelIndex);

        var bgrType = MatType.MakeType(src.Depth(), 3);
        var singleType = MatType.MakeType(src.Depth(), 1);
        Mat? bgrSource = null;
        Mat? alpha = null;
        Mat? enhancedBgr = null;
        var bgrChannels = new Mat?[3];
        try
        {
            bgrSource = MatPool.Shared.Rent(src.Width, src.Height, bgrType);
            Cv2.CvtColor(src, bgrSource, ColorConversionCodes.BGRA2BGR);

            alpha = MatPool.Shared.Rent(src.Width, src.Height, singleType);
            Cv2.ExtractChannel(src, alpha, 3);

            enhancedBgr = EnhanceBgrLuminanceChannel(bgrSource, clahe, toColorSpace, fromColorSpace, channelIndex);
            for (var i = 0; i < 3; i++)
            {
                var ch = MatPool.Shared.Rent(src.Width, src.Height, singleType);
                bgrChannels[i] = ch;
                Cv2.ExtractChannel(enhancedBgr, ch, i);
            }

            return MergeChannelsPooled([bgrChannels[0]!, bgrChannels[1]!, bgrChannels[2]!, alpha], src.Width, src.Height, src.Type());
        }
        finally
        {
            ReturnAll(bgrChannels);
            ReturnMat(enhancedBgr);
            ReturnMat(alpha);
            ReturnMat(bgrSource);
        }
    }

    private static Mat EnhanceBgrLuminanceChannel(
        Mat bgrSrc, CLAHE clahe, ColorConversionCodes toColorSpace, ColorConversionCodes fromColorSpace, int channelIndex)
    {
        var singleType = MatType.MakeType(bgrSrc.Depth(), 1);
        Mat? converted = null;
        Mat? rawChannel = null;
        Mat? merged = null;
        Mat? result = null;
        var channels = new Mat?[3];
        try
        {
            converted = MatPool.Shared.Rent(bgrSrc.Width, bgrSrc.Height, bgrSrc.Type());
            Cv2.CvtColor(bgrSrc, converted, toColorSpace);

            for (var i = 0; i < 3; i++)
            {
                if (i == channelIndex)
                {
                    rawChannel = MatPool.Shared.Rent(bgrSrc.Width, bgrSrc.Height, singleType);
                    Cv2.ExtractChannel(converted, rawChannel, i);
                    channels[i] = ApplyClahe1Ch(rawChannel, clahe);
                }
                else
                {
                    var ch = MatPool.Shared.Rent(bgrSrc.Width, bgrSrc.Height, singleType);
                    channels[i] = ch;
                    Cv2.ExtractChannel(converted, ch, i);
                }
            }

            merged = MergeChannelsPooled(channels, bgrSrc.Width, bgrSrc.Height, bgrSrc.Type());
            result = MatPool.Shared.Rent(bgrSrc.Width, bgrSrc.Height, bgrSrc.Type());
            Cv2.CvtColor(merged, result, fromColorSpace);

            var output = result;
            result = null;
            return output;
        }
        finally
        {
            ReturnMat(result);
            ReturnMat(merged);
            ReturnAll(channels);
            ReturnMat(rawChannel);
            ReturnMat(converted);
        }
    }

    private static Mat ApplyClahe1Ch(Mat singleChannel, CLAHE clahe)
    {
        Mat? dst = MatPool.Shared.Rent(singleChannel.Width, singleChannel.Height, singleChannel.Type());
        try
        {
            Cv2.MinMaxLoc(singleChannel, out double minVal, out double maxVal);
            if (minVal == maxVal)
            {
                singleChannel.CopyTo(dst);
            }
            else
            {
                clahe.Apply(singleChannel, dst);
            }

            var output = dst;
            dst = null;
            return output;
        }
        finally
        {
            ReturnMat(dst);
        }
    }

    private static Mat MergeChannelsPooled(Mat?[] channels, int width, int height, MatType targetType)
    {
        var nonNullChannels = new Mat[channels.Length];
        for (var i = 0; i < channels.Length; i++)
        {
            nonNullChannels[i] = channels[i] ?? throw new InvalidOperationException("Channel buffer was not initialized.");
        }

        Mat? merged = MatPool.Shared.Rent(width, height, targetType);
        try
        {
            Cv2.Merge(nonNullChannels, merged);
            var output = merged;
            merged = null;
            return output;
        }
        finally
        {
            ReturnMat(merged);
        }
    }

    private static void ReturnMat(Mat? mat)
    {
        if (mat is not null)
        {
            MatPool.Shared.Return(mat);
        }
    }

    private static void ReturnAll(Mat?[] mats)
    {
        for (var i = 0; i < mats.Length; i++)
        {
            ReturnMat(mats[i]);
            mats[i] = null;
        }
    }
}
