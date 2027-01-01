using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Inspection;
using ClearVision.Product.Desktop.Middleware;
using ClearVision.Product.Infrastructure.Events;
using ClearVision.Product.Infrastructure.Logging;
using ClearVision.Product.Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ClearVision.Product.Desktop.Endpoints;

public static class InspectionEventEndpoints
{
    private const int DefaultSseChannelCapacity = 512;

    private static long _sseDroppedMessageCount;
    private static long _sseReplayedMessageCount;

    private static readonly JsonSerializerOptions SseJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters =
        {
            new JsonStringEnumConverter(allowIntegerValues: true)
        }
    };

    public static IEndpointRouteBuilder MapInspectionEventEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/inspection/realtime/{projectId:guid}/state", (
            Guid projectId,
            IInspectionRuntimeCoordinator coordinator) =>
            Results.Ok(ToRuntimeStateDto(projectId, coordinator.GetState(projectId) ?? coordinator.GetLastTerminalState(projectId))))
            .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);
        app.MapGet("/api/inspection/realtime/{projectId:guid}/events", HandleSseEventsAsync)
            .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);
        app.MapGet("/api/inspection/realtime/diagnostics", () => Results.Ok(new
        {
            droppedMessages = Volatile.Read(ref _sseDroppedMessageCount),
            replayedMessages = Volatile.Read(ref _sseReplayedMessageCount),
            channelCapacity = ResolveSseChannelCapacity()
        }))
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/diagnostics/health", (HttpContext context) =>
        {
            var coordinator = context.RequestServices.GetService<IInspectionRuntimeCoordinator>();
            var imagePersistence = context.RequestServices.GetService<IInspectionImagePersistenceService>();
            var resultWriter = context.RequestServices.GetService<IInspectionResultChannelWriter>();
            var queueSnapshot = (imagePersistence as QueuedInspectionImagePersistenceService)?.GetStorageHealthSnapshot();

            return Results.Ok(new
            {
                autoRun = coordinator?.GetAutoRunStatus(),
                activeSessions = coordinator?.GetActiveSessions() ?? Array.Empty<RuntimeState>(),
                storage = new
                {
                    diskHealth = imagePersistence?.GetStorageHealth(),
                    queue = queueSnapshot
                },
                spool = (resultWriter as InspectionResultBackgroundService)?.GetSpoolHealth(),
                sse = new
                {
                    droppedMessages = Volatile.Read(ref _sseDroppedMessageCount),
                    replayedMessages = Volatile.Read(ref _sseReplayedMessageCount),
                    channelCapacity = ResolveSseChannelCapacity()
                },
                timestampUtc = DateTimeOffset.UtcNow
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        app.MapGet("/api/inspection/diagnostics/logs/recent", (
            string? level,
            int? maxLines,
            bool? download) =>
        {
            var boundedLines = Math.Clamp(maxLines ?? 200, 1, 1000);
            var normalizedLevel = string.IsNullOrWhiteSpace(level) ? "Error" : level.Trim();
            var logsDirectory = SerilogConfiguration.GetLogsDirectoryPath();
            var (files, lines) = ReadRecentLogLines(logsDirectory, normalizedLevel, boundedLines);

            if (download == true)
            {
                var content = string.Join(Environment.NewLine, lines);
                var bytes = Encoding.UTF8.GetBytes(content);
                var fileName = $"clearvision-logs-{DateTime.UtcNow:yyyyMMdd-HHmmss}.txt";
                return Results.File(bytes, "text/plain; charset=utf-8", fileName);
            }

            return Results.Ok(new
            {
                logsDirectory,
                level = normalizedLevel,
                files,
                lineCount = lines.Count,
                lines
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanReadInspectionResults);

        return app;
    }

    private static object ToRuntimeStateDto(Guid projectId, RuntimeState? state)
    {
        if (state is null)
        {
            return new
            {
                ProjectId = projectId,
                Status = "Idle",
                IsBusy = false,
                SessionId = (Guid?)null,
                StartedAt = (DateTime?)null,
                StoppedAt = (DateTime?)null,
                ErrorMessage = (string?)null,
                StopReasonCode = (string?)null,
                StopReasonMessage = (string?)null,
                RecoveryAction = (string?)null,
                ConsecutiveNgCount = 0,
                MissingMaterialElapsedSeconds = (double?)null,
                ProtectionStopOutputStatus = (string?)null,
                ProtectionStopOutputMessage = (string?)null,
                AutoRunLastMessage = (string?)null
            };
        }

        var isBusy = state.Status is RuntimeStatus.Starting or RuntimeStatus.Running or RuntimeStatus.Stopping;
        return new
        {
            state.ProjectId,
            Status = state.Status.ToString(),
            IsBusy = isBusy,
            SessionId = (Guid?)state.SessionId,
            state.StartedAt,
            state.StoppedAt,
            state.ErrorMessage,
            state.StopReasonCode,
            state.StopReasonMessage,
            state.RecoveryAction,
            state.ConsecutiveNgCount,
            state.MissingMaterialElapsedSeconds,
            state.ProtectionStopOutputStatus,
            state.ProtectionStopOutputMessage,
            state.AutoRunLastMessage
        };
    }

    private static (IReadOnlyList<string> Files, IReadOnlyList<string> Lines) ReadRecentLogLines(
        string logsDirectory,
        string level,
        int maxLines)
    {
        if (!Directory.Exists(logsDirectory))
        {
            return (Array.Empty<string>(), Array.Empty<string>());
        }

        var searchPattern = string.Equals(level, "Error", StringComparison.OrdinalIgnoreCase)
            ? "errors-*.txt"
            : "log-*.txt";
        var candidates = Directory.EnumerateFiles(logsDirectory, searchPattern, SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (candidates.Count == 0 && searchPattern == "errors-*.txt")
        {
            candidates = Directory.EnumerateFiles(logsDirectory, "log-*.txt", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var collectedLines = new List<string>();
        var readFiles = new List<string>();

        foreach (var file in candidates.Take(3))
        {
            readFiles.Add(file.Name);
            var fileLines = ReadTailLinesShared(file.FullName, maxLines - collectedLines.Count);
            if (fileLines.Count > 0)
            {
                collectedLines.InsertRange(0, fileLines);
            }

            if (collectedLines.Count >= maxLines)
            {
                break;
            }
        }

        if (collectedLines.Count > maxLines)
        {
            collectedLines = collectedLines.Skip(collectedLines.Count - maxLines).ToList();
        }

        return (readFiles, collectedLines);
    }

    private static List<string> ReadTailLinesShared(string filePath, int maxLines)
    {
        if (maxLines <= 0)
        {
            return [];
        }

        var queue = new Queue<string>(maxLines);
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                if (queue.Count == maxLines)
                {
                    queue.Dequeue();
                }

                queue.Enqueue(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return queue.ToList();
    }

    private static async Task HandleSseEventsAsync(
        Guid projectId,
        HttpContext context,
        IInspectionEventBus eventBus,
        IEventStore eventStore,
        IInspectionRuntimeCoordinator coordinator,
        CancellationToken ct)
    {
        var authService = context.RequestServices.GetService<IAuthService>();
        var token = AuthMiddleware.ExtractToken(context);
        var sessionCt = authService != null && !string.IsNullOrEmpty(token)
            ? authService.GetSessionCancellationToken(token)
            : CancellationToken.None;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, sessionCt);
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

        var lastSequenceId = ParseLastEventId(context.Request);
        var currentState = coordinator.GetState(projectId) ?? coordinator.GetLastTerminalState(projectId);
        var replayWatermark = lastSequenceId;

        var channel = Channel.CreateBounded<SseMessage>(new BoundedChannelOptions(ResolveSseChannelCapacity())
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite
        });

        using var subscription = eventBus.SubscribeInterface<IInspectionEvent>((evt, _) =>
        {
            if (evt.ProjectId != projectId)
            {
                return Task.CompletedTask;
            }

            long? sequenceId = eventStore.TryGetSequenceId(projectId, evt, out var storedSequenceId)
                ? storedSequenceId
                : null;
            foreach (var mappedEvent in InspectionRealtimeEventMapper.Map(evt))
            {
                if (!channel.Writer.TryWrite(new SseMessage(sequenceId, mappedEvent.EventType, mappedEvent.Payload)))
                {
                    Interlocked.Increment(ref _sseDroppedMessageCount);
                }
            }
            return Task.CompletedTask;
        });

        if (currentState is not null)
        {
            foreach (var snapshot in InspectionRealtimeEventMapper.CreateSnapshot(currentState))
            {
                await context.Response.WriteSseMessageAsync(
                    new SseMessage(
                        null,
                        snapshot.EventType,
                        snapshot.Payload),
                    streamCt);
            }
        }

        if (lastSequenceId > 0)
        {
            foreach (var storedEvent in eventStore.GetEventsAfter(projectId, lastSequenceId))
            {
                replayWatermark = Math.Max(replayWatermark, storedEvent.SequenceId);
                foreach (var mappedEvent in InspectionRealtimeEventMapper.Map(storedEvent.Event))
                {
                    Interlocked.Increment(ref _sseReplayedMessageCount);
                    await context.Response.WriteSseMessageAsync(
                        new SseMessage(
                            storedEvent.SequenceId,
                            mappedEvent.EventType,
                            mappedEvent.Payload),
                        streamCt);
                }
            }
        }

        using var channelRegistration = streamCt.Register(() => channel.Writer.TryComplete());
        var heartbeatTask = SendHeartbeatsAsync(channel.Writer, authService, token, linkedCts, streamCt);

        try
        {
            await foreach (var message in channel.Reader.ReadAllAsync(streamCt))
            {
                if (message.SequenceId.HasValue && message.SequenceId.Value <= replayWatermark)
                {
                    continue;
                }

                await context.Response.WriteSseMessageAsync(message, streamCt);
            }
        }
        catch (OperationCanceledException) when (streamCt.IsCancellationRequested)
        {
            // Client disconnected or session revoked.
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
                // Ignore cancellation during shutdown.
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

    private static int ResolveSseChannelCapacity()
    {
        return int.TryParse(Environment.GetEnvironmentVariable("CV_INSPECTION_SSE_CHANNEL_CAPACITY"), out var configured)
            ? Math.Clamp(configured, 1, 10_000)
            : DefaultSseChannelCapacity;
    }

    private static async Task SendHeartbeatsAsync(
        ChannelWriter<SseMessage> writer,
        IAuthService? authService,
        string? token,
        CancellationTokenSource linkedCts,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                if (authService != null && !string.IsNullOrEmpty(token) &&
                    await authService.GetSessionAsync(token) == null)
                {
                    linkedCts.Cancel();
                    break;
                }

                writer.TryWrite(new SseMessage(null, "heartbeat", new { timestamp = DateTime.UtcNow }));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public static async Task WriteSseMessageAsync(this HttpResponse response, SseMessage message, CancellationToken ct)
    {
        if (message.EventType == "heartbeat")
        {
            await response.WriteAsync(":keepalive\n\n", ct);
            await response.Body.FlushAsync(ct);
            return;
        }

        var json = JsonSerializer.Serialize(
            message.Data,
            SseJsonOptions);

        if (message.SequenceId.HasValue)
        {
            await response.WriteAsync($"id: {message.SequenceId.Value}\n", ct);
        }

        await response.WriteAsync($"event: {message.EventType}\n", ct);
        await response.WriteAsync($"data: {json}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }
}

public sealed record SseMessage(long? SequenceId, string EventType, object Data);
