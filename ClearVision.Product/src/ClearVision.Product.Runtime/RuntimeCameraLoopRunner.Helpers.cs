using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Runtime.Abstractions;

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
}
