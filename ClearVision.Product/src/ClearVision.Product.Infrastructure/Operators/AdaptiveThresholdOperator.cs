using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "自适应阈值",
    Description = "根据局部均值或高斯加权均值进行自适应阈值分割，适合光照不均场景。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "adaptive-threshold",
    Keywords = new[] { "adaptive", "threshold", "local threshold", "mean", "gaussian" }
)]
[AlgorithmInfo(
    Name = "局部邻域自适应阈值分割",
    CoreApi = "EnsureSingleChannelGray -> ConvertSingleChannelToByte -> Cv2.AdaptiveThreshold -> RestoreBinaryMaskToSourceDepth",
    ImplementationStrategy = "将输入转换为 8 位单通道灰度图，基于指定奇数邻域窗口的算术均值或高斯加权均值减去常数 C 动态计算每像素阈值，最后将二值掩膜恢复至源图像位深。",
    TimeComplexity = "O(W*H)（均值积分图加速）至 O(W*H*B)（高斯可分离卷积，B 为窗口尺寸）",
    TypicalLatency = "1080p 灰度图像通常 < 3 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "存在渐晕、阴影或梯度光照不均的文档、字符及表面缺陷二值化分割。", "全局单一阈值无法兼顾亮区与暗区细节的局部高对比目标提取。" },
    UnsuitableUseCases = new[] { "大面积纯色无纹理背景区域（当窗口内无目标且 C 过小时易将微弱底噪放大为伪前景）。", "目标尺寸远大于邻域窗口上限（51 px）导致目标内部中心被误判为背景的实心大块区域。" },
    KnownLimitations = new[] { "高深位图像（如 16U/32F）在阈值计算前会先线性量化至 8 位字节，极微弱灰阶差异可能受量化精度限制。", "邻域窗口最大限制为 51 px，更大尺度的背景趋势需改用 BlobAnalysis 的局部动态阈值模式。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待分割的灰度图或彩色图像（多通道自动转为单通道灰度，高深位图像内部映射至 8 位计算后恢复源位深）。")]
[OutputPort("Image", "二值图像", PortDataType.Image, Description = "自适应局部阈值分割后的单通道二值图像（位深与输入灰度一致）。")]
[OperatorParam("MaxValue", "Max Value", "double", DefaultValue = 255.0, Min = 0.0, Max = 255.0, Description = "满足阈值条件像素赋予的前景灰度值（8 位基准 0~255，高深位图像自动按比例缩放）。")]
[OperatorParam("AdaptiveMethod", "Adaptive Method", "enum", DefaultValue = "Gaussian", Options = new[] { "Gaussian|高斯加权均值", "Mean|局部算术均值" }, Description = "局部阈值计算方法：高斯加权均值抗噪更平滑，算术均值对阶跃边缘响应更快。")]
[OperatorParam("ThresholdType", "Threshold Type", "enum", DefaultValue = "Binary", Options = new[] { "Binary|正向二值化", "BinaryInv|反向二值化" }, Description = "二值化极性：正向将高于局部阈值的像素置为前景值，反向将低于局部阈值的像素置为前景值。")]
[OperatorParam("BlockSize", "Block Size", "int", DefaultValue = 11, Min = 3, Max = 51, Description = "计算局部阈值的邻域窗口边长（3~51 px，若传入偶数在执行时自动加 1 转为奇数）。")]
[OperatorParam("C", "C", "double", DefaultValue = 2.0, Min = -100.0, Max = 100.0, Description = "从局部均值或高斯加权均值中减去的常数偏移量（灰度级，正值提高前景门槛以抑制背景噪声）。")]
public class AdaptiveThresholdOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.AdaptiveThreshold;

    public AdaptiveThresholdOperator(ILogger<AdaptiveThresholdOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided."));
        }

        var maxValue = GetDoubleParam(@operator, "MaxValue", 255.0, min: 0, max: 255);
        var adaptiveMethod = GetStringParam(@operator, "AdaptiveMethod", "Gaussian");
        var thresholdType = GetStringParam(@operator, "ThresholdType", "Binary");
        var blockSize = GetIntParam(@operator, "BlockSize", 11, min: 3, max: 51);
        var c = GetDoubleParam(@operator, "C", 2.0);

        if (blockSize % 2 == 0)
        {
            blockSize++;
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var workingGray = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);

        var adaptiveType = adaptiveMethod.ToLowerInvariant() switch
        {
            "mean" => AdaptiveThresholdTypes.MeanC,
            "gaussian" => AdaptiveThresholdTypes.GaussianC,
            _ => AdaptiveThresholdTypes.GaussianC
        };

        var resolvedThresholdType = thresholdType.ToLowerInvariant() switch
        {
            "binary" => ThresholdTypes.Binary,
            "binaryinv" => ThresholdTypes.BinaryInv,
            _ => ThresholdTypes.Binary
        };

        using var binary8 = new Mat();
        Cv2.AdaptiveThreshold(workingGray, binary8, 255.0, adaptiveType, resolvedThresholdType, blockSize, c);
        using var binary = OperatorImageDepthHelper.RestoreBinaryMaskToSourceDepth(binary8, gray, maxValue);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(binary.Clone(), new Dictionary<string, object>
        {
            ["AdaptiveMethod"] = adaptiveMethod,
            ["BlockSize"] = blockSize,
            ["C"] = c,
            ["InputBitDepth"] = gray.Depth().ToString()
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var maxValue = GetDoubleParam(@operator, "MaxValue", 255.0);
        if (maxValue < 0 || maxValue > 255)
        {
            return ValidationResult.Invalid("MaxValue must be between 0 and 255.");
        }

        var blockSize = GetIntParam(@operator, "BlockSize", 11);
        if (blockSize < 3 || blockSize > 51)
        {
            return ValidationResult.Invalid("BlockSize must be between 3 and 51.");
        }

        var adaptiveMethod = GetStringParam(@operator, "AdaptiveMethod", "Gaussian").ToLowerInvariant();
        if (adaptiveMethod is not "mean" and not "gaussian")
        {
            return ValidationResult.Invalid($"Unsupported adaptive method: {adaptiveMethod}");
        }

        var thresholdType = GetStringParam(@operator, "ThresholdType", "Binary").ToLowerInvariant();
        if (thresholdType is not "binary" and not "binaryinv")
        {
            return ValidationResult.Invalid($"Unsupported threshold type: {thresholdType}");
        }

        return ValidationResult.Valid();
    }
}
