// ColorConversionOperator.cs
// 颜色空间转换算子 - 支持BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV等颜色空间转换
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 颜色空间转换算子 - 支持BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV等颜色空间转换
/// </summary>
[OperatorMeta(
    DisplayName = "颜色空间转换",
    Description = "BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV等颜色空间转换",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "color-convert",
    Keywords = new[] { "颜色", "色彩", "灰度", "HSV", "Lab", "BGRA", "RGBA", "转换", "Color", "Convert", "Gray" }
)]
[AlgorithmInfo(
    Name = "图像颜色空间映射转换",
    CoreApi = "Cv2.CvtColor",
    ImplementationStrategy = "将配置的 ConversionCode 按大小写无关归一化后映射为 OpenCV ColorConversionCodes 枚举，执行前显式校验输入图像实际通道数与源色彩空间所需通道数一致，再调用 Cv2.CvtColor 执行逐像素变换并附加输出通道数元数据。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "纯逐像素查表或矩阵乘加运算，百万像素图像在 CPU 上耗时通常小于 2 毫秒",
    SpaceComplexity = "O(W×H×C_out)",
    SuitableUseCases = new[] { "边缘检测、阈值分割或模板匹配前将 3/4 通道彩色图像（BGR/BGRA/RGBA）转换为单通道灰度图像或 3 通道 BGR 图像", "颜色分选、色差检测或色相分割前将 BGR 图像转换至 HSV、Lab 或 YUV 空间解耦亮度与色度" },
    UnsuitableUseCases = new[] { "需要 ICC 设备特性文件校准的高精度印刷色彩管理转换", "输入图像实际通道数与转换代码源格式不匹配（如对单通道灰度图直接执行 BGR2HSV）" },
    KnownLimitations = new[] { "未知转换代码或源图像实际通道数与所选转换方向不匹配时将直接返回明确失败，不会静默回退默认转换", "SourceChannels 参数仅作参数配置合法性校验，执行期依据输入图像真实通道数严格校验" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待转换颜色空间的源图像，其真实通道数（1/3/4 通道）与位深（常见 CV_8U/CV_16U/CV_32F）需符合所选转换方向。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "转换到目标颜色空间后的输出图像，通道数随目标空间变化（如灰度为 1 通道，BGR/HSV/Lab/YUV 为 3 通道，BGRA/RGBA 为 4 通道）。")]
[OperatorParam(
    "ConversionCode",
    "转换类型",
    "enum",
    Description = "指定源空间到目标空间的转换编码（如 BGR2GRAY、BGRA2BGR、BGRA2GRAY、BGR2HSV、BGR2Lab、GRAY2BGR 等），决定色彩映射公式与输出通道数。",
    DefaultValue = "BGR2GRAY",
    Options = new[]
    {
        "BGR2GRAY|BGR转灰度",
        "BGRA2BGR|BGRA转BGR",
        "RGBA2BGR|RGBA转BGR",
        "BGRA2GRAY|BGRA转灰度",
        "RGBA2GRAY|RGBA转灰度",
        "BGR2BGRA|BGR转BGRA",
        "BGR2RGBA|BGR转RGBA",
        "BGR2HSV|BGR转HSV",
        "HSV2BGR|HSV转BGR",
        "BGR2Lab|BGR转Lab",
        "Lab2BGR|Lab转BGR",
        "BGR2YUV|BGR转YUV",
        "YUV2BGR|YUV转BGR",
        "GRAY2BGR|灰度转BGR",
        "BGR2RGB|BGR转RGB",
        "RGB2BGR|RGB转BGR",
        "BGR2XYZ|BGR转XYZ",
        "XYZ2BGR|XYZ转BGR",
        "BGR2HLS|BGR转HLS",
        "HLS2BGR|HLS转BGR"
    })]
[OperatorParam("SourceChannels", "源通道数", "int", DefaultValue = 3, Min = 1, Max = 4, Description = "输入图像的通道数，用于验证转换类型兼容性")]
public class ColorConversionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ColorConversion;

    public ColorConversionOperator(ILogger<ColorConversionOperator> logger) : base(logger)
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

        var rawConversionCode = GetStringParam(@operator, "ConversionCode", "BGR2GRAY");
        if (!TryResolveConversionSpec(rawConversionCode, out var colorCode, out var expectedSourceChannels, out var canonicalCode))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure($"不支持的颜色转换代码: {rawConversionCode}"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var actualChannels = src.Channels();
        if (actualChannels != expectedSourceChannels)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"颜色转换 '{canonicalCode}' 需要 {expectedSourceChannels} 通道输入图像，实际输入为 {actualChannels} 通道"));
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
        var rawConversionCode = GetStringParam(@operator, "ConversionCode", "BGR2GRAY");
        if (!TryResolveConversionSpec(rawConversionCode, out _, out _, out _))
        {
            return ValidationResult.Invalid($"不支持的颜色转换代码: {rawConversionCode}");
        }

        var srcChannels = GetIntParam(@operator, "SourceChannels", 3);
        if (srcChannels is not (1 or 3 or 4))
        {
            return ValidationResult.Invalid("源通道数必须是1、3或4");
        }

        return ValidationResult.Valid();
    }

    internal static bool TryResolveConversionCode(
        string? rawCode,
        out ColorConversionCodes code,
        out string canonicalCode) =>
        TryResolveConversionSpec(rawCode, out code, out _, out canonicalCode);

    internal static bool TryResolveConversionSpec(
        string? rawCode,
        out ColorConversionCodes conversionCode,
        out int requiredSourceChannels,
        out string canonicalCode)
    {
        var normalized = (rawCode ?? string.Empty).Trim().ToUpperInvariant();
        switch (normalized)
        {
            case "BGR2GRAY":
                conversionCode = ColorConversionCodes.BGR2GRAY;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2GRAY";
                return true;
            case "GRAY2BGR":
                conversionCode = ColorConversionCodes.GRAY2BGR;
                requiredSourceChannels = 1;
                canonicalCode = "GRAY2BGR";
                return true;
            case "BGRA2BGR":
                conversionCode = ColorConversionCodes.BGRA2BGR;
                requiredSourceChannels = 4;
                canonicalCode = "BGRA2BGR";
                return true;
            case "RGBA2BGR":
                conversionCode = ColorConversionCodes.RGBA2BGR;
                requiredSourceChannels = 4;
                canonicalCode = "RGBA2BGR";
                return true;
            case "BGRA2GRAY":
                conversionCode = ColorConversionCodes.BGRA2GRAY;
                requiredSourceChannels = 4;
                canonicalCode = "BGRA2GRAY";
                return true;
            case "RGBA2GRAY":
                conversionCode = ColorConversionCodes.RGBA2GRAY;
                requiredSourceChannels = 4;
                canonicalCode = "RGBA2GRAY";
                return true;
            case "BGR2BGRA":
                conversionCode = ColorConversionCodes.BGR2BGRA;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2BGRA";
                return true;
            case "BGR2RGBA":
                conversionCode = ColorConversionCodes.BGR2RGBA;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2RGBA";
                return true;
            case "BGR2HSV":
                conversionCode = ColorConversionCodes.BGR2HSV;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2HSV";
                return true;
            case "HSV2BGR":
                conversionCode = ColorConversionCodes.HSV2BGR;
                requiredSourceChannels = 3;
                canonicalCode = "HSV2BGR";
                return true;
            case "BGR2LAB":
                conversionCode = ColorConversionCodes.BGR2Lab;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2Lab";
                return true;
            case "LAB2BGR":
                conversionCode = ColorConversionCodes.Lab2BGR;
                requiredSourceChannels = 3;
                canonicalCode = "Lab2BGR";
                return true;
            case "BGR2YUV":
                conversionCode = ColorConversionCodes.BGR2YUV;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2YUV";
                return true;
            case "YUV2BGR":
                conversionCode = ColorConversionCodes.YUV2BGR;
                requiredSourceChannels = 3;
                canonicalCode = "YUV2BGR";
                return true;
            case "BGR2RGB":
                conversionCode = ColorConversionCodes.BGR2RGB;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2RGB";
                return true;
            case "RGB2BGR":
                conversionCode = ColorConversionCodes.RGB2BGR;
                requiredSourceChannels = 3;
                canonicalCode = "RGB2BGR";
                return true;
            case "BGR2XYZ":
                conversionCode = ColorConversionCodes.BGR2XYZ;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2XYZ";
                return true;
            case "XYZ2BGR":
                conversionCode = ColorConversionCodes.XYZ2BGR;
                requiredSourceChannels = 3;
                canonicalCode = "XYZ2BGR";
                return true;
            case "BGR2HLS":
                conversionCode = ColorConversionCodes.BGR2HLS;
                requiredSourceChannels = 3;
                canonicalCode = "BGR2HLS";
                return true;
            case "HLS2BGR":
                conversionCode = ColorConversionCodes.HLS2BGR;
                requiredSourceChannels = 3;
                canonicalCode = "HLS2BGR";
                return true;
            default:
                conversionCode = default;
                requiredSourceChannels = 0;
                canonicalCode = string.Empty;
                return false;
        }
    }
}
