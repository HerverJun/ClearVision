// AiApiClient.OpenAi.cs
// OpenAI Chat Completions 与 Responses API 调用和流式读取
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public partial class AiApiClient
{
    private async Task<AiCompletionResult> CallOpenAiResponsesAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        CancellationToken cancellationToken)
    {
        var support = AiReasoningModelFamilyCatalog.Resolve(options.Provider, options.Model, options.BaseUrl, options.Protocol);
        var requestBody = BuildOpenAiResponsesRequestBody(systemPrompt, messages, options, stream: false, support: support);
        var request = new HttpRequestMessage(HttpMethod.Post, BuildOpenAiResponsesApiUrl(options));
        ApplyAuthHeaders(request, options, AiModelConfig.AuthModeBearer, "Authorization");
        request.Content = new StringContent(
            JsonSerializer.Serialize(requestBody, _jsonOptions),
            Encoding.UTF8,
            "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(options.TimeoutSeconds, 1)));

        using var response = await _httpClient.SendAsync(request, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        var responseJson = await response.Content.ReadAsStringAsync(cts.Token);
        if (!TryParseOpenAiResponsesPayload(responseJson, out var content, out var reasoning, out var tokenUsage))
        {
            throw new InvalidOperationException("AI 返回了空响应");
        }

        return new AiCompletionResult
        {
            Content = content,
            Reasoning = reasoning,
            TokenUsage = tokenUsage
        };
    }

    private async Task<AiCompletionResult> StreamOpenAiResponsesAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        Action<AiStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var support = AiReasoningModelFamilyCatalog.Resolve(options.Provider, options.Model, options.BaseUrl, options.Protocol);
        var requestBody = BuildOpenAiResponsesRequestBody(systemPrompt, messages, options, stream: true, support: support);
        var request = new HttpRequestMessage(HttpMethod.Post, BuildOpenAiResponsesApiUrl(options));
        ApplyAuthHeaders(request, options, AiModelConfig.AuthModeBearer, "Authorization");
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
        var nonSseBuffer = new StringBuilder();
        var sawSsePayload = false;
        AiTokenUsage? tokenUsage = null;

        while (!reader.EndOfStream && !cts.Token.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (!TryExtractSseData(line, out var dataStr))
            {
                if (!sawSsePayload)
                {
                    nonSseBuffer.AppendLine(line);
                }
                continue;
            }

            sawSsePayload = true;
            if (dataStr == "[DONE]")
                break;

            try
            {
                using var doc = JsonDocument.Parse(dataStr);
                if (TryExtractStreamErrorMessage(doc.RootElement, out var streamError))
                {
                    throw new InvalidOperationException($"AI 流式响应返回错误: {streamError}");
                }

                if (TryExtractReasoningChunk(doc.RootElement, out var reasoningChunk) &&
                    !string.IsNullOrEmpty(reasoningChunk))
                {
                    fullReasoning.Append(reasoningChunk);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Thinking, reasoningChunk));
                }

                if (TryProcessOpenAiStreamPayload(doc.RootElement, out var contentChunk) &&
                    !string.IsNullOrEmpty(contentChunk))
                {
                    fullContent.Append(contentChunk);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Content, contentChunk));
                }

                if (TryExtractOpenAiResponsesUsage(doc.RootElement, out var eventUsage))
                {
                    tokenUsage = eventUsage;
                }
            }
            catch (JsonException)
            {
                // Ignore malformed stream lines.
            }
        }

        if (fullContent.Length == 0)
        {
            if (options.AllowReasoningJsonFallback &&
                TryExtractJsonObject(fullReasoning.ToString(), out var recoveredJson))
            {
                fullContent.Append(recoveredJson);
                onChunk(new AiStreamChunk(AiStreamChunkType.Content, recoveredJson));
            }
            else if (!sawSsePayload &&
                TryParseOpenAiResponsesPayload(nonSseBuffer.ToString(), out var payloadContent, out var payloadReasoning, out var payloadUsage))
            {
                if (!string.IsNullOrWhiteSpace(payloadContent))
                {
                    fullContent.Append(payloadContent);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Content, payloadContent));
                }

                if (fullReasoning.Length == 0 && !string.IsNullOrWhiteSpace(payloadReasoning))
                {
                    fullReasoning.Append(payloadReasoning);
                }

                tokenUsage ??= payloadUsage;
            }
            else
            {
                try
                {
                    var fallback = await CallOpenAiResponsesAsync(systemPrompt, messages, options, cts.Token);
                    if (!string.IsNullOrWhiteSpace(fallback.Content))
                    {
                        fullContent.Append(fallback.Content);
                        onChunk(new AiStreamChunk(AiStreamChunkType.Content, fallback.Content));
                    }

                    if (fullReasoning.Length == 0 && !string.IsNullOrWhiteSpace(fallback.Reasoning))
                    {
                        fullReasoning.Append(fallback.Reasoning);
                    }

                    tokenUsage ??= fallback.TokenUsage;
                }
                catch (HttpRequestException)
                {
                    throw;
                }
                catch
                {
                    // Preserve existing empty-stream behavior if fallback also fails with non-HTTP error.
                }
            }
        }

        onChunk(new AiStreamChunk(AiStreamChunkType.Done, string.Empty));
        return new AiCompletionResult { Content = fullContent.ToString(), Reasoning = fullReasoning.ToString(), TokenUsage = tokenUsage };
    }

    private async Task<AiCompletionResult> CallOpenAiAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        CancellationToken cancellationToken)
    {
        // 转换消息格式：OpenAI 将 system prompt 作为消息的一部分
        var apiMessages = new List<object>
        {
            new { role = "system", content = systemPrompt }
        };
        apiMessages.AddRange(messages.Select(BuildOpenAiMessage));

        // 判断是否为推理模型（如 deepseek-reasoner）
        var support = AiReasoningModelFamilyCatalog.Resolve(options.Provider, options.Model, options.BaseUrl, options.Protocol);
        var isReasonerModel = support.FamilyId == AiReasoningModelFamilyCatalog.FamilyDeepSeekReasonerLocked;
        var protocol = ResolveProtocol(options);
        var capabilities = ResolveCapabilities(options);

        // 推理模型不支持 response_format 和 temperature 参数
        // 推理模型的 max_tokens 包含推理 token，需要更多配额
        var requestBody = BuildOpenAiRequestBody(
            apiMessages,
            options,
            stream: false,
            support,
            capabilities,
            includeModel: protocol != AiModelConfig.ProtocolAzureOpenAi);

        var apiUrl = protocol == AiModelConfig.ProtocolAzureOpenAi
            ? BuildAzureOpenAiApiUrl(options)
            : BuildOpenAiApiUrl(options);
        var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
        ApplyAuthHeaders(
            request,
            options,
            protocol == AiModelConfig.ProtocolAzureOpenAi ? AiModelConfig.AuthModeHeaderKey : AiModelConfig.AuthModeBearer,
            protocol == AiModelConfig.ProtocolAzureOpenAi ? "api-key" : "Authorization");
        request.Content = new StringContent(
            JsonSerializer.Serialize(requestBody, _jsonOptions),
            Encoding.UTF8,
            "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        // 推理模型需要更长超时（思维链推理耗时较长）
        var timeoutSeconds = isReasonerModel
            ? Math.Max(options.TimeoutSeconds, 300)
            : Math.Max(options.TimeoutSeconds, 1);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        using var response = await _httpClient.SendAsync(request, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(responseJson);

        var message = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message");

        var content = ExtractOpenAiMessageContent(message);

        // 提取思维链（DeepSeek reasoning_content）
        string? reasoning = null;
        if (message.TryGetProperty("reasoning_content", out var reasoningEl))
        {
            reasoning = reasoningEl.GetString();
        }

        AiTokenUsage? tokenUsage = null;
        if (doc.RootElement.TryGetProperty("usage", out var openAiUsage) &&
            openAiUsage.ValueKind == JsonValueKind.Object)
        {
            tokenUsage = new AiTokenUsage
            {
                InputTokens = ReadIntPropertyOrZero(openAiUsage, "prompt_tokens"),
                OutputTokens = ReadIntPropertyOrZero(openAiUsage, "completion_tokens")
            };
        }

        return new AiCompletionResult
        {
            Content = content ?? throw new InvalidOperationException("AI 返回了空响应"),
            Reasoning = reasoning,
            TokenUsage = tokenUsage
        };
    }

    private async Task<AiCompletionResult> StreamOpenAiAsync(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        Action<AiStreamChunk> onChunk,
        CancellationToken cancellationToken)
    {
        var apiMessages = new List<object> { new { role = "system", content = systemPrompt } };
        apiMessages.AddRange(messages.Select(BuildOpenAiMessage));

        var support = AiReasoningModelFamilyCatalog.Resolve(options.Provider, options.Model, options.BaseUrl, options.Protocol);
        var isReasonerModel = support.FamilyId == AiReasoningModelFamilyCatalog.FamilyDeepSeekReasonerLocked;
        var protocol = ResolveProtocol(options);
        var capabilities = ResolveCapabilities(options);
        var requestBody = BuildOpenAiRequestBody(
            apiMessages,
            options,
            stream: true,
            support,
            capabilities,
            includeModel: protocol != AiModelConfig.ProtocolAzureOpenAi);

        var apiUrl = protocol == AiModelConfig.ProtocolAzureOpenAi
            ? BuildAzureOpenAiApiUrl(options)
            : BuildOpenAiApiUrl(options);
        var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
        ApplyAuthHeaders(
            request,
            options,
            protocol == AiModelConfig.ProtocolAzureOpenAi ? AiModelConfig.AuthModeHeaderKey : AiModelConfig.AuthModeBearer,
            protocol == AiModelConfig.ProtocolAzureOpenAi ? "api-key" : "Authorization");
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody, _jsonOptions), Encoding.UTF8, "application/json");
        ApplyExtraHeaders(request, options.ExtraHeaders);

        var timeoutSeconds = isReasonerModel ? Math.Max(options.TimeoutSeconds, 300) : Math.Max(options.TimeoutSeconds, 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        await EnsureSuccessStatusCodeWithDetailsAsync(response, cts.Token);

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);

        var fullContent = new StringBuilder();
        var fullReasoning = new StringBuilder();
        var nonSseBuffer = new StringBuilder();
        var sawSsePayload = false;
        AiTokenUsage? tokenUsage = null;

        while (!reader.EndOfStream && !cts.Token.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (!TryExtractSseData(line, out var dataStr))
            {
                // Some OpenAI-compatible gateways return plain JSON even when stream=true.
                if (!sawSsePayload)
                {
                    nonSseBuffer.AppendLine(line);
                }
                continue;
            }

            sawSsePayload = true;
            if (dataStr == "[DONE]")
                break;

            try
            {
                using var doc = JsonDocument.Parse(dataStr);
                if (TryExtractStreamErrorMessage(doc.RootElement, out var streamError))
                {
                    throw new InvalidOperationException($"AI 流式响应返回错误: {streamError}");
                }

                if (TryExtractReasoningChunk(doc.RootElement, out var reasoningChunk) &&
                    !string.IsNullOrEmpty(reasoningChunk))
                {
                    fullReasoning.Append(reasoningChunk);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Thinking, reasoningChunk));
                }

                if (TryProcessOpenAiStreamPayload(doc.RootElement, out var contentChunk) &&
                    !string.IsNullOrEmpty(contentChunk))
                {
                    fullContent.Append(contentChunk);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Content, contentChunk));
                }

                // Extract token usage from streaming chunks (sent in last chunk when stream_options.include_usage=true)
                if (doc.RootElement.TryGetProperty("usage", out var streamUsage) &&
                    streamUsage.ValueKind == JsonValueKind.Object)
                {
                    tokenUsage = new AiTokenUsage
                    {
                        InputTokens = ReadIntPropertyOrZero(streamUsage, "prompt_tokens"),
                        OutputTokens = ReadIntPropertyOrZero(streamUsage, "completion_tokens")
                    };
                }
            }
            catch (JsonException) { }
        }

        if (fullContent.Length == 0)
        {
            if (options.AllowReasoningJsonFallback &&
                TryExtractJsonObject(fullReasoning.ToString(), out var recoveredJson))
            {
                fullContent.Append(recoveredJson);
                onChunk(new AiStreamChunk(AiStreamChunkType.Content, recoveredJson));
            }
            else if (!sawSsePayload &&
                TryParseOpenAiNonStreamingPayload(nonSseBuffer.ToString(), out var payloadContent, out var payloadReasoning))
            {
                if (!string.IsNullOrWhiteSpace(payloadContent))
                {
                    fullContent.Append(payloadContent);
                    onChunk(new AiStreamChunk(AiStreamChunkType.Content, payloadContent));
                }

                if (fullReasoning.Length == 0 && !string.IsNullOrWhiteSpace(payloadReasoning))
                {
                    fullReasoning.Append(payloadReasoning);
                }
            }
            else
            {
                // Last resort: if stream returned no content chunk at all, fallback to non-stream call once.
                try
                {
                    var fallback = await CallOpenAiAsync(systemPrompt, messages, options, cts.Token);
                    if (!string.IsNullOrWhiteSpace(fallback.Content))
                    {
                        fullContent.Append(fallback.Content);
                        onChunk(new AiStreamChunk(AiStreamChunkType.Content, fallback.Content));
                    }

                    if (fullReasoning.Length == 0 && !string.IsNullOrWhiteSpace(fallback.Reasoning))
                    {
                        fullReasoning.Append(fallback.Reasoning);
                    }
                }
                catch (HttpRequestException)
                {
                    throw;
                }
                catch
                {
                    // Keep legacy behavior if fallback request fails with non-HTTP error: return empty content and let caller retry.
                }
            }
        }

        onChunk(new AiStreamChunk(AiStreamChunkType.Done, string.Empty));
        return new AiCompletionResult { Content = fullContent.ToString(), Reasoning = fullReasoning.ToString(), TokenUsage = tokenUsage };
    }

}
