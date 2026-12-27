using System.Globalization;
using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;

namespace ClearVision.Product.Infrastructure.Operators;

internal readonly record struct ImageSaveParameters(
    string Directory,
    string FileNameTemplate,
    string Format,
    string Extension,
    int Quality,
    bool Overwrite,
    bool CreateFolder,
    string TimestampFormat);

internal readonly record struct ImageSaveEncodingPlan(
    string NormalizedFormat,
    string Extension,
    bool DropAlphaToBgr,
    bool ConvertTo8Bit,
    bool RequiresSplitMerge);

/// <summary>
/// 图像保存算子纯托管核心逻辑（零 OpenCvSharp 原生依赖）：
/// 负责文化无关严格参数解析与弃用别名回退、路径穿越防护、模板占位符展开、
/// 防覆盖递增序号路径解析、格式位深兼容规划、输入端口归一化及 28 变体图像输入契约。
/// </summary>
internal static class ImageSaveCore
{
    internal const string ImagePortName = "Image";
    internal const string DefaultFileNameTemplate = "NG_{yyyyMMdd_HHmmss}_{Guid}.jpg";
    internal const int DefaultQuality = 90;
    internal const int MinQuality = 1;
    internal const int MaxQuality = 100;
    internal const bool DefaultOverwrite = false;
    internal const bool DefaultCreateFolder = true;
    internal const string DefaultTimestampFormat = "yyyyMMdd_HHmmss";
    internal const int MaxImageDimension = 32768;

    private static readonly string[] ValidFormats = ["png", "jpg", "jpeg", "bmp", "tiff", "tif"];

    internal static ValidationResult ValidateParameters(Operator @operator) =>
        TryParseParameters(@operator, out _, out var error)
            ? ValidationResult.Valid()
            : ValidationResult.Invalid(error);

    public static bool TryNormalizeInputPorts(Dictionary<string, object>? inputs, out string error)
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

