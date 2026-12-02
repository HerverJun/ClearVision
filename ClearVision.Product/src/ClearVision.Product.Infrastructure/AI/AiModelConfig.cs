// AiModelConfig.cs
// AI 模型配置
// 定义模型连接、鉴权与能力参数配置
// 作者：蘅芜君
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

/// <summary>
/// 单个 AI 模型的完整配置
/// </summary>
public class AiModelConfig
{
    public const string ProtocolOpenAiCompatible = "openai_compatible";
    public const string ProtocolAnthropic = "anthropic";
    public const string ProtocolAzureOpenAi = "azure_openai";
    public const string ProtocolOllamaNative = "ollama_native";

    public const string WireApiChatCompletions = "chat_completions";
    public const string WireApiResponses = "responses";

    public const string AuthModeBearer = "bearer";
    public const string AuthModeHeaderKey = "header_key";
    public const string AuthModeNone = "none";

    public const string RoleGeneration = "generation";
    public const string RolePlanner = "planner";
    public const string RoleShadowEval = "vision-agent-shadow-eval";
    public const string RoleReasoning = "reasoning";
    public const string RoleFallback = "fallback";
    public const string RoleValidation = "validation";
    public const string RoleVision = "vision";

    /// <summary>唯一标识</summary>
    public string Id { get; set; } = $"model_{Guid.NewGuid():N}";

    /// <summary>显示名称（如"DeepSeek"、"Kimi"）</summary>
    public string Name { get; set; } = "新建模型";

    /// <summary>API 协议："OpenAI" / "OpenAI Compatible" / "Anthropic"</summary>
    public string? DisplayName { get; set; }

    public string Provider { get; set; } = "OpenAI Compatible";

    /// <summary>所属服务商（连接）ID；连接字段在运行时由服务商填充。</summary>
    public string? ProviderId { get; set; }

    /// <summary>真实 API 密钥（GET 接口不返回此字段）</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>模型标识（如 deepseek-reasoner, gpt-4o）</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>自定义 API 端点地址（可选）</summary>
    public string? BaseUrl { get; set; }

    /// <summary>请求超时（毫秒）</summary>
    public int TimeoutMs { get; set; } = 120000;

    /// <summary>是否为当前激活模型</summary>
    public bool IsActive { get; set; }

    /// <summary>模型能力声明（可选，未配置时按 Provider/Model 推导）</summary>
    public bool IsEnabled { get; set; } = true;

    public AiModelCapabilities? Capabilities { get; set; }

    /// <summary>Protocol identity for provider routing.</summary>
    public string? Protocol { get; set; }

    /// <summary>OpenAI-compatible wire API: chat_completions | responses.</summary>
    public string? WireApi { get; set; }

    /// <summary>Authentication mode: bearer | header_key | none.</summary>
    public string? AuthMode { get; set; }

    /// <summary>Header name when auth mode requires explicit key header.</summary>
    public string? AuthHeaderName { get; set; }

    /// <summary>Additional HTTP headers to send.</summary>
    public Dictionary<string, string>? ExtraHeaders { get; set; }

    /// <summary>Additional query parameters to append.</summary>
    public Dictionary<string, string>? ExtraQuery { get; set; }

    /// <summary>Additional JSON body fields.</summary>
    public Dictionary<string, JsonElement>? ExtraBody { get; set; }

    /// <summary>Explicit reasoning / thinking settings.</summary>
    public AiReasoningSettings? Reasoning { get; set; }

    /// <summary>Logical role bindings for selector policies.</summary>
    public List<string>? RoleBindings { get; set; }

    /// <summary>Priority used by fallback ordering. Smaller number = higher priority.</summary>
    public string? ModelRole { get; set; }

    public int? Priority { get; set; }

    public string? Remark { get; set; }

