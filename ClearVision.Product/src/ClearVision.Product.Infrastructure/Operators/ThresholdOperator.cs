using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "全局阈值处理",
    Description = "执行全局阈值处理，支持二值、反二值、截断、ToZero 以及 Otsu/Triangle 自动阈值。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "threshold",
    Keywords = new[] { "threshold", "binarize", "segmentation", "otsu", "triangle", "二值化", "Threshold" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "契约驱动多模式全局阈值分割",
    CoreApi = "ThresholdCore.TryResolveParameters -> ImageInputRuntimeContractEvaluator.TryValidateResolvedMode -> Cv2.CheckRange -> Cv2.CvtColor(可选) -> Cv2.Threshold",
    ImplementationStrategy = "先通过纯托管 ThresholdCore 按 InvariantCulture 严格校验阈值模式组合（支持 UseOtsu 兼容标志叠加、枚举名及带标签选项解析）与源 Mat 位深动态值域（含 CV_32F 单精度有限值溢出门禁），前后置校验浮点像素有限性，将多通道图像转为灰度并保持源位深，调用 Cv2.Threshold 执行全局固定阈值或 Otsu/Triangle 直方图自动阈值分割。",
    TimeComplexity = "O(W*H)（Otsu 与 Triangle 额外包含直方图遍历开销）",
    TypicalLatency = "1080p 8 位图像通常 < 1.5 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "光照均匀、前景与背景对比鲜明的快速全局二值化（Binary/BinaryInv）或高光限幅截断（Trunc/ToZero）。", "具有典型双峰灰度直方图（Otsu）或大面积背景配窄单峰弱前景（Triangle）的无参数自动全局分割。" },
    UnsuitableUseCases = new[] { "存在强烈局部阴影、弧面反光或渐变背景照明的场景（应改用 AdaptiveThreshold 或 BlobAnalysis 局部动态阈值）。" },
    KnownLimitations = new[] { "Otsu 仅验证准入 CV_8U/CV_16U，Triangle 仅准入 CV_8U，高深位有符号与浮点图像仅支持固定阈值模式。", "当传入的 Threshold 或 MaxValue 超出输入图像位深允许的值域（如 8U 下超出 0~255 或 32F 下超出单精度有限范围）时，运行时契约会直接返回失败而非静默截断。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ThresholdImageContractProvider))]
[OperatorGenerationDependency(typeof(ThresholdCore))]
[OperatorGenerationDependency(typeof(ThresholdImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待阈值处理的单通道灰度图或 3/4 通道彩色图（按图像契约支持 8U/16U/16S/32F/64F，自动阈值 Otsu/Triangle 受契约位深约束）。")]
[OutputPort("Image", "阈值图像", PortDataType.Image, Description = "全局阈值分割或截断后的单通道输出图像，位深严格保持与准入灰度图一致。")]
[OperatorParameterRule("UseOtsu", Deprecated = true, ReasonCode = "THRESHOLD_USE_OTSU_COMPATIBILITY_ALIAS")]
[OperatorParam("Threshold", "Threshold", "double", Description = "输入像素数值域中的阈值；合法范围在运行时按 Mat 位深校验。", DefaultValue = 127.0)]
[OperatorParam("MaxValue", "Max Value", "double", Description = "输出像素数值域中的最大值；合法范围在运行时按 Mat 位深校验。", DefaultValue = 255.0)]
[OperatorParam("Type", "Type", "enum", DefaultValue = "0", Options = new[] { "0|Binary (正向二值化)", "1|Binary Inv (反向二值化)", "2|Trunc (截断至阈值)", "3|To Zero (低于阈值归零)", "4|To Zero Inv (高于阈值归零)", "8|Otsu (大津最大类间方差)", "16|Triangle (三角法自动阈值)" }, Description = "OpenCV 全局阈值模式编码：支持固定阈值二值化/截断/归零，以及适用于双峰直方图的 Otsu 或单峰偏态直方图的 Triangle 自动阈值。")]
[OperatorParam("UseOtsu", "Use Otsu", "bool", Description = "兼容旧工程的 Otsu 标志；true 时向 Type 添加 Otsu，不覆盖基础 Binary/BinaryInv 模式。", DefaultValue = false)]
public class ThresholdOperator : OperatorBase, IOperatorExecutor
{
    private const string ImagePortName = "Image";

    private static readonly ImageInputContract ThresholdImageContract =
        new ThresholdImageContractProvider()
            .GetContracts(OperatorType.Thresholding, [ImagePortName], OperatorLifecycle.Stable)
            .Single();

    public override OperatorType OperatorType => OperatorType.Thresholding;

    public ThresholdOperator(ILogger<ThresholdOperator> logger) : base(logger)
    {
    }

    public new Task<OperatorExecutionOutput> ExecuteAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default) =>
        ExecuteWithLifecycleAsync(@operator, inputs, cancellationToken);

    public new Task<OperatorExecutionOutput> ExecuteWithLifecycleAsync(
        Operator @operator,
        Dictionary<string, object>? inputs = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        MigrateSingleNonCanonicalImageKey(inputs);
        var evaluatorOperator = ThresholdCore.CreateEvaluatorCompatibleOperatorOrSelf(@operator);
        return base.ExecuteWithLifecycleAsync(evaluatorOperator, inputs, cancellationToken);
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeAndGetInputImage(inputs, out var imageWrapper, out var inputImageError) ||
            imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputImageError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (!ThresholdCore.TryResolveParameters(@operator, out var settings, out var parameterError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(parameterError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidateResolvedMode(
                OperatorType.Thresholding,
                ThresholdImageContract,
                src,
                settings.ContractMode,
                out var modeContractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(modeContractError));
        }

        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(src.Depth());
        if (!ThresholdCore.TryValidateDynamicRange(
                depthName,
                settings.ContractMode,
                settings.Threshold,
                settings.MaxValue,
                out var rangeDiagnostic))
        {
            var rangeError = ImageInputRuntimeContractEvaluator.FormatFailure(
                ThresholdCore.FailureCodeDynamicRangeUndefined,
                OperatorType.Thresholding,
                ThresholdImageContract,
                src,
                settings.ContractMode,
                rangeDiagnostic);
            return Task.FromResult(OperatorExecutionOutput.Failure(rangeError));
        }

        var isFloatingDepth = src.Depth() == MatType.CV_32F || src.Depth() == MatType.CV_64F;
        if (isFloatingDepth && !Cv2.CheckRange(src, quiet: true))
        {
            var nonFiniteInputError = ImageInputRuntimeContractEvaluator.FormatFailure(
                ThresholdCore.FailureCodeNonFiniteInput,
                OperatorType.Thresholding,
                ThresholdImageContract,
                src,
                settings.ContractMode,
                ThresholdCore.NonFiniteInputDiagnostic);
            return Task.FromResult(OperatorExecutionOutput.Failure(nonFiniteInputError));
        }

        Mat? convertedGray = null;
        Mat? binary = null;
        try
        {
            Mat graySource;
            var inputChannels = src.Channels();
            if (inputChannels == 3)
            {
                convertedGray = new Mat();
                Cv2.CvtColor(src, convertedGray, ColorConversionCodes.BGR2GRAY);
                graySource = convertedGray;
            }
            else if (inputChannels == 4)
            {
                convertedGray = new Mat();
                Cv2.CvtColor(src, convertedGray, ColorConversionCodes.BGRA2GRAY);
                graySource = convertedGray;
            }
            else
            {
                graySource = src;
            }

            if (isFloatingDepth && inputChannels != 1 && !Cv2.CheckRange(graySource, quiet: true))
            {
                var nonFiniteGrayError = ImageInputRuntimeContractEvaluator.FormatFailure(
                    ThresholdCore.FailureCodeNonFiniteInput,
                    OperatorType.Thresholding,
                    ThresholdImageContract,
                    src,
                    settings.ContractMode,
                    ThresholdCore.NonFiniteGrayConversionDiagnostic);
                return Task.FromResult(OperatorExecutionOutput.Failure(nonFiniteGrayError));
            }

            cancellationToken.ThrowIfCancellationRequested();

            binary = new Mat();
            var thresholdType = (ThresholdTypes)settings.EffectiveTypeCode;
            double actualThreshold;
            if ((settings.IsOtsu || settings.IsTriangle) &&
                settings.BaseKind is ThresholdBaseKind.Binary or ThresholdBaseKind.BinaryInv)
            {
                Cv2.MinMaxLoc(graySource, out double flatMin, out double flatMax);
                if (flatMax <= flatMin)
                {
                    // Uniform intensity image has no bimodal foreground/background separation; avoid all-white false foreground.
                    binary.Create(graySource.Size(), graySource.Type());
                    binary.SetTo(Scalar.Black);
                    actualThreshold = flatMin;
                }
                else
                {
                    actualThreshold = Cv2.Threshold(
                        graySource,
                        binary,
                        settings.Threshold,
                        settings.MaxValue,
                        thresholdType);
                }
            }
            else
            {
                actualThreshold = Cv2.Threshold(
                    graySource,
                    binary,
                    settings.Threshold,
                    settings.MaxValue,
                    thresholdType);
            }

            if (!double.IsFinite(actualThreshold) ||
                ((binary.Depth() == MatType.CV_32F || binary.Depth() == MatType.CV_64F) &&
                 !Cv2.CheckRange(binary, quiet: true)))
            {
                var nonFiniteOutputError = ImageInputRuntimeContractEvaluator.FormatFailure(
                    ThresholdCore.FailureCodeNonFiniteOutput,
                    OperatorType.Thresholding,
                    ThresholdImageContract,
                    src,
                    settings.ContractMode,
                    ThresholdCore.NonFiniteOutputDiagnostic);
                return Task.FromResult(OperatorExecutionOutput.Failure(nonFiniteOutputError));
            }

            var additionalData = ThresholdCore.BuildOutputMetadata(
                actualThreshold,
                src.Type().ToString(),
                binary.Type().ToString(),
                inputChannels,
                settings.IsOtsu);

            var imageOutput = CreateImageOutput(binary, additionalData);
            binary = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning(ex, "[{OperatorType}] Global threshold execution failed.", OperatorType);
            var failureMessage = ex is OpenCVException openCvEx
                ? FormatOpenCvRuntimeFailure(OperatorType, openCvEx)
                : $"Threshold execution failed: {ex.Message}";
            return Task.FromResult(OperatorExecutionOutput.Failure(failureMessage));
        }
        finally
        {
            binary?.Dispose();
            convertedGray?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ThresholdCore.ValidateParameters(@operator);

    private static void MigrateSingleNonCanonicalImageKey(Dictionary<string, object>? inputs)
    {
        if (inputs is null || inputs.Count == 0)
        {
            return;
        }

        string? matchedKey = null;
        var matchCount = 0;
        foreach (var key in inputs.Keys)
        {
            if (key.Equals(ImagePortName, StringComparison.OrdinalIgnoreCase))
            {
                matchedKey = key;
                matchCount++;
                if (matchCount > 1)
                {
                    return;
                }
            }
        }

        if (matchCount == 1 &&
            matchedKey is not null &&
            !string.Equals(matchedKey, ImagePortName, StringComparison.Ordinal))
        {
            var rawValue = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[ImagePortName] = rawValue;
        }
    }

    private bool TryNormalizeAndGetInputImage(
        Dictionary<string, object>? inputs,
        out ImageWrapper? imageWrapper,
        out string error)
    {
        imageWrapper = null;
        if (inputs is null || inputs.Count == 0)
        {
            error = "No input image provided.";
            return false;
        }

        string? matchedKey = null;
        var matchCount = 0;
        foreach (var key in inputs.Keys)
        {
            if (key.Equals(ImagePortName, StringComparison.OrdinalIgnoreCase))
            {
                matchedKey = key;
                matchCount++;
                if (matchCount > 1)
                {
                    error = "Ambiguous duplicate input image keys provided for port 'Image'.";
                    return false;
                }
            }
        }

        if (matchCount == 0 || matchedKey is null)
        {
            error = "No input image provided.";
            return false;
        }

        if (!string.Equals(matchedKey, ImagePortName, StringComparison.Ordinal))
        {
            var rawValue = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[ImagePortName] = rawValue;
        }

        if (!TryGetInputImage(inputs, ImagePortName, out imageWrapper) || imageWrapper == null)
        {
            error = "No input image provided.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
