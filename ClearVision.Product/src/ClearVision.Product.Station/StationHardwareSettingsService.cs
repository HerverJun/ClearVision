using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Infrastructure.Services;
using ClearVision.Product.Runtime;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Station;

public sealed class StationHardwareSettingsService
{
    private static readonly Regex SerialPortNameRegex = new(@"^COM\d+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly JsonSerializerOptions CloneJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IConfigurationService _configurationService;
    private readonly ICameraManager _cameraManager;
    private readonly ICommunicationProfileService _communicationProfileService;
    private readonly RuntimeHost? _runtimeHost;
    private readonly ILogger<StationHardwareSettingsService> _logger;
    private readonly SemaphoreSlim _cameraOperationGate = new(1, 1);

    public StationHardwareSettingsService(
        IConfigurationService configurationService,
        ICameraManager cameraManager,
        ICommunicationProfileService communicationProfileService,
        ILogger<StationHardwareSettingsService> logger,
        RuntimeHost? runtimeHost = null)
    {
        _configurationService = configurationService ?? throw new ArgumentNullException(nameof(configurationService));
        _cameraManager = cameraManager ?? throw new ArgumentNullException(nameof(cameraManager));
        _communicationProfileService = communicationProfileService ?? throw new ArgumentNullException(nameof(communicationProfileService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _runtimeHost = runtimeHost;
    }

    public bool HasLoadedPackage => _runtimeHost?.LoadedPackage != null;

    public RuntimeStationProfileRequirements? GetLoadedPackageRequirements()
    {
        var package = _runtimeHost?.LoadedPackage;
        return package == null
            ? null
            : RuntimeDevicePreflightEvaluator.GetOrExtractRequirements(package, _runtimeHost?.ActiveSiteProfile);
    }

    public AppConfig GetCurrentConfig() => _configurationService.GetCurrent();

    public RuntimeDevicePreflightResult EvaluateDevicePreflight(
        RuntimePackage package,
        RuntimeSiteProfile? activeSiteProfile = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        return RuntimeDevicePreflightEvaluator.Evaluate(package, _configurationService.GetCurrent(), activeSiteProfile);
    }

    public static string ResolveHardwareConfigPath(string? localAppDataRoot = null, string? legacyBaseDirectory = null)
    {
        var targetPath = ClearVision.Product.Runtime.Abstractions.StationSettingsPaths.GetStationHardwareConfigPath(localAppDataRoot);
        var targetDirectory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(targetDirectory))
        {
            Directory.CreateDirectory(targetDirectory);
        }

        if (!File.Exists(targetPath))
        {
            var baseDir = string.IsNullOrWhiteSpace(legacyBaseDirectory)
                ? AppContext.BaseDirectory
                : legacyBaseDirectory;
            var legacyPath = Path.Combine(
                baseDir,
                ClearVision.Product.Runtime.Abstractions.StationSettingsPaths.StationHardwareConfigFileName);
            if (File.Exists(legacyPath))
            {
                try
                {
                    File.Copy(legacyPath, targetPath, overwrite: false);
                }
                catch
                {
                }
            }
        }

        return targetPath;
    }

    public async Task<StationHardwareSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        var config = await _configurationService.LoadAsync();
        config.Normalize();
        var profiles = await _communicationProfileService.GetProfilesAsync(cancellationToken);
        if (!profiles.IsHealthy)
        {
            throw new InvalidOperationException(
                $"{profiles.ErrorCode ?? "APP_CONFIG_UNAVAILABLE"}: {profiles.ErrorMessage ?? "无法读取通讯 Profile 配置。"}");
        }

        return new StationHardwareSettingsSnapshot(
            CloneCameraBindings(config.Cameras),
            config.ActiveCameraId,
            profiles.PlcProfiles.ToList(),
            profiles.TcpProfiles.ToList(),
            profiles.SerialProfiles.ToList(),
            profiles.Revision);
    }

    public async Task ApplyCurrentAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await LoadAsync(cancellationToken);
        _cameraManager.LoadBindings(snapshot.Cameras, snapshot.ActiveCameraId);
        _logger.LogInformation(
            "Station hardware settings applied. Cameras={CameraCount}, ActiveCameraId={ActiveCameraId}, PlcProfiles={PlcCount}, TcpProfiles={TcpCount}, SerialProfiles={SerialCount}",
            snapshot.Cameras.Count,
            snapshot.ActiveCameraId,
            snapshot.PlcProfiles.Count,
            snapshot.TcpProfiles.Count,
            snapshot.SerialProfiles.Count);
    }

