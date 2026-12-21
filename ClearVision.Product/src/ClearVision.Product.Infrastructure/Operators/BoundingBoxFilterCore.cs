// BoundingBoxFilterCore.cs
// 零原生 OpenCV P/Invoke 依赖的候选框筛选（BoundingBoxFilter）纯托管核心与图像契约提供器：
// 1. 严格参数解析（直接读取 Parameter.Value，拦截重复同名参数，CultureInfo.InvariantCulture，关闭 AllowThousands，拒绝 bool 伪造、小数冒充整型及 NaN/±Infinity）
// 2. 模式专属参数物理隔离（仅在对应 FilterMode 下解析与校验，非活跃模式脏参数不影响其他模式校验与执行）
// 3. 多格式检测框严格解析（DetectionList、IEnumerable<DetectionResult>、单个 DetectionResult、泛型/只读/非泛型字典及 JsonElement），拒绝 null 项、NaN/±Infinity 及负宽高
// 4. 双精度防溢出面积计算（(double)Width * (double)Height）、中心点半开区间区域判定、空 TargetClasses 保留全部类别兼容语义
// 5. 纯托管双精度预览 NMS 去重（BuildVisualizationDetections）与 [-16384, 16384] 安全视口裁剪辅助函数（防 OpenCV XY_SHIFT=16 定点回绕溢出）
// 6. 独立可选 Image 端口 28 变体精确图像契约（0 Unknown，无 MinMax 隐式拉伸描述）

using System.Collections;
using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using DetectionResult = ClearVision.Product.Core.ValueObjects.DetectionResult;

namespace ClearVision.Product.Infrastructure.Operators;

internal enum BoundingBoxFilterMode
{
    Area,
    Class,
    Region,
    Score
}

internal readonly record struct BoundingBoxFilterRegion(int X, int Y, int Width, int Height)
{
    public bool IsNonEmpty => Width > 0 && Height > 0;
}

internal readonly record struct BoundingBoxFilterParameters(
    BoundingBoxFilterMode Mode,
    double MinArea,
    double MaxArea,
    double MinScore,
    string TargetClassesRaw,
    IReadOnlySet<string> TargetClasses,
    BoundingBoxFilterRegion Region);

internal readonly record struct BoundingBoxFilterClippedRect(
    int X,
    int Y,
    int Width,
    int Height,
    int LabelX,
    int LabelY);

internal sealed record BoundingBoxFilterEvaluationResult(
    BoundingBoxFilterParameters Parameters,
    List<DetectionResult> InputDetections,
    List<DetectionResult> KeptDetections,
    DetectionList OutputList);

internal static class BoundingBoxFilterCore
{
    public const string DefaultFilterMode = "Area";
    public const double DefaultMinArea = 0.0;
    public const double DefaultMaxArea = 9999999.0;
    public const string DefaultTargetClasses = "";
    public const double DefaultMinScore = 0.0;
    public const double MinScoreLowerBound = 0.0;
    public const double MinScoreUpperBound = 1.0;
    public const int DefaultRegionValue = 0;

    public const int SafeFixedPointDrawLimit = 16_384;
    public const int MaxInputDetections = 1_000_000;
    public const float VisualizationScoreFloor = 0.25f;
    public const double VisualizationIouThreshold = 0.45;

    public const string DepthCv8U = "CV_8U";
    public const string DepthCv16U = "CV_16U";
    public const string DepthCv32F = "CV_32F";

    public const string FailureCodeDepthUnsupported = "IMAGE_DEPTH_UNSUPPORTED";
    public const string FailureCodeChannelsUnsupported = "IMAGE_CHANNELS_UNSUPPORTED";
    public const string FailureCodeNonFiniteInput = "IMAGE_NONFINITE_INPUT";

    public const string MinAreaRuleReasonCode = "BOX_FILTER_AREA_MODE_ONLY";
    public const string MaxAreaRuleReasonCode = "BOX_FILTER_AREA_MODE_ONLY";
    public const string TargetClassesRuleReasonCode = "BOX_FILTER_CLASS_MODE_ONLY";
    public const string RegionRuleReasonCode = "BOX_FILTER_REGION_MODE_ONLY";

    private static readonly string[] NestedDetectionCollectionKeys =
    [
        "Detections",
        "DetectionList",
        "Objects",
        "Defects",
        "Candidates"
    ];

    public static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryParseParameters(
        Operator @operator,
        out BoundingBoxFilterParameters parameters,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        parameters = default;

        if (!TryFindUniqueParameter(@operator, "FilterMode", out var modeParam, out error))
        {
            return false;
        }

        var modeRaw = modeParam is null || IsNullPayload(modeParam.Value)
            ? DefaultFilterMode
            : ConvertModeToString(modeParam.Value);
        if (modeRaw is null || !TryParseFilterMode(modeRaw, out var mode))
        {
            error = "FilterMode must be Area/Class/Region/Score";
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "MinScore", DefaultMinScore, out var minScore, out error))
        {
            return false;
        }

        if (minScore < MinScoreLowerBound || minScore > MinScoreUpperBound)
        {
            error = "MinScore must be within [0, 1]";
            return false;
        }

