using System.Globalization;
using System.Numerics;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct PyramidShapeMatchLineSegment(int X1, int Y1, int X2, int Y2);

internal static class PyramidShapeMatchCore
{
    public const int MinTopLevelSide = 8;
    public const int MinTopLevelFeatures = 4;
    public const int DefaultFourierDescriptorCount = 10;
    public const int MaxCanvasDimension = 32768;
    public const int LineBisectSpan = 8192;

    internal readonly record struct PyramidShapeMatchParameters(
        string TemplatePath, double MinScore, string MatchMode,
        int AngleRange, int AngleStep, int PyramidLevels, int MagnitudeThreshold,
        double WeakThreshold, double StrongThreshold, int NumFeatures, int SpreadT, int MaxMatches,
        string DescriptorTypes, bool UseHuMoments, bool UseFourierDescriptors, bool PreFilterArea, double AreaTolerance)
    {
        public bool IsShapeDescriptorMode => MatchMode.Equals("ShapeDescriptor", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSingleInputPort(inputs, "Image", out errorMessage) &&
               TryNormalizeSingleInputPort(inputs, "Template", out errorMessage);
    }

    private static bool TryNormalizeSingleInputPort(
        Dictionary<string, object> inputs,
        string canonicalName,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        string? matchedKey = null;
        foreach (var key in inputs.Keys)
        {
            if (!key.Equals(canonicalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (matchedKey is not null)
            {
                errorMessage = $"检测到重复或大小写冲突的输入端口键: '{matchedKey}' 与 '{key}'，请仅提供一个 '{canonicalName}' 键。";
                return false;
            }

            matchedKey = key;
        }

        if (matchedKey is null || matchedKey.Equals(canonicalName, StringComparison.Ordinal))
        {
            return true;
        }

        var value = inputs[matchedKey];
        inputs.Remove(matchedKey);
        inputs[canonicalName] = value;
        return true;
    }

    public static IReadOnlyList<PyramidShapeMatchLineSegment> BisectLineSegment(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan = LineBisectSpan)
    {
        var safeSpan = Math.Max(1, maxSpan);
        var result = new List<PyramidShapeMatchLineSegment>();
        BisectRecursive(x1, y1, x2, y2, safeSpan, result);
        return result;
    }

    private static void BisectRecursive(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan,
        List<PyramidShapeMatchLineSegment> output)
    {
        var dx = Math.Abs((long)x2 - x1);
        var dy = Math.Abs((long)y2 - y1);
        if (dx <= maxSpan && dy <= maxSpan)
        {
            output.Add(new PyramidShapeMatchLineSegment(x1, y1, x2, y2));
            return;
        }

        var mx = (int)(((long)x1 + x2) / 2);
        var my = (int)(((long)y1 + y2) / 2);
        BisectRecursive(x1, y1, mx, my, maxSpan, output);
        BisectRecursive(mx, my, x2, y2, maxSpan, output);
    }

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseAndValidateParameters(@operator, out _, out var error) ? ValidationResult.Valid() : ValidationResult.Invalid(error);

    public static bool TryParseAndValidateParameters(Operator @operator, out PyramidShapeMatchParameters parameters, out string errorMessage)
    {
        parameters = default;
        errorMessage = string.Empty;
        var templatePath = ReadStringParam(@operator, "TemplatePath", string.Empty);
        var rawMode = ReadStringParam(@operator, "MatchMode", "Template").Trim();
        var canonicalMode = rawMode.Equals("Template", StringComparison.OrdinalIgnoreCase) ? "Template"
            : rawMode.Equals("ShapeDescriptor", StringComparison.OrdinalIgnoreCase) ? "ShapeDescriptor" : string.Empty;
        if (canonicalMode.Length == 0) { errorMessage = "匹配模式必须为 Template 或 ShapeDescriptor"; return false; }
        if (!CheckDouble(@operator, "MinScore", 80.0, 0.0, 100.0, "最小分数必须在 0-100 之间", out var minScore, ref errorMessage) ||
            !CheckInt(@operator, "MaxMatches", 10, 1, 100, "最大匹配数必须在 1-100 之间", out var maxMatches, ref errorMessage))
            return false;

        var (angleRange, angleStep, pyramidLevels, magnitudeThreshold, numFeatures, spreadT) = (180, 5, 3, 30, 150, 4);
        var (weakThreshold, strongThreshold) = (30.0, 60.0);
        var (canonicalDescriptors, useHu, useFourier, preFilterArea, areaTolerance) = ("Hu+Fourier", true, true, true, 0.3);

        if (canonicalMode == "Template")
        {
            if (!CheckInt(@operator, "PyramidLevels", 3, 1, 5, "金字塔层数必须在 1-5 之间", out pyramidLevels, ref errorMessage) ||
                !CheckInt(@operator, "NumFeatures", 150, 50, 8191, "特征点数量必须在 50-8191 之间", out numFeatures, ref errorMessage) ||
                !CheckInt(@operator, "SpreadT", 4, 1, 16, "SpreadT 必须在 1-16 之间", out spreadT, ref errorMessage) ||
                !CheckInt(@operator, "AngleRange", 180, 0, 180, "角度范围必须在 0-180 之间", out angleRange, ref errorMessage) ||
                !CheckInt(@operator, "AngleStep", 5, 1, 45, "角度步长必须在 1-45 之间", out angleStep, ref errorMessage) ||
                !CheckInt(@operator, "MagnitudeThreshold", 30, 0, 255, "梯度阈值必须在 0-255 之间", out magnitudeThreshold, ref errorMessage) ||
                !CheckDouble(@operator, "WeakThreshold", 30.0, 0.0, 255.0, "弱梯度阈值必须在 0-255 之间", out weakThreshold, ref errorMessage) ||
                !CheckDouble(@operator, "StrongThreshold", 60.0, 0.0, 255.0, "强梯度阈值必须在 0-255 之间", out strongThreshold, ref errorMessage))
                return false;
            if (weakThreshold > strongThreshold) { errorMessage = "弱梯度阈值不能大于强梯度阈值"; return false; }
        }
        else
        {
            var rawDesc = ReadStringParam(@operator, "DescriptorTypes", "Hu+Fourier").Trim();
            if (rawDesc.Equals("Hu", StringComparison.OrdinalIgnoreCase)) (canonicalDescriptors, useHu, useFourier) = ("Hu", true, false);
            else if (rawDesc.Equals("Fourier", StringComparison.OrdinalIgnoreCase)) (canonicalDescriptors, useHu, useFourier) = ("Fourier", false, true);
            else if (rawDesc.Equals("Hu+Fourier", StringComparison.OrdinalIgnoreCase)) (canonicalDescriptors, useHu, useFourier) = ("Hu+Fourier", true, true);
            else { errorMessage = "描述符类型必须为 Hu、Fourier 或 Hu+Fourier"; return false; }

            if (!TryReadStrictBoolParam(@operator, "PreFilterArea", true, out preFilterArea)) { errorMessage = "PreFilterArea 参数必须为有效的布尔值"; return false; }
            if (preFilterArea && !CheckDouble(@operator, "AreaTolerance", 0.3, 0.0, 1.0, "面积容差必须在 0-1 之间", out areaTolerance, ref errorMessage))
                return false;
        }

        parameters = new PyramidShapeMatchParameters(
            templatePath, minScore, canonicalMode, angleRange, angleStep, pyramidLevels,
            magnitudeThreshold, weakThreshold, strongThreshold, numFeatures, spreadT, maxMatches,
            canonicalDescriptors, useHu, useFourier, preFilterArea, areaTolerance);
        return true;
    }

    public static int ResolveEffectivePyramidLevels(int requestedLevels, int templateWidth, int templateHeight, int minTopLevelSide = MinTopLevelSide)
    {
        var (clampedLevels, minSide) = (Math.Clamp(requestedLevels, 1, 5), Math.Max(5, minTopLevelSide));
        if (templateWidth <= 0 || templateHeight <= 0) return 1;
        var (effective, w, h) = (1, templateWidth, templateHeight);
        while (effective < clampedLevels)
        {
            var (nextW, nextH) = ((w + 1) / 2, (h + 1) / 2);
            if (nextW < minSide || nextH < minSide) break;
            (w, h, effective) = (nextW, nextH, effective + 1);
        }
        return effective;
    }

    public static int ResolveEffectivePyramidLevelsFromFeatureCounts(int geometricMaxLevels, IReadOnlyList<int> featureCountsByLevel, int minTopLevelFeatures = MinTopLevelFeatures)
    {
        var maxLevels = Math.Clamp(geometricMaxLevels, 1, 5);
        if (featureCountsByLevel == null || featureCountsByLevel.Count == 0 || featureCountsByLevel[0] <= 0) return 1;
        var (required, limit, effective) = (Math.Max(1, minTopLevelFeatures), Math.Min(maxLevels, featureCountsByLevel.Count), 1);
        for (var level = 1; level < limit && featureCountsByLevel[level] >= required; level++) effective = level + 1;
        return effective;
    }

    public static string BuildCacheKey(in PyramidShapeMatchParameters p, string templateKey) =>
        p.IsShapeDescriptorMode
            ? p.PreFilterArea
                ? string.Create(CultureInfo.InvariantCulture, $"desc|{templateKey}|{p.DescriptorTypes}|on|{p.AreaTolerance:G17}")
                : $"desc|{templateKey}|{p.DescriptorTypes}|off"
            : string.Create(CultureInfo.InvariantCulture,
                $"tmpl|{templateKey}|{p.PyramidLevels}|{p.AngleRange}|{p.AngleStep}|{p.WeakThreshold:G17}|{p.StrongThreshold:G17}|{p.NumFeatures}|{p.SpreadT}|{p.MagnitudeThreshold}");

    public static Dictionary<string, object> BuildMatcherDiagnostics(in PyramidShapeMatchParameters p, int effectivePyramidLevels)
    {
        var (weak, strong) = ((float)p.WeakThreshold, (float)p.StrongThreshold);
        return new Dictionary<string, object>
        {
            ["Mode"] = p.MatchMode,
            ["AppliedParameters"] = new Dictionary<string, object>
            {
                ["WeakThreshold"] = weak, ["StrongThreshold"] = strong, ["NumFeatures"] = p.NumFeatures, ["SpreadT"] = p.SpreadT,
                ["RequestedPyramidLevels"] = p.PyramidLevels, ["EffectivePyramidLevels"] = p.IsShapeDescriptorMode ? 1 : effectivePyramidLevels
            },
            ["LegacyParameters"] = !p.IsShapeDescriptorMode
                ? new Dictionary<string, object> { ["MagnitudeThreshold"] = p.MagnitudeThreshold, ["Reason"] = "LINEMOD 路径当前以 WeakThreshold/StrongThreshold 为主，MagnitudeThreshold 仅保留兼容诊断。" }
                : new Dictionary<string, object> { ["MagnitudeThreshold"] = p.MagnitudeThreshold, ["WeakThreshold"] = weak, ["StrongThreshold"] = strong, ["NumFeatures"] = p.NumFeatures, ["SpreadT"] = p.SpreadT, ["Reason"] = "ShapeDescriptor 模式下这些 LINEMOD 参数不参与实际匹配。" },
            ["ShapeDescriptorOnly"] = new Dictionary<string, object> { ["PreFilterArea"] = p.PreFilterArea, ["AreaTolerance"] = p.AreaTolerance }
        };
    }

    public static bool IsCandidateAreaAccepted(double templateArea, double candidateArea, bool preFilterArea, double areaTolerance)
    {
        if (!double.IsFinite(candidateArea) || candidateArea < 0.0) return false;
        if (!preFilterArea) return true;
        if (!double.IsFinite(templateArea) || templateArea < 0.0) return false;
        var tol = Math.Clamp(areaTolerance, 0.0, 1.0);
        return candidateArea >= templateArea * (1.0 - tol) && candidateArea <= templateArea * (1.0 + tol);
    }

    public static double[] TransformHuMoments(ReadOnlySpan<double> rawHuMoments)
    {
        var result = new double[7];
        for (var i = 0; i < Math.Min(7, rawHuMoments.Length); i++)
        {
            var v = rawHuMoments[i];
            result[i] = !double.IsFinite(v) || v == 0.0 ? 0.0 : Math.Sign(v) * Math.Log10(1.0 + (Math.Abs(v) / 1e-7));
        }
        return result;
    }

    public static bool TryComputeFourierDescriptors(ReadOnlySpan<(double X, double Y)> contour, int maxDescriptorCount, out double[] descriptors)
    {
        descriptors = Array.Empty<double>();
        var n = contour.Length;
        if (n < 3 || maxDescriptorCount <= 0) return false;

        double cx = 0.0, cy = 0.0, radialEnergy = 0.0;
        for (var i = 0; i < n; i++)
        {
            if (!double.IsFinite(contour[i].X) || !double.IsFinite(contour[i].Y)) return false;
            cx += contour[i].X; cy += contour[i].Y;
        }
        cx /= n; cy /= n;
        for (var i = 0; i < n; i++)
        {
            var (dx, dy) = (contour[i].X - cx, contour[i].Y - cy);
            radialEnergy += (dx * dx) + (dy * dy);
        }
        if (!double.IsFinite(radialEnergy) || radialEnergy <= 1e-12) return false;

        var count = Math.Min(maxDescriptorCount, Math.Max(1, (n - 1) / 2));
        var raw = new double[count];
        for (var idx = 0; idx < count; idx++)
        {
            var (k, sum) = (idx + 1, Complex.Zero);
            for (var i = 0; i < n; i++)
            {
                var angle = -2.0 * Math.PI * k * i / n;
                sum += new Complex(contour[i].X - cx, contour[i].Y - cy) * new Complex(Math.Cos(angle), Math.Sin(angle));
            }
            raw[idx] = sum.Magnitude / n;
        }

        var scaleRef = 0.0;
        for (var i = 0; i < raw.Length; i++)
            if (double.IsFinite(raw[i]) && raw[i] > 1e-10) { scaleRef = raw[i]; break; }
        if (scaleRef <= 1e-10) return false;

        for (var i = 0; i < raw.Length; i++)
            if (!double.IsFinite(raw[i] /= scaleRef)) return false;
        descriptors = raw;
        return true;
    }

    public static double ComputeHuDistance(ReadOnlySpan<double> templateHu, ReadOnlySpan<double> candidateHu) =>
        templateHu.Length < 7 || candidateHu.Length < 7 ? double.PositiveInfinity : ComputeEuclidean(templateHu, candidateHu, 7, true);

    public static double ComputeFourierDistance(ReadOnlySpan<double> templateFourier, ReadOnlySpan<double> candidateFourier)
    {
        var n = Math.Min(templateFourier.Length, candidateFourier.Length);
        return n <= 0 ? double.PositiveInfinity : ComputeEuclidean(templateFourier, candidateFourier, n, true);
    }

    public static double ComputeShapeDescriptorScore(bool useHu, bool useFourier, double huDistance, double fourierDistance)
    {
        if ((!useHu && !useFourier) || (useHu && !double.IsFinite(huDistance)) || (useFourier && !double.IsFinite(fourierDistance))) return 0.0;
        return Math.Clamp(100.0 - (((useHu ? huDistance * 0.5 : 0.0) + (useFourier ? fourierDistance * 0.5 : 0.0)) * 100.0), 0.0, 100.0);
    }

    public static float ComputeSafeScaleRatio(double templateArea, double candidateArea, double templatePerimeter = 0.0, double candidatePerimeter = 0.0) =>
        double.IsFinite(templateArea) && templateArea > 1e-9 && double.IsFinite(candidateArea) && candidateArea > 0.0 ? (float)Math.Sqrt(candidateArea / templateArea)
        : double.IsFinite(templatePerimeter) && templatePerimeter > 1e-9 && double.IsFinite(candidatePerimeter) && candidatePerimeter > 0.0 ? (float)(candidatePerimeter / templatePerimeter)
        : 1.0f;

    public static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
    {
        var raw = GetRawParam(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        switch (raw)
        {
            case int i: value = i; return true;
            case long l when l >= int.MinValue && l <= int.MaxValue: value = (int)l; return true;
            case double d when double.IsFinite(d) && Math.Abs(d - Math.Round(d)) < 1e-9 && d >= int.MinValue && d <= int.MaxValue: value = (int)Math.Round(d); return true;
            case float f when float.IsFinite(f) && Math.Abs(f - Math.Round(f)) < 1e-6 && f >= int.MinValue && f <= int.MaxValue: value = (int)Math.Round(f); return true;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed): value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt32(out var ji): value = ji; return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jsi): value = jsi; return true;
            default: value = default; return false;
        }
    }

    public static bool TryReadStrictDoubleParam(Operator @operator, string paramName, double defaultValue, out double value)
    {
        var raw = GetRawParam(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        switch (raw)
        {
            case double d: value = d; return double.IsFinite(d);
            case float f: value = f; return double.IsFinite(value);
            case int i: value = i; return true;
            case long l: value = l; return true;
            case decimal dec: value = (double)dec; return double.IsFinite(value);
            case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed): value = parsed; return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd): value = jd; return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd): value = jsd; return double.IsFinite(jsd);
            default: value = double.NaN; return false;
        }
    }

