using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct ImageAcquisitionParameters(
    string SourceType,
    string FilePath,
    string CameraId,
    double ExposureTimeUs,
    double GainDb,
    string TriggerMode);

/// <summary>
/// 图像采集算子纯托管核心逻辑（零 OpenCvSharp 原生依赖）：
/// 负责文化无关严格参数解析与弃用别名冲突检测、输入端口大小写归一化、
/// 尺寸上限校验及 28 变体图像输入契约定义。
/// </summary>
internal static class ImageAcquisitionCore
{
    internal const string ImagePortName = "Image";
    internal const string FilePathPortName = "FilePath";

    internal const string SourceTypeFile = "File";
    internal const string SourceTypeCamera = "Camera";

    internal const string DefaultSourceType = SourceTypeFile;
    internal const double DefaultExposureTimeUs = 5000.0;
    internal const double MinExposureTimeUs = 1.0;
    internal const double MaxExposureTimeUs = 10_000_000.0;
    internal const double DefaultGainDb = 1.0;
    internal const double MinGainDb = 0.0;
    internal const double MaxGainDb = 100.0;
    internal const string DefaultTriggerMode = "Software";

    internal const int MaxImageDimension = 32768;

    private static readonly string[] AllowedTriggerModes = ["Software", "External", "Continuous"];

    internal static ValidationResult ValidateParameters(Operator @operator)
    {
        if (!TryParseParameters(@operator, out var parameters, out var error))
        {
            return ValidationResult.Invalid(error);
        }

        if (parameters.SourceType.Equals(SourceTypeCamera, StringComparison.OrdinalIgnoreCase) &&
            OperatorParameterValueSemantics.IsMissing(parameters.CameraId))
        {
            return ValidationResult.Invalid("CameraId is required when SourceType is Camera.");
        }

        return ValidationResult.Valid();
    }

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
    {
        error = string.Empty;
        if (inputs is null)
        {
            return true;
        }

        return TryNormalizeSingleDeclaredPort(inputs, ImagePortName, out error)
            && TryNormalizeSingleDeclaredPort(inputs, FilePathPortName, out error);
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
        out ImageAcquisitionParameters parameters,
        out string error)
    {
        parameters = default;
        if (@operator is null)
        {
            return Fail("Operator instance is required.", out error);
        }

        if (!TryValidateUniqueParameters(@operator, out error))
        {
            return false;
        }

        if (!TryResolveSourceType(@operator, out var sourceType, out error))
        {
            return false;
        }

        if (!TryResolveStringWithAliases(@operator, "FilePath", ["filePath"], out var filePath, out error))
        {
            return false;
        }

        if (!TryResolveStringWithAliases(@operator, "CameraId", ["CameraBindingId", "cameraId"], out var cameraId, out error))
        {
            return false;
        }

        if (!TryReadStrictDoubleParam(@operator, "ExposureTime", DefaultExposureTimeUs, out var exposureTimeUs) ||
            exposureTimeUs < MinExposureTimeUs ||
            exposureTimeUs > MaxExposureTimeUs)
        {
            return Fail(
                $"ExposureTime must be a finite number between {MinExposureTimeUs} and {MaxExposureTimeUs} us.",
                out error);
        }

        if (!TryReadStrictDoubleParam(@operator, "Gain", DefaultGainDb, out var gainDb) ||
            gainDb < MinGainDb ||
            gainDb > MaxGainDb)
        {
            return Fail(
                $"Gain must be a finite number between {MinGainDb} and {MaxGainDb} dB.",
                out error);
        }

        if (!TryResolveTriggerMode(@operator, out var triggerMode, out error))
        {
            return false;
        }

        parameters = new ImageAcquisitionParameters(
            sourceType,
            filePath,
            cameraId,
            exposureTimeUs,
            gainDb,
            triggerMode);
        error = string.Empty;
        return true;
    }

    internal static bool TryValidateDimensions(int width, int height, out string error)
    {
        if (width <= 0 || height <= 0)
        {
            return Fail($"Image dimensions must be positive (actual: {width}x{height}).", out error);
        }

        if (width > MaxImageDimension || height > MaxImageDimension)
        {
            return Fail(
                $"Image dimensions ({width}x{height}) exceed maximum supported limit ({MaxImageDimension}px).",
                out error);
        }

        error = string.Empty;
        return true;
    }

