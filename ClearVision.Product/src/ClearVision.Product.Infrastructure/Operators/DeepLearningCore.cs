using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct DeepLearningDetectionBox(
    float X,
    float Y,
    float Width,
    float Height,
    float Confidence,
    int ClassId);

internal readonly record struct DeepLearningNmsBox(
    float X1,
    float Y1,
    float X2,
    float Y2,
    float Area)
{
    public bool IsValid => Area > 0f &&
        float.IsFinite(X1) &&
        float.IsFinite(Y1) &&
        float.IsFinite(X2) &&
        float.IsFinite(Y2) &&
        float.IsFinite(Area);
}

internal readonly record struct DeepLearningLineSegment(int X1, int Y1, int X2, int Y2);

/// <summary>
/// 深度学习算子纯托管核心逻辑（零 OpenCvSharp / 零 OnnxRuntime 原生依赖）：
/// 负责文化无关严格参数解析、输入端口大小写规范化、尺寸边界核验、
/// 向量/类别解析、IoU/NMS 空间网格加速抑制、数值稳定 Softmax/Sigmoid 与安全线段二分。
/// </summary>
internal static class DeepLearningCore
{
    internal const string ImagePortName = "Image";
    internal const int MaxInputDimension = 32768;
    internal const int MaxSafeDrawingCoordinate = 32767;

    internal const string DefaultTaskType = "ObjectDetection";
    internal const string DefaultExecutionProvider = "Auto";
    internal const string DefaultModelVersion = "Auto";
    internal const string DefaultOutputFormat = "Auto";
    internal const string DefaultDetectionMode = "Defect";
    internal const string DefaultClassificationScoreMode = "Auto";
    internal const string DefaultSizeAuto = "Auto";
    internal const string DefaultChannelOrder = "RGB";
    internal const string DefaultMean = "0,0,0";
    internal const string DefaultStd = "1,1,1";

    internal const int DefaultInputSize = 640;
    internal const int MinLegacyInputSize = 1;
    internal const int MaxLegacyInputSize = 8192;
    internal const float DefaultConfidence = 0.5f;
    internal const float DefaultNmsIouThreshold = 0.45f;
    internal const bool DefaultUseGpu = true;
    internal const int DefaultGpuDeviceId = 0;
    internal const int MinGpuDeviceId = 0;
    internal const int MaxGpuDeviceId = 15;
    internal const bool DefaultEnableInternalNms = true;
    internal const bool DefaultScaleToUnitRange = true;
    internal const int DefaultTopK = 5;
    internal const int MinTopK = 1;
    internal const int MaxTopK = 100;
    internal const int DefaultNumClasses = 21;
    internal const int MinNumClasses = 2;
    internal const int MaxNumClasses = 4096;
    internal const int DefaultMaxClassMasks = 32;
    internal const int MinMaxClassMasks = 0;
    internal const int MaxMaxClassMasks = 4096;

    internal static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSingleDeclaredPort(inputs, ImagePortName, out error);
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

    internal static bool TryValidateImageDimensions(int width, int height, out string error)
    {
        if (width <= 0 || height <= 0)
        {
            return Fail($"Input image dimensions must be positive (actual: {width}x{height}).", out error);
        }

        if (width > MaxInputDimension || height > MaxInputDimension)
        {
            return Fail(
                $"Input image dimensions ({width}x{height}) exceed maximum supported size ({MaxInputDimension}).",
                out error);
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryReadStrictStringParam(
        Operator @operator,
        string paramName,
        string defaultValue,
        out string value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        switch (raw)
        {
            case null or JsonElement { ValueKind: JsonValueKind.Null }:
                return true;
            case string s:
                value = s;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } js:
                value = js.GetString() ?? defaultValue;
                return true;
            default:
                return false;
        }
    }

    internal static bool TryReadStrictBoolParam(
        Operator @operator,
        string paramName,
        bool defaultValue,
        out bool value)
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
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (bool.TryParse(text.Trim(), out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    internal static bool TryReadStrictIntParam(
        Operator @operator,
        string paramName,
        int defaultValue,
        out int value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        if (raw is int i)
        {
            value = i;
            return true;
        }

        if (raw is long l and >= int.MinValue and <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }

        if (raw is JsonElement { ValueKind: JsonValueKind.Number } jn && jn.TryGetInt32(out var jnValue))
        {
            value = jnValue;
            return true;
        }

        var text = raw is string s
            ? s
            : raw is JsonElement { ValueKind: JsonValueKind.String } js
                ? js.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }

    internal static bool TryReadStrictDoubleParam(
        Operator @operator,
        string paramName,
        double defaultValue,
        out double value)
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
            case string s when !string.IsNullOrWhiteSpace(s) &&
                               double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sd):
                candidate = sd;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } js:
                var jsText = js.GetString();
                if (string.IsNullOrWhiteSpace(jsText) ||
                    !double.TryParse(jsText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out candidate))
                {
                    return false;
                }

                break;
            default:
                return false;
        }

