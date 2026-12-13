// GeometricFittingOperator.cs
// 几何拟合算子
// 对输入图像轮廓、Devernay 亚像素梯度边缘或上游点集执行直线、圆或椭圆鲁棒几何拟合
// 作者：蘅芜君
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
    Version = "1.2.0"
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
    private const int ContourUpscale = 4;

    public override OperatorType OperatorType => OperatorType.GeometricFitting;

    public GeometricFittingOperator(ILogger<GeometricFittingOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var fitType = GetStringParam(@operator, "FitType", "Circle");
        var pointSource = GetStringParam(@operator, "PointSource", "ThresholdContour");
        var threshold = GetDoubleParam(@operator, "Threshold", 127.0, min: 0, max: 255);
        var minArea = GetIntParam(@operator, "MinArea", 100, min: 0);
        var edgeSigma = GetDoubleParam(@operator, "EdgeSigma", 1.2, min: 0.2, max: 10.0);
        var edgeLowThreshold = GetDoubleParam(@operator, "EdgeLowThreshold", 25.0, min: 1.0, max: 255.0);
        var edgeHighThreshold = GetDoubleParam(@operator, "EdgeHighThreshold", 60.0, min: 1.0, max: 255.0);
        var minPoints = GetIntParam(@operator, "MinPoints", 5, min: 3, max: 10000);
        var contourSelection = GetStringParam(@operator, "ContourSelection", "BestResidual");
        var robustMethod = GetStringParam(@operator, "RobustMethod", "LeastSquares");
        var ransacIterations = GetIntParam(@operator, "RansacIterations", 200, min: 10, max: 5000);
        var ransacInlierThreshold = GetDoubleParam(@operator, "RansacInlierThreshold", 2.0, min: 0.1, max: 100.0);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var isLegacyContourMode = pointSource.Equals("ThresholdContour", StringComparison.OrdinalIgnoreCase)
                                  && !contourSelection.Equals("AllContours", StringComparison.OrdinalIgnoreCase)
                                  && (robustMethod.Equals("LeastSquares", StringComparison.OrdinalIgnoreCase)
                                      || robustMethod.Equals("Ransac", StringComparison.OrdinalIgnoreCase));

        if (isLegacyContourMode)
        {
            return Task.FromResult(ExecuteLegacyContourPath(
                src,
                fitType,
                threshold,
                minArea,
                minPoints,
                contourSelection,
                robustMethod,
                ransacIterations,
                ransacInlierThreshold,
                cancellationToken));
        }

        return Task.FromResult(ExecuteIndustrialEnginePath(
            src,
            inputs,
            fitType,
            pointSource,
            threshold,
            minArea,
            edgeSigma,
            edgeLowThreshold,
            edgeHighThreshold,
            minPoints,
            contourSelection,
            robustMethod,
            ransacIterations,
            ransacInlierThreshold,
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
        var resultImage = src.Clone();

        using var gray = ConvertToGray(src);
        if (!TryExtractContourPoints(gray, threshold, minArea, contourSelection, fitType, out var validContours, out var selectedContours, out var allPoints))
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

        for (var i = 0; i < selectedContours.Count; i++)
        {
            Cv2.DrawContours(resultImage, selectedContours, i, new Scalar(255, 0, 0), 1);
        }

        var additionalData = new Dictionary<string, object>
        {
            { "FitResult", fitResult },
            { "FitType", fitType },
            { "PointSource", "ThresholdContour" },
            { "PointCount", allPoints.Length },
            { "ContourCount", validContours.Count },
            { "SelectedContourCount", selectedContours.Count }
        };

        var uncertaintyPx = ComputeModelUncertaintyPx(fitResult, allPoints.Length);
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
        var estimator = ResolveGeoEstimator(robustMethod, out var canonicalRobustMethod);
        GeoPoint2D[] fitPoints;
        int sourceContourCount;
        int selectedContourCount;

        if (pointSource.Equals("InputPoints", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryExtractInputPoints(inputs, out fitPoints, out var pointError))
            {
                return OperatorExecutionOutput.Failure($"[NoFeature] {pointError}");
            }

            sourceContourCount = 1;
            selectedContourCount = 1;
        }
        else if (pointSource.Equals("SubpixelEdges", StringComparison.OrdinalIgnoreCase))
        {
            using var gray = ConvertToGray(src);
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
            using var gray = ConvertToGray(src);
            if (!TryExtractContourPoints(gray, threshold, minArea, contourSelection, fitType, out var validContours, out var selectedContours, out var contourPts))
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

        var requiredMin = Math.Max(minPoints, GetTheoreticalMinPoints(fitType));
        if (fitPoints.Length < requiredMin)
        {
            return OperatorExecutionOutput.Failure($"[DegenerateGeometry] Insufficient points. Need {requiredMin}, got {fitPoints.Length}.");
        }

        var resultImage = src.Clone();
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
                var pStart = new Point((int)Math.Round(lineFit.SegmentStartX), (int)Math.Round(lineFit.SegmentStartY));
                var pEnd = new Point((int)Math.Round(lineFit.SegmentEndX), (int)Math.Round(lineFit.SegmentEndY));
                Cv2.Line(resultImage, pStart, pEnd, new Scalar(0, 255, 0), 2);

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
                var rect = new RotatedRect(
                    new Point2f((float)ellipseFit.CenterX, (float)ellipseFit.CenterY),
                    new Size2f((float)ellipseFit.MajorAxis, (float)ellipseFit.MinorAxis),
                    (float)ellipseFit.AngleDegrees);
                Cv2.Ellipse(resultImage, rect, new Scalar(0, 255, 0), 2);
                Cv2.Circle(resultImage, new Point((int)Math.Round(ellipseFit.CenterX), (int)Math.Round(ellipseFit.CenterY)), 3, new Scalar(0, 0, 255), -1);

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
                var centerPt = new Point((int)Math.Round(circleFit.CenterX), (int)Math.Round(circleFit.CenterY));
                Cv2.Circle(resultImage, centerPt, Math.Max(1, (int)Math.Round(circleFit.Radius)), new Scalar(0, 255, 0), 2);
                Cv2.Circle(resultImage, centerPt, 3, new Scalar(0, 0, 255), -1);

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
            Cv2.Circle(image, new Point(px, py), 1, color, -1);
        }
    }

    private static Mat ConvertToGray(Mat src)
    {
        var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else if (src.Channels() == 4)
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGRA2GRAY);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        return gray;
    }

    private static GeoRobustEstimator ResolveGeoEstimator(string robustMethod, out string canonicalName)
    {
        switch (robustMethod.Trim().ToLowerInvariant())
        {
            case "geohuber":
                canonicalName = "GeoHuber";
                return GeoRobustEstimator.Huber;
            case "geotukey":
                canonicalName = "GeoTukey";
                return GeoRobustEstimator.Tukey;
            case "ransacgeotukey":
                canonicalName = "RansacGeoTukey";
                return GeoRobustEstimator.RansacTukey;
            case "ransac":
                canonicalName = "Ransac";
                return GeoRobustEstimator.Ransac;
            default:
                canonicalName = "LeastSquares";
                return GeoRobustEstimator.L2;
        }
    }

    private static int GetTheoreticalMinPoints(string fitType) =>
        fitType.Trim().ToLowerInvariant() switch
        {
            "line" => 2,
            "ellipse" => 5,
            _ => 3
        };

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
        var minChainLen = Math.Max(minPoints, GetTheoreticalMinPoints(fitType));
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

    private static bool TryExtractInputPoints(
        Dictionary<string, object>? inputs,
        out GeoPoint2D[] points,
        out string error)
    {
        points = Array.Empty<GeoPoint2D>();
        error = string.Empty;

        if (inputs == null || !inputs.TryGetValue("Points", out var raw) || raw == null)
        {
            error = "PointSource=InputPoints requires a non-empty Points input.";
            return false;
        }

        if (raw is string || raw is not IEnumerable enumerable)
        {
            error = "Points input must be an enumerable point collection.";
            return false;
        }

        var list = new List<GeoPoint2D>();
        foreach (var item in enumerable)
        {
            if (item == null)
            {
                continue;
            }

            if (TryConvertPointItem(item, out var pt) && double.IsFinite(pt.X) && double.IsFinite(pt.Y))
            {
                list.Add(pt);
            }
        }

        if (list.Count == 0)
        {
            error = "No valid finite 2D coordinates found in Points input.";
            return false;
        }

        points = list.ToArray();
        return true;
    }

    private static bool TryConvertPointItem(object item, out GeoPoint2D point)
    {
        switch (item)
        {
            case GeoPoint2D gp:
                point = gp;
                return true;
            case Position pos:
                point = new GeoPoint2D(pos.X, pos.Y);
                return true;
            case Point2d p2d:
                point = new GeoPoint2D(p2d.X, p2d.Y);
                return true;
            case Point2f p2f:
                point = new GeoPoint2D(p2f.X, p2f.Y);
                return true;
            case Point p:
                point = new GeoPoint2D(p.X, p.Y);
                return true;
            case DevernayEdgePoint dep:
                point = new GeoPoint2D(dep.X, dep.Y);
                return true;
            case ArcCaliperPoint acp:
                point = new GeoPoint2D(acp.X, acp.Y);
                return true;
            case IDictionary<string, object> dict:
                if (TryGetCoordinateFromDict(dict, "X", out var dx) && TryGetCoordinateFromDict(dict, "Y", out var dy))
                {
                    point = new GeoPoint2D(dx, dy);
                    return true;
                }

                break;
            case IDictionary legacyDict:
            {
                double? lx = null;
                double? ly = null;
                foreach (DictionaryEntry entry in legacyDict)
                {
                    var key = entry.Key?.ToString();
                    if (string.Equals(key, "X", StringComparison.OrdinalIgnoreCase) && TryToDouble(entry.Value, out var vx))
                    {
                        lx = vx;
                    }
                    else if (string.Equals(key, "Y", StringComparison.OrdinalIgnoreCase) && TryToDouble(entry.Value, out var vy))
                    {
                        ly = vy;
                    }
                }

                if (lx.HasValue && ly.HasValue)
                {
                    point = new GeoPoint2D(lx.Value, ly.Value);
                    return true;
                }

                break;
            }
        }

        var type = item.GetType();
        var xProp = type.GetProperty("X");
        var yProp = type.GetProperty("Y");
        if (xProp != null && yProp != null &&
            TryToDouble(xProp.GetValue(item), out var rx) &&
            TryToDouble(yProp.GetValue(item), out var ry))
        {
            point = new GeoPoint2D(rx, ry);
            return true;
        }

        point = default;
        return false;
    }

    private static bool TryGetCoordinateFromDict(IDictionary<string, object> dict, string key, out double value)
    {
        if (dict.TryGetValue(key, out var raw) && TryToDouble(raw, out value))
        {
            return true;
        }

        foreach (var kvp in dict)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase) && TryToDouble(kvp.Value, out value))
            {
                return true;
            }
        }

        value = double.NaN;
        return false;
    }

    private static bool TryToDouble(object? raw, out double value)
    {
        switch (raw)
        {
            case double d:
                value = d;
                return true;
            case float f:
                value = f;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            default:
                return double.TryParse(raw?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
        }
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

        Point p1;
        Point p2;
        if (Math.Abs(vx) < 1e-6)
        {
            var x = (int)Math.Round(x0);
            p1 = new Point(x, 0);
            p2 = new Point(x, resultImage.Height - 1);
        }
        else
        {
            var leftY = (int)Math.Round(y0 - ((x0 * vy) / vx));
            var rightY = (int)Math.Round(y0 + (((resultImage.Width - x0) * vy) / vx));
            p1 = new Point(0, leftY);
            p2 = new Point(resultImage.Width - 1, rightY);
        }

        Cv2.Line(resultImage, p1, p2, new Scalar(0, 255, 0), 2);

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
            var center = new Point((int)Math.Round(cx), (int)Math.Round(cy));
            Cv2.Circle(resultImage, center, (int)Math.Round(r), new Scalar(0, 255, 0), 2);
            Cv2.Circle(resultImage, center, 3, new Scalar(0, 0, 255), -1);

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
            Cv2.Ellipse(resultImage, rotatedRect, new Scalar(0, 255, 0), 2);
            Cv2.Circle(resultImage, (Point)rotatedRect.Center, 3, new Scalar(0, 0, 255), -1);

            var geometry = GetGeometry(fitResult);
            geometry["Type"] = "Ellipse";
            geometry["Center"] = new Position(rotatedRect.Center.X, rotatedRect.Center.Y);
            geometry["MajorAxis"] = rotatedRect.Size.Width;
            geometry["MinorAxis"] = rotatedRect.Size.Height;
            geometry["Angle"] = rotatedRect.Angle;

            var allPointResiduals = CalculateEllipseResidualStats(points, rotatedRect);
            fitResult["ResidualMean"] = allPointResiduals.MeanResidual;
            fitResult["ResidualMax"] = allPointResiduals.MaxResidual;

            if (ransacModel.HasValue && ransacResidualStats.HasValue)
            {
                fitResult["RansacModel"] = new Dictionary<string, object>
                {
                    { "Center", new Position(ransacModel.Value.Center.X, ransacModel.Value.Center.Y) },
                    { "MajorAxis", ransacModel.Value.Size.Width },
                    { "MinorAxis", ransacModel.Value.Size.Height },
                    { "Angle", ransacModel.Value.Angle },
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
        out Point2f[] allPoints)
    {
        validContours = new List<Point[]>();
        selectedContours = new List<Point[]>();
        allPoints = Array.Empty<Point2f>();

        using var upsampled = new Mat();
        Cv2.Resize(
            gray,
            upsampled,
            new Size(gray.Width * ContourUpscale, gray.Height * ContourUpscale),
            0,
            0,
            InterpolationFlags.Cubic);

        using var binary = new Mat();
        Cv2.Threshold(upsampled, binary, threshold, 255, ThresholdTypes.Binary);
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);

        var scaledMinArea = Math.Max(1, minArea * ContourUpscale * ContourUpscale);
        validContours = contours.Where(contour => Cv2.ContourArea(contour) >= scaledMinArea).ToList();
        if (validContours.Count == 0)
        {
            return false;
        }

        selectedContours = SelectContours(validContours, contourSelection, fitType);
        allPoints = selectedContours
            .SelectMany(contour => contour)
            .Select(point => new Point2f(point.X / (float)ContourUpscale, point.Y / (float)ContourUpscale))
            .ToArray();
        selectedContours = selectedContours
            .Select(contour => contour
                .Select(point => new Point(
                    (int)Math.Round(point.X / (double)ContourUpscale),
                    (int)Math.Round(point.Y / (double)ContourUpscale)))
                .ToArray())
            .ToList();
        validContours = validContours
            .Select(contour => contour
                .Select(point => new Point(
                    (int)Math.Round(point.X / (double)ContourUpscale),
                    (int)Math.Round(point.Y / (double)ContourUpscale)))
                .ToArray())
            .ToList();

        return allPoints.Length > 0;
    }

    private static double ComputeModelUncertaintyPx(Dictionary<string, object> fitResult, int pointCount)
    {
        var quantizationFloor = 0.5 / ContourUpscale;
        if (!fitResult.TryGetValue("ResidualMean", out var residualObj) ||
            !double.TryParse(residualObj?.ToString(), out var residualMean) ||
            !double.IsFinite(residualMean))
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

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var pointSource = GetStringParam(@operator, "PointSource", "ThresholdContour");
        var validPointSources = new[] { "ThresholdContour", "SubpixelEdges", "InputPoints" };
        if (!validPointSources.Contains(pointSource, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"PointSource must be one of: {string.Join(", ", validPointSources)}");
        }

        if (pointSource.Equals("ThresholdContour", StringComparison.OrdinalIgnoreCase))
        {
            var threshold = GetDoubleParam(@operator, "Threshold", 127.0);
            if (!double.IsFinite(threshold) || threshold < 0 || threshold > 255)
            {
                return ValidationResult.Invalid("Threshold must be between 0 and 255.");
            }

            var minArea = GetIntParam(@operator, "MinArea", 100);
            if (minArea < 0)
            {
                return ValidationResult.Invalid("MinArea must be non-negative.");
            }
        }
        else if (pointSource.Equals("SubpixelEdges", StringComparison.OrdinalIgnoreCase))
        {
            var edgeSigma = GetDoubleParam(@operator, "EdgeSigma", 1.2);
            if (!double.IsFinite(edgeSigma) || edgeSigma < 0.2 || edgeSigma > 10.0)
            {
                return ValidationResult.Invalid("EdgeSigma must be between 0.2 and 10.0.");
            }

            var edgeLow = GetDoubleParam(@operator, "EdgeLowThreshold", 25.0);
            var edgeHigh = GetDoubleParam(@operator, "EdgeHighThreshold", 60.0);
            if (!double.IsFinite(edgeLow) || edgeLow < 1.0 || edgeLow > 255.0)
            {
                return ValidationResult.Invalid("EdgeLowThreshold must be between 1.0 and 255.0.");
            }

            if (!double.IsFinite(edgeHigh) || edgeHigh < 1.0 || edgeHigh > 255.0)
            {
                return ValidationResult.Invalid("EdgeHighThreshold must be between 1.0 and 255.0.");
            }

            if (edgeLow > edgeHigh)
            {
                return ValidationResult.Invalid("EdgeLowThreshold cannot exceed EdgeHighThreshold.");
            }
        }

        var minPoints = GetIntParam(@operator, "MinPoints", 5);
        if (minPoints < 3)
        {
            return ValidationResult.Invalid("MinPoints must be at least 3.");
        }

        var fitType = GetStringParam(@operator, "FitType", "Circle");
        var validTypes = new[] { "Line", "Circle", "Ellipse" };
        if (!validTypes.Contains(fitType, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"FitType must be one of: {string.Join(", ", validTypes)}");
        }

        var contourSelection = GetStringParam(@operator, "ContourSelection", "BestResidual");
        var validSelections = new[] { "LargestContour", "BestResidual", "AllContours" };
        if (!validSelections.Contains(contourSelection, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ContourSelection must be LargestContour, BestResidual, or AllContours.");
        }

        var robustMethod = GetStringParam(@operator, "RobustMethod", "LeastSquares");
        var validRobustMethods = new[] { "LeastSquares", "Ransac", "GeoHuber", "GeoTukey", "RansacGeoTukey" };
        if (!validRobustMethods.Contains(robustMethod, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"RobustMethod must be one of: {string.Join(", ", validRobustMethods)}");
        }

        var iterations = GetIntParam(@operator, "RansacIterations", 200);
        if (iterations < 10 || iterations > 5000)
        {
            return ValidationResult.Invalid("RansacIterations must be between 10 and 5000.");
        }

        var inlierThreshold = GetDoubleParam(@operator, "RansacInlierThreshold", 2.0);
        if (!double.IsFinite(inlierThreshold) || inlierThreshold <= 0 || inlierThreshold > 100.0)
        {
            return ValidationResult.Invalid("RansacInlierThreshold must be in (0, 100].");
        }

        return ValidationResult.Valid();
    }

    private readonly record struct LineModel(double A, double B, double C);

    private readonly record struct LineResidualStats(double MeanResidual, double MaxResidual);

    private readonly record struct CircleResidualStats(double MeanResidual, double MaxResidual);

    private readonly record struct EllipseResidualStats(double MeanResidual, double MaxResidual);

    private readonly record struct CircleModel(double CenterX, double CenterY, double Radius);
}