    internal static bool TryParseParameters(
        Operator @operator,
        out ImageSaveParameters parameters,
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

        var directory = ResolveDirectory(@operator);
        if (OperatorParameterValueSemantics.IsMissing(directory))
        {
            return Fail("Directory/FolderPath 不能为空", out error);
        }

        var fileNameTemplate = ResolveFileNameTemplate(@operator);
        if (!TryValidateFileName(fileNameTemplate, out error))
        {
            return false;
        }

        var format = ResolveFormat(@operator, fileNameTemplate);
        if (!ValidFormats.Contains(format, StringComparer.OrdinalIgnoreCase))
        {
            return Fail($"Format 必须是以下之一: {string.Join(", ", ValidFormats)}", out error);
        }

        var normalizedFormat = NormalizeFormat(format);
        var extension = GetExtensionForFormat(normalizedFormat);

        if (!TryResolveQuality(@operator, out var quality, out error))
        {
            return false;
        }

        if (!TryReadStrictBoolParam(@operator, "Overwrite", DefaultOverwrite, out var overwrite))
        {
            return Fail("Overwrite must be a valid boolean.", out error);
        }

        if (!TryReadStrictBoolParam(@operator, "CreateFolder", DefaultCreateFolder, out var createFolder))
        {
            return Fail("CreateFolder must be a valid boolean.", out error);
        }

        if (!TryReadStrictStringParam(@operator, "TimestampFormat", DefaultTimestampFormat, out var timestampFormat))
        {
            return Fail("TimestampFormat must be a valid string.", out error);
        }

        if (string.IsNullOrWhiteSpace(timestampFormat))
        {
            timestampFormat = DefaultTimestampFormat;
        }
        else
        {
            timestampFormat = timestampFormat.Trim();
            if (!TryValidateTimestampFormat(timestampFormat, out error))
            {
                return false;
            }
        }

        parameters = new ImageSaveParameters(
            directory,
            fileNameTemplate,
            normalizedFormat,
            extension,
            quality,
            overwrite,
            createFolder,
            timestampFormat);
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

    internal static bool TryValidateTimestampFormat(string format, out string error)
    {
        try
        {
            var rendered = DateTime.UtcNow.ToString(format, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(rendered))
            {
                return Fail("TimestampFormat rendered an empty value.", out error);
            }

            if (rendered.Contains('/') ||
                rendered.Contains('\\') ||
                rendered.Contains(':') ||
                rendered.Contains("..", StringComparison.Ordinal) ||
                rendered.Any(char.IsControl) ||
                rendered.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return Fail("TimestampFormat contains invalid filename characters or path separators.", out error);
            }

            error = string.Empty;
            return true;
        }
        catch (FormatException)
        {
            return Fail($"TimestampFormat '{format}' is invalid.", out error);
        }
    }

    internal static bool TryValidateFileName(string fileName, out string error)
    {
        error = string.Empty;
        if (OperatorParameterValueSemantics.IsMissing(fileName))
        {
            error = "FileNameTemplate/FileName 不能为空";
            return false;
        }

        if (fileName.Any(char.IsControl))
        {
            error = "FileNameTemplate/FileName 包含非法控制字符";
            return false;
        }

        if (Path.IsPathRooted(fileName) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(':') ||
            fileName.Contains(Path.DirectorySeparatorChar) ||
            fileName.Contains(Path.AltDirectorySeparatorChar) ||
            fileName.Contains(Path.VolumeSeparatorChar) ||
            fileName.Contains("..", StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            error = "FileNameTemplate/FileName 只允许文件名，不能包含绝对路径、目录分隔符、盘符或 .. 路径";
            return false;
        }

        if (fileName is "." or ".." ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "FileNameTemplate/FileName 包含非法文件名字符";
            return false;
        }

        return true;
    }

    internal static bool TryResolveContainedPath(
        string directory,
        string fileName,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;
        if (!TryValidateFileName(fileName, out error))
        {
            return false;
        }

        var fullDir = Path.GetFullPath(directory);
        var dirPrefix = EnsureSingleTrailingDirectorySeparator(fullDir);
        var candidate = Path.GetFullPath(Path.Combine(fullDir, fileName));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (candidate.Length <= dirPrefix.Length || !candidate.StartsWith(dirPrefix, comparison))
        {
            return Fail("Target file path escapes the configured Directory.", out error);
        }

        fullPath = candidate;
        error = string.Empty;
        return true;
    }


    internal static string EnsureSingleTrailingDirectorySeparator(string directoryPath)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(directoryPath);
        if (trimmed.Length == 0)
        {
            return Path.DirectorySeparatorChar.ToString();
        }

        var lastChar = trimmed[^1];
        return lastChar == '/' || lastChar == '\\' ||
               lastChar == Path.DirectorySeparatorChar || lastChar == Path.AltDirectorySeparatorChar
            ? trimmed
            : trimmed + Path.DirectorySeparatorChar;
    }

    internal static string ExpandFileNameTemplate(
        string template,
        DateTime? timestamp = null,
        string? guidToken = null,
        string? timestampFormat = null)
    {
        var now = timestamp ?? DateTime.Now;
        var guid = guidToken ?? Guid.NewGuid().ToString("N");
        var effectiveTimestampFormat = string.IsNullOrWhiteSpace(timestampFormat)
            ? DefaultTimestampFormat
            : timestampFormat.Trim();

        var result = template;
        result = result.Replace("{timestamp}", now.ToString(effectiveTimestampFormat, CultureInfo.InvariantCulture));
        result = result.Replace("{yyyyMMdd_HHmmss}", now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        result = result.Replace("{date}", now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        result = result.Replace("{time}", now.ToString("HHmmss", CultureInfo.InvariantCulture));
        result = result.Replace("{year}", now.Year.ToString(CultureInfo.InvariantCulture));
        result = result.Replace("{month}", now.Month.ToString("D2", CultureInfo.InvariantCulture));
        result = result.Replace("{day}", now.Day.ToString("D2", CultureInfo.InvariantCulture));
        result = result.Replace("{Guid}", guid);
        result = result.Replace("{guid}", guid);

        return result;
    }

    internal static string NormalizeFormat(string format)
    {
        return format.Trim().TrimStart('.').ToLowerInvariant() switch
        {
            "jpeg" => "jpg",
            "tif" => "tiff",
            var other => other
        };
    }

    internal static string GetExtensionForFormat(string format)
    {
        return NormalizeFormat(format) switch
        {
            "jpg" => ".jpg",
            "bmp" => ".bmp",
            "tiff" => ".tiff",
            _ => ".png"
        };
    }

    internal static string EnsureExtension(string fileName, string format)
    {
        var extension = GetExtensionForFormat(format);
        if (!fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            return Path.ChangeExtension(fileName, extension);
        }

        return fileName;
    }

    internal const int MaxUniqueOutputAttempts = 10_000;

    internal static void ResolveUniqueOutputPath(
        string directory,
        string fileName,
        bool overwrite,
        out string actualFileName,
        out string fullPath)
    {
        if (!TryResolveUniqueOutputPath(directory, fileName, overwrite, 0, out actualFileName, out fullPath, out _, out var error))
        {
            throw new InvalidOperationException(error);
        }
    }

    internal static bool TryResolveUniqueOutputPath(
        string directory,
        string fileName,
        bool overwrite,
        int startCounter,
        out string actualFileName,
        out string fullPath,
        out int nextCounter,
        out string error)
    {
        actualFileName = fileName;
        fullPath = Path.Combine(directory, actualFileName);
        nextCounter = Math.Max(1, startCounter);
        error = string.Empty;

        if (overwrite)
        {
            return true;
        }

        if (startCounter <= 0 && !File.Exists(fullPath))
        {
            nextCounter = 1;
            return true;
        }

        var dir = Path.GetDirectoryName(fullPath) ?? directory;
        var name = Path.GetFileNameWithoutExtension(fullPath);
        var ext = Path.GetExtension(fullPath);
        var counter = Math.Max(1, startCounter);

        while (counter <= MaxUniqueOutputAttempts)
        {
            var candidateName = $"{name}_{counter:D3}{ext}";
            var candidatePath = Path.Combine(dir, candidateName);
            counter++;
            if (!File.Exists(candidatePath))
            {
                actualFileName = candidateName;
                fullPath = candidatePath;
                nextCounter = counter;
                return true;
            }
        }

        actualFileName = string.Empty;
        fullPath = string.Empty;
        nextCounter = MaxUniqueOutputAttempts + 1;
        return Fail(
            $"Unable to allocate a unique output file name for '{fileName}' after {MaxUniqueOutputAttempts} attempts.",
            out error);
    }

    internal static ImageSaveEncodingPlan BuildEncodingPlan(string format, string depthName, int channels)
    {
        var normalizedFormat = NormalizeFormat(format);
        var extension = GetExtensionForFormat(normalizedFormat);

        var dropAlpha = normalizedFormat == "jpg" && channels == 4;
        var convertTo8Bit = normalizedFormat switch
        {
            "png" => depthName is not ("CV_8U" or "CV_16U"),
            "tiff" => depthName is not ("CV_8U" or "CV_16U" or "CV_32F"),
            "jpg" => depthName is not "CV_8U",
            "bmp" => depthName is not "CV_8U",
            _ => depthName is not "CV_8U"
        };

        var requiresSplitMerge = dropAlpha || (convertTo8Bit && channels > 1 && depthName is "CV_16S" or "CV_64F");
        return new ImageSaveEncodingPlan(normalizedFormat, extension, dropAlpha, convertTo8Bit, requiresSplitMerge);
    }

    private static string ResolveDirectory(Operator @operator)
    {
        var directory = ReadStringOrEmpty(@operator, "Directory");
        var legacyDirectory = ReadStringOrEmpty(@operator, "FolderPath");

        if (IsExplicitlyConfigured(@operator, "Directory"))
        {
            return directory;
        }

        if (!string.IsNullOrWhiteSpace(legacyDirectory))
        {
            return legacyDirectory;
        }

        return directory;
    }

    private static string ResolveFileNameTemplate(Operator @operator)
    {
        var hasTemplate = HasParameter(@operator, "FileNameTemplate");
        var hasLegacyTemplate = HasParameter(@operator, "FileName");
        var template = hasTemplate
            ? ReadStringOrDefault(@operator, "FileNameTemplate", DefaultFileNameTemplate)
            : string.Empty;
        var legacyTemplate = hasLegacyTemplate
            ? ReadStringOrEmpty(@operator, "FileName")
            : string.Empty;

        if (IsExplicitlyConfigured(@operator, "FileNameTemplate"))
        {
            return template;
        }

        if (!string.IsNullOrWhiteSpace(legacyTemplate))
        {
            return legacyTemplate;
        }

        if (!string.IsNullOrWhiteSpace(template))
        {
            return template;
        }

        return DefaultFileNameTemplate;
    }

    private static string ResolveFormat(Operator @operator, string fileNameTemplate)
    {
        var explicitFormat = ReadStringOrEmpty(@operator, "Format");
        if (!string.IsNullOrWhiteSpace(explicitFormat))
        {
            return explicitFormat.Trim().TrimStart('.').ToLowerInvariant();
        }

        var metadataTemplateExplicit = IsExplicitlyConfigured(@operator, "FileNameTemplate");
        var metadataTemplate = HasParameter(@operator, "FileNameTemplate")
            ? ReadStringOrDefault(@operator, "FileNameTemplate", DefaultFileNameTemplate)
            : DefaultFileNameTemplate;
        var legacyTemplate = HasParameter(@operator, "FileName")
            ? ReadStringOrEmpty(@operator, "FileName")
            : string.Empty;

        var metadataExtension = Path.GetExtension(metadataTemplate);
        if (metadataTemplateExplicit)
        {
            if (!string.IsNullOrWhiteSpace(metadataExtension))
            {
                return metadataExtension.TrimStart('.').ToLowerInvariant();
            }

            var resolvedExtension = Path.GetExtension(fileNameTemplate);
            if (!string.IsNullOrWhiteSpace(resolvedExtension))
            {
                return resolvedExtension.TrimStart('.').ToLowerInvariant();
            }

            return "png";
        }

        var legacyExtension = Path.GetExtension(legacyTemplate);
        if (!string.IsNullOrWhiteSpace(legacyExtension))
        {
            return legacyExtension.TrimStart('.').ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(metadataExtension))
        {
            return metadataExtension.TrimStart('.').ToLowerInvariant();
        }

        return "png";
    }

    private static bool TryResolveQuality(Operator @operator, out int quality, out string error)
    {
        string targetParam;
        if (IsExplicitlyConfigured(@operator, "Quality"))
        {
            targetParam = "Quality";
        }
        else if (HasParameter(@operator, "JpegQuality"))
        {
            targetParam = "JpegQuality";
        }
        else if (HasParameter(@operator, "Quality"))
        {
            targetParam = "Quality";
        }
        else
        {
            quality = DefaultQuality;
            error = string.Empty;
            return true;
        }

        if (!TryReadStrictIntParam(@operator, targetParam, DefaultQuality, out quality) ||
            quality < MinQuality || quality > MaxQuality)
        {
            return Fail($"Quality/JpegQuality 必须在 {MinQuality}-{MaxQuality} 之间", out error);
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryReadStrictStringParam(Operator @operator, string paramName, string defaultValue, out string value)
    {
        value = defaultValue;
        var raw = FindParameter(@operator, paramName)?.Value;
        if (raw is null or JsonElement { ValueKind: JsonValueKind.Null })
        {
            return true;
        }

        switch (raw)
        {
            case string s:
                value = s;
                return true;
            case JsonElement { ValueKind: JsonValueKind.String } js:
                value = js.GetString() ?? string.Empty;
                return true;
            default:
                value = string.Empty;
                return false;
        }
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
        return !string.IsNullOrWhiteSpace(text) && bool.TryParse(text.Trim(), out value);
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
        return !string.IsNullOrWhiteSpace(text) &&
               int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static string ReadStringOrEmpty(Operator @operator, string paramName) =>
        ReadStringOrDefault(@operator, paramName, string.Empty);

    private static string ReadStringOrDefault(Operator @operator, string paramName, string defaultValue)
    {
        return TryReadStrictStringParam(@operator, paramName, defaultValue, out var value)
            ? value
            : defaultValue;
    }

    private static bool HasParameter(Operator @operator, string name) =>
        FindParameter(@operator, name) is not null;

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

    private static bool IsExplicitlyConfigured(Operator @operator, string name)
    {
        var parameter = FindParameter(@operator, name);
        if (parameter == null)
        {
            return false;
        }

        return !string.Equals(parameter.ValueJson, parameter.DefaultValueJson, StringComparison.Ordinal);
    }

    private static bool Fail(string message, out string error)
    {
        error = message;
        return false;
    }
}

public sealed class ImageSaveImageContractProvider : IOperatorImageContractProvider
{
    private static readonly string[] AdmittedDepths = ["CV_8U", "CV_16U", "CV_16S", "CV_32F", "CV_64F"];
    private static readonly string[] RejectedDepths = ["CV_8S", "CV_32S"];
    private static readonly int[] AdmittedChannels = [1, 3, 4];

    public IReadOnlyList<ImageInputContract> GetContracts(
        OperatorType operatorType,
        IReadOnlyList<string> imageInputPorts,
        OperatorLifecycle lifecycle)
    {
        var ports = imageInputPorts is { Count: > 0 } ? imageInputPorts : [ImageSaveCore.ImagePortName];
        var variants = new List<ImageContractVariant>(28);
        variants.AddRange(ImageContractVariantFactory.Allowed(
            "Default",
            AdmittedDepths,
            AdmittedChannels,
            "ImageSave encodes 1/3/4-channel images across CV_8U/CV_16U/CV_16S/CV_32F/CV_64F with format-aware depth/channel safety (preserving native PNG 16U and TIFF 16U/32F, and safely converting unsupported layouts to CV_8U/BGR).",
            static (_, _) => ImageContractVerification.VerifiedSupport,
            "FormatAwareSafeEncode",
            "Writes encoded image file in the selected format (PNG/TIFF preserve supported high depths; JPG/BMP and unsupported signed/float depths convert safely to CV_8U).",
            "Reject non-finite values for CV_32F/CV_64F; overflow-safe linear normalization with half-range scaling for extreme CV_64F values when converting to CV_8U.",
            "E2_EXECUTABLE_PROBE",
            failureCode: "IMAGE_NONFINITE_INPUT",
            inputValuePolicy: static depth => depth is "CV_32F" or "CV_64F"
                ? ImageContractInputValuePolicy.RejectNonFinite
                : ImageContractInputValuePolicy.Any));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            AdmittedDepths,
            [2],
            "Unsupported 2-channel image layout for ImageSave.",
            "IMAGE_CHANNELS_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));
        variants.AddRange(ImageContractVariantFactory.Rejected(
            "Default",
            RejectedDepths,
            [1, 2, 3, 4],
            "CV_8S and CV_32S depths are not admitted by ImageSave.",
            "IMAGE_DEPTH_UNSUPPORTED",
            "E2_EXECUTABLE_PROBE"));

        return ports.Select(port => new ImageInputContract(
            port,
            AdmittedDepths,
            AdmittedChannels,
            AdmittedDepths,
            "Admits CV_8U, CV_16U, CV_16S, CV_32F, and CV_64F for 1, 3, and 4 channels with format-aware bit-depth-safe encoding.",
            "FormatAwareSafeEncode",
            "Writes encoded image file to disk (PNG/TIFF preserve native supported depths; other combinations convert safely to CV_8U/BGR).",
            "Reject NaN/Infinity for floating-point variants and reject dimensions above 32768px.",
            variants,
            "RejectNaNAndInfinityForFloatingVariants",
            "IMAGE_DEPTH_UNSUPPORTED",
            OperatorImageContractResolver.ContractVersion)).ToArray();
    }
}
