using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "轮廓测量",
    Description = "计算轮廓面积、周长和质心，并支持按灰度权重估算面积。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "contour-measure",
    Keywords = new[] { "Contour", "Area", "Perimeter", "Shape", "Centroid" }
)]
[AlgorithmInfo(
    Name = "局部包围盒 P95 稳健灰度加权矩与亚像素轮廓几何计量",
    CoreApi = "Cv2.Threshold -> Cv2.FindContours (Tree/ApproxNone) -> 局部包围盒掩膜直方图 P95 -> Cv2.Moments / ContourArea / ArcLength",
    ImplementationStrategy = "对灰度图执行固定阈值二值化并提取无压缩轮廓链（ApproxNone）；针对每个候选轮廓仅在其紧凑外接矩形 ROI 内分配局部掩膜，统计前景第 95 百分位（P95）稳健参考灰度对灰度矩 M00 归一化以估算抗单点反光的亚像素覆盖面积与灰度加权质心，再按面积范围过滤并依指定指标降序排列输出。",
    TimeComplexity = "O(W*H + sum(W_i * H_i))（全图阈值轮廓提取加各候选轮廓局部包围盒矩统计）",
    TypicalLatency = "2MP 图像含数十个常规轮廓约 2~8 ms",
    SpaceComplexity = "O(W*H + max(W_i * H_i))（仅分配紧凑局部包围盒掩膜，消除全图逐轮廓掩膜分配）",
    SuitableUseCases = new[]
    {
        "背光或均匀明场照明下冲压零件、斑点、孔洞的亚像素面积、周长、圆度、等效直径与灰度质心测量。",
        "目标内部偶发孤立高光噪点（255 极值）但仍需稳定估算真实平台亚像素面积的工业检测。"
    },
    UnsuitableUseCases = new[]
    {
        "背景光照显著不均、单一全局灰度阈值无法稳定分割前景轮廓的场景（需先经自适应阈值或光照校正）。",
        "多目标边界严重粘连且未经形态学开运算或分水岭分离的独立个体面积计量。"
    },
    KnownLimitations = new[]
    {
        "采用 RetrievalModes.Tree 提取全层级轮廓，若目标内部存在面积落在 [MinArea, MaxArea] 内的嵌套内孔轮廓，也会被独立计入结果。",
        "内部使用正向 Binary 二值化提取亮于阈值的目标，暗色目标需在上游先做灰度反相。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行阈值分割与轮廓几何测量的输入图像（支持单通道灰度图或三通道 BGR 图像）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "叠加绘制了有效轮廓绿线、灰度加权质心红点及蓝色外接矩形框的可视化图像。")]
[OutputPort("Area", "Area", PortDataType.Float, Description = "排序首位轮廓经前景 P95 稳健灰度归一化的亚像素覆盖面积（px²）；无有效轮廓时未输出该键。")]
[OutputPort("Perimeter", "周长", PortDataType.Float, Description = "排序首位闭合轮廓的欧氏像素周长（px）。")]
[OutputPort("ContourCount", "轮廓数量", PortDataType.Integer, Description = "满足 [MinArea, MaxArea] 面积范围约束的有效检出轮廓总数量。")]
[OperatorParam("Threshold", "Threshold", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "前景二值化固定灰度阈值（范围 0~255），灰度大于该阈值的像素被分割为前景。")]
[OperatorParam("MinArea", "Min Area", "int", DefaultValue = 100, Min = 0, Description = "允许保留的最小轮廓有效像素面积下界（px²，设为 0 表示不限制最小面积）。")]
[OperatorParam("MaxArea", "Max Area", "int", DefaultValue = 100000, Min = 0, Description = "允许保留的最大轮廓有效像素面积上界（px²，须大于或等于 MinArea）。")]
[OperatorParam("SortBy", "Sort By", "enum", DefaultValue = "Area", Options = new[] { "Area|按面积降序", "Perimeter|按周长降序" }, Description = "多个有效轮廓检出时的降序排列依据，首位轮廓将作为主 Area/Perimeter 端口输出。")]
public class ContourMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ContourMeasurement;

    public ContourMeasurementOperator(ILogger<ContourMeasurementOperator> logger) : base(logger)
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

        var threshold = GetDoubleParam(@operator, "Threshold", 127.0, min: 0, max: 255);
        var minArea = GetDoubleParam(@operator, "MinArea", 100.0, min: 0);
        var maxArea = GetDoubleParam(@operator, "MaxArea", 100000.0, min: minArea);
        var sortBy = GetStringParam(@operator, "SortBy", "Area");

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        var resultImage = src.Clone();
        using var gray = new Mat();
        if (src.Channels() == 1)
        {
            src.CopyTo(gray);
        }
        else
        {
            Cv2.CvtColor(src, gray, ColorConversionCodes.BGR2GRAY);
        }

        using var binary = new Mat();
        Cv2.Threshold(gray, binary, threshold, 255, ThresholdTypes.Binary);
        Cv2.FindContours(binary, out var contours, out _, RetrievalModes.Tree, ContourApproximationModes.ApproxNone);

        var contourResults = new List<Dictionary<string, object>>();
        for (var i = 0; i < contours.Length; i++)
        {
            var contour = contours[i];
            if (contour.Length == 0)
            {
                continue;
            }

            var boundingRect = Cv2.BoundingRect(contour);
            if (boundingRect.Width <= 0 || boundingRect.Height <= 0)
            {
                continue;
            }

            var rectArea = (double)boundingRect.Width * boundingRect.Height;
            if (rectArea < minArea * 0.25)
            {
                continue;
            }

            var geometricArea = Cv2.ContourArea(contour);

            // 仅在紧凑局部包围盒 ROI 内分配掩膜与计算加权矩，消除 O(N * W * H) 全图分配风暴
            using var roiGray = new Mat(gray, boundingRect);
            using var contourMask = new Mat(boundingRect.Height, boundingRect.Width, MatType.CV_8UC1, Scalar.Black);
            Cv2.DrawContours(
                contourMask,
                contours,
                i,
                Scalar.White,
                -1,
                LineTypes.Link8,
                hierarchy: null,
                maxLevel: int.MaxValue,
                offset: new Point(-boundingRect.X, -boundingRect.Y));

            using var maskedGray = new Mat();
            roiGray.CopyTo(maskedGray, contourMask);
            var roiRefIntensity = ComputeRobustMaskedReferenceIntensity(roiGray, contourMask);
            var weightedMoments = Cv2.Moments(maskedGray, false);
            var weightedArea255 = weightedMoments.M00 / 255.0;

            // 用前景 P95 稳健参考灰度（饱和白图时为 255.0，中灰零件时为其平台灰度且免疫孤立 255 高光/噪点）
            // 归一化亚像素覆盖面积，避免单像素极值导致面积与圆度坍缩。
            var area = roiRefIntensity > 1e-6 ? weightedMoments.M00 / roiRefIntensity : geometricArea;
            if (area < minArea || area > maxArea)
            {
                continue;
            }

            var perimeter = Cv2.ArcLength(contour, true);
            var centerX = Math.Abs(weightedMoments.M00) > 1e-9
                ? boundingRect.X + (weightedMoments.M10 / weightedMoments.M00)
                : boundingRect.X + (boundingRect.Width / 2.0);
            var centerY = Math.Abs(weightedMoments.M00) > 1e-9
                ? boundingRect.Y + (weightedMoments.M01 / weightedMoments.M00)
                : boundingRect.Y + (boundingRect.Height / 2.0);
            var contourPointCount = contour.Length;
            var localizationSigmaPx = EstimateContourUncertaintyPx(contourPointCount, perimeter);
            var extent = rectArea > 0 ? area / rectArea : 0.0;
            var circularity = perimeter > 0 ? 4.0 * Math.PI * area / (perimeter * perimeter) : 0.0;
            var equivalentDiameter = area > 0 ? Math.Sqrt((4.0 * area) / Math.PI) : 0.0;

            Cv2.DrawContours(resultImage, contours, i, new Scalar(0, 255, 0), 2);
            Cv2.Circle(
                resultImage,
                new Point((int)Math.Round(centerX), (int)Math.Round(centerY)),
                3,
                new Scalar(0, 0, 255),
                -1);
            Cv2.Rectangle(resultImage, boundingRect, new Scalar(255, 0, 0), 1);

            contourResults.Add(new Dictionary<string, object>
            {
                ["Index"] = i,
                ["Area"] = area,
                ["GeometricArea"] = geometricArea,
                ["WeightedArea"] = weightedArea255,
                ["Perimeter"] = perimeter,
                ["CenterX"] = centerX,
                ["CenterY"] = centerY,
                ["BoundingRect"] = $"{boundingRect.X},{boundingRect.Y},{boundingRect.Width},{boundingRect.Height}",
                ["Circularity"] = circularity,
                ["Extent"] = extent,
                ["ContourPointCount"] = contourPointCount,
                ["EquivalentDiameter"] = equivalentDiameter,
                ["UncertaintyPx"] = localizationSigmaPx
            });
        }

        contourResults = sortBy.Equals("Perimeter", StringComparison.OrdinalIgnoreCase)
            ? contourResults.OrderByDescending(result => Convert.ToDouble(result["Perimeter"])).ToList()
            : contourResults.OrderByDescending(result => Convert.ToDouble(result["Area"])).ToList();

        var additionalData = new Dictionary<string, object>
        {
            ["ContourCount"] = contourResults.Count,
            ["Contours"] = contourResults
        };

        var firstContour = contourResults.FirstOrDefault();
        if (firstContour != null)
        {
            foreach (var (key, value) in firstContour)
            {
                additionalData[key] = value;
            }
        }

        var hasFeature = contourResults.Count > 0;
        var reportedUncertaintyPx = firstContour != null && firstContour.TryGetValue("UncertaintyPx", out var contourUncertainty)
            ? Convert.ToDouble(contourUncertainty)
            : double.NaN;
        additionalData["StatusCode"] = hasFeature ? "OK" : "NoFeature";
        additionalData["StatusMessage"] = hasFeature ? "Success" : "No contour found";
        additionalData["Confidence"] = hasFeature && double.IsFinite(reportedUncertaintyPx)
            ? 1.0 / (1.0 + reportedUncertaintyPx)
            : 0.0;
        additionalData["UncertaintyPx"] = hasFeature ? reportedUncertaintyPx : double.NaN;

        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData)));
    }

    private static unsafe double ComputeRobustMaskedReferenceIntensity(Mat roiGray, Mat contourMask)
    {
        if (roiGray.Type() != MatType.CV_8UC1)
        {
            Cv2.MinMaxLoc(roiGray, out _, out var peak, out _, out _, contourMask);
            return peak;
        }

        Span<int> histogram = stackalloc int[256];
        var total = 0;
        var rows = roiGray.Rows;
        var cols = roiGray.Cols;
        var grayBase = (byte*)roiGray.DataPointer;
        var maskBase = (byte*)contourMask.DataPointer;
        var grayStep = (long)roiGray.Step();
        var maskStep = (long)contourMask.Step();

        for (var r = 0; r < rows; r++)
        {
            var grayRow = grayBase + (r * grayStep);
            var maskRow = maskBase + (r * maskStep);
            for (var c = 0; c < cols; c++)
            {
                if (maskRow[c] != 0)
                {
                    histogram[grayRow[c]]++;
                    total++;
                }
            }
        }

        if (total == 0)
        {
            return 0.0;
        }

        // 取第 95 百分位灰度，既准确对齐均匀目标平台亮度，又对少量孤立反光/椒盐噪点免疫
        var targetCount = (int)Math.Ceiling(total * 0.95);
        var cumulative = 0;
        for (var v = 0; v < 256; v++)
        {
            cumulative += histogram[v];
            if (cumulative >= targetCount)
            {
                return v;
            }
        }

        return 255.0;
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var threshold = GetDoubleParam(@operator, "Threshold", 127.0);
        var minArea = GetDoubleParam(@operator, "MinArea", 100.0);
        var maxArea = GetDoubleParam(@operator, "MaxArea", 100000.0);

        if (threshold < 0 || threshold > 255)
        {
            return ValidationResult.Invalid("Threshold must be within [0, 255].");
        }

        if (minArea < 0)
        {
            return ValidationResult.Invalid("MinArea must be non-negative.");
        }

        if (maxArea < minArea)
        {
            return ValidationResult.Invalid("MaxArea must be greater than or equal to MinArea.");
        }

        return ValidationResult.Valid();
    }

    private static double EstimateContourUncertaintyPx(int contourPointCount, double perimeter)
    {
        var effectiveSamples = Math.Max(contourPointCount, (int)Math.Ceiling(Math.Max(perimeter, 0.0)));
        if (effectiveSamples <= 0)
        {
            return double.NaN;
        }

        var quantizationSigmaPx = 0.5 / Math.Sqrt(effectiveSamples);
        return Math.Clamp(quantizationSigmaPx, 0.01, 0.2);
    }
}
