using System.Net;

namespace ClearVision.Product.Core.Services;

/// <summary>
/// 统一判定主机地址是否为本机回环地址（127.0.0.0/8、localhost、::1）。
/// 严禁把 0.0.0.0、::、局域网 IP 或任意域名视作回环地址，供全局配置校验与 AI 沙盒虚拟联调共用。
/// </summary>
public static class LoopbackHostGuard
{
    public static bool IsLoopback(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim();
        if (string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
        {
            trimmed = trimmed[1..^1].Trim();
        }

        return IPAddress.TryParse(trimmed, out var ip) && IPAddress.IsLoopback(ip);
    }
}
