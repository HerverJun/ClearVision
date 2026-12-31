using System.Text.Json;
using System.Text.RegularExpressions;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Runtime;

public sealed partial class RuntimePackageValidator
{
    public async Task<RuntimePackageValidationResult> ValidateAsync(RuntimePackage package, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);

        var result = new RuntimePackageValidationResult();
        var manifest = package.Manifest;

        if (!File.Exists(Path.Combine(package.RootPath, "package.json")))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "PackageManifestMissing", "package.json is required.");
        }

        if (!File.Exists(package.FlowFilePath))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "FlowFileMissing", "The entry flow file is missing.", manifest.EntryFlow);
        }

        if (!File.Exists(Path.Combine(package.RootPath, "runtime-profile.json")))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "RuntimeProfileMissing", "runtime-profile.json is required.");
        }

        if (!File.Exists(Path.Combine(package.RootPath, "quality", "validation-report.json")))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ValidationReportMissing", "quality/validation-report.json is required.");
        }

        if (package.Flow.Operators.Count == 0)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "FlowEmpty", "The package flow does not contain any operators.");
        }

        if (!string.Equals(manifest.RuntimeApiVersion, "1.0", StringComparison.Ordinal))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "RuntimeApiVersionMismatch",
                $"Unsupported runtimeApiVersion '{manifest.RuntimeApiVersion}'. Expected '1.0'.");
        }

        if (string.IsNullOrWhiteSpace(manifest.PackageVersion))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "PackageVersionMissing",
                "packageVersion is required in package.json.");
        }

        if (manifest.ProjectId != Guid.Empty &&
            manifest.SourceProjectId != Guid.Empty &&
            manifest.ProjectId != manifest.SourceProjectId)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "ProjectIdMismatch",
                $"The manifest projectId '{manifest.ProjectId:D}' does not match sourceProjectId '{manifest.SourceProjectId:D}'.");
        }

        if (!manifest.ExportAllowed)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ExportBlocked", "The package manifest marks exportAllowed as false.");
        }

        if (manifest.PendingParameters.Count > 0)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "PendingParameters",
                "The package manifest still contains pending parameters.");
        }

        if (manifest.MissingResources.Count > 0)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "MissingResources",
                "The package manifest still contains missing resources.");
        }

        var packageFlow = package.Flow.ToEntity();
        foreach (var op in NestedExecutionFlowCatalog.EnumerateFlows(packageFlow).SelectMany(item => item.Operators))
        {
            if (OperatorExposureCatalog.IsDisabled(op.Type))
            {
                var entry = OperatorExposureCatalog.GetEntry(op.Type);
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "OPERATOR_DISABLED_IN_PACKAGE",
                    $"Operator '{op.Name}' ({op.Type}) is disabled and cannot be loaded in a runtime package: {entry.Reason}",
                    manifest.EntryFlow);
            }
            else if (ExecutionResourceBindingManifest.UsesModbusRtuAuthority(op))
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "OPERATOR_DISABLED_IN_PACKAGE",
                    $"Operator '{op.Name}' ({op.Type}) uses retired Modbus RTU mode (MODBUS_RTU_UNSUPPORTED) and cannot be loaded in a runtime package.",
                    manifest.EntryFlow);
            }
        }

        var decisionIssues = FinalDecisionResolver.Validate(packageFlow);
        foreach (var issue in decisionIssues)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, issue.Code, issue.Message, manifest.EntryFlow);
        }

        var computedHash = ExecutionFlowIdentity.ComputeFlowHash(packageFlow);
        if (!string.Equals(manifest.FlowHash, computedHash, StringComparison.OrdinalIgnoreCase))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "FlowHashMismatch",
                $"The manifest flowHash '{manifest.FlowHash}' does not match the actual flow hash '{computedHash}'.");
        }

        var computedDecisionHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(
            packageFlow.DecisionConfiguration);
        if (string.IsNullOrWhiteSpace(manifest.DecisionConfigurationHash) ||
            !string.Equals(manifest.DecisionConfigurationHash, computedDecisionHash, StringComparison.OrdinalIgnoreCase))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "DecisionConfigurationHashMismatch",
                $"The manifest decisionConfigurationHash '{manifest.DecisionConfigurationHash}' does not match the actual decision configuration hash '{computedDecisionHash}'.");
        }

        if (manifest.EntryFlow.Contains("..", StringComparison.Ordinal))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "EntryFlowTraversal",
                "entryFlow must stay under the package root.",
                manifest.EntryFlow);
        }

        if (!package.ValidationReport.IsValid)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Warning,
                "ValidationReportMarkedInvalid",
                "The embedded validation report is marked invalid.");
        }

        ValidateProjectAssetsRoot(package, result);
        await ValidateProjectAssetsAsync(package, result, cancellationToken);
        await ValidateBundledResourcesAsync(package, result, cancellationToken);
        await ScanForSecretsAsync(package.RootPath, result, cancellationToken);

        return result;
    }

    private static void ValidateProjectAssetsRoot(RuntimePackage package, RuntimePackageValidationResult result)
    {
        var projectAssetsRoot = package.Manifest.FieldExtensions.ProjectAssets;
        if (string.IsNullOrWhiteSpace(projectAssetsRoot))
        {
            return;
        }

        try
        {
            var resolved = RuntimePathGuard.ResolveAssetPath(package.RootPath, projectAssetsRoot);
            if (!Directory.Exists(resolved))
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "ProjectAssetsRootMissing",
                    "The package manifest points to a missing project assets root.",
                    projectAssetsRoot);
            }
        }
        catch (RuntimePackageException ex)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "ProjectAssetsRootInvalid",
                ex.Message,
                projectAssetsRoot);
        }
    }

    private static async Task ValidateProjectAssetsAsync(
        RuntimePackage package,
        RuntimePackageValidationResult result,
        CancellationToken cancellationToken)
    {
        var assets = package.Manifest.Assets;
        if (assets == null)
        {
            return;
        }

        if (assets.SchemaVersion != 1)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "ProjectAssetsSchemaVersionUnsupported",
                $"Unsupported runtime package assets schemaVersion '{assets.SchemaVersion}'. Expected '1'.");
        }

        var relativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var calibrationAssets = assets.CalibrationAssets ?? [];
        var spatialAssets = assets.SpatialAssets ?? [];

        foreach (var asset in calibrationAssets)
        {
            await ValidateProjectAssetFileAsync(
                package,
                asset,
                relativePaths,
                "CalibrationBundleV2",
                DeserializeCalibrationAsset,
                ValidateCalibrationAssetFile,
                result,
                cancellationToken);
        }

        foreach (var asset in spatialAssets)
        {
            await ValidateProjectAssetFileAsync(
                package,
                asset,
                relativePaths,
                null,
                DeserializeSpatialAsset,
                ValidateSpatialAssetFile,
                result,
                cancellationToken);
        }
    }

    private static async Task ValidateProjectAssetFileAsync<TAsset>(
        RuntimePackage package,
        RuntimePackageProjectAsset manifestAsset,
        HashSet<string> relativePaths,
        string? requiredKind,
        Func<byte[], TAsset?> deserialize,
        Action<RuntimePackageProjectAsset, TAsset, RuntimePackageValidationResult> validateAsset,
        RuntimePackageValidationResult result,
        CancellationToken cancellationToken)
        where TAsset : class
    {
        if (string.IsNullOrWhiteSpace(manifestAsset.AssetId))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetIdMissing", "Project asset id is required.", manifestAsset.RelativePath);
        }

        if (string.IsNullOrWhiteSpace(manifestAsset.Kind))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetKindMissing", "Project asset kind is required.", manifestAsset.RelativePath);
        }

        if (requiredKind != null &&
            !string.Equals(manifestAsset.Kind, requiredKind, StringComparison.Ordinal))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "ProjectAssetKindMismatch",
                $"Project asset kind must be {requiredKind}.",
                manifestAsset.RelativePath);
        }

        if (!string.Equals(manifestAsset.Status, "authority", StringComparison.OrdinalIgnoreCase))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetNotAuthority", "Project asset must be an authority asset.", manifestAsset.RelativePath);
        }

        if (!IsSha256Hash(manifestAsset.ContentHash))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetContentHashInvalid", "Project asset contentHash must be a sha256 hash.", manifestAsset.RelativePath);
        }

        if (!IsSha256Hash(manifestAsset.FileHash))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetFileHashInvalid", "Project asset fileHash must be a sha256 hash.", manifestAsset.RelativePath);
        }

        if (!relativePaths.Add(manifestAsset.RelativePath))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetPathDuplicate", "Project asset relativePath is duplicated.", manifestAsset.RelativePath);
        }

        string assetPath;
        try
        {
            assetPath = RuntimePathGuard.ResolveAssetPath(package.RootPath, manifestAsset.RelativePath);
        }
        catch (RuntimePackageException ex)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetPathInvalid", ex.Message, manifestAsset.RelativePath);
            return;
        }

        if (!File.Exists(assetPath))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetFileMissing", "Project asset file is missing.", manifestAsset.RelativePath);
            return;
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(assetPath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetFileUnreadable", ex.Message, manifestAsset.RelativePath);
            return;
        }

        var actualFileHash = RuntimePathGuard.ComputeSha256(bytes);
        if (!string.Equals(actualFileHash, manifestAsset.FileHash, StringComparison.Ordinal))
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "ProjectAssetFileHashMismatch",
                $"Project asset fileHash '{manifestAsset.FileHash}' does not match actual hash '{actualFileHash}'.",
                manifestAsset.RelativePath);
            return;
        }

        TAsset? asset;
        try
        {
            asset = deserialize(bytes);
        }
        catch (JsonException ex)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetJsonMalformed", ex.Message, manifestAsset.RelativePath);
            return;
        }

        if (asset == null)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetJsonMalformed", "Project asset JSON could not be parsed.", manifestAsset.RelativePath);
            return;
        }

        validateAsset(manifestAsset, asset, result);
    }

    private static async Task ValidateBundledResourcesAsync(
        RuntimePackage package,
        RuntimePackageValidationResult result,
        CancellationToken cancellationToken)
    {
        var relativeManifestPath = string.IsNullOrWhiteSpace(package.Manifest.FieldExtensions.ModelAssets)
            ? "field/model-assets.json"
            : package.Manifest.FieldExtensions.ModelAssets;

        string manifestPath;
        try
        {
            manifestPath = RuntimePathGuard.ResolveAssetPath(package.RootPath, relativeManifestPath);
        }
        catch (RuntimePackageException ex)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ModelAssetsManifestPathInvalid", ex.Message, relativeManifestPath);
            return;
        }

        var resourcesRoot = Path.Combine(package.RootPath, "assets", "resources");
        var hasBundledResourceFiles = Directory.Exists(resourcesRoot) &&
                                      Directory.EnumerateFileSystemEntries(resourcesRoot, "*", SearchOption.AllDirectories).Any();
        if (!File.Exists(manifestPath))
        {
            if (hasBundledResourceFiles)
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "ModelAssetsManifestMissing",
                    "Package contains assets/resources files but field/model-assets.json is missing.",
                    relativeManifestPath);
            }

            return;
        }

        ModelAssetsManifest? manifest;
        try
        {
            var manifestBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken);
            manifest = JsonSerializer.Deserialize<ModelAssetsManifest>(manifestBytes, RuntimeJson.SerializerOptions);
        }
        catch (JsonException ex)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ModelAssetsJsonMalformed", ex.Message, relativeManifestPath);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ModelAssetsManifestUnreadable", ex.Message, relativeManifestPath);
            return;
        }

        if (manifest?.Assets == null)
        {
            return;
        }

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in manifest.Assets)
        {
            if (string.IsNullOrWhiteSpace(asset.RelativePath))
            {
                AddIssue(result, RuntimeIssueSeverity.Error, "BundledResourcePathMissing", "Bundled resource relativePath is required.", relativeManifestPath);
                continue;
            }

            string resolvedPath;
            try
            {
                resolvedPath = RuntimePathGuard.ResolveAssetPath(package.RootPath, asset.RelativePath);
            }
            catch (RuntimePackageException ex)
            {
                AddIssue(result, RuntimeIssueSeverity.Error, "BundledResourcePathInvalid", ex.Message, asset.RelativePath);
                continue;
            }

            if (!seenPaths.Add(asset.RelativePath))
            {
                continue;
            }

            if (string.Equals(asset.Kind, "directory", StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(resolvedPath))
                {
                    AddIssue(
                        result,
                        RuntimeIssueSeverity.Error,
                        "BundledResourceMissing",
                        "Bundled resource directory is missing.",
                        asset.RelativePath);
                }

                continue;
            }

            if (!File.Exists(resolvedPath))
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "BundledResourceMissing",
                    "Bundled resource file is missing.",
                    asset.RelativePath);
                continue;
            }

            var fileInfo = new FileInfo(resolvedPath);
            if (asset.LengthBytes.HasValue && fileInfo.Length != asset.LengthBytes.Value)
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "BundledResourceLengthMismatch",
                    $"Bundled resource length {fileInfo.Length} does not match manifest length {asset.LengthBytes.Value}.",
                    asset.RelativePath);
                continue;
            }

            if (string.IsNullOrWhiteSpace(asset.Sha256))
            {
                continue;
            }

            if (!IsSha256Hash(asset.Sha256))
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "BundledResourceHashInvalid",
                    "Bundled resource sha256 must be a sha256 digest.",
                    asset.RelativePath);
                continue;
            }

            try
            {
                await using var stream = File.OpenRead(resolvedPath);
                var digest = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken);
                var actualHash = $"sha256:{Convert.ToHexString(digest).ToLowerInvariant()}";
                if (!string.Equals(actualHash, asset.Sha256, StringComparison.Ordinal))
                {
                    AddIssue(
                        result,
                        RuntimeIssueSeverity.Error,
                        "BundledResourceHashMismatch",
                        $"Bundled resource sha256 '{asset.Sha256}' does not match actual hash '{actualHash}'.",
                        asset.RelativePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AddIssue(result, RuntimeIssueSeverity.Error, "BundledResourceUnreadable", ex.Message, asset.RelativePath);
            }
        }
    }

    private sealed class ModelAssetsManifest
    {
        public List<ModelAssetEntry>? Assets { get; set; }
    }

    private sealed class ModelAssetEntry
    {
        public string RelativePath { get; set; } = string.Empty;

        public string Kind { get; set; } = string.Empty;

        public long? LengthBytes { get; set; }

        public string? Sha256 { get; set; }
    }

    private static ProjectCalibrationAssetDto? DeserializeCalibrationAsset(byte[] bytes) =>
        JsonSerializer.Deserialize<ProjectCalibrationAssetDto>(bytes, ProjectAssetJson.Options);

    private static ProjectSpatialAssetDto? DeserializeSpatialAsset(byte[] bytes) =>
        JsonSerializer.Deserialize<ProjectSpatialAssetDto>(bytes, ProjectAssetJson.Options);

    private static void ValidateCalibrationAssetFile(
        RuntimePackageProjectAsset manifestAsset,
        ProjectCalibrationAssetDto asset,
        RuntimePackageValidationResult result)
    {
        ValidateCommonAssetFile(
            manifestAsset,
            asset.AssetId,
            asset.Kind,
            asset.Version,
            asset.ProjectRevision,
            asset.Status,
            asset.ContentHash,
            asset.Payload,
            result);

        if (!string.Equals(asset.Kind, "CalibrationBundleV2", StringComparison.Ordinal))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetKindMismatch", "Calibration asset file must be CalibrationBundleV2.", manifestAsset.RelativePath);
        }

        if (!TryReadPayloadInt32(asset.Payload, "schemaVersion", out var schemaVersion) ||
            schemaVersion != 2)
        {
            AddIssue(
                result,
                RuntimeIssueSeverity.Error,
                "ProjectCalibrationBundleSchemaUnsupported",
                $"CalibrationBundleV2 payload schemaVersion must be 2, got '{schemaVersion?.ToString() ?? "missing"}'.",
                manifestAsset.RelativePath);
        }
    }

    private static void ValidateSpatialAssetFile(
        RuntimePackageProjectAsset manifestAsset,
        ProjectSpatialAssetDto asset,
        RuntimePackageValidationResult result) =>
        ValidateCommonAssetFile(
            manifestAsset,
            asset.AssetId,
            asset.Kind,
            asset.Version,
            asset.ProjectRevision,
            asset.Status,
            asset.ContentHash,
            asset.Payload,
            result);

    private static void ValidateCommonAssetFile(
        RuntimePackageProjectAsset manifestAsset,
        string assetId,
        string kind,
        string version,
        long projectRevision,
        string status,
        string contentHash,
        JsonElement payload,
        RuntimePackageValidationResult result)
    {
        if (!string.Equals(assetId, manifestAsset.AssetId, StringComparison.Ordinal))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetMetadataMismatch", "Project asset file assetId does not match manifest.", manifestAsset.RelativePath);
        }

        if (!string.Equals(kind, manifestAsset.Kind, StringComparison.Ordinal))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetMetadataMismatch", "Project asset file kind does not match manifest.", manifestAsset.RelativePath);
        }

        if (!string.Equals(version, manifestAsset.Version, StringComparison.Ordinal))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetMetadataMismatch", "Project asset file version does not match manifest.", manifestAsset.RelativePath);
        }

        if (projectRevision != manifestAsset.ProjectRevision)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetMetadataMismatch", "Project asset file projectRevision does not match manifest.", manifestAsset.RelativePath);
        }

        if (!string.Equals(status, manifestAsset.Status, StringComparison.OrdinalIgnoreCase))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetMetadataMismatch", "Project asset file status does not match manifest.", manifestAsset.RelativePath);
        }

        if (!string.Equals(contentHash, manifestAsset.ContentHash, StringComparison.Ordinal))
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetMetadataMismatch", "Project asset file contentHash does not match manifest.", manifestAsset.RelativePath);
        }

        try
        {
            var payloadHash = ProjectAssetJson.ComputePayloadHash(payload);
            if (!string.Equals(payloadHash, manifestAsset.ContentHash, StringComparison.Ordinal))
            {
                AddIssue(
                    result,
                    RuntimeIssueSeverity.Error,
                    "ProjectAssetContentHashMismatch",
                    $"Project asset payload hash '{payloadHash}' does not match manifest contentHash '{manifestAsset.ContentHash}'.",
                    manifestAsset.RelativePath);
            }
        }
        catch (InvalidOperationException ex)
        {
            AddIssue(result, RuntimeIssueSeverity.Error, "ProjectAssetPayloadInvalid", ex.Message, manifestAsset.RelativePath);
        }
    }

    private static async Task ScanForSecretsAsync(string root, RuntimePackageValidationResult result, CancellationToken cancellationToken)
    {
        foreach (var path in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var text = await File.ReadAllTextAsync(path, cancellationToken);

            if (SecretKeyPattern().IsMatch(text))
            {
                AddIssue(result, RuntimeIssueSeverity.Error, "SecretLikeField", "Package contains a suspicious secret-like field name.", relative);
            }

            if (SecretValuePattern().IsMatch(text))
            {
                AddIssue(result, RuntimeIssueSeverity.Error, "SecretLikeValue", "Package contains a suspicious high-risk token value.", relative);
            }

            if (LocalAbsolutePathPattern().IsMatch(text))
            {
                AddIssue(result, RuntimeIssueSeverity.Error, "LocalAbsolutePath", "Package contains a local absolute path.", relative);
            }
        }
    }

    private static bool IsSha256Hash(string? value)
    {
        const string prefix = "sha256:";
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length != prefix.Length + 64 ||
            !value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        return value[prefix.Length..].All(ch =>
            ch is >= '0' and <= '9' ||
            ch is >= 'a' and <= 'f');
    }

    private static bool TryReadPayloadInt32(JsonElement payload, string propertyName, out int? value)
    {
        value = null;
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty(propertyName, out var property) ||
            !property.TryGetInt32(out var parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static void AddIssue(
        RuntimePackageValidationResult result,
        RuntimeIssueSeverity severity,
        string code,
        string message,
        string? relativePath = null)
    {
        result.Issues.Add(new RuntimePackageValidationIssue
        {
            Severity = severity,
            Code = code,
            Message = message,
            RelativePath = relativePath
        });
    }

    [GeneratedRegex("\"(?:apiKey|api_key|token|secret|password|privateKey|accessKey)\"\\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretKeyPattern();

    [GeneratedRegex("(?:sk-[A-Za-z0-9_-]{20,}|ghp_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16})", RegexOptions.CultureInvariant)]
    private static partial Regex SecretValuePattern();

    [GeneratedRegex("\"[A-Za-z]:(?:\\\\\\\\|/)(?:Users|Temp|Windows|Program Files|ProgramData)(?:\\\\\\\\|/)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LocalAbsolutePathPattern();
}
