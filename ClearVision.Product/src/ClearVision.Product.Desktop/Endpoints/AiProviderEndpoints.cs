// AiProviderEndpoints.cs
// AI 服务商（连接）管理、上游模型发现、批量添加与地址预览端点
using System.Text.Json;
using ClearVision.Product.Application.Security;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Desktop.Endpoints;

public static class AiProviderEndpoints
{
    public static IEndpointRouteBuilder MapAiProviderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ai/providers", (AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "list_ai_providers");

            var models = store.GetAll();
            return Results.Ok(store.GetProviders().Select(p => ToProviderResponse(p, models.Count(m => m.ProviderId == p.Id))));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/ai/providers", (AiProviderRequest request, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "create_ai_provider");

            try
            {
                var provider = ToProviderConfig(request);
                provider.Id = $"provider_{Guid.NewGuid():N}";
                var created = store.AddProvider(provider);
                return Results.Ok(ToProviderResponse(created, 0));
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
            catch (Exception ex)
            {
                return BuildInternalError(context, ex, "AI 服务商配置操作失败，请查看服务端日志。");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPut("/api/ai/providers/{id}", (string id, AiProviderRequest request, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "update_ai_provider");

            try
            {
                var updated = store.UpdateProvider(
                    id,
                    ToProviderConfig(request),
                    SettingsEndpoints.ResolveApiKeyUpdateMode(request.ApiKeyOperation, request.ApiKey));
                return updated == null
                    ? Results.NotFound(new { Error = $"服务商 {id} 不存在" })
                    : Results.Ok(ToProviderResponse(updated, store.GetAll().Count(m => m.ProviderId == id)));
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
            catch (Exception ex)
            {
                return BuildInternalError(context, ex, "AI 服务商配置操作失败，请查看服务端日志。");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapDelete("/api/ai/providers/{id}", (string id, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "delete_ai_provider");

            try
            {
                return store.DeleteProvider(id)
                    ? Results.Ok(new { Message = "服务商已删除" })
                    : Results.NotFound(new { Error = $"服务商 {id} 不存在" });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 获取上游模型：默认按草稿临时凭据请求；仅在显式 useSavedCredentials=true 且目标连接与已保存服务商一致时继承已保存凭据。
        app.MapPost("/api/ai/providers/discover", async (
            AiProviderDiscoverRequest request,
            AiConfigStore store,
            [FromServices] AiUpstreamModelCatalog catalog,
            HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "discover_ai_provider_models");

            var draft = ToProviderConfig(request);
            if (request.UseSavedCredentials)
            {
                if (string.IsNullOrWhiteSpace(request.ProviderId))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "AI_DISCOVER_PROVIDER_REQUIRED",
                        error = "复用已保存凭据时必须指定已保存的服务商 ID。"
                    });
                }

                var providerId = request.ProviderId.Trim();
                var stored = store.GetProviderById(providerId);
                if (stored == null)
                    return Results.NotFound(new { Error = $"服务商 {providerId} 不存在" });

                if (!MatchesStoredProviderBinding(draft, stored))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH",
                        error = "目标连接与已保存服务商配置不一致，禁止复用已保存凭据；请改用临时 API Key 或先保存连接后再发现。"
                    });
                }

                draft.BaseUrl = stored.BaseUrl;
                if (string.IsNullOrWhiteSpace(draft.ApiKey))
                    draft.ApiKey = stored.ApiKey;
                if (string.IsNullOrWhiteSpace(draft.AuthHeaderName))
                    draft.AuthHeaderName = stored.AuthHeaderName;
                draft.ExtraHeaders ??= stored.ExtraHeaders;
                draft.ExtraQuery ??= stored.ExtraQuery;
            }

            var result = await catalog.ListAsync(draft, context.RequestAborted);
            return Results.Ok(new
            {
                ok = result.Ok,
                errorCode = result.ErrorCode,
                message = result.Message,
                statusCode = result.StatusCode,
                latencyMs = result.LatencyMs,
                resolvedUrl = result.ResolvedUrl,
                models = result.Models.Select(m => new
                {
                    id = m.Id,
                    displayName = m.DisplayName,
                    ownedBy = m.OwnedBy,
                    createdAt = m.CreatedAt,
                    contextLength = m.ContextLength,
                    supportsVision = m.SupportsVision,
                    supportsTools = m.SupportsTools,
                    supportsReasoning = m.SupportsReasoning
                })
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/ai/providers/{id}/models/batch", (string id, AiModelBatchRequest request, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "batch_add_ai_models");

            var requested = (request.Models ?? new List<AiModelBatchItem>())
                .Where(item => !string.IsNullOrWhiteSpace(item.Model))
                .ToList();
            if (requested.Count == 0)
                return Results.BadRequest(new { Error = "请至少选择一个模型。" });

            try
            {
                var added = store.AddModelsBatch(id, requested.Select(item => new AiModelConfig
                {
                    Name = string.IsNullOrWhiteSpace(item.Name) ? item.Model!.Trim() : item.Name.Trim(),
                    DisplayName = item.DisplayName,
                    Model = item.Model!.Trim(),
                    TimeoutMs = 120000,
                    WireApi = request.WireApi,
                    RoleBindings = new List<string> { AiModelConfig.RoleGeneration },
                    ModelRole = AiModelConfig.RoleGeneration,
                    IsEnabled = true
                }));

                if (added == null)
                    return Results.NotFound(new { Error = $"服务商 {id} 不存在" });

                return Results.Ok(new
                {
                    added = added.Select(SettingsEndpoints.ToAiModelResponse),
                    skipped = requested.Count - added.Count
                });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildPersistenceError(ex);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
            catch (Exception ex)
            {
                return BuildInternalError(context, ex, "AI 服务商配置操作失败，请查看服务端日志。");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 地址预览：后端是 URL 规则的单一事实源。
        app.MapPost("/api/ai/endpoint-preview", (AiEndpointPreviewRequest request, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return ForbidWithAudit(context, "preview_ai_endpoint");

            var protocol = AiModelConfig.NormalizeProtocol(request.Protocol, request.Provider);
            var wireApi = AiModelConfig.NormalizeWireApi(request.WireApi);
            string? chatUrl = protocol switch
            {
                AiModelConfig.ProtocolAnthropic => AiEndpointResolver.ResolveAnthropicMessagesUrl(request.BaseUrl),
                AiModelConfig.ProtocolOllamaNative => AiEndpointResolver.ResolveOllamaChatUrl(request.BaseUrl),
                AiModelConfig.ProtocolAzureOpenAi => null,
                _ => wireApi == AiModelConfig.WireApiResponses
                    ? AiEndpointResolver.ResolveOpenAiResponsesUrl(request.BaseUrl)
                    : AiEndpointResolver.ResolveOpenAiChatUrl(request.BaseUrl)
            };
            var modelsUrl = AiEndpointResolver.ResolveModelsUrl(protocol, request.BaseUrl);
            return Results.Ok(new
            {
                protocol,
                chatUrl = chatUrl == null ? null : AiSecretSanitizer.Redact(chatUrl),
                modelsUrl = modelsUrl == null ? null : AiSecretSanitizer.Redact(modelsUrl),
                modelsSupported = modelsUrl != null
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        return app;
    }

    private static AiProviderConfig ToProviderConfig(AiProviderRequest request) => new()
    {
        Name = request.Name ?? string.Empty,
        Provider = request.Provider ?? string.Empty,
        Protocol = string.IsNullOrWhiteSpace(request.Protocol) ? null : request.Protocol.Trim(),
        BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? null : request.BaseUrl.Trim(),
        AuthMode = string.IsNullOrWhiteSpace(request.AuthMode) ? null : request.AuthMode.Trim(),
        AuthHeaderName = string.IsNullOrWhiteSpace(request.AuthHeaderName) ? null : request.AuthHeaderName.Trim(),
        ApiKey = request.ApiKey ?? string.Empty,
        ExtraHeaders = SettingsEndpoints.CloneStringMap(request.ExtraHeaders),
        ExtraQuery = SettingsEndpoints.CloneStringMap(request.ExtraQuery),
        ExtraBody = SettingsEndpoints.CloneJsonMap(request.ExtraBody)
    };

    private static object ToProviderResponse(AiProviderConfig p, int modelCount) => new
    {
        p.Id,
        p.Name,
        p.Provider,
        p.Protocol,
        baseUrl = AiSecretSanitizer.Redact(p.BaseUrl ?? string.Empty),
        p.AuthMode,
        p.AuthHeaderName,
        hasApiKey = !string.IsNullOrWhiteSpace(p.ApiKey),
        apiKeyMasked = AiSecretSanitizer.MaskApiKey(!string.IsNullOrWhiteSpace(p.ApiKey)),
        extraHeaders = SettingsEndpoints.MaskSensitiveStringMap(p.ExtraHeaders),
        extraQuery = SettingsEndpoints.MaskSensitiveStringMap(p.ExtraQuery),
        extraBody = SettingsEndpoints.MaskSensitiveJsonMap(p.ExtraBody),
        modelCount,
        p.CreatedAt,
        p.UpdatedAt
    };

    private static bool MatchesStoredProviderBinding(AiProviderConfig draft, AiProviderConfig stored)
    {
        var draftProtocol = AiModelConfig.NormalizeProtocol(draft.Protocol, draft.Provider);
        var storedProtocol = AiModelConfig.NormalizeProtocol(stored.Protocol, stored.Provider);
        if (!string.Equals(draftProtocol, storedProtocol, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!MatchesBoundBaseUrl(draftProtocol, draft.BaseUrl, storedProtocol, stored.BaseUrl))
            return false;

        var draftAuthMode = AiModelConfig.NormalizeAuthMode(draft.AuthMode, draftProtocol);
        var storedAuthMode = AiModelConfig.NormalizeAuthMode(stored.AuthMode, storedProtocol);
        if (!string.Equals(draftAuthMode, storedAuthMode, StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.Equals(draftAuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(draft.AuthHeaderName))
        {
            var storedHeaderName = AiModelConfig.NormalizeAuthHeaderName(
                stored.AuthHeaderName,
                storedAuthMode,
                storedProtocol);
            if (!string.Equals(draft.AuthHeaderName.Trim(), storedHeaderName, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static bool MatchesBoundBaseUrl(
        string draftProtocol,
        string? draftBaseUrl,
        string storedProtocol,
        string? storedBaseUrl)
    {
        var draftModelsUrl = AiEndpointResolver.ResolveModelsUrl(draftProtocol, draftBaseUrl);
        var storedModelsUrl = AiEndpointResolver.ResolveModelsUrl(storedProtocol, storedBaseUrl);
        if (AreBoundEndpointsEqual(draftModelsUrl, storedModelsUrl, draftBaseUrl, storedBaseUrl))
            return true;

        if (string.IsNullOrWhiteSpace(storedBaseUrl))
            return false;

        var redactedStoredBaseUrl = AiSecretSanitizer.Redact(storedBaseUrl);
        if (string.Equals(redactedStoredBaseUrl, storedBaseUrl, StringComparison.Ordinal))
            return false;

        var redactedModelsUrl = AiEndpointResolver.ResolveModelsUrl(storedProtocol, redactedStoredBaseUrl);
        return AreBoundEndpointsEqual(draftModelsUrl, redactedModelsUrl, draftBaseUrl, redactedStoredBaseUrl);
    }

    private static bool AreBoundEndpointsEqual(
        string? draftModelsUrl,
        string? storedModelsUrl,
        string? draftBaseUrl,
        string? storedBaseUrl)
    {
        if ((draftModelsUrl == null) != (storedModelsUrl == null))
            return false;

        var (draftRawPath, draftRawQuery) = SplitNormalizedUrl(draftBaseUrl);
        var (storedRawPath, storedRawQuery) = SplitNormalizedUrl(storedBaseUrl);
        if (!string.Equals(draftRawQuery, storedRawQuery, StringComparison.Ordinal))
            return false;

        if (draftModelsUrl == null)
            return string.Equals(draftRawPath, storedRawPath, StringComparison.OrdinalIgnoreCase);

        return string.Equals(draftModelsUrl, storedModelsUrl, StringComparison.OrdinalIgnoreCase);
    }

    private static (string Path, string Query) SplitNormalizedUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return (string.Empty, string.Empty);

        var trimmed = url.Trim();
        var queryIndex = trimmed.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex < 0)
            return (trimmed.TrimEnd('/'), string.Empty);

        return (trimmed[..queryIndex].TrimEnd('/'), trimmed[queryIndex..]);
    }

    private static IResult ForbidWithAudit(HttpContext context, string action)
    {
        var logger = context.RequestServices
            .GetService<ILoggerFactory>()
            ?.CreateLogger("ClearVision.Product.Desktop.SecurityAudit");
        logger?.LogWarning(
            "[SecurityAudit] 403 Forbidden: Action={Action} Method={Method} Path={Path} User={User} Role={Role} TraceId={TraceId}",
            action,
            context.Request.Method,
            context.Request.Path.Value,
            EndpointPermissionGuards.GetAuthenticatedUserName(context),
            EndpointPermissionGuards.GetCurrentRole(context) ?? "<anonymous>",
            context.TraceIdentifier);
        return Results.Forbid();
    }

    private static IResult BuildInternalError(HttpContext context, Exception ex, string message)
    {
        var logger = context.RequestServices
            .GetService<ILoggerFactory>()
            ?.CreateLogger("ClearVision.Product.Desktop.AiProviderEndpoints");
        logger?.LogError(
            ex,
            "[AiProviderAPI] Operation failed on {Method} {Path} TraceId={TraceId}",
            context.Request.Method,
            context.Request.Path.Value,
            context.TraceIdentifier);
        return Results.Json(
            new
            {
                code = "AI_PROVIDER_INTERNAL_ERROR",
                message,
                traceId = context.TraceIdentifier
            },
            statusCode: StatusCodes.Status500InternalServerError);
    }

    private static IResult BuildPersistenceError(AiConfigPersistenceException ex) =>
        Results.Json(new
        {
            errorCode = ex.ErrorCode,
            publicMessage = ex.PublicMessage,
            retryable = ex.Retryable,
            stage = ex.Stage,
            metadataOnly = true
        }, statusCode: StatusCodes.Status503ServiceUnavailable);
}

public class AiProviderRequest
{
    public string? Name { get; set; }
    public string? Provider { get; set; }
    public string? Protocol { get; set; }
    public string? BaseUrl { get; set; }
    public string? AuthMode { get; set; }
    public string? AuthHeaderName { get; set; }
    public string? ApiKey { get; set; }
    public string? ApiKeyOperation { get; set; }
    public Dictionary<string, string>? ExtraHeaders { get; set; }
    public Dictionary<string, string>? ExtraQuery { get; set; }
    public Dictionary<string, JsonElement>? ExtraBody { get; set; }
}

public class AiProviderDiscoverRequest : AiProviderRequest
{
    public string? ProviderId { get; set; }
    public bool UseSavedCredentials { get; set; }
}

public class AiModelBatchRequest
{
    public string? WireApi { get; set; }
    public List<AiModelBatchItem>? Models { get; set; }
}

public class AiModelBatchItem
{
    public string? Model { get; set; }
    public string? Name { get; set; }
    public string? DisplayName { get; set; }
}

public class AiEndpointPreviewRequest
{
    public string? Provider { get; set; }
    public string? Protocol { get; set; }
    public string? BaseUrl { get; set; }
    public string? WireApi { get; set; }
}
