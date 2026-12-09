// AiUpstreamModelCatalog.cs
// 从上游服务获取可用模型列表（OpenAI 兼容 / Anthropic / Ollama）
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public sealed record AiUpstreamModel(
    string Id,
    string? DisplayName,
    string? OwnedBy,
    string? CreatedAt,
    int? ContextLength,
    bool? SupportsVision,
    bool? SupportsTools,
    bool? SupportsReasoning);

public sealed record AiUpstreamModelListResult(
    bool Ok,
    string ErrorCode,
    string Message,
    int? StatusCode,
    int LatencyMs,
    string? ResolvedUrl,
    IReadOnlyList<AiUpstreamModel> Models);

/// <summary>
/// 列出上游模型。永不抛出异常，失败通过 <see cref="AiUpstreamModelListResult.ErrorCode"/> 返回。
/// 能力字段只在上游明确返回时填充，否则为 null（未知）。
/// </summary>
public sealed class AiUpstreamModelCatalog
{
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxAnthropicPages = 5;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _httpClient;

    public AiUpstreamModelCatalog(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public static HttpMessageHandler CreateHttpMessageHandler() =>
        AiGenerationServiceExtensions.CreateAiHttpMessageHandler(allowAutoRedirect: false);

    public async Task<AiUpstreamModelListResult> ListAsync(AiProviderConfig provider, CancellationToken cancellationToken)
    {
        var protocol = AiModelConfig.NormalizeProtocol(provider.Protocol, provider.Provider);
        var authMode = AiModelConfig.NormalizeAuthMode(provider.AuthMode, protocol);
        var modelsUrl = AiEndpointResolver.ResolveModelsUrl(protocol, provider.BaseUrl);

        if (modelsUrl == null)
            return Fail("unsupported_protocol", "该协议不支持获取模型列表，请手动填写模型/部署名称。", null, 0, null);

        if (!string.IsNullOrWhiteSpace(provider.BaseUrl) && !IsHttpUrl(provider.BaseUrl))
            return Fail("base_url_error", "BaseUrl 不是有效的 http/https 地址。", null, 0, null);

        if (authMode != AiModelConfig.AuthModeNone && string.IsNullOrWhiteSpace(provider.ApiKey))
            return Fail("missing_api_key", "该鉴权方式需要 API Key。", null, 0, modelsUrl);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(RequestTimeout);

            var models = new Dictionary<string, AiUpstreamModel>(StringComparer.OrdinalIgnoreCase);
            var pageUrl = protocol == AiModelConfig.ProtocolAnthropic
                ? AiEndpointResolver.AppendQuery(modelsUrl, new Dictionary<string, string> { ["limit"] = "1000" })
                : modelsUrl;
            var maxPages = protocol == AiModelConfig.ProtocolAnthropic ? MaxAnthropicPages : 1;
            for (var page = 0; page < maxPages; page++)
            {
                var requestUrl = AiEndpointResolver.AppendQuery(pageUrl, provider.ExtraQuery);
                using var request = BuildRequest(requestUrl, protocol, authMode, provider);
                using var response = await _httpClient.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

                if ((int)response.StatusCode is >= 300 and <= 399)
                {
                    stopwatch.Stop();
                    var status = (int)response.StatusCode;
                    return Fail(
                        "redirect_not_allowed",
                        $"上游返回重定向（HTTP {status}），出于凭据安全已禁止自动跟随，请直接配置最终上游地址。",
                        status,
                        Elapsed(stopwatch),
                        modelsUrl);
                }

                if (!response.IsSuccessStatusCode)
                {
                    stopwatch.Stop();
                    var status = (int)response.StatusCode;
                    return Fail(ClassifyStatus(status), $"上游返回 HTTP {status}。", status, Elapsed(stopwatch), modelsUrl);
                }

                string body;
                try
                {
                    await response.Content.LoadIntoBufferAsync(MaxResponseBytes).WaitAsync(timeoutCts.Token);
                    body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
                {
                    stopwatch.Stop();
                    return Fail("response_too_large", "上游模型列表响应过大。", null, Elapsed(stopwatch), modelsUrl);
                }

                using var document = JsonDocument.Parse(body);
                foreach (var model in ParseModels(document.RootElement))
                {
                    models.TryAdd(model.Id, model);
                }

                string? nextAfter = null;
                if (protocol == AiModelConfig.ProtocolAnthropic &&
                    document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("has_more", out var hasMore) &&
                    hasMore.ValueKind == JsonValueKind.True &&
                    document.RootElement.TryGetProperty("last_id", out var lastId) &&
                    lastId.ValueKind == JsonValueKind.String)
                {
                    nextAfter = lastId.GetString();
                }

                if (string.IsNullOrEmpty(nextAfter))
                    break;

                pageUrl = AiEndpointResolver.AppendQuery(
                    modelsUrl,
                    new Dictionary<string, string> { ["limit"] = "1000", ["after_id"] = nextAfter });
            }

            stopwatch.Stop();
            var sorted = models.Values
                .OrderBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new AiUpstreamModelListResult(true, "ok", $"获取到 {sorted.Count} 个模型。", 200, Elapsed(stopwatch), AiSecretSanitizer.Redact(modelsUrl), sorted);
        }
        catch (JsonException)
        {
            stopwatch.Stop();
            return Fail("bad_response", "上游返回的内容不是有效的模型列表 JSON。", null, Elapsed(stopwatch), modelsUrl);
        }
        catch (Exception ex) when (ex is TaskCanceledException or OperationCanceledException)
        {
            stopwatch.Stop();
            if (cancellationToken.IsCancellationRequested)
                throw;
            return Fail("timeout", "获取模型列表超时。", null, Elapsed(stopwatch), modelsUrl);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            var status = ex.StatusCode.HasValue ? (int?)ex.StatusCode.Value : null;
            return Fail(
                status.HasValue ? ClassifyStatus(status.Value) : "network_error",
                AiSecretSanitizer.RedactException(ex),
                status,
                Elapsed(stopwatch),
                modelsUrl);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return Fail("bad_response", AiSecretSanitizer.RedactException(ex), null, Elapsed(stopwatch), modelsUrl);
        }
    }

    private static HttpRequestMessage BuildRequest(
        string url,
        string protocol,
        string authMode,
        AiProviderConfig provider)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (authMode != AiModelConfig.AuthModeNone && !string.IsNullOrWhiteSpace(provider.ApiKey))
        {
            if (authMode == AiModelConfig.AuthModeHeaderKey)
            {
                var headerName = string.IsNullOrWhiteSpace(provider.AuthHeaderName)
                    ? "x-api-key"
                    : provider.AuthHeaderName.Trim();
                request.Headers.TryAddWithoutValidation(headerName, provider.ApiKey);
            }
            else
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
            }
        }

