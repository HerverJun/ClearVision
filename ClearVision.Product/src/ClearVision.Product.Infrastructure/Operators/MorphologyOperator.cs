// MorphologyOperator.cs
// 形态学算子
// 提供标准形态学处理入口与参数映射
// 作者：蘅芜君
using System.Threading;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 旧版图像形态学算子，仅用于兼容既有流程。
/// 新流程应优先使用 <see cref="MorphologicalOperationOperator"/>。
/// </summary>
[OperatorMeta(
    DisplayName = "形态学（旧版）",
    Description = "旧版图像形态学节点；新建图像流程请使用“形态学操作”，区域流程请使用 Region* 系列算子。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    Lifecycle = OperatorLifecycle.Legacy,
    LifecycleNote = "旧版图像形态学兼容节点；新流程使用“形态学操作”或 Region* 系列算子。",
    IconName = "morphology",
    Keywords = new[] { "形态学", "腐蚀", "膨胀", "开运算", "闭运算", "旧版", "Morphology", "Legacy" },
    Tags = new[] { "legacy", "deprecated", "compatibility", "image-only" }
)]
[AlgorithmInfo(
    Name = "方形核图像形态学变换（旧版兼容）",
    CoreApi = "MorphologyExecutionHelper.Execute -> Cv2.GetStructuringElement -> Cv2.MorphologyEx",
    ImplementationStrategy = "旧版兼容节点：将单一 KernelSize 映射为等宽高方形尺寸，委托 MorphologyExecutionHelper 构建指定形状结构元素并调用 OpenCV MorphologyEx 执行形态学变换，首次调用时记录一次性迁移告警日志。",
    TimeComplexity = "O(W*H*K^2*Iterations)（矩形核具有可分离极值滤波优化）",
    TypicalLatency = "1080p 单通道图像（3×3~9×9 核，1 次迭代）通常 < 2 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "存量历史视觉流程中旧版形态学节点的无缝向后兼容执行。" },
    UnsuitableUseCases = new[] { "新建视觉流程（应改用支持独立宽高与枚举下拉的 MorphologicalOperation 算子，或基于 RLE 的 Region* 系列算子）。", "需要非等宽高长条形结构元素的各向异性形态学滤波。" },
    KnownLimitations = new[] { "结构元素宽高强制绑定为同一 KernelSize，不支持长宽独立调节。", "操作类型与核形状采用自由字符串参数而非枚举选项，拼写错误将在参数校验阶段被拒绝。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待处理的二值图、灰度图或多通道彩色图像（旧版兼容入口）。")]
[OutputPort("Image", "输出图像", PortDataType.Image, Description = "经方形结构元素形态学变换后的输出图像，通道数与位深同输入。")]
[OperatorParam("Operation", "Operation", "string", DefaultValue = "Erode", Description = "形态学操作名称字符串（支持 Erode、Dilate、Open、Close、Gradient、TopHat、BlackHat，大小写不敏感）。")]
[OperatorParam("KernelSize", "Kernel Size", "int", DefaultValue = 3, Min = 1, Max = 51, Description = "方形结构元素的边长尺寸（1~51 px，水平与垂直方向均使用该尺寸）。")]
[OperatorParam("KernelShape", "Kernel Shape", "string", DefaultValue = "Rect", Description = "结构元素形状字符串（支持 Rect/Rectangle、Cross/CrossShape、Ellipse，默认 Rect）。")]
[OperatorParam("Iterations", "Iterations", "int", DefaultValue = 1, Min = 1, Max = 10, Description = "形态学基础操作的连续迭代执行次数（1~10 次）。")]
[OperatorParam("AnchorX", "Anchor X", "int", DefaultValue = -1, Description = "结构元素锚点水平坐标（px，默认 -1 表示取几何中心；需与 AnchorY 同时非 -1 才生效）。")]
[OperatorParam("AnchorY", "Anchor Y", "int", DefaultValue = -1, Description = "结构元素锚点垂直坐标（px，默认 -1 表示取几何中心；需与 AnchorX 同时非 -1 才生效）。")]
public class MorphologyOperator : OperatorBase
{
    private static int _legacyWarningLogged;

    public override OperatorType OperatorType => OperatorType.Morphology;

    public MorphologyOperator(ILogger<MorphologyOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        LogLegacyUsageOnce();

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var operation = GetStringParam(@operator, "Operation", "Erode");
        var kernelSize = GetIntParam(@operator, "KernelSize", 3, min: 1, max: 51);
        var kernelShape = GetStringParam(@operator, "KernelShape", "Rect");
        var iterations = GetIntParam(@operator, "Iterations", 1, min: 1, max: 10);
        var anchorX = GetIntParam(@operator, "AnchorX", -1);
        var anchorY = GetIntParam(@operator, "AnchorY", -1);

        var dst = MorphologyExecutionHelper.Execute(
            src,
            operation,
            kernelShape,
            kernelSize,
            kernelSize,
            iterations,
            anchorX,
            anchorY);

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Operation", operation },
            { "KernelShape", kernelShape },
            { "KernelSize", $"{kernelSize}x{kernelSize}" },
            { "Iterations", iterations },
            { "LegacyCompatible", true }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var kernelSize = GetIntParam(@operator, "KernelSize", 3);
        if (kernelSize < 1 || kernelSize > 51)
        {
            return ValidationResult.Invalid("KernelSize must be between 1 and 51.");
        }

        var iterations = GetIntParam(@operator, "Iterations", 1);
        if (iterations < 1 || iterations > 10)
        {
            return ValidationResult.Invalid("Iterations must be between 1 and 10.");
        }

        var operation = GetStringParam(@operator, "Operation", "Erode");
        if (!MorphologyExecutionHelper.IsValidOperation(operation))
        {
            return ValidationResult.Invalid($"Unsupported operation: {operation}");
        }

        var kernelShape = GetStringParam(@operator, "KernelShape", "Rect");
        if (!MorphologyExecutionHelper.IsValidShape(kernelShape))
        {
            return ValidationResult.Invalid($"Unsupported kernel shape: {kernelShape}");
        }

        return ValidationResult.Valid();
    }

    private void LogLegacyUsageOnce()
    {
        if (Interlocked.Exchange(ref _legacyWarningLogged, 1) == 0)
        {
            Logger.LogWarning(
                "[MorphologyOperator] Legacy node is kept for compatibility. Prefer MorphologicalOperationOperator for new workflows.");
        }
    }
}