        // 仅在活跃模式下解析与校验对应专属参数，确保非活跃模式脏参数被物理隔离忽略。
        var minArea = DefaultMinArea;
        var maxArea = DefaultMaxArea;
        if (mode == BoundingBoxFilterMode.Area)
        {
            if (!TryReadStrictDoubleParam(@operator, "MinArea", DefaultMinArea, out minArea, out error) ||
                !TryReadStrictDoubleParam(@operator, "MaxArea", DefaultMaxArea, out maxArea, out error))
            {
                return false;
            }

            if (minArea < 0.0)
            {
                error = "MinArea must be greater than or equal to 0";
                return false;
            }

            if (maxArea < 0.0)
            {
                error = "MaxArea must be greater than or equal to 0";
                return false;
            }

            if (minArea > maxArea)
            {
                error = "MinArea must be less than or equal to MaxArea";
                return false;
            }
        }

        var targetClassesRaw = DefaultTargetClasses;
        HashSet<string> targetClasses = new(StringComparer.OrdinalIgnoreCase);
        if (mode == BoundingBoxFilterMode.Class)
        {
            if (!TryFindUniqueParameter(@operator, "TargetClasses", out var targetParam, out error))
            {
                return false;
            }

            if (targetParam is not null && !IsNullPayload(targetParam.Value))
            {
                if (targetParam.Value is string s)
                {
                    targetClassesRaw = s;
                }
                else if (targetParam.Value is JsonElement { ValueKind: JsonValueKind.String } je)
                {
                    targetClassesRaw = je.GetString() ?? string.Empty;
                }
                else
                {
                    error = "TargetClasses must be a string.";
                    return false;
                }
            }

            targetClasses = targetClassesRaw
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var region = new BoundingBoxFilterRegion(DefaultRegionValue, DefaultRegionValue, DefaultRegionValue, DefaultRegionValue);
        if (mode == BoundingBoxFilterMode.Region)
        {
            if (!TryReadStrictIntParam(@operator, "RegionX", DefaultRegionValue, out var rx, out error) ||
                !TryReadStrictIntParam(@operator, "RegionY", DefaultRegionValue, out var ry, out error) ||
                !TryReadStrictIntParam(@operator, "RegionW", DefaultRegionValue, out var rw, out error) ||
                !TryReadStrictIntParam(@operator, "RegionH", DefaultRegionValue, out var rh, out error))
            {
                return false;
            }

            region = new BoundingBoxFilterRegion(rx, ry, Math.Max(0, rw), Math.Max(0, rh));
        }

        parameters = new BoundingBoxFilterParameters(
            mode,
            minArea,
            maxArea,
            minScore,
            targetClassesRaw,
            targetClasses,
            region);
        error = string.Empty;
        return true;
    }

    public static bool TryParseFilterMode(string raw, out BoundingBoxFilterMode mode)
    {
        var normalized = raw.Trim();
        if (normalized.Equals("Area", StringComparison.OrdinalIgnoreCase))
        {
            mode = BoundingBoxFilterMode.Area;
            return true;
        }

        if (normalized.Equals("Class", StringComparison.OrdinalIgnoreCase))
        {
            mode = BoundingBoxFilterMode.Class;
            return true;
        }

        if (normalized.Equals("Region", StringComparison.OrdinalIgnoreCase))
        {
            mode = BoundingBoxFilterMode.Region;
            return true;
        }

        if (normalized.Equals("Score", StringComparison.OrdinalIgnoreCase))
        {
            mode = BoundingBoxFilterMode.Score;
            return true;
        }

        mode = default;
        return false;
    }

    public static bool TryEvaluate(
        Operator @operator,
        IReadOnlyDictionary<string, object>? inputs,
        out BoundingBoxFilterEvaluationResult result,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(@operator);
        result = null!;
        error = string.Empty;

        if (inputs is null ||
            !TryGetOptionalInputEntry(inputs, "Detections", out var hasDetections, out _, out var detObj, out error))
        {
            if (string.IsNullOrEmpty(error))
            {
                error = "Input 'Detections' is required";
            }

            return false;
        }

        if (!hasDetections || IsNullPayload(detObj))
        {
            error = "Input 'Detections' is required";
            return false;
        }

        if (!TryParseDetectionList(detObj, out var detections, out var parseError))
        {
            error = $"Input 'Detections' is invalid: {parseError}";
            return false;
        }

        if (!TryParseParameters(@operator, out var parameters, out error))
        {
            return false;
        }

        var kept = FilterDetections(detections, in parameters);
        result = new BoundingBoxFilterEvaluationResult(
            parameters,
            detections,
            kept,
            new DetectionList(kept));
        error = string.Empty;
        return true;
    }

    public static List<DetectionResult> FilterDetections(
        IReadOnlyList<DetectionResult> detections,
        in BoundingBoxFilterParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(detections);
        if (detections.Count == 0)
        {
            return new List<DetectionResult>();
        }

        var kept = new List<DetectionResult>(detections.Count);
        for (var i = 0; i < detections.Count; i++)
        {
            var d = detections[i];
            var passes = parameters.Mode switch
            {
                BoundingBoxFilterMode.Area => PassesArea(d, parameters.MinArea, parameters.MaxArea),
                BoundingBoxFilterMode.Class => parameters.TargetClasses.Count == 0 ||
                    parameters.TargetClasses.Contains(d.Label ?? string.Empty),
                BoundingBoxFilterMode.Region => parameters.Region.IsNonEmpty &&
                    IsCenterInsideRegion(d, parameters.Region),
                BoundingBoxFilterMode.Score => d.Confidence >= parameters.MinScore,
                _ => false
            };

            if (!passes)
            {
                continue;
            }

            // Apply score threshold as a common post-filter if configured.
            if (parameters.MinScore > 0.0 &&
                parameters.Mode != BoundingBoxFilterMode.Score &&
                d.Confidence < parameters.MinScore)
            {
                continue;
            }

            kept.Add(d);
        }

        return kept;
    }

