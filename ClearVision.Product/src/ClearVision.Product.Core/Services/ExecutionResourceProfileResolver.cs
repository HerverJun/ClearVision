using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Core.Services;

/// <summary>
/// Resolves opaque execution profile ids into server-owned resource targets.
/// Operator parameters select a profile (and allow-listed sub-resource) only;
/// raw endpoints and credentials live exclusively in server profiles.
/// </summary>
public interface IExecutionResourceProfileResolver
{
    ExecutionResourceProfileResolution<ResolvedDatabaseExecutionResource> ResolveDatabase(
        string profileId,
        string requestedTableName);

    ExecutionResourceProfileResolution<ResolvedSerialExecutionResource> ResolveSerial(string profileId);

    ExecutionResourceProfileResolution<ResolvedTcpExecutionResource> ResolveTcp(string profileId);

    ExecutionResourceProfileResolution<ResolvedTcpExecutionResource> ResolveTcp(
        string profileId,
        string? requestedOperation) =>
        ResolveTcp(profileId);

    ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> ResolvePlc(
        string profileId,
        PlcExecutionResourceRequest request);

    /// <summary>
    /// Resolves a PLC profile's connection endpoint metadata (for status monitoring / diagnostics)
    /// without requiring an address binding check.
    /// </summary>
    ExecutionResourceProfileResolution<ResolvedPlcEndpoint> ResolvePlcEndpoint(string profileId);
}

public static class ExecutionPlcProtocols
{
    public const string SiemensS7 = "S7";
    public const string MitsubishiMc = "MC";
    public const string OmronFins = "FINS";
    public const string ModbusTcp = "MODBUS_TCP";
}

public sealed record ExecutionResourceProfileResolution<TResource>(
    bool Resolved,
    TResource? Resource,
    string Code,
    string Message)
    where TResource : class
{
    public static ExecutionResourceProfileResolution<TResource> Allow(TResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        return new(true, resource, "RESOURCE_PROFILE_RESOLVED", string.Empty);
    }

    public static ExecutionResourceProfileResolution<TResource> Reject(string code, string message) =>
        new(false, null, code, message);
}

public sealed record ResolvedDatabaseExecutionResource(
    string ProfileId,
    string DbType,
    string ConnectionString,
    string TableName);

public sealed record ResolvedSerialExecutionResource(
    string ProfileId,
    string Name,
    string PortName,
    int BaudRate,
    int DataBits,
    string StopBits,
    string Parity);

public sealed record ResolvedTcpExecutionResource(
    string ProfileId,
    TcpCommunicationProfile Profile);

public sealed record PlcExecutionResourceRequest(
    string Protocol,
    string Address,
    string Operation,
    int ElementCount = 1);

public sealed record ResolvedPlcEndpoint(
    string ProfileId,
    string Name,
    string Protocol,
    string Host,
    int Port,
    string CpuType,
    int Rack,
    int Slot,
    int UnitId,
    string ByteOrder,
    string HeartbeatAddress,
    int HeartbeatIntervalMs);

public sealed record ResolvedPlcExecutionResource(
    string ProfileId,
    string Protocol,
    string Host,
    int Port,
    string CpuType,
    int Rack,
    int Slot,
    int UnitId,
    string Address,
    string Operation,
    string DataType,
    int MaxElementCount,
    string ByteOrder = "Default",
    string HeartbeatAddress = "",
    int HeartbeatIntervalMs = 0,
    bool AllowSandboxLiveTest = false,
    string BindingName = "",
    string BindingDescription = "");

/// <summary>
/// Safe fallback for manually constructed operators without server configuration.
/// </summary>
public sealed class DenyAllExecutionResourceProfileResolver : IExecutionResourceProfileResolver
{
    public static DenyAllExecutionResourceProfileResolver Instance { get; } = new();

    private DenyAllExecutionResourceProfileResolver()
    {
    }

    public ExecutionResourceProfileResolution<ResolvedDatabaseExecutionResource> ResolveDatabase(
        string profileId,
        string requestedTableName) =>
        ExecutionResourceProfileResolution<ResolvedDatabaseExecutionResource>.Reject(
            "RESOURCE_CONFIGURATION_UNAVAILABLE",
            "Authoritative database resource configuration is unavailable.");

    public ExecutionResourceProfileResolution<ResolvedSerialExecutionResource> ResolveSerial(string profileId) =>
        ExecutionResourceProfileResolution<ResolvedSerialExecutionResource>.Reject(
            "RESOURCE_CONFIGURATION_UNAVAILABLE",
            "Authoritative serial resource configuration is unavailable.");

    public ExecutionResourceProfileResolution<ResolvedTcpExecutionResource> ResolveTcp(string profileId) =>
        ExecutionResourceProfileResolution<ResolvedTcpExecutionResource>.Reject(
            "RESOURCE_CONFIGURATION_UNAVAILABLE",
            "Authoritative TCP resource configuration is unavailable.");

    public ExecutionResourceProfileResolution<ResolvedTcpExecutionResource> ResolveTcp(
        string profileId,
        string? requestedOperation) =>
        ResolveTcp(profileId);

    public ExecutionResourceProfileResolution<ResolvedPlcExecutionResource> ResolvePlc(
        string profileId,
        PlcExecutionResourceRequest request) =>
        ExecutionResourceProfileResolution<ResolvedPlcExecutionResource>.Reject(
            "RESOURCE_CONFIGURATION_UNAVAILABLE",
            "Authoritative PLC resource configuration is unavailable.");

    public ExecutionResourceProfileResolution<ResolvedPlcEndpoint> ResolvePlcEndpoint(string profileId) =>
        ExecutionResourceProfileResolution<ResolvedPlcEndpoint>.Reject(
            "RESOURCE_CONFIGURATION_UNAVAILABLE",
            "Authoritative PLC resource configuration is unavailable.");
}