    public DateTimeOffset? CreatedAt { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public string? LastTestStatus { get; set; }

    public DateTimeOffset? LastTestAt { get; set; }

    public int? LastTestLatencyMs { get; set; }

    public AiModelCapabilities GetEffectiveCapabilities()
    {
        return (Capabilities?.Clone() ?? AiModelCapabilities.Infer(Provider, Model)).Normalize();
    }

    public AiReasoningSupportInfo GetReasoningSupport()
    {
        return AiReasoningModelFamilyCatalog.Resolve(this);
    }

    public void NormalizeAdvancedFields()
    {
        var protocol = NormalizeProtocol(Protocol, Provider);
        Protocol = protocol;
        WireApi = NormalizeWireApi(WireApi);

        if (string.IsNullOrWhiteSpace(Provider))
            Provider = GetLegacyProviderByProtocol(protocol);

        AuthMode = NormalizeAuthMode(AuthMode, protocol);
        AuthHeaderName = NormalizeAuthHeaderName(AuthHeaderName, AuthMode!, protocol);
        RoleBindings = NormalizeRoleBindings(RoleBindings, ModelRole);
        ModelRole = NormalizeModelRole(ModelRole, RoleBindings);
        Priority ??= 100;
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName.Trim();
        Remark = string.IsNullOrWhiteSpace(Remark) ? null : Remark.Trim();
        LastTestStatus = string.IsNullOrWhiteSpace(LastTestStatus)
            ? "untested"
            : LastTestStatus.Trim().ToLowerInvariant();
        CreatedAt ??= DateTimeOffset.UtcNow;
        UpdatedAt ??= CreatedAt;

        ExtraHeaders = NormalizeStringMap(ExtraHeaders);
        ExtraQuery = NormalizeStringMap(ExtraQuery);
        ExtraBody = NormalizeJsonMap(ExtraBody);
        Reasoning = (Reasoning?.Clone() ?? new AiReasoningSettings()).Normalize();
        var reasoningSupport = GetReasoningSupport();
        Reasoning.Mode = reasoningSupport.NormalizeMode(Reasoning.Mode);
        Reasoning.Effort = reasoningSupport.NormalizeEffort(Reasoning.Effort);
    }

    public void ValidateReasoningConfiguration()
    {
        var normalizedReasoning = (Reasoning?.Clone() ?? new AiReasoningSettings()).Normalize();
        var support = GetReasoningSupport();
        if (!support.AllowsMode(normalizedReasoning.Mode))
        {
            if (normalizedReasoning.Mode == AiReasoningModes.Off && support.IsModelLockedOn)
            {
                throw new InvalidOperationException(
                    $"{support.FamilyName} 当前按固定思考模型处理，不支持关闭 reasoning / thinking。");
            }

            throw new InvalidOperationException(
                $"{support.FamilyName} 当前仅支持 {string.Join(" / ", support.AllowedModes.Select(FormatModeLabel))} 推理模式。");
        }

        if (normalizedReasoning.Mode != AiReasoningModes.Off &&
            !support.AllowsEffort(normalizedReasoning.Effort))
        {
            throw new InvalidOperationException(
                $"{support.FamilyName} 当前仅支持 {string.Join(" / ", support.AllowedEfforts.Select(FormatEffortLabel))} 思考强度。");
        }
    }

    public static string NormalizeProtocol(string? protocol, string? provider)
    {
        if (!string.IsNullOrWhiteSpace(protocol))
        {
            var normalized = protocol.Trim().ToLowerInvariant();
            return normalized switch
            {
                ProtocolAnthropic => ProtocolAnthropic,
                ProtocolAzureOpenAi => ProtocolAzureOpenAi,
                ProtocolOllamaNative => ProtocolOllamaNative,
                _ => ProtocolOpenAiCompatible
            };
        }

        var providerKey = (provider ?? string.Empty).ToLowerInvariant();
        if (providerKey.Contains("anthropic"))
            return ProtocolAnthropic;
        if (providerKey.Contains("azure"))
            return ProtocolAzureOpenAi;
        if (providerKey.Contains("ollama"))
            return ProtocolOllamaNative;
        return ProtocolOpenAiCompatible;
    }

    public static string GetLegacyProviderByProtocol(string? protocol)
    {
        var normalized = NormalizeProtocol(protocol, null);
        return normalized switch
        {
            ProtocolAnthropic => "Anthropic Claude",
            ProtocolAzureOpenAi => "OpenAI API",
            ProtocolOllamaNative => "OpenAI Compatible",
            _ => "OpenAI Compatible"
        };
    }

    public static string NormalizeAuthMode(string? authMode, string protocol)
    {
        if (!string.IsNullOrWhiteSpace(authMode))
        {
            var normalized = authMode.Trim().ToLowerInvariant();
            return normalized switch
            {
                AuthModeNone => AuthModeNone,
                AuthModeHeaderKey => AuthModeHeaderKey,
                _ => AuthModeBearer
            };
        }

        var normalizedProtocol = NormalizeProtocol(protocol, null);
        return normalizedProtocol switch
        {
            ProtocolOllamaNative => AuthModeNone,
            ProtocolAnthropic => AuthModeHeaderKey,
            ProtocolAzureOpenAi => AuthModeHeaderKey,
            _ => AuthModeBearer
        };
    }

    public static string NormalizeWireApi(string? wireApi)
    {
        if (string.IsNullOrWhiteSpace(wireApi))
            return WireApiChatCompletions;

        var normalized = wireApi.Trim().ToLowerInvariant().Replace("-", "_").Replace("/", "_");
        return normalized switch
        {
            "response" => WireApiResponses,
            WireApiResponses => WireApiResponses,
            "chat" => WireApiChatCompletions,
            "chat_completion" => WireApiChatCompletions,
            WireApiChatCompletions => WireApiChatCompletions,
            _ => WireApiChatCompletions
        };
    }

    public static string NormalizeAuthHeaderName(string? authHeaderName, string authMode, string? protocol = null)
    {
        var normalizedAuthMode = NormalizeAuthMode(authMode, ProtocolOpenAiCompatible);
        if (normalizedAuthMode == AuthModeNone)
            return string.Empty;

        if (!string.IsNullOrWhiteSpace(authHeaderName))
            return authHeaderName.Trim();

        if (normalizedAuthMode != AuthModeHeaderKey)
            return "Authorization";

        var normalizedProtocol = NormalizeProtocol(protocol, null);
        return normalizedProtocol == ProtocolAzureOpenAi ? "api-key" : "x-api-key";
    }

    public static string NormalizeRoleName(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
            return RoleGeneration;

        var normalized = role.Trim().ToLowerInvariant().Replace("_", "-");
        return normalized switch
        {
            "shadow-eval" => RoleShadowEval,
            "shadoweval" => RoleShadowEval,
            "vision-agent-shadow" => RoleShadowEval,
            RoleShadowEval => RoleShadowEval,
            RolePlanner => RolePlanner,
            RoleReasoning => RoleReasoning,
            RoleFallback => RoleFallback,
            RoleValidation => RoleValidation,
            RoleVision => RoleVision,
            _ => RoleGeneration
        };
    }

    public static List<string> NormalizeRoleBindings(IEnumerable<string>? roleBindings, string? modelRole = null)
    {
        var source = roleBindings == null
            ? new[] { modelRole }
            : roleBindings.Concat(new[] { modelRole });

        var normalized = source
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(NormalizeRoleName)
            .Where(x => x is RoleGeneration or RolePlanner or RoleShadowEval or RoleReasoning or RoleFallback or RoleValidation or RoleVision)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (normalized.Count == 0)
            normalized.Add(RoleGeneration);

        return normalized;
    }

    private static string NormalizeModelRole(string? modelRole, IReadOnlyList<string>? roleBindings)
    {
        if (!string.IsNullOrWhiteSpace(modelRole))
            return NormalizeRoleName(modelRole);

        return roleBindings?.FirstOrDefault() ?? RoleGeneration;
    }

    private static Dictionary<string, string>? NormalizeStringMap(Dictionary<string, string>? map)
    {
        if (map == null || map.Count == 0)
            return null;

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
                continue;

            result[kv.Key.Trim()] = kv.Value?.Trim() ?? string.Empty;
        }

        return result.Count == 0 ? null : result;
    }

