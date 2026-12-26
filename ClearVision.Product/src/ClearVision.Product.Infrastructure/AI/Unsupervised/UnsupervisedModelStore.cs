using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearVision.Product.Infrastructure.AI.Unsupervised;

public static class UnsupervisedScenario
{
    public const string VariationModel = "variation_model";
    public const string PatchCore = "patchcore";
    public const string ColorAnomaly = "color_anomaly";

    public static string Normalize(string? raw)
    {
        return (raw ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "variation_model" or "variation" or "golden_template" => VariationModel,
            "patchcore" or "anomaly" or "anomaly_detection" => PatchCore,
            "color_anomaly" or "color" or "color_distribution" => ColorAnomaly,
            _ => throw new ArgumentException($"Unsupported unsupervised scenario: '{raw}'.", nameof(raw))
        };
    }

    public static string ResolveOperatorTypeName(string scenario)
    {
        return Normalize(scenario) switch
        {
            VariationModel => "VariationModel",
            PatchCore => "AnomalyDetection",
            ColorAnomaly => "ColorAnomaly",
            _ => throw new ArgumentException($"Unsupported unsupervised scenario: '{scenario}'.", nameof(scenario))
        };
    }
}

public sealed class UnsupervisedValidationSummary
{
    public int OkCount { get; init; }
    public int NgCount { get; init; }
    public double OkPassRate { get; init; }
    public double? NgDetectionRate { get; init; }
    public double OkMaxScore { get; init; }
    public double? NgMinScore { get; init; }
    public double RecommendedThreshold { get; init; }
    public string Strategy { get; init; } = string.Empty;
    public DateTime EvaluatedAtUtc { get; init; } = DateTime.UtcNow;
}

