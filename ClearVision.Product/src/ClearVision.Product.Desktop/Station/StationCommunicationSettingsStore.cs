using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Runtime.Abstractions;
using static ClearVision.Product.Desktop.Station.StationCommunicationSettingsHelpers;

namespace ClearVision.Product.Desktop.Station;

public sealed class StationCommunicationSettingsStore
{
    private const int GeneratedTokenByteLength = 16;

    private static readonly ConcurrentDictionary<string, object> OperationGates =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    static StationCommunicationSettingsStore()
    {
        JsonOptions.Converters.Add(new JsonStringEnumConverter());
    }

    private readonly IStationCommunicationPersistenceFaultInjector _faultInjector;
    private readonly object _operationGate;

    public StationCommunicationSettingsStore()
        : this(null)
    {
    }

    public StationCommunicationSettingsStore(string? localAppDataRoot)
        : this(
            StationSettingsPaths.GetStudioCommunicationSettingsPath(localAppDataRoot),
            StationSettingsPaths.GetStationSyncSettingsPath(localAppDataRoot))
    {
    }

    public StationCommunicationSettingsStore(string studioSettingsPath, string stationSyncSettingsPath)
        : this(studioSettingsPath, stationSyncSettingsPath, NoOpStationCommunicationPersistenceFaultInjector.Instance)
    {
    }

    internal StationCommunicationSettingsStore(
        string studioSettingsPath,
        string stationSyncSettingsPath,
        IStationCommunicationPersistenceFaultInjector faultInjector)
    {
        if (string.IsNullOrWhiteSpace(studioSettingsPath))
        {
            throw new ArgumentException("Studio settings path is required.", nameof(studioSettingsPath));
        }

        ArgumentNullException.ThrowIfNull(faultInjector);
        StudioSettingsPath = Path.GetFullPath(studioSettingsPath);
        StationSyncSettingsPath = string.IsNullOrWhiteSpace(stationSyncSettingsPath)
            ? string.Empty
            : Path.GetFullPath(stationSyncSettingsPath);
        _operationGate = OperationGates.GetOrAdd(StudioSettingsPath, static _ => new object());
        _faultInjector = faultInjector;
    }

    public string StudioSettingsPath { get; }

    public string StationSyncSettingsPath { get; }

    public StationCommunicationSettingsView GetSettings(StationIngressOptions runningIngress)
    {
        lock (_operationGate)
        {
            try
            {
                var doc = ReadStudioDocumentNoLock();
                return BuildView(doc, runningIngress, requiresStudioRestart: null, "Station communication settings loaded.");
            }
            catch (Exception ex)
            {
                throw ToPersistenceException("read", ex);
            }
        }
    }

    public StationCommunicationSaveResult SaveSettings(
        StationCommunicationSettingsUpdateRequest request,
        StationIngressOptions runningIngress)
    {
        lock (_operationGate)
        {
            try
            {
                return SaveSettingsNoLock(request, runningIngress);
            }
            catch (StationCommunicationPersistenceException ex)
            {
                return StationCommunicationSaveResult.PersistenceFailed(ex.PublicMessage, ex.ErrorCode, ex.Stage, ex.Retryable);
            }
            catch (Exception ex)
            {
                var persistence = ToPersistenceException("publish", ex);
                return StationCommunicationSaveResult.PersistenceFailed(persistence.PublicMessage, persistence.ErrorCode, persistence.Stage, persistence.Retryable);
            }
        }
    }

    public StationCommunicationTokenResult RevealToken(StationIngressOptions runningIngress)
    {
        lock (_operationGate)
        {
            try
            {
                var doc = ReadStudioDocumentNoLock();
                var ingress = CloneIngress(doc.StationIngress ?? runningIngress);
                var token = ingress.AuthMode == StationIngressAuthMode.TrustedLan ? string.Empty : (ingress.SharedToken ?? string.Empty).Trim();
                return new StationCommunicationTokenResult
                {
                    Success = true,
                    Operation = "reveal",
                    Token = token,
                    TokenInfo = BuildTokenInfo(token),
                    Settings = BuildView(doc, runningIngress, requiresStudioRestart: null, "Station token revealed.")
                };
            }
            catch (Exception ex)
            {
                var failure = ToPersistenceException("read", ex);
                return BuildTokenFailure("reveal", failure);
            }
        }
    }

