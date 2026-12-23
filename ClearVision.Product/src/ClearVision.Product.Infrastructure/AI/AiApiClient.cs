// AiApiClient.cs
// AI API 客户端核心入口与 HTTP/鉴权/URL 组装
// 作者：蘅芜君
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

/// <summary>
/// AI API 调用客户端（支持 OpenAI Chat Completions / Responses、Anthropic Messages 与 Ollama Native）
/// </summary>
public partial class AiApiClient
{
    private readonly HttpClient _httpClient;
    private readonly AiConfigStore _configStore;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    internal const int MaxImageBytes = 20 * 1024 * 1024;

    public AiApiClient(HttpClient httpClient, AiConfigStore configStore)
    {
        _httpClient = httpClient;
        _configStore = configStore;
    }

    public async Task<AiCompletionResult> CompleteAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var currentOptions = options ?? _configStore.Get();
        var protocol = ResolveProtocol(currentOptions);
        if (protocol == AiModelConfig.ProtocolAnthropic)
        {
            return await CallAnthropicAsync(systemPrompt, messages, currentOptions, cancellationToken);
        }

        if (protocol == AiModelConfig.ProtocolOllamaNative)
        {
            return await CallOllamaAsync(systemPrompt, messages, currentOptions, cancellationToken);
        }

        if (protocol == AiModelConfig.ProtocolOpenAiCompatible && UsesOpenAiResponsesApi(currentOptions))
        {
            return await CallOpenAiResponsesAsync(systemPrompt, messages, currentOptions, cancellationToken);
        }

        if (protocol is AiModelConfig.ProtocolOpenAiCompatible or AiModelConfig.ProtocolAzureOpenAi)
        {
            return await CallOpenAiAsync(systemPrompt, messages, currentOptions, cancellationToken);
        }

