using System.Text.Json;
using System.Threading.Channels;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Desktop.Hubs;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Desktop.Station;
using ClearVision.Product.Runtime.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Desktop.Endpoints;

public static class StationEndpoints
{
    private const int SseChannelCapacity = 1024;

    public static IEndpointRouteBuilder MapStationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stations", ([FromServices] StationRegistryService registry, HttpContext context) =>
        {
            var stations = registry.GetStations();
            return Results.Ok(IsStationAdmin(context)
                ? stations
                : stations.Select(StationMonitoringProjection.ToSafeStatus).ToList());
        });

        app.MapGet("/api/stations/summary", ([FromServices] StationRegistryService registry) =>
        {
            return Results.Ok(registry.GetSummary());
        });

        app.MapGet("/api/stations/results", (
            string? stationId,
            DateTimeOffset? from,
            DateTimeOffset? to,
            string? status,
            string? diagnosticCode,
            int? take,
            int? pageIndex,
            int? pageSize,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            try
            {
                var window = StationResultQueryBudget.Normalize(from, to, DateTimeOffset.UtcNow);
                var resolvedPageSize = take.HasValue
                    ? Math.Clamp(take.Value, 1, 500)
                    : Math.Clamp(pageSize.GetValueOrDefault(50), 1, 500);
                var resolvedPageIndex = Math.Max(0, pageIndex.GetValueOrDefault(0));
                var page = registry.GetResultsPage(
                    stationId,
                    window.FromUtc,
                    window.ToUtc,
                    status,
                    diagnosticCode,
                    resolvedPageIndex,
                    resolvedPageSize);
                return Results.Ok(IsStationAdmin(context)
                    ? page
                    : StationMonitoringProjection.ToSafeResultsPage(page));
            }
            catch (StationResultQueryBudgetException exception)
            {
                return StationBudgetViolation(exception);
            }
        });

        app.MapGet("/api/stations/{stationId}/results", (
            string stationId,
            int? take,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            var results = registry.GetRecentResults(stationId, Math.Clamp(take ?? 100, 1, 500));
            return Results.Ok(IsStationAdmin(context)
                ? results
                : results.Select(StationMonitoringProjection.ToSafeResult).ToList());
        });

        app.MapGet("/api/stations/{stationId}/health", (
            string stationId,
            int? take,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            var health = registry.GetRecentHealth(stationId, Math.Clamp(take ?? 100, 1, 500));
            return Results.Ok(IsStationAdmin(context)
                ? health
                : health.Select(item => StationMonitoringProjection.ToSafeHealth(item)).ToList());
        });

        app.MapGet("/api/stations/{stationId}/logs", (string stationId, int? take, [FromServices] StationRegistryService registry) =>
        {
            return Results.Ok(registry.GetRecentLogs(stationId, Math.Clamp(take ?? 100, 1, 500)));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/stations/{stationId}/commands", (string stationId, int? take, [FromServices] StationRegistryService registry) =>
        {
            return Results.Ok(registry.GetRecentCommands(stationId, Math.Clamp(take ?? 100, 1, 500)));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/stations/alarms", (
            string? stationId,
            bool? activeOnly,
            int? take,
            [FromServices] StationRegistryService registry) =>
        {
            return Results.Ok(registry.GetAlarms(stationId, activeOnly, Math.Clamp(take ?? 100, 1, 500)));
        });

        app.MapGet("/api/stations/{stationId}/alarms", (
            string stationId,
            bool? activeOnly,
            int? take,
            [FromServices] StationRegistryService registry) =>
        {
            return Results.Ok(registry.GetAlarms(stationId, activeOnly, Math.Clamp(take ?? 100, 1, 500)));
        });

        app.MapPost("/api/stations/{stationId}/alarms/{alarmId}/ack", (
            string stationId,
            string alarmId,
            [FromBody] StationAlarmAckDto? request,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var actor = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(actor))
            {
                return UnauthorizedSession();
            }

            var ackedBy = string.IsNullOrWhiteSpace(request?.AcknowledgedBy) ? actor : request!.AcknowledgedBy!.Trim();
            var acked = registry.AcknowledgeAlarm(stationId, alarmId, ackedBy, request?.Note);
            return acked == null
                ? ApiErrorResults.NotFound("AlarmNotFound", $"未找到工站 {stationId} 的告警 {alarmId}。")
                : Results.Ok(acked);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/stations/{stationId}/result-gaps", (
            string stationId,
            int? take,
            [FromServices] StationRegistryService registry) =>
        {
            return Results.Ok(registry.GetResultGaps(stationId, Math.Clamp(take ?? 100, 1, 500)));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapPost("/api/stations/{stationId}/result-gaps/{gapId}/ack", (
            string stationId,
            string gapId,
            [FromBody] StationResultGapAckDto? request,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var actor = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(actor))
            {
                return UnauthorizedSession();
            }

            var ackedBy = string.IsNullOrWhiteSpace(request?.AcknowledgedBy) ? actor : request!.AcknowledgedBy!.Trim();
            var acked = registry.AcknowledgeResultGap(stationId, gapId, ackedBy, request?.Note);
            return acked == null
                ? ApiErrorResults.NotFound("ResultGapNotFound", $"未找到工站 {stationId} 的结果缺口 {gapId}。")
                : Results.Ok(acked);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapPatch("/api/stations/{stationId}/identity", (
            string stationId,
            [FromBody] StationIdentityUpdateRequest request,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var issuedBy = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(issuedBy))
            {
                return UnauthorizedSession();
            }

            var updated = registry.UpdateIdentity(
                stationId,
                request,
                issuedBy,
                context.Connection.RemoteIpAddress?.ToString());
            NotifyStationIdentityUpdated(context, registry, stationId);
            return Results.Ok(updated);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/stations/audit", (string? stationId, int? take, [FromServices] StationCentralStore store) =>
        {
            return Results.Ok(store.GetAudits(stationId, Math.Clamp(take ?? 100, 1, 500)));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapPost("/api/stations/{stationId}/commands", (
            string stationId,
            [FromBody] StationCommandCreateRequest request,
            [FromServices] StationCentralStore store,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var issuedBy = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(issuedBy))
            {
                return UnauthorizedSession();
            }

            if (string.IsNullOrWhiteSpace(stationId))
            {
                return ApiErrorResults.BadRequest("StationIdRequired", "工站标识不能为空。");
            }

            if (!TryNormalizePayloadJson(request.PayloadJson, out var payloadJson, out var payloadError))
            {
                return ApiErrorResults.BadRequest(payloadError ?? "PayloadJsonInvalid", "指令负载 JSON 格式无效。");
            }

            if (request.CommandType == StationCommandType.DeployPackage &&
                !TryValidateDeployPackagePayloadUrl(payloadJson, out var urlError))
            {
                return ApiErrorResults.BadRequest(urlError, "下发运行包下载地址无效。");
            }

            var command = store.CreateCommand(
                stationId,
                request.CommandType,
                payloadJson,
                issuedBy,
                TimeSpan.FromSeconds(Math.Clamp(request.ExpiresInSeconds ?? 300, 30, 86_400)));
            registry.RecordCreatedCommand(command);
            NotifyStationCommandAvailable(context, registry, stationId, command.CommandId);
            return Results.Ok(command);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapPost("/api/stations/{stationId}/rollback", (
            string stationId,
            [FromServices] StationCentralStore commandStore,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var issuedBy = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(issuedBy))
            {
                return UnauthorizedSession();
            }

            if (string.IsNullOrWhiteSpace(stationId))
            {
                return ApiErrorResults.BadRequest("StationIdRequired", "工站标识不能为空。");
            }

            var command = commandStore.CreateCommand(
                stationId,
                StationCommandType.RollbackPackage,
                "{}",
                issuedBy,
                TimeSpan.FromMinutes(10));
            registry.RecordCreatedCommand(command);
            NotifyStationCommandAvailable(context, registry, stationId, command.CommandId);
            return Results.Ok(command);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapPost("/api/stations/{stationId}/deploy-package", (
            string stationId,
            [FromBody] StationDeployPackageRequest request,
            [FromServices] StationCentralStore commandStore,
            [FromServices] StationPackageStore packageStore,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var issuedBy = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(issuedBy))
            {
                return UnauthorizedSession();
            }

            if (string.IsNullOrWhiteSpace(stationId))
            {
                return ApiErrorResults.BadRequest("StationIdRequired", "工站标识不能为空。");
            }

            if (string.IsNullOrWhiteSpace(request.PackageId))
            {
                return ApiErrorResults.BadRequest("PackageIdRequired", "运行包标识不能为空。");
            }

            var package = packageStore.GetPackage(request.PackageId);
            if (package == null)
            {
                return ApiErrorResults.NotFound("PackageNotFound", $"未找到运行包 {request.PackageId}。");
            }

            if (package.PackageKind != StationPackageKind.Production)
            {
                return ApiErrorResults.BadRequest(
                    "ProductionPackageRequired",
                    "测试包不能通过正式部署入口下发，请使用“下发测试包”。");
            }

            var payload = System.Text.Json.JsonSerializer.Serialize(new
            {
                packageId = package.PackageId,
                packageName = package.PackageName,
                packageVersion = package.PackageVersion,
                sha256 = package.Sha256,
                downloadUrl = $"/api/station-packages/{Uri.EscapeDataString(package.PackageId)}/download"
            });
            var command = commandStore.CreateCommand(
                stationId,
                ClearVision.Product.Runtime.Abstractions.StationCommandType.DeployPackage,
                payload,
                issuedBy,
                TimeSpan.FromMinutes(30));
            registry.RecordCreatedCommand(command);
            NotifyStationCommandAvailable(context, registry, stationId, command.CommandId);
            return Results.Ok(command);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/station-packages", ([FromServices] StationPackageStore packageStore) =>
        {
            return Results.Ok(packageStore.GetPackages());
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapPost("/api/station-packages/test", async ([FromServices] StationPackageStore packageStore, HttpContext context, CancellationToken cancellationToken) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var issuedBy = GetAuthenticatedUserName(context);
            if (string.IsNullOrEmpty(issuedBy))
            {
                return UnauthorizedSession();
            }

            return Results.Ok(await packageStore.CreateTestPackageAsync(cancellationToken));
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/station-packages/{packageId}/download", (
            string packageId,
            [FromServices] StationPackageStore packageStore,
            HttpContext context) =>
        {
            if (!CanDownloadStationPackage(context))
            {
                return Results.Json(
                    ApiErrorResults.BuildPayload("StationPackageDownloadPermissionRequired", "无权限下载工站运行包。"),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (!packageStore.TryGetPackageFileForDownload(packageId, out var path))
            {
                return ApiErrorResults.NotFound("PackageNotFound", $"未找到运行包 {packageId}。");
            }

            return Results.File(path, "application/octet-stream", Path.GetFileName(path));
        });

        app.MapPost("/api/station-ingest/stations/{stationId}/diagnostics/logs", async (
            string stationId,
            string? commandId,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            var stationAuth = context.RequestServices.GetService<StationIngressAuthService>();
            string? reason = null;
            if (stationAuth == null || !stationAuth.TryAuthorize(context, out reason))
            {
                return Results.Json(
                    ApiErrorResults.BuildPayload("StationTokenUnauthorized", reason ?? "Unauthorized."),
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            var safeStationId = SanitizeDiagnosticsSegment(stationId);
            if (string.IsNullOrWhiteSpace(safeStationId))
            {
                return ApiErrorResults.BadRequest("InvalidStationId", "工站标识格式无效。");
            }

            const long maxBundleBytes = 32L * 1024L * 1024L;
            if (context.Request.ContentLength is > maxBundleBytes)
            {
                return Results.Json(
                    ApiErrorResults.BuildPayload("DiagnosticsBundleTooLarge", "诊断日志包超过大小限制。", new { maxBytes = maxBundleBytes }),
                    statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            var safeCommandId = SanitizeDiagnosticsSegment(commandId);
            if (string.IsNullOrWhiteSpace(safeCommandId))
            {
                safeCommandId = Guid.NewGuid().ToString("N");
            }

            var stationDir = Path.Combine(StationSettingsPaths.GetStudioStationDiagnosticsDirectory(), safeStationId);
            Directory.CreateDirectory(stationDir);
            var bundleName = $"collectlogs-{safeCommandId}.zip";
            var finalPath = Path.Combine(stationDir, bundleName);
            var tempPath = Path.Combine(stationDir, $".{bundleName}.{Guid.NewGuid():N}.tmp");

            try
            {
                long totalBytes = 0;
                var header = new byte[2];
                var headerBytesRead = 0;
                var buffer = new byte[81920];
                await using (var output = File.Create(tempPath))
                {
                    int read;
                    while ((read = await context.Request.Body.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        totalBytes += read;
                        if (totalBytes > maxBundleBytes)
                        {
                            output.Close();
                            TryDeleteFileSafe(tempPath);
                            return Results.Json(
                                ApiErrorResults.BuildPayload("DiagnosticsBundleTooLarge", "诊断日志包超过大小限制。", new { maxBytes = maxBundleBytes }),
                                statusCode: StatusCodes.Status413PayloadTooLarge);
                        }

                        if (headerBytesRead < 2)
                        {
                            var toCopy = Math.Min(2 - headerBytesRead, read);
                            Buffer.BlockCopy(buffer, 0, header, headerBytesRead, toCopy);
                            headerBytesRead += toCopy;
                        }

                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                }

                if (totalBytes < 4 || header[0] != (byte)'P' || header[1] != (byte)'K')
                {
                    TryDeleteFileSafe(tempPath);
                    return ApiErrorResults.BadRequest("InvalidDiagnosticsZipBundle", "诊断日志包必须是有效的 ZIP 压缩文件。");
                }

                File.Move(tempPath, finalPath, overwrite: true);
                TrimStationDiagnosticsBundles(stationDir, maxRetained: 10);

                var downloadUrl = $"/api/stations/{Uri.EscapeDataString(safeStationId)}/diagnostics/logs/{Uri.EscapeDataString(bundleName)}";
                return Results.Ok(new
                {
                    stationId = safeStationId,
                    bundleName,
                    sizeBytes = totalBytes,
                    downloadUrl
                });
            }
            catch
            {
                TryDeleteFileSafe(tempPath);
                throw;
            }
        });

        app.MapGet("/api/stations/{stationId}/diagnostics/logs/{bundleName}", (
            string stationId,
            string bundleName,
            HttpContext context) =>
        {
            if (!IsStationAdmin(context))
            {
                return ForbiddenStationAdmin();
            }

            var safeStationId = SanitizeDiagnosticsSegment(stationId);
            var safeBundleName = SanitizeDiagnosticsFileName(bundleName);
            if (string.IsNullOrWhiteSpace(safeStationId) || string.IsNullOrWhiteSpace(safeBundleName))
            {
                return ApiErrorResults.BadRequest("InvalidDiagnosticsPath", "诊断日志路径参数无效。");
            }

            var stationDir = Path.GetFullPath(Path.Combine(StationSettingsPaths.GetStudioStationDiagnosticsDirectory(), safeStationId));
            var targetPath = Path.GetFullPath(Path.Combine(stationDir, safeBundleName));
            var normalizedDir = stationDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!targetPath.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase) || !File.Exists(targetPath))
            {
                return ApiErrorResults.NotFound("DiagnosticsBundleNotFound", "未找到请求的诊断日志包。");
            }

            return Results.File(targetPath, "application/zip", safeBundleName);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.RequireStationAdmin);

        app.MapGet("/api/stations/statistics", (
            string? range,
            DateTimeOffset? from,
            DateTimeOffset? to,
            string? stationId,
            string? status,
            string? diagnosticCode,
            [FromServices] StationRegistryService registry) =>
        {
            try
            {
                var window = ResolveStatisticsWindow(range, from, to);
                return Results.Ok(registry.GetStatistics(window.FromUtc, window.ToUtc, stationId, status, diagnosticCode));
            }
            catch (StationResultQueryBudgetException exception)
            {
                return StationBudgetViolation(exception);
            }
        });

        app.MapGet("/api/stations/events", HandleSseEventsAsync);

        app.MapGet("/api/stations/{stationId}", (
            string stationId,
            [FromServices] StationRegistryService registry,
            HttpContext context) =>
        {
            var station = registry.GetStation(stationId);
            if (station is null)
            {
                return ApiErrorResults.NotFound("StationNotFound", $"未找到工站 {stationId}。");
            }

            return Results.Ok(IsStationAdmin(context)
                ? station
                : StationMonitoringProjection.ToSafeDetail(station));
        });

        return app;
    }

    private static async Task HandleSseEventsAsync(
        HttpContext context,
        StationRegistryService registry,
        CancellationToken cancellationToken)
    {
        var authService = context.RequestServices.GetService<IAuthService>();
        var token = AuthMiddleware.ExtractToken(context);
        var sessionCt = authService != null && !string.IsNullOrEmpty(token)
            ? authService.GetSessionCancellationToken(token)
            : CancellationToken.None;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionCt);
        var streamCt = linkedCts.Token;
        if (streamCt.IsCancellationRequested)
        {
            return;
        }

        context.Response.Headers.Append("Content-Type", "text/event-stream");
        context.Response.Headers.Append("Cache-Control", "no-cache");
        context.Response.Headers.Append("Connection", "keep-alive");
        context.Response.Headers.Append("X-Accel-Buffering", "no");
        await context.Response.StartAsync(streamCt);

        var includeSensitive = IsStationAdmin(context);
        var lastSequenceId = ParseLastEventId(context.Request);
        var replayWatermark = lastSequenceId;
        var channel = Channel.CreateBounded<StoredStationRegistryEvent>(new BoundedChannelOptions(SseChannelCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        using var subscription = registry.Subscribe(evt => channel.Writer.TryWrite(evt));
        using var cancellationRegistration = streamCt.Register(() => channel.Writer.TryComplete());

        var snapshot = registry.GetSseSnapshot();
        await context.Response.WriteSseMessageAsync(
            new SseMessage(
                null,
                "initialState",
                includeSensitive
                    ? snapshot
                    : StationMonitoringProjection.ToSafeSnapshot(snapshot)),
            streamCt);

        if (lastSequenceId > 0)
        {
            foreach (var storedEvent in registry.GetEventsAfter(lastSequenceId))
            {
                replayWatermark = Math.Max(replayWatermark, storedEvent.SequenceId);
                if (!StationMonitoringProjection.TryProjectEvent(
                        storedEvent,
                        includeSensitive,
                        out var projectedEvent))
                {
                    continue;
                }

                await context.Response.WriteSseMessageAsync(
                    new SseMessage(projectedEvent.SequenceId, projectedEvent.EventType, projectedEvent.Data),
                    streamCt);
            }
        }

        var heartbeatTask = SendHeartbeatsAsync(channel.Writer, authService, token, linkedCts, streamCt);

        try
        {
            await foreach (var evt in channel.Reader.ReadAllAsync(streamCt))
            {
                if (evt.EventType != "heartbeat" && evt.SequenceId <= replayWatermark)
                {
                    continue;
                }

                if (!StationMonitoringProjection.TryProjectEvent(
                        evt,
                        includeSensitive,
                        out var projectedEvent))
                {
                    continue;
                }

                await context.Response.WriteSseMessageAsync(
                    new SseMessage(projectedEvent.SequenceId, projectedEvent.EventType, projectedEvent.Data),
                    streamCt);
            }
        }
        catch (OperationCanceledException) when (streamCt.IsCancellationRequested)
        {
        }
        finally
        {
            channel.Writer.TryComplete();

            try
            {
                await heartbeatTask;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static long ParseLastEventId(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Last-Event-ID", out var lastEventIdHeader) &&
            long.TryParse(lastEventIdHeader.FirstOrDefault(), out var parsedId))
        {
            return parsedId;
        }

        if (long.TryParse(request.Query["lastEventId"].FirstOrDefault(), out var lastEventId))
        {
            return lastEventId;
        }

        return long.TryParse(request.Query["afterSequence"].FirstOrDefault(), out var afterSequence)
            ? afterSequence
            : 0;
    }

    private static async Task SendHeartbeatsAsync(
        ChannelWriter<StoredStationRegistryEvent> writer,
        IAuthService? authService,
        string? token,
        CancellationTokenSource linkedCts,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                if (authService != null && !string.IsNullOrEmpty(token) &&
                    await authService.GetSessionAsync(token) == null)
                {
                    linkedCts.Cancel();
                    break;
                }

                writer.TryWrite(new StoredStationRegistryEvent(0, "heartbeat", new { timestamp = DateTime.UtcNow }, DateTimeOffset.UtcNow));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private static StationResultWindow ResolveStatisticsWindow(
        string? range,
        DateTimeOffset? from,
        DateTimeOffset? to)
    {
        if (from.HasValue || to.HasValue)
        {
            return StationResultQueryBudget.Normalize(from, to, DateTimeOffset.UtcNow);
        }

        var now = DateTimeOffset.UtcNow;
        var todayLocal = DateTime.Today;
        var todayUtc = new DateTimeOffset(todayLocal).ToUniversalTime();
        var requestedWindow = string.Equals(range, "week", StringComparison.OrdinalIgnoreCase) switch
        {
            true => (now.AddDays(-7), now),
            _ when string.Equals(range, "month", StringComparison.OrdinalIgnoreCase) => (now.AddMonths(-1), now),
            _ when string.Equals(range, "all", StringComparison.OrdinalIgnoreCase) => (now.AddDays(-StationResultQueryBudget.DefaultWindowDays), now),
            _ => (todayUtc, now)
        };
        return StationResultQueryBudget.Normalize(requestedWindow.Item1, requestedWindow.Item2, now);
    }

    private static IResult ForbiddenStationAdmin() =>
        Results.Json(
            ApiErrorResults.BuildPayload("StationAdminRequired", "需要工站管理权限。"),
            statusCode: StatusCodes.Status403Forbidden);

    private static IResult UnauthorizedSession() =>
        Results.Json(
            ApiErrorResults.BuildPayload("InvalidUserSession", "当前登录会话无效。"),
            statusCode: StatusCodes.Status401Unauthorized);

    private static IResult StationBudgetViolation(StationResultQueryBudgetException exception) =>
        ApiErrorResults.BadRequest(
            exception.ErrorCode,
            exception.Message,
            new { maximumWindowDays = StationResultQueryBudget.MaximumWindowDays });

    private static bool TryValidateDeployPackagePayloadUrl(string payloadJson, out string error)
    {
        error = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return true;
            }

            string? downloadUrl = null;
            foreach (var prop in document.RootElement.EnumerateObject())
            {
                if (string.Equals(prop.Name, "downloadUrl", StringComparison.OrdinalIgnoreCase))
                {
                    downloadUrl = prop.Value.ValueKind == JsonValueKind.String
                        ? prop.Value.GetString()
                        : null;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                return true;
            }

            var trimmed = downloadUrl.Trim();
            if (trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith("\\\\", StringComparison.Ordinal))
            {
                error = "DeployPackageDownloadUrlInvalid";
                return false;
            }

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute))
            {
                if (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps)
                {
                    error = "DeployPackageDownloadUrlInvalid";
                    return false;
                }

                return true;
            }

            if (!trimmed.StartsWith("/", StringComparison.Ordinal))
            {
                error = "DeployPackageDownloadUrlInvalid";
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            error = "InvalidPayloadJson";
            return false;
        }
    }

    private static bool TryNormalizePayloadJson(string? payloadJson, out string normalizedPayloadJson, out string? error)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            normalizedPayloadJson = "{}";
            error = null;
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            normalizedPayloadJson = document.RootElement.GetRawText();
            error = null;
            return true;
        }
        catch (JsonException)
        {
            normalizedPayloadJson = "{}";
            error = "PayloadJsonInvalid";
            return false;
        }
    }

    private static bool IsStationAdmin(HttpContext context)
    {
        return ClearVisionPermissionPolicies.Authorize(
            context,
            ClearVisionPermissionPolicies.RequireStationAdmin,
            out _);
    }

    private static string SanitizeDiagnosticsSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\'))
        {
            return string.Empty;
        }

        var sanitized = new string(trimmed
            .Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_')
            .ToArray())
            .Trim('.');
        return sanitized.Length <= 128 ? sanitized : sanitized[..128];
    }

    private static string SanitizeDiagnosticsFileName(string? value)
    {
        var segment = SanitizeDiagnosticsSegment(value);
        if (string.IsNullOrWhiteSpace(segment) ||
            !segment.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return segment;
    }

    private static void TrimStationDiagnosticsBundles(string stationDir, int maxRetained)
    {
        try
        {
            foreach (var file in new DirectoryInfo(stationDir)
                         .EnumerateFiles("collectlogs-*.zip")
                         .OrderByDescending(f => f.LastWriteTimeUtc)
                         .Skip(Math.Max(1, maxRetained)))
            {
                TryDeleteFileSafe(file.FullName);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteFileSafe(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static bool CanDownloadStationPackage(HttpContext context)
    {
        if (IsStationAdmin(context))
        {
            return true;
        }

        var stationAuthService = context.RequestServices.GetService<StationIngressAuthService>();
        return stationAuthService?.TryAuthorize(context, out _) == true;
    }

    private static void NotifyStationIdentityUpdated(
        HttpContext context,
        StationRegistryService registry,
        string stationId)
    {
        if (!registry.TryGetConnectionId(stationId, out var connectionId) ||
            string.IsNullOrWhiteSpace(connectionId))
        {
            return;
        }

        var identity = registry.GetAuthoritativeIdentity(stationId);
        var hubContext = context.RequestServices.GetService<IHubContext<StationHub>>();
        if (identity == null || hubContext == null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await hubContext.Clients.Client(connectionId)
                    .SendAsync(StationHubClientEvents.IdentityUpdated, identity, CancellationToken.None);
            }
            catch
            {
            }
        });
    }

    private static void NotifyStationCommandAvailable(
        HttpContext context,
        StationRegistryService registry,
        string stationId,
        string commandId)
    {
        if (!registry.TryGetConnectionId(stationId, out var connectionId) ||
            string.IsNullOrWhiteSpace(connectionId))
        {
            return;
        }

        var hubContext = context.RequestServices.GetService<IHubContext<StationHub>>();
        if (hubContext == null)
        {
            return;
        }

        // Best-effort push wake-up so the Station polls immediately instead of waiting for the next heartbeat interval.
        _ = Task.Run(async () =>
        {
            try
            {
                await hubContext.Clients.Client(connectionId)
                    .SendAsync(StationHubClientEvents.CommandAvailable, commandId, CancellationToken.None);
            }
            catch
            {
                // Station still falls back to regular polling if the connection dropped mid-push.
            }
        });
    }

    private static string GetAuthenticatedUserName(HttpContext context)
    {
        var resolvedUserName = EndpointPermissionGuards.GetAuthenticatedUserName(context);
        if (!string.IsNullOrWhiteSpace(resolvedUserName))
        {
            return resolvedUserName;
        }

        if (context.Items.TryGetValue("CurrentUser", out var userObj))
        {
            var userName = userObj switch
            {
                ClearVision.Product.Application.Services.UserSession user => user.Username,
                ClearVision.Product.Desktop.Middleware.UserSession user => user.Username,
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(userName))
            {
                return userName.Trim();
            }
        }

        var principalName = context.User?.Identity?.Name;
        if (!string.IsNullOrWhiteSpace(principalName))
        {
            return principalName.Trim();
        }

        // 拒绝回退到 "Studio"，防止特权端点进行隐秘操作或审计绕过
        return string.Empty;
    }
}

public sealed class StationCommandCreateRequest
{
    public ClearVision.Product.Runtime.Abstractions.StationCommandType CommandType { get; set; } = ClearVision.Product.Runtime.Abstractions.StationCommandType.Ping;

    public string? PayloadJson { get; set; }

    public string? IssuedBy { get; set; }

    public int? ExpiresInSeconds { get; set; }
}

public sealed class StationDeployPackageRequest
{
    public string PackageId { get; set; } = string.Empty;

    public string? IssuedBy { get; set; }
}
