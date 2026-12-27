// MorphologyOperator.cs
// 形态学算子
// 提供标准形态学处理入口与参数映射
using System.Threading;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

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
    Tags = new[] { "legacy", "deprecated", "compatibility", "image-only" },
    Version = "1.0.1"
)]
[OperatorImageContractProvider(typeof(MorphologicalOperationImageContractProvider))]
[OperatorGenerationDependency(typeof(MorphologyCore))]
[OperatorGenerationDependency(typeof(MorphologicalOperationCore))]
[OperatorGenerationDependency(typeof(MorphologicalOperationImageContractProvider))]
[OperatorGenerationDependency(typeof(MorphologyExecutionHelper))]
[OperatorGenerationDependency(typeof(OperatorScalarInputHelper))]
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
[OperatorParam("AnchorX", "Anchor X", "int", DefaultValue = -1, Description = "结构元素锚点水平坐标（px，默认 -1 表示该轴自动取几何中心 KernelSize / 2；允许单轴独立指定非负坐标）。")]
[OperatorParam("AnchorY", "Anchor Y", "int", DefaultValue = -1, Description = "结构元素锚点垂直坐标（px，默认 -1 表示该轴自动取几何中心 KernelSize / 2；允许单轴独立指定非负坐标）。")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!MorphologyCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!MorphologyCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        LogLegacyUsageOnce();

        var src = imageWrapper.GetMat();
        if (src.Empty() || src.Rows <= 0 || src.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!MorphologicalOperationCore.TryValidateImageLayout(
                depthName,
                src.Channels(),
                out var imageDepth,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (imageDepth == MorphologicalOperationImageDepth.Cv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{MorphologicalOperationCore.FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity values."));
        }

        Mat? dst = null;
        try
        {
            dst = MorphologyExecutionHelper.Execute(
                src,
                parameters.Operation,
                parameters.KernelShape,
                parameters.KernelSize,
                parameters.KernelSize,
                parameters.Iterations,
                parameters.AnchorX,
                parameters.AnchorY);

            if (dst.Empty())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("Morphology produced an empty output image."));
            }

            if (dst.Depth() == MatType.CV_32F && !Cv2.CheckRange(dst, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{MorphologicalOperationCore.FailureCodeNonFiniteOutput}: Morphology operation '{parameters.Operation}' produced non-finite CV_32F output values."));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = dst;
            dst = null;
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                { "Operation", parameters.Operation },
                { "KernelShape", parameters.KernelShape },
                { "KernelSize", $"{parameters.KernelSize}x{parameters.KernelSize}" },
                { "Iterations", parameters.Iterations },
                { "LegacyCompatible", true }
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Legacy morphology execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Morphology execution failed: {ex.Message}"));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        MorphologyCore.ValidateParameters(@operator);

    private void LogLegacyUsageOnce()
    {
        if (Interlocked.Exchange(ref _legacyWarningLogged, 1) == 0)
        {
            Logger.LogWarning(
                "[MorphologyOperator] Legacy node is kept for compatibility. Prefer MorphologicalOperationOperator for new workflows.");
        }
    }
}
