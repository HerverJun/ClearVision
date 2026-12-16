using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Operators;
using OpenCvSharp;

namespace ClearVision.Product.Infrastructure.Services;

/// <summary>
/// Validates that a non-null runtime payload emitted from a wildcard <see cref="PortDataType.Any"/> output port
/// can be losslessly bound to a concrete target input port without silently falling back to default parameters.
/// </summary>
internal static class PortRuntimeValueValidator
{
    public static bool IsRuntimeValueCompatible(PortDataType targetType, object? value, out string reason)
    {
        reason = string.Empty;
        if (value is null || targetType is PortDataType.Any or PortDataType.String)
        {
            return true;
        }

        var ok = targetType switch
        {
            PortDataType.Integer => IsIntegerCompatible(value),
            PortDataType.Float => IsFloatCompatible(value),
            PortDataType.Boolean => IsBooleanCompatible(value),
            PortDataType.Image => IsImageCompatible(value),
            PortDataType.Region => IsRegionCompatible(value),
            PortDataType.Point => IsPointCompatible(value),
            PortDataType.Rectangle => IsRectangleCompatible(value),
            PortDataType.PointList => IsPointListCompatible(value),
            PortDataType.Contour => IsContourCompatible(value),
            PortDataType.CircleData => IsCircleCompatible(value),
            PortDataType.LineData => IsLineCompatible(value),
            PortDataType.DetectionResult => IsDetectionResultCompatible(value),
            PortDataType.DetectionList => IsDetectionListCompatible(value),
            PortDataType.BlobList or PortDataType.BlobFeatureList => IsStructuredRecordListCompatible(value),
            _ => false
        };

        if (!ok)
        {
            reason = $"目标端口需要 {PortDataTypeCompatibility.FormatPortTypeLabel(targetType)}，实际收到的运行时值为 {DescribeRuntimeValue(value)}。";
        }

        return ok;
    }

    public static string DescribeRuntimeValue(object? value)
    {
        return value switch
        {
            null => "null",
            JsonElement element => $"JsonElement({element.ValueKind})",
            string text => text.Length <= 32 ? $"String(\"{text}\")" : $"String(length={text.Length})",
            _ => value.GetType().Name
        };
    }

    private static bool IsIntegerCompatible(object value)
    {
        return value switch
        {
            byte or sbyte or short or ushort or int or uint or long or ulong => true,
            float f => float.IsFinite(f) && Math.Truncate(f) == f && f >= long.MinValue && f <= long.MaxValue,
            double d => double.IsFinite(d) && Math.Truncate(d) == d && d >= long.MinValue && d <= long.MaxValue,
            decimal m => decimal.Truncate(m) == m && m >= long.MinValue && m <= long.MaxValue,
            string s => long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            JsonElement je => IsJsonInteger(je),
            _ => false
        };
    }

