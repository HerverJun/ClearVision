// CannyEdgeOperator.cs
// Canny 边缘检测算子
// 对输入图像执行 Canny 边缘提取处理
// 作者：蘅芜君
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.AI.Runtime;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "边缘检测",
    Description = "使用 Canny 进行边缘检测，并可选自动阈值。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "edge",
    Keywords = new[] { "Edge", "Canny", "Contour", "Threshold" }
)]
[AlgorithmInfo(
    Name = "Canny 多策略自适应梯度边缘与 ONNX 深度边缘检测",
    CoreApi = "EnsureSingleChannelGray -> Cv2.GaussianBlur(可选) -> 自动阈值估算 / Cv2.Canny | OnnxRuntime InferenceSession -> Sigmoid/Threshold",
    ImplementationStrategy = "支持双引擎切换：Canny 分支将输入量化至 8 位灰度，可选高斯平滑及四种自动阈值策略（灰度中值、70/90 梯度分位数、50/82 高召回分位数、梯度 Otsu）后执行非极大值抑制与滞后阈值追踪；OnnxEdge 分支基于引用计数缓存复用 ONNX 会话，推理边缘概率图（超出 [0,1] 自动施加 Sigmoid）并重采样二值化。",
    TimeComplexity = "Canny 分支为 O(W*H*G^2)；OnnxEdge 分支取决于模型输入分辨率与网络计算量 FLOPs",
    TypicalLatency = "1080p 图像标准 Canny 模式约 1.5~5 ms（开启梯度分位数自动阈值约 4~10 ms）；OnnxEdge 视模型规模而定",
    SpaceComplexity = "O(W*H)（ONNX 会话池最多缓存 4 个活跃模型实例）",
    SuitableUseCases = new[] { "工件机械轮廓、台阶边缘、裂纹纹理及印刷边界的单像素级连续二值边缘提取。", "光照对比度波动场景下结合梯度分位数或梯度 Otsu 的免调参 Canny 边缘提取，以及复杂纹理背景下基于 ONNX 模型的语义边缘提取。" },
    UnsuitableUseCases = new[] { "需要直接输出亚像素浮点边缘坐标与法向角度的高精度几何量测（应改用 SubpixelEdgeDetection 算子）。" },
    KnownLimitations = new[] { "高深位输入（如 16U/32F）在进入 Canny 前会先线性映射为 8 位字节图像。", "OnnxEdge 模型输出经二值化截断后通常为多像素宽度的边缘带，未内置非极大值细化步骤。" },
    Dependencies = new[] { "OpenCvSharp", "Microsoft.ML.OnnxRuntime" }
)]
[OperatorImageContractProvider(typeof(EdgeDetectionImageContractProvider))]
[OperatorParameterRule("EdgeModelPath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    RequiredWhenAll = new[] { "Method==OnnxEdge" }, DisabledWhenAll = new[] { "Method!=OnnxEdge" },
    HiddenWhenAll = new[] { "Method!=OnnxEdge" }, IgnoredWhenAll = new[] { "Method!=OnnxEdge" },
    AtLeastOneGroup = "edge-model-source", MutuallyExclusiveGroup = "edge-model-source",
    ResourceKind = OperatorResourceKind.ModelResource, ReasonCode = "EDGE_ONNX_MODEL_SOURCE_REQUIRED")]
[OperatorParameterRule("EdgeModelId", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    RequiredWhenAll = new[] { "Method==OnnxEdge" }, DisabledWhenAll = new[] { "Method!=OnnxEdge" },
    HiddenWhenAll = new[] { "Method!=OnnxEdge" }, IgnoredWhenAll = new[] { "Method!=OnnxEdge" },
    AtLeastOneGroup = "edge-model-source", MutuallyExclusiveGroup = "edge-model-source",
    ResourceKind = OperatorResourceKind.ModelResource, ReasonCode = "EDGE_ONNX_MODEL_SOURCE_REQUIRED")]
