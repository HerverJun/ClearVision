// InverseFFT1DCore.cs
// 一维/二维逆傅里叶变换纯托管核心逻辑（零 OpenCV 原生依赖）

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct WaveformPoint2D(int X, int Y);

internal readonly record struct WaveformSegment2D(int X1, int Y1, int X2, int Y2);

internal readonly record struct SignalWaveformPlotPlan(
    int Width,
    int Height,
    int CenterY,
    WaveformSegment2D CenterAxisSegment,
    WaveformSegment2D[] Segments,
    WaveformPoint2D? SingleSamplePoint);

internal static class InverseFFT1DCore
{
    public const int DepthCv32F = 5;
    public const int DepthCv64F = 6;

    public const int MaxSpectrum1DLength = int.MaxValue / 2;
    public const int OpenCvSafeCoordLimit = 16384;

    public const int SignalVisualizationHeight = 300;
    public const int MinSignalVisualizationWidth = 512;
    public const int MaxSignalVisualizationWidth = 4096;

    public const double ZeroSignalEpsilon = 1e-12;
    public const double FlatSignal1DRelativeEpsilon = 1e-9;
    public const double FlatSignal2DRelativeEpsilon = 1e-5;

    public static bool TryResolveOutputSize(
        IReadOnlyDictionary<string, object>? inputs,
        out int? outputSize,
        out string error) =>
        TryResolveOutputSize(null, inputs, out outputSize, out error);

    public static bool TryResolveOutputSize(
        Operator? @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out int? outputSize,
        out string error)
    {
        outputSize = null;
        error = string.Empty;

        if (@operator is not null && !TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryGetInputEntryCaseInsensitive(inputs, "OutputSize", out var hasInput, out var rawInput, out error))
        {
            return false;
        }

        if (hasInput)
        {
            return TryParseStrictPositiveOutputSize(rawInput, out outputSize, out error);
        }

        if (@operator is not null)
        {
            var param = @operator.Parameters.FirstOrDefault(p =>
                p.Name.Equals("OutputSize", StringComparison.OrdinalIgnoreCase));
            if (param is not null)
            {
                return TryParseStrictPositiveOutputSize(param.Value, out outputSize, out error);
            }
        }

        return true;
    }

    public static bool TryGetInputEntryCaseInsensitive(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool found,
        out object? value,
        out string error)
    {
        found = false;
        value = null;
        error = string.Empty;
        if (inputs is null)
        {
            return true;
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
            found = true;
        }

        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (string.IsNullOrWhiteSpace(parameter.Name))
            {
                continue;
            }

            if (!seen.Add(parameter.Name))
            {
                error = $"Duplicate or case-conflicting parameter '{parameter.Name}' is not allowed.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static bool TryParseStrictPositiveOutputSize(
        object? rawValue,
        out int? outputSize,
        out string error)
    {
        if (rawValue is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            outputSize = null;
            error = string.Empty;
            return true;
        }

        outputSize = null;
        if (rawValue is bool or JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False })
        {
            error = "OutputSize must be a positive integer greater than 0, not a boolean.";
            return false;
        }

        if (!TryParseStrictIntegralLong(rawValue, out var parsed, out var overflowed))
        {
            error = overflowed
                ? $"OutputSize must be a positive integer within [1, {int.MaxValue}]."
                : "OutputSize must be a finite integer without a fractional part.";
            return false;
        }

        if (parsed <= 0)
        {
            error = "OutputSize must be a positive integer greater than 0.";
            return false;
        }

        if (parsed > int.MaxValue)
        {
            error = $"OutputSize must not exceed {int.MaxValue}.";
            return false;
        }

        outputSize = (int)parsed;
        error = string.Empty;
        return true;
    }

