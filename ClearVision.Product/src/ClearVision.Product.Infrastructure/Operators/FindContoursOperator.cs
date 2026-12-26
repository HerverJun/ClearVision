// FindContoursOperator.cs
// 轮廓查找算子 - 查找图像中的轮廓

using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 轮廓查找算子 - 查找图像中的轮廓
/// </summary>
[OperatorMeta(
    DisplayName = "轮廓检测",
    Description = "查找图像轮廓，提取边缘点集和层次关系，供后续测量和拟合使用",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    IconName = "contour",
    Keywords = new[] { "轮廓", "边界", "形状", "多边形", "边缘点", "Contour", "Shape", "Boundary" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "多阈值预处理与层级重映射轮廓提取",
    CoreApi = "EnsureSingleChannelGray -> ConvertSingleChannelToByte -> ApplyThreshold(Threshold/Otsu/AdaptiveThreshold) -> Cv2.FindContours -> FindContoursCore(Filter/RemapHierarchy/ComputeContourCentroid)",
    ImplementationStrategy = "将输入图像转为单通道灰度并归一化至 8 位工作域（InputBinary 直接提取非零前景掩膜），按选定阈值模式生成 CV_8UC1 二值掩膜后调用 Suzuki85 边界追踪（Cv2.FindContours）提取多边形点链与拓扑树，按围合面积区间过滤后同步重映射层级索引并采用弧长加权回退计算零面积退化轮廓质心。",
    TimeComplexity = "O(W*H + C*L)（C 为检出轮廓总数，L 为轮廓平均点数）",
    TypicalLatency = "1080p 图像常规模式约 2~8 ms",
    SpaceComplexity = "O(W*H + P_total)（P_total 为保留轮廓点总规模）",
    SuitableUseCases = new[] { "提取工件外边界、孔洞内轮廓及嵌套拓扑关系，供下游直线/圆/椭圆几何拟合、形状匹配或轮廓周长面积测量使用。" },
    UnsuitableUseCases = new[] { "边缘断裂未闭合导致内外轮廓贯通的弱梯度目标（需先做形态学闭运算或改用边缘卡尺拟合）。", "直接需要亚像素连续梯度边缘点而非二值化栅格阶梯边界的高精度计量场景（应改用 SubpixelEdgeDetection）。" },
    KnownLimitations = new[] { "16U/32F 高深位图像在阈值分割前会仿射量化至 8 位单通道灰度工作域（InputBinary 模式直接按非零像素判定前景），极细微灰阶差异受 8 位量化精度限制。", "面积过滤可能剔除某个父轮廓或中间层轮廓，此时被剔除节点的父子/兄弟重映射索引会置为 -1。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(FindContoursImageContractProvider))]
[OperatorGenerationDependency(typeof(FindContoursCore))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorParameterRule("Threshold", DisabledWhenAll = new[] { "ThresholdMode!=Manual" }, HiddenWhenAll = new[] { "ThresholdMode!=Manual" }, IgnoredWhenAll = new[] { "ThresholdMode!=Manual" }, ReasonCode = "CONTOUR_THRESHOLD_ONLY_IN_MANUAL_MODE")]
[OperatorParameterRule("AdaptiveBlockSize", DisabledWhenAll = new[] { "ThresholdMode!=AdaptiveMean", "ThresholdMode!=AdaptiveGaussian" }, HiddenWhenAll = new[] { "ThresholdMode!=AdaptiveMean", "ThresholdMode!=AdaptiveGaussian" }, IgnoredWhenAll = new[] { "ThresholdMode!=AdaptiveMean", "ThresholdMode!=AdaptiveGaussian" }, ReasonCode = "CONTOUR_ADAPTIVE_PARAMS_ONLY_IN_ADAPTIVE_MODES")]
[OperatorParameterRule("AdaptiveC", DisabledWhenAll = new[] { "ThresholdMode!=AdaptiveMean", "ThresholdMode!=AdaptiveGaussian" }, HiddenWhenAll = new[] { "ThresholdMode!=AdaptiveMean", "ThresholdMode!=AdaptiveGaussian" }, IgnoredWhenAll = new[] { "ThresholdMode!=AdaptiveMean", "ThresholdMode!=AdaptiveGaussian" }, ReasonCode = "CONTOUR_ADAPTIVE_PARAMS_ONLY_IN_ADAPTIVE_MODES")]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待提取轮廓的灰度图、二值图或彩色图（支持 8U/16U/32F 的 1/3/4 通道输入，自动转为 8 位单通道二值掩膜）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "开启绘制时叠加了绿色筛选后轮廓线、红色质心圆点与蓝色序号标注的 8 位 BGR 可视化图像。")]
[OutputPort("Contours", "轮廓数据", PortDataType.Contour, Description = "通过面积区间筛选后的轮廓点集列表（List<List<Position>>，每条轮廓包含有序整型像素坐标序列）。")]
[OutputPort("ContourCount", "轮廓数量", PortDataType.Integer, Description = "满足最小与最大面积约束的筛选后轮廓总条数。")]
[OperatorParam("Mode", "检索模式", "enum", DefaultValue = "External", Options = new[] { "External|外部", "List|列表", "Tree|树" }, Description = "轮廓拓扑层级检索模式：外部仅提取最外层包络轮廓，列表提取全部轮廓不建树，树模式完整重建内外孔洞嵌套父子层级。")]
[OperatorParam("Method", "近似方法", "enum", DefaultValue = "Simple", Options = new[] { "Simple|简单", "None|无" }, Description = "轮廓点链压缩近似方法：简单模式仅保留水平/垂直/对角线段的端点以节省内存，无压缩保留边界上的全部连续像素点。")]
[OperatorParam("MinArea", "最小面积", "int", DefaultValue = 100, Min = 0, Description = "保留轮廓的最小有向围合面积下限（像素²，>= 0，小于该面积的细碎噪点轮廓将被剔除）。")]
[OperatorParam("MaxArea", "最大面积", "int", DefaultValue = 100000, Min = 0, Description = "保留轮廓的最大围合面积上限（像素²，必须大于最小面积，用于过滤整幅图像外框或大块背景轮廓）。")]
[OperatorParam("Threshold", "二值化阈值", "double", DefaultValue = 127.0, Min = 0.0, Max = 255.0, Description = "Manual 手动全局阈值模式下的二值化灰度分割阈值（0~255）。")]
[OperatorParam("MaxValue", "二值化最大值", "double", DefaultValue = 255.0, Min = 0.0, Max = 255.0, Description = "二值化中间掩膜的前景非零灰度上限值（0~255，轮廓提取将所有非零像素视为前景）。")]
[OperatorParam("ThresholdType", "阈值类型", "enum", DefaultValue = "Binary", Options = new[] { "Binary|正向二值化（提取亮目标）", "BinaryInv|反向二值化（提取暗目标）" }, Description = "前景二值化极性：正向提取亮于阈值的目标轮廓，反向提取暗于阈值的目标轮廓。")]
[OperatorParam("DrawContours", "绘制轮廓", "bool", DefaultValue = true, Description = "是否在结果图像上绘制筛选后的轮廓线、几何矩质心点与索引编号（关闭可节省多轮廓渲染开销）。")]
[OperatorParam("ThresholdMode", "Threshold Mode", "enum", DefaultValue = "Manual", Options = new[] { "Manual|手动固定阈值", "Otsu|Otsu自动全局阈值", "AdaptiveMean|局部均值自适应阈值", "AdaptiveGaussian|局部高斯自适应阈值", "InputBinary|已二值化图像（非零即前景）" }, Description = "轮廓查找前的图像二值化策略：支持固定阈值、Otsu 自动双峰分割、局部自适应分割或直接消费上游二值掩膜。")]
[OperatorParam("AdaptiveBlockSize", "Adaptive Block Size", "int", DefaultValue = 31, Min = 3, Max = 301, Description = "AdaptiveMean 或 AdaptiveGaussian 模式下计算局部阈值的奇数邻域窗口尺寸（3~301 px 的奇数）。")]
[OperatorParam("AdaptiveC", "Adaptive C", "double", DefaultValue = 2.0, Min = -255.0, Max = 255.0, Description = "自适应阈值模式下从局部邻域均值或高斯加权均值中减去的灰度偏移常数（-255~255）。")]
public class FindContoursOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ContourDetection;

    public FindContoursOperator(ILogger<FindContoursOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        if (!FindContoursCore.TryResolveParameters(@operator, out var parameters, out var paramError))
            return Task.FromResult(OperatorExecutionOutput.Failure($"[InvalidParameter] {paramError}"));

        var src = imageWrapper.GetMat();
        if (src.Empty())
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));

        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);
        using var gray8 = OperatorImageDepthHelper.ConvertSingleChannelToByte(gray, out _, out _);
        using var binary = new Mat();

        var appliedThreshold = ApplyThreshold(gray, gray8, binary, parameters);
        var foregroundPixels = Cv2.CountNonZero(binary);
        var foregroundRatio = binary.Width > 0 && binary.Height > 0
            ? (double)foregroundPixels / ((long)binary.Width * binary.Height)
            : 0.0;

        cancellationToken.ThrowIfCancellationRequested();

        var retrievalMode = parameters.Mode switch
        {
            ContourRetrievalModeKind.List => RetrievalModes.List,
            ContourRetrievalModeKind.Tree => RetrievalModes.Tree,
            _ => RetrievalModes.External
        };
        var contourApprox = parameters.Method == ContourApproximationMethodKind.None
            ? ContourApproximationModes.ApproxNone
            : ContourApproximationModes.ApproxSimple;

        Cv2.FindContours(binary, out Point[][] contours, out HierarchyIndex[] hierarchy, retrievalMode, contourApprox);

        var areas = contours.Select(c => Cv2.ContourArea(c)).ToArray();
        var rawHierarchy = hierarchy.Select(h => new ContourHierarchyNode(h.Next, h.Previous, h.Child, h.Parent)).ToArray();
        var keptIndices = FindContoursCore.FilterContoursByArea(areas, parameters.MinArea, parameters.MaxArea);
        var filteredContours = keptIndices.Select(idx => contours[idx]).ToArray();
        var filteredHierarchy = FindContoursCore.RemapHierarchy(rawHierarchy, keptIndices);

        Mat? resultImg = null;
        try
        {
            resultImg = CreateVisualizationImage(src, gray8);
            var contourPayload = new List<List<Position>>(filteredContours.Length);
            var contourSummaries = new List<Dictionary<string, object>>(filteredContours.Length);

            for (var i = 0; i < filteredContours.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var contour = filteredContours[i];
                var points = contour.Select(point => new Position(point.X, point.Y)).ToList();
                contourPayload.Add(points);

                var rect = Cv2.BoundingRect(contour);
                var moments = Cv2.Moments(contour);
                var centroid = FindContoursCore.ComputeContourCentroid(
                    moments.M00, moments.M10, moments.M01, points, rect.X, rect.Y, rect.Width, rect.Height);

                if (parameters.DrawContours)
                {
                    Cv2.DrawContours(resultImg, filteredContours, i, new Scalar(0, 255, 0), 2);
                    var cx = (int)Math.Round(centroid.X);
                    var cy = (int)Math.Round(centroid.Y);
                    Cv2.Circle(resultImg, cx, cy, 3, new Scalar(0, 0, 255), -1);
                    Cv2.PutText(resultImg, i.ToString(System.Globalization.CultureInfo.InvariantCulture), new Point(cx + 5, cy - 5),
                        HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 0, 0), 1);
                }

                contourSummaries.Add(new Dictionary<string, object>
                {
                    ["Id"] = i,
                    ["Area"] = areas[keptIndices[i]],
                    ["Perimeter"] = Cv2.ArcLength(contour, true),
                    ["X"] = rect.X,
                    ["Y"] = rect.Y,
                    ["Width"] = rect.Width,
                    ["Height"] = rect.Height,
                    ["PointCount"] = contour.Length,
                    ["CenterX"] = centroid.X,
                    ["CenterY"] = centroid.Y
                });
            }

            var hierarchyPayload = filteredHierarchy
                .Select((item, index) => new Dictionary<string, object>
                {
                    ["Id"] = index, ["Next"] = item.Next, ["Previous"] = item.Previous,
                    ["Child"] = item.Child, ["Parent"] = item.Parent
                })
                .ToList();

            var additionalData = new Dictionary<string, object>
            {
                ["ContourCount"] = filteredContours.Length,
                ["Contours"] = contourPayload,
                ["ContourSummaries"] = contourSummaries,
                ["Hierarchy"] = hierarchyPayload,
                ["ThresholdMode"] = parameters.CanonicalThresholdMode,
                ["AppliedThreshold"] = appliedThreshold,
                ["ForegroundPixelCount"] = foregroundPixels,
                ["ForegroundRatio"] = foregroundRatio
            };

            var output = CreateImageOutput(resultImg, additionalData);
            resultImg = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
        }
        finally
        {
            resultImg?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => FindContoursCore.Validate(@operator);

    private static double ApplyThreshold(Mat gray, Mat gray8, Mat binary, FindContoursParameters parameters)
    {
        var thresholdType = parameters.InvertBinary ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
        switch (parameters.ThresholdMode)
        {
            case ContourThresholdModeKind.InputBinary:
                if (gray.Depth() == MatType.CV_8U)
                {
                    Cv2.Threshold(gray8, binary, 0, parameters.MaxValue, thresholdType);
                }
                else
                {
                    using var nonZeroMask = new Mat();
                    Cv2.Compare(gray, 0, nonZeroMask, CmpType.NE);
                    Cv2.Threshold(nonZeroMask, binary, 0, parameters.MaxValue, thresholdType);
                }
                return 0.0;
            case ContourThresholdModeKind.Otsu:
                Cv2.MinMaxLoc(gray8, out double otsuMin, out double otsuMax);
                if (otsuMax <= otsuMin)
                {
                    // Uniform intensity image has no foreground/background separation regardless of polarity.
                    binary.Create(gray8.Size(), MatType.CV_8UC1);
                    binary.SetTo(Scalar.Black);
                    return otsuMin;
                }
                return Cv2.Threshold(gray8, binary, 0, parameters.MaxValue, thresholdType | ThresholdTypes.Otsu);
            case ContourThresholdModeKind.AdaptiveMean:
            case ContourThresholdModeKind.AdaptiveGaussian:
                var adaptiveMethod = parameters.ThresholdMode == ContourThresholdModeKind.AdaptiveGaussian
                    ? AdaptiveThresholdTypes.GaussianC
                    : AdaptiveThresholdTypes.MeanC;
                Cv2.AdaptiveThreshold(
                    gray8, binary, parameters.MaxValue, adaptiveMethod, thresholdType,
                    parameters.AdaptiveBlockSize, parameters.AdaptiveC);
                return -1.0;
            default:
                Cv2.Threshold(gray8, binary, parameters.Threshold, parameters.MaxValue, thresholdType);
                return parameters.Threshold;
        }
    }

    private static Mat CreateVisualizationImage(Mat src, Mat gray8)
    {
        if (src.Depth() == MatType.CV_8U) return OperatorImageDepthHelper.EnsureBgrColor(src);
        if (src.Channels() == 1) return OperatorImageDepthHelper.EnsureBgrColor(gray8);

        using var bgrHighDepth = OperatorImageDepthHelper.EnsureBgrColor(src);
        using var reshaped = bgrHighDepth.Reshape(1);
        Cv2.MinMaxLoc(reshaped, out double minVal, out double maxVal);
        var bgr8 = new Mat();
        if (double.IsFinite(minVal) && double.IsFinite(maxVal) && maxVal > minVal)
        {
            var scale = 255.0 / (maxVal - minVal);
            bgrHighDepth.ConvertTo(bgr8, MatType.CV_8UC3, scale, -minVal * scale);
        }
        else
        {
            bgrHighDepth.ConvertTo(bgr8, MatType.CV_8UC3, 0.0, 0.0);
        }
        return bgr8;
    }
}
