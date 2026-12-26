// CannyEdgeOperator.cs
// 多算法边缘检测算子（Canny / Sobel / Scharr / Laplacian / OnnxEdge）
// 支持条件参数物理隔离、CV_8U/CV_16U/CV_32F 高位深保精度连续浮点梯度提取与 ONNX 会话缓存推理
using System.Runtime.InteropServices;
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
    Description = "支持 Canny、Sobel、Scharr、Laplacian 与 ONNX 深度边缘检测，具备条件参数隔离与高位深保精度梯度计算。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "edge",
    Keywords = new[] { "Edge", "Canny", "Sobel", "Scharr", "Laplacian", "Contour", "Threshold" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多引擎保精度梯度/过零点边缘与 ONNX 深度边缘检测",
    CoreApi = "EdgeDetectionCore + OperatorImageDepthHelper + Cv2.CheckRange(32F) -> Cv2.Canny(8U) / EdgeDetectionCore(16U/32F Canny & Sobel/Scharr/Laplacian) | OnnxRuntime InferenceSession -> Sigmoid/Threshold",
    ImplementationStrategy = "支持五引擎切换与 CV_8U/CV_16U/CV_32F（1/3/4 通道）输入（CV_32F 前置拦截 NaN/Infinity）：CV_8U 在 Canny 模式下保持原生 8 位高速路径，CV_16U 与有限 CV_32F 直接提升至连续 0..255 浮点强度域（消除 8 位字节截断导致的亚 LSB 阶梯坍缩）执行可选高斯平滑、Sobel/Scharr 一阶导数或 Laplacian 二阶过零点检测、4 扇区非极大值抑制与高低双阈值滞后连通追踪；OnnxEdge 分支基于引用计数缓存复用 ONNX 会话，支持高位深安全张量归一化与概率二值化。",
    TimeComplexity = "经典梯度/拉普拉斯分支为 O(W*H*(G + K))；OnnxEdge 分支取决于模型输入分辨率与网络计算量 FLOPs",
    TypicalLatency = "1080p 图像标准 8U Canny 模式约 1.5~5 ms，高位深保精度浮点梯度约 6~18 ms；OnnxEdge 视模型规模而定",
    SpaceComplexity = "O(W*H)（ONNX 会话池最多缓存 4 个活跃模型实例）",
    SuitableUseCases = new[]
    {
        "工件机械轮廓、台阶边缘、裂纹纹理及印刷边界的单像素级连续二值边缘提取。",
        "16 位工业相机与 32 位浮点预处理图像上的微弱对比度亚 8-bit LSB 台阶保精度边缘提取，以及复杂纹理背景下基于 ONNX 模型的语义边缘提取。"
    },
    UnsuitableUseCases = new[]
    {
        "需要直接输出亚像素浮点边缘坐标与法向角度的高精度几何量测（应改用 SubpixelEdgeDetection 算子）。"
    },
    KnownLimitations = new[]
    {
        "Sobel 与 Scharr 模式输出一阶梯度超阈值响应带（边缘宽度随平滑尺度与边缘斜坡宽度变化），单像素细化边缘请优先选用 Canny 或 Laplacian 模式。",
        "OnnxEdge 模型输出经二值化截断后通常为多像素宽度的边缘带，未内置非极大值细化步骤。"
    },
    Dependencies = new[] { "OpenCvSharp", "Microsoft.ML.OnnxRuntime" }
)]
[OperatorImageContractProvider(typeof(EdgeDetectionExactImageContractProvider))]
[OperatorGenerationDependency(typeof(EdgeDetectionCore))]
[OperatorGenerationDependency(typeof(EdgeDetectionExactImageContractProvider))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(ModelCatalog))]
[OperatorGenerationDependency("ClearVision.Product/src/ClearVision.Product.Infrastructure/Memory/RefCountedResourceCache.cs")]
[OperatorParameterRule("AutoThreshold",
    DisabledWhenAll = new[] { "Method==OnnxEdge" },
    HiddenWhenAll = new[] { "Method==OnnxEdge" },
    IgnoredWhenAll = new[] { "Method==OnnxEdge" },
    ReasonCode = "EDGE_AUTO_THRESHOLD_ONLY_FOR_CLASSICAL_METHODS")]
