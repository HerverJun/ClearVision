using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct AnomalyPatchRect(int X, int Y, int Width, int Height);

internal readonly record struct AnomalyDistanceStats(double Mean, double Std);

/// <summary>
/// 异常检测算子纯托管核心逻辑（零 OpenCvSharp / 零 ONNX Runtime 原生依赖）：
/// 负责输入端口大小写原位规范化与冲突拦截、参数规范化与有限值边界校验、
/// 网格/Patch 分块坐标计算、特征 L2 归一化、Coreset 选择、距离统计与归一化、
/// 以及零范数 / 零方差 / NaN / Infinity 退化防护。
/// </summary>
internal static class AnomalyDetectionCore
{
    internal const string ImagePortName = "Image";
    internal const string NormalImagesPortName = "NormalImages";

    internal const string ModeInference = "inference";
    internal const string ModeTrain = "train";

    internal const string BackboneSimplePatchCore = "simple_patchcore";
    internal const string BackboneAliasPatchCore = "patchcore";

    internal const string FeatureExtractorLabGradientStats = "lab_gradient_stats";
    internal const string FeatureExtractorOnnxEmbedding = "onnx_embedding";
    internal const string FeatureExtractorOnnxFeatureMap = "onnx_feature_map";

    internal const string CandidateProfileDefault = "default";
    internal const string CandidateProfileMvtecLiteV2 = "mvtec_lite_v2";
    internal const string CandidateFallbackUseDefault = "UseDefault";
    internal const string CandidateFallbackFail = "Fail";

    internal const int MvtecLiteV2PatchSize = 16;
    internal const int MvtecLiteV2PatchStride = 8;
    internal const double MvtecLiteV2CoresetRatio = 0.02;
    internal const double MvtecLiteV2Threshold = 0.10;

    internal const int MinPatchSize = 4;
    internal const int MaxPatchSize = 256;
    internal const int MinPatchStride = 1;
    internal const int MaxPatchStride = 256;
    internal const double MinCoresetRatio = 0.01;
    internal const double MaxCoresetRatio = 1.0;
    internal const double MinThreshold = 0.0;
    internal const double MaxThreshold = 1.0;
    internal const double MinNormEpsilon = 1e-12;
    internal const double MinDistanceSpan = 1e-6;

    private static readonly string[] DeclaredInputPorts =
    [
        ImagePortName,
        NormalImagesPortName
    ];

    /// <summary>
    /// 原位规范化所有已声明输入端口（Image、NormalImages）的大小写键名，并拦截大小写重复键冲突。
    /// 保留未识别的框架扩展键（兼容 FlowExecutionService.PrepareOperatorInputs 注入），严禁克隆新字典。
    /// </summary>
    internal static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        foreach (var canonicalPort in DeclaredInputPorts)
        {
            if (!TryNormalizeSinglePort(inputs, canonicalPort, out error))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryNormalizeSinglePort(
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

    internal static string NormalizeMode(string? raw)
    {
        return string.IsNullOrWhiteSpace(raw)
            ? ModeInference
            : raw.Trim().ToLowerInvariant();
    }

    internal static bool IsSupportedMode(string? mode)
    {
        return mode is ModeInference or ModeTrain;
    }

    internal static string NormalizeCandidateProfile(string? raw)
    {
        return string.IsNullOrWhiteSpace(raw)
            ? CandidateProfileDefault
            : raw.Trim().ToLowerInvariant();
    }

    internal static bool IsSupportedCandidateProfile(string? profile)
    {
        return profile is CandidateProfileDefault or CandidateProfileMvtecLiteV2;
    }

    internal static string NormalizeCandidateFallbackMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return CandidateFallbackUseDefault;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "usedefault" or "use_default" or "use-default" => CandidateFallbackUseDefault,
            "fail" => CandidateFallbackFail,
            _ => raw.Trim()
        };
    }

    internal static bool IsSupportedCandidateFallbackMode(string? fallbackMode)
    {
        return fallbackMode is CandidateFallbackUseDefault or CandidateFallbackFail;
    }

