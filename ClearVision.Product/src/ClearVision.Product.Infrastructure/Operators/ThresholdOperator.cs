using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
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
    CoreApi = "ImageInputRuntimeContractEvaluator.TryResolveThresholdType -> Cv2.CvtColor(可选) -> Cv2.Threshold",
    ImplementationStrategy = "先通过运行时图像输入契约校验阈值模式组合（支持 UseOtsu 兼容标志叠加）及源 Mat 位深下的动态范围合法性，将多通道图像转为灰度并保持源位深，调用 Cv2.Threshold 执行全局固定阈值或 Otsu/Triangle 直方图自动阈值分割。",
    TimeComplexity = "O(W*H)（Otsu 与 Triangle 额外包含 O(256) 直方图遍历开销）",
    TypicalLatency = "1080p 8 位图像通常 < 1.5 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "光照均匀、前景与背景对比鲜明的快速全局二值化（Binary/BinaryInv）或高光限幅截断（Trunc/ToZero）。", "具有典型双峰灰度直方图（Otsu）或大面积背景配窄单峰弱前景（Triangle）的无参数自动全局分割。" },
    UnsuitableUseCases = new[] { "存在强烈局部阴影、弧面反光或渐变背景照明的场景（应改用 AdaptiveThreshold 或 BlobAnalysis 局部动态阈值）。" },
    KnownLimitations = new[] { "Otsu 与 Triangle 自动阈值模式受 OpenCV 8 位单通道直方图契约限制，高深位浮点图像仅支持固定阈值模式。", "当传入的 Threshold 或 MaxValue 超出输入图像位深允许的值域（如 8U 下超出 0~255）时，运行时契约会直接返回失败而非静默截断。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ThresholdImageContractProvider))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待阈值处理的单通道灰度图或 3/4 通道彩色图（按图像契约支持 8U/16U/16S/32F/64F，自动阈值 Otsu/Triangle 受契约位深约束）。")]
