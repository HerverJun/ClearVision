// FrameChangeTriggerCore.cs
// 帧变化触发算子纯托管参数严格解析、单调时钟时序状态机、亮度归一化/自适应阈值/形态学开运算与 28 变体精确图像契约核心（零 OpenCV 原生依赖）

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum FrameChangeTriggerCoreNormalizeMode
{
    None = 0,
    MeanShift = 1,
    PercentileClip = 2
}

public enum FrameChangeTriggerCoreReferenceMode
{
    PreviousFrame = 0,
    StableBackground = 1,
    ExponentialMovingAverage = 2
}

public enum FrameChangeTriggerCoreProfile
{
    LineFastDefault = 0,
    LineNoiseGuard = 1,
    LineLowContrast = 2
}

public readonly record struct FrameChangeTriggerRoiRect(int X, int Y, int Width, int Height);

public sealed record FrameChangeTriggerParsedParameters(
    bool Enabled,
    bool ShortCircuitWhenNotTriggered,
    FrameChangeTriggerCoreProfile Profile,
    string ProfileName,
    int PixelThreshold,
    double MinChangeRatio,
    int MinChangePixels,
    int CooldownMs,
    int RoiX,
    int RoiY,
    int RoiW,
    int RoiH,
    int BlurSize,
    int MorphOpenSize,
    FrameChangeTriggerCoreNormalizeMode NormalizeMode,
    FrameChangeTriggerCoreReferenceMode ReferenceUpdateMode,
    double ReferenceUpdateAlpha,
    bool AdaptivePixelThreshold,
    int MinConsecutiveChangedFrames,
    int ResetAfterNoChangeFrames,
    bool TriggerOnRisingEdgeOnly)
{
    public static FrameChangeTriggerParsedParameters LineFastDefault { get; } = new(
        Enabled: true,
        ShortCircuitWhenNotTriggered: true,
        Profile: FrameChangeTriggerCoreProfile.LineFastDefault,
        ProfileName: FrameChangeTriggerCore.ProfileLineFastDefault,
        PixelThreshold: 30,
        MinChangeRatio: 0.02,
        MinChangePixels: 500,
        CooldownMs: 1200,
        RoiX: 0,
        RoiY: 0,
        RoiW: 0,
        RoiH: 0,
        BlurSize: 0,
        MorphOpenSize: 0,
        NormalizeMode: FrameChangeTriggerCoreNormalizeMode.None,
        ReferenceUpdateMode: FrameChangeTriggerCoreReferenceMode.PreviousFrame,
        ReferenceUpdateAlpha: 0.05,
        AdaptivePixelThreshold: false,
        MinConsecutiveChangedFrames: 1,
        ResetAfterNoChangeFrames: 1,
        TriggerOnRisingEdgeOnly: true);

    public static FrameChangeTriggerParsedParameters LineNoiseGuard { get; } = LineFastDefault with
    {
        Profile = FrameChangeTriggerCoreProfile.LineNoiseGuard,
        ProfileName = FrameChangeTriggerCore.ProfileLineNoiseGuard,
        BlurSize = 3,
        MorphOpenSize = 3,
        NormalizeMode = FrameChangeTriggerCoreNormalizeMode.MeanShift,
        ReferenceUpdateMode = FrameChangeTriggerCoreReferenceMode.StableBackground,
        MinConsecutiveChangedFrames = 2,
        ResetAfterNoChangeFrames = 2
    };

    public static FrameChangeTriggerParsedParameters LineLowContrast { get; } = LineNoiseGuard with
    {
        Profile = FrameChangeTriggerCoreProfile.LineLowContrast,
        ProfileName = FrameChangeTriggerCore.ProfileLineLowContrast,
        PixelThreshold = 12,
        MinChangeRatio = 0.012,
        AdaptivePixelThreshold = true,
        ReferenceUpdateMode = FrameChangeTriggerCoreReferenceMode.ExponentialMovingAverage,
        ReferenceUpdateAlpha = 0.03
    };
}

public sealed record FrameChangeTriggerCoreDecision(
    bool Triggered,
    double ChangeScore,
    int ChangedPixels,
    string Reason,
    bool BaselineReady,
    int TotalPixels,
    int CooldownRemainingMs,
    int EffectivePixelThreshold,
    double EffectiveMinChangeRatio,
    int ConsecutiveChangedFrames,
    int NoChangeFrames);

