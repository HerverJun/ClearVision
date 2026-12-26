// BlobDetectionCore.cs
// Blob检测算子纯托管核心逻辑、FeatureFilter AST 编译器与图像输入契约（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct BlobDetectionLineSegment(int X1, int Y1, int X2, int Y2);

internal sealed record BlobDetectionParameters(
    double MinArea,
    double MaxArea,
    string Color,
    bool DetectDarkObjects,
    string SegmentationMode,
    int BgKernelSize,
    double DynamicOffset,
    int MorphOpenSize,
    bool EnableWatershedSplit,
    int WatershedMinPeakDistance,
    double WatershedDistRatio,
    bool ExcludeBorderBlobs,
    double MinCircularity,
    double MinConvexity,
    double MinInertiaRatio,
    double MinRectangularity,
    double MinOrientedRectangularity,
    double MinEccentricity,
    bool OutputDetailedFeatures,
    string FeatureFilter,
    bool EnableColorFilter,
    int HueLow,
    int HueHigh,
    int SatLow,
    int SatHigh,
    int ValLow,
    int ValHigh);

internal static class BlobDetectionCore
{
    public const int MaxCanvasDimension = 32768;
    public const int LargeCanvasBisectSpan = 8192;

    public const double DefaultMinArea = 100.0;
    public const double DefaultMaxArea = 100000.0;
    public const string DefaultColor = "White";
    public const string DefaultSegmentationMode = "Otsu";
    public const int DefaultBgKernelSize = 51;
    public const int MinBgKernelSize = 3;
    public const int MaxBgKernelSize = 511;
    public const double DefaultDynamicOffset = 15.0;
    public const double MinDynamicOffset = 0.0;
    public const double MaxDynamicOffset = 255.0;
    public const int DefaultMorphOpenSize = 0;
    public const int MinMorphOpenSize = 0;
    public const int MaxMorphOpenSize = 31;
    public const bool DefaultEnableWatershedSplit = false;
    public const int DefaultWatershedMinPeakDistance = 15;
    public const int MinWatershedMinPeakDistance = 3;
    public const int MaxWatershedMinPeakDistance = 255;
    public const double DefaultWatershedDistRatio = 0.45;
    public const double MinWatershedDistRatio = 0.05;
    public const double MaxWatershedDistRatio = 0.95;
    public const bool DefaultExcludeBorderBlobs = false;
    public const bool DefaultOutputDetailedFeatures = false;
    public const bool DefaultEnableColorFilter = false;
    public const int DefaultHueLow = 0;
    public const int DefaultHueHigh = 180;
    public const int DefaultSatLow = 50;
    public const int DefaultSatHigh = 255;
    public const int DefaultValLow = 50;
    public const int DefaultValHigh = 255;

    private static readonly string[] CanonicalImageInputPorts = ["Image", "SourceImage"];
    private static readonly string[] ValidColors = ["White", "Black"];
    private static readonly string[] ValidSegmentationModes = ["Otsu", "DynamicLocal", "DirectBinary"];

