using System.Text.Json;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Desktop.Services;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

/// <summary>
/// Single unified HTTP API for all communication profiles (PLC / Modbus / TCP / Serial)
/// plus live PLC/Serial connection testing, draft testing, serial discovery, and TCP online debug operations.
/// </summary>
public static class CommunicationProfileEndpoints
{
    private static readonly JsonSerializerOptions DraftJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public static IEndpointRouteBuilder MapCommunicationProfileEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/communication/profiles", async (
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var snapshot = await profileService.GetProfilesAsync(cancellationToken);
            if (!snapshot.IsHealthy)
            {
                return ApiErrorResults.ServiceUnavailable(
                    snapshot.ErrorCode ?? "APP_CONFIG_UNAVAILABLE",
                    snapshot.ErrorMessage ?? "无法读取通讯 Profile 配置。",
                    new { revision = snapshot.Revision });
            }

            return Results.Ok(new
            {
                success = true,
                revision = snapshot.Revision,
                plcProfiles = snapshot.PlcProfiles,
                tcpProfiles = snapshot.TcpProfiles,
                serialProfiles = snapshot.SerialProfiles
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapGet("/api/communication/profiles/options", async (
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var options = await profileService.GetSelectableOptionsAsync(cancellationToken);
            return Results.Ok(new
            {
                success = true,
                plcProfiles = options.PlcProfiles,
                tcpProfiles = options.TcpProfiles,
                serialProfiles = options.SerialProfiles
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPut("/api/communication/profiles", async (
            CommunicationProfilesUpdateRequest? request,
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            request ??= new CommunicationProfilesUpdateRequest();
            var expectedRevision = request.ExpectedPersistenceRevision ?? request.ExpectedRevision;
            if (!expectedRevision.HasValue)
            {
                return AppConfigEndpointResults.ExpectedRevisionFailure();
            }

            var result = await profileService.SaveProfilesAsync(
                expectedRevision.Value,
                request.PlcProfiles ?? new List<PlcExecutionResourceProfile>(),
                request.TcpProfiles ?? new List<TcpCommunicationProfile>(),
                request.SerialProfiles ?? new List<SerialExecutionResourceProfile>(),
                cancellationToken);

            if (!result.IsSuccess)
            {
                if (string.Equals(result.ErrorCode, "APP_CONFIG_REVISION_CONFLICT", StringComparison.OrdinalIgnoreCase))
                {
                    return ApiErrorResults.Conflict(
                        result.ErrorCode!,
                        result.Message,
                        new
                        {
                            actualRevision = result.ActualRevision,
                            revision = result.ActualRevision,
                            errors = result.Errors
                        });
                }

                if (string.Equals(result.ErrorCode, "APP_CONFIG_VALIDATION_FAILED", StringComparison.OrdinalIgnoreCase))
                {
                    return ApiErrorResults.Unprocessable(
                        result.ErrorCode!,
                        result.Message,
                        new { errors = result.Errors });
                }

                return ApiErrorResults.ServiceUnavailable(
                    result.ErrorCode ?? "APP_CONFIG_SAVE_FAILED",
                    result.Message,
                    new { errors = result.Errors });
            }

            return Results.Ok(new
            {
                success = true,
                noOp = result.IsNoOp,
                message = result.Message,
                revision = result.ActualRevision,
                plcProfiles = result.PlcProfiles,
                tcpProfiles = result.TcpProfiles,
                serialProfiles = result.SerialProfiles,
                errors = Array.Empty<AppConfigValidationError>()
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/plc/{profileId}/test", async (
            string profileId,
            HttpRequest httpRequest,
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var (hasDraft, draftProfile, parseError) = await TryReadOptionalBodyAsync<PlcExecutionResourceProfile>(httpRequest, cancellationToken);
            if (parseError != null)
            {
                return ApiErrorResults.BadRequest("PLC_DRAFT_INVALID_JSON", parseError);
            }

            if (profileService is CommunicationProfileService concreteService)
            {
                var detailed = await concreteService.TestPlcDetailedAsync(
                    profileId,
                    hasDraft ? draftProfile : null,
                    cancellationToken);
                return Results.Ok(new
                {
                    success = detailed.Success,
                    profileId = detailed.ProfileId,
                    protocol = detailed.Protocol,
                    message = detailed.Message,
                    durationMs = detailed.DurationMs,
                    verifiedProtocol = detailed.VerifiedProtocol,
                    warning = detailed.Warning
                });
            }

            var fallbackResult = await profileService.TestPlcConnectionAsync(profileId, cancellationToken);
            return Results.Ok(new
            {
                success = fallbackResult.Success,
                profileId = fallbackResult.ProfileId,
                protocol = fallbackResult.Protocol,
                message = fallbackResult.Message,
                durationMs = fallbackResult.DurationMs,
                verifiedProtocol = fallbackResult.Success,
                warning = (string?)null
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/plc/test-draft", async (
            HttpRequest httpRequest,
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var (hasDraft, draftProfile, parseError) = await TryReadOptionalBodyAsync<PlcExecutionResourceProfile>(httpRequest, cancellationToken);
            if (parseError != null)
            {
                return ApiErrorResults.BadRequest("PLC_DRAFT_INVALID_JSON", parseError);
            }

            if (!hasDraft || draftProfile == null)
            {
                return ApiErrorResults.BadRequest("PLC_DRAFT_REQUIRED", "请提供待测试的 PLC 配置草稿。");
            }

            if (profileService is not CommunicationProfileService concreteService)
            {
                return ApiErrorResults.ServiceUnavailable("PLC_DRAFT_TEST_UNAVAILABLE", "当前通讯服务不支持无状态 PLC 草稿测试。");
            }

            var detailed = await concreteService.TestPlcDraftAsync(draftProfile, cancellationToken);
            return Results.Ok(new
            {
                success = detailed.Success,
                profileId = detailed.ProfileId,
                protocol = detailed.Protocol,
                message = detailed.Message,
                durationMs = detailed.DurationMs,
                verifiedProtocol = detailed.VerifiedProtocol,
                warning = detailed.Warning
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapGet("/api/communication/serial/ports", () =>
        {
            var ports = SerialPhotoelectricPortDiscovery.DiscoverPorts();
            return Results.Ok(new { ports });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/serial/test-draft", async (
            HttpRequest httpRequest,
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var (hasDraft, draftProfile, parseError) = await TryReadOptionalBodyAsync<SerialExecutionResourceProfile>(httpRequest, cancellationToken);
            if (parseError != null)
            {
                return ApiErrorResults.BadRequest("SERIAL_DRAFT_INVALID_JSON", parseError);
            }

            if (!hasDraft || draftProfile == null)
            {
                return ApiErrorResults.BadRequest("SERIAL_DRAFT_REQUIRED", "请提供待测试的串口配置草稿。");
            }

            if (profileService is not CommunicationProfileService concreteService)
            {
                return ApiErrorResults.ServiceUnavailable("SERIAL_DRAFT_TEST_UNAVAILABLE", "当前通讯服务不支持无状态串口草稿测试。");
            }

            var result = await concreteService.TestSerialDraftAsync(draftProfile, cancellationToken);
            return Results.Ok(new
            {
                success = result.Success,
                profileId = result.ProfileId,
                portName = result.PortName,
                message = result.Message,
                durationMs = result.DurationMs
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        // TCP online debug & connection control endpoints (config persistence lives solely in PUT /api/communication/profiles).
        app.MapPost("/api/communication/tcp/{profileId}/connect", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var result = await tcpDeviceManager.ConnectAsync(profileId, cancellationToken);
            return ToTcpOperationResult(result);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/tcp/{profileId}/disconnect", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var result = await tcpDeviceManager.DisconnectAsync(profileId, cancellationToken);
            return ToTcpOperationResult(result);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/tcp/{profileId}/send", async (
            string profileId,
            TcpSendPayloadRequest? request,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var result = await tcpDeviceManager.SendAsync(
                profileId,
                new TcpDeviceSendRequest(
                    Payload: request?.Payload ?? string.Empty,
                    IsHex: request?.IsHex ?? false,
                    WaitResponse: request?.WaitResponse ?? true,
                    ResponseTimeoutMs: request?.ResponseTimeoutMs,
                    Operation: (request?.WaitResponse ?? true) ? "SendAndReceive" : "SendOnly"),
                cancellationToken);
            return ToTcpSendResult(result);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/tcp/{profileId}/server/start", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var result = await tcpDeviceManager.StartServerAsync(profileId, cancellationToken);
            return ToTcpOperationResult(result);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/tcp/{profileId}/server/stop", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var result = await tcpDeviceManager.StopServerAsync(profileId, cancellationToken);
            return ToTcpOperationResult(result);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapGet("/api/communication/tcp/{profileId}/status", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var status = await tcpDeviceManager.GetStatusAsync(profileId, cancellationToken);
            return Results.Ok(status);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapGet("/api/communication/tcp/{profileId}/frames", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            var frames = await tcpDeviceManager.GetFramesAsync(profileId, cancellationToken);
            return Results.Ok(new { frames });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        app.MapPost("/api/communication/tcp/{profileId}/frames/clear", async (
            string profileId,
            ITcpDeviceManager tcpDeviceManager,
            CancellationToken cancellationToken) =>
        {
            await tcpDeviceManager.ClearFramesAsync(profileId, cancellationToken);
            return Results.Ok(new { success = true });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanOperateHardware);

        return app;
    }

    private static async Task<(bool HasBody, T? Value, string? ParseError)> TryReadOptionalBodyAsync<T>(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (request.ContentLength == 0)
        {
            return (false, default, null);
        }

        using var reader = new StreamReader(request.Body, leaveOpen: true);
        var rawBody = await reader.ReadToEndAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return (false, default, null);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<T>(rawBody, DraftJsonOptions);
            return (parsed != null, parsed, null);
        }
        catch (JsonException ex)
        {
            return (false, default, $"请求 JSON 格式无效：{ex.Message}");
        }
    }

    private static IResult ToTcpOperationResult(TcpDeviceOperationResult result)
    {
        if (result.Success)
        {
            return Results.Ok(new
            {
                success = true,
                message = result.Message,
                status = result.Status,
                errors = result.Errors ?? Array.Empty<TcpCommunicationValidationIssue>()
            });
        }

        return ApiErrorResults.BadRequest(
            "TCP_OPERATION_FAILED",
            result.Message,
            new
            {
                status = result.Status,
                errors = result.Errors ?? Array.Empty<TcpCommunicationValidationIssue>()
            });
    }

    private static IResult ToTcpSendResult(TcpDeviceSendResult result)
    {
        if (result.Success)
        {
            return Results.Ok(new
            {
                success = true,
                message = result.Message,
                response = result.Response,
                bytesReceived = result.BytesReceived,
                status = result.Status,
                errors = result.Errors ?? Array.Empty<TcpCommunicationValidationIssue>()
            });
        }

        return ApiErrorResults.BadRequest(
            "TCP_SEND_FAILED",
            result.Message,
            new
            {
                response = result.Response,
                bytesReceived = result.BytesReceived,
                status = result.Status,
                errors = result.Errors ?? Array.Empty<TcpCommunicationValidationIssue>()
            });
    }

    public sealed class CommunicationProfilesUpdateRequest
    {
        public long? ExpectedRevision { get; set; }
        public long? ExpectedPersistenceRevision { get; set; }
        public List<PlcExecutionResourceProfile>? PlcProfiles { get; set; }
        public List<TcpCommunicationProfile>? TcpProfiles { get; set; }
        public List<SerialExecutionResourceProfile>? SerialProfiles { get; set; }
    }

    public sealed class TcpSendPayloadRequest
    {
        public string Payload { get; set; } = string.Empty;
        public bool IsHex { get; set; }
        public bool WaitResponse { get; set; } = true;
        public int? ResponseTimeoutMs { get; set; }
    }
}