public sealed class FrameChangeTriggerStateSnapshot
{
    public byte[]? ReferenceGrayRoi { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string SourceDepth { get; private set; } = string.Empty;
    public int SourceChannels { get; private set; }
    public bool HasTriggered { get; set; }
    public long LastTriggeredMonotonicMs { get; set; }
    public int ConsecutiveChangedFrames { get; set; }
    public int NoChangeFrames { get; set; }
    public bool WasChangedLastFrame { get; set; }
    public long LastTouchedMonotonicMs { get; set; }
    public DateTime LastTouchedUtc { get; set; } = DateTime.UtcNow;

    public bool HasBaseline => ReferenceGrayRoi is not null && ReferenceGrayRoi.Length > 0;

    public bool MatchesLayout(int width, int height, string sourceDepth, int sourceChannels) =>
        HasBaseline &&
        Width == width &&
        Height == height &&
        SourceChannels == sourceChannels &&
        string.Equals(SourceDepth, sourceDepth, StringComparison.Ordinal);

    public void ReplaceReference(ReadOnlySpan<byte> frame, int width, int height, string sourceDepth, int sourceChannels)
    {
        var expectedLength = checked(width * height);
        if (frame.Length != expectedLength)
        {
            throw new ArgumentException($"Reference frame length ({frame.Length}) does not match {width}x{height}.", nameof(frame));
        }

        if (ReferenceGrayRoi is null || ReferenceGrayRoi.Length != expectedLength)
        {
            ReferenceGrayRoi = new byte[expectedLength];
        }

        frame.CopyTo(ReferenceGrayRoi);
        Width = width;
        Height = height;
        SourceDepth = sourceDepth;
        SourceChannels = sourceChannels;
    }

    public void ResetChangeState()
    {
        ConsecutiveChangedFrames = 0;
        NoChangeFrames = 0;
        WasChangedLastFrame = false;
    }

    public void Clear()
    {
        ReferenceGrayRoi = null;
        Width = 0;
        Height = 0;
        SourceDepth = string.Empty;
        SourceChannels = 0;
        HasTriggered = false;
        LastTriggeredMonotonicMs = 0;
        ResetChangeState();
    }
}

public static class FrameChangeTriggerCoreEngine
{
    public static long GetMonotonicMilliseconds() =>
        (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));

