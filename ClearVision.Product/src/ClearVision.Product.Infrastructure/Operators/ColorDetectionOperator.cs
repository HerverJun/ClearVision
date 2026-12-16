using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "颜色分析",
    Description = "对图像执行平均色、主色和范围分析，并支持 HSV 区间检查与 Lab DeltaE 色差分析。",
    CategoryId = OperatorCategoryId.FeatureExtraction,
    Lifecycle = OperatorLifecycle.Experimental,
    LifecycleNote = "颜色检查多模式仍处于工业化验证阶段，阈值和白平衡策略需按现场样本确认。",
    IconName = "color",
    Keywords = new[] { "color", "analysis", "HSV", "Lab", "DeltaE", "颜色检测" },
    Tags = new[] { "experimental", "industrial-remediation", "color-inspection" },
    Version = "2.0.1"
)]
[AlgorithmInfo(
    Name = "多色彩空间统计、K-Means主色与CIEDE2000色差分析",
    CoreApi = "Cv2.CvtColor(BGR2HSV/BGR2Lab) -> Cv2.Mean / Cv2.Kmeans(64x64) / Cv2.InRange / CieLabConverter.ComputeMeanLabBgr8U -> ColorDifference.DeltaE00",
    ImplementationStrategy = "裁剪有效 ROI 后按所选分析模式分派：Average 计算 HSV/Lab 空间均值；Dominant 将 ROI 降采样至 64×64 后执行 3 次尝试的 K-Means 聚类提取主色比例；Range/HsvInspection 支持跨 0° 色相环绕掩膜统计覆盖率；LabDeltaE 基于精确 sRGB->CIE Lab 转换计算 ROI 平均色与参考色的 CIE76 或 CIEDE2000 色差，并全程附带灰世界白平衡偏差诊断。",
    TimeComplexity = "Average/Range/HsvInspection/LabDeltaE 为 O(W_roi*H_roi)；Dominant 降采样后固定为 O(4096*K*Iter)",
    TypicalLatency = "1080p ROI 常规均值/区间/色差模式约 1~5 ms；Dominant 主色聚类约 2~6 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "注塑件、印刷品、药片、线序或指示灯的颜色混料防错（HSV 覆盖率）与涂装批次色差量化检验（Lab CIEDE2000）。", "包装或组件表面的主色调占比提取与现场光源偏色（白平衡状态）快速自检。" },
    UnsuitableUseCases = new[] { "未经标定光源与固定白平衡锁定的相机环境下的跨机台高精度绝对色度计量。", "纯色测试目标（灰世界白平衡假设会将高饱和纯色目标的正常通道极差误判为 Suspect）。" },
    KnownLimitations = new[] { "Dominant 模式采用 KMeansFlags.RandomCenters 随机初始化，相邻两次执行在近似等比色块上的排序或中心值可能存在轻微随机波动。", "Average 与 Range 模式的 Lab 转换调用 OpenCV 8 位量化 BGR2Lab（L/a/b 缩放至 0~255），而 LabDeltaE 模式使用标准 CIE Lab 浮点量纲（L*∈[0,100]），二者数值不可直接混用。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ColorDetectionImageContractProvider))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待分析的 8 位彩色或灰度图像（单通道或 BGRA 内部统一转换为 3 通道 BGR 处理）。")]
[InputPort("ReferenceColor", "Reference Color", PortDataType.Any, IsRequired = false, Description = "可选的 Lab 参考标准色输入（仅在 LabDeltaE 模式下优先于 RefL/RefA/RefB 参数生效，支持长度为 3 的 double[]/float[] 或含 L/A/B 键的字典）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了黄色 ROI 边框及均值/主色比例条/覆盖率/DeltaE 标注文本的可视化 BGR 图像。")]
[OutputPort("ColorInfo", "颜色信息", PortDataType.Any, Description = "汇总当前模式核心结果的字典对象（包含 Mode、AnalysisMode、ColorSpace、PrimaryData、WhiteBalanceStatus 等键值）。")]
[OutputPort("AnalysisMode", "分析模式", PortDataType.String, Description = "实际归一化的颜色分析模式名称字符串（Average、Dominant、Range、HsvInspection 或 LabDeltaE）。")]
[OutputPort("ColorSpace", "颜色空间", PortDataType.String, Description = "本次分析实际采用的颜色空间标识字符串（HSV、Lab 或主色聚类模式下的 BGR）。")]
[OutputPort("DeltaE", "色差值DeltaE", PortDataType.Float, Description = "LabDeltaE 模式下 ROI 平均 Lab 色与参考标准色之间的感知色差值（其余模式下固定输出 0.0）。")]
[OutputPort("Coverage", "Coverage", PortDataType.Float, Description = "Range 或 HsvInspection 模式下落入目标颜色区间内的像素占比（0~1；其余全区域统计模式固定输出 1.0）。")]
[OutputPort("WhiteBalanceStatus", "White Balance Status", PortDataType.String, Description = "基于灰度世界假设的 ROI 通道均衡状态评估结果（通道均值极差 <= 容差时为 Balanced，否则为 Suspect）。")]
[OutputPort("MeanColor", "Mean Color", PortDataType.Any, Description = "ROI（或区间掩膜内）的平均颜色分量字典（依模式包含 Hue/Saturation/Value、L/a/b、Channel1~3，主色模式下为占比第一的主色字典）。")]
[OutputPort("DominantColors", "Dominant Colors", PortDataType.Any, Description = "Dominant 模式下按像素占比降序排列的 K 个主色字典列表（含 Rank、Percentage、B、G、R、Hex；其余模式下为空数组）。")]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any, Description = "颜色分析诊断元数据字典（包含裁剪后 ROI 坐标尺寸、灰世界通道极差、BGR 三通道均值及 LabDeltaE 参考色详情）。")]
[OperatorParam("ColorSpace", "颜色空间", "enum", DefaultValue = "HSV", Options = new[] { "HSV|HSV圆柱色彩空间", "Lab|CIE Lab均匀感知色空间" }, Description = "Average 与 Range 模式使用的目标色彩空间（HsvInspection 固定用 HSV，Dominant 固定用 BGR，LabDeltaE 固定用 CIE Lab）。")]
[OperatorParam("AnalysisMode", "分析模式", "enum", DefaultValue = "Average", Options = new[] { "Average|平均颜色统计（兼容）", "Dominant|K-Means主色提取（兼容）", "Range|颜色区间占比（兼容）", "HsvInspection|HSV色相环绕区间检测", "LabDeltaE|CIE Lab色差检验" }, Description = "颜色分析工作模式：支持均值统计、K-Means 主色聚类、HSV 环绕区间覆盖率检验或相对于参考色的 Lab DeltaE 色差计算。")]
[OperatorParam("HueLow", "H下限", "int", DefaultValue = 0, Min = 0, Max = 180, Description = "HSV 模式下色相 H（0~180）或 Lab Range 模式下第一通道的下限；HSV 模式下若大于 H 上限则自动启用跨 0° 红色环绕匹配。")]
[OperatorParam("HueHigh", "H上限", "int", DefaultValue = 180, Min = 0, Max = 180, Description = "HSV 模式下色相 H（0~180）或 Lab Range 模式下第一通道的上限。")]
[OperatorParam("SatLow", "S下限", "int", DefaultValue = 50, Min = 0, Max = 255, Description = "HSV 模式下饱和度 S（0~255）或 Lab Range 模式下第二通道的下限。")]
[OperatorParam("SatHigh", "S上限", "int", DefaultValue = 255, Min = 0, Max = 255, Description = "HSV 模式下饱和度 S（0~255）或 Lab Range 模式下第二通道的上限。")]
[OperatorParam("ValLow", "V下限", "int", DefaultValue = 50, Min = 0, Max = 255, Description = "HSV 模式下明度 V（0~255）或 Lab Range 模式下第三通道的下限。")]
[OperatorParam("ValHigh", "V上限", "int", DefaultValue = 255, Min = 0, Max = 255, Description = "HSV 模式下明度 V（0~255）或 Lab Range 模式下第三通道的上限。")]
[OperatorParam("DominantK", "主色数量K", "int", DefaultValue = 3, Min = 1, Max = 10, Description = "Dominant 主色提取模式下 K-Means 聚类的主色簇数量 K（1~10 个，可视化最多绘制前 5 名色条）。")]
[OperatorParam("DeltaEMethod", "DeltaE Method", "enum", DefaultValue = "CIEDE2000", Options = new[] { "CIE76|CIE76欧氏色差", "CIEDE2000|CIEDE2000工业感知色差" }, Description = "LabDeltaE 模式下的色差度量公式：CIEDE2000 修正了人眼色度非均匀性，更贴合工业印刷与表面涂装质检标准。")]
[OperatorParam("RefL", "Ref L", "double", DefaultValue = 0.0, Description = "LabDeltaE 模式下的标准参考色明度分量 L*（通常 0~100；未连接 ReferenceColor 端口时需同时提供 RefL/RefA/RefB）。")]
[OperatorParam("RefA", "Ref A", "double", DefaultValue = 0.0, Description = "LabDeltaE 模式下的标准参考色红绿轴色度分量 a*（正值偏红，负值偏绿）。")]
[OperatorParam("RefB", "Ref B", "double", DefaultValue = 0.0, Description = "LabDeltaE 模式下的标准参考色黄蓝轴色度分量 b*（正值偏黄，负值偏蓝）。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域左上角水平坐标（px，超出图像边界部分会自动裁剪）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域左上角垂直坐标（px，超出图像边界部分会自动裁剪）。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域宽度（px，设为 0 时配合 RoiH=0 自动使用全图范围）。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域高度（px，设为 0 时配合 RoiW=0 自动使用全图范围）。")]
[OperatorParam("WhiteBalanceTolerance", "White Balance Tolerance", "double", DefaultValue = 12.0, Min = 0.0, Max = 255.0, Description = "灰世界白平衡诊断的 BGR 三通道均值最大极差容差（0~255 灰度级，超过该容差则标记白平衡状态为 Suspect）。")]
public class ColorDetectionOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ColorDetection;

    public ColorDetectionOperator(ILogger<ColorDetectionOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        using var bgr = EnsureBgr(src);
        var roi = ResolveRoi(@operator, bgr);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid."));
        }

        var colorSpace = GetStringParam(@operator, "ColorSpace", "HSV");
        var analysisMode = NormalizeAnalysisMode(GetStringParam(@operator, "AnalysisMode", "Average"));
        var hueLow = GetIntParam(@operator, "HueLow", 0, 0, 180);
        var hueHigh = GetIntParam(@operator, "HueHigh", 180, 0, 180);
        var satLow = GetIntParam(@operator, "SatLow", 50, 0, 255);
        var satHigh = GetIntParam(@operator, "SatHigh", 255, 0, 255);
        var valLow = GetIntParam(@operator, "ValLow", 50, 0, 255);
        var valHigh = GetIntParam(@operator, "ValHigh", 255, 0, 255);
        var dominantK = GetIntParam(@operator, "DominantK", 3, 1, 10);
        var deltaEMethod = GetStringParam(@operator, "DeltaEMethod", "CIEDE2000");
        var whiteBalanceTolerance = GetDoubleParam(@operator, "WhiteBalanceTolerance", 12.0, 0.0, 255.0);

        var result = analysisMode switch
        {
            "LabDeltaE" => AnalyzeLabDeltaE(bgr, roi, @operator, inputs, deltaEMethod, whiteBalanceTolerance),
            "HsvInspection" => AnalyzeHsvInspection(bgr, roi, hueLow, hueHigh, satLow, satHigh, valLow, valHigh, whiteBalanceTolerance),
            "Dominant" => AnalyzeDominantColors(bgr, roi, dominantK, whiteBalanceTolerance),
            "Range" => AnalyzeColorRange(bgr, roi, colorSpace, hueLow, hueHigh, satLow, satHigh, valLow, valHigh, whiteBalanceTolerance),
            _ => AnalyzeAverageColor(bgr, roi, colorSpace, whiteBalanceTolerance)
        };

        return Task.FromResult(result);
    }

    private OperatorExecutionOutput AnalyzeAverageColor(Mat src, Rect roi, string colorSpace, double whiteBalanceTolerance)
    {
        using var converted = new Mat();
        var conversionCode = colorSpace.ToUpperInvariant() switch
        {
            "HSV" => ColorConversionCodes.BGR2HSV,
            "LAB" => ColorConversionCodes.BGR2Lab,
            _ => ColorConversionCodes.BGR2HSV
        };

        Cv2.CvtColor(src, converted, conversionCode);
        using var roiView = new Mat(converted, roi);
        var mean = Cv2.Mean(roiView);

        var resultImage = src.Clone();
        Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);

        var info = colorSpace.ToUpperInvariant() switch
        {
            "HSV" => $"H:{mean.Val0:F1} S:{mean.Val1:F1} V:{mean.Val2:F1}",
            "LAB" => $"L:{mean.Val0:F1} a:{mean.Val1:F1} b:{mean.Val2:F1}",
            _ => $"C1:{mean.Val0:F1} C2:{mean.Val1:F1} C3:{mean.Val2:F1}"
        };
        Cv2.PutText(resultImage, info, new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);

        var meanColor = colorSpace.ToUpperInvariant() switch
        {
            "HSV" => new Dictionary<string, object>
            {
                { "Hue", mean.Val0 },
                { "Saturation", mean.Val1 },
                { "Value", mean.Val2 }
            },
            "LAB" => new Dictionary<string, object>
            {
                { "L", mean.Val0 },
                { "a", mean.Val1 },
                { "b", mean.Val2 }
            },
            _ => new Dictionary<string, object>
            {
                { "Channel1", mean.Val0 },
                { "Channel2", mean.Val1 },
                { "Channel3", mean.Val2 }
            }
        };

        var whiteBalance = EvaluateWhiteBalance(src, roi, whiteBalanceTolerance);
        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "Average" },
            { "AnalysisMode", "Average" },
            { "ColorSpace", colorSpace },
            { "PrimaryData", meanColor },
            { "Summary", info },
            { "Coverage", 1.0 },
            { "WhiteBalanceStatus", whiteBalance.Status }
        };

        var output = new Dictionary<string, object>
        {
            { "ColorInfo", colorInfo },
            { "AnalysisMode", "Average" },
            { "ColorSpace", colorSpace },
            { "DeltaE", 0.0 },
            { "Coverage", 1.0 },
            { "WhiteBalanceStatus", whiteBalance.Status },
            { "MeanColor", meanColor },
            { "DominantColors", Array.Empty<object>() },
            { "Diagnostics", CreateDiagnostics("Average", colorSpace, roi, 1.0, whiteBalance) }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
    }

    private OperatorExecutionOutput AnalyzeDominantColors(Mat src, Rect roi, int k, double whiteBalanceTolerance)
    {
        using var roiView = new Mat(src, roi);
        using var resized = new Mat();
        Cv2.Resize(roiView, resized, new Size(64, 64));

        using var floatMat = new Mat();
        resized.ConvertTo(floatMat, MatType.CV_32FC3);
        var data = floatMat.Reshape(1, floatMat.Rows * floatMat.Cols);

        using var bestLabels = new Mat();
        using var centers = new Mat();
        Cv2.Kmeans(
            data,
            k,
            bestLabels,
            new TermCriteria(CriteriaTypes.Eps | CriteriaTypes.MaxIter, 10, 1.0),
            3,
            KMeansFlags.RandomCenters,
            centers);

        var labelCounts = new int[k];
        for (var i = 0; i < bestLabels.Rows; i++)
        {
            labelCounts[bestLabels.At<int>(i, 0)]++;
        }

        var dominantColors = new List<Dictionary<string, object>>();
        for (var i = 0; i < k; i++)
        {
            var center = centers.At<Vec3f>(i);
            dominantColors.Add(new Dictionary<string, object>
            {
                { "Rank", i + 1 },
                { "Percentage", (double)labelCounts[i] / Math.Max(1, bestLabels.Rows) },
                { "B", center.Item0 },
                { "G", center.Item1 },
                { "R", center.Item2 },
                { "Hex", $"#{(int)center.Item2:X2}{(int)center.Item1:X2}{(int)center.Item0:X2}" }
            });
        }

        dominantColors = dominantColors.OrderByDescending(x => (double)x["Percentage"]).ToList();
        for (var i = 0; i < dominantColors.Count; i++)
        {
            dominantColors[i]["Rank"] = i + 1;
        }

        var resultImage = src.Clone();
        Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
        var barHeight = 24;
        var barY = resultImage.Height - barHeight - 10;
        for (var i = 0; i < Math.Min(k, 5); i++)
        {
            var color = dominantColors[i];
            var scalar = new Scalar(Convert.ToDouble(color["B"]), Convert.ToDouble(color["G"]), Convert.ToDouble(color["R"]));
            var barWidth = Math.Max(1, (int)(200 * (double)color["Percentage"]));
            var rect = new Rect(10, barY - (i * (barHeight + 5)), barWidth, barHeight);
            Cv2.Rectangle(resultImage, rect, scalar, -1);
            Cv2.Rectangle(resultImage, rect, Scalar.White, 1);
        }

        var whiteBalance = EvaluateWhiteBalance(src, roi, whiteBalanceTolerance);
        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "Dominant" },
            { "AnalysisMode", "Dominant" },
            { "ColorSpace", "BGR" },
            { "PrimaryData", dominantColors },
            { "K", k },
            { "Coverage", 1.0 },
            { "WhiteBalanceStatus", whiteBalance.Status }
        };

        var output = new Dictionary<string, object>
        {
            { "ColorInfo", colorInfo },
            { "AnalysisMode", "Dominant" },
            { "ColorSpace", "BGR" },
            { "DeltaE", 0.0 },
            { "Coverage", 1.0 },
            { "WhiteBalanceStatus", whiteBalance.Status },
            { "MeanColor", dominantColors.FirstOrDefault() ?? new Dictionary<string, object>() },
            { "DominantColors", dominantColors },
            { "Diagnostics", CreateDiagnostics("Dominant", "BGR", roi, 1.0, whiteBalance) }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
    }

    private OperatorExecutionOutput AnalyzeColorRange(
        Mat src,
        Rect roi,
        string colorSpace,
        int hueLow,
        int hueHigh,
        int satLow,
        int satHigh,
        int valLow,
        int valHigh,
        double whiteBalanceTolerance)
    {
        using var ownedBgr = src.Channels() == 3 ? null : OperatorImageDepthHelper.EnsureBgrColor(src);
        var bgrSrc = ownedBgr ?? src;
        using var roiView = new Mat(bgrSrc, roi);
        using var converted = new Mat();
        var conversionCode = colorSpace.ToUpperInvariant() switch
        {
            "HSV" => ColorConversionCodes.BGR2HSV,
            "LAB" => ColorConversionCodes.BGR2Lab,
            _ => ColorConversionCodes.BGR2HSV
        };

        Cv2.CvtColor(roiView, converted, conversionCode);
        using var mask = colorSpace.Equals("HSV", StringComparison.OrdinalIgnoreCase)
            ? CreateHueWrappedMask(converted, hueLow, hueHigh, satLow, satHigh, valLow, valHigh)
            : CreateSimpleMask(converted, hueLow, hueHigh, satLow, satHigh, valLow, valHigh);

        var totalPixels = Math.Max(1, mask.Rows * mask.Cols);
        var matchedPixels = Cv2.CountNonZero(mask);
        var coverage = (double)matchedPixels / totalPixels;
        var mean = Cv2.Mean(converted, mask);
        var whiteBalance = EvaluateWhiteBalance(bgrSrc, roi, whiteBalanceTolerance);

        using var highlighted = new Mat();
        Cv2.CvtColor(mask, highlighted, ColorConversionCodes.GRAY2BGR);
        Cv2.BitwiseAnd(roiView, highlighted, highlighted);

        var resultImage = OperatorImageDepthHelper.EnsureBgrColor(bgrSrc);
        using var overlayRoi = new Mat(resultImage, roi);
        Cv2.AddWeighted(roiView, 0.7, highlighted, 0.3, 0, overlayRoi);
        Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
        Cv2.PutText(resultImage, $"Range:{coverage:P1}", new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);

        var meanColor = new Dictionary<string, object>
        {
            { "Channel1", mean.Val0 },
            { "Channel2", mean.Val1 },
            { "Channel3", mean.Val2 }
        };
        var rangeData = new Dictionary<string, object>
        {
            { "Coverage", coverage },
            { "MatchedPixels", matchedPixels },
            { "TotalPixels", totalPixels },
            { "HueLow", hueLow },
            { "HueHigh", hueHigh },
            { "SatLow", satLow },
            { "SatHigh", satHigh },
            { "ValLow", valLow },
            { "ValHigh", valHigh }
        };
        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "Range" },
            { "AnalysisMode", "Range" },
            { "ColorSpace", colorSpace },
            { "PrimaryData", rangeData },
            { "WhiteBalanceStatus", whiteBalance.Status }
        };

        var output = new Dictionary<string, object>
        {
            { "ColorInfo", colorInfo },
            { "AnalysisMode", "Range" },
            { "ColorSpace", colorSpace },
            { "DeltaE", 0.0 },
            { "Coverage", coverage },
            { "WhiteBalanceStatus", whiteBalance.Status },
            { "MeanColor", meanColor },
            { "DominantColors", Array.Empty<object>() },
            { "Diagnostics", CreateDiagnostics("Range", colorSpace, roi, coverage, whiteBalance) }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
    }

    private OperatorExecutionOutput AnalyzeHsvInspection(
        Mat src,
        Rect roi,
        int hueLow,
        int hueHigh,
        int satLow,
        int satHigh,
        int valLow,
        int valHigh,
        double whiteBalanceTolerance)
    {
        using var ownedBgr = src.Channels() == 3 ? null : OperatorImageDepthHelper.EnsureBgrColor(src);
        var bgrSrc = ownedBgr ?? src;
        using var roiView = new Mat(bgrSrc, roi);
        using var hsv = new Mat();
        Cv2.CvtColor(roiView, hsv, ColorConversionCodes.BGR2HSV);

        using var mask = CreateHueWrappedMask(hsv, hueLow, hueHigh, satLow, satHigh, valLow, valHigh);
        var totalPixels = Math.Max(1, mask.Rows * mask.Cols);
        var matchedPixels = Cv2.CountNonZero(mask);
        var coverage = (double)matchedPixels / totalPixels;
        var mean = Cv2.Mean(hsv, mask);
        var whiteBalance = EvaluateWhiteBalance(bgrSrc, roi, whiteBalanceTolerance);

        using var highlighted = new Mat();
        Cv2.CvtColor(mask, highlighted, ColorConversionCodes.GRAY2BGR);
        Cv2.BitwiseAnd(roiView, highlighted, highlighted);

        var resultImage = OperatorImageDepthHelper.EnsureBgrColor(bgrSrc);
        using var overlayRoi = new Mat(resultImage, roi);
        Cv2.AddWeighted(roiView, 0.65, highlighted, 0.35, 0, overlayRoi);
        Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
        Cv2.PutText(resultImage, $"HSV:{coverage:P1}", new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);

        var meanColor = new Dictionary<string, object>
        {
            { "Hue", mean.Val0 },
            { "Saturation", mean.Val1 },
            { "Value", mean.Val2 }
        };
        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "HsvInspection" },
            { "AnalysisMode", "HsvInspection" },
            { "ColorSpace", "HSV" },
            { "PrimaryData", meanColor },
            { "Coverage", coverage },
            { "Summary", $"HSV coverage {coverage:P1}" },
            { "WhiteBalanceStatus", whiteBalance.Status }
        };

        var output = new Dictionary<string, object>
        {
            { "ColorInfo", colorInfo },
            { "AnalysisMode", "HsvInspection" },
            { "ColorSpace", "HSV" },
            { "DeltaE", 0.0 },
            { "Coverage", coverage },
            { "WhiteBalanceStatus", whiteBalance.Status },
            { "MeanColor", meanColor },
            { "DominantColors", Array.Empty<object>() },
            { "Diagnostics", CreateDiagnostics("HsvInspection", "HSV", roi, coverage, whiteBalance) }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
    }

    private OperatorExecutionOutput AnalyzeLabDeltaE(
        Mat src,
        Rect roi,
        Operator @operator,
        Dictionary<string, object>? inputs,
        string deltaEMethod,
        double whiteBalanceTolerance)
    {
        var meanLab = CieLabConverter.ComputeMeanLabBgr8U(src, roi);
        var hasReference = TryResolveReferenceLab(@operator, inputs, out var referenceLab);
        if (!hasReference)
        {
            return OperatorExecutionOutput.Failure("LabDeltaE mode requires a complete reference color (ReferenceColor or RefL/RefA/RefB).");
        }

        var deltaE = deltaEMethod.Equals("CIE76", StringComparison.OrdinalIgnoreCase)
            ? ColorDifference.DeltaE76(meanLab, referenceLab)
            : ColorDifference.DeltaE00(meanLab, referenceLab);

        var whiteBalance = EvaluateWhiteBalance(src, roi, whiteBalanceTolerance);
        var resultImage = src.Clone();
        Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
        Cv2.PutText(resultImage, $"DeltaE:{deltaE:F2}", new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 2);

        var meanColor = new Dictionary<string, object>
        {
            { "L", meanLab.L },
            { "A", meanLab.A },
            { "B", meanLab.B }
        };

        var diagnostics = CreateDiagnostics("LabDeltaE", "Lab", roi, 1.0, whiteBalance);
        diagnostics["ReferenceProvided"] = hasReference;
        diagnostics["DeltaEMethod"] = deltaEMethod;
        diagnostics["ReferenceL"] = referenceLab.L;
        diagnostics["ReferenceA"] = referenceLab.A;
        diagnostics["ReferenceB"] = referenceLab.B;

        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "LabDeltaE" },
            { "AnalysisMode", "LabDeltaE" },
            { "ColorSpace", "Lab" },
            { "PrimaryData", meanColor },
            { "Summary", $"DeltaE {deltaE:F2}" },
            { "WhiteBalanceStatus", whiteBalance.Status }
        };

        var output = new Dictionary<string, object>
        {
            { "ColorInfo", colorInfo },
            { "AnalysisMode", "LabDeltaE" },
            { "ColorSpace", "Lab" },
            { "DeltaE", deltaE },
            { "Coverage", 1.0 },
            { "WhiteBalanceStatus", whiteBalance.Status },
            { "MeanColor", meanColor },
            { "DominantColors", Array.Empty<object>() },
            { "Diagnostics", diagnostics }
        };

        return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        var colorSpace = GetStringParam(@operator, "ColorSpace", "HSV");
        if (!new[] { "HSV", "Lab" }.Contains(colorSpace, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("ColorSpace must be HSV or Lab");
        }

        var analysisMode = GetStringParam(@operator, "AnalysisMode", "Average");
        if (!new[] { "Average", "Dominant", "Range", "HsvInspection", "LabDeltaE" }.Contains(analysisMode, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("AnalysisMode must be Average, Dominant, Range, HsvInspection or LabDeltaE");
        }

        var deltaEMethod = GetStringParam(@operator, "DeltaEMethod", "CIEDE2000");
        if (!new[] { "CIE76", "CIEDE2000" }.Contains(deltaEMethod, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("DeltaEMethod must be CIE76 or CIEDE2000");
        }

        var roiW = GetOptionalInt(@operator, "RoiW") ?? 0;
        var roiH = GetOptionalInt(@operator, "RoiH") ?? 0;
        if (roiW < 0 || roiH < 0)
        {
            return ValidationResult.Invalid("RoiW/RoiH must be >= 0");
        }

        return ValidationResult.Valid();
    }

    private static string NormalizeAnalysisMode(string analysisMode)
    {
        return analysisMode.Trim() switch
        {
            var value when value.Equals("LabDeltaE", StringComparison.OrdinalIgnoreCase) => "LabDeltaE",
            var value when value.Equals("HsvInspection", StringComparison.OrdinalIgnoreCase) => "HsvInspection",
            var value when value.Equals("Dominant", StringComparison.OrdinalIgnoreCase) => "Dominant",
            var value when value.Equals("Range", StringComparison.OrdinalIgnoreCase) => "Range",
            _ => "Average"
        };
    }

    private static Mat EnsureBgr(Mat src)
    {
        return OperatorImageDepthHelper.EnsureBgrColor(src);
    }

    private static Rect ResolveRoi(Operator @operator, Mat src)
    {
        var roiX = GetOptionalInt(@operator, "RoiX") ?? 0;
        var roiY = GetOptionalInt(@operator, "RoiY") ?? 0;
        var roiW = GetOptionalInt(@operator, "RoiW") ?? 0;
        var roiH = GetOptionalInt(@operator, "RoiH") ?? 0;

        return MeasurementRoiHelper.ClipToImage(roiX, roiY, roiW, roiH, src.Width, src.Height);
    }

    private static bool TryResolveReferenceLab(Operator @operator, Dictionary<string, object>? inputs, out CieLab referenceLab)
    {
        referenceLab = default;

        if (inputs != null &&
            inputs.TryGetValue("ReferenceColor", out var referenceObject) &&
            TryOverrideReference(referenceObject, out var refL, out var refA, out var refB))
        {
            referenceLab = new CieLab(refL, refA, refB);
            return true;
        }

        if (TryResolveParameterReference(@operator, out refL, out refA, out refB))
        {
            referenceLab = new CieLab(refL, refA, refB);
            return true;
        }

        return false;
    }

    private static bool TryResolveParameterReference(Operator @operator, out double refL, out double refA, out double refB)
    {
        refL = 0;
        refA = 0;
        refB = 0;

        var l = GetOptionalDouble(@operator, "RefL");
        var a = GetOptionalDouble(@operator, "RefA");
        var b = GetOptionalDouble(@operator, "RefB");
        if (l == null && a == null && b == null)
        {
            return false;
        }

        if (l == null || a == null || b == null)
        {
            return false;
        }

        refL = l.Value;
        refA = a.Value;
        refB = b.Value;
        return true;
    }

    private static int? GetOptionalInt(Operator @operator, string name)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name == name);
        if (parameter?.Value == null)
        {
            return null;
        }

        if (parameter.Value is System.Text.Json.JsonElement jsonElement)
        {
            return jsonElement.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Number => jsonElement.GetInt32(),
                System.Text.Json.JsonValueKind.String when int.TryParse(jsonElement.GetString(), out var parsed) => parsed,
                _ => null
            };
        }

        return Convert.ToInt32(parameter.Value);
    }

    private static double? GetOptionalDouble(Operator @operator, string name)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p => p.Name == name);
        if (parameter?.Value == null)
        {
            return null;
        }

        if (parameter.Value is System.Text.Json.JsonElement jsonElement)
        {
            return jsonElement.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Number => jsonElement.GetDouble(),
                System.Text.Json.JsonValueKind.String when double.TryParse(jsonElement.GetString(), out var parsed) => parsed,
                _ => null
            };
        }

        return Convert.ToDouble(parameter.Value);
    }

    private static bool TryOverrideReference(object? referenceObject, out double refL, out double refA, out double refB)
    {
        refL = 0;
        refA = 0;
        refB = 0;

        if (referenceObject == null)
        {
            return false;
        }

        if (referenceObject is double[] doubles && doubles.Length >= 3)
        {
            refL = doubles[0];
            refA = doubles[1];
            refB = doubles[2];
            return true;
        }

        if (referenceObject is float[] floats && floats.Length >= 3)
        {
            refL = floats[0];
            refA = floats[1];
            refB = floats[2];
            return true;
        }

        if (referenceObject is IDictionary<string, object> dict)
        {
            var hasL = TryGetDouble(dict, "L", out refL);
            var hasA = TryGetDouble(dict, "A", out refA);
            var hasB = TryGetDouble(dict, "B", out refB);
            return hasL && hasA && hasB;
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        var entry = dict.FirstOrDefault(pair => pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(entry.Key) || entry.Value == null)
        {
            return false;
        }

        return entry.Value switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => double.TryParse(entry.Value.ToString(), out value)
        };
    }

    private static Mat CreateSimpleMask(Mat converted, int low0, int high0, int low1, int high1, int low2, int high2)
    {
        var mask = new Mat();
        Cv2.InRange(converted, new Scalar(low0, low1, low2), new Scalar(high0, high1, high2), mask);
        return mask;
    }

    private static Mat CreateHueWrappedMask(Mat hsv, int hueLow, int hueHigh, int satLow, int satHigh, int valLow, int valHigh)
    {
        if (hueLow <= hueHigh)
        {
            return CreateSimpleMask(hsv, hueLow, hueHigh, satLow, satHigh, valLow, valHigh);
        }

        using var lowerWrap = CreateSimpleMask(hsv, 0, hueHigh, satLow, satHigh, valLow, valHigh);
        using var upperWrap = CreateSimpleMask(hsv, hueLow, 180, satLow, satHigh, valLow, valHigh);
        var mask = new Mat();
        Cv2.BitwiseOr(lowerWrap, upperWrap, mask);
        return mask;
    }

    private static WhiteBalanceResult EvaluateWhiteBalance(Mat src, Rect roi, double tolerance)
    {
        using var roiView = new Mat(src, roi);
        var mean = Cv2.Mean(roiView);
        var minChannel = Math.Min(mean.Val0, Math.Min(mean.Val1, mean.Val2));
        var maxChannel = Math.Max(mean.Val0, Math.Max(mean.Val1, mean.Val2));
        var deviation = maxChannel - minChannel;
        return new WhiteBalanceResult(
            deviation <= tolerance ? "Balanced" : "Suspect",
            deviation,
            mean.Val0,
            mean.Val1,
            mean.Val2);
    }

    private static Dictionary<string, object> CreateDiagnostics(string mode, string colorSpace, Rect roi, double coverage, WhiteBalanceResult whiteBalance)
    {
        return new Dictionary<string, object>
        {
            { "Mode", mode },
            { "ColorSpace", colorSpace },
            { "RoiX", roi.X },
            { "RoiY", roi.Y },
            { "RoiW", roi.Width },
            { "RoiH", roi.Height },
            { "Coverage", coverage },
            { "WhiteBalanceStatus", whiteBalance.Status },
            { "GrayWorldDeviation", whiteBalance.Deviation },
            { "MeanB", whiteBalance.MeanB },
            { "MeanG", whiteBalance.MeanG },
            { "MeanR", whiteBalance.MeanR }
        };
    }

    private readonly record struct WhiteBalanceResult(string Status, double Deviation, double MeanB, double MeanG, double MeanR);
}
