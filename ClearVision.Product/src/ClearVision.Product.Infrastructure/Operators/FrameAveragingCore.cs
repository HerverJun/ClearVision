// FrameAveragingCore.cs
// 帧平均算子纯托管参数严格解析、滑动窗口状态机、防溢出无漂移时域均值/符号感知中值融合与 28 变体精确图像契约核心（零 OpenCV 原生依赖）

using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum FrameAveragingMode
{
    Mean = 0,
    Median = 1
}

internal enum FrameAveragingSampleDepth
{
    Cv8U = 0,
    Cv16U = 1,
    Cv32F = 2,
    Cv64F = 3
}

internal readonly record struct FrameAveragingParameters(
    int FrameCount,
    FrameAveragingMode Mode,
    string CanonicalMode);

internal sealed class FrameAveragingWindowStore : IDisposable
{
    public static readonly TimeSpan DefaultStateTtl = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan DefaultCleanupInterval = TimeSpan.FromMinutes(5);

    private readonly TimeSpan _stateTtl;
    private readonly TimeSpan _cleanupInterval;
    private readonly ConcurrentDictionary<ExecutionStateKey, FrameAveragingWindowState> _states = new();
    private readonly object _cleanupSync = new();
    private DateTime _lastCleanupUtc = DateTime.MinValue;

