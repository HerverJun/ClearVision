using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Infrastructure.Calibration;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct ManagedPoint2D(double X, double Y);
internal readonly record struct ManagedPoint3D(double X, double Y, double Z);

internal readonly record struct PixelToWorldTransformParameters(
    string TransformMode,
    bool IsPixelToWorld,
    string InputFrame,
    string OutputFrame,
    double WorldPlaneZ,
    double UnitScale,
    double InputPointX,
    double InputPointY,
    string CalibrationAssetId,
    string CalibrationBundleId,
    bool UseDistortion,
    bool GenerateReport);

/// <summary>
/// 像素世界映射纯托管核心逻辑（零 OpenCV 原生依赖）：
/// 负责文化无关严格参数解析、输入端口大小写归一化、多态点集反射解析（兼容属性与公共字段）、
/// 标定质量门禁核验、4x4 矩阵求逆、射线平面求交与投影数学计算。
/// </summary>
internal static class PixelToWorldTransformCore
{
    internal const double Epsilon = 1e-12;
    internal const double MinUnitScale = 0.0001;
    internal const double MaxUnitScale = 10000.0;
    internal const string ImagePortName = "Image";
    internal const string PointsPortName = "Points";
    internal const string CalibrationDataPortName = "CalibrationData";
    internal const string DefaultTransformMode = "PixelToWorld";
    internal const string DefaultInputFrame = "Auto";
    internal const string DefaultOutputFrame = "Auto";