    internal static bool IsSupportedBackbone(string? backbone)
    {
        if (string.IsNullOrWhiteSpace(backbone))
        {
            return true;
        }

        var trimmed = backbone.Trim();
        return string.Equals(trimmed, BackboneSimplePatchCore, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, BackboneAliasPatchCore, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSupportedFeatureExtractor(string? featureExtractorId)
    {
        if (string.IsNullOrWhiteSpace(featureExtractorId))
        {
            return true;
        }

        var trimmed = featureExtractorId.Trim();
        return string.Equals(trimmed, FeatureExtractorLabGradientStats, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, FeatureExtractorOnnxEmbedding, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, FeatureExtractorOnnxFeatureMap, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool RequiresOnnxEmbedding(string? featureExtractorId)
    {
        var trimmed = featureExtractorId?.Trim();
        return string.Equals(trimmed, FeatureExtractorOnnxEmbedding, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, FeatureExtractorOnnxFeatureMap, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryValidatePatchGeometry(int patchSize, int patchStride, out string error)
    {
        if (patchSize < MinPatchSize || patchSize > MaxPatchSize)
        {
            error = $"PatchSize must be between {MinPatchSize} and {MaxPatchSize} (got {patchSize}).";
            return false;
        }

        if (patchStride < MinPatchStride || patchStride > MaxPatchStride)
        {
            error = $"PatchStride must be between {MinPatchStride} and {MaxPatchStride} (got {patchStride}).";
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryValidateCoresetRatio(double coresetRatio, out double validated, out string error)
    {
        validated = 0d;
        if (!double.IsFinite(coresetRatio))
        {
            error = $"CoresetRatio must be a finite number (got {coresetRatio}).";
            return false;
        }

        if (coresetRatio < MinCoresetRatio || coresetRatio > MaxCoresetRatio)
        {
            error = $"CoresetRatio must be between {MinCoresetRatio} and {MaxCoresetRatio} (got {coresetRatio}).";
            return false;
        }

        validated = coresetRatio;
        error = string.Empty;
        return true;
    }

    internal static bool TryValidateThreshold(double threshold, out double validated, out string error)
    {
        validated = 0d;
        if (!double.IsFinite(threshold))
        {
            error = $"Threshold must be a finite number (got {threshold}).";
            return false;
        }

        if (threshold < MinThreshold || threshold > MaxThreshold)
        {
            error = $"Threshold must be between {MinThreshold} and {MaxThreshold} (got {threshold}).";
            return false;
        }

        validated = threshold;
        error = string.Empty;
        return true;
    }

    internal static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = defaultValue;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
        if (param is null)
        {
            return true;
        }

        var value = param.GetValue();
        if (value is null)
        {
            return true;
        }

        if (value is JsonElement je)
        {
            if (je.ValueKind == JsonValueKind.Null)
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out result))
            {
                return true;
            }

            if (je.ValueKind == JsonValueKind.String &&
                int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            error = $"{paramName} must be a valid integer.";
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
                error = $"{paramName} must be a valid integer.";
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
        ArgumentNullException.ThrowIfNull(@operator);
        result = defaultValue;
        error = string.Empty;

        var param = @operator.Parameters.FirstOrDefault(p =>
            string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
        if (param is null)
        {
            return true;
        }

        var value = param.GetValue();
        if (value is null)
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
                double.TryParse(je.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }

            error = $"{paramName} must be a finite number.";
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
                error = $"{paramName} must be a finite number.";
                return false;
        }
    }

    internal static bool TryValidateScalarParameters(
        string mode,
        string candidateProfile,
        string candidateFallbackMode,
        string backbone,
        string featureExtractorId,
        int patchSize,
        int patchStride,
        double coresetRatio,
        double threshold,
        out string error)
    {
        if (!IsSupportedMode(mode))
        {
            error = "Mode must be 'inference' or 'train'.";
            return false;
        }

        if (!IsSupportedCandidateProfile(candidateProfile))
        {
            error = "CandidateProfile must be 'default' or 'mvtec_lite_v2'.";
            return false;
        }

        if (!IsSupportedCandidateFallbackMode(candidateFallbackMode))
        {
            error = "CandidateFallbackMode must be 'UseDefault' or 'Fail'.";
            return false;
        }

        if (!IsSupportedBackbone(backbone))
        {
            error = "Backbone currently supports 'simple_patchcore' only.";
            return false;
        }

        if (!IsSupportedFeatureExtractor(featureExtractorId))
        {
            error = "FeatureExtractorId currently supports 'lab_gradient_stats' or 'onnx_embedding' only.";
            return false;
        }

        if (!TryValidatePatchGeometry(patchSize, patchStride, out error))
        {
            return false;
        }

        if (!TryValidateCoresetRatio(coresetRatio, out _, out error))
        {
            return false;
        }

        if (!TryValidateThreshold(threshold, out _, out error))
        {
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static bool IsMvtecLiteV2Compatible(
        int patchSize,
        int patchStride,
        string? backbone,
        string? featureExtractorId,
        out string fallbackReason)
    {
        if (patchSize != MvtecLiteV2PatchSize)
        {
            fallbackReason = $"Feature bank patch size {patchSize} does not match mvtec_lite_v2 patch size {MvtecLiteV2PatchSize}.";
            return false;
        }

        if (patchStride != MvtecLiteV2PatchStride)
        {
            fallbackReason = $"Feature bank patch stride {patchStride} does not match mvtec_lite_v2 patch stride {MvtecLiteV2PatchStride}.";
            return false;
        }

        if (!string.Equals(backbone, BackboneSimplePatchCore, StringComparison.OrdinalIgnoreCase))
        {
            fallbackReason = $"Feature bank backbone '{backbone}' does not match mvtec_lite_v2 backbone '{BackboneSimplePatchCore}'.";
            return false;
        }

        if (!string.Equals(featureExtractorId, FeatureExtractorLabGradientStats, StringComparison.OrdinalIgnoreCase))
        {
            fallbackReason = $"Feature bank extractor '{featureExtractorId}' does not match mvtec_lite_v2 extractor '{FeatureExtractorLabGradientStats}'.";
            return false;
        }

        fallbackReason = string.Empty;
        return true;
    }

    /// <summary>
    /// 将阈值安全钳制到 [0, 1] 有限区间；NaN / 负无穷 / 正无穷防护。
    /// </summary>
    internal static float ClampThreshold(double threshold)
    {
        if (double.IsNaN(threshold))
        {
            return (float)MaxThreshold;
        }

        if (double.IsNegativeInfinity(threshold))
        {
            return (float)MinThreshold;
        }

        if (double.IsPositiveInfinity(threshold))
        {
            return (float)MaxThreshold;
        }

        return (float)Math.Clamp(threshold, MinThreshold, MaxThreshold);
    }

    /// <summary>
    /// 枚举一维滑窗起始坐标；防非正尺寸退化，覆盖非整除末尾余数边界。
    /// </summary>
    internal static List<int> EnumeratePatchPositions(int length, int patchSize, int stride)
    {
        var positions = new List<int>();
        if (length <= 0 || patchSize <= 0)
        {
            return positions;
        }

        var safeStride = Math.Max(1, stride);
        if (length <= patchSize)
        {
            positions.Add(0);
            return positions;
        }

        for (var start = 0; start <= length - patchSize; start += safeStride)
        {
            positions.Add(start);
        }

        if (positions[^1] != length - patchSize)
        {
            positions.Add(length - patchSize);
        }

        return positions;
    }

    /// <summary>
    /// 计算图像上的二维 Patch 分块矩形集合，保证所有矩形宽/高 > 0 且不越界。
    /// 当图像尺寸小于 requestedPatchSize 时自动退化为单块覆盖短边正方形区域。
    /// </summary>
    internal static List<AnomalyPatchRect> ComputePatchRegions(
        int imageWidth,
        int imageHeight,
        int requestedPatchSize,
        int requestedStride)
    {
        var regions = new List<AnomalyPatchRect>();
        if (imageWidth <= 0 || imageHeight <= 0 || requestedPatchSize <= 0)
        {
            return regions;
        }

        var effectivePatchSize = Math.Min(Math.Min(requestedPatchSize, imageHeight), imageWidth);
        if (effectivePatchSize <= 0)
        {
            return regions;
        }

        var safeStride = Math.Max(1, requestedStride);
        var positionsY = EnumeratePatchPositions(imageHeight, effectivePatchSize, safeStride);
        var positionsX = EnumeratePatchPositions(imageWidth, effectivePatchSize, safeStride);

        foreach (var y in positionsY)
        {
            foreach (var x in positionsX)
            {
                regions.Add(new AnomalyPatchRect(x, y, effectivePatchSize, effectivePatchSize));
            }
        }

        return regions;
    }

    internal static bool HasNonFiniteValues(IReadOnlyList<float> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (!float.IsFinite(values[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 原位 L2 归一化特征向量（使用 double 累加防溢出）；
    /// 对零范数、非有限值（NaN/Infinity）退化安全防护，避免产生 NaN 污染下游距离计算。
    /// </summary>
    internal static bool NormalizeL2InPlace(float[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Length == 0)
        {
            return false;
        }

        double sum = 0d;
        for (var i = 0; i < values.Length; i++)
        {
            double v = values[i];
            if (!double.IsFinite(v))
            {
                return false;
            }

            sum += v * v;
        }

        if (!double.IsFinite(sum))
        {
            return false;
        }

        var norm = Math.Sqrt(sum);
        if (!double.IsFinite(norm) || norm <= MinNormEpsilon)
        {
            return false;
        }

        var inv = 1.0 / norm;
        for (var i = 0; i < values.Length; i++)
        {
            var normalized = (float)(values[i] * inv);
            if (!float.IsFinite(normalized))
            {
                return false;
            }

            values[i] = normalized;
        }

        return true;
    }

    internal static double SquaredNorm(IReadOnlyList<float> feature)
    {
        double sum = 0d;
        for (var i = 0; i < feature.Count; i++)
        {
            double v = feature[i];
            if (!double.IsFinite(v))
            {
                return double.NaN;
            }

            sum += v * v;
        }

        return sum;
    }

    internal static double SquaredDistance(IReadOnlyList<float> left, IReadOnlyList<float> right)
    {
        double sum = 0d;
        var length = Math.Min(left.Count, right.Count);
        for (var i = 0; i < length; i++)
        {
            double l = left[i];
            double r = right[i];
            if (!double.IsFinite(l) || !double.IsFinite(r))
            {
                return double.NaN;
            }

            var delta = l - r;
            sum += delta * delta;
        }

        return sum;
    }

    internal static AnomalyDistanceStats ComputeDistanceStats(IReadOnlyList<double> distances)
    {
        if (distances.Count == 0)
        {
            return new AnomalyDistanceStats(0d, 0d);
        }

        double sum = 0d;
        var finiteCount = 0;
        for (var i = 0; i < distances.Count; i++)
        {
            var d = distances[i];
            if (!double.IsFinite(d) || d < 0d)
            {
                continue;
            }

            sum += d;
            finiteCount++;
        }

        if (finiteCount == 0)
        {
            return new AnomalyDistanceStats(0d, 0d);
        }

        var mean = sum / finiteCount;
        double varSum = 0d;
        for (var i = 0; i < distances.Count; i++)
        {
            var d = distances[i];
            if (!double.IsFinite(d) || d < 0d)
            {
                continue;
            }

            var delta = d - mean;
            varSum += delta * delta;
        }

        var std = Math.Sqrt(Math.Max(0d, varSum / finiteCount));
        return new AnomalyDistanceStats(
            double.IsFinite(mean) ? mean : 0d,
            double.IsFinite(std) ? std : 0d);
    }

    /// <summary>
    /// 将最近邻欧氏距离归一化到 [0, 1] 有限异常分数域；
    /// 对零方差、零基线、NaN/Infinity 做安全退化防护。
    /// </summary>
    internal static float NormalizeDistance(double distance, double meanNearestDistance, double stdNearestDistance)
    {
        if (double.IsNaN(distance) || double.IsPositiveInfinity(distance))
        {
            return 1f;
        }

        if (double.IsNegativeInfinity(distance) || distance <= 0d)
        {
            return 0f;
        }

        var safeMean = double.IsFinite(meanNearestDistance) && meanNearestDistance > 0d
            ? meanNearestDistance
            : 0d;
        var safeStd = double.IsFinite(stdNearestDistance) && stdNearestDistance > 0d
            ? stdNearestDistance
            : 0d;

        var span = Math.Max(MinDistanceSpan, safeStd * 3.0 + safeMean);
        var normalized = (distance - safeMean) / span;
        if (!double.IsFinite(normalized))
        {
            return distance > safeMean ? 1f : 0f;
        }

        return (float)Math.Clamp(normalized, 0d, 1d);
    }

    internal static double ComputeNearestDistance(IReadOnlyList<float> feature, IReadOnlyList<float[]> bank)
    {
        if (bank.Count == 0 || HasNonFiniteValues(feature))
        {
            return double.PositiveInfinity;
        }

        var best = double.PositiveInfinity;
        for (var i = 0; i < bank.Count; i++)
        {
            var sq = SquaredDistance(feature, bank[i]);
            if (!double.IsFinite(sq) || sq < 0d)
            {
                continue;
            }

            var dist = Math.Sqrt(sq);
            if (dist < best)
            {
                best = dist;
            }
        }

        return best;
    }

    internal static List<double> ComputeNearestNeighborDistances(IReadOnlyList<float[]> features, bool includeSelf)
    {
        var distances = new List<double>(features.Count);
        for (var i = 0; i < features.Count; i++)
        {
            var best = double.PositiveInfinity;
            for (var j = 0; j < features.Count; j++)
            {
                if (!includeSelf && i == j)
                {
                    continue;
                }

                var sq = SquaredDistance(features[i], features[j]);
                if (!double.IsFinite(sq) || sq < 0d)
                {
                    continue;
                }

                var dist = Math.Sqrt(sq);
                if (dist < best)
                {
                    best = dist;
                }
            }

            if (double.IsFinite(best))
            {
                distances.Add(best);
            }
        }

        return distances;
    }

    /// <summary>
    /// 使用最远点贪心 Coreset 算法选择代表性特征索引；防 NaN ratio 与非有限范数污染。
    /// </summary>
    internal static List<int> SelectCoresetIndices(IReadOnlyList<float[]> features, double ratio)
    {
        if (features.Count == 0)
        {
            throw new InvalidOperationException("Feature collection is empty.");
        }

        var finiteIndices = new List<int>(features.Count);
        var seedIndex = -1;
        var bestNorm = double.NegativeInfinity;
        for (var i = 0; i < features.Count; i++)
        {
            var norm = SquaredNorm(features[i]);
            if (!double.IsFinite(norm))
            {
                continue;
            }

            finiteIndices.Add(i);
            if (norm > bestNorm)
            {
                bestNorm = norm;
                seedIndex = i;
            }
        }

        if (finiteIndices.Count == 0)
        {
            throw new InvalidOperationException("Feature collection contains no finite feature vectors.");
        }

        var safeRatio = double.IsFinite(ratio) ? ratio : MinCoresetRatio;
        var sampleCount = Math.Clamp(
            (int)Math.Round(finiteIndices.Count * Math.Clamp(safeRatio, 1d / finiteIndices.Count, 1d)),
            1,
            finiteIndices.Count);

        if (sampleCount >= finiteIndices.Count)
        {
            return finiteIndices;
        }

        var selected = new List<int>(sampleCount);
        var selectedFlags = new bool[features.Count];
        for (var i = 0; i < features.Count; i++)
        {
            if (!double.IsFinite(SquaredNorm(features[i])))
            {
                selectedFlags[i] = true;
            }
        }

        var minDistancesToSelected = new double[features.Count];
        Array.Fill(minDistancesToSelected, double.PositiveInfinity);

        selectedFlags[seedIndex] = true;
        selected.Add(seedIndex);
        UpdateMinDistances(features, selectedFlags, minDistancesToSelected, features[seedIndex]);

        while (selected.Count < sampleCount)
        {
            var bestIndex = -1;
            var bestDistance = double.NegativeInfinity;

            for (var i = 0; i < features.Count; i++)
            {
                if (selectedFlags[i])
                {
                    continue;
                }

                var d = minDistancesToSelected[i];
                if (double.IsFinite(d) && d > bestDistance)
                {
                    bestDistance = d;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0)
            {
                break;
            }

            selectedFlags[bestIndex] = true;
            selected.Add(bestIndex);
            UpdateMinDistances(features, selectedFlags, minDistancesToSelected, features[bestIndex]);
        }

        return selected;
    }

    private static void UpdateMinDistances(
        IReadOnlyList<float[]> features,
        IReadOnlyList<bool> selectedFlags,
        double[] minDistancesToSelected,
        IReadOnlyList<float> selectedFeature)
    {
        for (var i = 0; i < features.Count; i++)
        {
            if (selectedFlags[i])
            {
                minDistancesToSelected[i] = 0d;
                continue;
            }

            var distance = SquaredDistance(features[i], selectedFeature);
            if (double.IsFinite(distance) && distance < minDistancesToSelected[i])
            {
                minDistancesToSelected[i] = distance;
            }
        }
    }

    internal static bool IsScoreAnomaly(float score, float threshold)
    {
        var clampedThreshold = ClampThreshold(threshold);
        if (!float.IsFinite(score))
        {
            return true;
        }

        return score >= clampedThreshold;
    }

    internal readonly record struct SpatialFeatureMapTensor(float[] Values, int Channels, int Height, int Width);

    internal readonly record struct SpatialPatchFeature(AnomalyPatchRect Region, float[] Feature);

    /// <summary>
    /// 纯托管多尺度空间特征图解码与融合（标准 PatchCore 整图一次前向核心）：
    /// 支持单层或多层 [1, C, H', W'] NCHW 特征图，以最细空间网格为基准对齐并拼接通道向量，
    /// 对每个空间网格执行 L2 归一化并映射回原图像素坐标区域。
    /// </summary>
    internal static List<SpatialPatchFeature> MergeMultiScaleFeatureMaps(
        IReadOnlyList<SpatialFeatureMapTensor> maps,
        int imageWidth,
        int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(maps);
        if (maps.Count == 0)
        {
            throw new InvalidOperationException("At least one spatial feature map tensor is required.");
        }

        if (imageWidth <= 0 || imageHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(imageWidth), "Image dimensions must be positive.");
        }

        var targetH = 0;
        var targetW = 0;
        var totalChannels = 0;

        foreach (var map in maps)
        {
            if (map.Channels <= 0 || map.Height <= 0 || map.Width <= 0)
            {
                throw new InvalidOperationException($"Invalid feature map shape [{map.Channels}, {map.Height}, {map.Width}].");
            }

            var expectedLen = checked(map.Channels * map.Height * map.Width);
            if (map.Values == null || map.Values.Length < expectedLen)
            {
                throw new InvalidOperationException($"Feature map value buffer too short. Expected at least {expectedLen}, got {map.Values?.Length ?? 0}.");
            }

            if (map.Height > targetH) targetH = map.Height;
            if (map.Width > targetW) targetW = map.Width;
            totalChannels = checked(totalChannels + map.Channels);
        }

        var result = new List<SpatialPatchFeature>(checked(targetH * targetW));
        for (var gy = 0; gy < targetH; gy++)
        {
            var y0 = (int)Math.Floor(gy * (double)imageHeight / targetH);
            var y1 = (int)Math.Ceiling((gy + 1) * (double)imageHeight / targetH);
            y0 = Math.Clamp(y0, 0, Math.Max(0, imageHeight - 1));
            var rectH = Math.Clamp(y1 - y0, 1, imageHeight - y0);

            for (var gx = 0; gx < targetW; gx++)
            {
                var x0 = (int)Math.Floor(gx * (double)imageWidth / targetW);
                var x1 = (int)Math.Ceiling((gx + 1) * (double)imageWidth / targetW);
                x0 = Math.Clamp(x0, 0, Math.Max(0, imageWidth - 1));
                var rectW = Math.Clamp(x1 - x0, 1, imageWidth - x0);

                var feature = new float[totalChannels];
                var channelOffset = 0;

                foreach (var map in maps)
                {
                    var sy = Math.Clamp((int)Math.Floor((gy + 0.5) * map.Height / targetH), 0, map.Height - 1);
                    var sx = Math.Clamp((int)Math.Floor((gx + 0.5) * map.Width / targetW), 0, map.Width - 1);
                    var spatialPlane = map.Height * map.Width;
                    var spatialOffset = sy * map.Width + sx;

                    for (var c = 0; c < map.Channels; c++)
                    {
                        var val = map.Values[c * spatialPlane + spatialOffset];
                        feature[channelOffset + c] = float.IsFinite(val) ? val : 0f;
                    }

                    channelOffset += map.Channels;
                }

                // L2 归一化局部拼接特征向量
                double normSq = 0.0;
                for (var i = 0; i < feature.Length; i++)
                {
                    normSq += feature[i] * (double)feature[i];
                }

                if (normSq > MinNormEpsilon)
                {
                    var invNorm = (float)(1.0 / Math.Sqrt(normSq));
                    for (var i = 0; i < feature.Length; i++)
                    {
                        feature[i] *= invNorm;
                    }
                }

                result.Add(new SpatialPatchFeature(new AnomalyPatchRect(x0, y0, rectW, rectH), feature));
            }
        }

        return result;
    }

    internal static SpatialFeatureMapTensor ParseSpatialFeatureMap(float[] values, IReadOnlyList<int> dimensions)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(dimensions);

        if (dimensions.Count == 4 && dimensions[0] == 1 && dimensions[1] > 0 && dimensions[2] > 0 && dimensions[3] > 0)
        {
            return new SpatialFeatureMapTensor(values, dimensions[1], dimensions[2], dimensions[3]);
        }

        if (dimensions.Count == 3 && dimensions[0] > 0 && dimensions[1] > 0 && dimensions[2] > 0)
        {
            return new SpatialFeatureMapTensor(values, dimensions[0], dimensions[1], dimensions[2]);
        }

        throw new InvalidOperationException(
            $"onnx_feature_map expects 4D [1, C, H, W] or 3D [C, H, W] spatial outputs, got [{string.Join(", ", dimensions)}].");
    }
}