    public static FrameChangeTriggerRoiRect ResolveRoiClamped(
        int x,
        int y,
        int width,
        int height,
        int imageWidth,
        int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "Image dimensions must be positive.");
        }

        var clampedX = Math.Clamp(x, 0, imageWidth - 1);
        var clampedY = Math.Clamp(y, 0, imageHeight - 1);
        var effectiveWidth = width <= 0 ? imageWidth - clampedX : width;
        var effectiveHeight = height <= 0 ? imageHeight - clampedY : height;

        effectiveWidth = Math.Clamp(effectiveWidth, 1, imageWidth - clampedX);
        effectiveHeight = Math.Clamp(effectiveHeight, 1, imageHeight - clampedY);

        return new FrameChangeTriggerRoiRect(clampedX, clampedY, effectiveWidth, effectiveHeight);
    }

    public static bool TryResolveRoiStrict(
        int x,
        int y,
        int width,
        int height,
        int imageWidth,
        int imageHeight,
        out FrameChangeTriggerRoiRect roi,
        out string error)
    {
        roi = default;
        if (imageWidth <= 0 || imageHeight <= 0)
        {
            error = "Image dimensions must be positive.";
            return false;
        }

        if (x < 0 || y < 0)
        {
            error = $"ROI origin ({x}, {y}) must be non-negative.";
            return false;
        }

        if (width < 0 || height < 0)
        {
            error = $"ROI size ({width}x{height}) must be non-negative.";
            return false;
        }

        if (x >= imageWidth || y >= imageHeight)
        {
            error = $"ROI origin ({x}, {y}) is outside image bounds ({imageWidth}x{imageHeight}).";
            return false;
        }

        var effectiveWidth = width == 0 ? imageWidth - x : width;
        var effectiveHeight = height == 0 ? imageHeight - y : height;
        var right = (long)x + effectiveWidth;
        var bottom = (long)y + effectiveHeight;
        if (effectiveWidth <= 0 || effectiveHeight <= 0 || right > imageWidth || bottom > imageHeight)
        {
            error = $"ROI ({x}, {y}, {effectiveWidth}x{effectiveHeight}) exceeds image bounds ({imageWidth}x{imageHeight}).";
            return false;
        }

        roi = new FrameChangeTriggerRoiRect(x, y, effectiveWidth, effectiveHeight);
        error = string.Empty;
        return true;
    }

    public static FrameChangeTriggerCoreDecision Evaluate(
        FrameChangeTriggerStateSnapshot state,
        ReadOnlySpan<byte> currentGrayRoi,
        int width,
        int height,
        string sourceDepth,
        int sourceChannels,
        FrameChangeTriggerParsedParameters parameters,
        long monotonicNowMs)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(parameters);

        var totalPixels = Math.Max(1, checked(width * height));
        if (currentGrayRoi.Length != totalPixels)
        {
            throw new ArgumentException($"Gray ROI length ({currentGrayRoi.Length}) does not match {width}x{height}.", nameof(currentGrayRoi));
        }

        state.LastTouchedMonotonicMs = monotonicNowMs;
        if (!state.MatchesLayout(width, height, sourceDepth, sourceChannels))
        {
            state.ReplaceReference(currentGrayRoi, width, height, sourceDepth, sourceChannels);
            state.ResetChangeState();
            state.HasTriggered = false;
            state.LastTriggeredMonotonicMs = 0;

            return new FrameChangeTriggerCoreDecision(
                Triggered: false,
                ChangeScore: 0.0,
                ChangedPixels: 0,
                Reason: "baseline",
                BaselineReady: true,
                TotalPixels: totalPixels,
                CooldownRemainingMs: 0,
                EffectivePixelThreshold: parameters.PixelThreshold,
                EffectiveMinChangeRatio: parameters.MinChangeRatio,
                ConsecutiveChangedFrames: 0,
                NoChangeFrames: 0);
        }

        var referenceRaw = state.ReferenceGrayRoi!;
        var reference = parameters.NormalizeMode == FrameChangeTriggerCoreNormalizeMode.PercentileClip
            ? ApplyPercentileClip(referenceRaw)
            : referenceRaw;
        var current = parameters.NormalizeMode switch
        {
            FrameChangeTriggerCoreNormalizeMode.MeanShift => ApplyMeanShift(referenceRaw, currentGrayRoi),
            FrameChangeTriggerCoreNormalizeMode.PercentileClip => ApplyPercentileClip(currentGrayRoi),
            _ => currentGrayRoi.ToArray()
        };

        var diff = new byte[totalPixels];
        for (var i = 0; i < totalPixels; i++)
        {
            var delta = reference[i] - current[i];
            diff[i] = (byte)(delta >= 0 ? delta : -delta);
        }

        var effectivePixelThreshold = ResolveEffectivePixelThreshold(diff, parameters);
        var mask = new byte[totalPixels];
        var changedPixels = 0;
        for (var i = 0; i < totalPixels; i++)
        {
            if (diff[i] > effectivePixelThreshold)
            {
                mask[i] = 255;
                changedPixels++;
            }
        }

        if (parameters.MorphOpenSize > 1)
        {
            mask = ApplyMorphOpen(mask, width, height, parameters.MorphOpenSize);
            changedPixels = 0;
            for (var i = 0; i < totalPixels; i++)
            {
                if (mask[i] != 0)
                {
                    changedPixels++;
                }
            }
        }

        var changeScore = changedPixels / (double)totalPixels;
        var changedEnough = changedPixels >= parameters.MinChangePixels && changeScore >= parameters.MinChangeRatio;

        if (changedEnough)
        {
            state.ConsecutiveChangedFrames++;
            state.NoChangeFrames = 0;
        }
        else
        {
            state.ConsecutiveChangedFrames = 0;
            state.NoChangeFrames++;
            if (parameters.ResetAfterNoChangeFrames > 0 &&
                state.NoChangeFrames >= parameters.ResetAfterNoChangeFrames)
            {
                state.WasChangedLastFrame = false;
            }
        }

        var cooldownRemainingMs = GetCooldownRemainingMs(state, parameters.CooldownMs, monotonicNowMs);
        var reason = "below_threshold";
        var triggered = false;

        if (changedEnough)
        {
            if (state.ConsecutiveChangedFrames < parameters.MinConsecutiveChangedFrames)
            {
                reason = "consecutive_warmup";
            }
            else if (cooldownRemainingMs > 0)
            {
                reason = "cooldown";
                state.WasChangedLastFrame = true;
            }
            else if (parameters.TriggerOnRisingEdgeOnly && state.WasChangedLastFrame)
            {
                reason = "rising_edge_suppressed";
                state.WasChangedLastFrame = true;
            }
            else
            {
                triggered = true;
                reason = "change_detected";
                state.HasTriggered = true;
                state.LastTriggeredMonotonicMs = monotonicNowMs;
                cooldownRemainingMs = parameters.CooldownMs;
                state.WasChangedLastFrame = true;
            }
        }

        UpdateReference(state, currentGrayRoi, width, height, sourceDepth, sourceChannels, parameters, changedEnough);

        return new FrameChangeTriggerCoreDecision(
            Triggered: triggered,
            ChangeScore: changeScore,
            ChangedPixels: changedPixels,
            Reason: reason,
            BaselineReady: true,
            TotalPixels: totalPixels,
            CooldownRemainingMs: cooldownRemainingMs,
            EffectivePixelThreshold: effectivePixelThreshold,
            EffectiveMinChangeRatio: parameters.MinChangeRatio,
            ConsecutiveChangedFrames: state.ConsecutiveChangedFrames,
            NoChangeFrames: state.NoChangeFrames);
    }

    public static byte[] ApplyMeanShift(ReadOnlySpan<byte> reference, ReadOnlySpan<byte> current)
    {
        if (reference.Length == 0 || current.Length == 0)
        {
            return [];
        }

        var referenceMean = ComputeMean(reference);
        var currentMean = ComputeMean(current);
        var shift = referenceMean - currentMean;
        var output = new byte[current.Length];
        for (var i = 0; i < current.Length; i++)
        {
            var shifted = Math.Round(current[i] + shift, MidpointRounding.ToEven);
            output[i] = (byte)Math.Clamp(shifted, 0.0, 255.0);
        }

        return output;
    }

    public static byte[] ApplyPercentileClip(ReadOnlySpan<byte> src)
    {
        if (src.Length == 0)
        {
            return [];
        }

        var (mean, stdDev) = ComputeMeanAndStdDev(src);
        var spread = Math.Max(1.0, stdDev);
        var low = Math.Clamp(mean - (2.5 * spread), 0.0, 255.0);
        var high = Math.Clamp(mean + (2.5 * spread), low + 1.0, 255.0);
        var span = high - low;
        var scale = span > 0.0 ? 255.0 / span : 1.0;

        var output = new byte[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            var normalized = Math.Round((src[i] - low) * scale, MidpointRounding.ToEven);
            output[i] = (byte)Math.Clamp(normalized, 0.0, 255.0);
        }

        return output;
    }

    public static int ResolveEffectivePixelThreshold(ReadOnlySpan<byte> diff, FrameChangeTriggerParsedParameters parameters)
    {
        if (!parameters.AdaptivePixelThreshold || diff.Length == 0)
        {
            return parameters.PixelThreshold;
        }

        var (mean, stdDev) = ComputeMeanAndStdDev(diff);
        var adaptive = (int)Math.Round(mean + (2.0 * stdDev), MidpointRounding.ToEven);
        return Math.Clamp(Math.Min(parameters.PixelThreshold, Math.Max(1, adaptive)), 1, 255);
    }

    public static int GetCooldownRemainingMs(
        FrameChangeTriggerStateSnapshot state,
        int cooldownMs,
        long monotonicNowMs)
    {
        if (cooldownMs <= 0 || !state.HasTriggered)
        {
            return 0;
        }

        var elapsed = monotonicNowMs - state.LastTriggeredMonotonicMs;
        if (elapsed < 0)
        {
            // 单调时钟理论上不会回拨；若调用方注入倒退时间戳，安全保守不放行但也不放大剩余时间超过 cooldownMs
            return cooldownMs;
        }

        return elapsed >= cooldownMs ? 0 : (int)Math.Min(int.MaxValue, cooldownMs - elapsed);
    }

    public static byte[] ApplyMorphOpen(ReadOnlySpan<byte> mask, int width, int height, int kernelSize)
    {
        if (kernelSize <= 1 || width <= 0 || height <= 0)
        {
            return mask.ToArray();
        }

        var radius = kernelSize / 2;
        var eroded = new byte[mask.Length];
        for (var y = 0; y < height; y++)
        {
            var y0 = Math.Max(0, y - radius);
            var y1 = Math.Min(height - 1, y + radius);
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var x0 = Math.Max(0, x - radius);
                var x1 = Math.Min(width - 1, x + radius);
                byte keep = 255;
                for (var ky = y0; ky <= y1 && keep != 0; ky++)
                {
                    var kRow = ky * width;
                    for (var kx = x0; kx <= x1; kx++)
                    {
                        if (mask[kRow + kx] == 0)
                        {
                            keep = 0;
                            break;
                        }
                    }
                }

                eroded[rowOffset + x] = keep;
            }
        }

        var opened = new byte[mask.Length];
        for (var y = 0; y < height; y++)
        {
            var y0 = Math.Max(0, y - radius);
            var y1 = Math.Min(height - 1, y + radius);
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var x0 = Math.Max(0, x - radius);
                var x1 = Math.Min(width - 1, x + radius);
                byte set = 0;
                for (var ky = y0; ky <= y1 && set == 0; ky++)
                {
                    var kRow = ky * width;
                    for (var kx = x0; kx <= x1; kx++)
                    {
                        if (eroded[kRow + kx] != 0)
                        {
                            set = 255;
                            break;
                        }
                    }
                }

                opened[rowOffset + x] = set;
            }
        }

        return opened;
    }

    public static void UpdateReference(
        FrameChangeTriggerStateSnapshot state,
        ReadOnlySpan<byte> currentGrayRoi,
        int width,
        int height,
        string sourceDepth,
        int sourceChannels,
        FrameChangeTriggerParsedParameters parameters,
        bool changedEnough)
    {
        switch (parameters.ReferenceUpdateMode)
        {
            case FrameChangeTriggerCoreReferenceMode.PreviousFrame:
                state.ReplaceReference(currentGrayRoi, width, height, sourceDepth, sourceChannels);
                break;
            case FrameChangeTriggerCoreReferenceMode.StableBackground:
                if (!changedEnough)
                {
                    state.ReplaceReference(currentGrayRoi, width, height, sourceDepth, sourceChannels);
                }

                break;
            case FrameChangeTriggerCoreReferenceMode.ExponentialMovingAverage:
                if (!state.MatchesLayout(width, height, sourceDepth, sourceChannels))
                {
                    state.ReplaceReference(currentGrayRoi, width, height, sourceDepth, sourceChannels);
                    break;
                }

                var alpha = parameters.ReferenceUpdateAlpha;
                var invAlpha = 1.0 - alpha;
                var reference = state.ReferenceGrayRoi!;
                for (var i = 0; i < reference.Length; i++)
                {
                    var blended = Math.Round((currentGrayRoi[i] * alpha) + (reference[i] * invAlpha), MidpointRounding.ToEven);
                    reference[i] = (byte)Math.Clamp(blended, 0.0, 255.0);
                }

                break;
            default:
                state.ReplaceReference(currentGrayRoi, width, height, sourceDepth, sourceChannels);
                break;
        }
    }

    private static double ComputeMean(ReadOnlySpan<byte> data)
    {
        long sum = 0;
        for (var i = 0; i < data.Length; i++)
        {
            sum += data[i];
        }

        return sum / (double)data.Length;
    }

    private static (double Mean, double StdDev) ComputeMeanAndStdDev(ReadOnlySpan<byte> data)
    {
        var mean = ComputeMean(data);
        var sqSum = 0.0;
        for (var i = 0; i < data.Length; i++)
        {
            var delta = data[i] - mean;
            sqSum += delta * delta;
        }

        var variance = sqSum / data.Length;
        return (mean, Math.Sqrt(Math.Max(0.0, variance)));
    }
}

