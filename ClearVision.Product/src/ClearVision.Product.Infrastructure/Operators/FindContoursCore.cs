// FindContoursCore.cs
// 轮廓查找算子纯托管核心逻辑（零 OpenCV 原生依赖）

using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum ContourThresholdModeKind { Manual, Otsu, AdaptiveMean, AdaptiveGaussian, InputBinary }
internal enum ContourRetrievalModeKind { External, List, Tree }
internal enum ContourApproximationMethodKind { Simple, None }
internal readonly record struct ContourHierarchyNode(int Next, int Previous, int Child, int Parent);

internal sealed record FindContoursParameters(
    ContourRetrievalModeKind Mode, ContourApproximationMethodKind Method,
    double MinArea, double MaxArea, bool DrawContours,
    string CanonicalThresholdMode, ContourThresholdModeKind ThresholdMode, bool InvertBinary,
    double Threshold, double MaxValue, int AdaptiveBlockSize, double AdaptiveC);

internal static class FindContoursCore
{
    public const double DefaultMinArea = 100.0;
    public const double DefaultMaxArea = 100000.0;
    public const double DefaultThreshold = 127.0;
    public const double DefaultMaxValue = 255.0;
    public const int DefaultAdaptiveBlockSize = 31;
    public const double DefaultAdaptiveC = 2.0;

    public static ValidationResult Validate(Operator @operator) =>
        TryResolveParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryResolveParameters(Operator @operator, out FindContoursParameters parameters, out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = null!;

        if (!TryValidateNoDuplicateParameters(@operator, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "MinArea", DefaultMinArea, out var minArea) ||
            !TryReadStrictDoubleParam(@operator, "MaxArea", DefaultMaxArea, out var maxArea))
            return Fail("MinArea 与 MaxArea 必须为有限数值。", out error);
        if (minArea < 0.0 || maxArea < 0.0)
            return Fail("面积范围不能为负数", out error);
        if (minArea >= maxArea)
            return Fail("最小面积必须小于最大面积", out error);

        if (!TryReadStrictStringParam(@operator, "Mode", "External", out var rawMode) || !TryParseMode(rawMode, out var mode))
            return Fail($"不支持的轮廓模式: {rawMode}", out error);
        if (!TryReadStrictStringParam(@operator, "Method", "Simple", out var rawMethod) || !TryParseMethod(rawMethod, out var method))
            return Fail($"不支持的轮廓近似方法: {rawMethod}", out error);
        if (!TryReadStrictStringParam(@operator, "ThresholdType", "Binary", out var rawThresholdType) ||
            rawThresholdType.ToLowerInvariant() is not ("binary" or "binaryinv"))
            return Fail("ThresholdType must be Binary or BinaryInv.", out error);

        var invertBinary = rawThresholdType.Equals("BinaryInv", StringComparison.OrdinalIgnoreCase);
        if (!TryReadStrictStringParam(@operator, "ThresholdMode", "Manual", out var rawThresholdMode) ||
            !TryParseThresholdMode(rawThresholdMode, out var thresholdMode, out var canonicalThresholdMode))
            return Fail("ThresholdMode must be Manual, Otsu, AdaptiveMean, AdaptiveGaussian or InputBinary.", out error);

        if (!TryReadStrictDoubleParam(@operator, "MaxValue", DefaultMaxValue, out var maxValue) || maxValue is < 0.0 or > 255.0)
            return Fail("MaxValue 必须在 0~255 之间的有限数值。", out error);
        if (!TryReadStrictBoolParam(@operator, "DrawContours", true, out var drawContours))
            return Fail("DrawContours 必须为布尔值。", out error);

        var threshold = DefaultThreshold;
        if (thresholdMode == ContourThresholdModeKind.Manual &&
            (!TryReadStrictDoubleParam(@operator, "Threshold", DefaultThreshold, out threshold) || threshold is < 0.0 or > 255.0))
            return Fail("Manual 模式下 Threshold 必须在 0~255 之间的有限数值。", out error);

        var adaptiveBlockSize = DefaultAdaptiveBlockSize;
        var adaptiveC = DefaultAdaptiveC;
        if (thresholdMode is ContourThresholdModeKind.AdaptiveMean or ContourThresholdModeKind.AdaptiveGaussian)
        {
            if (!TryReadStrictIntParam(@operator, "AdaptiveBlockSize", DefaultAdaptiveBlockSize, out adaptiveBlockSize) ||
                adaptiveBlockSize is < 3 or > 301 || adaptiveBlockSize % 2 == 0)
                return Fail("自适应阈值模式下 AdaptiveBlockSize 必须为 3~301 之间的奇数。", out error);
            if (!TryReadStrictDoubleParam(@operator, "AdaptiveC", DefaultAdaptiveC, out adaptiveC) || adaptiveC is < -255.0 or > 255.0)
                return Fail("自适应阈值模式下 AdaptiveC 必须在 -255~255 之间的有限数值。", out error);
        }

        parameters = new FindContoursParameters(
            mode, method, minArea, maxArea, drawContours, canonicalThresholdMode,
            thresholdMode, invertBinary, threshold, maxValue, adaptiveBlockSize, adaptiveC);
        error = string.Empty;
        return true;
    }