    public StationCommunicationTokenResult RegenerateToken(StationIngressOptions runningIngress)
    {
        lock (_operationGate)
        {
            try
            {
                var doc = ReadStudioDocumentNoLock();
                var ingress = CloneIngress(doc.StationIngress ?? runningIngress);
                if (ingress.AuthMode == StationIngressAuthMode.TrustedLan)
                {
                    return new StationCommunicationTokenResult
                    {
                        Success = false,
                        Operation = "regenerate",
                        Message = "局域网免密直连模式不使用共享口令，请先切换为口令校验模式后再重新生成。",
                        PublicMessage = "局域网免密直连模式不使用共享口令，请先切换为口令校验模式后再重新生成。",
                        Errors = [new StationCommunicationValidationError("authMode", "TrustedLan mode does not use a shared token.")]
                    };
                }

                var currentToken = (ingress.SharedToken ?? string.Empty).Trim();
                var generatedToken = GenerateToken(currentToken);
                var mode = InferMode(ingress, doc.StationCommunication);
                var saveResult = SaveSettingsNoLock(
                    new StationCommunicationSettingsUpdateRequest
                    {
                        Mode = mode.ToString(),
                        AuthMode = ingress.AuthMode.ToString(),
                        Port = ingress.Port,
                        LanHost = doc.StationCommunication?.LanHost,
                        LocalStationSyncEnabled = false,
                        SharedToken = generatedToken
                    },
                    runningIngress);

                if (!saveResult.Success)
                {
                    return new StationCommunicationTokenResult
                    {
                        Success = false,
                        Operation = "regenerate",
                        Message = saveResult.Message,
                        PublicMessage = saveResult.PublicMessage,
                        Errors = saveResult.Errors,
                        ErrorCode = saveResult.ErrorCode,
                        Stage = saveResult.Stage,
                        Retryable = saveResult.Retryable
                    };
                }

                return new StationCommunicationTokenResult
                {
                    Success = true,
                    Operation = "regenerate",
                    Token = generatedToken,
                    TokenInfo = BuildTokenInfo(generatedToken),
                    Settings = saveResult.Settings,
                    Message = saveResult.Message
                };
            }
            catch (StationCommunicationPersistenceException ex)
            {
                return BuildTokenFailure("regenerate", ex);
            }
            catch (Exception ex)
            {
                return BuildTokenFailure("regenerate", ToPersistenceException("publish", ex));
            }
        }
    }

    public bool TryHotApplyToRunningIngress(StationIngressOptions runningIngress)
    {
        ArgumentNullException.ThrowIfNull(runningIngress);
        lock (_operationGate)
        {
            var doc = ReadStudioDocumentNoLock();
            var desired = CloneIngress(doc.StationIngress ?? runningIngress);
            if (!CanHotApplyBinding(desired, runningIngress))
            {
                return false;
            }

            if (!desired.Enabled || desired.ListenMode == StationIngressListenMode.Loopback)
            {
                runningIngress.Enabled = desired.Enabled;
                runningIngress.ListenMode = desired.ListenMode;
                runningIngress.SharedToken = desired.SharedToken;
                runningIngress.AllowInsecureDevelopment = desired.AllowInsecureDevelopment;
                runningIngress.AuthMode = desired.AuthMode;
            }
            else
            {
                runningIngress.SharedToken = desired.SharedToken;
                runningIngress.AllowInsecureDevelopment = desired.AllowInsecureDevelopment;
                runningIngress.AuthMode = desired.AuthMode;
                runningIngress.ListenMode = desired.ListenMode;
                runningIngress.Enabled = desired.Enabled;
            }

            return true;
        }
    }

    private StationCommunicationSaveResult SaveSettingsNoLock(
        StationCommunicationSettingsUpdateRequest request,
        StationIngressOptions runningIngress)
    {
        var currentDoc = ReadStudioDocumentNoLock();
        var currentIngress = CloneIngress(currentDoc.StationIngress ?? runningIngress);
        var currentMetadata = currentDoc.StationCommunication ?? BuildMetadata(InferMode(currentIngress, null), currentIngress.AuthMode, null);

        if (!TryValidateAndBuildDocument(request, currentIngress, currentMetadata, out var nextDoc, out var errors))
        {
            return StationCommunicationSaveResult.Failed("Station communication settings are invalid.", errors);
        }

        WriteDocumentAtomicNoLock(nextDoc);
        var requiresStudioRestart = IsStudioRestartRequired(nextDoc.StationIngress!, runningIngress);
        var view = BuildView(
            nextDoc,
            runningIngress,
            requiresStudioRestart,
            requiresStudioRestart
                ? "Station 通讯配置已保存，IP/端口变更需重启 Studio 后生效。"
                : "Station 通讯配置已保存并可实时生效。");
        return StationCommunicationSaveResult.Succeeded(view);
    }

