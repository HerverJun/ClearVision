using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

public enum TriggerModuleMode
{
    Software,
    Timer,
    ExternalSignal
}

/// <summary>
/// Pure-managed validation, port normalization, and timing helpers shared by
/// CycleCounterOperator, TriggerModuleOperator, and DelayOperator.
/// </summary>
public static class FlowTimingCore
{
    public const string CycleReadAction = "read";
    public const string CycleResetAction = "reset";
    public const string CycleIncrementAction = "increment";

    public const int DefaultTriggerIntervalMs = 1_000;
    public const int MinTriggerIntervalMs = 1;
    public const int MaxTriggerIntervalMs = 3_600_000;

    public const int DefaultDelayMs = 200;
    public const int MinDelayMs = 0;
    public const int MaxDelayMs = 60_000;

    /// <summary>
    /// Normalizes a declared input port key in place using case-insensitive matching,
    /// rejecting duplicate case-insensitive keys while preserving unrecognized keys.
    /// </summary>
    public static bool NormalizeInputPortInPlace(
        Dictionary<string, object>? inputs,
        string canonicalPort,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        List<string>? matches = null;
        foreach (var key in inputs.Keys)
        {
            if (string.Equals(key, canonicalPort, StringComparison.OrdinalIgnoreCase))
            {
                matches ??= new List<string>(2);
                matches.Add(key);
            }
        }

        if (matches is null || matches.Count == 0)
        {
            return true;
        }

        if (matches.Count > 1)
        {
            error = $"Conflicting case-insensitive keys for input port '{canonicalPort}': {string.Join(", ", matches)}.";
            return false;
        }

        var existingKey = matches[0];
        if (!string.Equals(existingKey, canonicalPort, StringComparison.Ordinal))
        {
            var value = inputs[existingKey];
            inputs.Remove(existingKey);
            inputs[canonicalPort] = value;
        }

        return true;
    }

