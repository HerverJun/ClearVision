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
    DisplayName = "颜色测量",
    Description = "在选定 ROI 内统计 Lab 色差或 HSV 颜色特征。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "color-measure",
    Keywords = new[] { "color", "deltaE", "lab", "hsv" },
    Version = "2.1.0"
)]
[AlgorithmInfo(
    Name = "ROI 感知均匀 CIE Lab 色差计量与 HSV 圆周方向统计",
    CoreApi = "ColorMeasurementCore（Bgr8ToLab / Bgr16ToLab / NormalizedBgrToLab / NormalizedBgrToHsv / DeltaE76 / DeltaE00 / TryResolveRoi）, CieLabConverter, MeasurementStatisticsHelper, Cv2.CvtColor",
    ImplementationStrategy = "裁剪有效 ROI 并统一为保持原位深的三通道 BGR（支持 CV_8U / CV_16U / CV_32F 灰度、BGR、BGRA 输入）：LabDeltaE 模式按位深物理满量程（/255、/65535、[0,1]）转换至标准 sRGB/D65 CIE L*a*b*（8 位路径启用 24 位 RGB 缓存），单遍同步统计均值、标准差与最多 4096 点等步长抽样（Welford 在线方差）的 ΔE76/CIEDE2000 标准误；HsvStats 模式剔除低饱和/低明度（<12/255）无彩像素后计算圆周矢量平均色调角与圆周标准差，并通过零拷贝共享图像视图直通输出。",
    TimeComplexity = "O(W_roi * H_roi)（ROI 像素单遍遍历与等步长色差抽样）",
    TypicalLatency = "常规 200×200 ROI 约 0.5~2.5 ms",
    SpaceComplexity = "O(U)（8 位 Lab 模式下 U 为 ROI 内唯一颜色缓存项数，高深位 Lab/HSV 模式 O(1) 零中间缓冲，原图共享视图零拷贝直通）",
    SuitableUseCases = new[] { "注塑件、印刷品、涂装表面或指示灯在固定 ROI 内相对标准色板的 CIEDE2000 色差检验。", "彩色线序、色环或药片分类所需的抗 0°/360° 环绕跳变圆周平均色调与饱和度统计。" },
    UnsuitableUseCases = new[] { "未经白平衡锁定与固定光源标定的开放自然光场景绝对色度计量。", "ROI 内同时包含大面积背景杂色与细小目标、未做前景掩膜分割的混合区域平均测色。" },
    KnownLimitations = new[] { "BGR 转 CIE Lab 默认按标准 sRGB/D65 假设转换（CV_32F 按 [0,1] 物理域解释），高精度绝对色度测量需配合工业相机色彩标定。", "HsvStats 模式下当全部像素饱和度或明度低于 12/255（如纯黑、纯白、中性灰）时，HueValid 输出 false 且 HueMean 为 NaN。" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorImageContractProvider(typeof(ColorMeasurementImageContractProvider))]
[OperatorGenerationDependency(typeof(ColorMeasurementCore))]
[OperatorGenerationDependency(typeof(CieLabConverter))]
[OperatorGenerationDependency(typeof(MeasurementStatisticsHelper))]
[OperatorGenerationDependency(typeof(ImageContractVariantFactory))]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行 ROI 颜色统计或色差测量的输入图像（支持 CV_8U / CV_16U / CV_32F 的单通道灰度、BGR 或 BGRA 图像）。")]
[InputPort("ReferenceColor", "Reference Color", PortDataType.Any, IsRequired = false, Description = "标准参考 Lab 颜色（支持含 L/A/B 键的字典或长度为 3 的 double[]/float[] 数组）；未提供时回退使用 RefL/RefA/RefB 参数。")]
[OutputPort("LabMean", "Lab 均值", PortDataType.Any, Description = "ROI 像素转换至 CIE L*a*b* 空间的均值字典（Dictionary<string, object>，含 L、A、B 浮点分量）；HsvStats 模式下为空字典。")]
[OutputPort("ReferenceLab", "参考 Lab", PortDataType.Any, Description = "参与色差对比的参考 CIE L*a*b* 字典（Dictionary<string, object>，含 L、A、B 分量）；HsvStats 模式下为空字典。")]
[OutputPort("DeltaE", "色差 DeltaE", PortDataType.Float, Description = "ROI 平均 Lab 颜色与参考颜色之间的色差值（ΔE76 或 ΔE00）；HsvStats 模式下为 NaN。")]
[OutputPort("HueMean", "色调均值", PortDataType.Float, Description = "HsvStats 模式下有效彩色像素的圆周矢量平均色调角（deg，范围 0°~360°）；无有效像素或 LabDeltaE 模式下为 NaN。")]
[OutputPort("SaturationMean", "饱和度均值", PortDataType.Float, Description = "HsvStats 模式下 ROI 像素的平均饱和度百分比（范围 0~100）；LabDeltaE 模式下为 NaN。")]
[OutputPort("ValueMean", "明度均值", PortDataType.Float, Description = "HsvStats 模式下 ROI 像素的平均明度百分比（范围 0~100）；LabDeltaE 模式下为 NaN。")]
[OutputPort("HueValid", "色调有效", PortDataType.Boolean, Description = "指示 HsvStats 模式下是否存在满足最小饱和度与明度门限（S≥12/255 且 V≥12/255）的有效色调像素。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "共享引用的输入原图零拷贝视图（ImageWrapper 共享视图）。")]
[OperatorParam("MeasurementMode", "Measurement Mode", "enum", DefaultValue = "LabDeltaE", Options = new[] { "LabDeltaE|Lab 色差测量", "HsvStats|HSV 颜色统计" }, Description = "颜色测量模式：LabDeltaE 计算 CIE L*a*b* 均值与色差，HsvStats 统计圆周色调、饱和度与明度。")]
[OperatorParam("DeltaEMethod", "DeltaE Method", "enum", DefaultValue = "CIEDE2000", Options = new[] { "CIE76|CIE76 欧氏色差", "CIEDE2000|CIEDE2000 感知均匀色差" }, Description = "LabDeltaE 模式下采用的标准色差计算公式，工业涂装与印刷色差质检推荐使用 CIEDE2000。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Description = "颜色测量矩形 ROI 的左上角 X 像素坐标（px），超出图像边界时自动裁剪。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Description = "颜色测量矩形 ROI 的左上角 Y 像素坐标（px），超出图像边界时自动裁剪。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Min = 0, Description = "颜色测量矩形 ROI 的像素宽度（px）；设为 0 表示从 RoiX 自动延伸至图像右边界。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Min = 0, Description = "颜色测量矩形 ROI 的像素高度（px）；设为 0 表示从 RoiY 自动延伸至图像下边界。")]
[OperatorParam("RefL", "Ref L", "double", DefaultValue = 0.0, Min = 0.0, Max = 100.0, Description = "未连接完整 ReferenceColor 输入时的参考 CIE L* 明度分量（标准范围 0~100）。")]
[OperatorParam("RefA", "Ref A", "double", DefaultValue = 0.0, Description = "未连接完整 ReferenceColor 输入时的参考 CIE a* 红绿轴色度分量（负值偏绿，正值偏红）。")]
[OperatorParam("RefB", "Ref B", "double", DefaultValue = 0.0, Description = "未连接完整 ReferenceColor 输入时的参考 CIE b* 黄蓝轴色度分量（负值偏蓝，正值偏黄）。")]
[OperatorParameterRule("DeltaEMethod", DisabledWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, HiddenWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, ReasonCode = "COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE")]
[OperatorParameterRule("RefL", DisabledWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, HiddenWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, SatisfiedByInputPorts = new[] { "ReferenceColor" }, ReasonCode = "COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE")]
[OperatorParameterRule("RefA", DisabledWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, HiddenWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, SatisfiedByInputPorts = new[] { "ReferenceColor" }, ReasonCode = "COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE")]
[OperatorParameterRule("RefB", DisabledWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, HiddenWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, IgnoredWhenAll = new[] { "MeasurementMode!=LabDeltaE" }, SatisfiedByInputPorts = new[] { "ReferenceColor" }, ReasonCode = "COLOR_MEAS_LAB_PARAMS_ONLY_IN_LAB_MODE")]
public class ColorMeasurementOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.ColorMeasurement;

    public ColorMeasurementOperator(ILogger<ColorMeasurementOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));

        var src = imageWrapper.GetMat();
        if (src.Empty()) return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));

        var depth = src.Depth();
        if (depth != MatType.CV_8U && depth != MatType.CV_16U && depth != MatType.CV_32F)
            return Task.FromResult(OperatorExecutionOutput.Failure($"Unsupported image depth: {depth}. Expected CV_8U, CV_16U, or CV_32F."));

        var channels = src.Channels();
        if (channels is not (1 or 3 or 4))
            return Task.FromResult(OperatorExecutionOutput.Failure($"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels."));

        var measurementMode = ColorMeasurementCore.ResolveMeasurementMode(@operator);
        if (measurementMode == null)
            return Task.FromResult(OperatorExecutionOutput.Failure("MeasurementMode must be LabDeltaE or HsvStats"));

        if (!ColorMeasurementCore.TryResolveRoi(@operator, src.Width, src.Height, out var colorRoi, out var roiError))
            return Task.FromResult(OperatorExecutionOutput.Failure(roiError));

        using var roiSource = new Mat(src, new Rect(colorRoi.X, colorRoi.Y, colorRoi.Width, colorRoi.Height));
        using var roiMat = EnsureColorImage(roiSource);

        Dictionary<string, object> output;
        if (measurementMode == "LabDeltaE")
        {
            var deltaEMethod = ColorMeasurementCore.ResolveDeltaEMethod(@operator);
            if (deltaEMethod == null) return Task.FromResult(OperatorExecutionOutput.Failure("DeltaEMethod must be CIE76 or CIEDE2000"));
            if (!ColorMeasurementCore.TryResolveReferenceLab(@operator, inputs, out var referenceValue, out var refError))
                return Task.FromResult(OperatorExecutionOutput.Failure(refError));
            if (!TryMeasureLabDeltaE(roiMat, referenceValue, deltaEMethod, cancellationToken, out output, out var labError))
                return Task.FromResult(OperatorExecutionOutput.Failure(labError));
        }
        else if (!TryMeasureHsvStats(roiMat, cancellationToken, out output, out var hsvError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(hsvError));
        }

        output["MeasurementMode"] = measurementMode;
        output["StatusCode"] = "OK";
        output["StatusMessage"] = "Success";
        var measurementUncertainty = TryReadMeasurementUncertainty(output);
        output["Confidence"] = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(measurementUncertainty);
        output["UncertaintyPx"] = measurementUncertainty;
        return Task.FromResult(OperatorExecutionOutput.Success(CreateSharedImageOutput(imageWrapper, src, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator) => ColorMeasurementCore.ValidateParameters(@operator);

    private static Mat EnsureColorImage(Mat src)
    {
        if (src.Channels() == 3) return new Mat(src, new Rect(0, 0, src.Width, src.Height));
        var color = new Mat();
        try
        {
            Cv2.CvtColor(src, color, src.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
            return color;
        }
        catch
        {
            color.Dispose();
            throw;
        }
    }

    private static Dictionary<string, object> CreateSharedImageOutput(ImageWrapper imageWrapper, Mat src, Dictionary<string, object> additionalData)
    {
        var output = new Dictionary<string, object> { { "Image", imageWrapper.CreateSharedView() }, { "Width", src.Width }, { "Height", src.Height } };
        foreach (var kvp in additionalData) output.TryAdd(kvp.Key, kvp.Value);
        return output;
    }

    private static bool TryMeasureLabDeltaE(
        Mat roiMat,
        CieLab referenceValue,
        string deltaEMethod,
        CancellationToken cancellationToken,
        out Dictionary<string, object> output,
        out string error)
    {
        output = null!;
        error = string.Empty;
        var useCie76 = deltaEMethod.Equals("CIE76", StringComparison.OrdinalIgnoreCase);
        var accumulator = new ColorLabStatsAccumulator(roiMat.Rows * roiMat.Cols, referenceValue, useCie76);
        var depth = roiMat.Depth();

        if (depth == MatType.CV_8U)
        {
            var indexer = roiMat.GetGenericIndexer<Vec3b>();
            var labCache = new Dictionary<int, CieLab>(capacity: 256);
            for (var y = 0; y < roiMat.Rows; y++)
            {
                if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < roiMat.Cols; x++)
                {
                    var p = indexer[y, x];
                    var key = p.Item0 | (p.Item1 << 8) | (p.Item2 << 16);
                    if (!labCache.TryGetValue(key, out var lab))
                    {
                        lab = ColorMeasurementCore.Bgr8ToLab(p.Item0, p.Item1, p.Item2);
                        labCache[key] = lab;
                    }
                    accumulator.AddLab(lab);
                }
            }
        }
        else if (depth == MatType.CV_16U)
        {
            var indexer = roiMat.GetGenericIndexer<Vec3w>();
            for (var y = 0; y < roiMat.Rows; y++)
            {
                if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < roiMat.Cols; x++)
                {
                    var p = indexer[y, x];
                    accumulator.AddLab(ColorMeasurementCore.Bgr16ToLab(p.Item0, p.Item1, p.Item2));
                }
            }
        }
        else
        {
            var indexer = roiMat.GetGenericIndexer<Vec3f>();
            for (var y = 0; y < roiMat.Rows; y++)
            {
                if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < roiMat.Cols; x++)
                {
                    var p = indexer[y, x];
                    if (!float.IsFinite(p.Item0) || !float.IsFinite(p.Item1) || !float.IsFinite(p.Item2))
                    {
                        error = "Input image contains non-finite floating-point pixel values";
                        return false;
                    }
                    accumulator.AddLab(ColorMeasurementCore.NormalizedBgrToLab(p.Item0, p.Item1, p.Item2));
                }
            }
        }

        var (labStats, deltaEStats) = accumulator.BuildResult();
        var meanLab = labStats.Mean;
        var deltaE = useCie76 ? ColorMeasurementCore.DeltaE76(meanLab, referenceValue) : ColorMeasurementCore.DeltaE00(meanLab, referenceValue);
        var deltaEStdDev = deltaEStats.SampleCount > 0 ? deltaEStats.StdDev : 0.0;
        var deltaEStdError = deltaEStats.SampleCount > 0 ? deltaEStats.StdError : 0.0;

        output = new Dictionary<string, object>
        {
            { "LabMean", new Dictionary<string, object> { { "L", meanLab.L }, { "A", meanLab.A }, { "B", meanLab.B } } },
            { "LabStdDev", new Dictionary<string, object> { { "L", labStats.StdDev.L }, { "A", labStats.StdDev.A }, { "B", labStats.StdDev.B } } },
            { "ReferenceLab", new Dictionary<string, object> { { "L", referenceValue.L }, { "A", referenceValue.A }, { "B", referenceValue.B } } },
            { "DeltaE", deltaE },
            { "DeltaEStdDev", deltaEStdDev },
            { "DeltaEStdError", deltaEStdError },
            { "SampleCount", labStats.SampleCount },
            { "DeltaESampleCount", deltaEStats.SampleCount },
            { "HueMean", double.NaN },
            { "SaturationMean", double.NaN },
            { "ValueMean", double.NaN },
            { "HueValid", false },
            { "MeasurementUncertainty", deltaEStdError }
        };
        return true;
    }

    private static bool TryMeasureHsvStats(Mat roiMat, CancellationToken cancellationToken, out Dictionary<string, object> output, out string error)
    {
        output = null!;
        error = string.Empty;
        HsvStatistics stats;
        var depth = roiMat.Depth();

        if (depth == MatType.CV_8U)
        {
            using var hsv = new Mat();
            Cv2.CvtColor(roiMat, hsv, ColorConversionCodes.BGR2HSV);
            var indexer = hsv.GetGenericIndexer<Vec3b>();
            var accumulator = ColorHsvStatsAccumulator.CreateForByteDomain();
            for (var y = 0; y < hsv.Rows; y++)
            {
                if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < hsv.Cols; x++)
                {
                    var p = indexer[y, x];
                    accumulator.AddOpenCvByteHsv(p.Item0, p.Item1, p.Item2);
                }
            }
            stats = accumulator.BuildResult();
        }
        else if (depth == MatType.CV_16U)
        {
            const double invMax = 1.0 / ushort.MaxValue;
            var indexer = roiMat.GetGenericIndexer<Vec3w>();
            var accumulator = ColorHsvStatsAccumulator.CreateForNormalizedDomain();
            for (var y = 0; y < roiMat.Rows; y++)
            {
                if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < roiMat.Cols; x++)
                {
                    var p = indexer[y, x];
                    accumulator.AddNormalizedBgr(p.Item0 * invMax, p.Item1 * invMax, p.Item2 * invMax);
                }
            }
            stats = accumulator.BuildResult();
        }
        else
        {
            var indexer = roiMat.GetGenericIndexer<Vec3f>();
            var accumulator = ColorHsvStatsAccumulator.CreateForNormalizedDomain();
            for (var y = 0; y < roiMat.Rows; y++)
            {
                if ((y & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
                for (var x = 0; x < roiMat.Cols; x++)
                {
                    var p = indexer[y, x];
                    if (!float.IsFinite(p.Item0) || !float.IsFinite(p.Item1) || !float.IsFinite(p.Item2))
                    {
                        error = "Input image contains non-finite floating-point pixel values";
                        return false;
                    }
                    accumulator.AddNormalizedBgr(p.Item0, p.Item1, p.Item2);
                }
            }
            stats = accumulator.BuildResult();
        }

        output = new Dictionary<string, object>
        {
            { "LabMean", new Dictionary<string, object>() },
            { "ReferenceLab", new Dictionary<string, object>() },
            { "DeltaE", double.NaN },
            { "HueMean", stats.HueMean },
            { "HueCircularStdDeg", stats.HueCircularStdDeg },
            { "HueStdErrorDeg", stats.HueStdErrorDeg },
            { "SaturationMean", stats.SaturationMean },
            { "ValueMean", stats.ValueMean },
            { "HueValid", stats.HueValid },
            { "SampleCount", stats.SampleCount },
            { "MeasurementUncertainty", stats.HueValid ? stats.HueStdErrorDeg : double.NaN }
        };
        return true;
    }

    private static double TryReadMeasurementUncertainty(IReadOnlyDictionary<string, object> output)
    {
        if (!output.TryGetValue("MeasurementUncertainty", out var raw) || raw == null) return double.NaN;
        if (raw is double d) return double.IsFinite(d) ? d : double.NaN;
        return double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
               double.IsFinite(parsed)
            ? parsed
            : double.NaN;
    }
}