    private static readonly HashSet<string> ValidTransformModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "PixelToWorld",
        "WorldToPixel"
    };

    private static readonly HashSet<string> ValidFrames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Auto",
        "ImageFull",
        "RoiLocal",
        "Undistorted",
        "World2D"
    };

    private static readonly HashSet<int> BrownConradyCoefficientLengths = new() { 4, 5, 8, 12, 14 };

    internal static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSingleDeclaredPort(inputs, ImagePortName, out error)
               && TryNormalizeSingleDeclaredPort(inputs, PointsPortName, out error)
               && TryNormalizeSingleDeclaredPort(inputs, CalibrationDataPortName, out error);
    }

    private static bool TryNormalizeSingleDeclaredPort(
        Dictionary<string, object> inputs,
        string canonicalPortName,
        out string error)
    {
        error = string.Empty;
        string? matchedKey = null;
        object? matchedValue = null;

        foreach (var kvp in inputs)
        {
            if (!string.Equals(kvp.Key, canonicalPortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                error = $"输入字典中存在大小写重复冲突的端口键 '{canonicalPortName}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                return false;
            }

            matchedKey = kvp.Key;
            matchedValue = kvp.Value;
        }

        if (matchedKey is not null && !string.Equals(matchedKey, canonicalPortName, StringComparison.Ordinal))
        {
            inputs.Remove(matchedKey);
            inputs[canonicalPortName] = matchedValue!;
        }

        return true;
    }

    internal static bool TryParseParameters(
        Operator @operator,
        out PixelToWorldTransformParameters parameters,
        out string error)
    {
        parameters = default;

        if (!TryReadStrictStringParam(@operator, "TransformMode", DefaultTransformMode, allowEmpty: false, out var transformMode) ||
            !ValidTransformModes.Contains(transformMode))
        {
            return Fail("TransformMode must be PixelToWorld or WorldToPixel.", out error);
        }

        var isPixelToWorld = transformMode.Equals("PixelToWorld", StringComparison.OrdinalIgnoreCase);

        if (!TryReadStrictStringParam(@operator, "InputFrame", DefaultInputFrame, allowEmpty: false, out var inputFrame) ||
            !ValidFrames.Contains(inputFrame))
        {
            return Fail("InputFrame must be one of Auto, ImageFull, RoiLocal, Undistorted, World2D.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "OutputFrame", DefaultOutputFrame, allowEmpty: false, out var outputFrame) ||
            !ValidFrames.Contains(outputFrame))
        {
            return Fail("OutputFrame must be one of Auto, ImageFull, RoiLocal, Undistorted, World2D.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "WorldPlaneZ", 0.0, out var worldPlaneZ))
        {
            return Fail("WorldPlaneZ must be finite.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "UnitScale", 1.0, out var unitScale) ||
            unitScale < MinUnitScale || unitScale > MaxUnitScale)
        {
            return Fail("UnitScale must be a positive finite number between 0.0001 and 10000.0.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "InputPointX", 0.0, out var inputPointX))
        {
            return Fail("InputPointX must be finite.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "InputPointY", 0.0, out var inputPointY))
        {
            return Fail("InputPointY must be finite.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "CalibrationAssetId", string.Empty, allowEmpty: true, out var calibrationAssetId))
        {
            return Fail("CalibrationAssetId must be a valid string.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "CalibrationBundleId", string.Empty, allowEmpty: true, out var calibrationBundleId))
        {
            return Fail("CalibrationBundleId must be a valid string.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "UseDistortion", true, out var useDistortion))
        {
            return Fail("UseDistortion must be a valid boolean.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "GenerateReport", true, out var generateReport))
        {
            return Fail("GenerateReport must be a valid boolean.", out error);
        }

        parameters = new PixelToWorldTransformParameters(
            isPixelToWorld ? "PixelToWorld" : "WorldToPixel",
            isPixelToWorld,
            inputFrame,
            outputFrame,
            worldPlaneZ,
            unitScale,
            inputPointX,
            inputPointY,
            calibrationAssetId,
            calibrationBundleId,
            useDistortion,
            generateReport);
        error = string.Empty;
        return true;
    }

    internal static bool IsParameterExplicitlyConfigured(Operator @operator, string parameterName) =>
        @operator.Parameters.Any(parameter =>
            string.Equals(parameter.Name, parameterName, StringComparison.OrdinalIgnoreCase));

    internal static string ReadOptionalStringParam(Operator @operator, string paramName)
    {
        return TryReadStrictStringParam(@operator, paramName, string.Empty, allowEmpty: true, out var value)
            ? value
            : string.Empty;
    }

    internal static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        bool allowEmpty,
        out string value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        string? text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } js => js.GetString(),
            _ => null
        };

        if (text is null)
        {
            value = string.Empty;
            return false;
        }

        var trimmed = text.Trim();
        if (!allowEmpty && trimmed.Length == 0)
        {
            value = string.Empty;
            return false;
        }

        value = trimmed;
        return true;
    }

    internal static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        if (raw is bool b)
        {
            value = b;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } jb)
        {
            value = jb.GetBoolean();
            return true;
        }

        var text = raw is string s
            ? s
            : raw is JsonElement { ValueKind: JsonValueKind.String } js
                ? js.GetString()
                : null;
        if (text is null || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return bool.TryParse(text.Trim(), out value);
    }

    internal static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        double candidate;
        switch (raw)
        {
            case double d:
                candidate = d;
                break;
            case float f:
                candidate = f;
                break;
            case int i:
                candidate = i;
                break;
            case long l:
                candidate = l;
                break;
            case decimal dec:
                candidate = (double)dec;
                break;
            case JsonElement { ValueKind: JsonValueKind.Number } jn when jn.TryGetDouble(out var jd):
                candidate = jd;
                break;
            case string s when TryParseStrictDouble(s, out var sd):
                candidate = sd;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } js when TryParseStrictDouble(js.GetString(), out var jsd):
                candidate = jsd;
                break;
            default:
                value = default;
                return false;
        }

        if (!double.IsFinite(candidate))
        {
            value = default;
            return false;
        }

        value = NormalizeZero(candidate);
        return true;
    }

    internal static bool TryParseStrictDouble(string? text, out double value)
    {
        value = 0.0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Contains(','))
        {
            return false;
        }

        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
            !double.IsFinite(parsed))
        {
            return false;
        }

        value = NormalizeZero(parsed);
        return true;
    }

    internal static bool TryReadNonEmptyString(object? value, out string text)
    {
        text = value switch
        {
            null => string.Empty,
            string raw => raw.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString()?.Trim() ?? string.Empty,
            JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } element => element.ToString().Trim(),
            _ => value.ToString()?.Trim() ?? string.Empty
        };

        return !string.IsNullOrWhiteSpace(text);
    }

    internal static bool TryAppendInputPoints(
        object rawPoints,
        ICollection<ManagedPoint3D> output,
        out string error)
    {
        error = string.Empty;

        if (rawPoints is IEnumerable<Position> positions)
        {
            foreach (var position in positions)
            {
                if (!double.IsFinite(position.X) || !double.IsFinite(position.Y))
                {
                    return Fail("Point coordinates must be finite.", out error);
                }

                output.Add(new ManagedPoint3D(position.X, position.Y, 0.0));
            }

            return true;
        }

        if (rawPoints is IEnumerable<ManagedPoint3D> managed3D)
        {
            foreach (var point in managed3D)
            {
                if (!IsFinite(point))
                {
                    return Fail("Point coordinates must be finite.", out error);
                }

                output.Add(point);
            }

            return true;
        }

        if (rawPoints is IEnumerable<ManagedPoint2D> managed2D)
        {
            foreach (var point in managed2D)
            {
                if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
                {
                    return Fail("Point coordinates must be finite.", out error);
                }

                output.Add(new ManagedPoint3D(point.X, point.Y, 0.0));
            }

            return true;
        }

        if (rawPoints is string json && !string.IsNullOrWhiteSpace(json))
        {
            return TryAppendPointsFromJson(json, output, out error);
        }

        if (rawPoints is JsonElement jsonElement)
        {
            switch (jsonElement.ValueKind)
            {
                case JsonValueKind.String:
                {
                    var text = jsonElement.GetString();
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        return Fail("Points JSON string cannot be empty.", out error);
                    }

                    return TryAppendPointsFromJson(text, output, out error);
                }
                case JsonValueKind.Array:
                {
                    var index = 0;
                    foreach (var item in jsonElement.EnumerateArray())
                    {
                        if (!TryAppendPointFromJsonElement(item, output, out error))
                        {
                            error = $"Points[{index}]: {error}";
                            return false;
                        }

                        index++;
                    }

                    return true;
                }
                case JsonValueKind.Object:
                    return TryAppendPointFromJsonElement(jsonElement, output, out error);
                default:
                    return Fail($"Unsupported Points JsonElement kind: {jsonElement.ValueKind}.", out error);
            }
        }

        if (rawPoints is IEnumerable enumerable)
        {
            var index = 0;
            foreach (var item in enumerable)
            {
                if (!TryAppendPointObject(item, output, out error))
                {
                    error = $"Points[{index}]: {error}";
                    return false;
                }

                index++;
            }

            return true;
        }

        error = $"Unsupported Points input type: {rawPoints.GetType().Name}.";
        return false;
    }

    internal static bool TryAppendPointObject(object? item, ICollection<ManagedPoint3D> output, out string error)
    {
        error = string.Empty;
        switch (item)
        {
            case Position pos:
                return TryAppendPointFromScalars(pos.X, pos.Y, null, output, out error);
            case ManagedPoint3D p3d:
                return TryAppendPointFromScalars(p3d.X, p3d.Y, p3d.Z, output, out error);
            case ManagedPoint2D p2d:
                return TryAppendPointFromScalars(p2d.X, p2d.Y, null, output, out error);
            case JsonElement element:
                return TryAppendPointFromJsonElement(element, output, out error);
            case IDictionary<string, object> dictionary:
                return TryAppendPointFromDictionary(dictionary, output, out error);
            case IDictionary nonGenericDictionary:
                return TryAppendPointFromNonGenericDictionary(nonGenericDictionary, output, out error);
            case null:
                return Fail("Point item is null.", out error);
        }

        if (item is IEnumerable numericTuple && item is not string)
        {
            var values = new List<double>();
            var index = 0;
            foreach (var coordinate in numericTuple)
            {
                if (coordinate is null)
                {
                    return Fail($"Point coordinate [{index}] cannot be null.", out error);
                }

                if (!TryConvertCoordinate(coordinate, out var coordValue, out var coordError))
                {
                    return Fail($"Point coordinate [{index}] {coordError}", out error);
                }

                values.Add(coordValue);
                index++;
            }

            if (values.Count < 2)
            {
                return Fail("Point numeric sequence must contain at least X and Y.", out error);
            }

            return TryAppendPointFromScalars(
                values[0],
                values[1],
                values.Count >= 3 ? values[2] : null,
                output,
                out error);
        }

        var type = item.GetType();
        var hasX = TryGetMemberValue(type, item, "X", out var x);
        var hasY = TryGetMemberValue(type, item, "Y", out var y);
        var hasZ = TryGetMemberValue(type, item, "Z", out var z);
        if (!hasX || !hasY || x is null || y is null)
        {
            return Fail($"Unsupported point item type '{type.Name}'.", out error);
        }

        return TryAppendPointFromScalars(x, y, hasZ ? z : null, output, out error);
    }

    private static bool TryGetMemberValue(Type type, object instance, string memberName, out object? value)
    {
        const BindingFlags exactFlags = BindingFlags.Instance | BindingFlags.Public;
        const BindingFlags ignoreCaseFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase;

        try
        {
            var property = type.GetProperty(memberName, exactFlags) ?? type.GetProperty(memberName, ignoreCaseFlags);
            if (property != null && property.GetIndexParameters().Length == 0 && property.CanRead)
            {
                value = property.GetValue(instance);
                return true;
            }
        }
        catch (AmbiguousMatchException)
        {
            value = null;
            return false;
        }

        try
        {
            var field = type.GetField(memberName, exactFlags) ?? type.GetField(memberName, ignoreCaseFlags);
            if (field != null)
            {
                value = field.GetValue(instance);
                return true;
            }
        }
        catch (AmbiguousMatchException)
        {
            value = null;
            return false;
        }

        value = null;
        return false;
    }

    private static bool TryAppendPointFromDictionary(
        IDictionary<string, object> dictionary,
        ICollection<ManagedPoint3D> output,
        out string error)
    {
        error = string.Empty;
        var x = TryGetDictionaryValue(dictionary, "X", out var rawX) ? rawX : null;
        var y = TryGetDictionaryValue(dictionary, "Y", out var rawY) ? rawY : null;
        var z = TryGetDictionaryValue(dictionary, "Z", out var rawZ) ? rawZ : null;
        if (x is null || y is null)
        {
            return Fail("Point object must contain X and Y.", out error);
        }

        return TryAppendPointFromScalars(x, y, z, output, out error);
    }

    private static bool TryAppendPointFromNonGenericDictionary(
        IDictionary dictionary,
        ICollection<ManagedPoint3D> output,
        out string error)
    {
        error = string.Empty;
        object? x = null;
        object? y = null;
        object? z = null;
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is not string key)
            {
                continue;
            }

            if (key.Equals("X", StringComparison.OrdinalIgnoreCase))
            {
                x = entry.Value;
            }
            else if (key.Equals("Y", StringComparison.OrdinalIgnoreCase))
            {
                y = entry.Value;
            }
            else if (key.Equals("Z", StringComparison.OrdinalIgnoreCase))
            {
                z = entry.Value;
            }
        }

        if (x is null || y is null)
        {
            return Fail("Point object must contain X and Y.", out error);
        }

        return TryAppendPointFromScalars(x, y, z, output, out error);
    }

    private static bool TryGetDictionaryValue(IDictionary<string, object> dictionary, string key, out object? value)
    {
        foreach (var pair in dictionary)
        {
            if (pair.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryAppendPointFromScalars(
        object rawX,
        object rawY,
        object? rawZ,
        ICollection<ManagedPoint3D> output,
        out string error)
    {
        if (!TryConvertCoordinate(rawX, out var x, out var xError))
        {
            return Fail($"X {xError}", out error);
        }

        if (!TryConvertCoordinate(rawY, out var y, out var yError))
        {
            return Fail($"Y {yError}", out error);
        }

        var z = 0.0;
        if (rawZ is not null && !TryConvertCoordinate(rawZ, out z, out var zError))
        {
            return Fail($"Z {zError}", out error);
        }

        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
        {
            return Fail("Point coordinates must be finite.", out error);
        }

        output.Add(new ManagedPoint3D(x, y, z));
        error = string.Empty;
        return true;
    }

    private static bool TryConvertCoordinate(object raw, out double value, out string error)
    {
        value = 0.0;
        error = string.Empty;

        if (raw is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Number)
            {
                value = element.GetDouble();
                return double.IsFinite(value) || Fail("must be finite.", out error);
            }

            if (element.ValueKind == JsonValueKind.String && TryParseStrictDouble(element.GetString(), out var parsed))
            {
                value = parsed;
                return true;
            }

            return Fail("must be a valid number.", out error);
        }

        if (raw is string str)
        {
            if (TryParseStrictDouble(str, out var parsed))
            {
                value = parsed;
                return true;
            }

            return Fail("must be a valid finite number.", out error);
        }

        if (raw is bool or char)
        {
            return Fail("must be numeric (boolean/character values are not allowed).", out error);
        }

        try
        {
            value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            return double.IsFinite(value) || Fail("must be finite.", out error);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return Fail($"must be numeric: {ex.Message}", out error);
        }
    }

    private static bool TryAppendPointFromJsonElement(
        JsonElement item,
        ICollection<ManagedPoint3D> output,
        out string error)
    {
        error = string.Empty;
        if (item.ValueKind == JsonValueKind.Array)
        {
            var values = new List<double>();
            foreach (var coordinate in item.EnumerateArray())
            {
                if (coordinate.ValueKind != JsonValueKind.Number)
                {
                    return Fail("Point array coordinates must be numbers.", out error);
                }

                var d = coordinate.GetDouble();
                if (!double.IsFinite(d))
                {
                    return Fail("Point coordinates must be finite.", out error);
                }

                values.Add(d);
            }

            if (values.Count < 2)
            {
                return Fail("Point array must contain at least X and Y.", out error);
            }

            return TryAppendPointFromScalars(
                values[0],
                values[1],
                values.Count >= 3 ? values[2] : null,
                output,
                out error);
        }

        if (item.ValueKind != JsonValueKind.Object)
        {
            return Fail("Point item must be an object.", out error);
        }

        if (!TryReadNumberAny(item, ["X", "Item0"], required: true, out var x, out var xError))
        {
            return Fail($"X {xError}", out error);
        }

        if (!TryReadNumberAny(item, ["Y", "Item1"], required: true, out var y, out var yError))
        {
            return Fail($"Y {yError}", out error);
        }

        if (!TryReadNumberAny(item, ["Z", "Item2"], required: false, out var z, out var zError))
        {
            return Fail($"Z {zError}", out error);
        }

        output.Add(new ManagedPoint3D(x, y, z));
        return true;
    }

    private static bool TryAppendPointsFromJson(string json, ICollection<ManagedPoint3D> output, out string error)
    {
        error = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Fail("Points JSON must be an array of point objects.", out error);
            }

            var index = 0;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object && item.ValueKind != JsonValueKind.Array)
                {
                    return Fail($"Points[{index}] must be an object.", out error);
                }

                if (!TryAppendPointFromJsonElement(item, output, out var itemError))
                {
                    return Fail($"Points[{index}]: {itemError}", out error);
                }

                index++;
            }

            if (index == 0)
            {
                return Fail("Points JSON must contain at least one point.", out error);
            }

            return true;
        }
        catch (JsonException ex)
        {
            return Fail($"Invalid Points JSON: {ex.Message}", out error);
        }
    }

    private static bool TryReadNumber(
        JsonElement obj,
        string name,
        bool required,
        out double value,
        out string error)
    {
        value = 0;
        error = string.Empty;
        foreach (var property in obj.EnumerateObject())
        {
            if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Number)
            {
                var parsed = property.Value.GetDouble();
                if (!double.IsFinite(parsed))
                {
                    return Fail("must be finite.", out error);
                }

                value = parsed;
                return true;
            }

            if (property.Value.ValueKind == JsonValueKind.String && TryParseStrictDouble(property.Value.GetString(), out var fromString))
            {
                value = fromString;
                return true;
            }

            return Fail("must be a valid number.", out error);
        }

        if (required)
        {
            return Fail("is required.", out error);
        }

        return true;
    }

    private static bool TryReadNumberAny(
        JsonElement obj,
        IReadOnlyList<string> names,
        bool required,
        out double value,
        out string error)
    {
        foreach (var name in names)
        {
            if (TryReadNumber(obj, name, required: true, out value, out error))
            {
                return true;
            }

            if (!error.Contains("is required", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        value = 0;
        error = required
            ? $"is required; expected one of {string.Join("/", names)}."
            : string.Empty;
        return !required;
    }

    internal static bool IsSupportedPlanarKind(CalibrationKindV2 kind) =>
        kind == CalibrationKindV2.PlanarTransform2D || kind == CalibrationKindV2.RigidTransform2D;

    internal static bool IsValidBrownConradyCoeffLength(int length) =>
        BrownConradyCoefficientLengths.Contains(length);

    internal static bool TryValidateCalibrationBundleJson(string? json, out CalibrationBundleV2 bundle, out string error)
    {
        bundle = new CalibrationBundleV2();
        if (!CalibrationBundleV2Json.TryDeserialize(json ?? string.Empty, out var parsed, out error))
        {
            error = $"Invalid CalibrationBundleV2: {error}";
            return false;
        }

        if (!CalibrationBundleV2Json.TryRequireAccepted(parsed, out error))
        {
            return false;
        }

        bundle = parsed;
        return true;
    }

    internal static bool IsFiniteMatrix(double[][]? matrix)
    {
        if (matrix is null || matrix.Length == 0)
        {
            return false;
        }

        foreach (var row in matrix)
        {
            if (row is null || row.Length == 0)
            {
                return false;
            }

            foreach (var value in row)
            {
                if (!double.IsFinite(value))
                {
                    return false;
                }
            }
        }

        return true;
    }

    internal static bool IsFiniteVector(double[]? vector)
    {
        if (vector is null)
        {
            return false;
        }

        foreach (var value in vector)
        {
            if (!double.IsFinite(value))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsFinite(ManagedPoint3D point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);

    internal static double[][] CloneMatrix(double[][] source)
    {
        var clone = new double[source.Length][];
        for (var i = 0; i < source.Length; i++)
        {
            clone[i] = source[i].ToArray();
        }

        return clone;
    }

    internal static bool TryInvert4x4(double[][] matrix, out double[][] inverse)
    {
        inverse = Array.Empty<double[]>();
        if (!CalibrationBundleV2Json.HasMatrix(matrix, 4, 4) || !IsFiniteMatrix(matrix))
        {
            return false;
        }

        const int n = 4;
        var aug = new double[n, 2 * n];
        for (var r = 0; r < n; r++)
        {
            for (var c = 0; c < n; c++)
            {
                aug[r, c] = matrix[r][c];
                aug[r, c + n] = r == c ? 1.0 : 0.0;
            }
        }

        for (var col = 0; col < n; col++)
        {
            var pivotRow = col;
            var maxAbs = Math.Abs(aug[col, col]);
            for (var r = col + 1; r < n; r++)
            {
                var candidate = Math.Abs(aug[r, col]);
                if (candidate > maxAbs)
                {
                    maxAbs = candidate;
                    pivotRow = r;
                }
            }

            if (maxAbs <= Epsilon || !double.IsFinite(maxAbs))
            {
                return false;
            }

            if (pivotRow != col)
            {
                for (var c = 0; c < 2 * n; c++)
                {
                    (aug[col, c], aug[pivotRow, c]) = (aug[pivotRow, c], aug[col, c]);
                }
            }

            var pivot = aug[col, col];
            for (var c = 0; c < 2 * n; c++)
            {
                aug[col, c] /= pivot;
            }

            for (var r = 0; r < n; r++)
            {
                if (r == col)
                {
                    continue;
                }

                var factor = aug[r, col];
                for (var c = 0; c < 2 * n; c++)
                {
                    aug[r, c] -= factor * aug[col, c];
                }
            }
        }

        var result = new double[n][];
        for (var r = 0; r < n; r++)
        {
            var row = new double[n];
            for (var c = 0; c < n; c++)
            {
                var val = aug[r, c + n];
                if (!double.IsFinite(val))
                {
                    return false;
                }

                row[c] = val;
            }

            result[r] = row;
        }

        inverse = result;
        return true;
    }

    internal static ManagedPoint3D TransformPoint(double[][] matrix, ManagedPoint3D point)
    {
        var x = matrix[0][0] * point.X + matrix[0][1] * point.Y + matrix[0][2] * point.Z + matrix[0][3];
        var y = matrix[1][0] * point.X + matrix[1][1] * point.Y + matrix[1][2] * point.Z + matrix[1][3];
        var z = matrix[2][0] * point.X + matrix[2][1] * point.Y + matrix[2][2] * point.Z + matrix[2][3];
        var w = matrix[3][0] * point.X + matrix[3][1] * point.Y + matrix[3][2] * point.Z + matrix[3][3];
        if (Math.Abs(w) <= Epsilon)
        {
            return new ManagedPoint3D(double.NaN, double.NaN, double.NaN);
        }

        return new ManagedPoint3D(x / w, y / w, z / w);
    }

    internal static ManagedPoint3D TransformDirection(double[][] matrix, ManagedPoint3D direction)
    {
        var x = matrix[0][0] * direction.X + matrix[0][1] * direction.Y + matrix[0][2] * direction.Z;
        var y = matrix[1][0] * direction.X + matrix[1][1] * direction.Y + matrix[1][2] * direction.Z;
        var z = matrix[2][0] * direction.X + matrix[2][1] * direction.Y + matrix[2][2] * direction.Z;
        return Normalize(new ManagedPoint3D(x, y, z));
    }

    internal static ManagedPoint3D Normalize(ManagedPoint3D vector)
    {
        var norm = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y + vector.Z * vector.Z);
        if (norm <= Epsilon)
        {
            return new ManagedPoint3D(double.NaN, double.NaN, double.NaN);
        }

        return new ManagedPoint3D(vector.X / norm, vector.Y / norm, vector.Z / norm);
    }

    internal static bool TryIntersectRayWithWorldPlane(
        double[][] cameraToWorld,
        double normalizedX,
        double normalizedY,
        double worldPlaneZ,
        out ManagedPoint3D worldPoint,
        out string error)
    {
        worldPoint = default;
        error = string.Empty;

        var rayCamera = Normalize(new ManagedPoint3D(normalizedX, normalizedY, 1.0));
        var rayWorld = TransformDirection(cameraToWorld, rayCamera);
        if (Math.Abs(rayWorld.Z) <= Epsilon)
        {
            return Fail("Ray is parallel to the target world plane.", out error);
        }

        var cameraCenter = TransformPoint(cameraToWorld, new ManagedPoint3D(0.0, 0.0, 0.0));
        var scale = (worldPlaneZ - cameraCenter.Z) / rayWorld.Z;
        if (!double.IsFinite(scale))
        {
            return Fail("Ray-plane intersection scale is not finite.", out error);
        }

        if (scale <= Epsilon)
        {
            return Fail("Ray-plane intersection is behind the camera or too close to be numerically stable.", out error);
        }

        worldPoint = new ManagedPoint3D(
            cameraCenter.X + scale * rayWorld.X,
            cameraCenter.Y + scale * rayWorld.Y,
            worldPlaneZ);

        if (!IsFinite(worldPoint))
        {
            return Fail("Computed world point is not finite.", out error);
        }

        return true;
    }

    internal static double ComputePercentile(IReadOnlyList<double> values, double percentile)
    {
        if (values.Count == 0)
        {
            return 0.0;
        }

        var ordered = values.OrderBy(static value => value).ToArray();
        if (ordered.Length == 1)
        {
            return ordered[0];
        }

        var position = Math.Clamp(percentile, 0.0, 1.0) * (ordered.Length - 1);
        var lower = (int)Math.Floor(position);
        var upper = (int)Math.Ceiling(position);
        if (lower == upper)
        {
            return ordered[lower];
        }

        var ratio = position - lower;
        return ordered[lower] * (1.0 - ratio) + ordered[upper] * ratio;
    }

    internal static double Distance2D(double x1, double y1, double x2, double y2)
    {
        var dx = x1 - x2;
        var dy = y1 - y2;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    internal static bool MatricesEqual(double[][] left, double[][] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var row = 0; row < left.Length; row++)
        {
            if (left[row].Length != right[row].Length)
            {
                return false;
            }

            for (var column = 0; column < left[row].Length; column++)
            {
                if (Math.Abs(left[row][column] - right[row][column]) > Epsilon)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    private static double NormalizeZero(double value) => value == 0.0 ? 0.0 : value;
}

public sealed class PixelToWorldTransformImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [PixelToWorldTransformCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Optional visualization background image is safely converted to CV_8UC3 canvas before rendering markers and coordinate labels.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Visualization output is CV_8UC3 BGR canvas; input coordinate transform math is independent of image depth.",
            "Preserve admitted source numeric domain during visualization normalization without implicit depth scaling on non-floating inputs.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for pixel-to-world visualization canvas.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Visualization canvas conversion does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            ["CV_8U"],
            "Optional background Image port admits CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with 1, 3, or 4 channels and safely renders a CV_8UC3 visualization canvas.",
            "None",
            "Visualization output is always CV_8UC3; omitted Image falls back to a 640x480 CV_8UC3 canvas.",
            "Floating-point inputs (CV_32F, CV_64F) reject NaN and Infinity pixels.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