    /// <summary>
    /// Resolves an integer parameter strictly without silent fallback or clamping.
    /// Missing parameters or explicit null values fall back to <paramref name="defaultValue"/>.
    /// </summary>
    public static bool TryResolveStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        int min,
        int max,
        out int value,
        out string error,
        string? belowMinError = null,
        string? aboveMaxError = null)
    {
        value = defaultValue;
        error = string.Empty;

        Parameter? matchedParam = null;
        var matchCount = 0;
        foreach (var parameter in @operator.Parameters)
        {
            if (string.Equals(parameter.Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                matchedParam = parameter;
                matchCount++;
            }
        }

        if (matchCount > 1)
        {
            error = $"Conflicting case-insensitive parameter entries for '{paramName}'.";
            return false;
        }

        if (matchedParam is null ||
            matchedParam.Value is null ||
            matchedParam.Value is JsonElement { ValueKind: JsonValueKind.Null })
        {
            value = defaultValue;
        }
        else if (!TryParseStrictInt(matchedParam.Value, paramName, out value, out error))
        {
            return false;
        }

        if (value < min)
        {
            error = belowMinError ?? $"{paramName} must be greater than or equal to {min}.";
            return false;
        }

        if (value > max)
        {
            error = aboveMaxError ?? $"{paramName} must be less than or equal to {max}.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Strictly parses an integer value using <see cref="NumberStyles.Integer"/> and
    /// <see cref="CultureInfo.InvariantCulture"/> (disallowing thousands separators,
    /// booleans, and floating-point values).
    /// </summary>
    public static bool TryParseStrictInt(
        object? rawValue,
        string paramName,
        out int value,
        out string error)
    {
        value = 0;
        error = string.Empty;

        switch (rawValue)
        {
            case int i:
                value = i;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                value = (int)ui;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                value = (int)l;
                return true;
            case ulong ul when ul <= int.MaxValue:
                value = (int)ul;
                return true;
            case string str:
                if (int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    return true;
                }
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.Number:
                if (je.TryGetInt32(out value))
                {
                    return true;
                }
                break;
            case JsonElement je when je.ValueKind == JsonValueKind.String:
                if (int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    return true;
                }
                break;
        }

        error = $"{paramName} must be a valid integer.";
        return false;
    }

    public static string NormalizeCycleAction(string? action)
    {
        return (action ?? string.Empty).Trim().ToLowerInvariant();
    }

    public static bool IsSupportedCycleAction(string action)
    {
        return action is CycleReadAction or CycleResetAction or CycleIncrementAction;
    }

    public static bool TryValidateMaxCycles(
        Operator @operator,
        out int maxCycles,
        out string error)
    {
        return TryResolveStrictIntParam(
            @operator,
            "MaxCycles",
            defaultValue: 0,
            min: 0,
            max: int.MaxValue,
            out maxCycles,
            out error,
            belowMinError: "MaxCycles must be greater than or equal to 0.");
    }

    public static (bool IsLimitReached, long RemainingCycles, double Progress) ComputeCycleMetrics(
        long currentCount,
        int maxCycles)
    {
        var isLimitReached = maxCycles > 0 && currentCount >= maxCycles;
        var remainingCycles = maxCycles > 0 ? Math.Max(0L, maxCycles - currentCount) : -1L;
        var progress = maxCycles > 0 ? Math.Min(100d, (double)currentCount / maxCycles * 100d) : 0d;
        return (isLimitReached, remainingCycles, progress);
    }

    public static bool TryParseTriggerMode(
        string? rawMode,
        out TriggerModuleMode mode,
        out string error)
    {
        error = string.Empty;
        var normalized = (rawMode ?? string.Empty).Trim();

        if (normalized.Equals("Software", StringComparison.OrdinalIgnoreCase))
        {
            mode = TriggerModuleMode.Software;
            return true;
        }

        if (normalized.Equals("Timer", StringComparison.OrdinalIgnoreCase))
        {
            mode = TriggerModuleMode.Timer;
            return true;
        }

        if (normalized.Equals("ExternalSignal", StringComparison.OrdinalIgnoreCase))
        {
            mode = TriggerModuleMode.ExternalSignal;
            return true;
        }

        mode = TriggerModuleMode.Software;
        error = "TriggerMode must be Software, Timer or ExternalSignal";
        return false;
    }

    public static bool TryValidateTriggerInterval(
        Operator @operator,
        out int intervalMs,
        out string error)
    {
        return TryResolveStrictIntParam(
            @operator,
            "Interval",
            defaultValue: DefaultTriggerIntervalMs,
            min: MinTriggerIntervalMs,
            max: MaxTriggerIntervalMs,
            out intervalMs,
            out error,
            belowMinError: $"Interval must be between {MinTriggerIntervalMs} and {MaxTriggerIntervalMs} in Timer mode.",
            aboveMaxError: $"Interval must be between {MinTriggerIntervalMs} and {MaxTriggerIntervalMs} in Timer mode.");
    }

    public static bool ShouldTriggerByTimer(
        int triggerCount,
        DateTime lastTriggerUtc,
        DateTime nowUtc,
        int intervalMs,
        bool autoRepeat)
    {
        if (triggerCount == 0)
        {
            return true;
        }

        if (!autoRepeat)
        {
            return false;
        }

        if (lastTriggerUtc == DateTime.MinValue)
        {
            return true;
        }

        return (nowUtc - lastTriggerUtc).TotalMilliseconds >= intervalMs;
    }

    public static bool TryValidateDelayMilliseconds(
        Operator @operator,
        out int milliseconds,
        out string error)
    {
        return TryResolveStrictIntParam(
            @operator,
            "Milliseconds",
            defaultValue: DefaultDelayMs,
            min: MinDelayMs,
            max: MaxDelayMs,
            out milliseconds,
            out error,
            belowMinError: "Milliseconds must be greater than or equal to 0.",
            aboveMaxError: $"Milliseconds must be less than or equal to {MaxDelayMs}.");
    }

    public static int ComputeElapsedMilliseconds(TimeSpan elapsed)
    {
        return (int)Math.Clamp(elapsed.TotalMilliseconds, 0d, int.MaxValue);
    }
}
