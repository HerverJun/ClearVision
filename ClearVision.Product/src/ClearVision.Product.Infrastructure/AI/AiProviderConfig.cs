// AiProviderConfig.cs
// AI 服务商（连接）配置：协议、地址、鉴权与密钥，可被多个模型共享
using System.Text.Json;

namespace ClearVision.Product.Infrastructure.AI;

public class AiProviderConfig
{
    public string Id { get; set; } = $"provider_{Guid.NewGuid():N}";

    public string Name { get; set; } = "新建服务商";

    /// <summary>服务商显示标签，如 "OpenAI Compatible"。</summary>
    public string Provider { get; set; } = "OpenAI Compatible";

    public string? Protocol { get; set; }

    public string? BaseUrl { get; set; }

    public string? AuthMode { get; set; }

    public string? AuthHeaderName { get; set; }

    /// <summary>真实 API 密钥（不写入 JSON，由 DPAPI 密钥仓库保存）。</summary>
    public string ApiKey { get; set; } = string.Empty;

    public Dictionary<string, string>? ExtraHeaders { get; set; }

    public Dictionary<string, string>? ExtraQuery { get; set; }

    public Dictionary<string, JsonElement>? ExtraBody { get; set; }

    public DateTimeOffset? CreatedAt { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public AiProviderConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        Provider = Provider,
        Protocol = Protocol,
        BaseUrl = BaseUrl,
        AuthMode = AuthMode,
        AuthHeaderName = AuthHeaderName,
        ApiKey = ApiKey,
        ExtraHeaders = ExtraHeaders == null ? null : new Dictionary<string, string>(ExtraHeaders, StringComparer.OrdinalIgnoreCase),
        ExtraQuery = ExtraQuery == null ? null : new Dictionary<string, string>(ExtraQuery, StringComparer.OrdinalIgnoreCase),
        ExtraBody = ExtraBody?.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase),
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt
    };

    public void Normalize()
    {
        Protocol = AiModelConfig.NormalizeProtocol(Protocol, Provider);
        if (string.IsNullOrWhiteSpace(Provider))
            Provider = AiModelConfig.GetLegacyProviderByProtocol(Protocol);
        AuthMode = AiModelConfig.NormalizeAuthMode(AuthMode, Protocol);
        AuthHeaderName = AiModelConfig.NormalizeAuthHeaderName(AuthHeaderName, AuthMode, Protocol);
        BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? null : BaseUrl.Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? "新建服务商" : Name.Trim();
        CreatedAt ??= DateTimeOffset.UtcNow;
        UpdatedAt ??= CreatedAt;
    }

    /// <summary>把连接字段写入模型的运行时视图。</summary>
    public void ApplyTo(AiModelConfig model)
    {
        model.ProviderId = Id;
        model.Provider = Provider;
        model.Protocol = Protocol;
        model.BaseUrl = BaseUrl;
        model.AuthMode = AuthMode;
        model.AuthHeaderName = AuthHeaderName;
        model.ApiKey = ApiKey;
        model.ExtraHeaders = ExtraHeaders == null ? null : new Dictionary<string, string>(ExtraHeaders, StringComparer.OrdinalIgnoreCase);
        model.ExtraQuery = ExtraQuery == null ? null : new Dictionary<string, string>(ExtraQuery, StringComparer.OrdinalIgnoreCase);
        model.ExtraBody = ExtraBody?.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>从旧版模型配置抽取连接字段（迁移 / 旧接口写穿）。</summary>
    public static AiProviderConfig FromModel(AiModelConfig model)
    {
        var provider = new AiProviderConfig
        {
            Name = Uri.TryCreate(model.BaseUrl?.Trim(), UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
                ? uri.Host
                : string.IsNullOrWhiteSpace(model.Provider) ? "新建服务商" : model.Provider,
            Provider = model.Provider,
            Protocol = model.Protocol,
            BaseUrl = model.BaseUrl,
            AuthMode = model.AuthMode,
            AuthHeaderName = model.AuthHeaderName,
            ApiKey = model.ApiKey,
            ExtraHeaders = model.ExtraHeaders == null ? null : new Dictionary<string, string>(model.ExtraHeaders, StringComparer.OrdinalIgnoreCase),
            ExtraQuery = model.ExtraQuery == null ? null : new Dictionary<string, string>(model.ExtraQuery, StringComparer.OrdinalIgnoreCase),
            ExtraBody = model.ExtraBody?.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.OrdinalIgnoreCase)
        };
        provider.Normalize();
        return provider;
    }

    /// <summary>迁移分组指纹：协议 + 地址 + 鉴权 + Key + 额外字段完全一致才视为同一连接。</summary>
    public string Fingerprint()
    {
        string Map<T>(Dictionary<string, T>? map, Func<T, string> value) => map == null
            ? string.Empty
            : string.Join("&", map.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key.ToLowerInvariant()}={value(kv.Value)}"));

        return string.Join("\n", new[]
        {
            (Protocol ?? string.Empty).ToLowerInvariant(),
            (BaseUrl ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant(),
            (AuthMode ?? string.Empty).ToLowerInvariant(),
            (AuthHeaderName ?? string.Empty).ToLowerInvariant(),
            ApiKey ?? string.Empty,
            Map(ExtraHeaders, v => v),
            Map(ExtraQuery, v => v),
            Map(ExtraBody, v => v.GetRawText())
        });
    }
}