    public FrameAveragingWindowStore(TimeSpan? stateTtl = null, TimeSpan? cleanupInterval = null)
    {
        var resolvedTtl = stateTtl ?? DefaultStateTtl;
        var resolvedInterval = cleanupInterval ?? DefaultCleanupInterval;
        if (resolvedTtl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stateTtl), "State TTL must be positive.");
        }

        if (resolvedInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cleanupInterval), "Cleanup interval cannot be negative.");
        }

        _stateTtl = resolvedTtl;
        _cleanupInterval = resolvedInterval;
    }

    public int ActiveStateCount => _states.Count;

    public bool TryProcessFrameByte(
        ExecutionStateKey stateKey,
        ReadOnlySpan<byte> frame,
        int width,
        int height,
        int channels,
        FrameAveragingParameters parameters,
        DateTime nowUtc,
        out byte[] fused,
        out int bufferedFrameCount,
        out string error)
    {
        fused = [];
        bufferedFrameCount = 0;

        if (!FrameAveragingCore.TryValidateBufferRequest(
                frame.Length,
                width,
                height,
                channels,
                FrameAveragingCore.DepthCv8U,
                hasNonFiniteFloatValues: false,
                parameters,
                out error))
        {
            return false;
        }

        var clonedFrame = frame.ToArray();
        var snapshot = EnqueueAndSnapshot(
            stateKey,
            clonedFrame,
            width,
            height,
            channels,
            FrameAveragingSampleDepth.Cv8U,
            parameters.FrameCount,
            nowUtc,
            static (state, item) => state.EnqueueByte(item));

        bufferedFrameCount = snapshot.Length;
        fused = parameters.Mode == FrameAveragingMode.Median
            ? FrameAveragingCore.ComputeMedianByte(snapshot)
            : FrameAveragingCore.ComputeMeanByte(snapshot);

        TryCleanupStaleStates(nowUtc);
        error = string.Empty;
        return true;
    }

    public bool TryProcessFrameUInt16(
        ExecutionStateKey stateKey,
        ReadOnlySpan<ushort> frame,
        int width,
        int height,
        int channels,
        FrameAveragingParameters parameters,
        DateTime nowUtc,
        out ushort[] fused,
        out int bufferedFrameCount,
        out string error)
    {
        fused = [];
        bufferedFrameCount = 0;

        if (!FrameAveragingCore.TryValidateBufferRequest(
                frame.Length,
                width,
                height,
                channels,
                FrameAveragingCore.DepthCv16U,
                hasNonFiniteFloatValues: false,
                parameters,
                out error))
        {
            return false;
        }

        var clonedFrame = frame.ToArray();
        var snapshot = EnqueueAndSnapshot(
            stateKey,
            clonedFrame,
            width,
            height,
            channels,
            FrameAveragingSampleDepth.Cv16U,
            parameters.FrameCount,
            nowUtc,
            static (state, item) => state.EnqueueUInt16(item));

        bufferedFrameCount = snapshot.Length;
        fused = parameters.Mode == FrameAveragingMode.Median
            ? FrameAveragingCore.ComputeMedianUInt16(snapshot)
            : FrameAveragingCore.ComputeMeanUInt16(snapshot);

        TryCleanupStaleStates(nowUtc);
        error = string.Empty;
        return true;
    }

    public bool TryProcessFrameFloat32(
        ExecutionStateKey stateKey,
        ReadOnlySpan<float> frame,
        int width,
        int height,
        int channels,
        FrameAveragingParameters parameters,
        DateTime nowUtc,
        out float[] fused,
        out int bufferedFrameCount,
        out string error)
    {
        fused = [];
        bufferedFrameCount = 0;

        var hasNonFinite = FrameAveragingCore.ContainsNonFinite(frame);
        if (!FrameAveragingCore.TryValidateBufferRequest(
                frame.Length,
                width,
                height,
                channels,
                FrameAveragingCore.DepthCv32F,
                hasNonFiniteFloatValues: hasNonFinite,
                parameters,
                out error))
        {
            return false;
        }

        var clonedFrame = frame.ToArray();
        var snapshot = EnqueueAndSnapshot(
            stateKey,
            clonedFrame,
            width,
            height,
            channels,
            FrameAveragingSampleDepth.Cv32F,
            parameters.FrameCount,
            nowUtc,
            static (state, item) => state.EnqueueFloat32(item));

        var candidate = parameters.Mode == FrameAveragingMode.Median
            ? FrameAveragingCore.ComputeMedianFloat32(snapshot)
            : FrameAveragingCore.ComputeMeanFloat32(snapshot);

        if (FrameAveragingCore.ContainsNonFinite(candidate))
        {
            error = $"{FrameAveragingCore.FailureCodeNonFiniteOutput}: Temporal fusion produced non-finite CV_32F output values.";
            return false;
        }

        bufferedFrameCount = snapshot.Length;
        fused = candidate;
        TryCleanupStaleStates(nowUtc);
        error = string.Empty;
        return true;
    }

    public bool TryProcessFrameFloat64(
        ExecutionStateKey stateKey,
        ReadOnlySpan<double> frame,
        int width,
        int height,
        int channels,
        FrameAveragingParameters parameters,
        DateTime nowUtc,
        out double[] fused,
        out int bufferedFrameCount,
        out string error)
    {
        fused = [];
        bufferedFrameCount = 0;

        var hasNonFinite = FrameAveragingCore.ContainsNonFinite(frame);
        if (!FrameAveragingCore.TryValidateBufferRequest(
                frame.Length,
                width,
                height,
                channels,
                FrameAveragingCore.DepthCv64F,
                hasNonFiniteFloatValues: hasNonFinite,
                parameters,
                out error))
        {
            return false;
        }

        var clonedFrame = frame.ToArray();
        var snapshot = EnqueueAndSnapshot(
            stateKey,
            clonedFrame,
            width,
            height,
            channels,
            FrameAveragingSampleDepth.Cv64F,
            parameters.FrameCount,
            nowUtc,
            static (state, item) => state.EnqueueFloat64(item));

        var candidate = parameters.Mode == FrameAveragingMode.Median
            ? FrameAveragingCore.ComputeMedianFloat64(snapshot)
            : FrameAveragingCore.ComputeMeanFloat64(snapshot);

        if (FrameAveragingCore.ContainsNonFinite(candidate))
        {
            error = $"{FrameAveragingCore.FailureCodeNonFiniteOutput}: Temporal fusion produced non-finite CV_64F output values.";
            return false;
        }

        bufferedFrameCount = snapshot.Length;
        fused = candidate;
        TryCleanupStaleStates(nowUtc);
        error = string.Empty;
        return true;
    }

    public void TryCleanupStaleStates(DateTime nowUtc, bool force = false)
    {
        if (!force && _lastCleanupUtc != DateTime.MinValue && (nowUtc - _lastCleanupUtc) < _cleanupInterval)
        {
            return;
        }

        lock (_cleanupSync)
        {
            if (!force && _lastCleanupUtc != DateTime.MinValue && (nowUtc - _lastCleanupUtc) < _cleanupInterval)
            {
                return;
            }

            var staleBefore = nowUtc - _stateTtl;
            foreach (var entry in _states)
            {
                var state = entry.Value;
                lock (state.SyncRoot)
                {
                    if (state.IsRemoved || state.LastTouchedUtc >= staleBefore)
                    {
                        continue;
                    }

                    state.IsRemoved = true;
                    state.Clear();
                    _states.TryRemove(KeyValuePair.Create(entry.Key, state));
                }
            }

            _lastCleanupUtc = nowUtc;
        }
    }

    public void ClearAll()
    {
        lock (_cleanupSync)
        {
            foreach (var entry in _states)
            {
                var state = entry.Value;
                lock (state.SyncRoot)
                {
                    state.IsRemoved = true;
                    state.Clear();
                }
            }

            _states.Clear();
        }
    }

    public void Dispose() => ClearAll();

    private T[][] EnqueueAndSnapshot<T>(
        ExecutionStateKey stateKey,
        T[] clonedFrame,
        int width,
        int height,
        int channels,
        FrameAveragingSampleDepth depth,
        int maxFrameCount,
        DateTime nowUtc,
        Func<FrameAveragingWindowState, (T[] Frame, int MaxFrameCount), T[][]> enqueueAction)
    {
        while (true)
        {
            var state = _states.GetOrAdd(stateKey, static _ => new FrameAveragingWindowState());
            lock (state.SyncRoot)
            {
                if (state.IsRemoved)
                {
                    continue;
                }

                state.EnsureCompatibleLayoutOrReset(width, height, channels, depth);
                var snapshot = enqueueAction(state, (clonedFrame, maxFrameCount));
                state.LastTouchedUtc = nowUtc;
                return snapshot;
            }
        }
    }

    private sealed class FrameAveragingWindowState
    {
        public object SyncRoot { get; } = new();
        public bool IsRemoved { get; set; }
        public DateTime LastTouchedUtc { get; set; } = DateTime.UtcNow;

        private int _width;
        private int _height;
        private int _channels;
        private FrameAveragingSampleDepth _depth;
        private bool _hasLayout;

        private readonly Queue<byte[]> _byteFrames = new();
        private readonly Queue<ushort[]> _uint16Frames = new();
        private readonly Queue<float[]> _float32Frames = new();
        private readonly Queue<double[]> _float64Frames = new();

        public void EnsureCompatibleLayoutOrReset(
            int width,
            int height,
            int channels,
            FrameAveragingSampleDepth depth)
        {
            if (_hasLayout &&
                (_width != width || _height != height || _channels != channels || _depth != depth))
            {
                Clear();
            }

            _width = width;
            _height = height;
            _channels = channels;
            _depth = depth;
            _hasLayout = true;
        }

        public byte[][] EnqueueByte((byte[] Frame, int MaxFrameCount) payload)
        {
            _byteFrames.Enqueue(payload.Frame);
            while (_byteFrames.Count > payload.MaxFrameCount)
            {
                _byteFrames.Dequeue();
            }

            return _byteFrames.ToArray();
        }

        public ushort[][] EnqueueUInt16((ushort[] Frame, int MaxFrameCount) payload)
        {
            _uint16Frames.Enqueue(payload.Frame);
            while (_uint16Frames.Count > payload.MaxFrameCount)
            {
                _uint16Frames.Dequeue();
            }

            return _uint16Frames.ToArray();
        }

        public float[][] EnqueueFloat32((float[] Frame, int MaxFrameCount) payload)
        {
            _float32Frames.Enqueue(payload.Frame);
            while (_float32Frames.Count > payload.MaxFrameCount)
            {
                _float32Frames.Dequeue();
            }

            return _float32Frames.ToArray();
        }

        public double[][] EnqueueFloat64((double[] Frame, int MaxFrameCount) payload)
        {
            _float64Frames.Enqueue(payload.Frame);
            while (_float64Frames.Count > payload.MaxFrameCount)
            {
                _float64Frames.Dequeue();
            }

            return _float64Frames.ToArray();
        }

        public void Clear()
        {
            _byteFrames.Clear();
            _uint16Frames.Clear();
            _float32Frames.Clear();
            _float64Frames.Clear();
            _hasLayout = false;
        }
    }
}

