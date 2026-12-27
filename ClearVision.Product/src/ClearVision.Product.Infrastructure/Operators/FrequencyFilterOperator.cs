// FrequencyFilterOperator.cs
// 频域滤波算子 - 兼容 1D 复频谱与 2D 复频谱

using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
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
    Keywords = new[] { "FFT", "Filter", "LowPass", "HighPass", "BandPass", "Frequency" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "巴特沃斯（Butterworth）一维与二维频域滤波",
    CoreApi = "FrequencyFilterCore.CreateFilterMask1D / CreateFilterMask2DBuffer / ShiftQuadrantsBuffer / Cv2.Merge / Cv2.Multiply / Cv2.ApplyColorMap",
    ImplementationStrategy = "按未移位 DFT 索引计算有符号归一化频率（二维预计算一维频率平方表求欧氏频率半径），基于对称钳位后的截止频率与阶数构建一维或二维连续巴特沃斯传递函数掩膜（低通/高通/带通/带阻），校验复频谱有限性后逐元素相乘，并以标准 fftshift 中心化与物理增益 [0, 1] 线性映射生成响应可视化图。",
    TimeComplexity = "一维频谱 O(N)，二维频谱 O(W×H)",
    TypicalLatency = "二维掩膜与象限移位采用纯托管连续数组预计算并单次 Marshal.Copy 写入 Mat，百万像素频谱耗时约数毫秒至十余毫秒",
    SpaceComplexity = "一维频谱 O(N)，二维频谱 O(W×H)",
    SuitableUseCases = new[] { "配合 FFT 与 IFFT 算子滤除图像中的全局周期性背景纹理、规则网格干扰或高频传感器噪声", "一维测量剖面信号的特定频段平滑（低通）、趋势去除（高通）或窄带谐波提取/抑制（带通/带阻）" },
    UnsuitableUseCases = new[] { "已做象限中心化移位（fftshift 后零频在图像中心）的外部复数频谱输入（本算子按零频在左上角的未移位布局计算频率）", "非径向对称的特定方向角扇形或单点定向陷波滤波（二维掩膜仅按各向同性径向频率半径衰减）" },
    KnownLimitations = new[] { "支持节点参数配置与同名输入端口双通道控制（连接输入端口时优先覆盖节点参数），运行时截止频率自动钳位至 [1e-6, 0.5]、阶数对称钳位至 [1, 32]", "二维频谱输入必须为有限数值的双通道复数图像（自动转换为 CV_32FC2），滤波后仍输出未移位频域复数数据，需串联逆傅里叶变换还原空域图像" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(FrequencyFilterCore))]
[InputPort("Spectrum", "输入频谱", PortDataType.Any, IsRequired = true, Description = "待滤波的未移位复数频谱，支持非空有限值一维 Complex[] 数组或二维双通道复数图像（CV_32FC2 / CV_64FC2 的 ImageWrapper）。")]
[InputPort("FilterType", "滤波器类型", PortDataType.String, IsRequired = false, Description = "可选的巴特沃斯频域滤波模式输入（覆盖同名参数），支持 lowpass/low（低通）、highpass/high（高通）、bandpass/band（带通）、bandstop/notch（带阻）。")]
[InputPort("CutoffLow", "低截止频率", PortDataType.Float, IsRequired = false, Description = "可选的归一化低截止频率输入（覆盖同名参数，默认 0.1，运行时自动钳位至 1e-6~0.5），用于低通/高通截止点或带通/带阻频带边缘。")]
[InputPort("CutoffHigh", "高截止频率", PortDataType.Float, IsRequired = false, Description = "可选的归一化高截止频率输入（覆盖同名参数，默认 0.3，运行时自动钳位至 1e-6~0.5），在带通与带阻模式下与低截止频率共同定义通阻频带。")]
[InputPort("Order", "滤波器阶数", PortDataType.Integer, IsRequired = false, Description = "可选的巴特沃斯滤波器阶数输入（覆盖同名参数，默认 2，运行时对称钳位至 1~32），阶数越大频率过渡带越陡峭。")]
[OutputPort("FilteredSpectrum", "滤波后频谱", PortDataType.Any, Description = "乘以频率传递函数掩膜后的未移位复数频谱（一维为 Complex[]，二维为 CV_32FC2 的 ImageWrapper）。")]
[OutputPort("FilterMask", "滤波掩膜", PortDataType.Any, Description = "各频率点的巴特沃斯增益权重掩膜（取值 0~1，一维为 double[]，二维为单通道 CV_32FC1 的 ImageWrapper）。")]
[OutputPort("Image", "掩膜可视化图像", PortDataType.Image, Description = "滤波器频率传递特性预览图（CV_8UC3）：一维绘制增益曲线，二维输出标准 fftshift 中心化与 [0, 1]->[0, 255] 线性映射的 Turbo 伪彩色掩膜图。")]
[OperatorParam("FilterType", "滤波器类型", "enum", DefaultValue = FrequencyFilterCore.DefaultFilterType, Options = new[] { "lowpass|低通滤波", "highpass|高通滤波", "bandpass|带通滤波", "bandstop|带阻滤波" }, Description = "巴特沃斯频域滤波器类型（未连接 FilterType 输入端口时生效，兼容别名 low、high、band、notch）。")]
[OperatorParam("CutoffLow", "低截止频率", "double", DefaultValue = FrequencyFilterCore.DefaultCutoffLow, Min = FrequencyFilterCore.MinCutoff, Max = FrequencyFilterCore.MaxNormalizedCutoff, Description = "归一化低截止频率（范围 [1e-6, 0.5]，默认 0.1），作为低通/高通截止频率或带通/带阻频带下限。")]
[OperatorParam("CutoffHigh", "高截止频率", "double", DefaultValue = FrequencyFilterCore.DefaultCutoffHigh, Min = FrequencyFilterCore.MinCutoff, Max = FrequencyFilterCore.MaxNormalizedCutoff, Description = "归一化高截止频率（范围 [1e-6, 0.5]，默认 0.3），仅在带通与带阻模式下与低截止频率共同定义通阻频带。")]
[OperatorParam("Order", "滤波器阶数", "int", DefaultValue = FrequencyFilterCore.DefaultOrder, Min = FrequencyFilterCore.MinOrder, Max = FrequencyFilterCore.MaxOrder, Description = "巴特沃斯滤波器滚降阶数（范围 [1, 32]，默认 2），低通与高通两侧统一对称应用该阶数。")]
[OperatorParameterRule(
    "CutoffHigh",
    DisabledWhenAny = new[] { "FilterType==lowpass", "FilterType==low", "FilterType==highpass", "FilterType==high" },
    HiddenWhenAny = new[] { "FilterType==lowpass", "FilterType==low", "FilterType==highpass", "FilterType==high" },
    IgnoredWhenAny = new[] { "FilterType==lowpass", "FilterType==low", "FilterType==highpass", "FilterType==high" },
    ReasonCode = FrequencyFilterCore.CutoffHighRuleReasonCode)]
