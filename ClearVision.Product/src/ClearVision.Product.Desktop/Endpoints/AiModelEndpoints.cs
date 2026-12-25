// AiModelEndpoints.cs
// AI 多模型管理、角色路由与连通性测试端点

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using ClearVision.Product.Infrastructure.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

public static class AiModelEndpoints
{
    public static IEndpointRouteBuilder MapAiModelEndpoints(this IEndpointRouteBuilder app)
    {
        // 获取所有模型（不含 ApiKey；非管理员仅返回安全子集）
        app.MapGet("/api/ai/models", (AiConfigStore configStore, HttpContext context) =>
        {
            var models = configStore.GetAll();
            var result = ClearVisionPermissionPolicies.IsAdmin(context)
                ? models.Select(ToAiModelResponse)
                : models.Select(ToSafeAiModelResponse);
            return Results.Ok(result);
        });

        app.MapGet("/api/ai/routing", (AiConfigStore configStore) =>
        {
            var routing = configStore.GetRoleRouting();
            return Results.Ok(new
            {
                activeModelId = routing.ActiveModelId
            });
        });

        app.MapPut("/api/ai/routing", (AiRoleRoutingRequest request, AiConfigStore configStore) =>
        {
            try
            {
                var updated = configStore.UpdateRoleRouting(new AiRoleRoutingUpdate(
                    ActiveModelId: request.ActiveModelId));
                return Results.Ok(new
                {
                    activeModelId = updated.ActiveModelId
                });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildAiConfigPersistenceError(ex);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/ai/models", (AiModelCreateRequest request, AiConfigStore configStore) =>
        {
            try
            {
                var model = new AiModelConfig
                {
                    Id = $"model_{Guid.NewGuid():N}",
                    Name = request.Name ?? "新建模型",
                    DisplayName = request.DisplayName,
                    Provider = request.Provider ?? AiModelConfig.GetLegacyProviderByProtocol(request.Protocol),
                    ProviderId = request.ProviderId,
                    ApiKey = request.ApiKey ?? "",
                    Model = request.Model ?? string.Empty,
                    BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? null : request.BaseUrl,
                    TimeoutMs = request.TimeoutMs > 0 ? request.TimeoutMs : 120000,
                    Protocol = request.Protocol,
                    WireApi = request.WireApi,
                    AuthMode = request.AuthMode,
                    AuthHeaderName = request.AuthHeaderName,
                    ExtraHeaders = CloneStringMap(request.ExtraHeaders),
                    ExtraQuery = CloneStringMap(request.ExtraQuery),
                    ExtraBody = CloneJsonMap(request.ExtraBody),
                    RoleBindings = CloneStringList(request.RoleBindings),
                    ModelRole = request.ModelRole,
                    Priority = request.Priority,
                    Remark = request.Remark,
                    IsActive = false,
                    IsEnabled = request.IsEnabled ?? true,
                    Capabilities = request.Capabilities?.Clone(),
                    Reasoning = request.Reasoning?.Clone()
                };
                configStore.Add(model);
                return Results.Ok(new { Message = "模型已创建", model.Id });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildAiConfigPersistenceError(ex);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 更新指定模型（仅更新模型自身属性，不写穿服务商连接）
        app.MapPut("/api/ai/models/{id}", (string id, AiModelUpdateRequest request, AiConfigStore configStore) =>
        {
            try
            {
                var updated = new AiModelConfig
                {
                    Name = request.Name ?? string.Empty,
                    DisplayName = request.DisplayName,
                    ProviderId = request.ProviderId,
                    BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? null : request.BaseUrl.Trim(),
                    Model = request.Model ?? string.Empty,
                    TimeoutMs = request.TimeoutMs,
                    WireApi = request.WireApi,
                    ExtraBody = CloneJsonMap(request.ExtraBody),
                    RoleBindings = CloneStringList(request.RoleBindings),
                    ModelRole = request.ModelRole,
                    Priority = request.Priority,
                    Remark = request.Remark,
                    IsEnabled = request.IsEnabled ?? false,
                    Capabilities = request.Capabilities?.Clone(),
                    Reasoning = request.Reasoning?.Clone()
                };
                var result = configStore.Update(
                    id,
                    updated,
                    updateIsEnabled: request.IsEnabled.HasValue,
                    updateExtraBody: request.ExtraBody != null);
                if (result == null)
                    return Results.NotFound(new { Error = $"模型 {id} 不存在" });

                return Results.Ok(new { Message = "模型已更新", model = ToAiModelResponse(result) });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildAiConfigPersistenceError(ex);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 删除指定模型
        app.MapDelete("/api/ai/models/{id}", (string id, AiConfigStore configStore) =>
        {
            try
            {
                var ok = configStore.Delete(id);
                return ok
                    ? Results.Ok(new { Message = "模型已删除" })
                    : Results.NotFound(new { Error = $"模型 {id} 不存在" });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildAiConfigPersistenceError(ex);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 设为激活模型
        app.MapPost("/api/ai/models/{id}/activate", (string id, AiConfigStore configStore) =>
        {
            try
            {
                var ok = configStore.SetActive(id);
                return ok
                    ? Results.Ok(new { Message = "已切换激活模型" })
                    : Results.NotFound(new { Error = $"模型 {id} 不存在" });
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildAiConfigPersistenceError(ex);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        // 测试指定模型的连接（使用所属服务商的真实 Key，不影响全局 active 状态）
        // AI model connection tests only call the configured LLM endpoint and do not touch RuntimePreview, Station, camera, PLC, or deployment.
        app.MapPost("/api/ai/models/{id}/test", async (string id, AiConfigStore configStore, AiApiClient apiClient, HttpContext context) =>
        {
            var model = configStore.GetById(id);
            if (model == null)
            {
                return Results.NotFound(BuildAiModelConnectionResult(
                    connectionOk: false,
                    statusCode: null,
                    errorCode: "model_config_not_found",
                    latencyMs: 0,
                    sanitizedMessage: $"Model config {id} not found.",
                    provider: string.Empty,
                    modelName: string.Empty,
                    protocol: string.Empty,
                    wireApi: string.Empty));
            }

            var testResult = await TestAiModelConnectionAsync(model, apiClient, context.RequestAborted);
            try
            {
                configStore.UpdateTestStatus(
                    id,
                    testResult.ConnectionOk ? "ok" : "failed",
                    DateTimeOffset.UtcNow,
                    testResult.LatencyMs);
            }
            catch (AiConfigPersistenceException ex)
            {
                return BuildAiConfigPersistenceError(ex);
            }

            return Results.Ok(testResult);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        return app;
    }

    internal static bool IsSuccessfulAiHealthCheck(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return false;

        var trimmed = StripMarkdownJsonFence(content.Trim());
        try
        {
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("ok", out var ok) &&
                ok.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static AiApiKeyUpdateMode ResolveApiKeyUpdateMode(string? apiKeyOperation, string? apiKey)
    {
        var normalized = string.IsNullOrWhiteSpace(apiKeyOperation)
            ? (string.IsNullOrWhiteSpace(apiKey) ? "keep" : "replace")
            : apiKeyOperation.Trim().ToLowerInvariant().Replace("_", "-");

        return normalized switch
        {
            "clear" => AiApiKeyUpdateMode.Clear,
            "replace" or "new" => string.IsNullOrWhiteSpace(apiKey) ? AiApiKeyUpdateMode.Keep : AiApiKeyUpdateMode.Replace,
            "keep" => AiApiKeyUpdateMode.Keep,
            _ => string.IsNullOrWhiteSpace(apiKey) ? AiApiKeyUpdateMode.Keep : AiApiKeyUpdateMode.Replace
        };
    }

    internal static object ToAiModelResponse(AiModelConfig m) => new
    {
        m.Id,
        m.Name,
        m.DisplayName,
        m.Provider,
        m.ProviderId,
        hasApiKey = !string.IsNullOrWhiteSpace(m.ApiKey),
        apiKeyMasked = AiSecretSanitizer.MaskApiKey(!string.IsNullOrWhiteSpace(m.ApiKey)),
        m.Model,
        baseUrl = AiSecretSanitizer.Redact(m.BaseUrl ?? ""),
        m.TimeoutMs,
        m.IsActive,
        m.IsEnabled,
        m.Protocol,
        m.WireApi,
        m.AuthMode,
        m.AuthHeaderName,
        ExtraHeaders = MaskSensitiveStringMap(m.ExtraHeaders),
        ExtraQuery = MaskSensitiveStringMap(m.ExtraQuery),
        ExtraBody = MaskSensitiveJsonMap(m.ExtraBody),
        ModelExtraBody = MaskSensitiveJsonMap(m.ModelExtraBody),
        m.RoleBindings,
        m.ModelRole,
        m.Priority,
        m.Remark,
        m.CreatedAt,
        m.UpdatedAt,
        m.LastTestStatus,
        m.LastTestAt,
        m.LastTestLatencyMs,
        m.Capabilities,
        m.Reasoning,
        supportsAgentV2 = string.Equals(AiModelConfig.NormalizeProtocol(m.Protocol, m.Provider), AiModelConfig.ProtocolOpenAiCompatible, StringComparison.OrdinalIgnoreCase)
    };

    internal static Dictionary<string, string>? MaskSensitiveStringMap(Dictionary<string, string>? values)
    {
        if (values == null)
            return null;

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in values)
        {
            result[item.Key] = IsSensitiveAiConfigKey(item.Key)
                ? "<redacted>"
                : AiSecretSanitizer.Redact(item.Value);
        }

        return result;
    }

    internal static Dictionary<string, JsonElement>? MaskSensitiveJsonMap(Dictionary<string, JsonElement>? values)
    {
        if (values == null)
            return null;

        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in values)
        {
            result[item.Key] = IsSensitiveAiConfigKey(item.Key)
                ? JsonSerializer.SerializeToElement("<redacted>")
                : RedactJsonElement(item.Value);
        }

        return result;
    }

    internal static Dictionary<string, string>? CloneStringMap(Dictionary<string, string>? source)
    {
        if (source == null)
            return null;

        return source.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    internal static Dictionary<string, JsonElement>? CloneJsonMap(Dictionary<string, JsonElement>? source)
    {
        if (source == null)
            return null;

        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in source)
        {
            result[kv.Key] = kv.Value.Clone();
        }

        return result;
    }

    private static List<string>? CloneStringList(List<string>? source)
    {
        if (source == null)
            return null;

        return new List<string>(source);
    }

    private static object ToSafeAiModelResponse(AiModelConfig m) => new
    {
        m.Id,
        displayName = string.IsNullOrWhiteSpace(m.DisplayName) ? m.Name : m.DisplayName,
        m.Provider,
        m.Model,
        m.ModelRole,
        m.IsEnabled,
        m.IsActive,
        m.Capabilities
    };

    private static IResult BuildAiConfigPersistenceError(AiConfigPersistenceException ex) =>
        Results.Json(new
        {
            errorCode = ex.ErrorCode,
            publicMessage = ex.PublicMessage,
            retryable = ex.Retryable,
            stage = ex.Stage,
            metadataOnly = true
        }, statusCode: StatusCodes.Status503ServiceUnavailable);

    private static string StripMarkdownJsonFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
            return text;

        var firstNewLine = text.IndexOf('\n');
        if (firstNewLine < 0)
            return text;

        var closingFence = text.LastIndexOf("```", StringComparison.Ordinal);
        if (closingFence <= firstNewLine)
            return text;

        return text[(firstNewLine + 1)..closingFence].Trim();
    }

    private static async Task<AiModelTestConnectionResult> TestAiModelConnectionAsync(
        AiModelConfig model,
        AiApiClient apiClient,
        CancellationToken cancellationToken)
    {
        var protocol = AiModelConfig.NormalizeProtocol(model.Protocol, model.Provider);
        var wireApi = AiModelConfig.NormalizeWireApi(model.WireApi);
        var authMode = AiModelConfig.NormalizeAuthMode(model.AuthMode, protocol);
        var timeoutMs = Math.Clamp(model.TimeoutMs <= 0 ? 120_000 : model.TimeoutMs, 1_000, 300_000);

        if (authMode != AiModelConfig.AuthModeNone && string.IsNullOrWhiteSpace(model.ApiKey))
        {
            return BuildAiModelConnectionResult(
                false,
                null,
                "missing_api_key",
                0,
                "API key is required for this auth mode.",
                model.Provider,
                model.Model,
                protocol,
                wireApi);
        }

        if (string.IsNullOrWhiteSpace(model.BaseUrl))
        {
            var requiresExplicitBaseUrl =
                protocol != AiModelConfig.ProtocolOllamaNative
                && (!string.IsNullOrWhiteSpace(model.ProviderId)
                    || !string.Equals((model.Provider ?? string.Empty).Trim(), "OpenAI", StringComparison.OrdinalIgnoreCase));
            if (requiresExplicitBaseUrl)
            {
                return BuildAiModelConnectionResult(
                    false,
                    null,
                    "base_url_error",
                    0,
                    "未配置上游连接地址 (BaseUrl)，请先填写并保存有效的绝对 URL。",
                    model.Provider,
                    model.Model,
                    protocol,
                    wireApi);
            }
        }
        else if (!AiEndpointResolver.TryValidateHttpBaseUrl(model.BaseUrl, allowEmpty: false, out var urlError))
        {
            return BuildAiModelConnectionResult(
                false,
                null,
                "base_url_error",
                0,
                urlError,
                model.Provider,
                model.Model,
                protocol,
                wireApi);
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
            var options = model.ToGenerationOptions();
            options.MaxRetries = 0;
            options.MaxTokens = 128;
            options.Temperature = 0;
            options.AllowReasoningJsonFallback = false;

            var response = await apiClient.StreamCompleteAsync(
                "You are a connection health-check assistant. Respond only with valid JSON.",
                new List<ChatMessage> { new("user", "Reply with a JSON object exactly: {\"ok\": true}") },
                _ => { },
                options,
                timeoutCts.Token);

            stopwatch.Stop();
            if (!IsSuccessfulAiHealthCheck(response.Content))
            {
                return BuildAiModelConnectionResult(
                    false,
                    null,
                    "bad_response",
                    Elapsed(stopwatch),
                    "AI response did not match the expected JSON health-check shape; 不是预期的 JSON health-check 响应.",
                    model.Provider,
                    model.Model,
                    protocol,
                    wireApi);
            }

            return BuildAiModelConnectionResult(
                true,
                200,
                "ok",
                Elapsed(stopwatch),
                "Connection succeeded.",
                model.Provider,
                model.Model,
                protocol,
                wireApi);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            var statusCode = ex.StatusCode.HasValue ? (int?)ex.StatusCode.Value : null;
            return BuildAiModelConnectionResult(
                false,
                statusCode,
                ClassifyHttpConnectionError(statusCode),
                Elapsed(stopwatch),
                AiSecretSanitizer.RedactException(ex),
                model.Provider,
                model.Model,
                protocol,
                wireApi);
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            stopwatch.Stop();
            return BuildAiModelConnectionResult(
                false,
                null,
                "timeout",
                Elapsed(stopwatch),
                "Connection test timed out.",
                model.Provider,
                model.Model,
                protocol,
                wireApi);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return BuildAiModelConnectionResult(
                false,
                null,
                ClassifyNonHttpConnectionError(ex),
                Elapsed(stopwatch),
                AiSecretSanitizer.RedactException(ex),
                model.Provider,
                model.Model,
                protocol,
                wireApi);
        }
    }

    private static AiModelTestConnectionResult BuildAiModelConnectionResult(
        bool connectionOk,
        int? statusCode,
        string errorCode,
        int latencyMs,
        string sanitizedMessage,
        string? provider,
        string modelName,
        string protocol,
        string wireApi)
    {
        var safeMessage = AiSecretSanitizer.Redact(sanitizedMessage);
        return new AiModelTestConnectionResult
        {
            ConnectionOk = connectionOk,
            Success = connectionOk,
            StatusCode = statusCode,
            ErrorCode = errorCode,
            LatencyMs = latencyMs,
            SanitizedMessage = safeMessage,
            Message = safeMessage,
            Provider = provider ?? string.Empty,
            ModelName = modelName,
            Protocol = protocol,
            WireApi = wireApi
        };
    }

    private static string ClassifyHttpConnectionError(int? statusCode)
    {
        return statusCode switch
        {
            401 or 403 => "auth_failed",
            404 => "model_not_found",
            >= 500 => "provider_error",
            _ => "http_error"
        };
    }

    private static string ClassifyNonHttpConnectionError(Exception exception)
    {
        var message = exception.Message;
        if (exception is UriFormatException ||
            message.Contains("url", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("uri", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("baseurl", StringComparison.OrdinalIgnoreCase))
        {
            return "base_url_error";
        }

        return "response_format_error";
    }

    private static int Elapsed(Stopwatch stopwatch) =>
        (int)Math.Clamp(stopwatch.ElapsedMilliseconds, 0, int.MaxValue);

    private static JsonElement RedactJsonElement(JsonElement value)
    {
        var redactedRaw = AiSecretSanitizer.Redact(value.GetRawText());
        try
        {
            return JsonSerializer.Deserialize<JsonElement>(redactedRaw).Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(AiSecretSanitizer.Redact(value.ToString()));
        }
    }

    private static bool IsSensitiveAiConfigKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        var normalized = key.Trim()
            .Replace("_", "-", StringComparison.Ordinal)
            .ToLowerInvariant();
        return normalized is "authorization"
            or "x-api-key"
            or "ocp-apim-subscription-key"
            or "api-key"
            or "apikey"
            or "api-key-id"
            or "token"
            or "access-token"
            or "refresh-token"
            or "secret"
            or "client-secret"
            or "password"
            or "signature"
            or "sig" ||
            normalized.Contains("auth", StringComparison.Ordinal) ||
            normalized.Contains("credential", StringComparison.Ordinal) ||
            normalized.Contains("subscription-key", StringComparison.Ordinal) ||
            normalized.Contains("token", StringComparison.Ordinal) ||
            normalized.Contains("secret", StringComparison.Ordinal) ||
            normalized.Contains("password", StringComparison.Ordinal) ||
            normalized.Contains("api-key", StringComparison.Ordinal) ||
            normalized.Contains("apikey", StringComparison.Ordinal);
    }

    private sealed class AiModelTestConnectionResult
    {
        public bool ConnectionOk { get; init; }
        public bool Success { get; init; }
        public int? StatusCode { get; init; }
        public string ErrorCode { get; init; } = string.Empty;
        public int LatencyMs { get; init; }
        public string SanitizedMessage { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public string Provider { get; init; } = string.Empty;
        public string ModelName { get; init; } = string.Empty;
        public string Protocol { get; init; } = string.Empty;
        public string WireApi { get; init; } = string.Empty;
    }
}

/// <summary>创建模型请求</summary>
public class AiModelCreateRequest
{
    public string? Name { get; set; }
    public string? DisplayName { get; set; }
    public string? Provider { get; set; }
    public string? ProviderId { get; set; }
    public string? ApiKey { get; set; }
    public string? ApiKeyOperation { get; set; }
    public string? Model { get; set; }
    public string? BaseUrl { get; set; }
    public int TimeoutMs { get; set; }
    public string? Protocol { get; set; }
    public string? WireApi { get; set; }
    public string? AuthMode { get; set; }
    public string? AuthHeaderName { get; set; }
    public Dictionary<string, string>? ExtraHeaders { get; set; }
    public Dictionary<string, string>? ExtraQuery { get; set; }
    public Dictionary<string, JsonElement>? ExtraBody { get; set; }
    public AiReasoningSettings? Reasoning { get; set; }
    public List<string>? RoleBindings { get; set; }
    public string? ModelRole { get; set; }
    public int? Priority { get; set; }
    public bool? IsEnabled { get; set; }
    public string? Remark { get; set; }
    public AiModelCapabilities? Capabilities { get; set; }
}

/// <summary>更新模型请求（仅模型自身属性，不修改服务商连接）</summary>
public class AiModelUpdateRequest
{
    public string? Name { get; set; }
    public string? DisplayName { get; set; }
    public string? ProviderId { get; set; }
    public string? Model { get; set; }
    public string? BaseUrl { get; set; }
    public int TimeoutMs { get; set; }
    public string? WireApi { get; set; }
    public Dictionary<string, JsonElement>? ExtraBody { get; set; }
    public AiReasoningSettings? Reasoning { get; set; }
    public List<string>? RoleBindings { get; set; }
    public string? ModelRole { get; set; }
    public int? Priority { get; set; }
    public bool? IsEnabled { get; set; }
    public string? Remark { get; set; }
    public AiModelCapabilities? Capabilities { get; set; }
}

public class AiRoleRoutingRequest
{
    public string? ActiveModelId { get; set; }
}