[OperatorParameterRule("Threshold1",
    DisabledWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==true" },
    HiddenWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==true" },
    IgnoredWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==true" },
    ReasonCode = "EDGE_THRESHOLD1_ONLY_FOR_MANUAL_CLASSICAL_METHODS")]
[OperatorParameterRule("Threshold2",
    DisabledWhenAny = new[] { "Method!=Canny", "AutoThreshold==true" },
    HiddenWhenAny = new[] { "Method!=Canny", "AutoThreshold==true" },
    IgnoredWhenAny = new[] { "Method!=Canny", "AutoThreshold==true" },
    ReasonCode = "EDGE_THRESHOLD2_ONLY_FOR_MANUAL_CANNY")]
[OperatorParameterRule("AutoThresholdStrategy",
    DisabledWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==false" },
    HiddenWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==false" },
    IgnoredWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==false" },
    ReasonCode = "EDGE_AUTO_STRATEGY_ONLY_WHEN_AUTO_THRESHOLD_ENABLED")]
[OperatorParameterRule("AutoThresholdSigma",
    DisabledWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==false", "AutoThresholdStrategy!=MedianIntensity" },
    HiddenWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==false", "AutoThresholdStrategy!=MedianIntensity" },
    IgnoredWhenAny = new[] { "Method==OnnxEdge", "AutoThreshold==false", "AutoThresholdStrategy!=MedianIntensity" },
    ReasonCode = "EDGE_AUTO_SIGMA_ONLY_FOR_MEDIAN_INTENSITY_AUTO_THRESHOLD")]
[OperatorParameterRule("EnableGaussianBlur",
    DisabledWhenAll = new[] { "Method==OnnxEdge" },
    HiddenWhenAll = new[] { "Method==OnnxEdge" },
    IgnoredWhenAll = new[] { "Method==OnnxEdge" },
    ReasonCode = "EDGE_GAUSSIAN_BLUR_ONLY_FOR_CLASSICAL_METHODS")]
[OperatorParameterRule("GaussianKernelSize",
    DisabledWhenAny = new[] { "Method==OnnxEdge", "EnableGaussianBlur==false" },
    HiddenWhenAny = new[] { "Method==OnnxEdge", "EnableGaussianBlur==false" },
    IgnoredWhenAny = new[] { "Method==OnnxEdge", "EnableGaussianBlur==false" },
    ReasonCode = "EDGE_GAUSSIAN_KERNEL_ONLY_WHEN_BLUR_ENABLED")]
[OperatorParameterRule("ApertureSize",
    DisabledWhenAny = new[] { "Method==OnnxEdge", "Method==Scharr" },
    HiddenWhenAny = new[] { "Method==OnnxEdge", "Method==Scharr" },
    IgnoredWhenAny = new[] { "Method==OnnxEdge", "Method==Scharr" },
    ReasonCode = "EDGE_APERTURE_ONLY_FOR_VARIABLE_KERNEL_CLASSICAL_METHODS")]
[OperatorParameterRule("L2Gradient",
    DisabledWhenAny = new[] { "Method==OnnxEdge", "Method==Laplacian" },
    HiddenWhenAny = new[] { "Method==OnnxEdge", "Method==Laplacian" },
    IgnoredWhenAny = new[] { "Method==OnnxEdge", "Method==Laplacian" },
    ReasonCode = "EDGE_L2_GRADIENT_ONLY_FOR_FIRST_ORDER_GRADIENT_METHODS")]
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
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取边缘的输入图像，支持 CV_8U / CV_16U / CV_32F 位深的 1/3/4 通道灰度、BGR 或 BGRA 图像。")]
[OutputPort("Image", "边缘图像", PortDataType.Image, Description = "提取出的 8 位单通道二值边缘掩膜图像（CV_8UC1，边缘像素为 255，背景为 0）。")]
[OutputPort("Edges", "边缘PNG字节", PortDataType.Image, Description = "二值边缘图像的 PNG 编码字节数组（byte[]，通过 dst.ToBytes(.png) 导出，供跨节点序列化或兼容下游消费）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "Canny",
    Options = new[]
    {
        "Canny|Canny经典双阈值边缘",
        "Sobel|Sobel一阶梯度幅值边缘",
        "Scharr|Scharr旋转对称梯度边缘",
        "Laplacian|Laplacian二阶导数过零点边缘",
        "OnnxEdge|ONNX深度边缘模型"
    },
    Description = "边缘提取算法引擎：支持经典 Canny 双阈值滞后连接、Sobel/Scharr 一阶梯度幅值边缘、Laplacian 二阶过零点边缘，以及外部 ONNX 深度网络边缘推理。")]
