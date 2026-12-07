using System.Globalization;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// Shared conversion helpers for JsonElement unwrapping and consistent industrial
/// boolean semantics across operators.
/// </summary>
internal static class OperatorValueConverter
{
    public static object? ConvertJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject()
                .ToDictionary(
                    property => property.Name,
                    property => ConvertJsonElement(property.Value) ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase),
            JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonElement).ToArray(),
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number when element.TryGetInt64(out var longValue) => longValue,
            JsonValueKind.Number when element.TryGetDouble(out var doubleValue) => doubleValue,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => element.GetRawText()
        };
    }

    public static bool TryParseIndustrialBoolean(object? raw, out bool value)
    {
        value = false;
        if (raw is null)
        {
            return false;
        }

        if (raw is JsonElement jsonElement)
        {
            raw = ConvertJsonElement(jsonElement);
            if (raw is null)
            {
                return false;
            }
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case byte b:
                value = b != 0;
                return true;
            case sbyte sb:
                value = sb != 0;
                return true;
            case short s:
                value = s != 0;
                return true;
            case ushort us:
                value = us != 0;
                return true;
            case int i:
                value = i != 0;
                return true;
            case uint ui:
                value = ui != 0;
                return true;
            case long l:
                value = l != 0;
                return true;
            case ulong ul:
                value = ul != 0;
                return true;
            case float f when float.IsFinite(f):
                value = MathF.Abs(f) > float.Epsilon;
                return true;
            case float:
                return false;
            case double d when double.IsFinite(d):
                value = Math.Abs(d) > double.Epsilon;
                return true;
            case double:
                return false;
            case decimal m:
                value = m != 0m;
                return true;
            case string text:
                return TryParseIndustrialBooleanString(text, out value);
            default:
                return TryParseIndustrialBooleanString(raw.ToString(), out value);
        }
    }

    public static bool TryParseIndustrialBooleanString(string? text, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.Trim();
        if (bool.TryParse(normalized, out value))
        {
            return true;
        }

        if (normalized.Equals("1", StringComparison.Ordinal) ||
            normalized.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("on", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("ok", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("pass", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (normalized.Equals("0", StringComparison.Ordinal) ||
            normalized.Equals("no", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("ng", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("fail", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        if (double.TryParse(normalized, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedDouble) &&
            double.IsFinite(parsedDouble))
        {
            value = Math.Abs(parsedDouble) > double.Epsilon;
            return true;
        }

        return false;
    }
}
