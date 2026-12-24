using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

/// <summary>
/// Single unified HTTP API for all communication profiles (PLC / Modbus / TCP / Serial)
/// plus live PLC connection testing and TCP online debug operations.
/// </summary>
public static class CommunicationProfileEndpoints
{
    public static IEndpointRouteBuilder MapCommunicationProfileEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/communication/profiles", async (
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var snapshot = await profileService.GetProfilesAsync(cancellationToken);
            if (!snapshot.IsHealthy)
            {
                return Results.Json(new
                {
                    success = false,
                    errorCode = snapshot.ErrorCode ?? "APP_CONFIG_UNAVAILABLE",
                    message = snapshot.ErrorMessage ?? "无法读取通讯 Profile 配置。",
                    revision = snapshot.Revision
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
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
            if (!request.ExpectedRevision.HasValue)
            {
                return AppConfigEndpointResults.ExpectedRevisionFailure();
            }

            var result = await profileService.SaveProfilesAsync(
                request.ExpectedRevision.Value,
                request.PlcProfiles ?? new List<PlcExecutionResourceProfile>(),
                request.TcpProfiles ?? new List<TcpCommunicationProfile>(),
                request.SerialProfiles ?? new List<SerialExecutionResourceProfile>(),
                cancellationToken);

            if (!result.IsSuccess)
            {
                if (string.Equals(result.ErrorCode, "APP_CONFIG_REVISION_CONFLICT", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Json(new
                    {
                        success = false,
                        errorCode = result.ErrorCode,
                        message = result.Message,
                        actualRevision = result.ActualRevision,
                        errors = result.Errors
                    }, statusCode: StatusCodes.Status409Conflict);
                }

                if (string.Equals(result.ErrorCode, "APP_CONFIG_VALIDATION_FAILED", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.Json(new
                    {
                        success = false,
                        errorCode = result.ErrorCode,
                        message = result.Message,
                        errors = result.Errors
                    }, statusCode: StatusCodes.Status422UnprocessableEntity);
                }

                return Results.Json(new
                {
                    success = false,
                    errorCode = result.ErrorCode ?? "APP_CONFIG_SAVE_FAILED",
                    message = result.Message,
                    errors = result.Errors
                }, statusCode: StatusCodes.Status503ServiceUnavailable);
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
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireAdmin);

        app.MapPost("/api/communication/plc/{profileId}/test", async (
            string profileId,
            ICommunicationProfileService profileService,
            CancellationToken cancellationToken) =>
        {
            var result = await profileService.TestPlcConnectionAsync(profileId, cancellationToken);
            return Results.Ok(new
            {
                success = result.Success,
                profileId = result.ProfileId,
                protocol = result.Protocol,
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

    private static IResult ToTcpOperationResult(TcpDeviceOperationResult result)
    {
        var body = new
        {
            success = result.Success,
            message = result.Message,
            status = result.Status,
            errors = result.Errors ?? Array.Empty<TcpCommunicationValidationIssue>()
        };

        return result.Success
            ? Results.Ok(body)
            : Results.Json(body, statusCode: StatusCodes.Status400BadRequest);
    }

    private static IResult ToTcpSendResult(TcpDeviceSendResult result)
    {
        var body = new
        {
            success = result.Success,
            message = result.Message,
            response = result.Response,
            bytesReceived = result.BytesReceived,
            status = result.Status,
            errors = result.Errors ?? Array.Empty<TcpCommunicationValidationIssue>()
        };

        return result.Success
            ? Results.Ok(body)
            : Results.Json(body, statusCode: StatusCodes.Status400BadRequest);
    }

    public sealed class CommunicationProfilesUpdateRequest
    {
        public long? ExpectedRevision { get; set; }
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
