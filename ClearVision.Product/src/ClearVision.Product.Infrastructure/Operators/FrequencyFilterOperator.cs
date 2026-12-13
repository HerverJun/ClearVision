// FrequencyFilterOperator.cs
// 频域滤波算子 - 兼容 1D 复频谱与 2D 复频谱

using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "频域滤波",
    Description = "对一维或二维复数频谱执行频域滤波，用于保留或抑制指定频率成分。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "frequency-filter",
    Keywords = new[] { "FFT", "Filter", "LowPass", "HighPass", "BandPass", "Frequency" }
)]
[AlgorithmInfo(
    Name = "巴特沃斯（Butterworth）一维与二维频域滤波",
    CoreApi = "CreateFilterMask1D / CreateFilterMask2D / Cv2.Merge / Cv2.Multiply / Cv2.ApplyColorMap",
    ImplementationStrategy = "按未移位 DFT 索引计算有符号归一化频率（二维取欧氏频率半径），基于钳位后的截止频率与阶数构建一维或二维巴特沃斯传递函数掩膜（低通/高通/带通/带阻），再与输入复数频谱实部和虚部逐元素相乘并生成响应可视化图。",
    TimeComplexity = "一维频谱 O(N)，二维频谱 O(W×H)",
    TypicalLatency = "二维掩膜采用托管逐像素频率公式求值与象限移位可视化，百万像素频谱耗时约十余至数十毫秒",
    SpaceComplexity = "一维频谱 O(N)，二维频谱 O(W×H)",
    SuitableUseCases = new[] { "配合 FFT 与 IFFT 算子滤除图像中的全局周期性背景纹理、规则网格干扰或高频传感器噪声", "一维测量剖面信号的特定频段平滑（低通）、趋势去除（高通）或窄带谐波提取/抑制（带通/带阻）" },
    UnsuitableUseCases = new[] { "已做象限中心化移位（fftshift 后零频在图像中心）的外部复数频谱输入（本算子按零频在左上角的未移位布局计算频率）", "非径向对称的特定方向角扇形或单点定向陷波滤波（二维掩膜仅按各向同性径向频率半径衰减）" },
    KnownLimitations = new[] { "该算子通过输入端口而非静态 OperatorParam 接收滤波类型、截止频率和阶数，截止频率会自动钳位在 [1e-6, 0.5] 归一化区间", "二维频谱输入必须为双通道复数图像（自动转换或克隆为 CV_32FC2），滤波后仍输出频域复数数据，需串联逆傅里叶变换还原空域图像" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Spectrum", "输入频谱", PortDataType.Any, IsRequired = true, Description = "待滤波的未移位复数频谱，支持一维 Complex[] 数组或二维双通道复数图像（CV_32FC2 的 ImageWrapper）。")]
[InputPort("FilterType", "滤波器类型", PortDataType.String, IsRequired = true, Description = "巴特沃斯频域滤波模式字符串，支持 lowpass/low（低通）、highpass/high（高通）、bandpass/band（带通）、bandstop/notch（带阻）。")]
[InputPort("CutoffLow", "低截止频率", PortDataType.Float, IsRequired = false, Description = "归一化低截止频率（默认 0.1，自动钳位至 1e-6~0.5），用于低通/高通的截止点或带通/带阻的频带下限。")]
[InputPort("CutoffHigh", "高截止频率", PortDataType.Float, IsRequired = false, Description = "归一化高截止频率（默认 0.3，自动钳位至 1e-6~0.5），仅在带通与带阻模式下与低截止频率共同定义通阻频带。")]
[InputPort("Order", "滤波器阶数", PortDataType.Integer, IsRequired = false, Description = "巴特沃斯滤波器阶数（默认 2，小于 1 时按 1 处理），阶数越大频率过渡带越陡峭。")]
[OutputPort("FilteredSpectrum", "滤波后频谱", PortDataType.Any, Description = "乘以频率传递函数掩膜后的未移位复数频谱（一维为 Complex[]，二维为 CV_32FC2 的 ImageWrapper）。")]
[OutputPort("FilterMask", "滤波掩膜", PortDataType.Any, Description = "各频率点的巴特沃斯增益权重掩膜（取值 0~1，一维为 double[]，二维为单通道 CV_32FC1 的 ImageWrapper）。")]
[OutputPort("Image", "掩膜可视化图像", PortDataType.Image, Description = "滤波器频率传递特性预览图（CV_8UC3）：一维绘制增益曲线，二维输出中心化移位后的 Turbo 伪彩色掩膜图。")]
public class FrequencyFilterOperator : OperatorBase
{
    private const double MinCutoff = 1e-6;
    private const double MaxNormalizedCutoff = 0.5;

    public override OperatorType OperatorType => OperatorType.FrequencyFilter;

    public FrequencyFilterOperator(ILogger<FrequencyFilterOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs?.TryGetValue("Spectrum", out var spectrumInput) != true || spectrumInput == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Spectrum required."));
        }

        var filterType = GetString(inputs, "FilterType", "lowpass").Trim().ToLowerInvariant();
        if (!IsSupportedFilterType(filterType))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(
                "FilterType must be one of: lowpass, highpass, bandpass, bandstop."));
        }

        var requestedCutoffLow = GetDouble(inputs, "CutoffLow", 0.1);
        var requestedCutoffHigh = GetDouble(inputs, "CutoffHigh", 0.3);
        if (!double.IsFinite(requestedCutoffLow) || !double.IsFinite(requestedCutoffHigh))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("CutoffLow and CutoffHigh must be finite numbers."));
        }

        var cutoffLow = NormalizeCutoff(requestedCutoffLow);
        var cutoffHigh = NormalizeCutoff(requestedCutoffHigh);
        var wasClamped = cutoffLow != requestedCutoffLow || cutoffHigh != requestedCutoffHigh;
        var order = Math.Max(1, GetInt(inputs, "Order", 2));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        if (spectrumInput is Complex[] spectrum)
        {
            var mask = CreateFilterMask1D(filterType, spectrum.Length, cutoffLow, cutoffHigh, order);
            var filtered = new Complex[spectrum.Length];

            for (var i = 0; i < spectrum.Length; i++)
            {
                filtered[i] = spectrum[i] * mask[i];
            }

            stopwatch.Stop();
            var visualization = CreateFilterVisualization1D(mask, filterType);
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "FilteredSpectrum", filtered },
                { "FilterMask", mask },
                { "SpectrumKind", "1DSignal" },
                { "EffectiveCutoffLow", cutoffLow },
                { "EffectiveCutoffHigh", cutoffHigh },
                { "WasClamped", wasClamped },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            })));
        }

        if (!TryResolveComplexSpectrum(spectrumInput, out var complexSpectrum, out var resolveError) || complexSpectrum == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));
        }

        using var complexSpectrumHandle = complexSpectrum;
        var mask2D = CreateFilterMask2D(filterType, complexSpectrumHandle.Size(), cutoffLow, cutoffHigh, order);
        var filteredSpectrum = ApplyComplexMask(complexSpectrumHandle, mask2D);
        var visualization2D = CreateMaskVisualization(mask2D);

        stopwatch.Stop();
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization2D, new Dictionary<string, object>
        {
            { "FilteredSpectrum", new ImageWrapper(filteredSpectrum) },
            { "FilterMask", new ImageWrapper(mask2D) },
            { "SpectrumKind", "2DComplexImage" },
            { "IsShifted", false },
            { "EffectiveCutoffLow", cutoffLow },
            { "EffectiveCutoffHigh", cutoffHigh },
            { "WasClamped", wasClamped },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private static bool TryResolveComplexSpectrum(object value, out Mat? spectrum, out string error)
    {
        spectrum = null;
        error = string.Empty;

        if (!ImageWrapper.TryGetFromObject(value, out var wrapper, out var ownsWrapper) || wrapper == null)
        {
            error = "Spectrum must be Complex[] or a 2-channel complex image.";
            return false;
        }

        try
        {
            var mat = wrapper.GetMat();
            if (mat.Empty())
            {
                error = "Spectrum image is empty.";
                return false;
            }

            if (mat.Channels() != 2)
            {
                error = "Spectrum image must be a 2-channel complex spectrum.";
                return false;
            }

            if (mat.Type() == MatType.CV_32FC2)
            {
                spectrum = mat.Clone();
                return true;
            }

            var converted = new Mat();
            try
            {
                mat.ConvertTo(converted, MatType.CV_32FC2);
                spectrum = converted;
                return true;
            }
            catch
            {
                converted.Dispose();
                throw;
            }
        }
        finally
        {
            if (ownsWrapper)
            {
                wrapper.Release();
            }
        }
    }

    private static Mat ApplyComplexMask(Mat complexSpectrum, Mat mask)
    {
        using var maskChannel2 = new Mat();
        Cv2.Merge(new[] { mask, mask }, maskChannel2);

        var filtered = new Mat();
        Cv2.Multiply(complexSpectrum, maskChannel2, filtered);
        return filtered;
    }

    private static double[] CreateFilterMask1D(string type, int sampleCount, double cutoffLow, double cutoffHigh, int order)
    {
        var mask = new double[sampleCount];
        var bandLow = Math.Min(cutoffLow, cutoffHigh);
        var bandHigh = Math.Max(cutoffLow, cutoffHigh);

        for (var i = 0; i < sampleCount; i++)
        {
            var frequency = Math.Abs(SignedFrequency(i, sampleCount));
            mask[i] = EvaluateFilter(type, frequency, bandLow, bandHigh, order);
        }

        return mask;
    }

    private static Mat CreateFilterMask2D(string type, Size size, double cutoffLow, double cutoffHigh, int order)
    {
        var mask = new Mat(size, MatType.CV_32FC1, Scalar.All(0));
        var bandLow = Math.Min(cutoffLow, cutoffHigh);
        var bandHigh = Math.Max(cutoffLow, cutoffHigh);

        for (var y = 0; y < size.Height; y++)
        {
            var fy = SignedFrequency(y, size.Height);
            for (var x = 0; x < size.Width; x++)
            {
                var fx = SignedFrequency(x, size.Width);
                var radius = Math.Sqrt((fx * fx) + (fy * fy));
                mask.Set(y, x, (float)EvaluateFilter(type, radius, bandLow, bandHigh, order));
            }
        }

        return mask;
    }

    private static double EvaluateFilter(string type, double normalizedFrequency, double cutoffLow, double cutoffHigh, int order)
    {
        return type switch
        {
            "lowpass" or "low" => ButterworthLowpass(normalizedFrequency, cutoffLow, order),
            "highpass" or "high" => ButterworthHighpass(normalizedFrequency, cutoffLow, order),
            "bandpass" or "band" => ButterworthHighpass(normalizedFrequency, cutoffLow, order) * ButterworthLowpass(normalizedFrequency, cutoffHigh, order),
            "bandstop" or "notch" => 1.0 - (ButterworthHighpass(normalizedFrequency, cutoffLow, order) * ButterworthLowpass(normalizedFrequency, cutoffHigh, order)),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported frequency filter type.")
        };
    }

    private static bool IsSupportedFilterType(string type)
    {
        return type is "lowpass" or "low" or "highpass" or "high" or "bandpass" or "band" or "bandstop" or "notch";
    }

    private static double ButterworthLowpass(double normalizedFrequency, double cutoff, int order)
    {
        var safeCutoff = NormalizeCutoff(cutoff);
        if (normalizedFrequency <= 0)
        {
            return 1.0;
        }

        return 1.0 / (1.0 + Math.Pow(normalizedFrequency / safeCutoff, 2 * order));
    }

    private static double ButterworthHighpass(double normalizedFrequency, double cutoff, int order)
    {
        var safeCutoff = NormalizeCutoff(cutoff);
        if (normalizedFrequency <= 0)
        {
            return 0.0;
        }

        var exponent = 2.0 * Math.Clamp(order, 1, 32);
        return 1.0 / (1.0 + Math.Pow(safeCutoff / normalizedFrequency, exponent));
    }

    private static double NormalizeCutoff(double cutoff)
    {
        return Math.Clamp(cutoff, MinCutoff, MaxNormalizedCutoff);
    }

    private static double SignedFrequency(int index, int sampleCount)
    {
        return index <= sampleCount / 2
            ? (double)index / sampleCount
            : (double)(index - sampleCount) / sampleCount;
    }

    private static Mat CreateMaskVisualization(Mat mask)
    {
        using var shifted = ShiftQuadrants(mask);
        using var normalized = new Mat();
        Cv2.Normalize(shifted, normalized, 0, 255, NormTypes.MinMax);
        normalized.ConvertTo(normalized, MatType.CV_8UC1);

        var visualization = new Mat();
        Cv2.ApplyColorMap(normalized, visualization, ColormapTypes.Turbo);
        return visualization;
    }

    private static Mat ShiftQuadrants(Mat source)
    {
        var shifted = new Mat(source.Size(), source.Type(), Scalar.All(0));
        var centerX = source.Cols / 2;
        var centerY = source.Rows / 2;

        for (var y = 0; y < source.Rows; y++)
        {
            var srcY = (y + centerY) % source.Rows;
            for (var x = 0; x < source.Cols; x++)
            {
                var srcX = (x + centerX) % source.Cols;
                shifted.Set(y, x, source.At<float>(srcY, srcX));
            }
        }

        return shifted;
    }

    private static Mat CreateFilterVisualization1D(IReadOnlyList<double> mask, string filterType)
    {
        const int width = 512;
        const int height = 200;
        var visualization = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);

        for (var i = 0; i < mask.Count - 1; i++)
        {
            var x1 = (int)(i * (double)width / mask.Count);
            var x2 = (int)((i + 1) * (double)width / mask.Count);
            var y1 = height - 20 - (int)(150 * mask[i]);
            var y2 = height - 20 - (int)(150 * mask[i + 1]);
            Cv2.Line(visualization, new Point(x1, y1), new Point(x2, y2), new Scalar(0, 255, 255), 2);
        }

        Cv2.PutText(visualization, $"Filter: {filterType}", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 255), 2);
        return visualization;
    }

    private static string GetString(Dictionary<string, object>? inputs, string key, string defaultValue) =>
        inputs?.TryGetValue(key, out var value) == true ? value?.ToString() ?? defaultValue : defaultValue;

    private static double GetDouble(Dictionary<string, object>? inputs, string key, double defaultValue) =>
        inputs?.TryGetValue(key, out var value) == true ? Convert.ToDouble(value) : defaultValue;

    private static int GetInt(Dictionary<string, object>? inputs, string key, int defaultValue) =>
        inputs?.TryGetValue(key, out var value) == true && value is int integer ? integer : defaultValue;

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
