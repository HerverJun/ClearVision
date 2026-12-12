using System.Collections;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Infrastructure.ImageProcessing;
using ClearVision.Product.Infrastructure.Memory;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "颜色测量",
    Description = "在选定 ROI 内统计 Lab 色差或 HSV 颜色特征。",
    CategoryId = OperatorCategoryId.Measurement,
    IconName = "color-measure",
    Keywords = new[] { "color", "deltaE", "lab", "hsv" },
    Version = "2.0.0"
)]
[AlgorithmInfo(
    Name = "ROI 感知均匀 CIE Lab 色差计量与 HSV 圆周方向统计",
    CoreApi = "CieLabConverter.BgrToLab, ColorDifference.DeltaE76 / DeltaE00（色差计算）, MeasurementRoiHelper.ResolveRoi, MeasurementStatisticsHelper, Cv2.CvtColor",
    ImplementationStrategy = "裁剪有效 ROI 并统一为三通道 BGR 后，LabDeltaE 模式通过 24 位 RGB 键值缓存加速逐像素 CIE L*a*b* 转换以统计均值与标准差，结合最多 4096 点等步长抽样（Welford 在线方差）评估像素级 ΔE76/CIEDE2000 标准误；HsvStats 模式剔除低饱和/低明度（S<12 或 V<12）无彩像素后采用正余弦查表计算圆周矢量平均色调角与圆周标准差，并通过零拷贝共享图像视图直通输出。",
    TimeComplexity = "O(W_roi * H_roi)（ROI 像素单遍遍历与等步长色差抽样）",
    TypicalLatency = "常规 200×200 ROI 约 0.5~2.5 ms",
    SpaceComplexity = "O(U)（Lab 模式下 U 为 ROI 内唯一颜色缓存项数，原图共享视图零拷贝直通；HSV 模式为 O(W_roi * H_roi)）",
    SuitableUseCases = new[]
    {
        "注塑件、印刷品、涂装表面或指示灯在固定 ROI 内相对标准色板的 CIEDE2000 色差检验。",
        "彩色线序、色环或药片分类所需的抗 0°/360° 环绕跳变圆周平均色调与饱和度统计。"
    },
    UnsuitableUseCases = new[]
    {
        "未经白平衡锁定与固定光源标定的开放自然光场景绝对色度计量。",
        "ROI 内同时包含大面积背景杂色与细小目标、未做前景掩膜分割的混合区域平均测色。"
    },
    KnownLimitations = new[]
    {
        "BGR 转 CIE Lab 默认按标准 sRGB/D65 假设转换，高精度绝对色度测量需配合工业相机色彩标定。",
        "HsvStats 模式下当全部像素饱和度或明度低于 12/255（如纯黑、纯白、中性灰）时，HueValid 输出 false 且 HueMean 为 NaN。"
    },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Image", "输入图像", PortDataType.Image, IsRequired = true, Description = "待执行 ROI 颜色统计或色差测量的输入图像（支持单通道灰度、BGR 或 BGRA 图像）。")]
[InputPort("ReferenceColor", "Reference Color", PortDataType.Any, IsRequired = false, Description = "标准参考 Lab 颜色（支持含 L/A/B 键的字典或长度为 3 的 double[]/float[] 数组）；未提供时回退使用 RefL/RefA/RefB 参数。")]
[OutputPort("LabMean", "Lab 均值", PortDataType.Any, Description = "ROI 像素转换至 CIE L*a*b* 空间的均值字典（Dictionary<string, object>，含 L、A、B 浮点分量）；HsvStats 模式下为空字典。")]
[OutputPort("ReferenceLab", "参考 Lab", PortDataType.Any, Description = "参与色差对比的参考 CIE L*a*b* 字典（Dictionary<string, object>，含 L、A、B 分量）；HsvStats 模式下为空字典。")]
[OutputPort("DeltaE", "色差 DeltaE", PortDataType.Float, Description = "ROI 平均 Lab 颜色与参考颜色之间的色差值（ΔE76 或 ΔE00）；HsvStats 模式下为 NaN。")]
[OutputPort("HueMean", "色调均值", PortDataType.Float, Description = "HsvStats 模式下有效彩色像素的圆周矢量平均色调角（deg，范围 0°~360°）；无有效像素或 LabDeltaE 模式下为 NaN。")]
[OutputPort("SaturationMean", "饱和度均值", PortDataType.Float, Description = "HsvStats 模式下 ROI 像素的平均饱和度百分比（范围 0~100）；LabDeltaE 模式下为 NaN。")]
[OutputPort("ValueMean", "明度均值", PortDataType.Float, Description = "HsvStats 模式下 ROI 像素的平均明度百分比（范围 0~100）；LabDeltaE 模式下为 NaN。")]
[OutputPort("HueValid", "色调有效", PortDataType.Boolean, Description = "指示 HsvStats 模式下是否存在满足最小饱和度与明度门限（S≥12 且 V≥12）的有效色调像素。")]
[OutputPort("Image", "结果图像", PortDataType.Image, Description = "共享引用的输入原图零拷贝视图（ImageWrapper 共享视图）。")]
[OperatorParam("MeasurementMode", "Measurement Mode", "enum", DefaultValue = "LabDeltaE", Options = new[] { "LabDeltaE|Lab 色差测量", "HsvStats|HSV 颜色统计" }, Description = "颜色测量模式：LabDeltaE 计算 CIE L*a*b* 均值与色差，HsvStats 统计圆周色调、饱和度与明度。")]
[OperatorParam("DeltaEMethod", "DeltaE Method", "enum", DefaultValue = "CIEDE2000", Options = new[] { "CIE76|CIE76 欧氏色差", "CIEDE2000|CIEDE2000 感知均匀色差" }, Description = "LabDeltaE 模式下采用的标准色差计算公式，工业涂装与印刷色差质检推荐使用 CIEDE2000。")]
[OperatorParam("RoiX", "ROI X", "int", DefaultValue = 0, Description = "颜色测量矩形 ROI 的左上角 X 像素坐标（px），超出图像边界时自动裁剪。")]
[OperatorParam("RoiY", "ROI Y", "int", DefaultValue = 0, Description = "颜色测量矩形 ROI 的左上角 Y 像素坐标（px），超出图像边界时自动裁剪。")]
[OperatorParam("RoiW", "ROI W", "int", DefaultValue = 0, Description = "颜色测量矩形 ROI 的像素宽度（px）；设为 0 表示从 RoiX 自动延伸至图像右边界。")]
[OperatorParam("RoiH", "ROI H", "int", DefaultValue = 0, Description = "颜色测量矩形 ROI 的像素高度（px）；设为 0 表示从 RoiY 自动延伸至图像下边界。")]
[OperatorParam("RefL", "Ref L", "double", DefaultValue = 0.0, Description = "未连接完整 ReferenceColor 输入时的参考 CIE L* 明度分量（标准范围 0~100）。")]
[OperatorParam("RefA", "Ref A", "double", DefaultValue = 0.0, Description = "未连接完整 ReferenceColor 输入时的参考 CIE a* 红绿轴色度分量（负值偏绿，正值偏红）。")]
[OperatorParam("RefB", "Ref B", "double", DefaultValue = 0.0, Description = "未连接完整 ReferenceColor 输入时的参考 CIE b* 黄蓝轴色度分量（负值偏蓝，正值偏黄）。")]
public class ColorMeasurementOperator : OperatorBase
{
    private const double MinHueSaturation = 12.0;
    private const double MinHueValue = 12.0;
    private const int MaxDeltaEStatisticsSamples = 4096;
    // Passthrough shares the upstream ImageWrapper via AddRef() to prevent Use-After-Return pool corruption.
    private static readonly double[] HueSinLookup = CreateHueLookup(Math.Sin);
    private static readonly double[] HueCosLookup = CreateHueLookup(Math.Cos);

    public override OperatorType OperatorType => OperatorType.ColorMeasurement;

    public ColorMeasurementOperator(ILogger<ColorMeasurementOperator> logger) : base(logger)
    {
    }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (!TryGetInputImage(inputs, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is required"));
        }

        var src = imageWrapper.GetMat();
        if (src.Empty())
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input image is invalid"));
        }

        var measurementMode = ResolveMeasurementMode(@operator);
        if (measurementMode == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("MeasurementMode must be LabDeltaE or HsvStats"));
        }

        var roi = MeasurementRoiHelper.ResolveRoi(@operator, src.Width, src.Height);
        if (roi.Width <= 0 || roi.Height <= 0)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("ROI is invalid"));
        }

        using var roiSource = new Mat(src, roi);
        using var roiMat = EnsureColorImage(roiSource);

        Dictionary<string, object> output;
        if (measurementMode == "LabDeltaE")
        {
            output = MeasureLabDeltaE(@operator, inputs, roiMat);
        }
        else
        {
            output = MeasureHsvStats(roiMat);
        }

        output["MeasurementMode"] = measurementMode;
        output["StatusCode"] = "OK";
        output["StatusMessage"] = "Success";
        var measurementUncertainty = TryReadMeasurementUncertainty(output);
        output["Confidence"] = MeasurementStatisticsHelper.ComputeConfidenceFromUncertainty(measurementUncertainty);
        output["UncertaintyPx"] = measurementUncertainty;

        return Task.FromResult(OperatorExecutionOutput.Success(CreateSharedImageOutput(imageWrapper, src, output)));
    }

    public override ValidationResult ValidateParameters(Operator @operator)
    {
        if (ResolveMeasurementMode(@operator) == null)
        {
            return ValidationResult.Invalid("MeasurementMode must be LabDeltaE or HsvStats");
        }

        var deltaEMethod = GetStringParam(@operator, "DeltaEMethod", "CIEDE2000");
        var validMethods = new[] { "CIE76", "CIEDE2000" };
        if (!validMethods.Contains(deltaEMethod, StringComparer.OrdinalIgnoreCase))
        {
            return ValidationResult.Invalid("DeltaEMethod must be CIE76 or CIEDE2000");
        }

        var roiW = MeasurementRoiHelper.ReadIntParameter(@operator, "RoiW", 0);
        var roiH = MeasurementRoiHelper.ReadIntParameter(@operator, "RoiH", 0);
        if (roiW < 0 || roiH < 0)
        {
            return ValidationResult.Invalid("RoiW/RoiH must be >= 0");
        }

        return ValidationResult.Valid();
    }

    private static string? ResolveMeasurementMode(Operator @operator)
    {
        var measurementMode = GetOptionalParameter(@operator, "MeasurementMode");
        if (measurementMode != null)
        {
            return measurementMode switch
            {
                "LabDeltaE" => "LabDeltaE",
                "HsvStats" => "HsvStats",
                _ => null
            };
        }

        // Read-only migration path for historical flows.
        var legacyColorSpace = GetOptionalParameter(@operator, "ColorSpace");
        return legacyColorSpace switch
        {
            null => "LabDeltaE",
            "Lab" => "LabDeltaE",
            "HSV" => "HsvStats",
            _ => null
        };
    }

    private static string? GetOptionalParameter(Operator @operator, string name)
    {
        var raw = @operator.Parameters.FirstOrDefault(parameter => parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value?.ToString();
        return raw?.Trim();
    }

    private static Mat EnsureColorImage(Mat src)
    {
        if (src.Channels() == 3)
        {
            return CreateSharedImageHeader(src);
        }

        var color = new Mat();
        var conversion = src.Channels() == 4
            ? ColorConversionCodes.BGRA2BGR
            : ColorConversionCodes.GRAY2BGR;
        Cv2.CvtColor(src, color, conversion);
        return color;
    }

    private static Mat CreateSharedImageHeader(Mat src)
    {
        return new Mat(src, new Rect(0, 0, src.Width, src.Height));
    }

    private static Dictionary<string, object> CreateSharedImageOutput(ImageWrapper imageWrapper, Mat src, Dictionary<string, object> additionalData)
    {
        var output = new Dictionary<string, object>
        {
            { "Image", imageWrapper.CreateSharedView() },
            { "Width", src.Width },
            { "Height", src.Height }
        };

        foreach (var kvp in additionalData)
        {
            if (!output.ContainsKey(kvp.Key))
            {
                output[kvp.Key] = kvp.Value;
            }
        }

        return output;
    }

    private Dictionary<string, object> MeasureLabDeltaE(Operator @operator, Dictionary<string, object>? inputs, Mat roiMat)
    {
        var deltaEMethod = GetStringParam(@operator, "DeltaEMethod", "CIEDE2000");
        LabStatistics labStats;
        DeltaEStatistics deltaEStats;
        CieLab referenceValue;
        object? referenceObj = null;
        var hasReferenceInput = inputs?.TryGetValue("ReferenceColor", out referenceObj) == true;
        if (hasReferenceInput &&
            TryReadCompleteReferenceLab(referenceObj, out referenceValue))
        {
            (labStats, deltaEStats) = ComputeLabAndDeltaEStatistics(roiMat, referenceValue, deltaEMethod);
        }
        else
        {
            labStats = ComputeLabStatistics(roiMat);
            var refL = GetDoubleParam(@operator, "RefL", labStats.Mean.L);
            var refA = GetDoubleParam(@operator, "RefA", labStats.Mean.A);
            var refB = GetDoubleParam(@operator, "RefB", labStats.Mean.B);
            if (referenceObj != null)
            {
                TryOverrideReferenceLab(referenceObj, ref refL, ref refA, ref refB);
            }

            referenceValue = new CieLab(refL, refA, refB);
            deltaEStats = ComputeDeltaEStatistics(roiMat, referenceValue, deltaEMethod);
        }

        var lValue = labStats.Mean.L;
        var aValue = labStats.Mean.A;
        var bValue = labStats.Mean.B;
        var labValue = new CieLab(lValue, aValue, bValue);
        var deltaE = deltaEMethod.Equals("CIE76", StringComparison.OrdinalIgnoreCase)
            ? ColorDifference.DeltaE76(labValue, referenceValue)
            : ColorDifference.DeltaE00(labValue, referenceValue);
        var deltaEStdDev = deltaEStats.SampleCount > 0 ? deltaEStats.StdDev : 0.0;
        var deltaEStdError = deltaEStats.SampleCount > 0 ? deltaEStats.StdError : 0.0;

        return new Dictionary<string, object>
        {
            { "LabMean", new Dictionary<string, object> { { "L", lValue }, { "A", aValue }, { "B", bValue } } },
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
    }

    private static Dictionary<string, object> MeasureHsvStats(Mat roiMat)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(roiMat, hsv, ColorConversionCodes.BGR2HSV);

        var indexer = hsv.GetGenericIndexer<Vec3b>();
        var totalPixels = hsv.Rows * hsv.Cols;
        var saturationSum = 0.0;
        var valueSum = 0.0;
        var sinSum = 0.0;
        var cosSum = 0.0;
        var validHueCount = 0;

        for (var y = 0; y < hsv.Rows; y++)
        {
            for (var x = 0; x < hsv.Cols; x++)
            {
                var pixel = indexer[y, x];
                saturationSum += pixel.Item1;
                valueSum += pixel.Item2;

                if (pixel.Item1 < MinHueSaturation || pixel.Item2 < MinHueValue)
                {
                    continue;
                }

                sinSum += HueSinLookup[pixel.Item0];
                cosSum += HueCosLookup[pixel.Item0];
                validHueCount++;
            }
        }

        var saturationMean = totalPixels > 0 ? saturationSum / totalPixels * (100.0 / 255.0) : 0.0;
        var valueMean = totalPixels > 0 ? valueSum / totalPixels * (100.0 / 255.0) : 0.0;

        if (validHueCount == 0)
        {
            return new Dictionary<string, object>
            {
                { "LabMean", new Dictionary<string, object>() },
                { "ReferenceLab", new Dictionary<string, object>() },
                { "DeltaE", double.NaN },
                { "HueMean", double.NaN },
                { "HueCircularStdDeg", double.NaN },
                { "HueStdErrorDeg", double.NaN },
                { "SaturationMean", saturationMean },
                { "ValueMean", valueMean },
                { "HueValid", false },
                { "SampleCount", 0 },
                { "MeasurementUncertainty", double.NaN }
            };
        }

        var sinMean = sinSum / validHueCount;
        var cosMean = cosSum / validHueCount;
        var meanAngle = Math.Atan2(sinMean, cosMean);
        if (meanAngle < 0.0)
        {
            meanAngle += 2.0 * Math.PI;
        }

        var meanResultantLength = Math.Sqrt((sinMean * sinMean) + (cosMean * cosMean));
        meanResultantLength = Math.Clamp(meanResultantLength, 1e-12, 1.0);
        var hueMean = meanAngle * 180.0 / Math.PI;
        var hueStdDev = Math.Sqrt(Math.Max(0.0, -2.0 * Math.Log(meanResultantLength))) * 180.0 / Math.PI;
        var hueStdError = MeasurementStatisticsHelper.ComputeStandardError(hueStdDev, validHueCount);

        return new Dictionary<string, object>
        {
            { "LabMean", new Dictionary<string, object>() },
            { "ReferenceLab", new Dictionary<string, object>() },
            { "DeltaE", double.NaN },
            { "HueMean", hueMean },
            { "HueCircularStdDeg", hueStdDev },
            { "HueStdErrorDeg", hueStdError },
            { "SaturationMean", saturationMean },
            { "ValueMean", valueMean },
            { "HueValid", true },
            { "SampleCount", validHueCount },
            { "MeasurementUncertainty", hueStdError }
        };
    }

    private static void TryOverrideReferenceLab(object? referenceObj, ref double refL, ref double refA, ref double refB)
    {
        if (referenceObj == null)
        {
            return;
        }

        if (referenceObj is double[] doubles && doubles.Length >= 3)
        {
            refL = doubles[0];
            refA = doubles[1];
            refB = doubles[2];
            return;
        }

        if (referenceObj is float[] floats && floats.Length >= 3)
        {
            refL = floats[0];
            refA = floats[1];
            refB = floats[2];
            return;
        }

        if (referenceObj is IDictionary<string, object> dict)
        {
            if (TryGetDouble(dict, "L", out var l))
            {
                refL = l;
            }

            if (TryGetDouble(dict, "A", out var a))
            {
                refA = a;
            }

            if (TryGetDouble(dict, "B", out var b))
            {
                refB = b;
            }
            return;
        }

        if (referenceObj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            TryOverrideReferenceLab(normalized, ref refL, ref refA, ref refB);
        }
    }

    private static bool TryReadCompleteReferenceLab(object? referenceObj, out CieLab reference)
    {
        reference = default;
        if (referenceObj == null)
        {
            return false;
        }

        if (referenceObj is double[] doubles && doubles.Length >= 3)
        {
            reference = new CieLab(doubles[0], doubles[1], doubles[2]);
            return true;
        }

        if (referenceObj is float[] floats && floats.Length >= 3)
        {
            reference = new CieLab(floats[0], floats[1], floats[2]);
            return true;
        }

        if (referenceObj is IDictionary<string, object> dict &&
            TryGetDouble(dict, "L", out var l) &&
            TryGetDouble(dict, "A", out var a) &&
            TryGetDouble(dict, "B", out var b))
        {
            reference = new CieLab(l, a, b);
            return true;
        }

        if (referenceObj is IDictionary legacy)
        {
            var normalized = legacy.Cast<DictionaryEntry>()
                .Where(entry => entry.Key != null)
                .ToDictionary(entry => entry.Key!.ToString() ?? string.Empty, entry => entry.Value ?? 0.0, StringComparer.OrdinalIgnoreCase);
            return TryReadCompleteReferenceLab(normalized, out reference);
        }

        return false;
    }

    private static bool TryGetDouble(IDictionary<string, object> dict, string key, out double value)
    {
        value = 0;
        if (!dict.TryGetValue(key, out var raw) || raw == null)
        {
            return false;
        }

        return raw switch
        {
            double d => (value = d) == d,
            float f => (value = f) == f,
            int i => (value = i) == i,
            long l => (value = l) == l,
            _ => double.TryParse(raw.ToString(), out value)
        };
    }

    private static double TryReadMeasurementUncertainty(IReadOnlyDictionary<string, object> output)
    {
        if (output.TryGetValue("MeasurementUncertainty", out var raw) &&
            raw != null &&
            double.TryParse(raw.ToString(), out var parsed) &&
            double.IsFinite(parsed))
        {
            return parsed;
        }

        return double.NaN;
    }

    private static double[] CreateHueLookup(Func<double, double> projection)
    {
        var values = new double[180];
        for (var hue = 0; hue < values.Length; hue++)
        {
            values[hue] = projection(hue * (Math.PI / 90.0));
        }

        return values;
    }

    private static LabStatistics ComputeLabStatistics(Mat roiMat)
    {
        var indexer = roiMat.GetGenericIndexer<Vec3b>();
        var labCache = new Dictionary<int, CieLab>(capacity: 256);
        var count = 0;
        var sumL = 0.0;
        var sumA = 0.0;
        var sumB = 0.0;
        var sumL2 = 0.0;
        var sumA2 = 0.0;
        var sumB2 = 0.0;

        for (var y = 0; y < roiMat.Rows; y++)
        {
            for (var x = 0; x < roiMat.Cols; x++)
            {
                var pixel = indexer[y, x];
                var lab = GetCachedLab(pixel, labCache);
                count++;
                sumL += lab.L;
                sumA += lab.A;
                sumB += lab.B;
                sumL2 += lab.L * lab.L;
                sumA2 += lab.A * lab.A;
                sumB2 += lab.B * lab.B;
            }
        }

        if (count == 0)
        {
            return new LabStatistics(new CieLab(0.0, 0.0, 0.0), new CieLab(0.0, 0.0, 0.0), 0);
        }

        var mean = new CieLab(
            sumL / count,
            sumA / count,
            sumB / count);
        var stdDev = new CieLab(
            Math.Sqrt(Math.Max(0.0, (sumL2 / count) - (mean.L * mean.L))),
            Math.Sqrt(Math.Max(0.0, (sumA2 / count) - (mean.A * mean.A))),
            Math.Sqrt(Math.Max(0.0, (sumB2 / count) - (mean.B * mean.B))));

        return new LabStatistics(mean, stdDev, count);
    }

    private static (LabStatistics Lab, DeltaEStatistics DeltaE) ComputeLabAndDeltaEStatistics(
        Mat roiMat,
        CieLab reference,
        string deltaEMethod)
    {
        var totalPixels = roiMat.Rows * roiMat.Cols;
        var stride = Math.Max(1, totalPixels / MaxDeltaEStatisticsSamples);
        var indexer = roiMat.GetGenericIndexer<Vec3b>();
        var labCache = new Dictionary<int, CieLab>(capacity: 256);
        var useCie76 = deltaEMethod.Equals("CIE76", StringComparison.OrdinalIgnoreCase);
        var count = 0;
        var sumL = 0.0;
        var sumA = 0.0;
        var sumB = 0.0;
        var sumL2 = 0.0;
        var sumA2 = 0.0;
        var sumB2 = 0.0;
        var ordinal = 0;
        var nextSampleOrdinal = 0;
        var sampleCount = 0;
        var deltaMean = 0.0;
        var deltaM2 = 0.0;

        for (var y = 0; y < roiMat.Rows; y++)
        {
            for (var x = 0; x < roiMat.Cols; x++)
            {
                var pixel = indexer[y, x];
                var lab = GetCachedLab(pixel, labCache);
                count++;
                sumL += lab.L;
                sumA += lab.A;
                sumB += lab.B;
                sumL2 += lab.L * lab.L;
                sumA2 += lab.A * lab.A;
                sumB2 += lab.B * lab.B;

                if (ordinal++ != nextSampleOrdinal)
                {
                    continue;
                }

                nextSampleOrdinal += stride;
                var deltaE = useCie76
                    ? ColorDifference.DeltaE76(lab, reference)
                    : ColorDifference.DeltaE00(lab, reference);
                sampleCount++;
                var delta = deltaE - deltaMean;
                deltaMean += delta / sampleCount;
                deltaM2 += delta * (deltaE - deltaMean);
            }
        }

        if (count == 0)
        {
            return (
                new LabStatistics(new CieLab(0.0, 0.0, 0.0), new CieLab(0.0, 0.0, 0.0), 0),
                new DeltaEStatistics(0, 0.0, 0.0, 0.0));
        }

        var mean = new CieLab(
            sumL / count,
            sumA / count,
            sumB / count);
        var stdDev = new CieLab(
            Math.Sqrt(Math.Max(0.0, (sumL2 / count) - (mean.L * mean.L))),
            Math.Sqrt(Math.Max(0.0, (sumA2 / count) - (mean.A * mean.A))),
            Math.Sqrt(Math.Max(0.0, (sumB2 / count) - (mean.B * mean.B))));

        if (sampleCount == 0)
        {
            return (new LabStatistics(mean, stdDev, count), new DeltaEStatistics(0, 0.0, 0.0, 0.0));
        }

        var deltaVariance = Math.Max(0.0, deltaM2 / sampleCount);
        var deltaStdDev = Math.Sqrt(deltaVariance);
        return (
            new LabStatistics(mean, stdDev, count),
            new DeltaEStatistics(
                sampleCount,
                deltaMean,
                deltaStdDev,
                MeasurementStatisticsHelper.ComputeStandardError(deltaStdDev, sampleCount)));
    }

    private static DeltaEStatistics ComputeDeltaEStatistics(Mat roiMat, CieLab reference, string deltaEMethod)
    {
        var totalPixels = roiMat.Rows * roiMat.Cols;
        var stride = Math.Max(1, totalPixels / MaxDeltaEStatisticsSamples);
        var indexer = roiMat.GetGenericIndexer<Vec3b>();
        var labCache = new Dictionary<int, CieLab>(capacity: Math.Min(MaxDeltaEStatisticsSamples, 256));
        var useCie76 = deltaEMethod.Equals("CIE76", StringComparison.OrdinalIgnoreCase);
        var ordinal = 0;
        var nextSampleOrdinal = 0;
        var sampleCount = 0;
        var mean = 0.0;
        var m2 = 0.0;

        for (var y = 0; y < roiMat.Rows; y++)
        {
            for (var x = 0; x < roiMat.Cols; x++)
            {
                if (ordinal++ != nextSampleOrdinal)
                {
                    continue;
                }

                nextSampleOrdinal += stride;
                var pixel = indexer[y, x];
                var lab = GetCachedLab(pixel, labCache);
                var deltaE = useCie76
                    ? ColorDifference.DeltaE76(lab, reference)
                    : ColorDifference.DeltaE00(lab, reference);
                sampleCount++;
                var delta = deltaE - mean;
                mean += delta / sampleCount;
                m2 += delta * (deltaE - mean);
            }
        }

        if (sampleCount == 0)
        {
            return new DeltaEStatistics(0, 0.0, 0.0, 0.0);
        }

        var variance = Math.Max(0.0, m2 / sampleCount);
        var stdDev = Math.Sqrt(variance);
        return new DeltaEStatistics(
            sampleCount,
            mean,
            stdDev,
            MeasurementStatisticsHelper.ComputeStandardError(stdDev, sampleCount));
    }

    private static CieLab GetCachedLab(Vec3b pixel, Dictionary<int, CieLab> labCache)
    {
        var key = pixel.Item0 | (pixel.Item1 << 8) | (pixel.Item2 << 16);
        if (labCache.TryGetValue(key, out var lab))
        {
            return lab;
        }

        lab = CieLabConverter.BgrToLab(pixel.Item0, pixel.Item1, pixel.Item2);
        labCache[key] = lab;
        return lab;
    }

    private readonly record struct LabStatistics(CieLab Mean, CieLab StdDev, int SampleCount);

    private readonly record struct DeltaEStatistics(int SampleCount, double Mean, double StdDev, double StdError);
}