internal static class FrameAveragingCore
{
    public const int DefaultFrameCount = 8;
    public const int MinFrameCount = 1;
    public const int MaxFrameCount = 64;

    public const string DefaultMode = "Mean";
    public const string ModeMean = "Mean";
    public const string ModeMedian = "Median";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";
    public const string DepthCv64F = "CV_64F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";
    public const string FailureCodeNonFiniteOutput = "IMAGE_NONFINITE_OUTPUT";

    public const string FrameCountRuleReasonCode = "FRAME_AVERAGING_FRAME_COUNT";
    public const string ModeRuleReasonCode = "FRAME_AVERAGING_MODE";
    public const string OutputRuleReasonCode = "FRAME_AVERAGING_OUTPUT";

    private const int ParallelElementThreshold = 16384;
    private const int ParallelChunkSize = 8192;

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out FrameAveragingParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryReadStrictIntParam(@operator, "FrameCount", DefaultFrameCount, out var frameCount, out var lookupError))
        {
            error = string.IsNullOrEmpty(lookupError)
                ? $"FrameCount must be an exact integer in [{MinFrameCount}, {MaxFrameCount}]."
                : lookupError;
            return false;
        }

        if (frameCount < MinFrameCount || frameCount > MaxFrameCount)
        {
            error = $"FrameCount must be in [{MinFrameCount}, {MaxFrameCount}], but received {frameCount}.";
            return false;
        }

        if (!TryReadStrictStringParam(@operator, "Mode", DefaultMode, out var rawMode, out lookupError))
        {
            error = string.IsNullOrEmpty(lookupError)
                ? "Mode must be Mean or Median."
                : lookupError;
            return false;
        }

        if (!TryParseMode(rawMode, out var mode, out var canonicalMode))
        {
            error = $"Mode must be Mean or Median, but received '{rawMode}'.";
            return false;
        }

        parameters = new FrameAveragingParameters(frameCount, mode, canonicalMode);
        error = string.Empty;
        return true;
    }

    public static bool TryParseMode(
        string? rawMode,
        out FrameAveragingMode mode,
        out string canonicalMode)
    {
        mode = FrameAveragingMode.Mean;
        canonicalMode = string.Empty;

        if (!TryExtractEnumToken(rawMode, out var token))
        {
            return false;
        }

        if (token.Equals(ModeMean, StringComparison.OrdinalIgnoreCase))
        {
            mode = FrameAveragingMode.Mean;
            canonicalMode = ModeMean;
            return true;
        }

        if (token.Equals(ModeMedian, StringComparison.OrdinalIgnoreCase))
        {
            mode = FrameAveragingMode.Median;
            canonicalMode = ModeMedian;
            return true;
        }

        return false;
    }

    public static bool TryGetInputEntryCaseInsensitive(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out string matchedKey,
        out bool hasNonNullValue,
        out object? value,
        out string error)
    {
        matchedKey = string.Empty;
        hasNonNullValue = false;
        value = null;
        error = string.Empty;

        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
        foreach (var kvp in inputs)
        {
            if (!kvp.Key.Equals(portName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matchCount++;
            if (matchCount > 1)
            {
                error = $"Ambiguous duplicate input keys matching '{portName}'.";
                return false;
            }

            matchedKey = kvp.Key;
            value = kvp.Value;
        }

        if (matchCount == 0 || IsNullPayload(value))
        {
            value = null;
            return true;
        }

        hasNonNullValue = true;
        return true;
    }

    public static bool TryValidateImageLayout(
        string? depthName,
        int channels,
        bool hasNonFiniteFloatValues,
        out string failureCode,
        out string error)
    {
        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: FrameAveraging supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F or DepthCv64F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: FrameAveraging supports CV_8U, CV_16U, finite CV_32F, and finite CV_64F inputs, but received '{depthName ?? "Unknown"}'.";
            return false;
        }

        if ((depthName == DepthCv32F || depthName == DepthCv64F) && hasNonFiniteFloatValues)
        {
            failureCode = FailureCodeNonFiniteInput;
            error = $"{FailureCodeNonFiniteInput}: Input {depthName} image contains non-finite values (NaN or Infinity).";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    internal static bool TryValidateBufferRequest(
        int bufferLength,
        int width,
        int height,
        int channels,
        string depthName,
        bool hasNonFiniteFloatValues,
        FrameAveragingParameters parameters,
        out string error)
    {
        if (parameters.FrameCount < MinFrameCount || parameters.FrameCount > MaxFrameCount)
        {
            error = $"FrameCount must be in [{MinFrameCount}, {MaxFrameCount}], but received {parameters.FrameCount}.";
            return false;
        }

        if (parameters.Mode is not (FrameAveragingMode.Mean or FrameAveragingMode.Median))
        {
            error = "Mode must be Mean or Median.";
            return false;
        }

        if (width <= 0 || height <= 0)
        {
            error = "Image width and height must be positive.";
            return false;
        }

        if (!TryValidateImageLayout(depthName, channels, hasNonFiniteFloatValues, out _, out error))
        {
            return false;
        }

        var expectedLength = (long)width * height * channels;
        if (expectedLength <= 0 || expectedLength > int.MaxValue || bufferLength != (int)expectedLength)
        {
            error = $"Image buffer length ({bufferLength}) does not match width * height * channels ({width} * {height} * {channels}).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    public static bool ContainsNonFinite(ReadOnlySpan<float> values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (!float.IsFinite(values[i]))
            {
                return true;
            }
        }

        return false;
    }

    public static bool ContainsNonFinite(ReadOnlySpan<double> values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 符号感知防异号/同号上溢精确中点公式：
    /// 异号分支走 (lower + upper) * 0.5（避免 [-1e308, 1e308] 中 upper - lower 上溢为 +Infinity）；
    /// 同号分支走 lower + (upper - lower) * 0.5（避免 [1e308, 1.6e308] 中 lower + upper 上溢为 +Infinity）。
    /// </summary>
    public static double ComputeSafeMidpoint(double lower, double upper)
    {
        if (!double.IsFinite(lower) || !double.IsFinite(upper))
        {
            throw new ArgumentOutOfRangeException(
                !double.IsFinite(lower) ? nameof(lower) : nameof(upper),
                "Midpoint operands must be finite.");
        }

        if (lower > upper)
        {
            (lower, upper) = (upper, lower);
        }

        var midpoint = ((lower < 0.0) != (upper < 0.0))
            ? (lower + upper) * 0.5
            : lower + ((upper - lower) * 0.5);
        return midpoint == 0.0 ? 0.0 : midpoint;
    }

    /// <summary>
    /// 从当前窗口快照无漂移计算双精度均值：
    /// 当任一样本绝对值超过安全直加阈值时，采用无尾数舍入损失的二进制指数预缩放求和后再还原，
    /// 确保 [1.5e308, 1.5e308] 等接近 double.MaxValue 的序列均值精确为 1.5e308 且绝不上溢。
    /// </summary>
    public static double ComputeOverflowSafeMean(ReadOnlySpan<double> samples)
    {
        var count = samples.Length;
        if (count == 0)
        {
            throw new ArgumentException("At least one sample is required.", nameof(samples));
        }

        if (count == 1)
        {
            var single = samples[0];
            if (!double.IsFinite(single))
            {
                throw new ArgumentOutOfRangeException(nameof(samples), "Sample must be finite.");
            }

            return single == 0.0 ? 0.0 : single;
        }

        var scaleShift = BitOperations.Log2((uint)count) + 2;
        var safeDirectThreshold = Math.ScaleB(double.MaxValue, -scaleShift);
        var needsScaling = false;

        for (var i = 0; i < count; i++)
        {
            var v = samples[i];
            if (!double.IsFinite(v))
            {
                throw new ArgumentOutOfRangeException(nameof(samples), "All samples must be finite.");
            }

            if (Math.Abs(v) > safeDirectThreshold)
            {
                needsScaling = true;
            }
        }

        double mean;
        if (!needsScaling)
        {
            var sum = 0.0;
            for (var i = 0; i < count; i++)
            {
                sum += samples[i];
            }

            mean = sum / count;
        }
        else
        {
            var scaledSum = 0.0;
            for (var i = 0; i < count; i++)
            {
                scaledSum += Math.ScaleB(samples[i], -scaleShift);
            }

            var scaledMean = Math.Clamp(scaledSum / count, -safeDirectThreshold, safeDirectThreshold);
            mean = Math.ScaleB(scaledMean, scaleShift);
        }

        return mean == 0.0 ? 0.0 : mean;
    }

    public static byte[] ComputeMeanByte(IReadOnlyList<byte[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        if (frameCount == 1)
        {
            return (byte[])frames[0].Clone();
        }

        var result = new byte[length];
        var invCount = 1.0 / frameCount;
        ExecuteElementRange(length, (start, end) =>
        {
            for (var idx = start; idx < end; idx++)
            {
                long sum = 0;
                for (var f = 0; f < frameCount; f++)
                {
                    sum += frames[f][idx];
                }

                var rounded = (int)Math.Round(sum * invCount, MidpointRounding.ToEven);
                result[idx] = (byte)Math.Clamp(rounded, 0, byte.MaxValue);
            }
        });

        return result;
    }

    public static ushort[] ComputeMeanUInt16(IReadOnlyList<ushort[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        if (frameCount == 1)
        {
            return (ushort[])frames[0].Clone();
        }

        var result = new ushort[length];
        var invCount = 1.0 / frameCount;
        ExecuteElementRange(length, (start, end) =>
        {
            for (var idx = start; idx < end; idx++)
            {
                long sum = 0;
                for (var f = 0; f < frameCount; f++)
                {
                    sum += frames[f][idx];
                }

                var rounded = (int)Math.Round(sum * invCount, MidpointRounding.ToEven);
                result[idx] = (ushort)Math.Clamp(rounded, 0, ushort.MaxValue);
            }
        });

        return result;
    }

    public static float[] ComputeMeanFloat32(IReadOnlyList<float[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        for (var f = 0; f < frameCount; f++)
        {
            if (ContainsNonFinite(frames[f]))
            {
                throw new ArgumentOutOfRangeException(nameof(frames), "Input float32 frame contains NaN or Infinity.");
            }
        }

        if (frameCount == 1)
        {
            return (float[])frames[0].Clone();
        }

        var result = new float[length];
        ExecuteElementRange(length, (start, end) =>
        {
            for (var idx = start; idx < end; idx++)
            {
                var sum = 0.0;
                for (var f = 0; f < frameCount; f++)
                {
                    sum += frames[f][idx];
                }

                var mean = Math.Clamp(sum / frameCount, -float.MaxValue, float.MaxValue);
                var asFloat = (float)mean;
                result[idx] = asFloat == 0.0f ? 0.0f : asFloat;
            }
        });

        return result;
    }

    public static double[] ComputeMeanFloat64(IReadOnlyList<double[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        for (var f = 0; f < frameCount; f++)
        {
            if (ContainsNonFinite(frames[f]))
            {
                throw new ArgumentOutOfRangeException(nameof(frames), "Input float64 frame contains NaN or Infinity.");
            }
        }

        if (frameCount == 1)
        {
            return (double[])frames[0].Clone();
        }

        var result = new double[length];
        ExecuteElementRange(length, (start, end) =>
        {
            var samples = new double[frameCount];
            for (var idx = start; idx < end; idx++)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    samples[f] = frames[f][idx];
                }

                result[idx] = ComputeOverflowSafeMean(samples);
            }
        });

        return result;
    }

    /// <summary>
    /// 离散无符号 8 位整数时域中值：保持离散阶统计量上中位数 samples[count / 2]。
    /// </summary>
    public static byte[] ComputeMedianByte(IReadOnlyList<byte[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        if (frameCount == 1)
        {
            return (byte[])frames[0].Clone();
        }

        var result = new byte[length];
        var medianIndex = frameCount / 2;
        ExecuteElementRange(length, (start, end) =>
        {
            var samples = new byte[frameCount];
            for (var idx = start; idx < end; idx++)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    samples[f] = frames[f][idx];
                }

                result[idx] = SelectKthInPlace(samples, medianIndex);
            }
        });

        return result;
    }

    /// <summary>
    /// 离散无符号 16 位整数时域中值：保持离散阶统计量上中位数 samples[count / 2]。
    /// </summary>
    public static ushort[] ComputeMedianUInt16(IReadOnlyList<ushort[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        if (frameCount == 1)
        {
            return (ushort[])frames[0].Clone();
        }

        var result = new ushort[length];
        var medianIndex = frameCount / 2;
        ExecuteElementRange(length, (start, end) =>
        {
            var samples = new ushort[frameCount];
            for (var idx = start; idx < end; idx++)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    samples[f] = frames[f][idx];
                }

                result[idx] = SelectKthInPlace(samples, medianIndex);
            }
        });

        return result;
    }

    /// <summary>
    /// 连续单精度浮点时域中值：奇数帧取中间统计量，偶数帧取中间两项符号感知安全中点。
    /// </summary>
    public static float[] ComputeMedianFloat32(IReadOnlyList<float[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        for (var f = 0; f < frameCount; f++)
        {
            if (ContainsNonFinite(frames[f]))
            {
                throw new ArgumentOutOfRangeException(nameof(frames), "Input float32 frame contains NaN or Infinity.");
            }
        }

        if (frameCount == 1)
        {
            return (float[])frames[0].Clone();
        }

        var result = new float[length];
        var upperIndex = frameCount / 2;
        var isEven = (frameCount & 1) == 0;
        ExecuteElementRange(length, (start, end) =>
        {
            var samples = new float[frameCount];
            for (var idx = start; idx < end; idx++)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    samples[f] = frames[f][idx];
                }

                var upper = SelectKthInPlace(samples, upperIndex);
                if (!isEven)
                {
                    result[idx] = upper == 0.0f ? 0.0f : upper;
                }
                else
                {
                    var lower = MaxPrefix(samples, upperIndex);
                    var mid = Math.Clamp(ComputeSafeMidpoint(lower, upper), -float.MaxValue, float.MaxValue);
                    var asFloat = (float)mid;
                    result[idx] = asFloat == 0.0f ? 0.0f : asFloat;
                }
            }
        });

        return result;
    }

    /// <summary>
    /// 连续双精度浮点时域中值：奇数帧取中间统计量，偶数帧取中间两项符号感知防溢出中点。
    /// </summary>
    public static double[] ComputeMedianFloat64(IReadOnlyList<double[]> frames)
    {
        var length = ValidateUniformFramesOrThrow(frames);
        var frameCount = frames.Count;
        for (var f = 0; f < frameCount; f++)
        {
            if (ContainsNonFinite(frames[f]))
            {
                throw new ArgumentOutOfRangeException(nameof(frames), "Input float64 frame contains NaN or Infinity.");
            }
        }

        if (frameCount == 1)
        {
            return (double[])frames[0].Clone();
        }

        var result = new double[length];
        var upperIndex = frameCount / 2;
        var isEven = (frameCount & 1) == 0;
        ExecuteElementRange(length, (start, end) =>
        {
            var samples = new double[frameCount];
            for (var idx = start; idx < end; idx++)
            {
                for (var f = 0; f < frameCount; f++)
                {
                    samples[f] = frames[f][idx];
                }

                var upper = SelectKthInPlace(samples, upperIndex);
                if (!isEven)
                {
                    result[idx] = upper == 0.0 ? 0.0 : upper;
                }
                else
                {
                    var lower = MaxPrefix(samples, upperIndex);
                    result[idx] = ComputeSafeMidpoint(lower, upper);
                }
            }
        });

        return result;
    }

    public static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string lookupError)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        value = 0;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return false;
            }

            value = defaultValue;
            return true;
        }

        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        return TryConvertStrictInt(raw, out value);
    }

    public static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string lookupError)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        value = string.Empty;
        if (!TryGetExplicitParameterValue(@operator, paramName, out var raw, out lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                return false;
            }

            value = defaultValue;
            return true;
        }

        if (IsNullPayload(raw))
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s)
        {
            value = s.Trim();
            return !string.IsNullOrEmpty(value);
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            value = je.GetString()?.Trim() ?? string.Empty;
            return !string.IsNullOrEmpty(value);
        }

        return false;
    }

    public static bool TryConvertStrictInt(object? raw, out int value)
    {
        value = 0;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw)
        {
            case bool:
                return false;
            case int i:
                value = i;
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
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case uint u32 when u32 <= int.MaxValue:
                value = (int)u32;
                return true;
            case ulong u64 when u64 <= int.MaxValue:
                value = (int)u64;
                return true;
            case float f:
                return TryConvertExactIntegralDouble(f, out value);
            case double d:
                return TryConvertExactIntegralDouble(d, out value);
            case decimal dec when decimal.Truncate(dec) == dec && dec >= int.MinValue && dec <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s):
                return TryParseStrictIntegralString(s, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
            {
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDecimal(out var jdec) &&
                    decimal.Truncate(jdec) == jdec &&
                    jdec >= int.MinValue &&
                    jdec <= int.MaxValue)
                {
                    value = (int)jdec;
                    return true;
                }

                return false;
            }
            case JsonElement { ValueKind: JsonValueKind.String } je when je.GetString() is { } js:
                return TryParseStrictIntegralString(js, out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictIntegralString(string raw, out int value)
    {
        value = 0;
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        // 严禁 NumberStyles.AllowThousands，拒绝 "1,000" 等千分位伪整数
        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        const NumberStyles exactIntegralDecimalStyles =
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (decimal.TryParse(trimmed, exactIntegralDecimalStyles, CultureInfo.InvariantCulture, out var dec) &&
            decimal.Truncate(dec) == dec &&
            dec >= int.MinValue &&
            dec <= int.MaxValue)
        {
            value = (int)dec;
            return true;
        }

        return false;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int value)
    {
        value = 0;
        if (!double.IsFinite(candidate) ||
            Math.Truncate(candidate) != candidate ||
            candidate < int.MinValue ||
            candidate > int.MaxValue)
        {
            return false;
        }

        value = (int)candidate;
        return true;
    }

    private static bool TryExtractEnumToken(string? raw, out string token)
    {
        token = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|');
        if (pipeIdx >= 0)
        {
            if (pipeIdx == 0)
            {
                return false;
            }

            var tail = trimmed[(pipeIdx + 1)..].Trim();
            if (string.IsNullOrEmpty(tail) || tail.Contains('|'))
            {
                return false;
            }

            token = trimmed[..pipeIdx].Trim();
            return !string.IsNullOrEmpty(token);
        }

        token = trimmed;
        return true;
    }

    private static bool TryGetExplicitParameterValue(
        Operator @operator,
        string name,
        out object? value,
        out string lookupError)
    {
        value = null;
        lookupError = string.Empty;
        Parameter? matched = null;

        foreach (var parameter in @operator.Parameters)
        {
            if (parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (matched is not null)
                {
                    lookupError = $"Operator contains duplicate parameter '{name}'.";
                    return false;
                }

                matched = parameter;
            }
        }

        if (matched is null)
        {
            return false;
        }

        value = matched.Value;
        return true;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static int ValidateUniformFramesOrThrow<T>(IReadOnlyList<T[]> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            throw new ArgumentException("At least one frame is required for temporal fusion.", nameof(frames));
        }

        if (frames[0] is null || frames[0].Length == 0)
        {
            throw new ArgumentException("Frame buffer cannot be null or empty.", nameof(frames));
        }

        var length = frames[0].Length;
        for (var i = 1; i < frames.Count; i++)
        {
            if (frames[i] is null || frames[i].Length != length)
            {
                throw new ArgumentException("All frames in the sliding window must have the same length.", nameof(frames));
            }
        }

        return length;
    }

    internal static readonly AsyncLocal<CancellationToken> ActiveCancellationToken = new();

    private static void ExecuteElementRange(int totalLength, Action<int, int> body)
    {
        var cancellationToken = ActiveCancellationToken.Value;
        cancellationToken.ThrowIfCancellationRequested();
        if (totalLength < ParallelElementThreshold)
        {
            body(0, totalLength);
            return;
        }

        var chunkCount = (totalLength + ParallelChunkSize - 1) / ParallelChunkSize;
        Parallel.For(0, chunkCount, new ParallelOptions { CancellationToken = cancellationToken }, chunkIndex =>
        {
            var start = chunkIndex * ParallelChunkSize;
            var end = Math.Min(totalLength, start + ParallelChunkSize);
            body(start, end);
        });
    }

    /// <summary>
    /// 三路划分（Dutch National Flag）原地快速选择：
    /// 常值背景区域一次扫描 O(N) 收敛，且严格保证返回后 values[0..k-1] 为最小的 k 个样本。
    /// </summary>
    private static T SelectKthInPlace<T>(T[] values, int k)
        where T : IComparable<T>
    {
        var left = 0;
        var right = values.Length - 1;

        while (left < right)
        {
            var mid = left + ((right - left) >> 1);
            var pivot = values[mid];
            var lt = left;
            var i = left;
            var gt = right;

            while (i <= gt)
            {
                var cmp = values[i].CompareTo(pivot);
                if (cmp < 0)
                {
                    Swap(values, lt, i);
                    lt++;
                    i++;
                }
                else if (cmp > 0)
                {
                    Swap(values, i, gt);
                    gt--;
                }
                else
                {
                    i++;
                }
            }

            if (k < lt)
            {
                right = lt - 1;
            }
            else if (k > gt)
            {
                left = gt + 1;
            }
            else
            {
                return values[k];
            }
        }

        return values[k];
    }

    private static T MaxPrefix<T>(T[] values, int count)
        where T : IComparable<T>
    {
        var max = values[0];
        for (var i = 1; i < count; i++)
        {
            if (values[i].CompareTo(max) > 0)
            {
                max = values[i];
            }
        }

        return max;
    }

    private static void Swap<T>(T[] values, int i, int j)
    {
        if (i != j)
        {
            (values[i], values[j]) = (values[j], values[i]);
        }
    }
}

