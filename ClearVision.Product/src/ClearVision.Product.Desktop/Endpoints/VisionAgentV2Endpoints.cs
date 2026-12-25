using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Infrastructure.AI.AgentV2;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Desktop.Endpoints;

/// <summary>
/// 阶段 2 桌面端新 Vision Agent 旁路端点（/api/ai-v2/*）：
/// 零侵入旧 /api/ai/* 与旧审批流，提供模型列表、会话创建、选图上传、真 SSE 流式对话、取消与结果图拉取。
/// </summary>
public static class VisionAgentV2Endpoints
{
    private static readonly JsonSerializerOptions SseJsonOptions = CreateSseJsonOptions();

    private static JsonSerializerOptions CreateSseJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };
        // 严禁输出非 RFC 8259 的裸 NaN/Infinity（会导致浏览器 JSON.parse 失败丢弃整条 done 事件），
        // 改为统一序列化为合法 JSON 字符串（"NaN"/"Infinity"/"-Infinity"）以兼顾零崩溃与前端兼容。
        options.Converters.Add(new SanitizingDoubleJsonConverter());
        options.Converters.Add(new SanitizingSingleJsonConverter());
        return options;
    }

    private sealed class SanitizingDoubleJsonConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (double.IsFinite(value))
                writer.WriteNumberValue(value);
            else
                writer.WriteStringValue(double.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity");
        }
    }

    private sealed class SanitizingSingleJsonConverter : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetSingle();

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options)
        {
            if (float.IsFinite(value))
                writer.WriteNumberValue(value);
            else
                writer.WriteStringValue(float.IsNaN(value) ? "NaN" : value > 0 ? "Infinity" : "-Infinity");
        }
    }

    public static IEndpointRouteBuilder MapVisionAgentV2Endpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai-v2");
        const int MaxUploadBytes = 25 * 1024 * 1024;

        group.MapGet("/models", (AgentV2SessionManager manager) =>
        {
            return Results.Ok(new { models = manager.ListAvailableModels() });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/sessions", (CreateSessionRequest? req, HttpContext httpContext, AgentV2SessionManager manager) =>
        {
            try
            {
                var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
                var managed = manager.CreateSession(
                    req?.CurrentFlow,
                    req?.SampleImagePath,
                    req?.ProjectId,
                    req?.CanvasFlowHash,
                    ownerUserId);
                return Results.Ok(new
                {
                    sessionId = managed.State.SessionId,
                    projectId = managed.State.BoundProjectId,
                    hasFlow = managed.State.CurrentFlow != null,
                    operatorCount = managed.State.CurrentFlow?.Operators.Count ?? 0
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/sessions/{sessionId}/attachments", async (
            string sessionId,
            HttpContext httpContext,
            AgentV2SessionManager manager,
            CancellationToken ct) =>
        {
            // 允许最多 36MB 请求体以容纳 25MB 合法图像经过 Base64 编码后的约 34MB JSON 载荷，防止被 Kestrel 30MB 默认上限击穿成 500
            var bodySizeFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodySizeFeature is { IsReadOnly: false })
            {
                bodySizeFeature.MaxRequestBodySize = 36L * 1024 * 1024;
            }

            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            var managed = manager.GetSession(sessionId, ownerUserId);
            if (managed == null)
            {
                return Results.NotFound(new { error = "会话不存在或已过期，请新建会话。" });
            }

            try
            {
                AgentV2ImageArtifact artifact;
                if (httpContext.Request.HasFormContentType)
                {
                    var form = await httpContext.Request.ReadFormAsync(ct);
                    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
                    if (file == null || file.Length == 0)
                    {
                        return Results.BadRequest(new { error = "未接收到图像文件。" });
                    }

                    if (file.Length > MaxUploadBytes)
                    {
                        return Results.BadRequest(new { error = "图像文件超过 25MB 上限。" });
                    }

                    await using var ms = new MemoryStream();
                    await file.CopyToAsync(ms, ct);
                    var hasFormProjectId = form.ContainsKey("projectId");
                    var formProjectId = hasFormProjectId ? form["projectId"].ToString() : null;
                    artifact = await manager.SaveUploadedImageBytesAsync(
                        managed,
                        ms.ToArray(),
                        file.FileName,
                        ct,
                        projectId: formProjectId,
                        hasExplicitProject: hasFormProjectId);
                }
                else
                {
                    var body = await httpContext.Request.ReadFromJsonAsync<AttachImageRequest>(ct);
                    if (body == null)
                    {
                        return Results.BadRequest(new { error = "请求体为空。" });
                    }

                    var hasExplicitProject = body.ProjectId != null;
                    if (!string.IsNullOrWhiteSpace(body.FilePath))
                    {
                        artifact = manager.RegisterImageFile(
                            managed,
                            body.FilePath,
                            body.FileName,
                            projectId: body.ProjectId,
                            hasExplicitProject: hasExplicitProject);
                    }
                    else if (!string.IsNullOrWhiteSpace(body.DataBase64))
                    {
                        var maxBase64Chars = (MaxUploadBytes / 3 + 2) * 4;
                        // 先校验含前缀总长度，防止超长逗号前缀绕过预检进入解码
                        if (body.DataBase64.Length > maxBase64Chars + 128)
                        {
                            return Results.BadRequest(new { error = "图像文件超过 25MB 上限。" });
                        }

                        var rawBase64 = body.DataBase64;
                        var commaIdx = rawBase64.IndexOf(',');
                        if (commaIdx >= 0)
                        {
                            rawBase64 = rawBase64[(commaIdx + 1)..];
                        }

                        if (rawBase64.Length > maxBase64Chars)
                        {
                            return Results.BadRequest(new { error = "图像文件超过 25MB 上限。" });
                        }

                        byte[] bytes;
                        try
                        {
                            bytes = Convert.FromBase64String(rawBase64);
                        }
                        catch (FormatException)
                        {
                            return Results.BadRequest(new { error = "Base64 图像格式无效。" });
                        }

                        if (bytes.Length > MaxUploadBytes)
                        {
                            return Results.BadRequest(new { error = "图像文件超过 25MB 上限。" });
                        }

                        artifact = await manager.SaveUploadedImageBytesAsync(
                            managed,
                            bytes,
                            body.FileName ?? "paste.png",
                            ct,
                            projectId: body.ProjectId,
                            hasExplicitProject: hasExplicitProject);
                    }
                    else
                    {
                        return Results.BadRequest(new { error = "请提供 filePath、dataBase64 或 multipart 文件。" });
                    }
                }

                return Results.Ok(new
                {
                    imageId = artifact.ImageId,
                    fileName = artifact.NodeName,
                    width = artifact.Width,
                    height = artifact.Height,
                    role = artifact.Role.ToString(),
                    imageUrl = $"/api/ai-v2/sessions/{sessionId}/images/{artifact.ImageId}"
                });
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FileNotFoundException or DirectoryNotFoundException or JsonException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                var logger = httpContext.RequestServices
                    .GetService<ILoggerFactory>()
                    ?.CreateLogger("ClearVision.Product.Desktop.VisionAgentV2Endpoints");
                logger?.LogError(ex, "[VisionAgentV2] Attachment upload failed. TraceId={TraceId}", httpContext.TraceIdentifier);
                return Results.Json(
                    new
                    {
                        code = "ATTACHMENT_UPLOAD_FAILED",
                        message = "附件处理失败，请查看服务端日志。",
                        traceId = httpContext.TraceIdentifier
                    },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapDelete("/sessions/{sessionId}/attachments/{imageId}", (
            string sessionId,
            string imageId,
            HttpContext httpContext,
            AgentV2SessionManager manager) =>
        {
            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            var managed = manager.GetSession(sessionId, ownerUserId);
            if (managed == null)
            {
                return Results.NotFound(new { error = "会话不存在或已过期。" });
            }

            var removed = manager.RemoveSampleImage(managed, imageId);
            var availableSampleImageIds = managed.State
                .ListSampleImages()
                .Select(img => img.ImageId)
                .ToList();

            return Results.Ok(new
            {
                removed,
                defaultSampleImageId = managed.State.DefaultSampleImageId,
                availableSampleImageIds
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/sessions/{sessionId}/chat/stream", async (
            string sessionId,
            ChatTurnRequest req,
            HttpContext httpContext,
            AgentV2SessionManager manager,
            CancellationToken ct) =>
        {
            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            var managed = manager.GetSession(sessionId, ownerUserId);
            if (managed == null)
            {
                httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
                await httpContext.Response.WriteAsJsonAsync(new { error = "会话不存在或已过期。" }, ct);
                return;
            }

            if (string.IsNullOrWhiteSpace(req.Message))
            {
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                await httpContext.Response.WriteAsJsonAsync(new { error = "消息内容不能为空。" }, ct);
                return;
            }

            if (req.Message.Length > 64 * 1024)
            {
                httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
                await httpContext.Response.WriteAsJsonAsync(new { error = "单条消息内容超过 64KB 上限，请精简后再发送。" }, ct);
                return;
            }

            httpContext.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-cache, no-store";
            httpContext.Response.Headers["X-Accel-Buffering"] = "no";

            // 立即刷出初始 SSE 注释帧，确保慢模型首字思考前即完成响应头握手，防止代理/浏览器连接超时
            await httpContext.Response.WriteAsync(": stream-open\n\n", ct);
            await httpContext.Response.Body.FlushAsync(ct);

            try
            {
                await foreach (var ev in manager.StreamTurnAsync(
                    managed,
                    req.Message.Trim(),
                    req.ImageId,
                    req.CurrentFlow,
                    req.ProjectId,
                    req.CanvasFlowHash,
                    req.ModelId,
                    maxToolIterations: AgentV2ChatClientFactory.DefaultMaxToolIterations,
                    requestAborted: ct,
                    clientTurnId: req.ClientTurnId,
                    imageIds: req.ImageIds))
                {
                    if (string.Equals(ev.Kind, "heartbeat", StringComparison.Ordinal))
                    {
                        await httpContext.Response.WriteAsync(": ping\n\n", ct);
                        await httpContext.Response.Body.FlushAsync(ct);
                        continue;
                    }

                    var payload = BuildSseEventPayload(sessionId, ev);
                    var json = JsonSerializer.Serialize(payload, SseJsonOptions);
                    await httpContext.Response.WriteAsync($"event: {ev.Kind}\ndata: {json}\n\n", ct);
                    await httpContext.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 客户端断开或主动取消，StreamTurnAsync 的 finally 已负责取消并回收后台任务
            }
            catch (Exception ex)
            {
                var logger = httpContext.RequestServices
                    .GetService<ILoggerFactory>()
                    ?.CreateLogger("ClearVision.Product.Desktop.VisionAgentV2Endpoints");
                logger?.LogError(ex, "[VisionAgentV2] SSE stream write/serialization failed. SessionId={SessionId}", sessionId);
                if (!ct.IsCancellationRequested)
                {
                    var errJson = JsonSerializer.Serialize(
                        new { kind = "error", message = $"服务端流式推送异常: {ex.Message}" },
                        SseJsonOptions);
                    await httpContext.Response.WriteAsync($"event: error\ndata: {errJson}\n\n", CancellationToken.None);
                    await httpContext.Response.Body.FlushAsync(CancellationToken.None);
                }
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/sessions/{sessionId}/cancel", async (string sessionId, HttpContext httpContext, AgentV2SessionManager manager, CancellationToken ct) =>
        {
            CancelTurnRequest? req = null;
            if (httpContext.Request.ContentLength is > 0 || httpContext.Request.HasJsonContentType())
            {
                try
                {
                    req = await httpContext.Request.ReadFromJsonAsync<CancelTurnRequest>(ct);
                }
                catch (JsonException)
                {
                    req = null;
                }
            }

            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            var cancelled = manager.CancelActiveTurn(sessionId, ownerUserId, req?.ClientTurnId);
            return Results.Ok(new { cancelled });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/sessions/{sessionId}/bind-sample-image", async (
            string sessionId,
            BindSampleImageRequest? req,
            HttpContext httpContext,
            AgentV2SessionManager manager,
            CancellationToken ct) =>
        {
            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            var managed = manager.GetSession(sessionId, ownerUserId);
            if (managed == null)
            {
                return Results.NotFound(new { error = "会话不存在或已过期。" });
            }

            var (bound, filePath, source, artifact, error) = await manager.BindSampleImageForApplyAsync(
                managed,
                req?.ProjectId,
                req?.ImageId,
                ct);

            return Results.Ok(new
            {
                bound,
                filePath,
                source,
                imageId = artifact?.ImageId,
                fileName = artifact?.NodeName,
                error
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapPost("/sessions/{sessionId}/applied", async (
            string sessionId,
            MarkAppliedRequest? req,
            HttpContext httpContext,
            AgentV2SessionManager manager,
            CancellationToken ct) =>
        {
            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            var managed = manager.GetSession(sessionId, ownerUserId);
            if (managed == null)
            {
                return Results.NotFound(new { error = "会话不存在或已过期。" });
            }

            var synced = await manager.MarkFlowAppliedAsync(
                managed,
                req?.ProjectId,
                req?.CanvasFlowHash,
                req?.AppliedFlow,
                req?.ExpectedTurnSequence,
                ct);
            return Results.Ok(new
            {
                ok = true,
                synced,
                projectId = managed.State.BoundProjectId,
                hasUnappliedDraft = managed.State.HasUnappliedDraft
            });
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        group.MapGet("/sessions/{sessionId}/images/{imageId}", (
            string sessionId,
            string imageId,
            HttpContext httpContext,
            AgentV2SessionManager manager) =>
        {
            var ownerUserId = ResolveCurrentOwnerUserId(httpContext);
            if (!manager.TryGetImageArtifact(sessionId, imageId, out var artifact, ownerUserId) || artifact == null)
            {
                return Results.NotFound(new { error = "图像不存在或会话已清理。" });
            }

            var ext = Path.GetExtension(artifact.FilePath).ToLowerInvariant();
            var contentType = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".bmp" => "image/bmp",
                ".webp" => "image/webp",
                ".tif" or ".tiff" => "image/tiff",
                ".gif" => "image/gif",
                ".png" => "image/png",
                _ => "application/octet-stream"
            };

            httpContext.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.File(artifact.FilePath, contentType);
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        return app;
    }

    private static string? ResolveCurrentOwnerUserId(HttpContext context)
    {
        return EndpointPermissionGuards.TryGetAuthenticatedSession(context, out var userId, out _, out _)
            ? userId
            : null;
    }

    private static object BuildSseEventPayload(string sessionId, AgentV2ProgressEvent ev)
    {
        switch (ev.Kind)
        {
            case "vision_image_sent" when ev.Data is AgentV2ImageArtifact img:
                return new
                {
                    kind = ev.Kind,
                    message = ev.Message,
                    image = FormatImageDto(sessionId, img)
                };

            case "sandbox_run_completed" when ev.Data is AgentV2SandboxRunRecord run:
                return new
                {
                    kind = ev.Kind,
                    message = ev.Message,
                    run = new
                    {
                        run.RunIndex,
                        run.IsSuccess,
                        run.ExecutionTimeMs,
                        run.ErrorMessage,
                        run.SkippedSideEffectNodes,
                        nodeSampleImageIds = run.NodeSampleImageIds?.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
                        nodes = run.Nodes.Select(n => new
                        {
                            n.NodeAlias,
                            n.NodeName,
                            operatorType = n.OperatorType.ToString(),
                            n.IsSuccess,
                            n.ExecutionTimeMs,
                            n.ErrorMessage,
                            n.Outputs
                        }),
                        images = run.Images
                            .Where(i => i.Role != AgentV2ImageRole.Input)
                            .Select(i => FormatImageDto(sessionId, i)),
                        communicationSimulations = run.CommunicationSimulations is { Count: > 0 }
                            ? run.CommunicationSimulations
                            : null
                    }
                };

            case "parameter_changed" when ev.Data is AgentV2ParameterChange ch:
                return new
                {
                    kind = ev.Kind,
                    message = ev.Message,
                    change = ch
                };

            default:
                return new
                {
                    kind = ev.Kind,
                    message = ev.Message,
                    data = ev.Data
                };
        }
    }

    private static object FormatImageDto(string sessionId, AgentV2ImageArtifact img)
    {
        return new
        {
            imageId = img.ImageId,
            runIndex = img.RunIndex,
            nodeAlias = img.NodeAlias,
            nodeName = img.NodeName,
            operatorType = img.OperatorType.ToString(),
            role = img.Role.ToString(),
            sourceKey = img.SourceKey,
            width = img.Width,
            height = img.Height,
            note = img.Note,
            imageUrl = $"/api/ai-v2/sessions/{sessionId}/images/{img.ImageId}"
        };
    }

    public sealed class CreateSessionRequest
    {
        public string? ProjectId { get; set; }
        public JsonElement? CurrentFlow { get; set; }
        public string? CanvasFlowHash { get; set; }
        public string? SampleImagePath { get; set; }
    }

    public sealed class AttachImageRequest
    {
        public string? FilePath { get; set; }
        public string? FileName { get; set; }
        public string? DataBase64 { get; set; }
        public string? ProjectId { get; set; }
    }

    public sealed class ChatTurnRequest
    {
        public string Message { get; set; } = string.Empty;
        public string? ImageId { get; set; }
        public List<string>? ImageIds { get; set; }
        public string? ProjectId { get; set; }
        public JsonElement? CurrentFlow { get; set; }
        public string? CanvasFlowHash { get; set; }
        public string? ModelId { get; set; }
        public string? ClientTurnId { get; set; }
    }

    public sealed class CancelTurnRequest
    {
        public string? ClientTurnId { get; set; }
    }

    public sealed class BindSampleImageRequest
    {
        public string? ProjectId { get; set; }
        public string? ImageId { get; set; }
    }

    public sealed class MarkAppliedRequest
    {
        public string? ProjectId { get; set; }
        public string? CanvasFlowHash { get; set; }
        public JsonElement? AppliedFlow { get; set; }
        public int? ExpectedTurnSequence { get; set; }
    }
}
