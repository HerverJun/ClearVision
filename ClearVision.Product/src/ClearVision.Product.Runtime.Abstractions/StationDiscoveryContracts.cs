namespace ClearVision.Product.Runtime.Abstractions;

/// <summary>
/// Shared constants for zero-config LAN discovery between Station and Studio.
/// </summary>
public static class StationDiscoveryContractDefaults
{
    /// <summary>
    /// UDP port used by Studio to answer LAN discovery probes from Stations.
    /// </summary>
    public const int DiscoveryUdpPort = 5099;

    /// <summary>
    /// UTF-8 probe payload sent by Stations to discover reachable Studio instances.
    /// </summary>
    public const string DiscoveryProbeMagic = "CLEARVISION_STUDIO_DISCOVER_V1";
}

/// <summary>
/// Public metadata returned by a Studio instance in response to a LAN discovery probe.
/// Never includes secrets or shared tokens.
/// </summary>
public sealed class StationDiscoveredStudioDto
{
    /// <summary>Recommended Studio HTTP base URL for this Station (e.g. http://192.168.1.10:5000).</summary>
    public string StudioBaseUrl { get; set; } = string.Empty;

    /// <summary>All candidate HTTP base URLs reachable on the Studio machine.</summary>
    public List<string> CandidateBaseUrls { get; set; } = [];

    /// <summary>Studio host machine name.</summary>
    public string MachineName { get; set; } = string.Empty;

    /// <summary>HTTP port bound by Studio.</summary>
    public int Port { get; set; } = 5000;

    /// <summary>Active ingress listen mode (Loopback or Lan).</summary>
    public string ListenMode { get; set; } = string.Empty;

    /// <summary>Active ingress auth mode (TrustedLan or SharedToken).</summary>
    public string AuthMode { get; set; } = string.Empty;

    /// <summary>Whether Station must supply a shared passcode/token to connect.</summary>
    public bool RequiresToken { get; set; } = true;

    /// <summary>UTC timestamp when Studio answered the probe.</summary>
    public DateTimeOffset RespondedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
