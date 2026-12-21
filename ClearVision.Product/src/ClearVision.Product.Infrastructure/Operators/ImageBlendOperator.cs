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
[OperatorImageContractProvider(typeof(ImageBlendImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageBlendCore))]
[OperatorGenerationDependency(typeof(ImageBlendImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "前景背景线性透明加权融合（Alpha Blending）",
    CoreApi = "ImageBlendCore.TryResolveParameters / ImageBlendCore.ComputeAlignmentPlan / Cv2.CheckRange / Cv2.Resize / Cv2.AddWeighted",
    ImplementationStrategy = "严格校验 Alpha/Beta/Gamma 参数与双端口输入契约（CV_8U/CV_16U/CV_32F × C1/C3/C4，背景与前景类型必须完全一致），对 CV_32F 输入执行有限值门禁；当背景与前景分辨率不一致时调用 Cv2.Resize 将前景缩放至背景尺寸，再显式指定目标位深调用 Cv2.AddWeighted 按 dst = saturate(Background×Alpha + Foreground×Beta + Gamma) 执行全局线性混合，并对 CV_32F 输出执行溢出有限值门禁。",
    TimeComplexity = "O(W_bg×H_bg×C)",
    TypicalLatency = "纯 SIMD 向量化线性乘加运算，百万像素图像融合耗时通常在 1~3 毫秒内",
    SpaceComplexity = "O(W_bg×H_bg×C)",
    SuitableUseCases = new[] { "将伪彩色热力图、分割掩膜渲染图或标准模板半透明叠加到原始采集图像上进行可视化比对", "双曝光或双视角已配准同规格图像的固定比例平滑过渡混合" },
    UnsuitableUseCases = new[] { "基于第四通道（BGRA 逐像素 Alpha 掩膜）的非矩形抠图透明合成（本算子使用全局标量权重而非逐像素 Alpha 通道）", "通道数或数值位深不一致的前景与背景直接混合（需先统一色彩空间与位深，或改用图像加法算子）" },
    KnownLimitations = new[] { "背景与前景图像的通道数和数值位深（MatType）必须完全一致，否则算子会在执行前失败关闭（IMAGE_TYPE_MISMATCH）", "仅支持 CV_8U/CV_16U/CV_32F 与 1/3/4 通道；Alpha 与 Beta 独立配置在 [0, 1] 区间，不会自动强制约束 Alpha + Beta = 1" },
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageBlendCore.TryResolveInputEntries(
                inputs,
                out var backgroundKey,
                out var rawBackground,
                out var foregroundKey,
                out var rawForeground,
                out var inputEntryError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputEntryError));
        }

        // 原位规范化大小写非标准端口键（如 "background" / "foreground"），防止 ImageWrapper 泄漏并统一触发运行时契约校验
        var hadNonCanonicalPortKey = false;
        if (inputs is not null)
        {
            if (!string.Equals(backgroundKey, ImageBlendCore.BackgroundPortName, StringComparison.Ordinal))
            {
                inputs.Remove(backgroundKey);
                inputs[ImageBlendCore.BackgroundPortName] = rawBackground!;
                hadNonCanonicalPortKey = true;
            }

            if (!string.Equals(foregroundKey, ImageBlendCore.ForegroundPortName, StringComparison.Ordinal))
            {
                inputs.Remove(foregroundKey);
                inputs[ImageBlendCore.ForegroundPortName] = rawForeground!;
                hadNonCanonicalPortKey = true;
            }
        }

        if (hadNonCanonicalPortKey &&
            !ImageInputRuntimeContractEvaluator.TryValidate(
                GetType(),
                OperatorType,
                @operator,
                inputs,
                out var runtimeContractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(runtimeContractError));
        }

        if (!TryGetInputImage(inputs, ImageBlendCore.BackgroundPortName, out var bgWrapper) || bgWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供背景图像(Background)"));
        }

        if (!TryGetInputImage(inputs, ImageBlendCore.ForegroundPortName, out var fgWrapper) || fgWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供前景图像(Foreground)"));
        }

        if (!ImageBlendCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var background = bgWrapper.GetMat();
        var foreground = fgWrapper.GetMat();

        if (background.Empty() || background.Rows <= 0 || background.Cols <= 0 ||
            foreground.Empty() || foreground.Rows <= 0 || foreground.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var bgDepthName = ImageInputRuntimeContractEvaluator.ToDepthName(background.Depth());
        if (!ImageBlendCore.TryValidateImageLayout(
                bgDepthName,
                background.Channels(),
                ImageBlendCore.BackgroundPortName,
                out var bgDepth,
                out _,
                out var bgLayoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(bgLayoutError));
        }

        var fgDepthName = ImageInputRuntimeContractEvaluator.ToDepthName(foreground.Depth());
        if (!ImageBlendCore.TryValidateImageLayout(
                fgDepthName,
                foreground.Channels(),
                ImageBlendCore.ForegroundPortName,
                out var fgDepth,
                out _,
                out var fgLayoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(fgLayoutError));
        }

        // 前置非有限浮点门禁：拦截 Background / Foreground 中的 NaN 或 ±Infinity
        if (bgDepth == ImageBlendDepth.Cv32F && !Cv2.CheckRange(background, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{ImageBlendCore.FailureCodeNonFiniteInput}: 输入端口 Background ({background.Type()}) 包含 NaN 或 Infinity 非有限像素值。"));
        }

        if (fgDepth == ImageBlendDepth.Cv32F && !Cv2.CheckRange(foreground, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{ImageBlendCore.FailureCodeNonFiniteInput}: 输入端口 Foreground ({foreground.Type()}) 包含 NaN 或 Infinity 非有限像素值。"));
        }

        var alignmentPlan = ImageBlendCore.ComputeAlignmentPlan(
            background.Width,
            background.Height,
            bgDepth,
            background.Channels(),
            foreground.Width,
            foreground.Height,
            fgDepth,
            foreground.Channels());
        if (!alignmentPlan.IsSuccess)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(alignmentPlan.Message));
        }

        Mat? resizedFg = null;
        Mat? dst = null;
        try
        {
            Mat foregroundForBlend;
            if (alignmentPlan.RequiresResize)
            {
                resizedFg = new Mat();
                Cv2.Resize(foreground, resizedFg, background.Size(), 0, 0, InterpolationFlags.Linear);
                foregroundForBlend = resizedFg;
            }
            else
            {
                foregroundForBlend = foreground;
            }

            dst = new Mat();
            Cv2.AddWeighted(
                background,
                parameters.Alpha,
                foregroundForBlend,
                parameters.Beta,
                parameters.Gamma,
                dst,
                (int)background.Depth());

            // 后置非有限浮点门禁：拦截极端 CV_32F 大值加权求和上溢为 ±Infinity / NaN
            if (dst.Depth() == MatType.CV_32F && !Cv2.CheckRange(dst, quiet: true))
            {
                var overflowType = dst.Type();
                dst.Dispose();
                dst = null;
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageBlendCore.FailureCodeNonFiniteOutput}: 融合结果 ({overflowType}) 发生浮点溢出，包含 NaN 或 Infinity 非有限值。"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = dst;
            dst = null;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                { "Alpha", parameters.Alpha },
                { "Beta", parameters.Beta },
                { "Gamma", parameters.Gamma }
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "ImageBlend execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"图像融合执行失败: {ex.Message}"));
        }
        finally
        {
            resizedFg?.Dispose();
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageBlendCore.ValidateParameters(@operator);
}
