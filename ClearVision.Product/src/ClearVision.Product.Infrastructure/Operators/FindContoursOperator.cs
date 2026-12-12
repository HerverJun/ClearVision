// FindContoursOperator.cs
// 轮廓查找算子 - 查找图像中的轮廓
// 作者：蘅芜君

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
    Keywords = new[] { "轮廓", "边界", "形状", "多边形", "边缘点", "Contour", "Shape", "Boundary" }
)]
[AlgorithmInfo(
    Name = "多阈值预处理与层级重映射轮廓提取",
    CoreApi = "EnsureSingleChannelGray -> ApplyThreshold(Threshold/Otsu/AdaptiveThreshold) -> Cv2.FindContours -> Cv2.ContourArea -> RemapHierarchy",
    ImplementationStrategy = "将输入图像转为单通道灰度，按选定阈值模式生成二值掩膜后调用 Suzuki85 边界追踪（Cv2.FindContours）提取多边形点链与拓扑树，按围合面积区间过滤后同步将父子/兄弟层级索引重映射至新紧凑下标，输出点集、摘要与绘制预览图。",
    TimeComplexity = "O(W*H + C*L)（C 为检出轮廓总数，L 为轮廓平均点数）",
    TypicalLatency = "1080p 图像常规模式约 2~8 ms",
    SpaceComplexity = "O(W*H + P_total)（P_total 为保留轮廓点总规模）",
    SuitableUseCases = new[] { "提取工件外边界、孔洞内轮廓及嵌套拓扑关系，供下游直线/圆/椭圆几何拟合、形状匹配或轮廓周长面积测量使用。" },
    UnsuitableUseCases = new[] { "边缘断裂未闭合导致内外轮廓贯通的弱梯度目标（需先做形态学闭运算或改用边缘卡尺拟合）。", "直接需要亚像素连续梯度边缘点而非二值化栅格阶梯边界的高精度计量场景（应改用 SubpixelEdgeDetection）。" },
    KnownLimitations = new[] { "高深位图像在自适应或 Otsu 阈值分支下受 OpenCV 8 位单通道输入约束限制，建议先归一化为 8 位图像。", "面积过滤可能剔除某个父轮廓或中间层轮廓，此时被剔除节点的父子/兄弟重映射索引会置为 -1。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "图像", PortDataType.Image, IsRequired = true, Description = "待提取轮廓的灰度图、二值图或彩色图（多通道自动转为单通道灰度后按指定阈值模式二值化）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "开启绘制时叠加了绿色筛选后轮廓线、红色质心圆点与蓝色序号标注的 8 位 BGR 可视化图像。")]
[OutputPort("Contours", "轮廓数据", PortDataType.Contour, Description = "通过面积区间筛选后的轮廓点集列表（List<List<Position>>，每条轮廓包含有序整型像素坐标序列）。")]
[OutputPort("ContourCount", "轮廓数量", PortDataType.Integer, Description = "满足最小与最大面积约束的筛选后轮廓总条数。")]
[OperatorParam("Mode", "检索模式", "enum", DefaultValue = "External", Options = new[] { "External|外部", "List|列表", "Tree|树" }, Description = "轮廓拓扑层级检索模式：外部仅提取最外层包络轮廓，列表提取全部轮廓不建树，树模式完整重建内外孔洞嵌套父子层级。")]
[OperatorParam("Method", "近似方法", "enum", DefaultValue = "Simple", Options = new[] { "Simple|简单", "None|无" }, Description = "轮廓点链压缩近似方法：简单模式仅保留水平/垂直/对角线段的端点以节省内存，无压缩保留边界上的全部连续像素点。")]
[OperatorParam("MinArea", "最小面积", "int", DefaultValue = 100, Description = "保留轮廓的最小有向围合面积下限（像素²，>= 0，小于该面积的细碎噪点轮廓将被剔除）。")]
[OperatorParam("MaxArea", "最大面积", "int", DefaultValue = 100000, Description = "保留轮廓的最大围合面积上限（像素²，必须大于最小面积，用于过滤整幅图像外框或大块背景轮廓）。")]
[OperatorParam("Threshold", "二值化阈值", "double", DefaultValue = 127.0, Description = "Manual 手动全局阈值模式下的二值化灰度分割阈值（0~255）。")]
[OperatorParam("MaxValue", "二值化最大值", "double", DefaultValue = 255.0, Description = "二值化中间掩膜的前景非零灰度上限值（0~255，轮廓提取将所有非零像素视为前景）。")]
[OperatorParam("ThresholdType", "阈值类型", "enum", DefaultValue = "Binary", Options = new[] { "Binary|正向二值化（提取亮目标）", "BinaryInv|反向二值化（提取暗目标）" }, Description = "前景二值化极性：正向提取亮于阈值的目标轮廓，反向提取暗于阈值的目标轮廓。")]
[OperatorParam("DrawContours", "绘制轮廓", "bool", DefaultValue = true, Description = "是否在结果图像上绘制筛选后的轮廓线、几何矩质心点与索引编号（关闭可节省多轮廓渲染开销）。")]
[OperatorParam("ThresholdMode", "Threshold Mode", "enum", DefaultValue = "Manual", Options = new[] { "Manual|手动固定阈值", "Otsu|Otsu自动全局阈值", "AdaptiveMean|局部均值自适应阈值", "AdaptiveGaussian|局部高斯自适应阈值", "InputBinary|已二值化图像（非零即前景）" }, Description = "轮廓查找前的图像二值化策略：支持固定阈值、Otsu 自动双峰分割、局部自适应分割或直接消费上游二值掩膜。")]
[OperatorParam("AdaptiveBlockSize", "Adaptive Block Size", "int", DefaultValue = 31, Min = 3, Max = 301, Description = "AdaptiveMean 或 AdaptiveGaussian 模式下计算局部阈值的邻域窗口尺寸（3~301 px，偶数会自动加 1 转为奇数）。")]
[OperatorParam("AdaptiveC", "Adaptive C", "double", DefaultValue = 2.0, Min = -255.0, Max = 255.0, Description = "自适应阈值模式下从局部邻域均值或高斯加权均值中减去的灰度偏移常数（-255~255）。")]
public class FindContoursOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ContourDetection;

    public FindContoursOperator(ILogger<FindContoursOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("未提供输入图像"));
        }

        var mode = GetStringParam(@operator, "Mode", "External");
        var method = GetStringParam(@operator, "Method", "Simple");
        var minArea = GetFloatParam(@operator, "MinArea", 100f, min: 0);
        var maxArea = GetFloatParam(@operator, "MaxArea", 100000f, min: 0);
        var drawContours = GetBoolParam(@operator, "DrawContours", true);
        var threshold = GetDoubleParam(@operator, "Threshold", 127.0, min: 0, max: 255);
        var maxValue = GetDoubleParam(@operator, "MaxValue", 255.0, min: 0, max: 255);
        var thresholdType = GetStringParam(@operator, "ThresholdType", "Binary");
        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "Manual");
        var adaptiveBlockSize = GetIntParam(@operator, "AdaptiveBlockSize", 31, 3, 301);
        var adaptiveC = GetDoubleParam(@operator, "AdaptiveC", 2.0, -255.0, 255.0);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("无法解码输入图像"));
        }

        // 转换为灰度图
        using var gray = OperatorImageDepthHelper.EnsureSingleChannelGray(src);

        // 二值化
        using var binary = new Mat();
        var threshType = thresholdType.Equals("BinaryInv", StringComparison.OrdinalIgnoreCase)
            ? ThresholdTypes.BinaryInv
            : ThresholdTypes.Binary;
        var appliedThreshold = ApplyThreshold(gray, binary, thresholdMode, threshold, maxValue, threshType, adaptiveBlockSize, adaptiveC);
        var foregroundPixels = Cv2.CountNonZero(binary);
        var foregroundRatio = binary.Width > 0 && binary.Height > 0
            ? (double)foregroundPixels / (binary.Width * binary.Height)
            : 0.0;

        // 查找轮廓
        var retrievalMode = mode.ToLower() switch
        {
            "external" => RetrievalModes.External,
            "list" => RetrievalModes.List,
            "tree" => RetrievalModes.Tree,
            "flooded" => RetrievalModes.FloodFill,
            _ => RetrievalModes.External
        };

        var contourApprox = method.ToLower() switch
        {
            "none" => OpenCvSharp.ContourApproximationModes.ApproxNone,
            "simple" => OpenCvSharp.ContourApproximationModes.ApproxSimple,
            "tc89_l1" => OpenCvSharp.ContourApproximationModes.ApproxTC89L1,
            "tc89_kcos" => OpenCvSharp.ContourApproximationModes.ApproxTC89KCOS,
            _ => OpenCvSharp.ContourApproximationModes.ApproxSimple
        };

        Cv2.FindContours(binary, out Point[][] contours, out HierarchyIndex[] hierarchy, retrievalMode, contourApprox);

        // 筛选轮廓
        var filteredContourEntries = contours
            .Select((contour, index) => new
            {
                Index = index,
                Contour = contour,
                Area = Cv2.ContourArea(contour)
            })
            .Where(entry => entry.Area >= minArea && entry.Area <= maxArea)
            .ToArray();
        var filteredContours = filteredContourEntries
            .Select(entry => entry.Contour)
            .ToArray();

        // 绘制轮廓
        var resultImg = OperatorImageDepthHelper.EnsureBgrColor(src);
        if (drawContours && filteredContours.Length > 0)
        {
            for (int i = 0; i < filteredContours.Length; i++)
            {
                Cv2.DrawContours(resultImg, filteredContours, i, new Scalar(0, 255, 0), 2);

                // 计算轮廓中心
                var moments = Cv2.Moments(filteredContours[i]);
                if (moments.M00 != 0)
                {
                    int cx = (int)(moments.M10 / moments.M00);
                    int cy = (int)(moments.M01 / moments.M00);
                    Cv2.Circle(resultImg, cx, cy, 3, new Scalar(0, 0, 255), -1);
                    Cv2.PutText(resultImg, i.ToString(), new Point(cx + 5, cy - 5),
                        HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 0, 0), 1);
                }
            }
        }

        // P0: 使用ImageWrapper实现零拷贝输出
        // 构建轮廓信息
        var originalToFiltered = filteredContourEntries
            .Select((entry, filteredIndex) => new { entry.Index, FilteredIndex = filteredIndex })
            .ToDictionary(item => item.Index, item => item.FilteredIndex);
        var filteredHierarchy = filteredContourEntries
            .Select(entry => RemapHierarchy(hierarchy[entry.Index], originalToFiltered))
            .ToArray();

        var contourSummaries = filteredContours.Select((c, index) =>
        {
            var area = Cv2.ContourArea(c);
            var perimeter = Cv2.ArcLength(c, true);
            var rect = Cv2.BoundingRect(c);

            return new Dictionary<string, object>
            {
                { "Id", index },
                { "Area", area },
                { "Perimeter", perimeter },
                { "X", rect.X },
                { "Y", rect.Y },
                { "Width", rect.Width },
                { "Height", rect.Height },
                { "PointCount", c.Length }
            };
        }).ToList();

        var contourPayload = filteredContours
            .Select(contour => contour.Select(point => new Position(point.X, point.Y)).ToList())
            .ToList();

        var hierarchyPayload = filteredHierarchy
            .Select((item, index) => new Dictionary<string, object>
            {
                { "Id", index },
                { "Next", item.Next },
                { "Previous", item.Previous },
                { "Child", item.Child },
                { "Parent", item.Parent }
            })
            .ToList();

        // P0: 使用ImageWrapper实现零拷贝输出
        var additionalData = new Dictionary<string, object>
        {
            { "ContourCount", filteredContours.Length },
            { "Contours", contourPayload },
            { "ContourSummaries", contourSummaries },
            { "Hierarchy", hierarchyPayload },
            { "ThresholdMode", thresholdMode },
            { "AppliedThreshold", appliedThreshold },
            { "ForegroundPixelCount", foregroundPixels },
            { "ForegroundRatio", foregroundRatio }
        };
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImg, additionalData)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var minArea = GetFloatParam(@operator, "MinArea", 100f);
        var maxArea = GetFloatParam(@operator, "MaxArea", 100000f);

        if (minArea < 0 || maxArea < 0)
        {
            return ValidationResult.Invalid("面积范围不能为负数");
        }

        if (minArea >= maxArea)
        {
            return ValidationResult.Invalid("最小面积必须小于最大面积");
        }

        var mode = GetStringParam(@operator, "Mode", "External").ToLower();
        var validModes = new[] { "external", "list", "tree", "flooded" };
        if (!validModes.Contains(mode))
        {
            return ValidationResult.Invalid($"不支持的轮廓模式: {mode}");
        }

        var thresholdType = GetStringParam(@operator, "ThresholdType", "Binary");
        var validThresholdTypes = new[] { "Binary", "BinaryInv" };
        if (!validThresholdTypes.Contains(thresholdType, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ThresholdType must be Binary or BinaryInv.");
        }

        var thresholdMode = GetStringParam(@operator, "ThresholdMode", "Manual");
        var validThresholdModes = new[] { "Manual", "Otsu", "AdaptiveMean", "AdaptiveGaussian", "InputBinary" };
        if (!validThresholdModes.Contains(thresholdMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ThresholdMode must be Manual, Otsu, AdaptiveMean, AdaptiveGaussian or InputBinary.");
        }

        return ValidationResult.Valid();
    }

    private static double ApplyThreshold(
        Mat gray,
        Mat binary,
        string thresholdMode,
        double threshold,
        double maxValue,
        ThresholdTypes thresholdType,
        int adaptiveBlockSize,
        double adaptiveC)
    {
        if (thresholdMode.Equals("InputBinary", StringComparison.OrdinalIgnoreCase))
        {
            Cv2.Threshold(gray, binary, 0, maxValue, thresholdType);
            return 0.0;
        }

        if (thresholdMode.Equals("Otsu", StringComparison.OrdinalIgnoreCase))
        {
            return Cv2.Threshold(gray, binary, 0, maxValue, thresholdType | ThresholdTypes.Otsu);
        }

        if (thresholdMode.Equals("AdaptiveMean", StringComparison.OrdinalIgnoreCase) ||
            thresholdMode.Equals("AdaptiveGaussian", StringComparison.OrdinalIgnoreCase))
        {
            var blockSize = adaptiveBlockSize % 2 == 0 ? adaptiveBlockSize + 1 : adaptiveBlockSize;
            blockSize = Math.Max(3, blockSize);
            var adaptiveMethod = thresholdMode.Equals("AdaptiveGaussian", StringComparison.OrdinalIgnoreCase)
                ? AdaptiveThresholdTypes.GaussianC
                : AdaptiveThresholdTypes.MeanC;
            var adaptiveThresholdType = thresholdType == ThresholdTypes.BinaryInv
                ? ThresholdTypes.BinaryInv
                : ThresholdTypes.Binary;
            Cv2.AdaptiveThreshold(gray, binary, maxValue, adaptiveMethod, adaptiveThresholdType, blockSize, adaptiveC);
            return double.NaN;
        }

        Cv2.Threshold(gray, binary, threshold, maxValue, thresholdType);
        return threshold;
    }

    private static HierarchyIndex RemapHierarchy(
        HierarchyIndex original,
        IReadOnlyDictionary<int, int> originalToFiltered)
    {
        return new HierarchyIndex(
            RemapHierarchyIndex(original.Next, originalToFiltered),
            RemapHierarchyIndex(original.Previous, originalToFiltered),
            RemapHierarchyIndex(original.Child, originalToFiltered),
            RemapHierarchyIndex(original.Parent, originalToFiltered));
    }

    private static int RemapHierarchyIndex(int originalIndex, IReadOnlyDictionary<int, int> originalToFiltered)
    {
        if (originalIndex < 0)
        {
            return -1;
        }

        return originalToFiltered.TryGetValue(originalIndex, out var filteredIndex)
            ? filteredIndex
            : -1;
    }
}
