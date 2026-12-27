// FFT1DCore.cs
// 一维/二维傅里叶变换纯托管核心逻辑（零 OpenCV 原生依赖）

using System.Numerics;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct PlotPoint2D(int X, int Y);

internal readonly record struct PlotSegment2D(int X1, int Y1, int X2, int Y2);

internal readonly record struct SignalSpectrumPlotPlan(
    int Width,
    int Height,
    PlotSegment2D[] MagnitudeSegments,
    PlotPoint2D? SingleMagnitudePoint,
    PlotSegment2D[] PhaseSegments,
    PlotPoint2D? SinglePhasePoint);

internal static class FFT1DCore
{
    public const int DepthCv8U = 0;
    public const int DepthCv16U = 2;
    public const int DepthCv32F = 5;
    public const int DepthCv64F = 6;

    public const float ZeroSpectrumLogEpsilon = 1e-12f;
    public const float FlatSpectrumRelativeEpsilon = 1e-7f;
    public const byte ConstantNonZeroSpectrumByte = 255;

    public const int SignalVisualizationHeight = 300;
    public const int MinSignalVisualizationWidth = 512;
    public const int MaxSignalVisualizationWidth = 4096;

    public static bool TryResolveSignal1D(
        object? input,
        out bool isSignalInput,
        out double[] signal,
        out string error)
    {
        signal = Array.Empty<double>();
        error = string.Empty;

        switch (input)
        {
            case double[] doubles:
            {
                isSignalInput = true;
                if (doubles.Length == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                var snapshot = new double[doubles.Length];
                for (var i = 0; i < doubles.Length; i++)
                {
                    var value = doubles[i];
                    if (!double.IsFinite(value))
                    {
                        error = $"1D input signal contains non-finite value at index {i}.";
                        return false;
                    }

                    snapshot[i] = value;
                }

                signal = snapshot;
                return true;
            }

            case float[] singles:
            {
                isSignalInput = true;
                if (singles.Length == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                var converted = new double[singles.Length];
                for (var i = 0; i < singles.Length; i++)
                {
                    var value = (double)singles[i];
                    if (!double.IsFinite(value))
                    {
                        error = $"1D input signal contains non-finite value at index {i}.";
                        return false;
                    }

                    converted[i] = value;
                }

                signal = converted;
                return true;
            }

            case int[] integers:
            {
                isSignalInput = true;
                if (integers.Length == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                var converted = new double[integers.Length];
                for (var i = 0; i < integers.Length; i++)
                {
                    converted[i] = integers[i];
                }

                signal = converted;
                return true;
            }

            case JsonElement { ValueKind: JsonValueKind.Array } jsonArray:
            {
                isSignalInput = true;
                var len = jsonArray.GetArrayLength();
                if (len == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                var converted = new double[len];
                var idx = 0;
                foreach (var elem in jsonArray.EnumerateArray())
                {
                    if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetDouble(out var v) || !double.IsFinite(v))
                    {
                        error = $"1D JSON input signal contains non-numeric or non-finite value at index {idx}.";
                        return false;
                    }

                    converted[idx++] = v;
                }

                signal = converted;
                return true;
            }

            case IEnumerable<double> doubleSeq:
            {
                isSignalInput = true;
                var list = new List<double>();
                var idx = 0;
                foreach (var value in doubleSeq)
                {
                    if (!double.IsFinite(value))
                    {
                        error = $"1D input signal contains non-finite value at index {idx}.";
                        return false;
                    }

                    list.Add(value);
                    idx++;
                }

                if (list.Count == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                signal = list.ToArray();
                return true;
            }

            case IEnumerable<float> floatSeq:
            {
                isSignalInput = true;
                var list = new List<double>();
                var idx = 0;
                foreach (var value in floatSeq)
                {
                    if (!float.IsFinite(value))
                    {
                        error = $"1D input signal contains non-finite value at index {idx}.";
                        return false;
                    }

                    list.Add(value);
                    idx++;
                }

                if (list.Count == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                signal = list.ToArray();
                return true;
            }

            case IEnumerable<int> intSeq:
            {
                isSignalInput = true;
                var list = new List<double>();
                foreach (var value in intSeq)
                {
                    list.Add(value);
                }

                if (list.Count == 0)
                {
                    error = "1D input signal array must not be empty.";
                    return false;
                }

                signal = list.ToArray();
                return true;
            }

            default:
                isSignalInput = false;
                return false;
        }
    }

    public static double[] PackRealSignalToInterleavedComplex64(
        ReadOnlySpan<double> signal,
        CancellationToken cancellationToken = default)
    {
        if (signal.IsEmpty)
        {
            throw new ArgumentException("Signal must not be empty.", nameof(signal));
        }

        var interleaved = new double[checked(signal.Length * 2)];
        for (var i = 0; i < signal.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = signal[i];
            if (!double.IsFinite(value))
            {
                throw new ArgumentException($"Signal contains non-finite value at index {i}.", nameof(signal));
            }

            interleaved[i * 2] = value;
        }

        return interleaved;
    }

    public static bool TryUnpackComplexSpectrum1D(
        ReadOnlySpan<double> interleavedComplex,
        int sampleCount,
        out Complex[] spectrum,
        out double[] magnitudes,
        out double[] phases,
        out string error,
        CancellationToken cancellationToken = default)
    {
        spectrum = Array.Empty<Complex>();
        magnitudes = Array.Empty<double>();
        phases = Array.Empty<double>();

        if (sampleCount <= 0)
        {
            error = "1D spectrum sample count must be positive.";
            return false;
        }

        var requiredLength = checked(sampleCount * 2);
        if (interleavedComplex.Length < requiredLength)
        {
            error = "Interleaved 1D DFT buffer is smaller than expected sample count.";
            return false;
        }

        var unpackedSpectrum = new Complex[sampleCount];
        var unpackedMagnitudes = new double[sampleCount];
        var unpackedPhases = new double[sampleCount];

        for (var i = 0; i < sampleCount; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var real = interleavedComplex[i * 2];
            var imag = interleavedComplex[i * 2 + 1];
            if (!double.IsFinite(real) || !double.IsFinite(imag))
            {
                error = $"Computed 1D DFT spectrum contains non-finite complex value at index {i}.";
                return false;
            }

            var complex = new Complex(real, imag);
            var magnitude = complex.Magnitude;
            var phase = complex.Phase;
            if (!double.IsFinite(magnitude) || !double.IsFinite(phase))
            {
                error = $"Computed 1D DFT spectrum magnitude or phase overflowed finite range at index {i}.";
                return false;
            }

            unpackedSpectrum[i] = complex;
            unpackedMagnitudes[i] = magnitude;
            unpackedPhases[i] = phase;
        }

        spectrum = unpackedSpectrum;
        magnitudes = unpackedMagnitudes;
        phases = unpackedPhases;
        error = string.Empty;
        return true;
    }

    public static bool IsSupportedImageChannelCount(int channels) =>
        channels is 1 or 3 or 4;

    public static bool IsSupportedImageDepth(int depth) =>
        depth is DepthCv8U or DepthCv16U or DepthCv32F or DepthCv64F;

    public static bool TryValidateImageMetadata(
        int width,
        int height,
        int channels,
        int depth,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = "Input image is empty.";
            return false;
        }

        if (!IsSupportedImageChannelCount(channels))
        {
            error = $"Unsupported image channel count: {channels}. Expected 1, 3, or 4 channels.";
            return false;
        }

        if (!IsSupportedImageDepth(depth))
        {
            error = $"Unsupported image bit depth: {depth}. Expected CV_8U, CV_16U, CV_32F, or CV_64F.";
            return false;
        }

        var maxChannels = Math.Max(channels, 2);
        if ((long)width * height * maxChannels > int.MaxValue)
        {
            error = "Input image dimensions exceed maximum supported buffer length.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool AreAllFinite(ReadOnlySpan<float> values)
    {
        foreach (var value in values)
        {
            if (!float.IsFinite(value))
            {
                return false;
            }
        }

        return true;
    }

    public static bool AreAllFinite(ReadOnlySpan<double> values)
    {
        foreach (var value in values)
        {
            if (!double.IsFinite(value))
            {
                return false;
            }
        }

        return true;
    }

    public static int ComputeFftShiftSourceIndex(int dstIndex, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var shift = (length + 1) / 2;
        return ((dstIndex + shift) % length + length) % length;
    }

    public static float[] ShiftQuadrantsBuffer(
        ReadOnlySpan<float> source,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var totalPixels = checked(width * height);
        if (source.Length < totalPixels)
        {
            throw new ArgumentException("Source buffer is smaller than width * height.", nameof(source));
        }

        var shifted = new float[totalPixels];
        var srcXMap = new int[width];
        for (var x = 0; x < width; x++)
        {
            srcXMap[x] = ComputeFftShiftSourceIndex(x, width);
        }

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var srcRowOffset = ComputeFftShiftSourceIndex(y, height) * width;
            var dstRowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                shifted[dstRowOffset + x] = source[srcRowOffset + srcXMap[x]];
            }
        }

        return shifted;
    }

    public static float[] ComputeLogMagnitudeBuffer(
        ReadOnlySpan<float> linearMagnitudes,
        CancellationToken cancellationToken = default)
    {
        if (linearMagnitudes.IsEmpty)
        {
            return Array.Empty<float>();
        }

        var logBuffer = new float[linearMagnitudes.Length];
        for (var i = 0; i < linearMagnitudes.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var magnitude = linearMagnitudes[i];
            if (!float.IsFinite(magnitude))
            {
                throw new ArgumentException($"Linear magnitude buffer contains non-finite value at index {i}.", nameof(linearMagnitudes));
            }

            var clampedMagnitude = magnitude < 0f ? 0.0 : magnitude;
            logBuffer[i] = (float)Math.Log(1.0 + clampedMagnitude);
        }

        return logBuffer;
    }

    public static byte[] NormalizeLogMagnitudeToByteBuffer(
        ReadOnlySpan<float> logMagnitudes,
        CancellationToken cancellationToken = default)
    {
        if (logMagnitudes.IsEmpty)
        {
            return Array.Empty<byte>();
        }

        var minLog = float.PositiveInfinity;
        var maxLog = float.NegativeInfinity;
        for (var i = 0; i < logMagnitudes.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = logMagnitudes[i];
            if (!float.IsFinite(value))
            {
                throw new ArgumentException($"Log-magnitude buffer contains non-finite value at index {i}.", nameof(logMagnitudes));
            }

            if (value < minLog)
            {
                minLog = value;
            }

            if (value > maxLog)
            {
                maxLog = value;
            }
        }

        var normalized = new byte[logMagnitudes.Length];
        if (maxLog <= ZeroSpectrumLogEpsilon)
        {
            return normalized;
        }

        var flatTolerance = FlatSpectrumRelativeEpsilon * Math.Max(1.0, (double)maxLog);
        var dynamicRange = (double)maxLog - minLog;
        if (dynamicRange <= flatTolerance)
        {
            Array.Fill(normalized, ConstantNonZeroSpectrumByte);
            return normalized;
        }

        var scale = 255.0 / dynamicRange;
        for (var i = 0; i < logMagnitudes.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var mapped = ((double)logMagnitudes[i] - minLog) * scale;
            normalized[i] = (byte)Math.Clamp((int)Math.Round(mapped, MidpointRounding.AwayFromZero), 0, 255);
        }

        return normalized;
    }

    public static byte[] CreateShiftedLogMagnitudeByteBuffer(
        ReadOnlySpan<float> linearMagnitudes,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        var logBuffer = ComputeLogMagnitudeBuffer(linearMagnitudes, cancellationToken);
        var shiftedLogBuffer = ShiftQuadrantsBuffer(logBuffer, width, height, cancellationToken);
        return NormalizeLogMagnitudeToByteBuffer(shiftedLogBuffer, cancellationToken);
    }

    public static SignalSpectrumPlotPlan BuildSignalSpectrumPlotPlan(
        IReadOnlyList<double> magnitudes,
        IReadOnlyList<double> phases,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(magnitudes);
        ArgumentNullException.ThrowIfNull(phases);
        if (magnitudes.Count == 0)
        {
            throw new ArgumentException("Magnitudes must not be empty.", nameof(magnitudes));
        }

        if (phases.Count != magnitudes.Count)
        {
            throw new ArgumentException("Phases count must match magnitudes count.", nameof(phases));
        }

        var count = magnitudes.Count;
        var width = Math.Clamp(checked(count * 2), MinSignalVisualizationWidth, MaxSignalVisualizationWidth);
        const int height = SignalVisualizationHeight;
        const int magnitudeCenterY = height / 2 - 20;
        const int phaseCenterY = height - 50;

        var maxMagnitude = 1e-12;
        for (var i = 0; i < count; i++)
        {
            var mag = magnitudes[i];
            if (!double.IsFinite(mag))
            {
                throw new ArgumentException($"Magnitude contains non-finite value at index {i}.", nameof(magnitudes));
            }

            if (!double.IsFinite(phases[i]))
            {
                throw new ArgumentException($"Phase contains non-finite value at index {i}.", nameof(phases));
            }

            if (mag > maxMagnitude)
            {
                maxMagnitude = mag;
            }
        }

        static int MapMagnitudeY(double magnitude, double maxMag)
        {
            var ratio = Math.Clamp(magnitude / maxMag, 0.0, 1.0);
            var y = magnitudeCenterY - (int)Math.Round(100.0 * ratio, MidpointRounding.AwayFromZero);
            return Math.Clamp(y, 0, height - 1);
        }

        static int MapPhaseY(double phase)
        {
            var ratio = Math.Clamp(phase / Math.PI, -1.0, 1.0);
            var y = phaseCenterY - (int)Math.Round(40.0 * ratio, MidpointRounding.AwayFromZero);
            return Math.Clamp(y, 0, height - 1);
        }

        if (count == 1)
        {
            var singleMagY = MapMagnitudeY(magnitudes[0], maxMagnitude);
            var singlePhaseY = MapPhaseY(phases[0]);
            var centerX = width / 2;

            return new SignalSpectrumPlotPlan(
                width,
                height,
                new[] { new PlotSegment2D(0, singleMagY, width - 1, singleMagY) },
                new PlotPoint2D(centerX, singleMagY),
                new[] { new PlotSegment2D(0, singlePhaseY, width - 1, singlePhaseY) },
                new PlotPoint2D(centerX, singlePhaseY));
        }

        var magnitudeSegments = new PlotSegment2D[count - 1];
        var phaseSegments = new PlotSegment2D[count - 1];

        for (var i = 0; i < count - 1; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var x1 = (int)(i * (double)width / count);
            var x2 = (int)((i + 1) * (double)width / count);
            var magY1 = MapMagnitudeY(magnitudes[i], maxMagnitude);
            var magY2 = MapMagnitudeY(magnitudes[i + 1], maxMagnitude);
            magnitudeSegments[i] = new PlotSegment2D(x1, magY1, x2, magY2);

            var phaseY1 = MapPhaseY(phases[i]);
            var phaseY2 = MapPhaseY(phases[i + 1]);
            phaseSegments[i] = new PlotSegment2D(x1, phaseY1, x2, phaseY2);
        }

        return new SignalSpectrumPlotPlan(
            width,
            height,
            magnitudeSegments,
            null,
            phaseSegments,
            null);
    }
}
