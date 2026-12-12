// ImageSubtractOperator.cs
// 图像相减算子
// 计算两幅图像差分并输出差值结果
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像减法",
    Description = "计算两张图像的相减结果或绝对差值。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "subtract"
)]
[AlgorithmInfo(
    Name = "双图像逐像素差分与差异统计",
    CoreApi = "Cv2.Resize / Cv2.Absdiff / Cv2.Subtract / Cv2.MinMaxLoc / Cv2.Mean",
    ImplementationStrategy = "当 Image2 与 Image1 分辨率不同时先将 Image2 双线性缩放至 Image1 尺寸，按 AbsoluteDiff 选择执行绝对差值 Cv2.Absdiff 或单向饱和减法 Cv2.Subtract，随后（多通道先转灰度）统计全局最小、最大及平均差值。",
    TimeComplexity = "O(W_1×H_1×C)",
    TypicalLatency = "纯向量化逐像素减法与极值均值归约，百万像素图像耗时通常在 1~3 毫秒以内",
    SpaceComplexity = "O(W_1×H_1×C)",
    SuitableUseCases = new[] { "固定机位下待检图像与无缺陷标准黄金模板（Golden Template）或背景底图的差分异物、漏装与划痕初筛", "连续前后两帧图像的帧间差分运动目标变化区域提取" },
    UnsuitableUseCases = new[] { "存在亚像素级定位偏移、旋转抖动或环境整体光照剧烈波动而未经配准/光照校正的双图直接相减（边缘处会产生高幅值伪差值）", "两幅输入图像通道数或位深不一致的场景（算子仅自动对齐宽高尺寸，不自动对齐通道与位深）" },
    KnownLimitations = new[] { "在无符号整数图像（如 CV_8U）且 AbsoluteDiff=false 时，Image1 < Image2 的负差值会被饱和截断为 0，仅保留 Image1 比 Image2 更亮的差异", "Image1 与 Image2 的通道数及位深必须相同；对于三通道 BGR 图像，Min/Max/MeanDifference 是将差分图转为灰度后统计的亮度差异标量" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image1", "输入图像1", PortDataType.Image, IsRequired = true, Description = "作为输出尺寸基准与被减数的第一幅输入图像（如当前待检图），通道数与位深须与输入图像2一致。")]
[InputPort("Image2", "输入图像2", PortDataType.Image, IsRequired = true, Description = "作为减数或参考基准的第二幅输入图像（如背景图或标准模板）；尺寸不同时自动缩放至输入图像1尺寸。")]
[OutputPort("Image", "差分图像", PortDataType.Image, Description = "逐像素计算得到的绝对差值图像或单向饱和相减结果图像，尺寸、通道数及位深与输入图像1相同。")]
[OutputPort("MinDifference", "最小差值", PortDataType.Float, Description = "差分图像（多通道转为单通道灰度后）的全局最小像素差值。")]
[OutputPort("MaxDifference", "最大差值", PortDataType.Float, Description = "差分图像（多通道转为单通道灰度后）的全局最大像素差值，常用于判断是否存在显著异常差异。")]
[OutputPort("MeanDifference", "平均差值", PortDataType.Float, Description = "差分图像（多通道转为单通道灰度后）的全局平均像素差值，反映两幅图像的整体变化强度。")]
[OperatorParam("AbsoluteDiff", "Absolute Diff", "bool", Description = "差值计算模式：true 计算对称绝对差值 |Image1 - Image2|，false 计算单向饱和差值 max(0, Image1 - Image2)（整数位深下）。", DefaultValue = true)]
public class ImageSubtractOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageSubtract;

    public ImageSubtractOperator(ILogger<ImageSubtractOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image1", out var image1Wrapper) || image1Wrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image1 is required."));
        }

        if (!TryGetInputImage(inputs, "Image2", out var image2Wrapper) || image2Wrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image2 is required."));
        }

        var absoluteDiff = GetBoolParam(@operator, "AbsoluteDiff", true);

        var src1 = image1Wrapper.GetMat();
        var src2 = image2Wrapper.GetMat();
        if (src1.Empty() || src2.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var dst = new Mat();
        if (src1.Size() != src2.Size())
        {
            using var resized2 = new Mat();
            Cv2.Resize(src2, resized2, src1.Size());
            ApplySubtract(src1, resized2, dst, absoluteDiff);
        }
        else
        {
            ApplySubtract(src1, src2, dst, absoluteDiff);
        }

        using var statsSource = new Mat();
        if (dst.Channels() > 1)
        {
            Cv2.CvtColor(dst, statsSource, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            dst.CopyTo(statsSource);
        }

        Cv2.MinMaxLoc(statsSource, out double minVal, out double maxVal);
        var mean = Cv2.Mean(statsSource).Val0;

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "AbsoluteDiff", absoluteDiff },
            { "MinDifference", minVal },
            { "MaxDifference", maxVal },
            { "MeanDifference", mean }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        return ValidationResult.Valid();
    }

    private static void ApplySubtract(Mat src1, Mat src2, Mat dst, bool absoluteDiff)
    {
        if (absoluteDiff)
        {
            Cv2.Absdiff(src1, src2, dst);
        }
        else
        {
            Cv2.Subtract(src1, src2, dst);
        }
    }
}
