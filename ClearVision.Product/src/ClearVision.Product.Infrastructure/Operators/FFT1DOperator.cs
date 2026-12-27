// FFT1DOperator.cs
// 一维/图像频谱算子
// 对标: numpy.fft.fft / OpenCV dft

using System.Diagnostics;
using System.Runtime.InteropServices;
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
    Keywords = new[] { "FFT", "Fourier", "Frequency", "Spectrum", "DFT", "一维FFT", "FFT 1D" },
    Version = "1.1.0"
)]
[AlgorithmInfo(
    Name = "一维信号与二维图像离散傅里叶变换（DFT）",
    CoreApi = "FFT1DCore / OperatorImageDepthHelper.EnsureSingleChannelGray / Cv2.Dft / Cv2.Magnitude / Cv2.Phase / Cv2.ApplyColorMap",
    ImplementationStrategy = "自动识别输入类型并严格校验非空与有限数值：一维有限数值数组封装为连续复数缓冲调用 Cv2.Dft；图像输入（支持 1/3/4 通道与 8U/16U/32F/64F）统一转为单通道 CV_32FC1 灰度后执行二维复数 DFT，分离实部与虚部计算幅度谱、相位谱，并以标准 fftshift 中心化与抗塌缩对数拉伸生成伪彩预览图。",
    TimeComplexity = "一维信号 O(N log N)，二维图像 O(W×H×log(W×H))",
    TypicalLatency = "二维象限移位与对数归一化采用纯托管连续缓冲与 Marshal.Copy 批处理，常规 1024×1024 图像约数毫秒至十余毫秒",
    SpaceComplexity = "一维信号 O(N)，二维图像 O(W×H)",
    SuitableUseCases = new[] { "织物、晶圆、显示屏或印刷网点等周期性背景纹理的频域特征提取与频域陷波/带阻滤波前置变换", "一维灰度剖面信号或传感器采样序列的主频成分与相位分析" },
    UnsuitableUseCases = new[] { "需要逐颜色通道保留独立色彩频谱的多通道彩色频域重建（图像输入会统一转为单通道灰度）", "非平稳瞬态局部突变信号的时频联合定位（仅提供全局频谱，不具备短时傅里叶或小波的局部空间分辨率）" },
    KnownLimitations = new[] { "输出的复数频谱 Spectrum 未做象限中心化移位（IsShifted=false，零频在左上角），仅可视化预览图做了标准 fftshift 中心化对数拉伸", "Axis 输入端口仅为历史配置兼容保留，当前图像输入固定执行完整二维 DFT 而不按单轴逐行/逐列变换" },
    Dependencies = new[] { "OpenCvSharp" }
)]
[OperatorGenerationDependency(typeof(FFT1DCore))]
[OperatorGenerationDependency(typeof(OperatorImageDepthHelper))]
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
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryResolveInputPort(inputs, "Input", out var input, out var inputPortError))
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(inputPortError));
        }

        if (input is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure("Input required."));
        }

        var stopwatch = Stopwatch.StartNew();

        if (FFT1DCore.TryResolveSignal1D(input, out var isSignalInput, out var signal, out var signalError))
        {
            return Task.FromResult(ExecuteSignal1D(signal, stopwatch, cancellationToken));
        }

        if (isSignalInput)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(signalError));
        }

        if (!TryPrepareSingleChannelFloatImage(input, out var singleChannelFloat, out var imageError) ||
            singleChannelFloat is null)
        {
            return Task.FromResult(OperatorExecutionOutput.Failure(imageError));
        }

        return Task.FromResult(ExecuteImage2D(singleChannelFloat, stopwatch, cancellationToken));
    }

    private OperatorExecutionOutput ExecuteSignal1D(
        double[] signal,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var interleavedDft = ComputeRawDft1D(signal, cancellationToken);
        if (!FFT1DCore.TryUnpackComplexSpectrum1D(
                interleavedDft,
                signal.Length,
                out var spectrum,
                out var magnitudes,
                out var phases,
                out var unpackError,
                cancellationToken))
        {
            return OperatorExecutionOutput.Failure(unpackError);
        }

        Mat? visualization = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            visualization = CreateSignalSpectrumVisualization(magnitudes, phases, cancellationToken);
            stopwatch.Stop();

            var outputData = CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "Spectrum", spectrum },
                { "Magnitude", magnitudes },
                { "Phase", phases },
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
        Mat singleChannelFloat,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        using var singleChannelFloatHandle = singleChannelFloat;
        Mat? complexSpectrum = null;
        Mat? magnitude = null;
        Mat? phase = null;
        Mat? visualization = null;
        ImageWrapper? spectrumWrapper = null;
        ImageWrapper? magnitudeWrapper = null;
        ImageWrapper? phaseWrapper = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            complexSpectrum = new Mat();
            Cv2.Dft(singleChannelFloatHandle, complexSpectrum, DftFlags.ComplexOutput);

            if (!HasAllFiniteValues(complexSpectrum))
            {
                return OperatorExecutionOutput.Failure("Computed 2D DFT spectrum contains non-finite complex values (NaN or Infinity).");
            }

            ComputeMagnitudeAndPhase2D(complexSpectrum, out magnitude, out phase);
            var magnitudeBuffer = ExtractContiguousFloatBuffer(magnitude);
            if (!FFT1DCore.AreAllFinite(magnitudeBuffer) || !HasAllFiniteValues(phase))
            {
                return OperatorExecutionOutput.Failure("Computed 2D spectrum magnitude or phase contains non-finite values (NaN or Infinity).");
            }

            cancellationToken.ThrowIfCancellationRequested();
            visualization = CreateSpectrumVisualization2D(
                magnitudeBuffer,
                complexSpectrum.Cols,
                complexSpectrum.Rows,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            stopwatch.Stop();

            spectrumWrapper = new ImageWrapper(complexSpectrum);
            complexSpectrum = null;

            magnitudeWrapper = new ImageWrapper(magnitude);
            magnitude = null;

            phaseWrapper = new ImageWrapper(phase);
            phase = null;

            var outputData = CreateImageOutput(visualization, new Dictionary<string, object>
            {
                { "Spectrum", spectrumWrapper },
                { "Magnitude", magnitudeWrapper },
                { "Phase", phaseWrapper },
                { "TransformKind", "2DImage" },
                { "IsShifted", false },
                { "ProcessingTimeMs", stopwatch.ElapsedMilliseconds }
            });
            visualization = null;
            spectrumWrapper = null;
            magnitudeWrapper = null;
            phaseWrapper = null;

            return OperatorExecutionOutput.Success(outputData);
        }
        finally
        {
            phaseWrapper?.Dispose();
            magnitudeWrapper?.Dispose();
            spectrumWrapper?.Dispose();
            visualization?.Dispose();
            phase?.Dispose();
            magnitude?.Dispose();
            complexSpectrum?.Dispose();
        }
    }

    private static double[] ComputeRawDft1D(ReadOnlySpan<double> signal, CancellationToken cancellationToken)
    {
        var interleavedSrc = FFT1DCore.PackRealSignalToInterleavedComplex64(signal, cancellationToken);
        using var src = new Mat(signal.Length, 1, MatType.CV_64FC2);
        CopyDoublesToMat(interleavedSrc, src);

        using var dst = new Mat();
        Cv2.Dft(src, dst, DftFlags.ComplexOutput);
        return ExtractContiguousDoubleBuffer(dst);
    }

    private static bool TryPrepareSingleChannelFloatImage(
        object input,
        out Mat? singleChannelFloat,
        out string error)
    {
        singleChannelFloat = null;
        error = string.Empty;

        if (!ImageWrapper.TryGetFromObject(input, out var imageWrapper, out var ownsWrapper) || imageWrapper is null)
        {
            error = "Input must be a numeric 1D array or image.";
            return false;
        }

        try
        {
            Mat srcMat;
            try
            {
                srcMat = imageWrapper.GetMat();
            }
            catch (ObjectDisposedException)
            {
                error = "Input image has already been disposed.";
                return false;
            }
            catch (InvalidOperationException ex)
            {
                error = $"Input image could not be decoded: {ex.Message}";
                return false;
            }

            if (srcMat.IsDisposed || srcMat.Empty() || srcMat.Rows <= 0 || srcMat.Cols <= 0)
            {
                error = "Input image is empty.";
                return false;
            }

            var depth = srcMat.Depth();
            var channels = srcMat.Channels();
            if (!FFT1DCore.TryValidateImageMetadata(srcMat.Cols, srcMat.Rows, channels, depth, out error))
            {
                return false;
            }

            if ((depth == MatType.CV_32F || depth == MatType.CV_64F) && !HasAllFiniteValues(srcMat))
            {
                error = "Input image contains non-finite pixel values (NaN or Infinity).";
                return false;
            }

            Mat? gray = null;
            Mat? floatGray = null;
            try
            {
                if (depth == MatType.CV_64F && channels > 1)
                {
                    using var converted32F = new Mat();
                    srcMat.ConvertTo(converted32F, MatType.MakeType(MatType.CV_32F, channels));
                    if (!HasAllFiniteValues(converted32F))
                    {
                        error = "Input CV_64F image contains pixel values that overflow CV_32F finite range.";
                        return false;
                    }

                    floatGray = OperatorImageDepthHelper.EnsureSingleChannelGray(converted32F);
                }
                else
                {
                    gray = OperatorImageDepthHelper.EnsureSingleChannelGray(srcMat);
                    if (gray.Type() == MatType.CV_32FC1)
                    {
                        floatGray = gray;
                        gray = null;
                    }
                    else
                    {
                        floatGray = new Mat();
                        gray.ConvertTo(floatGray, MatType.CV_32FC1);
                    }
                }

                var grayBuffer = ExtractContiguousFloatBuffer(floatGray);
                if (!FFT1DCore.AreAllFinite(grayBuffer))
                {
                    floatGray.Dispose();
                    floatGray = null;
                    error = "Input image contains non-finite values after CV_32FC1 conversion.";
                    return false;
                }

                singleChannelFloat = floatGray;
                floatGray = null;
                return true;
            }
            finally
            {
                floatGray?.Dispose();
                gray?.Dispose();
            }
        }
        finally
        {
            if (ownsWrapper)
            {
                imageWrapper.Release();
            }
        }
    }

    private static bool TryResolveInputPort(
        Dictionary<string, object>? inputs,
        string portName,
        out object? value,
        out string error)
    {
        value = null;
        error = string.Empty;
        if (inputs is null)
        {
            error = $"{portName} required.";
            return false;
        }

        string? matchedKey = null;
        foreach (var kvp in inputs)
        {
            if (!kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"Ambiguous case-conflicting input keys '{matchedKey}' and '{kvp.Key}' for port '{portName}'.";
                return false;
            }

            matchedKey = kvp.Key;
            value = kvp.Value;
        }

        if (matchedKey is null)
        {
            error = $"{portName} required.";
            return false;
        }

        return true;
    }

    private static void ComputeMagnitudeAndPhase2D(Mat complexSpectrum, out Mat magnitude, out Mat phase)
    {
        Cv2.Split(complexSpectrum, out var channels);
        Mat? localMagnitude = null;
        Mat? localPhase = null;
        try
        {
            if (channels.Length != 2)
            {
                throw new InvalidOperationException("Expected a 2-channel complex spectrum from Cv2.Dft.");
            }

            localMagnitude = new Mat();
            Cv2.Magnitude(channels[0], channels[1], localMagnitude);

            // 与 1D 相位 (Math.Atan2) 统一采用 [-π, π] 弧度主值域，避免 OpenCV Cv2.Phase 输出 [0, 2π) 造成 1D/2D 契约割裂
            var reBuf = ExtractContiguousFloatBuffer(channels[0]);
            var imBuf = ExtractContiguousFloatBuffer(channels[1]);
            var phaseBuf = new float[reBuf.Length];
            for (var i = 0; i < reBuf.Length; i++)
            {
                phaseBuf[i] = MathF.Atan2(imBuf[i], reBuf[i]);
            }

            localPhase = new Mat(complexSpectrum.Rows, complexSpectrum.Cols, MatType.CV_32FC1);
            if (phaseBuf.Length > 0)
            {
                Marshal.Copy(phaseBuf, 0, localPhase.Data, phaseBuf.Length);
            }

            magnitude = localMagnitude;
            localMagnitude = null;
            phase = localPhase;
            localPhase = null;
        }
        finally
        {
            localPhase?.Dispose();
            localMagnitude?.Dispose();
            foreach (var channel in channels)
            {
                channel.Dispose();
            }
        }
    }

    private static Mat CreateSpectrumVisualization2D(
        ReadOnlySpan<float> linearMagnitudeBuffer,
        int width,
        int height,
        CancellationToken cancellationToken)
    {
        var normalizedBytes = FFT1DCore.CreateShiftedLogMagnitudeByteBuffer(
            linearMagnitudeBuffer,
            width,
            height,
            cancellationToken);

        using var normalizedMat = CreateByteMatFromBuffer(normalizedBytes, height, width);
        var visualization = new Mat();
        try
        {
            Cv2.ApplyColorMap(normalizedMat, visualization, ColormapTypes.Jet);
            return visualization;
        }
        catch
        {
            visualization.Dispose();
            throw;
        }
    }

    private static Mat CreateSignalSpectrumVisualization(
        IReadOnlyList<double> magnitudes,
        IReadOnlyList<double> phases,
        CancellationToken cancellationToken)
    {
        var plan = FFT1DCore.BuildSignalSpectrumPlotPlan(magnitudes, phases, cancellationToken);
        var visualization = new Mat(plan.Height, plan.Width, MatType.CV_8UC3, Scalar.Black);
        try
        {
            var magnitudeColor = new Scalar(0, 255, 0);
            var phaseColor = new Scalar(255, 0, 255);

            foreach (var segment in plan.MagnitudeSegments)
            {
                Cv2.Line(
                    visualization,
                    new Point(segment.X1, segment.Y1),
                    new Point(segment.X2, segment.Y2),
                    magnitudeColor,
                    1);
            }

            if (plan.SingleMagnitudePoint is { } magPoint)
            {
                Cv2.Circle(visualization, new Point(magPoint.X, magPoint.Y), 3, magnitudeColor, -1);
            }

            foreach (var segment in plan.PhaseSegments)
            {
                Cv2.Line(
                    visualization,
                    new Point(segment.X1, segment.Y1),
                    new Point(segment.X2, segment.Y2),
                    phaseColor,
                    1);
            }

            if (plan.SinglePhasePoint is { } phasePoint)
            {
                Cv2.Circle(visualization, new Point(phasePoint.X, phasePoint.Y), 3, phaseColor, -1);
            }

            Cv2.PutText(visualization, "Magnitude", new Point(10, 30), HersheyFonts.HersheySimplex, 0.5, magnitudeColor, 1);
            Cv2.PutText(visualization, "Phase", new Point(10, plan.Height - 70), HersheyFonts.HersheySimplex, 0.5, phaseColor, 1);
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
            return FFT1DCore.AreAllFinite(buffer);
        }

        if (depth == MatType.CV_64F)
        {
            var buffer = ExtractContiguousDoubleBuffer(mat);
            return FFT1DCore.AreAllFinite(buffer);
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
