using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station;

public sealed class StationSiteProfileStore
{
    private const string LocalProfileId = "local-site";
    private const string LocalUpdatedBy = "local-engineer";
    private readonly string _rootPath;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };

    public StationSiteProfileStore()
        : this(null)
    {
    }

    public StationSiteProfileStore(string? rootPath)
    {
        _rootPath = string.IsNullOrWhiteSpace(rootPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClearVisionStation")
            : Path.GetFullPath(rootPath);
        Directory.CreateDirectory(_rootPath);
    }

    public string GetProfilePath(RuntimePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var projectId = ResolveProjectId(package);
        if (projectId != Guid.Empty)
        {
            return Path.Combine(_rootPath, "profiles", $"project-{projectId:N}", "site-profile.json");
        }

        return GetLegacyProfilePath(package);
    }

    public string GetLegacyProfilePath(RuntimePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var profileDirectoryName =
            $"{SanitizePathSegment(package.Manifest.PackageId, "package")}_{SanitizeFlowHash(package.Manifest.FlowHash)}";
        return Path.Combine(_rootPath, "profiles", profileDirectoryName, "site-profile.json");
    }

    public RuntimeSiteProfile LoadOrCreate(RuntimePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        var legacyPath = GetLegacyProfilePath(package);
        var profilePath = GetProfilePath(package);
        if (TryLoadValidatedProfile(legacyPath, package, out var exactProfile))
        {
            if (!string.Equals(legacyPath, profilePath, StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(profilePath))
            {
                var normalizedMigrated = PrepareProfileMetadata(package, exactProfile!, exactProfile!.Revision);
                WriteProfileFile(profilePath, JsonSerializer.Serialize(normalizedMigrated, _jsonOptions));
                return RuntimeParameterOverrideApplier.CloneProfile(normalizedMigrated);
            }

            return exactProfile!;
        }

        if (!string.Equals(legacyPath, profilePath, StringComparison.OrdinalIgnoreCase) &&
            TryLoadValidatedProfile(profilePath, package, out var inheritedProfile))
        {
            return inheritedProfile!;
        }

        return CreateLocalProfileFromPackageDefault(package);
    }

    public RuntimeSiteProfile Save(RuntimePackage package, RuntimeSiteProfile profile)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(profile);

        var nextProfile = PrepareProfileForWrite(package, profile, profile.Revision + 1);
        WriteProfile(package, nextProfile);
        return RuntimeParameterOverrideApplier.CloneProfile(nextProfile);
    }

    public string GetSuggestedExportFileName(RuntimePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);

        return $"{SanitizePathSegment(package.Manifest.PackageId, "package")}-site-profile.json";
    }

    public void ExportToFile(RuntimePackage package, RuntimeSiteProfile? profile, string filePath)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var exportProfile = NormalizeProfileForExport(package, profile);
        var resolvedPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(resolvedPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(exportProfile, _jsonOptions);
        File.WriteAllText(resolvedPath, json);
    }

    public RuntimeSiteProfile ImportFromFile(RuntimePackage package, string filePath)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var resolvedPath = Path.GetFullPath(filePath);
        var json = File.ReadAllText(resolvedPath);
        return Import(package, json);
    }

    public RuntimeSiteProfile Import(RuntimePackage package, string json)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        RuntimeSiteProfile importedProfile;
        try
        {
            importedProfile = JsonSerializer.Deserialize<RuntimeSiteProfile>(json, _jsonOptions)
                ?? throw new InvalidOperationException("导入的 Profile 文件为空或格式无效。");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("导入的 Profile 文件不是有效的 JSON。", ex);
        }

        if (!MatchesPackage(importedProfile, package))
        {
            throw new InvalidOperationException("导入的 Profile 与当前运行包不匹配。");
        }

        var rebound = RebindProfileToPackage(importedProfile, package);
        RuntimeParameterValidator.ThrowIfInvalid(package.ParameterSchema, rebound);
        var currentRevision = LoadOrCreate(package).Revision;
        var nextProfile = PrepareProfileForWrite(package, rebound, currentRevision + 1);
        WriteProfile(package, nextProfile);
        return RuntimeParameterOverrideApplier.CloneProfile(nextProfile);
    }

    public RuntimeSiteProfile ResetToPackageDefault(RuntimePackage package, RuntimeSiteProfile? currentProfile)
    {
        ArgumentNullException.ThrowIfNull(package);

        var revision = currentProfile?.Revision ?? package.DefaultSiteProfile.Revision;
        var profile = new RuntimeSiteProfile
        {
            ProfileId = LocalProfileId,
            ProjectId = ResolveProjectId(package),
            PackageId = package.Manifest.PackageId,
            PackageVersion = package.Manifest.PackageVersion,
            FlowHash = package.Manifest.FlowHash,
            Revision = revision + 1,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedBy = LocalUpdatedBy,
            Overrides = []
        };

        RuntimeParameterValidator.ThrowIfInvalid(package.ParameterSchema, profile);
        WriteProfile(package, profile);
        return RuntimeParameterOverrideApplier.CloneProfile(profile);
    }

    private RuntimeSiteProfile CreateLocalProfileFromPackageDefault(RuntimePackage package)
    {
        var profile = RuntimeParameterOverrideApplier.CloneProfile(package.DefaultSiteProfile);
        profile.ProfileId = LocalProfileId;
        profile.ProjectId = ResolveProjectId(package);
        profile.PackageId = package.Manifest.PackageId;
        profile.PackageVersion = package.Manifest.PackageVersion;
        profile.FlowHash = package.Manifest.FlowHash;
        profile.UpdatedBy = LocalUpdatedBy;
        return profile;
    }

    private RuntimeSiteProfile NormalizeProfileForExport(RuntimePackage package, RuntimeSiteProfile? profile)
    {
        var exportProfile = profile == null
            ? CreateLocalProfileFromPackageDefault(package)
            : RuntimeParameterOverrideApplier.CloneProfile(profile);
        exportProfile.ProfileId = string.IsNullOrWhiteSpace(exportProfile.ProfileId)
            ? LocalProfileId
            : exportProfile.ProfileId;
        exportProfile.ProjectId = ResolveProjectId(package);
        exportProfile.PackageId = package.Manifest.PackageId;
        exportProfile.PackageVersion = package.Manifest.PackageVersion;
        exportProfile.FlowHash = package.Manifest.FlowHash;
        exportProfile.UpdatedAtUtc = exportProfile.UpdatedAtUtc == default
            ? DateTimeOffset.UtcNow
            : exportProfile.UpdatedAtUtc;
        exportProfile.UpdatedBy = string.IsNullOrWhiteSpace(exportProfile.UpdatedBy)
            ? LocalUpdatedBy
            : exportProfile.UpdatedBy;

        RuntimeParameterValidator.ThrowIfInvalid(package.ParameterSchema, exportProfile);
        return exportProfile;
    }

    private RuntimeSiteProfile PrepareProfileForWrite(RuntimePackage package, RuntimeSiteProfile sourceProfile, int revision)
    {
        var nextProfile = PrepareProfileMetadata(package, sourceProfile, revision);
        RuntimeParameterValidator.ThrowIfInvalid(package.ParameterSchema, nextProfile);
        return nextProfile;
    }

    private static RuntimeSiteProfile PrepareProfileMetadata(RuntimePackage package, RuntimeSiteProfile sourceProfile, int revision)
    {
        var nextProfile = RuntimeParameterOverrideApplier.CloneProfile(sourceProfile);
        nextProfile.ProfileId = LocalProfileId;
        nextProfile.ProjectId = ResolveProjectId(package);
        nextProfile.PackageId = package.Manifest.PackageId;
        nextProfile.PackageVersion = package.Manifest.PackageVersion;
        nextProfile.FlowHash = package.Manifest.FlowHash;
        nextProfile.Revision = revision;
        nextProfile.UpdatedAtUtc = DateTimeOffset.UtcNow;
        nextProfile.UpdatedBy = LocalUpdatedBy;
        return nextProfile;
    }

    private bool TryLoadValidatedProfile(string profilePath, RuntimePackage package, out RuntimeSiteProfile? loadedProfile)
    {
        loadedProfile = null;
        if (!File.Exists(profilePath))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(profilePath);
            var profile = JsonSerializer.Deserialize<RuntimeSiteProfile>(json, _jsonOptions);
            if (profile == null || !MatchesPackage(profile, package))
            {
                return false;
            }

            var rebound = RebindProfileToPackage(profile, package);
            var validation = RuntimeParameterValidator.Validate(package.ParameterSchema, rebound);
            if (validation.IsValid)
            {
                loadedProfile = rebound;
                return true;
            }

            // 包升级删改了部分参数定义时，保留仍匹配的现场调参覆盖项，不丢失历史调参
            var schemaIds = package.ParameterSchema.Parameters
                .Select(p => p.Id)
                .ToHashSet(StringComparer.Ordinal);
            var filtered = RuntimeParameterOverrideApplier.CloneProfile(rebound);
            filtered.Overrides = filtered.Overrides
                .Where(item => schemaIds.Contains(item.ParameterId))
                .ToList();
            if (RuntimeParameterValidator.Validate(package.ParameterSchema, filtered).IsValid)
            {
                loadedProfile = filtered;
                return true;
            }
        }
        catch
        {
            // Invalid local profiles are ignored so the package default remains runnable.
        }

        return false;
    }

    private static RuntimeSiteProfile RebindProfileToPackage(RuntimeSiteProfile profile, RuntimePackage package)
    {
        var rebound = RuntimeParameterOverrideApplier.CloneProfile(profile);
        rebound.ProjectId = ResolveProjectId(package);
        rebound.PackageId = package.Manifest.PackageId;
        rebound.PackageVersion = package.Manifest.PackageVersion;
        rebound.FlowHash = package.Manifest.FlowHash;
        return rebound;
    }

    private static Guid ResolveProjectId(RuntimePackage package)
    {
        if (package.Manifest.ProjectId != Guid.Empty)
        {
            return package.Manifest.ProjectId;
        }

        return package.Manifest.SourceProjectId;
    }

    private void WriteProfile(RuntimePackage package, RuntimeSiteProfile profile)
    {
        var json = JsonSerializer.Serialize(profile, _jsonOptions);
        var profilePath = GetProfilePath(package);
        WriteProfileFile(profilePath, json);

        var legacyPath = GetLegacyProfilePath(package);
        if (!string.Equals(legacyPath, profilePath, StringComparison.OrdinalIgnoreCase))
        {
            WriteProfileFile(legacyPath, json);
        }
    }

    private static void WriteProfileFile(string profilePath, string json)
    {
        var directory = Path.GetDirectoryName(profilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(profilePath, json);
    }

    private static bool MatchesPackage(RuntimeSiteProfile profile, RuntimePackage package)
    {
        var projectId = ResolveProjectId(package);
        if (projectId != Guid.Empty && profile.ProjectId != Guid.Empty)
        {
            return profile.ProjectId == projectId;
        }

        return string.Equals(profile.PackageId, package.Manifest.PackageId, StringComparison.Ordinal) &&
               string.Equals(profile.FlowHash, package.Manifest.FlowHash, StringComparison.OrdinalIgnoreCase);
    }

    private static string SanitizeFlowHash(string flowHash)
    {
        var normalized = flowHash;
        if (normalized.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized["sha256:".Length..];
        }

        return SanitizePathSegment(normalized, "flow");
    }

    private static string SanitizePathSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(value.Trim().Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
    }
}
