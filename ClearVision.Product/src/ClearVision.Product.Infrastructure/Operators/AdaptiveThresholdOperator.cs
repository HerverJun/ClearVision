using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 局部邻域自适应阈值分割算子。
/// 支持 CV_8U / CV_16U / CV_32F（1/3/4 通道）保精度局部均值与高斯加权均值分割；
/// 参数 C 直接作用于当前图像位深的原生灰度强度单位（8U 为 0~255 灰阶，16U 为 0~65535 原生灰阶，32F 为原生浮点强度单位）。
/// </summary>
[OperatorMeta(
    DisplayName = "自适应阈值",
    Description = "根据局部均值或高斯加权均值进行自适应阈值分割，适合光照不均场景。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "adaptive-threshold",
    Keywords = new[] { "adaptive", "threshold", "local threshold", "mean", "gaussian" },
    Version = "1.1.0"
)]
[OperatorImageContractProvider(typeof(AdaptiveThresholdImageContractProvider))]
[OperatorGenerationDependency(typeof(AdaptiveThresholdCore))]
[OperatorGenerationDependency(typeof(AdaptiveThresholdImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[AlgorithmInfo(
    Name = "保精度局部邻域自适应阈值分割",
    CoreApi = "AdaptiveThresholdCore.TryParseParameters -> Cv2.CheckRange(32F) -> EnsureSingleChannelGray -> CV_64FC1(Cv2.BoxFilter / Cv2.GaussianBlur, BorderTypes.Replicate) -> Cv2.Compare -> RestoreBinaryMaskToSourceDepth",
    ImplementationStrategy = "将 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入图像在源位深下转换为单通道灰度（严禁将 16U/32F 量化截断为 8 位字节），提升至 CV_64FC1 连续双精度浮点域，按 BORDER_REPLICATE 边界计算奇数邻域窗口的算术均值或高斯加权均值（OpenCV getGaussianKernel 标准 sigma），直接以当前位深原生灰度强度单位减去常数 C 动态判定每像素极性，最后按源位深比例输出二值图像。",
    TimeComplexity = "O(W*H)（盒式均值分离滑动）至 O(W*H*B)（一维可分离高斯卷积，B 为奇数窗口尺寸）",
    TypicalLatency = "1080p 灰度图像通常 < 4 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "存在渐晕、阴影或梯度光照不均的文档、字符及表面微弱对比度缺陷二值化分割。", "16 位工业相机高动态范围场景下同时存在全局大幅亮暗跨度与局部微弱灰阶差目标的保精度提取。" },
    UnsuitableUseCases = new[] { "大面积纯色无纹理背景区域（当窗口内无目标且 C 过小或为负值时易将微弱底噪放大为伪前景）。", "目标实心尺寸远大于邻域窗口上限（255 px）导致目标内部中心被局部均值吞没的大块区域。" },
    KnownLimitations = new[] { "BlockSize 严格要求为 3~255 范围内的奇数整型，传入偶数或非整数将直接失败关闭而非静默篡改。", "常数偏移量 C 直接作用于当前图像位深的灰度强度单位（8U 为 0~255 灰阶，16U 为 0~65535 原生灰阶，32F 为原生浮点强度单位），跨位深迁移流程时需按对应物理量程设定 C。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待分割的灰度图或彩色图像（支持 CV_8U/CV_16U/CV_32F 的 1/3/4 通道输入，多通道自动保位深转为单通道灰度并在双精度浮点域计算局部阈值）。")]
[OutputPort("Image", "二值图像", PortDataType.Image, Description = "自适应局部阈值分割后的单通道二值图像（位深与准入灰度图严格一致：CV_8UC1 / CV_16UC1 / CV_32FC1）。")]
[OperatorParam("MaxValue", "Max Value", "double", DefaultValue = 255.0, Min = 0.0, Max = 255.0, Description = "满足阈值条件像素赋予的前景灰度值（8 位标称基准 0~255；16U 自动按 MaxValue/255*65535 缩放，32F 按 MaxValue/255 缩放至 [0,1]）。")]
[OperatorParam("AdaptiveMethod", "Adaptive Method", "enum", DefaultValue = "Gaussian", Options = new[] { "Gaussian|高斯加权均值", "Mean|局部算术均值" }, Description = "局部阈值计算方法：高斯加权均值抗噪更平滑，算术均值对阶跃边缘响应更快。")]
[OperatorParam("ThresholdType", "Threshold Type", "enum", DefaultValue = "Binary", Options = new[] { "Binary|正向二值化", "BinaryInv|反向二值化" }, Description = "二值化极性：正向将高于局部阈值（localMean - C）的像素置为前景值，反向将不高于局部阈值的像素置为前景值。")]
[OperatorParam("BlockSize", "Block Size", "int", DefaultValue = 11, Min = 3, Max = 255, Description = "计算局部阈值的邻域窗口边长（严格要求 3~255 px 奇数整型，偶数将拒绝执行）。")]
[OperatorParam("C", "C", "double", DefaultValue = 2.0, Min = -65535.0, Max = 65535.0, Description = "从局部均值或高斯加权均值中减去的常数偏移量（直接作用于当前图像位深的灰度强度单位：8U 为 0~255 灰阶，16U 为 0~65535 原生灰阶，32F 为原生浮点强度单位）。")]
public class AdaptiveThresholdOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.AdaptiveThreshold;

    public AdaptiveThresholdOperator(ILogger<AdaptiveThresholdOperator> logger) : base(logger)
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
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided."));
        }

        if (!AdaptiveThresholdCore.TryParseParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!AdaptiveThresholdCore.IsSupportedImageLayout(depthName, src.Channels(), out _, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (depthName == AdaptiveThresholdCore.DepthCv32F && !Cv2.CheckRange(src, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"{AdaptiveThresholdCore.FailureCodeNonFiniteInput}: Input CV_32F image contains NaN or Infinity values."));
        }

        Mat? binary = null;
        try
        {
            using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
            if (depthName == AdaptiveThresholdCore.DepthCv32F &&
                src.Channels() != 1 &&
                !Cv2.CheckRange(gray, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{AdaptiveThresholdCore.FailureCodeNonFiniteInput}: Grayscale conversion of CV_32F input produced non-finite values."));
            }

            using var gray64 = new Mat();
            gray.ConvertTo(gray64, MatType.CV_64FC1);

            using var localMean64 = new Mat();
            var kernelSize = new Size(parameters.BlockSize, parameters.BlockSize);
            if (parameters.AdaptiveMethod == AdaptiveThresholdKernelMethod.Mean)
            {
                Cv2.BoxFilter(
                    gray64,
                    localMean64,
                    MatType.CV_64FC1,
                    kernelSize,
                    new Point(-1, -1),
                    normalize: true,
                    borderType: BorderTypes.Replicate);
            }
            else
            {
                Cv2.GaussianBlur(
                    gray64,
                    localMean64,
                    kernelSize,
                    sigmaX: 0,
                    sigmaY: 0,
                    borderType: BorderTypes.Replicate);
            }

            if (!Cv2.CheckRange(localMean64, quiet: true))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    $"{AdaptiveThresholdCore.FailureCodeNonFiniteOutput}: Local adaptive mean overflowed to a non-finite value."));
            }

            var relEps = 8.0 * parameters.BlockSize * AdaptiveThresholdCore.DoubleMachineEpsilon;
            using var absGray = new Mat();
            using var absMean = new Mat();
            using var maxMag = new Mat();
            using var threshold64 = new Mat();
            Cv2.Absdiff(gray64, Scalar.All(0), absGray);
            Cv2.Absdiff(localMean64, Scalar.All(0), absMean);
            Cv2.Max(absGray, absMean, maxMag);
            Cv2.ScaleAdd(maxMag, relEps, localMean64, threshold64);
            if (parameters.C != 0.0)
            {
                Cv2.Subtract(threshold64, new Scalar(parameters.C), threshold64);
            }

            var cmpType = parameters.ThresholdType == AdaptiveThresholdPolarity.Binary
                ? CmpType.GT
                : CmpType.LE;
            using var binary8 = new Mat();
            Cv2.Compare(gray64, threshold64, binary8, cmpType);
            binary = OperatorImageDepthHelper.RestoreBinaryMaskToSourceDepth(binary8, gray, parameters.MaxValue);

            var outputMat = binary;
            binary = null;

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(outputMat, new Dictionary<string, object>
            {
                ["AdaptiveMethod"] = parameters.CanonicalAdaptiveMethod,
                ["ThresholdType"] = parameters.CanonicalThresholdType,
                ["BlockSize"] = parameters.BlockSize,
                ["C"] = parameters.C,
                ["InputBitDepth"] = gray.Depth().ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["OutputMatType"] = outputMat.Type().ToString()
            })));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "Adaptive threshold execution failed.");
            return Task.FromResult(OperatorExecutionOutput.Failure($"Adaptive threshold execution failed: {ex.Message}"));
        }
        finally
        {
            binary?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        AdaptiveThresholdCore.ValidateParameters(@operator);
}
