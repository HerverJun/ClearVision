using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct FrequencyFilterParameters(
    string FilterType, double CutoffLow, double CutoffHigh, int Order);

internal readonly record struct FrequencyFilterRuntimeOptions(
    string FilterType, double EffectiveCutoffLow, double EffectiveCutoffHigh, int EffectiveOrder, bool WasClamped);

internal static class FrequencyFilterCore
{
    public const string DefaultFilterType = "lowpass";
    public const double DefaultCutoffLow = 0.1;
    public const double DefaultCutoffHigh = 0.3;
    public const double MinCutoff = 1e-6;
    public const double MaxNormalizedCutoff = 0.5;
    public const int DefaultOrder = 2;
    public const int MinOrder = 1;
    public const int MaxOrder = 32;
    public const string CutoffHighRuleReasonCode = "FREQUENCY_FILTER_CUTOFF_HIGH_ONLY_FOR_BAND_FILTERS";

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryParseParameters(Operator @operator, out FrequencyFilterParameters parameters, out string error)
    {
        parameters = default;
        if (!TryReadStrictString(FindRawParameterValue(@operator, "FilterType"), DefaultFilterType, out var rawType) ||
            !TryNormalizeFilterType(rawType, out var filterType))
        {
            error = "FilterType must be one of: lowpass, highpass, bandpass, bandstop.";
            return false;
        }

        if (!TryReadStrictDouble(FindRawParameterValue(@operator, "CutoffLow"), DefaultCutoffLow, out var cutoffLow) ||
            cutoffLow < MinCutoff || cutoffLow > MaxNormalizedCutoff)
        {
            error = $"CutoffLow must be a finite number in [{MinCutoff}, {MaxNormalizedCutoff}].";
            return false;
        }

        double cutoffHigh;
        if (IsBandFilter(filterType))
        {
            if (!TryReadStrictDouble(FindRawParameterValue(@operator, "CutoffHigh"), DefaultCutoffHigh, out cutoffHigh) ||
                cutoffHigh < MinCutoff || cutoffHigh > MaxNormalizedCutoff)
            {
                error = $"CutoffHigh must be a finite number in [{MinCutoff}, {MaxNormalizedCutoff}].";
                return false;
            }

            if (cutoffLow > cutoffHigh)
            {
                error = "CutoffLow must not exceed CutoffHigh for bandpass and bandstop filters.";
                return false;
            }
        }
        else
        {
            cutoffHigh = TryReadStrictDouble(FindRawParameterValue(@operator, "CutoffHigh"), DefaultCutoffHigh, out var parsedHigh) &&
                         parsedHigh is >= MinCutoff and <= MaxNormalizedCutoff
                ? parsedHigh
                : DefaultCutoffHigh;
        }

        if (!TryReadStrictInt(FindRawParameterValue(@operator, "Order"), DefaultOrder, out var order) ||
            order < MinOrder || order > MaxOrder)
        {
            error = $"Order must be an integer between {MinOrder} and {MaxOrder}.";
            return false;
        }

        parameters = new FrequencyFilterParameters(filterType, cutoffLow, cutoffHigh, order);
        error = string.Empty;
        return true;
    }

