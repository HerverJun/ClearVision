using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Runtime.Abstractions;

namespace ClearVision.Product.Desktop.Station;

public enum StationCommunicationMode
{
    Disabled = 0,
    LocalLoopback = 1,
    LanController = 2
}

internal enum StationCommunicationPersistenceStage
{
    OperationEntered,
    AuthoritativeRead,
    AuthoritativeSnapshotRead,
    CandidateStarted,
    StudioCandidateWrite,
    StationCandidateWrite,
    CandidateRead,
    PreviousGenerationPrepared,
    CommitIntentWrite,
    CommitIntended,
    StudioPublish,
    StudioPublished,
    StationPublish,
    StationPublished,
    CommitCompleteWrite,
    CommitCompleted,
    RecoveryStarted,
    RecoveryPublish,
    RecoveryRollback,
    RecoveryCommit,
    RecoveryCompleted
}

internal interface IStationCommunicationPersistenceFaultInjector
{
    void OnStage(StationCommunicationPersistenceStage stage, string generationId);
}

internal sealed class NoOpStationCommunicationPersistenceFaultInjector :
    IStationCommunicationPersistenceFaultInjector
{
    public static NoOpStationCommunicationPersistenceFaultInjector Instance { get; } = new();

    private NoOpStationCommunicationPersistenceFaultInjector()
    {
    }

    public void OnStage(StationCommunicationPersistenceStage stage, string generationId)
    {
    }
}

public sealed class StudioStationCommunicationSettingsDocument
{
    public string GenerationId { get; set; } = string.Empty;

    public StationCommunicationMetadata? StationCommunication { get; set; }

    public StationIngressOptions? StationIngress { get; set; }
}

public sealed class StationCommunicationMetadata
{
    public StationCommunicationMode Mode { get; set; } = StationCommunicationMode.Disabled;

    public StationIngressAuthMode AuthMode { get; set; } = StationIngressAuthMode.SharedToken;

    public string LanHost { get; set; } = string.Empty;

    public bool LocalStationSyncEnabled { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class StationSyncSettingsDocument
{
    public string GenerationId { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StationOverride { get; set; }

    public LocalStationSyncOptions? StationSync { get; set; }
}

public sealed class LocalStationSyncOptions
{
    public bool Enabled { get; set; }

    public string StudioBaseUrl { get; set; } = string.Empty;

    public string StudioHubUrl { get; set; } = string.Empty;

    public string SharedToken { get; set; } = string.Empty;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class StationCommunicationSettingsUpdateRequest
{
    public string? Mode { get; set; }

    public string? AuthMode { get; set; }

    public int? Port { get; set; }

    public string? LanHost { get; set; }

    public bool? LocalStationSyncEnabled { get; set; }

    public string? SharedToken { get; set; }
}

public sealed class StationCommunicationTokenRequest
{
    public string? Operation { get; set; }

    public string? Action { get; set; }
}

public sealed class StationCommunicationSettingsView
{
    public bool Success { get; set; }

    public string Message { get; set; } = string.Empty;

    public string GenerationId { get; set; } = string.Empty;

    public string Mode { get; set; } = StationCommunicationMode.Disabled.ToString();

    public string AuthMode { get; set; } = StationIngressAuthMode.SharedToken.ToString();

    public int Port { get; set; }

    public string LanHost { get; set; } = string.Empty;

    public IReadOnlyList<string> LanAddresses { get; set; } = Array.Empty<string>();

    public bool LocalStationSyncEnabled { get; set; }

    public StationCommunicationTokenView Token { get; set; } = new();

    public StationCommunicationPathView Paths { get; set; } = new();

    public StationCommunicationRunningView CurrentRunning { get; set; } = new();

    public StationCommunicationRestartView RequiresRestart { get; set; } = new();

    public string LocalStationBaseUrl { get; set; } = string.Empty;

    public string RemoteStationBaseUrl { get; set; } = string.Empty;

    public string LocalStationHubUrl { get; set; } = string.Empty;

    public string RemoteStationHubUrl { get; set; } = string.Empty;

    public IReadOnlyList<string> Diagnostics { get; set; } = Array.Empty<string>();
}

public sealed class StationCommunicationTokenView
{
    public bool HasToken { get; set; }

    public string Mask { get; set; } = string.Empty;

    public string Last4 { get; set; } = string.Empty;
}

public sealed class StationCommunicationPathView
{
    public string Studio { get; set; } = string.Empty;

    public string LocalStation { get; set; } = string.Empty;
}

public sealed class StationCommunicationRunningView
{
    public bool StudioEnabled { get; set; }

    public string StudioListenMode { get; set; } = string.Empty;

    public string StudioAuthMode { get; set; } = StationIngressAuthMode.SharedToken.ToString();

    public int StudioPort { get; set; }

    public StationCommunicationTokenView StudioToken { get; set; } = new();
}

public sealed class StationCommunicationRestartView
{
    public bool Studio { get; set; }

    public bool LocalStation { get; set; }
}

public sealed class StationCommunicationValidationError
{
    public StationCommunicationValidationError(string field, string message)
    {
        Field = field;
        Message = message;
    }

    public string Field { get; }

    public string Message { get; }
}

public sealed class StationCommunicationPersistenceException : Exception
{
    internal StationCommunicationPersistenceException(
        string errorCode,
        string stage,
        Exception innerException)
        : base("Station communication settings could not be persisted.", innerException)
    {
        ErrorCode = errorCode;
        Stage = stage;
    }

    public string ErrorCode { get; }

    public string Stage { get; }

    public bool Retryable => true;

    public string PublicMessage =>
        "Station 通讯配置落盘失败，请检查文件权限或磁盘状态后重试。";
}

public sealed class StationCommunicationSaveResult
{
    public bool Success { get; private init; }

    public string Message { get; private init; } = string.Empty;

    public string PublicMessage { get; private init; } = string.Empty;

    public StationCommunicationSettingsView? Settings { get; private init; }

    public IReadOnlyList<StationCommunicationValidationError> Errors { get; private init; } =
        Array.Empty<StationCommunicationValidationError>();

    public string ErrorCode { get; private init; } = string.Empty;

    public string Stage { get; private init; } = string.Empty;

    public bool Retryable { get; private init; }

    public static StationCommunicationSaveResult Succeeded(StationCommunicationSettingsView settings) => new()
    {
        Success = true,
        Message = settings.Message,
        Settings = settings
    };

    public static StationCommunicationSaveResult Failed(
        string message,
        IReadOnlyList<StationCommunicationValidationError> errors) => new()
    {
        Success = false,
        Message = message,
        Errors = errors
    };

    public static StationCommunicationSaveResult PersistenceFailed(
        string message,
        string errorCode,
        string stage,
        bool retryable) => new()
    {
        Success = false,
        Message = message,
        PublicMessage = message,
        ErrorCode = errorCode,
        Stage = stage,
        Retryable = retryable
    };
}

public sealed class StationCommunicationTokenResult
{
    public bool Success { get; set; }

    public string Operation { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public StationCommunicationTokenView TokenInfo { get; set; } = new();

    public StationCommunicationSettingsView? Settings { get; set; }

    public string Message { get; set; } = string.Empty;

    public string PublicMessage { get; set; } = string.Empty;

    public IReadOnlyList<StationCommunicationValidationError> Errors { get; set; } =
        Array.Empty<StationCommunicationValidationError>();

    public string ErrorCode { get; set; } = string.Empty;

    public string Stage { get; set; } = string.Empty;

    public bool Retryable { get; set; }
}
