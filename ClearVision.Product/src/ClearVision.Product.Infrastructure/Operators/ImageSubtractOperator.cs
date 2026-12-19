// ImageSubtractOperator.cs
// 图像相减算子
// 计算两幅图像差分并输出差值结果
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "图像减法",
    Description = "计算两张图像的相减结果或绝对差值。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "subtract"
)]
[OperatorImageContractProvider(typeof(ImageSubtractImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageSubtractCore))]
[OperatorGenerationDependency(typeof(ImageSubtractImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "双图像逐像素差分与差异统计",
    CoreApi = "ImageSubtractCore.TryResolveParameters / ImageSubtractCore.EvaluatePairLayout / Cv2.CheckRange / Cv2.Resize / Cv2.Absdiff / Cv2.Subtract / Cv2.Split / Cv2.MinMaxLoc / Cv2.Mean",
    ImplementationStrategy = "前置严格校验参数与双图位深/通道一致性（支持 CV_8U/CV_16U/CV_32F × 1/3/4 通道，CV_32F 前置有限值门禁）；当 Image2 与 Image1 分辨率不同时先将 Image2 双线性缩放至 Image1 尺寸，按 AbsoluteDiff 执行绝对差值 Cv2.Absdiff 或单向饱和减法 Cv2.Subtract，对 CV_32F 执行后置有限值门禁，随后按位深无损精度（8U 保持标准灰度转换，16U/32F 多通道采用双精度线性亮度组合 0.114*B+0.587*G+0.299*R）统计全局最小、最大及平均差值。",
    TimeComplexity = "O(W_1×H_1×C)",
    TypicalLatency = "纯向量化逐像素减法与极值均值归约，百万像素图像耗时通常在 1~3 毫秒以内",
    SpaceComplexity = "O(W_1×H_1×C)",
    SuitableUseCases = new[] { "固定机位下待检图像与无缺陷标准黄金模板（Golden Template）或背景底图的差分异物、漏装与划痕初筛", "连续前后两帧图像的帧间差分运动目标变化区域提取" },
    UnsuitableUseCases = new[] { "存在亚像素级定位偏移、旋转抖动或环境整体光照剧烈波动而未经配准/光照校正的双图直接相减（边缘处会产生高幅值伪差值）", "两幅输入图像通道数或位深不一致的场景（算子仅自动对齐宽高尺寸，不自动对齐通道与位深）" },
    KnownLimitations = new[] { "在无符号整数图像（如 CV_8U/CV_16U）且 AbsoluteDiff=false 时，Image1 < Image2 的负差值会被饱和截断为 0，仅保留 Image1 比 Image2 更亮的差异", "Image1 与 Image2 的通道数及位深必须相同；对于多通道（BGR/BGRA）图像，Min/Max/MeanDifference 按亮度权重 0.114*B+0.587*G+0.299*R 计算全局差异标量" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image1", "输入图像1", PortDataType.Image, IsRequired = true, Description = "作为输出尺寸基准与被减数的第一幅输入图像（如当前待检图），通道数与位深须与输入图像2一致。")]
[InputPort("Image2", "输入图像2", PortDataType.Image, IsRequired = true, Description = "作为减数或参考基准的第二幅输入图像（如背景图或标准模板）；尺寸不同时自动缩放至输入图像1尺寸。")]
[OutputPort("Image", "差分图像", PortDataType.Image, Description = "逐像素计算得到的绝对差值图像或单向饱和相减结果图像，尺寸、通道数及位深与输入图像1相同。")]
[OutputPort("MinDifference", "最小差值", PortDataType.Float, Description = "差分图像（多通道转为单通道灰度后）的全局最小像素差值。")]
[OutputPort("MaxDifference", "最大差值", PortDataType.Float, Description = "差分图像（多通道转为单通道灰度后）的全局最大像素差值，常用于判断是否存在显著异常差异。")]
[OutputPort("MeanDifference", "平均差值", PortDataType.Float, Description = "差分图像（多通道转为单通道灰度后）的全局平均像素差值，反映两幅图像的整体变化强度。")]
[OperatorParam("AbsoluteDiff", "Absolute Diff", "bool", Description = "差值计算模式：true 计算对称绝对差值 |Image1 - Image2|，false 计算单向饱和差值 max(0, Image1 - Image2)（整数位深下）。", DefaultValue = true)]
public class ImageSubtractOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ImageSubtract;

    public ImageSubtractOperator(ILogger<ImageSubtractOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ImageSubtractCore.TryResolveInputEntries(
                inputs,
                out var image1Key,
                out var rawImage1,
                out var image2Key,
                out var rawImage2,
                out var inputEntryError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputEntryError));
        }

        // 原位规范化大小写非标准端口键，确保统一触发运行时图像契约校验与基类生命周期释放
        var hadNonCanonicalPortKey = false;
        if (inputs is not null)
        {
            if (!string.Equals(image1Key, "Image1", StringComparison.Ordinal))
            {
                inputs.Remove(image1Key);
                inputs["Image1"] = rawImage1!;
                hadNonCanonicalPortKey = true;
            }

            if (!string.Equals(image2Key, "Image2", StringComparison.Ordinal))
            {
                inputs.Remove(image2Key);
                inputs["Image2"] = rawImage2!;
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

        if (!TryGetInputImage(inputs, "Image1", out var image1Wrapper) || image1Wrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image1 is required."));
        }

        if (!TryGetInputImage(inputs, "Image2", out var image2Wrapper) || image2Wrapper is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Image2 is required."));
        }

        if (!ImageSubtractCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var src1 = image1Wrapper.GetMat();
        var src2 = image2Wrapper.GetMat();
        if (src1.Empty() || src1.Rows <= 0 || src1.Cols <= 0 ||
            src2.Empty() || src2.Rows <= 0 || src2.Cols <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depth1Name = ImageInputRuntimeContractEvaluator.ToDepthName(src1.Depth());
        var depth2Name = ImageInputRuntimeContractEvaluator.ToDepthName(src2.Depth());
        var layoutDecision = ImageSubtractCore.EvaluatePairLayout(
            depth1Name,
            src1.Channels(),
            src1.Width,
            src1.Height,
            depth2Name,
            src2.Channels(),
            src2.Width,
            src2.Height,
            out var depth);
        if (!layoutDecision.IsSuccess)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutDecision.Message));
        }

        if (depth == ImageSubtractDepth.Cv32F)
        {
            if (!Cv2.CheckRange(src1, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageSubtractCore.FailureCodeNonFiniteInput}: Input port Image1 ({src1.Type()}) contains NaN or Infinity values."));
            }

            if (!Cv2.CheckRange(src2, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageSubtractCore.FailureCodeNonFiniteInput}: Input port Image2 ({src2.Type()}) contains NaN or Infinity values."));
            }
        }

        Mat? resized2 = null;
        Mat? dst = null;
        Mat? statsSource = null;
        try
        {
            dst = new Mat();
            if (layoutDecision.Kind == ImageSubtractAlignmentKind.ResizeToReference)
            {
                resized2 = new Mat();
                Cv2.Resize(src2, resized2, src1.Size());

                if (depth == ImageSubtractDepth.Cv32F && !Cv2.CheckRange(resized2, quiet: true))
                {
                    return Task.FromResult(OperatorExecutionOutput.Failure(
                        $"{ImageSubtractCore.FailureCodeNonFiniteOutput}: Image2 produced NaN or Infinity after resizing to {src1.Width}x{src1.Height}."));
                }

                ApplySubtract(src1, resized2, dst, parameters.AbsoluteDiff);
            }
            else
            {
                ApplySubtract(src1, src2, dst, parameters.AbsoluteDiff);
            }

            // 后置有限值门禁：拦截如 +3.0e38f 与 -3.0e38f 相减/Absdiff 上溢为 +Infinity
            if (depth == ImageSubtractDepth.Cv32F && !Cv2.CheckRange(dst, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{ImageSubtractCore.FailureCodeNonFiniteOutput}: Subtraction result ({dst.Type()}) overflowed to NaN or Infinity."));
            }

            statsSource = BuildLosslessStatsGray(dst, depth);
            Cv2.MinMaxLoc(statsSource, out double minVal, out double maxVal);
            var mean = Cv2.Mean(statsSource).Val0;

            if (!ImageSubtractCore.ValidateFiniteStatistics(minVal, maxVal, mean, out _, out var statsError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(statsError));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var outputMat = dst;
            dst = null;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                { "AbsoluteDiff", parameters.AbsoluteDiff },
                { "MinDifference", minVal },
                { "MaxDifference", maxVal },
                { "MeanDifference", mean }
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "ImageSubtract execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"图像减法执行失败: {ex.Message}"));
        }
        finally
        {
            statsSource?.Dispose();
            resized2?.Dispose();
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ImageSubtractCore.ValidateParameters(@operator);

    private static void ApplySubtract(Mat src1, Mat src2, Mat dst, bool absoluteDiff)
    {
        if (absoluteDiff)
        {
            Cv2.Absdiff(src1, src2, dst);
        }
        else
        {
            Cv2.Subtract(src1, src2, dst);
        }
    }

    private static Mat BuildLosslessStatsGray(Mat diff, ImageSubtractDepth depth)
    {
        if (diff.Channels() == 1)
        {
            return diff.Clone();
        }

        if (depth == ImageSubtractDepth.Cv8U)
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(diff);
        }

        // 16U / 32F 多通道采用双精度线性亮度组合，避免整数位深截断与单精度中间溢出
        Mat[]? channels = null;
        var gray64 = new Mat();
        try
        {
            Cv2.Split(diff, out channels);
            using var b64 = new Mat();
            using var g64 = new Mat();
            using var r64 = new Mat();
            using var bg64 = new Mat();

            channels[0].ConvertTo(b64, MatType.CV_64FC1);
            channels[1].ConvertTo(g64, MatType.CV_64FC1);
            channels[2].ConvertTo(r64, MatType.CV_64FC1);

            Cv2.AddWeighted(
                b64,
                ImageSubtractCore.LuminanceBlueWeight,
                g64,
                ImageSubtractCore.LuminanceGreenWeight,
                0.0,
                bg64,
                (int)MatType.CV_64F);
            Cv2.ScaleAdd(r64, ImageSubtractCore.LuminanceRedWeight, bg64, gray64);

            var result = gray64;
            gray64 = null;
            return result;
        }
        finally
        {
            gray64?.Dispose();
            if (channels is not null)
            {
                foreach (var ch in channels)
                {
                    ch?.Dispose();
                }
            }
        }
    }
}
