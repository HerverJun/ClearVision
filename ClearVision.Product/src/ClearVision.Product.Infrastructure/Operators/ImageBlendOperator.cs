// ImageBlendOperator.cs
// 图像融合算子 - 加权混合// 功能实现透明叠加
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像融合算子 - 加权混合/透明叠加
/// 【第三优先级】图像预处理算子扩展
/// </summary>
[OperatorMeta(
    DisplayName = "图像融合",
    Description = "加权混合/透明叠加",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "blend"
)]
[AlgorithmInfo(
    Name = "前景背景线性透明加权融合（Alpha Blending）",
    CoreApi = "Cv2.Resize / Cv2.AddWeighted",
    ImplementationStrategy = "当背景与前景分辨率不一致时先调用 Cv2.Resize 将前景缩放至背景尺寸，再调用 Cv2.AddWeighted 按 dst = saturate(Background×Alpha + Foreground×Beta + Gamma) 执行全局线性混合。",
    TimeComplexity = "O(W_bg×H_bg×C)",
    TypicalLatency = "纯 SIMD 向量化线性乘加运算，百万像素图像融合耗时通常在 1~3 毫秒内",
    SpaceComplexity = "O(W_bg×H_bg×C)",
    SuitableUseCases = new[] { "将伪彩色热力图、分割掩膜渲染图或标准模板半透明叠加到原始采集图像上进行可视化比对", "双曝光或双视角已配准同规格图像的固定比例平滑过渡混合" },
    UnsuitableUseCases = new[] { "基于第四通道（BGRA 逐像素 Alpha 掩膜）的非矩形抠图透明合成（本算子使用全局标量权重而非逐像素 Alpha 通道）", "通道数或数值位深不一致的前景与背景直接混合（需先统一色彩空间与位深，或改用图像加法算子）" },
    KnownLimitations = new[] { "背景与前景图像的通道数和数值位深（MatType）必须完全一致，否则底层 Cv2.AddWeighted 会抛出格式不匹配异常", "Alpha 与 Beta 独立配置在 [0, 1] 区间，不会自动强制约束 Alpha + Beta = 1" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Background", "背景", PortDataType.Image, IsRequired = true, Description = "作为输出分辨率基准的背景底图，其通道数与位深须与前景图像完全一致。")]
[InputPort("Foreground", "前景", PortDataType.Image, IsRequired = true, Description = "待透明混合叠加的前景图像；尺寸与背景不一致时会自动双线性缩放至背景尺寸，但通道数与位深须与背景一致。")]
[OutputPort("Image", "融合图像", PortDataType.Image, Description = "背景与前景按指定权重和亮度偏移线性混合后的输出图像，尺寸、通道数及位深与背景图像相同。")]
[OperatorParam("Alpha", "背景权重", "double", Description = "背景图像的混合不透明度权重系数（范围 0~1.0，常与前景权重互补使 Alpha+Beta=1.0）。", DefaultValue = 0.5, Min = 0, Max = 1.0)]
[OperatorParam("Beta", "前景权重", "double", Description = "前景图像的混合不透明度权重系数（范围 0~1.0，值越大前景在融合结果中越显著）。", DefaultValue = 0.5, Min = 0, Max = 1.0)]
[OperatorParam("Gamma", "亮度偏移", "double", Description = "加权混合后附加到每个像素通道上的标量亮度补偿偏移值（范围 -255~255）。", DefaultValue = 0, Min = -255, Max = 255)]
public class ImageBlendOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageBlend;

    public ImageBlendOperator(ILogger<ImageBlendOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Background", out var bgWrapper) || bgWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供背景图像(Background)"));
        }

        if (!TryGetInputImage(inputs, "Foreground", out var fgWrapper) || fgWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供前景图像(Foreground)"));
        }

        // 获取参数
        var alpha = GetDoubleParam(@operator, "Alpha", 0.5, min: 0, max: 1.0); // 背景权重
        var beta = GetDoubleParam(@operator, "Beta", 0.5, min: 0, max: 1.0);   // 前景权重
        var gamma = GetDoubleParam(@operator, "Gamma", 0, min: -255, max: 255); // 亮度偏移

        var background = bgWrapper.GetMat();
        var foreground = fgWrapper.GetMat();

        if (background.Empty() || foreground.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var dst = new Mat();

        // 调整前景图像大小以匹配背景
        if (background.Size() != foreground.Size())
        {
            using var resizedFg = new Mat();
            Cv2.Resize(foreground, resizedFg, background.Size());
            Cv2.AddWeighted(background, alpha, resizedFg, beta, gamma, dst);
        }
        else
        {
            Cv2.AddWeighted(background, alpha, foreground, beta, gamma, dst);
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Alpha", alpha },
            { "Beta", beta },
            { "Gamma", gamma }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var alpha = GetDoubleParam(@operator, "Alpha", 0.5);
        if (alpha < 0 || alpha > 1.0)
            return ValidationResult.Invalid("背景权重(Alpha)必须在 0-1.0 之间");

        var beta = GetDoubleParam(@operator, "Beta", 0.5);
        if (beta < 0 || beta > 1.0)
            return ValidationResult.Invalid("前景权重(Beta)必须在 0-1.0 之间");

        return ValidationResult.Valid();
    }
}
