using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Attributes;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Operators;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Runtime;

public sealed class RuntimePackageExporter
{
    private static readonly string[] SecretLikeTokens =
    [
        "apikey",
        "api_key",
        "secret",
        "token",
        "password",
        "credential"
    ];

    private static string SanitizeLogValue(object? value)
    {
        var text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\r", "\\r", StringComparison.Ordinal)
                .Replace("\n", "\\n", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> FileLikeParameterTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "file",
        "filepath",
        "folder",
        "directory",
        "model",
        "weights",
        "onnx",
        "calibration"
    };

    private readonly IOperatorFactory _operatorFactory;
    private readonly IReadOnlyDictionary<OperatorType, IOperatorExecutor> _executorsByType;
    private readonly IWorkflowArtifactAdmissionGate? _workflowArtifactAdmissionGate;
    private readonly IConfigurationService? _configurationService;
    private readonly ILogger<RuntimePackageExporter> _logger;

    public RuntimePackageExporter(
        IOperatorFactory operatorFactory,
        ILogger<RuntimePackageExporter> logger,
        IEnumerable<IOperatorExecutor>? executors = null,
        IWorkflowArtifactAdmissionGate? workflowArtifactAdmissionGate = null,
        IConfigurationService? configurationService = null)
    {
        _operatorFactory = operatorFactory;
        _executorsByType = (executors ?? Array.Empty<IOperatorExecutor>())
            .GroupBy(executor => executor.OperatorType)
            .ToDictionary(group => group.Key, group => group.Last());
        _workflowArtifactAdmissionGate = workflowArtifactAdmissionGate;
        _configurationService = configurationService;
        _logger = logger;
    }

    public async Task<RuntimePackageExportResult> ExportAsync(
        RuntimePackageExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Project);

        var project = request.Project;
        var flow = project.Flow ?? throw new RuntimePackageException("The selected project does not contain an executable flow.");
        var isAiArtifact = WorkflowArtifactAdmissionClassifier.IsAiArtifact(flow);
        if (isAiArtifact && _workflowArtifactAdmissionGate == null)
        {
            throw WorkflowArtifactAdmissionFailures.GateUnavailable("runtime.export");
        }

        if (isAiArtifact && _workflowArtifactAdmissionGate != null)
        {
            var admission = _workflowArtifactAdmissionGate.Inspect(flow, "runtime.export");
            if (!admission.AllowedToExport || admission.Flow == null)
            {
                var diagnostic = admission.Report.PrimaryDiagnostic?.Code ??
                    $"workflow_artifact_{admission.Disposition.ToString().ToLowerInvariant()}";
                throw new RuntimePackageException(
                    $"Export blocked by workflow artifact admission: {diagnostic}. {admission.Report.PublicMessage}");
            }

            flow = admission.Flow;
        }

        if (flow.Operators.Count == 0)
        {
            throw new RuntimePackageException("The selected project does not contain any operators.");
        }

        var flowEntity = flow.ToEntity();
        var disabledOperatorErrors = FindDisabledOperatorErrors(flowEntity).ToList();
        if (disabledOperatorErrors.Count > 0)
        {
            throw new RuntimePackageException(
                "Export blocked: OPERATOR_DISABLED_FOR_EXPORT: the flow contains disabled or retired operators.\n- " +
                string.Join("\n- ", disabledOperatorErrors));
        }

        var decisionIssues = FinalDecisionResolver.Validate(flowEntity);
        if (decisionIssues.Count > 0)
        {
            throw new RuntimePackageException(
                $"Export blocked: {decisionIssues[0].Code}: {decisionIssues[0].Message}");
        }

        var parameterValidationErrors = FindParameterValidationErrors(flow).ToList();
        var missingResources = FindMissingResources(flow).ToList();
        var secretFindings = FindSecretLikeFields(flow).ToList();
        if (secretFindings.Count > 0)
        {
            throw new RuntimePackageException(
                "导出被阻止：以下算子的参数包含疑似密钥、令牌或认证信息，" +
                "出于安全考虑不允许打包到 Runtime Package 中。" +
                "请将敏感信息移到环境变量或运行时配置，清空对应参数值后重试。\n" +
                "涉及参数：\n• " + string.Join("\n• ", secretFindings));
        }

        if (parameterValidationErrors.Count > 0)
        {
            throw new RuntimePackageException(
                "导出被阻止：以下算子的参数配置未通过校验，" +
                "请在 Studio 中检查对应算子配置后重新导出。\n" +
                "参数问题：\n• " + string.Join("\n• ", parameterValidationErrors));
        }

        if (missingResources.Count > 0)
        {
            throw new RuntimePackageException(
                "导出被阻止：以下算子引用的文件或目录在本机不存在，" +
                "请先确认路径是否正确、文件是否已就位，然后重新导出。\n" +
                "缺失资源：\n• " + string.Join("\n• ", missingResources));
        }

        var targetRoot = RuntimePathGuard.ResolveControlledExportRoot(request.TargetRootDirectory);
        var globalVariableValidationErrors = FindGlobalVariableValidationErrors(project.GlobalVariables, flow).ToList();
        if (globalVariableValidationErrors.Count > 0)
        {
            throw new RuntimePackageException(
                "Export blocked: project global variable validation failed.\n- " +
                string.Join("\n- ", globalVariableValidationErrors));
        }

        var packagedProjectAssets = PrepareProjectAssets(
            project,
            request.ProjectAssetStorageMetadata,
            request.RequireProjectAssetStorageMetadata);
        var packageId = $"cvpkg-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..32];

        var safeProjectName = RuntimePathGuard.SanitizeFileName(project.Name, "runtime-package");
        var packageRoot = Path.Combine(targetRoot, $"{safeProjectName}-{packageId}");
        var packageRootCreated = false;
        try
        {
            Directory.CreateDirectory(packageRoot);
            packageRootCreated = true;
            Directory.CreateDirectory(Path.Combine(packageRoot, "quality"));
            Directory.CreateDirectory(Path.Combine(packageRoot, "field"));

            var packagedFlow = CloneFlow(flow);
            var bundledAssets = await BundleFlowResourcesAsync(packagedFlow, packageRoot, cancellationToken);
            await WriteProjectAssetFilesAsync(packageRoot, packagedProjectAssets.Files, cancellationToken);
            var flowBytes = JsonSerializer.SerializeToUtf8Bytes(packagedFlow, RuntimeJson.StableSerializerOptions);
            // Flow identity is semantic and shared with Studio execution. A
            // formatting-only rewrite of flow.json must not create a second
            // identity for the same executable definition.
            var flowHash = ExecutionFlowIdentity.ComputeFlowHash(packagedFlow.ToEntity());
            var normalizedStationUiProfile = (request.StationUiProfile ?? project.StationUiProfile)?.Normalize();
            var includeStationUiProfile = normalizedStationUiProfile?.HasCustomConfiguration() == true;
            var (runtimeConfig, storageConfig) = await ResolveAppConfigSectionsAsync(request, cancellationToken);
            var profile = BuildRuntimeProfile(runtimeConfig, storageConfig);
            var packageVersion = ResolvePackageVersion(request.PackageVersion, project.PersistenceRevision);
            var manifest = new RuntimePackageManifest
            {
                PackageId = packageId,
                PackageName = string.IsNullOrWhiteSpace(project.Name) ? packageId : project.Name.Trim(),
                PackageVersion = packageVersion,
                RuntimeApiVersion = profile.RuntimeApiVersion,
                MinStationVersion = "0.1.0",
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = request.CreatedBy,
                ProjectId = project.Id,
                SourceProjectId = project.Id,
                SourceProjectRevision = project.PersistenceRevision,
                EntryFlow = "flow.json",
                FlowHash = flowHash,
                DecisionConfigurationHash = ExecutionFlowIdentity.ComputeDecisionConfigurationHash(
                    packagedFlow.ToEntity().DecisionConfiguration),
                OperatorCatalogVersion = BuildOperatorCatalogVersion(),
                ExportAllowed = true,
                PendingParameters = parameterValidationErrors,
                MissingResources = missingResources,
                FieldExtensions = new RuntimeFieldExtensions
                {
                    StationProfile = "field/station-profile.json",
                    TriggerProfile = "field/trigger-profile.json",
                    ResultMappingProfile = "field/result-mapping-profile.json",
                    ModelAssets = "field/model-assets.json",
                    RuntimeParameters = "field/runtime-parameters.json",
                    DefaultSiteProfile = "field/station-profile.default.json",
                    GlobalVariables = "field/global-variables.json",
                    ProjectAssets = packagedProjectAssets.Manifest == null ? null : "assets",
                    StationUiProfile = includeStationUiProfile ? "field/station-ui.json" : null
                },
                Assets = packagedProjectAssets.Manifest
            };
            var parameterSchema = BuildRuntimeParameterSchema(packageId, flowHash, packagedFlow);
            var deviceRequirements = RuntimeDevicePreflightEvaluator.ExtractRequirements(packagedFlow, packageId, flowHash);
            RuntimeProjectVariableConflictValidator.ThrowIfAnySiteProfileConflicts(
                project.GlobalVariables,
                parameterSchema,
                packagedFlow);
            var defaultSiteProfile = new RuntimeSiteProfile
            {
                ProfileId = "package-default",
                PackageId = packageId,
                ProjectId = project.Id,
                PackageVersion = packageVersion,
                FlowHash = flowHash,
                Revision = 0,
                UpdatedAtUtc = manifest.CreatedAt,
                UpdatedBy = string.IsNullOrWhiteSpace(manifest.CreatedBy) ? "ClearVision Studio" : manifest.CreatedBy,
                Overrides = []
            };

            var validationReport = new RuntimeValidationReport
            {
                GeneratedAtUtc = DateTimeOffset.UtcNow,
                IsValid = true,
                FlowHash = flowHash,
                Notes =
                [
                    $"ProjectId={project.Id:D}",
                    $"OperatorCount={flow.Operators.Count}",
                    $"ConnectionCount={flow.Connections.Count}",
                    $"CalibrationAssetCount={packagedProjectAssets.Manifest?.CalibrationAssets.Count ?? 0}",
                    $"SpatialAssetCount={packagedProjectAssets.Manifest?.SpatialAssets.Count ?? 0}"
                ]
            };
            if (includeStationUiProfile && normalizedStationUiProfile != null)
            {
                validationReport.Notes.Add($"StationUiPreset={normalizedStationUiProfile.Preset}");
            }

            var packageBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, RuntimeJson.SerializerOptions);
            var profileBytes = JsonSerializer.SerializeToUtf8Bytes(profile, RuntimeJson.SerializerOptions);
            var validationBytes = JsonSerializer.SerializeToUtf8Bytes(validationReport, RuntimeJson.SerializerOptions);

            await File.WriteAllBytesAsync(Path.Combine(packageRoot, "package.json"), packageBytes, cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(packageRoot, "flow.json"), flowBytes, cancellationToken);
            await File.WriteAllBytesAsync(Path.Combine(packageRoot, "runtime-profile.json"), profileBytes, cancellationToken);
            await File.WriteAllBytesAsync(
                Path.Combine(packageRoot, "quality", "validation-report.json"),
                validationBytes,
                cancellationToken);

            await WriteFieldSchemaDraftsAsync(
                packageRoot,
                bundledAssets,
                deviceRequirements,
                parameterSchema,
                defaultSiteProfile,
                project.GlobalVariables,
                includeStationUiProfile ? normalizedStationUiProfile : null,
                cancellationToken);

            var readmePath = Path.Combine(packageRoot, "README.runtime.md");
            await File.WriteAllTextAsync(readmePath, BuildReadme(manifest, validationReport), cancellationToken);

            _logger.LogInformation(
                "Exported runtime package {PackageId} for project {ProjectId} to {PackageRoot}",
                SanitizeLogValue(manifest.PackageId),
                SanitizeLogValue(project.Id),
                SanitizeLogValue(packageRoot));

            return new RuntimePackageExportResult
            {
                PackageRootPath = packageRoot,
                Manifest = manifest,
                ValidationReport = validationReport,
                ReadmePath = readmePath
            };
        }
        catch
        {
            if (packageRootCreated)
            {
                TryDeleteDirectory(packageRoot);
            }

            throw;
        }
    }

    private async Task<(RuntimeConfig? Runtime, StorageConfig? Storage)> ResolveAppConfigSectionsAsync(
        RuntimePackageExportRequest request,
        CancellationToken cancellationToken)
    {
        var runtimeConfig = request.RuntimeConfig;
        var storageConfig = request.StorageConfig;
        if ((runtimeConfig != null && storageConfig != null) || _configurationService == null)
        {
            return (runtimeConfig, storageConfig);
        }

        try
        {
            var readResult = await _configurationService.ReadAsync(cancellationToken);
            if (readResult.Config != null)
            {
                runtimeConfig ??= readResult.Config.Runtime;
                storageConfig ??= readResult.Config.Storage;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to read AppConfig runtime/storage settings during package export; using profile defaults.");
        }

        return (runtimeConfig, storageConfig);
    }

    private static RuntimeProfile BuildRuntimeProfile(RuntimeConfig? runtimeConfig, StorageConfig? storageConfig)
    {
        var profile = new RuntimeProfile();
        if (runtimeConfig != null)
        {
            profile.HasProtectionSettingsSnapshot = true;
            profile.ApplyProtectionRules = runtimeConfig.ApplyProtectionRules;
            profile.StopOnConsecutiveNg = Math.Max(0, runtimeConfig.StopOnConsecutiveNg);
            profile.MissingMaterialTimeoutSeconds = Math.Max(0, runtimeConfig.MissingMaterialTimeoutSeconds);
            profile.ConsecutiveFailureStopThreshold = Math.Max(0, runtimeConfig.ConsecutiveFailureStopThreshold);
            profile.ProtectionStopPlcProfileId = string.IsNullOrWhiteSpace(runtimeConfig.ProtectionStopPlcProfileId)
                ? null
                : runtimeConfig.ProtectionStopPlcProfileId.Trim();
            profile.ProtectionStopPlcAddress = string.IsNullOrWhiteSpace(runtimeConfig.ProtectionStopPlcAddress)
                ? null
                : runtimeConfig.ProtectionStopPlcAddress.Trim();
            profile.ProtectionStopPlcValue = string.IsNullOrWhiteSpace(runtimeConfig.ProtectionStopPlcValue)
                ? null
                : runtimeConfig.ProtectionStopPlcValue.Trim();
        }

        if (storageConfig != null)
        {
            profile.RetentionDays = Math.Max(1, storageConfig.RetentionDays);
            profile.MinFreeSpaceGb = Math.Max(1, storageConfig.MinFreeSpaceGb);
            switch (storageConfig.SavePolicy?.Trim().ToUpperInvariant())
            {
                case "ALL":
                    profile.SaveOkImages = true;
                    profile.SaveNgImages = true;
                    profile.SaveErrorImages = true;
                    break;
                case "NONE":
                    profile.SaveOkImages = false;
                    profile.SaveNgImages = false;
                    profile.SaveErrorImages = false;
                    break;
                case "NGONLY":
                    profile.SaveOkImages = false;
                    profile.SaveNgImages = true;
                    profile.SaveErrorImages = true;
                    break;
            }
        }

        return profile;
    }

    private static string ResolvePackageVersion(string? requestedVersion, long projectRevision)
    {
        if (!string.IsNullOrWhiteSpace(requestedVersion))
        {
            return requestedVersion.Trim();
        }

        return $"1.0.{Math.Max(0, projectRevision)}";
    }

    private static IEnumerable<string> FindDisabledOperatorErrors(OperatorFlow flow)
    {
        foreach (var op in NestedExecutionFlowCatalog.EnumerateFlows(flow).SelectMany(item => item.Operators))
        {
            if (OperatorExposureCatalog.IsDisabled(op.Type))
            {
                var entry = OperatorExposureCatalog.GetEntry(op.Type);
                yield return $"{op.Name} ({op.Type}): {entry.Reason}";
            }
            else if (ExecutionResourceBindingManifest.UsesModbusRtuAuthority(op))
            {
                yield return $"{op.Name} ({op.Type}): MODBUS_RTU_UNSUPPORTED: Modbus RTU is a retired compatibility mode and cannot be exported.";
            }
        }
    }

    private string BuildOperatorCatalogVersion()
    {
        var names = _operatorFactory
            .GetSupportedOperatorTypes()
            .OrderBy(item => item.ToString(), StringComparer.Ordinal)
            .Select(item => item.ToString());
        var payload = string.Join("|", names);
        var hash = RuntimePathGuard.ComputeSha256(Encoding.UTF8.GetBytes(payload));
        return $"{payload.Count(ch => ch == '|') + 1}+{hash[7..19]}";
    }

    private static RuntimePackagedProjectAssets PrepareProjectAssets(
        ProjectDto project,
        ProjectAssetStorageMetadata? storageMetadata,
        bool requireStorageMetadata)
    {
        var assets = ProjectAssetJson.Normalize(ProjectAssetJson.Clone(project.Assets ?? new ProjectAssetsDto()));
        if (!ProjectAssetJson.HasAssets(assets))
        {
            return RuntimePackagedProjectAssets.Empty;
        }

        ValidateProjectAssetStorageMetadata(project, assets, storageMetadata, requireStorageMetadata);

        var manifest = new RuntimePackageAssets
        {
            SchemaVersion = assets.SchemaVersion <= 0 ? 1 : assets.SchemaVersion
        };
        var files = new List<RuntimeProjectAssetFile>();
        var usedRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var asset in assets.CalibrationAssets.OrderBy(asset => asset.AssetId, StringComparer.Ordinal))
        {
            ValidateCalibrationAuthorityAsset(project, asset);
            var relativePath = BuildProjectAssetRelativePath("calibration", asset.AssetId, usedRelativePaths);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(asset, ProjectAssetJson.Options);
            var fileHash = RuntimePathGuard.ComputeSha256(bytes);
            manifest.CalibrationAssets.Add(ToRuntimeAsset(asset, relativePath, fileHash));
            files.Add(new RuntimeProjectAssetFile(relativePath, bytes, fileHash));
        }

        foreach (var asset in assets.SpatialAssets.OrderBy(asset => asset.AssetId, StringComparer.Ordinal))
        {
            ValidateSpatialAuthorityAsset(project, asset);
            var relativePath = BuildProjectAssetRelativePath("spatial", asset.AssetId, usedRelativePaths);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(asset, ProjectAssetJson.Options);
            var fileHash = RuntimePathGuard.ComputeSha256(bytes);
            manifest.SpatialAssets.Add(ToRuntimeAsset(asset, relativePath, fileHash));
            files.Add(new RuntimeProjectAssetFile(relativePath, bytes, fileHash));
        }

        return new RuntimePackagedProjectAssets(manifest, files);
    }

    private static void ValidateProjectAssetStorageMetadata(
        ProjectDto project,
        ProjectAssetsDto assets,
        ProjectAssetStorageMetadata? storageMetadata,
        bool requireStorageMetadata)
    {
        if (requireStorageMetadata && storageMetadata == null)
        {
            throw new RuntimePackageException("RPA001: project asset storage metadata is required for runtime package export.");
        }

        if (storageMetadata == null)
        {
            return;
        }

        if (storageMetadata.ProjectId != project.Id)
        {
            throw new RuntimePackageException("RPA002: project asset storage metadata belongs to a different project.");
        }

        if (storageMetadata.PersistenceRevision != project.PersistenceRevision)
        {
            throw new RuntimePackageException(
                $"RPA003: project asset storage revision {storageMetadata.PersistenceRevision} does not match project revision {project.PersistenceRevision}.");
        }

        var assetsHash = ProjectAssetJson.ComputeAssetsHash(assets);
        if (!string.Equals(storageMetadata.AssetsHash, assetsHash, StringComparison.Ordinal))
        {
            throw new RuntimePackageException("RPA004: project asset storage hash does not match the Project DTO assets.");
        }
    }

    private static void ValidateCalibrationAuthorityAsset(ProjectDto project, ProjectCalibrationAssetDto asset)
    {
        ValidateCommonAuthorityAsset(
            project,
            asset.AssetId,
            asset.Kind,
            asset.ProjectRevision,
            asset.Status,
            asset.ContentHash,
            asset.Payload);

        if (!string.Equals(asset.Kind, "CalibrationBundleV2", StringComparison.Ordinal))
        {
            throw new RuntimePackageException($"RPA005: calibration asset '{asset.AssetId}' must be CalibrationBundleV2.");
        }

        if (!TryReadPayloadInt32(asset.Payload, "schemaVersion", out var schemaVersion) ||
            schemaVersion != 2)
        {
            throw new RuntimePackageException(
                $"RPA014: calibration asset '{asset.AssetId}' payload schemaVersion must be 2.");
        }
    }

    private static void ValidateSpatialAuthorityAsset(ProjectDto project, ProjectSpatialAssetDto asset)
    {
        ValidateCommonAuthorityAsset(
            project,
            asset.AssetId,
            asset.Kind,
            asset.ProjectRevision,
            asset.Status,
            asset.ContentHash,
            asset.Payload);
    }

    private static void ValidateCommonAuthorityAsset(
        ProjectDto project,
        string assetId,
        string kind,
        long projectRevision,
        string status,
        string contentHash,
        JsonElement payload)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            throw new RuntimePackageException("RPA006: project asset id is required.");
        }

        if (string.IsNullOrWhiteSpace(kind))
        {
            throw new RuntimePackageException($"RPA007: project asset '{assetId}' kind is required.");
        }

        if (!string.Equals(status, "authority", StringComparison.OrdinalIgnoreCase))
        {
            throw new RuntimePackageException($"RPA008: project asset '{assetId}' is not an authority asset.");
        }

        if (projectRevision != project.PersistenceRevision)
        {
            throw new RuntimePackageException(
                $"RPA009: project asset '{assetId}' revision {projectRevision} does not match project revision {project.PersistenceRevision}.");
        }

        string payloadHash;
        try
        {
            payloadHash = ProjectAssetJson.ComputePayloadHash(payload);
        }
        catch (InvalidOperationException ex)
        {
            throw new RuntimePackageException($"RPA013: project asset '{assetId}' payload is invalid: {ex.Message}", ex);
        }

        if (!string.Equals(contentHash, payloadHash, StringComparison.Ordinal))
        {
            throw new RuntimePackageException($"RPA010: project asset '{assetId}' content hash does not match its payload.");
        }

        if (!IsSha256Hash(contentHash))
        {
            throw new RuntimePackageException($"RPA011: project asset '{assetId}' content hash is not a sha256 hash.");
        }
    }

    private static RuntimePackageProjectAsset ToRuntimeAsset(
        ProjectCalibrationAssetDto asset,
        string relativePath,
        string fileHash) =>
        new()
        {
            AssetId = asset.AssetId,
            Kind = asset.Kind,
            Version = asset.Version,
            ProjectRevision = asset.ProjectRevision,
            ContentHash = asset.ContentHash,
            FileHash = fileHash,
            RelativePath = relativePath,
            Required = false,
            Status = asset.Status
        };

    private static RuntimePackageProjectAsset ToRuntimeAsset(
        ProjectSpatialAssetDto asset,
        string relativePath,
        string fileHash) =>
        new()
        {
            AssetId = asset.AssetId,
            Kind = asset.Kind,
            Version = asset.Version,
            ProjectRevision = asset.ProjectRevision,
            ContentHash = asset.ContentHash,
            FileHash = fileHash,
            RelativePath = relativePath,
            Required = false,
            Status = asset.Status
        };

    private static string BuildProjectAssetRelativePath(
        string category,
        string assetId,
        HashSet<string> usedRelativePaths)
    {
        var sanitizedAssetId = RuntimePathGuard.SanitizeFileName(assetId, $"{category}-asset")
            .Replace("..", "-", StringComparison.Ordinal)
            .Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(sanitizedAssetId))
        {
            sanitizedAssetId = $"{category}-asset";
        }

        if (sanitizedAssetId.Length > 80)
        {
            sanitizedAssetId = sanitizedAssetId[..80];
        }

        var idHash = RuntimePathGuard.ComputeSha256(Encoding.UTF8.GetBytes(assetId));
        var suffix = idHash[7..19];
        var fileName = $"{sanitizedAssetId}-{suffix}.json";
        var relativePath = ToPackageRelativePath(Path.Combine("assets", category, fileName));
        var collision = 1;
        while (!usedRelativePaths.Add(relativePath))
        {
            relativePath = ToPackageRelativePath(Path.Combine("assets", category, $"{sanitizedAssetId}-{suffix}-{collision}.json"));
            collision += 1;
        }

        RuntimePathGuard.ValidateStrictRelativeAssetPath(relativePath);
        return relativePath;
    }

    private RuntimeParameterSchema BuildRuntimeParameterSchema(
        string packageId,
        string flowHash,
        OperatorFlowDto flow)
    {
        var schema = new RuntimeParameterSchema
        {
            PackageId = packageId,
            FlowHash = flowHash,
            Parameters = []
        };

        var order = 10;
        foreach (var op in flow.Operators)
        {
            if (!op.IsEnabled)
            {
                continue;
            }

            var inactiveParameters = ResolveInactiveRuntimeParameters(op);

            foreach (var parameter in op.Parameters)
            {
                var parameterId = BuildParameterId(op.Id, parameter.Name);
                if (schema.Parameters.Any(existing => existing.Id.Equals(parameterId, StringComparison.Ordinal)))
                {
                    continue;
                }

                if (!TryBuildRuntimeParameterDefinition(
                        op,
                        parameter,
                        inactiveParameters,
                        order,
                        out var definition))
                {
                    continue;
                }

                schema.Parameters.Add(definition);
                order += 10;
            }
        }

        return schema;
    }

    private static bool TryBuildRuntimeParameterDefinition(
        OperatorDto op,
        ParameterDto parameter,
        IReadOnlySet<string> inactiveParameters,
        int order,
        out RuntimeParameterDefinition definition)
    {
        definition = null!;
        if (!ShouldExposeRuntimeParameter(op, parameter, inactiveParameters))
        {
            return false;
        }

        var defaultValue = TryReadDouble(parameter.Value, out var current)
            ? current
            : (TryReadDouble(parameter.DefaultValue, out var fallback) ? fallback : 0.0d);

        if (!TryInferRuntimeParameterBounds(parameter, defaultValue, out var min, out var max))
        {
            return false;
        }

        var displayName = !string.IsNullOrWhiteSpace(parameter.DisplayName)
            ? parameter.DisplayName.Trim()
            : $"{ResolveOperatorName(op)}.{parameter.Name}";

        definition = new RuntimeParameterDefinition
        {
            Id = BuildParameterId(op.Id, parameter.Name),
            OperatorId = op.Id,
            OperatorName = op.Name,
            OperatorType = op.Type.ToString(),
            ParameterName = parameter.Name,
            DisplayName = displayName,
            Description = parameter.Description,
            GroupName = ResolveOperatorName(op),
            ValueType = RuntimeParameterValueType.Number,
            UiKind = RuntimeParameterUiKind.NumericInput,
            DefaultValue = JsonSerializer.SerializeToElement(defaultValue, RuntimeJson.SerializerOptions),
            Min = min,
            Max = max,
            Step = InferRuntimeParameterStep(parameter, min, max),
            RequiresInteger = IsIntegerParameterType(parameter.DataType),
            SiteTunable = true,
            RequiresEngineerMode = true,
            ApplyMode = RuntimeParameterApplyMode.NextRun,
            Order = order
        };
        return true;
    }

    private static bool ShouldExposeRuntimeParameter(
        OperatorDto op,
        ParameterDto parameter,
        IReadOnlySet<string> inactiveParameters)
    {
        if (!op.IsEnabled ||
            inactiveParameters.Contains(parameter.Name) ||
            string.IsNullOrWhiteSpace(parameter.Name) ||
            LooksLikeFileParameter(parameter) ||
            LooksLikeSecretParameter(parameter) ||
            !IsNumericParameterType(parameter.DataType))
        {
            return false;
        }

        if (!TryReadDouble(parameter.Value, out _) &&
            !TryReadDouble(parameter.DefaultValue, out _))
        {
            return false;
        }

        if (TryReadDouble(parameter.MinValue, out _) ||
            TryReadDouble(parameter.MaxValue, out _))
        {
            return true;
        }

        return LooksLikeCoordinateParameter(parameter.Name) ||
               LooksLikeNormalizedParameter(parameter.Name) ||
               LooksLikeByteThresholdParameter(parameter.Name);
    }

    private IReadOnlySet<string> ResolveInactiveRuntimeParameters(OperatorDto op)
    {
        var metadata = _operatorFactory.GetMetadata(op.Type);
        if (metadata == null || metadata.ParameterConstraints.Count == 0)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var values = op.Parameters
            .GroupBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Value,
                StringComparer.OrdinalIgnoreCase);

        var explicitNames = values.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return OperatorParameterConstraintEvaluator.ResolveStates(metadata, values, explicitNames)
            .Where(state => state.EffectiveDisabled || state.EffectiveIgnored)
            .Select(state => state.Constraint.Parameter)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool TryInferRuntimeParameterBounds(
        ParameterDto parameter,
        double defaultValue,
        out double min,
        out double max)
    {
        var hasMin = TryReadDouble(parameter.MinValue, out min);
        var hasMax = TryReadDouble(parameter.MaxValue, out max);

        if (!hasMin && !hasMax)
        {
            if (LooksLikeNormalizedParameter(parameter.Name) && defaultValue is >= 0.0d and <= 1.0d)
            {
                min = 0.0d;
                max = 1.0d;
            }
            else if (LooksLikeByteThresholdParameter(parameter.Name))
            {
                min = 0.0d;
                max = 255.0d;
            }
            else if (LooksLikeCoordinateParameter(parameter.Name))
            {
                min = 0.0d;
                max = 10_000.0d;
            }
            else
            {
                return false;
            }
        }
        else if (!hasMin)
        {
            min = Math.Min(0.0d, defaultValue);
        }
        else if (!hasMax)
        {
            if (LooksLikeNormalizedParameter(parameter.Name) && defaultValue is >= 0.0d and <= 1.0d)
            {
                max = 1.0d;
            }
            else
            {
                var spanSeed = Math.Max(1.0d, Math.Max(Math.Abs(defaultValue), Math.Abs(defaultValue - min)));
                max = min + spanSeed * 10.0d;
            }
        }

        if (double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max))
        {
            return false;
        }

        if (max < min)
        {
            (min, max) = (max, min);
        }

        if (Math.Abs(max - min) < double.Epsilon)
        {
            max = min + 1.0d;
        }

        if (defaultValue < min)
        {
            min = defaultValue;
        }

        if (defaultValue > max)
        {
            max = defaultValue;
        }

        return true;
    }

    private static double InferRuntimeParameterStep(ParameterDto parameter, double min, double max)
    {
        if (IsIntegerParameterType(parameter.DataType))
        {
            return 1.0d;
        }

        var range = Math.Abs(max - min);
        if (range <= 1.0d || LooksLikeNormalizedParameter(parameter.Name))
        {
            return 0.01d;
        }

        if (range <= 10.0d)
        {
            return 0.1d;
        }

        return 1.0d;
    }

    private static string ResolveOperatorName(OperatorDto op)
    {
        return string.IsNullOrWhiteSpace(op.Name) ? op.Type.ToString() : op.Name.Trim();
    }

    private static OperatorFlowDto CloneFlow(OperatorFlowDto flow)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(flow, RuntimeJson.SerializerOptions);
        return JsonSerializer.Deserialize<OperatorFlowDto>(bytes, RuntimeJson.SerializerOptions)
            ?? throw new RuntimePackageException("Unable to clone flow for runtime packaging.");
    }

    private const int MaxSubGraphDepth = 16;

    private async Task<IReadOnlyList<RuntimeBundledAsset>> BundleFlowResourcesAsync(
        OperatorFlowDto flow,
        string packageRoot,
        CancellationToken cancellationToken)
    {
        var assets = new List<RuntimeBundledAsset>();
        var bundledBySource = new Dictionary<string, RuntimeBundledAsset>(StringComparer.OrdinalIgnoreCase);
        var (requiredModelIdsByCatalog, fullCatalogPaths) = CollectReferencedCatalogModelIds(flow);

        await BundleFlowOperatorsAsync(
            flow,
            packageRoot,
            requiredModelIdsByCatalog,
            fullCatalogPaths,
            bundledBySource,
            assets,
            depth: 0,
            cancellationToken);

        return assets;
    }

    private async Task BundleFlowOperatorsAsync(
        OperatorFlowDto flow,
        string packageRoot,
        Dictionary<string, HashSet<string>> requiredModelIdsByCatalog,
        HashSet<string> fullCatalogPaths,
        Dictionary<string, RuntimeBundledAsset> bundledBySource,
        List<RuntimeBundledAsset> assets,
        int depth,
        CancellationToken cancellationToken)
    {
        if (depth > MaxSubGraphDepth)
        {
            return;
        }

        foreach (var op in flow.Operators)
        {
            var inactiveParameters = ResolveInactiveRuntimeParameters(op);
            var originalDeepLearningModelPath = op.Type == OperatorType.DeepLearning
                ? NormalizeScalar(FindParameter(op, "ModelPath")?.Value)
                : null;
            var originalAnomalyFeatureBankPath = op.Type == OperatorType.AnomalyDetection
                ? NormalizeScalar(FindParameter(op, "FeatureBankPath")?.Value)
                : null;

            foreach (var parameter in op.Parameters)
            {
                if (op.Type == OperatorType.ForEach &&
                    parameter.Name.Equals("SubGraph", StringComparison.OrdinalIgnoreCase))
                {
                    var originalSubGraphJson = NormalizeScalar(parameter.Value);
                    var (subGraphChanged, updatedSubGraphJson) = await BundleSubGraphResourcesAsync(
                        originalSubGraphJson,
                        packageRoot,
                        requiredModelIdsByCatalog,
                        fullCatalogPaths,
                        bundledBySource,
                        assets,
                        depth + 1,
                        cancellationToken);
                    if (subGraphChanged && updatedSubGraphJson != null)
                    {
                        parameter.Value = updatedSubGraphJson;
                        var defaultSubGraphJson = NormalizeScalar(parameter.DefaultValue);
                        if (!string.IsNullOrWhiteSpace(defaultSubGraphJson) &&
                            string.Equals(defaultSubGraphJson, originalSubGraphJson, StringComparison.Ordinal))
                        {
                            parameter.DefaultValue = updatedSubGraphJson;
                        }
                    }

                    continue;
                }

                if (inactiveParameters.Contains(parameter.Name) ||
                    IsOutputFileParameter(op, parameter) ||
                    !LooksLikeFileParameter(parameter))
                {
                    continue;
                }

                var sourcePath = NormalizeScalar(parameter.Value);
                if (string.IsNullOrWhiteSpace(sourcePath))
                {
                    continue;
                }

                RuntimeBundledAsset asset;
                if (parameter.Name.Equals("ModelCatalogPath", StringComparison.OrdinalIgnoreCase))
                {
                    var resolvedCatalogPath = Path.GetFullPath(sourcePath);
                    IReadOnlySet<string>? requiredModelIds = null;
                    if (!fullCatalogPaths.Contains(resolvedCatalogPath) &&
                        requiredModelIdsByCatalog.TryGetValue(resolvedCatalogPath, out var scopedIds) &&
                        scopedIds.Count > 0)
                    {
                        requiredModelIds = scopedIds;
                    }

                    asset = await BundleModelCatalogAsync(
                        packageRoot,
                        op,
                        parameter.Name,
                        sourcePath,
                        requiredModelIds,
                        bundledBySource,
                        assets,
                        cancellationToken);
                }
                else
                {
                    asset = await BundleResourceAsync(
                        packageRoot,
                        op,
                        parameter.Name,
                        sourcePath,
                        bundledBySource,
                        assets,
                        cancellationToken);
                }

                parameter.Value = asset.RelativePath;
                var defaultText = NormalizeScalar(parameter.DefaultValue);
                if (!string.IsNullOrWhiteSpace(defaultText) &&
                    string.Equals(defaultText, sourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    parameter.DefaultValue = asset.RelativePath;
                }
            }

            await BundleDeepLearningAutoLabelsAsync(
                packageRoot,
                op,
                originalDeepLearningModelPath,
                bundledBySource,
                assets,
                cancellationToken);

            await BundleAnomalyCompanionResourcesAsync(
                packageRoot,
                op,
                originalAnomalyFeatureBankPath,
                bundledBySource,
                assets,
                cancellationToken);
        }
    }

    private static async Task WriteProjectAssetFilesAsync(
        string packageRoot,
        IReadOnlyList<RuntimeProjectAssetFile> files,
        CancellationToken cancellationToken)
    {
        foreach (var file in files)
        {
            var targetPath = RuntimePathGuard.ResolveAssetPath(packageRoot, file.RelativePath);
            var targetDirectory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            await File.WriteAllBytesAsync(targetPath, file.Bytes, cancellationToken);
            var writtenHash = await ComputeFileSha256Async(targetPath, cancellationToken);
            if (!string.Equals(writtenHash, file.FileHash, StringComparison.Ordinal))
            {
                throw new RuntimePackageException($"RPA012: packaged project asset checksum changed while writing '{file.RelativePath}'.");
            }
        }
    }

    private async Task BundleDeepLearningAutoLabelsAsync(
        string packageRoot,
        OperatorDto op,
        string? originalModelPath,
        Dictionary<string, RuntimeBundledAsset> bundledBySource,
        List<RuntimeBundledAsset> assets,
        CancellationToken cancellationToken)
    {
        if (op.Type != OperatorType.DeepLearning)
        {
            return;
        }

        if (!IsOutputAvailableForCurrentMode(op, "DetectionList"))
        {
            return;
        }

        var labelsParameter = FindParameter(op, "LabelsPath");
        if (!string.IsNullOrWhiteSpace(NormalizeScalar(labelsParameter?.Value)))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(originalModelPath))
        {
            return;
        }

        var resolvedModelPath = Path.GetFullPath(originalModelPath);
        var originalModelDirectory = Path.GetDirectoryName(resolvedModelPath);
        if (string.IsNullOrWhiteSpace(originalModelDirectory))
        {
            return;
        }

        var siblingLabelsPath = Path.Combine(originalModelDirectory, "labels.txt");
        if (!File.Exists(siblingLabelsPath))
        {
            return;
        }

        var modelAsset = bundledBySource.TryGetValue(resolvedModelPath, out var bundledModel)
            ? bundledModel
            : null;
        if (modelAsset == null)
        {
            return;
        }

        var modelRelativeDirectory = Path.GetDirectoryName(modelAsset.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(modelRelativeDirectory))
        {
            return;
        }

        var labelsRelativePath = ToPackageRelativePath(Path.Combine(modelRelativeDirectory, "labels.txt"));
        var labelsAsset = await BundleResourceAsync(
            packageRoot,
            op,
            "LabelsPath",
            siblingLabelsPath,
            bundledBySource,
            assets,
            cancellationToken,
            labelsRelativePath);

        if (labelsParameter != null)
        {
            labelsParameter.Value = labelsAsset.RelativePath;
        }
    }

    private async Task BundleAnomalyCompanionResourcesAsync(
        string packageRoot,
        OperatorDto op,
        string? originalFeatureBankPath,
        Dictionary<string, RuntimeBundledAsset> bundledBySource,
        List<RuntimeBundledAsset> assets,
        CancellationToken cancellationToken)
    {
        if (op.Type != OperatorType.AnomalyDetection || string.IsNullOrWhiteSpace(originalFeatureBankPath))
        {
            return;
        }

        var resolvedBankPath = Path.GetFullPath(originalFeatureBankPath);
        if (!File.Exists(resolvedBankPath))
        {
            return;
        }

        string? bankExtractorId;
        string? bankEmbeddingModelPath;
        string? bankEmbeddingManifestPath;
        try
        {
            await using var stream = File.OpenRead(resolvedBankPath);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = doc.RootElement;
            bankExtractorId = root.TryGetProperty("feature_extractor_id", out var extEl) ? extEl.GetString() : null;
            bankEmbeddingModelPath = root.TryGetProperty("embedding_model_path", out var modelEl) ? modelEl.GetString() : null;
            bankEmbeddingManifestPath = root.TryGetProperty("embedding_manifest_path", out var manEl) ? manEl.GetString() : null;
        }
        catch
        {
            return;
        }

        var requiresOnnx = string.Equals(bankExtractorId?.Trim(), "onnx_embedding", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(bankExtractorId?.Trim(), "onnx_feature_map", StringComparison.OrdinalIgnoreCase);
        if (!requiresOnnx)
        {
            return;
        }

        var embeddingParam = FindParameter(op, "EmbeddingModelPath");
        var manifestParam = FindParameter(op, "EmbeddingManifestPath");
        var extractorParam = FindParameter(op, "FeatureExtractorId");

        if (extractorParam != null && !string.IsNullOrWhiteSpace(bankExtractorId))
        {
            extractorParam.Value = bankExtractorId.Trim();
        }

        var currentEmbeddingVal = NormalizeScalar(embeddingParam?.Value);
        if (string.IsNullOrWhiteSpace(currentEmbeddingVal) &&
            !string.IsNullOrWhiteSpace(bankEmbeddingModelPath) &&
            File.Exists(Path.GetFullPath(bankEmbeddingModelPath)))
        {
            var bundled = await BundleResourceAsync(
                packageRoot,
                op,
                "EmbeddingModelPath",
                bankEmbeddingModelPath,
                bundledBySource,
                assets,
                cancellationToken);
            if (embeddingParam != null)
            {
                embeddingParam.Value = bundled.RelativePath;
            }
        }

        var currentManifestVal = NormalizeScalar(manifestParam?.Value);
        if (string.IsNullOrWhiteSpace(currentManifestVal) &&
            !string.IsNullOrWhiteSpace(bankEmbeddingManifestPath) &&
            File.Exists(Path.GetFullPath(bankEmbeddingManifestPath)))
        {
            var bundled = await BundleResourceAsync(
                packageRoot,
                op,
                "EmbeddingManifestPath",
                bankEmbeddingManifestPath,
                bundledBySource,
                assets,
                cancellationToken);
            if (manifestParam != null)
            {
                manifestParam.Value = bundled.RelativePath;
            }
        }
    }

    private bool IsOutputAvailableForCurrentMode(OperatorDto op, string outputName)
    {
        var metadata = _operatorFactory.GetMetadata(op.Type);
        if (metadata == null)
        {
            return false;
        }

        var values = op.Parameters
            .GroupBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.First().Value,
                StringComparer.OrdinalIgnoreCase);
        var explicitNames = values.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return OperatorOutputAvailabilityEvaluator.ResolveStates(metadata, values, explicitNames)
            .FirstOrDefault(state => state.Output.Equals(outputName, StringComparison.OrdinalIgnoreCase))?
            .IsAvailable == true;
    }

    private (Dictionary<string, HashSet<string>> RequiredModelIdsByCatalog, HashSet<string> FullCatalogPaths) CollectReferencedCatalogModelIds(
        OperatorFlowDto flow)
    {
        var requiredModelIdsByCatalog = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var fullCatalogPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var op in EnumerateOperatorsRecursive(flow))
        {
            var inactiveParameters = ResolveInactiveRuntimeParameters(op);
            var catalogParameter = op.Parameters.FirstOrDefault(parameter =>
                !inactiveParameters.Contains(parameter.Name) &&
                parameter.Name.Equals("ModelCatalogPath", StringComparison.OrdinalIgnoreCase));
            var catalogPath = NormalizeScalar(catalogParameter?.Value);
            if (string.IsNullOrWhiteSpace(catalogPath))
            {
                continue;
            }

            var resolvedCatalogPath = Path.GetFullPath(catalogPath);
            var referencedIds = new List<string>();
            foreach (var parameter in op.Parameters)
            {
                if (inactiveParameters.Contains(parameter.Name) ||
                    !parameter.Name.EndsWith("ModelId", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var modelId = NormalizeScalar(parameter.Value);
                if (!string.IsNullOrWhiteSpace(modelId))
                {
                    referencedIds.Add(modelId);
                }
            }

            if (referencedIds.Count == 0)
            {
                fullCatalogPaths.Add(resolvedCatalogPath);
                continue;
            }

            if (!requiredModelIdsByCatalog.TryGetValue(resolvedCatalogPath, out var idSet))
            {
                idSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                requiredModelIdsByCatalog[resolvedCatalogPath] = idSet;
            }

            foreach (var id in referencedIds)
            {
                idSet.Add(id);
            }
        }

        return (requiredModelIdsByCatalog, fullCatalogPaths);
    }

    private static async Task<RuntimeBundledAsset> BundleModelCatalogAsync(
        string packageRoot,
        OperatorDto op,
        string parameterName,
        string sourcePath,
        IReadOnlySet<string>? requiredModelIds,
        Dictionary<string, RuntimeBundledAsset> bundledBySource,
        List<RuntimeBundledAsset> assets,
        CancellationToken cancellationToken)
    {
        var resolvedCatalogPath = Path.GetFullPath(sourcePath);
        if (bundledBySource.TryGetValue(resolvedCatalogPath, out var existing))
        {
            return existing;
        }

        var catalogJson = await File.ReadAllTextAsync(resolvedCatalogPath, cancellationToken);
        var rootNode = JsonNode.Parse(
            catalogJson,
            documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

        var catalogRelativePath = BuildAssetRelativePath(op, parameterName, resolvedCatalogPath, isDirectory: false);
        var catalogTargetPath = RuntimePathGuard.ResolveChildPath(packageRoot, catalogRelativePath);
        var catalogTargetDirectory = Path.GetDirectoryName(catalogTargetPath)
            ?? throw new RuntimePackageException($"Unable to resolve target directory for model catalog '{catalogRelativePath}'.");
        var catalogRelativeDirectory = Path.GetDirectoryName(catalogRelativePath.Replace('/', Path.DirectorySeparatorChar))
            ?? string.Empty;

        var catalogSourceDirectory = Path.GetDirectoryName(resolvedCatalogPath) ?? Directory.GetCurrentDirectory();
        var repoRoot = Directory.GetParent(catalogSourceDirectory)?.FullName ?? catalogSourceDirectory;

        if (rootNode is JsonObject rootObj && rootObj["models"] is JsonArray modelsArray)
        {
            var usedModelFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keptEntries = new List<JsonObject>();
            var matchedModelIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entryNode in modelsArray)
            {
                if (entryNode is not JsonObject entryObj)
                {
                    continue;
                }

                string? entryId = null;
                if (entryObj["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var parsedId))
                {
                    entryId = parsedId?.Trim();
                }

                if (requiredModelIds != null)
                {
                    if (string.IsNullOrWhiteSpace(entryId) || !requiredModelIds.Contains(entryId))
                    {
                        continue;
                    }

                    matchedModelIds.Add(entryId);
                }

                keptEntries.Add(entryObj);

                if (entryObj["path"] is not JsonValue pathValue ||
                    !pathValue.TryGetValue<string>(out var rawPath) ||
                    string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                rawPath = rawPath.Trim();
                if (Path.IsPathRooted(rawPath))
                {
                    throw new RuntimePackageException(
                        $"导出被阻止：算子 {op.Name} 的模型目录 '{Path.GetFileName(resolvedCatalogPath)}' 包含无法归集的绝对路径 '{rawPath}'。请改为相对路径后重新导出。");
                }

                var normalizedRelative = rawPath
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                var candidateInCatalogDir = Path.GetFullPath(Path.Combine(catalogSourceDirectory, normalizedRelative));
                var candidateInParentDir = Path.GetFullPath(Path.Combine(repoRoot, normalizedRelative));
                var resolvedModelFile = File.Exists(candidateInCatalogDir)
                    ? candidateInCatalogDir
                    : File.Exists(candidateInParentDir)
                        ? candidateInParentDir
                        : null;

                if (resolvedModelFile == null)
                {
                    throw new RuntimePackageException(
                        $"导出被阻止：算子 {op.Name} 的模型目录 '{Path.GetFileName(resolvedCatalogPath)}' 引用的模型文件不存在：'{rawPath}'。");
                }

                var safeFileName = RuntimePathGuard.SanitizeFileName(Path.GetFileName(resolvedModelFile), "model.onnx");
                var candidateName = safeFileName;
                var suffix = 1;
                while (!bundledBySource.ContainsKey(resolvedModelFile) && !usedModelFileNames.Add(candidateName))
                {
                    var stem = Path.GetFileNameWithoutExtension(safeFileName);
                    var ext = Path.GetExtension(safeFileName);
                    candidateName = $"{stem}_{suffix++}{ext}";
                }

                var preferredModelRelativePath = ToPackageRelativePath(
                    Path.Combine(catalogRelativeDirectory, "models", candidateName));
                var modelAsset = await BundleResourceAsync(
                    packageRoot,
                    op,
                    $"{parameterName}.model",
                    resolvedModelFile,
                    bundledBySource,
                    assets,
                    cancellationToken,
                    preferredModelRelativePath);

                var modelTargetPath = RuntimePathGuard.ResolveChildPath(packageRoot, modelAsset.RelativePath);
                entryObj["path"] = ToPackageRelativePath(Path.GetRelativePath(catalogTargetDirectory, modelTargetPath));
            }

            if (requiredModelIds != null)
            {
                var missingModelIds = requiredModelIds
                    .Where(id => !matchedModelIds.Contains(id))
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (missingModelIds.Count > 0)
                {
                    throw new RuntimePackageException(
                        $"导出被阻止：算子 {op.Name} 的模型目录 '{Path.GetFileName(resolvedCatalogPath)}' 中未找到引用的模型 ID：{string.Join(", ", missingModelIds)}。");
                }

                modelsArray.Clear();
                foreach (var keptEntry in keptEntries)
                {
                    modelsArray.Add(keptEntry);
                }
            }
        }

        Directory.CreateDirectory(catalogTargetDirectory);
        var rewrittenJson = rootNode?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? catalogJson;
        await File.WriteAllTextAsync(catalogTargetPath, rewrittenJson, cancellationToken);

        var asset = new RuntimeBundledAsset
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            OperatorType = op.Type.ToString(),
            ParameterName = parameterName,
            FileName = Path.GetFileName(resolvedCatalogPath),
            RelativePath = ToPackageRelativePath(catalogRelativePath),
            Kind = "file",
            LengthBytes = new FileInfo(catalogTargetPath).Length,
            Sha256 = await ComputeFileSha256Async(catalogTargetPath, cancellationToken)
        };

        bundledBySource[resolvedCatalogPath] = asset;
        assets.Add(asset);
        return asset;
    }

    private static async Task<RuntimeBundledAsset> BundleResourceAsync(
        string packageRoot,
        OperatorDto op,
        string parameterName,
        string sourcePath,
        Dictionary<string, RuntimeBundledAsset> bundledBySource,
        List<RuntimeBundledAsset> assets,
        CancellationToken cancellationToken,
        string? preferredRelativePath = null)
    {
        var resolvedSourcePath = Path.GetFullPath(sourcePath);
        if (bundledBySource.TryGetValue(resolvedSourcePath, out var existing))
        {
            return existing;
        }

        var isDirectory = Directory.Exists(resolvedSourcePath);
        var relativePath = preferredRelativePath ?? BuildAssetRelativePath(op, parameterName, resolvedSourcePath, isDirectory);
        var targetPath = RuntimePathGuard.ResolveChildPath(packageRoot, relativePath);

        if (isDirectory)
        {
            await CopyDirectoryAsync(resolvedSourcePath, targetPath, cancellationToken);
        }
        else
        {
            var targetDirectory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDirectory))
            {
                Directory.CreateDirectory(targetDirectory);
            }

            await using var source = File.OpenRead(resolvedSourcePath);
            await using var target = File.Create(targetPath);
            await source.CopyToAsync(target, cancellationToken);
        }

        var asset = new RuntimeBundledAsset
        {
            OperatorId = op.Id,
            OperatorName = op.Name,
            OperatorType = op.Type.ToString(),
            ParameterName = parameterName,
            FileName = Path.GetFileName(resolvedSourcePath),
            RelativePath = ToPackageRelativePath(relativePath),
            Kind = isDirectory ? "directory" : "file",
            LengthBytes = isDirectory ? null : new FileInfo(resolvedSourcePath).Length,
            Sha256 = isDirectory ? null : await ComputeFileSha256Async(resolvedSourcePath, cancellationToken)
        };

        bundledBySource[resolvedSourcePath] = asset;
        assets.Add(asset);
        return asset;
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return $"sha256:{Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    private static async Task CopyDirectoryAsync(
        string sourceDirectory,
        string targetDirectory,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(targetDirectory);
        foreach (var sourceFile in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourceDirectory, sourceFile);
            var targetFile = Path.GetFullPath(Path.Combine(targetDirectory, relative));
            var normalizedTargetRoot = Path.GetFullPath(targetDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (!targetFile.StartsWith(normalizedTargetRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new RuntimePackageException($"Resource path escapes bundled asset directory: {relative}");
            }

            var parent = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            await using var source = File.OpenRead(sourceFile);
            await using var target = File.Create(targetFile);
            await source.CopyToAsync(target, cancellationToken);
        }
    }

    private static string BuildAssetRelativePath(
        OperatorDto op,
        string parameterName,
        string sourcePath,
        bool isDirectory)
    {
        var operatorFolder = $"{RuntimePathGuard.SanitizeFileName(op.Name, op.Type.ToString())}-{op.Id:N}";
        var parameterFolder = RuntimePathGuard.SanitizeFileName(parameterName, "resource");
        var assetName = RuntimePathGuard.SanitizeFileName(
            Path.GetFileName(sourcePath),
            isDirectory ? "directory" : "file");

        return ToPackageRelativePath(Path.Combine("assets", "resources", operatorFolder, parameterFolder, assetName));
    }

    private static ParameterDto? FindParameter(OperatorDto op, string parameterName)
    {
        return op.Parameters.FirstOrDefault(parameter =>
            parameter.Name.Equals(parameterName, StringComparison.OrdinalIgnoreCase));
    }

    private static string BuildParameterId(Guid operatorId, string parameterName)
    {
        return $"node.{operatorId:D}.{parameterName}";
    }

    private IEnumerable<string> FindParameterValidationErrors(OperatorFlowDto flow)
    {
        OperatorFlow entityFlow;
        try
        {
            entityFlow = flow.ToEntity();
        }
        catch (Exception ex)
        {
            return [$"Flow: {ex.Message}"];
        }

        var errors = new List<string>();
        var dtoOperatorsById = flow.Operators.ToDictionary(op => op.Id);
        foreach (var op in entityFlow.Operators)
        {
            var metadata = _operatorFactory.GetMetadata(op.Type);
            if (metadata != null)
            {
                var values = op.Parameters
                    .GroupBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(
                        group => group.Key,
                        group => group.First().GetValue(),
                        StringComparer.OrdinalIgnoreCase);
                var explicitNames = values.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var connectedTargetPortIds = entityFlow.Connections
                    .Where(connection => connection.TargetOperatorId == op.Id)
                    .Select(connection => connection.TargetPortId)
                    .ToHashSet();
                var runtimeInputPorts = op.InputPorts
                    .Where(port => connectedTargetPortIds.Contains(port.Id))
                    .Select(port => port.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var violation in OperatorParameterConstraintEvaluator.Validate(
                             metadata,
                             values,
                             explicitNames,
                             requireExplicitResourceConfiguration: true,
                             satisfiedInputPorts: runtimeInputPorts))
                {
                    errors.Add($"{op.Name}: {violation.ReasonCode} ({string.Join(", ", violation.ParameterNames)})");
                }
            }

            if (_executorsByType.TryGetValue(op.Type, out var executor))
            {
                var validation = executor.ValidateParameters(op);
                if (validation.IsValid)
                {
                    continue;
                }

                foreach (var error in validation.Errors.Where(error => !string.IsNullOrWhiteSpace(error)))
                {
                    errors.Add($"{op.Name}: {error}");
                }
                continue;
            }

            if (!dtoOperatorsById.TryGetValue(op.Id, out var opDto))
            {
                continue;
            }

            foreach (var parameter in opDto.Parameters)
            {
                if (!parameter.IsRequired)
                {
                    continue;
                }

                if (NormalizeScalar(parameter.Value) != null)
                {
                    continue;
                }

                if (NormalizeScalar(parameter.DefaultValue) != null)
                {
                    continue;
                }

                errors.Add($"{op.Name}.{parameter.Name}");
            }
        }

        return errors;
    }

    private static IEnumerable<string> FindGlobalVariableValidationErrors(
        ProjectGlobalVariableSchema? globalVariables,
        OperatorFlowDto flow)
    {
        OperatorFlow entityFlow;
        try
        {
            entityFlow = flow.ToEntity();
        }
        catch (Exception ex)
        {
            return [$"Flow: {ex.Message}"];
        }

        return ProjectGlobalVariableSchemaValidator
            .Validate(globalVariables, entityFlow)
            .Where(diagnostic => diagnostic.Severity == ProjectGlobalVariableDiagnosticSeverity.Error)
            .Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")
            .ToList();
    }

    private IEnumerable<string> FindMissingResources(OperatorFlowDto flow)
    {
        foreach (var op in EnumerateOperatorsRecursive(flow))
        {
            var inactiveParameters = ResolveInactiveRuntimeParameters(op);
            foreach (var parameter in op.Parameters)
            {
                if (inactiveParameters.Contains(parameter.Name) ||
                    IsOutputFileParameter(op, parameter) ||
                    !LooksLikeFileParameter(parameter))
                {
                    continue;
                }

                var text = NormalizeScalar(parameter.Value);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (!File.Exists(text) && !Directory.Exists(text))
                {
                    yield return $"{op.Name}.{parameter.Name}";
                }
            }
        }
    }

    private static IEnumerable<string> FindSecretLikeFields(OperatorFlowDto flow)
    {
        foreach (var op in EnumerateOperatorsRecursive(flow))
        {
            foreach (var parameter in op.Parameters)
            {
                if (SecretLikeTokens.Any(token =>
                        parameter.Name.Contains(token, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!string.IsNullOrWhiteSpace(NormalizeScalar(parameter.Value)))
                    {
                        yield return $"{op.Name}.{parameter.Name}";
                    }

                    continue;
                }

                var text = NormalizeScalar(parameter.Value);
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (text.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    yield return $"{op.Name}.{parameter.Name}";
                }
            }
        }
    }

    private bool IsOutputFileParameter(OperatorDto op, ParameterDto parameter)
    {
        var metadata = _operatorFactory.GetMetadata(op.Type);
        if (metadata != null &&
            metadata.ParameterConstraints.Any(constraint =>
                (string.Equals(constraint.ResourceKind, "output_file", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(constraint.ResourceKind, nameof(OperatorResourceKind.OutputFile), StringComparison.OrdinalIgnoreCase)) &&
                constraint.Parameter.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return (op.Type == OperatorType.ImageSave &&
                (parameter.Name.Equals("Directory", StringComparison.OrdinalIgnoreCase) ||
                 parameter.Name.Equals("FolderPath", StringComparison.OrdinalIgnoreCase))) ||
               (op.Type == OperatorType.TextSave &&
                parameter.Name.Equals("FilePath", StringComparison.OrdinalIgnoreCase)) ||
               (op.Type == OperatorType.ResultOutput &&
                parameter.Name.Equals("SaveToFile", StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<OperatorDto> EnumerateOperatorsRecursive(OperatorFlowDto flow, int depth = 0)
    {
        if (depth > MaxSubGraphDepth)
        {
            yield break;
        }

        foreach (var op in flow.Operators)
        {
            yield return op;

            if (op.Type != OperatorType.ForEach)
            {
                continue;
            }

            var subGraphParam = op.Parameters.FirstOrDefault(p =>
                p.Name.Equals("SubGraph", StringComparison.OrdinalIgnoreCase));
            if (TryDeserializeSubGraph(NormalizeScalar(subGraphParam?.Value), out var subFlow))
            {
                foreach (var nested in EnumerateOperatorsRecursive(subFlow!, depth + 1))
                {
                    yield return nested;
                }
            }
        }
    }

    private async Task<(bool Modified, string? UpdatedJson)> BundleSubGraphResourcesAsync(
        string? subGraphJson,
        string packageRoot,
        Dictionary<string, HashSet<string>> requiredModelIdsByCatalog,
        HashSet<string> fullCatalogPaths,
        Dictionary<string, RuntimeBundledAsset> bundledBySource,
        List<RuntimeBundledAsset> assets,
        int depth,
        CancellationToken cancellationToken)
    {
        if (depth > MaxSubGraphDepth || string.IsNullOrWhiteSpace(subGraphJson))
        {
            return (false, null);
        }

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(subGraphJson);
        }
        catch (JsonException)
        {
            return (false, null);
        }

        if (rootNode is not JsonObject rootObj)
        {
            return (false, null);
        }

        var operatorsArray = GetJsonArrayIgnoreCase(rootObj, "Operators", "Nodes");
        if (operatorsArray == null)
        {
            return (false, null);
        }

        var modified = false;
        foreach (var opNode in operatorsArray)
        {
            if (opNode is not JsonObject opObj)
            {
                continue;
            }

            var syntheticOp = ToSyntheticOperatorDto(opObj);
            if (syntheticOp == null)
            {
                continue;
            }

            var inactiveParameters = ResolveInactiveRuntimeParameters(syntheticOp);
            var originalDeepLearningModelPath = syntheticOp.Type == OperatorType.DeepLearning
                ? NormalizeScalar(FindParameter(syntheticOp, "ModelPath")?.Value)
                : null;
            var parametersArray = GetJsonArrayIgnoreCase(opObj, "Parameters");
            if (parametersArray == null)
            {
                continue;
            }

            foreach (var paramNode in parametersArray)
            {
                if (paramNode is not JsonObject paramObj)
                {
                    continue;
                }

                var syntheticParam = ToSyntheticParameterDto(paramObj);
                if (syntheticParam == null)
                {
                    continue;
                }

                if (syntheticOp.Type == OperatorType.ForEach &&
                    syntheticParam.Name.Equals("SubGraph", StringComparison.OrdinalIgnoreCase))
                {
                    var nestedJson = NormalizeScalar(syntheticParam.Value);
                    var (nestedChanged, updatedNestedJson) = await BundleSubGraphResourcesAsync(
                        nestedJson,
                        packageRoot,
                        requiredModelIdsByCatalog,
                        fullCatalogPaths,
                        bundledBySource,
                        assets,
                        depth + 1,
                        cancellationToken);
                    if (nestedChanged && updatedNestedJson != null)
                    {
                        SetJsonPropertyIgnoreCase(paramObj, "Value", JsonValue.Create(updatedNestedJson));
                        var defaultNested = NormalizeScalar(syntheticParam.DefaultValue);
                        if (!string.IsNullOrWhiteSpace(defaultNested) &&
                            string.Equals(defaultNested, nestedJson, StringComparison.Ordinal))
                        {
                            SetJsonPropertyIgnoreCase(paramObj, "DefaultValue", JsonValue.Create(updatedNestedJson));
                        }

                        modified = true;
                    }

                    continue;
                }

                if (inactiveParameters.Contains(syntheticParam.Name) ||
                    IsOutputFileParameter(syntheticOp, syntheticParam) ||
                    !LooksLikeFileParameter(syntheticParam))
                {
                    continue;
                }

                var sourcePath = NormalizeScalar(syntheticParam.Value);
                if (string.IsNullOrWhiteSpace(sourcePath))
                {
                    continue;
                }

                RuntimeBundledAsset asset;
                if (syntheticParam.Name.Equals("ModelCatalogPath", StringComparison.OrdinalIgnoreCase))
                {
                    var resolvedCatalogPath = Path.GetFullPath(sourcePath);
                    IReadOnlySet<string>? requiredModelIds = null;
                    if (!fullCatalogPaths.Contains(resolvedCatalogPath) &&
                        requiredModelIdsByCatalog.TryGetValue(resolvedCatalogPath, out var scopedIds) &&
                        scopedIds.Count > 0)
                    {
                        requiredModelIds = scopedIds;
                    }

                    asset = await BundleModelCatalogAsync(
                        packageRoot,
                        syntheticOp,
                        syntheticParam.Name,
                        sourcePath,
                        requiredModelIds,
                        bundledBySource,
                        assets,
                        cancellationToken);
                }
                else
                {
                    asset = await BundleResourceAsync(
                        packageRoot,
                        syntheticOp,
                        syntheticParam.Name,
                        sourcePath,
                        bundledBySource,
                        assets,
                        cancellationToken);
                }

                SetJsonPropertyIgnoreCase(paramObj, "Value", JsonValue.Create(asset.RelativePath));
                var defaultText = NormalizeScalar(syntheticParam.DefaultValue);
                if (!string.IsNullOrWhiteSpace(defaultText) &&
                    string.Equals(defaultText, sourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    SetJsonPropertyIgnoreCase(paramObj, "DefaultValue", JsonValue.Create(asset.RelativePath));
                }

                modified = true;
            }

            await BundleDeepLearningAutoLabelsAsync(
                packageRoot,
                syntheticOp,
                originalDeepLearningModelPath,
                bundledBySource,
                assets,
                cancellationToken);
        }

        return modified
            ? (true, rootObj.ToJsonString(RuntimeJson.SerializerOptions))
            : (false, null);
    }

    private static bool TryDeserializeSubGraph(string? json, out OperatorFlowDto? subFlow)
    {
        subFlow = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            if (JsonNode.Parse(json) is not JsonObject rootObj)
            {
                return false;
            }

            var operatorsArray = GetJsonArrayIgnoreCase(rootObj, "Operators", "Nodes");
            if (operatorsArray == null)
            {
                return false;
            }

            var operators = new List<OperatorDto>();
            foreach (var item in operatorsArray)
            {
                if (item is JsonObject opObj)
                {
                    var op = ToSyntheticOperatorDto(opObj);
                    if (op != null)
                    {
                        operators.Add(op);
                    }
                }
            }

            subFlow = new OperatorFlowDto { Operators = operators };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static OperatorDto? ToSyntheticOperatorDto(JsonObject opObj)
    {
        var type = TryReadOperatorType(opObj);
        if (!type.HasValue)
        {
            return null;
        }

        var id = Guid.TryParse(GetJsonStringIgnoreCase(opObj, "Id"), out var parsedId)
            ? parsedId
            : Guid.Empty;
        var name = GetJsonStringIgnoreCase(opObj, "Name") ?? type.Value.ToString();
        var parameters = new List<ParameterDto>();
        var parametersArray = GetJsonArrayIgnoreCase(opObj, "Parameters");
        if (parametersArray != null)
        {
            foreach (var item in parametersArray)
            {
                if (item is JsonObject paramObj)
                {
                    var parameter = ToSyntheticParameterDto(paramObj);
                    if (parameter != null)
                    {
                        parameters.Add(parameter);
                    }
                }
            }
        }

        return new OperatorDto
        {
            Id = id,
            Name = name,
            Type = type.Value,
            Parameters = parameters
        };
    }

    private static ParameterDto? ToSyntheticParameterDto(JsonObject paramObj)
    {
        var name = GetJsonStringIgnoreCase(paramObj, "Name");
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return new ParameterDto
        {
            Name = name,
            DisplayName = GetJsonStringIgnoreCase(paramObj, "DisplayName") ?? name,
            DataType = GetJsonStringIgnoreCase(paramObj, "DataType") ?? "string",
            Value = GetJsonScalarStringIgnoreCase(paramObj, "Value"),
            DefaultValue = GetJsonScalarStringIgnoreCase(paramObj, "DefaultValue")
        };
    }

    private static JsonArray? GetJsonArrayIgnoreCase(JsonObject obj, params string[] names)
    {
        foreach (var pair in obj)
        {
            if (names.Any(name => pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
                pair.Value is JsonArray array)
            {
                return array;
            }
        }

        return null;
    }

    private static string? GetJsonStringIgnoreCase(JsonObject obj, string propertyName)
    {
        foreach (var pair in obj)
        {
            if (pair.Key.Equals(propertyName, StringComparison.OrdinalIgnoreCase) &&
                pair.Value is JsonValue value &&
                value.TryGetValue<string>(out var text))
            {
                return text;
            }
        }

        return null;
    }

    private static string? GetJsonScalarStringIgnoreCase(JsonObject obj, string propertyName)
    {
        foreach (var pair in obj)
        {
            if (!pair.Key.Equals(propertyName, StringComparison.OrdinalIgnoreCase) || pair.Value == null)
            {
                continue;
            }

            if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return text;
            }

            return null;
        }

        return null;
    }

    private static void SetJsonPropertyIgnoreCase(JsonObject obj, string preferredName, JsonNode? value)
    {
        foreach (var pair in obj.ToList())
        {
            if (pair.Key.Equals(preferredName, StringComparison.OrdinalIgnoreCase))
            {
                obj[pair.Key] = value;
                return;
            }
        }

        obj[preferredName] = value;
    }

    private static OperatorType? TryReadOperatorType(JsonObject opObj)
    {
        foreach (var pair in opObj)
        {
            if (!pair.Key.Equals("Type", StringComparison.OrdinalIgnoreCase) || pair.Value is not JsonValue value)
            {
                continue;
            }

            if (value.TryGetValue<string>(out var text) &&
                Enum.TryParse<OperatorType>(text, ignoreCase: true, out var parsedFromName))
            {
                return parsedFromName;
            }

            if (value.TryGetValue<int>(out var numeric) &&
                Enum.IsDefined(typeof(OperatorType), numeric))
            {
                return (OperatorType)numeric;
            }
        }

        return null;
    }

    private static bool LooksLikeFileParameter(ParameterDto parameter)
    {
        if (FileLikeParameterTypes.Contains(parameter.DataType))
        {
            return true;
        }

        return parameter.Name.EndsWith("Path", StringComparison.OrdinalIgnoreCase) ||
               parameter.Name.EndsWith("Directory", StringComparison.OrdinalIgnoreCase) ||
               parameter.Name.EndsWith("Folder", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeSecretParameter(ParameterDto parameter)
    {
        return SecretLikeTokens.Any(token =>
            parameter.Name.Contains(token, StringComparison.OrdinalIgnoreCase) ||
            parameter.DataType.Contains(token, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsNumericParameterType(string? dataType)
    {
        return dataType is not null &&
               (dataType.Equals("int", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("integer", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("long", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("float", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("double", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("decimal", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("number", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("numeric", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsIntegerParameterType(string? dataType)
    {
        return dataType is not null &&
               (dataType.Equals("int", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("integer", StringComparison.OrdinalIgnoreCase) ||
                dataType.Equals("long", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeNormalizedParameter(string parameterName)
    {
        return parameterName.Contains("confidence", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Contains("score", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Contains("iou", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Contains("ratio", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeByteThresholdParameter(string parameterName)
    {
        return parameterName.Contains("threshold", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeCoordinateParameter(string parameterName)
    {
        return parameterName.Equals("x", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Equals("y", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Equals("x1", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Equals("y1", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Equals("x2", StringComparison.OrdinalIgnoreCase) ||
               parameterName.Equals("y2", StringComparison.OrdinalIgnoreCase) ||
               parameterName.EndsWith("X", StringComparison.OrdinalIgnoreCase) ||
               parameterName.EndsWith("Y", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NormalizeScalar(object? value)
    {
        return value switch
        {
            null => null,
            string text when string.IsNullOrWhiteSpace(text) => null,
            string text => text.Trim(),
            JsonElement { ValueKind: JsonValueKind.String } element when string.IsNullOrWhiteSpace(element.GetString()) => null,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString()?.Trim(),
            JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } element => element.ToString(),
            _ => value.ToString()
        };
    }

    private static bool TryReadDouble(object? value, out double number)
    {
        number = 0;
        switch (value)
        {
            case null:
                return false;
            case double doubleValue:
                number = doubleValue;
                return true;
            case float floatValue:
                number = floatValue;
                return true;
            case decimal decimalValue:
                number = (double)decimalValue;
                return true;
            case int intValue:
                number = intValue;
                return true;
            case long longValue:
                number = longValue;
                return true;
            case JsonElement { ValueKind: JsonValueKind.Number } element:
                return element.TryGetDouble(out number);
            case JsonElement { ValueKind: JsonValueKind.String } element:
                return double.TryParse(element.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number);
            case string text:
                return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number) ||
                       double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out number);
            default:
                var scalar = NormalizeScalar(value);
                return double.TryParse(scalar, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out number) ||
                       double.TryParse(scalar, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out number);
        }
    }

    private static string ToPackageRelativePath(string path)
    {
        return path.Replace('\\', '/');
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

    private static bool TryReadPayloadInt32(JsonElement payload, string propertyName, out int value)
    {
        value = 0;
        return payload.ValueKind == JsonValueKind.Object &&
               payload.TryGetProperty(propertyName, out var property) &&
               property.TryGetInt32(out value);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Export callers receive the original failure; cleanup best-effort avoids masking it.
        }
    }

    private static async Task WriteFieldSchemaDraftsAsync(
        string packageRoot,
        IReadOnlyList<RuntimeBundledAsset> bundledAssets,
        RuntimeStationProfileRequirements deviceRequirements,
        RuntimeParameterSchema parameterSchema,
        RuntimeSiteProfile defaultSiteProfile,
        ProjectGlobalVariableSchema globalVariables,
        StationUiProfile? stationUiProfile,
        CancellationToken cancellationToken)
    {
        var fieldRoot = Path.Combine(packageRoot, "field");
        var drafts = new Dictionary<string, object>
        {
            ["station-profile.json"] = deviceRequirements,
            ["trigger-profile.json"] = new
            {
                mode = "Manual",
                intervalMs = 0,
                notes = "Reserved for V1.1 trigger integration."
            },
            ["result-mapping-profile.json"] = new
            {
                okCode = "OK",
                ngCode = "NG",
                errorCode = "ERROR",
                notes = "Reserved for V1.1 result writeback mapping."
            },
            ["model-assets.json"] = new RuntimeModelAssetsDraft
            {
                Assets = bundledAssets.ToList()
            },
            ["runtime-parameters.json"] = parameterSchema,
            ["station-profile.default.json"] = defaultSiteProfile,
            ["global-variables.json"] = globalVariables
        };

        if (stationUiProfile != null)
        {
            drafts["station-ui.json"] = stationUiProfile;
        }

        foreach (var (fileName, payload) in drafts)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, RuntimeJson.SerializerOptions);
            await File.WriteAllBytesAsync(Path.Combine(fieldRoot, fileName), bytes, cancellationToken);
        }
    }

    private static string BuildReadme(RuntimePackageManifest manifest, RuntimeValidationReport validationReport)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# ClearVision Runtime Package");
        builder.AppendLine();
        builder.AppendLine($"- PackageId: `{manifest.PackageId}`");
        builder.AppendLine($"- PackageName: `{manifest.PackageName}`");
        builder.AppendLine($"- RuntimeApiVersion: `{manifest.RuntimeApiVersion}`");
        builder.AppendLine($"- MinStationVersion: `{manifest.MinStationVersion}`");
        builder.AppendLine($"- FlowHash: `{manifest.FlowHash}`");
        builder.AppendLine($"- CreatedAt: `{manifest.CreatedAt:O}`");
        builder.AppendLine($"- CreatedBy: `{manifest.CreatedBy}`");
        builder.AppendLine();
        builder.AppendLine("## Notes");
        foreach (var note in validationReport.Notes)
        {
            builder.AppendLine($"- {note}");
        }

        builder.AppendLine();
        builder.AppendLine("## Field Extensions");
        builder.AppendLine("- `field/` contains Station deployment drafts, runtime parameter schema, and bundled asset metadata.");
        builder.AppendLine("- File-based resources are bundled under `assets/resources/` and referenced by package-relative paths.");
        return builder.ToString();
    }

    private sealed class RuntimeBundledAsset
    {
        public Guid OperatorId { get; init; }

        public string OperatorName { get; init; } = string.Empty;

        public string OperatorType { get; init; } = string.Empty;

        public string ParameterName { get; init; } = string.Empty;

        public string FileName { get; init; } = string.Empty;

        public string RelativePath { get; init; } = string.Empty;

        public string Kind { get; init; } = string.Empty;

        public long? LengthBytes { get; init; }

        public string? Sha256 { get; init; }
    }

    private sealed class RuntimeModelAssetsDraft
    {
        public List<RuntimeBundledAsset> Assets { get; init; } = [];

        public string Notes { get; init; } = "Bundled resources required by this runtime package.";
    }

    private sealed record RuntimePackagedProjectAssets(
        RuntimePackageAssets? Manifest,
        IReadOnlyList<RuntimeProjectAssetFile> Files)
    {
        public static RuntimePackagedProjectAssets Empty { get; } = new(null, []);
    }

    private sealed record RuntimeProjectAssetFile(
        string RelativePath,
        byte[] Bytes,
        string FileHash);
}
