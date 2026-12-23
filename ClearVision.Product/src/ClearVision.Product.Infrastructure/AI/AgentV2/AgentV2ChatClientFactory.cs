#pragma warning disable OPENAI001
#pragma warning disable MAAI001

using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 基于现成官方 OpenAI SDK + Microsoft.Extensions.AI.OpenAI 构造 IChatClient，
/// 直接复用现有 AiModelConfig / AiConfigStore 配置（含自定义认证头、ExtraHeaders/ExtraQuery/ExtraBody 与 Reasoning 设定）。
/// </summary>
public static class AgentV2ChatClientFactory
{
    public const int DefaultMaxToolIterations = 24;
    public const int MaxAllowedToolIterations = 32;

    public static IChatClient CreateChatClient(
        AiModelConfig config,
        AgentV2SessionState sessionState,
        int maxToolIterations = DefaultMaxToolIterations,
        Action<AgentV2ProgressEvent>? onProgress = null,
        AgentV2TurnExecutionTracker? tracker = null,
        bool enableFunctionInvocation = true)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sessionState);

        var protocol = AiModelConfig.NormalizeProtocol(config.Protocol, config.Provider);
        if (!string.Equals(protocol, AiModelConfig.ProtocolOpenAiCompatible, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"Agent V2 当前仅启用 openai_compatible 协议（支持 responses 与 chat_completions），当前模型协议为 '{protocol}'。");
        }

        if (string.IsNullOrWhiteSpace(config.BaseUrl))
        {
            var requiresExplicitBaseUrl =
                !string.IsNullOrWhiteSpace(config.ProviderId) ||
                !string.Equals((config.Provider ?? string.Empty).Trim(), "OpenAI", StringComparison.OrdinalIgnoreCase);
            if (requiresExplicitBaseUrl)
            {
                throw new InvalidOperationException(
                    "未配置上游连接地址 (BaseUrl)，已阻止向公网默认地址外发请求，请先在 AI 设置中填写有效的 BaseUrl。");
            }
        }
        else if (!AiEndpointResolver.TryValidateHttpBaseUrl(config.BaseUrl, allowEmpty: false, out var urlError))
        {
            throw new InvalidOperationException(urlError);
        }

        var rawApiKey = config.ApiKey?.Trim() ?? string.Empty;
        var apiKey = string.IsNullOrEmpty(rawApiKey) ? "no-key" : rawApiKey;
        var endpoint = NormalizeOpenAiBaseEndpoint(config.BaseUrl);
        var wireApi = AiModelConfig.NormalizeWireApi(config.WireApi);
        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = endpoint,
            NetworkTimeout = TimeSpan.FromMilliseconds(Math.Clamp(config.TimeoutMs, 15_000, 600_000)),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 1)
        };

        var needsPipelinePolicy =
            config.ExtraHeaders is { Count: > 0 } ||
            config.ExtraQuery is { Count: > 0 } ||
            config.ExtraBody is { Count: > 0 } ||
            string.IsNullOrEmpty(rawApiKey) ||
            string.Equals(config.AuthMode, AiModelConfig.AuthModeNone, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(config.AuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase) ||
            HasExplicitReasoningOverride(config);

        if (needsPipelinePolicy)
        {
            // 必须挂载在 BeforeTransport（位于 OpenAI SDK 内部 ApiKeyAuthenticationPolicy 之后），
            // 否则自定义 Authorization / header_key / none 模式会被 SDK 后置鉴权覆写回 Bearer 头。
            clientOptions.AddPolicy(new ModelConfigPipelinePolicy(config, wireApi), PipelinePosition.BeforeTransport);
        }

        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), clientOptions);

        IChatClient rawClient = string.Equals(wireApi, AiModelConfig.WireApiResponses, StringComparison.OrdinalIgnoreCase)
            ? openAiClient.GetResponsesClient().AsIChatClientWithStoredOutputDisabled(config.Model)
            : openAiClient.GetChatClient(config.Model).AsIChatClient();

        var builder = rawClient.AsBuilder();
        if (enableFunctionInvocation)
        {
            builder.UseFunctionInvocation(configure: client =>
            {
                client.MaximumIterationsPerRequest = Math.Clamp(maxToolIterations, 1, MaxAllowedToolIterations);
                client.AllowConcurrentInvocation = false;
                client.IncludeDetailedErrors = true;
            });
        }

        // ChatClientBuilder 按添加顺序从外到内包装：
        // 外层 UseFunctionInvocation (自动多轮工具调用) -> 内层 ToolImageObservationDelegatingChatClient (注入结果图与追踪终态) -> 官方 SDK
        return builder
            .Use(inner => new ToolImageObservationDelegatingChatClient(inner, sessionState, onProgress, tracker))
            .Build();
    }

    public static Uri NormalizeOpenAiBaseEndpoint(string? baseUrl)
    {
        return new Uri(AiEndpointResolver.ResolveOpenAiBaseUrl(baseUrl));
    }

    private static bool HasExplicitReasoningOverride(AiModelConfig config)
    {
        var requestedMode = AiReasoningModes.Normalize(config.Reasoning?.Mode);
        if (requestedMode == AiReasoningModes.Auto)
        {
            return false;
        }

        var support = AiReasoningModelFamilyCatalog.Resolve(config);
        return support.AllowsMode(requestedMode);
    }

    /// <summary>
    /// 透传 AiModelConfig 中的自定义 Header / Query / 非标准认证头 / ExtraBody 与显式 Reasoning 设定。
    /// </summary>
    private sealed class ModelConfigPipelinePolicy : PipelinePolicy
    {
        private readonly AiModelConfig _config;
        private readonly string _wireApi;

        public ModelConfigPipelinePolicy(AiModelConfig config, string wireApi)
        {
            _config = config;
            _wireApi = wireApi;
        }

        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            ApplyOverrides(message.Request);
            ProcessNext(message, pipeline, currentIndex);
        }

        public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            ApplyOverrides(message.Request);
            return ProcessNextAsync(message, pipeline, currentIndex);
        }

        private void ApplyOverrides(PipelineRequest request)
        {
            var rawKey = _config.ApiKey?.Trim() ?? string.Empty;
            if (string.Equals(_config.AuthMode, AiModelConfig.AuthModeNone, StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Remove("Authorization");
            }
            else if (string.Equals(_config.AuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Remove("Authorization");
                if (!string.IsNullOrWhiteSpace(_config.AuthHeaderName) && !string.IsNullOrEmpty(rawKey))
                {
                    request.Headers.Set(_config.AuthHeaderName.Trim(), rawKey);
                }
            }
            else if (string.IsNullOrEmpty(rawKey))
            {
                // 内网免密模型（如 vLLM/Ollama）未填写 ApiKey 时清除 SDK 占位 Authorization: Bearer no-key
                request.Headers.Remove("Authorization");
            }

            if (_config.ExtraHeaders != null)
            {
                foreach (var (key, value) in _config.ExtraHeaders)
                {
                    if (!string.IsNullOrWhiteSpace(key) && value != null)
                    {
                        request.Headers.Set(key.Trim(), value);
                    }
                }
            }

            if (_config.ExtraQuery is { Count: > 0 } && request.Uri != null)
            {
                var builder = new UriBuilder(request.Uri);
                var existing = string.IsNullOrWhiteSpace(builder.Query)
                    ? string.Empty
                    : builder.Query.TrimStart('?');
                var overrideEntries = _config.ExtraQuery
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                    .Select(kv => (Key: kv.Key.Trim(), EncodedKey: Uri.EscapeDataString(kv.Key.Trim()), Value: kv.Value ?? string.Empty))
                    .ToList();
                if (overrideEntries.Count > 0)
                {
                    var overrideKeySet = new HashSet<string>(overrideEntries.Select(e => e.EncodedKey), StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in overrideEntries)
                    {
                        overrideKeySet.Add(entry.Key);
                    }

                    // 幂等合并查询参数：重试再次经过 BeforeTransport 时先替换同名键，避免重复追加 api-version=...&api-version=...
                    var keptExisting = existing
                        .Split('&', StringSplitOptions.RemoveEmptyEntries)
                        .Where(part =>
                        {
                            var eq = part.IndexOf('=');
                            var rawKey = eq >= 0 ? part[..eq] : part;
                            var decodedKey = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
                            return !overrideKeySet.Contains(rawKey) && !overrideKeySet.Contains(decodedKey);
                        });
                    var additions = overrideEntries.Select(e => $"{e.EncodedKey}={Uri.EscapeDataString(e.Value)}");
                    builder.Query = string.Join("&", keptExisting.Concat(additions));
                    request.Uri = builder.Uri;
                }
            }

            ApplyJsonBodyOverrides(request);
        }

        private static readonly HashSet<string> ProtectedBodyFields = new(StringComparer.OrdinalIgnoreCase)
        {
            "model",
            "stream",
            "messages",
            "input",
            "tools",
            "instructions",
            "system"
        };

        private static bool RemovePropertyIgnoreCase(JsonObject root, string propertyName)
        {
            var removed = false;
            var matchedKeys = root
                .Select(kv => kv.Key)
                .Where(k => string.Equals(k, propertyName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var key in matchedKeys)
            {
                removed |= root.Remove(key);
            }

            return removed;
        }

        private static void SetPropertyIgnoreCase(JsonObject root, string propertyName, JsonNode? value)
        {
            RemovePropertyIgnoreCase(root, propertyName);
            root[propertyName] = value;
        }

        private void ApplyJsonBodyOverrides(PipelineRequest request)
        {
            var hasExtraBody = _config.ExtraBody is { Count: > 0 };
            var hasReasoning = HasExplicitReasoningOverride(_config);
            if ((!hasExtraBody && !hasReasoning) ||
                request.Content == null ||
                !string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            using var buffer = new MemoryStream();
            request.Content.WriteTo(buffer, CancellationToken.None);
            if (buffer.Length == 0)
            {
                return;
            }

            var originalBytes = buffer.ToArray();
            JsonObject? root;
            try
            {
                root = JsonNode.Parse(Encoding.UTF8.GetString(originalBytes)) as JsonObject;
            }
            catch
            {
                request.Content = BinaryContent.Create(BinaryData.FromBytes(originalBytes));
                return;
            }

            if (root == null)
            {
                request.Content = BinaryContent.Create(BinaryData.FromBytes(originalBytes));
                return;
            }

            var modified = false;

            if (hasExtraBody && _config.ExtraBody != null)
            {
                foreach (var (key, value) in _config.ExtraBody)
                {
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        continue;
                    }

                    var trimmedKey = key.Trim();
                    if (ProtectedBodyFields.Contains(trimmedKey))
                    {
                        continue;
                    }

                    SetPropertyIgnoreCase(root, trimmedKey, JsonNode.Parse(value.GetRawText()));
                    modified = true;
                }
            }

            if (hasReasoning)
            {
                modified |= ApplyReasoningFields(root);
            }

            var finalBytes = modified ? Encoding.UTF8.GetBytes(root.ToJsonString()) : originalBytes;
            request.Content = BinaryContent.Create(BinaryData.FromBytes(finalBytes));
        }

        private bool ApplyReasoningFields(JsonObject root)
        {
            var support = AiReasoningModelFamilyCatalog.Resolve(_config);
            var requestedMode = AiReasoningModes.Normalize(_config.Reasoning?.Mode);
            if (requestedMode == AiReasoningModes.Auto || !support.AllowsMode(requestedMode))
            {
                return false;
            }

            var effort = support.NormalizeEffort(_config.Reasoning?.Effort);
            var effectiveMode = support.GetEffectiveMode(requestedMode);
            var isResponsesApi = string.Equals(_wireApi, AiModelConfig.WireApiResponses, StringComparison.OrdinalIgnoreCase);

            var modified = false;
            if (!support.AllowsTemperature(requestedMode))
            {
                modified |= RemovePropertyIgnoreCase(root, "temperature");
            }

            switch (support.FamilyId)
            {
                case AiReasoningModelFamilyCatalog.FamilyOpenAiGpt5:
                {
                    var wireEffort = effectiveMode == AiReasoningModes.Off ? "none" : effort;
                    RemovePropertyIgnoreCase(root, "thinking");
                    if (isResponsesApi)
                    {
                        RemovePropertyIgnoreCase(root, "reasoning_effort");
                        SetPropertyIgnoreCase(root, "reasoning", new JsonObject { ["effort"] = wireEffort });
                    }
                    else
                    {
                        RemovePropertyIgnoreCase(root, "reasoning");
                        SetPropertyIgnoreCase(root, "reasoning_effort", wireEffort);
                    }
                    return true;
                }

                case AiReasoningModelFamilyCatalog.FamilyDeepSeekChat:
                case AiReasoningModelFamilyCatalog.FamilyGlmToggle:
                    if (isResponsesApi)
                    {
                        return modified;
                    }

                    RemovePropertyIgnoreCase(root, "reasoning");
                    RemovePropertyIgnoreCase(root, "reasoning_effort");
                    SetPropertyIgnoreCase(root, "thinking", new JsonObject
                    {
                        ["type"] = requestedMode == AiReasoningModes.On ? "enabled" : "disabled"
                    });
                    return true;

                default:
                    return modified;
            }
        }
    }
}