        if (!double.IsFinite(candidate))
        {
            return false;
        }

        value = candidate == 0.0 ? 0.0 : candidate;
        return true;
    }

    internal static bool TryReadStrictFloatParam(
        Operator @operator,
        string paramName,
        float defaultValue,
        out float value)
    {
        value = defaultValue;
        if (!TryReadStrictDoubleParam(@operator, paramName, defaultValue, out var d))
        {
            return false;
        }

        var f = (float)d;
        if (!float.IsFinite(f))
        {
            return false;
        }

        value = f == 0f ? 0f : f;
        return true;
    }

    internal static bool TryResolveSessionGpuMode(
        Operator @operator,
        string executionProvider,
        out bool useGpu,
        out string error)
    {
        error = string.Empty;
        useGpu = false;
        switch (executionProvider.Trim().ToUpperInvariant())
        {
            case "AUTO":
                if (!TryReadStrictBoolParam(@operator, "UseGpu", DefaultUseGpu, out useGpu))
                {
                    error = "UseGpu must be a valid boolean.";
                    return false;
                }

                return true;
            case "CPU":
                return true;
            case "CUDA":
                useGpu = true;
                return true;
            default:
                error = "ExecutionProvider must be Auto, CPU or CUDA.";
                return false;
        }
    }

    internal static bool TryParseImageSize(string raw, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var square) &&
            square > 0)
        {
            width = square;
            height = square;
            return true;
        }

        return parts.Length == 2 &&
               int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out width) &&
               int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out height) &&
               width > 0 &&
               height > 0;
    }

    internal static bool TryParseFloatTriplet(string raw, out float[] values)
    {
        values = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length != 3)
        {
            return false;
        }

        values = new float[3];
        for (var index = 0; index < parts.Length; index++)
        {
            if (string.IsNullOrWhiteSpace(parts[index]) ||
                !float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out values[index]) ||
                !float.IsFinite(values[index]))
            {
                values = [];
                return false;
            }
        }

        return true;
    }

    internal static string[] ParseClassNames(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            return raw.TrimStart().StartsWith("[", StringComparison.Ordinal)
                ? JsonSerializer.Deserialize<string[]>(raw)?.Where(item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? []
                : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"ClassNames must be a JSON array or comma-separated list: {ex.Message}", ex);
        }
    }

    internal static HashSet<int>? ParseTargetClasses(string targetClassesStr, IReadOnlyList<string>? labels)
    {
        if (string.IsNullOrWhiteSpace(targetClassesStr))
        {
            return null;
        }

        var result = new HashSet<int>();
        var parts = targetClassesStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var classId))
            {
                result.Add(classId);
            }
            else
            {
                var index = FindClassIndex(labels, trimmed);
                if (index >= 0)
                {
                    result.Add(index);
                }
            }
        }

        return result.Count > 0 ? result : null;
    }

    internal static List<string> FindUnresolvedTargetClasses(string targetClassesStr, IReadOnlyList<string>? labels)
    {
        if (string.IsNullOrWhiteSpace(targetClassesStr))
        {
            return [];
        }

        var unresolved = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in targetClassesStr.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = part.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) ||
                int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            if (FindClassIndex(labels, trimmed) >= 0 || !seen.Add(trimmed))
            {
                continue;
            }

            unresolved.Add(trimmed);
        }

        return unresolved;
    }

    internal static int FindClassIndex(IReadOnlyList<string>? labels, string className)
    {
        if (labels != null)
        {
            for (var i = 0; i < labels.Count; i++)
            {
                if (string.Equals(labels[i], className, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    internal static YoloVersion ParseYoloVersion(string? version) =>
        version?.Trim().ToLowerInvariant() switch
        {
            "auto" => YoloVersion.Auto,
            "v5" or "yolov5" or "5" => YoloVersion.YOLOv5,
            "v6" or "yolov6" or "6" => YoloVersion.YOLOv6,
            "v8" or "yolov8" or "8" => YoloVersion.YOLOv8,
            "v11" or "yolov11" or "11" => YoloVersion.YOLOv11,
            _ => YoloVersion.Auto
        };

    internal static DetectionOutputFormat ParseDetectionOutputFormat(string? format) =>
        format?.Trim().ToLowerInvariant() switch
        {
            "raw" or "rawyolo" or "yolo" => DetectionOutputFormat.RawYolo,
            "endtoend" or "endtoendnms" or "nms" or "onnxnms" => DetectionOutputFormat.EndToEndNms,
            _ => DetectionOutputFormat.Auto
        };

    internal static bool TryResolveLabelsPath(Operator @operator, out string labelsPath)
    {
        if (TryReadStrictStringParam(@operator, "LabelsPath", string.Empty, out var primary) &&
            !string.IsNullOrWhiteSpace(primary))
        {
            labelsPath = primary;
            return true;
        }

        // Backward compatibility for older flows that still persisted LabelFile.
        if (TryReadStrictStringParam(@operator, "LabelFile", string.Empty, out var legacy) &&
            !string.IsNullOrWhiteSpace(legacy))
        {
            labelsPath = legacy;
            return true;
        }

        labelsPath = string.Empty;
        return false;
    }

    internal static ValidationResult ValidateTaskParameters(Operator @operator, DeepLearningTaskType taskType)
    {
        if (!TryReadStrictStringParam(@operator, "ExecutionProvider", DefaultExecutionProvider, out var executionProvider))
        {
            return ValidationResult.Invalid("ExecutionProvider must be a valid string.");
        }

        if (!TryResolveSessionGpuMode(@operator, executionProvider, out _, out var providerError))
        {
            return ValidationResult.Invalid(providerError);
        }

        if (taskType is DeepLearningTaskType.ObjectDetection or DeepLearningTaskType.Auto)
        {
            if (!TryReadStrictFloatParam(@operator, "Confidence", DefaultConfidence, out var confidence) ||
                confidence < 0f || confidence > 1f)
            {
                return ValidationResult.Invalid("置信度阈值必须在 0-1 之间");
            }

            if (!TryReadStrictFloatParam(@operator, "NmsIouThreshold", DefaultNmsIouThreshold, out var nmsIouThreshold) ||
                nmsIouThreshold < 0f || nmsIouThreshold > 1f)
            {
                return ValidationResult.Invalid("NMS IoU threshold must be between 0 and 1.");
            }

            if (!TryReadStrictStringParam(@operator, "OutputFormat", DefaultOutputFormat, out var outputFormatStr))
            {
                return ValidationResult.Invalid("OutputFormat must be a valid string.");
            }

            try
            {
                _ = ParseDetectionOutputFormat(outputFormatStr);
            }
            catch (Exception ex)
            {
                return ValidationResult.Invalid(ex.Message);
            }
        }

        if (taskType is DeepLearningTaskType.ImageClassification or DeepLearningTaskType.SemanticSegmentation)
        {
            if (!TryReadStrictStringParam(@operator, "ChannelOrder", DefaultChannelOrder, out var channelOrder) ||
                (!channelOrder.Equals("RGB", StringComparison.OrdinalIgnoreCase) &&
                 !channelOrder.Equals("BGR", StringComparison.OrdinalIgnoreCase)))
            {
                return ValidationResult.Invalid("ChannelOrder must be RGB or BGR.");
            }

            if (!TryReadStrictStringParam(@operator, "Mean", DefaultMean, out var meanStr) ||
                !TryParseFloatTriplet(meanStr, out _))
            {
                return ValidationResult.Invalid("Mean must contain 3 numeric values.");
            }

            if (!TryReadStrictStringParam(@operator, "Std", DefaultStd, out var stdStr) ||
                !TryParseFloatTriplet(stdStr, out var std) ||
                std.Any(value => value <= 0f))
            {
                return ValidationResult.Invalid("Std must contain 3 positive numeric values.");
            }
        }

        if (taskType == DeepLearningTaskType.ImageClassification)
        {
            if (!TryReadStrictStringParam(@operator, "ClassificationInputSize", DefaultSizeAuto, out var inputSize) ||
                (!inputSize.Equals("Auto", StringComparison.OrdinalIgnoreCase) &&
                 !TryParseImageSize(inputSize, out _, out _)))
            {
                return ValidationResult.Invalid("ClassificationInputSize must be Auto, N or Width,Height.");
            }

            if (!TryReadStrictStringParam(@operator, "ClassificationScoreMode", DefaultClassificationScoreMode, out var scoreMode) ||
                !new[] { "Auto", "Logits", "Probabilities" }.Contains(scoreMode, StringComparer.OrdinalIgnoreCase))
            {
                return ValidationResult.Invalid("ClassificationScoreMode must be Auto, Logits or Probabilities.");
            }

            if (!TryReadStrictIntParam(@operator, "TopK", DefaultTopK, out var topK) ||
                topK < MinTopK || topK > MaxTopK)
            {
                return ValidationResult.Invalid($"TopK must be between {MinTopK} and {MaxTopK}.");
            }
        }

        if (taskType == DeepLearningTaskType.SemanticSegmentation)
        {
            if (!TryReadStrictStringParam(@operator, "SegmentationInputSize", DefaultSizeAuto, out var inputSize) ||
                (!inputSize.Equals("Auto", StringComparison.OrdinalIgnoreCase) &&
                 !TryParseImageSize(inputSize, out _, out _)))
            {
                return ValidationResult.Invalid("SegmentationInputSize must be Auto, N or Width,Height.");
            }

            if (!TryReadStrictIntParam(@operator, "NumClasses", DefaultNumClasses, out var numClasses) ||
                numClasses < MinNumClasses || numClasses > MaxNumClasses)
            {
                return ValidationResult.Invalid($"NumClasses must be between {MinNumClasses} and {MaxNumClasses}.");
            }

            if (!TryReadStrictIntParam(@operator, "MaxClassMasks", DefaultMaxClassMasks, out var maxClassMasks) ||
                maxClassMasks < MinMaxClassMasks || maxClassMasks > MaxMaxClassMasks)
            {
                return ValidationResult.Invalid($"MaxClassMasks must be between {MinMaxClassMasks} and {MaxMaxClassMasks}.");
            }
        }

        return ValidationResult.Valid();
    }

    internal static double[] Softmax(IReadOnlyList<float> logits)
    {
        if (logits.Count == 0)
        {
            throw new InvalidOperationException("Classification logits must not be empty.");
        }

        var maximum = float.NegativeInfinity;
        for (var i = 0; i < logits.Count; i++)
        {
            var value = logits[i];
            if (!float.IsFinite(value))
            {
                throw new InvalidOperationException("Classification logits must contain only finite values.");
            }

            if (value > maximum)
            {
                maximum = value;
            }
        }

        var exponentials = new double[logits.Count];
        var sum = 0.0;
        for (var i = 0; i < logits.Count; i++)
        {
            var exp = Math.Exp((double)logits[i] - maximum);
            exponentials[i] = exp;
            sum += exp;
        }

        if (!double.IsFinite(sum) || sum <= 0.0)
        {
            throw new InvalidOperationException("Classification logits could not be normalized with Softmax.");
        }

        for (var i = 0; i < exponentials.Length; i++)
        {
            exponentials[i] /= sum;
        }

        return exponentials;
    }

    internal static double Sigmoid(double x)
    {
        if (double.IsNaN(x))
        {
            return double.NaN;
        }

        if (x >= 0.0)
        {
            var z = Math.Exp(-x);
            return 1.0 / (1.0 + z);
        }
        else
        {
            var z = Math.Exp(x);
            return z / (1.0 + z);
        }
    }

    internal static DeepLearningNmsBox ToNmsBox(in DeepLearningDetectionBox detection)
    {
        var x1 = detection.X;
        var y1 = detection.Y;
        var x2 = x1 + Math.Max(0f, detection.Width);
        var y2 = y1 + Math.Max(0f, detection.Height);
        var width = Math.Max(0f, x2 - x1);
        var height = Math.Max(0f, y2 - y1);
        return new DeepLearningNmsBox(x1, y1, x2, y2, width * height);
    }

    internal static float CalculateIoU(in DeepLearningNmsBox a, in DeepLearningNmsBox b)
    {
        var intersectionWidth = MathF.Min(a.X2, b.X2) - MathF.Max(a.X1, b.X1);
        var intersectionHeight = MathF.Min(a.Y2, b.Y2) - MathF.Max(a.Y1, b.Y1);
        if (intersectionWidth <= 0f || intersectionHeight <= 0f)
        {
            return 0f;
        }

        var intersection = intersectionWidth * intersectionHeight;
        var union = a.Area + b.Area - intersection;
        return union > 0f ? intersection / union : 0f;
    }

    internal static (List<int> KeptIndices, long IoUComparisons) ApplyNmsIndices(
        IReadOnlyList<DeepLearningDetectionBox> detections,
        float iouThreshold)
    {
        if (detections.Count == 0)
        {
            return ([], 0);
        }

        var keep = new List<int>(detections.Count);
        var iouComparisons = 0L;
        var indicesByClass = new Dictionary<int, List<int>>();
        var nmsBoxes = new DeepLearningNmsBox[detections.Count];

        for (var i = 0; i < detections.Count; i++)
        {
            nmsBoxes[i] = ToNmsBox(detections[i]);
            var classId = detections[i].ClassId;
            if (!indicesByClass.TryGetValue(classId, out var indices))
            {
                indices = [];
                indicesByClass[classId] = indices;
            }

            indices.Add(i);
        }

        const long maxNmsCellsPerBox = 4096;
        var cellSize = GetNmsCellSize(detections);
        foreach (var indices in indicesByClass.Values)
        {
            indices.Sort((left, right) => detections[right].Confidence.CompareTo(detections[left].Confidence));
            var keptBySpatialCell = new Dictionary<long, List<int>>();
            var keptInClass = new List<int>();
            var oversizedKept = new List<int>();
            var candidateNeighbors = new HashSet<int>();

            for (var i = 0; i < indices.Count; i++)
            {
                var candidateIndex = indices[i];
                var candidateBox = nmsBoxes[candidateIndex];
                if (!candidateBox.IsValid)
                {
                    continue;
                }

                var useGrid = TryGetSpatialCellBounds(
                    candidateBox,
                    cellSize,
                    maxNmsCellsPerBox,
                    out var minCellX,
                    out var maxCellX,
                    out var minCellY,
                    out var maxCellY);

                var suppressed = false;
                if (useGrid)
                {
                    candidateNeighbors.Clear();
                    for (var cellX = minCellX; cellX <= maxCellX; cellX++)
                    {
                        for (var cellY = minCellY; cellY <= maxCellY; cellY++)
                        {
                            var key = BuildSpatialKey(cellX, cellY);
                            if (!keptBySpatialCell.TryGetValue(key, out var neighborIndexes))
                            {
                                continue;
                            }

                            for (var idx = 0; idx < neighborIndexes.Count; idx++)
                            {
                                candidateNeighbors.Add(neighborIndexes[idx]);
                            }
                        }
                    }

                    for (var idx = 0; idx < oversizedKept.Count; idx++)
                    {
                        candidateNeighbors.Add(oversizedKept[idx]);
                    }

                    foreach (var keptIndex in candidateNeighbors)
                    {
                        iouComparisons++;
                        if (CalculateIoU(candidateBox, nmsBoxes[keptIndex]) > iouThreshold)
                        {
                            suppressed = true;
                            break;
                        }
                    }
                }
                else
                {
                    for (var idx = 0; idx < keptInClass.Count; idx++)
                    {
                        iouComparisons++;
                        if (CalculateIoU(candidateBox, nmsBoxes[keptInClass[idx]]) > iouThreshold)
                        {
                            suppressed = true;
                            break;
                        }
                    }
                }

                if (suppressed)
                {
                    continue;
                }

                keep.Add(candidateIndex);
                keptInClass.Add(candidateIndex);
                if (useGrid)
                {
                    for (var cellX = minCellX; cellX <= maxCellX; cellX++)
                    {
                        for (var cellY = minCellY; cellY <= maxCellY; cellY++)
                        {
                            var key = BuildSpatialKey(cellX, cellY);
                            if (!keptBySpatialCell.TryGetValue(key, out var cellEntries))
                            {
                                cellEntries = [];
                                keptBySpatialCell[key] = cellEntries;
                            }

                            cellEntries.Add(candidateIndex);
                        }
                    }
                }
                else
                {
                    oversizedKept.Add(candidateIndex);
                }
            }
        }

        return (keep, iouComparisons);
    }

    internal static IEnumerable<DeepLearningLineSegment> BisectLineSegment(
        int x1,
        int y1,
        int x2,
        int y2,
        int maxSpan = MaxSafeDrawingCoordinate)
    {
        var stack = new Stack<DeepLearningLineSegment>();
        stack.Push(new DeepLearningLineSegment(x1, y1, x2, y2));
        while (stack.Count > 0)
        {
            var seg = stack.Pop();
            var dx = Math.Abs((long)seg.X2 - seg.X1);
            var dy = Math.Abs((long)seg.Y2 - seg.Y1);
            if (dx <= maxSpan && dy <= maxSpan)
            {
                yield return seg;
                continue;
            }

            var midX = (int)(((long)seg.X1 + seg.X2) / 2);
            var midY = (int)(((long)seg.Y1 + seg.Y2) / 2);
            if ((midX == seg.X1 && midY == seg.Y1) || (midX == seg.X2 && midY == seg.Y2))
            {
                yield return seg;
                continue;
            }

            stack.Push(new DeepLearningLineSegment(midX, midY, seg.X2, seg.Y2));
            stack.Push(new DeepLearningLineSegment(seg.X1, seg.Y1, midX, midY));
        }
    }

    private static int GetNmsCellSize(IReadOnlyList<DeepLearningDetectionBox> detections)
    {
        var totalArea = 0f;
        var validCount = 0;
        for (var i = 0; i < detections.Count; i++)
        {
            var width = Math.Max(0f, detections[i].Width);
            var height = Math.Max(0f, detections[i].Height);
            var area = width * height;
            if (area <= 0f || !float.IsFinite(area))
            {
                continue;
            }

            totalArea += area;
            validCount++;
        }

        if (validCount == 0)
        {
            return 32;
        }

        var meanSideLength = MathF.Sqrt(totalArea / validCount);
        return Math.Clamp((int)MathF.Round(meanSideLength), 16, 256);
    }

    private static bool TryGetSpatialCellBounds(
        DeepLearningNmsBox box,
        int cellSize,
        long maxCellsPerBox,
        out int minCellX,
        out int maxCellX,
        out int minCellY,
        out int maxCellY)
    {
        minCellX = 0;
        maxCellX = 0;
        minCellY = 0;
        maxCellY = 0;

        if (!TryQuantizeToCell(box.X1, cellSize, out minCellX) ||
            !TryQuantizeToCell(box.X2, cellSize, out maxCellX) ||
            !TryQuantizeToCell(box.Y1, cellSize, out minCellY) ||
            !TryQuantizeToCell(box.Y2, cellSize, out maxCellY))
        {
            return false;
        }

        if (maxCellX < minCellX || maxCellY < minCellY)
        {
            return false;
        }

        var spanX = (long)maxCellX - minCellX + 1;
        var spanY = (long)maxCellY - minCellY + 1;
        if (spanX <= 0 || spanY <= 0 || spanX > maxCellsPerBox || spanY > maxCellsPerBox)
        {
            return false;
        }

        return spanX * spanY <= maxCellsPerBox;
    }

    private static bool TryQuantizeToCell(float coordinate, int cellSize, out int cell)
    {
        var scaled = Math.Floor((double)coordinate / cellSize);
        if (!double.IsFinite(scaled) || scaled < int.MinValue || scaled > int.MaxValue)
        {
            cell = 0;
            return false;
        }

        cell = (int)scaled;
        return true;
    }

    private static long BuildSpatialKey(int cellX, int cellY) =>
        ((long)cellX << 32) | (uint)cellY;

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class DeepLearningImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [DeepLearningCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "Admitted 1/3/4-channel images are depth-safely converted to 8-bit BGR tensors and visualization canvases without unsupported CvtColor depth paths.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "ConvertTo8BitBgr",
            "Tensor input normalized to [1,3,H,W] or [1,H,W,3] float32; visualization output CV_8UC3.",
            "CV_8U preserves exact byte values; CV_16U scales by 1/256; CV_16S maps dynamically to [0,255]; CV_32F/CV_64F preserve [0,1]/[0,255]/[0,65535] domains and reject non-finite values.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for deep learning tensor preprocessing.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "Deep learning preprocessing does not admit CV_8S or CV_32S depths.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            ["CV_8U"],
            "Admits CV_8U, CV_16U, CV_16S, CV_32F and CV_64F for 1, 3 and 4 channels; rejects CV_8S, CV_32S and 2-channel layouts.",
            "ConvertTo8BitBgr",
            "Tensor input normalized to float32 3-channel layout; visualization output CV_8UC3.",
            "CV_8U preserves exact values; CV_16U/CV_16S/CV_32F/CV_64F undergo overflow-safe conversion to 8-bit BGR.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
