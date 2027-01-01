using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Runtime;

internal sealed partial class RuntimeCameraLoopRunner
{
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

    internal RuntimeProtectionOptions ResolveProtectionOptions(RuntimeProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var runtimeConfig = _configurationService?.GetCurrent()?.Runtime;
        var apply = profile.ApplyProtectionRules && (runtimeConfig == null || runtimeConfig.ApplyProtectionRules);
        if (profile.HasProtectionSettingsSnapshot)
        {
            return new RuntimeProtectionOptions(
                apply,
                Math.Max(0, profile.StopOnConsecutiveNg),
                Math.Max(0, profile.MissingMaterialTimeoutSeconds),
                Math.Max(0, profile.ConsecutiveFailureStopThreshold));
        }

        return new RuntimeProtectionOptions(
            apply,
            ResolveLegacyThreshold(profile.StopOnConsecutiveNg, runtimeConfig?.StopOnConsecutiveNg, 0),
            ResolveLegacyThreshold(profile.MissingMaterialTimeoutSeconds, runtimeConfig?.MissingMaterialTimeoutSeconds, RuntimeConfig.DefaultMissingMaterialTimeoutSeconds),
            ResolveLegacyThreshold(profile.ConsecutiveFailureStopThreshold, runtimeConfig?.ConsecutiveFailureStopThreshold, RuntimeConfig.DefaultConsecutiveFailureStopThreshold));
    }

    private static int ResolveLegacyThreshold(int profileValue, int? configValue, int defaultValue) =>
        profileValue >= 0 ? profileValue : Math.Max(0, configValue ?? defaultValue);

    private static async Task ApplySoftwareBindingSettingsAsync(ICamera camera, CameraBindingConfig binding)
    {
        await camera.SetExposureTimeAsync(binding.ExposureTimeUs);
        await camera.SetGainAsync(binding.GainDb);
        if (camera is IIndustrialCamera industrialCamera)
        {
            await industrialCamera.SetPixelFormatAsync(CameraPixelFormatExtensions.Normalize(binding.PixelFormat));
            await industrialCamera.SetTriggerModeAsync(CameraTriggerMode.Software);
        }
    }

    private static int ComputeWaitSliceMs(RuntimeProtectionOptions options, RuntimeProtectionTracker tracker, DateTimeOffset nowUtc)
    {
        if (!options.ApplyProtectionRules || options.MissingMaterialTimeoutSeconds <= 0)
        {
            return 1000;
        }

        var waitStart = tracker.MissingMaterialWaitStartedAtUtc ?? nowUtc;
        var remainingMs = (TimeSpan.FromSeconds(options.MissingMaterialTimeoutSeconds) - (nowUtc - waitStart)).TotalMilliseconds;
        return (int)Math.Clamp(remainingMs <= 0 ? 50 : remainingMs, 50, 1000);
    }