    public static readonly IReadOnlySet<string> FeatureFilterFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Area",
        "ContourArea",
        "Perimeter",
        "Circularity",
        "Convexity",
        "Rectangularity",
        "OrientedRectangularity",
        "Angle",
        "AspectRatio",
        "MajorAxisLength",
        "MinorAxisLength",
        "Eccentricity",
        "EulerNumber",
        "MeanGray",
        "GrayDeviation",
        "Width",
        "Height",
        "X",
        "Y",
        "CenterX",
        "CenterY",
        "InertiaRatio",
        "ConvexHullArea",
        "HoleCount"
    };

    public static bool TryNormalizeInputPorts(
        Dictionary<string, object>? inputs,
        out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        var canonicalOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        var replacements = new List<(string OriginalKey, string CanonicalKey, object Value)>();

        foreach (var key in inputs.Keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return Fail("输入端口名不能为空", out error);
            }

            string? canonical = null;
            for (var i = 0; i < CanonicalImageInputPorts.Length; i++)
            {
                if (string.Equals(CanonicalImageInputPorts[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    canonical = CanonicalImageInputPorts[i];
                    break;
                }
            }

            if (canonical is null)
            {
                // Preserve FlowExecutionService-injected parameter keys and sidecar context keys (e.g. __spatial_context__).
                continue;
            }

            if (canonicalOwner.TryGetValue(canonical, out var existingKey))
            {
                return Fail($"输入端口 '{key}' 与 '{existingKey}' 存在大小写冲突（规范端口 '{canonical}'）", out error);
            }

            canonicalOwner[canonical] = key;
            if (!string.Equals(key, canonical, StringComparison.Ordinal))
            {
                replacements.Add((key, canonical, inputs[key]));
            }
        }

        foreach (var (originalKey, canonicalKey, value) in replacements)
        {
            inputs.Remove(originalKey);
            inputs[canonicalKey] = value;
        }

        return true;
    }

    public static byte ResolveConstantGray8Value(double constantValue, bool isFloatingDepth, bool isDirectBinary)
    {
        if (!double.IsFinite(constantValue) || constantValue <= 0.0)
        {
            return 0;
        }

        if (isDirectBinary && isFloatingDepth && constantValue <= 1.0)
        {
            return (byte)Math.Clamp(Math.Round(constantValue * 255.0), 0.0, 255.0);
        }

        return (byte)Math.Clamp(Math.Round(constantValue), 0.0, 255.0);
    }

    public static bool IsCanvasDimensionSupported(int width, int height) =>
        width > 0 && height > 0 && width <= MaxCanvasDimension && height <= MaxCanvasDimension;

    public static IReadOnlyList<BlobDetectionLineSegment> BisectLineSegment(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan = LargeCanvasBisectSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<BlobDetectionLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan,
        List<BlobDetectionLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new BlobDetectionLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectRecursive(x1, y1, mx, my, maxSpan, output);
        BisectRecursive(mx, my, x2, y2, maxSpan, output);
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(
        Operator @operator,
        out BlobDetectionParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!seenNames.Add(param.Name))
            {
                return Fail($"Duplicate parameter '{param.Name}' with differing casing is not allowed.", out error);
            }
        }

        if (!TryReadStrictDoubleParam(@operator, "MinArea", DefaultMinArea, out var minArea))
        {
            return Fail("MinArea must be a finite number.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "MaxArea", DefaultMaxArea, out var maxArea))
        {
            return Fail("MaxArea must be a finite number.", out error);
        }

        if (minArea < 0.0 || maxArea < 0.0)
        {
            return Fail("面积范围不能为负数", out error);
        }

        if (minArea >= maxArea)
        {
            return Fail("最小面积必须小于最大面积", out error);
        }

        if (!TryReadStrictStringParam(@operator, "Color", DefaultColor, out var rawColor) ||
            !TryNormalizeEnum(rawColor, ValidColors, out var color))
        {
            return Fail("Color must be White or Black.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "SegmentationMode", DefaultSegmentationMode, out var rawSegmentationMode) ||
            !TryNormalizeEnum(rawSegmentationMode, ValidSegmentationModes, out var segmentationMode))
        {
            return Fail($"SegmentationMode must be one of: {string.Join(", ", ValidSegmentationModes)}", out error);
        }

        if (!TryReadStrictIntParam(@operator, "BgKernelSize", DefaultBgKernelSize, out var bgKernelSize) ||
            bgKernelSize < MinBgKernelSize || bgKernelSize > MaxBgKernelSize)
        {
            return Fail("BgKernelSize must be between 3 and 511.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "DynamicOffset", DefaultDynamicOffset, out var dynamicOffset) ||
            dynamicOffset < MinDynamicOffset || dynamicOffset > MaxDynamicOffset)
        {
            return Fail("DynamicOffset must be between 0 and 255.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "MorphOpenSize", DefaultMorphOpenSize, out var morphOpenSize) ||
            morphOpenSize < MinMorphOpenSize || morphOpenSize > MaxMorphOpenSize)
        {
            return Fail("MorphOpenSize must be between 0 and 31.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "EnableWatershedSplit", DefaultEnableWatershedSplit, out var enableWatershedSplit))
        {
            return Fail("EnableWatershedSplit must be a boolean value.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "WatershedMinPeakDistance", DefaultWatershedMinPeakDistance, out var watershedMinPeakDistance) ||
            watershedMinPeakDistance < MinWatershedMinPeakDistance || watershedMinPeakDistance > MaxWatershedMinPeakDistance)
        {
            return Fail("WatershedMinPeakDistance must be between 3 and 255.", out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "WatershedDistRatio", DefaultWatershedDistRatio, out var watershedDistRatio) ||
            watershedDistRatio < MinWatershedDistRatio || watershedDistRatio > MaxWatershedDistRatio)
        {
            return Fail("WatershedDistRatio must be between 0.05 and 0.95.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "ExcludeBorderBlobs", DefaultExcludeBorderBlobs, out var excludeBorderBlobs))
        {
            return Fail("ExcludeBorderBlobs must be a boolean value.", out error);
        }

        if (!TryReadStrictUnitDoubleParam(@operator, "MinCircularity", 0.0, out var minCircularity, out error) ||
            !TryReadStrictUnitDoubleParam(@operator, "MinConvexity", 0.0, out var minConvexity, out error) ||
            !TryReadStrictUnitDoubleParam(@operator, "MinInertiaRatio", 0.0, out var minInertiaRatio, out error) ||
            !TryReadStrictUnitDoubleParam(@operator, "MinRectangularity", 0.0, out var minRectangularity, out error) ||
            !TryReadStrictUnitDoubleParam(@operator, "MinOrientedRectangularity", 0.0, out var minOrientedRectangularity, out error) ||
            !TryReadStrictUnitDoubleParam(@operator, "MinEccentricity", 0.0, out var minEccentricity, out error))
        {
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "OutputDetailedFeatures", DefaultOutputDetailedFeatures, out var outputDetailedFeatures))
        {
            return Fail("OutputDetailedFeatures must be a boolean value.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "FeatureFilter", string.Empty, out var featureFilter))
        {
            return Fail("FeatureFilter must be a string value.", out error);
        }

        if (!string.IsNullOrWhiteSpace(featureFilter) &&
            !TryCompileFeatureFilter(featureFilter, out _, out var compileError))
        {
            return Fail(FormatFeatureFilterError(compileError), out error);
        }

        if (!TryReadStrictBoolParam(@operator, "EnableColorFilter", DefaultEnableColorFilter, out var enableColorFilter))
        {
            return Fail("EnableColorFilter must be a boolean value.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "HueLow", DefaultHueLow, out var hueLow) || hueLow < 0 || hueLow > 180)
        {
            return Fail("HueLow must be an integer between 0 and 180.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "HueHigh", DefaultHueHigh, out var hueHigh) || hueHigh < 0 || hueHigh > 180)
        {
            return Fail("HueHigh must be an integer between 0 and 180.", out error);
        }

        // Note: HueLow > HueHigh is intentionally allowed to represent wrap-around red ranges across 0 degrees.
        if (!TryReadStrictIntParam(@operator, "SatLow", DefaultSatLow, out var satLow) || satLow < 0 || satLow > 255)
        {
            return Fail("SatLow must be an integer between 0 and 255.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "SatHigh", DefaultSatHigh, out var satHigh) || satHigh < 0 || satHigh > 255)
        {
            return Fail("SatHigh must be an integer between 0 and 255.", out error);
        }

        if (satLow > satHigh)
        {
            return Fail("SatLow must be less than or equal to SatHigh.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "ValLow", DefaultValLow, out var valLow) || valLow < 0 || valLow > 255)
        {
            return Fail("ValLow must be an integer between 0 and 255.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "ValHigh", DefaultValHigh, out var valHigh) || valHigh < 0 || valHigh > 255)
        {
            return Fail("ValHigh must be an integer between 0 and 255.", out error);
        }

        if (valLow > valHigh)
        {
            return Fail("ValLow must be less than or equal to ValHigh.", out error);
        }

        parameters = new BlobDetectionParameters(
            minArea,
            maxArea,
            color,
            string.Equals(color, "Black", StringComparison.OrdinalIgnoreCase),
            segmentationMode,
            bgKernelSize,
            dynamicOffset,
            morphOpenSize,
            enableWatershedSplit,
            watershedMinPeakDistance,
            watershedDistRatio,
            excludeBorderBlobs,
            minCircularity,
            minConvexity,
            minInertiaRatio,
            minRectangularity,
            minOrientedRectangularity,
            minEccentricity,
            outputDetailedFeatures,
            featureFilter,
            enableColorFilter,
            hueLow,
            hueHigh,
            satLow,
            satHigh,
            valLow,
            valHigh);
        error = string.Empty;
        return true;
    }

    public static bool TryCompileFeatureFilter(
        string filter,
        out BlobDetectionCompiledFeatureFilter? compiled,
        out string? errorMessage)
    {
        compiled = null;
        errorMessage = null;

        try
        {
            var parser = new FeatureFilterParser(filter, FeatureFilterFields);
            compiled = new BlobDetectionCompiledFeatureFilter(parser.Parse());
            return true;
        }
        catch (FeatureFilterParseException ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public static string FormatFeatureFilterError(string? errorMessage) =>
        $"FeatureFilter 表达式无效：{errorMessage ?? "未知错误"}。支持字段：Area、Circularity、Convexity、Rectangularity、Eccentricity、MeanGray、Width、Height、CenterX、CenterY 等；示例：Area >= 100 && Circularity >= 0.8。";

    private static bool TryReadStrictUnitDoubleParam(
        Operator @operator,
        string name,
        double defaultValue,
        out double value,
        out string error)
    {
        if (!TryReadStrictDoubleParam(@operator, name, defaultValue, out value) || value < 0.0 || value > 1.0)
        {
            return Fail($"{name} must be between 0 and 1.", out error);
        }

        error = string.Empty;
        return true;
    }

    private static bool TryNormalizeEnum(string rawValue, IReadOnlyList<string> allowed, out string canonical)
    {
        var trimmed = rawValue.Trim();
        for (var i = 0; i < allowed.Count; i++)
        {
            if (string.Equals(allowed[i], trimmed, StringComparison.OrdinalIgnoreCase))
            {
                canonical = allowed[i];
                return true;
            }
        }

        canonical = string.Empty;
        return false;
    }

    private static object? FindRawParameter(Operator @operator, string name)
    {
        var parameter = @operator.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return parameter?.GetValue();
    }

    private static bool TryReadStrictStringParam(Operator @operator, string name, string defaultValue, out string value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            value = defaultValue;
            return true;
        }

        if (raw is string str)
        {
            value = str;
            return true;
        }

        if (raw is JsonElement element && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryReadStrictBoolParam(Operator @operator, string name, bool defaultValue, out bool value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            value = defaultValue;
            return true;
        }

        switch (raw)
        {
            case bool b:
                value = b;
                return true;
            case string str when string.Equals(str.Trim(), "true", StringComparison.OrdinalIgnoreCase):
                value = true;
                return true;
            case string str when string.Equals(str.Trim(), "false", StringComparison.OrdinalIgnoreCase):
                value = false;
                return true;
            case JsonElement element when element.ValueKind == JsonValueKind.True:
                value = true;
                return true;
            case JsonElement element when element.ValueKind == JsonValueKind.False:
                value = false;
                return true;
            case JsonElement element when element.ValueKind == JsonValueKind.String:
                var text = element.GetString();
                if (string.Equals(text?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    value = true;
                    return true;
                }
                if (string.Equals(text?.Trim(), "false", StringComparison.OrdinalIgnoreCase))
                {
                    value = false;
                    return true;
                }
                value = false;
                return false;
            default:
                value = false;
                return false;
        }
    }

    private static bool TryReadStrictDoubleParam(Operator @operator, string name, double defaultValue, out double value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictDouble(raw, out value);
    }

    private static bool TryReadStrictIntParam(Operator @operator, string name, int defaultValue, out int value)
    {
        var raw = FindRawParameter(@operator, name);
        if (raw is null)
        {
            value = defaultValue;
            return true;
        }

        return TryParseStrictInt(raw, out value);
    }

    internal static bool TryParseStrictDouble(object raw, out double value)
    {
        value = 0.0;
        switch (raw)
        {
            case bool:
                return false;
            case double d:
                if (!double.IsFinite(d)) return false;
                value = d;
                return true;
            case float f:
                if (!float.IsFinite(f)) return false;
                value = f;
                return true;
            case decimal m:
                value = (double)m;
                return double.IsFinite(value);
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
            case int i:
                value = i;
                return true;
            case uint ui:
                value = ui;
                return true;
            case long l:
                value = l;
                return true;
            case ulong ul:
                value = ul;
                return true;
            case string str:
                return TryParseStrictDoubleString(str, out value);
            case JsonElement element when element.ValueKind == JsonValueKind.Number:
                return element.TryGetDouble(out value) && double.IsFinite(value);
            case JsonElement element when element.ValueKind == JsonValueKind.String:
                var text = element.GetString();
                return text is not null && TryParseStrictDoubleString(text, out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictDoubleString(string raw, out double value)
    {
        value = 0.0;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Contains(','))
        {
            return false;
        }

        const NumberStyles strictStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        return double.TryParse(trimmed, strictStyle, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    internal static bool TryParseStrictInt(object raw, out int value)
    {
        value = 0;
        switch (raw)
        {
            case bool:
                return false;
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
            case double d when double.IsFinite(d) && Math.Truncate(d) == d && d >= int.MinValue && d <= int.MaxValue:
                value = (int)d;
                return true;
            case float f when float.IsFinite(f) && MathF.Truncate(f) == f && f >= int.MinValue && f <= int.MaxValue:
                value = (int)f;
                return true;
            case decimal m when decimal.Truncate(m) == m && m >= int.MinValue && m <= int.MaxValue:
                value = (int)m;
                return true;
            case string str:
                return TryParseStrictIntString(str, out value);
            case JsonElement element when element.ValueKind == JsonValueKind.Number:
                return element.TryGetInt32(out value);
            case JsonElement element when element.ValueKind == JsonValueKind.String:
                var text = element.GetString();
                return text is not null && TryParseStrictIntString(text, out value);
            default:
                return false;
        }
    }

    private static bool TryParseStrictIntString(string raw, out int value)
    {
        value = 0;
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Contains(','))
        {
            return false;
        }

        return int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }

    internal abstract class FeatureFilterNode
    {
        public abstract double Evaluate(IReadOnlyDictionary<string, double> values);

        protected static double EnsureFinite(double value)
        {
            if (!double.IsFinite(value))
            {
                throw new InvalidOperationException("计算结果不是有限数");
            }

            return value;
        }

        protected static bool IsTrue(double value) => Math.Abs(value) > 1e-12;
    }

    private sealed class FeatureFilterLiteralNode(double value) : FeatureFilterNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> values) => value;
    }

    private sealed class FeatureFilterFieldNode(string name) : FeatureFilterNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> values)
        {
            if (!values.TryGetValue(name, out var value))
            {
                throw new InvalidOperationException($"运行时缺少 FeatureFilter 字段：{name}");
            }

            return value;
        }
    }

    private sealed class FeatureFilterUnaryNode(FeatureFilterUnaryOperator @operator, FeatureFilterNode operand) : FeatureFilterNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> values)
        {
            var value = operand.Evaluate(values);
            return @operator switch
            {
                FeatureFilterUnaryOperator.Plus => value,
                FeatureFilterUnaryOperator.Minus => EnsureFinite(-value),
                FeatureFilterUnaryOperator.Not => IsTrue(value) ? 0 : 1,
                _ => throw new InvalidOperationException("未知的一元运算符")
            };
        }
    }

    private sealed class FeatureFilterBinaryNode(
        FeatureFilterBinaryOperator @operator,
        FeatureFilterNode left,
        FeatureFilterNode right) : FeatureFilterNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> values)
        {
            var leftValue = left.Evaluate(values);
            if (@operator == FeatureFilterBinaryOperator.And)
            {
                return IsTrue(leftValue) && IsTrue(right.Evaluate(values)) ? 1 : 0;
            }

            if (@operator == FeatureFilterBinaryOperator.Or)
            {
                return IsTrue(leftValue) || IsTrue(right.Evaluate(values)) ? 1 : 0;
            }

            var rightValue = right.Evaluate(values);
            return @operator switch
            {
                FeatureFilterBinaryOperator.Add => EnsureFinite(leftValue + rightValue),
                FeatureFilterBinaryOperator.Subtract => EnsureFinite(leftValue - rightValue),
                FeatureFilterBinaryOperator.Multiply => EnsureFinite(leftValue * rightValue),
                FeatureFilterBinaryOperator.Divide => rightValue == 0
                    ? throw new InvalidOperationException("FeatureFilter 不允许除以零")
                    : EnsureFinite(leftValue / rightValue),
                FeatureFilterBinaryOperator.Modulo => rightValue == 0
                    ? throw new InvalidOperationException("FeatureFilter 不允许对零取模")
                    : EnsureFinite(leftValue % rightValue),
                FeatureFilterBinaryOperator.Equal => NearlyEqual(leftValue, rightValue) ? 1 : 0,
                FeatureFilterBinaryOperator.NotEqual => NearlyEqual(leftValue, rightValue) ? 0 : 1,
                FeatureFilterBinaryOperator.Less => leftValue < rightValue ? 1 : 0,
                FeatureFilterBinaryOperator.LessOrEqual => leftValue <= rightValue ? 1 : 0,
                FeatureFilterBinaryOperator.Greater => leftValue > rightValue ? 1 : 0,
                FeatureFilterBinaryOperator.GreaterOrEqual => leftValue >= rightValue ? 1 : 0,
                _ => throw new InvalidOperationException("未知的二元运算符")
            };
        }

        private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) <= 1e-12;
    }

    private enum FeatureFilterUnaryOperator
    {
        Plus,
        Minus,
        Not
    }

    private enum FeatureFilterBinaryOperator
    {
        And,
        Or,
        Add,
        Subtract,
        Multiply,
        Divide,
        Modulo,
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual
    }

    private sealed class FeatureFilterParser
    {
        private readonly FeatureFilterLexer _lexer;
        private readonly IReadOnlySet<string> _allowedFields;
        private FeatureFilterToken _current;

        public FeatureFilterParser(string expression, IReadOnlySet<string> allowedFields)
        {
            _lexer = new FeatureFilterLexer(expression);
            _allowedFields = allowedFields;
            _current = _lexer.Next();
        }

        public FeatureFilterNode Parse()
        {
            var expression = ParseOr();
            if (_current.Kind != FeatureFilterTokenKind.End)
            {
                throw Error($"表达式包含无法识别的内容“{_current.Text}”");
            }

            return expression;
        }

        private FeatureFilterNode ParseOr()
        {
            var left = ParseAnd();
            while (Match(FeatureFilterTokenKind.Or))
            {
                left = new FeatureFilterBinaryNode(FeatureFilterBinaryOperator.Or, left, ParseAnd());
            }

            return left;
        }

        private FeatureFilterNode ParseAnd()
        {
            var left = ParseComparison();
            while (Match(FeatureFilterTokenKind.And))
            {
                left = new FeatureFilterBinaryNode(FeatureFilterBinaryOperator.And, left, ParseComparison());
            }

            return left;
        }

        private FeatureFilterNode ParseComparison()
        {
            var left = ParseAdditive();
            if (!TryReadComparisonOperator(out var @operator))
            {
                return left;
            }

            var right = ParseAdditive();
            if (IsComparisonOperator(_current.Kind))
            {
                throw Error("FeatureFilter 每个表达式只允许一个比较运算符");
            }

            return new FeatureFilterBinaryNode(@operator, left, right);
        }

        private FeatureFilterNode ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (_current.Kind is FeatureFilterTokenKind.Plus or FeatureFilterTokenKind.Minus)
            {
                var @operator = _current.Kind == FeatureFilterTokenKind.Plus
                    ? FeatureFilterBinaryOperator.Add
                    : FeatureFilterBinaryOperator.Subtract;
                Advance();
                left = new FeatureFilterBinaryNode(@operator, left, ParseMultiplicative());
            }

            return left;
        }

        private FeatureFilterNode ParseMultiplicative()
        {
            var left = ParseUnary();
            while (_current.Kind is FeatureFilterTokenKind.Star or FeatureFilterTokenKind.Slash or FeatureFilterTokenKind.Percent)
            {
                var @operator = _current.Kind switch
                {
                    FeatureFilterTokenKind.Star => FeatureFilterBinaryOperator.Multiply,
                    FeatureFilterTokenKind.Slash => FeatureFilterBinaryOperator.Divide,
                    _ => FeatureFilterBinaryOperator.Modulo
                };
                Advance();
                left = new FeatureFilterBinaryNode(@operator, left, ParseUnary());
            }

            return left;
        }

        private FeatureFilterNode ParseUnary()
        {
            if (_current.Kind is FeatureFilterTokenKind.Plus or FeatureFilterTokenKind.Minus or FeatureFilterTokenKind.Not)
            {
                var @operator = _current.Kind switch
                {
                    FeatureFilterTokenKind.Plus => FeatureFilterUnaryOperator.Plus,
                    FeatureFilterTokenKind.Minus => FeatureFilterUnaryOperator.Minus,
                    _ => FeatureFilterUnaryOperator.Not
                };
                Advance();
                return new FeatureFilterUnaryNode(@operator, ParseUnary());
            }

            return ParsePrimary();
        }

        private FeatureFilterNode ParsePrimary()
        {
            var token = _current;
            switch (token.Kind)
            {
                case FeatureFilterTokenKind.Number:
                    Advance();
                    return new FeatureFilterLiteralNode(token.Number);
                case FeatureFilterTokenKind.True:
                    Advance();
                    return new FeatureFilterLiteralNode(1);
                case FeatureFilterTokenKind.False:
                    Advance();
                    return new FeatureFilterLiteralNode(0);
                case FeatureFilterTokenKind.Identifier:
                    Advance();
                    if (!_allowedFields.Contains(token.Text))
                    {
                        throw Error($"未知 FeatureFilter 字段“{token.Text}”");
                    }

                    return new FeatureFilterFieldNode(token.Text);
                case FeatureFilterTokenKind.LeftParen:
                    Advance();
                    var nested = ParseOr();
                    Expect(FeatureFilterTokenKind.RightParen, "缺少右括号“)”");
                    return nested;
                case FeatureFilterTokenKind.End:
                    throw Error("表达式意外结束");
                default:
                    throw Error($"此处需要字段、数字或括号，实际为“{token.Text}”");
            }
        }

        private bool TryReadComparisonOperator(out FeatureFilterBinaryOperator @operator)
        {
            @operator = _current.Kind switch
            {
                FeatureFilterTokenKind.Equal => FeatureFilterBinaryOperator.Equal,
                FeatureFilterTokenKind.NotEqual => FeatureFilterBinaryOperator.NotEqual,
                FeatureFilterTokenKind.Less => FeatureFilterBinaryOperator.Less,
                FeatureFilterTokenKind.LessOrEqual => FeatureFilterBinaryOperator.LessOrEqual,
                FeatureFilterTokenKind.Greater => FeatureFilterBinaryOperator.Greater,
                FeatureFilterTokenKind.GreaterOrEqual => FeatureFilterBinaryOperator.GreaterOrEqual,
                _ => default
            };

            if (!IsComparisonOperator(_current.Kind))
            {
                return false;
            }

            Advance();
            return true;
        }

        private static bool IsComparisonOperator(FeatureFilterTokenKind kind) =>
            kind is FeatureFilterTokenKind.Equal or
                FeatureFilterTokenKind.NotEqual or
                FeatureFilterTokenKind.Less or
                FeatureFilterTokenKind.LessOrEqual or
                FeatureFilterTokenKind.Greater or
                FeatureFilterTokenKind.GreaterOrEqual;

        private bool Match(FeatureFilterTokenKind kind)
        {
            if (_current.Kind != kind)
            {
                return false;
            }

            Advance();
            return true;
        }

        private void Expect(FeatureFilterTokenKind kind, string message)
        {
            if (!Match(kind))
            {
                throw Error(message);
            }
        }

        private void Advance() => _current = _lexer.Next();

        private FeatureFilterParseException Error(string message) =>
            new($"{message}（位置 {_current.Position}）");
    }

    private sealed class FeatureFilterLexer(string expression)
    {
        private int _position;

        public FeatureFilterToken Next()
        {
            SkipWhitespace();
            if (_position >= expression.Length)
            {
                return new FeatureFilterToken(FeatureFilterTokenKind.End, string.Empty, 0, _position);
            }

            var start = _position;
            var current = expression[_position];
            if (char.IsDigit(current) || (current == '.' && _position + 1 < expression.Length && char.IsDigit(expression[_position + 1])))
            {
                return ReadNumber(start);
            }

            if (char.IsLetter(current) || current == '_')
            {
                return ReadIdentifier(start);
            }

            _position++;
            return current switch
            {
                '(' => new FeatureFilterToken(FeatureFilterTokenKind.LeftParen, "(", 0, start),
                ')' => new FeatureFilterToken(FeatureFilterTokenKind.RightParen, ")", 0, start),
                '+' => new FeatureFilterToken(FeatureFilterTokenKind.Plus, "+", 0, start),
                '-' => new FeatureFilterToken(FeatureFilterTokenKind.Minus, "-", 0, start),
                '*' => new FeatureFilterToken(FeatureFilterTokenKind.Star, "*", 0, start),
                '/' => new FeatureFilterToken(FeatureFilterTokenKind.Slash, "/", 0, start),
                '%' => new FeatureFilterToken(FeatureFilterTokenKind.Percent, "%", 0, start),
                '&' when ConsumeIf('&') => new FeatureFilterToken(FeatureFilterTokenKind.And, "&&", 0, start),
                '|' when ConsumeIf('|') => new FeatureFilterToken(FeatureFilterTokenKind.Or, "||", 0, start),
                '=' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.Equal, "==", 0, start),
                '=' => new FeatureFilterToken(FeatureFilterTokenKind.Equal, "=", 0, start),
                '!' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.NotEqual, "!=", 0, start),
                '!' => new FeatureFilterToken(FeatureFilterTokenKind.Not, "!", 0, start),
                '<' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.LessOrEqual, "<=", 0, start),
                '<' when ConsumeIf('>') => new FeatureFilterToken(FeatureFilterTokenKind.NotEqual, "<>", 0, start),
                '<' => new FeatureFilterToken(FeatureFilterTokenKind.Less, "<", 0, start),
                '>' when ConsumeIf('=') => new FeatureFilterToken(FeatureFilterTokenKind.GreaterOrEqual, ">=", 0, start),
                '>' => new FeatureFilterToken(FeatureFilterTokenKind.Greater, ">", 0, start),
                '&' => throw Error("单独的“&”无效，请使用“&&”"),
                '|' => throw Error("单独的“|”无效，请使用“||”"),
                _ => throw Error($"无法识别字符“{current}”")
            };
        }

        private FeatureFilterToken ReadNumber(int start)
        {
            while (_position < expression.Length && (char.IsDigit(expression[_position]) || expression[_position] == '.'))
            {
                _position++;
            }

            if (_position < expression.Length && (expression[_position] == 'e' || expression[_position] == 'E'))
            {
                _position++;
                if (_position < expression.Length && (expression[_position] == '+' || expression[_position] == '-'))
                {
                    _position++;
                }

                var exponentStart = _position;
                while (_position < expression.Length && char.IsDigit(expression[_position]))
                {
                    _position++;
                }

                if (exponentStart == _position)
                {
                    throw Error("科学计数法缺少指数数字");
                }
            }

            var text = expression[start.._position];
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            {
                throw Error($"数字“{text}”无效");
            }

            return new FeatureFilterToken(FeatureFilterTokenKind.Number, text, number, start);
        }

        private FeatureFilterToken ReadIdentifier(int start)
        {
            _position++;
            while (_position < expression.Length && (char.IsLetterOrDigit(expression[_position]) || expression[_position] == '_'))
            {
                _position++;
            }

            var text = expression[start.._position];
            var kind = text.ToUpperInvariant() switch
            {
                "AND" => FeatureFilterTokenKind.And,
                "OR" => FeatureFilterTokenKind.Or,
                "NOT" => FeatureFilterTokenKind.Not,
                "TRUE" => FeatureFilterTokenKind.True,
                "FALSE" => FeatureFilterTokenKind.False,
                _ => FeatureFilterTokenKind.Identifier
            };
            return new FeatureFilterToken(kind, text, 0, start);
        }

        private bool ConsumeIf(char expected)
        {
            if (_position >= expression.Length || expression[_position] != expected)
            {
                return false;
            }

            _position++;
            return true;
        }

        private void SkipWhitespace()
        {
            while (_position < expression.Length && char.IsWhiteSpace(expression[_position]))
            {
                _position++;
            }
        }

        private FeatureFilterParseException Error(string message) =>
            new($"{message}（位置 {_position}）");
    }

    private readonly record struct FeatureFilterToken(
        FeatureFilterTokenKind Kind,
        string Text,
        double Number,
        int Position);

    private enum FeatureFilterTokenKind
    {
        End,
        Number,
        Identifier,
        True,
        False,
        LeftParen,
        RightParen,
        Plus,
        Minus,
        Star,
        Slash,
        Percent,
        And,
        Or,
        Not,
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual
    }

    private sealed class FeatureFilterParseException(string message) : Exception(message);
}

internal sealed class BlobDetectionCompiledFeatureFilter(BlobDetectionCore.FeatureFilterNode root)
{
    public bool TryEvaluate(
        IReadOnlyDictionary<string, double> values,
        out bool passed,
        out string? errorMessage)
    {
        try
        {
            var result = root.Evaluate(values);
            passed = Math.Abs(result) > 1e-12;
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            passed = false;
            errorMessage = ex.Message;
            return false;
        }
    }
}

public sealed class BlobDetectionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly string[] DefaultPorts = ["Image", "SourceImage"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var channels in new[] { 1, 3, 4 })
            {
                var isFloat = string.Equals(depth, "CV_32F", StringComparison.Ordinal) ||
                              string.Equals(depth, "CV_64F", StringComparison.Ordinal);
                var verification = depth == "CV_8U" && channels == 1
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion;
                var conversionPolicy = depth == "CV_8U" && channels == 1
                    ? "Direct CV_8UC1 segmentation input; visualization canvas promoted to CV_8UC3."
                    : depth == "CV_8U"
                        ? "BGR/BGRA converted to CV_8UC1 grayscale for Otsu/DynamicLocal/DirectBinary segmentation; EnableColorFilter requires 8-bit 3/4-channel color image."
                        : "C3/C4 converted to single-channel luma (BT.601 weighted Split+Add for CV_16S/CV_64F); non-8U grayscale is quantized via explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation. EnableColorFilter requires 8-bit 3/4-channel color input.";

                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    channels,
                    isFloat
                        ? $"Finite {depth} {channels}-channel input is converted to single-channel luma (BT.601 for CV_64F C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input."
                        : $"{depth} {channels}-channel input is converted to single-channel luma (BT.601 for CV_16S C3/C4) and explicitly affine-scaled to CV_8UC1 for segmentation; EnableColorFilter requires 8-bit 3/4-channel color input.",
                    ImageContractAdmission.Allowed,
                    verification,
                    conversionPolicy,
                    "Visualization output Image is always CV_8UC3.",
                    "8-bit 0..255 working intensity domain for segmentation, watershed splitting, and visualization.",
                    isFloat ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    isFloat ? "IMAGE_NONFINITE_INPUT" : "IMAGE_DEPTH_UNSUPPORTED",
                    "E2_STAGE12_REGRESSION"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout for blob analysis and BGR visualization.",
                "IMAGE_CHANNELS_UNSUPPORTED"));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var channels in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    channels,
                    "Unsupported bit depth for blob analysis and BGR visualization.",
                    "IMAGE_DEPTH_UNSUPPORTED"));
            }
        }

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for CV_8U, CV_16U, CV_16S, and finite CV_32F/CV_64F grayscale, BGR, and BGRA inputs on Image and SourceImage ports.",
            "Explicit color-to-gray conversion (BT.601 weighted Split+Add for CV_16S/CV_64F C3/C4) and explicit affine interval scaling to CV_8UC1 for Otsu, DynamicLocal, DirectBinary, and watershed segmentation; EnableColorFilter requires 8-bit 3/4-channel color image.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 working intensity domain for segmentation and visualization.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected prior to native image processing.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            code,
            "E2_STAGE12_REGRESSION");
}
