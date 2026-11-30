#pragma warning disable OPENAI001
#pragma warning disable MAAI001

using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using OpenAI;
using OpenAI.Responses;

namespace ClearVision.Product.Infrastructure.AI.AgentV2;

/// <summary>
/// 基于现成官方 OpenAI SDK + Microsoft.Extensions.AI.OpenAI 构造 IChatClient，
/// 直接复用现有 AiModelConfig / AiConfigStore 配置，不重写底层 HTTP/SSE 协议。
/// </summary>
public static class AgentV2ChatClientFactory
{
    public static IChatClient CreateChatClient(
        AiModelConfig config,
        AgentV2SessionState sessionState,
        int maxToolIterations = 12,
        Action<AgentV2ProgressEvent>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(sessionState);

        var protocol = AiModelConfig.NormalizeProtocol(config.Protocol, config.Provider);
        if (!string.Equals(protocol, AiModelConfig.ProtocolOpenAiCompatible, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(
                $"阶段 1 原型当前仅启用 openai_compatible 协议（支持 responses 与 chat_completions），当前模型协议为 '{protocol}'。");
        }

        var apiKey = string.IsNullOrWhiteSpace(config.ApiKey) ? "no-key" : config.ApiKey.Trim();
        var endpoint = NormalizeOpenAiBaseEndpoint(config.BaseUrl);
        var clientOptions = new OpenAIClientOptions
        {
            Endpoint = endpoint,
            NetworkTimeout = TimeSpan.FromMilliseconds(Math.Clamp(config.TimeoutMs, 15_000, 300_000)),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 1)
        };

        if (config.ExtraHeaders is { Count: > 0 } ||
            config.ExtraQuery is { Count: > 0 } ||
            string.Equals(config.AuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase))
        {
            clientOptions.AddPolicy(new ModelConfigPipelinePolicy(config), PipelinePosition.PerCall);
        }

        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), clientOptions);
        var wireApi = AiModelConfig.NormalizeWireApi(config.WireApi);

        IChatClient rawClient = string.Equals(wireApi, AiModelConfig.WireApiResponses, StringComparison.OrdinalIgnoreCase)
            ? openAiClient.GetResponsesClient().AsIChatClientWithStoredOutputDisabled(config.Model)
            : openAiClient.GetChatClient(config.Model).AsIChatClient();

        // ChatClientBuilder 按添加顺序从外到内包装：
        // 外层 UseFunctionInvocation (自动多轮工具调用) -> 内层 ToolImageObservationDelegatingChatClient (每次调用模型前注入工具结果图) -> 官方 SDK
        return rawClient
            .AsBuilder()
            .UseFunctionInvocation(configure: client =>
            {
                client.MaximumIterationsPerRequest = Math.Clamp(maxToolIterations, 1, 20);
                client.AllowConcurrentInvocation = false;
                client.IncludeDetailedErrors = true;
            })
            .Use(inner => new ToolImageObservationDelegatingChatClient(inner, sessionState, onProgress))
            .Build();
    }

    public static Uri NormalizeOpenAiBaseEndpoint(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return new Uri("https://api.openai.com/v1");
        }

        var trimmed = baseUrl.Trim().TrimEnd('/');
        string[] suffixes = ["/chat/completions", "/responses"];
        foreach (var suffix in suffixes)
        {
            if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[..^suffix.Length].TrimEnd('/');
                break;
            }
        }

        if (!trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            trimmed += "/v1";
        }

        return new Uri(trimmed);
    }

    /// <summary>
    /// 透传 AiModelConfig 中的自定义 Header / Query / 非标准认证头，避免重写官方 SDK。
    /// </summary>
    private sealed class ModelConfigPipelinePolicy : PipelinePolicy
    {
        private readonly AiModelConfig _config;

        public ModelConfigPipelinePolicy(AiModelConfig config)
        {
            _config = config;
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
            if (string.Equals(_config.AuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(_config.AuthHeaderName) &&
                !string.IsNullOrWhiteSpace(_config.ApiKey))
            {
                request.Headers.Remove("Authorization");
                request.Headers.Set(_config.AuthHeaderName.Trim(), _config.ApiKey.Trim());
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
                var additions = _config.ExtraQuery
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
                    .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value ?? string.Empty)}");
                var joined = string.Join("&", additions);
                builder.Query = string.IsNullOrEmpty(existing) ? joined : $"{existing}&{joined}";
                request.Uri = builder.Uri;
            }
        }
    }
}
