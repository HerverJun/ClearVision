// ImageCropOperator.cs
// 图像裁剪算子 - 提取ROI区域
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 图像裁剪算子 - 提取ROI区域
/// </summary>
[OperatorMeta(
    DisplayName = "图像裁剪",
    Description = "按指定矩形坐标与宽高裁剪提取感兴趣区域（ROI）子图像。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "crop",
    Keywords = new[] { "裁剪", "切割", "ROI", "区域提取", "Crop", "Region" }
)]
[AlgorithmInfo(
    Name = "矩形感兴趣区域（ROI）边界钳位裁剪",
    CoreApi = "new Mat(Mat, Rect) / MatPool.Rent / Mat.CopyTo",
    ImplementationStrategy = "将起始坐标 (X, Y) 与裁剪宽高 (Width, Height) 自动钳位在源图像有效边界内（至少保留 1×1 像素），构造子图 Mat 视图并拷贝至从 MatPool 租借的独立连续缓冲区输出。",
    TimeComplexity = "O(W_roi×H_roi×C)",
    TypicalLatency = "仅含目标子区域内存块拷贝，常规局部 ROI 提取耗时在亚毫秒级",
    SpaceComplexity = "O(W_roi×H_roi×C)",
    SuitableUseCases = new[] { "在固定工装夹具定位后剔除无关背景，仅截取待检目标局部矩形区域以加速下游算子处理并排除背景干扰", "高分辨率相机大视场画面中提取固定坐标窗口的局部细节图" },
    UnsuitableUseCases = new[] { "目标带旋转角度的斜矩形裁剪或圆形、多边形掩膜提取（应使用仿射变换或 ROI裁剪与掩膜 算子）", "目标位置随工件随机大幅移动却无上游定位坐标补偿的静态固定框裁剪" },
    KnownLimitations = new[] { "当起始坐标超出源图宽高或矩形越界时不会报错，而是自动钳位至图像右下边缘（可能导致实际输出宽高小于配置的 Width/Height）", "仅支持轴对齐正矩形裁剪，不支持带角度的旋转矩形区域直接摆正截取" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待截取局部矩形区域的源图像，支持任意通道数与位深。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "裁剪并钳位在源图有效范围内的矩形子图像，保持与输入图像一致的通道数与位深。")]
[OperatorParam("X", "起始X", "int", Description = "裁剪矩形左上角在源图像中的水平起始列坐标（单位 px，从 0 开始，越界时钳位至 Width-1）。", DefaultValue = 0, Min = 0)]
[OperatorParam("Y", "起始Y", "int", Description = "裁剪矩形左上角在源图像中的垂直起始行坐标（单位 px，从 0 开始，越界时钳位至 Height-1）。", DefaultValue = 0, Min = 0)]
[OperatorParam("Width", "宽度", "int", Description = "期望裁剪的矩形区域像素宽度（单位 px，最小值 1，超出右边界时自动截断至源图右边缘）。", DefaultValue = 100, Min = 1)]
[OperatorParam("Height", "高度", "int", Description = "期望裁剪的矩形区域像素高度（单位 px，最小值 1，超出下边界时自动截断至源图下边缘）。", DefaultValue = 100, Min = 1)]
public class ImageCropOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageCrop;

    public ImageCropOperator(ILogger<ImageCropOperator> logger) : base(logger)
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

        var x = GetIntParam(@operator, "X", 0, min: 0);
        var y = GetIntParam(@operator, "Y", 0, min: 0);
        var width = GetIntParam(@operator, "Width", 100, min: 1);
        var height = GetIntParam(@operator, "Height", 100, min: 1);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        // 边界检查
        if (x >= src.Width)
            x = src.Width - 1;
        if (y >= src.Height)
            y = src.Height - 1;
        if (x + width > src.Width)
            width = src.Width - x;
        if (y + height > src.Height)
            height = src.Height - y;

        var roi = new Rect(x, y, width, height);
        using var cropped = new Mat(src, roi);
        var dst = MatPool.Shared.Rent(width, height, src.Type());
        try
        {
            cropped.CopyTo(dst);
        }
        catch
        {
            MatPool.Shared.Return(dst);
            throw;
        }

        // P0: 使用ImageWrapper实现零拷贝输出
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var x = GetIntParam(@operator, "X", 0);
        var y = GetIntParam(@operator, "Y", 0);
        var width = GetIntParam(@operator, "Width", 100);
        var height = GetIntParam(@operator, "Height", 100);

        if (width < 1)
            return ValidationResult.Invalid("裁剪宽度必须大于0");
        if (height < 1)
            return ValidationResult.Invalid("裁剪高度必须大于0");
        if (x < 0)
            return ValidationResult.Invalid("起始X不能为负数");
        if (y < 0)
            return ValidationResult.Invalid("起始Y不能为负数");

        return ValidationResult.Valid();
    }
}
