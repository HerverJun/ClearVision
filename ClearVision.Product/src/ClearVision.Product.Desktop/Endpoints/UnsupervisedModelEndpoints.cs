using ClearVision.Product.Infrastructure.AI.Unsupervised;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

/// <summary>
/// 全局无监督模型库与本地建库/验证端点（/api/unsupervised/*）：
/// 覆盖统计黄金模板（VariationModel）、升级版 PatchCore（AnomalyDetection）与颜色正常分布（ColorAnomaly）。
/// </summary>
public static class UnsupervisedModelEndpoints
{
    private const int MaxUploadBytes = 25 * 1024 * 1024;

    public static IEndpointRouteBuilder MapUnsupervisedModelEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/unsupervised").WithTags("UnsupervisedModels");

        group.MapGet("/models", (HttpContext context, UnsupervisedModelStore store) =>
        {
            var includePaths = ClearVisionPermissionPolicies.Authorize(
                context,
                ClearVisionPermissionPolicies.CanEditProject,
                out _);
            var models = includePaths
                ? store.List()
                : store.List().Select(SanitizeModelForReadOnly).ToList();
            return Results.Ok(new { models });
        });

        group.MapGet("/models/{id}", (string id, HttpContext context, UnsupervisedModelStore store) =>
        {
            var model = store.GetById(id);
            if (model == null)
            {
                return Results.NotFound(new { error = $"无监督模型 {id} 不存在。" });
            }

            var includePaths = ClearVisionPermissionPolicies.Authorize(
                context,
                ClearVisionPermissionPolicies.CanEditProject,
                out _);
            return Results.Ok(includePaths ? model : SanitizeModelForReadOnly(model));
        });

        group.MapPut("/models/{id}", (string id, UpdateUnsupervisedModelRequest req, UnsupervisedModelStore store) =>
        {
            var updated = store.UpdateMetadata(id, req.Name, req.Description, req.ActiveThreshold);
            return updated == null
                ? Results.NotFound(new { error = $"无监督模型 {id} 不存在。" })
                : Results.Ok(updated);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapDelete("/models/{id}", (string id, UnsupervisedModelStore store) =>
        {
            return store.Delete(id)
                ? Results.Ok(new { deleted = true, id })
                : Results.NotFound(new { error = $"无监督模型 {id} 不存在。" });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/folders/scan", (ScanFolderRequest req) =>
        {
            try
            {
                var images = UnsupervisedModelStore.ScanFolderImages(req.FolderPath, req.Recursive, req.MaxCount ?? 500);
                return Results.Ok(new
                {
                    folderPath = Path.GetFullPath(req.FolderPath.Trim()),
                    count = images.Count,
                    images
                });
            }
            catch (Exception ex) when (ex is ArgumentException or DirectoryNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/samples/upload", async (
            HttpContext httpContext,
            UnsupervisedTrainingService service,
            CancellationToken ct) =>
        {
            var bodySizeFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodySizeFeature is { IsReadOnly: false })
            {
                bodySizeFeature.MaxRequestBodySize = 128L * 1024 * 1024;
            }

            if (!httpContext.Request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "请使用 multipart/form-data 上传样本图像。" });
            }

            var form = await httpContext.Request.ReadFormAsync(ct);
            if (form.Files.Count == 0)
            {
                return Results.BadRequest(new { error = "未接收到样本图像文件。" });
            }

            var saved = new List<ScannedSampleImage>();
            try
            {
                foreach (var file in form.Files)
                {
                    if (file.Length <= 0) continue;
                    if (file.Length > MaxUploadBytes)
                    {
                        return Results.BadRequest(new { error = $"文件 {file.FileName} 超过 25MB 上限。" });
                    }

                    await using var ms = new MemoryStream();
                    await file.CopyToAsync(ms, ct);
                    saved.Add(await service.SaveUploadedSampleAsync(ms.ToArray(), file.FileName, ct));
                }

                return Results.Ok(new { count = saved.Count, images = saved });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapGet("/samples/thumbnail", (string path, int? size, UnsupervisedTrainingService service, HttpContext httpContext) =>
        {
            try
            {
                var bytes = service.RenderThumbnailJpeg(path, size ?? 240);
                httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
                return Results.File(bytes, "image/jpeg");
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapGet("/jobs", (UnsupervisedTrainingService service) =>
        {
            return Results.Ok(new { jobs = service.ListJobs() });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/jobs", (UnsupervisedTrainRequest req, UnsupervisedTrainingService service) =>
        {
            try
            {
                var status = service.StartTrainingJob(req);
                return Results.Accepted($"/api/unsupervised/jobs/{status.JobId}", status);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or DirectoryNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapGet("/jobs/{jobId}", (string jobId, UnsupervisedTrainingService service) =>
        {
            var status = service.GetJob(jobId);
            return status == null
                ? Results.NotFound(new { error = $"建库任务 {jobId} 不存在。" })
                : Results.Ok(status);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/jobs/{jobId}/cancel", (string jobId, UnsupervisedTrainingService service) =>
        {
            return Results.Ok(new { cancelled = service.CancelJob(jobId) });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/models/{id}/evaluate", async (
            string id,
            UnsupervisedEvaluateRequest req,
            UnsupervisedTrainingService service,
            CancellationToken ct) =>
        {
            try
            {
                var result = await service.EvaluateModelAsync(id, req, ct);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        return app;
    }

    private static UnsupervisedModelRecord SanitizeModelForReadOnly(UnsupervisedModelRecord model)
    {
        return new UnsupervisedModelRecord
        {
            Id = model.Id,
            Name = model.Name,
            Description = model.Description,
            Scenario = model.Scenario,
            OperatorType = model.OperatorType,
            ArtifactFileName = model.ArtifactFileName,
            ArtifactPath = string.Empty,
            ArtifactSha256 = model.ArtifactSha256,
            ArtifactSizeBytes = model.ArtifactSizeBytes,
            CompanionModelPath = null,
            CompanionManifestPath = null,
            FeatureExtractorId = model.FeatureExtractorId,
            RecommendedThreshold = model.RecommendedThreshold,
            ActiveThreshold = model.ActiveThreshold,
            TrainingSampleCount = model.TrainingSampleCount,
            Parameters = new Dictionary<string, object?>(model.Parameters, StringComparer.OrdinalIgnoreCase),
            ValidationSummary = model.ValidationSummary,
            CreatedAtUtc = model.CreatedAtUtc,
            UpdatedAtUtc = model.UpdatedAtUtc
        };
    }

    public sealed class UpdateUnsupervisedModelRequest
    {
        public string? Name { get; set; }
        public string? Description { get; set; }
        public double? ActiveThreshold { get; set; }
    }

    public sealed class ScanFolderRequest
    {
        public string FolderPath { get; set; } = string.Empty;
        public bool Recursive { get; set; } = false;
        public int? MaxCount { get; set; }
    }
}