    private static bool TryValidateNoDuplicateParameters(Operator @operator, out string error)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in @operator.Parameters)
        {
            if (parameter is null || string.IsNullOrWhiteSpace(parameter.Name)) continue;
            var trimmed = parameter.Name.Trim();
            if (!seen.Add(trimmed))
            {
                error = $"Duplicate or case-conflicting parameter '{trimmed}' is not allowed.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    public static int[] FilterContoursByArea(IReadOnlyList<double> areas, double minArea, double maxArea)
    {
        var kept = new List<int>(areas.Count);
        for (var i = 0; i < areas.Count; i++)
        {
            if (double.IsFinite(areas[i]) && areas[i] >= minArea && areas[i] <= maxArea)
                kept.Add(i);
        }
        return kept.ToArray();
    }

    public static ContourHierarchyNode[] RemapHierarchy(IReadOnlyList<ContourHierarchyNode> hierarchy, IReadOnlyList<int> keptIndices)
    {
        if (keptIndices.Count == 0) return [];
        var indexMap = new Dictionary<int, int>(keptIndices.Count);
        for (var i = 0; i < keptIndices.Count; i++) indexMap[keptIndices[i]] = i;

        int Map(int idx) => idx >= 0 && indexMap.TryGetValue(idx, out var mapped) ? mapped : -1;
        var remapped = new ContourHierarchyNode[keptIndices.Count];
        for (var i = 0; i < keptIndices.Count; i++)
        {
            var srcIdx = keptIndices[i];
            var n = srcIdx >= 0 && srcIdx < hierarchy.Count ? hierarchy[srcIdx] : new(-1, -1, -1, -1);
            remapped[i] = new(Map(n.Next), Map(n.Previous), Map(n.Child), Map(n.Parent));
        }
        return remapped;
    }

    public static Position ComputeContourCentroid(
        double m00, double m10, double m01, IReadOnlyList<Position>? contourPoints,
        int boundingX = 0, int boundingY = 0, int boundingWidth = 0, int boundingHeight = 0)
    {
        if (double.IsFinite(m00) && Math.Abs(m00) > 1e-9 && double.IsFinite(m10) && double.IsFinite(m01))
            return new Position(m10 / m00, m01 / m00);

        if (contourPoints is { Count: > 0 })
        {
            if (contourPoints.Count == 1) return contourPoints[0];

            double weightedX = 0.0, weightedY = 0.0, totalLength = 0.0, sumX = 0.0, sumY = 0.0;
            var count = contourPoints.Count;
            for (var i = 0; i < count; i++)
            {
                var cur = contourPoints[i];
                var nxt = contourPoints[(i + 1) % count];
                sumX += cur.X;
                sumY += cur.Y;
                var segLen = Math.Sqrt(((nxt.X - cur.X) * (nxt.X - cur.X)) + ((nxt.Y - cur.Y) * (nxt.Y - cur.Y)));
                if (segLen > 0.0)
                {
                    weightedX += 0.5 * (cur.X + nxt.X) * segLen;
                    weightedY += 0.5 * (cur.Y + nxt.Y) * segLen;
                    totalLength += segLen;
                }
            }
            return totalLength > 1e-9
                ? new Position(weightedX / totalLength, weightedY / totalLength)
                : new Position(sumX / count, sumY / count);
        }

        return new Position(
            boundingX + (Math.Max(0, boundingWidth - 1) * 0.5),
            boundingY + (Math.Max(0, boundingHeight - 1) * 0.5));
    }

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        switch (raw)
        {
            case int i: value = i; return true;
            case long l when l is >= int.MinValue and <= int.MaxValue: value = (int)l; return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(d); return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f is >= int.MinValue and <= int.MaxValue:
                value = (int)Math.Round(f); return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p):
                value = p; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji): value = ji; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi):
                value = jsi; return true;
            default: value = default; return false;
        }
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        const NumberStyles floatStyle = NumberStyles.Float;
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s when double.TryParse(s.Trim(), floatStyle, CultureInfo.InvariantCulture, out var p):
                value = p; return double.IsFinite(p);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                double.TryParse(je.GetString()?.Trim(), floatStyle, CultureInfo.InvariantCulture, out var jsd):
                value = jsd; return double.IsFinite(jsd);
            default: value = double.NaN; return false;
        }
    }

    private static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        switch (raw)
        {
            case bool b: value = b; return true;
            case string s when bool.TryParse(s.Trim(), out var p): value = p; return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je: value = je.GetBoolean(); return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jsb):
                value = jsb; return true;
            default: value = default; return false;
        }
    }

    private static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        var raw = FindRaw(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        if (raw is string text) { value = text.Trim(); return value.Length > 0; }
        if (raw is JsonElement { ValueKind: JsonValueKind.String } je) { value = (je.GetString() ?? string.Empty).Trim(); return value.Length > 0; }
        value = Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
        return false;
    }

    private static object? FindRaw(Operator op, string name) =>
        op.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool Fail(string message, out string error) { error = message; return false; }

    private static bool TryParseMode(string raw, out ContourRetrievalModeKind mode)
    {
        (var ok, mode) = raw.ToLowerInvariant() switch
        {
            "external" => (true, ContourRetrievalModeKind.External),
            "list" => (true, ContourRetrievalModeKind.List),
            "tree" => (true, ContourRetrievalModeKind.Tree),
            _ => (false, default)
        };
        return ok;
    }

    private static bool TryParseMethod(string raw, out ContourApproximationMethodKind method)
    {
        (var ok, method) = raw.ToLowerInvariant() switch
        {
            "simple" => (true, ContourApproximationMethodKind.Simple),
            "none" => (true, ContourApproximationMethodKind.None),
            _ => (false, default)
        };
        return ok;
    }

    private static bool TryParseThresholdMode(string raw, out ContourThresholdModeKind mode, out string canonical)
    {
        (var ok, mode, canonical) = raw.ToLowerInvariant() switch
        {
            "manual" => (true, ContourThresholdModeKind.Manual, "Manual"),
            "otsu" => (true, ContourThresholdModeKind.Otsu, "Otsu"),
            "adaptivemean" => (true, ContourThresholdModeKind.AdaptiveMean, "AdaptiveMean"),
            "adaptivegaussian" => (true, ContourThresholdModeKind.AdaptiveGaussian, "AdaptiveGaussian"),
            "inputbinary" => (true, ContourThresholdModeKind.InputBinary, "InputBinary"),
            _ => (false, default, string.Empty)
        };
        return ok;
    }
}

