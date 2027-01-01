// ProjectService.cs
// 将 OperatorConnection 值对象映射为 DTO

using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exceptions;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Application.Services;

/// <summary>
/// 工程应用服务
/// </summary>
public class ProjectService
{
    private readonly IProjectRepository _projectRepository;
    private readonly IProjectFlowStorage _flowStorage;
    private readonly IOperatorFactory _operatorFactory;
    private readonly ILogger<ProjectService>? _logger;
    private readonly ProjectVariableSessionRegistry? _projectVariableSessions;
    private readonly ProjectSaveCoordinator _saveCoordinator;
    private readonly IProjectAssetStorage? _projectAssetStorage;
    private readonly IWorkflowArtifactAdmissionGate? _workflowArtifactAdmissionGate;
    private readonly IInspectionRuntimeCoordinator? _runtimeCoordinator;
    private readonly ProjectMutationAuthority _mutationAuthority;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public ProjectService(IProjectRepository projectRepository, IProjectFlowStorage flowStorage, IOperatorFactory operatorFactory)
        : this(projectRepository, flowStorage, operatorFactory, null)
    {
    }

    public ProjectService(
        IProjectRepository projectRepository,
        IProjectFlowStorage flowStorage,
        IOperatorFactory operatorFactory,
        ILogger<ProjectService>? logger)
        : this(projectRepository, flowStorage, operatorFactory, logger, null)
    {
    }

    public ProjectService(
        IProjectRepository projectRepository,
        IProjectFlowStorage flowStorage,
        IOperatorFactory operatorFactory,
        ILogger<ProjectService>? logger,
        ProjectVariableSessionRegistry? projectVariableSessions,
        ProjectSaveCoordinator? saveCoordinator = null,
        IProjectAssetStorage? projectAssetStorage = null,
        IWorkflowArtifactAdmissionGate? workflowArtifactAdmissionGate = null,
        IInspectionRuntimeCoordinator? runtimeCoordinator = null,
        ProjectMutationAuthority? mutationAuthority = null)
    {
        _projectRepository = projectRepository;
        _flowStorage = flowStorage;
        _operatorFactory = operatorFactory;
        _logger = logger;
        _projectVariableSessions = projectVariableSessions;
        _projectAssetStorage = projectAssetStorage;
        _workflowArtifactAdmissionGate = workflowArtifactAdmissionGate;
        _runtimeCoordinator = runtimeCoordinator;
        _saveCoordinator = saveCoordinator ?? new ProjectSaveCoordinator(
            projectRepository,
            flowStorage,
            projectVariableSessions,
            projectAssetStorage: projectAssetStorage);
        _mutationAuthority = mutationAuthority ?? new ProjectMutationAuthority(
            projectRepository,
            flowStorage,
            _saveCoordinator,
            runtimeCoordinator,
            projectAssetStorage);
    }

    /// <summary>
    /// 创建工程
    /// </summary>
    public async Task<ProjectDto> CreateAsync(CreateProjectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new InvalidOperationException("PMU004: project name cannot be empty.");
        }

        var project = new Project(request.Name, request.Description);
        project.SetStationUiProfile(request.StationUiProfile);
        var globalVariables = request.GlobalVariables != null
            ? CloneSchema(request.GlobalVariables)
            : new ProjectGlobalVariableSchema();
        var importedAssets = request.Assets != null
            ? ProjectAssetJson.Clone(request.Assets)
            : null;
        OperatorFlow? createdFlowEntity = null;
        if (request.Flow != null)
        {
            request.Flow.Id = project.Id;
            if (string.IsNullOrWhiteSpace(request.Flow.Name))
            {
                request.Flow.Name = project.Flow.Name;
            }

            MigrateFlowDto(request.Flow);
            request.Flow = AdmitFlowForPersistence(request.Flow, "project.create.input");

            EnrichFlowDtoWithMetadata(request.Flow);
            var originalOperatorIds = request.Flow.Operators.Select(op => op.Id).ToList();
            await ProjectFlowIdentityRemapper.RemapConflictingIdentitiesAsync(
                _projectRepository,
                project.Id,
                request.Flow,
                globalVariables);
            RemapCalibrationAssetTargetNodeIds(importedAssets, originalOperatorIds, request.Flow.Operators);
            request.Flow = AdmitFlowForPersistence(request.Flow, "project.create");
            createdFlowEntity = request.Flow.ToEntity();
            project.SyncFlowContent(createdFlowEntity);
        }

        ProjectGlobalVariableSchemaValidator.ThrowIfInvalid(globalVariables, createdFlowEntity);
        project.UpdateGlobalVariables(globalVariables);
        var flowJson = request.Flow == null
            ? null
            : JsonSerializer.Serialize(request.Flow, _jsonOptions);
        if (importedAssets != null && ProjectAssetJson.HasAssets(importedAssets) && _projectAssetStorage == null)
        {
            throw new InvalidOperationException("PSV017: project asset persistence is unavailable.");
        }

