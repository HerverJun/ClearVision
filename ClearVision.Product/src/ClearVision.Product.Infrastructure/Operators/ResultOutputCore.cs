// ResultOutputCore.cs
// 结果输出算子纯托管核心逻辑（零 OpenCvSharp 原生依赖）
using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exports;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct ResultOutputParameters(
    string Format,
    bool SaveToFile,
    int MaxFormattedCollectionItems);

/// <summary>
/// 结果输出算子纯托管核心逻辑（零 OpenCvSharp 原生依赖）：
/// 负责文化无关严格参数解析、声明输入端口大小写归一化（保留全部上游动态汇聚键）、
/// 有界集合/深度/循环引用安全导出归一化、JSON/CSV（防公式注入）/Text 格式化与 28 变体图像输入契约定义。
/// </summary>
internal static class ResultOutputCore
{
    internal const string ImagePortName = "Image";
    internal const string ResultPortName = "Result";
    internal const string TextPortName = "Text";
    internal const string DataPortName = "Data";

    internal const string FormatJson = "JSON";
    internal const string FormatCsv = "CSV";
    internal const string FormatText = "Text";

    internal const string DefaultFormat = FormatJson;
    internal const bool DefaultSaveToFile = false;
    internal const int DefaultMaxFormattedCollectionItems = 256;
    internal const int MinMaxFormattedCollectionItems = 1;
    internal const int MaxMaxFormattedCollectionItems = 10000;
    internal const int MaxExportNormalizationDepth = 8;

    private static readonly string[] DeclaredInputPorts = [ImagePortName, ResultPortName, TextPortName, DataPortName];
    private static readonly string[] ValidFormats = [FormatJson, FormatCsv, FormatText];

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    internal static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    /// <summary>
    /// 仅对算子声明的 4 个输入端口（Image、Result、Text、Data）做大小写不敏感原位归一化与重复键冲突拦截，
    /// 绝对保留 inputs 字典中的其他所有上游动态业务汇聚键。
    /// </summary>
    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        foreach (var portName in DeclaredInputPorts)
        {
            if (!TryNormalizeSingleDeclaredPort(inputs, portName, out error))
            {
                return false;
            }
        }

