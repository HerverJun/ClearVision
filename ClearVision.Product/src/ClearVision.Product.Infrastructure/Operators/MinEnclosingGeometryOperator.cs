// MinEnclosingGeometryOperator.cs
// 最小外接几何体与圆弧拟合算子
// 对标 Halcon: smallest_circle / smallest_rectangle2 / fit_circle_contour_xld (圆弧)

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 最小外接几何体与圆弧拟合算子
/// 对标 Halcon smallest_circle / smallest_rectangle2 / fit_circle_contour_xld
/// </summary>
[OperatorMeta(
    DisplayName = "最小外接几何体",
    Description = "计算最小包围几何（圆、矩形、三角形），并支持基于 RANSAC 的鲁棒圆弧拟合。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "enclosing-geometry",
    Keywords = new[] { "MinEnclosing", "SmallestCircle", "MinAreaRect", "ArcFit", "RANSAC", "Geometry" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "轮廓驱动的最小外接几何体求解与 RANSAC/MSAC 鲁棒圆弧拟合",
    CoreApi = "MinEnclosingGeometryCore, Cv2.Threshold -> Cv2.FindContours(External) -> Cv2.MinEnclosingCircle / MinAreaRect / MinEnclosingTriangle / ConvexHull / FitEllipse",
    ImplementationStrategy = "对输入图像执行固定灰度阈值分割并提取外部轮廓（External），按面积过滤与轮廓选择策略汇集点集后，分派执行 Welzl 最小外接圆、旋转卡壳最小面积矩形/O'Rourke 最小外接三角形、凸包、基于确定性种子与循环最大角间隙补角的 RANSAC/MSAC 圆弧拟合、MSAC + Taubin 代数初值与阻尼 Levenberg-Marquardt 正交几何精化鲁棒圆拟合或非共线校验后的 Fitzgibbon 直接椭圆拟合，并可选计算纯托管矩阵条件数评估数值稳定性。",
    TimeComplexity = "包围几何与凸包为 O(W*H + P log P)；RANSAC/MSAC 鲁棒拟合为 O(W*H + I*P)（P 为选中轮廓点数，I 为迭代次数）",
    TypicalLatency = "暂无独立 Golden 基准数据；已由几何算子单测套件覆盖验证（常规图像约 1~8 ms）",
    SpaceComplexity = "O(W*H + P)（二值掩膜、可视化结果图像及选中轮廓点集缓冲）",
    SuitableUseCases = new[]
    {
        "二值分割后零件的最小外接圆包络半径、最小面积旋转矩形长宽/姿态角、最小外接三角形或凸包凸度测量。",
        "轮廓点存在局部毛刺或遮挡离群点时，执行圆心角跨度受限的 RANSAC 圆弧拟合或 MSAC 鲁棒圆拟合。"
    },
    UnsuitableUseCases = new[]
    {
        "低对比度或光照不均导致全局固定阈值无法完整分离目标外轮廓的场景。",
        "要求先进行连续高斯导数亚像素边缘提取与正交几何 IRLS 精化的高精度计量（建议改用几何拟合或圆测量 CaliperFitV2）。"
    },
    KnownLimitations = new[]
    {
        "轮廓提取基于固定 Binary 二值阈值且仅检索最外层轮廓（RetrievalModes.External），内部嵌套孔洞不参与计算。",
        "RANSAC 圆弧与 MSAC 鲁棒圆拟合的精度与稳定性受 RansacIterations 及 RansacInlierThreshold 参数设置直接影响。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(MinEnclosingGeometryCore))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行阈值外轮廓提取与最小包围几何体计算或鲁棒圆弧拟合的输入图像。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了候选外轮廓、最小包围几何图元（或拟合圆弧/圆/椭圆）及尺寸读数的可视化图像。")]
[OutputPort("GeometryResult", "几何测量结果", PortDataType.Any, Description = "结构化几何结果字典（Dictionary<string, object>，含 Success、GeometryType 及对应图元的 Center/Radius/Size/Vertices/Area/InlierRatio/ConditionNumber 等指标）。")]
[OperatorParam("Operation", "Operation", "enum", DefaultValue = "SmallestCircle", Options = new[] {
    "SmallestCircle|最小外接圆",
    "MinAreaRect|最小面积旋转矩形",
    "MinAreaTriangle|最小面积外接三角形",
    "ConvexHull|凸包多边形",
    "FitArc|RANSAC 圆弧拟合",
    "FitCircleRobust|MSAC 鲁棒圆拟合",
    "FitEllipseDirect|直接最小二乘椭圆拟合"
}, Description = "要计算的包围几何体或鲁棒拟合类型：最小外接圆/旋转矩形/三角形、凸包，或圆弧/鲁棒圆/直接椭圆拟合。")]
[OperatorParam("Threshold", "Binary Threshold", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "前景分割固定二值化灰度阈值（范围 0~255），高于该阈值的区域提取为前景外轮廓。")]
[OperatorParam("MinArea", "Min Contour Area", "int", DefaultValue = 100, Min = 0, Description = "允许参与几何计算的候选外轮廓最小像素面积下限（px²，设为 0 表示不过滤小轮廓）。")]
[OperatorParam("ContourSelection", "Contour Selection", "enum", DefaultValue = "LargestContour", Options = new[] { "LargestContour|最大面积轮廓", "AllContours|合并全部有效轮廓", "FirstContour|首个有效轮廓" }, Description = "多有效外轮廓检出时的选取策略：取最大面积轮廓、合并全部轮廓点或取首个轮廓。")]
[OperatorParam("RansacIterations", "RANSAC Iterations", "int", DefaultValue = 500, Min = 10, Max = 5000, Description = "FitArc 与 FitCircleRobust 模式下随机三点抽样构建候选圆模型的最大迭代次数（范围 10~5000）。")]
[OperatorParam("RansacInlierThreshold", "RANSAC Inlier Threshold (px)", "double", DefaultValue = 2.0, Min = 0.1, Max = 50.0, Description = "FitArc 与 FitCircleRobust 模式下判定轮廓点属于圆周内点的最大径向距离阈值（px，0.1~50.0）。")]
[OperatorParam("MinArcAngle", "Min Arc Angle (degrees)", "double", DefaultValue = 30.0, Min = 5.0, Max = 350.0, Description = "FitArc 圆弧拟合模式下允许接受的内点最小圆心角跨度下限（°，范围 5°~350°）。")]
[OperatorParam("MaxArcAngle", "Max Arc Angle (degrees)", "double", DefaultValue = 330.0, Min = 10.0, Max = 360.0, Description = "FitArc 圆弧拟合模式下允许接受的内点最大圆心角跨度上限（°，范围 10°~360°）。")]
[OperatorParam("OutlierRatio", "Expected Outlier Ratio", "double", DefaultValue = 0.3, Min = 0.0, Max = 0.9, Description = "FitArc 与 FitCircleRobust 模式下预期容忍的离群点比例（0~0.9），用于评估最终内点率 IsValid。")]
[OperatorParam("CheckConditionNumber", "Check Condition Number", "bool", DefaultValue = true, Description = "是否计算点集分布或圆/椭圆拟合的矩阵条件数（ConditionNumber）并输出数值稳定性评级。")]
[OperatorParameterRule("RansacIterations", DisabledWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, HiddenWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, IgnoredWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, ReasonCode = "MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC")]
[OperatorParameterRule("RansacInlierThreshold", DisabledWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, HiddenWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, IgnoredWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, ReasonCode = "MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC")]
[OperatorParameterRule("MinArcAngle", DisabledWhenAll = new[] { "Operation!=FitArc" }, HiddenWhenAll = new[] { "Operation!=FitArc" }, IgnoredWhenAll = new[] { "Operation!=FitArc" }, ReasonCode = "MIN_ENCLOSING_ARC_ANGLE_ONLY_IN_FIT_ARC")]
[OperatorParameterRule("MaxArcAngle", DisabledWhenAll = new[] { "Operation!=FitArc" }, HiddenWhenAll = new[] { "Operation!=FitArc" }, IgnoredWhenAll = new[] { "Operation!=FitArc" }, ReasonCode = "MIN_ENCLOSING_ARC_ANGLE_ONLY_IN_FIT_ARC")]
[OperatorParameterRule("OutlierRatio", DisabledWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, HiddenWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, IgnoredWhenAll = new[] { "Operation!=FitArc", "Operation!=FitCircleRobust" }, ReasonCode = "MIN_ENCLOSING_RANSAC_ONLY_IN_ROBUST_CIRCLE_OR_ARC")]
public class MinEnclosingGeometryOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.MinEnclosingGeometry;

    public MinEnclosingGeometryOperator(ILogger<MinEnclosingGeometryOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));

        if (!MinEnclosingGeometryCore.TryResolveAndValidateParameters(@operator, out var config, out var validation))
        {
            var errorMessage = validation.Errors.Count > 0 ? string.Join("; ", validation.Errors) : "Invalid MinEnclosingGeometry parameters.";
            return Task.FromResult(OperatorExecutionOutput.Failure(errorMessage));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var binary = new Mat();
        Cv2.Threshold(gray, binary, config.Threshold, 255, ThresholdTypes.Binary);

        var approxMode = config.Operation is "FitArc" or "FitCircleRobust" or "FitEllipseDirect"
            ? ContourApproximationModes.ApproxNone
            : ContourApproximationModes.ApproxSimple;
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.External, approxMode);
        var validContours = contours.Where(c => Cv2.ContourArea(c) >= config.MinArea).ToList();
        if (validContours.Count == 0)
            return Task.FromResult(CreateFailureOutput(src, "No valid contour found.", config.Operation));

        var selectedContours = SelectContours(validContours, config.ContourSelection);
        var allPoints = selectedContours.SelectMany(c => c).Select(p => new Point2f(p.X, p.Y)).ToArray();
        if (allPoints.Length < 3)
            return Task.FromResult(CreateFailureOutput(src, "Insufficient points (need at least 3).", config.Operation));

        cancellationToken.ThrowIfCancellationRequested();

        Mat? resultImage = null;
        try
        {
            resultImage = OperatorImageDepthHelper.EnsureBgrColor(src);
            var result = config.Operation switch
            {
                "SmallestCircle" => ComputeSmallestCircle(allPoints, resultImage, config.CheckConditionNumber),
                "MinAreaRect" => ComputeMinAreaRect(allPoints, resultImage),
                "MinAreaTriangle" => ComputeMinAreaTriangle(allPoints, resultImage),
                "ConvexHull" => ComputeConvexHull(allPoints, selectedContours, resultImage),
                "FitArc" => FitArcRansac(allPoints, resultImage, config, cancellationToken),
                "FitCircleRobust" => FitCircleRobust(allPoints, resultImage, config, cancellationToken),
                "FitEllipseDirect" => FitEllipseDirect(allPoints, resultImage, config.CheckConditionNumber),
                _ => ComputeSmallestCircle(allPoints, resultImage, config.CheckConditionNumber)
            };

            for (var i = 0; i < selectedContours.Count; i++)
                Cv2.DrawContours(resultImage, selectedContours, i, new Scalar(255, 0, 0), 1);

            if (result.TryGetValue("Success", out var okObj) && okObj is false &&
                result.TryGetValue("Error", out var errObj) && errObj is string errText)
            {
                Cv2.PutText(resultImage, $"NG: {errText}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 0, 255), 2);
            }

            var outputData = new Dictionary<string, object>
            {
                { "GeometryResult", result },
                { "Operation", config.Operation },
                { "PointCount", allPoints.Length },
                { "ContourCount", selectedContours.Count }
            };

            var imageOutput = CreateImageOutput(resultImage, outputData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(imageOutput));
        }
        catch
        {
            resultImage?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        MinEnclosingGeometryCore.ValidateParameters(@operator);

    private static Dictionary<string, object> ComputeSmallestCircle(Point2f[] points, Mat resultImage, bool checkCondition) =>
        RunGeometry("SmallestCircle", result =>
        {
            Cv2.MinEnclosingCircle(points, out var center, out var radius);
            if (checkCondition)
            {
                var cond = MinEnclosingGeometryCore.CalculatePointDistributionCondition(ToCorePoints(points));
                result["ConditionNumber"] = cond;
                result["Quality"] = FormatConditionQuality(cond);
            }

            var centerPoint = ToPoint(center.X, center.Y);
            Cv2.Circle(resultImage, centerPoint, (int)Math.Round(radius), new Scalar(0, 255, 0), 2);
            Cv2.Circle(resultImage, centerPoint, 4, new Scalar(0, 0, 255), -1);
            Cv2.PutText(resultImage, $"C:({center.X:F1},{center.Y:F1}) R:{radius:F1}",
                new Point(centerPoint.X + 10, centerPoint.Y - 10), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);

            var enclosedCount = points.Count(p =>
                Math.Sqrt(((p.X - center.X) * (p.X - center.X)) + ((p.Y - center.Y) * (p.Y - center.Y))) <= radius + 1);
            var enclosureRatio = (double)enclosedCount / points.Length;

            result["Center"] = new Position(center.X, center.Y);
            result["Radius"] = radius;
            result["EnclosedPoints"] = enclosedCount;
            result["EnclosureRatio"] = enclosureRatio;
            result["IsValid"] = enclosureRatio > 0.95;
        });

    private static Dictionary<string, object> ComputeMinAreaRect(Point2f[] points, Mat resultImage) =>
        RunGeometry("MinAreaRect", result =>
        {
            var rotatedRect = Cv2.MinAreaRect(points);
            var vertices = rotatedRect.Points();
            for (var i = 0; i < 4; i++)
                Cv2.Line(resultImage, ToPoint(vertices[i].X, vertices[i].Y), ToPoint(vertices[(i + 1) % 4].X, vertices[(i + 1) % 4].Y), new Scalar(0, 255, 0), 2);

            var center = rotatedRect.Center;
            var centerPt = ToPoint(center.X, center.Y);
            Cv2.Circle(resultImage, centerPt, 4, new Scalar(0, 0, 255), -1);

            float width = rotatedRect.Size.Width, height = rotatedRect.Size.Height;
            var aspectRatio = Math.Max(width, height) / Math.Max(Math.Min(width, height), 1e-6);
            Cv2.PutText(resultImage, $"W:{width:F1} H:{height:F1} A:{rotatedRect.Angle:F1}deg",
                new Point(centerPt.X + 10, centerPt.Y - 10), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);

            result["Center"] = new Position(center.X, center.Y);
            result["Size"] = new { Width = width, Height = height };
            result["Angle"] = rotatedRect.Angle;
            result["AspectRatio"] = aspectRatio;
            result["Area"] = width * height;
            result["Vertices"] = vertices.Select(v => new Position(v.X, v.Y)).ToList();
        });

    private static Dictionary<string, object> ComputeMinAreaTriangle(Point2f[] points, Mat resultImage) =>
        RunGeometry("MinAreaTriangle", result =>
        {
            var hull = Cv2.ConvexHull(points);
            if (hull.Length < 3 || Cv2.ContourArea(hull) <= 1e-6)
            {
                FailGeometry(result, "Need at least 3 non-collinear points for triangle");
                return;
            }

            var (triangle, area) = FindMinEnclosingTriangle(hull);
            if (area <= 1e-6 || !double.IsFinite(area))
            {
                FailGeometry(result, "Degenerate collinear points for enclosing triangle");
                return;
            }

            for (var i = 0; i < 3; i++)
            {
                var pt1 = ToPoint(triangle[i].X, triangle[i].Y);
                Cv2.Line(resultImage, pt1, ToPoint(triangle[(i + 1) % 3].X, triangle[(i + 1) % 3].Y), new Scalar(255, 0, 255), 2);
                Cv2.Circle(resultImage, pt1, 4, new Scalar(255, 255, 0), -1);
            }

            Cv2.PutText(resultImage, $"Area:{area:F1}",
                new Point((int)Math.Round(triangle[0].X), (int)Math.Round(triangle[0].Y) - 10), HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 0, 255), 1);

            result["Vertices"] = triangle.Select(p => new Position(p.X, p.Y)).ToList();
            result["Area"] = area;
        });

    private static Dictionary<string, object> ComputeConvexHull(Point2f[] points, List<Point[]> selectedContours, Mat resultImage) =>
        RunGeometry("ConvexHull", result =>
        {
            var hull = Cv2.ConvexHull(points);
            for (var i = 0; i < hull.Length; i++)
                Cv2.Line(resultImage, ToPoint(hull[i].X, hull[i].Y), ToPoint(hull[(i + 1) % hull.Length].X, hull[(i + 1) % hull.Length].Y), new Scalar(255, 255, 0), 2);

            var hullArea = Cv2.ContourArea(hull);
            var hullPerimeter = Cv2.ArcLength(hull, true);
            var originalArea = selectedContours.Sum(c => Cv2.ContourArea(c));
            var convexity = hullArea <= 1e-6 ? 0.0 : Math.Clamp(originalArea / hullArea, 0.0, 1.0);

            Cv2.PutText(resultImage, $"Hull Area:{hullArea:F1} Peri:{hullPerimeter:F1}",
                new Point(10, resultImage.Height - 20), HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 255, 0), 1);

            result["HullVertices"] = hull.Select(p => new Position(p.X, p.Y)).ToList();
            result["HullArea"] = hullArea;
            result["HullPerimeter"] = hullPerimeter;
            result["Convexity"] = convexity;
            result["VertexCount"] = hull.Length;
        });

    private static Dictionary<string, object> FitArcRansac(Point2f[] points, Mat resultImage, MinEnclosingParameters config, CancellationToken cancellationToken) =>
        RunGeometry("ArcFit", result =>
        {
            var fit = MinEnclosingGeometryCore.FitArcRansac(
                ToCorePoints(points), config.RansacIterations, config.RansacInlierThreshold,
                config.MinArcAngle, config.MaxArcAngle, cancellationToken);
            if (!fit.Success)
            {
                FailGeometry(result, fit.Error ?? "Failed to fit arc - insufficient inliers");
                return;
            }

            double cx = fit.Circle.CenterX, cy = fit.Circle.CenterY;
            var radius = (float)fit.Circle.Radius;
            var inlierRatio = (double)fit.Inliers.Length / points.Length;
            var centerPt = ToPoint(cx, cy);

            Cv2.Circle(resultImage, centerPt, (int)Math.Round(radius), new Scalar(100, 100, 100), 1, LineTypes.Link8);
            DrawArc(resultImage, cx, cy, radius, fit.StartAngle, fit.ArcAngle, new Scalar(0, 255, 0), 2);
            Cv2.Circle(resultImage, centerPt, 4, new Scalar(0, 0, 255), -1);

            double startX = cx + (radius * Math.Cos(fit.StartAngle * Math.PI / 180.0));
            double startY = cy + (radius * Math.Sin(fit.StartAngle * Math.PI / 180.0));
            double endX = cx + (radius * Math.Cos(fit.EndAngle * Math.PI / 180.0));
            double endY = cy + (radius * Math.Sin(fit.EndAngle * Math.PI / 180.0));
            Cv2.Circle(resultImage, ToPoint(startX, startY), 4, new Scalar(255, 0, 0), -1);
            Cv2.Circle(resultImage, ToPoint(endX, endY), 4, new Scalar(255, 0, 0), -1);

            Cv2.PutText(resultImage, $"Arc: R={radius:F1} Span={fit.ArcAngle:F1}deg",
                new Point(centerPt.X + 10, centerPt.Y - 10), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);
            Cv2.PutText(resultImage, $"Inliers: {fit.Inliers.Length}/{points.Length} ({inlierRatio:P0})",
                new Point(centerPt.X + 10, centerPt.Y + 20), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);

            result["Center"] = new Position(cx, cy);
            result["Radius"] = radius;
            result["StartAngle"] = fit.StartAngle;
            result["EndAngle"] = fit.EndAngle;
            result["ArcAngle"] = fit.ArcAngle;
            result["InlierCount"] = fit.Inliers.Length;
            result["InlierRatio"] = inlierRatio;
            result["StartPoint"] = new Position(startX, startY);
            result["EndPoint"] = new Position(endX, endY);
            result["IsValid"] = inlierRatio > (1.0 - config.OutlierRatio - 0.1);
        });

    private static Dictionary<string, object> FitCircleRobust(Point2f[] points, Mat resultImage, MinEnclosingParameters config, CancellationToken cancellationToken) =>
        RunGeometry("RobustCircleFit", result =>
        {
            var fit = MinEnclosingGeometryCore.FitCircleRobustMsac(
                ToCorePoints(points), config.RansacIterations, config.RansacInlierThreshold, cancellationToken);
            if (!fit.Success)
            {
                FailGeometry(result, fit.Error ?? "Failed to fit circle - insufficient inliers");
                return;
            }

            if (config.CheckConditionNumber)
            {
                var cond = MinEnclosingGeometryCore.CalculateCircleFitCondition(fit.Inliers, fit.Circle);
                result["ConditionNumber"] = cond;
                result["FitQuality"] = FormatConditionQuality(cond);
            }

            double cx = fit.Circle.CenterX, cy = fit.Circle.CenterY;
            var radius = (float)fit.Circle.Radius;
            var inlierRatio = (double)fit.Inliers.Length / points.Length;
            var centerPt = ToPoint(cx, cy);

            Cv2.Circle(resultImage, centerPt, (int)Math.Round(radius), new Scalar(0, 255, 0), 2);
            Cv2.Circle(resultImage, centerPt, 4, new Scalar(0, 0, 255), -1);
            for (var i = 0; i < points.Length; i++)
            {
                var color = i < fit.InlierMask.Length && fit.InlierMask[i] ? new Scalar(0, 255, 0) : new Scalar(0, 0, 255);
                Cv2.Circle(resultImage, ToPoint(points[i].X, points[i].Y), 2, color, -1);
            }

            Cv2.PutText(resultImage, $"R={radius:F2}",
                new Point(centerPt.X + 10, centerPt.Y - 10), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);
            Cv2.PutText(resultImage, $"Inliers:{fit.Inliers.Length}/{points.Length}",
                new Point(centerPt.X + 10, centerPt.Y + 20), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);

            result["Center"] = new Position(cx, cy);
            result["Radius"] = radius;
            result["InlierCount"] = fit.Inliers.Length;
            result["OutlierCount"] = points.Length - fit.Inliers.Length;
            result["InlierRatio"] = inlierRatio;
            result["MeanResidual"] = fit.MeanResidual;
            result["MaxResidual"] = fit.MaxResidual;
            result["IsValid"] = inlierRatio > (1.0 - config.OutlierRatio - 0.1) && fit.MeanResidual < (config.RansacInlierThreshold * 2.0);
        });

    private static Dictionary<string, object> FitEllipseDirect(Point2f[] points, Mat resultImage, bool checkCondition) =>
        RunGeometry("DirectEllipseFit", result =>
        {
            if (!MinEnclosingGeometryCore.TryValidateEllipsePoints(ToCorePoints(points), out var distinctCore, out var validationError))
            {
                FailGeometry(result, validationError);
                return;
            }

            var rotatedRect = Cv2.FitEllipse(distinctCore.Select(p => new Point2f((float)p.X, (float)p.Y)).ToArray());
            if (!float.IsFinite(rotatedRect.Center.X) || !float.IsFinite(rotatedRect.Center.Y) ||
                !float.IsFinite(rotatedRect.Size.Width) || !float.IsFinite(rotatedRect.Size.Height) ||
                !float.IsFinite(rotatedRect.Angle) || rotatedRect.Size.Width <= 1e-3f || rotatedRect.Size.Height <= 1e-3f)
            {
                FailGeometry(result, "Invalid ellipse parameters");
                return;
            }

            var majorAxis = Math.Max(rotatedRect.Size.Width, rotatedRect.Size.Height);
            var minorAxis = Math.Min(rotatedRect.Size.Width, rotatedRect.Size.Height);
            if (checkCondition)
            {
                var cond = MinEnclosingGeometryCore.CalculateEllipseCondition(majorAxis, minorAxis);
                result["ConditionNumber"] = cond;
                result["FitQuality"] = FormatConditionQuality(cond);
            }

            Cv2.Ellipse(resultImage, rotatedRect, new Scalar(0, 255, 0), 2);
            var centerPt = ToPoint(rotatedRect.Center.X, rotatedRect.Center.Y);
            Cv2.Circle(resultImage, centerPt, 4, new Scalar(0, 0, 255), -1);

            double a = majorAxis / 2.0, b = minorAxis / 2.0;
            var eccentricity = Math.Sqrt(Math.Max(0.0, 1.0 - ((b * b) / (a * a))));
            Cv2.PutText(resultImage, $"A:{majorAxis:F1} B:{minorAxis:F1}",
                new Point(centerPt.X + 10, centerPt.Y - 10), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);

            result["Center"] = new Position(rotatedRect.Center.X, rotatedRect.Center.Y);
            result["MajorAxis"] = majorAxis;
            result["MinorAxis"] = minorAxis;
            result["Angle"] = rotatedRect.Angle;
            result["Eccentricity"] = eccentricity;
            result["Area"] = Math.PI * a * b;
        });

    private static Dictionary<string, object> RunGeometry(string geometryType, Action<Dictionary<string, object>> populate)
    {
        var result = new Dictionary<string, object> { ["Success"] = true, ["GeometryType"] = geometryType };
        try
        {
            populate(result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            FailGeometry(result, ex.Message);
        }

        return result;
    }

    private static void FailGeometry(Dictionary<string, object> result, string error)
    {
        result["Success"] = false;
        result["Error"] = error;
    }

    private static (Point2f[] Triangle, double Area) FindMinEnclosingTriangle(Point2f[] hull)
    {
        using var input = InputArray.Create(hull);
        using var triangleMat = new Mat();
        var area = Cv2.MinEnclosingTriangle(input, triangleMat);
        if (triangleMat.Empty() || Math.Max(triangleMat.Rows, triangleMat.Cols) < 3 || !double.IsFinite(area))
        {
            var fb = new[] { hull[0], hull[1], hull[2] };
            var fbArea = Math.Abs(((fb[1].X - fb[0].X) * (fb[2].Y - fb[0].Y)) - ((fb[2].X - fb[0].X) * (fb[1].Y - fb[0].Y))) * 0.5;
            return (fb, fbArea);
        }

        return ([triangleMat.At<Point2f>(0), triangleMat.At<Point2f>(1), triangleMat.At<Point2f>(2)], area);
    }

    private static void DrawArc(Mat image, double cx, double cy, double radius, double startAngleDeg, double arcAngleDeg, Scalar color, int thickness)
    {
        var steps = Math.Clamp((int)Math.Ceiling(Math.Max(arcAngleDeg, 1.0) / 5.0), 1, 72);
        var prevRad = startAngleDeg * Math.PI / 180.0;
        var prevPt = ToPoint(cx + (radius * Math.Cos(prevRad)), cy + (radius * Math.Sin(prevRad)));
        for (var s = 1; s <= steps; s++)
        {
            var rad = (startAngleDeg + (arcAngleDeg * s / steps)) * Math.PI / 180.0;
            var pt = ToPoint(cx + (radius * Math.Cos(rad)), cy + (radius * Math.Sin(rad)));
            Cv2.Line(image, prevPt, pt, color, thickness);
            prevPt = pt;
        }
    }

    private static List<Point[]> SelectContours(List<Point[]> validContours, string contourSelection) => contourSelection switch
    {
        "AllContours" => validContours,
        "FirstContour" => validContours.Take(1).ToList(),
        _ => validContours.OrderByDescending(c => Cv2.ContourArea(c)).Take(1).ToList()
    };

    private static GeometryPoint2D[] ToCorePoints(Point2f[] points)
    {
        var converted = new GeometryPoint2D[points.Length];
        for (var i = 0; i < points.Length; i++)
            converted[i] = new GeometryPoint2D(points[i].X, points[i].Y);
        return converted;
    }

    private static Point ToPoint(double x, double y) => new((int)Math.Round(x), (int)Math.Round(y));
    private static string FormatConditionQuality(double cond) => cond > 1e6 ? "Poor" : cond > 1e4 ? "Fair" : "Good";

    private OperatorExecutionOutput CreateFailureOutput(Mat src, string message, string operation)
    {
        Mat? output = null;
        try
        {
            output = OperatorImageDepthHelper.EnsureBgrColor(src);
            Cv2.PutText(output, $"NG: {message}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 0, 255), 2);
            var data = CreateImageOutput(output, new Dictionary<string, object> { ["Success"] = false, ["Operation"] = operation, ["Error"] = message });
            output = null;
            return OperatorExecutionOutput.Success(data);
        }
        catch
        {
            output?.Dispose();
            throw;
        }
    }
}
