// SubpixelEdgeDetectionOperator.cs
// 亚像素边缘检测算子
// 提供四引擎（Devernay / Steger / GradientInterp / GaussianFit）亚像素级边缘定位、条件参数隔离与高位深兼容
// 作者：蘅芜君
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "亚像素边缘",
    Description = "Non-industrial reference / 非工业定型的亚像素边缘参考实现；用于计量前必须完成应用级验证。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    Lifecycle = OperatorLifecycle.Reference,
    LifecycleNote = "非工业定型的亚像素边缘参考实现；用于计量前必须完成应用级精度验证。",
    IconName = "edge-subpixel",
    Tags = new[] { "experimental", "non-industrial-reference", "subpixel-edge" }
)]
[AlgorithmInfo(
    Name = "多引擎亚像素边缘定位（Devernay连续高斯导数 / Steger海森特征 / 法向梯度插值）",
    CoreApi = "SubpixelEdgeDetectionCore + OperatorImageDepthHelper + Cv2.SepFilter2D -> DevernaySubpixelEdgeEngine.DetectFromGradients | StegerSubpixelEdgeDetector.DetectEdges | Cv2.Canny(8U) -> Cv2.Sobel(CV_64F) -> Cv2.Remap(抛物线/对数高斯三点拟合)",
    ImplementationStrategy = "支持 CV_8U/CV_16U/CV_32F（1/3/4 通道，32F 前置拦截 NaN/Infinity）输入与四类参考引擎隔离分派：Devernay 模式直接在原生保位深灰度转连续 CV_64F 场上计算可分离高斯一阶导数，执行轴向一维抛物线亚像素非极大值抑制与双阈值滞后链码连接；Steger 模式固定安全候选门限 (50, 150) 并在连续 CV_64F 高斯一/二阶导数场上提取海森特征方向零交叉亚像素边缘；GradientInterp 与 GaussianFit 模式在 8 位 Canny 候选轮廓点（高位深先经安全仿射映射至 8-bit 仅用于候选提取）上，沿连续 CV_64F 平滑场的 Sobel 梯度法向双线性重采样 M(-1)/M(0)/M(+1) 执行三点抛物线或对数高斯峰值偏移修正（钳位至 ±0.5 px），最终在统一 CV_8UC3 画布上经 Liang-Barsky 视口裁剪安全绘制叠加层。",
    TimeComplexity = "O(W*H*K_sigma + E)（K_sigma 为与 Sigma 成正比的一维高斯核长，E 为候选边缘点数）",
    TypicalLatency = "1080p 图像 GradientInterp/GaussianFit/Devernay 模式通常 8~30 ms；Steger 海森二阶导特征分解开销较高，约 20~80 ms",
    SpaceComplexity = "O(W*H + E)",
    SuitableUseCases = new[]
    {
        "需要获取亚像素浮点坐标（X, Y）与局部梯度法向量（NormalX, NormalY）的边缘轮廓预提取、几何拟合前端研究与算法原型对比。",
        "阶跃边缘场景下在 1/3/4 通道（含 BGRA）或 16U/32F 高位深图像上采用 Devernay 连续高斯导数模式获取无栅格阶梯伪影的平滑亚像素边缘链。"
    },
    UnsuitableUseCases = new[]
    {
        "未经现场光学标定、重复性验证与 GR&R 量具分析签核的严苛工业尺寸计量终检（当前生命周期为 Reference 非工业定型参考实现）。"
    },
    KnownLimitations = new[]
    {
        "所有模式均在 CV_8UC3 输出画布上对每个检出边缘点裁剪绘制圆点与 5 px 法向短线，全图高密度纹理产生数万边缘点时可视化渲染开销显著。",
        "Steger 模式内部采用固定安全 Canny 候选门限 (50, 150) 筛选海森特征评估域，极微弱低对比度脊线场景需结合 EdgeThreshold 与前置对比度调整验证。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(SubpixelEdgeDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(SubpixelEdgeDetectionCore))]
[OperatorGenerationDependency(typeof(SubpixelEdgeDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(DevernaySubpixelEdgeEngine))]
[OperatorGenerationDependency(typeof(StegerSubpixelEdgeDetector))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorParameterRule("EdgeThreshold",
    DisabledWhenAll = new[] { "Method!=Steger" },
    HiddenWhenAll = new[] { "Method!=Steger" },
    IgnoredWhenAll = new[] { "Method!=Steger" },
    ReasonCode = SubpixelEdgeDetectionCore.EdgeThresholdRuleReasonCode)]
[OperatorParameterRule("LowThreshold",
    DisabledWhenAll = new[] { "Method==Steger" },
    HiddenWhenAll = new[] { "Method==Steger" },
    IgnoredWhenAll = new[] { "Method==Steger" },
    ReasonCode = SubpixelEdgeDetectionCore.LowThresholdRuleReasonCode)]
[OperatorParameterRule("HighThreshold",
    DisabledWhenAll = new[] { "Method==Steger" },
    HiddenWhenAll = new[] { "Method==Steger" },
    IgnoredWhenAll = new[] { "Method==Steger" },
    ReasonCode = SubpixelEdgeDetectionCore.HighThresholdRuleReasonCode)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待提取亚像素边缘点的输入图像（支持 CV_8U / CV_16U / CV_32F 位深的 1 通道灰度、3 通道 BGR 或 4 通道 BGRA 图像）。")]
[OutputPort("Image", "可视化结果图", PortDataType.Image, Description = "统一转换至 CV_8UC3 画布并经视口安全裁剪绘制绿色亚像素边缘圆点、5 px 蓝色单位法向矢量短线与边缘计数标题的可视化图像。")]
[OutputPort("Edges", "亚像素边缘点集", PortDataType.Any, Description = "亚像素边缘点字典列表（List<Dictionary<string, object>>，每项包含浮点坐标 X、Y，单位梯度法向量 NormalX、NormalY 及梯度强度 Strength）。")]
[OperatorParam("LowThreshold", "Low Threshold", "double", DefaultValue = 50.0, Min = 0.0, Max = 255.0, Description = "双阈值滞后边缘追踪的低梯度阈值（0~255，用于连接与强边缘相邻的连续弱边缘点，须小于高阈值；Steger 模式下隐藏并忽略）。")]
[OperatorParam("HighThreshold", "High Threshold", "double", DefaultValue = 150.0, Min = 0.0, Max = 255.0, Description = "双阈值滞后边缘追踪的高梯度阈值（0~255，梯度强度达到该值的像素作为可靠边缘链起始种子；Steger 模式下隐藏并忽略）。")]
[OperatorParam("Sigma", "Gaussian Sigma", "double", DefaultValue = 1.0, Min = 0.1, Max = 10.0, Description = "高斯一阶/二阶导数或前置高斯平滑的空间尺度标准差 σ（0.1~10.0 px，σ 越大抗噪越强但紧密平行双边缘易融合）。")]
[OperatorParam("Method", "Method", "enum", DefaultValue = "GradientInterp", Options = new[] { "Steger|Steger海森特征脊线亚像素", "GradientInterp|GradientInterp法向梯度抛物线插值", "GaussianFit|GaussianFit法向对数高斯三点拟合", "Devernay|Devernay连续高斯导数亚像素" }, Description = "亚像素定位算法：Devernay 采用连续高斯一阶导数与一维亚像素 NMS 链码追踪，Steger 采用海森二阶导特征，GradientInterp/GaussianFit 基于 Canny 候选点沿法向插值。")]
[OperatorParam("EdgeThreshold", "Steger Edge Threshold", "double", DefaultValue = 10.0, Min = 0.0, Max = 1000.0, Description = "仅在 Steger 海森特征模式下生效的最小边缘响应强度过滤阈值（0~1000，其余三种模式下隐藏并忽略）。")]
public class SubpixelEdgeDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.SubpixelEdgeDetection;

    public SubpixelEdgeDetectionOperator(ILogger<SubpixelEdgeDetectionOperator> logger) : base(logger)
    {
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        SubpixelEdgeDetectionCore.ValidateParameters(@operator);

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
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
        if (!SubpixelEdgeDetectionCore.TryValidateImageLayout(
                depthName,
                src.Channels(),
                hasNonFiniteFloat,
                out _,
                out var layoutError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(layoutError));
        }

        if (!SubpixelEdgeDetectionCore.TryResolveParameters(@operator, out var settings, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        return RunCpuBoundWork(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var grayNative = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
            if (depth == MatType.CV_32F && !Cv2.CheckRange(grayNative, quiet: true))
            {
                return OperatorExecutionOutput.Failure(
                    $"{SubpixelEdgeDetectionCore.FailureCodeNonFiniteInput}: Grayscale CV_32F image contains non-finite values (NaN or Infinity).");
            }

            List<SubpixelEdgeDetectionPointData> edgePoints;
            int contourCount;

            switch (settings.Method)
            {
                case SubpixelEdgeDetectionMethod.Steger:
                {
                    edgePoints = DetectEdgesSteger(grayNative, depth, depthName, in settings, cancellationToken);
                    contourCount = edgePoints.Count > 0 ? 1 : 0;
                    break;
                }
                case SubpixelEdgeDetectionMethod.Devernay:
                {
                    (edgePoints, contourCount) = DetectEdgesDevernay(grayNative, depth, depthName, in settings, cancellationToken);
                    break;
                }
                default:
                {
                    (edgePoints, contourCount) = DetectEdgesTraditional(grayNative, depth, depthName, in settings, cancellationToken);
                    break;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            Mat? resultImage = null;
            try
            {
                resultImage = OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
                var overlayPlan = SubpixelEdgeDetectionCore.BuildOverlayPlan(
                    resultImage.Cols,
                    resultImage.Rows,
                    edgePoints,
                    settings.CanonicalMethodName);

                for (var i = 0; i < overlayPlan.EdgeDots.Count; i++)
                {
                    var dot = overlayPlan.EdgeDots[i];
                    Cv2.Circle(resultImage, new Point(dot.CenterX, dot.CenterY), dot.Radius, new Scalar(0, 255, 0), -1);
                }

                for (var i = 0; i < overlayPlan.NormalSegments.Count; i++)
                {
                    var seg = overlayPlan.NormalSegments[i];
                    Cv2.Line(
                        resultImage,
                        new Point(seg.StartX, seg.StartY),
                        new Point(seg.EndX, seg.EndY),
                        new Scalar(255, 0, 0),
                        1);
                }

                Cv2.PutText(
                    resultImage,
                    overlayPlan.TitleText,
                    new Point(overlayPlan.TitleAnchor.X, overlayPlan.TitleAnchor.Y),
                    HersheyFonts.HersheySimplex,
                    0.7,
                    new Scalar(255, 255, 0),
                    2);

                var additionalData = SubpixelEdgeDetectionCore.BuildAdditionalOutputData(
                    edgePoints,
                    contourCount,
                    in settings);

                var outputMat = resultImage;
                resultImage = null;
                return OperatorExecutionOutput.Success(CreateImageOutput(outputMat, additionalData));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                resultImage?.Dispose();
                resultImage = null;
                throw;
            }
            finally
            {
                resultImage?.Dispose();
            }
        }, cancellationToken);
    }

    private static List<SubpixelEdgeDetectionPointData> DetectEdgesSteger(
        Mat grayNative,
        MatType depth,
        string depthName,
        in SubpixelEdgeDetectionSettings settings,
        CancellationToken cancellationToken)
    {
        if (depth == MatType.CV_8U)
        {
            using var detector = new StegerSubpixelEdgeDetector
            {
                Sigma = settings.Sigma,
                EdgeThreshold = settings.EffectiveEdgeThreshold,
                MaxOffset = SubpixelEdgeDetectionCore.DefaultMaxOffset
            };

            // Steger 模式下固定传入安全默认 Canny 门限 (50.0, 150.0)，严禁传入隐藏态 LowThreshold/HighThreshold
            var detected = detector.DetectEdges(
                grayNative,
                SubpixelEdgeDetectionCore.StegerFixedCannyLowThreshold,
                SubpixelEdgeDetectionCore.StegerFixedCannyHighThreshold);

            var points = new List<SubpixelEdgeDetectionPointData>(detected.Count);
            for (var i = 0; i < detected.Count; i++)
            {
                var pt = detected[i];
                points.Add(new SubpixelEdgeDetectionPointData(pt.X, pt.Y, pt.NormalX, pt.NormalY, pt.Strength));
            }

            return points;
        }

        // CV_16U / CV_32F：StegerSubpixelEdgeDetector.DetectEdges 内部直接调用仅支持 CV_8U 的 Cv2.Canny；
        // 此处先将无损灰度安全仿射映射至 8-bit 仅用于提取 Canny (50, 150) 候选掩膜，
        // 一阶与二阶高斯导数则直接在原生高精度灰度转连续 CV_64F 场上通过 SepFilter2D 计算。
        var margin = SubpixelEdgeDetectionCore.GetStegerKernelRadius(settings.Sigma);
        if (grayNative.Cols <= margin * 2 || grayNative.Rows <= margin * 2)
        {
            return new List<SubpixelEdgeDetectionPointData>();
        }

        Cv2.MinMaxLoc(grayNative, out double minVal, out double maxVal);
        if (!SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain(depthName, minVal, maxVal, out var domainPlan, out var domainError))
        {
            throw new InvalidOperationException(domainError);
        }

        if (domainPlan.IsConstant)
        {
            return new List<SubpixelEdgeDetectionPointData>();
        }

        using var cannyGray8u = OperatorImageDepthHelper.ConvertSingleChannelToByte(grayNative, out _, out _);
        using var cannySource8u = new Mat();
        var blurKsize = SubpixelEdgeDetectionCore.ComputeStegerCannyBlurKernelSize(settings.Sigma);
        Cv2.GaussianBlur(cannyGray8u, cannySource8u, new Size(blurKsize, blurKsize), settings.Sigma, settings.Sigma);

        using var edges = new Mat();
        Cv2.Canny(
            cannySource8u,
            edges,
            SubpixelEdgeDetectionCore.StegerFixedCannyLowThreshold,
            SubpixelEdgeDetectionCore.StegerFixedCannyHighThreshold);

        if (Cv2.CountNonZero(edges) == 0)
        {
            return new List<SubpixelEdgeDetectionPointData>();
        }

        using var gray64F = ConvertNativeGrayToContinuous64F(grayNative, in domainPlan);
        var (smoothK, firstK, secondK, radius) = SubpixelEdgeDetectionCore.CreateStegerGaussianKernels(settings.Sigma);
        using var smoothKernelMat = Mat.FromArray(smoothK);
        using var firstKernelMat = Mat.FromArray(firstK);
        using var secondKernelMat = Mat.FromArray(secondK);

        using var dxMat = new Mat();
        using var dyMat = new Mat();
        using var dxxMat = new Mat();
        using var dyyMat = new Mat();
        using var dxyMat = new Mat();

        Cv2.SepFilter2D(gray64F, dxMat, MatType.CV_64F, firstKernelMat, smoothKernelMat);
        Cv2.SepFilter2D(gray64F, dyMat, MatType.CV_64F, smoothKernelMat, firstKernelMat);
        Cv2.SepFilter2D(gray64F, dxxMat, MatType.CV_64F, secondKernelMat, smoothKernelMat);
        Cv2.SepFilter2D(gray64F, dyyMat, MatType.CV_64F, smoothKernelMat, secondKernelMat);
        Cv2.SepFilter2D(gray64F, dxyMat, MatType.CV_64F, firstKernelMat, firstKernelMat);

        var candidateMask = CopyMatToFlatByteArray(edges);
        var dx = CopyMatToFlatDoubleArray(dxMat);
        var dy = CopyMatToFlatDoubleArray(dyMat);
        var dxx = CopyMatToFlatDoubleArray(dxxMat);
        var dyy = CopyMatToFlatDoubleArray(dyyMat);
        var dxy = CopyMatToFlatDoubleArray(dxyMat);

        return SubpixelEdgeDetectionCore.EvaluateStegerCandidates(
            candidateMask,
            grayNative.Cols,
            grayNative.Rows,
            radius,
            dx,
            dy,
            dxx,
            dyy,
            dxy,
            settings.EffectiveEdgeThreshold,
            SubpixelEdgeDetectionCore.DefaultMaxOffset,
            cancellationToken);
    }

    private static (List<SubpixelEdgeDetectionPointData> Points, int ContourCount) DetectEdgesDevernay(
        Mat grayNative,
        MatType depth,
        string depthName,
        in SubpixelEdgeDetectionSettings settings,
        CancellationToken cancellationToken)
    {
        if (grayNative.Cols < 3 || grayNative.Rows < 3)
        {
            return (new List<SubpixelEdgeDetectionPointData>(), 0);
        }

        using var gray64F = new Mat();
        if (depth == MatType.CV_8U)
        {
            grayNative.ConvertTo(gray64F, MatType.CV_64F);
        }
        else
        {
            Cv2.MinMaxLoc(grayNative, out double minVal, out double maxVal);
            if (!SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain(depthName, minVal, maxVal, out var domainPlan, out var domainError))
            {
                throw new InvalidOperationException(domainError);
            }

            if (domainPlan.IsConstant)
            {
                return (new List<SubpixelEdgeDetectionPointData>(), 0);
            }

            var alpha = domainPlan.ScaleToContinuousByteDomain;
            var beta = -domainPlan.OffsetBeforeScale * alpha;
            grayNative.ConvertTo(gray64F, MatType.CV_64F, alpha, beta);
        }

        var (smoothKernel, derivKernel, _) = DevernaySubpixelEdgeEngine.CreateGaussianKernels(settings.Sigma);
        using var smoothKernelMat = Mat.FromArray(smoothKernel);
        using var derivKernelMat = Mat.FromArray(derivKernel);
        using var gradXMat = new Mat();
        using var gradYMat = new Mat();

        Cv2.SepFilter2D(gray64F, gradXMat, MatType.CV_64F, derivKernelMat, smoothKernelMat, borderType: BorderTypes.Replicate);
        Cv2.SepFilter2D(gray64F, gradYMat, MatType.CV_64F, smoothKernelMat, derivKernelMat, borderType: BorderTypes.Replicate);

        var gradX = CopyMatToFlatDoubleArray(gradXMat);
        var gradY = CopyMatToFlatDoubleArray(gradYMat);

        var result = DevernaySubpixelEdgeEngine.DetectFromGradients(
            gradX,
            gradY,
            grayNative.Cols,
            grayNative.Rows,
            settings.EffectiveLowThreshold,
            settings.EffectiveHighThreshold,
            cancellationToken: cancellationToken);

        var edgePoints = new List<SubpixelEdgeDetectionPointData>(result.Points.Count);
        for (var i = 0; i < result.Points.Count; i++)
        {
            var pt = result.Points[i];
            edgePoints.Add(new SubpixelEdgeDetectionPointData(
                X: pt.X,
                Y: pt.Y,
                NormalX: pt.NormalX,
                NormalY: pt.NormalY,
                Strength: pt.Strength));
        }

        return (edgePoints, result.ContourCount);
    }

    private static (List<SubpixelEdgeDetectionPointData> Points, int ContourCount) DetectEdgesTraditional(
        Mat grayNative,
        MatType depth,
        string depthName,
        in SubpixelEdgeDetectionSettings settings,
        CancellationToken cancellationToken)
    {
        if (grayNative.Cols < 3 || grayNative.Rows < 3)
        {
            return (new List<SubpixelEdgeDetectionPointData>(), 0);
        }

        var kernelSize = SubpixelEdgeDetectionCore.ComputeTraditionalBlurKernelSize(settings.Sigma);
        using var edges = new Mat();
        using var sobelX = new Mat();
        using var sobelY = new Mat();
        using var gradMag = new Mat();
        Point[][] contours;

        if (depth == MatType.CV_8U)
        {
            using var blurred8u = new Mat();
            Cv2.GaussianBlur(grayNative, blurred8u, new Size(kernelSize, kernelSize), settings.Sigma);
            Cv2.Canny(blurred8u, edges, settings.EffectiveLowThreshold, settings.EffectiveHighThreshold);
            Cv2.FindContours(edges, out contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);

            Cv2.Sobel(blurred8u, sobelX, MatType.CV_64F, 1, 0, 3);
            Cv2.Sobel(blurred8u, sobelY, MatType.CV_64F, 0, 1, 3);
            Cv2.Magnitude(sobelX, sobelY, gradMag);
        }
        else
        {
            Cv2.MinMaxLoc(grayNative, out double minVal, out double maxVal);
            if (!SubpixelEdgeDetectionCore.TryPlanContinuousIntensityDomain(depthName, minVal, maxVal, out var domainPlan, out var domainError))
            {
                throw new InvalidOperationException(domainError);
            }

            if (domainPlan.IsConstant)
            {
                return (new List<SubpixelEdgeDetectionPointData>(), 0);
            }

            // Canny 候选轮廓提取：仅在候选阶段安全仿射映射至 8-bit 供 Cv2.Canny 使用
            using var cannyGray8u = OperatorImageDepthHelper.ConvertSingleChannelToByte(grayNative, out _, out _);
            using var cannyBlurred8u = new Mat();
            Cv2.GaussianBlur(cannyGray8u, cannyBlurred8u, new Size(kernelSize, kernelSize), settings.Sigma);
            Cv2.Canny(cannyBlurred8u, edges, settings.EffectiveLowThreshold, settings.EffectiveHighThreshold);
            Cv2.FindContours(edges, out contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxNone);

            // Sobel 梯度与法向插值：在原生高精度灰度转连续 CV_64F 平滑场上计算，避免 8-bit 量化伪影
            using var gray64F = ConvertNativeGrayToContinuous64F(grayNative, in domainPlan);
            using var blurred64F = new Mat();
            Cv2.GaussianBlur(gray64F, blurred64F, new Size(kernelSize, kernelSize), settings.Sigma);
            Cv2.Sobel(blurred64F, sobelX, MatType.CV_64F, 1, 0, 3);
            Cv2.Sobel(blurred64F, sobelY, MatType.CV_64F, 0, 1, 3);
            Cv2.Magnitude(sobelX, sobelY, gradMag);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var candidates = BuildCandidates(contours, grayNative.Cols, grayNative.Rows, sobelX, sobelY);
        if (candidates.Count == 0)
        {
            return (new List<SubpixelEdgeDetectionPointData>(), contours.Length);
        }

        // 沿法向双线性重采样浮点梯度幅值 M(-1), M(0), M(+1)；仅转换一次 CV_32FC1 供双向复用
        using var gradMag32F = new Mat();
        gradMag.ConvertTo(gradMag32F, MatType.CV_32FC1);
        var mMinusValues = SampleAlongGradient(gradMag32F, candidates, -1.0);
        var mPlusValues = SampleAlongGradient(gradMag32F, candidates, 1.0);

        var refinedPoints = SubpixelEdgeDetectionCore.RefineTraditionalCandidates(
            candidates,
            mMinusValues,
            mPlusValues,
            useGaussianFit: settings.Method == SubpixelEdgeDetectionMethod.GaussianFit,
            maxOffset: SubpixelEdgeDetectionCore.DefaultMaxOffset);

        return (refinedPoints, contours.Length);
    }

    private static Mat ConvertNativeGrayToContinuous64F(
        Mat grayNative,
        in SubpixelEdgeDetectionIntensityDomainPlan domainPlan)
    {
        var gray64F = new Mat();
        try
        {
            var alpha = domainPlan.ScaleToContinuousByteDomain;
            var beta = -domainPlan.OffsetBeforeScale * alpha;
            grayNative.ConvertTo(gray64F, MatType.CV_64F, alpha, beta);
            return gray64F;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            gray64F.Dispose();
            throw;
        }
    }

    private static List<SubpixelEdgeDetectionCandidate> BuildCandidates(
        Point[][] contours,
        int width,
        int height,
        Mat sobelX,
        Mat sobelY)
    {
        var candidates = new List<SubpixelEdgeDetectionCandidate>();
        var visited = new HashSet<(int X, int Y)>();

        for (var c = 0; c < contours.Length; c++)
        {
            var contour = contours[c];
            for (var i = 0; i < contour.Length; i++)
            {
                var point = contour[i];
                var x = point.X;
                var y = point.Y;

                if (x <= 0 || x >= width - 1 || y <= 0 || y >= height - 1 || !visited.Add((x, y)))
                {
                    continue;
                }

                var dx = sobelX.At<double>(y, x);
                var dy = sobelY.At<double>(y, x);
                if (SubpixelEdgeDetectionCore.TryCreateTraditionalCandidate(x, y, width, height, dx, dy, out var candidate))
                {
                    candidates.Add(candidate);
                }
            }
        }

        return candidates;
    }

    private static double[] SampleAlongGradient(
        Mat gradMag32F,
        IReadOnlyList<SubpixelEdgeDetectionCandidate> candidates,
        double direction)
    {
        using var mapX = new Mat(candidates.Count, 1, MatType.CV_32FC1);
        using var mapY = new Mat(candidates.Count, 1, MatType.CV_32FC1);
        for (var i = 0; i < candidates.Count; i++)
        {
            mapX.Set(i, 0, (float)(candidates[i].X + (direction * candidates[i].DxNorm)));
            mapY.Set(i, 0, (float)(candidates[i].Y + (direction * candidates[i].DyNorm)));
        }

        using var sampled = new Mat();
        Cv2.Remap(gradMag32F, sampled, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Replicate);

        var values = new double[candidates.Count];
        for (var i = 0; i < candidates.Count; i++)
        {
            values[i] = sampled.At<float>(i, 0);
        }

        return values;
    }

    private static byte[] CopyMatToFlatByteArray(Mat mat)
    {
        var width = mat.Cols;
        var height = mat.Rows;
        var buffer = new byte[width * height];
        if (mat.IsContinuous())
        {
            Marshal.Copy(mat.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        var stepBytes = (long)mat.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = (nint)(mat.Data.ToInt64() + (y * stepBytes));
            Marshal.Copy(rowPtr, buffer, y * width, width);
        }

        return buffer;
    }

    private static double[] CopyMatToFlatDoubleArray(Mat mat)
    {
        var width = mat.Cols;
        var height = mat.Rows;
        var buffer = new double[width * height];
        if (mat.IsContinuous())
        {
            Marshal.Copy(mat.Data, buffer, 0, buffer.Length);
            return buffer;
        }

        var stepBytes = (long)mat.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = (nint)(mat.Data.ToInt64() + (y * stepBytes));
            Marshal.Copy(rowPtr, buffer, y * width, width);
        }

        return buffer;
    }
}