[OutputPort("Image", "阈值图像", PortDataType.Image, Description = "全局阈值分割或截断后的单通道输出图像，位深严格保持与准入灰度图一致。")]
[OperatorParameterRule("UseOtsu", Deprecated = true, ReasonCode = "THRESHOLD_USE_OTSU_COMPATIBILITY_ALIAS")]
[OperatorParam("Threshold", "Threshold", "double", Description = "输入像素数值域中的阈值；合法范围在运行时按 Mat 位深校验。", DefaultValue = 127.0)]
[OperatorParam("MaxValue", "Max Value", "double", Description = "输出像素数值域中的最大值；合法范围在运行时按 Mat 位深校验。", DefaultValue = 255.0)]
[OperatorParam("Type", "Type", "enum", DefaultValue = "0", Options = new[] { "0|Binary (正向二值化)", "1|Binary Inv (反向二值化)", "2|Trunc (截断至阈值)", "3|To Zero (低于阈值归零)", "4|To Zero Inv (高于阈值归零)", "8|Otsu (大津最大类间方差)", "16|Triangle (三角法自动阈值)" }, Description = "OpenCV 全局阈值模式编码：支持固定阈值二值化/截断/归零，以及适用于双峰直方图的 Otsu 或单峰偏态直方图的 Triangle 自动阈值。")]
[OperatorParam("UseOtsu", "Use Otsu", "bool", Description = "兼容旧工程的 Otsu 标志；true 时向 Type 添加 Otsu，不覆盖基础 Binary/BinaryInv 模式。", DefaultValue = false)]
public class ThresholdOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.Thresholding;

    public ThresholdOperator(ILogger<ThresholdOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("No input image provided."));
        }

        var threshold = GetDoubleParam(@operator, "Threshold", 127.0);
        var maxValue = GetDoubleParam(@operator, "MaxValue", 255.0);
        var typeValue = GetIntParam(@operator, "Type", 0);
        var useOtsu = GetBoolParam(@operator, "UseOtsu", false);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (!ImageInputRuntimeContractEvaluator.TryResolveThresholdType(
                typeValue,
                useOtsu,
                out var thresholdType,
                out _,
                out var thresholdError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(thresholdError));
        }

        if (!TryValidateImageContract(src, thresholdType, threshold, maxValue, out var imageContractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageContractError));
        }

        using var gray = new Mat();
        if (src.Channels() == 3)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }
        else if (src.Channels() == 4)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
        }
        else
        {
            src.CopyTo(gray);
        }

        using var binary = new Mat();
        var actualThreshold = Cv2.Threshold(gray, binary, threshold, maxValue, thresholdType);

        var additionalData = new Dictionary<string, object>
        {
            ["ActualThreshold"] = actualThreshold,
            ["InputMatType"] = src.Type().ToString(),
            ["OutputMatType"] = binary.Type().ToString(),
            ["OutputDepthPolicy"] = "PreserveAdmittedGrayDepth",
            ["ColorConversion"] = src.Channels() switch
            {
                3 => "BGR_TO_GRAY",
                4 => "BGRA_TO_GRAY",
                _ => "None"
            }
        };

        if ((thresholdType & ThresholdTypes.Otsu) == ThresholdTypes.Otsu)
        {
            additionalData["OtsuThreshold"] = actualThreshold;
        }

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(binary.Clone(), additionalData)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var threshold = GetDoubleParam(@operator, "Threshold", 127.0);
        if (!double.IsFinite(threshold))
        {
            return ValidationResult.Invalid("Threshold must be finite; its legal range is validated against the input Mat depth at runtime.");
        }

        var maxValue = GetDoubleParam(@operator, "MaxValue", 255.0);
        if (!double.IsFinite(maxValue))
        {
            return ValidationResult.Invalid("MaxValue must be finite; its legal range is validated against the input Mat depth at runtime.");
        }

        var typeValue = GetIntParam(@operator, "Type", 0);
        var useOtsu = GetBoolParam(@operator, "UseOtsu", false);
        if (!ImageInputRuntimeContractEvaluator.TryResolveThresholdType(
                typeValue,
                useOtsu,
                out _,
                out _,
                out var thresholdError))
        {
            return ValidationResult.Invalid(thresholdError);
        }

        return ValidationResult.Valid();
    }

    private static bool TryValidateImageContract(
        Mat src,
        ThresholdTypes thresholdType,
        double threshold,
        double maxValue,
        out string error)
    {
        error = string.Empty;
        var contract = new ThresholdImageContractProvider()
            .GetContracts(OperatorType.Thresholding, ["Image"], OperatorLifecycle.Stable)
            .Single();
        var depth = src.Depth();
        var mode = (thresholdType & ThresholdTypes.Otsu) == ThresholdTypes.Otsu
            ? "Otsu"
            : (thresholdType & ThresholdTypes.Triangle) == ThresholdTypes.Triangle
                ? "Triangle"
                : "Fixed";

        if (!IsValueInDepthDomain(threshold, depth) || !IsValueInDepthDomain(maxValue, depth))
        {
            error = ImageInputRuntimeContractEvaluator.FormatFailure(
                "IMAGE_DYNAMIC_RANGE_UNDEFINED",
                OperatorType.Thresholding,
                contract,
                src,
                mode,
                $"Threshold={threshold}; MaxValue={maxValue}; AllowedDomain={DescribeDepthDomain(depth)}.");
            return false;
        }

        return true;
    }

    private static bool IsValueInDepthDomain(double value, MatType depth)
    {
        if (!double.IsFinite(value))
        {
            return false;
        }

        if (depth == MatType.CV_8U) return value is >= byte.MinValue and <= byte.MaxValue;
        if (depth == MatType.CV_16U) return value is >= ushort.MinValue and <= ushort.MaxValue;
        if (depth == MatType.CV_16S) return value is >= short.MinValue and <= short.MaxValue;
        return depth == MatType.CV_32F || depth == MatType.CV_64F;
    }

    private static string DescribeDepthDomain(MatType depth)
    {
        if (depth == MatType.CV_8U) return "[0,255]";
        if (depth == MatType.CV_16U) return "[0,65535]";
        if (depth == MatType.CV_16S) return "[-32768,32767]";
        if (depth == MatType.CV_32F || depth == MatType.CV_64F) return "AnyFiniteValue";
        return "Unsupported";
    }
}
