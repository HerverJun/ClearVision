// AiApiClient.Providers.cs
// Anthropic Messages 与 Ollama Native 调用和流式读取
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public partial class AiApiClient
{
    private async Task<AiCompletionResult> CallAnthropicAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        CancellationToken cancellationToken)
    {
        var support = AiReasoningModelFamilyCatalog.Resolve(options.Provider, options.Model, options.BaseUrl, options.Protocol);
        var requestBody = BuildAnthropicRequestBody(systemPrompt, messages, options, stream: false, support);

        var apiUrl = AiEndpointResolver.AppendQuery(AiEndpointResolver.ResolveAnthropicMessagesUrl(options.BaseUrl), options.ExtraQuery);
        var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
        ApplyAuthHeaders(request, options, AiModelConfig.AuthModeHeaderKey, "x-api-key");
        request.Headers.Remove("anthropic-version");
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        request.Content = new StringContent(
            JsonSerializer.Serialize(requestBody, _jsonOptions),
            Encoding.UTF8,
            "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(options.TimeoutSeconds, 1)));

        using var response = await _httpClient.SendAsync(request, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(responseJson);

        // 提取思维链（Anthropic thinking block）与多段 text block 拼接
        var reasoningBuilder = new StringBuilder();
        var contentBuilder = new StringBuilder();
        if (doc.RootElement.TryGetProperty("content", out var contentArray) &&
            contentArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in contentArray.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object ||
                    !block.TryGetProperty("type", out var typeEl) ||
                    typeEl.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var blockType = typeEl.GetString();
                if (blockType == "thinking" && block.TryGetProperty("thinking", out var thinkingEl) && thinkingEl.ValueKind == JsonValueKind.String)
                {
                    reasoningBuilder.Append(thinkingEl.GetString());
                }
                else if (blockType == "text" && block.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                {
                    contentBuilder.Append(textEl.GetString());
                }
            }
        }

        var reasoning = reasoningBuilder.Length > 0 ? reasoningBuilder.ToString() : null;
        var content = contentBuilder.Length > 0 ? contentBuilder.ToString() : null;

        AiTokenUsage? tokenUsage = null;
        if (doc.RootElement.TryGetProperty("usage", out var anthropicUsage) &&
            anthropicUsage.ValueKind == JsonValueKind.Object)
        {
            tokenUsage = new AiTokenUsage
            {
                InputTokens = ReadIntPropertyOrZero(anthropicUsage, "input_tokens"),
                OutputTokens = ReadIntPropertyOrZero(anthropicUsage, "output_tokens")
            };
        }

        return new AiCompletionResult
        {
            Content = content ?? throw new InvalidOperationException("AI 返回了空响应"),
            Reasoning = reasoning,
            TokenUsage = tokenUsage
        };
    }

    private async Task<AiCompletionResult> StreamAnthropicAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        Action<AiStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var support = AiReasoningModelFamilyCatalog.Resolve(options.Provider, options.Model, options.BaseUrl, options.Protocol);
        var requestBody = BuildAnthropicRequestBody(systemPrompt, messages, options, stream: true, support);

        var apiUrl = AiEndpointResolver.AppendQuery(AiEndpointResolver.ResolveAnthropicMessagesUrl(options.BaseUrl), options.ExtraQuery);
        var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
        ApplyAuthHeaders(request, options, AiModelConfig.AuthModeHeaderKey, "x-api-key");
        request.Headers.Remove("anthropic-version");
        request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody, _jsonOptions), Encoding.UTF8, "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(options.TimeoutSeconds, 1)));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);

        var fullContent = new StringBuilder();
        var fullReasoning = new StringBuilder();
        AiTokenUsage? tokenUsage = null;

        while (!reader.EndOfStream && !cts.Token.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(line) || !TryExtractSseData(line, out var dataStr))
                continue;

            if (dataStr == "[DONE]")
                break;

            try
            {
                using var doc = JsonDocument.Parse(dataStr);
                var root = doc.RootElement;
                if (TryExtractStreamErrorMessage(root, out var streamError))
                {
                    throw new InvalidOperationException($"AI 流式响应返回错误: {streamError}");
                }

                if (!root.TryGetProperty("type", out var typeEl))
                    continue;

                var type = typeEl.GetString();
                if (type == "content_block_delta" && root.TryGetProperty("delta", out var deltaEl))
                {
                    var deltaType = deltaEl.GetProperty("type").GetString();
                    if (deltaType == "thinking_delta" && deltaEl.TryGetProperty("thinking", out var thinkingEl))
                    {
                        var chunk = thinkingEl.GetString() ?? "";
                        fullReasoning.Append(chunk);
                        onChunk(new AiStreamChunk(AiStreamChunkType.Thinking, chunk));
                    }
                    else if (deltaType == "text_delta" && deltaEl.TryGetProperty("text", out var textEl))
                    {
                        var chunk = textEl.GetString() ?? "";
                        fullContent.Append(chunk);
                        onChunk(new AiStreamChunk(AiStreamChunkType.Content, chunk));
                    }
                }
                // Anthropic sends usage in message_start (input_tokens) and message_delta (output_tokens)
                else if (type == "message_start" && root.TryGetProperty("message", out var msgEl)
                    && msgEl.TryGetProperty("usage", out var startUsage)
                    && startUsage.ValueKind == JsonValueKind.Object)
                {
                    tokenUsage ??= new AiTokenUsage();
                    tokenUsage.InputTokens = ReadIntPropertyOrZero(startUsage, "input_tokens");
                }
                else if (type == "message_delta" && root.TryGetProperty("usage", out var deltaUsage)
                    && deltaUsage.ValueKind == JsonValueKind.Object)
                {
                    tokenUsage ??= new AiTokenUsage();
                    tokenUsage.OutputTokens = ReadIntPropertyOrZero(deltaUsage, "output_tokens");
                }
            }
            catch (JsonException) { }
        }

        onChunk(new AiStreamChunk(AiStreamChunkType.Done, string.Empty));
        return new AiCompletionResult { Content = fullContent.ToString(), Reasoning = fullReasoning.ToString(), TokenUsage = tokenUsage };
    }


    private async Task<AiCompletionResult> CallOllamaAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        CancellationToken cancellationToken)
    {
        var requestBody = BuildOllamaRequestBody(systemPrompt, messages, options, stream: false);
        var request = new HttpRequestMessage(HttpMethod.Post, BuildOllamaChatApiUrl(options));
        ApplyAuthHeaders(request, options, AiModelConfig.AuthModeNone, "Authorization");
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody, _jsonOptions), Encoding.UTF8, "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(options.TimeoutSeconds, 1)));

        using var response = await _httpClient.SendAsync(request, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(responseJson);
        if (!TryExtractOllamaContent(doc.RootElement, out var content) || string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("AI 返回了空响应");
        }

        return new AiCompletionResult { Content = content };
    }

    private async Task<AiCompletionResult> StreamOllamaAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        Action<AiStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var requestBody = BuildOllamaRequestBody(systemPrompt, messages, options, stream: true);
        var request = new HttpRequestMessage(HttpMethod.Post, BuildOllamaChatApiUrl(options));
        ApplyAuthHeaders(request, options, AiModelConfig.AuthModeNone, "Authorization");
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody, _jsonOptions), Encoding.UTF8, "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(options.TimeoutSeconds, 1)));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        var fullContent = new StringBuilder();

        while (!reader.EndOfStream && !cts.Token.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(line))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(line);
                if (TryExtractOllamaContent(doc.RootElement, out var chunk) && !string.IsNullOrEmpty(chunk))
                {
                    fullContent.Append(chunk);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Content, chunk));
                }

                if (doc.RootElement.TryGetProperty("done", out var doneEl) &&
                    doneEl.ValueKind == JsonValueKind.True)
                {
                    break;
                }
            }
            catch (JsonException)
            {
                // Ignore malformed stream lines; Ollama sends one JSON object per line.
            }
        }

        onChunk(new AiStreamChunk(AiStreamChunkType.Done, string.Empty));
        return new AiCompletionResult { Content = fullContent.ToString() };
    }

}