[OperatorParameterRule("ModelCatalogPath", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAny = new[] { "Method!=OnnxEdge", "EdgeModelId:empty", "EdgeModelPath:not-empty" },
    ResourceKind = OperatorResourceKind.ModelCatalog, ReasonCode = "EDGE_MODEL_CATALOG_REQUIRES_MODEL_ID")]
[OperatorParameterRule("EdgeBinarizationThreshold", RequiredPolicy = OperatorParameterRequiredPolicy.Optional,
    DisabledWhenAll = new[] { "Method!=OnnxEdge" }, HiddenWhenAll = new[] { "Method!=OnnxEdge" },
    IgnoredWhenAll = new[] { "Method!=OnnxEdge" }, ReasonCode = "EDGE_BINARIZATION_ONLY_FOR_ONNX")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取边缘的灰度图或彩色图像（Canny 分支内部转为 8 位单通道灰度，OnnxEdge 分支缩放转为归一化 RGB 张量）。")]
[OutputPort("Image", "边缘图像", PortDataType.Image, Description = "提取出的 8 位单通道二值边缘掩膜图像（CV_8UC1，边缘像素为 255，背景为 0）。")]
[OutputPort("Edges", "边缘PNG字节", PortDataType.Image, Description = "二值边缘图像的 PNG 编码字节数组（byte[]，通过 dst.ToBytes(.png) 导出，供跨节点序列化或兼容下游消费）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "Canny", Options = new[] { "Canny|Canny经典梯度边缘", "OnnxEdge|ONNX深度边缘模型" }, Description = "边缘提取算法引擎：Canny 采用经典高斯平滑与双阈值滞后连接，OnnxEdge 调用外部 ONNX 深度网络推理概率图后二值化。")]
[OperatorParam("Threshold1", "Low Threshold", "double", DefaultValue = 50.0, Min = 0.0, Max = 255.0, Description = "Canny 双阈值滞后连接的低阈值（0~255，梯度高于该值且与强边缘连通的弱边缘像素予以保留；开启自动阈值时被覆盖）。")]
[OperatorParam("Threshold2", "High Threshold", "double", DefaultValue = 150.0, Min = 0.0, Max = 255.0, Description = "Canny 双阈值滞后连接的高阈值（0~255，梯度高于该值的像素直接判定为强边缘种子；开启自动阈值时被覆盖）。")]
[OperatorParam("AutoThreshold", "Auto Threshold", "bool", DefaultValue = false, Description = "在 Canny 模式下是否根据图像灰度或梯度分布自动估算高低双阈值（开启后忽略手动设置的 Threshold1 与 Threshold2）。")]
[OperatorParam("AutoThresholdSigma", "Auto Threshold Sigma", "double", DefaultValue = 0.33, Min = 0.01, Max = 1.0, Description = "MedianIntensity 自动阈值策略下的中值浮动比例系数 σ（0.01~1.0，分别按 (1±σ)·Median 计算高低阈值）。")]
[OperatorParam("AutoThresholdStrategy", "Auto Threshold Strategy", "enum", DefaultValue = "MedianIntensity", Options = new[] { "MedianIntensity|灰度中值浮动", "GradientPercentile|梯度幅值分位数(70%/90%)", "RecallGuardPercentile|高召回梯度分位数(50%/82%)", "OtsuGradient|梯度幅值Otsu分割" }, Description = "Canny 自动双阈值估算策略：支持基于灰度中值比例或基于 Sobel 梯度幅值直方图分位数/Otsu 的自适应策略。")]
[OperatorParam("EnableGaussianBlur", "Enable Gaussian Blur", "bool", DefaultValue = true, Description = "在 Canny 梯度计算前是否执行 σ=1.0 的高斯平滑滤波以抑制高频噪声伪边缘。")]
[OperatorParam("GaussianKernelSize", "Gaussian Kernel Size", "int", DefaultValue = 5, Min = 3, Max = 15, Description = "前置高斯平滑核的边长尺寸（3~15 px，传入偶数时在运行时自动加 1 转为奇数）。")]
[OperatorParam("ApertureSize", "Sobel Aperture Size", "enum", DefaultValue = "3", Options = new[] { "3|3x3标准Sobel核", "5|5x5宽感受野Sobel核", "7|7x7大尺度抗噪Sobel核" }, Description = "Canny 内部计算梯度导数的 Sobel 算子孔径尺寸（核越大抗噪越强但梯度幅值量纲随之放大）。")]
[OperatorParam("L2Gradient", "L2 梯度", "bool", DefaultValue = false, Description = "使用 L2 范数计算梯度幅值，更精确但稍慢")]
[OperatorParam("EdgeModelPath", "Edge Model Path", "file", DefaultValue = "", IsRequired = false, Description = "OnnxEdge 模式下的本地 ONNX 边缘检测模型文件路径（与 EdgeModelId 二选一配置）。")]
[OperatorParam("EdgeModelId", "Edge Model Id", "string", DefaultValue = "", IsRequired = false, Description = "OnnxEdge 模式下在模型目录清单中注册的边缘模型唯一标识符（与 EdgeModelPath 互斥）。")]
[OperatorParam("ModelCatalogPath", "Model Catalog Path", "file", DefaultValue = "", IsRequired = false, Description = "OnnxEdge 模式下配合 EdgeModelId 解析模型文件路径的可选自定义模型目录清单文件路径。")]
[OperatorParam("EdgeBinarizationThreshold", "Edge Binarization Threshold", "double", DefaultValue = 0.5, Min = 0.0, Max = 1.0, IsRequired = false, Description = "OnnxEdge 模式下将归一化边缘概率图（0~1）截断为二值边缘图的概率阈值。")]
public class CannyEdgeOperator : OperatorBase
{
    private static readonly string[] SupportedEdgeCatalogTypes = ["edge_detection", "edge", "onnx_edge"];
    private static readonly RefCountedResourceCache<string, InferenceSession> OnnxEdgeSessionCache = new(
        defaultCapacity: 4,
        disposeResource: static session => session.Dispose(),
        comparer: StringComparer.OrdinalIgnoreCase);

    internal static int CachedOnnxEdgeSessionCount => OnnxEdgeSessionCache.Count;
    internal static void ClearOnnxEdgeSessionCacheForTests() => OnnxEdgeSessionCache.Clear();

    public override OperatorType OperatorType => OperatorType.EdgeDetection;

    public CannyEdgeOperator(ILogger<CannyEdgeOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var method = GetStringParam(@operator, "Method", "Canny");
        var threshold1 = GetDoubleParam(@operator, "Threshold1", 50.0, 0, 255);
        var threshold2 = GetDoubleParam(@operator, "Threshold2", 150.0, 0, 255);
        var autoThreshold = GetBoolParam(@operator, "AutoThreshold", false);
        var autoThresholdSigma = GetDoubleParam(@operator, "AutoThresholdSigma", 0.33, 0.01, 1.0);
        var autoThresholdStrategy = GetStringParam(@operator, "AutoThresholdStrategy", "MedianIntensity");
        var enableGaussianBlur = GetBoolParam(@operator, "EnableGaussianBlur", true);
        var gaussianKernelSize = GetIntParam(@operator, "GaussianKernelSize", 5, 1, 31);
        var apertureSize = GetIntParam(@operator, "ApertureSize", 3, 3, 7);
        var l2Gradient = GetBoolParam(@operator, "L2Gradient", false);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var workingGray = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);

        if (method.Equals("OnnxEdge", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(ExecuteOnnxEdge(@operator, src, workingGray));
        }

        using var processedSrc = new Mat();
        if (enableGaussianBlur)
        {
            if (gaussianKernelSize % 2 == 0)
            {
                gaussianKernelSize++;
            }

            Cv2.GaussianBlur(workingGray, processedSrc, new Size(gaussianKernelSize, gaussianKernelSize), 1.0);
        }
        else
        {
            workingGray.CopyTo(processedSrc);
        }

        if (autoThreshold)
        {
            if (autoThresholdStrategy.Equals("GradientPercentile", StringComparison.OrdinalIgnoreCase))
            {
                (threshold1, threshold2) = ComputeGradientPercentileThresholds(processedSrc);
            }
            else if (autoThresholdStrategy.Equals("RecallGuardPercentile", StringComparison.OrdinalIgnoreCase))
            {
                (threshold1, threshold2) = ComputeGradientPercentileThresholds(processedSrc, 0.50, 0.82);
            }
            else if (autoThresholdStrategy.Equals("OtsuGradient", StringComparison.OrdinalIgnoreCase))
            {
                (threshold1, threshold2) = ComputeOtsuGradientThresholds(processedSrc);
            }
            else
            {
                var median = ComputeMedianIntensity(processedSrc);
                threshold1 = Math.Clamp((1.0 - autoThresholdSigma) * median, 0.0, 255.0);
                threshold2 = Math.Clamp((1.0 + autoThresholdSigma) * median, 0.0, 255.0);
            }

            if (threshold2 <= threshold1)
            {
                threshold2 = Math.Min(255.0, threshold1 + 1.0);
            }
        }

        var dst = new Mat();
        Cv2.Canny(processedSrc, dst, threshold1, threshold2, apertureSize, l2Gradient);
        var edgePixelRatio = dst.Width > 0 && dst.Height > 0
            ? (double)Cv2.CountNonZero(dst) / (dst.Width * dst.Height)
            : 0.0;

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Edges", dst.ToBytes(".png") },
            { "Method", method },
            { "Threshold1Used", threshold1 },
            { "Threshold2Used", threshold2 },
            { "AutoThreshold", autoThreshold },
            { "AutoThresholdStrategy", autoThresholdStrategy },
            { "EdgePixelRatio", edgePixelRatio },
            { "InputBitDepth", gray.Depth().ToString() }
        })));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var threshold1 = GetDoubleParam(@operator, "Threshold1", 50.0);
        var threshold2 = GetDoubleParam(@operator, "Threshold2", 150.0);
        var autoThresholdSigma = GetDoubleParam(@operator, "AutoThresholdSigma", 0.33);
        var method = GetStringParam(@operator, "Method", "Canny");

        var validMethods = new[] { "Canny", "OnnxEdge" };
        if (!validMethods.Contains(method, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Method must be Canny or OnnxEdge.");
        }

        if (threshold1 < 0 || threshold1 > 255)
        {
            return ValidationResult.Invalid("Threshold1 must be between 0 and 255.");
        }

        if (threshold2 < 0 || threshold2 > 255)
        {
            return ValidationResult.Invalid("Threshold2 must be between 0 and 255.");
        }

        if (autoThresholdSigma <= 0 || autoThresholdSigma > 1.0)
        {
            return ValidationResult.Invalid("AutoThresholdSigma must be in (0, 1].");
        }

        var autoThresholdStrategy = GetStringParam(@operator, "AutoThresholdStrategy", "MedianIntensity");
        var validAutoThresholdStrategies = new[] { "MedianIntensity", "GradientPercentile", "RecallGuardPercentile", "OtsuGradient" };
        if (!validAutoThresholdStrategies.Contains(autoThresholdStrategy, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("AutoThresholdStrategy must be MedianIntensity, GradientPercentile, RecallGuardPercentile or OtsuGradient.");
        }

        if (method.Equals("OnnxEdge", StringComparison.OrdinalIgnoreCase))
        {
            var hasModelSource =
                !string.IsNullOrWhiteSpace(GetStringParam(@operator, "EdgeModelPath", string.Empty)) ||
                !string.IsNullOrWhiteSpace(GetStringParam(@operator, "EdgeModelId", string.Empty)) ||
                !string.IsNullOrWhiteSpace(GetStringParam(@operator, "ModelCatalogPath", string.Empty));
            if (!hasModelSource)
            {
                return ValidationResult.Invalid("OnnxEdge requires EdgeModelPath, EdgeModelId, or ModelCatalogPath.");
            }

            var edgeThreshold = GetDoubleParam(@operator, "EdgeBinarizationThreshold", 0.5);
            if (edgeThreshold is < 0 or > 1)
            {
                return ValidationResult.Invalid("EdgeBinarizationThreshold must be between 0 and 1.");
            }
        }

        return ValidationResult.Valid();
    }

    private static (double Low, double High) ComputeGradientPercentileThresholds(Mat gray)
    {
        return ComputeGradientPercentileThresholds(gray, 0.70, 0.90);
    }

    private static (double Low, double High) ComputeGradientPercentileThresholds(Mat gray, double lowPercentile, double highPercentile)
    {
        using var gradX = new Mat();
        using var gradY = new Mat();
        using var magnitude = new Mat();
        Cv2.Sobel(gray, gradX, MatType.CV_32FC1, 1, 0, 3);
        Cv2.Sobel(gray, gradY, MatType.CV_32FC1, 0, 1, 3);
        Cv2.Magnitude(gradX, gradY, magnitude);

        var low = EstimatePositivePercentile(magnitude, lowPercentile);
        var high = EstimatePositivePercentile(magnitude, highPercentile);
        if (high <= 0.0)
        {
            var fallbackMedian = ComputeMedianIntensity(gray);
            return (
                Math.Clamp(fallbackMedian * 0.67, 0.0, 255.0),
                Math.Clamp(Math.Max(fallbackMedian * 1.33, fallbackMedian + 1.0), 1.0, 255.0));
        }

        if (high <= low)
        {
            high = low * 1.5;
        }

        low = Math.Max(1.0, low);
        high = Math.Max(low + 1.0, high);
        return (low, high);
    }

    private static (double Low, double High) ComputeOtsuGradientThresholds(Mat gray)
    {
        using var gradX = new Mat();
        using var gradY = new Mat();
        using var magnitude = new Mat();
        using var magnitudeByte = new Mat();
        using var otsuMask = new Mat();
        Cv2.Sobel(gray, gradX, MatType.CV_32FC1, 1, 0, 3);
        Cv2.Sobel(gray, gradY, MatType.CV_32FC1, 0, 1, 3);
        Cv2.Magnitude(gradX, gradY, magnitude);
        Cv2.Normalize(magnitude, magnitudeByte, 0, 255, NormTypes.MinMax, MatType.CV_8UC1);
        var otsu = Cv2.Threshold(magnitudeByte, otsuMask, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        if (otsu <= 0)
        {
            return ComputeGradientPercentileThresholds(gray, 0.55, 0.85);
        }

        var low = Math.Clamp(otsu * 0.50, 1.0, 255.0);
        var high = Math.Clamp(Math.Max(low + 1.0, otsu * 1.15), 1.0, 255.0);
        return (low, high);
    }

    private OperatorExecutionOutput ExecuteOnnxEdge(Operator @operator, Mat src, Mat gray)
    {
        var edgeThreshold = GetDoubleParam(@operator, "EdgeBinarizationThreshold", 0.5, 0, 1);
        ResolvedModelTarget modelTarget;
        try
        {
            modelTarget = ModelCatalog.ResolveExplicitOrCatalog(
                GetStringParam(@operator, "EdgeModelPath", string.Empty),
                GetStringParam(@operator, "EdgeModelId", string.Empty),
                GetStringParam(@operator, "ModelCatalogPath", string.Empty),
                SupportedEdgeCatalogTypes);
        }
        catch (Exception ex)
        {
            return OperatorExecutionOutput.Failure($"Edge model could not be resolved: {ex.Message}");
        }

        if (!File.Exists(modelTarget.ResolvedPath))
        {
            return OperatorExecutionOutput.Failure($"Edge model not found: {modelTarget.ResolvedPath}");
        }

        var sessionCacheKey = ResourceFingerprint.BuildFileMetadataKey(modelTarget.ResolvedPath);
        using var sessionLease = OnnxEdgeSessionCache.GetOrAdd(
            sessionCacheKey,
            _ => new InferenceSession(modelTarget.ResolvedPath));
        var session = sessionLease.Resource;
        var input = session.InputMetadata.First();
        var (inputHeight, inputWidth) = ResolveOnnxInputSize(input.Value.Dimensions, src.Size());
        var tensor = BuildOnnxEdgeInput(src, inputWidth, inputHeight);
        using var results = session.Run([NamedOnnxValue.CreateFromTensor(input.Key, tensor)]);
        var firstOutput = results.FirstOrDefault();
        if (firstOutput is null)
        {
            return OperatorExecutionOutput.Failure("Edge model produced no outputs.");
        }

        using var probability = EdgeOutputToProbabilityMap(firstOutput.AsTensor<float>(), inputWidth, inputHeight);
        using var resizedProbability = new Mat();
        Cv2.Resize(probability, resizedProbability, gray.Size(), 0, 0, InterpolationFlags.Linear);

        using var probabilityByte = new Mat();
        resizedProbability.ConvertTo(probabilityByte, MatType.CV_8UC1, 255.0);
        var dst = new Mat();
        Cv2.Threshold(probabilityByte, dst, Math.Clamp(edgeThreshold, 0, 1) * 255.0, 255, ThresholdTypes.Binary);

        var edgePixelRatio = dst.Width > 0 && dst.Height > 0
            ? (double)Cv2.CountNonZero(dst) / (dst.Width * dst.Height)
            : 0.0;

        return OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
        {
            { "Edges", dst.ToBytes(".png") },
            { "Method", "OnnxEdge" },
            { "Threshold1Used", 0.0 },
            { "Threshold2Used", 0.0 },
            { "AutoThreshold", false },
            { "AutoThresholdStrategy", "OnnxEdge" },
            { "EdgeBinarizationThreshold", edgeThreshold },
            { "EdgePixelRatio", edgePixelRatio },
            { "ModelSource", modelTarget.Source },
            { "EdgeModelId", modelTarget.ModelId },
            { "ResolvedModelCatalogPath", modelTarget.CatalogPath },
            { "InputBitDepth", gray.Depth().ToString() }
        }));
    }

    private static (int Height, int Width) ResolveOnnxInputSize(IReadOnlyList<int> dimensions, Size fallback)
    {
        if (dimensions.Count >= 4)
        {
            var height = dimensions[2] > 0 ? dimensions[2] : fallback.Height;
            var width = dimensions[3] > 0 ? dimensions[3] : fallback.Width;
            return (Math.Max(1, height), Math.Max(1, width));
        }

        return (Math.Max(1, fallback.Height), Math.Max(1, fallback.Width));
    }

    internal static DenseTensor<float> BuildOnnxEdgeInput(Mat src, int width, int height)
    {
        using var resized = new Mat();
        Cv2.Resize(src, resized, new Size(width, height), 0, 0, InterpolationFlags.Linear);
        using var rgb = new Mat();
        switch (resized.Channels())
        {
            case 1:
                Cv2.CvtColor(resized, rgb, ColorConversionCodes.GRAY2RGB);
                break;
            case 3:
                Cv2.CvtColor(resized, rgb, ColorConversionCodes.BGR2RGB);
                break;
            case 4:
                Cv2.CvtColor(resized, rgb, ColorConversionCodes.BGRA2RGB);
                break;
            default:
                throw new InvalidOperationException($"Unsupported image channel count for ONNX edge input: {resized.Channels()}. Expected 1, 3, or 4 channels.");
        }

        var tensor = new DenseTensor<float>([1, 3, height, width]);
        var planeSize = width * height;
        var bufferSpan = tensor.Buffer.Span;
        const float inv255 = 1f / 255f;
        var step = (long)rgb.Step();

        unsafe
        {
            var basePtr = (byte*)rgb.DataPointer;
            for (var y = 0; y < height; y++)
            {
                var rowPtr = basePtr + (y * step);
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var pixelOffset = x * 3;
                    var dstIndex = rowOffset + x;
                    bufferSpan[dstIndex] = rowPtr[pixelOffset] * inv255;
                    bufferSpan[planeSize + dstIndex] = rowPtr[pixelOffset + 1] * inv255;
                    bufferSpan[(planeSize * 2) + dstIndex] = rowPtr[pixelOffset + 2] * inv255;
                }
            }
        }

        return tensor;
    }

    internal static Mat EdgeOutputToProbabilityMap(Tensor<float> output, int fallbackWidth, int fallbackHeight)
    {
        var dimensions = output.Dimensions.ToArray();
        var (height, width) = ResolveOutputMapSize(dimensions, fallbackWidth, fallbackHeight);
        var map = new Mat(height, width, MatType.CV_32FC1);
        var minValue = float.PositiveInfinity;
        var maxValue = float.NegativeInfinity;
        var mapStep = (long)map.Step();
        var useDenseFastPath = TryResolveDenseFastPath(output, dimensions, height, width, out var denseSpan, out var pixelStride);

        unsafe
        {
            var basePtr = (byte*)map.DataPointer;
            if (useDenseFastPath)
            {
                if (pixelStride == 1)
                {
                    for (var y = 0; y < height; y++)
                    {
                        var dstRow = (float*)(basePtr + (y * mapStep));
                        var srcRowOffset = y * width;
                        for (var x = 0; x < width; x++)
                        {
                            var value = denseSpan[srcRowOffset + x];
                            if (value < minValue) minValue = value;
                            if (value > maxValue) maxValue = value;
                            dstRow[x] = value;
                        }
                    }
                }
                else
                {
                    for (var y = 0; y < height; y++)
                    {
                        var dstRow = (float*)(basePtr + (y * mapStep));
                        var srcRowOffset = y * width;
                        for (var x = 0; x < width; x++)
                        {
                            var value = denseSpan[(srcRowOffset + x) * pixelStride];
                            if (value < minValue) minValue = value;
                            if (value > maxValue) maxValue = value;
                            dstRow[x] = value;
                        }
                    }
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var dstRow = (float*)(basePtr + (y * mapStep));
                    for (var x = 0; x < width; x++)
                    {
                        var value = ReadEdgeOutputValue(output, dimensions, y, x);
                        if (value < minValue) minValue = value;
                        if (value > maxValue) maxValue = value;
                        dstRow[x] = value;
                    }
                }
            }

            if (!float.IsFinite(minValue) || !float.IsFinite(maxValue))
            {
                map.SetTo(Scalar.Black);
                return map;
            }

            if (minValue < -0.001f || maxValue > 1.001f)
            {
                for (var y = 0; y < height; y++)
                {
                    var dstRow = (float*)(basePtr + (y * mapStep));
                    for (var x = 0; x < width; x++)
                    {
                        dstRow[x] = 1.0f / (1.0f + MathF.Exp(-dstRow[x]));
                    }
                }
            }
        }

        return map;
    }

    private static bool TryResolveDenseFastPath(
        Tensor<float> output,
        int[] dimensions,
        int height,
        int width,
        out ReadOnlySpan<float> denseSpan,
        out int pixelStride)
    {
        denseSpan = ReadOnlySpan<float>.Empty;
        pixelStride = 0;

        if (output is not DenseTensor<float> dense || dense.IsReversedStride)
        {
            return false;
        }

        switch (dimensions.Length)
        {
            case 2 when dimensions[0] == height && dimensions[1] == width:
                pixelStride = 1;
                break;
            case 3 when dimensions[0] <= 4 && dimensions[0] >= 1 && dimensions[1] == height && dimensions[2] == width:
                pixelStride = 1;
                break;
            case 3 when dimensions[0] > 4 && dimensions[0] == height && dimensions[1] == width && dimensions[2] >= 1:
                pixelStride = dimensions[2];
                break;
            case 4 when dimensions[0] >= 1 && dimensions[1] <= 4 && dimensions[1] >= 1 && dimensions[2] == height && dimensions[3] == width:
                pixelStride = 1;
                break;
            case 4 when dimensions[0] >= 1 && dimensions[1] > 4 && dimensions[1] == height && dimensions[2] == width && dimensions[3] >= 1:
                pixelStride = dimensions[3];
                break;
            default:
                return false;
        }

        var requiredLength = (long)height * width * pixelStride;
        if (requiredLength <= 0 || dense.Buffer.Length < requiredLength)
        {
            pixelStride = 0;
            return false;
        }

        denseSpan = dense.Buffer.Span;
        return true;
    }

    private static (int Height, int Width) ResolveOutputMapSize(IReadOnlyList<int> dimensions, int fallbackWidth, int fallbackHeight)
    {
        return dimensions.Count switch
        {
            4 when dimensions[1] <= 4 => (Math.Max(1, dimensions[2]), Math.Max(1, dimensions[3])),
            4 => (Math.Max(1, dimensions[1]), Math.Max(1, dimensions[2])),
            3 when dimensions[0] <= 4 => (Math.Max(1, dimensions[1]), Math.Max(1, dimensions[2])),
            3 => (Math.Max(1, dimensions[0]), Math.Max(1, dimensions[1])),
            2 => (Math.Max(1, dimensions[0]), Math.Max(1, dimensions[1])),
            _ => (Math.Max(1, fallbackHeight), Math.Max(1, fallbackWidth))
        };
    }

    private static float ReadEdgeOutputValue(Tensor<float> output, IReadOnlyList<int> dimensions, int y, int x)
    {
        return dimensions.Count switch
        {
            4 when dimensions[1] <= 4 => output[0, 0, y, x],
            4 => output[0, y, x, 0],
            3 when dimensions[0] <= 4 => output[0, y, x],
            3 => output[y, x, 0],
            2 => output[y, x],
            _ => output.Length > 0 ? output.GetValue(0) : 0f
        };
    }

    private static double EstimatePositivePercentile(Mat values32f, double percentile)
    {
        var values = new List<float>(Math.Min(values32f.Rows * values32f.Cols, 262_144));
        var stride = Math.Max(1, (int)Math.Sqrt(Math.Max(1, values32f.Rows * values32f.Cols / 262_144.0)));
        for (var y = 0; y < values32f.Rows; y += stride)
        {
            for (var x = 0; x < values32f.Cols; x += stride)
            {
                var value = values32f.At<float>(y, x);
                if (float.IsFinite(value) && value > 1e-3f)
                {
                    values.Add(value);
                }
            }
        }

        if (values.Count == 0)
        {
            return 0.0;
        }

        values.Sort();
        var index = (int)Math.Clamp(Math.Round((values.Count - 1) * percentile), 0, values.Count - 1);
        return values[index];
    }

    private static double ComputeMedianIntensity(Mat gray)
    {
        using var hist = new Mat();
        Cv2.CalcHist(
            new[] { gray },
            new[] { 0 },
            null,
            hist,
            1,
            new[] { 256 },
            new[] { new Rangef(0, 256) });

        double total = 0;
        for (var i = 0; i < 256; i++)
        {
            total += hist.At<float>(i);
        }

        if (total <= 0)
        {
            return 0;
        }

        var midpoint = total / 2.0;
        double cumulative = 0;
        for (var i = 0; i < 256; i++)
        {
            cumulative += hist.At<float>(i);
            if (cumulative >= midpoint)
            {
                return i;
            }
        }

        return 255;
    }
}
