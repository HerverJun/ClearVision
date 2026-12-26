using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Entities;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Endpoints;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace ClearVision.Product.Desktop.Tests;

[TestClassification(TestDomain.Desktop, TestPurpose.Regression, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]

public sealed class UserEndpointsTests
{
    [Fact]
    public async Task UserEndpoints_ShouldRejectNonAdminUsers()
    {
        await using var host = await UserEndpointsTestHost.CreateAsync(role: UserRole.Engineer.ToString());

        using var response = await host.Client.GetAsync("/api/users");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var payload = await ReadJsonAsync(response);
        GetProperty(payload, "code").GetString().Should().Be("AdminRequired");
    }

    [Fact]
    public async Task UserEndpoints_ShouldSupportAdminCrudAndPasswordReset()
    {
        await using var host = await UserEndpointsTestHost.CreateAsync();

        using var createResponse = await host.Client.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = "operator01",
            Password = "Password123",
            DisplayName = "Operator One",
            Role = UserRole.Operator
        });

        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await ReadJsonAsync(createResponse);
        var userId = GetProperty(created, "id").GetString();
        userId.Should().NotBeNullOrWhiteSpace();
        GetProperty(created, "username").GetString().Should().Be("operator01");
        GetProperty(created, "displayName").GetString().Should().Be("Operator One");

        using var listResponse = await host.Client.GetAsync("/api/users");
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var users = await ReadJsonAsync(listResponse);
        users.GetArrayLength().Should().Be(1);

        using var getResponse = await host.Client.GetAsync($"/api/users/{userId}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetched = await ReadJsonAsync(getResponse);
        GetProperty(fetched, "username").GetString().Should().Be("operator01");

        using var updateResponse = await host.Client.PutAsJsonAsync($"/api/users/{userId}", new UpdateUserRequest
        {
            DisplayName = "Line Engineer",
            Role = UserRole.Engineer,
            IsActive = false
        });

        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await ReadJsonAsync(updateResponse);
        GetProperty(updated, "displayName").GetString().Should().Be("Line Engineer");
        GetProperty(updated, "role").GetString().Should().Be(nameof(UserRole.Engineer));
        GetProperty(updated, "isActive").GetBoolean().Should().BeFalse();

        using var resetResponse = await host.Client.PostAsJsonAsync($"/api/users/{userId}/reset-password", new ResetPasswordRequest
        {
            NewPassword = "ResetPwd123"
        });

        resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var reset = await ReadJsonAsync(resetResponse);
        GetProperty(reset, "message").GetString().Should().Be("密码重置成功");
        var user = host.Repository.Users.Single();
        user.PasswordHash.Should().Be("hashed:ResetPwd123");

        using var deleteResponse = await host.Client.DeleteAsync($"/api/users/{userId}");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);
        host.Repository.Users.Should().BeEmpty();

        using var missingResponse = await host.Client.GetAsync($"/api/users/{userId}");
        missingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreateUser_ShouldRejectPasswordsShorterThanConfiguredMinimum()
    {
        await using var host = await UserEndpointsTestHost.CreateAsync(passwordMinLength: 10);

        using var response = await host.Client.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = "engineer01",
            Password = "Pwd12345",
            DisplayName = "Engineer One",
            Role = UserRole.Engineer
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var payload = await ReadJsonAsync(response);
        GetProperty(payload, "error").GetString().Should().Be("初始密码长度不能少于 10 位");
        GetProperty(payload, "code").GetString().Should().Be(UserManagementErrorCodes.ValidationError);
        host.Repository.Users.Should().BeEmpty();
    }

    [Fact]
    public async Task ResetPassword_ShouldReturnNotFound_WhenUserDoesNotExist()
    {
        await using var host = await UserEndpointsTestHost.CreateAsync();
        var missingUserId = Guid.NewGuid();

        using var response = await host.Client.PostAsJsonAsync($"/api/users/{missingUserId}/reset-password", new ResetPasswordRequest
        {
            NewPassword = "Password123"
        });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var payload = await ReadJsonAsync(response);
        GetProperty(payload, "error").GetString().Should().Be("用户不存在");
        GetProperty(payload, "code").GetString().Should().Be(UserManagementErrorCodes.UserNotFound);
    }

    [Fact]
    public async Task LastActiveAdminMutations_ShouldReturnConflictWithStableCode()
    {
        await using var host = await UserEndpointsTestHost.CreateAsync();

        using var createResponse = await host.Client.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = "authority-admin",
            Password = "Password123",
            DisplayName = "Authority Admin",
            Role = UserRole.Admin
        });
        var created = await ReadJsonAsync(createResponse);
        var userId = GetProperty(created, "id").GetString();

        foreach (var update in new[]
                 {
                     new UpdateUserRequest
                     {
                         DisplayName = "Disabled Admin",
                         Role = UserRole.Admin,
                         IsActive = false
                     },
                     new UpdateUserRequest
                     {
                         DisplayName = "Downgraded Admin",
                         Role = UserRole.Engineer,
                         IsActive = true
                     }
                 })
        {
            using var response = await host.Client.PutAsJsonAsync($"/api/users/{userId}", update);
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var payload = await ReadJsonAsync(response);
            GetProperty(payload, "code").GetString().Should().Be(UserManagementErrorCodes.LastActiveAdmin);
        }

        using var deleteResponse = await host.Client.DeleteAsync($"/api/users/{userId}");
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var deletePayload = await ReadJsonAsync(deleteResponse);
        GetProperty(deletePayload, "code").GetString().Should().Be(UserManagementErrorCodes.LastActiveAdmin);
        host.Repository.Users.Should().ContainSingle(user =>
            user.Role == UserRole.Admin && user.IsActive);
    }

    [Fact]
    public async Task PutUser_ShouldSupportPartialJsonUpdatesAndRejectEmptyPayload()
    {
        await using var host = await UserEndpointsTestHost.CreateAsync();

        // 保留一名活跃管理员，避免目标用户操作受最后一名管理员约束干扰
        using var adminCreateResponse = await host.Client.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = "anchor-admin",
            Password = "Password123",
            DisplayName = "Anchor Admin",
            Role = UserRole.Admin
        });
        adminCreateResponse.StatusCode.Should().Be(HttpStatusCode.Created);

        using var createResponse = await host.Client.PostAsJsonAsync("/api/users", new CreateUserRequest
        {
            Username = "partial-operator",
            Password = "Password123",
            DisplayName = "Operator One",
            Role = UserRole.Operator
        });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await ReadJsonAsync(createResponse);
        var userId = GetProperty(created, "id").GetString()!;
        var targetGuid = Guid.Parse(userId);

        // 1. 仅发 {"displayName":"..."} 不改变 role 与 isActive
        using var renameResponse = await PutRawJsonAsync(host.Client, $"/api/users/{userId}", """{"displayName":"Renamed Operator"}""");
        renameResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var renamed = await ReadJsonAsync(renameResponse);
        GetProperty(renamed, "displayName").GetString().Should().Be("Renamed Operator");
        GetProperty(renamed, "role").GetString().Should().Be(nameof(UserRole.Operator));
        GetProperty(renamed, "isActive").GetBoolean().Should().BeTrue();
        var persistedAfterRename = host.Repository.Users.Single(user => user.Id == targetGuid);
        persistedAfterRename.Role.Should().Be(UserRole.Operator);
        persistedAfterRename.IsActive.Should().BeTrue();

        // 2. 仅发 {"role":"Admin"} 提权为 Admin(0)，且保留 displayName 与 isActive
        using var promoteResponse = await PutRawJsonAsync(host.Client, $"/api/users/{userId}", """{"role":"Admin"}""");
        promoteResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var promoted = await ReadJsonAsync(promoteResponse);
        GetProperty(promoted, "displayName").GetString().Should().Be("Renamed Operator");
        GetProperty(promoted, "role").GetString().Should().Be(nameof(UserRole.Admin));
        GetProperty(promoted, "isActive").GetBoolean().Should().BeTrue();
        var persistedAfterPromote = host.Repository.Users.Single(user => user.Id == targetGuid);
        ((int)persistedAfterPromote.Role).Should().Be(0);
        persistedAfterPromote.IsActive.Should().BeTrue();

        // 3. 仅发 {"isActive":false} 停用，且保留 displayName 与 role
        using var disableResponse = await PutRawJsonAsync(host.Client, $"/api/users/{userId}", """{"isActive":false}""");
        disableResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var disabled = await ReadJsonAsync(disableResponse);
        GetProperty(disabled, "displayName").GetString().Should().Be("Renamed Operator");
        GetProperty(disabled, "role").GetString().Should().Be(nameof(UserRole.Admin));
        GetProperty(disabled, "isActive").GetBoolean().Should().BeFalse();
        var persistedAfterDisable = host.Repository.Users.Single(user => user.Id == targetGuid);
        persistedAfterDisable.Role.Should().Be(UserRole.Admin);
        persistedAfterDisable.IsActive.Should().BeFalse();

        // 4. 全空 {} 返回 422 VALIDATION_ERROR，且不改动原有数据
        using var emptyResponse = await PutRawJsonAsync(host.Client, $"/api/users/{userId}", "{}");
        emptyResponse.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var emptyPayload = await ReadJsonAsync(emptyResponse);
        GetProperty(emptyPayload, "code").GetString().Should().Be(UserManagementErrorCodes.ValidationError);
        var persistedAfterEmpty = host.Repository.Users.Single(user => user.Id == targetGuid);
        persistedAfterEmpty.DisplayName.Should().Be("Renamed Operator");
        persistedAfterEmpty.Role.Should().Be(UserRole.Admin);
        persistedAfterEmpty.IsActive.Should().BeFalse();
    }

    private static Task<HttpResponseMessage> PutRawJsonAsync(HttpClient client, string url, string json)
    {
        return client.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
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

    private sealed class UserEndpointsTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private UserEndpointsTestHost(WebApplication app, InMemoryUserRepository repository)
        {
            _app = app;
            Repository = repository;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public InMemoryUserRepository Repository { get; }

        public static async Task<UserEndpointsTestHost> CreateAsync(string? role = "Admin", int passwordMinLength = 8)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });

            builder.WebHost.UseTestServer();
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: true));
            });

            var repository = new InMemoryUserRepository();
            var configService = Substitute.For<IConfigurationService>();
            configService.GetCurrent().Returns(new AppConfig
            {
                Security = new SecurityConfig
                {
                    PasswordMinLength = passwordMinLength
                }
            });

            builder.Services.AddSingleton<IUserRepository>(repository);
            builder.Services.AddSingleton(repository);
            builder.Services.AddSingleton<IPasswordHasher>(new FixedPasswordHasher());
            builder.Services.AddSingleton<UserManagementService>();
            builder.Services.AddSingleton(configService);
            builder.Services
                .AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.Use(async (context, next) =>
            {
                if (role is not null)
                {
                    context.Items["CurrentUser"] = new UserSession
                    {
                        UserId = role.ToLowerInvariant(),
                        Username = role.ToLowerInvariant(),
                        Role = role
                    };
                }

                await next();
            });

            app.MapUserEndpoints();
            await app.StartAsync();
            return new UserEndpointsTestHost(app, repository);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "Test";

        public TestAuthHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "test-user"),
                new Claim(ClaimTypes.Name, "test-user")
            ], SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class FixedPasswordHasher : IPasswordHasher
    {
        public string HashPassword(string password) => $"hashed:{password}";

        public bool VerifyPassword(string password, string hash) => hash == HashPassword(password);
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<Guid, User> _users = new();
        private bool _installationCompleted;

        public IReadOnlyCollection<User> Users => _users.Values.ToArray();

        public Task<User?> GetByIdAsync(Guid id)
        {
            _users.TryGetValue(id, out var user);
            return Task.FromResult(user is { IsDeleted: false } ? user : null);
        }

        public Task<IEnumerable<User>> GetAllAsync()
        {
            return Task.FromResult<IEnumerable<User>>(_users.Values.Where(u => !u.IsDeleted).ToArray());
        }

        public Task<IEnumerable<User>> FindAsync(Expression<Func<User, bool>> predicate)
        {
            var compiled = predicate.Compile();
            return Task.FromResult<IEnumerable<User>>(_users.Values.Where(compiled).ToArray());
        }

        public Task<User> AddAsync(User entity)
        {
            _users[entity.Id] = entity;
            return Task.FromResult(entity);
        }

        public Task UpdateAsync(User entity)
        {
            _users[entity.Id] = entity;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(User entity)
        {
            _users.Remove(entity.Id);
            return Task.CompletedTask;
        }

        public Task DeleteByIdAsync(Guid id)
        {
            _users.Remove(id);
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(Guid id)
        {
            return Task.FromResult(_users.ContainsKey(id));
        }

        public Task<User?> GetByUsernameAsync(string username, CancellationToken cancellationToken = default)
        {
            var user = _users.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.Username, username, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(user);
        }

        public Task<IEnumerable<User>> GetAllActiveUsersAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IEnumerable<User>>(_users.Values.Where(user => user.IsActive).ToArray());
        }

        public Task<bool> IsUsernameExistsAsync(string username, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_users.Values.Any(user =>
                string.Equals(user.Username, username, StringComparison.OrdinalIgnoreCase)));
        }

        public Task<bool> HasAnyUsersAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_users.Count > 0);
        }

        public Task<bool> IsInstallationCompletedAsync(CancellationToken cancellationToken = default)
        {
            _installationCompleted |= _users.Values.Any(user => !user.IsDeleted);
            return Task.FromResult(_installationCompleted);
        }

        public Task<UserAuthorityMutationResult> TryCreateInitialAdminAsync(
            User adminUser,
            CancellationToken cancellationToken = default)
        {
            if (_installationCompleted || _users.Values.Any(user => !user.IsDeleted))
            {
                return Task.FromResult(UserAuthorityMutationResult.Failed(
                    UserAuthorityMutationStatus.InstallationAlreadyCompleted));
            }

            _installationCompleted = true;
            _users[adminUser.Id] = adminUser;
            return Task.FromResult(UserAuthorityMutationResult.Succeeded(adminUser));
        }

        public Task<UserAuthorityMutationResult> TryCreateUserAsync(
            User user,
            CancellationToken cancellationToken = default)
        {
            if (_users.Values.Any(existing =>
                    !existing.IsDeleted &&
                    string.Equals(existing.Username, user.Username, StringComparison.OrdinalIgnoreCase)))
            {
                return Task.FromResult(UserAuthorityMutationResult.Failed(
                    UserAuthorityMutationStatus.UsernameAlreadyExists));
            }

            _users[user.Id] = user;
            return Task.FromResult(UserAuthorityMutationResult.Succeeded(user));
        }

        public Task<UserAuthorityMutationResult> TryUpdatePreservingActiveAdminAsync(
            Guid userId,
            string? displayName,
            UserRole? role,
            bool? isActive,
            CancellationToken cancellationToken = default)
        {
            if (!_users.TryGetValue(userId, out var user) || user.IsDeleted)
            {
                return Task.FromResult(UserAuthorityMutationResult.Failed(
                    UserAuthorityMutationStatus.NotFound));
            }

            var effectiveRole = role ?? user.Role;
            var effectiveIsActive = isActive ?? user.IsActive;
            var removesActiveAdmin = user.Role == UserRole.Admin &&
                                     user.IsActive &&
                                     (effectiveRole != UserRole.Admin || !effectiveIsActive);
            if (removesActiveAdmin && !_users.Values.Any(candidate =>
                    candidate.Id != userId &&
                    candidate.Role == UserRole.Admin &&
                    candidate.IsActive &&
                    !candidate.IsDeleted))
            {
                return Task.FromResult(UserAuthorityMutationResult.Failed(
                    UserAuthorityMutationStatus.LastActiveAdmin));
            }

            if (!string.IsNullOrWhiteSpace(displayName))
            {
                user.UpdateDisplayName(displayName);
            }

            if (role.HasValue)
            {
                user.ChangeRole(role.Value);
            }

            if (isActive.HasValue)
            {
                if (isActive.Value)
                {
                    user.Activate();
                }
                else
                {
                    user.Deactivate();
                }
            }

            return Task.FromResult(UserAuthorityMutationResult.Succeeded(user));
        }

        public Task<UserAuthorityMutationResult> TryDeletePreservingActiveAdminAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            if (!_users.TryGetValue(userId, out var user) || user.IsDeleted)
            {
                return Task.FromResult(UserAuthorityMutationResult.Failed(
                    UserAuthorityMutationStatus.NotFound));
            }

            if (user.Role == UserRole.Admin && user.IsActive && !_users.Values.Any(candidate =>
                    candidate.Id != userId &&
                    candidate.Role == UserRole.Admin &&
                    candidate.IsActive &&
                    !candidate.IsDeleted))
            {
                return Task.FromResult(UserAuthorityMutationResult.Failed(
                    UserAuthorityMutationStatus.LastActiveAdmin));
            }

            _users.Remove(userId);
            return Task.FromResult(new UserAuthorityMutationResult(
                UserAuthorityMutationStatus.Success));
        }
    }
}