    public async Task<StationHardwareSettingsSnapshot> SaveCameraBindingsAsync(
        IEnumerable<CameraBindingConfig> cameraBindings,
        string? activeCameraId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var normalizedBindings = NormalizeCameraBindings(cameraBindings).ToList();
        ValidateCameraBindings(normalizedBindings);
        foreach (var binding in normalizedBindings)
        {
            binding.Normalize();
        }

        var normalizedActiveCameraId = NormalizeActiveCameraId(normalizedBindings, activeCameraId);

        await _cameraOperationGate.WaitAsync(cancellationToken);
        AppConfigMutationResult mutation;
        try
        {
            mutation = await _configurationService.MutateAndApplyAsync(
                expectedRevision,
                candidate =>
                {
                    candidate.Cameras = CloneCameraBindings(normalizedBindings);
                    candidate.ActiveCameraId = normalizedActiveCameraId;
                },
                candidate => ValidateCameraBindingsToErrors(candidate.Cameras),
                async (candidate, _) =>
                    await _cameraManager.ApplyBindingsAsync(CloneCameraBindings(candidate.Cameras), candidate.ActiveCameraId),
                async (previous, _) =>
                    await _cameraManager.ApplyBindingsAsync(CloneCameraBindings(previous.Cameras), previous.ActiveCameraId),
                cancellationToken);
        }
        finally
        {
            _cameraOperationGate.Release();
        }

        EnsureMutationSucceeded(mutation);
        var config = mutation.Config!;
        var profiles = await _communicationProfileService.GetProfilesAsync(cancellationToken);
        return new StationHardwareSettingsSnapshot(
            CloneCameraBindings(config.Cameras),
            config.ActiveCameraId,
            profiles.IsHealthy ? profiles.PlcProfiles.ToList() : config.ExecutionResources.PlcProfiles.ToList(),
            profiles.IsHealthy ? profiles.TcpProfiles.ToList() : config.ExecutionResources.TcpProfiles.ToList(),
            profiles.IsHealthy ? profiles.SerialProfiles.ToList() : config.ExecutionResources.SerialProfiles.ToList(),
            config.Revision);
    }

    public async Task<StationHardwareSettingsSnapshot> SaveCommunicationProfilesAsync(
        IReadOnlyList<PlcExecutionResourceProfile> plcProfiles,
        IReadOnlyList<TcpCommunicationProfile> tcpProfiles,
        IReadOnlyList<SerialExecutionResourceProfile> serialProfiles,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plcProfiles);
        ArgumentNullException.ThrowIfNull(tcpProfiles);
        ArgumentNullException.ThrowIfNull(serialProfiles);

        var result = await _communicationProfileService.SaveProfilesAsync(
            expectedRevision,
            plcProfiles,
            tcpProfiles,
            serialProfiles,
            cancellationToken);
        if (!result.IsSuccess)
        {
            var detail = result.Errors.Count > 0
                ? string.Join("；", result.Errors.Take(4).Select(error => error.Message))
                : result.Message;
            throw new InvalidOperationException($"{result.ErrorCode ?? "APP_CONFIG_SAVE_FAILED"}: {detail}");
        }