        throw new InvalidOperationException($"不支持的 AI 协议：{protocol}");
    }

    /// <summary>
    /// 流式调用 AI API 获取结果（支持思维链和正文的逐块推送）
    /// </summary>
    public async Task<AiCompletionResult> StreamCompleteAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        Action<AiStreamChunk> onChunk,
        AiGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var currentOptions = options ?? _configStore.Get();
        var protocol = ResolveProtocol(currentOptions);
        var capabilities = ResolveCapabilities(currentOptions);
        if (!capabilities.SupportsStreaming)
        {
            var completion = await CompleteAsync(systemPrompt, messages, currentOptions, cancellationToken);
            if (!string.IsNullOrWhiteSpace(completion.Reasoning))
            {
                onChunk(new AiStreamChunk(AiStreamChunkType.Thinking, completion.Reasoning));
            }

            if (!string.IsNullOrWhiteSpace(completion.Content))
            {
                onChunk(new AiStreamChunk(AiStreamChunkType.Content, completion.Content));
            }

            onChunk(new AiStreamChunk(AiStreamChunkType.Done, string.Empty));
            return completion;
        }

        if (protocol == AiModelConfig.ProtocolAnthropic)
        {
            return await StreamAnthropicAsync(systemPrompt, messages, currentOptions, onChunk, cancellationToken);
        }

        if (protocol == AiModelConfig.ProtocolOllamaNative)
        {
            return await StreamOllamaAsync(systemPrompt, messages, currentOptions, onChunk, cancellationToken);
        }

        if (protocol == AiModelConfig.ProtocolOpenAiCompatible && UsesOpenAiResponsesApi(currentOptions))
        {
            return await StreamOpenAiResponsesAsync(systemPrompt, messages, currentOptions, onChunk, cancellationToken);
        }

        if (protocol is AiModelConfig.ProtocolOpenAiCompatible or AiModelConfig.ProtocolAzureOpenAi)
        {
            return await StreamOpenAiAsync(systemPrompt, messages, currentOptions, onChunk, cancellationToken);
        }

        throw new InvalidOperationException($"不支持的 AI 协议：{protocol}");
    }

    public async Task<AiCompletionResult> CompleteAsync(
        string systemPrompt,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        return await CompleteAsync(
            systemPrompt,
            new List<ChatMessage> { new ChatMessage("user", userMessage) },
            null,
            cancellationToken);
    }

    private static void EnsureNonOpenAiProviderHasExplicitBaseUrl(AiGenerationOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            return;

        if (string.Equals(options.Provider?.Trim(), "OpenAI", StringComparison.OrdinalIgnoreCase))
            return;

        throw new InvalidOperationException(
            "未配置上游连接地址 (BaseUrl)，已阻止向默认公网 OpenAI 地址发送请求。");
    }

    private static string BuildOpenAiApiUrl(AiGenerationOptions options)
    {
        EnsureNonOpenAiProviderHasExplicitBaseUrl(options);
        return AiEndpointResolver.AppendQuery(AiEndpointResolver.ResolveOpenAiChatUrl(options.BaseUrl), options.ExtraQuery);
    }

    private static string BuildOpenAiResponsesApiUrl(AiGenerationOptions options)
    {
        EnsureNonOpenAiProviderHasExplicitBaseUrl(options);
        return AiEndpointResolver.AppendQuery(AiEndpointResolver.ResolveOpenAiResponsesUrl(options.BaseUrl), options.ExtraQuery);
    }

    private static string BuildAzureOpenAiApiUrl(AiGenerationOptions options)
    {
        var apiUrl = options.BaseUrl?.Trim();
        if (string.IsNullOrWhiteSpace(apiUrl))
        {
            throw new InvalidOperationException("Azure OpenAI 协议需要配置 BaseUrl。");
        }

        if (!UrlPathEndsWith(apiUrl, "/chat/completions"))
        {
            if (UrlPathContains(apiUrl, "/openai/deployments/"))
            {
                apiUrl = AppendPathSegment(apiUrl, "chat/completions");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(options.Model))
                    throw new InvalidOperationException("Azure OpenAI 协议需要将模型字段配置为 DeploymentName。");

                apiUrl = AppendPathSegment(apiUrl, $"openai/deployments/{Uri.EscapeDataString(options.Model.Trim())}/chat/completions");
            }
        }

        var extraQuery = options.ExtraQuery == null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(options.ExtraQuery, StringComparer.OrdinalIgnoreCase);
        if (!apiUrl.Contains("api-version=", StringComparison.OrdinalIgnoreCase) &&
            !extraQuery.ContainsKey("api-version"))
        {
            extraQuery["api-version"] = "2024-02-15-preview";
        }

        return AppendQueryParameters(apiUrl, extraQuery);
    }

    private static string BuildOllamaChatApiUrl(AiGenerationOptions options) =>
        AiEndpointResolver.AppendQuery(AiEndpointResolver.ResolveOllamaChatUrl(options.BaseUrl), options.ExtraQuery);

    private static string ResolveProtocol(AiGenerationOptions options)
    {
        return AiModelConfig.NormalizeProtocol(options.Protocol, options.Provider);
    }

    private static bool UsesOpenAiResponsesApi(AiGenerationOptions options)
    {
        return AiModelConfig.NormalizeWireApi(options.WireApi) == AiModelConfig.WireApiResponses;
    }

    private static AiModelCapabilities ResolveCapabilities(AiGenerationOptions options)
    {
        return (options.Capabilities?.Clone() ?? AiModelCapabilities.Infer(options.Provider, options.Model)).Normalize();
    }

    private static bool UrlPathEndsWith(string url, string suffix)
    {
        return GetUrlWithoutQuery(url).TrimEnd('/').EndsWith(suffix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool UrlPathContains(string url, string value)
    {
        return GetUrlWithoutQuery(url).Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetUrlWithoutQuery(string url)
    {
        var queryIndex = url.IndexOf('?', StringComparison.Ordinal);
        return queryIndex < 0 ? url : url[..queryIndex];
    }

    private static string AppendPathSegment(string url, string segment)
    {
        var queryIndex = url.IndexOf('?', StringComparison.Ordinal);
        var path = queryIndex < 0 ? url : url[..queryIndex];
        var query = queryIndex < 0 ? string.Empty : url[queryIndex..];
        return $"{path.TrimEnd('/')}/{segment.TrimStart('/')}{query}";
    }

    private static string AppendQueryParameters(string url, Dictionary<string, string>? extraQuery)
    {
        if (extraQuery == null || extraQuery.Count == 0)
            return url;

        if (Uri.TryCreate(url, UriKind.Absolute, out var absoluteUri))
        {
            var builder = new UriBuilder(absoluteUri);
            var queryParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(builder.Query))
            {
                queryParts.Add(builder.Query.TrimStart('?'));
            }

            foreach (var kv in extraQuery)
            {
                if (string.IsNullOrWhiteSpace(kv.Key))
                    continue;

                queryParts.Add($"{WebUtility.UrlEncode(kv.Key.Trim())}={WebUtility.UrlEncode((kv.Value ?? string.Empty).Trim())}");
            }

            builder.Query = string.Join("&", queryParts.Where(part => !string.IsNullOrWhiteSpace(part)));
            return builder.Uri.ToString();
        }

        var separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var query = string.Join(
            "&",
            extraQuery
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                .Select(kv => $"{WebUtility.UrlEncode(kv.Key.Trim())}={WebUtility.UrlEncode((kv.Value ?? string.Empty).Trim())}"));

        return string.IsNullOrWhiteSpace(query) ? url : $"{url}{separator}{query}";
    }

    private static void ApplyAuthHeaders(
        HttpRequestMessage request,
        AiGenerationOptions options,
        string defaultAuthMode,
        string defaultHeaderName)
    {
        var authMode = string.IsNullOrWhiteSpace(options.AuthMode)
            ? defaultAuthMode
            : options.AuthMode!.Trim().ToLowerInvariant();
        var headerName = string.IsNullOrWhiteSpace(options.AuthHeaderName)
            ? defaultHeaderName
            : options.AuthHeaderName!.Trim();

        request.Headers.Authorization = null;
        if (string.IsNullOrWhiteSpace(options.ApiKey) || authMode == AiModelConfig.AuthModeNone)
            return;

        if (authMode == AiModelConfig.AuthModeHeaderKey)
        {
            request.Headers.Remove(headerName);
            request.Headers.TryAddWithoutValidation(headerName, options.ApiKey);
            return;
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
    }

    private static void ApplyExtraHeaders(HttpRequestMessage request, Dictionary<string, string>? extraHeaders)
    {
        if (extraHeaders == null || extraHeaders.Count == 0)
            return;

        foreach (var kv in extraHeaders)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
                continue;

            var key = kv.Key.Trim();
            if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                continue;

            var value = kv.Value ?? string.Empty;
            request.Headers.Remove(key);
            if (!request.Headers.TryAddWithoutValidation(key, value))
            {
                request.Content?.Headers.Remove(key);
                request.Content?.Headers.TryAddWithoutValidation(key, value);
            }
        }
    }

    private static Dictionary<string, object?> CreateObjectMap(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    private sealed record OpenAiReasoningPayload(
        string RequestedMode,
        string RequestedEffort,
        string EffectiveMode,
        string? WireReasoningEffort,
        bool AllowTemperature);


    /// <summary>
    /// 调用 AI API 获取工作流 JSON（支持多轮对话和选项覆盖）
    /// </summary>

    private static async Task EnsureSuccessStatusCodeWithDetailsAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        string errorContent = string.Empty;
        try
        {
            errorContent = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch
        {
            // ignore body read failure
        }

        if (!string.IsNullOrWhiteSpace(errorContent))
        {
            errorContent = errorContent.Trim();
            if (errorContent.Length > 600)
                errorContent = errorContent[..600] + "...";
        }

        var reason = response.ReasonPhrase ?? "Request Failed";
        var message = string.IsNullOrWhiteSpace(errorContent)
            ? $"Response status code does not indicate success: {(int)response.StatusCode} ({reason})."
            : $"AI API 调用失败 ({(int)response.StatusCode} {reason}): {errorContent}";

        throw new HttpRequestException(message, null, response.StatusCode);
    }

}

/// <summary>
/// 聊天消息
/// </summary>
public sealed class ChatMessage
{
    public string Role { get; }
    public string Content { get; }
    public IReadOnlyList<ChatMessageContentPart>? Parts { get; }

    public bool HasRichContent => Parts != null && Parts.Count > 0;

    public ChatMessage(string role, string content)
    {
        Role = role;
        Content = content;
        Parts = null;
    }

    public ChatMessage(string role, IReadOnlyList<ChatMessageContentPart> parts)
    {
        Role = role;
        Content = string.Empty;
        Parts = parts;
    }
}

public static class ChatContentPartType
{
    public const string Text = "text";
    public const string Image = "image";
}

public sealed class ChatMessageContentPart
{
    public string Type { get; private set; } = ChatContentPartType.Text;
    public string? Text { get; private set; }
    public string? ImagePath { get; private set; }
    public string Detail { get; private set; } = "high";

    private ChatMessageContentPart() { }

    public static ChatMessageContentPart TextPart(string text) =>
        new()
        {
            Type = ChatContentPartType.Text,
            Text = text
        };

    public static ChatMessageContentPart ImageFile(string imagePath, string detail = "high") =>
        new()
        {
            Type = ChatContentPartType.Image,
            ImagePath = imagePath,
            Detail = string.IsNullOrWhiteSpace(detail) ? "high" : detail
        };
}
