// AiApiClient.Parsing.cs
// AI API 响应 JSON 与 SSE 流式增量解析
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public partial class AiApiClient
{
    private static bool TryExtractSseData(string line, out string data)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            data = string.Empty;
            return false;
        }

        var payload = line["data:".Length..];
        if (payload.StartsWith(' '))
        {
            payload = payload[1..];
        }

        data = payload.Trim();
        return true;
    }

    private static bool TryExtractStreamErrorMessage(JsonElement root, out string errorMessage)
    {
        errorMessage = string.Empty;
        if (root.ValueKind != JsonValueKind.Object)
            return false;

        if (root.TryGetProperty("error", out var errorEl) && errorEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            errorMessage = ExtractErrorText(errorEl);
            if (!string.IsNullOrWhiteSpace(errorMessage))
                return true;
        }

        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var eventType = typeEl.GetString() ?? string.Empty;
            if (eventType.Equals("response.failed", StringComparison.OrdinalIgnoreCase) ||
                eventType.Equals("error", StringComparison.OrdinalIgnoreCase))
            {
                if (root.TryGetProperty("response", out var respEl) &&
                    respEl.ValueKind == JsonValueKind.Object &&
                    respEl.TryGetProperty("error", out var respErr) &&
                    respErr.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    errorMessage = ExtractErrorText(respErr);
                }
                else if (root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String)
                {
                    errorMessage = msgEl.GetString() ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(errorMessage))
                {
                    errorMessage = $"上游流式事件返回失败状态 ({eventType})";
                }

                return true;
            }
        }

        return false;
    }

    private static string ExtractErrorText(JsonElement errorEl)
    {
        if (errorEl.ValueKind == JsonValueKind.String)
            return errorEl.GetString()?.Trim() ?? string.Empty;

        if (errorEl.ValueKind == JsonValueKind.Object)
        {
            var message = errorEl.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString()?.Trim()
                : null;
            var code = errorEl.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.String
                ? codeEl.GetString()?.Trim()
                : errorEl.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                    ? typeEl.GetString()?.Trim()
                    : null;

            if (!string.IsNullOrWhiteSpace(message) && !string.IsNullOrWhiteSpace(code))
                return $"{code}: {message}";
            if (!string.IsNullOrWhiteSpace(message))
                return message;
            if (!string.IsNullOrWhiteSpace(code))
                return code;
        }

        return errorEl.GetRawText();
    }

    private static string? ExtractOpenAiMessageContent(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var contentElement))
            return null;

        if (contentElement.ValueKind == JsonValueKind.String)
            return contentElement.GetString();

        if (contentElement.ValueKind != JsonValueKind.Array)
            return null;

        var sb = new StringBuilder();
        foreach (var part in contentElement.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                sb.Append(part.GetString());
                continue;
            }

            if (part.ValueKind != JsonValueKind.Object)
                continue;

            if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
            {
                sb.Append(textEl.GetString());
                continue;
            }

            if (part.TryGetProperty("type", out var typeEl) &&
                typeEl.ValueKind == JsonValueKind.String &&
                typeEl.GetString() == "text" &&
                part.TryGetProperty("content", out var contentEl) &&
                contentEl.ValueKind == JsonValueKind.String)
            {
                sb.Append(contentEl.GetString());
            }
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static bool TryExtractDeltaContent(JsonElement delta, out string chunk)
    {
        chunk = string.Empty;

        if (TryExtractTextProperty(delta, "content", out chunk))
            return !string.IsNullOrEmpty(chunk);

        if (TryExtractTextProperty(delta, "text", out chunk))
            return !string.IsNullOrEmpty(chunk);

        if (TryExtractTextProperty(delta, "output_text", out chunk))
            return !string.IsNullOrEmpty(chunk);

        return false;
    }

    private static bool TryProcessOpenAiStreamPayload(JsonElement root, out string contentChunk)
    {
        contentChunk = string.Empty;

        if (root.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0)
        {
            var choice = choices[0];

            if (choice.TryGetProperty("delta", out var delta) &&
                delta.ValueKind == JsonValueKind.Object &&
                TryExtractDeltaContent(delta, out contentChunk))
            {
                return !string.IsNullOrEmpty(contentChunk);
            }

            if (TryExtractChoiceContent(choice, out contentChunk))
            {
                return !string.IsNullOrEmpty(contentChunk);
            }
        }

        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String)
        {
            var eventType = typeEl.GetString() ?? string.Empty;

            if (eventType.Equals("response.output_text.delta", StringComparison.OrdinalIgnoreCase) &&
                TryExtractTextProperty(root, "delta", out contentChunk))
            {
                return !string.IsNullOrEmpty(contentChunk);
            }

            if (IsOpenAiResponsesFinalContentEvent(eventType))
            {
                return false;
            }
        }

        if (TryExtractTextProperty(root, "output_text", out contentChunk))
            return !string.IsNullOrEmpty(contentChunk);

        return TryExtractTextProperty(root, "text", out contentChunk) && !string.IsNullOrEmpty(contentChunk);
    }

    private static bool IsOpenAiResponsesFinalContentEvent(string eventType)
    {
        if (!eventType.StartsWith("response.", StringComparison.OrdinalIgnoreCase))
            return false;

        return eventType.Equals("response.output_text.done", StringComparison.OrdinalIgnoreCase) ||
            eventType.Equals("response.content_part.done", StringComparison.OrdinalIgnoreCase) ||
            eventType.Equals("response.output_item.done", StringComparison.OrdinalIgnoreCase) ||
            eventType.Equals("response.completed", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryExtractReasoningChunk(JsonElement root, out string reasoningChunk)
    {
        reasoningChunk = string.Empty;

        if (root.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0)
        {
            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var delta) &&
                delta.ValueKind == JsonValueKind.Object)
            {
                if (TryExtractTextProperty(delta, "reasoning_content", out reasoningChunk))
                    return !string.IsNullOrEmpty(reasoningChunk);

                if (TryExtractTextProperty(delta, "reasoning", out reasoningChunk))
                    return !string.IsNullOrEmpty(reasoningChunk);

                if (TryExtractTextProperty(delta, "thinking", out reasoningChunk))
                    return !string.IsNullOrEmpty(reasoningChunk);
            }
        }

        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String)
        {
            var eventType = typeEl.GetString() ?? string.Empty;
            if (eventType.Contains("reasoning", StringComparison.OrdinalIgnoreCase) ||
                eventType.Contains("thinking", StringComparison.OrdinalIgnoreCase))
            {
                if (TryExtractTextProperty(root, "delta", out reasoningChunk))
                    return !string.IsNullOrEmpty(reasoningChunk);
            }
        }

        if (TryExtractTextProperty(root, "reasoning_content", out reasoningChunk))
            return !string.IsNullOrEmpty(reasoningChunk);

        if (TryExtractTextProperty(root, "reasoning", out reasoningChunk))
            return !string.IsNullOrEmpty(reasoningChunk);

        return TryExtractTextProperty(root, "thinking", out reasoningChunk) && !string.IsNullOrEmpty(reasoningChunk);
    }

    private static bool TryExtractChoiceContent(JsonElement choice, out string contentChunk)
    {
        contentChunk = string.Empty;

        if (TryExtractTextProperty(choice, "text", out contentChunk))
            return !string.IsNullOrEmpty(contentChunk);

        if (choice.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.Object &&
            ExtractOpenAiMessageContent(message) is { } messageContent &&
            !string.IsNullOrWhiteSpace(messageContent))
        {
            contentChunk = messageContent;
            return true;
        }

        return false;
    }

    private static bool TryExtractTextProperty(JsonElement element, string propertyName, out string text)
    {
        text = string.Empty;
        if (!element.TryGetProperty(propertyName, out var property))
            return false;

        return TryExtractTextValue(property, out text);
    }

    private static bool TryExtractTextValue(JsonElement element, out string text)
    {
        text = string.Empty;

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                text = element.GetString() ?? string.Empty;
                return !string.IsNullOrEmpty(text);
            case JsonValueKind.Array:
            {
                var sb = new StringBuilder();
                foreach (var item in element.EnumerateArray())
                {
                    if (TryExtractTextValue(item, out var itemText) && !string.IsNullOrEmpty(itemText))
                    {
                        sb.Append(itemText);
                    }
                }

                text = sb.ToString();
                return !string.IsNullOrEmpty(text);
            }
            case JsonValueKind.Object:
            {
                if (TryExtractTextProperty(element, "text", out text) && !string.IsNullOrEmpty(text))
                    return true;
                if (TryExtractTextProperty(element, "content", out text) && !string.IsNullOrEmpty(text))
                    return true;
                if (TryExtractTextProperty(element, "value", out text) && !string.IsNullOrEmpty(text))
                    return true;
                if (TryExtractTextProperty(element, "delta", out text) && !string.IsNullOrEmpty(text))
                    return true;
                if (TryExtractTextProperty(element, "output_text", out text) && !string.IsNullOrEmpty(text))
                    return true;
                return false;
            }
            default:
                return false;
        }
    }

    private static bool TryExtractJsonObject(string text, out string jsonObject)
    {
        jsonObject = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var firstBrace = text.IndexOf('{');
        if (firstBrace < 0)
            return false;

        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = firstBrace; i < text.Length; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (ch == '\\')
                {
                    escaped = true;
                    continue;
                }

                if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (ch == '"')
            {
                inString = true;
                continue;
            }

            if (ch == '{')
            {
                depth++;
            }
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    jsonObject = text[firstBrace..(i + 1)].Trim();
                    return !string.IsNullOrWhiteSpace(jsonObject);
                }
            }
        }

        return false;
    }

    private static bool TryParseOpenAiNonStreamingPayload(string payload, out string content, out string reasoning)
    {
        content = string.Empty;
        reasoning = string.Empty;

        if (string.IsNullOrWhiteSpace(payload))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (!doc.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
            {
                return false;
            }

            var choice = choices[0];
            if (choice.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.Object)
            {
                content = ExtractOpenAiMessageContent(message) ?? string.Empty;
                if (TryExtractTextProperty(message, "reasoning_content", out var reasoningFromMessage))
                {
                    reasoning = reasoningFromMessage;
                }
            }
            else
            {
                TryExtractChoiceContent(choice, out content);
            }

            return !string.IsNullOrWhiteSpace(content) || !string.IsNullOrWhiteSpace(reasoning);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseOpenAiResponsesPayload(
        string payload,
        out string content,
        out string reasoning,
        out AiTokenUsage? tokenUsage)
    {
        content = string.Empty;
        reasoning = string.Empty;
        tokenUsage = null;

        if (string.IsNullOrWhiteSpace(payload))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            TryExtractOpenAiResponsesUsage(root, out tokenUsage);
            TryExtractOpenAiResponsesReasoning(root, out reasoning);

            if (TryExtractOpenAiResponsesContent(root, out content))
            {
                return !string.IsNullOrWhiteSpace(content) || !string.IsNullOrWhiteSpace(reasoning);
            }

            if (TryParseOpenAiNonStreamingPayload(payload, out var chatContent, out var chatReasoning))
            {
                content = chatContent;
                reasoning = string.IsNullOrWhiteSpace(reasoning) ? chatReasoning : reasoning;
                return !string.IsNullOrWhiteSpace(content) || !string.IsNullOrWhiteSpace(reasoning);
            }

            return !string.IsNullOrWhiteSpace(reasoning);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryExtractOpenAiResponsesContent(JsonElement root, out string content)
    {
        content = string.Empty;

        if (TryExtractTextProperty(root, "output_text", out content))
            return !string.IsNullOrWhiteSpace(content);

        if (root.TryGetProperty("response", out var response) &&
            response.ValueKind == JsonValueKind.Object &&
            TryExtractOpenAiResponsesContent(response, out content))
        {
            return !string.IsNullOrWhiteSpace(content);
        }

        if (!root.TryGetProperty("output", out var output) ||
            output.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var sb = new StringBuilder();
        foreach (var item in output.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                sb.Append(item.GetString());
                continue;
            }

            if (item.ValueKind != JsonValueKind.Object)
                continue;

            if (item.TryGetProperty("type", out var typeEl) &&
                typeEl.ValueKind == JsonValueKind.String &&
                typeEl.GetString()?.Contains("reasoning", StringComparison.OrdinalIgnoreCase) == true)
            {
                continue;
            }

            if (TryExtractTextProperty(item, "output_text", out var itemOutputText))
            {
                sb.Append(itemOutputText);
                continue;
            }

            if (TryExtractTextProperty(item, "text", out var itemText))
            {
                sb.Append(itemText);
                continue;
            }

            if (item.TryGetProperty("content", out var contentElement) &&
                TryExtractTextValue(contentElement, out var contentText))
            {
                sb.Append(contentText);
            }
        }

        content = sb.ToString();
        return !string.IsNullOrWhiteSpace(content);
    }

    private static bool TryExtractOpenAiResponsesReasoning(JsonElement root, out string reasoning)
    {
        reasoning = string.Empty;

        if (TryExtractTextProperty(root, "reasoning", out reasoning) ||
            TryExtractTextProperty(root, "reasoning_content", out reasoning))
        {
            return !string.IsNullOrWhiteSpace(reasoning);
        }

        if (root.TryGetProperty("response", out var response) &&
            response.ValueKind == JsonValueKind.Object &&
            TryExtractOpenAiResponsesReasoning(response, out reasoning))
        {
            return !string.IsNullOrWhiteSpace(reasoning);
        }

        if (!root.TryGetProperty("output", out var output) ||
            output.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var sb = new StringBuilder();
        foreach (var item in output.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            if (item.TryGetProperty("type", out var typeEl) &&
                typeEl.ValueKind == JsonValueKind.String &&
                typeEl.GetString()?.Contains("reasoning", StringComparison.OrdinalIgnoreCase) == true &&
                TryExtractTextValue(item, out var itemReasoning))
            {
                sb.Append(itemReasoning);
            }
        }

        reasoning = sb.ToString();
        return !string.IsNullOrWhiteSpace(reasoning);
    }

    private static bool TryExtractOpenAiResponsesUsage(JsonElement root, out AiTokenUsage? tokenUsage)
    {
        tokenUsage = null;

        if (root.TryGetProperty("usage", out var usage) &&
            usage.ValueKind == JsonValueKind.Object)
        {
            tokenUsage = new AiTokenUsage
            {
                InputTokens = ReadIntPropertyOrZero(usage, "input_tokens"),
                OutputTokens = ReadIntPropertyOrZero(usage, "output_tokens")
            };
            return true;
        }

        if (root.TryGetProperty("response", out var response) &&
            response.ValueKind == JsonValueKind.Object)
        {
            return TryExtractOpenAiResponsesUsage(response, out tokenUsage);
        }

        return false;
    }

}
