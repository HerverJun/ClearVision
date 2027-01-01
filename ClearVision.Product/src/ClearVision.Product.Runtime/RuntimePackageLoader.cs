using System.Text.Json;
using System.Text.Json.Nodes;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.RuntimeAssets;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Runtime;

public sealed class RuntimePackageLoader
{
    private readonly RuntimePackageValidator _validator;
    private readonly ILogger<RuntimePackageLoader> _logger;

    public RuntimePackageLoader(
        RuntimePackageValidator validator,
        ILogger<RuntimePackageLoader> logger)
    {
        _validator = validator;
        _logger = logger;
    }

    public Task<RuntimePackage> LoadAsync(string packageRoot, CancellationToken cancellationToken = default)
    {
        return LoadAsync(packageRoot, RuntimePathTrustMode.RestrictedRoots, cancellationToken);
    }

    public async Task<RuntimePackage> LoadAsync(
        string packageRoot,
        RuntimePathTrustMode pathTrustMode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(packageRoot))
        {
            throw new RuntimePackageException("运行包路径不能为空。");
        }

        var normalizedRoot = RuntimePathGuard.ResolveApprovedPackageRoot(packageRoot, pathTrustMode);
        if (!Directory.Exists(normalizedRoot))
        {
            throw new RuntimePackageException($"运行包目录不存在：{normalizedRoot}");
        }