    public static bool TryReadStrictBoolParam(Operator @operator, string paramName, bool defaultValue, out bool value)
    {
        var raw = GetRawParam(@operator, paramName);
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null }) { value = defaultValue; return true; }
        switch (raw)
        {
            case bool b: value = b; return true;
            case string s when bool.TryParse(s.Trim(), out var parsed): value = parsed; return true;
            case JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } je: value = je.GetBoolean(); return true;
            case JsonElement { ValueKind: JsonValueKind.String } je when bool.TryParse(je.GetString()?.Trim(), out var jsb): value = jsb; return true;
            default: value = default; return false;
        }
    }

    public static string ReadStringParam(Operator @operator, string paramName, string defaultValue) =>
        GetRawParam(@operator, paramName) switch
        {
            null or JsonElement { ValueKind: JsonValueKind.Null } => defaultValue,
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } je => je.GetString() ?? defaultValue,
            JsonElement je => je.ToString(),
            var other => other.ToString() ?? defaultValue
        };

    private static object? GetRawParam(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool CheckInt(Operator op, string name, int def, int min, int max, string err, out int value, ref string errorMessage)
    {
        if (TryReadStrictIntParam(op, name, def, out value) && value >= min && value <= max) return true;
        errorMessage = err; return false;
    }

    private static bool CheckDouble(Operator op, string name, double def, double min, double max, string err, out double value, ref string errorMessage)
    {
        if (TryReadStrictDoubleParam(op, name, def, out value) && value >= min && value <= max) return true;
        errorMessage = err; return false;
    }

    private static double ComputeEuclidean(ReadOnlySpan<double> a, ReadOnlySpan<double> b, int n, bool normalizeByCount)
    {
        var sum = 0.0;
        for (var i = 0; i < n; i++)
        {
            var diff = a[i] - b[i];
            if (!double.IsFinite(diff)) return double.PositiveInfinity;
            sum += diff * diff;
        }
        return Math.Sqrt(normalizeByCount ? sum / n : sum);
    }
}

