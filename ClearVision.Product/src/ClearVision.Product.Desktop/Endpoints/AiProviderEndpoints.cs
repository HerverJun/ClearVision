// AiProviderEndpoints.cs
// AI 服务商（连接）管理、上游模型发现、批量添加与地址预览端点
using System.Text.Json;
using ClearVision.Product.Application.Security;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

public static class AiProviderEndpoints
{
    public static IEndpointRouteBuilder MapAiProviderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ai/providers", (AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return Results.Forbid();

            var models = store.GetAll();
            return Results.Ok(store.GetProviders().Select(p => ToProviderResponse(p, models.Count(m => m.ProviderId == p.Id))));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/ai/providers", (AiProviderRequest request, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return Results.Forbid();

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
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPut("/api/ai/providers/{id}", (string id, AiProviderRequest request, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return Results.Forbid();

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
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapDelete("/api/ai/providers/{id}", (string id, AiConfigStore store, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return Results.Forbid();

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

        // 获取上游模型：使用表单草稿（未保存也可）；未提供 Key 时回退到已保存服务商的 Key。
        app.MapPost("/api/ai/providers/discover", async (
            AiProviderDiscoverRequest request,
            AiConfigStore store,
            [FromServices] AiUpstreamModelCatalog catalog,
            HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return Results.Forbid();

            var draft = ToProviderConfig(request);
            if (!string.IsNullOrWhiteSpace(request.ProviderId))
            {
                var stored = store.GetProviderById(request.ProviderId);
                if (stored == null)
                    return Results.NotFound(new { Error = $"服务商 {request.ProviderId} 不存在" });

                if (string.IsNullOrWhiteSpace(draft.ApiKey))
                    draft.ApiKey = stored.ApiKey;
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
                return Results.Forbid();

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
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 地址预览：后端是 URL 规则的单一事实源。
        app.MapPost("/api/ai/endpoint-preview", (AiEndpointPreviewRequest request, HttpContext context) =>
        {
            if (!ClearVisionPermissionPolicies.IsAdmin(context))
                return Results.Forbid();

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
        Protocol = request.Protocol,
        BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? null : request.BaseUrl,
        AuthMode = request.AuthMode,
        AuthHeaderName = request.AuthHeaderName,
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
