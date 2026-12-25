using ClearVision.Product.Core.Entities;

namespace ClearVision.Product.Core.Interfaces;

/// <summary>
/// Single shared profile configuration and probe service used by both Desktop and Station hosts.
/// </summary>
public interface ICommunicationProfileService
{
    Task<CommunicationProfilesSnapshot> GetProfilesAsync(CancellationToken cancellationToken = default);

    Task<CommunicationProfilesSaveResult> SaveProfilesAsync(
        long expectedRevision,
        IReadOnlyList<PlcExecutionResourceProfile> plcProfiles,
        IReadOnlyList<TcpCommunicationProfile> tcpProfiles,
        IReadOnlyList<SerialExecutionResourceProfile> serialProfiles,
        CancellationToken cancellationToken = default);

    Task<CommunicationProfileOptionsSnapshot> GetSelectableOptionsAsync(CancellationToken cancellationToken = default);

    Task<PlcProfileConnectionTestResult> TestPlcConnectionAsync(
        string profileId,
        CancellationToken cancellationToken = default);
}

public sealed record CommunicationProfilesSnapshot(
    bool IsHealthy,
    string? ErrorCode,
    string? ErrorMessage,
    long Revision,
    IReadOnlyList<PlcExecutionResourceProfile> PlcProfiles,
    IReadOnlyList<TcpCommunicationProfile> TcpProfiles,
    IReadOnlyList<SerialExecutionResourceProfile> SerialProfiles);

public sealed record CommunicationProfilesSaveResult(
    bool IsSuccess,
    bool IsNoOp,
    string? ErrorCode,
    string Message,
    long ActualRevision,
    IReadOnlyList<AppConfigValidationError> Errors,
    IReadOnlyList<PlcExecutionResourceProfile> PlcProfiles,
    IReadOnlyList<TcpCommunicationProfile> TcpProfiles,
    IReadOnlyList<SerialExecutionResourceProfile> SerialProfiles);

public sealed record PlcBindingOption(
    string Address,
    string Name,
    string Description,
    string DataType,
    bool CanRead,
    bool CanWrite,
    int MaxElementCount,
    IReadOnlyList<string> AllowedFunctionCodes);

public sealed record CommunicationProfileOption(
    string Id,
    string Name,
    string ProtocolOrMode,
    string EndpointSummary,
    bool Enabled,
    string Description = "",
    bool AllowSandboxLiveTest = false,
    IReadOnlyList<string>? AllowedOperations = null,
    IReadOnlyList<PlcBindingOption>? Bindings = null);

public sealed record CommunicationProfileOptionsSnapshot(
    IReadOnlyList<CommunicationProfileOption> PlcProfiles,
    IReadOnlyList<CommunicationProfileOption> TcpProfiles,
    IReadOnlyList<CommunicationProfileOption> SerialProfiles);

public sealed record PlcProfileConnectionTestResult(
    bool Success,
    string ProfileId,
    string Protocol,
    string Message,
    long DurationMs);
