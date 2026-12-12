// FFT1DOperator.cs
// 一维/图像频谱算子
// 对标: numpy.fft.fft / OpenCV dft

using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "信号/图像傅里叶变换（FFT）",
    Description = "对一维数值信号执行 FFT；图像输入执行完整二维 DFT，并输出复数频谱、幅度和相位。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "fft-1d",
    Keywords = new[] { "FFT", "Fourier", "Frequency", "Spectrum", "DFT", "一维FFT", "FFT 1D" }
)]
[AlgorithmInfo(
    Name = "一维信号与二维图像离散傅里叶变换（DFT）",
    CoreApi = "Cv2.Dft / Cv2.Magnitude / Cv2.Phase / Cv2.ApplyColorMap",
    ImplementationStrategy = "自动识别输入类型：一维数值数组封装为 N×1 的 CV_32FC2 复数矩阵调用 Cv2.Dft；图像输入先转为单通道 CV_32FC1 灰度后执行二维复数 DFT，分离实部与虚部计算幅度谱、相位谱及对数中心化伪彩预览图。",
    TimeComplexity = "一维信号 O(N log N)，二维图像 O(W×H×log(W×H))",
    TypicalLatency = "耗时取决于样本点数或图像尺寸是否为 DFT 最优分解尺寸，常规 1024×1024 图像约十余毫秒（含象限移位可视化循环）",
    SpaceComplexity = "一维信号 O(N)，二维图像 O(W×H)",
    SuitableUseCases = new[] { "织物、晶圆、显示屏或印刷网点等周期性背景纹理的频域特征提取与频域陷波/带阻滤波前置变换", "一维灰度剖面信号或传感器采样序列的主频成分与相位分析" },
    UnsuitableUseCases = new[] { "需要逐颜色通道保留独立色彩频谱的多通道彩色频域重建（图像输入会统一转为单通道灰度）", "非平稳瞬态局部突变信号的时频联合定位（仅提供全局频谱，不具备短时傅里叶或小波的局部空间分辨率）" },
    KnownLimitations = new[] { "输出的复数频谱 Spectrum 未做象限中心化移位（IsShifted=false，零频在左上角），仅可视化预览图做了中心化对数拉伸", "Axis 输入端口仅为历史配置兼容保留，当前图像输入固定执行完整二维 DFT 而不按单轴逐行/逐列变换" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Input", "输入信号或图像", PortDataType.Any, IsRequired = true, Description = "待变换的时域一维数组（double[]、float[] 或 int[]）或空域图像（多通道图像会自动转为单通道 CV_32FC1 灰度计算）。")]
[InputPort("Axis", "变换轴", PortDataType.Integer, IsRequired = false, Description = "历史兼容保留的变换轴输入端口；当前运行时自动按输入数据类型分派一维或完整二维 DFT，不消费该轴索引。")]
[OutputPort("Spectrum", "复数频谱", PortDataType.Any, Description = "未中心化移位（零频位于索引 0 或左上角）的复数频谱：一维输入输出 Complex[] 数组，图像输入输出 CV_32FC2 的 ImageWrapper。")]
[OutputPort("Magnitude", "幅度谱", PortDataType.Any, Description = "未对数压缩的线性频谱幅度：一维输入输出 double[] 数组，图像输入输出单通道 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Phase", "相位谱", PortDataType.Any, Description = "频谱相位角分布（弧度制）：一维输入输出 double[] 数组，图像输入输出单通道 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Image", "频谱可视化图像", PortDataType.Image, Description = "频谱预览图像（CV_8UC3）：一维信号绘制幅度与相位曲线图，二维图像输出中心化移位与对数归一化后的 Jet 伪彩色幅度谱图。")]
public class FFT1DOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.FFT1D;

    public FFT1DOperator(ILogger<FFT1DOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs?.TryGetValue("Input", out var input) != true || input == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input required."));
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        if (TryConvertToSignal(input, out var signal))
        {
            var spectrum = FFT(signal);
            var magnitudes = spectrum.Select(c => c.Magnitude).ToArray();
            var phases = spectrum.Select(c => c.Phase).ToArray();
            var vis = CreateSignalSpectrumVisualization(magnitudes, phases);

            stopwatch.Stop();
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(vis, new Dictionary<string, object>
            {
                { "Spectrum", spectrum },
                { "Magnitude", magnitudes },
                { "Phase", phases },
                { "TransformKind", "1DSignal" },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            })));
        }

        if (!ImageWrapper.TryGetFromObject(input, out var imageWrapper) || imageWrapper == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input must be a numeric 1D array or image."));
        }

        var complexSpectrum = ComputeImageSpectrum(imageWrapper.GetMat());
        var magnitude = CreateMagnitudeSpectrum(complexSpectrum, logScale: false);
        var phase = CreatePhaseSpectrum(complexSpectrum);
        var visualization = CreateSpectrumVisualization2D(complexSpectrum);

        stopwatch.Stop();
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
        {
            { "Spectrum", new ImageWrapper(complexSpectrum) },
            { "Magnitude", new ImageWrapper(magnitude) },
            { "Phase", new ImageWrapper(phase) },
            { "TransformKind", "2DImage" },
            { "IsShifted", false },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private static bool TryConvertToSignal(object input, out double[] signal)
    {
        signal = Array.Empty<double>();

        switch (input)
        {
            case double[] doubles:
                signal = doubles;
                return true;
            case float[] singles:
                signal = singles.Select(static value => (double)value).ToArray();
                return true;
            case int[] integers:
                signal = integers.Select(static value => (double)value).ToArray();
                return true;
            default:
                return false;
        }
    }

    private static Complex[] FFT(IReadOnlyList<double> input)
    {
        var complexData = new Vec2f[input.Count];
        for (var i = 0; i < input.Count; i++)
        {
            complexData[i] = new Vec2f((float)input[i], 0f);
        }

        using var src = new Mat(input.Count, 1, MatType.CV_32FC2, complexData);
        using var dst = new Mat();
        Cv2.Dft(src, dst, DftFlags.ComplexOutput);

        var result = new Complex[input.Count];
        for (var i = 0; i < input.Count; i++)
        {
            var value = dst.At<Vec2f>(i, 0);
            result[i] = new Complex(value.Item0, value.Item1);
        }

        return result;
    }

    private static Mat ComputeImageSpectrum(Mat image)
    {
        using var singleChannelFloat = ConvertToSingleChannelFloat(image);
        var complexSpectrum = new Mat();
        Cv2.Dft(singleChannelFloat, complexSpectrum, DftFlags.ComplexOutput);
        return complexSpectrum;
    }

    private static Mat ConvertToSingleChannelFloat(Mat image)
    {
        using var gray = image.Channels() == 1
            ? image.Clone()
            : image.CvtColor(ColorConversionCodes.BGR2GRAY);

        var scale = gray.Depth() switch
        {
            MatType.CV_8U => 1.0,
            MatType.CV_16U => 1.0,
            MatType.CV_32F => 1.0,
            MatType.CV_64F => 1.0,
            _ => 1.0
        };

        var output = new Mat();
        gray.ConvertTo(output, MatType.CV_32FC1, scale);
        return output;
    }

    private static Mat CreateMagnitudeSpectrum(Mat complexSpectrum, bool logScale)
    {
        Cv2.Split(complexSpectrum, out var channels);
        try
        {
            var magnitude = new Mat();
            Cv2.Magnitude(channels[0], channels[1], magnitude);
            if (logScale)
            {
                Cv2.Add(magnitude, Scalar.All(1.0), magnitude);
                Cv2.Log(magnitude, magnitude);
            }

            return magnitude;
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static Mat CreatePhaseSpectrum(Mat complexSpectrum)
    {
        Cv2.Split(complexSpectrum, out var channels);
        try
        {
            var phase = new Mat();
            Cv2.Phase(channels[0], channels[1], phase);
            return phase;
        }
        finally
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static Mat CreateSpectrumVisualization2D(Mat complexSpectrum)
    {
        using var magnitude = CreateMagnitudeSpectrum(complexSpectrum, logScale: true);
        using var shiftedMagnitude = ShiftQuadrants(magnitude);
        using var normalized = new Mat();

        Cv2.Normalize(shiftedMagnitude, normalized, 0, 255, NormTypes.MinMax);
        normalized.ConvertTo(normalized, MatType.CV_8UC1);

        var visualization = new Mat();
        Cv2.ApplyColorMap(normalized, visualization, ColormapTypes.Jet);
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

    private static Mat CreateSignalSpectrumVisualization(IReadOnlyList<double> magnitudes, IReadOnlyList<double> phases)
    {
        var width = Math.Max(512, magnitudes.Count * 2);
        const int height = 300;
        var visualization = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);

        var maxMagnitude = magnitudes.Count == 0 ? 1.0 : Math.Max(magnitudes.Max(), 1e-12);
        const double maxPhase = Math.PI;

        var magnitudeCenterY = height / 2 - 20;
        for (var i = 0; i < magnitudes.Count - 1; i++)
        {
            var x1 = (int)(i * (double)width / magnitudes.Count);
            var x2 = (int)((i + 1) * (double)width / magnitudes.Count);
            var y1 = magnitudeCenterY - (int)(100 * magnitudes[i] / maxMagnitude);
            var y2 = magnitudeCenterY - (int)(100 * magnitudes[i + 1] / maxMagnitude);
            Cv2.Line(visualization, new Point(x1, y1), new Point(x2, y2), new Scalar(0, 255, 0), 1);
        }

        var phaseCenterY = height - 50;
        for (var i = 0; i < phases.Count - 1; i++)
        {
            var x1 = (int)(i * (double)width / phases.Count);
            var x2 = (int)((i + 1) * (double)width / phases.Count);
            var y1 = phaseCenterY - (int)(40 * phases[i] / maxPhase);
            var y2 = phaseCenterY - (int)(40 * phases[i + 1] / maxPhase);
            Cv2.Line(visualization, new Point(x1, y1), new Point(x2, y2), new Scalar(255, 0, 255), 1);
        }

        Cv2.PutText(visualization, "Magnitude", new Point(10, 30), HersheyFonts.HersheySimplex, 0.5, new Scalar(0, 255, 0), 1);
        Cv2.PutText(visualization, "Phase", new Point(10, height - 70), HersheyFonts.HersheySimplex, 0.5, new Scalar(255, 0, 255), 1);
        return visualization;
    }

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