    public static bool TryResolveRuntimeOptions(
        Operator @operator, IReadOnlyDictionary<string, object>? inputs,
        out FrequencyFilterRuntimeOptions options, out string error)
    {
        options = default;
        if (!TryReadStrictString(ResolveRawValue(@operator, inputs, "FilterType"), DefaultFilterType, out var typeText) ||
            !TryNormalizeFilterType(typeText, out var filterType))
        {
            error = "FilterType must be one of: lowpass, highpass, bandpass, bandstop.";
            return false;
        }

        if (!TryReadStrictDouble(ResolveRawValue(@operator, inputs, "CutoffLow"), DefaultCutoffLow, out var requestedLow))
        {
            error = "CutoffLow and CutoffHigh must be finite numbers.";
            return false;
        }

        double requestedHigh;
        var hasHighInput = TryGetNonNullInput(inputs, "CutoffHigh", out var highInput);
        if (hasHighInput)
        {
            if (!TryReadStrictDouble(highInput, DefaultCutoffHigh, out requestedHigh))
            {
                error = "CutoffLow and CutoffHigh must be finite numbers.";
                return false;
            }
        }
        else if (IsBandFilter(filterType))
        {
            if (!TryReadStrictDouble(FindRawParameterValue(@operator, "CutoffHigh"), DefaultCutoffHigh, out requestedHigh))
            {
                error = "CutoffLow and CutoffHigh must be finite numbers.";
                return false;
            }
        }
        else
        {
            requestedHigh = TryReadStrictDouble(FindRawParameterValue(@operator, "CutoffHigh"), DefaultCutoffHigh, out var paramHigh) &&
                            paramHigh is >= MinCutoff and <= MaxNormalizedCutoff
                ? paramHigh
                : DefaultCutoffHigh;
        }

        if (!TryReadStrictLong(ResolveRawValue(@operator, inputs, "Order"), DefaultOrder, out var requestedOrder))
        {
            error = $"Order must be an integer (clamped at runtime to [{MinOrder}, {MaxOrder}]).";
            return false;
        }

        var clampedLow = NormalizeCutoff(requestedLow);
        var clampedHigh = NormalizeCutoff(requestedHigh);
        var effectiveOrder = (int)Math.Clamp(requestedOrder, MinOrder, MaxOrder);
        var wasClamped = clampedLow != requestedLow ||
                         ((IsBandFilter(filterType) || hasHighInput) && clampedHigh != requestedHigh) ||
                         effectiveOrder != requestedOrder;

        var effectiveLow = clampedLow;
        var effectiveHigh = clampedHigh;
        if (IsBandFilter(filterType) && effectiveLow > effectiveHigh)
        {
            (effectiveLow, effectiveHigh) = (effectiveHigh, effectiveLow);
        }

        options = new FrequencyFilterRuntimeOptions(filterType, effectiveLow, effectiveHigh, effectiveOrder, wasClamped);
        error = string.Empty;
        return true;
    }

    public static bool TryFilterSpectrum1D(
        Complex[]? spectrum, string filterType, double cutoffLow, double cutoffHigh, int order,
        out Complex[] filtered, out double[] mask, out string error, CancellationToken cancellationToken = default)
    {
        filtered = Array.Empty<Complex>();
        mask = Array.Empty<double>();
        if (!TryValidateSpectrum1D(spectrum, out error))
            return false;

        var source = spectrum!;
        mask = CreateFilterMask1D(filterType, source.Length, cutoffLow, cutoffHigh, order, cancellationToken);
        filtered = new Complex[source.Length];
        for (var i = 0; i < source.Length; i++)
            filtered[i] = source[i] * mask[i];

        error = string.Empty;
        return true;
    }

