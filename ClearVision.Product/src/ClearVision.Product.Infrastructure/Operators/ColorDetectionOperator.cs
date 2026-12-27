using System.Globalization;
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
    Version = "2.1.0"
)]
[AlgorithmInfo(
    Name = "多色彩空间统计、确定性K-Means++主色与CIEDE2000色差分析",
    CoreApi = "ColorDetectionCore(TryResolveParameters/ExtractDominantColors/TryResolveReferenceLab) -> Cv2.CvtColor(BGR2HSV/BGR2Lab) -> Cv2.Mean / Cv2.InRange / CieLabConverter.ComputeMeanLabBgr8U -> ColorDifference.DeltaE00",
    ImplementationStrategy = "将准入图像（CV_8U/CV_16U/CV_32F 的 1/3/4 通道）按物理 sRGB 量纲固定比例缩放至 CV_8UC3 并裁剪有效 ROI 后按活跃模式隔离分派：Average 计算 HSV/Lab 空间均值；Dominant 对大 ROI 按面积插值降采样至不超过 64×64（小 ROI 保持真实像素不放大）后执行纯托管确定性加权 K-Means++ 与 Lloyd 聚类提取主色比例；Range/HsvInspection 支持跨 0°/180° 色相环绕掩膜统计覆盖率；LabDeltaE 基于精确 sRGB->CIE Lab 转换计算 ROI 平均色与参考色的 CIE76 或 CIEDE2000 色差，并全程附带灰世界白平衡偏差诊断。",
    TimeComplexity = "Average/Range/HsvInspection/LabDeltaE 为 O(W_roi*H_roi)；Dominant 降采样后为 O(min(W_roi*H_roi, 4096) + U*K*Iter)",
    TypicalLatency = "1080p ROI 常规均值/区间/色差模式约 1~5 ms；Dominant 确定性主色聚类约 0.5~3 ms",
    SpaceComplexity = "O(W*H)",
    SuitableUseCases = new[] { "注塑件、印刷品、药片、线序或指示灯的颜色混料防错（HSV 覆盖率）与涂装批次色差量化检验（Lab CIEDE2000）。", "包装或组件表面的确定性主色调占比提取与现场光源偏色（白平衡状态）快速自检。" },
    UnsuitableUseCases = new[] { "未经标定光源与固定白平衡锁定的相机环境下的跨机台高精度绝对色度计量。", "纯色测试目标（灰世界白平衡假设会将高饱和纯色目标的正常通道极差误判为 Suspect）。" },
    KnownLimitations = new[] { "16U 与 32F 输入按固定物理 sRGB 满量程（/65535 与 [0,1]*255 钳位）归一化至 8 位 BGR 工作域进行阈值分割、聚类与可视化渲染。", "Average 与 Range 模式的 Lab 转换调用 8 位量化 BGR2Lab（L/a/b 缩放至 0~255），而 LabDeltaE 模式使用标准 CIE Lab 浮点量纲（L*∈[0,100]），二者数值不可直接混用。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ColorDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(ColorDetectionCore))]
[OperatorGenerationDependency(typeof(ColorDetectionImageContractProvider))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
[OperatorGenerationDependency(typeof(CieLabConverter))]
[OperatorGenerationDependency(typeof(ColorDifference))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待分析的彩色或灰度图像（支持 CV_8U / CV_16U / CV_32F 的单通道灰度、BGR 或 BGRA 图像，内部按物理 sRGB 满量程统一转换为 CV_8UC3 处理）。")]
[InputPort("ReferenceColor", "Reference Color", PortDataType.Any, IsRequired = false, Description = "可选的 Lab 参考标准色输入（仅在 LabDeltaE 模式下优先于 RefL/RefA/RefB 参数生效，支持长度为 3 的有限 double[]/float[] 或同时含 L/A/B 键的字典；显式传入残缺值时直接失败关闭）。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "绘制了黄色 ROI 边框及均值/主色比例条/覆盖率/DeltaE 标注文本的可视化 BGR 图像（固定 CV_8UC3）。")]
[OutputPort("ColorInfo", "颜色信息", PortDataType.Any, Description = "汇总当前模式核心结果的字典对象（包含 Mode、AnalysisMode、ColorSpace、PrimaryData、WhiteBalanceStatus 等键值）。")]
[OutputPort("AnalysisMode", "分析模式", PortDataType.String, Description = "实际归一化的颜色分析模式名称字符串（Average、Dominant、Range、HsvInspection 或 LabDeltaE）。")]
[OutputPort("ColorSpace", "颜色空间", PortDataType.String, Description = "本次分析实际采用的颜色空间标识字符串（HSV、Lab 或主色聚类模式下的 BGR）。")]
[OutputPort("DeltaE", "色差值DeltaE", PortDataType.Float, Description = "LabDeltaE 模式下 ROI 平均 Lab 色与参考标准色之间的感知色差值（其余模式下固定输出 0.0）。")]
[OutputPort("Coverage", "Coverage", PortDataType.Float, Description = "Range 或 HsvInspection 模式下落入目标颜色区间内的像素占比（0~1；其余全区域统计模式固定输出 1.0）。")]
[OutputPort("WhiteBalanceStatus", "White Balance Status", PortDataType.String, Description = "基于灰度世界假设的 ROI 通道均衡状态评估结果（通道均值极差 <= 容差时为 Balanced，否则为 Suspect）。")]
[OutputPort("MeanColor", "Mean Color", PortDataType.Any, Description = "ROI（或区间掩膜内）的平均颜色分量字典（依模式包含 Hue/Saturation/Value、L/a/b、Channel1~3，主色模式下为占比第一的主色字典）。")]
[OutputPort("DominantColors", "Dominant Colors", PortDataType.Any, Description = "Dominant 模式下按像素占比降序排列的主色字典列表（含 Rank、Percentage、B、G、R、Hex；其余模式下为空数组）。")]
[OutputPort("Diagnostics", "Diagnostics", PortDataType.Any, Description = "颜色分析诊断元数据字典（包含裁剪后 ROI 坐标尺寸、灰世界通道极差、BGR 三通道均值及 LabDeltaE 参考色详情）。")]
[OperatorParam("ColorSpace", "颜色空间", "enum", DefaultValue = "HSV", Options = new[] { "HSV|HSV圆柱色彩空间", "Lab|CIE Lab均匀感知色空间" }, Description = "Average 与 Range 模式使用的目标色彩空间（HsvInspection 固定用 HSV，Dominant 固定用 BGR，LabDeltaE 固定用 CIE Lab）。")]
[OperatorParam("AnalysisMode", "分析模式", "enum", DefaultValue = "Average", Options = new[] { "Average|平均颜色统计（兼容）", "Dominant|K-Means主色提取（兼容）", "Range|颜色区间占比（兼容）", "HsvInspection|HSV色相环绕区间检测", "LabDeltaE|CIE Lab色差检验" }, Description = "颜色分析工作模式：支持均值统计、确定性 K-Means 主色聚类、HSV 环绕区间覆盖率检验或相对于参考色的 Lab DeltaE 色差计算。")]
[OperatorParam("HueLow", "H下限", "int", DefaultValue = 0, Min = 0, Max = 255, Description = "HSV 模式下色相 H（0~180，若大于 H 上限则自动启用跨 0° 红色环绕匹配）或 Lab Range 模式下第一通道（0~255，须不大于上限）的下限。")]
[OperatorParam("HueHigh", "H上限", "int", DefaultValue = 180, Min = 0, Max = 255, Description = "HSV 模式下色相 H（0~180）或 Lab Range 模式下第一通道（0~255）的上限。")]
[OperatorParam("SatLow", "S下限", "int", DefaultValue = 50, Min = 0, Max = 255, Description = "HSV 模式下饱和度 S（0~255）或 Lab Range 模式下第二通道的下限（须不大于 S 上限）。")]
[OperatorParam("SatHigh", "S上限", "int", DefaultValue = 255, Min = 0, Max = 255, Description = "HSV 模式下饱和度 S（0~255）或 Lab Range 模式下第二通道的上限。")]
[OperatorParam("ValLow", "V下限", "int", DefaultValue = 50, Min = 0, Max = 255, Description = "HSV 模式下明度 V（0~255）或 Lab Range 模式下第三通道的下限（须不大于 V 上限）。")]
[OperatorParam("ValHigh", "V上限", "int", DefaultValue = 255, Min = 0, Max = 255, Description = "HSV 模式下明度 V（0~255）或 Lab Range 模式下第三通道的上限。")]
[OperatorParam("DominantK", "主色数量K", "int", DefaultValue = 3, Min = 1, Max = 10, Description = "Dominant 主色提取模式下确定性 K-Means 聚类的主色簇数量上限 K（1~10 个，可视化最多绘制前 5 名色条）。")]
[OperatorParam("DeltaEMethod", "DeltaE Method", "enum", DefaultValue = "CIEDE2000", Options = new[] { "CIE76|CIE76欧氏色差", "CIEDE2000|CIEDE2000工业感知色差" }, Description = "LabDeltaE 模式下的色差度量公式：CIEDE2000 修正了人眼色度非均匀性，更贴合工业印刷与表面涂装质检标准。")]
[OperatorParam("RefL", "Ref L", "double", DefaultValue = 0.0, Description = "LabDeltaE 模式下的标准参考色明度分量 L*（通常 0~100；未连接 ReferenceColor 端口时需同时提供 RefL/RefA/RefB）。")]
[OperatorParam("RefA", "Ref A", "double", DefaultValue = 0.0, Description = "LabDeltaE 模式下的标准参考色红绿轴色度分量 a*（正值偏红，负值偏绿）。")]
[OperatorParam("RefB", "Ref B", "double", DefaultValue = 0.0, Description = "LabDeltaE 模式下的标准参考色黄蓝轴色度分量 b*（正值偏黄，负值偏蓝）。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域左上角水平坐标（px，超出图像边界部分会自动裁剪）。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域左上角垂直坐标（px，超出图像边界部分会自动裁剪）。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域宽度（px，设为 0 时自动延伸至图像右边界）。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Description = "颜色分析感兴趣区域高度（px，设为 0 时自动延伸至图像下边界）。")]
[OperatorParam("WhiteBalanceTolerance", "White Balance Tolerance", "double", DefaultValue = 12.0, Min = 0.0, Max = 255.0, Description = "灰世界白平衡诊断的 BGR 三通道均值最大极差容差（0~255 灰度级，超过该容差则标记白平衡状态为 Suspect）。")]
[OperatorParameterRule("ColorSpace", DisabledWhenAll = new[] { "AnalysisMode!=Average", "AnalysisMode!=Range" }, HiddenWhenAll = new[] { "AnalysisMode!=Average", "AnalysisMode!=Range" }, IgnoredWhenAll = new[] { "AnalysisMode!=Average", "AnalysisMode!=Range" }, ReasonCode = "COLOR_DET_COLOR_SPACE_ONLY_IN_AVERAGE_OR_RANGE")]
[OperatorParameterRule("HueLow", DisabledWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, HiddenWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, IgnoredWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, ReasonCode = "COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV")]
[OperatorParameterRule("HueHigh", DisabledWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, HiddenWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, IgnoredWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, ReasonCode = "COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV")]
[OperatorParameterRule("SatLow", DisabledWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, HiddenWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, IgnoredWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, ReasonCode = "COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV")]
[OperatorParameterRule("SatHigh", DisabledWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, HiddenWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, IgnoredWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, ReasonCode = "COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV")]
[OperatorParameterRule("ValLow", DisabledWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, HiddenWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, IgnoredWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, ReasonCode = "COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV")]
[OperatorParameterRule("ValHigh", DisabledWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, HiddenWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, IgnoredWhenAll = new[] { "AnalysisMode!=Range", "AnalysisMode!=HsvInspection" }, ReasonCode = "COLOR_DET_RANGE_THRESHOLDS_ONLY_IN_RANGE_OR_HSV")]
[OperatorParameterRule("DominantK", DisabledWhenAll = new[] { "AnalysisMode!=Dominant" }, HiddenWhenAll = new[] { "AnalysisMode!=Dominant" }, IgnoredWhenAll = new[] { "AnalysisMode!=Dominant" }, ReasonCode = "COLOR_DET_DOMINANT_K_ONLY_IN_DOMINANT_MODE")]
[OperatorParameterRule("DeltaEMethod", DisabledWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, HiddenWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, ReasonCode = "COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE")]
[OperatorParameterRule("RefL", DisabledWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, HiddenWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, SatisfiedByInputPorts = new[] { "ReferenceColor" }, ReasonCode = "COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE")]
[OperatorParameterRule("RefA", DisabledWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, HiddenWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, SatisfiedByInputPorts = new[] { "ReferenceColor" }, ReasonCode = "COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE")]
[OperatorParameterRule("RefB", DisabledWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, HiddenWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "AnalysisMode!=LabDeltaE" }, SatisfiedByInputPorts = new[] { "ReferenceColor" }, ReasonCode = "COLOR_DET_LAB_PARAMS_ONLY_IN_LAB_DELTA_E_MODE")]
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
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required."));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid."));
        }

        if (!TryConvertToPhysicalBgr8U(src, out var bgr, out var imageError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        using (bgr)
        {
            if (!ColorDetectionCore.TryResolveParameters(@operator, out var parameters, out var paramError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(paramError));
            }

            if (!ColorDetectionCore.TryClipRoi(
                    parameters.RoiX,
                    parameters.RoiY,
                    parameters.RoiW,
                    parameters.RoiH,
                    bgr.Width,
                    bgr.Height,
                    out var coreRoi,
                    out var roiError))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(roiError));
            }

            var roi = new Rect(coreRoi.X, coreRoi.Y, coreRoi.Width, coreRoi.Height);
            var result = parameters.Mode switch
            {
                ColorDetectionAnalysisMode.LabDeltaE => AnalyzeLabDeltaE(
                    bgr,
                    roi,
                    @operator,
                    inputs,
                    parameters.CanonicalDeltaEMethod,
                    parameters.WhiteBalanceTolerance),
                ColorDetectionAnalysisMode.HsvInspection => AnalyzeHsvInspection(
                    bgr,
                    roi,
                    parameters),
                ColorDetectionAnalysisMode.Dominant => AnalyzeDominantColors(
                    bgr,
                    roi,
                    parameters.DominantK,
                    parameters.WhiteBalanceTolerance),
                ColorDetectionAnalysisMode.Range => AnalyzeColorRange(
                    bgr,
                    roi,
                    parameters),
                _ => AnalyzeAverageColor(
                    bgr,
                    roi,
                    parameters.CanonicalColorSpace,
                    parameters.WhiteBalanceTolerance)
            };

            return Task.FromResult(result);
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        ColorDetectionCore.ValidateParameters(@operator);

    /// <summary>
    /// 计算 OpenCV 8U HSV Hue ([0, 180)) 的圆周均值，避免红色跨 0°/180° 边界时算术均值偏色至 90° 青色。
    /// </summary>
    private static double ComputeCircularHueMean(Mat hsv, Mat? mask, double fallbackHue)
    {
        if (hsv.Empty() || hsv.Depth() != MatType.CV_8U || hsv.Channels() < 1)
        {
            return fallbackHue;
        }

        const double toRad = Math.PI / 90.0; // 2*PI / 180
        var rows = hsv.Rows;
        var cols = hsv.Cols;
        var channels = hsv.Channels();
        double sinSum = 0.0;
        double cosSum = 0.0;
        long count = 0;

        unsafe
        {
            var hsvBase = (byte*)hsv.DataPointer;
            var hsvStep = (long)hsv.Step();
            var maskBase = mask != null && !mask.Empty() ? (byte*)mask.DataPointer : null;
            var maskStep = mask != null && !mask.Empty() ? (long)mask.Step() : 0L;

            for (var y = 0; y < rows; y++)
            {
                var hsvRow = hsvBase + (y * hsvStep);
                var maskRow = maskBase != null ? maskBase + (y * maskStep) : null;
                for (var x = 0; x < cols; x++)
                {
                    if (maskRow != null && maskRow[x] == 0)
                    {
                        continue;
                    }

                    var h = hsvRow[x * channels];
                    var angle = h * toRad;
                    sinSum += Math.Sin(angle);
                    cosSum += Math.Cos(angle);
                    count++;
                }
            }
        }

        if (count == 0 || (Math.Abs(sinSum) < 1e-12 && Math.Abs(cosSum) < 1e-12))
        {
            return fallbackHue;
        }

        var meanAngle = Math.Atan2(sinSum, cosSum);
        if (meanAngle < 0.0)
        {
            meanAngle += 2.0 * Math.PI;
        }

        var hue = meanAngle / toRad;
        return hue >= 180.0 ? 0.0 : hue;
    }

    private OperatorExecutionOutput AnalyzeAverageColor(
        Mat bgr,
        Rect roi,
        string colorSpace,
        double whiteBalanceTolerance)
    {
        var isLab = string.Equals(colorSpace, "Lab", StringComparison.OrdinalIgnoreCase);
        using var roiView = new Mat(bgr, roi);
        using var converted = new Mat();
        Cv2.CvtColor(roiView, converted, isLab ? ColorConversionCodes.BGR2Lab : ColorConversionCodes.BGR2HSV);
        var mean = Cv2.Mean(converted);
        var meanHueOrL = isLab ? mean.Val0 : ComputeCircularHueMean(converted, null, mean.Val0);

        var info = isLab
            ? string.Create(CultureInfo.InvariantCulture, $"L:{mean.Val0:F1} a:{mean.Val1:F1} b:{mean.Val2:F1}")
            : string.Create(CultureInfo.InvariantCulture, $"H:{meanHueOrL:F1} S:{mean.Val1:F1} V:{mean.Val2:F1}");

        var meanColor = isLab
            ? new Dictionary<string, object>
            {
                { "L", mean.Val0 },
                { "a", mean.Val1 },
                { "b", mean.Val2 }
            }
            : new Dictionary<string, object>
            {
                { "Hue", meanHueOrL },
                { "Saturation", mean.Val1 },
                { "Value", mean.Val2 }
            };

        var whiteBalance = EvaluateWhiteBalance(bgr, roi, whiteBalanceTolerance);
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

        var resultImage = bgr.Clone();
        try
        {
            Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
            Cv2.PutText(resultImage, info, new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.7, new Scalar(0, 255, 0), 2);
            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput AnalyzeDominantColors(
        Mat bgr,
        Rect roi,
        int k,
        double whiteBalanceTolerance)
    {
        using var roiView = new Mat(bgr, roi);
        var (sampleW, sampleH) = ColorDetectionCore.ComputeDownsampleDimensions(
            roi.Width,
            roi.Height,
            ColorDetectionCore.MaxDominantSampleSide);

        using var resized = (sampleW == roi.Width && sampleH == roi.Height)
            ? null
            : new Mat();
        if (resized != null)
        {
            Cv2.Resize(roiView, resized, new Size(sampleW, sampleH), 0, 0, InterpolationFlags.Area);
        }

        var sampleMat = resized ?? roiView;
        var samples = new BgrByteSample[sampleMat.Rows * sampleMat.Cols];
        var indexer = sampleMat.GetGenericIndexer<Vec3b>();
        var sampleIndex = 0;
        for (var y = 0; y < sampleMat.Rows; y++)
        {
            for (var x = 0; x < sampleMat.Cols; x++)
            {
                var pixel = indexer[y, x];
                samples[sampleIndex++] = new BgrByteSample(pixel.Item0, pixel.Item1, pixel.Item2);
            }
        }

        var clusters = ColorDetectionCore.ExtractDominantColors(samples, k);
        var dominantColors = new List<Dictionary<string, object>>(clusters.Count);
        for (var i = 0; i < clusters.Count; i++)
        {
            var cluster = clusters[i];
            dominantColors.Add(new Dictionary<string, object>
            {
                { "Rank", cluster.Rank },
                { "Percentage", cluster.Percentage },
                { "B", cluster.B },
                { "G", cluster.G },
                { "R", cluster.R },
                { "Hex", cluster.Hex }
            });
        }

        var whiteBalance = EvaluateWhiteBalance(bgr, roi, whiteBalanceTolerance);
        var diagnostics = CreateDiagnostics("Dominant", "BGR", roi, 1.0, whiteBalance);
        diagnostics["RequestedK"] = k;
        diagnostics["EffectiveK"] = clusters.Count;
        diagnostics["SampleCount"] = samples.Length;

        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "Dominant" },
            { "AnalysisMode", "Dominant" },
            { "ColorSpace", "BGR" },
            { "PrimaryData", dominantColors },
            { "K", k },
            { "EffectiveK", clusters.Count },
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
            { "Diagnostics", diagnostics }
        };

        var resultImage = bgr.Clone();
        try
        {
            Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
            var bars = ColorDetectionCore.ComputeDominantColorBars(resultImage.Width, resultImage.Height, clusters, maxBars: 5);
            for (var i = 0; i < bars.Count; i++)
            {
                var bar = bars[i];
                var rect = new Rect(bar.X, bar.Y, bar.Width, bar.Height);
                Cv2.Rectangle(resultImage, rect, new Scalar(bar.B, bar.G, bar.R), -1);
                if (bar.Width >= 2 && bar.Height >= 2)
                {
                    Cv2.Rectangle(resultImage, rect, Scalar.White, 1);
                }
            }

            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput AnalyzeColorRange(
        Mat bgr,
        Rect roi,
        ColorDetectionParameters parameters)
    {
        var colorSpace = parameters.CanonicalColorSpace;
        var isHsv = string.Equals(colorSpace, "HSV", StringComparison.OrdinalIgnoreCase);

        using var roiView = new Mat(bgr, roi);
        using var converted = new Mat();
        Cv2.CvtColor(roiView, converted, isHsv ? ColorConversionCodes.BGR2HSV : ColorConversionCodes.BGR2Lab);

        using var mask = isHsv
            ? CreateHueWrappedMask(
                converted,
                parameters.HueLow,
                parameters.HueHigh,
                parameters.SatLow,
                parameters.SatHigh,
                parameters.ValLow,
                parameters.ValHigh)
            : CreateSimpleMask(
                converted,
                parameters.HueLow,
                parameters.HueHigh,
                parameters.SatLow,
                parameters.SatHigh,
                parameters.ValLow,
                parameters.ValHigh);

        var totalPixels = Math.Max(1L, (long)mask.Rows * mask.Cols);
        var matchedPixels = Cv2.CountNonZero(mask);
        var coverage = (double)matchedPixels / totalPixels;
        var mean = matchedPixels > 0 ? Cv2.Mean(converted, mask) : new Scalar(0, 0, 0);
        var meanCh1 = matchedPixels > 0 && isHsv ? ComputeCircularHueMean(converted, mask, mean.Val0) : mean.Val0;
        var whiteBalance = EvaluateWhiteBalance(bgr, roi, parameters.WhiteBalanceTolerance);

        var meanColor = new Dictionary<string, object>
        {
            { "Channel1", meanCh1 },
            { "Channel2", mean.Val1 },
            { "Channel3", mean.Val2 }
        };
        var rangeData = new Dictionary<string, object>
        {
            { "Coverage", coverage },
            { "MatchedPixels", matchedPixels },
            { "TotalPixels", totalPixels },
            { "HueLow", parameters.HueLow },
            { "HueHigh", parameters.HueHigh },
            { "SatLow", parameters.SatLow },
            { "SatHigh", parameters.SatHigh },
            { "ValLow", parameters.ValLow },
            { "ValHigh", parameters.ValHigh }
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

        var resultImage = bgr.Clone();
        try
        {
            using var highlighted = new Mat();
            Cv2.CvtColor(mask, highlighted, ColorConversionCodes.GRAY2BGR);
            Cv2.BitwiseAnd(roiView, highlighted, highlighted);

            using var overlayRoi = new Mat(resultImage, roi);
            Cv2.AddWeighted(roiView, 0.7, highlighted, 0.3, 0, overlayRoi);
            Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
            var label = string.Create(CultureInfo.InvariantCulture, $"Range:{coverage * 100.0:F1}%");
            Cv2.PutText(resultImage, label, new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput AnalyzeHsvInspection(
        Mat bgr,
        Rect roi,
        ColorDetectionParameters parameters)
    {
        using var roiView = new Mat(bgr, roi);
        using var hsv = new Mat();
        Cv2.CvtColor(roiView, hsv, ColorConversionCodes.BGR2HSV);

        using var mask = CreateHueWrappedMask(
            hsv,
            parameters.HueLow,
            parameters.HueHigh,
            parameters.SatLow,
            parameters.SatHigh,
            parameters.ValLow,
            parameters.ValHigh);
        var totalPixels = Math.Max(1L, (long)mask.Rows * mask.Cols);
        var matchedPixels = Cv2.CountNonZero(mask);
        var coverage = (double)matchedPixels / totalPixels;
        var mean = matchedPixels > 0 ? Cv2.Mean(hsv, mask) : new Scalar(0, 0, 0);
        var meanHue = matchedPixels > 0 ? ComputeCircularHueMean(hsv, mask, mean.Val0) : 0.0;
        var whiteBalance = EvaluateWhiteBalance(bgr, roi, parameters.WhiteBalanceTolerance);

        var meanColor = new Dictionary<string, object>
        {
            { "Hue", meanHue },
            { "Saturation", mean.Val1 },
            { "Value", mean.Val2 }
        };
        var summary = string.Create(CultureInfo.InvariantCulture, $"HSV coverage {coverage * 100.0:F1}%");
        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "HsvInspection" },
            { "AnalysisMode", "HsvInspection" },
            { "ColorSpace", "HSV" },
            { "PrimaryData", meanColor },
            { "Coverage", coverage },
            { "Summary", summary },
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

        var resultImage = bgr.Clone();
        try
        {
            using var highlighted = new Mat();
            Cv2.CvtColor(mask, highlighted, ColorConversionCodes.GRAY2BGR);
            Cv2.BitwiseAnd(roiView, highlighted, highlighted);

            using var overlayRoi = new Mat(resultImage, roi);
            Cv2.AddWeighted(roiView, 0.65, highlighted, 0.35, 0, overlayRoi);
            Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
            var label = string.Create(CultureInfo.InvariantCulture, $"HSV:{coverage * 100.0:F1}%");
            Cv2.PutText(resultImage, label, new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput AnalyzeLabDeltaE(
        Mat bgr,
        Rect roi,
        Operator @operator,
        Dictionary<string, object>? inputs,
        string deltaEMethod,
        double whiteBalanceTolerance)
    {
        if (!ColorDetectionCore.TryResolveReferenceLab(@operator, inputs, out var referenceLab, out var refError))
        {
            return OperatorExecutionOutput.Failure(refError);
        }

        var meanLab = CieLabConverter.ComputeMeanLabBgr8U(bgr, roi);
        var deltaE = deltaEMethod.Equals("CIE76", StringComparison.OrdinalIgnoreCase)
            ? ColorDifference.DeltaE76(meanLab, referenceLab)
            : ColorDifference.DeltaE00(meanLab, referenceLab);

        var whiteBalance = EvaluateWhiteBalance(bgr, roi, whiteBalanceTolerance);
        var meanColor = new Dictionary<string, object>
        {
            { "L", meanLab.L },
            { "A", meanLab.A },
            { "B", meanLab.B }
        };

        var diagnostics = CreateDiagnostics("LabDeltaE", "Lab", roi, 1.0, whiteBalance);
        diagnostics["ReferenceProvided"] = true;
        diagnostics["DeltaEMethod"] = deltaEMethod;
        diagnostics["ReferenceL"] = referenceLab.L;
        diagnostics["ReferenceA"] = referenceLab.A;
        diagnostics["ReferenceB"] = referenceLab.B;

        var summary = string.Create(CultureInfo.InvariantCulture, $"DeltaE {deltaE:F2}");
        var colorInfo = new Dictionary<string, object>
        {
            { "Mode", "LabDeltaE" },
            { "AnalysisMode", "LabDeltaE" },
            { "ColorSpace", "Lab" },
            { "PrimaryData", meanColor },
            { "Summary", summary },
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

        var resultImage = bgr.Clone();
        try
        {
            Cv2.Rectangle(resultImage, roi, new Scalar(0, 255, 255), 2);
            var label = string.Create(CultureInfo.InvariantCulture, $"DeltaE:{deltaE:F2}");
            Cv2.PutText(resultImage, label, new Point(roi.X, Math.Max(20, roi.Y - 6)), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 2);
            return OperatorExecutionOutput.Success(CreateImageOutput(resultImage, output));
        }
        catch
        {
            resultImage.Dispose();
            throw;
        }
    }

    private static bool TryConvertToPhysicalBgr8U(Mat src, out Mat bgr8, out string error)
    {
        bgr8 = null!;
        error = string.Empty;

        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
        {
            error = $"IMAGE_DEPTH_UNSUPPORTED: Depth={depth} is not supported for ColorDetection. Supported depths: CV_8U, CV_16U, CV_32F.";
            return false;
        }

        var channels = src.Channels();
        if (channels is not (1 or 3 or 4))
        {
            error = $"IMAGE_CHANNELS_UNSUPPORTED: Channels={channels} is not supported for ColorDetection. Supported channels: 1, 3, 4.";
            return false;
        }

        if (depth == MatType.CV_32F && !Cv2.CheckRange(src, quiet: true))
        {
            error = "IMAGE_NONFINITE_INPUT: Input CV_32F image contains NaN or Infinity values.";
            return false;
        }

        if (depth == MatType.CV_8U)
        {
            bgr8 = OperatorImageDepthHelper.EnsureBgrColor(src);
            return true;
        }

        var scale = depth == MatType.CV_16U ? (255.0 / ushort.MaxValue) : 255.0;
        var converted = new Mat();
        try
        {
            if (channels == 1)
            {
                using var gray8 = new Mat();
                src.ConvertTo(gray8, MatType.CV_8UC1, scale, 0.0);
                Cv2.CvtColor(gray8, converted, ColorConversionCodes.GRAY2BGR);
            }
            else if (channels == 3)
            {
                src.ConvertTo(converted, MatType.CV_8UC3, scale, 0.0);
            }
            else
            {
                using var bgrSourceDepth = new Mat();
                Cv2.CvtColor(src, bgrSourceDepth, ColorConversionCodes.BGRA2BGR);
                bgrSourceDepth.ConvertTo(converted, MatType.CV_8UC3, scale, 0.0);
            }

            bgr8 = converted;
            return true;
        }
        catch
        {
            converted.Dispose();
            throw;
        }
    }

    private static Mat CreateSimpleMask(Mat converted, int low0, int high0, int low1, int high1, int low2, int high2)
    {
        var mask = new Mat();
        try
        {
            Cv2.InRange(converted, new Scalar(low0, low1, low2), new Scalar(high0, high1, high2), mask);
            return mask;
        }
        catch
        {
            mask.Dispose();
            throw;
        }
    }

    private static Mat CreateHueWrappedMask(
        Mat hsv,
        int hueLow,
        int hueHigh,
        int satLow,
        int satHigh,
        int valLow,
        int valHigh)
    {
        if (hueLow <= hueHigh)
        {
            return CreateSimpleMask(hsv, hueLow, hueHigh, satLow, satHigh, valLow, valHigh);
        }

        using var lowerWrap = CreateSimpleMask(hsv, 0, hueHigh, satLow, satHigh, valLow, valHigh);
        using var upperWrap = CreateSimpleMask(hsv, hueLow, 180, satLow, satHigh, valLow, valHigh);
        var mask = new Mat();
        try
        {
            Cv2.BitwiseOr(lowerWrap, upperWrap, mask);
            return mask;
        }
        catch
        {
            mask.Dispose();
            throw;
        }
    }

    private static WhiteBalanceEvaluation EvaluateWhiteBalance(Mat bgr, Rect roi, double tolerance)
    {
        using var roiView = new Mat(bgr, roi);
        var mean = Cv2.Mean(roiView);
        return ColorDetectionCore.EvaluateWhiteBalance(mean.Val0, mean.Val1, mean.Val2, tolerance);
    }

    private static Dictionary<string, object> CreateDiagnostics(
        string mode,
        string colorSpace,
        Rect roi,
        double coverage,
        WhiteBalanceEvaluation whiteBalance)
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
}
