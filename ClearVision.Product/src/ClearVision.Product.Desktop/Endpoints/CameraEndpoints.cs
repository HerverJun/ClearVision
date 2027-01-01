// CameraEndpoints.cs
// 相机发现、绑定管理、软触发抓图与连续预览流端点

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Claims;
using ClearVision.Product.Application.Security;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Continuous;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Services;
using ClearVision.Product.Desktop.Triggers;
using ClearVision.Product.Infrastructure.Cameras;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

public static class CameraEndpoints
{
    public static IEndpointRouteBuilder MapCameraEndpoints(this IEndpointRouteBuilder app)
    {
        // 搜索在线相机设备
        app.MapGet("/api/cameras/discover", async (ICameraManager cameraManager) =>
        {
            var devices = await cameraManager.EnumerateCamerasAsync();
            return Results.Ok(devices);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        // 仅通过华睿 SDK 搜索在线相机
        app.MapGet("/api/cameras/discover/huaray", (ICameraManager cameraManager) =>
        {
            var devices = CameraProviderFactory.DiscoverHuarayOnly();
            var mapped = MapDiscoveredDevices(devices, cameraManager).ToList();
            var diagnostics = BuildHuarayDiagnostics(mapped.Count);
            return Results.Ok(new { devices = mapped, diagnostics });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        // 仅通过海康 SDK 搜索在线相机
        app.MapGet("/api/cameras/discover/hikvision", (ICameraManager cameraManager) =>
        {
            var devices = CameraProviderFactory.DiscoverHikvisionOnly();
            var mapped = MapDiscoveredDevices(devices, cameraManager).ToList();
            var diagnostics = BuildHikvisionDiagnostics(mapped.Count);
            return Results.Ok(new { devices = mapped, diagnostics });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        // 获取已配置的相机绑定列表
        app.MapGet("/api/cameras/bindings", async (ICameraManager cameraManager) =>
        {
            var bindings = cameraManager.GetBindings();
            var discoveredDevices = await cameraManager.EnumerateCamerasAsync();
            var duplicateDiscoveredIds = discoveredDevices
                .Where(device => !string.IsNullOrWhiteSpace(device.CameraId))
                .GroupBy(device => device.CameraId.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var duplicateBoundIds = bindings
                .Where(binding => !string.IsNullOrWhiteSpace(binding.SerialNumber))
                .GroupBy(binding => binding.SerialNumber!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var discoveredLookup = discoveredDevices
                .Where(device => !string.IsNullOrWhiteSpace(device.CameraId))
                .GroupBy(device => device.CameraId.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.OrdinalIgnoreCase);

            var payload = bindings.Select(binding =>
            {
                binding.Normalize();
                var serialNumber = binding.SerialNumber?.Trim() ?? string.Empty;
                var runtimeCamera = string.IsNullOrWhiteSpace(serialNumber)
                    ? null
                    : cameraManager.GetCamera(serialNumber);
                var isDiscovered = !string.IsNullOrWhiteSpace(serialNumber)
                    && discoveredLookup.TryGetValue(serialNumber, out _);

                var connectionStatus = ResolveBindingConnectionStatus(binding, runtimeCamera, isDiscovered);
                var isOnline = runtimeCamera?.IsConnected == true || isDiscovered;
                var hasDiscoveredDuplicate = !string.IsNullOrWhiteSpace(serialNumber) && duplicateDiscoveredIds.Contains(serialNumber);
                var hasBindingDuplicate = !string.IsNullOrWhiteSpace(serialNumber) && duplicateBoundIds.Contains(serialNumber);
                var hasDuplicateDeviceId = hasDiscoveredDuplicate || hasBindingDuplicate;
                string? conflictReason = (hasDiscoveredDuplicate, hasBindingDuplicate) switch
                {
                    (true, true) => $"设备 ID '{serialNumber}' 在在线枚举与本地绑定中均存在重复。",
                    (true, false) => $"检测到重复的在线相机设备 ID: {serialNumber}",
                    (false, true) => $"多个相机绑定共用了同一设备 ID: {serialNumber}",
                    _ => null
                };

                return new
                {
                    binding.Id,
                    binding.DisplayName,
                    binding.Description,
                    DeviceId = serialNumber,
                    binding.SerialNumber,
                    binding.IpAddress,
                    binding.Manufacturer,
                    binding.ModelName,
                    binding.InterfaceType,
                    binding.IsEnabled,
                    binding.ExposureTimeUs,
                    binding.GainDb,
                    binding.PixelFormat,
                    binding.TriggerMode,
                    binding.HardwareTriggerSource,
                    binding.SoftwareTriggerSource,
                    binding.EnterPhotoelectricDebounceMs,
                    binding.EnterPhotoelectricTimeoutMs,
                    binding.IgnoreEnterTriggerWhileBusy,
                    binding.EnterPhotoelectricDeviceId,
                    binding.SerialPhotoelectricPortName,
                    binding.SerialPhotoelectricBaudRate,
                    binding.SerialPhotoelectricDebounceMs,
                    binding.SerialPhotoelectricTimeoutMs,
                    binding.IgnoreSerialPhotoelectricTriggerWhileBusy,
                    binding.TargetFrameRateFps,
                    ConnectionStatus = connectionStatus,
                    IsOnline = isOnline,
                    HasDuplicateDeviceId = hasDuplicateDeviceId,
                    ConflictReason = conflictReason
                };
            });

            return Results.Ok(payload);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        // 更新相机绑定配置
        app.MapPut("/api/cameras/bindings", async (
            ClearVision.Product.Application.DTOs.UpdateCameraBindingsRequest request,
            [FromServices] CameraConfigurationCoordinator cameraConfigurationCoordinator,
            HttpContext context) =>
        {
            var result = await cameraConfigurationCoordinator.SaveAsync(request, context.RequestAborted);
            if (!result.IsSuccess)
            {
                return AppConfigEndpointResults.CameraFailure(result);
            }

            return Results.Ok(new
            {
                Message = result.Mutation!.IsNoOp ? "相机配置未发生变化" : "相机配置已保存",
                revision = result.Revision,
                noOp = result.Mutation.IsNoOp,
                bindings = result.Mutation.Config!.Cameras,
                activeCameraId = result.Mutation.Config.ActiveCameraId
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        // 使用绑定参数执行手动软触发抓图（仅用于预览）
        app.MapPost("/api/cameras/soft-trigger-capture", async (
            CameraSoftTriggerCaptureRequest request,
            HttpContext context,
            [FromServices] ICameraManager cameraManager,
            [FromServices] ITriggerInputService triggerInputService,
            [FromServices] ISerialPhotoelectricTriggerInputService serialPhotoelectricTriggerInputService) =>
        {
            if (string.IsNullOrWhiteSpace(request.CameraBindingId))
            {
                return ApiErrorResults.BadRequest("CAMERA_BINDING_ID_REQUIRED", "CameraBindingId is required.");
            }

            try
            {
                var binding = cameraManager.GetBindings()
                    .FirstOrDefault(b => b.Id.Equals(request.CameraBindingId, StringComparison.OrdinalIgnoreCase));
                if (binding == null)
                {
                    return ApiErrorResults.NotFound("CAMERA_BINDING_NOT_FOUND", $"Camera binding not found: {request.CameraBindingId}");
                }

                binding.Normalize();
                if (CameraTriggerModeExtensions.Normalize(binding.TriggerMode) != CameraTriggerMode.Software)
                {
                    return ApiErrorResults.BadRequest(
                        "CAMERA_SOFT_TRIGGER_MODE_REQUIRED",
                        "当前相机绑定不是 Software 触发模式，请使用共享帧流预览/取图接口。");
                }

                await using var cameraLease = await cameraManager.AcquireByBindingLeaseAsync(
                    request.CameraBindingId,
                    context.RequestAborted);
                var camera = cameraLease.Camera;

                await camera.SetExposureTimeAsync(binding.ExposureTimeUs);
                await camera.SetGainAsync(binding.GainDb);
                if (camera is IIndustrialCamera industrialCamera)
                {
                    await industrialCamera.SetPixelFormatAsync(CameraPixelFormatExtensions.Normalize(binding.PixelFormat));
                }

                if (binding.UsesEnterPhotoelectricTrigger())
                {
                    var triggerOptions = binding.ToEnterPhotoelectricTriggerOptions() with
                    {
                        AcceptPendingSignalsAfterUtc = NormalizeUtc(request.AcceptPendingEnterSignalAfterUtc)
                    };

                    await triggerInputService.WaitForEnterPhotoelectricAsync(
                        triggerOptions,
                        context.RequestAborted);
                }
                else if (binding.UsesSerialPhotoelectricTrigger())
                {
                    var triggerOptions = binding.ToSerialPhotoelectricTriggerOptions() with
                    {
                        AcceptPendingSignalsAfterUtc = NormalizeUtc(request.AcceptPendingEnterSignalAfterUtc)
                    };

                    await serialPhotoelectricTriggerInputService.WaitForSerialPhotoelectricAsync(
                        triggerOptions,
                        context.RequestAborted);
                }

                var frameBytes = await camera.AcquireSingleFrameAsync();
                if (!TryReadPngDimensions(frameBytes, out var width, out var height))
                {
                    return ApiErrorResults.BadRequest("CAMERA_FRAME_PARSE_FAILED", "Camera frame metadata parse failed.");
                }

                context.Response.Headers["X-Image-Width"] = width.ToString();
                context.Response.Headers["X-Image-Height"] = height.ToString();
                context.Response.Headers["X-Camera-Id"] = request.CameraBindingId;
                context.Response.Headers["X-Trigger-Mode"] = "Software";
                context.Response.Headers["X-Trigger-Source"] = binding.SoftwareTriggerSource;

                return Results.File(frameBytes, contentType: "image/png", fileDownloadName: null);
            }
            catch (Exception ex)
            {
                return ApiErrorResults.BadRequest("CAMERA_SOFT_TRIGGER_FAILED", ex.Message);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/cameras/continuous-preview/start", async (
            CameraContinuousPreviewStartRequest request,
            HttpContext context,
            [FromServices] ICameraFrameStreamCoordinator streamCoordinator,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.CameraBindingId))
            {
                return ApiErrorResults.BadRequest("CAMERA_BINDING_ID_REQUIRED", "CameraBindingId is required.");
            }

            var ownerHash = ResolveContinuousPreviewOwnerHash(context);
            if (string.IsNullOrWhiteSpace(ownerHash))
            {
                return Results.Unauthorized();
            }

            try
            {
                var session = await streamCoordinator.StartPreviewSessionAsync(
                    request.CameraBindingId,
                    ownerHash,
                    cancellationToken);
                return Results.Ok(new
                {
                    session.SessionId,
                    session.CameraBindingId,
                    TriggerMode = session.TriggerMode.ToConfigValue(),
                    session.TargetFrameRateFps,
                    session.ExpiresAtUtc,
                    session.HeartbeatIntervalMs
                });
            }
            catch (Exception ex)
            {
                return ApiErrorResults.BadRequest("CAMERA_CONTINUOUS_PREVIEW_START_FAILED", ex.Message);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapGet("/api/cameras/continuous-preview/frame/{sessionId}", async (
            string sessionId,
            HttpContext context,
            [FromServices] ICameraFrameStreamCoordinator streamCoordinator,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return ApiErrorResults.BadRequest("CAMERA_PREVIEW_SESSION_ID_REQUIRED", "SessionId is required.");
            }

            var ownerHash = ResolveContinuousPreviewOwnerHash(context);
            if (string.IsNullOrWhiteSpace(ownerHash))
            {
                return Results.Unauthorized();
            }

            try
            {
                var frame = await streamCoordinator.WaitForPreviewFrameAsync(
                    sessionId,
                    ownerHash,
                    cancellationToken);
                context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
                context.Response.Headers.Pragma = "no-cache";
                context.Response.Headers.Expires = "0";
                context.Response.Headers["X-Image-Width"] = frame.Width.ToString();
                context.Response.Headers["X-Image-Height"] = frame.Height.ToString();
                context.Response.Headers["X-Camera-Id"] = frame.CameraBindingId;
                context.Response.Headers["X-Frame-Sequence"] = frame.Sequence.ToString();
                return Results.File(frame.ImageData, frame.ContentType, fileDownloadName: null);
            }
            catch (KeyNotFoundException ex)
            {
                return ApiErrorResults.NotFound("CAMERA_PREVIEW_SESSION_NOT_FOUND", ex.Message);
            }
            catch (Exception ex)
            {
                return ApiErrorResults.BadRequest("CAMERA_CONTINUOUS_PREVIEW_FRAME_FAILED", ex.Message);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/cameras/continuous-preview/heartbeat", async (
            CameraContinuousPreviewStopRequest request,
            HttpContext context,
            [FromServices] ICameraFrameStreamCoordinator streamCoordinator,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.SessionId))
            {
                return ApiErrorResults.BadRequest("CAMERA_PREVIEW_SESSION_ID_REQUIRED", "SessionId is required.");
            }

            var ownerHash = ResolveContinuousPreviewOwnerHash(context);
            if (string.IsNullOrWhiteSpace(ownerHash))
            {
                return Results.Unauthorized();
            }

            var heartbeat = await streamCoordinator.HeartbeatPreviewSessionAsync(
                request.SessionId,
                ownerHash,
                cancellationToken);
            return heartbeat == null
                ? ApiErrorResults.NotFound("CAMERA_PREVIEW_SESSION_NOT_FOUND", "Continuous preview session was not found.")
                : Results.Ok(new
                {
                    heartbeat.SessionId,
                    heartbeat.ExpiresAtUtc
                });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/cameras/continuous-preview/stop", async (
            CameraContinuousPreviewStopRequest request,
            HttpContext context,
            [FromServices] ICameraFrameStreamCoordinator streamCoordinator) =>
        {
            if (string.IsNullOrWhiteSpace(request.SessionId))
            {
                return ApiErrorResults.BadRequest("CAMERA_PREVIEW_SESSION_ID_REQUIRED", "SessionId is required.");
            }

            var ownerHash = ResolveContinuousPreviewOwnerHash(context);
            if (string.IsNullOrWhiteSpace(ownerHash))
            {
                return Results.Unauthorized();
            }

            return await streamCoordinator.StopPreviewSessionAsync(request.SessionId, ownerHash)
                ? Results.Ok(new { Message = "Continuous preview session stopped." })
                : ApiErrorResults.NotFound("CAMERA_PREVIEW_SESSION_NOT_FOUND", "Continuous preview session was not found.");
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        return app;
    }

    internal static List<CameraBindingConfig> NormalizeClonedBindings(IEnumerable<CameraBindingConfig>? bindings)
    {
        return CloneBindings(bindings)
            .Select(binding =>
            {
                binding.Normalize();
                return binding;
            })
            .ToList();
    }

    private static string ResolveContinuousPreviewOwnerHash(HttpContext context)
    {
        string? userId = null;
        if (context.Items.TryGetValue("CurrentUser", out var userObj))
        {
            userId = userObj switch
            {
                ClearVision.Product.Application.Services.UserSession user => user.UserId,
                ClearVision.Product.Desktop.Middleware.UserSession user => user.UserId,
                _ => null
            };
        }

        if (string.IsNullOrWhiteSpace(userId))
        {
            userId = context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        }

        return AuthenticatedOwnerResolver.ResolveOwnerHash(userId);
    }

    private static IEnumerable<CameraInfo> MapDiscoveredDevices(
        IEnumerable<CameraDeviceInfo> devices,
        ICameraManager cameraManager)
    {
        return devices.Select(d => new CameraInfo
        {
            CameraId = d.SerialNumber,
            Name = string.IsNullOrEmpty(d.UserDefinedName) ? d.Model : d.UserDefinedName,
            IpAddress = d.IpAddress,
            Manufacturer = d.Manufacturer,
            Model = d.Model,
            ConnectionType = d.InterfaceType,
            IsConnected = cameraManager.GetCamera(d.SerialNumber) != null
        });
    }

    private static string ResolveBindingConnectionStatus(
        CameraBindingConfig binding,
        ICamera? runtimeCamera,
        bool isDiscovered)
    {
        if (!binding.IsEnabled)
            return "Disabled";
        if (string.IsNullOrWhiteSpace(binding.SerialNumber))
            return "Unbound";
        if (runtimeCamera?.IsConnected == true)
            return "Connected";
        return isDiscovered ? "Online" : "Offline";
    }

    private static IEnumerable<CameraBindingConfig> CloneBindings(IEnumerable<CameraBindingConfig>? bindings)
    {
        return (bindings ?? Enumerable.Empty<CameraBindingConfig>()).Select(binding => new CameraBindingConfig
        {
            Id = binding.Id,
            DisplayName = binding.DisplayName,
            Description = binding.Description,
            SerialNumber = binding.SerialNumber,
            IpAddress = binding.IpAddress,
            Manufacturer = binding.Manufacturer,
            ModelName = binding.ModelName,
            InterfaceType = binding.InterfaceType,
            IsEnabled = binding.IsEnabled,
            ExposureTimeUs = binding.ExposureTimeUs,
            GainDb = binding.GainDb,
            PixelFormat = binding.PixelFormat,
            TriggerMode = binding.TriggerMode,
            HardwareTriggerSource = binding.HardwareTriggerSource,
            SoftwareTriggerSource = binding.SoftwareTriggerSource,
            EnterPhotoelectricDebounceMs = binding.EnterPhotoelectricDebounceMs,
            EnterPhotoelectricTimeoutMs = binding.EnterPhotoelectricTimeoutMs,
            IgnoreEnterTriggerWhileBusy = binding.IgnoreEnterTriggerWhileBusy,
            EnterPhotoelectricDeviceId = binding.EnterPhotoelectricDeviceId,
            SerialPhotoelectricPortName = binding.SerialPhotoelectricPortName,
            SerialPhotoelectricBaudRate = binding.SerialPhotoelectricBaudRate,
            SerialPhotoelectricDebounceMs = binding.SerialPhotoelectricDebounceMs,
            SerialPhotoelectricTimeoutMs = binding.SerialPhotoelectricTimeoutMs,
            IgnoreSerialPhotoelectricTriggerWhileBusy = binding.IgnoreSerialPhotoelectricTriggerWhileBusy,
            TargetFrameRateFps = binding.TargetFrameRateFps,
            ContinuousInspection = CloneContinuousInspection(binding.ContinuousInspection)
        });
    }

    private static ContinuousInspectionConfig CloneContinuousInspection(ContinuousInspectionConfig? config)
    {
        config ??= new ContinuousInspectionConfig();
        return new ContinuousInspectionConfig
        {
            Mode = config.Mode,
            HardwareProfile = config.HardwareProfile,
            TargetFps = config.TargetFps,
            BufferCapacity = config.BufferCapacity,
            DetectEveryNFrames = config.DetectEveryNFrames,
            PreEventFrames = config.PreEventFrames,
            PostEventFrames = config.PostEventFrames,
            MinConsensusFrames = config.MinConsensusFrames,
            ConsensusThreshold = config.ConsensusThreshold,
            SchedulerQueueLength = config.SchedulerQueueLength,
            MaxLatencyMs = config.MaxLatencyMs,
            SaveReplayOnNgOnly = config.SaveReplayOnNgOnly,
            ShadowOutputDisabled = config.ShadowOutputDisabled
        };
    }

    private static object BuildHuarayDiagnostics(int deviceCount)
    {
        var sdkLoaded = MindVisionCamera.IsSdkLoaded;
        var sdkLoadError = MindVisionCamera.LastSdkLoadError;
        var enumerateDetail = MindVisionCamera.LastEnumerateError;
        var message = deviceCount > 0
            ? $"华睿搜索成功，发现 {deviceCount} 台设备。"
            : !sdkLoaded
                ? (string.IsNullOrWhiteSpace(sdkLoadError) ? "华睿 SDK 未加载成功，请检查 MVSDK_Net.dll。" : $"华睿 SDK 未加载成功：{sdkLoadError}")
                : !string.IsNullOrWhiteSpace(enumerateDetail)
                    ? $"华睿 SDK 已加载，但枚举结果为空：{enumerateDetail}"
                    : "华睿 SDK 已加载，但未发现设备。请检查相机供电、网线与网卡网段。";

        return new { sdkLoaded, sdkPath = MindVisionCamera.SdkAssemblyLocation, sdkLoadError, enumerateDetail, message };
    }

    private static object BuildHikvisionDiagnostics(int deviceCount)
    {
        var sdkLoaded = deviceCount > 0;
        string? sdkLoadError = null;
        if (!sdkLoaded)
        {
            try
            {
                if (NativeLibrary.TryLoad("MvCameraControl", typeof(HikvisionCamera).Assembly, null, out var handle))
                {
                    NativeLibrary.Free(handle);
                    sdkLoaded = true;
                }
                else
                {
                    sdkLoadError = "未找到海康 MVS SDK 动态库（MvCameraControl.dll）。";
                }
            }
            catch (Exception ex) { sdkLoadError = ex.Message; }
        }

        var message = deviceCount > 0
            ? $"海康搜索成功，发现 {deviceCount} 台设备。"
            : !sdkLoaded
                ? $"海康 SDK 未加载成功：{sdkLoadError}"
                : "海康 SDK 已加载，但未发现设备。请检查相机供电、网线与网卡网段。";

        return new { sdkLoaded, sdkPath = (string?)null, sdkLoadError, enumerateDetail = (string?)null, message };
    }

    private static bool TryReadPngDimensions(byte[] pngBytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (pngBytes.Length < 24) return false;
        ReadOnlySpan<byte> pngSignature = stackalloc byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        ReadOnlySpan<byte> ihdrChunkType = stackalloc byte[] { 73, 72, 68, 82 };
        if (!pngBytes.AsSpan(0, 8).SequenceEqual(pngSignature) || !pngBytes.AsSpan(12, 4).SequenceEqual(ihdrChunkType))
            return false;

        width = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4));
        return width > 0 && height > 0;
    }

    private static DateTime? NormalizeUtc(DateTime? value) =>
        !value.HasValue
            ? null
            : value.Value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)
                : value.Value.ToUniversalTime();
}

/// <summary>软触发抓图请求</summary>
public class CameraSoftTriggerCaptureRequest
{
    public string CameraBindingId { get; set; } = string.Empty;
    public DateTime? AcceptPendingEnterSignalAfterUtc { get; set; }
}

public class CameraContinuousPreviewStartRequest { public string CameraBindingId { get; set; } = string.Empty; }
public class CameraContinuousPreviewStopRequest { public string SessionId { get; set; } = string.Empty; }
