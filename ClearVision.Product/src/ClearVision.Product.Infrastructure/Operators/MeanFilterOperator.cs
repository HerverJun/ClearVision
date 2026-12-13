// MeanFilterOperator.cs
// 均值滤波算子
// 使用均值核对图像进行平滑降噪处理
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Applies a mean (box blur) filter to the input image.
/// </summary>
[OperatorMeta(
    DisplayName = "均值滤波",
    Description = "使用均值（方框）滤波平滑图像噪声。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "filter",
    Keywords = new[] { "mean filter", "box blur", "box filter", "smooth", "denoise" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "归一化方框均值平滑滤波",
    CoreApi = "SpatialFilterKernel.Apply -> Cv2.Blur",
    ImplementationStrategy = "通过共享空间滤波内核校验图像准入契约与边界类型，保留用户配置的奇偶方形窗口尺寸 KernelSize×KernelSize，调用 OpenCV 可分离归一化方框滤波 Cv2.Blur 计算邻域算术平均值。",
    TimeComplexity = "O(W×H×C)（基于行列可分离滑动累加和，近似与核大小无关）",
    TypicalLatency = "得益于积分/滑动窗口优化，百万像素图像即便在较大核尺寸下耗时通常也在 1~3 毫秒以内",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "对实时节拍要求严苛的快速均匀随机背景噪声平滑与粗略背景亮度估计", "阈值分割或斑点（Blob）粗提取前快速抹平细碎高频纹理干扰" },
    UnsuitableUseCases = new[] { "需要精细保持目标边缘陡峭度与亚像素轮廓位置的精密尺寸测量（等权方框核会显著柔化边缘并可能引入方框振铃效应）", "孤立高亮或纯黑椒盐坏点去噪（极值会被均值扩散到整个 K×K 邻域形成灰斑，应改用中值滤波）" },
    KnownLimitations = new[] { "支持 CV_8U、CV_16U、CV_16S、CV_32F、CV_64F 位深的 1/3/4 通道图像（拒绝 NaN/Infinity），但偶数核不会自动转为奇数核", "BorderType 虽在选项中列出 3（Wrap），但共享内核 SpatialFilterKernel.TryValidate 仅允许 0、1、2、4，配置为 3 时会校验失败" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SpatialFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(SpatialFilterKernel))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行均值平滑的输入图像，支持 CV_8U、CV_16U、CV_16S、CV_32F 或 CV_64F 位深的 1、3 或 4 通道图像（拒绝 NaN/Infinity）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "经 K×K 邻域算术平均平滑后的输出图像，完整保留输入图像的分辨率、通道数与数值位深。")]
[OperatorParam("KernelSize", "Kernel Size", "int", Description = "方形均值滤波窗口边长（单位 px，范围 1~63）；同时支持奇数和偶数尺寸，保留原始配置边长执行。", DefaultValue = 5, Min = 1, Max = 63)]
[OperatorParam(
    "BorderType",
    "Border Type",
    "enum",
    Description = "图像边缘邻域外推填充策略（对应 OpenCV BorderTypes 整数值；当前共享内核仅允许 0/1/2/4，选择 3 会校验失败）。",
    DefaultValue = "4",
    Options = new[] { "0|常量填充(Constant)", "1|边缘复制(Replicate)", "2|镜像反射(Reflect)", "3|周期环绕(Wrap)", "4|默认反射(Default)" }
)]
public class MeanFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.MeanFilter;

    public MeanFilterOperator(ILogger<MeanFilterOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided"));
        }

        var kernelSize = GetIntParam(@operator, "KernelSize", 5, min: 1, max: 63);
        var borderType = GetIntParam(@operator, "BorderType", 4, min: 0, max: 7);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var settings = new SpatialFilterSettings(
            SpatialFilterMode.Mean,
            KernelSize: kernelSize,
            BorderType: borderType);
        if (!SpatialFilterKernel.TryValidate(settings, out var validationError) ||
            !SpatialFilterKernel.TryValidateInput(src, settings, OperatorType.MeanFilter, out validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var dst = new Mat();
        SpatialFilterAppliedSettings applied;
        try
        {
            applied = SpatialFilterKernel.Apply(src, dst, settings, OperatorType.MeanFilter);
        }
        catch
        {
            dst.Dispose();
            throw;
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            ["FilterMode"] = applied.Mode.ToString(),
            ["KernelSizeApplied"] = applied.KernelSize,
            ["BorderTypeApplied"] = applied.BorderType
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kernelSize = GetIntParam(@operator, "KernelSize", 5);
        var settings = new SpatialFilterSettings(
            SpatialFilterMode.Mean,
            KernelSize: kernelSize,
            BorderType: GetIntParam(@operator, "BorderType", 4));
        return SpatialFilterKernel.TryValidate(settings, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
