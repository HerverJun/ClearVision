// StatisticsCore.cs
// 统计算子纯托管参数严格解析、输入端口归一化、无漂移滑窗统计与线程安全状态存储核心
// 作者：蘅芜君

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct StatisticsParameters(
    double? Usl,
    double? Lsl,
    int WindowSize,
    int StateTtlMinutes,
    bool Reset);

internal readonly record struct RollingStatisticsSnapshot(
    int Count,
    double Mean,
    double StdDev,
    double Min,
    double Max,
    double Range);

internal readonly record struct ProcessCapabilityMetrics(
    double Cp,
    double Cpk,
    double Cpu,
    double Cpl,
    bool IsCapable);

internal static class StatisticsCore
{
    public const string ValuePortName = "Value";

    public const int DefaultWindowSize = 1000;
    public const int MinWindowSize = 2;
    public const int MaxWindowSize = 50_000;

    public const int DefaultStateTtlMinutes = 120;
    public const int MinStateTtlMinutes = 1;
    public const int MaxStateTtlMinutes = 10_080;

    public const double CapableThreshold = 1.33;

    /// <summary>
    /// Normalizes the declared <c>Value</c> input port key in place using case-insensitive matching.
    /// Rejects duplicate keys differing only by case, and preserves all unrelated or framework-injected keys.
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        return OperatorScalarInputHelper.TryNormalizeInputPorts(inputs, [ValuePortName], out error);
    }

    /// <summary>
    /// Strictly parses and validates all <see cref="StatisticsOperator"/> parameters without silent clamping.
    /// </summary>
    public static bool TryParseParameters(
        Operator @operator,
        out StatisticsParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        if (!TryGetOptionalFiniteDoubleParam(@operator, "USL", out var usl, out error) ||
            !TryGetOptionalFiniteDoubleParam(@operator, "LSL", out var lsl, out error))
        {
            parameters = default;
            return false;
        }

        if (usl.HasValue && lsl.HasValue && usl.Value <= lsl.Value)
        {
            parameters = default;
            error = "USL must be greater than LSL.";
            return false;
        }

        if (!TryGetStrictIntParam(
                @operator,
                "WindowSize",
                DefaultWindowSize,
                MinWindowSize,
                MaxWindowSize,
                out var windowSize,
                out error))
        {
            parameters = default;
            return false;
        }

        if (!TryGetStrictIntParam(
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

        if (!TryGetStrictBoolParam(@operator, "Reset", defaultValue: false, out var reset, out error))
        {
            parameters = default;
            return false;
        }

        parameters = new StatisticsParameters(usl, lsl, windowSize, stateTtlMinutes, reset);
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Strictly parses the required <c>Value</c> input port as a finite double using invariant culture.
    /// </summary>
    public static bool TryParseInputValue(
        Dictionary<string, object>? inputs,
        out double value,
        out string error)
    {
        value = 0.0;
        if (inputs == null || !inputs.TryGetValue(ValuePortName, out var rawValue) || rawValue == null)
        {
            error = "Input Value is required.";
            return false;
        }

        if (!TryParseFiniteDouble(rawValue, out value, out var detailError))
        {
            error = $"Input Value must be a finite number: {detailError}";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Computes rolling statistics over <paramref name="samples"/> using shifted two-pass Kahan summation
    /// to eliminate catastrophic cancellation and prevent negative variance / NaN.
    /// </summary>
    public static RollingStatisticsSnapshot ComputeSnapshot(ReadOnlySpan<double> samples)
    {
        var count = samples.Length;
        if (count == 0)
        {
            return new RollingStatisticsSnapshot(0, 0.0, 0.0, 0.0, 0.0, 0.0);
        }

        var min = samples[0];
        var max = samples[0];
        var anchor = samples[0];

        double deltaSum = 0.0;
        double deltaComp = 0.0;
        for (var i = 0; i < count; i++)
        {
            var x = samples[i];
            if (x < min)
            {
                min = x;
            }

            if (x > max)
            {
                max = x;
            }

            var term = x - anchor;
            KahanAdd(ref deltaSum, ref deltaComp, term);
        }

        var mean = anchor + (deltaSum + deltaComp) / count;
        if (!double.IsFinite(mean))
        {
            // Fallback to unshifted average if anchor subtraction overflowed across extreme magnitudes
            double sum = 0.0;
            double comp = 0.0;
            for (var i = 0; i < count; i++)
            {
                KahanAdd(ref sum, ref comp, samples[i] / count);
            }

            mean = sum + comp;
        }

        double stdDev = 0.0;
        if (count > 1)
        {
            double m2 = 0.0;
            double m2Comp = 0.0;
            double maxAbsDiff = 0.0;
            for (var i = 0; i < count; i++)
            {
                var diff = samples[i] - mean;
                var absDiff = Math.Abs(diff);
                if (absDiff > maxAbsDiff)
                {
                    maxAbsDiff = absDiff;
                }

                KahanAdd(ref m2, ref m2Comp, diff * diff);
            }

            var variance = (m2 + m2Comp) / (count - 1);
            if (double.IsFinite(variance))
            {
                stdDev = Math.Sqrt(Math.Max(0.0, variance));
            }
            else if (maxAbsDiff > 0.0 && double.IsFinite(maxAbsDiff))
            {
                // 极端量级（如 [1e200, -1e200]）下 diff*diff 会假溢出，按 maxAbsDiff 归一化计算标准差
                double scaledM2 = 0.0;
                double scaledM2Comp = 0.0;
                for (var i = 0; i < count; i++)
                {
                    var scaledDiff = (samples[i] - mean) / maxAbsDiff;
                    KahanAdd(ref scaledM2, ref scaledM2Comp, scaledDiff * scaledDiff);
                }

                stdDev = maxAbsDiff * Math.Sqrt(Math.Max(0.0, (scaledM2 + scaledM2Comp) / (count - 1)));
            }
            else
            {
                stdDev = double.PositiveInfinity;
            }
        }

        var range = Math.Max(0.0, max - min);
        return new RollingStatisticsSnapshot(count, mean, stdDev, min, max, range);
    }

    /// <summary>
    /// Computes Cp/Cpk metrics when both USL and LSL are configured, sample count >= 2, and StdDev > 0.
    /// Returns false with <paramref name="metrics"/> = null when capability indices are not applicable;
    /// sets <paramref name="error"/> if the computation overflows to non-finite values.
    /// </summary>
    public static bool TryComputeCapability(
        double? usl,
        double? lsl,
        in RollingStatisticsSnapshot snapshot,
        out ProcessCapabilityMetrics? metrics,
        out string error)
    {
        metrics = null;
        error = string.Empty;

        if (!usl.HasValue || !lsl.HasValue || snapshot.Count < 2 || snapshot.StdDev <= 0.0 || !double.IsFinite(snapshot.StdDev))
        {
            return true;
        }

        var cp = (usl.Value - lsl.Value) / (6.0 * snapshot.StdDev);
        var cpu = (usl.Value - snapshot.Mean) / (3.0 * snapshot.StdDev);
        var cpl = (snapshot.Mean - lsl.Value) / (3.0 * snapshot.StdDev);
        var cpk = Math.Min(cpu, cpl);

        if (!double.IsFinite(cp) || !double.IsFinite(cpu) || !double.IsFinite(cpl) || !double.IsFinite(cpk))
        {
            error = "Capability calculation produced non-finite values (NaN or Infinity).";
            return false;
        }

        var roundedCp = Math.Round(cp, 4);
        var roundedCpk = Math.Round(cpk, 4);
        var roundedCpu = Math.Round(cpu, 4);
        var roundedCpl = Math.Round(cpl, 4);

        if (!double.IsFinite(roundedCp) || !double.IsFinite(roundedCpk) ||
            !double.IsFinite(roundedCpu) || !double.IsFinite(roundedCpl))
        {
            error = "Rounded capability metrics produced non-finite values (NaN or Infinity).";
            return false;
        }

        metrics = new ProcessCapabilityMetrics(
            roundedCp,
            roundedCpk,
            roundedCpu,
            roundedCpl,
            cpk >= CapableThreshold);
        return true;
    }

    internal static bool TryParseFiniteDouble(object raw, out double value, out string error)
    {
        value = 0.0;
        error = string.Empty;

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
        if (unwrapped is null)
        {
            error = "null value is not a valid number.";
            return false;
        }

        switch (unwrapped)
        {
            case bool:
                error = "boolean values are not accepted.";
                return false;
            case double d:
                value = d;
                break;
            case float f:
                value = f;
                break;
            case decimal dec:
                value = (double)dec;
                break;
            case sbyte sb:
                value = sb;
                break;
            case byte b:
                value = b;
                break;
            case short s:
                value = s;
                break;
            case ushort us:
                value = us;
                break;
            case int i:
                value = i;
                break;
            case uint ui:
                value = ui;
                break;
            case long l:
                value = l;
                break;
            case ulong ul:
                value = ul;
                break;
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Number && jsonElement.TryGetDouble(out var jsonDouble))
                {
                    value = jsonDouble;
                    break;
                }

                if (jsonElement.ValueKind == JsonValueKind.String)
                {
                    return TryParseFiniteDoubleString(jsonElement.GetString(), out value, out error);
                }

                error = $"unsupported JSON token '{jsonElement.ValueKind}'.";
                return false;
            case string text:
                return TryParseFiniteDoubleString(text, out value, out error);
            default:
                error = $"unsupported value type '{raw.GetType().Name}'.";
                return false;
        }

        if (!double.IsFinite(value))
        {
            error = "value must be finite (NaN and Infinity are not allowed).";
            return false;
        }

        return true;
    }

    private static bool TryParseFiniteDoubleString(string? text, out double value, out string error)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "empty string is not a valid number.";
            return false;
        }

        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            error = $"'{text}' is not a valid invariant-culture floating-point number.";
            return false;
        }

        if (!double.IsFinite(value))
        {
            error = $"'{text}' is not finite (NaN and Infinity are not allowed).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryGetOptionalFiniteDoubleParam(
        Operator @operator,
        string name,
        out double? value,
        out string error)
    {
        value = null;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value == null)
        {
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(param.Value);
        if (unwrapped is null)
        {
            return true;
        }

        if (unwrapped is string s && string.IsNullOrWhiteSpace(s))
        {
            return true;
        }

        if (!TryParseFiniteDouble(unwrapped, out var parsed, out var detail))
        {
            error = $"{name} must be a valid finite number: {detail}";
            return false;
        }

        value = parsed;
        return true;
    }

    internal static bool TryGetStrictIntParam(
        Operator @operator,
        string name,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value == null)
        {
            return true;
        }

        if (!TryParseStrictInt(param.Value, out var parsed, out var detail))
        {
            error = $"{name} must be an integer: {detail}";
            return false;
        }

        if (parsed < min || parsed > max)
        {
            error = $"{name} must be between {min} and {max}.";
            return false;
        }

        value = parsed;
        return true;
    }

    internal static bool TryParseStrictInt(object raw, out int value, out string error)
    {
        value = 0;
        error = string.Empty;

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(raw);
        if (unwrapped is null)
        {
            error = "null value is not a valid integer.";
            return false;
        }

        switch (unwrapped)
        {
            case bool:
                error = "boolean values are not accepted.";
                return false;
            case int i:
                value = i;
                return true;
            case long l:
                if (l < int.MinValue || l > int.MaxValue)
                {
                    error = $"value {l} is out of Int32 range.";
                    return false;
                }

                value = (int)l;
                return true;
            case short s:
                value = s;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case byte b:
                value = b;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui:
                if (ui > int.MaxValue)
                {
                    error = $"value {ui} is out of Int32 range.";
                    return false;
                }

                value = (int)ui;
                return true;
            case ulong ul:
                if (ul > int.MaxValue)
                {
                    error = $"value {ul} is out of Int32 range.";
                    return false;
                }

                value = (int)ul;
                return true;
            case double or float or decimal:
                error = "floating-point values are not accepted.";
                return false;
            case JsonElement je:
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var jsonInt))
                {
                    value = jsonInt;
                    return true;
                }

                if (je.ValueKind == JsonValueKind.String)
                {
                    return TryParseStrictIntString(je.GetString(), out value, out error);
                }

                error = $"unsupported JSON token '{je.ValueKind}'.";
                return false;
            case string text:
                return TryParseStrictIntString(text, out value, out error);
            default:
                error = $"unsupported value type '{raw.GetType().Name}'.";
                return false;
        }
    }

    private static bool TryParseStrictIntString(string? text, out int value, out string error)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "empty string is not a valid integer.";
            return false;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            error = $"'{text}' is not a valid invariant-culture integer.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryGetStrictBoolParam(
        Operator @operator,
        string name,
        bool defaultValue,
        out bool value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (param?.Value == null)
        {
            return true;
        }

        var unwrapped = OperatorScalarInputHelper.UnwrapJsonScalar(param.Value);
        if (unwrapped is null)
        {
            return true;
        }

        switch (unwrapped)
        {
            case bool b:
                value = b;
                return true;
            case string text:
                return TryParseStrictBoolString(name, text, out value, out error);
            default:
                error = $"{name} must be a boolean value.";
                return false;
        }
    }

    private static bool TryParseStrictBoolString(string name, string? text, out bool value, out string error)
    {
        value = false;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = $"{name} must be 'true' or 'false'.";
            return false;
        }

        var trimmed = text.Trim();
        if (bool.TryParse(trimmed, out value))
        {
            return true;
        }

        if (trimmed == "1")
        {
            value = true;
            return true;
        }

        if (trimmed == "0")
        {
            value = false;
            return true;
        }

        error = $"{name} value '{text}' is not a valid boolean.";
        return false;
    }

    internal static void KahanAdd(ref double sum, ref double compensation, double input)
    {
        // Neumaier compensated summation handles |input| > |sum| cleanly.
        var t = sum + input;
        if (Math.Abs(sum) >= Math.Abs(input))
        {
            compensation += (sum - t) + input;
        }
        else
        {
            compensation += (input - t) + sum;
        }

        sum = t;
    }

    /// <summary>
    /// Thread-safe, lock-order-inversion-free rolling statistics store keyed by <see cref="ExecutionStateKey"/>.
    /// At most one per-entry lock is ever held at a time; TTL scanning uses atomic snapshots before locking.
    /// </summary>
    internal sealed class RollingStatisticsStore
    {
        private readonly ConcurrentDictionary<ExecutionStateKey, RollingHistoryState> _states = new();
        private readonly long _cleanupIntervalTicks;
        private long _lastCleanupUtcTicks = DateTime.MinValue.Ticks;

        public RollingStatisticsStore(TimeSpan? cleanupInterval = null)
        {
            var interval = cleanupInterval ?? TimeSpan.FromMinutes(5);
            if (interval < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(cleanupInterval), "Cleanup interval cannot be negative.");
            }

            _cleanupIntervalTicks = interval.Ticks;
        }

        public int ActiveStateCount => _states.Count;

        public bool TryRecordAndSnapshot(
            ExecutionStateKey stateKey,
            double value,
            in StatisticsParameters parameters,
            DateTime nowUtc,
            out RollingStatisticsSnapshot snapshot,
            out ProcessCapabilityMetrics? capability,
            out string error)
        {
            snapshot = default;
            capability = null;
            error = string.Empty;

            var nowTicks = nowUtc.Ticks;
            var ttlTicks = TimeSpan.FromMinutes(parameters.StateTtlMinutes).Ticks;

            while (true)
            {
                var state = _states.GetOrAdd(stateKey, static _ => new RollingHistoryState());
                lock (state.SyncRoot)
                {
                    if (state.IsRemoved)
                    {
                        continue;
                    }

                    // 先在候选快照上校验有限性与能力指标，失败时不写入队列，杜绝窗口毒化
                    snapshot = state.PreviewSnapshot(value, parameters.WindowSize, parameters.Reset);
                    if (!double.IsFinite(snapshot.Mean) ||
                        !double.IsFinite(snapshot.StdDev) ||
                        !double.IsFinite(snapshot.Min) ||
                        !double.IsFinite(snapshot.Max) ||
                        !double.IsFinite(snapshot.Range))
                    {
                        error = "Statistics computation produced non-finite values (NaN or Infinity).";
                        return false;
                    }

                    if (!TryComputeCapability(
                            parameters.Usl,
                            parameters.Lsl,
                            in snapshot,
                            out capability,
                            out error))
                    {
                        return false;
                    }

                    if (parameters.Reset)
                    {
                        state.Clear();
                    }

                    state.Add(value, parameters.WindowSize);
                    Volatile.Write(ref state.LastTouchedUtcTicks, nowTicks);
                    Volatile.Write(ref state.TtlTicks, ttlTicks);
                    break;
                }
            }

            TryCleanupStaleStates(nowUtc, force: false);
            return true;
        }

        public RollingStatisticsSnapshot RecordAndSnapshot(
            ExecutionStateKey stateKey,
            double value,
            int windowSize,
            int stateTtlMinutes,
            bool reset,
            DateTime nowUtc)
        {
            var nowTicks = nowUtc.Ticks;
            var ttlTicks = TimeSpan.FromMinutes(stateTtlMinutes).Ticks;

            RollingStatisticsSnapshot snapshot;
            while (true)
            {
                var state = _states.GetOrAdd(stateKey, static _ => new RollingHistoryState());
                lock (state.SyncRoot)
                {
                    if (state.IsRemoved)
                    {
                        continue;
                    }

                    if (reset)
                    {
                        state.Clear();
                    }

                    state.Add(value, windowSize);
                    Volatile.Write(ref state.LastTouchedUtcTicks, nowTicks);
                    Volatile.Write(ref state.TtlTicks, ttlTicks);
                    snapshot = state.Snapshot();
                    break;
                }
            }

            TryCleanupStaleStates(nowUtc, force: false);
            return snapshot;
        }

        public void TryCleanupStaleStates(DateTime nowUtc, bool force = false)
        {
            var nowTicks = nowUtc.Ticks;
            if (!force)
            {
                var lastTicks = Interlocked.Read(ref _lastCleanupUtcTicks);
                if (lastTicks != DateTime.MinValue.Ticks && (nowTicks - lastTicks) < _cleanupIntervalTicks)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _lastCleanupUtcTicks, nowTicks, lastTicks) != lastTicks)
                {
                    return;
                }
            }
            else
            {
                Interlocked.Exchange(ref _lastCleanupUtcTicks, nowTicks);
            }

            foreach (var entry in _states)
            {
                var state = entry.Value;
                var lastTouched = Volatile.Read(ref state.LastTouchedUtcTicks);
                var ttl = Volatile.Read(ref state.TtlTicks);
                if (nowTicks - lastTouched <= ttl)
                {
                    continue;
                }

                lock (state.SyncRoot)
                {
                    if (state.IsRemoved)
                    {
                        continue;
                    }

                    if (nowTicks - Volatile.Read(ref state.LastTouchedUtcTicks) <= Volatile.Read(ref state.TtlTicks))
                    {
                        continue;
                    }

                    state.IsRemoved = true;
                    state.Clear();
                    _states.TryRemove(KeyValuePair.Create(entry.Key, state));
                }
            }
        }

        private sealed class RollingHistoryState
        {
            public object SyncRoot { get; } = new();
            public bool IsRemoved { get; set; }
            public long LastTouchedUtcTicks = DateTime.UtcNow.Ticks;
            public long TtlTicks = TimeSpan.FromMinutes(DefaultStateTtlMinutes).Ticks;

            private readonly Queue<double> _values = new();
            private double[] _scratch = Array.Empty<double>();

            public void Add(double value, int windowSize)
            {
                _values.Enqueue(value);
                while (_values.Count > windowSize)
                {
                    _values.Dequeue();
                }
            }

            public void Clear()
            {
                _values.Clear();
            }

            public RollingStatisticsSnapshot PreviewSnapshot(double value, int windowSize, bool reset)
            {
                if (reset)
                {
                    Span<double> single = [value];
                    return ComputeSnapshot(single);
                }

                var existingCount = _values.Count;
                var required = existingCount + 1;
                var candidateCount = Math.Min(required, windowSize);
                EnsureScratchCapacity(required, Math.Max(required, windowSize + 1));

                _values.CopyTo(_scratch, 0);
                _scratch[existingCount] = value;
                var startIndex = required - candidateCount;
                return ComputeSnapshot(_scratch.AsSpan(startIndex, candidateCount));
            }

            public RollingStatisticsSnapshot Snapshot()
            {
                var count = _values.Count;
                if (count == 0)
                {
                    return new RollingStatisticsSnapshot(0, 0.0, 0.0, 0.0, 0.0, 0.0);
                }

                EnsureScratchCapacity(count, count);

                _values.CopyTo(_scratch, 0);
                return ComputeSnapshot(_scratch.AsSpan(0, count));
            }

            private void EnsureScratchCapacity(int required, int maxCapacity)
            {
                if (_scratch.Length >= required)
                {
                    return;
                }

                // 几何倍增扩容并受目标上限约束，避免大窗口预热期每样本重分配触发 LOH 抖动
                var grown = _scratch.Length == 0
                    ? Math.Max(required, 16)
                    : Math.Max(required, _scratch.Length * 2);
                _scratch = new double[Math.Min(grown, Math.Max(required, maxCapacity))];
            }
        }
    }
}
