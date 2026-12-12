// LaplacianSharpenOperator.cs
// 拉普拉斯锐化算子 - 边缘增强
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 拉普拉斯锐化算子 - 边缘增强
/// 【第三优先级】图像预处理算子扩展
/// </summary>
[OperatorMeta(
    DisplayName = "拉普拉斯锐化",
    Description = "在浮点域保留拉普拉斯响应符号，并按 dst = src - strength × laplacian 锐化。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "sharpen",
    Keywords = new[] { "laplacian", "sharpen", "signed response", "edge enhancement" },
    Version = "1.0.3"
)]
[OperatorParameterRule("KernelSize", ReasonCode = "LAPLACIAN_KERNEL_SIZE")]
[OperatorParameterRule("Scale", ReasonCode = "LAPLACIAN_SCALE")]
[OperatorParameterRule("SharpenStrength", ReasonCode = "LAPLACIAN_SHARPEN_STRENGTH")]
[OperatorOutputRule("Image", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("KernelSize", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("Scale", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("SharpenStrength", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("OutputMatType", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("ColorPolicy", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorImageContractProvider(typeof(LaplacianSharpenImageContractProvider))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待边缘增强锐化的输入图像，支持 CV_8U、CV_16U 或 CV_32F 位深的 1 通道灰度图或 3 通道 BGR 彩色图像。")]
[OutputPort("Image", "锐化图像", PortDataType.Image, Description = "叠加有符号拉普拉斯二阶导修正并饱和转换回原始位深与通道数的锐化输出图像。")]
[OutputPort("KernelSize", "实际核大小", PortDataType.Integer, Description = "经奇偶规范化后实际参与拉普拉斯卷积计算的奇数核尺寸（1、3、5 或 7）。")]
[OutputPort("Scale", "实际拉普拉斯缩放", PortDataType.Float, Description = "本次拉普拉斯算子实际应用的二阶导数响应缩放系数。")]
[OutputPort("SharpenStrength", "实际锐化强度", PortDataType.Float, Description = "本次锐化叠加公式中实际生效的锐化权重强度（0 表示恒等直通）。")]
[OutputPort("OutputMatType", "输出 Mat 类型", PortDataType.String, Description = "输出锐化图像的 OpenCV MatType 字符串（如 CV_8UC1、CV_16UC3、CV_32FC1 等，与输入一致）。")]
[OutputPort("ColorPolicy", "彩色图策略", PortDataType.String, Description = "实际执行的通道锐化策略标识：单通道返回 SingleChannel，三通道返回 LuminanceBroadcast（亮度响应广播）。")]
[OperatorParam("KernelSize", "核大小", "int", Description = "范围 1-7；偶数按兼容规则向上规范化为下一奇数，并在输出元数据返回实际值。", DefaultValue = 3, Min = 1, Max = 7)]
[OperatorParam("Scale", "缩放因子", "double", Description = "缩放有符号 Laplacian 响应。", DefaultValue = 1.0, Min = 0.1, Max = 10.0)]
[OperatorParam("SharpenStrength", "锐化强度", "double", Description = "公式 dst = src - SharpenStrength × laplacian；0 为严格恒等。", DefaultValue = 1.0, Min = 0, Max = 5.0)]
[AlgorithmInfo(
    Name = "有符号浮点拉普拉斯二阶导数图像锐化",
    CoreApi = "Cv2.CvtColor / Cv2.Laplacian / Cv2.AddWeighted / Mat.ConvertTo",
    ImplementationStrategy = "在 CV_32F 浮点域计算保留正负符号的拉普拉斯二阶微分响应（三通道彩色图先提取灰度亮度计算二阶响应再广播回 BGR 三通道），按 dst = src - SharpenStrength × laplacian 线性叠加后显式转换回输入原始位深。",
    TimeComplexity = "O(W×H×K²)",
    TypicalLatency = "百万像素图像在 3×3 或 5×5 核尺寸下浮点拉普拉斯锐化耗时约 2~5 毫秒（SharpenStrength=0 时直接克隆原图）",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "轻微离焦模糊的条码边缘、刻印字符、PCB 走线或精密零件轮廓的边缘陡峭度增强", "彩色工业图像在不引入独立通道伪彩边缘（色边）前提下的亮度细节锐化" },
    UnsuitableUseCases = new[] { "未经平滑预处理的高传感器噪声或强颗粒背景图像直接大幅锐化（二阶微分会急剧放大高频噪点）", "四通道（BGRA）或双精度浮点（CV_64F）图像输入（当前准入校验会直接拒绝）" },
    KnownLimitations = new[] { "仅支持 1 通道或 3 通道且位深为 CV_8U、CV_16U 或 CV_32F 的输入图像", "彩色图像固定采用亮度通道拉普拉斯响应向 BGR 等量广播（LuminanceBroadcast），对等亮度纯色度跳变边界不产生锐化响应" },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class LaplacianSharpenOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LaplacianSharpen;

    public LaplacianSharpenOperator(ILogger<LaplacianSharpenOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        // 获取参数
        var kernelSize = NormalizeKernelSize(GetIntParam(@operator, "KernelSize", 3, min: 1, max: 7));
        var scale = GetDoubleParam(@operator, "Scale", 1.0, min: 0.1, max: 10.0);
        var sharpenStrength = GetDoubleParam(@operator, "SharpenStrength", 1.0, min: 0, max: 5.0);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        if (src.Channels() is not (1 or 3))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Only 1-channel and 3-channel images are supported"));
        }

        if (src.Depth() is not (MatType.CV_8U or MatType.CV_16U or MatType.CV_32F))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Supported image depths are CV_8U, CV_16U and CV_32F"));
        }

        var colorPolicy = src.Channels() == 3 ? "LuminanceBroadcast" : "SingleChannel";
        Mat dst;
        if (sharpenStrength <= 0.0)
        {
            dst = src.Clone();
        }
        else
        {
            dst = ApplySignedLaplacianSharpen(src, kernelSize, scale, sharpenStrength);
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "KernelSize", kernelSize },
            { "Scale", scale },
            { "SharpenStrength", sharpenStrength },
            { "OutputMatType", dst.Type().ToString() },
            { "ColorPolicy", colorPolicy }
        })));
    }

    private static Mat ApplySignedLaplacianSharpen(Mat src, int kernelSize, double scale, double sharpenStrength)
    {
        var workingDepth = MatType.CV_32F;
        var workingType = MatType.MakeType(workingDepth, src.Channels());
        using var srcFloat = new Mat();
        src.ConvertTo(srcFloat, workingType);
        using var signedLaplacian = new Mat();
        using var sharpenedFloat = new Mat();

        if (src.Channels() == 3)
        {
            using var gray = new Mat();
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
            using var grayFloat = new Mat();
            gray.ConvertTo(grayFloat, workingDepth);
            Cv2.Laplacian(grayFloat, signedLaplacian, workingDepth, kernelSize, scale, 0, BorderTypes.Default);

            using var laplacian3C = new Mat();
            Cv2.CvtColor(signedLaplacian, laplacian3C, ColorConversionCodes.GRAY2BGR);
            Cv2.AddWeighted(srcFloat, 1.0, laplacian3C, -sharpenStrength, 0, sharpenedFloat);
        }
        else
        {
            Cv2.Laplacian(srcFloat, signedLaplacian, workingDepth, kernelSize, scale, 0, BorderTypes.Default);
            Cv2.AddWeighted(srcFloat, 1.0, signedLaplacian, -sharpenStrength, 0, sharpenedFloat);
        }

        var dst = new Mat();
        sharpenedFloat.ConvertTo(dst, src.Type());
        return dst;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kernelSize = GetIntParam(@operator, "KernelSize", 3);
        if (kernelSize < 1 || kernelSize > 7)
            return ValidationResult.Invalid("核大小必须在 1-7 之间");

        var scale = GetDoubleParam(@operator, "Scale", 1.0);
        if (scale < 0.1 || scale > 10.0)
            return ValidationResult.Invalid("缩放因子必须在 0.1-10.0 之间");

        var sharpenStrength = GetDoubleParam(@operator, "SharpenStrength", 1.0);
        if (sharpenStrength < 0 || sharpenStrength > 5.0)
            return ValidationResult.Invalid("锐化强度必须在 0-5.0 之间");

        return ValidationResult.Valid();
    }

    private static int NormalizeKernelSize(int kernelSize)
    {
        return kernelSize % 2 == 0 ? kernelSize + 1 : kernelSize;
    }
}