        if (protocol == AiModelConfig.ProtocolAnthropic)
        {
            request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        }

        if (provider.ExtraHeaders != null)
        {
            foreach (var header in provider.ExtraHeaders.Where(kv => !string.IsNullOrWhiteSpace(kv.Key)))
            {
                request.Headers.Remove(header.Key.Trim());
                request.Headers.TryAddWithoutValidation(header.Key.Trim(), header.Value ?? string.Empty);
            }
        }

        return request;
    }

    private static IEnumerable<AiUpstreamModel> ParseModels(JsonElement root)
    {
        var items = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                items = data;
            else if (root.TryGetProperty("models", out var modelsElement) && modelsElement.ValueKind == JsonValueKind.Array)
                items = modelsElement;
            else
                yield break;
        }

        if (items.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in items.EnumerateArray())
        {
            var parsed = ParseModel(item);
            if (parsed != null)
                yield return parsed;
        }
    }

    private static AiUpstreamModel? ParseModel(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            var text = item.GetString();
            return string.IsNullOrWhiteSpace(text) ? null : new AiUpstreamModel(text.Trim(), null, null, null, null, null, null, null);
        }

        if (item.ValueKind != JsonValueKind.Object)
            return null;

        var id = GetString(item, "id") ?? GetString(item, "name") ?? GetString(item, "model");
        if (string.IsNullOrWhiteSpace(id))
            return null;

        var ownedBy = GetString(item, "owned_by");
        if (ownedBy == null && item.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
            ownedBy = GetString(details, "family");

        string? createdAt = GetString(item, "created_at");
        if (createdAt == null &&
            item.TryGetProperty("created", out var created) &&
            created.ValueKind == JsonValueKind.Number &&
            created.TryGetInt64(out var unix) &&
            unix > 0)
        {
            createdAt = DateTimeOffset.FromUnixTimeSeconds(unix).ToString("o", CultureInfo.InvariantCulture);
        }

        int? contextLength = null;
        if (item.TryGetProperty("context_length", out var ctx) && ctx.ValueKind == JsonValueKind.Number && ctx.TryGetInt32(out var ctxValue))
            contextLength = ctxValue;

        bool? vision = null;
        bool? tools = null;
        bool? reasoning = null;

        if (item.TryGetProperty("architecture", out var architecture) &&
            architecture.ValueKind == JsonValueKind.Object &&
            architecture.TryGetProperty("input_modalities", out var modalities) &&
            modalities.ValueKind == JsonValueKind.Array)
        {
            vision = modalities.EnumerateArray().Any(m => m.ValueKind == JsonValueKind.String &&
                string.Equals(m.GetString(), "image", StringComparison.OrdinalIgnoreCase));
        }

        if (item.TryGetProperty("capabilities", out var capabilities) && capabilities.ValueKind == JsonValueKind.Object)
        {
            vision ??= ReadSupported(capabilities, "image_input");
            reasoning ??= ReadSupported(capabilities, "thinking");
        }

        return new AiUpstreamModel(
            id.Trim(),
            GetString(item, "display_name"),
            ownedBy,
            createdAt,
            contextLength,
            vision,
            tools,
            reasoning);
    }

    private static bool? ReadSupported(JsonElement capabilities, string name)
    {
        if (capabilities.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("supported", out var supported) &&
            supported.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return supported.GetBoolean();
        }

        return null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string ClassifyStatus(int status) => status switch
    {
        401 or 403 => "auth_failed",
        404 => "models_endpoint_not_found",
        >= 500 => "provider_error",
        _ => "http_error"
    };

    private static int Elapsed(Stopwatch stopwatch) => (int)Math.Clamp(stopwatch.ElapsedMilliseconds, 0, int.MaxValue);

    private static AiUpstreamModelListResult Fail(string code, string message, int? status, int latencyMs, string? url) =>
        new(false, code, AiSecretSanitizer.Redact(message), status, latencyMs, url == null ? null : AiSecretSanitizer.Redact(url), Array.Empty<AiUpstreamModel>());
}
