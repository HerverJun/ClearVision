// BlobDetectionOperator.cs
// Blob检测算子 - 检测图像中的连通区域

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
    Version = "1.4.0"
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
[OperatorImageContractProvider(typeof(BlobDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(BlobAnalysisEngine))]
[OperatorGenerationDependency(typeof(BlobSegmentation))]
[OperatorGenerationDependency(typeof(BlobDetectionCore))]
[OperatorGenerationDependency(typeof(BlobDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(ImageInputRuntimeContractEvaluator))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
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
        if (!BlobDetectionCore.TryNormalizeInputPorts(inputs, out var normalizeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(normalizeError));
        }

        if (!TryGetInputImage(inputs, "Image", out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        ImageWrapper? sourceWrapper = null;
        TryGetInputImage(inputs, "SourceImage", out sourceWrapper);

        if (!BlobDetectionCore.TryResolveParameters(@operator, out var parameters, out var paramError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
        }

        if (!ImageInputRuntimeContractEvaluator.TryValidate(GetType(), OperatorType, @operator, inputs, out var contractError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(contractError));
        }

        var minArea = parameters.MinArea;
        var maxArea = parameters.MaxArea;
        var segmentationMode = parameters.SegmentationMode;
        var bgKernelSize = parameters.BgKernelSize;
        var dynamicOffset = parameters.DynamicOffset;
        var morphOpenSize = parameters.MorphOpenSize;
        var enableWatershedSplit = parameters.EnableWatershedSplit;
        var watershedMinPeakDistance = parameters.WatershedMinPeakDistance;
        var watershedDistRatio = parameters.WatershedDistRatio;
        var excludeBorderBlobs = parameters.ExcludeBorderBlobs;
        var minCircularity = parameters.MinCircularity;
        var minConvexity = parameters.MinConvexity;
        var minInertiaRatio = parameters.MinInertiaRatio;
        var minRectangularity = parameters.MinRectangularity;
        var minOrientedRectangularity = parameters.MinOrientedRectangularity;
        var minEccentricity = parameters.MinEccentricity;
        var outputDetailedFeatures = parameters.OutputDetailedFeatures;
        var featureFilter = parameters.FeatureFilter;
        var enableColorFilter = parameters.EnableColorFilter;
        var hueLow = parameters.HueLow;
        var hueHigh = parameters.HueHigh;
        var satLow = parameters.SatLow;
        var satHigh = parameters.SatHigh;
        var valLow = parameters.ValLow;
        var valHigh = parameters.ValHigh;

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        if (!BlobDetectionCore.IsCanvasDimensionSupported(src.Cols, src.Rows))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Input image dimensions ({src.Cols}x{src.Rows}) exceed maximum supported canvas size ({BlobDetectionCore.MaxCanvasDimension})."));
        }

        BlobDetectionCompiledFeatureFilter? compiledFeatureFilter = null;
        if (!string.IsNullOrWhiteSpace(featureFilter) &&
            !BlobDetectionCore.TryCompileFeatureFilter(featureFilter, out compiledFeatureFilter, out var compileError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(BlobDetectionCore.FormatFeatureFilterError(compileError)));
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
        else if (!BlobDetectionCore.IsCanvasDimensionSupported(sourceMat.Cols, sourceMat.Rows))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                $"Source image dimensions ({sourceMat.Cols}x{sourceMat.Rows}) exceed maximum supported canvas size ({BlobDetectionCore.MaxCanvasDimension})."));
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

            var detectDarkObjects = parameters.DetectDarkObjects;
            var isDirectBinary = segmentationMode.Equals("DirectBinary", StringComparison.OrdinalIgnoreCase);
            using var binary = new Mat();
            using (var gray8U = EnsureGray8U(gray, isDirectBinary))
            {
                if (segmentationMode.Equals("DynamicLocal", StringComparison.OrdinalIgnoreCase))
                {
                    var grayBytes = CopyMatToFlatByteArray(gray8U);
                    var segmented = BlobAnalysisEngine.SegmentDynamicLocal(
                        grayBytes,
                        gray8U.Cols,
                        gray8U.Rows,
                        bgKernelSize,
                        dynamicOffset,
                        detectDarkObjects,
                        cancellationToken);
                    CopyFlatByteArrayToMat(segmented, gray8U.Cols, gray8U.Rows, binary);
                }
                else if (segmentationMode.Equals("DirectBinary", StringComparison.OrdinalIgnoreCase))
                {
                    var grayBytes = CopyMatToFlatByteArray(gray8U);
                    var segmented = BlobAnalysisEngine.SegmentDirectBinary(
                        grayBytes,
                        gray8U.Cols,
                        gray8U.Rows,
                        detectDarkObjects);
                    CopyFlatByteArrayToMat(segmented, gray8U.Cols, gray8U.Rows, binary);
                }
                else
                {
                    BlobSegmentation.ApplyOtsu(gray8U, binary, detectDarkObjects);
                }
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

            Mat? resultImage = EnsureDepthSafeBgr8Canvas(sourceMat);
            try
            {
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
                if (contour.Length == 0)
                {
                    continue;
                }

                var holeCount = CountHoles(hierarchy, externalIndex);
                var eulerNumber = 1 - holeCount;

                double perimeter;
                double contourArea;
                double hullArea;
                double convexity;
                double rectangularity;
                (double X, double Y)[] contourCoords;
                double circularity;

                var rectArea = (double)width * height;
                if (contour.Length >= 3)
                {
                    perimeter = Math.Max(1e-6, Cv2.ArcLength(contour, true));
                    // Compute net contour area (subtracting internal holes) so rings/annuli report accurate Convexity/Rectangularity.
                    var outerContourArea = Math.Abs(Cv2.ContourArea(contour));
                    var holesArea = 0.0;
                    if (hierarchy.Length > externalIndex)
                    {
                        var childIdx = hierarchy[externalIndex].Child;
                        while (childIdx >= 0 && childIdx < contours.Length)
                        {
                            if (contours[childIdx].Length >= 3)
                            {
                                holesArea += Math.Abs(Cv2.ContourArea(contours[childIdx]));
                            }
                            childIdx = hierarchy[childIdx].Next;
                        }
                    }

                    contourArea = Math.Max(0.0, outerContourArea - holesArea);
                    var hull = Cv2.ConvexHull(contour);
                    hullArea = hull.Length >= 3 ? Math.Abs(Cv2.ContourArea(hull)) : 0.0;
                    convexity = hullArea > 0 ? Math.Clamp(contourArea / hullArea, 0.0, 1.0) : 0.0;
                    rectangularity = rectArea > 0 ? Math.Clamp(contourArea / rectArea, 0.0, 1.0) : 0.0;

                    contourCoords = new (double X, double Y)[contour.Length];
                    for (var idx = 0; idx < contour.Length; idx++)
                    {
                        contourCoords[idx] = (contour[idx].X + rect.X, contour[idx].Y + rect.Y);
                    }

                    circularity = ComputeCircularity(contour, contourArea, perimeter);
                }
                else
                {
                    // 1px-wide scratches or single-pixel blobs compress to 1-2 vertices under ApproxSimple;
                    // preserve them instead of silently dropping thin defects.
                    var segLen = contour.Length == 2
                        ? Math.Sqrt(Math.Pow(contour[1].X - contour[0].X, 2) + Math.Pow(contour[1].Y - contour[0].Y, 2))
                        : 0.0;
                    perimeter = Math.Max(4.0, (2.0 * segLen) + 2.0);
                    contourArea = area;
                    hullArea = area;
                    convexity = 1.0;
                    rectangularity = rectArea > 0 ? Math.Clamp(area / rectArea, 0.0, 1.0) : 0.0;
                    contourCoords =
                    [
                        (rect.X, rect.Y),
                        (rect.X + rect.Width, rect.Y),
                        (rect.X + rect.Width, rect.Y + rect.Height),
                        (rect.X, rect.Y + rect.Height)
                    ];
                    circularity = Math.Clamp((4.0 * Math.PI * contourArea) / (perimeter * perimeter), 0.0, 1.0);
                }

                var obb = BlobAnalysisEngine.ComputeOrientedBoundingBox(contourCoords, area);

                var moments = Cv2.Moments(mask, true);
                var (eccentricity, inertiaRatio) = ComputeEccentricityAndInertia(moments);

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

                DrawBlobOverlayOnSubMat(resultImage, rect, contour, centerX, centerY);
            }

            if (!string.IsNullOrWhiteSpace(filterError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(
                    BlobDetectionCore.FormatFeatureFilterError(filterError)));
            }

            var additionalData = new Dictionary<string, object>
            {
                { "BlobCount", blobs.Count },
                { "Blobs", blobs },
                { "BlobFeatures", blobFeatures }
            };

            var output = CreateImageOutput(resultImage, additionalData);
            resultImage = null;
            return Task.FromResult(OperatorExecutionOutput.Success(output));
            }
            finally
            {
                resultImage?.Dispose();
            }
        }
        finally
        {
            graySource?.Dispose();
            colorMask?.Dispose();
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        BlobDetectionCore.ValidateParameters(@operator);

    private static void DrawBlobOverlayOnSubMat(Mat resultImage, Rect blobRect, Point[] localContour, double centerX, double centerY)
    {
        const int pad = 6;
        var roiLeft = Math.Clamp(blobRect.X - pad, 0, resultImage.Cols - 1);
        var roiTop = Math.Clamp(blobRect.Y - pad, 0, resultImage.Rows - 1);
        var roiRight = Math.Clamp(blobRect.X + blobRect.Width + pad, roiLeft + 1, resultImage.Cols);
        var roiBottom = Math.Clamp(blobRect.Y + blobRect.Height + pad, roiTop + 1, resultImage.Rows);
        var roiRect = new Rect(roiLeft, roiTop, roiRight - roiLeft, roiBottom - roiTop);

        using var roi = new Mat(resultImage, roiRect);
        var color = new Scalar(0, 255, 0);
        var offsetX = blobRect.X - roiRect.X;
        var offsetY = blobRect.Y - roiRect.Y;

        for (var i = 0; i < localContour.Length; i++)
        {
            var p1 = localContour[i];
            var p2 = localContour[(i + 1) % localContour.Length];
            var x1 = p1.X + offsetX;
            var y1 = p1.Y + offsetY;
            var x2 = p2.X + offsetX;
            var y2 = p2.Y + offsetY;

            if (Math.Abs((long)x2 - x1) <= BlobDetectionCore.LargeCanvasBisectSpan &&
                Math.Abs((long)y2 - y1) <= BlobDetectionCore.LargeCanvasBisectSpan)
            {
                Cv2.Line(roi, new Point(x1, y1), new Point(x2, y2), color, 2);
                continue;
            }

            foreach (var seg in BlobDetectionCore.BisectLineSegment(x1, y1, x2, y2))
            {
                Cv2.Line(roi, new Point(seg.X1, seg.Y1), new Point(seg.X2, seg.Y2), color, 2);
            }
        }

        var localCx = Math.Clamp((int)Math.Round(centerX) - roiRect.X, 0, roi.Cols - 1);
        var localCy = Math.Clamp((int)Math.Round(centerY) - roiRect.Y, 0, roi.Rows - 1);
        Cv2.Circle(roi, localCx, localCy, 3, color, -1);
    }

    private static Mat EnsureDepthSafeBgr8Canvas(Mat src)
    {
        if (src.Depth() == MatType.CV_8U)
        {
            var canvas = new Mat();
            if (src.Channels() == 1)
            {
                Cv2.CvtColor(src, canvas, ColorConversionCodes.GRAY2BGR);
            }
            else if (src.Channels() == 4)
            {
                Cv2.CvtColor(src, canvas, ColorConversionCodes.BGRA2BGR);
            }
            else
            {
                src.CopyTo(canvas);
            }

            return canvas;
        }

        using var gray = new Mat();
        ConvertToGrayPreserveDepth(src, gray);
        using var gray8U = EnsureGray8U(gray);
        var bgr = new Mat();
        Cv2.CvtColor(gray8U, bgr, ColorConversionCodes.GRAY2BGR);
        return bgr;
    }

    private static void ConvertToGrayPreserveDepth(Mat src, Mat dst)
    {
        var channels = src.Channels();
        if (channels == 1)
        {
            src.CopyTo(dst);
            return;
        }

        var depth = src.Depth();
        if ((depth == MatType.CV_16S || depth == MatType.CV_64F) && (channels == 3 || channels == 4))
        {
            Mat[]? splitChannels = null;
            try
            {
                splitChannels = Cv2.Split(src);
                using var b = new Mat();
                using var g = new Mat();
                using var r = new Mat();
                splitChannels[0].ConvertTo(b, MatType.CV_64FC1);
                splitChannels[1].ConvertTo(g, MatType.CV_64FC1);
                splitChannels[2].ConvertTo(r, MatType.CV_64FC1);

                using var weightedBG = new Mat();
                using var luma64 = new Mat();
                Cv2.AddWeighted(b, 0.114, g, 0.587, 0.0, weightedBG);
                Cv2.AddWeighted(weightedBG, 1.0, r, 0.299, 0.0, luma64);

                if (depth == MatType.CV_64F)
                {
                    luma64.CopyTo(dst);
                }
                else
                {
                    luma64.ConvertTo(dst, MatType.CV_16SC1);
                }

                return;
            }
            finally
            {
                if (splitChannels != null)
                {
                    foreach (var ch in splitChannels)
                    {
                        ch.Dispose();
                    }
                }
            }
        }

        if (channels == 4)
        {
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGRA2GRAY);
        }
        else
        {
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGR2GRAY);
        }
    }

    private static Mat EnsureGray8U(Mat gray, bool isDirectBinary = false)
    {
        var depth = gray.Depth();
        if (depth == MatType.CV_8U)
        {
            return gray.Clone();
        }

        Cv2.MinMaxLoc(gray, out double min, out double max);
        if (!double.IsFinite(min) || !double.IsFinite(max))
        {
            return new Mat(gray.Rows, gray.Cols, MatType.CV_8UC1, Scalar.Black);
        }

        if (max <= min)
        {
            var isFloat = depth == MatType.CV_32F || depth == MatType.CV_64F;
            var constantByte = BlobDetectionCore.ResolveConstantGray8Value(min, isFloat, isDirectBinary);
            return new Mat(gray.Rows, gray.Cols, MatType.CV_8UC1, new Scalar(constantByte));
        }

        var dst = new Mat();
        var isFloatingDepth = depth == MatType.CV_32F || depth == MatType.CV_64F;
        if (isFloatingDepth && min >= 0.0 && max <= 1.0 + 1e-6)
        {
            // Standard [0, 1] normalized float image: scale to [0, 255] so DirectBinary (>127) and DynamicLocal do not drop 1.0f -> byte 1.
            gray.ConvertTo(dst, MatType.CV_8U, 255.0, 0.0);
            return dst;
        }

        if (min >= 0.0 && max <= 255.0)
        {
            gray.ConvertTo(dst, MatType.CV_8U);
            return dst;
        }

        var range = max - min;
        if (gray.Depth() == MatType.CV_64F && double.IsInfinity(range))
        {
            var halfMin = min * 0.5;
            var halfMax = max * 0.5;
            var halfRange = halfMax - halfMin;
            if (!double.IsFinite(halfRange) || halfRange <= 0.0)
            {
                return new Mat(gray.Rows, gray.Cols, MatType.CV_8UC1, Scalar.Black);
            }

            using var scaled = new Mat();
            gray.ConvertTo(scaled, MatType.CV_64F, 0.5, 0.0);
            var halfAlpha = 255.0 / halfRange;
            var halfBeta = -halfMin * halfAlpha;
            scaled.ConvertTo(dst, MatType.CV_8U, halfAlpha, halfBeta);
            return dst;
        }

        var alpha = 255.0 / range;
        var beta = -min * alpha;
        gray.ConvertTo(dst, MatType.CV_8U, alpha, beta);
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
