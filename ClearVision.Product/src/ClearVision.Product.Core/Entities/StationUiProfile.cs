using System.Text.Json.Serialization;

namespace ClearVision.Product.Core.Entities;

public enum StationUiPreset
{
    Auto = 0,
    Operator = 1,
    Engineer = 2
}

public enum StationCardVisibility
{
    Auto = 0,
    Show = 1,
    Hide = 2
}

public sealed class StationUiCardOverrides
{
    public StationCardVisibility CameraStatus { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility PlcStatus { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility YieldMetrics { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility PrimaryOutputs { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility RuntimeParameters { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility GlobalVariables { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility RecentResults { get; set; } = StationCardVisibility.Auto;

    public StationCardVisibility RuntimeLog { get; set; } = StationCardVisibility.Auto;

    public bool HasAnyOverride() =>
        CameraStatus != StationCardVisibility.Auto ||
        PlcStatus != StationCardVisibility.Auto ||
        YieldMetrics != StationCardVisibility.Auto ||
        PrimaryOutputs != StationCardVisibility.Auto ||
        RuntimeParameters != StationCardVisibility.Auto ||
        GlobalVariables != StationCardVisibility.Auto ||
        RecentResults != StationCardVisibility.Auto ||
        RuntimeLog != StationCardVisibility.Auto;
}

public sealed class StationUiToolbarPolicy
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowLocalPackagePicker { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowOfflineImageTest { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AllowHardwareSettings { get; set; }

    public bool HasAnyOverride() =>
        AllowLocalPackagePicker.HasValue ||
        AllowOfflineImageTest.HasValue ||
        AllowHardwareSettings.HasValue;
}

public sealed class StationUiProfile
{
    public string SchemaVersion { get; set; } = "1.0";

    public StationUiPreset Preset { get; set; } = StationUiPreset.Auto;

    public StationUiCardOverrides Cards { get; set; } = new();

    public StationUiToolbarPolicy Toolbar { get; set; } = new();

    public List<string> HighlightedOutputs { get; set; } = [];

    public bool HasCustomConfiguration() =>
        Preset != StationUiPreset.Auto ||
        (Cards?.HasAnyOverride() ?? false) ||
        (Toolbar?.HasAnyOverride() ?? false) ||
        (HighlightedOutputs?.Any(item => !string.IsNullOrWhiteSpace(item)) ?? false);

    public StationUiProfile Normalize()
    {
        var normalizedOutputs = (HighlightedOutputs ?? [])
            .Select(item => item?.Trim() ?? string.Empty)
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();

        return new StationUiProfile
        {
            SchemaVersion = string.IsNullOrWhiteSpace(SchemaVersion) ? "1.0" : SchemaVersion.Trim(),
            Preset = Enum.IsDefined(Preset) ? Preset : StationUiPreset.Auto,
            Cards = Cards ?? new StationUiCardOverrides(),
            Toolbar = Toolbar ?? new StationUiToolbarPolicy(),
            HighlightedOutputs = normalizedOutputs
        };
    }
}
