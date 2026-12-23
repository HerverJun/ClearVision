// AiProviderCatalog.cs
// AI 服务商内置目录与自定义协议定义（单一事实源）
namespace ClearVision.Product.Infrastructure.AI;

public sealed record AiProviderCatalogItem(
    string Id,
    string Name,
    string Category,
    string Provider,
    string Protocol,
    string DefaultWireApi,
    string DefaultBaseUrl,
    string AuthMode,
    bool RequiresApiKey,
    bool SupportsModelDiscovery,
    bool SupportsAgentV2,
    IReadOnlyList<string> SuggestedModels);

public sealed record AiCustomProtocolOption(
    string Id,
    string Label,
    string Provider,
    string Protocol,
    string WireApi,
    string AuthMode,
    bool RequiresApiKey,
    bool SupportsModelDiscovery,
    bool SupportsAgentV2);

public static class AiProviderCatalog
{
    public const string CustomOpenAiChat = "openai_chat";
    public const string CustomOpenAiResponses = "openai_responses";
    public const string CustomAnthropicMessages = "anthropic_messages";
    public const string CustomOllamaNative = "ollama_native";

    public static IReadOnlyList<AiProviderCatalogItem> Presets { get; } =
    [
        new(
            Id: "deepseek",
            Name: "DeepSeek",
            Category: "cloud",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://api.deepseek.com",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["deepseek-chat", "deepseek-reasoner"]),
        new(
            Id: "openai",
            Name: "OpenAI",
            Category: "cloud",
            Provider: "OpenAI API",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://api.openai.com/v1",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["gpt-4o", "gpt-4.1", "gpt-5.2"]),
        new(
            Id: "anthropic",
            Name: "Anthropic Claude",
            Category: "cloud",
            Provider: "Anthropic Claude",
            Protocol: AiModelConfig.ProtocolAnthropic,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://api.anthropic.com",
            AuthMode: AiModelConfig.AuthModeHeaderKey,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: false,
            SuggestedModels: ["claude-sonnet-4-5", "claude-opus-4-1"]),
        new(
            Id: "moonshot",
            Name: "Moonshot Kimi",
            Category: "cloud",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://api.moonshot.cn/v1",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["kimi-k2-0905-preview", "moonshot-v1-8k"]),
        new(
            Id: "zhipu",
            Name: "智谱 GLM",
            Category: "cloud",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://open.bigmodel.cn/api/paas/v4",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["glm-4.5", "glm-4.5-air"]),
        new(
            Id: "dashscope",
            Name: "阿里云百炼（通义千问）",
            Category: "cloud",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://dashscope.aliyuncs.com/compatible-mode/v1",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["qwen-max", "qwen-plus", "qwen-vl-max"]),
        new(
            Id: "siliconflow",
            Name: "硅基流动",
            Category: "cloud",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://api.siliconflow.cn/v1",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["deepseek-ai/DeepSeek-V3", "Qwen/Qwen2.5-72B-Instruct"]),
        new(
            Id: "openrouter",
            Name: "OpenRouter",
            Category: "cloud",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "https://openrouter.ai/api/v1",
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: ["openai/gpt-4o", "anthropic/claude-sonnet-4"]),
        new(
            Id: "ollama",
            Name: "Ollama（本地）",
            Category: "local",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOllamaNative,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "http://127.0.0.1:11434",
            AuthMode: AiModelConfig.AuthModeNone,
            RequiresApiKey: false,
            SupportsModelDiscovery: true,
            SupportsAgentV2: false,
            SuggestedModels: ["qwen2.5:14b", "llama3.1:8b"]),
        new(
            Id: "lmstudio",
            Name: "LM Studio（本地）",
            Category: "local",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            DefaultWireApi: AiModelConfig.WireApiChatCompletions,
            DefaultBaseUrl: "http://127.0.0.1:1234/v1",
            AuthMode: AiModelConfig.AuthModeNone,
            RequiresApiKey: false,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true,
            SuggestedModels: [])
    ];

    public static IReadOnlyList<AiCustomProtocolOption> CustomProtocols { get; } =
    [
        new(
            Id: CustomOpenAiChat,
            Label: "OpenAI Chat Completions",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            WireApi: AiModelConfig.WireApiChatCompletions,
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true),
        new(
            Id: CustomOpenAiResponses,
            Label: "OpenAI Responses",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOpenAiCompatible,
            WireApi: AiModelConfig.WireApiResponses,
            AuthMode: AiModelConfig.AuthModeBearer,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: true),
        new(
            Id: CustomAnthropicMessages,
            Label: "Anthropic Messages",
            Provider: "Anthropic Claude",
            Protocol: AiModelConfig.ProtocolAnthropic,
            WireApi: AiModelConfig.WireApiChatCompletions,
            AuthMode: AiModelConfig.AuthModeHeaderKey,
            RequiresApiKey: true,
            SupportsModelDiscovery: true,
            SupportsAgentV2: false),
        new(
            Id: CustomOllamaNative,
            Label: "Ollama Native",
            Provider: "OpenAI Compatible",
            Protocol: AiModelConfig.ProtocolOllamaNative,
            WireApi: AiModelConfig.WireApiChatCompletions,
            AuthMode: AiModelConfig.AuthModeNone,
            RequiresApiKey: false,
            SupportsModelDiscovery: true,
            SupportsAgentV2: false)
    ];

    public static AiProviderCatalogItem? FindPreset(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
            return null;

        var key = presetId.Trim();
        return Presets.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
    }

    public static AiCustomProtocolOption? FindCustomProtocol(string? customProtocolId)
    {
        if (string.IsNullOrWhiteSpace(customProtocolId))
            return null;

        var key = customProtocolId.Trim();
        return CustomProtocols.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase));
    }

    public static string? InferPresetId(string? baseUrl, string? protocol)
    {
        var normalizedProtocol = AiModelConfig.NormalizeProtocol(protocol, null);
        if (normalizedProtocol == AiModelConfig.ProtocolOllamaNative)
            return "ollama";

        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return normalizedProtocol == AiModelConfig.ProtocolAnthropic ? "anthropic" : null;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.Contains("deepseek.com")) return "deepseek";
        if (host.Contains("api.openai.com")) return "openai";
        if (host.Contains("anthropic.com")) return "anthropic";
        if (host.Contains("moonshot.cn")) return "moonshot";
        if (host.Contains("bigmodel.cn")) return "zhipu";
        if (host.Contains("dashscope.aliyuncs.com")) return "dashscope";
        if (host.Contains("siliconflow.cn")) return "siliconflow";
        if (host.Contains("openrouter.ai")) return "openrouter";
        if ((host is "127.0.0.1" or "localhost") && uri.Port == 11434) return "ollama";
        if ((host is "127.0.0.1" or "localhost") && uri.Port == 1234) return "lmstudio";
        return null;
    }

    public static string ResolveApiFormat(string? protocol, string? wireApi)
    {
        var normalizedProtocol = AiModelConfig.NormalizeProtocol(protocol, null);
        var normalizedWireApi = AiModelConfig.NormalizeWireApi(wireApi);
        return normalizedProtocol switch
        {
            AiModelConfig.ProtocolAnthropic => CustomAnthropicMessages,
            AiModelConfig.ProtocolOllamaNative => CustomOllamaNative,
            AiModelConfig.ProtocolOpenAiCompatible when normalizedWireApi == AiModelConfig.WireApiResponses => CustomOpenAiResponses,
            _ => CustomOpenAiChat
        };
    }

    public static void ApplyPresetDefaults(AiProviderConfig provider)
    {
        var preset = FindPreset(provider.PresetId);
        if (preset == null)
            return;

        provider.PresetId = preset.Id;
        if (string.IsNullOrWhiteSpace(provider.Name))
            provider.Name = preset.Name;
        if (string.IsNullOrWhiteSpace(provider.Provider))
            provider.Provider = preset.Provider;
        if (string.IsNullOrWhiteSpace(provider.Protocol))
            provider.Protocol = preset.Protocol;
        if (string.IsNullOrWhiteSpace(provider.DefaultWireApi))
            provider.DefaultWireApi = preset.DefaultWireApi;
        if (string.IsNullOrWhiteSpace(provider.BaseUrl))
            provider.BaseUrl = preset.DefaultBaseUrl;
        if (string.IsNullOrWhiteSpace(provider.AuthMode))
            provider.AuthMode = preset.AuthMode;
    }

    public static void ApplyCustomProtocol(AiProviderConfig provider, string? apiFormat)
    {
        var option = FindCustomProtocol(apiFormat);
        if (option == null)
            return;

        provider.Provider = option.Provider;
        provider.Protocol = option.Protocol;
        provider.DefaultWireApi = option.WireApi;
        if (string.IsNullOrWhiteSpace(provider.AuthMode))
        {
            provider.AuthMode = option.AuthMode;
            provider.AuthHeaderName = null;
        }
        else if (!string.Equals(provider.AuthMode, AiModelConfig.AuthModeHeaderKey, StringComparison.OrdinalIgnoreCase))
        {
            provider.AuthHeaderName = null;
        }
    }
}
