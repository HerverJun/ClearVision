// ApiEndpoints.cs
// API 端点配置

using System.Linq;
using System.Text.Json;
using ClearVision.Product.Application.Analysis;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Decisions;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Exceptions;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.ProjectVariables;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Core.ValueObjects;
using ClearVision.Product.Desktop.Handlers;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Infrastructure.AI;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenCvSharp;

namespace ClearVision.Product.Desktop.Endpoints;

/// <summary>
/// API 端点配置
/// </summary>
public static class ApiEndpoints
{
    private static readonly JsonSerializerOptions OptionalRequestJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapVisionApiEndpoints(this IEndpointRouteBuilder app)
    {
        // 健康检查
        app.MapGet("/api/health", () => Results.Ok(new { Status = "Healthy", Timestamp = DateTime.UtcNow }));

        // 工程相关端点
        MapProjectEndpoints(app);

        // 检测相关端点
        MapInspectionEndpoints(app);

        // 算子库端点
        MapOperatorEndpoints(app);

        // 【Phase 3】节点预览端点（复用调试缓存机制）
        app.MapPreviewNodeEndpoints();
        app.MapPreviewArtifactEndpoints();
        app.MapCalibrationDraftEndpoints();

        // 图像相关端点
        MapImageEndpoints(app);

        return app;
    }

    public class OperatorPreviewRequest
    {
        public Guid ProjectId { get; set; }
        public Guid SessionId { get; set; }
        public long? ExpectedProjectRevision { get; set; }
        public string? ConfirmationId { get; set; }
        public string? AuditId { get; set; }
        public string ImageBase64 { get; set; } = string.Empty;
        public Dictionary<string, object>? Parameters { get; set; }
    }

    public class OperatorParameterRecommendationRequest
    {
        public string ImageBase64 { get; set; } = string.Empty;
    }

    public class TemplateUpsertRequest
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Industry { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = new();
        public string? FlowJson { get; set; }
        public object? FlowData { get; set; }
    }

    public class ExportRuntimePackageRequest
    {
        public string? TargetRootDirectory { get; set; }

        public OperatorFlowDto? Flow { get; set; }

        public bool RegisterForStationDeployment { get; set; } = true;

        public StationUiProfile? StationUiProfile { get; set; }

        public long? ExpectedPersistenceRevision { get; set; }
    }

    public sealed class ProjectVariableValueWriteRequest
    {
        public object? Value { get; set; }

        public long? ExpectedVersion { get; set; }
    }

    public sealed class ProjectVariableResetRequest
    {
        public long? ExpectedVersion { get; set; }
    }

    public sealed class ProjectVariableResetAllRequest
    {
        public Dictionary<Guid, long>? ExpectedVersions { get; set; }
    }