        return true;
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
        out ResultOutputParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            return Fail("Operator instance is required.", out error);
        }

        if (HasDuplicateCaseInsensitiveParameter(@operator, out var duplicateParam))
        {
            return Fail($"Duplicate case-insensitive parameter '{duplicateParam}' is not allowed.", out error);
        }

        if (!TryReadStrictFormatParam(@operator, out var format))
        {
            return Fail("Format must be JSON, CSV or Text.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "SaveToFile", DefaultSaveToFile, out var saveToFile))
        {
            return Fail("SaveToFile must be a valid boolean.", out error);
        }

        if (!TryReadStrictIntParam(@operator, "MaxFormattedCollectionItems", DefaultMaxFormattedCollectionItems, out var maxItems) ||
            maxItems < MinMaxFormattedCollectionItems ||
            maxItems > MaxMaxFormattedCollectionItems)
        {
            return Fail(
                $"MaxFormattedCollectionItems must be an integer between {MinMaxFormattedCollectionItems} and {MaxMaxFormattedCollectionItems}.",
                out error);
        }

        parameters = new ResultOutputParameters(format, saveToFile, maxItems);
        error = string.Empty;
        return true;
    }

    internal static string BuildFormattedOutput(
        Dictionary<string, object> output,
        string format,
        int maxFormattedCollectionItems,
        Func<object, object?>? customNormalizer = null)
    {
        if (output.TryGetValue(TextPortName, out var text) && text is string textValue && !string.IsNullOrWhiteSpace(textValue))
        {
            if (format.Equals(FormatText, StringComparison.OrdinalIgnoreCase))
            {
                return textValue;
            }
        }

        var exportPayload = new Dictionary<string, object?>();
        foreach (var (key, value) in output)
        {
            if (key.Equals(ImagePortName, StringComparison.OrdinalIgnoreCase)
                || key.Equals("Output", StringComparison.OrdinalIgnoreCase)
                || key.Equals("FilePath", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            exportPayload[key] = NormalizeForExport(value, maxFormattedCollectionItems, depth: 0, customNormalizer);
        }

        if (exportPayload.Count == 0)
        {
            return string.Empty;
        }

        if (format.Equals(FormatCsv, StringComparison.OrdinalIgnoreCase))
        {
            return BuildCsv(exportPayload);
        }

        if (format.Equals(FormatText, StringComparison.OrdinalIgnoreCase))
        {
            return string.Join(
                Environment.NewLine,
                exportPayload.Select(kvp => $"{kvp.Key}: {FormatFlatValue(kvp.Value)}"));
        }

        try
        {
            return JsonSerializer.Serialize(exportPayload, IndentedJsonOptions);
        }
        catch
        {
            var fallbackPayload = exportPayload.ToDictionary(
                kvp => kvp.Key,
                kvp => (object?)FormatFlatValue(kvp.Value));
            return JsonSerializer.Serialize(fallbackPayload, IndentedJsonOptions);
        }
    }

    /// <summary>
    /// 将单个值渲染为 CSV/Text 单元格文本。标量按文化无关格式输出；
    /// 结构化值（字典/集合）序列化为紧凑 JSON，避免输出 .NET 类型名。
    /// </summary>
    internal static string FormatFlatValue(object? value)
    {
        switch (value)
        {
            case null:
                return string.Empty;
            case string s:
                return s;
            case bool b:
                return b ? "true" : "false";
            case double d when !double.IsFinite(d):
                return FormatNonFiniteDouble(d);
            case float f when !float.IsFinite(f):
                return FormatNonFiniteFloat(f);
            default:
                if (value is IFormattable formattable)
                {
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                }

                try
                {
                    return JsonSerializer.Serialize(value, CompactJsonOptions);
                }
                catch
                {
                    return SafeToString(value);
                }
        }
    }

    internal static object? NormalizeForExport(
        object? value,
        int maxFormattedCollectionItems,
        int depth = 0,
        Func<object, object?>? customNormalizer = null)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        return NormalizeForExportCore(value, maxFormattedCollectionItems, depth, customNormalizer, visited);
    }

    private static object? NormalizeForExportCore(
        object? value,
        int maxFormattedCollectionItems,
        int depth,
        Func<object, object?>? customNormalizer,
        HashSet<object> visited)
    {
        if (value == null)
        {
            return null;
        }

        if (depth > MaxExportNormalizationDepth)
        {
            return SafeToString(value);
        }

        switch (value)
        {
            case string text:
                return text;
            case bool or byte or sbyte or short or ushort or int or uint or long or ulong or decimal or DateTime or DateTimeOffset or TimeSpan or Guid:
                return value;
            case double d:
                return NormalizeDoubleForExport(d);
            case float f:
                return NormalizeFloatForExport(f);
            case JsonElement jsonElement:
                return jsonElement;
            case byte[] bytes:
                return new { ByteLength = bytes.Length };
            case Region region:
                return new
                {
                    region.Area,
                    region.IsEmpty,
                    BoundingBox = new
                    {
                        region.BoundingBox.X,
                        region.BoundingBox.Y,
                        region.BoundingBox.Width,
                        region.BoundingBox.Height
                    },
                    RunCount = region.RunLengths.Count
                };
            case ClearVision.Product.Core.ValueObjects.DetectionResult detection:
                return new
                {
                    detection.Label,
                    Confidence = NormalizeFloatForExport(detection.Confidence),
                    X = NormalizeFloatForExport(detection.X),
                    Y = NormalizeFloatForExport(detection.Y),
                    Width = NormalizeFloatForExport(detection.Width),
                    Height = NormalizeFloatForExport(detection.Height),
                    CenterX = NormalizeFloatForExport(detection.CenterX),
                    CenterY = NormalizeFloatForExport(detection.CenterY),
                    Area = NormalizeFloatForExport(detection.Area)
                };
            case Position position:
                return new
                {
                    X = NormalizeDoubleForExport(position.X),
                    Y = NormalizeDoubleForExport(position.Y)
                };
            case IntPtr or UIntPtr or Delegate or Stream or WaitHandle or CancellationToken:
                return SafeToString(value);
        }

        if (customNormalizer is not null)
        {
            var custom = customNormalizer(value);
            if (custom is not null)
            {
                return custom;
            }
        }

        if (value is DetectionList detectionList)
        {
            if (!visited.Add(detectionList))
            {
                return "[CircularReference]";
            }

            try
            {
                return NormalizeEnumerableForExport(detectionList.Detections, maxFormattedCollectionItems, depth + 1, customNormalizer, visited);
            }
            finally
            {
                visited.Remove(detectionList);
            }
        }

        if (value is IEnumerable<KeyValuePair<string, object>> dict)
        {
            if (!value.GetType().IsValueType && !visited.Add(value))
            {
                return "[CircularReference]";
            }

            try
            {
                var result = new Dictionary<string, object?>();
                foreach (var kvp in dict)
                {
                    result[kvp.Key] = NormalizeForExportCore(kvp.Value, maxFormattedCollectionItems, depth + 1, customNormalizer, visited);
                }

                return result;
            }
            finally
            {
                if (!value.GetType().IsValueType)
                {
                    visited.Remove(value);
                }
            }
        }

        if (value is IDictionary dictionary)
        {
            if (!value.GetType().IsValueType && !visited.Add(value))
            {
                return "[CircularReference]";
            }

            try
            {
                return NormalizeUntypedDictionaryForExport(dictionary, maxFormattedCollectionItems, depth + 1, customNormalizer, visited);
            }
            finally
            {
                if (!value.GetType().IsValueType)
                {
                    visited.Remove(value);
                }
            }
        }

        if (value is IEnumerable enumerable)
        {
            if (!value.GetType().IsValueType && !visited.Add(value))
            {
                return "[CircularReference]";
            }

            try
            {
                return NormalizeEnumerableForExport(enumerable, maxFormattedCollectionItems, depth + 1, customNormalizer, visited);
            }
            finally
            {
                if (!value.GetType().IsValueType)
                {
                    visited.Remove(value);
                }
            }
        }

        return value.GetType().IsEnum ? value.ToString() : value;
    }

    private static Dictionary<string, object?> NormalizeUntypedDictionaryForExport(
        IDictionary dictionary,
        int maxFormattedCollectionItems,
        int depth,
        Func<object, object?>? customNormalizer,
        HashSet<object> visited)
    {
        var result = new Dictionary<string, object?>();
        foreach (DictionaryEntry entry in dictionary)
        {
            var key = entry.Key?.ToString();
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            result[key] = NormalizeForExportCore(entry.Value, maxFormattedCollectionItems, depth, customNormalizer, visited);
        }

        return result;
    }

    private static object NormalizeEnumerableForExport(
        IEnumerable values,
        int maxFormattedCollectionItems,
        int depth,
        Func<object, object?>? customNormalizer,
        HashSet<object> visited)
    {
        var hasKnownCount = TryGetKnownCount(values, out var knownCount);
        var items = new List<object?>(Math.Min(maxFormattedCollectionItems, 64));
        var hasMore = false;

        foreach (var value in values)
        {
            if (items.Count < maxFormattedCollectionItems)
            {
                items.Add(NormalizeForExportCore(value, maxFormattedCollectionItems, depth, customNormalizer, visited));
            }
            else
            {
                hasMore = true;
                break;
            }
        }

        if (!hasMore && (!hasKnownCount || knownCount <= maxFormattedCollectionItems))
        {
            return items;
        }

        if (hasKnownCount && knownCount >= items.Count)
        {
            return new Dictionary<string, object?>
            {
                ["Items"] = items,
                ["TotalCount"] = knownCount,
                ["OmittedCount"] = knownCount - items.Count,
                ["Truncated"] = true
            };
        }

        return new Dictionary<string, object?>
        {
            ["Items"] = items,
            ["Truncated"] = true
        };
    }

    private static bool TryGetKnownCount(IEnumerable values, out int count)
    {
        if (values is ICollection collection)
        {
            count = collection.Count;
            return true;
        }

        if (values is IReadOnlyCollection<object?> readOnlyObjectCollection)
        {
            count = readOnlyObjectCollection.Count;
            return true;
        }

        foreach (var iface in values.GetType().GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IReadOnlyCollection<>))
            {
                var countProp = iface.GetProperty(nameof(IReadOnlyCollection<object>.Count));
                if (countProp?.GetValue(values) is int genericCount)
                {
                    count = genericCount;
                    return true;
                }
            }
        }

        count = 0;
        return false;
    }

    internal static object NormalizeDoubleForExport(double value) =>
        double.IsFinite(value) ? value : FormatNonFiniteDouble(value);

    internal static object NormalizeFloatForExport(float value) =>
        float.IsFinite(value) ? value : FormatNonFiniteFloat(value);

    private static string FormatNonFiniteDouble(double value) =>
        double.IsPositiveInfinity(value)
            ? "Infinity"
            : double.IsNegativeInfinity(value)
                ? "-Infinity"
                : "NaN";

    private static string FormatNonFiniteFloat(float value) =>
        float.IsPositiveInfinity(value)
            ? "Infinity"
            : float.IsNegativeInfinity(value)
                ? "-Infinity"
                : "NaN";

    internal static string SafeToString(object? value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        try
        {
            return value.ToString() ?? value.GetType().Name;
        }
        catch
        {
            return value.GetType().Name;
        }
    }

    internal static string BuildCsv(Dictionary<string, object?> exportPayload)
    {
        var lines = new List<string>(exportPayload.Count + 1) { "Key,Value" };
        foreach (var (key, value) in exportPayload)
        {
            var escapedKey = CsvSanitizer.FormatField(key);
            var escapedValue = CsvSanitizer.FormatField(FormatFlatValue(value));
            lines.Add($"{escapedKey},{escapedValue}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    internal static bool TryReadStrictFormatParam(Operator @operator, out string format)
    {
        format = DefaultFormat;
        var raw = FindParameter(@operator, "Format")?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        var text = raw switch
        {
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } js => js.GetString(),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = OperatorEnumOptionHelper.StripLabel(text).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        foreach (var candidate in ValidFormats)
        {
            if (trimmed.Equals(candidate, StringComparison.OrdinalIgnoreCase))
            {
                format = candidate;
                return true;
            }
        }

        return false;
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

        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return bool.TryParse(text.Trim(), out value);
    }

    internal static bool TryReadStrictIntParam(Operator @operator, string paramName, int defaultValue, out int value)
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

        if (raw is JsonElement { ValueKind: JsonValueKind.Number } jn && jn.TryGetInt32(out value))
        {
            return true;
        }

        var text = raw is string s ? s : raw is JsonElement { ValueKind: JsonValueKind.String } js ? js.GetString() : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool HasDuplicateCaseInsensitiveParameter(Operator @operator, out string duplicateName)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var param in @operator.Parameters)
        {
            if (!string.IsNullOrWhiteSpace(param?.Name) && !seen.Add(param.Name))
            {
                duplicateName = param.Name;
                return true;
            }
        }

        duplicateName = string.Empty;
        return false;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.OrdinalIgnoreCase));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class ResultOutputImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [ResultOutputCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "ResultOutput passes through 1/3/4-channel images natively via ImageWrapper.AddRef() while preserving depth and channel count.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count.",
            "Lossless reference-counted passthrough without implicit depth scaling; non-finite values rejected for CV_32F/CV_64F.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for ResultOutput image passthrough.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not admitted by ResultOutput image passthrough.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits native industrial image depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels on optional Image passthrough port.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Lossless reference-counted passthrough; reject NaN/Infinity for floating-point variants.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
