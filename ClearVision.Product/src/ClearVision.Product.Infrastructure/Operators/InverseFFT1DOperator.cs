// InverseFFT1DOperator.cs
// 一维/图像逆 FFT 算子
// 对标: numpy.fft.ifft / OpenCV dft

using System.Numerics;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using Microsoft.Extensions.Logging;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Operators;

[OperatorMeta(
    DisplayName = "信号/图像逆傅里叶变换（IFFT）",
    Description = "对一维复数频谱执行逆 FFT；二维复数频谱输入执行逆 DFT 并重建图像信号。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "ifft-1d",
    Keywords = new[] { "IFFT", "InverseFFT", "Fourier", "Reconstruction", "Signal", "一维逆FFT", "Inverse FFT 1D" }
)]
[AlgorithmInfo(
    Name = "一维信号与二维图像逆离散傅里叶变换（IDFT）",
    CoreApi = "Cv2.Dft(Inverse | Scale | ComplexOutput) / Cv2.Split / Cv2.Normalize / Cv2.ApplyColorMap",
    ImplementationStrategy = "接收一维 Complex[] 或二维双通道复数频谱（自动转换为 CV_32FC2），以 DftFlags.Inverse | Scale | ComplexOutput 执行带尺度归一化的逆 DFT，分离出重建实部信号与虚部残差，并生成波形折线图或 Bone 伪彩预览图。",
    TimeComplexity = "一维频谱 O(N log N)，二维频谱 O(W×H×log(W×H))",
    TypicalLatency = "取决于频谱点数或二维尺寸的素因子分解特性，常规 1024×1024 二维复数频谱逆变换约数毫秒至十余毫秒",
    SpaceComplexity = "一维频谱 O(N)，二维频谱 O(W×H)",
    SuitableUseCases = new[] { "紧接在 FFT 与频域滤波算子之后，将滤除周期条纹或高频干扰后的复数频谱还原为空域灰度图像或一维时域信号", "频域相位相关或合成复数频谱的空域实部与虚部分量验证重建" },
    UnsuitableUseCases = new[] { "仅输入单通道幅度谱（无相位或非双通道复数结构）直接重建原图（缺少虚部构成的复数双通道会导致校验失败）", "经过外部中心化移位（fftshift）却未逆移位（ifftshift）的复数频谱直接重建（会导致重建空域相位棋盘格翻转）" },
    KnownLimitations = new[] { "Image 主图像端口输出的是经 0~255 归一化并套用 Bone 伪彩映射的三通道可视化预览图（CV_8UC3）；如需精确重建浮点图像请读取 Signal 或 Real 端口（CV_32FC1）", "OutputSize 端口仅对一维 Complex[] 频谱生效且仅支持截断（取 min(OutputSize, Length)），不对一维补零也不改变二维频谱输出尺寸" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[InputPort("Spectrum", "输入频谱", PortDataType.Any, IsRequired = true, Description = "待逆变换的未移位复数频谱，支持一维 Complex[] 数组或二维双通道复数图像（CV_32FC2 的 ImageWrapper）。")]
[InputPort("OutputSize", "目标输出长度", PortDataType.Integer, IsRequired = false, Description = "可选的一维信号截断点数（大于 0 时取前 min(OutputSize, Length) 点做逆变换）；设为 0 或输入二维图像频谱时保持原始尺寸。")]
[OutputPort("Signal", "重建信号", PortDataType.Any, Description = "逆变换重建的主实数信号（与 Real 实部一致）：一维输入输出 double[] 数组，二维频谱输入输出单通道 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Real", "实部数据", PortDataType.Any, Description = "逆傅里叶变换结果的实部分量：一维为 double[] 数组，二维为单通道浮点 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Imaginary", "虚部数据", PortDataType.Any, Description = "逆傅里叶变换结果的虚部分量（对称实信号频谱重建后通常接近于零）：一维为 double[] 数组，二维为 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Image", "重建可视化图像", PortDataType.Image, Description = "重建实部信号的可视化预览图（CV_8UC3）：一维绘制绿色时域波形图，二维输出 MinMax 归一化后的 Bone 伪彩色图。")]
public class InverseFFT1DOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.InverseFFT1D;

    public InverseFFT1DOperator(ILogger<InverseFFT1DOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        if (inputs?.TryGetValue("Spectrum", out var spectrumInput) != true || spectrumInput == null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Spectrum required."));
        }

        var outputSize = GetInt(inputs, "OutputSize", 0);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        if (spectrumInput is Complex[] spectrum)
        {
            var count = outputSize > 0 ? Math.Min(outputSize, spectrum.Length) : spectrum.Length;
            var reconstructed = IFFTComplex(spectrum.Take(count).ToArray());
            var realSignal = reconstructed.Select(static value => value.Real).ToArray();
            var imaginarySignal = reconstructed.Select(static value => value.Imaginary).ToArray();
            var visualization = CreateSignalVisualization(realSignal);

            stopwatch.Stop();
            return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "Signal", realSignal },
                { "Real", realSignal },
                { "Imaginary", imaginarySignal },
                { "SignalLength", realSignal.Length },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            })));
        }

        if (!TryResolveComplexSpectrum(spectrumInput, out var complexSpectrum, out var resolveError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));
        }

        using var complexSpectrumHandle = complexSpectrum;
        using var inverseComplex = new Mat();
        Cv2.Dft(complexSpectrumHandle, inverseComplex, DftFlags.Inverse | DftFlags.Scale | DftFlags.ComplexOutput);
        Cv2.Split(inverseComplex, out var channels);
        if (channels.Length != 2)
        {
            foreach (var channel in channels)
            {
                channel.Dispose();
            }

            return Task.FromResult(OperatorExecutionOutput.Failure("Inverse FFT requires a 2-channel complex spectrum."));
        }

        var realMat = channels[0];
        var imaginaryMat = channels[1];
        var signalMat = realMat.Clone();
        var visualization2D = CreateImageVisualization(realMat);

        stopwatch.Stop();
        return Task.FromResult(OperatorExecutionOutput.Success(CreateImageOutput(visualization2D, new Dictionary<string, object>
        {
            { "Signal", new ImageWrapper(signalMat) },
            { "Real", new ImageWrapper(realMat) },
            { "Imaginary", new ImageWrapper(imaginaryMat) },
            { "SignalLength", signalMat.Rows * signalMat.Cols },
            { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
        })));
    }

    private static bool TryResolveComplexSpectrum(object value, out Mat spectrum, out string error)
    {
        spectrum = new Mat();
        error = string.Empty;

        if (!ImageWrapper.TryGetFromObject(value, out var wrapper) || wrapper == null)
        {
            error = "Spectrum must be Complex[] or a 2-channel complex image.";
            return false;
        }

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

        spectrum = new Mat();
        mat.ConvertTo(spectrum, MatType.CV_32FC2);
        return true;
    }

    private static Complex[] IFFTComplex(IReadOnlyList<Complex> spectrum)
    {
        var data = new Vec2f[spectrum.Count];
        for (var i = 0; i < spectrum.Count; i++)
        {
            data[i] = new Vec2f((float)spectrum[i].Real, (float)spectrum[i].Imaginary);
        }

        using var src = new Mat(spectrum.Count, 1, MatType.CV_32FC2, data);
        using var dst = new Mat();
        Cv2.Dft(src, dst, DftFlags.Inverse | DftFlags.Scale | DftFlags.ComplexOutput);

        var result = new Complex[spectrum.Count];
        for (var i = 0; i < spectrum.Count; i++)
        {
            var value = dst.At<Vec2f>(i, 0);
            result[i] = new Complex(value.Item0, value.Item1);
        }

        return result;
    }

    private static Mat CreateSignalVisualization(IReadOnlyList<double> signal)
    {
        var width = Math.Max(512, signal.Count);
        const int height = 300;
        var visualization = new Mat(height, width, MatType.CV_8UC3, Scalar.Black);

        var minValue = signal.Count == 0 ? 0.0 : signal.Min();
        var maxValue = signal.Count == 0 ? 1.0 : signal.Max();
        var range = Math.Max(maxValue - minValue, 1e-12);

        var centerY = height / 2;
        var previousX = 0;
        var previousY = centerY;

        for (var i = 0; i < signal.Count; i++)
        {
            var x = (int)(i * (double)width / Math.Max(signal.Count, 1));
            var y = centerY - (int)(100 * (signal[i] - minValue) / range - 50);
            if (i > 0)
            {
                Cv2.Line(visualization, new Point(previousX, previousY), new Point(x, y), new Scalar(0, 255, 0), 1);
            }

            previousX = x;
            previousY = y;
        }

        Cv2.Line(visualization, new Point(0, centerY), new Point(width, centerY), new Scalar(100, 100, 100), 1, LineTypes.Link8);
        Cv2.PutText(visualization, $"Signal (n={signal.Count})", new Point(10, 30), HersheyFonts.HersheySimplex, 0.6, new Scalar(0, 255, 0), 2);
        return visualization;
    }

    private static Mat CreateImageVisualization(Mat realSignal)
    {
        using var normalized = new Mat();
        Cv2.Normalize(realSignal, normalized, 0, 255, NormTypes.MinMax);
        normalized.ConvertTo(normalized, MatType.CV_8UC1);

        var visualization = new Mat();
        Cv2.ApplyColorMap(normalized, visualization, ColormapTypes.Bone);
        return visualization;
    }

    private static int GetInt(Dictionary<string, object>? inputs, string key, int defaultValue) =>
        inputs?.TryGetValue(key, out var value) == true && value is int integer ? integer : defaultValue;

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