    private static void MapProjectEndpoints(IEndpointRouteBuilder app)
    {
        // 获取工程列表
        app.MapGet("/api/projects", async ([FromServices] ProjectService service) =>
        {
            var projects = await service.GetAllAsync();
            return Results.Ok(projects);
        });

        // 获取最近打开的工程
        app.MapGet("/api/projects/recent", async ([FromServices] ProjectService service, int count = 10) =>
        {
            var projects = await service.GetRecentlyOpenedAsync(count);
            return Results.Ok(projects);
        });

        // 搜索工程
        app.MapGet("/api/projects/search", async ([FromServices] ProjectService service, string keyword) =>
        {
            var projects = await service.SearchAsync(keyword);
            return Results.Ok(projects);
        });

        // 获取工程详情
        app.MapGet("/api/projects/{id:guid}", async (Guid id, [FromServices] ProjectService service) =>
        {
            try
            {
                var project = await service.GetByIdAsync(id);
                return project != null ? Results.Ok(project) : ApiErrorResults.NotFound("ProjectNotFound", "未找到指定工程。");
            }
            catch (Exception ex)
            {
                return ex is ProjectNotFoundException
                    ? ApiErrorResults.NotFound("ProjectNotFound", "未找到指定工程。")
                    : ToBadRequest(ex);
            }
        });

        // 创建工程
        app.MapPost("/api/projects", async (CreateProjectRequest request, [FromServices] ProjectService service) =>
        {
            try
            {
                var project = await service.CreateAsync(request);
                return Results.Created($"/api/projects/{project.Id}", project);
            }
            catch (Exception ex)
            {
                if (TryParseStableError(ex.Message, out var code, out var message))
                {
                    if (string.Equals(code, "PSV027", StringComparison.Ordinal))
                    {
                        return ApiErrorResults.Conflict(code, message);
                    }

                    if (code.StartsWith("GV", StringComparison.Ordinal) ||
                        code.StartsWith("PMU", StringComparison.Ordinal))
                    {
                        return ApiErrorResults.Unprocessable(code, message);
                    }
                }

                return ApiErrorResults.InternalServerError("ProjectCreateFailed", "创建工程失败。");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        // 更新工程
        app.MapPut("/api/projects/{id:guid}", async (
            Guid id,
            UpdateProjectRequest request,
            [FromServices] ProjectService service) =>
        {
            try
            {
                var project = await service.UpdateAsync(id, request);
                return Results.Ok(project);
            }
            catch (Exception ex)
            {
                return ToProjectMutationFailure(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        // 组合原子保存工程（含名称/描述/流程/全局变量/工站界面配置）
        app.MapPut("/api/projects/{id:guid}/bundle", async (
            Guid id,
            SaveProjectBundleRequest request,
            [FromServices] ProjectService service,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var project = await service.SaveProjectBundleAsync(id, request, cancellationToken);
                return Results.Ok(project);
            }
            catch (Exception ex)
            {
                return ToProjectMutationFailure(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        // 克隆工程
        app.MapPost("/api/projects/{id:guid}/clone", async (
            Guid id,
            CloneProjectRequest request,
            [FromServices] ProjectService service,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var cloned = await service.CloneProjectAsync(id, request, cancellationToken);
                return Results.Created($"/api/projects/{cloned.Id}", cloned);
            }
            catch (Exception ex)
            {
                return ToProjectMutationFailure(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        // 删除工程
        app.MapDelete("/api/projects/{id:guid}", async (
            Guid id,
            [FromServices] ProjectService service,
            [FromServices] IInspectionRuntimeCoordinator runtimeCoordinator) =>
        {
            await using var mutationLease = await runtimeCoordinator.TryAcquireMutationLeaseAsync(id, "project-delete", CancellationToken.None);
            if (mutationLease == null)
            {
                return ApiErrorResults.Conflict("GV031", "Project is currently running.");
            }

            try
            {
                await service.DeleteAsync(id);
                return Results.NoContent();
            }
            catch (Exception ex)
            {
                return ex is ProjectNotFoundException
                    ? ApiErrorResults.NotFound("ProjectNotFound", "未找到指定工程。")
                    : ToBadRequest(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        // 更新流程
        app.MapPut("/api/projects/{id:guid}/flow", async (
            Guid id,
            UpdateFlowRequest request,
            [FromServices] ProjectService service) =>
        {
            try
            {
                // 使用 ProjectService 处理更新，它现在使用文件存储
                // 这种方式完全绕过了 EF Core 的复杂状态管理和 Table Splitting 问题
                var project = await service.UpdateFlowAsync(id, request);

                return Results.Ok(new
                {
                    Message = "流程已更新 (File Based)",
                    OperatorCount = request.Operators.Count,
                    ConnectionCount = request.Connections.Count,
                    ProjectId = project.Id,
                    PersistenceRevision = project.PersistenceRevision,
                    Flow = project.Flow,
                    GlobalVariables = project.GlobalVariables
                });
            }
            catch (Exception ex)
            {
                // 日志已由全局异常中间件记录
                return ToProjectMutationFailure(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapGet("/api/projects/{id:guid}/global-variables", async (
            Guid id,
            [FromServices] ProjectService service,
            IServiceProvider serviceProvider) =>
        {
            try
            {
                await using var projectAccess = await AcquireProjectAccessAsync(serviceProvider, id);
                var project = await service.GetByIdUnderProjectAccessAsync(id);
                return project != null ? Results.Ok(project.GlobalVariables) : Results.NotFound();
            }
            catch (Exception ex)
            {
                return ex is ProjectNotFoundException ? Results.NotFound() : ToBadRequest(ex);
            }
        });

        app.MapPut("/api/projects/{id:guid}/global-variables", async (
            Guid id,
            UpdateProjectGlobalVariablesRequest request,
            [FromServices] ProjectService service) =>
        {
            try
            {
                var saved = await service.UpdateGlobalVariablesAsync(id, request);
                return Results.Ok(saved);
            }
            catch (Exception ex)
            {
                return ToProjectMutationFailure(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapGet("/api/projects/{id:guid}/global-variable-values", async (
            Guid id,
            [FromServices] ProjectService service,
            [FromServices] ProjectVariableSessionRegistry sessions,
            IServiceProvider serviceProvider) =>
        {
            try
            {
                await using var projectAccess = await AcquireProjectAccessAsync(serviceProvider, id);
                var project = await service.GetByIdUnderProjectAccessAsync(id);
                if (project == null)
                {
                    return Results.NotFound();
                }

                var session = sessions.GetOrCreate(project);
                return Results.Ok(ToProjectVariableValueDtos(project.GlobalVariables, session));
            }
            catch (Exception ex)
            {
                return ToBadRequest(ex);
            }
        });

        app.MapPut("/api/projects/{id:guid}/global-variable-values/{variableId:guid}", async (
            Guid id,
            Guid variableId,
            ProjectVariableValueWriteRequest request,
            [FromServices] ProjectService service,
            [FromServices] ProjectVariableSessionRegistry sessions,
            [FromServices] IInspectionRuntimeCoordinator runtimeCoordinator,
            IServiceProvider serviceProvider) =>
        {
            await using var mutationLease = await runtimeCoordinator.TryAcquireMutationLeaseAsync(id, "global-variable-manual-write", CancellationToken.None);
            if (mutationLease == null)
            {
                return Results.Conflict(new { Code = "GV031", Error = "Project is currently running." });
            }

            try
            {
                await using var projectAccess = await AcquireProjectAccessAsync(serviceProvider, id);
                var project = await service.GetByIdUnderProjectAccessAsync(id);
                if (project == null)
                {
                    return Results.NotFound();
                }

                var session = sessions.GetOrCreate(project);
                if (!session.TryGetDefinition(variableId, out var definition))
                {
                    return Results.NotFound(new { Error = "Variable not found." });
                }

                if (!definition.ManualWriteAllowed)
                {
                    return Results.BadRequest(new { Code = "GV030", Error = "Manual write is not allowed for this variable." });
                }

                if (!sessions.TryMutateAndPersist(
                        id,
                        project.GlobalVariables,
                        candidate => candidate.SetValue(variableId, request.Value, ProjectVariableUpdatedBy.StudioManual),
                        request.ExpectedVersion.HasValue
                            ? new Dictionary<Guid, long> { [variableId] = request.ExpectedVersion.Value }
                            : null,
                        out var updatedSession,
                        out var error))
                {
                    return ToProjectVariableMutationFailure(error);
                }

                return Results.Ok(ToProjectVariableValueDtos(project.GlobalVariables, updatedSession));
            }
            catch (Exception ex)
            {
                return ToBadRequest(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapPost("/api/projects/{id:guid}/global-variable-values/reset", async (
            Guid id,
            [FromServices] ProjectService service,
            [FromServices] ProjectVariableSessionRegistry sessions,
            [FromServices] IInspectionRuntimeCoordinator runtimeCoordinator,
            IServiceProvider serviceProvider,
            HttpContext context) =>
        {
            await using var mutationLease = await runtimeCoordinator.TryAcquireMutationLeaseAsync(id, "global-variable-reset-all", CancellationToken.None);
            if (mutationLease == null)
            {
                return Results.Conflict(new { Code = "GV031", Error = "Project is currently running." });
            }

            try
            {
                await using var projectAccess = await AcquireProjectAccessAsync(serviceProvider, id);
                var project = await service.GetByIdUnderProjectAccessAsync(id);
                if (project == null)
                {
                    return Results.NotFound();
                }

                var blockedVariable = project.GlobalVariables.Variables.FirstOrDefault(variable => !variable.ManualWriteAllowed);
                if (blockedVariable != null)
                {
                    return Results.BadRequest(new
                    {
                        Code = "GV030",
                        Error = "Manual reset is not allowed for one or more variables.",
                        blockedVariable.Id,
                        blockedVariable.Name
                    });
                }

                var request = await ReadOptionalJsonBodyAsync<ProjectVariableResetAllRequest>(context);
                if (!sessions.TryMutateAndPersist(
                        id,
                        project.GlobalVariables,
                        candidate => candidate.ResetAll(ProjectVariableUpdatedBy.Reset),
                        request?.ExpectedVersions?.Count > 0 ? request.ExpectedVersions : null,
                        out var updatedSession,
                        out var error))
                {
                    return ToProjectVariableMutationFailure(error);
                }

                return Results.Ok(ToProjectVariableValueDtos(project.GlobalVariables, updatedSession));
            }
            catch (Exception ex)
            {
                return ToBadRequest(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapPost("/api/projects/{id:guid}/global-variable-values/{variableId:guid}/reset", async (
            Guid id,
            Guid variableId,
            [FromServices] ProjectService service,
            [FromServices] ProjectVariableSessionRegistry sessions,
            [FromServices] IInspectionRuntimeCoordinator runtimeCoordinator,
            IServiceProvider serviceProvider,
            HttpContext context) =>
        {
            await using var mutationLease = await runtimeCoordinator.TryAcquireMutationLeaseAsync(id, "global-variable-reset-one", CancellationToken.None);
            if (mutationLease == null)
            {
                return Results.Conflict(new { Code = "GV031", Error = "Project is currently running." });
            }

            try
            {
                await using var projectAccess = await AcquireProjectAccessAsync(serviceProvider, id);
                var project = await service.GetByIdUnderProjectAccessAsync(id);
                if (project == null)
                {
                    return Results.NotFound();
                }

                var session = sessions.GetOrCreate(project);
                if (!session.TryGetDefinition(variableId, out var definition))
                {
                    return Results.NotFound(new { Error = "Variable not found." });
                }

                if (!definition.ManualWriteAllowed)
                {
                    return Results.BadRequest(new { Code = "GV030", Error = "Manual reset is not allowed for this variable." });
                }

                var request = await ReadOptionalJsonBodyAsync<ProjectVariableResetRequest>(context);
                if (!sessions.TryMutateAndPersist(
                        id,
                        project.GlobalVariables,
                        candidate => candidate.Reset(variableId, ProjectVariableUpdatedBy.Reset),
                        request?.ExpectedVersion.HasValue == true
                            ? new Dictionary<Guid, long> { [variableId] = request.ExpectedVersion.Value }
                            : null,
                        out var updatedSession,
                        out var error))
                {
                    return ToProjectVariableMutationFailure(error);
                }

                return Results.Ok(ToProjectVariableValueDtos(project.GlobalVariables, updatedSession));
            }
            catch (Exception ex)
            {
                return ToBadRequest(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapPost("/api/projects/{id:guid}/runtime-package/export", async (
            Guid id,
            ExportRuntimePackageRequest? request,
            [FromServices] ProjectService service,
            [FromServices] RuntimePackageExporter exporter,
            [FromServices] StationPackageStore packageStore,
            [FromServices] IInspectionRuntimeCoordinator runtimeCoordinator,
            IServiceProvider serviceProvider,
            CancellationToken cancellationToken) =>
        {
            try
            {
                if (request?.Flow != null)
                {
                    return ApiErrorResults.BadRequest(
                        "UnsavedFlowExportNotAllowed",
                        "导出运行包必须基于已保存工程，不允许通过未保存流程草稿旁路覆盖。");
                }

                if (request?.ExpectedPersistenceRevision == null || request.ExpectedPersistenceRevision.Value < 0)
                {
                    return ApiErrorResults.BadRequest(
                        "ExpectedPersistenceRevisionRequired",
                        "导出运行包必须提供 expectedPersistenceRevision。");
                }

                await using var mutationLease = await runtimeCoordinator.TryAcquireMutationLeaseAsync(id, "runtime-package-export", cancellationToken);
                if (mutationLease == null)
                {
                    return ApiErrorResults.Conflict("GV031", "Project is currently running.");
                }

                await using var projectAccess = await AcquireProjectAccessAsync(serviceProvider, id, cancellationToken);
                var project = projectAccess == null
                    ? await service.GetByIdAsync(id)
                    : await service.GetByIdUnderProjectAccessAsync(id);
                if (project == null)
                {
                    return ApiErrorResults.NotFound("ProjectNotFound", "未找到指定工程。");
                }

                if (request.ExpectedPersistenceRevision.Value != project.PersistenceRevision)
                {
                    return ApiErrorResults.Conflict(
                        "PSV011",
                        "Project was updated by another save. Refresh and retry.",
                        new
                        {
                            expectedPersistenceRevision = request.ExpectedPersistenceRevision.Value,
                            currentPersistenceRevision = project.PersistenceRevision
                        });
                }

                var configService = serviceProvider.GetService<IConfigurationService>();
                RuntimeConfig? runtimeConfig = null;
                StorageConfig? storageConfig = null;
                if (configService != null)
                {
                    var configRead = await configService.ReadAsync(cancellationToken);
                    runtimeConfig = configRead.Config?.Runtime;
                    storageConfig = configRead.Config?.Storage;
                }

                var effectiveUiProfile = request.StationUiProfile ?? project.StationUiProfile;
                var assetStorageMetadata = await service.GetProjectAssetStorageMetadataUnderProjectAccessAsync(id);
                var exportResult = await exporter.ExportAsync(
                    new RuntimePackageExportRequest
                    {
                        Project = project,
                        TargetRootDirectory = request.TargetRootDirectory,
                        ProjectAssetStorageMetadata = assetStorageMetadata,
                        RequireProjectAssetStorageMetadata = ProjectAssetJson.HasAssets(project.Assets),
                        StationUiProfile = effectiveUiProfile,
                        RuntimeConfig = runtimeConfig,
                        StorageConfig = storageConfig
                    },
                    cancellationToken);
                StationPackageManifestDto? stationPackage = null;
                if (request.RegisterForStationDeployment)
                {
                    stationPackage = await packageStore.ImportRuntimePackageAsync(
                        exportResult.PackageRootPath,
                        exportResult.Manifest.CreatedBy,
                        cancellationToken);
                }

                return Results.Ok(new
                {
                    exportResult.PackageRootPath,
                    PackageId = exportResult.Manifest.PackageId,
                    PackageName = exportResult.Manifest.PackageName,
                    PackageVersion = exportResult.Manifest.PackageVersion,
                    FlowHash = exportResult.Manifest.FlowHash,
                    RegisteredForStationDeployment = stationPackage != null,
                    StationPackageId = stationPackage?.PackageId,
                    StationPackage = stationPackage,
                    StationUiPreset = effectiveUiProfile?.HasCustomConfiguration() == true
                        ? effectiveUiProfile.Normalize().Preset.ToString()
                        : null,
                    exportResult.ValidationReport,
                    exportResult.ReadmePath
                });
            }
            catch (RuntimePackageException ex)
            {
                return ApiErrorResults.BadRequest(
                    "RuntimePackageExportFailed",
                    ex.Message,
                    new { validation = ex.ValidationResult });
            }
            catch (Exception ex)
            {
                return ToBadRequest(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);
    }

    internal static void MapDecisionConfigurationEndpoints(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/inspection/decision-configuration/validate", (OperatorFlowDto request) =>
        {
            try
            {
                var flow = BuildDecisionValidationFlow(request);
                var issues = FinalDecisionResolver.Validate(flow);
                var candidates = FinalDecisionConfigurationCatalog.GetEligibleOutputs(flow);
                return Results.Ok(new
                {
                    IsValid = issues.Count == 0,
                    Issues = issues,
                    EligibleOutputs = candidates
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        });
    }

    private static void MapInspectionEndpoints(IEndpointRouteBuilder app)
    {
        MapDecisionConfigurationEndpoints(app);

        // 执行检测
        app.MapPost("/api/inspection/execute", async (
            ExecuteInspectionRequest request,
            HttpContext context,
            Core.Services.IInspectionService service,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var authority = BuildExecutionRequestAuthority(
                    context,
                    request.ExpectedProjectRevision,
                    request.ConfirmationId,
                    request.AuditId);
                if (!string.IsNullOrEmpty(request.ImageBase64))
                {
                    if (!ImagePayloadDecoder.TryDecodeBytes(request.ImageBase64, "ImageBase64", out var imageData, out var decodeError, out var statusCode))
                    {
                        return ImagePayloadDecoder.ToErrorResult(decodeError, statusCode);
                    }

                    var result = await service.ExecuteSingleAsync(
                        request.ProjectId,
                        imageData,
                        request.FlowData?.ToEntity(),
                        authority,
                        cancellationToken);
                    return Results.Ok(ToInspectionExecutionResponse(result));
                }
                else if (!string.IsNullOrEmpty(request.CameraId))
                {
                    var result = await service.ExecuteSingleAsync(
                        request.ProjectId,
                        request.CameraId,
                        request.FlowData?.ToEntity(),
                        authority,
                        cancellationToken);
                    return Results.Ok(ToInspectionExecutionResponse(result));
                }
                else
                {
                    // 【关键修复】如果前端提供了流程数据，则转换并使用
                    // 这确保前端编辑的参数值能正确传递到后端执行
                    OperatorFlow? flow = request.FlowData?.ToEntity();
                    // 前端流程数据已通过日志中间件记录

                    var result = await service.ExecuteSingleAsync(
                        request.ProjectId,
                        (byte[])null!,
                        flow,
                        authority,
                        cancellationToken);
                    return Results.Ok(ToInspectionExecutionResponse(result));
                }
            }
            catch (ExecutionAdmissionService.ExecutionAdmissionRejectedException ex)
            {
                return ToAdmissionFailure(ex.Admission);
            }
            catch (InvalidOperationException ex)
            {
                if (TryParseStableError(ex.Message, out var code, out var message))
                {
                    if (code.StartsWith("WORKFLOW_ARTIFACT_", StringComparison.OrdinalIgnoreCase))
                    {
                        return Results.Conflict(new { Code = code, Error = message });
                    }

                    return Results.BadRequest(new { Code = code, Error = message });
                }

                return Results.Conflict(new { Error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        });

        // 获取检测历史
        app.MapGet("/api/inspection/history/{projectId:guid}", async (
        Guid projectId,
        [FromServices] Core.Services.IInspectionService service,
        DateTime? startTime,
        DateTime? endTime,
        string? status,
        string? defectType,
        string? flowVersionHash,
        int pageIndex = 0,
        int pageSize = 20) =>
        {
            var results = await service.GetInspectionHistoryAsync(projectId, startTime, endTime, status, defectType, pageIndex, pageSize, flowVersionHash);
            return Results.Ok(ToInspectionHistoryListResponse(results));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/history/{projectId:guid}/compare", async (
        Guid projectId,
        Guid? leftId,
        Guid? rightId,
        [FromServices] Core.Services.IInspectionService service) =>
        {
            if (!leftId.HasValue || !rightId.HasValue || leftId.Value == Guid.Empty || rightId.Value == Guid.Empty)
            {
                return Results.BadRequest(new { Error = "leftId and rightId are required." });
            }

            var comparison = await service.CompareInspectionHistoryAsync(projectId, leftId.Value, rightId.Value);
            return comparison == null
                ? Results.NotFound(new { Error = "Inspection history comparison result was not found." })
                : Results.Ok(ToInspectionHistoryComparisonResponse(comparison));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/history/{projectId:guid}/{resultId:guid}", async (
        Guid projectId,
        Guid resultId,
        [FromServices] Core.Services.IInspectionService service,
        [FromServices] IInspectionEvidenceManifestService evidenceService) =>
        {
            var result = await service.GetInspectionHistoryDetailAsync(projectId, resultId);
            if (result == null)
            {
                return Results.NotFound(new { Error = "Inspection history result was not found." });
            }

            var evidenceSummary = await evidenceService.GetSummaryAsync(result);
            return Results.Ok(ToInspectionHistoryDetailResponse(result, evidenceSummary));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/history/{projectId:guid}/{resultId:guid}/evidence/manifest", async (
        Guid projectId,
        Guid resultId,
        [FromServices] IInspectionEvidenceManifestService evidenceService) =>
        {
            var manifest = await evidenceService.GetManifestAsync(projectId, resultId);
            return string.Equals(manifest.ErrorCode, "InspectionResultNotFound", StringComparison.Ordinal)
                ? Results.NotFound(new { manifest.ErrorCode, manifest.Message })
                : Results.Ok(ToInspectionEvidenceManifestResponse(manifest));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/history/{projectId:guid}/{resultId:guid}/evidence/export", async (
        Guid projectId,
        Guid resultId,
        HttpContext httpContext,
        [FromServices] IInspectionEvidenceManifestService evidenceService) =>
        {
            var export = await evidenceService.ExportAsync(projectId, resultId);
            if (!export.Success)
            {
                if (string.Equals(export.ErrorCode, "InspectionResultNotFound", StringComparison.Ordinal))
                {
                    return Results.NotFound(new { export.ErrorCode, export.Message });
                }

                var statusCode = string.Equals(export.ErrorCode, "EvidenceExportTooLarge", StringComparison.Ordinal)
                    ? StatusCodes.Status413PayloadTooLarge
                    : StatusCodes.Status409Conflict;
                return Results.Json(new
                {
                    export.Status,
                    export.ErrorCode,
                    export.Message,
                    export.TotalBytes
                }, statusCode: statusCode);
            }

            if (!string.IsNullOrWhiteSpace(export.Sha256))
            {
                httpContext.Response.Headers["X-Evidence-Export-Sha256"] = export.Sha256;
            }

            return Results.File(export.Content, export.ContentType, export.FileName);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/history/{projectId:guid}/{resultId:guid}/previous-success", async (
        Guid projectId,
        Guid resultId,
        [FromServices] Core.Services.IInspectionService service,
        int limit = 50) =>
        {
            var reference = await service.FindPreviousSuccessfulInspectionAsync(projectId, resultId, limit <= 0 ? 50 : limit);
            return reference == null
                ? Results.NotFound(new { Error = "Inspection history result was not found." })
                : Results.Ok(ToInspectionPreviousSuccessResponse(reference));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        // 获取统计信息
        app.MapGet("/api/inspection/statistics/{projectId:guid}", async (
        Guid projectId,
        Core.Services.IInspectionService service,
        DateTime? startTime,
        DateTime? endTime,
        string? status,
        string? defectType) =>
        {
            var statistics = await service.GetStatisticsAsync(projectId, startTime, endTime, status, defectType);
            return Results.Ok(statistics);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        // 【第二优先级】启动实时检测
        MapRealtimeInspectionStartEndpoint(app);

        // 【第二优先级】停止实时检测（产线操作员亦需可随时停止正在运行的连续检测）
        app.MapPost("/api/inspection/realtime/stop", async (
            StopRealtimeInspectionRequest request,
            Core.Services.IInspectionService service) =>
        {
            try
            {
                await service.StopRealtimeInspectionAsync(request.ProjectId);
                return Results.Ok(new
                {
                    Message = "实时检测已停止",
                    ProjectId = request.ProjectId
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAuthenticated);
    }

    private static object ToProjectVariableValueDtos(
        ProjectGlobalVariableSchema schema,
        IProjectVariableSession session)
    {
        var definitionsById = schema.Variables.ToDictionary(variable => variable.Id);
        return session.GetSnapshots().Select(snapshot =>
        {
            definitionsById.TryGetValue(snapshot.VariableId, out var definition);
            return new
            {
                snapshot.VariableId,
                Name = definition?.Name ?? string.Empty,
                DisplayName = definition?.DisplayName ?? definition?.Name ?? string.Empty,
                ValueType = definition?.ValueType.ToString() ?? string.Empty,
                Value = ToProjectVariableApiValue(definition, snapshot.Value),
                snapshot.Version,
                snapshot.UpdatedAtUtc,
                UpdatedBy = snapshot.UpdatedBy.ToString(),
                snapshot.RunId,
                snapshot.OperatorId,
                ManualWriteAllowed = definition?.ManualWriteAllowed ?? false,
                IncludeInResultMetadata = definition?.IncludeInResultMetadata ?? false
            };
        }).ToList();
    }

    private static object? ToProjectVariableApiValue(
        ProjectGlobalVariableDefinition? definition,
        System.Text.Json.JsonElement value)
    {
        if (definition?.ValueType == ProjectGlobalVariableValueType.Int64)
        {
            return value.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Number when value.TryGetInt64(out var longValue) => longValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
                System.Text.Json.JsonValueKind.String => value.GetString(),
                _ => ProjectVariableValueConverter.ToObject(value)?.ToString()
            };
        }

        return ProjectVariableValueConverter.ToObject(value);
    }

    private static IResult ToBadRequest(Exception ex)
    {
        return TryParseStableError(ex.Message, out var code, out var message)
            ? ApiErrorResults.BadRequest(code, message)
            : ApiErrorResults.BadRequest("BadRequest", ex.Message);
    }

    private static IResult ToProjectMutationFailure(Exception ex)
    {
        if (ex is ProjectNotFoundException)
        {
            return ApiErrorResults.NotFound("ProjectNotFound", "未找到指定工程。");
        }

        if (TryParseStableError(ex.Message, out var code, out var message))
        {
            if (string.Equals(code, "PSV011", StringComparison.Ordinal) ||
                string.Equals(code, "PMU001", StringComparison.Ordinal))
            {
                return ApiErrorResults.Conflict(
                    string.Equals(code, "PMU001", StringComparison.Ordinal) ? "GV031" : code,
                    string.Equals(code, "PSV011", StringComparison.Ordinal)
                        ? "Project was updated by another save. Refresh and retry."
                        : "Project is currently running.",
                    new { detail = message });
            }

            if (code.StartsWith("GV", StringComparison.Ordinal) ||
                code.StartsWith("PMU", StringComparison.Ordinal))
            {
                return ApiErrorResults.Unprocessable(code, message);
            }

            return ApiErrorResults.BadRequest(code, message);
        }

        return ApiErrorResults.BadRequest("ProjectMutationFailed", ex.Message);
    }

    private static IResult ToProjectVariableMutationFailure(string? error)
    {
        if (TryParseStableError(error, out var code, out var message))
        {
            return code == "GV025"
                ? ApiErrorResults.Conflict(code, message)
                : ApiErrorResults.BadRequest(code, message);
        }

        return ApiErrorResults.BadRequest("GV032", error ?? "Project variable mutation failed.");
    }

    private static async ValueTask<ProjectAccessLease?> AcquireProjectAccessAsync(
        IServiceProvider serviceProvider,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var coordinator = serviceProvider.GetService<ProjectSaveCoordinator>();
        return coordinator == null
            ? null
            : await coordinator.AcquireProjectAccessAsync(projectId, cancellationToken);
    }

    private static async ValueTask<T?> ReadOptionalJsonBodyAsync<T>(HttpContext context)
        where T : class
    {
        using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
        var body = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        return JsonSerializer.Deserialize<T>(body, OptionalRequestJsonOptions);
    }

    internal static bool TryParseStableError(string? message, out string code, out string error)
    {
        code = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var separatorIndex = message.IndexOf(':', StringComparison.Ordinal);
        var candidateCode = separatorIndex > 0 ? message[..separatorIndex] : message;
        if (!candidateCode.StartsWith("GV", StringComparison.OrdinalIgnoreCase) &&
            !candidateCode.StartsWith("PSV", StringComparison.OrdinalIgnoreCase) &&
            !candidateCode.StartsWith("PMU", StringComparison.OrdinalIgnoreCase) &&
            !candidateCode.StartsWith("ADMISSION", StringComparison.OrdinalIgnoreCase) &&
            !candidateCode.StartsWith("WORKFLOW_ARTIFACT_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        code = candidateCode;
        error = separatorIndex >= 0
            ? message[(separatorIndex + 1)..].TrimStart()
            : message;
        return true;
    }

    internal static IReadOnlyList<OperatorMetadata> GetOperatorEndpointMetadata(
        IEnumerable<OperatorMetadata> metadata,
        bool includeCompatibility)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        return metadata
            .Where(item => includeCompatibility || !item.DefaultHidden)
            .OrderBy(item => OperatorCategoryCatalog.GetOrder(item.CategoryId))
            .ThenBy(item => item.DisplayName, StringComparer.Ordinal)
            .ToList();
    }

    private static void MapOperatorEndpoints(IEndpointRouteBuilder app)
    {
        // 获取算子库
        app.MapGet("/api/operators/library", (IOperatorFactory factory, bool? includeCompatibility) =>
        {
            var metadata = GetOperatorEndpointMetadata(
                factory.GetAllMetadata(),
                includeCompatibility == true);
            return Results.Ok(metadata);
        });

        // 获取支持的算子类型
        app.MapGet("/api/operators/types", (IOperatorFactory factory, bool? includeCompatibility) =>
        {
            var types = GetOperatorEndpointMetadata(
                    factory.GetAllMetadata(),
                    includeCompatibility == true)
                .Select(item => item.Type);
            return Results.Ok(types);
        });

        // 获取算子元数据
        app.MapGet("/api/operators/{type}/metadata", (Core.Enums.OperatorType type, IOperatorFactory factory) =>
        {
            if (!OperatorExposureCatalog.IsProductVisible(type))
            {
                return Results.NotFound();
            }

            var metadata = factory.GetMetadata(type);
            return metadata != null ? Results.Ok(metadata) : Results.NotFound();
        });

        // 获取流程模板列表
        app.MapGet("/api/templates", async (
            IFlowTemplateService templateService,
            string? industry,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var templates = await templateService.GetTemplatesAsync(industry, cancellationToken);
                return Results.Ok(templates);
            }
            catch (FlowTemplateStoreException ex)
            {
                return BuildFlowTemplateStoreError(ex);
            }
        });

        // 获取单个流程模板详情
        app.MapGet("/api/templates/{id:guid}", async (
            Guid id,
            IFlowTemplateService templateService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var template = await templateService.GetTemplateAsync(id, cancellationToken);
                return template != null ? Results.Ok(template) : Results.NotFound();
            }
            catch (FlowTemplateStoreException ex)
            {
                return BuildFlowTemplateStoreError(ex);
            }
        });

        // 创建流程模板
        app.MapPost("/api/templates", async (
            TemplateUpsertRequest request,
            IFlowTemplateService templateService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { Error = "Template name is required." });

            var flowJson = ResolveFlowJson(request);
            if (string.IsNullOrWhiteSpace(flowJson))
                return Results.BadRequest(new { Error = "FlowJson or FlowData is required." });

            var template = new FlowTemplate
            {
                Id = Guid.Empty,
                Name = request.Name.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                Industry = request.Industry?.Trim() ?? string.Empty,
                Tags = request.Tags?.Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Select(tag => tag.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList() ?? new List<string>(),
                FlowJson = flowJson
            };

            try
            {
                var created = await templateService.CreateTemplateAsync(template, cancellationToken);
                return Results.Created($"/api/templates/{created.Id}", created);
            }
            catch (FlowTemplateStoreException ex)
            {
                return BuildFlowTemplateStoreError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireEngineerOrAdmin);

        // 更新流程模板
        app.MapPut("/api/templates/{id:guid}", async (
            Guid id,
            TemplateUpsertRequest request,
            IFlowTemplateService templateService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { Error = "Template name is required." });

            var flowJson = ResolveFlowJson(request);
            if (string.IsNullOrWhiteSpace(flowJson))
                return Results.BadRequest(new { Error = "FlowJson or FlowData is required." });

            var template = new FlowTemplate
            {
                Id = id,
                Name = request.Name.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                Industry = request.Industry?.Trim() ?? string.Empty,
                Tags = request.Tags?.Where(tag => !string.IsNullOrWhiteSpace(tag))
                    .Select(tag => tag.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList() ?? new List<string>(),
                FlowJson = flowJson
            };

            try
            {
                var updated = await templateService.UpdateTemplateAsync(id, template, cancellationToken);
                return updated != null ? Results.Ok(updated) : Results.NotFound();
            }
            catch (FlowTemplateStoreException ex)
            {
                return BuildFlowTemplateStoreError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireEngineerOrAdmin);

        // 推荐算子参数
        app.MapPost("/api/operators/{type}/recommend-parameters", (
            Core.Enums.OperatorType type,
            OperatorParameterRecommendationRequest request,
            ParameterRecommender recommender) =>
        {
            if (!TryDecodeImage(request.ImageBase64, out var image, out var decodeError, out var statusCode))
            {
                return ImagePayloadDecoder.ToErrorResult(decodeError, statusCode);
            }

            using (image)
            {
                var parameters = recommender.Recommend(type, image);
                return Results.Ok(new
                {
                    OperatorType = type.ToString(),
                    Parameters = parameters
                });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireEngineerOrAdmin);

        // 单算子调参预览
        app.MapPost("/api/operators/{type}/preview", async (
            Core.Enums.OperatorType type,
            OperatorPreviewRequest request,
            HttpContext context,
            OperatorPreviewService previewService,
            IProjectRepository projectRepository) =>
        {
            if (request.ProjectId == Guid.Empty || request.SessionId == Guid.Empty)
            {
                return Results.BadRequest(new
                {
                    Code = "ADMISSION_DRAFT_PROJECT_BINDING_REQUIRED",
                    Error = "Single-operator preview requires non-empty project and session identifiers."
                });
            }

            var project = await projectRepository.GetByIdFreshAsync(request.ProjectId);
            if (project == null)
            {
                return Results.BadRequest(new
                {
                    Code = "ADMISSION_PROJECT_NOT_ACTIVE",
                    Error = "Single-operator preview requires an active project."
                });
            }

            if (request.ExpectedProjectRevision is null ||
                request.ExpectedProjectRevision.Value != project.PersistenceRevision)
            {
                return Results.BadRequest(new
                {
                    Code = "ADMISSION_DRAFT_REVISION_REQUIRED",
                    Error = "Single-operator preview requires the current expected project revision."
                });
            }

            ExecutionRequestAuthority authority;
            try
            {
                authority = BuildExecutionRequestAuthority(
                    context,
                    request.ExpectedProjectRevision,
                    request.ConfirmationId,
                    request.AuditId);
            }
            catch (ExecutionAdmissionService.ExecutionAdmissionRejectedException ex)
            {
                return ToAdmissionFailure(ex.Admission);
            }

            if (!TryDecodeImage(request.ImageBase64, out var image, out var decodeError, out var statusCode))
            {
                return ImagePayloadDecoder.ToErrorResult(decodeError, statusCode);
            }

            using (image)
            {
                var preview = await previewService.PreviewAsync(
                    type,
                    request.Parameters,
                    image,
                    request.ProjectId,
                    project.PersistenceRevision,
                    request.SessionId,
                    authority,
                    context.RequestAborted);
                return preview.ErrorCode?.StartsWith("ADMISSION_", StringComparison.Ordinal) == true ||
                    preview.ErrorCode?.StartsWith("RESOURCE_", StringComparison.Ordinal) == true
                        ? Results.BadRequest(preview)
                        : Results.Ok(preview);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireEngineerOrAdmin);
    }

    private static bool TryDecodeImage(string? imageBase64, out Mat image, out string errorMessage, out int statusCode)
    {
        return ImagePayloadDecoder.TryDecodeImage(imageBase64, out image, out errorMessage, out statusCode);
    }

    internal static IResult BuildFlowTemplateStoreError(FlowTemplateStoreException exception)
    {
        return Results.Json(
            new
            {
                error = "TemplateStoreUnavailable",
                code = exception.Code,
                degraded = exception.Degraded,
                repairAuthority = "Admin"
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static string? ResolveFlowJson(TemplateUpsertRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.FlowJson))
            return request.FlowJson;

        if (request.FlowData == null)
            return null;

        return JsonSerializer.Serialize(request.FlowData);
    }

    internal static object ToInspectionHistoryListResponse(InspectionHistoryPage page)
    {
        return new
        {
            items = page.Items.Select(ToInspectionHistoryListItem).ToList(),
            totalCount = page.TotalCount,
            pageIndex = page.PageIndex,
            pageSize = page.PageSize
        };
    }

    private static object ToInspectionHistoryListItem(InspectionHistoryItem result)
    {
        var outcome = ResolveHistoryOutcome(
            result.Status,
            result.ExecutionOutcome,
            result.DecisionOutcome,
            result.DecisionSource,
            result.ReasonCode,
            result.HasJudgmentSignal,
            result.ErrorMessage);
        return new
        {
            id = result.Id,
            resultId = result.Id,
            projectId = result.ProjectId,
            status = result.Status.ToString(),
            executionOutcome = outcome.Execution.ToString(),
            decisionOutcome = outcome.Decision.ToString(),
            decisionSource = outcome.DecisionSource,
            reasonCode = outcome.ReasonCode,
            hasJudgmentSignal = outcome.HasJudgmentSignal,
            defectCount = result.Defects.Count,
            processingTime = result.ProcessingTimeMs,
            processingTimeMs = result.ProcessingTimeMs,
            executionTimeMs = result.ProcessingTimeMs,
            timestamp = result.InspectionTime,
            inspectionTime = result.InspectionTime,
            startedAt = result.CreatedAt,
            completedAt = result.InspectionTime,
            confidenceScore = result.ConfidenceScore,
            flowVersionHash = result.FlowVersionHash,
            calibrationBundleId = result.CalibrationBundleId,
            sessionId = result.SessionId,
            runId = result.SessionId,
            imageId = result.ImageId,
            hasImage = result.HasImage,
            imageReference = BuildImageReference(result.ProjectId, result.Id, result.ImageId),
            hasOutputData = result.HasOutputData,
            hasAnalysisData = result.HasAnalysisData,
            diagnosticCode = outcome.ReasonCode,
            diagnosticMessage = outcome.Message,
            errorMessage = result.ErrorMessage,
            isHistoryListItem = true
        };
    }

    internal static object ToInspectionHistoryDetailResponse(
        InspectionHistoryDetail result,
        InspectionEvidenceSummary? evidenceSummary = null)
    {
        var outcome = ResolveHistoryOutcome(
            result.Status,
            result.ExecutionOutcome,
            result.DecisionOutcome,
            result.DecisionSource,
            result.ReasonCode,
            result.HasJudgmentSignal,
            result.ErrorMessage);
        var outputPreview = SafeJsonPreviewBuilder.Build(result.OutputDataJson);
        var analysisPreview = SafeJsonPreviewBuilder.Build(result.AnalysisDataJson);
        var hasImageReference = result.ImageId.HasValue;
        evidenceSummary ??= new InspectionEvidenceSummary
        {
            HasEvidenceManifest = false,
            EvidenceStatus = "missing",
            EvidenceManifestReference = $"/api/inspection/history/{result.ProjectId:D}/{result.Id:D}/evidence/manifest",
            Message = "证据清单缺失或已清理"
        };

        return new
        {
            id = result.Id,
            resultId = result.Id,
            projectId = result.ProjectId,
            status = result.Status.ToString(),
            executionOutcome = outcome.Execution.ToString(),
            decisionOutcome = outcome.Decision.ToString(),
            decisionSource = outcome.DecisionSource,
            reasonCode = outcome.ReasonCode,
            hasJudgmentSignal = outcome.HasJudgmentSignal,
            defects = result.Defects.Select(ToInspectionDefectListItem).ToList(),
            defectCount = result.Defects.Count,
            processingTime = result.ProcessingTimeMs,
            processingTimeMs = result.ProcessingTimeMs,
            executionTimeMs = result.ProcessingTimeMs,
            timestamp = result.InspectionTime,
            inspectionTime = result.InspectionTime,
            startedAt = result.CreatedAt,
            completedAt = result.InspectionTime,
            confidenceScore = result.ConfidenceScore,
            flowVersionHash = result.FlowVersionHash,
            calibrationBundleId = result.CalibrationBundleId,
            sessionId = result.SessionId,
            runId = result.SessionId,
            traceability = new
            {
                flowVersionHash = result.FlowVersionHash,
                calibrationBundleId = result.CalibrationBundleId,
                sessionId = result.SessionId,
                runId = result.SessionId,
                packageId = (string?)null,
                stationId = (string?)null
            },
            imageId = result.ImageId,
            hasImage = result.HasImage,
            imageReference = BuildImageReference(result.ProjectId, result.Id, result.ImageId),
            imageMissing = result.HasImage && !hasImageReference,
            imageMissingMessage = result.HasImage && !hasImageReference
                ? "图像文件不存在或已清理"
                : null,
            hasOutputData = result.HasOutputData,
            hasAnalysisData = result.HasAnalysisData,
            hasEvidenceManifest = evidenceSummary.HasEvidenceManifest,
            evidenceStatus = evidenceSummary.EvidenceStatus,
            evidenceManifestReference = evidenceSummary.EvidenceManifestReference,
            evidenceTotalBytes = evidenceSummary.EvidenceTotalBytes,
            retentionExpiresAtUtc = evidenceSummary.RetentionExpiresAtUtc,
            evidenceMessage = evidenceSummary.Message,
            outputDataPreview = outputPreview,
            analysisDataPreview = analysisPreview,
            diagnosticCode = outcome.ReasonCode,
            diagnosticMessage = outcome.Message,
            errorMessage = result.ErrorMessage,
            isHistoryDetail = true
        };
    }

    private static InspectionOutcome ResolveHistoryOutcome(
        InspectionStatus status,
        ExecutionOutcome? execution,
        DecisionOutcome? decision,
        string? decisionSource,
        string? reasonCode,
        bool? hasJudgmentSignal,
        string? message)
    {
        return execution.HasValue && decision.HasValue
            ? new InspectionOutcome(
                execution.Value,
                decision.Value,
                decisionSource,
                reasonCode,
                message,
                hasJudgmentSignal ??
                (execution.Value == ExecutionOutcome.Succeeded && decision.Value is DecisionOutcome.Ok or DecisionOutcome.Ng))
            : LegacyInspectionStatusProjection.FromLegacy(status) with { Message = message };
    }

    internal static object ToInspectionEvidenceManifestResponse(InspectionEvidenceManifestReadResult result)
    {
        return new
        {
            found = result.Found,
            status = result.Status,
            errorCode = result.ErrorCode,
            message = result.Message,
            summary = result.Summary,
            manifest = result.Manifest,
            warnings = result.Warnings
        };
    }

    internal static object ToInspectionHistoryComparisonResponse(InspectionHistoryComparison comparison)
    {
        return new
        {
            leftSummary = ToInspectionHistoryComparisonSummary(comparison.LeftSummary),
            rightSummary = ToInspectionHistoryComparisonSummary(comparison.RightSummary),
            compatibility = new
            {
                flowVersionCompatible = comparison.Compatibility.FlowVersionCompatible,
                calibrationBundleCompatible = comparison.Compatibility.CalibrationBundleCompatible,
                onlySafePreviewComparison = comparison.Compatibility.OnlySafePreviewComparison,
                hasUnknownFields = comparison.Compatibility.HasUnknownFields
            },
            warnings = comparison.Warnings,
            fieldDiffs = comparison.FieldDiffs.Select(ToInspectionHistoryFieldDiff).ToList(),
            traceabilityDiff = comparison.TraceabilityDiff.Select(ToInspectionHistoryFieldDiff).ToList(),
            sceneReplayAvailability = ToInspectionHistoryReplayAvailability(comparison.SceneReplayAvailability),
            imageReplayAvailability = ToInspectionHistoryReplayAvailability(comparison.ImageReplayAvailability)
        };
    }

    internal static object ToInspectionPreviousSuccessResponse(InspectionPreviousSuccessReference reference)
    {
        return new
        {
            currentSummary = ToInspectionHistoryComparisonSummary(reference.CurrentSummary),
            referenceSummary = reference.ReferenceSummary == null
                ? null
                : ToInspectionHistoryComparisonSummary(reference.ReferenceSummary),
            found = reference.Found,
            isFlowVersionFallback = reference.IsFlowVersionFallback,
            queryLimit = reference.QueryLimit,
            warnings = reference.Warnings,
            message = reference.Message
        };
    }

    private static object ToInspectionHistoryComparisonSummary(InspectionHistoryComparisonSummary summary)
    {
        return new
        {
            resultId = summary.ResultId,
            id = summary.ResultId,
            projectId = summary.ProjectId,
            status = summary.Status.ToString(),
            executionOutcome = summary.ExecutionOutcome.ToString(),
            decisionOutcome = summary.DecisionOutcome.ToString(),
            timestamp = summary.InspectionTime,
            inspectionTime = summary.InspectionTime,
            defectCount = summary.DefectCount,
            processingTimeMs = summary.ProcessingTimeMs,
            processingTime = summary.ProcessingTimeMs,
            executionTimeMs = summary.ProcessingTimeMs,
            confidenceScore = summary.ConfidenceScore,
            flowVersionHash = summary.FlowVersionHash,
            calibrationBundleId = summary.CalibrationBundleId,
            sessionId = summary.SessionId,
            runId = summary.RunId,
            imageId = summary.ImageId,
            imageReference = summary.ImageReference,
            hasImage = summary.HasImage,
            hasOutputData = summary.HasOutputData,
            hasAnalysisData = summary.HasAnalysisData
        };
    }

    private static object ToInspectionHistoryFieldDiff(InspectionHistoryFieldDiff diff)
    {
        return new
        {
            path = diff.Path,
            label = diff.Label,
            leftValuePreview = diff.LeftValuePreview,
            rightValuePreview = diff.RightValuePreview,
            diffType = diff.DiffType,
            severity = diff.Severity,
            message = diff.Message
        };
    }

    private static object ToInspectionHistoryReplayAvailability(InspectionHistoryReplayAvailability availability)
    {
        return new
        {
            kind = availability.Kind,
            mode = availability.Mode,
            isAvailable = availability.IsAvailable,
            leftAvailable = availability.LeftAvailable,
            rightAvailable = availability.RightAvailable,
            leftReference = availability.LeftReference,
            rightReference = availability.RightReference,
            leftSummary = availability.LeftSummary,
            rightSummary = availability.RightSummary,
            message = availability.Message
        };
    }

    private static string? BuildImageReference(
        Guid projectId,
        Guid resultId,
        Guid? imageId)
    {
        return InspectionResultImageReferenceBuilder.Build(projectId, resultId, imageId);
    }

    private static object ToInspectionDefectListItem(InspectionHistoryDefectItem defect)
    {
        return new
        {
            id = defect.Id,
            type = defect.Type.ToString(),
            x = defect.X,
            y = defect.Y,
            width = defect.Width,
            height = defect.Height,
            confidenceScore = defect.ConfidenceScore,
            description = defect.Description,
            annotationData = defect.AnnotationData
        };
    }

    internal static object ToInspectionExecutionResponse(InspectionResult result)
    {
        var outcome = result.GetOutcome();
        return new
        {
            id = result.Id,
            projectId = result.ProjectId,
            status = result.Status.ToString(),
            executionOutcome = outcome.Execution.ToString(),
            decisionOutcome = outcome.Decision.ToString(),
            decisionSource = outcome.DecisionSource,
            reasonCode = outcome.ReasonCode,
            hasJudgmentSignal = outcome.HasJudgmentSignal,
            defects = result.Defects.Select(ToInspectionDefectListItem).ToList(),
            defectCount = result.Defects.Count,
            processingTime = result.ProcessingTimeMs,
            processingTimeMs = result.ProcessingTimeMs,
            timestamp = result.InspectionTime,
            inspectionTime = result.InspectionTime,
            confidenceScore = result.ConfidenceScore,
            imageId = result.ImageId,
            imageReference = BuildImageReference(result.ProjectId, result.Id, result.ImageId),
            outputImage = result.ImageId.HasValue
                ? null
                : (result.OutputImage != null ? Convert.ToBase64String(result.OutputImage) : null),
            outputData = TryDeserializeOutputData(result.OutputDataJson),
            analysisData = TryDeserializeAnalysisData(result.AnalysisDataJson),
            errorMessage = result.ErrorMessage
        };
    }

    private static ExecutionRequestAuthority BuildExecutionRequestAuthority(
        HttpContext context,
        long? expectedProjectRevision,
        string? confirmationId,
        string? auditId)
    {
        var principal = EndpointPermissionGuards.TryGetAuthenticatedSession(
            context,
            out var userId,
            out var username,
            out var role)
            ? new ExecutionPrincipal(userId, username, role, IsAuthenticated: true)
            : null;
        return BuildExecutionRequestAuthority(principal, expectedProjectRevision, confirmationId, auditId);
    }

    private static ExecutionRequestAuthority BuildExecutionRequestAuthority(
        ExecutionPrincipal? principal,
        long? expectedProjectRevision,
        string? confirmationId,
        string? auditId)
    {
        if (principal is null || string.IsNullOrWhiteSpace(principal.SubjectId))
        {
            throw new ExecutionAdmissionService.ExecutionAdmissionRejectedException(
                ExecutionAdmissionResult.Reject(
                    "ADMISSION_PRINCIPAL_REQUIRED",
                    "Execution requires an authenticated user session."));
        }

        // [Developer Decision] 能力清单统一由服务端按实际执行流程派生，不信任或校验客户端声明。
        return new ExecutionRequestAuthority(
            principal,
            expectedProjectRevision,
            capabilityManifest: null,
            confirmationId,
            auditId);
    }

    private static IResult ToAdmissionFailure(ExecutionAdmissionResult admission)
    {
        return Results.BadRequest(new
        {
            Code = admission.Code,
            Error = admission.Message,
            Violations = admission.Violations,
            Action = admission.Code.Contains("DECISION", StringComparison.OrdinalIgnoreCase)
                ? "ConfigureFinalDecision"
                : null
        });
    }

    private static object ToInspectionDefectListItem(Defect defect)
    {
        return new
        {
            id = defect.Id,
            type = defect.Type.ToString(),
            x = defect.X,
            y = defect.Y,
            width = defect.Width,
            height = defect.Height,
            confidenceScore = defect.ConfidenceScore,
            description = defect.Description,
            annotationData = defect.AnnotationData
        };
    }

    private static Dictionary<string, object>? TryDeserializeOutputData(string? json)
    {
        try
        {
            return AnalysisPayloadSerialization.DeserializeJsonDictionary(json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static AnalysisDataDto? TryDeserializeAnalysisData(string? json)
    {
        try
        {
            return AnalysisPayloadSerialization.DeserializeAnalysisData(json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static void MapImageEndpoints(IEndpointRouteBuilder app)
    {
        // 上传图像
        app.MapPost("/api/images/upload", async (UploadImageRequest request, [FromServices] IImageCacheRepository cache) =>
        {
            try
            {
                if (!TryDecodeImageUpload(request.DataBase64, out var imageData, out var decodeError, out var statusCode))
                {
                    return ImagePayloadDecoder.ToErrorResult(decodeError, statusCode);
                }

                var imageId = await cache.AddAsync(imageData, "png");
                return Results.Ok(new { ImageId = imageId });
            }
            catch (ArgumentException ex)
            {
                return Results.Json(
                    ApiErrorResults.BuildPayload("ImagePayloadTooLarge", ex.Message),
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }
            catch (Exception ex)
            {
                return ApiErrorResults.BadRequest("ImageUploadFailed", ex.Message);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        // Legacy cache GUID reads are deliberately retired. Authentication and the result-read
        // capability are still evaluated so the status matrix remains 401/403/opaque 404.
        app.MapGet("/api/images/{id:guid}", (Guid id) => ApiErrorResults.NotFound("ImageNotFound", "图像不存在。"))
            .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);
    }

    private static string GetImageResponseContentType(byte[] imageData) =>
        InspectionImageFormatDetector.GuessContentType(imageData);

    private static OperatorFlow BuildDecisionValidationFlow(OperatorFlowDto? request)
    {
        if (request == null)
        {
            throw new InvalidOperationException("DECISION_FLOW_REQUIRED: Request body is required.");
        }

        var flow = new OperatorFlow(string.IsNullOrWhiteSpace(request.Name) ? "ValidationFlow" : request.Name)
        {
            DecisionConfiguration = request.DecisionConfiguration
        };

        var seenIds = new HashSet<Guid>();
        foreach (var op in request.Operators ?? new List<OperatorDto>())
        {
            if (op == null)
            {
                throw new InvalidOperationException("Operator entry cannot be null.");
            }

            if (op.Id == Guid.Empty)
            {
                throw new InvalidOperationException("Operator id cannot be empty.");
            }

            if (!seenIds.Add(op.Id))
            {
                throw new InvalidOperationException($"Duplicate operator id '{op.Id}'.");
            }

            var canonicalType = OperatorTypeAliasResolver.Resolve(op.Type);
            var operatorName = string.IsNullOrWhiteSpace(op.Name) ? canonicalType.ToString() : op.Name;
            var operatorEntity = new Operator(op.Id, operatorName, canonicalType, op.X, op.Y);
            if (!op.IsEnabled)
            {
                operatorEntity.Disable();
            }

            foreach (var port in op.InputPorts ?? new List<PortDto>())
            {
                if (port == null || string.IsNullOrWhiteSpace(port.Name))
                {
                    continue;
                }

                operatorEntity.LoadInputPort(port.Id, port.Name, port.DataType, port.IsRequired);
            }

            foreach (var port in op.OutputPorts ?? new List<PortDto>())
            {
                if (port == null || string.IsNullOrWhiteSpace(port.Name))
                {
                    continue;
                }

                operatorEntity.LoadOutputPort(port.Id, port.Name, port.DataType);
            }

            flow.AddOperator(operatorEntity);
        }

        // 决策配置校验与候选端口提取仅依赖算子与输出端口定义，故意跳过 Connections，
        // 避免画布草稿阶段存在悬空或不完备连线时阻断最终判定配置弹窗。
        return flow;
    }

    internal static void MapRealtimeInspectionStartEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/inspection/realtime/start", async (
            StartRealtimeInspectionRequest request,
            HttpContext context,
            Core.Services.IInspectionService service,
            WebMessageHandler webMessageHandler,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var authority = BuildExecutionRequestAuthority(
                    context,
                    request.ExpectedProjectRevision,
                    request.ConfirmationId,
                    request.AuditId);
                var runMode = request.RunMode?.ToLower() ?? "camera";
                var requestFlow = request.FlowData?.ToEntity();

                if (runMode == "flow" && requestFlow != null)
                {
                    await service.StartRealtimeInspectionFlowAsync(
                        request.ProjectId,
                        requestFlow,
                        request.CameraId,
                        authority,
                        cancellationToken,
                        result => webMessageHandler.NotifyInspectionResult(result, request.ProjectId));

                    return Results.Ok(new
                    {
                        Message = "实时检测已启动 (流程驱动模式)",
                        ProjectId = request.ProjectId,
                        RunMode = "flow",
                        CameraId = request.CameraId
                    });
                }
                else if (requestFlow?.Operators?.Count > 0)
                {
                    await service.StartRealtimeInspectionFlowAsync(
                        request.ProjectId,
                        requestFlow,
                        request.CameraId,
                        authority,
                        cancellationToken,
                        result => webMessageHandler.NotifyInspectionResult(result, request.ProjectId));

                    return Results.Ok(new
                    {
                        Message = "实时检测已启动 (相机驱动模式)",
                        ProjectId = request.ProjectId,
                        RunMode = "camera",
                        CameraId = request.CameraId
                    });
                }
                else
                {
                    await service.StartRealtimeInspectionAsync(
                        request.ProjectId,
                        request.CameraId,
                        authority,
                        cancellationToken,
                        result => webMessageHandler.NotifyInspectionResult(result, request.ProjectId));

                    var isFlowMode = string.Equals(runMode, "flow", StringComparison.OrdinalIgnoreCase);
                    return Results.Ok(new
                    {
                        Message = isFlowMode ? "实时检测已启动 (流程驱动模式)" : "实时检测已启动 (相机驱动模式)",
                        ProjectId = request.ProjectId,
                        RunMode = isFlowMode ? "flow" : "camera",
                        CameraId = request.CameraId
                    });
                }
            }
            catch (ExecutionAdmissionService.ExecutionAdmissionRejectedException ex)
            {
                return ToAdmissionFailure(ex.Admission);
            }
            catch (InvalidOperationException ex)
            {
                if (TryParseStableError(ex.Message, out var code, out var message))
                {
                    if (code.StartsWith("WORKFLOW_ARTIFACT_", StringComparison.OrdinalIgnoreCase))
                    {
                        return Results.Conflict(new { Code = code, Error = message });
                    }

                    return Results.BadRequest(new { Code = code, Error = message });
                }

                return Results.Conflict(new { Error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        });
    }

    private static bool TryDecodeImageUpload(
        string? dataBase64,
        out byte[] imageData,
        out string errorMessage,
        out int statusCode)
    {
        return ImagePayloadDecoder.TryDecodeBytes(dataBase64, "DataBase64", out imageData, out errorMessage, out statusCode);
    }
}
