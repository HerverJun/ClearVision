using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Station.Sync;

/// <summary>
/// Discovers reachable ClearVision Studio instances on the local machine and LAN via UDP broadcast,
/// and normalizes human-friendly address input (such as bare IP addresses).
/// </summary>
public sealed class StationLanDiscoveryClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly byte[] ProbeBytes =
        Encoding.UTF8.GetBytes(StationDiscoveryContractDefaults.DiscoveryProbeMagic);

    private static readonly string[] VirtualInterfaceKeywords =
    [
        "wintun", "clash", "mihomo", "metacubex", "tailscale", "wireguard", "zerotier",
        "radmin", "openvpn", "sing-box", "v2ray", "nekobox", "tap-windows", "wsl",
        "vethernet", "hyper-v", "virtualbox", "vmware", "docker", "podman", "npcap",
        "bluetooth", "teredo", "isatap", "6to4", "loopback", "pseudo", "virtual"
    ];

    public static string NormalizeStudioBaseUrlInput(string? rawInput, int defaultPort = 5000)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return string.Empty;
        }

        var trimmed = rawInput.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed))
        {
            return string.Empty;
        }

        var hasScheme = trimmed.Contains("://", StringComparison.Ordinal);
        var candidate = hasScheme ? trimmed : $"http://{trimmed}";
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return trimmed;
        }

        var host = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            ? "127.0.0.1"
            : uri.Host;
        var builder = new UriBuilder(uri)
        {
            Host = host,
            Path = string.Empty,
            Query = string.Empty,
            Fragment = string.Empty
        };

        // When user typed a bare IP/host without explicit port (e.g. "192.168.1.10"), default to Studio's port 5000.
        if (!hasScheme && uri.IsDefaultPort && !trimmed.Contains(':'))
        {
            builder.Port = defaultPort > 0 ? defaultPort : 5000;
        }

        return builder.Uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
    }

    public async Task<IReadOnlyList<StationDiscoveredStudioDto>> DiscoverAsync(
        TimeSpan? timeout = null,
        int discoveryUdpPort = StationDiscoveryContractDefaults.DiscoveryUdpPort,
        IEnumerable<IPEndPoint>? customTargets = null,
        CancellationToken cancellationToken = default)
    {
        var waitWindow = timeout.HasValue && timeout.Value > TimeSpan.Zero
            ? timeout.Value
            : TimeSpan.FromMilliseconds(1200);
        var results = new Dictionary<string, StationDiscoveredStudioDto>(StringComparer.OrdinalIgnoreCase);

        using var udpClient = new UdpClient(AddressFamily.InterNetwork);
        udpClient.EnableBroadcast = true;
        udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        var targets = customTargets != null
            ? customTargets.ToList()
            : BuildProbeTargets(discoveryUdpPort);

        foreach (var target in targets)
        {
            try
            {
                await udpClient.SendAsync(ProbeBytes, target, cancellationToken);
            }
            catch
            {
                // Ignore unreachable interface broadcast targets.
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(waitWindow);

        while (!timeoutCts.IsCancellationRequested)
        {
            try
            {
                var received = await udpClient.ReceiveAsync(timeoutCts.Token);
                var dto = JsonSerializer.Deserialize<StationDiscoveredStudioDto>(received.Buffer, JsonOptions);
                if (dto == null)
                {
                    continue;
                }

                var normalizedUrl = NormalizeStudioBaseUrlInput(dto.StudioBaseUrl, dto.Port > 0 ? dto.Port : 5000);
                if (string.IsNullOrWhiteSpace(normalizedUrl))
                {
                    var fallbackPort = dto.Port > 0 ? dto.Port : 5000;
                    normalizedUrl = $"http://{received.RemoteEndPoint.Address}:{fallbackPort}";
                }

                dto.StudioBaseUrl = normalizedUrl;
                MergeDiscoveredStudio(results, dto);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Ignore malformed packets from unrelated UDP traffic.
            }
        }

        return results.Values
            .OrderByDescending(item => item.StudioBaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase))
            .ThenBy(item => item.MachineName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.StudioBaseUrl, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static void MergeDiscoveredStudio(
        IDictionary<string, StationDiscoveredStudioDto> results,
        StationDiscoveredStudioDto incoming)
    {
        var key = !string.IsNullOrWhiteSpace(incoming.MachineName) && incoming.Port > 0
            ? $"{incoming.MachineName.Trim()}:{incoming.Port}"
            : incoming.StudioBaseUrl;

        if (!results.TryGetValue(key, out var existing))
        {
            results[key] = incoming;
            return;
        }

        var mergedCandidates = new List<string>();
        foreach (var candidate in existing.CandidateBaseUrls.Concat(incoming.CandidateBaseUrls)
                     .Append(existing.StudioBaseUrl)
                     .Append(incoming.StudioBaseUrl))
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                !mergedCandidates.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                mergedCandidates.Add(candidate);
            }
        }

        var incomingIsLoopback = incoming.StudioBaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);
        var existingIsLoopback = existing.StudioBaseUrl.Contains("127.0.0.1", StringComparison.OrdinalIgnoreCase);
        var chosen = incomingIsLoopback && !existingIsLoopback ? incoming : existing;
        chosen.CandidateBaseUrls = mergedCandidates;
        results[key] = chosen;
    }

    private static bool IsVirtualOrNonLanInterface(NetworkInterface nic)
    {
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or (NetworkInterfaceType)53)
        {
            return true;
        }

        var name = nic.Name ?? string.Empty;
        var description = nic.Description ?? string.Empty;
        foreach (var keyword in VirtualInterfaceKeywords)
        {
            if (name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var trimmed = name.Trim();
        return trimmed.Equals("tun", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("tap", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(" tun", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith("-tun", StringComparison.OrdinalIgnoreCase);
    }

    private static List<IPEndPoint> BuildProbeTargets(int discoveryUdpPort)
    {
        var targets = new List<IPEndPoint>
        {
            new(IPAddress.Loopback, discoveryUdpPort),
            new(IPAddress.Broadcast, discoveryUdpPort)
        };

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    IsVirtualOrNonLanInterface(nic))
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork ||
                        unicast.IPv4Mask == null)
                    {
                        continue;
                    }

                    var ipBytes = unicast.Address.GetAddressBytes();
                    var maskBytes = unicast.IPv4Mask.GetAddressBytes();
                    if (ipBytes.Length != 4 || maskBytes.Length != 4)
                    {
                        continue;
                    }

                    var broadcastBytes = new byte[4];
                    for (var i = 0; i < 4; i++)
                    {
                        broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    }

                    var broadcastIp = new IPAddress(broadcastBytes);
                    if (!targets.Any(t => t.Address.Equals(broadcastIp)))
                    {
                        targets.Add(new IPEndPoint(broadcastIp, discoveryUdpPort));
                    }
                }
            }
        }
        catch
        {
        }

        return targets;
    }
}