        var initialAssets = _projectAssetStorage == null
            ? null
            : (importedAssets != null
                ? ProjectAssetJson.WithProjectRevision(importedAssets, 0)
                : new ProjectAssetsDto());
        var saved = await _saveCoordinator.CreateProjectAsync(new ProjectCreateSaveRequest(
            project,
            request.Flow,
            flowJson,
            initialAssets));
        var dto = MapToDto(saved.Project);
        dto.Flow = request.Flow ?? dto.Flow;
        dto.Assets = _projectAssetStorage == null
            ? (importedAssets ?? new ProjectAssetsDto())
            : await _projectAssetStorage.LoadAssetsAsync(project.Id);
        return dto;
    }

    public async Task<ProjectDto> CloneProjectAsync(
        Guid sourceProjectId,
        CloneProjectRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new InvalidOperationException("PMU004: project name cannot be empty.");
        }

        var source = await GetByIdAsync(sourceProjectId)
            ?? throw new ProjectNotFoundException(sourceProjectId);

        var clonedFlow = source.Flow != null
            ? JsonSerializer.Deserialize<OperatorFlowDto>(JsonSerializer.Serialize(source.Flow, _jsonOptions), _jsonOptions)
            : null;
        var clonedAssets = ProjectAssetJson.Clone(source.Assets ?? new ProjectAssetsDto());
        var clonedVariables = CloneSchema(source.GlobalVariables ?? new ProjectGlobalVariableSchema());
        var clonedUiProfile = CloneStationUiProfile(source.StationUiProfile);

        var created = await CreateAsync(new CreateProjectRequest
        {
            Name = request.Name.Trim(),
            Description = request.Description ?? source.Description,
            Flow = clonedFlow,
            GlobalVariables = clonedVariables,
            Assets = clonedAssets,
            StationUiProfile = clonedUiProfile
        });

        // Copy any additional non-StationUiProfile GlobalSettings keys cleanly.
        var extraSettings = source.GlobalSettings
            .Where(kvp => !string.Equals(kvp.Key, Project.StationUiProfileSettingsKey, StringComparison.Ordinal))
            .ToList();
        if (extraSettings.Count > 0)
        {
            await using var access = await _saveCoordinator.AcquireProjectAccessAsync(created.Id, cancellationToken);
            var persisted = await _projectRepository.GetByIdForUpdateAsync(created.Id);
            if (persisted != null)
            {
                foreach (var (key, value) in extraSettings)
                {
                    persisted.SetGlobalSetting(key, value);
                }

                await _projectRepository.UpdateAsync(persisted);
                created.GlobalSettings = new Dictionary<string, string>(persisted.GlobalSettings);
            }
        }

        return created;
    }

    public async Task<ProjectDto> SaveProjectBundleAsync(
        Guid id,
        SaveProjectBundleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.HasName &&
            !request.HasDescription &&
            !request.HasFlow &&
            !request.HasGlobalVariables &&
            !request.HasStationUiProfile)
        {
            throw new InvalidOperationException("PMU002: at least one project patch field is required.");
        }

        var expectedRevision = RequireExpectedPersistenceRevision(request.ExpectedPersistenceRevision);

        await using var projectAccess = await _saveCoordinator.AcquireProjectAccessAsync(id, cancellationToken);
        var project = await _projectRepository.GetByIdForUpdateAsync(id)
            ?? throw new ProjectNotFoundException(id);
        if (project.PersistenceRevision != expectedRevision)
        {
            throw new InvalidOperationException(
                $"PSV011: stale project save request. Expected={expectedRevision}, Current={project.PersistenceRevision}.");
        }

        var authoritativeFlowJson = await _flowStorage.LoadFlowJsonAsync(id);
        var authoritativeFlow = DeserializeFlow(authoritativeFlowJson);
        var authoritativeSchema = CloneSchema(project.GlobalVariables);
        var authoritativeAssets = await LoadProjectAssetsAsync(id);
        var authoritativeAssetMetadata = await GetProjectAssetStorageMetadataUnderProjectAccessAsync(id);

        var nextName = request.HasName ? request.Name : project.Name;
        var nextDescription = request.HasDescription ? request.Description : project.Description;
        if (string.IsNullOrWhiteSpace(nextName))
        {
            throw new InvalidOperationException("PMU004: project name cannot be empty.");
        }

        var nextSchema = request.HasGlobalVariables
            ? CloneSchema(request.GlobalVariables ?? throw new InvalidOperationException("PMU005: global-variable schema is required."))
            : authoritativeSchema;

        OperatorFlowDto? nextFlow = authoritativeFlow;
        string? nextFlowJson = null;
        var flowChanged = false;
        if (request.HasFlow)
        {
            var incomingFlow = request.Flow ?? throw new InvalidOperationException("PMU006: flow patch cannot be null.");
            var hasExplicitDecisionConfiguration = incomingFlow.HasDecisionConfiguration;
            var explicitFlow = CloneFlow(incomingFlow);
            explicitFlow.Id = project.Id;
            if (string.IsNullOrWhiteSpace(explicitFlow.Name))
            {
                explicitFlow.Name = !string.IsNullOrWhiteSpace(authoritativeFlow?.Name)
                    ? authoritativeFlow.Name
                    : (!string.IsNullOrWhiteSpace(project.Flow?.Name) ? project.Flow.Name : "MainFlow");
            }

            if (!hasExplicitDecisionConfiguration && explicitFlow.DecisionConfiguration == null)
            {
                explicitFlow.DecisionConfiguration =
                    authoritativeFlow?.DecisionConfiguration ?? project.Flow?.DecisionConfiguration;
            }

            nextFlow = PrepareExplicitFlowForPersistence(explicitFlow, nextSchema);
            await ProjectFlowIdentityRemapper.RemapConflictingIdentitiesAsync(
                _projectRepository,
                project.Id,
                nextFlow,
                nextSchema);
            nextFlowJson = JsonSerializer.Serialize(nextFlow, _jsonOptions);
            flowChanged = !FlowsEqual(authoritativeFlow, nextFlow);
            if (!flowChanged)
            {
                nextFlowJson = null;
            }
        }

        if (request.HasFlow || request.HasGlobalVariables)
        {
            ProjectGlobalVariableSchemaValidator.ThrowIfInvalid(nextSchema, nextFlow?.ToEntity());
        }

        var schemaChanged = !string.Equals(
            ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(authoritativeSchema),
            ProjectGlobalVariableSchemaValidator.ComputeSchemaHash(nextSchema),
            StringComparison.Ordinal);
        var metadataChanged =
            !string.Equals(project.Name, nextName, StringComparison.Ordinal) ||
            !string.Equals(project.Description, nextDescription, StringComparison.Ordinal);

        var currentProfile = project.GetStationUiProfile();
        var nextProfile = currentProfile;
        var profileChanged = false;
        if (request.HasStationUiProfile)
        {
            nextProfile = request.StationUiProfile?.Normalize();
            if (nextProfile != null && !nextProfile.HasCustomConfiguration())
            {
                nextProfile = null;
            }

            profileChanged = !StationUiProfilesEqual(currentProfile, nextProfile);
        }

        var projectContentChanged = metadataChanged || flowChanged || schemaChanged;
        ProjectMutationLease? runtimeLease = null;
        try
        {
            if ((flowChanged || schemaChanged) && _runtimeCoordinator != null)
            {
                runtimeLease = await _runtimeCoordinator.TryAcquireMutationLeaseAsync(
                    id,
                    "project-bundle-save",
                    cancellationToken);
                if (runtimeLease == null)
                {
                    throw new InvalidOperationException("PMU001: project is currently running.");
                }
            }

            if (projectContentChanged || profileChanged)
            {
                var hasAssets = ProjectAssetJson.HasAssets(authoritativeAssets);
                var shouldAdvanceAssetStorage = _projectAssetStorage != null &&
                    !projectContentChanged &&
                    profileChanged &&
                    (hasAssets || (authoritativeAssetMetadata != null &&
                                   authoritativeAssetMetadata.PersistenceRevision == expectedRevision));
                var assetCandidate = shouldAdvanceAssetStorage
                    ? ProjectAssetSaveCandidate.Create(
                        ProjectAssetJson.WithProjectRevision(authoritativeAssets, expectedRevision + 1),
                        expectedRevision,
                        expectedRevision + 1,
                        "station-ui-profile-update")
                    : null;

                if (profileChanged)
                {
                    project.SetStationUiProfile(nextProfile);
                }

                try
                {
                    if (projectContentChanged || assetCandidate != null)
                    {
                        await _saveCoordinator.SaveExistingProjectUnderProjectAccessAsync(
                            projectAccess,
                            new ProjectSaveRequest(
                                project,
                                expectedRevision,
                                nextName!,
                                nextDescription,
                                authoritativeSchema,
                                nextSchema,
                                authoritativeFlowJson,
                                nextFlow,
                                nextFlowJson,
                                assetCandidate));
                    }
                    else
                    {
                        project.SetPersistenceRevision(expectedRevision + 1);
                        await _projectRepository.UpdateAsync(project);
                    }
                }
                catch
                {
                    if (profileChanged && project.PersistenceRevision == expectedRevision)
                    {
                        project.SetStationUiProfile(currentProfile);
                    }

                    throw;
                }
            }

            var updatedDto = await GetByIdUnderProjectAccessAsync(id);
            if (updatedDto != null)
            {
                return updatedDto;
            }

            var fallback = MapToDto(project);
            fallback.Flow = nextFlow ?? fallback.Flow;
            fallback.Assets = await LoadProjectAssetsAsync(id);
            return fallback;
        }
        finally
        {
            if (runtimeLease != null)
            {
                await runtimeLease.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// 获取工程
    /// </summary>
    public async Task<ProjectDto?> GetByIdAsync(Guid id)
    {
        await using var access = await _saveCoordinator.AcquireProjectAccessAsync(id);
        return await GetByIdUnderProjectAccessAsync(id);
    }

    public async Task<ProjectDto?> GetByIdUnderProjectAccessAsync(Guid id)
    {
        var project = await _projectRepository.GetByIdAsync(id);
        if (project == null)
            return null;

        var dto = MapToDto(project);
        dto.Assets = await LoadProjectAssetsAsync(id);

        // 从文件加载流程数据覆盖 DB 数据 (如果有)
        var flowJson = await _flowStorage.LoadFlowJsonAsync(id);
        if (!string.IsNullOrEmpty(flowJson))
        {
            try
            {
                var flowDto = JsonSerializer.Deserialize<OperatorFlowDto>(flowJson, _jsonOptions);
                if (flowDto != null)
                {
                    dto.Flow = flowDto;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to deserialize flow JSON for project {ProjectId}; falling back to database flow.", id);
                // 忽略反序列化错误，回退到 DB 数据
            }
        }

        // 【统一修复】无论数据来自 DB 还是 JSON，都尝试回填缺失的 Options
        if (dto.Flow != null)
        {
            var migrated = MigrateFlowDto(dto.Flow);
            EnrichFlowDtoWithMetadata(dto.Flow);

            if (migrated)
            {
                _logger?.LogInformation(
                    "Project {ProjectId} flow DTO was migrated in memory; migration will persist on next explicit save.",
                    id);
            }
        }

        return dto;
    }

    private void EnrichFlowDtoWithMetadata(OperatorFlowDto flowDto)
    {
        foreach (var opDto in flowDto.Operators)
        {
            var metadata = _operatorFactory.GetMetadata(opDto.Type);
            if (metadata == null)
                continue;

            foreach (var paramDto in opDto.Parameters)
            {
                // 如果 Options 为空且 DataType 是 enum，尝试从元数据恢复
                if ((paramDto.Options == null || paramDto.Options.Count == 0) &&
                    (paramDto.DataType.Equals("enum", StringComparison.OrdinalIgnoreCase) ||
                     paramDto.DataType.Equals("select", StringComparison.OrdinalIgnoreCase)))
                {
                    var paramDef = metadata.Parameters.FirstOrDefault(p => p.Name == paramDto.Name);
                    if (paramDef != null && paramDef.Options != null)
                    {
                        paramDto.Options = paramDef.Options;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 获取所有工程
    /// </summary>
    public async Task<IEnumerable<ProjectDto>> GetAllAsync()
    {
        var projects = await _projectRepository.GetAllAsync();
        // GetAll 通常不返回详细的 Flow 内容以优化性能，或者我们可以选择加载
        // 这里暂时保持原样，仅返回轻量级列表
        return await MapProjectListWithAccessAsync(projects);
    }

    /// <summary>
    /// 更新工程
    /// </summary>
    public async Task<ProjectDto> UpdateAsync(Guid id, UpdateProjectRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.HasGlobalVariables)
        {
            throw new InvalidOperationException(
                "PMU008: global-variable schema must be saved through the dedicated revisioned endpoint.");
        }

        var expectedRevision = RequireExpectedPersistenceRevision(request.ExpectedPersistenceRevision);
        var patch = new ProjectMutationPatch(
            request.HasName
                ? ProjectPatchValue<string>.Present(request.Name)
                : ProjectPatchValue<string>.Absent(),
            request.HasDescription
                ? ProjectPatchValue<string?>.Present(request.Description)
                : ProjectPatchValue<string?>.Absent(),
            request.HasFlow
                ? ProjectPatchValue<OperatorFlowDto>.Present(request.Flow)
                : ProjectPatchValue<OperatorFlowDto>.Absent(),
            ProjectPatchValue<ProjectGlobalVariableSchema>.Absent(),
            "project-patch");
        var result = await _mutationAuthority.MutateAsync(
            id,
            expectedRevision,
            patch,
            PrepareExplicitFlowForPersistence);
        return MapMutationResult(result);
    }

    public async Task<ProjectCalibrationAssetSaveResponse> SaveCalibrationAssetAsync(
        Guid id,
        ProjectCalibrationAssetSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_projectAssetStorage == null)
        {
            throw new InvalidOperationException("PSV017: project asset persistence is unavailable.");
        }

        var payload = request.Payload.Clone();
        ValidateCalibrationAssetPayload(payload);
        var contentHash = ProjectAssetJson.ComputePayloadHash(payload);
        if (!string.IsNullOrWhiteSpace(request.ExpectedContentHash) &&
            !string.Equals(request.ExpectedContentHash.Trim(), contentHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("PSV019: calibration candidate checksum mismatch.");
        }

        Project project;
        ProjectGlobalVariableSchema previousGlobalVariables;
        string? previousFlowJson;
        ProjectAssetsDto currentAssets;
        long expectedRevision;
        await using (await _saveCoordinator.AcquireProjectAccessAsync(id))
        {
            project = await _projectRepository.GetByIdAsync(id)
                ?? throw new ProjectNotFoundException(id);
            expectedRevision = request.ExpectedPersistenceRevision ?? project.PersistenceRevision;
            previousGlobalVariables = CloneSchema(project.GlobalVariables);
            previousFlowJson = await _flowStorage.LoadFlowJsonAsync(id);
            currentAssets = await _projectAssetStorage.LoadAssetsAsync(id);
        }

        var assetId = NormalizeAssetId(request.AssetId, payload);
        var now = DateTimeOffset.UtcNow;
        var nextRevision = expectedRevision + 1;
        var nextAssets = ProjectAssetJson.Clone(currentAssets);
        var existingAsset = nextAssets.CalibrationAssets
            .FirstOrDefault(asset => string.Equals(asset.AssetId, assetId, StringComparison.Ordinal));
        nextAssets.CalibrationAssets.RemoveAll(asset =>
            string.Equals(asset.AssetId, assetId, StringComparison.Ordinal));
        nextAssets.CalibrationAssets.Add(new ProjectCalibrationAssetDto
        {
            AssetId = assetId,
            Kind = "CalibrationBundleV2",
            Version = NormalizeOptional(request.Version) ?? ReadPayloadString(payload, "calibrationVersion") ?? "1",
            Producer = NormalizeOptional(request.Producer) ?? "NPointCalibrationDraftWorkbench",
            SourceDraftSessionId = NormalizeOptional(request.SourceDraftSessionId) ?? string.Empty,
            TargetNodeId = request.TargetNodeId,
            ImageIdentity = NormalizeOptional(request.ImageIdentity) ?? string.Empty,
            ContentHash = contentHash,
            ProjectRevision = nextRevision,
            CreatedAtUtc = existingAsset?.CreatedAtUtc == default ? now : existingAsset?.CreatedAtUtc ?? now,
            UpdatedAtUtc = now,
            Status = "authority",
            Payload = payload
        });

        var assetCandidate = ProjectAssetSaveCandidate.Create(
            nextAssets,
            expectedRevision,
            nextRevision,
            "calibration-draft-formal-save");

        var saved = await _saveCoordinator.SaveExistingProjectAsync(new ProjectSaveRequest(
            project,
            expectedRevision,
            project.Name,
            project.Description,
            previousGlobalVariables,
            previousGlobalVariables,
            previousFlowJson,
            null,
            null,
            assetCandidate));

        var savedAsset = assetCandidate.Assets.CalibrationAssets.Single(asset =>
            string.Equals(asset.AssetId, assetId, StringComparison.Ordinal));
        return new ProjectCalibrationAssetSaveResponse
        {
            ProjectId = saved.Project.Id,
            PersistenceRevision = saved.Project.PersistenceRevision,
            AssetsHash = assetCandidate.AssetsHash,
            Asset = savedAsset,
            Assets = assetCandidate.Assets
        };
    }

    /// <summary>
    /// 更新工程流程
    /// </summary>
    public async Task<ProjectDto> UpdateFlowAsync(Guid id, UpdateFlowRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var flowDto = new OperatorFlowDto
        {
            Name = request.Name ?? string.Empty,
            Operators = request.Operators,
            Connections = request.Connections
        };
        if (request.HasDecisionConfiguration)
        {
            flowDto.DecisionConfiguration = request.DecisionConfiguration;
        }
        var patch = request.GlobalVariables != null
            ? new ProjectMutationPatch(
                ProjectPatchValue<string>.Absent(),
                ProjectPatchValue<string?>.Absent(),
                ProjectPatchValue<OperatorFlowDto>.Present(flowDto),
                ProjectPatchValue<ProjectGlobalVariableSchema>.Present(request.GlobalVariables),
                "flow-and-global-variables-update")
            : ProjectMutationPatch.FlowOnly(flowDto);
        var result = await _mutationAuthority.MutateAsync(
            id,
            RequireExpectedPersistenceRevision(request.ExpectedPersistenceRevision),
            patch,
            PrepareExplicitFlowForPersistence);
        return MapMutationResult(result);
    }

    /// <summary>
    /// 删除工程
    /// </summary>
    public async Task DeleteAsync(Guid id)
    {
        await using var access = await _saveCoordinator.AcquireProjectAccessAsync(id);
        var project = await _projectRepository.GetByIdForUpdateAsync(id)
            ?? throw new ProjectNotFoundException(id);

        project.MarkAsDeleted();
        await _projectRepository.UpdateAsync(project);
        try
        {
            if (_projectVariableSessions != null)
            {
                try
                {
                    _projectVariableSessions.Delete(id);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to clean variable state after deleting project {ProjectId}.", id);
                }
            }

            try
            {
                await _flowStorage.DeleteFlowJsonAsync(id);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to clean flow JSON after deleting project {ProjectId}.", id);
            }

            if (_projectAssetStorage != null)
            {
                try
                {
                    await _projectAssetStorage.DeleteAssetsAsync(id);
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Failed to clean project assets after deleting project {ProjectId}.", id);
                }
            }
        }
        finally
        {
            _saveCoordinator.ClearProjectState(id);
        }
    }

    /// <summary>
    /// 搜索工程
    /// </summary>
    public async Task<IEnumerable<ProjectDto>> SearchAsync(string keyword)
    {
        var projects = await _projectRepository.SearchAsync(keyword);
        return await MapProjectListWithAccessAsync(projects);
    }

    /// <summary>
    /// 获取最近打开的工程
    /// </summary>
    public async Task<IEnumerable<ProjectDto>> GetRecentlyOpenedAsync(int count = 10)
    {
        var projects = await _projectRepository.GetRecentlyOpenedAsync(count);
        return await MapProjectListWithAccessAsync(projects);
    }

    public async Task<UpdateProjectGlobalVariablesResponse> UpdateGlobalVariablesAsync(
        Guid id,
        UpdateProjectGlobalVariablesRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var schema = request.Schema
            ?? throw new InvalidOperationException("PMU005: global-variable schema is required.");
        var result = await _mutationAuthority.MutateAsync(
            id,
            RequireExpectedPersistenceRevision(request.ExpectedPersistenceRevision),
            ProjectMutationPatch.GlobalVariableSchema(schema));
        return new UpdateProjectGlobalVariablesResponse
        {
            ProjectId = result.Project.Id,
            PersistenceRevision = result.Project.PersistenceRevision,
            GlobalVariables = result.Project.GlobalVariables
        };
    }

    private OperatorFlowDto PrepareExplicitFlowForPersistence(
        OperatorFlowDto flow,
        ProjectGlobalVariableSchema schema)
    {
        flow = AdmitFlowForPersistence(flow, "project.update.input");
        MigrateFlowDto(flow);
        EnrichFlowDtoWithMetadata(flow);
        NormalizeProjectVariableOperatorNames(flow, schema);
        return AdmitFlowForPersistence(flow, "project.update");
    }

    private ProjectDto MapMutationResult(ProjectMutationResult result)
    {
        var dto = MapToDto(result.Project);
        dto.Flow = result.Flow;
        dto.Assets = result.Assets;
        return dto;
    }

    private static long RequireExpectedPersistenceRevision(long? revision)
    {
        if (!revision.HasValue || revision.Value < 0)
        {
            throw new InvalidOperationException("PMU003: expectedPersistenceRevision is required and must be a non-negative integer.");
        }

        return revision.Value;
    }

    private static ProjectGlobalVariableSchema CloneSchema(ProjectGlobalVariableSchema schema)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(schema, _jsonOptions);
        return JsonSerializer.Deserialize<ProjectGlobalVariableSchema>(bytes, _jsonOptions) ?? new ProjectGlobalVariableSchema();
    }

    private static OperatorFlowDto? DeserializeFlow(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize<OperatorFlowDto>(json, _jsonOptions)
            ?? throw new InvalidDataException("PMU007: authoritative project flow could not be deserialized.");
    }

    private static OperatorFlowDto CloneFlow(OperatorFlowDto flow)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(flow, _jsonOptions);
        return JsonSerializer.Deserialize<OperatorFlowDto>(bytes, _jsonOptions)
            ?? throw new InvalidOperationException("PMU007: flow patch could not be cloned.");
    }

    private static bool FlowsEqual(OperatorFlowDto? left, OperatorFlowDto? right)
    {
        if (left == null || right == null)
        {
            return left == null && right == null;
        }

        var normalizedLeft = CloneFlow(left);
        var normalizedRight = CloneFlow(right);
        normalizedLeft.Id = Guid.Empty;
        normalizedRight.Id = Guid.Empty;

        return string.Equals(
            JsonSerializer.Serialize(normalizedLeft, _jsonOptions),
            JsonSerializer.Serialize(normalizedRight, _jsonOptions),
            StringComparison.Ordinal);
    }

    private static StationUiProfile? CloneStationUiProfile(StationUiProfile? profile)
    {
        if (profile == null)
        {
            return null;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(profile.Normalize(), _jsonOptions);
        return JsonSerializer.Deserialize<StationUiProfile>(bytes, _jsonOptions);
    }

    private static bool StationUiProfilesEqual(StationUiProfile? left, StationUiProfile? right)
    {
        var normalizedLeft = left?.Normalize();
        if (normalizedLeft != null && !normalizedLeft.HasCustomConfiguration())
        {
            normalizedLeft = null;
        }

        var normalizedRight = right?.Normalize();
        if (normalizedRight != null && !normalizedRight.HasCustomConfiguration())
        {
            normalizedRight = null;
        }

        if (normalizedLeft == null || normalizedRight == null)
        {
            return normalizedLeft == null && normalizedRight == null;
        }

        return string.Equals(
            JsonSerializer.Serialize(normalizedLeft, _jsonOptions),
            JsonSerializer.Serialize(normalizedRight, _jsonOptions),
            StringComparison.Ordinal);
    }

    private static void RemapCalibrationAssetTargetNodeIds(
        ProjectAssetsDto? assets,
        IReadOnlyList<Guid> originalOperatorIds,
        IReadOnlyList<OperatorDto> remappedOperators)
    {
        if (assets == null || assets.CalibrationAssets.Count == 0 || originalOperatorIds.Count != remappedOperators.Count)
        {
            return;
        }

        var operatorIdMap = new Dictionary<Guid, Guid>();
        for (var i = 0; i < originalOperatorIds.Count; i++)
        {
            var oldId = originalOperatorIds[i];
            var newId = remappedOperators[i].Id;
            if (oldId != Guid.Empty && oldId != newId)
            {
                operatorIdMap[oldId] = newId;
            }
        }

        if (operatorIdMap.Count == 0)
        {
            return;
        }

        foreach (var calibrationAsset in assets.CalibrationAssets)
        {
            if (calibrationAsset.TargetNodeId is { } targetId &&
                operatorIdMap.TryGetValue(targetId, out var remappedTargetId))
            {
                calibrationAsset.TargetNodeId = remappedTargetId;
            }
        }
    }

    private async Task<ProjectAssetsDto> LoadProjectAssetsAsync(Guid projectId) =>
        _projectAssetStorage == null
            ? new ProjectAssetsDto()
            : await _projectAssetStorage.LoadAssetsAsync(projectId);

    public async Task<ProjectAssetStorageMetadata?> GetProjectAssetStorageMetadataUnderProjectAccessAsync(Guid projectId) =>
        _projectAssetStorage == null
            ? null
            : await _projectAssetStorage.LoadMetadataAsync(projectId);

    private static void ValidateCalibrationAssetPayload(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("PSV025: calibration asset payload must be a JSON object.");
        }

        if (!TryGetPropertyIgnoreCase(payload, "schemaVersion", out var schemaVersion) ||
            schemaVersion.ValueKind != JsonValueKind.Number ||
            schemaVersion.GetInt32() != 2)
        {
            throw new InvalidOperationException("PSV025: calibration asset payload must be CalibrationBundleV2.");
        }

        if (!TryGetPropertyIgnoreCase(payload, "quality", out var quality) ||
            quality.ValueKind != JsonValueKind.Object ||
            !TryGetPropertyIgnoreCase(quality, "accepted", out var accepted) ||
            accepted.ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException("PSV025: calibration asset payload must be accepted before formal save.");
        }
    }

    private static string NormalizeAssetId(string? raw, JsonElement payload)
    {
        var candidate = NormalizeOptional(raw) ?? ReadPayloadString(payload, "bundleId");
        return string.IsNullOrWhiteSpace(candidate)
            ? $"calibration-{Guid.NewGuid():N}"
            : candidate;
    }

    private static string? NormalizeOptional(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private static string? ReadPayloadString(JsonElement payload, string propertyName)
    {
        if (!TryGetPropertyIgnoreCase(payload, propertyName, out var value) ||
            value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return NormalizeOptional(value.GetString());
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private async Task<IReadOnlyList<ProjectDto>> MapProjectListWithAccessAsync(IEnumerable<Project> candidates)
    {
        var result = new List<ProjectDto>();
        foreach (var candidate in candidates)
        {
            try
            {
                if (ProjectSaveCoordinator.IsProjectHidden(candidate.Id))
                {
                    continue;
                }

                await using var access = await _saveCoordinator.AcquireProjectAccessAsync(candidate.Id);
                var current = await _projectRepository.GetByIdFreshAsync(candidate.Id);
                if (current != null)
                {
                    result.Add(MapToDto(current));
                }
            }
            catch (InvalidOperationException ex) when (IsProjectRecoveryRequired(ex))
            {
                _logger?.LogWarning(
                    ex,
                    "Skipping project {ProjectId} in project list because save recovery is required.",
                    candidate.Id);
            }
            catch (ProjectNotFoundException)
            {
                // An interrupted create remains opaque until deterministic rollback completes.
            }
        }

        return result;
    }

    private static bool IsProjectRecoveryRequired(InvalidOperationException ex) =>
        ex.Message.StartsWith("PSV001:", StringComparison.Ordinal);

    private OperatorFlowDto AdmitFlowForPersistence(OperatorFlowDto flow, string source)
    {
        var disabledOperators = flow.Operators
            .Where(operatorDto => OperatorExposureCatalog.IsDisabled(
                OperatorTypeAliasResolver.Resolve(operatorDto.Type)))
            .Select(operatorDto => OperatorTypeAliasResolver.Resolve(operatorDto.Type))
            .Distinct()
            .ToArray();
        if (disabledOperators.Length > 0)
        {
            throw new InvalidOperationException(
                "OPERATOR_EXPOSURE_DENIED: Disabled operators cannot be created, imported or persisted: " +
                string.Join(", ", disabledOperators));
        }

        // The admission gate is an AI-artifact boundary. Existing hand-authored
        // project flows continue through the established persistence validators;
        // AI-produced flows must never bypass the gate or run without it.
        if (!WorkflowArtifactAdmissionClassifier.IsAiArtifact(flow))
        {
            return flow;
        }

        if (_workflowArtifactAdmissionGate == null)
        {
            throw WorkflowArtifactAdmissionFailures.GateUnavailable(source);
        }

        var originalSnapshot = JsonSerializer.Serialize(flow, _jsonOptions);
        var admission = _workflowArtifactAdmissionGate.Inspect(flow, source, originalSnapshot);
        if (!admission.AllowedToPersist || admission.Flow == null)
        {
            throw new WorkflowArtifactAdmissionException(admission.Report);
        }

        return admission.Flow;
    }

    private ProjectDto MapToDto(Project project)
    {
        return new ProjectDto
        {
            Id = project.Id,
            Name = project.Name,
            Description = project.Description,
            Version = project.Version,
            PersistenceRevision = project.PersistenceRevision,
            CreatedAt = project.CreatedAt,
            ModifiedAt = project.ModifiedAt,
            LastOpenedAt = project.LastOpenedAt,
            GlobalSettings = new Dictionary<string, string>(project.GlobalSettings),
            GlobalVariables = project.GlobalVariables,
            StationUiProfile = project.GetStationUiProfile(),
            // 修复：添加 Flow 字段映射
            Flow = project.Flow != null ? MapFlowToDto(project.Flow) : null
        };
    }

    /// <summary>
    /// 将 OperatorFlow 实体映射为 DTO
    /// </summary>
    private OperatorFlowDto MapFlowToDto(OperatorFlow flow)
    {
        return new OperatorFlowDto
        {
            Id = flow.Id,
            Name = flow.Name,
            DecisionConfiguration = flow.DecisionConfiguration,
            Operators = flow.Operators.Select(MapOperatorToDto).ToList(),
            Connections = flow.Connections.Select(MapConnectionToDto).ToList()
        };
    }

    /// <summary>
    /// 将 Operator 实体映射为 DTO
    /// </summary>
    private OperatorDto MapOperatorToDto(Operator op)
    {
        return new OperatorDto
        {
            Id = op.Id,
            Name = op.Name,
            Type = OperatorTypeAliasResolver.Resolve(op.Type),
            Metadata = op.Metadata == null
                ? null
                : new Dictionary<string, object?>(op.Metadata, StringComparer.OrdinalIgnoreCase),
            X = op.Position.X,
            Y = op.Position.Y,
            InputPorts = op.InputPorts.Select(MapPortToDto).ToList(),
            OutputPorts = op.OutputPorts.Select(MapPortToDto).ToList(),
            Parameters = op.Parameters.Select(MapParameterToDto).ToList(),
            IsEnabled = op.IsEnabled,
            ExecutionStatus = op.ExecutionStatus,
            ExecutionTimeMs = op.ExecutionTimeMs,
            ErrorMessage = op.ErrorMessage
        };
    }

    /// <summary>
    /// 将 Port 值对象映射为 DTO
    /// </summary>
    private PortDto MapPortToDto(Port port)
    {
        return new PortDto
        {
            Id = port.Id,
            Name = port.Name,
            Direction = port.Direction,
            DataType = port.DataType,
            IsRequired = port.IsRequired
        };
    }

    /// <summary>
    /// 将 Parameter 值对象映射为 DTO
    /// </summary>
    private ParameterDto MapParameterToDto(Parameter param)
    {
        return new ParameterDto
        {
            Id = param.Id,
            Name = param.Name,
            DisplayName = param.DisplayName,
            Description = param.Description,
            DataType = param.DataType,
            Value = param.GetValue(),
            DefaultValue = param.DefaultValue,
            MinValue = param.MinValue,
            MaxValue = param.MaxValue,
            IsRequired = param.IsRequired,
            Options = param.Options
        };
    }

    /// <summary>
    /// 将 OperatorConnection 值对象映射为 DTO
    /// </summary>
    private OperatorConnectionDto MapConnectionToDto(OperatorConnection conn)
    {
        return new OperatorConnectionDto
        {
            Id = conn.Id,
            SourceOperatorId = conn.SourceOperatorId,
            SourcePortId = conn.SourcePortId,
            TargetOperatorId = conn.TargetOperatorId,
            TargetPortId = conn.TargetPortId
        };
    }

    private static readonly HashSet<string> LegacyPortNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "input",
        "output",
        "in",
        "out"
    };

    private bool MigrateFlowDto(OperatorFlowDto flowDto)
    {
        var changed = false;
        foreach (var opDto in flowDto.Operators)
        {
            var canonicalType = OperatorTypeAliasResolver.Resolve(opDto.Type);
            if (canonicalType != opDto.Type)
            {
                opDto.Type = canonicalType;
                changed = true;
            }

            var metadata = _operatorFactory.GetMetadata(opDto.Type);
            if (metadata == null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(opDto.Name))
            {
                opDto.Name = metadata.DisplayName;
                changed = true;
            }

            changed |= NormalizePorts(
                flowDto,
                opDto.Id,
                opDto.InputPorts,
                metadata.InputPorts,
                PortDirection.Input);
            changed |= opDto.Type == OperatorType.PixelStatistics
                ? NormalizePixelStatisticsOutputPorts(flowDto, opDto.Id, opDto.OutputPorts, metadata.OutputPorts)
                : NormalizePorts(
                    flowDto,
                    opDto.Id,
                    opDto.OutputPorts,
                    metadata.OutputPorts,
                    PortDirection.Output);
            changed |= CanonicalizeParameterAliases(opDto, metadata);
            changed |= NormalizeParameters(opDto.Parameters, metadata.Parameters);
        }

        changed |= MigratePixelStatisticsDecisionBinding(flowDto);
        ValidateConnectionPortReferences(flowDto);

        return changed;
    }

    private static bool NormalizePixelStatisticsOutputPorts(
        OperatorFlowDto flowDto,
        Guid operatorId,
        List<PortDto> ports,
        List<PortDefinition> metadataPorts)
    {
        EnsureMissingPortIdsCanBeMigrated(flowDto, operatorId, PortDirection.Output, ports);

        var used = new HashSet<PortDto>();
        var normalized = new List<PortDto>(Math.Max(ports.Count, metadataPorts.Count));
        var idChanges = new List<PortIdChange>();
        var changed = false;
        foreach (var definition in metadataPorts)
        {
            var port = ports.FirstOrDefault(candidate =>
                !used.Contains(candidate) &&
                candidate.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase));
            if (port == null)
            {
                port = new PortDto
                {
                    Id = Guid.NewGuid(),
                    Name = definition.Name,
                    Direction = PortDirection.Output,
                    DataType = definition.DataType,
                    IsRequired = false
                };
                changed = true;
            }
            else
            {
                used.Add(port);
                if (port.Id == Guid.Empty)
                {
                    var oldId = port.Id;
                    port.Id = Guid.NewGuid();
                    idChanges.Add(new PortIdChange(oldId, port.Id, port.Name));
                    changed = true;
                }
                if (!port.Name.Equals(definition.Name, StringComparison.Ordinal))
                {
                    port.Name = definition.Name;
                    changed = true;
                }
                if (port.DataType != definition.DataType)
                {
                    port.DataType = definition.DataType;
                    changed = true;
                }
                if (port.Direction != PortDirection.Output)
                {
                    port.Direction = PortDirection.Output;
                    changed = true;
                }
                if (port.IsRequired)
                {
                    port.IsRequired = false;
                    changed = true;
                }
            }

            normalized.Add(port);
        }

        foreach (var port in ports.Where(port => !used.Contains(port)))
        {
            normalized.Add(port);
        }

        if (!ports.SequenceEqual(normalized))
        {
            changed = true;
        }
        if (changed)
        {
            ports.Clear();
            ports.AddRange(normalized);
        }

        RewriteConnectionPortIds(flowDto, operatorId, PortDirection.Output, idChanges);

        return changed;
    }

    private static bool MigratePixelStatisticsDecisionBinding(OperatorFlowDto flowDto)
    {
        var binding = flowDto.DecisionConfiguration?.FinalDecisionBinding;
        if (binding == null || binding.DataType != DecisionValueType.Integer)
        {
            return false;
        }

        var source = flowDto.Operators.FirstOrDefault(op =>
            op.Id == binding.SourceOperatorId && op.Type == OperatorType.PixelStatistics);
        if (source == null)
        {
            return false;
        }

        var outputName = binding.SourceOutputPortId is { } outputPortId && outputPortId != Guid.Empty
            ? source.OutputPorts.FirstOrDefault(port => port.Id == outputPortId)?.Name
            : !string.IsNullOrWhiteSpace(binding.SourceOutputName)
                ? binding.SourceOutputName.Trim()
                : null;
        if (outputName is null ||
            !new[] { "Min", "Max", "Median" }.Contains(outputName, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        binding.DataType = DecisionValueType.Float;
        return true;
    }

    private bool CanonicalizeParameterAliases(OperatorDto opDto, OperatorMetadata metadata)
    {
        var aliases = metadata.ParameterConstraints
            .Where(constraint => !string.IsNullOrWhiteSpace(constraint.AliasFor))
            .ToArray();
        if (aliases.Length == 0)
        {
            return false;
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var explicitNames = new HashSet<string>(StringComparer.Ordinal);
        var aliasNames = aliases.Select(alias => alias.Parameter).ToHashSet(StringComparer.Ordinal);
        foreach (var parameter in opDto.Parameters)
        {
            values[parameter.Name] = parameter.Value;
            explicitNames.Add(parameter.Name);
        }

        var canonicalization = OperatorParameterConstraintEvaluator.Canonicalize(
            metadata,
            values,
            explicitNames);
        foreach (var diagnostic in canonicalization.Diagnostics)
        {
            _logger?.LogWarning(
                "Operator {OperatorType} parameter canonicalization: {Diagnostic}",
                opDto.Type,
                diagnostic.Message);
        }

        var changed = false;
        foreach (var canonicalName in aliases
                     .Select(alias => metadata.Parameters.FirstOrDefault(parameter =>
                         parameter.Name.Equals(alias.AliasFor, StringComparison.OrdinalIgnoreCase))?.Name ?? alias.AliasFor!)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!canonicalization.ExplicitValues.TryGetValue(canonicalName, out var canonicalValue))
            {
                continue;
            }

            var canonicalParameter = opDto.Parameters.FirstOrDefault(parameter =>
                parameter.Name.Equals(canonicalName, StringComparison.Ordinal));
            if (canonicalParameter == null)
            {
                canonicalParameter = AddParameter(opDto, canonicalName);
                changed = true;
            }

            if (!ParameterMetadataValueEquals(canonicalParameter.Value, canonicalValue))
            {
                canonicalParameter.Value = canonicalValue;
                changed = true;
            }
        }

        var removed = opDto.Parameters.RemoveAll(parameter => aliasNames.Contains(parameter.Name));
        return changed || removed > 0;
    }

    private static bool NormalizeProjectVariableOperatorNames(
        OperatorFlowDto flowDto,
        ProjectGlobalVariableSchema schema)
    {
        var variablesById = schema.Variables
            .Where(variable => variable.Id != Guid.Empty)
            .GroupBy(variable => variable.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var variablesByName = schema.Variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.Name))
            .GroupBy(variable => variable.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        if (variablesById.Count == 0)
        {
            return false;
        }

        var changed = false;
        foreach (var opDto in flowDto.Operators)
        {
            if (opDto.Type is not (OperatorType.VariableRead or OperatorType.VariableWrite or OperatorType.VariableIncrement))
            {
                continue;
            }

            if (!string.Equals(GetParameterString(opDto, "Scope"), "Project", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var variableIdParameter = GetParameter(opDto, "VariableId");
            var variableNameParameter = GetParameter(opDto, "VariableName");
            ProjectGlobalVariableDefinition? definition = null;
            var variableIdText = variableIdParameter?.Value?.ToString();
            var hasParsedVariableId = Guid.TryParse(variableIdText, out var variableId);
            if (hasParsedVariableId)
            {
                variablesById.TryGetValue(variableId, out definition);
            }

            var variableNameText = variableNameParameter?.Value?.ToString();
            ProjectGlobalVariableDefinition? definitionByName = null;
            if (!string.IsNullOrWhiteSpace(variableNameText))
            {
                variablesByName.TryGetValue(variableNameText, out definitionByName);
            }

            if (definition != null &&
                definitionByName != null &&
                definition.Id != definitionByName.Id)
            {
                continue;
            }

            if (definition == null && !hasParsedVariableId)
            {
                if (definitionByName == null)
                {
                    continue;
                }

                definition = definitionByName;
            }

            if (definition == null)
            {
                continue;
            }

            variableIdParameter ??= AddParameter(opDto, "VariableId");
            var currentId = variableIdParameter.Value?.ToString();
            var nextId = definition.Id.ToString("D");
            if (!string.Equals(currentId, nextId, StringComparison.OrdinalIgnoreCase))
            {
                variableIdParameter.Value = nextId;
                changed = true;
            }

            variableNameParameter ??= AddParameter(opDto, "VariableName");
            var currentName = variableNameParameter.Value?.ToString();
            if (string.Equals(currentName, definition.Name, StringComparison.Ordinal))
            {
                continue;
            }

            variableNameParameter.Value = definition.Name;
            changed = true;
        }

        return changed;
    }

    private static ParameterDto AddParameter(OperatorDto opDto, string name)
    {
        var parameter = new ParameterDto
        {
            Id = Guid.NewGuid(),
            Name = name,
            DisplayName = name,
            DataType = "string"
        };
        opDto.Parameters.Add(parameter);
        return parameter;
    }

    private static ParameterDto? GetParameter(OperatorDto opDto, string name)
    {
        return opDto.Parameters.FirstOrDefault(parameter =>
            string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static string? GetParameterString(OperatorDto opDto, string name)
    {
        return GetParameter(opDto, name)?.Value?.ToString();
    }

    private static bool NormalizePorts(
        OperatorFlowDto flowDto,
        Guid operatorId,
        List<PortDto> ports,
        List<PortDefinition> metadataPorts,
        PortDirection direction)
    {
        if (metadataPorts.Count == 0)
        {
            return false;
        }

        var changed = false;
        var idChanges = new List<PortIdChange>();
        var shouldRebuild = ports.Count == 0 ||
            (ports.Count == metadataPorts.Count &&
             ports.All(port => LegacyPortNames.Contains(port.Name) || port.Id == Guid.Empty));

        if (shouldRebuild)
        {
            if (ports.Count == 0)
            {
                EnsureUnlistedConnectedPortsCanBeMigrated(flowDto, operatorId, direction);
                foreach (var definition in metadataPorts)
                {
                    ports.Add(new PortDto
                    {
                        Id = Guid.NewGuid(),
                        Name = definition.Name,
                        Direction = direction,
                        DataType = definition.DataType,
                        IsRequired = direction == PortDirection.Input && definition.IsRequired
                    });
                }

                return true;
            }

            EnsureMissingPortIdsCanBeMigrated(flowDto, operatorId, direction, ports);
            for (var index = 0; index < metadataPorts.Count; index += 1)
            {
                var port = ports[index];
                var definition = metadataPorts[index];
                if (port.Id == Guid.Empty)
                {
                    var oldId = port.Id;
                    port.Id = Guid.NewGuid();
                    idChanges.Add(new PortIdChange(oldId, port.Id, definition.Name));
                }

                port.Name = definition.Name;
                port.Direction = direction;
                port.DataType = definition.DataType;
                port.IsRequired = direction == PortDirection.Input && definition.IsRequired;
            }

            RewriteConnectionPortIds(flowDto, operatorId, direction, idChanges);
            return true;
        }

        EnsureMissingPortIdsCanBeMigrated(flowDto, operatorId, direction, ports);
        var count = Math.Min(ports.Count, metadataPorts.Count);
        for (var index = 0; index < count; index += 1)
        {
            var port = ports[index];
            var definition = metadataPorts[index];

            if (port.Id == Guid.Empty)
            {
                var oldId = port.Id;
                port.Id = Guid.NewGuid();
                idChanges.Add(new PortIdChange(oldId, port.Id, definition.Name));
                changed = true;
            }

            if (LegacyPortNames.Contains(port.Name))
            {
                port.Name = definition.Name;
                changed = true;
            }

            if (port.DataType != definition.DataType)
            {
                port.DataType = definition.DataType;
                changed = true;
            }

            if (port.Direction != direction)
            {
                port.Direction = direction;
                changed = true;
            }

            if (direction == PortDirection.Input && port.IsRequired != definition.IsRequired)
            {
                port.IsRequired = definition.IsRequired;
                changed = true;
            }
        }

        RewriteConnectionPortIds(flowDto, operatorId, direction, idChanges);
        return changed;
    }

    private static void EnsureUnlistedConnectedPortsCanBeMigrated(
        OperatorFlowDto flowDto,
        Guid operatorId,
        PortDirection direction)
    {
        var connection = flowDto.Connections.FirstOrDefault(candidate =>
            direction == PortDirection.Input
                ? candidate.TargetOperatorId == operatorId
                : candidate.SourceOperatorId == operatorId);
        if (connection == null)
        {
            return;
        }

        var portId = direction == PortDirection.Input
            ? connection.TargetPortId
            : connection.SourcePortId;
        throw new InvalidOperationException(
            $"Cannot migrate {direction.ToString().ToLowerInvariant()} port ID '{portId}' " +
            $"for operator '{operatorId}': the historical port list is empty.");
    }

    private static void EnsureMissingPortIdsCanBeMigrated(
        OperatorFlowDto flowDto,
        Guid operatorId,
        PortDirection direction,
        IReadOnlyCollection<PortDto> ports)
    {
        if (ports.Count(port => port.Id == Guid.Empty) <= 1)
        {
            return;
        }

        var hasEmptyPortConnection = flowDto.Connections.Any(connection =>
            direction == PortDirection.Input
                ? connection.TargetOperatorId == operatorId && connection.TargetPortId == Guid.Empty
                : connection.SourceOperatorId == operatorId && connection.SourcePortId == Guid.Empty);
        if (hasEmptyPortConnection)
        {
            throw new InvalidOperationException(
                $"Cannot migrate empty {direction.ToString().ToLowerInvariant()} port ID for operator '{operatorId}': " +
                "the connection has multiple candidate ports.");
        }
    }

    private static void RewriteConnectionPortIds(
        OperatorFlowDto flowDto,
        Guid operatorId,
        PortDirection direction,
        IReadOnlyList<PortIdChange> idChanges)
    {
        foreach (var group in idChanges.GroupBy(change => change.OldId))
        {
            var matchingConnections = flowDto.Connections.Where(connection =>
                direction == PortDirection.Input
                    ? connection.TargetOperatorId == operatorId && connection.TargetPortId == group.Key
                    : connection.SourceOperatorId == operatorId && connection.SourcePortId == group.Key).ToArray();
            if (matchingConnections.Length == 0)
            {
                continue;
            }

            var candidates = group.ToArray();
            if (candidates.Length != 1)
            {
                var names = string.Join(", ", candidates.Select(candidate => candidate.Name));
                throw new InvalidOperationException(
                    $"Cannot migrate {direction.ToString().ToLowerInvariant()} port ID '{group.Key}' " +
                    $"for operator '{operatorId}': the connection is ambiguous between [{names}].");
            }

            foreach (var connection in matchingConnections)
            {
                if (direction == PortDirection.Input)
                {
                    connection.TargetPortId = candidates[0].NewId;
                }
                else
                {
                    connection.SourcePortId = candidates[0].NewId;
                }
            }
        }
    }

    private static void ValidateConnectionPortReferences(OperatorFlowDto flowDto)
    {
        var operators = flowDto.Operators.ToDictionary(op => op.Id);
        foreach (var connection in flowDto.Connections)
        {
            if (!operators.TryGetValue(connection.SourceOperatorId, out var source))
            {
                throw new InvalidOperationException(
                    $"Connection '{connection.Id}' references missing source operator '{connection.SourceOperatorId}'.");
            }

            if (!source.OutputPorts.Any(port => port.Id == connection.SourcePortId))
            {
                throw new InvalidOperationException(
                    $"Connection '{connection.Id}' references missing source port '{connection.SourcePortId}' " +
                    $"on operator '{connection.SourceOperatorId}'.");
            }

            if (!operators.TryGetValue(connection.TargetOperatorId, out var target))
            {
                throw new InvalidOperationException(
                    $"Connection '{connection.Id}' references missing target operator '{connection.TargetOperatorId}'.");
            }

            if (!target.InputPorts.Any(port => port.Id == connection.TargetPortId))
            {
                throw new InvalidOperationException(
                    $"Connection '{connection.Id}' references missing target port '{connection.TargetPortId}' " +
                    $"on operator '{connection.TargetOperatorId}'.");
            }
        }
    }

    private readonly record struct PortIdChange(Guid OldId, Guid NewId, string Name);

    private static bool NormalizeParameters(List<ParameterDto> parameters, List<ParameterDefinition> metadataParameters)
    {
        var changed = false;

        foreach (var definition in metadataParameters)
        {
            var parameter = parameters.FirstOrDefault(item =>
                string.Equals(item.Name, definition.Name, StringComparison.OrdinalIgnoreCase));

            if (parameter == null)
            {
                parameters.Add(new ParameterDto
                {
                    Id = Guid.NewGuid(),
                    Name = definition.Name,
                    DisplayName = definition.DisplayName,
                    Description = definition.Description,
                    DataType = definition.DataType,
                    Value = definition.DefaultValue,
                    DefaultValue = definition.DefaultValue,
                    MinValue = definition.MinValue,
                    MaxValue = definition.MaxValue,
                    IsRequired = definition.IsRequired,
                    Options = definition.Options
                });
                changed = true;
                continue;
            }

            if (parameter.Id == Guid.Empty)
            {
                parameter.Id = Guid.NewGuid();
                changed = true;
            }

            if (!string.Equals(parameter.Name, definition.Name, StringComparison.Ordinal))
            {
                parameter.Name = definition.Name;
                changed = true;
            }

            if (!string.Equals(parameter.DisplayName, definition.DisplayName, StringComparison.Ordinal))
            {
                parameter.DisplayName = definition.DisplayName;
                changed = true;
            }

            if (parameter.Description != definition.Description)
            {
                parameter.Description = definition.Description;
                changed = true;
            }

            if (!string.Equals(parameter.DataType, definition.DataType, StringComparison.OrdinalIgnoreCase))
            {
                parameter.DataType = definition.DataType;
                changed = true;
            }

            if (!ParameterMetadataValueEquals(parameter.DefaultValue, definition.DefaultValue))
            {
                parameter.DefaultValue = definition.DefaultValue;
                changed = true;
            }

            if (!ParameterMetadataValueEquals(parameter.MinValue, definition.MinValue))
            {
                parameter.MinValue = definition.MinValue;
                changed = true;
            }

            if (!ParameterMetadataValueEquals(parameter.MaxValue, definition.MaxValue))
            {
                parameter.MaxValue = definition.MaxValue;
                changed = true;
            }

            if (parameter.IsRequired != definition.IsRequired)
            {
                parameter.IsRequired = definition.IsRequired;
                changed = true;
            }

            if ((parameter.Options == null || parameter.Options.Count == 0) && definition.Options != null)
            {
                parameter.Options = definition.Options;
                changed = true;
            }
        }

        return changed;
    }

    private static bool ParameterMetadataValueEquals(object? current, object? expected)
    {
        if (current == null || expected == null)
        {
            return current == null && expected == null;
        }

        if (Equals(current, expected))
        {
            return true;
        }

        return JsonSerializer.Serialize(current, _jsonOptions) == JsonSerializer.Serialize(expected, _jsonOptions);
    }
}