    private void WriteDocumentAtomicNoLock(StudioStationCommunicationSettingsDocument document)
    {
        var generationId = document.GenerationId;
        try
        {
            _faultInjector.OnStage(StationCommunicationPersistenceStage.StudioCandidateWrite, generationId);
        }
        catch (Exception ex)
        {
            throw ToPersistenceException("candidate", ex);
        }

        var directory = Path.GetDirectoryName(StudioSettingsPath);
        var tempPath = $"{StudioSettingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
            File.WriteAllBytes(tempPath, bytes);
            _faultInjector.OnStage(StationCommunicationPersistenceStage.StudioPublish, generationId);
            _faultInjector.OnStage(StationCommunicationPersistenceStage.StationPublish, generationId);
            File.Move(tempPath, StudioSettingsPath, overwrite: true);
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            throw ToPersistenceException("publish", ex);
        }
    }

    private StudioStationCommunicationSettingsDocument ReadStudioDocumentNoLock()
    {
        if (!File.Exists(StudioSettingsPath))
        {
            return new StudioStationCommunicationSettingsDocument();
        }

        try
        {
            _faultInjector.OnStage(StationCommunicationPersistenceStage.AuthoritativeRead, string.Empty);
            var json = File.ReadAllText(StudioSettingsPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<StudioStationCommunicationSettingsDocument>(json, JsonOptions)
                ?? throw new InvalidDataException("Station communication configuration contains a null JSON document.");
        }
        catch (Exception ex)
        {
            throw ToPersistenceException("read", ex);
        }
    }

    private bool TryValidateAndBuildDocument(
        StationCommunicationSettingsUpdateRequest request,
        StationIngressOptions currentIngress,
        StationCommunicationMetadata currentMetadata,
        out StudioStationCommunicationSettingsDocument nextDoc,
        out IReadOnlyList<StationCommunicationValidationError> errors)
    {
        var validationErrors = new List<StationCommunicationValidationError>();
        nextDoc = default!;

        if (!TryParseMode(request.Mode, out var mode))
        {
            validationErrors.Add(new StationCommunicationValidationError("mode", "Mode must be Disabled, LocalLoopback, or LanController."));
        }

        if (!TryParseAuthMode(request.AuthMode, currentIngress.AuthMode, out var authMode))
        {
            validationErrors.Add(new StationCommunicationValidationError("authMode", "AuthMode must be SharedToken or TrustedLan."));
        }

        var requestedPort = request.Port ?? currentIngress.Port;
        if (requestedPort is < 1 or > 65535)
        {
            validationErrors.Add(new StationCommunicationValidationError("port", "Port must be between 1 and 65535."));
        }

        if (!string.IsNullOrWhiteSpace(request.SharedToken) &&
            (request.SharedToken.Trim().Length < 4 || request.SharedToken.Trim().Length > 128))
        {
            validationErrors.Add(new StationCommunicationValidationError("sharedToken", "Shared token / passcode must be between 4 and 128 characters."));
        }

        if (validationErrors.Count > 0)
        {
            errors = validationErrors;
            return false;
        }

        var port = requestedPort <= 0 ? 5000 : requestedPort;
        if (!TryNormalizeLanHost(request.LanHost, currentMetadata.LanHost, out var lanHost, out var lanHostError))
        {
            errors = [new StationCommunicationValidationError("lanHost", lanHostError)];
            return false;
        }

        var token = !string.IsNullOrWhiteSpace(request.SharedToken)
            ? request.SharedToken.Trim()
            : (currentIngress.SharedToken ?? string.Empty).Trim();

        if (mode != StationCommunicationMode.Disabled &&
            authMode == StationIngressAuthMode.SharedToken &&
            string.IsNullOrWhiteSpace(token))
        {
            token = GenerateToken();
        }

        var ingress = CloneIngress(currentIngress);
        ingress.Enabled = mode != StationCommunicationMode.Disabled;
        ingress.ListenMode = mode == StationCommunicationMode.LanController
            ? StationIngressListenMode.Lan
            : StationIngressListenMode.Loopback;
        ingress.AuthMode = authMode;
        ingress.Port = port;
        ingress.SharedToken = authMode == StationIngressAuthMode.TrustedLan ? string.Empty : token;
        ingress.AllowInsecureDevelopment = false;

        nextDoc = new StudioStationCommunicationSettingsDocument
        {
            GenerationId = Guid.NewGuid().ToString("N"),
            StationCommunication = BuildMetadata(mode, authMode, lanHost),
            StationIngress = ingress
        };
        errors = Array.Empty<StationCommunicationValidationError>();
        return true;
    }

    private StationCommunicationSettingsView BuildView(
        StudioStationCommunicationSettingsDocument doc,
        StationIngressOptions runningIngress,
        bool? requiresStudioRestart,
        string message)
    {
        var ingress = CloneIngress(doc.StationIngress ?? runningIngress);
        var metadata = doc.StationCommunication ?? BuildMetadata(InferMode(ingress, null), ingress.AuthMode, null);
        var mode = InferMode(ingress, metadata);
        var authMode = ingress.AuthMode;
        var port = ingress.Port <= 0 ? 5000 : ingress.Port;
        var lanAddresses = DiscoverLanAddresses();
        var lanHost = NormalizeLanHost(metadata.LanHost, lanAddresses.FirstOrDefault());
        var token = authMode == StationIngressAuthMode.TrustedLan ? string.Empty : (ingress.SharedToken ?? string.Empty).Trim();
        var remoteBaseUrl = mode == StationCommunicationMode.LanController
            ? $"http://{FormatHostForUrl(lanHost)}:{port}"
            : string.Empty;
        var localBaseUrl = mode == StationCommunicationMode.Disabled
            ? string.Empty
            : $"http://127.0.0.1:{port}";
        var studioRestart = requiresStudioRestart ?? IsStudioRestartRequired(ingress, runningIngress);

        return new StationCommunicationSettingsView
        {
            Success = true,
            Message = message,
            GenerationId = doc.GenerationId ?? string.Empty,
            Mode = mode.ToString(),
            AuthMode = authMode.ToString(),
            Port = port,
            LanHost = lanHost,
            LanAddresses = lanAddresses,
            LocalStationSyncEnabled = false,
            Token = BuildTokenInfo(token),
            Paths = new StationCommunicationPathView
            {
                Studio = StudioSettingsPath,
                LocalStation = string.Empty
            },
            CurrentRunning = new StationCommunicationRunningView
            {
                StudioEnabled = runningIngress.Enabled,
                StudioListenMode = runningIngress.ListenMode.ToString(),
                StudioAuthMode = runningIngress.AuthMode.ToString(),
                StudioPort = runningIngress.Port,
                StudioToken = BuildTokenInfo(runningIngress.SharedToken)
            },
            RequiresRestart = new StationCommunicationRestartView
            {
                Studio = studioRestart,
                LocalStation = false
            },
            LocalStationBaseUrl = localBaseUrl,
            RemoteStationBaseUrl = remoteBaseUrl,
            RemoteStationHubUrl = string.IsNullOrWhiteSpace(remoteBaseUrl) ? string.Empty : remoteBaseUrl.TrimEnd('/') + StationSyncContractDefaults.HubPath,
            LocalStationHubUrl = string.IsNullOrWhiteSpace(localBaseUrl) ? string.Empty : localBaseUrl.TrimEnd('/') + StationSyncContractDefaults.HubPath,
            Diagnostics = BuildDiagnostics(mode, authMode, token, studioRestart, remoteBaseUrl)
        };
    }

    private static bool CanHotApplyBinding(StationIngressOptions desired, StationIngressOptions runningIngress)
    {
        var portMatches = desired.Port == runningIngress.Port;
        var listenModeHotSwitchable = runningIngress.BoundAnyIp ||
            desired.ListenMode == runningIngress.ListenMode ||
            desired.ListenMode == StationIngressListenMode.Loopback;
        return portMatches && listenModeHotSwitchable;
    }

    private static bool IsStudioRestartRequired(StationIngressOptions desired, StationIngressOptions runningIngress) =>
        !CanHotApplyBinding(desired, runningIngress);

    private static StationCommunicationPersistenceException ToPersistenceException(string stage, Exception exception)
    {
        if (exception is StationCommunicationPersistenceException alreadyWrapped)
        {
            return alreadyWrapped;
        }

        var errorCode = exception switch
        {
            UnauthorizedAccessException => "STATION_COMMUNICATION_PERMISSION_DENIED",
            InvalidDataException or JsonException => "STATION_COMMUNICATION_CORRUPTED",
            _ => "STATION_COMMUNICATION_IO_FAILED"
        };
        return new StationCommunicationPersistenceException(errorCode, stage, exception);
    }

    private static StationCommunicationTokenResult BuildTokenFailure(string operation, StationCommunicationPersistenceException failure) => new()
    {
        Success = false,
        Operation = operation,
        Message = failure.PublicMessage,
        PublicMessage = failure.PublicMessage,
        ErrorCode = failure.ErrorCode,
        Stage = failure.Stage,
        Retryable = failure.Retryable
    };

    private static StationCommunicationMetadata BuildMetadata(
        StationCommunicationMode mode,
        StationIngressAuthMode authMode,
        string? lanHost) => new()
    {
        Mode = mode,
        AuthMode = authMode,
        LanHost = NormalizeLanHost(lanHost, null),
        LocalStationSyncEnabled = false,
        UpdatedAtUtc = DateTimeOffset.UtcNow
    };

    private static StationCommunicationMode InferMode(StationIngressOptions ingress, StationCommunicationMetadata? metadata)
    {
        if (metadata != null && metadata.Mode == StationCommunicationMode.Disabled && !ingress.Enabled)
        {
            return StationCommunicationMode.Disabled;
        }

        if (!ingress.Enabled)
        {
            return StationCommunicationMode.Disabled;
        }

        return ingress.ListenMode == StationIngressListenMode.Lan
            ? StationCommunicationMode.LanController
            : StationCommunicationMode.LocalLoopback;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
