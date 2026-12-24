namespace ClearVision.Product.Runtime.Abstractions;

public static class StationSettingsPaths
{
    public const string StudioAppDataDirectoryName = "ClearVisionStudio";
    public const string StationAppDataDirectoryName = "ClearVisionStation";
    public const string ProjectVariableStatesDirectoryName = "ProjectVariableStates";
    public const string StudioDiagnosticsDirectoryName = "station-diagnostics";
    public const string StudioCommunicationFileName = "station-communication.json";
    public const string StationSyncSettingsFileName = "station-sync-settings.json";
    public const string StationSyncSettingsAppliedMarkerFileName = "station-sync-settings.applied";
    public const string StationHardwareConfigFileName = "config.json";

    public static string GetStudioCommunicationSettingsPath(string? localAppDataRoot = null)
    {
        return Path.Combine(
            ResolveLocalAppDataRoot(localAppDataRoot),
            StudioAppDataDirectoryName,
            StudioCommunicationFileName);
    }

    public static string GetStudioStationDiagnosticsDirectory(string? localAppDataRoot = null)
    {
        return Path.Combine(
            ResolveLocalAppDataRoot(localAppDataRoot),
            StudioAppDataDirectoryName,
            StudioDiagnosticsDirectoryName);
    }

    public static string GetStationSyncSettingsPath(string? localAppDataRoot = null)
    {
        return Path.Combine(
            ResolveLocalAppDataRoot(localAppDataRoot),
            StationAppDataDirectoryName,
            StationSyncSettingsFileName);
    }

    public static string GetStationSyncSettingsAppliedMarkerPath(string? localAppDataRoot = null)
    {
        return Path.Combine(
            ResolveLocalAppDataRoot(localAppDataRoot),
            StationAppDataDirectoryName,
            StationSyncSettingsAppliedMarkerFileName);
    }

    public static string GetStationProjectVariableStatesPath(string? localAppDataRoot = null)
    {
        return Path.Combine(
            ResolveLocalAppDataRoot(localAppDataRoot),
            StationAppDataDirectoryName,
            ProjectVariableStatesDirectoryName);
    }

    public static string GetStationHardwareConfigPath(string? localAppDataRoot = null)
    {
        return Path.Combine(
            ResolveLocalAppDataRoot(localAppDataRoot),
            StationAppDataDirectoryName,
            StationHardwareConfigFileName);
    }

    private static string ResolveLocalAppDataRoot(string? localAppDataRoot)
    {
        return string.IsNullOrWhiteSpace(localAppDataRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataRoot;
    }
}