    public static bool TryResolveSpectrum1D(
        object? spectrumInput,
        int? requestedOutputSize,
        out bool isSpectrum1D,
        out Complex[] effectiveSpectrum,
        out string error,
        CancellationToken cancellationToken = default)
    {
        effectiveSpectrum = Array.Empty<Complex>();
        error = string.Empty;

        if (requestedOutputSize is <= 0)
        {
            isSpectrum1D = spectrumInput is Complex[] or IEnumerable<Complex>;
            error = "OutputSize must be a positive integer greater than 0.";
            return false;
        }

        switch (spectrumInput)
        {
            case Complex[] array:
            {
                isSpectrum1D = true;
                if (array.Length == 0)
                {
                    error = "1D complex spectrum array must not be empty.";
                    return false;
                }

                if (array.Length > MaxSpectrum1DLength)
                {
                    error = "1D complex spectrum length exceeds maximum supported buffer size.";
                    return false;
                }

                var effectiveCount = requestedOutputSize.HasValue
                    ? Math.Min(requestedOutputSize.Value, array.Length)
                    : array.Length;

                var snapshot = new Complex[effectiveCount];
                for (var i = 0; i < array.Length; i++)
                {
                    if ((i & 4095) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    var value = array[i];
                    if (!IsFiniteComplex(value))
                    {
                        error = $"1D complex spectrum contains non-finite value at index {i}.";
                        return false;
                    }

                    if (i < effectiveCount)
                    {
                        snapshot[i] = value;
                    }
                }

                effectiveSpectrum = snapshot;
                return true;
            }

            case IEnumerable<Complex> sequence:
            {
                isSpectrum1D = true;
                var collected = sequence is ICollection<Complex> collection && collection.Count <= MaxSpectrum1DLength
                    ? new List<Complex>(Math.Min(collection.Count, requestedOutputSize ?? collection.Count))
                    : new List<Complex>();

                var index = 0;
                foreach (var value in sequence)
                {
                    if ((index & 4095) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (index >= MaxSpectrum1DLength)
                    {
                        error = "1D complex spectrum length exceeds maximum supported buffer size.";
                        return false;
                    }

                    if (!IsFiniteComplex(value))
                    {
                        error = $"1D complex spectrum contains non-finite value at index {index}.";
                        return false;
                    }

                    if (!requestedOutputSize.HasValue || index < requestedOutputSize.Value)
                    {
                        collected.Add(value);
                    }

                    index++;
                }

                if (index == 0)
                {
                    error = "1D complex spectrum sequence must not be empty.";
                    return false;
                }

                effectiveSpectrum = collected.ToArray();
                return true;
            }

            default:
                isSpectrum1D = false;
                return false;
        }
    }

    public static bool IsFiniteComplex(Complex value) =>
        double.IsFinite(value.Real) && double.IsFinite(value.Imaginary);

    public static double[] PackComplexSpectrumToInterleaved64(
        ReadOnlySpan<Complex> spectrum,
        CancellationToken cancellationToken = default)
    {
        if (spectrum.IsEmpty)
        {
            throw new ArgumentException("1D complex spectrum must not be empty.", nameof(spectrum));
        }

        if (spectrum.Length > MaxSpectrum1DLength)
        {
            throw new ArgumentOutOfRangeException(nameof(spectrum), "1D complex spectrum length exceeds maximum supported buffer size.");
        }

        var interleaved = new double[checked(spectrum.Length * 2)];
        for (var i = 0; i < spectrum.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = spectrum[i];
            if (!IsFiniteComplex(value))
            {
                throw new ArgumentException($"1D complex spectrum contains non-finite value at index {i}.", nameof(spectrum));
            }

            interleaved[i * 2] = value.Real;
            interleaved[i * 2 + 1] = value.Imaginary;
        }

        return interleaved;
    }

    public static bool TryPackComplexSpectrumToInterleaved32(
        ReadOnlySpan<Complex> spectrum,
        out float[] interleaved,
        out string error,
        CancellationToken cancellationToken = default)
    {
        interleaved = Array.Empty<float>();
        if (spectrum.IsEmpty)
        {
            error = "1D complex spectrum must not be empty.";
            return false;
        }

        if (spectrum.Length > MaxSpectrum1DLength)
        {
            error = "1D complex spectrum length exceeds maximum supported buffer size.";
            return false;
        }

        var buffer = new float[checked(spectrum.Length * 2)];
        for (var i = 0; i < spectrum.Length; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = spectrum[i];
            if (!IsFiniteComplex(value))
            {
                error = $"1D complex spectrum contains non-finite value at index {i}.";
                return false;
            }

            var real32 = (float)value.Real;
            var imag32 = (float)value.Imaginary;
            if (!float.IsFinite(real32) || !float.IsFinite(imag32))
            {
                error = $"1D complex spectrum value overflows single-precision float range at index {i}.";
                return false;
            }

            buffer[i * 2] = real32;
            buffer[i * 2 + 1] = imag32;
        }

        interleaved = buffer;
        error = string.Empty;
        return true;
    }

    public static bool TryUnpackReconstructedSignal1D(
        ReadOnlySpan<double> interleavedComplex,
        int sampleCount,
        out double[] signal,
        out double[] real,
        out double[] imaginary,
        out string error,
        CancellationToken cancellationToken = default)
    {
        signal = Array.Empty<double>();
        real = Array.Empty<double>();
        imaginary = Array.Empty<double>();

        if (sampleCount <= 0 || sampleCount > MaxSpectrum1DLength)
        {
            error = "Reconstructed 1D sample count must be positive and within supported bounds.";
            return false;
        }

        var requiredLength = checked(sampleCount * 2);
        if (interleavedComplex.Length < requiredLength)
        {
            error = "Interleaved 1D inverse DFT buffer is smaller than expected sample count.";
            return false;
        }

        var unpackedSignal = new double[sampleCount];
        var unpackedReal = new double[sampleCount];
        var unpackedImaginary = new double[sampleCount];

        for (var i = 0; i < sampleCount; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var re = interleavedComplex[i * 2];
            var im = interleavedComplex[i * 2 + 1];
            if (!double.IsFinite(re) || !double.IsFinite(im))
            {
                error = $"Computed 1D inverse DFT contains non-finite value at index {i}.";
                return false;
            }

            unpackedSignal[i] = re;
            unpackedReal[i] = re;
            unpackedImaginary[i] = im;
        }

        signal = unpackedSignal;
        real = unpackedReal;
        imaginary = unpackedImaginary;
        error = string.Empty;
        return true;
    }

    public static Complex[] ComputeReferenceDft1D(
        ReadOnlySpan<double> signal,
        CancellationToken cancellationToken = default)
    {
        if (signal.IsEmpty)
        {
            throw new ArgumentException("Signal must not be empty.", nameof(signal));
        }

        var n = signal.Length;
        for (var i = 0; i < n; i++)
        {
            if (!double.IsFinite(signal[i]))
            {
                throw new ArgumentException($"Signal contains non-finite value at index {i}.", nameof(signal));
            }
        }

        var spectrum = new Complex[n];
        var twoPiOverN = 2.0 * Math.PI / n;
        for (var k = 0; k < n; k++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sumReal = 0.0;
            var sumImag = 0.0;
            for (var t = 0; t < n; t++)
            {
                var phaseIndex = (double)((long)k * t % n);
                var angle = -twoPiOverN * phaseIndex;
                var (sin, cos) = Math.SinCos(angle);
                var sample = signal[t];
                sumReal += sample * cos;
                sumImag += sample * sin;
            }

            spectrum[k] = new Complex(sumReal, sumImag);
        }

        return spectrum;
    }

    public static double[] ComputeReferenceIdftInterleaved64(
        ReadOnlySpan<Complex> spectrum,
        CancellationToken cancellationToken = default)
    {
        if (spectrum.IsEmpty)
        {
            throw new ArgumentException("Spectrum must not be empty.", nameof(spectrum));
        }

        var n = spectrum.Length;
        for (var i = 0; i < n; i++)
        {
            if (!IsFiniteComplex(spectrum[i]))
            {
                throw new ArgumentException($"Spectrum contains non-finite value at index {i}.", nameof(spectrum));
            }
        }

        var interleaved = new double[checked(n * 2)];
        var twoPiOverN = 2.0 * Math.PI / n;
        var invN = 1.0 / n;

        for (var t = 0; t < n; t++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sumReal = 0.0;
            var sumImag = 0.0;
            for (var k = 0; k < n; k++)
            {
                var phaseIndex = (double)((long)k * t % n);
                var angle = twoPiOverN * phaseIndex;
                var (sin, cos) = Math.SinCos(angle);
                var bin = spectrum[k];
                sumReal += (bin.Real * cos) - (bin.Imaginary * sin);
                sumImag += (bin.Real * sin) + (bin.Imaginary * cos);
            }

            interleaved[t * 2] = sumReal * invN;
            interleaved[t * 2 + 1] = sumImag * invN;
        }

        return interleaved;
    }

    public static bool IsSupportedSpectrumImageDepth(int depth) =>
        depth is DepthCv32F or DepthCv64F;

    public static bool TryValidateSpectrumImageMetadata(
        int width,
        int height,
        int channels,
        int depth,
        out string error)
    {
        if (width <= 0 || height <= 0)
        {
            error = "Spectrum image is empty.";
            return false;
        }

        if (channels != 2)
        {
            error = $"Spectrum image must be a 2-channel complex spectrum, but received {channels} channel(s).";
            return false;
        }

        if (!IsSupportedSpectrumImageDepth(depth))
        {
            error = $"Unsupported spectrum image bit depth: {depth}. Expected CV_32FC2 or CV_64FC2.";
            return false;
        }

        if ((long)width * height * channels > int.MaxValue)
        {
            error = "Spectrum image dimensions exceed maximum supported buffer length.";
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

    public static int ComputeIfftShiftSourceIndex(int dstIndex, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var shift = length / 2;
        return ((dstIndex + shift) % length + length) % length;
    }

    public static float[] InverseShiftQuadrantsInterleavedComplexBuffer(
        ReadOnlySpan<float> shiftedInterleavedComplex,
        int width,
        int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var totalElements = checked(width * height * 2);
        if (shiftedInterleavedComplex.Length < totalElements)
        {
            throw new ArgumentException("Shifted complex buffer is smaller than width * height * 2.", nameof(shiftedInterleavedComplex));
        }

        var unshifted = new float[totalElements];
        var srcXMap = new int[width];
        for (var x = 0; x < width; x++)
        {
            srcXMap[x] = ComputeIfftShiftSourceIndex(x, width);
        }

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var srcRowOffset = ComputeIfftShiftSourceIndex(y, height) * width;
            var dstRowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var srcComplexIdx = (srcRowOffset + srcXMap[x]) * 2;
                var dstComplexIdx = (dstRowOffset + x) * 2;
                unshifted[dstComplexIdx] = shiftedInterleavedComplex[srcComplexIdx];
                unshifted[dstComplexIdx + 1] = shiftedInterleavedComplex[srcComplexIdx + 1];
            }
        }

        return unshifted;
    }

    public static bool TryNormalizeRealImageToByteBuffer(
        ReadOnlySpan<float> realValues,
        int width,
        int height,
        out byte[] normalizedBytes,
        out string error,
        CancellationToken cancellationToken = default)
    {
        normalizedBytes = Array.Empty<byte>();
        if (width <= 0 || height <= 0)
        {
            error = "Reconstructed 2D image dimensions must be positive.";
            return false;
        }

        if ((long)width * height > int.MaxValue)
        {
            error = "Reconstructed 2D image dimensions exceed maximum supported buffer length.";
            return false;
        }

        var totalPixels = width * height;
        if (realValues.Length < totalPixels)
        {
            error = "Reconstructed 2D real buffer is smaller than width * height.";
            return false;
        }

        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        var sum = 0.0;

        for (var i = 0; i < totalPixels; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var value = (double)realValues[i];
            if (!double.IsFinite(value))
            {
                error = $"Reconstructed 2D real signal contains non-finite value at pixel index {i}.";
                return false;
            }

            if (value < min)
            {
                min = value;
            }

            if (value > max)
            {
                max = value;
            }

            sum += value;
        }

        var normalized = new byte[totalPixels];
        var maxAbs = Math.Max(Math.Abs(min), Math.Abs(max));
        if (maxAbs <= ZeroSignalEpsilon)
        {
            normalizedBytes = normalized;
            error = string.Empty;
            return true;
        }

        var dynamicRange = max - min;
        var flatTolerance = Math.Max(ZeroSignalEpsilon, FlatSignal2DRelativeEpsilon * maxAbs);
        if (dynamicRange <= flatTolerance)
        {
            var mean = sum / totalPixels;
            var flatByte = ComputeFlatConstantPreviewByte(mean);
            if (flatByte != 0)
            {
                Array.Fill(normalized, flatByte);
            }

            normalizedBytes = normalized;
            error = string.Empty;
            return true;
        }

        var scale = 255.0 / dynamicRange;
        for (var i = 0; i < totalPixels; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var mapped = ((double)realValues[i] - min) * scale;
            normalized[i] = (byte)Math.Clamp((int)Math.Round(mapped, MidpointRounding.AwayFromZero), 0, 255);
        }

        normalizedBytes = normalized;
        error = string.Empty;
        return true;
    }

    public static byte ComputeFlatConstantPreviewByte(double constantValue)
    {
        if (!double.IsFinite(constantValue) || constantValue <= ZeroSignalEpsilon)
        {
            return 0;
        }

        if (constantValue <= 1.0)
        {
            return (byte)Math.Clamp((int)Math.Round(constantValue * 255.0, MidpointRounding.AwayFromZero), 1, 255);
        }

        return (byte)Math.Clamp((int)Math.Round(constantValue, MidpointRounding.AwayFromZero), 1, 255);
    }

    public static SignalWaveformPlotPlan BuildSignalWaveformPlotPlan(
        IReadOnlyList<double> signal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.Count == 0)
        {
            throw new ArgumentException("Signal must not be empty.", nameof(signal));
        }

        var count = signal.Count;
        var width = Math.Clamp(count, MinSignalVisualizationWidth, MaxSignalVisualizationWidth);
        const int height = SignalVisualizationHeight;
        const int centerY = height / 2;

        var minValue = double.PositiveInfinity;
        var maxValue = double.NegativeInfinity;
        var halfSum = 0.0;

        for (var i = 0; i < count; i++)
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

            if (value < minValue)
            {
                minValue = value;
            }

            if (value > maxValue)
            {
                maxValue = value;
            }

            halfSum += value * 0.5;
        }

        var maxAbs = Math.Max(Math.Abs(minValue), Math.Abs(maxValue));
        var halfMin = minValue * 0.5;
        var halfRange = (maxValue * 0.5) - halfMin;
        var flatHalfTolerance = Math.Max(ZeroSignalEpsilon, FlatSignal1DRelativeEpsilon * maxAbs) * 0.5;
        var isFlat = halfRange <= flatHalfTolerance;
        var halfMean = halfSum / count;

        int flatY = centerY;
        if (isFlat)
        {
            if (halfMean > ZeroSignalEpsilon * 0.5)
            {
                flatY = centerY - 50;
            }
            else if (halfMean < -ZeroSignalEpsilon * 0.5)
            {
                flatY = centerY + 50;
            }
        }

        int MapSampleY(double sampleValue)
        {
            if (isFlat)
            {
                return flatY;
            }

            var ratio = Math.Clamp(((sampleValue * 0.5) - halfMin) / halfRange, 0.0, 1.0);
            var y = centerY - (int)Math.Round((100.0 * ratio) - 50.0, MidpointRounding.AwayFromZero);
            return Math.Clamp(y, 0, height - 1);
        }

        var centerAxis = new WaveformSegment2D(0, centerY, width - 1, centerY);

        if (count == 1)
        {
            var y0 = MapSampleY(signal[0]);
            return new SignalWaveformPlotPlan(
                width,
                height,
                centerY,
                centerAxis,
                [new WaveformSegment2D(0, y0, width - 1, y0)],
                new WaveformPoint2D(width / 2, y0));
        }

        if (count <= width)
        {
            var segments = new WaveformSegment2D[count - 1];
            var prevX = 0;
            var prevY = MapSampleY(signal[0]);
            var maxX = width - 1;
            var lastIdx = count - 1;

            for (var i = 1; i < count; i++)
            {
                if ((i & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var x = Math.Clamp(
                    (int)Math.Round(i * (double)maxX / lastIdx, MidpointRounding.AwayFromZero),
                    0,
                    maxX);
                var y = MapSampleY(signal[i]);
                segments[i - 1] = new WaveformSegment2D(prevX, prevY, x, y);
                prevX = x;
                prevY = y;
            }

            return new SignalWaveformPlotPlan(
                width,
                height,
                centerY,
                centerAxis,
                segments,
                null);
        }

        // High-density signal (count > width): min-max envelope decimation per pixel column
        // preserves spikes while keeping segment count <= 2 * width and coordinates strictly in [0, 4095].
        var decimatedSegments = new List<WaveformSegment2D>(width * 2);
        var hasPreviousColumn = false;
        var previousColumnX = 0;
        var previousExitY = centerY;

        for (var col = 0; col < width; col++)
        {
            if ((col & 511) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var startIndex = (int)((long)col * count / width);
            var endIndex = (int)((long)(col + 1) * count / width);
            if (endIndex <= startIndex)
            {
                endIndex = Math.Min(startIndex + 1, count);
            }

            var firstY = MapSampleY(signal[startIndex]);
            var lastY = firstY;
            var minY = firstY;
            var maxY = firstY;

            for (var idx = startIndex + 1; idx < endIndex; idx++)
            {
                var y = MapSampleY(signal[idx]);
                lastY = y;
                if (y < minY)
                {
                    minY = y;
                }

                if (y > maxY)
                {
                    maxY = y;
                }
            }

            if (hasPreviousColumn)
            {
                decimatedSegments.Add(new WaveformSegment2D(previousColumnX, previousExitY, col, firstY));
            }

            if (minY != maxY)
            {
                decimatedSegments.Add(new WaveformSegment2D(col, minY, col, maxY));
            }

            hasPreviousColumn = true;
            previousColumnX = col;
            previousExitY = lastY;
        }

        return new SignalWaveformPlotPlan(
            width,
            height,
            centerY,
            centerAxis,
            decimatedSegments.ToArray(),
            null);
    }

    private static bool TryParseStrictIntegralLong(object raw, out long value, out bool overflowed)
    {
        overflowed = false;
        switch (raw)
        {
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                if (u64 > long.MaxValue)
                {
                    overflowed = true;
                    value = default;
                    return false;
                }

                value = (long)u64;
                return true;

            case double d:
                return TryConvertExactIntegralDouble(d, out value, out overflowed);

            case float f:
                return TryConvertExactIntegralDouble(f, out value, out overflowed);

            case decimal dec:
                if (dec != decimal.Truncate(dec))
                {
                    value = default;
                    return false;
                }

                if (dec > long.MaxValue || dec < long.MinValue)
                {
                    overflowed = true;
                    value = default;
                    return false;
                }

                value = (long)dec;
                return true;

            case string text:
                return TryParseStrictIntegralString(text, out value, out overflowed);

            case JsonElement { ValueKind: JsonValueKind.Number } jsonNum:
                if (jsonNum.TryGetInt64(out value))
                {
                    return true;
                }

                if (TryParseStrictIntegralString(jsonNum.GetRawText(), out value, out overflowed))
                {
                    return true;
                }

                if (overflowed)
                {
                    return false;
                }

                return jsonNum.TryGetDouble(out var jsonDouble) &&
                       TryConvertExactIntegralDouble(jsonDouble, out value, out overflowed);

            case JsonElement { ValueKind: JsonValueKind.String } jsonStr when jsonStr.GetString() is { } str:
                return TryParseStrictIntegralString(str, out value, out overflowed);

            default:
                value = default;
                return false;
        }
    }

    private static bool TryConvertExactIntegralDouble(double d, out long value, out bool overflowed)
    {
        overflowed = false;
        value = default;
        if (!double.IsFinite(d) || Math.Abs(d - Math.Truncate(d)) != 0.0)
        {
            return false;
        }

        // double cannot represent long.MaxValue (2^63 - 1) exactly; >= 2^63 overflows signed 64-bit integer.
        const double TwoPow63 = 9223372036854775808.0;
        if (d >= TwoPow63 || d < long.MinValue)
        {
            overflowed = true;
            return false;
        }

        value = (long)d;
        return true;
    }

    private static bool TryParseStrictIntegralString(string rawText, out long value, out bool overflowed)
    {
        overflowed = false;
        var trimmed = rawText.Trim();
        if (trimmed.Length == 0)
        {
            value = default;
            return false;
        }

        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (BigInteger.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            overflowed = true;
            value = default;
            return false;
        }

        value = default;
        return false;
    }
}