public sealed class FrameChangeTriggerCoreStateStore : IDisposable
{
    public static readonly TimeSpan DefaultStateTtl = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan DefaultCleanupInterval = TimeSpan.FromMinutes(5);
    public const int DefaultMaxStates = 1024;

    private readonly TimeSpan _stateTtl;
    private readonly TimeSpan _cleanupInterval;
    private readonly int _maxStates;
    private readonly ConcurrentDictionary<ExecutionStateKey, StateEntry> _states = new();
    private readonly object _cleanupSync = new();
    private DateTime _lastCleanupUtc = DateTime.MinValue;

    public FrameChangeTriggerCoreStateStore(
        TimeSpan? stateTtl = null,
        TimeSpan? cleanupInterval = null,
        int maxStates = DefaultMaxStates)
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

        if (maxStates <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStates), "Max states must be positive.");
        }

        _stateTtl = resolvedTtl;
        _cleanupInterval = resolvedInterval;
        _maxStates = maxStates;
    }

    public int ActiveStateCount => _states.Count;

    public FrameChangeTriggerCoreDecision Evaluate(
        ExecutionStateKey stateKey,
        ReadOnlySpan<byte> currentGrayRoi,
        int width,
        int height,
        string sourceDepth,
        int sourceChannels,
        FrameChangeTriggerParsedParameters parameters,
        long monotonicNowMs,
        DateTime nowUtc)
    {
        FrameChangeTriggerCoreDecision decision;
        while (true)
        {
            var entry = _states.GetOrAdd(stateKey, static _ => new StateEntry());
            lock (entry.SyncRoot)
            {
                if (entry.IsRemoved)
                {
                    continue;
                }

                decision = FrameChangeTriggerCoreEngine.Evaluate(
                    entry.Snapshot,
                    currentGrayRoi,
                    width,
                    height,
                    sourceDepth,
                    sourceChannels,
                    parameters,
                    monotonicNowMs);
                entry.Snapshot.LastTouchedUtc = nowUtc;
                break;
            }
        }

        TryCleanup(nowUtc);
        return decision;
    }

    public void TryCleanup(DateTime nowUtc, bool force = false)
    {
        if (!force &&
            _states.Count <= _maxStates &&
            _lastCleanupUtc != DateTime.MinValue &&
            (nowUtc - _lastCleanupUtc) < _cleanupInterval)
        {
            return;
        }

        lock (_cleanupSync)
        {
            if (!force &&
                _states.Count <= _maxStates &&
                _lastCleanupUtc != DateTime.MinValue &&
                (nowUtc - _lastCleanupUtc) < _cleanupInterval)
            {
                return;
            }

            var staleBefore = nowUtc - _stateTtl;
            foreach (var pair in _states)
            {
                var entry = pair.Value;
                lock (entry.SyncRoot)
                {
                    if (entry.IsRemoved || entry.Snapshot.LastTouchedUtc >= staleBefore)
                    {
                        continue;
                    }

                    entry.IsRemoved = true;
                    entry.Snapshot.Clear();
                    _states.TryRemove(KeyValuePair.Create(pair.Key, entry));
                }
            }

            if (_states.Count > _maxStates)
            {
                var overflow = _states.Count - _maxStates;
                var candidates = new List<(ExecutionStateKey Key, StateEntry Entry, long LastMonotonic)>(_states.Count);
                foreach (var pair in _states)
                {
                    var entry = pair.Value;
                    lock (entry.SyncRoot)
                    {
                        if (!entry.IsRemoved)
                        {
                            candidates.Add((pair.Key, entry, entry.Snapshot.LastTouchedMonotonicMs));
                        }
                    }
                }

                candidates.Sort(static (a, b) => a.LastMonotonic.CompareTo(b.LastMonotonic));
                for (var i = 0; i < candidates.Count && overflow > 0; i++)
                {
                    var (key, entry, _) = candidates[i];
                    lock (entry.SyncRoot)
                    {
                        if (entry.IsRemoved)
                        {
                            continue;
                        }

                        entry.IsRemoved = true;
                        entry.Snapshot.Clear();
                        if (_states.TryRemove(KeyValuePair.Create(key, entry)))
                        {
                            overflow--;
                        }
                    }
                }
            }

            _lastCleanupUtc = nowUtc;
        }
    }

    public void ClearAll()
    {
        lock (_cleanupSync)
        {
            foreach (var pair in _states)
            {
                var entry = pair.Value;
                lock (entry.SyncRoot)
                {
                    entry.IsRemoved = true;
                    entry.Snapshot.Clear();
                }
            }

            _states.Clear();
        }
    }

    public void Dispose() => ClearAll();

    private sealed class StateEntry
    {
        public object SyncRoot { get; } = new();
        public bool IsRemoved { get; set; }
        public FrameChangeTriggerStateSnapshot Snapshot { get; } = new();
    }
}

