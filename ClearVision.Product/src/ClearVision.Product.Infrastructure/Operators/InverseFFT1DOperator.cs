// InverseFFT1DOperator.cs
// 一维/图像逆 FFT 算子
// 对标: numpy.fft.ifft / OpenCV dft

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
    DisplayName = "信号/图像逆傅里叶变换（IFFT）",
    Description = "对一维复数频谱执行逆 FFT；二维复数频谱输入执行逆 DFT 并重建图像信号。",
    CategoryId = OperatorCategoryId.ImagePreprocessing,
    IconName = "ifft-1d",
    Keywords = new[] { "IFFT", "InverseFFT", "Fourier", "Reconstruction", "Signal", "一维逆FFT", "Inverse FFT 1D" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "一维信号与二维图像逆离散傅里叶变换（IDFT）",
    CoreApi = "InverseFFT1DCore / Cv2.Dft(Inverse | Scale | ComplexOutput) / Cv2.Split / Cv2.ApplyColorMap",
    ImplementationStrategy = "前置严格校验 OutputSize 与复数频谱非空及全量有限性：一维 Complex[] 序列以双精度连续交错缓冲（CV_64FC2）调用 Cv2.Dft(Inverse | Scale | ComplexOutput) 并以包络降采样与抗抖动坐标规划绘制时域波形图；二维复数图像（严格限定双通道浮点 CV_32FC2 / CV_64FC2）执行带尺度归一化的二维逆 DFT，分离出 CV_32FC1 实部与虚部，并以抗常值直流塌缩的线性归一化生成 Bone 伪彩预览图。",
    TimeComplexity = "一维频谱 O(N log N)，二维频谱 O(W×H×log(W×H))",
    TypicalLatency = "连续内存 Marshal.Copy 批处理消除逐点 P/Invoke，常规 1024 点一维逆变换小于 1 毫秒，1024×1024 二维复数频谱约数毫秒至十余毫秒",
    SpaceComplexity = "一维频谱 O(N)，二维频谱 O(W×H)",
    SuitableUseCases = new[] { "紧接在 FFT 与频域滤波算子之后，将滤除周期条纹或高频干扰后的未移位复数频谱还原为空域灰度图像或一维时域信号", "频域相位相关或合成复数频谱的空域实部与虚部分量高精度验证重建" },
    UnsuitableUseCases = new[] { "仅输入单通道幅度谱或普通三通道空域图像直接重建原图（非双通道浮点复数结构会被前置校验明确拒绝）", "经过外部中心化移位（fftshift）却未逆移位（ifftshift）的复数频谱直接输入（会导致重建空域相位棋盘格翻转）" },
    KnownLimitations = new[] { "Image 主图像端口输出的是经 0~255 归一化（对常值正直流图像保留真实灰度级不塌缩为全黑）并套用 Bone 伪彩映射的三通道预览图（CV_8UC3）；如需精确重建浮点数值请读取 Signal 或 Real 端口（一维为 double[]，二维为 CV_32FC1）", "OutputSize 端口传入时须为正整数（> 0），仅对一维复数频谱执行截断（取 min(OutputSize, Length)），未传入或为 null 时保持原始频谱尺寸，不对一维补零也不改变二维频谱输出尺寸" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(InverseFFT1DCore))]
