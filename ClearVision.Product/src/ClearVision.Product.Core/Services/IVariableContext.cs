using System.Collections.Concurrent;
using System.Globalization;
using System.Threading;

namespace ClearVision.Product.Core.Services;

public interface IVariableContext
{
    VariableContextScope CurrentScope { get; }

    IDisposable BeginScope(VariableContextScope scope);

    T? GetValue<T>(string variableName, T? defaultValue = default);

    bool TryGetValue(string variableName, out object? value)
    {
        if (Contains(variableName))
        {
            value = GetValue<object?>(variableName, null);
            return true;
        }

        value = null;
        return false;
    }

    void SetValue<T>(string variableName, T value);

    long Increment(string variableName, long delta = 1);

    VariableIncrementResult IncrementAtomic(
        string variableName,
        long delta,
        string resetCondition,
        long resetThreshold,
        long resetValue);

    bool Remove(string variableName);

    bool Contains(string variableName);

    IEnumerable<string> GetVariableNames();

    void Clear();

    long CycleCount { get; }

    void IncrementCycleCount();

    bool TryIncrementCycleCount(long maxCycles, out long newCount)
    {
        var current = CycleCount;
        if (maxCycles > 0 && current >= maxCycles)
        {
            newCount = current;
            return false;
        }

        if (current == long.MaxValue)
        {
            throw new OverflowException("CycleCount cannot be incremented beyond Int64.MaxValue.");
        }

        IncrementCycleCount();
        newCount = CycleCount;
        return true;
    }

    void ResetCycleCount();
}

public readonly record struct VariableIncrementResult(
    long PreviousValue,
    long NewValue,
    bool WasReset);

public sealed record VariableContextScope(
    Guid FlowId,
    Guid RunId,
    string ExecutionKind,
    Guid? ProjectId = null,
    Guid? SessionId = null)
{
    public static VariableContextScope Global { get; } =
        new(Guid.Empty, Guid.Empty, "global");
}

public class VariableContext : IVariableContext
{
    private readonly VariableState _globalState = new(VariableContextScope.Global);
    private readonly AsyncLocal<VariableState?> _currentState = new();

    public VariableContextScope CurrentScope => Current.Scope;

    public long CycleCount => Interlocked.Read(ref Current.CycleCount);

    public IDisposable BeginScope(VariableContextScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var previous = _currentState.Value;
        _currentState.Value = new VariableState(scope);
        return new ScopeHandle(_currentState, previous);
    }

    public T? GetValue<T>(string variableName, T? defaultValue = default)
    {
        if (Current.Variables.TryGetValue(variableName, out var value))
        {
            try
            {
                if (value is T typed)
                {
                    return typed;
                }

                return (T?)Convert.ChangeType(value, typeof(T));
            }
            catch
            {
                return defaultValue;
            }
        }

        return defaultValue;
    }

    public bool TryGetValue(string variableName, out object? value)
    {
        return Current.Variables.TryGetValue(variableName, out value);
    }

    public void SetValue<T>(string variableName, T value)
    {
        Current.Variables[variableName] = value!;
    }

    public long Increment(string variableName, long delta = 1)
    {
        return Current.Variables.AddOrUpdate(variableName, delta, (_, existingValue) =>
        {
            var current = ConvertToInt64(existingValue);
            return checked(current + delta);
        }) switch
        {
            long value => value,
            int value => value,
            _ => 0L
        };
    }

    public VariableIncrementResult IncrementAtomic(
        string variableName,
        long delta,
        string resetCondition,
        long resetThreshold,
        long resetValue)
    {
        var variables = Current.Variables;
        var normalizedCondition = (resetCondition ?? string.Empty).Trim().ToLowerInvariant();

        while (true)
        {
            if (variables.TryGetValue(variableName, out var existingObj))
            {
                var previousValue = ConvertToInt64(existingObj);
                var wasReset = ShouldReset(previousValue, normalizedCondition, resetThreshold);
                var newValue = wasReset
                    ? checked(resetValue + delta)
                    : checked(previousValue + delta);

                if (variables.TryUpdate(variableName, newValue, existingObj))
                {
                    return new VariableIncrementResult(previousValue, newValue, wasReset);
                }
            }
            else
            {
                const long previousValue = 0L;
                var wasReset = ShouldReset(previousValue, normalizedCondition, resetThreshold);
                var newValue = wasReset
                    ? checked(resetValue + delta)
                    : checked(previousValue + delta);

                if (variables.TryAdd(variableName, newValue))
                {
                    return new VariableIncrementResult(previousValue, newValue, wasReset);
                }
            }
        }
    }

