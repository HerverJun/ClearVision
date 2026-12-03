using System.Security.Claims;
using ClearVision.Product.Desktop.Endpoints;
using FluentAssertions;
using Microsoft.AspNetCore.Http;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop")]
public class EndpointPermissionGuardsTests
{
    [Fact]
    public void TryGetAuthenticatedSession_ShouldResolveApplicationUserSessionFromAuthMiddleware()
    {
        var context = new DefaultHttpContext();
        context.Items["CurrentUser"] = new ClearVision.Product.Application.Services.UserSession
        {
            UserId = "user-app-1",
            Username = "admin",
            Role = "Admin"
        };

        var resolved = EndpointPermissionGuards.TryGetAuthenticatedSession(
            context,
            out var userId,
            out var username,
            out var role);

        resolved.Should().BeTrue();
        userId.Should().Be("user-app-1");
        username.Should().Be("admin");
        role.Should().Be("Admin");
    }

    [Fact]
    public void TryGetAuthenticatedSession_ShouldResolveDesktopMiddlewareUserSession()
    {
        var context = new DefaultHttpContext();
        context.Items["CurrentUser"] = new ClearVision.Product.Desktop.Middleware.UserSession
        {
            UserId = "user-mw-1",
            Username = "engineer",
            Role = "Engineer"
        };

        var resolved = EndpointPermissionGuards.TryGetAuthenticatedSession(
            context,
            out var userId,
            out var username,
            out var role);

        resolved.Should().BeTrue();
        userId.Should().Be("user-mw-1");
        username.Should().Be("engineer");
        role.Should().Be("Engineer");
    }

    [Fact]
    public void TryGetAuthenticatedSession_ShouldFallbackToClaimsPrincipalWhenItemMissing()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "claim-user-1"),
                new Claim(ClaimTypes.Name, "operator"),
                new Claim(ClaimTypes.Role, "Operator")
            ], "ClearVisionToken"))
        };

        var resolved = EndpointPermissionGuards.TryGetAuthenticatedSession(
            context,
            out var userId,
            out var username,
            out var role);

        resolved.Should().BeTrue();
        userId.Should().Be("claim-user-1");
        username.Should().Be("operator");
        role.Should().Be("Operator");
    }
}