[InputPort("Spectrum", "输入频谱", PortDataType.Any, IsRequired = true, Description = "待逆变换的未移位有限值复数频谱，支持一维 Complex[] 序列或二维双通道浮点复数图像（CV_32FC2 / CV_64FC2 的 ImageWrapper）。")]
[InputPort("OutputSize", "目标输出长度", PortDataType.Integer, IsRequired = false, Description = "可选的一维信号正整数截断点数（传入 > 0 时取前 min(OutputSize, Length) 点执行逆变换；未连接或为 null 时保持原始频谱尺寸）。")]
[OutputPort("Signal", "重建信号", PortDataType.Any, Description = "逆变换重建的主实数信号（与 Real 实部数值一致）：一维输入输出 double[] 数组，二维频谱输入输出单通道 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Real", "实部数据", PortDataType.Any, Description = "逆傅里叶变换结果的实部分量：一维为独立 double[] 数组，二维为单通道浮点 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Imaginary", "虚部数据", PortDataType.Any, Description = "逆傅里叶变换结果的虚部分量（共轭对称实信号频谱重建后接近于零）：一维为 double[] 数组，二维为 CV_32FC1 的 ImageWrapper。")]
[OutputPort("Image", "重建可视化图像", PortDataType.Image, Description = "重建实部信号的可视化预览图（CV_8UC3）：一维绘制绿色时域波形图，二维输出抗常值塌缩归一化后的 Bone 伪彩色图。")]
public class InverseFFT1DOperator : OperatorBase
{
    public override OperatorType OperatorType => OperatorType.InverseFFT1D;

    public InverseFFT1DOperator(ILogger<InverseFFT1DOperator> logger) : base(logger) { }

    protected override Task<OperatorExecutionOutput> ExecuteCoreAsync(
        Operator @operator,
        Dictionary<string, object>? inputs,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!InverseFFT1DCore.TryGetInputEntryCaseInsensitive(inputs, "Spectrum", out var hasSpectrum, out var spectrumInput, out var spectrumKeyError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(spectrumKeyError));
        }

        if (!hasSpectrum || spectrumInput is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Spectrum required."));
        }

        if (!InverseFFT1DCore.TryResolveOutputSize(@operator, inputs, out var requestedOutputSize, out var outputSizeError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(outputSizeError));
        }

        var stopwatch = Stopwatch.StartNew();

        if (InverseFFT1DCore.TryResolveSpectrum1D(
                spectrumInput,
                requestedOutputSize,
                out var isSpectrum1D,
                out var effectiveSpectrum,
                out var spectrum1DError,
                cancellationToken))
        {
            return Task.FromResult(ExecuteSignal1D(effectiveSpectrum, stopwatch, cancellationToken));
        }