    private static long ConvertToInt64(object? existingValue)
    {
        if (existingValue is null)
        {
            return 0L;
        }

        if (existingValue is bool)
        {
            return 0L;
        }

        switch (existingValue)
        {
            case long longValue:
                return longValue;
            case int intValue:
                return intValue;
            case short shortValue:
                return shortValue;
            case sbyte sbyteValue:
                return sbyteValue;
            case byte byteValue:
                return byteValue;
            case ushort ushortValue:
                return ushortValue;
            case uint uintValue:
                return uintValue;
            case ulong ulongValue when ulongValue <= long.MaxValue:
                return (long)ulongValue;
            case string text when long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong):
                return parsedLong;
            case double d when double.IsFinite(d) && Math.Truncate(d) == d && d >= long.MinValue && d < 9223372036854775808.0:
                return (long)d;
            case float f when float.IsFinite(f) && MathF.Truncate(f) == f && f >= long.MinValue && f < 9223372036854775808f:
                return (long)f;
            case decimal m when decimal.Truncate(m) == m && m >= long.MinValue && m <= long.MaxValue:
                return decimal.ToInt64(m);
            default:
                return 0L;
        }
    }

    private static bool ShouldReset(long currentValue, string normalizedResetCondition, long resetThreshold) =>
        normalizedResetCondition switch
        {
            "greaterthan" => currentValue > resetThreshold,
            "lessthan" => currentValue < resetThreshold,
            "equal" => currentValue == resetThreshold,
            _ => false
        };

    public bool Remove(string variableName)
    {
        return Current.Variables.TryRemove(variableName, out _);
    }

    public bool Contains(string variableName)
    {
        return Current.Variables.ContainsKey(variableName);
    }

    public IEnumerable<string> GetVariableNames()
    {
        return Current.Variables.Keys.ToList();
    }

    public void Clear()
    {
        Current.Variables.Clear();
        Interlocked.Exchange(ref Current.CycleCount, 0);
    }

    public void IncrementCycleCount()
    {
        Interlocked.Increment(ref Current.CycleCount);
    }

    public bool TryIncrementCycleCount(long maxCycles, out long newCount)
    {
        var state = Current;
        while (true)
        {
            var current = Interlocked.Read(ref state.CycleCount);
            if (maxCycles > 0 && current >= maxCycles)
            {
                newCount = current;
                return false;
            }

            if (current == long.MaxValue)
            {
                throw new OverflowException("CycleCount cannot be incremented beyond Int64.MaxValue.");
            }

            var candidate = current + 1;
            if (Interlocked.CompareExchange(ref state.CycleCount, candidate, current) == current)
            {
                newCount = candidate;
                return true;
            }
        }
    }

    public void ResetCycleCount()
    {
        Interlocked.Exchange(ref Current.CycleCount, 0);
    }

    private VariableState Current => _currentState.Value ?? _globalState;

    private sealed class VariableState
    {
        public VariableState(VariableContextScope scope)
        {
            Scope = scope;
        }

        public VariableContextScope Scope { get; }

        public ConcurrentDictionary<string, object> Variables { get; } = new();

        public long CycleCount;
    }

    private sealed class ScopeHandle : IDisposable
    {
        private readonly AsyncLocal<VariableState?> _slot;
        private readonly VariableState? _previous;
        private bool _disposed;

        public ScopeHandle(AsyncLocal<VariableState?> slot, VariableState? previous)
        {
            _slot = slot;
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _slot.Value = _previous;
            _disposed = true;
        }
    }
}