    /// <summary>
    /// 使用 double 乘法计算面积，防止大宽高（如 50000×50000）在 32 位 int 或 float 域溢出。
    /// </summary>
    public static double ComputeAreaDouble(DetectionResult detection) =>
        (double)detection.Width * (double)detection.Height;

    private static bool PassesArea(DetectionResult detection, double minArea, double maxArea)
    {
        var area = ComputeAreaDouble(detection);
        return double.IsFinite(area) && area >= minArea && area <= maxArea;
    }

    public static bool IsCenterInsideRegion(DetectionResult detection, BoundingBoxFilterRegion region)
    {
        if (!region.IsNonEmpty)
        {
            return false;
        }

        var left = (double)region.X;
        var top = (double)region.Y;
        var right = left + region.Width;
        var bottom = top + region.Height;

        var centerX = (double)detection.X + (double)detection.Width * 0.5;
        var centerY = (double)detection.Y + (double)detection.Height * 0.5;
        return centerX >= left && centerY >= top && centerX < right && centerY < bottom;
    }

    public static List<DetectionResult> BuildVisualizationDetections(
        List<DetectionResult> detections,
        double minScore)
    {
        if (detections.Count == 0)
        {
            return detections;
        }

        var scoreFloor = Math.Max((float)minScore, VisualizationScoreFloor);
        var filtered = detections
            .Where(detection => detection.Confidence >= scoreFloor)
            .ToList();
        if (filtered.Count == 0)
        {
            filtered = detections;
        }

        var kept = new List<DetectionResult>();
        foreach (var group in filtered.GroupBy(detection => detection.Label ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            var groupCandidates = group
                .OrderByDescending(detection => detection.Confidence)
                .ToList();
            var removed = new bool[groupCandidates.Count];

            for (var i = 0; i < groupCandidates.Count; i++)
            {
                if (removed[i])
                {
                    continue;
                }

                kept.Add(groupCandidates[i]);
                for (var j = i + 1; j < groupCandidates.Count; j++)
                {
                    if (removed[j])
                    {
                        continue;
                    }

                    if (ComputeIoUDouble(groupCandidates[i], groupCandidates[j]) > VisualizationIouThreshold)
                    {
                        removed[j] = true;
                    }
                }
            }
        }

        return kept;
    }

    public static double ComputeIoUDouble(DetectionResult a, DetectionResult b)
    {
        var aw = (double)a.Width;
        var ah = (double)a.Height;
        var bw = (double)b.Width;
        var bh = (double)b.Height;
        if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(aw) || !double.IsFinite(ah) ||
            !double.IsFinite(b.X) || !double.IsFinite(b.Y) || !double.IsFinite(bw) || !double.IsFinite(bh) ||
            aw <= 0.0 || ah <= 0.0 || bw <= 0.0 || bh <= 0.0)
        {
            return 0.0;
        }

        var interW = ComputeOverlap1D(a.X, aw, b.X, bw);
        if (interW <= 0.0)
        {
            return 0.0;
        }

        var interH = ComputeOverlap1D(a.Y, ah, b.Y, bh);
        if (interH <= 0.0)
        {
            return 0.0;
        }

        var inter = interW * interH;
        var areaA = aw * ah;
        var areaB = bw * bh;
        if (!double.IsFinite(inter) || !double.IsFinite(areaA) || !double.IsFinite(areaB))
        {
            return 0.0;
        }

        var maxArea = Math.Max(areaA, areaB);
        var minArea = Math.Min(areaA, areaB);
        if (maxArea <= 0.0)
        {
            return 0.0;
        }

        var clampedInter = Math.Min(inter, minArea);
        var rInter = clampedInter / maxArea;
        var rMin = minArea / maxArea;
        var rUnion = (1.0 - rInter) + rMin;
        if (rUnion <= 0.0 || !double.IsFinite(rUnion))
        {
            return 0.0;
        }

        return Math.Clamp(rInter / rUnion, 0.0, 1.0);
    }

    private static double ComputeOverlap1D(double aStart, double aLength, double bStart, double bLength)
    {
        if (aStart <= bStart)
        {
            var offset = bStart - aStart;
            return offset >= aLength ? 0.0 : Math.Max(0.0, Math.Min(aLength - offset, bLength));
        }
        else
        {
            var offset = aStart - bStart;
            return offset >= bLength ? 0.0 : Math.Max(0.0, Math.Min(bLength - offset, aLength));
        }
    }

