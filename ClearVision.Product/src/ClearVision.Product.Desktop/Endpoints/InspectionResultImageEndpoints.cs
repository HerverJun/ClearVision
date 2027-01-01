using System;
using System.Threading.Tasks;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Desktop.Endpoints;

public static class InspectionResultImageEndpoints
{
    public static IEndpointRouteBuilder MapInspectionResultImageEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/api/projects/{projectId:guid}/inspection-results/{resultId:guid}/image", async (
            Guid projectId,
            Guid resultId,
            HttpContext httpContext,
            IProjectRepository projectRepository,
            IInspectionResultRepository resultRepository,
            IImageCacheRepository cache) =>
        {
            var project = await projectRepository.GetByIdAsync(projectId);
            if (project is null || project.IsDeleted)
            {
                return Results.NotFound();
            }

            var pendingResultWriter = httpContext.RequestServices.GetService<IInspectionResultChannelWriter>();
            var imageResolver = httpContext.RequestServices.GetService<IInspectionResultImageResolver>();

            Guid? imageId = null;
            InspectionHistoryDetail? fallbackDetail = null;
            InspectionResult? resolvedEntity = await resultRepository.GetByIdAsync(resultId);
            if (resolvedEntity is not null)
            {
                if (resolvedEntity.IsDeleted || resolvedEntity.ProjectId != projectId)
                {
                    return Results.NotFound();
                }

                imageId = resolvedEntity.ImageId;
            }
            else
            {
                var detail = await resultRepository.GetHistoryDetailAsync(projectId, resultId);
                if (detail is not null)
                {
                    if (detail.ProjectId != projectId)
                    {
                        return Results.NotFound();
                    }

                    imageId = detail.ImageId;
                    fallbackDetail = detail;
                }
                else if (pendingResultWriter is not null &&
                         pendingResultWriter.TryGetPendingImageId(projectId, resultId, out var pendingImageId))
                {
                    imageId = pendingImageId;
                }
                else
                {
                    return Results.NotFound();
                }
            }

            if (imageId.HasValue)
            {
                var cachedImage = await cache.GetEntryAsync(imageId.Value);
                if (cachedImage is not null)
                {
                    if (cachedImage.Authority is null ||
                        cachedImage.Authority.ProjectId != projectId ||
                        cachedImage.Authority.ResultId != resultId)
                    {
                        return Results.NotFound();
                    }

                    return Results.File(
                        cachedImage.Data,
                        InspectionImageFormatDetector.GuessContentType(cachedImage.Data));
                }
            }

            if (imageResolver is not null)
            {
                if (resolvedEntity is null && fallbackDetail is not null)
                {
                    resolvedEntity = BuildFallbackEntity(fallbackDetail);
                }

                if (resolvedEntity is not null)
                {
                    var diskImage = await imageResolver.ResolveAsync(resolvedEntity, httpContext.RequestAborted);
                    if (diskImage is not null && diskImage.Bytes.Length > 0)
                    {
                        return Results.File(diskImage.Bytes, diskImage.ContentType);
                    }
                }
            }

            return Results.NotFound();
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        return app;
    }

    private static InspectionResult? BuildFallbackEntity(InspectionHistoryDetail detail)
    {
        if (detail.Id == Guid.Empty)
        {
            return null;
        }

        var resolvedInspectionTime = detail.InspectionTime != default
            ? detail.InspectionTime
            : (detail.CreatedAt != default ? detail.CreatedAt : DateTime.UtcNow);
        var resolvedCreatedAt = detail.CreatedAt != default
            ? detail.CreatedAt
            : resolvedInspectionTime;

        var entity = new InspectionResult(detail.ProjectId, detail.ImageId);
        entity.SetResult(detail.Status, detail.ProcessingTimeMs, detail.ConfidenceScore, detail.ErrorMessage);
        entity.RestorePersistenceMetadata(
            detail.Id,
            resolvedInspectionTime,
            resolvedCreatedAt,
            detail.ModifiedAt);
        return entity;
    }
}