public class FrequencyFilterOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.FrequencyFilter;

    public FrequencyFilterOperator(ILogger<FrequencyFilterOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator, Dictionary<string, object>? inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!FrequencyFilterCore.TryGetInputEntryCaseInsensitive(inputs, "Spectrum", out var hasSpectrum, out var spectrumInput, out var spectrumKeyError))
            return Task.FromResult(OperatorExecutionOutput.Failure(spectrumKeyError));

        if (!hasSpectrum || spectrumInput is null)
            return Task.FromResult(OperatorExecutionOutput.Failure("Spectrum required."));

        if (!FrequencyFilterCore.TryResolveRuntimeOptions(@operator, inputs, out var options, out var optionsError))
            return Task.FromResult(OperatorExecutionOutput.Failure(optionsError));

        var stopwatch = Stopwatch.StartNew();

        if (spectrumInput is Complex[] spectrum1D)
        {
            if (!FrequencyFilterCore.TryFilterSpectrum1D(
                    spectrum1D, options.FilterType, options.EffectiveCutoffLow, options.EffectiveCutoffHigh,
                    options.EffectiveOrder, out var filtered1D, out var mask1D, out var spectrum1DError, cancellationToken))
            {
                return Task.FromResult(OperatorExecutionOutput.Failure(spectrum1DError));
            }

            Mat? visualization1D = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                visualization1D = CreateFilterVisualization1D(mask1D, options.FilterType);
                stopwatch.Stop();
                var outputData = CreateImageOutput(visualization1D, new Dictionary<string, object>
                {
                    { "FilteredSpectrum", filtered1D },
                    { "FilterMask", mask1D },
                    { "SpectrumKind", "1DSignal" },
                    { "EffectiveCutoffLow", options.EffectiveCutoffLow },
                    { "EffectiveCutoffHigh", options.EffectiveCutoffHigh },
                    { "EffectiveOrder", options.EffectiveOrder },
                    { "WasClamped", options.WasClamped },
                    { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
                });
                visualization1D = null;
                return Task.FromResult(OperatorExecutionOutput.Success(outputData));
            }
            catch
            {
                visualization1D?.Dispose();
                throw;
            }
        }

        if (!TryResolveComplexSpectrum(spectrumInput, out var complexSpectrum, out var resolveError) || complexSpectrum is null)
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));

        using var complexSpectrumHandle = complexSpectrum;
        Mat? mask2D = null;
        Mat? filteredSpectrum = null;
        Mat? visualization2D = null;
        try
        {
            var width = complexSpectrumHandle.Cols;
            var height = complexSpectrumHandle.Rows;
            var maskBuffer = FrequencyFilterCore.CreateFilterMask2DBuffer(
                options.FilterType, width, height, options.EffectiveCutoffLow, options.EffectiveCutoffHigh,
                options.EffectiveOrder, cancellationToken);

            mask2D = CreateFloatMatFromBuffer(maskBuffer, height, width);
            filteredSpectrum = ApplyComplexMask(complexSpectrumHandle, mask2D);
            visualization2D = CreateMaskVisualization(maskBuffer, width, height, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            stopwatch.Stop();

            var filteredWrapper = new ImageWrapper(filteredSpectrum);
            filteredSpectrum = null;
            var maskWrapper = new ImageWrapper(mask2D);
            mask2D = null;

            try
            {
                var outputData = CreateImageOutput(visualization2D, new Dictionary<string, object>
                {
                    { "FilteredSpectrum", filteredWrapper },
                    { "FilterMask", maskWrapper },
                    { "SpectrumKind", "2DComplexImage" },
                    { "IsShifted", false },
                    { "EffectiveCutoffLow", options.EffectiveCutoffLow },
                    { "EffectiveCutoffHigh", options.EffectiveCutoffHigh },
                    { "EffectiveOrder", options.EffectiveOrder },
                    { "WasClamped", options.WasClamped },
                    { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
                });
                visualization2D = null;
                return Task.FromResult(OperatorExecutionOutput.Success(outputData));
            }
            catch
            {
                filteredWrapper.Release();
                maskWrapper.Release();
                throw;
            }
        }
        catch
        {
            visualization2D?.Dispose();
            filteredSpectrum?.Dispose();
            mask2D?.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) =>
        FrequencyFilterCore.ValidateParameters(@operator);

    private static bool TryResolveComplexSpectrum(object value, out Mat? spectrum, out string error)
    {
        spectrum = null;
        error = string.Empty;
        if (!ImageWrapper.TryGetFromObject(value, out var wrapper, out var ownsWrapper) || wrapper is null)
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

            if (mat.Channels() != 2 || (mat.Depth() != MatType.CV_32F && mat.Depth() != MatType.CV_64F))
            {
                error = $"Spectrum image must be a 2-channel floating-point complex spectrum (CV_32FC2 or CV_64FC2), got {mat.Type()}.";
                return false;
            }

            if (!HasAllFiniteValues(mat))
            {
                error = "Spectrum image contains non-finite complex values (NaN or Infinity).";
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
                if (!HasAllFiniteValues(converted))
                {
                    converted.Dispose();
                    error = "Spectrum image contains values that overflow CV_32FC2 finite range.";
                    return false;
                }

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
            if (ownsWrapper) wrapper.Release();
        }
    }

    private static bool HasAllFiniteValues(Mat mat)
    {
        var depth = mat.Depth();
        var count = checked(mat.Rows * mat.Cols * mat.Channels());
        if (count == 0) return false;

        if (depth == MatType.CV_32F)
        {
            var buffer = new float[count];
            if (mat.IsContinuous()) Marshal.Copy(mat.Data, buffer, 0, count);
            else { using var contiguous = mat.Clone(); Marshal.Copy(contiguous.Data, buffer, 0, count); }
            return FrequencyFilterCore.AreAllFinite(buffer);
        }

        if (depth == MatType.CV_64F)
        {
            var buffer = new double[count];
            if (mat.IsContinuous()) Marshal.Copy(mat.Data, buffer, 0, count);
            else { using var contiguous = mat.Clone(); Marshal.Copy(contiguous.Data, buffer, 0, count); }
            return FrequencyFilterCore.AreAllFinite(buffer);
        }

        return true;
    }

    private static Mat CreateFloatMatFromBuffer(float[] buffer, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_32FC1);
        try
        {
            if (buffer.Length > 0) Marshal.Copy(buffer, 0, mat.Data, buffer.Length);
            return mat;
        }
        catch { mat.Dispose(); throw; }
    }

    private static Mat ApplyComplexMask(Mat complexSpectrum, Mat mask)
    {
        using var maskChannel2 = new Mat();
        Cv2.Merge(new[] { mask, mask }, maskChannel2);
        var filtered = new Mat();
        try { Cv2.Multiply(complexSpectrum, maskChannel2, filtered); return filtered; }
        catch { filtered.Dispose(); throw; }
    }

    private static Mat CreateMaskVisualization(
        ReadOnlySpan<float> maskBuffer, int width, int height, CancellationToken cancellationToken)
    {
        var shiftedBuffer = FrequencyFilterCore.ShiftQuadrantsBuffer(maskBuffer, width, height, cancellationToken);
        using var shifted = CreateFloatMatFromBuffer(shiftedBuffer, height, width);
        using var normalized = new Mat();
        shifted.ConvertTo(normalized, MatType.CV_8UC1, 255.0);

        var visualization = new Mat();
        try { Cv2.ApplyColorMap(normalized, visualization, ColormapTypes.Turbo); return visualization; }
        catch { visualization.Dispose(); throw; }
    }

    private static Mat CreateFilterVisualization1D(IReadOnlyList<double> mask, string filterType)
    {
        const int width = 512;
        const int height = 200;
        var visualization = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);
        try
        {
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
        catch { visualization.Dispose(); throw; }
    }
}