public static class FrameChangeTriggerCore
{
    public const string ProfileLineFastDefault = "line_fast_default";
    public const string ProfileLineNoiseGuard = "line_noise_guard";
    public const string ProfileLineLowContrast = "line_low_contrast";

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string RuleReasonEnablement = "FRAME_CHANGE_TRIGGER_ENABLEMENT";
    public const string RuleReasonReferenceUpdate = "FRAME_CHANGE_TRIGGER_REFERENCE_UPDATE";
    public const string RuleReasonEdgeReset = "FRAME_CHANGE_TRIGGER_EDGE_RESET";
    public const string RuleReasonOutput = "FRAME_CHANGE_TRIGGER_OUTPUT";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out FrameChangeTriggerParsedParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = FrameChangeTriggerParsedParameters.LineFastDefault;

        var errors = new List<string>();

        var enabled = ReadBool(@operator, "Enabled", true, errors);
        var shortCircuit = ReadBool(@operator, "ShortCircuitWhenNotTriggered", true, errors);

        var profileRaw = ReadString(@operator, "Profile", ProfileLineFastDefault, errors);
        var profile = FrameChangeTriggerCoreProfile.LineFastDefault;
        var profileName = ProfileLineFastDefault;
        var defaults = FrameChangeTriggerParsedParameters.LineFastDefault;
        if (!TryParseProfile(profileRaw, out profile, out profileName, out defaults))
        {
            errors.Add("Profile must be line_fast_default, line_noise_guard, or line_low_contrast.");
        }