    /// <summary>
    /// 将待绘制矩形裁剪至画布与 [-16384, 16384] 交集安全视口内，防止 OpenCV XY_SHIFT=16 定点回绕溢出。
    /// </summary>
    public static bool TryClipRectToSafeViewport(
        double x,
        double y,
        double width,
        double height,
        int canvasWidth,
        int canvasHeight,
        out BoundingBoxFilterClippedRect clipped)
    {
        clipped = default;
        if (canvasWidth <= 0 || canvasHeight <= 0 ||
            !double.IsFinite(x) || !double.IsFinite(y) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0.0 || height <= 0.0)
        {
            return false;
        }

        var x2 = x + width;
        var y2 = y + height;
        if (!double.IsFinite(x2) || !double.IsFinite(y2))
        {
            return false;
        }

        var safeMinX = Math.Max(0, -SafeFixedPointDrawLimit);
        var safeMinY = Math.Max(0, -SafeFixedPointDrawLimit);
        var safeMaxX = Math.Min(canvasWidth - 1, SafeFixedPointDrawLimit);
        var safeMaxY = Math.Min(canvasHeight - 1, SafeFixedPointDrawLimit);
        if (safeMaxX < safeMinX || safeMaxY < safeMinY)
        {
            return false;
        }

        if (x2 < safeMinX || x > safeMaxX || y2 < safeMinY || y > safeMaxY)
        {
            return false;
        }

        var cx1 = ClampRoundedToInt(x, safeMinX, safeMaxX);
        var cy1 = ClampRoundedToInt(y, safeMinY, safeMaxY);
        var cx2 = ClampRoundedToInt(x2, safeMinX, safeMaxX);
        var cy2 = ClampRoundedToInt(y2, safeMinY, safeMaxY);
        var cw = cx2 - cx1;
        var ch = cy2 - cy1;
        if (cw <= 0 || ch <= 0)
        {
            return false;
        }

        var minLabelY = Math.Min(12, safeMaxY);
        var labelY = Math.Clamp(cy1 - 4, minLabelY, safeMaxY);
        clipped = new BoundingBoxFilterClippedRect(cx1, cy1, cw, ch, cx1, labelY);
        return true;
    }

    public static bool IsSupportedImageLayout(
        string depthName,
        int channels,
        out string failureCode,
        out string error)
    {
        if (depthName is not (DepthCv8U or DepthCv16U or DepthCv32F))
        {
            failureCode = FailureCodeDepthUnsupported;
            error = $"{FailureCodeDepthUnsupported}: BoundingBoxFilter supports CV_8U, CV_16U, and CV_32F inputs, but received '{depthName}'.";
            return false;
        }

        if (channels is not (1 or 3 or 4))
        {
            failureCode = FailureCodeChannelsUnsupported;
            error = $"{FailureCodeChannelsUnsupported}: BoundingBoxFilter supports 1, 3, or 4 channels, but received {channels} channels.";
            return false;
        }

        failureCode = string.Empty;
        error = string.Empty;
        return true;
    }

