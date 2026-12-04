using ClearVision.Product.Application.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClearVision.Product.Desktop.Endpoints;

public static class DemoEndpoints
{
    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/demo/create", async (DemoProjectService demoService) =>
        {
            try
            {
                var project = await demoService.CreateDemoProjectAsync();
                return Results.Ok(project);
            }
            catch (Exception ex)
            {
                return ToDemoCreationFailure(ex, "创建演示工程失败");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapPost("/api/demo/create-simple", async (DemoProjectService demoService) =>
        {
            try
            {
                var project = await demoService.CreateSimpleDemoProjectAsync();
                return Results.Ok(project);
            }
            catch (Exception ex)
            {
                return ToDemoCreationFailure(ex, "创建简单演示工程失败");
            }
        })
        .RequireClearVisionPermission(ClearVisionPermissionPolicies.CanEditProject);

        app.MapGet("/api/demo/guide", (DemoProjectService demoService) =>
        {
            return Results.Ok(demoService.GetDemoGuide());
        });

        return app;
    }

    private static IResult ToDemoCreationFailure(Exception ex, string prefix)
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

        return Results.Problem($"{prefix}: {ex.Message}");
    }
}
