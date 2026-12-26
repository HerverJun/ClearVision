using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Endpoints;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]

public class AuthEndpointsTests
{
    [Fact]
    public async Task Me_ShouldReturnUnauthorized_WhenTokenIsMissing()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();

        using var response = await host.Client.GetAsync("/api/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("Admin", true, true, true)]
    [InlineData("Engineer", false, true, false)]
    [InlineData("Operator", false, false, false)]
    public async Task Me_ShouldReturnExactAuthenticatedContextAndRoleCapabilities(
        string role,
        bool canManageUsers,
        bool canOperateHardware,
        bool canReadSensitiveStationData)
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.GetSessionAsync("token-me").Returns(new UserSession
        {
            UserId = "user-id",
            Username = "line-user",
            Role = role
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token-me");
        using var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo([
            "userId", "username", "role", "capabilities", "passwordPolicy"
        ]);
        GetProperty(document.RootElement, "userId").GetString().Should().Be("user-id");
        GetProperty(document.RootElement, "username").GetString().Should().Be("line-user");
        GetProperty(document.RootElement, "role").GetString().Should().Be(role);
        GetProperty(GetProperty(document.RootElement, "passwordPolicy"), "minimumLength").GetInt32().Should().Be(8);

        var capabilities = GetProperty(document.RootElement, "capabilities")
            .EnumerateArray()
            .Select(item => item.GetString())
            .ToArray();
        capabilities.Contains("users.read").Should().Be(canManageUsers);
        capabilities.Contains("cameras.bindings.update").Should().Be(canOperateHardware);
        capabilities.Contains("station.sensitive.read").Should().Be(canReadSensitiveStationData);
        foreach (var capability in capabilities)
        {
            capability.Should().MatchRegex("^[a-z0-9.-]+$");
        }
    }

    [Fact]
    public async Task SetupStatus_ShouldReturnCurrentInitialAdminRequirements()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.GetInitialAdminSetupStatusAsync().Returns(new InitialAdminSetupStatusResponse
        {
            RequiresInitialAdminSetup = true,
            UsernameMinLength = 3,
            PasswordMinLength = 8,
            RequiresUppercase = false,
            RequiresLowercase = false,
            RequiresDigit = false
        });

        using var response = await host.Client.GetAsync("/api/auth/setup-status");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "requiresInitialAdminSetup").GetBoolean().Should().BeTrue();
        GetProperty(document.RootElement, "passwordMinLength").GetInt32().Should().Be(8);
        GetProperty(document.RootElement, "requiresUppercase").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task SetupAdmin_ShouldReturnTokenAndUser_WhenInitializationSucceeds()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.SetupInitialAdminAsync(Arg.Any<InitialAdminSetupRequest>())
            .Returns(AuthResult.Ok("setup-token", new UserDto
            {
                Id = Guid.NewGuid().ToString(),
                Username = "factory-admin",
                DisplayName = "factory-admin",
                Role = ClearVision.Product.Core.Enums.UserRole.Admin,
                IsActive = true
            }));

        using var response = await host.Client.PostAsJsonAsync("/api/auth/setup-admin", new InitialAdminSetupRequest
        {
            Username = "factory-admin",
            Password = "password1",
            ConfirmPassword = "password1"
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "Token").GetString().Should().Be("setup-token");
        GetProperty(GetProperty(document.RootElement, "User"), "Username").GetString().Should().Be("factory-admin");
    }

    [Fact]
    public async Task SetupAdmin_ShouldReturnConflict_WhenInitializationAlreadyCompleted()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.SetupInitialAdminAsync(Arg.Any<InitialAdminSetupRequest>())
            .Returns(AuthResult.Fail(
                AuthService.InitialAdminSetupAlreadyCompletedMessage,
                AuthService.InstallationAlreadyCompletedCode));

        using var response = await host.Client.PostAsJsonAsync("/api/auth/setup-admin", new InitialAdminSetupRequest
        {
            Username = "factory-admin",
            Password = "password1",
            ConfirmPassword = "password1"
        });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "Error").GetString().Should().Be(AuthService.InitialAdminSetupAlreadyCompletedMessage);
        GetProperty(document.RootElement, "Code").GetString().Should().Be(AuthService.InstallationAlreadyCompletedCode);
    }

    [Fact]
    public async Task SetupAdmin_ShouldReturnUnprocessableEntity_ForValidationFailure()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.SetupInitialAdminAsync(Arg.Any<InitialAdminSetupRequest>())
            .Returns(AuthResult.Fail("两次输入的密码不一致", AuthService.SetupValidationErrorCode));

        using var response = await host.Client.PostAsJsonAsync("/api/auth/setup-admin", new InitialAdminSetupRequest
        {
            Username = "factory-admin",
            Password = "password1",
            ConfirmPassword = "password2"
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "Code").GetString().Should().Be(AuthService.SetupValidationErrorCode);
    }

    [Fact]
    public async Task Logout_ShouldCallAuthServiceAndReturnAuditPayload()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token-123");

        using var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await host.AuthService.Received(1).LogoutAsync("token-123");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "Audit").GetString().Should().Be("server-session-cleared");
    }

    [Fact]
    public async Task ChangePassword_ShouldReturnWeakPasswordErrorCode_WhenServiceRejectsPolicy()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.GetSessionAsync("token-123").Returns(new UserSession
        {
            UserId = Guid.NewGuid().ToString(),
            Username = "tester",
            Role = "Engineer"
        });
        host.AuthService.ChangePasswordAsync(Arg.Any<string>(), "OldPwd1", "short1")
            .Returns(AuthResult.Fail("新密码长度不能少于 8 位"));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token-123");
        request.Content = JsonContent.Create(new ChangePasswordRequest
        {
            OldPassword = "OldPwd1",
            NewPassword = "short1"
        });

        using var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "ErrorCode").GetString().Should().Be("WEAK_PASSWORD");
    }

    [Fact]
    public async Task ChangePassword_ShouldReturnPasswordReuseErrorCode_WhenServiceRejectsReuse()
    {
        await using var host = await AuthEndpointsTestHost.CreateAsync();
        host.AuthService.GetSessionAsync("token-123").Returns(new UserSession
        {
            UserId = Guid.NewGuid().ToString(),
            Username = "tester",
            Role = "Engineer"
        });
        host.AuthService.ChangePasswordAsync(Arg.Any<string>(), "CurrentPwd1", "CurrentPwd1")
            .Returns(AuthResult.Fail("新密码不能与当前密码相同"));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "token-123");
        request.Content = JsonContent.Create(new ChangePasswordRequest
        {
            OldPassword = "CurrentPwd1",
            NewPassword = "CurrentPwd1"
        });

        using var response = await host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        GetProperty(document.RootElement, "ErrorCode").GetString().Should().Be("PASSWORD_REUSE");
    }

    [Fact]
    public async Task ProtectedAuthEndpoints_ShouldAcceptXAuthTokenThroughRealMiddleware()
    {
        await using var host = await AuthPipelineTestHost.CreateAsync();
        host.AuthService.GetSessionAsync("token-x").Returns(Task.FromResult<UserSession?>(new UserSession
        {
            UserId = "user-1",
            Username = "tester",
            Role = "Engineer",
            ExpiresAt = DateTime.UtcNow.AddMinutes(30)
        }));
        host.AuthService.ChangePasswordAsync("user-1", "OldPwd1", "NewPwd123")
            .Returns(new AuthResult { Success = true });

        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        meRequest.Headers.Add("X-Auth-Token", "token-x");

        using var meResponse = await host.Client.SendAsync(meRequest);

        meResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var meDocument = JsonDocument.Parse(await meResponse.Content.ReadAsStringAsync());
        GetProperty(meDocument.RootElement, "Username").GetString().Should().Be("tester");

        using var changePasswordRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password");
        changePasswordRequest.Headers.Add("X-Auth-Token", "token-x");
        changePasswordRequest.Content = JsonContent.Create(new ChangePasswordRequest
        {
            OldPassword = "OldPwd1",
            NewPassword = "NewPwd123"
        });

        using var changePasswordResponse = await host.Client.SendAsync(changePasswordRequest);

        changePasswordResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        await host.AuthService.Received(1).ChangePasswordAsync("user-1", "OldPwd1", "NewPwd123");

        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logoutRequest.Headers.Add("X-Auth-Token", "token-x");

        using var logoutResponse = await host.Client.SendAsync(logoutRequest);

        logoutResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        await host.AuthService.Received(1).LogoutAsync("token-x");
    }

    [Fact]
    public async Task AuthMiddleware_ShouldAllowApiHealthAnonymously_AndRequireAuthForHubPrefixSpoof()
    {
        await using var host = await AuthPipelineTestHost.CreateAsync();

        using var healthResponse = await host.Client.GetAsync("/api/health");
        using var spoofResponse = await host.Client.GetAsync("/hubs/station-fake");

        healthResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        spoofResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static JsonElement GetProperty(JsonElement element, string propertyName)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals(propertyName) || property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        throw new KeyNotFoundException(propertyName);
    }

    private sealed class AuthEndpointsTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private AuthEndpointsTestHost(WebApplication app, IAuthService authService)
        {
            _app = app;
            AuthService = authService;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public IAuthService AuthService { get; }

        public static async Task<AuthEndpointsTestHost> CreateAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });

            builder.WebHost.UseTestServer();

            var authService = Substitute.For<IAuthService>();
            var configService = Substitute.For<IConfigurationService>();
            configService.GetCurrent().Returns(new AppConfig
            {
                Security = new SecurityConfig
                {
                    PasswordMinLength = 8
                }
            });

            builder.Services.AddSingleton(authService);
            builder.Services.AddSingleton(configService);
            builder.Services.AddSingleton<AuthenticatedContextProjectionService>();

            var app = builder.Build();
            app.MapAuthEndpoints();
            await app.StartAsync();
            return new AuthEndpointsTestHost(app, authService);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class AuthPipelineTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private AuthPipelineTestHost(WebApplication app, IAuthService authService)
        {
            _app = app;
            AuthService = authService;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public IAuthService AuthService { get; }

        public static async Task<AuthPipelineTestHost> CreateAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });

            builder.WebHost.UseTestServer();

            var authService = Substitute.For<IAuthService>();
            var configService = Substitute.For<IConfigurationService>();
            configService.GetCurrent().Returns(new AppConfig
            {
                Security = new SecurityConfig
                {
                    PasswordMinLength = 8
                }
            });

            builder.Services.AddLogging();
            builder.Services.AddSingleton(authService);
            builder.Services.AddSingleton(configService);
            builder.Services.AddSingleton<AuthenticatedContextProjectionService>();

            var app = builder.Build();
            app.UseMiddleware<ClearVision.Product.Desktop.Middleware.AuthMiddleware>();
            app.MapAuthEndpoints();
            app.MapGet("/api/health", () => Microsoft.AspNetCore.Http.Results.Ok(new { status = "ok" }));
            app.MapGet("/hubs/station-fake", () => Microsoft.AspNetCore.Http.Results.Ok("spoof"));
            await app.StartAsync();
            return new AuthPipelineTestHost(app, authService);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
