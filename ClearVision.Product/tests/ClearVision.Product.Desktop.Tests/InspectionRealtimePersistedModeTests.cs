using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Events;
using ClearVision.Product.Core.Services;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Desktop.Handlers;
using ClearVision.Product.Desktop.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class InspectionRealtimePersistedModeTests
{
    [Fact]
    public async Task RealtimeStart_WithFlowModeAndNoDraftFlow_ShouldUsePersistedProjectAndPreserveFlowRunMode()
    {
        var projectId = Guid.NewGuid();
        var inspectionService = Substitute.For<IInspectionService>();
        var authService = Substitute.For<IAuthService>();
        authService.GetSessionAsync("admin-token").Returns(Task.FromResult<ClearVision.Product.Application.Services.UserSession?>(new ClearVision.Product.Application.Services.UserSession
        {
            UserId = "u1",
            Username = "admin",
            Role = "Admin",
            ExpiresAt = DateTime.UtcNow.AddMinutes(30)
        }));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(inspectionService);
        builder.Services.AddSingleton(authService);
        builder.Services.AddSingleton(Substitute.For<IOperatorFactory>());
        builder.Services.AddSingleton(Substitute.For<IInspectionEventBus>());
        builder.Services.AddSingleton<WebMessageHandler>();

        await using var app = builder.Build();
        app.UseMiddleware<AuthMiddleware>();
        ApiEndpoints.MapRealtimeInspectionStartEndpoint(app);
        await app.StartAsync();

        var client = app.GetTestClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/inspection/realtime/start")
        {
            Content = JsonContent.Create(new { projectId, runMode = "flow" })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "admin-token");

        using var resp = await client.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();

        resp.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("runMode").GetString().Should().Be("flow");
        doc.RootElement.GetProperty("message").GetString().Should().Contain("流程驱动模式");

        await inspectionService.Received(1).StartRealtimeInspectionAsync(
            projectId,
            Arg.Any<string?>(),
            Arg.Any<ExecutionRequestAuthority>(),
            Arg.Any<CancellationToken>(),
            Arg.Any<Action<InspectionResult>?>());
        await inspectionService.DidNotReceive().StartRealtimeInspectionFlowAsync(
            Arg.Any<Guid>(),
            Arg.Any<OperatorFlow>(),
            Arg.Any<string?>(),
            Arg.Any<ExecutionRequestAuthority>(),
            Arg.Any<CancellationToken>(),
            Arg.Any<Action<InspectionResult>?>());
    }
}