    private static Dictionary<string, JsonElement>? NormalizeJsonMap(Dictionary<string, JsonElement>? map)
    {
        if (map == null || map.Count == 0)
            return null;

        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
                continue;

            result[kv.Key.Trim()] = kv.Value.Clone();
        }

        return result.Count == 0 ? null : result;
    }

    /// <summary>
    /// 转换为 AiGenerationOptions（供 AiApiClient 消费）
    /// </summary>
    public AiGenerationOptions ToGenerationOptions()
    {
        var protocol = NormalizeProtocol(Protocol, Provider);
        var provider = string.IsNullOrWhiteSpace(Provider)
            ? GetLegacyProviderByProtocol(protocol)
            : Provider;

        return new AiGenerationOptions
        {
            Provider = provider,
            ApiKey = ApiKey,
            Model = Model,
            BaseUrl = BaseUrl,
            Protocol = protocol,
            WireApi = NormalizeWireApi(WireApi),
            AuthMode = AuthMode,
            AuthHeaderName = AuthHeaderName,
            ExtraHeaders = CloneStringMap(ExtraHeaders),
            ExtraQuery = CloneStringMap(ExtraQuery),
            ExtraBody = CloneJsonMap(ExtraBody),
            Capabilities = GetEffectiveCapabilities(),
            ReasoningMode = Reasoning?.Mode ?? AiReasoningModes.Auto,
            ReasoningEffort = Reasoning?.Effort ?? AiReasoningEfforts.Medium,
            TimeoutSeconds = TimeoutMs / 1000,
            MaxRetries = 2,
            MaxTokens = 4096,
            Temperature = 0.7
        };
    }

    private static Dictionary<string, string>? CloneStringMap(Dictionary<string, string>? map)
    {
        if (map == null || map.Count == 0)
            return null;

        return map.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, JsonElement>? CloneJsonMap(Dictionary<string, JsonElement>? map)
    {
        if (map == null || map.Count == 0)
            return null;

        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in map)
        {
            result[kv.Key] = kv.Value.Clone();
        }

        return result;
    }

    private static string FormatModeLabel(string mode)
    {
        return AiReasoningModes.Normalize(mode) switch
        {
            AiReasoningModes.Off => "Off",
            AiReasoningModes.On => "On",
            _ => "Auto"
        };
    }

    private static string FormatEffortLabel(string effort)
    {
        return AiReasoningEfforts.Normalize(effort) switch
        {
            AiReasoningEfforts.Low => "Low",
            AiReasoningEfforts.High => "High",
            AiReasoningEfforts.XHigh => "XHigh",
            _ => "Medium"
        };
    }
}
