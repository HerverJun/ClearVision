// CopyMakeBorderOperator.cs
// 图像扩边算子
// 为图像添加边框并支持多种填充策略
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "边界填充",
    Description = "使用 OpenCV 边界策略填充图像边缘。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "border",
    Keywords = new[] { "border", "pad", "copy make border" }
)]
[AlgorithmInfo(
    Name = "图像四周边界扩充填充",
    CoreApi = "Cv2.CopyMakeBorder",
    ImplementationStrategy = "解析上下左右扩边像素宽度、边界外推枚举及十六进制颜色值，调用 Cv2.CopyMakeBorder 在新分配的扩展画布上拷贝原图并按指定边界模式生成四周外框像素。",
    TimeComplexity = "O((W+Left+Right)×(H+Top+Bottom)×C)",
    TypicalLatency = "纯内存拷贝与边界索引映射，百万像素图像扩边耗时通常在 1~2 毫秒以内",
    SpaceComplexity = "O((W+Left+Right)×(H+Top+Bottom)×C)",
    SuitableUseCases = new[] { "大核卷积滤波、形态学运算或模板匹配前预先扩充图像边缘以避免边界截断伪影", "深度学习推理输入前将非标长宽比图像填充（Letterbox）至固定正方形或网络对齐尺寸" },
    UnsuitableUseCases = new[] { "需要带透明通道（Alpha）自定义十六进制颜色填充的四通道图像（当前仅解析 #RRGGBB 三通道颜色）", "需要智能纹理合成（Inpainting）修复大面积缺失区域的场景" },
    KnownLimitations = new[] { "Color 参数仅在 BorderType=Constant 时生效且仅支持 6 位十六进制 RGB 字符串（格式不合法时静默回退为纯黑色）", "单侧扩边上限为 10000 像素，超大尺寸扩边会显著增加输出 Mat 内存占用" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待在四周添加扩展边框的源图像，支持单通道灰度或多通道彩色图像。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "四周扩充边界后的输出图像，分辨率为 (Width+Left+Right)×(Height+Top+Bottom)，保持原通道数与位深。")]
[OperatorParam("Top", "Top", "int", Description = "图像上边缘向外扩充的像素行数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("Bottom", "Bottom", "int", Description = "图像下边缘向外扩充的像素行数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("Left", "Left", "int", Description = "图像左边缘向外扩充的像素列数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("Right", "Right", "int", Description = "图像右边缘向外扩充的像素列数（单位 px，范围 0~10000）。", DefaultValue = 0, Min = 0, Max = 10000)]
[OperatorParam("BorderType", "Border Type", "enum", Description = "扩展边框像素生成模式：支持固定颜色常量填充、边缘像素复制、边界镜像反射或对侧周期环绕。", DefaultValue = "Constant", Options = new[] { "Constant|常量填充", "Replicate|边缘复制", "Reflect|镜像反射", "Wrap|周期环绕" })]
[OperatorParam("Color", "Color", "string", Description = "常量填充模式（Constant）下的边框颜色，采用 #RRGGBB 六位十六进制格式，解析失败时默认使用黑色 #000000。", DefaultValue = "#000000")]
public class CopyMakeBorderOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.CopyMakeBorder;

    public CopyMakeBorderOperator(ILogger<CopyMakeBorderOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var top = GetIntParam(@operator, "Top", 0, 0, 10000);
        var bottom = GetIntParam(@operator, "Bottom", 0, 0, 10000);
        var left = GetIntParam(@operator, "Left", 0, 0, 10000);
        var right = GetIntParam(@operator, "Right", 0, 0, 10000);
        var borderType = ParseBorderType(GetStringParam(@operator, "BorderType", "Constant"));
        var color = ParseColor(GetStringParam(@operator, "Color", "#000000"));

        var result = new Mat();
        Cv2.CopyMakeBorder(src, result, top, bottom, left, right, borderType, color);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(result)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var values = new[]
        {
            GetIntParam(@operator, "Top", 0),
            GetIntParam(@operator, "Bottom", 0),
            GetIntParam(@operator, "Left", 0),
            GetIntParam(@operator, "Right", 0)
        };

        if (values.Any(v => v < 0))
        {
            return ValidationResult.Invalid("Top/Bottom/Left/Right must be >= 0");
        }

        var borderType = GetStringParam(@operator, "BorderType", "Constant");
        var valid = new[] { "Constant", "Replicate", "Reflect", "Wrap" };
        if (!valid.Contains(borderType, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("BorderType must be Constant, Replicate, Reflect or Wrap");
        }

        return ValidationResult.Valid();
    }

    private static BorderTypes ParseBorderType(string text)
    {
        return text.ToLowerInvariant() switch
        {
            "replicate" => BorderTypes.Replicate,
            "reflect" => BorderTypes.Reflect,
            "wrap" => BorderTypes.Wrap,
            _ => BorderTypes.Constant
        };
    }

    private static Scalar ParseColor(string value)
    {
        var text = value?.Trim() ?? "#000000";
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        if (text.Length != 6)
        {
            return Scalar.Black;
        }

        if (!byte.TryParse(text[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) ||
            !byte.TryParse(text[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) ||
            !byte.TryParse(text[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return Scalar.Black;
        }

        return new Scalar(b, g, r);
    }
}