    private static bool IsReconnectLimitExceeded(Exception ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current.Message.Contains("exceeded maximum reconnect limit", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFrameDrivenCamera(ICameraManager cameraManager, string cameraId)
    {
        var binding = cameraManager.FindBinding(cameraId);
        if (binding == null) return false;
        binding.Normalize();
        return CameraTriggerModeExtensions.Normalize(binding.TriggerMode).IsFrameDriven();
    }

    private static bool IsCameraDisconnectError(Exception ex, ICameraManager? cameraManager, string? cameraId)
    {
        if (cameraManager != null && !string.IsNullOrWhiteSpace(cameraId) &&
            cameraManager.GetCamera(cameraId) is { IsConnected: false })
        {
            return true;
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
            if (raw is string s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
            if (raw is JsonElement { ValueKind: JsonValueKind.String } el && el.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
                return text.Trim();
        }

        return null;
    }

    private static string NormalizeOptionValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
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

    private async Task<RuntimeProtectionDecision> HandleProtectionStopAsync(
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

        var outputResult = await TryWriteProtectionStopOutputAsync(package, reasonCode, message, logCallback);
        var outputStatus = outputResult.EffectiveStatus;
        var outputMessage = outputResult.Message;
        var isOutputFailure = outputStatus is ProtectionStopOutputStatuses.Failed or ProtectionStopOutputStatuses.Unknown;

        var effectiveRecoveryAction = isOutputFailure
            ? $"请立即现场人工确认设备已安全停机，并检查 PLC 连接与保护停机点位写权限；{recoveryAction}"
            : recoveryAction;

        var enrichedDecision = decision with
        {
            RecoveryAction = effectiveRecoveryAction,
            ProtectionStopOutputStatus = outputStatus,
            ProtectionStopOutputMessage = outputMessage
        };

        _logger.LogWarning(
            "Runtime protection triggered stop ({ReasonCode}): {Message} | PlcOutputStatus={PlcOutputStatus}",
            reasonCode,
            message,
            outputStatus);
        logCallback?.Invoke(message);

        alarmCallback?.Invoke(new RuntimeAlarmNotification(
            Code: reasonCode,
            Message: string.IsNullOrWhiteSpace(outputMessage) ? message : $"{message}（{outputMessage}）",
            IsCritical: true,
            OccurredAtUtc: DateTimeOffset.UtcNow,
            Source: "RuntimeProtectionEvaluator",
            RecoveryAction: effectiveRecoveryAction));

        if (isOutputFailure)
        {
            var alarmCode = outputStatus == ProtectionStopOutputStatuses.Unknown
                ? "PROTECTION_STOP_PLC_OUTPUT_UNKNOWN"
                : "PROTECTION_STOP_PLC_OUTPUT_FAILED";
            var alarmMsg = outputMessage ?? "保护停机 PLC 输出写入失败，仅软件已停机，实际设备停机状态未知。";
            _logger.LogError(
                "Protection stop PLC output was not confirmed ({AlarmCode}): {Message}",
                alarmCode,
                alarmMsg);
            alarmCallback?.Invoke(new RuntimeAlarmNotification(
                Code: alarmCode,
                Message: alarmMsg,
                IsCritical: true,
                OccurredAtUtc: DateTimeOffset.UtcNow,
                Source: "PlcProtectionStopOutputWriter",
                RecoveryAction: "请立即现场人工确认设备是否已安全停机，并检查 PLC 连接、点位白名单及写权限配置。"));
        }

        return enrichedDecision;
    }

    private async Task<ProtectionStopOutputResult> TryWriteProtectionStopOutputAsync(
        RuntimePackage package,
        string reasonCode,
        string message,
        Action<string>? logCallback)
    {
        var profile = package.RuntimeProfile;
        var runtimeConfig = _configurationService?.GetCurrent()?.Runtime;
        var plcProfileId = FirstNonEmpty(profile.ProtectionStopPlcProfileId, runtimeConfig?.ProtectionStopPlcProfileId);
        var plcAddress = FirstNonEmpty(profile.ProtectionStopPlcAddress, runtimeConfig?.ProtectionStopPlcAddress);
        var plcValue = FirstNonEmpty(profile.ProtectionStopPlcValue, runtimeConfig?.ProtectionStopPlcValue);

        if (string.IsNullOrWhiteSpace(plcProfileId) && string.IsNullOrWhiteSpace(plcAddress))
        {
            const string notConfiguredMsg = "仅软件已停机，未配置保护停机 PLC 输出。";
            logCallback?.Invoke(notConfiguredMsg);
            return new ProtectionStopOutputResult(
                Attempted: false,
                Succeeded: true,
                Message: notConfiguredMsg,
                Status: ProtectionStopOutputStatuses.NotConfigured);
        }

        if (_protectionStopOutputWriter == null)
        {
            const string missingWriterMsg = "已配置保护停机 PLC 输出，但当前工站未注册 PLC 输出服务；仅软件已停机，实际设备停机状态未知。";
            logCallback?.Invoke(missingWriterMsg);
            return new ProtectionStopOutputResult(
                Attempted: true,
                Succeeded: false,
                Message: missingWriterMsg,
                Status: ProtectionStopOutputStatuses.Failed);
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

            logCallback?.Invoke(writeResult.Message ?? (writeResult.Succeeded
                ? $"软件已停止，已向 PLC 发送停机请求：{plcProfileId}:{plcAddress}={plcValue ?? "1"}（实际设备停机状态以现场联锁为准）。"
                : "仅软件已停机，停机 PLC 输出未成功。"));
            return writeResult;
        }
        catch (Exception ex)
        {
            var errorMsg = $"保护停机 PLC 写入异常（实际设备停机状态未知，请立即现场确认）：{ex.Message}";
            _logger.LogError(ex, "Failed to write protection stop output signal.");
            logCallback?.Invoke(errorMsg);
            return new ProtectionStopOutputResult(
                Attempted: true,
                Succeeded: false,
                Message: errorMsg,
                Status: ProtectionStopOutputStatuses.Unknown);
        }
    }
}
