using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClearVision.Product.Application.DTOs;
using ClearVision.Product.Application.Services;
using ClearVision.Product.Core.Enums;
using ClearVision.Product.Core.Interfaces;
using ClearVision.Product.Desktop.Endpoints;
using ClearVision.Product.Infrastructure.Data;
using ClearVision.Product.Infrastructure.Repositories;
using ClearVision.Product.Infrastructure.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ClearVision.Product.Desktop.Tests;

[Collection(ProjectSaveCoordinatorTestCollections.ProjectSaveCoordinatorState)]
[TestClassification(TestDomain.Desktop, TestPurpose.Integration, TestLane.Pr, TestEvidenceType.Contract, TestOracleType.Contract, TestResourceRequirement.None, TestExpectedDuration.Fast, TestFlakyPolicy.Blocking, "desktop", Suites = "DesktopEndpoints")]
public sealed class DemoEndpointsTests
{
    private static readonly JsonSerializerOptions ClientJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: true) }
    };

    [Theory]
    [InlineData("/api/demo/create")]
    [InlineData("/api/demo/create-simple")]
    public async Task DemoCreateEndpoints_WhenCalledByOperator_ShouldReturn403ProjectEditPermissionRequired(string endpoint)
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DemoTestHost.CreateAsync(root, UserRole.Operator);

            using var response = await host.Client.PostAsync(endpoint, content: null);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            doc.RootElement.GetProperty("code").GetString().Should().Be("ProjectEditPermissionRequired");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task DemoGuideEndpoint_WhenCalledByOperator_ShouldAllowReadOnlyAccess()
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DemoTestHost.CreateAsync(root, UserRole.Operator);

            using var response = await host.Client.GetAsync("/api/demo/guide");

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var guide = await response.Content.ReadFromJsonAsync<DemoGuideDto>();
            guide.Should().NotBeNull();
            guide!.Steps.Should().NotBeEmpty();
            guide.Tips.Should().NotBeEmpty();
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Theory]
    [InlineData(UserRole.Engineer, "/api/demo/create", "PCB缺陷检测演示")]
    [InlineData(UserRole.Admin, "/api/demo/create-simple", "简单检测演示")]
    public async Task DemoCreateEndpoints_WhenCalledByEngineerOrAdmin_ShouldCreateAndRejectDuplicateWith409Psv027(
        UserRole role,
        string endpoint,
        string expectedName)
    {
        var root = CreateTempPath();
        try
        {
            await using var host = await DemoTestHost.CreateAsync(root, role);

            using var first = await host.Client.PostAsync(endpoint, content: null);
            first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
            var created = await first.Content.ReadFromJsonAsync<ProjectDto>(ClientJsonOptions);
            created.Should().NotBeNull();
            created!.Name.Should().Be(expectedName);
            created.Flow.Should().NotBeNull();
            created.Flow!.Id.Should().Be(created.Id);
            created.Flow.Operators.Select(op => op.Type).Should().Contain(
            [
                OperatorType.ImageAcquisition,
                OperatorType.ResultOutput,
                OperatorType.ResultJudgment
            ]);
            created.Flow.Connections.Should().NotBeEmpty();

            using var duplicate = await host.Client.PostAsync(endpoint, content: null);
            duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict, await duplicate.Content.ReadAsStringAsync());
            var dupBody = await duplicate.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(dupBody);
            doc.RootElement.GetProperty("code").GetString().Should().Be("PSV027");
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string CreateTempPath() =>
        Path.Combine(Path.GetTempPath(), "ClearVision.DemoEndpointsTests", Guid.NewGuid().ToString("N"));

    private static void Cleanup(string root)
    {
        ProjectSaveCoordinator.ResetStaticStateForTests();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class DemoTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private DemoTestHost(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public static async Task<DemoTestHost> CreateAsync(string root, UserRole role)
        {
            ProjectSaveCoordinator.ResetStaticStateForTests();
            Directory.CreateDirectory(root);
            var databasePath = Path.Combine(root, "vision.db");
            var transactionRoot = Path.Combine(root, "transactions");
            IProjectFlowStorage flowStorage = new JsonFileProjectFlowStorage(Path.Combine(root, "flows"));
            IProjectAssetStorage assetStorage = new JsonFileProjectAssetStorage(Path.Combine(root, "assets"));
            var registry = new ProjectVariableSessionRegistry(
                new JsonFileProjectVariableStateStore(Path.Combine(root, "variable-state")));

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Environments.Development
            });
            builder.WebHost.UseTestServer();
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: true));
            });
            builder.Services.AddDbContext<VisionDbContext>(options =>
                options.UseSqlite($"Data Source={databasePath};Pooling=False"));
            builder.Services.AddScoped<IProjectRepository, ProjectRepository>();
            builder.Services.AddSingleton(flowStorage);
            builder.Services.AddSingleton(assetStorage);
            builder.Services.AddSingleton(registry);
            builder.Services.AddScoped(services => new ProjectSaveCoordinator(
                services.GetRequiredService<IProjectRepository>(),
                flowStorage,
                registry,
                transactionRoot,
                projectAssetStorage: assetStorage));
            builder.Services.AddScoped<DemoProjectService>();

            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.Items["CurrentUser"] = new UserSession
                {
                    UserId = $"demo-test-{role}",
                    Username = $"demo-test-{role}",
                    Role = role.ToString(),
                    ExpiresAt = DateTime.UtcNow.AddHours(1)
                };
                await next();
            });
            app.MapDemoEndpoints();
            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<VisionDbContext>().Database.EnsureCreatedAsync();
            }

            await app.StartAsync();
            return new DemoTestHost(app);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
            SqliteConnection.ClearAllPools();
        }
    }
}
