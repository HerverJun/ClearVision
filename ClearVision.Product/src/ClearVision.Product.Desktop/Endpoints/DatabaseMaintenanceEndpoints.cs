// DatabaseMaintenanceEndpoints.cs
// 数据库健康检查、备份、恢复、修复与历史数据清理端点

using System;
using System.IO;
using System.Threading;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Desktop.Endpoints;

public static class DatabaseMaintenanceEndpoints
{
    public const int DefaultCleanupRetentionDays = 30;
    public const int MinCleanupRetentionDays = 1;
    public const int MaxCleanupRetentionDays = 3650;

    public static IEndpointRouteBuilder MapDatabaseMaintenanceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/database/status", async (
            [FromServices] VisionDatabaseMaintenanceService databaseMaintenance,
            [FromServices] IConfigurationService configService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var status = await databaseMaintenance.GetStatusAsync(cancellationToken);
                status.DefaultCleanupRetentionDays = ResolveDefaultCleanupRetentionDays(configService);
                return Results.Ok(status);
            }
            catch (VisionDatabaseMaintenanceException ex)
            {
                return BuildPersistenceError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/settings/database/repair", async (
            [FromServices] VisionDatabaseMaintenanceService databaseMaintenance,
            [FromServices] IConfigurationService configService,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var status = await databaseMaintenance.RepairAsync(cancellationToken);
                status.DefaultCleanupRetentionDays = ResolveDefaultCleanupRetentionDays(configService);
                return Results.Ok(status);
            }
            catch (VisionDatabaseMaintenanceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (IsClientError(ex))
            {
                return BuildClientError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapGet("/api/settings/database/backups", async (
            [FromServices] VisionDatabaseMaintenanceService databaseMaintenance,
            CancellationToken cancellationToken) =>
        {
            var backupRootDirectory = VisionDatabaseMaintenanceOptions.CreateDefault().BackupRootDirectory;
            try
            {
                var status = await databaseMaintenance.GetStatusAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(status.BackupRootDirectory))
                {
                    backupRootDirectory = status.BackupRootDirectory;
                }
            }
            catch (VisionDatabaseMaintenanceException)
            {
                // Allow listing existing backups even when the live database requires recovery.
            }

            var backups = VisionDatabaseBackupCatalog.ListBackups(backupRootDirectory);
            return Results.Ok(new
            {
                backupRootDirectory,
                backups
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/settings/database/backup", async (
            [FromServices] VisionDatabaseMaintenanceService databaseMaintenance,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await databaseMaintenance.CreateBackupAsync("manual", cancellationToken));
            }
            catch (VisionDatabaseMaintenanceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (IsClientError(ex))
            {
                return BuildClientError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/settings/database/restore", async (
            [FromBody] VisionDatabaseRestoreRequest request,
            HttpContext context,
            [FromServices] VisionDatabaseMaintenanceService databaseMaintenance,
            [FromServices] IConfigurationService configService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.BackupPath))
            {
                return ApiErrorResults.BadRequest("DATABASE_BACKUP_PATH_REQUIRED", "BackupPath is required.");
            }

            try
            {
                var result = await databaseMaintenance.RestoreBackupAsync(request.BackupPath, cancellationToken);
                context.RequestServices.GetService<IAuthSessionRevocationService>()?.ClearAllLoginLockouts();
                if (result.Status != null)
                {
                    result.Status.DefaultCleanupRetentionDays = ResolveDefaultCleanupRetentionDays(configService);
                }

                return Results.Ok(result);
            }
            catch (VisionDatabaseMaintenanceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (IsClientError(ex))
            {
                return BuildClientError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/settings/database/cleanup", async (
            [FromBody] VisionDatabaseCleanupRequest request,
            [FromServices] VisionDatabaseMaintenanceService databaseMaintenance,
            [FromServices] IConfigurationService configService,
            CancellationToken cancellationToken) =>
        {
            if (request.RetentionDays.HasValue &&
                request.RetentionDays.Value is < MinCleanupRetentionDays or > MaxCleanupRetentionDays)
            {
                return ApiErrorResults.BadRequest(
                    "DATABASE_CLEANUP_RETENTION_INVALID",
                    $"RetentionDays must be between {MinCleanupRetentionDays} and {MaxCleanupRetentionDays}.");
            }

            var retentionDays = request.RetentionDays
                ?? ResolveDefaultCleanupRetentionDays(configService);
            try
            {
                return Results.Ok(await databaseMaintenance.CleanupHistoryAsync(retentionDays, cancellationToken));
            }
            catch (VisionDatabaseMaintenanceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (IsClientError(ex))
            {
                return BuildClientError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        return app;
    }

    internal static int ResolveDefaultCleanupRetentionDays(IConfigurationService configService)
    {
        var configured = configService.GetCurrent().Storage?.RetentionDays;
        return configured is >= MinCleanupRetentionDays and <= MaxCleanupRetentionDays
            ? configured.Value
            : DefaultCleanupRetentionDays;
    }

    private static bool IsClientError(Exception ex)
    {
        return ex is ArgumentException
            or InvalidOperationException
            or FileNotFoundException
            or DirectoryNotFoundException
            or InvalidDataException;
    }

    private static IResult BuildClientError(Exception ex)
    {
        if (ex is FileNotFoundException fileNotFound)
        {
            return ApiErrorResults.NotFound(
                "DATABASE_BACKUP_NOT_FOUND",
                fileNotFound.Message,
                new { fileName = fileNotFound.FileName });
        }

        return ApiErrorResults.BadRequest("DATABASE_MAINTENANCE_INVALID_REQUEST", ex.Message);
    }

    private static IResult BuildPersistenceError(VisionDatabaseMaintenanceException ex) =>
        ApiErrorResults.ServiceUnavailable(
            ex.ErrorCode,
            ex.PublicMessage,
            new
            {
                errorCode = ex.ErrorCode,
                publicMessage = ex.PublicMessage,
                retryable = ex.Retryable,
                recoveryRequired = ex.RecoveryRequired,
                stage = ex.Stage,
                metadataOnly = true
            });
}