        var config = await _configurationService.LoadAsync();
        config.Normalize();
        return new StationHardwareSettingsSnapshot(
            CloneCameraBindings(config.Cameras),
            config.ActiveCameraId,
            result.PlcProfiles.ToList(),
            result.TcpProfiles.ToList(),
            result.SerialProfiles.ToList(),
            result.ActualRevision);
    }

    public Task<IEnumerable<CameraInfo>> DiscoverCamerasAsync()
    {
        return _cameraManager.EnumerateCamerasAsync();
    }

    public async Task<StationHardwareTestResult> TestCameraAsync(
        CameraBindingConfig binding,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(binding);
        binding.Normalize();

        try
        {
            var authoritativeBinding = _cameraManager.RequireEnabledBinding(binding.Id);
            if (!string.Equals(
                    authoritativeBinding.SerialNumber,
                    binding.SerialNumber,
                    StringComparison.OrdinalIgnoreCase))
            {
                return StationHardwareTestResult.Fail("相机绑定与当前服务端配置不一致。");
            }

            await using var cameraLease = await _cameraManager.AcquireByBindingLeaseAsync(
                authoritativeBinding.Id,
                cancellationToken);
            var camera = cameraLease.Camera;
            await camera.SetExposureTimeAsync(authoritativeBinding.ExposureTimeUs);
            await camera.SetGainAsync(authoritativeBinding.GainDb);

            return camera.IsConnected
                ? StationHardwareTestResult.Ok($"相机已连接：{camera.Name}")
                : StationHardwareTestResult.Fail("相机对象已创建，但当前未连接。");
        }
        catch (Exception ex)
        {
            return StationHardwareTestResult.Fail($"相机连接失败：{ex.Message}");
        }
    }

    public async Task<StationHardwareTestResult> TestPlcConnectionAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        if (_communicationProfileService is CommunicationProfileService concreteService)
        {
            var detailed = await concreteService.TestPlcDetailedAsync(profileId, draftProfile: null, cancellationToken);
            return new StationHardwareTestResult(
                detailed.Success,
                detailed.Message,
                detailed.VerifiedProtocol,
                detailed.Warning);
        }

        var result = await _communicationProfileService.TestPlcConnectionAsync(profileId, cancellationToken);
        return result.Success
            ? StationHardwareTestResult.Ok(result.Message)
            : StationHardwareTestResult.Fail(result.Message);
    }

    public async Task<StationHardwareTestResult> TestPlcConnectionAsync(
        PlcExecutionResourceProfile draftProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftProfile);
        draftProfile.Normalize();

        if (_communicationProfileService is CommunicationProfileService concreteService)
        {
            var detailed = await concreteService.TestPlcDraftAsync(draftProfile, cancellationToken);
            return new StationHardwareTestResult(
                detailed.Success,
                detailed.Message,
                detailed.VerifiedProtocol,
                detailed.Warning);
        }

        if (string.IsNullOrWhiteSpace(draftProfile.Id))
        {
            return StationHardwareTestResult.Fail("当前通讯服务不支持无状态 PLC 草稿测试，请先保存配置后再测试。");
        }

        return await TestPlcConnectionAsync(draftProfile.Id, cancellationToken);
    }

    public async Task<StationHardwareTestResult> TestTcpConnectionAsync(
        TcpCommunicationProfile draftProfile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftProfile);
        draftProfile.Normalize();

        if (string.Equals(draftProfile.Mode, TcpCommunicationProfile.ModeServer, StringComparison.OrdinalIgnoreCase))
        {
            if (draftProfile.LocalPort <= 0 || draftProfile.LocalPort > 65535)
            {
                return StationHardwareTestResult.Fail("TCP Server 模式本地监听端口必须在 1-65535 之间。");
            }

            return StationHardwareTestResult.Ok(
                $"TCP 服务端监听配置合法：{draftProfile.LocalHost}:{draftProfile.LocalPort}（保存后由运行态监听）。");
        }

        if (string.IsNullOrWhiteSpace(draftProfile.RemoteHost) || draftProfile.RemotePort <= 0 || draftProfile.RemotePort > 65535)
        {
            return StationHardwareTestResult.Fail("请先填写有效的远端目标 IP 与端口 (1-65535)。");
        }

        return await ProbeTcpEndpointAsync(
            draftProfile.RemoteHost,
            draftProfile.RemotePort,
            "TCP",
            cancellationToken);
    }

    private static async Task<StationHardwareTestResult> ProbeTcpEndpointAsync(
        string host,
        int port,
        string label,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
        var sw = Stopwatch.StartNew();

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host.Trim(), port, timeoutCts.Token);
            sw.Stop();
            return StationHardwareTestResult.Ok($"{label} 连通成功：{host}:{port}（{sw.ElapsedMilliseconds} ms）");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StationHardwareTestResult.Fail($"{label} 连接超时（3s）：{host}:{port}");
        }
        catch (Exception ex)
        {
            return StationHardwareTestResult.Fail($"{label} 连接失败（{host}:{port}）：{ex.Message}");
        }
    }

    private static IEnumerable<CameraBindingConfig> NormalizeCameraBindings(IEnumerable<CameraBindingConfig>? cameraBindings)
    {
        foreach (var binding in cameraBindings ?? Enumerable.Empty<CameraBindingConfig>())
        {
            if (binding == null)
            {
                continue;
            }

            var clone = CloneCameraBinding(binding);
            clone.Id = clone.Id?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(clone.Id))
            {
                continue;
            }

            yield return clone;
        }
    }

    private static string NormalizeActiveCameraId(IReadOnlyCollection<CameraBindingConfig> bindings, string? activeCameraId)
    {
        var candidate = (activeCameraId ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(candidate) &&
            bindings.Any(binding => binding.Id.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
        {
            return candidate;
        }

        return bindings.FirstOrDefault(binding => binding.IsEnabled)?.Id
            ?? bindings.FirstOrDefault()?.Id
            ?? string.Empty;
    }

    private static void ValidateCameraBindings(IReadOnlyCollection<CameraBindingConfig> bindings)
    {
        var errors = ValidateCameraBindingsToErrors(bindings);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(errors[0].Message);
        }
    }

    private static IReadOnlyList<AppConfigValidationError> ValidateCameraBindingsToErrors(
        IReadOnlyCollection<CameraBindingConfig>? bindings)
    {
        var errors = new List<AppConfigValidationError>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var binding in bindings ?? Array.Empty<CameraBindingConfig>())
        {
            var path = $"cameras[{index}]";
            index += 1;

            if (!ids.Add(binding.Id))
            {
                errors.Add(new AppConfigValidationError($"{path}.id", $"相机绑定 ID 重复：{binding.Id}"));
            }

            if (binding.ExposureTimeUs is < 10 or > 1_000_000)
            {
                errors.Add(new AppConfigValidationError(
                    $"{path}.exposureTimeUs",
                    $"相机“{binding.DisplayName}”曝光时间必须在 10 - 1000000 us 范围内。"));
            }

            if (binding.GainDb is < 0 or > 24)
            {
                errors.Add(new AppConfigValidationError(
                    $"{path}.gainDb",
                    $"相机“{binding.DisplayName}”增益必须在 0 - 24 dB 范围内。"));
            }

            var triggerMode = CameraTriggerModeExtensions.Normalize(binding.TriggerMode);
            if (triggerMode != CameraTriggerMode.Software)
            {
                if (binding.TargetFrameRateFps is < CameraTriggerModeExtensions.MinTargetFrameRateFps
                    or > CameraTriggerModeExtensions.MaxTargetFrameRateFps)
                {
                    errors.Add(new AppConfigValidationError(
                        $"{path}.targetFrameRateFps",
                        $"相机“{binding.DisplayName}”采集帧率必须在 1 - 120 fps 范围内。"));
                }
            }

            var softwareSource = CameraSoftwareTriggerSourceExtensions.Normalize(binding.SoftwareTriggerSource);
            if (triggerMode == CameraTriggerMode.Software &&
                softwareSource == CameraSoftwareTriggerSource.SerialPhotoelectric &&
                !SerialPortNameRegex.IsMatch((binding.SerialPhotoelectricPortName ?? string.Empty).Trim()))
            {
                errors.Add(new AppConfigValidationError(
                    $"{path}.serialPhotoelectricPortName",
                    $"相机“{binding.DisplayName}”使用串口光电触发时，串口号必须类似 COM3。"));
            }
        }

        return errors;
    }

    private static List<CameraBindingConfig> CloneCameraBindings(IEnumerable<CameraBindingConfig>? bindings)
    {
        return (bindings ?? Enumerable.Empty<CameraBindingConfig>())
            .Select(CloneCameraBinding)
            .ToList();
    }

    private static CameraBindingConfig CloneCameraBinding(CameraBindingConfig binding)
    {
        var json = JsonSerializer.Serialize(binding, CloneJsonOptions);
        return JsonSerializer.Deserialize<CameraBindingConfig>(json, CloneJsonOptions) ?? new CameraBindingConfig();
    }

    private static void EnsureMutationSucceeded(AppConfigMutationResult mutation)
    {
        if (!mutation.IsSuccess)
        {
            throw new InvalidOperationException($"{mutation.ErrorCode}: {mutation.Message}");
        }
    }
}

public sealed record StationHardwareSettingsSnapshot(
    List<CameraBindingConfig> Cameras,
    string ActiveCameraId,
    List<PlcExecutionResourceProfile> PlcProfiles,
    List<TcpCommunicationProfile> TcpProfiles,
    List<SerialExecutionResourceProfile> SerialProfiles,
    long Revision);

public sealed record StationHardwareTestResult(
    bool Success,
    string Message,
    bool VerifiedProtocol = true,
    string? Warning = null)
{
    public static StationHardwareTestResult Ok(
        string message,
        bool verifiedProtocol = true,
        string? warning = null) => new(true, message, verifiedProtocol, warning);

    public static StationHardwareTestResult Fail(string message) =>
        new(false, message, VerifiedProtocol: false, Warning: null);
}
