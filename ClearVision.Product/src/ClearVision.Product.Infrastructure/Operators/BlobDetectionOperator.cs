// BlobDetectionOperator.cs
// Blob检测算子 - 检测图像中的连通区域
// 作者：蘅芜君

using System.Globalization;
using System.Runtime.InteropServices;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Blob检测算子 - 检测图像中的连通区域
/// </summary>
[OperatorMeta(
    DisplayName = "Blob分析",
    Description = "支持全局Otsu、局部动态阈值与分水岭粘连拆分的连通域检测及多维几何灰度特征过滤算子。",
    CategoryId = OperatorCategoryId.SegmentationAndRegion,
    IconName = "blob",
    Keywords = new[] { "连通域", "缺陷区域", "斑点", "面积提取", "缺陷分析", "Blob", "Connected components" },
    Version = "1.3.0"
)]
[AlgorithmInfo(
    Name = "多模式连通域特征分析与分水岭粘连拆分",
    CoreApi = "BlobSegmentation.ApplyOtsu / BlobAnalysisEngine.SegmentDynamicLocal -> SplitTouchingBlobsWatershed / Cv2.ConnectedComponentsWithStats -> Cv2.FindContours -> ComputeOrientedBoundingBox",
    ImplementationStrategy = "支持全局 Otsu、局部动态背景差分阈值或直通二值图分割，可选形态学开运算与 HSV 环绕色相掩膜过滤；通过 8 邻域连通域或基于欧氏距离场局部峰值的分水岭算法拆分粘连目标，逐目标提取外轮廓、孔洞欧拉数、旋转最小外接矩形（OBB）矩形度、多边形修正圆度、中心矩离心率与灰度统计，并执行阈值与 AST 表达式过滤。",
    TimeComplexity = "O(W*H + K*P)（K 为候选连通域数，P 为单目标轮廓及 ROI 像素规模）",
    TypicalLatency = "1080p 图像常规模式约 3~12 ms；开启局部动态阈值或分水岭粘连拆分时约 8~25 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "表面斑点、脏污、孔洞、颗粒计数及基于面积、圆度、旋转不变矩形度（OBB）与灰度均值的多维缺陷筛选。", "光照渐变不均场景下的局部动态阈值缺陷提取，以及轻微粘连颗粒的分水岭自动拆分计量。" },
    UnsuitableUseCases = new[] { "严重重叠遮挡且无明显距离场双峰内切半径差异的粘连目标分离（应改用实例分割模型）。", "仅需亚像素级几何边缘定位而无需闭合区域的精密尺寸测量（应改用亚像素边缘或卡尺算子）。" },
    KnownLimitations = new[] { "HSV 颜色过滤仅支持 8 位三通道或四通道彩色主图/同尺寸参考图。", "输出 Blobs 与 BlobFeatures 为特征字典集合，不可直接作为 Region 或轮廓点集接入区域布尔算子。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(BlobAnalysisEngine))]
[OperatorGenerationDependency(typeof(BlobSegmentation))]
[OperatorParameterRule("FeatureFilter", RequiredPolicy = OperatorParameterRequiredPolicy.Optional, ReasonCode = "BLOB_FEATURE_FILTER_OPTIONAL")]
[OperatorParameterRule("BgKernelSize", DisabledWhenAll = new[] { "SegmentationMode!=DynamicLocal" }, HiddenWhenAll = new[] { "SegmentationMode!=DynamicLocal" }, IgnoredWhenAll = new[] { "SegmentationMode!=DynamicLocal" }, ReasonCode = "BLOB_DYNAMIC_ONLY_IN_DYNAMIC_MODE")]
[OperatorParameterRule("DynamicOffset", DisabledWhenAll = new[] { "SegmentationMode!=DynamicLocal" }, HiddenWhenAll = new[] { "SegmentationMode!=DynamicLocal" }, IgnoredWhenAll = new[] { "SegmentationMode!=DynamicLocal" }, ReasonCode = "BLOB_DYNAMIC_ONLY_IN_DYNAMIC_MODE")]
[OperatorParameterRule("WatershedMinPeakDistance", DisabledWhenAll = new[] { "EnableWatershedSplit==false" }, HiddenWhenAll = new[] { "EnableWatershedSplit==false" }, IgnoredWhenAll = new[] { "EnableWatershedSplit==false" }, ReasonCode = "BLOB_WATERSHED_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("WatershedDistRatio", DisabledWhenAll = new[] { "EnableWatershedSplit==false" }, HiddenWhenAll = new[] { "EnableWatershedSplit==false" }, IgnoredWhenAll = new[] { "EnableWatershedSplit==false" }, ReasonCode = "BLOB_WATERSHED_ONLY_WHEN_ENABLED")]
[OperatorParameterRule("HueLow", DisabledWhenAll = new[] { "EnableColorFilter==false" }, HiddenWhenAll = new[] { "EnableColorFilter==false" }, IgnoredWhenAll = new[] { "EnableColorFilter==false" }, ReasonCode = "BLOB_HSV_ONLY_WITH_COLOR_FILTER")]
[OperatorParameterRule("HueHigh", DisabledWhenAll = new[] { "EnableColorFilter==false" }, HiddenWhenAll = new[] { "EnableColorFilter==false" }, IgnoredWhenAll = new[] { "EnableColorFilter==false" }, ReasonCode = "BLOB_HSV_ONLY_WITH_COLOR_FILTER")]
[OperatorParameterRule("SatLow", DisabledWhenAll = new[] { "EnableColorFilter==false" }, HiddenWhenAll = new[] { "EnableColorFilter==false" }, IgnoredWhenAll = new[] { "EnableColorFilter==false" }, ReasonCode = "BLOB_HSV_ONLY_WITH_COLOR_FILTER")]
[OperatorParameterRule("SatHigh", DisabledWhenAll = new[] { "EnableColorFilter==false" }, HiddenWhenAll = new[] { "EnableColorFilter==false" }, IgnoredWhenAll = new[] { "EnableColorFilter==false" }, ReasonCode = "BLOB_HSV_ONLY_WITH_COLOR_FILTER")]
[OperatorParameterRule("ValLow", DisabledWhenAll = new[] { "EnableColorFilter==false" }, HiddenWhenAll = new[] { "EnableColorFilter==false" }, IgnoredWhenAll = new[] { "EnableColorFilter==false" }, ReasonCode = "BLOB_HSV_ONLY_WITH_COLOR_FILTER")]
[OperatorParameterRule("ValHigh", DisabledWhenAll = new[] { "EnableColorFilter==false" }, HiddenWhenAll = new[] { "EnableColorFilter==false" }, IgnoredWhenAll = new[] { "EnableColorFilter==false" }, ReasonCode = "BLOB_HSV_ONLY_WITH_COLOR_FILTER")]
[InputPort("Image", "二值图像", PortDataType.Image, IsRequired = true, Description = "用于连通域分析的二值图或可自动阈值化的灰度图。")]
[InputPort("SourceImage", "参考图像", PortDataType.Image, IsRequired = false, Description = "可选，作为标注底图，启用 HSV 颜色过滤时也作为颜色来源。")]
[OutputPort("Image", "标记图像", PortDataType.Image, Description = "绘制 Blob 边界与中心点的可视化图像。")]
[OutputPort("Blobs", "Blob结果列表", PortDataType.BlobList, Description = "兼容旧流程端口名的 Blob 结果字典列表，包含边界框、中心、面积及常用度量；不是 Contour 或 Region。")]
[OutputPort("BlobFeatures", "Blob详细特征", PortDataType.BlobFeatureList, Description = "稳定输出的 Blob 详细特征列表：关闭详细特征时为空列表；开启时 Area、Circularity、CenterX 等旧字段保留在条目顶层，并提供 Features 嵌套别名。不是轮廓或像素区域。")]
[OutputPort("BlobCount", "Blob数量", PortDataType.Integer, Description = "通过面积、形状与可选特征过滤后的 Blob 数量。")]
[OperatorParam("MinArea", "最小面积", "int", DefaultValue = 100, Min = 0, Description = "保留连通域的最小像素面积下限（像素²），小于该面积的噪点或细小斑块将被剔除。")]
[OperatorParam("MaxArea", "最大面积", "int", DefaultValue = 100000, Min = 0, Description = "保留连通域的最大像素面积上限（像素²，必须大于最小面积），超过该面积的大块背景或干扰区将被过滤。")]
[OperatorParam("Color", "目标颜色", "enum", DefaultValue = "White", Options = new[] { "White|白色", "Black|黑色" }, Description = "待提取目标相对于背景的明暗极性：白色提取高亮前景斑块，黑色提取暗色缺陷或字符。")]
[OperatorParam("SegmentationMode", "分割模式", "enum", DefaultValue = "Otsu", Options = new[] { "Otsu|全局Otsu", "DynamicLocal|局部动态阈值", "DirectBinary|直通二值图" }, Description = "Otsu 兼容默认全局分割；DynamicLocal 采用局部背景差分应对光照不均与良品误报；DirectBinary 直通上游已二值化掩码。")]
[OperatorParam("BgKernelSize", "背景核尺寸", "int", DefaultValue = 51, Min = 3, Max = 511, Description = "局部动态阈值估计背景的平滑窗口尺寸（像素）。")]
[OperatorParam("DynamicOffset", "动态阈值偏移", "double", DefaultValue = 15.0, Min = 0.0, Max = 255.0, Description = "前景与局部平滑背景的最小灰度温差。")]
[OperatorParam("MorphOpenSize", "形态学开运算尺寸", "int", DefaultValue = 0, Min = 0, Max = 31, Description = "可选椭圆结构元开运算核尺寸（0 为关闭，>=3 剔除孤立噪点与细毛刺）。")]
[OperatorParam("EnableWatershedSplit", "启用分水岭拆分", "bool", DefaultValue = false, Description = "基于精确欧氏距离变换与局部峰值种子的分水岭粘连目标拆分。")]
[OperatorParam("WatershedMinPeakDistance", "分水岭最小峰距", "int", DefaultValue = 15, Min = 3, Max = 255, Description = "粘连目标距离场峰值种子的最小空间间隔（像素）。")]
[OperatorParam("WatershedDistRatio", "分水岭峰高比例", "double", DefaultValue = 0.45, Min = 0.05, Max = 0.95, Description = "距离场峰值相对于该连通域最大内切半径的最小比例。")]
[OperatorParam("ExcludeBorderBlobs", "排除触边目标", "bool", DefaultValue = false, Description = "剔除触碰图像四周边框的截断残缺目标。")]
[OperatorParam("MinCircularity", "最小圆度", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最小圆度阈值（0~1，1 表示理想正圆），基于多边形逼近抑制锯齿后的 4π·Area/Perimeter² 计算，0 表示不限制。")]
[OperatorParam("MinConvexity", "最小凸度", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最小凸度阈值（0~1），定义为轮廓面积与凸包面积之比，用于剔除边缘严重凹陷或分叉的不规则区域。")]
[OperatorParam("MinInertiaRatio", "最小惯性比", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最小惯性比阈值（0~1），由二阶中心矩主轴特征值之比 λ2/λ1 计算，越接近 1 越趋近各向同性圆形，越接近 0 越细长。")]
[OperatorParam("MinRectangularity", "最小矩形度", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最小轴对齐矩形度阈值（0~1），定义为轮廓面积与水平外接矩形面积之比，适合筛选无旋转的矩形目标。")]
[OperatorParam("MinOrientedRectangularity", "最小旋转矩形度", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "基于最小面积外接矩形（OBB）的旋转不变矩形度下限。")]
[OperatorParam("MinEccentricity", "最小离心率", "double", DefaultValue = 0.0, Min = 0.0, Max = 1.0, Description = "最小离心率阈值（0~1），定义为 sqrt(1 - 惯性比)，数值越大目标越狭长，适合筛选划痕或条状目标。")]
[OperatorParam("OutputDetailedFeatures", "输出详细特征", "bool", DefaultValue = false, Description = "是否填充 BlobFeatures 详细特征端口输出（关闭时输出空列表以节省字典分配开销，开启时附带顶层特征与 Features 嵌套字典）。")]
[OperatorParam("FeatureFilter", "特征过滤表达式", "string", DefaultValue = "", IsRequired = false, Description = "可选。支持 Area、ContourArea、Perimeter、Circularity、Convexity、Rectangularity、OrientedRectangularity、Angle、AspectRatio、MajorAxisLength、MinorAxisLength、Eccentricity、EulerNumber、MeanGray、GrayDeviation、Width、Height、X、Y、CenterX、CenterY、InertiaRatio、ConvexHullArea、HoleCount；示例：Area >= 100 && Circularity >= 0.8。留空不过滤。")]
[OperatorParam("EnableColorFilter", "启用颜色过滤", "bool", DefaultValue = false, Description = "启用HSV颜色范围预过滤")]
[OperatorParam("HueLow", "色相下限", "int", DefaultValue = 0, Min = 0, Max = 180, Description = "HSV 颜色预过滤的色相下限（0~180 对应 0°~360°；当色相下限大于上限时自动启用跨 0° 环绕区间匹配如红色）。")]
[OperatorParam("HueHigh", "色相上限", "int", DefaultValue = 180, Min = 0, Max = 180, Description = "HSV 颜色预过滤的色相上限（0~180 对应 0°~360°，内部钳位至 0~179；小于下限时匹配首尾两段色相并集）。")]
[OperatorParam("SatLow", "饱和度下限", "int", DefaultValue = 50, Min = 0, Max = 255, Description = "HSV 颜色预过滤的饱和度下限（0~255），提高该值可排除接近灰白的无彩色背景像素。")]
[OperatorParam("SatHigh", "饱和度上限", "int", DefaultValue = 255, Min = 0, Max = 255, Description = "HSV 颜色预过滤的饱和度上限（0~255），用于限定目标颜色的鲜艳度上限。")]
[OperatorParam("ValLow", "明度下限", "int", DefaultValue = 50, Min = 0, Max = 255, Description = "HSV 颜色预过滤的明度下限（0~255），提高该值可剔除过暗阴影像素。")]
[OperatorParam("ValHigh", "明度上限", "int", DefaultValue = 255, Min = 0, Max = 255, Description = "HSV 颜色预过滤的明度上限（0~255），降低该值可抑制镜面高光过曝像素。")]
public class BlobDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.BlobAnalysis;

    public BlobDetectionOperator(ILogger<BlobDetectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        ImageWrapper? sourceWrapper = null;
        TryGetInputImage(inputs, "SourceImage", out sourceWrapper);

        var minArea = GetFloatParam(@operator, "MinArea", 100f, min: 0);
        var maxArea = GetFloatParam(@operator, "MaxArea", 100000f, min: 0);
        var color = GetStringParam(@operator, "Color", "White");
        var segmentationMode = GetStringParam(@operator, "SegmentationMode", "Otsu");
        var bgKernelSize = GetIntParam(@operator, "BgKernelSize", 51, min: 3, max: 511);
        var dynamicOffset = GetDoubleParam(@operator, "DynamicOffset", 15.0, min: 0.0, max: 255.0);
        var morphOpenSize = GetIntParam(@operator, "MorphOpenSize", 0, min: 0, max: 31);
        var enableWatershedSplit = GetBoolParam(@operator, "EnableWatershedSplit", false);
        var watershedMinPeakDistance = GetIntParam(@operator, "WatershedMinPeakDistance", 15, min: 3, max: 255);
        var watershedDistRatio = GetDoubleParam(@operator, "WatershedDistRatio", 0.45, min: 0.05, max: 0.95);
        var excludeBorderBlobs = GetBoolParam(@operator, "ExcludeBorderBlobs", false);
        var minCircularity = GetDoubleParam(@operator, "MinCircularity", 0.0, min: 0, max: 1.0);
        var minConvexity = GetDoubleParam(@operator, "MinConvexity", 0.0, min: 0, max: 1.0);
        var minInertiaRatio = GetDoubleParam(@operator, "MinInertiaRatio", 0.0, min: 0, max: 1.0);
        var minRectangularity = GetDoubleParam(@operator, "MinRectangularity", 0.0, min: 0, max: 1.0);
        var minOrientedRectangularity = GetDoubleParam(@operator, "MinOrientedRectangularity", 0.0, min: 0, max: 1.0);
        var minEccentricity = GetDoubleParam(@operator, "MinEccentricity", 0.0, min: 0, max: 1.0);
        var outputDetailedFeatures = GetBoolParam(@operator, "OutputDetailedFeatures", false);
        var featureFilter = GetStringParam(@operator, "FeatureFilter", string.Empty);
        var enableColorFilter = GetBoolParam(@operator, "EnableColorFilter", false);
        var hueLow = GetIntParam(@operator, "HueLow", 0, 0, 180);
        var hueHigh = GetIntParam(@operator, "HueHigh", 180, 0, 180);
        var satLow = GetIntParam(@operator, "SatLow", 50, 0, 255);
        var satHigh = GetIntParam(@operator, "SatHigh", 255, 0, 255);
        var valLow = GetIntParam(@operator, "ValLow", 50, 0, 255);
        var valHigh = GetIntParam(@operator, "ValHigh", 255, 0, 255);

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        CompiledFeatureFilter? compiledFeatureFilter = null;
        if (!string.IsNullOrWhiteSpace(featureFilter) &&
            !TryCompileFeatureFilter(featureFilter, out compiledFeatureFilter, out var compileError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(FormatFeatureFilterError(compileError)));
        }

        var sourceMat = sourceWrapper?.GetMat() ?? src;
        if (enableColorFilter)
        {
            if (sourceMat.Empty() || (sourceMat.Type() != MatType.CV_8UC3 && sourceMat.Type() != MatType.CV_8UC4))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("HSV 颜色过滤需要 8 位彩色图像。请使用彩色主图或连接彩色参考图。"));
            }

            if (sourceMat.Size() != src.Size())
            {
                return Task.FromResult(OperatorExecutionOutput.Failure("HSV 颜色过滤要求参考图与主图尺寸一致。"));
            }
        }

        if (sourceMat.Empty())
        {
            sourceMat = src;
        }

        Mat? graySource = null;
        Mat? colorMask = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!sourceMat.Empty())
            {
                graySource = new Mat();
                ConvertToGrayPreserveDepth(sourceMat, graySource);
            }

            using var gray = new Mat();
            ConvertToGrayPreserveDepth(src, gray);

            var detectDarkObjects = color.Equals("Black", StringComparison.OrdinalIgnoreCase);
            using var binary = new Mat();
            if (segmentationMode.Equals("DynamicLocal", StringComparison.OrdinalIgnoreCase))
            {
                using var gray8U = EnsureGray8U(gray);
                var grayBytes = CopyMatToFlatByteArray(gray8U);
                var segmented = BlobAnalysisEngine.SegmentDynamicLocal(
                    grayBytes,
                    gray.Cols,
                    gray.Rows,
                    bgKernelSize,
                    dynamicOffset,
                    detectDarkObjects,
                    cancellationToken);
                CopyFlatByteArrayToMat(segmented, gray.Cols, gray.Rows, binary);
            }
            else if (segmentationMode.Equals("DirectBinary", StringComparison.OrdinalIgnoreCase))
            {
                using var gray8U = EnsureGray8U(gray);
                var grayBytes = CopyMatToFlatByteArray(gray8U);
                var segmented = BlobAnalysisEngine.SegmentDirectBinary(
                    grayBytes,
                    gray.Cols,
                    gray.Rows,
                    detectDarkObjects);
                CopyFlatByteArrayToMat(segmented, gray.Cols, gray.Rows, binary);
            }
            else
            {
                BlobSegmentation.ApplyOtsu(gray, binary, detectDarkObjects);
            }

            if (morphOpenSize >= 3)
            {
                var k = morphOpenSize | 1;
                using var element = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(k, k));
                Cv2.MorphologyEx(binary, binary, MorphTypes.Open, element);
            }

            if (enableColorFilter)
            {
                colorMask = ApplyColorFilter(sourceMat, hueLow, hueHigh, satLow, satHigh, valLow, valHigh);
                Cv2.BitwiseAnd(binary, colorMask, binary);
            }

            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            int labelCount;
            ComponentSummary[]? watershedSummaries = null;

            if (enableWatershedSplit)
            {
                var binaryBytes = CopyMatToFlatByteArray(binary);
                var (wsLabels, wsCount) = BlobAnalysisEngine.SplitTouchingBlobsWatershed(
                    binaryBytes,
                    binary.Cols,
                    binary.Rows,
                    watershedMinPeakDistance,
                    watershedDistRatio,
                    cancellationToken);
                CopyFlatIntArrayToMat(wsLabels, binary.Cols, binary.Rows, labels);
                watershedSummaries = BuildWatershedSummaries(wsLabels, binary.Cols, binary.Rows, wsCount);
                labelCount = wsCount + 1;
            }
            else
            {
                labelCount = Cv2.ConnectedComponentsWithStats(
                    binary,
                    labels,
                    stats,
                    centroids,
                    PixelConnectivity.Connectivity8,
                    MatType.CV_32S);
            }

            var resultImage = new Mat();
            if (sourceMat!.Channels() == 1)
            {
                Cv2.CvtColor(sourceMat, resultImage, ColorConversionCodes.GRAY2BGR);
            }
            else if (sourceMat.Channels() == 4)
            {
                Cv2.CvtColor(sourceMat, resultImage, ColorConversionCodes.BGRA2BGR);
            }
            else
            {
                sourceMat.CopyTo(resultImage);
            }

            var blobs = new List<Dictionary<string, object>>();
            var blobFeatures = new List<Dictionary<string, object>>();
            var nextId = 1;
            string? filterError = null;

            for (var label = 1; label < labelCount; label++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int area;
                int left;
                int top;
                int width;
                int height;
                double centerX;
                double centerY;

                if (watershedSummaries != null)
                {
                    var summary = watershedSummaries[label];
                    area = summary.Area;
                    left = summary.Left;
                    top = summary.Top;
                    width = summary.Width;
                    height = summary.Height;
                    centerX = summary.CenterX;
                    centerY = summary.CenterY;
                }
                else
                {
                    area = stats.At<int>(label, (int)ConnectedComponentsTypes.Area);
                    left = stats.At<int>(label, (int)ConnectedComponentsTypes.Left);
                    top = stats.At<int>(label, (int)ConnectedComponentsTypes.Top);
                    width = stats.At<int>(label, (int)ConnectedComponentsTypes.Width);
                    height = stats.At<int>(label, (int)ConnectedComponentsTypes.Height);
                    centerX = centroids.At<double>(label, 0);
                    centerY = centroids.At<double>(label, 1);
                }

                if (area < minArea || area > maxArea || width <= 0 || height <= 0)
                {
                    continue;
                }

                if (excludeBorderBlobs &&
                    BlobAnalysisEngine.TouchesImageBorder(left, top, width, height, binary.Cols, binary.Rows))
                {
                    continue;
                }

                var rect = new Rect(left, top, width, height);

                using var labelRoi = new Mat(labels, rect);
                using var mask = new Mat();
                Cv2.Compare(labelRoi, label, mask, CmpType.EQ);

                Cv2.FindContours(mask, out Point[][] contours, out HierarchyIndex[] hierarchy, RetrievalModes.CComp, ContourApproximationModes.ApproxSimple);
                if (contours.Length == 0)
                {
                    continue;
                }

                var externalIndex = FindExternalContourIndex(hierarchy);
                if (externalIndex < 0 || externalIndex >= contours.Length)
                {
                    externalIndex = 0;
                }

                var contour = contours[externalIndex];
                if (contour.Length < 3)
                {
                    continue;
                }

                var perimeter = Math.Max(1e-6, Cv2.ArcLength(contour, true));
                var contourArea = Math.Abs(Cv2.ContourArea(contour));
                var hull = Cv2.ConvexHull(contour);
                var hullArea = hull.Length >= 3 ? Math.Abs(Cv2.ContourArea(hull)) : 0.0;
                var convexity = hullArea > 0 ? contourArea / hullArea : 0.0;

                var rectArea = (double)width * height;
                var rectangularity = rectArea > 0 ? contourArea / rectArea : 0.0;

                var contourCoords = new (double X, double Y)[contour.Length];
                for (var idx = 0; idx < contour.Length; idx++)
                {
                    contourCoords[idx] = (contour[idx].X + rect.X, contour[idx].Y + rect.Y);
                }

                var obb = BlobAnalysisEngine.ComputeOrientedBoundingBox(contourCoords, area);
                var circularity = ComputeCircularity(contour, contourArea, perimeter);

                var moments = Cv2.Moments(mask, true);
                var (eccentricity, inertiaRatio) = ComputeEccentricityAndInertia(moments);

                var holeCount = CountHoles(hierarchy, externalIndex);
                var eulerNumber = 1 - holeCount;

                var meanGray = 0.0;
                var grayDeviation = 0.0;
                if (graySource != null && !graySource.Empty() &&
                    rect.X >= 0 && rect.Y >= 0 &&
                    rect.X + rect.Width <= graySource.Width &&
                    rect.Y + rect.Height <= graySource.Height)
                {
                    using var grayRoi = new Mat(graySource, rect);
                    Cv2.MeanStdDev(grayRoi, out Scalar mean, out Scalar stddev, mask);
                    meanGray = mean.Val0;
                    grayDeviation = stddev.Val0;
                }

                if (minCircularity > 0 && circularity < minCircularity)
                {
                    continue;
                }

                if (minConvexity > 0 && convexity < minConvexity)
                {
                    continue;
                }

                if (minInertiaRatio > 0 && inertiaRatio < minInertiaRatio)
                {
                    continue;
                }

                if (minRectangularity > 0 && rectangularity < minRectangularity)
                {
                    continue;
                }

                if (minOrientedRectangularity > 0 && obb.OrientedRectangularity < minOrientedRectangularity)
                {
                    continue;
                }

                if (minEccentricity > 0 && eccentricity < minEccentricity)
                {
                    continue;
                }

                var featureValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Area"] = area,
                    ["ContourArea"] = contourArea,
                    ["Perimeter"] = perimeter,
                    ["Circularity"] = circularity,
                    ["Convexity"] = convexity,
                    ["Rectangularity"] = rectangularity,
                    ["OrientedRectangularity"] = obb.OrientedRectangularity,
                    ["Angle"] = obb.AngleDegrees,
                    ["AspectRatio"] = obb.AspectRatio,
                    ["MajorAxisLength"] = obb.MajorLength,
                    ["MinorAxisLength"] = obb.MinorLength,
                    ["Eccentricity"] = eccentricity,
                    ["EulerNumber"] = eulerNumber,
                    ["MeanGray"] = meanGray,
                    ["GrayDeviation"] = grayDeviation,
                    ["Width"] = width,
                    ["Height"] = height,
                    ["X"] = left,
                    ["Y"] = top,
                    ["CenterX"] = centerX,
                    ["CenterY"] = centerY,
                    ["InertiaRatio"] = inertiaRatio,
                    ["ConvexHullArea"] = hullArea,
                    ["HoleCount"] = holeCount
                };

                if (compiledFeatureFilter != null)
                {
                    if (!compiledFeatureFilter.TryEvaluate(featureValues, out var passed, out var errorMessage))
                    {
                        filterError = errorMessage;
                        break;
                    }

                    if (!passed)
                    {
                        continue;
                    }
                }

                var blobId = nextId++;
                var blobInfo = new Dictionary<string, object>
                {
                    { "Id", blobId },
                    { "Area", area },
                    { "ContourArea", contourArea },
                    { "Perimeter", perimeter },
                    { "Circularity", circularity },
                    { "Convexity", convexity },
                    { "Rectangularity", rectangularity },
                    { "OrientedRectangularity", obb.OrientedRectangularity },
                    { "Angle", obb.AngleDegrees },
                    { "AspectRatio", obb.AspectRatio },
                    { "MajorAxisLength", obb.MajorLength },
                    { "MinorAxisLength", obb.MinorLength },
                    { "Eccentricity", eccentricity },
                    { "EulerNumber", eulerNumber },
                    { "MeanGray", meanGray },
                    { "GrayDeviation", grayDeviation },
                    { "X", left },
                    { "Y", top },
                    { "Width", width },
                    { "Height", height },
                    { "CenterX", centerX },
                    { "CenterY", centerY },
                    { "InertiaRatio", inertiaRatio },
                    { "ConvexHullArea", hullArea },
                    { "HoleCount", holeCount }
                };

                blobs.Add(blobInfo);

                if (outputDetailedFeatures)
                {
                    var legacyCompatibleFeature = new Dictionary<string, object>(blobInfo, StringComparer.OrdinalIgnoreCase)
                    {
                        ["BlobId"] = blobId,
                        ["Features"] = featureValues.ToDictionary(
                            pair => pair.Key,
                            pair => (object)pair.Value,
                            StringComparer.OrdinalIgnoreCase)
                    };

                    blobFeatures.Add(legacyCompatibleFeature);
                }

                var offsetContour = contour.Select(p => new Point(p.X + rect.X, p.Y + rect.Y)).ToArray();
                Cv2.DrawContours(resultImage, new[] { offsetContour }, -1, new Scalar(0, 255, 0), 2);
                Cv2.Circle(resultImage, (int)Math.Round(centerX), (int)Math.Round(centerY), 3, new Scalar(0, 255, 0), -1);
            }

            if (!string.IsNullOrWhiteSpace(filterError))
            {
                resultImage.Dispose();
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    FormatFeatureFilterError(filterError)));
            }

            var additionalData = new Dictionary<string, object>
            {
                { "BlobCount", blobs.Count },
                { "Blobs", blobs },
                { "BlobFeatures", blobFeatures }
            };

            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(resultImage, additionalData)));
        }
        finally
        {
            graySource?.Dispose();
            colorMask?.Dispose();
        }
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

        var color = GetStringParam(@operator, "Color", "White");
        var validColors = new[] { "White", "Black" };
        if (!validColors.Contains(color, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("Color must be White or Black.");
        }

        var segmentationMode = GetStringParam(@operator, "SegmentationMode", "Otsu");
        var validModes = new[] { "Otsu", "DynamicLocal", "DirectBinary" };
        if (!validModes.Contains(segmentationMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid($"SegmentationMode must be one of: {string.Join(", ", validModes)}");
        }

        var bgKernelSize = GetIntParam(@operator, "BgKernelSize", 51);
        if (bgKernelSize < 3 || bgKernelSize > 511)
        {
            return ValidationResult.Invalid("BgKernelSize must be between 3 and 511.");
        }

        var dynamicOffset = GetDoubleParam(@operator, "DynamicOffset", 15.0);
        if (dynamicOffset < 0.0 || dynamicOffset > 255.0)
        {
            return ValidationResult.Invalid("DynamicOffset must be between 0 and 255.");
        }

        var morphOpenSize = GetIntParam(@operator, "MorphOpenSize", 0);
        if (morphOpenSize < 0 || morphOpenSize > 31)
        {
            return ValidationResult.Invalid("MorphOpenSize must be between 0 and 31.");
        }

        var watershedMinPeakDistance = GetIntParam(@operator, "WatershedMinPeakDistance", 15);
        if (watershedMinPeakDistance < 3 || watershedMinPeakDistance > 255)
        {
            return ValidationResult.Invalid("WatershedMinPeakDistance must be between 3 and 255.");
        }

        var watershedDistRatio = GetDoubleParam(@operator, "WatershedDistRatio", 0.45);
        if (watershedDistRatio < 0.05 || watershedDistRatio > 0.95)
        {
            return ValidationResult.Invalid("WatershedDistRatio must be between 0.05 and 0.95.");
        }

        var minOrientedRect = GetDoubleParam(@operator, "MinOrientedRectangularity", 0.0);
        if (minOrientedRect < 0.0 || minOrientedRect > 1.0)
        {
            return ValidationResult.Invalid("MinOrientedRectangularity must be between 0 and 1.");
        }

        var featureFilter = GetStringParam(@operator, "FeatureFilter", string.Empty);
        if (!string.IsNullOrWhiteSpace(featureFilter) &&
            !TryCompileFeatureFilter(featureFilter, out _, out var compileError))
        {
            return ValidationResult.Invalid(FormatFeatureFilterError(compileError));
        }

        return ValidationResult.Valid();
    }

    private static void ConvertToGrayPreserveDepth(Mat src, Mat dst)
    {
        if (src.Channels() == 4)
        {
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGRA2GRAY);
        }
        else if (src.Channels() > 1)
        {
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGR2GRAY);
        }
        else
        {
            src.CopyTo(dst);
        }
    }

    private static Mat EnsureGray8U(Mat gray)
    {
        if (gray.Depth() == MatType.CV_8U)
        {
            return gray.Clone();
        }

        Cv2.MinMaxLoc(gray, out double min, out double max);
        var dst = new Mat();
        if (max > min && (min < 0.0 || max > 255.0))
        {
            var alpha = 255.0 / (max - min);
            var beta = -min * alpha;
            gray.ConvertTo(dst, MatType.CV_8U, alpha, beta);
        }
        else
        {
            gray.ConvertTo(dst, MatType.CV_8U);
        }

        return dst;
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

        var stepBytes = mat.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = IntPtr.Add(mat.Data, (int)(y * stepBytes));
            Marshal.Copy(rowPtr, buffer, y * width, width);
        }

        return buffer;
    }

    private static void CopyFlatByteArrayToMat(byte[] buffer, int width, int height, Mat dst)
    {
        dst.Create(height, width, MatType.CV_8UC1);
        if (dst.IsContinuous())
        {
            Marshal.Copy(buffer, 0, dst.Data, buffer.Length);
            return;
        }

        var stepBytes = dst.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = IntPtr.Add(dst.Data, (int)(y * stepBytes));
            Marshal.Copy(buffer, y * width, rowPtr, width);
        }
    }

    private static void CopyFlatIntArrayToMat(int[] buffer, int width, int height, Mat dst)
    {
        dst.Create(height, width, MatType.CV_32SC1);
        if (dst.IsContinuous())
        {
            Marshal.Copy(buffer, 0, dst.Data, buffer.Length);
            return;
        }

        var stepBytes = dst.Step();
        for (var y = 0; y < height; y++)
        {
            var rowPtr = IntPtr.Add(dst.Data, (int)(y * stepBytes));
            Marshal.Copy(buffer, y * width, rowPtr, width);
        }
    }

    private static ComponentSummary[] BuildWatershedSummaries(int[] labels, int width, int height, int maxLabel)
    {
        var summaries = new ComponentSummary[maxLabel + 1];
        for (var i = 1; i <= maxLabel; i++)
        {
            summaries[i].MinX = int.MaxValue;
            summaries[i].MinY = int.MaxValue;
            summaries[i].MaxX = int.MinValue;
            summaries[i].MaxY = int.MinValue;
        }

        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var lbl = labels[row + x];
                if (lbl <= 0 || lbl > maxLabel)
                {
                    continue;
                }

                ref var s = ref summaries[lbl];
                s.Area++;
                s.SumX += x;
                s.SumY += y;
                if (x < s.MinX) s.MinX = x;
                if (x > s.MaxX) s.MaxX = x;
                if (y < s.MinY) s.MinY = y;
                if (y > s.MaxY) s.MaxY = y;
            }
        }

        return summaries;
    }

    private struct ComponentSummary
    {
        public int Area;
        public long SumX;
        public long SumY;
        public int MinX;
        public int MinY;
        public int MaxX;
        public int MaxY;

        public readonly int Left => Area > 0 ? MinX : 0;
        public readonly int Top => Area > 0 ? MinY : 0;
        public readonly int Width => Area > 0 ? (MaxX - MinX + 1) : 0;
        public readonly int Height => Area > 0 ? (MaxY - MinY + 1) : 0;
        public readonly double CenterX => Area > 0 ? (double)SumX / Area : 0.0;
        public readonly double CenterY => Area > 0 ? (double)SumY / Area : 0.0;
    }

    private static (double eccentricity, double inertiaRatio) ComputeEccentricityAndInertia(Moments moments)
    {
        var m00 = moments.M00;
        if (m00 <= 0)
        {
            return (0, 0);
        }

        var a = moments.Mu20 / m00;
        var b = 2 * moments.Mu11 / m00;
        var c = moments.Mu02 / m00;
        var temp = Math.Sqrt(Math.Max(0, (a - c) * (a - c) + b * b));

        var lambda1 = (a + c + temp) / 2.0;
        var lambda2 = (a + c - temp) / 2.0;

        if (lambda1 <= 1e-12)
        {
            return (0, 0);
        }

        var inertiaRatio = lambda2 / lambda1;
        if (inertiaRatio < 0)
        {
            inertiaRatio = 0;
        }

        var eccentricity = Math.Sqrt(Math.Max(0, 1 - inertiaRatio));
        return (eccentricity, inertiaRatio);
    }

    private static int FindExternalContourIndex(HierarchyIndex[] hierarchy)
    {
        if (hierarchy == null || hierarchy.Length == 0)
        {
            return -1;
        }

        for (var i = 0; i < hierarchy.Length; i++)
        {
            if (hierarchy[i].Parent < 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static int CountHoles(HierarchyIndex[] hierarchy, int externalIndex)
    {
        if (hierarchy == null || hierarchy.Length == 0 || externalIndex < 0)
        {
            return 0;
        }

        var holes = 0;
        for (var i = 0; i < hierarchy.Length; i++)
        {
            if (hierarchy[i].Parent == externalIndex)
            {
                holes++;
            }
        }

        return holes;
    }

    private static double ComputeCircularity(Point[] contour, double contourArea, double contourPerimeter)
    {
        if (contourArea <= 0 || contourPerimeter <= 1e-12)
        {
            return 0.0;
        }

        try
        {
            // Raw circularity based on pixel contour is sensitive to rasterization.
            // We approximate the contour to suppress staircase artifacts and use the
            // simplified perimeter for a closer-to-analytic estimate.
            var perimeter = contourPerimeter;
            if (contour.Length >= 12)
            {
                var epsilon = Math.Max(1.0, contourPerimeter * 0.002);
                var approx = Cv2.ApproxPolyDP(contour, epsilon, true);
                if (approx.Length >= 3)
                {
                    perimeter = Math.Max(1e-6, Cv2.ArcLength(approx, true));
                }
            }

            var circularity = 4 * Math.PI * contourArea / (perimeter * perimeter);

            if (double.IsNaN(circularity) || double.IsInfinity(circularity))
            {
                return 0.0;
            }

            return Math.Clamp(circularity, 0.0, 1.0);
        }
        catch
        {
            var circularity = 4 * Math.PI * contourArea / (contourPerimeter * contourPerimeter);
            if (double.IsNaN(circularity) || double.IsInfinity(circularity))
            {
                return 0.0;
            }

            return Math.Clamp(circularity, 0.0, 1.0);
        }
    }

    private static readonly IReadOnlySet<string> FeatureFilterFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Area",
        "ContourArea",
        "Perimeter",
        "Circularity",
        "Convexity",
        "Rectangularity",
        "OrientedRectangularity",
        "Angle",
        "AspectRatio",
        "MajorAxisLength",
        "MinorAxisLength",
        "Eccentricity",
        "EulerNumber",
        "MeanGray",
        "GrayDeviation",
        "Width",
        "Height",
        "X",
        "Y",
        "CenterX",
        "CenterY",
        "InertiaRatio",
        "ConvexHullArea",
        "HoleCount"
    };

    private static bool TryCompileFeatureFilter(
        string filter,
        out CompiledFeatureFilter? compiled,
        out string? errorMessage)
    {
        compiled = null;
        errorMessage = null;

        try
        {
            var parser = new FeatureFilterParser(filter, FeatureFilterFields);
            compiled = new CompiledFeatureFilter(parser.Parse());
            return true;
        }
        catch (FeatureFilterParseException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static string FormatFeatureFilterError(string? errorMessage)
    {
        return $"FeatureFilter 表达式无效：{errorMessage ?? "未知错误"}。支持字段：Area、Circularity、Convexity、Rectangularity、Eccentricity、MeanGray、Width、Height、CenterX、CenterY 等；示例：Area >= 100 && Circularity >= 0.8。";
    }

    private sealed class CompiledFeatureFilter
    {
        private readonly FeatureFilterNode _root;

        public CompiledFeatureFilter(FeatureFilterNode root)
        {
            _root = root;
        }

        public bool TryEvaluate(
            IReadOnlyDictionary<string, double> values,
            out bool passed,
            out string? errorMessage)
        {
            try
            {
                var result = _root.Evaluate(values);
                passed = Math.Abs(result) > 1e-12;
                errorMessage = null;
                return true;
            }
            catch (Exception ex)
            {
                passed = false;
                errorMessage = ex.Message;
                return false;
            }
        }
    }

    private abstract class FeatureFilterNode
    {
        public abstract double Evaluate(IReadOnlyDictionary<string, double> values);

        protected static double EnsureFinite(double value)
        {
            if (!double.IsFinite(value))
            {
                throw new InvalidOperationException("计算结果不是有限数");
            }

            return value;
        }

        protected static bool IsTrue(double value) => Math.Abs(value) > 1e-12;
    }

    private sealed class FeatureFilterLiteralNode : FeatureFilterNode
    {
        private readonly double _value;

        public FeatureFilterLiteralNode(double value)
        {
            _value = value;
        }

        public override double Evaluate(IReadOnlyDictionary<string, double> values) => _value;
    }

    private sealed class FeatureFilterFieldNode : FeatureFilterNode
    {
        private readonly string _name;

        public FeatureFilterFieldNode(string name)
        {
            _name = name;
        }

        public override double Evaluate(IReadOnlyDictionary<string, double> values)
        {
            if (!values.TryGetValue(_name, out var value))
            {
                throw new InvalidOperationException($"运行时缺少 FeatureFilter 字段：{_name}");
            }

            return value;
        }
    }

    private sealed class FeatureFilterUnaryNode : FeatureFilterNode
    {
        private readonly FeatureFilterUnaryOperator _operator;
        private readonly FeatureFilterNode _operand;

        public FeatureFilterUnaryNode(FeatureFilterUnaryOperator @operator, FeatureFilterNode operand)
        {
            _operator = @operator;
            _operand = operand;
        }

        public override double Evaluate(IReadOnlyDictionary<string, double> values)
        {
            var operand = _operand.Evaluate(values);
            return _operator switch
            {
                FeatureFilterUnaryOperator.Plus => operand,
                FeatureFilterUnaryOperator.Minus => EnsureFinite(-operand),
                FeatureFilterUnaryOperator.Not => IsTrue(operand) ? 0 : 1,
                _ => throw new InvalidOperationException("未知的一元运算符")
            };
        }
    }

    private sealed class FeatureFilterBinaryNode : FeatureFilterNode
    {
        private readonly FeatureFilterBinaryOperator _operator;
        private readonly FeatureFilterNode _left;
        private readonly FeatureFilterNode _right;

        public FeatureFilterBinaryNode(
            FeatureFilterBinaryOperator @operator,
            FeatureFilterNode left,
            FeatureFilterNode right)
        {
            _operator = @operator;
            _left = left;
            _right = right;
        }

        public override double Evaluate(IReadOnlyDictionary<string, double> values)
        {
            var left = _left.Evaluate(values);
            if (_operator == FeatureFilterBinaryOperator.And)
            {
                return IsTrue(left) && IsTrue(_right.Evaluate(values)) ? 1 : 0;
            }

            if (_operator == FeatureFilterBinaryOperator.Or)
            {
                return IsTrue(left) || IsTrue(_right.Evaluate(values)) ? 1 : 0;
            }

            var right = _right.Evaluate(values);
            return _operator switch
            {
                FeatureFilterBinaryOperator.Add => EnsureFinite(left + right),
                FeatureFilterBinaryOperator.Subtract => EnsureFinite(left - right),
                FeatureFilterBinaryOperator.Multiply => EnsureFinite(left * right),
                FeatureFilterBinaryOperator.Divide => right == 0
                    ? throw new InvalidOperationException("FeatureFilter 不允许除以零")
                    : EnsureFinite(left / right),
                FeatureFilterBinaryOperator.Modulo => right == 0
                    ? throw new InvalidOperationException("FeatureFilter 不允许对零取模")
                    : EnsureFinite(left % right),
                FeatureFilterBinaryOperator.Equal => NearlyEqual(left, right) ? 1 : 0,
                FeatureFilterBinaryOperator.NotEqual => NearlyEqual(left, right) ? 0 : 1,
                FeatureFilterBinaryOperator.Less => left < right ? 1 : 0,
                FeatureFilterBinaryOperator.LessOrEqual => left <= right ? 1 : 0,
                FeatureFilterBinaryOperator.Greater => left > right ? 1 : 0,
                FeatureFilterBinaryOperator.GreaterOrEqual => left >= right ? 1 : 0,
                _ => throw new InvalidOperationException("未知的二元运算符")
            };
        }

        private static bool NearlyEqual(double left, double right)
        {
            return Math.Abs(left - right) <= 1e-12;
        }
    }

    private enum FeatureFilterUnaryOperator
    {
        Plus,
        Minus,
        Not
    }

    private enum FeatureFilterBinaryOperator
    {
        And,
        Or,
        Add,
        Subtract,
        Multiply,
        Divide,
        Modulo,
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual
    }

    private sealed class FeatureFilterParser
    {
        private readonly FeatureFilterLexer _lexer;
        private readonly IReadOnlySet<string> _allowedFields;
        private FeatureFilterToken _current;

        public FeatureFilterParser(string expression, IReadOnlySet<string> allowedFields)
        {
            _lexer = new FeatureFilterLexer(expression);
            _allowedFields = allowedFields;
            _current = _lexer.Next();
        }

        public FeatureFilterNode Parse()
        {
            var expression = ParseOr();
            if (_current.Kind != FeatureFilterTokenKind.End)
            {
                throw Error($"表达式包含无法识别的内容“{_current.Text}”");
            }

            return expression;
        }

        private FeatureFilterNode ParseOr()
        {
            var left = ParseAnd();
            while (Match(FeatureFilterTokenKind.Or))
            {
                left = new FeatureFilterBinaryNode(FeatureFilterBinaryOperator.Or, left, ParseAnd());
            }

            return left;
        }

        private FeatureFilterNode ParseAnd()
        {
            var left = ParseComparison();
            while (Match(FeatureFilterTokenKind.And))
            {
                left = new FeatureFilterBinaryNode(FeatureFilterBinaryOperator.And, left, ParseComparison());
            }

            return left;
        }

        private FeatureFilterNode ParseComparison()
        {
            var left = ParseAdditive();
            if (!TryReadComparisonOperator(out var @operator))
            {
                return left;
            }

            var right = ParseAdditive();
            if (IsComparisonOperator(_current.Kind))
            {
                throw Error("FeatureFilter 每个表达式只允许一个比较运算符");
            }

            return new FeatureFilterBinaryNode(@operator, left, right);
        }

        private FeatureFilterNode ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (_current.Kind is FeatureFilterTokenKind.Plus or FeatureFilterTokenKind.Minus)
            {
                var @operator = _current.Kind == FeatureFilterTokenKind.Plus
                    ? FeatureFilterBinaryOperator.Add
                    : FeatureFilterBinaryOperator.Subtract;
                Advance();
                left = new FeatureFilterBinaryNode(@operator, left, ParseMultiplicative());
            }

            return left;
        }

        private FeatureFilterNode ParseMultiplicative()
        {
            var left = ParseUnary();
            while (_current.Kind is FeatureFilterTokenKind.Star or FeatureFilterTokenKind.Slash or FeatureFilterTokenKind.Percent)
            {
                var @operator = _current.Kind switch
                {
                    FeatureFilterTokenKind.Star => FeatureFilterBinaryOperator.Multiply,
                    FeatureFilterTokenKind.Slash => FeatureFilterBinaryOperator.Divide,
                    _ => FeatureFilterBinaryOperator.Modulo
                };
                Advance();
                left = new FeatureFilterBinaryNode(@operator, left, ParseUnary());
            }

            return left;
        }

        private FeatureFilterNode ParseUnary()
        {
            if (_current.Kind is FeatureFilterTokenKind.Plus or FeatureFilterTokenKind.Minus or FeatureFilterTokenKind.Not)
            {
                var @operator = _current.Kind switch
                {
                    FeatureFilterTokenKind.Plus => FeatureFilterUnaryOperator.Plus,
                    FeatureFilterTokenKind.Minus => FeatureFilterUnaryOperator.Minus,
                    _ => FeatureFilterUnaryOperator.Not
                };
                Advance();
                return new FeatureFilterUnaryNode(@operator, ParseUnary());
            }

            return ParsePrimary();
        }

        private FeatureFilterNode ParsePrimary()
        {
            var token = _current;
            switch (token.Kind)
            {
                case FeatureFilterTokenKind.Number:
                    Advance();
                    return new FeatureFilterLiteralNode(token.Number);
                case FeatureFilterTokenKind.True:
                    Advance();
                    return new FeatureFilterLiteralNode(1);
                case FeatureFilterTokenKind.False:
                    Advance();
                    return new FeatureFilterLiteralNode(0);
                case FeatureFilterTokenKind.Identifier:
                    Advance();
                    if (!_allowedFields.Contains(token.Text))
                    {
                        throw Error($"未知 FeatureFilter 字段“{token.Text}”");
                    }

                    return new FeatureFilterFieldNode(token.Text);
                case FeatureFilterTokenKind.LeftParen:
                    Advance();
                    var nested = ParseOr();
                    Expect(FeatureFilterTokenKind.RightParen, "缺少右括号“)”");
                    return nested;
                case FeatureFilterTokenKind.End:
                    throw Error("表达式意外结束");
                default:
                    throw Error($"此处需要字段、数字或括号，实际为“{token.Text}”");
            }
        }

        private bool TryReadComparisonOperator(out FeatureFilterBinaryOperator @operator)
        {
            @operator = default;
            @operator = _current.Kind switch
            {
                FeatureFilterTokenKind.Equal => FeatureFilterBinaryOperator.Equal,
                FeatureFilterTokenKind.NotEqual => FeatureFilterBinaryOperator.NotEqual,
                FeatureFilterTokenKind.Less => FeatureFilterBinaryOperator.Less,
                FeatureFilterTokenKind.LessOrEqual => FeatureFilterBinaryOperator.LessOrEqual,
                FeatureFilterTokenKind.Greater => FeatureFilterBinaryOperator.Greater,
                FeatureFilterTokenKind.GreaterOrEqual => FeatureFilterBinaryOperator.GreaterOrEqual,
                _ => default
            };

            if (!IsComparisonOperator(_current.Kind))
            {
                return false;
            }

            Advance();
            return true;
        }

        private static bool IsComparisonOperator(FeatureFilterTokenKind kind)
        {
            return kind is FeatureFilterTokenKind.Equal or
                FeatureFilterTokenKind.NotEqual or
                FeatureFilterTokenKind.Less or
                FeatureFilterTokenKind.LessOrEqual or
                FeatureFilterTokenKind.Greater or
                FeatureFilterTokenKind.GreaterOrEqual;
        }

        private bool Match(FeatureFilterTokenKind kind)
        {
            if (_current.Kind != kind)
            {
                return false;
            }

            Advance();
            return true;
        }

        private void Expect(FeatureFilterTokenKind kind, string message)
        {
            if (!Match(kind))
            {
                throw Error(message);
            }
        }

        private void Advance()
        {
            _current = _lexer.Next();
        }

        private FeatureFilterParseException Error(string message)
        {
            return new FeatureFilterParseException($"{message}（位置 {_current.Position}）");
        }
    }

    private sealed class FeatureFilterLexer
    {
        private readonly string _expression;
        private int _position;

        public FeatureFilterLexer(string expression)
        {
            _expression = expression;
        }

        public FeatureFilterToken Next()
        {
            SkipWhitespace();
            if (_position >= _expression.Length)
            {
                return new FeatureFilterToken(FeatureFilterTokenKind.End, string.Empty, 0, _position);
            }

            var start = _position;
            var current = _expression[_position];
            if (char.IsDigit(current) || (current == '.' && _position + 1 < _expression.Length && char.IsDigit(_expression[_position + 1])))
            {
                return ReadNumber(start);
            }

            if (char.IsLetter(current) || current == '_')
            {
                return ReadIdentifier(start);
            }

            _position++;
            return current switch
            {
                '(' => new FeatureFilterToken(FeatureFilterTokenKind.LeftParen, "(", 0, start),
                ')' => new FeatureFilterToken(FeatureFilterTokenKind.RightParen, ")", 0, start),
                '+' => new FeatureFilterToken(FeatureFilterTokenKind.Plus, "+", 0, start),
                '-' => new FeatureFilterToken(FeatureFilterTokenKind.Minus, "-", 0, start),
                '*' => new FeatureFilterToken(FeatureFilterTokenKind.Star, "*", 0, start),
                '/' => new FeatureFilterToken(FeatureFilterTokenKind.Slash, "/", 0, start),
                '%' => new FeatureFilterToken(FeatureFilterTokenKind.Percent, "%", 0, start),
                '&' when ConsumeIf('&') => new FeatureFilterToken(FeatureFilterTokenKind.And, "&&", 0, start),
                '|' when ConsumeIf('|') => new FeatureFilterToken(FeatureFilterTokenKind.Or, "||", 0, start),
                '=' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.Equal, "==", 0, start),
                '=' => new FeatureFilterToken(FeatureFilterTokenKind.Equal, "=", 0, start),
                '!' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.NotEqual, "!=", 0, start),
                '!' => new FeatureFilterToken(FeatureFilterTokenKind.Not, "!", 0, start),
                '<' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.LessOrEqual, "<=", 0, start),
                '<' when ConsumeIf('>') => new FeatureFilterToken(FeatureFilterTokenKind.NotEqual, "<>", 0, start),
                '<' => new FeatureFilterToken(FeatureFilterTokenKind.Less, "<", 0, start),
                '>' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.GreaterOrEqual, ">=", 0, start),
                '>' => new FeatureFilterToken(FeatureFilterTokenKind.Greater, ">", 0, start),
                '&' => throw Error("单独的“&”无效，请使用“&&”"),
                '|' => throw Error("单独的“|”无效，请使用“||”"),
                _ => throw Error($"无法识别字符“{current}”")
            };
        }

        private FeatureFilterToken ReadNumber(int start)
        {
            while (_position < _expression.Length && (char.IsDigit(_expression[_position]) || _expression[_position] == '.'))
            {
                _position++;
            }

            if (_position < _expression.Length && (_expression[_position] == 'e' || _expression[_position] == 'E'))
            {
                _position++;
                if (_position < _expression.Length && (_expression[_position] == '+' || _expression[_position] == '-'))
                {
                    _position++;
                }

                var exponentStart = _position;
                while (_position < _expression.Length && char.IsDigit(_expression[_position]))
                {
                    _position++;
                }

                if (exponentStart == _position)
                {
                    throw Error("科学计数法缺少指数数字");
                }
            }

            var text = _expression[start.._position];
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            {
                throw Error($"数字“{text}”无效");
            }

            return new FeatureFilterToken(FeatureFilterTokenKind.Number, text, number, start);
        }

        private FeatureFilterToken ReadIdentifier(int start)
        {
            _position++;
            while (_position < _expression.Length && (char.IsLetterOrDigit(_expression[_position]) || _expression[_position] == '_'))
            {
                _position++;
            }

            var text = _expression[start.._position];
            var kind = text.ToUpperInvariant() switch
            {
                "AND" => FeatureFilterTokenKind.And,
                "OR" => FeatureFilterTokenKind.Or,
                "NOT" => FeatureFilterTokenKind.Not,
                "TRUE" => FeatureFilterTokenKind.True,
                "FALSE" => FeatureFilterTokenKind.False,
                _ => FeatureFilterTokenKind.Identifier
            };
            return new FeatureFilterToken(kind, text, 0, start);
        }

        private bool ConsumeIf(char expected)
        {
            if (_position >= _expression.Length || _expression[_position] != expected)
            {
                return false;
            }

            _position++;
            return true;
        }

        private void SkipWhitespace()
        {
            while (_position < _expression.Length && char.IsWhiteSpace(_expression[_position]))
            {
                _position++;
            }
        }

        private FeatureFilterParseException Error(string message)
        {
            return new FeatureFilterParseException($"{message}（位置 {_position}）");
        }
    }

    private readonly record struct FeatureFilterToken(
        FeatureFilterTokenKind Kind,
        string Text,
        double Number,
        int Position);

    private enum FeatureFilterTokenKind
    {
        End,
        Number,
        Identifier,
        True,
        False,
        LeftParen,
        RightParen,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
        And,
        Or,
        Not,
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual
    }

    private sealed class FeatureFilterParseException : Exception
    {
        public FeatureFilterParseException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// 应用HSV颜色范围过滤
    /// </summary>
    private static Mat ApplyColorFilter(Mat src, int hueLow, int hueHigh, int satLow, int satHigh, int valLow, int valHigh)
    {
        using var bgr = new Mat();
        if (src.Type() == MatType.CV_8UC4)
        {
            Cv2.CvtColor(src, bgr, ColorConversionCodes.BGRA2BGR);
        }
        using var hsv = new Mat();
        Cv2.CvtColor(bgr.Empty() ? src : bgr, hsv, ColorConversionCodes.BGR2HSV);
        var normalizedHueLow = NormalizeHueBound(hueLow);
        var normalizedHueHigh = NormalizeHueBound(hueHigh);

        var mask = new Mat();
        try
        {
            if (normalizedHueLow <= normalizedHueHigh)
            {
                var lower = new Scalar(normalizedHueLow, satLow, valLow);
                var upper = new Scalar(normalizedHueHigh, satHigh, valHigh);
                Cv2.InRange(hsv, lower, upper, mask);
            }
            else
            {
                using var lowerWrapMask = new Mat();
                using var upperWrapMask = new Mat();
                Cv2.InRange(hsv, new Scalar(0, satLow, valLow), new Scalar(normalizedHueHigh, satHigh, valHigh), lowerWrapMask);
                Cv2.InRange(hsv, new Scalar(normalizedHueLow, satLow, valLow), new Scalar(179, satHigh, valHigh), upperWrapMask);
                Cv2.BitwiseOr(lowerWrapMask, upperWrapMask, mask);
            }

            return mask;
        }
        catch
        {
            mask.Dispose();
            throw;
        }
    }

    private static int NormalizeHueBound(int hue)
    {
        return Math.Clamp(hue, 0, 179);
    }
}