public sealed class FrameAveragingImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
    [
        FrameAveragingCore.DepthCv8U,
        FrameAveragingCore.DepthCv16U,
        FrameAveragingCore.DepthCv32F,
        FrameAveragingCore.DepthCv64F
    ];

    private static readonly string[] RejectedSignedDepths =
    [
        "CV_8S",
        "CV_16S",
        "CV_32S"
    ];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            var isFloating = depth is FrameAveragingCore.DepthCv32F or FrameAveragingCore.DepthCv64F;
            var dynamicRangePolicy = isFloating
                ? "Preserves native finite floating-point sample domain with overflow-guarded snapshot Mean and sign-aware midpoint Median on even frame counts."
                : "Preserves native unsigned integer sample domain with exact 64-bit integer accumulation for Mean and discrete upper-median order statistic for Median.";

            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame across temporal Mean and Median sliding-window fusion.",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    "Native per-depth temporal fusion in managed FrameAveragingCore without implicit bit-depth scaling; output preserves exact input depth and channel count.",
                    $"Preserves exact input depth and channel count ({depth}C{channels}).",
                    dynamicRangePolicy,
                    isFloating
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloating
                        ? FrameAveragingCore.FailureCodeNonFiniteInput
                        : FrameAveragingCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; FrameAveraging requires 1-channel, 3-channel, or 4-channel images.",
                FrameAveragingCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedSignedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    channels == 2
                        ? "Unsupported 2-channel image layout; FrameAveraging requires 1-channel, 3-channel, or 4-channel images."
                        : "Signed integer bit depths (CV_8S, CV_16S, CV_32S) are not admitted; FrameAveraging supports CV_8U, CV_16U, finite CV_32F, and finite CV_64F.",
                    channels == 2
                        ? FrameAveragingCore.FailureCodeChannelsUnsupported
                        : FrameAveragingCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            AllowedDepths,
            "Exact support is declared for CV_8U, CV_16U, finite CV_32F, and finite CV_64F across 1-channel, 3-channel, and 4-channel images.",
            "None; frames are buffered and fused at their native bit depth and channel layout without implicit depth rescaling.",
            "Output Image preserves the exact bit depth and channel count of the admitted input frame.",
            "Preserves native unsigned integer or finite floating-point sample domain across temporal Mean and Median fusion.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            FrameAveragingCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "Rejected before temporal sliding-window state access.",
            "Rejected before execution.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
