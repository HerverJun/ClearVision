// ImageCropOperator.cs
// 图像裁剪算子 - 提取ROI区域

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
[OperatorImageContractProvider(typeof(ImageCropImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageCropCore))]
[OperatorGenerationDependency(typeof(ImageCropImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(MatPool))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待截取局部矩形区域的源图像，支持 CV_8U/CV_16U/CV_16S/CV_32F/CV_64F 位深的单通道、三通道或四通道图像。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageCropCore.TryNormalizeInputImagePort(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        if (!TryGetInputImage(inputs, ImageCropCore.ImageInputPort, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        if (!ImageCropCore.TryResolveParameters(@operator, out var parameters, out var validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var depth = src.Depth();
        if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !Cv2.CheckRange(src, quiet: true))
        {
            var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"IMAGE_NONFINITE_INPUT: Input {depthName} image contains NaN or Infinity values."));
        }

        if (!ImageCropCore.TryBuildCropPlan(src.Cols, src.Rows, parameters, out var plan, out var planError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(planError));
        }

        Mat? dst = MatPool.Shared.Rent(plan.ClampedWidth, plan.ClampedHeight, src.Type());
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var roi = new Rect(plan.ClampedX, plan.ClampedY, plan.ClampedWidth, plan.ClampedHeight);
            using var cropped = new Mat(src, roi);
            cropped.CopyTo(dst);

            cancellationToken.ThrowIfCancellationRequested();
            // P0: 使用ImageWrapper实现零拷贝输出，并透传边界钳位诊断字段
            var output = CreateImageOutput(dst, new Dictionary<string, object>
            {
                ["WasClamped"] = plan.WasClamped,
                ["ClampedX"] = plan.ClampedX,
                ["ClampedY"] = plan.ClampedY,
                ["ClampedWidth"] = plan.ClampedWidth,
                ["ClampedHeight"] = plan.ClampedHeight
            });
            dst = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            if (dst is not null)
            {
                MatPool.Shared.Return(dst);
            }
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageCropCore.TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
}
