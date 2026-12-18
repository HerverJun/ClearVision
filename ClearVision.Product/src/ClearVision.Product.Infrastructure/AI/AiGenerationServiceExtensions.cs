// AiGenerationServiceExtensions.cs
// AI 服务注入扩展
// 提供 AI 相关服务的依赖注入扩展方法
// 作者：蘅芜君
using System.Net;
using System.Net.Sockets;
using ClearVision.Product.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Infrastructure.AI;

public static class AiGenerationServiceExtensions
{
    public static IServiceCollection AddAiFlowGeneration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // 注册 IOptions<AiGenerationOptions>（供 AiConfigStore 初始化时读取 appsettings.json 默认值）
        services.Configure<AiGenerationOptions>(
            configuration.GetSection(AiGenerationOptions.SectionName));

        // 注册运行时配置管理器（单例：启动时从 ai_models.json 加载，必要时从 ai_config.json 迁移）
        services.AddSingleton<AiConfigStore>();

        // 注册 HttpClient（对内网与回环地址绕过系统代理，避免局域网模型服务被宿主机代理劫持）
        services.AddHttpClient<AiApiClient>(client =>
        {
            // Request-level cancellation in AiApiClient owns per-model timeouts.
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        })
        .ConfigurePrimaryHttpMessageHandler(() => CreateAiHttpMessageHandler(allowAutoRedirect: true));

        services.AddHttpClient<AiUpstreamModelCatalog>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        })
        .ConfigurePrimaryHttpMessageHandler(AiUpstreamModelCatalog.CreateHttpMessageHandler);

        // 工作区模板库（/api/templates 与启动迁移仍依赖 IFlowTemplateService）
        services.AddSingleton<IFlowTemplateService, FlowTemplateService>();

        return services;
    }

    internal static SocketsHttpHandler CreateAiHttpMessageHandler(bool allowAutoRedirect = true) =>
        new()
        {
            AllowAutoRedirect = allowAutoRedirect,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            UseProxy = true,
            Proxy = new IntranetBypassWebProxy(HttpClient.DefaultProxy)
        };
}

internal sealed class IntranetBypassWebProxy : IWebProxy
{
    private readonly IWebProxy? _inner;

    public IntranetBypassWebProxy(IWebProxy? inner)
    {
        _inner = inner;
    }

    public ICredentials? Credentials
    {
        get => _inner?.Credentials;
        set
        {
            if (_inner != null)
            {
                _inner.Credentials = value;
            }
        }
    }

    public Uri? GetProxy(Uri destination) =>
        IsBypassed(destination) ? null : _inner?.GetProxy(destination);

    public bool IsBypassed(Uri host) =>
        IsIntranetOrLoopback(host) || (_inner?.IsBypassed(host) ?? true);

    internal static bool IsIntranetOrLoopback(Uri? uri)
    {
        if (uri == null || uri.IsLoopback)
        {
            return true;
        }

        var host = uri.IdnHost.Trim('[', ']');
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        // 先判定 IP 字面量，避免公网 IPv6 字面量因不含 '.' 被误判为单标签内网主机名
        if (IPAddress.TryParse(host, out var ip))
        {
            return IsPrivateOrLoopbackIp(ip);
        }

        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
               !host.Contains('.');
    }

    private static bool IsPrivateOrLoopbackIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 10 ||
                   bytes[0] == 127 ||
                   (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168) ||
                   (bytes[0] == 169 && bytes[1] == 254);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal)
            {
                return true;
            }

            var bytes = ip.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC;
        }

        return false;
    }
}
