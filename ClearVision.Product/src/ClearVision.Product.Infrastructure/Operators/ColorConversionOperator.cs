// ColorConversionOperator.cs
// 颜色空间转换算子 - 支持BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV/RGB/XYZ/HLS等颜色空间转换
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 颜色空间转换算子 - 支持BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV/RGB/XYZ/HLS等颜色空间转换
/// </summary>
[OperatorMeta(
    DisplayName = "颜色空间转换",
    Description = "BGR/BGRA/RGBA/GRAY/HSV/Lab/YUV等颜色空间转换",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "color-convert",
    Keywords = new[] { "颜色", "色彩", "灰度", "HSV", "Lab", "BGRA", "RGBA", "转换", "Color", "Convert", "Gray" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(ColorConversionImageContractProvider))]
[OperatorGenerationDependency(typeof(ColorConversionCore))]
[OperatorGenerationDependency(typeof(ColorConversionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "图像颜色空间映射转换",
    CoreApi = "ColorConversionCore.TryParseParameters -> ColorConversionCore.TryValidateImageInput -> Cv2.CheckRange(32F) -> Cv2.CvtColor",
    ImplementationStrategy = "将配置的 ConversionCode 按大小写无关（含 UI 选项管道后缀）严格解析为 OpenCV ColorConversionCodes 规范，执行前显式校验输入图像实际通道数、每个转换方向允许的精确位深集合（线性/通道重排/灰度/YUV/XYZ 支持 CV_8U/CV_16U/CV_32F，非线性感知空间 HSV/Lab/HLS 严格限制为 CV_8U/CV_32F）以及 CV_32F 非有限值（NaN/±Infinity），再调用 Cv2.CvtColor 执行逐像素原生位深变换并附加输出元数据。",
    TimeComplexity = "O(W×H×C)",
    TypicalLatency = "纯逐像素查表或矩阵乘加运算，百万像素图像在 CPU 上耗时通常小于 2 毫秒",
    SpaceComplexity = "O(W×H×C_out)",
    SuitableUseCases = new[] { "边缘检测、阈值分割或模板匹配前将 3/4 通道彩色图像（BGR/BGRA/RGBA）转换为单通道灰度图像或 3 通道 BGR 图像", "颜色分选、色差检测或色相分割前将 BGR 图像转换至 HSV、Lab、HLS、XYZ 或 YUV 空间解耦亮度与色度" },
    UnsuitableUseCases = new[] { "需要 ICC 设备特性文件校准的高精度印刷色彩管理转换", "输入图像实际通道数或位深与转换代码源格式不匹配（如对单通道灰度图执行 BGR2HSV，或对 CV_16U 图像执行 BGR2HSV/BGR2Lab/BGR2HLS）" },
    KnownLimitations = new[] { "未知转换代码、非有限浮点像素或源图像实际通道数/位深与所选转换方向不匹配时将直接失败关闭，不会静默回退默认转换", "SourceChannels 参数仅作参数配置合法性校验（1/3/4），执行期依据输入图像真实通道数严格校验" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待转换颜色空间的源图像，其真实通道数（1/3/4 通道）与位深（线性/通道/灰度/YUV/XYZ 支持 CV_8U/CV_16U/CV_32F，HSV/Lab/HLS 支持 CV_8U/CV_32F）需符合所选转换方向。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "转换到目标颜色空间后的输出图像，保持输入位深，通道数随目标空间变化（灰度为 1 通道，BGR/RGB/HSV/Lab/HLS/XYZ/YUV 为 3 通道，BGRA/RGBA 为 4 通道）。")]
[OperatorParam(
    "ConversionCode",
    "转换类型",
    "enum",
    Description = "指定源空间到目标空间的转换编码（如 BGR2GRAY、BGRA2BGR、BGRA2GRAY、BGR2HSV、BGR2Lab、GRAY2BGR 等），决定色彩映射公式与输出通道数。",
    DefaultValue = ColorConversionCore.DefaultConversionCode,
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
[OperatorParam("SourceChannels", "源通道数", "int", DefaultValue = ColorConversionCore.DefaultSourceChannels, Min = ColorConversionCore.MinSourceChannels, Max = ColorConversionCore.MaxSourceChannels, Description = "输入图像的通道数声明提示（合法值 1、3 或 4），运行期依据输入图像真实通道数严格校验转换兼容性。")]
[OperatorParameterRule("ConversionCode", RequiredPolicy = OperatorParameterRequiredPolicy.Required, ReasonCode = ColorConversionCore.ConversionCodeRequiredReasonCode)]
[OperatorParameterRule("SourceChannels", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, ReasonCode = ColorConversionCore.SourceChannelsOptionalReasonCode)]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        // 先校验 ConversionCode 与 SourceChannels 参数（在调用 GetMat 解码前），确保非法转换码对未编码输入立即显式失败关闭。
        if (!ColorConversionCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!ColorConversionCore.TryValidateImageInput(
                parameters.Spec,
                depthName,
                src.Channels(),
                out _,
                out var inputError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputError));
        }

        if (depthName == ColorConversionCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{ColorConversionCore.FailureCodeNonFiniteInput}: 输入 CV_32F 图像包含 NaN 或 Infinity 非有限像素值。"));
        }

        Mat? dst = null;
        try
        {
            dst = new Mat();
            Cv2.CvtColor(src, dst, parameters.Spec.OpenCvCode);

            if (depthName == ColorConversionCore.DepthCv32F && !Cv2.CheckRange(dst, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ColorConversionCore.FailureCodeNonFiniteOutput}: 颜色转换 '{parameters.Spec.CanonicalCode}' 输出包含 NaN 或 Infinity 非有限像素值。"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = dst;
            dst = null;

            var additionalData = new Dictionary<string, object>
            {
                { "Channels", outputMat.Channels() },
                { "ConversionCode", parameters.Spec.CanonicalCode },
                { "SourceChannels", src.Channels() },
                { "InputBitDepth", depthName },
                { "OutputMatType", outputMat.Type().ToString() }
            };
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, additionalData)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Color conversion '{ConversionCode}' execution failed.", parameters.Spec.CanonicalCode);
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"颜色转换 '{parameters.Spec.CanonicalCode}' 执行失败: {ex.Message}"));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ColorConversionCore.ValidateParameters(@operator);

    internal static bool TryResolveConversionCode(
        string? rawCode,
        out ColorConversionCodes code,
        out string canonicalCode) =>
        ColorConversionCore.TryResolveConversionCode(rawCode, out code, out canonicalCode);

    internal static bool TryResolveConversionSpec(
        string? rawCode,
        out ColorConversionCodes conversionCode,
        out int requiredSourceChannels,
        out string canonicalCode) =>
        ColorConversionCore.TryResolveConversionSpec(rawCode, out conversionCode, out requiredSourceChannels, out canonicalCode);
}
