namespace ClearVision.Product.Runtime.Abstractions;

/// <summary>
/// Logical device and communication dependency manifest persisted in field/station-profile.json.
/// Keeps legacy placeholder fields for backward compatibility and never stores secrets or physical IPs.
/// </summary>
public sealed class RuntimeStationProfileRequirements
{
    public int SchemaVersion { get; set; } = 1;

    public string PackageId { get; set; } = string.Empty;

    public string FlowHash { get; set; } = string.Empty;

    public string StationId { get; set; } = string.Empty;

    public string LineName { get; set; } = string.Empty;

    public string Notes { get; set; } = "Logical device and communication requirements for station preflight.";

    public List<RuntimeRequiredCamera> RequiredCameras { get; set; } = [];

    public List<RuntimeRequiredPlcProfile> RequiredPlcProfiles { get; set; } = [];

    public List<RuntimeRequiredTcpProfile> RequiredTcpProfiles { get; set; } = [];

    public List<RuntimeRequiredSerialProfile> RequiredSerialProfiles { get; set; } = [];
}

public sealed class RuntimeRequiredCamera
{
    public string CameraId { get; set; } = string.Empty;

    public List<string> NodeNames { get; set; } = [];
}

public sealed class RuntimeRequiredPlcProfile
{
    public string ProfileId { get; set; } = string.Empty;

    public string Protocol { get; set; } = string.Empty;

    public List<RuntimeRequiredPlcBinding> RequiredBindings { get; set; } = [];
}

public sealed class RuntimeRequiredPlcBinding
{
    public string Address { get; set; } = string.Empty;

    public string Operation { get; set; } = string.Empty;

    public bool NeedRead { get; set; }

    public bool NeedWrite { get; set; }

    public string FunctionCode { get; set; } = string.Empty;

    public int MaxReadElementCount { get; set; }

    public int MaxWriteElementCount { get; set; }

    public int MaxWriteStringByteLength { get; set; }
}

public sealed class RuntimeRequiredTcpProfile
{
    public string ProfileId { get; set; } = string.Empty;

    public List<string> RequiredOperations { get; set; } = [];
}

public sealed class RuntimeRequiredSerialProfile
{
    public string ProfileId { get; set; } = string.Empty;

    public List<string> NodeNames { get; set; } = [];

    public int? BaudRate { get; set; }
}

public sealed record RuntimeDevicePreflightIssue(
    string ResourceType,
    string ResourceId,
    string Code,
    string Message);

public sealed record RuntimeDevicePreflightResult(
    bool IsReady,
    IReadOnlyList<RuntimeDevicePreflightIssue> Issues)
{
    public static RuntimeDevicePreflightResult Ready { get; } = new(true, Array.Empty<RuntimeDevicePreflightIssue>());
}