    private static bool IsJsonInteger(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Number =>
                element.TryGetInt64(out _) ||
                element.TryGetUInt64(out _) ||
                (element.TryGetDouble(out var d) && double.IsFinite(d) && Math.Truncate(d) == d && d >= long.MinValue && d <= long.MaxValue),
            JsonValueKind.String =>
                element.GetString() is { } s && long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            _ => false
        };
    }

    private static bool IsFloatCompatible(object value)
    {
        return value switch
        {
            byte or sbyte or short or ushort or int or uint or long or ulong or decimal => true,
            float f => float.IsFinite(f),
            double d => double.IsFinite(d),
            string s => double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) &&
                        double.IsFinite(parsed),
            JsonElement je => IsJsonFloat(je),
            _ => false
        };
    }

    private static bool IsJsonFloat(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetDouble(out var d) && double.IsFinite(d),
            JsonValueKind.String => element.GetString() is { } s &&
                                    double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) &&
                                    double.IsFinite(parsed),
            _ => false
        };
    }

    private static bool IsBooleanCompatible(object value)
    {
        return value switch
        {
            bool => true,
            string s => bool.TryParse(s.Trim(), out _),
            JsonElement je => je.ValueKind is JsonValueKind.True or JsonValueKind.False ||
                              (je.ValueKind == JsonValueKind.String && je.GetString() is { } s && bool.TryParse(s.Trim(), out _)),
            _ => false
        };
    }

    private static bool IsImageCompatible(object value)
    {
        return value is ImageWrapper
            or ImageData
            or byte[]
            or ReadOnlyMemory<byte>
            or Memory<byte>
            or Mat;
    }

    private static bool IsRegionCompatible(object value)
    {
        if (value is Region)
        {
            return true;
        }

        if (value is JsonElement { ValueKind: JsonValueKind.Object } je)
        {
            return TryGetJsonPropertyIgnoreCase(je, "RunLengths", out var runs) && runs.ValueKind == JsonValueKind.Array;
        }

        return TryGetDictionaryEntryIgnoreCase(value, "RunLengths", out var runObj) && runObj is IEnumerable and not string;
    }

    private static bool IsPointCompatible(object value)
    {
        switch (value)
        {
            case Position or Point or Point2f or Point2d:
            case (double, double) or (float, float) or (int, int):
                return true;
            case string text:
                var parts = text.Split(',', StringSplitOptions.TrimEntries);
                return parts.Length == 2 &&
                       double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
                       double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
                       double.IsFinite(x) &&
                       double.IsFinite(y);
            case JsonElement { ValueKind: JsonValueKind.Object } je:
                return HasNumericJsonProperties(je, "X", "Y");
            default:
                return HasNumericDictionaryEntries(value, "X", "Y");
        }
    }

    private static bool IsRectangleCompatible(object value)
    {
        switch (value)
        {
            case RegionOfInterest or Rect or Rect2f or Rect2d or RotatedRect:
                return true;
            case JsonElement { ValueKind: JsonValueKind.Object } je:
                return HasNumericJsonProperties(je, "X", "Y") &&
                       (HasNumericJsonProperties(je, "Width", "Height") || HasNumericJsonProperties(je, "W", "H"));
            default:
                return HasNumericDictionaryEntries(value, "X", "Y") &&
                       (HasNumericDictionaryEntries(value, "Width", "Height") || HasNumericDictionaryEntries(value, "W", "H"));
        }
    }

    private static bool IsPointListCompatible(object value)
    {
        if (value is IEnumerable<Position> or IEnumerable<Point> or IEnumerable<Point2f> or IEnumerable<Point2d>)
        {
            return true;
        }

        return TryAllCollectionElements(value, IsPointCompatible);
    }

    private static bool IsContourCompatible(object value)
    {
        if (value is Point[] or IEnumerable<Point[]> or IEnumerable<List<Position>> or IEnumerable<IReadOnlyList<Position>>)
        {
            return true;
        }

        return TryAllCollectionElements(value, item => IsPointCompatible(item) || IsPointListCompatible(item));
    }

    private static bool IsCircleCompatible(object value)
    {
        if (value is CircleData)
        {
            return true;
        }

        if (value is JsonElement { ValueKind: JsonValueKind.Object } je)
        {
            var hasCenter = HasNumericJsonProperties(je, "CenterX", "CenterY") || HasNumericJsonProperties(je, "X", "Y");
            var hasRadius = HasNumericJsonProperties(je, "Radius") || HasNumericJsonProperties(je, "R");
            return hasCenter && hasRadius;
        }

        var dictHasCenter = HasNumericDictionaryEntries(value, "CenterX", "CenterY") || HasNumericDictionaryEntries(value, "X", "Y");
        var dictHasRadius = HasNumericDictionaryEntries(value, "Radius") || HasNumericDictionaryEntries(value, "R");
        return dictHasCenter && dictHasRadius;
    }

    private static bool IsLineCompatible(object value)
    {
        if (value is LineData or LineSegmentPoint or LineSegmentPolar)
        {
            return true;
        }

        if (value is JsonElement { ValueKind: JsonValueKind.Object } je)
        {
            return HasNumericJsonProperties(je, "StartX", "StartY", "EndX", "EndY") ||
                   HasNumericJsonProperties(je, "X1", "Y1", "X2", "Y2");
        }

        return HasNumericDictionaryEntries(value, "StartX", "StartY", "EndX", "EndY") ||
               HasNumericDictionaryEntries(value, "X1", "Y1", "X2", "Y2");
    }

    private static bool IsDetectionResultCompatible(object value)
    {
        if (value is DetectionResult)
        {
            return true;
        }

        if (value is JsonElement { ValueKind: JsonValueKind.Object } je)
        {
            return HasNumericJsonProperties(je, "X", "Y", "Width", "Height");
        }

        return HasNumericDictionaryEntries(value, "X", "Y", "Width", "Height");
    }

    private static bool IsDetectionListCompatible(object value)
    {
        if (value is DetectionList or IEnumerable<DetectionResult>)
        {
            return true;
        }

        if (value is JsonElement { ValueKind: JsonValueKind.Object } detObj &&
            TryGetJsonPropertyIgnoreCase(detObj, "Detections", out var detArray))
        {
            return TryAllCollectionElements(detArray, IsDetectionResultCompatible);
        }

        return TryAllCollectionElements(value, IsDetectionResultCompatible);
    }

    private static bool IsStructuredRecordListCompatible(object value)
    {
        return TryAllCollectionElements(value, static item =>
            item is JsonElement { ValueKind: JsonValueKind.Object } ||
            item is IDictionary ||
            item is IReadOnlyDictionary<string, object> ||
            (item.GetType().IsClass && item is not string && item is not byte[] && item is not ImageWrapper && item is not Mat && item is not Region));
    }

    private static bool TryAllCollectionElements(object value, Func<object, bool> predicate)
    {
        if (value is string or byte[] or IDictionary or IReadOnlyDictionary<string, object>)
        {
            return false;
        }

        if (value is JsonElement je)
        {
            if (je.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var element in je.EnumerateArray())
            {
                if (!predicate(element))
                {
                    return false;
                }
            }

            return true;
        }

        if (value is not IEnumerable enumerable)
        {
            return false;
        }

        foreach (var item in enumerable)
        {
            if (item is null || !predicate(item))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasNumericJsonProperties(JsonElement obj, params string[] propertyNames)
    {
        foreach (var name in propertyNames)
        {
            if (!TryGetJsonPropertyIgnoreCase(obj, name, out var prop) || !IsJsonFloat(prop))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetJsonPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool HasNumericDictionaryEntries(object candidate, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (!TryGetDictionaryEntryIgnoreCase(candidate, key, out var entryValue) ||
                entryValue is null ||
                !IsFloatCompatible(entryValue))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryGetDictionaryEntryIgnoreCase(object candidate, string key, out object? value)
    {
        value = null;
        if (candidate is IReadOnlyDictionary<string, object> readOnlyDict)
        {
            foreach (var kvp in readOnlyDict)
            {
                if (kvp.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    value = kvp.Value;
                    return true;
                }
            }

            return false;
        }

        if (candidate is IDictionary legacyDict)
        {
            foreach (DictionaryEntry entry in legacyDict)
            {
                if (entry.Key is string keyStr && keyStr.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    value = entry.Value;
                    return true;
                }
            }
        }

        return false;
    }
}