        try
        {
            var packageFile = Path.Combine(normalizedRoot, "package.json");
            var profileFile = Path.Combine(normalizedRoot, "runtime-profile.json");
            var validationFile = Path.Combine(normalizedRoot, "quality", "validation-report.json");

            var manifest = await ReadJsonAsync<RuntimePackageManifest>(packageFile, cancellationToken)
                ?? throw new RuntimePackageException("无法解析 package.json。");
            NormalizeManifestCompatibility(manifest);

            var flowFile = RuntimePathGuard.ResolveChildPath(normalizedRoot, manifest.EntryFlow);
            var flowBytes = await File.ReadAllBytesAsync(flowFile, cancellationToken);
            var flow = JsonSerializer.Deserialize<OperatorFlowDto>(flowBytes, RuntimeJson.SerializerOptions)
                ?? throw new RuntimePackageException("无法解析 flow.json。");
            var runtimeProfile = await ReadJsonAsync<RuntimeProfile>(profileFile, cancellationToken)
                ?? new RuntimeProfile();
            var validationReport = await ReadJsonAsync<RuntimeValidationReport>(validationFile, cancellationToken)
                ?? new RuntimeValidationReport();
            var parameterSchema = await ReadJsonAsync<RuntimeParameterSchema>(
                    ResolveOptionalFieldPath(normalizedRoot, manifest.FieldExtensions.RuntimeParameters, "field/runtime-parameters.json"),
                    cancellationToken)
                ?? CreateEmptyParameterSchema(manifest);
            var defaultSiteProfile = await ReadJsonAsync<RuntimeSiteProfile>(
                    ResolveOptionalFieldPath(normalizedRoot, manifest.FieldExtensions.DefaultSiteProfile, "field/station-profile.default.json"),
                    cancellationToken)
                ?? CreateEmptyDefaultSiteProfile(manifest);
            var globalVariables = await ReadJsonAsync<ProjectGlobalVariableSchema>(
                    ResolveOptionalFieldPath(normalizedRoot, manifest.FieldExtensions.GlobalVariables, "field/global-variables.json"),
                    cancellationToken)
                ?? new ProjectGlobalVariableSchema();
            var stationUiProfile = (await ReadJsonAsync<StationUiProfile>(
                    ResolveOptionalFieldPath(normalizedRoot, manifest.FieldExtensions.StationUiProfile, "field/station-ui.json"),
                    cancellationToken))?.Normalize();
            var deviceRequirements = await TryReadDeviceRequirementsAsync(
                ResolveOptionalFieldPath(normalizedRoot, manifest.FieldExtensions.StationProfile, "field/station-profile.json"),
                manifest,
                cancellationToken);
            ProjectGlobalVariableSchemaValidator.ThrowIfInvalid(globalVariables, flow.ToEntity());
            parameterSchema = NormalizeParameterSchema(parameterSchema, manifest);
            defaultSiteProfile = NormalizeDefaultSiteProfile(defaultSiteProfile, manifest);
            RuntimeProjectVariableConflictValidator.ThrowIfAnySiteProfileConflicts(globalVariables, parameterSchema, flow);

            var package = new RuntimePackage
            {
                RootPath = normalizedRoot,
                Manifest = manifest,
                Flow = flow,
                FlowBytes = flowBytes,
                RuntimeProfile = runtimeProfile,
                ValidationReport = validationReport,
                ParameterSchema = parameterSchema,
                DefaultSiteProfile = defaultSiteProfile,
                GlobalVariables = globalVariables,
                StationUiProfile = stationUiProfile,
                DeviceRequirements = deviceRequirements
            };

            var validation = await _validator.ValidateAsync(package, cancellationToken);
            if (!validation.IsValid)
            {
                throw new RuntimePackageException(validation.ToUserMessage())
                {
                    ValidationResult = validation
                };
            }

            package.AssetContext = await LoadAssetContextAsync(manifest, normalizedRoot, cancellationToken);
            package.PackageFlow = CloneFlow(flow);
            RebasePackageRelativeFileParameters(package.Flow, normalizedRoot);
            var executionFlow = package.Flow.ToEntity();
            var executionIdentityFlow = package.PackageFlow.ToEntity();
            var resourceBindings = ExecutionResourceBindingManifest.Build(
                executionFlow,
                "RuntimePackage",
                new Dictionary<string, string>
                {
                    ["PackageRoot"] = normalizedRoot,
                    ["PackageId"] = manifest.PackageId,
                    ["PackageRevision"] = manifest.SourceProjectRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["PackageFlowHash"] = ExecutionFlowIdentity.ComputeFlowHash(executionIdentityFlow)
                });
            package.ExecutionSnapshot = new ExecutionSnapshot(
                ResolveSnapshotProjectId(manifest),
                executionFlow,
                manifest.SourceProjectRevision,
                ExecutionSnapshotSource.RuntimePackage,
                ExecutionRunMode.StationRuntime,
                resourceBindings,
                runtimePackageId: manifest.PackageId,
                globalVariables: globalVariables,
                executionIdentityFlow: executionIdentityFlow);

            _logger.LogInformation(
                "Loaded runtime package {PackageId} from {PackageRoot}",
                package.Manifest.PackageId,
                normalizedRoot);

            return package;
        }
        catch (RuntimePackageException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new RuntimePackageException("加载运行包失败。", ex);
        }
    }

    private static void NormalizeManifestCompatibility(RuntimePackageManifest manifest)
    {
        if (manifest.ProjectId == Guid.Empty && manifest.SourceProjectId != Guid.Empty)
        {
            manifest.ProjectId = manifest.SourceProjectId;
        }

        if (manifest.SourceProjectId == Guid.Empty && manifest.ProjectId != Guid.Empty)
        {
            manifest.SourceProjectId = manifest.ProjectId;
        }

        if (string.IsNullOrWhiteSpace(manifest.PackageVersion))
        {
            manifest.PackageVersion = $"1.0.{Math.Max(0, manifest.SourceProjectRevision)}";
        }
        else
        {
            manifest.PackageVersion = manifest.PackageVersion.Trim();
        }
    }

    private static Guid ResolveSnapshotProjectId(RuntimePackageManifest manifest)
    {
        if (manifest.ProjectId != Guid.Empty)
        {
            return manifest.ProjectId;
        }

        if (manifest.SourceProjectId != Guid.Empty)
        {
            return manifest.SourceProjectId;
        }

        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(manifest.PackageId ?? string.Empty));
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static async Task<T?> ReadJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, RuntimeJson.SerializerOptions, cancellationToken);
    }

    private async Task<RuntimeStationProfileRequirements?> TryReadDeviceRequirementsAsync(
        string path,
        RuntimePackageManifest manifest,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !HasDeviceRequirementsSchema(document.RootElement))
            {
                return null;
            }

            var requirements = JsonSerializer.Deserialize<RuntimeStationProfileRequirements>(
                bytes,
                RuntimeJson.SerializerOptions);
            if (requirements == null)
            {
                return null;
            }

            return NormalizeDeviceRequirements(requirements, manifest);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(
                ex,
                "Failed to parse device requirements from {StationProfilePath}; falling back to flow extraction.",
                path);
            return null;
        }
    }

    private static bool HasDeviceRequirementsSchema(JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Name.Equals("schemaVersion", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("requiredCameras", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("requiredPlcProfiles", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("requiredTcpProfiles", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Equals("requiredSerialProfiles", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static RuntimeStationProfileRequirements NormalizeDeviceRequirements(
        RuntimeStationProfileRequirements requirements,
        RuntimePackageManifest manifest)
    {
        requirements.SchemaVersion = requirements.SchemaVersion <= 0 ? 1 : requirements.SchemaVersion;
        if (string.IsNullOrWhiteSpace(requirements.PackageId))
        {
            requirements.PackageId = manifest.PackageId;
        }

        if (string.IsNullOrWhiteSpace(requirements.FlowHash))
        {
            requirements.FlowHash = manifest.FlowHash;
        }

        requirements.RequiredCameras ??= [];
        requirements.RequiredPlcProfiles ??= [];
        requirements.RequiredTcpProfiles ??= [];
        requirements.RequiredSerialProfiles ??= [];
        foreach (var camera in requirements.RequiredCameras)
        {
            camera.NodeNames ??= [];
        }

        foreach (var plc in requirements.RequiredPlcProfiles)
        {
            plc.RequiredBindings ??= [];
        }

        foreach (var tcp in requirements.RequiredTcpProfiles)
        {
            tcp.RequiredOperations ??= [];
        }

        foreach (var serial in requirements.RequiredSerialProfiles)
        {
            serial.NodeNames ??= [];
        }

        return requirements;
    }

    private static OperatorFlowDto CloneFlow(OperatorFlowDto flow)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(flow, RuntimeJson.SerializerOptions);
        return JsonSerializer.Deserialize<OperatorFlowDto>(bytes, RuntimeJson.SerializerOptions)
            ?? throw new RuntimePackageException("Unable to clone package semantic flow.");
    }

    private static async Task<IRuntimeAssetContext> LoadAssetContextAsync(
        RuntimePackageManifest manifest,
        string packageRoot,
        CancellationToken cancellationToken)
    {
        var calibrationAssets = manifest.Assets?.CalibrationAssets;
        var spatialAssets = manifest.Assets?.SpatialAssets;
        var hasCalibration = calibrationAssets is { Count: > 0 };
        var hasSpatial = spatialAssets is { Count: > 0 };
        if (!hasCalibration && !hasSpatial)
        {
            return RuntimeAssetContext.Empty;
        }

        var bundles = new List<RuntimeCalibrationBundleAsset>(calibrationAssets?.Count ?? 0);
        if (hasCalibration)
        {
            foreach (var manifestAsset in calibrationAssets!)
            {
                var assetPath = RuntimePathGuard.ResolveAssetPath(packageRoot, manifestAsset.RelativePath);
                var bytes = await File.ReadAllBytesAsync(assetPath, cancellationToken);
                var projectAsset = JsonSerializer.Deserialize<ProjectCalibrationAssetDto>(bytes, ProjectAssetJson.Options)
                    ?? throw new RuntimePackageException($"RuntimeAssetLoadFailed: calibration asset JSON could not be parsed ({manifestAsset.RelativePath}).");

                var bundleId = ReadPayloadString(projectAsset.Payload, "bundleId");
                bundles.Add(new RuntimeCalibrationBundleAsset(
                    manifestAsset.AssetId,
                    bundleId ?? string.Empty,
                    manifestAsset.Kind,
                    manifestAsset.Version,
                    manifestAsset.ProjectRevision,
                    manifestAsset.ContentHash,
                    manifestAsset.FileHash,
                    manifestAsset.RelativePath,
                    projectAsset.Payload.GetRawText()));
            }
        }

        var loadedSpatialAssets = new List<RuntimeSpatialAsset>(spatialAssets?.Count ?? 0);
        if (hasSpatial)
        {
            foreach (var manifestAsset in spatialAssets!)
            {
                var assetPath = RuntimePathGuard.ResolveAssetPath(packageRoot, manifestAsset.RelativePath);
                var bytes = await File.ReadAllBytesAsync(assetPath, cancellationToken);
                var projectAsset = JsonSerializer.Deserialize<ProjectSpatialAssetDto>(bytes, ProjectAssetJson.Options)
                    ?? throw new RuntimePackageException($"RuntimeAssetLoadFailed: spatial asset JSON could not be parsed ({manifestAsset.RelativePath}).");

                loadedSpatialAssets.Add(new RuntimeSpatialAsset(
                    manifestAsset.AssetId,
                    manifestAsset.Kind,
                    manifestAsset.Version,
                    manifestAsset.ProjectRevision,
                    manifestAsset.ContentHash,
                    manifestAsset.FileHash,
                    manifestAsset.RelativePath,
                    projectAsset.Payload.GetRawText()));
            }
        }

        return new RuntimeAssetContext(bundles, loadedSpatialAssets);
    }

    private static string? ReadPayloadString(JsonElement payload, string propertyName)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = property.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string ResolveOptionalFieldPath(string packageRoot, string? manifestPath, string fallbackPath)
    {
        var relativePath = string.IsNullOrWhiteSpace(manifestPath) ? fallbackPath : manifestPath;
        return RuntimePathGuard.ResolveChildPath(packageRoot, relativePath);
    }

    private static RuntimeParameterSchema CreateEmptyParameterSchema(RuntimePackageManifest manifest)
    {
        return new RuntimeParameterSchema
        {
            PackageId = manifest.PackageId,
            FlowHash = manifest.FlowHash,
            Parameters = []
        };
    }

    private static RuntimeSiteProfile CreateEmptyDefaultSiteProfile(RuntimePackageManifest manifest)
    {
        return new RuntimeSiteProfile
        {
            ProfileId = "package-default",
            PackageId = manifest.PackageId,
            FlowHash = manifest.FlowHash,
            Revision = 0,
            UpdatedAtUtc = manifest.CreatedAt,
            UpdatedBy = string.IsNullOrWhiteSpace(manifest.CreatedBy) ? "ClearVision Studio" : manifest.CreatedBy,
            Overrides = []
        };
    }

    private static RuntimeParameterSchema NormalizeParameterSchema(
        RuntimeParameterSchema? schema,
        RuntimePackageManifest manifest)
    {
        schema ??= CreateEmptyParameterSchema(manifest);
        if (string.IsNullOrWhiteSpace(schema.PackageId))
        {
            schema.PackageId = manifest.PackageId;
        }

        if (string.IsNullOrWhiteSpace(schema.FlowHash))
        {
            schema.FlowHash = manifest.FlowHash;
        }

        schema.Parameters ??= [];
        return schema;
    }

    private static RuntimeSiteProfile NormalizeDefaultSiteProfile(
        RuntimeSiteProfile? profile,
        RuntimePackageManifest manifest)
    {
        profile ??= CreateEmptyDefaultSiteProfile(manifest);
        if (string.IsNullOrWhiteSpace(profile.ProfileId))
        {
            profile.ProfileId = "package-default";
        }

        if (string.IsNullOrWhiteSpace(profile.PackageId))
        {
            profile.PackageId = manifest.PackageId;
        }

        if (profile.ProjectId == Guid.Empty)
        {
            profile.ProjectId = manifest.ProjectId != Guid.Empty ? manifest.ProjectId : manifest.SourceProjectId;
        }

        if (string.IsNullOrWhiteSpace(profile.PackageVersion))
        {
            profile.PackageVersion = manifest.PackageVersion;
        }

        if (string.IsNullOrWhiteSpace(profile.FlowHash))
        {
            profile.FlowHash = manifest.FlowHash;
        }

        if (string.IsNullOrWhiteSpace(profile.UpdatedBy))
        {
            profile.UpdatedBy = "ClearVision Studio";
        }

        profile.Overrides ??= [];
        return profile;
    }

    private const int MaxSubGraphDepth = 16;

    private static void RebasePackageRelativeFileParameters(OperatorFlowDto flow, string packageRoot, int depth = 0)
    {
        if (depth > MaxSubGraphDepth)
        {
            return;
        }

        foreach (var op in flow.Operators)
        {
            foreach (var parameter in op.Parameters)
            {
                if (op.Type == OperatorType.ForEach &&
                    parameter.Name.Equals("SubGraph", StringComparison.OrdinalIgnoreCase))
                {
                    var subGraphJson = NormalizeScalar(parameter.Value);
                    if (!string.IsNullOrWhiteSpace(subGraphJson) &&
                        TryRebaseSubGraphJson(subGraphJson, packageRoot, depth + 1, out var updatedSubGraphJson))
                    {
                        parameter.Value = updatedSubGraphJson;
                    }

                    continue;
                }

                if (IsOutputFileParameter(op, parameter) || !LooksLikeFileParameter(parameter))
                {
                    continue;
                }

                var originalValueText = NormalizeScalar(parameter.Value);
                parameter.Value = RebasePackageRelativeValue(parameter.Value, packageRoot);
                var defaultText = NormalizeScalar(parameter.DefaultValue);
                if (!string.IsNullOrWhiteSpace(defaultText) &&
                    !Path.IsPathFullyQualified(defaultText) &&
                    ((!string.IsNullOrWhiteSpace(originalValueText) &&
                      string.Equals(defaultText, originalValueText, StringComparison.OrdinalIgnoreCase)) ||
                     IsPackagedResourceRelativePath(defaultText)))
                {
                    parameter.DefaultValue = RebasePackageRelativeValue(parameter.DefaultValue, packageRoot);
                }
            }
        }
    }

    private static bool TryRebaseSubGraphJson(
        string subGraphJson,
        string packageRoot,
        int depth,
        out string updatedJson)
    {
        updatedJson = subGraphJson;
        if (depth > MaxSubGraphDepth)
        {
            return false;
        }

        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(subGraphJson);
        }
        catch (JsonException)
        {
            return false;
        }

        if (rootNode is not JsonObject rootObj)
        {
            return false;
        }

        var operatorsArray = GetJsonArrayIgnoreCase(rootObj, "Operators", "Nodes");
        if (operatorsArray == null)
        {
            return false;
        }

        var modified = false;
        foreach (var item in operatorsArray)
        {
            if (item is not JsonObject opObj)
            {
                continue;
            }

            var opType = TryReadOperatorType(opObj);
            var parametersArray = GetJsonArrayIgnoreCase(opObj, "Parameters");
            if (parametersArray == null)
            {
                continue;
            }

            foreach (var paramItem in parametersArray)
            {
                if (paramItem is not JsonObject paramObj)
                {
                    continue;
                }

                var paramName = GetJsonStringIgnoreCase(paramObj, "Name") ?? string.Empty;
                var dataType = GetJsonStringIgnoreCase(paramObj, "DataType") ?? string.Empty;

                if (opType == OperatorType.ForEach &&
                    paramName.Equals("SubGraph", StringComparison.OrdinalIgnoreCase))
                {
                    var nestedJson = GetJsonScalarStringIgnoreCase(paramObj, "Value");
                    if (!string.IsNullOrWhiteSpace(nestedJson) &&
                        TryRebaseSubGraphJson(nestedJson, packageRoot, depth + 1, out var updatedNestedJson))
                    {
                        SetJsonPropertyIgnoreCase(paramObj, "Value", JsonValue.Create(updatedNestedJson));
                        modified = true;
                    }

                    continue;
                }

                if (IsOutputFileParameterName(opType, paramName) ||
                    !LooksLikeFileParameterMetadata(paramName, dataType))
                {
                    continue;
                }

                var originalValueText = GetJsonScalarStringIgnoreCase(paramObj, "Value");
                if (!string.IsNullOrWhiteSpace(originalValueText) &&
                    !Path.IsPathFullyQualified(originalValueText))
                {
                    var rebased = RuntimePathGuard.ResolveChildPath(packageRoot, originalValueText);
                    SetJsonPropertyIgnoreCase(paramObj, "Value", JsonValue.Create(rebased));
                    modified = true;
                }

                var defaultText = GetJsonScalarStringIgnoreCase(paramObj, "DefaultValue");
                if (!string.IsNullOrWhiteSpace(defaultText) &&
                    !Path.IsPathFullyQualified(defaultText) &&
                    ((!string.IsNullOrWhiteSpace(originalValueText) &&
                      string.Equals(defaultText, originalValueText, StringComparison.OrdinalIgnoreCase)) ||
                     IsPackagedResourceRelativePath(defaultText)))
                {
                    var rebasedDefault = RuntimePathGuard.ResolveChildPath(packageRoot, defaultText);
                    SetJsonPropertyIgnoreCase(paramObj, "DefaultValue", JsonValue.Create(rebasedDefault));
                    modified = true;
                }
            }
        }

        if (!modified)
        {
            return false;
        }

        updatedJson = rootObj.ToJsonString(RuntimeJson.SerializerOptions);
        return true;
    }

    private static bool IsOutputFileParameter(OperatorDto op, ParameterDto parameter) =>
        IsOutputFileParameterName(op.Type, parameter.Name);

    private static bool IsOutputFileParameterName(OperatorType? opType, string parameterName)
    {
        return (opType == OperatorType.ImageSave &&
                (parameterName.Equals("Directory", StringComparison.OrdinalIgnoreCase) ||
                 parameterName.Equals("FolderPath", StringComparison.OrdinalIgnoreCase))) ||
               (opType == OperatorType.TextSave &&
                parameterName.Equals("FilePath", StringComparison.OrdinalIgnoreCase)) ||
               (opType == OperatorType.ResultOutput &&
                parameterName.Equals("SaveToFile", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeFileParameterMetadata(string name, string dataType)
    {
        return dataType.Equals("file", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("filepath", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("folder", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("directory", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("model", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("weights", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("onnx", StringComparison.OrdinalIgnoreCase) ||
               dataType.Equals("calibration", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Path", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Directory", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith("Folder", StringComparison.OrdinalIgnoreCase);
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
                return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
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

    private static bool IsPackagedResourceRelativePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith("assets/", StringComparison.OrdinalIgnoreCase) &&
               !normalized.Contains("..", StringComparison.Ordinal);
    }

    private static object? RebasePackageRelativeValue(object? value, string packageRoot)
    {
        var text = NormalizeScalar(value);
        if (string.IsNullOrWhiteSpace(text) || Path.IsPathFullyQualified(text))
        {
            return value;
        }

        return RuntimePathGuard.ResolveChildPath(packageRoot, text);
    }

    private static bool LooksLikeFileParameter(ParameterDto parameter)
    {
        return parameter.DataType.Equals("file", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("filepath", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("folder", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("directory", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("model", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("weights", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("onnx", StringComparison.OrdinalIgnoreCase) ||
               parameter.DataType.Equals("calibration", StringComparison.OrdinalIgnoreCase) ||
               parameter.Name.EndsWith("Path", StringComparison.OrdinalIgnoreCase) ||
               parameter.Name.EndsWith("Directory", StringComparison.OrdinalIgnoreCase) ||
               parameter.Name.EndsWith("Folder", StringComparison.OrdinalIgnoreCase);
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
}
