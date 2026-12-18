// LaplacianSharpenOperator.cs
// 拉普拉斯锐化算子 - 边缘增强
// 作者：蘅芜君

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 拉普拉斯锐化算子 - 边缘增强
/// 【第三优先级】图像预处理算子扩展
/// </summary>
[OperatorMeta(
    DisplayName = "拉普拉斯锐化",
    Description = "在浮点域保留拉普拉斯响应符号，并按 dst = src - strength × laplacian 锐化。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "sharpen",
    Keywords = new[] { "laplacian", "sharpen", "signed response", "edge enhancement" },
    Version = "1.0.3"
)]
[OperatorParameterRule("KernelSize", ReasonCode = "LAPLACIAN_KERNEL_SIZE")]
[OperatorParameterRule("Scale", ReasonCode = "LAPLACIAN_SCALE")]
[OperatorParameterRule("SharpenStrength", ReasonCode = "LAPLACIAN_SHARPEN_STRENGTH")]
[OperatorOutputRule("Image", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("KernelSize", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("Scale", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("SharpenStrength", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("OutputMatType", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorOutputRule("ColorPolicy", ReasonCode = "LAPLACIAN_SHARPEN_OUTPUT")]
[OperatorImageContractProvider(typeof(LaplacianSharpenImageContractProvider))]
[OperatorGenerationDependency(typeof(LaplacianSharpenCore))]
[OperatorGenerationDependency(typeof(LaplacianSharpenImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待边缘增强锐化的输入图像，支持 CV_8U、CV_16U 或 CV_32F 位深的 1 通道灰度图或 3 通道 BGR 彩色图像。")]
[OutputPort("Image", "锐化图像", PortDataType.Image, Description = "叠加有符号拉普拉斯二阶导修正并饱和转换回原始位深与通道数的锐化输出图像。")]
[OutputPort("KernelSize", "实际核大小", PortDataType.Integer, Description = "经奇偶规范化后实际参与拉普拉斯卷积计算的奇数核尺寸（1、3、5 或 7）。")]
[OutputPort("Scale", "实际拉普拉斯缩放", PortDataType.Float, Description = "本次拉普拉斯算子实际应用的二阶导数响应缩放系数。")]
[OutputPort("SharpenStrength", "实际锐化强度", PortDataType.Float, Description = "本次锐化叠加公式中实际生效的锐化权重强度（0 表示恒等直通）。")]
[OutputPort("OutputMatType", "输出 Mat 类型", PortDataType.String, Description = "输出锐化图像的 OpenCV MatType 字符串（如 CV_8UC1、CV_16UC3、CV_32FC1 等，与输入一致）。")]
[OutputPort("ColorPolicy", "彩色图策略", PortDataType.String, Description = "实际执行的通道锐化策略标识：单通道返回 SingleChannel，三通道返回 LuminanceBroadcast（亮度响应广播）。")]
[OperatorParam("KernelSize", "核大小", "int", Description = "范围 1-7；偶数按兼容规则向上规范化为下一奇数，并在输出元数据返回实际值。", DefaultValue = 3, Min = 1, Max = 7)]
[OperatorParam("Scale", "缩放因子", "double", Description = "缩放有符号 Laplacian 响应。", DefaultValue = 1.0, Min = 0.1, Max = 10.0)]
[OperatorParam("SharpenStrength", "锐化强度", "double", Description = "公式 dst = src - SharpenStrength × laplacian；0 为严格恒等。", DefaultValue = 1.0, Min = 0.0, Max = 5.0)]
[AlgorithmInfo(
    Name = "有符号浮点拉普拉斯二阶导数图像锐化",
    CoreApi = "LaplacianSharpenCore.TryParseParameters / Cv2.CheckRange / Cv2.Split / Cv2.Laplacian / Cv2.AddWeighted / Mat.ConvertTo",
    ImplementationStrategy = "前置严格校验参数与 CV_32F 输入有限性，在 CV_64F 连续双精度浮点域提取无整数二次量化损失的精确亮度（Y = 0.114*B + 0.587*G + 0.299*R）并计算保留正负符号的拉普拉斯二阶微分响应（三通道彩色图将有符号亮度二阶导等量广播回 BGR 三通道），按 dst = src - SharpenStrength × Scale × laplacian 线性叠加后经有限性门禁饱和转换回输入原始位深。",
    TimeComplexity = "O(W×H×K²)",
    TypicalLatency = "百万像素图像在 3×3 或 5×5 核尺寸下浮点拉普拉斯锐化耗时约 2~5 毫秒（SharpenStrength=0 时经输入有限性校验后直接克隆原图）",
    SpaceComplexity = "O(W×H×C)",
    SuitableUseCases = new[] { "轻微离焦模糊的条码边缘、刻印字符、PCB 走线或精密零件轮廓的边缘陡峭度增强", "彩色工业图像在不引入独立通道伪彩边缘（色边）与整数灰度二次量化阶梯噪声前提下的亮度细节锐化" },
    UnsuitableUseCases = new[] { "未经平滑预处理的高传感器噪声或强颗粒背景图像直接大幅锐化（二阶微分会急剧放大高频噪点）", "四通道（BGRA）或双精度浮点（CV_64F）图像输入（当前准入校验会直接拒绝）" },
    KnownLimitations = new[] { "仅支持 1 通道或 3 通道且位深为 CV_8U、CV_16U 或 CV_32F 的输入图像", "彩色图像固定采用连续浮点亮度通道拉普拉斯响应向 BGR 等量广播（LuminanceBroadcast），对等亮度纯色度跳变边界不产生锐化响应" },
    Dependencies = new[] { "OpenCvSharp" }
)]
public class LaplacianSharpenOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.LaplacianSharpen;

    public LaplacianSharpenOperator(ILogger<LaplacianSharpenOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        if (!LaplacianSharpenCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!LaplacianSharpenCore.IsSupportedImageLayout(depthName, src.Channels(), out _, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        // 前置非有限浮点门禁：无论 SharpenStrength > 0 还是 == 0，均拦截 NaN / ±Infinity 穿透
        if (src.Depth() == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{LaplacianSharpenCore.FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity values."));
        }

        Mat? dst = null;
        try
        {
            var colorPolicy = LaplacianSharpenCore.ResolveColorPolicyName(src.Channels());
            if (parameters.IsIdentity)
            {
                dst = src.Clone();
            }
            else if (!TryApplySignedLaplacianSharpen(src, parameters, out dst, out var sharpenError) || dst == null)
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(sharpenError));
            }

            if (dst.Depth() == MatType.CV_32F && !Cv2.CheckRange(dst, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{LaplacianSharpenCore.FailureCodeNonFiniteOutput}: Sharpened CV_32F output contains NaN or Infinity values."));
            }

            var outputMat = dst;
            dst = null;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                { "KernelSize", parameters.EffectiveKernelSize },
                { "Scale", parameters.Scale },
                { "SharpenStrength", parameters.SharpenStrength },
                { "OutputMatType", outputMat.Type().ToString() },
                { "ColorPolicy", colorPolicy }
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Laplacian sharpen execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"拉普拉斯锐化执行失败: {ex.Message}"));
        }
        finally
        {
            dst?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        LaplacianSharpenCore.ValidateParameters(@operator);

    private static bool TryApplySignedLaplacianSharpen(
        Mat src,
        LaplacianSharpenParameters parameters,
        out Mat? dst,
        out string error)
    {
        dst = null;
        error = string.Empty;

        var channels = src.Channels();
        var workingType = MatType.MakeType(MatType.CV_64F, channels);
        using var src64 = new Mat();
        src.ConvertTo(src64, workingType);

        using var signedLaplacian64 = new Mat();
        using var sharpened64 = new Mat();
        var factor = -parameters.SharpenStrength * parameters.Scale;

        if (channels == 3)
        {
            using var gray64 = ExtractContinuousLuminance64(src64);
            Cv2.Laplacian(
                gray64,
                signedLaplacian64,
                MatType.CV_64F,
                parameters.EffectiveKernelSize,
                scale: 1.0,
                delta: 0.0,
                BorderTypes.Default);

            using var laplacian3C64 = new Mat();
            Cv2.Merge(new[] { signedLaplacian64, signedLaplacian64, signedLaplacian64 }, laplacian3C64);
            Cv2.AddWeighted(src64, 1.0, laplacian3C64, factor, 0.0, sharpened64);
        }
        else
        {
            Cv2.Laplacian(
                src64,
                signedLaplacian64,
                MatType.CV_64F,
                parameters.EffectiveKernelSize,
                scale: 1.0,
                delta: 0.0,
                BorderTypes.Default);
            Cv2.AddWeighted(src64, 1.0, signedLaplacian64, factor, 0.0, sharpened64);
        }

        if (!Cv2.CheckRange(sharpened64, quiet: true))
        {
            error = $"{LaplacianSharpenCore.FailureCodeNonFiniteOutput}: Intermediate floating-point Laplacian response overflowed to a non-finite value.";
            return false;
        }

        var candidateDst = new Mat();
        try
        {
            sharpened64.ConvertTo(candidateDst, src.Type());
            if (candidateDst.Depth() == MatType.CV_32F && !Cv2.CheckRange(candidateDst, quiet: true))
            {
                candidateDst.Dispose();
                error = $"{LaplacianSharpenCore.FailureCodeNonFiniteOutput}: Sharpened CV_32F output overflowed to NaN or Infinity.";
                return false;
            }

            dst = candidateDst;
            return true;
        }
        catch
        {
            candidateDst.Dispose();
            throw;
        }
    }

    private static Mat ExtractContinuousLuminance64(Mat src64Bgr)
    {
        Cv2.Split(src64Bgr, out var bgrChannels);
        try
        {
            using var bg64 = new Mat();
            var gray64 = new Mat();
            try
            {
                Cv2.AddWeighted(
                    bgrChannels[0],
                    LaplacianSharpenCore.LuminanceBlueWeight,
                    bgrChannels[1],
                    LaplacianSharpenCore.LuminanceGreenWeight,
                    0.0,
                    bg64);
                Cv2.ScaleAdd(
                    bgrChannels[2],
                    LaplacianSharpenCore.LuminanceRedWeight,
                    bg64,
                    gray64);
                return gray64;
            }
            catch
            {
                gray64.Dispose();
                throw;
            }
        }
        finally
        {
            foreach (var channel in bgrChannels)
            {
                channel.Dispose();
            }
        }
    }
}