    public static bool TryGetOptionalInputEntry(
        IReadOnlyDictionary<string, object>? inputs,
        string portName,
        out bool hasEntry,
        out string matchedKey,
        out object? value,
        out string error)
    {
        hasEntry = false;
        matchedKey = portName;
        value = null;
        error = string.Empty;

        if (inputs is null)
        {
            return true;
        }

        var matchCount = 0;
        foreach (var pair in inputs)
        {
            if (string.Equals(pair.Key, portName, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                matchedKey = pair.Key;
                value = pair.Value;
            }
        }

        if (matchCount > 1)
        {
            error = $"Ambiguous duplicate input keys for port '{portName}'.";
            return false;
        }

        hasEntry = matchCount == 1;
        return true;
    }

    public static bool TryParseDetectionList(
        object? rawPayload,
        out List<DetectionResult> detections,
        out string error) =>
        TryParseDetectionListCore(rawPayload, depth: 0, out detections, out error);

    private static bool TryParseDetectionListCore(
        object? rawPayload,
        int depth,
        out List<DetectionResult> detections,
        out string error)
    {
        detections = new List<DetectionResult>();
        if (depth > 3)
        {
            error = "Detections wrapper nesting depth exceeded limit.";
            return false;
        }

        if (IsNullPayload(rawPayload))
        {
            error = "Detections payload is null.";
            return false;
        }

        switch (rawPayload)
        {
            case DetectionList detectionList:
                if (detectionList.Detections is null)
                {
                    error = "DetectionList.Detections collection cannot be null.";
                    return false;
                }

                return TryPopulateFromTypedDetections(detectionList.Detections, detections, out error);

            case IEnumerable<DetectionResult> typedSeq:
                return TryPopulateFromTypedDetections(typedSeq, detections, out error);

            case DetectionResult singleDetection:
                if (!ValidateDetectionResult(singleDetection, index: 0, out error))
                {
                    return false;
                }

                detections.Add(singleDetection);
                return true;

            case JsonElement jsonElement:
                return TryParseJsonDetections(jsonElement, depth + 1, detections, out error);

            case IReadOnlyDictionary<string, object> roDict:
                if (TryFindNestedCollectionInGenericDict(roDict, out var nestedFromRo))
                {
                    return TryParseDetectionListCore(nestedFromRo, depth + 1, out detections, out error);
                }

                if (TryParseDictionaryDetection(EnumerateGenericPairs(roDict), 0, out var singleFromRo, out error))
                {
                    detections.Add(singleFromRo);
                    return true;
                }

                return false;

            case IDictionary<string, object> genericDict:
                if (TryFindNestedCollectionInGenericDict(genericDict, out var nestedFromGeneric))
                {
                    return TryParseDetectionListCore(nestedFromGeneric, depth + 1, out detections, out error);
                }

                if (TryParseDictionaryDetection(EnumerateGenericPairs(genericDict), 0, out var singleFromGeneric, out error))
                {
                    detections.Add(singleFromGeneric);
                    return true;
                }

                return false;

            case IDictionary legacyDict:
                if (TryFindNestedCollectionInLegacyDict(legacyDict, out var nestedFromLegacy))
                {
                    return TryParseDetectionListCore(nestedFromLegacy, depth + 1, out detections, out error);
                }

                if (TryParseDictionaryDetection(EnumerateLegacyPairs(legacyDict), 0, out var singleFromLegacy, out error))
                {
                    detections.Add(singleFromLegacy);
                    return true;
                }

                return false;

            case string rawJson:
                error = $"Unsupported string payload for 'Detections' (length={rawJson.Length}).";
                return false;

            case IEnumerable enumerable:
            {
                var index = 0;
                foreach (var item in enumerable)
                {
                    if (index >= MaxInputDetections)
                    {
                        error = $"Detections count exceeds maximum supported limit ({MaxInputDetections}).";
                        return false;
                    }

                    if (!TryParseDetectionItem(item, index, out var parsed, out error))
                    {
                        return false;
                    }

                    detections.Add(parsed);
                    index++;
                }

                error = string.Empty;
                return true;
            }

            default:
                error = $"Unsupported Detections payload type '{rawPayload!.GetType().Name}'.";
                return false;
        }
    }

    private static bool TryParseJsonDetections(
        JsonElement element,
        int depth,
        List<DetectionResult> detections,
        out string error)
    {
        if (depth > 4)
        {
            error = "Detections JSON wrapper nesting depth exceeded limit.";
            return false;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray())
            {
                if (index >= MaxInputDetections)
                {
                    error = $"Detections count exceeds maximum supported limit ({MaxInputDetections}).";
                    return false;
                }

                if (!TryParseJsonDetectionObject(item, index, out var det, out error))
                {
                    return false;
                }

                detections.Add(det);
                index++;
            }

            error = string.Empty;
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in NestedDetectionCollectionKeys)
            {
                if (TryGetJsonPropertyIgnoreCase(element, key, out var nestedProp) &&
                    nestedProp.ValueKind == JsonValueKind.Array)
                {
                    return TryParseJsonDetections(nestedProp, depth + 1, detections, out error);
                }
            }

            if (TryParseJsonDetectionObject(element, index: 0, out var singleDet, out error))
            {
                detections.Add(singleDet);
                return true;
            }

            return false;
        }

