using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ClearVision.Product.Desktop.Station;

/// <summary>
/// Answers lightweight UDP discovery probes from Stations on the local machine or LAN so operators
/// can pick an available Studio with one click instead of manually looking up IP addresses.
/// Never exposes shared tokens or secrets.
/// </summary>
public sealed class StationLanDiscoveryResponder : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly TimeSpan DefaultAddressCacheTtl = TimeSpan.FromSeconds(10);
    private static readonly string[] TunnelOrNonLanKeywords =
    [
        "wintun",
        "clash",
        "mihomo",
        "metacubex",
        "tailscale",
        "wireguard",
        "zerotier",
        "radmin",
        "openvpn",
        "sing-box",
        "v2ray",
        "nekobox",
        "tap-windows",
        "npcap",
        "bluetooth",
        "teredo",
        "isatap",
        "6to4",
        "loopback",
        "pseudo"
    ];

    private static readonly string[] VirtualSwitchKeywords =
    [
        "wsl",
        "vethernet",
        "hyper-v",
        "virtualbox",
        "vmware",
        "docker",
        "podman",
        "virtual"
    ];

    private readonly StationIngressOptions _options;
    private readonly ILogger<StationLanDiscoveryResponder> _logger;
    private readonly int _requestedUdpPort;
    private readonly IPAddress _bindAddress;
    private readonly Func<IReadOnlyList<IPAddress>> _localAddressProvider;
    private readonly TimeSpan _addressCacheTtl;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _addressCacheLock = new();
    private IReadOnlyList<IPAddress>? _cachedLanAddresses;
    private DateTimeOffset _cachedLanAddressesExpiresAtUtc = DateTimeOffset.MinValue;
    private volatile int _boundPort;

    public StationLanDiscoveryResponder(
        IOptions<StationIngressOptions> options,
        ILogger<StationLanDiscoveryResponder> logger)
        : this(options, logger, StationDiscoveryContractDefaults.DiscoveryUdpPort, IPAddress.Any)
    {
    }

    internal StationLanDiscoveryResponder(
        IOptions<StationIngressOptions> options,
        ILogger<StationLanDiscoveryResponder> logger,
        int udpPort,
        IPAddress? bindAddress = null,
        Func<IReadOnlyList<IPAddress>>? localAddressProvider = null,
        TimeSpan? addressCacheTtl = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _options = options.Value;
        _logger = logger;
        _requestedUdpPort = udpPort;
        _bindAddress = bindAddress ?? IPAddress.Any;
        _localAddressProvider = localAddressProvider ?? DiscoverLocalIpv4Addresses;
        _addressCacheTtl = addressCacheTtl is { } ttl && ttl > TimeSpan.Zero ? ttl : DefaultAddressCacheTtl;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public int BoundPort => _boundPort;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        UdpClient? udpClient = null;
        try
        {
            udpClient = new UdpClient(AddressFamily.InterNetwork);
            udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udpClient.Client.Bind(new IPEndPoint(_bindAddress, _requestedUdpPort));
            _boundPort = ((IPEndPoint)udpClient.Client.LocalEndPoint!).Port;
            // Warm up interface cache once at startup so the first UDP probe responds immediately.
            _ = GetCachedLocalIpv4Addresses();
            _logger.LogInformation(
                "Studio LAN discovery responder listening on UDP {BindAddress}:{UdpPort}.",
                _bindAddress,
                _boundPort);
        }
        catch (Exception ex)
        {
            udpClient?.Dispose();
            _logger.LogWarning(
                ex,
                "Studio LAN discovery responder could not bind UDP port {UdpPort}; automatic discovery is unavailable.",
                _requestedUdpPort);
            return;
        }

        using (udpClient)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var received = await udpClient.ReceiveAsync(stoppingToken);
                    var payload = Encoding.UTF8.GetString(received.Buffer).Trim();
                    if (!string.Equals(payload, StationDiscoveryContractDefaults.DiscoveryProbeMagic, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!ShouldRespondTo(received.RemoteEndPoint.Address))
                    {
                        continue;
                    }

                    var responseDto = BuildAnnouncement(received.RemoteEndPoint.Address);
                    var responseBytes = JsonSerializer.SerializeToUtf8Bytes(responseDto, JsonOptions);
                    await udpClient.SendAsync(responseBytes, received.RemoteEndPoint, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException ex) when (stoppingToken.IsCancellationRequested)
                {
                    _logger.LogDebug(ex, "Studio LAN discovery responder stopped.");
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Studio LAN discovery responder ignored a malformed probe or transient socket error.");
                }
            }
        }
    }

    private bool ShouldRespondTo(IPAddress remoteAddress)
    {
        if (!_options.Enabled)
        {
            return false;
        }

        if (IPAddress.IsLoopback(remoteAddress))
        {
            return true;
        }

        return _options.ListenMode == StationIngressListenMode.Lan;
    }

    internal StationDiscoveredStudioDto BuildAnnouncement(IPAddress remoteAddress)
    {
        var port = _options.Port > 0 ? _options.Port : 5000;
        var isLoopbackRequest = IPAddress.IsLoopback(remoteAddress);
        var lanAddresses = GetCachedLocalIpv4Addresses();
        var candidates = new List<string>();

        if (isLoopbackRequest)
        {
            candidates.Add($"http://127.0.0.1:{port}");
        }

        foreach (var lanAddress in lanAddresses)
        {
            var url = $"http://{lanAddress}:{port}";
            if (!candidates.Contains(url, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(url);
            }
        }

        if (candidates.Count == 0)
        {
            candidates.Add($"http://127.0.0.1:{port}");
        }

        var preferredUrl = isLoopbackRequest
            ? $"http://127.0.0.1:{port}"
            : SelectBestLanUrl(remoteAddress, lanAddresses, port) ?? candidates[0];

        return new StationDiscoveredStudioDto
        {
            StudioBaseUrl = preferredUrl,
            CandidateBaseUrls = candidates,
            MachineName = Environment.MachineName,
            Port = port,
            ListenMode = _options.ListenMode.ToString(),
            AuthMode = _options.AuthMode.ToString(),
            RequiresToken = _options.AuthMode != StationIngressAuthMode.TrustedLan,
            RespondedAtUtc = DateTimeOffset.UtcNow
        };
    }

    private static string? SelectBestLanUrl(IPAddress remoteAddress, IReadOnlyList<IPAddress> lanAddresses, int port)
    {
        if (lanAddresses.Count == 0)
        {
            return null;
        }

        var remoteBytes = remoteAddress.AddressFamily == AddressFamily.InterNetwork
            ? remoteAddress.GetAddressBytes()
            : null;
        if (remoteBytes is { Length: 4 })
        {
            var sameSlash24 = lanAddresses.FirstOrDefault(candidate =>
            {
                var bytes = candidate.GetAddressBytes();
                return bytes.Length == 4 &&
                       bytes[0] == remoteBytes[0] &&
                       bytes[1] == remoteBytes[1] &&
                       bytes[2] == remoteBytes[2];
            });
            if (sameSlash24 != null)
            {
                return $"http://{sameSlash24}:{port}";
            }

            var sameSlash16 = lanAddresses.FirstOrDefault(candidate =>
            {
                var bytes = candidate.GetAddressBytes();
                return bytes.Length == 4 &&
                       bytes[0] == remoteBytes[0] &&
                       bytes[1] == remoteBytes[1];
            });
            if (sameSlash16 != null)
            {
                return $"http://{sameSlash16}:{port}";
            }
        }

        return $"http://{lanAddresses[0]}:{port}";
    }

    internal IReadOnlyList<IPAddress> GetCachedLocalIpv4Addresses()
    {
        var now = _utcNow();
        lock (_addressCacheLock)
        {
            if (_cachedLanAddresses != null && now < _cachedLanAddressesExpiresAtUtc)
            {
                return _cachedLanAddresses;
            }
        }

        var refreshed = _localAddressProvider() ?? Array.Empty<IPAddress>();
        var snapshot = refreshed as IReadOnlyList<IPAddress> ?? refreshed.ToList();
        lock (_addressCacheLock)
        {
            _cachedLanAddresses = snapshot;
            _cachedLanAddressesExpiresAtUtc = _utcNow().Add(_addressCacheTtl);
            return _cachedLanAddresses;
        }
    }

    internal static bool IsTunnelOrNonLanInterface(
        NetworkInterfaceType interfaceType,
        string? name,
        string? description)
    {
        // (NetworkInterfaceType)53 = IF_TYPE_PROP_VIRTUAL on Windows (Wintun / Clash TUN / VPN adapters).
        if (interfaceType is NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or (NetworkInterfaceType)53)
        {
            return true;
        }

        if (ContainsKeyword(name, TunnelOrNonLanKeywords) || ContainsKeyword(description, TunnelOrNonLanKeywords))
        {
            return true;
        }

        return IsTunAdapterName(name);
    }

    internal static bool IsVirtualOrNonLanInterface(
        NetworkInterfaceType interfaceType,
        string? name,
        string? description)
    {
        return IsTunnelOrNonLanInterface(interfaceType, name, description) ||
               ContainsKeyword(name, VirtualSwitchKeywords) ||
               ContainsKeyword(description, VirtualSwitchKeywords);
    }

    private static bool ContainsKeyword(string? value, string[] keywords)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var keyword in keywords)
        {
            if (value.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTunAdapterName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var trimmed = name.Trim();
        if (trimmed.Equals("tun", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("tap", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("utun", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if ((trimmed.StartsWith("tun", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 3 && char.IsDigit(trimmed[3])) ||
            (trimmed.StartsWith("utun", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4 && char.IsDigit(trimmed[4])) ||
            (trimmed.StartsWith("tap", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 3 && char.IsDigit(trimmed[3])))
        {
            return true;
        }

        return trimmed.EndsWith(" tun", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith("-tun", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith("_tun", StringComparison.OrdinalIgnoreCase);
    }

    internal static List<IPAddress> OrderLocalIpv4Addresses(
        IEnumerable<(NetworkInterfaceType InterfaceType, string? Name, string? Description, IPAddress Address)> entries)
    {
        var preferred = new List<IPAddress>();
        var virtualLan = new List<IPAddress>();
        var tunnelFallback = new List<IPAddress>();

        foreach (var (interfaceType, name, description, address) in entries)
        {
            if (interfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            if (address.AddressFamily != AddressFamily.InterNetwork ||
                IPAddress.IsLoopback(address))
            {
                continue;
            }

            var bytes = address.GetAddressBytes();
            if (bytes[0] == 169 && bytes[1] == 254)
            {
                continue; // Skip APIPA link-local addresses
            }

            List<IPAddress> bucket;
            if (!IsVirtualOrNonLanInterface(interfaceType, name, description))
            {
                bucket = preferred;
            }
            else if (!IsTunnelOrNonLanInterface(interfaceType, name, description))
            {
                // Keep virtual switch/bridged LAN adapters (e.g. Hyper-V external vEthernet) after physical NICs
                // so subnet matching can still select a reachable LAN endpoint when Wi-Fi is also active.
                bucket = virtualLan;
            }
            else
            {
                bucket = tunnelFallback;
            }

            if (!bucket.Any(existing => existing.Equals(address)))
            {
                bucket.Add(address);
            }
        }

        var ordered = new List<IPAddress>(preferred.Count + virtualLan.Count);
        foreach (var address in preferred)
        {
            ordered.Add(address);
        }

        foreach (var address in virtualLan)
        {
            if (!ordered.Any(existing => existing.Equals(address)))
            {
                ordered.Add(address);
            }
        }

        return ordered.Count > 0 ? ordered : tunnelFallback;
    }

    private static List<IPAddress> DiscoverLocalIpv4Addresses()
    {
        var entries = new List<(NetworkInterfaceType, string?, string?, IPAddress)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    entries.Add((nic.NetworkInterfaceType, nic.Name, nic.Description, unicast.Address));
                }
            }
        }
        catch
        {
        }

        return OrderLocalIpv4Addresses(entries);
    }
}