public sealed class FindContoursImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_32F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType, IReadOnlyList<string> imageInputPorts, OperatorLifecycle lifecycle)
    {
        var variants = new List<ImageContractVariant>();
        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                variants.Add(new("Default", depth, ch,
                    "Input is converted to grayscale and quantized to CV_8UC1 before thresholding and contour tracing.",
                    ImageContractAdmission.Allowed,
                    depth == "CV_8U" && ch == 1 ? ImageContractVerification.VerifiedSupport : ImageContractVerification.VerifiedConversion,
                    "C3/C4 -> Gray; non-8U gray -> per-image affine range quantization to CV_8UC1 (InputBinary preserves exact non-zero mask).",
                    "Output Image is CV_8UC3 visualization; Contours and summaries are pixel geometry.",
                    "8-bit 0..255 threshold working domain.",
                    depth == "CV_32F" ? ImageContractInputValuePolicy.RejectNonFinite : ImageContractInputValuePolicy.Any,
                    "IMAGE_NONFINITE_INPUT", "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }
            variants.Add(CreateRejected(depth, 2, "Unsupported 2-channel image layout.", "IMAGE_CHANNELS_UNSUPPORTED"));
        }
        foreach (var depth in RejectedDepths)
            foreach (var ch in new[] { 1, 2, 3, 4 })
                variants.Add(CreateRejected(depth, ch, "Unsupported bit depth for contour thresholding.", "IMAGE_DEPTH_UNSUPPORTED"));

        return imageInputPorts.Select(port => new ImageInputContract(
            port, AllowedDepths, [1, 3, 4], ["CV_8U"],
            "Verified support for 8U/16U/32F grayscale, BGR, and BGRA inputs.",
            "Explicit color-to-gray conversion and per-image affine range quantization to CV_8UC1 before thresholding.",
            "Visualization Image output is always CV_8UC3.",
            "8-bit 0..255 threshold domain (InputBinary checks non-zero foreground directly).",
            variants, "RejectNaNAndInfinityForFloatingVariants", "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static ImageContractVariant CreateRejected(string depth, int channels, string condition, string code) =>
        new("Default", depth, channels, condition, ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection, "None", "No output; rejected before the native image call.",
            "Not applicable.", ImageContractInputValuePolicy.Any, code, "E2_OPERATOR_AND_PACKAGE_TESTS");
}
