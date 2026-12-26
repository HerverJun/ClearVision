// SpatialFilterCore.cs
// 空域滤波纯托管核心逻辑（零 OpenCvSharp 依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Core.Operators;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum SpatialFilterMode
{
    Gaussian = 0,
    Mean = 1,
    Median = 2,
    Bilateral = 3
}

internal sealed record SpatialFilterSettings(
    SpatialFilterMode Mode,
    int KernelSize = 5,
    double SigmaX = 1.0,
    double SigmaY = 0.0,
    int BorderType = 4,
    int Diameter = 9,
    double SigmaColor = 75.0,
    double SigmaSpace = 75.0);

internal sealed record SpatialFilterAppliedSettings(
    SpatialFilterMode Mode,
    int KernelSize,
    double SigmaX,
    double SigmaY,
    int BorderType,
    int Diameter,
    double SigmaColor,
    double SigmaSpace);

/// <summary>
/// 空域滤波算子组共享的纯托管参数校验、端口归一化与模式解析核心（零 OpenCvSharp 依赖）。
/// </summary>
internal static class SpatialFilterCore
{
    public const string ImagePortName = "Image";

    public const int DefaultKernelSize = 5;
    public const double DefaultSigmaX = 1.0;
    public const double DefaultSigmaY = 0.0;
    public const int DefaultBorderType = 4;
    public const int DefaultDiameter = 9;
    public const double DefaultSigmaColor = 75.0;
    public const double DefaultSigmaSpace = 75.0;
    public const double MinSigmaColor = 0.001;
    public const double MaxSigmaColor = 255.0;
    public const double MinSigmaSpace = 1.0;
    public const double MaxSigmaSpace = 255.0;

    /// <summary>
    /// 原位归一化声明的输入图像端口（大小写不敏感匹配到 "Image"），
    /// 若存在多个仅大小写不同的冲突键则返回失败；未识别的扩展键予以保留不报错。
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
            if (!string.Equals(key, ImagePortName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey != null)
            {
                error = $"输入端口存在大小写冲突：同时包含 \"{matchedKey}\" 与 \"{key}\"，请仅保留 \"{ImagePortName}\"。";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey != null && !string.Equals(matchedKey, ImagePortName, StringComparison.Ordinal))
        {
            var value = inputs[matchedKey];
            inputs.Remove(matchedKey);
            inputs[ImagePortName] = value;
        }

        return true;
    }