        error = "Detections JSON payload must be an array or detection object.";
        return false;
    }

    private static bool TryPopulateFromTypedDetections(
        IEnumerable<DetectionResult> source,
        List<DetectionResult> target,
        out string error)
    {
        var index = 0;
        foreach (var det in source)
        {
            if (index >= MaxInputDetections)
            {
                error = $"Detections count exceeds maximum supported limit ({MaxInputDetections}).";
                return false;
            }

            if (!ValidateDetectionResult(det, index, out error))
            {
                return false;
            }

            target.Add(det);
            index++;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryParseDetectionItem(
        object? item,
        int index,
        out DetectionResult detection,
        out string error)
    {
        detection = new DetectionResult();
        if (IsNullPayload(item))
        {
            error = $"Detection item at index {index} cannot be null.";
            return false;
        }

        switch (item)
        {
            case DetectionResult det:
                if (!ValidateDetectionResult(det, index, out error))
                {
                    return false;
                }

                detection = det;
                return true;

            case JsonElement jsonItem:
                return TryParseJsonDetectionObject(jsonItem, index, out detection, out error);

            case IReadOnlyDictionary<string, object> roDict:
                return TryParseDictionaryDetection(EnumerateGenericPairs(roDict), index, out detection, out error);

            case IDictionary<string, object> dict:
                return TryParseDictionaryDetection(EnumerateGenericPairs(dict), index, out detection, out error);

            case IDictionary legacyDict:
                return TryParseDictionaryDetection(EnumerateLegacyPairs(legacyDict), index, out detection, out error);

            default:
                error = $"Unsupported detection item type '{item!.GetType().Name}' at index {index}.";
                return false;
        }
    }

    private static bool TryParseJsonDetectionObject(
        JsonElement item,
        int index,
        out DetectionResult detection,
        out string error)
    {
        detection = new DetectionResult();
        if (item.ValueKind != JsonValueKind.Object)
        {
            error = $"JSON detection item at index {index} must be an object.";
            return false;
        }

        var pairs = new List<KeyValuePair<string, object?>>();
        foreach (var prop in item.EnumerateObject())
        {
            pairs.Add(new KeyValuePair<string, object?>(prop.Name, prop.Value));
        }

        return TryParseDictionaryDetection(pairs, index, out detection, out error);
    }

    private static bool TryParseDictionaryDetection(
        IEnumerable<KeyValuePair<string, object?>> entries,
        int index,
        out DetectionResult detection,
        out string error)
    {
        detection = new DetectionResult();
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Key))
            {
                continue;
            }

            if (!map.TryAdd(entry.Key, entry.Value))
            {
                error = $"Detection item at index {index} contains duplicate key '{entry.Key}'.";
                return false;
            }
        }

        if (!TryReadRequiredDoubleField(map, "X", "Left", index, out var x, out error) ||
            !TryReadRequiredDoubleField(map, "Y", "Top", index, out var y, out error) ||
            !TryReadRequiredDoubleField(map, "Width", null, index, out var w, out error) ||
            !TryReadRequiredDoubleField(map, "Height", null, index, out var h, out error))
        {
            return false;
        }

        var confidence = 0.0;
        var hasConf = map.TryGetValue("Confidence", out var rawConf);
        if (!hasConf && map.TryGetValue("Score", out rawConf))
        {
            hasConf = true;
        }

        if (hasConf && !IsNullPayload(rawConf))
        {
            if (!TryConvertStrictFiniteDouble(rawConf, out confidence))
            {
                error = $"Detection item at index {index} has invalid or non-finite 'Confidence'.";
                return false;
            }
        }

        var label = "object";
        if (map.TryGetValue("Label", out var rawLabel) && !IsNullPayload(rawLabel))
        {
            if (!TryReadLabelValue(rawLabel, out label))
            {
                error = $"Detection item at index {index} has invalid 'Label' type.";
                return false;
            }
        }
        else if (map.TryGetValue("ClassName", out var rawClass) && !IsNullPayload(rawClass))
        {
            if (!TryReadLabelValue(rawClass, out label))
            {
                error = $"Detection item at index {index} has invalid 'ClassName' type.";
                return false;
            }
        }

        var xF = (float)x;
        var yF = (float)y;
        var wF = (float)w;
        var hF = (float)h;
        var cF = (float)confidence;
        if (!float.IsFinite(xF) || !float.IsFinite(yF) || !float.IsFinite(wF) || !float.IsFinite(hF) || !float.IsFinite(cF))
        {
            error = $"Detection item at index {index} exceeds finite single-precision range.";
            return false;
        }

        var candidate = new DetectionResult(label, cF, xF, yF, wF, hF);
        if (!ValidateDetectionResult(candidate, index, out error))
        {
            return false;
        }

        detection = candidate;
        return true;
    }

    private static bool ValidateDetectionResult(DetectionResult? det, int index, out string error)
    {
        if (det is null)
        {
            error = $"Detection item at index {index} cannot be null.";
            return false;
        }

        if (!float.IsFinite(det.X) || !float.IsFinite(det.Y))
        {
            error = $"Detection item at index {index} has non-finite X or Y coordinates.";
            return false;
        }

        if (!float.IsFinite(det.Width) || !float.IsFinite(det.Height))
        {
            error = $"Detection item at index {index} has non-finite Width or Height.";
            return false;
        }

        if (det.Width < 0f || det.Height < 0f)
        {
            error = $"Detection item at index {index} has negative dimensions (Width={det.Width}, Height={det.Height}).";
            return false;
        }

        if (!float.IsFinite(det.Confidence))
        {
            error = $"Detection item at index {index} has non-finite Confidence.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadRequiredDoubleField(
        Dictionary<string, object?> map,
        string primaryKey,
        string? aliasKey,
        int index,
        out double value,
        out string error)
    {
        value = double.NaN;
        var hasPrimary = map.TryGetValue(primaryKey, out var rawPrimary);
        var hasAlias = aliasKey is not null && map.TryGetValue(aliasKey, out _);
        if (!hasPrimary && !hasAlias)
        {
            error = aliasKey is null
                ? $"Detection item at index {index} is missing required field '{primaryKey}'."
                : $"Detection item at index {index} is missing required field '{primaryKey}' (or '{aliasKey}').";
            return false;
        }

        var chosenKey = hasPrimary ? primaryKey : aliasKey!;
        var chosenRaw = hasPrimary ? rawPrimary : map[chosenKey];
        if (!TryConvertStrictFiniteDouble(chosenRaw, out value))
        {
            error = $"Detection item at index {index} has invalid or non-finite '{chosenKey}'.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadLabelValue(object? raw, out string label)
    {
        switch (raw)
        {
            case string s:
                label = s;
                return true;
            case int i:
                label = i.ToString(CultureInfo.InvariantCulture);
                return true;
            case long l:
                label = l.ToString(CultureInfo.InvariantCulture);
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } je:
                label = je.GetString() ?? string.Empty;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetInt64(out var jl):
                label = jl.ToString(CultureInfo.InvariantCulture);
                return true;
            default:
                label = string.Empty;
                return false;
        }
    }

    private static bool TryFindUniqueParameter(
        Operator @operator,
        string paramName,
        out Parameter? parameter,
        out string error)
    {
        parameter = null;
        var matchCount = 0;
        foreach (var p in @operator.Parameters)
        {
            if (p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase))
            {
                matchCount++;
                parameter = p;
            }
        }

        if (matchCount > 1)
        {
            error = $"Duplicate parameter '{paramName}' is not allowed.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindUniqueParameter(@operator, paramName, out var parameter, out error))
        {
            return false;
        }

        if (parameter is null || IsNullPayload(parameter.Value))
        {
            return true;
        }

        if (!TryConvertStrictFiniteDouble(parameter.Value, out value))
        {
            error = $"{paramName} must be a valid finite number (InvariantCulture).";
            return false;
        }

        return true;
    }

    private static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value,
        out string error)
    {
        value = defaultValue;
        if (!TryFindUniqueParameter(@operator, paramName, out var parameter, out error))
        {
            return false;
        }

        if (parameter is null || IsNullPayload(parameter.Value))
        {
            return true;
        }

        if (!TryConvertStrictInt(parameter.Value, out value))
        {
            error = $"{paramName} must be a valid integer (InvariantCulture).";
            return false;
        }

        return true;
    }

    private static bool TryConvertStrictInt(object? raw, out int value)
    {
        switch (raw)
        {
            case bool:
                value = default;
                return false;
            case int i:
                value = i;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case long l when l is >= int.MinValue and <= int.MaxValue:
                value = (int)l;
                return true;
            case double d when TryConvertExactIntegralDouble(d, out var di):
                value = di;
                return true;
            case float f when TryConvertExactIntegralDouble(f, out var fi):
                value = fi;
                return true;
            case decimal dec when decimal.Truncate(dec) == dec && dec is >= int.MinValue and <= int.MaxValue:
                value = (int)dec;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s) && TryParseStrictIntegralString(s, out var si):
                value = si;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } je:
                if (je.TryGetInt32(out var ji))
                {
                    value = ji;
                    return true;
                }

                if (je.TryGetDouble(out var jd) && TryConvertExactIntegralDouble(jd, out var jdi))
                {
                    value = jdi;
                    return true;
                }

                value = default;
                return false;
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                TryParseStrictIntegralString(js, out var jsi):
                value = jsi;
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryConvertStrictFiniteDouble(object? raw, out double value)
    {
        const NumberStyles styles = NumberStyles.Float;
        switch (raw)
        {
            case bool:
                value = double.NaN;
                return false;
            case double d:
                value = d;
                return double.IsFinite(d);
            case float f:
                value = f;
                return double.IsFinite(value);
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            case short s16:
                value = s16;
                return true;
            case ushort u16:
                value = u16;
                return true;
            case byte u8:
                value = u8;
                return true;
            case sbyte s8:
                value = s8;
                return true;
            case uint u32:
                value = u32;
                return true;
            case ulong u64:
                value = u64;
                return true;
            case decimal dec:
                value = (double)dec;
                return double.IsFinite(value);
            case string s when !string.IsNullOrWhiteSpace(s) &&
                               double.TryParse(s.Trim(), styles, CultureInfo.InvariantCulture, out var parsed):
                value = parsed;
                return double.IsFinite(parsed);
            case JsonElement { ValueKind: JsonValueKind.Number } je when je.TryGetDouble(out var jd):
                value = jd;
                return double.IsFinite(jd);
            case JsonElement { ValueKind: JsonValueKind.String } je when
                je.GetString() is { } js &&
                !string.IsNullOrWhiteSpace(js) &&
                double.TryParse(js.Trim(), styles, CultureInfo.InvariantCulture, out var jsd):
                value = jsd;
                return double.IsFinite(jsd);
            default:
                value = double.NaN;
                return false;
        }
    }

    private static string? ConvertModeToString(object? raw) => raw switch
    {
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
        _ => null
    };

    private static int ClampRoundedToInt(double coordinate, int minValue, int maxValue)
    {
        if (coordinate <= minValue)
        {
            return minValue;
        }

        if (coordinate >= maxValue)
        {
            return maxValue;
        }

        var rounded = Math.Round(coordinate, MidpointRounding.AwayFromZero);
        if (rounded <= minValue)
        {
            return minValue;
        }

        if (rounded >= maxValue)
        {
            return maxValue;
        }

        return (int)rounded;
    }

    private static bool TryConvertExactIntegralDouble(double candidate, out int result)
    {
        if (double.IsFinite(candidate) &&
            candidate == Math.Truncate(candidate) &&
            candidate is >= int.MinValue and <= int.MaxValue)
        {
            result = (int)candidate;
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryParseStrictIntegralString(string raw, out int result)
    {
        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out result))
        {
            return true;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var asDouble) &&
            TryConvertExactIntegralDouble(asDouble, out result))
        {
            return true;
        }

        result = default;
        return false;
    }

    private static bool IsNullPayload(object? raw) =>
        raw is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static bool TryFindNestedCollectionInGenericDict<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> dictionary,
        out object? nested)
    {
        foreach (var targetKey in NestedDetectionCollectionKeys)
        {
            foreach (var pair in dictionary)
            {
                if (string.Equals(pair.Key, targetKey, StringComparison.OrdinalIgnoreCase) &&
                    pair.Value is not null)
                {
                    nested = pair.Value;
                    return true;
                }
            }
        }

        nested = null;
        return false;
    }

    private static bool TryFindNestedCollectionInLegacyDict(IDictionary dictionary, out object? nested)
    {
        foreach (var targetKey in NestedDetectionCollectionKeys)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Key is not null &&
                    string.Equals(entry.Key.ToString(), targetKey, StringComparison.OrdinalIgnoreCase) &&
                    entry.Value is not null)
                {
                    nested = entry.Value;
                    return true;
                }
            }
        }

        nested = null;
        return false;
    }

    private static bool TryGetJsonPropertyIgnoreCase(
        JsonElement obj,
        string propertyName,
        out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static IEnumerable<KeyValuePair<string, object?>> EnumerateGenericPairs<TValue>(
        IEnumerable<KeyValuePair<string, TValue>> source)
    {
        foreach (var pair in source)
        {
            yield return new KeyValuePair<string, object?>(pair.Key, pair.Value);
        }
    }

    private static IEnumerable<KeyValuePair<string, object?>> EnumerateLegacyPairs(IDictionary source)
    {
        foreach (DictionaryEntry entry in source)
        {
            if (entry.Key is not null)
            {
                yield return new KeyValuePair<string, object?>(entry.Key.ToString() ?? string.Empty, entry.Value);
            }
        }
    }
}

