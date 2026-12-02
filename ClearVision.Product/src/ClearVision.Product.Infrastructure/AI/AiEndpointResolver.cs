// AiEndpointResolver.cs
// AI 上游地址解析器：Chat / Responses / Models 地址的唯一规范化入口
using System.Net;
using System.Text.RegularExpressions;

namespace ClearVision.Product.Infrastructure.AI;

/// <summary>
/// 把用户填写的 BaseUrl 规范化为各类上游接口地址。
/// 规则：先剥离已知接口后缀得到根地址；路径已含版本段（/v1、/v4、/v1beta 等）时不再追加 /v1。
/// </summary>
public static class AiEndpointResolver
{
    public const string DefaultOpenAiBase = "https://api.openai.com";
    public const string DefaultAnthropicBase = "https://api.anthropic.com";
    public const string DefaultOllamaBase = "http://localhost:11434";

    private static readonly Regex VersionSegment =
        new(@"(^|/)v\d+[a-z]*(/|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] KnownSuffixes =
    [
        "/chat/completions", "/responses", "/messages", "/models", "/api/chat", "/api/tags"
    ];

    /// <summary>OpenAI SDK 使用的根地址（含版本段、不含接口后缀）。</summary>
    public static string ResolveOpenAiBaseUrl(string? baseUrl)
    {
        var root = EnsureVersion(StripSuffix(baseUrl, DefaultOpenAiBase));
        return root.Path + root.Query;
    }

    public static string ResolveOpenAiChatUrl(string? baseUrl) =>
        Join(EnsureVersion(StripSuffix(baseUrl, DefaultOpenAiBase)), "chat/completions");

    public static string ResolveOpenAiResponsesUrl(string? baseUrl) =>
        Join(EnsureVersion(StripSuffix(baseUrl, DefaultOpenAiBase)), "responses");

    public static string ResolveAnthropicMessagesUrl(string? baseUrl) =>
        Join(EnsureVersion(StripSuffix(baseUrl, DefaultAnthropicBase)), "messages");

    public static string ResolveOllamaChatUrl(string? baseUrl) =>
        Join(StripSuffix(baseUrl, DefaultOllamaBase), "api/chat");

    /// <summary>按协议返回「列出上游模型」的地址；Azure 不支持时返回 null。</summary>
    public static string? ResolveModelsUrl(string? protocol, string? baseUrl)
    {
        return AiModelConfig.NormalizeProtocol(protocol, null) switch
        {
            AiModelConfig.ProtocolAnthropic =>
                Join(EnsureVersion(StripSuffix(baseUrl, DefaultAnthropicBase)), "models"),
            AiModelConfig.ProtocolOllamaNative =>
                Join(StripSuffix(baseUrl, DefaultOllamaBase), "api/tags"),
            AiModelConfig.ProtocolAzureOpenAi => null,
            _ => Join(EnsureVersion(StripSuffix(baseUrl, DefaultOpenAiBase)), "models")
        };
    }

    public static string AppendQuery(string url, IReadOnlyDictionary<string, string>? extraQuery)
    {
        if (extraQuery == null || extraQuery.Count == 0)
            return url;

        var parts = extraQuery
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
            .Select(kv => $"{WebUtility.UrlEncode(kv.Key.Trim())}={WebUtility.UrlEncode((kv.Value ?? string.Empty).Trim())}")
            .ToList();
        if (parts.Count == 0)
            return url;

        return $"{url}{(url.Contains('?') ? "&" : "?")}{string.Join("&", parts)}";
    }

    /// <summary>返回「路径部分 + 原始 query」，其中路径已剥离已知接口后缀。</summary>
    private static (string Path, string Query) StripSuffix(string? baseUrl, string fallback)
    {
        var url = string.IsNullOrWhiteSpace(baseUrl) ? fallback : baseUrl.Trim();
        var queryIndex = url.IndexOf('?', StringComparison.Ordinal);
        var path = (queryIndex < 0 ? url : url[..queryIndex]).TrimEnd('/');
        var query = queryIndex < 0 ? string.Empty : url[queryIndex..];

        foreach (var suffix in KnownSuffixes)
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^suffix.Length].TrimEnd('/');
                break;
            }
        }

        return (path, query);
    }

    private static (string Path, string Query) EnsureVersion((string Path, string Query) root)
    {
        var path = root.Path;
        var pathOnly = Uri.TryCreate(path, UriKind.Absolute, out var uri) ? uri.AbsolutePath : path;
        return VersionSegment.IsMatch(pathOnly) ? root : (path + "/v1", root.Query);
    }

    private static string Join((string Path, string Query) root, string segment) =>
        $"{root.Path}/{segment}{root.Query}";
}
