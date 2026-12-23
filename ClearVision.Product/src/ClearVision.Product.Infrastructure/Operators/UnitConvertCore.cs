using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

/// <summary>
/// 单位换算纯托管核心（零外部依赖）。
/// </summary>
public static class UnitConvertCore
{
    public const string ValuePortName = "Value";
    public const string PixelSizePortName = "PixelSize";

    public const string FromUnitParamName = "FromUnit";
    public const string ToUnitParamName = "ToUnit";
    public const string ScaleParamName = "Scale";
    public const string UseCalibrationParamName = "UseCalibration";

    public const string DefaultFromUnit = "Pixel";
    public const string DefaultToUnit = "mm";
    public const double DefaultScale = 1.0;

    private static readonly string[] DeclaredInputPorts = [ValuePortName, PixelSizePortName];

    /// <summary>
    /// 仅对声明的输入端口（Value、PixelSize）执行大小写不敏感原位归一化与重复键冲突拦截；
    /// 保留全部未识别扩展键（兼容 FlowExecutionService 参数注入）。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var renames = new List<(string OldKey, string CanonicalKey, object Value)>();

        foreach (var canonical in DeclaredInputPorts)
        {
            string? matchedKey = null;
            object? matchedValue = null;

            foreach (var kvp in inputs)
            {
                if (!string.Equals(kvp.Key, canonical, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (matchedKey is not null)
                {
                    error = $"输入字典中存在大小写重复冲突的端口键 '{canonical}'（'{matchedKey}' 与 '{kvp.Key}'）。";
                    return false;
                }

                matchedKey = kvp.Key;
                matchedValue = kvp.Value;
            }

            if (matchedKey is not null && !string.Equals(matchedKey, canonical, StringComparison.Ordinal))
            {
                renames.Add((matchedKey, canonical, matchedValue!));
            }
        }

        foreach (var (oldKey, canonicalKey, value) in renames)
        {
            inputs.Remove(oldKey);
            inputs[canonicalKey] = value;
        }

        return true;
    }

    public static bool TryParseParameters(Operator? @operator, out UnitConvertParameters parameters, out string error)
    {
        parameters = default;
        error = string.Empty;

        if (@operator is null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        var fromUnit = NormalizeUnit(GetStringParameter(@operator, FromUnitParamName, DefaultFromUnit));
        var toUnit = NormalizeUnit(GetStringParameter(@operator, ToUnitParamName, DefaultToUnit));

        if (!IsSupportedUnit(fromUnit) || !IsSupportedUnit(toUnit))
        {
            error = "FromUnit/ToUnit must be Pixel/mm/um/inch";
            return false;
        }

        if (!TryGetFinitePositiveDoubleParameter(@operator, ScaleParamName, DefaultScale, out var scale))
        {
            error = "Scale must be a finite number greater than 0.";
            return false;
        }

        if (!TryGetBoolParameter(@operator, UseCalibrationParamName, false, out var useCalibration))
        {
            error = "UseCalibration must be a valid boolean value.";
            return false;
        }

        parameters = new UnitConvertParameters(fromUnit, toUnit, scale, useCalibration);
        return true;
    }

    public static ValidationResult ValidateParameters(Operator? @operator)
    {
        return TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static bool TryConvert(
        double value,
        in UnitConvertParameters parameters,
        bool hasPixelSizeInput,
        double pixelSizeInput,
        out UnitConvertResult result,
        out string error)
    {
        result = default;
        error = string.Empty;

        if (!double.IsFinite(value))
        {
            error = "Input 'Value' must be a finite number.";
            return false;
        }

        var pixelSize = 0.0;
        if (parameters.UseCalibration)
        {
            if (!hasPixelSizeInput || !IsPositiveFinite(pixelSizeInput))
            {
                error = "UseCalibration=true requires finite 'PixelSize' input greater than 0.";
                return false;
            }

            pixelSize = pixelSizeInput;
        }

        var requiresPixelSize = parameters.FromUnit == "pixel" || parameters.ToUnit == "pixel";
        if (requiresPixelSize)
        {
            if (!parameters.UseCalibration)
            {
                pixelSize = parameters.Scale;
            }

            if (!IsPositiveFinite(pixelSize))
            {
                error = "Pixel size must be a finite number greater than 0.";
                return false;
            }
        }

        var mmValue = ConvertToMillimeter(value, parameters.FromUnit, pixelSize);
        var converted = ConvertFromMillimeter(mmValue, parameters.ToUnit, pixelSize);

        if (!double.IsFinite(mmValue) || !double.IsFinite(converted))
        {
            error = "Conversion result must be finite.";
            return false;
        }

        result = new UnitConvertResult(converted, ToDisplayUnit(parameters.ToUnit), requiresPixelSize, pixelSize);
        return true;
    }

    /// <summary>
    /// 严格双精度解析：严禁接受 bool，严禁 NumberStyles.Any / AllowThousands / Convert.ToDouble 兜底。
    /// </summary>
    private static object? UnwrapJsonScalar(object? raw)
    {
        if (raw is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<JsonElement>(out var wrappedElement))
            {
                raw = wrappedElement;
            }
            else if (jsonValue.TryGetValue<bool>(out var jb))
            {
                return jb;
            }
            else if (jsonValue.TryGetValue<double>(out var jd))
            {
                return jd;
            }
            else if (jsonValue.TryGetValue<float>(out var jf))
            {
                return jf;
            }
            else if (jsonValue.TryGetValue<decimal>(out var jm))
            {
                return jm;
            }
            else if (jsonValue.TryGetValue<int>(out var ji))
            {
                return ji;
            }
            else if (jsonValue.TryGetValue<long>(out var jl))
            {
                return jl;
            }
            else if (jsonValue.TryGetValue<uint>(out var jui))
            {
                return jui;
            }
            else if (jsonValue.TryGetValue<ulong>(out var jul))
            {
                return jul;
            }
            else if (jsonValue.TryGetValue<short>(out var jsh))
            {
                return jsh;
            }
            else if (jsonValue.TryGetValue<ushort>(out var jush))
            {
                return jush;
            }
            else if (jsonValue.TryGetValue<byte>(out var jby))
            {
                return jby;
            }
            else if (jsonValue.TryGetValue<sbyte>(out var jsb))
            {
                return jsb;
            }
            else if (jsonValue.TryGetValue<string>(out var js))
            {
                return js;
            }
            else
            {
                return raw;
            }
        }

        if (raw is JsonElement je)
        {
            return je.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => je.GetString(),
                JsonValueKind.Number when je.TryGetInt64(out var l) => l is >= int.MinValue and <= int.MaxValue ? (int)l : l,
                JsonValueKind.Number when je.TryGetDouble(out var d) => d,
                JsonValueKind.Number => je.GetRawText(),
                _ => raw
            };
        }

        return raw;
    }

    public static bool TryConvertStrictDouble(object? raw, out double value)
    {
        value = 0.0;
        raw = UnwrapJsonScalar(raw);
        if (raw is null)
        {
            return false;
        }

        switch (raw)
        {
            case bool:
                return false;
            case double d:
                value = d;
                return true;
            case float f:
                value = f;
                return true;
            case decimal m:
                value = (double)m;
                return true;
            case int i:
                value = i;
                return true;
            case uint ui:
                value = ui;
                return true;
            case short s:
                value = s;
                return true;
            case ushort us:
                value = us;
                return true;
            case byte b:
                value = b;
                return true;
            case sbyte sb:
                value = sb;
                return true;
            case long l:
                value = l;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case string str:
                return double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }

    public static bool TryGetInputDouble(IReadOnlyDictionary<string, object>? inputs, string key, out double value)
    {
        value = 0.0;
        if (inputs is null || !inputs.TryGetValue(key, out var raw) || raw is null)
        {
            return false;
        }

        return TryConvertStrictDouble(raw, out value);
    }

    public static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0.0;

    public static string NormalizeUnit(string unit)
    {
        var normalized = unit.Trim().ToLowerInvariant();
        return normalized switch
        {
            "px" => "pixel",
            "μm" => "um",
            _ => normalized
        };
    }

    public static bool IsSupportedUnit(string unit) => unit is "pixel" or "mm" or "um" or "inch";

    public static double ConvertToMillimeter(double value, string fromUnit, double pixelSize) =>
        fromUnit switch
        {
            "pixel" => value * pixelSize,
            "mm" => value,
            "um" => value / 1000.0,
            "inch" => value * 25.4,
            _ => value
        };

    public static double ConvertFromMillimeter(double mmValue, string toUnit, double pixelSize) =>
        toUnit switch
        {
            "pixel" => mmValue / pixelSize,
            "mm" => mmValue,
            "um" => mmValue * 1000.0,
            "inch" => mmValue / 25.4,
            _ => mmValue
        };

    public static string ToDisplayUnit(string unit) =>
        unit switch
        {
            "pixel" => "px",
            _ => unit
        };

    private static bool TryGetFinitePositiveDoubleParameter(Operator @operator, string name, double defaultValue, out double value)
    {
        value = defaultValue;
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (parameter is null)
        {
            return true;
        }

        var raw = parameter.GetValue();
        if (raw is null)
        {
            return true;
        }

        return TryConvertStrictDouble(raw, out value) && IsPositiveFinite(value);
    }

    private static string GetStringParameter(Operator @operator, string name, string defaultValue)
    {
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        return parameter?.GetValue()?.ToString() ?? defaultValue;
    }

    private static bool TryGetBoolParameter(Operator @operator, string name, bool defaultValue, out bool value)
    {
        value = defaultValue;
        var parameter = @operator.Parameters.FirstOrDefault(
            p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        if (parameter?.GetValue() is not { } raw)
        {
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string s when bool.TryParse(s.Trim(), out var parsed):
                value = parsed;
                return true;
            case string s when s.Trim() == "1":
                value = true;
                return true;
            case string s when s.Trim() == "0":
                value = false;
                return true;
            case System.Text.Json.JsonElement je when je.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False:
                value = je.GetBoolean();
                return true;
            default:
                return false;
        }
    }
}

public readonly record struct UnitConvertParameters(
    string FromUnit,
    string ToUnit,
    double Scale,
    bool UseCalibration);

public readonly record struct UnitConvertResult(
    double Result,
    string DisplayUnit,
    bool UsedPixelSizeFlag,
    double UsedPixelSize);
