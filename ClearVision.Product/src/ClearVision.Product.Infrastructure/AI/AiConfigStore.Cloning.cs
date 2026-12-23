// AiConfigStore.Cloning.cs
// AI 配置默认模板与深拷贝辅助
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public partial class AiConfigStore
{
    private static List<AiModelConfig> CreateDefaultModels(AiGenerationOptions fallback)
    {
        var protocol = AiModelConfig.NormalizeProtocol(null, fallback.Provider);
        var defaultModel = new AiModelConfig
        {
            Id = "model_default",
            Name = "系统默认模型",
            DisplayName = "System default model",
            Provider = fallback.Provider,
            Protocol = protocol,
            WireApi = AiModelConfig.NormalizeWireApi(fallback.WireApi),
            AuthMode = AiModelConfig.NormalizeAuthMode(null, protocol),
            ApiKey = fallback.ApiKey,
            Model = fallback.Model,
            BaseUrl = fallback.BaseUrl,
            TimeoutMs = Math.Max(1, fallback.TimeoutSeconds) * 1000,
            RoleBindings = new List<string> { AiModelConfig.RoleGeneration },
            ModelRole = AiModelConfig.RoleGeneration,
            Priority = 100,
            Capabilities = AiModelCapabilities.Infer(fallback.Provider, fallback.Model),
            Reasoning = new AiReasoningSettings(),
            IsActive = true,
            IsEnabled = true
        };
        defaultModel.NormalizeAdvancedFields();
        return new List<AiModelConfig> { defaultModel };
    }

    private static AiModelConfig CloneModelForPersistence(AiModelConfig model)
    {
        var clone = CloneModel(model);
        clone.ApiKey = string.Empty;
        clone.BaseUrl = null;
        clone.AuthHeaderName = null;
        clone.ExtraHeaders = null;
        clone.ExtraQuery = null;
        clone.ExtraBody = null;
        // 仅持久化单模型显式覆写项 ModelExtraBody，避免将服务商继承的 ExtraBody 固化到模型中
        return clone;
    }

    private static AiModelConfig CloneModel(AiModelConfig model) => new()
    {
        Id = model.Id,
        Name = model.Name,
        DisplayName = model.DisplayName,
        Provider = model.Provider,
        ProviderId = model.ProviderId,
        ApiKey = model.ApiKey,
        Model = model.Model,
        BaseUrl = model.BaseUrl,
        TimeoutMs = model.TimeoutMs,
        Protocol = model.Protocol,
        WireApi = model.WireApi,
        AuthMode = model.AuthMode,
        AuthHeaderName = model.AuthHeaderName,
        ExtraHeaders = CloneStringDictionary(model.ExtraHeaders),
        ExtraQuery = CloneStringDictionary(model.ExtraQuery),
        ExtraBody = CloneJsonDictionary(model.ExtraBody),
        ModelExtraBody = CloneJsonDictionary(model.ModelExtraBody),
        RoleBindings = model.RoleBindings == null ? null : new List<string>(model.RoleBindings),
        ModelRole = model.ModelRole,
        Priority = model.Priority,
        Remark = model.Remark,
        CreatedAt = model.CreatedAt,
        UpdatedAt = model.UpdatedAt,
        LastTestStatus = model.LastTestStatus,
        LastTestAt = model.LastTestAt,
        LastTestLatencyMs = model.LastTestLatencyMs,
        Capabilities = model.Capabilities?.Clone(),
        Reasoning = model.Reasoning?.Clone(),
        IsActive = model.IsActive,
        IsEnabled = model.IsEnabled
    };

    private static Dictionary<string, string>? CloneStringDictionary(Dictionary<string, string>? source) =>
        source == null || source.Count == 0
            ? null
            : source.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, JsonElement>? CloneJsonDictionary(Dictionary<string, JsonElement>? source)
    {
        if (source == null || source.Count == 0)
            return null;

        var cloned = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in source)
            cloned[kv.Key] = kv.Value.Clone();
        return cloned;
    }

    private static AiGenerationOptions CloneOptions(AiGenerationOptions options) => new()
    {
        Provider = options.Provider,
        ApiKey = options.ApiKey,
        Model = options.Model,
        MaxRetries = options.MaxRetries,
        TimeoutSeconds = options.TimeoutSeconds,
        MaxTokens = options.MaxTokens,
        Temperature = options.Temperature,
        BaseUrl = options.BaseUrl,
        Protocol = options.Protocol,
        WireApi = options.WireApi,
        AuthMode = options.AuthMode,
        AuthHeaderName = options.AuthHeaderName,
        ExtraHeaders = CloneStringDictionary(options.ExtraHeaders),
        ExtraQuery = CloneStringDictionary(options.ExtraQuery),
        ExtraBody = CloneJsonDictionary(options.ExtraBody),
        Capabilities = options.Capabilities?.Clone(),
        ReasoningMode = options.ReasoningMode,
        ReasoningEffort = options.ReasoningEffort
    };
}