    public static bool TryValidateSpectrum1D(IReadOnlyList<Complex>? spectrum, out string error)
    {
        if (spectrum is null || spectrum.Count == 0)
        {
            error = "Spectrum array must not be empty.";
            return false;
        }

        for (var i = 0; i < spectrum.Count; i++)
        {
            if (!double.IsFinite(spectrum[i].Real) || !double.IsFinite(spectrum[i].Imaginary))
            {
                error = $"Spectrum contains non-finite complex value at index {i}.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    public static bool AreAllFinite(ReadOnlySpan<float> values)
    {
        foreach (var v in values)
        {
            if (!float.IsFinite(v)) return false;
        }

        return true;
    }

    public static bool AreAllFinite(ReadOnlySpan<double> values)
    {
        foreach (var v in values)
        {
            if (!double.IsFinite(v)) return false;
        }

        return true;
    }

    public static double[] CreateFilterMask1D(
        string filterType, int sampleCount, double cutoffLow, double cutoffHigh, int order,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleCount);
        var normalizedType = RequireNormalizedFilterType(filterType);
        var (bandLow, bandHigh) = ResolveEffectiveCutoffs(normalizedType, cutoffLow, cutoffHigh);
        var effectiveOrder = Math.Clamp(order, MinOrder, MaxOrder);
        var mask = new double[sampleCount];

        for (var i = 0; i < sampleCount; i++)
        {
            if ((i & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            mask[i] = EvaluateNormalizedFilter(normalizedType, Math.Abs(SignedFrequency(i, sampleCount)), bandLow, bandHigh, effectiveOrder);
        }

        return mask;
    }

    public static float[] CreateFilterMask2DBuffer(
        string filterType, int width, int height, double cutoffLow, double cutoffHigh, int order,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var normalizedType = RequireNormalizedFilterType(filterType);
        var (bandLow, bandHigh) = ResolveEffectiveCutoffs(normalizedType, cutoffLow, cutoffHigh);
        var effectiveOrder = Math.Clamp(order, MinOrder, MaxOrder);

        var mask = new float[checked(width * height)];
        var fxSquared = new double[width];
        for (var x = 0; x < width; x++)
        {
            var fx = SignedFrequency(x, width);
            fxSquared[x] = fx * fx;
        }

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fy = SignedFrequency(y, height);
            var fySq = fy * fy;
            var rowOffset = y * width;
            for (var x = 0; x < width; x++)
            {
                var radius = Math.Sqrt(fxSquared[x] + fySq);
                mask[rowOffset + x] = (float)EvaluateNormalizedFilter(normalizedType, radius, bandLow, bandHigh, effectiveOrder);
            }
        }

        return mask;
    }

    public static float[] ShiftQuadrantsBuffer(
        ReadOnlySpan<float> source, int width, int height, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var totalPixels = checked(width * height);
        if (source.Length < totalPixels)
            throw new ArgumentException("Source buffer is smaller than width * height.", nameof(source));

        var shifted = new float[totalPixels];
        var srcXMap = new int[width];
        for (var x = 0; x < width; x++)
            srcXMap[x] = ComputeFftShiftSourceIndex(x, width);

        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var srcRowOffset = ComputeFftShiftSourceIndex(y, height) * width;
            var dstRowOffset = y * width;
            for (var x = 0; x < width; x++)
                shifted[dstRowOffset + x] = source[srcRowOffset + srcXMap[x]];
        }

        return shifted;
    }

    public static int ComputeFftShiftSourceIndex(int dstIndex, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        var shift = (length + 1) / 2;
        return ((dstIndex + shift) % length + length) % length;
    }

    public static double SignedFrequency(int index, int sampleCount) =>
        index <= sampleCount / 2 ? (double)index / sampleCount : (double)(index - sampleCount) / sampleCount;

    public static double EvaluateFilter(string filterType, double normalizedFrequency, double cutoffLow, double cutoffHigh, int order)
    {
        var normalizedType = RequireNormalizedFilterType(filterType);
        var (bandLow, bandHigh) = ResolveEffectiveCutoffs(normalizedType, cutoffLow, cutoffHigh);
        return EvaluateNormalizedFilter(
            normalizedType,
            normalizedFrequency,
            bandLow,
            bandHigh,
            Math.Clamp(order, MinOrder, MaxOrder));
    }

    private static (double BandLow, double BandHigh) ResolveEffectiveCutoffs(
        string normalizedType,
        double cutoffLow,
        double cutoffHigh)
    {
        var normalizedLow = NormalizeCutoff(cutoffLow);
        var normalizedHigh = NormalizeCutoff(cutoffHigh);
        return IsBandFilter(normalizedType)
            ? (Math.Min(normalizedLow, normalizedHigh), Math.Max(normalizedLow, normalizedHigh))
            : (normalizedLow, normalizedHigh);
    }

    public static double ButterworthLowpass(double normalizedFrequency, double cutoff, int order)
    {
        if (normalizedFrequency <= 0.0) return 1.0;
        var exponent = 2.0 * Math.Clamp(order, MinOrder, MaxOrder);
        return 1.0 / (1.0 + Math.Pow(normalizedFrequency / NormalizeCutoff(cutoff), exponent));
    }

    public static double ButterworthHighpass(double normalizedFrequency, double cutoff, int order)
    {
        if (normalizedFrequency <= 0.0) return 0.0;
        var exponent = 2.0 * Math.Clamp(order, MinOrder, MaxOrder);
        return 1.0 / (1.0 + Math.Pow(NormalizeCutoff(cutoff) / normalizedFrequency, exponent));
    }

    public static double NormalizeCutoff(double cutoff) => Math.Clamp(cutoff, MinCutoff, MaxNormalizedCutoff);

    public static bool IsBandFilter(string normalizedFilterType) => normalizedFilterType is "bandpass" or "bandstop";

    public static bool TryNormalizeFilterType(string? raw, out string normalized)
    {
        normalized = (raw?.Trim().ToLowerInvariant()) switch
        {
            "lowpass" or "low" => "lowpass",
            "highpass" or "high" => "highpass",
            "bandpass" or "band" => "bandpass",
            "bandstop" or "notch" => "bandstop",
            _ => string.Empty
        };
        return normalized.Length > 0;
    }

    private static string RequireNormalizedFilterType(string filterType) =>
        TryNormalizeFilterType(filterType, out var normalized)
            ? normalized
            : throw new ArgumentOutOfRangeException(nameof(filterType), filterType, "Unsupported frequency filter type.");

    private static double EvaluateNormalizedFilter(
        string normalizedType, double normalizedFrequency, double bandLow, double bandHigh, int effectiveOrder) =>
        normalizedType switch
        {
            "lowpass" => ButterworthLowpass(normalizedFrequency, bandLow, effectiveOrder),
            "highpass" => ButterworthHighpass(normalizedFrequency, bandLow, effectiveOrder),
            "bandpass" => ButterworthHighpass(normalizedFrequency, bandLow, effectiveOrder) *
                          ButterworthLowpass(normalizedFrequency, bandHigh, effectiveOrder),
            "bandstop" => 1.0 - (ButterworthHighpass(normalizedFrequency, bandLow, effectiveOrder) *
                                 ButterworthLowpass(normalizedFrequency, bandHigh, effectiveOrder)),
            _ => throw new ArgumentOutOfRangeException(nameof(normalizedType), normalizedType, "Unsupported frequency filter type.")
        };

    private static object? ResolveRawValue(Operator @operator, IReadOnlyDictionary<string, object>? inputs, string key) =>
        TryGetNonNullInput(inputs, key, out var inputValue) ? inputValue : FindRawParameterValue(@operator, key);

    private static bool TryGetNonNullInput(IReadOnlyDictionary<string, object>? inputs, string key, out object? value)
    {
        if (inputs is not null && inputs.TryGetValue(key, out var raw) &&
            raw is not null and not JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = raw;
            return true;
        }

        value = null;
        return false;
    }

    private static object? FindRawParameterValue(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    public static bool TryReadStrictDouble(object? raw, double defaultValue, out double value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        const NumberStyles styles = NumberStyles.Float | NumberStyles.AllowLeadingSign;
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case uint u32: value = u32; return true;
            case ulong u64: value = u64; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s when double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed; return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), styles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd; return double.IsFinite(jsd);
            default:
                value = double.NaN; return false;
        }
    }

    public static bool TryReadStrictInt(object? raw, int defaultValue, out int value)
    {
        if (TryReadStrictLong(raw, defaultValue, out var longValue) && longValue is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)longValue;
            return true;
        }

        value = default;
        return false;
    }

