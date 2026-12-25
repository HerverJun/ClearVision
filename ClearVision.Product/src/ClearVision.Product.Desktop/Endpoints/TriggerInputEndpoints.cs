// TriggerInputEndpoints.cs
// 光电触发诊断、USB 回车学习与串口光电测试端点

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ClearVision.Product.Core.Cameras;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Services;
using ClearVision.Product.Desktop.Triggers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

public static class TriggerInputEndpoints
{
    public static IEndpointRouteBuilder MapTriggerInputEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/trigger-input/diagnostics", ([FromServices] ITriggerInputService triggerInputService) =>
        {
            return Results.Ok(triggerInputService.GetDiagnostics());
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapGet("/api/trigger-input/serial-photoelectric-ports", () =>
        {
            return Results.Ok(SerialPhotoelectricPortDiscovery.DiscoverPorts());
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/trigger-input/test-serial-photoelectric", async (
            SerialPhotoelectricTestRequest request,
            [FromServices] IConfigurationService configService,
            [FromServices] ISerialPhotoelectricTriggerInputService serialPhotoelectricTriggerInputService,
            HttpContext context) =>
        {
            if (request.UnsupportedFields is { Count: > 0 })
            {
                return Results.BadRequest(new
                {
                    success = false,
                    errorCode = "SERIAL_PHOTOELECTRIC_RAW_TARGET_FORBIDDEN",
                    message = "客户端串口目标或测试参数不能授予硬件访问权限；请仅提交已保存的 CameraBindingId 与 expectedRevision。"
                });
            }

            var bindingId = (request.CameraBindingId ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(bindingId))
            {
                return Results.BadRequest(new
                {
                    success = false,
                    errorCode = "SERIAL_PHOTOELECTRIC_BINDING_REQUIRED",
                    message = "CameraBindingId is required."
                });
            }

            if (!request.ExpectedRevision.HasValue)
            {
                return AppConfigEndpointResults.ExpectedRevisionFailure();
            }

            var configRead = await configService.ReadAsync(context.RequestAborted);
            if (!configRead.IsHealthy || configRead.Config == null)
            {
                return AppConfigEndpointResults.ReadFailure(configRead);
            }

            var config = configRead.Config;
            if (config.Revision != request.ExpectedRevision.Value)
            {
                return Results.Json(new
                {
                    success = false,
                    errorCode = "SERIAL_PHOTOELECTRIC_BINDING_REVISION_STALE",
                    message = "串口光电测试绑定已被更新，请刷新配置后重试。",
                    expectedRevision = request.ExpectedRevision.Value,
                    actualRevision = config.Revision,
                    revision = config.Revision
                }, statusCode: StatusCodes.Status409Conflict);
            }

            var binding = (config.Cameras ?? [])
                .FirstOrDefault(candidate => candidate.Id.Equals(bindingId, StringComparison.OrdinalIgnoreCase));
            if (binding == null)
            {
                return Results.NotFound(new
                {
                    success = false,
                    errorCode = "SERIAL_PHOTOELECTRIC_BINDING_NOT_FOUND",
                    message = "CameraBindingId does not reference a saved camera binding."
                });
            }

            if (!binding.IsEnabled ||
                !binding.UsesSerialPhotoelectricTrigger() ||
                !Regex.IsMatch(
                    binding.SerialPhotoelectricPortName ?? string.Empty,
                    "^COM[0-9]+$",
                    RegexOptions.IgnoreCase) ||
                binding.SerialPhotoelectricBaudRate <= 0 ||
                binding.SerialPhotoelectricDebounceMs < CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricDebounceMs ||
                binding.SerialPhotoelectricDebounceMs > CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricDebounceMs ||
                binding.SerialPhotoelectricTimeoutMs < CameraSoftwareTriggerSourceExtensions.MinEnterPhotoelectricTimeoutMs ||
                binding.SerialPhotoelectricTimeoutMs > CameraSoftwareTriggerSourceExtensions.MaxEnterPhotoelectricTimeoutMs)
            {
                return Results.BadRequest(new
                {
                    success = false,
                    errorCode = "SERIAL_PHOTOELECTRIC_BINDING_INVALID",
                    message = "已保存的相机绑定未启用或不是有效的串口光电触发 profile。"
                });
            }

            try
            {
                var triggerOptions = binding.ToSerialPhotoelectricTriggerOptions() with
                {
                    AcceptPendingSignalsAfterUtc = DateTime.UtcNow
                };
                var result = await serialPhotoelectricTriggerInputService.WaitForSerialPhotoelectricAsync(
                    triggerOptions,
                    context.RequestAborted);

                return Results.Ok(new
                {
                    Message = "串口光电测试成功",
                    result.Source,
                    PortName = result.DeviceId,
                    result.TimestampUtc
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/trigger-input/learn-enter-device", async (
            TriggerDeviceLearnRequest request,
            [FromServices] ITriggerInputService triggerInputService,
            CancellationToken cancellationToken) =>
        {
            var timeoutMs = Math.Clamp(request.TimeoutMs <= 0 ? 10000 : request.TimeoutMs, 1000, 60000);
            try
            {
                var result = await triggerInputService.LearnEnterPhotoelectricDeviceAsync(
                    TimeSpan.FromMilliseconds(timeoutMs),
                    cancellationToken);
                return Results.Ok(result);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { Error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        return app;
    }
}

public class TriggerDeviceLearnRequest
{
    public int TimeoutMs { get; set; } = 10000;
}

public class SerialPhotoelectricTestRequest
{
    public string? CameraBindingId { get; set; }

    public long? ExpectedRevision { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnsupportedFields { get; set; }
}

public sealed record SerialPhotoelectricPortInfo(
    string PortName,
    string DisplayName,
    bool IsRecommended);
