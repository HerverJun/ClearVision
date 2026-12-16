// ImageResizeOperator.cs
// 图像缩放算子 - 调整图像尺寸
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像缩放算子 - 调整图像尺寸
/// </summary>
[OperatorMeta(
    DisplayName = "图像缩放",
    Description = "按指定目标像素宽高或等比例缩放因子重采样调整图像分辨率。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "resize",
    Keywords = new[] { "缩放", "放大", "缩小", "尺寸", "Resize", "Scale", "Zoom" }
)]
[AlgorithmInfo(
    Name = "二维图像多插值核尺寸缩放重采样",
    CoreApi = "Cv2.Resize",
    ImplementationStrategy = "根据 UseScale 开关选择按统一比例因子（ScaleFactor）或显式目标宽高（Width×Height）计算输出尺寸，并按所选插值核（最近邻、双线性、双三次或像素区域关系）调用 Cv2.Resize 完成空间重采样。",
    TimeComplexity = "O(W_out×H_out×C×K_interp)",
    TypicalLatency = "耗时主要由目标分辨率与插值阶数决定，百万像素双线性缩放通常在 1~2 毫秒以内（Cubic 略慢，Nearest 最快）",
    SpaceComplexity = "O(W_out×H_out×C)",
    SuitableUseCases = new[] { "高分辨率工业相机图像在下发粗定位、全局搜索或深度学习模型推理前的降采样加速（缩小推荐 Area 插值）", "低分辨率局部特征图放大显示或跨相机分辨率统一对齐（二值掩膜推荐 Nearest 插值以避免产生中间灰阶）" },
    UnsuitableUseCases = new[] { "需要亚像素级物理尺寸定标测量却在测量前执行了大幅降采样（高频边缘位置精度会因重采样受损）", "按固定目标宽高模式（UseScale=false）强行拉伸非同长宽比图像用于几何圆度或角度测量（会引入各向异性几何变形）" },
    KnownLimitations = new[] { "固定尺寸模式下目标宽高上限为 8192×8192；比例缩放模式下水平与垂直方向共用同一 ScaleFactor 等比例缩放", "对二值掩膜或类别标签图若使用默认的 Linear 或 Cubic 插值会在边缘产生插值过渡伪值，需手动切换为 Nearest" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待调整空间分辨率的源图像，支持单通道灰度或多通道彩色及常见整数/浮点位深。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "重采样缩放后的输出图像，保持与输入图像一致的通道数与数值位深。")]
[OperatorParam("Width", "目标宽度", "int", Description = "当 UseScale 为 false 时输出图像的目标像素宽度（单位 px，范围 1~8192）。", DefaultValue = 640, Min = 1, Max = 8192)]
[OperatorParam("Height", "目标高度", "int", Description = "当 UseScale 为 false 时输出图像的目标像素高度（单位 px，范围 1~8192）。", DefaultValue = 480, Min = 1, Max = 8192)]
[OperatorParam("ScaleFactor", "缩放比例", "double", Description = "当 UseScale 为 true 时同时作用于宽和高的等比例缩放倍率（范围 0.01~10.0，1.0 为原尺寸）。", DefaultValue = 1.0, Min = 0.01, Max = 10.0)]
[OperatorParam("Interpolation", "插值方法", "enum", Description = "像素重采样插值核：Nearest 适合掩膜，Linear 兼顾速度与质量，Cubic 放大更锐利，Area 适合大幅缩小抗混叠。", DefaultValue = "Linear", Options = new[] { "Nearest|最近邻", "Linear|双线性", "Cubic|三次", "Area|区域" })]
[OperatorParam("UseScale", "使用比例", "bool", Description = "尺寸指定方式开关：true 时忽略目标宽高并按 ScaleFactor 等比缩放，false 时直接缩放到 Width×Height。", DefaultValue = false)]
public class ImageResizeOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageResize;

    public ImageResizeOperator(ILogger<ImageResizeOperator> logger) : base(logger)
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

        var targetWidth = GetIntParam(@operator, "Width", 640, min: 1, max: 8192);
        var targetHeight = GetIntParam(@operator, "Height", 480, min: 1, max: 8192);
        var scaleFactor = GetDoubleParam(@operator, "ScaleFactor", 1.0, min: 0.01, max: 10.0);
        var interpolation = GetStringParam(@operator, "Interpolation", "Linear");
        var useScale = GetBoolParam(@operator, "UseScale", false);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var dst = new Mat();
        InterpolationFlags interpFlag = interpolation.Trim().ToLowerInvariant() switch
        {
            "nearest" => InterpolationFlags.Nearest,
            "linear" => InterpolationFlags.Linear,
            "cubic" => InterpolationFlags.Cubic,
            "area" => InterpolationFlags.Area,
            _ => InterpolationFlags.Linear
        };

        if (useScale)
        {
            Cv2.Resize(src, dst, new Size(), scaleFactor, scaleFactor, interpFlag);
        }
        else
        {
            Cv2.Resize(src, dst, new Size(targetWidth, targetHeight), 0, 0, interpFlag);
        }

        // P0: 使用ImageWrapper实现零拷贝输出
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var width = GetIntParam(@operator, "Width", 640);
        var height = GetIntParam(@operator, "Height", 480);
        var scaleFactor = GetDoubleParam(@operator, "ScaleFactor", 1.0);

        if (width < 1 || width > 8192)
        {
            return ValidationResult.Invalid("目标宽度必须在 1-8192 之间");
        }
        if (height < 1 || height > 8192)
        {
            return ValidationResult.Invalid("目标高度必须在 1-8192 之间");
        }
        if (scaleFactor < 0.01 || scaleFactor > 10.0)
        {
            return ValidationResult.Invalid("缩放比例必须在 0.01-10.0 之间");
        }
        return ValidationResult.Valid();
    }
}
