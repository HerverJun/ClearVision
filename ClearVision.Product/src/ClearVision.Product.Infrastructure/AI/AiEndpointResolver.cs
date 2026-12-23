// AiEndpointResolver.cs
// AI 上游地址解析器：Chat / Responses / Models 地址的唯一规范化入口
using System.Net;
using System.Net.Sockets;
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

        var overrides = extraQuery
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key))
            .Select(kv => (Key: kv.Key.Trim(), Value: (kv.Value ?? string.Empty).Trim()))
            .ToList();
        if (overrides.Count == 0)
            return url;

        var hashIndex = url.IndexOf('#', StringComparison.Ordinal);
        var withoutFragment = hashIndex < 0 ? url : url[..hashIndex];
        var queryIndex = withoutFragment.IndexOf('?', StringComparison.Ordinal);
        var basePath = queryIndex < 0 ? withoutFragment : withoutFragment[..queryIndex];
        var existingQuery = queryIndex < 0 ? string.Empty : withoutFragment[(queryIndex + 1)..];

        var overrideKeys = new HashSet<string>(overrides.Select(o => o.Key), StringComparer.OrdinalIgnoreCase);
        var keptExisting = existingQuery
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part =>
            {
                var eq = part.IndexOf('=');
                var rawKey = eq >= 0 ? part[..eq] : part;
                var decodedKey = WebUtility.UrlDecode(rawKey);
                return !overrideKeys.Contains(rawKey) && !overrideKeys.Contains(decodedKey);
            });

        var added = overrides.Select(o => $"{WebUtility.UrlEncode(o.Key)}={WebUtility.UrlEncode(o.Value)}");
        var merged = string.Join("&", keptExisting.Concat(added));
        return string.IsNullOrEmpty(merged) ? basePath : $"{basePath}?{merged}";
    }

    /// <summary>返回「路径部分 + 原始 query」，其中已剥离 #fragment 与已知接口后缀。</summary>
    private static (string Path, string Query) StripSuffix(string? baseUrl, string fallback)
    {
        var url = string.IsNullOrWhiteSpace(baseUrl) ? fallback : baseUrl.Trim();
        var hashIndex = url.IndexOf('#', StringComparison.Ordinal);
        if (hashIndex >= 0)
        {
            url = url[..hashIndex];
        }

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

    public static string Join((string Path, string Query) root, string segment) =>
        $"{root.Path}/{segment}{root.Query}";

    /// <summary>
    /// 校验用户配置的 BaseUrl：仅允许 http/https 绝对 URL，并阻断云实例元数据链路本地地址（如 169.254.169.254），
    /// 同时允许半导体/工业产线私有内网地址（10.x / 172.16-31.x / 192.168.x / localhost）。
    /// </summary>
    public static bool TryValidateHttpBaseUrl(string? baseUrl, bool allowEmpty, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            if (allowEmpty)
                return true;

            error = "未配置上游连接地址 (BaseUrl)，请先填写有效的 http:// 或 https:// 地址。";
            return false;
        }

        var trimmed = baseUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            error = "BaseUrl 必须是有效的 http:// 或 https:// 绝对地址。";
            return false;
        }

        var host = uri.IdnHost.Trim('[', ']');
        if (string.Equals(host, "metadata.google.internal", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "metadata.goog", StringComparison.OrdinalIgnoreCase))
        {
            error = "禁止将 BaseUrl 指向云实例元数据地址。";
            return false;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = ip.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254)
                {
                    error = "禁止将 BaseUrl 指向链路本地/云元数据网段 (169.254.0.0/16)。";
                    return false;
                }
            }
            else if (ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv6LinkLocal)
            {
                error = "禁止将 BaseUrl 指向 IPv6 链路本地地址 (fe80::/10)。";
                return false;
            }
        }

        return true;
    }
}
