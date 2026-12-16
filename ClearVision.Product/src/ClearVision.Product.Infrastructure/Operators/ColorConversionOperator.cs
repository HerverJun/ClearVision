// ColorConversionOperator.cs
// 颜色空间转换算子 - 支持BGR// 功能实现GRAY// 功能实现HSV// 功能实现Lab// 功能实现YUV等颜色空间转换
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 颜色空间转换算子 - 支持BGR/GRAY/HSV/Lab/YUV等颜色空间转换
/// </summary>
[OperatorMeta(
    DisplayName = "颜色空间转换",
    Description = "BGR/GRAY/HSV/Lab/YUV等颜色空间转换",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "color-convert",
    Keywords = new[] { "颜色", "色彩", "灰度", "HSV", "Lab", "转换", "Color", "Convert", "Gray" }
)]
[AlgorithmInfo(
    Name = "图像颜色空间映射转换",
    CoreApi = "Cv2.CvtColor",
    ImplementationStrategy = "将配置的 ConversionCode 映射为 OpenCV ColorConversionCodes 枚举，调用 Cv2.CvtColor 对输入 Mat 执行逐像素线性或非线性色彩空间变换并附加输出通道数元数据。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "纯逐像素查表或矩阵乘加运算，百万像素图像在 CPU 上耗时通常小于 2 毫秒",
    SpaceComplexity = "O(W×H×C_out)",
    SuitableUseCases = new[] { "边缘检测、阈值分割或模板匹配前将三通道 BGR 彩色图像转换为单通道灰度图像", "颜色分选、色差检测或色相分割前将 BGR 图像转换至 HSV 或 YUV 空间解耦亮度与色度" },
    UnsuitableUseCases = new[] { "需要 ICC 设备特性文件校准的高精度印刷色彩管理转换", "输入图像实际通道数与转换代码源格式不匹配（如对单通道灰度图直接执行 BGR2HSV）" },
    KnownLimitations = new[] { "SourceChannels 参数仅作参数配置合法性校验，执行期不会自动重塑输入图像的真实通道数" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待转换颜色空间的源图像，其真实通道数（1/3/4 通道）与位深（常见 CV_8U/CV_16U/CV_32F）需符合所选转换方向。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "转换到目标颜色空间后的输出图像，通道数随目标空间变化（如灰度为 1 通道，BGR/HSV/YUV 为 3 通道，RGBA 为 4 通道）。")]
[OperatorParam("ConversionCode", "转换类型", "enum", Description = "指定源空间到目标空间的转换编码（如 BGR2GRAY、BGR2HSV、GRAY2BGR 等），决定色彩映射公式与输出通道数。", DefaultValue = "BGR2GRAY", Options = new[] { "BGR2GRAY|BGR转灰度", "BGR2HSV|BGR转HSV", "BGR2Lab|BGR转Lab", "BGR2YUV|BGR转YUV", "GRAY2BGR|灰度转BGR", "HSV2BGR|HSV转BGR" })]
[OperatorParam("SourceChannels", "源通道数", "int", DefaultValue = 3, Min = 1, Max = 4, Description = "输入图像的通道数，用于验证转换类型兼容性")]
public class ColorConversionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ColorConversion;

    public ColorConversionOperator(ILogger<ColorConversionOperator> logger) : base(logger)
    {
    }

    internal static bool TryResolveConversionCode(
        string? rawCode,
        out ColorConversionCodes code,
        out string canonicalCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            code = default;
            canonicalCode = string.Empty;
            return false;
        }

        switch (rawCode.Trim().ToUpperInvariant())
        {
            case "BGR2GRAY":
                code = ColorConversionCodes.BGR2GRAY;
                canonicalCode = "BGR2GRAY";
                return true;
            case "GRAY2BGR":
                code = ColorConversionCodes.GRAY2BGR;
                canonicalCode = "GRAY2BGR";
                return true;
            case "BGR2HSV":
                code = ColorConversionCodes.BGR2HSV;
                canonicalCode = "BGR2HSV";
                return true;
            case "HSV2BGR":
                code = ColorConversionCodes.HSV2BGR;
                canonicalCode = "HSV2BGR";
                return true;
            case "BGR2LAB":
                code = ColorConversionCodes.BGR2Lab;
                canonicalCode = "BGR2Lab";
                return true;
            case "LAB2BGR":
                code = ColorConversionCodes.Lab2BGR;
                canonicalCode = "Lab2BGR";
                return true;
            case "BGR2YUV":
                code = ColorConversionCodes.BGR2YUV;
                canonicalCode = "BGR2YUV";
                return true;
            case "YUV2BGR":
                code = ColorConversionCodes.YUV2BGR;
                canonicalCode = "YUV2BGR";
                return true;
            case "BGR2RGB":
                code = ColorConversionCodes.BGR2RGB;
                canonicalCode = "BGR2RGB";
                return true;
            case "RGB2BGR":
                code = ColorConversionCodes.RGB2BGR;
                canonicalCode = "RGB2BGR";
                return true;
            case "BGR2RGBA":
                code = ColorConversionCodes.BGR2RGBA;
                canonicalCode = "BGR2RGBA";
                return true;
            case "BGR2XYZ":
                code = ColorConversionCodes.BGR2XYZ;
                canonicalCode = "BGR2XYZ";
                return true;
            case "XYZ2BGR":
                code = ColorConversionCodes.XYZ2BGR;
                canonicalCode = "XYZ2BGR";
                return true;
            case "BGR2HLS":
                code = ColorConversionCodes.BGR2HLS;
                canonicalCode = "BGR2HLS";
                return true;
            case "HLS2BGR":
                code = ColorConversionCodes.HLS2BGR;
                canonicalCode = "HLS2BGR";
                return true;
            default:
                code = default;
                canonicalCode = string.Empty;
                return false;
        }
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

        var conversionCode = GetStringParam(@operator, "ConversionCode", "BGR2GRAY");
        _ = GetIntParam(@operator, "SourceChannels", 3, min: 1, max: 4);
        if (!TryResolveConversionCode(conversionCode, out var colorCode, out var canonicalCode))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"不支持的颜色转换代码: {conversionCode}"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var dst = new Mat();
        Cv2.CvtColor(src, dst, colorCode);

        // P0: 使用ImageWrapper实现零拷贝输出
        var additionalData = new Dictionary<string, object>
        {
            { "Channels", dst.Channels() },
            { "ConversionCode", canonicalCode }
        };
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, additionalData)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var conversionCode = GetStringParam(@operator, "ConversionCode", "BGR2GRAY");
        if (!TryResolveConversionCode(conversionCode, out _, out _))
        {
            return ValidationResult.Invalid($"不支持的颜色转换代码: {conversionCode}");
        }

        var srcChannels = GetIntParam(@operator, "SourceChannels", 3);
        if (srcChannels is not (1 or 3 or 4))
        {
            return ValidationResult.Invalid("源通道数必须是1、3或4");
        }

        return ValidationResult.Valid();
    }
}
