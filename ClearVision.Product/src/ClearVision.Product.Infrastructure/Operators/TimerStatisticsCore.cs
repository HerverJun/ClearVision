// TimerStatisticsCore.cs
// 计时统计算子纯托管参数严格解析、输入端口归一化、补偿累加与无锁序反转 TTL 状态存储核心
// 作者：蘅芜君

using System.Collections.Concurrent;
using System.Diagnostics;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum TimerStatisticsMode
{
    SingleShot = 0,
    Cumulative = 1
}

internal readonly record struct TimerStatisticsParameters(
    TimerStatisticsMode Mode,
    int ResetInterval,
    int StateTtlMinutes,
    bool Reset);

internal readonly record struct TimerStatisticsSnapshot(
    double ElapsedMs,
    double TotalMs,
    double AverageMs,
    int Count,
    bool ResetApplied);

internal static class TimerStatisticsCore
{
    public const string TriggerPortName = "Trigger";

    public const int DefaultResetInterval = 0;
    public const int MinResetInterval = 0;
    public const int MaxResetInterval = 1_000_000;

    public const int DefaultStateTtlMinutes = 120;
    public const int MinStateTtlMinutes = 0;
    public const int MaxStateTtlMinutes = 10_080;

    /// <summary>
    /// Normalizes the declared <c>Trigger</c> input port key in place using case-insensitive matching.
    /// Rejects duplicate keys differing only by case, and preserves all unrelated or framework-injected keys.
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs == null || inputs.Count == 0)
        {
            return true;
        }

        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!string.Equals(key, TriggerPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey != null)
            {
                error = $"输入端口冲突：检测到多个大小写不同的 {TriggerPortName} 键（'{matchedKey}' 与 '{key}'）。";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey != null && !string.Equals(matchedKey, TriggerPortName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[TriggerPortName] = value;
        }

        return true;
    }

    /// <summary>
    /// Validates the optional <c>Trigger</c> input value so non-finite floats (NaN/Infinity) are rejected instead of silently propagated.
    /// </summary>
    public static bool TryValidateTriggerInput(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs == null || !inputs.TryGetValue(TriggerPortName, out var trigger) || trigger == null)
        {
            return true;
        }

        if (trigger is double d && !double.IsFinite(d))
        {
            error = "Input Trigger cannot be NaN or Infinity.";
            return false;
        }

        if (trigger is float f && !float.IsFinite(f))
        {
            error = "Input Trigger cannot be NaN or Infinity.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Strictly parses and validates all <see cref="TimerStatisticsOperator"/> parameters without silent clamping.
    /// </summary>
    public static bool TryParseParameters(
        Operator @operator,
        out TimerStatisticsParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryGetModeParam(@operator, out var mode, out error))
        {
            parameters = default;
            return false;
        }

        if (!StatisticsCore.TryGetStrictIntParam(
                @operator,
                "ResetInterval",
                DefaultResetInterval,
                MinResetInterval,
                MaxResetInterval,
                out var resetInterval,
                out error))
        {
            parameters = default;
            return false;
        }

        if (!StatisticsCore.TryGetStrictIntParam(
                @operator,
                "StateTtlMinutes",
                DefaultStateTtlMinutes,
                MinStateTtlMinutes,
                MaxStateTtlMinutes,
                out var stateTtlMinutes,
                out error))
        {
            parameters = default;
            return false;
        }

        if (!StatisticsCore.TryGetStrictBoolParam(@operator, "Reset", defaultValue: false, out var reset, out error))
        {
            parameters = default;
            return false;
        }

        parameters = new TimerStatisticsParameters(mode, resetInterval, stateTtlMinutes, reset);
        error = string.Empty;
        return true;
    }

    private static bool TryGetModeParam(Operator @operator, out TimerStatisticsMode mode, out string error)
    {
        mode = TimerStatisticsMode.SingleShot;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals("Mode", StringComparison.OrdinalIgnoreCase));
        if (param?.Value == null)
        {
            return true;
        }

        if (param.Value is not string rawMode)
        {
            error = "Mode must be SingleShot or Cumulative";
            return false;
        }

        var trimmed = rawMode.Trim();
        if (trimmed.Equals("SingleShot", StringComparison.OrdinalIgnoreCase))
        {
            mode = TimerStatisticsMode.SingleShot;
            return true;
        }

        if (trimmed.Equals("Cumulative", StringComparison.OrdinalIgnoreCase))
        {
            mode = TimerStatisticsMode.Cumulative;
            return true;
        }

        error = "Mode must be SingleShot or Cumulative";
        return false;
    }

    /// <summary>
    /// Thread-safe, lock-order-inversion-free timer state store keyed by <see cref="ExecutionStateKey"/>.
    /// At most one per-entry lock is ever held at a time; TTL scanning reads atomic timestamps lock-free before locking.
    /// </summary>
    internal sealed class TimerStatisticsStore
    {
        private readonly ConcurrentDictionary<ExecutionStateKey, TimerState> _states = new();

        public int ActiveStateCount => _states.Count;

        public bool TryRecord(
            ExecutionStateKey stateKey,
            TimerStatisticsParameters parameters,
            DateTime nowUtc,
            out TimerStatisticsSnapshot snapshot,
            out string error)
        {
            CleanupStaleStates(nowUtc, stateKey);

            if (parameters.Reset)
            {
                if (_states.TryRemove(stateKey, out var removed))
                {
                    lock (removed.SyncRoot)
                    {
                        removed.IsRemoved = true;
                        removed.IntervalStopwatch.Reset();
                        removed.Started = false;
                        removed.TotalMs = 0.0;
                        removed.TotalMsComp = 0.0;
                        removed.Count = 0;
                    }
                }

                snapshot = new TimerStatisticsSnapshot(0.0, 0.0, 0.0, 0, ResetApplied: true);
                error = string.Empty;
                return true;
            }

            var nowTicks = nowUtc.Ticks;
            var ttlTicks = TimeSpan.FromMinutes(parameters.StateTtlMinutes).Ticks;

            double elapsedMs;
            double totalMs;
            double averageMs;
            int count;

            while (true)
            {
                var state = _states.GetOrAdd(stateKey, static _ => new TimerState());
                lock (state.SyncRoot)
                {
                    if (state.IsRemoved)
                    {
                        continue;
                    }

                    if (!state.Started)
                    {
                        state.IntervalStopwatch.Start();
                        state.Started = true;
                        elapsedMs = 0.0;
                    }
                    else
                    {
                        elapsedMs = Math.Max(0.0, state.IntervalStopwatch.Elapsed.TotalMilliseconds);
                        state.IntervalStopwatch.Restart();
                    }

                    if (parameters.Mode == TimerStatisticsMode.Cumulative)
                    {
                        state.Count++;
                        StatisticsCore.KahanAdd(ref state.TotalMs, ref state.TotalMsComp, elapsedMs);

                        totalMs = state.TotalMs + state.TotalMsComp;
                        count = state.Count;
                        averageMs = count > 0 ? totalMs / count : 0.0;

                        if (parameters.ResetInterval > 0 && state.Count >= parameters.ResetInterval)
                        {
                            state.Count = 0;
                            state.TotalMs = 0.0;
                            state.TotalMsComp = 0.0;
                            state.IntervalStopwatch.Restart();
                        }
                    }
                    else
                    {
                        totalMs = elapsedMs;
                        averageMs = elapsedMs;
                        count = 1;
                    }

                    Volatile.Write(ref state.LastTouchedUtcTicks, nowTicks);
                    Volatile.Write(ref state.TtlTicks, ttlTicks);
                    break;
                }
            }

            if (!double.IsFinite(elapsedMs) || !double.IsFinite(totalMs) || !double.IsFinite(averageMs))
            {
                snapshot = default;
                error = "Timer statistics produced non-finite values (NaN or Infinity).";
                return false;
            }

            snapshot = new TimerStatisticsSnapshot(elapsedMs, totalMs, averageMs, count, ResetApplied: false);
            error = string.Empty;
            return true;
        }

        public void CleanupStaleStates(DateTime nowUtc, ExecutionStateKey currentStateKey)
        {
            var nowTicks = nowUtc.Ticks;
            foreach (var entry in _states)
            {
                if (entry.Key == currentStateKey)
                {
                    continue;
                }

                var state = entry.Value;
                var lastTouched = Volatile.Read(ref state.LastTouchedUtcTicks);
                var ttl = Volatile.Read(ref state.TtlTicks);
                if (nowTicks - lastTouched < ttl)
                {
                    continue;
                }

                lock (state.SyncRoot)
                {
                    if (state.IsRemoved)
                    {
                        continue;
                    }

                    if (nowTicks - Volatile.Read(ref state.LastTouchedUtcTicks) < Volatile.Read(ref state.TtlTicks))
                    {
                        continue;
                    }

                    state.IsRemoved = true;
                    state.IntervalStopwatch.Reset();
                    _states.TryRemove(KeyValuePair.Create(entry.Key, state));
                }
            }
        }

        private sealed class TimerState
        {
            public object SyncRoot { get; } = new();
            public bool IsRemoved { get; set; }
            public Stopwatch IntervalStopwatch { get; } = new();
            public bool Started { get; set; }
            public double TotalMs;
            public double TotalMsComp;
            public int Count { get; set; }
            public long LastTouchedUtcTicks = DateTime.UtcNow.Ticks;
            public long TtlTicks = TimeSpan.FromMinutes(DefaultStateTtlMinutes).Ticks;
        }
    }
}