    public static bool TryReadStrictLong(object? raw, long defaultValue, out long value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case int i: value = i; return true;
            case long l: value = l; return true;
            case short s16: value = s16; return true;
            case ushort u16: value = u16; return true;
            case byte u8: value = u8; return true;
            case sbyte s8: value = s8; return true;
            case uint u32: value = u32; return true;
            case ulong u64: value = u64 > long.MaxValue ? long.MaxValue : (long)u64; return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Truncate(d)) == 0.0:
                value = d >= long.MaxValue ? long.MaxValue : d <= long.MinValue ? long.MinValue : (long)d; return true;
            case float f when float.IsFinite(f) && MathF.Abs(f - MathF.Truncate(f)) == 0f:
                value = f >= long.MaxValue ? long.MaxValue : f <= long.MinValue ? long.MinValue : (long)f; return true;
            case decimal dec when dec == decimal.Truncate(dec):
                value = dec >= long.MaxValue ? long.MaxValue : dec <= long.MinValue ? long.MinValue : (long)dec; return true;
            case string s when TryParseIntegralLong(s, out var parsed):
                value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when TryParseJsonIntegralLong(je, out var jl):
                value = jl; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } text && TryParseIntegralLong(text, out var jsl):
                value = jsl; return true;
            default:
                value = default; return false;
        }
    }

    public static bool TryReadStrictString(object? raw, string defaultValue, out string value)
    {
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            value = defaultValue;
            return true;
        }

        if (raw is string s) { value = s.Trim(); return value.Length > 0; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = je.GetString()?.Trim() ?? string.Empty; return value.Length > 0; }
        value = string.Empty;
        return false;
    }

    private static bool TryParseIntegralLong(string rawText, out long value)
    {
        var trimmed = rawText.Trim();
        if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return true;
        if (BigInteger.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var big))
        {
            value = big > long.MaxValue ? long.MaxValue : big < long.MinValue ? long.MinValue : (long)big;
            return true;
        }

        value = default;
        return false;
    }

    private static bool TryParseJsonIntegralLong(JsonElement element, out long value)
    {
        if (element.TryGetInt64(out value) || TryParseIntegralLong(element.GetRawText(), out value))
            return true;

        if (element.TryGetDouble(out var jd) && double.IsFinite(jd) && Math.Abs(jd - Math.Truncate(jd)) == 0.0)
        {
            value = jd >= long.MaxValue ? long.MaxValue : jd <= long.MinValue ? long.MinValue : (long)jd;
            return true;
        }

        value = default;
        return false;
    }
}