public sealed class BoundingBoxFilterImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AllowedDepths =
        [BoundingBoxFilterCore.DepthCv8U, BoundingBoxFilterCore.DepthCv16U, BoundingBoxFilterCore.DepthCv32F];

    private static readonly string[] RejectedDepths =
        ["CV_8S", "CV_16S", "CV_32S", "CV_64F"];

    private static readonly string[] FallbackImagePorts =
        ["Image"];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : FallbackImagePorts;
        var variants = BuildStandardVisualizationVariants();

        return ports.Select(port => new ImageInputContract(
            port,
            AllowedDepths,
            [1, 3, 4],
            [BoundingBoxFilterCore.DepthCv8U],
            "Exact support is declared for optional CV_8U, CV_16U, and CV_32F grayscale (C1), BGR (C3), and BGRA (C4) visualization background images.",
            "CV_8UC3 clones directly; CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR canvas conversion via OperatorImageDepthHelper.EnsureBgr8VisualizationCanvas.",
            "Optional visualization Image output is always CV_8UC3; bounding-box filtering runs purely on managed coordinates independent of image depth.",
            "Bounding-box area and region center checks execute in IEEE-754 double precision; optional visualization canvas maps source intensity domain affinely to 8-bit BGR (constant frames map to 0).",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            BoundingBoxFilterCore.FailureCodeDepthUnsupported,
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }

    private static IReadOnlyList<ImageContractVariant> BuildStandardVisualizationVariants()
    {
        var variants = new List<ImageContractVariant>(28);

        foreach (var depth in AllowedDepths)
        {
            foreach (var ch in new[] { 1, 3, 4 })
            {
                var isDirectBgr8 = depth == BoundingBoxFilterCore.DepthCv8U && ch == 3;
                variants.Add(new ImageContractVariant(
                    "Default",
                    depth,
                    ch,
                    "Verified optional CV_8U, CV_16U, and CV_32F 1/3/4-channel visualization background input for BoundingBoxFilter overlay rendering.",
                    ImageContractAdmission.Allowed,
                    isDirectBgr8
                        ? ImageContractVerification.VerifiedSupport
                        : ImageContractVerification.VerifiedConversion,
                    isDirectBgr8
                        ? "CV_8UC3 background image is cloned directly as the 8-bit BGR overlay canvas."
                        : "CV_8U C1/C4 convert via GRAY2BGR/BGRA2BGR; CV_16U and CV_32F convert to single-channel grayscale and apply per-frame affine intensity range scaling to [0, 255] before GRAY2BGR conversion.",
                    "Optional visualization Image output is always CV_8UC3 with viewport-clipped detection boxes and ROI rectangle.",
                    "Box filtering uses IEEE-754 double precision; visualization canvas maps source intensity range affinely to 8-bit BGR.",
                    depth == BoundingBoxFilterCore.DepthCv32F
                        ? ImageContractInputValuePolicy.RejectNonFinite
                        : ImageContractInputValuePolicy.Any,
                    depth == BoundingBoxFilterCore.DepthCv32F
                        ? BoundingBoxFilterCore.FailureCodeNonFiniteInput
                        : BoundingBoxFilterCore.FailureCodeDepthUnsupported,
                    "E2_OPERATOR_AND_PACKAGE_TESTS"));
            }

            variants.Add(CreateRejected(
                depth,
                2,
                "Unsupported 2-channel image layout; BoundingBoxFilter visualization requires 1-channel grayscale, 3-channel BGR, or 4-channel BGRA.",
                BoundingBoxFilterCore.FailureCodeChannelsUnsupported));
        }

        foreach (var depth in RejectedDepths)
        {
            foreach (var ch in new[] { 1, 2, 3, 4 })
            {
                variants.Add(CreateRejected(
                    depth,
                    ch,
                    "Signed integer and 64-bit floating-point bit depths are outside the verified visualization canvas contract for BoundingBoxFilter.",
                    BoundingBoxFilterCore.FailureCodeDepthUnsupported));
            }
        }

        return variants;
    }

    private static ImageContractVariant CreateRejected(
        string depth,
        int channels,
        string condition,
        string failureCode) =>
        new(
            "Default",
            depth,
            channels,
            condition,
            ImageContractAdmission.Rejected,
            ImageContractVerification.VerifiedRejection,
            "None",
            "No output; rejected before BoundingBoxFilter overlay rendering.",
            "Not applicable.",
            ImageContractInputValuePolicy.Any,
            failureCode,
            "E2_OPERATOR_AND_PACKAGE_TESTS");
}
