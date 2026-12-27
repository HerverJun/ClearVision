// GeometricFittingOperator.cs
// 几何拟合算子
// 对输入图像轮廓、Devernay 亚像素梯度边缘或上游点集执行直线、圆或椭圆鲁棒几何拟合
using System.Collections;
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "几何拟合",
    Description = "根据二值轮廓、Devernay 亚像素边缘或输入点集鲁棒拟合直线、圆或椭圆。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "fit",
    Keywords = new[] { "fit", "line fit", "circle fit", "ellipse fit", "ransac", "taubin", "tukey", "subpixel" },
    Version = "1.3.0"
)]
[AlgorithmInfo(
    Name = "多源亚像素点云与正交几何距离 IRLS 鲁棒图元拟合",
    CoreApi = "DevernaySubpixelEdgeEngine, GeometricFittingEngine (FitLine 正交TLS / FitCircle 加权Taubin+阻尼Gauss-Newton / FitEllipse 加权Halíř-Flusser+Sampson IRLS), Cv2.FindContours",
    ImplementationStrategy = "支持三类点集来源：ThresholdContour（4x 二值轮廓兼容路径）、SubpixelEdges（1x 原分辨率 Devernay 连续高斯导数亚像素边缘链）及 InputPoints（上游亚像素点云直通）；按最大长度、拟合内点 RMSE 最优或合并全轮廓策略筛选点集后，调用纯托管几何拟合引擎执行 L2、RANSAC 或基于正交几何距离的 Huber/Tukey Biweight 单调 IRLS（含 RANSAC 初值引导）拟合直线、圆或正定椭圆，并输出内点比例、残差统计与不确定度。",
    TimeComplexity = "点集拟合为 O((R + I) * N)（R 为 RANSAC 迭代数，I 为 IRLS 轮数，N 为拟合点数）；含图像边缘/轮廓提取时附加 O(W*H)",
    TypicalLatency = "InputPoints 点云直通（数百点）约 0.1~1.5 ms；含 2MP 图像 Devernay 亚像素边缘提取约 8~25 ms",
    SpaceComplexity = "InputPoints 模式为 O(W*H + N)（结果可视化图像与点云权重缓冲）；SubpixelEdges 模式附加 O(W*H) 双精度梯度场缓冲",
    SuitableUseCases = new[]
    {
        "承接卡尺、圆弧卡尺或亚像素边缘算子输出的点集（InputPoints），对含局部毛刺、遮挡离群点的直线、圆弧或椭圆进行高精度鲁棒几何拟合。",
        "直接从灰度图开启 SubpixelEdges + RansacGeoTukey，在原分辨率下提取 Devernay 连续亚像素边缘链并拟合最优残差几何图元。"
    },
    UnsuitableUseCases = new[]
    {
        "圆弧或椭圆有效角度覆盖极短（如低于 30°）且伴随高噪声的场景，此时代数与几何圆锥曲线参数病态易导致半径或长短轴发散。",
        "同一合并点云（AllContours）中包含多个分离目标且目标点数相当、未通过上游 ROI 隔离的多实例同时拟合（本算子单次拟合单个最优图元）。"
    },
    KnownLimitations = new[]
    {
        "直线至少需 2 点、圆至少需 3 点、椭圆至少需 5 个非共线有效点，点数低于理论下限或 MinPoints 时返回 DegenerateGeometry 失败。",
        "默认 PointSource=ThresholdContour 与 RobustMethod=LeastSquares 为历史流程兼容配置，高精度工业计量建议切换为 SubpixelEdges 或 InputPoints 并配合 GeoTukey / RansacGeoTukey。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(GeometricFittingImageContractProvider))]
[OperatorGenerationDependency(typeof(GeometricFittingCore))]
[OperatorGenerationDependency(typeof(GeometricFittingImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(GeometricFittingEngine))]
[OperatorGenerationDependency(typeof(GeometricFittingMath))]
[OperatorGenerationDependency(typeof(GeometricFittingLineSolver))]
[OperatorGenerationDependency(typeof(GeometricFittingCircleSolver))]
[OperatorGenerationDependency(typeof(GeometricFittingEllipseSolver))]
[OperatorGenerationDependency(typeof(DevernaySubpixelEdgeEngine))]
[OperatorParameterRule("Threshold", DisabledWhenAll = new[] { "PointSource!=ThresholdContour" }, HiddenWhenAll = new[] { "PointSource!=ThresholdContour" }, IgnoredWhenAll = new[] { "PointSource!=ThresholdContour" }, ReasonCode = "GEOFIT_THRESHOLD_ONLY_IN_CONTOUR_MODE")]
[OperatorParameterRule("MinArea", DisabledWhenAll = new[] { "PointSource!=ThresholdContour" }, HiddenWhenAll = new[] { "PointSource!=ThresholdContour" }, IgnoredWhenAll = new[] { "PointSource!=ThresholdContour" }, ReasonCode = "GEOFIT_MINAREA_ONLY_IN_CONTOUR_MODE")]
[OperatorParameterRule("EdgeSigma", DisabledWhenAll = new[] { "PointSource!=SubpixelEdges" }, HiddenWhenAll = new[] { "PointSource!=SubpixelEdges" }, IgnoredWhenAll = new[] { "PointSource!=SubpixelEdges" }, ReasonCode = "GEOFIT_EDGE_SIGMA_ONLY_IN_SUBPIXEL_MODE")]
[OperatorParameterRule("EdgeLowThreshold", DisabledWhenAll = new[] { "PointSource!=SubpixelEdges" }, HiddenWhenAll = new[] { "PointSource!=SubpixelEdges" }, IgnoredWhenAll = new[] { "PointSource!=SubpixelEdges" }, ReasonCode = "GEOFIT_EDGE_LOW_ONLY_IN_SUBPIXEL_MODE")]
[OperatorParameterRule("EdgeHighThreshold", DisabledWhenAll = new[] { "PointSource!=SubpixelEdges" }, HiddenWhenAll = new[] { "PointSource!=SubpixelEdges" }, IgnoredWhenAll = new[] { "PointSource!=SubpixelEdges" }, ReasonCode = "GEOFIT_EDGE_HIGH_ONLY_IN_SUBPIXEL_MODE")]
[OperatorParameterRule("ContourSelection", DisabledWhenAll = new[] { "PointSource==InputPoints" }, HiddenWhenAll = new[] { "PointSource==InputPoints" }, IgnoredWhenAll = new[] { "PointSource==InputPoints" }, ReasonCode = "GEOFIT_CONTOUR_SELECTION_NOT_USED_FOR_INPUT_POINTS")]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "用于提取二值轮廓或 Devernay 亚像素边缘链、以及绘制拟合几何叠加层的输入图像。")]
[InputPort("Points", "输入点集", PortDataType.PointList, IsRequired = false, Description = "可选上游亚像素点集输入（PointSource=InputPoints 时直接拟合该点集并在输入图像上绘制结果）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了拟合几何图元（直线/圆/椭圆）及内点/离群点权重着色的可视化图像。")]
[OutputPort("FitResult", "拟合结果", PortDataType.Any, Description = "结构化拟合结果字典（Dictionary<string, object>，含 Geometry 几何参数字典、InlierCount/InlierRatio、ResidualMean/ResidualRmse/ResidualMax、UncertaintyPx 与 Confidence）。")]
[OperatorParam("FitType", "Fit Type", "enum", DefaultValue = "Circle", Options = new[] { "Line|直线", "Circle|圆", "Ellipse|椭圆" }, Description = "待拟合的目标二维几何图元类型：直线（至少 2 点）、圆（至少 3 点）或椭圆（至少 5 点）。")]
[OperatorParam("PointSource", "Point Source", "enum", DefaultValue = "ThresholdContour", Options = new[] { "ThresholdContour|Threshold Contour (兼容二值轮廓)", "SubpixelEdges|Subpixel Edges (1x Devernay亚像素边缘)", "InputPoints|Input Points (上游点集直通)" }, Description = "ThresholdContour 保持默认 4x 二值轮廓兼容路径；SubpixelEdges 采用 1x 原分辨率 Devernay 连续高斯导数提取亚像素边缘链；InputPoints 直接拟合上游输入点集。")]
[OperatorParam("Threshold", "Binary Threshold", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "ThresholdContour 模式下的固定二值化灰度阈值（范围 0~255），用于分割提取前景轮廓。")]
[OperatorParam("MinArea", "Min Contour Area", "int", DefaultValue = 100, Min = 0, Description = "ThresholdContour 模式下允许参与拟合的候选轮廓最小像素面积（px²，设为 0 表示不限制）。")]
[OperatorParam("EdgeSigma", "Subpixel Edge Sigma", "double", DefaultValue = 1.2, Min = 0.2, Max = 10.0, Description = "SubpixelEdges 模式下 Devernay 高斯一阶导数平滑尺度。")]
[OperatorParam("EdgeLowThreshold", "Edge Low Threshold", "double", DefaultValue = 25.0, Min = 1.0, Max = 255.0, Description = "SubpixelEdges 模式下滞后阈值低门限（Sobel 等效梯度量纲）。")]
[OperatorParam("EdgeHighThreshold", "Edge High Threshold", "double", DefaultValue = 60.0, Min = 1.0, Max = 255.0, Description = "SubpixelEdges 模式下滞后阈值高门限（Sobel 等效梯度量纲）。")]
[OperatorParam("MinPoints", "Min Points", "int", DefaultValue = 5, Min = 3, Max = 10000, Description = "允许执行几何拟合的最少有效采样点数量下限（范围 3~10000），不足时返回退化几何失败。")]
[OperatorParam("ContourSelection", "Contour Selection", "enum", DefaultValue = "BestResidual", Options = new[] { "LargestContour|最大轮廓/最长边缘链", "BestResidual|拟合残差最优轮廓", "AllContours|合并全部候选轮廓" }, Description = "多候选轮廓或亚像素边缘链的筛选方式：取最长链、按目标图元拟合内点 RMSE 择优或合并全部点集。")]
[OperatorParam("RobustMethod", "Robust Method", "enum", DefaultValue = "LeastSquares", Options = new[] { "LeastSquares|L2 最小二乘", "Ransac|RANSAC 随机抽样一致", "GeoHuber|GeoHuber (几何正交Huber)", "GeoTukey|GeoTukey (几何正交Tukey)", "RansacGeoTukey|RansacGeoTukey (RANSAC+几何Tukey)" }, Description = "鲁棒几何拟合估计器；存在局部毛刺、缺口或强离群点时推荐使用 RansacGeoTukey 或 GeoTukey。")]
[OperatorParam("RansacIterations", "Ransac Iterations", "int", DefaultValue = 200, Min = 10, Max = 5000, Description = "RANSAC 或 RansacGeoTukey 模式下随机最小样本集抽样的最大迭代轮数（范围 10~5000）。")]
[OperatorParam("RansacInlierThreshold", "Ransac Inlier Threshold", "double", DefaultValue = 2.0, Min = 0.1, Max = 100.0, Description = "RANSAC 判定数据点属于一致内点的最大正交几何距离阈值（px，范围 0.1~100.0）。")]
public class GeometricFittingOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.GeometricFitting;

    public GeometricFittingOperator(ILogger<GeometricFittingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!GeometricFittingCore.TryNormalizeInputPorts(inputs, out var portError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(portError));
        }

        if (!GeometricFittingCore.TryParseParameters(@operator, out var param, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (!GeometricFittingCore.IsValidCanvasDimensions(src.Width, src.Height))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Input image dimensions ({src.Width}x{src.Height}) exceed safe limit ({GeometricFittingCore.MaxCanvasDimension}px)."));
        }

        var isLegacyContourMode = param.PointSource.Equals("ThresholdContour", StringComparison.OrdinalIgnoreCase)
                                  && !param.ContourSelection.Equals("AllContours", StringComparison.OrdinalIgnoreCase)
                                  && (param.RobustMethod.Equals("LeastSquares", StringComparison.OrdinalIgnoreCase)
                                      || param.RobustMethod.Equals("Ransac", StringComparison.OrdinalIgnoreCase));

        if (isLegacyContourMode)
        {
            return Task.FromResult(ExecuteLegacyContourPath(
                src,
                param.FitType,
                param.Threshold,
                param.MinArea,
                param.MinPoints,
                param.ContourSelection,
                param.RobustMethod,
                param.RansacIterations,
                param.RansacInlierThreshold,
                cancellationToken));
        }

        return Task.FromResult(ExecuteIndustrialEnginePath(
            src,
            inputs,
            param.FitType,
            param.PointSource,
            param.Threshold,
            param.MinArea,
            param.EdgeSigma,
            param.EdgeLowThreshold,
            param.EdgeHighThreshold,
            param.MinPoints,
            param.ContourSelection,
            param.RobustMethod,
            param.RansacIterations,
            param.RansacInlierThreshold,
            cancellationToken));
    }

    private OperatorExecutionOutput ExecuteLegacyContourPath(
        Mat src,
        string fitType,
        double threshold,
        int minArea,
        int minPoints,
        string contourSelection,
        string robustMethod,
        int ransacIterations,
        double ransacInlierThreshold,
        CancellationToken cancellationToken)
    {
        var useRansac = robustMethod.Equals("Ransac", StringComparison.OrdinalIgnoreCase);
        using var luma = EnsureDepthSafeSingleChannelGray(src);
        using var gray = EnsureWorkingGray8(luma);
        var resultImage = EnsureDepthSafeBgr8Canvas(src, gray);

        if (!TryExtractContourPoints(gray, threshold, minArea, contourSelection, fitType, out var validContours, out var selectedContours, out var allPoints, out var effectiveUpscale))
        {
            resultImage.Dispose();
            return OperatorExecutionOutput.Failure("[NoFeature] No valid contour found.");
        }

        if (allPoints.Length < minPoints)
        {
            resultImage.Dispose();
            return OperatorExecutionOutput.Failure($"[DegenerateGeometry] Insufficient points. Need {minPoints}, got {allPoints.Length}.");
        }

        var fitResult = new Dictionary<string, object>
        {
            { "Success", true },
            { "FitType", fitType },
            { "PointSource", "ThresholdContour" },
            { "RequestedRobustMethod", robustMethod },
            { "AppliedRobustMethod", useRansac ? "Ransac" : "LeastSquares" },
            { "RobustMethod", useRansac ? "Ransac" : "LeastSquares" },
            { "ContourSelection", contourSelection },
            { "SourceContourCount", validContours.Count },
            { "SelectedContourCount", selectedContours.Count },
            { "PointCount", allPoints.Length },
            { "Geometry", new Dictionary<string, object>() }
        };

        switch (fitType.ToLowerInvariant())
        {
            case "line":
                FitLine(allPoints, resultImage, fitResult, useRansac, ransacIterations, ransacInlierThreshold, cancellationToken);
                break;
            case "circle":
                FitCircle(allPoints, resultImage, fitResult, useRansac, ransacIterations, ransacInlierThreshold, cancellationToken);
                break;
            case "ellipse":
                FitEllipse(allPoints, resultImage, fitResult, useRansac, ransacIterations, ransacInlierThreshold, cancellationToken);
                break;
            default:
                FitCircle(allPoints, resultImage, fitResult, useRansac, ransacIterations, ransacInlierThreshold, cancellationToken);
                break;
        }

        if (fitResult.TryGetValue("Success", out var successObj) && successObj is bool fitSucceeded && !fitSucceeded)
        {
            resultImage.Dispose();
            var message = fitResult.TryGetValue("Message", out var messageObj) ? messageObj?.ToString() : "Fit failed.";
            return OperatorExecutionOutput.Failure($"[NoFeature] {message}");
        }

        DrawSafeContours(resultImage, selectedContours, new Scalar(255, 0, 0), 1);

        var additionalData = new Dictionary<string, object>
        {
            { "FitResult", fitResult },
            { "FitType", fitType },
            { "PointSource", "ThresholdContour" },
            { "PointCount", allPoints.Length },
            { "ContourCount", validContours.Count },
            { "SelectedContourCount", selectedContours.Count }
        };

        var uncertaintyPx = ComputeModelUncertaintyPx(fitResult, allPoints.Length, effectiveUpscale);
        var confidence = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(uncertaintyPx);
        fitResult["UncertaintyPx"] = uncertaintyPx;
        fitResult["Confidence"] = confidence;
        additionalData["UncertaintyPx"] = uncertaintyPx;
        additionalData["Confidence"] = confidence;
        if (fitResult.TryGetValue("ResidualMean", out var residualMean))
        {
            additionalData["ResidualMean"] = residualMean;
        }

        if (fitResult.TryGetValue("ResidualMax", out var residualMax))
        {
            additionalData["ResidualMax"] = residualMax;
        }

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData));
    }

    private OperatorExecutionOutput ExecuteIndustrialEnginePath(
        Mat src,
        Dictionary<string, object>? inputs,
        string fitType,
        string pointSource,
        double threshold,
        int minArea,
        double edgeSigma,
        double edgeLowThreshold,
        double edgeHighThreshold,
        int minPoints,
        string contourSelection,
        string robustMethod,
        int ransacIterations,
        double ransacInlierThreshold,
        CancellationToken cancellationToken)
    {
        var estimator = GeometricFittingCore.ResolveGeoEstimator(robustMethod, out var canonicalRobustMethod);
        GeoPoint2D[] fitPoints;
        int sourceContourCount;
        int selectedContourCount;

        using var luma = EnsureDepthSafeSingleChannelGray(src);
        using var gray = EnsureWorkingGray8(luma);

        if (pointSource.Equals("InputPoints", StringComparison.OrdinalIgnoreCase))
        {
            if (!GeometricFittingCore.TryExtractInputPoints(inputs, out fitPoints, out var pointError))
            {
                return OperatorExecutionOutput.Failure($"[NoFeature] {pointError}");
            }

            sourceContourCount = 1;
            selectedContourCount = 1;
        }
        else if (pointSource.Equals("SubpixelEdges", StringComparison.OrdinalIgnoreCase))
        {
            var effectiveHigh = Math.Max(edgeLowThreshold, edgeHighThreshold);
            if (!TryExtractSubpixelEdgePoints(
                    gray,
                    edgeSigma,
                    edgeLowThreshold,
                    effectiveHigh,
                    minPoints,
                    contourSelection,
                    fitType,
                    estimator,
                    ransacIterations,
                    ransacInlierThreshold,
                    cancellationToken,
                    out fitPoints,
                    out sourceContourCount,
                    out selectedContourCount))
            {
                return OperatorExecutionOutput.Failure("[NoFeature] No valid subpixel edge contour found.");
            }
        }
        else
        {
            if (!TryExtractContourPoints(gray, threshold, minArea, contourSelection, fitType, out var validContours, out var selectedContours, out var contourPts, out _))
            {
                return OperatorExecutionOutput.Failure("[NoFeature] No valid contour found.");
            }

            fitPoints = new GeoPoint2D[contourPts.Length];
            for (var i = 0; i < contourPts.Length; i++)
            {
                fitPoints[i] = new GeoPoint2D(contourPts[i].X, contourPts[i].Y);
            }

            sourceContourCount = validContours.Count;
            selectedContourCount = selectedContours.Count;
        }

        var requiredMin = Math.Max(minPoints, GeometricFittingCore.GetTheoreticalMinPoints(fitType));
        if (fitPoints.Length < requiredMin)
        {
            return OperatorExecutionOutput.Failure($"[DegenerateGeometry] Insufficient points. Need {requiredMin}, got {fitPoints.Length}.");
        }

        var resultImage = EnsureDepthSafeBgr8Canvas(src, gray);
        var fitResult = new Dictionary<string, object>
        {
            { "Success", true },
            { "FitType", fitType },
            { "PointSource", pointSource },
            { "RequestedRobustMethod", robustMethod },
            { "AppliedRobustMethod", canonicalRobustMethod },
            { "RobustMethod", canonicalRobustMethod },
            { "ContourSelection", contourSelection },
            { "SourceContourCount", sourceContourCount },
            { "SelectedContourCount", selectedContourCount },
            { "PointCount", fitPoints.Length },
            { "Geometry", new Dictionary<string, object>() }
        };

        double uncertaintyPx;
        switch (fitType.ToLowerInvariant())
        {
            case "line":
            {
                var lineFit = GeometricFittingEngine.FitLine(
                    fitPoints,
                    estimator,
                    ransacIterations,
                    ransacInlierThreshold,
                    cancellationToken: cancellationToken);
                if (!lineFit.Success)
                {
                    resultImage.Dispose();
                    return OperatorExecutionOutput.Failure($"[NoFeature] {lineFit.FailureReason}");
                }

                DrawPointCloudWithWeights(resultImage, fitPoints, lineFit.Weights);
                DrawSafeLineSegment(resultImage, lineFit.SegmentStartX, lineFit.SegmentStartY, lineFit.SegmentEndX, lineFit.SegmentEndY, new Scalar(0, 255, 0), 2);

                var geometry = GetGeometry(fitResult);
                geometry["Type"] = "Line";
                var segmentData = new LineData(
                    (float)lineFit.SegmentStartX,
                    (float)lineFit.SegmentStartY,
                    (float)lineFit.SegmentEndX,
                    (float)lineFit.SegmentEndY);
                geometry["Segment"] = segmentData;
                geometry["Line"] = new Dictionary<string, object>
                {
                    { "Vx", lineFit.Vx },
                    { "Vy", lineFit.Vy },
                    { "X0", lineFit.X0 },
                    { "Y0", lineFit.Y0 },
                    { "Angle", lineFit.AngleDegrees },
                    { "StartX", lineFit.SegmentStartX },
                    { "StartY", lineFit.SegmentStartY },
                    { "EndX", lineFit.SegmentEndX },
                    { "EndY", lineFit.SegmentEndY },
                    { "Length", lineFit.SegmentLength }
                };

                PopulateEngineDiagnostics(
                    fitResult,
                    lineFit.InlierCount,
                    lineFit.InlierRatio,
                    lineFit.InlierResidualMean,
                    lineFit.InlierResidualRmse,
                    lineFit.InlierResidualMax,
                    lineFit.AllResidualMean,
                    lineFit.AllResidualMax,
                    lineFit.RobustScale,
                    lineFit.Iterations,
                    lineFit.Converged);
                uncertaintyPx = lineFit.UncertaintyPx;
                break;
            }
            case "ellipse":
            {
                var ellipseFit = GeometricFittingEngine.FitEllipse(
                    fitPoints,
                    estimator,
                    ransacIterations,
                    ransacInlierThreshold,
                    cancellationToken: cancellationToken);
                if (!ellipseFit.Success)
                {
                    resultImage.Dispose();
                    return OperatorExecutionOutput.Failure($"[NoFeature] {ellipseFit.FailureReason}");
                }

                DrawPointCloudWithWeights(resultImage, fitPoints, ellipseFit.Weights);
                DrawSafeEllipse(resultImage, ellipseFit.CenterX, ellipseFit.CenterY, ellipseFit.MajorAxis, ellipseFit.MinorAxis, ellipseFit.AngleDegrees, new Scalar(0, 255, 0), 2);
                DrawSafeFilledDot(resultImage, ellipseFit.CenterX, ellipseFit.CenterY, 3, new Scalar(0, 0, 255));

                var geometry = GetGeometry(fitResult);
                geometry["Type"] = "Ellipse";
                geometry["Center"] = new Position(ellipseFit.CenterX, ellipseFit.CenterY);
                geometry["MajorAxis"] = ellipseFit.MajorAxis;
                geometry["MinorAxis"] = ellipseFit.MinorAxis;
                geometry["Angle"] = ellipseFit.AngleDegrees;

                PopulateEngineDiagnostics(
                    fitResult,
                    ellipseFit.InlierCount,
                    ellipseFit.InlierRatio,
                    ellipseFit.InlierResidualMean,
                    ellipseFit.InlierResidualRmse,
                    ellipseFit.InlierResidualMax,
                    ellipseFit.AllResidualMean,
                    ellipseFit.AllResidualMax,
                    ellipseFit.RobustScale,
                    ellipseFit.Iterations,
                    ellipseFit.Converged);
                uncertaintyPx = ellipseFit.UncertaintyPx;
                break;
            }
            case "circle":
            default:
            {
                var circleFit = GeometricFittingEngine.FitCircle(
                    fitPoints,
                    estimator,
                    ransacIterations,
                    ransacInlierThreshold,
                    cancellationToken: cancellationToken);
                if (!circleFit.Success)
                {
                    resultImage.Dispose();
                    return OperatorExecutionOutput.Failure($"[NoFeature] {circleFit.FailureReason}");
                }

                DrawPointCloudWithWeights(resultImage, fitPoints, circleFit.Weights);
                DrawSafeCircle(resultImage, circleFit.CenterX, circleFit.CenterY, circleFit.Radius, new Scalar(0, 255, 0), 2);
                DrawSafeFilledDot(resultImage, circleFit.CenterX, circleFit.CenterY, 3, new Scalar(0, 0, 255));

                var geometry = GetGeometry(fitResult);
                geometry["Type"] = "Circle";
                geometry["Center"] = new Position(circleFit.CenterX, circleFit.CenterY);
                geometry["Radius"] = circleFit.Radius;
                geometry["AngularSpanDegrees"] = circleFit.AngularSpanDegrees;
                geometry["Circle"] = new Dictionary<string, object>
                {
                    { "Center", new Position(circleFit.CenterX, circleFit.CenterY) },
                    { "Radius", circleFit.Radius },
                    { "AngularSpanDegrees", circleFit.AngularSpanDegrees }
                };

                PopulateEngineDiagnostics(
                    fitResult,
                    circleFit.InlierCount,
                    circleFit.InlierRatio,
                    circleFit.InlierResidualMean,
                    circleFit.InlierResidualRmse,
                    circleFit.InlierResidualMax,
                    circleFit.AllResidualMean,
                    circleFit.AllResidualMax,
                    circleFit.RobustScale,
                    circleFit.Iterations,
                    circleFit.Converged);
                uncertaintyPx = circleFit.UncertaintyPx;
                break;
            }
        }

        var confidence = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(uncertaintyPx);
        fitResult["UncertaintyPx"] = uncertaintyPx;
        fitResult["Confidence"] = confidence;

        var additionalData = new Dictionary<string, object>
        {
            { "FitResult", fitResult },
            { "FitType", fitType },
            { "PointSource", pointSource },
            { "PointCount", fitPoints.Length },
            { "ContourCount", sourceContourCount },
            { "SelectedContourCount", selectedContourCount },
            { "UncertaintyPx", uncertaintyPx },
            { "Confidence", confidence },
            { "ResidualMean", fitResult["ResidualMean"] },
            { "ResidualMax", fitResult["ResidualMax"] },
            { "InlierCount", fitResult["InlierCount"] },
            { "InlierRatio", fitResult["InlierRatio"] }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData));
    }

    private static void PopulateEngineDiagnostics(
        Dictionary<string, object> fitResult,
        int inlierCount,
        double inlierRatio,
        double inlierMean,
        double inlierRmse,
        double inlierMax,
        double allMean,
        double allMax,
        double robustScale,
        int iterations,
        bool converged)
    {
        fitResult["InlierCount"] = inlierCount;
        fitResult["InlierRatio"] = inlierRatio;
        fitResult["InlierResidualMean"] = inlierMean;
        fitResult["InlierResidualRmse"] = inlierRmse;
        fitResult["InlierResidualMax"] = inlierMax;
        fitResult["AllPointResidualMean"] = allMean;
        fitResult["AllPointResidualMax"] = allMax;
        fitResult["ResidualMean"] = inlierMean;
        fitResult["ResidualRmse"] = inlierRmse;
        fitResult["ResidualMax"] = inlierMax;
        fitResult["RobustScale"] = robustScale;
        fitResult["Iterations"] = iterations;
        fitResult["Converged"] = converged;
    }

    private static void DrawPointCloudWithWeights(Mat image, GeoPoint2D[] points, IReadOnlyList<double> weights)
    {
        for (var i = 0; i < points.Length; i++)
        {
            var px = (int)Math.Round(points[i].X);
            var py = (int)Math.Round(points[i].Y);
            if ((uint)px >= (uint)image.Width || (uint)py >= (uint)image.Height)
            {
                continue;
            }

            var isInlier = i >= weights.Count || weights[i] >= 0.10;
            var color = isInlier ? new Scalar(255, 128, 0) : new Scalar(0, 140, 255);
            DrawSafeFilledDot(image, px, py, 1, color);
        }
    }

    private static Mat EnsureDepthSafeSingleChannelGray(Mat src)
    {
        var depth = src.Depth();
        var channels = src.Channels();
        if (channels == 1 || (depth != MatType.CV_16S && depth != MatType.CV_64F))
        {
            return OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        }

        var targetType = depth == MatType.CV_64F ? MatType.CV_64FC1 : MatType.CV_32FC1;
        Mat[]? ch = null;
        try
        {
            Cv2.Split(src, out ch);
            using var b = new Mat();
            using var g = new Mat();
            using var r = new Mat();
            ch[0].ConvertTo(b, targetType, 0.114);
            ch[1].ConvertTo(g, targetType, 0.587);
            ch[2].ConvertTo(r, targetType, 0.299);
            var luma = new Mat();
            Cv2.Add(b, g, luma);
            Cv2.Add(luma, r, luma);
            return luma;
        }
        finally
        {
            if (ch is not null)
            {
                for (var i = 0; i < ch.Length; i++)
                {
                    ch[i]?.Dispose();
                }
            }
        }
    }

    private static Mat EnsureWorkingGray8(Mat luma)
    {
        if (luma.Depth() == MatType.CV_8U && luma.Channels() == 1)
        {
            return luma.Clone();
        }

        Cv2.MinMaxLoc(luma, out double minVal, out double maxVal);
        var gray8 = new Mat();
        if (!double.IsFinite(minVal) || !double.IsFinite(maxVal) || maxVal <= minVal)
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, 0.0, 0.0);
            return gray8;
        }

        var range = maxVal - minVal;
        var scale = 255.0 / range;
        if (double.IsFinite(range) && double.IsNormal(scale) && double.IsFinite(-minVal * scale))
        {
            luma.ConvertTo(gray8, MatType.CV_8UC1, scale, -minVal * scale);
        }
        else
        {
            using var half = new Mat();
            luma.ConvertTo(half, MatType.CV_64FC1, 0.5);
            var halfMin = minVal * 0.5;
            var halfRange = (maxVal * 0.5) - halfMin;
            var halfScale = halfRange > 0.0 ? 255.0 / halfRange : 0.0;
            if (double.IsNormal(halfScale) && double.IsFinite(-halfMin * halfScale))
            {
                half.ConvertTo(gray8, MatType.CV_8UC1, halfScale, -halfMin * halfScale);
            }
            else
            {
                Cv2.Compare(luma, new Scalar(minVal), gray8, CmpType.GT);
            }
        }

        return gray8;
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src, Mat gray8)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            return OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas(src);
        }

        return OperatorImageDepthHelper.EnsureBgrColor(gray8);
    }

    private static void DrawSafeFilledDot(Mat canvas, double cx, double cy, int radius, Scalar color)
    {
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || canvas.Empty())
        {
            return;
        }

        var r = Math.Max(0, radius);
        var ix = (int)Math.Round(cx);
        var iy = (int)Math.Round(cy);
        if (ix + r < 0 || ix - r >= canvas.Width || iy + r < 0 || iy - r >= canvas.Height)
        {
            return;
        }

        if (canvas.Width <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            canvas.Height <= GeometricFittingCore.SafeOpenCvCoordLimit)
        {
            Cv2.Circle(canvas, new Point(ix, iy), r, color, -1);
            return;
        }

        var pad = r + 2;
        var x0 = Math.Clamp(ix - pad, 0, canvas.Width - 1);
        var y0 = Math.Clamp(iy - pad, 0, canvas.Height - 1);
        var x1 = Math.Clamp(ix + pad, x0, canvas.Width - 1);
        var y1 = Math.Clamp(iy + pad, y0, canvas.Height - 1);
        var w = x1 - x0 + 1;
        var h = y1 - y0 + 1;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        using var roi = new Mat(canvas, new Rect(x0, y0, w, h));
        Cv2.Circle(roi, new Point(ix - x0, iy - y0), r, color, -1);
    }

    private static void DrawSafeLineSegment(Mat canvas, double x1, double y1, double x2, double y2, Scalar color, int thickness = 2)
    {
        if (!double.IsFinite(x1) || !double.IsFinite(y1) || !double.IsFinite(x2) || !double.IsFinite(y2) || canvas.Empty())
        {
            return;
        }

        var segments = GeometricFittingCore.BisectLineSegment(x1, y1, x2, y2);
        var pad = Math.Max(2, thickness + 2);
        foreach (var seg in segments)
        {
            var minX = Math.Min(seg.X1, seg.X2);
            var maxX = Math.Max(seg.X1, seg.X2);
            var minY = Math.Min(seg.Y1, seg.Y2);
            var maxY = Math.Max(seg.Y1, seg.Y2);

            if (maxX + pad < 0 || minX - pad >= canvas.Width || maxY + pad < 0 || minY - pad >= canvas.Height)
            {
                continue;
            }

            if (canvas.Width <= GeometricFittingCore.SafeOpenCvCoordLimit &&
                canvas.Height <= GeometricFittingCore.SafeOpenCvCoordLimit &&
                Math.Abs(seg.X1) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
                Math.Abs(seg.Y1) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
                Math.Abs(seg.X2) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
                Math.Abs(seg.Y2) <= GeometricFittingCore.SafeOpenCvCoordLimit)
            {
                Cv2.Line(
                    canvas,
                    new Point((int)Math.Round(seg.X1), (int)Math.Round(seg.Y1)),
                    new Point((int)Math.Round(seg.X2), (int)Math.Round(seg.Y2)),
                    color,
                    thickness);
                continue;
            }

            var roiX0 = Math.Clamp((int)Math.Floor(minX) - pad, 0, canvas.Width - 1);
            var roiY0 = Math.Clamp((int)Math.Floor(minY) - pad, 0, canvas.Height - 1);
            var roiX1 = Math.Clamp((int)Math.Ceiling(maxX) + pad, roiX0, canvas.Width - 1);
            var roiY1 = Math.Clamp((int)Math.Ceiling(maxY) + pad, roiY0, canvas.Height - 1);
            var roiW = roiX1 - roiX0 + 1;
            var roiH = roiY1 - roiY0 + 1;
            if (roiW <= 0 || roiH <= 0)
            {
                continue;
            }

            using var roi = new Mat(canvas, new Rect(roiX0, roiY0, roiW, roiH));
            var p1 = new Point(
                Math.Clamp((int)Math.Round(seg.X1 - roiX0), -4096, roiW + 4096),
                Math.Clamp((int)Math.Round(seg.Y1 - roiY0), -4096, roiH + 4096));
            var p2 = new Point(
                Math.Clamp((int)Math.Round(seg.X2 - roiX0), -4096, roiW + 4096),
                Math.Clamp((int)Math.Round(seg.Y2 - roiY0), -4096, roiH + 4096));
            Cv2.Line(roi, p1, p2, color, thickness);
        }
    }

    private static void DrawSafeCircle(Mat canvas, double cx, double cy, double radius, Scalar color, int thickness = 2)
    {
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(radius) || radius <= 0.0 || canvas.Empty())
        {
            return;
        }

        if (canvas.Width <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            canvas.Height <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            Math.Abs(cx) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            Math.Abs(cy) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            radius <= GeometricFittingCore.SafeOpenCvCoordLimit)
        {
            Cv2.Circle(
                canvas,
                new Point((int)Math.Round(cx), (int)Math.Round(cy)),
                Math.Max(1, (int)Math.Round(radius)),
                color,
                thickness);
            return;
        }

        var segments = GeometricFittingCore.SampleCircleArcSegments(cx, cy, radius);
        foreach (var seg in segments)
        {
            DrawSafeLineSegment(canvas, seg.X1, seg.Y1, seg.X2, seg.Y2, color, thickness);
        }
    }

    private static void DrawSafeEllipse(Mat canvas, double cx, double cy, double majorAxis, double minorAxis, double angleDeg, Scalar color, int thickness = 2)
    {
        if (!double.IsFinite(cx) || !double.IsFinite(cy) ||
            !double.IsFinite(majorAxis) || !double.IsFinite(minorAxis) ||
            !double.IsFinite(angleDeg) ||
            majorAxis <= 0.0 || minorAxis <= 0.0 || canvas.Empty())
        {
            return;
        }

        if (canvas.Width <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            canvas.Height <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            Math.Abs(cx) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            Math.Abs(cy) <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            majorAxis <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            minorAxis <= GeometricFittingCore.SafeOpenCvCoordLimit)
        {
            var rect = new RotatedRect(
                new Point2f((float)cx, (float)cy),
                new Size2f((float)majorAxis, (float)minorAxis),
                (float)angleDeg);
            Cv2.Ellipse(canvas, rect, color, thickness);
            return;
        }

        var segments = GeometricFittingCore.SampleEllipseSegments(cx, cy, majorAxis, minorAxis, angleDeg);
        foreach (var seg in segments)
        {
            DrawSafeLineSegment(canvas, seg.X1, seg.Y1, seg.X2, seg.Y2, color, thickness);
        }
    }

    private static void DrawSafeContours(Mat canvas, List<Point[]> contours, Scalar color, int thickness = 1)
    {
        if (canvas.Empty() || contours.Count == 0)
        {
            return;
        }

        if (canvas.Width <= GeometricFittingCore.SafeOpenCvCoordLimit &&
            canvas.Height <= GeometricFittingCore.SafeOpenCvCoordLimit)
        {
            for (var i = 0; i < contours.Count; i++)
            {
                Cv2.DrawContours(canvas, contours, i, color, thickness);
            }

            return;
        }

        foreach (var contour in contours)
        {
            if (contour.Length < 2)
            {
                continue;
            }

            for (var i = 0; i < contour.Length; i++)
            {
                var p1 = contour[i];
                var p2 = contour[(i + 1) % contour.Length];
                DrawSafeLineSegment(canvas, p1.X, p1.Y, p2.X, p2.Y, color, thickness);
            }
        }
    }

    private static bool TryExtractSubpixelEdgePoints(
        Mat gray,
        double sigma,
        double lowThreshold,
        double highThreshold,
        int minPoints,
        string contourSelection,
        string fitType,
        GeoRobustEstimator estimator,
        int ransacIterations,
        double ransacInlierThreshold,
        CancellationToken cancellationToken,
        out GeoPoint2D[] selectedPoints,
        out int sourceContourCount,
        out int selectedContourCount)
    {
        selectedPoints = Array.Empty<GeoPoint2D>();
        sourceContourCount = 0;
        selectedContourCount = 0;

        var width = gray.Cols;
        var height = gray.Rows;
        if (width < 3 || height < 3)
        {
            return false;
        }

        var grayBuffer = ExtractGrayDoubleBuffer(gray);
        var minChainLen = Math.Max(minPoints, GeometricFittingCore.GetTheoreticalMinPoints(fitType));
        var detection = DevernaySubpixelEdgeEngine.DetectFromGrayBuffer(
            grayBuffer,
            width,
            height,
            sigma,
            lowThreshold,
            highThreshold,
            minContourLength: minChainLen,
            cancellationToken: cancellationToken);

        if (detection.Points.Count == 0)
        {
            return false;
        }

        var chains = detection.Points
            .GroupBy(p => p.ContourId)
            .Select(g => g.Select(pt => new GeoPoint2D(pt.X, pt.Y)).ToArray())
            .Where(chain => chain.Length >= minChainLen)
            .ToList();

        if (chains.Count == 0)
        {
            return false;
        }

        sourceContourCount = chains.Count;
        if (contourSelection.Equals("AllContours", StringComparison.OrdinalIgnoreCase))
        {
            selectedContourCount = chains.Count;
            selectedPoints = chains.SelectMany(c => c).ToArray();
            return selectedPoints.Length > 0;
        }

        if (contourSelection.Equals("LargestContour", StringComparison.OrdinalIgnoreCase))
        {
            selectedContourCount = 1;
            selectedPoints = chains.OrderByDescending(c => c.Length).First();
            return selectedPoints.Length > 0;
        }

        // BestResidual：按目标几何图元拟合内点 RMSE 选择最优边缘链
        GeoPoint2D[]? bestChain = null;
        var bestRmse = double.PositiveInfinity;
        var bestInliers = 0;

        foreach (var chain in chains)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryScoreChainResidual(chain, fitType, estimator, ransacIterations, ransacInlierThreshold, cancellationToken, out var rmse, out var inliers))
            {
                continue;
            }

            if (rmse < bestRmse - 1e-9 || (Math.Abs(rmse - bestRmse) <= 1e-9 && inliers > bestInliers))
            {
                bestRmse = rmse;
                bestInliers = inliers;
                bestChain = chain;
            }
        }

        selectedContourCount = 1;
        selectedPoints = bestChain ?? chains.OrderByDescending(c => c.Length).First();
        return selectedPoints.Length > 0;
    }

    private static bool TryScoreChainResidual(
        GeoPoint2D[] chain,
        string fitType,
        GeoRobustEstimator estimator,
        int ransacIterations,
        double ransacInlierThreshold,
        CancellationToken cancellationToken,
        out double rmse,
        out int inliers)
    {
        rmse = double.PositiveInfinity;
        inliers = 0;
        switch (fitType.ToLowerInvariant())
        {
            case "line":
            {
                var fit = GeometricFittingEngine.FitLine(chain, estimator, ransacIterations, ransacInlierThreshold, cancellationToken: cancellationToken);
                if (!fit.Success) return false;
                rmse = fit.InlierResidualRmse;
                inliers = fit.InlierCount;
                return true;
            }
            case "ellipse":
            {
                var fit = GeometricFittingEngine.FitEllipse(chain, estimator, ransacIterations, ransacInlierThreshold, cancellationToken: cancellationToken);
                if (!fit.Success) return false;
                rmse = fit.InlierResidualRmse;
                inliers = fit.InlierCount;
                return true;
            }
            default:
            {
                var fit = GeometricFittingEngine.FitCircle(chain, estimator, ransacIterations, ransacInlierThreshold, cancellationToken: cancellationToken);
                if (!fit.Success) return false;
                rmse = fit.InlierResidualRmse;
                inliers = fit.InlierCount;
                return true;
            }
        }
    }

    private static double[] ExtractGrayDoubleBuffer(Mat gray)
    {
        var width = gray.Cols;
        var height = gray.Rows;
        var buffer = new double[width * height];

        if (gray.Type() == MatType.CV_8UC1)
        {
            if (gray.IsContinuous())
            {
                var raw = new byte[width * height];
                Marshal.Copy(gray.Data, raw, 0, raw.Length);
                for (var i = 0; i < raw.Length; i++)
                {
                    buffer[i] = raw[i];
                }
            }
            else
            {
                var row = new byte[width];
                for (var y = 0; y < height; y++)
                {
                    Marshal.Copy(gray.Ptr(y), row, 0, width);
                    var rowOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        buffer[rowOffset + x] = row[x];
                    }
                }
            }

            return buffer;
        }

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                buffer[rowOffset + x] = gray.Depth() switch
                {
                    MatType.CV_16U => gray.At<ushort>(y, x),
                    MatType.CV_16S => gray.At<short>(y, x),
                    MatType.CV_32F => gray.At<float>(y, x),
                    MatType.CV_64F => gray.At<double>(y, x),
                    _ => gray.At<byte>(y, x)
                };
            }
        }

        return buffer;
    }

    // =========================================================================
    // Legacy ThresholdContour Path (100% Bitwise Backward Compatible)
    // =========================================================================

    private void FitLine(
        Point2f[] points,
        Mat resultImage,
        Dictionary<string, object> fitResult,
        bool useRansac,
        int ransacIterations,
        double inlierThreshold,
        CancellationToken cancellationToken)
    {
        var fitPoints = points;
        LineModel? ransacModel = null;
        LineResidualStats? ransacResidualStats = null;
        if (useRansac &&
            TryEstimateLineModelRansac(points, ransacIterations, inlierThreshold, cancellationToken, out var bestLineModel, out var lineInliers, out var lineResidualStats) &&
            lineInliers.Length >= 2)
        {
            fitPoints = lineInliers;
            ransacModel = bestLineModel;
            ransacResidualStats = lineResidualStats;
            fitResult["InlierCount"] = lineInliers.Length;
            fitResult["InlierRatio"] = (double)lineInliers.Length / points.Length;
            fitResult["RansacMeanResidual"] = lineResidualStats.MeanResidual;
            fitResult["RansacMaxResidual"] = lineResidualStats.MaxResidual;
        }

        var lineParams = Cv2.FitLine(fitPoints, DistanceTypes.L2, 0, 0.01, 0.01);
        var vx = lineParams.Vx;
        var vy = lineParams.Vy;
        var x0 = lineParams.X1;
        var y0 = lineParams.Y1;

        double px1;
        double py1;
        double px2;
        double py2;
        if (Math.Abs(vx) < 1e-6)
        {
            px1 = x0;
            py1 = 0;
            px2 = x0;
            py2 = resultImage.Height - 1;
        }
        else
        {
            px1 = 0;
            py1 = y0 - ((x0 * vy) / vx);
            px2 = resultImage.Width - 1;
            py2 = y0 + (((px2 - x0) * vy) / vx);
        }

        DrawSafeLineSegment(resultImage, px1, py1, px2, py2, new Scalar(0, 255, 0), 2);

        var angle = Math.Atan2(vy, vx) * 180 / Math.PI;
        var geometry = GetGeometry(fitResult);
        geometry["Type"] = "Line";
        geometry["Line"] = new Dictionary<string, object>
        {
            { "Vx", vx },
            { "Vy", vy },
            { "X0", x0 },
            { "Y0", y0 },
            { "Angle", angle }
        };

        var refinedModel = CreateLineModelFromFit(vx, vy, x0, y0);
        var allPointResiduals = CalculateLineResidualStats(points, refinedModel);
        fitResult["ResidualMean"] = allPointResiduals.MeanResidual;
        fitResult["ResidualMax"] = allPointResiduals.MaxResidual;

        if (ransacModel.HasValue && ransacResidualStats.HasValue)
        {
            fitResult["RansacModel"] = new Dictionary<string, object>
            {
                { "A", ransacModel.Value.A },
                { "B", ransacModel.Value.B },
                { "C", ransacModel.Value.C },
                { "MeanResidual", ransacResidualStats.Value.MeanResidual },
                { "MaxResidual", ransacResidualStats.Value.MaxResidual }
            };
        }
    }

    private void FitCircle(
        Point2f[] points,
        Mat resultImage,
        Dictionary<string, object> fitResult,
        bool useRansac,
        int ransacIterations,
        double inlierThreshold,
        CancellationToken cancellationToken)
    {
        var fitPoints = points;
        CircleModel? ransacModel = null;
        CircleResidualStats? ransacResidualStats = null;
        if (useRansac &&
            TryEstimateCircleModelRansac(points, ransacIterations, inlierThreshold, cancellationToken, out var bestCircleModel, out var circleInliers, out var circleResidualStats) &&
            circleInliers.Length >= 3)
        {
            fitPoints = circleInliers;
            ransacModel = bestCircleModel;
            ransacResidualStats = circleResidualStats;
            fitResult["InlierCount"] = circleInliers.Length;
            fitResult["InlierRatio"] = (double)circleInliers.Length / points.Length;
            fitResult["RansacMeanResidual"] = circleResidualStats.MeanResidual;
            fitResult["RansacMaxResidual"] = circleResidualStats.MaxResidual;
        }

        var (cx, cy, r) = FitCircleLeastSquares(fitPoints);
        if (r > 0)
        {
            DrawSafeCircle(resultImage, cx, cy, r, new Scalar(0, 255, 0), 2);
            DrawSafeFilledDot(resultImage, cx, cy, 3, new Scalar(0, 0, 255));

            var geometry = GetGeometry(fitResult);
            geometry["Type"] = "Circle";
            geometry["Center"] = new Position(cx, cy);
            geometry["Radius"] = r;
            geometry["Circle"] = new Dictionary<string, object>
            {
                { "Center", new Position(cx, cy) },
                { "Radius", r }
            };

            var allPointResiduals = CalculateCircleResidualStats(points, new CircleModel(cx, cy, r));
            fitResult["ResidualMean"] = allPointResiduals.MeanResidual;
            fitResult["ResidualMax"] = allPointResiduals.MaxResidual;

            if (ransacModel.HasValue && ransacResidualStats.HasValue)
            {
                fitResult["RansacModel"] = new Dictionary<string, object>
                {
                    { "Center", new Position(ransacModel.Value.CenterX, ransacModel.Value.CenterY) },
                    { "Radius", ransacModel.Value.Radius },
                    { "MeanResidual", ransacResidualStats.Value.MeanResidual },
                    { "MaxResidual", ransacResidualStats.Value.MaxResidual }
                };
            }
        }
        else
        {
            fitResult["Success"] = false;
            fitResult["Message"] = "Circle fit failed.";
        }
    }

    private static void FitEllipse(
        Point2f[] points,
        Mat resultImage,
        Dictionary<string, object> fitResult,
        bool useRansac,
        int ransacIterations,
        double inlierThreshold,
        CancellationToken cancellationToken)
    {
        if (points.Length < 5)
        {
            fitResult["Success"] = false;
            fitResult["Message"] = "Ellipse fit needs at least 5 points.";
            return;
        }

        var fitPoints = points;
        RotatedRect? ransacModel = null;
        EllipseResidualStats? ransacResidualStats = null;
        if (useRansac &&
            TryEstimateEllipseModelRansac(points, ransacIterations, inlierThreshold, cancellationToken, out var bestEllipseModel, out var ellipseInliers, out var ellipseResidualStats) &&
            ellipseInliers.Length >= 5)
        {
            fitPoints = ellipseInliers;
            ransacModel = bestEllipseModel;
            ransacResidualStats = ellipseResidualStats;
            fitResult["InlierCount"] = ellipseInliers.Length;
            fitResult["InlierRatio"] = (double)ellipseInliers.Length / points.Length;
            fitResult["RansacMeanResidual"] = ellipseResidualStats.MeanResidual;
            fitResult["RansacMaxResidual"] = ellipseResidualStats.MaxResidual;
        }

        try
        {
            var rotatedRect = Cv2.FitEllipse(fitPoints);
            var (majorAxis, minorAxis, majorAngle) = NormalizeOpenCvEllipseGeometry(rotatedRect);
            DrawSafeEllipse(resultImage, rotatedRect.Center.X, rotatedRect.Center.Y, majorAxis, minorAxis, majorAngle, new Scalar(0, 255, 0), 2);
            DrawSafeFilledDot(resultImage, rotatedRect.Center.X, rotatedRect.Center.Y, 3, new Scalar(0, 0, 255));

            var geometry = GetGeometry(fitResult);
            geometry["Type"] = "Ellipse";
            geometry["Center"] = new Position(rotatedRect.Center.X, rotatedRect.Center.Y);
            geometry["MajorAxis"] = majorAxis;
            geometry["MinorAxis"] = minorAxis;
            geometry["Angle"] = majorAngle;

            var allPointResiduals = CalculateEllipseResidualStats(points, rotatedRect);
            fitResult["ResidualMean"] = allPointResiduals.MeanResidual;
            fitResult["ResidualMax"] = allPointResiduals.MaxResidual;

            if (ransacModel.HasValue && ransacResidualStats.HasValue)
            {
                var (ransacMajor, ransacMinor, ransacAngle) = NormalizeOpenCvEllipseGeometry(ransacModel.Value);
                fitResult["RansacModel"] = new Dictionary<string, object>
                {
                    { "Center", new Position(ransacModel.Value.Center.X, ransacModel.Value.Center.Y) },
                    { "MajorAxis", ransacMajor },
                    { "MinorAxis", ransacMinor },
                    { "Angle", ransacAngle },
                    { "MeanResidual", ransacResidualStats.Value.MeanResidual },
                    { "MaxResidual", ransacResidualStats.Value.MaxResidual }
                };
            }
        }
        catch
        {
            fitResult["Success"] = false;
            fitResult["Message"] = "Ellipse fit failed.";
        }
    }

    private static List<Point[]> SelectContours(List<Point[]> validContours, string contourSelection, string fitType)
    {
        return contourSelection.ToLowerInvariant() switch
        {
            "allcontours" => validContours.ToList(),
            "bestresidual" => validContours
                .OrderBy(contour => EstimateContourResidual(contour, fitType))
                .Take(1)
                .ToList(),
            _ => validContours
                .OrderByDescending(contour => Cv2.ContourArea(contour))
                .Take(1)
                .ToList()
        };
    }

    private static double EstimateContourResidual(Point[] contour, string fitType)
    {
        var points = contour.Select(point => new Point2f(point.X, point.Y)).ToArray();
        if (points.Length < 2)
        {
            return double.PositiveInfinity;
        }

        try
        {
            switch (fitType.ToLowerInvariant())
            {
                case "line":
                    var line = Cv2.FitLine(points, DistanceTypes.L2, 0, 0.01, 0.01);
                    return CalculateLineResidualStats(points, CreateLineModelFromFit(line.Vx, line.Vy, line.X1, line.Y1)).MeanResidual;
                case "ellipse":
                    if (points.Length < 5)
                    {
                        return double.PositiveInfinity;
                    }

                    return CalculateEllipseResidualStats(points, Cv2.FitEllipse(points)).MeanResidual;
                case "circle":
                default:
                    var (cx, cy, r) = FitCircleLeastSquares(points);
                    if (r <= 0)
                    {
                        return double.PositiveInfinity;
                    }

                    return CalculateCircleResidualStats(points, new CircleModel(cx, cy, r)).MeanResidual;
            }
        }
        catch
        {
            return double.PositiveInfinity;
        }
    }

    private static Dictionary<string, object> GetGeometry(Dictionary<string, object> fitResult)
    {
        if (fitResult.TryGetValue("Geometry", out var geometry) && geometry is Dictionary<string, object> typed)
        {
            return typed;
        }

        var created = new Dictionary<string, object>();
        fitResult["Geometry"] = created;
        return created;
    }

    private static bool TryExtractContourPoints(
        Mat gray,
        double threshold,
        int minArea,
        string contourSelection,
        string fitType,
        out List<Point[]> validContours,
        out List<Point[]> selectedContours,
        out Point2f[] allPoints,
        out int effectiveUpscale)
    {
        validContours = new List<Point[]>();
        selectedContours = new List<Point[]>();
        allPoints = Array.Empty<Point2f>();
        effectiveUpscale = GeometricFittingCore.ComputeEffectiveContourUpscale(gray.Width, gray.Height);

        using var upsampled = new Mat();
        if (effectiveUpscale > 1)
        {
            Cv2.Resize(
                gray,
                upsampled,
                new Size(gray.Width * effectiveUpscale, gray.Height * effectiveUpscale),
                0,
                0,
                InterpolationFlags.Cubic);
        }
        else
        {
            gray.CopyTo(upsampled);
        }

        using var binary = new Mat();
        Cv2.Threshold(upsampled, binary, threshold, 255, ThresholdTypes.Binary);
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);

        var scaledMinArea = Math.Max(1.0, (double)minArea * effectiveUpscale * effectiveUpscale);
        validContours = contours.Where(contour => Cv2.ContourArea(contour) >= scaledMinArea).ToList();
        if (validContours.Count == 0)
        {
            return false;
        }

        var upscale = effectiveUpscale;
        var scaleF = (float)upscale;
        var scaleD = (double)upscale;
        selectedContours = SelectContours(validContours, contourSelection, fitType);
        allPoints = selectedContours
            .SelectMany(contour => contour)
            .Select(point => upscale > 1
                ? new Point2f(((point.X + 0.5f) / scaleF) - 0.5f, ((point.Y + 0.5f) / scaleF) - 0.5f)
                : new Point2f(point.X, point.Y))
            .ToArray();
        selectedContours = selectedContours
            .Select(contour => contour
                .Select(point => upscale > 1
                    ? new Point(
                        (int)Math.Round(((point.X + 0.5) / scaleD) - 0.5),
                        (int)Math.Round(((point.Y + 0.5) / scaleD) - 0.5))
                    : new Point(point.X, point.Y))
                .ToArray())
            .ToList();
        validContours = validContours
            .Select(contour => contour
                .Select(point => upscale > 1
                    ? new Point(
                        (int)Math.Round(((point.X + 0.5) / scaleD) - 0.5),
                        (int)Math.Round(((point.Y + 0.5) / scaleD) - 0.5))
                    : new Point(point.X, point.Y))
                .ToArray())
            .ToList();

        return allPoints.Length > 0;
    }

    private static (double MajorAxis, double MinorAxis, double AngleDegrees) NormalizeOpenCvEllipseGeometry(RotatedRect rect)
    {
        double width = rect.Size.Width;
        double height = rect.Size.Height;
        double angle = rect.Angle;
        if (height > width)
        {
            (width, height) = (height, width);
            angle += 90.0;
        }

        angle %= 180.0;
        if (angle < 0.0)
        {
            angle += 180.0;
        }

        return (width, height, angle);
    }

    private static double ComputeModelUncertaintyPx(Dictionary<string, object> fitResult, int pointCount, int effectiveUpscale)
    {
        var quantizationFloor = 0.5 / Math.Max(1, effectiveUpscale);
        if (!fitResult.TryGetValue("ResidualMean", out var residualObj) ||
            !GeometricFittingCore.TryParseStrictDouble(residualObj, out var residualMean))
        {
            return quantizationFloor;
        }

        return Math.Max(quantizationFloor, residualMean / Math.Sqrt(Math.Max(pointCount, 1)));
    }

    private static bool TryEstimateLineModelRansac(
        Point2f[] points,
        int iterations,
        double threshold,
        CancellationToken cancellationToken,
        out LineModel bestModel,
        out Point2f[] inliers,
        out LineResidualStats residualStats)
    {
        bestModel = default;
        inliers = Array.Empty<Point2f>();
        residualStats = default;
        if (points.Length < 2)
        {
            return false;
        }

        var random = new Random((points.Length * 397) + iterations);
        var bestInlierIndices = Array.Empty<int>();
        var bestMeanResidual = double.MaxValue;
        var bestMaxResidual = double.MaxValue;

        for (var i = 0; i < iterations; i++)
        {
            if ((i & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var idx1 = random.Next(points.Length);
            var idx2 = random.Next(points.Length);
            if (idx1 == idx2)
            {
                continue;
            }

            if (!TryCreateLineModel(points[idx1], points[idx2], out var model))
            {
                continue;
            }

            CollectLineInliers(points, model, threshold, out var current, out var currentStats);

            if (current.Count > bestInlierIndices.Length
                || (current.Count == bestInlierIndices.Length && current.Count > 0 && currentStats.MeanResidual < bestMeanResidual)
                || (current.Count == bestInlierIndices.Length && current.Count > 0 && Math.Abs(currentStats.MeanResidual - bestMeanResidual) < 1e-9 && currentStats.MaxResidual < bestMaxResidual))
            {
                bestInlierIndices = current.ToArray();
                bestModel = model;
                bestMeanResidual = currentStats.MeanResidual;
                bestMaxResidual = currentStats.MaxResidual;
            }
        }

        if (bestInlierIndices.Length < 2)
        {
            return false;
        }

        var provisionalInliers = bestInlierIndices.Select(index => points[index]).ToArray();
        var refinedLine = Cv2.FitLine(provisionalInliers, DistanceTypes.L2, 0, 0.01, 0.01);
        bestModel = CreateLineModelFromFit(refinedLine.Vx, refinedLine.Vy, refinedLine.X1, refinedLine.Y1);

        CollectLineInliers(points, bestModel, threshold, out var refinedIndices, out var refinedStats);
        if (refinedIndices.Count >= 2)
        {
            inliers = refinedIndices.Select(index => points[index]).ToArray();
            residualStats = refinedStats;
            return true;
        }

        inliers = provisionalInliers;
        residualStats = CalculateLineResidualStats(inliers, bestModel);
        return true;
    }

    private static void CollectLineInliers(
        Point2f[] points,
        LineModel model,
        double threshold,
        out List<int> indices,
        out LineResidualStats residualStats)
    {
        indices = new List<int>();
        var residuals = new List<double>();
        for (var p = 0; p < points.Length; p++)
        {
            var residual = DistancePointToLine(points[p], model);
            if (residual <= threshold)
            {
                indices.Add(p);
                residuals.Add(residual);
            }
        }

        residualStats = residuals.Count == 0
            ? default
            : new LineResidualStats(residuals.Average(), residuals.Max());
    }

    private static LineResidualStats CalculateLineResidualStats(Point2f[] points, LineModel model)
    {
        if (points.Length == 0)
        {
            return default;
        }

        var residuals = points.Select(point => DistancePointToLine(point, model)).ToArray();
        return new LineResidualStats(residuals.Average(), residuals.Max());
    }

    private static bool TryEstimateCircleModelRansac(
        Point2f[] points,
        int iterations,
        double threshold,
        CancellationToken cancellationToken,
        out CircleModel bestModel,
        out Point2f[] inliers,
        out CircleResidualStats residualStats)
    {
        bestModel = default;
        inliers = Array.Empty<Point2f>();
        residualStats = default;
        if (points.Length < 3)
        {
            return false;
        }

        var random = new Random((points.Length * 733) + iterations);
        var bestInlierIndices = Array.Empty<int>();
        var bestMeanResidual = double.MaxValue;
        var bestMaxResidual = double.MaxValue;

        for (var i = 0; i < iterations; i++)
        {
            if ((i & 0x3F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!TryPickDistinctIndices(random, points.Length, out var i1, out var i2, out var i3))
            {
                continue;
            }

            if (!TryCreateCircleModel(points[i1], points[i2], points[i3], out var model))
            {
                continue;
            }

            CollectCircleInliers(points, model, threshold, out var current, out var currentStats);

            if (current.Count > bestInlierIndices.Length
                || (current.Count == bestInlierIndices.Length && current.Count > 0 && currentStats.MeanResidual < bestMeanResidual)
                || (current.Count == bestInlierIndices.Length && current.Count > 0 && Math.Abs(currentStats.MeanResidual - bestMeanResidual) < 1e-9 && currentStats.MaxResidual < bestMaxResidual))
            {
                bestInlierIndices = current.ToArray();
                bestModel = model;
                bestMeanResidual = currentStats.MeanResidual;
                bestMaxResidual = currentStats.MaxResidual;
            }
        }

        if (bestInlierIndices.Length < 3)
        {
            return false;
        }

        var provisionalInliers = bestInlierIndices.Select(index => points[index]).ToArray();
        var (refinedCx, refinedCy, refinedR) = FitCircleLeastSquares(provisionalInliers);
        if (refinedR > 0)
        {
            bestModel = new CircleModel(refinedCx, refinedCy, refinedR);
        }

        CollectCircleInliers(points, bestModel, threshold, out var refinedIndices, out var refinedStats);
        if (refinedIndices.Count >= 3)
        {
            inliers = refinedIndices.Select(index => points[index]).ToArray();
            residualStats = refinedStats;
            return true;
        }

        inliers = provisionalInliers;
        residualStats = CalculateCircleResidualStats(inliers, bestModel);
        return true;
    }

    private static void CollectCircleInliers(
        Point2f[] points,
        CircleModel model,
        double threshold,
        out List<int> indices,
        out CircleResidualStats residualStats)
    {
        indices = new List<int>();
        var residuals = new List<double>();
        for (var p = 0; p < points.Length; p++)
        {
            var residual = Math.Abs(DistancePointToCircle(points[p], model));
            if (residual <= threshold)
            {
                indices.Add(p);
                residuals.Add(residual);
            }
        }

        residualStats = residuals.Count == 0
            ? default
            : new CircleResidualStats(residuals.Average(), residuals.Max());
    }

    private static CircleResidualStats CalculateCircleResidualStats(Point2f[] points, CircleModel model)
    {
        if (points.Length == 0)
        {
            return default;
        }

        var residuals = points.Select(point => Math.Abs(DistancePointToCircle(point, model))).ToArray();
        return new CircleResidualStats(residuals.Average(), residuals.Max());
    }

    private static double DistancePointToCircle(Point2f point, CircleModel circle)
    {
        var distanceToCenter = Math.Sqrt(Math.Pow(point.X - circle.CenterX, 2) + Math.Pow(point.Y - circle.CenterY, 2));
        return distanceToCenter - circle.Radius;
    }

    private static bool TryPickDistinctIndices(Random random, int upperExclusive, out int i1, out int i2, out int i3)
    {
        i1 = random.Next(upperExclusive);
        i2 = random.Next(upperExclusive);
        i3 = random.Next(upperExclusive);
        return i1 != i2 && i1 != i3 && i2 != i3;
    }

    private static bool TryPickDistinctIndices5(Random random, int upperExclusive, out int[] indices)
    {
        indices = new int[5];
        for (var i = 0; i < 5; i++)
        {
            indices[i] = random.Next(upperExclusive);
            for (var j = 0; j < i; j++)
            {
                if (indices[i] == indices[j])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool TryEstimateEllipseModelRansac(
        Point2f[] points,
        int iterations,
        double threshold,
        CancellationToken cancellationToken,
        out RotatedRect bestModel,
        out Point2f[] inliers,
        out EllipseResidualStats residualStats)
    {
        bestModel = default;
        inliers = Array.Empty<Point2f>();
        residualStats = default;
        if (points.Length < 5)
        {
            return false;
        }

        var random = new Random((points.Length * 991) + iterations);
        var bestInlierIndices = Array.Empty<int>();
        var bestMeanResidual = double.MaxValue;
        var bestMaxResidual = double.MaxValue;

        for (var i = 0; i < iterations; i++)
        {
            if ((i & 0x1F) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!TryPickDistinctIndices5(random, points.Length, out var idx5))
            {
                continue;
            }

            var samplePts = new[]
            {
                points[idx5[0]], points[idx5[1]], points[idx5[2]], points[idx5[3]], points[idx5[4]]
            };

            RotatedRect model;
            try
            {
                model = Cv2.FitEllipse(samplePts);
                if (model.Size.Width <= 0 || model.Size.Height <= 0)
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            CollectEllipseInliers(points, model, threshold, out var current, out var currentStats);

            if (current.Count > bestInlierIndices.Length
                || (current.Count == bestInlierIndices.Length && current.Count > 0 && currentStats.MeanResidual < bestMeanResidual)
                || (current.Count == bestInlierIndices.Length && current.Count > 0 && Math.Abs(currentStats.MeanResidual - bestMeanResidual) < 1e-9 && currentStats.MaxResidual < bestMaxResidual))
            {
                bestInlierIndices = current.ToArray();
                bestModel = model;
                bestMeanResidual = currentStats.MeanResidual;
                bestMaxResidual = currentStats.MaxResidual;
            }
        }

        if (bestInlierIndices.Length < 5)
        {
            return false;
        }

        var provisionalInliers = bestInlierIndices.Select(index => points[index]).ToArray();

        try
        {
            bestModel = Cv2.FitEllipse(provisionalInliers);
        }
        catch
        {
            return false;
        }

        CollectEllipseInliers(points, bestModel, threshold, out var refinedIndices, out var refinedStats);
        if (refinedIndices.Count >= 5)
        {
            inliers = refinedIndices.Select(index => points[index]).ToArray();
            residualStats = refinedStats;
            return true;
        }

        inliers = provisionalInliers;
        residualStats = CalculateEllipseResidualStats(inliers, bestModel);
        return true;
    }

    private static void CollectEllipseInliers(
        Point2f[] points,
        RotatedRect model,
        double threshold,
        out List<int> indices,
        out EllipseResidualStats residualStats)
    {
        indices = new List<int>();
        var residuals = new List<double>();
        for (var p = 0; p < points.Length; p++)
        {
            var residual = Math.Abs(ApproximateGeometricDistancePointToEllipse(points[p], model));
            if (residual <= threshold)
            {
                indices.Add(p);
                residuals.Add(residual);
            }
        }

        residualStats = residuals.Count == 0
            ? default
            : new EllipseResidualStats(residuals.Average(), residuals.Max());
    }

    private static EllipseResidualStats CalculateEllipseResidualStats(Point2f[] points, RotatedRect model)
    {
        if (points.Length == 0)
        {
            return default;
        }

        var residuals = points.Select(point => Math.Abs(ApproximateGeometricDistancePointToEllipse(point, model))).ToArray();
        return new EllipseResidualStats(residuals.Average(), residuals.Max());
    }

    private static double ApproximateGeometricDistancePointToEllipse(Point2f point, RotatedRect ellipse)
    {
        var a = ellipse.Size.Width / 2.0;
        var b = ellipse.Size.Height / 2.0;
        if (a < 1e-6 || b < 1e-6)
        {
            return double.MaxValue;
        }

        var angleRad = ellipse.Angle * Math.PI / 180.0;
        var cosA = Math.Cos(angleRad);
        var sinA = Math.Sin(angleRad);

        var dx = point.X - ellipse.Center.X;
        var dy = point.Y - ellipse.Center.Y;

        var localX = (dx * cosA) + (dy * sinA);
        var localY = (-dx * sinA) + (dy * cosA);

        var a2 = a * a;
        var b2 = b * b;

        var normalizedX = localX / a;
        var normalizedY = localY / b;
        var f = (normalizedX * normalizedX) + (normalizedY * normalizedY) - 1.0;

        var gradX = (2.0 * localX) / a2;
        var gradY = (2.0 * localY) / b2;
        var gradNorm = Math.Sqrt((gradX * gradX) + (gradY * gradY));
        if (gradNorm > 1e-9)
        {
            return Math.Abs(f) / gradNorm;
        }

        return Math.Min(a, b);
    }

    private static bool TryCreateLineModel(Point2f p1, Point2f p2, out LineModel model)
    {
        model = default;
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var norm = Math.Sqrt((dx * dx) + (dy * dy));
        if (norm < 1e-6)
        {
            return false;
        }

        var a = dy / norm;
        var b = -dx / norm;
        var c = ((dx * p1.Y) - (dy * p1.X)) / norm;
        model = new LineModel(a, b, c);
        return true;
    }

    private static LineModel CreateLineModelFromFit(double vx, double vy, double x0, double y0)
    {
        var norm = Math.Sqrt((vx * vx) + (vy * vy));
        if (norm < 1e-9)
        {
            return default;
        }

        var a = vy / norm;
        var b = -vx / norm;
        var c = -((a * x0) + (b * y0));
        return new LineModel(a, b, c);
    }

    private static double DistancePointToLine(Point2f point, LineModel line)
    {
        return Math.Abs((line.A * point.X) + (line.B * point.Y) + line.C);
    }

    private static bool TryCreateCircleModel(Point2f p1, Point2f p2, Point2f p3, out CircleModel model)
    {
        model = default;
        double u2 = p2.X - p1.X;
        double v2 = p2.Y - p1.Y;
        double u3 = p3.X - p1.X;
        double v3 = p3.Y - p1.Y;

        var denom = 2.0 * ((u2 * v3) - (v2 * u3));
        if (Math.Abs(denom) < 1e-6)
        {
            return false;
        }

        var s2 = (u2 * u2) + (v2 * v2);
        var s3 = (u3 * u3) + (v3 * v3);
        var dx = ((s2 * v3) - (s3 * v2)) / denom;
        var dy = ((u2 * s3) - (u3 * s2)) / denom;
        var cx = p1.X + dx;
        var cy = p1.Y + dy;
        var r = Math.Sqrt((dx * dx) + (dy * dy));
        if (double.IsNaN(r) || r <= 0)
        {
            return false;
        }

        model = new CircleModel(cx, cy, r);
        return true;
    }

    private static (double cx, double cy, double r) FitCircleLeastSquares(Point2f[] points)
    {
        var n = points.Length;
        if (n < 3)
        {
            return (0, 0, 0);
        }

        var meanX = points.Average(point => point.X);
        var meanY = points.Average(point => point.Y);
        var scale = points
            .Select(point => Math.Sqrt(Math.Pow(point.X - meanX, 2) + Math.Pow(point.Y - meanY, 2)))
            .DefaultIfEmpty(0.0)
            .Average();
        if (scale < 1e-9)
        {
            return (0, 0, 0);
        }

        double sumX = 0;
        double sumY = 0;
        double sumX2 = 0;
        double sumY2 = 0;
        double sumXY = 0;
        double sumX3 = 0;
        double sumY3 = 0;
        double sumX2Y = 0;
        double sumXY2 = 0;

        for (var i = 0; i < n; i++)
        {
            var x = (points[i].X - meanX) / scale;
            var y = (points[i].Y - meanY) / scale;
            sumX += x;
            sumY += y;
            sumX2 += x * x;
            sumY2 += y * y;
            sumXY += x * y;
            sumX3 += x * x * x;
            sumY3 += y * y * y;
            sumX2Y += x * x * y;
            sumXY2 += x * y * y;
        }

        var a = (n * sumX2) - (sumX * sumX);
        var b = (n * sumXY) - (sumX * sumY);
        var c = (n * sumY2) - (sumY * sumY);
        var d = 0.5 * ((n * sumX3) + (n * sumXY2) - (sumX * sumX2) - (sumX * sumY2));
        var e = 0.5 * ((n * sumX2Y) + (n * sumY3) - (sumY * sumX2) - (sumY * sumY2));

        var det = (a * c) - (b * b);
        if (Math.Abs(det) < 1e-10)
        {
            return (0, 0, 0);
        }

        var normalizedCx = ((d * c) - (b * e)) / det;
        var normalizedCy = ((a * e) - (b * d)) / det;
        var normalizedR = Math.Sqrt((sumX2 / n) - ((2 * normalizedCx * sumX) / n) + (normalizedCx * normalizedCx)
                                    + (sumY2 / n) - ((2 * normalizedCy * sumY) / n) + (normalizedCy * normalizedCy));

        var cx = (normalizedCx * scale) + meanX;
        var cy = (normalizedCy * scale) + meanY;
        var r = normalizedR * scale;
        return (cx, cy, r);
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        GeometricFittingCore.ValidateParameters(@operator);

    private readonly record struct LineModel(double A, double B, double C);

    private readonly record struct LineResidualStats(double MeanResidual, double MaxResidual);

    private readonly record struct CircleResidualStats(double MeanResidual, double MaxResidual);

    private readonly record struct EllipseResidualStats(double MeanResidual, double MaxResidual);

    private readonly record struct CircleModel(double CenterX, double CenterY, double Radius);
}