[OperatorParam("Threshold1", "Low Threshold", "double", DefaultValue = 50.0, Min = 0.0, Max = 255.0, Description = "手动边缘阈值（0~255）：Canny 模式下为双阈值滞后连接的低阈值；Sobel/Scharr/Laplacian 模式下为梯度幅值或零交叉跳变强度的二值化阈值。")]
[OperatorParam("Threshold2", "High Threshold", "double", DefaultValue = 150.0, Min = 0.0, Max = 255.0, Description = "仅 Canny 手动阈值模式生效：双阈值滞后连接的高阈值（0~255，梯度高于该值的像素直接判定为强边缘种子）。")]
[OperatorParam("AutoThreshold", "Auto Threshold", "bool", DefaultValue = false, Description = "在经典梯度/拉普拉斯模式下是否根据图像灰度或梯度响应分布自动估算阈值（开启后忽略手动设置的 Threshold1 与 Threshold2）。")]
[OperatorParam("AutoThresholdSigma", "Auto Threshold Sigma", "double", DefaultValue = 0.33, Min = 0.01, Max = 1.0, Description = "仅 MedianIntensity 自动阈值策略生效：灰度中值浮动比例系数 σ（0.01~1.0，分别按 (1±σ)·Median 计算高低阈值）。")]
[OperatorParam("AutoThresholdStrategy", "Auto Threshold Strategy", "enum", DefaultValue = "MedianIntensity", Options = new[] { "MedianIntensity|灰度中值浮动", "GradientPercentile|梯度幅值分位数(70%/90%)", "RecallGuardPercentile|高召回梯度分位数(50%/82%)", "OtsuGradient|梯度幅值Otsu分割" }, Description = "经典边缘检测自动阈值估算策略：支持基于灰度中值比例或基于梯度/响应直方图分位数与 Otsu 的自适应策略。")]
[OperatorParam("EnableGaussianBlur", "Enable Gaussian Blur", "bool", DefaultValue = true, Description = "在经典梯度/拉普拉斯计算前是否执行 σ=1.0 的高斯平滑滤波以抑制高频噪声伪边缘。")]
[OperatorParam("GaussianKernelSize", "Gaussian Kernel Size", "int", DefaultValue = 5, Min = 3, Max = 15, Description = "前置高斯平滑核的边长尺寸（3~15 px，传入偶数时在运行时自动加 1 转为奇数）。")]
[OperatorParam("ApertureSize", "Sobel Aperture Size", "enum", DefaultValue = "3", Options = new[] { "3|3x3标准导数核", "5|5x5宽感受野导数核", "7|7x7大尺度抗噪导数核" }, Description = "Canny、Sobel 与 Laplacian 模式下的空间导数算子孔径尺寸（3/5/7；Scharr 模式固定为 3x3 旋转对称核）。")]
[OperatorParam("L2Gradient", "L2 梯度", "bool", DefaultValue = false, Description = "在一阶梯度模式（Canny/Sobel/Scharr）下使用精确欧氏 L2 范数 sqrt(Gx^2+Gy^2) 替代 L1 范数 |Gx|+|Gy| 计算梯度幅值。")]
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

    public override ValidationResult ValidateParameters(Operator @operator) =>
        EdgeDetectionCore.ValidateParameters(@operator);

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var depth = src.Depth();
        var depthName = ImageInputRuntimeContractEvaluator.ToDepthName(depth);
        var hasNonFiniteFloat = depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true);
        if (!EdgeDetectionCore.TryValidateImageLayout(depthName, src.Channels(), hasNonFiniteFloat, out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (!EdgeDetectionCore.TryResolveParameters(@operator, out var settings, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        if (depth == MatType.CV_32F && !Cv2.CheckRange(grayNative, quiet: true))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "IMAGE_NONFINITE_INPUT: Grayscale floating-point image contains non-finite values (NaN or Infinity)."));
        }

        if (settings.Method == EdgeDetectionMethod.OnnxEdge)
        {
            return Task.FromResult(ExecuteOnnxEdge(in settings, src, grayNative.Size(), grayNative.Depth()));
        }

        // CV_8U + Canny 保持原生 8 位 OpenCV 高速路径，保证既有黄金基准 100% 零漂移
        if (depth == MatType.CV_8U && settings.Method == EdgeDetectionMethod.Canny)
        {
            return Task.FromResult(ExecuteNative8BitCanny(grayNative, in settings));
        }

        // CV_16U / CV_32F 高位深 Canny 以及全部位深下的 Sobel / Scharr / Laplacian：走纯托管连续浮点保精度梯度路径
        return Task.FromResult(ExecuteManagedHighPrecisionClassical(grayNative, depth, in settings));
    }

    private OperatorExecutionOutput ExecuteNative8BitCanny(Mat gray8u, in EdgeDetectionSettings settings)
    {
        using var processedSrc = new Mat();
        if (settings.EffectiveEnableGaussianBlur)
        {
            var ksize = settings.EffectiveGaussianKernelSize;
            Cv2.GaussianBlur(gray8u, processedSrc, new Size(ksize, ksize), EdgeDetectionCore.DefaultGaussianBlurSigma);
        }
        else
        {
            gray8u.CopyTo(processedSrc);
        }

        var threshold1 = settings.EffectiveThreshold1;
        var threshold2 = settings.EffectiveThreshold2;
        if (settings.EffectiveAutoThreshold)
        {
            switch (settings.EffectiveAutoStrategy)
            {
                case EdgeDetectionAutoStrategy.GradientPercentile:
                    (threshold1, threshold2) = ComputeGradientPercentileThresholds8Bit(processedSrc, 0.70, 0.90);
                    break;
                case EdgeDetectionAutoStrategy.RecallGuardPercentile:
                    (threshold1, threshold2) = ComputeGradientPercentileThresholds8Bit(processedSrc, 0.50, 0.82);
                    break;
                case EdgeDetectionAutoStrategy.OtsuGradient:
                    (threshold1, threshold2) = ComputeOtsuGradientThresholds8Bit(processedSrc, settings.EffectiveApertureSize);
                    break;
                default:
                    var median = ComputeMedianIntensity8Bit(processedSrc);
                    threshold1 = Math.Clamp((1.0 - settings.EffectiveAutoThresholdSigma) * median, 0.0, 255.0);
                    threshold2 = Math.Clamp((1.0 + settings.EffectiveAutoThresholdSigma) * median, 0.0, 255.0);
                    break;
            }

            if (threshold2 <= threshold1)
            {
                threshold2 = Math.Min(255.0, threshold1 + 1.0);
            }
        }

        Mat? dst = null;
        try
        {
            dst = new Mat();
            Cv2.Canny(processedSrc, dst, threshold1, threshold2, settings.EffectiveApertureSize, settings.EffectiveL2Gradient);
            var edgePixelRatio = dst.Width > 0 && dst.Height > 0
                ? (double)Cv2.CountNonZero(dst) / ((long)dst.Width * dst.Height)
                : 0.0;
            var pngBytes = dst.ToBytes(".png");

            return OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
            {
                { "Edges", pngBytes },
                { "Method", settings.CanonicalMethodName },
                { "Threshold1Used", threshold1 },
                { "Threshold2Used", threshold2 },
                { "AutoThreshold", settings.EffectiveAutoThreshold },
                { "AutoThresholdStrategy", settings.EffectiveAutoStrategyName },
                { "EdgePixelRatio", edgePixelRatio },
                { "InputBitDepth", gray8u.Depth().ToString(System.Globalization.CultureInfo.InvariantCulture) }
            }));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dst?.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput ExecuteManagedHighPrecisionClassical(
        Mat grayNative,
        MatType depth,
        in EdgeDetectionSettings settings)
    {
        var width = grayNative.Cols;
        var height = grayNative.Rows;
        EdgeDetectionBufferExecutionResult coreResult;

        if (depth == MatType.CV_8U)
        {
            var pixels = ExtractSingleChannelUInt8(grayNative);
            coreResult = EdgeDetectionCore.ExecuteClassicalUInt8(pixels, width, height, in settings);
        }
        else if (depth == MatType.CV_16U)
        {
            var pixels = ExtractSingleChannelUInt16(grayNative);
            coreResult = EdgeDetectionCore.ExecuteClassicalUInt16(pixels, width, height, in settings);
        }
        else if (depth == MatType.CV_32F)
        {
            var pixels = ExtractSingleChannelFloat32(grayNative);
            if (!EdgeDetectionCore.TryExecuteClassicalFloat32(pixels, width, height, in settings, out coreResult, out var floatError))
            {
                return OperatorExecutionOutput.Failure(floatError);
            }
        }
        else
        {
            return OperatorExecutionOutput.Failure($"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth {depth}.");
        }

        Mat? dst = null;
        try
        {
            dst = WriteByteMaskToMat(coreResult.EdgeMask, width, height);
            var pngBytes = dst.ToBytes(".png");

            return OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
            {
                { "Edges", pngBytes },
                { "Method", settings.CanonicalMethodName },
                { "Threshold1Used", coreResult.Threshold1Used },
                { "Threshold2Used", coreResult.Threshold2Used },
                { "AutoThreshold", settings.EffectiveAutoThreshold },
                { "AutoThresholdStrategy", settings.EffectiveAutoStrategyName },
                { "EdgePixelRatio", coreResult.EdgePixelRatio },
                { "InputBitDepth", depth.ToString() }
            }));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dst?.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput ExecuteOnnxEdge(
        in EdgeDetectionSettings settings,
        Mat src,
        Size targetSize,
        MatType sourceDepth)
    {
        var edgeThreshold = settings.EffectiveEdgeBinarizationThreshold;
        ResolvedModelTarget modelTarget;
        try
        {
            modelTarget = ModelCatalog.ResolveExplicitOrCatalog(
                settings.EffectiveEdgeModelPath,
                settings.EffectiveEdgeModelId,
                settings.EffectiveModelCatalogPath,
                SupportedEdgeCatalogTypes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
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
        Cv2.Resize(probability, resizedProbability, targetSize, 0, 0, InterpolationFlags.Linear);

        using var probabilityByte = new Mat();
        resizedProbability.ConvertTo(probabilityByte, MatType.CV_8UC1, 255.0);

        Mat? dst = null;
        try
        {
            dst = new Mat();
            Cv2.Threshold(probabilityByte, dst, Math.Clamp(edgeThreshold, 0.0, 1.0) * 255.0, 255, ThresholdTypes.Binary);

            var edgePixelRatio = dst.Width > 0 && dst.Height > 0
                ? (double)Cv2.CountNonZero(dst) / ((long)dst.Width * dst.Height)
                : 0.0;
            var pngBytes = dst.ToBytes(".png");

            return OperatorExecutionOutput.Success(CreateImageOutput(dst, new Dictionary<string, object>
            {
                { "Edges", pngBytes },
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
                { "InputBitDepth", sourceDepth.ToString() }
            }));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            dst?.Dispose();
            throw;
        }
    }

    private static byte[] ExtractSingleChannelUInt8(Mat gray8u)
    {
        var width = gray8u.Cols;
        var height = gray8u.Rows;
        var buffer = new byte[width * height];
        if (gray8u.IsContinuous())
        {
            Marshal.Copy(gray8u.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        var step = (long)gray8u.Step();
        unsafe
        {
            var basePtr = (byte*)gray8u.DataPointer;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy((nint)(basePtr + (y * step)), buffer, y * width, width);
            }
        }

        return buffer;
    }

    private static ushort[] ExtractSingleChannelUInt16(Mat gray16u)
    {
        var width = gray16u.Cols;
        var height = gray16u.Rows;
        var buffer = new ushort[width * height];
        var step = (long)gray16u.Step();
        unsafe
        {
            var basePtr = (byte*)gray16u.DataPointer;
            fixed (ushort* dstBase = buffer)
            {
                var rowBytes = (long)width * sizeof(ushort);
                for (var y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(
                        basePtr + (y * step),
                        dstBase + (y * width),
                        rowBytes,
                        rowBytes);
                }
            }
        }

        return buffer;
    }

    private static float[] ExtractSingleChannelFloat32(Mat gray32f)
    {
        var width = gray32f.Cols;
        var height = gray32f.Rows;
        var buffer = new float[width * height];
        if (gray32f.IsContinuous())
        {
            Marshal.Copy(gray32f.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        var step = (long)gray32f.Step();
        unsafe
        {
            var basePtr = (byte*)gray32f.DataPointer;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy((nint)(basePtr + (y * step)), buffer, y * width, width);
            }
        }

        return buffer;
    }

    private static Mat WriteByteMaskToMat(byte[] mask, int width, int height)
    {
        var dst = new Mat(height, width, MatType.CV_8UC1);
        if (dst.IsContinuous())
        {
            Marshal.Copy(mask, 0, dst.Data, mask.Length);
            return dst;
        }

        var step = (long)dst.Step();
        unsafe
        {
            var basePtr = (byte*)dst.DataPointer;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(mask, y * width, (nint)(basePtr + (y * step)), width);
            }
        }

        return dst;
    }

    private static (double Low, double High) ComputeGradientPercentileThresholds8Bit(Mat gray, double lowPercentile, double highPercentile)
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
            var fallbackMedian = ComputeMedianIntensity8Bit(gray);
            return (
                Math.Clamp(fallbackMedian * 0.67, 0.0, 255.0),
                Math.Clamp(Math.Max(fallbackMedian * 1.33, fallbackMedian + 1.0), 1.0, 255.0));
        }

        if (high <= low)
        {
            // 当所有正梯度近似等高（如清晰阶跃边），应压低 low 而不是把 high 抬高超过最大真实梯度导致 0 强边缘
            high = Math.Max(2.0, high * 0.90);
            low = Math.Max(1.0, Math.Min(high - 1.0, high * 0.50));
        }
        else
        {
            low = Math.Max(1.0, low);
            high = Math.Max(low + 1.0, high);
        }
        return (low, high);
    }

    private static (double Low, double High) ComputeOtsuGradientThresholds8Bit(Mat gray, int apertureSize = 3)
    {
        using var gradX = new Mat();
        using var gradY = new Mat();
        using var magnitude = new Mat();
        using var magnitudeByte = new Mat();
        using var otsuMask = new Mat();
        Cv2.Sobel(gray, gradX, MatType.CV_32FC1, 1, 0, apertureSize);
        Cv2.Sobel(gray, gradY, MatType.CV_32FC1, 0, 1, apertureSize);
        Cv2.Magnitude(gradX, gradY, magnitude);
        Cv2.MinMaxLoc(magnitude, out _, out double maxMag);
        if (!double.IsFinite(maxMag) || maxMag <= 1e-6)
        {
            return ComputeGradientPercentileThresholds8Bit(gray, 0.55, 0.85);
        }

        Cv2.Normalize(magnitude, magnitudeByte, 0, 255, NormTypes.MinMax, MatType.CV_8UC1);
        var otsu = Cv2.Threshold(magnitudeByte, otsuMask, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        if (otsu <= 0)
        {
            // 纯二值阶跃（仅 0 与 255 两峰）时 Otsu 返回 0，按真实梯度幅值 maxMag 给出稳健滞后阈值
            var fallbackHigh = Math.Max(2.0, maxMag * 0.80);
            var fallbackLow = Math.Max(1.0, Math.Min(fallbackHigh - 1.0, maxMag * 0.35));
            return (fallbackLow, fallbackHigh);
        }

        // 反归一化回真实梯度幅值量纲，避免低对比度阶跃在 MinMax 拉伸后阈值虚高致 0 边缘
        var otsuMag = (otsu / 255.0) * maxMag;
        var low = Math.Max(1.0, otsuMag * 0.50);
        var high = Math.Max(low + 1.0, Math.Min(otsuMag * 1.15, maxMag * 0.95));
        return (low, high);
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
        var depth = src.Depth();
        if (depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            throw new InvalidOperationException("IMAGE_NONFINITE_INPUT: Input floating-point image contains non-finite values (NaN or Infinity).");
        }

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
        var step = (long)rgb.Step();

        if (depth == MatType.CV_8U)
        {
            const float inv255 = 1f / 255f;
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

        if (depth == MatType.CV_16U)
        {
            const float inv65535 = 1f / ushort.MaxValue;
            unsafe
            {
                var basePtr = (byte*)rgb.DataPointer;
                for (var y = 0; y < height; y++)
                {
                    var rowPtr = (ushort*)(basePtr + (y * step));
                    var rowOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var pixelOffset = x * 3;
                        var dstIndex = rowOffset + x;
                        bufferSpan[dstIndex] = rowPtr[pixelOffset] * inv65535;
                        bufferSpan[planeSize + dstIndex] = rowPtr[pixelOffset + 1] * inv65535;
                        bufferSpan[(planeSize * 2) + dstIndex] = rowPtr[pixelOffset + 2] * inv65535;
                    }
                }
            }

            return tensor;
        }

        if (depth == MatType.CV_32F)
        {
            using var rgbFlat = rgb.Reshape(1);
            Cv2.MinMaxLoc(rgbFlat, out double minVal, out double maxVal);
            if (!EdgeDetectionCore.TryPlanContinuousIntensityDomain("CV_32F", minVal, maxVal, out var plan, out var planError))
            {
                throw new InvalidOperationException(planError);
            }

            var invUnitScale = plan.IsConstant ? 0.0 : plan.ScaleToContinuousByteDomain / 255.0;
            var offset = plan.OffsetBeforeScale;
            unsafe
            {
                var basePtr = (byte*)rgb.DataPointer;
                for (var y = 0; y < height; y++)
                {
                    var rowPtr = (float*)(basePtr + (y * step));
                    var rowOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var pixelOffset = x * 3;
                        var dstIndex = rowOffset + x;
                        bufferSpan[dstIndex] = (float)Math.Clamp((rowPtr[pixelOffset] - offset) * invUnitScale, 0.0, 1.0);
                        bufferSpan[planeSize + dstIndex] = (float)Math.Clamp((rowPtr[pixelOffset + 1] - offset) * invUnitScale, 0.0, 1.0);
                        bufferSpan[(planeSize * 2) + dstIndex] = (float)Math.Clamp((rowPtr[pixelOffset + 2] - offset) * invUnitScale, 0.0, 1.0);
                    }
                }
            }

            return tensor;
        }

        throw new InvalidOperationException($"IMAGE_DEPTH_UNSUPPORTED: Unsupported image depth for ONNX edge input: {depth}.");
    }

    internal static Mat EdgeOutputToProbabilityMap(Tensor<float> output, int fallbackWidth, int fallbackHeight)
    {
        var dimensions = output.Dimensions.ToArray();
        var (height, width) = ResolveOutputMapSize(dimensions, fallbackWidth, fallbackHeight);
        var map = new Mat(height, width, MatType.CV_32FC1);
        try
        {
        var minValue = float.PositiveInfinity;
        var maxValue = float.NegativeInfinity;
        var hasInvalid = false;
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
                            if (!float.IsFinite(value))
                            {
                                dstRow[x] = float.NaN;
                                hasInvalid = true;
                                continue;
                            }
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
                            if (!float.IsFinite(value))
                            {
                                dstRow[x] = float.NaN;
                                hasInvalid = true;
                                continue;
                            }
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
                        if (!float.IsFinite(value))
                        {
                            dstRow[x] = float.NaN;
                            hasInvalid = true;
                            continue;
                        }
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
                        var v = dstRow[x];
                        dstRow[x] = float.IsFinite(v) ? 1.0f / (1.0f + MathF.Exp(-v)) : 0f;
                    }
                }
            }
            else if (hasInvalid)
            {
                for (var y = 0; y < height; y++)
                {
                    var dstRow = (float*)(basePtr + (y * mapStep));
                    for (var x = 0; x < width; x++)
                    {
                        if (!float.IsFinite(dstRow[x]))
                        {
                            dstRow[x] = 0f;
                        }
                    }
                }
            }
        }

        return map;
        }
        catch
        {
            map.Dispose();
            throw;
        }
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

    private static double ComputeMedianIntensity8Bit(Mat gray)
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
