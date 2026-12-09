using ClearVision.Product.Application.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClearVision.Product.Desktop.Endpoints;

public static class DemoEndpoints
{
    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/demo/create", async (DemoProjectService demoService, HttpContext context) =>
        {
            try
            {
                var project = await demoService.CreateDemoProjectAsync();
                return Results.Ok(project);
            }
            catch (Exception ex)
            {
                return ToDemoCreationFailure(context, ex, "创建演示工程失败");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapPost("/api/demo/create-simple", async (DemoProjectService demoService, HttpContext context) =>
        {
            try
            {
                var project = await demoService.CreateSimpleDemoProjectAsync();
                return Results.Ok(project);
            }
            catch (Exception ex)
            {
                return ToDemoCreationFailure(context, ex, "创建简单演示工程失败");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapGet("/api/demo/guide", (DemoProjectService demoService, HttpContext context) =>
        {
            return Results.Ok(demoService.GetDemoGuide());
        });

        return app;
    }

    private static IResult ToDemoCreationFailure(HttpContext context, Exception ex, string prefix)
    {
        if (ApiEndpoints.TryParseStableError(ex.Message, out var code, out var message) &&
            string.Equals(code, "PSV027", StringComparison.Ordinal))
        {
            return Results.Conflict(new
            {
                Code = code,
                Error = string.IsNullOrWhiteSpace(message)
                    ? "a project with the same name already exists."
                    : message
            });
        }

        var logger = context.RequestServices
            .GetService<ILoggerFactory>()
            ?.CreateLogger("ClearVision.Product.Desktop.DemoEndpoints");
        logger?.LogError(ex, "[DemoAPI] {Prefix} TraceId={TraceId}", prefix, context.TraceIdentifier);
        return Results.Json(
            new
            {
                code = "DEMO_CREATION_FAILED",
                message = $"{prefix}，请查看服务端日志。",
                traceId = context.TraceIdentifier
            },
            statusCode: StatusCodes.Status500InternalServerError);
    }
}