    public static bool TryParseMode(string? raw, out SpatialFilterMode mode)
    {
        mode = SpatialFilterMode.Gaussian;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var normalized = StripEnumOptionLabel(raw);
        if (string.IsNullOrEmpty(normalized) ||
            normalized.Equals("Gaussian", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (normalized.Equals("Mean", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("Box", StringComparison.OrdinalIgnoreCase))
        {
            mode = SpatialFilterMode.Mean;
            return true;
        }

        if (normalized.Equals("Median", StringComparison.OrdinalIgnoreCase))
        {
            mode = SpatialFilterMode.Median;
            return true;
        }

        if (normalized.Equals("Bilateral", StringComparison.OrdinalIgnoreCase))
        {
            mode = SpatialFilterMode.Bilateral;
            return true;
        }

        return false;
    }

    private static string StripEnumOptionLabel(string raw)
    {
        var trimmed = raw.Trim();
        var pipeIdx = trimmed.IndexOf('|', StringComparison.Ordinal);
        return pipeIdx >= 0 ? trimmed[..pipeIdx].Trim() : trimmed;
    }

    public static bool TryValidate(SpatialFilterSettings settings, out string error)
    {
        error = string.Empty;

        if (settings.Mode != SpatialFilterMode.Median &&
            settings.BorderType is not 0 and not 1 and not 2 and not 4)
        {
            error = "边界类型(BorderType)仅支持常量填充(0)、边缘复制(1)、镜像反射(2)或默认反射(4)。";
            return false;
        }

        if (settings.Mode is SpatialFilterMode.Gaussian or SpatialFilterMode.Median)
        {
            if (settings.KernelSize is < 1 or > 31)
            {
                error = "核大小必须在 1-31 之间";
                return false;
            }
        }
        else if (settings.Mode == SpatialFilterMode.Mean && settings.KernelSize is < 1 or > 63)
        {
            error = "均值滤波核大小(KernelSize)必须在 1-63 之间。";
            return false;
        }

        if (settings.Mode == SpatialFilterMode.Gaussian)
        {
            if (!double.IsFinite(settings.SigmaX) || settings.SigmaX < 0.1 || settings.SigmaX > 10.0)
            {
                error = "SigmaX 必须是 0.1-10.0 之间的有限数值。";
                return false;
            }

            if (!double.IsFinite(settings.SigmaY) || settings.SigmaY < 0.0 || settings.SigmaY > 10.0)
            {
                error = "SigmaY 必须是 0.0-10.0 之间的有限数值。";
                return false;
            }
        }

        if (settings.Mode == SpatialFilterMode.Bilateral)
        {
            if (settings.Diameter is < 1 or > 25)
            {
                error = "双边直径(Diameter)必须在 1-25 之间。";
                return false;
            }

            if (!double.IsFinite(settings.SigmaColor) || settings.SigmaColor < MinSigmaColor || settings.SigmaColor > MaxSigmaColor)
            {
                error = "双边色彩Sigma(SigmaColor)必须是 0.001-255.0 之间的有限数值。";
                return false;
            }

            if (!double.IsFinite(settings.SigmaSpace) || settings.SigmaSpace < MinSigmaSpace || settings.SigmaSpace > MaxSigmaSpace)
            {
                error = "双边空间Sigma(SigmaSpace)必须是 1.0-255.0 之间的有限数值。";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 从算子实例无钳制解析并校验当前模式生效的空域滤波配置，保证 ValidateParameters 与 ExecuteCoreAsync 完全一致。
    /// </summary>
    public static bool TryBuildAndValidateSettings(
        Operator? @operator,
        SpatialFilterMode? fixedMode,
        out SpatialFilterSettings settings,
        out string error)
    {
        settings = new SpatialFilterSettings(fixedMode ?? SpatialFilterMode.Gaussian);
        if (@operator == null)
        {
            error = "算子实例不能为空。";
            return false;
        }

        SpatialFilterMode mode;
        if (fixedMode.HasValue)
        {
            mode = fixedMode.Value;
        }
        else
        {
            if (!TryReadStringParam(@operator, "FilterMode", "Gaussian", out var modeRaw, out error))
            {
                return false;
            }

            if (!TryParseMode(modeRaw, out mode))
            {
                error = "滤波模式(FilterMode)仅支持 Gaussian、Mean、Box、Median 或 Bilateral。";
                return false;
            }
        }

        int kernelSize = DefaultKernelSize;
        double sigmaX = DefaultSigmaX;
        double sigmaY = DefaultSigmaY;
        int borderType = DefaultBorderType;
        int diameter = DefaultDiameter;
        double sigmaColor = DefaultSigmaColor;
        double sigmaSpace = DefaultSigmaSpace;

        if (mode is SpatialFilterMode.Gaussian or SpatialFilterMode.Mean or SpatialFilterMode.Median)
        {
            if (!TryReadStrictIntParam(@operator, "KernelSize", DefaultKernelSize, out kernelSize, out error))
            {
                return false;
            }
        }

        if (mode != SpatialFilterMode.Median && fixedMode != SpatialFilterMode.Bilateral)
        {
            if (!TryReadBorderTypeParam(@operator, "BorderType", DefaultBorderType, out borderType, out error))
            {
                return false;
            }
        }

        if (mode == SpatialFilterMode.Gaussian)
        {
            if (!TryReadStrictDoubleParam(@operator, "SigmaX", DefaultSigmaX, out sigmaX, out error) ||
                !TryReadStrictDoubleParam(@operator, "SigmaY", DefaultSigmaY, out sigmaY, out error))
            {
                return false;
            }
        }

        if (mode == SpatialFilterMode.Bilateral)
        {
            if (!TryReadStrictIntParam(@operator, "Diameter", DefaultDiameter, out diameter, out error) ||
                !TryReadStrictDoubleParam(@operator, "SigmaColor", DefaultSigmaColor, out sigmaColor, out error) ||
                !TryReadStrictDoubleParam(@operator, "SigmaSpace", DefaultSigmaSpace, out sigmaSpace, out error))
            {
                return false;
            }
        }

        settings = new SpatialFilterSettings(
            mode,
            kernelSize,
            sigmaX,
            sigmaY,
            borderType,
            diameter,
            sigmaColor,
            sigmaSpace);

        return TryValidate(settings, out error);
    }

    public static ValidationResult ValidateParameters(Operator @operator, SpatialFilterMode? fixedMode = null)
    {
        ArgumentNullException.ThrowIfNull(@operator);

        return TryBuildAndValidateSettings(@operator, fixedMode, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);
    }

    public static int NormalizeOddKernelSize(int value)
    {
        return value % 2 == 0 ? value + 1 : value;
    }

    public static int NormalizeBilateralDiameter(int value)
    {
        return Math.Max(3, ((value / 2) * 2) + 1);
    }

    public static string ResolveContractMode(SpatialFilterSettings settings)
    {
        if (settings.Mode != SpatialFilterMode.Median)
        {
            return settings.Mode.ToString();
        }

        var effectiveKernel = NormalizeOddKernelSize(settings.KernelSize);
        if (effectiveKernel <= 1)
        {
            return "Median:Identity";
        }

        return effectiveKernel <= 5 ? "Median:Kernel3Or5" : "Median:Kernel7Plus";
    }

    public static string GetModeDisplayName(SpatialFilterMode mode) => mode switch
    {
        SpatialFilterMode.Gaussian => "高斯滤波",
        SpatialFilterMode.Mean => "均值滤波",
        SpatialFilterMode.Median => "中值滤波",
        SpatialFilterMode.Bilateral => "双边滤波",
        _ => mode.ToString()
    };

    private static bool TryFindUniqueParameter(
        Operator @operator,
        string paramName,
        out Parameter? parameter,
        out string error)
    {
        parameter = null;
        error = string.Empty;
        foreach (var candidate in @operator.Parameters)
        {
            if (candidate == null || !string.Equals(candidate.Name, paramName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (parameter != null)
            {
                error = $"参数 {paramName} 存在重复或大小写冲突项（\"{parameter.Name}\" 与 \"{candidate.Name}\"）。";
                parameter = null;
                return false;
            }

            parameter = candidate;
        }

        return true;
    }

    private static bool TryReadStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindUniqueParameter(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param == null)
        {
            return true;
        }

        var raw = param.GetValue();
        if (raw == null)
        {
            return true;
        }

        if (raw is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.String)
            {
                value = je.GetString() ?? defaultValue;
                return true;
            }

            error = $"参数 {paramName} 必须是有效的字符串。";
            return false;
        }

        if (raw is string str)
        {
            value = str;
            return true;
        }

        error = $"参数 {paramName} 必须是有效的字符串。";
        return false;
    }

    private static bool TryReadBorderTypeParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int result,
        out string error)
    {
        result = defaultValue;
        if (!TryFindUniqueParameter(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param == null)
        {
            return true;
        }

        var value = param.GetValue();
        if (value == null)
        {
            return true;
        }

        if (value is string rawStr)
        {
            var normalized = StripEnumOptionLabel(rawStr);
            if (int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            error = $"参数 {paramName} 必须是有效的整数。";
            return false;
        }

        if (value is JsonElement { ValueKind: JsonValueKind.String } jeStr)
        {
            var normalized = StripEnumOptionLabel(jeStr.GetString() ?? string.Empty);
            if (int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            error = $"参数 {paramName} 必须是有效的整数。";
            return false;
        }

        return TryReadStrictIntParam(@operator, paramName, defaultValue, out result, out error);
    }

    internal static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int result,
        out string error)
    {
        result = defaultValue;
        if (!TryFindUniqueParameter(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param == null)
        {
            return true;
        }

        var value = param.GetValue();
        if (value == null)
        {
            return true;
        }

        if (value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.Number)
            {
                if (je.TryGetInt32(out result))
                {
                    return true;
                }

                if (je.TryGetDouble(out var jd) && double.IsFinite(jd) &&
                    jd >= int.MinValue && jd <= int.MaxValue && Math.Truncate(jd) == jd)
                {
                    result = (int)jd;
                    return true;
                }
            }

            if (je.ValueKind == JsonValueKind.String &&
                int.TryParse(je.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            error = $"参数 {paramName} 必须是有效的整数。";
            return false;
        }

        switch (value)
        {
            case int i:
                result = i;
                return true;
            case short s:
                result = s;
                return true;
            case byte b:
                result = b;
                return true;
            case sbyte sb:
                result = sb;
                return true;
            case ushort us:
                result = us;
                return true;
            case uint ui when ui <= int.MaxValue:
                result = (int)ui;
                return true;
            case long l when l >= int.MinValue && l <= int.MaxValue:
                result = (int)l;
                return true;
            case float f when float.IsFinite(f) && f >= int.MinValue && f <= int.MaxValue && MathF.Truncate(f) == f:
                result = (int)f;
                return true;
            case double d when double.IsFinite(d) && d >= int.MinValue && d <= int.MaxValue && Math.Truncate(d) == d:
                result = (int)d;
                return true;
            case decimal dec when dec >= int.MinValue && dec <= int.MaxValue && decimal.Truncate(dec) == dec:
                result = (int)dec;
                return true;
            case string str when int.TryParse(str.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                result = parsed;
                return true;
            default:
                error = $"参数 {paramName} 必须是有效的整数。";
                return false;
        }
    }

    internal static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double result,
        out string error)
    {
        result = defaultValue;
        if (!TryFindUniqueParameter(@operator, paramName, out var param, out error))
        {
            return false;
        }

        if (param == null)
        {
            return true;
        }

        var value = param.GetValue();
        if (value == null)
        {
            return true;
        }

        if (value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.Number && je.TryGetDouble(out result))
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.String &&
                double.TryParse(je.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            error = $"参数 {paramName} 必须是有效的有限数值。";
            return false;
        }

        switch (value)
        {
            case double d:
                result = d;
                return true;
            case float f:
                result = f;
                return true;
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case short s:
                result = s;
                return true;
            case byte b:
                result = b;
                return true;
            case sbyte sb:
                result = sb;
                return true;
            case ushort us:
                result = us;
                return true;
            case uint ui:
                result = ui;
                return true;
            case ulong ul:
                result = ul;
                return true;
            case decimal dec:
                result = (double)dec;
                return true;
            case string str when double.TryParse(str.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed):
                result = parsed;
                return true;
            default:
                error = $"参数 {paramName} 必须是有效的有限数值。";
                return false;
        }
    }
}
