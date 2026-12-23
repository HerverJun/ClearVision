// AiProviderEndpoints.cs
// AI 服务商目录、服务商 CRUD、上游模型发现与批量添加端点
using System.Text.Json;
using System.Text.RegularExpressions;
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
    private static readonly Regex PrintableAsciiKeyRegex = new(@"^[\x21-\x7E]+$", RegexOptions.Compiled);
    private static readonly Regex EnvAssignmentPrefixRegex = new(@"^[A-Z][A-Z0-9_]{2,}=", RegexOptions.Compiled);

    public static IEndpointRouteBuilder MapAiProviderEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ai/catalog", () => Results.Ok(new
        {
            presets = AiProviderCatalog.Presets,
            customProtocols = AiProviderCatalog.CustomProtocols
        }))
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapGet("/api/ai/providers", (AiConfigStore store) =>
        {
            var models = store.GetAll();
            return Results.Ok(store.GetProviders().Select(p => ToProviderResponse(p, models.Count(m => m.ProviderId == p.Id))));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/ai/providers", (AiProviderRequest request, AiConfigStore store, HttpContext context) =>
        {
            if (TryValidateApiKeyFormat(request.ApiKey, out var keyError))
                return Results.BadRequest(new { Error = keyError });
            if (!AiEndpointResolver.TryValidateHttpBaseUrl(request.BaseUrl, allowEmpty: true, out var urlError))
                return Results.BadRequest(new { Error = urlError });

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
            var keyMode = SettingsEndpoints.ResolveApiKeyUpdateMode(request.ApiKeyOperation, request.ApiKey);
            if (keyMode == AiApiKeyUpdateMode.Replace && TryValidateApiKeyFormat(request.ApiKey, out var keyError))
                return Results.BadRequest(new { Error = keyError });
            var existingForUrl = store.GetProviderById(id);
            var isUnchangedRedactedUrl = existingForUrl != null &&
                !string.IsNullOrWhiteSpace(request.BaseUrl) &&
                !string.IsNullOrWhiteSpace(existingForUrl.BaseUrl) &&
                string.Equals(request.BaseUrl.Trim(), AiSecretSanitizer.Redact(existingForUrl.BaseUrl), StringComparison.Ordinal);
            if (!isUnchangedRedactedUrl && !AiEndpointResolver.TryValidateHttpBaseUrl(request.BaseUrl, allowEmpty: true, out var urlError))
                return Results.BadRequest(new { Error = urlError });

            try
            {
                var updated = store.UpdateProvider(id, ToProviderConfig(request), keyMode);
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

        app.MapDelete("/api/ai/providers/{id}", (string id, [FromQuery] bool? cascade, AiConfigStore store) =>
        {
            try
            {
                return store.DeleteProvider(id, cascade == true)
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

        // 上游模型发现：支持草稿 Key（含未保存的新 Key）或同地址复用已保存服务商凭据。
        app.MapPost("/api/ai/providers/discover", async (
            AiProviderDiscoverRequest request,
            AiConfigStore store,
            [FromServices] AiUpstreamModelCatalog catalog,
            HttpContext context) =>
        {
            var draft = ToProviderConfig(request);
            var hasDraftKey = !string.IsNullOrWhiteSpace(request.ApiKey);
            if (!hasDraftKey && request.UseSavedCredentials)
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

                if (!MatchesStoredProviderTarget(request, draft, stored))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "AI_DISCOVER_CREDENTIAL_TARGET_MISMATCH",
                        error = "目标连接与已保存服务商配置不一致，禁止复用已保存凭据；请先保存服务商或直接填入临时 API Key。"
                    });
                }

                // 锁定为已保存服务商的完整副本，避免请求中的 presetId / extraHeaders / extraQuery 篡改外联目标。
                draft = stored.Clone();
            }

            draft.Normalize();
            if (!AiEndpointResolver.TryValidateHttpBaseUrl(draft.BaseUrl, allowEmpty: true, out var discoverUrlError))
                return Results.BadRequest(new { errorCode = "base_url_error", error = discoverUrlError });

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
                    WireApi = string.IsNullOrWhiteSpace(request.WireApi) ? null : request.WireApi,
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

        return app;
    }

    private static bool TryValidateApiKeyFormat(string? apiKey, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrEmpty(apiKey))
            return false;

        var trimmed = apiKey.Trim();
        if (trimmed.Length == 0)
            return false;

        if ((trimmed.StartsWith('"') && trimmed.EndsWith('"')) ||
            (trimmed.StartsWith('\'') && trimmed.EndsWith('\'')))
        {
            error = "API Key 不能包含首尾引号，请仅粘贴密钥本身。";
            return true;
        }

        if (EnvAssignmentPrefixRegex.IsMatch(trimmed))
        {
            error = "检测到环境变量赋值格式（如 KEY=value），请仅粘贴密钥本身。";
            return true;
        }

        if (!PrintableAsciiKeyRegex.IsMatch(trimmed))
        {
            error = "API Key 包含空格或非 ASCII 字符，请检查是否误粘贴了多余内容。";
            return true;
        }

        return false;
    }

    private static AiProviderConfig ToProviderConfig(AiProviderRequest request)
    {
        var config = new AiProviderConfig
        {
            PresetId = request.PresetId,
            Name = request.Name ?? string.Empty,
            Provider = request.Provider ?? string.Empty,
            Protocol = string.IsNullOrWhiteSpace(request.Protocol) ? null : request.Protocol.Trim(),
            DefaultWireApi = string.IsNullOrWhiteSpace(request.DefaultWireApi) ? null : request.DefaultWireApi.Trim(),
            BaseUrl = request.BaseUrl == null ? null : request.BaseUrl.Trim(),
            AuthMode = string.IsNullOrWhiteSpace(request.AuthMode) ? null : request.AuthMode.Trim(),
            AuthHeaderName = string.IsNullOrWhiteSpace(request.AuthHeaderName) ? null : request.AuthHeaderName.Trim(),
            ApiKey = request.ApiKey?.Trim() ?? string.Empty,
            ExtraHeaders = SettingsEndpoints.CloneStringMap(request.ExtraHeaders),
            ExtraQuery = SettingsEndpoints.CloneStringMap(request.ExtraQuery),
            ExtraBody = SettingsEndpoints.CloneJsonMap(request.ExtraBody)
        };

        if (!string.IsNullOrWhiteSpace(request.ApiFormat))
            AiProviderCatalog.ApplyCustomProtocol(config, request.ApiFormat);

        return config;
    }

    private static object ToProviderResponse(AiProviderConfig p, int modelCount)
    {
        var protocol = AiModelConfig.NormalizeProtocol(p.Protocol, p.Provider);
        var defaultWireApi = AiModelConfig.NormalizeWireApi(p.DefaultWireApi);
        return new
        {
            p.Id,
            p.PresetId,
            p.Name,
            p.Provider,
            protocol,
            defaultWireApi,
            apiFormat = AiProviderCatalog.ResolveApiFormat(protocol, defaultWireApi),
            baseUrl = AiSecretSanitizer.Redact(p.BaseUrl ?? string.Empty),
            p.AuthMode,
            p.AuthHeaderName,
            hasApiKey = !string.IsNullOrWhiteSpace(p.ApiKey),
            apiKeyMasked = AiSecretSanitizer.MaskApiKey(!string.IsNullOrWhiteSpace(p.ApiKey)),
            supportsModelDiscovery = protocol != AiModelConfig.ProtocolAzureOpenAi,
            supportsAgentV2 = protocol == AiModelConfig.ProtocolOpenAiCompatible,
            modelCount,
            p.CreatedAt,
            p.UpdatedAt
        };
    }

    private static bool MatchesStoredProviderTarget(
        AiProviderDiscoverRequest request,
        AiProviderConfig draft,
        AiProviderConfig stored)
    {
        var storedProtocol = AiModelConfig.NormalizeProtocol(stored.Protocol, stored.Provider);
        var hasExplicitProtocol = !string.IsNullOrWhiteSpace(request.Protocol) ||
                                  !string.IsNullOrWhiteSpace(request.ApiFormat) ||
                                  !string.IsNullOrWhiteSpace(request.Provider);
        var draftProtocol = hasExplicitProtocol
            ? AiModelConfig.NormalizeProtocol(draft.Protocol, draft.Provider)
            : storedProtocol;
        if (!string.Equals(draftProtocol, storedProtocol, StringComparison.OrdinalIgnoreCase))
            return false;

        var draftModelsUrl = AiEndpointResolver.ResolveModelsUrl(draftProtocol, draft.BaseUrl);
        var storedModelsUrl = AiEndpointResolver.ResolveModelsUrl(storedProtocol, stored.BaseUrl);
        var urlMatches = string.Equals(draftModelsUrl, storedModelsUrl, StringComparison.OrdinalIgnoreCase);
        if (!urlMatches && !string.IsNullOrWhiteSpace(stored.BaseUrl))
        {
            var redactedUrl = AiEndpointResolver.ResolveModelsUrl(storedProtocol, AiSecretSanitizer.Redact(stored.BaseUrl));
            urlMatches = string.Equals(draftModelsUrl, redactedUrl, StringComparison.OrdinalIgnoreCase);
        }

        if (!urlMatches)
            return false;

        var storedAuthMode = AiModelConfig.NormalizeAuthMode(stored.AuthMode, storedProtocol);
        if (!string.IsNullOrWhiteSpace(request.AuthMode) || !string.IsNullOrWhiteSpace(request.ApiFormat))
        {
            var draftAuthMode = AiModelConfig.NormalizeAuthMode(draft.AuthMode, draftProtocol);
            if (!string.Equals(draftAuthMode, storedAuthMode, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (string.Equals(storedAuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(request.AuthHeaderName))
        {
            var storedHeader = AiModelConfig.NormalizeAuthHeaderName(stored.AuthHeaderName, storedAuthMode, storedProtocol);
            if (!string.Equals(request.AuthHeaderName.Trim(), storedHeader, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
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
            new { code = "AI_PROVIDER_INTERNAL_ERROR", message, traceId = context.TraceIdentifier },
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
    public string? PresetId { get; set; }
    public string? ApiFormat { get; set; }
    public string? Name { get; set; }
    public string? Provider { get; set; }
    public string? Protocol { get; set; }
    public string? DefaultWireApi { get; set; }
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