    internal static string NormalizeSourceType(string? value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? DefaultSourceType : value.Trim();
        var separatorIndex = normalized.IndexOf('|', StringComparison.Ordinal);
        if (separatorIndex >= 0)
        {
            normalized = normalized[..separatorIndex].Trim();
        }

        var token = normalized.ToLowerInvariant();
        if (token == "camera" ||
            token.Contains("cam", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("相机", StringComparison.Ordinal) ||
            normalized.Contains("摄像", StringComparison.Ordinal))
        {
            return SourceTypeCamera;
        }

        if (token == "file" ||
            token.Contains("image", StringComparison.OrdinalIgnoreCase) ||
            token.Contains("path", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("文件", StringComparison.Ordinal) ||
            normalized.Contains("图像", StringComparison.Ordinal) ||
            normalized.Contains("图片", StringComparison.Ordinal) ||
            normalized.Contains("路径", StringComparison.Ordinal))
        {
            return SourceTypeFile;
        }

        return normalized;
    }

    internal static string NormalizeTriggerMode(string? value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? DefaultTriggerMode : value.Trim();
        var separatorIndex = normalized.IndexOf('|', StringComparison.Ordinal);
        if (separatorIndex >= 0)
        {
            normalized = normalized[..separatorIndex].Trim();
        }

        foreach (var allowed in AllowedTriggerModes)
        {
            if (normalized.Equals(allowed, StringComparison.OrdinalIgnoreCase))
            {
                return allowed;
            }
        }

        return normalized switch
        {
            "软件触发" => "Software",
            "外部触发" => "External",
            "连续采集" => "Continuous",
            _ => normalized
        };
    }

    private static bool TryResolveSourceType(Operator @operator, out string sourceType, out string error)
    {
        sourceType = DefaultSourceType;
        var hasCanonical = TryReadExplicitStringParam(@operator, "SourceType", out var canonicalValue);
        var hasAlias = TryReadExplicitStringParam(@operator, "sourceType", out var aliasValue);

        var canonicalProvided = hasCanonical && !string.IsNullOrWhiteSpace(canonicalValue);
        var aliasProvided = hasAlias && !string.IsNullOrWhiteSpace(aliasValue);

        if (canonicalProvided && aliasProvided)
        {
            var normalizedCanonical = NormalizeSourceType(canonicalValue);
            var normalizedAlias = NormalizeSourceType(aliasValue);
            if (!string.Equals(normalizedCanonical, normalizedAlias, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(
                    $"Conflicting values for SourceType ('{canonicalValue}') and deprecated alias sourceType ('{aliasValue}').",
                    out error);
            }

            sourceType = normalizedCanonical;
        }
        else if (canonicalProvided)
        {
            sourceType = NormalizeSourceType(canonicalValue);
        }
        else if (aliasProvided)
        {
            sourceType = NormalizeSourceType(aliasValue);
        }
        else
        {
            sourceType = DefaultSourceType;
        }

        if (!sourceType.Equals(SourceTypeFile, StringComparison.OrdinalIgnoreCase) &&
            !sourceType.Equals(SourceTypeCamera, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("SourceType must be File or Camera.", out error);
        }

        error = string.Empty;
        return true;
    }

    private static bool TryResolveTriggerMode(Operator @operator, out string triggerMode, out string error)
    {
        triggerMode = DefaultTriggerMode;
        if (!TryReadExplicitStringParam(@operator, "TriggerMode", out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            error = string.Empty;
            return true;
        }

        var normalized = NormalizeTriggerMode(raw);
        if (!AllowedTriggerModes.Contains(normalized, StringComparer.Ordinal))
        {
            return Fail(
                $"TriggerMode must be one of {string.Join(", ", AllowedTriggerModes)} (actual: '{raw}').",
                out error);
        }

        triggerMode = normalized;
        error = string.Empty;
        return true;
    }

    private static bool TryResolveStringWithAliases(
        Operator @operator,
        string canonicalName,
        string[] aliases,
        out string value,
        out string error)
    {
        value = string.Empty;
        var hasCanonicalParam = FindParameter(@operator, canonicalName) is not null;
        var hasCanonicalValue = TryReadExplicitStringParam(@operator, canonicalName, out var canonicalRaw);
        var canonicalTrimmed = hasCanonicalValue ? canonicalRaw.Trim() : string.Empty;
        var canonicalNonMissing = hasCanonicalValue && !OperatorParameterValueSemantics.IsMissing(canonicalTrimmed);

        if (hasCanonicalParam && !canonicalNonMissing)
        {
            // Keep an explicit canonical empty/default parameter authoritative over any deprecated alias.
            value = string.Empty;
            error = string.Empty;
            return true;
        }

        string? winnerName = canonicalNonMissing ? canonicalName : null;
        string? winnerValue = canonicalNonMissing ? canonicalTrimmed : null;

        foreach (var alias in aliases)
        {
            if (!TryReadExplicitStringParam(@operator, alias, out var aliasRaw) ||
                OperatorParameterValueSemantics.IsMissing(aliasRaw))
            {
                continue;
            }

            var trimmedAlias = aliasRaw.Trim();
            if (winnerValue is not null && !string.Equals(winnerValue, trimmedAlias, StringComparison.Ordinal))
            {
                return Fail(
                    $"Conflicting values for '{winnerName}' ('{winnerValue}') and alias '{alias}' ('{trimmedAlias}').",
                    out error);
            }

            if (winnerValue is null)
            {
                winnerName = alias;
                winnerValue = trimmedAlias;
            }
        }

        value = winnerValue ?? string.Empty;
        error = string.Empty;
        return true;
    }

    private static bool TryReadExplicitStringParam(Operator @operator, string paramName, out string value)
    {
        value = string.Empty;
        var param = FindParameter(@operator, paramName);
        if (param?.Value is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return false;
        }

        switch (param.Value)
        {
            case string s:
                value = s;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } js:
                value = js.GetString() ?? string.Empty;
                return true;
            default:
                value = Convert.ToString(param.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                return true;
        }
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
            case string s when double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var sd):
                candidate = sd;
                break;
            case JsonElement { ValueKind: JsonValueKind.String } js when
                double.TryParse(js.GetString()?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var jsd):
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

        value = candidate == 0.0 ? 0.0 : candidate;
        return true;
    }

    private static bool TryValidateUniqueParameters(Operator @operator, out string error)
    {
        error = string.Empty;
        var seenExact = new HashSet<string>(StringComparer.Ordinal);
        var seenNonAliasCaseInsensitive = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var param in @operator.Parameters)
        {
            if (param is null || string.IsNullOrEmpty(param.Name))
            {
                continue;
            }

            if (!seenExact.Add(param.Name))
            {
                error = $"Duplicate parameter '{param.Name}' is not allowed.";
                return false;
            }

            // SourceType/sourceType、FilePath/filePath、CameraId/cameraId 走显式弃用别名冲突检测
            if (param.Name is "SourceType" or "sourceType" or "FilePath" or "filePath" or "CameraId" or "cameraId" or "CameraBindingId")
            {
                continue;
            }

            if (seenNonAliasCaseInsensitive.TryGetValue(param.Name, out var existing))
            {
                error = $"Duplicate case-colliding parameters '{existing}' and '{param.Name}' are not allowed.";
                return false;
            }

            seenNonAliasCaseInsensitive[param.Name] = param.Name;
        }

        return true;
    }

    private static Parameter? FindParameter(Operator @operator, string paramName) =>
        @operator.Parameters.FirstOrDefault(p => p.Name.Equals(paramName, StringComparison.Ordinal));

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class ImageAcquisitionImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [ImageAcquisitionCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "ImageAcquisition preserves native industrial camera and offline file depths (CV_8U/CV_16U/CV_16S/CV_32F/CV_64F) across 1, 3, and 4 channels losslessly.",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "None",
            "Preserve admitted input depth and channel count without implicit conversion.",
            "Lossless passthrough via ImreadModes.Unchanged or AddRef()/Clone(); non-finite values rejected for CV_32F/CV_64F.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for ImageAcquisition.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not admitted by ImageAcquisition.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits native industrial camera and file depths (CV_8U, CV_16U, CV_16S, CV_32F, CV_64F) for 1, 3 and 4 channels.",
            "None",
            "Preserve admitted input depth and channel count.",
            "Lossless passthrough; reject NaN/Infinity for floating-point variants and reject dimensions above 32768px.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