        var pixelThreshold = ReadIntRange(@operator, "PixelThreshold", defaults.PixelThreshold, 1, 255, errors);
        var minChangeRatio = ReadDoubleRange(@operator, "MinChangeRatio", defaults.MinChangeRatio, 0.0, 1.0, errors);
        var minChangePixels = ReadIntRange(@operator, "MinChangePixels", defaults.MinChangePixels, 0, null, errors);
        var cooldownMs = ReadIntRange(@operator, "CooldownMs", defaults.CooldownMs, 0, 60_000, errors);
        var roiX = ReadIntRange(@operator, "RoiX", defaults.RoiX, 0, null, errors);
        var roiY = ReadIntRange(@operator, "RoiY", defaults.RoiY, 0, null, errors);
        var roiW = ReadIntRange(@operator, "RoiW", defaults.RoiW, 0, null, errors);
        var roiH = ReadIntRange(@operator, "RoiH", defaults.RoiH, 0, null, errors);
        var blurSize = ReadOddKernel(@operator, "BlurSize", defaults.BlurSize, errors);
        var morphOpenSize = ReadOddKernel(@operator, "MorphOpenSize", defaults.MorphOpenSize, errors);
        var normalizeMode = ReadEnum(@operator, "NormalizeMode", defaults.NormalizeMode, errors);
        var referenceUpdateMode = ReadEnum(@operator, "ReferenceUpdateMode", defaults.ReferenceUpdateMode, errors);
        var referenceUpdateAlpha = ReadDoubleRange(@operator, "ReferenceUpdateAlpha", defaults.ReferenceUpdateAlpha, 0.0, 1.0, errors);
        var adaptivePixelThreshold = ReadBool(@operator, "AdaptivePixelThreshold", defaults.AdaptivePixelThreshold, errors);
        var minConsecutiveChangedFrames = ReadIntRange(@operator, "MinConsecutiveChangedFrames", defaults.MinConsecutiveChangedFrames, 1, null, errors);
        var resetAfterNoChangeFrames = ReadIntRange(@operator, "ResetAfterNoChangeFrames", defaults.ResetAfterNoChangeFrames, 0, null, errors);
        var triggerOnRisingEdgeOnly = ReadBool(@operator, "TriggerOnRisingEdgeOnly", defaults.TriggerOnRisingEdgeOnly, errors);

        if (errors.Count > 0)
        {
            error = string.Join("; ", errors);
            return false;
        }

        // 执行期物理隔离非活跃/隐藏态参数
        var effectiveAlpha = referenceUpdateMode == FrameChangeTriggerCoreReferenceMode.ExponentialMovingAverage
            ? referenceUpdateAlpha
            : defaults.ReferenceUpdateAlpha;
        var effectiveResetFrames = triggerOnRisingEdgeOnly
            ? resetAfterNoChangeFrames
            : 0;

