using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Core.Outcomes;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Runtime;

public enum RuntimeRunMode
{
    None = 0,
    SingleImage = 1,
    FolderSimulation = 2,
    CameraContinuous = 3
}

internal sealed class RuntimeCameraLoopRunner
{
    private readonly ICameraManager? _cameraManager;
    private readonly ICameraFrameStreamCoordinator? _streamCoordinator;
    private readonly IProtectionStopOutputWriter? _protectionStopOutputWriter;
    private readonly IConfigurationService? _configurationService;
    private readonly ILogger _logger;

    public RuntimeCameraLoopRunner(
        ICameraManager? cameraManager,
        ICameraFrameStreamCoordinator? streamCoordinator,
        IProtectionStopOutputWriter? protectionStopOutputWriter,
        IConfigurationService? configurationService,
        ILogger logger)
    {
        _cameraManager = cameraManager;
        _streamCoordinator = streamCoordinator;
        _protectionStopOutputWriter = protectionStopOutputWriter;
        _configurationService = configurationService;
        _logger = logger;
    }

    public static bool TryResolveCameraId(RuntimePackage package, string? explicitCameraId, out string cameraId)
    {
        if (!string.IsNullOrWhiteSpace(explicitCameraId))
        {
            cameraId = explicitCameraId.Trim();
            return true;
        }

        var requiredCamera = package.DeviceRequirements?.RequiredCameras?
            .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.CameraId));
        if (requiredCamera != null)
        {
            cameraId = requiredCamera.CameraId.Trim();
            return true;
        }

        var flow = package.PackageFlow ?? package.Flow;
        foreach (var op in flow.Operators.Where(item => item.IsEnabled && item.Type == OperatorType.ImageAcquisition))
        {
            var sourceType = NormalizeOptionValue(ReadOperatorParameter(op, "SourceType", "sourceType"));
            var opCameraId = ReadOperatorParameter(op, "CameraId", "CameraBindingId", "cameraId");
            if (string.Equals(sourceType, "Camera", StringComparison.OrdinalIgnoreCase) ||
                (string.IsNullOrWhiteSpace(sourceType) && !string.IsNullOrWhiteSpace(opCameraId)))
            {
                if (!string.IsNullOrWhiteSpace(opCameraId))
                {
                    cameraId = opCameraId.Trim();
                    return true;
                }
            }
        }

        cameraId = string.Empty;
        return false;
    }

    public async Task<RuntimeProtectionDecision?> RunAsync(
        RuntimePackage package,
        string? cameraId,
        Func<byte[]?, string?, CancellationToken, Task<RuntimeNormalizedResult>> executeCycleAsync,
        Action<string>? logCallback,
        Action<RuntimeAlarmNotification>? alarmCallback,
        CancellationToken cancellationToken)
    {
        var effectiveCameraId = string.IsNullOrWhiteSpace(cameraId) ? null : cameraId.Trim();
        if (effectiveCameraId == null && TryResolveCameraId(package, null, out var resolved))
        {
            effectiveCameraId = resolved;
        }

        var options = ResolveProtectionOptions(package.RuntimeProfile);
        var tracker = new RuntimeProtectionTracker();
        var useFrameStream = _streamCoordinator != null &&
                             _cameraManager != null &&
                             !string.IsNullOrWhiteSpace(effectiveCameraId) &&
                             IsFrameDrivenCamera(_cameraManager, effectiveCameraId);

        if (useFrameStream)
        {
            return await RunFrameStreamLoopAsync(
                package,
                effectiveCameraId!,
                options,
                tracker,
                executeCycleAsync,
                logCallback,
                alarmCallback,
                cancellationToken);
        }

        return await RunSoftwareOrOperatorManagedLoopAsync(
            package,
            effectiveCameraId,
            options,
            tracker,
            executeCycleAsync,
            logCallback,
            alarmCallback,
            cancellationToken);
    }

    private async Task<RuntimeProtectionDecision?> RunFrameStreamLoopAsync(
        RuntimePackage package,
        string cameraId,
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        Func<byte[]?, string?, CancellationToken, Task<RuntimeNormalizedResult>> executeCycleAsync,
        Action<string>? logCallback,
        Action<RuntimeAlarmNotification>? alarmCallback,
        CancellationToken cancellationToken)
    {
        CameraStreamLease? lease = null;
        long? lastSequence = null;

        try
        {
            lease = await _streamCoordinator!.AcquireStreamLeaseAsync(cameraId, cancellationToken);
            logCallback?.Invoke($"相机采集流已建立：{cameraId}（模式 {lease.TriggerMode}，目标帧率 {lease.TargetFrameRateFps} fps）。");

            while (!cancellationToken.IsCancellationRequested)
            {
                CameraStreamFrame? frame = null;
                while (!cancellationToken.IsCancellationRequested && frame == null)
                {
                    var waitSliceMs = options.MissingMaterialTimeoutSeconds > 0
                        ? Math.Clamp(options.MissingMaterialTimeoutSeconds * 250, 200, 1000)
                        : 1000;
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    waitCts.CancelAfter(waitSliceMs);

                    try
                    {
                        frame = await _streamCoordinator.WaitForNextFrameAsync(lease, lastSequence, waitCts.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        var waitDecision = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                            options,
                            tracker,
                            DateTimeOffset.UtcNow);
                        if (waitDecision.ShouldStop)
                        {
                            await HandleProtectionStopAsync(package, waitDecision, logCallback, alarmCallback);
                            return waitDecision;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        return null;
                    }
                    catch (Exception ex)
                    {
                        var isCameraLost = IsCameraDisconnectError(ex, _cameraManager, cameraId);
                        var failureDecision = RuntimeProtectionEvaluator.EvaluateFailure(
                            options,
                            tracker,
                            ex.Message,
                            isCameraStreamLost: isCameraLost);
                        if (isCameraLost)
                        {
                            alarmCallback?.Invoke(new RuntimeAlarmNotification(
                                "CAMERA_DISCONNECTED",
                                $"相机 {cameraId} 连接或帧流异常：{ex.Message}",
                                IsCritical: true,
                                OccurredAtUtc: DateTimeOffset.UtcNow,
                                Source: "RuntimeCameraLoopRunner",
                                RecoveryAction: "请检查相机电源、网线及相机绑定配置。"));
                        }

                        if (failureDecision.ShouldStop)
                        {
                            await HandleProtectionStopAsync(package, failureDecision, logCallback, alarmCallback);
                            return failureDecision;
                        }

                        await Task.Delay(500, cancellationToken);
                    }
                }

                if (frame == null || cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                lastSequence = frame.Sequence;
                tracker.ResetMissingMaterialWait();

                var imageId = $"cam-{SanitizeToken(cameraId)}-{frame.Sequence}";
                var stopDecision = await ExecuteSingleCycleWithProtectionAsync(
                    package,
                    cameraId,
                    frame.ImageData,
                    imageId,
                    options,
                    tracker,
                    executeCycleAsync,
                    logCallback,
                    alarmCallback,
                    cancellationToken);
                if (stopDecision != null)
                {
                    return stopDecision;
                }
            }

            return null;
        }
        finally
        {
            if (lease != null && _streamCoordinator != null)
            {
                try
                {
                    await _streamCoordinator.ReleaseStreamLeaseAsync(lease);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to release camera stream lease for {CameraId}.", cameraId);
                }

                try
                {
                    await _streamCoordinator.ReleaseIdleStreamAsync(cameraId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to release idle camera stream for {CameraId}.", cameraId);
                }
            }
        }
    }

    private async Task<RuntimeProtectionDecision?> RunSoftwareOrOperatorManagedLoopAsync(
        RuntimePackage package,
        string? cameraId,
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        Func<byte[]?, string?, CancellationToken, Task<RuntimeNormalizedResult>> executeCycleAsync,
        Action<string>? logCallback,
        Action<RuntimeAlarmNotification>? alarmCallback,
        CancellationToken cancellationToken)
    {
        var cameraLabel = string.IsNullOrWhiteSpace(cameraId) ? "flow-camera" : cameraId;
        logCallback?.Invoke($"已启动连续采集检测循环（{cameraLabel}）。");
        var cycleSequence = 0L;

        while (!cancellationToken.IsCancellationRequested)
        {
            cycleSequence++;
            var imageId = $"cam-{SanitizeToken(cameraLabel)}-{cycleSequence}";
            byte[]? acquiredBytes = null;

            if (_cameraManager != null && !string.IsNullOrWhiteSpace(cameraId))
            {
                try
                {
                    var binding = _cameraManager.FindBinding(cameraId);
                    if (binding != null &&
                        binding.IsEnabled &&
                        !binding.UsesEnterPhotoelectricTrigger() &&
                        !binding.UsesSerialPhotoelectricTrigger())
                    {
                        await using var lease = await _cameraManager.AcquireByBindingLeaseAsync(cameraId, cancellationToken);
                        acquiredBytes = await lease.Camera.AcquireSingleFrameAsync();
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return null;
                }
                catch (Exception ex)
                {
                    var isCameraLost = IsCameraDisconnectError(ex, _cameraManager, cameraId);
                    var failureDecision = RuntimeProtectionEvaluator.EvaluateFailure(
                        options,
                        tracker,
                        ex.Message,
                        isCameraStreamLost: isCameraLost);
                    if (isCameraLost)
                    {
                        alarmCallback?.Invoke(new RuntimeAlarmNotification(
                            "CAMERA_DISCONNECTED",
                            $"相机 {cameraId} 采图失败：{ex.Message}",
                            IsCritical: true,
                            OccurredAtUtc: DateTimeOffset.UtcNow,
                            Source: "RuntimeCameraLoopRunner",
                            RecoveryAction: "请检查相机连接与绑定序列号。"));
                    }

                    if (failureDecision.ShouldStop)
                    {
                        await HandleProtectionStopAsync(package, failureDecision, logCallback, alarmCallback);
                        return failureDecision;
                    }

                    await Task.Delay(250, cancellationToken);
                    continue;
                }
            }

            var stopDecision = await ExecuteSingleCycleWithProtectionAsync(
                package,
                cameraId,
                acquiredBytes,
                imageId,
                options,
                tracker,
                executeCycleAsync,
                logCallback,
                alarmCallback,
                cancellationToken);
            if (stopDecision != null)
            {
                return stopDecision;
            }

            await Task.Delay(10, cancellationToken);
        }

        return null;
    }

    private async Task<RuntimeProtectionDecision?> ExecuteSingleCycleWithProtectionAsync(
        RuntimePackage package,
        string? cameraId,
        byte[]? sourceImageBytes,
        string? imageId,
        RuntimeProtectionOptions options,
        RuntimeProtectionTracker tracker,
        Func<byte[]?, string?, CancellationToken, Task<RuntimeNormalizedResult>> executeCycleAsync,
        Action<string>? logCallback,
        Action<RuntimeAlarmNotification>? alarmCallback,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await executeCycleAsync(sourceImageBytes, imageId, cancellationToken);
            if (result.ExecutionOutcome == ExecutionOutcome.Skipped)
            {
                var waitDecision = RuntimeProtectionEvaluator.EvaluateMissingMaterialWait(
                    options,
                    tracker,
                    DateTimeOffset.UtcNow);
                if (waitDecision.ShouldStop)
                {
                    await HandleProtectionStopAsync(package, waitDecision, logCallback, alarmCallback);
                    return waitDecision;
                }

                await Task.Delay(50, cancellationToken);
                return null;
            }

            tracker.ResetMissingMaterialWait();
            var outcome = new InspectionOutcome(
                result.ExecutionOutcome,
                result.DecisionOutcome,
                result.DecisionSource,
                result.ReasonCode,
                result.DiagnosticMessage,
                result.HasJudgmentSignal);
            var decision = RuntimeProtectionEvaluator.EvaluateOutcome(options, tracker, outcome);
            if (decision.ShouldStop)
            {
                await HandleProtectionStopAsync(package, decision, logCallback, alarmCallback);
                return decision;
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            var isCameraLost = !string.IsNullOrWhiteSpace(cameraId) && IsCameraDisconnectError(ex, _cameraManager, cameraId);
            var decision = RuntimeProtectionEvaluator.EvaluateFailure(
                options,
                tracker,
                ex.Message,
                isCameraStreamLost: isCameraLost);
            if (isCameraLost)
            {
                alarmCallback?.Invoke(new RuntimeAlarmNotification(
                    "CAMERA_DISCONNECTED",
                    $"相机 {cameraId} 异常断开：{ex.Message}",
                    IsCritical: true,
                    OccurredAtUtc: DateTimeOffset.UtcNow,
                    Source: "RuntimeCameraLoopRunner"));
            }

            if (decision.ShouldStop)
            {
                await HandleProtectionStopAsync(package, decision, logCallback, alarmCallback);
                return decision;
            }

            await Task.Delay(200, cancellationToken);
            return null;
        }
    }

    private async Task HandleProtectionStopAsync(
        RuntimePackage package,
        RuntimeProtectionDecision decision,
        Action<string>? logCallback,
        Action<RuntimeAlarmNotification>? alarmCallback)
    {
        var reasonCode = string.IsNullOrWhiteSpace(decision.StopReasonCode) ? "PROTECTION_STOP" : decision.StopReasonCode!;
        var message = string.IsNullOrWhiteSpace(decision.StopReasonMessage)
            ? $"触发运行保护停机：{reasonCode}"
            : decision.StopReasonMessage!;
        var recoveryAction = string.IsNullOrWhiteSpace(decision.RecoveryAction)
            ? "请排查连续异常/缺料/设备故障原因后复位重启。"
            : decision.RecoveryAction!;
        _logger.LogWarning("Runtime protection triggered stop ({ReasonCode}): {Message}", reasonCode, message);
        logCallback?.Invoke(message);

        alarmCallback?.Invoke(new RuntimeAlarmNotification(
            Code: reasonCode,
            Message: message,
            IsCritical: true,
            OccurredAtUtc: DateTimeOffset.UtcNow,
            Source: "RuntimeProtectionEvaluator",
            RecoveryAction: recoveryAction));

        await TryWriteProtectionStopOutputAsync(package, decision, reasonCode, message, logCallback);
    }

    private async Task TryWriteProtectionStopOutputAsync(
        RuntimePackage package,
        RuntimeProtectionDecision decision,
        string reasonCode,
        string message,
        Action<string>? logCallback)
    {
        if (_protectionStopOutputWriter == null)
        {
            return;
        }

        var profile = package.RuntimeProfile;
        var runtimeConfig = _configurationService?.GetCurrent()?.Runtime;
        var plcProfileId = FirstNonEmpty(profile.ProtectionStopPlcProfileId, runtimeConfig?.ProtectionStopPlcProfileId);
        var plcAddress = FirstNonEmpty(profile.ProtectionStopPlcAddress, runtimeConfig?.ProtectionStopPlcAddress);
        var plcValue = FirstNonEmpty(profile.ProtectionStopPlcValue, runtimeConfig?.ProtectionStopPlcValue);

        if (string.IsNullOrWhiteSpace(plcProfileId) || string.IsNullOrWhiteSpace(plcAddress))
        {
            return;
        }

        try
        {
            var writeResult = await _protectionStopOutputWriter.TryWriteProtectionStopAsync(
                new ProtectionStopOutputRequest(
                    plcProfileId,
                    plcAddress,
                    plcValue,
                    reasonCode,
                    message,
                    package.Manifest.ProjectId != Guid.Empty ? package.Manifest.ProjectId : package.Manifest.SourceProjectId,
                    null),
                CancellationToken.None);

            logCallback?.Invoke(writeResult.Succeeded
                ? $"已执行停机 PLC 输出：{plcProfileId}:{plcAddress}={plcValue ?? "1"}。"
                : $"停机 PLC 输出未写入：{writeResult.Message ?? "未知原因"}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write protection stop output signal.");
        }
    }

    private RuntimeProtectionOptions ResolveProtectionOptions(RuntimeProfile profile)
    {
        var runtimeConfig = _configurationService?.GetCurrent()?.Runtime;
        var apply = profile.ApplyProtectionRules && (runtimeConfig == null || runtimeConfig.ApplyProtectionRules);
        var stopOnNg = profile.StopOnConsecutiveNg > 0
            ? profile.StopOnConsecutiveNg
            : Math.Max(0, runtimeConfig?.StopOnConsecutiveNg ?? 0);
        var missingMaterialSec = profile.MissingMaterialTimeoutSeconds > 0
            ? profile.MissingMaterialTimeoutSeconds
            : Math.Max(0, runtimeConfig?.MissingMaterialTimeoutSeconds ?? RuntimeConfig.DefaultMissingMaterialTimeoutSeconds);
        var failureThreshold = profile.ConsecutiveFailureStopThreshold > 0
            ? profile.ConsecutiveFailureStopThreshold
            : Math.Max(1, runtimeConfig?.ConsecutiveFailureStopThreshold ?? RuntimeConfig.DefaultConsecutiveFailureStopThreshold);

        return new RuntimeProtectionOptions(
            ApplyProtectionRules: apply,
            StopOnConsecutiveNg: stopOnNg,
            MissingMaterialTimeoutSeconds: missingMaterialSec,
            ConsecutiveFailureStopThreshold: failureThreshold);
    }

    private static bool IsFrameDrivenCamera(ICameraManager cameraManager, string cameraId)
    {
        var binding = cameraManager.FindBinding(cameraId);
        if (binding == null)
        {
            return false;
        }

        binding.Normalize();
        return CameraTriggerModeExtensions.Normalize(binding.TriggerMode).IsFrameDriven();
    }

    private static bool IsCameraDisconnectError(Exception ex, ICameraManager? cameraManager, string? cameraId)
    {
        if (cameraManager != null && !string.IsNullOrWhiteSpace(cameraId))
        {
            var cam = cameraManager.GetCamera(cameraId);
            if (cam != null && !cam.IsConnected)
            {
                return true;
            }
        }

        var msg = ex.Message ?? string.Empty;
        return msg.Contains("camera", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("相机", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("stream", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("disconnect", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("断开", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadOperatorParameter(OperatorDto op, params string[] names)
    {
        foreach (var name in names)
        {
            var param = op.Parameters.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            var raw = param?.Value ?? param?.DefaultValue;
            switch (raw)
            {
                case string s when !string.IsNullOrWhiteSpace(s):
                    return s.Trim();
                case JsonElement el when el.ValueKind == JsonValueKind.String:
                    var text = el.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text.Trim();
                    }

                    break;
            }
        }

        return null;
    }

    private static string NormalizeOptionValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        var sep = trimmed.IndexOf('|', StringComparison.Ordinal);
        return sep >= 0 ? trimmed[..sep].Trim() : trimmed;
    }

    private static string SanitizeToken(string value) =>
        RuntimePathGuard.SanitizeFileName(value, "camera");

    private static string? FirstNonEmpty(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim()
        : !string.IsNullOrWhiteSpace(second) ? second.Trim()
        : null;
}
