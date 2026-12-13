// MedianBlurOperator.cs
// 中值滤波算子 - 有效去除椒盐噪声同时保留边缘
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
/// 中值滤波算子 - 有效去除椒盐噪声同时保留边缘
/// </summary>
[OperatorMeta(
    DisplayName = "中值滤波",
    Description = "有效去除椒盐噪声同时保留边缘",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "filter",
    Keywords = new[] { "中值", "滤波", "椒盐噪声", "去噪", "Median", "Filter", "Salt and pepper" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "非线性顺序统计中值平滑滤波",
    CoreApi = "SpatialFilterKernel.Apply -> Cv2.MedianBlur",
    ImplementationStrategy = "将 KernelSize 向上规范化为有效奇数尺寸（1~31），通过 SpatialFilterKernel 校验该核尺寸段对应的图像位深准入契约，从 MatPool 租借目标缓冲区并调用 Cv2.MedianBlur 以邻域像素排序中位数替换中心像素。",
    TimeComplexity = "CV_8U 直方图优化路径约 O(W×H×C×K)，16U/32F 小核排序路径约 O(W×H×C×K²)",
    TypicalLatency = "3×3 或 5×5 小核在百万像素 8 位图像上约 1~3 毫秒；大核（如 15~31）耗时随核尺寸增长显著上升",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "工业相机坏点、粉尘飞溅亮点或传输电磁干扰造成的离散椒盐（脉冲）噪声彻底剔除且不模糊阶跃边缘", "形态学或阈值分割前消除细小孤立噪点同时保护较大目标的锐利边界" },
    UnsuitableUseCases = new[] { "大核尺寸下检测极细微裂纹、细导线或微小针孔（宽度小于核半径一半的细线和尖角会被中值滤波直接抹平截断）", "16 位或 32 位浮点图像需要大于 5×5 的大窗口中值平滑（受底层 OpenCV 限制会被准入契约拒绝）" },
    KnownLimitations = new[] { "位深支持与有效奇数核尺寸强耦合：核为 1 支持 8U/16U/16S/32F/64F；核为 3 或 5 仅支持 CV_8U、CV_16U、CV_32F；核 >=7（至 31）仅支持 CV_8U（均支持 1/3/4 通道）", "偶数 KernelSize 会自动加 1 规范化为奇数执行，且边界固定采用 OpenCV 中值滤波内置的边缘复制（Replicate）策略" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SpatialFilterImageContractProvider))]
[OperatorGenerationDependency(typeof(SpatialFilterKernel))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待去除脉冲/椒盐噪声的输入图像（1/3/4 通道，拒绝 NaN/Infinity；核 3/5 支持 8U/16U/32F，核 >=7 仅支持 8U）。")]
[OutputPort("Image", "图像", PortDataType.Image, Description = "经邻域中位数非线性平滑后的输出图像，完整保留输入图像的分辨率、通道数与数值位深。")]
[OperatorParam("KernelSize", "核大小", "int", Description = "中值滤波方形邻域窗口边长（单位 px，范围 1~31）；设为 1 时恒等输出，设为偶数时运行时自动加 1 调整为下一奇数。", DefaultValue = 5, Min = 1, Max = 31)]
public class MedianBlurOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.MedianBlur;

    public MedianBlurOperator(ILogger<MedianBlurOperator> logger) : base(logger)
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

        var kernelSize = GetIntParam(@operator, "KernelSize", 5, min: 1, max: 31);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var settings = new SpatialFilterSettings(
            SpatialFilterMode.Median,
            KernelSize: kernelSize);
        if (!SpatialFilterKernel.TryValidate(settings, out var validationError) ||
            !SpatialFilterKernel.TryValidateInput(src, settings, OperatorType.MedianBlur, out validationError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(validationError));
        }

        var dst = MatPool.Shared.Rent(src.Width, src.Height, src.Type());
        SpatialFilterAppliedSettings applied;
        try
        {
            applied = SpatialFilterKernel.Apply(src, dst, settings, OperatorType.MedianBlur);
        }
        catch
        {
            MatPool.Shared.Return(dst);
            throw;
        }

        // P0: 使用ImageWrapper实现零拷贝输出
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            ["FilterMode"] = applied.Mode.ToString(),
            ["KernelSizeApplied"] = applied.KernelSize
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kernelSize = GetIntParam(@operator, "KernelSize", 5);
        var settings = new SpatialFilterSettings(SpatialFilterMode.Median, KernelSize: kernelSize);
        return SpatialFilterKernel.TryValidate(settings, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }
}