public sealed class UnsupervisedModelRecord
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Scenario { get; init; } = string.Empty;
    public string OperatorType { get; init; } = string.Empty;
    public string ArtifactFileName { get; init; } = string.Empty;
    public string ArtifactPath { get; init; } = string.Empty;
    public string ArtifactSha256 { get; init; } = string.Empty;
    public long ArtifactSizeBytes { get; init; }
    public string? CompanionModelPath { get; init; }
    public string? CompanionManifestPath { get; init; }
    public string? FeatureExtractorId { get; init; }
    public double RecommendedThreshold { get; set; } = 0.35;
    public double ActiveThreshold { get; set; } = 0.35;
    public int TrainingSampleCount { get; init; }
    public Dictionary<string, object?> Parameters { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public UnsupervisedValidationSummary? ValidationSummary { get; set; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed record ScannedSampleImage(
    string FilePath,
    string FileName,
    long SizeBytes);

/// <summary>
/// 全局无监督模型库存储（默认落盘于 App_Data/Models/Unsupervised/）：
/// 跨工程复用，提供原子 JSON 索引持久化、模型资产目录管理及本地图像目录安全扫描。
/// </summary>
public sealed class UnsupervisedModelStore
{
    public const int MaxScanImageCount = 2000;

    private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _catalogPath;

    public string RootDirectory { get; }

    public UnsupervisedModelStore(string? rootDirectory = null)
    {
        RootDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(rootDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "App_Data", "Models", "Unsupervised")
                : rootDirectory);
        Directory.CreateDirectory(RootDirectory);
        _catalogPath = Path.Combine(RootDirectory, "catalog.json");
    }

    public IReadOnlyList<UnsupervisedModelRecord> List()
    {
        _gate.Wait();
        try
        {
            return LoadCatalogUnsafe()
                .OrderByDescending(m => m.UpdatedAtUtc)
                .ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    public UnsupervisedModelRecord? GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        _gate.Wait();
        try
        {
            return LoadCatalogUnsafe()
                .FirstOrDefault(m => string.Equals(m.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _gate.Release();
        }
    }

    public string AllocateModelDirectory(string modelId)
    {
        var safeId = SanitizeModelId(modelId);
        var dir = Path.Combine(RootDirectory, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public UnsupervisedModelRecord Upsert(UnsupervisedModelRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.IsNullOrWhiteSpace(record.Id))
        {
            throw new ArgumentException("Model Id is required.", nameof(record));
        }

        _gate.Wait();
        try
        {
            var models = LoadCatalogUnsafe();
            var idx = models.FindIndex(m => string.Equals(m.Id, record.Id, StringComparison.OrdinalIgnoreCase));
            record.UpdatedAtUtc = DateTime.UtcNow;
            if (idx >= 0)
            {
                models[idx] = record;
            }
            else
            {
                models.Add(record);
            }

            SaveCatalogUnsafe(models);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public UnsupervisedModelRecord? UpdateMetadata(
        string id,
        string? name = null,
        string? description = null,
        double? activeThreshold = null,
        UnsupervisedValidationSummary? validationSummary = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        _gate.Wait();
        try
        {
            var models = LoadCatalogUnsafe();
            var target = models.FirstOrDefault(m => string.Equals(m.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (target == null) return null;

            if (!string.IsNullOrWhiteSpace(name))
            {
                target.Name = name.Trim();
            }

            if (description != null)
            {
                target.Description = description.Trim();
            }

            if (activeThreshold.HasValue && double.IsFinite(activeThreshold.Value))
            {
                target.ActiveThreshold = Math.Clamp(activeThreshold.Value, 0.01, 1.0);
            }

            if (validationSummary != null)
            {
                target.ValidationSummary = validationSummary;
                target.RecommendedThreshold = validationSummary.RecommendedThreshold;
            }

            target.UpdatedAtUtc = DateTime.UtcNow;
            SaveCatalogUnsafe(models);
            return target;
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        _gate.Wait();
        try
        {
            var models = LoadCatalogUnsafe();
            var idx = models.FindIndex(m => string.Equals(m.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;

            var removed = models[idx];
            models.RemoveAt(idx);
            SaveCatalogUnsafe(models);

            TryDeleteOwnedModelDirectory(removed.Id, removed.ArtifactPath);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string ValidateLocalImageFilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("图像路径不能为空。", nameof(path));
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("不允许使用 UNC 网络路径作为本地样本图。", nameof(path));
        }

        var fullPath = Path.GetFullPath(trimmed);
        if (Directory.Exists(fullPath))
        {
            throw new ArgumentException($"路径是目录而非图像文件：{fullPath}", nameof(path));
        }

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"样本图文件不存在：{fullPath}", fullPath);
        }

        var ext = Path.GetExtension(fullPath);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedImageExtensions.Contains(ext))
        {
            throw new ArgumentException($"不支持的图像格式（仅支持 PNG/JPG/BMP/WEBP/TIFF）：{ext}", nameof(path));
        }

        var attrs = File.GetAttributes(fullPath);
        var info = new FileInfo(fullPath);
        if ((attrs & FileAttributes.ReparsePoint) != 0 || !string.IsNullOrEmpty(info.LinkTarget))
        {
            throw new ArgumentException("不允许使用符号链接或重解析点作为本地样本图。", nameof(path));
        }

        return fullPath;
    }

    public static IReadOnlyList<ScannedSampleImage> ScanFolderImages(
        string folderPath,
        bool recursive = false,
        int maxCount = 500)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            throw new ArgumentException("文件夹路径不能为空。", nameof(folderPath));
        }

        var trimmed = folderPath.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException("不允许扫描 UNC 网络路径。", nameof(folderPath));
        }

        var fullDir = Path.GetFullPath(trimmed);
        if (!Directory.Exists(fullDir))
        {
            throw new DirectoryNotFoundException($"文件夹不存在：{fullDir}");
        }

        var dirInfo = new DirectoryInfo(fullDir);
        if ((dirInfo.Attributes & FileAttributes.ReparsePoint) != 0 || !string.IsNullOrEmpty(dirInfo.LinkTarget))
        {
            throw new ArgumentException("不允许扫描符号链接目录。", nameof(folderPath));
        }

        var limit = Math.Clamp(maxCount, 1, MaxScanImageCount);
        var searchOption = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var results = new List<ScannedSampleImage>();

        foreach (var file in Directory.EnumerateFiles(fullDir, "*.*", searchOption))
        {
            var ext = Path.GetExtension(file);
            if (string.IsNullOrWhiteSpace(ext) || !AllowedImageExtensions.Contains(ext))
            {
                continue;
            }

            try
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || !string.IsNullOrEmpty(info.LinkTarget))
                {
                    continue;
                }

                results.Add(new ScannedSampleImage(info.FullName, info.Name, info.Length));
                if (results.Count >= limit)
                {
                    break;
                }
            }
            catch
            {
                // 跳过无权读取的个别文件
            }
        }

        return results.OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(Path.GetFullPath(path));
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private List<UnsupervisedModelRecord> LoadCatalogUnsafe()
    {
        if (!File.Exists(_catalogPath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(_catalogPath);
            var doc = JsonSerializer.Deserialize<CatalogDocument>(json, JsonOptions);
            return doc?.Models ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveCatalogUnsafe(List<UnsupervisedModelRecord> models)
    {
        Directory.CreateDirectory(RootDirectory);
        var payload = JsonSerializer.Serialize(new CatalogDocument { Models = models }, JsonOptions);
        var tempPath = $"{_catalogPath}.{Guid.NewGuid():N}.tmp";
        var backupPath = $"{_catalogPath}.bak";
        try
        {
            File.WriteAllText(tempPath, payload);
            if (File.Exists(_catalogPath))
            {
                File.Replace(tempPath, _catalogPath, backupPath, ignoreMetadataErrors: true);
                if (File.Exists(backupPath))
                {
                    try { File.Delete(backupPath); } catch { /* ignore */ }
                }
            }
            else
            {
                File.Move(tempPath, _catalogPath);
            }
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }

            throw;
        }
    }

    private void TryDeleteOwnedModelDirectory(string id, string artifactPath)
    {
        try
        {
            var normalizedRoot = EnsureTrailingSeparator(Path.GetFullPath(RootDirectory));
            var safeDir = Path.GetFullPath(Path.Combine(RootDirectory, SanitizeModelId(id)));
            if (safeDir.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(safeDir))
            {
                Directory.Delete(safeDir, recursive: true);
                return;
            }

            if (!string.IsNullOrWhiteSpace(artifactPath))
            {
                var fullArtifact = Path.GetFullPath(artifactPath);
                if (fullArtifact.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(fullArtifact))
                {
                    File.Delete(fullArtifact);
                }
            }
        }
        catch
        {
            // 文件占用时忽略清理失败，索引已成功移除
        }
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static string SanitizeModelId(string raw)
    {
        var chars = raw.Trim().Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray();
        return chars.Length > 0 ? new string(chars) : $"unsup_{Guid.NewGuid():N}"[..16];
    }

    private sealed class CatalogDocument
    {
        public List<UnsupervisedModelRecord> Models { get; init; } = [];
    }
}
