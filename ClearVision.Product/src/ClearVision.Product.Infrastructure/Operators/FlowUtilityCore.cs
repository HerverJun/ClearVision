using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Pure-managed validation, strict parameter parsing, and in-place input port normalization
/// shared by flow/utility operators (TryCatch, RectangleRegion, Comment).
/// Zero OpenCvSharp dependency.
/// </summary>
public static class FlowUtilityCore
{
    public readonly record struct TryCatchParameters(
        bool EnableCatch,
        bool CatchOutputError,
        bool CatchOutputStackTrace);

    public readonly record struct RectangleRegionParameters(
        int X,
        int Y,
        int Width,
        int Height);

    /// <summary>
    /// Normalizes a single optional input port key to <paramref name="canonicalPortName"/> in place
    /// using OrdinalIgnoreCase matching, rejecting ambiguous duplicate case-colliding keys.
    /// Does not clone the dictionary and preserves all unrecognized framework-injected keys.
    /// </summary>
    public static bool TryNormalizeOptionalInputPortInPlace(
        Dictionary<string, object>? inputs,
        string canonicalPortName,
        out bool hasEntry,
        out object? value,
        out string error)
    {
        hasEntry = false;
        value = null;
        error = string.Empty;

        if (inputs is null)
        {
            return true;
        }

        string? matchedKey = null;
        object? matchedValue = null;
        var matchCount = 0;

        foreach (var pair in inputs)
        {
            if (string.Equals(pair.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                matchedKey = pair.Key;
                matchedValue = pair.Value;
            }
        }

        if (matchCount > 1)
        {
            error = $"Ambiguous duplicate input keys for port '{canonicalPortName}'.";
            return false;
        }

        if (matchCount == 1 && matchedKey is not null)
        {
            if (!string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
            {
                inputs.Remove(matchedKey);
                inputs[canonicalPortName] = matchedValue!;
            }

            hasEntry = true;
            value = matchedValue;
        }

        return true;
    }

    public static bool TryParseTryCatchParameters(
        Operator @operator,
        out TryCatchParameters parameters,
        out string error)
    {
        parameters = default;
        error = string.Empty;

        if (!TryParseBoolParameter(@operator, "EnableCatch", defaultValue: true, out var enableCatch, out error) ||
            !TryParseBoolParameter(@operator, "CatchOutputError", defaultValue: true, out var catchOutputError, out error) ||
            !TryParseBoolParameter(@operator, "CatchOutputStackTrace", defaultValue: false, out var catchOutputStackTrace, out error))
        {
            return false;
        }

        parameters = new TryCatchParameters(enableCatch, catchOutputError, catchOutputStackTrace);
        return true;
    }

    public static bool TryParseCommentText(
        Operator @operator,
        int maxLength,
        out string text,
        out string error)
    {
        text = string.Empty;
        error = string.Empty;

        if (!TryResolveUniqueParameter(@operator, "Text", out var parameter, out error))
        {
            return false;
        }

        var rawValue = parameter?.Value;
        if (rawValue is null)
        {
            return true;
        }

        switch (rawValue)
        {
            case string str:
                text = str;
                break;
            case JsonElement jsonElement:
                if (jsonElement.ValueKind == JsonValueKind.Null)
                {
                    text = string.Empty;
                }
                else if (jsonElement.ValueKind == JsonValueKind.String)
                {
                    text = jsonElement.GetString() ?? string.Empty;
                }
                else
                {
                    error = $"Parameter 'Text' must be a string, got JSON {jsonElement.ValueKind}.";
                    return false;
                }

                break;
            default:
                error = $"Parameter 'Text' must be a string, got '{rawValue.GetType().Name}'.";
                return false;
        }

        if (text.Length > maxLength)
        {
            error = $"Text must be {maxLength} characters or fewer.";
            return false;
        }

        return true;
    }

    public static bool TryParseRectangleRegionParameters(
        Operator @operator,
        out RectangleRegionParameters parameters,
        out string error)
    {
        parameters = default;
        error = string.Empty;

        if (!TryParseIntParameter(@operator, "X", defaultValue: 0, out var x, out error) ||
            !TryParseIntParameter(@operator, "Y", defaultValue: 0, out var y, out error) ||
            !TryParseIntParameter(@operator, "Width", defaultValue: 1, out var width, out error) ||
            !TryParseIntParameter(@operator, "Height", defaultValue: 1, out var height, out error))
        {
            return false;
        }

        if (width < 1 || height < 1)
        {
            error = "Width and Height must be greater than zero.";
            return false;
        }

        if (x < 0 || y < 0)
        {
            error = "X and Y must be greater than or equal to zero.";
            return false;
        }

        if ((long)x + width > int.MaxValue)
        {
            error = "X + Width exceeds Int32.MaxValue.";
            return false;
        }

        if ((long)y + height > int.MaxValue)
        {
            error = "Y + Height exceeds Int32.MaxValue.";
            return false;
        }

        parameters = new RectangleRegionParameters(x, y, width, height);
        return true;
    }

    public static bool TryParseBoolParameter(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        if (!TryResolveUniqueParameter(@operator, paramName, out var parameter, out error))
        {
            return false;
        }

        var rawValue = parameter?.Value;
        if (rawValue is null)
        {
            return true;
        }

        switch (rawValue)
        {
            case bool boolValue:
                value = boolValue;
                return true;
            case string stringValue:
                if (bool.TryParse(stringValue, out var parsedString))
                {
                    value = parsedString;
                    return true;
                }

                error = $"Parameter '{paramName}' must be a valid boolean value, got '{stringValue}'.";
                return false;
            case JsonElement jsonElement:
                return TryParseStrictBoolJsonElement(paramName, jsonElement, defaultValue, out value, out error);
            default:
                error = $"Parameter '{paramName}' must be a boolean value, got '{rawValue.GetType().Name}'.";
                return false;
        }
    }

    public static bool TryParseIntParameter(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        if (!TryResolveUniqueParameter(@operator, paramName, out var parameter, out error))
        {
            return false;
        }

        var rawValue = parameter?.Value;
        if (rawValue is null)
        {
            return true;
        }

        switch (rawValue)
        {
            case int intValue:
                value = intValue;
                return true;
            case sbyte sbyteValue:
                value = sbyteValue;
                return true;
            case byte byteValue:
                value = byteValue;
                return true;
            case short shortValue:
                value = shortValue;
                return true;
            case ushort ushortValue:
                value = ushortValue;
                return true;
            case uint uintValue:
                if (uintValue > int.MaxValue)
                {
                    error = $"Parameter '{paramName}' value {uintValue} is out of Int32 range.";
                    return false;
                }

                value = (int)uintValue;
                return true;
            case long longValue:
                if (longValue < int.MinValue || longValue > int.MaxValue)
                {
                    error = $"Parameter '{paramName}' value {longValue} is out of Int32 range.";
                    return false;
                }

                value = (int)longValue;
                return true;
            case ulong ulongValue:
                if (ulongValue > int.MaxValue)
                {
                    error = $"Parameter '{paramName}' value {ulongValue} is out of Int32 range.";
                    return false;
                }

                value = (int)ulongValue;
                return true;
            case string stringValue:
                if (int.TryParse(stringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedString))
                {
                    value = parsedString;
                    return true;
                }

                error = $"Parameter '{paramName}' must be a valid integer (InvariantCulture, no thousands separators), got '{stringValue}'.";
                return false;
            case JsonElement jsonElement:
                return TryParseStrictIntJsonElement(paramName, jsonElement, defaultValue, out value, out error);
            default:
                error = $"Parameter '{paramName}' must be an integer value, got '{rawValue.GetType().Name}'.";
                return false;
        }
    }

    private static bool TryResolveUniqueParameter(
        Operator @operator,
        string paramName,
        out Parameter? parameter,
        out string error)
    {
        parameter = null;
        error = string.Empty;

        if (@operator.Parameters is null)
        {
            return true;
        }

        var matchCount = 0;
        foreach (var candidate in @operator.Parameters)
        {
            if (candidate is not null &&
                string.Equals(candidate.Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                parameter = candidate;
            }
        }

        if (matchCount > 1)
        {
            error = $"Operator contains duplicate parameter '{paramName}'.";
            return false;
        }

        return true;
    }

    private static bool TryParseStrictBoolJsonElement(
        string paramName,
        JsonElement jsonElement,
        bool defaultValue,
        out bool value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        switch (jsonElement.ValueKind)
        {
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.String:
                var stringValue = jsonElement.GetString();
                if (bool.TryParse(stringValue, out var parsed))
                {
                    value = parsed;
                    return true;
                }

                error = $"Parameter '{paramName}' must be a valid boolean value, got '{stringValue}'.";
                return false;
            default:
                error = $"Parameter '{paramName}' must be a boolean value, got JSON {jsonElement.ValueKind}.";
                return false;
        }
    }

    private static bool TryParseStrictIntJsonElement(
        string paramName,
        JsonElement jsonElement,
        int defaultValue,
        out int value,
        out string error)
    {
        value = defaultValue;
        error = string.Empty;

        switch (jsonElement.ValueKind)
        {
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.Number:
                if (jsonElement.TryGetInt32(out var intValue))
                {
                    value = intValue;
                    return true;
                }

                error = $"Parameter '{paramName}' must be a valid Int32 integer, got '{jsonElement.GetRawText()}'.";
                return false;
            case JsonValueKind.String:
                var stringValue = jsonElement.GetString();
                if (int.TryParse(stringValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    value = parsed;
                    return true;
                }

                error = $"Parameter '{paramName}' must be a valid integer (InvariantCulture, no thousands separators), got '{stringValue}'.";
                return false;
            default:
                error = $"Parameter '{paramName}' must be an integer value, got JSON {jsonElement.ValueKind}.";
                return false;
        }
    }
}