        if (isSpectrum1D)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(spectrum1DError));
        }

        if (!TryPrepareComplexSpectrum2D(spectrumInput, out var complexSpectrum, out var resolveError) ||
            complexSpectrum is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(resolveError));
        }

        return Task.FromResult(ExecuteImage2D(complexSpectrum, stopwatch, cancellationToken));
    }

    private OperatorExecutionOutput ExecuteSignal1D(
        Complex[] spectrum,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var interleavedIdft = ComputeRawIdft1D(spectrum, cancellationToken);
        if (!InverseFFT1DCore.TryUnpackReconstructedSignal1D(
                interleavedIdft,
                spectrum.Length,
                out var realSignal,
                out var realCopy,
                out var imaginarySignal,
                out var unpackError,
                cancellationToken))
        {
            return OperatorExecutionOutput.Failure(unpackError);
        }

        Mat? visualization = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            visualization = CreateSignalVisualization(realSignal, cancellationToken);
            stopwatch.Stop();

            var outputData = CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "Signal", realSignal },
                { "Real", realCopy },
                { "Imaginary", imaginarySignal },
                { "SignalLength", realSignal.Length },
                { "TransformKind", "1DSignal" },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });
            visualization = null;
            return OperatorExecutionOutput.Success(outputData);
        }
        catch
        {
            visualization?.Dispose();
            throw;
        }
    }

    private OperatorExecutionOutput ExecuteImage2D(
        Mat complexSpectrum,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        using var complexSpectrumHandle = complexSpectrum;
        Mat? inverseComplex = null;
        Mat? realMat = null;
        Mat? imaginaryMat = null;
        Mat? signalMat = null;
        Mat? visualization = null;
        ImageWrapper? signalWrapper = null;
        ImageWrapper? realWrapper = null;
        ImageWrapper? imaginaryWrapper = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            inverseComplex = new Mat();
            Cv2.Dft(
                complexSpectrumHandle,
                inverseComplex,
                DftFlags.Inverse | DftFlags.Scale | DftFlags.ComplexOutput);

            if (!HasAllFiniteValues(inverseComplex))
            {
                return OperatorExecutionOutput.Failure(
                    "Computed 2D inverse DFT output contains non-finite complex values (NaN or Infinity).");
            }

            if (!TrySplitToFloat32Planes(inverseComplex, out realMat, out imaginaryMat, out var splitError) ||
                realMat is null ||
                imaginaryMat is null)
            {
                return OperatorExecutionOutput.Failure(splitError);
            }

            var realBuffer = ExtractContiguousFloatBuffer(realMat);
            var imagBuffer = ExtractContiguousFloatBuffer(imaginaryMat);
            if (!InverseFFT1DCore.AreAllFinite(realBuffer) || !InverseFFT1DCore.AreAllFinite(imagBuffer))
            {
                return OperatorExecutionOutput.Failure(
                    "Reconstructed 2D spatial signal contains non-finite values or overflows CV_32FC1 finite range.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!InverseFFT1DCore.TryNormalizeRealImageToByteBuffer(
                    realBuffer,
                    realMat.Cols,
                    realMat.Rows,
                    out var previewBytes,
                    out var previewError,
                    cancellationToken))
            {
                return OperatorExecutionOutput.Failure(previewError);
            }

            visualization = CreateBoneVisualization(previewBytes, realMat.Rows, realMat.Cols);
            signalMat = realMat.Clone();

            cancellationToken.ThrowIfCancellationRequested();
            stopwatch.Stop();

            signalWrapper = new ImageWrapper(signalMat);
            signalMat = null;

            realWrapper = new ImageWrapper(realMat);
            realMat = null;

            imaginaryWrapper = new ImageWrapper(imaginaryMat);
            imaginaryMat = null;

            var pixelCount = checked(complexSpectrumHandle.Rows * complexSpectrumHandle.Cols);
            var outputData = CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "Signal", signalWrapper },
                { "Real", realWrapper },
                { "Imaginary", imaginaryWrapper },
                { "SignalLength", pixelCount },
                { "TransformKind", "2DImage" },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });

            visualization = null;
            signalWrapper = null;
            realWrapper = null;
            imaginaryWrapper = null;

            return OperatorExecutionOutput.Success(outputData);
        }
        finally
        {
            imaginaryWrapper?.Dispose();
            realWrapper?.Dispose();
            signalWrapper?.Dispose();
            visualization?.Dispose();
            signalMat?.Dispose();
            imaginaryMat?.Dispose();
            realMat?.Dispose();
            inverseComplex?.Dispose();
        }
    }

    private static double[] ComputeRawIdft1D(ReadOnlySpan<Complex> spectrum, CancellationToken cancellationToken)
    {
        var interleavedSrc = InverseFFT1DCore.PackComplexSpectrumToInterleaved64(spectrum, cancellationToken);
        using var src = new Mat(spectrum.Length, 1, MatType.CV_64FC2);
        CopyDoublesToMat(interleavedSrc, src);

        using var dst = new Mat();
        Cv2.Dft(src, dst, DftFlags.Inverse | DftFlags.Scale | DftFlags.ComplexOutput);
        return ExtractContiguousDoubleBuffer(dst);
    }

    private static bool TryPrepareComplexSpectrum2D(
        object value,
        out Mat? spectrum,
        out string error)
    {
        spectrum = null;
        error = string.Empty;

        if (!ImageWrapper.TryGetFromObject(value, out var wrapper, out var ownsWrapper) || wrapper is null)
        {
            error = "Spectrum must be Complex[] or a 2-channel complex image (CV_32FC2 or CV_64FC2).";
            return false;
        }

        try
        {
            Mat srcMat;
            try
            {
                srcMat = wrapper.GetMat();
            }
            catch (ObjectDisposedException)
            {
                error = "Spectrum image has already been disposed.";
                return false;
            }
            catch (InvalidOperationException ex)
            {
                error = $"Spectrum image could not be decoded: {ex.Message}";
                return false;
            }

            if (srcMat.IsDisposed || srcMat.Empty() || srcMat.Rows <= 0 || srcMat.Cols <= 0)
            {
                error = "Spectrum image is empty.";
                return false;
            }

            var depth = srcMat.Depth();
            var channels = srcMat.Channels();
            if (!InverseFFT1DCore.TryValidateSpectrumImageMetadata(
                    srcMat.Cols,
                    srcMat.Rows,
                    channels,
                    depth,
                    out error))
            {
                return false;
            }

            if (!HasAllFiniteValues(srcMat))
            {
                error = "Spectrum image contains non-finite complex values (NaN or Infinity).";
                return false;
            }

            if (srcMat.Type() == MatType.CV_32FC2 || srcMat.Type() == MatType.CV_64FC2)
            {
                spectrum = srcMat.Clone();
                return true;
            }

            error = $"Unsupported spectrum MatType: {srcMat.Type()}. Expected CV_32FC2 or CV_64FC2.";
            return false;
        }
        finally
        {
            if (ownsWrapper)
            {
                wrapper.Release();
            }
        }
    }

    private static bool TrySplitToFloat32Planes(
        Mat inverseComplex,
        out Mat? real32F,
        out Mat? imaginary32F,
        out string error)
    {
        real32F = null;
        imaginary32F = null;
        error = string.Empty;

        Cv2.Split(inverseComplex, out var rawChannels);
        var ownedChannels = new Mat?[rawChannels.Length];
        for (var i = 0; i < rawChannels.Length; i++)
        {
            ownedChannels[i] = rawChannels[i];
        }

        Mat? localReal = null;
        Mat? localImag = null;
        try
        {
            if (ownedChannels.Length != 2)
            {
                error = "Inverse FFT requires a 2-channel complex spectrum.";
                return false;
            }

            var ch0 = ownedChannels[0]!;
            if (ch0.Type() == MatType.CV_32FC1)
            {
                localReal = ch0;
                ownedChannels[0] = null;
            }
            else
            {
                localReal = new Mat();
                ch0.ConvertTo(localReal, MatType.CV_32FC1);
            }

            var ch1 = ownedChannels[1]!;
            if (ch1.Type() == MatType.CV_32FC1)
            {
                localImag = ch1;
                ownedChannels[1] = null;
            }
            else
            {
                localImag = new Mat();
                ch1.ConvertTo(localImag, MatType.CV_32FC1);
            }

            real32F = localReal;
            localReal = null;
            imaginary32F = localImag;
            localImag = null;
            return true;
        }
        finally
        {
            localImag?.Dispose();
            localReal?.Dispose();
            for (var i = 0; i < ownedChannels.Length; i++)
            {
                ownedChannels[i]?.Dispose();
            }
        }
    }

    private static Mat CreateSignalVisualization(
        IReadOnlyList<double> signal,
        CancellationToken cancellationToken)
    {
        var plan = InverseFFT1DCore.BuildSignalWaveformPlotPlan(signal, cancellationToken);
        var visualization = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            var axisColor = new Scalar(100, 100, 100);
            var signalColor = new Scalar(0, 255, 0);

            Cv2.Line(
                visualization,
                new Point(plan.CenterAxisSegment.X1, plan.CenterAxisSegment.Y1),
                new Point(plan.CenterAxisSegment.X2, plan.CenterAxisSegment.Y2),
                axisColor,
                1,
                LineTypes.Link8);

            foreach (var segment in plan.Segments)
            {
                Cv2.Line(
                    visualization,
                    new Point(segment.X1, segment.Y1),
                    new Point(segment.X2, segment.Y2),
                    signalColor,
                    1);
            }

            if (plan.SingleSamplePoint is { } singlePoint)
            {
                Cv2.Circle(visualization, new Point(singlePoint.X, singlePoint.Y), 3, signalColor, -1);
            }

            Cv2.PutText(
                visualization,
                $"Signal (n={signal.Count})",
                new Point(10, 30),
                HersheyFonts.HersheySimplex,
                0.6,
                signalColor,
                2);

            return visualization;
        }
        catch
        {
            visualization.Dispose();
            throw;
        }
    }

    private static Mat CreateBoneVisualization(byte[] normalizedBytes, int rows, int cols)
    {
        using var normalizedMat = CreateByteMatFromBuffer(normalizedBytes, rows, cols);
        var visualization = new Mat();
        try
        {
            Cv2.ApplyColorMap(normalizedMat, visualization, ColormapTypes.Bone);
            return visualization;
        }
        catch
        {
            visualization.Dispose();
            throw;
        }
    }

    private static bool HasAllFiniteValues(Mat mat)
    {
        var depth = mat.Depth();
        var count = checked(mat.Rows * mat.Cols * mat.Channels());
        if (count <= 0)
        {
            return false;
        }

        if (depth == MatType.CV_32F)
        {
            var buffer = ExtractContiguousFloatBuffer(mat);
            return InverseFFT1DCore.AreAllFinite(buffer);
        }

        if (depth == MatType.CV_64F)
        {
            var buffer = ExtractContiguousDoubleBuffer(mat);
            return InverseFFT1DCore.AreAllFinite(buffer);
        }

        return true;
    }

    private static float[] ExtractContiguousFloatBuffer(Mat mat)
    {
        var count = checked(mat.Rows * mat.Cols * mat.Channels());
        var buffer = new float[count];
        if (count == 0)
        {
            return buffer;
        }

        if (mat.IsContinuous())
        {
            Marshal.Copy(mat.Data, buffer, 0, count);
        }
        else
        {
            using var contiguous = mat.Clone();
            Marshal.Copy(contiguous.Data, buffer, 0, count);
        }

        return buffer;
    }

    private static double[] ExtractContiguousDoubleBuffer(Mat mat)
    {
        var count = checked(mat.Rows * mat.Cols * mat.Channels());
        var buffer = new double[count];
        if (count == 0)
        {
            return buffer;
        }

        if (mat.IsContinuous())
        {
            Marshal.Copy(mat.Data, buffer, 0, count);
        }
        else
        {
            using var contiguous = mat.Clone();
            Marshal.Copy(contiguous.Data, buffer, 0, count);
        }

        return buffer;
    }

    private static void CopyDoublesToMat(double[] buffer, Mat mat)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        if (mat.IsContinuous())
        {
            Marshal.Copy(buffer, 0, mat.Data, buffer.Length);
        }
        else
        {
            var rowElements = checked(mat.Cols * mat.Channels());
            for (var y = 0; y < mat.Rows; y++)
            {
                Marshal.Copy(buffer, y * rowElements, mat.Ptr(y), rowElements);
            }
        }
    }

    private static Mat CreateByteMatFromBuffer(byte[] buffer, int rows, int cols)
    {
        var mat = new Mat(rows, cols, MatType.CV_8UC1);
        try
        {
            if (buffer.Length > 0)
            {
                if (mat.IsContinuous())
                {
                    Marshal.Copy(buffer, 0, mat.Data, buffer.Length);
                }
                else
                {
                    for (var y = 0; y < rows; y++)
                    {
                        Marshal.Copy(buffer, y * cols, mat.Ptr(y), cols);
                    }
                }
            }

            return mat;
        }
        catch
        {
            mat.Dispose();
            throw;
        }
    }

    public override ValidationResult ValidateParameters(Operator @operator) => ValidationResult.Valid();
}
