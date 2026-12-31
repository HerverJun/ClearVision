// SettingsEndpoints.cs
// 应用全局配置读写、主题兼容更新、重置与磁盘空间检测端点（并聚合注册子领域端点）

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Services;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

/// <summary>
/// 应用设置核心 API 端点，并作为向后兼容的聚合入口委托注册数据库维护、AI 模型/服务商、相机与触发输入端点。
/// </summary>
public static class SettingsEndpoints
{
    private static readonly JsonSerializerOptions SettingsJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public static IEndpointRouteBuilder MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        // 获取当前配置
        app.MapGet("/api/settings", async (IConfigurationService configService, HttpContext context) =>
        {
            var read = await configService.ReadAsync(context.RequestAborted);
            if (!read.IsHealthy || read.Config == null)
            {
                return AppConfigEndpointResults.ReadFailure(
                    read,
                    ClearVisionPermissionPolicies.IsAdmin(context) ? null : ToSafeSettingsResponse);
            }

            var config = read.Config;
            return ClearVisionPermissionPolicies.IsAdmin(context)
                ? Results.Ok(config)
                : Results.Ok(ToSafeSettingsResponse(config));
        });

        // 更新配置
        app.MapPut("/api/settings", async (JsonElement request, IConfigurationService configService, HttpContext context) =>
        {
            if (!ApiErrorResults.TryGetExpectedRevision(request, out var expectedRevision))
            {
                return AppConfigEndpointResults.ExpectedRevisionFailure();
            }

            try
            {
                var mutation = await configService.MutateAsync(
                    expectedRevision,
                    candidate => MergeSettingsUpdate(candidate, request),
                    candidate => ValidateSettingsCandidate(request, candidate),
                    context.RequestAborted);
                if (!mutation.IsSuccess)
                {
                    return AppConfigEndpointResults.MutationFailure(mutation);
                }

                return Results.Ok(new
                {
                    Message = mutation.IsNoOp ? "设置未发生变化" : "设置已保存",
                    Config = mutation.Config,
                    revision = mutation.ActualRevision,
                    noOp = mutation.IsNoOp
                });
            }
            catch (JsonException ex)
            {
                return ApiErrorResults.Unprocessable("APP_CONFIG_PATCH_INVALID", ex.Message);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 更新主题配置（保留以兼容旧客户端与既有 API 契约）
        app.MapPut("/api/settings/theme", async (ThemeUpdateRequest request, IConfigurationService configService) =>
        {
            if (!request.ExpectedRevision.HasValue)
            {
                return AppConfigEndpointResults.ExpectedRevisionFailure();
            }

            var mutation = await configService.MutateAsync(
                request.ExpectedRevision.Value,
                candidate =>
                {
                    candidate.General ??= new GeneralConfig();
                    candidate.General.Theme = GeneralConfig.NormalizeTheme(request.Theme);
                });
            if (!mutation.IsSuccess)
            {
                return AppConfigEndpointResults.MutationFailure(mutation);
            }

            return Results.Ok(new
            {
                Message = mutation.IsNoOp ? "主题未发生变化" : "主题已保存",
                theme = mutation.Config!.General.Theme,
                revision = mutation.ActualRevision,
                noOp = mutation.IsNoOp
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 重置配置为默认值
        app.MapPost("/api/settings/reset", async (
            SettingsResetRequest request,
            [FromServices] CameraConfigurationCoordinator cameraConfigurationCoordinator,
            AiConfigStore aiConfigStore,
            HttpContext context) =>
        {
            var reset = await cameraConfigurationCoordinator.ResetAsync(request.ExpectedRevision, context.RequestAborted);
            if (!reset.IsSuccess)
            {
                return AppConfigEndpointResults.CameraFailure(reset);
            }

            var defaultConfig = reset.Mutation!.Config!;
            var communicationLifecycle = context.RequestServices.GetService(typeof(ICommunicationLifecycleCoordinator)) as ICommunicationLifecycleCoordinator;
            if (communicationLifecycle != null)
            {
                await communicationLifecycle.OnProfilesUpdatedAsync(
                    defaultConfig.ExecutionResources,
                    CancellationToken.None);
            }

            List<AiModelConfig> defaultModels;
            try
            {
                defaultModels = aiConfigStore.ResetToDefaults();
            }
            catch (AiConfigPersistenceException ex)
            {
                return Results.Json(new
                {
                    code = ex.ErrorCode,
                    errorCode = ex.ErrorCode,
                    message = ex.PublicMessage,
                    publicMessage = ex.PublicMessage,
                    retryable = ex.Retryable,
                    stage = ex.Stage,
                    appConfigCommitted = true,
                    appConfigRevision = defaultConfig.Revision,
                    metadataOnly = true
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok(new
            {
                message = "系统配置和 AI 模型配置已恢复默认值",
                config = defaultConfig,
                revision = defaultConfig.Revision,
                aiModels = defaultModels.Select(AiModelEndpoints.ToAiModelResponse),
                resetScope = new[] { "appConfig", "aiModels" }
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 获取磁盘容量信息（用于设置页存储卡片）
        app.MapGet("/api/settings/disk-usage", (string? path, IConfigurationService configService) =>
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                var errors = new List<string>();
                DiskUsageInfo? firstUsage = null;
                var configuredPath = configService.GetCurrent().Storage?.ImageSavePath;
                foreach (var rootPath in InspectionImagePersistencePaths.ResolveImageSaveRoots(configuredPath))
                {
                    if (TryBuildDiskUsage(rootPath, out var resolvedUsage, out var resolvedError))
                    {
                        if (resolvedUsage.CanWrite)
                        {
                            return Results.Ok(resolvedUsage);
                        }

                        firstUsage ??= resolvedUsage;
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(resolvedError))
                    {
                        errors.Add(resolvedError);
                    }
                }

                if (firstUsage != null)
                {
                    return Results.Ok(firstUsage);
                }

                return ApiErrorResults.BadRequest(
                    "DISK_USAGE_UNAVAILABLE",
                    errors.FirstOrDefault() ?? "Unable to resolve disk usage path.");
            }

            if (!TryBuildDiskUsage(path, out var usage, out var error))
            {
                return ApiErrorResults.BadRequest("DISK_USAGE_UNAVAILABLE", error);
            }

            return Results.Ok(usage);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapDatabaseMaintenanceEndpoints();
        app.MapAiModelEndpoints();
        app.MapAiProviderEndpoints();
        app.MapCameraEndpoints();
        app.MapTriggerInputEndpoints();

        return app;
    }

    private static AppConfig MergeSettingsUpdate(AppConfig currentConfig, JsonElement request)
    {
        currentConfig ??= new AppConfig();
        currentConfig.Normalize();
        if (request.ValueKind != JsonValueKind.Object)
        {
            return currentConfig;
        }

        var incoming = JsonSerializer.Deserialize<AppConfig>(request.GetRawText(), SettingsJsonOptions) ?? new AppConfig();
        incoming.Normalize();
        var scope = TryGetJsonProperty(request, "saveScope", out var scopeElement)
            ? scopeElement.GetString()
            : null;

        if (ShouldMergeSection(request, scope, "general") &&
            TryGetJsonProperty(request, "general", out var generalElement) &&
            generalElement.ValueKind == JsonValueKind.Object)
        {
            MergeGeneralConfig(currentConfig.General, incoming.General, generalElement);
        }

        if (ShouldMergeSection(request, scope, "storage") &&
            TryGetJsonProperty(request, "storage", out var storageElement) &&
            storageElement.ValueKind == JsonValueKind.Object)
        {
            MergeStorageConfig(currentConfig.Storage, incoming.Storage, storageElement);
        }

        if (ShouldMergeSection(request, scope, "runtime") &&
            TryGetJsonProperty(request, "runtime", out var runtimeElement) &&
            runtimeElement.ValueKind == JsonValueKind.Object)
        {
            MergeRuntimeConfig(currentConfig.Runtime, incoming.Runtime, runtimeElement);
        }

        if (ShouldMergeSection(request, scope, "security", "users") &&
            TryGetJsonProperty(request, "security", out var securityElement) &&
            securityElement.ValueKind == JsonValueKind.Object)
        {
            MergeSecurityConfig(currentConfig.Security, incoming.Security, securityElement);
        }

        if (ShouldMergeSection(request, scope, "features") &&
            TryGetJsonProperty(request, "features", out _))
        {
            currentConfig.Features = incoming.Features;
        }

        // Camera bindings are owned by /api/cameras/bindings; keep the existing protection for full settings PUT.
        currentConfig.Cameras = CameraEndpoints.NormalizeClonedBindings(currentConfig.Cameras);
        currentConfig.ActiveCameraId = currentConfig.ActiveCameraId ?? string.Empty;
        currentConfig.Normalize();
        return currentConfig;
    }

    private static bool ShouldMergeSection(JsonElement request, string? scope, string propertyName, params string[] scopeAliases)
    {
        if (!string.IsNullOrWhiteSpace(scope))
        {
            return string.Equals(scope, propertyName, StringComparison.OrdinalIgnoreCase) ||
                   scopeAliases.Any(alias => string.Equals(scope, alias, StringComparison.OrdinalIgnoreCase));
        }

        return TryGetJsonProperty(request, propertyName, out _);
    }

    private static void MergeGeneralConfig(GeneralConfig target, GeneralConfig source, JsonElement section)
    {
        if (TryGetJsonProperty(section, "softwareTitle", out _))
            target.SoftwareTitle = source.SoftwareTitle;

        if (TryGetJsonProperty(section, "theme", out _))
            target.Theme = source.Theme;

        if (TryGetJsonProperty(section, "autoStart", out _))
            target.AutoStart = source.AutoStart;
    }

    private static void MergeStorageConfig(StorageConfig target, StorageConfig source, JsonElement section)
    {
        if (TryGetJsonProperty(section, "imageSavePath", out _))
            target.ImageSavePath = source.ImageSavePath;

        if (TryGetJsonProperty(section, "savePolicy", out _))
            target.SavePolicy = source.SavePolicy;

        if (TryGetJsonProperty(section, "retentionDays", out _))
            target.RetentionDays = source.RetentionDays;

        if (TryGetJsonProperty(section, "minFreeSpaceGb", out _))
            target.MinFreeSpaceGb = source.MinFreeSpaceGb;
    }

    private static void MergeRuntimeConfig(RuntimeConfig target, RuntimeConfig source, JsonElement section)
    {
        if (TryGetJsonProperty(section, "autoRun", out _))
            target.AutoRun = source.AutoRun;

        if (TryGetJsonProperty(section, "autoRunProjectId", out _))
            target.AutoRunProjectId = source.AutoRunProjectId;

        if (TryGetJsonProperty(section, "autoRunCameraId", out _))
            target.AutoRunCameraId = source.AutoRunCameraId;

        if (TryGetJsonProperty(section, "stopOnConsecutiveNg", out _))
            target.StopOnConsecutiveNg = source.StopOnConsecutiveNg;

        if (TryGetJsonProperty(section, "missingMaterialTimeoutSeconds", out _))
            target.MissingMaterialTimeoutSeconds = source.MissingMaterialTimeoutSeconds;

        if (TryGetJsonProperty(section, "applyProtectionRules", out _))
            target.ApplyProtectionRules = source.ApplyProtectionRules;

        if (TryGetJsonProperty(section, "consecutiveFailureStopThreshold", out _))
            target.ConsecutiveFailureStopThreshold = source.ConsecutiveFailureStopThreshold;

        if (TryGetJsonProperty(section, "protectionStopPlcProfileId", out _))
            target.ProtectionStopPlcProfileId = source.ProtectionStopPlcProfileId;

        if (TryGetJsonProperty(section, "protectionStopPlcAddress", out _))
            target.ProtectionStopPlcAddress = source.ProtectionStopPlcAddress;

        if (TryGetJsonProperty(section, "protectionStopPlcValue", out _))
            target.ProtectionStopPlcValue = source.ProtectionStopPlcValue;

        if (TryGetJsonProperty(section, "runtimePreviewPilot", out _))
            target.RuntimePreviewPilot = source.RuntimePreviewPilot;
    }

    private static void MergeSecurityConfig(SecurityConfig target, SecurityConfig source, JsonElement section)
    {
        if (TryGetJsonProperty(section, "passwordMinLength", out _))
            target.PasswordMinLength = source.PasswordMinLength;

        if (TryGetJsonProperty(section, "sessionTimeoutMinutes", out _))
            target.SessionTimeoutMinutes = source.SessionTimeoutMinutes;

        if (TryGetJsonProperty(section, "loginFailureLockoutCount", out _))
            target.LoginFailureLockoutCount = source.LoginFailureLockoutCount;
    }

    private static bool TryGetJsonProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        if (element.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals(propertyName) ||
                property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static IReadOnlyList<AppConfigValidationError> ValidateSettingsCandidate(
        JsonElement request,
        AppConfig candidate)
    {
        var errors = new List<AppConfigValidationError>();
        var scope = TryGetJsonProperty(request, "saveScope", out var scopeElement)
            ? scopeElement.GetString()
            : null;

        if (ShouldMergeSection(request, scope, "general") && TryGetJsonProperty(request, "general", out _))
        {
            if (string.IsNullOrWhiteSpace(candidate.General.SoftwareTitle))
            {
                errors.Add(new AppConfigValidationError("general.softwareTitle", "Software title is required."));
            }
            else if (candidate.General.SoftwareTitle.Length > 80)
            {
                errors.Add(new AppConfigValidationError("general.softwareTitle", "Software title cannot exceed 80 characters."));
            }
        }

        if (ShouldMergeSection(request, scope, "storage") && TryGetJsonProperty(request, "storage", out _))
        {
            if (string.IsNullOrWhiteSpace(candidate.Storage.ImageSavePath))
            {
                errors.Add(new AppConfigValidationError("storage.imageSavePath", "Image save path is required."));
            }

            if (candidate.Storage.RetentionDays is < 0 or > 3650)
            {
                errors.Add(new AppConfigValidationError("storage.retentionDays", "Retention days must be between 0 and 3650."));
            }

            if (candidate.Storage.SavePolicy is not ("All" or "NgOnly" or "None"))
            {
                errors.Add(new AppConfigValidationError("storage.savePolicy", "Save policy must be All, NgOnly, or None."));
            }
        }

        if (ShouldMergeSection(request, scope, "runtime") && TryGetJsonProperty(request, "runtime", out _))
        {
            if (candidate.Runtime.StopOnConsecutiveNg is < 0 or > 100000)
            {
                errors.Add(new AppConfigValidationError("runtime.stopOnConsecutiveNg", "Stop-on-NG must be between 0 and 100000."));
            }

            if (candidate.Runtime.MissingMaterialTimeoutSeconds is < 0 or > 86400)
            {
                errors.Add(new AppConfigValidationError("runtime.missingMaterialTimeoutSeconds", "Missing-material timeout must be between 0 and 86400."));
            }

            if (candidate.Runtime.ConsecutiveFailureStopThreshold is < 0 or > 10000)
            {
                errors.Add(new AppConfigValidationError("runtime.consecutiveFailureStopThreshold", "Consecutive failure stop threshold must be between 0 and 10000."));
            }

            if (candidate.Runtime.AutoRun && (!candidate.Runtime.AutoRunProjectId.HasValue || candidate.Runtime.AutoRunProjectId == Guid.Empty))
            {
                errors.Add(new AppConfigValidationError("runtime.autoRunProjectId", "Auto-run target project is required when AutoRun is enabled."));
            }
        }

        if (ShouldMergeSection(request, scope, "security", "users") && TryGetJsonProperty(request, "security", out _))
        {
            if (candidate.Security.PasswordMinLength is < 6 or > 128)
            {
                errors.Add(new AppConfigValidationError("security.passwordMinLength", "Password minimum length must be between 6 and 128."));
            }

            if (candidate.Security.LoginFailureLockoutCount is < 1 or > 100)
            {
                errors.Add(new AppConfigValidationError("security.loginFailureLockoutCount", "Login failure lockout count must be between 1 and 100."));
            }
        }

        return errors;
    }

    private static object ToSafeSettingsResponse(AppConfig config)
    {
        config.Normalize();
        return new
        {
            safeSubset = true,
            config.Revision,
            general = new
            {
                config.General.SoftwareTitle,
                config.General.Theme
            }
        };
    }

    private static bool TryBuildDiskUsage(string? targetPath, out DiskUsageInfo usage, out string error)
    {
        usage = default!;
        error = string.Empty;

        try
        {
            var fullPath = string.IsNullOrWhiteSpace(targetPath)
                ? AppContext.BaseDirectory
                : Path.GetFullPath(targetPath.Trim());

            var rootPath = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                rootPath = Path.GetPathRoot(AppContext.BaseDirectory);
            }

            if (string.IsNullOrWhiteSpace(rootPath))
            {
                error = "无法解析磁盘根路径。";
                return false;
            }

            var drive = new DriveInfo(rootPath);
            if (!drive.IsReady)
            {
                error = $"磁盘不可用: {drive.Name}";
                return false;
            }

            var totalBytes = drive.TotalSize;
            var freeBytes = drive.AvailableFreeSpace;
            var usedBytes = totalBytes - freeBytes;
            var usedPercent = totalBytes > 0 ? usedBytes * 100.0 / totalBytes : 0;
            var isAccessible = Directory.Exists(fullPath);
            var canWrite = isAccessible
                ? CanWriteToDirectory(fullPath)
                : CanCreateDirectoryAt(fullPath);

            usage = new DiskUsageInfo(
                DriveName: drive.Name,
                SourcePath: fullPath,
                IsAccessible: isAccessible,
                CanWrite: canWrite,
                TotalBytes: totalBytes,
                UsedBytes: usedBytes,
                FreeBytes: freeBytes,
                TotalGb: Math.Round(totalBytes / 1024d / 1024d / 1024d, 2),
                UsedGb: Math.Round(usedBytes / 1024d / 1024d / 1024d, 2),
                FreeGb: Math.Round(freeBytes / 1024d / 1024d / 1024d, 2),
                UsedPercent: Math.Round(usedPercent, 2));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private sealed record DiskUsageInfo(
        string DriveName,
        string SourcePath,
        bool IsAccessible,
        bool CanWrite,
        long TotalBytes,
        long UsedBytes,
        long FreeBytes,
        double TotalGb,
        double UsedGb,
        double FreeGb,
        double UsedPercent);

    private static bool CanWriteToDirectory(string directoryPath)
    {
        string? probePath = null;
        try
        {
            probePath = Path.Combine(directoryPath, $".cv-write-probe-{Guid.NewGuid():N}.tmp");
            using var stream = new FileStream(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);
            stream.WriteByte(0);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(probePath))
            {
                try
                {
                    if (File.Exists(probePath))
                        File.Delete(probePath);
                }
                catch
                {
                    // Best-effort cleanup; the file is also opened with DeleteOnClose.
                }
            }
        }
    }

    private static bool CanCreateDirectoryAt(string directoryPath)
    {
        var nearestExistingDirectory = directoryPath;
        while (!string.IsNullOrWhiteSpace(nearestExistingDirectory) &&
               !Directory.Exists(nearestExistingDirectory))
        {
            if (File.Exists(nearestExistingDirectory))
                return false;

            nearestExistingDirectory = Path.GetDirectoryName(nearestExistingDirectory);
        }

        if (string.IsNullOrWhiteSpace(nearestExistingDirectory))
            return false;

        string? probePath = null;
        try
        {
            probePath = Path.Combine(nearestExistingDirectory, $".cv-dir-probe-{Guid.NewGuid():N}");
            Directory.CreateDirectory(probePath);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(probePath))
            {
                try
                {
                    if (Directory.Exists(probePath))
                        Directory.Delete(probePath, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup for the temporary directory probe.
                }
            }
        }
    }
}

public sealed class ThemeUpdateRequest
{
    public long? ExpectedRevision { get; set; }
    public string? Theme { get; set; }
}

public sealed class SettingsResetRequest
{
    public long? ExpectedRevision { get; set; }
}
