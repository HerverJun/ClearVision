// AiApiClient.Payloads.cs
// AI API 请求体、推理参数映射与 ExtraBody 合并
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public partial class AiApiClient
{
    private static Dictionary<string, object?> BuildAnthropicRequestBody(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        bool stream,
        AiReasoningSupportInfo support)
    {
        var body = CreateObjectMap(
            ("model", options.Model),
            ("max_tokens", options.MaxTokens),
            ("temperature", options.Temperature),
            ("system", systemPrompt),
            ("messages", messages.Select(BuildAnthropicMessage).ToArray()));
        if (stream)
        {
            body["stream"] = true;
        }

        MergeAdditionalBody(body, options.ExtraBody);
        ApplyExplicitReasoningOverrides(body, options, support);
        return body;
    }

    private static Dictionary<string, object?> BuildOpenAiRequestBody(
        List<object> apiMessages,
        AiGenerationOptions options,
        bool stream,
        AiReasoningSupportInfo support,
        AiModelCapabilities capabilities,
        bool includeModel = true)
    {
        var isReasonerPayload = support.FamilyId == AiReasoningModelFamilyCatalog.FamilyDeepSeekReasonerLocked;
        var reasoningPayload = ResolveOpenAiReasoningPayload(options, support);
        var body = CreateObjectMap(
            ("max_tokens", isReasonerPayload ? Math.Max(options.MaxTokens, 8192) : options.MaxTokens),
            ("messages", apiMessages));
        if (includeModel)
        {
            body["model"] = options.Model;
        }

        if (!isReasonerPayload)
        {
            if (reasoningPayload.AllowTemperature)
            {
                body["temperature"] = options.Temperature;
            }

            if (capabilities.SupportsJsonMode)
            {
                body["response_format"] = CreateObjectMap(("type", "json_object"));
            }
        }

        if (stream)
        {
            body["stream"] = true;
            // Anthropic uses message_start/message_delta for usage, not stream_options
            if (capabilities.SupportsStreamOptions)
            {
                body["stream_options"] = CreateObjectMap(("include_usage", true));
            }
        }

        MergeAdditionalBody(body, options.ExtraBody);
        if (!reasoningPayload.AllowTemperature)
        {
            body.Remove("temperature");
        }

        ApplyExplicitReasoningOverrides(body, options, support, reasoningPayload);
        return body;
    }

    private static Dictionary<string, object?> BuildOpenAiResponsesRequestBody(
        string systemPrompt,
        List<ChatMessage> messages,
        AiGenerationOptions options,
        bool stream,
        AiReasoningSupportInfo support)
    {
        var body = CreateObjectMap(
            ("model", options.Model),
            ("instructions", systemPrompt),
            ("input", BuildOpenAiResponsesInput(messages)),
            ("max_output_tokens", options.MaxTokens));

        if (stream)
        {
            body["stream"] = true;
        }

        var reasoningPayload = ResolveOpenAiReasoningPayload(options, support);
        if (support.FamilyId == AiReasoningModelFamilyCatalog.FamilyOpenAiGpt5 &&
            !string.IsNullOrWhiteSpace(reasoningPayload.WireReasoningEffort))
        {
            body["reasoning"] = CreateObjectMap(("effort", reasoningPayload.WireReasoningEffort));
        }

        if (reasoningPayload.AllowTemperature)
        {
            body["temperature"] = options.Temperature;
        }

        MergeAdditionalBody(body, options.ExtraBody);
        if (!reasoningPayload.AllowTemperature)
        {
            body.Remove("temperature");
        }

        ApplyExplicitReasoningOverrides(body, options, support, reasoningPayload, useResponsesApi: true);
        return body;
    }

    private static void ApplyExplicitReasoningOverrides(
        Dictionary<string, object?> body,
        AiGenerationOptions options,
        AiReasoningSupportInfo support,
        OpenAiReasoningPayload? openAiPayload = null,
        bool useResponsesApi = false)
    {
        var mode = ResolveSupportedReasoningMode(support, options.ReasoningMode);
        var effort = support.NormalizeEffort(options.ReasoningEffort);

        // 未知模型族保持 Auto 时，保留用户通过 ExtraBody 手动透传的 thinking/reasoning 字段（如 qwen3 等自定义开关）
        if (support.FamilyId == AiReasoningModelFamilyCatalog.FamilyUnknown && mode == AiReasoningModes.Auto)
            return;

        body.Remove("thinking");
        body.Remove("reasoning");
        body.Remove("reasoning_effort");
        if (mode == AiReasoningModes.Auto)
            return;

        switch (support.FamilyId)
        {
            case AiReasoningModelFamilyCatalog.FamilyOpenAiGpt5:
                if (!string.IsNullOrWhiteSpace(openAiPayload?.WireReasoningEffort))
                {
                    if (useResponsesApi)
                    {
                        body["reasoning"] = CreateObjectMap(("effort", openAiPayload.WireReasoningEffort));
                    }
                    else
                    {
                        body["reasoning_effort"] = openAiPayload.WireReasoningEffort;
                    }
                }
                break;
            case AiReasoningModelFamilyCatalog.FamilyAnthropicClaude:
                if (mode == AiReasoningModes.On)
                {
                    var budget = MapAnthropicBudget(effort);
                    body["thinking"] = CreateObjectMap(
                        ("type", "enabled"),
                        ("budget_tokens", budget));
                    var minTokens = budget + 512;
                    if (!TryReadInt(body.TryGetValue("max_tokens", out var currentValue) ? currentValue : null, out var currentMaxTokens) ||
                        currentMaxTokens <= budget)
                    {
                        body["max_tokens"] = minTokens;
                    }
                }
                break;
            case AiReasoningModelFamilyCatalog.FamilyDeepSeekChat:
                if (useResponsesApi)
                    break;
                if (mode == AiReasoningModes.On)
                {
                    body["thinking"] = CreateObjectMap(("type", "enabled"));
                }
                else if (mode == AiReasoningModes.Off)
                {
                    body["thinking"] = CreateObjectMap(("type", "disabled"));
                }
                break;
            case AiReasoningModelFamilyCatalog.FamilyGlmToggle:
                if (useResponsesApi)
                    break;
                body["thinking"] = CreateObjectMap(("type", mode == AiReasoningModes.On ? "enabled" : "disabled"));
                break;
        }
    }

    private static OpenAiReasoningPayload ResolveOpenAiReasoningPayload(
        AiGenerationOptions options,
        AiReasoningSupportInfo support)
    {
        var requestedMode = ResolveSupportedReasoningMode(support, options.ReasoningMode);
        var requestedEffort = support.NormalizeEffort(options.ReasoningEffort);

        var effectiveMode = support.GetEffectiveMode(requestedMode);
        string? wireReasoningEffort = null;
        if (support.FamilyId == AiReasoningModelFamilyCatalog.FamilyOpenAiGpt5 &&
            requestedMode != AiReasoningModes.Auto)
        {
            wireReasoningEffort = effectiveMode == AiReasoningModes.Off ? "none" : requestedEffort;
        }

        return new OpenAiReasoningPayload(
            requestedMode,
            requestedEffort,
            effectiveMode,
            wireReasoningEffort,
            support.AllowsTemperature(requestedMode));
    }

    /// <summary>按模型族能力尽力映射推理模式，不支持显式开关或锁定的配置自动回退为 Auto 忽略，不阻塞发包。</summary>
    private static string ResolveSupportedReasoningMode(AiReasoningSupportInfo support, string? requestedMode)
    {
        var normalized = AiReasoningModes.Normalize(requestedMode);
        return support.AllowsMode(normalized) ? normalized : AiReasoningModes.Auto;
    }

    private static int MapAnthropicBudget(string effort)
    {
        return effort switch
        {
            AiReasoningEfforts.Low => 1024,
            AiReasoningEfforts.XHigh => 3072,
            AiReasoningEfforts.High => 3072,
            _ => 2048
        };
    }

    private static bool TryReadInt(object? value, out int result)
    {
        switch (value)
        {
            case int intValue:
                result = intValue;
                return true;
            case long longValue when longValue is <= int.MaxValue and >= int.MinValue:
                result = (int)longValue;
                return true;
            case JsonElement element when element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var parsed):
                result = parsed;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static int ReadIntPropertyOrZero(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.Number ||
            !property.TryGetInt32(out var value))
        {
            return 0;
        }

        return value;
    }

    private static readonly HashSet<string> ProtectedTopLevelBodyFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "model",
        "stream",
        "messages",
        "input",
        "tools",
        "instructions",
        "system"
    };

    private static void MergeAdditionalBody(Dictionary<string, object?> body, Dictionary<string, JsonElement>? extraBody)
    {
        if (extraBody == null || extraBody.Count == 0)
            return;

        foreach (var kv in extraBody)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
                continue;

            var key = kv.Key.Trim();
            if (ProtectedTopLevelBodyFields.Contains(key))
                continue;

            var sourceValue = ConvertJsonElement(kv.Value);
            if (body.TryGetValue(key, out var existingValue) &&
                existingValue is Dictionary<string, object?> existingObject &&
                sourceValue is Dictionary<string, object?> sourceObject)
            {
                MergeAdditionalBody(existingObject, sourceObject);
                continue;
            }

            body[key] = sourceValue;
        }
    }

    private static void MergeAdditionalBody(Dictionary<string, object?> target, Dictionary<string, object?> source)
    {
        foreach (var kv in source)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
                continue;

            if (target.TryGetValue(kv.Key, out var existingValue) &&
                existingValue is Dictionary<string, object?> existingObject &&
                kv.Value is Dictionary<string, object?> sourceObject)
            {
                MergeAdditionalBody(existingObject, sourceObject);
                continue;
            }

            target[kv.Key] = kv.Value;
        }
    }

    private static object? ConvertJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject()
                .ToDictionary(
                    item => item.Name,
                    item => ConvertJsonElement(item.Value),
                    StringComparer.OrdinalIgnoreCase),
            JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonElement).ToList(),
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var longValue) => longValue,
            JsonValueKind.Number when element.TryGetDouble(out var doubleValue) => doubleValue,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => element.GetRawText()
        };
    }

}