public sealed class PyramidShapeMatchImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly string[] DefaultPorts = ["Image", "Template"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : DefaultPorts;
        var variants = new List<ImageContractVariant>(28);

        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AllowedDepths,
            [1, 3, 4],
            "8U grayscale/BGR/BGRA inputs run natively (BGRA normalized to BGR); 16U/16S/32F/64F inputs are converted to 8-bit working domain with BT.601 multi-channel weighting and joint affine range scaling when raw depths match.",
            static (depth, channels) =>
                depth == "CV_8U" && channels is 1 or 3
                    ? ImageContractVerification.VerifiedSupport
                    : ImageContractVerification.VerifiedConversion,
            "CV_8UC4 -> CV_8UC3; multi-channel CV_16S/CV_64F -> BT.601 split luma (CV_32FC1/CV_64FC1); non-8U matching depths -> joint affine range scaling to CV_8UC1.",
            "Visualization output Image is CV_8UC3 for non-8U inputs and matches input CV_8U layout for 8U inputs.",
            "8-bit 0..255 working intensity domain for LINEMOD gradient quantization and contour descriptor extraction.",
            "E2_BATCH10_CONTRACT",
            "IMAGE_NONFINITE_INPUT",
            ImageContractVariantFactory.DefaultValuePolicy));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AllowedDepths,
            [2],
            "Unsupported 2-channel image layout for pyramid shape matching.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_BATCH10_CONTRACT"));

        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Unsupported bit depth for pyramid shape matching.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_BATCH10_CONTRACT"));

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            ["CV_8U"],
            "Verified support for 8U, 16U, 16S, finite 32F, and finite 64F grayscale, BGR, and BGRA inputs.",
            "Explicit BT.601 color-to-luma conversion for multi-channel 16S/64F and joint affine range scaling to CV_8UC1 for matching non-8U depths prior to LINEMOD or ShapeDescriptor matching.",
            "Visualization Image output is CV_8UC3 for non-8U inputs and CV_8U matching input layout for 8U inputs.",
            "8-bit 0..255 working intensity domain.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
