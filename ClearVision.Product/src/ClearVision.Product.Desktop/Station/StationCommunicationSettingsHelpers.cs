using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Desktop.Station;

internal static class StationCommunicationSettingsHelpers
{
    private const int GeneratedTokenByteLength = 16;

    public static bool TryParseAuthMode(string? value, StationIngressAuthMode fallback, out StationIngressAuthMode authMode)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            authMode = fallback;
            return true;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out authMode) &&
               Enum.IsDefined(typeof(StationIngressAuthMode), authMode);
    }

    public static bool TryParseMode(string? value, out StationCommunicationMode mode)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            mode = StationCommunicationMode.Disabled;
            return false;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out mode) &&
               Enum.IsDefined(typeof(StationCommunicationMode), mode);
    }

    public static bool TryNormalizeLanHost(string? requested, string? fallback, out string lanHost, out string errorMessage)
    {
        var candidate = string.IsNullOrWhiteSpace(requested) ? fallback : requested;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            lanHost = DiscoverLanAddresses().FirstOrDefault() ?? ResolveMachineHostName();
            errorMessage = string.Empty;
            return true;
        }

        candidate = candidate.Trim();
        var unbracketed = candidate.StartsWith('[') && candidate.EndsWith(']') && candidate.Length > 2
            ? candidate[1..^1]
            : candidate;

        if (IPAddress.TryParse(unbracketed, out var address))
        {
            lanHost = address.ToString();
            errorMessage = string.Empty;
            return true;
        }

        if (Uri.CheckHostName(candidate) == UriHostNameType.Dns)
        {
            lanHost = candidate;
            errorMessage = string.Empty;
            return true;
        }

        lanHost = string.Empty;
        errorMessage = "LAN host must be a valid host name or IP address.";
        return false;
    }

    public static string NormalizeLanHost(string? value, string? fallback)
    {
        var candidate = string.IsNullOrWhiteSpace(value) ? fallback : value;
        return string.IsNullOrWhiteSpace(candidate) ? ResolveMachineHostName() : candidate.Trim();
    }

    public static string ResolveMachineHostName()
    {
        try { return Dns.GetHostName(); } catch { return "127.0.0.1"; }
    }

    public static string FormatHostForUrl(string host) =>
        host.Contains(':', StringComparison.Ordinal) && !host.StartsWith('[') ? $"[{host}]" : host;

    public static IReadOnlyList<string> DiscoverLanAddresses()
    {
        try
        {
            return Dns.GetHostEntry(Dns.GetHostName())
                .AddressList
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                .Select(address => address.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(address => address, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static IReadOnlyList<string> BuildDiagnostics(
        StationCommunicationMode mode,
        StationIngressAuthMode authMode,
        string token,
        bool requiresStudioRestart,
        string remoteBaseUrl)
    {
        var diagnostics = new List<string>();
        if (mode == StationCommunicationMode.Disabled)
        {
            diagnostics.Add("Station 通讯已关闭：本机 Studio 不接收 Station 注册。");
        }
        else
        {
            diagnostics.Add(requiresStudioRestart
                ? "需要重启本机 Studio：IP 绑定或端口变化需重启 Studio 后生效。"
                : "本机 Studio 已按当前保存的配置实时运行。");
        }

        if (mode == StationCommunicationMode.LanController)
        {
            diagnostics.Add(authMode == StationIngressAuthMode.TrustedLan
                ? (string.IsNullOrWhiteSpace(remoteBaseUrl)
                    ? "局域网免密直连已开启：远端 Station 可扫描自动发现接入。"
                    : $"局域网免密直连已开启：远端 Station 可扫描自动发现或填写 {remoteBaseUrl} 连接。")
                : (string.IsNullOrWhiteSpace(remoteBaseUrl)
                    ? "局域网总控模式需要填写远端可访问的本机局域网 IP。"
                    : $"远端 Station 应填写 StudioBaseUrl={remoteBaseUrl} 并配置相同的共享口令 / Token。"));
        }

        if (mode != StationCommunicationMode.Disabled &&
            authMode == StationIngressAuthMode.SharedToken &&
            string.IsNullOrWhiteSpace(token))
        {
            diagnostics.Add("当前已开启口令校验，必须先配置连接口令 / Token，Station 才能注册到 Studio。");
        }

        return diagnostics;
    }

    public static StationCommunicationTokenView BuildTokenInfo(string? token)
    {
        var trimmed = (token ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return new StationCommunicationTokenView { HasToken = false };
        }

        var last4 = trimmed.Length <= 4 ? trimmed : trimmed[^4..];
        return new StationCommunicationTokenView { HasToken = true, Mask = $"****{last4}", Last4 = last4 };
    }

    public static string GenerateToken(string? previousToken = null)
    {
        for (var i = 0; i < 4; i++)
        {
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(GeneratedTokenByteLength)).ToLowerInvariant();
            if (!string.Equals(token, previousToken, StringComparison.Ordinal))
            {
                return token;
            }
        }

        return Guid.NewGuid().ToString("N");
    }

    public static StationIngressOptions CloneIngress(StationIngressOptions source) => new()
    {
        Enabled = source.Enabled,
        ListenMode = source.ListenMode,
        AuthMode = source.AuthMode,
        Port = source.Port,
        SharedToken = source.SharedToken ?? string.Empty,
        AllowInsecureDevelopment = source.AllowInsecureDevelopment,
        BoundAnyIp = source.BoundAnyIp,
        AllowMessagePack = source.AllowMessagePack,
        OfflineThresholdSeconds = source.OfflineThresholdSeconds,
        ResultBufferPerStation = source.ResultBufferPerStation,
        EventBufferSize = source.EventBufferSize,
        HealthBufferPerStation = source.HealthBufferPerStation,
        LogBufferPerStation = source.LogBufferPerStation,
        CommandBufferPerStation = source.CommandBufferPerStation
    };
}