        parameters = new FrameChangeTriggerParsedParameters(
            Enabled: enabled,
            ShortCircuitWhenNotTriggered: shortCircuit,
            Profile: profile,
            ProfileName: profileName,
            PixelThreshold: pixelThreshold,
            MinChangeRatio: minChangeRatio,
            MinChangePixels: minChangePixels,
            CooldownMs: cooldownMs,
            RoiX: roiX,
            RoiY: roiY,
            RoiW: roiW,
            RoiH: roiH,
            BlurSize: blurSize,
            MorphOpenSize: morphOpenSize,
            NormalizeMode: normalizeMode,
            ReferenceUpdateMode: referenceUpdateMode,
            ReferenceUpdateAlpha: effectiveAlpha,
            AdaptivePixelThreshold: adaptivePixelThreshold,
            MinConsecutiveChangedFrames: minConsecutiveChangedFrames,
            ResetAfterNoChangeFrames: effectiveResetFrames,
            TriggerOnRisingEdgeOnly: triggerOnRisingEdgeOnly);
        error = string.Empty;
        return true;
    }

    public static bool TryParseProfile(
        string? rawProfile,
        out FrameChangeTriggerCoreProfile profile,
        out string canonicalName,
        out FrameChangeTriggerParsedParameters defaults)
    {
        profile = FrameChangeTriggerCoreProfile.LineFastDefault;
        canonicalName = ProfileLineFastDefault;
        defaults = FrameChangeTriggerParsedParameters.LineFastDefault;

        if (!TryExtractEnumToken(rawProfile, out var token))
        {
            return false;
        }

        if (token.Equals(ProfileLineFastDefault, StringComparison.OrdinalIgnoreCase))
        {
            profile = FrameChangeTriggerCoreProfile.LineFastDefault;
            canonicalName = ProfileLineFastDefault;
            defaults = FrameChangeTriggerParsedParameters.LineFastDefault;
            return true;
        }

        if (token.Equals(ProfileLineNoiseGuard, StringComparison.OrdinalIgnoreCase))
        {
            profile = FrameChangeTriggerCoreProfile.LineNoiseGuard;
            canonicalName = ProfileLineNoiseGuard;
            defaults = FrameChangeTriggerParsedParameters.LineNoiseGuard;
            return true;
        }

        if (token.Equals(ProfileLineLowContrast, StringComparison.OrdinalIgnoreCase))
        {
            profile = FrameChangeTriggerCoreProfile.LineLowContrast;
            canonicalName = ProfileLineLowContrast;
            defaults = FrameChangeTriggerParsedParameters.LineLowContrast;
            return true;
        }

        return false;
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
            error = $"{FailureCodeChannelsUnsupported}: FrameChangeTrigger supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: FrameChangeTrigger supports CV_8U, CV_16U, and finite CV_32F inputs, but received '{depthName ?? "Unknown"}'.";
            return false;
        }

        if (depthName == DepthCv32F && hasNonFiniteFloatValues)
        {
            failureCode = FailureCodeNonFiniteInput;
            error = $"{FailureCodeNonFiniteInput}: Input CV_32F image contains non-finite values (NaN or Infinity).";
            return false;
        }

        failureCode = string.Empty;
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

    public static bool TryConvertStrictDouble(object? raw, out double value)
    {
        value = 0.0;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw)
        {
            case bool:
                return false;
            case double d:
                if (!double.IsFinite(d))
                {
                    return false;
                }

                value = d;
                return true;
            case float f:
                if (!float.IsFinite(f))
                {
                    return false;
                }

                value = f;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case int i:
                value = i;
                return true;
            case uint u32:
                value = u32;
                return true;
            case long l:
                value = l;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s):
                return TryParseStrictDoubleString(s, out value);
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                return je.TryGetDouble(out value) && double.IsFinite(value);
            case JsonElement { ValueKind: JsonValueKind.String } je when je.GetString() is { } js:
                return TryParseStrictDoubleString(js, out value);
            default:
                return false;
        }
    }

    public static bool TryConvertStrictBool(object? raw, out bool value)
    {
        value = false;
        if (IsNullPayload(raw))
        {
            return false;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s when bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                return true;
            case JsonElement { ValueKind: JsonValueKind.True }:
                value = true;
                return true;
            case JsonElement { ValueKind: JsonValueKind.False }:
                value = false;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when je.GetString() is { } js && bool.TryParse(js.Trim(), out var parsedJson):
                value = parsedJson;
                return true;
            default:
                return false;
        }
    }

    private static bool ReadBool(Operator @operator, string name, bool defaultValue, List<string> errors)
    {
        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                errors.Add(lookupError);
            }

            return defaultValue;
        }

        if (IsNullPayload(raw))
        {
            return defaultValue;
        }

        if (TryConvertStrictBool(raw, out var value))
        {
            return value;
        }

        errors.Add($"{name} must be a boolean.");
        return defaultValue;
    }

    private static string ReadString(Operator @operator, string name, string defaultValue, List<string> errors)
    {
        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                errors.Add(lookupError);
            }

            return defaultValue;
        }

        if (IsNullPayload(raw))
        {
            return defaultValue;
        }

        if (raw is string s)
        {
            return s.Trim();
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.String } je)
        {
            return je.GetString()?.Trim() ?? string.Empty;
        }

        errors.Add($"{name} must be a string.");
        return defaultValue;
    }

    private static int ReadIntRange(
        Operator @operator,
        string name,
        int defaultValue,
        int? min,
        int? max,
        List<string> errors)
    {
        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                errors.Add(lookupError);
            }

            return defaultValue;
        }

        if (IsNullPayload(raw))
        {
            return defaultValue;
        }

        if (!TryConvertStrictInt(raw, out var value))
        {
            errors.Add($"{name} must be an integer.");
            return defaultValue;
        }

        if (min.HasValue && value < min.Value)
        {
            errors.Add($"{name} must be >= {min.Value}.");
        }

        if (max.HasValue && value > max.Value)
        {
            errors.Add($"{name} must be <= {max.Value}.");
        }

        return value;
    }

    private static double ReadDoubleRange(
        Operator @operator,
        string name,
        double defaultValue,
        double min,
        double max,
        List<string> errors)
    {
        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                errors.Add(lookupError);
            }

            return defaultValue;
        }

        if (IsNullPayload(raw))
        {
            return defaultValue;
        }

        if (!TryConvertStrictDouble(raw, out var value))
        {
            errors.Add($"{name} must be a finite number.");
            return defaultValue;
        }

        if (value < min || value > max)
        {
            errors.Add($"{name} must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)}.");
        }

        return value;
    }

    private static int ReadOddKernel(Operator @operator, string name, int defaultValue, List<string> errors)
    {
        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                errors.Add(lookupError);
            }

            return defaultValue;
        }

        if (IsNullPayload(raw))
        {
            return defaultValue;
        }

        if (!TryConvertStrictInt(raw, out var value))
        {
            errors.Add($"{name} must be an integer.");
            return defaultValue;
        }

        if (value != 0 && (value < 3 || value > 15 || value % 2 == 0))
        {
            errors.Add($"{name} must be 0 or an odd integer from 3 to 15.");
        }

        return value;
    }

    private static TEnum ReadEnum<TEnum>(Operator @operator, string name, TEnum defaultValue, List<string> errors)
        where TEnum : struct, Enum
    {
        if (!TryGetExplicitParameterValue(@operator, name, out var raw, out var lookupError))
        {
            if (!string.IsNullOrEmpty(lookupError))
            {
                errors.Add(lookupError);
            }

            return defaultValue;
        }

        if (IsNullPayload(raw))
        {
            return defaultValue;
        }

        string? text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
            _ => null
        };

        if (TryExtractEnumToken(text, out var token) &&
            Enum.TryParse<TEnum>(token, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed))
        {
            return parsed;
        }

        errors.Add($"{name} must be one of: {string.Join(", ", Enum.GetNames<TEnum>())}.");
        return defaultValue;
    }

    private static bool TryParseStrictIntegralString(string raw, out int value)
    {
        value = 0;
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        // 严禁 AllowThousands，拒绝千分位伪整数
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

    private static bool TryParseStrictDoubleString(string raw, out double value)
    {
        value = 0.0;
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        return double.TryParse(trimmed, styles, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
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
}

public sealed class FrameChangeTriggerImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
    [
        FrameChangeTriggerCore.DepthCv8U,
        FrameChangeTriggerCore.DepthCv16U,
        FrameChangeTriggerCore.DepthCv32F
    ];

    private static readonly string[] RejectedDepths =
    [
        "CV_8S",
        "CV_16S",
        "CV_32S",
        "CV_64F"
    ];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            var isFloat = depth == FrameChangeTriggerCore.DepthCv32F;
            var conversionPolicy = depth switch
            {
                FrameChangeTriggerCore.DepthCv8U => "Direct grayscale conversion (C3 BGR2GRAY / C4 BGRA2GRAY / C1 copy) for ROI frame-difference evaluation; pass-through output Image clones original frame unchanged.",
                FrameChangeTriggerCore.DepthCv16U => "Fixed nominal linear scale (255/65535) to CV_8UC1 ROI for frame-difference evaluation; pass-through output Image preserves original CV_16U depth and channels.",
                _ => "Reject non-finite values then apply fixed nominal linear scale [0,1]->[0,255] with saturation to CV_8UC1 ROI for frame-difference evaluation; pass-through output Image preserves original CV_32F depth and channels."
            };

            foreach (var channels in new[] { 1, 3, 4 })
            {
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    "Admitted 1-channel grayscale, 3-channel BGR, or 4-channel BGRA frame for ROI frame-change arrival trigger.",
                    ImageContractAdmission.Allowed,
                    ImageContractVerification.VerifiedSupport,
                    conversionPolicy,
                    $"Output Image clones exact input depth and channel count ({depth}C{channels}).",
                    "Evaluates difference metrics in deterministic CV_8UC1 ROI space using fixed nominal scaling while passing through the original frame unmodified.",
                    isFloat
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    isFloat
                        ? FrameChangeTriggerCore.FailureCodeNonFiniteInput
                        : FrameChangeTriggerCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; FrameChangeTrigger requires 1-channel, 3-channel, or 4-channel images.",
                FrameChangeTriggerCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    channels == 2
                        ? "Unsupported 2-channel image layout; FrameChangeTrigger requires 1-channel, 3-channel, or 4-channel images."
                        : "Unsupported bit depth; FrameChangeTrigger admits CV_8U, CV_16U, and finite CV_32F inputs only.",
                    channels == 2
                        ? FrameChangeTriggerCore.FailureCodeChannelsUnsupported
                        : FrameChangeTriggerCore.FailureCodeDepthUnsupported));
            }
        }

        return imageInputPorts.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            AllowedDepths,
            "Exact support is declared for CV_8U, CV_16U, and finite CV_32F across 1-channel, 3-channel, and 4-channel images.",
            "Fixed nominal linear scaling to CV_8UC1 for internal ROI analysis only; no dynamic auto-ranging or pass-through bit-depth alteration.",
            "Output Image clones the exact input bit depth and channel count.",
            "Internal ROI difference evaluation uses deterministic CV_8UC1 nominal range [0,255]; pass-through Image preserves native sample range.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            FrameChangeTriggerCore.FailureCodeDepthUnsupported,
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
            "Rejected before trigger state machine access.",
            "Rejected before execution.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
